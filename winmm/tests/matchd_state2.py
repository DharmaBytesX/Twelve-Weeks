"""Packed State (protocol 52, winmm T2R_NET_STATE2, src/net/protocol/net-state2.hpp) as the matchd hub needs it.

Drop-in counterparts of matchd/wire.py state_info / state_events / state_strip_events / state_with_block / server_state
for the packed layout. Body: u16 eventBytes, u16 mask, f32 health, pos (mask bit 0: 3 x f32, else 3 x i24 mm), rot,
flags, ... ; the event block is the body's tail (eventBytes long). Every field is absolute: the hub may store and
forward any packet as it is.

Protocol 62 (winmm T2R_NET_PACK) adds mask bit 15 (A): after the spine, the frame's AnimCmd section (anim-codec2.hpp)
as u8 len (< 128) or u8 0x80 | len & 0x7F, u8 len >> 7, then len bytes. It belongs to the fixed part: stripping the
events keeps it. Forward every frame (never thin one sender's stream: a delta needs its keyframe); a carrier that
re-sends a stored fixed part should drop the section (state_drop_anim), the receiver gates it by sequence anyway.

Self test against the C++ encoder: python matchd_state2.py <vectors file from state2_test.exe --vectors>
"""
import struct
import sys

PROTO_VERSION_STATE2 = 52        # 42 + 10 (8 slots)
PROTO_VERSION_NETPACK = 62       # 42 + 20 (8 slots): State2 + the anim section, no msg 7
HEAD = 8                         # eventBytes, mask, health
P_RAW, R_RAW, R_ZERO, F_RAW = 1, 2, 4, 8
W, M, MEQW, C, C_RAW, S_RAW, S0 = 0x10, 0x20, 0x40, 0x80, 0x100, 0x200, 0x400
A = 0x8000                       # protocol 62: AnimCmd section present
KNOWN = 0xFFFF                   # 62; a 52 hub would refuse bit 15 (0x7FFF)
INMELEE_FLAG = 7                 # isAiming.. inMelee is the 8th flag byte / bit 7 of the packed flags


def _split(body):
    """-> (eventBytes, fixed length) or None if inconsistent."""
    if len(body) < HEAD:
        return None
    n = struct.unpack_from("<H", body, 0)[0]
    if HEAD + n > len(body):
        return None
    return n, len(body) - n


def state_info(body):
    """Fixed-part fields the rules need: position, health, inMelee. None if malformed."""
    sp = _split(body)
    if sp is None:
        return None
    _, flen = sp
    mask, hp = struct.unpack_from("<Hf", body, 2)
    if mask & ~KNOWN:
        return None
    o = HEAD
    if mask & P_RAW:
        if o + 12 > flen:
            return None
        x, y, z = struct.unpack_from("<3f", body, o)
        o += 12
    else:
        if o + 9 > flen:
            return None
        v = []
        for k in range(3):
            u = body[o] | body[o + 1] << 8 | body[o + 2] << 16
            if u & 0x800000:
                u -= 1 << 24
            v.append(u / 1000.0)
            o += 3
        x, y, z = v
    o += 0 if mask & R_ZERO else 16 if mask & R_RAW else 5
    if mask & F_RAW:
        if o + 13 > flen:
            return None
        melee = body[o + INMELEE_FLAG]
    else:
        if o + 3 > flen:
            return None
        melee = (struct.unpack_from("<H", body, o)[0] >> INMELEE_FLAG) & 1
    return (x, y, z), hp, melee


def _anim_span(body):
    """-> (start, end) of the length + section inside the fixed part ((flen, flen) when there is none), None if malformed."""
    sp = _split(body)
    if sp is None:
        return None
    _, flen = sp
    mask = struct.unpack_from("<H", body, 2)[0]
    if mask & ~KNOWN:
        return None
    o = HEAD + (12 if mask & P_RAW else 9)
    o += 0 if mask & R_ZERO else 16 if mask & R_RAW else 5
    o += 13 if mask & F_RAW else 3
    o += 4                                              # shotCount
    o += 8 if mask & W else 0
    o += 8 if mask & M else 0
    if mask & C:
        o += 28 if mask & C_RAW else 11
    if mask & S_RAW:
        o += 80
    else:
        o += 5 * sum(1 for k in range(5) if mask & (S0 << k))
    if not mask & A:
        return (o, o) if o == flen else None
    if o + 1 > flen:
        return None
    ln, hdr = body[o], 1
    if ln & 0x80:
        if o + 2 > flen:
            return None
        ln, hdr = (ln & 0x7F) | body[o + 1] << 7, 2
    if ln == 0 or o + hdr + ln != flen:
        return None
    return o, flen


def state_anim(body):
    """The AnimCmd section bytes (b"" when none)."""
    sp = _anim_span(body)
    if not sp or sp[0] == sp[1]:
        return b""
    o, e = sp
    return bytes(body[o + (2 if body[o] & 0x80 else 1):e])


def state_drop_anim(body):
    """The body without its AnimCmd section (mask bit 15 cleared); unchanged if it has none or is malformed."""
    sp = _anim_span(body)
    if not sp or sp[0] == sp[1]:
        return bytes(body)
    o, e = sp
    out = bytearray(body[:o]) + body[e:]
    struct.pack_into("<H", out, 2, struct.unpack_from("<H", out, 2)[0] & ~A)
    return bytes(out)


def state_events(body):
    sp = _split(body)
    if sp is None:
        return b""
    n, flen = sp
    return bytes(body[flen:]) if n else b""


def state_strip_events(body):
    sp = _split(body)
    if sp is None:
        return b""
    _, flen = sp
    fixed = bytearray(body[:flen])
    struct.pack_into("<H", fixed, 0, 0)
    return bytes(fixed)


def state_with_block(fixed, block):
    if not block or block == b"\0\0":
        return bytes(fixed)
    out = bytearray(fixed)
    struct.pack_into("<H", out, 0, len(block))
    return bytes(out) + block


def server_state(events):
    """The carrier State of a lone player: no character (far below the map, raw position), unit rotation, health 100."""
    out = bytearray()
    out += struct.pack("<HHf", len(events), P_RAW | R_RAW, 100.0)
    out += struct.pack("<3f", 0.0, -10000.0, 0.0)
    out += struct.pack("<4f", 0.0, 0.0, 0.0, 1.0)
    out += struct.pack("<HB", 0, 0)        # flags, weaponIk
    out += struct.pack("<I", 0)            # shotCount
    return bytes(out) + events


def _selftest(path):
    data = open(path, "rb").read()
    o = n = bad = 0
    while o < len(data):
        ln = struct.unpack_from("<I", data, o)[0]
        o += 4
        body = data[o:o + ln]
        o += ln
        x, y, z, hp = struct.unpack_from("<4f", data, o)
        melee = data[o + 16]
        o += 17
        n += 1
        info = state_info(body)
        ok = info is not None
        if ok:
            (px, py, pz), php, pm = info
            ok = all(abs(a - b) < 0.0015 for a, b in ((px, x), (py, y), (pz, z))) and \
                (struct.pack("<f", php) == struct.pack("<f", hp)) and pm == melee
        ev = state_events(body)
        strip = state_strip_events(body)
        ok = ok and state_with_block(strip, ev) == bytes(body) and state_events(strip) == b""
        # the field walk lands exactly on the fixed part's end; with a section spliced in (protocol 62 form) every
        # helper still holds and state_drop_anim gives the original back
        ok = ok and _anim_span(body) is not None and state_anim(body) == b""
        for sec in (b"\x05" * 3, bytes(range(200))):
            if not ok:
                break
            flen = len(body) - len(ev)
            hdr = bytes([len(sec)]) if len(sec) < 128 else bytes([0x80 | len(sec) & 0x7F, len(sec) >> 7])
            pk = bytearray(body[:flen]) + hdr + sec + body[flen:]
            struct.pack_into("<H", pk, 2, struct.unpack_from("<H", pk, 2)[0] | A)
            pk = bytes(pk)
            pi = state_info(pk)
            ok = pi is not None and pi[0] == info[0] and pi[2] == info[2] and struct.pack("<f", pi[1]) == struct.pack("<f", info[1]) and state_anim(pk) == sec and state_drop_anim(pk) == bytes(body) and \
                state_events(pk) == ev and state_anim(state_strip_events(pk)) == sec
        if not ok:
            bad += 1
            if bad < 5:
                print("mismatch at record", n, info, (x, y, z, hp, melee))
    carrier = server_state(b"\x01\x02\x03")
    ci = state_info(carrier)
    if not ci or ci[0] != (0.0, -10000.0, 0.0) or ci[1] != 100.0 or state_events(carrier) != b"\x01\x02\x03":
        bad += 1
        print("carrier mismatch", ci)
    print(f"{n} vectors, {bad} bad")
    return bad


if __name__ == "__main__":
    sys.exit(1 if _selftest(sys.argv[1]) else 0)
