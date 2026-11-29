//! Port of tools/tests/test_hub72_1127.py: packed State clients, protocol 52 (State2) and the netpack protocol (State3 + the
//! AnimCmd section inside the State, no msg 7, States to one link sent as Bundles). One protocol per match, locked by the first
//! Hello. Version numbers come from wire.rs (72 / 52 / 42 on the 8-slot build, 73 / 53 / 43 with --features slots9).

use matchd::channel::{Event, EventChannel};
use matchd::json::{self, Json};
use matchd::log::Log;
use matchd::rng::Rng;
use matchd::server::Server;
use matchd::wire as W;
use matchd::wire_s2 as S2;
use matchd::wire_s3 as S3;
use std::collections::{BTreeMap, BTreeSet};
use std::net::SocketAddr;
use std::sync::{Arc, Mutex};

const EV_CHAT: u8 = 1;
const V42: u16 = W::PROTO_VERSION;
const V52: u16 = W::PROTO_STATE2;
const V72: u16 = W::PROTO_NETPACK;

fn body42(pos: [f32; 3], hp: f32, events: &[u8]) -> Vec<u8> {
    let mut f = vec![0u8; W::STATE_FIXED];
    for i in 0..3 {
        f[4 * i..4 * i + 4].copy_from_slice(&pos[i].to_le_bytes());
    }
    f[61..65].copy_from_slice(&hp.to_le_bytes());
    f[W::STATE_EVBYTES_OFF..W::STATE_EVBYTES_OFF + 2].copy_from_slice(&(events.len() as u16).to_le_bytes());
    f.extend_from_slice(events);
    f
}

/// A protocol 52 State2 body as winmm packs it (raw position + rotation, small flags).
fn body52(pos: [f32; 3], hp: f32, events: &[u8]) -> Vec<u8> {
    let mut v = Vec::new();
    v.extend_from_slice(&(events.len() as u16).to_le_bytes());
    v.extend_from_slice(&(1u16 | 2).to_le_bytes()); // P_RAW | R_RAW
    v.extend_from_slice(&hp.to_le_bytes());
    for f in [pos[0], pos[1], pos[2], 0.0, 0.0, 0.0, 1.0] {
        v.extend_from_slice(&f.to_le_bytes());
    }
    v.extend_from_slice(&[0, 0, 0]);
    v.extend_from_slice(&0u32.to_le_bytes());
    v.extend_from_slice(events);
    v
}

/// A protocol 72 State3 body (net-state3.hpp): bitstream with raw position + rotation, full-float health, small flags, then
/// the anim section when given, then the event block.
#[allow(dead_code)]
fn body72(pos: [f32; 3], hp: f32, events: &[u8], anim: &[u8]) -> Vec<u8> {
    body72x(pos, hp, events, anim, 0, None)
}

/// body72 with the 12 flag bits (bit 0 = isAiming) and a camera (mode 2: position + quaternion x y z w as f32)
fn body72x(pos: [f32; 3], hp: f32, events: &[u8], anim: &[u8], flags: u16, cam: Option<[f32; 7]>) -> Vec<u8> {
    let mut w = S3::BitW::new();
    w.put(!anim.is_empty() as u64, 1); // A
    w.put(0, 1);
    w.f32(hp);
    w.put(2, 2);
    for v in pos {
        w.f32(v);
    }
    w.put(3, 2);
    for v in [0.0, 0.0, 0.0, 1.0] {
        w.f32(v);
    }
    w.put(0, 1);
    w.put(flags as u64 & 0xFFF, 12);
    w.put(1, 1);
    w.put(0, 1); // small flags, weaponIk 0
    w.put(0, 1); // shotCount 0
    w.put(0, 2);
    w.put(0, 2); // weapon 0, melee 0
    match cam {
        None => w.put(0, 2), // cam zero
        Some(c) => {
            w.put(2, 2);
            for v in c {
                w.f32(v);
            }
        }
    }
    w.put(0, 1);
    w.put(0, 5); // spine compact, all five absent
    let mut out = Vec::new();
    S3::put_len(&mut out, events.len());
    out.extend_from_slice(&w.bytes());
    if !anim.is_empty() {
        S3::put_len(&mut out, anim.len());
        out.extend_from_slice(anim);
    }
    out.extend_from_slice(events);
    out
}

struct Client {
    sid: u32,
    slot: u8,
    ver: u16,
    addr: SocketAddr,
    chan: EventChannel,
    welcomed: bool,
    rejects: Vec<u8>,
    events: Vec<Event>,
    states: BTreeMap<u8, ([f64; 3], f64)>,
    /// (header sender, sequence, fixed part, event block length) of every State received
    state_log: Vec<(u8, u32, Vec<u8>, usize)>,
    /// (header sender, sequence, anim section) of every State received
    got_anim: Vec<(u8, u32, Vec<u8>)>,
    anims: usize,
    hdr_vers: BTreeSet<u16>,
    /// (type, entry count, datagram length incl. relay framing) of everything received
    dgrams: Vec<(u8, u32, usize)>,
    seq: u32,
    anim_n: u32,
    pos: [f32; 3],
    hp: f32,
    /// thin tests: flag bits, camera, and anim sections with a real codec kind byte (K every 12th, D between)
    flags: u16,
    cam: Option<[f32; 7]>,
    kinds: bool,
}

impl Client {
    fn new(sid: u32, slot: u8, ver: u16) -> Client {
        Client {
            sid,
            slot,
            ver,
            addr: format!("10.0.0.{}:{}", slot, 40000 + slot as u16).parse().unwrap(),
            chan: EventChannel::new(),
            welcomed: false,
            rejects: vec![],
            events: vec![],
            states: BTreeMap::new(),
            state_log: vec![],
            got_anim: vec![],
            anims: 0,
            hdr_vers: BTreeSet::new(),
            dgrams: vec![],
            seq: 0,
            anim_n: 0,
            pos: [0.0; 3],
            hp: 100.0,
            flags: 0,
            cam: None,
            kinds: false,
        }
    }
    fn fmt(&self) -> W::Fmt {
        W::Fmt::of(self.ver).unwrap_or(W::Fmt::Full)
    }
    fn dgram(&mut self, ptype: u8, body: &[u8]) -> Vec<u8> {
        self.seq += 1;
        let pkt = W::packet_v(ptype, self.slot, self.seq, self.ver, body);
        let mut d = vec![0x02];
        d.extend_from_slice(&self.sid.to_le_bytes());
        d.push(self.slot);
        d.push(0);
        d.extend_from_slice(&pkt);
        d
    }
    fn raw(&mut self, srv: &mut Server, now: f64, ptype: u8, body: &[u8]) {
        let d = self.dgram(ptype, body);
        srv.datagram(&d, self.addr, now);
    }
    fn join(&mut self, srv: &mut Server, now: f64) {
        let mut h = vec![0x00];
        h.extend_from_slice(&self.sid.to_le_bytes());
        h.push(self.slot);
        srv.datagram(&h, self.addr, now);
        let mut body = format!("P{}", self.slot).into_bytes();
        body.resize(64, 0);
        self.raw(srv, now, W::HELLO, &body);
    }
    /// A section that differs every frame: keyframes (200 B) every 12th frame, deltas (9 B) between.
    fn next_anim(&mut self) -> Vec<u8> {
        self.anim_n += 1;
        let n = if self.anim_n % 12 == 1 { 200 } else { 9 };
        let mut v = vec![self.slot, self.anim_n as u8];
        if self.kinds {
            v[0] = if n == 200 { 1 } else { 2 }; // anim-codec2 kind: 1 = K, 2 = D
        }
        v.extend((0..n - 2).map(|i| (self.anim_n + i) as u8));
        v
    }
    fn state_dgram(&mut self, now: f64) -> Vec<u8> {
        let blk = self.chan.write_block(now);
        let b = if self.ver == V72 {
            let a = self.next_anim();
            body72x(self.pos, self.hp, &blk, &a, self.flags, self.cam)
        } else if self.ver == V52 {
            body52(self.pos, self.hp, &blk)
        } else {
            body42(self.pos, self.hp, &blk)
        };
        self.dgram(W::STATE, &b)
    }
    fn send_state(&mut self, srv: &mut Server, now: f64) {
        let d = self.state_dgram(now);
        srv.datagram(&d, self.addr, now);
    }
    fn recv(&mut self, d: &[u8]) {
        if d[0] == 0x01 {
            return;
        }
        assert!(d[0] == 2 && d[5] == 0 && d[6] == self.slot);
        let pkt = &d[7..];
        let (ver, ptype, sender, seq) = W::parse_header(pkt).unwrap();
        self.hdr_vers.insert(ver);
        let body = &pkt[W::HDR_LEN..];
        match ptype {
            W::BUNDLE => {
                let ents = S3::bundle_parse(body);
                assert_eq!(ents.len() as u32, seq, "Bundle count in the header");
                self.dgrams.push((ptype, ents.len() as u32, d.len()));
                for (s, q, b) in ents {
                    self.state(s, q, &b);
                }
            }
            W::STATE => {
                self.dgrams.push((ptype, 1, d.len()));
                self.state(sender, seq, body);
            }
            _ => {
                self.dgrams.push((ptype, 1, d.len()));
                match ptype {
                    W::WELCOME => self.welcomed = true,
                    W::REJECT => self.rejects.push(body[0]),
                    W::ANIMCMD => self.anims += 1,
                    _ => {}
                }
            }
        }
    }
    fn state(&mut self, sender: u8, seq: u32, body: &[u8]) {
        assert_ne!(sender, self.slot);
        let p = self.fmt().parts(body).unwrap_or_else(|| panic!("State parses: {:?}", body));
        self.states.insert(sender, (p.pos, p.hp));
        self.state_log.push((sender, seq, p.fixed.clone(), p.events.len()));
        let anim = if self.ver == V72 { S3::state_anim(body).to_vec() } else { vec![] };
        self.got_anim.push((sender, seq, anim));
        if !p.events.is_empty() {
            let e = self.chan.read_block(&p.events);
            self.events.extend(e);
        }
    }
    fn got(&self, etype: u8) -> usize {
        self.events.iter().filter(|e| e.0 == etype).count()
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
    /// players in slots 0..n (team = slot & 1), each on protocol `vers[slot]` (default the netpack one); State cap 30 Hz (the
    /// binary's default, which a packed match must not apply)
    fn new(n: u8, vers: &[(u8, u16)]) -> World {
        let log = Arc::new(Mutex::new(Vec::new()));
        let mut srv = Server::new("s3cret", BTreeMap::new(), Rng::new(1), Log::Capture(log.clone()), 30.0);
        let sid = 0x1234ABCD;
        let roster: Vec<String> = (0..n).map(|s| format!("\"{}\": {{\"name\": \"P{}\", \"team\": {}}}", s, s, s % 2)).collect();
        let req = json::parse(&format!(
            "{{\"op\": \"create\", \"sid\": {}, \"roster\": {{{}}}, \"map\": 19, \"spawns\": 8, \"mode\": \"\", \"lives\": 20, \"duration\": 900}}",
            sid,
            roster.join(", ")
        ))
        .unwrap();
        assert_eq!(srv.control(&req, 1000.0).unwrap().get("ev"), Some(&Json::str("created")));
        let vmap: BTreeMap<u8, u16> = vers.iter().copied().collect();
        let c = (0..n).map(|s| (s, Client::new(sid, s, *vmap.get(&s).unwrap_or(&V72)))).collect();
        World { t: 1000.0, srv, sid, c, log }
    }
    fn m(&self) -> &matchd::game::Match {
        &self.srv.matches[&self.sid]
    }
    fn mm(&mut self) -> &mut matchd::game::Match {
        self.srv.matches.get_mut(&self.sid).unwrap()
    }
    fn cl(&mut self, s: u8) -> &mut Client {
        self.c.get_mut(&s).unwrap()
    }
    fn pump(&mut self) {
        let out: Vec<_> = self.srv.udp_out.drain(..).collect();
        for (addr, d) in out {
            for c in self.c.values_mut() {
                if c.addr == addr {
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
        self.pump();
    }
    fn join_all(&mut self) {
        let k: Vec<u8> = self.c.keys().copied().collect();
        for s in k {
            self.join(s);
        }
    }
    fn state_of(&mut self, s: u8) {
        let t = self.t;
        let mut c = self.c.remove(&s).unwrap();
        c.send_state(&mut self.srv, t);
        self.c.insert(s, c);
    }
    fn run(&mut self, secs: f64) {
        let end = self.t + secs;
        while self.t < end {
            self.t += 1.0 / 60.0;
            let k: Vec<u8> = self.c.keys().copied().collect();
            for s in k {
                if self.c[&s].welcomed {
                    self.state_of(s);
                }
            }
            let t = self.t;
            self.srv.tick(t);
            self.pump();
        }
    }
    fn logged(&self, pat: &str) -> bool {
        self.log.lock().unwrap().iter().any(|l| l.contains(pat))
    }
    fn clear(&mut self) {
        for c in self.c.values_mut() {
            c.state_log.clear();
            c.got_anim.clear();
            c.dgrams.clear();
        }
    }
}

#[test]
fn join_72() {
    let mut w = World::new(2, &[]);
    w.join_all();
    assert!(w.c.values().all(|c| c.welcomed), "72: both players welcomed");
    assert!(w.m().ver == Some(V72) && w.m().fmt == W::Fmt::Netpack, "72: the match locked the netpack protocol");
    assert!(w.logged(&format!("protocol {}", V72)), "72: logged once");
    w.run(0.5);
    for c in w.c.values() {
        assert_eq!(c.hdr_vers, BTreeSet::from([V72]), "72: every packet the server sends carries the match's version");
    }
    w.cl(0).pos = [12.5, 3.0, -40.25];
    w.cl(0).hp = 61.0;
    w.run(0.1);
    assert_eq!(w.c[&1].states[&0], ([12.5, 3.0, -40.25], 61.0), "72: the other player sees the position and health");
    let p = &w.m().peers[&0];
    assert!(p.pos == Some([12.5, 3.0, -40.25]) && p.hp == 61.0, "72: the server reads position / health");
}

#[test]
fn anim_forward_every_frame() {
    let mut w = World::new(3, &[]);
    w.join_all();
    w.run(0.05);
    let sent0 = w.c[&0].anim_n;
    w.clear();
    w.run(2.0);
    let sent1 = w.c[&0].anim_n;
    for r in [1u8, 2] {
        let mut got: Vec<u8> = w.c[&r].got_anim.iter().filter(|x| x.0 == 0 && !x.2.is_empty()).map(|x| x.2[1]).collect();
        let mut want: Vec<u8> = (sent0 + 1..=sent1).map(|i| i as u8).collect();
        got.sort();
        want.sort();
        assert_eq!(got, want, "72: slot {} gets EVERY frame's anim section of slot 0 (30 Hz cap not applied)", r);
    }
    assert!(w.c[&1].got_anim.iter().all(|x| x.2.is_empty() || x.2[0] == x.0), "72: each section arrives under its own sender");
    let keys = w.c[&1].got_anim.iter().filter(|x| x.0 == 0 && x.2.len() == 200).count();
    assert!(keys >= 9, "72: keyframes (200 B, two-byte length) pass whole ({})", keys);
    assert_eq!(w.m().stats.state_dropped, 0, "72: nothing thinned");
}

#[test]
fn events_with_anim() {
    let mut w = World::new(2, &[]);
    w.join_all();
    w.run(0.1);
    let t = w.t;
    w.cl(0).chan.queue(EV_CHAT, 0, 0xFF, b"hello there", t);
    w.run(0.3);
    assert!(w.c[&1].events.iter().any(|e| e.0 == EV_CHAT && e.3 == b"hello there"), "72: an event in a State with an anim section is relayed");
    let t = w.t;
    w.mm().send_event(0x52, b"srv", 1, t);
    w.run(0.2);
    assert!(w.c[&1].got(0x52) > 0, "72: a server event rides on a forwarded State that also carries an anim section");
    let st: Vec<_> = w.c[&1].state_log.iter().filter(|x| x.3 > 0).collect();
    assert!(!st.is_empty() && st.iter().all(|x| S3::state_info(&x.2).is_some()), "72: State + anim + event block stay consistent");
}

#[test]
fn carrier_drops_anim() {
    let mut w = World::new(3, &[]);
    w.join_all();
    w.run(0.3);
    // slots 1 and 2 go quiet: slot 0 only gets carriers from here on
    w.cl(1).welcomed = false;
    w.cl(2).welcomed = false;
    let last: BTreeMap<u8, (u32, Option<[f64; 3]>)> = [1u8, 2].iter().map(|&s| (s, (w.m().peers[&s].seq, w.m().peers[&s].pos))).collect();
    for s in [1u8, 2] {
        assert!(!S3::state_anim(w.m().peers[&s].fixed.as_ref().unwrap()).is_empty(), "72: the stored fixed part keeps the anim section");
    }
    w.clear();
    let t = w.t;
    w.mm().send_event(0x52, b"carry", 0, t);
    w.run(0.2);
    let a = &w.c[&0];
    let carried: Vec<usize> = (0..a.state_log.len()).filter(|&i| a.state_log[i].3 > 0).collect();
    assert!(a.got(0x52) > 0 && !carried.is_empty(), "72: an event owed to a quiet link reaches it in a carrier");
    let e = &a.state_log[carried[0]];
    assert!(e.0 == 1 || e.0 == 2, "72: carrier = another player's stored State");
    assert_eq!(e.1, last[&e.0].0, "72: carrier keeps the sequence");
    assert!(a.got_anim[carried[0]].2.is_empty(), "72: the carrier copy has no anim section");
    assert_eq!(Some(S3::state_info(&e.2).unwrap().0), last[&e.0].1, "72: ...but the same position");
    let n = a.state_log.len();
    w.run(2.0);
    let a = &w.c[&0];
    assert!(a.state_log.len() - n >= 1 && a.got_anim[n..].iter().all(|x| x.2.is_empty()), "72: keepalive carriers carry no anim either");
}

#[test]
fn lone_player_72() {
    let mut w = World::new(1, &[]);
    w.join_all();
    w.run(2.5);
    let a = &w.c[&0];
    assert!(a.got(W::EV_TIMER_SYNC) >= 1, "72: the lone player gets the server's events through packed carriers");
    let cs: Vec<_> = a.state_log.iter().filter(|e| e.0 != 0).collect();
    assert!(!cs.is_empty() && cs.iter().all(|e| S3::state_info(&e.2).unwrap().0[1] < -1000.0), "72: lone carrier = packed State far below the map");
}

#[test]
fn no_msg7_in_72() {
    let mut w = World::new(2, &[]);
    w.join_all();
    let t = w.t;
    let mut c = w.c.remove(&0).unwrap();
    c.raw(&mut w.srv, t, W::ANIMCMD, &[0u8; 40]);
    w.c.insert(0, c);
    w.pump();
    assert_eq!(w.c[&1].anims, 0, "72: a msg 7 is not relayed (the anim lives in the State)");
    let mut w2 = World::new(2, &[(0, V42), (1, V42)]);
    w2.join_all();
    let t = w2.t;
    let mut c = w2.c.remove(&0).unwrap();
    c.raw(&mut w2.srv, t, W::ANIMCMD, &[0u8; 40]);
    w2.c.insert(0, c);
    w2.pump();
    assert_eq!(w2.c[&1].anims, 1, "42: msg 7 still relayed");
}

#[test]
fn mixed_versions_refused() {
    let mut w = World::new(3, &[(0, V72), (1, V42), (2, V52)]);
    w.join_all();
    assert!(w.c[&0].welcomed, "mixed: the first Hello (72) is accepted");
    assert!(!w.c[&1].welcomed && w.c[&1].rejects == [W::REJECT_VERSION], "mixed: a 42 client in a 72 match is refused");
    assert!(!w.c[&2].welcomed && w.c[&2].rejects == [W::REJECT_VERSION], "mixed: a 52 client in a 72 match is refused");
    assert!(w.c[&1].hdr_vers == BTreeSet::from([V72]), "mixed: the reject names the match's version");
    let mut w2 = World::new(2, &[(0, V42), (1, V72)]);
    w2.join_all();
    assert!(w2.c[&0].welcomed && w2.m().ver == Some(V42) && !w2.c[&1].welcomed, "mixed: a 42 match refuses a 72 client");
    let mut w3 = World::new(1, &[(0, 99)]);
    w3.join_all();
    assert!(!w3.c[&0].welcomed && w3.m().ver.is_none(), "an unknown version is refused and does not lock the match");
}

#[test]
fn proto_52() {
    let mut w = World::new(2, &[(0, V52), (1, V52)]);
    w.join_all();
    w.cl(0).pos = [1.0, 2.0, 3.0];
    w.run(0.3);
    assert!(w.m().ver == Some(V52) && w.c[&1].states[&0].0 == [1.0, 2.0, 3.0], "52: packed State without anim section works too");
    // and the carrier parses as a 52 State
    let c = S2::server_state(&[1, 2]);
    assert_eq!(S2::state_events(&c), &[1, 2]);
}

#[test]
fn bundle() {
    let mut w = World::new(4, &[]);
    w.join_all();
    w.run(0.1);
    w.clear();
    w.run(2.0);
    let a = &w.c[&0];
    let st: Vec<_> = a.dgrams.iter().filter(|d| d.0 == W::STATE || d.0 == W::BUNDLE).collect();
    let bun: Vec<_> = st.iter().filter(|d| d.0 == W::BUNDLE).collect();
    assert!(!bun.is_empty() && bun.iter().all(|d| d.1 >= 2), "bundle: the others' States reach a link as Bundles ({} Bundles, {} plain)", bun.len(), st.len() - bun.len());
    assert!(st.len() <= 2 * 121 + 10, "bundle: about one datagram per tick per link, not one per sender ({})", st.len());
    let max = w.c.values().flat_map(|c| c.dgrams.iter().map(|d| d.2)).max().unwrap();
    assert!(max <= 1472, "bundle: no datagram over 1472 B ({})", max);
    for s in [1u8, 2, 3] {
        let ns: Vec<u8> = a.got_anim.iter().filter(|x| x.0 == s && !x.2.is_empty()).map(|x| x.2[1]).collect();
        assert!(ns.len() >= 115, "bundle: slot {}'s frames arrive ({})", s, ns.len());
    }
    let mut seqs: BTreeMap<u8, u32> = BTreeMap::new();
    for (snd, seq, _) in &a.got_anim {
        assert!(seqs.get(snd).map_or(true, |&l| *seq > l), "bundle: each sender's sequence only goes up inside and across Bundles");
        seqs.insert(*snd, *seq);
    }
    let (b, n) = (w.m().stats.bundles, w.m().stats.bundled);
    assert!(b > 0 && n >= 2 * b, "bundle: stats count Bundles / entries ({} / {})", b, n);
    let t = w.t;
    w.cl(0).chan.queue(EV_CHAT, 0, 0xFF, b"in a bundle", t);
    w.run(0.3);
    for s in [1u8, 2, 3] {
        assert!(w.c[&s].events.iter().any(|e| e.0 == EV_CHAT && e.3 == b"in a bundle"), "bundle: event blocks inside Bundle entries are read");
    }
}

#[test]
fn bundle_split_and_plain() {
    let mut w = World::new(8, &[]);
    w.join_all();
    w.run(0.1);
    w.clear();
    for c in w.c.values_mut() {
        c.anim_n = 0; // every sender sends a 200 B keyframe on the same tick: 7 x ~255 B > one datagram
    }
    for s in 0..8u8 {
        w.state_of(s);
    }
    w.srv.flush();
    w.pump();
    let a = &w.c[&0];
    let bun: Vec<_> = a.dgrams.iter().filter(|d| d.0 == W::BUNDLE).collect();
    let plain = a.dgrams.iter().filter(|d| d.0 == W::STATE).count() as u32;
    assert!(
        bun.len() >= 2 && bun.iter().map(|d| d.1).sum::<u32>() + plain == 7 && bun.iter().all(|d| d.2 <= 1472),
        "bundle: 7 keyframe States split over {} datagrams, each <= 1472 B ({:?})",
        bun.len(),
        bun.iter().map(|d| d.2).collect::<Vec<_>>()
    );

    let mut w2 = World::new(2, &[]);
    w2.join_all();
    w2.run(0.5);
    assert!(!w2.c[&0].dgrams.iter().any(|d| d.0 == W::BUNDLE), "bundle: one other player = plain msg 5");

    let mut w3 = World::new(4, &[]);
    w3.mm().bundle = false; // what T2R_MATCHD_BUNDLE=0 sets (env read in Match::new; not set here: tests run in parallel)
    w3.join_all();
    w3.run(0.5);
    assert!(!w3.c.values().any(|c| c.dgrams.iter().any(|d| d.0 == W::BUNDLE)) && !w3.c[&0].got_anim.is_empty(), "bundles off: plain States only, still forwarded");

    let mut w4 = World::new(4, &[(0, V52), (1, V52), (2, V52), (3, V52)]);
    w4.join_all();
    w4.run(0.5);
    assert!(!w4.c.values().any(|c| c.dgrams.iter().any(|d| d.0 == W::BUNDLE)), "52: never Bundles");
}

#[test]
fn drain() {
    // three States read in one pass over the socket leave as ONE Bundle to the 4th player (main.rs: datagrams, flush, send)
    let mut w = World::new(4, &[]);
    w.join_all();
    w.run(0.1);
    w.clear();
    for s in 1..4u8 {
        w.state_of(s);
    }
    w.srv.flush();
    w.pump();
    let d: Vec<_> = w.c[&0].dgrams.iter().map(|d| (d.0, d.1)).collect();
    assert_eq!(d, vec![(W::BUNDLE, 3)], "drain: one Bundle");
}

#[test]
fn flood_72() {
    let mut w = World::new(8, &[]);
    w.join_all();
    w.run(0.2);
    w.clear();
    w.srv.udp_out.clear();
    let mut bytes = 0usize;
    let mut ndg = 0usize;
    let t0 = std::time::Instant::now();
    let end = w.t + 10.0;
    let mut srv_s = 0.0;
    while w.t < end {
        w.t += 1.0 / 60.0;
        let t = w.t;
        let ds: Vec<(SocketAddr, Vec<u8>)> = w.c.values_mut().map(|c| (c.addr, c.state_dgram(t))).collect();
        let s0 = std::time::Instant::now();
        for (a, d) in &ds {
            w.srv.datagram(d, *a, t);
        }
        w.srv.flush();
        w.srv.tick(t);
        srv_s += s0.elapsed().as_secs_f64();
        for (_, d) in &w.srv.udp_out {
            bytes += d.len();
        }
        w.pump();
    }
    let all = t0.elapsed().as_secs_f64();
    let fw: usize = w.c.values().map(|c| c.got_anim.iter().filter(|x| !x.2.is_empty()).count()).sum();
    assert!(fw >= 8 * 7 * 590, "72 flood: every frame of 8 players forwarded to 7 others ({})", fw);
    for c in w.c.values() {
        ndg += c.dgrams.iter().filter(|d| d.0 == W::STATE || d.0 == W::BUNDLE).count();
    }
    println!(
        "72 flood: 8 players 10 s at 60 Hz: server {:.3} s ({:.2} % of one core), all {:.2} s; {} datagrams out ({:.0} per link per s), {:.1} KB/s egress",
        srv_s,
        srv_s * 10.0,
        all,
        ndg,
        ndg as f64 / 8.0 / 10.0,
        bytes as f64 / 10.0 / 1024.0
    );
    assert!(ndg <= 8 * 10 * (60 + 5 + 2), "72 flood: one datagram per link per tick, +1 on overflowing keyframe ticks ({})", ndg);
}

// ---------------------------------------------------------------- per-receiver State rate (thin.rs)

/// 0 at the origin, 1 50 m ahead of 0's camera (+Z), 2 50 m behind it; every camera looks along +Z (identity quaternion).
fn thin_world(mode: u8) -> World {
    let mut w = World::new(3, &[]);
    let z = [0.0f32, 50.0, -50.0];
    for s in 0..3u8 {
        let c = w.cl(s);
        c.pos = [0.0, 0.0, z[s as usize]];
        c.cam = Some([0.0, 1.6, z[s as usize], 0.0, 0.0, 0.0, 1.0]);
        c.kinds = true;
    }
    w.mm().thin = matchd::thin::Thin::new(matchd::thin::Cfg { mode, ..matchd::thin::Cfg::default_on() });
    w.join_all();
    w.run(1.0);
    w.clear();
    w
}

fn from(w: &World, r: u8, s: u8) -> Vec<(u32, Vec<u8>)> {
    w.c[&r].got_anim.iter().filter(|x| x.0 == s).map(|x| (x.1, x.2.clone())).collect()
}

#[test]
fn thin_far_and_view() {
    let mut w = thin_world(2);
    let k0 = w.c[&2].anim_n;
    w.run(3.0);
    let keys_sent = (k0 + 1..=w.c[&2].anim_n).filter(|i| i % 12 == 1).count();
    let a = from(&w, 0, 1);
    let b = from(&w, 0, 2);
    eprintln!("0 got {} from 1 (in view), {} from 2 (behind), keys {}; stats {:?}", a.len(), b.len(), keys_sent, w.m().thin.stats);
    assert!(a.len() >= 175, "in view at 50 m: every frame ({})", a.len());
    assert!(b.len() >= 40 && b.len() <= 75, "behind at 50 m: ~15 Hz plus keyframes, not 60 ({})", b.len());
    let keys_got = b.iter().filter(|x| x.1[0] == 1).count();
    assert_eq!(keys_got, keys_sent, "every keyframe goes, thinned or not");
    for v in [&a, &b] {
        for p in v.windows(2) {
            assert_eq!(p[1].0, p[0].0 + 1, "renumbered: no gap where frames were skipped");
        }
    }
    let st = w.m().thin.stats;
    assert!(st.skip_frames > 0 && st.far > 0, "stats count the skips: {:?}", st);
    // 1 and 2 see 0 behind / 0 ahead: 2 looks at 0 (50 m ahead, in the cone) at full rate, 1 does not
    assert!(from(&w, 2, 0).len() >= 175, "2 sees 0 ahead");
    assert!(from(&w, 1, 0).len() <= 75, "1 has 0 behind it");
    assert!(w.m().status().dump().contains("skip_pct"), "status shows the thin counters");
}

#[test]
fn thin_scope_full_rate() {
    let mut w = thin_world(2);
    // 2 aims down +Z: 1 is 100 m ahead, beyond the 80 m view range but inside the 12 deg scope cone
    w.cl(2).flags = 1;
    w.run(0.2);
    w.clear();
    w.run(3.0);
    assert!(from(&w, 2, 1).len() >= 175, "aiming at a far player: full rate ({})", from(&w, 2, 1).len());
    w.cl(2).flags = 0;
    w.run(1.0);
    w.clear();
    w.run(3.0);
    assert!(from(&w, 2, 1).len() <= 75, "not aiming, 100 m: thinned again ({})", from(&w, 2, 1).len());
}

#[test]
fn thin_flag_change_goes_at_once() {
    let mut w = thin_world(2);
    w.run(0.5);
    w.clear();
    w.cl(2).flags = 1 << 3;
    w.run(1.0 / 60.0);
    assert_eq!(from(&w, 0, 2).len(), 1, "a flag change is never held back");
}

#[test]
fn thin_real_loss_kept() {
    let mut w = thin_world(2);
    let mut lost = 0u32;
    for i in 0..180 {
        if i % 20 == 0 {
            w.cl(2).seq += 2; // two frames lost on 2's uplink
            lost += 2;
        }
        w.run(1.0 / 60.0);
    }
    let b = from(&w, 0, 2);
    let gaps: u32 = b.windows(2).map(|p| p[1].0 - p[0].0 - 1).sum();
    assert!(gaps + 2 >= lost && gaps <= lost, "the receiver still sees the sender's real loss: {} of {}", gaps, lost);
    let a = from(&w, 1, 2); // 1 has 2 behind it too: thinned, same loss
    let gaps1: u32 = a.windows(2).map(|p| p[1].0 - p[0].0 - 1).sum();
    assert!(gaps1 + 2 >= lost && gaps1 <= lost, "per receiver: {} of {}", gaps1, lost);
}

#[test]
fn thin_dead_sender() {
    let mut w = thin_world(2);
    w.mm().ss[1].dead = true;
    w.run(0.3);
    w.clear();
    w.run(3.0);
    let a = from(&w, 0, 1);
    assert!(a.len() <= 40, "dead, even in view: ~5 Hz plus keyframes ({})", a.len());
    assert!(a.len() >= 15, "dead still updates ({})", a.len());
}

#[test]
fn thin_log_only_sends_all() {
    let mut w = thin_world(1);
    w.run(3.0);
    let b = from(&w, 0, 2);
    assert!(b.len() >= 175, "mode 1 sends every frame ({})", b.len());
    for p in b.windows(2) {
        assert_eq!(p[1].0, p[0].0 + 1, "mode 1 keeps the sender's own sequence");
    }
    let st = w.m().thin.stats;
    assert!(st.skip_frames > 0 && st.skip_bytes > 0, "mode 1 counts what it would skip: {:?}", st);
}

#[test]
fn thin_carrier_duplicates_renumbered_seq() {
    let mut w = thin_world(2);
    w.run(0.5);
    // only 2 keeps sending: 0 is owed a block, 1's stream to 0 is the donor
    let t = w.t;
    w.mm().send_event(0x55, &[1, 2, 3], 0, t);
    w.clear();
    let last = [w.m().thin.last_out(1, 0), w.m().thin.last_out(2, 0)];
    let mut c2 = w.c.remove(&2).unwrap();
    let mut c1 = w.c.remove(&1).unwrap();
    for _ in 0..30 {
        w.t += 1.0 / 60.0;
        let t = w.t;
        w.srv.tick(t);
        w.pump();
    }
    let _ = (&mut c1, &mut c2);
    let got: Vec<(u8, u32)> = w.c[&0].state_log.iter().map(|x| (x.0, x.1)).collect();
    w.c.insert(1, c1);
    w.c.insert(2, c2);
    assert!(!got.is_empty(), "a carrier went to 0");
    eprintln!("carrier states to 0: {:?}, last out {:?}", got, last);
    for (s, q) in &got {
        assert!(*s == 1 || *s == 2, "a type (a) carrier");
        assert_eq!(Some(*q), last[*s as usize - 1], "the carrier repeats the renumbered sequence 0 last got from {}", s);
    }
    assert!(w.c[&0].got(0x55) >= 1, "the event arrived on the carrier");
}

#[test]
fn bundle_window() {
    // 8 players, unsynchronized 30 Hz senders: with a 16 ms window each link's Bundle carries several senders
    let run = |win_ms: f64| -> (usize, usize, usize) {
        let mut w = World::new(8, &[]);
        w.mm().bundle_win = win_ms / 1000.0;
        w.join_all();
        let mut t = w.t;
        let mut next: Vec<f64> = (0..8).map(|s| t + s as f64 * 0.0041).collect();
        let mut next_tick = t;
        let end = t + 3.0;
        let (mut dg, mut by, mut ents) = (0usize, 0usize, 0usize);
        while t < end {
            t += 0.001;
            w.t = t;
            for s in 0..8u8 {
                if t >= next[s as usize] {
                    next[s as usize] += 1.0 / 30.0;
                    w.state_of(s);
                }
            }
            w.srv.flush_due(t);
            if t >= next_tick {
                next_tick += 1.0 / 60.0;
                w.srv.tick(t);
            }
            w.pump();
        }
        for c in w.c.values() {
            for d in &c.dgrams {
                if d.0 == W::BUNDLE || d.0 == W::STATE {
                    dg += 1;
                    by += d.2 + 28;
                    ents += d.1 as usize;
                }
            }
        }
        (dg, by, ents)
    };
    let (d0, b0, e0) = run(0.0);
    let (d1, b1, e1) = run(16.0);
    let (d8, b8, _) = run(8.0);
    eprintln!("window 8 ms: {} datagrams {} B", d8, b8);
    eprintln!("window 0: {} datagrams {} B {} States; window 16 ms: {} datagrams {} B {} States", d0, b0, e0, d1, b1, e1);
    assert!((e1 as f64) >= 0.97 * e0 as f64, "every State still arrives ({} vs {})", e1, e0);
    assert!((d1 as f64) < 0.5 * d0 as f64, "fewer datagrams ({} vs {})", d1, d0);
    assert!(b1 < b0, "fewer bytes");
}
