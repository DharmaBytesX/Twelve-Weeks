//! The ext's host-authored loot messages, served by the match server (tools/ext/itemspots.c, containers.c, medkits.c). The server is
//! no player slot: its events carry sender 0 like player 0's own (game.rs HOST_ONLY_* keeps players from authoring these ops).
//! Port of tools/matchd/loot.py.
//!
//!   MSG_CLOOT 0x66  containers: op 0 ask seed, op 1 [u32 seed]                      (server: seed + answers)
//!   MSG_MEDKIT 0x67 medkits:    op 2 [kit][cycle] taken (peer broadcast), op 4 table (server: table for newcomers)
//!   MSG_ISPOT 0x68  item spots: op 0 ask, op 1 seed, op 2 CLAIM [spot][roll], op 3 GRANT [spot][roll][slot],
//!                               op 4 roll table (spots 0..55), op 8 [start][k] later chunks (ISP_TAB_CHUNK 56)    (server: seed, first-claim arbiter, table)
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
const ISP_STAGGER_S: f64 = 0.06;
pub const ISP_MAX: usize = 128;
pub const ISP_TAB_CHUNK: usize = 56;
const ISP_SAT_PCT: u64 = 12;
pub const SD_MAX: usize = 32;
pub const SD_KEEP_S: f64 = 30.0;
const KIND_UNAVAILABLE: [&str; 1] = ["health-small"];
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

/// One item spot of tools/ext/itemspots.h: position plus what the host rules need (isp_spot_t): sh = shared (a per-player copy, never claimed),
/// fill % (0 = ISP_FILL_PCT), resp s (0 = ISP_RESPAWN_S), candidates (item, weight).
#[derive(Clone, Debug, PartialEq)]
pub struct SpotDef {
    pub pos: [f64; 3],
    pub sh: bool,
    pub fill: u32,
    pub resp: u32,
    pub cands: Vec<(String, u32)>,
}

impl SpotDef {
    /// A spot with no candidate data (tests, unknown map): the fill roll alone decides.
    pub fn plain(pos: [f64; 3]) -> SpotDef {
        SpotDef { pos, sh: false, fill: 0, resp: 0, cands: Vec::new() }
    }
    fn fill_pct(&self) -> u64 {
        if self.fill > 0 && self.fill <= 100 {
            self.fill as u64
        } else {
            ISP_FILL_PCT
        }
    }
    fn resp_s(&self) -> f64 {
        if self.resp > 0 {
            self.resp as f64
        } else {
            ISP_RESPAWN_S
        }
    }
    fn is_sat(&self) -> bool {
        self.cands.len() == 1 && self.cands[0].0 == "parts"
    }
}

fn parse_spot_line(l: &str) -> Option<SpotDef> {
    let t = l.strip_prefix("{{")?;
    let nums: Vec<f64> = t.split('}').next().unwrap_or("").split(',').filter_map(|v| v.trim().trim_end_matches('f').parse().ok()).collect();
    if nums.len() != 3 {
        return None;
    }
    let mut cands = Vec::new();
    let mut rest = l;
    while let Some(i) = rest.find("{\"") {
        rest = &rest[i + 2..];
        let Some(e) = rest.find('"') else { break };
        let name = rest[..e].to_string();
        let after = &rest[e + 1..];
        // {"name", {off}, {q}, weight}
        let Some(c1) = after.find('}') else { break };
        let Some(c2) = after[c1 + 1..].find('}') else { break };
        let w = &after[c1 + 1 + c2 + 1..];
        let wn: String = w.trim_start_matches(|c: char| c == ',' || c == ' ').chars().take_while(|c| c.is_ascii_digit()).collect();
        if let Ok(wv) = wn.parse::<u32>() {
            cands.push((name, wv));
        }
        rest = after;
    }
    let (mut sh, mut fill, mut resp) = (false, 0, 0);
    if let Some(ti) = l.rfind("}}, ") {
        let parts: Vec<&str> = l[ti + 4..].split(',').map(|x| x.trim().trim_end_matches(|c| c == '}' || c == ';')).collect();
        if parts.len() >= 4 {
            sh = parts[1].parse::<u32>().unwrap_or(0) != 0;
            fill = parts[2].parse().unwrap_or(0);
            resp = parts[3].parse().unwrap_or(0);
        }
    }
    Some(SpotDef { pos: [nums[0], nums[1], nums[2]], sh, fill, resp, cands })
}

/// {map index: [spot, ...]} from the generated tools/ext/itemspots.h (same parse as the Python's regexes).
pub fn load_itemspots(src: &str) -> BTreeMap<i64, Vec<SpotDef>> {
    let mut arrays: BTreeMap<String, Vec<SpotDef>> = BTreeMap::new();
    let key = "static const isp_spot_t ";
    let mut rest = src;
    while let Some(i) = rest.find(key) {
        rest = &rest[i + key.len()..];
        let Some(br) = rest.find("[] = {") else { break };
        let name = rest[..br].trim().to_string();
        let body_start = br + "[] = {".len();
        let Some(end) = rest[body_start..].find("\n};") else { break };
        let body = &rest[body_start..body_start + end];
        let pts: Vec<SpotDef> = body.lines().filter_map(|line| parse_spot_line(line.trim_start())).collect();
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
    pub taken: i32,       // highest roll number reported taken (-1 none)
}

impl Spot {
    pub fn fresh() -> Spot {
        Spot { rolls: 0, held: false, due: 0.0, win_roll: -1, win_slot: -1, taken: -1 }
    }
}

#[derive(Clone, Debug)]
pub struct Kit {
    pub cycle: i64,
    pub taken: i64,
    pub due: f64,
}

/// An event the server sends (sender 0): (type, data, target).
pub type Tx = (u8, Vec<u8>, u8);

/// itemspots.c SD_SLOT_SHIFT: satchel id = slot << shift | seq (3 slot bits on the 8-slot winmm, 4 on the 9-slot one).
pub const SD_SLOT_SHIFT: u32 = if crate::wire::MAX_SLOTS > 8 { 4 } else { 5 };

/// An execution satchel / lockbox bottle bag a client dropped (MSG_ISPOT op 5 or 9; op 8 is the roll table chunk).
pub struct Satchel {
    pub op: u8,
    pub pos: [f64; 3],
    pub raw: Vec<u8>,            // the drop message as the client sent it (resent to newcomers)
    pub winner: Option<u8>,
    pub at: f64,                 // when the drop was seen
    pub done: Option<f64>,       // when it was granted (forgotten SD_KEEP_S later: ids wrap every 32 drops)
}

pub struct Loot {
    log: PLog,
    pub cl_seed: u32,
    pub isp_seed: u32,
    pub spots: Vec<SpotDef>,
    /// the clients' map supply satchels (t2r-map-satchels.txt, off by default: itemspots.c isp_sat_off)
    pub satchels_on: bool,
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
    pub fn new(rng: &mut Rng, mut spots: Vec<SpotDef>, log: PLog) -> Loot {
        spots.truncate(ISP_MAX);
        let isp = spots.iter().map(|_| Spot::fresh()).collect();
        Loot { log, cl_seed: nonzero(rng.u32()), isp_seed: nonzero(rng.u32()), spots, satchels_on: false, live: None, next_seed: 0.0, isp, kits: BTreeMap::new(), satchels: BTreeMap::new(), tx: Vec::new() }
    }

    pub fn set_spots(&mut self, mut spots: Vec<SpotDef>) {
        spots.truncate(ISP_MAX);
        self.isp = spots.iter().map(|_| Spot::fresh()).collect();
        self.spots = spots;
    }

    /// itemspots.c isp_roll as shipped (melee pct 0): does roll n of spot si fill the spot?
    pub fn roll_filled(&self, si: usize, n: u32) -> bool {
        let sp = &self.spots[si];
        if sp.is_sat() {
            return self.satchels_on;
        }
        let seed = self.isp_seed as u64;
        let cnt = self.spots.len();
        if self.satchels_on && cnt > 1 && !self.spots.iter().any(|x| x.is_sat()) {
            let a = (self.isp_seed as usize) % cnt;
            let b = (a + cnt / 2) % cnt;
            if n == 0 && (si == a || si == b) {
                return true;
            }
        }
        let rnd = |salt: u64| mix((seed << 32) ^ ((si as u64 + 1) << 16) ^ ((n as u64 + 1) << 4) ^ salt);
        if rnd(1) % 100 >= sp.fill_pct() {
            return false;
        }
        if self.satchels_on && rnd(11) % 100 < ISP_SAT_PCT {
            return true;
        }
        if sp.cands.is_empty() {
            return true; // a plain spot: the fill roll decides
        }
        sp.cands.iter().any(|(it, _)| !KIND_UNAVAILABLE.contains(&it.as_str()))
    }

    pub fn start(&mut self, now: f64) {
        self.live = Some(now);
        self.next_seed = now;
        for (i, c) in self.isp.iter_mut().enumerate() {
            c.due = now + ISP_START_S + ISP_STAGGER_S * i as f64;
        }
        self.log.line(&format!("loot: seeds containers {:08x} item spots {:08x}, {} item spots", self.cl_seed, self.isp_seed, self.spots.len()));
    }

    fn spot_step(&mut self, i: usize, now: f64) {
        if self.spots[i].sh {
            return; // a shared spot is per player: nothing to arbitrate, the table says rolls 0
        }
        let resp = self.spots[i].resp_s();
        while !self.isp[i].held && now >= self.isp[i].due && self.isp[i].rolls < 250 {
            let n = self.isp[i].rolls;
            self.isp[i].rolls += 1;
            let filled = self.roll_filled(i, n);
            let c = &mut self.isp[i];
            if !filled || c.taken >= n as i32 {
                c.due = now + resp; // empty roll / a roll somebody took before it was reached: cools down
            } else {
                c.held = true;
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
        self.satchels.retain(|_, d| d.done.map_or(true, |t| now - t <= SD_KEEP_S));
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
        } else if etype == MSG_ISPOT && (op == 5 || op == 9) && data.len() >= 14 {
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
            if self.satchels.len() >= SD_MAX && !self.satchels.contains_key(&id) {
                if let Some(old) = self.satchels.iter().min_by(|a, b| a.1.at.partial_cmp(&b.1.at).unwrap()).map(|(k, _)| *k) {
                    self.satchels.remove(&old);
                }
            }
            self.log.line(&format!("supply drop: {:02x} from slot {} (op {})", id, sender, op));
            self.satchels.entry(id).or_insert_with(|| Satchel { op, pos, raw: data.to_vec(), winner: None, at: now, done: None });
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

    /// itemspots.c isp_host_claim: the first claim of a roll wins, a later claim of the same roll hears the same grant.
    fn claim(&mut self, si: usize, n: u32, slot: u8, now: f64, near: &dyn Fn(u8, [f64; 3], f64, f64) -> bool) {
        if si >= self.isp.len() {
            return;
        }
        let rolls = self.isp[si].rolls;
        if !(n <= rolls + 1 && n <= 250) {
            self.log.line(&format!("item spots: claim spot {} roll {} from slot {} dropped (bad roll, we are at {})", si + 1, n, slot, rolls));
            return;
        }
        if !near(slot, self.spots[si].pos, 16.0, 8.0) {
            self.log.line(&format!("item spots: claim spot {} roll {} from slot {} dropped (too far from it)", si + 1, n, slot));
            return;
        }
        if self.spots[si].sh {
            return; // shared spots are never claimed
        }
        let resp = self.spots[si].resp_s();
        let c = &mut self.isp[si];
        if (n as i32) < c.win_roll {
            return;
        }
        if n as i32 > c.win_roll {
            c.win_roll = n as i32;
            c.win_slot = slot as i32;
            if n as i32 > c.taken {
                c.taken = n as i32;
            }
            if c.rolls == n + 1 && c.held {
                c.held = false; // isp_apply_grant: only the roll the host holds closes the spot
                c.due = now + resp;
            }
            self.log.line(&format!("item spots: spot {} roll {} claim from slot {} - GRANT (first claimer)", si + 1, n, slot));
        }
        let c = &self.isp[si];
        self.tx.push((now, 3, MSG_ISPOT, vec![3, si as u8, n as u8, c.win_slot as u8], 0xFF));
    }

    /// Satchel CLAIM: the first claimer near it wins; every later claim gets the same GRANT again (the loser's client takes its parts back).
    /// An id we never saw a DROP for (the drop was lost) goes to its first claimer.
    fn satchel_claim(&mut self, id: u8, slot: u8, now: f64, near: &dyn Fn(u8, [f64; 3], f64, f64) -> bool) {
        let s = self.satchels.entry(id).or_insert_with(|| Satchel { op: 5, pos: [0.0; 3], raw: Vec::new(), winner: None, at: now, done: None });
        if s.winner.is_none() {
            if !s.raw.is_empty() && !near(slot, s.pos, 16.0, 8.0) {
                self.log.line(&format!("supply drop: claim {:02x} from slot {} dropped (too far from it)", id, slot));
                return;
            }
            s.winner = Some(slot);
            s.done = Some(now);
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
        let total = self.isp.len();
        let mut start = 0;
        while start < total {
            let k = (total - start).min(ISP_TAB_CHUNK);
            let mut m = if start == 0 { vec![4u8, k as u8] } else { vec![8u8, start as u8, k as u8] };
            for i in start..start + k {
                self.spot_step(i, now);
                let shared = self.spots[i].sh;
                let c = &self.isp[i];
                let held = c.held && !shared;
                let st = if held { 1 } else if c.rolls > 0 && c.due > now { 2 } else { 0 };
                let left = if held { 0.0 } else { (c.due - now).max(0.0) };
                m.extend_from_slice(&[if shared { 0 } else { c.rolls.min(255) as u8 }, c.taken.clamp(-128, 127) as i8 as u8, st, (left as i64).min(255) as u8]);
            }
            out.push((MSG_ISPOT, m, to));
            start += ISP_TAB_CHUNK;
        }
        if let Some((&maxk, _)) = self.kits.iter().next_back() {
            let n = (maxk as usize + 1).min(16);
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
