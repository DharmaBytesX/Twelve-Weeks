//! Protocol 72 State (winmm T2R_NET_PACK, src/net/protocol/net-state3.hpp) as the hub needs it, and the Bundle (msg 8).
//! Port of tools/matchd/wire_s3.py (= winmm-source winmm/tests/matchd_state3.py + state_parts).
//!
//! Body: eventBytes (u8 < 128 | u8 0x80 + low 7 bits, u8 >> 7), then a bitstream (MSB first, zero-padded to a byte):
//! A, health, pos, rot, flags, shots, weapon, melee, cam, spine; then (A set) the AnimCmd section as length (same form) +
//! bytes; then the event block (eventBytes long). Every packet carries pos / health / flags in full, so the hub reads any
//! packet on its own. Weapon and melee may be "same" (the receiver's copy); the hub never needs them.
//!
//! Frames go as they came (events swapped for the recipient's block). Since a receiver may get a far / unseen sender's
//! stream at a lower rate (thin.rs): anim deltas are encoded against the keyframe, not the previous frame, so a delta can be
//! skipped; a keyframe never is. A carrier that re-sends a stored fixed part drops the anim section (`State3::carry`).
//!
//! Bundle: entries [u8 slot][u32 seq LE][len, 1-2 B][State body] to the payload's end; header senderSlot = the hub's
//! (SERVER_SLOT), sequence = entry count. The client handles each entry exactly like a msg 5 with that slot and seq.

/// UDP payload limit (1500 MTU, no fragmentation) minus the relay framing (7 B) and the game header (12 B).
pub const BUNDLE_CAP: usize = 1472 - 7 - 12;
const MAX_ANIM: usize = 2880;
const MAX_EVENTS: usize = 1024;

/// -> (value, next offset) of the 1-2 byte length form, None when it runs past `end`.
pub fn get_len(b: &[u8], o: usize, end: usize) -> Option<(usize, usize)> {
    if o >= end {
        return None;
    }
    let n = b[o] as usize;
    if n & 0x80 == 0 {
        return Some((n, o + 1));
    }
    if o + 1 >= end {
        return None;
    }
    Some(((n & 0x7F) | (b[o + 1] as usize) << 7, o + 2))
}

pub fn put_len(out: &mut Vec<u8>, n: usize) {
    if n < 128 {
        out.push(n as u8);
    } else {
        out.push(0x80 | (n & 0x7F) as u8);
        out.push((n >> 7) as u8);
    }
}

/// MSB-first bit reader over b[start..end].
struct Bits<'a> {
    b: &'a [u8],
    bit: usize,
    end: usize,
}

impl<'a> Bits<'a> {
    fn new(b: &'a [u8], start: usize, end: usize) -> Self {
        Bits { b, bit: start * 8, end: end * 8 }
    }
    fn get(&mut self, n: usize) -> Option<u64> {
        if self.bit + n > self.end {
            return None;
        }
        let mut v = 0u64;
        let mut left = n;
        while left > 0 {
            let byte = self.b[self.bit >> 3] as u64;
            let off = self.bit & 7;
            let take = (8 - off).min(left);
            let chunk = (byte >> (8 - off - take)) & ((1u64 << take) - 1);
            v = if take == 64 { chunk } else { (v << take) | chunk };
            self.bit += take;
            left -= take;
        }
        Some(v)
    }
    fn skip(&mut self, n: usize) -> Option<()> {
        if self.bit + n > self.end {
            return None;
        }
        self.bit += n;
        Some(())
    }
    fn sgn(&mut self, n: usize) -> Option<i64> {
        let v = self.get(n)? as i64;
        Some(if v & (1 << (n - 1)) != 0 { v - (1 << n) } else { v })
    }
    fn f32(&mut self) -> Option<f32> {
        Some(f32::from_bits(self.get(32)? as u32))
    }
    fn byte_end(&self) -> usize {
        (self.bit + 7) >> 3
    }
}

/// MSB-first bit writer.
pub struct BitW {
    out: Vec<u8>,
    bit: usize,
}

impl Default for BitW {
    fn default() -> Self {
        Self::new()
    }
}

impl BitW {
    pub fn new() -> Self {
        BitW { out: Vec::new(), bit: 0 }
    }
    pub fn put(&mut self, v: u64, n: usize) {
        for i in (0..n).rev() {
            if self.bit & 7 == 0 {
                self.out.push(0);
            }
            if (v >> i) & 1 != 0 {
                let last = self.out.len() - 1;
                self.out[last] |= 0x80 >> (self.bit & 7);
            }
            self.bit += 1;
        }
    }
    pub fn f32(&mut self, f: f32) {
        self.put(f.to_bits() as u64, 32);
    }
    pub fn bytes(self) -> Vec<u8> {
        self.out
    }
}

/// The layout of one received body.
#[derive(Clone, Debug)]
pub struct Parsed {
    pub ev: usize,        // eventBytes
    pub head: usize,      // length of the eventBytes field (1 or 2)
    pub fixed_end: usize, // end of the fixed part (= start of the event block)
    pub bits_end: usize,  // end of the bitstream
    pub a_off: usize,     // anim section start (0 when none)
    pub a_len: usize,
    pub pos: [f64; 3],
    pub hp: f64,
    pub inmelee: u8,
    /// what the hub's per-receiver rate (thin.rs) reads: the camera, the aim flag, and the frames that must never be skipped
    pub view: View,
}

/// One State's view and must-forward facts (protocol 72 only).
#[derive(Clone, Copy, Debug, Default)]
pub struct View {
    /// camera position (m) and rotation quaternion (x, y, z, w); None when the State carries no camera (all zero)
    pub cam: Option<([f64; 3], [f64; 4])>,
    /// isAiming (flag byte 0)
    pub aiming: bool,
    /// the 11 bool flags + aimSideLeft (bits 0..11); raw flags = their nonzero bytes
    pub flags: u32,
    /// weapon or melee id sent in full (a change, or the kSlowWindow refresh the receiver's "same" rule needs)
    pub slow_full: bool,
    /// weapon or melee id sent as "same as before" (mode 1): this frame needs the receiver's earlier slow value (replay.rs waits
    /// for a frame without it after a seek)
    pub slow_same: bool,
    /// a shot count is carried
    pub shots: bool,
    /// the anim section is a keyframe (K or raw K): the deltas after it are encoded against it
    pub anim_key: bool,
}

/// Parse a State3 body; None if malformed (the same rules as the C++ Unpack: anything else is dropped, never relayed).
pub fn parse(body: &[u8]) -> Option<Parsed> {
    let (ev, head) = get_len(body, 0, body.len())?;
    if ev > MAX_EVENTS || head + ev > body.len() {
        return None;
    }
    let fixed_end = body.len() - ev;
    let mut bs = Bits::new(body, head, fixed_end);
    let has_a = bs.get(1)? != 0;
    let hp = if bs.get(1)? != 0 { bs.get(8)? as f64 } else { bs.f32()? as f64 };
    let pm = bs.get(2)?;
    let pos = match pm {
        3 => return None,
        2 => [bs.f32()? as f64, bs.f32()? as f64, bs.f32()? as f64],
        _ => {
            let nb = if pm == 0 { 20 } else { 24 };
            let mut p = [0f64; 3];
            for v in p.iter_mut() {
                *v = ((bs.sgn(nb)? as f64) / 1000.0) as f32 as f64;
            }
            p
        }
    };
    let rm = bs.get(2)? as usize;
    bs.skip([0, 17, 40, 128][rm])?;
    let mut view = View::default();
    let inmelee;
    if bs.get(1)? != 0 {
        let mut fl = [0u8; 13];
        for f in fl.iter_mut() {
            *f = bs.get(8)? as u8;
        }
        inmelee = fl[7];
        view.aiming = fl[0] != 0;
        view.flags = (0..12).filter(|&i| fl[i] != 0).fold(0u32, |a, i| a | 1 << i);
    } else {
        let bits = bs.get(12)?;
        inmelee = ((bits >> 7) & 1) as u8;
        view.aiming = bits & 1 != 0;
        view.flags = bits as u32;
        if bs.get(1)? != 0 {
            bs.skip(1)?;
        } else {
            bs.skip(8)?;
        }
    }
    if bs.get(1)? != 0 {
        let n = bs.get(5)? as usize + 1;
        bs.skip(n)?;
        view.shots = true;
    }
    match bs.get(2)? {
        3 => return None,
        2 => {
            bs.skip(64)?;
            view.slow_full = true;
        }
        1 => view.slow_same = true,
        _ => {}
    }
    match bs.get(2)? {
        2 => {
            bs.skip(64)?;
            view.slow_full = true;
        }
        1 => view.slow_same = true,
        _ => {}
    }
    match bs.get(2)? {
        1 => {
            let w = if bs.get(1)? != 0 { 13 } else { 16 };
            let mut c = [0f64; 3];
            for (i, v) in c.iter_mut().enumerate() {
                *v = pos[i] + bs.sgn(w)? as f64 / 1000.0; // (pos is the mm-quantized base the sender measured from)
            }
            view.cam = Some((c, quat_unpack(bs.get(40)?)));
        }
        2 => {
            let mut v = [0f64; 7];
            for x in v.iter_mut() {
                *x = bs.f32()? as f64;
            }
            view.cam = Some(([v[0], v[1], v[2]], [v[3], v[4], v[5], v[6]]));
        }
        3 => return None,
        _ => {}
    }
    if bs.get(1)? != 0 {
        bs.skip(20 * 32)?;
    } else {
        for _ in 0..5 {
            if bs.get(1)? != 0 {
                let w = if bs.get(1)? != 0 { 40 } else { 31 };
                bs.skip(w)?;
            }
        }
    }
    let bits_end = bs.byte_end();
    let (mut a_off, mut a_len, mut n) = (0, 0, bits_end);
    if has_a {
        let (l, o) = get_len(body, bits_end, fixed_end)?;
        if l == 0 || l > MAX_ANIM || o + l > fixed_end {
            return None;
        }
        a_off = o;
        a_len = l;
        n = o + l;
        view.anim_key = matches!(body[o] & 3, 1 | 3); // anim-codec2 b0 [1:0] kind: 1 = K, 2 = D, 3 = raw K
    }
    if n != fixed_end {
        return None;
    }
    Some(Parsed { ev, head, fixed_end, bits_end, a_off, a_len, pos, hp, inmelee, view })
}

/// net-state2.hpp QuatUnpack (q40): [1:0] largest component, [2] its sign, then the other three as 12-bit values in +-1/sqrt(2)
pub fn quat_unpack(b: u64) -> [f64; 4] {
    const LIM: f64 = std::f64::consts::FRAC_1_SQRT_2;
    let big = (b & 3) as usize;
    let neg = b & 4 != 0;
    let mut r = [0f64; 4];
    let mut sum = 0.0;
    let mut sh = 3;
    for (i, v) in r.iter_mut().enumerate() {
        if i == big {
            continue;
        }
        let qi = ((b >> sh) & 0xFFF) as f64;
        *v = qi / 4095.0 * (2.0 * LIM) - LIM;
        sum += *v * *v;
        sh += 12;
    }
    r[big] = if sum < 1.0 { (1.0 - sum).sqrt() } else { 0.0 };
    if neg {
        for v in r.iter_mut() {
            *v = -*v;
        }
    }
    r
}

/// Everything the hub needs from one received State, in one parse.
pub struct Parts {
    pub pos: [f64; 3],
    pub hp: f64,
    /// the fixed part with eventBytes 0 (the anim section stays): what is forwarded with each recipient's block
    pub fixed: Vec<u8>,
    /// the fixed part without the anim section (the A bit cleared): what a carrier re-sends
    pub carry: Vec<u8>,
    /// the event block (empty when none)
    pub events: Vec<u8>,
    pub view: View,
}

pub fn parts(body: &[u8]) -> Option<Parts> {
    let p = parse(body)?;
    let mut fixed = Vec::with_capacity(1 + p.fixed_end - p.head);
    fixed.push(0);
    fixed.extend_from_slice(&body[p.head..p.fixed_end]);
    let carry = if p.a_len > 0 {
        let cut = p.bits_end - p.head + 1; // offset of the section length inside `fixed`
        let mut c = fixed[..cut].to_vec();
        c[1] &= 0x7F; // A is the bitstream's first bit
        c
    } else {
        fixed.clone()
    };
    let events = if p.ev > 0 { body[p.fixed_end..].to_vec() } else { Vec::new() };
    Some(Parts { pos: p.pos, hp: p.hp, fixed, carry, events, view: p.view })
}

/// -> (position, health), None if malformed.
pub fn state_info(body: &[u8]) -> Option<([f64; 3], f64)> {
    parse(body).map(|p| (p.pos, p.hp))
}

/// The AnimCmd section (empty if none or malformed).
pub fn state_anim(body: &[u8]) -> &[u8] {
    match parse(body) {
        Some(p) if p.a_len > 0 => &body[p.a_off..p.a_off + p.a_len],
        _ => &[],
    }
}

/// The event block (empty if none or malformed).
pub fn state_events(body: &[u8]) -> &[u8] {
    match parse(body) {
        Some(p) if p.ev > 0 => &body[p.fixed_end..],
        _ => &[],
    }
}

/// A fixed part (eventBytes 0, from `parts`) with one recipient's event block appended.
pub fn state_with_block(fixed: &[u8], blk: &[u8]) -> Vec<u8> {
    if blk.is_empty() || blk == [0, 0] {
        return fixed.to_vec();
    }
    let mut v = Vec::with_capacity(fixed.len() + 1 + blk.len());
    put_len(&mut v, blk.len());
    v.extend_from_slice(&fixed[1..]);
    v.extend_from_slice(blk);
    v
}

/// The carrier State of a lone player: no character (far below the map, raw position), unit rotation, health 100.
pub fn server_state(events: &[u8]) -> Vec<u8> {
    let mut w = BitW::new();
    w.put(0, 1); // no anim section
    w.put(1, 1);
    w.put(100, 8); // health 100
    w.put(2, 2);
    w.f32(0.0);
    w.f32(-10000.0);
    w.f32(0.0);
    w.put(3, 2);
    w.f32(0.0);
    w.f32(0.0);
    w.f32(0.0);
    w.f32(1.0);
    w.put(0, 1);
    w.put(0, 12);
    w.put(1, 1);
    w.put(0, 1); // flags all 0, weaponIk 0
    w.put(0, 1); // shotCount 0
    w.put(0, 2);
    w.put(0, 2); // weapon 0, melee 0
    w.put(0, 2); // cam zero
    w.put(0, 1);
    w.put(0, 5); // spine compact, all five absent
    let mut out = Vec::new();
    put_len(&mut out, events.len());
    out.extend_from_slice(&w.bytes());
    out.extend_from_slice(events);
    out
}

// ---------------------------------------------------------------- Bundle (msg 8)

/// One send of `bundle_pack`: a Bundle payload with its entry count, or a State sent on its own.
#[derive(Clone, Debug, PartialEq)]
pub enum Out {
    Bundle(Vec<u8>, u32),
    State(u8, u32, Vec<u8>),
}

fn entry(out: &mut Vec<u8>, slot: u8, seq: u32, body: &[u8]) {
    out.push(slot);
    out.extend_from_slice(&seq.to_le_bytes());
    put_len(out, body.len());
    out.extend_from_slice(body);
}

fn entry_len(body: &[u8]) -> usize {
    5 + if body.len() < 128 { 1 } else { 2 } + body.len()
}

/// entries: (slot, seq, body) for one receiver, in send order. A lone entry of a flush goes as a plain State (single_plain),
/// a body too big for any Bundle goes plain after a flush, so the order holds.
pub fn bundle_pack(entries: Vec<(u8, u32, Vec<u8>)>, cap: usize, single_plain: bool) -> Vec<Out> {
    let mut out = Vec::new();
    let mut cur: Vec<u8> = Vec::new();
    let mut cnt = 0u32;
    let mut first: Option<(u8, u32, Vec<u8>)> = None;
    let flush = |out: &mut Vec<Out>, cur: &mut Vec<u8>, cnt: &mut u32, first: &mut Option<(u8, u32, Vec<u8>)>| {
        if *cnt == 1 && single_plain {
            let (s, q, b) = first.take().unwrap();
            out.push(Out::State(s, q, b));
        } else if *cnt > 0 {
            out.push(Out::Bundle(std::mem::take(cur), *cnt));
        }
        cur.clear();
        *cnt = 0;
        *first = None;
    };
    for (slot, seq, body) in entries {
        let el = entry_len(&body);
        if el > cap {
            flush(&mut out, &mut cur, &mut cnt, &mut first);
            out.push(Out::State(slot, seq, body));
            continue;
        }
        if cur.len() + el > cap {
            flush(&mut out, &mut cur, &mut cnt, &mut first);
        }
        entry(&mut cur, slot, seq, &body);
        if cnt == 0 {
            first = Some((slot, seq, body));
        }
        cnt += 1;
    }
    flush(&mut out, &mut cur, &mut cnt, &mut first);
    out
}

/// -> (slot, seq, body) per entry; a malformed tail ends the list (the entries before it stand, as on the client).
pub fn bundle_parse(payload: &[u8]) -> Vec<(u8, u32, Vec<u8>)> {
    let (mut out, mut o, n) = (Vec::new(), 0usize, payload.len());
    while n - o >= 6 {
        let slot = payload[o];
        let seq = u32::from_le_bytes(payload[o + 1..o + 5].try_into().unwrap());
        o += 5;
        let Some((ln, o2)) = get_len(payload, o, n) else { break };
        if ln > n - o2 {
            break;
        }
        out.push((slot, seq, payload[o2..o2 + ln].to_vec()));
        o = o2 + ln;
    }
    out
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn bits_roundtrip() {
        let mut w = BitW::new();
        w.put(1, 1);
        w.put(0x1ABCD, 17);
        w.put(0xDEADBEEFCAFEF00D, 64);
        w.put(5, 3);
        let b = w.bytes();
        let mut r = Bits::new(&b, 0, b.len());
        assert_eq!(r.get(1), Some(1));
        assert_eq!(r.get(17), Some(0x1ABCD));
        assert_eq!(r.get(64), Some(0xDEADBEEFCAFEF00D));
        assert_eq!(r.get(3), Some(5));
    }

    #[test]
    fn carrier_parses() {
        let c = server_state(&[1, 2, 3]);
        let p = parts(&c).unwrap();
        assert_eq!(p.pos, [0.0, -10000.0, 0.0]);
        assert_eq!(p.hp, 100.0);
        assert_eq!(p.events, vec![1, 2, 3]);
        assert_eq!(state_with_block(&p.fixed, &p.events), c);
    }

    #[test]
    fn bundle_roundtrip() {
        let ents: Vec<(u8, u32, Vec<u8>)> = (0..300u32).map(|i| ((i % 8) as u8, 1000 + i, vec![i as u8; (i as usize * 7) % 300])).collect();
        for cap in [BUNDLE_CAP, 300, 60] {
            let mut got = Vec::new();
            for it in bundle_pack(ents.clone(), cap, true) {
                match it {
                    Out::Bundle(p, n) => {
                        assert!(p.len() <= cap);
                        let e = bundle_parse(&p);
                        assert_eq!(e.len() as u32, n);
                        got.extend(e);
                    }
                    Out::State(s, q, b) => got.push((s, q, b)),
                }
            }
            assert_eq!(got, ents, "cap {}", cap);
        }
    }
}
