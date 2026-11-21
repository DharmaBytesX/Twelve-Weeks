//! One dedicated match: the winmm host (slot 0) without a game. Port of tools/matchd/match.py.
//!
//! Session = winmm's host side (Hello/Welcome/Roster/Goodbye, timeouts, star relay of State, events and AnimCmd). Rules = winmm's
//! match authority + respawn grant (900 s, 20 lives, sync every 1 s, elimination held 0.5 s, grant cooldown 2.5 s) + the ext's host
//! additions (spawn picker, time-out tie-break, loot authority).
//!
//! New against the Python: the State relay rate cap (`state_hz`, T2R_MATCHD_STATE_HZ, default 30). A player's State goes to the
//! others at most state_hz times a second (the newest one; older ones in between are dropped). A State whose action bytes
//! (flags, weapon, melee action, shot count) differ from the last one forwarded goes out at once, so a one-frame flag is never lost.
//!
//! The match knows nothing about sockets: it gets (slot, packet bytes, now) and queues (slot, packet bytes) in `out`.

use crate::channel::EventChannel;
use crate::json::Json;
use crate::log::PLog;
use crate::loot::{self, Loot, Tx};
use crate::rng::Rng;
use crate::spawns::{Living, Mask, SpawnPicker};
use crate::wire as W;
use std::collections::BTreeMap;

pub const MATCH_SECONDS: f64 = 900.0;
pub const START_LIVES: i64 = 20;
const SYNC_S: f64 = 1.0;
const ELIM_CONFIRM_S: f64 = 0.5;
const GRANT_COOLDOWN_S: f64 = 2.5;
const RESPAWN_GRACE_S: f64 = 3.0;
const ALIVE_STALE_S: f64 = 3.0;
pub const PEER_TIMEOUT_S: f64 = 5.0; // kNetTimeoutSeconds
const OWN_STATE_S: f64 = 1.0 / 30.0; // slot 0's State (the event carrier) at least this often per peer
const RESYNC_AT: [f64; 2] = [0.7, 3.5]; // peerresync.h RS_DELAY_MS
const INT_LIVES_FLOOR: i64 = 5;
const INT_LIVES_ADD: i64 = 10;
pub const MSG_SRVSPN: u8 = 0xA1; // ext -> slot 0 spawn reports (spawns.rs)
const CAP_SLACK_S: f64 = 0.004; // a 60 Hz sender's every second State still makes a 30 Hz cap (tick jitter)

#[derive(Clone, Debug, PartialEq)]
pub struct RosterEntry {
    pub name: Option<String>,
    pub team: Option<i64>,
}

pub type Roster = BTreeMap<u8, RosterEntry>;

/// Roster from the daemon's JSON ({"1": {"name", "team"}}), slots 1..7 only.
pub fn roster_from_json(v: Option<&Json>) -> Roster {
    let mut r = Roster::new();
    for (k, x) in crate::json::int_keyed(v) {
        if (1..W::MAX_SLOTS as i64).contains(&k) {
            let name = x.get("name").and_then(|n| match n {
                Json::Null => None,
                n => Some(n.as_string()),
            });
            let team = x.get("team").and_then(|t| t.as_i64());
            r.insert(k as u8, RosterEntry { name, team });
        }
    }
    r
}

pub struct Peer {
    pub slot: u8,
    pub chan: EventChannel,
    pub last_recv: f64,
    last_own: f64,
    pub name: String,
    pub look: String,
    pub fixed: Option<[u8; W::STATE_FIXED]>,
    pub seq: u32,
    pub state_at: f64,
    pub pos: Option<[f64; 3]>,
    pub hp: f64,
    resync: [f64; 2],
    // State rate cap
    fwd_at: f64,
    fwd_pending: bool,
    fwd_actions: [u8; 33],
}

#[derive(Clone, Default)]
pub struct SlotState {
    pub dead: bool,
    pub grace: f64,
    pub cooldown: f64,
}

#[derive(Default, Clone, Debug)]
pub struct Stats {
    pub inp: u64,
    pub out: u64,
    pub grants: u64,
    pub deaths: u64,
    pub relayed_events: u64,
    pub state_dropped: u64,
    pub ev: BTreeMap<String, u64>,
}

pub struct Match {
    pub sid: u32,
    log: PLog,
    pub roster: Roster,
    pub map_idx: i64,
    pub spawn_count: usize,
    pub mode: String,
    pub duration: f64,
    pub start_lives: i64,
    pub state_hz: f64,
    rng: Rng,
    pub peers: BTreeMap<u8, Peer>,
    pub ss: Vec<SlotState>,
    seq: u32,
    pub running: bool,
    pub expired: bool,
    pub remaining: f64,
    pub lives: [i64; 2],
    sync_acc: f64,
    elim: [f64; 2],
    pub over: Option<i64>,
    pub ended_at: Option<f64>,
    pub last_tick: Option<f64>,
    pub picker: SpawnPicker,
    pub loot: Loot,
    pub stats: Stats,
    last_any: f64,
    /// (slot, packet) to send; drained by the server after every call.
    pub out: Vec<(u8, Vec<u8>)>,
    /// (winner, info) results for the daemon; drained by the server.
    pub results: Vec<(i64, Json)>,
}

pub struct MatchCfg {
    pub map_idx: i64,
    pub spawns: usize,
    pub mode: String,
    pub duration: f64,
    pub lives: i64,
    pub state_hz: f64,
}

impl Match {
    pub fn new(sid: u32, roster: Roster, cfg: MatchCfg, spots: Vec<[f64; 3]>, mut rng: Rng, log: PLog) -> Match {
        let loot = Loot::new(&mut rng, spots, log.clone());
        Match {
            sid,
            picker: SpawnPicker::new(log.clone()),
            loot,
            log,
            roster,
            map_idx: cfg.map_idx,
            spawn_count: cfg.spawns,
            mode: cfg.mode,
            duration: cfg.duration,
            start_lives: cfg.lives,
            state_hz: cfg.state_hz,
            rng,
            peers: BTreeMap::new(),
            ss: vec![SlotState::default(); W::MAX_SLOTS],
            seq: 0,
            running: false,
            expired: false,
            remaining: cfg.duration,
            lives: [cfg.lives, cfg.lives],
            sync_acc: 0.0,
            elim: [0.0, 0.0],
            over: None,
            ended_at: None,
            last_tick: None,
            stats: Stats::default(),
            last_any: 0.0,
            out: Vec::new(),
            results: Vec::new(),
        }
    }

    // ---------------------------------------------------------------- helpers
    pub fn team_of(&self, slot: u8) -> u8 {
        team_of(&self.roster, slot)
    }

    fn send(&mut self, slot: u8, data: Vec<u8>) {
        self.stats.out += 1;
        self.out.push((slot, data));
    }

    fn roster_players(&self) -> Vec<(u8, String, String, u8)> {
        self.peers.values().map(|p| (p.slot, p.name.clone(), p.look.clone(), self.team_of(p.slot))).collect()
    }

    pub fn broadcast_roster(&mut self) {
        let body = W::build_roster(0xFF, &self.roster_players());
        let pkt = W::packet(W::ROSTER, W::SERVER_SLOT, 0, &body);
        let slots: Vec<u8> = self.peers.keys().copied().collect();
        for s in slots {
            self.send(s, pkt.clone());
        }
    }

    /// An event from slot 0 (the host's SendEvent): queued on each matching peer's channel, carried by our next State.
    pub fn send_event(&mut self, etype: u8, data: &[u8], target: u8, now: f64) {
        for (s, p) in self.peers.iter_mut() {
            if target == W::BROADCAST || target == *s {
                p.chan.queue(etype, W::SERVER_SLOT, target, data, now);
            }
        }
    }

    fn send_loot(&mut self, txs: Vec<Tx>, now: f64) {
        for (etype, data, target) in txs {
            self.send_event(etype, &data, target, now);
        }
    }

    fn flush(&mut self, now: f64, force: bool) {
        let slots: Vec<u8> = self.peers.keys().copied().collect();
        for s in slots {
            let p = self.peers.get_mut(&s).unwrap();
            if force || p.chan.due(now) || now - p.last_own >= OWN_STATE_S {
                let blk = p.chan.write_block(now);
                p.last_own = now;
                self.seq = self.seq.wrapping_add(1);
                let pkt = W::packet(W::STATE, W::SERVER_SLOT, self.seq, &W::server_state(&blk));
                self.send(s, pkt);
            }
        }
    }

    // ---------------------------------------------------------------- packets
    /// A datagram from relay slot `slot` (the relay checked the address binding).
    pub fn on_packet(&mut self, slot: u8, data: &[u8], now: f64) {
        self.stats.inp += 1;
        let Some((ver, ptype, sender, seq)) = W::parse_header(data) else { return };
        let body = &data[W::HDR_LEN..];
        if ptype == W::HELLO {
            self.hello(slot, ver, body, now);
            return;
        }
        let Some(p) = self.peers.get_mut(&slot) else { return };
        if sender != slot {
            return;
        }
        p.last_recv = now;
        match ptype {
            W::STATE => self.state(slot, seq, body, now),
            W::ANIMCMD => {
                let slots: Vec<u8> = self.peers.keys().copied().filter(|&s| s != slot).collect();
                for s in slots {
                    self.send(s, data.to_vec());
                }
            }
            W::GOODBYE => self.drop_peer(slot, "goodbye"),
            _ => {}
        }
    }

    fn hello(&mut self, slot: u8, ver: u16, body: &[u8], now: f64) {
        if let Some(p) = self.peers.get_mut(&slot) {
            p.last_recv = now;
            let pkt = W::packet(W::WELCOME, W::SERVER_SLOT, 0, &W::build_roster(slot, &self.roster_players()));
            self.send(slot, pkt);
            return;
        }
        let rej = |this: &mut Match, why: u8| {
            let mut b = vec![why];
            b.extend_from_slice(&W::PROTO_VERSION.to_le_bytes());
            let pkt = W::packet(W::REJECT, W::SERVER_SLOT, 0, &b);
            this.send(slot, pkt);
        };
        if ver != W::PROTO_VERSION {
            rej(self, W::REJECT_VERSION);
            self.log.line(&format!("slot {} rejected: protocol {} != {}", slot, ver, W::PROTO_VERSION));
            return;
        }
        let Some(r) = self.roster.get(&slot) else {
            rej(self, W::REJECT_FULL);
            self.log.line(&format!("slot {} rejected: not in the match roster", slot));
            return;
        };
        let (hname, look) = W::parse_hello(body);
        let name = r.name.clone().filter(|n| !n.is_empty()).unwrap_or_else(|| if hname.is_empty() { format!("Player {}", slot + 1) } else { hname });
        let p = Peer {
            slot,
            chan: EventChannel::new(),
            last_recv: now,
            last_own: 0.0,
            name: name.clone(),
            look: look.clone(),
            fixed: None,
            seq: 0,
            state_at: 0.0,
            pos: None,
            hp: 100.0,
            resync: [now + RESYNC_AT[0], now + RESYNC_AT[1]],
            fwd_at: f64::NEG_INFINITY,
            fwd_pending: false,
            fwd_actions: [0; 33],
        };
        self.peers.insert(slot, p);
        self.ss[slot as usize] = SlotState::default();
        self.log.line(&format!("slot {} '{}' joined (team {}, look '{}'), {} connected", slot, name, self.team_of(slot), look, self.peers.len()));
        let pkt = W::packet(W::WELCOME, W::SERVER_SLOT, 0, &W::build_roster(slot, &self.roster_players()));
        self.send(slot, pkt);
        self.broadcast_roster();
    }

    fn drop_peer(&mut self, slot: u8, why: &str) {
        if self.peers.remove(&slot).is_some() {
            self.log.line(&format!("slot {} dropped ({}), {} connected", slot, why, self.peers.len()));
            self.broadcast_roster();
        }
    }

    fn forward_state(&mut self, slot: u8, now: f64) {
        let p = self.peers.get_mut(&slot).unwrap();
        let Some(fixed) = p.fixed else { return };
        p.fwd_at = now;
        p.fwd_pending = false;
        p.fwd_actions.copy_from_slice(&fixed[W::ACTION_BYTES]);
        let pkt = W::packet(W::STATE, slot, p.seq, &fixed);
        let slots: Vec<u8> = self.peers.keys().copied().filter(|&s| s != slot).collect();
        for s in slots {
            self.send(s, pkt.clone());
        }
    }

    fn state(&mut self, slot: u8, seq: u32, body: &[u8], now: f64) {
        let Some((pos, hp)) = W::state_info(body) else { return };
        let fixed = W::state_strip_events(body);
        let cap = self.state_hz > 0.0;
        let p = self.peers.get_mut(&slot).unwrap();
        p.fixed = Some(fixed);
        p.seq = seq;
        p.state_at = now;
        p.pos = Some(pos);
        p.hp = hp;
        let due = !cap || now - p.fwd_at >= 1.0 / self.state_hz - CAP_SLACK_S || p.fwd_actions[..] != fixed[W::ACTION_BYTES];
        if p.fwd_pending {
            self.stats.state_dropped += 1; // the held State is replaced by this newer one (sent now or held in its place)
        }
        if !due {
            p.fwd_pending = true;
        }
        self.picker.note_position(slot, pos, now);
        if due {
            self.forward_state(slot, now);
        }
        let evb = W::state_events(body);
        if evb.is_empty() {
            return;
        }
        let evs = self.peers.get_mut(&slot).unwrap().chan.read_block(evb);
        for (etype, sender, target, data) in evs {
            let k = format!("{:02x}>{:02x}{}", etype, target, if sender == slot { String::new() } else { format!(" from {}", sender) });
            if !self.stats.ev.contains_key(&k) {
                self.log.line(&format!("event seen: type 0x{:02x} sender {} target {} ({} B) on slot {}'s link", etype, sender, target, data.len(), slot));
            }
            *self.stats.ev.entry(k).or_insert(0) += 1;
            if sender != slot {
                continue;
            }
            if target == W::BROADCAST || target == W::SERVER_SLOT {
                self.on_event(slot, etype, &data, now);
            }
            if target == W::SERVER_SLOT {
                continue;
            }
            for (s, q) in self.peers.iter_mut() {
                if *s != slot && (target == W::BROADCAST || target == *s) {
                    q.chan.queue(etype, sender, target, &data, now);
                    self.stats.relayed_events += 1;
                }
            }
        }
        self.flush(now, false);
    }

    // ---------------------------------------------------------------- events for the host
    fn on_event(&mut self, s: u8, etype: u8, data: &[u8], now: f64) {
        match etype {
            W::EV_RESPAWN_REQ => self.request_respawn(s, now, false),
            W::EV_DEATH if data.len() >= W::DEATH_LEN => {
                let (victim, killer) = (data[9], data[10]);
                if victim == s {
                    self.ss[s as usize].dead = true;
                    self.stats.deaths += 1;
                    if let Some(pos) = self.peers.get(&s).and_then(|p| p.pos) {
                        let t = self.team_of(s);
                        self.picker.note_death(pos, t, now);
                    }
                    let k = if killer != 0xFF { killer.to_string() } else { "-".into() };
                    self.log.line(&format!("death: slot {} (killer {}), lives {:?}", s, k, self.lives));
                }
            }
            W::EV_PING if data.len() >= W::PING_LEN => {
                let (ms, host_ping, reply) = (W::rd_u32(data, 0), W::rd_u16(data, 4), data[6]);
                if reply == 0 {
                    self.send_event(W::EV_PING, &W::ping(ms, host_ping, 1), s, now);
                }
            }
            MSG_SRVSPN => self.spawn_report(s, data, now),
            loot::MSG_CLOOT | loot::MSG_MEDKIT | loot::MSG_ISPOT => {
                let mut txs = Vec::new();
                let peers = &self.peers;
                let near = |slot: u8, at: [f64; 3], maxxz: f64, maxy: f64| -> bool {
                    match peers.get(&slot).and_then(|p| p.pos) {
                        None => true,
                        Some(pos) => {
                            let (dx, dz) = (pos[0] - at[0], pos[2] - at[2]);
                            dx * dx + dz * dz <= maxxz * maxxz && (pos[1] - at[1]).abs() <= maxy
                        }
                    }
                };
                self.loot.on_event(etype, s, data, now, &near, &mut txs);
                self.send_loot(txs, now);
            }
            _ => {}
        }
    }

    fn spawn_report(&mut self, slot: u8, d: &[u8], now: f64) {
        if d.len() >= 5 && d[0] == 1 {
            let (n, first, k) = (d[2] as usize, d[3] as usize, d[4] as usize);
            let rows: Vec<[f64; 5]> = (0..k)
                .filter(|i| 5 + 20 * (i + 1) <= d.len())
                .map(|i| {
                    let o = 5 + 20 * i;
                    [0, 1, 2, 3, 4].map(|j| W::rd_f32(d, o + 4 * j) as f64)
                })
                .collect();
            self.picker.table_chunk(slot, n, first, &rows);
        } else if d.len() >= 3 && d[0] == 2 {
            let (n, strat) = (d[1] as usize, d[2]);
            let nb = (n + 7) / 8;
            if nb == 0 || d.len() < 3 + 4 * nb {
                return;
            }
            let m = |i: usize| Mask::from_le(&d[3 + i * nb..3 + (i + 1) * nb]);
            let pos = self.peers.get(&slot).and_then(|p| p.pos);
            let team = self.team_of(slot);
            self.picker.vis_report(slot, team, pos, m(0), m(1), m(2), m(3), strat, now);
        }
    }

    // ---------------------------------------------------------------- rules
    /// As the Python: a player seen alive (health > 0) also loses the rest of their respawn grace.
    pub fn alive(&mut self, s: u8) -> bool {
        let Some(p) = self.peers.get(&s) else { return false };
        if p.fixed.is_none() || self.last_tick.unwrap_or(0.0) - p.state_at > ALIVE_STALE_S {
            return true;
        }
        if p.hp > 0.0 {
            self.ss[s as usize].grace = 0.0;
            return true;
        }
        self.ss[s as usize].grace > 0.0
    }

    fn living(&self) -> Living {
        self.peers
            .iter()
            .filter(|(s, p)| p.pos.is_some() && !self.ss[**s as usize].dead && p.hp > 0.0)
            .map(|(s, p)| (*s, (p.pos.unwrap(), self.team_of(*s))))
            .collect()
    }

    pub fn request_respawn(&mut self, s: u8, now: f64, forced: bool) {
        if !self.peers.contains_key(&s) || self.over.is_some() || self.ss[s as usize].cooldown > 0.0 {
            return;
        }
        let team = self.team_of(s);
        let charge = self.ss[s as usize].dead;
        if charge && self.lives[team as usize] <= 0 {
            self.log.line(&format!("respawn: slot {} denied (team {} out of lives)", s, team));
            return;
        }
        let living = self.living();
        let roster = self.roster.clone();
        let tof = move |x: u8| team_of(&roster, x);
        let mut pick;
        if self.picker.n >= 2 {
            let (_p, qual) = self.picker.eval(s, &living, &tof, now, false, &mut self.rng);
            if !qual && !forced {
                let w = *self.picker.wait.entry(s).or_insert(now);
                if now - w < 1.0 {
                    return; // deferred: tick() forces it after 1 s (SPN_WAIT_MS)
                }
            }
            pick = self.picker.eval(s, &living, &tof, now, true, &mut self.rng).0;
        } else {
            pick = 0;
        }
        self.picker.wait.remove(&s);
        if pick == 0 {
            pick = self.picker.fallback(s, &living, &tof, self.spawn_count, &mut self.rng);
        }
        let sid = W::fnv64(&format!("to1-spawn-point-{}", pick));
        self.ss[s as usize].cooldown = GRANT_COOLDOWN_S;
        self.send_event(W::EV_RESPAWN_GRANT, &W::grant(sid, s, (team == 1) as u8), W::BROADCAST, now);
        if charge {
            self.ss[s as usize].dead = false;
            self.lives[team as usize] = (self.lives[team as usize] - 1).max(0);
        }
        self.ss[s as usize].grace = RESPAWN_GRACE_S;
        self.stats.grants += 1;
        self.log.line(&format!(
            "respawn: grant slot {} -> R{}{}, lives {:?}",
            s,
            pick,
            if charge { "" } else { " (no recorded death: no charge)" },
            self.lives
        ));
        self.flush(now, false);
    }

    fn side_eliminated(&mut self, team: u8) -> bool {
        if !self.running || self.lives[team as usize] > 0 {
            return false;
        }
        let on: Vec<u8> = self.peers.keys().copied().filter(|&s| self.team_of(s) == team).collect();
        !on.is_empty() && !on.iter().any(|&s| self.alive(s)) // short-circuits like the Python's any()
    }

    fn tiebreak(&self) -> i64 {
        let mut dead = [0u32; 2];
        for (s, p) in &self.peers {
            let st = &self.ss[*s as usize];
            if st.dead || (p.fixed.is_some() && p.hp <= 0.0 && st.grace <= 0.0) {
                dead[self.team_of(*s) as usize] += 1;
            }
        }
        let r = if dead[0] == dead[1] {
            2
        } else if dead[0] < dead[1] {
            0
        } else {
            1
        };
        self.log.line(&format!(
            "match end: reinforcements equal - dead right now team0 {} team1 {} -> {}",
            dead[0],
            dead[1],
            ["team 0 wins", "team 1 wins", "DRAW"][r as usize]
        ));
        r
    }

    pub fn end(&mut self, winner: i64, why: &str, now: f64) {
        if self.over.is_some() {
            return;
        }
        self.over = Some(winner);
        self.ended_at = Some(now);
        self.running = false;
        self.send_event(W::EV_MATCH_OVER, &[(winner as i8) as u8], W::BROADCAST, now);
        self.flush(now, true);
        self.log.line(&format!("MATCH OVER ({}): winner {}, lives {:?}, {:?}", why, winner, self.lives, self.stats));
        let info = Json::obj(vec![
            ("why", Json::str(why)),
            ("lives", Json::Arr(vec![Json::Int(self.lives[0]), Json::Int(self.lives[1])])),
            ("remaining", Json::Num((self.remaining * 10.0).round() / 10.0)),
        ]);
        self.results.push((winner, info));
    }

    pub fn tick(&mut self, now: f64) {
        let dt = match self.last_tick {
            None => 0.0,
            Some(t) => (now - t).clamp(0.0, 0.5),
        };
        self.last_tick = Some(now);
        let silent: Vec<u8> = self.peers.iter().filter(|(_, p)| now - p.last_recv > PEER_TIMEOUT_S).map(|(s, _)| *s).collect();
        for s in silent {
            self.drop_peer(s, &format!("silent {:.0} s", PEER_TIMEOUT_S));
        }
        for st in self.ss.iter_mut() {
            st.grace = (st.grace - dt).max(0.0);
            st.cooldown = (st.cooldown - dt).max(0.0);
        }
        // State rate cap: a held State goes out once its interval has passed
        if self.state_hz > 0.0 {
            let iv = 1.0 / self.state_hz - CAP_SLACK_S;
            let due: Vec<u8> = self.peers.iter().filter(|(_, p)| p.fwd_pending && now - p.fwd_at >= iv).map(|(s, _)| *s).collect();
            for s in due {
                self.forward_state(s, now);
            }
        }
        if self.over.is_none() && !self.peers.is_empty() {
            if !self.running && !self.expired {
                self.running = true;
                self.remaining = self.duration;
                self.sync_acc = SYNC_S;
                self.loot.start(now);
                self.log.line(&format!("match live: {:.0} s, lives {:?}, map {}, mode '{}'", self.duration, self.lives, self.map_idx, self.mode));
            }
            if self.running {
                self.remaining = (self.remaining - dt).max(0.0);
                if self.remaining <= 0.0 {
                    self.expired = true;
                }
            }
            if self.mode == "interrogation" && self.lives[0].min(self.lives[1]) < INT_LIVES_FLOOR {
                self.lives = [self.lives[0] + INT_LIVES_ADD, self.lives[1] + INT_LIVES_ADD];
                self.log.line(&format!("interrogation: team lives topped up -> {:?}", self.lives));
            }
            self.sync_acc += dt;
            if self.sync_acc >= SYNC_S {
                self.sync_acc -= SYNC_S;
                let ts = W::timer_sync(self.running, self.remaining, self.duration, self.lives[0].clamp(0, 255) as u8, self.lives[1].clamp(0, 255) as u8);
                self.send_event(W::EV_TIMER_SYNC, &ts, W::BROADCAST, now);
            }
            let waiting: Vec<(u8, f64)> = self.picker.wait.iter().map(|(s, t)| (*s, *t)).collect();
            for (s, t) in waiting {
                if now - t >= 1.0 {
                    self.log.line(&format!("spawn pick: slot {} wait cap reached, forcing the respawn", s));
                    self.request_respawn(s, now, true);
                    self.picker.wait.remove(&s);
                }
            }
            for t in 0..2u8 {
                self.elim[t as usize] = if self.side_eliminated(t) { self.elim[t as usize] + dt } else { 0.0 };
            }
            let (e0, e1) = (self.elim[0] >= ELIM_CONFIRM_S, self.elim[1] >= ELIM_CONFIRM_S);
            if self.expired || e0 || e1 {
                let w = if e0 != e1 {
                    if e0 {
                        1
                    } else {
                        0
                    }
                } else if self.lives[0] != self.lives[1] {
                    if self.lives[0] > self.lives[1] {
                        0
                    } else {
                        1
                    }
                } else {
                    self.tiebreak()
                };
                let why = if self.expired && !(e0 || e1) { "time up" } else { "elimination" };
                self.end(w, why, now);
            }
        }
        let mut resync_to = Vec::new();
        for (s, p) in self.peers.iter_mut() {
            for at in p.resync.iter_mut() {
                if *at > 0.0 && now >= *at {
                    *at = 0.0;
                    if self.running {
                        resync_to.push(*s);
                    }
                }
            }
        }
        let mut txs = Vec::new();
        for s in resync_to {
            self.loot.resync(s, now, &mut txs);
        }
        self.loot.tick(now, &mut txs);
        self.send_loot(txs, now);
        self.flush(now, false);
    }

    pub fn last_recv_any(&mut self) -> f64 {
        for p in self.peers.values() {
            self.last_any = self.last_any.max(p.last_recv);
        }
        self.last_any
    }

    pub fn status(&self) -> Json {
        let players = Json::Obj(self.peers.iter().map(|(s, p)| (s.to_string(), Json::Str(p.name.clone()))).collect());
        let st = &self.stats;
        Json::obj(vec![
            ("sid", Json::Str(format!("{:08x}", self.sid))),
            ("players", players),
            ("running", Json::Bool(self.running)),
            ("remaining", Json::Num((self.remaining * 10.0).round() / 10.0)),
            ("lives", Json::Arr(vec![Json::Int(self.lives[0]), Json::Int(self.lives[1])])),
            ("over", self.over.map(Json::Int).unwrap_or(Json::Null)),
            (
                "stats",
                Json::obj(vec![
                    ("in", Json::Int(st.inp as i64)),
                    ("out", Json::Int(st.out as i64)),
                    ("grants", Json::Int(st.grants as i64)),
                    ("deaths", Json::Int(st.deaths as i64)),
                    ("relayed_events", Json::Int(st.relayed_events as i64)),
                    ("state_dropped", Json::Int(st.state_dropped as i64)),
                ]),
            ),
        ])
    }
}

pub fn team_of(roster: &Roster, slot: u8) -> u8 {
    match roster.get(&slot).and_then(|r| r.team) {
        Some(t) => (t & 1) as u8,
        None => slot & 1,
    }
}
