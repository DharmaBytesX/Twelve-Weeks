"""mesh_pools_sites.py - the patch sites of winmm/src/loader/mesh-pools.cpp (skinning models 16384 -> 32768).

    python tools/winmm_abi/mesh_pools_sites.py <Steam tlou-ii.exe> <Steam tlou-ii-l.exe> <Epic tlou-ii.exe> <Epic tlou-ii-l.exe> [--check]

The engine makes its mesh pools (ArrayAllocator<T>) at boot in one function, one call per pool: r9d = elements, [rsp+30] = memory id
0x48, r8d = 16, then a call of that pool's Initialize. Initialize sizes the elements and both bitmaps from r9, nothing else knows the
number. The skinning model pool is the third call. This script finds that function in the four game exes (1.6.10721; needs capstone +
numpy), checks every pool's size and that the Initialize called there names SkinningModel, and writes mesh-pools-sites.inc.
--check only compares with the file on disk.
"""
import argparse
import os
import re
import struct
import sys

from geo_slots_sites import Exe

HERE = os.path.dirname(os.path.abspath(__file__))
INC = os.path.join(os.path.dirname(os.path.dirname(HERE)), "winmm", "src", "loader", "mesh-pools-sites.inc")
OLD, NEW = 0x4000, 0x8000
# vertex streams, adjacency infos, skinning models, submesh models, mesh instances, input element descs, layouts, command signatures
SIZES = [0x30000, 0x400, OLD, 0x10000, 0x2800, 0x400, 0x100, 0x400]


def site(x, name):
    pat = re.compile(rb"\x41\xb9(....)\xc7\x44\x24\x30\x48\0\0\0\x41\xb8\x10\0\0\0", re.S)
    hits = [(m.start(), struct.unpack("<I", m.group(1))[0]) for m in pat.finditer(x.m, x.lo, x.hi)]
    at = [i for i in range(len(hits)) if [v for _, v in hits[i:i + 8]] == SIZES]
    if len(at) != 1:
        sys.exit("%s: pool set-up found %d times" % (name, len(at)))
    a = hits[at[0] + 2][0]
    ins = x.dis((a, a + 64))
    call = [i for i in ins[:6] if i.mnemonic == "call"]
    if len(call) != 1 or not any(i.mnemonic == "lea" and i.op_str.startswith("rcx, [rip") for i in ins[:6]):
        sys.exit("%s: the skinning model call" % name)
    init = int(call[0].op_str, 16)
    txt = []
    for i in x.dis((init, init + 0x1e5)):
        m = re.search(r"rip ([+-]) (0x[0-9a-f]+)", i.op_str)
        if i.mnemonic == "lea" and m:
            t = i.address + i.size + int(m.group(2), 16) * (1 if m.group(1) == "+" else -1)
            txt.append(x.m[t:t + 80].split(b"\0")[0])
    if b"ArrayAllocator<class SkinningModel>::Initialize" not in txt:
        sys.exit("%s: %x is not the skinning model pool's Initialize" % (name, init))
    print("%s: pool set-up %x, skinning models at %x, Initialize %x" % (name, hits[at[0]][0], a, init))
    return a + 2


def main():
    ap = argparse.ArgumentParser()
    for n in ("steam", "l", "epic", "epicl"):
        ap.add_argument(n)
    ap.add_argument("--check", action="store_true")
    a = ap.parse_args()
    t = ["// written by tools/winmm_abi/mesh_pools_sites.py from the four game exes. Do not edit by hand.",
         "constexpr uint32_t kSkinStock = 0x%X, kSkin = 0x%X;" % (OLD, NEW),
         "// RVA of the skinning model pool's size (u32)"]
    for n, p in (("Steam", a.steam), ("L", a.l), ("Epic", a.epic), ("EpicL", a.epicl)):
        t.append("constexpr uint32_t kSite%s = 0x%07X;" % (n, site(Exe(p), n)))
    new = "\n".join(t) + "\n"
    old = open(INC, encoding="utf-8").read() if os.path.exists(INC) else None
    if a.check:
        print("mesh_pools_sites: " + ("same" if old == new else "DIFFERENT"))
        return 0 if old == new else 1
    open(INC, "w", encoding="utf-8", newline="\n").write(new)
    return 0


if __name__ == "__main__":
    sys.exit(main())
