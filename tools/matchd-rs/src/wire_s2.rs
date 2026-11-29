//! Protocol 52 packed State (winmm T2R_NET_STATE2, src/net/protocol/net-state2.hpp) as the hub needs it. Port of
//! tools/matchd/wire_s2.py: the counterparts of wire.rs state_info / state_events / state_strip_events / state_with_block /
//! server_state for the packed layout.
//!
//! Body: u16 eventBytes, u16 mask, f32 health, pos (mask bit 0: 3 x f32, else 3 x i24 mm), rot, flags, ...; the event block is
//! the body's tail (eventBytes long). Every field is absolute: the hub may store and forward any packet as it is.

const HEAD: usize = 8; // eventBytes, mask, health
const P_RAW: u16 = 1;
const R_RAW: u16 = 2;
const R_ZERO: u16 = 4;
const F_RAW: u16 = 8;
const KNOWN: u16 = 0xFFFF;

fn rd16(b: &[u8], o: usize) -> u16 {
    u16::from_le_bytes([b[o], b[o + 1]])
}

/// -> (eventBytes, fixed length), None if inconsistent.
fn split(body: &[u8]) -> Option<(usize, usize)> {
    if body.len() < HEAD {
        return None;
    }
    let n = rd16(body, 0) as usize;
    if HEAD + n > body.len() {
        return None;
    }
    Some((n, body.len() - n))
}

/// -> (position, health), None if malformed.
pub fn state_info(body: &[u8]) -> Option<([f64; 3], f64)> {
    let (_, flen) = split(body)?;
    let mask = rd16(body, 2);
    let hp = f32::from_le_bytes(body[4..8].try_into().unwrap()) as f64;
    if mask & !KNOWN != 0 {
        return None;
    }
    let mut o = HEAD;
    let pos = if mask & P_RAW != 0 {
        if o + 12 > flen {
            return None;
        }
        let f = |k: usize| f32::from_le_bytes(body[o + 4 * k..o + 4 * k + 4].try_into().unwrap()) as f64;
        let p = [f(0), f(1), f(2)];
        o += 12;
        p
    } else {
        if o + 9 > flen {
            return None;
        }
        let mut p = [0f64; 3];
        for v in p.iter_mut() {
            let mut u = body[o] as i32 | (body[o + 1] as i32) << 8 | (body[o + 2] as i32) << 16;
            if u & 0x80_0000 != 0 {
                u -= 1 << 24;
            }
            *v = u as f64 / 1000.0;
            o += 3;
        }
        p
    };
    o += if mask & R_ZERO != 0 { 0 } else if mask & R_RAW != 0 { 16 } else { 5 };
    if o + if mask & F_RAW != 0 { 13 } else { 3 } > flen {
        return None;
    }
    Some((pos, hp))
}

pub fn state_events(body: &[u8]) -> &[u8] {
    match split(body) {
        Some((n, flen)) if n > 0 => &body[flen..],
        _ => &[],
    }
}

/// The fixed part with eventBytes 0 (empty if malformed).
pub fn state_strip_events(body: &[u8]) -> Vec<u8> {
    let Some((_, flen)) = split(body) else { return Vec::new() };
    let mut f = body[..flen].to_vec();
    f[0] = 0;
    f[1] = 0;
    f
}

pub fn state_with_block(fixed: &[u8], blk: &[u8]) -> Vec<u8> {
    if blk.is_empty() || blk == [0, 0] {
        return fixed.to_vec();
    }
    let mut v = Vec::with_capacity(fixed.len() + blk.len());
    v.extend_from_slice(fixed);
    v[0..2].copy_from_slice(&(blk.len() as u16).to_le_bytes());
    v.extend_from_slice(blk);
    v
}

/// The carrier State of a lone player: no character (far below the map, raw position), unit rotation, health 100.
pub fn server_state(events: &[u8]) -> Vec<u8> {
    let mut v = Vec::with_capacity(46 + events.len());
    v.extend_from_slice(&(events.len() as u16).to_le_bytes());
    v.extend_from_slice(&(P_RAW | R_RAW).to_le_bytes());
    v.extend_from_slice(&100.0f32.to_le_bytes());
    for f in [0.0f32, -10000.0, 0.0, 0.0, 0.0, 0.0, 1.0] {
        v.extend_from_slice(&f.to_le_bytes());
    }
    v.extend_from_slice(&[0, 0, 0]); // flags, weaponIk
    v.extend_from_slice(&0u32.to_le_bytes()); // shotCount
    v.extend_from_slice(events);
    v
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn carrier_parses() {
        let c = server_state(&[9, 9, 9, 9]);
        assert_eq!(state_info(&c), Some(([0.0, -10000.0, 0.0], 100.0)));
        assert_eq!(state_events(&c), &[9, 9, 9, 9]);
        let f = state_strip_events(&c);
        assert_eq!(state_with_block(&f, &[9, 9, 9, 9]), c);
    }
}
