//! t2r-relay process: one UDP socket on the daemon's port, the Relay of lib.rs on it, the daemon's status lines every 10 s.
//!
//! Run it next to a daemon started with T2R_UDP_RELAY=external (that daemon then binds only TCP on the same port number).
//! Environment (the daemon's names where the daemon has one):
//!   T2R_HOST (0.0.0.0), T2R_PORT (7001)            bind address and port (IPv4, as the daemon)
//!   T2R_UDP_MAX, T2R_UDP_PPS, T2R_UDP_BPS           datagram size cap, per-source rate (3000 pkt/s, 6 MB/s)
//!   T2R_RELAY_IDLE_S (600)                          a slot without a packet this long is dropped
//!   T2R_RELAY_STRICT (0)                            1 = relay only the sids listed in T2R_RELAY_SIDS
//!   T2R_RELAY_SIDS (relay-sids.txt)                 file of the running matches' sids, one hex sid per line; the daemon writes it
//!                                                   every second when strict (relay_sids_loop); re-read when it changes
//!   T2R_BIND_RETRY_S (30)                           a taken port is retried this long, then exit 3 (as the daemon)
//!   T2R_RELAY_LOG                                   log file (default stdout); T2R_RELAY_LOG_MB (8) rotation size, T2R_RELAY_LOG_KEEP (5)
//!   T2R_LOG_BURST (200), T2R_LOG_PER_S (40)         per-category log rate limit
//!   T2R_SIM_LAG / T2R_SIM_JITTER (ms), T2R_SIM_LOSS (%)   test only: delay / drop relayed packets;
//!   T2R_SIM_OFF_PATH                                file whose presence switches the sim off (default local/sim-off.txt next to the binary)

use std::io::ErrorKind;
use std::net::{Ipv4Addr, UdpSocket};
use std::panic::{catch_unwind, AssertUnwindSafe};
use std::time::{Duration, Instant, SystemTime, UNIX_EPOCH};
use t2r_relay::log::{Log, Sink};
use t2r_relay::{Cfg, Relay, Sim};

fn env(k: &str, d: &str) -> String {
    std::env::var(k).ok().filter(|v| !v.trim().is_empty()).unwrap_or_else(|| d.to_string())
}
fn envf(k: &str, d: f64) -> f64 {
    env(k, "").trim().parse().unwrap_or(d)
}

#[cfg(windows)]
mod sys {
    use std::io;
    use std::net::{Ipv4Addr, UdpSocket};
    use std::os::windows::io::{AsRawSocket, FromRawSocket};

    #[repr(C)]
    struct SockaddrIn {
        family: u16,
        port: u16,
        addr: [u8; 4],
        zero: [u8; 8],
    }
    #[link(name = "ws2_32")]
    extern "system" {
        fn WSAStartup(ver: u16, data: *mut u8) -> i32;
        fn socket(af: i32, ty: i32, proto: i32) -> usize;
        fn setsockopt(s: usize, level: i32, name: i32, val: *const i8, len: i32) -> i32;
        fn getsockopt(s: usize, level: i32, name: i32, val: *mut i8, len: *mut i32) -> i32;
        fn bind(s: usize, addr: *const SockaddrIn, len: i32) -> i32;
        fn closesocket(s: usize) -> i32;
        fn WSAGetLastError() -> i32;
    }
    const SOL_SOCKET: i32 = 0xffff;
    const SO_EXCLUSIVEADDRUSE: i32 = !4; // ~SO_REUSEADDR
    const SO_SNDBUF: i32 = 0x1001;
    const SO_RCVBUF: i32 = 0x1002;

    /// The daemon's bind_exclusive: SO_EXCLUSIVEADDRUSE before bind (with SO_REUSEADDR a second process could take the port and
    /// split the relay).
    pub fn bind_udp(ip: Ipv4Addr, port: u16) -> io::Result<UdpSocket> {
        unsafe {
            let mut wsa = [0u8; 512];
            WSAStartup(0x0202, wsa.as_mut_ptr());
            let s = socket(2 /* AF_INET */, 2 /* SOCK_DGRAM */, 17 /* IPPROTO_UDP */);
            if s == !0usize {
                return Err(io::Error::from_raw_os_error(WSAGetLastError()));
            }
            let one: i32 = 1;
            setsockopt(s, SOL_SOCKET, SO_EXCLUSIVEADDRUSE, &one as *const i32 as *const i8, 4);
            let sa = SockaddrIn { family: 2, port: port.to_be(), addr: ip.octets(), zero: [0; 8] };
            if bind(s, &sa, std::mem::size_of::<SockaddrIn>() as i32) != 0 {
                let e = io::Error::from_raw_os_error(WSAGetLastError());
                closesocket(s);
                return Err(e);
            }
            Ok(UdpSocket::from_raw_socket(s as u64))
        }
    }
    pub fn buffers(sock: &UdpSocket, rcv: i32, snd: i32) -> (i32, i32) {
        let s = sock.as_raw_socket() as usize;
        unsafe {
            setsockopt(s, SOL_SOCKET, SO_RCVBUF, &rcv as *const i32 as *const i8, 4);
            setsockopt(s, SOL_SOCKET, SO_SNDBUF, &snd as *const i32 as *const i8, 4);
            let (mut r, mut w, mut l1, mut l2) = (0i32, 0i32, 4i32, 4i32);
            getsockopt(s, SOL_SOCKET, SO_RCVBUF, &mut r as *mut i32 as *mut i8, &mut l1);
            getsockopt(s, SOL_SOCKET, SO_SNDBUF, &mut w as *mut i32 as *mut i8, &mut l2);
            (r, w)
        }
    }
}

#[cfg(unix)]
mod sys {
    use std::io;
    use std::net::{Ipv4Addr, SocketAddrV4, UdpSocket};
    use std::os::unix::io::AsRawFd;
    extern "C" {
        fn setsockopt(fd: i32, level: i32, name: i32, val: *const std::ffi::c_void, len: u32) -> i32;
        fn getsockopt(fd: i32, level: i32, name: i32, val: *mut std::ffi::c_void, len: *mut u32) -> i32;
    }
    /// std binds without SO_REUSEADDR: a second process on the port fails with EADDRINUSE (the daemon's POSIX bind sets
    /// SO_REUSEADDR, which only matters between two sockets that both set it).
    pub fn bind_udp(ip: Ipv4Addr, port: u16) -> io::Result<UdpSocket> {
        UdpSocket::bind(SocketAddrV4::new(ip, port))
    }
    pub fn buffers(sock: &UdpSocket, rcv: i32, snd: i32) -> (i32, i32) {
        let fd = sock.as_raw_fd();
        unsafe {
            setsockopt(fd, 1, 8 /* SO_RCVBUF */, &rcv as *const i32 as *const _, 4);
            setsockopt(fd, 1, 7 /* SO_SNDBUF */, &snd as *const i32 as *const _, 4);
            let (mut r, mut w, mut l1, mut l2) = (0i32, 0i32, 4u32, 4u32);
            getsockopt(fd, 1, 8, &mut r as *mut i32 as *mut _, &mut l1);
            getsockopt(fd, 1, 7, &mut w as *mut i32 as *mut _, &mut l2);
            (r, w)
        }
    }
}

fn bind_exclusive(log: &mut Log, ip: Ipv4Addr, port: u16) -> UdpSocket {
    let retry = envf("T2R_BIND_RETRY_S", 30.0);
    let t0 = Instant::now();
    let mut next = 1.0;
    loop {
        match sys::bind_udp(ip, port) {
            Ok(s) => {
                if t0.elapsed().as_secs_f64() > 0.3 {
                    log.log("relay", &format!("BIND UDP {}:{} ok after {:.1}s of retries", ip, port, t0.elapsed().as_secs_f64()));
                }
                return s;
            }
            Err(e) => {
                let el = t0.elapsed().as_secs_f64();
                if el >= retry {
                    log.log("relay", &format!("FATAL UDP {}:{} already in use after {:.0}s (is the daemon's own UDP relay still on? T2R_UDP_RELAY=external): {}", ip, port, retry, e));
                    std::process::exit(3);
                }
                if el >= next {
                    log.log("relay", &format!("BIND UDP {}:{} busy ({}); retrying for up to {:.0}s more", ip, port, e, retry - el));
                    next = el + 5.0;
                }
                std::thread::sleep(Duration::from_millis(250));
            }
        }
    }
}

/// The strict-mode sid list (hex, one per line; '#' comments). None = unreadable (the caller keeps the last list).
fn read_sids(path: &str) -> Option<std::collections::HashSet<u32>> {
    let s = std::fs::read_to_string(path).ok()?;
    Some(
        s.lines()
            .map(|l| l.split('#').next().unwrap_or("").trim())
            .filter(|l| !l.is_empty())
            .filter_map(|l| u32::from_str_radix(l.trim_start_matches("0x"), 16).ok())
            .collect(),
    )
}

fn main() {
    let mut log = match std::env::var("T2R_RELAY_LOG").ok().filter(|p| !p.trim().is_empty()) {
        Some(p) => Log::file(&p, envf("T2R_RELAY_LOG_MB", 8.0), envf("T2R_RELAY_LOG_KEEP", 5.0) as u32),
        None => Log::new(Sink::Stdout),
    };
    let host: Ipv4Addr = env("T2R_HOST", "0.0.0.0").parse().unwrap_or_else(|_| {
        eprintln!("T2R_HOST must be an IPv4 address");
        std::process::exit(2)
    });
    let port: u16 = env("T2R_PORT", "7001").parse().unwrap_or_else(|_| {
        eprintln!("T2R_PORT must be a port number");
        std::process::exit(2)
    });
    let cfg = Cfg::from_env();
    let sids_path = env("T2R_RELAY_SIDS", "relay-sids.txt");
    let sock = bind_exclusive(&mut log, host, port);
    // bursts (a host's ~450 packets / s per peer, several peers at once) queue in the kernel: 8 MB receive, 4 MB send
    let (rcv, snd) = sys::buffers(&sock, 8 * 1024 * 1024, 4 * 1024 * 1024);
    log.log("relay", &format!(
        "t2r-relay {}: UDP {}:{} | max {} B, {:.0} pkt/s + {:.1} MB/s per source, slot idle {:.0} s, strict {}{}",
        env!("CARGO_PKG_VERSION"),
        host,
        port,
        cfg.udp_max,
        cfg.pps,
        cfg.bps / 1e6,
        cfg.idle_s,
        cfg.strict,
        if cfg.strict { format!(" (sids from {})", sids_path) } else { String::new() }
    ));
    log.log("UDP LISTEN", &format!("{}:{}", host, port));
    log.log("UDP", &format!("socket buffers: rcv {} snd {} bytes", rcv, snd));

    let mut relay = Relay::new(cfg, log);
    relay.sock_stats = format!("sockbuf rcv {} KB snd {} KB", rcv / 1024, snd / 1024);
    let (lag, jit, loss) = (envf("T2R_SIM_LAG", 0.0), envf("T2R_SIM_JITTER", 0.0), envf("T2R_SIM_LOSS", 0.0));
    if lag > 0.0 || jit > 0.0 || loss > 0.0 {
        let off = std::env::var("T2R_SIM_OFF_PATH")
            .ok()
            .map(std::path::PathBuf::from)
            .or_else(|| std::env::current_exe().ok().and_then(|e| e.parent().map(|d| d.join("local").join("sim-off.txt"))));
        let seed = SystemTime::now().duration_since(UNIX_EPOCH).map(|d| d.as_nanos() as u64).unwrap_or(7);
        relay.log.log("SIM", &format!("lag {:.0} ms + jitter {:.0} ms, loss {}%", lag, jit, loss));
        relay.sim = Some(Sim::new(lag, jit, loss, off, seed));
    }

    // wall-clock seconds, advanced by the monotonic clock (a clock step never stalls the buckets / slot ages)
    let wall0 = SystemTime::now().duration_since(UNIX_EPOCH).map(|d| d.as_secs_f64()).unwrap_or(0.0);
    let m0 = Instant::now();
    let clock = || wall0 + m0.elapsed().as_secs_f64();
    let mut buf = vec![0u8; 65536];
    let mut timeout = Duration::from_millis(20);
    let _ = sock.set_read_timeout(Some(timeout));
    let (mut next_status, mut next_sids) = (clock() + 10.0, clock());
    let mut sids_mtime: Option<SystemTime> = None;
    let mut sids_warned = 0.0f64;
    let mut recv_errs = 0u64;
    loop {
        match sock.recv_from(&mut buf) {
            Ok((n, addr)) => {
                let now = clock();
                let d = &buf[..n];
                if catch_unwind(AssertUnwindSafe(|| relay.handle(d, addr, now))).is_err() {
                    relay.fwd.clear();
                    relay.direct.clear();
                    relay.panicked(addr);
                }
                send_out(&sock, &mut relay, d);
            }
            Err(e) if matches!(e.kind(), ErrorKind::WouldBlock | ErrorKind::TimedOut) => {}
            Err(e) if e.kind() == ErrorKind::ConnectionReset => {} // Windows: ICMP port unreachable of a closed peer, the socket stays usable
            Err(e) => {
                recv_errs += 1;
                if recv_errs <= 20 || recv_errs % 1000 == 0 {
                    relay.log.log("UDP-ERR", &format!("{:?} (#{})", e.to_string(), recv_errs));
                }
            }
        }
        let now = clock();
        if relay.sim.is_some() {
            for (d, to) in relay.sim_due(now) {
                if sock.send_to(&d, to).is_err() {
                    relay.send_failed();
                }
            }
            let want = match relay.sim.as_ref().and_then(|s| s.next_due()) {
                Some(due) => Duration::from_secs_f64((due - now).clamp(0.001, 0.02)),
                None => Duration::from_millis(20),
            };
            if (want.as_secs_f64() - timeout.as_secs_f64()).abs() > 0.0005 {
                timeout = want;
                let _ = sock.set_read_timeout(Some(timeout));
            }
        }
        if relay.cfg.strict && now >= next_sids {
            next_sids = now + 1.0;
            let mt = std::fs::metadata(&sids_path).and_then(|m| m.modified()).ok();
            if mt.is_some() && mt != sids_mtime {
                if let Some(s) = read_sids(&sids_path) {
                    sids_mtime = mt;
                    relay.strict_sids = s;
                }
            } else if mt.is_none() && now - sids_warned > 60.0 {
                sids_warned = now;
                relay.log.log("relay", &format!("strict mode: {} missing - every sid is refused until the daemon writes it", sids_path));
            }
        }
        if now >= next_status {
            next_status = now + 10.0;
            relay.status();
        }
    }
}

fn send_out(sock: &UdpSocket, relay: &mut Relay, d: &[u8]) {
    for i in 0..relay.direct.len() {
        let (b, n, a) = relay.direct[i];
        if let Err(e) = sock.send_to(&b[..n], a) {
            relay.direct_failed(&e, a);
        }
    }
    relay.direct.clear();
    let fwd = std::mem::take(&mut relay.fwd);
    for &t in &fwd {
        if sock.send_to(d, t).is_err() {
            relay.send_failed();
        }
    }
    relay.fwd = fwd;
    relay.fwd.clear();
}

