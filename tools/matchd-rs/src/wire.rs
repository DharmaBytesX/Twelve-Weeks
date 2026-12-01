//! winmm session protocol (the 'T2RO' packets), as the hub sees it. Port of tools/matchd/wire.py.
//!
//! matchd is a pure hub outside the player slots: every slot 0..MAX_SLOTS-1 is a player, and the server is only the host link
//! (relay frames src 0, header senderSlot 0 on Welcome / Roster / Reject / Goodbye and on server-authored events).
//!
//! Layouts as winmm reads them: 12-byte header, State fixed part 175 bytes, event block, 8-slot roster
//! (2 + 8 x 67 bytes, protocol 42 once slots8 is applied).

pub const MAGIC: u32 = 0x4F52_3254; // 'T2RO' little endian
// Slot count N of the winmm build (tools/features/slots8.py, re/winmm-nslots.md): protocol 0x2A + (N - 8), roster 2 + N x 67.
// Default 8 (protocol 42); `--features slots9` = the 9-slot client (protocol 43): a full 4v4 plus one more player. Every slot is a player.
#[cfg(not(feature = "slots9"))]
pub const MAX_SLOTS: usize = 8;
#[cfg(feature = "slots9")]
pub const MAX_SLOTS: usize = 9;
pub const PROTO_VERSION: u16 = 0x2A + (MAX_SLOTS as u16 - 8); // 41 = 4-slot base DLL, 42 = slots8, 43 = slots 9
/// winmm's packed State (T2R_NET_STATE2, wire_s2.rs): base + 10 (52 for 8 slots).
pub const PROTO_STATE2: u16 = PROTO_VERSION + 10;
/// winmm netpack (T2R_NET_PACK, wire_s3.rs): State3 bitstream with the AnimCmd section inside it, Bundles, no msg 7: base + 30
/// (72 for 8 slots; 62 was its State2 form, never shipped).
pub const PROTO_NETPACK: u16 = PROTO_VERSION + 30;
/// The protocols the hub speaks, one per match (locked by its first accepted Hello).
pub const HUB_VERSIONS: [u16; 3] = [PROTO_VERSION, PROTO_STATE2, PROTO_NETPACK];
/// The byte the server puts in the header senderSlot of Welcome / Roster / Reject / Goodbye and in the sender of events it authors.
/// It is NOT a seat: slot 0 is a normal player too (the clients take every packet from the host link, relay src 0, whoever the sender is).
pub const SERVER_SLOT: u8 = 0;
pub const BROADCAST: u8 = 0xFF;
pub const NAME_LEN: usize = 24;
pub const LOOK_LEN: usize = 40;

// packet types
pub const HELLO: u8 = 1;
pub const WELCOME: u8 = 2;
pub const REJECT: u8 = 3;
pub const ROSTER: u8 = 4;
pub const STATE: u8 = 5;
pub const GOODBYE: u8 = 6;
pub const ANIMCMD: u8 = 7;
/// protocol 72: several State bodies for one receiver in one datagram (wire_s3::bundle_pack); hub -> client only
pub const BUNDLE: u8 = 8;
pub const REJECT_VERSION: u8 = 1;
pub const REJECT_FULL: u8 = 2;

// event types (NetEventType, winmm's dispatcher FUN_1800367c0)
pub const EV_DEATH: u8 = 4;
pub const EV_TIMER_SYNC: u8 = 6;
pub const EV_MATCH_OVER: u8 = 8;
pub const EV_RESPAWN_REQ: u8 = 11;
pub const EV_RESPAWN_GRANT: u8 = 12;
pub const EV_PING: u8 = 13;
pub const EV_SUSPICIOUS_PROCESS: u8 = 14; // NEVT_SUSPICIOUS_PROCESS (tamper report to the host)
pub const EV_DEBUGGING: u8 = 15; // NEVT_DEBUGGING (tamper report to the host)

pub const HDR_LEN: usize = 12; // magic u32, version u16, type u8, senderSlot u8, sequence u32
pub const STATE_FIXED: usize = 175; // offsetof(PlayerNetState, eventBuf)
pub const STATE_EVBYTES_OFF: usize = 173; // u16 eventBytes right before eventBuf
pub const ROSTER_ENTRY: usize = 67; // slot, active, team, name[24], look[40]
pub const ROSTER_LEN: usize = 2 + MAX_SLOTS * ROSTER_ENTRY; // 538 (0x21A) for 8 slots, 605 (0x25D) for 9

pub const HEALTH_OFF: usize = 12 + 16 + 13 + 8 + 8 + 4; // pos, rot, 13 flag bytes, weaponId, meleeAction, shotCount -> 61
/// Bytes of the fixed part that carry actions (13 flag bytes, weaponId, meleeAction, shotCount): a State whose action bytes
/// changed is forwarded at once, even above the State rate cap (a one-frame flag must not be lost).
pub const ACTION_BYTES: std::ops::Range<usize> = 28..HEALTH_OFF;
const _: () = assert!(HEALTH_OFF == 61 && 61 + 4 + 28 + 80 == STATE_EVBYTES_OFF && (ROSTER_LEN == 0x21A || ROSTER_LEN == 0x25D));

// event payload sizes
pub const TIMER_SYNC_LEN: usize = 11; // running u8, remaining f32, duration f32, lives[2] u8
pub const GRANT_LEN: usize = 10; // spawner sid u64, slot u8, team u8
pub const DEATH_LEN: usize = 11; // weapon sid u64, headshot u8, victim u8, killer u8
pub const PING_LEN: usize = 7; // sendMs u32, hostPingMs u16, reply u8

pub fn rd_u16(b: &[u8], o: usize) -> u16 {
    u16::from_le_bytes([b[o], b[o + 1]])
}
pub fn rd_u32(b: &[u8], o: usize) -> u32 {
    u32::from_le_bytes(b[o..o + 4].try_into().unwrap())
}
pub fn rd_u64(b: &[u8], o: usize) -> u64 {
    u64::from_le_bytes(b[o..o + 8].try_into().unwrap())
}
pub fn rd_f32(b: &[u8], o: usize) -> f32 {
    f32::from_le_bytes(b[o..o + 4].try_into().unwrap())
}

/// ND string id (FNV-1a 64, as HostGrantRespawn hashes the spawner name).
pub fn fnv64(s: &str) -> u64 {
    let mut h: u64 = 0xCBF2_9CE4_8422_2325;
    for &c in s.as_bytes() {
        h = (h ^ c as u64).wrapping_mul(0x100_0000_01B3);
    }
    h
}

pub fn header(ptype: u8, sender: u8, seq: u32) -> Vec<u8> {
    header_v(ptype, sender, seq, PROTO_VERSION)
}

pub fn header_v(ptype: u8, sender: u8, seq: u32, version: u16) -> Vec<u8> {
    let mut v = Vec::with_capacity(HDR_LEN + STATE_FIXED);
    v.extend_from_slice(&MAGIC.to_le_bytes());
    v.extend_from_slice(&version.to_le_bytes());
    v.push(ptype);
    v.push(sender);
    v.extend_from_slice(&seq.to_le_bytes());
    v
}

pub fn packet(ptype: u8, sender: u8, seq: u32, body: &[u8]) -> Vec<u8> {
    packet_v(ptype, sender, seq, PROTO_VERSION, body)
}

pub fn packet_v(ptype: u8, sender: u8, seq: u32, version: u16, body: &[u8]) -> Vec<u8> {
    let mut v = header_v(ptype, sender, seq, version);
    v.extend_from_slice(body);
    v
}

/// -> (version, type, sender, seq) or None.
pub fn parse_header(d: &[u8]) -> Option<(u16, u8, u8, u32)> {
    if d.len() < HDR_LEN {
        return None;
    }
    let ptype = d[6];
    if rd_u32(d, 0) != MAGIC || !(1..=8).contains(&ptype) {
        return None;
    }
    Some((rd_u16(d, 4), ptype, d[7], rd_u32(d, 8)))
}

fn cstr(b: &[u8]) -> String {
    let end = b.iter().position(|&c| c == 0).unwrap_or(b.len());
    b[..end].iter().map(|&c| c as char).collect() // latin1
}

fn latin1(s: &str, max: usize) -> Vec<u8> {
    s.chars().map(|c| if (c as u32) < 256 { c as u8 } else { b'?' }).take(max).collect()
}

/// HelloPayload: name[24], look[40] (missing tail = empty).
pub fn parse_hello(body: &[u8]) -> (String, String) {
    let mut b = [0u8; 64];
    let n = body.len().min(64);
    b[..n].copy_from_slice(&body[..n]);
    (cstr(&b[..NAME_LEN]), cstr(&b[NAME_LEN..64]))
}

/// RosterPayload. players: (slot, name, look, team); every slot 0..MAX_SLOTS-1 can hold a player, there is no server row.
pub fn build_roster(your_slot: u8, players: &[(u8, String, String, u8)]) -> Vec<u8> {
    let mut out = vec![0u8; ROSTER_LEN];
    out[0] = your_slot;
    let mut used = 0usize;
    for s in 0..MAX_SLOTS {
        let o = 2 + s * ROSTER_ENTRY;
        out[o] = s as u8;
        match players.iter().find(|p| p.0 as usize == s) {
            Some((_, name, look, team)) => {
                out[o + 1] = 1;
                out[o + 2] = *team;
                let n = latin1(name, NAME_LEN - 1);
                out[o + 3..o + 3 + n.len()].copy_from_slice(&n);
                let l = latin1(look, LOOK_LEN - 1);
                out[o + 3 + NAME_LEN..o + 3 + NAME_LEN + l.len()].copy_from_slice(&l);
                used = s + 1;
            }
            None => {
                out[o + 1] = 0;
                out[o + 2] = 0xFF;
            }
        }
    }
    out[1] = used.max(1) as u8;
    out
}

/// -> (your_slot, [(slot, active, team, name, look)])
pub fn parse_roster(body: &[u8]) -> (u8, Vec<(u8, u8, u8, String, String)>) {
    let mut out = Vec::new();
    for s in 0..MAX_SLOTS {
        let o = 2 + s * ROSTER_ENTRY;
        if o + ROSTER_ENTRY > body.len() {
            break;
        }
        out.push((
            body[o],
            body[o + 1],
            body[o + 2],
            cstr(&body[o + 3..o + 3 + NAME_LEN]),
            cstr(&body[o + 3 + NAME_LEN..o + ROSTER_ENTRY]),
        ));
    }
    (body[0], out)
}

/// Fixed-part fields the rules need: position, health. None if too short.
pub fn state_info(body: &[u8]) -> Option<([f64; 3], f64)> {
    if body.len() < STATE_FIXED {
        return None;
    }
    let p = [rd_f32(body, 0) as f64, rd_f32(body, 4) as f64, rd_f32(body, 8) as f64];
    Some((p, rd_f32(body, HEALTH_OFF) as f64))
}

/// Event block bytes of a State body (empty if absent or inconsistent: kFixedPart + eventBytes must equal the length).
pub fn state_events(body: &[u8]) -> &[u8] {
    if body.len() < STATE_FIXED {
        return &[];
    }
    let n = rd_u16(body, STATE_EVBYTES_OFF) as usize;
    if STATE_FIXED + n != body.len() {
        return &[];
    }
    &body[STATE_FIXED..]
}

/// The State fixed part with eventBytes = 0 (the player's own 175 bytes; a recipient's link block is added per recipient).
pub fn state_strip_events(body: &[u8]) -> [u8; STATE_FIXED] {
    let mut f = [0u8; STATE_FIXED];
    f.copy_from_slice(&body[..STATE_FIXED]);
    f[STATE_EVBYTES_OFF] = 0;
    f[STATE_EVBYTES_OFF + 1] = 0;
    f
}

/// A player's fixed part plus one recipient's event block: eventBytes = block length (the clients ignore a block whose size is not
/// bodyLen - 175).
pub fn state_with_block(fixed: &[u8; STATE_FIXED], blk: &[u8]) -> Vec<u8> {
    let mut v = Vec::with_capacity(STATE_FIXED + blk.len());
    v.extend_from_slice(fixed);
    v[STATE_EVBYTES_OFF..STATE_EVBYTES_OFF + 2].copy_from_slice(&(blk.len() as u16).to_le_bytes());
    v.extend_from_slice(blk);
    v
}

/// The server's own carrier State (rule 6b, a lone player): no character (far below the map, health 100), carrying the event block.
/// Sent under the header sender of a FREE slot; the dedicated-match ext drops it by this body marker and clears the active byte.
pub fn server_state(events: &[u8]) -> Vec<u8> {
    let mut f = vec![0u8; STATE_FIXED];
    f[4..8].copy_from_slice(&(-10000.0f32).to_le_bytes());
    f[24..28].copy_from_slice(&1.0f32.to_le_bytes()); // rotation w = 1
    f[HEALTH_OFF..HEALTH_OFF + 4].copy_from_slice(&100.0f32.to_le_bytes());
    f[STATE_EVBYTES_OFF..STATE_EVBYTES_OFF + 2].copy_from_slice(&(events.len() as u16).to_le_bytes());
    f.extend_from_slice(events);
    f
}

pub fn timer_sync(running: bool, remaining: f64, duration: f64, l0: u8, l1: u8) -> Vec<u8> {
    let mut v = vec![running as u8];
    v.extend_from_slice(&(remaining as f32).to_le_bytes());
    v.extend_from_slice(&(duration as f32).to_le_bytes());
    v.push(l0);
    v.push(l1);
    v
}

pub fn grant(spawner: u64, slot: u8, team: u8) -> Vec<u8> {
    let mut v = spawner.to_le_bytes().to_vec();
    v.push(slot);
    v.push(team);
    v
}

pub fn ping(ms: u32, host_ping: u16, reply: u8) -> Vec<u8> {
    let mut v = ms.to_le_bytes().to_vec();
    v.extend_from_slice(&host_ping.to_le_bytes());
    v.push(reply);
    v
}

/// The State layout of a match's protocol.
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub enum Fmt {
    /// PROTO_VERSION: the 175-byte fixed part (this file), AnimCmd as msg 7
    Full,
    /// PROTO_STATE2: packed State (wire_s2.rs), AnimCmd as msg 7
    Packed,
    /// PROTO_NETPACK: State3 bitstream + anim section (wire_s3.rs), Bundles, no msg 7
    Netpack,
}

/// One received State, parsed once.
pub struct StateParts {
    pub pos: [f64; 3],
    pub hp: f64,
    /// the fixed part with eventBytes 0: forwarded with each recipient's event block
    pub fixed: Vec<u8>,
    /// what a carrier re-sends (Netpack: without the anim section, the receiver drops the repeat anyway)
    pub carry: Vec<u8>,
    pub events: Vec<u8>,
    /// protocol 72 only: camera, aim flag, must-forward facts (thin.rs)
    pub view: Option<crate::wire_s3::View>,
    /// the held weapon id when this State carries it (None = not carried / unchanged)
    pub weapon: Option<u64>,
}

impl Fmt {
    pub fn of(version: u16) -> Option<Fmt> {
        match version {
            v if v == PROTO_VERSION => Some(Fmt::Full),
            v if v == PROTO_STATE2 => Some(Fmt::Packed),
            v if v == PROTO_NETPACK => Some(Fmt::Netpack),
            _ => None,
        }
    }

    pub fn parts(self, body: &[u8]) -> Option<StateParts> {
        match self {
            Fmt::Full => {
                let (pos, hp) = state_info(body)?;
                let fixed = state_strip_events(body).to_vec();
                let weapon = if body.len() >= 49 { Some(rd_u64(body, 41)) } else { None }; // pos 12, rot 16, 13 flag bytes -> weaponId at 41
                Some(StateParts { pos, hp, carry: fixed.clone(), fixed, events: state_events(body).to_vec(), view: None, weapon })
            }
            Fmt::Packed => {
                let (pos, hp) = crate::wire_s2::state_info(body)?;
                let fixed = crate::wire_s2::state_strip_events(body);
                Some(StateParts { pos, hp, carry: fixed.clone(), fixed, events: crate::wire_s2::state_events(body).to_vec(), view: None, weapon: None })
            }
            Fmt::Netpack => {
                let p = crate::wire_s3::parts(body)?;
                Some(StateParts { pos: p.pos, hp: p.hp, fixed: p.fixed, carry: p.carry, events: p.events, weapon: p.view.weapon, view: Some(p.view) })
            }
        }
    }

    pub fn with_block(self, fixed: &[u8], blk: &[u8]) -> Vec<u8> {
        match self {
            Fmt::Full => {
                let mut f = [0u8; STATE_FIXED];
                f.copy_from_slice(&fixed[..STATE_FIXED]);
                state_with_block(&f, blk)
            }
            Fmt::Packed => crate::wire_s2::state_with_block(fixed, blk),
            Fmt::Netpack => crate::wire_s3::state_with_block(fixed, blk),
        }
    }

    pub fn server_state(self, events: &[u8]) -> Vec<u8> {
        match self {
            Fmt::Full => server_state(events),
            Fmt::Packed => crate::wire_s2::server_state(events),
            Fmt::Netpack => crate::wire_s3::server_state(events),
        }
    }
}
