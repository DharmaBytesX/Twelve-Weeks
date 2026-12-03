"""Prefabs of baked level objects (a house) = an extra LEVEL that holds only that object (plan: tools/local/SceneEditor/PREFAB-LEVEL-PLAN.md).

A baked house is placement records in a level pak + its triangles in a -phys pak.  Copying the records inside one pak crashed clients
(shared light / probe blocks), so a prefab is a copy of the source level with everything else hidden, registered as a level of its own
(pak68.txt block) and added to a map's level list, the same route the Part I levels take.

  tools/maps/data/level-prefabs/<name>.json  (the Scene Editor's "Save as Prefab" writes it; hand-written works too)
    {"name": "house-f",
     "level": "t2r-res-neighborhood-fight-houses-layout-1",   # level pak with the render records
     "phys_level": "t2r-res-neighborhood-fight-houses",       # level whose -phys holds its collision (default: "level" if it has a -phys,
                                                              #   else "level" without its -layout-N suffix)
     "record": "0x61db50",                                    # the main placement (pak offset of its matrix: level_edit.py find / group)
     "records": ["0x623270", ...],                            # optional: more placements; default = every placement wholly inside the
                                                              #   main record's world box grown by "margin" (doors, windows, shelves)
     "margin": 0.3,                                           # m
     "pivot": [x, y, z],                                      # optional: default = bottom centre of the main record's world box
     "collision": "shape",                                    # with "items": shape (default) = collision that lies on the kept faces | box | none
     "items": [                                               # optional (the Scene Editor's Prefab editor): exactly these objects and faces
       {"record": "0x..",                                     #   placement or draw entry offset; null = a world mesh, found by its submeshes
        "shown": ["0x<submesh record>", ...],                 #   the submeshes the editor showed (LOD 0, no shadow proxies)
        "cut": {"0x<submesh record>": [[first, end), ...]}}]} #   faces taken out of those submeshes (index order of the pak)

  python prefab_level.py show <name>              # the resolved records, box, pivot and the collision kept (nothing written)
  python prefab_level.py place <name> x y z [yaw] [--out DIR]   # one moved copy t2r-pf-<name>-1 (test; the map build calls place())
  python prefab_level.py extract <name> [--out DIR]
      -> <out>/t2r-pf-<name>.pak         the source level pak, every other placement hidden (level_edit "remove": hide_dy -1000),
                                          VIS_INFO_1 opened (every cell sees what any cell sees) so the copy is never culled when moved
         <out>/t2r-pf-<name>-phys.pak    the phys level's -phys pak with only the triangles inside the main record's box (+ margin)
         <out>/prefab.json               resolved spec + the pak68.txt block lines
      default out: re/maps/level-prefab-cache/<name>

Not in the copy: the -ingame package (spawners / scripts of the source level, they would spawn twice) and FEATURE_DB_2 climb / cover
edges (those live in the MAP pak; the map build adds them, vehicle_prefabs.py style).  The lightmap atlas and textures stay: the pak points
into the game's texture dicts by hash, and the source level's -dict package is listed in the block.
"""
import json
import os
import re
import sys

import numpy as np

HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, HERE)


def _git_main():
    """first entry of `git worktree list` = the main checkout (None outside git)"""
    try:
        import subprocess
        out = subprocess.run(["git", "-C", HERE, "worktree", "list", "--porcelain"], capture_output=True, text=True, timeout=30).stdout
        return next((os.path.normpath(ln[9:].strip()) for ln in out.splitlines() if ln.startswith("worktree ")), None)
    except Exception:
        return None


try:
    import havok_convert  # noqa: F401,E402
except ImportError:         # a sparse worktree (tools/maps only): level_edit's tools/part1 + tools/models from the main checkout
    _gm = os.environ.get("T2R_MAIN_ROOT") or _git_main()
    if _gm:
        sys.path += [os.path.join(_gm, "tools", "part1"), os.path.join(_gm, "tools", "models")]
import level_edit as le  # noqa: E402
import ndpak  # noqa: E402

def _main_root():
    """the main checkout (re/modfs/pak68.txt, the source-pak cache): T2R_MAIN_ROOT, level_edit's MAIN, else the first entry of
    `git worktree list` (a sparse worktree has no re/modfs)"""
    if os.environ.get("T2R_MAIN_ROOT") or os.path.exists(os.path.join(le.MAIN, "re", "modfs", "pak68.txt")):
        return le.MAIN
    first = _git_main()
    return first if first and os.path.exists(os.path.join(first, "re", "modfs", "pak68.txt")) else le.MAIN


MAIN = _main_root()
if MAIN != le.MAIN and not os.environ.get("T2R_LEVEL_EDIT_DIR"):
    le.CACHE = os.path.join(MAIN, "re", "maps", "level-edit-cache")
DATA = os.path.join(HERE, "data", "level-prefabs")
OUT = os.path.join(MAIN, "re", "maps", "level-prefab-cache")
PAK68 = os.path.join(MAIN, "re", "modfs", "pak68.txt")
if not os.path.exists(PAK68) and os.environ.get("T2R_GAME_MAIN"):      # a copy without the checkout: the game's own list
    PAK68 = os.path.join(os.environ["T2R_GAME_MAIN"], "pak68.txt")
PREFIX = "t2r-pf-"
MERGED_SKIP = ("terrain", "-veg", "ivy", "grass", "foliage")   # world-space merged meshes NOT taken into a prefab (ground, vegetation)


PROP_SIZE = 6.0                # an object narrower than this (m) is a prop: of a merged mesh only whole pieces inside its own box belong to it
PROP_SLACK = 0.1


def level_name(name):
    return PREFIX + name


def load(name):
    p = name if name.endswith(".json") else os.path.join(DATA, name + ".json")
    s = json.load(open(p, encoding="utf-8"))
    if not re.fullmatch(r"[a-z0-9][a-z0-9-]*", s.get("name", "")):
        raise SystemExit("prefab %s: 'name' must be lower case letters, digits and '-' (it becomes the level name)" % p)
    return s


def _off(x):
    return int(x, 16) if isinstance(x, str) else int(x)


def phys_level(s, game=None):
    if s.get("phys_level"):
        return s["phys_level"]
    try:
        le.fetch(s["level"], os.path.join(le.CACHE, "src"), game, ("-phys",))
        return s["level"]
    except SystemExit:
        return re.sub(r"-layout-\d+$", "", s["level"])


def resolve(s, game=None, log=print):
    if s.get("items"):
        return resolve_items(s, game, log)
    return resolve_record(s, game, log)


def resolve_record(s, game=None, log=print):
    """-> dict: render pak path, phys pak path, instances, main instance, kept / hidden offsets, world box, pivot"""
    src = le.fetch(s["level"], os.path.join(le.CACHE, "src"), game, ("",))[""]
    pl = phys_level(s, game)
    phys = le.fetch(pl, os.path.join(le.CACHE, "src"), game, ("-phys",))["-phys"]
    p = ndpak.Pak(src)
    insts = le.find_instances(p)
    by = {it.pak_off: it for it in insts}

    def placement(o):
        """a placement offset, or (Scene Editor MapItem.RecordOffset) one draw entry of a placement -> the placement's offset"""
        if o in by:
            return o
        h = le.entry_of(p, insts + list(le._variants(p).values()), o)
        return h[0].pak_off if h is not None else o
    main_off = placement(_off(s["record"]))
    main = by.get(main_off)
    if main is None or main.wlo is None:
        raise SystemExit("prefab %s: no placement with a world box at %#x in %s" % (s["name"], main_off, s["level"]))
    m = float(s.get("margin", 0.3))
    lo, hi = np.array(main.wlo, float) - m, np.array(main.whi, float) + m
    if s.get("records") is not None:
        keep = {main_off} | {placement(_off(x)) for x in s["records"]}
        miss = sorted(o for o in keep if o not in by)
        if miss:
            raise SystemExit("prefab %s: no placement at %s" % (s["name"], ", ".join("%#x" % o for o in miss)))
    else:
        keep = {it.pak_off for it in insts if it.wlo is not None and it.loc is None
                and (np.array(it.wlo) >= lo).all() and (np.array(it.whi) <= hi).all()}
        keep.add(main_off)
    # merged world-space meshes (one record, identity matrix) that hold part of the object: the level's baked shadow caster (the house's
    # shadow) and the merged art mesh (porch / foundation bits).  Kept and cut to the box; terrain / vegetation are not taken (MERGED_SKIP).
    merged = sorted(it.pak_off for it in insts if it.loc is None and it.pak_off not in keep and it.names and np.allclose(it.M, np.eye(4))
                    and not any(any(k in n for k in MERGED_SKIP) for n, _ in it.names))
    keep |= set(merged)
    # draw entries (it.loc set) of a kept placement go with it; every other top-level placement is hidden
    hide = sorted(it.pak_off for it in insts if it.loc is None and it.pak_off not in keep)
    piv = s.get("pivot") or [float((main.wlo[0] + main.whi[0]) / 2), float(main.wlo[1]), float((main.wlo[2] + main.whi[2]) / 2)]
    log("prefab %s: %s placement %#x (%s), %d kept, %d hidden; collision from %s-phys" % (
        s["name"], s["level"], main_off, main.names[0][0] if main.names else "?", len(keep), len(hide), pl))
    return {"render": src, "phys": phys, "phys_level": pl, "pak": p, "insts": insts, "main": main, "keep": sorted(keep),
            "hide": hide, "merged": [(o, by[o].names[0][0]) for o in merged if by[o].names], "box": [float(x) for x in list(lo) + list(hi)], "pivot": [float(x) for x in piv]}


LOD_OR_PROXY = re.compile(r"_LOD(Shape)?[1-9]|shadow", re.I)      # submeshes that are not drawn up close


def _world(T, M):
    return (np.concatenate([T, np.ones(T.shape[:2] + (1,))], 2) @ M)[:, :, :3]


def _ranges(rr, n):
    out = np.zeros(n, bool)
    for a, b in rr:
        out[max(0, int(a)):int(b)] = True
    return out


def samples(W, step=0.15):
    """points on triangles W (n, 3, 3), at most about `step` m apart (at least the centroid)  -> (m, 3)"""
    if not len(W):
        return np.zeros((0, 3))
    e = np.max(np.stack([np.linalg.norm(W[:, i] - W[:, (i + 1) % 3], axis=1) for i in range(3)], 1), 1)
    k = np.clip(np.ceil(e / step), 1, 64).astype(int)
    out = []
    for n in np.unique(k):
        g = [((i + 1 / 3.0) / n, (j + 1 / 3.0) / n) for i in range(n) for j in range(n - i)]
        b = np.array([(1 - u - v, u, v) for u, v in g])
        out.append(np.einsum("kc,ncd->nkd", b, W[k == n]).reshape(-1, 3))
    return np.concatenate(out)


class NearKept:
    """is a triangle part of the kept faces? the nearest visible surface of most of its points must be a kept one"""

    def __init__(self, kept, other):
        from scipy.spatial import cKDTree
        a, b = samples(kept), samples(other)
        self.n = len(a)
        self.t = cKDTree(np.concatenate([a, b])) if len(a) + len(b) else None

    def of(self, W, reach):
        """bool per triangle of W"""
        if self.t is None or not len(W) or not self.n:
            return np.zeros(len(W), bool)
        b = np.array([(1 / 3, 1 / 3, 1 / 3), (.8, .1, .1), (.1, .8, .1), (.1, .1, .8), (.45, .45, .1), (.1, .45, .45), (.45, .1, .45)])
        P = np.einsum("kc,ncd->nkd", b, W).reshape(-1, 3)
        d, i = self.t.query(P, distance_upper_bound=reach + 0.15, workers=2)
        ok = (np.isfinite(d) & (i < self.n)).reshape(-1, len(b))
        return ok.sum(1) * 2 >= len(b)


def resolve_items(s, game=None, log=print):
    """resolve() for a spec with "items": the objects and faces picked in the Scene Editor"""
    src = le.fetch(s["level"], os.path.join(le.CACHE, "src"), game, ("",))[""]
    pl = phys_level(s, game)
    phys = le.fetch(pl, os.path.join(le.CACHE, "src"), game, ("-phys",))["-phys"]
    p = ndpak.Pak(src)
    insts = le.find_instances(p)
    var = le._variants(p)
    by = {it.pak_off: it for it in insts}
    sub_at = {sm["offset"]: i for i, sm in enumerate(p.submeshes)}
    owner = {}
    for it in insts:
        for _n, ids in it.names:
            for i in ids:
                owner.setdefault(i, []).append(it)
    keep, entries, parts, warn = set(), {}, [], []
    for x in s["items"]:
        shown = [sub_at.get(_off(o)) for o in x.get("shown") or []]
        if None in shown:
            raise SystemExit("prefab %s: a mesh of %s is not in %s: the game file changed, save the prefab again" % (s["name"], x.get("asset", "an object"), s["level"]))
        cut = {sub_at[_off(o)]: rr for o, rr in (x.get("cut") or {}).items()}
        if all(i in cut and _ranges(cut[i], p.submeshes[i]["icount"] // 3).all() for i in shown):
            continue                                            # every face cut off: the object is not in the prefab
        it = ent = None
        if x.get("record"):
            o = _off(x["record"])
            it = by.get(o) or var.get(o)
            if it is None:
                h = le.entry_of(p, insts + list(var.values()), o)
                if h is None:
                    raise SystemExit("prefab %s: no object at %#x in %s" % (s["name"], o, s["level"]))
                it = h[0]
                ent = le.entry_instance(p, h[0], h[1], h[2])
                entries.setdefault(it.pak_off, (h[2], set()))[1].add(h[1])
        else:
            own = [q for i in shown for q in owner.get(i, [])]
            if not own:
                raise SystemExit("prefab %s: %s has no record in %s" % (s["name"], x.get("asset", "a world mesh"), s["level"]))
            it = max(own, key=lambda q: sum(q is w for w in own))
        keep.add(it.pak_off)
        by.setdefault(it.pak_off, it)
        parts.append((it, (ent or it).M, shown, cut))
    # the faces that stay: a mesh that several kept objects share keeps a face when one of them keeps it
    stay, whole = {}, {}
    for it, M, shown, cut in parts:
        for i in shown:
            n = len(le.submesh_tris(p, i))
            k = ~_ranges(cut.get(i, []), n)
            if i in stay and (stay[i] != k).any():
                warn.append(p.submeshes[i]["name"].split("|")[0].split("/")[-1])
            stay[i] = stay[i] | k if i in stay else k
    for w in sorted(set(warn)):
        log("  note: %s is in the prefab more than once with different cuts; both copies keep the faces of both" % w)
    kept, other = [], []
    for it, M, shown, cut in parts:
        for i in shown:
            W = _world(le.submesh_tris(p, i), M)
            kept.append(W[stay[i]])
            other.append(W[~stay[i]])
    K = np.concatenate(kept) if kept else np.zeros((0, 3, 3))
    if not len(K):
        raise SystemExit("prefab %s: no faces are left in it" % s["name"])
    m = float(s.get("margin", 0.3))
    lo, hi = K.reshape(-1, 3).min(0) - m, K.reshape(-1, 3).max(0) + m
    # every other surface near the prefab: what lies on those does not belong to it
    for it in insts:
        if it.pak_off in keep or it.wlo is None or (it.whi < lo - 1).any() or (it.wlo > hi + 1).any():
            continue
        for _n, ids in it.names:
            for i in ids:
                if LOD_OR_PROXY.search(p.submeshes[i]["name"]):
                    continue
                W = _world(le.submesh_tris(p, i), it.M)
                if len(W):
                    c = W.mean(1)
                    other.append(W[((c >= lo - 1) & (c <= hi + 1)).all(1)])
    O = np.concatenate(other) if other else np.zeros((0, 3, 3))
    near = NearKept(K, O)
    # submeshes that are not drawn up close follow the faces: far LODs and shadow proxies of the kept objects ...
    cuts = {}
    for it, M, shown, cut in parts:
        ids = sorted({i for _n, g in it.names for i in g} | set(shown))
        if all(stay[i].all() for i in shown):
            continue
        for i in ids:
            if i in stay:
                continue
            W = _world(le.submesh_tris(p, i), M)
            k = near.of(W, 1.0)
            whole[i] = whole[i] | k if i in whole else k
    for i, k in list(stay.items()) + list(whole.items()):
        if not k.all():
            cuts[i] = np.nonzero(~k)[0]
    # ... and the level's merged shadow casters (one identity record for the whole level): only the faces that lie on the prefab
    merged = []
    for it in insts:
        if it.loc is not None or it.pak_off in keep or not it.names or not np.allclose(it.M, np.eye(4)):
            continue
        if not any("shadow" in n.lower() for n, _ in it.names) or any(k in n for n, _ in it.names for k in MERGED_SKIP):
            continue
        got = 0
        todo = {}
        for _n, ids in it.names:
            for i in ids:
                W = le.submesh_tris(p, i)
                k = np.zeros(len(W), bool)
                if len(W):
                    c = W.mean(1)
                    inb = np.nonzero(((c >= lo) & (c <= hi)).all(1))[0]
                    k[inb] = near.of(W[inb], 0.6)
                got += int(k.sum())
                todo[i] = np.nonzero(~k)[0]
        if got:
            keep.add(it.pak_off)
            merged.append((it.pak_off, it.names[0][0]))
            cuts.update(todo)
    hide = sorted({it.pak_off for it in list(insts) + list(var.values()) if it.loc is None and it.pak_off not in keep})
    hide_e = []
    for o, (n, got) in entries.items():
        a = p.ptr(by[o].pak_off + 0x90)
        if len(got) < n:
            hide_e += [a + k * le.ENTRY_STRIDE for k in range(n) if k not in got]
    main = max(parts, key=lambda q: sum(int(stay[i].sum()) for i in q[2]))[0]
    if s.get("record"):
        o = _off(s["record"])
        main = by.get(o) or next((q[0] for q in parts if q[0].pak_off == o), main)
    piv = s.get("pivot") or [float((lo[0] + hi[0]) / 2), float(lo[1] + m), float((lo[2] + hi[2]) / 2)]
    log("prefab %s: %s, %d objects, %d faces kept, %d cut off, %d other objects hidden; collision from %s-phys" % (
        s["name"], s["level"], len(parts), len(K), sum(int((~stay[i]).sum()) for i in stay), len(hide), pl))
    return {"render": src, "phys": phys, "phys_level": pl, "pak": p, "insts": insts, "main": main, "keep": sorted(keep), "hide": hide,
            "hide_entries": hide_e, "merged": merged, "cuts": cuts, "near": near, "box": [float(v) for v in list(lo) + list(hi)],
            "pivot": [float(v) for v in piv], "faces": int(len(K))}


def _pieces(T):
    """connected piece label per triangle of T (n, 3, 3), corners welded at 1 mm"""
    _u, inv = np.unique(np.round(T.reshape(-1, 3), 3), axis=0, return_inverse=True)
    inv = inv.reshape(-1, 3)
    par = list(range(len(_u)))

    def find(x):
        while par[x] != x:
            par[x] = par[par[x]]
            x = par[x]
        return x
    for a, b, c in inv:
        a = find(a)
        par[find(b)] = a
        par[find(c)] = a
    return np.array([find(a) for a in inv[:, 0]])


def stray_pieces(r, log=print):
    """A prop's merged meshes: pieces of the room that only reach into the box (the floor and wall of a level's shadow mesh, a sign beside
    the prop) are not the prop.  -> [(mesh name, submesh, triangles to cut)]: every piece with a triangle in the box that is not wholly
    inside the main placement's own box (+ PROP_SLACK).  Buildings keep the plain box cut: their parts are welded to the ground pieces."""
    m = r["main"]
    if max(float(m.whi[0] - m.wlo[0]), float(m.whi[2] - m.wlo[2])) >= PROP_SIZE:
        return []
    lo, hi = np.array(r["box"][:3]), np.array(r["box"][3:])
    ml, mh = np.array(m.wlo, float) - PROP_SLACK, np.array(m.whi, float) + PROP_SLACK
    by = {it.pak_off: it for it in r["insts"]}
    out = []
    for o, _nm in r["merged"]:
        for n, ids in by[o].names:
            for i in ids:
                T = le.submesh_tris(r["pak"], i)
                if not len(T):
                    continue
                c = T.mean(1)
                inb = ((c >= lo) & (c <= hi)).all(1)
                if not inb.any():
                    continue
                lab = _pieces(T)
                drop = []
                for k in np.unique(lab[inb]):
                    t = np.nonzero(lab == k)[0]
                    P = T[t].reshape(-1, 3)
                    if not ((P.min(0) >= ml).all() and (P.max(0) <= mh).all()):
                        drop += [int(x) for x in t]
                if drop:
                    log("  %s #%d: %d triangles of pieces that only reach into the box are cut" % (n.split("/")[-1], i, len(drop)))
                    out.append((n, i, drop))
    return out


def collision_keep(r, margin, log=print):
    """{phys item index: (all keys, kept keys)} = triangles wholly inside the main record's oriented box grown by margin (floors included)"""
    out = {}
    mode = r.get("collision")
    lo, hi = np.array(r["box"][:3]), np.array(r["box"][3:])
    for k, it in enumerate(le.phys_items(r["phys"])[1]):
        ka, T, _tg = le.hc.triangles(it.mesh)
        if len(T) == 0:
            continue
        if mode:                                          # a spec with "items"
            sel = np.zeros(len(T), bool)
            if mode == "box":
                sel = ((T.min(1) >= lo) & (T.max(1) <= hi)).all(1)
            elif mode == "shape":
                inb = np.nonzero(((T.max(1) >= lo) & (T.min(1) <= hi)).all(1))[0]
                sel[inb] = r["near"].of(T[inb], 0.6)
            out[k] = (np.asarray(ka, np.int64), np.asarray(ka, np.int64)[sel])
            continue
        kk, _ = le._tri_sel_obb(it.mesh, [r["main"]], margin, None, keep_floor=False)
        out[k] = (np.asarray(ka, np.int64), np.asarray(kk, np.int64))
    n = sum(len(v[1]) for v in out.values())
    log("  collision: %d of %d triangles kept (%d items)" % (n, sum(len(v[0]) for v in out.values()), sum(1 for v in out.values() if len(v[1]))))
    return out


def block_lines(s, lvl, phys_ok=True):
    """pak68.txt block of the prefab level: our packages + the source level's -dict package (its textures / materials).  The source
    block's cache / actor / symbol lines serve its -ingame spawners and scripts (dropped with that package); render-settings would
    override the map's lighting.  All left out (T2R_PF_FULL_BLOCK=1 keeps them, for a load test)."""
    src_lines, cur = [], False
    for ln in open(PAK68, encoding="latin1").read().split("\n"):
        if ln.startswith("level-name "):
            if cur:
                break
            cur = ln[11:].strip() == s["level"]
        if cur and ln.strip():
            src_lines.append(ln.rstrip("\r"))
    if not src_lines:
        raise SystemExit("prefab %s: no level block of %s in %s" % (s["name"], s["level"], PAK68))
    out = ["level-name " + lvl, "level-id " + lvl, "package " + lvl]
    if phys_ok:
        out.append("package " + lvl + "-phys")
    for ln in src_lines:
        if ln.startswith(("level-name ", "level-id ")):
            continue
        if ln.startswith("package "):
            pk = ln[8:].strip()
            if pk.endswith("-dict"):
                out.append(ln)            # textures / materials of the source level
            continue                      # base and -ingame are ours / dropped
        if os.environ.get("T2R_PF_FULL_BLOCK") == "1":
            out.append(ln)
    return out


def edits(s, r, keepc):
    lvl = s["level"]
    e_r = {"name": "prefab %s: everything else hidden" % s["name"], "level": lvl, "box": r["box"], "action": "remove", "tolerant": True,
           "render": {"offsets": ["%#x" % o for o in r["hide"]]}, "collision": False}
    keys = {}
    for k, (allk, kk) in keepc.items():
        kk = np.union1d(kk, np.intersect1d(kk ^ 1, allk))       # whole primitives: a quad with one half inside keeps both (plan_edits drops whole prims)
        drop = np.setdiff1d(allk, kk)
        if len(drop):
            keys[str(k)] = [int(x) for x in drop]
    e_c = {"name": "prefab %s: collision outside the box" % s["name"], "level": lvl, "box": [-1e5, -1e5, -1e5, 1e5, 1e5, 1e5],
           "action": "remove", "tolerant": True, "render": False, "collision": {"keys": keys}}
    big = [-4000.0, -1000.0, -4000.0, 4000.0, 1000.0, 4000.0]
    e_v = {"name": "prefab %s: visibility opened" % s["name"], "level": lvl, "action": "vis_open", "tolerant": True,
           "box": big, "outside": big, "grid": 400.0, "render": False, "collision": False}
    if "cuts" in r:                                        # spec with "items": exact faces (extract cuts them), nothing is cut by boxes
        out = [e_r, e_v]
        if r["hide_entries"]:
            out.append({"name": "prefab %s: other copies of its objects" % s["name"], "level": lvl, "box": r["box"], "action": "remove",
                        "tolerant": True, "render": {"offsets": ["%#x" % o for o in r["hide_entries"]]}, "collision": False})
        return out, [e_c]
    # kept merged meshes: every triangle whose centre lies outside the box is cut (six slabs around it, world_cut "centroid")
    lo, hi, B = r["box"][:3], r["box"][3:], 1e4
    slabs = [[-B, -B, -B, lo[0], B, B], [hi[0], -B, -B, B, B, B], [-B, -B, -B, B, B, lo[2]], [-B, -B, hi[2], B, B, B],
             [-B, -B, -B, B, lo[1], B], [-B, hi[1], -B, B, B, B]]
    e_m = [{"name": "prefab %s: %s outside the box (%d)" % (s["name"], nm, k), "level": lvl, "box": b, "action": "remove", "tolerant": True,
            "render": {"world": True, "instances": False, "cut_name": nm, "mode": "centroid"}, "collision": False}
           for _o, nm in r.get("merged", []) for k, b in enumerate(slabs)]
    e_m += [{"name": "prefab %s: %s stray pieces #%d" % (s["name"], nm, i), "level": lvl, "box": [-B, -B, -B, B, B, B], "action": "remove",
             "tolerant": True, "collision": False,
             "render": {"world": True, "instances": False, "cut_name": nm, "cut_index": [i], "cut_tris": t, "mode": "centroid"}}
            for nm, i, t in r.get("stray", [])]
    return [e_r, e_v] + e_m, [e_c]


def featuredb_of(s, r, log=print, game=None):
    """the FEATURE_DB_2 climb / vault / ledge edges, cover posts and cover outlines of the object (world coordinates): every record with
    both ends inside the box (+ 0.3 m), from the render level's -ingame pak (else the phys level's).  Edge prev / next links that leave
    the selection become 65535.  The map build adds them to the map pak's FEATURE_DB (map_featuredb).  {} when no -ingame / no dumper."""
    try:
        import vehicle_prefabs as VP
        src = None
        for lv in (s["level"], r["phys_level"]):
            try:
                src, use = le.fetch(lv, os.path.join(le.CACHE, "src"), game, ("-ingame",))["-ingame"], lv
                break
            except SystemExit:
                continue
        if src is None:
            log("  climb / cover edges: no -ingame pak")
            return {}
        fdb = VP.dump_fdb(src, os.path.join(le.CACHE, use + "-fdb.json"))
    except BaseException as ex:                      # pwsh / the editor DLL missing: the prefab still works, without traversal data
        log("  climb / cover edges skipped: %r" % (ex,))
        return {}
    lo, hi = np.array(r["box"][:3]) - 0.3, np.array(r["box"][3:]) + 0.3
    inb = lambda q: bool((np.array(q) >= lo).all() and (np.array(q) <= hi).all())
    sel = {k: [i for i, e in enumerate(fdb.get(k, [])) if inb(e["p0"]) and inb(e["p1"])] for k in ("edges", "posts", "outlines")}
    emap = {i: n for n, i in enumerate(sel["edges"])}
    edges = []
    for i in sel["edges"]:
        e = dict(fdb["edges"][i])
        e["prev"] = emap.get(e["prev"], 65535)
        e["next"] = emap.get(e["next"], 65535)
        edges.append(e)
    out = {"edges": edges, "posts": [fdb["posts"][i] for i in sel["posts"]], "outlines": [fdb["outlines"][i] for i in sel["outlines"]], "from": use}
    log("  climb / cover: %d edges, %d posts, %d outlines (%s-ingame)" % (len(edges), len(out["posts"]), len(out["outlines"]), use))
    return out


def extract(name, out=None, game=None, log=print):
    s = load(name)
    lvl = level_name(s["name"])
    r = resolve(s, game, log)
    if "cuts" in r:
        r["collision"] = s.get("collision") or "shape"
    else:
        r["stray"] = stray_pieces(r, log)
    keepc = collision_keep(r, float(s.get("margin", 0.3)), log)
    out = out or os.path.join(OUT, s["name"])
    os.makedirs(out, exist_ok=True)
    rend_edits, col_edits = edits(s, r, keepc)
    out_r = os.path.join(out, lvl + ".pak")
    out_p = os.path.join(out, lvl + "-phys.pak")
    # render: the source level pak, other placements hidden + VIS opened (a vis failure keeps the stock sets: logged, not fatal)
    plans = le.plan_edits([rend_edits[0]], r["pak"], None)
    try:
        plans += le.plan_edits([rend_edits[1]], r["pak"], None)
    except SystemExit as ex:
        log("  visibility not opened: %s" % ex)
    if rend_edits[2:]:                                      # kept merged meshes cut to the box (one plan call: one world_cut per slab / stray submesh)
        pm = le.plan_edits(rend_edits[2:], r["pak"], None)
        log("  merged meshes cut to the object: %d triangles outside it" % sum(len(v) for pl in pm for v in pl["cut"].values()))
        plans += pm
    if r.get("cuts"):
        plans.append({"edit": {"name": "prefab faces", "action": "remove", "tolerant": True, "render": {}, "collision": False}, "render": [],
                      "collision": {}, "pivot": None, "cut": r["cuts"]})
    le.apply_plans(plans, open(r["render"], "rb").read(), None, out_r, None, log, r["pak"])
    # collision: the phys level's -phys pak, only the triangles inside the box
    le.SPECK_IN_PLACE = True        # emptied sections keep one triangle each: shrunk to a 2 cm speck where it is (no wall needed nearby)
    plans_c = le.plan_edits(col_edits, None, r["phys"])
    rep = le.apply_plans(plans_c, None, r["phys"], None, out_p, log)
    phys_ok = os.path.exists(out_p) and bool(rep.get("items"))
    if not phys_ok:
        log("  no collision change written: copying %s-phys as is" % r["phys_level"])
        import shutil
        shutil.copyfile(r["phys"], out_p)
        phys_ok = True
    blk = block_lines(s, lvl, phys_ok)
    meta = dict(s, level_name=lvl, phys_level=r["phys_level"], kept=["%#x" % o for o in r["keep"]], hidden=len(r["hide"]),
                box=r["box"], pivot=r["pivot"], hidden_entries=["%#x" % o for o in r.get("hide_entries") or []], collision_kept=int(sum(len(v[1]) for v in keepc.values())),
                pak68=blk, files=[os.path.basename(out_r), os.path.basename(out_p)], featuredb=featuredb_of(s, r, log))
    json.dump(meta, open(os.path.join(out, "prefab.json"), "w", encoding="utf-8"), indent=1)
    log("prefab %s -> %s (%s, %s)" % (s["name"], out, os.path.basename(out_r), os.path.basename(out_p)))
    return meta


# ============================================================================================== placing an instance
def _pose(meta, inst):
    """instance {"pos": [x, y, z] (where the prefab's pivot goes), "yaw": degrees about +Y} -> (pivot, angle, delta)"""
    piv = np.array(meta["pivot"], float)
    pos = np.array(inst.get("pos", meta["pivot"]), float)
    return piv, float(inst.get("yaw", 0.0)), pos - piv


def _xf(P, piv, ang, delta):
    """the level_edit "transform" of world points: yaw `ang` about `piv`, then + delta (row vectors, le._rot_y)"""
    R = le._rot_y(ang)
    return (np.asarray(P, float) - piv) @ R.T + piv + delta


def transform_mesh(m, fn):
    """Every vertex of collision mesh m through fn ((N,3) -> (N,3), rigid); the whole hknpCompressedMeshShape is re-encoded around the
    new pose: new mesh domain, shared vertices re-quantised over it (21/21/22 bits), packed vertices re-quantised in a new section codec
    (11/11/10 bits), section boxes, section primitive trees, the section tree and the simd tree refitted (ND's topology and every shape
    key / tag / bit kept).  -> new mesh"""
    hc = le.hc
    n = le.copy.deepcopy(m)
    prims = np.frombuffer(m.prims, np.uint8).reshape(-1, 4)
    sv = hc.shared_positions(m)
    P = fn(sv) if len(sv) else sv
    secV = []
    for s in m.sections:
        V = hc.section_vertices(m, s, sv)
        secV.append(fn(V[:s.npv]) if s.npv else np.zeros((0, 3)))
    allp = [P] + [v for v in secV if len(v)]
    allp = np.concatenate(allp) if allp else np.zeros((1, 3))
    lo = allp.min(0) - 0.01
    hi = allp.max(0) + 0.01
    dom = np.frombuffer(m.dom, np.float32).copy()
    dom[0:3], dom[4:7] = lo, hi
    n.dom = dom.astype(np.float32).tobytes()
    dmin, dmax = n.domain()
    ext = np.where(dmax > dmin, dmax - dmin, 1.0)
    maxq = np.array([0x1FFFFF, 0x1FFFFF, 0x3FFFFF], float)
    if len(P):
        q = np.clip(np.rint((P - dmin) / ext * maxq), 0, maxq).astype(np.uint64)
        n.shared = (q[:, 0] | q[:, 1] << np.uint64(21) | q[:, 2] << np.uint64(42)).astype(np.uint64)
    n.packed = m.packed.copy()
    lim = np.array([0x7FF, 0x7FF, 0x3FF], float)
    for si, s in enumerate(n.sections):
        if s.npv:
            Vp = secV[si]
            off = Vp.min(0).astype(np.float32)
            sc = np.maximum((Vp.max(0) - off) / lim, 1e-6).astype(np.float32)
            cp = np.frombuffer(s.codec, np.float32).copy()
            cp[0:3], cp[3:6] = off, sc
            s.codec = cp.astype(np.float32).tobytes()
            qq = np.clip(np.rint((Vp - off.astype(np.float64)) / sc.astype(np.float64)), 0, lim).astype(np.int64)
            n.packed[s.fp:s.fp + s.npv] = (qq[:, 0] | qq[:, 1] << 11 | qq[:, 2] << 22).astype(np.uint32)
    sv2 = hc.shared_positions(n)
    pbox = {}
    for si, s in enumerate(n.sections):
        V = hc.section_vertices(n, s, sv2)
        old = np.frombuffer(s.dom, np.float32).reshape(2, 4).copy()
        if len(V):
            blo = np.maximum(np.nextafter((V.min(0) - 1e-4).astype(np.float32), np.float32(-np.inf)), dmin.astype(np.float32))
            bhi = np.minimum(np.nextafter((V.max(0) + 1e-4).astype(np.float32), np.float32(np.inf)), dmax.astype(np.float32))
        else:
            blo, bhi = dmin.astype(np.float32), dmin.astype(np.float32)
        d2 = old.copy()
        d2[0, :3], d2[1, :3] = blo, bhi
        s.dom = d2.astype(np.float32).tobytes()
        nb = d2[:, :3].astype(np.float64)
        nv = s.npv + s.nsh
        pr = prims[s.po:s.po + s.npr].astype(np.int64)
        pb = np.zeros((s.npr, 2, 3))
        for p_ in range(s.npr):
            if (pr[p_] < nv).all():
                pb[p_, 0], pb[p_, 1] = V[pr[p_]].min(0), V[pr[p_]].max(0)
                pbox[si << 8 | p_ << 1] = (pb[p_, 0], pb[p_, 1])
            else:
                pb[p_] = nb                                  # ND filler primitive (never hit): the section box
        s.nodes = le._refit_codec_tree(s.nodes, 4, nb[0], nb[1], lambda d, pb=pb: (pb[d, 0], pb[d, 1], True))

    def sec_leaf(d):
        b = np.frombuffer(n.sections[d].dom, np.float32).reshape(2, 4)[:, :3].astype(np.float64)
        return b[0], b[1], True
    n.tree5 = le._refit_codec_tree(n.tree5, 5, dmin, dmax, sec_leaf)
    simd = bytearray(n.simd)

    def refit(i):
        f = np.frombuffer(bytes(simd[112 * i:112 * i + 96]), np.float32).reshape(6, 4).copy()
        data = le.struct.unpack_from("<4I", simd, 112 * i + 96)
        lo_all, hi_all = np.full(3, np.inf), np.full(3, -np.inf)
        for j in range(4):
            if f[0, j] > f[1, j]:
                continue
            if data[j] & 1:
                k = data[j] >> 1
                if k not in pbox:
                    continue                                 # a lane of a filler primitive: left as is
                blo, bhi = pbox[k]
            else:
                blo, bhi = refit(data[j] >> 1)
                if not np.isfinite(blo).all():
                    continue                                 # a subtree of filler primitives only: its lane stays as it was
            f[0::2, j] = np.nextafter((np.asarray(blo) - 1e-4).astype(np.float32), np.float32(-np.inf))
            f[1::2, j] = np.nextafter((np.asarray(bhi) + 1e-4).astype(np.float32), np.float32(np.inf))
            lo_all = np.minimum(lo_all, f[0::2, j].astype(np.float64))
            hi_all = np.maximum(hi_all, f[1::2, j].astype(np.float64))
        simd[112 * i:112 * i + 96] = f.astype(np.float32).tobytes()
        return lo_all, hi_all
    if len(simd) // 112 > 1:
        refit(1)
    n.simd = bytes(simd)
    return n


def block_for(meta, lvl):
    """the pak68.txt block of a placed copy named lvl"""
    base = meta["level_name"]
    own = {"level-name " + base, "level-id " + base, "package " + base, "package " + base + "-phys"}
    return [ln.replace(base, lvl) if ln in own else ln for ln in meta["pak68"]]


def place(name, inst, out_dir, n=1, log=print, src_dir=None, lvl=None):
    """one placed copy of an extracted prefab: <lvl>.pak + <lvl>-phys.pak in out_dir (default lvl t2r-pf-<name>-<n>), moved to the
    instance pose.  inst = {"pos": [x, y, z], "yaw": deg}.  -> (level name, pak68 block lines)"""
    src_dir = src_dir or os.path.join(OUT, name)
    meta = json.load(open(os.path.join(src_dir, "prefab.json"), encoding="utf-8"))
    base = meta["level_name"]
    lvl = lvl or "%s-%d" % (base, n)
    piv, ang, delta = _pose(meta, inst)
    os.makedirs(out_dir, exist_ok=True)
    src_r = os.path.join(src_dir, base + ".pak")
    p = ndpak.Pak(src_r)
    e = {"name": "prefab %s #%d" % (name, n), "level": meta["level"], "box": meta["box"], "action": "transform",
         "render": {"offsets": meta["kept"]}, "collision": False, "pivot": [float(x) for x in piv], "angle": ang,
         "delta": [float(x) for x in delta]}
    plans = le.plan_edits([e], p, None)
    out_r = os.path.join(out_dir, lvl + ".pak")
    le.apply_plans(plans, open(src_r, "rb").read(), None, out_r, None, lambda *a: None, p)
    pp, items = le.phys_items(os.path.join(src_dir, base + "-phys.pak"))
    pbuf = le.PakBuf(pp.d)
    fn = lambda P: _xf(P, piv, ang, delta)
    worst = 0.0
    for it in sorted(items, key=lambda x: -x.tag_off):     # write_item: highest file offset first
        keys, T, _tg = le.hc.triangles(it.mesh)
        n2 = transform_mesh(it.mesh, fn)
        k2, T2, _ = le.hc.triangles(n2)
        if len(T):
            assert (np.asarray(keys) == np.asarray(k2)).all(), "shape keys changed"
            worst = max(worst, float(np.abs(T2 - fn(T.reshape(-1, 3)).reshape(T.shape)).max()))
        pbuf, _sz = le.write_item(pbuf, it, n2, it.blob)
    open(os.path.join(out_dir, lvl + "-phys.pak"), "wb").write(bytes(pbuf))
    blk = block_for(meta, lvl)
    log("prefab %s #%d: %s at %s yaw %g (%d placements, collision max error %.4f m)" % (
        name, n, lvl, np.round(piv + delta, 2).tolist(), ang, len(meta["kept"]), worst))
    return lvl, blk


# ============================================================================================== map build (tools/features/sp_maps_build.py)
def map_instances(m):
    """[(level name, prefab name, instance)] of a map's sp_maps.json "level_prefabs": [{"name": "<prefab>", "pos": [x, y, z], "yaw": deg}]
    (level names t2r-pf-<prefab>-<map key>-<n>: unique per map, so two maps never ship different bytes under one level name)"""
    return [("%s%s-%s-%d" % (PREFIX, i["name"], m["key"], k + 1), i["name"], i) for k, i in enumerate(m.get("level_prefabs") or [])]


def ensure(name, log=print):
    """prefab.json of the extracted prefab; extracted first when it is missing or older than its spec / this code"""
    f = os.path.join(OUT, name, "prefab.json")
    deps = [os.path.join(DATA, name + ".json"), os.path.abspath(__file__), os.path.join(HERE, "level_edit.py")]
    if not os.path.exists(f) or os.path.getmtime(f) < max(os.path.getmtime(x) for x in deps if os.path.exists(x)):
        extract(name, log=log)
    return json.load(open(f, encoding="utf-8"))


def map_featuredb(m, log=print):
    """{"edges", "posts", "outlines"} of every placed prefab of map m, moved to the instance poses (world coordinates), edge prev / next
    indices local to this list (sp_maps.py appends it to the map pak's FEATURE_DB and offsets them)"""
    out = {"edges": [], "posts": [], "outlines": []}
    for lvl, name, inst in map_instances(m):
        meta = ensure(name, log)
        fd = meta.get("featuredb") or {}
        piv, ang, delta = _pose(meta, inst)
        R = le._rot_y(ang)
        P = lambda q: [round(float(x), 4) for x in _xf(np.array(q, float)[None], piv, ang, delta)[0]]
        V = lambda q: [round(float(x), 4) for x in np.array(q, float) @ R.T]
        n0 = len(out["edges"])
        for e in fd.get("edges", []):
            out["edges"].append(dict(p0=P(e["p0"]), p1=P(e["p1"]), nup=V(e["nup"]), nf=V(e["nf"]), f=e["f"],
                                     prev=e["prev"] if e["prev"] == 65535 else e["prev"] + n0, next=e["next"] if e["next"] == 65535 else e["next"] + n0))
        out["posts"] += [dict(p0=P(q["p0"]), p1=P(q["p1"]), n0=V(q["n0"]), n1=V(q["n1"]), f=q["f"]) for q in fd.get("posts", [])]
        out["outlines"] += [dict(p0=P(q["p0"]), p1=P(q["p1"]), n=V(q["n"]), t=q["t"]) for q in fd.get("outlines", [])]
    return out


def map_blocks(m, log=print):
    """pak68.txt lines of every placed prefab of map m"""
    out = []
    for lvl, name, _i in map_instances(m):
        out += block_for(ensure(name, log), lvl)
    return out


def stage_map(m, pak_dir, log=print):
    """write every placed prefab of map m into pak_dir -> [file names]"""
    files = []
    for k, (lvl, name, inst) in enumerate(map_instances(m)):
        ensure(name, log)
        place(name, inst, pak_dir, k + 1, log, lvl=lvl)
        files += [lvl + ".pak", lvl + "-phys.pak"]
    return files


def show(name, game=None):
    s = load(name)
    r = resolve(s, game)
    keepc = collision_keep(r, float(s.get("margin", 0.3)))
    for o in r["keep"]:
        it = next(i for i in r["insts"] if i.pak_off == o)
        print("  keep %#x %s" % (o, " ".join(n for n, _ in it.names)[:100]))
    print("  box %s  pivot %s" % (np.round(r["box"], 2).tolist(), np.round(r["pivot"], 2).tolist()))
    print("  pak68 block:\n    " + "\n    ".join(block_lines(s, level_name(s["name"]))[:12]) + "\n    ...")


if __name__ == "__main__":
    a = sys.argv[1:]
    o = None
    if "--out" in a:
        i = a.index("--out")
        o = a[i + 1]
        del a[i:i + 2]
    if len(a) == 2 and a[0] == "show":
        show(a[1])
    elif len(a) == 2 and a[0] == "extract":
        extract(a[1], o)
    elif len(a) in (5, 6) and a[0] == "place":          # one moved copy (test); the map build calls place()
        place(a[1], {"pos": [float(v) for v in a[2:5]], "yaw": float(a[5]) if len(a) == 6 else 0.0}, o or os.path.join(OUT, a[1], "placed"))
    else:
        print(__doc__)
