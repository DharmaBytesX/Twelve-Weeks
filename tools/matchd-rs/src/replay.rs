//! Replay hub: plays a match recording (rec.rs) into ONE reviewer's client, which draws every recorded player as if the match were live.
//!
//! The recording holds the hub's input (uplink packets, server events, control requests). The replay feeds it, at its recorded pace,
//! into a normal `Match` whose only connected client is the reviewer (the "spectator" slot, a slot the recording does not use). So the
//! State forwarding, event relay, carriers, keepalives and Bundles the reviewer gets are the live server's code. What differs (all through
//! `Match::replay`, game.rs):
//!   - the reviewer's own State and events go nowhere (its block's acks are still read);
//!   - every frame of every recorded player goes to the reviewer (no thinning), its sequence renumbered so that it always grows (a backward
//!     seek replays older frames; the client drops a State that is not newer than the last one);
//!   - the server events the live match authored are played from the recording (clock, grants, loot seeds, weather, verdict, honours);
//!     the replay match's own are muted (its rng and timing would differ). Only ping replies to the reviewer are its own;
//!   - recorded players time out by recording time (the hub's `drop_slot`), so a paused replay keeps everyone.
//! Seek: forward = feed the records up to the target with nothing sent ("quiet"); backward = a new Match fed from the start, the reviewer's
//! link moved over so its event ids go on. While quiet, the newest event of each lasting kind (clock, weather, faction look) is held and
//! queued when the seek is done. After a seek each player's frames wait for one with no "same" slow field (weapon / melee id; State3
//! takes "same" from a copy up to kSlowWindow = 12 sequences back, which after a renumbered seek would be a stale pre-seek copy); the
//! anim keyframe follows within keyMs (the client refuses deltas until it has one).
//! Pause: no records are fed; the match keeps ticking, so the reviewer keeps getting carriers (its host link never times out).

use crate::game::{roster_from_json, Mark, Match, MatchCfg, Peer, Roster, RosterEntry, PEER_TIMEOUT_S, MSG_WEATHER};
use crate::json::{self, Json};
use crate::log::Log;
use crate::rec::{self, Rec};
use crate::rng::Rng;
use crate::wire as W;
use std::collections::BTreeMap;

/// sequence gap the reviewer's client sees for a sender after a seek (a short loss, well inside its 1024 wrap window)
pub const SEEK_GAP: u32 = 8;
/// the anim clock step (ms) the reviewer's client sees for a sender after a seek (about one sender frame)
pub const SEEK_GAP_MS: u32 = 33;
/// ext faction look (t2r-ext.c MSG_FACTION_LOOK): the outfit of a player's current life
pub const MSG_FACTION_LOOK: u8 = 0x58;

/// The replay switches a `Match` carries (game.rs reads them).
pub struct Hooks {
    pub spectator: u8,
    /// seeking: nothing goes to the reviewer
    pub quiet: bool,
    /// newest lasting player event per (sender, type) while quiet
    pub held: BTreeMap<(u8, u8), Vec<u8>>,
    /// newest lasting server event per type while quiet: (target, data)
    pub held_srv: BTreeMap<u8, (u8, Vec<u8>)>,
    last_out: [Option<u32>; W::MAX_SLOTS],
    off: [u32; W::MAX_SLOTS],
    rebase: [bool; W::MAX_SLOTS],
    /// the recording's own truth per slot up to the cursor (noted quiet or not): its last respawn grant, its death since that grant,
    /// its downed state (1 downed / 2 dying) since then. A seek re-sends it (Replay::resync): the client's puppets only change life
    /// state on these events, and a seek skips them.
    pub grant: [Option<Vec<u8>>; W::MAX_SLOTS],
    pub dead: [Option<Vec<u8>>; W::MAX_SLOTS],
    pub down: [Option<Vec<u8>>; W::MAX_SLOTS],
    /// anim section clock (anim-codec2: u16 sendMs low at 1, a keyframe's u16 high at 8): the recording's full value per slot, and the
    /// offset / last value the reviewer got (renumbered after a seek like the sequence)
    ms_rec: [Option<u32>; W::MAX_SLOTS],
    ms_off: [u32; W::MAX_SLOTS],
    ms_last_out: [Option<u32>; W::MAX_SLOTS],
    ms_rebase: [bool; W::MAX_SLOTS],
    /// after a seek: no anim section goes out for that slot until its next keyframe
    ms_need_k: [bool; W::MAX_SLOTS],
}

impl Hooks {
    pub fn new(spectator: u8) -> Hooks {
        Hooks {
            spectator,
            quiet: false,
            held: BTreeMap::new(),
            held_srv: BTreeMap::new(),
            last_out: [None; W::MAX_SLOTS],
            off: [0; W::MAX_SLOTS],
            rebase: [false; W::MAX_SLOTS],
            grant: Default::default(),
            dead: Default::default(),
            down: Default::default(),
            ms_rec: [None; W::MAX_SLOTS],
            ms_off: [0; W::MAX_SLOTS],
            ms_last_out: [None; W::MAX_SLOTS],
            ms_rebase: [false; W::MAX_SLOTS],
            ms_need_k: [false; W::MAX_SLOTS],
        }
    }

    /// A recorded frame's anim section: its full sender clock (a keyframe carries it all; a delta's low 16 bits unwrap against the last).
    pub fn anim_note(&mut self, slot: u8, sec: &[u8]) {
        let i = slot as usize;
        if i >= W::MAX_SLOTS || sec.len() < 3 {
            return;
        }
        let lo = u16::from_le_bytes([sec[1], sec[2]]);
        let kind = sec[0] & 3;
        self.ms_rec[i] = if (kind == 1 || kind == 3) && sec.len() >= 10 {
            Some(((u16::from_le_bytes([sec[8], sec[9]]) as u32) << 16) | lo as u32)
        } else {
            self.ms_rec[i].map(|last| last.wrapping_add((lo.wrapping_sub(last as u16) as i16) as i32 as u32))
        };
    }

    /// The frame going to the reviewer: its anim clock moved by the slot's offset (set at the first frame after a seek so the clock
    /// goes on SEEK_GAP_MS after the last value the reviewer got). false = leave this frame's anim section out (a delta before the
    /// first keyframe after a seek).
    pub fn anim_out(&mut self, slot: u8, sec: &mut [u8]) -> bool {
        let i = slot as usize;
        if i >= W::MAX_SLOTS || sec.len() < 3 {
            return true;
        }
        let kind = sec[0] & 3;
        let key = kind == 1 || kind == 3;
        if self.ms_need_k[i] {
            if !key {
                return false;
            }
            self.ms_need_k[i] = false;
        }
        let Some(full) = self.ms_rec[i] else { return true };
        if self.ms_rebase[i] {
            self.ms_rebase[i] = false;
            self.ms_off[i] = match self.ms_last_out[i] {
                Some(l) => l.wrapping_add(SEEK_GAP_MS).wrapping_sub(full),
                None => 0,
            };
        }
        let o = full.wrapping_add(self.ms_off[i]);
        self.ms_last_out[i] = Some(o);
        sec[1..3].copy_from_slice(&(o as u16).to_le_bytes());
        if key && sec.len() >= 10 {
            sec[8..10].copy_from_slice(&((o >> 16) as u16).to_le_bytes());
        }
        true
    }

    /// a recorded respawn grant (server event 12): that slot lives again
    pub fn note_grant(&mut self, data: &[u8]) {
        if data.len() >= W::GRANT_LEN && (data[8] as usize) < W::MAX_SLOTS {
            let s = data[8] as usize;
            self.grant[s] = Some(data.to_vec());
            self.dead[s] = None;
            self.down[s] = None;
        }
    }

    /// a recorded player's broadcast event: its own death (4) or its downed state (ext 0x43)
    pub fn note_player(&mut self, sender: u8, etype: u8, data: &[u8]) {
        let s = sender as usize;
        if s >= W::MAX_SLOTS {
            return;
        }
        if etype == W::EV_DEATH && data.len() >= W::DEATH_LEN && data[9] == sender {
            self.dead[s] = Some(data.to_vec());
            self.down[s] = None;
        } else if etype == crate::game::MSG_DOWNED && !data.is_empty() && data[0] <= 2 && self.dead[s].is_none() {
            self.down[s] = if data[0] == 0 { None } else { Some(data.to_vec()) };
        }
    }

    /// a backward seek feeds from the start again
    pub fn reset_life(&mut self) {
        self.grant = Default::default();
        self.dead = Default::default();
        self.down = Default::default();
        self.ms_rec = [None; W::MAX_SLOTS];
    }

    /// The sequence the reviewer gets for `slot`'s recorded `seq`, or None when nothing may go out (seeking, or after a seek until a
    /// self-contained frame). `full` = no slow field of this frame is "same".
    pub fn seq_out(&mut self, slot: u8, seq: u32, full: bool) -> Option<u32> {
        let i = slot as usize;
        if self.quiet || i >= W::MAX_SLOTS {
            return None;
        }
        if self.rebase[i] {
            if !full {
                return None;
            }
            self.rebase[i] = false;
            self.off[i] = match self.last_out[i] {
                Some(l) => l.wrapping_add(SEEK_GAP).wrapping_sub(seq),
                None => 0,
            };
        }
        let o = seq.wrapping_add(self.off[i]);
        self.last_out[i] = Some(o);
        Some(o)
    }

    pub fn seek_begin(&mut self) {
        self.quiet = true;
        self.rebase = [true; W::MAX_SLOTS];
        self.ms_rebase = [true; W::MAX_SLOTS];
        self.ms_need_k = [true; W::MAX_SLOTS];
        self.held.clear();
        self.held_srv.clear();
    }
}

/// Server event kinds whose newest copy is enough after a seek.
pub fn sticky_srv(etype: u8) -> bool {
    etype == W::EV_TIMER_SYNC || etype == MSG_WEATHER
}

/// Player event kinds whose newest copy per sender is enough after a seek.
pub fn sticky_player(etype: u8) -> bool {
    etype == MSG_FACTION_LOOK
}

#[derive(Clone, Debug)]
pub struct Meta {
    pub sid: u32,
    pub gen: i64,
    pub map: i64,
    pub mode: String,
    pub duration: f64,
    pub lives: i64,
    pub spawns: usize,
    pub roster: Roster,
    pub seed: u64,
    pub unix: i64,
    pub raw: Json,
}

impl Meta {
    pub fn parse(data: &[u8]) -> Result<Meta, String> {
        let j = json::parse(std::str::from_utf8(data).map_err(|_| "META is not UTF-8")?)?;
        let i = |k: &str, d: i64| j.get(k).and_then(|v| v.as_i64()).unwrap_or(d);
        Ok(Meta {
            sid: i("sid", 0) as u32,
            gen: i("gen", 0),
            map: i("map", 0),
            mode: j.get("mode").map(|v| v.as_string()).unwrap_or_default(),
            duration: j.get("duration").and_then(|v| v.as_f64()).unwrap_or(900.0),
            lives: i("lives", 20),
            spawns: i("spawns", 8).max(0) as usize,
            roster: roster_from_json(j.get("roster")),
            seed: j.get("seed").map(|v| v.as_string()).and_then(|s| u64::from_str_radix(&s, 16).ok()).unwrap_or(1),
            unix: i("unix", 0),
            raw: j,
        })
    }
}

/// Facts about a recording, without playing it (matchd-replay info, the admin page).
pub struct Info {
    pub meta: Meta,
    pub dur_s: f64,
    /// slot -> (uplink packets, uplink bytes, first t, last t, name from its HELLO)
    pub slots: BTreeMap<u8, (u64, u64, f64, f64, String)>,
    /// kind -> (records, bytes incl. headers)
    pub kinds: BTreeMap<u8, (u64, u64)>,
    pub srv_events: BTreeMap<u8, u64>,
    pub ended: Option<String>,
    /// matchd's own log lines for the match (K_LOG): (recording second, text)
    pub log: Vec<(f64, String)>,
    /// everyone who was in the match: the create roster, then later roster / join requests (JIP) on top
    pub roster_all: Roster,
}

pub fn info(recs: &[Rec]) -> Result<Info, String> {
    let first = recs.first().ok_or("empty recording")?;
    if first.kind != rec::K_META {
        return Err("the first record is not META".into());
    }
    let meta = Meta::parse(&first.data)?;
    let roster_all = meta.roster.clone();
    let mut inf = Info { meta, dur_s: 0.0, slots: BTreeMap::new(), kinds: BTreeMap::new(), srv_events: BTreeMap::new(), ended: None, log: Vec::new(), roster_all };
    let mut seen_up = false;
    for r in recs {
        if r.kind == rec::K_UP {
            seen_up = true;
        }
        let t = r.t_ms as f64 / 1000.0;
        inf.dur_s = inf.dur_s.max(t);
        let k = inf.kinds.entry(r.kind).or_insert((0, 0));
        k.0 += 1;
        k.1 += (rec::HDR + r.data.len()) as u64;
        match r.kind {
            rec::K_UP => {
                let e = inf.slots.entry(r.slot).or_insert((0, 0, t, t, String::new()));
                e.0 += 1;
                e.1 += r.data.len() as u64;
                e.3 = t;
                if let Some((_, ptype, _, _)) = W::parse_header(&r.data) {
                    if ptype == W::HELLO && e.4.is_empty() {
                        e.4 = W::parse_hello(&r.data[W::HDR_LEN..]).0;
                    }
                }
            }
            rec::K_SRV if !r.data.is_empty() => *inf.srv_events.entry(r.data[0]).or_insert(0) += 1,
            rec::K_END => inf.ended = Some(String::from_utf8_lossy(&r.data).into_owned()),
            rec::K_LOG => inf.log.push((t, String::from_utf8_lossy(&r.data).into_owned())),
            rec::K_CTL => {
                let Ok(req) = json::parse(&String::from_utf8_lossy(&r.data)) else { continue };
                let op = req.get("op").map(|o| o.as_string()).unwrap_or_default();
                if op == "create" {
                    // the daemon's re-syncs (vote winner map, mode at the start): META holds only the first create. Same rules as
                    // server.rs create-update: the map changes only before the match runs (no player packet yet), mode / spawns always.
                    if let Some(mi) = req.get("map").and_then(|v| v.as_i64()) {
                        if !seen_up {
                            inf.meta.map = mi;
                        }
                    }
                    if let Some(md) = req.get("mode").map(|v| v.as_string()).filter(|s| !s.is_empty()) {
                        inf.meta.mode = md;
                    }
                    if let Some(sp) = req.get("spawns").and_then(|v| v.as_i64()) {
                        inf.meta.spawns = sp.max(0) as usize;
                    }
                }
                match op.as_str() {
                    "create" | "roster" => {
                        for (s, e) in roster_from_json(req.get("roster")) {
                            let cur = inf.roster_all.entry(s).or_insert(RosterEntry { name: None, team: None });
                            cur.name = e.name.or(cur.name.take());
                            cur.team = e.team.or(cur.team);
                        }
                    }
                    "join" => {
                        let slot = req.get("slot").and_then(|v| v.as_i64()).unwrap_or(-1);
                        if (0..W::MAX_SLOTS as i64).contains(&slot) {
                            let cur = inf.roster_all.entry(slot as u8).or_insert(RosterEntry { name: None, team: None });
                            if let Some(n) = req.get("name").map(|v| v.as_string()).filter(|n| !n.is_empty()) {
                                cur.name = Some(n);
                            }
                            cur.team = req.get("team").and_then(|v| v.as_i64()).or(cur.team).or(Some(slot & 1));
                        }
                    }
                    _ => {}
                }
            }
            _ => {}
        }
    }
    Ok(inf)
}

/// `matchd-replay info --json` (the fra1 pull job's per-match file, the admin MATCHES block): one object
/// {sid, gen, map, mode, seed, dur_s, start_unix, slots, ended, roster: {slot: {name, team}}, marks: [[t, kind, actor, victim], ...],
///  log_lines, kinds: {kind: [records, bytes]}}. `marks` is null with `marks_error` when the hub cannot index the file (a full recording
/// on an 8-slot build: use the build the match ran on).
pub fn info_json(bytes: &[u8]) -> Result<Json, String> {
    let recs = rec::read_all(bytes)?;
    let inf = info(&recs)?;
    drop(recs);
    let m = &inf.meta;
    let roster: Vec<(String, Json)> = inf
        .roster_all
        .iter()
        .map(|(s, e)| {
            let hello = inf.slots.get(s).map(|x| x.4.clone()).filter(|n| !n.is_empty());
            let name = e.name.clone().or(hello).map(Json::Str).unwrap_or(Json::Null);
            (s.to_string(), Json::Obj(vec![("name".into(), name), ("team".into(), Json::Int(e.team.unwrap_or(*s as i64 & 1)))]))
        })
        .collect();
    let (marks, err) = match Replay::load(bytes, None, 0, Log::Null) {
        Ok(r) => (
            Json::Arr(
                r.marks
                    .iter()
                    .map(|k| Json::Arr(vec![Json::Num((k.t * 10.0).round() / 10.0), Json::Int(k.kind as i64), Json::Int(k.actor as i64), Json::Int(k.victim as i64)]))
                    .collect(),
            ),
            None,
        ),
        Err(e) => (Json::Null, Some(e)),
    };
    let closed = inf.ended.as_deref().and_then(|e| json::parse(e).ok()).and_then(|j| j.get("why").cloned());
    let over = inf.log.iter().rev().find_map(|(_, l)| l.strip_prefix("MATCH OVER (").and_then(|r| r.split_once(')')).map(|(w, _)| w.to_string()));
    let kinds: Vec<(String, Json)> = inf.kinds.iter().map(|(k, (n, b))| (k.to_string(), Json::Arr(vec![Json::Int(*n as i64), Json::Int(*b as i64)]))).collect();
    let mut o = vec![
        ("sid".to_string(), Json::Str(format!("{:08x}", m.sid))),
        ("gen".into(), Json::Str(format!("{:08x}", m.gen as u32))),
        ("map".into(), Json::Int(m.map)),
        ("mode".into(), Json::Str(m.mode.clone())),
        ("seed".into(), Json::Str(format!("{:016x}", m.seed))),
        ("dur_s".into(), Json::Num((inf.dur_s * 10.0).round() / 10.0)),
        ("start_unix".into(), Json::Int(m.unix)),
        ("slots".into(), Json::Int(m.raw.get("slots").and_then(|v| v.as_i64()).unwrap_or(8))),
        // how the match ended: matchd's own "MATCH OVER (time up): ..." line, else the close reason ("daemon" = the daemon closed it)
        ("ended".into(), over.map(Json::Str).or_else(|| closed.clone()).unwrap_or(Json::Null)),
        ("closed".into(), closed.unwrap_or(Json::Null)),
        ("roster".into(), Json::Obj(roster)),
        ("marks".into(), marks),
        ("log_lines".into(), Json::Int(inf.log.len() as i64)),
        ("kinds".into(), Json::Obj(kinds)),
    ];
    if let Some(e) = err {
        o.push(("marks_error".into(), Json::Str(e)));
    }
    Ok(Json::Obj(o))
}

pub struct Replay {
    pub recs: Vec<Rec>,
    pub meta: Meta,
    pub m: Match,
    pub spectator: u8,
    pub team: i64,
    /// recorded slot whose records are skipped (a full recording: the reviewer took its slot), if any
    pub hidden: Option<u8>,
    /// playback position in recording seconds, and the end
    pub cursor: f64,
    pub dur: f64,
    idx: usize,
    pub paused: bool,
    pub speed: f64,
    last_up: [f64; W::MAX_SLOTS],
    /// game packets for the reviewer (no relay framing), drained by the socket layer
    pub out: Vec<Vec<u8>>,
    /// the timeline events of the whole recording (downs, executions, deaths), built once at load by a silent pass
    pub marks: Vec<Mark>,
    /// per slot: a grant of that slot from anywhere in the recording (the spawner for a resync before the slot's first recorded grant)
    any_grant: [Option<Vec<u8>>; W::MAX_SLOTS],
    /// resync events still to go after a seek: (due wall time, sender, type, data)
    resync_due: Vec<(f64, u8, u8, Vec<u8>)>,
    /// seeks done (status "seek="): the viewer resets its own per-puppet state (downed flags, epochs) when it changes
    pub seeks: u32,
    log: Log,
}

/// after a seek's respawn grants, the deaths / downs wait this long (wall s): the fresh body spawns at the spawner and the next State
/// frames move it to the recorded pose, so a death then leaves the corpse where the player really lay
pub const RESYNC_DELAY: f64 = 0.35;

impl Replay {
    /// `spectator`: the reviewer's slot (None = the lowest slot the recording never uses; a full recording needs one given, and that
    /// slot's player is then not shown).
    pub fn load(bytes: &[u8], spectator: Option<u8>, team: i64, log: Log) -> Result<Replay, String> {
        let recs = rec::read_all(bytes)?;
        let inf = info(&recs)?;
        let used: Vec<u8> = inf.slots.keys().copied().chain(inf.meta.roster.keys().copied()).collect();
        let sp = match spectator {
            Some(s) if (s as usize) < W::MAX_SLOTS => s,
            Some(s) => return Err(format!("slot {} is past the {} slots", s, W::MAX_SLOTS)),
            None => (0..W::MAX_SLOTS as u8)
                .find(|s| !used.contains(s))
                .ok_or_else(|| format!("every one of the {} slots is in the recording: pick the slot to hide (--slot N)", W::MAX_SLOTS))?,
        };
        let hidden = if used.contains(&sp) { Some(sp) } else { None };
        let meta = inf.meta.clone();
        let m = new_match(&meta, sp, team, &Log::Null);
        let mut any_grant: [Option<Vec<u8>>; W::MAX_SLOTS] = Default::default();
        for r in recs.iter().filter(|r| r.kind == rec::K_SRV && r.data.len() >= 2 + W::GRANT_LEN && r.data[0] == W::EV_RESPAWN_GRANT) {
            let g = &r.data[2..];
            if (g[8] as usize) < W::MAX_SLOTS && any_grant[g[8] as usize].is_none() {
                any_grant[g[8] as usize] = Some(g.to_vec());
            }
        }
        let mut r = Replay {
            recs,
            meta,
            m,
            spectator: sp,
            team,
            hidden,
            cursor: 0.0,
            dur: inf.dur_s,
            idx: 1,
            paused: false,
            speed: 1.0,
            last_up: [-1.0; W::MAX_SLOTS],
            out: Vec::new(),
            marks: Vec::new(),
            any_grant,
            resync_due: Vec::new(),
            seeks: 0,
            log,
        };
        r.index_marks();
        r.m = new_match(&r.meta, sp, team, &r.log);
        Ok(r)
    }

    /// The silent pass behind `marks`: every record fed into a scratch match (no reviewer, null log) with the record's own time as `now`,
    /// so a mark's time is its recording second.
    fn index_marks(&mut self) {
        self.m.marks = Some(Vec::new());
        for i in 1..self.recs.len() {
            let r = std::mem::replace(&mut self.recs[i], Rec { kind: 0, slot: 0, t_ms: 0, data: Vec::new() });
            self.feed(&r, r.t_ms as f64 / 1000.0);
            self.recs[i] = r;
            if i % 4096 == 0 {
                self.m.out.clear();
                self.m.results.clear();
            }
        }
        self.marks = self.m.marks.take().unwrap_or_default();
        self.last_up = [-1.0; W::MAX_SLOTS];
    }

    /// The timeline marks as one text line for the viewer: "T2RM t:kind:actor:victim,..." (kind 1 down, 2 execution, 3 other death;
    /// actor 255 = none).
    pub fn marks_line(&self) -> String {
        let v: Vec<String> = self.marks.iter().map(|k| format!("{:.1}:{}:{}:{}", k.t, k.kind, k.actor, k.victim)).collect();
        format!("T2RM {}", v.join(","))
    }

    /// The reviewer's game packet (relay framing removed; any relay slot: the client's daemon slot is not its slot here).
    pub fn reviewer_packet(&mut self, data: &[u8], now: f64) {
        let sp = self.spectator;
        self.m.on_packet(sp, data, now);
        self.drain();
    }

    /// Advance the playback by `dt` wall seconds and feed what is due.
    pub fn step(&mut self, dt: f64, now: f64) {
        if !self.paused {
            self.cursor = (self.cursor + dt.max(0.0) * self.speed).min(self.dur);
            if self.cursor >= self.dur {
                self.paused = true;
            }
        }
        self.feed_to(self.cursor, now);
        self.resync_send(now);
        self.drain();
    }

    /// After a seek: every recorded player on the field gets a respawn grant (its own last recorded one, else its first, else another
    /// slot's spawner with its slot and team): the client then clears its dead flag and spawns a fresh body, which the next State frames
    /// put in the recorded pose. Its death since that grant, or else its downed state, follows RESYNC_DELAY later.
    fn resync(&mut self, now: f64) {
        self.resync_due.clear();
        let sp = self.spectator;
        let slots: Vec<u8> = self.m.peers.keys().copied().filter(|&s| s != sp).collect();
        let Some(h) = self.m.replay.as_ref() else { return };
        let fallback = self.any_grant.iter().flatten().next().cloned();
        let mut grants = Vec::new();
        for s in slots {
            let i = s as usize;
            let g = h.grant[i].clone().or_else(|| self.any_grant[i].clone()).or_else(|| {
                fallback.clone().map(|mut g| {
                    g[8] = s;
                    g[9] = (self.m.team_of(s) == 1) as u8;
                    g
                })
            });
            if let Some(g) = g {
                grants.push(g);
            }
            if let Some(d) = h.dead[i].clone() {
                self.resync_due.push((now + RESYNC_DELAY, s, W::EV_DEATH, d));
            } else if let Some(d) = h.down[i].clone() {
                self.resync_due.push((now + RESYNC_DELAY, s, crate::game::MSG_DOWNED, d));
            }
        }
        for g in grants {
            self.m.inject_event(W::EV_RESPAWN_GRANT, &g, W::BROADCAST, now);
        }
    }

    fn resync_send(&mut self, now: f64) {
        if self.resync_due.is_empty() {
            return;
        }
        let due: Vec<(f64, u8, u8, Vec<u8>)> = self.resync_due.iter().filter(|e| e.0 <= now).cloned().collect();
        self.resync_due.retain(|e| e.0 > now);
        for (_, sender, etype, data) in due {
            if self.m.peers.contains_key(&sender) {
                self.m.inject_player_event(etype, sender, W::BROADCAST, &data, now);
            }
        }
    }

    fn feed_to(&mut self, t: f64, now: f64) {
        let lim = (t * 1000.0).round() as u64;
        while self.idx < self.recs.len() && self.recs[self.idx].t_ms as u64 <= lim {
            let r = std::mem::replace(&mut self.recs[self.idx], Rec { kind: 0, slot: 0, t_ms: 0, data: Vec::new() });
            self.feed(&r, now);
            self.recs[self.idx] = r;
            self.idx += 1;
        }
        // recorded players whose packets stopped: the live server dropped them PEER_TIMEOUT_S later
        for s in 0..W::MAX_SLOTS as u8 {
            let lu = self.last_up[s as usize];
            if s != self.spectator && lu >= 0.0 && t - lu > PEER_TIMEOUT_S && self.m.peers.contains_key(&s) {
                self.m.drop_slot(s, "silent in the recording");
                self.last_up[s as usize] = -1.0;
            }
        }
    }

    fn feed(&mut self, r: &Rec, now: f64) {
        match r.kind {
            rec::K_UP => {
                if Some(r.slot) == self.hidden || r.slot == self.spectator {
                    return;
                }
                self.last_up[r.slot as usize] = r.t_ms as f64 / 1000.0;
                self.m.on_packet(r.slot, &r.data, now);
            }
            rec::K_SRV if r.data.len() >= 2 => self.m.inject_event(r.data[0], &r.data[2..], r.data[1], now),
            rec::K_CTL => {
                let Ok(req) = json::parse(&String::from_utf8_lossy(&r.data)) else { return };
                match req.get("op").map(|o| o.as_string()).unwrap_or_default().as_str() {
                    "create" | "roster" => {
                        let mut ro = roster_from_json(req.get("roster"));
                        if let Some(h) = self.hidden {
                            ro.remove(&h);
                        }
                        ro.insert(self.spectator, spectator_entry(self.team));
                        if ro != self.m.roster {
                            self.m.roster = ro;
                            self.m.broadcast_roster();
                        }
                    }
                    "join" => {
                        let slot = req.get("slot").and_then(|v| v.as_i64()).unwrap_or(-1);
                        if slot >= 0 && Some(slot as u8) != self.hidden && slot as u8 != self.spectator {
                            let name = req.get("name").map(|v| v.as_string()).unwrap_or_default();
                            let team = req.get("team").and_then(|v| v.as_i64()).unwrap_or(slot & 1);
                            self.m.add_joiner(slot, &name, team);
                        }
                    }
                    _ => {}
                }
            }
            _ => {}
        }
    }

    pub fn tick(&mut self, now: f64) {
        self.m.tick(now);
        self.m.flush_out();
        self.drain();
    }

    pub fn flush_due(&mut self, now: f64) {
        self.m.flush_due(now);
        self.drain();
    }

    fn drain(&mut self) {
        let sp = self.spectator;
        for (slot, pkt) in self.m.out.drain(..) {
            if slot == sp {
                self.out.push(pkt);
            }
        }
        self.m.results.clear();
    }

    /// Jump to `t` recording seconds (clamped). Nothing of the skipped stretch is sent except the lasting events.
    pub fn seek(&mut self, t: f64, now: f64) {
        let t = t.clamp(0.0, self.dur);
        let sp = self.spectator;
        if t < self.cursor {
            // backward: a new match from the start; the reviewer's link and the sequence bookkeeping move over
            let peer: Option<Peer> = self.m.take_peer(sp);
            let hooks = self.m.replay.take();
            self.m = new_match(&self.meta, sp, self.team, &self.log);
            self.m.replay = hooks;
            if let Some(p) = peer {
                self.m.put_peer(p);
            }
            self.idx = 1;
            self.last_up = [-1.0; W::MAX_SLOTS];
            if let Some(h) = self.m.replay.as_mut() {
                h.reset_life();
            }
        }
        if let Some(h) = self.m.replay.as_mut() {
            h.seek_begin();
        }
        self.seeks = self.seeks.wrapping_add(1);
        self.feed_to(t, now);
        self.cursor = t;
        let (held, held_srv) = match self.m.replay.as_mut() {
            Some(h) => {
                h.quiet = false;
                (std::mem::take(&mut h.held), std::mem::take(&mut h.held_srv))
            }
            None => (BTreeMap::new(), BTreeMap::new()),
        };
        // grants first: a faction look after them dresses the fresh body
        self.resync(now);
        for ((sender, etype), data) in held {
            self.m.inject_player_event(etype, sender, W::BROADCAST, &data, now);
        }
        for (etype, (target, data)) in held_srv {
            self.m.inject_event(etype, &data, target, now);
        }
        self.m.broadcast_roster();
        self.drain();
    }

    /// One status line for the reviewer's timeline (the ext polls it).
    pub fn status(&self) -> String {
        let players: Vec<String> = self
            .m
            .peers
            .values()
            .filter(|p| p.slot != self.spectator)
            .map(|p| format!("{}:{}:{}", p.slot, self.m.team_of(p.slot), p.name.replace([' ', ',', ':'], "_")))
            .collect();
        format!(
            "T2RR t={:.2} dur={:.2} paused={} speed={} slot={} map={} mode={} seek={} players={}",
            self.cursor,
            self.dur,
            self.paused as u8,
            self.speed,
            self.spectator,
            self.meta.map,
            if self.meta.mode.is_empty() { "-" } else { &self.meta.mode },
            self.seeks,
            players.join(",")
        )
    }

    /// A text command from the reviewer (the ext's replay keys): pause | play | toggle | seek <s> | skip <+-s> | speed <x> | status.
    /// Returns the status line; `marks` returns the timeline marks line instead.
    pub fn command(&mut self, cmd: &str, now: f64) -> String {
        let mut it = cmd.split_whitespace();
        let verb = it.next().unwrap_or("");
        if verb == "marks" {
            return self.marks_line();
        }
        let arg = it.next().and_then(|v| v.parse::<f64>().ok());
        match verb {
            "pause" => self.paused = true,
            "play" => {
                if self.cursor >= self.dur {
                    self.seek(0.0, now);
                }
                self.paused = false;
            }
            "toggle" => {
                if self.paused && self.cursor >= self.dur {
                    self.seek(0.0, now);
                }
                self.paused = !self.paused;
            }
            "seek" => {
                if let Some(t) = arg {
                    self.seek(t, now);
                }
            }
            "skip" => {
                if let Some(d) = arg {
                    let t = self.cursor + d;
                    self.seek(t, now);
                }
            }
            "speed" => {
                if let Some(x) = arg {
                    self.speed = x.clamp(0.1, 8.0);
                }
            }
            _ => {}
        }
        self.status()
    }
}

fn spectator_entry(team: i64) -> RosterEntry {
    RosterEntry { name: Some("REVIEW".into()), team: Some(team) }
}

fn new_match(meta: &Meta, sp: u8, team: i64, log: &Log) -> Match {
    let mut roster = meta.roster.clone();
    roster.insert(sp, spectator_entry(team));
    let cfg = MatchCfg { map_idx: meta.map, spawns: meta.spawns, mode: meta.mode.clone(), duration: meta.duration, lives: meta.lives, state_hz: 0.0 };
    let mut m = Match::new(meta.sid, roster, cfg, Vec::new(), Rng::new(meta.seed), log.prefixed(format!("[replay {:08x}]", meta.sid)));
    m.replay = Some(Hooks::new(sp));
    m
}
