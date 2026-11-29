"""Function-by-function compare of a source-built winmm.dll against a v1.08 image (re/winmm-source-build.md, step 2).

  python tools/winmm_abi/compare_winmm.py <source winmm.dll> <winmm.pdb> <reference winmm.dll> [--json out.json] [--list N]

The source build (build_winmm.py --debug-info) names its functions through its PDB (llvm-pdbutil). The reference image
has no symbols: its functions come from .pdata plus direct call targets. Every function is disassembled (capstone) and
normalized: registers, mnemonics and plain immediates kept; rip-relative operands become what they point at (string
literal text, import name, or a data/code class); call / jmp targets become a placeholder. Functions are then paired:
  1. identical normalized code that is unique on both sides,
  2. the same set of string literals (unique on both sides),
  3. through the call graph of paired functions (callees in the same order),
and every pair is scored (1.0 = same normalized code). The report lists per source function: identical, changed
(with the similarity), or unpaired; changed and unpaired functions are the ones to explain.
"""
import argparse
import collections
import difflib
import hashlib
import json
import os
import re
import struct
import subprocess
import sys

import capstone
import pefile

HERE = os.path.dirname(os.path.abspath(__file__))
TOOLS = os.environ.get("T2R_TOOLS", os.path.join(os.path.expanduser("~"), "t2r-tools"))
PDBUTIL = os.path.join(TOOLS, "llvm", "clang+llvm-19.1.7-x86_64-pc-windows-msvc", "bin", "llvm-pdbutil.exe")
RIP = re.compile(r"\[rip ([+-]) (0x[0-9a-f]+)\]")
STACK = re.compile(r"\[(?:rsp|rbp)[^\]]*\]|<[^>]*>|\[[a-z]+:[^\]]*\]")
CONST = re.compile(r"(?<![\w:])(0x[0-9a-f]+|\d+)(?![\w])")


class Image:
    def __init__(self, path):
        self.path = path
        self.pe = pefile.PE(path, fast_load=True)
        self.pe.parse_data_directories([pefile.DIRECTORY_ENTRY["IMAGE_DIRECTORY_ENTRY_IMPORT"],
                                        pefile.DIRECTORY_ENTRY["IMAGE_DIRECTORY_ENTRY_EXCEPTION"]])
        self.base = self.pe.OPTIONAL_HEADER.ImageBase
        self.data = open(path, "rb").read()
        self.secs = [(s.Name.rstrip(b"\0").decode(), self.base + s.VirtualAddress, self.base + s.VirtualAddress + s.Misc_VirtualSize, s)
                     for s in self.pe.sections]
        text = next(s for s in self.secs if s[0] == ".text")
        self.text_lo, self.text_hi = text[1], text[2]
        self.imports = {}
        for d in getattr(self.pe, "DIRECTORY_ENTRY_IMPORT", []):
            for imp in d.imports:
                self.imports[imp.address] = f"{d.dll.decode().lower()}!{(imp.name or b'#%d' % imp.ordinal).decode()}"
        self.funcs = {}
        for rf in getattr(self.pe, "DIRECTORY_ENTRY_EXCEPTION", []):
            b, e = self.base + rf.struct.BeginAddress, self.base + rf.struct.EndAddress
            if self.text_lo <= b < self.text_hi and (b not in self.funcs or self.funcs[b] < e):
                self.funcs[b] = e
        self.md = capstone.Cs(capstone.CS_ARCH_X86, capstone.CS_MODE_64)

    def sec(self, va):
        for name, lo, hi, _ in self.secs:
            if lo <= va < hi:
                return name
        return None

    def read(self, va, n):
        for _, lo, hi, s in self.secs:
            if lo <= va < hi:
                off = s.PointerToRawData + (va - lo)
                if va - lo >= s.SizeOfRawData:
                    return b"\0" * n
                return self.data[off:off + n]
        return b""

    def cstring(self, va):
        b = self.read(va, 200)
        z = b.find(b"\0")
        s = b[:z] if z >= 0 else b
        if len(s) >= 4 and all(32 <= c < 127 or c in (9, 10, 13) for c in s):
            return s.decode()
        w = self.read(va, 400)
        try:
            ws = w.decode("utf-16-le").split("\0")[0]
            if len(ws) >= 4 and all(32 <= ord(c) < 127 for c in ws):
                return "L" + ws
        except UnicodeDecodeError:
            pass
        return None

    def add_call_targets(self):
        """leaf functions without .pdata: direct call targets in .text that start no known function"""
        starts = sorted(self.funcs)
        new = set()
        for b, e in list(self.funcs.items()):
            for ins in self.md.disasm(self.read(b, e - b), b):
                if ins.mnemonic == "call" and ins.op_str.startswith("0x"):
                    t = int(ins.op_str, 16)
                    if self.text_lo <= t < self.text_hi and t not in self.funcs:
                        new.add(t)
        for t in sorted(new):
            nxt = next((s for s in starts if s > t), self.text_hi)
            code = self.read(t, min(nxt - t, 0x4000))
            end = t
            for ins in self.md.disasm(code, t):
                end = ins.address + ins.size
                if ins.mnemonic in ("ret", "int3") or (ins.mnemonic == "jmp" and end >= t):
                    if ins.mnemonic != "jmp" or not ins.op_str.startswith("0x") or not (t <= int(ins.op_str, 16) < end):
                        break
            self.funcs[t] = end

    def normalize(self, b, e):
        toks, calls, strs, imps, consts = [], [], set(), set(), collections.Counter()
        for ins in self.md.disasm(self.read(b, e - b), b):
            op = ins.op_str
            m = RIP.search(op)
            if m:
                t = ins.address + ins.size + int(m.group(2), 16) * (1 if m.group(1) == "+" else -1)
                if t in self.imports:
                    cls = "imp:" + self.imports[t]
                    imps.add(self.imports[t])
                else:
                    s = self.cstring(t) if self.sec(t) in (".rdata", ".data") else None
                    if s is not None:
                        cls = "str:" + s
                        strs.add(s)
                    else:
                        cls = {".text": "code", ".rdata": "rdata", ".data": "data", None: "abs"}.get(self.sec(t), "other")
                op = op[:m.start()] + "[" + cls + "]" + op[m.end():]
            if ins.mnemonic in ("call", "jmp") or ins.mnemonic.startswith("j"):
                if op.startswith("0x"):
                    t = int(op, 16)
                    if ins.mnemonic == "call" or not (b <= t < e):
                        calls.append(t)
                        op = "<fn>"
                    else:
                        op = "<+%x>" % (t - b)
            op = re.sub(r"0x[0-9a-f]{8,}", lambda mm: "<addr>" if self.base <= int(mm.group(), 16) < self.base + 0x40000000 else mm.group(), op)
            toks.append(ins.mnemonic + " " + op)
            if ins.mnemonic not in ("nop", "int3") and not ins.mnemonic.startswith("j") and ins.mnemonic != "call":
                body = STACK.sub("", op)                     # stack slots and frame sizes are codegen, not behaviour
                if ins.mnemonic in ("sub", "add") and body.startswith("rsp"):
                    body = ""
                for c in CONST.findall(body):
                    v = int(c, 16) if c.startswith("0x") else int(c)
                    if v > 8:
                        consts[v] += 1
        return toks, calls, strs, imps, consts


def pdb_functions(pdb, img):
    """(va -> (name, size)) from the PDB: module procedures first, publics for the rest"""
    out = {}
    for flag in ("-symbols", "-publics"):
        txt = subprocess.run([PDBUTIL, "dump", flag, pdb], capture_output=True, text=True, errors="replace").stdout
        name, mod = None, ""
        for line in txt.splitlines():
            mm = re.match(r"\s*Mod \d+ \| `(.*)`", line)
            if mm:
                mod = mm.group(1)
                continue
            m = re.search(r"S_(?:G|L)PROC32(?:_ID)? \[size = \d+\] `(.*)`", line) or re.search(r"S_PUB32 \[size = \d+\] `(.*)`", line)
            if m:
                name = m.group(1)
                continue
            m = re.search(r"addr = (\d{4}):(\d+)(?:, code size = (\d+))?", line)
            if m and name:
                seci, off = int(m.group(1)), int(m.group(2))
                if 1 <= seci <= len(img.secs):
                    va = img.secs[seci - 1][1] + off
                    if img.text_lo <= va < img.text_hi and va not in out:
                        own = "tlou-ii-mp.dir" in mod if flag == "-symbols" else False
                        out[va] = (name, int(m.group(3)) if m.group(3) else None, own)
                name = None
    return out


def analyse(img, names=None):
    fs = {}
    for b, e in sorted(img.funcs.items()):
        toks, calls, strs, imps, consts = img.normalize(b, e)
        h = hashlib.sha1("\n".join(toks).encode()).hexdigest()
        fs[b] = dict(start=b, end=e, toks=toks, calls=calls, strs=frozenset(strs), imps=frozenset(imps), consts=consts, h=h, mn=[x.split(" ")[0] for x in toks],
                     name=(names.get(b, (None,))[0] if names else None), own=(names.get(b, (0, 0, False))[2] if names else False))
    return fs


def plausible(f, g):
    """a call-graph pair is kept when the two bodies look alike (mnemonics) or are both tiny"""
    if max(len(f["mn"]), len(g["mn"])) <= 3:
        return True
    return difflib.SequenceMatcher(None, f["mn"], g["mn"], autojunk=False).ratio() >= 0.5


def pair(src, ref):
    pairs = {}
    used = set()

    def unique_map(key):
        a, b = collections.defaultdict(list), collections.defaultdict(list)
        for f in src.values():
            if f["start"] not in pairs and key(f) is not None:
                a[key(f)].append(f["start"])
        for f in ref.values():
            if f["start"] not in used and key(f) is not None:
                b[key(f)].append(f["start"])
        n = 0
        for k, v in a.items():
            if len(v) == 1 and len(b.get(k, ())) == 1:
                pairs[v[0]] = (b[k][0], "code" if key is hkey else "strings")
                used.add(b[k][0])
                n += 1
        return n

    def fuzzy():
        """mutual best match on string literals + imports (Jaccard >= 0.5) among the unpaired"""
        feat = lambda f: f["strs"] | {"imp:" + i for i in f["imps"]}
        su = [f for f in src.values() if f["start"] not in pairs and feat(f)]
        ru = [g for g in ref.values() if g["start"] not in used and feat(g)]
        idx = collections.defaultdict(list)
        for g in ru:
            for x in feat(g):
                idx[x].append(g)
        def jac(a, b):
            return len(a & b) / len(a | b)
        best_s = {}
        for f in su:
            fa = feat(f)
            cands = {g["start"]: g for x in fa for g in idx.get(x, ())}
            sc = sorted(((jac(fa, feat(g)), g["start"]) for g in cands.values()), reverse=True)
            if sc and sc[0][0] >= 0.5 and (len(sc) == 1 or sc[1][0] < sc[0][0]):
                best_s[f["start"]] = sc[0]
        best_r = {}
        for s, (j, r) in best_s.items():
            if r not in best_r or best_r[r][0] < j:
                best_r[r] = (j, s)
            elif best_r[r][0] == j:
                best_r[r] = (j, None)
        n = 0
        for r, (j, s) in best_r.items():
            if s is not None and s not in pairs and r not in used:
                pairs[s] = (r, "fuzzy")
                used.add(r)
                n += 1
        return n

    hkey = lambda f: f["h"] if len(f["toks"]) >= 4 else None
    skey = lambda f: f["strs"] if f["strs"] else None
    unique_map(hkey)
    unique_map(skey)
    changed = True
    while changed:
        changed = False
        for s, (r, _) in list(pairs.items()):
            cs, cr = src[s]["calls"], ref[r]["calls"]
            if len(cs) != len(cr):
                continue
            for a, b in zip(cs, cr):
                if a in src and b in ref and a not in pairs and b not in used and plausible(src[a], ref[b]):
                    pairs[a] = (b, "callgraph")
                    used.add(b)
                    changed = True
        if not changed:
            changed = unique_map(hkey) > 0 or unique_map(skey) > 0
        if not changed:
            changed = fuzzy() > 0
    return pairs


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("src")
    ap.add_argument("pdb")
    ap.add_argument("ref")
    ap.add_argument("--json")
    ap.add_argument("--list", type=int, default=60)
    a = ap.parse_args()
    s_img, r_img = Image(a.src), Image(a.ref)
    names = pdb_functions(a.pdb, s_img)
    for va, (nm, sz, _own) in names.items():
        if va not in s_img.funcs and sz:
            s_img.funcs[va] = va + sz
    r_img.add_call_targets()
    src, ref = analyse(s_img, names), analyse(r_img)
    pairs = pair(src, ref)
    rows = []
    for s, f in sorted(src.items()):
        if s in pairs:
            r, how = pairs[s]
            g = ref[r]
            same = f["h"] == g["h"]
            ratio = 1.0 if same else difflib.SequenceMatcher(None, f["toks"], g["toks"], autojunk=False).ratio()
            mratio = 1.0 if f["mn"] == g["mn"] else difflib.SequenceMatcher(None, f["mn"], g["mn"], autojunk=False).ratio()
            cd_src, cd_ref = f["consts"] - g["consts"], g["consts"] - f["consts"]
            rows.append(dict(src=hex(s), name=f["name"], own=f["own"], ref=hex(r), how=how, same=same, ratio=round(ratio, 4),
                             mratio=round(mratio, 4), src_len=len(f["toks"]), ref_len=len(g["toks"]),
                             consts_same=not cd_src and not cd_ref, strs_same=f["strs"] == g["strs"], imps_same=f["imps"] == g["imps"],
                             consts_only_src=sorted(hex(k) for k in cd_src), consts_only_ref=sorted(hex(k) for k in cd_ref)))
        else:
            rows.append(dict(src=hex(s), name=f["name"], own=f["own"], ref=None, how=None, same=False, ratio=0.0, mratio=0.0,
                             src_len=len(f["toks"]), ref_len=0))
    paired_ref = {p[0] for p in pairs.values()}
    ref_unpaired = [dict(ref=hex(r), len=len(g["toks"]), strs=sorted(g["strs"])[:3]) for r, g in sorted(ref.items()) if r not in paired_ref]
    summary = {}
    for part, sel in (("all", lambda r: True), ("mod", lambda r: r["own"]), ("library", lambda r: not r["own"])):
        rs = [r for r in rows if sel(r)]
        ins = sum(r["src_len"] for r in rs) or 1
        pr = [r for r in rs if r["ref"]]
        summary[part] = dict(functions=len(rs), paired=len(pr), identical=sum(r["same"] for r in rs),
                             ins_identical=round(100 * sum(r["src_len"] for r in rs if r["same"]) / ins, 1),
                             ins_mnemonic90=round(100 * sum(r["src_len"] for r in pr if r["mratio"] >= 0.9) / ins, 1),
                             ins_paired=round(100 * sum(r["src_len"] for r in pr) / ins, 1),
                             paired_same_features=sum(1 for r in pr if r["consts_same"] and r["strs_same"] and r["imps_same"]),
                             ins_same_features=round(100 * sum(r["src_len"] for r in pr if r["consts_same"] and r["strs_same"] and r["imps_same"]) / ins, 1))
        print(f"{part}: {summary[part]}")
    rows_all = rows
    rows = [r for r in rows if r["own"]] if any(r["own"] for r in rows) else rows
    same = sum(r["same"] for r in rows)
    chg = [r for r in rows if r["ref"] and not r["same"]]
    unp = [r for r in rows if not r["ref"]]
    print(f"source: {len(src)} functions ({len(names)} named); reference: {len(ref)} functions")
    print(f"paired {len(pairs)}: identical {same}, changed {len(chg)}; source unpaired {len(unp)}, reference unpaired {len(ref_unpaired)}")
    print(f"instructions: identical functions cover {sum(r['src_len'] for r in rows if r['same'])} of {sum(r['src_len'] for r in rows)}")
    print("\nmod code, changed (lowest mnemonic similarity first; mnemonic/full):")
    for r in sorted(chg, key=lambda r: (r["mratio"], r["ratio"]))[:a.list]:
        print(f"  {r['mratio']:.3f}/{r['ratio']:.3f} {r['src']} -> {r['ref']} ({r['how']}, {r['src_len']}/{r['ref_len']} ins) {r['name']}")
    print("\nmod code, paired but different constants / strings / imports (largest first):")
    feat_diff = [r for r in chg if not (r["consts_same"] and r["strs_same"] and r["imps_same"])]
    for r in sorted(feat_diff, key=lambda r: -r["src_len"])[:a.list]:
        print(f"  {r['src']} -> {r['ref']} ({r['how']}, {r['src_len']}/{r['ref_len']}) {r['name'][:90]}: only-src {r['consts_only_src'][:8]} only-ref {r['consts_only_ref'][:8]}"
              + ("" if r["strs_same"] else " [strings differ]") + ("" if r["imps_same"] else " [imports differ]"))
    print("\nmod code, unpaired (largest first):")
    for r in sorted(unp, key=lambda r: -r["src_len"])[:a.list]:
        print(f"  {r['src']} {r['src_len']} ins {r['name']}")
    if a.json:
        with open(a.json, "w") as f:
            json.dump(dict(summary=summary, rows=rows_all, ref_unpaired=ref_unpaired), f, indent=1)
    return 0


if __name__ == "__main__":
    sys.exit(main())
