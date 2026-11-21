//! t2r-relay: the daemon's UDP side as its own process. Rust port of `UdpRelay` in tools/daemon.py, same opcodes, same limits,
//! same log lines (so the daemon.log greps keep working on relay.log). The daemon runs with T2R_UDP_RELAY=external and does not
//! bind the UDP port; this process does.
//!
//! Opcodes (first byte):
//!   03 keepalive   [03][u32 seq]: answered with [04][seq] (the game's "game servers" check needs the 04) and relayed to the other
//!                  keepalive sockets
//!   00 HELLO       [00][u32 sid][u8 slot]: binds (sid, slot) to the sender, answered with [01]
//!   02 DATA        [02][u32 sid][u8 src][u8 dst][payload]: relayed to slot dst of the sid (0xFF = every slot but src)
//!   anything else  relayed to the other "gameplay" sockets
//!
//! Hardening (as the Python): datagrams over udp_max are dropped; every source address has a token bucket (packets and bytes);
//! a live slot is not taken over by DATA from another IP within rebind_s of its last packet (a HELLO always rebinds); the
//! tables are bounded; malformed packets are counted, never fatal; a failed send to one peer never delays the others. The relay
//! does not reorder, dedupe or retransmit (the game's T2RO sequence numbers do that).
//!
//! The Relay is pure: `handle()` fills `fwd` (targets for the packet just handled) and `direct` (pong / ack); main.rs sends them.

use std::collections::{BinaryHeap, HashMap, HashSet};
use std::net::SocketAddr;
use std::time::Instant;

pub mod log;
use log::Log;

pub const STALE_S: f64 = 15.0; // a keepalive / gameplay table entry silent this long is dropped
pub const TABLE_MAX: usize = 512; // keepalive / gameplay tables (one packet goes to every other entry)
pub const RELAY_MAX: usize = 4096; // (sid, slot) slots
pub const BUCKETS_MAX: usize = 4096;
pub const SEEN_MAX: usize = 4000;
pub const STATS_MAX: usize = 100_000; // per-address counters between two status lines (a source-port spray; the Python has no cap)
pub const STATS_LINES: usize = 24;

#[derive(Clone, Debug)]
pub struct Cfg {
    pub udp_max: usize,
    pub pps: f64,
    pub bps: f64,
    pub burst_s: f64,
    pub idle_s: f64,
    pub rebind_s: f64,
    pub strict: bool,
}

impl Default for Cfg {
    fn default() -> Cfg {
        Cfg { udp_max: 2048, pps: 3000.0, bps: 6.0 * 1024.0 * 1024.0, burst_s: 1.5, idle_s: 600.0, rebind_s: 5.0, strict: false }
    }
}

impl Cfg {
    /// The daemon's environment names (T2R_UDP_MAX, T2R_UDP_PPS, T2R_UDP_BPS, T2R_RELAY_IDLE_S, T2R_RELAY_STRICT).
    pub fn from_env() -> Cfg {
        let d = Cfg::default();
        let f = |k: &str, v: f64| std::env::var(k).ok().and_then(|s| s.trim().parse::<f64>().ok()).unwrap_or(v);
        Cfg {
            udp_max: f("T2R_UDP_MAX", d.udp_max as f64) as usize,
            pps: f("T2R_UDP_PPS", d.pps),
            bps: f("T2R_UDP_BPS", d.bps),
            burst_s: d.burst_s,
            idle_s: f("T2R_RELAY_IDLE_S", d.idle_s),
            rebind_s: d.rebind_s,
            strict: std::env::var("T2R_RELAY_STRICT").map(|v| v.trim() == "1").unwrap_or(false),
        }
    }
}

/// Token bucket for one source: packets and bytes.
pub struct Bucket {
    pk: f64,
    by: f64,
    pub t: f64,
    pub dropped: u64,
    last_log: f64,
}

impl Bucket {
    fn new(now: f64, c: &Cfg) -> Bucket {
        Bucket { pk: c.pps * c.burst_s, by: c.bps * c.burst_s, t: now, dropped: 0, last_log: 0.0 }
    }
    fn allow(&mut self, size: usize, now: f64, c: &Cfg) -> bool {
        let dt = (now - self.t).max(0.0);
        self.t = now;
        self.pk = (c.pps * c.burst_s).min(self.pk + dt * c.pps);
        self.by = (c.bps * c.burst_s).min(self.by + dt * c.bps);
        if self.pk < 1.0 || self.by < size as f64 {
            self.dropped += 1;
            return false;
        }
        self.pk -= 1.0;
        self.by -= size as f64;
        true
    }
}

/// (sid, slot) -> address, indexed by sid (a broadcast walks only its own match, the Python walks every slot).
#[derive(Default)]
pub struct Slots {
    by_sid: HashMap<u32, Vec<(u8, SocketAddr, f64)>>,
    n: usize,
}

impl Slots {
    pub fn get(&self, sid: u32, slot: u8) -> Option<(SocketAddr, f64)> {
        self.by_sid.get(&sid)?.iter().find(|e| e.0 == slot).map(|e| (e.1, e.2))
    }
    pub fn contains(&self, sid: u32, slot: u8) -> bool {
        self.get(sid, slot).is_some()
    }
    pub fn set(&mut self, sid: u32, slot: u8, a: SocketAddr, now: f64) {
        let v = self.by_sid.entry(sid).or_default();
        if let Some(e) = v.iter_mut().find(|e| e.0 == slot) {
            e.1 = a;
            e.2 = now;
        } else {
            v.push((slot, a, now));
            self.n += 1;
        }
    }
    pub fn len(&self) -> usize {
        self.n
    }
    pub fn is_empty(&self) -> bool {
        self.n == 0
    }
    pub fn sids(&self) -> usize {
        self.by_sid.len()
    }
    /// Keep the slots `keep` says yes to.
    pub fn retain(&mut self, mut keep: impl FnMut(u32, u8, f64) -> bool) {
        let mut n = 0;
        self.by_sid.retain(|&sid, v| {
            v.retain(|e| keep(sid, e.0, e.2));
            n += v.len();
            !v.is_empty()
        });
        self.n = n;
    }
    fn others(&self, sid: u32, src: u8, out: &mut Vec<SocketAddr>) {
        if let Some(v) = self.by_sid.get(&sid) {
            out.extend(v.iter().filter(|e| e.0 != src).map(|e| e.1));
        }
    }
    fn oldest(&self, k: usize) -> Vec<(u32, u8)> {
        let mut all: Vec<(f64, u32, u8)> = self.by_sid.iter().flat_map(|(&s, v)| v.iter().map(move |e| (e.2, s, e.0))).collect();
        all.sort_by(|a, b| a.0.partial_cmp(&b.0).unwrap_or(std::cmp::Ordering::Equal));
        all.into_iter().take(k).map(|e| (e.1, e.2)).collect()
    }
}

#[derive(Clone, Copy, PartialEq, Eq, Hash)]
enum Seen {
    Addr(SocketAddr, i16),
    Relay(u32, u8, u8),
}

#[derive(Clone, Copy)]
enum Table {
    Ka,
    Gp,
}

/// Test-only lag / loss on relayed packets (T2R_SIM_LAG ms one way + T2R_SIM_JITTER ms random extra, T2R_SIM_LOSS percent
/// dropped; a present `off_path` file switches it off, re-checked every second). Pongs / acks are never delayed (as the Python).
pub struct Sim {
    pub lag_ms: f64,
    pub jitter_ms: f64,
    pub loss_pct: f64,
    pub off_path: Option<std::path::PathBuf>,
    off: bool,
    off_at: f64,
    rng: u64,
    seq: u64,
    q: BinaryHeap<Delayed>,
}

struct Delayed {
    due: f64,
    seq: u64,
    data: Vec<u8>,
    to: SocketAddr,
}
impl PartialEq for Delayed {
    fn eq(&self, o: &Self) -> bool {
        self.seq == o.seq
    }
}
impl Eq for Delayed {}
impl PartialOrd for Delayed {
    fn partial_cmp(&self, o: &Self) -> Option<std::cmp::Ordering> {
        Some(self.cmp(o))
    }
}
impl Ord for Delayed {
    // min-heap on (due, seq)
    fn cmp(&self, o: &Self) -> std::cmp::Ordering {
        o.due.partial_cmp(&self.due).unwrap_or(std::cmp::Ordering::Equal).then(o.seq.cmp(&self.seq))
    }
}

impl Sim {
    pub fn new(lag_ms: f64, jitter_ms: f64, loss_pct: f64, off_path: Option<std::path::PathBuf>, seed: u64) -> Sim {
        Sim { lag_ms, jitter_ms, loss_pct, off_path, off: false, off_at: f64::MIN, rng: seed | 1, seq: 0, q: BinaryHeap::new() }
    }
    fn unit(&mut self) -> f64 {
        // xorshift64*
        self.rng ^= self.rng >> 12;
        self.rng ^= self.rng << 25;
        self.rng ^= self.rng >> 27;
        (self.rng.wrapping_mul(0x2545_F491_4F6C_DD1D) >> 11) as f64 / (1u64 << 53) as f64
    }
    pub fn next_due(&self) -> Option<f64> {
        self.q.peek().map(|d| d.due)
    }
    pub fn queued(&self) -> usize {
        self.q.len()
    }
}

#[derive(Default)]
pub struct Counters(Vec<(&'static str, u64)>);
impl Counters {
    pub fn bump(&mut self, k: &'static str) -> u64 {
        if let Some(e) = self.0.iter_mut().find(|e| e.0 == k) {
            e.1 += 1;
            return e.1;
        }
        self.0.push((k, 1));
        1
    }
    pub fn get(&self, k: &str) -> u64 {
        self.0.iter().find(|e| e.0 == k).map(|e| e.1).unwrap_or(0)
    }
    pub fn is_empty(&self) -> bool {
        self.0.is_empty()
    }
    pub fn clear(&mut self) {
        self.0.clear()
    }
    /// The Python dict repr: {'rate-limited': 5, 'oversized': 1}
    pub fn repr(&self) -> String {
        let v: Vec<String> = self.0.iter().map(|(k, n)| format!("'{}': {}", k, n)).collect();
        format!("{{{}}}", v.join(", "))
    }
}

/// Totals since start (never reset; the status line and the load test read them).
#[derive(Default, Clone, Copy, Debug)]
pub struct Totals {
    pub pk_in: u64,
    pub pk_out: u64,
    pub panics: u64,
}

pub struct Relay {
    pub cfg: Cfg,
    pub log: Log,
    /// Targets of the packet `handle()` was just given (main.rs sends that same buffer to each, then clears this).
    pub fwd: Vec<SocketAddr>,
    /// Small direct answers (pong / ack): bytes, length, address.
    pub direct: Vec<([u8; 5], usize, SocketAddr)>,
    pub sim: Option<Sim>,
    pub slots: Slots,
    pub ka: HashMap<SocketAddr, f64>,
    pub gp: HashMap<SocketAddr, f64>,
    pub buckets: HashMap<SocketAddr, Bucket>,
    pub counters: Counters,
    pub strict_sids: HashSet<u32>,
    pub sock_stats: String,
    pub totals: Totals,
    seen: HashMap<Seen, u32>,
    last_prune: f64,
    udp_errs: u64,
    // status-line numbers, reset every status tick
    sizes: [u64; 6],
    pk_in: HashMap<SocketAddr, u64>,
    pk_out: HashMap<SocketAddr, u64>,
    udp_stats: HashMap<(SocketAddr, i16), u64>,
    relay_stats: HashMap<(u32, u8, u8), u64>,
    relay_types: HashMap<(u8, u8, u8, usize), u64>,
    stats_over: u64,
    max_handle_ms: f64,
}

const SIZE_BINS: [&str; 6] = ["<=128", "<=256", "<=512", "<=1024", "<=1200", ">1200"];
fn size_bin(n: usize) -> usize {
    match n {
        0..=128 => 0,
        129..=256 => 1,
        257..=512 => 2,
        513..=1024 => 3,
        1025..=1200 => 4,
        _ => 5,
    }
}

/// Python's repr of an address tuple: ('1.2.3.4', 5000)
pub fn pa(a: SocketAddr) -> String {
    format!("('{}', {})", a.ip(), a.port())
}

/// bytes.hex(" ") of the first n bytes
pub fn hex(d: &[u8], n: usize) -> String {
    let mut s = String::with_capacity(n.min(d.len()) * 3);
    for (i, b) in d.iter().take(n).enumerate() {
        if i > 0 {
            s.push(' ');
        }
        s.push_str(&format!("{:02x}", b));
    }
    s
}

fn bump_map<K: std::hash::Hash + Eq>(m: &mut HashMap<K, u64>, k: K, over: &mut u64) {
    if let Some(v) = m.get_mut(&k) {
        *v += 1;
    } else if m.len() < STATS_MAX {
        m.insert(k, 1);
    } else {
        *over += 1;
    }
}

fn top<K: Clone>(m: &HashMap<K, u64>, n: usize) -> Vec<(K, u64)> {
    let mut v: Vec<(K, u64)> = m.iter().map(|(k, c)| (k.clone(), *c)).collect();
    v.sort_by(|a, b| b.1.cmp(&a.1));
    v.truncate(n);
    v
}

impl Relay {
    pub fn new(cfg: Cfg, log: Log) -> Relay {
        Relay {
            cfg,
            log,
            fwd: Vec::with_capacity(16),
            direct: Vec::with_capacity(2),
            sim: None,
            slots: Slots::default(),
            ka: HashMap::new(),
            gp: HashMap::new(),
            buckets: HashMap::new(),
            counters: Counters::default(),
            strict_sids: HashSet::new(),
            sock_stats: String::new(),
            totals: Totals::default(),
            seen: HashMap::new(),
            last_prune: 0.0,
            udp_errs: 0,
            sizes: [0; 6],
            pk_in: HashMap::new(),
            pk_out: HashMap::new(),
            udp_stats: HashMap::new(),
            relay_stats: HashMap::new(),
            relay_types: HashMap::new(),
            stats_over: 0,
            max_handle_ms: 0.0,
        }
    }

    pub fn handle(&mut self, data: &[u8], addr: SocketAddr, now: f64) {
        let t0 = Instant::now();
        self.handle_inner(data, addr, now);
        let ms = t0.elapsed().as_secs_f64() * 1000.0;
        if ms > self.max_handle_ms {
            self.max_handle_ms = ms;
        }
    }

    fn seen_once(&mut self, k: Seen, max: u32) -> bool {
        let e = self.seen.entry(k).or_insert(0);
        if *e < max {
            *e += 1;
            true
        } else {
            false
        }
    }

    fn handle_inner(&mut self, data: &[u8], addr: SocketAddr, now: f64) {
        self.prune(now);
        if self.seen.len() > SEEN_MAX {
            self.seen.clear(); // (the once-a-minute prune is too slow for a source-port spray)
        }
        let n = data.len();
        self.totals.pk_in += 1;
        self.sizes[size_bin(n)] += 1;
        bump_map(&mut self.pk_in, addr, &mut self.stats_over);
        if n > self.cfg.udp_max {
            let c = self.counters.bump("oversized");
            if matches!(c, 1 | 10 | 100 | 1000) {
                self.log.log("UDP-DROP oversized", &format!("{} {}B (#{})", pa(addr), n, c));
            }
            return;
        }
        if !self.buckets.contains_key(&addr) {
            if self.buckets.len() > BUCKETS_MAX {
                // address spray: forget the quiet ones first; only when all are busy stop tracking and drop the new ones
                self.buckets.retain(|_, b| now - b.t <= 10.0);
            }
            if self.buckets.len() > BUCKETS_MAX {
                self.counters.bump("rate-limited");
                return;
            }
            self.buckets.insert(addr, Bucket::new(now, &self.cfg));
        }
        let cfg = &self.cfg;
        let b = self.buckets.get_mut(&addr).expect("bucket");
        if !b.allow(n, now, cfg) {
            let note = if now - b.last_log > 10.0 {
                b.last_log = now;
                Some(b.dropped)
            } else {
                None
            };
            self.counters.bump("rate-limited");
            if let Some(d) = note {
                let (pps, mbs) = (self.cfg.pps, self.cfg.bps / 1e6);
                self.log.log("UDP-DROP rate limit", &format!("{} {} dropped so far (> {:.0} pkt/s or {:.0} MB/s)", pa(addr), d, pps, mbs));
            }
            return;
        }
        let op: i16 = if n > 0 { data[0] as i16 } else { -1 };
        bump_map(&mut self.udp_stats, (addr, op), &mut self.stats_over);
        if n >= 5 && op == 0x03 {
            // keepalive: pong locally (04 + the client's seq: the game-server check needs the 04) + relay to the other keepalive sockets
            self.direct.push(([4, data[1], data[2], data[3], data[4]], 5, addr));
            if self.seen_once(Seen::Addr(addr, 3), 2) {
                self.log.log("UDP", &format!("{} 03-keepalive {}B {}", pa(addr), n, hex(data, 16)));
            }
            self.relay_table(Table::Ka, data, addr, now);
        } else if n >= 6 && op == 0x00 {
            // HELLO [00][u32 sid][u8 slot]
            let sid = u32::from_le_bytes([data[1], data[2], data[3], data[4]]);
            let slot = data[5];
            if !self.known_sid(sid) {
                self.counters.bump("unknown-sid");
                return;
            }
            let cur = self.slots.get(sid, slot);
            let first = cur.map(|c| c.0) != Some(addr);
            if first && cur.is_none() {
                self.relay_room(now);
            }
            self.slots.set(sid, slot, addr, now);
            self.direct.push(([1, 0, 0, 0, 0], 1, addr)); // handshake ack -> the client's flag 0x180189961 = 1
            if first {
                self.log.log("RELAY-HELLO", &format!("{} sid={:08x} slot={}", pa(addr), sid, slot));
                self.log.evt("relay-hello", &format!("{:08x} slot {} {}", sid, slot, pa(addr)));
            }
        } else if n >= 7 && op == 0x02 {
            // DATA [02][u32 sid][u8 src][u8 dst][payload]
            let sid = u32::from_le_bytes([data[1], data[2], data[3], data[4]]);
            let (src, dst) = (data[5], data[6]);
            if !self.known_sid(sid) {
                self.counters.bump("unknown-sid");
                return;
            }
            let cur = self.slots.get(sid, src);
            if let Some((ca, ts)) = cur {
                if ca != addr && now - ts < self.cfg.rebind_s && ca.ip() != addr.ip() {
                    // another host claims a live slot: not rebound by DATA (a restarted client sends HELLO first)
                    let c = self.counters.bump("hijack-refused");
                    if matches!(c, 1 | 10 | 100 | 1000) {
                        self.log.log("RELAY slot claim refused", &format!("{} sid={:08x} slot={} bound to {} (#{})", pa(addr), sid, src, pa(ca), c));
                    }
                    return;
                }
            }
            if cur.is_none() {
                self.relay_room(now);
            }
            self.slots.set(sid, src, addr, now);
            bump_map(&mut self.relay_stats, (sid, src, dst), &mut self.stats_over);
            if n > 13 && &data[7..11] == b"T2RO" {
                bump_map(&mut self.relay_types, (src, dst, data[13], n), &mut self.stats_over);
            }
            let mut targets = Vec::new();
            if dst == 0xFF {
                self.slots.others(sid, src, &mut targets);
            } else if let Some((t, _)) = self.slots.get(sid, dst) {
                targets.push(t);
            }
            if targets.is_empty() {
                self.counters.bump("no-target");
            }
            for &t in &targets {
                self.emit(data, t, now);
            }
            if self.seen_once(Seen::Relay(sid, src, dst), 3) {
                let nt = if targets.is_empty() { "no-target" } else { "" };
                self.log.log("RELAY-DATA", &format!("{} sid={:08x} {}->{} {}B {} {}", pa(addr), sid, src, dst, n, nt, hex(data, 24)));
            }
        } else {
            // unknown: relay to the other gameplay sockets
            if self.seen_once(Seen::Addr(addr, op), 5) {
                self.log.log("GAMEPLAY", &format!("{} op=0x{:02x} {}B {}", pa(addr), data.first().copied().unwrap_or(0), n, hex(data, 24)));
            }
            if n > 0 {
                self.relay_table(Table::Gp, data, addr, now);
            } else {
                self.counters.bump("malformed");
            }
        }
    }

    fn known_sid(&self, sid: u32) -> bool {
        !self.cfg.strict || self.strict_sids.contains(&sid)
    }

    fn relay_table(&mut self, which: Table, data: &[u8], src: SocketAddr, now: f64) {
        let table = match which {
            Table::Ka => &mut self.ka,
            Table::Gp => &mut self.gp,
        };
        if !table.contains_key(&src) && table.len() >= TABLE_MAX {
            // one packet goes to EVERY other entry: a source-port spray made that O(table)
            table.retain(|_, ts| now - *ts <= STALE_S);
            while table.len() >= TABLE_MAX {
                let k = *table.iter().min_by(|a, b| a.1.partial_cmp(b.1).unwrap_or(std::cmp::Ordering::Equal)).map(|e| e.0).expect("entry");
                table.remove(&k);
            }
        }
        table.insert(src, now);
        let mut targets = Vec::new();
        table.retain(|a, ts| {
            if now - *ts > STALE_S {
                false
            } else {
                if *a != src {
                    targets.push(*a);
                }
                true
            }
        });
        for t in targets {
            self.emit(data, t, now);
        }
    }

    fn emit(&mut self, data: &[u8], to: SocketAddr, now: f64) {
        self.totals.pk_out += 1;
        bump_map(&mut self.pk_out, to, &mut self.stats_over);
        if let Some(sim) = self.sim.as_mut() {
            if now - sim.off_at > 1.0 {
                let was = sim.off;
                sim.off = sim.off_path.as_ref().map(|p| p.exists()).unwrap_or(false);
                sim.off_at = now;
                if was != sim.off {
                    let line = if sim.off {
                        "OFF (sim-off file present)".to_string()
                    } else {
                        format!("ON again: lag {:.0} ms + jitter {:.0} ms, loss {}%", sim.lag_ms, sim.jitter_ms, sim.loss_pct)
                    };
                    self.log.log("SIM", &line);
                }
            }
            let sim = self.sim.as_mut().expect("sim");
            if !sim.off {
                if sim.unit() * 100.0 < sim.loss_pct {
                    return;
                }
                let due = now + (sim.lag_ms + sim.unit() * sim.jitter_ms) / 1000.0;
                sim.seq += 1;
                let seq = sim.seq;
                sim.q.push(Delayed { due, seq, data: data.to_vec(), to });
                return;
            }
        }
        self.fwd.push(to);
    }

    /// Delayed (sim) packets due by `now`, in due order.
    pub fn sim_due(&mut self, now: f64) -> Vec<(Vec<u8>, SocketAddr)> {
        let mut out = Vec::new();
        if let Some(sim) = self.sim.as_mut() {
            while sim.q.peek().map(|d| d.due <= now).unwrap_or(false) {
                let d = sim.q.pop().expect("due");
                out.push((d.data, d.to));
            }
        }
        out
    }

    /// main.rs: a relayed send failed (the Python counts it, the other targets still get theirs).
    pub fn send_failed(&mut self) {
        self.counters.bump("send-failed");
    }

    /// main.rs: a pong / ack send failed. The Python raised there: UDP-ERR (first 20) + malformed.
    pub fn direct_failed(&mut self, e: &std::io::Error, addr: SocketAddr) {
        self.udp_errs += 1;
        self.counters.bump("malformed");
        if self.udp_errs <= 20 {
            self.log.log("UDP-ERR", &format!("handling {:?} {}", e.to_string(), pa(addr)));
        }
    }

    /// main.rs: a panic was caught while handling a datagram.
    pub fn panicked(&mut self, addr: SocketAddr) {
        self.totals.panics += 1;
        self.udp_errs += 1;
        self.counters.bump("malformed");
        if self.udp_errs <= 20 {
            self.log.log("UDP-ERR", &format!("handling panic {}", pa(addr)));
        }
    }

    fn relay_room(&mut self, now: f64) {
        // A HELLO / DATA with any sid creates a slot (strict mode is off): at RELAY_MAX the idle ones go first, then the oldest quarter
        if self.slots.len() < RELAY_MAX {
            return;
        }
        self.slots.retain(|_, _, ts| now - ts <= 120.0);
        if self.slots.len() >= RELAY_MAX {
            let old: HashSet<(u32, u8)> = self.slots.oldest(RELAY_MAX / 4).into_iter().collect();
            self.slots.retain(|s, sl, _| !old.contains(&(s, sl)));
            self.counters.bump("relay-evicted");
        }
    }

    pub fn prune(&mut self, now: f64) {
        if now - self.last_prune < 60.0 {
            return;
        }
        self.last_prune = now;
        let idle = self.cfg.idle_s;
        self.slots.retain(|_, _, ts| now - ts <= idle); // slots of finished matches (every packet refreshes its slot)
        self.buckets.retain(|_, b| now - b.t <= 120.0);
        if self.seen.len() > 2000 {
            self.seen.clear();
        }
    }

    /// UDP-HEALTH: the numbers since the last call, then reset.
    pub fn health_line(&mut self) -> String {
        let n: u64 = self.sizes.iter().sum();
        let hist: Vec<String> = SIZE_BINS.iter().zip(self.sizes.iter()).filter(|(_, &c)| c > 0).map(|(k, c)| format!("{}:{}", k, c)).collect();
        let fmt = |v: Vec<(SocketAddr, u64)>| v.iter().map(|(a, c)| format!("{}:{}:{}", a.ip(), a.port(), c)).collect::<Vec<_>>().join(", ");
        let (ti, to) = (fmt(top(&self.pk_in, 6)), fmt(top(&self.pk_out, 6)));
        let line = format!(
            "in {} pkts | sizes {} | slowest handle {:.2} ms | in/peer {} | out/peer {} | {}",
            n,
            if hist.is_empty() { "-".to_string() } else { hist.join(" ") },
            self.max_handle_ms,
            if ti.is_empty() { "-" } else { &ti },
            if to.is_empty() { "-" } else { &to },
            self.sock_stats
        );
        self.sizes = [0; 6];
        self.pk_in.clear();
        self.pk_out.clear();
        self.max_handle_ms = 0.0;
        line
    }

    /// The daemon's status-tick lines for the UDP side (every 10 s): UDP-HEALTH, UDP-DROPS, UDP-STATS, RELAY-STATS, RELAY-TYPES,
    /// plus RELAY-STATUS (table sizes; new).
    pub fn status(&mut self) {
        if !self.pk_in.is_empty() || self.sizes.iter().any(|&c| c > 0) {
            let l = self.health_line();
            self.log.log("UDP-HEALTH", &l);
        }
        if !self.counters.is_empty() {
            let l = self.counters.repr();
            self.log.log("UDP-DROPS", &l);
            self.counters.clear();
        }
        fn more(total: usize) -> String {
            if total > STATS_LINES {
                format!(" | ... +{} more", total - STATS_LINES)
            } else {
                String::new()
            }
        }
        if !self.udp_stats.is_empty() {
            let t = top(&self.udp_stats, STATS_LINES);
            let s: Vec<String> = t.iter().map(|((a, op), c)| format!("{}:{} op0x{:02x}:{}", a.ip(), a.port(), op, c)).collect();
            let l = s.join(" | ") + &more(self.udp_stats.len());
            self.log.log("UDP-STATS", &l);
            self.udp_stats.clear();
        }
        if !self.relay_stats.is_empty() {
            let t = top(&self.relay_stats, STATS_LINES);
            let s: Vec<String> = t.iter().map(|((sid, a, b), c)| format!("{:08x} {}->{}:{}", sid, a, b, c)).collect();
            let l = s.join(" | ") + &more(self.relay_stats.len());
            self.log.log("RELAY-STATS", &l);
            self.relay_stats.clear();
        }
        if !self.relay_types.is_empty() {
            let t = top(&self.relay_types, STATS_LINES);
            let s: Vec<String> = t.iter().map(|((a, b, ty, n), c)| format!("{}->{} t{:02x} {}B:{}", a, b, ty, n, c)).collect();
            let l = s.join(" | ") + &more(self.relay_types.len());
            self.log.log("RELAY-TYPES", &l);
            self.relay_types.clear();
        }
        let over = std::mem::take(&mut self.stats_over);
        let sim = self.sim.as_ref().map(|s| format!(", sim queue {}", s.queued())).unwrap_or_default();
        let l = format!(
            "slots {} in {} sids, keepalive {}, gameplay {}, buckets {}, totals in {} out {}, panics {}{}{}",
            self.slots.len(),
            self.slots.sids(),
            self.ka.len(),
            self.gp.len(),
            self.buckets.len(),
            self.totals.pk_in,
            self.totals.pk_out,
            self.totals.panics,
            if over > 0 { format!(", {} counter entries over the cap", over) } else { String::new() },
            sim
        );
        self.log.log("RELAY-STATUS", &l);
    }
}
