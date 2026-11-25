"""Inventory of the ext's dependencies on the winmm binary layout (re/winmm-source-build.md, part 2).

  python tools/winmm_abi/scan_ext.py [--out tools/winmm_abi/ext_uses.json] [--all-files] [--base <winmm.dll>]

t2r-ext.dll is written against the byte-patched v1.08 winmm: it names winmm functions and globals by their fixed
virtual address (`VMA(0x18...)`, 0x180000000 = preferred image base), patches winmm code at runtime, and reads
fields of winmm objects at fixed offsets. A winmm built from source has other addresses, so every one of these
uses needs an entry in the address table (tools/winmm_abi/abi_map.txt) or a source-side hook.

This tool lists them, outside comments:
  * every winmm address (0x18xxxxxxx), how often and where it is used, and HOW (see USE below);
  * the raw offsets the ext reads in the match context (net::match::Match, 0x180135388), the part of the layout
    that moves when kMaxNetPlayers changes (everything behind `players[]`).

USE (one address can have several):
  call        cast to a function pointer and called                          -> table entry (function address)
  data        a .data / .rdata object                                         -> table entry (object address)
  code        a pointer into winmm code: bytes read, compared or patched      -> source hook
  hook        handed to a hook / patch / jump helper                          -> source hook
  calltarget  compared with the target of a call / jmp instruction           -> source hook
  retaddr     compared with a return address                                  -> source hook
  table       a raw address in a list / #define (used through a helper)       -> per case
  other       anything else (read by hand)

Only files git tracks are scanned unless --all-files (private modules stay out of the committed inventory).
--base gives each address's section from the base image (tools/local/winmm-nocave-127.0.0.1-7001.dll by default);
without it the section is inferred from the v1.08 layout below.
"""
import argparse
import json
import os
import re
import subprocess
import sys

HERE = os.path.dirname(os.path.abspath(__file__))
ROOT = os.path.dirname(os.path.dirname(HERE))
EXT = os.path.join(ROOT, "tools", "ext")

# v1.08 base image sections (tools/local/winmm-nocave-127.0.0.1-7001.dll, read with pefile): name, start VMA, end VMA
V108_SECTIONS = [(".text", 0x180001000, 0x18009EF86), (".rdata", 0x18009F000, 0x180134EEC), (".data", 0x180135000, 0x18018B674),
                 (".pdata", 0x18018C000, 0x180191D00), (".gxfg", 0x180192000, 0x180194460), (".tls", 0x180195000, 0x18019500D),
                 ("_RDATA", 0x180196000, 0x1801961F4)]
IMAGE_BASE = 0x180000000
MATCH_CTX = 0x180135388           # net::match::Get()'s Match object (players[] at +0x1C0, phase at +0x2B80)
ADDR = re.compile(r"0x18[0-9A-Fa-f]{7}(?![0-9A-Fa-f])")
CTX_OFF = re.compile(r"(?:\+\s*|\[)(0x2[b-dB-D][0-9a-fA-F]{2})\b")
BS = chr(92)


def strip_comments(t):
    """// and /* */ comments blanked (line structure kept); string and char literals kept as they are"""
    out, i, n = [], 0, len(t)
    while i < n:
        c = t[i]
        if c in "\"'":
            j = i + 1
            while j < n and t[j] != c and t[j] != "\n":
                j += 2 if t[j] == BS else 1
            out.append(t[i:j + 1])
            i = j + 1
        elif t.startswith("//", i):
            j = t.find("\n", i)
            i = n if j < 0 else j
        elif t.startswith("/*", i):
            j = t.find("*/", i + 2)
            j = n if j < 0 else j + 2
            out.append("\n" * t.count("\n", i, j))
            i = j
        else:
            out.append(c)
            i += 1
    return "".join(out)


def section_of(a, secs):
    for name, lo, hi in secs:
        if lo <= a < hi:
            return name
    return "header" if a < secs[0][1] else "beyond-base"


def base_sections(path):
    import pefile
    pe = pefile.PE(path, fast_load=True)
    return [(s.Name.rstrip(b"\0").decode(), IMAGE_BASE + s.VirtualAddress,
             IMAGE_BASE + s.VirtualAddress + max(s.Misc_VirtualSize, s.SizeOfRawData)) for s in pe.sections]


def use_of(sec, line, start, end, window):
    before, after = line[max(0, start - 48):start], line[end:end + 8]
    if sec in (".data", ".rdata", "_RDATA", ".tls"):
        return "data"
    if sec == "header":
        return "base"
    if re.match(r"(ULL|ull)?\)\)\s*\(", after) and before.endswith("VMA("):
        return "call"
    if re.search(r"(ra|ret|caller|return_address\(0\)\))\s*[!=]=\s*(\(uintptr_t\))?VMA\($", before) or ("return_address" in window and "==" in before):
        return "retaddr"
    if re.search(r"\+ 5 \+ \*\(int32_t \*\)\([^)]*\) [!=]= \(uint8_t \*\)VMA\($", before) or re.search(r"!= \(uint8_t \*\)VMA\($", before):
        return "calltarget"
    if re.search(r"(hook|jmp|patch|detour|tramp|redirect|_at)\w*\($", before, re.I) or re.search(r"(hook|jmp|patch|detour)\w*\([^;]*$", before, re.I):
        return "hook"
    if re.search(r"\(u?int8_t\s*\*\)\s*VMA\($", before) or re.search(r"\(void\s*\*\)\s*VMA\($", before) or "memcmp" in window:
        return "code"
    if re.search(r"\{[^}]*$", before) or line.lstrip().startswith("#define"):
        return "table"
    return "other"


REV = None        # --rev: read tools/ext from this commit of ROOT instead of the working tree
PRIVATE = ("anticheat",)   # private modules (the public tree has only their stub): never in the inventory


def ext_files(all_files):
    if all_files:
        return sorted(f for f in os.listdir(EXT) if f.endswith((".c", ".h")) and not f.startswith(PRIVATE))
    cmd = (["git", "-C", ROOT, "ls-tree", "-r", "-z", "--name-only", REV, "tools/ext"] if REV else
           ["git", "-C", ROOT, "ls-files", "-z", "tools/ext"])
    out = subprocess.run(cmd, capture_output=True, check=True).stdout.decode()
    return sorted(os.path.basename(p) for p in out.split("\0") if p.endswith((".c", ".h")) and os.path.dirname(p) == "tools/ext"
                  and not os.path.basename(p).startswith(PRIVATE))


def ext_text(f):
    """-> source text of tools/ext/<f> (working tree, or the --rev commit), None when absent"""
    if REV:
        r = subprocess.run(["git", "-C", ROOT, "show", f"{REV}:tools/ext/{f}"], capture_output=True)
        return r.stdout.decode("utf-8", "replace") if r.returncode == 0 else None
    path = os.path.join(EXT, f)
    return open(path, encoding="utf-8", errors="replace").read() if os.path.exists(path) else None


def scan(files, secs):
    addrs, ctx = {}, {}
    for f in files:
        text = ext_text(f)
        if text is None:
            continue
        lines = strip_comments(text).split("\n")
        for ln, line in enumerate(lines, 1):
            window = " ".join(lines[max(0, ln - 2):ln + 1])
            for m in ADDR.finditer(line):
                a = int(m.group(), 16)
                sec = section_of(a, secs)
                e = addrs.setdefault(a, {"section": sec, "uses": 0, "use": {}, "files": {}, "first": f})   # file of first use (no line: edits elsewhere keep the file stable)
                u = use_of(sec, line, m.start(), m.end(), window)
                e["uses"] += 1
                e["use"][u] = e["use"].get(u, 0) + 1
                e["files"][f] = e["files"].get(f, 0) + 1
            for m in CTX_OFF.finditer(line):
                o = int(m.group(1), 16)
                c = ctx.setdefault(o, {"uses": 0, "files": {}})
                c["uses"] += 1
                c["files"][f] = c["files"].get(f, 0) + 1
    return addrs, ctx


def summary(addrs):
    by_sec, by_use = {}, {}
    for e in addrs.values():
        by_sec[e["section"]] = by_sec.get(e["section"], 0) + 1
        prim = max(e["use"], key=lambda k: (k in ("hook", "code", "retaddr", "calltarget"), e["use"][k]))
        e["primary"] = prim
        by_use[prim] = by_use.get(prim, 0) + 1
    return by_sec, by_use


def main():
    global ROOT, EXT, REV
    ap = argparse.ArgumentParser()
    ap.add_argument("--out", default=os.path.join(HERE, "ext_uses.json"))
    ap.add_argument("--all-files", action="store_true", help="also scan untracked ext files (do NOT commit that output)")
    ap.add_argument("--base", default=os.path.join(ROOT, "tools", "local", "winmm-nocave-127.0.0.1-7001.dll"))
    ap.add_argument("--root", help="scan the ext of another checkout (default: this one)")
    ap.add_argument("--rev", help="scan tools/ext as of this commit of --root (git show; no working tree needed)")
    a = ap.parse_args()
    if a.root:
        ROOT = os.path.abspath(a.root)
        EXT = os.path.join(ROOT, "tools", "ext")
    REV = a.rev
    secs =base_sections(a.base) if a.base and os.path.exists(a.base) else V108_SECTIONS
    files = ext_files(a.all_files)
    addrs, ctx = scan(files, secs)
    by_sec, by_use = summary(addrs)
    vp = [f for f in files if "VirtualProtect" in strip_comments(ext_text(f) or "")]
    doc = {
        "about": "tools/winmm_abi/scan_ext.py output: winmm addresses and match-context offsets used by tools/ext (comments excluded)",
        "files_scanned": len(files),
        "addresses": len(addrs),
        "address_uses": sum(e["uses"] for e in addrs.values()),
        "by_section": dict(sorted(by_sec.items())),
        "by_primary_use": dict(sorted(by_use.items(), key=lambda kv: -kv[1])),
        "files_calling_VirtualProtect": vp,
        "match_ctx": hex(MATCH_CTX),
        "match_ctx_offsets": {hex(o): {"uses": c["uses"], "files": dict(sorted(c["files"].items()))} for o, c in sorted(ctx.items())},
        "winmm": {hex(a): {k: (dict(sorted(v.items())) if isinstance(v, dict) else v) for k, v in e.items()} for a, e in sorted(addrs.items())},
    }
    with open(a.out, "w", newline="\n") as f:
        json.dump(doc, f, indent=1)
        f.write("\n")
    print(f"{len(files)} files: {doc['addresses']} winmm addresses, {doc['address_uses']} uses; by section {doc['by_section']}; "
          f"by use {doc['by_primary_use']}; {len(ctx)} match-context offsets; {len(vp)} files call VirtualProtect -> {a.out}")


if __name__ == "__main__":
    sys.exit(main())
