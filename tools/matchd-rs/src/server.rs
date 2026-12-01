//! matchd core without sockets: relay framing, control requests, matches. Port of tools/matchd/server.py (class Server).
//!
//!   UDP: [00][u32 sid][u8 slot] HELLO -> [01]; [02][u32 sid][u8 src][u8 dst][payload] DATA; [03][4 B nonce] PING -> [04][nonce].
//!        Every DATA must go to dst 0 (the server); the server answers with src 0 (the host link). The sender's src is its own
//!        player slot, 0 included: matchd is no seat, every slot 0..MAX_SLOTS-1 is a player.
//! [05][u32 sid][u8 src][u8 dst][payload] VOICE: the ext's own voice socket. Unreliable, forwarded as is to dst's voice
//!        address; dst 0xFF = bind only (keepalive, answered [06], nothing forwarded). Taken only from the IP of src's relay address.
//!   Control (one JSON object per line, see main.rs for the link):
//!        daemon -> matchd: {"op": "create", "sid", "gen", "roster": {slot: {"name", "team"}} (slots 0..N-1, all players), "map", "spawns", "mode", "duration", "lives"}
//!                          {"op": "roster", "sid", "roster"} | {"op": "end", "sid", "winner", "why"} | {"op": "close", "sid"}
//!                          {"op": "join", "sid", "slot", "name", "team"}       join in progress (see tools/matchd/server.py for the full spec)
//!                          {"op": "intstate", "sid", "stages": [s0, s1], "progress": [p0, p1], "need": 5}   interrogation progress
//!                          {"op": "ping", "t"} | {"op": "status"}
//!                          {"op": "rec_keep", "sid", "gen"?} keep the match's recording (a player report: moved into <rec dir>/keep,
//!                          never swept) | {"op": "rec_list"} the recordings on disk (rec.rs, T2R_MATCHD_REC_DIR); a link whose
//!                          auth line has "ro": true is a reader (the replay pull job): rec_list only, never the daemon's queued lines
//!        matchd -> daemon: {"ev": "result", "sid", "gen", "winner", "info"} | {"ev": "closed", "sid", "gen", "why"} | {"ev": "pong", "t", "matches"}
//!                          {"ev": "status", "matches": [...]}
//!        Results wait for a daemon link (kept until one is connected and has read them).

use crate::game::{roster_from_json, Match, MatchCfg, WINTER_MAPS};
use crate::loot::SpotDef;
use crate::json::Json;
use crate::log::Log;
use crate::rng::Rng;
use std::collections::{BTreeMap, HashMap};
use std::net::{IpAddr, SocketAddr};

pub const TICK_HZ: f64 = 60.0;
const REBIND_S: f64 = 5.0;
const CLOSE_AFTER_OVER_S: f64 = 20.0;
const CLOSE_EMPTY_S: f64 = 240.0; // since the last create / update from the daemon (vote + countdown + level load can take > 90 s)
const PING_PPS: u32 = 50; // per source address
const MATCH_PANICS_CLOSE: u32 = 3;
const VOICE_PPS: u32 = 400; // per (match, sender): 50 frames a second x up to 7 receivers, with room
const VOICE_MAX: usize = 600;

#[derive(Default, Clone, Debug)]
pub struct Counters {
    pub udp_in: u64,
    pub udp_out: u64,
    pub bad: u64,
    pub refused: u64,
    pub panics: u64,
}

pub struct Server {
    pub secret: String,
    pub log: Log,
    rng: Rng,
    pub itemspots: BTreeMap<i64, Vec<SpotDef>>,
    pub state_hz: f64,
    pub default_duration: f64,
    pub matches: BTreeMap<u32, Match>,
    created: HashMap<u32, f64>,
    gen: HashMap<u32, i64>,
    pub addr: HashMap<(u32, u8), SocketAddr>,
    addr_ts: HashMap<(u32, u8), f64>,
    ping_budget: HashMap<IpAddr, (f64, u32)>,
    /// (sid, slot) -> the ext's voice socket address (VOICE 0x05), and its per-second packet budget
    vaddr: HashMap<(u32, u8), SocketAddr>,
    vbudget: HashMap<(u32, u8), (f64, u32)>,
    pub voice_fwd: u64,
    /// sid -> caught panics of its match tick
    match_panics: HashMap<u32, u32>,
    pub counters: Counters,
    /// datagrams to send (drained by the socket layer)
    pub udp_out: Vec<(SocketAddr, Vec<u8>)>,
    /// lines for the daemon: kept here while no daemon link is up
    pub outbox: Vec<String>,
    /// lines for the linked daemon(s) (drained by the socket layer)
    pub emit_q: Vec<String>,
    pub linked: bool,
    /// match recordings (rec.rs): None = off (T2R_MATCHD_REC_DIR unset)
    pub rec_cfg: Option<crate::rec::RecCfg>,
    rec_sweep_at: f64,
}

impl Server {
    pub fn new(secret: &str, itemspots: BTreeMap<i64, Vec<SpotDef>>, rng: Rng, log: Log, state_hz: f64) -> Server {
        Server {
            secret: secret.to_string(),
            log,
            rng,
            itemspots,
            state_hz,
            default_duration: 900.0,
            matches: BTreeMap::new(),
            created: HashMap::new(),
            gen: HashMap::new(),
            addr: HashMap::new(),
            addr_ts: HashMap::new(),
            ping_budget: HashMap::new(),
            vaddr: HashMap::new(),
            vbudget: HashMap::new(),
            voice_fwd: 0,
            match_panics: HashMap::new(),
            counters: Counters::default(),
            udp_out: Vec::new(),
            outbox: Vec::new(),
            emit_q: Vec::new(),
            linked: false,
            rec_cfg: crate::rec::RecCfg::from_env(),
            rec_sweep_at: 0.0,
        }
    }

    // ---------------------------------------------------------------- UDP
    pub fn datagram(&mut self, data: &[u8], addr: SocketAddr, now: f64) {
        self.counters.udp_in += 1;
        if data.is_empty() {
            return;
        }
        match data[0] {
            0x03 if data.len() >= 5 => {
                if self.ping_budget.len() > 100_000 {
                    self.ping_budget.retain(|_, b| now - b.0 < 1.0);
                }
                let b = self.ping_budget.entry(addr.ip()).or_insert((now, 0));
                if now - b.0 >= 1.0 {
                    *b = (now, 0);
                }
                b.1 += 1;
                if b.1 <= PING_PPS {
                    let mut r = vec![0x04];
                    r.extend_from_slice(&data[1..5]);
                    self.sendto(r, addr);
                }
            }
            0x00 if data.len() >= 6 => {
                let sid = u32::from_le_bytes(data[1..5].try_into().unwrap());
                let slot = data[5];
                let ok = self.matches.get(&sid).map(|m| m.roster.contains_key(&slot)).unwrap_or(false);
                if !ok {
                    self.counters.refused += 1;
                    return;
                }
                let cur = self.addr.get(&(sid, slot)).copied();
                if cur != Some(addr) {
                    // (pre-mortem item 8): the same REBIND_S guard as DATA: a slot still heard from its own address is not taken over by
                    // another address's HELLO (any player of the match knows the sid and every slot number)
                    if cur.is_some() && now - self.addr_ts.get(&(sid, slot)).copied().unwrap_or(0.0) < REBIND_S {
                        self.counters.refused += 1;
                        return;
                    }
                    self.log.line(&format!("[{:08x}] relay hello slot {} from {}{}", sid, slot, addr, if cur.is_some() { " (rebind)" } else { "" }));
                }
                self.addr.insert((sid, slot), addr);
                self.addr_ts.insert((sid, slot), now);
                self.sendto(vec![0x01], addr);
            }
            0x02 if data.len() >= 7 => {
                let sid = u32::from_le_bytes(data[1..5].try_into().unwrap());
                let (src, dst) = (data[5], data[6]);
                let ok = self.matches.get(&sid).map(|m| m.roster.contains_key(&src)).unwrap_or(false);
                if !ok || dst != 0 {
                    self.counters.refused += 1;
                    return;
                }
                let cur = self.addr.get(&(sid, src)).copied();
                if cur != Some(addr) {
                    if cur.is_some() && now - self.addr_ts.get(&(sid, src)).copied().unwrap_or(0.0) < REBIND_S {
                        self.counters.refused += 1;
                        return;
                    }
                    self.addr.insert((sid, src), addr);
                }
                self.addr_ts.insert((sid, src), now);
                let m = self.matches.get_mut(&sid).unwrap();
                if let Some(r) = m.rec.as_mut() {
                    r.put(crate::rec::K_UP, src, now, &data[7..]);
                }
                m.on_packet(src, &data[7..], now);
                self.drain_match(sid);
            }
            0x05 if data.len() >= 7 && data.len() <= 7 + VOICE_MAX => {
                let sid = u32::from_le_bytes(data[1..5].try_into().unwrap());
                let (src, dst) = (data[5], data[6]);
                let Some(m) = self.matches.get(&sid) else {
                    self.counters.refused += 1;
                    return;
                };
                // the voice socket is another port of the same player: only the IP of src's game (relay) address may speak for src
                let same_ip = self.addr.get(&(sid, src)).is_some_and(|a| a.ip() == addr.ip());
                if !m.roster.contains_key(&src) || !same_ip || (dst != 0xFF && (dst == src || !m.roster.contains_key(&dst))) {
                    self.counters.refused += 1;
                    return;
                }
                if self.vaddr.get(&(sid, src)) != Some(&addr) {
                    self.log.line(&format!("[{:08x}] voice socket slot {} from {}", sid, src, addr));
                    self.vaddr.insert((sid, src), addr);
                }
                if dst == 0xFF {
                    self.sendto(vec![0x06], addr); // bind ack: the ext uses this socket only while matchd answers
                    return;
                }
                let b = self.vbudget.entry((sid, src)).or_insert((now, 0));
                if now - b.0 >= 1.0 {
                    *b = (now, 0);
                }
                b.1 += 1;
                if b.1 > VOICE_PPS {
                    self.counters.refused += 1;
                    return;
                }
                if let Some(&to) = self.vaddr.get(&(sid, dst)) {
                    self.voice_fwd += 1;
                    self.sendto(data.to_vec(), to);
                }
            }
            _ => self.counters.bad += 1,
        }
    }

    fn sendto(&mut self, data: Vec<u8>, addr: SocketAddr) {
        self.counters.udp_out += 1;
        self.udp_out.push((addr, data));
    }

    /// Move a match's queued packets / results out (relay framing + address lookup).
    fn drain_match(&mut self, sid: u32) {
        let Some(m) = self.matches.get_mut(&sid) else { return };
        let out = std::mem::take(&mut m.out);
        let results = std::mem::take(&mut m.results);
        for (slot, payload) in out {
            if let Some(&a) = self.addr.get(&(sid, slot)) {
                let mut d = Vec::with_capacity(7 + payload.len());
                d.push(0x02);
                d.extend_from_slice(&sid.to_le_bytes());
                d.push(0);
                d.push(slot);
                d.extend_from_slice(&payload);
                self.counters.udp_out += 1;
                self.udp_out.push((a, d));
            }
        }
        let gen = self.gen.get(&sid).copied().unwrap_or(0);
        for (winner, info) in results {
            self.emit(Json::obj(vec![("ev", Json::str("result")), ("sid", Json::Int(sid as i64)), ("gen", Json::Int(gen)), ("winner", Json::Int(winner)), ("info", info)]));
        }
    }

    // ---------------------------------------------------------------- control
    /// One control request -> reply (or None).
    pub fn control(&mut self, req: &Json, now: f64) -> Option<Json> {
        let op = req.get("op").map(|o| o.as_string()).unwrap_or_default();
        let sid_of = |r: &Json| r.get("sid").and_then(|v| v.as_i64()).map(|v| v as u32);
        if matches!(op.as_str(), "create" | "roster" | "end" | "join" | "intstate") {
            if let Some(m) = sid_of(req).and_then(|s| self.matches.get_mut(&s)) {
                if let Some(r) = m.rec.as_mut() {
                    r.put(crate::rec::K_CTL, 0, now, req.dump().as_bytes());
                }
            }
        }
        match op.as_str() {
            "create" => {
                let Some(sid) = sid_of(req) else { return Some(err("create without sid")) };
                let roster = roster_from_json(req.get("roster"));
                let gen = req.get("gen").and_then(|v| v.as_i64()).unwrap_or(0);
                if self.matches.contains_key(&sid) && self.gen.get(&sid).copied().unwrap_or(0) != gen {
                    // same sid (a hash of the lineup), new match: drop the old one
                    self.log.line(&format!("[{:08x}] new match generation {:08x} (was {:08x}) - the old match is dropped", sid, gen, self.gen.get(&sid).copied().unwrap_or(0)));
                    self.close(sid, "replaced by a new match");
                }
                if self.matches.contains_key(&sid) {
                    // the daemon re-syncs: vote winner map, mode at the start, JIP / team moves
                    let spots = req.get("map").and_then(|v| v.as_i64()).map(|mi| self.itemspots.get(&mi).cloned().unwrap_or_default());
                    let m = self.matches.get_mut(&sid).unwrap();
                    let changed = m.roster != roster;
                    m.roster = roster;
                    if let Some(mi) = req.get("map").and_then(|v| v.as_i64()) {
                        if mi != m.map_idx && !m.running {
                            m.map_idx = mi;
                            m.winter = WINTER_MAPS.contains(&mi);
                            m.loot.set_spots(spots.unwrap_or_default());
                        }
                    }
                    if let Some(sp) = req.get("spawns").and_then(|v| v.as_i64()) {
                        m.spawn_count = sp.max(0) as usize;
                    }
                    if let Some(md) = req.get("mode").map(|v| v.as_string()).filter(|s| !s.is_empty()) {
                        m.mode = md;
                    }
                    if changed {
                        m.broadcast_roster();
                    }
                    let line = format!("[{:08x}] updated: map {}, mode '{}', roster {}", sid, m.map_idx, m.mode, roster_line(&m.roster));
                    self.created.insert(sid, now); // (the empty-match timer counts from the daemon's latest word)
                    self.log.line(&line);
                    self.drain_match(sid);
                    return Some(Json::obj(vec![("ev", Json::str("created")), ("sid", Json::Int(sid as i64)), ("again", Json::Bool(true))]));
                }
                let map_idx = req.get("map").and_then(|v| v.as_i64()).unwrap_or(0);
                let cfg = MatchCfg {
                    map_idx,
                    spawns: req.get("spawns").and_then(|v| v.as_i64()).unwrap_or(8).max(0) as usize,
                    mode: req.get("mode").map(|v| v.as_string()).unwrap_or_default(),
                    duration: req.get("duration").and_then(|v| v.as_f64()).unwrap_or(self.default_duration),
                    lives: req.get("lives").and_then(|v| v.as_i64()).unwrap_or(20),
                    state_hz: self.state_hz,
                };
                let spots = self.itemspots.get(&map_idx).cloned().unwrap_or_default();
                let seed = self.rng.next_u64();
                let mrng = Rng::new(seed);
                let plog = self.log.prefixed(format!("[{:08x}]", sid));
                // recording on: the match's own log lines go into it too (K_LOG; the tap must be on before Match::new clones the log)
                let plog = if self.rec_cfg.is_some() { plog.tapped() } else { plog };
                let mut m = Match::new(sid, roster, cfg, spots, mrng, plog);
                if let Some(rc) = self.rec_cfg.as_ref() {
                    match crate::rec::Recorder::create(rc, sid, gen, now) {
                        Ok(mut r) => {
                            let meta = Json::obj(vec![
                                ("sid", Json::Int(sid as i64)),
                                ("gen", Json::Int(gen)),
                                ("map", Json::Int(m.map_idx)),
                                ("mode", Json::str(&m.mode)),
                                ("duration", Json::Num(m.duration)),
                                ("lives", Json::Int(m.start_lives)),
                                ("spawns", Json::Int(m.spawn_count as i64)),
                                ("roster", req.get("roster").cloned().unwrap_or(Json::Null)),
                                ("seed", Json::Str(format!("{:016x}", seed))),
                                ("state_hz", Json::Num(self.state_hz)),
                                ("unix", Json::Int(crate::rec::unix_now() as i64)),
                                ("slots", Json::Int(crate::wire::MAX_SLOTS as i64)),
                                ("matchd", Json::str(env!("CARGO_PKG_VERSION"))),
                            ]);
                            r.put(crate::rec::K_META, 0, now, meta.dump().as_bytes());
                            self.log.line(&format!("[{:08x}] recording to {}", sid, r.path.display()));
                            m.rec = Some(r);
                        }
                        Err(e) => self.log.line(&format!("[{:08x}] recording off: {}", sid, e)),
                    }
                }
                let line = format!("created: map {}, mode '{}', roster {}", m.map_idx, m.mode, roster_line(&m.roster));
                if let Some(r) = m.rec.as_mut() {
                    r.put(crate::rec::K_LOG, 0, now, line.as_bytes());
                }
                self.log.line(&format!("[{:08x}] {}", sid, line));
                self.matches.insert(sid, m);
                self.gen.insert(sid, gen);
                self.created.insert(sid, now);
                Some(Json::obj(vec![("ev", Json::str("created")), ("sid", Json::Int(sid as i64))]))
            }
            "roster" => {
                let sid = sid_of(req).unwrap_or(0);
                let ok = if let Some(m) = self.matches.get_mut(&sid) {
                    m.roster = roster_from_json(req.get("roster"));
                    m.broadcast_roster();
                    true
                } else {
                    false
                };
                self.drain_match(sid);
                Some(Json::obj(vec![("ev", Json::str("roster")), ("sid", req.get("sid").cloned().unwrap_or(Json::Null)), ("ok", Json::Bool(ok))]))
            }
            "end" => {
                let sid = sid_of(req).unwrap_or(0);
                let ok = if let Some(m) = self.matches.get_mut(&sid) {
                    let w = req.get("winner").and_then(|v| v.as_i64()).unwrap_or(2);
                    let why = req.get("why").map(|v| v.as_string()).unwrap_or_else(|| "daemon".into());
                    m.end(w, &why, now);
                    true
                } else {
                    false
                };
                self.drain_match(sid);
                Some(Json::obj(vec![("ev", Json::str("ended")), ("sid", req.get("sid").cloned().unwrap_or(Json::Null)), ("ok", Json::Bool(ok))]))
            }
            "join" => {
                let sid = sid_of(req).unwrap_or(0);
                let slot = req.get("slot").and_then(|v| v.as_i64()).unwrap_or(-1);
                let name = req.get("name").map(|v| v.as_string()).unwrap_or_default();
                let team = req.get("team").and_then(|v| v.as_i64()).unwrap_or(slot & 1);
                let ok = self.matches.get_mut(&sid).map_or(false, |m| m.add_joiner(slot, &name, team));
                Some(Json::obj(vec![("ev", Json::str("joined")), ("sid", req.get("sid").cloned().unwrap_or(Json::Null)), ("slot", req.get("slot").cloned().unwrap_or(Json::Null)), ("ok", Json::Bool(ok))]))
            }
            "intstate" => {
                let sid = sid_of(req).unwrap_or(0);
                let pair = |k: &str| -> [i64; 2] {
                    match req.get(k) {
                        Some(Json::Arr(a)) => [a.get(0).and_then(|v| v.as_i64()).unwrap_or(0), a.get(1).and_then(|v| v.as_i64()).unwrap_or(0)],
                        _ => [0, 0],
                    }
                };
                let (st, pr) = (pair("stages"), pair("progress"));
                let need = req.get("need").and_then(|v| v.as_i64()).unwrap_or(5);
                let ok = self.matches.get_mut(&sid).map_or(false, |m| {
                    m.set_int_state(st, pr, need);
                    true
                });
                Some(Json::obj(vec![("ev", Json::str("intstate")), ("sid", req.get("sid").cloned().unwrap_or(Json::Null)), ("ok", Json::Bool(ok))]))
            }
            "close" => {
                if let Some(sid) = sid_of(req) {
                    self.close(sid, "daemon");
                }
                None
            }
            "rec_keep" => {
                let sid = sid_of(req).unwrap_or(0);
                let gen = req.get("gen").and_then(|v| v.as_i64());
                let mut what = "none";
                if let Some(m) = self.matches.get_mut(&sid) {
                    if gen.map_or(true, |g| self.gen.get(&sid).copied() == Some(g)) {
                        if let Some(r) = m.rec.as_mut() {
                            r.keep = true; // moved into keep/ when the match closes
                            what = "live";
                        }
                    }
                }
                let mut kept = Vec::new();
                if what == "none" {
                    if let Some(rc) = self.rec_cfg.as_ref() {
                        for p in crate::rec::find(&rc.dir, sid, gen) {
                            if p.parent().and_then(|d| d.file_name()).map_or(false, |n| n == "keep") {
                                kept.push(Json::Str(p.display().to_string()));
                                continue;
                            }
                            let k = rc.dir.join("keep");
                            let _ = std::fs::create_dir_all(&k);
                            if let Some(n) = p.file_name() {
                                let d = k.join(n);
                                if std::fs::rename(&p, &d).is_ok() {
                                    kept.push(Json::Str(d.display().to_string()));
                                }
                            }
                        }
                        if !kept.is_empty() {
                            what = "file";
                        }
                    }
                }
                self.log.line(&format!("[{:08x}] rec_keep: {}", sid, what));
                Some(Json::obj(vec![("ev", Json::str("rec_keep")), ("sid", Json::Int(sid as i64)), ("kept", Json::str(what)), ("files", Json::Arr(kept))]))
            }
            "rec_list" => {
                let mut files = Vec::new();
                if let Some(rc) = self.rec_cfg.as_ref() {
                    for d in [rc.dir.clone(), rc.dir.join("keep")] {
                        if let Ok(rd) = std::fs::read_dir(&d) {
                            for e in rd.flatten() {
                                let n = e.file_name().to_string_lossy().to_string();
                                if n.ends_with(".t2rr") || n.ends_with(".t2rr.part") {
                                    let len = e.metadata().map(|m| m.len()).unwrap_or(0);
                                    files.push(Json::obj(vec![("file", Json::Str(e.path().display().to_string())), ("bytes", Json::Int(len as i64))]));
                                }
                            }
                        }
                    }
                }
                Some(Json::obj(vec![("ev", Json::str("rec_list")), ("on", Json::Bool(self.rec_cfg.is_some())), ("files", Json::Arr(files))]))
            }
            "ping" => Some(Json::obj(vec![("ev", Json::str("pong")), ("t", req.get("t").cloned().unwrap_or(Json::Null)), ("matches", Json::Int(self.matches.len() as i64))])),
            "status" => {
                let c = &self.counters;
                Some(Json::obj(vec![
                    ("ev", Json::str("status")),
                    ("matches", Json::Arr(self.matches.values().map(|m| m.status()).collect())),
                    (
                        "counters",
                        Json::obj(vec![
                            ("udp_in", Json::Int(c.udp_in as i64)),
                            ("udp_out", Json::Int(c.udp_out as i64)),
                            ("bad", Json::Int(c.bad as i64)),
                            ("refused", Json::Int(c.refused as i64)),
                            ("panics", Json::Int(c.panics as i64)),
                        ]),
                    ),
                ]))
            }
            other => Some(err(&format!("unknown op '{}'", other))),
        }
    }

    pub fn emit(&mut self, ev: Json) {
        let line = ev.dump();
        if self.linked {
            self.emit_q.push(line);
        } else {
            self.outbox.push(line);
        }
    }

    pub fn close(&mut self, sid: u32, why: &str) {
        if let Some(m) = self.matches.get_mut(&sid) {
            m.flush_out();
        }
        self.drain_match(sid);
        let mut m = self.matches.remove(&sid);
        if let Some(mm) = m.as_mut() {
            mm.rec_log(None);
        }
        if let Some(r) = m.as_mut().and_then(|m| m.rec.as_mut()) {
            match r.finish(why) {
                Some(p) => self.log.line(&format!("[{:08x}] recording closed: {} ({} B)", sid, p.display(), r.bytes)),
                None => self.log.line(&format!("[{:08x}] recording could not be closed", sid)),
            }
        }
        self.created.remove(&sid);
        let gen = self.gen.remove(&sid).unwrap_or(0);
        self.addr.retain(|k, _| k.0 != sid);
        self.addr_ts.retain(|k, _| k.0 != sid);
        self.vaddr.retain(|k, _| k.0 != sid);
        self.vbudget.retain(|k, _| k.0 != sid);
        if m.is_some() {
            self.log.line(&format!("[{:08x}] closed ({})", sid, why));
            self.emit(Json::obj(vec![("ev", Json::str("closed")), ("sid", Json::Int(sid as i64)), ("gen", Json::Int(gen)), ("why", Json::str(why))]));
        }
    }

    /// Send the States every match queued for Bundles (72), then move them out. The main loop calls this after each pass over
    /// the socket, so one Bundle per link carries every State that pass forwarded to it.
    pub fn flush(&mut self) {
        let sids: Vec<u32> = self.matches.iter().filter(|(_, m)| m.has_queued()).map(|(s, _)| *s).collect();
        for sid in sids {
            self.matches.get_mut(&sid).unwrap().flush_out();
            self.drain_match(sid);
        }
    }

    /// flush() under each match's bundle window (T2R_MATCHD_BUNDLE_MS): a link's States wait for more to share its Bundle, at most
    /// the window (the tick sends everything)
    pub fn flush_due(&mut self, now: f64) {
        let sids: Vec<u32> = self.matches.iter().filter(|(_, m)| m.has_queued()).map(|(s, _)| *s).collect();
        for sid in sids {
            self.matches.get_mut(&sid).unwrap().flush_due(now);
            self.drain_match(sid);
        }
    }

    pub fn tick(&mut self, now: f64) {
        if now >= self.rec_sweep_at {
            self.rec_sweep_at = now + 60.0;
            if let Some(rc) = self.rec_cfg.as_ref() {
                let n = crate::rec::sweep(rc);
                if n > 0 {
                    self.log.line(&format!("recordings: {} old file(s) deleted", n));
                }
            }
        }
        let sids: Vec<u32> = self.matches.keys().copied().collect();
        for sid in sids {
            let m = self.matches.get_mut(&sid).unwrap();
            // (pre-mortem item 5): a panic in one match's tick must not stop the ticks of the matches after it (main's guard wraps the
            // whole tick); a match that panics MATCH_PANICS_CLOSE times is closed (the daemon creates it again on its next sync)
            if std::panic::catch_unwind(std::panic::AssertUnwindSafe(|| {
                m.tick(now);
                m.flush_out();
            })).is_err() {
                self.counters.panics += 1;
                let n = {
                    let c = self.match_panics.entry(sid).or_insert(0);
                    *c += 1;
                    *c
                };
                self.log.line(&format!("[{:08x}] PANIC in the match tick ({} so far, caught)", sid, n));
                if n >= MATCH_PANICS_CLOSE {
                    self.close(sid, "server error");
                    self.match_panics.remove(&sid);
                    continue;
                }
                self.drain_match(sid);
                continue;
            }
            let m = self.matches.get_mut(&sid).unwrap();
            let over_close = m.over.is_some() && now - m.ended_at.unwrap_or(now) > CLOSE_AFTER_OVER_S;
            let empty_close = m.peers.is_empty() && {
                let last = m.last_recv_any();
                now - self.created.get(&sid).copied().unwrap_or(now).max(last) > CLOSE_EMPTY_S
            };
            self.drain_match(sid);
            if over_close {
                self.close(sid, "match over");
            } else if empty_close {
                self.close(sid, "nobody connected");
            }
        }
    }
}

fn err(why: &str) -> Json {
    Json::obj(vec![("ev", Json::str("error")), ("why", Json::str(why))])
}

fn roster_line(r: &crate::game::Roster) -> String {
    r.iter()
        .map(|(s, v)| format!("{}:{}/t{}", s, v.name.clone().unwrap_or_else(|| "None".into()), v.team.map(|t| t.to_string()).unwrap_or_else(|| "None".into())))
        .collect::<Vec<_>>()
        .join(", ")
}
