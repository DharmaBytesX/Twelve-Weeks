#!/usr/bin/env python3
"""exe_l_rva.py - the address table of the source winmm for the game exes other than Steam's tlou-ii.exe.

Every exe RVA in winmm/src is a Steam tlou-ii.exe one written as T2R_RVA(0x...) (loader/exe-build.hpp). On Steam's
tlou-ii-l.exe and on Epic's two exes the loader looks it up in loader/exe-l-map.inc. This script:

  1. collects every T2R_RVA(0x...) literal of winmm/src (comments and strings skipped);
  2. checks that each has a row in tools/winmm_abi/exe_l_rva.tsv (steam, l, source of the row). exe_epic_rva.tsv and
     exe_epicl_rva.tsv hold the Epic tlou-ii.exe / tlou-ii-l.exe addresses the same way. They may have gaps (column 0):
     the winmm then does not run on that exe. --strict makes a gap an error;
  3. checks that no other hex literal of winmm/src from 1 MB to SizeOfImage (or an absolute 0x14... VA) is left bare
     unless exe_l_nonaddr.txt lists it (value, or file:value) - a new hook written as g_base + 0x... without T2R_RVA
     stops here (exe addresses below 1 MB need T2R_RVA by hand: none today but the .text start);
  4. writes loader/exe-l-map.inc with the rows in use, sorted (exe-build.cpp static_asserts the order).

    python tools/winmm_abi/exe_l_rva.py            write the .inc, exit 1 on any problem
    python tools/winmm_abi/exe_l_rva.py --check    report only

New rows: find the same function or global in tlou-ii-l.exe (the main repo's exe_l_map.py query, high confidence, or
by hand), then add the row to exe_l_rva.tsv. Scan patterns need no rows: patterns.hpp wildcards the bytes that differ
(check both exes with tools/winmm_abi/exe_l_pattern_probe.py).
"""
import argparse, os, re, sys

HERE = os.path.dirname(os.path.abspath(__file__))
ROOT = os.path.dirname(os.path.dirname(HERE))
SRC = os.path.join(ROOT, "winmm", "src")
TSV = os.path.join(HERE, "exe_l_rva.tsv")
EPIC = [("epic", os.path.join(HERE, "exe_epic_rva.tsv")), ("epicl", os.path.join(HERE, "exe_epicl_rva.tsv"))]
NONADDR = os.path.join(HERE, "exe_l_nonaddr.txt")
INC = os.path.join(SRC, "loader", "exe-l-map.inc")
BASE, SIZE = 0x140000000, 0x9A68000
LOW = 0x100000          # below 1 MB a literal is a struct offset / size / mask (the lowest exe address used is 0x342130)
LIT = re.compile(r"\b0[xX]([0-9a-fA-F]+)[uUlL]*\b")
WRAPPED = re.compile(r"T2R_RVA\(\s*0[xX]([0-9a-fA-F]+)[uUlL]*\s*\)")


def strip_c(text):
    """comments and string / char literal contents become spaces (positions and newlines kept)"""
    out, i, n = list(text), 0, len(text)
    while i < n:
        c = text[i]
        if c == "/" and i + 1 < n and text[i + 1] in "/*":
            j = (text.find("\n", i) if text[i + 1] == "/" else text.find("*/", i + 2))
            j = n if j < 0 else (j if text[i + 1] == "/" else j + 2)
            for k in range(i, j):
                if text[k] != "\n":
                    out[k] = " "
            i = j
        elif c in "\"'":
            if c == "'" and i > 0 and text[i - 1].isalnum():   # digit separator 1'000
                i += 1
                continue
            j = i + 1
            while j < n and text[j] != c and text[j] != "\n":
                j += 2 if text[j] == "\\" else 1
            for k in range(i + 1, min(j, n)):
                out[k] = " "
            i = j + 1
        else:
            i += 1
    return "".join(out)


def sources():
    for dp, _, fs in os.walk(SRC):
        for f in sorted(fs):
            if f.endswith((".cpp", ".hpp", ".h", ".c", ".inc")) and f not in ("exe-l-map.inc", "geo-slots-sites.inc", "actor-slots-sites.inc", "mesh-pools-sites.inc", "engine-tables-sites.inc"):   # generated, rows per exe
                p = os.path.join(dp, f)
                yield os.path.relpath(p, SRC).replace("\\", "/"), p


def load_rows(path=TSV):
    rows = {}
    if not os.path.exists(path):
        return rows
    for line in open(path, encoding="utf-8"):
        t = line.rstrip("\n").split("\t")
        if not t[0] or t[0].startswith("#") or t[0] == "steam":
            continue
        a, b = int(t[0], 16), int(t[1], 16)
        if a in rows and rows[a] != b:
            raise SystemExit("%s: two rows for %x" % (os.path.basename(path), a))
        rows[a] = b
    return rows


def load_nonaddr():
    """value / file:value = not an address; "rt file:value" = a tlou-ii.exe RVA the code passes through T2R_RVA at
    run time (a constant or data row), so it needs a row in the table too"""
    vals, pairs, rt = set(), set(), {}
    if os.path.exists(NONADDR):
        for line in open(NONADDR, encoding="utf-8"):
            t = line.split("#")[0].split()
            if not t:
                continue
            kind, spec = ("rt", t[1]) if t[0] == "rt" else ("", t[0])
            if ":" in spec:
                f, v = spec.rsplit(":", 1)
                pairs.add((f, int(v, 16)))
                if kind:
                    rt[int(v, 16)] = f
            else:
                vals.add(int(spec, 16))
    return vals, pairs, rt


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--check", action="store_true")
    ap.add_argument("--strict", action="store_true", help="a gap in an Epic column is an error")
    a = ap.parse_args()
    rows, (nonvals, nonpairs, rt) = load_rows(), load_nonaddr()
    epic = [(n, load_rows(p)) for n, p in EPIC]
    used, problems = {}, []
    for v, f in rt.items():
        if v not in rows:
            problems.append("exe_l_nonaddr.txt: rt %s:%x has no row in exe_l_rva.tsv" % (f, v))
        used.setdefault(v, f + " (run time)")
    for rel, p in sources():
        text = open(p, encoding="utf-8", errors="surrogateescape").read()
        code = strip_c(text)
        spans = []
        for m in WRAPPED.finditer(code):
            v = int(m.group(1), 16)
            ln = code.count("\n", 0, m.start()) + 1
            spans.append((m.start(1) - 2, m.end(1)))
            if v not in rows:
                problems.append("%s:%d: T2R_RVA(0x%x) has no row in exe_l_rva.tsv" % (rel, ln, v))
            used.setdefault(v, "%s:%d" % (rel, ln))
        for m in LIT.finditer(code):
            if any(s <= m.start() < e for s, e in spans):
                continue
            line = text.splitlines()[code.count("\n", 0, m.start())]
            if "TO1_PATTERN" in line:
                continue
            v = int(m.group(1), 16)
            rva = v - BASE if BASE <= v < BASE + SIZE else v
            if not (BASE <= v < BASE + SIZE or LOW <= v <= SIZE):
                continue
            if rva in nonvals or (rel, rva) in nonpairs:
                continue
            problems.append("%s:%d: 0x%x looks like a tlou-ii.exe address: wrap it in T2R_RVA (or list it in "
                            "exe_l_nonaddr.txt)" % (rel, code.count("\n", 0, m.start()) + 1, v))
    for n, r in epic:
        gaps = [v for v in sorted(used) if v not in r]
        print("exe_l_rva: %s: %d of %d addresses%s" % (n, len(used) - len(gaps), len(used),
              "" if not gaps else ", not supported (missing: %s%s)" % (" ".join("%x" % v for v in gaps[:6]), " ..." if len(gaps) > 6 else "")))
        if gaps and a.strict:
            problems.append("%s column has %d gaps" % (n, len(gaps)))
    for p in problems:
        print("exe_l_rva: " + p)
    if not a.check and not problems:
        body = ["// written by tools/winmm_abi/exe_l_rva.py from exe_l_rva.tsv: { Steam tlou-ii.exe, Steam tlou-ii-l.exe, Epic tlou-ii.exe, Epic tlou-ii-l.exe },",
                "// the rows winmm/src uses, sorted, 0 = no address yet. Do not edit by hand."]
        body += ["{ 0x%07X, 0x%07X, 0x%07X, 0x%07X },   // %s" % (v, rows[v], epic[0][1].get(v, 0), epic[1][1].get(v, 0), used[v]) for v in sorted(used)]
        new = "\n".join(body) + "\n"
        old = open(INC, encoding="utf-8").read() if os.path.exists(INC) else None
        if new != old:
            open(INC, "w", encoding="utf-8", newline="\n").write(new)
    print("exe_l_rva: %d T2R_RVA addresses, %d rows in the table, %d problems%s"
          % (len(used), len(rows), len(problems), "" if a.check or problems else ", wrote " + os.path.relpath(INC, ROOT)))
    return 1 if problems else 0


if __name__ == "__main__":
    sys.exit(main())
