"""Cross-check the Rust matchd's protocol 72 code (src/wire_s3.rs) against the Python hub's (tools/matchd/wire_s3.py).

Bodies: the C++ encoder's vectors (state3_test.exe --vectors, optional) + bodies built with the Python helpers (anim sections
of every length class, event blocks, carriers, anim-dropped copies) + truncated and random garbage. For each body the Rust
parse (position, health, inMelee, fixed, carry, events, anim section, fixed + events) must equal the Python one, both must
refuse the same garbage, the carrier must be byte-identical, Rust bundle_pack must equal Python bundle_pack item for item at
three caps, and Python bundle_parse must read every Rust Bundle back to its entries.

    python tests/xcheck72.py <hub tools dir with matchd/> [vectors.bin]      (from tools/matchd-rs)
"""
import os
import random
import struct
import subprocess
import sys
import tempfile

hub = sys.argv[1]
sys.path.insert(0, hub)
from matchd import wire_s3 as S3  # noqa: E402

rnd = random.Random(72)
bodies = []
if len(sys.argv) > 2:
    data = open(sys.argv[2], "rb").read()
    o = 0
    while o < len(data):
        ln = struct.unpack_from("<I", data, o)[0]
        bodies.append(data[o + 4:o + 4 + ln])
        o += 4 + ln + 21
    print("C++ vectors: %d" % len(bodies))


def made(pos, hp, events, anim, melee):
    w = S3._BW()
    w.put(1 if anim else 0, 1)
    if hp == int(hp) and 0 <= hp <= 255:
        w.put(1, 1); w.put(int(hp), 8)
    else:
        w.put(0, 1); w.f32(hp)
    w.put(2, 2); [w.f32(v) for v in pos]
    w.put(3, 2); [w.f32(v) for v in (0.0, 0.0, 0.0, 1.0)]
    w.put(0, 1); w.put(melee, 12); w.put(1, 1); w.put(0, 1)   # small flags (the C++ vectors cover inMelee), weaponIk 0
    w.put(0, 1)
    w.put(0, 2); w.put(0, 2)
    w.put(0, 2)
    w.put(0, 1); w.put(0, 5)
    out = S3._put_len(len(events)) + w.bytes()
    if anim:
        out += S3._put_len(len(anim)) + anim
    return out + events


n_made = 0
for i in range(1500):
    pos = tuple(struct.unpack("<f", struct.pack("<f", rnd.uniform(-3000, 3000)))[0] for _ in range(3))
    hp = rnd.choice([100.0, 0.0, 61.0, 37.25, -1.5])
    alen = rnd.choice([0, 0, 1, 9, 127, 128, 200, 1000, 2880])
    elen = rnd.choice([0, 0, 2, 40, 127, 128, 300])
    anim = bytes(rnd.randrange(256) for _ in range(alen))
    ev = bytes(rnd.randrange(256) for _ in range(elen))
    b = made(pos, hp, ev, anim, 0)
    bodies.append(b)
    n_made += 1
    if i % 5 == 0:
        bodies.append(S3.state_drop_anim(b))
        f = S3.state_strip_events(b)
        bodies.append(S3.state_with_block(f, bytes(rnd.randrange(256) for _ in range(rnd.choice([2, 50, 200])))))
        n_made += 2
for ev in (b"", b"\x01\x02", bytes(range(200))):
    bodies.append(S3.server_state(ev))
    n_made += 1
good = list(bodies)
n_bad = 0
for i in range(1500):
    b = rnd.choice(good)
    if i % 3 == 0:
        bodies.append(b[:rnd.randrange(len(b))])                     # truncated
    elif i % 3 == 1:
        x = bytearray(b)
        x[rnd.randrange(len(x))] ^= 1 << rnd.randrange(8)           # one bit flipped
        bodies.append(bytes(x))
    else:
        bodies.append(bytes(rnd.randrange(256) for _ in range(rnd.randrange(1, 80))))
    n_bad += 1
print("Python-built: %d, garbage: %d" % (n_made, n_bad))

tmp = tempfile.mkdtemp()
inp, outp = os.path.join(tmp, "in.bin"), os.path.join(tmp, "out.bin")
with open(inp, "wb") as f:
    for b in bodies:
        f.write(struct.pack("<I", len(b)) + b)
features = os.environ.get("XCHECK_FEATURES", "")
cmd = ["cargo", "run", "--release", "-q", "--example", "xcheck72"] + (["--features", features] if features else []) + ["--", inp, outp]
subprocess.check_call(cmd)
d = open(outp, "rb").read()
o = 0


def u32():
    global o
    v = struct.unpack_from("<I", d, o)[0]
    o += 4
    return v


def blob():
    global o
    n = u32()
    v = d[o:o + n]
    o += n
    return v


def f32b(v):
    return struct.pack("<f", v)


bad = 0
both_refused = 0
assert u32() == len(bodies)
for i, b in enumerate(bodies):
    k = d[o]
    o += 1
    py = S3.state_parts(b)
    if k == 2:
        bad += 1
        print("rust parts/parse disagree on body", i)
        continue
    if k == 0:
        if py is not None:
            bad += 1
            if bad < 6:
                print("body %d: Rust refuses, Python parses" % i)
        else:
            both_refused += 1
        continue
    x, y, z, hp = struct.unpack_from("<4f", d, o)
    o += 16
    melee = d[o]
    o += 1
    fixed, carry, events, anim, wb = blob(), blob(), blob(), blob(), blob()
    if py is None:
        bad += 1
        if bad < 6:
            print("body %d: Python refuses, Rust parses" % i)
        continue
    (ppos, php, pmel), pfixed, pcarry, pev = py
    ok = f32b(x) + f32b(y) + f32b(z) == b"".join(f32b(v) for v in ppos)
    ok = ok and (f32b(hp) == f32b(php) or (hp != hp and php != php)) and melee == pmel
    ok = ok and fixed == pfixed and carry == pcarry and events == pev and anim == S3.state_anim(b)
    ok = ok and wb == S3.state_with_block(pfixed, pev)
    if not ok:
        bad += 1
        if bad < 6:
            print("body %d differs" % i)
carrier = blob()
if carrier != S3.server_state(b"\x01\x02\x03"):
    bad += 1
    print("carrier differs")
nb = 0
for cap in (S3.BUNDLE_CAP, 300, 60):
    ents = [(i % 8, 1000 + i, b) for i, b in enumerate(bodies[:2000])]
    want = S3.bundle_pack(ents, cap)
    got = []
    for _ in range(u32()):
        t = d[o]
        o += 1
        if t == 1:
            n = u32()
            got.append(("bundle", blob(), n))
        else:
            s = d[o]
            q = struct.unpack_from("<I", d, o + 1)[0]
            o += 5
            got.append(("state", s, q, blob()))
    if got != want:
        bad += 1
        print("cap %d: Rust bundle_pack != Python (%d vs %d items)" % (cap, len(got), len(want)))
    back = []
    for it in got:
        if it[0] == "bundle":
            nb += 1
            e = S3.bundle_parse(it[1])
            if len(e) != it[2] or len(it[1]) > cap:
                bad += 1
            back += e
        else:
            back.append(it[1:])
    if back != [(s, q, bytes(b)) for s, q, b in ents]:
        bad += 1
        print("cap %d: Python bundle_parse of the Rust Bundles does not give the entries back" % cap)
assert o == len(d), (o, len(d))
print("%d bodies (%d refused by both), carrier, %d Rust Bundles read by Python: %s" % (len(bodies), both_refused, nb, "0 bad" if not bad else "%d BAD" % bad))
sys.exit(1 if bad else 0)
