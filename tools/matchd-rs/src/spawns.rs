//! Respawn spawner picker on the server: port of tools/matchd/spawns.py (itself a port of the ext's host picker, spn_eval with
//! the 2013 weights and the exposure memory), with the world inputs reported by the clients instead of the host's own rays:
//!
//!   ext -> server (event target 0, consumed by the match server), MSG_SRVSPN
//!     op 1  spawner table chunk: [1][map][n total][first][k][k x (f32 x, y, z, f32 fwd x, fwd z)]
//!     op 2  visibility from MY eye: [2][n][u8 Strategist level] + 4 bitmaps of (n + 7) / 8 bytes each (bit c - 1 = spawner c,
//!           little endian): seen now, seen from my place in 1.2/2.4 s, blocked (mine / lockbox within 10 m), bad (inside geometry)
//!
//! Every number is the ext's. Times are seconds.

use crate::log::PLog;
use crate::rng::Rng;
use std::collections::{BTreeMap, BTreeSet};

pub const SPN_MAX: usize = 192;
const SEEN_S: f64 = 2.5;
const PRED_S: f64 = 3.5;
const HIST_S: f64 = 12.0;
const VIS_OK_S: f64 = 6.0;
const DEATH_S: f64 = 15.0;
const DEATH13_S: f64 = 40.0;
const RESV_S: f64 = 3.0;
const RESV5_S: f64 = 5.0;
const MAGNET: f64 = 200.0;
const BIG: f64 = 1e9;

/// Spawner bit masks (up to SPN_MAX bits).
#[derive(Clone, Copy, Default, PartialEq, Eq, Debug)]
pub struct Mask(pub [u64; 3]);

impl Mask {
    pub fn from_le(b: &[u8]) -> Mask {
        let mut m = [0u64; 3];
        for (i, &v) in b.iter().enumerate().take(24) {
            m[i / 8] |= (v as u64) << ((i % 8) * 8);
        }
        Mask(m)
    }
    pub fn has(&self, c: usize) -> bool {
        let i = c - 1;
        i < SPN_MAX && self.0[i / 64] >> (i % 64) & 1 == 1
    }
    pub fn any(&self) -> bool {
        self.0.iter().any(|&w| w != 0)
    }
    pub fn count(&self) -> u32 {
        self.0.iter().map(|w| w.count_ones()).sum()
    }
    pub fn or(&mut self, o: &Mask) {
        for i in 0..3 {
            self.0[i] |= o.0[i];
        }
    }
}

pub fn fall(d: f64, mn: f64, mx: f64) -> f64 {
    let t = (d - mn) / (mx - mn);
    1.0 - if t < 0.0 {
        0.0
    } else if t > 1.0 {
        1.0
    } else {
        t
    }
}

pub fn dist(a: [f64; 3], b: [f64; 3]) -> f64 {
    let (dx, dz, dy) = (a[0] - b[0], a[2] - b[2], (a[1] - b[1]) * 0.5);
    (dx * dx + dy * dy + dz * dz).sqrt()
}

/// g_trk: smoothed xz velocity from the net samples (clamped to 8 m/s).
#[derive(Clone, Default)]
pub struct Track {
    p: [f64; 3],
    v: [f64; 2],
    t: f64,
    ok: bool,
}

impl Track {
    pub fn update(&mut self, w: [f64; 3], now: f64) {
        if !self.ok {
            *self = Track { p: w, v: [0.0, 0.0], t: now, ok: true };
            return;
        }
        let (dx, dz) = (w[0] - self.p[0], w[2] - self.p[2]);
        if dx * dx + dz * dz < 0.0025 {
            return;
        }
        let dt = now - self.t;
        if 0.02 < dt && dt < 0.6 {
            let (mut vx, mut vz) = (dx / dt, dz / dt);
            let sp = vx.hypot(vz);
            if sp > 8.0 {
                vx *= 8.0 / sp;
                vz *= 8.0 / sp;
            }
            self.v = [0.5 * self.v[0] + 0.5 * vx, 0.5 * self.v[1] + 0.5 * vz];
        } else {
            self.v = [0.0, 0.0];
        }
        self.p = w;
        self.t = now;
    }
}

pub struct SpawnPicker {
    log: PLog,
    pub spn: Vec<[f64; 3]>, // index c (1..=n); [0] unused
    fwd: Vec<[f64; 2]>,
    pub n: usize,
    pub spread: f64,
    chunks: BTreeMap<usize, [f64; 5]>,
    table_from: Option<u8>,
    pub seen_until: [Vec<f64>; 2],
    pred_until: [Vec<f64>; 2],
    hist_until: [Vec<f64>; 2],
    hist_d: [Vec<f64>; 2],
    vis_at: [f64; 2],
    blocked: BTreeMap<u8, (Mask, f64)>,
    bad: Mask,
    strat: BTreeMap<u8, u8>,
    deaths: Vec<([f64; 3], f64, u8)>, // (pos, at, team), last 8
    used: Vec<f64>,
    resv: BTreeMap<u8, ([f64; 3], f64, f64)>, // slot -> (pos, until, until5)
    pub wait: BTreeMap<u8, f64>,              // slot -> first deferral time
    trk: BTreeMap<u8, Track>,
    logged: u32,
}

/// (pos, team) of the living players by slot.
pub type Living = BTreeMap<u8, ([f64; 3], u8)>;

impl SpawnPicker {
    pub fn new(log: PLog) -> SpawnPicker {
        let z = || vec![0.0; SPN_MAX + 1];
        SpawnPicker {
            log,
            spn: vec![[0.0; 3]; SPN_MAX + 1],
            fwd: vec![[0.0; 2]; SPN_MAX + 1],
            n: 0,
            spread: 0.0,
            chunks: BTreeMap::new(),
            table_from: None,
            seen_until: [z(), z()],
            pred_until: [z(), z()],
            hist_until: [z(), z()],
            hist_d: [z(), z()],
            vis_at: [0.0, 0.0],
            blocked: BTreeMap::new(),
            bad: Mask::default(),
            strat: BTreeMap::new(),
            deaths: Vec::new(),
            used: z(),
            resv: BTreeMap::new(),
            wait: BTreeMap::new(),
            trk: BTreeMap::new(),
            logged: 0,
        }
    }

    /// rows: [(x, y, z, fx, fz)] for spawners first.. (1-based).
    pub fn table_chunk(&mut self, slot: u8, n: usize, first: usize, rows: &[[f64; 5]]) {
        if !(2..=SPN_MAX).contains(&n) || first < 1 {
            return;
        }
        if self.n > 0 && self.table_from.is_some() {
            let same = rows.iter().enumerate().all(|(i, r)| {
                let c = first + i;
                c <= self.n && dist(self.spn[c], [r[0], r[1], r[2]]) < 0.5
            });
            if !same {
                self.log.line(&format!("spawn pick: slot {}'s spawner table differs from slot {}'s - ignored", slot, self.table_from.unwrap()));
            }
            return;
        }
        for (i, r) in rows.iter().enumerate() {
            self.chunks.insert(first + i, *r);
        }
        if (1..=n).all(|c| self.chunks.contains_key(&c)) {
            for c in 1..=n {
                let r = self.chunks[&c];
                self.spn[c] = [r[0], r[1], r[2]];
                self.fwd[c] = [r[3], r[4]];
            }
            self.n = n;
            self.table_from = Some(slot);
            let mut sp: f64 = 0.0;
            for i in 1..=n {
                for j in i + 1..=n {
                    sp = sp.max((self.spn[i][0] - self.spn[j][0]).hypot(self.spn[i][2] - self.spn[j][2]));
                }
            }
            self.spread = sp;
            self.log.line(&format!("spawn pick: {} spawners from slot {} (spread {:.0} m)", n, slot, sp));
        }
    }

    #[allow(clippy::too_many_arguments)]
    pub fn vis_report(&mut self, slot: u8, team: u8, pos: Option<[f64; 3]>, seen: Mask, pred: Mask, blocked: Mask, bad: Mask, strat: u8, now: f64) {
        if team > 1 {
            return;
        }
        let t = team as usize;
        self.vis_at[t] = now;
        for c in 1..=self.n.min(SPN_MAX) {
            let d = pos.map(|p| dist(p, self.spn[c])).unwrap_or(0.0);
            if seen.has(c) {
                self.seen_until[t][c] = now + SEEN_S;
                if self.hist_until[t][c] <= now || d < self.hist_d[t][c] {
                    self.hist_d[t][c] = d;
                }
                self.hist_until[t][c] = now + HIST_S;
            }
            if pred.has(c) {
                self.pred_until[t][c] = now + PRED_S;
                self.hist_until[t][c] = now + HIST_S;
                self.hist_d[t][c] = d;
            }
        }
        self.blocked.insert(slot, (blocked, now));
        if bad.any() && !self.bad.any() {
            self.log.line(&format!("spawn check: slot {} reports bad spawners mask {:x}{:016x}{:016x}", slot, bad.0[2], bad.0[1], bad.0[0]));
        }
        self.bad.or(&bad);
        self.strat.insert(slot, strat);
    }

    pub fn note_position(&mut self, slot: u8, pos: [f64; 3], now: f64) {
        self.trk.entry(slot).or_default().update(pos, now);
    }

    pub fn note_death(&mut self, pos: [f64; 3], team: u8, now: f64) {
        self.deaths.push((pos, now, team));
        if self.deaths.len() > 8 {
            let k = self.deaths.len() - 8;
            self.deaths.drain(..k);
        }
    }

    fn excluded(&self, c: usize, now: f64) -> bool {
        let nbad = self.bad.count() as usize;
        if self.bad.has(c) && nbad * 2 <= self.n {
            return true; // ext: more than half 'bad' = rays distrusted, none excluded
        }
        self.blocked.values().any(|(m, at)| m.has(c) && now - at < 3.0)
    }

    /// players: living players (fresh positions). Returns (spawner or 0, qualified).
    pub fn eval(&mut self, slot: u8, players: &Living, team_of: &dyn Fn(u8) -> u8, now: f64, commit: bool, rng: &mut Rng) -> (usize, bool) {
        if self.n < 2 {
            return (0, false);
        }
        let mut pp: Vec<[f64; 3]> = Vec::new();
        let mut pt: Vec<u8> = Vec::new();
        for (&s, &(pos, t)) in players {
            if s == slot {
                continue;
            }
            let mut pos = pos;
            if let Some(tr) = self.trk.get(&s) {
                if tr.ok {
                    let ahead = (now - tr.t + 0.5).min(1.4);
                    pos = [pos[0] + tr.v[0] * ahead, pos[1], pos[2] + tr.v[1] * ahead];
                }
            }
            pp.push(pos);
            pt.push(t);
        }
        let myteam = team_of(slot);
        let enemies = pt.iter().filter(|&&t| t != myteam).count();
        let et = (myteam ^ 1) as usize;
        let vis_ok = et <= 1 && now - self.vis_at[et] < VIS_OK_S;
        let minen = (0.3 * self.spread).max(20.0);
        let mut ecen = [0.0f64; 3];
        for (p, &t) in pp.iter().zip(&pt) {
            if t != myteam {
                for k in 0..3 {
                    ecen[k] += p[k];
                }
            }
        }
        if enemies > 0 {
            for v in ecen.iter_mut() {
                *v /= enemies as f64;
            }
        }
        let nearest_enemy = |p: [f64; 3]| -> f64 { pp.iter().zip(&pt).filter(|(_, &t)| t != myteam).map(|(q, _)| dist(p, *q)).fold(BIG, f64::min) };
        let tsafe: Vec<bool> = pp.iter().zip(&pt).map(|(p, &t)| t == myteam && nearest_enemy(*p) >= 0.8 * minen).collect();
        let mut ally: Option<usize> = None;
        if self.strat.get(&slot).copied().unwrap_or(0) >= 3 {
            let mut bd = -1.0;
            for (i, p) in pp.iter().enumerate() {
                if pt[i] != myteam {
                    continue;
                }
                let de = nearest_enemy(*p);
                if de > bd {
                    bd = de;
                    ally = Some(i);
                }
            }
        }
        // (c, score, den, flags, seen)
        let mut cands: Vec<(usize, f64, f64, u8, bool)> = Vec::new();
        let (mut nq, mut nstrict) = (0usize, 0usize);
        for c in 1..=self.n {
            let sp = self.spn[c];
            let (mut dall, mut den) = (BIG, BIG);
            let mut dcen = 100.0;
            let (mut mate_here, mut dmate_resv) = (false, BIG);
            let mut enres = false;
            for (p, &t) in pp.iter().zip(&pt) {
                let d = dist(*p, sp);
                if t != myteam {
                    dall = dall.min(d);
                    den = den.min(d);
                }
            }
            // A spawn just handed to an enemy (reserved, its body not placed yet: same respawn wave) counts as an enemy for 5 s: the 20 m floor
            // and the score use it, as the client pick does (t2r-ext.c enres). Before, only the 12 m hard floor saw it, so two teams granted in
            // one wave could spawn 12-20 m apart.
            for (&s, &(rp, until, until5)) in &self.resv {
                if s != slot && until > now {
                    let d = dist(rp, sp);
                    if team_of(s) != myteam {
                        dall = dall.min(d);
                        if until5 > now {
                            den = den.min(d);
                            enres = true;
                        }
                    } else {
                        mate_here = mate_here || d < 1.5;
                        dmate_resv = dmate_resv.min(d);
                    }
                }
            }
            if self.excluded(c, now) || dall < 12.0 || mate_here {
                continue;
            }
            if enemies > 0 {
                dcen = (ecen[0] - sp[0]).hypot(ecen[2] - sp[2]).min(100.0);
            }
            let seen = enemies > 0 && vis_ok && self.seen_until[et][c] > now;
            let (mut hot, mut deathpen, mut near_death) = (60.0f64, 0.0f64, false);
            for &(dp, at, dt_team) in &self.deaths {
                if now - at > 20.0 {
                    continue;
                }
                let d = dist(dp, sp);
                hot = hot.min(d);
                if d < 10.0 && now - at <= DEATH_S {
                    near_death = true;
                }
                if dt_team == myteam && now - at <= DEATH13_S {
                    deathpen += 15.0 * fall(d, 20.0, 60.0);
                }
            }
            let mut faces = false;
            let [fx, fz] = self.fwd[c];
            if enemies > 0 && (fx != 0.0 || fz != 0.0) {
                for (p, &t) in pp.iter().zip(&pt) {
                    if t == myteam {
                        continue;
                    }
                    let (dx, dz) = (p[0] - sp[0], p[2] - sp[2]);
                    let dl = dx.hypot(dz);
                    if 0.1 < dl && dl < 40.0 && (dx * fx + dz * fz) / dl > 0.5 {
                        faces = true;
                    }
                }
            }
            let mut sc = 2.0 * den.min(90.0) + 0.5 * dcen + 0.5 * hot - if seen { 30.0 } else { 0.0 } - if faces { 6.0 } else { 0.0 } - deathpen
                - if near_death { 20.0 } else { 0.0 };
            if enemies == 0 && !enres {
                sc = 150.0;
            }
            for (i, p) in pp.iter().enumerate() {
                if tsafe[i] {
                    sc += 7.0 * fall(dist(*p, sp), 12.0, 60.0);
                }
            }
            for (&s, &(rp, _until, until5)) in &self.resv {
                if s != slot && until5 > now && team_of(s) != myteam {
                    sc -= 15.0 * fall(dist(rp, sp), 10.0, 40.0);
                }
            }
            if let Some(a) = ally {
                sc += 40.0 * fall(dist(pp[a], sp), 12.0, 45.0);
            }
            if dmate_resv < 1e8 {
                sc += MAGNET * fall(dmate_resv, 4.0, 30.0);
            }
            let age = now - self.used[c];
            sc += 3.0 * if age > 20.0 { 1.0 } else { age / 20.0 };
            let pred = enemies > 0 && vis_ok && self.pred_until[et][c] > now;
            let hist = enemies > 0 && vis_ok && self.hist_until[et][c] > now;
            let hd = if hist { self.hist_d[et][c] } else { BIG };
            if hist {
                sc -= 25.0 * fall(hd, 15.0, 75.0);
            }
            if pred {
                sc -= 12.0;
            }
            let exposed = pred || (hist && hd < 55.0);
            let ok = (enemies == 0 && !enres) || (den >= minen && !seen && !near_death);
            cands.push((c, sc, den, ok as u8 | if ok && !exposed { 2 } else { 0 }, seen));
            nq += ok as usize;
            nstrict += (ok && !exposed) as usize;
        }
        if cands.is_empty() {
            return (0, nq > 0);
        }
        let need = if nstrict > 0 {
            2
        } else if nq > 0 {
            1
        } else {
            0
        };
        let pool: Vec<_> = cands.iter().filter(|x| need == 0 || x.3 & need != 0).collect();
        let best = pool.iter().map(|x| x.1).fold(f64::NEG_INFINITY, f64::max);
        let pool: Vec<_> = pool.into_iter().filter(|x| x.1 >= best - 4.0).collect();
        let pick = *pool[rng.below(pool.len())];
        if commit {
            let c = pick.0;
            self.used[c] = now;
            self.resv.insert(slot, (self.spn[c], now + RESV_S, now + RESV5_S));
            if self.logged < 300 {
                self.logged += 1;
                self.log.line(&format!(
                    "spawn pick: slot {} team {} -> R{} (rating {:.0}, nearest enemy {:.1} m, LOS {}, {} of {} qualify, {} unexposed, enemies {})",
                    slot,
                    myteam,
                    c,
                    pick.1,
                    if pick.2 < 1e8 { pick.2 } else { -1.0 },
                    if pick.4 {
                        "SEEN"
                    } else if vis_ok {
                        "clear"
                    } else {
                        "unknown"
                    },
                    nq,
                    cands.len(),
                    nstrict,
                    enemies
                ));
            }
        }
        (pick.0, nq > 0)
    }

    /// No usable table: winmm's own rule (repl PickRespawnPoint): random among the 3 spawners farthest from the nearest
    /// enemy; uniform 1..count without positions or enemies.
    pub fn fallback(&self, slot: u8, players: &Living, team_of: &dyn Fn(u8) -> u8, count: usize, rng: &mut Rng) -> usize {
        let myteam = team_of(slot);
        let enemies: Vec<[f64; 3]> = players.iter().filter(|(&s, &(_, t))| s != slot && t != myteam).map(|(_, &(p, _))| p).collect();
        if self.n >= 2 && !enemies.is_empty() {
            let mut scored: Vec<(f64, usize)> =
                (1..=self.n).map(|c| (enemies.iter().map(|e| dist(*e, self.spn[c])).fold(BIG, f64::min), c)).collect();
            scored.sort_by(|a, b| b.partial_cmp(a).unwrap_or(std::cmp::Ordering::Equal));
            let top = &scored[..scored.len().min(3)];
            return top[rng.below(top.len())].1;
        }
        let n = if self.n >= 2 { self.n } else { count.max(1) };
        rng.range_incl(1, n as i64) as usize
    }

    pub fn waiting(&self) -> BTreeSet<u8> {
        self.wait.keys().copied().collect()
    }
}
