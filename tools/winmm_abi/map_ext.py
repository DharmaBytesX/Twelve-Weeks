"""Propose a source-build symbol for every winmm address the ext uses (re/winmm-source-build.md, part 2).

  python tools/winmm_abi/map_ext.py <src winmm.dll> <src winmm.pdb> <v1.08 winmm.dll> <ext_uses.json> [--json out] [--text out]

compare_winmm.py pairs source functions with v1.08 functions. This tool goes one level deeper: for every pair it
aligns the two instruction streams (normalized tokens, difflib) and, inside the equal runs, lines up
  * direct call / jmp targets            -> evidence that v1.08 function X is source function Y,
  * rip-relative operands (data / code)   -> evidence that v1.08 object X is source object Y (same operand slot).
New function pairs from those votes are aligned again until nothing changes. Then every ext address gets:
  FUNC   the address starts a v1.08 function: the paired source function (PDB name, module = its TU);
  DATA   a .data / .rdata address: the source object the aligned operands point at (PDB global covering it);
  CODE   the address is inside a v1.08 function (a code site: byte check / mid-function hook / return address):
         the containing function and its source pair, for the source-side replacement;
  NONE   nothing found (no aligned use).
Each proposal carries its vote count and the v1.08 functions the votes came from, as evidence for abi_map.txt.
Nothing is written into abi_map.txt by this tool: rows are added by hand after checking the proposal.
"""
import argparse
import bisect
import collections
import difflib
import json
import os
import re
import subprocess
import sys

HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, HERE)
import compare_winmm as cw  # noqa: E402


def instrs(img, b, e):
    """-> [(token, call/jmp target or None, rip target or None)] (tokens as compare_winmm.normalize makes them)"""
    out = []
    for ins in img.md.disasm(img.read(b, e - b), b):
        op = ins.op_str
        rip = None
        m = cw.RIP.search(op)
        if m:
            rip = ins.address + ins.size + int(m.group(2), 16) * (1 if m.group(1) == "+" else -1)
            if rip in img.imports:
                cls = "imp:" + img.imports[rip]
            else:
                s = img.cstring(rip) if img.sec(rip) in (".rdata", ".data") else None
                cls = ("str:" + s) if s is not None else {".text": "code", ".rdata": "rdata", ".data": "data", None: "abs"}.get(img.sec(rip), "other")
            op = op[:m.start()] + "[" + cls + "]" + op[m.end():]
        tgt = None
        if (ins.mnemonic in ("call", "jmp") or ins.mnemonic.startswith("j")) and op.startswith("0x"):
            t = int(op, 16)
            if ins.mnemonic == "call" or not (b <= t < e):
                tgt = t
                op = "<fn>"
            else:
                op = "<+jmp>"
        op = re.sub(r"0x[0-9a-f]{8,}", "<addr>", op)
        op = cw.STACK.sub("<stk>", op)
        out.append((ins.mnemonic + " " + op, tgt, rip))
    return out


def pdb_data(pdb, img):
    """-> sorted [(va, name, module)] of the PDB's global / static data symbols"""
    txt = subprocess.run([cw.PDBUTIL, "dump", "-symbols", "-globals", pdb], capture_output=True, text=True, errors="replace").stdout
    out = {}
    mod = ""
    name = None
    for line in txt.splitlines():
        mm = re.match(r"\s*Mod \d+ \| `(.*)`", line)
        if mm:
            mod = mm.group(1)
            continue
        m = re.search(r"S_(?:G|L)DATA32 \[size = \d+\] `(.*)`", line)
        if m:
            name = m.group(1)
            continue
        m = re.search(r"addr = (\d{4}):(\d+)", line)
        if m and name:
            si, off = int(m.group(1)), int(m.group(2))
            if 1 <= si <= len(img.secs):
                va = img.secs[si - 1][1] + off
                if va not in out or (out[va][1] == "" and mod):
                    out[va] = (name, mod)
        name = None
    return sorted((va, n, m) for va, (n, m) in out.items())


def mod_of(mod):
    """object file path -> source path relative to winmm/src (or the library name)"""
    m = re.search(r"tlou-ii-mp\.dir[\\/]src[\\/](.*)\.obj$", mod)
    return ("src/" + m.group(1).replace("\\", "/")) if m else os.path.basename(mod)


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("src")
    ap.add_argument("pdb")
    ap.add_argument("ref")
    ap.add_argument("uses")
    ap.add_argument("--json")
    ap.add_argument("--text")
    a = ap.parse_args()

    s_img, r_img = cw.Image(a.src), cw.Image(a.ref)
    names = cw.pdb_functions(a.pdb, s_img)
    for va, (nm, sz, _own) in names.items():
        if va not in s_img.funcs and sz:
            s_img.funcs[va] = va + sz
    r_img.add_call_targets()
    src, ref = cw.analyse(s_img, names), cw.analyse(r_img)
    base_pairs = cw.pair(src, ref)                     # src start -> (ref start, how)
    r2s = {r: s for s, (r, _h) in base_pairs.items()}
    how = {r: h for s, (r, h) in base_pairs.items()}

    # module of every source function (PDB procedures)
    txt = subprocess.run([cw.PDBUTIL, "dump", "-symbols", a.pdb], capture_output=True, text=True, errors="replace").stdout
    fmod, mod, nm = {}, "", None
    for line in txt.splitlines():
        mm = re.match(r"\s*Mod \d+ \| `(.*)`", line)
        if mm:
            mod = mm.group(1)
            continue
        m = re.search(r"S_(?:G|L)PROC32(?:_ID)? \[size = \d+\] `(.*)`", line)
        if m:
            nm = m.group(1)
            continue
        m = re.search(r"addr = (\d{4}):(\d+)", line)
        if m and nm:
            si, off = int(m.group(1)), int(m.group(2))
            if 1 <= si <= len(s_img.secs):
                fmod.setdefault(s_img.secs[si - 1][1] + off, mod_of(mod))
        nm = None

    cache = {}

    def ins_of(img, f, key):
        if key not in cache:
            cache[key] = instrs(img, f["start"], f["end"])
        return cache[key]

    data_votes = collections.defaultdict(collections.Counter)    # ref va -> Counter(src va)
    data_from = collections.defaultdict(set)                     # ref va -> ref functions whose alignment voted
    func_votes = collections.defaultdict(collections.Counter)
    aligned = set()
    rounds = 0
    while True:
        rounds += 1
        todo = [r for r in r2s if r not in aligned]
        if not todo:
            break
        for r in todo:
            aligned.add(r)
            s = r2s[r]
            ri, si = ins_of(r_img, ref[r], ("r", r)), ins_of(s_img, src[s], ("s", s))
            sm = difflib.SequenceMatcher(None, [t for t, _, _ in ri], [t for t, _, _ in si], autojunk=False)
            for tag, i1, i2, j1, j2 in sm.get_opcodes():
                if tag != "equal":
                    continue
                for k in range(i2 - i1):
                    _, rt, rr = ri[i1 + k]
                    _, st, sr = si[j1 + k]
                    if rt is not None and st is not None:
                        func_votes[rt][st] += 1
                    if rr is not None and sr is not None:
                        data_votes[rr][sr] += 1
                        data_from[rr].add(r)
        # new function pairs: a v1.08 callee with one clear source target
        new = 0
        used_s = set(r2s.values())
        for rt, c in func_votes.items():
            if rt in r2s or rt not in ref:
                continue
            (st, n), *rest = c.most_common(2) + [(None, 0)]
            if st in src and st not in used_s and n >= 1 and (not rest or rest[0][1] < n):
                r2s[rt] = st
                how[rt] = "aligned-call"
                used_s.add(st)
                new += 1
        if not new:
            break

    # code targets reached through rip (lea of a function, jump tables): treat like calls
    for rr, c in data_votes.items():
        if r_img.sec(rr) == ".text" and rr in ref and rr not in r2s:
            st, n = c.most_common(1)[0]
            if st in src:
                r2s[rr] = st
                how[rr] = "aligned-lea"

    rstarts = sorted(ref)
    ddat = pdb_data(a.pdb, s_img)
    dvas = [d[0] for d in ddat]

    def ref_func_of(va):
        i = bisect.bisect_right(rstarts, va) - 1
        if i >= 0 and va < ref[rstarts[i]]["end"]:
            return rstarts[i]
        return None

    def src_data_of(va):
        i = bisect.bisect_right(dvas, va) - 1
        return ddat[i] if i >= 0 else None

    uses = json.load(open(a.uses))
    uses = uses.get("winmm", uses)
    rows = []
    for key, e in sorted(uses.items(), key=lambda kv: int(kv[0], 16)):
        va = int(key, 16)
        row = dict(old=key, section=e.get("section"), primary=e.get("primary"), uses=e.get("uses"), files=e.get("files"))
        sec = r_img.sec(va)
        f = ref_func_of(va) if sec == ".text" else None
        if f is not None and va == f:
            s = r2s.get(f)
            row.update(kind="FUNC", src=hex(s) if s else None, name=src[s]["name"] if s else None, tu=fmod.get(s) if s else None,
                       how=how.get(f), same=(src[s]["h"] == ref[f]["h"]) if s else None)
        elif f is not None:
            s = r2s.get(f)
            row.update(kind="CODE", func=hex(f), off=hex(va - f), src_func=hex(s) if s else None,
                       src_name=src[s]["name"] if s else None, tu=fmod.get(s) if s else None, how=how.get(f))
        elif sec in (".data", ".rdata"):
            c = data_votes.get(va)
            if c:
                sv, n = c.most_common(1)[0]
                d = src_data_of(sv)
                row.update(kind="DATA", src=hex(sv), votes=n, other=len(c) - 1, sym=d[1] if d else None,
                           sym_off=hex(sv - d[0]) if d else None, tu=mod_of(d[2]) if d else None,
                           evidence=sorted(hex(x) for x in data_from[va])[:6])
            else:
                # nearest aligned lower address: the ext may name a field inside an object the code addresses by its base
                lower = [x for x in data_votes if x <= va and va - x < 0x40000 and r_img.sec(x) == sec]
                if lower:
                    x = max(lower)
                    sv, n = data_votes[x].most_common(1)[0]
                    d = src_data_of(sv + (va - x))
                    row.update(kind="DATA?", base_old=hex(x), base_src=hex(sv), field=hex(va - x), votes=n,
                               sym=d[1] if d else None, sym_off=hex(sv + (va - x) - d[0]) if d else None, tu=mod_of(d[2]) if d else None)
                else:
                    row.update(kind="NONE")
        else:
            row.update(kind="NONE")
        rows.append(row)

    cnt = collections.Counter(r["kind"] for r in rows)
    mapped = collections.Counter(r["kind"] for r in rows if (r["kind"] == "FUNC" and r.get("src")) or r["kind"] in ("DATA",))
    print(f"alignment rounds {rounds}; function pairs {len(base_pairs)} -> {len(r2s)}; ext addresses {len(rows)}: {dict(cnt)}; "
          f"with a source proposal: {dict(mapped)}")
    if a.json:
        with open(a.json, "w") as fh:
            json.dump(rows, fh, indent=1)
    if a.text:
        with open(a.text, "w") as fh:
            for r in rows:
                if r["kind"] == "FUNC":
                    fh.write(f"{r['old']} FUNC  {r['primary']:<10} -> {r['src']} {r['name']} [{r['tu']}] ({r['how']}{', same code' if r.get('same') else ''})\n")
                elif r["kind"] == "CODE":
                    fh.write(f"{r['old']} CODE  {r['primary']:<10} in {r['func']}+{r['off']} -> {r['src_func']} {r['src_name']} [{r['tu']}]\n")
                elif r["kind"] == "DATA":
                    fh.write(f"{r['old']} DATA  {r['primary']:<10} -> {r['src']} {r['sym']}+{r['sym_off']} [{r['tu']}] votes {r['votes']} (+{r['other']} other) from {r['evidence']}\n")
                elif r["kind"] == "DATA?":
                    fh.write(f"{r['old']} DATA? {r['primary']:<10} = {r['base_old']}+{r['field']} -> {r['sym']}+{r['sym_off']} [{r['tu']}] votes {r['votes']}\n")
                else:
                    fh.write(f"{r['old']} NONE  {r['primary']:<10} {r['section']} files {list((r.get('files') or {}).keys())[:4]}\n")
    return 0


if __name__ == "__main__":
    sys.exit(main())
