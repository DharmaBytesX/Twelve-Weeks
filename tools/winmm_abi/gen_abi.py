"""Generate the t2r-ext address table include from tools/winmm_abi/abi_map.txt (re/winmm-source-build.md, part 2).

  python tools/winmm_abi/gen_abi.py              write winmm/src/loader/t2r-abi-map.inc
  python tools/winmm_abi/gen_abi.py --check      exit 1 if the include is not what abi_map.txt gives
  python tools/winmm_abi/gen_abi.py --coverage   which ext addresses (tools/winmm_abi/ext_uses.json) have a table entry

The include is an X-macro list, one `#if T2R_ABI_TU == <id>` block per translation unit; loader/t2r-abi-tu.inc
expands it in that TU (see winmm/src/loader/t2r-abi.hpp).
"""
import argparse
import json
import os
import re
import sys

HERE = os.path.dirname(os.path.abspath(__file__))
ROOT = os.path.dirname(os.path.dirname(HERE))
MAP = os.path.join(HERE, "abi_map.txt")
USES = os.path.join(HERE, "ext_uses.json")
OUT = os.path.join(ROOT, "winmm", "src", "loader", "t2r-abi-map.inc")

sys.path.insert(0, HERE)
from scan_ext import V108_SECTIONS, section_of  # noqa: E402

KINDS = {"FUNC": "kFunc", "DATA": "kData", "SLOT": "kSlot", "IMM": "kData"}   # SLOT: a hooked function's call pointer (loader/t2r-hook.hpp)
# IMM: an operand the ext rewrote inside a v1.08 instruction (a compare limit, a call argument); a variable in the source
# (loader/t2r-hook.hpp, T2R_TUNABLE), published under the operand's old address with its old size, so the ext writes it
# where it wrote the byte
LINK_FORMS = ("pdb:", "str:", "imp:", "sect:")   # resolved after linking: tools/winmm_abi/link_abi.py -> section .t2rab
CODE_USES = ("code", "hook", "calltarget", "retaddr")


class MapError(Exception):
    pass


def parse(text):
    """abi_map.txt -> (tus {id: file}, entries [dict]); raises MapError on a malformed / inconsistent row"""
    tus, entries = {}, []
    for ln, raw in enumerate(text.splitlines(), 1):
        line = raw.strip()
        if not line or line.startswith("#"):
            continue
        if line.startswith("@tu"):
            m = re.fullmatch(r"@tu\s+(\d+)\s+(\S+)", line)
            if not m:
                raise MapError(f"line {ln}: bad @tu line")
            tus[int(m.group(1))] = m.group(2)
            continue
        cols = [c.strip() for c in line.split("|")]
        if len(cols) < 7:
            raise MapError(f"line {ln}: {len(cols)} columns, need 7 (tu | old_vma | kind | old_size | name | expr | evidence)")
        tu, vma, kind, size, name, expr = cols[:6]
        evidence = "|".join(cols[6:]).strip()
        link = expr.startswith(LINK_FORMS)
        if link and tu != "-":
            raise MapError(f"line {ln}: link-time rows ({expr.split(':')[0]}:) take tu '-' (tools/winmm_abi/link_abi.py)")
        if not link and (not tu.isdigit() or int(tu) not in tus):
            raise MapError(f"line {ln}: tu {tu} not declared with @tu")
        if not re.fullmatch(r"0x18[0-9A-Fa-f]{7}", vma):
            raise MapError(f"line {ln}: old_vma {vma} is not a 0x18xxxxxxx address")
        if kind not in KINDS:
            raise MapError(f"line {ln}: kind {kind} (FUNC, DATA, SLOT or IMM)")
        n = int(size, 0)
        if (kind not in ("DATA", "IMM")) != (n == 0):
            raise MapError(f"line {ln}: FUNC / SLOT rows have old_size 0, DATA / IMM rows a size")
        if kind == "SLOT" and (link or not expr.startswith(("T2R_SLOT(", "T2R_SITE_SLOT("))):
            raise MapError(f"line {ln}: SLOT rows take a TU and expr T2R_SLOT(&impl) or T2R_SITE_SLOT(site, &callee) (loader/t2r-hook.hpp)")
        if kind == "SLOT" and expr.startswith("T2R_SITE_SLOT("):
            m = re.match(r"T2R_SITE_SLOT\((0x[0-9A-Fa-f]+),", expr)
            if not m or int(m.group(1), 16) != int(vma, 16):
                raise MapError(f"line {ln}: T2R_SITE_SLOT names site {m.group(1) if m else '?'}, the row is {vma}")
        if kind == "IMM" and (link or not expr.startswith("&")):
            raise MapError(f"line {ln}: IMM rows take a TU and expr &variable")
        if not evidence:
            raise MapError(f"line {ln}: no evidence")
        a = int(vma, 16)
        sec = section_of(a, V108_SECTIONS)
        if (kind != "DATA") != (sec == ".text"):
            raise MapError(f"line {ln}: {kind} {vma} lies in {sec} of the v1.08 image")
        entries.append(dict(tu=-1 if link else int(tu), vma=a, kind=kind, size=n, name=name, expr=expr, evidence=evidence, line=ln))
    seen = {}
    for e in sorted(entries, key=lambda e: e["vma"]):      # a SLOT row shares its function's address, under its own key
        key = (e["vma"], e["kind"] == "SLOT")
        if key in seen:
            raise MapError(f"line {e['line']}: {e['vma']:#x} already mapped on line {seen[key]['line']}")
        seen[key] = e
    spans = sorted(((e["vma"], e["vma"] + max(e["size"], 1), e) for e in entries if e["kind"] != "SLOT"), key=lambda s: s[:2])
    for (a0, a1, e0), (b0, _, e1) in zip(spans, spans[1:]):
        if b0 < a1:
            raise MapError(f"line {e1['line']}: {b0:#x} lies inside {e0['name']} (line {e0['line']})")
    return tus, entries


def render(tus, entries):
    out = ["// Generated by tools/winmm_abi/gen_abi.py from tools/winmm_abi/abi_map.txt -- do not edit.",
           "// T2R_ABI(old_vma, kind, old_size, name, expr), one block per translation unit (loader/t2r-abi-tu.inc).", ""]
    for tu in sorted(tus):
        rows = sorted((e for e in entries if e["tu"] == tu), key=lambda e: e["vma"])
        out.append(f"#if T2R_ABI_TU == {tu}   // {tus[tu]}")
        for e in rows:
            out.append(f'T2R_ABI(0x{e["vma"]:X}ull, {KINDS[e["kind"]]}, 0x{e["size"]:X}u, "{e["name"]}", {e["expr"]})')
        out.append("#endif")
        out.append("")
    return "\r\n".join(out)


def coverage(entries, uses_path=USES):
    doc = json.load(open(uses_path))
    mapped = sorted((e["vma"], e["vma"] + max(e["size"], 1)) for e in entries)

    def covered(a):
        return any(lo <= a < hi for lo, hi in mapped)

    rows = {}
    for k, v in doc["winmm"].items():
        a = int(k, 16)
        group = "code-site (source hook)" if v["primary"] in CODE_USES else v["section"] + " " + v["primary"]
        g = rows.setdefault(group, [0, 0, 0, 0])
        g[0] += 1
        g[1] += v["uses"]
        if covered(a):
            g[2] += 1
            g[3] += v["uses"]
    return rows


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--check", action="store_true")
    ap.add_argument("--coverage", action="store_true")
    a = ap.parse_args()
    try:
        tus, entries = parse(open(MAP, encoding="utf-8").read())
    except MapError as e:
        print(f"abi_map.txt: {e}")
        return 1
    if a.coverage:
        tot = [0, 0, 0, 0]
        for g, (n, u, cn, cu) in sorted(coverage(entries).items()):
            print(f"{g:28s} {cn:4d} / {n:4d} addresses   {cu:5d} / {u:5d} uses")
            tot = [x + y for x, y in zip(tot, (n, u, cn, cu))]
        print(f"{'total':28s} {tot[2]:4d} / {tot[0]:4d} addresses   {tot[3]:5d} / {tot[1]:5d} uses")
        return 0
    text = render(tus, [e for e in entries if e["tu"] >= 0])
    if a.check:
        cur = open(OUT, newline="").read() if os.path.exists(OUT) else ""
        if cur != text:
            print(f"{OUT} is stale: run python tools/winmm_abi/gen_abi.py")
            return 1
        print(f"{OUT}: up to date ({len(entries)} entries)")
        return 0
    with open(OUT, "w", newline="") as f:
        f.write(text)
    print(f"{len(entries)} entries in {len(tus)} TUs -> {OUT}")
    return 0


if __name__ == "__main__":
    sys.exit(main())
