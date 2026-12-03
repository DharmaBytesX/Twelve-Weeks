"""actor_slots_sites.py - the patch sites of winmm/src/loader/actor-slots.cpp (actor lines per level 512 -> 896).

    python tools/winmm_abi/actor_slots_sites.py <Steam tlou-ii.exe> <Steam tlou-ii-l.exe> <Epic tlou-ii.exe> <Epic tlou-ii-l.exe> [--check]

Reads the four game exes (1.6.10721; needs capstone + numpy), finds LevelDef::ReadTxtFile by its "actor %128s" text and writes
winmm/src/loader/actor-slots-sites.inc. --check only compares with the file on disk. It stops when the function does not look like
the known one: every use of the two arrays, of the counter's limit and of the frame size must be found, and nothing else may touch them.
"""
import argparse
import os
import re
import struct
import sys

from geo_slots_sites import Exe

HERE = os.path.dirname(os.path.abspath(__file__))
INC = os.path.join(os.path.dirname(os.path.dirname(HERE)), "winmm", "src", "loader", "actor-slots-sites.inc")

OLD, NEW = 0x200, 0x380
ROOM = 0x390                       # entries of each new array: the engine's check lets index NEW through
GROW = 2 * ROOM * 8                # bytes the frame grows by, both arrays live there
assert GROW % 0x80 == 0


def sites(x, name):
    s = x.m.find(b"\0actor %128s\0") + 1
    ref = x.relative(s)
    if len(ref) != 1:
        sys.exit("%s: %d references to the actor line's text" % (name, len(ref)))
    frag = x.frag(ref[0])
    ins = x.dis(frag)
    if ins[-1].address + ins[-1].size != frag[1]:
        sys.exit("%s: the function was not read to its end" % name)
    T = ["%s %s" % (i.mnemonic, i.op_str) for i in ins]
    out = []

    def find(pat, n):
        l = [(re.match(pat, t), i) for t, i in zip(T, ins)]
        l = [(g, i) for g, i in l if g]
        if len(l) != n:
            sys.exit("%s: %d x %s, expected %d" % (name, len(l), pat, n))
        return l

    def site(i, old, new, width=4):
        b, v = bytes(i.bytes), struct.pack("<i", old)[:width]
        if b.count(v) != 1:
            sys.exit("%s: %x does not hold %x once" % (name, i.address, old))
        out.append((i.address + b.index(v), old, new, width))

    # frame: rbp hangs on the top of the frame, rsp on its bottom. The gap that opens between the two holds the new arrays
    (g, i0), = find(r"mov eax, (0x6[0-9a-f]{3})$", 1)
    frame = int(g.group(1), 16)
    (g, _), = find(r"lea rbp, \[rsp - (0x[0-9a-f]+)\]$", 1)
    below = frame - int(g.group(1), 16)                       # rbp - rsp
    site(i0, frame, frame + GROW)
    site(find(r"add rsp, %s$" % hex(frame), 1)[0][1], frame, frame + GROW)
    offs = [(int(m.group(1), 16), i) for t, i in zip(T, ins) for m in [re.search(r"\[rsp \+ (0x[0-9a-f]+)\]", t)] if m]
    far = [(o, i) for o, i in offs if o >= below - 0x80]
    if len(far) != 1 or far[0][0] < frame:
        sys.exit("%s: rsp offsets into the frame's upper part: %s" % (name, [hex(o) for o, _ in far]))
    save = far[0][0]
    site(far[0][1], save, save + GROW)
    if any(re.search(r"\[rsp \+ r", t) for t in T):
        sys.exit("%s: an indexed access near the gap" % name)
    # (the package names are indexed from rbp - 0x28 upwards)
    deep = max(int(m.group(1), 16) for t in T for m in [re.search(r"\[rbp (?:\+ r\w+(?:\*\d)? )?- (0x[0-9a-f]+)\]", t)] if m)
    if deep > 0x80:
        sys.exit("%s: a local at rbp-%x reaches into the gap" % (name, deep))

    # arrays: [rbp + reg*8 + B] is written twice (the name), [rbp + reg*8 + A] once (the id), A + 0x1000 == B
    use = {}
    for t, i in zip(T, ins):
        m = re.match(r"mov qword ptr \[rbp \+ r\w+\*8 \+ (0x[0-9a-f]+)\], r\w+$", t)
        if m:
            use.setdefault(int(m.group(1), 16), []).append(i)
    cand = [a for a in use if len(use[a]) == 1 and len(use.get(a + OLD * 8, ())) == 2]
    if len(cand) != 1:
        sys.exit("%s: actor arrays not found: %s" % (name, {hex(k): len(v) for k, v in use.items()}))
    A = cand[0]
    B = A + OLD * 8
    na = -(0x80 + GROW)
    nb = na + ROOM * 8
    site(use[A][0], A, na)
    for i in use[B]:
        site(i, B, nb)
    i = find(r"lea r\w+, \[rbp \+ %s\]$" % hex(A), 1)[0][1]
    site(i, A, na)
    k = ins.index(i)
    rd = [j for j in ins[k:k + 12] if re.search(r"\[r\w+ \+ %s\]$" % hex(OLD * 8), j.op_str)]
    if len(rd) != 1:
        sys.exit("%s: the read of the second array" % name)
    site(rd[0], OLD * 8, ROOM * 8)
    for d, n in ((A, 2), (B, 2)):
        have = sum(1 for t in T if re.search(r"\[rbp \+ (r\w+\*8 \+ )?%s\]" % hex(d), t))
        if have != n:
            sys.exit("%s: %d uses of rbp+%x, expected %d" % (name, have, d, n))

    # the limit: cmp [counter], 0x200 / jle, twice, each with the number of its message
    k = ins.index(use[B][0])
    m = re.match(r"movsxd r\w+, dword ptr (\[rbp - 0x[0-9a-f]+\])", T[k - 1])
    if not m:
        sys.exit("%s: the counter" % name)
    for _, i in find(r"cmp dword ptr %s, 0x200$" % re.escape(m.group(1)), 2):
        site(i, OLD, NEW)
        k = ins.index(i)
        if ins[k + 1].mnemonic != "jle":
            sys.exit("%s: %x is not followed by jle" % (name, i.address))
        msg = [j for j, t in zip(ins[k:k + 40], T[k:k + 40]) if t == "mov r9d, 0x200"]
        if not msg:
            sys.exit("%s: the message's number" % name)
        site(msg[0], OLD, NEW)

    # unwind data (stack walks through the function: crash records): its frame size and the saved register's place
    info = next(u for s0, _, u in x.frags if s0 == frag[0])
    ncode, freg = x.m[info + 2], x.m[info + 3] & 15
    k, done = 0, []
    while k < ncode:
        o = info + 4 + 2 * k
        op, oi = x.m[o + 1] & 15, x.m[o + 1] >> 4
        v = struct.unpack_from("<H", x.m, o + 2)[0] * 8
        if (op, oi, v) == (1, 0, frame):
            out.append((o + 2, frame // 8, (frame + GROW) // 8, 2))
            done.append("frame")
        if (op, v) == (4, save):
            out.append((o + 2, save // 8, (save + GROW) // 8, 2))
            done.append("save")
        k += {0: 1, 1: 3 if oi else 2, 2: 1, 3: 1, 4: 2, 5: 3, 8: 2, 9: 3, 10: 1}[op]
    if sorted(done) != ["frame", "save"] or freg or sum(1 for _, _, u in x.frags if u == info) != 1:
        sys.exit("%s: unwind data: %s, frame register %x" % (name, done, freg))
    print("%s: ReadTxtFile %x, frame %x, arrays rbp+%x / rbp+%x, %d sites" % (name, frag[0], frame, A, B, len(out)))
    if len(out) != 14 or len({s[0] for s in out}) != 14:
        sys.exit("%s: %d sites, expected 14" % (name, len(out)))
    return sorted(out)


def main():
    ap = argparse.ArgumentParser()
    for n in ("steam", "l", "epic", "epicl"):
        ap.add_argument(n)
    ap.add_argument("--check", action="store_true")
    a = ap.parse_args()
    both = {n: sites(Exe(p), n) for n, p in (("Steam", a.steam), ("L", a.l), ("Epic", a.epic), ("EpicL", a.epicl))}
    kinds = sorted({s[1:] for l in both.values() for s in l})
    t = ["// written by tools/winmm_abi/actor_slots_sites.py from the four game exes. Do not edit by hand.",
         "constexpr uint32_t kActorsStock = %d, kActors = %d;" % (OLD, NEW),
         "constexpr Kind kKinds[] = {   // stock constant, new constant, bytes"]
    t += ["\t{ 0x%X, 0x%X, %d }," % (o, n & (0xFFFFFFFF if w == 4 else 0xFFFF), w) for o, n, w in kinds]
    t.append("};")
    for name, l in both.items():
        t.append("constexpr Site kSites%s[] = {   // %d sites: RVA of the constant, kind" % (name, len(l)))
        for j in range(0, len(l), 6):
            t.append("\t" + " ".join("{ 0x%07X, %d }," % (s[0], kinds.index(s[1:])) for s in l[j:j + 6]))
        t.append("};")
    new = "\n".join(t) + "\n"
    old = open(INC, encoding="utf-8").read() if os.path.exists(INC) else None
    if a.check:
        print("actor_slots_sites: " + ("same" if old == new else "DIFFERENT"))
        return 0 if old == new else 1
    open(INC, "w", encoding="utf-8", newline="\n").write(new)
    return 0


if __name__ == "__main__":
    sys.exit(main())
