#!/usr/bin/env python3
"""exe_l_pattern_probe.py - run every scan pattern of winmm/src/engine/patterns.hpp on tlou-ii.exe and tlou-ii-l.exe.

The source winmm finds part of the engine by byte signature (TO1_PATTERN, engine/memory.cpp takes the first match in
the module image). tlou-ii-l.exe (the no-AVX2 build Steam starts on older CPUs) has the same code at other addresses,
so a signature that holds an absolute displacement, a frame size or a call target can match on one exe only. This
probe maps both exes the way the loader does (sections at their RVAs) and reports per pattern:

  MISS-STEAM / MISS-L   no match on that exe
  MULTI                 more than one match (the scanner takes the first one: check it is the wanted function)

    python tools/winmm_abi/exe_l_pattern_probe.py --game C:/Games/T2R-A
    python tools/winmm_abi/exe_l_pattern_probe.py --game C:/Games/T2R-A --all     every pattern with its hits

Exit 1 when a pattern matches on tlou-ii.exe but not on tlou-ii-l.exe (a pattern that misses on both is reported
but is not new: NdDevMenu_DMENU_Menu_DeferDeleteAllItems misses on both exes today). Needs pefile.
"""
import argparse, os, re, sys

HERE = os.path.dirname(os.path.abspath(__file__))
ROOT = os.path.dirname(os.path.dirname(HERE))
PATTERNS = os.path.join(ROOT, "winmm", "src", "engine", "patterns.hpp")
DECL = re.compile(r'TO1_PATTERN\(\s*(\w+)\s*,\s*L"([^"]*)"')


def image(path):
    import pefile
    pe = pefile.PE(path, fast_load=True)
    b = bytearray(pe.OPTIONAL_HEADER.SizeOfImage)
    b[:len(pe.header)] = pe.header
    for s in pe.sections:
        d = s.get_data()
        b[s.VirtualAddress:s.VirtualAddress + len(d)] = d
    return bytes(b), pe.FILE_HEADER.TimeDateStamp


def regex(sig):
    out = b""
    for tok in sig.split():
        out += b"." if tok.startswith("?") else re.escape(bytes([int(tok, 16)]))
    return re.compile(out, re.S)


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--game", required=True, help="folder with tlou-ii.exe and tlou-ii-l.exe")
    ap.add_argument("--all", action="store_true")
    a = ap.parse_args()
    steam, ts = image(os.path.join(a.game, "tlou-ii.exe"))
    lexe, tl = image(os.path.join(a.game, "tlou-ii-l.exe"))
    print("tlou-ii.exe %08x, tlou-ii-l.exe %08x" % (ts, tl))
    pats = DECL.findall(open(PATTERNS, encoding="utf-8").read())
    bad = both = multi = 0
    for name, sig in pats:
        r = regex(sig)
        ha = [m.start() for m in r.finditer(steam)][:3]
        hb = [m.start() for m in r.finditer(lexe)][:3]
        flag = ("MISS-BOTH" if not ha and not hb else "MISS-STEAM" if not ha else "MISS-L" if not hb else
                "MULTI" if len(ha) > 1 or len(hb) > 1 else "")
        bad += flag == "MISS-L"
        both += flag == "MISS-BOTH"
        multi += flag == "MULTI"
        if flag or a.all:
            print("%-10s %-58s steam %s  l %s" % (flag or "ok", name, [hex(x) for x in ha], [hex(x) for x in hb]))
    print("%d patterns: %d miss on tlou-ii-l.exe only, %d miss on both, %d with more than one match"
          % (len(pats), bad, both, multi))
    return 1 if bad else 0


if __name__ == "__main__":
    sys.exit(main())
