"""winmm session protocol (the 'T2RO' packets), as the host sees it.

Layouts as winmm reads them: 12-byte header, State fixed part 175 bytes, event block, 8-slot roster
(2 + 8 x 67 bytes, protocol 42 once slots8 is applied).
"""
import struct

MAGIC = 0x4F523254            # 'T2RO' little endian
PROTO_VERSION = 42            # 41 = 4-slot base DLL, 42 = slots8
MAX_SLOTS = 8
SERVER_SLOT = 0
BROADCAST = 0xFF
NAME_LEN = 24
LOOK_LEN = 40

# packet types
HELLO, WELCOME, REJECT, ROSTER, STATE, GOODBYE, ANIMCMD = 1, 2, 3, 4, 5, 6, 7
REJECT_VERSION, REJECT_FULL = 1, 2

# event types (NetEventType, verified in winmm's dispatcher FUN_1800367c0: 19 cases 0..0x12)
EV_OPEN_DOOR, EV_CHAT, EV_THROW, EV_DAMAGE, EV_DEATH, EV_MELEE = 0, 1, 2, 3, 4, 5
EV_TIMER_SYNC, EV_FIRE, EV_MATCH_OVER, EV_MARK, EV_VOX = 6, 7, 8, 9, 10
EV_RESPAWN_REQ, EV_RESPAWN_GRANT, EV_PING, EV_SUSPICIOUS, EV_DEBUGGING = 11, 12, 13, 14, 15
EV_EXECUTION, EV_EXEC_REQ, EV_EXEC_REPLY = 16, 17, 18

HDR = struct.Struct("<IHBBI")             # magic, version, type, senderSlot, sequence
HDR_LEN = HDR.size                        # 12
STATE_FIXED = 175                         # offsetof(PlayerNetState, eventBuf) (cmp r15, 0xaf at 0x18005b846)
STATE_EVBYTES_OFF = 173                   # u16 eventBytes right before eventBuf
STATE_MAX_EVENTS = 1024
ROSTER_ENTRY = struct.Struct("<BBB24s40s")   # slot, active, team, name, look = 67 bytes
ROSTER_LEN = 2 + MAX_SLOTS * ROSTER_ENTRY.size   # 538 (0x21A)
assert ROSTER_LEN == 0x21A

# PlayerNetState fixed part (offsets in the 175-byte block)
_POS = struct.Struct("<3f")               # +0
_HEALTH_OFF = 12 + 16 + 13 + 8 + 8 + 4    # pos, rot, 13 flag bytes, weaponId, meleeAction, shotCount -> 61
_INMELEE_OFF = 28 + 7                     # isAiming.. inMelee is the 8th flag byte
assert _HEALTH_OFF == 61 and 61 + 4 + 28 + 80 == STATE_EVBYTES_OFF

# event payloads
TIMER_SYNC = struct.Struct("<BffBB")     # running, remaining, duration, lives[2]   (11 B)
GRANT = struct.Struct("<QBB")            # spawner sid, slot, team (team byte = team == 1)   (10 B)
DEATH = struct.Struct("<QBBB")           # weapon sid, headshot, victim, killer   (11 B)
PING = struct.Struct("<IHB")             # sendMs, hostPingMs, reply   (7 B)
VOX = struct.Struct("<BQ")               # speaker slot, line sid   (9 B)


def fnv64(s):
    """ND string id (FNV-1a 64, as HostGrantRespawn hashes the spawner name at 0x18003356e)."""
    h = 0xCBF29CE484222325
    for c in s.encode():
        h = ((h ^ c) * 0x100000001B3) & 0xFFFFFFFFFFFFFFFF
    return h


def header(ptype, sender, seq, version=PROTO_VERSION):
    return HDR.pack(MAGIC, version, ptype, sender, seq & 0xFFFFFFFF)


def parse_header(data):
    """-> (version, type, sender, seq) or None."""
    if len(data) < HDR_LEN:
        return None
    magic, ver, ptype, sender, seq = HDR.unpack_from(data, 0)
    if magic != MAGIC or not 1 <= ptype <= 7:
        return None
    return ver, ptype, sender, seq


def parse_hello(body):
    """HelloPayload: name[24], look[40] (missing tail = empty)."""
    b = bytes(body[:64]).ljust(64, b"\0")
    return _cstr(b[:NAME_LEN]), _cstr(b[NAME_LEN:64])


def _cstr(b):
    return b.split(b"\0", 1)[0].decode("latin1", "replace")


def build_roster(your_slot, players):
    """RosterPayload. players: {slot: (name, look, team)}; slot 0 (the server) is always inactive."""
    out = bytearray(ROSTER_LEN)
    out[0] = your_slot & 0xFF
    used = 0
    for s in range(MAX_SLOTS):
        if s in players and s != SERVER_SLOT:
            name, look, team = players[s]
            ROSTER_ENTRY.pack_into(out, 2 + s * ROSTER_ENTRY.size, s, 1, team & 0xFF,
                                   name.encode("latin1", "replace")[:NAME_LEN - 1], look.encode("latin1", "replace")[:LOOK_LEN - 1])
            used = s + 1
        else:
            ROSTER_ENTRY.pack_into(out, 2 + s * ROSTER_ENTRY.size, s, 0, 0xFF, b"", b"")
    out[1] = max(used, 1)
    return bytes(out)


def parse_roster(body):
    """-> (your_slot, {slot: (active, team, name, look)})"""
    your = body[0]
    out = {}
    for s in range(MAX_SLOTS):
        o = 2 + s * ROSTER_ENTRY.size
        if o + ROSTER_ENTRY.size > len(body):
            break
        slot, active, team, name, look = ROSTER_ENTRY.unpack_from(body, o)
        out[slot] = (active, team, _cstr(name), _cstr(look))
    return your, out


def state_info(body):
    """Fixed-part fields the rules need: position, health, inMelee. None if too short."""
    if len(body) < STATE_FIXED:
        return None
    x, y, z = _POS.unpack_from(body, 0)
    hp = struct.unpack_from("<f", body, _HEALTH_OFF)[0]
    return (x, y, z), hp, body[_INMELEE_OFF]


def state_events(body):
    """Event block bytes of a State body ('' if absent or inconsistent, as winmm: kFixedPart + eventBytes must equal the length)."""
    if len(body) < STATE_FIXED:
        return b""
    n = struct.unpack_from("<H", body, STATE_EVBYTES_OFF)[0]
    if STATE_FIXED + n != len(body):
        return b""
    return bytes(body[STATE_FIXED:])


def state_strip_events(body):
    """The State fixed part with eventBytes = 0 (what the host forwards to the other peers)."""
    fixed = bytearray(body[:STATE_FIXED])
    struct.pack_into("<H", fixed, STATE_EVBYTES_OFF, 0)
    return bytes(fixed)


def server_state(events):
    """slot 0's own State: no character (far below the map, health 100), carrying the event block."""
    fixed = bytearray(STATE_FIXED)
    _POS.pack_into(fixed, 0, 0.0, -10000.0, 0.0)
    struct.pack_into("<f", fixed, 12 + 12, 1.0)            # rotation w = 1
    struct.pack_into("<f", fixed, _HEALTH_OFF, 100.0)
    struct.pack_into("<H", fixed, STATE_EVBYTES_OFF, len(events))
    return bytes(fixed) + events
