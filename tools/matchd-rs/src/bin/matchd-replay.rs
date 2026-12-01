//! matchd-replay: play a match recording (.t2rr, rec.rs) into one game client on this PC, as a local match server.
//!
//!   matchd-replay info <file.t2rr> [--json]           facts: map, mode, length, players, bytes per kind (--json: one object with the
//!                                                     roster and the timeline marks, replay::info_json, for the fra1 pull job)
//!   matchd-replay log <file.t2rr>                     matchd's own log lines for the match (K_LOG), "mm:ss.s line"
//!   matchd-replay play <file.t2rr> [options]          serve it (see replay.rs)
//!     --bind ADDR        UDP + control address (default 0.0.0.0; the client is pointed at this PC's LAN address)
//!     --udp PORT         game port (default 7001), the client's relay port
//!     --ctl PORT         daemon control port (default 7003): a local daemon-rs with T2R_DEDICATED=2 and
//!                        T2R_REGIONS=loc=<lan ip>:<udp>:<ctl> forms the reviewer's one-player match against this hub
//!     --cmd PORT         replay command port (default 7004, UDP text: pause | play | toggle | seek S | skip +-S | speed X | status)
//!     --slot N           the reviewer's slot (default: the lowest slot the recording does not use)
//!     --team T           the reviewer's team (default 0)
//!     --secret S         control secret (default env T2R_MATCHD_SECRET, else "replay")
//!     --start S          start at S seconds
//!     --wait             start paused until the first "play"
//!
//! The playback clock starts when the reviewer's client says Hello (it loads the level first).

use matchd::json::{self, Json};
use matchd::log::Log;
use matchd::replay::{info, info_json, Replay};
use std::io::{BufRead, BufReader, ErrorKind, Write};
use std::net::{SocketAddr, TcpListener, TcpStream, UdpSocket};
use std::sync::mpsc;
use std::time::{Duration, Instant};

fn arg_val(args: &[String], k: &str) -> Option<String> {
    args.iter().position(|a| a == k).and_then(|i| args.get(i + 1)).cloned()
}

fn main() {
    let args: Vec<String> = std::env::args().collect();
    let (Some(verb), Some(path)) = (args.get(1), args.get(2)) else {
        eprintln!("usage: matchd-replay info|log|play <file.t2rr> [--json] [--bind A] [--udp P] [--ctl P] [--cmd P] [--slot N] [--team T] [--start S] [--wait]");
        std::process::exit(2);
    };
    let bytes = std::fs::read(path).unwrap_or_else(|e| {
        eprintln!("{}: {}", path, e);
        std::process::exit(2);
    });
    match verb.as_str() {
        "info" if args.iter().any(|a| a == "--json") => match info_json(&bytes) {
            Ok(j) => println!("{}", j.dump()),
            Err(e) => {
                eprintln!("{}", e);
                std::process::exit(1);
            }
        },
        "info" => print_info(&bytes),
        "log" => print_log(&bytes),
        "play" => play(&bytes, &args),
        _ => {
            eprintln!("unknown command '{}'", verb);
            std::process::exit(2);
        }
    }
}

fn print_info(bytes: &[u8]) {
    let recs = matchd::rec::read_all(bytes).unwrap_or_else(|e| {
        eprintln!("{}", e);
        std::process::exit(1);
    });
    let inf = info(&recs).unwrap_or_else(|e| {
        eprintln!("{}", e);
        std::process::exit(1);
    });
    let m = &inf.meta;
    println!("match {:08x} gen {:08x}  map {}  mode '{}'  recorded {:.1} s  ({} bytes, {:.1} MB per hour)", m.sid, m.gen as u32, m.map, m.mode, inf.dur_s, bytes.len(), bytes.len() as f64 / inf.dur_s.max(1.0) * 3600.0 / 1e6);
    println!("ended: {}", inf.ended.as_deref().unwrap_or("(no END record: cut short)"));
    for (s, (n, b, t0, t1, name)) in &inf.slots {
        println!("  slot {} '{}': {} packets, {} bytes, {:.1}..{:.1} s ({:.0} B/s)", s, name, n, b, t0, t1, *b as f64 / (t1 - t0).max(1.0));
    }
    for (k, (n, b)) in &inf.kinds {
        let name = match *k {
            1 => "META",
            2 => "UP",
            3 => "SRV",
            4 => "CTL",
            5 => "END",
            6 => "LOG",
            _ => "?",
        };
        println!("  {:5} {} records, {} bytes", name, n, b);
    }
    let ev: Vec<String> = inf.srv_events.iter().map(|(t, n)| format!("0x{:02x} x{}", t, n)).collect();
    println!("  server events: {}", ev.join(", "));
}

fn print_log(bytes: &[u8]) {
    let recs = matchd::rec::read_all(bytes).unwrap_or_else(|e| {
        eprintln!("{}", e);
        std::process::exit(1);
    });
    let inf = info(&recs).unwrap_or_else(|e| {
        eprintln!("{}", e);
        std::process::exit(1);
    });
    let mut o = std::io::stdout().lock();
    for (t, l) in &inf.log {
        let _ = writeln!(o, "{:02}:{:04.1} {}", (*t as u64) / 60, t % 60.0, l);
    }
}

enum Ctl {
    Req(Json, TcpStream),
}

fn control_thread(listener: TcpListener, secret: String, tx: mpsc::Sender<Ctl>) {
    for s in listener.incoming().flatten() {
        let (tx, secret) = (tx.clone(), secret.clone());
        std::thread::spawn(move || {
            let Ok(rd) = s.try_clone() else { return };
            let mut rd = BufReader::new(rd);
            let mut first = String::new();
            if rd.read_line(&mut first).unwrap_or(0) == 0 {
                return;
            }
            let ok = json::parse(first.trim()).ok().and_then(|j| j.get("auth").map(|a| a.as_string())).map_or(false, |a| a == secret);
            if !ok {
                return;
            }
            loop {
                let mut line = String::new();
                match rd.read_line(&mut line) {
                    Ok(0) | Err(_) => break,
                    Ok(_) => {
                        if let Ok(j) = json::parse(line.trim()) {
                            let Ok(w) = s.try_clone() else { break };
                            if tx.send(Ctl::Req(j, w)).is_err() {
                                break;
                            }
                        }
                    }
                }
            }
        });
    }
}

fn play(bytes: &[u8], args: &[String]) {
    let log = Log::Stdout;
    let bind = arg_val(args, "--bind").unwrap_or_else(|| "0.0.0.0".into());
    let udp: u16 = arg_val(args, "--udp").and_then(|v| v.parse().ok()).unwrap_or(7001);
    let ctl: u16 = arg_val(args, "--ctl").and_then(|v| v.parse().ok()).unwrap_or(7003);
    let cmdp: u16 = arg_val(args, "--cmd").and_then(|v| v.parse().ok()).unwrap_or(7004);
    let slot = arg_val(args, "--slot").and_then(|v| v.parse::<u8>().ok());
    let team = arg_val(args, "--team").and_then(|v| v.parse::<i64>().ok()).unwrap_or(0);
    let start = arg_val(args, "--start").and_then(|v| v.parse::<f64>().ok()).unwrap_or(0.0);
    let secret = arg_val(args, "--secret").or_else(|| std::env::var("T2R_MATCHD_SECRET").ok()).unwrap_or_else(|| "replay".into());
    let mut rp = Replay::load(bytes, slot, team, log.clone()).unwrap_or_else(|e| {
        eprintln!("{}", e);
        std::process::exit(1);
    });
    if args.iter().any(|a| a == "--wait") {
        rp.paused = true;
    }
    log.line(&format!(
        "replay: match {:08x}, map {}, mode '{}', {:.1} s; reviewer slot {}{}; udp {}:{}, control {}, commands {}",
        rp.meta.sid,
        rp.meta.map,
        rp.meta.mode,
        rp.dur,
        rp.spectator,
        rp.hidden.map(|h| format!(" (recorded slot {} not shown)", h)).unwrap_or_default(),
        bind,
        udp,
        ctl,
        cmdp
    ));

    let sock = UdpSocket::bind(format!("{}:{}", bind, udp)).expect("UDP bind");
    sock.set_read_timeout(Some(Duration::from_millis(1))).unwrap();
    let csock = UdpSocket::bind(format!("{}:{}", bind, cmdp)).expect("command port bind");
    csock.set_nonblocking(true).unwrap();
    let (tx, rx) = mpsc::channel::<Ctl>();
    {
        let l = TcpListener::bind(format!("{}:{}", bind, ctl)).expect("control bind");
        std::thread::spawn(move || control_thread(l, secret, tx));
    }

    let t0 = Instant::now();
    let clock = || 1000.0 + t0.elapsed().as_secs_f64();
    let mut buf = vec![0u8; 65536];
    let mut reviewer: Option<(SocketAddr, u32, u8)> = None; // address, relay sid, relay slot (the client's own framing)
    let mut started = false;
    let mut last = clock();
    let mut next_tick = clock();
    let mut next_status = clock();
    loop {
        for _ in 0..256 {
            match sock.recv_from(&mut buf) {
                Ok((n, addr)) => {
                    let d = &buf[..n];
                    let now = clock();
                    match d.first() {
                        Some(0x03) if n >= 5 => {
                            let mut r = vec![0x04];
                            r.extend_from_slice(&d[1..5]);
                            let _ = sock.send_to(&r, addr);
                        }
                        Some(0x00) if n >= 6 => {
                            // relay register: whatever slot the client's daemon gave it, this hub's reviewer slot is its own
                            let sid = u32::from_le_bytes(d[1..5].try_into().unwrap());
                            if reviewer.map(|r| r.0) != Some(addr) {
                                log.line(&format!("reviewer client {} (relay sid {:08x} slot {})", addr, sid, d[5]));
                            }
                            reviewer = Some((addr, sid, d[5]));
                            let _ = sock.send_to(&[0x01], addr);
                        }
                        Some(0x02) if n >= 7 => {
                            let sid = u32::from_le_bytes(d[1..5].try_into().unwrap());
                            if reviewer.map(|r| r.0) != Some(addr) {
                                log.line(&format!("reviewer client {} (relay sid {:08x} slot {}, first DATA)", addr, sid, d[5]));
                            }
                            reviewer = Some((addr, sid, d[5]));
                            if !started {
                                if let Some((_, ptype, _, _)) = matchd::wire::parse_header(&d[7..]) {
                                    if ptype == matchd::wire::HELLO {
                                        started = true;
                                        if start > 0.0 {
                                            rp.seek(start, now);
                                        }
                                        log.line("reviewer Hello: playback clock running");
                                    }
                                }
                            }
                            rp.reviewer_packet(&d[7..], now);
                        }
                        _ => {}
                    }
                }
                Err(e) if matches!(e.kind(), ErrorKind::WouldBlock | ErrorKind::TimedOut) => break,
                Err(_) => continue,
            }
        }
        // replay commands
        loop {
            match csock.recv_from(&mut buf) {
                Ok((n, addr)) => {
                    let cmd = String::from_utf8_lossy(&buf[..n]).to_string();
                    let now = clock();
                    let st = rp.command(cmd.trim(), now);
                    if !cmd.trim().starts_with("status") {
                        log.line(&format!("command '{}': {}", cmd.trim(), st));
                    }
                    let _ = csock.send_to(st.as_bytes(), addr);
                }
                Err(_) => break,
            }
        }
        // daemon control (a local daemon-rs forming the reviewer's match)
        while let Ok(Ctl::Req(req, mut w)) = rx.try_recv() {
            let op = req.get("op").map(|o| o.as_string()).unwrap_or_default();
            let sid = req.get("sid").cloned().unwrap_or(Json::Null);
            let rep = match op.as_str() {
                "ping" => Some(Json::obj(vec![("ev", Json::str("pong")), ("t", req.get("t").cloned().unwrap_or(Json::Null)), ("matches", Json::Int(1))])),
                "create" => Some(Json::obj(vec![("ev", Json::str("created")), ("sid", sid)])),
                "roster" => Some(Json::obj(vec![("ev", Json::str("roster")), ("sid", sid), ("ok", Json::Bool(true))])),
                "join" => Some(Json::obj(vec![("ev", Json::str("joined")), ("sid", sid), ("slot", req.get("slot").cloned().unwrap_or(Json::Null)), ("ok", Json::Bool(true))])),
                "end" => Some(Json::obj(vec![("ev", Json::str("ended")), ("sid", sid), ("ok", Json::Bool(true))])),
                "intstate" => Some(Json::obj(vec![("ev", Json::str("intstate")), ("sid", sid), ("ok", Json::Bool(true))])),
                "status" => Some(Json::obj(vec![("ev", Json::str("status")), ("matches", Json::Arr(vec![]))])),
                _ => None,
            };
            if op == "create" {
                log.line(&format!("daemon create: sid {}, map {} (recording map {})", req.get("sid").map(|v| v.dump()).unwrap_or_default(), req.get("map").map(|v| v.dump()).unwrap_or_default(), rp.meta.map));
            }
            if let Some(r) = rep {
                let _ = w.write_all(format!("{}\n", r.dump()).as_bytes());
            }
        }
        let now = clock();
        let dt = now - last;
        last = now;
        if started {
            rp.step(dt, now);
            rp.flush_due(now);
        }
        if now >= next_tick {
            if started {
                rp.tick(now);
            }
            next_tick += 1.0 / matchd::server::TICK_HZ;
            if now - next_tick > 0.25 {
                next_tick = now;
            }
        }
        if now >= next_status {
            next_status = now + 10.0;
            if started {
                log.line(&rp.status());
            }
        }
        if let Some((addr, sid, rslot)) = reviewer {
            for pkt in rp.out.drain(..) {
                let mut d = Vec::with_capacity(7 + pkt.len());
                d.push(0x02);
                d.extend_from_slice(&sid.to_le_bytes());
                d.push(0);
                d.push(rslot);
                d.extend_from_slice(&pkt);
                let _ = sock.send_to(&d, addr);
            }
        } else {
            rp.out.clear();
        }
    }
}
