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
    std::env::set_var("T2R_REGIONS", format!("loceu=127.0.0.1:17999:{}", port));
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
    check!(DED.is_dedicated(&players) && DED.region_of(sid).is_some_and(|r| r.name == "loceu"), "assign: the per-match flag + its region");

    // push_peers: no Steam P2P for a dedicated match
    push_peers(&players);
    let lg = crate::log::take_captured().join("\n");
    check!(match_p2p_get(&key_of(&players)) == Some(false) && lg.contains("MATCH-NET dedicated loceu"), "push_peers: dedicated -> no Steam P2P, logged with the region");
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
    // Simple lobby launch (T2R_MM_SIMPLE): a full lobby starts at once on the region; a short one after MM_SIMPLE_WAIT_S; a member
    // over the limit leaves the lobby; a party of 4 stays whole and is carried by its searching lead
    {
        let caps = |t: &str, ms: u16| {
            let mut p = vec![1u8, 1, 0];
            p.extend_from_slice(&ms.to_le_bytes());
            p.push(0);
            DED.caps_report(t, &p);
        };
        let sim: Vec<String> = (0..10).map(|i| tok(&format!("Sim{}", i))).collect();
        {
            let mut w = WORLD.lock();
            w.online = sim.clone();
            w.lim = 190;
            for (i, t) in sim.iter().enumerate() {
                w.names.insert(t.clone(), format!("Sim{}", i));
                for u in &sim {
                    if u != t {
                        w.pings.insert((t.clone(), u.clone()), 40);
                    }
                }
            }
        }
        for t in &sim {
            PARTIES.leave(t);
            caps(t, 50);
        }
        for m in &sim[1..4] {
            PARTIES.invite_token(&sim[0], m);
            let _ = PARTIES.accept_token(m, &sim[0]);
        }
        let reset = |who: &[String]| {
            *MM.lock.lock() = MMState::new();
            let now = clock::now();
            let mut g = MM.lock.lock();
            for t in who {
                g.queue.insert(t.clone(), now - 10.0);
                g.seen.insert(t.clone(), now);
                g.settle.insert(t.clone(), now - 1.0);
            }
        };
        let _ = crate::log::take_captured();
        // full: the lead and 4 solos search; the 3 mates searched too but their polls are late: party carry keeps them fresh
        let late_mates = || {
            let mut g = MM.lock.lock();
            let now = clock::now();
            for m in &sim[1..4] {
                g.seen.insert(m.clone(), now - *QUEUE_FRESH - 1.0);
            }
        };
        let mut who = vec![sim[0].clone()];
        who.extend(sim[4..].iter().cloned());
        let mut all = who.clone();
        all.extend(sim[1..4].iter().cloned());
        reset(&all);
        late_mates();
        let f = MM.try_form();
        let lg = crate::log::take_captured().join("\n");
        check!(
            f.as_ref().is_some_and(|(_, p)| p.len() == 8) && f.as_ref().is_some_and(|(_, p)| DED.is_dedicated(p)) && lg.contains("MM-SIMPLE: lobby") && lg.contains("full"),
            "simple: a full lobby (lead + 3 mates kept fresh by party carry + 4 solos) starts at once, dedicated",
        );
        if let Some((mid, _)) = &f {
            MM.lock.lock().forget_locked(mid);
        }
        // short: 5 players wait until MM_SIMPLE_WAIT_S without a new player, then start
        reset(&sim[4..9].to_vec());
        let f = MM.try_form();
        check!(f.is_none(), "simple: a lobby of 5 does not start right away");
        {
            let mut g = MM.lock.lock();
            let lids: Vec<String> = g.book.lobbies.keys().cloned().collect();
            for l in lids {
                if let Some(lb) = g.book.lobbies.get_mut(&l) {
                    lb.last_join -= *MM_SIMPLE_WAIT_S + 1.0;
                }
            }
        }
        let f = if *MM_SIMPLE_EVEN {
            // even teams: 5 is odd - no start after MM_SIMPLE_WAIT_S; after MM_SIMPLE_ODD_WAIT_S more the newest solo leaves the
            // lobby and the 4 left start on the next pass
            let f = MM.try_form();
            check!(f.is_none(), "even: a lobby of 5 does not start after MM_SIMPLE_WAIT_S (waits for a 6th)");
            {
                let mut g = MM.lock.lock();
                let lids: Vec<String> = g.book.lobbies.keys().cloned().collect();
                for l in lids {
                    if let Some(lb) = g.book.lobbies.get_mut(&l) {
                        lb.last_join -= *MM_SIMPLE_ODD_WAIT_S;
                    }
                }
            }
            let f = MM.try_form();
            let lg = crate::log::take_captured().join("\n");
            let ok = f.is_none() && lg.contains("teams would be uneven");
            if !ok {
                let _ = writeln!(out, "     formed {:?} log: {}", f.as_ref().map(|x| x.1.len()), lg.replace('\n', "\n     log: "));
            }
            check!(ok, "even: after MM_SIMPLE_ODD_WAIT_S more one player of the 5 leaves the lobby");
            MM.try_form()
        } else {
            MM.try_form()
        };
        let lg = crate::log::take_captured().join("\n");
        let n5 = if *MM_SIMPLE_EVEN { 4 } else { 5 };
        let ok5 = f.as_ref().is_some_and(|(_, p)| p.len() == n5) && lg.contains("waited");
        if !ok5 {
            let _ = writeln!(out, "     formed {:?} log: {}", f.as_ref().map(|x| x.1.len()), lg.replace('\n', "\n     log: "));
        }
        check!(ok5, "simple: after MM_SIMPLE_WAIT_S quiet the lobby of 5 starts (even teams: 4 of them)");
        if let Some((mid, _)) = &f {
            MM.lock.lock().forget_locked(mid);
        }
        // far: one solo over the limit never shares the others' lobby (the book's placement keeps him out, or MM-SIMPLE removes him);
        // the other 7 do not start (not full)
        if let Some(lim) = dedicated_limit_ms() {
            caps(&sim[7], (lim + 50) as u16);
            reset(&sim[0..8].to_vec());
            let f = MM.try_form();
            let lg = crate::log::take_captured().join("\n");
            let apart = {
                let g = MM.lock.lock();
                g.book.lobby_of(&sim[7]).map(|s| s.to_string()) != g.book.lobby_of(&sim[0]).map(|s| s.to_string())
            };
            if !(f.is_none() && apart) {
                let _ = writeln!(out, "     lim {} formed {:?} apart {} log: {}", lim, f.as_ref().map(|x| x.1.len()), apart, lg.replace('\n', "\n     log: "));
            }
            check!(f.is_none() && apart, "simple: a member over the limit to the region is not in the others' lobby, no start");
            caps(&sim[7], 50);
        }
        // split (T2R_MM_SIMPLE_SPLIT): a lobby of 6 where 2 changed their game mode after they were placed: the 2 leave the lobby,
        // the 4 left start on the next pass, without the 2
        let age = || {
            let mut g = MM.lock.lock();
            let lids: Vec<String> = g.book.lobbies.keys().cloned().collect();
            for l in lids {
                if let Some(lb) = g.book.lobbies.get_mut(&l) {
                    lb.last_join -= *MM_SIMPLE_WAIT_S + 1.0;
                }
            }
        };
        if *MM_SIMPLE_SPLIT && !crate::modeq::forced() {
            let six: Vec<String> = sim[4..10].to_vec();
            for t in &six {
                MODEQ.set(t, 0);
            }
            reset(&six);
            let f = MM.try_form();
            check!(f.is_none(), "split: a lobby of 6 does not start right away");
            MODEQ.set(&six[4], 1);
            MODEQ.set(&six[5], 1);
            age();
            let f = MM.try_form();
            let lg = crate::log::take_captured().join("\n");
            let apart = {
                let g = MM.lock.lock();
                g.book.lobby_of(&six[4]).map(|s| s.to_string()) != g.book.lobby_of(&six[0]).map(|s| s.to_string())
            };
            let ok = f.is_none() && apart && lg.contains("searches another game mode");
            if !ok {
                let _ = writeln!(out, "     formed {:?} apart {} log: {}", f.as_ref().map(|x| x.1.len()), apart, lg.replace('\n', "\n     log: "));
            }
            check!(ok, "split: the 2 searching another mode leave the lobby, no start in that pass");
            age();
            let f = MM.try_form();
            let lg = crate::log::take_captured().join("\n");
            let ok = f.as_ref().is_some_and(|(_, p)| p.len() == 4 && !p.contains(&six[4]) && !p.contains(&six[5]));
            if !ok {
                let _ = writeln!(out, "     formed {:?} log: {}", f.as_ref().map(|x| x.1.clone()), lg.replace('\n', "\n     log: "));
            }
            check!(ok, "split: the 4 of one mode start on the next pass");
            if let Some((mid, _)) = &f {
                MM.lock.lock().forget_locked(mid);
            }
            for t in &six {
                MODEQ.set(t, 0);
            }
        }
        // relaxed: 4 players all over the ping limit to every region (but within MM_SIMPLE_FAR_MS) start there instead of never
        if let Some(lim) = dedicated_limit_ms().filter(|l| *MM_SIMPLE_SPLIT && (*MM_SIMPLE_FAR_MS as i64) > *l + 20) {
            let four: Vec<String> = sim[4..8].to_vec();
            for t in &four {
                caps(t, (lim + 20) as u16);
            }
            reset(&four);
            let _ = MM.try_form();
            age();
            let f = MM.try_form();
            let lg = crate::log::take_captured().join("\n");
            let ok = f.as_ref().is_some_and(|(_, p)| p.len() == 4 && DED.is_dedicated(p)) && lg.contains("ping limit relaxed");
            if !ok {
                let _ = writeln!(out, "     lim {} formed {:?} log: {}", lim, f.as_ref().map(|x| x.1.len()), lg.replace('\n', "\n     log: "));
            }
            check!(ok, "relaxed: 4 players all over the limit to every region start there with the limit relaxed");
            if let Some((mid, _)) = &f {
                MM.lock.lock().forget_locked(mid);
            }
            // over MM_SIMPLE_FAR_MS too: no dedicated start
            for t in &four {
                caps(t, (*MM_SIMPLE_FAR_MS as i64 + 30) as u16);
            }
            reset(&four);
            let _ = MM.try_form();
            age();
            let f = MM.try_form();
            check!(f.as_ref().is_none_or(|(_, p)| !DED.is_dedicated(p)), "relaxed: players over MM_SIMPLE_FAR_MS to every region get no dedicated start");
            if let Some((mid, _)) = &f {
                MM.lock.lock().forget_locked(mid);
            }
            for t in &four {
                caps(t, 50);
            }
            let _ = crate::log::take_captured();
        }
        // server region lock: with a match server up in the lock's area (loceu = EU), an EU-locked player may share a match with an ANY
        // player of unknown / other home area; two different locks still never mix; T2R_REGION_LOCK_SERVER=0 / no simple = the per-player rule
        if *MM_SIMPLE && *REGION_LOCK_SERVER && *crate::ded_client::REGION_LOCK_ON {
            let pref = |t: &str, p: u8| {
                let mut b = vec![1u8, 1, 0];
                b.extend_from_slice(&50u16.to_le_bytes());
                b.push(p);
                DED.caps_report(t, &b);
            };
            let (eu, any, na) = (sim[7].clone(), sim[8].clone(), sim[9].clone());
            for t in [&eu, &any, &na] {
                PARTIES.leave(t); // (pref_of reads a party lead's preference)
            }
            pref(&eu, 2);
            pref(&any, 0);
            pref(&na, 1);
            check!(DED.area_up("EU") && !DED.area_up("NA"), "server lock: area_up EU (loceu) and not NA");
            check!(region_lock_ok(&[eu.clone()], &[any.clone()], None), "server lock: EU-locked + ANY player of unknown area share a match (EU server up)");
            check!(!region_lock_ok_x(&[eu.clone()], &[any.clone()], None, false), "server lock: the per-player rule (player-hosted JIP) still refuses them");
            check!(!region_lock_ok(&[eu.clone()], &[na.clone()], None), "server lock: EU-locked + NA-locked never share a match");
            check!(!region_lock_ok(&[na.clone()], &[any.clone()], None), "server lock: NA-locked + ANY of unknown area refused (no NA server up)");
            check!(region_lock_filter(&[eu.clone(), any.clone(), na.clone()]) == vec![eu.clone(), any.clone()], "server lock: region_lock_filter keeps the EU lock + ANY, drops NA");
            for t in [&eu, &any, &na] {
                pref(t, 0);
            }
            let _ = crate::log::take_captured();
        }
        // a lead that cancelled (search page leave): the party stays queued but is not carried, no start
        reset(&all);
        late_mates();
        MM.dequeue_search(&sim[0]);
        let f = MM.try_form();
        check!(f.is_none(), "simple: a cancelled lead's party does not start");
        // whole parties: the lead leaves the searching page and its search ends (QUEUE_TTL); a mate that is off the page too for a moment
        // does not start alone with the solos, the solos start without it, and the party starts together again
        if *PARTY_WHOLE && *MM_SIMPLE && book_on() {
            let quiet = || {
                let mut g = MM.lock.lock();
                let lids: Vec<String> = g.book.lobbies.keys().cloned().collect();
                for l in lids {
                    if let Some(lb) = g.book.lobbies.get_mut(&l) {
                        lb.last_join -= 130.0;
                        for v in lb.away.values_mut() {
                            *v -= 130.0; // (the seat kept for a player that left the search)
                        }
                    }
                }
            };
            let two: Vec<String> = sim[..2].to_vec(); // lead + 1 mate
            for m in &sim[2..4] {
                PARTIES.leave(m);
            }
            let mut eight = two.clone();
            eight.extend(sim[4..8].iter().cloned()); // + 4 solos = 6
            reset(&eight);
            let f = MM.try_form();
            check!(f.is_none(), "whole: 6 with a party of 2 wait first");
            let shared = {
                let g = MM.lock.lock();
                let a = g.book.lobby_of(&two[0]).map(|l| l.to_string());
                let b = g.book.lobby_of(&sim[4]).map(|l| l.to_string());
                a.is_some() && a == b
            };
            check!(shared, "whole: party and solos share a lobby");
            MM.dequeue_search(&two[0]);
            quiet();
            let f = MM.try_form();
            check!(f.is_none(), "whole: no start while the lead is off the searching page");
            {
                let mut g = MM.lock.lock();
                let now = clock::now();
                g.seen.insert(two[0].clone(), now - MatchMaker::QUEUE_TTL - 1.0);
            }
            MM.dequeue_search(&two[1]); // (live: the mate's game left the page as well, one second later)
            let _ = MM.try_form();
            let (lead_in, mate_in) = {
                let g = MM.lock.lock();
                (g.queue.contains_key(&two[0]), g.queue.contains_key(&two[1]))
            };
            check!(!lead_in && mate_in, "whole: the lead's search ended, the mate's not yet");
            quiet();
            let mut got: Vec<String> = Vec::new();
            for _ in 0..3 {
                if let Some((mid, p)) = MM.try_form() {
                    got = p.clone();
                    MM.lock.lock().forget_locked(&mid);
                    break;
                }
                quiet();
            }
            check!(got.len() == 4 && !got.contains(&two[1]), format!("whole: the 4 solos start without the lone party mate ({} players, mate in: {})", got.len(), got.contains(&two[1])));
            // the lead searches again: the party starts together
            reset(&eight);
            let _ = MM.try_form();
            quiet();
            let f = MM.try_form();
            check!(f.as_ref().is_some_and(|(_, p)| p.len() == 6 && p.contains(&two[0]) && p.contains(&two[1])), "whole: a party that searches together starts together");
            if let Some((mid, _)) = &f {
                MM.lock.lock().forget_locked(mid);
            }
            // running match: the lead's own seat is in a match past the join limit, its mate may not follow: nobody goes
            let pl: Vec<String> = vec![sim[4].clone(), sim[5].clone(), two[0].clone(), sim[6].clone(), sim[7].clone(), sim[8].clone()];
            let put = |used: f64| {
                reset(&two);
                let now = clock::now();
                let mut g = MM.lock.lock();
                g.matches.insert("w1".into(), pl.clone());
                g.formed.insert("w1".into(), now - 400.0);
                g.launched.insert("w1".into());
                g.started.insert("w1".into());
                g.started_t.insert("w1".into(), now - 300.0);
                g.departed.insert("w1".into(), [two[0].clone()].into_iter().collect());
                g.departed_t.insert(two[0].clone(), now - 200.0);
                g.clock.insert("w1".into(), (1000.0 - used, 1000.0, false, now));
                g.lives.insert("w1".into(), (20, 20, now));
            };
            MATCH_MAP.lock().insert(key_of(&pl), 1);
            DED.assign(match_sid(&pl), &DED.regions[0]);
            let _ = crate::log::take_captured();
            put(850.0);
            let alone = MM.lock.lock().jip_pick(&two[0], &mut Vec::new(), None, 2, None, None).map(|p| p.1);
            let mut why = Vec::new();
            let whole = MM.lock.lock().jip_unit_pick(&two[0], &two[1..].to_vec(), &mut why, None, 2, None).map(|p| p.1);
            check!(*JIP_MAX_PROG <= 0.0 || whole.is_none(), format!("whole: a late match takes nobody of the party (alone {:?}, whole {:?}, {})", alone, whole, why.join("; ")));
            put(50.0);
            let mut why = Vec::new();
            let whole = MM.lock.lock().jip_unit_pick(&two[0], &two[1..].to_vec(), &mut why, None, 2, None).map(|p| p.1);
            let _ = writeln!(out, "     early match: alone {:?} whole {:?} {}", alone, whole, why.join("; "));
            check!(whole.is_some(), format!("whole: an early match takes the whole party ({})", why.join("; ")));
            MM.lock.lock().forget_locked("w1");
            // party carry and a mate whose game has not searched: on the MP menu (the lead pressed FIND MATCH) or still on the post-match /
            // GEAR UP pages (the lead's search after a match). A running match has room for the party.
            if *JIP && *PARTY_CARRY && !*PARTY_CARRY_QUEUE {
                use std::os::unix::io::FromRawFd;
                let (lead, mate) = (two[0].clone(), two[1].clone());
                let mut peers: Vec<std::os::unix::net::UnixStream> = Vec::new();
                let mut mkconn = || -> Conn {
                    let mut fds = [0i32; 2];
                    let rc = unsafe { libc::socketpair(libc::AF_UNIX, libc::SOCK_STREAM, 0, fds.as_mut_ptr()) };
                    assert_eq!(rc, 0, "socketpair");
                    peers.push(unsafe { std::os::unix::net::UnixStream::from_raw_fd(fds[1]) });
                    OutConn::new(unsafe { std::net::TcpStream::from_raw_fd(fds[0]) }, "127.0.0.1:0".parse().unwrap())
                };
                let (cl, cn) = (mkconn(), mkconn());
                SESSIONS.register(&lead, cl.clone()); // (the lead's game is on the search page)
                let pl2: Vec<String> = sim[4..10].to_vec(); // team = slot % 2; slots 2 and 4 left: 1 v 3, room for the party on team 0
                {
                    let now = clock::now();
                    *MM.lock.lock() = MMState::new();
                    let mut g = MM.lock.lock();
                    g.queue.insert(lead.clone(), now - 10.0);
                    g.seen.insert(lead.clone(), now);
                    g.settle.insert(lead.clone(), now - 1.0);
                    g.matches.insert("w2".into(), pl2.clone());
                    g.formed.insert("w2".into(), now - 400.0);
                    g.launched.insert("w2".into());
                    g.started.insert("w2".into());
                    g.started_t.insert("w2".into(), now - 300.0);
                    g.departed.insert("w2".into(), [pl2[2].clone(), pl2[4].clone()].into_iter().collect());
                    g.departed_t.insert(pl2[2].clone(), now - 200.0);
                    g.departed_t.insert(pl2[4].clone(), now - 200.0);
                    g.clock.insert("w2".into(), (950.0, 1000.0, false, now));
                    g.lives.insert("w2".into(), (20, 20, now));
                }
                MATCH_MAP.lock().insert(key_of(&pl2), 1);
                DED.assign(match_sid(&pl2), &DED.regions[0]);
                // only the lead searches: the mate is not queued, the party waits (no start for a game that is off the search page)
                let f = MM.try_form();
                jip_pass();
                let mate_q = MM.lock.lock().queue.contains_key(&mate);
                check!(
                    f.is_none() && !mate_q && MM.mid_of(&lead).is_none() && MM.mid_of(&mate).is_none(),
                    "party carry: a mate whose game has not searched is not queued, the party waits for it (no match, no join in progress)"
                );
                // the mate's game follows the lead (FIND MATCH): no start in that same reply (QUEUE_SETTLE), then the party joins together
                let mut st = ConnSt { token: Some(mate.clone()), name: "Sim1".into(), ..ConnSt::new() };
                let lc = LINUX_CLIENTS.lock().insert(mate.clone()); // (passes the Steam-only check without a helper)
                let _ = crate::log::take_captured();
                let _ = handle_batch(&cn, "127.0.0.1:0".parse().unwrap(), &mut st, &mut vec![(0x01u8, b"Sim1".to_vec())]);
                let lg = crate::log::take_captured().join("\n");
                check!(MM.mid_of(&mate).is_none() && !lg.contains("START-MATCH"), "party carry: no start in the reply to the mate's FIND MATCH (QUEUE_SETTLE first)");
                {
                    let mut g = MM.lock.lock();
                    let now = clock::now();
                    g.settle.insert(mate.clone(), now - 0.1);
                    g.seen.insert(lead.clone(), now);
                }
                let _ = MM.try_form();
                jip_pass();
                let lg = crate::log::take_captured().join("\n");
                let (lm, mm) = (MM.mid_of(&lead), MM.mid_of(&mate));
                let joined = MM.players_of(&lead).unwrap_or_default();
                check!(
                    lm.as_deref() == Some("w2") && mm.as_deref() == Some("w2") && lg.contains(&format!("jip: START-MATCH {} sent on session conn", tag(&mate))),
                    format!("party carry: once the mate's game searches, the party joins the running match, start on its session (lead {:?}, mate {:?})", lm, mm),
                );
                // clean up: sessions, the match and its per-lineup entries, the two jip-countdown threads (they stop when the match is gone)
                if lc {
                    LINUX_CLIENTS.lock().shift_remove(&mate);
                }
                SESSIONS.unregister(&mate, &cn);
                SESSIONS.unregister(&lead, &cl);
                for k in [key_of(&pl2), key_of(&joined)] {
                    match_dicts_pop(&k);
                }
                for t in [&lead, &mate] {
                    JIP_LATE.lock().remove(t);
                }
                AB_JOINED.lock().remove("w2");
                HM.end("w2");
                MM.lock.lock().forget_locked("w2");
                *MM.lock.lock() = MMState::new();
                std::thread::sleep(Duration::from_millis(2300));
                let _ = crate::log::take_captured();
            }
            for m in &sim[2..4] {
                PARTIES.invite_token(&sim[0], m);
                let _ = PARTIES.accept_token(m, &sim[0]);
            }
            let _ = crate::log::take_captured();
        }
        // auto balance: not past half of the match, newest joiner first, never the best rated player, nobody twice
        {
            let c = |m: bool, j: f64, r: f64, s: usize| (m, j, r, s);
            check!(ab_pick(&[c(false, 0.0, 0.9, 0), c(false, 5.0, 0.8, 2), c(false, 9.0, 0.7, 4)], Some(0)) == Some(4), "balance: the newest joiner moves first");
            check!(ab_pick(&[c(false, 0.0, 0.9, 0), c(false, 0.0, 0.5, 2), c(false, 0.0, 0.7, 4)], Some(0)) == Some(2), "balance: all from the start: the lowest rated moves");
            check!(ab_pick(&[c(false, 0.0, 0.6, 0), c(false, 9.0, 1.4, 4)], Some(4)) == Some(0), "balance: the best rated player stays, even as the newest joiner");
            check!(ab_pick(&[c(true, 9.0, 0.5, 4), c(false, 0.0, 1.4, 0)], Some(0)).is_none(), "balance: nobody moves twice, the best rated stays: no move");
            let pl: Vec<String> = sim[..6].to_vec();
            for t in &pl {
                PARTIES.leave(t);
                TS_CAP.lock().insert(t.clone(), clock::now());
            }
            let gone: std::collections::HashSet<String> = [pl[1].clone(), pl[3].clone()].into_iter().collect();
            let run = |left: f64, lv: (i64, i64)| -> (usize, String) {
                let now = clock::now();
                {
                    let mut g = MM.lock.lock();
                    g.matches.insert("ab1".into(), pl.clone());
                    g.started.insert("ab1".into());
                    g.departed.insert("ab1".into(), gone.clone());
                    g.clock.insert("ab1".into(), (left, 1000.0, false, now));
                    g.lives.insert("ab1".into(), (lv.0, lv.1, now));
                }
                TEAM_SWAP.lock().shift_remove("ab1");
                AB_NEXT.lock().insert("ab1".into(), now - 1.0);
                let _ = crate::log::take_captured();
                auto_balance_tick();
                let moved = TEAM_SWAP.lock().get("ab1").map(|m| m.len()).unwrap_or(0);
                (moved, crate::log::take_captured().join("; "))
            };
            AB_JOINED.lock().clear();
            let (m, lg) = run(900.0, (20, 18));
            let n0 = team_counts_in("ab1", &pl, &gone);
            check!(m == 1, format!("balance: early in the match one player moves (now {} v {}; {})", n0[0], n0[1], lg));
            let (m, lg) = run(400.0, (20, 18));
            check!(m == 0 && lg.contains("% done"), format!("balance: past half of the clock nobody moves ({})", lg));
            let (m, lg) = run(900.0, (9, 18));
            check!(m == 0 && lg.contains("% done"), format!("balance: past half of the lives nobody moves ({})", lg));
            let (m, lg) = run(700.0, (7, 0));
            check!(m == 0 && lg.contains("% done"), format!("balance: sudden death: nobody moves ({})", lg));
            MM.lock.lock().forget_locked("ab1");
            TEAM_SWAP.lock().shift_remove("ab1");
            for m in &sim[1..4] {
                PARTIES.invite_token(&sim[0], m);
                let _ = PARTIES.accept_token(m, &sim[0]);
            }
            let _ = crate::log::take_captured();
        }
        // search page out of every lobby: a party member sees its own party, not the whole queue (strangers with team marks)
        if book_on() {
            reset(&who);
            let fr = searching_frame(Some(&sim[0]));
            let has = |t: &String| {
                let nm = get_name(t);
                !nm.is_empty() && fr.windows(nm.len()).any(|w| w == nm.as_bytes())
            };
            check!(
                sim[1..4].iter().all(|t| has(t)) && !sim[4..].iter().any(|t| has(t)) && !fr.windows(4).any(|w| w == b"[T1]" || w == b"[T2]"),
                "search page: out of a lobby, a party member lists its party only"
            );
        }
        for t in &sim {
            PARTIES.leave(t);
        }
        *MM.lock.lock() = MMState::new();
        let _ = crate::log::take_captured();
    }
    DED.stop_links();
    WORLD_ON.store(false, std::sync::atomic::Ordering::Relaxed);
    let _ = writeln!(out, "{} checks, {} FAIL(s)", n, fails);
    if fails == 0 {
        0
    } else {
        1
    }
}
