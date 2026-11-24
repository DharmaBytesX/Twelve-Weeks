//! The ext's host-authored loot messages, served by slot 0 (tools/ext/itemspots.c, containers.c, medkits.c).
//! Port of tools/matchd/loot.py.
//!
//!   MSG_CLOOT 0x66  containers: op 0 ask seed, op 1 [u32 seed]                      (server: seed + answers)
//!   MSG_MEDKIT 0x67 medkits:    op 2 [kit][cycle] taken (peer broadcast), op 4 table (server: table for newcomers)
//!   MSG_ISPOT 0x68  item spots: op 0 ask, op 1 seed, op 2 CLAIM [spot][roll], op 3 GRANT [spot][roll][slot],
//!                               op 4 roll table                                        (server: seed, first-claim arbiter, table)
//!                               op 5 / 8 satchel DROP [id][x y z][victim], op 6 satchel CLAIM [id], op 7 GRANT [id][slot]
//!                                                                                      (server: first-claim arbiter, drops for newcomers)

use crate::log::PLog;
use crate::rng::Rng;
use std::collections::BTreeMap;

pub const MSG_CLOOT: u8 = 0x66;
pub const MSG_MEDKIT: u8 = 0x67;
pub const MSG_ISPOT: u8 = 0x68;
const SEED_REPEAT_S: f64 = 5.0;
const SEED_FOR_S: f64 = 60.0;
const ISP_FILL_PCT: u64 = 70;
const ISP_RESPAWN_S: f64 = 60.0;
const ISP_START_S: f64 = 8.0;
pub const MK_MIN_S: u64 = 180;
pub const MK_SPAN_S: u64 = 61;

pub fn mix(x: u64) -> u64 {
    let mut x = x.wrapping_add(0x9E37_79B9_7F4A_7C15);
    x = (x ^ (x >> 30)).wrapping_mul(0xBF58_476D_1CE4_E5B9);
    x = (x ^ (x >> 27)).wrapping_mul(0x94D0_49BB_1331_11EB);
    x ^ (x >> 31)
}

/// isp_roll(si, n) >= 0 (itemspots.c isp_rnd salt 1).
pub fn isp_filled(seed: u32, si: usize, n: u32) -> bool {
    let r = mix(((seed as u64) << 32) ^ ((si as u64 + 1) << 16) ^ ((n as u64 + 1) << 4) ^ 1);
    r % 100 < ISP_FILL_PCT
}

/// medkits.c mk_delay_ms / 1000 (n = cycle, -1 = the engine's first kit).
pub fn mk_delay_s(ki: u8, n: i64) -> u64 {
    MK_MIN_S + mix(0x4D4B_4954 ^ ((ki as u64 + 1) << 20) ^ ((n + 1) as u64)) % MK_SPAN_S
}

/// {map index: [(x, y, z), ...]} from the generated tools/ext/itemspots.h (same parse as the Python's regexes).
pub fn load_itemspots(src: &str) -> BTreeMap<i64, Vec<[f64; 3]>> {
    let mut arrays: BTreeMap<String, Vec<[f64; 3]>> = BTreeMap::new();
    let key = "static const isp_spot_t ";
    let mut rest = src;
    while let Some(i) = rest.find(key) {
        rest = &rest[i + key.len()..];
        let Some(br) = rest.find("[] = {") else { break };
        let name = rest[..br].trim().to_string();
        let body_start = br + "[] = {".len();
        let Some(end) = rest[body_start..].find("\n};") else { break };
        let body = &rest[body_start..body_start + end];
        let mut pts = Vec::new();
        for line in body.lines() {
            // each spot line starts with {{x, y, z}
            let l = line.trim_start();
            if let Some(t) = l.strip_prefix("{{") {
                let nums: Vec<f64> = t.split('}').next().unwrap_or("").split(',').filter_map(|v| v.trim().trim_end_matches('f').parse().ok()).collect();
                if nums.len() == 3 {
                    pts.push([nums[0], nums[1], nums[2]]);
                }
            }
        }
        arrays.insert(name, pts);
        rest = &rest[body_start + end..];
    }
    // map table rows: {<index>, <ARRAY>, (int)...
    let mut out = BTreeMap::new();
    for (pos, _) in src.match_indices(", (int)") {
        let head = &src[..pos];
        let Some(ob) = head.rfind('{') else { continue };
        let inner = &head[ob + 1..];
        let mut parts = inner.splitn(2, ',');
        let (Some(idx), Some(arr)) = (parts.next(), parts.next()) else { continue };
        if let (Ok(i), Some(a)) = (idx.trim().parse::<i64>(), arrays.get(arr.trim())) {
            out.insert(i, a.clone());
        }
    }
    out
}

#[derive(Clone, Debug)]
pub struct Spot {
    pub rolls: u32,
    pub held: bool,
    pub due: f64,
    pub win_roll: i32,
    pub win_slot: i32,
}

impl Spot {
    pub fn fresh() -> Spot {
        Spot { rolls: 0, held: false, due: 0.0, win_roll: -1, win_slot: -1 }
    }
}

#[derive(Clone, Debug)]
pub struct Kit {
    pub cycle: i64,
    pub taken: i64,
    pub due: f64,
}

/// An event slot 0 sends: (type, data, target).
pub type Tx = (u8, Vec<u8>, u8);

/// itemspots.c SD_SLOT_SHIFT: satchel id = slot << shift | seq (3 slot bits on the 8-slot winmm, 4 on the 9-slot one).
pub const SD_SLOT_SHIFT: u32 = if crate::wire::MAX_SLOTS > 8 { 4 } else { 5 };

/// An execution satchel / lockbox bottle bag a client dropped (MSG_ISPOT op 5 or 8).
pub struct Satchel {
    pub op: u8,
    pub pos: [f64; 3],
    pub raw: Vec<u8>,            // the drop message as the client sent it (resent to newcomers)
    pub winner: Option<u8>,
}

pub struct Loot {
    log: PLog,
    pub cl_seed: u32,
    pub isp_seed: u32,
    pub spots: Vec<[f64; 3]>,
    pub live: Option<f64>,
    next_seed: f64,
    pub isp: Vec<Spot>,
    pub kits: BTreeMap<u8, Kit>,
    pub satchels: BTreeMap<u8, Satchel>,
    tx: Vec<(f64, u32, u8, Vec<u8>, u8)>, // [at, left, etype, data, target]
}

fn nonzero(v: u32) -> u32 {
    if v == 0 {
        1
    } else {
        v
    }
}

impl Loot {
    pub fn new(rng: &mut Rng, spots: Vec<[f64; 3]>, log: PLog) -> Loot {
        let isp = spots.iter().map(|_| Spot::fresh()).collect();
        Loot { log, cl_seed: nonzero(rng.u32()), isp_seed: nonzero(rng.u32()), spots, live: None, next_seed: 0.0, isp, kits: BTreeMap::new(), satchels: BTreeMap::new(), tx: Vec::new() }
    }

    pub fn set_spots(&mut self, spots: Vec<[f64; 3]>) {
        self.isp = spots.iter().map(|_| Spot::fresh()).collect();
        self.spots = spots;
    }

    pub fn start(&mut self, now: f64) {
        self.live = Some(now);
        self.next_seed = now;
        for (i, c) in self.isp.iter_mut().enumerate() {
            c.due = now + ISP_START_S + 0.25 * i as f64;
        }
        self.log.line(&format!("loot: seeds containers {:08x} item spots {:08x}, {} item spots", self.cl_seed, self.isp_seed, self.spots.len()));
    }

    fn spot_step(&mut self, i: usize, now: f64) {
        let seed = self.isp_seed;
        let c = &mut self.isp[i];
        while !c.held && now >= c.due && c.rolls < 250 {
            let n = c.rolls;
            c.rolls += 1;
            if isp_filled(seed, i, n) {
                c.held = true;
            } else {
                c.due += ISP_RESPAWN_S;
            }
        }
    }

    pub fn tick(&mut self, now: f64, out: &mut Vec<Tx>) {
        let Some(live) = self.live else { return };
        if now - live < SEED_FOR_S && now >= self.next_seed {
            self.next_seed = now + SEED_REPEAT_S;
            self.seeds(0xFF, out);
        }
        for i in 0..self.isp.len() {
            self.spot_step(i, now);
        }
        let mut keep = Vec::new();
        for mut t in std::mem::take(&mut self.tx) {
            if now >= t.0 {
                out.push((t.2, t.3.clone(), t.4));
                t.1 -= 1;
                t.0 = now + if t.1 == 2 { 0.25 } else { 0.5 };
            }
            if t.1 > 0 {
                keep.push(t);
            }
        }
        self.tx = keep;
    }

    fn seeds(&self, to: u8, out: &mut Vec<Tx>) {
        let mut a = vec![1u8];
        a.extend_from_slice(&self.cl_seed.to_le_bytes());
        out.push((MSG_CLOOT, a, to));
        let mut b = vec![1u8];
        b.extend_from_slice(&self.isp_seed.to_le_bytes());
        out.push((MSG_ISPOT, b, to));
    }

    /// near(slot, pos, maxxz, maxy) -> the sender stands at the spot (unknown position passes).
    pub fn on_event(&mut self, etype: u8, sender: u8, data: &[u8], now: f64, near: &dyn Fn(u8, [f64; 3], f64, f64) -> bool, out: &mut Vec<Tx>) {
        if data.is_empty() {
            return;
        }
        let op = data[0];
        if etype == MSG_CLOOT && op == 0 {
            let mut a = vec![1u8];
            a.extend_from_slice(&self.cl_seed.to_le_bytes());
            out.push((MSG_CLOOT, a, 0xFF));
        } else if etype == MSG_ISPOT && op == 0 {
            let mut a = vec![1u8];
            a.extend_from_slice(&self.isp_seed.to_le_bytes());
            out.push((MSG_ISPOT, a, 0xFF));
        } else if etype == MSG_ISPOT && op == 2 && data.len() >= 3 {
            self.claim(data[1] as usize, data[2] as u32, sender, now, near);
        } else if etype == MSG_ISPOT && (op == 5 || op == 8) && data.len() >= 14 {
            let id = data[1];
            if (id as u32 >> SD_SLOT_SHIFT) != sender as u32 {
                self.log.line(&format!("supply drop: {:02x} from slot {} dropped (not its own id)", id, sender));
                return;
            }
            let f = |o: usize| f32::from_le_bytes([data[o], data[o + 1], data[o + 2], data[o + 3]]) as f64;
            let pos = [f(2), f(6), f(10)];
            if pos.iter().any(|v| !v.is_finite() || v.abs() > 1e5) {
                return;
            }
            self.satchels.entry(id).or_insert_with(|| Satchel { op, pos, raw: data.to_vec(), winner: None });
        } else if etype == MSG_ISPOT && op == 6 && data.len() >= 2 {
            self.satchel_claim(data[1], sender, now, near);
        } else if etype == MSG_MEDKIT && op == 2 && data.len() >= 3 {
            let (ki, n) = (data[1], data[2] as i8 as i64);
            let k = self.kits.entry(ki).or_insert(Kit { cycle: 0, taken: -2, due: 0.0 });
            if n > k.taken {
                k.taken = n;
                k.cycle = n + 1;
                k.due = now + mk_delay_s(ki, n) as f64;
            }
        }
    }

    fn claim(&mut self, si: usize, n: u32, slot: u8, now: f64, near: &dyn Fn(u8, [f64; 3], f64, f64) -> bool) {
        if si >= self.isp.len() {
            return;
        }
        let rolls = self.isp[si].rolls;
        if !(n <= rolls + 1 && n <= 250) {
            self.log.line(&format!("item spots: claim spot {} roll {} from slot {} dropped (bad roll, we are at {})", si + 1, n, slot, rolls));
            return;
        }
        if !near(slot, self.spots[si], 16.0, 8.0) {
            self.log.line(&format!("item spots: claim spot {} roll {} from slot {} dropped (too far from it)", si + 1, n, slot));
            return;
        }
        let c = &mut self.isp[si];
        if (n as i32) < c.win_roll {
            return;
        }
        if n as i32 > c.win_roll {
            c.win_roll = n as i32;
            c.win_slot = slot as i32;
            self.log.line(&format!("item spots: spot {} roll {} claim from slot {} - GRANT (first claimer)", si + 1, n, slot));
            let c = &mut self.isp[si];
            if c.rolls <= n {
                c.rolls = n + 1;
            }
            c.held = false;
            c.due = now + ISP_RESPAWN_S;
        }
        let c = &self.isp[si];
        self.tx.push((now, 3, MSG_ISPOT, vec![3, si as u8, n as u8, c.win_slot as u8], 0xFF));
    }

    /// Satchel CLAIM: the first claimer near it wins; every later claim gets the same GRANT again (the loser's client takes its parts back).
    /// An id we never saw a DROP for (the drop was lost) goes to its first claimer.
    fn satchel_claim(&mut self, id: u8, slot: u8, now: f64, near: &dyn Fn(u8, [f64; 3], f64, f64) -> bool) {
        let s = self.satchels.entry(id).or_insert_with(|| Satchel { op: 5, pos: [0.0; 3], raw: Vec::new(), winner: None });
        if s.winner.is_none() {
            if !s.raw.is_empty() && !near(slot, s.pos, 16.0, 8.0) {
                self.log.line(&format!("supply drop: claim {:02x} from slot {} dropped (too far from it)", id, slot));
                return;
            }
            s.winner = Some(slot);
            self.log.line(&format!("supply drop: {:02x} claim from slot {} - GRANT (first claimer)", id, slot));
        }
        let w = s.winner.unwrap_or(slot);
        self.tx.push((now, 3, MSG_ISPOT, vec![7, id, w], 0xFF));
    }

    /// A newcomer: roll / cycle tables (isp_resync / mk_resync formats) and the seeds.
    pub fn resync(&mut self, to: u8, now: f64, out: &mut Vec<Tx>) {
        self.seeds(to, out);
        for s in self.satchels.values() {
            if s.winner.is_none() && !s.raw.is_empty() {
                out.push((MSG_ISPOT, s.raw.clone(), to));     // sd_resync: standing drops for a player who joins late
            }
        }
        if !self.isp.is_empty() {
            let mut m = vec![4u8, self.isp.len() as u8];
            for i in 0..self.isp.len() {
                self.spot_step(i, now);
                let c = &self.isp[i];
                let st = if c.held { 1 } else if c.rolls > 0 { 2 } else { 0 };
                let left = if c.held { 0.0 } else { (c.due - now).max(0.0) };
                m.extend_from_slice(&[c.rolls.min(255) as u8, if c.win_roll >= 0 { c.win_roll as u8 } else { 0xFF }, st, (left as i64).min(255) as u8]);
            }
            m.truncate(200);
            out.push((MSG_ISPOT, m, to));
        }
        if let Some((&maxk, _)) = self.kits.iter().next_back() {
            let n = maxk as usize + 1;
            let mut m = vec![4u8, n as u8];
            for ki in 0..n {
                match self.kits.get(&(ki as u8)) {
                    None => m.extend_from_slice(&[0, 0xFF, 3, 0]), // never taken: the client keeps its own (engine / first) kit
                    Some(k) => {
                        // medkits.c: after 'taken' of cycle n the client sits at cycle n + 1 cooling; the respawn bumps it
                        let cooling = k.due > now;
                        let cyc = if cooling { k.cycle } else { k.cycle + 1 };
                        m.extend_from_slice(&[cyc.clamp(0, 255) as u8, k.taken as u8, if cooling { 2 } else { 1 }, ((k.due - now).max(0.0) as i64).min(255) as u8]);
                    }
                }
            }
            m.truncate(200);
            out.push((MSG_MEDKIT, m, to));
        }
    }
}
