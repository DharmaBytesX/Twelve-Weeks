"""Dump the collision of a prop actor pak (actor97/<art>.pak) as a flat triangle list in the actor's own space, for the
Scene Editor's collision overlay (spawned props drawn at their spawner transforms).  Offline, CPU only.

  python prop_col_dump.py <actor.pak> <out.t2col>

Reads every Havok 2017.1 tagfile in the pak:
  hknpPhysicsSystemData  -> each body (position + orientation) -> its shape:
      hknpCompoundShape          -> instances (hkTransform + scale) -> child shapes
      any shape with "vertices"  -> convex hull of the vertices (hknpConvexPolytopeShape, capsules, boxes ...)
  hknpCompressedMeshShape (root) -> its triangles (tools/part1/havok_convert.py)
out.t2col: the format of phys_dump.py (b"T2RCOL1\\0", u32 body count, u32 triangle count, 9 x f32 + u32 tag per triangle).
An actor without collision writes 0 triangles (the editor then says "no collision")."""
import os
import struct
import sys

HERE = os.path.dirname(os.path.abspath(__file__))
ROOT = HERE
while not os.path.isfile(os.path.join(ROOT, "tools", "maps", "level_edit.py")):
    up = os.path.dirname(ROOT)
    if up == ROOT:
        sys.exit("prop_col_dump: tools/maps/level_edit.py not found above " + HERE)
    ROOT = up
sys.path.insert(0, os.path.join(ROOT, "tools", "maps"))
import numpy as np  # noqa: E402
import level_edit  # noqa: E402,F401  (sets up the tools / part1 / models import paths)
import havok_convert as hc  # noqa: E402


def quat_m(q):
    x, y, z, w = q
    return np.array([[1 - 2 * (y * y + z * z), 2 * (x * y + z * w), 2 * (x * z - y * w)],
                     [2 * (x * y - z * w), 1 - 2 * (x * x + z * z), 2 * (y * z + x * w)],
                     [2 * (x * z + y * w), 2 * (y * z - x * w), 1 - 2 * (x * x + y * y)]])     # row vectors: p' = p @ R


def hull_tris(V):
    V = np.unique(np.round(np.asarray(V, float), 5), axis=0)
    if len(V) < 4:
        return np.zeros((0, 3, 3))
    try:
        from scipy.spatial import ConvexHull
        h = ConvexHull(V)
        return V[h.simplices]
    except Exception:                                   # flat / degenerate: its bounding box
        lo, hi = V.min(0), V.max(0)
        c = np.array([[x, y, z] for x in (lo[0], hi[0]) for y in (lo[1], hi[1]) for z in (lo[2], hi[2])])
        f = [(0, 1, 3), (0, 3, 2), (4, 6, 7), (4, 7, 5), (0, 4, 5), (0, 5, 1), (2, 3, 7), (2, 7, 6), (0, 2, 6), (0, 6, 4), (1, 5, 7), (1, 7, 3)]
        return c[np.array(f)]


class Reader:
    def __init__(self, T):
        self.T = T
        self.vals = {}

    def item(self, k):
        if k not in self.vals:
            self.vals[k] = self.T.item_values(k)
        return self.vals[k]

    def name(self, k):
        return self.T.tname(self.T.items[k][0])

    def shape_tris(self, k, depth=0):
        """triangles of shape item k in the shape's own space"""
        if not k or depth > 8:
            return np.zeros((0, 3, 3))
        nm = self.name(k)
        v = self.item(k)[0]
        if nm == "hknpCompoundShape":
            out = []
            inst = v.get("instances", {}).get("elements")
            if isinstance(inst, tuple) and inst[1]:
                for e in self.item(inst[1]):
                    if e.get("isEmpty"):
                        continue
                    child = e["shape"][1] if isinstance(e.get("shape"), tuple) else 0
                    t = self.shape_tris(child, depth + 1)
                    if not len(t):
                        continue
                    tr = e["transform"]
                    R = np.array([tr[0:3], tr[4:7], tr[8:11]])           # columns of the rotation = rows here (row vectors)
                    tv = np.array(tr[12:15])
                    s = np.array(e.get("scale", [1, 1, 1, 1])[:3])
                    out.append((t * s) @ R + tv)
            return np.concatenate(out) if out else np.zeros((0, 3, 3))
        if "vertices" in v and isinstance(v["vertices"], tuple) and v["vertices"][1]:
            V = np.array([x[:3] for x in self.item(v["vertices"][1])], float)
            return hull_tris(V)
        for key in ("childShape", "shape"):                 # wrappers (scaled / masked / transformed shapes)
            if isinstance(v.get(key), tuple) and v[key][1]:
                t = self.shape_tris(v[key][1], depth + 1)
                if "scale" in v and isinstance(v["scale"], list):
                    t = t * np.array(v["scale"][:3])
                if "translation" in v and isinstance(v["translation"], list):
                    t = t + np.array(v["translation"][:3])
                return t
        return np.zeros((0, 3, 3))


def dump(pak_bytes):
    d = bytes(pak_bytes)
    tris, bodies = [], 0
    o = 0
    while True:
        i = d.find(b"TAG0", o)
        if i < 4:
            break
        o = i + 4
        t0 = i - 4
        size = int.from_bytes(d[t0:t0 + 4], "big") & 0x3FFFFFFF
        try:
            T = hc.havok_tag.Tag.parse(d[t0:t0 + size])
        except Exception:
            continue
        r = Reader(T)
        root = r.name(1)
        if root == "hknpCompressedMeshShape":
            try:
                _, Tm, _ = hc.triangles(hc.t2_mesh(T))
                tris.append(Tm)
                bodies += 1
            except Exception:
                pass
            continue
        if root != "hknpPhysicsSystemData":
            continue
        sysd = r.item(1)[0]
        bc = sysd.get("bodyCinfos")
        if not (isinstance(bc, tuple) and bc[1]):
            continue
        for b in r.item(bc[1]):
            sh = b["shape"][1] if isinstance(b.get("shape"), tuple) else 0
            t = r.shape_tris(sh)
            if not len(t):
                continue
            t = t @ quat_m(b["orientation"]) + np.array(b["position"][:3])
            tris.append(t)
            bodies += 1
    T = np.concatenate(tris).astype(np.float32) if tris else np.zeros((0, 3, 3), np.float32)
    return bodies, T


def main(argv):
    if len(argv) != 2:
        print(__doc__)
        return 2
    src, dst = argv
    bodies, T = dump(open(src, "rb").read())
    tmp = dst + ".tmp"
    with open(tmp, "wb") as f:
        f.write(b"T2RCOL1\0" + struct.pack("<II", bodies, len(T)))
        rec = np.zeros(len(T), dtype=[("v", "<f4", 9), ("t", "<u4")])
        rec["v"] = T.reshape(-1, 9)
        f.write(rec.tobytes())
    os.replace(tmp, dst)
    print("%s: %d bodies, %d triangles -> %s" % (os.path.basename(src), bodies, len(T), dst))
    return 0


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
