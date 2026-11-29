//! The Python relay tests (tools/tests/test_server_hardening.py "UDP relay" + the 03 pong regression) on the Rust relay,
//! plus the table limits and the sim queue.

use std::net::SocketAddr;
use t2r_relay::log::Log;
use t2r_relay::{Cfg, Relay, Sim, RELAY_MAX, TABLE_MAX};

fn a(s: &str) -> SocketAddr {
    s.parse().unwrap()
}
const SID: u32 = 0xABCD_EF01;

fn relay(cfg: Cfg) -> Relay {
    Relay::new(cfg, Log::new(t2r_relay::log::Sink::Null))
}
fn hello(r: &mut Relay, from: SocketAddr, slot: u8, now: f64) {
    let mut d = vec![0u8];
    d.extend(SID.to_le_bytes());
    d.push(slot);
    r.handle(&d, from, now);
}
fn dat(r: &mut Relay, from: SocketAddr, src: u8, dst: u8, body: &[u8], now: f64) -> Vec<u8> {
    let mut d = vec![2u8];
    d.extend(SID.to_le_bytes());
    d.extend([src, dst]);
    d.extend(body);
    r.handle(&d, from, now);
    d
}
fn take(r: &mut Relay) -> Vec<SocketAddr> {
    r.direct.clear();
    std::mem::take(&mut r.fwd)
}

#[test]
fn data_goes_to_the_destination_slot_only() {
    let mut r = relay(Cfg::default());
    let (a0, a1, a2) = (a("10.0.0.1:1000"), a("10.0.0.2:2000"), a("10.0.0.3:3000"));
    hello(&mut r, a0, 0, 100.0);
    hello(&mut r, a1, 1, 100.0);
    hello(&mut r, a2, 2, 100.0);
    assert_eq!(r.direct.len(), 3, "each HELLO answered with one ack");
    assert_eq!(&r.direct[0].0[..r.direct[0].1], &[1u8]);
    take(&mut r);
    dat(&mut r, a0, 0, 1, b"T2RO\x00\x00\x05xxxx", 100.1);
    assert_eq!(take(&mut r), vec![a1]);
    dat(&mut r, a0, 0, 0xFF, b"T2RO\x00\x00\x05xxxx", 100.2);
    let mut b = take(&mut r);
    b.sort();
    let mut want = vec![a1, a2];
    want.sort();
    assert_eq!(b, want, "broadcast reaches everyone but the source");
}

#[test]
fn duplicates_and_reordering_pass_through() {
    let mut r = relay(Cfg::default());
    let (a0, a2) = (a("10.0.0.1:1000"), a("10.0.0.3:3000"));
    hello(&mut r, a0, 0, 1.0);
    hello(&mut r, a2, 2, 1.0);
    take(&mut r);
    let mut got = 0;
    for n in [3u8, 1, 1, 2] {
        dat(&mut r, a0, 0, 2, &[b'T', b'2', b'R', b'O', 0, 0, 5, n], 1.1);
        got += take(&mut r).len();
    }
    assert_eq!(got, 4);
}

#[test]
fn slot_theft_refused_hello_rebinds() {
    let mut r = relay(Cfg::default());
    let (a0, a2, thief) = (a("10.0.0.1:1000"), a("10.0.0.3:3000"), a("66.6.6.6:9"));
    hello(&mut r, a0, 0, 1.0);
    hello(&mut r, a2, 2, 1.0);
    take(&mut r);
    dat(&mut r, thief, 0, 2, b"x", 2.0);
    assert!(take(&mut r).is_empty());
    assert_eq!(r.slots.get(SID, 0).unwrap().0, a0);
    assert_eq!(r.counters.get("hijack-refused"), 1);
    // the same IP on a new port (a NAT rebind) may take its slot with DATA
    dat(&mut r, a("10.0.0.1:1001"), 0, 2, b"x", 2.1);
    assert_eq!(r.slots.get(SID, 0).unwrap().0, a("10.0.0.1:1001"));
    // another IP after the rebind window may too (a silent client came back from elsewhere)
    dat(&mut r, thief, 0, 2, b"x", 2.1 + 5.5);
    assert_eq!(r.slots.get(SID, 0).unwrap().0, thief);
    hello(&mut r, a0, 0, 8.0);
    assert_eq!(r.slots.get(SID, 0).unwrap().0, a0, "a HELLO rebinds the slot (client restart)");
}

#[test]
fn oversized_and_fuzz() {
    let mut r = relay(Cfg::default());
    r.handle(&[2u8; 5000], a("10.0.0.1:1"), 1.0);
    assert_eq!(r.counters.get("oversized"), 1);
    let mut r = relay(Cfg::default());
    let mut x: u64 = 7;
    let mut rnd = || {
        x ^= x << 13;
        x ^= x >> 7;
        x ^= x << 17;
        x
    };
    let sizes = [0usize, 1, 2, 5, 6, 7, 8, 13, 14, 40, 300];
    for i in 0..20000 {
        let n = sizes[(rnd() % sizes.len() as u64) as usize];
        let mut d: Vec<u8> = (0..n).map(|_| rnd() as u8).collect();
        if n > 0 && rnd() % 10 < 6 {
            d[0] = [0u8, 2, 3, 4, 0xff][(rnd() % 5) as usize];
        }
        let from: SocketAddr = format!("9.9.9.{}:{}", rnd() % 250, 1 + rnd() % 65534).parse().unwrap();
        r.handle(&d, from, 1000.0 + i as f64 * 0.01);
        r.fwd.clear();
        r.direct.clear();
    }
}

#[test]
fn flood_is_rate_limited_others_unaffected() {
    let cfg = Cfg { pps: 100.0, bps: 1_000_000.0, ..Cfg::default() };
    let mut r = relay(cfg);
    let ka = [3u8, 0, 0, 0, 1];
    for _ in 0..1000 {
        r.handle(&ka, a("5.5.5.5:5"), 2000.0);
    }
    let lim = r.counters.get("rate-limited");
    assert!(lim > 600, "a flooding source is rate limited ({} dropped)", lim);
    r.direct.clear();
    r.handle(&ka, a("6.6.6.6:6"), 2000.0);
    assert!(r.direct.iter().any(|d| d.2 == a("6.6.6.6:6")), "other sources are not affected by the flood");
    r.handle(&ka, a("5.5.5.5:5"), 2010.0);
    assert!(r.direct.iter().any(|d| d.2 == a("5.5.5.5:5")), "the flooder recovers after it stops");
}

#[test]
fn strict_refuses_unknown_sids() {
    let mut r = relay(Cfg { strict: true, ..Cfg::default() });
    hello(&mut r, a("10.0.0.1:1"), 0, 1.0);
    assert_eq!(r.counters.get("unknown-sid"), 1);
    assert!(r.direct.is_empty());
    r.strict_sids.insert(SID);
    hello(&mut r, a("10.0.0.1:1"), 0, 1.0);
    assert_eq!(r.direct.len(), 1);
}

#[test]
fn keepalive_pong_is_04_plus_seq() {
    // regression (Python): a rewrite once dropped the 04 byte and the game showed 'Cannot reach game servers'
    let mut r = relay(Cfg::default());
    r.handle(&[3, 7, 0, 0, 0], a("127.0.0.1:5555"), 1.0);
    assert_eq!(&r.direct[0].0[..r.direct[0].1], &[4u8, 7, 0, 0, 0]);
    // and keepalives reach the other keepalive sockets, not the sender
    r.direct.clear();
    r.handle(&[3, 8, 0, 0, 0], a("127.0.0.1:5556"), 1.1);
    assert_eq!(take(&mut r), vec![a("127.0.0.1:5555")]);
    // a keepalive silent for over 15 s gets nothing
    r.handle(&[3, 9, 0, 0, 0], a("127.0.0.1:5557"), 1.1 + 16.0);
    assert_eq!(take(&mut r), Vec::<SocketAddr>::new());
}

#[test]
fn short_03_and_unknown_ops_use_the_gameplay_table() {
    let mut r = relay(Cfg::default());
    r.handle(&[0x42, 1], a("1.1.1.1:1"), 1.0);
    r.handle(&[3, 1], a("1.1.1.2:1"), 1.0); // 03 shorter than 5: the gameplay branch (as the Python)
    assert_eq!(take(&mut r), vec![a("1.1.1.1:1")]);
    assert!(r.direct.is_empty());
    r.handle(&[], a("1.1.1.3:1"), 1.0);
    assert_eq!(r.counters.get("malformed"), 1);
}

#[test]
fn tables_are_bounded() {
    let mut r = relay(Cfg::default());
    for i in 0..(TABLE_MAX + 50) {
        let from: SocketAddr = format!("7.{}.{}.1:9", i / 250, i % 250).parse().unwrap();
        r.handle(&[0x42], from, 1.0 + i as f64 * 1e-4);
        r.fwd.clear();
    }
    assert!(r.gp.len() <= TABLE_MAX);
    let mut r = relay(Cfg::default());
    for i in 0..(RELAY_MAX as u32 + 10) {
        let mut d = vec![0u8];
        d.extend(i.to_le_bytes());
        d.push(0);
        let from: SocketAddr = format!("8.{}.{}.{}:9", i / 65536 % 250, i / 250 % 250, i % 250).parse().unwrap();
        r.handle(&d, from, 5.0);
        r.direct.clear();
    }
    assert!(r.slots.len() <= RELAY_MAX, "slots {}", r.slots.len());
    assert_eq!(r.counters.get("relay-evicted"), 1);
}

#[test]
fn idle_slots_pruned() {
    let mut r = relay(Cfg::default());
    hello(&mut r, a("10.0.0.1:1"), 0, 1.0);
    hello(&mut r, a("10.0.0.2:1"), 1, 1.0);
    assert_eq!(r.slots.len(), 2);
    r.prune(1.0 + 700.0);
    assert_eq!(r.slots.len(), 0);
}

#[test]
fn sim_delays_and_drops() {
    let mut r = relay(Cfg::default());
    r.sim = Some(Sim::new(100.0, 0.0, 0.0, None, 1));
    let (a0, a1) = (a("10.0.0.1:1"), a("10.0.0.2:1"));
    hello(&mut r, a0, 0, 1.0);
    hello(&mut r, a1, 1, 1.0);
    let d = dat(&mut r, a0, 0, 1, b"payload", 1.0);
    assert!(r.fwd.is_empty(), "a sim packet is held, not forwarded at once");
    assert!(r.sim_due(1.05).is_empty());
    let due = r.sim_due(1.11);
    assert_eq!(due, vec![(d, a1)]);
    let mut r = relay(Cfg::default());
    r.sim = Some(Sim::new(0.0, 0.0, 100.0, None, 1));
    hello(&mut r, a0, 0, 1.0);
    hello(&mut r, a1, 1, 1.0);
    dat(&mut r, a0, 0, 1, b"x", 1.0);
    assert!(r.fwd.is_empty() && r.sim_due(5.0).is_empty(), "100 % loss drops it");
}

#[test]
fn status_lines() {
    let (log, lines) = Log::capture();
    let mut r = Relay::new(Cfg::default(), log);
    let (a0, a1) = (a("10.0.0.1:1"), a("10.0.0.2:1"));
    hello(&mut r, a0, 0, 1.0);
    hello(&mut r, a1, 1, 1.0);
    dat(&mut r, a0, 0, 1, b"T2RO\x00\x00\x05xxxx", 1.0);
    r.handle(&[2u8; 5000], a0, 1.0);
    r.status();
    let l = lines.lock().unwrap().join("\n");
    for want in ["RELAY-HELLO ('10.0.0.1', 1) sid=abcdef01 slot=0", "EVT relay-hello abcdef01 slot 0", "UDP-HEALTH in 4 pkts", "UDP-DROPS {'oversized': 1}", "RELAY-STATS abcdef01 0->1:1", "RELAY-TYPES 0->1 t05 18B:1", "RELAY-STATUS slots 2 in 1 sids"] {
        assert!(l.contains(want), "missing {:?} in\n{}", want, l);
    }
}
