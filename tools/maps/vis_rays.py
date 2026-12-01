"""vis_rays.py - exact PVS (VIS_INFO_1) opening for removed geometry, by ray casting.  Replaces the auto vis (level_edit.auto_vis_edits) on maps whose
sp_maps.json entry has "ray_vis": {...}.

Why: every level pak carries a baked visibility set (re/maps/level-edit.md section 10).  The auto vis opened it by unions: every kd cell within
45 m of a removal got its own bitset | everything the cells within 30 m see, plus a 24 m record grow.  On the Supermarket that left every spot
seeing ~100 % of every level (x3.8 visible object groups over the map; x7 in the alley): the CPU draw list exploded and the GPU waited (players
with fast GPUs at 70-80 % GPU use).

How:
  1. Geometry: every drawn triangle of every map level, tagged with the GEOMETRY_1 placement that draws it (placement +0x98 draw records,
     0x70 each, +0x48 submesh index).  A placement owns the PVS bits [+0xd0, +0xd0 + +0xd4] (one per draw + one extra), every bit of a level
     belongs to exactly one placement.
  2. Eyes: navmesh spots (re/maps/seeds/<key>-nav.json, every 2 m, at +0.9 / 1.6 / 2.3 m) and third-person camera spots 2.4 m around the head,
     within reach (45 m) of a removal box.
  3. Rays (embree, 6000 directions per eye, a fixed rotation per eye) through the EDITED world (the shipped paks) and through the ORIGINAL
     world (the stock paks), the same rays both times.  Foliage does not block.  A kd leaf of a level gets the bits of that level's placements
     hit from an eye inside it.  add = edited hits - original hits: whatever the ray model and the baked PVS disagree on cancels; only what the
     removals uncover is added (to its own bitset: nothing visible before is ever lost).
  4. Leaves no eye reaches inherit the adds of eyed leaves within 2 m.
  5. Viewers outside every record of a level draw none of it (the interior vanished outside the door): in "grow_levels", for every such viewer
     that sees new objects of the level, the nearest record becomes the box around its hull and that viewer (+- 0.75 m), as long as the new
     box takes no space of a record of another priority ("same_prio_levels": records of the same priority may overlap, the engine ORs them:
     those viewers only gain bits).  The viewer's new objects go into the leaf it now lands in.  Every viewer that had a record keeps its leaves.
  6. Write: each changed leaf gets its own Huffman stream, in its old slot when it fits; else widened to a superset that fits (at most 16 extra
     bits); else appended to the end of the stream page with the most room (that page grows; the pages after it and the VRAM trailer move down,
     page-relative pointers do not change).  No new pages, no shared all-visible streams.
  7. Verify: re-read, every leaf decodes to exactly what was planned, the item / submesh tables are unchanged.

Spec: "ray_vis": {"levels": [...vis levels to open], "grow_levels": [...], "same_prio_levels": [...], "reach": 45, "dirs": 6000, "grid": 2}
CLI:  python vis_rays.py measure <map key> [--write DIR]   (offline numbers on the cached paks; --write: the patched paks too)"""
import hashlib
import itertools
import json
import os
import pickle
import re
import struct
import sys
import time

import numpy as np

HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, HERE)
sys.path.insert(0, os.path.join(os.path.dirname(HERE), "models"))
import level_edit as le  # noqa: E402
import ndpak  # noqa: E402

VERSION = 1
SHADOW = re.compile(r"shadow", re.I)
VEG = re.compile(r"veg|(?<!s)tree|leaf|leaves|branch|bush|plant|grass|ivy|foliage", re.I)
SKIP = re.compile(r"^(to1-|sky-|part-|audio-)|-audio$|-const(-|$)")
PAGE_MAX = 0xFFFE0
DEFAULTS = {"reach": 45.0, "dirs": 6000, "grid": 2.0, "inherit": 2.0, "widen_max": 16, "cam_r": 2.4, "cam_up": 0.6}


# ============================================================================================== geometry
def placements(p):
    it = [x for x in p.items if x[1] == "GEOMETRY_1"]
    if not it:
        return []
    b = it[0][3] + 0x30
    n = struct.unpack_from("<I", p.d, b + 0x10)[0]
    arr = p.ptr(b + 0x38)
    return [x for x in (p.ptr(arr + 8 * i) for i in range(n)) if x]


def level_geom(path):
    """-> (T (n,3,3) float32 world triangles, owner placement index (n), foliage flag (n), bits (placements, 2) = (first bit, draw count))"""
    p = ndpak.Pak(path)
    d = p.d
    pls = placements(p)
    bits = np.array([struct.unpack_from("<II", d, o + 0xd0) for o in pls], np.int64).reshape(-1, 2)
    T, OW, FO = [], [], []
    cache = {}
    for j, o in enumerate(pls):
        M = np.frombuffer(d, "<f4", 16, o).reshape(4, 4).astype(np.float64)
        cnt = struct.unpack_from("<I", d, o + 0xd4)[0]
        dr = p.ptr(o + 0x98)
        if not dr:
            continue
        for k in range(cnt):
            i = struct.unpack_from("<I", d, dr + 0x70 * k + 0x48)[0]
            if i >= len(p.submeshes):
                continue
            sm = p.submeshes[i]
            if SHADOW.search(sm["name"]) or p.pos_stream(sm) is None or not sm["icount"]:
                continue
            if i not in cache:
                L = le.submesh_tris(p, i)
                I = np.array(p.indices(sm), np.int64).reshape(-1, 3)
                cache[i] = L[I[:, 0] != I[:, 1]]
            L = cache[i]
            if not len(L):
                continue
            W = (np.concatenate([L, np.ones(L.shape[:2] + (1,))], 2) @ M)[:, :, :3]
            ext = W.reshape(-1, 3)
            if (ext.max(0) - ext.min(0)).max() > 400 or ext[:, 1].max() < -500:     # sky domes / placements parked far below by a removal
                continue
            T.append(W.astype(np.float32))
            OW.append(np.full(len(W), j, np.int32))
            FO.append(np.full(len(W), bool(VEG.search(sm["name"]))))
    if not T:
        return np.zeros((0, 3, 3), np.float32), np.zeros(0, np.int32), np.zeros(0, bool), bits
    return np.concatenate(T), np.concatenate(OW), np.concatenate(FO), bits


def file_digest(path):
    h = hashlib.sha1()
    with open(path, "rb") as f:
        for b in iter(lambda: f.read(1 << 22), b""):
            h.update(b)
    return h.hexdigest()[:16]


def geom_cached(path, cache_dir):
    os.makedirs(cache_dir, exist_ok=True)
    c = os.path.join(cache_dir, "geo-%s-v%d.npz" % (file_digest(path), VERSION))
    if os.path.exists(c):
        z = np.load(c)
        return z["T"], z["own"], z["fol"], z["bits"]
    T, own, fol, bits = level_geom(path)
    tmp = c + ".%d.tmp.npz" % os.getpid()
    np.savez(tmp, T=T, own=own, fol=fol, bits=bits)
    os.replace(tmp, c)
    return T, own, fol, bits


# ============================================================================================== PVS records
def hull_box(v, k):
    """tight AABB of record k's plane hull (inside = n . p + d <= 0 for every plane)"""
    pl = np.array(v.planes(k), float)
    P = []
    for i, j, l in itertools.combinations(range(len(pl)), 3):
        A = pl[[i, j, l], :3]
        if abs(np.linalg.det(A)) < 1e-9:
            continue
        x = np.linalg.solve(A, -pl[[i, j, l], 3])
        if (pl[:, :3] @ x + pl[:, 3] <= 1e-3).all():
            P.append(x)
    if not P:
        return None
    P = np.array(P)
    return tuple(P.min(0)) + tuple(P.max(0))


def cover_records(v, P, same_prio, pad=0.75, step=0.5):
    """{record: new axis-box hull} covering the points P (viewers outside every record that see new objects of this level through an opening)
    with as little growth as possible: point by point, the nearest record with a kd tree and a 6-plane hull becomes the box around its hull
    (or its grown box) and the point +- pad, when every sample of the new box outside the old hull lies in no record of another priority
    (same_prio False: in no other record at all; a lower-priority record without a kd tree holds no bits and is ignored).  Viewers that had a
    record keep it (a same-priority overlap ORs both: bits only added)."""
    n = v.cnt
    PL = [np.array(v.planes(k), float) for k in range(n)]
    hb = [hull_box(v, k) for k in range(n)]
    prios = [v.rec(j)[1] for j in range(n)]
    haskd = [(v.rec(j)[0] + 0x10) in v.vfix for j in range(n)]
    cur = {}

    def inside_k(k, Q):
        if k in cur:
            b = cur[k]
            return np.all((Q >= np.array(b[:3]) - 1e-4) & (Q <= np.array(b[3:]) + 1e-4), 1)
        return np.all(Q @ PL[k][:, :3].T + PL[k][:, 3] <= 1e-4, 1)

    def free(Q, k):
        for j in range(n):
            if j == k or hb[j] is None:
                continue
            if same_prio and (prios[j] == prios[k] or (prios[j] < prios[k] and not haskd[j])):
                continue
            b = cur.get(j, hb[j])
            mk = np.all((Q >= np.array(b[:3]) - 0.01) & (Q <= np.array(b[3:]) + 0.01), 1)
            if mk.any() and inside_k(j, Q[mk]).any():
                return False
        return True
    cand = [k for k in range(n) if hb[k] is not None and haskd[k] and len(PL[k]) == 6]
    left = 0
    for p in P:
        if any(inside_k(k, p[None])[0] for k in cand):
            continue
        order = sorted(cand, key=lambda k: np.linalg.norm(np.maximum(0, np.maximum(np.array(cur.get(k, hb[k])[:3]) - p, p - np.array(cur.get(k, hb[k])[3:])))))
        done = False
        for k in order[:8]:
            b = cur.get(k, hb[k])
            nb = tuple(min(b[i], p[i] - pad) for i in range(3)) + tuple(max(b[i + 3], p[i] + pad) for i in range(3))
            xs = np.arange(nb[0], nb[3] + 1e-6, step)
            ys = np.arange(nb[1], nb[4] + 1e-6, 1.0)
            zs = np.arange(nb[2], nb[5] + 1e-6, step)
            Q = np.stack(np.meshgrid(xs, ys, zs, indexing="ij"), -1).reshape(-1, 3)
            Q = Q[~inside_k(k, Q)]
            if free(Q, k):
                cur[k] = nb
                done = True
                break
        left += not done
    return cur, left


def leaves_at(v, pt, recs, grown=None):
    """kd leaf nodes the engine ORs at pt: every record of the highest priority holding pt (grown: {record: box} replaces those hulls)"""
    best, hit = None, []
    for k, pr in recs:
        if grown and k in grown:
            b = grown[k]
            ins = all(b[i] <= pt[i] <= b[i + 3] for i in range(3))
        else:
            ins = v.inside(k, pt)
        if ins:
            if best is None or pr > best:
                best, hit = pr, [k]
            elif pr == best:
                hit.append(k)
    out = []
    for k in hit:
        e, pr, bx = v.rec(k)
        t = v.ptr(e + 0x10)
        if not t:
            continue
        i = 0
        for _ in range(10000):
            nd = t + 24 * i
            if v.p.q(nd + 0x10):
                out.append(nd)
                break
            a, b2 = struct.unpack_from("<ii", v.d, nd)
            ax, sp = a & 3, struct.unpack_from("<f", v.d, nd + 8)[0]
            if ax > 2:
                break
            i = (a >> 2) if pt[ax] > sp else b2
    return out


# ============================================================================================== eyes + rays
def nav_eyes(path, bounds, step):
    x0, x1, z0, z1 = bounds
    pts = []
    for polys in json.load(open(path)).values():
        for poly in polys:
            P = np.array(poly, float)
            lo, hi = P.min(0), P.max(0)
            xs = np.arange(np.floor(lo[0] / step) * step, hi[0] + 1e-6, step)
            zs = np.arange(np.floor(lo[2] / step) * step, hi[2] + 1e-6, step)
            cand = [(x, z) for x in xs for z in zs if x0 <= x <= x1 and z0 <= z <= z1]
            if not cand and x0 <= P[:, 0].mean() <= x1 and z0 <= P[:, 2].mean() <= z1:
                cand = [(P[:, 0].mean(), P[:, 2].mean())]
            for x, z in cand:
                inside = False
                n = len(P)
                for i in range(n):
                    a, b = P[i], P[(i + 1) % n]
                    if (a[2] > z) != (b[2] > z) and x < a[0] + (z - a[2]) * (b[0] - a[0]) / (b[2] - a[2]):
                        inside = not inside
                if inside or len(cand) == 1:
                    w = 1.0 / np.maximum(np.hypot(P[:, 0] - x, P[:, 2] - z), 1e-3)
                    pts.append((x, float((P[:, 1] * w).sum() / w.sum()), z))
    F = np.unique(np.round(np.array(pts, np.float32), 2), axis=0)
    return np.concatenate([F + np.array([0, h, 0], np.float32) for h in (0.9, 1.6, 2.3)]).astype(np.float64)


def eyes(seed, bounds, rem, cfg):
    E = nav_eyes(seed, bounds, cfg["grid"])
    H = E[len(E) // 3:2 * len(E) // 3]                        # the +1.6 copies
    cams = [H + np.array([np.cos(a) * cfg["cam_r"], cfg["cam_up"], np.sin(a) * cfg["cam_r"]]) for a in np.linspace(0, 2 * np.pi, 8, endpoint=False)]
    E = np.concatenate([E] + cams)
    dd = np.full(len(E), np.inf)
    for bx in rem:
        dd = np.minimum(dd, np.linalg.norm(np.maximum(0, np.maximum(bx[:3] - E, E - bx[3:])), axis=1))
    return E[dd <= cfg["reach"] + 10]


def fib_sphere(n):
    i = np.arange(n) + 0.5
    phi = np.arccos(1 - 2 * i / n)
    th = np.pi * (1 + 5 ** 0.5) * i
    return np.stack([np.cos(th) * np.sin(phi), np.cos(phi), np.sin(th) * np.sin(phi)], 1)


def eye_rot(pt):
    """a fixed random rotation per eye position: the edited and the original pass cast exactly the same rays"""
    seed = int(hashlib.sha1(np.round(np.asarray(pt, float), 2).tobytes()).hexdigest()[:12], 16)
    q = np.random.default_rng(seed).normal(size=4)
    a, b, c, d = q / np.linalg.norm(q)
    return np.array([[a*a+b*b-c*c-d*d, 2*(b*c-a*d), 2*(b*d+a*c)], [2*(b*c+a*d), a*a-b*b+c*c-d*d, 2*(c*d-a*b)], [2*(b*d-a*c), 2*(c*d+a*b), a*a-b*b-c*c+d*d]])


def cast(world, E, e2l, voids, dirs, log):
    """world [(level, T, own, fol)]; e2l {level: [leaves per eye]}; voids {level: set of eye ids outside every record}
    -> ({level: {leaf: set(placements)}}, {level: {eye: set(placements)}})"""
    from embreex import rtcore_scene as rtcs
    from embreex.mesh_construction import TriangleMesh
    scene = rtcs.EmbreeScene()
    gmeta = []
    for lv, T, own, fol in world:
        for f in (False, True):
            k = fol == f
            if k.any():
                TriangleMesh(scene, np.ascontiguousarray(T[k], np.float32))
                gmeta.append((lv, own[k], f))
    hits = {lv: {} for lv in e2l}
    vh = {lv: {} for lv in e2l}
    D0 = fib_sphere(dirs)
    CH = max(1, 4000000 // dirs)
    want = [i for i in range(len(E)) if any(e2l[lv][i] or i in voids[lv] for lv in e2l)]
    t0 = time.time()
    for c0 in range(0, len(want), CH):
        ids = np.array(want[c0:c0 + CH], int)
        O = np.repeat(E[ids], dirs, 0)
        Dd = np.concatenate([D0 @ eye_rot(E[i]).T for i in ids])
        eye = np.repeat(ids, dirs)
        alive = np.ones(len(O), bool)
        for hop in range(4):
            r = scene.run(np.ascontiguousarray(O[alive], np.float32), np.ascontiguousarray(Dd[alive], np.float32), output=1)
            g, pid, tf = r["geomID"], r["primID"], r["tfar"]
            idx = np.nonzero(alive)[0]
            hit = g >= 0
            folhit = np.zeros(len(idx), bool)
            for gi in np.unique(g[hit]):
                lv, own, fol = gmeta[gi]
                kk = hit & (g == gi)
                if fol:
                    folhit |= kk
                if lv not in e2l:
                    continue
                for e_, j in np.unique(np.stack([eye[idx[kk]], own[pid[kk]]], 1), axis=0):
                    for nd in e2l[lv][e_]:
                        hits[lv].setdefault(nd, set()).add(int(j))
                    if e_ in voids[lv]:
                        vh[lv].setdefault(int(e_), set()).add(int(j))
            O[idx[folhit]] = O[idx[folhit]] + Dd[idx[folhit]] * (tf[folhit, None] + 0.02)
            alive[:] = False
            alive[idx[folhit]] = True
            if not alive.any():
                break
    log("    vis rays: %d eyes x %d rays, %.0f s" % (len(want), dirs, time.time() - t0))
    return hits, vh


def mask_of(bits, js):
    m = 0
    for j in js:
        f, c = bits[j]
        m |= ((1 << (int(c) + 1)) - 1) << int(f)
    return m


# ============================================================================================== plan
def plan(key, cfg, finals, srcs, cache_dir, log=print):
    """finals / srcs: {level: pak path} for every geometry level (edited world / original world).
    -> {level: {"res": {leaf: (own, add)}, "grown": {record: box}}} for the vis levels, and a report"""
    m = next(x for x in json.load(open(le.SPEC, encoding="utf-8"))["maps"] if x["key"] == key)
    rem = np.array([e["box"] for e in m["edits"] if e.get("action") == "remove" and e.get("box")], float)
    seed = os.path.join(le.MAIN, "re", "maps", "seeds", key + "-nav.json")
    if not os.path.exists(seed):
        raise SystemExit("vis_rays %s: no navmesh seed %s (eyes)" % (key, seed))
    E = eyes(seed, m["bounds"], rem, cfg)
    log("  vis rays %s: %d eyes within %.0f m of %d removals" % (key, len(E), cfg["reach"], len(rem)))
    vis, e2l, voids = {}, {}, {}
    for lv in cfg["levels"]:
        v = le.VisInfo(ndpak.Pak(srcs[lv]))
        recs = [(k, v.rec(k)[1]) for k in range(v.cnt)]
        grown = {}
        L = v.leaves()
        opened = set()
        for k, nd, off, clo, chi, base in L:
            clo, chi = np.array(clo), np.array(chi)
            if any(np.linalg.norm(np.maximum(0, np.maximum(bx[:3] - chi, clo - bx[3:]))) <= cfg["reach"] for bx in rem):
                opened.add(nd)
        el, vo = [], set()
        for i, pt in enumerate(E):
            nds = leaves_at(v, pt, recs, grown)
            if not nds:
                vo.add(i)
            for nd in nds:
                opened.add(nd)                          # an eye in a grown record's edge leaf opens that leaf too
            el.append(nds)
        vis[lv] = dict(v=v, L=L, opened=opened, grown=grown)
        e2l[lv], voids[lv] = el, vo
        vis[lv]["recs"] = recs
        log("    %-34s %d leaves, %d opened, %d eyes outside every record" % (lv, len(L), len(opened), len(vo)))
    passes = {}
    for tag, paths in (("edited", finals), ("original", srcs)):
        world = []
        for lv, pth in paths.items():
            T, own, fol, bits = geom_cached(pth, cache_dir)
            world.append((lv, T, own, fol))
        passes[tag] = cast(world, E, e2l, voids, cfg["dirs"], log)
        del world
    vadd = {lv: {} for lv in vis}                           # leaf -> placements newly seen by void viewers that a grown record now holds
    for lv, V in vis.items():
        if lv not in cfg.get("grow_levels", []):
            continue
        vE, vO = passes["edited"][1][lv], passes["original"][1][lv]
        need = sorted(i for i in vE if vE[i] - vO.get(i, set()))
        if not need:
            continue
        gr, left = cover_records(V["v"], E[need], lv in cfg.get("same_prio_levels", []))
        V["grown"] = gr
        moved = 0
        for i in range(len(E)):
            if not any(all(b[a] - 1 <= E[i][a] <= b[a + 3] + 1 for a in range(3)) for b in gr.values()):
                continue
            nds = leaves_at(V["v"], E[i], V["recs"], gr)
            if i in vE and nds:
                for nd in nds:
                    V["opened"].add(nd)
                    vadd[lv].setdefault(nd, set()).update(vE[i] - vO.get(i, set()))
                    moved += 1
        log("    %-34s %d records grown to cover %d outside viewers that see new objects (%d left uncovered)" % (lv, len(gr), len(need), left))
    out, rep = {}, {}
    for lv, V in vis.items():
        v = V["v"]
        _, _, _, bits = geom_cached(finals[lv], cache_dir)
        _, _, _, bits0 = geom_cached(srcs[lv], cache_dir)
        if not np.array_equal(bits, bits0):
            raise SystemExit("vis_rays %s: the edited pak's placement bit ranges differ from the source (placements added / removed?)" % lv)
        hE, hO = passes["edited"][0][lv], passes["original"][0][lv]
        res = {}
        eyed = set(nd for x in e2l[lv] for nd in x) | set(vadd[lv])
        box = {}
        for k, nd, off, clo, chi, base in V["L"]:
            box[nd] = (np.array(clo), np.array(chi))
            if nd not in V["opened"]:
                continue
            r = v.decode(off, base)
            own = int.from_bytes(r[0], "little") if r else 0
            add = mask_of(bits, (hE.get(nd, set()) - hO.get(nd, set())) | vadd[lv].get(nd, set())) & ~own
            res[nd] = (own, add)
        src_eyed = [nd for nd in res if nd in eyed and res[nd][1]]
        ni = 0
        if src_eyed:
            LO = np.array([box[nd][0] for nd in src_eyed])
            HI = np.array([box[nd][1] for nd in src_eyed])
            for nd in list(res):
                if nd in eyed:
                    continue
                lo, hi = box[nd]
                gap = np.linalg.norm(np.maximum(0, np.maximum(LO - hi, lo - HI)), axis=1)
                inh = 0
                for j in np.nonzero(gap <= cfg["inherit"])[0]:
                    inh |= res[src_eyed[j]][1]
                own, add = res[nd]
                inh &= ~own & ~add
                if inh:
                    res[nd] = (own, add | inh)
                    ni += 1
        vE, vO = passes["edited"][1][lv], passes["original"][1][lv]
        miss = [len(vE[i] - vO.get(i, set())) for i in vE if not leaves_at(v, E[i], V["recs"], V["grown"])]
        rep[lv] = {"opened": len(res), "gaining": sum(1 for o, a in res.values() if a), "bits_added": sum(bin(a).count("1") for o, a in res.values()),
                   "inherited": ni, "grown_records": len(V["grown"]), "outside_eyes": len(voids[lv]), "outside_eyes_missing": sum(1 for x in miss if x)}
        log("    %-34s %d leaves gain bits (+%d bits, %d inherited), outside viewers still missing new objects: %d" % (
            lv, rep[lv]["gaining"], rep[lv]["bits_added"], ni, rep[lv]["outside_eyes_missing"]))
        out[lv] = {"res": res, "grown": V["grown"]}
    return out, rep


# ============================================================================================== write
def page_table(d):
    n, pt = struct.unpack_from("<II", d, 16)
    return pt, [list(struct.unpack_from("<III", d, pt + 12 * i)) for i in range(n)]


def fit_encode(v, mask, slot):
    """a Huffman stream of a SUPERSET of mask that fits `slot` bytes (bytes upgraded to coded supersets, best code bits saved per added bit
    first): -> (stream, final mask) or None"""
    c = v.codetable()
    data = bytearray(mask.to_bytes(max((mask.bit_length() + 7) // 8, 1), "little"))
    while len(data) < v.nbytes:
        data.append(0)
    coded = [y for y in c if isinstance(y, int)]

    def L(x):
        return len(c[x]) if x in c else min(len(c[y]) for y in coded if y & x == x)
    ln = [L(x) for x in data]
    for _ in range(4 * len(data)):
        enc = v.encode(bytes(data))
        if len(enc) <= slot:
            return enc, int.from_bytes(bytes(data), "little")
        best = None
        for i, x in enumerate(data):
            for y in coded:
                if y & x == x and y != x and len(c[y]) < ln[i]:
                    sc = (ln[i] - len(c[y])) / bin(y & ~x).count("1")
                    if best is None or sc > best[0]:
                        best = (sc, i, y)
        if best is None:
            return None
        _, i, y = best
        data[i] = y
        ln[i] = len(c[y])
    return None


def write_level(src_path, shipped_path, out_path, res, grown, widen_max=16, log=print):
    """the plan of one level into a copy of its shipped pak -> stats dict (raises on any verify failure)"""
    src = open(src_path, "rb").read()
    d = bytearray(open(shipped_path, "rb").read())
    pts, pa = page_table(src)
    ptd, pb = page_table(d)
    if pa != pb or pts != ptd:
        raise SystemExit("vis_rays: %s: page table differs from the source pak" % os.path.basename(shipped_path))
    vs = le.VisInfo(ndpak.Pak(src_path))
    L = vs.leaves()
    # the shipped VIS state must be the source's (no other vis writer ran): check, restore stray differences
    rng = []
    for k, nd, off, clo, chi, base in L:
        rng += [(nd + 0x10, 8), (vs.vfix[nd + 0x10][1], 8)]
        r = vs.decode(off, base)
        if r:
            rng.append((base + off, (r[1] + 7) // 8))
    for kk in range(vs.cnt):
        e, prio, bx = vs.rec(kk)
        rng.append((e + 0x18, 24))
        pp, npl = vs.ptr(e + 8), vs.p.u32(e)
        if pp:
            rng.append((pp, 16 * npl))
    restored = 0
    for o, n in rng:
        if d[o:o + n] != src[o:o + n]:
            d[o:o + n] = src[o:o + n]
            restored += 1
    if restored:
        log("    vis rays: %s: %d VIS ranges differed from the source (an old vis edit): restored" % (os.path.basename(shipped_path), restored))
    for kk, gb in grown.items():
        e, prio, bx = vs.rec(kk)
        pp, npl = vs.ptr(e + 8), vs.p.u32(e)
        if not (pp and npl == 6):
            raise SystemExit("vis_rays: record %d has %d planes: no box hull" % (kk, npl))
        ab = tuple(min(bx[i], gb[i]) for i in range(3)) + tuple(max(bx[i + 3], gb[i + 3]) for i in range(3))
        struct.pack_into("<6f", d, e + 0x18, *ab)
        pl = [(-1, 0, 0, gb[0]), (1, 0, 0, -gb[3]), (0, -1, 0, gb[1]), (0, 1, 0, -gb[4]), (0, 0, -1, gb[2]), (0, 0, 1, -gb[5])]
        d[pp:pp + 96] = b"".join(struct.pack("<4f", *x) for x in pl)
    starts = {s: i for i, (s, z, f) in enumerate(pa)}
    info = {nd: (off, base) for k, nd, off, clo, chi, base in L}
    sp = sorted({base for k, nd, off, clo, chi, base in L if base is not None}, key=lambda b: pa[starts[b]][1])
    gpage = starts[sp[0]]
    gsize = pa[gpage][1]
    app = bytearray()
    st = {"in_place": 0, "widened": 0, "appended": 0, "extra_bits": 0, "grown_records": len(grown)}
    expect = {}
    for nd, (own, add) in res.items():
        new = own | add
        expect[nd] = new
        if new == own:
            continue
        off, base = info[nd]
        r = vs.decode(off, base)
        sl = (r[1] + 7) // 8
        enc = vs.encode(new.to_bytes(max((new.bit_length() + 7) // 8, 1), "little"))
        if len(enc) <= sl:
            d[base + off:base + off + len(enc)] = enc
            st["in_place"] += 1
            continue
        ft = fit_encode(vs, new, sl) if widen_max > 0 else None
        if ft is not None and bin(ft[1] & ~new).count("1") <= widen_max:
            d[base + off:base + off + len(ft[0])] = ft[0]
            st["extra_bits"] += bin(ft[1] & ~new).count("1")
            expect[nd] = ft[1]
            st["widened"] += 1
            continue
        rel = gsize + len(app)
        app += enc
        struct.pack_into("<Q", d, nd + 0x10, rel)
        struct.pack_into("<H", d, vs.vfix[nd + 0x10][1] + 2, gpage)
        st["appended"] += 1
    while len(app) % 16:
        app.append(0)
    if gsize + len(app) > PAGE_MAX:
        raise SystemExit("vis_rays: stream page %d would grow to %#x > %#x" % (gpage, gsize + len(app), PAGE_MAX))
    if app:
        gst = pa[gpage][0]
        d[gst + gsize:gst + gsize] = app
        struct.pack_into("<I", d, gst + 12, gsize + len(app))
        for i, (s, z, f) in enumerate(pa):
            if i == gpage:
                struct.pack_into("<III", d, ptd + 12 * i, s, z + len(app), f)
            elif s > gst:
                struct.pack_into("<III", d, ptd + 12 * i, s + len(app), z, f)
    st["page"], st["page_grew"] = gpage, len(app)
    tmp = out_path + ".%d.tmp" % os.getpid()
    open(tmp, "wb").write(d)
    # verify
    p2 = ndpak.Pak(tmp)
    v2 = le.VisInfo(p2)
    L2 = v2.leaves()
    bad = 0
    for (k, nd, off, clo, chi, base), (k2, nd2, off2, clo2, chi2, base2) in zip(L, L2):
        r1, r2 = vs.decode(off, base), v2.decode(off2, base2)
        want = expect.get(nd, int.from_bytes(r1[0], "little") if r1 else None)
        got = int.from_bytes(r2[0], "little") if r2 else None
        bad += want != got
    ok = len(L) == len(L2) and not bad and len(p2.items) == len(vs.p.items) and len(p2.submeshes) == len(vs.p.submeshes)
    raw = max(s + z for s, z, f in pa)
    ok &= len(d) == len(open(shipped_path, "rb").read()) + len(app) and d[raw + len(app):] == open(shipped_path, "rb").read()[raw:]     # VRAM trailer intact
    if not ok:
        os.remove(tmp)
        raise SystemExit("vis_rays: verify failed on %s (%d leaves wrong)" % (os.path.basename(out_path), bad))
    os.replace(tmp, out_path)
    return st


# ============================================================================================== build stage
def config(m):
    cfg = dict(DEFAULTS)
    cfg.update(m.get("ray_vis") or {})
    return cfg


def _lmfixed(dst, stock):
    """dst = stock + the lightmap fix injection of an earlier run (its <pak>.lmfix.json record): keep it, lightmap_fix sees it up to date"""
    try:
        r = json.load(open(dst + ".lmfix.json", encoding="utf-8"))
    except (OSError, ValueError):
        return False
    full = lambda f: __import__("hashlib").sha1(open(f, "rb").read()).hexdigest()
    return r.get("before") == full(stock) and r.get("after") == full(dst)


def passthrough(written, e, work_dir, out_dir, game=None, log=print):
    """build stage (level_edit.build_edits, before the ghost sweep / shadow caps / lightmap fix): every ray_vis level that no edit wrote gets a
    stock copy in <out_dir>/rayvis-pass, so the later stages treat it like before (the auto vis wrote every vis level: lightmap_fix repairs
    their texels next to removed geometry of the other levels) and apply_to writes its ray PVS"""
    key = e["key"]
    m = next(x for x in json.load(open(le.SPEC, encoding="utf-8"))["maps"] if x["key"] == key)
    cfg = config(m)
    have = {os.path.basename(f)[:-4] for f in written if f.endswith(".pak")}
    pdir = os.path.join(out_dir, "rayvis-pass")
    out = list(written)
    for lv in cfg.get("levels", []):
        if lv in have:
            continue
        s = le.fetch(lv, os.path.join(work_dir, "src"), game, ("",))
        os.makedirs(pdir, exist_ok=True)
        dst = os.path.join(pdir, lv + ".pak")
        if not (os.path.exists(dst) and (file_digest(dst) == file_digest(s[""]) or _lmfixed(dst, s[""]))):
            import shutil
            tmp = dst + ".%d.tmp" % os.getpid()
            shutil.copyfile(s[""], tmp)
            os.replace(tmp, dst)
        out.append(dst)
        log("  vis rays %s: %s passes through (stock copy) for the later stages" % (key, lv))
    return out


def apply_to(written, e, work_dir, out_dir, game=None, log=print):
    """build stage (level_edit.build_edits, after lightmap_fix): e = {"action": "ray_vis", "key": map}.  Every written render pak of a vis level
    is copied to <out_dir>/rayvis/ with the ray PVS written; that path replaces it in `written`.  Cached by the digests of all inputs."""
    key = e["key"]
    m = next(x for x in json.load(open(le.SPEC, encoding="utf-8"))["maps"] if x["key"] == key)
    cfg = config(m)
    by_name = {os.path.basename(f)[:-4]: f for f in written if f.endswith(".pak") and not f.endswith("-phys.pak")}
    levels = [lv for lv in m["levels"] if lv != m.get("pak") and not SKIP.search(lv)]
    cfg["levels"] = [lv for lv in cfg.get("levels", levels) if lv in by_name]
    if not cfg["levels"]:
        log("  vis rays %s: no edited vis level written: nothing to do" % key)
        return written
    srcs, finals = {}, {}
    for lv in levels:
        try:
            s = le.fetch(lv, os.path.join(work_dir, "src"), game, ("",))
        except SystemExit:
            continue
        if "" not in s:
            continue
        p = ndpak.Pak(s[""])
        if not placements(p):
            continue
        srcs[lv] = s[""]
        finals[lv] = by_name.get(lv, s[""])
    cfg["levels"] = [lv for lv in cfg["levels"] if lv in srcs]
    rdir = os.path.join(out_dir, "rayvis")
    os.makedirs(rdir, exist_ok=True)
    code = hashlib.sha1(open(os.path.abspath(__file__), "rb").read()).hexdigest()[:12]
    sig = hashlib.sha1(json.dumps({"cfg": cfg, "code": code, "v": VERSION, "rem": [x.get("box") for x in m["edits"] if x.get("action") == "remove"],
                                   "in": {lv: file_digest(p) for lv, p in sorted(finals.items())},
                                   "src": {lv: file_digest(p) for lv, p in sorted(srcs.items())}}, sort_keys=True).encode()).hexdigest()[:16]
    stamp = os.path.join(rdir, key + ".stamp")
    outs = {lv: os.path.join(rdir, lv + ".pak") for lv in cfg["levels"]}
    try:
        stv = json.load(open(stamp))
    except (OSError, ValueError):
        stv = {}
    if stv.get("sig") == sig and all(os.path.exists(p) for p in outs.values()):
        log("  vis rays %s: up to date (%s)" % (key, sig))
    else:
        pl, rep = plan(key, cfg, finals, srcs, os.path.join(work_dir, "rayvis-geo"), log)
        for lv in cfg["levels"]:
            st = write_level(srcs[lv], finals[lv], outs[lv], pl[lv]["res"], pl[lv]["grown"], int(cfg["widen_max"]), log)
            rep[lv].update(st)
            log("    %-34s streams: %d in place, %d widened (+%d bits), %d appended (page %d +%d bytes), %d records grown" % (
                lv, st["in_place"], st["widened"], st["extra_bits"], st["appended"], st["page"], st["page_grew"], st["grown_records"]))
        json.dump({"sig": sig, "report": rep}, open(stamp, "w"), indent=1)
    return [outs.get(os.path.basename(f)[:-4], f) if f in by_name.values() else f for f in written]


# ============================================================================================== offline measure
def measure_main(argv):
    """python vis_rays.py measure <key>: plan on the cached shipped paks, then the visible bits at the navmesh spots, original vs ray plan"""
    key = argv[0]
    m = next(x for x in json.load(open(le.SPEC, encoding="utf-8"))["maps"] if x["key"] == key)
    cfg = config(m)
    levels = [lv for lv in m["levels"] if lv != m.get("pak") and not SKIP.search(lv)]
    srcs, finals = {}, {}
    for lv in levels:
        s = os.path.join(le.CACHE, "src", lv + ".pak")
        if not os.path.exists(s) or not placements(ndpak.Pak(s)):
            continue
        srcs[lv] = s
        for sub in ("swept", "morph", ""):
            f = os.path.join(le.CACHE, "out", key, sub, lv + ".pak")
            if os.path.exists(f):
                finals[lv] = f
                break
        else:
            finals[lv] = s
    cfg["levels"] = [lv for lv in cfg.get("levels", levels) if lv in srcs]
    pl, rep = plan(key, cfg, finals, srcs, os.path.join(le.CACHE, "rayvis-geo"))
    seed = os.path.join(le.MAIN, "re", "maps", "seeds", key + "-nav.json")
    s = json.load(open(seed))
    pts = np.array([np.mean(np.array(poly, float), 0) + [0, 1.6, 0] for polys in s.values() for poly in polys])
    _, idx = np.unique(np.round(pts / 2.0).astype(int), axis=0, return_index=True)
    pts = pts[np.sort(idx)]
    tot = [0, 0]
    for lv in cfg["levels"]:
        v = le.VisInfo(ndpak.Pak(srcs[lv]))
        recs = [(k, v.rec(k)[1]) for k in range(v.cnt)]
        res, gr = pl[lv]["res"], pl[lv]["grown"]
        A, B, lost = [], [], 0
        for pt in pts:
            a = leaves_at(v, pt, recs)
            if not a:
                continue
            o = n = 0
            for nd in a:
                r = v.decode(v.p.q(nd + 0x10), v.base_of(nd))
                o |= int.from_bytes(r[0], "little") if r else 0
            for nd in leaves_at(v, pt, recs, gr):
                r = v.decode(v.p.q(nd + 0x10), v.base_of(nd))
                n |= (int.from_bytes(r[0], "little") if r else 0) | (res[nd][1] if nd in res else 0)
            lost += bool(o & ~n)
            A.append(bin(o).count("1"))
            B.append(bin(n).count("1"))
        A, B = np.array(A), np.array(B)
        tot[0] += A.sum()
        tot[1] += B.sum()
        print("  %-34s spots %4d visible bits %7.1f -> %7.1f (x%.3f), spots that lose a bit: %d" % (lv, len(A), A.mean(), B.mean(), B.mean() / max(A.mean(), 1e-9), lost))
    print("all: x%.3f" % (tot[1] / max(tot[0], 1)))
    if "--write" in argv:
        od = argv[argv.index("--write") + 1]
        os.makedirs(od, exist_ok=True)
        for lv in cfg["levels"]:
            st = write_level(srcs[lv], finals[lv], os.path.join(od, lv + ".pak"), pl[lv]["res"], pl[lv]["grown"], int(cfg["widen_max"]))
            print("  %-34s written: %s" % (lv, st))


if __name__ == "__main__":
    if len(sys.argv) > 2 and sys.argv[1] == "measure":
        measure_main(sys.argv[2:])
    else:
        print(__doc__)
