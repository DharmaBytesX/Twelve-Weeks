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
        // full: the lead and 4 solos search, the 3 mates are carried
        let mut who = vec![sim[0].clone()];
        who.extend(sim[4..].iter().cloned());
        reset(&who);
        let f = MM.try_form();
        let lg = crate::log::take_captured().join("\n");
        check!(
            f.as_ref().is_some_and(|(_, p)| p.len() == 8) && f.as_ref().is_some_and(|(_, p)| DED.is_dedicated(p)) && lg.contains("MM-SIMPLE: lobby") && lg.contains("full"),
            "simple: a full lobby (lead + 3 carried mates + 4 solos) starts at once, dedicated",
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
        reset(&who);
        MM.dequeue_search(&sim[0]);
        let f = MM.try_form();
        check!(f.is_none(), "simple: a cancelled lead's party does not start");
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
    // RECONNECT (rejoin.rs): the held spot, the offer, back into the own slot, LEAVE MATCH, the time running out, the kept totals
    {
        let rj: Vec<String> = (0..6).map(|i| tok(&format!("Rj{}", i))).collect();
        let pl: Vec<String> = rj[0..4].to_vec();
        let (a, stranger) = (rj[2].clone(), rj[5].clone());
        {
            let mut w = WORLD.lock();
            w.online = rj.clone();
            for (i, t) in rj.iter().enumerate() {
                w.names.insert(t.clone(), format!("Rj{}", i));
            }
        }
        let caps = |t: &str| {
            let mut p = vec![1u8, 1, 0];
            p.extend_from_slice(&50u16.to_le_bytes());
            p.push(0);
            DED.caps_report(t, &p);
        };
        for t in &rj {
            PARTIES.leave(t);
            caps(t);
        }
        let arm = || {
            HOLDS.lock().clear();
            REJOIN_GO.lock().clear();
            ABORT_AWARDED.lock().remove("rj");
            let now = clock::now();
            let mut s = MMState::new();
            s.matches.insert("rj".into(), pl.clone());
            s.formed.insert("rj".into(), now - 300.0);
            s.started.insert("rj".into());
            s.launched.insert("rj".into());
            s.started_t.insert("rj".into(), now - 300.0);
            s.clock.insert("rj".into(), (600.0, 900.0, false, now));
            s.lives.insert("rj".into(), (15, 12, now));
            *MM.lock.lock() = s;
            MATCH_MAP.lock().insert(key_of(&pl), 3);
            DED.assign(match_sid(&pl), &DED.regions[0]);
            let _ = crate::log::take_captured();
        };
        let ask = |t: &str, sub: u8, flags: u8, nonce: u32| {
            let mut p = t.as_bytes().to_vec();
            p.push(sub);
            p.push(flags);
            p.extend_from_slice(&nonce.to_le_bytes());
            rejoin_op(&p, "10.9.9.9").map(|f| f[3..].to_vec()).unwrap_or_default()
        };
        let old = || {
            for x in MM.lock.lock().departed_t.values_mut() {
                *x -= 60.0;
            }
        };
        arm();
        check!(ask(&a, 0, 4, 0) == vec![3], "rejoin: no offer for a player in its match");
        leave_running_match(&a, "session lost (selftest)");
        old();
        let o = ask(&a, 0, 4, 0);
        check!(rejoin_held(&a, "rj") && rejoin_waiting("rj") && o.len() == 21 && o[0] == 1, "rejoin: a lost connection holds the spot and the game is offered it");
        let n = if o.len() == 21 { u32::from_le_bytes([o[1], o[2], o[3], o[4]]) } else { 0 };
        check!(
            o.len() == 21 && o[9] == 3 && o[10] == 0 && u16::from_le_bytes([o[11], o[12]]) > 590 && o[13] == 15 && o[14] == 12 && o[20] == 0 && u16::from_le_bytes([o[5], o[6]]) > 850,
            "rejoin: the offer has the map, mode, clock, lives, team and the time left"
        );
        let (dep, plx) = {
            let g = MM.lock.lock();
            (g.departed.get("rj").cloned().unwrap_or_default(), g.matches["rj"].clone())
        };
        check!(rejoin_held_slots("rj", &plx, &dep, &stranger) == vec![2] && rejoin_held_slots("rj", &plx, &dep, &a).is_empty(), "rejoin: the slot is held for its own player only");
        MM.lock.lock().queue.insert(stranger.clone(), clock::now() - 500.0);
        let mut why = Vec::new();
        let j = MM.jip_join(&stranger, &mut why, 1, None, None);
        if j.as_ref().is_none_or(|x| x.1 == 2) {
            let _ = writeln!(out, "     join {:?} why {:?}", j.as_ref().map(|x| x.1), why);
        }
        check!(j.as_ref().is_some_and(|x| x.1 != 2), "rejoin: a stranger joining gets another slot");
        check!(ask(&a, 1, 0, n ^ 2) == vec![2, 0], "rejoin: RECONNECT with a wrong ticket is refused");
        check!(ask(&a, 1, 0, n) == vec![2, 1] && REJOIN_GO.lock().contains_key(&a), "rejoin: RECONNECT with the ticket is taken");
        check!(rejoin_search(&a) && !rejoin_search(&stranger), "rejoin: its search goes to its match, nobody else's does");
        let mut why = Vec::new();
        let j = MM.jip_join_x(&a, &mut why, 1, Some("rj"), None, Some(*REJOIN_MIN_LEFT), true);
        if j.is_none() {
            let _ = writeln!(out, "     why {:?}", why);
        }
        check!(j.as_ref().is_some_and(|x| x.1 == 2) && !MM.lock.lock().queue.contains_key(&a) && JIP_BACK.lock().contains_key(&a), "rejoin: back into its own slot, out of the queue");
        rejoin_tick();
        check!(!HOLDS.lock().contains_key(&a) && !REJOIN_GO.lock().contains_key(&a), "rejoin: a player in a match has no hold");
        // a leave op alone waits for the game's own word
        arm();
        leave_running_match(&a, "left (0x02)");
        check!(rejoin_held(&a, "rj") && !rejoin_waiting("rj") && ask(&a, 0, 4, 0) == vec![0], "rejoin: a leave op alone is no offer");
        check!(ask(&a, 0, 1, 0).first() == Some(&1) && rejoin_waiting("rj"), "rejoin: the game says its connection was lost - held");
        let n = HOLDS.lock().get(&a).map(|h| h.nonce).unwrap_or(0);
        let key = (a.clone(), "rj".to_string());
        CLAN_EXCUSED.lock().insert(key.clone());
        check!(ask(&a, 2, 0, n) == vec![2, 1] && !HOLDS.lock().contains_key(&a) && CLAN_QUITTERS.lock().contains(&key) && !CLAN_EXCUSED.lock().contains(&key), "rejoin: LEAVE MATCH counts as a leave");
        CLAN_QUITTERS.lock().remove(&key);
        // a button press: no word, the short hold runs out
        arm();
        leave_running_match(&a, "left (0x02)");
        if let Some(h) = HOLDS.lock().get_mut(&a) {
            h.until = clock::now() - 1.0;
        }
        rejoin_tick();
        check!(HOLDS.lock().is_empty() && ask(&a, 0, 1, 0) == vec![0], "rejoin: a plain leave has no way back");
        // a restarted game inside the re-attach window (the match still lists it as playing)
        arm();
        check!(ask(&a, 0, 2, 0).first() == Some(&1) && !MM.in_match(&a), "rejoin: a freshly started game whose match still lists it is offered its spot");
        // 1 v 1: the match waits for the lost player, and ends once the hold is over
        arm();
        MM.lock.lock().departed.insert("rj".into(), [pl[0].clone(), pl[3].clone()].into_iter().collect());
        leave_running_match(&a, "session lost (selftest)");
        let lg = crate::log::take_captured().join("\n");
        check!(lg.contains("ABORT-HOLD") && !MM.lock.lock().ended.contains("rj"), "rejoin: one player left - the match waits for the held one");
        if let Some(h) = HOLDS.lock().get_mut(&a) {
            h.until = clock::now() - 1.0;
        }
        rejoin_tick();
        let lg = crate::log::take_captured().join("\n");
        check!(HOLDS.lock().is_empty() && lg.contains("a held spot ran out"), "rejoin: the hold is over - the match ends for the player left");
        // too late to reconnect
        arm();
        MM.lock.lock().clock.insert("rj".into(), (*REJOIN_MIN_LEFT - 5.0, 900.0, false, clock::now()));
        leave_running_match(&a, "session lost (selftest)");
        check!(ask(&a, 0, 2, 0) == vec![0], "rejoin: no offer in the last seconds of a match");
        // 1 v 1, a leave op of a game that sends its totals: the wait for its word, then the end
        arm();
        MM.lock.lock().departed.insert("rj".into(), [pl[0].clone(), pl[3].clone()].into_iter().collect());
        keep_take(&a, Some("rj"), &[0xB5, 3, 7, 8, 9]);
        leave_running_match(&a, "left (0x02)");
        let lg = crate::log::take_captured().join("\n");
        check!(lg.contains("ABORT-HOLD") && rejoin_waiting_solo("rj") && !rejoin_waiting("rj"), "rejoin: one player left after a leave op - a short wait for the game's word");
        if let Some(h) = HOLDS.lock().get_mut(&a) {
            h.solo = clock::now() - 1.0;
        }
        rejoin_tick();
        check!(crate::log::take_captured().join("\n").contains("a held spot ran out"), "rejoin: no word - the match ends for the player left");
        // 1 v 1, the lost player turns up in another match: the one left is not kept waiting
        arm();
        MM.lock.lock().departed.insert("rj".into(), [pl[0].clone(), pl[3].clone()].into_iter().collect());
        leave_running_match(&a, "session lost (selftest)");
        MM.lock.lock().matches.insert("rk".into(), vec![a.clone()]);
        let _ = crate::log::take_captured();
        rejoin_tick();
        check!(HOLDS.lock().is_empty() && crate::log::take_captured().join("\n").contains("a held spot ran out"), "rejoin: the lost player is in another match - the match ends for the player left");
        // a token alone takes nobody out of its match: the game there still polls
        arm();
        keep_take(&a, Some("rj"), &[0xB5, 3, 7, 8, 9]);
        check!(ask(&a, 0, 1, 0) == vec![0] && MM.in_match(&a), "rejoin: a stranger's word does not take a playing player out");
        // a closed window, then RECONNECT: no quitter any more
        arm();
        LAST_POLL.lock().clear();
        CLAN_QUITTERS.lock().insert(key.clone());
        CLAN_CLOSE_DROPS.lock().insert(key.clone());
        back_in(&a, "rj");
        check!(
            !CLAN_QUITTERS.lock().contains(&key) && !CLAN_CLOSE_DROPS.lock().contains(&key) && CLAN_REJOINED.lock().contains_key(&key),
            "rejoin: back in the match - the closed window is no leave, the next report is a second half"
        );
        CLAN_REJOINED.lock().remove(&key);
        // the totals say whether their clan report is here
        keep_take(&a, Some("rj"), &[0xB5, 1, 5]);
        check!(keep_give(&a, Some("rj")) == vec![0xB5, 1, 5, 0], "rejoin: no clan report since the totals");
        CLAN_REP_T.lock().insert(a.clone(), ("rj".into(), clock::now()));
        check!(keep_give(&a, Some("rj")) == vec![0xB5, 1, 5, 1], "rejoin: the clan report of the totals is here");
        CLAN_REP_T.lock().clear();
        REJOIN_KEEP.lock().clear();
        // removed by the server: no hold
        arm();
        leave_running_match(&a, "banned");
        check!(HOLDS.lock().is_empty(), "rejoin: a removed player has no hold");
        // the kept totals
        arm();
        check!(
            keep_take(&a, Some("rj"), &[0xB5, 3, 7, 8, 9]) && keep_give(&a, Some("rj")) == vec![0xB5, 3, 7, 8, 9, 0] && keep_give(&a, Some("other")).is_empty(),
            "rejoin: the totals are given back in the same match only"
        );
        check!(
            keep_take(&a, None, &[0xB5, 1, 1]) && keep_give(&a, Some("rj")).len() == 6 && !keep_take(&a, Some("rj"), &[0xA7, 1, 1]) && keep_take(&a, Some("rj"), &[0xB5, 9, 1]) && keep_give(&a, Some("rj")).len() == 6,
            "rejoin: a short or foreign totals block changes nothing"
        );
        MM.lock.lock().ended.insert("rj".into());
        rejoin_tick();
        check!(REJOIN_KEEP.lock().is_empty(), "rejoin: the totals are gone with the match");
        HOLDS.lock().clear();
        REJOIN_GO.lock().clear();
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
