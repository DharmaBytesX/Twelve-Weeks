"""engine_tables_sites.py - the patch sites of winmm/src/loader/engine-tables.cpp.

    python tools/winmm_abi/engine_tables_sites.py <Steam tlou-ii.exe> <Steam tlou-ii-l.exe> <Epic tlou-ii.exe> <Epic tlou-ii-l.exe> [--check]

Two tables that are full with the whole CUSTOMIZE set loaded (1.6.10721; needs capstone + numpy):
  load list   LevelMgr's list of levels to load: entries = cfg[8] + cfg[12] = 106 + 1088 = 1194, appended without a bounds check. The
              settings are constants of one boot function, both users allocate from the sum. 1088 -> 1424, the list holds 1530
              (the list joins two registries of at most 1500 each; LevelMgr's per-level list holds 1536).
  boxes       ResourceTable's bounding boxes: 1500 entries of 32 bytes, a bitmap of 24 qwords (the last one holds 28 bits) and a hash map
              with 1504 buckets in one allocation. -> 3548 entries, 56 qwords, 3552 buckets.
Finds every constant of both in the four exes and writes winmm/src/loader/engine-tables-sites.inc. --check only compares.
"""
import argparse
import os
import re
import struct
import sys

from geo_slots_sites import BUILDS, Exe, le

HERE = os.path.dirname(os.path.abspath(__file__))
INC = os.path.join(os.path.dirname(os.path.dirname(HERE)), "winmm", "src", "loader", "engine-tables-sites.inc")
LIST, NEW_LIST = 0x440, 0x590
WORDS, NEW_WORDS = 23, 55                              # full bitmap qwords; a 28-bit one follows
CAP, NEW_CAP = WORDS * 64 + 28, NEW_WORDS * 64 + 28    # 1500, 3548
MAP = 0x20 + CAP * 32
NEW_MAP = 0x20 + NEW_CAP * 32
BITS, NEW_BITS = (WORDS + 1) * 8, (NEW_WORDS + 1) * 8
SHIFT = NEW_MAP + NEW_BITS - MAP - BITS
FIELDS = {MAP: NEW_MAP, MAP + WORDS * 8: NEW_MAP + NEW_WORDS * 8}
for d in (0xBC60, 0xBC68, 0xBCC0, 0xBCC8, 0xBCD0, 0xBCD8, 0xBCE0, 0xBCE8, 0xBCF0, 0xBCF4, 0xBD00):
    FIELDS[d] = d + SHIFT
BUCKETS, NEW_BUCKETS = 0x5E0, NEW_CAP + 4
COUNTS = {CAP: NEW_CAP, WORDS * 64: NEW_WORDS * 64, BUCKETS: NEW_BUCKETS, BUCKETS * 8: NEW_BUCKETS * 8, BUCKETS * 8 + 8: NEW_BUCKETS * 8 + 8}
assert MAP + BITS == 0xBC60


def list_site(x, name):
    hits = [x.lo + m.start() for m in re.finditer(rb"\xc7[\x80-\xbf](....)\x40\x04\0\0", x.m[x.lo:x.hi], re.S)]
    if len(hits) != 1:
        sys.exit("%s: load list setting found %d times" % (name, len(hits)))
    a = hits[0]
    base = struct.unpack_from("<i", x.m, a + 2)[0] - 12
    want = {0: 0x6590, 4: 0xBB8, 8: 0x6A, 12: LIST, 16: 0xC0, 20: 0x6A4, 24: 0x2AA0, 28: 0x1F5E}
    got = {}
    for m in re.finditer(rb"\xc7\x85(....)(....)", x.m[a - 64:a + 48], re.S):
        got[struct.unpack("<i", m.group(1))[0] - base] = struct.unpack("<I", m.group(2))[0]
    if {k: got.get(k) for k in want} != want:
        sys.exit("%s: the settings around the load list size: %s" % (name, got))
    return a + 6


def box_sites(x, name):
    f = x.frag(BUILDS[name][2])
    l = x.dis(f)
    while not any(i.op_str == "ecx, 0xbd00" for i in l):
        f = x.frag(f[1])
        l = x.dis(f)
    k = next(k for k, i in enumerate(l) if i.op_str == "ecx, 0xbd00")
    e = next(j for j in range(k, len(l)) if l[j].op_str.endswith(", 0xbba0"))
    g = next(g for g in (re.match(r"qword ptr \[rip \+ (0x[0-9a-f]+)\], (\w+)$", i.op_str) and (i, re.match(r"qword ptr \[rip \+ (0x[0-9a-f]+)\]", i.op_str)) for i in l[k:k + 26]) if g)
    ptr = g[0].address + g[0].size + int(g[1].group(1), 16)
    refs = x.relative(ptr)
    parts = {}
    for r in refs:
        s = x.frag(r) or x.leaf(r)
        if not l[k].address <= r < l[e].address:
            parts[s] = x.dis(s)
    # the two lookups get the table as their argument: 16-byte aligned functions with both the bucket count and the buckets
    look = []
    for m in re.finditer(re.escape(le(0xBCF0)), x.m[x.lo:x.hi]):
        a = x.lo + m.start()
        s = x.frag(a) or x.leaf(a)
        if s in parts:
            continue
        t = x.dis(s)
        if sum("+ 0xbcf0]" in i.op_str for i in t) == 1 and sum("+ 0xbc60]" in i.op_str for i in t) == 1 and len(t) < 40:
            parts[s] = t
            look.append(s[0])
    if len(refs) != 15 or len(look) != 2:
        sys.exit("%s: %d references, lookups %s" % (name, len(refs), [hex(a) for a in look]))
    parts["init"] = l[k:e + 4]
    out = set()
    for key, t in parts.items():
        for i in t:
            b = bytes(i.bytes)
            if "rip" in i.op_str:
                continue
            for d, n in list(FIELDS.items()) + list(COUNTS.items()):
                if le(d) in b and re.search(r"\b%s\b" % hex(d), i.op_str):
                    if d in COUNTS and d != WORDS * 64 and key != "init":
                        sys.exit("%s: %x %s" % (name, i.address, i.op_str))
                    for m in re.finditer(re.escape(le(d)), b):
                        out.add((i.address + m.start(), d, n, 4))
            if i.mnemonic == "cmp" and i.op_str.endswith(", %s" % hex(WORDS)) and b[-1] == WORDS:
                out.add((i.address + len(b) - 1, WORDS, NEW_WORDS, 1))
            if key == "init" and i.mnemonic == "mov" and re.match(r"r8d, %s$" % hex(BITS), i.op_str):
                out.add((i.address + len(b) - 4, BITS, NEW_BITS, 4))
    if len(out) != 53:
        for s in sorted(out):
            print("   %x %x -> %x" % s[:3])
        sys.exit("%s: %d sites" % (name, len(out)))
    return sorted(out)


def main():
    ap = argparse.ArgumentParser()
    for n in ("steam", "l", "epic", "epicl"):
        ap.add_argument(n)
    ap.add_argument("--check", action="store_true")
    a = ap.parse_args()
    ex = {n: Exe(p) for n, p in (("Steam", a.steam), ("L", a.l), ("Epic", a.epic), ("EpicL", a.epicl))}
    lists = {n: list_site(x, n) for n, x in ex.items()}
    both = {n: box_sites(x, n) for n, x in ex.items()}
    kinds = sorted({s[1:] for l in both.values() for s in l})
    t = ["// written by tools/winmm_abi/engine_tables_sites.py from the four game exes. Do not edit by hand.",
         "constexpr uint32_t kListStock = 0x%X, kList = 0x%X;   // setting; the list holds this + 106" % (LIST, NEW_LIST),
         "constexpr uint32_t kBoxesStock = %d, kBoxes = %d;" % (CAP, NEW_CAP),
         "constexpr Kind kKinds[] = {   // stock constant, new constant, bytes"]
    t += ["\t{ 0x%X, 0x%X, %d }," % k for k in kinds]
    t.append("};")
    for name, l in both.items():
        t.append("constexpr uint32_t kList%s = 0x%07X;" % (name, lists[name]))
        t.append("constexpr Site kBoxSites%s[] = {   // %d sites: RVA of the constant, kind" % (name, len(l)))
        for j in range(0, len(l), 6):
            t.append("\t" + " ".join("{ 0x%07X, %d }," % (s[0], kinds.index(s[1:])) for s in l[j:j + 6]))
        t.append("};")
    new = "\n".join(t) + "\n"
    old = open(INC, encoding="utf-8").read() if os.path.exists(INC) else None
    if a.check:
        print("engine_tables_sites: " + ("same" if old == new else "DIFFERENT"))
        return 0 if old == new else 1
    open(INC, "w", encoding="utf-8", newline="\n").write(new)
    print("engine_tables_sites: %s" % ", ".join("%s %d" % (n, len(l)) for n, l in both.items()))
    return 0


if __name__ == "__main__":
    sys.exit(main())
