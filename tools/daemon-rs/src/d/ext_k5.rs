// TEMPORARY: removed at integration. Stubs of the items of OTHER chunks that the K5 (batch) chunk calls, with the signatures it expects
// (K2 clan glue, K6 loop, KP private hooks). Their bodies are deterministic stand-ins that the K5 selftest (k5_selftest.rs) drives; verify/py/k5_harness.py
// patches the same behaviour into daemon.py.
#![allow(dead_code, unused_variables)]
use super::*;
use crate::py;
use parking_lot::Mutex;
use std::collections::{HashMap, HashSet};
use std::sync::atomic::{AtomicBool, Ordering};
use std::sync::LazyLock;

/// What the selftest scripts into the stand-ins (tokens / addresses the private hooks answer for).
#[derive(Default)]
pub struct StubWorld {
    pub banned: HashSet<String>,
    pub banned_ips: HashSet<String>,
    pub install: HashSet<String>,
    pub loss_hold: HashSet<String>,
    pub ac_ip: HashSet<String>,
}
pub static STUBS: LazyLock<Mutex<StubWorld>> = LazyLock::new(|| Mutex::new(StubWorld::default()));

/// one log line per call of a stand-in whose Python original has side effects outside this chunk
pub static STUB_LOG: AtomicBool = AtomicBool::new(false);
pub fn stub_note(name: &str, args: String) {
    if !STUB_LOG.load(Ordering::Relaxed) {
        return;
    }
    dlog!("STUB", name, args);
}

fn raw_list(v: &[String]) -> String {
    py::list_str(v)
}

// ---- K2 clan glue: the real ops (src/d/clan.rs, clan_ops.rs) unless the K5 selftest switches on its stand-ins (verify/py/k5_harness.py patches the same
// stand-ins into daemon.py). batch.rs imports these names explicitly, so they shadow the glob of the real ones.
pub static K5_FAKE_K2: AtomicBool = AtomicBool::new(false);
pub mod k2 {
    use super::*;
    fn fake() -> bool {
        K5_FAKE_K2.load(Ordering::Relaxed)
    }
    fn tagged(op_tag: u8, op: u8, pl: &[u8]) -> Option<Vec<u8>> {
        if pl.len() % 5 == 0 {
            return None;
        }
        let mut v = vec![op_tag, op];
        v.extend_from_slice(crate::util::sl(pl, 0, 6));
        Some(v)
    }
    pub fn clan_match_started(players: &[String], mid: &str) {
        if fake() {
            return stub_note("clan_match_started", format!("{} {}", raw_list(players), mid));
        }
        crate::d::clan::clan_match_started(players, mid)
    }
    pub fn names_op(op: u8, pl: &[u8]) -> db::DbResult<Option<Vec<u8>>> {
        if fake() {
            return Ok(tagged(b'N', op, pl));
        }
        crate::d::clan_ops::names_op(op, pl)
    }
    pub fn clan_op(op: u8, pl: &[u8]) -> db::DbResult<Option<Vec<u8>>> {
        if fake() {
            return Ok(tagged(b'C', op, pl));
        }
        crate::d::clan_ops::clan_op(op, pl)
    }
    pub fn meta_op(op: u8, pl: &[u8]) -> db::DbResult<Option<Vec<u8>>> {
        if fake() {
            return Ok(tagged(b'M', op, pl));
        }
        crate::d::clan_ops::meta_op(op, pl)
    }
    pub fn rank_table_op(pl: &[u8]) -> db::DbResult<Option<Vec<u8>>> {
        if fake() {
            return Ok(tagged(b'R', 0xBF, pl));
        }
        crate::d::clan_ops::rank_table_op(pl)
    }
    pub fn feed_op(pl: &[u8]) -> Option<Vec<u8>> {
        if fake() {
            return tagged(b'F', 0xB4, pl);
        }
        crate::d::clan_ops::feed_op(pl)
    }
    pub fn clan13_op(pl: &[u8]) -> Option<Vec<u8>> {
        if fake() {
            return tagged(b'B', 0xB6, pl);
        }
        crate::d::clan_ops::clan13_op(pl)
    }
    pub fn ach_report_op(pl: &[u8]) -> Option<Vec<u8>> {
        if fake() {
            return tagged(b'A', 0xA9, pl);
        }
        crate::d::clan::ach_report_op(pl)
    }
    pub fn ach_live_op(pl: &[u8]) -> Option<Vec<u8>> {
        if fake() {
            return tagged(b'A', 0xAB, pl);
        }
        crate::d::clan::ach_live_op(pl)
    }
    pub fn ach_read_op(pl: &[u8]) -> Option<Vec<u8>> {
        if fake() {
            return tagged(b'A', 0xAA, pl);
        }
        crate::d::clan::ach_read_op(pl)
    }
    pub fn leaderboard_table(top: usize) -> db::DbResult<Vec<u8>> {
        if fake() {
            return Ok(vec![b'L', b'B', top as u8]);
        }
        crate::d::clan_ops::leaderboard_table(top)
    }
    /// `clan_ingame.stats_roster(c, mid, mapname, rows, winner)`: rows = (token, name, team, left)
    pub fn clan_ingame_stats_roster(c: &rusqlite::Connection, mid: &str, mapname: &str, rows: &[(String, String, i64, bool)], winner: i64) -> rusqlite::Result<()> {
        if fake() {
            let r: Vec<String> = rows.iter().map(|(t, n, tm, l)| format!("({}, {}, {}, {})", crate::pyfmt::str_repr(t), crate::pyfmt::str_repr(n), tm, py::b(*l))).collect();
            stub_note("stats_roster", format!("{} {} [{}] {}", mid, crate::pyfmt::str_repr(mapname), r.join(", "), winner));
            return Ok(());
        }
        crate::clan::clan_ingame::stats_roster(c, mid, mapname, rows, winner)
    }
}

// ---- KP private hooks: crate::private (private/ in the private build, src/privstub.rs in the public one). The K5 selftest swaps in the stand-ins of
// verify/py/k5_harness.py (it patches the module globals, so every caller gets them); K5_FAKE_K2 switches both.
fn fake_kp() -> bool {
    K5_FAKE_K2.load(Ordering::Relaxed)
}
/// `is_banned(token, name=None, ip=None)` (daemon.py:1262)
// T2R_ALLOW_FILE = a file of
// player names, one per line (case and surrounding spaces ignored). When set, a player whose name is not in it counts as banned.
// The file is read on every check, so an edit applies without a restart; an unreadable file lets nobody in.
fn allow_listed(token: &str, name: Option<&str>) -> Option<bool> {
    let f = std::env::var("T2R_ALLOW_FILE").ok().filter(|s| !s.is_empty())?;
    let txt = std::fs::read_to_string(&f).unwrap_or_default();
    let norm = |s: &str| s.trim().to_lowercase();
    let want: HashSet<String> = txt.lines().map(norm).filter(|s| !s.is_empty() && !s.starts_with('#')).collect();
    Some(want.contains(&norm(&tag(token))) || name.is_some_and(|n| want.contains(&norm(n))))
}
pub fn is_banned(token: &str, name: Option<&str>, ip: Option<&str>) -> bool {
    if allow_listed(token, name) == Some(false) {
        return true;
    }
    if fake_kp() {
        let w = STUBS.lock();
        return w.banned.contains(token) || ip.is_some_and(|i| w.banned_ips.contains(i));
    }
    crate::private::is_banned(token, name, ip)
}
/// `is_banned` with the ban key that matched (for the BAN-KICK log line)
pub fn ban_key(token: &str, name: Option<&str>, ip: Option<&str>) -> Option<String> {
    if allow_listed(token, name) == Some(false) {
        return Some("not on the T2R_ALLOW_FILE list".to_string());
    }
    if fake_kp() {
        let w = STUBS.lock();
        if w.banned.contains(token) {
            return Some("token".to_string());
        }
        return ip.filter(|i| w.banned_ips.contains(*i)).map(|i| format!("ip {}", i));
    }
    crate::private::ban_key(token, name, ip)
}
/// `ip_banned(ip)` (daemon.py:1246): the bans.txt entry (as text) that covers the address, else None
pub fn ip_banned(ip: &str) -> Option<String> {
    if fake_kp() {
        return if STUBS.lock().banned_ips.contains(ip) { Some("10.0.0.0/8".to_string()) } else { None };
    }
    crate::private::ip_banned(ip)
}
/// `ident_note(token, steamid=0, hwids=(), ip=None)` (daemon.py:1165)
pub fn ident_note(token: &str, steamid: u64, ip: Option<&str>) -> Option<String> {
    if fake_kp() {
        stub_note("ident_note", format!("{} {} {}", token, steamid, ip.unwrap_or("None")));
        return None;
    }
    crate::private::ident_note(token, steamid, ip)
}
/// `ident_pid(token, steamid=0)` (daemon.py:1237)
pub fn ident_pid(token: &str) -> Option<String> {
    if fake_kp() {
        return if STUBS.lock().banned.contains(token) { Some(format!("PID-{}", py::cut(token, 4))) } else { None };
    }
    crate::private::ident_pid(token)
}
/// `install_refusal(token, ip, wait_s=0.0)` (daemon.py:3025); boot = the boot-handshake call (wait_s = attest.WAIT_S)
pub fn install_refusal(token: &str, ip: Option<&str>, boot: bool) -> Option<(String, Vec<u8>)> {
    if fake_kp() {
        return if STUBS.lock().install.contains(token) { Some((format!("stub install{}", if boot { " boot" } else { "" }), b"IR".to_vec())) } else { None };
    }
    crate::private::install_refusal(token, ip, boot)
}
/// `hwid_op(pl, ip)` (daemon.py:1115): the reply
pub fn hwid_op(pl: &[u8], ip: Option<&str>) -> Vec<u8> {
    if fake_kp() {
        let mut v = b"HW".to_vec();
        v.extend_from_slice(crate::util::sl(pl, 0, 2));
        v.extend_from_slice(ip.unwrap_or("").as_bytes());
        return v;
    }
    crate::private::hwid_op(pl, ip)
}
/// `acscan is not None` (daemon.py:151): the K5 stand-ins have no acscan (k5_harness sets `d.acscan = None`)
pub fn acscan_on() -> bool {
    !fake_kp() && crate::private::ACSCAN
}
/// `acscan_op(pl, addr)` (daemon.py:3325): the reply
pub fn acscan_op(pl: &[u8], addr: &Addr) -> Vec<u8> {
    crate::private::acscan_op(pl, addr)
}
/// `attest_op(pl, addr)` (daemon.py:3059): the reply
pub fn attest_op(pl: &[u8], addr: &Addr) -> Vec<u8> {
    if fake_kp() {
        let mut v = b"AT".to_vec();
        v.extend_from_slice(crate::util::sl(pl, 0, 2));
        v.extend_from_slice(ip_of(addr).as_bytes());
        return v;
    }
    crate::private::attest_op(pl, addr)
}
/// the four anti-cheat ops (0xCC / 0xCE / 0xD4 / 0xD6): the reply, None = nothing
pub fn ac_op(op: u8, pl: &[u8]) -> Option<Vec<u8>> {
    if fake_kp() {
        return if pl.len() % 2 == 0 { None } else { Some(vec![b'A', b'C', op, pl[0]]) };
    }
    crate::private::ac_op(op, pl)
}
/// `AC.note_ip(token, ip)` of the login (daemon.py:8890): Some((kind, weight, evidence)) = a shared token
pub fn ac_note_login_ip(token: &str, ip: &str) -> Option<(i64, f64, String)> {
    if fake_kp() {
        return if STUBS.lock().ac_ip.contains(token) { Some((7, 0.5, "stub evidence".to_string())) } else { None };
    }
    crate::private::ac_note_login_ip(token, ip)
}
/// `ac_server_event(token, mid, kind, w, evidence)` (daemon.py:2111)
pub fn ac_server_event(token: &str, mid: impl MidArg, kind: i64, w: f64, evidence: &str) {
    if fake_kp() {
        return stub_note("ac_server_event", format!("{} {} {} {} {}", token, mid.mid().unwrap_or("None"), kind, py::f(w), evidence));
    }
    crate::private::ac_server_event(token, mid, kind, w, evidence)
}
