"""Protocol 72 State (winmm T2R_NET_PACK, src/net/protocol/net-state3.hpp) as the matchd hub needs it.

The same helpers as matchd_state2.py (state_info, state_anim, state_drop_anim, state_events, state_strip_events,
state_with_block, server_state) and the Bundle helpers (bundle_pack, bundle_parse), for the protocol 72 body:

    eventBytes (u8 < 128 | u8 0x80 + low 7 bits, u8 >> 7)
    bitstream (MSB first, zero-padded to a byte): A, health, pos, rot, flags, shots, weapon, melee, cam, spine
    A ? section length (same form) + AnimCmd section
    event block (eventBytes)

Every packet carries pos / health / flags in full, so the hub reads any packet on its own. Weapon and melee may be
"same" (see the header); the hub never needs them. Forward every frame as it came (events may be stripped); a carrier
that re-sends a stored fixed part should drop the anim section (state_drop_anim).

Self test against the C++ encoder: python matchd_state3.py <vectors file from state3_test.exe --vectors>
"""
import struct
import sys

PROTO_VERSION_NETPACK = 72       # 42 + 30 (8 slots): State3 + the anim section + Bundle, no msg 7
INMELEE_FLAG = 7                 # isAiming.. inMelee is the 8th flag byte / bit 7 of the packed flags
BUNDLE = 8                       # msg type 8
BUNDLE_CAP = 1472 - 7 - 12       # payload bytes: UDP payload limit minus relay framing (7 B) and the game header


class _Bits:
    # The span is read as one big integer and fields are shifted out of it: about 100x faster than a per-bit loop in
    # Python, same results (the hub's copy, matchd/wire_s3.py, reads it this way).
    def __init__(self, b, start, end):
        self.v = int.from_bytes(b[start:end], "big")
        self.start, self.total, self.bit = start, (end - start) * 8, 0

    def get(self, n):
        if self.bit + n > self.total:
            raise ValueError("short")
        self.bit += n
        return (self.v >> (self.total - self.bit)) & ((1 << n) - 1)

    def sgn(self, n):
        v = self.get(n)
        return v - (1 << n) if v & (1 << (n - 1)) else v

    def f32(self):
        return struct.unpack("<f", struct.pack("<I", self.get(32)))[0]

    def byte_end(self):
        return self.start + ((self.bit + 7) >> 3)


def _len(b, o, end):
    """-> (value, next offset) of the 1-2 byte length form, or None."""
    if o >= end:
        return None
    n = b[o]
    o += 1
    if n & 0x80:
        if o >= end:
            return None
        n = (n & 0x7F) | b[o] << 7
        o += 1
    return n, o


def _put_len(n):
    return bytes([n]) if n < 128 else bytes([0x80 | n & 0x7F, n >> 7])


def _parse(body):
    """-> dict(ev, head, fixed_end, bits_end, a_off, a_len, pos, health, inmelee) or None if malformed."""
    body = bytes(body)
    r = _len(body, 0, len(body))
    if not r:
        return None
    ev, head = r
    if ev > 1024 or head + ev > len(body):
        return None
    fixed_end = len(body) - ev
    try:
        bs = _Bits(body, head, fixed_end)
        has_a = bs.get(1)
        health = float(bs.get(8)) if bs.get(1) else bs.f32()
        pm = bs.get(2)
        if pm == 3:
            return None
        if pm == 2:
            pos = (bs.f32(), bs.f32(), bs.f32())
        else:
            nb = 20 if pm == 0 else 24
            pos = tuple(struct.unpack("<f", struct.pack("<f", bs.sgn(nb) / 1000.0))[0] for _ in range(3))
        rm = bs.get(2)
        bs.get((0, 17, 40, 128)[rm])
        if bs.get(1):
            flags = [bs.get(8) for _ in range(13)]
            inmelee = flags[INMELEE_FLAG]
        else:
            bits = bs.get(12)
            inmelee = (bits >> INMELEE_FLAG) & 1
            if bs.get(1):
                bs.get(1)
            else:
                bs.get(8)
        if bs.get(1):
            bs.get(bs.get(5) + 1)
        wc = bs.get(2)
        if wc == 3:
            return None
        if wc == 2:
            bs.get(64)
        if bs.get(2) == 2:
            bs.get(64)
        cm = bs.get(2)
        if cm == 1:
            bs.get(3 * (13 if bs.get(1) else 16) + 40)
        elif cm == 2:
            bs.get(7 * 32)
        elif cm == 3:
            return None
        if bs.get(1):
            bs.get(20 * 32)
        else:
            for _ in range(5):
                if bs.get(1):
                    bs.get(40 if bs.get(1) else 31)
        bits_end = bs.byte_end()
    except ValueError:
        return None
    a_off = a_len = 0
    n = bits_end
    if has_a:
        r = _len(body, n, fixed_end)
        if not r:
            return None
        a_len, a_off = r
        if a_len == 0 or a_len > 2880 or a_off + a_len > fixed_end:
            return None
        n = a_off + a_len
    if n != fixed_end:
        return None
    return dict(ev=ev, head=head, fixed_end=fixed_end, bits_end=bits_end, a_off=a_off, a_len=a_len, pos=pos,
                health=health, inmelee=inmelee)


def state_info(body):
    """-> ((x, y, z), health, inMelee) or None (the same as wire.state_info)."""
    p = _parse(body)
    return None if p is None else (p["pos"], p["health"], p["inmelee"])


def state_anim(body):
    """The AnimCmd section (b"" if none or malformed)."""
    p = _parse(body)
    return b"" if not p or not p["a_len"] else bytes(body[p["a_off"]:p["a_off"] + p["a_len"]])


def state_drop_anim(body):
    """The body without its AnimCmd section (the A bit cleared). Unchanged if it has none; None if malformed."""
    p = _parse(body)
    if p is None:
        return None
    if not p["a_len"]:
        return bytes(body)
    out = bytearray(body[:p["bits_end"]])
    out[p["head"]] &= 0x7F                                  # A is the bitstream's first bit
    return bytes(out) + bytes(body[p["fixed_end"]:])


def state_events(body):
    """The event block (b"" if none or malformed)."""
    p = _parse(body)
    return b"" if not p or not p["ev"] else bytes(body[p["fixed_end"]:])


def state_strip_events(body):
    """The fixed part with eventBytes 0 (the anim section stays). None if malformed."""
    p = _parse(body)
    if p is None:
        return None
    return b"\0" + bytes(body[p["head"]:p["fixed_end"]])


def state_with_block(fixed, block):
    """A fixed part (eventBytes 0, from state_strip_events) with an event block appended."""
    if not block or block == b"\0\0":
        return bytes(fixed)
    return _put_len(len(block)) + bytes(fixed[1:]) + bytes(block)


class _BW:
    def __init__(self):
        self.bits = []

    def put(self, v, n):
        self.bits += [(v >> i) & 1 for range_i in [range(n - 1, -1, -1)] for i in range_i]

    def f32(self, f):
        self.put(struct.unpack("<I", struct.pack("<f", f))[0], 32)

    def bytes(self):
        out = bytearray((len(self.bits) + 7) // 8)
        for i, b in enumerate(self.bits):
            if b:
                out[i >> 3] |= 0x80 >> (i & 7)
        return bytes(out)


def server_state(events):
    """The carrier State of a lone player: no character (far below the map, raw position), unit rotation, health 100."""
    w = _BW()
    w.put(0, 1)                       # no anim section
    w.put(1, 1); w.put(100, 8)        # health 100
    w.put(2, 2); w.f32(0.0); w.f32(-10000.0); w.f32(0.0)
    w.put(3, 2); w.f32(0.0); w.f32(0.0); w.f32(0.0); w.f32(1.0)
    w.put(0, 1); w.put(0, 12); w.put(1, 1); w.put(0, 1)   # flags all 0, weaponIk 0
    w.put(0, 1)                       # shotCount 0
    w.put(0, 2); w.put(0, 2)          # weapon 0, melee 0
    w.put(0, 2)                       # cam zero
    w.put(0, 1); w.put(0, 5)          # spine compact, all five absent
    return _put_len(len(events)) + w.bytes() + bytes(events)


def _bundle_entry(slot, seq, body):
    return struct.pack("<BI", slot, seq & 0xFFFFFFFF) + _put_len(len(body)) + bytes(body)


def bundle_pack(entries, cap=BUNDLE_CAP, single_plain=True):
    """entries: [(slot, seq, body)] for one receiver, in send order. -> list of ("bundle", payload, count) or
    ("state", slot, seq, body), in order. A body too big for any bundle goes plain (after a flush, so order holds)."""
    out, cur, cnt, first = [], bytearray(), 0, None

    def flush():
        nonlocal cur, cnt, first
        if cnt == 1 and single_plain:
            out.append(("state",) + first)
        elif cnt:
            out.append(("bundle", bytes(cur), cnt))
        cur, cnt, first = bytearray(), 0, None

    for slot, seq, body in entries:
        e = _bundle_entry(slot, seq, body)
        if len(e) > cap:
            flush()
            out.append(("state", slot, seq, bytes(body)))
            continue
        if len(cur) + len(e) > cap:
            flush()
        if not cnt:
            first = (slot, seq, bytes(body))
        cur += e
        cnt += 1
    flush()
    return out


def bundle_parse(payload):
    """-> [(slot, seq, body)]; a malformed tail ends the list (the entries before it stand, as on the client)."""
    out, o, n = [], 0, len(payload)
    while n - o >= 6:
        slot, seq = struct.unpack_from("<BI", payload, o)
        o += 5
        r = _len(payload, o, n)
        if not r:
            break
        ln, o = r
        if ln > n - o:
            break
        out.append((slot, seq, bytes(payload[o:o + ln])))
        o += ln
    return out


def _same_hp(a, b):
    return (a != a and b != b) or struct.pack("<f", a) == struct.pack("<f", b)   # NaN payload bits do not survive a Python float


def _selftest(path):
    data = open(path, "rb").read()
    o = n = bad = 0
    bodies = []
    while o < len(data):
        ln = struct.unpack_from("<I", data, o)[0]
        o += 4
        body = data[o:o + ln]
        o += ln
        x, y, z, hp = struct.unpack_from("<4f", data, o)
        melee = data[o + 16]
        alen, evn = struct.unpack_from("<HH", data, o + 17)
        o += 21
        n += 1
        bodies.append(body)
        info = state_info(body)
        ok = info is not None
        if ok:
            (px, py, pz), php, pm = info
            ok = (struct.pack("<3f", px, py, pz) == struct.pack("<3f", x, y, z)) and _same_hp(php, hp) and pm == melee
        ev = state_events(body)
        sec = state_anim(body)
        ok = ok and len(ev) == evn and len(sec) == alen
        strip = state_strip_events(body)
        ok = ok and strip is not None and state_with_block(strip, ev) == bytes(body) and state_events(strip) == b"" and \
            state_anim(strip) == sec
        drop = state_drop_anim(body)
        ok = ok and drop is not None and state_anim(drop) == b"" and state_events(drop) == ev and \
            state_info(drop)[0] == info[0] and _same_hp(state_info(drop)[1], info[1]) and state_info(drop)[2] == info[2]
        if not ok:
            bad += 1
            if bad < 5:
                print("mismatch at record", n, info, (x, y, z, hp, melee))
    carrier = server_state(b"\x01\x02\x03")
    ci = state_info(carrier)
    if not ci or ci[0] != (0.0, -10000.0, 0.0) or ci[1] != 100.0 or state_events(carrier) != b"\x01\x02\x03":
        bad += 1
        print("carrier mismatch", ci)
    ents = [(i % 8, 1000 + i, b) for i, b in enumerate(bodies[:2000])]
    for cap in (BUNDLE_CAP, 300, 60):
        got = []
        for item in bundle_pack(ents, cap):
            if item[0] == "bundle":
                if len(item[1]) > cap:
                    bad += 1
                got += bundle_parse(item[1])
            else:
                got.append(item[1:])
        if got != ents:
            bad += 1
            print("bundle round trip mismatch at cap", cap)
    print(f"{n} vectors, {bad} bad")
    return bad


if __name__ == "__main__":
    sys.exit(1 if _selftest(sys.argv[1]) else 0)
