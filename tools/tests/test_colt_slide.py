"""The Colt's closed slide ports (p1_guns.close_slide_ports / patch_ports) on a made-up slide: a round tube with a notch in the port zone."""
import os
import sys

import numpy as np

HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, os.path.join(os.path.dirname(HERE), "part1"))
import p1_guns as g  # noqa: E402

SEG, R = 64, 0.0125
zs = [0.0, 0.112, 0.117, 0.118, 0.1275, 0.137, 0.1378, 0.1395, 0.158]
P, N, UV = [], [], []
for z in zs:
    for k in range(SEG + 1):
        a = 2 * np.pi * k / SEG
        dent = 0.004 if z in (0.118, 0.1275, 0.137) and abs(np.cos(a)) > 0.8 else 0
        n = np.array([np.cos(a), np.sin(a), 0])
        P.append(n * (R - dent) + (0, g.COLT_PORT_AXIS, z))
        N.append(n)
        UV.append((0.1 + 0.8 * ((k / SEG + 0.25) % 1), 0.1 + 5 * z))
I = []
for r in range(len(zs) - 1):
    for k in range(SEG):
        a, b = r * (SEG + 1) + k, r * (SEG + 1) + k + 1
        I += [(a, b, a + SEG + 1), (b, b + SEG + 1, a + SEG + 1)]
P, N, UV, I = np.array(P), np.array(N), np.array(UV), np.array(I)
I = I[(np.abs(np.diff(UV[I][:, :, 0], axis=1)) < 0.5).all(1)]
n = len(P)
d = dict(P=P, N=N, T=np.cross([0, 0, 1.0], N), H=np.ones(n), W=np.ones(n), J=np.zeros(n, np.int64), I=I, UV=[UV, None, None])
g.PORT_PATCHES.clear()
o = g.close_slide_ports(d, 0)
used = np.unique(o["I"])
p = o["P"][used]
z0, z1 = g.COLT_PORT_CUT
mid = (p[:, 2] > z0 - 1e-9) & (p[:, 2] < z1 + 1e-9)
assert mid.any() and np.allclose(np.hypot(p[mid, 0], p[mid, 1] - g.COLT_PORT_AXIS), R, atol=3e-4), "the notch is still there"
assert not ((p[:, 2] > z0 + 1e-6) & (p[:, 2] < z1 - 1e-6)).any(), "an old vertex inside the cut"
q = o["P"][o["I"]]
fn = np.cross(q[:, 1] - q[:, 0], q[:, 2] - q[:, 0])
assert ((fn * o["N"][o["I"]].mean(1)).sum(1) > -1e-12).all(), "a face is turned inside out"
m = used[mid]
assert np.allclose(o["UV"][0][m][:, 1], 0.1 + 5 * o["P"][m][:, 2], atol=1e-6), "the UVs do not run on"
assert set(g.PORT_PATCHES) == {1, -1}

# the painted slots go, everything else stays
img = np.full((512, 512, 3), 100, np.uint8)
for u0, u1, v0, v1 in g.PORT_PATCHES.values():
    a, b = sorted((v0, v1))
    img[int((a + 0.03) * 512):int((b - 0.03) * 512), int((u0 + 0.03) * 512):int((u1 - 0.03) * 512)] = 250
img[0:20, 0:20] = 7
assert (img == 250).any()
r = g.patch_ports(img)
assert r.max() <= 101 and (r[0:20, 0:20] == 7).all(), r.max()
print("colt slide: OK")
