"""Workbench models for the editor's workbench placer.  Most workbenches of the game are part of a level, not loose objects: such a bench is cut out of its
level as a level prefab (tools/maps/prefab_level.py; render only, no collision).  The game loads the moved copy as an extra level of the menu scene.

  python bench_models.py scan  <out.tsv>                         every level of the game's archives that holds something named like a workbench (slow, reads only)
  python bench_models.py build <scan.tsv> <bench-guns folder>    cuts the benches out (re/maps/level-prefab-cache/bench-*) and writes benches.json
  python bench_models.py place <prefab name> x y z yaw <out dir> [level name]     one moved copy; prints the level name and its pak68.txt lines

Needs T2R_MAPS_TOOLS = folder with prefab_level.py when it is not the repo's tools/maps."""
import collections
import glob
import json
import os
import re
import sys
import zlib

HERE = os.path.dirname(os.path.abspath(__file__))
REPO = os.path.abspath(os.path.join(HERE, "..", "..", "..", ".."))
sys.path.insert(0, os.path.join(REPO, "tools"))
sys.path.insert(0, os.environ.get("T2R_MAPS_TOOLS") or os.path.join(REPO, "tools", "maps"))
WORDS = r"work[_-]?bench|work[_-]?table|work[_-]?station|gun[_-]?bench|craft[_-]?(?:bench|table)|tool[_-]?bench|reload(?:ing)?[_-]?bench"
PAT = re.compile(WORDS, re.I)
SKIP = re.compile(r"light|cable|lamp|glow|decal|shadow|interact|invisible|parts-bin|pegboard|tool-holder|divider|printer", re.I)
GAME = os.environ.get("T2R_TLOU2_DIR", r"C:\Games\The Last of Us Part II Remastered")


def scan(out):
    import dsar_list
    pat = re.compile(rb"[A-Za-z0-9_\-./|:]{0,120}(?:" + WORDS.encode() + rb")[A-Za-z0-9_\-./|:]{0,100}", re.I)
    seen = set()
    with open(out, "w", encoding="utf8") as o:
        for a in sorted(glob.glob(os.path.join(GAME, "build", "pc", "main", "*.psarc"))):
            b = os.path.basename(a)
            if re.search(r"texture|sound|movie|audio|voice|anim|sfx|mus", b):
                continue
            d, ent, bs, bsz = dsar_list.open_files(a)
            for p in [p for p in ent if p.endswith(".pak") and p not in seen and not re.search(r"(-audio|-script|-col|-dict|-phys|texture)[^/]*\.pak$|(anim|soundbank)", p)]:
                seen.add(p)
                c = collections.Counter(m.group(0).decode() for m in pat.finditer(dsar_list.extract(d, ent, bs, bsz, p)))
                for s, q in c.items():
                    o.write("\t".join((b, p, str(q), s)) + "\n")
            o.flush()
            print(b, flush=True)


def level_source(le, lv, archive):
    """the level's pak (also levels that are not in a world archive)"""
    src = os.path.join(le.CACHE, "src")
    try:
        return le.fetch(lv, src, None, ("",))[""]
    except SystemExit:
        import dsar_list
        d, ent, bs, bsz = dsar_list.open_files(os.path.join(GAME, "build", "pc", "main", archive))
        f = os.path.join(src, lv + ".pak")
        open(f, "wb").write(dsar_list.extract(d, ent, bs, bsz, "pak68/" + lv + ".pak"))
        return f


PLACES = {"flo": "Flooded city", "flc": "Flooded city", "fob": "WLF base", "wat": "Seattle", "res": "Seattle", "sea": "Downtown Seattle", "med": "Seattle", "nor": "Seattle hospital", "tra": "Seattle", "ski": "Seattle coast", "ref": "Seattle coast",
          "san": "Santa Barbara", "pat": "Jackson", "jac": "Jackson", "afm": "Scar island", "sle": "Scar island", "scar": "Scar island", "aqu": "Aquarium", "the": "Theater", "theater": "Theater", "hub": "No Return hub", "gas": "Seattle", "joel": "Jackson", "efg": "Jackson"}
CODES = {"t2r", "prop", "props", "wat", "res", "aqu", "jac", "fob", "sea", "sle", "afm", "san", "far", "med", "her", "hub", "flo", "flc", "nor", "ref", "ski", "tra", "pat", "the", "sew", "hil", "tun", "cap", "grp", "ind"}
WORDS_ = {"hosp": "hospital", "radiotower": "radio tower", "int": "interior", "mil": "military", "cel": "phone", "morge": "morgue", "lot": "parking lot", "printship": "print shop", "cc": "office", "autoshop": "car repair shop", "joel": "Joel's"}
PLAIN = {"res-workbench-a": "Ruins workbench", "pat-workbench": "Library workbench", "sea-hub-workbench": "Downtown workbench", "scar-workbench-a": "Scar workbench with shelf", "scar-workbench-temporary-b": "Scar workbench, makeshift"}


def where(asset, level):
    """where in the game: by the first code word of the asset that is known, else of the level"""
    for t in (re.sub(r"^t2r-", "", asset), re.sub(r"^t2r-", "", level)):
        for w in re.split(r"[-_]", t)[:2]:
            if w in PLACES:
                return PLACES[w]
    return "Story"


def label(asset):
    """a readable name: t2r-theater-workbench-a -> Theater workbench A"""
    if re.sub(r"\.ma$", "", asset).lower() in PLAIN:
        return PLAIN[re.sub(r"\.ma$", "", asset).lower()]
    s = re.sub(r"\.ma$", "", asset).replace("_", "-").lower()
    w = [WORDS_.get(x, x) for x in s.split("-") if x]
    while len(w) > 1 and w[0] in CODES:
        w = w[1:]
    w = [x.upper() if len(x) == 1 else x for x in w if x not in CODES]
    t = " ".join(w)
    return t[:1].upper() + t[1:]


NOT_BENCH = re.compile(r"^(anim-|audio-|part-|t2r-anim-|invisible-)|-jar$|spray-can|^bow-workbench|-lights|-ingame$|-phys$|texturedict", re.I)
LABELS = {"workbench": "Story workbench", "nor-park-workbench": "Park workbench", "scar-furniture-workbench-b": "Scar timber bench"}


def loose():
    """the workbenches that are actors of their own"""
    import editor_geometry as EG
    return [k for k, v in EG.index().items() if v[1].startswith("actor97/") and PAT.search(k) and not NOT_BENCH.search(k)]


def actor(P, a, guns):
    """an actor's model as a pak of its own beside the list; None: nothing to draw"""
    import editor_geometry as EG
    import numpy as np
    if NOT_BENCH.search(a):
        return None
    x = EG.index().get(a)
    if not x or not x[1].startswith("actor97/"):
        return None
    f = os.path.join(guns, "bench-" + a + ".pak")
    open(f, "wb").write(EG.extract(*EG.open_files(os.path.join(EG.MAIN, x[0])), x[1]))
    p = P.ndpak.Pak(f)
    names = [n.decode() for n in set(re.findall(rb"pmCollection0\.([A-Za-z0-9_\-]+)", bytes(p.d))) if n != b"art"]
    inner = a if a in names else min(names, key=len) if names else ""
    lo, hi = np.full(3, 1e9), np.full(3, -1e9)
    for sm in p.submeshes:
        pos = p.positions(sm)
        if pos is None or not len(pos):
            continue
        pos = np.asarray(pos, float).reshape(-1, 3)
        if not np.isfinite(pos).all() or np.abs(pos).max() > 50:      # (a surface stored another way)
            continue
        lo, hi = np.minimum(lo, pos.min(0)), np.maximum(hi, pos.max(0))
    print("actor", a, inner, np.round(hi - lo, 2), flush=True)
    if not inner or max(hi - lo) > 7:
        os.remove(f)
        return None
    return {"actor": a, "art": "bench-" + a, "pak": os.path.basename(f), "inner": inner, "label": LABELS.get(a, label(a)), "where": where(a, ""), "level": a}


def cut(P, name, lv, src, p, insts, main):
    """the level with only this placement left"""
    le = P.le
    import numpy as np
    lvl = P.level_name(name)
    out = os.path.join(P.OUT, name)
    os.makedirs(out, exist_ok=True)
    lo, hi = np.array(main.wlo, float) - 0.05, np.array(main.whi, float) + 0.05
    keep = {main.pak_off}
    for it in insts:                                        # a bench whose table is another object (tools on a fallen arcade machine)
        if it.wlo is None or it.loc is not None or it.pak_off in keep or not it.names:
            continue
        a, b = np.array(it.wlo, float), np.array(it.whi, float)
        x = np.minimum(b, main.whi)[[0, 2]] - np.maximum(a, main.wlo)[[0, 2]]
        if (x > 0).all() and x[0] * x[1] > 0.6 * np.prod((np.array(main.whi) - main.wlo)[[0, 2]]) and 0.6 < b[1] - main.wlo[1] < 1.3 and abs(a[1] - main.wlo[1]) < 0.4 and max(b - a) < 4:
            print("   with", hex(it.pak_off), [os.path.basename(n) for n, _ in it.names][:2])
            keep.add(it.pak_off)
            lo, hi = np.minimum(lo, a - 0.05), np.maximum(hi, b + 0.05)
    s = {"name": name, "level": lv, "record": "%#x" % main.pak_off}
    r = {"box": [float(x) for x in list(lo) + list(hi)], "keep": sorted(keep), "hide": sorted(it.pak_off for it in insts if it.loc is None and it.pak_off not in keep)}
    e, _ = P.edits(s, r, {})
    plans = le.plan_edits([e[0]], p, None)
    try:
        plans += le.plan_edits([e[1]], p, None)
    except SystemExit as ex:
        print("   visibility not opened:", ex)
    f = os.path.join(out, lvl + ".pak")
    le.apply_plans(plans, open(src, "rb").read(), None, f, None, lambda *a: None, p)
    try:
        blk = P.block_lines(s, lvl, False)
    except SystemExit as ex:
        print("   no level block:", ex)
        blk = ["level-name " + lvl, "level-id " + lvl, "package " + lvl]
    piv = [float((main.wlo[0] + main.whi[0]) / 2), float(main.wlo[1]), float((main.wlo[2] + main.whi[2]) / 2)]
    json.dump(dict(s, level_name=lvl, kept=["%#x" % o for o in r["keep"]], hidden=len(r["hide"]), box=r["box"], pivot=piv, pak68=blk, files=[os.path.basename(f)], render_only=True),
              open(os.path.join(out, "prefab.json"), "w", encoding="utf-8"), indent=1)


def build(tsv, guns):
    import prefab_level as P
    import numpy as np
    le = P.le
    le.CACHE = os.environ.get("T2R_LEVEL_EDIT_DIR", le.CACHE)
    levels, actors = {}, {}
    for ln in open(tsv, encoding="utf8"):
        arc, pak, _, s = ln.rstrip("\n").split("\t")
        b = os.path.basename(pak)[:-4]
        if pak.startswith("pak68/") and not b.endswith("-ingame") and ".ma" in s:
            levels.setdefault(b, arc)
        elif pak.startswith("actor97/") and PAT.search(b) and not SKIP.search(b):
            actors.setdefault(b, arc)
    found = {}
    for lv, arc in sorted(levels.items()):
        try:
            src = level_source(le, lv, arc)
            p = P.ndpak.Pak(src)
            insts = le.find_instances(p)
        except Exception as ex:
            print("!", lv, repr(ex)[:120], flush=True)
            continue
        for it in insts:
            if it.wlo is None or it.loc is not None or not it.names:
                continue
            for nm, ids in it.names:
                a = os.path.basename(nm)
                if not PAT.search(a) or SKIP.search(a):
                    continue
                sz = np.array(it.whi) - np.array(it.wlo)
                w = sorted((sz[0], sz[2]))
                if not (w[1] > 0.7 and w[1] < 7 and w[0] > 0.3 and 0.5 < sz[1] < 4.5):
                    print("  size", lv, a, np.round(sz, 2))
                    break
                if a not in found or os.path.getsize(src) < os.path.getsize(found[a][1]):
                    found[a] = (lv, src, it.pak_off, len(ids), found[a][4] | {lv} if a in found else {lv}, arc)
                else:
                    found[a][4].add(lv)
                break
        print(lv, len(found), flush=True)
    out = [{"actor": "t2r-hub-workbench", "art": "wb-bench", "label": "No Return workbench", "where": "No Return hub"}]
    for a in sorted(set(actors) | set(loose())):
        if a != "t2r-hub-workbench":
            m = actor(P, a, guns)
            if m:
                out.append(m)
    for a, (lv, src, off, n, lvs, arc) in sorted(found.items()):
        name = "bench-" + re.sub(r"-?workbench(?=-|$)", "", re.sub(r"[^a-z0-9]+", "-", re.sub(r"\.ma$", "", a).lower())).strip("-")
        if len(P.level_name(name)) >= 38:                   # (the page's actor names: under 40 characters)
            name = name[:len(name) - (len(P.level_name(name)) - 32)].rstrip("-") + "-%04x" % (zlib.crc32(a.encode()) & 0xffff)
        print(name, lv, hex(off), n, "surfaces", flush=True)
        p = P.ndpak.Pak(src)
        insts = le.find_instances(p)
        try:
            cut(P, name, lv, src, p, insts, next(i for i in insts if i.pak_off == off))
        except (SystemExit, Exception) as ex:
            print("  ! not cut:", repr(ex)[:200], flush=True)
            continue
        out.append({"actor": P.level_name(name), "art": P.level_name(name), "label": label(a), "where": where(a, lv), "level": lv + (" +%d" % (len(lvs) - 1) if len(lvs) > 1 else "")})
    json.dump(out, open(os.path.join(guns, "benches.json"), "w", encoding="utf8"), indent=1)
    print(len(out), "models")


def drop_hidden(le, f, kept):
    """The triangles that only the hidden objects use become zeros: the file keeps its size and layout, but packs much smaller.
    -> bytes cleared"""
    p = le.ndpak.Pak(f)
    use = set()
    for it in le.find_instances(p):
        if it.pak_off in kept:
            for _, ids in it.names:
                use |= set(ids)
    if not use:
        raise SystemExit("no shown meshes in " + f)
    def ranges(sm):
        yield sm["index"], sm["index"] + 2 * sm["icount"]
        for st in sm["streams"]:
            if st["buf"]:
                yield st["buf"], st["buf"] + st["size"]
    d = bytearray(p.d)
    keep = bytearray(len(d))                                  # 1 = something shown reads it, or no mesh at all
    for i, sm in enumerate(p.submeshes):
        if i in use:
            for a, b in ranges(sm):
                a, b = max(0, a - 64), min(len(d), b + 64)    # (the bit reader looks a little past the end)
                keep[a:b] = bytes([1]) * (b - a)
    n = 0
    for i, sm in enumerate(p.submeshes):
        if i not in use:
            for a, b in ranges(sm):
                if a <= 0 or b > len(d):
                    continue
                while a < b:                                   # (the parts nothing shown reads)
                    while a < b and keep[a]:
                        a += 1
                    e = keep.find(1, a, b)
                    e = b if e < 0 else e
                    d[a:e] = bytes(e - a)
                    n += e - a
                    a = e
    # nothing that is not mesh data may change: every page pointer, and the shown meshes
    q = le.ndpak.Pak.__new__(le.ndpak.Pak)
    open(f + ".tmp", "wb").write(d)
    q.__init__(f + ".tmp")
    assert q.fix == p.fix and len(q.submeshes) == len(p.submeshes) and all(q.q(o) == p.q(o) for o in p.fix), "a pointer was cleared"
    for i in use:
        for a, b in ranges(p.submeshes[i]):
            assert q.d[a:b] == p.d[a:b], "a shown mesh was cleared"
    assert [x[:3] for x in q.items] == [x[:3] for x in p.items], "an item was cleared"
    os.replace(f + ".tmp", f)
    return n


def place(name, pos, yaw, out, lvl=None):
    """-> (level name, pak68.txt lines) of a copy moved so that the prefab's pivot stands at pos"""
    import prefab_level as P
    le = P.le
    src = os.path.join(P.OUT, name)
    meta = json.load(open(os.path.join(src, "prefab.json"), encoding="utf-8"))
    base = meta["level_name"]
    lvl = lvl or base + "-1"
    p = P.ndpak.Pak(os.path.join(src, base + ".pak"))
    piv, ang, delta = P._pose(meta, {"pos": pos, "yaw": yaw})
    e = {"name": name, "level": meta["level"], "box": meta["box"], "action": "transform", "render": {"offsets": meta["kept"]}, "collision": False,
         "pivot": [float(x) for x in piv], "angle": ang, "delta": [float(x) for x in delta]}
    os.makedirs(out, exist_ok=True)
    f = os.path.join(out, lvl + ".pak")
    le.apply_plans(le.plan_edits([e], p, None), open(os.path.join(src, base + ".pak"), "rb").read(), None, f, None, lambda *a: None, p)
    drop_hidden(le, f, {x.pak_off for x in le.find_instances(le.ndpak.Pak(f)) if x.pak_off in {int(k, 16) for k in meta["kept"]}})
    return lvl, [ln.replace(base, lvl) if ln.endswith(" " + base) else ln for ln in meta["pak68"]]


if __name__ == "__main__":
    if sys.argv[1] == "scan":
        scan(sys.argv[2])
    elif sys.argv[1] == "build":
        build(*sys.argv[2:4])
    else:
        print("\n".join(sum(([a] if isinstance(a, str) else a for a in place(sys.argv[2], [float(x) for x in sys.argv[3:6]], float(sys.argv[6]), sys.argv[7], *sys.argv[8:9])), [])))
