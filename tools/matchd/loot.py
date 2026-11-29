"""The ext's host-authored loot messages, served by slot 0 (tools/ext/itemspots.c, containers.c, medkits.c).

  MSG_CLOOT 0x66  containers: op 0 ask seed, op 1 [u32 seed]                      (server: seed + answers)
  MSG_MEDKIT 0x67 medkits:    op 2 [kit][cycle] taken (peer broadcast), op 4 table (server: table for newcomers)
  MSG_ISPOT 0x68  item spots: op 0 ask, op 1 seed, op 2 CLAIM [spot][roll], op 3 GRANT [spot][roll][slot],
                              op 4 roll table                                        (server: seed, first-claim arbiter, table)

The server keeps the spot / kit timeline from the seed and the relayed 'taken' messages; the item of a roll is a pure function
of (seed, spot, roll) on every client, so the server only needs to know whether a roll fills the spot (ISP_FILL_PCT).
"""
import os
import re
import struct

MSG_CLOOT, MSG_MEDKIT, MSG_ISPOT = 0x66, 0x67, 0x68
SEED_REPEAT_S, SEED_FOR_S = 5.0, 60.0
ISP_FILL_PCT, ISP_RESPAWN_S, ISP_START_S = 70, 60.0, 8.0
MK_MIN_S, MK_SPAN_S = 180, 61
M64 = 0xFFFFFFFFFFFFFFFF


def mix(x):
    x = (x + 0x9E3779B97F4A7C15) & M64
    x = ((x ^ (x >> 30)) * 0xBF58476D1CE4E5B9) & M64
    x = ((x ^ (x >> 27)) * 0x94D049BB133111EB) & M64
    return x ^ (x >> 31)


def isp_filled(seed, si, n):
    """isp_roll(si, n) >= 0 (itemspots.c isp_rnd salt 1)."""
    r = mix(((seed << 32) ^ ((si + 1) << 16) ^ ((n + 1) << 4) ^ 1) & M64)
    return r % 100 < ISP_FILL_PCT


def mk_delay_s(ki, n):
    """medkits.c mk_delay_ms / 1000 (n = cycle, -1 = the engine's first kit)."""
    return MK_MIN_S + mix((0x4D4B4954 ^ ((ki + 1) << 20) ^ ((n + 1) & M64)) & M64) % MK_SPAN_S


def load_itemspots(path):
    """{map index: [(x, y, z), ...]} from the generated tools/ext/itemspots.h."""
    if not path or not os.path.isfile(path):
        return {}
    src = open(path, encoding="utf-8", errors="replace").read()
    arrays = {}
    for m in re.finditer(r"static const isp_spot_t (\w+)\[\] = \{(.*?)\n\};", src, re.S):
        pts = re.findall(r"\{\{(-?[\d.]+)f, (-?[\d.]+)f, (-?[\d.]+)f\}", m.group(2))
        arrays[m.group(1)] = [tuple(float(v) for v in p) for p in pts]
    out = {}
    for m in re.finditer(r"\{(\d+), (\w+), \(int\)", src):
        if m.group(2) in arrays:
            out[int(m.group(1))] = arrays[m.group(2)]
    return out


class Loot:
    def __init__(self, send, rng, spots, log=print):
        """send(etype, data, target). spots = positions of this map's item spots (list)."""
        self.send, self.log = send, log
        self.cl_seed = rng.getrandbits(32) or 1
        self.isp_seed = rng.getrandbits(32) or 1
        self.spots = spots or []
        self.live = None
        self.next_seed = 0.0
        self.isp = [dict(rolls=0, held=False, due=0.0, win_roll=-1, win_slot=-1) for _ in self.spots]
        self.kits = {}      # ki -> dict(cycle, taken, due)
        self.tx = []        # [at, left, etype, data, target]

    # ---- timeline
    def start(self, now):
        self.live = now
        self.next_seed = now
        for i, c in enumerate(self.isp):
            c["due"] = now + ISP_START_S + 0.25 * i
        self.log(f"loot: seeds containers {self.cl_seed:08x} item spots {self.isp_seed:08x}, {len(self.spots)} item spots")

    def _spot_step(self, i, now):
        c = self.isp[i]
        while not c["held"] and now >= c["due"] and c["rolls"] < 250:
            n = c["rolls"]
            c["rolls"] += 1
            if isp_filled(self.isp_seed, i, n):
                c["held"] = True
            else:
                c["due"] += ISP_RESPAWN_S

    def tick(self, now):
        if self.live is None:
            return
        if now - self.live < SEED_FOR_S and now >= self.next_seed:
            self.next_seed = now + SEED_REPEAT_S
            self._seeds(0xFF)
        for i in range(len(self.isp)):
            self._spot_step(i, now)
        keep = []
        for t in self.tx:
            if now >= t[0]:
                self.send(t[2], t[3], t[4])
                t[1] -= 1
                t[0] = now + (0.25 if t[1] == 2 else 0.5)
            if t[1] > 0:
                keep.append(t)
        self.tx = keep

    def _seeds(self, to):
        self.send(MSG_CLOOT, b"\x01" + struct.pack("<I", self.cl_seed), to)
        self.send(MSG_ISPOT, b"\x01" + struct.pack("<I", self.isp_seed), to)

    # ---- messages
    def on_event(self, etype, sender, data, now, near):
        """near(slot, pos, maxxz, maxy) -> bool (the sender stands at the spot; unknown position passes)."""
        if not data:
            return
        op = data[0]
        if etype == MSG_CLOOT and op == 0:
            self.send(MSG_CLOOT, b"\x01" + struct.pack("<I", self.cl_seed), 0xFF)
        elif etype == MSG_ISPOT and op == 0:
            self.send(MSG_ISPOT, b"\x01" + struct.pack("<I", self.isp_seed), 0xFF)
        elif etype == MSG_ISPOT and op == 2 and len(data) >= 3:
            self._claim(data[1], data[2], sender, now, near)
        elif etype == MSG_MEDKIT and op == 2 and len(data) >= 3:
            ki, n = data[1], struct.unpack("b", data[2:3])[0]
            k = self.kits.setdefault(ki, dict(cycle=0, taken=-2, due=0.0))
            if n > k["taken"]:
                k["taken"] = n
                k["cycle"] = n + 1
                k["due"] = now + mk_delay_s(ki, n)

    def _claim(self, si, n, slot, now, near):
        if si >= len(self.isp):
            return
        c = self.isp[si]
        if not (0 <= n <= c["rolls"] + 1 and n <= 250):
            self.log(f"item spots: claim spot {si + 1} roll {n} from slot {slot} dropped (bad roll, we are at {c['rolls']})")
            return
        if not near(slot, self.spots[si], 16.0, 8.0):
            self.log(f"item spots: claim spot {si + 1} roll {n} from slot {slot} dropped (too far from it)")
            return
        if n < c["win_roll"]:
            return
        if n > c["win_roll"]:
            c["win_roll"], c["win_slot"] = n, slot
            self.log(f"item spots: spot {si + 1} roll {n} claim from slot {slot} - GRANT (first claimer)")
            if c["rolls"] <= n:
                c["rolls"] = n + 1
            c["held"] = False
            c["due"] = now + ISP_RESPAWN_S
        self.tx.append([now, 3, MSG_ISPOT, bytes([3, si, n, c["win_slot"]]), 0xFF])

    def resync(self, to, now):
        """A newcomer: roll / cycle tables (isp_resync / mk_resync formats) and the seeds."""
        self._seeds(to)
        if self.isp:
            m = bytearray([4, len(self.isp)])
            for i, c in enumerate(self.isp):
                self._spot_step(i, now)
                st = 1 if c["held"] else 2 if c["rolls"] else 0
                left = 0 if c["held"] else max(0.0, c["due"] - now)
                m += bytes([min(c["rolls"], 255), c["win_roll"] & 0xFF if c["win_roll"] >= 0 else 0xFF, st, min(int(left), 255)])
            self.send(MSG_ISPOT, bytes(m[:200]), to)
        if self.kits:
            n = max(self.kits) + 1
            m = bytearray([4, n])
            for ki in range(n):
                k = self.kits.get(ki)
                if not k:
                    m += bytes([0, 0xFF, 3, 0])           # never taken: the client keeps its own (engine / first) kit
                    continue
                # medkits.c: after 'taken' of cycle n the client sits at cycle n + 1 cooling; the respawn bumps it (held = cycle n + 2,
                # sent as 'held' with cyc = n + 2: the client re-spawns cycle n + 1 at once and bumps it itself)
                cooling = k["due"] > now
                cyc = k["cycle"] if cooling else k["cycle"] + 1
                m += bytes([min(cyc, 255), k["taken"] & 0xFF, 2 if cooling else 1, min(int(max(0.0, k["due"] - now)), 255)])
            self.send(MSG_MEDKIT, bytes(m[:200]), to)
