"""Fill the link-time part of the t2r-ext address table into a source-built winmm.dll (re/winmm-source-build.md, part 2).

  python tools/winmm_abi/link_abi.py <winmm.dll> <winmm.pdb> [--out <dll>] [--check] [--list]

Rows of tools/winmm_abi/abi_map.txt whose expr is one of the forms below name their source object by something the
compiled image itself carries, not by a C++ expression (anonymous-namespace functions, file-local statics, string
literals, import slots: things no other TU can name). gen_abi.py leaves them out of t2r-abi-map.inc; this tool
resolves them against the linked image and its PDB and writes them into section .t2rab, which loader/t2r-abi.cpp
merges into the t2r_abi() table at load:

  pdb:<name>[+0xOFF][@<module>]   PDB procedure / global / public symbol <name> (+ byte offset). @<module> picks one
                                  when the name is in several object files (src/net/ui/net-gui2.cpp, or a library)
  str:<hex>                       the one occurrence of these bytes (a string with its NUL) in .rdata
  imp:<dll>!<function>            the import address table slot of that function
  sect:<section>[+0xOFF]          section start (+ offset); sect:<section>:end = first byte behind it

Every row must resolve to exactly one address; anything else is an error and nothing is written. The section
layout (winmm/src/loader/t2r-abi.cpp LinkTable): magic 'T2RB', version 1, count, capacity, 16 reserved bytes, then
`capacity` entries {oldVma u64, rva u64, oldSize u32, kind u32}.
"""
import argparse
import collections
import os
import re
import struct
import subprocess
import sys

HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, HERE)
import gen_abi  # noqa: E402

LINK_MAGIC, LINK_VERSION, LINK_HDR = 0x42523254, 1, 0x20   # 'T2RB'
KIND = {"FUNC": 1, "DATA": 2}
LINK_FORMS = ("pdb:", "str:", "imp:", "sect:")
# ws2_32 exports its Winsock 1.1 functions at fixed ordinals; lld imports them by ordinal (ws2_32.lib of the SDK)
WS2_ORDINALS = {"accept": 1, "bind": 2, "closesocket": 3, "connect": 4, "getpeername": 5, "getsockname": 6, "getsockopt": 7,
                "htonl": 8, "htons": 9, "ioctlsocket": 10, "inet_addr": 11, "inet_ntoa": 12, "listen": 13, "ntohl": 14,
                "ntohs": 15, "recv": 16, "recvfrom": 17, "select": 18, "send": 19, "sendto": 20, "setsockopt": 21,
                "shutdown": 22, "socket": 23, "gethostbyname": 52, "WSAGetLastError": 111, "WSAStartup": 115,
                "WSACleanup": 116, "__WSAFDIsSet": 151}


def is_link_expr(expr):
    return expr.startswith(LINK_FORMS)


class Pe:
    def __init__(self, data):
        self.data = data
        pe = struct.unpack_from("<I", data, 0x3C)[0]
        if data[pe:pe + 4] != b"PE\0\0":
            raise SystemExit("not a PE image")
        nsec, optsz = struct.unpack_from("<H", data, pe + 6)[0], struct.unpack_from("<H", data, pe + 20)[0]
        opt = pe + 24
        self.base = struct.unpack_from("<Q", data, opt + 24)[0]
        self.dirs = [struct.unpack_from("<II", data, opt + 112 + 8 * i) for i in range(16)]
        self.secs = []
        for i in range(nsec):
            b = opt + optsz + 40 * i
            name = bytes(data[b:b + 8]).rstrip(b"\0").decode()
            vs, va, rs, rp = struct.unpack_from("<IIII", data, b + 8)
            self.secs.append((name, va, vs, rp, rs))

    def section(self, name):
        s = [x for x in self.secs if x[0] == name]
        if len(s) != 1:
            raise SystemExit(f"{len(s)} sections named {name}")
        return s[0]

    def off(self, rva):
        for _, va, vs, rp, rs in self.secs:
            if va <= rva < va + max(vs, rs):
                return rp + (rva - va) if rva - va < rs else None
        return None

    def cstr(self, rva):
        o = self.off(rva)
        return self.data[o:self.data.index(b"\0", o)].decode() if o is not None else None

    def imports(self):
        """-> {'dll!func' (lower-case dll): IAT slot rva}"""
        out = {}
        rva = self.dirs[1][0]
        while rva:
            o = self.off(rva)
            ilt, _, _, name, iat = struct.unpack_from("<IIIII", self.data, o)
            if not name:
                break
            dll = self.cstr(name).lower()
            look, i = ilt or iat, 0
            while True:
                (v,) = struct.unpack_from("<Q", self.data, self.off(look + 8 * i))
                if not v:
                    break
                fn = f"#{v & 0xFFFF}" if v >> 63 else self.cstr((v & 0x7FFFFFFF) + 2)
                out[f"{dll}!{fn}"] = iat + 8 * i
                i += 1
            rva += 20
        return out


def pdb_symbols(pdb, pe):
    """-> {name: [(rva, module)]} of the PDB's procedures, global / static data and publics"""
    import compare_winmm as cw
    out = collections.defaultdict(set)
    for flag in ("-symbols", "-globals", "-publics"):
        txt = subprocess.run([cw.PDBUTIL, "dump", flag, pdb], capture_output=True, text=True, errors="replace").stdout
        name, mod = None, ""
        for line in txt.splitlines():
            mm = re.match(r"\s*Mod \d+ \| `(.*)`", line)
            if mm:
                mod = mm.group(1)
                continue
            m = re.search(r"S_(?:(?:G|L)PROC32(?:_ID)?|(?:G|L)DATA32|PUB32) \[size = \d+\] `(.*)`", line)
            if m:
                name = m.group(1)
                continue
            m = re.search(r"addr = (\d{4}):(\d+)", line)
            if m and name:
                si, off = int(m.group(1)), int(m.group(2))
                if 1 <= si <= len(pe.secs):
                    out[name].add((pe.secs[si - 1][1] + off, mod_name(mod) if flag == "-symbols" else ""))
            name = None
    res = {}
    for n, s in out.items():                  # a public / global record of a procedure the module list has: one entry
        by_rva = {}
        for rva, mod in s:
            if mod or rva not in by_rva:
                by_rva[rva] = mod
        res[n] = sorted(by_rva.items())
    return res


def mod_name(mod):
    m = re.search(r"tlou-ii-mp\.dir[\\/]src[\\/](.*)\.obj$", mod)
    return ("src/" + m.group(1).replace("\\", "/") + ".cpp") if m else os.path.basename(mod)


class Resolver:
    def __init__(self, dll, pdb):
        self.pe = Pe(dll)
        self.pdb = pdb
        self._syms = self._imps = None

    def syms(self):
        if self._syms is None:
            self._syms = pdb_symbols(self.pdb, self.pe)
        return self._syms

    def resolve(self, expr):
        """-> rva; raises ValueError"""
        if expr.startswith("pdb:"):
            m = re.fullmatch(r"pdb:(.+?)(?:\+(0x[0-9a-fA-F]+))?(?:@(\S+))?", expr)
            name, off, mod = m.group(1), int(m.group(2) or "0", 16), m.group(3)
            c = self.syms().get(name, [])
            if mod:
                c = [x for x in c if x[1] == mod or x[1].endswith("/" + mod) or x[1] == "src/" + mod]
            if len(c) != 1:
                raise ValueError(f"{len(c)} PDB symbols {name!r}" + (f" in {mod}" if mod else "") +
                                 (": " + ", ".join(f"{r:#x} {md}" for r, md in c[:6]) if c else ""))
            return c[0][0] + off
        if expr.startswith("str:"):
            want = bytes.fromhex(expr[4:])
            _, va, vs, rp, rs = self.pe.section(".rdata")
            blob = self.pe.data[rp:rp + min(vs, rs)]
            hits = [m.start() for m in re.finditer(re.escape(want), blob)]
            if len(hits) != 1:
                raise ValueError(f"{len(hits)} occurrences of {want[:40]!r} in .rdata")
            return va + hits[0]
        if expr.startswith("imp:"):
            if self._imps is None:
                self._imps = self.pe.imports()
            dll, _, fn = expr[4:].partition("!")
            k = f"{dll.lower()}!{fn}"
            if k not in self._imps and dll.lower() == "ws2_32.dll" and fn in WS2_ORDINALS:
                k = f"ws2_32.dll!#{WS2_ORDINALS[fn]}"
            if k not in self._imps:
                raise ValueError(f"no import {k}")
            return self._imps[k]
        if expr.startswith("sect:"):
            m = re.fullmatch(r"sect:(\.?\w+)(?::(end)|\+(0x[0-9a-fA-F]+))?", expr)
            _, va, vs, _, _ = self.pe.section(m.group(1))
            return va + vs if m.group(2) else va + int(m.group(3) or "0", 16)
        raise ValueError(f"not a link-time expr: {expr}")


def link_rows():
    tus, entries = gen_abi.parse(open(gen_abi.MAP, encoding="utf-8").read())
    return [e for e in entries if is_link_expr(e["expr"])]


def build_section(pe, rows, rvas):
    name, va, vs, rp, rs = pe.section(".t2rab")
    magic, ver, count, cap = struct.unpack_from("<IIII", pe.data, rp)
    if (magic, ver) != (LINK_MAGIC, LINK_VERSION):
        raise SystemExit(f".t2rab header {magic:#x} v{ver}, expected 'T2RB' v1")
    if len(rows) > cap or LINK_HDR + 24 * cap > rs:
        raise SystemExit(f"{len(rows)} link rows, .t2rab holds {cap}")
    d = bytearray(pe.data)
    struct.pack_into("<I", d, rp + 8, len(rows))
    for i, (e, rva) in enumerate(sorted(zip(rows, rvas), key=lambda x: x[0]["vma"])):
        struct.pack_into("<QQII", d, rp + LINK_HDR + 24 * i, e["vma"], rva, e["size"], KIND[e["kind"]])
    for i in range(len(rows), cap):
        struct.pack_into("<QQII", d, rp + LINK_HDR + 24 * i, 0, 0, 0, 0)
    return bytes(d)


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("dll")
    ap.add_argument("pdb")
    ap.add_argument("--out")
    ap.add_argument("--check", action="store_true", help="resolve every row, write nothing")
    ap.add_argument("--list", action="store_true", help="print each row's address")
    a = ap.parse_args()
    try:
        rows = link_rows()
    except gen_abi.MapError as e:
        print(f"abi_map.txt: {e}")
        return 1
    dll = open(a.dll, "rb").read()
    r = Resolver(dll, a.pdb)
    rvas, bad = [], []
    for e in rows:
        try:
            rvas.append(r.resolve(e["expr"]))
        except ValueError as x:
            bad.append(f"line {e['line']} {e['vma']:#x} {e['name']}: {x}")
            rvas.append(None)
    if a.list:
        for e, rva in zip(rows, rvas):
            print(f"{e['vma']:#x} {e['kind']} -> {'?' if rva is None else hex(r.pe.base + rva)} {e['expr']}")
    if bad:
        print("\n".join(bad))
        print(f"{len(bad)} of {len(rows)} link rows do not resolve; nothing written")
        return 1
    if a.check:
        print(f"{len(rows)} link rows resolve")
        return 0
    out = build_section(r.pe, rows, rvas)
    with open(a.out or a.dll, "wb") as f:
        f.write(out)
    print(f"{a.out or a.dll}: {len(rows)} link rows written to .t2rab")
    return 0


if __name__ == "__main__":
    sys.exit(main())
