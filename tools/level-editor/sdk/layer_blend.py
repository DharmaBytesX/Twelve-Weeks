"""Layered (physical-blend.fx) material programs for the level editor (resources/layer-blend.tsv).

A physical-blend material draws up to 8 layers (g_tNdFetchBaseColor01Map .. 08). The game's compiled pixel shader blends them per pixel:
each layer has a weight computed from the vertex colour streams (and height / mask textures), then
    colour = colour + (layer - colour) * weight          (lerp layer)
    colour = colour + (colour * layer - colour) * weight (multiply layer: the "-tint" colour swatches)
The weight formula is compiled into each material's shader, so this tool reads it from there: it disassembles the pass-0 vertex and
pixel shader of every material (dxc -dumpbin), follows each BaseColorNN sample back to the branch that skips the layer when its weight
is 0, and writes that weight as a small expression. The editor evaluates it per vertex (Core/LayerBlend.cs).

Expression syntax (prefix): numbers, v(slot,comp) = vertex input slot (VS stream slot, see SLOT_TYPES), h = a texture sample
(height / mask, taken as 0.5), add sub mul div min max sat abs neg, sel(c,a,b), lt/gt/le/ge/eq/ne(a,b).
Line: <material id hex16>\t<name>\t<layers>; layers joined by ';', each: <NN>|<op lerp|mul>|<uv slot>,<uv comp u>,<uv comp v>,<su>,<sv>|<weight>

  python layer_blend.py <dxc.exe> <out tsv> <level pak> [<level pak> ...]"""
import hashlib
import os
import re
import struct
import subprocess
import sys

# vertex shader input slot -> pak stream semantic (stream type & 0x3f), measured on the VS of bark-maple-b-wind-p and res-wood-floor-tint-a
SLOT_TYPES = {0: 0x00, 1: 0x01, 2: 0x0C, 4: 0x0B, 7: 0x04, 8: 0x06}


class Pak:
    def __init__(self, path):
        d = self.d = open(path, "rb").read()
        U = self.U
        n = U(16)
        pt = U(20)
        ft = U(28)
        self.pages = [(U(pt + 12 * i), U(pt + 12 * i + 4)) for i in range(n)]
        self.starts = [p[0] for p in self.pages]
        fd, fc = U(ft + 4), U(ft + 8)
        self.fix = {}
        for i in range(fc):
            sp, dp = struct.unpack_from("<HH", d, fd + 8 * i)
            so = U(fd + 8 * i + 4)
            if sp < n:
                self.fix[self.pages[sp][0] + so] = dp
        self.items = []
        for pi, (st, sz) in enumerate(self.pages):
            cnt = struct.unpack_from("<H", d, st + 18)[0]
            for k in range(cnt):
                io = st + U(st + 20 + 16 * k + 8)
                try:
                    self.items.append((self.cs(st + self.Q(io + 8)), io + 48, pi))
                except Exception:
                    pass

    def U(self, o):
        return struct.unpack_from("<I", self.d, o)[0]

    def Q(self, o):
        return struct.unpack_from("<Q", self.d, o)[0]

    def P(self, a):
        return self.Q(a) + self.pages[self.fix[a]][0] if a in self.fix else 0

    def page_of(self, a):
        import bisect
        return bisect.bisect_right(self.starts, a) - 1

    def PP(self, a):
        """fixup pointer, else a pointer into the slot's own page"""
        if a in self.fix:
            return self.P(a)
        v = self.Q(a)
        return self.starts[self.page_of(a)] + v if v else 0

    def cs(self, o):
        e = self.d.index(b"\0", o, o + 600)
        return self.d[o:e].decode("latin1")

    def shader_blob(self, v, size=0):
        """an ndshader blob pointer without a fixup: the page whose offset v starts with the magic (and whose blob has that size)"""
        c = [s + v for s in self.starts if v and self.d[s + v:s + v + 8] == b"ndshader"]
        if len(c) > 1 and size:
            c = [x for x in c if self.U(x + 0x20) + self.U(x + 0x24) + 0x28 == size]
        if len(c) != 1:
            return None
        bl = c[0]
        ps = self.U(bl + 0x20)
        return self.d[bl + 0x28:bl + 0x28 + ps]


def materials(pk):
    """[(name, technique hash, [slot names], (vs program, ps program))] of every physical-blend material"""
    effs = {}
    for t, b, pi in pk.items:
        if t == "EFFECT":
            effs[(pi, b - pk.starts[pi])] = b
    by_hash = {}
    for t, b, pi in pk.items:
        if t != "EFFECT_TABLE":
            continue
        n, off = pk.U(b), pk.Q(b + 8)
        for pg in range(len(pk.pages)):
            a = pk.starts[pg] + off
            if a + 24 * n > len(pk.d):
                continue
            hits = 0
            for k in range(min(n, 8)):
                v = pk.Q(a + 24 * k)
                hits += any((q, v) in effs for q in range(len(pk.pages)))
            if hits >= min(n, 8) // 2 + 1:
                for k in range(n):
                    v = pk.Q(a + 24 * k)
                    for q in range(len(pk.pages)):
                        if (q, v) in effs:
                            by_hash.setdefault(pk.Q(a + 24 * k + 16), effs[(q, v)])
                            break
                break
    out = []
    for t, b, pi in pk.items:
        if t != "GEOMETRY_1":
            continue
        nt, ta = pk.U(b + 0x18), pk.P(b + 0x48)
        for i in range(nt if ta else 0):
            m = ta + 0x130 * i
            try:
                name = pk.cs(pk.P(m))
                fx = pk.cs(pk.P(m + 8))
            except Exception:
                continue
            if "physical-blend" not in fx:
                continue
            ntex, tl = pk.U(m + 0x114), pk.P(m + 0x20)
            slots = []
            for j in range(ntex if tl else 0):
                np_ = pk.P(tl + 0x30 * j)
                slots.append(pk.cs(np_) if np_ else "")
            e = by_hash.get(pk.Q(m + 0x10))
            if not e:
                continue
            pa = pk.PP(e)
            if not pa or pk.U(e + 8) < 1:
                continue
            vs = pk.shader_blob(pk.Q(pa + 8 + 0x10), pk.U(pa + 8 + 0xC))
            ps = pk.shader_blob(pk.Q(pa + 0x48 + 0x10), pk.U(pa + 0x48 + 0xC))
            if vs and ps:
                out.append((name, slots, vs, ps))
    return out


def disasm(dxc, blob, cache):
    """dxc -dumpbin text of a DXIL program (memoised per blob; nothing kept on disk)"""
    h = hashlib.md5(blob).hexdigest()
    if h in _DIS:
        return _DIS[h]
    p = os.path.join(cache, h + ".dxbc")
    open(p, "wb").write(blob)
    r = subprocess.run([dxc, "-dumpbin", p], capture_output=True, text=True, errors="replace")
    os.remove(p)
    txt = r.stdout if "define void" in r.stdout else ""
    if len(_DIS) > 64:
        _DIS.clear()
    _DIS[h] = txt
    return txt


_DIS = {}


class IR:
    DEF = re.compile(r"\s*%(\d+) = (.*?)(?:, !dx\.precise !\d+)?(?:\s*;.*)?$")

    def __init__(self, txt):
        self.txt = txt
        body = txt[txt.index("define void"):]
        self.lines = body.split("\n")
        self.defs, self.line_of, self.block_of = {}, {}, {}
        blk = "0"
        for i, ln in enumerate(self.lines):
            m = re.match(r"\s*; <label>:(\d+)", ln) or re.match(r"^(\d+):", ln)
            if m:
                blk = m.group(1)
            m = self.DEF.match(ln)
            if m:
                self.defs[m.group(1)] = m.group(2)
                self.line_of[m.group(1)] = i
                self.block_of[m.group(1)] = blk
        self.handles = {}
        for k, v in self.defs.items():
            m = re.match(r"call %dx.types.Handle @dx.op.createHandle\(i32 57, i8 (\d), i32 (\d+), i32 (\d+)", v)
            if m:
                self.handles[k] = tuple(map(int, m.groups()))
        # resource ranges: texture range id -> register (space5 material slots)
        self.tex_reg = {}
        sect = txt.split("; Resource Bindings:", 1)[1].split("; ViewId state", 1)[0] if "; Resource Bindings:" in txt else ""
        for m in re.finditer(r"texture\s+\S+\s+\S+\s+T(\d+)\s+t(\d+),space(\d+)", sect):
            if m.group(3) == "5":
                self.tex_reg[int(m.group(1))] = int(m.group(2))
        # signature elements (id -> (semantic, index)) of the input and output signatures
        self.sig = {"in": {}, "out": {}}
        ep = txt[txt.index("!dx.entryPoints"):] if "!dx.entryPoints" in txt else txt
        for m in re.finditer(r"!(\d+) = !\{i32 (\d+), !\"(\w+)\", i8 \d+, i8 \d+, !(\d+),", txt):
            sem = re.search(r"\n!%s = !\{i32 (\d+)" % m.group(4), txt)
            self.sig.setdefault("all", []).append((int(m.group(2)), m.group(3), int(sem.group(1)) if sem else 0))
        del ep

    def uses(self, v):
        pat = re.compile(r"%" + v + r"\b")
        return [k for k, d in self.defs.items() if pat.search(d)]


def sig_lists(ir):
    """split the flat element list into (inputs, outputs): ids restart at 0 for the output signature"""
    allv = ir.sig.get("all", [])
    ins, outs, cur = {}, {}, None
    seen0 = 0
    for eid, sem, idx in allv:
        if eid == 0:
            seen0 += 1
            cur = ins if seen0 == 1 else outs
        if cur is not None and seen0 <= 2:
            cur[eid] = (sem, idx)
    return ins, outs


def vs_slots(vs_txt):
    """VS output (semantic, index) -> input slot (descriptor offset // 48)"""
    ir = IR(vs_txt)
    ins, outs = sig_lists(ir)
    res = {}
    stores = re.findall(r"@dx.op.storeOutput.f32\(i32 5, i32 (\d+), i32 0, i8 (\d), float %(\d+)\)", vs_txt)
    for eid, comp, val in stores:
        seen, st = set(), [val]
        offs = set()
        while st:
            k = st.pop()
            if k in seen or len(seen) > 4000:
                continue
            seen.add(k)
            dd = ir.defs.get(k, "")
            m = re.search(r"@dx.op.bufferLoad\S* *\(i32 68, %dx.types.Handle %\d+, i32 0, i32 (\d+)\)", dd)
            if m:
                offs.add(int(m.group(1)) // 48)
            st.extend(re.findall(r"%(\d+)", dd))
        if len(offs) == 1 and int(eid) in outs:
            res[(outs[int(eid)], int(comp))] = (offs.pop(), int(comp))
    return res


NUM = re.compile(r"^-?[0-9.]+(e[+-]?\d+)?$")


def fnum(s):
    s = s.strip()
    if s.startswith("0x"):
        return struct.unpack(">d", bytes.fromhex(s[2:].zfill(16)))[0]
    return float(s)


class PsReader:
    def __init__(self, ps_txt, slots, vsmap):
        self.ir = IR(ps_txt)
        self.slots = slots
        self.vsmap = vsmap
        self.ins, _ = sig_lists(self.ir)
        self.unknown = 0
        self.dropped = 0

    def tex_slot(self, h):
        x = self.ir.handles.get(h)
        if not x or x[0] != 0:
            return None
        reg = self.ir.tex_reg.get(x[1])
        return self.slots[reg] if reg is not None and reg < len(self.slots) else None

    def inp(self, d):
        m = re.match(r"call float @dx.op.loadInput.f32\(i32 4, i32 (\d+), i32 0, i8 (\d)", d)
        if not m:
            return None
        sem = self.ins.get(int(m.group(1)))
        v = self.vsmap.get((sem, int(m.group(2)))) if sem else None
        return v

    def expr(self, v, depth=0):
        """expression tree of an SSA float value: ('c', x) | ('v', slot, comp) | (op, args...)"""
        v = v.strip()
        if not v.startswith("%"):
            try:
                return ("c", fnum(v))
            except Exception:
                return ("c", 0.0)
        k = v[1:]
        d = self.ir.defs.get(k)
        if d is None or depth > 80:
            self.unknown += 1
            return ("c", 0.0)
        if "loadInput" in d:
            s = self.inp(d)
            if s is None:
                self.unknown += 1
                return ("c", 0.0)
            return ("v", s[0], s[1])
        if d.startswith("extractvalue %dx.types.ResRet.f32"):
            return ("c", 0.5)                      # height / mask texture: mid value
        if d.startswith("extractvalue %dx.types.CBufRet"):
            self.unknown += 1
            return ("c", 0.0)
        m = re.match(r"(fadd|fsub|fmul|fdiv)(?: \w+)* float (\S+), (\S+)", d)
        if m:
            op = {"fadd": "add", "fsub": "sub", "fmul": "mul", "fdiv": "div"}[m.group(1)]
            return (op, self.expr(m.group(2), depth + 1), self.expr(m.group(3), depth + 1))
        m = re.match(r"call float @dx.op.(?:unary|binary|tertiary).f32\(i32 (\d+), (.*)\)", d)
        if m:
            code = int(m.group(1))
            a = [x.replace("float ", "").strip() for x in m.group(2).split(", ")]
            name = {7: "sat", 6: "abs", 35: "max", 36: "min", 46: "fma"}.get(code)
            if name == "fma":
                return ("add", ("mul", self.expr(a[0], depth + 1), self.expr(a[1], depth + 1)), self.expr(a[2], depth + 1))
            if name:
                return (name,) + tuple(self.expr(x, depth + 1) for x in a)
            self.unknown += 1
            return ("c", 0.5)
        m = re.match(r"select i1 (\S+), float (\S+), float (\S+)", d)
        if m:
            return ("sel", self.cond(m.group(1), depth + 1), self.expr(m.group(2), depth + 1), self.expr(m.group(3), depth + 1))
        m = re.match(r"phi float (.*)", d)
        if m:
            ops = [x.strip(" [").split(",")[0].strip() for x in m.group(1).split("], ")]
            # the skip paths of a zero weight give literal 0 / the unchanged value: take the computed operand
            cand = [o for o in ops if o.startswith("%")]
            return self.expr(cand[0] if cand else ops[0], depth + 1)
        self.unknown += 1
        return ("c", 0.5)

    def cond(self, c, depth):
        if not c.strip().startswith("%"):
            return ("c", 1.0 if c.strip() == "true" else 0.0)
        d = self.ir.defs.get(c.strip("%"), "")
        m = re.match(r"fcmp (?:fast )?(\w+) float (\S+), (\S+)", d)
        if m:
            op = {"olt": "lt", "ult": "lt", "ogt": "gt", "ugt": "gt", "ole": "le", "ule": "le", "oge": "ge", "uge": "ge",
                  "oeq": "eq", "ueq": "eq", "one": "ne", "une": "ne"}.get(m.group(1), "ne")
            return (op, self.expr(m.group(2), depth), self.expr(m.group(3), depth))
        self.unknown += 1
        return ("c", 1.0)

    def weight_of_block(self, blk):
        """the value W of the branch 'fcmp oeq W, 0 -> skip' whose false edge enters block blk"""
        lines = self.ir.lines
        pat = re.compile(r"br i1 %(\d+), label %(\d+), label %" + blk + r"\b")
        for ln in lines:
            m = pat.search(ln)
            if m:
                d = self.ir.defs.get(m.group(1), "")
                mm = re.match(r"fcmp (?:fast )?oeq float %(\d+), 0\.000000e\+00", d)
                if mm:
                    return "%" + mm.group(1)
        return None

    def layers(self):
        out = []
        done = set()
        for k, d in sorted(self.ir.defs.items(), key=lambda kv: self.ir.line_of[kv[0]]):
            m = re.match(r"call %dx.types.ResRet.f32 @dx.op.sample\w*.f32\(i32 \d+, %dx.types.Handle %(\d+), %dx.types.Handle %\d+, float ([^,]+), float ([^,]+)", d)
            if not m:
                continue
            sl = self.tex_slot(m.group(1))
            mm = re.match(r"g_tNdFetchBaseColor(\d\d)Map$", sl or "")
            if not mm or not m.group(2).startswith("%") or mm.group(1) in done:
                continue
            nn = mm.group(1)
            done.add(nn)
            uv = self.uv(m.group(2), m.group(3))
            blk = self.ir.block_of[k]
            w = self.weight_of_block(blk)
            before = self.unknown
            wexpr = ser(fold(self.expr(w))) if w else "1"
            # a weight that reads per-draw constants (instance tint palettes, cbuffers) or has no skip branch is not known offline:
            # leave that layer out rather than guess (the first layer stays, it is what the editor drew before)
            if out and (w is None or self.unknown > before):
                self.dropped += 1
                continue
            out.append((nn, self.op_of(k, w), uv, wexpr))
        return out

    def uv(self, a, b):
        def one(x):
            x = x.strip()
            sc = 1.0
            for _ in range(8):
                d = self.ir.defs.get(x[1:], "") if x.startswith("%") else ""
                m = re.match(r"fmul(?: \w+)* float (\S+), (\S+)", d)
                if m:
                    p, q = m.group(1), m.group(2)
                    if not p.startswith("%"):
                        p, q = q, p
                    try:
                        sc *= fnum(q)
                    except Exception:
                        return None
                    x = p
                    continue
                s = self.inp(d) if d else None
                return (s, sc) if s else None
            return None
        u, v = one(a), one(b)
        if not u or not v or u[0][0] != v[0][0]:
            return "1,0,1,1,1"
        return "%d,%d,%d,%g,%g" % (u[0][0], u[0][1], v[0][1], u[1], v[1])

    def op_of(self, sample, w):
        """multiply layer when the sampled colour multiplies the colour so far (a phi other than the weight), lerp when it is
        subtracted from / blended with it"""
        wid = (w or "%").strip("%")
        ex = [k for k in self.ir.uses(sample) if self.ir.defs[k].startswith("extractvalue")]
        frontier = list(ex)
        for _ in range(3):
            nxt = []
            for k in frontier:
                for u in self.ir.uses(k):
                    d = self.ir.defs[u]
                    m = re.match(r"(fmul|fsub)(?: \w+)* float %(\d+), %(\d+)", d)
                    if m:
                        other = m.group(3) if m.group(2) == k else m.group(2)
                        if other != wid and self.ir.defs.get(other, "").startswith("phi"):
                            return "mul" if m.group(1) == "fmul" else "lerp"
                    nxt.append(u)
            frontier = nxt
        return "lerp"


def fold(t):
    """constant folding (texture samples are already 0.5)"""
    if t[0] in ("c", "v"):
        return t
    a = [fold(x) for x in t[1:]]
    if all(x[0] == "c" for x in a):
        return ("c", evaluate((t[0],) + tuple(a), None))
    op = t[0]
    c = [x[1] if x[0] == "c" else None for x in a]
    if op == "mul" and (c[0] == 0 or c[1] == 0):
        return ("c", 0.0)
    if op == "mul" and c[0] == 1:
        return a[1]
    if op in ("mul", "div") and c[1] == 1:
        return a[0]
    if op == "add" and c[0] == 0:
        return a[1]
    if op in ("add", "sub") and c[1] == 0:
        return a[0]
    if op == "sat" and a[0][0] == "sat":
        return a[0]
    if op == "sel" and c[0] is not None:
        return a[1] if c[0] else a[2]
    return (op,) + tuple(a)


def evaluate(t, vin):
    op = t[0]
    if op == "c":
        return t[1]
    if op == "v":
        return vin[(t[1], t[2])] if vin else 0.0
    a = [evaluate(x, vin) for x in t[1:]]
    if op == "add":
        return a[0] + a[1]
    if op == "sub":
        return a[0] - a[1]
    if op == "mul":
        return a[0] * a[1]
    if op == "div":
        return a[0] / a[1] if a[1] else 0.0
    if op == "sat":
        return min(max(a[0], 0.0), 1.0)
    if op == "abs":
        return abs(a[0])
    if op == "min":
        return min(a)
    if op == "max":
        return max(a)
    if op == "sel":
        return a[1] if a[0] else a[2]
    return float({"lt": a[0] < a[1], "gt": a[0] > a[1], "le": a[0] <= a[1], "ge": a[0] >= a[1], "eq": a[0] == a[1],
                  "ne": a[0] != a[1]}[op])


def ser(t):
    if t[0] == "c":
        return "%g" % t[1]
    if t[0] == "v":
        return "v(%d,%d)" % (t[1], t[2])
    return "%s(%s)" % (t[0], ",".join(ser(x) for x in t[1:]))


def main(argv):
    if len(argv) < 3:
        print(__doc__)
        return 2
    dxc, out_path, paks = argv[0], argv[1], argv[2:]
    if len(paks) == 1 and os.path.isdir(paks[0]):
        dd = paks[0]
        paks = sorted((os.path.join(dd, f) for f in os.listdir(dd) if f.endswith(".pak") and not f.endswith("-phys.pak")),
                      key=os.path.getsize)
    cache = os.path.join(os.path.dirname(os.path.abspath(out_path)), "layer-blend-tmp")
    os.makedirs(cache, exist_ok=True)
    rows, seen = {}, set()
    for pi, p in enumerate(paks):
        try:
            pk = Pak(p)
            mats = materials(pk)
        except Exception as ex:
            print("skip", p, ex)
            continue
        for name, slots, vs, ps in mats:
            key = name.split(",")[0]
            if key in seen:
                continue
            seen.add(key)
            try:
                vmap = vs_slots(disasm(dxc, vs, cache))
                rd = PsReader(disasm(dxc, ps, cache), slots, vmap)
                lay = rd.layers()
            except Exception as ex:
                print("  material", key, "failed:", ex)
                continue
            if not lay or (len(lay) == 1 and lay[0][2] == "1,0,1,1,1"):
                continue                          # one layer on UV0: the editor draws that already
            h = 0xcbf29ce484222325
            for c in key.encode():
                h = ((h ^ c) * 0x100000001b3) & 0xFFFFFFFFFFFFFFFF
            rows[h] = "%016x\t%s\t%s" % (h, key, ";".join("|".join(x) for x in lay))
        print(pi + 1, len(paks), os.path.basename(p), "materials", len(rows), flush=True)
    with open(out_path, "w", encoding="utf8", newline="\n") as o:
        for h in sorted(rows, key=lambda x: rows[x].split("\t")[1]):
            o.write(rows[h] + "\n")
    print("written", len(rows))
    return 0


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
