//! The dedicated section of daemon.py: dedicated_sync / join / intstate / result / loop, the dedicated voice table, `DED` itself (the client is
//! ded_client.rs = dedicated.py). Python names kept; `// py:` lines give the file and name of the Python (srv202-1126: dedicated.py, daemon.py).
//!
//! T2R_DEDICATED (default 0 = off): `enabled()` is false then and every dedicated branch of the daemon is its off branch. With a region
//! configured and the switch on, a match can be formed as a dedicated one (per-match flag, `DED.assign`); the preference store
//! (op 0xC4) runs in both cases.
use super::*;
use crate::c_util::sys_now;
use crate::{clock, py};
use parking_lot::Mutex;
use serde_json::Value;
use std::collections::{BTreeMap, HashMap, HashSet};
use std::sync::{Arc, LazyLock};
use std::time::Duration;
pub use crate::ded_client::*;

pub static DED: LazyLock<Arc<Dedicated>> = LazyLock::new(|| {
    let mode = crate::env_str("T2R_DEDICATED", "0").trim().parse::<i64>().unwrap_or(0);
    let d = Dedicated::new(mode, parse_regions(&crate::env_str("T2R_REGIONS", "")), crate::env_str("T2R_MATCHD_SECRET", ""), sys_now(), match_sid);
    d.set_hooks(Arc::new(|sid, w, info| dedicated_result(sid, w, info)), Arc::new(|sid, why| dedicated_closed(sid, why)));
    d.set_lead_of(Arc::new(|t: &str| PARTIES.leader(t).unwrap_or_else(|| t.to_string())));
    Arc::new(d)
});


// ================================================================ daemon.py: the dedicated section

/// py: daemon.py:7909 DED_MODE: sid -> game mode sent to its matchd ("" until GAME-START)
pub static DED_MODE: LazyLock<Mutex<HashMap<u32, String>>> = LazyLock::new(|| Mutex::new(HashMap::new()));

// py: daemon.py:7912 dedicated_players: (mid, players) of the live dedicated match with this session id
pub fn dedicated_players(sid: u32) -> Option<(String, Vec<String>)> {
    let g = MM.lock.lock();
    for (mid, pl) in &g.matches {
        if !pl.is_empty() && match_sid(pl) == sid && DED.is_dedicated(pl) {
            return Some((mid.clone(), pl.clone()));
        }
    }
    None
}

// py: daemon.py:7920 dedicated_sync: create / update the dedicated match on its matchd: roster (every slot still in the match), map, spawn count, mode
pub fn dedicated_sync(players: &[String], mode: Option<&str>) -> bool {
    if !DED.is_dedicated(players) {
        return false;
    }
    let sid = match_sid(players);
    if let Some(m) = mode {
        DED_MODE.lock().insert(sid, m.to_string());
    }
    let (mid, dep) = {
        let g = MM.lock.lock();
        let mid = g.matches.iter().find(|(_, pl)| pl.as_slice() == players).map(|(m, _)| m.clone());
        let dep: HashSet<String> = mid.as_ref().and_then(|m| g.departed.get(m).cloned()).unwrap_or_default();
        (mid, dep)
    };
    let mut roster: BTreeMap<i64, (String, i64)> = BTreeMap::new();
    for (i, t) in players.iter().enumerate() {
        if dep.contains(t) {
            continue;
        }
        let n = get_name(t);
        let name = if n.is_empty() { format!("PLAYER {}", i + 1) } else { n };
        let team = match &mid {
            Some(m) => roster_team_in(m, i as i64, Some(t)),
            None => roster_team(i as i64),
        };
        roster.insert(i as i64, (name, team));
    }
    let idx = map_index(players);
    let spawns = MAPLIST.respawns.get(&map_level(idx)).copied().unwrap_or(8);
    let m = DED_MODE.lock().get(&sid).cloned().unwrap_or_default();
    // the time left on the running match clock (players' clock reports): a restarted matchd goes on from it, not from a full clock
    let left = mid.as_ref().and_then(|mid| {
        let now = clock::now();
        MM.lock.peek(|g| g.clock.get(mid).copied()).filter(|c| !c.2 && c.1 > 0.0 && now - c.3 <= *JIP_CLOCK_TTL).map(|c| c.0 - (now - c.3))
    });
    DED.sync(sid, &roster, idx, spawns, &m, left)
}

// py: daemon.py:7935 dedicated_join: join in progress into a dedicated match: the matchd learns the joiner (slot, name, team) BEFORE its game's hello
// (jip_pass calls this ahead of jip_start). dedicated_sync (the 1 s loop) stays for leavers / team moves / the map: its create is an update of the same match.
pub fn dedicated_join(players: &[String], token: &str) -> bool {
    if !DED.is_dedicated(players) {
        return false;
    }
    let Some(slot) = players.iter().position(|t| t == token) else { return false };
    let mid = MM.lock.lock().matches.iter().find(|(_, pl)| pl.as_slice() == players).map(|(m, _)| m.clone());
    let n = get_name(token);
    let name = if n.is_empty() { format!("PLAYER {}", slot + 1) } else { n };
    let team = match &mid {
        Some(m) => roster_team_in(m, slot as i64, Some(token)),
        None => roster_team(slot as i64),
    };
    DED.join(match_sid(players), slot as i64, &name, team)
}

// py: daemon.py:7946 dedicated_intstate: the interrogation progress (lockbox stages, intel progress) of a dedicated match to its matchd
pub fn dedicated_intstate(players: &[String]) -> bool {
    if !DED.is_dedicated(players) {
        return false;
    }
    let mid = MM.lock.lock().matches.iter().find(|(_, pl)| pl.as_slice() == players).map(|(m, _)| m.clone());
    let Some(mid) = mid else { return false };
    let Some((stages, prog)) = INT.stage_progress(&mid) else { return false };
    DED.intstate(match_sid(players), stages, prog, INT.need)
}

// py: daemon.py:7962 dedicated_result: a matchd's result: booked like the host's op 0x12 (book_match_end: record, clan, roster stats, requeue / post-match lobby)
/// (pre-mortem item 4): sid -> (gen, winner, info, at) of a result that came in while its match was not (yet) re-adopted after a daemon
/// restart (matchd keeps results until a link reads them, so they arrive right after the link comes up, before the players' claims).
/// dedicated_loop books it once the match is back, or drops it after RESULT_HOLD_S.
pub static RESULT_HELD: LazyLock<Mutex<HashMap<u32, (Option<u32>, i64, Value, f64)>>> = LazyLock::new(|| Mutex::new(HashMap::new()));
pub const RESULT_HOLD_S: f64 = 300.0;

pub fn dedicated_result(sid: u32, winner: i64, info: &Value) {
    let Some((mid, players)) = dedicated_players(sid) else {
        let mut h = RESULT_HELD.lock();
        if h.len() < 256 {
            let g = info.get("_gen").and_then(|v| v.as_i64()).map(|v| v as u32).or_else(|| DED.gen_of(sid));
            h.insert(sid, (g, winner, info.clone(), clock::now()));
        }
        drop(h);
        dlog!(format!("DEDICATED result for unknown sid {:08x} (winner {}) held up to {} s for its match to be re-adopted", sid, winner, RESULT_HOLD_S as i64));
        return;
    };
    RESULT_HELD.lock().remove(&sid);
    if !matches!(winner, 0 | 1 | 2) {
        dlog!("DEDICATED result with bad winner", winner, "for", mid);
        return;
    }
    let why = info.get("why").map(|v| v.as_str().map(|s| s.to_string()).unwrap_or_else(|| v.to_string())).unwrap_or_else(|| "None".into());
    dlog!("MATCH-END (dedicated)", mid, "winner team", winner, "why", why, "players", tags(&players));
    evt!("match-end", mid, "winner team", winner, "reported by matchd", "players", tags(&players));
    if let Err(e) = book_match_end(&players, Some(&mid), winner, None) {
        dlog!("DEDICATED result booking failed", e);
    }
}

// py: daemon.py:7975 dedicated_closed
pub fn dedicated_closed(sid: u32, why: Option<&str>) {
    dlog!(format!("DEDICATED matchd closed {:08x} ({})", sid, why.unwrap_or("None")));
}

// py: daemon.py:7978 dedicated_loop: keep every running dedicated match's roster / map current on its matchd (join in progress, team moves, leavers)
pub fn dedicated_loop() {
    loop {
        std::thread::sleep(Duration::from_secs_f64(1.0));
        let lists: Vec<Vec<String>> = {
            let g = MM.lock.lock();
            g.matches.iter().filter(|(m, pl)| !pl.is_empty() && DED.is_dedicated(pl) && !g.ended.contains(*m)).map(|(_, pl)| pl.clone()).collect()
        };
        for pl in lists {
            dedicated_sync(&pl, None);
            dedicated_intstate(&pl);
        }
        dedicated_held_results();
    }
}

/// the held results (RESULT_HELD): book the ones whose match is back under the same generation, drop the stale ones
pub fn dedicated_held_results() {
    let held: Vec<(u32, (Option<u32>, i64, Value, f64))> = {
        let h = RESULT_HELD.lock();
        if h.is_empty() {
            return;
        }
        h.iter().map(|(k, v)| (*k, v.clone())).collect()
    };
    let now = clock::now();
    for (sid, (gen, winner, info, at)) in held {
        if now - at > RESULT_HOLD_S {
            RESULT_HELD.lock().remove(&sid);
            dlog!(format!("DEDICATED held result {:08x} (winner {}) dropped: its match was not re-adopted in {} s", sid, winner, RESULT_HOLD_S as i64));
            continue;
        }
        if dedicated_players(sid).is_none() {
            continue;
        }
        let cur = DED.gen_of(sid);
        if gen.is_some() && cur.is_some() && gen != cur {
            RESULT_HELD.lock().remove(&sid);
            continue;
        }
        dlog!(format!("DEDICATED held result {:08x} booked now ({} s after it came in)", sid, (now - at) as i64));
        dedicated_result(sid, winner, &info);
    }
}

// py: daemon.py:8005 dedicated_limit_ms: the RTT a player may have to its match server (the ping limit of a player-hosted match); None = no limit
pub fn dedicated_limit_ms() -> Option<i64> {
    if *MM_PING_GATE && *PING_KICK_MS > 0 {
        Some(ping_match_ms())
    } else {
        None
    }
}

// py: daemon.py:8009 dedicated_rtt_block: join in progress into a dedicated match: the joiner's RTT to the match's region when it is over the limit, else None
pub fn dedicated_rtt_block(token: &str, mid: &str) -> Option<i64> {
    let lim = dedicated_limit_ms()?;
    let pl = MM.lock.peek(|g| g.matches.get(mid).cloned()).filter(|p| !p.is_empty())?;
    if PRIV.rule(mid, "ping") == Some(0) {
        return None;
    }
    let r = DED.region_of(match_sid(&pl))?;
    let ms = DED.rtt(token, &r)?;
    if ms > lim {
        Some(ms)
    } else {
        None
    }
}

/// `MatchMaker._msize`: players one match takes from `tokens`: MATCH_SIZE, or MAX_PLAYERS (ENGINE_SLOTS: the match server takes no seat) while a
/// dedicated match can form from them. With T2R_DEDICATED off it is MATCH_SIZE, always. py: daemon.py:5408
pub fn msize(tokens: &[String]) -> i64 {
    if DED.enabled() {
        DED.lobby_cap(tokens, *MATCH_SIZE, dedicated_limit_ms(), Some(&|t: &str| PARTIES.members(t)))
    } else {
        *MATCH_SIZE
    }
}

// ---------------------------------------------------------------- dedicated voice
// py: daemon.py:7404 DED_VOICE
pub static DED_VOICE: LazyLock<bool> = LazyLock::new(|| crate::env_str("T2R_DED_VOICE", "1") != "0");

/// py: daemon.py:7406 ded_voice_push: dedicated match (voice): gameplay goes to the region's matchd, but voice stays P2P over Steam. Every player's
/// helper still gets the 0xF2 slot table (slot = list index, the same as the matchd's), so the ext can send its voice straight to the other players
/// through its helper (netdirect.c voice-only mode: the game's relay is NOT pointed at the helper, no gameplay rides it). A player without a Steam
/// helper, or a Steam account seen twice in the match, is left out of the table (no voice to / from it). T2R_DED_VOICE=0 = no table.
pub fn ded_voice_push(players: &[String], live: &[(usize, String)], why: &str) -> usize {
    if !*DED_VOICE {
        return 0;
    }
    let ids: Vec<(usize, &String, u64)> = live.iter().map(|(i, t)| (*i, t, BRIDGES.steamid(t))).collect();
    let mut seen: HashMap<u64, i64> = HashMap::new();
    for (_, _, s) in &ids {
        if *s != 0 {
            *seen.entry(*s).or_insert(0) += 1;
        }
    }
    let rows: Vec<(usize, &String, u64)> = ids.iter().filter(|(_, _, s)| *s != 0 && seen[s] == 1).cloned().collect();
    if rows.len() < 2 {
        dlog!("MATCH-NET", format!("dedicated voice: fewer than 2 Steam helpers ({} of {}) - no voice table", rows.len(), live.len()), why);
        return 0;
    }
    let sid = match_sid(players);
    let mut table = vec![rows.len() as u8];
    for (i, _, s) in &rows {
        table.push(*i as u8);
        table.extend_from_slice(&s.to_le_bytes());
    }
    let mut sent = 0;
    for (i, tok, _) in &rows {
        let Some(c) = BRIDGES.conn(tok) else { continue };
        let mut p = sid.to_le_bytes().to_vec();
        p.push(*i as u8);
        p.extend_from_slice(&table);
        match c.sendall(&msg(0xF2, &p)) {
            Ok(()) => sent += 1,
            Err(e) => dlog!("DED-VOICE PUSH ERR", tag(tok), e),
        }
    }
    let out: Vec<String> = live.iter().filter(|(i, t)| !rows.iter().any(|(ri, rt, _)| ri == i && *rt == t)).map(|(_, t)| tag(t)).collect();
    dlog!("MATCH-NET", format!("dedicated voice: slot table to {} of {} helpers ({})", sent, rows.len(), why), if out.is_empty() { String::new() } else { format!("left out: {}", py::list_str(&out)) });
    sent
}

/// py: daemon.py:6889 ded_order: slot order (slots 0..n-1) for a dedicated match from the balanced teams: the same slot parity = team rule as a
/// player-hosted match, no host to pick. The bigger group takes the even slots (team 0), so an uneven count keeps the extra player on team 0.
pub fn ded_order(t0: &[String], t1: &[String]) -> Vec<String> {
    let (a, b) = if t1.len() > t0.len() { (t1, t0) } else { (t0, t1) };
    order_slots(a, b, None)
}
