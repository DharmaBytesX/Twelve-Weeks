//! matchd process: UDP socket + daemon control link (TCP) around server::Server.
//!
//! Environment (same names as the Python matchd):
//!   T2R_MATCHD_SECRET     control link secret (required)
//!   T2R_MATCHD_BIND       UDP bind address (default 0.0.0.0); T2R_MATCHD_CTL_BIND control bind (default = T2R_MATCHD_BIND)
//!   T2R_MATCHD_UDP        UDP port (default 7001); T2R_MATCHD_CTL control port (default 7003)
//!   T2R_MATCHD_ITEMSPOTS  path of tools/ext/itemspots.h (default: itemspots.h next to the binary, then ../ext/itemspots.h)
//!   T2R_MATCHD_DURATION   match length when the daemon sends none (default 900)
//!   T2R_MATCHD_STATE_HZ   State relay cap per player (default 30; 0 = forward every State, as the Python)
//!                         (175-byte State matches only: a packed match, 52 / 72, forwards every State)
//!   T2R_MATCHD_BUNDLE     0 = a 72 match sends each State on its own instead of one Bundle per link per pass
//!
//! Threads: the main thread owns the Server (UDP receive, 60 Hz tick, control replies); one thread accepts control links and
//! one thread per link reads its lines and hands them to the main thread.

use matchd::json::{self, Json};
use matchd::log::Log;
use matchd::loot::load_itemspots;
use matchd::rng::Rng;
use matchd::server::{Server, TICK_HZ};
use std::collections::HashMap;
use std::io::{BufRead, BufReader, ErrorKind, Read, Write};
use std::net::{SocketAddr, TcpListener, TcpStream, UdpSocket};
use std::panic::{catch_unwind, AssertUnwindSafe};
use std::sync::mpsc;
use std::time::{Duration, Instant};

enum Ctl {
    /// a linked control connection; `ro` = read-only (the fra1 replay pull job): replies only, no queued or pushed daemon lines
    Link(u64, TcpStream, bool),
    Req(u64, Result<Json, String>),
    Gone(u64),
}

fn env(k: &str, d: &str) -> String {
    std::env::var(k).ok().filter(|v| !v.is_empty()).unwrap_or_else(|| d.to_string())
}

/// Constant-time compare (hmac.compare_digest in the Python).
fn same_secret(a: &str, b: &str) -> bool {
    let (a, b) = (a.as_bytes(), b.as_bytes());
    let mut d = (a.len() ^ b.len()) as u8;
    for i in 0..a.len().max(b.len()) {
        d |= a.get(i).copied().unwrap_or(0) ^ b.get(i).copied().unwrap_or(0);
    }
    d == 0
}

fn link_thread(id: u64, stream: TcpStream, secret: String, tx: mpsc::Sender<Ctl>, log: Log) {
    let peer = stream.peer_addr().map(|a| a.to_string()).unwrap_or_default();
    let _ = stream.set_read_timeout(Some(Duration::from_secs(10)));
    let mut rd = BufReader::new(match stream.try_clone() {
        Ok(s) => s,
        Err(_) => return,
    });
    let mut first = String::new();
    let hello = match rd.by_ref().take(64 * 1024).read_line(&mut first) {
        Ok(n) if n > 0 => json::parse(first.trim()).ok(),
        _ => None,
    };
    let ok = hello.as_ref().and_then(|j| j.get("auth").map(|a| a.as_string())).map(|a| !secret.is_empty() && same_secret(&a, &secret)).unwrap_or(false);
    if !ok {
        log.line(&format!("control: bad auth from {}", peer));
        return;
    }
    // {"auth", "ro": true}: a reader (the replay pull job), never the daemon: it must not take the daemon's queued lines (match results)
    let ro = hello.as_ref().and_then(|j| j.get("ro")).map_or(false, |v| matches!(v, Json::Bool(true)));
    log.line(&format!("control: {} linked from {}", if ro { "reader" } else { "daemon" }, peer));
    let _ = stream.set_read_timeout(None);
    if tx.send(Ctl::Link(id, stream, ro)).is_err() {
        return;
    }
    loop {
        let mut line = String::new();
        match rd.by_ref().take(1 << 20).read_line(&mut line) {
            Ok(0) | Err(_) => break,
            Ok(_) => {
                let t = line.trim();
                if t.is_empty() {
                    continue;
                }
                if tx.send(Ctl::Req(id, json::parse(t))).is_err() {
                    break;
                }
            }
        }
    }
    let _ = tx.send(Ctl::Gone(id));
}

#[cfg(target_os = "linux")]
fn big_buffers(sock: &UdpSocket) {
    use std::os::unix::io::AsRawFd;
    extern "C" {
        fn setsockopt(fd: i32, level: i32, name: i32, val: *const std::ffi::c_void, len: u32) -> i32;
    }
    let v: i32 = 8 << 20;
    for name in [8 /* SO_RCVBUF */, 7 /* SO_SNDBUF */] {
        unsafe {
            setsockopt(sock.as_raw_fd(), 1 /* SOL_SOCKET */, name, &v as *const i32 as *const _, 4);
        }
    }
}

#[cfg(not(target_os = "linux"))]
fn big_buffers(_sock: &UdpSocket) {}

fn find_itemspots() -> String {
    if let Ok(p) = std::env::var("T2R_MATCHD_ITEMSPOTS") {
        return p;
    }
    if let Ok(exe) = std::env::current_exe() {
        let p = exe.with_file_name("itemspots.h");
        if p.is_file() {
            return p.to_string_lossy().into_owned();
        }
    }
    "../ext/itemspots.h".into()
}

fn main() {
    let log = Log::Stdout;
    let secret = env("T2R_MATCHD_SECRET", "");
    if secret.is_empty() {
        eprintln!("T2R_MATCHD_SECRET is required");
        std::process::exit(2);
    }
    let host = env("T2R_MATCHD_BIND", "0.0.0.0");
    let udp_port: u16 = env("T2R_MATCHD_UDP", "7001").parse().expect("T2R_MATCHD_UDP");
    let ctl_port: u16 = env("T2R_MATCHD_CTL", "7003").parse().expect("T2R_MATCHD_CTL");
    let ctl_host = env("T2R_MATCHD_CTL_BIND", &host);
    let state_hz: f64 = env("T2R_MATCHD_STATE_HZ", "30").parse().unwrap_or(30.0);
    let isp_path = find_itemspots();
    let itemspots = std::fs::read_to_string(&isp_path).map(|s| load_itemspots(&s)).unwrap_or_default();
    let mut srv = Server::new(&secret, itemspots, Rng::from_entropy(), log.clone(), state_hz);
    srv.default_duration = env("T2R_MATCHD_DURATION", "900").parse().unwrap_or(900.0);

    let sock = UdpSocket::bind(format!("{}:{}", host, udp_port)).expect("UDP bind");
    big_buffers(&sock);
    sock.set_read_timeout(Some(Duration::from_millis(1))).unwrap();
    let ctl = TcpListener::bind(format!("{}:{}", ctl_host, ctl_port)).expect("control bind");
    log.line(&format!(
        "matchd (rust): udp {}:{}, control {}:{}, state cap {} Hz, item spot maps {:?}",
        host,
        udp_port,
        ctl_host,
        ctl_port,
        state_hz,
        srv.itemspots.keys().collect::<Vec<_>>()
    ));

    let (tx, rx) = mpsc::channel::<Ctl>();
    {
        let (secret, log) = (secret.clone(), log.clone());
        std::thread::spawn(move || {
            let mut id = 0u64;
            for s in ctl.incoming().flatten() {
                id += 1;
                let (tx, secret, log) = (tx.clone(), secret.clone(), log.clone());
                std::thread::spawn(move || link_thread(id, s, secret, tx, log));
            }
        });
    }

    let t0 = Instant::now();
    let clock = || 1000.0 + t0.elapsed().as_secs_f64();
    let mut links: HashMap<u64, TcpStream> = HashMap::new();
    let mut readers: HashMap<u64, TcpStream> = HashMap::new();
    let mut buf = vec![0u8; 65536];
    let period = 1.0 / TICK_HZ;
    let mut next_tick = clock();
    let guard = |srv: &mut Server, what: &str, f: &mut dyn FnMut(&mut Server)| {
        if catch_unwind(AssertUnwindSafe(|| f(srv))).is_err() {
            srv.counters.panics += 1;
            srv.log.line(&format!("PANIC in {} (caught, the server keeps running)", what));
        }
    };
    loop {
        // UDP: up to 512 datagrams per round, then everything else
        for _ in 0..512 {
            match sock.recv_from(&mut buf) {
                Ok((n, addr)) => {
                    let now = clock();
                    let d = &buf[..n];
                    guard(&mut srv, "datagram", &mut |s| s.datagram(d, addr, now));
                }
                Err(e) if matches!(e.kind(), ErrorKind::WouldBlock | ErrorKind::TimedOut) => break,
                Err(_) => continue, // Windows: ICMP port unreachable comes back as a reset on a later receive; the socket stays usable
            }
        }
        let now = clock();
        guard(&mut srv, "flush", &mut |s| s.flush_due(now));
        send_all(&sock, &mut srv);
        // control link
        while let Ok(c) = rx.try_recv() {
            match c {
                Ctl::Link(id, s, true) => {
                    readers.insert(id, s);
                }
                Ctl::Link(id, s, false) => {
                    links.insert(id, s);
                    srv.linked = true;
                    let lines: Vec<String> = srv.outbox.drain(..).collect();
                    write_lines(&mut links, Some(id), &lines);
                }
                Ctl::Req(id, r) if readers.contains_key(&id) => {
                    // a reader may only list recordings
                    let rep = match r {
                        Ok(req) if req.get("op").map(|o| o.as_string()).as_deref() == Some("rec_list") => {
                            let now = clock();
                            let mut rep = None;
                            guard(&mut srv, "control", &mut |s| rep = s.control(&req, now));
                            rep
                        }
                        Ok(_) => Some(Json::obj(vec![("ev", Json::str("error")), ("why", Json::str("read-only link: rec_list only"))])),
                        Err(e) => Some(Json::obj(vec![("ev", Json::str("error")), ("why", Json::Str(e))])),
                    };
                    if let Some(r) = rep {
                        write_lines(&mut readers, Some(id), &[r.dump()]);
                    }
                }
                Ctl::Req(id, r) => {
                    let now = clock();
                    let mut rep = None;
                    match r {
                        Ok(req) => guard(&mut srv, "control", &mut |s| rep = s.control(&req, now)),
                        Err(e) => rep = Some(Json::obj(vec![("ev", Json::str("error")), ("why", Json::Str(e))])),
                    }
                    if let Some(r) = rep {
                        write_lines(&mut links, Some(id), &[r.dump()]);
                    }
                }
                Ctl::Gone(id) => {
                    links.remove(&id);
                    readers.remove(&id);
                }
            }
            srv.linked = !links.is_empty();
        }
        // tick
        let now = clock();
        if now >= next_tick {
            guard(&mut srv, "tick", &mut |s| s.tick(now));
            next_tick += period;
            if now - next_tick > 1.0 {
                next_tick = now;
            }
        }
        send_all(&sock, &mut srv);
        if !srv.emit_q.is_empty() {
            let lines: Vec<String> = srv.emit_q.drain(..).collect();
            if links.is_empty() {
                srv.outbox.extend(lines);
            } else {
                write_lines(&mut links, None, &lines);
            }
            srv.linked = !links.is_empty();
        }
    }
}

fn send_all(sock: &UdpSocket, srv: &mut Server) {
    for (addr, d) in srv.udp_out.drain(..) {
        let _ = sock.send_to(&d, addr);
    }
}

/// Write lines to one link (Some(id)) or to every link; a link that fails is dropped.
fn write_lines(links: &mut HashMap<u64, TcpStream>, only: Option<u64>, lines: &[String]) {
    let mut dead = Vec::new();
    for (id, s) in links.iter_mut() {
        if only.map(|o| o != *id).unwrap_or(false) {
            continue;
        }
        let mut blob = String::new();
        for l in lines {
            blob.push_str(l);
            blob.push('\n');
        }
        if s.write_all(blob.as_bytes()).is_err() {
            dead.push(*id);
        }
    }
    for id in dead {
        links.remove(&id);
    }
}

#[allow(dead_code)]
fn _addr_type_check(_: SocketAddr) {}
