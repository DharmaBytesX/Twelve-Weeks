//! `t2r-daemon selftest ded`: the daemon half of the dedicated-server port, against a fake region (a TCP listener on loopback in this process): the
//! per-match flag, push_peers, the 0x04 match record (relay = the region's ip / udp, slot = list index, slot 0 included), dedicated_sync / dedicated_join,
//! a result for an unknown sid, ded_order, the matchd close on forget. Self-checking (no stdin script, no Python side): prints `ok` / `FAIL` lines and
//! returns 1 on a failure. The client itself (region pick, plan, link, reconnects, a REAL matchd) is tested by verify/ded_test, which builds on any OS.
//! Needs a Linux host like every selftest of this crate.
use super::*;
use crate::clock;
use serde_json::{json, Value};
use std::io::{BufRead, BufReader, Write};
use std::net::TcpListener;
use std::time::{Duration, Instant};

fn tok(name: &str) -> String {
    let hex: String = name.bytes().map(|b| format!("{:02x}", b)).collect();
    format!("{}{}", hex, "0123456789abcdef".repeat(8))[..64].to_string()
}

fn wait_for(secs: f64, mut f: impl FnMut() -> bool) -> bool {
    let t0 = Instant::now();
    while t0.elapsed().as_secs_f64() < secs {
        if f() {
            return true;
        }
        std::thread::sleep(Duration::from_millis(30));
    }
    f()
}

pub fn selftest(_input: &mut dyn BufRead, out: &mut dyn Write) -> i32 {
    let mut fails = 0;
    let mut n = 0;
    macro_rules! check {
        ($c:expr, $what:expr $(,)?) => {{
            n += 1;
            let ok: bool = $c;
            let _ = writeln!(out, "{}{}", if ok { "ok   " } else { "FAIL " }, $what);
            if !ok {
                fails += 1;
            }
        }};
    }
    // the fake region: auth line, pongs, every other line recorded
    let l = TcpListener::bind("127.0.0.1:0").expect("bind");
    let port = l.local_addr().unwrap().port();
    let lines: std::sync::Arc<parking_lot::Mutex<Vec<Value>>> = Default::default();
    let ls = lines.clone();
    std::thread::spawn(move || {
        for s in l.incoming().flatten() {
            let ls = ls.clone();
            std::thread::spawn(move || {
                let mut w = s.try_clone().unwrap();
                let mut first = true;
                for line in BufReader::new(s).lines() {
                    let Ok(line) = line else { break };
                    let Ok(v) = serde_json::from_str::<Value>(&line) else { continue };
                    if first {
                        first = false;
                        continue;
                    }
                    if v.get("op").and_then(|o| o.as_str()) == Some("ping") {
                        let _ = writeln!(w, "{}", json!({ "ev": "pong", "t": v["t"], "matches": 0 }));
                        continue;
                    }
                    ls.lock().push(v);
                }
            });
        }
    });
    let ops = |op: &str| -> Vec<Value> { lines.lock().iter().filter(|v| v.get("op").and_then(|o| o.as_str()) == Some(op)).cloned().collect() };
    // (before the first use of DED: it reads these when it is built)
    std::env::set_var("T2R_DEDICATED", "2");
    std::env::set_var("T2R_REGIONS", format!("loc=127.0.0.1:17999:{}", port));
    std::env::set_var("T2R_MATCHD_SECRET", "s3cret");
    std::env::set_var("T2R_DED_ALLOW_LOOPBACK", "1");
    let _ = crate::log::take_captured();
    check!(DED.enabled() && DED.regions.len() == 1, "T2R_DEDICATED=2 with one region: enabled");
    DED.start_links();
    check!(wait_for(10.0, || DED.regions[0].healthy()), "the link to the fake region is up (pong)");

    let names = ["Alice", "Bob", "Carol"];
    let players: Vec<String> = names.iter().map(|n| tok(n)).collect();
    WORLD_ON.store(true, std::sync::atomic::Ordering::Relaxed);
    {
        let mut w = WORLD.lock();
        for (t, nm) in players.iter().zip(names) {
            w.names.insert(t.clone(), nm.to_string());
        }
    }
    *MM.lock.lock() = MMState::new();
    {
        let mut g = MM.lock.lock();
        g.matches.insert("m1".to_string(), players.clone());
        g.formed.insert("m1".to_string(), clock::now());
    }
    let sid = match_sid(&players);
    check!(!DED.is_dedicated(&players), "a formed match is not dedicated before assign");
    DED.assign(sid, &DED.regions[0]);
    check!(DED.is_dedicated(&players) && DED.region_of(sid).is_some_and(|r| r.name == "loc"), "assign: the per-match flag + its region");

    // push_peers: no Steam P2P for a dedicated match
    push_peers(&players);
    let lg = crate::log::take_captured().join("\n");
    check!(match_p2p_get(&key_of(&players)) == Some(false) && lg.contains("MATCH-NET dedicated loc"), "push_peers: dedicated -> no Steam P2P, logged with the region");
    check!(lg.contains("dedicated voice: fewer than 2 Steam helpers"), "push_peers: no helpers -> no voice table");

    // the 0x04 record: relay = the region's (ip, udp), the slot is the list index (slot 0 included), every player listed
    let rec_of = |t: &String| match_start_frame(t, &players)[3..].to_vec();
    let r0 = rec_of(&players[0]);
    let ip = String::from_utf8_lossy(r0[0..15].split(|b| *b == 0).next().unwrap_or(&[])).to_string();
    let udp = u16::from_le_bytes([r0[0x10], r0[0x11]]);
    check!(ip == "127.0.0.1" && udp == 17999, "0x04 record: relay = the region's matchd (127.0.0.1:17999)");
    let sid_rec = u32::from_le_bytes([r0[0x12], r0[0x13], r0[0x14], r0[0x15]]);
    check!(sid_rec == sid && r0[0x17] == 0 && r0[0x18] == 3, "0x04 record of player 0: session id kept, our slot 0 (the ext joins as a client), 3 roster rows");
    let r2 = rec_of(&players[2]);
    check!(r2[0x17] == 2 && u16::from_le_bytes([r2[0x10], r2[0x11]]) == 17999, "0x04 record of player 2: slot 2, the same region relay");

    // match_start_frame synced the match: create {roster of every slot, map, spawns, mode}
    check!(wait_for(5.0, || !ops("create").is_empty()), "the match start created the match on the region");
    let c = ops("create").first().cloned().unwrap_or(Value::Null);
    check!(
        c["roster"]["0"]["name"] == json!("Alice") && c["roster"]["2"]["name"] == json!("Carol") && c["roster"]["1"]["team"] == json!(1) && c["spawns"].is_i64() && c["map"].is_i64(),
        "create: roster slots 0..2 (team = slot parity), map and spawns are integers",
    );
    // join in progress: the joiner is told to the region first
    check!(dedicated_join(&players, &players[2]), "dedicated_join sent");
    check!(wait_for(3.0, || ops("join").iter().any(|j| j["slot"] == json!(2) && j["name"] == json!("Carol") && j["team"] == json!(0))), "join {sid, slot 2, name, team 0}");
    check!(!dedicated_join(&players, &tok("Nobody")), "dedicated_join of a token not in the match: false");
    // a result for a sid no live dedicated match has is ignored; a bad winner is refused
    dedicated_result(0xdead_beef, 0, &json!({}));
    dedicated_result(sid, 7, &json!({}));
    let lg = crate::log::take_captured().join("\n");
    check!(lg.contains("DEDICATED result for unknown sid deadbeef (winner 0) held") && lg.contains("DEDICATED result with bad winner 7 for m1"), "a result for an unknown sid is held (not booked) / with a bad winner is not booked");
    check!(RESULT_HELD.lock().contains_key(&0xdead_beef), "the unknown sid's result is held for its match to be re-adopted");
    dedicated_held_results();
    check!(RESULT_HELD.lock().contains_key(&0xdead_beef), "held result: still held while no match has that sid");
    if let Some(e) = RESULT_HELD.lock().get_mut(&0xdead_beef) {
        e.3 -= RESULT_HOLD_S + 1.0;
    }
    dedicated_held_results();
    check!(!RESULT_HELD.lock().contains_key(&0xdead_beef) && crate::log::take_captured().join("
").contains("DEDICATED held result deadbeef (winner 0) dropped"), "held result: dropped after RESULT_HOLD_S");
    // ded_order: the bigger group on the even slots
    let (a, b, c3, d, e) = (tok("a"), tok("b"), tok("c"), tok("d"), tok("e"));
    check!(ded_order(&[a.clone(), b.clone(), c3.clone()], &[d.clone(), e.clone()]) == vec![a.clone(), d.clone(), b.clone(), e.clone(), c3.clone()], "ded_order: 3 v 2 = team 0 on the even slots");
    check!(ded_order(&[a.clone()], &[b.clone(), c3.clone()]) == vec![b.clone(), a.clone(), c3.clone()], "ded_order: an uneven count keeps the extra player on team 0");
    check!(ded_order(&[a.clone(), b.clone()], &[c3.clone(), d.clone()]) == vec![a.clone(), c3.clone(), b.clone(), d.clone()], "ded_order: equal groups keep t0 / t1");
    // the joiner's RTT block: over the limit to the region
    if let Some(lim) = dedicated_limit_ms() {
        let ms = (lim + 100) as u16;
        let mut p = vec![1u8, 1, 0];
        p.extend_from_slice(&ms.to_le_bytes());
        DED.caps_report(&tok("Joiner"), &p);
        check!(dedicated_rtt_block(&tok("Joiner"), "m1") == Some(ms as i64), "dedicated_rtt_block: a joiner over the limit to the region is blocked with its RTT");
        check!(dedicated_rtt_block(&tok("Nobody"), "m1").is_none(), "dedicated_rtt_block: an unknown RTT passes");
    }
    // the match goes: its matchd closes it, the flag is gone
    MM.lock.lock().forget_locked("m1");
    check!(wait_for(3.0, || ops("close").iter().any(|v| v["sid"] == json!(sid))) && !DED.is_dedicated(&players), "forget: {op: close} to the region, the flag is gone");
    DED.stop_links();
    WORLD_ON.store(false, std::sync::atomic::Ordering::Relaxed);
    let _ = writeln!(out, "{} checks, {} FAIL(s)", n, fails);
    if fails == 0 {
        0
    } else {
        1
    }
}
