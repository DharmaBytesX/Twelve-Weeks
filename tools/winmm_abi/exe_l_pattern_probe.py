#!/usr/bin/env python3
"""exe_l_pattern_probe.py - run every scan pattern of winmm/src/engine/patterns.hpp on the game exes.

The source winmm finds part of the engine by byte signature (TO1_PATTERN, engine/memory.cpp takes the first match in
the module image). The other exes (tlou-ii-l.exe, Epic's two) have the same code at other addresses, so a signature that
holds an absolute displacement, a frame size or a call target can match on one exe only. This probe maps each exe the
way the loader does (sections at their RVAs) and reports per pattern:

  MISS <exes>   no match on these exes (a pattern that misses on Steam's tlou-ii.exe too is old, and not an error)
  MULTI         more than one match (the scanner takes the first one: check it is the wanted function)

    python tools/winmm_abi/exe_l_pattern_probe.py --game C:/Games/T2R-A [--epic DIR] [--all]

--game: folder with tlou-ii.exe and tlou-ii-l.exe (Steam). --epic: folder with Epic's two (tlou-ii.exe[.bin], tlou-ii-l.exe[.bin]).
Exit 1 when a pattern matches on Steam's tlou-ii.exe but not on one of the others. Needs pefile.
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
    return bytes(b), pe.FILE_HEADER.TimeDateStamp, pe.OPTIONAL_HEADER.SizeOfImage


def regex(sig):
    out = b""
    for tok in sig.split():
        out += b"." if tok.startswith("?") else re.escape(bytes([int(tok, 16)]))
    return re.compile(out, re.S)


def find(folder, name):
    for n in (name, name + ".bin"):
        if os.path.isfile(os.path.join(folder, n)):
            return os.path.join(folder, n)
    raise SystemExit("%s: no %s" % (folder, name))


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--game", required=True)
    ap.add_argument("--epic")
    ap.add_argument("--all", action="store_true")
    a = ap.parse_args()
    exes = [("steam", find(a.game, "tlou-ii.exe")), ("l", find(a.game, "tlou-ii-l.exe"))]
    if a.epic:
        exes += [("epic", find(a.epic, "tlou-ii.exe")), ("epicl", find(a.epic, "tlou-ii-l.exe"))]
    imgs = []
    for n, p in exes:
        b, ts, size = image(p)
        print("%-5s stamp %08x image %x" % (n, ts, size))
        imgs.append((n, b))
    pats = DECL.findall(open(PATTERNS, encoding="utf-8").read())
    bad = old = multi = 0
    for name, sig in pats:
        r = regex(sig)
        hits = [(n, [m.start() for m in r.finditer(b)][:3]) for n, b in imgs]
        miss = [n for n, h in hits if not h]
        many = any(len(h) > 1 for _, h in hits)
        new = bool(miss) and bool(hits[0][1])
        bad += new
        old += bool(miss) and not new
        multi += many
        flag = "MISS " + ",".join(miss) if miss else "MULTI" if many else ""
        if flag or a.all:
            print("%-22s %-50s %s" % (flag or "ok", name, "  ".join("%s %s" % (n, [hex(x) for x in h]) for n, h in hits)))
    print("%d patterns: %d miss on an exe where Steam's tlou-ii.exe matches, %d miss on Steam's tlou-ii.exe too, %d with more than one match"
          % (len(pats), bad, old, multi))
    return 1 if bad else 0


if __name__ == "__main__":
    sys.exit(main())
