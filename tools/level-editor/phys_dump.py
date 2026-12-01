"""Dump the static Havok collision of a level -phys.pak as a flat triangle list for the Scene Editor's collision overlay.
Offline, CPU only (reads the pak with tools/maps/level_edit.py's readers; never starts the game or a GPU tool).

  python phys_dump.py <level-phys.pak> <out.t2col>

out.t2col: b"T2RCOL1\\0", u32 item count, u32 triangle count, then per triangle 9 x f32 (world xyz of a, b, c) + u32 shape tag.
"""
import os
import struct
import sys

HERE = os.path.dirname(os.path.abspath(__file__))
ROOT = HERE
while not os.path.isfile(os.path.join(ROOT, "tools", "maps", "level_edit.py")):
    up = os.path.dirname(ROOT)
    if up == ROOT:
        sys.exit("phys_dump: tools/maps/level_edit.py not found above " + HERE)
    ROOT = up
sys.path.insert(0, os.path.join(ROOT, "tools", "maps"))
import numpy as np  # noqa: E402
import level_edit as le  # noqa: E402
ndpak = le.ndpak


def layers(T, R, K):
    """layer per triangle (see the module doc)"""
    a = T[:, 3:6] - T[:, 0:3]
    b = T[:, 6:9] - T[:, 0:3]
    area = 0.5 * np.linalg.norm(np.cross(a, b), axis=1)
    G = np.zeros(len(T), np.uint32)
    if not len(T):
        return G
    key = np.ascontiguousarray(R).view(np.uint64).ravel()
    micro = np.zeros(len(T), bool)
    for k in np.unique(key):
        s = key == k
        if s.sum() >= 150 and np.median(area[s]) < 0.006:
            micro |= s
    terr = (R[:, 1] >= 0x20) & (R[:, 1] <= 0x2F)
    veg = np.isin(R[:, 0], [0x3D, 0x39, 0x10, 0x2C, 0x2E, 0x0F]) | ((R[:, 0] == 0) & (R[:, 4] == 0))
    G[(veg | micro) & ~terr] = 1
    G[K == 0x201] = 2
    return G


def main(argv):
    if len(argv) != 2:
        print(__doc__)
        return 2
    src, dst = argv
    pak = ndpak.Pak(src)
    import struct
    per, items, failed = [], [], []
    for n, t, pi, io in pak.items:
        if t != "COLLISION_DATA_HAVOK_BG":
            continue
        items.append(n)
        try:                                   # one undecodable item never drops the rest of the level
            it = le.PhysItem(pak, n, io)
            keys, T, tags = le.hc.triangles(it.mesh)
        except Exception as e:
            failed.append("%s: %s" % (n, repr(e)[:90]))
            continue
        T = np.asarray(T, np.float32).reshape(-1, 9)
        if not len(T):
            continue
        b = io + 48
        ro, nr = pak.ptr(b + 80), struct.unpack_from("<I", pak.d, b + 60)[0]
        recs = np.frombuffer(bytes(pak.d[ro:ro + 8 * max(nr, 1)]), np.uint8).reshape(-1, 8) if nr else np.zeros((1, 8), np.uint8)
        ri = np.minimum(np.asarray(tags, np.int64) >> 6, len(recs) - 1)
        per.append((it.kind, T, recs[ri]))
    allT = [p[1] for p in per]
    T = np.concatenate(allT) if allT else np.zeros((0, 9), np.float32)
    R = np.concatenate([p[2] for p in per]) if per else np.zeros((0, 8), np.uint8)
    K = np.concatenate([np.full(len(p[1]), p[0]) for p in per]) if per else np.zeros(0, np.int64)
    G = layers(T, R, K)
    rec = np.zeros(len(T), dtype=[("v", "<f4", 9), ("t", "<u4")])
    rec["v"], rec["t"] = T, G
    tmp = dst + ".tmp"
    with open(tmp, "wb") as f:
        f.write(b"T2RCOL1\0")
        f.write(struct.pack("<II", len(items), len(T)))
        f.write(rec.tobytes())
    os.replace(tmp, dst)
    print("%s: %d items, %d triangles (player %d, foliage/clutter %d, water %d) -> %s" % (os.path.basename(src), len(items), len(T), (G == 0).sum(), (G == 1).sum(), (G == 2).sum(), dst))
    if failed:
        print("FAILED %d of %d items: %s" % (len(failed), len(items), "; ".join(failed)))
    return 0


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
