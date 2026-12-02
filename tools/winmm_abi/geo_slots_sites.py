"""geo_slots_sites.py - the patch sites of winmm/src/loader/geo-slots.cpp (geometry table 5000 -> 8072 slots).

    python tools/winmm_abi/geo_slots_sites.py <Steam tlou-ii.exe> <Steam tlou-ii-l.exe> <Epic tlou-ii.exe> <Epic tlou-ii-l.exe> [--check]

Reads the four game exes (1.6.10721; needs capstone + numpy), finds every constant of the geometry table in the functions that use
it and writes winmm/src/loader/geo-slots-sites.inc. --check only compares with the file on disk. It stops when an exe has another
number of references to the table, other users of the shared bitmap helper, or another number of sites than the known build.
"""
import argparse
import bisect
import os
import re
import struct
import sys

import capstone
import numpy as np

HERE = os.path.dirname(os.path.abspath(__file__))
INC = os.path.join(os.path.dirname(os.path.dirname(HERE)), "winmm", "src", "loader", "geo-slots-sites.inc")
MD = capstone.Cs(capstone.CS_ARCH_X86, capstone.CS_MODE_64)

WORDS, NEW_WORDS = 0x4E, 0x7E                       # full bitmap qwords; one more byte follows
CAP, NEW_CAP = WORDS * 64 + 8, NEW_WORDS * 64 + 8   # 5000, 8072
BITMAP = 0x30D60
NEW_BITMAP = BITMAP + (NEW_CAP - CAP) * 40
LAST, NEW_LAST = BITMAP + WORDS * 8, NEW_BITMAP + NEW_WORDS * 8
SHIFT = NEW_LAST - LAST
FIELDS = {BITMAP: NEW_BITMAP, LAST: NEW_LAST}
for d in (0x30FD8, 0x30FE0, 0x31038, 0x31040, 0x31048, 0x31050, 0x31058, 0x31060, 0x31068, 0x3106C, 0x31070):
    FIELDS[d] = d + SHIFT
TABLE_OWN = r"\b0x(30d60|30fd0|30fd8|31038|31060|31068|3106c)\b"
COUNTS = {WORDS * 64: NEW_WORDS * 64, CAP: NEW_CAP, (WORDS + 1) * 8: (NEW_WORDS + 1) * 8, WORDS * 8: NEW_WORDS * 8}
# name -> (PE stamp, SizeOfImage, ResourceTable::Initialize fragment, bitmap helper, references to the table pointer, sites)
BUILDS = {"Steam": (0x687DF976, 0x9A68000, 0x1350ED0, 0x12E9A70, 34, 173),
          "L": (0x687DFAA4, 0x9AA0000, 0x1365060, 0x32BA10, 34, 166),
          "Epic": (0x687DF976, 0x9A6A000, 0x1353570, 0x12EC110, 34, 173),
          "EpicL": (0x687DFAA4, 0x9AA1000, 0x1367700, 0x32C650, 34, 166)}


def le(v):
    return struct.pack("<I", v)


class Exe:
    def __init__(self, path):
        f = open(path, "rb").read()
        pe = struct.unpack_from("<I", f, 0x3C)[0]
        self.stamp = struct.unpack_from("<I", f, pe + 8)[0]
        nsec, opt = struct.unpack_from("<H", f, pe + 6)[0], struct.unpack_from("<H", f, pe + 20)[0]
        m = bytearray(struct.unpack_from("<I", f, pe + 24 + 56)[0])
        for k in range(nsec):
            h = pe + 24 + opt + 40 * k
            vs, va, rs, ro = struct.unpack_from("<IIII", f, h + 8)
            n = min(rs, vs or rs)
            m[va:va + n] = f[ro:ro + n]
            if f[h:h + 8].rstrip(b"\0") == b".text":
                self.lo, self.hi = va, va + vs
        self.m = bytes(m)
        va, size = struct.unpack_from("<II", f, pe + 24 + 112 + 24)
        self.frags = sorted(x for x in (struct.unpack_from("<III", m, va + 12 * i) for i in range(size // 12)) if x[0])
        self.starts = [x[0] for x in self.frags]

    def frag(self, a):
        s, e, _ = self.frags[bisect.bisect_right(self.starts, a) - 1]
        return (s, e) if s <= a < e else None

    def leaf(self, a):
        s = e = a
        while self.m[s - 2:s] != b"\xcc\xcc":
            s -= 1
        while self.m[e:e + 2] != b"\xcc\xcc":
            e += 1
        return s, e

    def dis(self, r):
        return list(MD.disasm(self.m[r[0]:r[1]], r[0]))

    def relative(self, target):
        """places of a 4-byte displacement that points at target (as the last field of its instruction)"""
        out = []
        for off in range(4):
            n = (self.hi - 4 - self.lo - off) // 4
            a = np.frombuffer(self.m, "<i4", n, self.lo + off)
            i = np.arange(n, dtype=np.int64) * 4 + self.lo + off
            out += [int(x) for x in i[(i + 4 + a) == target]]
        return sorted(out)


def has(i, v):
    return le(v) in bytes(i.bytes) and re.search(r"\b%s\b" % hex(v), i.op_str) and "rip" not in i.op_str


def sites(x, name):
    stamp, size, init, helper, want_refs, want_sites = BUILDS[name]
    if (x.stamp, len(x.m)) != (stamp, size):
        sys.exit("%s: PE stamp %08x size %x, expected %08x %x" % (name, x.stamp, len(x.m), stamp, size))
    ranges = set()
    for d in FIELDS:
        k = x.lo - 1
        while (k := x.m.find(le(d), k + 1, x.hi)) >= 0:
            ranges.add(x.frag(k) or x.leaf(k))
    users = {}
    for r in ranges:
        l = x.dis(r)
        if any(re.search(TABLE_OWN, i.op_str) and any(has(i, d) for d in FIELDS) for i in l):
            users[r] = l
    out = set()
    for l in users.values():
        for i in l:
            b = bytes(i.bytes)
            for d, n in FIELDS.items():
                if has(i, d):
                    out.add((i.address + b.index(le(d)), d, n, 4))
            for d, n in COUNTS.items():
                if not has(i, d):
                    continue
                if d == WORDS * 8 and not re.match(r"mov \w+, qword ptr \[\w+ \+ 0x270\]$", "%s %s" % (i.mnemonic, i.op_str)):
                    continue                       # +0x270 of another struct
                out.add((i.address + b.rindex(le(d)), d, n, 4))
            if i.mnemonic == "cmp" and i.op_str.endswith(", 0x4e") and b[-1] == WORDS:
                out.add((i.address + len(b) - 1, WORDS, NEW_WORDS, 1))
    # the "first used slot" helper gets the bitmap as its argument
    for i in x.dis((helper, helper + 0x48)):
        b = bytes(i.bytes)
        if i.op_str == "rax, 0x4e":
            out.add((i.address + len(b) - 1, WORDS, NEW_WORDS, 1))
        for d in (WORDS * 8, WORDS * 64):
            if has(i, d):
                out.add((i.address + b.index(le(d)), d, COUNTS[d], 4))
    for a in x.relative(helper):
        if x.m[a - 1] in (0xE8, 0xE9) and x.frag(a) not in users:
            sys.exit("%s: the bitmap helper has another caller at %x" % (name, a))
    # every reference to the table pointer: known number
    l = x.dis(x.frag(init))
    k = next(k for k, i in enumerate(l) if i.op_str == "ecx, 0x31070")
    ptr = None
    for i in l[k:k + 26]:
        g = re.match(r"qword ptr \[rip \+ (0x[0-9a-f]+)\], rsi", i.op_str)
        if g:
            ptr = i.address + i.size + int(g.group(1), 16)
            break
    refs = len(x.relative(ptr))
    if refs != want_refs or len(out) != want_sites:
        sys.exit("%s: %d references (expected %d), %d sites (expected %d)" % (name, refs, want_refs, len(out), want_sites))
    return sorted(out)


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("steam")
    ap.add_argument("l")
    ap.add_argument("epic")
    ap.add_argument("epicl")
    ap.add_argument("--check", action="store_true")
    a = ap.parse_args()
    both = {n: sites(Exe(p), n) for n, p in (("Steam", a.steam), ("L", a.l), ("Epic", a.epic), ("EpicL", a.epicl))}
    kinds = sorted({s[1:] for l in both.values() for s in l})
    t = ["// written by tools/winmm_abi/geo_slots_sites.py from the four game exes. Do not edit by hand.",
         "constexpr uint32_t kSlotsStock = %d, kSlots = %d;" % (CAP, NEW_CAP),
         "constexpr Kind kKinds[] = {   // stock constant, new constant, bytes"]
    t += ["\t{ 0x%X, 0x%X, %d }," % k for k in kinds]
    t.append("};")
    for name, l in both.items():
        t.append("constexpr Site kSites%s[] = {   // %d sites: RVA of the constant, kind" % (name, len(l)))
        for j in range(0, len(l), 6):
            t.append("\t" + " ".join("{ 0x%07X, %d }," % (s[0], kinds.index(s[1:])) for s in l[j:j + 6]))
        t.append("};")
    new = "\n".join(t) + "\n"
    old = open(INC, encoding="utf-8").read() if os.path.exists(INC) else None
    if a.check:
        print("geo_slots_sites: " + ("same" if old == new else "DIFFERENT"))
        return 0 if old == new else 1
    open(INC, "w", encoding="utf-8", newline="\n").write(new)
    print("geo_slots_sites: %s" % ", ".join("%s %d sites" % (n, len(l)) for n, l in both.items()))
    return 0


if __name__ == "__main__":
    sys.exit(main())
