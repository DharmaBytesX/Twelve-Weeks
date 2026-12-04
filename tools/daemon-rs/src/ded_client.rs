//! dedicated.py: the daemon's client of the dedicated match servers (matchd): region links, region pick, capability + ping reports, the per-match
//! flag, the control commands. No daemon state in here (the daemon's side is d/dedicated.rs), so the verify/ded_test crate builds it on its own.
//! Python names kept; `// py:` lines give the file and name of the Python (srv202-1126: dedicated.py, daemon.py).
//!
//! T2R_DEDICATED (default 0 = off): `enabled()` is false then and every dedicated branch of the daemon is its off branch. With a region
//! configured and the switch on, a match can be formed as a dedicated one (per-match flag, `DED.assign`); the preference store
//! (op 0xC4) runs in both cases.
use crate::c_util::Now;
use crate::dlog;
use crate::{clock, py};
use parking_lot::Mutex;
use serde_json::{json, Map, Value};
use std::collections::{BTreeMap, HashMap, HashSet};
use std::io::{ErrorKind, Read, Write};
use std::net::{TcpStream, ToSocketAddrs};
use std::sync::atomic::{AtomicBool, AtomicI64, Ordering};
use std::sync::{Arc, LazyLock};
use std::time::Duration;

// py: dedicated.py:30 MAX_PLAYERS (every seat is a player: the server takes no seat; 8 on the 8-slot winmm, 9 on the 9-slot one)
pub static MAX_PLAYERS: LazyLock<i64> = LazyLock::new(|| crate::env_parse("T2R_ENGINE_SLOTS", 8i64));
pub const OP_CAPS: u8 = 0xC4;
pub const OP_CAPS_REPLY: u8 = 0xC5;
pub const CAP_DEDICATED: u8 = 1;
// py: dedicated.py:36 CAPS_FRESH_S, HEALTH_PING_S, HEALTH_DEAD_S, RESYNC_S
pub const CAPS_FRESH_S: f64 = 180.0;
pub const HEALTH_PING_S: f64 = 2.0;
pub const HEALTH_DEAD_S: f64 = 7.0;
/// an unchanged match is sent again this often
pub const RESYNC_S: f64 = 30.0;

/// py: dedicated.py:31 lock_on (T2R_REGION_LOCK=0: every preference is ignored)
pub static REGION_LOCK_ON: LazyLock<bool> = LazyLock::new(|| crate::env_str("T2R_REGION_LOCK", "1") != "0");

/// T2R_DEDICATED_ONLY (default ON): while dedicated servers are enabled, a match no region can host is not formed; its players stay
/// in the queue. No player-hosted match is ever formed. T2R_DEDICATED_ONLY=0 brings back the player-hosted fallback (it was the default
/// while far regions had no match server).
pub static DED_ONLY: LazyLock<bool> = LazyLock::new(|| crate::env_str("T2R_DEDICATED_ONLY", "1") == "1");

/// py: dedicated.py:45 region_area: area (EU / NA / APAC / None) of a T2R_REGIONS name: fra / eu / ams / lon = EU, nyc / sfo / tor / na / us = NA,
/// sgp / sin / apac / tyo / syd = APAC (the Singapore box).
/// South American boxes (sao / gru / scl / eze / lim / bog) count as NA: the region preference offers only NA / EU / APAC, so a
/// South American player locks to NA, and an area-less box would only ever host lobbies where every player is ANY.
pub fn region_area(name: &str) -> Option<&'static str> {
    let n = name.to_lowercase();
    if ["fra", "eu", "ams", "lon"].iter().any(|k| n.contains(k)) {
        return Some("EU");
    }
    if ["nyc", "sfo", "tor", "na", "us", "sao", "gru", "scl", "eze", "lim", "bog"].iter().any(|k| n.contains(k)) {
        return Some("NA");
    }
    if ["sgp", "sin", "apac", "tyo", "syd"].iter().any(|k| n.contains(k)) {
        return Some("APAC");
    }
    None
}

// py: dedicated.py:53 region_collision
pub fn region_collision(ip: &str, udp: i64) -> Option<String> {
    let pub_ip = crate::env_str("T2R_PUB_IP", "209.25.141.16");
    let pub_udp = crate::env_parse("T2R_PUB_UDP_PORT", 15389i64);
    if ip == pub_ip && udp == pub_udp {
        return Some(format!("equals the daemon's own P2P relay endpoint {}:{}", pub_ip, pub_udp));
    }
    if ip == "127.0.0.1" && crate::env_str("T2R_DED_ALLOW_LOOPBACK", "") != "1" {
        return Some("is 127.0.0.1, the endpoint of a Steam helper".to_string());
    }
    None
}

// py: dedicated.py:62 parse_regions: name=ip:udp port:control port[@control host]
pub fn parse_regions(spec: &str) -> Vec<Region> {
    let mut out = Vec::new();
    for part in spec.split(',') {
        let part = py::strip(part);
        if part.is_empty() || !part.contains('=') {
            continue;
        }
        let (name, addr) = part.split_once('=').unwrap_or((part, ""));
        let (addr, ctl_host) = match addr.split_once('@') {
            Some((a, h)) => (a, h),
            None => (addr, ""),
        };
        let bits: Vec<&str> = addr.split(':').collect();
        let ip = bits[0].to_string();
        let udp = if bits.len() > 1 { bits[1].trim().parse::<i64>().unwrap_or(7001) } else { 7001 };
        let ctl = if bits.len() > 2 { bits[2].trim().parse::<i64>().unwrap_or(7003) } else { 7003 };
        let ch = py::strip(ctl_host);
        out.push(Region::new(py::strip(name), &ip, udp, ctl, if ch.is_empty() { None } else { Some(ch.to_string()) }));
    }
    out
}

/// py: dedicated.py:78 Region (one matchd: its game endpoint, its control link)
pub struct Region {
    pub name: String,
    pub ip: String,
    pub udp: i64,
    pub ctl: i64,
    /// the control link's host (default: the game ip)
    pub ctl_host: String,
    sock: Mutex<Option<TcpStream>>,
    pub last_pong: Mutex<f64>,
    pub rtt_ms: Mutex<Option<f64>>,
}

impl Region {
    pub fn new(name: &str, ip: &str, udp: i64, ctl: i64, ctl_host: Option<String>) -> Region {
        Region {
            name: name.to_string(),
            ip: ip.to_string(),
            udp,
            ctl,
            ctl_host: ctl_host.unwrap_or_else(|| ip.to_string()),
            sock: Mutex::new(None),
            last_pong: Mutex::new(0.0),
            rtt_ms: Mutex::new(None),
        }
    }

    // py: dedicated.py:93 healthy
    pub fn healthy(&self) -> bool {
        clock::now() - *self.last_pong.lock() < HEALTH_DEAD_S
    }

    /// (tests) mark the link as answered just now / `age` seconds ago
    pub fn set_pong_age(&self, age: f64) {
        *self.last_pong.lock() = clock::now() - age;
    }

    // py: dedicated.py:96 send: one JSON line; False when there is no link (or the write failed: the link is dropped and comes back)
    pub fn send(&self, obj: &Value) -> bool {
        let mut g = self.sock.lock();
        let Some(s) = g.as_mut() else { return false };
        let mut line = obj.to_string();
        line.push('\n');
        match s.write_all(line.as_bytes()) {
            Ok(()) => true,
            Err(_) => {
                *g = None;
                false
            }
        }
    }

    /// (tests) is a control link registered
    pub fn linked(&self) -> bool {
        self.sock.lock().is_some()
    }
}

/// the link thread of one region. py: dedicated.py:108 Region.run: connect, auth, read events, ping every 2 s; reconnect after a loss.
fn run_link(d: Arc<Dedicated>, r: Arc<Region>) {
    let secret = d.secret.clone();
    while !d.stop.load(Ordering::SeqCst) {
        let res = link_once(&d, &r, &secret);
        if let Err(e) = res {
            dlog!("DEDICATED link", r.name, "down:", crate::pyfmt::os_error_repr(&e));
        }
        if let Some(s) = r.sock.lock().take() {
            let _ = s.shutdown(std::net::Shutdown::Both);
        }
        for _ in 0..30 {
            if d.stop.load(Ordering::SeqCst) {
                return;
            }
            std::thread::sleep(Duration::from_millis(100));
        }
    }
}

fn link_once(d: &Arc<Dedicated>, r: &Arc<Region>, secret: &str) -> std::io::Result<()> {
    let addr = (r.ctl_host.as_str(), r.ctl as u16)
        .to_socket_addrs()?
        .next()
        .ok_or_else(|| std::io::Error::new(ErrorKind::NotFound, "no address"))?;
    let mut s = TcpStream::connect_timeout(&addr, Duration::from_secs(5))?;
    s.set_read_timeout(Some(Duration::from_secs(1)))?;
    s.set_write_timeout(Some(Duration::from_secs(1)))?;
    let _ = s.set_nodelay(true);
    let mut auth = json!({ "auth": secret }).to_string();
    auth.push('\n');
    s.write_all(auth.as_bytes())?;
    *r.sock.lock() = Some(s.try_clone()?);
    dlog!("DEDICATED link up", r.name, format!("{}:{}", r.ip, r.ctl));
    // (a matchd that restarted lost its matches: every match of this region is created again by the next 1 s sync, not after RESYNC_S)
    d.relink(r);
    let up_at = clock::now();
    let mut buf: Vec<u8> = Vec::new();
    let mut last_ping = 0.0f64;
    let mut chunk = vec![0u8; 65536];
    while !d.stop.load(Ordering::SeqCst) {
        let now = clock::now();
        // a half-open link (box gone, no FIN / RST): writes still succeed into the socket buffer, so a missing pong is the only sign
        let lp = *r.last_pong.lock();
        if now - lp.max(up_at) > HEALTH_DEAD_S * 2.0 {
            return Err(std::io::Error::new(ErrorKind::TimedOut, format!("no pong for {:.0} s", now - lp.max(up_at))));
        }
        if now - last_ping >= HEALTH_PING_S {
            last_ping = now;
            if !r.send(&json!({ "op": "ping", "t": now })) {
                break;
            }
        }
        match s.read(&mut chunk) {
            Ok(0) => break,
            Ok(n) => buf.extend_from_slice(&chunk[..n]),
            Err(e) if matches!(e.kind(), ErrorKind::WouldBlock | ErrorKind::TimedOut) => continue,
            Err(e) => return Err(e),
        }
        while let Some(p) = buf.iter().position(|b| *b == b'\n') {
            let line: Vec<u8> = buf.drain(..=p).collect();
            let Ok(ev) = serde_json::from_slice::<Value>(&line) else { continue };
            if ev.get("ev").and_then(|v| v.as_str()) == Some("pong") {
                let now = clock::now();
                *r.last_pong.lock() = now;
                if let Some(t) = ev.get("t").and_then(|v| v.as_f64()) {
                    *r.rtt_ms.lock() = Some((now - t) * 1000.0);
                }
            } else {
                d.event(r, &ev);
            }
        }
    }
    Ok(())
}

type ResultHook = Arc<dyn Fn(u32, i64, &Value) + Send + Sync>;
type ClosedHook = Arc<dyn Fn(u32, Option<&str>) + Send + Sync>;

#[derive(Default)]
struct St {
    /// sids of the dedicated matches (the per-match flag; survives a restart through export / adopt)
    flagged: HashSet<u32>,
    /// token -> (flags, {region index: ms}, at)
    caps: HashMap<String, (u8, HashMap<usize, u16>, f64)>,
    /// sid -> region name
    by_sid: HashMap<u32, String>,
    /// sid -> (last create payload, time) sent
    sent: HashMap<u32, (String, f64)>,
    /// sid -> generation of the match formed under it (a new one per assign)
    gen: HashMap<u32, u32>,
    ended: HashSet<u32>,
    /// sid -> (last intstate payload, time) sent to its matchd
    int_sent: HashMap<u32, (String, f64)>,
}

/// py: dedicated.py:154 Dedicated
pub struct Dedicated {
    pub mode: AtomicI64,
    pub regions: Vec<Arc<Region>>,
    secret: String,
    clock: Now,
    /// set by the daemon: players list -> session id (match_sid)
    pub sid_of: fn(&[String]) -> u32,
    /// set by the daemon: the token whose REGION PREFERENCE counts for this player (the party leader; itself when not in a party)
    lead_of: Mutex<Option<Arc<dyn Fn(&str) -> String + Send + Sync>>>,
    /// token -> region preference byte (1 NA / 2 EU) from its last op 0xC4; kept with T2R_DEDICATED=0 too
    pub prefs: Mutex<HashMap<String, u8>>,
    st: Mutex<St>,
    on_result: Mutex<Option<ResultHook>>,
    on_closed: Mutex<Option<ClosedHook>>,
    pub stop: AtomicBool,
}

impl Dedicated {
    /// py: dedicated.py:155 __init__ (a region that collides with the daemon's own relay endpoint is refused with a log line)
    pub fn new(mode: i64, regions: Vec<Region>, secret: String, clock: Now, sid_of: fn(&[String]) -> u32) -> Dedicated {
        let mut ok = Vec::new();
        for r in regions {
            match region_collision(&r.ip, r.udp) {
                Some(why) => dlog!("DEDICATED region", r.name, format!("{}:{}", r.ip, r.udp), "REFUSED:", why),
                None => ok.push(Arc::new(r)),
            }
        }
        Dedicated {
            mode: AtomicI64::new(mode),
            regions: ok,
            secret,
            clock,
            sid_of,
            prefs: Mutex::new(HashMap::new()),
            lead_of: Mutex::new(None),
            st: Mutex::new(St::default()),
            on_result: Mutex::new(None),
            on_closed: Mutex::new(None),
            stop: AtomicBool::new(false),
        }
    }

    pub fn set_hooks(&self, res: ResultHook, closed: ClosedHook) {
        *self.on_result.lock() = Some(res);
        *self.on_closed.lock() = Some(closed);
    }

    /// the party leader's preference counts for every member: `f` maps a token to its party leader (itself outside a party)
    pub fn set_lead_of(&self, f: Arc<dyn Fn(&str) -> String + Send + Sync>) {
        *self.lead_of.lock() = Some(f);
    }

    pub fn mode(&self) -> i64 {
        self.mode.load(Ordering::SeqCst)
    }

    /// py: dedicated.py:186 enabled
    pub fn enabled(&self) -> bool {
        matches!(self.mode(), 1 | 2) && !self.regions.is_empty()
    }

    /// py: dedicated.py:189 start_links
    pub fn start_links(self: &Arc<Self>) {
        if !self.enabled() {
            return;
        }
        if self.secret.is_empty() {
            dlog!("DEDICATED off: T2R_MATCHD_SECRET is not set");
            self.mode.store(0, Ordering::SeqCst);
            return;
        }
        for r in &self.regions {
            let (d, r2) = (self.clone(), r.clone());
            let _ = std::thread::Builder::new().name(format!("matchd-{}", r.name)).stack_size(1 << 20).spawn(move || run_link(d, r2));
        }
        let regs: Vec<String> = self.regions.iter().map(|r| format!("{}={}:{}", r.name, r.ip, r.udp)).collect();
        dlog!("DEDICATED mode", self.mode(), "regions", regs.join(", "));
    }

    /// (tests) stop the link threads
    pub fn stop_links(&self) {
        self.stop.store(true, Ordering::SeqCst);
    }

    fn now(&self) -> f64 {
        (self.clock)()
    }

    // ---------------------------------------------------------------- client reports (op 0xC4)
    /// py: dedicated.py:201 caps_report: payload after the token: [flags][n][n x (region, u16 ms)][pref]. Returns the 0xC5 reply payload. The
    /// trailing preference byte is new (old clients send none = ANY); a short or odd frame never fails. Switched off (no region): only the
    /// preference is kept and the reply is the region list, so the capability record can never switch a dedicated match on.
    pub fn caps_report(&self, token: &str, payload: &[u8]) -> Vec<u8> {
        let n = if payload.len() >= 2 { payload[1] as usize } else { 0 };
        let pref = if payload.len() > 2 + 3 * n { payload[2 + 3 * n] } else { 0 };
        {
            let mut p = self.prefs.lock();
            if p.len() > 20000 {
                p.clear();
            }
            if (1..=3).contains(&pref) {
                p.insert(token.to_string(), pref);
            } else {
                p.remove(token); // ANY is not stored: an empty map lets matchmaking skip every lock check
            }
        }
        if !self.enabled() {
            return self.region_list();
        }
        if payload.len() >= 2 {
            let flags = payload[0];
            let mut pings: HashMap<usize, u16> = HashMap::new();
            for i in 0..n {
                let o = 2 + 3 * i;
                if o + 3 > payload.len() {
                    break;
                }
                let (ri, ms) = (payload[o] as usize, u16::from_le_bytes([payload[o + 1], payload[o + 2]]));
                if ri < self.regions.len() && ms != 0xFFFF {
                    pings.insert(ri, ms);
                }
            }
            let at = self.now();
            self.st.lock().caps.insert(token.to_string(), (flags, pings, at));
        }
        self.region_list()
    }

    /// `DED.caps[token]` (tests)
    pub fn caps_of(&self, token: &str) -> Option<(u8, HashMap<usize, u16>)> {
        self.st.lock().caps.get(token).map(|c| (c.0, c.1.clone()))
    }

    // py: dedicated.py:230 pref_of: the area (EU / NA / APAC) the player is locked to, or None (ANY, no report, or T2R_REGION_LOCK=0).
    // A party member takes the leader's preference, so a party is always locked to one area or to none.
    pub fn pref_of(&self, token: &str) -> Option<&'static str> {
        if !*REGION_LOCK_ON {
            return None;
        }
        let f = self.lead_of.lock().clone();
        let who = f.map(|f| f(token)).unwrap_or_else(|| token.to_string());
        match self.prefs.lock().get(&who).copied().unwrap_or(0) {
            1 => Some("NA"),
            2 => Some("EU"),
            3 => Some("APAC"),
            _ => None,
        }
    }

    /// `DED.prefs` truthiness
    pub fn has_prefs(&self) -> bool {
        !self.prefs.lock().is_empty()
    }

    // py: dedicated.py:236 region_ok: may a match server of `region` host these players: every locked player needs a region of its area
    // (a region of unknown area only hosts players who are all ANY)
    pub fn region_ok(&self, region: &Region, players: &[String]) -> bool {
        let need: HashSet<&'static str> = players.iter().filter_map(|t| self.pref_of(t)).collect();
        if need.is_empty() {
            return true;
        }
        match region_area(&region.name) {
            Some(a) => need.len() == 1 && need.contains(a),
            None => false,
        }
    }

    // py: dedicated.py:243 region_list
    pub fn region_list(&self) -> Vec<u8> {
        let mut out = vec![self.regions.len() as u8];
        for r in &self.regions {
            let ip = r.ip.as_bytes();
            out.push(ip.len() as u8);
            out.extend_from_slice(ip);
            out.extend_from_slice(&(r.udp as u16).to_le_bytes());
        }
        out
    }

    // ---------------------------------------------------------------- match formation
    // py: dedicated.py:251 pick_region: lowest worst-player RTT among the healthy regions (unknown pings ignored)
    pub fn pick_region(&self, players: &[String]) -> Option<Arc<Region>> {
        let now = self.now();
        let caps: Vec<Option<(u8, HashMap<usize, u16>, f64)>> = {
            let g = self.st.lock();
            players.iter().map(|t| g.caps.get(t).cloned()).collect()
        };
        let mut best: Option<(Arc<Region>, u32)> = None;
        for (i, r) in self.regions.iter().enumerate() {
            if !r.healthy() || !self.region_ok(r, players) {
                continue;
            }
            let known: Vec<u32> = caps.iter().flatten().filter(|c| now - c.2 < CAPS_FRESH_S).filter_map(|c| c.1.get(&i).map(|v| *v as u32)).collect();
            let cost = known.into_iter().max().unwrap_or(0);
            if best.as_ref().is_none_or(|b| cost < b.1) {
                best = Some((r.clone(), cost));
            }
        }
        best.map(|b| b.0)
    }

    // py: dedicated.py:266 wants: Region for a dedicated match of these players, or None (player host as before)
    pub fn wants(&self, players: &[String]) -> Option<Arc<Region>> {
        if !self.enabled() || players.is_empty() || players.len() as i64 > *MAX_PLAYERS {
            return None;
        }
        if self.mode() == 1 {
            let now = self.now();
            let g = self.st.lock();
            if !players.iter().all(|t| g.caps.get(t).is_some_and(|c| c.0 & CAP_DEDICATED != 0 && now - c.2 < CAPS_FRESH_S)) {
                return None;
            }
        }
        self.pick_region(players)
    }

    // ---------------------------------------------------------------- lobby cap + ping gate (RTT to the region, never peer-pair pings)
    // py: dedicated.py:278 region_up: True when a dedicated match can be formed right now
    pub fn region_up(&self) -> bool {
        self.enabled() && self.regions.iter().any(|r| r.healthy())
    }

    /// a healthy match server region of `area` (EU / NA / APAC) is up
    pub fn area_up(&self, area: &str) -> bool {
        self.enabled() && self.regions.iter().any(|r| r.healthy() && region_area(&r.name) == Some(area))
    }

    // py: dedicated.py:282 caps_ok: mode 1 needs every player's ext to have reported the capability lately; mode 2 (test) takes everybody
    pub fn caps_ok(&self, tokens: &[String]) -> bool {
        if self.mode() != 1 {
            return true;
        }
        let now = self.now();
        let g = self.st.lock();
        tokens.iter().all(|t| g.caps.get(t).is_some_and(|c| c.0 & CAP_DEDICATED != 0 && now - c.2 < CAPS_FRESH_S))
    }

    /// dedicated servers are enabled and no player-hosted match is formed (T2R_DEDICATED_ONLY)
    pub fn only(&self) -> bool {
        self.enabled() && *DED_ONLY
    }

    /// the `tokens` a dedicated match cannot take in mode 1 (no fresh capability report), each with its party mates among `tokens`
    pub fn caps_missing(&self, tokens: &[String], units_fn: Option<&dyn Fn(&str) -> Vec<String>>) -> Vec<String> {
        let mut out: HashSet<String> = tokens.iter().filter(|t| !self.caps_ok(std::slice::from_ref(*t))).cloned().collect();
        if let Some(uf) = units_fn {
            for t in out.clone() {
                out.extend(uf(&t).into_iter().filter(|m| tokens.contains(m)));
            }
        }
        tokens.iter().filter(|t| out.contains(*t)).cloned().collect()
    }

    // py: dedicated.py:290 lobby_cap: seats of a lobby holding `tokens`: MAX_PLAYERS while a dedicated match can form from all of them, else `normal`
    pub fn lobby_cap(&self, tokens: &[String], normal: i64, limit_ms: Option<i64>, units_fn: Option<&dyn Fn(&str) -> Vec<String>>) -> i64 {
        if !self.region_up() || tokens.is_empty() {
            return normal;
        }
        match self.plan(tokens, limit_ms, units_fn) {
            Some(p) if p.2.is_empty() => normal.min(*MAX_PLAYERS),
            _ => normal,
        }
    }

    // py: dedicated.py:299 rtt: fresh RTT (ms) of `token` to `region` from its op 0xC4 report, or None (unknown / stale / no answer)
    pub fn rtt(&self, token: &str, region: &Arc<Region>) -> Option<i64> {
        let i = self.regions.iter().position(|r| Arc::ptr_eq(r, region))?;
        let g = self.st.lock();
        let c = g.caps.get(token)?;
        if self.now() - c.2 >= CAPS_FRESH_S {
            return None;
        }
        c.1.get(&i).map(|v| *v as i64)
    }

    /// py: dedicated.py:310 plan: the dedicated plan of `tokens`: (region, kept, dropped) or None (-> player-hosted match as before: switched off,
    /// no healthy region, a player without the capability in mode 1, or no healthy region with anybody within `limit_ms`). Per healthy region the
    /// tokens whose RTT to it is over the limit are dropped (a party with one such member drops whole); unknown RTTs pass. The region keeping the
    /// most players wins, then the lowest worst RTT, then the first listed. limit_ms None / <= 0 = no ping limit.
    /// (pre-mortem item 1): in mode 1 an UNKNOWN RTT to a region is dropped like one over the limit (the ext got no UDP answer from that
    /// matchd: a blocked port would leave the player outside the match). Mode 2 (test) keeps players without a report.
    pub fn plan(&self, tokens: &[String], limit_ms: Option<i64>, units_fn: Option<&dyn Fn(&str) -> Vec<String>>) -> Option<(Arc<Region>, Vec<String>, Vec<String>)> {
        if !self.enabled() || tokens.is_empty() || !self.caps_ok(tokens) {
            return None;
        }
        let mut best: Option<((i64, i64, usize), Arc<Region>, Vec<String>, Vec<String>)> = None;
        for (i, r) in self.regions.iter().enumerate() {
            if !r.healthy() || !self.region_ok(r, tokens) {
                continue; // (a locked player: only a server region of its area)
            }
            let lim = limit_ms.filter(|l| *l > 0);
            let strict = self.mode() == 1;
            let mut over: HashSet<String> = tokens
                .iter()
                .filter(|t| match self.rtt(t, r) {
                    Some(ms) => lim.is_some_and(|l| ms > l),
                    None => strict,
                })
                .cloned()
                .collect();
            {
                if !over.is_empty() {
                    if let Some(uf) = units_fn {
                        for t in over.clone() {
                            over.extend(uf(&t).into_iter().filter(|m| tokens.contains(m)));
                        }
                    }
                }
            }
            let kept: Vec<String> = tokens.iter().filter(|t| !over.contains(*t)).cloned().collect();
            if kept.is_empty() {
                continue;
            }
            let cost = kept.iter().filter_map(|t| self.rtt(t, r)).max().unwrap_or(0);
            let key = (-(kept.len() as i64), cost, i);
            if best.as_ref().is_none_or(|b| key < b.0) {
                best = Some((key, r.clone(), kept, tokens.iter().filter(|t| over.contains(*t)).cloned().collect()));
            }
        }
        best.map(|b| (b.1, b.2, b.3))
    }

    /// (pre-mortem item 3): may `token` join the running dedicated match `sid` in progress: the capability (mode 1) and a known RTT to the
    /// match's region (the ping limit itself is dedicated_rtt_block). Err = why not.
    pub fn jip_ok(&self, token: &str, sid: u32) -> Result<(), &'static str> {
        if !self.caps_ok(&[token.to_string()]) {
            return Err("no fresh dedicated capability report from its game (older build or t2r-no-dedicated.txt)");
        }
        let Some(r) = self.region_of(sid) else { return Err("the match's region is not configured") };
        if self.mode() == 1 && self.rtt(token, &r).is_none() {
            return Err("no UDP answer from the match server region in its last report");
        }
        Ok(())
    }

    /// (pre-mortem item 2): the link of `region` came (back) up: forget what was sent there, so the 1 s dedicated_loop sends every match
    /// of that region again at once (a restarted matchd holds none; for one that kept them the create is an unchanged update).
    pub fn relink(&self, region: &Region) {
        let mut g = self.st.lock();
        let sids: Vec<u32> = g.by_sid.iter().filter(|(_, n)| **n == region.name).map(|(s, _)| *s).collect();
        for s in &sids {
            g.sent.remove(s);
            g.int_sent.remove(s);
        }
        drop(g);
        if !sids.is_empty() {
            dlog!("DEDICATED", region.name, "link up:", sids.len(), "match(es) sent again on the next sync");
        }
    }

    /// py: dedicated.py:341 export: {"region", "gen"} of a live dedicated match for the daemon's live state (None for a match that is not
    /// dedicated). The flag is saved even when its region is not known any more (region null).
    pub fn export(&self, sid: u32) -> Option<Value> {
        let g = self.st.lock();
        if !g.flagged.contains(&sid) {
            return None;
        }
        Some(json!({ "region": g.by_sid.get(&sid), "gen": g.gen.get(&sid) }))
    }

    /// py: dedicated.py:350 adopt: a dedicated match re-adopted after a daemon restart: the flag, its region and its SAME generation (a new one
    /// would make the matchd drop the running match as 'a new match under that sid'); nothing is sent until the next sync, which is an update
    /// of the match it still holds. Returns the Region, or None when the region is not configured any more (the match is flagged all the same).
    pub fn adopt(&self, sid: u32, region_name: Option<&str>, gen: Option<i64>) -> Option<Arc<Region>> {
        let r = region_name.and_then(|n| self.regions.iter().find(|x| x.name == n).cloned());
        let mut g = self.st.lock();
        g.flagged.insert(sid);
        if let Some(r) = &r {
            g.by_sid.insert(sid, r.name.clone());
        }
        if let Some(gen) = gen {
            g.gen.insert(sid, gen as u32);
        }
        g.sent.remove(&sid);
        g.ended.remove(&sid);
        r
    }

    /// py: dedicated.py:366 assign (a fresh gen per formed match tells matchd it is a new match, not an update of the old one still held there:
    /// the sid is a hash of the player list, so the same lineup queuing again gets the same sid)
    pub fn assign(&self, sid: u32, region: &Arc<Region>) {
        let gen = crate::rnd::randbits("dedicated:assign", 32) as u32;
        let mut g = self.st.lock();
        g.flagged.insert(sid);
        g.by_sid.insert(sid, region.name.clone());
        g.gen.insert(sid, gen);
        g.sent.remove(&sid);
        g.int_sent.remove(&sid);
        g.ended.remove(&sid);
    }

    pub fn gen_of(&self, sid: u32) -> Option<u32> {
        self.st.lock().gen.get(&sid).copied()
    }

    // py: dedicated.py:377 region_of
    pub fn region_of(&self, sid: u32) -> Option<Arc<Region>> {
        let name = self.st.lock().by_sid.get(&sid).cloned()?;
        self.regions.iter().find(|r| r.name == name).cloned()
    }

    // py: dedicated.py:382 is_dedicated: the per-match flag of the match of this player list (looked up by its session id)
    pub fn is_dedicated(&self, players: &[String]) -> bool {
        if players.is_empty() {
            return false;
        }
        {
            if self.st.lock().flagged.is_empty() {
                return false;
            }
        }
        let sid = (self.sid_of)(players);
        self.st.lock().flagged.contains(&sid)
    }

    /// any dedicated match flagged at all (a cheap guard: with T2R_DEDICATED=0 nothing is ever flagged)
    pub fn is_flagged_any(&self) -> bool {
        !self.st.lock().flagged.is_empty()
    }

    pub fn is_flagged(&self, sid: u32) -> bool {
        self.st.lock().flagged.contains(&sid)
    }

    // py: dedicated.py:390 unflag: a match formed under this sid is not dedicated (a lineup that played dedicated before and queues again hashes to the same sid)
    pub fn unflag(&self, sid: u32) {
        let mut g = self.st.lock();
        if g.flagged.is_empty() {
            return;
        }
        g.flagged.remove(&sid);
    }

    // ---------------------------------------------------------------- matchd control
    /// py: dedicated.py:396 sync: create / update the match on its matchd (idempotent; only changes are sent). roster: slot -> (name, team)
    /// `left`: seconds left on the match clock (the players' clock reports) once it runs; sent as "duration", which matchd reads only when it
    /// creates the match (a restarted matchd), never on an update; not part of the change key (it moves every second).
    pub fn sync(&self, sid: u32, roster: &BTreeMap<i64, (String, i64)>, map_idx: i64, spawns: i64, mode: &str, left: Option<f64>) -> bool {
        let Some(r) = self.region_of(sid) else { return false };
        let gen = self.st.lock().gen.get(&sid).copied().unwrap_or(0);
        let mut ro = Map::new();
        for (k, (name, team)) in roster {
            ro.insert(k.to_string(), json!({ "name": name, "team": team }));
        }
        let req = json!({ "op": "create", "sid": sid, "gen": gen, "roster": Value::Object(ro), "map": map_idx, "spawns": spawns, "mode": mode });
        let key = req.to_string();
        let now = self.now();
        let mut req = req;
        if let Some(l) = left.filter(|l| *l > 0.0) {
            req["duration"] = json!(l.round());
        }
        let quiet;
        {
            let g = self.st.lock();
            let last = g.sent.get(&sid);
            if last.is_some_and(|l| l.0 == key && now - l.1 < RESYNC_S) {
                return true;
            }
            quiet = last.is_some_and(|l| l.0 == key); // an unchanged refresh (keeps the matchd's empty-match timer fresh): not logged
        }
        let ok = r.send(&req);
        if ok {
            self.st.lock().sent.insert(sid, (key, now));
            if !quiet {
                let ro: Vec<String> = roster.iter().map(|(k, (n, t))| format!("{}: ({}, {})", k, crate::pyfmt::str_repr(n), t)).collect();
                dlog!("DEDICATED sync", format!("{:08x}", sid), r.name, "map", map_idx, "mode", if mode.is_empty() { "-" } else { mode }, "roster", format!("{{{}}}", ro.join(", ")));
            }
        }
        ok
    }

    /// py: dedicated.py:420 join: join in progress: tell the matchd about the joiner BEFORE its game's Hello can arrive (without it the slot is
    /// outside the roster). True when the command went out; the reply {"ev": "joined"} is checked in event().
    pub fn join(&self, sid: u32, slot: i64, name: &str, team: i64) -> bool {
        let Some(r) = self.region_of(sid) else { return false };
        let ok = r.send(&json!({ "op": "join", "sid": sid, "slot": slot, "name": name, "team": team }));
        if ok {
            dlog!("DEDICATED join", format!("{:08x}", sid), r.name, "slot", slot, name, "team", team);
        }
        ok
    }

    /// py: dedicated.py:431 intstate: interrogation progress for the matchd's time-out decision: sent on every change, and again every RESYNC_S
    pub fn intstate(&self, sid: u32, stages: [i64; 2], progress: [i64; 2], need: i64) -> bool {
        let Some(r) = self.region_of(sid) else { return false };
        let req = json!({ "op": "intstate", "sid": sid, "stages": stages, "progress": progress, "need": need });
        let key = req.to_string();
        let now = self.now();
        {
            let g = self.st.lock();
            if g.int_sent.get(&sid).is_some_and(|l| l.0 == key && now - l.1 < RESYNC_S) {
                return true;
            }
        }
        let ok = r.send(&req);
        if ok {
            self.st.lock().int_sent.insert(sid, (key, now));
        }
        ok
    }

    /// py: dedicated.py:447 end: one end per match (a doubled lockbox win sends nothing the second time)
    pub fn end(&self, sid: u32, winner: i64, why: &str) {
        let r = self.region_of(sid);
        {
            let mut g = self.st.lock();
            if !g.ended.insert(sid) {
                return;
            }
        }
        if let Some(r) = r {
            r.send(&json!({ "op": "end", "sid": sid, "winner": winner, "why": why }));
        }
    }

    // py: dedicated.py:455 forget
    pub fn forget(&self, sid: u32) {
        if let Some(r) = self.region_of(sid) {
            r.send(&json!({ "op": "close", "sid": sid }));
        }
        let mut g = self.st.lock();
        g.flagged.remove(&sid);
        g.by_sid.remove(&sid);
        g.gen.remove(&sid);
        g.sent.remove(&sid);
        g.int_sent.remove(&sid);
        g.ended.remove(&sid);
    }

    /// py: dedicated.py:467 _event: an event line of a region's matchd
    pub fn event(&self, region: &Arc<Region>, ev: &Value) {
        let kind = ev.get("ev").and_then(|v| v.as_str()).unwrap_or("");
        let sid = ev.get("sid").and_then(|v| v.as_i64()).unwrap_or(0) as u32;
        if kind == "result" || kind == "closed" {
            let cur = self.st.lock().gen.get(&sid).copied();
            if let (Some(cur), Some(g)) = (cur, ev.get("gen").and_then(|v| v.as_i64())) {
                if g as u32 != cur {
                    dlog!("DEDICATED", region.name, "ignored", kind, "of an older match under sid", format!("{:08x}", sid));
                    return;
                }
            }
        }
        match kind {
            "result" => {
                let hook = self.on_result.lock().clone();
                if let Some(h) = hook {
                    let winner = ev.get("winner").and_then(|v| v.as_i64()).unwrap_or(-1);
                    // (the matchd's generation rides along as "_gen": a result held for a match not yet re-adopted is booked only under it)
                    let mut info = ev.get("info").cloned().unwrap_or(Value::Null);
                    if let (Some(o), Some(g)) = (info.as_object_mut(), ev.get("gen").and_then(|v| v.as_i64())) {
                        o.insert("_gen".into(), json!(g as u32));
                    }
                    h(sid, winner, &info);
                }
            }
            "closed" => {
                {
                    let mut g = self.st.lock();
                    g.sent.remove(&sid); // a live match is created again by the next sync (daemon dedicated_loop)
                    g.int_sent.remove(&sid);
                }
                let hook = self.on_closed.lock().clone();
                if let Some(h) = hook {
                    h(sid, ev.get("why").and_then(|v| v.as_str()));
                }
            }
            "joined" if !ev.get("ok").and_then(|v| v.as_bool()).unwrap_or(false) => {
                // the matchd does not know the match (restarted) or refused the slot: the next sync creates the match with the full roster
                dlog!("DEDICATED", region.name, "refused the join of slot", ev.get("slot").map(|v| v.to_string()).unwrap_or_else(|| "None".into()), "in", format!("{:08x}", sid));
                self.st.lock().sent.remove(&sid);
            }
            "error" => {
                dlog!("DEDICATED", region.name, "error:", ev.get("why").map(|v| v.as_str().map(|s| s.to_string()).unwrap_or_else(|| v.to_string())).unwrap_or_else(|| "None".into()));
            }
            _ => {}
        }
    }
}


#[cfg(test)]
mod region_area_tests {
    use super::region_area;

    #[test]
    fn areas() {
        assert_eq!(region_area("fra"), Some("EU"));
        assert_eq!(region_area("nyc"), Some("NA"));
        assert_eq!(region_area("sfo"), Some("NA"));
        assert_eq!(region_area("sgp"), Some("APAC"));
        // South American boxes count as NA (the preference has no SA choice)
        assert_eq!(region_area("sao"), Some("NA"));
        assert_eq!(region_area("gru"), Some("NA"));
        assert_eq!(region_area("scl"), Some("NA"));
        assert_eq!(region_area("xyz"), None);
    }
}
