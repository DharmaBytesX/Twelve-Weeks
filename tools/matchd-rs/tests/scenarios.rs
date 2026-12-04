//! Port of tools/tests/test_matchd.py: fake winmm clients speak the client side of the session protocol (Hello / Welcome /
//! State with the reliable event block / AnimCmd) through the relay framing; a fake clock drives everything.
//! Plus the State rate cap checks (new in the Rust server).

use matchd::channel::{Event, EventChannel};
use matchd::game::MSG_SRVSPN;
use matchd::json::{self, Json};
use matchd::log::Log;
use matchd::loot::{self, MSG_CLOOT, MSG_ISPOT, MSG_MEDKIT};
use matchd::rng::Rng;
use matchd::server::Server;
use matchd::wire as W;
use std::collections::BTreeMap;
use std::net::SocketAddr;
use std::sync::{Arc, Mutex};

fn state_body(pos: [f32; 3], hp: f32, events: &[u8]) -> Vec<u8> {
    let mut f = vec![0u8; W::STATE_FIXED];
    for i in 0..3 {
        f[4 * i..4 * i + 4].copy_from_slice(&pos[i].to_le_bytes());
    }
    f[61..65].copy_from_slice(&hp.to_le_bytes());
    f[W::STATE_EVBYTES_OFF..W::STATE_EVBYTES_OFF + 2].copy_from_slice(&(events.len() as u16).to_le_bytes());
    f.extend_from_slice(events);
    f
}

fn death(victim: u8, killer: u8) -> Vec<u8> {
    let mut v = vec![0u8; 9];
    v.push(victim);
    v.push(killer);
    v
}

struct Client {
    sid: u32,
    slot: u8,
    name: String,
    addr: SocketAddr,
    chan: EventChannel,
    welcomed: bool,
    your: u8,
    roster: BTreeMap<u8, (u8, u8, String)>, // slot -> (active, team, name)
    events: Vec<Event>,
    states: BTreeMap<u8, ([f64; 3], f64, usize)>,
    state_count: BTreeMap<u8, usize>,
    anims: Vec<(u8, Vec<u8>)>,
    rejects: Vec<u8>,
    seq: u32,
    now: f64,
    /// States whose eventBytes did not match bodyLen - 175 (the real client would ignore their block)
    bad_blocks: usize,
    /// States whose sequence was not newer than the last one of that sender (the real client's PushState drops them)
    dups: usize,
    last_seq: BTreeMap<u8, u32>,
    /// (time, header sender) of every State received
    state_log: Vec<(f64, u8)>,
    pos: [f32; 3],
    hp: f32,
    flag: u8, // an action byte (fixed[28]) to test the cap's flag bypass
}

impl Client {
    fn new(sid: u32, slot: u8, name: &str) -> Client {
        Client {
            sid,
            slot,
            name: name.into(),
            addr: format!("10.0.0.{}:{}", slot, 40000 + slot as u16).parse().unwrap(),
            chan: EventChannel::new(),
            welcomed: false,
            your: 0,
            roster: BTreeMap::new(),
            events: vec![],
            states: BTreeMap::new(),
            state_count: BTreeMap::new(),
            anims: vec![],
            rejects: vec![],
            seq: 0,
            now: 0.0,
            bad_blocks: 0,
            dups: 0,
            last_seq: BTreeMap::new(),
            state_log: vec![],
            pos: [0.0; 3],
            hp: 100.0,
            flag: 0,
        }
    }
    fn frame(&self, body: &[u8]) -> Vec<u8> {
        let mut d = vec![0x02];
        d.extend_from_slice(&self.sid.to_le_bytes());
        d.push(self.slot);
        d.push(0);
        d.extend_from_slice(body);
        d
    }
    fn raw(&mut self, srv: &mut Server, now: f64, ptype: u8, body: &[u8]) {
        self.seq += 1;
        let pkt = W::packet(ptype, self.slot, self.seq, body);
        let d = self.frame(&pkt);
        srv.datagram(&d, self.addr, now);
    }
    fn join(&mut self, srv: &mut Server, now: f64) {
        let mut h = vec![0x00];
        h.extend_from_slice(&self.sid.to_le_bytes());
        h.push(self.slot);
        srv.datagram(&h, self.addr, now);
        let mut body = self.name.as_bytes().to_vec();
        body.resize(24, 0);
        let mut look = b"abby-look".to_vec();
        look.resize(40, 0);
        body.extend_from_slice(&look);
        self.raw(srv, now, W::HELLO, &body);
    }
    fn event(&mut self, now: f64, etype: u8, data: &[u8], target: u8) {
        self.chan.queue(etype, self.slot, target, data, now);
    }
    fn send_state(&mut self, srv: &mut Server, now: f64) {
        let blk = self.chan.write_block(now);
        let mut b = state_body(self.pos, self.hp, &blk);
        b[28] = self.flag;
        self.raw(srv, now, W::STATE, &b);
    }
    fn recv(&mut self, d: &[u8]) {
        if d[0] == 0x01 {
            return;
        }
        assert!(d[0] == 2 && d[5] == 0 && d[6] == self.slot, "bad frame {:?}", &d[..7]);
        let pkt = &d[7..];
        let (_v, ptype, sender, seq) = W::parse_header(pkt).unwrap();
        let body = &pkt[W::HDR_LEN..];
        match ptype {
            W::WELCOME | W::ROSTER => {
                let (your, ro) = W::parse_roster(body);
                self.roster = ro.into_iter().map(|(s, a, t, n, _)| (s, (a, t, n))).collect();
                if ptype == W::WELCOME {
                    self.welcomed = true;
                    self.your = your;
                }
            }
            W::REJECT => self.rejects.push(body[0]),
            W::STATE => {
                assert!(body.len() >= W::STATE_FIXED);
                if W::STATE_FIXED + W::rd_u16(body, W::STATE_EVBYTES_OFF) as usize != body.len() {
                    self.bad_blocks += 1;
                }
                assert_ne!(sender, self.slot, "a client drops a State carrying its own slot");
                if self.last_seq.get(&sender).map_or(false, |&l| (seq.wrapping_sub(l) as i32) <= 0) {
                    self.dups += 1;
                }
                self.last_seq.insert(sender, seq);
                self.state_log.push((self.now, sender));
                let (p, hp) = W::state_info(body).unwrap();
                let ev = W::state_events(body).to_vec();
                self.states.insert(sender, (p, hp, ev.len()));
                *self.state_count.entry(sender).or_insert(0) += 1;
                // the event block is per link: it rides in whichever State the server sends (forwarded, duplicate or marker carrier)
                if !ev.is_empty() {
                    let e = self.chan.read_block(&ev);
                    self.events.extend(e);
                }
            }
            W::ANIMCMD => self.anims.push((sender, body.to_vec())),
            _ => {}
        }
    }
    fn got(&self, etype: u8) -> Vec<&Event> {
        self.events.iter().filter(|e| e.0 == etype).collect()
    }
}

struct World {
    t: f64,
    srv: Server,
    sid: u32,
    c: BTreeMap<u8, Client>,
    log: Arc<Mutex<Vec<String>>>,
}

impl World {
    /// n players in slots 1..=n (slot 0 not seated: a smaller lobby, which is legal - every slot is a player now)
    fn new(n: u8, mode: &str, lives: i64, duration: f64, spawns: i64, seed: u64, state_hz: f64) -> World {
        let slots: Vec<u8> = (1..=n).collect();
        World::seats(&slots, mode, lives, duration, spawns, seed, state_hz)
    }
    /// players in exactly these slots (team = slot & 1)
    fn seats(slots: &[u8], mode: &str, lives: i64, duration: f64, spawns: i64, seed: u64, state_hz: f64) -> World {
        let log = Arc::new(Mutex::new(Vec::new()));
        let mut srv = Server::new("s3cret", BTreeMap::new(), Rng::new(seed), Log::Capture(log.clone()), state_hz);
        srv.itemspots = loot_table();
        let sid = 0x1234ABCD;
        let roster: Vec<String> = slots.iter().map(|s| format!("\"{}\": {{\"name\": \"P{}\", \"team\": {}}}", s, s, s % 2)).collect();
        let req = json::parse(&format!(
            "{{\"op\": \"create\", \"sid\": {}, \"roster\": {{{}}}, \"map\": 19, \"spawns\": {}, \"mode\": \"{}\", \"lives\": {}, \"duration\": {}}}",
            sid,
            roster.join(", "),
            spawns,
            mode,
            lives,
            duration
        ))
        .unwrap();
        let rep = srv.control(&req, 1000.0).unwrap();
        assert_eq!(rep.get("ev"), Some(&Json::str("created")));
        let c = slots.iter().map(|&s| (s, Client::new(sid, s, &format!("P{}", s)))).collect();
        World { t: 1000.0, srv, sid, c, log }
    }
    fn std(n: u8) -> World {
        World::new(n, "", 20, 900.0, 8, 1, 0.0)
    }
    fn m(&self) -> &matchd::game::Match {
        &self.srv.matches[&self.sid]
    }
    fn mm(&mut self) -> &mut matchd::game::Match {
        self.srv.matches.get_mut(&self.sid).unwrap()
    }
    fn pump(&mut self) {
        let out: Vec<_> = self.srv.udp_out.drain(..).collect();
        for (addr, d) in out {
            for c in self.c.values_mut() {
                if c.addr == addr {
                    c.now = self.t;
                    c.recv(&d);
                }
            }
        }
    }
    fn join(&mut self, s: u8) {
        let t = self.t;
        let mut c = self.c.remove(&s).unwrap();
        c.join(&mut self.srv, t);
        self.c.insert(s, c);
    }
    fn join_all(&mut self) {
        let k: Vec<u8> = self.c.keys().copied().collect();
        for s in k {
            self.join(s);
        }
        self.pump();
    }
    fn ev(&mut self, s: u8, etype: u8, data: &[u8], target: u8) {
        let t = self.t;
        self.c.get_mut(&s).unwrap().event(t, etype, data, target);
    }
    fn run(&mut self, secs: f64) {
        self.run_step(secs, 1.0 / 60.0, true);
    }
    fn run_step(&mut self, secs: f64, step: f64, states: bool) {
        let end = self.t + secs;
        while self.t < end {
            self.t += step;
            if states {
                let k: Vec<u8> = self.c.keys().copied().collect();
                for s in k {
                    let t = self.t;
                    let mut c = self.c.remove(&s).unwrap();
                    if c.welcomed {
                        c.send_state(&mut self.srv, t);
                    }
                    self.c.insert(s, c);
                }
            }
            let t = self.t;
            self.srv.tick(t);
            self.pump();
        }
    }
    fn results(&self) -> Vec<Json> {
        self.srv.outbox.iter().map(|l| json::parse(l).unwrap()).collect()
    }
    fn logged(&self, pat: &str) -> bool {
        self.log.lock().unwrap().iter().any(|l| l.contains(pat))
    }
}

fn loot_table() -> BTreeMap<i64, Vec<loot::SpotDef>> {
    BTreeMap::new()
}

fn grant_of(e: &Event) -> (u64, u8, u8) {
    (W::rd_u64(&e.3, 0), e.3[8], e.3[9])
}

// ---------------------------------------------------------------- units
#[test]
fn units() {
    assert_eq!(W::ROSTER_LEN, if W::MAX_SLOTS == 9 { 605 } else { 538 });
    assert_eq!(W::PROTO_VERSION, if W::MAX_SLOTS == 9 { 43 } else { 42 });
    assert_eq!(W::server_state(&[]).len(), 175);
    let mut r: u64 = 0xCBF29CE484222325;
    for &c in b"player" {
        r = (r ^ c as u64).wrapping_mul(0x100000001B3);
    }
    assert_eq!(W::fnv64("player"), r);
    let mut ch = EventChannel::new();
    ch.queue(7, 1, 0xFF, b"abc", 1.0);
    let b1 = ch.write_block(1.0);
    let mut want = vec![0u8, 1];
    want.extend_from_slice(&1u32.to_le_bytes());
    want.extend_from_slice(&[7, 1, 0xFF, 3]);
    want.extend_from_slice(b"abc");
    assert_eq!(b1, want, "event block layout");
    assert_eq!(ch.write_block(1.05), vec![0, 0], "no resend inside 0.1 s");
    assert_eq!(ch.write_block(1.11)[1], 1, "resend after 0.1 s");
    let b = ch.write_block(6.2);
    assert!(b[1] == 0 && ch.expired == 1, "expired after 5 s");
    let mut rx = EventChannel::new();
    assert_eq!(rx.read_block(&b1), vec![(7, 1, 0xFF, b"abc".to_vec())]);
    assert_eq!(rx.acks, vec![1]);
    assert!(rx.read_block(&b1).is_empty() && rx.acks == vec![1, 1], "duplicate acked again, not delivered");
    let mut tx2 = EventChannel::new();
    tx2.queue(1, 0, 0xFF, b"", 1.0);
    tx2.write_block(1.0);
    let mut ack = vec![1u8];
    ack.extend_from_slice(&1u32.to_le_bytes());
    ack.push(0);
    tx2.read_block(&ack);
    assert!(tx2.pending.is_empty(), "ack removes the pending event");
    assert_eq!(loot::mix(0), 0xE220A8397B1DCDAF, "splitmix64 finaliser");
    for k in 0..8u8 {
        for n in -1..5i64 {
            let d = loot::mk_delay_s(k, n);
            assert!((loot::MK_MIN_S..loot::MK_MIN_S + loot::MK_SPAN_S).contains(&d));
        }
    }
    let fills = (0..10).flat_map(|si| (0..100).map(move |n| (si, n))).filter(|&(si, n)| loot::isp_filled(0xDEADBEEF, si, n)).count();
    assert!((600..=800).contains(&fills), "item spot fill rate ~70 % ({})", fills);
    // itemspots.h parse (the real header when the checkout has it)
    let here = std::path::Path::new(env!("CARGO_MANIFEST_DIR")).join("../ext/itemspots.h");
    if let Ok(src) = std::fs::read_to_string(&here) {
        let tab = loot::load_itemspots(&src);
        let key = "map 19 (capitol-shops): ";
        let want: usize = src.split(key).nth(1).and_then(|r| r.split(' ').next()).and_then(|n| n.parse().ok()).unwrap();
        assert_eq!(tab.get(&19).map(|v| v.len()), Some(want), "capitol-shops spot count");
        assert!((tab[&19][0].pos[0] + 67.562).abs() < 1e-3);
        // every map the header lists is parsed with its own count
        for part in src.split("static const isp_spot_t ").skip(1) {
            let hdr = part.lines().next().unwrap();
            if let (Some(m), Some(c)) = (hdr.split("// map ").nth(1), hdr.split("): ").nth(1)) {
                let mi: i64 = m.split(' ').next().unwrap().parse().unwrap();
                let cnt: usize = c.split(' ').next().unwrap().parse().unwrap();
                if tab.contains_key(&mi) {
                    assert_eq!(tab[&mi].len(), cnt, "map {} spot count", mi);
                }
            }
        }
    }
}

#[test]
fn json_roundtrip() {
    let v = json::parse(r#"{"op": "create", "sid": 77, "t": 5.5, "roster": {"1": {"name": "Aé\"", "team": 1}}, "x": [1, -2, null, true]}"#).unwrap();
    assert_eq!(v.get("sid").unwrap().as_i64(), Some(77));
    assert_eq!(v.get("roster").unwrap().get("1").unwrap().get("name").unwrap().as_string(), "A\u{e9}\"");
    let back = json::parse(&v.dump()).unwrap();
    assert_eq!(back, v);
    assert!(json::parse("{\"a\": }").is_err());
    assert!(json::parse(&"[".repeat(200)).is_err(), "deep nesting refused");
}

// ---------------------------------------------------------------- session
#[test]
fn join_and_relay() {
    let mut w = World::std(3);
    w.join(1);
    w.join(2);
    w.pump();
    assert!(w.c[&1].welcomed && w.c[&1].your == 1 && w.c[&2].welcomed && w.c[&2].your == 2, "Welcome carries the relay slot");
    let a = &w.c[&1];
    assert_eq!(a.roster[&0].0, 0, "roster: slot 0 inactive");
    assert!(a.roster[&1].0 == 1 && a.roster[&2].0 == 1 && a.roster[&2].1 == 0, "both active, team from the daemon");
    assert_eq!(a.roster[&1].2, "P1", "roster name from the daemon");
    w.c.get_mut(&1).unwrap().pos = [5.0, 1.0, -3.0];
    w.run(0.2);
    let st = w.c[&2].states.get(&1).copied().unwrap();
    assert!((st.0[0] - 5.0).abs() < 1e-6 && st.2 <= 2, "A's State relayed to B (B's own empty block only)");
    assert!(!w.c[&2].states.contains_key(&0), "the server sends no State of its own while others carry its block");
    w.ev(1, 0x50, b"hello", 0xFF);
    w.run(0.2);
    assert!(w.c[&2].events.iter().any(|e| e.0 == 0x50 && e.1 == 1 && e.3 == b"hello"), "broadcast event delivered (sender kept)");
    assert_eq!(w.c[&2].got(0x50).len(), 1, "delivered once despite resends");
    assert!(w.m().peers.values().all(|q| q.chan.pending.is_empty()), "acks drain the server's pending events");
    w.ev(1, 0x51, b"x", 2);
    w.run(0.2);
    assert!(!w.c[&2].got(0x51).is_empty() && w.c[&1].got(0x51).is_empty(), "targeted event to slot 2 only");
    {
        let t = w.t;
        let mut a = w.c.remove(&1).unwrap();
        a.raw(&mut w.srv, t, W::ANIMCMD, &[1u8; 30]);
        w.c.insert(1, a);
    }
    w.pump();
    assert_eq!(w.c[&2].anims.last().map(|x| x.0), Some(1), "AnimCmd forwarded with sender slot");
    w.join(3);
    w.pump();
    assert!(w.c[&3].welcomed && w.c[&1].roster[&3].0 == 1, "late joiner welcomed, roster broadcast");
    // reject paths
    let mut x = Client::new(w.sid, 5, "X");
    x.join(&mut w.srv, w.t);
    w.c.insert(5, x);
    w.pump();
    assert!(!w.c[&5].welcomed, "slot outside the roster gets no welcome");
    w.c.remove(&5);
    let v = Client::new(w.sid, 4, "V");
    w.mm().roster.insert(4, matchd::game::RosterEntry { name: Some("V".into()), team: Some(0) });
    let mut h = vec![0x00];
    h.extend_from_slice(&w.sid.to_le_bytes());
    h.push(4);
    let t = w.t;
    w.srv.datagram(&h, v.addr, t);
    let mut pkt = W::header_v(W::HELLO, 4, 1, 41);
    let mut nm = b"V".to_vec();
    nm.resize(64, 0);
    pkt.extend_from_slice(&nm);
    let d = v.frame(&pkt);
    w.srv.datagram(&d, v.addr, t);
    w.c.insert(4, v);
    w.pump();
    assert_eq!(w.c[&4].rejects, vec![W::REJECT_VERSION], "protocol 41 rejected");
    // hijack
    let before = w.srv.counters.refused;
    let mut d = vec![0x02];
    d.extend_from_slice(&w.sid.to_le_bytes());
    d.extend_from_slice(&[1, 0]);
    d.extend_from_slice(&W::packet(W::STATE, 1, 9, &state_body([0.0; 3], 100.0, &[])));
    w.srv.datagram(&d, "6.6.6.6:1".parse().unwrap(), t);
    assert_eq!(w.srv.counters.refused, before + 1, "DATA for a live slot from another address refused");
    d[6] = 2;
    let aaddr = w.c[&1].addr;
    w.srv.datagram(&d, aaddr, t);
    assert_eq!(w.srv.counters.refused, before + 2, "DATA to a slot other than 0 refused");
    w.srv.datagram(b"\x03abcd", "1.2.3.4:5".parse().unwrap(), t);
    assert_eq!(w.srv.udp_out.last().unwrap(), &("1.2.3.4:5".parse().unwrap(), b"\x04abcd".to_vec()), "region ping echoed");
    w.srv.udp_out.clear();
    // timeout
    w.c.remove(&4);
    w.c.get_mut(&3).unwrap().welcomed = false;
    w.run(10.0);
    assert!(w.m().peers.contains_key(&3) && w.c[&1].roster[&3].0 != 0, "peer silent 10 s still kept");
    w.run(2.5);
    assert!(!w.m().peers.contains_key(&3) && w.c[&1].roster[&3].0 == 0, "silent peer dropped after 12 s");
}

#[test]
fn timer_and_respawn() {
    let mut w = World::std(2);
    w.join_all();
    w.run(2.05);
    let syncs = w.c[&1].got(W::EV_TIMER_SYNC);
    assert!(syncs.len() >= 2, "timer sync about every second ({})", syncs.len());
    let d = &syncs.last().unwrap().3;
    let (run, rem, dur) = (d[0], W::rd_f32(d, 1), W::rd_f32(d, 5));
    assert!(run == 1 && dur == 900.0 && 896.0 < rem && rem < 899.5 && d[9] == 20 && d[10] == 20, "sync: running, 900 s, 20/20 ({})", rem);
    w.c.get_mut(&2).unwrap().hp = 0.0;
    w.ev(2, W::EV_DEATH, &death(2, 1), 0xFF);
    w.run(0.3);
    assert!(w.m().ss[2].dead, "victim's own death marks the slot dead");
    w.ev(2, W::EV_RESPAWN_REQ, &[], 0xFF);
    w.run(0.3);
    let g = w.c[&1].got(W::EV_RESPAWN_GRANT);
    assert!(g.len() == 1 && (grant_of(g[0]).1, grant_of(g[0]).2) == (2, 0), "grant broadcast: slot 2, team byte 0");
    let names: Vec<u64> = (1..=8).map(|i| W::fnv64(&format!("to1-spawn-point-{}", i))).collect();
    assert!(names.contains(&grant_of(g[0]).0), "grant names to1-spawn-point-1..8");
    assert_eq!(w.m().lives, [19, 20], "life charged to team 0");
    w.c.get_mut(&2).unwrap().hp = 100.0;
    w.ev(2, W::EV_RESPAWN_REQ, &[], 0xFF);
    w.run(0.3);
    assert_eq!(w.c[&1].got(W::EV_RESPAWN_GRANT).len(), 1, "second request inside the cooldown ignored");
    w.run(2.5);
    w.ev(2, W::EV_RESPAWN_REQ, &[], 0xFF);
    w.run(0.3);
    assert!(w.c[&1].got(W::EV_RESPAWN_GRANT).len() == 2 && w.m().lives == [19, 20], "grant without a recorded death: no charge");
    w.ev(1, W::EV_PING, &W::ping(1234, 0xFFFF, 0), 0xFF);
    w.run(0.2);
    let pr: Vec<_> = w.c[&1].got(W::EV_PING).into_iter().filter(|e| e.3[6] == 1).collect();
    assert!(!pr.is_empty() && W::rd_u32(&pr[0].3, 0) == 1234, "ping answered by slot 0");
}

#[test]
fn elimination() {
    let mut w = World::new(2, "", 1, 900.0, 8, 1, 0.0);
    w.join_all();
    w.run(0.5);
    w.c.get_mut(&2).unwrap().hp = 0.0;
    w.ev(2, W::EV_DEATH, &death(2, 1), 0xFF);
    w.run(0.3);
    w.ev(2, W::EV_RESPAWN_REQ, &[], 0xFF);
    w.run(0.3);
    assert_eq!(w.m().lives, [0, 1], "last life of team 0 spent");
    w.run(0.2);
    assert!(w.m().over.is_none(), "team 0 player alive again (grace): no elimination");
    w.run(3.0);
    w.ev(2, W::EV_DEATH, &death(2, 1), 0xFF);
    w.run(0.3);
    w.ev(2, W::EV_RESPAWN_REQ, &[], 0xFF);
    w.run(0.2);
    assert_eq!(w.c[&1].got(W::EV_RESPAWN_GRANT).len(), 1, "no lives: respawn denied");
    w.run(1.0);
    let over = w.c[&1].got(W::EV_MATCH_OVER);
    assert!(w.m().over == Some(1) && !over.is_empty() && over[0].3[0] as i8 == 1, "team 0 eliminated -> team 1 wins");
    let r = w.results();
    assert!(r.last().unwrap().get("ev") == Some(&Json::str("result")) && r.last().unwrap().get("winner") == Some(&Json::Int(1)), "result queued");
    w.run(21.0);
    assert!(!w.srv.matches.contains_key(&w.sid) && w.results().last().unwrap().get("ev") == Some(&Json::str("closed")), "closed 20 s after the end");
}

#[test]
fn time_up() {
    let mut w = World::new(2, "", 20, 3.0, 8, 1, 0.0);
    w.join_all();
    w.run(1.0);
    w.c.get_mut(&1).unwrap().hp = 0.0;
    w.ev(1, W::EV_DEATH, &death(1, 2), 0xFF);
    w.run(2.5);
    assert_eq!(w.m().over, Some(0), "time up, lives equal: team with fewer dead wins");
    let mut w2 = World::new(2, "", 20, 2.0, 8, 1, 0.0);
    w2.join_all();
    w2.run(2.5);
    assert_eq!(w2.m().over, Some(2), "time up, all equal -> draw");
}

fn spn_table(n: u8, first: u8, rows: &[[f32; 5]], map: u8) -> Vec<u8> {
    let mut b = vec![1u8, map, n, first, rows.len() as u8];
    for r in rows {
        for v in r {
            b.extend_from_slice(&v.to_le_bytes());
        }
    }
    b
}

#[test]
fn spawn_picker() {
    let mut w = World::std(4);
    w.join_all();
    let rows: Vec<[f32; 5]> = [0.0, 40.0, 80.0, 120.0].iter().map(|&x| [x, 0.0, 0.0, 0.0, 1.0]).collect();
    w.ev(1, MSG_SRVSPN, &spn_table(4, 1, &rows, 19), 0);
    w.c.get_mut(&1).unwrap().pos = [0.0, 0.0, 0.0];
    w.c.get_mut(&3).unwrap().pos = [5.0, 0.0, 0.0];
    w.c.get_mut(&2).unwrap().pos = [60.0, 0.0, 0.0];
    w.c.get_mut(&4).unwrap().pos = [65.0, 0.0, 0.0];
    w.run(0.5);
    assert_eq!(w.m().picker.n, 4, "spawner table taken");
    for s in [1u8, 3] {
        w.ev(s, MSG_SRVSPN, &[2, 4, 0, 1 << 3, 0, 0, 0], 0);
    }
    w.run(0.3);
    w.c.get_mut(&2).unwrap().hp = 0.0;
    w.ev(2, W::EV_DEATH, &death(2, 1), 0xFF);
    w.run(0.3);
    w.ev(2, W::EV_RESPAWN_REQ, &[], 0xFF);
    w.run(1.5);
    let g = w.c[&1].got(W::EV_RESPAWN_GRANT);
    let pick = g.last().and_then(|e| (1..=4).find(|i| W::fnv64(&format!("to1-spawn-point-{}", i)) == grant_of(e).0));
    assert_eq!(pick, Some(3), "pick: far from the enemies and not the spawner they see");
    assert!(w.logged("spawn pick: slot 2"), "pick logged");
}

#[test]
fn spawn_picker_many() {
    let mut w = World::std(2);
    w.join_all();
    let n = 55u8;
    let rows: Vec<[f32; 5]> = (0..n).map(|i| [i as f32 * 3.0, 0.0, 0.0, 0.0, 1.0]).collect();
    let mut first = 1usize;
    while first <= n as usize {
        let k = 9.min(n as usize - first + 1);
        w.ev(1, MSG_SRVSPN, &spn_table(n, first as u8, &rows[first - 1..first - 1 + k], 12), 0);
        first += 9;
    }
    w.run(0.5);
    assert_eq!(w.m().picker.n, 55, "55-spawner table from 7 chunks");
    let nb = (n as usize + 7) / 8;
    let mut rep = vec![2u8, n, 1];
    let mut seen = vec![0u8; nb];
    seen[39 / 8] |= 1 << (39 % 8);
    rep.extend_from_slice(&seen);
    rep.extend(std::iter::repeat(0).take(3 * nb));
    w.ev(1, MSG_SRVSPN, &rep, 0);
    w.run(0.3);
    let t1 = w.m().team_of(1) as usize;
    assert!(w.m().picker.seen_until[t1][40] > 0.0 && w.m().picker.seen_until[t1][39] == 0.0, "bit 39 = spawner 40");
}

#[test]
fn loot_flow() {
    let mut w = World::new(3, "", 20, 900.0, 8, 7, 0.0);
    w.mm().loot.set_spots(vec![loot::SpotDef::plain([0.0, 0.0, 0.0]), loot::SpotDef::plain([100.0, 0.0, 0.0])]);
    w.join(1);
    w.join(2);
    w.pump();
    w.run(0.5);
    let seed = w.m().loot.isp_seed;
    let seeds: Vec<_> = w.c[&1].got(MSG_ISPOT).into_iter().filter(|e| e.3[0] == 1).collect();
    let cl: Vec<_> = w.c[&1].got(MSG_CLOOT).into_iter().filter(|e| e.3[0] == 1).collect();
    assert!(!seeds.is_empty() && !cl.is_empty() && W::rd_u32(&seeds[0].3, 1) == seed, "seeds from slot 0");
    w.run(10.0);
    {
        let m = w.mm();
        m.loot.isp[0].rolls = 1;
        m.loot.isp[0].held = true;
    }
    w.ev(1, MSG_ISPOT, &[2, 0, 0], 0xFF);
    w.run(0.2);
    w.c.get_mut(&2).unwrap().pos = [2.0, 0.0, 0.0];
    w.run(0.1);
    w.ev(2, MSG_ISPOT, &[2, 0, 0], 0xFF);
    w.run(1.2);
    let grants: Vec<Vec<u8>> = w.c[&2].got(MSG_ISPOT).into_iter().filter(|e| e.3[0] == 3).map(|e| e.3.clone()).collect();
    assert!(!grants.is_empty() && grants.iter().all(|g| g == &vec![3, 0, 0, 1]), "first claimer (slot 1) wins");
    assert!(grants.len() >= 3, "grant sent 3 times + again for the late claim");
    w.c.get_mut(&1).unwrap().pos = [500.0, 0.0, 0.0];
    w.run(0.1);
    w.ev(1, MSG_ISPOT, &[2, 1, 0], 0xFF);
    w.run(0.5);
    assert!(!w.c[&2].got(MSG_ISPOT).iter().any(|e| e.3[..2] == [3, 1]), "claim from far away dropped");
    w.ev(2, MSG_MEDKIT, &[2, 1, 0xFF], 0xFF);
    w.run(0.3);
    w.join(3);
    w.pump();
    w.run(4.0);
    let t_isp: Vec<Vec<u8>> = w.c[&3].got(MSG_ISPOT).into_iter().filter(|e| e.3[0] == 4).map(|e| e.3.clone()).collect();
    let t_mk: Vec<Vec<u8>> = w.c[&3].got(MSG_MEDKIT).into_iter().filter(|e| e.3[0] == 4).map(|e| e.3.clone()).collect();
    assert!(!t_isp.is_empty() && t_isp[0][1] == 2 && t_isp[0][2..5] == [1, 0, 2] && (50..=60).contains(&t_isp[0][5]), "item spot table {:?}", t_isp.first());
    assert!(!t_mk.is_empty() && t_mk[0][1] == 2 && t_mk[0][2..5] == [0, 0xFF, 3] && t_mk[0][6..9] == [0, 0xFF, 2], "medkit table {:?}", t_mk.first());
}

#[test]
fn same_sid_new_match() {
    let mut w = World::std(2);
    w.join_all();
    w.run(1.0);
    assert!(w.m().running, "first match live");
    let t = w.t;
    let rep = w.srv.control(&json::parse(&format!(r#"{{"op": "create", "sid": {}, "gen": 0, "roster": {{"1": {{"name": "P1", "team": 1}}, "2": {{"name": "P2", "team": 0}}}}, "map": 19}}"#, w.sid)).unwrap(), t);
    assert_eq!(rep.unwrap().get("again"), Some(&Json::Bool(true)), "same gen: update in place");
    assert!(w.m().running);
    w.srv.outbox.clear();
    w.srv.control(&json::parse(&format!(r#"{{"op": "create", "sid": {}, "gen": 7, "roster": {{"1": {{"name": "P1", "team": 1}}, "2": {{"name": "P2", "team": 0}}}}, "map": 6}}"#, w.sid)).unwrap(), t);
    assert!(!w.m().running && w.m().map_idx == 6, "new gen: a new match");
    assert!(w.results().iter().any(|e| e.get("ev") == Some(&Json::str("closed")) && e.get("gen") == Some(&Json::Int(0))), "old close carries its own gen");
    assert!(!w.srv.addr.keys().any(|k| k.0 == w.sid), "old relay addresses dropped");
}

#[test]
fn control_requests() {
    let mut srv = Server::new("k", BTreeMap::new(), Rng::new(1), Log::Null, 30.0);
    let p = srv.control(&json::parse(r#"{"op": "ping", "t": 5}"#).unwrap(), 1.0).unwrap();
    assert_eq!(p, json::parse(r#"{"ev": "pong", "t": 5, "matches": 0}"#).unwrap());
    let c = srv.control(&json::parse(r#"{"op": "create", "sid": 77, "roster": {"1": {"name": "A", "team": 1}}}"#).unwrap(), 1.0).unwrap();
    assert_eq!(c.get("ev"), Some(&Json::str("created")));
    assert!(srv.matches.contains_key(&77));
    srv.control(&json::parse(r#"{"op": "end", "sid": 77, "winner": 1}"#).unwrap(), 2.0);
    let r = json::parse(srv.outbox.last().unwrap()).unwrap();
    assert!(r.get("ev") == Some(&Json::str("result")) && r.get("winner") == Some(&Json::Int(1)));
    let s = srv.control(&json::parse(r#"{"op": "status"}"#).unwrap(), 2.0).unwrap();
    assert_eq!(s.get("matches").map(|m| matches!(m, Json::Arr(v) if v.len() == 1)), Some(true));
    let e = srv.control(&json::parse(r#"{"op": "nope"}"#).unwrap(), 2.0).unwrap();
    assert_eq!(e.get("ev"), Some(&Json::str("error")));
}

// ---------------------------------------------------------------- VOICE 0x05 (the ext's own voice socket)
#[test]
fn voice_socket_forwards_unreliable() {
    let mut srv = Server::new("k", BTreeMap::new(), Rng::new(1), Log::Null, 30.0);
    srv.control(&json::parse(r#"{"op": "create", "sid": 9, "roster": {"0": {"name": "A", "team": 0}, "1": {"name": "B", "team": 1}}}"#).unwrap(), 1.0);
    let sid = 9u32.to_le_bytes();
    let a_game: SocketAddr = "10.0.0.1:5000".parse().unwrap();
    let b_game: SocketAddr = "10.0.0.2:5000".parse().unwrap();
    let a_voice: SocketAddr = "10.0.0.1:6000".parse().unwrap();
    let b_voice: SocketAddr = "10.0.0.2:6000".parse().unwrap();
    let hello = |slot: u8| { let mut h = vec![0x00]; h.extend_from_slice(&sid); h.push(slot); h };
    let voice = |src: u8, dst: u8, pl: &[u8]| { let mut v = vec![0x05]; v.extend_from_slice(&sid); v.push(src); v.push(dst); v.extend_from_slice(pl); v };
    // a voice bind before the game Hello (no relay address yet) is refused
    srv.datagram(&voice(0, 0xFF, &[]), a_voice, 1.0);
    assert!(srv.udp_out.is_empty(), "no bind ack without the game address");
    srv.datagram(&hello(0), a_game, 1.0);
    srv.datagram(&hello(1), b_game, 1.0);
    srv.udp_out.clear();
    // binds from the same IPs as the game addresses: acked
    srv.datagram(&voice(0, 0xFF, &[]), a_voice, 1.1);
    srv.datagram(&voice(1, 0xFF, &[]), b_voice, 1.1);
    assert_eq!(srv.udp_out, vec![(a_voice, vec![0x06]), (b_voice, vec![0x06])]);
    srv.udp_out.clear();
    // A -> B goes to B's voice socket as sent
    let pkt = voice(0, 1, &[0x11, 1, 0, 1, 0, 9, 9, 9]);
    srv.datagram(&pkt, a_voice, 1.2);
    assert_eq!(srv.udp_out, vec![(b_voice, pkt.clone())]);
    srv.udp_out.clear();
    // another IP speaking for slot 0, or a slot outside the roster: refused
    srv.datagram(&pkt, "10.0.0.9:6000".parse().unwrap(), 1.3);
    srv.datagram(&voice(0, 5, &[1, 2, 3]), a_voice, 1.3);
    assert!(srv.udp_out.is_empty(), "forged / unknown target refused");
    // the budget caps a flood
    for _ in 0..1000 {
        srv.datagram(&pkt, a_voice, 1.5);
    }
    assert!(srv.udp_out.len() <= 400, "flood capped ({})", srv.udp_out.len());
    // the voice packets never reach the match's game channel
    assert_eq!(srv.matches[&9].stats.relayed_events, 0);
}

// ---------------------------------------------------------------- new: State rate cap
#[test]
fn state_cap_halves_60hz() {
    let mut w = World::new(3, "", 20, 900.0, 8, 1, 30.0);
    w.join_all();
    w.run(0.1);
    for c in w.c.values_mut() {
        c.state_count.clear();
    }
    w.run(2.0); // 120 States from each player at 60 Hz
    let got = w.c[&2].state_count.get(&1).copied().unwrap_or(0);
    assert!((55..=65).contains(&got), "30 Hz cap: ~60 of 120 States forwarded ({})", got);
    // the newest State is the one that arrives
    w.c.get_mut(&1).unwrap().pos = [42.0, 0.0, 0.0];
    w.run(0.1);
    assert!((w.c[&2].states[&1].0[0] - 42.0).abs() < 1e-6, "newest State forwarded");
    assert!(w.m().stats.state_dropped > 40, "dropped States counted ({})", w.m().stats.state_dropped);
}

#[test]
fn state_cap_keeps_action_changes() {
    let mut w = World::new(2, "", 20, 900.0, 8, 1, 30.0);
    w.join_all();
    w.run(0.5);
    // a one-frame flag on every frame for 1 s: each change forwarded although above the cap
    for c in w.c.values_mut() {
        c.state_count.clear();
    }
    for i in 0..60 {
        w.c.get_mut(&1).unwrap().flag = (i % 2) as u8;
        w.run(1.0 / 60.0);
    }
    let got = w.c[&2].state_count.get(&1).copied().unwrap_or(0);
    assert!(got >= 58, "action byte changes bypass the cap ({})", got);
}

#[test]
fn state_cap_off_forwards_all() {
    let mut w = World::new(2, "", 20, 900.0, 8, 1, 0.0);
    w.join_all();
    w.run(0.1);
    for c in w.c.values_mut() {
        c.state_count.clear();
    }
    w.run(1.0);
    let got = w.c[&2].state_count.get(&1).copied().unwrap_or(0);
    assert!(got >= 59, "cap off: every State forwarded ({})", got);
}

#[test]
fn garbage_never_panics() {
    let mut w = World::new(3, "", 20, 900.0, 8, 1, 30.0);
    w.join_all();
    let mut r = Rng::new(99);
    let t = w.t;
    for i in 0..200_000 {
        let n = r.below(300);
        let mut d: Vec<u8> = (0..n).map(|_| r.u32() as u8).collect();
        if n >= 7 && i % 2 == 0 {
            // well framed for a live slot, garbage inside
            d[0] = 2;
            d[1..5].copy_from_slice(&w.sid.to_le_bytes());
            d[5] = 1 + r.below(3) as u8;
            d[6] = 0;
            if n >= 19 && i % 4 == 0 {
                d[7..11].copy_from_slice(&W::MAGIC.to_le_bytes());
                d[11..13].copy_from_slice(&W::PROTO_VERSION.to_le_bytes());
                d[13] = 1 + r.below(7) as u8;
                d[14] = d[5];
            }
        }
        let addr = w.c[&(1 + (i % 3) as u8)].addr;
        w.srv.datagram(&d, addr, t + i as f64 * 1e-4);
        if i % 1000 == 0 {
            w.srv.tick(t + i as f64 * 1e-4);
            w.srv.udp_out.clear();
        }
    }
    assert_eq!(w.srv.counters.panics, 0);
}

#[test]
fn satchel_claims() {
    use matchd::loot::SD_SLOT_SHIFT;
    let mut w = World::new(3, "", 20, 900.0, 8, 7, 0.0);
    w.join(1);
    w.join(2);
    w.pump();
    w.run(1.0);
    let id = ((2u32 << SD_SLOT_SHIFT) | 3) as u8;
    let mut drop = vec![9u8, id];
    for v in [1.0f32, 0.0, 1.0] { drop.extend_from_slice(&v.to_le_bytes()); }
    drop.push(1);
    let mut forged = drop.clone();
    forged[1] = ((1u32 << SD_SLOT_SHIFT) | 4) as u8;
    w.ev(2, MSG_ISPOT, &drop, 0xFF);
    w.ev(2, MSG_ISPOT, &forged, 0xFF);
    w.run(0.2);
    assert!(w.m().loot.satchels.contains_key(&id) && !w.m().loot.satchels.contains_key(&forged[1]), "own-id drop kept, forged id dropped");
    w.c.get_mut(&1).unwrap().pos = [500.0, 0.0, 0.0];
    w.run(0.1);
    w.ev(1, MSG_ISPOT, &[6, id], 0xFF);
    w.run(0.5);
    assert!(w.m().loot.satchels[&id].winner.is_none(), "far claim dropped");
    w.c.get_mut(&1).unwrap().pos = [1.5, 0.0, 1.0];
    w.c.get_mut(&2).unwrap().pos = [1.0, 0.0, 1.5];
    w.run(0.1);
    w.ev(1, MSG_ISPOT, &[6, id], 0xFF);
    w.run(0.1);
    w.ev(2, MSG_ISPOT, &[6, id], 0xFF);
    w.run(1.2);
    let grants: Vec<Vec<u8>> = w.c[&2].got(MSG_ISPOT).into_iter().filter(|e| e.3[0] == 7).map(|e| e.3.clone()).collect();
    assert!(grants.len() >= 3 && grants.iter().all(|g| g == &vec![7, id, 1]), "first claimer (slot 1) wins, re-granted for the late claim: {:?}", grants);
    let lost = ((2u32 << SD_SLOT_SHIFT) | 5) as u8;
    w.ev(2, MSG_ISPOT, &[6, lost], 0xFF);
    w.run(0.5);
    assert!(w.c[&1].got(MSG_ISPOT).iter().any(|e| e.3 == vec![7, lost, 2]), "claim without a drop: first claimer");
    let id2 = ((1u32 << SD_SLOT_SHIFT) | 1) as u8;
    let mut d2 = drop.clone();
    d2[1] = id2;
    w.ev(1, MSG_ISPOT, &d2, 0xFF);
    w.run(0.2);
    w.join(3);
    w.pump();
    w.run(2.0);
    let rs: Vec<Vec<u8>> = w.c[&3].got(MSG_ISPOT).into_iter().filter(|e| e.3[0] == 9).map(|e| e.3.clone()).collect();
    assert!(rs.iter().any(|m| m[1] == id2) && !rs.iter().any(|m| m[1] == id), "newcomer gets only the standing drop: {:?}", rs);
}

// ================================================================ gaps closed (mirror of the Python's new tests)
use matchd::game::{MSG_DOWNED, MSG_HONOURS, MSG_OWN, MSG_WEATHER};

impl World {
    fn goodbye(&mut self, s: u8) {
        let t = self.t;
        let mut c = self.c.remove(&s).unwrap();
        c.raw(&mut self.srv, t, W::GOODBYE, &[]);
        self.c.insert(s, c);
    }
    fn silent(&mut self, s: u8) {
        self.c.get_mut(&s).unwrap().welcomed = false;
    }
    fn ctl(&mut self, s: &str) -> Json {
        let t = self.t;
        self.srv.control(&json::parse(s).unwrap(), t).unwrap()
    }
    fn down(&mut self, s: u8, state: u8, downer: u8, epoch: u8) {
        self.ev(s, MSG_DOWNED, &[state, downer, 0, 0, 15, epoch], 0xFF);
    }
    fn spend_last_life(&mut self, s: u8, killer: u8) {
        self.c.get_mut(&s).unwrap().hp = 0.0;
        self.ev(s, W::EV_DEATH, &death(s, killer), 0xFF);
        self.run(0.3);
        self.ev(s, W::EV_RESPAWN_REQ, &[], 0xFF);
        self.run(0.3);
        self.c.get_mut(&s).unwrap().hp = 100.0;
        self.run(3.5);
    }
    fn join_client(&mut self, s: u8, name: &str) {
        let sid = self.sid;
        self.c.insert(s, Client::new(sid, s, name));
        self.join(s);
        self.pump();
    }
}

fn over_winner(w: &World, s: u8) -> Option<i8> {
    w.c[&s].got(W::EV_MATCH_OVER).first().map(|e| e.3[0] as i8)
}

#[test]
fn downed_elimination() {
    let mut w = World::new(2, "", 1, 900.0, 8, 1, 0.0);
    w.join_all();
    w.run(0.5);
    w.spend_last_life(2, 1);
    assert_eq!(w.m().lives, [0, 1]);
    assert!(w.m().over.is_none());
    w.c.get_mut(&2).unwrap().hp = 0.0;
    for _ in 0..6 {
        w.down(2, 1, 1, 1);
        w.run(1.0);
    }
    assert!(w.m().over.is_none() && w.m().is_downed(2), "downed teammate (6 s, resent): no elimination");
    w.c.get_mut(&2).unwrap().hp = 40.0;
    w.down(2, 0, 0xFE, 2);
    w.run(2.0);
    assert!(w.m().over.is_none() && !w.m().is_downed(2), "revived");
    for _ in 0..3 {
        w.down(2, 1, 1, 3);
        w.run(1.0);
    }
    w.c.get_mut(&2).unwrap().hp = 0.0;
    w.down(2, 0, 1, 4);
    w.ev(2, W::EV_DEATH, &death(2, 0xFF), 0xFF);
    w.run(0.4);
    assert!(w.m().over.is_none(), "held 0.5 s");
    w.run(1.0);
    assert_eq!(w.m().over, Some(1));
    assert_eq!(over_winner(&w, 1), Some(1));
    assert!(w.m().kills.get(&1) == Some(&2) && w.m().deaths.get(&2) == Some(&2), "bled-out death credited to the downer: {:?} {:?}", w.m().kills, w.m().deaths);
}

#[test]
fn downed_stale() {
    let mut w = World::new(2, "", 1, 900.0, 8, 1, 0.0);
    w.join_all();
    w.run(0.5);
    w.spend_last_life(2, 1);
    w.c.get_mut(&2).unwrap().hp = 0.0;
    w.down(2, 1, 1, 1);
    w.run(2.0);
    assert!(w.m().over.is_none());
    w.run(3.5);
    assert_eq!(w.m().over, Some(1), "no resend for > 4 s: eliminated");
    let mut o = World::new(2, "", 1, 900.0, 8, 1, 0.0);
    o.join_all();
    o.run(0.5);
    o.down(2, 1, 1, 5);
    o.run(0.2);
    o.down(2, 0, 0xFE, 6);
    o.run(0.2);
    o.down(2, 1, 1, 4);
    o.run(0.2);
    assert!(!o.m().is_downed(2), "older epoch ignored");
}

#[test]
fn execution_credit() {
    let mut w = World::std(3);
    w.join_all();
    w.run(0.5);
    w.down(2, 1, 1, 1);
    w.run(0.5);
    assert!(w.m().is_downed(2));
    w.c.get_mut(&2).unwrap().hp = 0.0;
    w.down(2, 0, 1, 2);
    w.ev(2, W::EV_DEATH, &death(2, 1), 0xFF);
    w.run(0.5);
    assert!(w.m().kills.get(&1) == Some(&1) && w.m().deaths.get(&2) == Some(&1) && !w.m().is_downed(2));
    w.ev(3, W::EV_DEATH, &death(3, 1), 0xFF);
    w.run(0.3);
    assert!(w.m().kills.len() == 1 && w.m().kills[&1] == 1 && w.m().deaths.get(&3) == Some(&1), "team kill: a death but no kill");
    let t = w.t;
    w.mm().end(1, "test", t);
    w.run(0.1);
    let r = w.results();
    let info = r.last().unwrap().get("info").unwrap();
    assert_eq!(info.get("kills").unwrap().get("1"), Some(&Json::Int(1)));
    assert_eq!(info.get("deaths").unwrap().get("3"), Some(&Json::Int(1)));
}

#[test]
fn leavers() {
    let mut w = World::std(4);
    w.join_all();
    w.run(0.5);
    w.mm().lives = [5, 0];
    w.goodbye(3);
    w.run(0.2);
    assert!(!w.m().peers.contains_key(&3) && w.c[&1].roster[&3].0 == 0);
    w.c.get_mut(&1).unwrap().hp = 0.0;
    w.ev(1, W::EV_DEATH, &death(1, 2), 0xFF);
    w.run(1.2);
    assert_eq!(w.m().over, Some(0), "leaver's team eliminated: team 0 wins");
    let mut w = World::std(4);
    w.join_all();
    w.run(0.5);
    w.mm().lives = [5, 0];
    w.silent(3);
    w.c.get_mut(&1).unwrap().hp = 0.0;
    w.ev(1, W::EV_DEATH, &death(1, 2), 0xFF);
    w.run(3.0);
    assert!(w.m().over.is_none() && w.m().peers.contains_key(&3));
    w.run(7.0);
    assert!(w.m().over.is_none() && w.m().peers.contains_key(&3), "10 s silence: still kept");
    w.run(3.0);
    assert!(!w.m().peers.contains_key(&3) && w.m().over == Some(0), "12 s silence: dropped, team eliminated");
    let mut w = World::new(4, "", 5, 8.0, 8, 1, 0.0);
    w.join_all();
    w.run(0.5);
    w.mm().lives = [5, 3];
    w.goodbye(1);
    w.goodbye(3);
    w.run(3.0);
    assert!(w.m().over.is_none() && w.m().peers.len() == 2, "team emptied, lives left: goes on");
    w.run(6.0);
    assert_eq!(w.m().over, Some(0), "time up: more lives");
}

#[test]
fn jip_control() {
    let mut w = World::std(2);
    w.join_all();
    w.run(3.0);
    w.join_client(3, "P3");
    assert!(!w.c[&3].welcomed && w.srv.counters.refused >= 1, "no join command: refused");
    let sid = w.sid;
    let rep = w.ctl(&format!("{{\"op\": \"join\", \"sid\": {}, \"slot\": 3, \"name\": \"Late\", \"team\": 1}}", sid));
    assert_eq!(rep.get("ok"), Some(&Json::Bool(true)));
    assert_eq!(w.ctl(&format!("{{\"op\": \"join\", \"sid\": {}, \"slot\": 2, \"name\": \"x\", \"team\": 0}}", sid)).get("ok"), Some(&Json::Bool(false)));
    assert_eq!(w.ctl("{\"op\": \"join\", \"sid\": 99, \"slot\": 4, \"name\": \"x\", \"team\": 0}").get("ok"), Some(&Json::Bool(false)));
    assert_eq!(w.ctl(&format!("{{\"op\": \"join\", \"sid\": {}, \"slot\": {}, \"name\": \"x\", \"team\": 0}}", sid, W::MAX_SLOTS)).get("ok"), Some(&Json::Bool(false)), "a slot past the seats");
    let lives = w.m().lives;
    w.join(3);
    w.pump();
    assert!(w.c[&3].welcomed && w.c[&3].roster[&3].2 == "Late" && w.c[&3].roster[&3].1 == 1 && w.c[&1].roster[&3].0 == 1);
    w.run(0.3);
    let sy = w.c[&3].got(W::EV_TIMER_SYNC);
    assert!(!sy.is_empty() && sy[0].3[0] == 1, "running clock at once");
    w.run(3.0);
    let g: Vec<_> = w.c[&1].got(W::EV_RESPAWN_GRANT).into_iter().filter(|e| e.3[8] == 3).collect();
    assert!(g.len() == 1 && g[0].3[9] == 1, "joiner that did not ask gets one grant");
    assert_eq!(w.m().lives, lives, "no life charged");
    w.ctl(&format!("{{\"op\": \"join\", \"sid\": {}, \"slot\": 4, \"name\": \"Late2\", \"team\": 0}}", sid));
    w.join_client(4, "P4");
    w.run(0.3);
    w.ev(4, W::EV_RESPAWN_REQ, &[], 0xFF);
    w.run(5.0);
    let g4 = w.c[&1].got(W::EV_RESPAWN_GRANT).into_iter().filter(|e| e.3[8] == 4).count();
    assert_eq!(g4, 1, "joiner that asked itself: one grant");
    let t = w.t;
    w.mm().end(0, "x", t);
    assert_eq!(w.ctl(&format!("{{\"op\": \"join\", \"sid\": {}, \"slot\": 5, \"name\": \"x\", \"team\": 0}}", sid)).get("ok"), Some(&Json::Bool(false)));
}

#[test]
fn interrogation_spawns() {
    use matchd::spawns::int_phase_pick;
    // the phase rules: target at 0, the attackers' own lockbox at 100
    let c: Vec<([f64; 3], bool)> = [10.0, 28.0, 45.0, 52.0, 95.0].iter().map(|&x| ([x, 0.0, 0.0], true)).collect();
    let (t, h) = ([0.0; 3], [100.0, 0.0, 0.0]);
    let pick = |role, own, enemy, streak, near, rnd| int_phase_pick(role, own, enemy, streak, near, &c, t, h, rnd).map(|x| x.0);
    assert_eq!(pick(1, 4, 4, 0, false, 0), None, "attacker killed elsewhere: the normal pick");
    assert_eq!(pick(1, 4, 4, 0, true, 0), Some(4), "attacker: own side");
    assert_eq!(pick(1, 4, 4, 0, true, 1), Some(3), "attacker: middle");
    assert_eq!(pick(1, 1, 1, 0, true, 0), Some(3), "1v1: always middle");
    assert_eq!(pick(2, 2, 2, 0, false, 0), Some(1), "defender: close, 5 to 10 s");
    assert_eq!(pick(2, 4, 4, 0, false, 0), Some(2), "defender: far, at most 12 s of running");
    assert_eq!(pick(0, 4, 4, 0, true, 0), None);

    // the halves: lockboxes at x 0 (team 0) and 120 (team 1)
    let mut w = World::new(4, "interrogation", 20, 600.0, 8, 1, 0.0);
    w.join_all();
    let xs = [10.0, 30.0, 50.0, 70.0, 90.0, 110.0];
    let rows: Vec<[f32; 5]> = xs.iter().map(|&x| [x, 0.0, 0.0, 0.0, 1.0]).collect();
    w.ev(1, MSG_SRVSPN, &spn_table(6, 1, &rows, 19), 0);
    w.run(0.3);
    let op3 = |flags: u8, a: f32, b: f32| {
        let mut d = vec![3u8, flags];
        for v in [a, 0.0, 0.0, b, 0.0, 0.0] {
            d.extend_from_slice(&v.to_le_bytes());
        }
        d
    };
    let (d1, d2) = (w.m().team_of(1), w.m().team_of(2));
    assert_ne!(d1, d2);
    w.ev(1, MSG_SRVSPN, &op3(12, 115.0, 5.0), 0); // one client lies about both places
    w.run(0.2);
    for s in 2..=4u8 {
        w.ev(s, MSG_SRVSPN, &op3(12, 0.0, 120.0), 0);
        w.run(0.2);
    }
    assert_eq!(w.m().picker.int.boxes, [Some([0.0, 0.0, 0.0]), Some([120.0, 0.0, 0.0])], "what most clients say");
    assert_eq!(w.m().picker.int.rev, [false, false]);
    w.ev(1, MSG_SRVSPN, &op3(12 | 3, 0.0, 120.0), 0); // only the own team's flag counts
    w.run(0.2);
    assert!(w.m().picker.int.rev[d1 as usize] && !w.m().picker.int.rev[d2 as usize]);
    // team 0's player dies while the enemies stand at its lockbox: it still comes back in its own half
    let home: Vec<u8> = (1..=4).filter(|&s| w.m().team_of(s) == 0).collect();
    for s in 1..=4u8 {
        w.c.get_mut(&s).unwrap().pos = if home.contains(&s) { [100.0, 0.0, 0.0] } else { [8.0, 0.0, 0.0] };
    }
    w.run(0.3);
    let (s, k) = (home[0], (1..=4u8).find(|s| !home.contains(s)).unwrap());
    let mut got = vec![];
    for _ in 0..4 {
        w.c.get_mut(&s).unwrap().hp = 0.0;
        w.ev(s, W::EV_DEATH, &death(s, k), 0xFF);
        w.run(0.3);
        w.ev(s, W::EV_RESPAWN_REQ, &[], 0xFF);
        w.run(4.0);
        let g = w.c[&s].got(W::EV_RESPAWN_GRANT);
        let pick = g.last().and_then(|e| (1..=6usize).find(|i| W::fnv64(&format!("to1-spawn-point-{}", i)) == grant_of(e).0));
        got.push(pick.expect("a spawner"));
        w.c.get_mut(&s).unwrap().hp = 100.0;
        w.run(4.0);
    }
    assert!(got.iter().all(|&c| xs[c - 1] < 60.0), "own half only: {:?}", got);
    assert!(w.logged("own half"), "logged");
}

#[test]
fn interrogation_end() {
    let mut w = World::new(2, "interrogation", 20, 60.0, 8, 1, 0.0);
    w.join_all();
    w.run(3.0);
    let rem = w.m().remaining;
    let sid = w.sid;
    let rep = w.ctl(&format!("{{\"op\": \"end\", \"sid\": {}, \"winner\": 1, \"why\": \"interrogation\"}}", sid));
    assert_eq!(rep.get("ok"), Some(&Json::Bool(true)));
    w.run(0.3);
    assert_eq!(w.m().over, Some(1));
    assert_eq!(over_winner(&w, 1), Some(1));
    assert_eq!(over_winner(&w, 2), Some(1));
    let n = w.c[&1].got(W::EV_TIMER_SYNC).len();
    w.run(4.0);
    assert!(w.c[&1].got(W::EV_TIMER_SYNC).len() == n && (w.m().remaining - rem).abs() < 0.5, "clock stopped");
    let r = w.results();
    let last = r.last().unwrap();
    assert!(last.get("winner") == Some(&Json::Int(1)) && last.get("info").unwrap().get("why") == Some(&Json::str("interrogation")));
    // clock end by progress
    let mut w = World::new(2, "interrogation", 20, 3.0, 8, 1, 0.0);
    w.join_all();
    w.run(0.5);
    w.mm().lives = [30, 20];
    let sid = w.sid;
    let rep = w.ctl(&format!("{{\"op\": \"intstate\", \"sid\": {}, \"stages\": [0, 1], \"progress\": [4, 1], \"need\": 5}}", sid));
    assert_eq!(rep.get("ok"), Some(&Json::Bool(true)));
    w.run(3.5);
    assert_eq!(w.m().over, Some(1), "stages decide the time-out, not lives");
    let mut w = World::new(2, "interrogation", 20, 3.0, 8, 1, 0.0);
    w.join_all();
    w.run(0.5);
    let sid = w.sid;
    w.ctl(&format!("{{\"op\": \"intstate\", \"sid\": {}, \"stages\": [1, 1], \"progress\": [9, 3], \"need\": 5}}", sid));
    w.mm().lives = [10, 40];
    w.run(3.5);
    assert_eq!(w.m().over, Some(0), "equal stages: interrogations capped at need");
    let mut w = World::new(2, "interrogation", 20, 3.0, 8, 1, 0.0);
    w.join_all();
    w.run(0.5);
    w.mm().lives = [30, 20];
    w.run(3.5);
    assert_eq!(w.m().over, Some(2), "no report: draw");
}

fn last_sync(w: &World, s: u8) -> (u8, f32, f32) {
    let e = w.c[&s].got(W::EV_TIMER_SYNC);
    let d = &e.last().unwrap().3;
    (d[0], f32::from_le_bytes([d[1], d[2], d[3], d[4]]), f32::from_le_bytes([d[5], d[6], d[7], d[8]]))
}

#[test]
fn overtime() {
    let mut w = World::new(2, "", 0, 6.0, 8, 1, 0.0);
    w.join_all();
    w.run(5.2);
    assert!(w.m().ot.as_ref().map_or(false, |o| o.state == 1), "overtime started");
    let (run, rem, dur) = last_sync(&w, 1);
    assert!(run == 1 && (rem - 30.0).abs() < 0.01 && dur > 26.0, "held value {} of {}", rem, dur);
    w.run(40.0);
    let (_r, rem, _d) = last_sync(&w, 1);
    assert!(w.m().over.is_none() && (rem - 30.0).abs() < 0.01, "no time cap");
    w.c.get_mut(&1).unwrap().hp = 0.0;
    w.ev(1, W::EV_DEATH, &death(1, 2), 0xFF);
    w.run(1.5);
    assert_eq!(w.m().over, Some(0), "elimination ends overtime");
    let mut w = World::new(2, "", 3, 3.0, 8, 1, 0.0);
    w.join_all();
    w.run(3.5);
    assert!(w.m().ot.is_none() && w.m().over == Some(2));
    let mut w = World::new(2, "", 3, 5.0, 8, 1, 0.0);
    w.join_all();
    w.run(1.0);
    w.mm().lives = [3, 0];
    w.run(3.0);
    assert!(w.m().ot.as_ref().map_or(false, |o| o.state == 1) && w.m().over.is_none());
    w.mm().lives = [3, 2];
    w.run(0.5);
    assert!(w.m().ot.as_ref().unwrap().state == 2 && w.m().remaining <= 2.0, "released");
    w.run(2.5);
    assert!(w.m().over.is_some(), "time-out rule ends it");
    let mut w = World::new(4, "", 0, 6.0, 8, 1, 0.0);
    w.join_all();
    w.run(4.5);
    assert!(w.m().ot.as_ref().map_or(false, |o| o.had == [true, true]));
    w.goodbye(1);
    w.goodbye(3);
    w.run(4.0);
    assert!(w.m().over.is_none(), "empty 4 s: not yet");
    w.run(1.5);
    assert_eq!(w.m().over, Some(0), "empty 5 s: team 0 wins");
    let mut w = World::new(2, "interrogation", 0, 3.0, 8, 1, 0.0);
    w.join_all();
    w.run(3.5);
    assert!(w.m().ot.is_none() && w.m().over.is_some(), "interrogation: no overtime");
}

#[test]
fn weather() {
    use matchd::weather::Weather;
    for seed in 0..60u64 {
        let mut rng = Rng::new(seed);
        let mut wx = Weather::new();
        let (mut on, mut ons, mut offs, mut t) = (false, vec![], vec![], 0.0f64);
        while t < 1500.0 {
            let tgt = wx.target(t, &mut rng) > 0.0;
            if tgt != on {
                on = tgt;
                if on { ons.push(t) } else { offs.push(t) }
            }
            t += 0.25;
        }
        let mut ok = !ons.is_empty() && ons.len() <= 2 && ons[0] >= 90.0 && ons[0] <= 300.25 && offs[0] - ons[0] >= 80.0 && offs[0] - ons[0] <= 140.25;
        if ons.len() == 2 {
            ok = ok && ons[1] - offs[0] >= 170.0 && ons[1] - offs[0] <= 380.5 && offs[1] - ons[1] >= 80.0 && offs[1] - ons[1] <= 140.25;
        }
        assert!(ok, "seed {}: {:?} {:?}", seed, ons, offs);
    }
    let mut w = World::new(2, "", 20, 900.0, 8, 1, 0.0);
    w.mm().winter = true;
    w.join_all();
    for _ in 0..330 {
        w.run_step(1.0, 0.05, true);
    }
    let msgs: Vec<Vec<u8>> = w.c[&1].got(MSG_WEATHER).into_iter().map(|e| e.3.clone()).collect();
    assert!(msgs.len() >= 300 && msgs.iter().all(|m| m.len() == 4 && m[0] == 1), "{} messages", msgs.len());
    assert!(msgs.iter().any(|m| m[1] == 1 && m[2..4] == 10000u16.to_le_bytes()) && msgs.iter().any(|m| m[1] == 0 && m[2..4] == [0, 0]));
    let mut w3 = World::std(2);
    w3.join_all();
    w3.run(5.0);
    assert!(w3.c[&1].got(MSG_WEATHER).is_empty(), "no snow map: no message");
}

#[test]
fn honours() {
    let mut w = World::std(3);
    w.join_all();
    w.run(0.5);
    let tot: [(u8, [i32; 4]); 3] = [(1, [3, 100, 0, 1]), (2, [5, 50, 2, 1]), (3, [0, 0, 0, 0])];
    for (s, t) in tot {
        let mut d = vec![1u8];
        for v in t {
            d.extend_from_slice(&v.to_le_bytes());
        }
        w.ev(s, MSG_OWN, &d, 0xFF);
    }
    w.run(1.0);
    let sid = w.sid;
    w.ctl(&format!("{{\"op\": \"end\", \"sid\": {}, \"winner\": 0, \"why\": \"test\"}}", sid));
    w.run(0.5);
    assert!(w.c[&1].got(MSG_HONOURS).is_empty(), "not before the totals had time");
    w.run(1.0);
    let h = w.c[&1].got(MSG_HONOURS);
    assert!(h.len() == 2 && h[0].3 == h[1].3);
    let d = &h[0].3;
    let lines: Vec<(u8, u8, i32)> = (0..d[0] as usize).map(|i| (d[1 + 6 * i], d[2 + 6 * i], i32::from_le_bytes([d[3 + 6 * i], d[4 + 6 * i], d[5 + 6 * i], d[6 + 6 * i]]))).collect();
    assert_eq!(lines, vec![(0, 2, 5), (1, 2, 2), (2, 1, 1), (3, 1, 100)]);
    let mut w = World::std(1);
    w.join_all();
    w.run(0.5);
    w.ev(1, MSG_OWN, &[1, 9, 0, 0, 0, 9, 0, 0, 0, 9, 0, 0, 0, 9, 0, 0, 0], 0xFF);
    w.run(0.5);
    let t = w.t;
    w.mm().end(0, "x", t);
    w.run(2.0);
    assert!(w.c[&1].got(MSG_HONOURS).is_empty(), "one player: no honours");
}

fn spot(p: f64, sh: bool, fill: u32, resp: u32, c: &[(&str, u32)]) -> loot::SpotDef {
    loot::SpotDef { pos: [p, 0.0, 0.0], sh, fill, resp, cands: c.iter().map(|(n, w)| (n.to_string(), *w)).collect() }
}

#[test]
fn loot_ops() {
    use matchd::loot::Loot;
    let mut rng = Rng::new(3);
    let log = Log::Capture(Arc::new(Mutex::new(Vec::new()))).prefixed(String::new());
    let mut spots: Vec<loot::SpotDef> = (0..60).map(|i| spot(i as f64 * 10.0, false, 0, 0, &[("molotov", 1), ("shiv", 1)])).collect();
    spots[1] = spot(10.0, true, 100, 150, &[("molotov", 1)]);
    spots[2] = spot(20.0, false, 100, 150, &[("health-small", 3)]);
    spots[3] = spot(30.0, false, 100, 90, &[("molotov", 1)]);
    let mut lt = Loot::new(&mut rng, spots, log);
    let near = |_s: u8, _a: [f64; 3], _x: f64, _y: f64| true;
    let mut out: Vec<loot::Tx> = Vec::new();
    lt.start(0.0);
    lt.tick(9.0, &mut out);
    assert!(lt.isp[3].rolls == 1 && lt.isp[3].held, "fill 100: filled");
    assert!(lt.isp[2].rolls == 1 && !lt.isp[2].held, "only health-small: empty");
    assert_eq!(lt.isp[1].rolls, 0, "shared: no host state");
    assert!((lt.isp[2].due - 159.0).abs() < 1e-6 && (lt.isp[3].due - 8.18).abs() < 1e-6, "{} {}", lt.isp[2].due, lt.isp[3].due);
    out.clear();
    lt.resync(5, 9.0, &mut out);
    let tabs: Vec<&loot::Tx> = out.iter().filter(|o| o.0 == MSG_ISPOT && (o.1[0] == 4 || o.1[0] == 8)).collect();
    assert!(tabs.len() == 2 && tabs[0].1[..2] == [4, 56] && tabs[0].1.len() == 2 + 4 * 56 && tabs[1].1[..3] == [8, 56, 4] && tabs[1].1.len() == 3 + 16 && tabs.iter().all(|t| t.2 == 5));
    assert!(tabs[0].1[2 + 12..2 + 16] == [1, 0xFF, 1, 0] && tabs[0].1[2 + 4..2 + 8] == [0, 0xFF, 0, 0], "table rows");
    let mut tx: Vec<loot::Tx> = Vec::new();
    lt.on_event(MSG_ISPOT, 2, &[2, 1, 0], 10.0, &near, &mut tx);
    lt.tick(10.0, &mut tx);
    assert!(!tx.iter().any(|t| t.1[0] == 3), "shared spot never granted");
    lt.isp[3].rolls = 5;
    lt.isp[3].held = true;
    lt.isp[3].win_roll = -1;
    lt.on_event(MSG_ISPOT, 2, &[2, 3, 2], 10.0, &near, &mut tx);
    assert!(lt.isp[3].held, "stale claim leaves the held roll");
    tx.clear();
    lt.tick(10.1, &mut tx);
    assert!(tx.iter().any(|t| t.1 == vec![3, 3, 2, 2]), "stale claim granted to its claimer");
    lt.on_event(MSG_ISPOT, 3, &[2, 3, 4], 11.0, &near, &mut tx);
    assert!(!lt.isp[3].held && (lt.isp[3].due - 101.0).abs() < 1e-6, "held roll claimed: cools 90 s");
    lt.on_event(MSG_ISPOT, 5, &[2, 3, 4], 11.5, &near, &mut tx);
    tx.clear();
    lt.tick(11.6, &mut tx);
    assert!(tx.iter().all(|t| t.1 != vec![3, 3, 4, 5]), "later claim hears the first grant");
    lt.on_event(MSG_ISPOT, 6, &[2, 3, 3], 12.0, &near, &mut tx);
    assert_eq!(lt.isp[3].win_roll, 4);
    // claim one ahead
    lt.isp[0].rolls = 1;
    lt.isp[0].held = false;
    lt.isp[0].due = 500.0;
    lt.on_event(MSG_ISPOT, 4, &[2, 0, 2], 12.0, &near, &mut tx);
    assert_eq!(lt.isp[0].taken, 2);
    lt.isp[0].due = 12.0;
    lt.isp[0].rolls = 2;
    lt.tick(13.0, &mut tx);
    assert!(!lt.isp[0].held && lt.isp[0].rolls == 3 && lt.isp[0].due >= 73.0, "taken roll skipped");
    // supply drops: unknown id -> first claimer, expiry
    let near_if = |slot: u8, at: [f64; 3], _x: f64, _y: f64| (at[0] - 100.0).abs() < 1.0 && slot != 7;
    let did = ((2u32 << loot::SD_SLOT_SHIFT) | 1) as u8;
    let mut drop = vec![5u8, did];
    for v in [100.0f32, 5.0, 0.0] {
        drop.extend_from_slice(&v.to_le_bytes());
    }
    drop.push(4);
    lt.on_event(MSG_ISPOT, 2, &drop, 20.0, &near_if, &mut tx);
    let mut bad = drop.clone();
    bad[1] = ((2u32 << loot::SD_SLOT_SHIFT) | 2) as u8;
    lt.on_event(MSG_ISPOT, 3, &bad, 20.0, &near_if, &mut tx);
    assert!(lt.satchels.len() == 1 && lt.satchels.contains_key(&did));
    lt.on_event(MSG_ISPOT, 7, &[6, did], 21.0, &near_if, &mut tx);
    assert!(lt.satchels[&did].winner.is_none(), "far claim dropped");
    lt.on_event(MSG_ISPOT, 3, &[6, did], 21.0, &near_if, &mut tx);
    lt.on_event(MSG_ISPOT, 1, &[6, did], 21.1, &near_if, &mut tx);
    assert_eq!(lt.satchels[&did].winner, Some(3));
    out.clear();
    let mut d2 = drop.clone();
    d2[0] = 9;
    d2[1] = ((2u32 << loot::SD_SLOT_SHIFT) | 9) as u8;
    lt.on_event(MSG_ISPOT, 2, &d2, 22.0, &near_if, &mut tx);
    lt.resync(6, 22.0, &mut out);
    let sd: Vec<&loot::Tx> = out.iter().filter(|o| o.0 == MSG_ISPOT && o.1.len() == 15 && (o.1[0] == 5 || o.1[0] == 9)).collect();
    assert!(sd.len() == 1 && sd[0].1[1] == d2[1] && sd[0].2 == 6, "newcomer gets the live drop only");
    lt.tick(21.0 + loot::SD_KEEP_S + 1.0, &mut tx);
    assert!(!lt.satchels.contains_key(&did), "granted drop forgotten after 30 s");
    // medkits
    lt.on_event(MSG_MEDKIT, 2, &[2, 1, 0xFF], 30.0, &near, &mut tx);
    let k = &lt.kits[&1];
    assert!(k.taken == -1 && k.cycle == 0 && k.due >= 210.0 && k.due < 271.0);
    lt.on_event(MSG_MEDKIT, 2, &[2, 1, 0], 31.0, &near, &mut tx);
    assert!(lt.kits[&1].taken == 0 && lt.kits[&1].cycle == 1);
    out.clear();
    lt.resync(2, 40.0, &mut out);
    let mk = out.iter().find(|o| o.0 == MSG_MEDKIT).unwrap();
    assert!(mk.1[..2] == [4, 2] && mk.1[2..6] == [0, 0xFF, 3, 0] && mk.1[6..9] == [1, 0, 2], "medkit table {:?}", mk.1);
    // the real header
    let here = std::env::var("T2R_ITEMSPOTS_H").unwrap_or_else(|_| concat!(env!("CARGO_MANIFEST_DIR"), "/../ext/itemspots.h").into());
    if let Ok(src) = std::fs::read_to_string(&here) {
        let tab = loot::load_itemspots(&src);
        let j = &tab[&23];
        assert!(j.len() == 50 && j.iter().filter(|s| s.sh).count() == 23 && j[0].fill == 45 && j[0].resp == 120 && j[0].cands[0] == ("health-kit".to_string(), 2), "jackson");
    }
}

#[test]
fn flood_full_lobby() {
    const N: u8 = W::MAX_SLOTS as u8; // 8 players in slots 0..7 (9 on the slots9 build)
    let slots: Vec<u8> = (0..N).collect();
    let mut w = World::seats(&slots, "", 20, 900.0, 8, 1, 0.0);
    w.join_all();
    w.run(0.5);
    let before = w.srv.counters.udp_out;
    let t0 = std::time::Instant::now();
    let secs = 10.0;
    for _ in 0..600 {
        w.t += 1.0 / 60.0;
        let t = w.t;
        for s in 0..N {
            let mut c = w.c.remove(&s).unwrap();
            c.pos = [s as f32 * 3.0 + t as f32 * 0.1, 0.0, 0.0];
            c.send_state(&mut w.srv, t);
            w.c.insert(s, c);
        }
        w.srv.tick(t);
        w.pump();
    }
    let wall = t0.elapsed().as_secs_f64();
    let out = w.srv.counters.udp_out - before;
    assert!(w.srv.counters.refused == 0 && w.srv.counters.bad == 0 && w.srv.counters.panics == 0);
    assert!(out >= 600 * N as u64 * (N as u64 - 1), "{} forwarded", out);
    for s in 0..N {
        for o in 0..N {
            if o != s {
                let p = w.c[&s].states[&o].0;
                assert!((p[0] - (o as f64 * 3.0 + w.t * 0.1)).abs() < 0.2, "slot {} holds the newest position of {}", s, o);
            }
        }
    }
    println!("flood: {} packets out in {:.3} s CPU ({:.1} % of one core)", out, wall, 100.0 * wall / secs);
    assert!(wall < secs * 0.6, "CPU sane");
}

// ---------------------------------------------------------------- dedicated server outside the player slots
fn seated(n: u8) -> World {
    let slots: Vec<u8> = (0..n).collect();
    World::seats(&slots, "", 20, 900.0, 8, 1, 0.0)
}

fn all_slots() -> World {
    seated(W::MAX_SLOTS as u8)
}

#[test]
fn seats_zero_to_n() {
    let n = W::MAX_SLOTS as u8;
    let mut w = all_slots();
    w.join_all();
    for s in 0..n {
        let c = &w.c[&s];
        assert!(c.welcomed && c.your == s, "slot {} welcomed with its own yourSlot", s);
        for o in 0..n {
            assert_eq!(c.roster[&o].0, 1, "slot {} sees slot {} active in the roster", s, o);
            assert_eq!(c.roster[&o].2, format!("P{}", o));
        }
    }
    assert_eq!(w.m().peers.len(), n as usize);
}

#[test]
fn player_zero_states_flow() {
    let mut w = seated(3);
    w.join_all();
    w.c.get_mut(&0).unwrap().pos = [11.0, 2.0, 3.0];
    w.c.get_mut(&2).unwrap().pos = [-4.0, 1.0, 9.0];
    w.run(0.3);
    for r in [1u8, 2] {
        let st = w.c[&r].states.get(&0).copied().expect("player 0's State arrives");
        assert!((st.0[0] - 11.0).abs() < 1e-6, "sender 0 keeps player 0's own position");
    }
    let st = w.c[&0].states.get(&2).copied().expect("player 0 gets the others' States");
    assert!((st.0[0] + 4.0).abs() < 1e-6);
    assert!(!w.c[&0].states.contains_key(&0), "never its own State back");
    assert!(w.c.values().all(|c| c.bad_blocks == 0), "eventBytes is always bodyLen - 175");
}

#[test]
fn server_events_ride_forwarded_states() {
    let mut w = seated(4);
    w.join_all();
    w.run(2.2);
    for s in 0..4u8 {
        let c = &w.c[&s];
        let syncs = c.got(W::EV_TIMER_SYNC);
        assert!(syncs.len() >= 2, "slot {} gets the timer sync ({})", s, syncs.len());
        assert!(syncs.iter().all(|e| e.1 == 0 && e.2 == 0xFF), "server events carry sender 0");
        assert_eq!(c.bad_blocks, 0);
    }
    for c in w.c.values_mut() {
        c.state_log.clear(); // (before the first forwards the server may have used a marker carrier)
    }
    // a respawn request to target 0 is the server's: the grant reaches player 0 and the others, sender 0
    w.ev(3, W::EV_RESPAWN_REQ, &[], 0);
    w.run(0.4);
    for s in 0..4u8 {
        let g: Vec<_> = w.c[&s].got(W::EV_RESPAWN_GRANT).into_iter().filter(|e| e.3[8] == 3).collect();
        assert_eq!(g.len(), 1, "slot {} hears slot 3's grant once", s);
        assert_eq!(g[0].1, 0, "grant sender is 0");
    }
    // the block rode in a State of ANOTHER player (the server sent none of its own)
    assert!(w.c.values().all(|c| c.bad_blocks == 0 && !c.state_log.iter().any(|&(_, snd)| snd >= 4)), "no marker State with other players around");
}

#[test]
fn acks_both_ways() {
    let mut w = seated(3);
    w.join_all();
    w.ev(0, 0x50, b"from zero", 0xFF);
    w.ev(2, 0x51, b"from two", 0);
    w.run(1.0);
    assert!(w.c[&0].chan.pending.is_empty(), "the server acked player 0's event");
    assert_eq!(w.c[&1].got(0x50).len(), 1, "delivered once, not resent forever");
    assert!(w.c[&2].got(0x50).len() == 1);
    assert_eq!(w.c[&0].got(0x51).len(), 1, "a target-0 event of an unknown kind is player 0's");
    assert!(w.c[&1].got(0x51).is_empty());
    // the server's own events stop after the client's ack
    assert!(w.m().peers.values().all(|p| p.chan.pending.is_empty()), "every server event acked, nothing left to resend");
}

#[test]
fn lone_player_marker_carrier() {
    let mut w = seated(1);
    w.join_all();
    w.run(3.5);
    let c = &w.c[&0];
    let carriers: Vec<f64> = c.state_log.iter().map(|x| x.0).collect();
    assert!(carriers.len() >= 3, "a keepalive at least once a second ({})", carriers.len());
    for pair in carriers.windows(2) {
        assert!(pair[1] - pair[0] <= 1.1, "no gap above a second: {:.3}", pair[1] - pair[0]);
    }
    let free = c.state_log[0].1;
    assert!(free != 0 && (free as usize) < W::MAX_SLOTS, "header sender is a free slot ({})", free);
    assert!(c.state_log.iter().all(|x| x.1 == free));
    assert!(c.states[&free].0[1] < -1000.0, "marker body: far below the map");
    assert!(!c.got(W::EV_TIMER_SYNC).is_empty(), "the timer sync arrived in the carrier");
    assert!(c.bad_blocks == 0 && c.dups == 0);
}

#[test]
fn full_lobby_silent_partner_gets_duplicates() {
    let n = W::MAX_SLOTS as u8;
    let mut w = all_slots();
    w.join_all();
    w.run(0.4); // everybody sends: every link has a forwarded State to duplicate
    for s in 0..n {
        w.silent(s); // nobody sends any more (under the 5 s peer timeout)
    }
    let before: Vec<usize> = (0..n).map(|s| w.c[&s].got(W::EV_TIMER_SYNC).len()).collect();
    let cb = w.m().stats.carrier_b;
    w.run_step(2.5, 1.0 / 60.0, false);
    for s in 0..n {
        assert!(w.c[&s].got(W::EV_TIMER_SYNC).len() >= before[s as usize] + 2, "slot {} stays fed", s);
        assert!(w.c[&s].dups > 0, "the carrier was a duplicate State (same sequence)");
        assert_eq!(w.c[&s].bad_blocks, 0);
    }
    assert!(w.m().stats.carrier_a > 0 && w.m().stats.carrier_b == cb, "6a only: every slot is taken, no marker State");
    assert!(w.m().peers.len() == n as usize, "still all connected");
}

#[test]
fn target_zero_rule() {
    let mut w = seated(4);
    w.join_all();
    w.run(0.3);
    // consumed as the host: the winmm respawn request, tamper reports, ping, the ext spawn message, a loot ask
    w.ev(3, W::EV_RESPAWN_REQ, &[], 0);
    w.ev(3, W::EV_DEBUGGING, &[1, 0], 0);
    w.ev(3, W::EV_SUSPICIOUS_PROCESS, &[0u8; 4], 0);
    w.ev(3, W::EV_PING, &W::ping(5, 20, 0), 0);
    w.ev(3, MSG_SRVSPN, &[9], 0);
    w.ev(3, MSG_CLOOT, &[0], 0);
    w.ev(3, MSG_ISPOT, &[0], 0);
    // for player 0: a damage event (type 3), an execution request (17) and an unknown ext type
    w.ev(3, 3, b"dmg", 0);
    w.ev(3, 17, &[0], 0);
    w.ev(3, 0x77, b"ext", 0);
    // player 0's own target-0 events: its respawn request is the server's; an unknown kind to itself is dropped
    w.ev(0, W::EV_RESPAWN_REQ, &[], 0);
    w.ev(0, 0x78, b"self", 0);
    w.run(0.6);
    let z = &w.c[&0];
    for t in [W::EV_RESPAWN_REQ, W::EV_DEBUGGING, W::EV_SUSPICIOUS_PROCESS, MSG_SRVSPN] {
        assert!(z.got(t).is_empty(), "type 0x{:02x} at target 0 is consumed, not forwarded", t);
    }
    assert!(z.got(W::EV_PING).iter().all(|e| e.1 == 0 && e.3[6] == 1), "player 0 only sees the server's ping REPLY");
    assert!(z.got(MSG_CLOOT).iter().all(|e| e.1 == 0) && z.got(MSG_ISPOT).iter().all(|e| e.1 == 0), "loot ask consumed (only server events)");
    assert_eq!(z.got(3).len(), 1, "a damage-type event to target 0 reaches player 0");
    assert_eq!(z.got(17).len(), 1);
    assert_eq!(z.got(0x77).len(), 1);
    assert_eq!(z.got(0x78).len(), 0, "player 0 does not hear its own target-0 event");
    for o in [1u8, 2] {
        assert!(w.c[&o].got(3).is_empty() && w.c[&o].got(0x77).is_empty(), "target 0 is not seen by the others");
    }
    // the server's side effects happened: both respawn requests were granted (slot 3 and slot 0), the ping was answered to slot 3
    let grants: Vec<u8> = w.c[&1].got(W::EV_RESPAWN_GRANT).iter().map(|e| e.3[8]).collect();
    assert!(grants.contains(&3) && grants.contains(&0), "grants for 3 and 0: {:?}", grants);
    assert!(w.c[&3].got(W::EV_PING).iter().any(|e| e.1 == 0 && e.3[6] == 1), "ping answered, sender 0");
    assert!(w.m().stats.consumed_t0 >= 8);
    // a broadcast of a consumed kind is still processed AND relayed (unchanged)
    w.ev(2, MSG_SRVSPN, &[9], 0xFF);
    w.run(0.3);
    assert!(!w.c[&1].got(MSG_SRVSPN).is_empty(), "broadcast: relayed as before");
}

#[test]
fn forged_host_events_dropped() {
    let mut w = seated(4);
    w.join_all();
    w.run(0.3);
    let seed = 0xDEADBEEFu32.to_le_bytes();
    let mut seed_msg = vec![1u8];
    seed_msg.extend_from_slice(&seed);
    let mut grant = W::grant(W::fnv64("to1-spawn-point-1"), 3, 1);
    grant.extend_from_slice(b"forged");
    for from in [0u8, 3] {
        for target in [0xFFu8, 0, 1, 2] {
            w.ev(from, W::EV_RESPAWN_GRANT, &grant, target);
            w.ev(from, W::EV_MATCH_OVER, &[0], target);
            w.ev(from, W::EV_TIMER_SYNC, &W::timer_sync(true, 1.0, 900.0, 0, 0), target);
            w.ev(from, MSG_ISPOT, &seed_msg, target);
            w.ev(from, MSG_CLOOT, &seed_msg, target);
            w.ev(from, MSG_ISPOT, &[3, 1, 2, from], target); // an item spot GRANT
            w.ev(from, loot::MSG_MEDKIT, &[4, 1], target);
            w.ev(from, 0xAC, &[1, 1, 0, 0], target); // weather
            w.ev(from, 0xAD, &[0], target); // honours
        }
    }
    w.run(0.6);
    assert!(w.m().over.is_none(), "no forged MATCH_OVER ended the match");
    let n = 2 * 4 * 9;
    assert_eq!(w.m().stats.forged_dropped, n as u64, "every forgery counted");
    for s in 0..4u8 {
        let c = &w.c[&s];
        assert!(!c.events.iter().any(|e| e.3.ends_with(b"forged")), "no forged grant reaches slot {}", s);
        assert!(!c.events.iter().any(|e| e.3.len() >= 5 && e.3[1..5] == seed && e.0 != W::EV_RESPAWN_GRANT), "no forged seed reaches slot {}", s);
        assert!(c.got(W::EV_MATCH_OVER).is_empty());
        assert!(c.got(W::EV_TIMER_SYNC).iter().all(|e| W::rd_f32(&e.3, 1) > 800.0), "only the server's clock");
    }
    // the client ops stay open: a medkit-taken broadcast is still relayed
    w.ev(3, MSG_MEDKIT, &[2, 1, 0], 0xFF);
    w.run(0.3);
    assert!(w.c[&0].got(MSG_MEDKIT).iter().any(|e| e.3[0] == 2), "medkit taken still flows");
    // a PING is never host-only: winmm answers a broadcast ping player-to-player with reply = 1
    assert!(!matchd::game::is_host_only(W::EV_PING, &W::ping(1, 2, 1)) && !matchd::game::is_host_only(W::EV_PING, &W::ping(1, 2, 0)), "PING: neither reply nor request is host-only");
    w.ev(2, W::EV_PING, &W::ping(4321, 0xFFFF, 1), 1);
    w.run(0.5);
    assert_eq!(w.m().stats.forged_dropped, n as u64, "a player-to-player ping reply is not counted as a forgery");
    assert!(w.c[&1].got(W::EV_PING).iter().any(|e| e.1 == 2 && W::rd_u32(&e.3, 0) == 4321 && e.3[6] == 1), "...and reaches the player it answers");
}

#[test]
fn jip_into_slot_zero() {
    let mut w = World::seats(&[1, 2], "", 20, 900.0, 8, 1, 0.0);
    w.join_all();
    w.run(3.0);
    let sid = w.sid;
    let rep = w.ctl(&format!("{{\"op\": \"join\", \"sid\": {}, \"slot\": 0, \"name\": \"Late0\", \"team\": 0}}", sid));
    assert_eq!(rep.get("ok"), Some(&Json::Bool(true)), "slot 0 is a free seat");
    w.join_client(0, "Late0");
    assert!(w.c[&0].welcomed && w.c[&0].your == 0 && w.c[&0].roster[&0].2 == "Late0" && w.c[&0].roster[&1].0 == 1);
    assert_eq!(w.c[&1].roster[&0].0, 1, "the others see slot 0 join");
    w.run(0.3);
    assert!(!w.c[&0].got(W::EV_TIMER_SYNC).is_empty(), "running clock at once");
    w.run(3.0);
    let g: Vec<_> = w.c[&1].got(W::EV_RESPAWN_GRANT).into_iter().filter(|e| e.3[8] == 0).collect();
    assert_eq!(g.len(), 1, "the joiner in slot 0 gets its grant");
    assert_eq!(w.c[&0].bad_blocks, 0);
}

// pre-mortem item 8: a HELLO from another address does not take over a slot that is still heard from its own address
#[test]
fn hello_rebind_guard() {
    let mut w = World::std(2);
    w.join(1);
    w.join(2);
    w.run(0.5);
    let own = w.c[&1].addr;
    let thief: SocketAddr = "6.6.6.6:1".parse().unwrap();
    let mut h = vec![0x00];
    h.extend_from_slice(&w.sid.to_le_bytes());
    h.push(1);
    let before = w.srv.counters.refused;
    let t = w.t;
    w.srv.datagram(&h, thief, t);
    assert_eq!(w.srv.counters.refused, before + 1, "HELLO for a live slot from another address refused");
    w.srv.udp_out.clear();
    // the slot's own player goes on undisturbed
    let t = w.t;
    let mut a = w.c.remove(&1).unwrap();
    a.raw(&mut w.srv, t, W::ANIMCMD, &[1u8; 30]);
    w.c.insert(1, a);
    w.pump();
    assert_eq!(w.c[&2].anims.last().map(|x| x.0), Some(1), "the real slot 1 still relays");
    // a real rebind (new NAT port) after REBIND_S of silence from the old address is taken
    let t = w.t + 6.0;
    let new: SocketAddr = "10.0.0.1:50001".parse().unwrap();
    assert_ne!(new, own);
    let before = w.srv.counters.refused;
    w.srv.datagram(&h, new, t);
    assert_eq!(w.srv.counters.refused, before, "HELLO from a new address after 5 s of silence is a rebind");
}

// pre-mortem item 8: AnimCmd forwarding has a byte budget per sender (every byte goes out to N-1 peers)
#[test]
fn animcmd_budget() {
    let mut w = World::std(3);
    for s in 1..=3 {
        w.join(s);
    }
    w.run(0.5);
    for c in w.c.values_mut() {
        c.anims.clear();
    }
    // a flood: 400 x 1000 B inside 0.1 s = ~4 MB/s
    let t0 = w.t;
    let mut a = w.c.remove(&1).unwrap();
    for i in 0..400 {
        a.raw(&mut w.srv, t0 + i as f64 * 0.00025, W::ANIMCMD, &[2u8; 1000]);
    }
    w.c.insert(1, a);
    w.pump();
    let got = w.c[&2].anims.len();
    assert!(got >= 60 && got <= 75, "flood capped to the burst (~64 KB): {} forwarded", got);
    assert!(w.m().peers[&1].anim_drop > 300, "the rest dropped");
    assert!(w.log.lock().unwrap().iter().any(|l| l.contains("AnimCmd over")), "logged");
    // a normal stream (60 x 300 B per second = 18 KB/s) passes whole
    w.run(2.0);
    for c in w.c.values_mut() {
        c.anims.clear();
    }
    let t0 = w.t;
    let mut a = w.c.remove(&1).unwrap();
    for i in 0..120 {
        a.raw(&mut w.srv, t0 + i as f64 / 60.0, W::ANIMCMD, &[3u8; 300]);
    }
    w.c.insert(1, a);
    w.pump();
    assert_eq!(w.c[&2].anims.len(), 120, "a normal AnimCmd stream is never cut");
}
