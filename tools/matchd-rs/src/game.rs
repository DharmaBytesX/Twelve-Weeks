//! One dedicated match: a pure hub OUTSIDE the player slots (it simulates nothing and is no seat). Port of tools/matchd/match.py.
//!
//! Every slot 0..MAX_SLOTS-1 is a player. Towards the clients the server is only the host link (relay src 0, header sender 0 on its
//! own packets and events); the stock client keeps its host role (HostGrantRespawn, ping replies, ...) in this process.
//!
//! Session = winmm's host side (Hello/Welcome/Roster/Goodbye, timeouts, star relay of State, events and AnimCmd). Rules = winmm's
//! match authority + respawn grant (900 s, 20 lives, sync every 1 s, elimination held 0.5 s, grant cooldown 2.5 s) + the ext's host
//! additions (spawn picker, time-out tie-break, loot authority).
//!
//! New against the Python: the State relay rate cap (`state_hz`, T2R_MATCHD_STATE_HZ, default 30). A player's State goes to the
//! others at most state_hz times a second (the newest one; older ones in between are dropped). A State whose action bytes
//! (flags, weapon, melee action, shot count) differ from the last one forwarded goes out at once, so a one-frame flag is never lost.
//! The cap applies to the 175-byte State (PROTO_VERSION) only: a packed match (52 / 72) forwards every State, as the Python hub
//! does (a 72 State carries an anim delta that needs every frame before it; 72 senders cap themselves at 30 Hz).
//!
//! Protocols (W::HUB_VERSIONS): one per match, locked by the first accepted Hello; a Hello with another one gets REJECT_VERSION.
//! 72 (netpack) has no msg 7, and the States for one link are queued and sent as Bundles (msg 8) by `flush_out`, once per pass
//! over the socket and after every tick (T2R_MATCHD_BUNDLE=0: each State on its own).
//!
//! The server sends no State of its own. A forwarded State is the sender's 175 fixed bytes plus the RECIPIENT's event block (its own
//! sequence, acks and resends: `EventChannel::write_block`), so the server's events ride in the other players' States. When a recipient is
//! owed a block and gets no State, a carrier goes out: (a) a duplicate of another player's last State (same sequence, the client drops it
//! as a dupe but reads the block), else (b) the server_state marker under a free slot's sender, else (c) nothing.
//!
//! The match knows nothing about sockets: it gets (slot, packet bytes, now) and queues (slot, packet bytes) in `out`.

use crate::channel::EventChannel;
use crate::json::Json;
use crate::log::PLog;
use crate::loot::{self, Loot, SpotDef, Tx};
use crate::rng::Rng;
use crate::spawns::{Living, Mask, SpawnPicker};
use crate::weather::Weather;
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
const CARRIER_S: f64 = 1.0 / 30.0; // a recipient that is owed a block (events, resends, acks) gets a State at least this often
const KEEPALIVE_S: f64 = 1.0; // a recipient that got no State for this long gets a carrier (the clients time the host link out at 5 s)
const RESYNC_AT: [f64; 2] = [0.7, 3.5]; // peerresync.h RS_DELAY_MS
const INT_LIVES_FLOOR: i64 = 5;
const INT_LIVES_ADD: i64 = 10;
pub const MSG_SRVSPN: u8 = 0xA1; // ext -> server spawn reports (spawns.rs)
pub const MSG_DOWNED: u8 = 0x43; // t2r-ext.c: [state 0 up / 1 downed / 2 dying, downer (0xFE = revived), .., .., bleed s, epoch], resent every 1 s
pub const MSG_WEATHER: u8 = 0xAC; // weather.c: [1][on][u16 strength x 10000]
pub const MSG_HONOURS: u8 = 0xAD; // immersion.c: [n][n x {u8 column, u8 slot, i32 value}]
pub const MSG_OWN: u8 = 0xAE; // immersion.c: [1][i32 downs][i32 parts][u32 executions][u32 revives] per player every 1.5 s
const OT_START: f64 = 2.0; // overtime.c
const OT_FLOOR: f64 = 30.0;
const OT_EMPTY_S: f64 = 5.0;
const DOWNED_STALE_S: f64 = 4.0; // a downed state counts while its 1 s resend keeps coming
const HONOURS_AT_S: f64 = 1.0;
const JIP_GRANT_S: f64 = 2.0; // a joiner that has not asked for its first respawn this long after its Hello gets the grant
pub const WINTER_MAPS: [i64; 1] = [23]; // weather.c wx_winter_map: "Supermarket" = daemon MAPS index 23
const CAP_SLACK_S: f64 = 0.004; // a 60 Hz sender's every second State still makes a 30 Hz cap (tick jitter)

/// Rule 8, event TYPES a player sends with target 0 that the server consumes as the host (no forward to player 0). These are the kinds
/// `on_event` handles (their handling used to depend on target == slot 0) plus the tamper reports.
pub const TARGET0_CONSUMED_TYPES: [u8; 8] = [
    W::EV_DEATH,              // 4: ApplyConfirmedDeath's feed (kill credit, lives, spawn picker death memory)
    W::EV_RESPAWN_REQ,        // 11: the winmm respawn request (HostGrantRespawn is the server's job)
    W::EV_PING,               // 13: ping request, answered with sender 0 (reply = 1)
    W::EV_SUSPICIOUS_PROCESS, // 14: tamper report (host-only handler in winmm), nothing to relay
    W::EV_DEBUGGING,          // 15: tamper report (host-only handler in winmm), nothing to relay
    MSG_SRVSPN,               // 0xA1: ext spawn reports for the spawn picker
    MSG_DOWNED,               // 0x43: ext downed / revived state (credit for a bleed-out)
    MSG_OWN,                  // 0xAE: ext per-player totals for the MVP honours
];

/// Rule 8, (type, op) pairs of the loot messages that are REQUESTS to the host (consumed at target 0). The other ops of these types
/// are host-authored (HOST_ONLY_OPS) or for player 0.
pub const TARGET0_CONSUMED_OPS: [(u8, u8); 7] = [
    (loot::MSG_CLOOT, 0),  // container seed ask
    (loot::MSG_MEDKIT, 2), // medkit taken [kit][cycle]
    (loot::MSG_ISPOT, 0),  // item spot seed ask
    (loot::MSG_ISPOT, 2),  // item spot CLAIM [spot][roll]
    (loot::MSG_ISPOT, 5),  // execution satchel DROP
    (loot::MSG_ISPOT, 6),  // satchel CLAIM [id]
    (loot::MSG_ISPOT, 9),  // lockbox bottle bag DROP
];

/// Rule 9, event TYPES only the server authors: a player's event of one of these is dropped and counted, whatever its target.
/// (A PING reply is NOT host-only: every winmm peer broadcasts a ping each second and every other peer answers the sender
/// player-to-player with reply = 1. Those replies only feed the per-peer RTT; forging one can only skew the receiver's RTT figure
/// for the sender.)
pub const HOST_ONLY_TYPES: [u8; 5] = [
    W::EV_TIMER_SYNC,    // 6: match clock + team lives (matchd timer_sync, once a second)
    W::EV_MATCH_OVER,    // 8: the verdict (matchd end)
    W::EV_RESPAWN_GRANT, // 12: spawn grant (winmm accepts it from sender 0 only, which player 0 now shares with the server)
    MSG_WEATHER,         // 0xAC: storm schedule
    MSG_HONOURS,         // 0xAD: MVP honours lines
];

/// Rule 9, (type, op) pairs the server authors inside types the clients also use. The ops clients send (asks, claims, drops, medkit
/// taken) keep flowing.
pub const HOST_ONLY_OPS: [(u8, u8); 7] = [
    (loot::MSG_CLOOT, 1),  // container seed
    (loot::MSG_MEDKIT, 4), // medkit cycle table for newcomers
    (loot::MSG_ISPOT, 1),  // item spot seed
    (loot::MSG_ISPOT, 3),  // item spot GRANT [spot][roll][slot] (first-claim arbiter result)
    (loot::MSG_ISPOT, 4),  // item spot roll table
    (loot::MSG_ISPOT, 7),  // satchel GRANT [id][slot]
    (loot::MSG_ISPOT, 8),  // item spot roll table, later chunks
];

/// Rule 9: is this a type / op only the host authors? (`data[0]` is the op of the ext loot messages.)
pub fn is_host_only(etype: u8, data: &[u8]) -> bool {
    HOST_ONLY_TYPES.contains(&etype) || data.first().map_or(false, |&op| HOST_ONLY_OPS.contains(&(etype, op)))
}

/// Rule 8: does the server consume this target-0 event as the host (instead of forwarding it to player 0)?
pub fn is_target0_consumed(etype: u8, data: &[u8]) -> bool {
    TARGET0_CONSUMED_TYPES.contains(&etype) || data.first().map_or(false, |&op| TARGET0_CONSUMED_OPS.contains(&(etype, op)))
}

#[derive(Clone, Debug, PartialEq)]
pub struct RosterEntry {
    pub name: Option<String>,
    pub team: Option<i64>,
}

pub type Roster = BTreeMap<u8, RosterEntry>;

/// Roster from the daemon's JSON ({"0": {"name", "team"}, ...}): every slot 0..MAX_SLOTS-1 is a player.
pub fn roster_from_json(v: Option<&Json>) -> Roster {
    let mut r = Roster::new();
    for (k, x) in crate::json::int_keyed(v) {
        if (0..W::MAX_SLOTS as i64).contains(&k) {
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
    /// when the last State (forwarded or carrier) went to this peer (0 = none yet)
    last_state_out: f64,
    /// the last State forwarded to the others: (fixed part, sequence) - what a carrier duplicates (rule 6a)
    fwd_last: Option<(Vec<u8>, u32)>,
    pub name: String,
    pub look: String,
    pub fixed: Option<Vec<u8>>,
    /// 72: States for this link waiting for the next flush_out (sender slot, seq, body)
    outq: Vec<(u8, u32, Vec<u8>)>,
    /// when the oldest State in outq was queued, and outq's size (the bundle window, T2R_MATCHD_BUNDLE_MS)
    outq_t: f64,
    outq_bytes: usize,
    pub seq: u32,
    pub state_at: f64,
    pub pos: Option<[f64; 3]>,
    pub hp: f64,
    resync: [f64; 2],
    // State rate cap
    fwd_at: f64,
    fwd_pending: bool,
    fwd_actions: [u8; 33],
    // downs / own totals
    down: u8,
    down_at: f64,
    downer: Option<u8>,
    down_ep: u8,
    down_ep_at: f64,
    own: Option<[i64; 4]>, // downs, parts, executions, revives
    // AnimCmd budget (pre-mortem item 8): a token bucket of bytes per sender; every byte in goes out to N-1 peers
    anim_tok: f64,
    anim_t: f64,
    pub anim_drop: u64,
}

/// AnimCmd bytes per second one sender may have forwarded (measured live ~22 KB/s per stream; 3x headroom), and its burst
pub const ANIM_BPS: f64 = 64_000.0;
pub const ANIM_BURST: f64 = 64_000.0;

#[derive(Clone, Default)]
pub struct SlotState {
    pub dead: bool,
    pub grace: f64,
    pub cooldown: f64,
    pub granted: u32,
}

/// overtime.c g_ot: the round goes on until a team is eliminated while a team is out of lives.
#[derive(Clone, Debug)]
pub struct Overtime {
    pub state: u8, // 1 holding, 2 released
    pub t0: f64,
    pub had: [bool; 2],
    empty_since: Option<f64>,
    empty_team: i32,
    ended: bool,
}

/// interrogation progress pushed by the daemon.
#[derive(Clone, Debug)]
pub struct IntState {
    pub stages: [i64; 2],
    pub progress: [i64; 2],
    pub need: i64,
}

#[derive(Default, Clone, Debug)]
pub struct Stats {
    pub inp: u64,
    pub out: u64,
    pub grants: u64,
    pub deaths: u64,
    pub relayed_events: u64,
    /// events a player sent that only the host authors (HOST_ONLY_*), dropped
    pub forged_dropped: u64,
    /// events a player sent to target 0 that the server consumed as the host (TARGET0_CONSUMED_*), not forwarded
    pub consumed_t0: u64,
    /// carriers by kind: a = duplicate of another player's State, b = free-slot marker State
    pub carrier_a: u64,
    pub carrier_b: u64,
    pub state_dropped: u64,
    /// 72: Bundle datagrams sent, and the States in them
    pub bundles: u64,
    pub bundled: u64,
    pub ev: BTreeMap<String, u64>,
}

pub struct Match {
    pub sid: u32,
    /// the protocol of this match, locked by the first accepted Hello (None until then)
    pub ver: Option<u16>,
    pub fmt: W::Fmt,
    /// 72: send each link's States as Bundles (T2R_MATCHD_BUNDLE=0: off)
    pub bundle: bool,
    /// 72: per-receiver State rate (far / out of view / dead senders thinned, T2R_MATCHD_THIN; thin.rs)
    pub thin: crate::thin::Thin,
    /// 72: a link's queued States wait up to this long (s) for more to share its Bundle (T2R_MATCHD_BUNDLE_MS; 0 = sent after the
    /// socket pass that queued them, the tick sends everything anyway)
    pub bundle_win: f64,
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
    pub kills: BTreeMap<u8, u32>,
    pub deaths: BTreeMap<u8, u32>,
    pub overtime_on: bool,
    pub ot: Option<Overtime>,
    pub int_state: Option<IntState>,
    pub winter: bool,
    wx: Weather,
    honours_done: bool,
    /// joiners added through add_joiner: slot -> time of their Hello (None = not yet)
    pub jip: BTreeMap<u8, Option<f64>>,
    last_any: f64,
    /// (slot, packet) to send; drained by the server after every call.
    pub out: Vec<(u8, Vec<u8>)>,
    /// (winner, info) results for the daemon; drained by the server.
    pub results: Vec<(i64, Json)>,
    /// the match recording (rec.rs, T2R_MATCHD_REC_DIR), None when off
    pub rec: Option<crate::rec::Recorder>,
    /// replay hub only (replay.rs): the reviewer's slot and the playback switches; None on a live server
    pub replay: Option<crate::replay::Hooks>,
    /// replay hub index pass only: downs / deaths as they happen (replay.rs marks for the timeline); None otherwise
    pub marks: Option<Vec<Mark>>,
}

/// One timeline event of a recorded match (replay hub): `t` = the `now` of the event, `kind` MARK_*, `actor` the downer / killer
/// (0xFF = none: bled out, fall, suicide), `victim` the slot it happened to.
#[derive(Clone, Copy, Debug, PartialEq)]
pub struct Mark {
    pub t: f64,
    pub kind: u8,
    pub actor: u8,
    pub victim: u8,
}
pub const MARK_DOWN: u8 = 1;
pub const MARK_EXEC: u8 = 2; // death while downed, by a player (execution / finisher)
pub const MARK_DEATH: u8 = 3; // any other death (straight kill, bleed out, fall)

pub struct MatchCfg {
    pub map_idx: i64,
    pub spawns: usize,
    pub mode: String,
    pub duration: f64,
    pub lives: i64,
    pub state_hz: f64,
}

impl Match {
    pub fn new(sid: u32, roster: Roster, cfg: MatchCfg, spots: Vec<SpotDef>, mut rng: Rng, log: PLog) -> Match {
        let loot = Loot::new(&mut rng, spots, log.clone());
        Match {
            winter: WINTER_MAPS.contains(&cfg.map_idx),
            kills: BTreeMap::new(),
            deaths: BTreeMap::new(),
            overtime_on: true,
            ot: None,
            int_state: None,
            wx: Weather::new(),
            honours_done: false,
            jip: BTreeMap::new(),
            sid,
            ver: None,
            fmt: W::Fmt::Full,
            bundle: std::env::var("T2R_MATCHD_BUNDLE").map(|v| v != "0").unwrap_or(true),
            thin: crate::thin::Thin::new(crate::thin::Cfg::from_env()),
            bundle_win: std::env::var("T2R_MATCHD_BUNDLE_MS").ok().and_then(|v| v.trim().parse::<f64>().ok()).unwrap_or(16.0).clamp(0.0, 30.0) / 1000.0,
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
            rec: None,
            replay: None,
            marks: None,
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

    /// A packet under this match's protocol (PROTO_VERSION until the first Hello locks it).
    fn pkt(&self, ptype: u8, sender: u8, seq: u32, body: &[u8]) -> Vec<u8> {
        W::packet_v(ptype, sender, seq, self.ver.unwrap_or(W::PROTO_VERSION), body)
    }

    /// A State for one link: queued for the link's next Bundle under 72, else sent now.
    fn send_state(&mut self, to: u8, sender: u8, seq: u32, body: Vec<u8>, now: f64) {
        if self.bundle && self.fmt == W::Fmt::Netpack {
            if let Some(q) = self.peers.get_mut(&to) {
                if q.outq.is_empty() {
                    q.outq_t = now;
                }
                q.outq_bytes += body.len() + 7;
                q.outq.push((sender, seq, body));
                return;
            }
        }
        let pkt = self.pkt(W::STATE, sender, seq, &body);
        self.send(to, pkt);
    }

    pub fn has_queued(&self) -> bool {
        self.peers.values().any(|p| !p.outq.is_empty())
    }

    /// Send every link's queued States: one Bundle datagram per link (split at the UDP size), a lone State as a plain msg 5.
    pub fn flush_out(&mut self) {
        let slots: Vec<u8> = self.peers.iter().filter(|(_, p)| !p.outq.is_empty()).map(|(s, _)| *s).collect();
        self.flush_links(slots);
    }

    /// flush_out for the links whose oldest queued State waited bundle_win, or whose queue fills a datagram (bundle_win 0: all).
    pub fn flush_due(&mut self, now: f64) {
        let win = self.bundle_win;
        let slots: Vec<u8> = self
            .peers
            .iter()
            .filter(|(_, p)| !p.outq.is_empty() && (win <= 0.0 || now - p.outq_t >= win - 0.0005 || p.outq_bytes >= crate::wire_s3::BUNDLE_CAP))
            .map(|(s, _)| *s)
            .collect();
        self.flush_links(slots);
    }

    fn flush_links(&mut self, slots: Vec<u8>) {
        for s in slots {
            let q = self.peers.get_mut(&s).unwrap();
            q.outq_bytes = 0;
            let ents = std::mem::take(&mut q.outq);
            for it in crate::wire_s3::bundle_pack(ents, crate::wire_s3::BUNDLE_CAP, true) {
                match it {
                    crate::wire_s3::Out::Bundle(payload, n) => {
                        self.stats.bundles += 1;
                        self.stats.bundled += n as u64;
                        let pkt = self.pkt(W::BUNDLE, W::SERVER_SLOT, n, &payload);
                        self.send(s, pkt);
                    }
                    crate::wire_s3::Out::State(sender, seq, body) => {
                        let pkt = self.pkt(W::STATE, sender, seq, &body);
                        self.send(s, pkt);
                    }
                }
            }
        }
    }

    fn roster_players(&self) -> Vec<(u8, String, String, u8)> {
        self.peers.values().map(|p| (p.slot, p.name.clone(), p.look.clone(), self.team_of(p.slot))).collect()
    }

    pub fn broadcast_roster(&mut self) {
        let body = W::build_roster(0xFF, &self.roster_players());
        let pkt = self.pkt(W::ROSTER, W::SERVER_SLOT, 0, &body);
        if let Some(r) = self.replay.as_ref() {
            // replay: the reviewer only (none while seeking: the hub sends one when the seek is done)
            if !r.quiet && self.peers.contains_key(&r.spectator) {
                let sp = r.spectator;
                self.send(sp, pkt);
            }
            return;
        }
        let slots: Vec<u8> = self.peers.keys().copied().collect();
        for s in slots {
            self.send(s, pkt.clone());
        }
    }

    /// An event the SERVER authors (the host's SendEvent): sender byte 0, queued on each matching peer's channel and carried by the next
    /// State that goes to that peer. Target 0xFF = every player, else one player (slot 0 included).
    pub fn send_event(&mut self, etype: u8, data: &[u8], target: u8, now: f64) {
        if let Some(r) = self.rec.as_mut() {
            let mut d = Vec::with_capacity(2 + data.len());
            d.push(etype);
            d.push(target);
            d.extend_from_slice(data);
            r.put(crate::rec::K_SRV, 0, now, &d);
        }
        if let Some(r) = self.replay.as_ref() {
            // replay: the recorded server events are played instead (inject_event); only the reviewer's own ping replies are ours
            if !(etype == W::EV_PING && target == r.spectator) {
                return;
            }
        }
        for (s, p) in self.peers.iter_mut() {
            if target == W::BROADCAST || target == *s {
                p.chan.queue(etype, W::SERVER_SLOT, target, data, now);
            }
        }
    }

    /// replay: a recorded server event for the reviewer (sender byte 0, as the live server sent it). Target kept as recorded: the
    /// reviewer's client takes broadcast events; a targeted one (seed replies, a joiner's clock) is re-targeted to the reviewer.
    pub fn inject_event(&mut self, etype: u8, data: &[u8], target: u8, now: f64) {
        let Some(r) = self.replay.as_mut() else { return };
        let sp = r.spectator;
        if etype == W::EV_RESPAWN_GRANT {
            r.note_grant(data);
        }
        if r.quiet {
            // seeking: only the newest of a lasting kind (clock, weather) is held, queued when the seek is done
            if crate::replay::sticky_srv(etype) {
                r.held_srv.insert(etype, (target, data.to_vec()));
            }
            return;
        }
        let t = if target == W::BROADCAST { target } else { sp };
        if let Some(p) = self.peers.get_mut(&sp) {
            p.chan.queue(etype, W::SERVER_SLOT, t, data, now);
        }
    }

    /// replay: an event a recorded player sent, held while seeking (sticky kinds only), queued for the reviewer now
    pub fn inject_player_event(&mut self, etype: u8, sender: u8, target: u8, data: &[u8], now: f64) {
        let Some(sp) = self.replay.as_ref().map(|r| r.spectator) else { return };
        if let Some(p) = self.peers.get_mut(&sp) {
            p.chan.queue(etype, sender, target, data, now);
        }
    }

    /// replay: take the reviewer's link out of this match (kept across a rebuild for a backward seek: its event ids go on)
    pub fn take_peer(&mut self, slot: u8) -> Option<Peer> {
        self.peers.remove(&slot)
    }

    pub fn put_peer(&mut self, p: Peer) {
        self.peers.insert(p.slot, p);
    }

    /// replay: a recorded player whose packets stopped (the live server timed it out)
    pub fn drop_slot(&mut self, slot: u8, why: &str) {
        self.drop_peer(slot, why);
    }

    fn send_loot(&mut self, txs: Vec<Tx>, now: f64) {
        for (etype, data, target) in txs {
            self.send_event(etype, &data, target, now);
        }
    }

    /// A slot no player holds, for the rule 6b carrier's header sender: the highest one the daemon's roster does not list either (a
    /// player of that roster may still connect), else the highest not connected. None when every slot is connected.
    fn free_slot(&self) -> Option<u8> {
        let top = W::MAX_SLOTS as u8;
        (0..top).rev().find(|s| !self.peers.contains_key(s) && !self.roster.contains_key(s)).or_else(|| (0..top).rev().find(|s| !self.peers.contains_key(s)))
    }

    /// Carrier State for `to` (rules 6a-6c): the block of `to`'s link rides in (a) another player's last State, resent with the sequence
    /// unchanged (the client drops the duplicate, reads the block), else (b) the server_state marker under a free slot, else (c) nothing.
    fn carrier(&mut self, to: u8, now: f64) {
        let renum = self.thin.renumbers() && self.fmt == W::Fmt::Netpack;
        let thin = &self.thin;
        let donor = self
            .peers
            .values()
            .filter(|p| p.slot != to && p.fwd_last.is_some() && (!renum || thin.last_out(p.slot, to).is_some()))
            .max_by(|a, b| a.state_at.partial_cmp(&b.state_at).unwrap_or(std::cmp::Ordering::Equal))
            .map(|p| {
                let (carry, seq) = p.fwd_last.clone().unwrap();
                // renumbered streams: the sequence this receiver last got from the donor (a duplicate it drops, reading the block)
                (p.slot, (carry, if renum { thin.last_out(p.slot, to).unwrap_or(seq) } else { seq }))
            });
        if let Some((ds, (carry, dseq))) = donor {
            let blk = self.peers.get_mut(&to).unwrap().chan.write_block(now);
            self.stats.carrier_a += 1;
            self.peers.get_mut(&to).unwrap().last_state_out = now;
            let body = self.fmt.with_block(&carry, &blk);
            self.send_state(to, ds, dseq, body, now);
        } else if let Some(free) = self.free_slot() {
            let blk = self.peers.get_mut(&to).unwrap().chan.write_block(now);
            self.seq = self.seq.wrapping_add(1);
            self.stats.carrier_b += 1;
            self.peers.get_mut(&to).unwrap().last_state_out = now;
            let pkt = self.pkt(W::STATE, free, self.seq, &self.fmt.server_state(&blk));
            self.send(to, pkt);
        }
    }

    /// A peer that is owed a block (acks, events due) and got no State for CARRIER_S, or got none for KEEPALIVE_S, gets a carrier.
    /// `force` skips the CARRIER_S wait (match over: the last events go out at once).
    fn flush(&mut self, now: f64, force: bool) {
        let only = self.replay.as_ref().map(|r| r.spectator);
        if self.replay.as_ref().is_some_and(|r| r.quiet) {
            return;
        }
        let slots: Vec<u8> = self.peers.keys().copied().filter(|s| only.map_or(true, |o| o == *s)).collect();
        for s in slots {
            let p = &self.peers[&s];
            let idle = now - p.last_state_out;
            if (p.chan.due(now) && (force || idle >= CARRIER_S)) || idle >= KEEPALIVE_S {
                self.carrier(s, now);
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
            W::ANIMCMD if self.fmt != W::Fmt::Netpack && !self.replay.as_ref().is_some_and(|r| r.spectator == slot) => {
                // (72 carries the anim inside the State: no msg 7)
                p.anim_tok = (p.anim_tok + (now - p.anim_t).max(0.0) * ANIM_BPS).min(ANIM_BURST);
                p.anim_t = now;
                let n = data.len() as f64;
                if p.anim_tok < n {
                    p.anim_drop += 1;
                    if p.anim_drop == 1 || p.anim_drop % 1000 == 0 {
                        let d = p.anim_drop;
                        self.log.line(&format!("slot {} AnimCmd over {} B/s: {} dropped so far", slot, ANIM_BPS as i64, d));
                    }
                    return;
                }
                p.anim_tok -= n;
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
            let pkt = self.pkt(W::WELCOME, W::SERVER_SLOT, 0, &W::build_roster(slot, &self.roster_players()));
            self.send(slot, pkt);
            return;
        }
        // the match's protocol: locked by the first accepted Hello, else the client's when the hub speaks it
        let want = self.ver.unwrap_or(if W::HUB_VERSIONS.contains(&ver) { ver } else { W::PROTO_VERSION });
        let rej = |this: &mut Match, why: u8| {
            let mut b = vec![why];
            b.extend_from_slice(&want.to_le_bytes());
            let pkt = W::packet_v(W::REJECT, W::SERVER_SLOT, 0, want, &b);
            this.send(slot, pkt);
        };
        if ver != want {
            rej(self, W::REJECT_VERSION);
            self.log.line(&format!("slot {} rejected: protocol {} != {}", slot, ver, want));
            return;
        }
        let Some(r) = self.roster.get(&slot) else {
            rej(self, W::REJECT_FULL);
            self.log.line(&format!("slot {} rejected: not in the match roster", slot));
            return;
        };
        if self.ver.is_none() {
            self.ver = Some(ver);
            self.fmt = W::Fmt::of(ver).unwrap_or(W::Fmt::Full);
            let what = match self.fmt {
                W::Fmt::Full => "175-byte State",
                W::Fmt::Packed => "packed State",
                W::Fmt::Netpack => "packed State + anim section",
            };
            self.log.line(&format!("protocol {} ({})", ver, what));
        }
        let (hname, look) = W::parse_hello(body);
        let name = r.name.clone().filter(|n| !n.is_empty()).unwrap_or_else(|| if hname.is_empty() { format!("Player {}", slot + 1) } else { hname });
        let p = Peer {
            slot,
            chan: EventChannel::new(),
            last_recv: now,
            last_state_out: 0.0,
            fwd_last: None,
            name: name.clone(),
            look: look.clone(),
            fixed: None,
            outq: Vec::new(),
            outq_t: 0.0,
            outq_bytes: 0,
            seq: 0,
            state_at: 0.0,
            pos: None,
            hp: 100.0,
            resync: [now + RESYNC_AT[0], now + RESYNC_AT[1]],
            fwd_at: f64::NEG_INFINITY,
            fwd_pending: false,
            fwd_actions: [0; 33],
            down: 0,
            down_at: 0.0,
            downer: None,
            down_ep: 0,
            down_ep_at: 0.0,
            own: None,
            anim_tok: ANIM_BURST,
            anim_t: now,
            anim_drop: 0,
        };
        self.peers.insert(slot, p);
        self.ss[slot as usize] = SlotState::default();
        self.log.line(&format!("slot {} '{}' joined (team {}, look '{}'), {} connected", slot, name, self.team_of(slot), look, self.peers.len()));
        let pkt = self.pkt(W::WELCOME, W::SERVER_SLOT, 0, &W::build_roster(slot, &self.roster_players()));
        self.send(slot, pkt);
        self.broadcast_roster();
        if let Some(j) = self.jip.get_mut(&slot) {
            if j.is_none() {
                *j = Some(now); // join in progress: the current clock / score now, a respawn grant soon
                self.timer_sync(now, slot);
            }
        }
    }

    fn drop_peer(&mut self, slot: u8, why: &str) {
        if self.peers.remove(&slot).is_some() {
            self.thin.forget(slot);
            self.log.line(&format!("slot {} dropped ({}), {} connected", slot, why, self.peers.len()));
            self.broadcast_roster();
        }
    }

    /// P's State to every other player: P's fixed part (header sender P, P's sequence) plus the RECIPIENT's own event block.
    /// 72 (`frame` set): each recipient's rate is thin.rs's call, and with T2R_MATCHD_THIN=2 each recipient's copy of P's stream is
    /// renumbered there (no gaps for skipped frames, real gaps kept).
    fn forward_state(&mut self, slot: u8, carry: Option<Vec<u8>>, frame: Option<crate::thin::Frame>, now: f64) {
        let fmt = self.fmt;
        let running = self.running;
        let sdead = self.ss[slot as usize].dead;
        let p = self.peers.get_mut(&slot).unwrap();
        let Some(fixed) = p.fixed.clone() else { return };
        p.fwd_at = now;
        p.fwd_pending = false;
        if fmt == W::Fmt::Full {
            p.fwd_actions.copy_from_slice(&fixed[W::ACTION_BYTES]);
        }
        let seq = p.seq;
        let s_pos = p.pos;
        let dead = sdead || p.hp <= 0.0;
        p.fwd_last = Some((carry.unwrap_or_else(|| fixed.clone()), seq));
        if let Some(r) = self.replay.as_mut() {
            // replay: the anim section's sender clock (sendMs), noted from every frame (quiet too: a delta's low bits unwrap against it)
            let anim = if fmt == W::Fmt::Netpack { crate::wire_s3::parse(&fixed).filter(|a| a.a_len >= 3).map(|a| (a.a_off, a.a_len)) } else { None };
            if let Some((ao, al)) = anim {
                r.anim_note(slot, &fixed[ao..ao + al]);
            }
            // replay: every frame to the reviewer (no thinning), renumbered so its client always sees a newer sequence (seeks)
            let Some(out_seq) = r.seq_out(slot, seq, frame.map_or(true, |f| !f.slow_same)) else {
                // not sent (seeking, or waiting for a full frame after a seek): no carrier may repeat it
                if let Some(p) = self.peers.get_mut(&slot) {
                    p.fwd_last = None;
                }
                return;
            };
            if let Some(fl) = self.peers.get_mut(&slot).and_then(|p| p.fwd_last.as_mut()) {
                fl.1 = out_seq; // a carrier repeats what the reviewer last got (a duplicate it drops, reading the block)
            }
            let sp = r.spectator;
            if r.quiet || !self.peers.contains_key(&sp) {
                return;
            }
            // ... and that clock renumbered like the sequence: the client keeps an anim sample only if its sendMs is newer than the
            // newest it has (anim-rx), so after a backward seek every list would be dropped until the recording passed the old time
            // (until the first keyframe after a seek the anim section is left out: a delta names its keyframe by a 4-bit id, which the
            // client may still hold from before the seek - a delta decoded against that one is a wrong pose)
            let mut fixed = fixed;
            if let Some((ao, al)) = anim {
                if !r.anim_out(slot, &mut fixed[ao..ao + al]) {
                    fixed = crate::wire_s3::parts(&fixed).map(|p| p.carry).unwrap_or(fixed);
                }
            }
            let q = self.peers.get_mut(&sp).unwrap();
            let blk = q.chan.write_block(now);
            q.last_state_out = now;
            let body = fmt.with_block(&fixed, &blk);
            self.send_state(sp, slot, out_seq, body, now);
            return;
        }
        let slots: Vec<u8> = self.peers.keys().copied().filter(|&s| s != slot).collect();
        for s in slots {
            let mut out_seq = seq;
            if let (Some(fr), Some(at)) = (frame, s_pos) {
                let owed = self.peers[&s].chan.due(now);
                // datagram size as the receiver's share: body + game header + IP/UDP + relay framing
                let len = fixed.len() + W::HDR_LEN + 28 + 7;
                if !self.thin.decide(slot, s, at, fr, dead, running, owed, len, now) {
                    continue;
                }
                out_seq = self.thin.seq_out(slot, s, seq);
            }
            let q = self.peers.get_mut(&s).unwrap();
            let blk = q.chan.write_block(now);
            q.last_state_out = now;
            let body = fmt.with_block(&fixed, &blk);
            self.send_state(s, slot, out_seq, body, now);
        }
    }

    fn state(&mut self, slot: u8, seq: u32, body: &[u8], now: f64) {
        // one parse for everything (the 72 bitstream: position, health, fixed part, carrier copy, events)
        let Some(sp) = self.fmt.parts(body) else { return };
        if self.replay.as_ref().is_some_and(|r| r.spectator == slot) {
            // replay: the reviewer's own State goes nowhere and its events are dropped; its block's acks still clear our resends
            let p = self.peers.get_mut(&slot).unwrap();
            let _ = p.chan.read_block(&sp.events);
            return;
        }
        let (pos, hp) = (sp.pos, sp.hp);
        let frame = sp.view.map(|v| {
            self.thin.note(slot, seq, pos, v.cam, v.aiming);
            crate::thin::Frame { anim_key: v.anim_key, slow_full: v.slow_full, slow_same: v.slow_same, shots: v.shots, flags: v.flags }
        });
        let cap = self.state_hz > 0.0 && self.fmt == W::Fmt::Full;
        let p = self.peers.get_mut(&slot).unwrap();
        let actions_changed = cap && p.fwd_actions[..] != sp.fixed[W::ACTION_BYTES];
        p.fixed = Some(sp.fixed);
        p.seq = seq;
        p.state_at = now;
        p.pos = Some(pos);
        p.hp = hp;
        let due = !cap || now - p.fwd_at >= 1.0 / self.state_hz - CAP_SLACK_S || actions_changed;
        if p.fwd_pending {
            self.stats.state_dropped += 1; // the held State is replaced by this newer one (sent now or held in its place)
        }
        if !due {
            p.fwd_pending = true;
        }
        self.picker.note_position(slot, pos, now);
        if due {
            let carry = if self.fmt == W::Fmt::Netpack { Some(sp.carry) } else { None };
            self.forward_state(slot, carry, frame, now);
        }
        let evb = sp.events;
        if evb.is_empty() {
            return;
        }
        let evs = self.peers.get_mut(&slot).unwrap().chan.read_block(&evb);
        for (etype, sender, target, data) in evs {
            let k = format!("{:02x}>{:02x}{}", etype, target, if sender == slot { String::new() } else { format!(" from {}", sender) });
            if !self.stats.ev.contains_key(&k) {
                self.log.line(&format!("event seen: type 0x{:02x} sender {} target {} ({} B) on slot {}'s link", etype, sender, target, data.len(), slot));
            }
            *self.stats.ev.entry(k).or_insert(0) += 1;
            if sender != slot {
                continue;
            }
            // rule 9: a type (or type + op) only the host authors is dropped, whatever its target
            if is_host_only(etype, &data) {
                self.stats.forged_dropped += 1;
                let k = format!("forged {:02x}", etype);
                if !self.stats.ev.contains_key(&k) {
                    self.log.line(&format!("forged host event dropped: type 0x{:02x} op {} from slot {} (target {})", etype, data.first().copied().unwrap_or(0), slot, target));
                }
                *self.stats.ev.entry(k).or_insert(0) += 1;
                continue;
            }
            // rule 8: target 0xFF = processed here AND relayed; target 0 = the host's: consumed here if the server handles that kind,
            // else it is for player 0; any other target is relayed to that player only
            let consume = target == W::SERVER_SLOT && is_target0_consumed(etype, &data);
            if target == W::BROADCAST || consume {
                self.on_event(slot, etype, &data, now);
            }
            if consume {
                self.stats.consumed_t0 += 1;
                continue;
            }
            if let Some(r) = self.replay.as_mut() {
                // replay: the reviewer's client reads broadcast events only (it holds no recorded slot); while seeking only the
                // newest sticky event per (sender, type) is held, queued when the seek is done
                if target == W::BROADCAST && slot != r.spectator {
                    r.note_player(sender, etype, &data);
                    if r.quiet {
                        if crate::replay::sticky_player(etype) {
                            r.held.insert((sender, etype), data.clone());
                        }
                    } else {
                        let sp = r.spectator;
                        if let Some(q) = self.peers.get_mut(&sp) {
                            q.chan.queue(etype, sender, target, &data, now);
                            self.stats.relayed_events += 1;
                        }
                    }
                }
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
                    if self.marks.is_some() {
                        let (down, downer) = self.peers.get(&s).map(|p| (p.down, p.downer)).unwrap_or((0, None));
                        let by = if (killer as usize) < W::MAX_SLOTS && killer != s { Some(killer) } else { None };
                        let (kind, actor) = match (down, by) {
                            (d, Some(k)) if d != 0 => (MARK_EXEC, k),
                            (_, Some(k)) => (MARK_DEATH, k),
                            (_, None) => (MARK_DEATH, downer.filter(|&d| d != s).unwrap_or(0xFF)),
                        };
                        self.marks.as_mut().unwrap().push(Mark { t: now, kind, actor, victim: s });
                    }
                    self.ss[s as usize].dead = true;
                    self.stats.deaths += 1;
                    self.credit(s, killer);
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
            MSG_DOWNED => self.downed(s, data, now),
            MSG_OWN if data.len() >= 17 && data[0] == 1 => {
                let i = |o: usize| i32::from_le_bytes([data[o], data[o + 1], data[o + 2], data[o + 3]]) as i64;
                let u = |o: usize| u32::from_le_bytes([data[o], data[o + 1], data[o + 2], data[o + 3]]) as i64;
                if let Some(p) = self.peers.get_mut(&s) {
                    p.own = Some([i(1), i(5), u(9), u(13)]);
                }
            }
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

    /// MSG_DOWNED: a downed player is not dead - it can be revived or bleed out. An older epoch than the newest seen in the last 10 s is a
    /// reordered / late resend and is ignored (the clients' rule).
    fn downed(&mut self, s: u8, d: &[u8], now: f64) {
        if d.is_empty() || d[0] > 2 {
            return;
        }
        let Some(p) = self.peers.get_mut(&s) else { return };
        if d.len() >= 6 {
            let ep = d[5];
            if p.down_ep_at != 0.0 && now - p.down_ep_at < 10.0 && (ep.wrapping_sub(p.down_ep) as i8) < 0 {
                return;
            }
            p.down_ep = ep;
            p.down_ep_at = now;
        }
        let state = d[0];
        if state == 1 && p.down == 0 {
            if let Some(mk) = self.marks.as_mut() {
                let actor = if d.len() >= 2 && (d[1] as usize) < W::MAX_SLOTS && d[1] != s { d[1] } else { 0xFF };
                mk.push(Mark { t: now, kind: MARK_DOWN, actor, victim: s });
            }
        }
        if state != 0 {
            p.down = state;
            p.down_at = now;
            if state == 1 && d.len() >= 2 && (d[1] as usize) < W::MAX_SLOTS {
                p.downer = Some(d[1]);
            }
        } else {
            let was = p.down;
            p.down = 0;
            if d.len() >= 2 && d[1] == 0xFE {
                p.downer = None; // revived: the down is closed, no credit later
            }
            if was != 0 {
                let why = if d.len() >= 2 && d[1] == 0xFE { "revived" } else { "up / dead" };
                self.log.line(&format!("slot {} {} (was downed)", s, why));
            }
        }
    }

    /// The death report names the killer (an execution / finisher is the executioner's kill). A death with no killer after a down (bled
    /// out: winmm drops the credit hit) is the downer's kill.
    fn credit(&mut self, s: u8, killer: u8) {
        *self.deaths.entry(s).or_insert(0) += 1;
        let downer = self.peers.get(&s).and_then(|p| p.downer);
        let who = if (killer as usize) < W::MAX_SLOTS && killer != s {
            Some(killer)
        } else {
            downer.filter(|&d| d != s)
        };
        if let Some(p) = self.peers.get_mut(&s) {
            p.down = 0;
            p.downer = None;
        }
        if let Some(w) = who {
            if self.team_of(w) != self.team_of(s) {
                *self.kills.entry(w).or_insert(0) += 1;
            }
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
    /// Downed (bleeding, may be revived) = still in the match: winmm's elimination check counts a downed player as alive.
    pub fn is_downed(&self, s: u8) -> bool {
        self.peers.get(&s).map_or(false, |p| p.down != 0 && !self.ss[s as usize].dead && self.last_tick.unwrap_or(0.0) - p.down_at <= DOWNED_STALE_S)
    }

    pub fn alive(&mut self, s: u8) -> bool {
        if self.is_downed(s) {
            return true;
        }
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
        self.ss[s as usize].granted += 1;
        if let Some(p) = self.peers.get_mut(&s) {
            p.down = 0;
        }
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

    /// event 6: running, remaining (the held value in overtime), duration, team lives.
    fn timer_sync(&mut self, now: f64, target: u8) {
        let ts = W::timer_sync(self.running, self.remaining, self.duration, self.lives[0].clamp(0, 255) as u8, self.lives[1].clamp(0, 255) as u8);
        self.send_event(W::EV_TIMER_SYNC, &ts, target, now);
    }

    fn team_counts(&self) -> [u32; 2] {
        let mut n = [0u32; 2];
        for s in self.peers.keys() {
            n[self.team_of(*s) as usize] += 1;
        }
        n
    }

    /// overtime.c: the clock is within OT_START of the end while a team is out of lives: the round goes on until a team is eliminated.
    fn overtime_start(&mut self, now: f64) {
        if self.ot.is_some() || !self.overtime_on || self.mode == "interrogation" {
            return;
        }
        if self.duration <= 0.0 || !(self.remaining > 0.0 && self.remaining <= OT_START) || self.lives[0].min(self.lives[1]) > 0 {
            return;
        }
        if self.remaining < OT_FLOOR {
            let d = OT_FLOOR - self.remaining;
            self.duration += d;
            self.remaining += d;
        }
        let n = self.team_counts();
        self.ot = Some(Overtime { state: 1, t0: now, had: [n[0] > 0, n[1] > 0], empty_since: None, empty_team: -1, ended: false });
        self.log.line(&format!("overtime: START - team lives {:?}, players {:?}: the round goes on until a team is eliminated", self.lives, n));
    }

    fn overtime_hold(&mut self, now: f64) {
        let Some(ot) = self.ot.as_mut() else { return };
        if ot.state != 1 {
            return;
        }
        if self.lives[0].min(self.lives[1]) > 0 {
            ot.state = 2; // both teams have lives again: released, the clock runs out
            let t0 = ot.t0;
            if self.remaining > OT_START {
                self.remaining = OT_START;
            }
            self.log.line(&format!("overtime: RELEASED after {:.1} s (both teams have lives again) - the time-out rule decides", now - t0));
            return;
        }
        if self.remaining < OT_FLOOR {
            self.remaining = OT_FLOOR; // event 6 carries the held value
        }
    }

    /// A team that left the match entirely (both had players at the start) for OT_EMPTY_S: the other team wins. Overtime only.
    fn overtime_empty(&mut self, now: f64) {
        let n = self.team_counts();
        let Some(ot) = self.ot.as_mut() else { return };
        let mut et: i32 = -1;
        if ot.had[0] && ot.had[1] {
            et = if n[0] == 0 && n[1] > 0 { 0 } else if n[1] == 0 && n[0] > 0 { 1 } else { -1 };
        }
        if et < 0 {
            ot.empty_since = None;
        } else if ot.empty_since.is_none() || ot.empty_team != et {
            ot.empty_since = Some(now);
            ot.empty_team = et;
            self.log.line(&format!("overtime: team {} has no player in the match any more - ends in {:.0} s unless one is back", et, OT_EMPTY_S));
        } else if !ot.ended && now - ot.empty_since.unwrap() >= OT_EMPTY_S {
            ot.ended = true;
            self.end((et ^ 1) as i64, &format!("team {} left the match (overtime)", et), now);
        }
    }

    /// immersion.c imm_honours_compute (the host's list): per column the player with the highest total (> 0; a tie goes to the lowest
    /// slot) from the owners' 0xAE totals. Columns: 0 downs, 1 executions, 2 revives, 3 parts. Needs >= 2 players. Sent twice.
    fn honours(&mut self, now: f64) {
        if self.peers.len() < 2 {
            return;
        }
        let mut lines: Vec<(u8, u8, i32)> = Vec::new();
        for (c, idx) in [0usize, 2, 3, 1].iter().enumerate() {
            let (mut best, mut who) = (0i64, None);
            for (s, p) in &self.peers {
                let v = p.own.map_or(0, |o| o[*idx]);
                if v > best {
                    best = v;
                    who = Some(*s);
                }
            }
            if let Some(w) = who {
                lines.push((c as u8, w, best as i32));
            }
        }
        let mut msg = vec![lines.len() as u8];
        for (c, s, v) in &lines {
            msg.push(*c);
            msg.push(*s);
            msg.extend_from_slice(&v.to_le_bytes());
        }
        self.send_event(MSG_HONOURS, &msg, W::BROADCAST, now);
        self.send_event(MSG_HONOURS, &msg, W::BROADCAST, now);
        self.log.line(&format!("honours: {:?}", lines));
    }

    /// Join in progress (daemon command `join`): the slot enters the roster before its Hello. -> false when the match is over or the
    /// slot is taken by someone connected.
    pub fn add_joiner(&mut self, slot: i64, name: &str, team: i64) -> bool {
        if !(0..W::MAX_SLOTS as i64).contains(&slot) || self.over.is_some() {
            return false;
        }
        let slot = slot as u8;
        if self.peers.contains_key(&slot) {
            return false;
        }
        self.roster.insert(slot, RosterEntry { name: Some(name.to_string()), team: Some(team & 1) });
        self.jip.insert(slot, None);
        self.ss[slot as usize] = SlotState::default();
        self.log.line(&format!("jip: slot {} '{}' added to team {} (waiting for its Hello)", slot, name, team & 1));
        true
    }

    pub fn set_int_state(&mut self, stages: [i64; 2], progress: [i64; 2], need: i64) {
        self.int_state = Some(IntState { stages, progress, need });
    }

    fn side_eliminated(&mut self, team: u8) -> bool {
        if !self.running || self.lives[team as usize] > 0 {
            return false;
        }
        let on: Vec<u8> = self.peers.keys().copied().filter(|&s| self.team_of(s) == team).collect();
        !on.is_empty() && !on.iter().any(|&s| self.alive(s)) // short-circuits like the Python's any()
    }

    /// interrogation.c: the clock ends an Interrogation match by PROGRESS - lockbox stages, then interrogations (capped at `need`); equal =
    /// draw. No report from the daemon = both 0 = a draw, as on the clients.
    fn int_verdict(&self) -> i64 {
        let (st, pr, need) = match &self.int_state {
            Some(i) => (i.stages, i.progress, if i.need != 0 { i.need } else { 5 }),
            None => ([0, 0], [0, 0], 5),
        };
        let (p0, p1) = (pr[0].min(need), pr[1].min(need));
        let r = if st[0] > st[1] {
            0
        } else if st[1] > st[0] {
            1
        } else if p0 > p1 {
            0
        } else if p1 > p0 {
            1
        } else {
            2
        };
        self.log.line(&format!("match end: interrogation clock - stages {}/{}, interrogations {}/{} -> {}", st[0], st[1], p0, p1, ["team 0 ahead", "team 1 ahead", "DRAW"][r as usize]));
        r
    }

    fn tiebreak(&self) -> i64 {
        if self.mode == "interrogation" {
            return self.int_verdict();
        }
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
        if self.fmt == W::Fmt::Netpack {
            let t = self.thin.stats;
            self.log.line(&format!(
                "thin mode {}: {} of {} frames {} ({:.1} % of {} KB), relevant {} far {} dead {} forced {}",
                self.thin.cfg.mode,
                t.skip_frames,
                t.frames,
                if self.thin.cfg.mode == 2 { "skipped" } else { "would skip" },
                if t.bytes > 0 { 100.0 * t.skip_bytes as f64 / t.bytes as f64 } else { 0.0 },
                t.bytes / 1024,
                t.relevant,
                t.far,
                t.dead,
                t.forced
            ));
        }
        let info = Json::obj(vec![
            ("why", Json::str(why)),
            ("lives", Json::Arr(vec![Json::Int(self.lives[0]), Json::Int(self.lives[1])])),
            ("remaining", Json::Num((self.remaining * 10.0).round() / 10.0)),
            ("kills", Json::Obj(self.kills.iter().map(|(s, n)| (s.to_string(), Json::Int(*n as i64))).collect())),
            ("deaths", Json::Obj(self.deaths.iter().map(|(s, n)| (s.to_string(), Json::Int(*n as i64))).collect())),
        ]);
        self.results.push((winner, info));
    }

    /// thin.rs counters: frames the rate looked at, and those it skipped (mode 2) or would skip (mode 1), with their bytes
    pub fn thin_json(&self) -> Json {
        let t = &self.thin.stats;
        Json::obj(vec![
            ("mode", Json::Int(self.thin.cfg.mode as i64)),
            ("frames", Json::Int(t.frames as i64)),
            ("bytes", Json::Int(t.bytes as i64)),
            ("skip_frames", Json::Int(t.skip_frames as i64)),
            ("skip_bytes", Json::Int(t.skip_bytes as i64)),
            ("skip_pct", Json::Num(if t.bytes > 0 { (1000.0 * t.skip_bytes as f64 / t.bytes as f64).round() / 10.0 } else { 0.0 })),
            ("relevant", Json::Int(t.relevant as i64)),
            ("far", Json::Int(t.far as i64)),
            ("dead", Json::Int(t.dead as i64)),
            ("forced", Json::Int(t.forced as i64)),
        ])
    }

    pub fn tick(&mut self, now: f64) {
        let dt = match self.last_tick {
            None => 0.0,
            Some(t) => (now - t).clamp(0.0, 0.5),
        };
        self.last_tick = Some(now);
        // (replay: recorded players leave by their recorded GOODBYE or the hub's drop_slot; only the reviewer can time out here)
        let only = self.replay.as_ref().map(|r| r.spectator);
        let silent: Vec<u8> = self.peers.iter().filter(|(s, p)| now - p.last_recv > PEER_TIMEOUT_S && only.map_or(true, |o| o == **s)).map(|(s, _)| *s).collect();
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
                self.forward_state(s, None, None, now);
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
                self.overtime_start(now);
                self.remaining = (self.remaining - dt).max(0.0);
                self.overtime_hold(now);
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
                self.timer_sync(now, W::BROADCAST);
            }
            if self.running && self.winter {
                if let Some(wx) = self.wx.due(now, &mut self.rng) {
                    self.send_event(MSG_WEATHER, &wx, W::BROADCAST, now);
                }
            }
            let joiners: Vec<(u8, f64)> = self.jip.iter().filter_map(|(s, a)| a.map(|t| (*s, t))).collect();
            for (s, at) in joiners {
                if now - at >= JIP_GRANT_S && self.peers.contains_key(&s) && self.running {
                    self.jip.remove(&s);
                    if self.ss[s as usize].granted == 0 {
                        self.log.line(&format!("jip: slot {} asked for no respawn - granting one", s));
                        self.request_respawn(s, now, true);
                    }
                }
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
                } else if self.mode != "interrogation" && self.lives[0] != self.lives[1] {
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
            } else if self.ot.as_ref().map_or(false, |o| o.state == 1) {
                self.overtime_empty(now);
            }
        }
        if self.over.is_some() && !self.honours_done && now - self.ended_at.unwrap_or(now) >= HONOURS_AT_S {
            self.honours_done = true;
            self.honours(now);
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
        self.rec_log(Some(now));
    }

    /// This match's log lines since the last call into its recording (K_LOG, text), at `now` (None = the recording's last time: close).
    /// Without a recording the lines are dropped (the tap stays empty-bounded either way).
    pub fn rec_log(&mut self, now: Option<f64>) {
        let lines = self.log.drain_tap();
        if let Some(r) = self.rec.as_mut() {
            let t = now.unwrap_or_else(|| r.last_now());
            for l in lines {
                let b = l.as_bytes();
                r.put(crate::rec::K_LOG, 0, t, &b[..b.len().min(4000)]);
            }
        }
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
            ("overtime", Json::Bool(self.ot.as_ref().map_or(false, |o| o.state == 1))),
            ("downed", Json::Arr(self.peers.keys().filter(|s| self.is_downed(**s)).map(|s| Json::Int(*s as i64)).collect())),
            (
                "stats",
                Json::obj(vec![
                    ("in", Json::Int(st.inp as i64)),
                    ("out", Json::Int(st.out as i64)),
                    ("grants", Json::Int(st.grants as i64)),
                    ("deaths", Json::Int(st.deaths as i64)),
                    ("relayed_events", Json::Int(st.relayed_events as i64)),
                    ("forged_dropped", Json::Int(st.forged_dropped as i64)),
                    ("consumed_t0", Json::Int(st.consumed_t0 as i64)),
                    ("carrier_a", Json::Int(st.carrier_a as i64)),
                    ("carrier_b", Json::Int(st.carrier_b as i64)),
                    ("state_dropped", Json::Int(st.state_dropped as i64)),
                    ("bundles", Json::Int(st.bundles as i64)),
                    ("bundled", Json::Int(st.bundled as i64)),
                ]),
            ),
            ("thin", self.thin_json()),
        ])
    }
}

pub fn team_of(roster: &Roster, slot: u8) -> u8 {
    match roster.get(&slot).and_then(|r| r.team) {
        Some(t) => (t & 1) as u8,
        None => slot & 1,
    }
}
