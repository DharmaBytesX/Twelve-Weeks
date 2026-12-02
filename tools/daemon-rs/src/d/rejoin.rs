//! Back into a running match: the spot of a player who lost its connection (or whose game closed) is held for T2R_HOLD_S seconds, its game asks for
//! it on the MP menu (op 0x9A, the RECONNECT? page) and goes back into its own slot; a player's running totals are kept here while it plays
//! (the [0xB5] block of op 0xE3) and given back to a game that came back into the same match.
//!
//! Lock order: HOLDS / KEEP / GO are leaves. They are read with MM.lock held (jip_pick); nothing here takes MM.lock while it holds one of them.
use super::*;
use crate::clock;
use parking_lot::Mutex;
use std::collections::{HashMap, HashSet};
use std::sync::LazyLock;

pub const OP_REJOIN: u8 = 0x9A;
pub const OP_REJOIN_REPLY: u8 = 0x9B;
/// seconds a lost player's slot is kept, from the moment its connection was lost (0 = off: no hold, no RECONNECT?)
pub static HOLD_S: LazyLock<f64> = LazyLock::new(|| crate::env_parse("T2R_HOLD_S", 90.0));
/// a leave op (0x02) alone may be a button press or a lost match connection: the slot waits this long for the game's own word (op 0x9A flag 1)
pub static HOLD_ASK_S: LazyLock<f64> = LazyLock::new(|| crate::env_parse("T2R_HOLD_ASK_S", 12.0));
/// no reconnect into a match with less time left than this
pub static REJOIN_MIN_LEFT: LazyLock<f64> = LazyLock::new(|| crate::env_parse("T2R_REJOIN_MIN_LEFT", 45.0));
/// RECONNECT pressed: the search page and the join have this much longer than the hold
const GO_EXTRA_S: f64 = 15.0;
/// a leave op of a game that sends its totals: a player left alone waits this long for that game's word (0x9A flag 1)
const SOLO_S: f64 = 5.0;
/// the longest kept totals block
pub const KEEP_MAX: usize = 230;

#[derive(Debug, Clone)]
pub struct Hold {
    pub mid: String,
    pub until: f64,
    pub nonce: u32,
    /// the connection was lost for sure (false: only a leave op so far)
    pub sure: bool,
    /// not sure: a player left alone in the match waits until then (0 = not at all)
    pub solo: f64,
}
/// token -> its held slot
pub static HOLDS: LazyLock<Mutex<HashMap<String, Hold>>> = LazyLock::new(|| Mutex::new(HashMap::new()));
/// token -> (match id, totals block, time)
pub static REJOIN_KEEP: LazyLock<Mutex<HashMap<String, (String, Vec<u8>, f64)>>> = LazyLock::new(|| Mutex::new(HashMap::new()));
/// token -> time of its last totals poll (op 0xE3 of a game in a match)
pub static LAST_POLL: LazyLock<Mutex<HashMap<String, f64>>> = LazyLock::new(|| Mutex::new(HashMap::new()));
/// token -> (match id, time of its last clan report)
pub static CLAN_REP_T: LazyLock<Mutex<HashMap<String, (String, f64)>>> = LazyLock::new(|| Mutex::new(HashMap::new()));
/// token -> (match id, until, its search page is up): RECONNECT was pressed
pub static REJOIN_GO: LazyLock<Mutex<HashMap<String, (String, f64, bool)>>> = LazyLock::new(|| Mutex::new(HashMap::new()));

fn new_nonce() -> u32 {
    (crate::rnd::random("rejoin") * 4294967295.0) as u32 | 1
}

fn f0(x: f64) -> String {
    crate::py::fixed(x, 0)
}

/// the slot of `token` in `mid` is held
pub fn rejoin_held(token: &str, mid: &str) -> bool {
    HOLDS.lock().get(token).is_some_and(|h| h.mid == mid && h.until > clock::now())
}

/// slots of `pl` (left ones) held for a player other than `token`
pub fn rejoin_held_slots(mid: &str, pl: &[String], dep: &HashSet<String>, token: &str) -> Vec<usize> {
    let h = HOLDS.lock();
    if h.is_empty() {
        return Vec::new();
    }
    let now = clock::now();
    pl.iter().enumerate().filter(|(_, t)| t.as_str() != token && dep.contains(*t) && h.get(*t).is_some_and(|x| x.mid == mid && x.until > now)).map(|(i, _)| i).collect()
}

/// somebody's connection was lost for sure and its slot in `mid` is still held: the match waits (no 'everyone else left' end, no auto balance)
pub fn rejoin_waiting(mid: &str) -> bool {
    let h = HOLDS.lock();
    if h.is_empty() {
        return false;
    }
    let now = clock::now();
    h.values().any(|h| h.sure && h.mid == mid && h.until > now)
}

/// the end for a player left alone waits: a spot is held, or a leave op may still turn out to be a lost connection
pub fn rejoin_waiting_solo(mid: &str) -> bool {
    let now = clock::now();
    rejoin_waiting(mid) || HOLDS.lock().values().any(|h| !h.sure && h.mid == mid && h.solo > now)
}

/// The clan day of a held player resolves after the hold (a return within it makes one day of both halves).
fn push_clan_due(token: &str, until: f64) {
    if let Some(t) = CLAN_DUE.lock().get_mut(token) {
        *t = t.max(until + 5.0);
    }
}

/// the earliest time a clan report of (token, mid) may resolve
pub fn rejoin_clan_due(token: &str, mid: &str, due: f64) -> f64 {
    match HOLDS.lock().get(token) {
        Some(h) if h.sure && h.mid == mid => due.max(h.until + 5.0),
        _ => due,
    }
}

/// leave_running_match: `token` is out of `mid` (its others play on).
pub fn rejoin_note_leave(token: &str, mid: &str, why: &str, lost_at: Option<f64>, was_host: bool) {
    REJOIN_GO.lock().remove(token);
    if *HOLD_S <= 0.0 || !*JIP {
        return;
    }
    let sure = why.starts_with("session lost") || why.starts_with("timed out");
    if was_host || (!sure && !why.starts_with("left (0x02)")) {
        let old = HOLDS.lock().remove(token); // (removed by the server, moved, searching again ...: no way back by RECONNECT)
        if let Some(h) = old.filter(|h| h.mid != mid) {
            rejoin_over(&h.mid);
        }
        return;
    }
    {
        let g = MM.lock.lock();
        if !g.started.contains(mid) || g.ended.contains(mid) || !g.launched.contains(mid) || g.move_team.contains_key(token) {
            return;
        }
    }
    let now = clock::now();
    let until = if sure { lost_at.unwrap_or(now) + *HOLD_S } else { now + *HOLD_ASK_S };
    if until <= now {
        return;
    }
    let solo = if !sure && REJOIN_KEEP.lock().get(token).is_some_and(|k| k.0 == mid) { now + SOLO_S } else { 0.0 };
    let old = HOLDS.lock().insert(token.to_string(), Hold { mid: mid.to_string(), until, nonce: new_nonce(), sure, solo });
    if let Some(h) = old.filter(|h| h.mid != mid) {
        rejoin_over(&h.mid);
    }
    if sure {
        push_clan_due(token, until);
        dlog!("REJOIN hold", tag(token), "match", mid, format!("- its slot is kept for {} s ({})", f0(until - now), why));
        evt!("hold", mid, tag(token), format!("connection lost: its slot is kept for {} s", f0(until - now)));
    }
}

/// What the RECONNECT? page shows of the held match, None = it can not be joined any more.
pub fn rejoin_offer(token: &str, h: &Hold) -> Option<Vec<u8>> {
    let now = clock::now();
    if h.until <= now {
        return None;
    }
    let (pl, ck, lv, slot) = {
        let g = MM.lock.lock();
        if !g.started.contains(&h.mid) || g.ended.contains(&h.mid) {
            return None;
        }
        let pl = g.matches.get(&h.mid)?.clone();
        let slot = pl.iter().position(|t| t == token)?;
        (pl, g.clock.get(&h.mid).copied(), g.lives.get(&h.mid).copied(), slot)
    };
    let mut clock_s: u16 = 0xFFFF;
    if let Some(c) = ck {
        let left = c.0 - (now - c.3);
        if c.2 || (c.1 > 0.0 && left < *REJOIN_MIN_LEFT) {
            return None;
        }
        if c.1 > 0.0 {
            clock_s = left.clamp(0.0, 65000.0) as u16;
        }
    }
    let map = match_map_get(&key_of(&pl)).unwrap_or(0).clamp(0, 255) as u8;
    let int = INT.has_match(&h.mid);
    let lv = lv.map(|l| (l.0, l.1)).unwrap_or((255, 255));
    let (st, pr) = if int { INT.stage_progress(&h.mid).unwrap_or(([0, 0], [0, 0])) } else { ([0, 0], [0, 0]) };
    let b = |v: i64| v.clamp(0, 255) as u8;
    let ds = |s: f64| ((s * 10.0).clamp(0.0, 65000.0) as u16).to_le_bytes(); // tenths of a second
    let mut out = vec![1u8];
    out.extend_from_slice(&h.nonce.to_le_bytes());
    out.extend_from_slice(&ds(h.until - now));
    out.extend_from_slice(&ds(*HOLD_S));
    out.push(map);
    out.push(int as u8);
    out.extend_from_slice(&clock_s.to_le_bytes());
    out.extend_from_slice(&[b(lv.0), b(lv.1), b(pr[0]), b(pr[1]), b(st[0]), b(st[1]), b(INT.need), team_in(&h.mid, slot as i64, Some(token)).clamp(0, 1) as u8]);
    Some(out)
}

/// The player stays out: it counts as its own leave.
fn declined(token: &str, h: &Hold, how: &str) {
    let key = (token.to_string(), h.mid.clone());
    if MM.in_match(token) || CLAN_DONE.lock().get(token).is_some_and(|m| *m == h.mid) {
        return; // (in a match again / its day is booked already)
    }
    CLAN_EXCUSED.lock().remove(&key);
    CLAN_EXCUSE_WHY.lock().remove(&key);
    if !CLAN_ENDED.lock().contains_key(&h.mid) {
        CLAN_QUITTERS.lock().insert(key);
    }
    if let Some(d) = CLAN_DUE.lock().get_mut(token) {
        *d = d.min(clock::now() + 3.0); // (its day no longer waits for a return)
    }
    dlog!("REJOIN declined", tag(token), "match", h.mid, how, "- counts as its own leave");
    evt!("hold-declined", h.mid, tag(token), how);
}

/// Op 0x9A [token 64][sub][flags][u32 nonce] -> 0x9B.
/// Replies: [0] nothing is held, [1] + the offer, [2][ok] to sub 1 / 2, [3] in a match (sub 0 with flag 4).
/// sub 0 query (flags 1: our match connection was lost, 2: the game was just started, 4: the page is up, only an update), 1 RECONNECT,
/// 2 LEAVE MATCH (flags 1: the time ran out).
pub fn rejoin_op(pl: &[u8], ip: &str) -> Option<Vec<u8>> {
    if pl.len() < 66 {
        return None;
    }
    let t = latin1(&pl[0..64]);
    if !is_token(&t) {
        return None;
    }
    let (sub, flags) = (pl[64], pl[65]);
    let nonce = if pl.len() >= 70 { u32::from_le_bytes([pl[66], pl[67], pl[68], pl[69]]) } else { 0 };
    let none = || Some(msg(OP_REJOIN_REPLY, &[0]));
    let ans = |ok: bool| Some(msg(OP_REJOIN_REPLY, &[2, ok as u8]));
    if *HOLD_S <= 0.0 || !*JIP {
        return none();
    }
    PRES.touch_known(&t);
    if sub == 0 && flags & 3 != 0 && flags & 4 == 0 {
        // its game is on the menu while the match still lists it (its socket is inside the re-attach window, or the restarted game was taken for one)
        if let Some(mid) = MM.mid_of(&t) {
            let (playing, t0) = {
                let g = MM.lock.lock();
                let p = g.started.contains(&mid) && !g.ended.contains(&mid) && !g.joining.contains_key(&t) && !g.departed.get(&mid).is_some_and(|d| d.contains(&t));
                (p, g.started_t.get(&mid).copied().unwrap_or(0.0))
            };
            let start = JIP_STARTED.lock().get(&t).filter(|j| j.0 == mid).map(|j| j.1).unwrap_or(t0);
            // (a token alone takes nobody out of a match: the address of its session, or its game has been silent)
            let own = SESSIONS.conn(&t).is_some_and(|c| ip_of(&c.addr) == ip);
            let silent = !LAST_POLL.lock().get(&t).is_some_and(|p| clock::now() - p < 8.0);
            if playing && clock::now() - start > 10.0 && (own || silent) {
                LOADED.lock().remove(&t);
                leave_running_match(&t, "session lost (its game is on the menu)");
            }
        }
        let mut sure = None;
        {
            let mut hs = HOLDS.lock();
            if let Some(h) = hs.get_mut(&t) {
                if !h.sure && h.until > clock::now() {
                    h.sure = true;
                    h.until = clock::now() + *HOLD_S;
                    sure = Some(h.clone());
                }
            }
        }
        if let Some(h) = sure {
            push_clan_due(&t, h.until);
            dlog!("REJOIN hold", tag(&t), "match", h.mid, format!("- its game lost the match connection, its slot is kept for {} s", f0(*HOLD_S)));
            evt!("hold", h.mid, tag(&t), format!("match connection lost: its slot is kept for {} s", f0(*HOLD_S)));
        }
    }
    if sub == 0 && flags & 4 != 0 && MM.in_match(&t) {
        return Some(msg(OP_REJOIN_REPLY, &[3])); // it is in (or on its way into) a match: its search page waits for the start
    }
    let h = HOLDS.lock().get(&t).cloned();
    match sub {
        0 => match h.filter(|h| h.sure).and_then(|h| rejoin_offer(&t, &h)) {
            Some(b) => Some(msg(OP_REJOIN_REPLY, &b)),
            None => none(),
        },
        1 => {
            let Some(h) = h.filter(|h| h.sure && h.nonce == nonce && rejoin_offer(&t, h).is_some()) else { return ans(false) };
            let until = h.until + GO_EXTRA_S; // (pressed in the last second: the search page still has to come up)
            REJOIN_GO.lock().insert(t.clone(), (h.mid.clone(), until, false));
            if let Some(x) = HOLDS.lock().get_mut(&t) {
                x.until = until;
            }
            push_clan_due(&t, until);
            dlog!("REJOIN go", tag(&t), "match", h.mid, format!("RECONNECT with {} s left", f0(h.until - clock::now())));
            ans(true)
        }
        2 => {
            REJOIN_GO.lock().remove(&t);
            if let Some(h) = h.filter(|h| h.nonce == nonce) {
                HOLDS.lock().remove(&t);
                declined(&t, &h, if flags & 1 != 0 { "the time ran out" } else { "LEAVE MATCH" });
                rejoin_over(&h.mid);
            }
            ans(true)
        }
        _ => None,
    }
}

/// MATCHMAKE: the search of a player who pressed RECONNECT goes into its own match, never into the queue.
pub fn rejoin_search(token: &str) -> bool {
    {
        let mut g = REJOIN_GO.lock();
        let Some(x) = g.get_mut(token) else { return false };
        if x.1 <= clock::now() {
            g.remove(token);
            return false;
        }
        x.2 = true;
    }
    rejoin_try(token);
    true
}

/// the search page was left (0x02) before the match started
pub fn rejoin_cancel(token: &str) {
    let up = REJOIN_GO.lock().get(token).is_some_and(|x| x.2); // (a leave op from before the search page is no cancel)
    if up && REJOIN_GO.lock().remove(token).is_some() {
        dlog!("REJOIN cancelled", tag(token), "(left the search page)");
    }
}

/// It plays on: a closed window / a lost connection is no leave any more, and its next clan report is the second half of one day.
pub fn back_in(token: &str, mid: &str) {
    let key = (token.to_string(), mid.to_string());
    CLAN_QUITTERS.lock().remove(&key);
    CLAN_CLOSE_DROPS.lock().remove(&key);
    CLAN_EXCUSED.lock().remove(&key);
    CLAN_EXCUSE_WHY.lock().remove(&key);
    CLAN_REJOINED.lock().entry(key).or_insert_with(clock::now);
}

fn rejoin_try(token: &str) -> bool {
    let Some((mid, _, true)) = REJOIN_GO.lock().get(token).cloned() else { return false };
    if MM.in_match(token) {
        REJOIN_GO.lock().remove(token);
        return false;
    }
    if SESSIONS.conn(token).is_none() {
        return false;
    }
    let mut why: Vec<String> = Vec::new();
    let Some((mid, slot, players, _)) = MM.jip_join_x(token, &mut why, 1, Some(&mid), None, Some(*REJOIN_MIN_LEFT), true) else {
        let w = why.join("; ");
        let wk: String = w.chars().filter(|c| !c.is_ascii_digit()).collect();
        let mut lw = JIP_LAST_WHY.lock();
        if lw.get(token) != Some(&wk) {
            lw.insert(token.to_string(), wk);
            drop(lw);
            dlog!("REJOIN", tag(token), "not yet:", w);
        }
        return false;
    };
    REJOIN_GO.lock().remove(token);
    HOLDS.lock().remove(token);
    JIP_LAST_WHY.lock().remove(token);
    back_in(token, &mid);
    dlog!("REJOIN", tag(token), "back into match", mid, "slot", slot);
    evt!("rejoin", mid, tag(token), "slot", slot);
    if DED.is_dedicated(&players) {
        dedicated_join(&players, token); // the match server learns the player before its hello can arrive
    }
    jip_start(token, &mid, slot, &players);
    true
}

/// A hold of `mid` is over: the match that waited for it ends for a player left alone (leave_running_match held that back).
fn rejoin_over(mid: &str) {
    if rejoin_waiting_solo(mid) {
        return;
    }
    let ph = "f0".repeat(30);
    let rest: Vec<String> = {
        let g = MM.lock.lock();
        if g.ended.contains(mid) || !g.started.contains(mid) || g.joining.values().any(|(m, _)| m == mid) || g.move_team.values().any(|m| m.0 == mid) {
            return;
        }
        let Some(pl) = g.matches.get(mid) else { return };
        let dep = g.departed.get(mid).cloned().unwrap_or_default();
        pl.iter().filter(|t| !dep.contains(*t) && !t.starts_with(&ph)).cloned().collect()
    };
    if rest.len() == 1 {
        abort_award(mid, &rest, None, "everyone else left (a held spot ran out)");
    }
}

/// matchmaker_loop, once a second.
pub fn rejoin_tick() {
    let now = clock::now();
    let ready: Vec<String> = {
        let mut g = REJOIN_GO.lock();
        g.retain(|_, v| v.1 > now);
        g.iter().filter(|(_, v)| v.2).map(|(t, _)| t.clone()).collect()
    };
    for t in &ready {
        rejoin_try(t);
    }
    let over: Vec<(String, Hold)> = {
        let mut h = HOLDS.lock();
        let dead: Vec<String> = h.iter().filter(|(_, x)| x.until <= now).map(|(t, _)| t.clone()).collect();
        dead.into_iter().filter_map(|t| h.remove(&t).map(|x| (t, x))).collect()
    };
    for (t, h) in &over {
        if h.sure {
            dlog!("REJOIN hold over", tag(t), "match", h.mid, "- its slot is free");
            evt!("hold-over", h.mid, tag(t), "not back in time: its slot is free");
            rejoin_over(&h.mid);
        }
    }
    // only a leave op, and its game said nothing: a player left alone waits no longer
    let left: Vec<String> = {
        let mut h = HOLDS.lock();
        h.values_mut()
            .filter(|x| !x.sure && x.solo > 0.0 && x.solo <= now)
            .map(|x| {
                x.solo = 0.0;
                x.mid.clone()
            })
            .collect()
    };
    for m in &left {
        rejoin_over(m);
    }
    // back in a match by another way (its own search): the hold is over, and so is the wait of the match it left
    let held: Vec<String> = HOLDS.lock().keys().cloned().collect();
    for t in held.into_iter().filter(|t| MM.in_match(t)) {
        let h = HOLDS.lock().remove(&t);
        REJOIN_GO.lock().remove(&t);
        if let Some(h) = h.filter(|h| MM.mid_of(&t).as_deref() != Some(h.mid.as_str())) {
            rejoin_over(&h.mid);
        }
    }
    LAST_POLL.lock().retain(|_, t| now - *t < 60.0);
    CLAN_REP_T.lock().retain(|_, r| now - r.1 < 7200.0);
    // kept totals: gone with their match
    let mids: Vec<(String, String)> = REJOIN_KEEP.lock().iter().map(|(t, k)| (t.clone(), k.0.clone())).collect();
    if !mids.is_empty() {
        let gone: Vec<String> = {
            let g = MM.lock.lock();
            mids.into_iter().filter(|(_, m)| !g.matches.contains_key(m) || g.ended.contains(m)).map(|(t, _)| t).collect()
        };
        if !gone.is_empty() {
            let mut k = REJOIN_KEEP.lock();
            for t in gone {
                k.remove(&t);
            }
        }
    }
}

/// The [0xB5][n][n bytes] block at the end of an op 0xE3 request: the player's totals now (n = 0: it only reads the block of the reply).
pub fn keep_take(token: &str, mid: Option<&str>, blk: &[u8]) -> bool {
    if blk.len() < 2 || blk[0] != 0xB5 {
        return false;
    }
    let n = blk[1] as usize;
    if n > 0 {
        LAST_POLL.lock().insert(token.to_string(), clock::now());
    }
    if n > 0 && n <= KEEP_MAX && blk.len() >= 2 + n {
        if let Some(m) = mid {
            REJOIN_KEEP.lock().insert(token.to_string(), (m.to_string(), blk[2..2 + n].to_vec(), clock::now()));
        }
    }
    true
}

/// a clan report of the match came after its last totals: that half is told already
fn half_told(token: &str, mid: &str, kept_at: f64) -> bool {
    CLAN_REP_T.lock().get(token).is_some_and(|r| r.0 == mid && r.1 >= kept_at)
}

/// The block of the reply to a game that is back in the match it left, and one more byte: 1 = the clan report of these totals is here already.
pub fn keep_give(token: &str, mid: Option<&str>) -> Vec<u8> {
    match (REJOIN_KEEP.lock().get(token), mid) {
        (Some(k), Some(m)) if k.0 == m => {
            let mut v = vec![0xB5, k.1.len() as u8];
            v.extend_from_slice(&k.1);
            v.push(half_told(token, m, k.2) as u8);
            v
        }
        _ => Vec::new(),
    }
}
