//! Match recording (rec.rs) and the replay hub (replay.rs): a synthetic protocol 72 match goes through a recording Server, then the
//! recording is played into one reviewer client, checked the way winmm's client checks what it gets (host link sender 0, never its own
//! slot, per-sender sequences that always grow, Welcome with its slot, a host link that never goes quiet for 5 s).

use matchd::channel::{Event, EventChannel};
use matchd::game::{MARK_DEATH, MARK_DOWN, MARK_EXEC, MSG_DOWNED};
use matchd::json;
use matchd::log::Log;
use matchd::rec::{self, RecCfg};
use matchd::replay::{self, Replay};
use matchd::rng::Rng;
use matchd::server::Server;
use matchd::wire as W;
use matchd::wire_s3 as S3;
use std::collections::BTreeMap;
use std::net::SocketAddr;

const V72: u16 = W::PROTO_NETPACK;
const EV_CHAT: u8 = 1;

/// State3 body: raw position, full-float health, small flags; weapon field mode `wmode` (0 zero, 1 same, 2 full id), melee zero,
/// no camera, then the anim section and the event block.
fn body72(pos: [f32; 3], hp: f32, wmode: u8, events: &[u8], anim: &[u8]) -> Vec<u8> {
    let mut w = S3::BitW::new();
    w.put(!anim.is_empty() as u64, 1);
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
    w.put(0, 12);
    w.put(1, 1);
    w.put(0, 1);
    w.put(0, 1); // no shot count
    w.put(wmode as u64, 2);
    if wmode == 2 {
        w.put(0x1234_5678_9ABC_DEF0, 64);
    }
    w.put(0, 2); // melee zero
    w.put(0, 2); // no camera
    w.put(0, 1);
    w.put(0, 5);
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

fn death(victim: u8, killer: u8) -> Vec<u8> {
    let mut v = vec![0u8; 9];
    v.push(victim);
    v.push(killer);
    v
}

fn tmpdir(tag: &str) -> std::path::PathBuf {
    let d = std::env::temp_dir().join(format!("t2rr-test-{}-{}", tag, std::process::id()));
    let _ = std::fs::remove_dir_all(&d);
    std::fs::create_dir_all(&d).unwrap();
    d
}

struct Player {
    slot: u8,
    addr: SocketAddr,
    chan: EventChannel,
    seq: u32,
    n: u32,
}

impl Player {
    fn dgram(&mut self, sid: u32, ptype: u8, body: &[u8]) -> Vec<u8> {
        self.seq += 1;
        let pkt = W::packet_v(ptype, self.slot, self.seq, V72, body);
        let mut d = vec![0x02];
        d.extend_from_slice(&sid.to_le_bytes());
        d.push(self.slot);
        d.push(0);
        d.extend_from_slice(&pkt);
        d
    }
    fn state(&mut self, sid: u32, now: f64) -> Vec<u8> {
        self.n += 1;
        let blk = self.chan.write_block(now);
        // weapon: full id every 12th frame, "same" between (as winmm's kSlowWindow rule sends a held weapon)
        let wmode = if self.n % 12 == 1 { 2 } else { 1 };
        let anim: Vec<u8> = if self.n % 12 == 1 { vec![1; 40] } else { vec![2; 6] };
        let pos = [self.slot as f32, 0.0, self.n as f32 * 0.01];
        let b = body72(pos, 100.0, wmode, &blk, &anim);
        self.dgram(sid, W::STATE, &b)
    }
}

/// Record a match: `n` players in slots 0..n, `secs` seconds at 30 Hz; slot 1 sends a chat at 5 s; returns the file bytes.
fn record(n: u8, secs: f64) -> Vec<u8> {
    record_ev(n, secs, false)
}

/// `fights`: slot 1 downs slot 2 at +6 s and executes it at +8 s; slot 3 dies with no killer at +10 s (needs n >= 4).
fn record_ev(n: u8, secs: f64, fights: bool) -> Vec<u8> {
    let dir = tmpdir(&format!("rec{}{}", n, fights as u8));
    let mut srv = Server::new("s", BTreeMap::new(), Rng::new(7), Log::Null, 30.0);
    srv.rec_cfg = Some(RecCfg { dir: dir.clone(), keep_h: 6.0, max_total: 1 << 40, max_file: 1 << 30 });
    let sid: u32 = 0x00C0FFEE;
    let roster: Vec<String> = (0..n).map(|s| format!("\"{}\": {{\"name\": \"P{}\", \"team\": {}}}", s, s, s % 2)).collect();
    let req = json::parse(&format!("{{\"op\": \"create\", \"sid\": {}, \"gen\": 5, \"roster\": {{{}}}, \"map\": 19, \"spawns\": 8, \"mode\": \"\", \"lives\": 20, \"duration\": 900}}", sid, roster.join(", "))).unwrap();
    srv.control(&req, 1000.0).unwrap();
    let mut ps: Vec<Player> = (0..n).map(|s| Player { slot: s, addr: format!("10.1.0.{}:5000", s).parse().unwrap(), chan: EventChannel::new(), seq: 0, n: 0 }).collect();
    let mut t = 1000.0;
    for p in ps.iter_mut() {
        let mut h = vec![0x00];
        h.extend_from_slice(&sid.to_le_bytes());
        h.push(p.slot);
        srv.datagram(&h, p.addr, t);
        let mut body = format!("P{}", p.slot).into_bytes();
        body.resize(64, 0);
        let d = p.dgram(sid, W::HELLO, &body);
        srv.datagram(&d, p.addr, t);
    }
    let mut frame = 0u64;
    let mut chatted = false;
    while t < 1000.0 + secs {
        t += 1.0 / 60.0;
        frame += 1;
        if frame % 2 == 0 {
            for p in ps.iter_mut() {
                if p.slot == 1 && !chatted && t >= 1005.0 {
                    p.chan.queue(EV_CHAT, 1, W::BROADCAST, b"hello", t);
                    chatted = true;
                }
                if fights {
                    let at = |s: f64| t >= 1000.0 + s && t - 2.0 / 60.0 < 1000.0 + s;
                    if p.slot == 2 && at(6.0) {
                        p.chan.queue(MSG_DOWNED, 2, W::BROADCAST, &[1, 1, 0, 0, 15, 1], t);
                    }
                    if p.slot == 2 && at(8.0) {
                        p.chan.queue(W::EV_DEATH, 2, W::BROADCAST, &death(2, 1), t);
                    }
                    if p.slot == 3 && at(10.0) {
                        p.chan.queue(W::EV_DEATH, 3, W::BROADCAST, &death(3, 0xFF), t);
                    }
                }
                let d = p.state(sid, t);
                srv.datagram(&d, p.addr, t);
            }
        }
        srv.tick(t);
        srv.flush();
        srv.udp_out.clear();
    }
    srv.control(&json::parse(&format!("{{\"op\": \"close\", \"sid\": {}}}", sid)).unwrap(), t);
    let files = rec::find(&dir, sid, Some(5));
    assert_eq!(files.len(), 1, "one finished recording: {:?}", std::fs::read_dir(&dir).unwrap().flatten().map(|e| e.path()).collect::<Vec<_>>());
    let b = std::fs::read(&files[0]).unwrap();
    let _ = std::fs::remove_dir_all(&dir);
    b
}

/// The reviewer's client, as winmm checks what the host link brings.
struct Viewer {
    slot: Option<u8>,
    chan: EventChannel,
    last_seq: BTreeMap<u8, u32>,
    states: BTreeMap<u8, u32>,
    events: Vec<Event>,
    /// every receive time (for the 5 s host-link timeout)
    rx_t: Vec<f64>,
    rosters: usize,
    seq: u32,
}

impl Viewer {
    fn new() -> Viewer {
        Viewer { slot: None, chan: EventChannel::new(), last_seq: BTreeMap::new(), states: BTreeMap::new(), events: vec![], rx_t: vec![], rosters: 0, seq: 0 }
    }
    fn take(&mut self, rp: &mut Replay, now: f64) {
        for pkt in rp.out.drain(..).collect::<Vec<_>>() {
            let (_, ptype, sender, seq) = W::parse_header(&pkt).unwrap();
            let body = &pkt[W::HDR_LEN..];
            self.rx_t.push(now);
            match ptype {
                W::WELCOME => self.slot = Some(W::parse_roster(body).0),
                W::ROSTER => self.rosters += 1,
                W::BUNDLE => {
                    for (s, q, b) in S3::bundle_parse(body) {
                        self.state(s, q, &b);
                    }
                }
                W::STATE => self.state(sender, seq, body),
                _ => {}
            }
        }
    }
    fn state(&mut self, sender: u8, seq: u32, body: &[u8]) {
        assert_ne!(Some(sender), self.slot, "a State from the reviewer's own slot");
        let p = S3::parts(body).expect("State3 parses");
        let newer = match self.last_seq.get(&sender) {
            None => true,
            Some(&l) => {
                let d = seq.wrapping_sub(l) as i32;
                d > 0
            }
        };
        if newer {
            self.last_seq.insert(sender, seq);
            *self.states.entry(sender).or_insert(0) += 1;
        }
        if !p.events.is_empty() {
            let e = self.chan.read_block(&p.events);
            self.events.extend(e);
        }
    }
    fn hello(&mut self, rp: &mut Replay, now: f64) {
        let mut body = b"REVIEWER".to_vec();
        body.resize(64, 0);
        self.seq += 1;
        rp.reviewer_packet(&W::packet_v(W::HELLO, 0, self.seq, V72, &body), now);
    }
    fn send_state(&mut self, rp: &mut Replay, now: f64) {
        let blk = self.chan.write_block(now);
        let b = body72([0.0; 3], 100.0, 0, &blk, &[]);
        self.seq += 1;
        let s = self.slot.unwrap_or(0);
        rp.reviewer_packet(&W::packet_v(W::STATE, s, self.seq, V72, &b), now);
    }
    fn max_gap(&self) -> f64 {
        self.rx_t.windows(2).map(|w| w[1] - w[0]).fold(0.0, f64::max)
    }
    fn chats(&self) -> usize {
        self.events.iter().filter(|e| e.0 == EV_CHAT).count()
    }
}

/// Run the replay for `secs` wall seconds at 60 Hz, the viewer sending a State every other frame.
fn run(rp: &mut Replay, v: &mut Viewer, t: &mut f64, secs: f64) {
    let end = *t + secs;
    let mut f = 0u64;
    while *t < end {
        *t += 1.0 / 60.0;
        f += 1;
        if f % 2 == 0 && v.slot.is_some() {
            v.send_state(rp, *t);
        }
        rp.step(1.0 / 60.0, *t);
        rp.flush_due(*t);
        rp.tick(*t);
        v.take(rp, *t);
    }
}

#[test]
fn record_then_info() {
    let b = record(3, 10.0);
    let recs = rec::read_all(&b).unwrap();
    let inf = replay::info(&recs).unwrap();
    assert_eq!(inf.meta.sid, 0x00C0FFEE);
    assert_eq!(inf.meta.map, 19);
    assert_eq!(inf.meta.roster.len(), 3);
    assert_eq!(inf.slots.keys().copied().collect::<Vec<_>>(), vec![0, 1, 2]);
    for (s, (n, _, _, _, name)) in &inf.slots {
        assert!(*n >= 295 && *n <= 302, "slot {} uplink count {}", s, n); // HELLO + 30 Hz x 10 s
        assert_eq!(name, &format!("P{}", s));
    }
    assert!(inf.srv_events.get(&W::EV_TIMER_SYNC).copied().unwrap_or(0) >= 9, "clock syncs recorded: {:?}", inf.srv_events);
    assert!(inf.ended.as_deref().unwrap_or("").contains("daemon"));
    assert!(inf.dur_s > 9.5 && inf.dur_s < 10.5);
    // a cut tail reads up to the cut
    let cut = rec::read_all(&b[..b.len() - 3]).unwrap();
    assert_eq!(cut.len(), recs.len() - 1);
}

#[test]
fn replay_plays_like_live() {
    let b = record(3, 10.0);
    let mut rp = Replay::load(&b, None, 0, Log::Null).unwrap();
    assert_eq!(rp.spectator, 3, "the lowest slot the recording does not use");
    assert!(rp.hidden.is_none());
    let mut v = Viewer::new();
    let mut t = 5000.0;
    v.hello(&mut rp, t);
    v.take(&mut rp, t);
    assert_eq!(v.slot, Some(3), "Welcome carries the reviewer's slot");
    run(&mut rp, &mut v, &mut t, 11.0);
    for s in 0..3u8 {
        let n = v.states.get(&s).copied().unwrap_or(0);
        assert!(n >= 290, "slot {}: {} States reached the reviewer (every recorded frame)", s, n);
    }
    assert_eq!(v.chats(), 1, "the chat event, once");
    assert!(v.events.iter().any(|e| e.0 == W::EV_TIMER_SYNC && e.1 == W::SERVER_SLOT), "recorded clock syncs, sender 0");
    assert!(v.max_gap() < 1.2, "host link never quiet: max gap {:.2} s", v.max_gap());
    assert!(rp.paused, "stops at the end");
    assert!(rp.status().starts_with("T2RR t=10"), "{}", rp.status());
}

#[test]
fn seek_and_pause() {
    let b = record(3, 10.0);
    let mut rp = Replay::load(&b, None, 1, Log::Null).unwrap();
    let mut v = Viewer::new();
    let mut t = 5000.0;
    v.hello(&mut rp, t);
    v.take(&mut rp, t);
    run(&mut rp, &mut v, &mut t, 6.0);
    assert_eq!(v.chats(), 1);
    let before = v.states.clone();

    // pause 8 s: no new frames, the host link stays alive
    rp.command("pause", t);
    let n_rx = v.rx_t.len();
    run(&mut rp, &mut v, &mut t, 8.0);
    assert_eq!(v.states, before, "no new frames while paused");
    assert!(v.rx_t.len() > n_rx, "keepalive carriers while paused");
    assert!(v.max_gap() < 1.2, "max gap {:.2}", v.max_gap());

    // backward seek to 2 s: frames go on with sequences the client takes as newer
    let st = rp.command("seek 2", t);
    assert!(st.contains("t=2.00") && st.contains("paused=1"), "{}", st);
    v.take(&mut rp, t);
    rp.command("play", t);
    run(&mut rp, &mut v, &mut t, 4.0);
    for s in 0..3u8 {
        let n = v.states[&s] - before[&s];
        assert!(n >= 100, "slot {}: {} new frames after the backward seek", s, n);
    }
    assert_eq!(v.chats(), 2, "the 5 s chat plays again after seeking back before it");

    // forward seek past the end of the frames: nothing of the skipped stretch, frames still newer
    let mid = v.states.clone();
    let chats = v.chats();
    rp.command("seek 8.5", t);
    run(&mut rp, &mut v, &mut t, 2.0);
    for s in 0..3u8 {
        let n = v.states[&s] - mid[&s];
        assert!(n >= 30 && n <= 50, "slot {}: {} frames after seeking to 8.5 (1.5 s left at 30 Hz)", s, n);
    }
    assert_eq!(v.chats(), chats, "no burst of skipped events");

    // speed
    let st = rp.command("speed 2", t);
    assert!(st.contains("speed=2"), "{}", st);
}

#[test]
fn first_frame_after_seek_is_self_contained() {
    // after a seek no "same" weapon field may reach the client before a full one (it would read a stale pre-seek copy)
    let b = record(2, 6.0);
    let mut rp = Replay::load(&b, None, 0, Log::Null).unwrap();
    let mut t = 5000.0;
    let mut v = Viewer::new();
    v.hello(&mut rp, t);
    v.take(&mut rp, t);
    run(&mut rp, &mut v, &mut t, 2.0);
    rp.out.clear();
    rp.command("seek 1", t);
    let mut first: BTreeMap<u8, bool> = BTreeMap::new();
    for _ in 0..120 {
        t += 1.0 / 60.0;
        rp.step(1.0 / 60.0, t);
        rp.flush_due(t);
        rp.tick(t);
        for pkt in rp.out.drain(..).collect::<Vec<_>>() {
            let (_, ptype, sender, _) = W::parse_header(&pkt).unwrap();
            let body = &pkt[W::HDR_LEN..];
            let ents = if ptype == W::BUNDLE { S3::bundle_parse(body) } else if ptype == W::STATE { vec![(sender, 0, body.to_vec())] } else { vec![] };
            for (s, _, b) in ents.into_iter().filter(|e| e.0 < 2) {
                // (a free-slot marker carrier, sender 7, is no player)
                let view = S3::parts(&b).unwrap().view;
                first.entry(s).or_insert(!view.slow_same);
            }
        }
    }
    assert_eq!(first.len(), 2);
    assert!(first.values().all(|&ok| ok), "first frame per sender after the seek: {:?}", first);
}

#[test]
fn full_recording_needs_a_hidden_slot() {
    let b = record(W::MAX_SLOTS as u8, 3.0);
    assert!(Replay::load(&b, None, 0, Log::Null).is_err());
    let mut rp = Replay::load(&b, Some(5), 0, Log::Null).unwrap();
    assert_eq!(rp.hidden, Some(5));
    let mut v = Viewer::new();
    let mut t = 5000.0;
    v.hello(&mut rp, t);
    v.take(&mut rp, t);
    assert_eq!(v.slot, Some(5));
    run(&mut rp, &mut v, &mut t, 4.0);
    assert!(!v.states.contains_key(&5));
    assert_eq!(v.states.len(), W::MAX_SLOTS - 1);
}

#[test]
fn keep_and_sweep() {
    let dir = tmpdir("sweep");
    let cfg = RecCfg { dir: dir.clone(), keep_h: 6.0, max_total: 1500, max_file: 1 << 30 };
    for (i, sid) in [1u32, 2, 3].iter().enumerate() {
        let mut r = rec::Recorder::create(&cfg, *sid, 1, 0.0).unwrap();
        r.put(rec::K_META, 0, 0.0, &vec![b'x'; 600]);
        if i == 2 {
            r.keep = true;
        }
        r.finish("test").unwrap();
        std::thread::sleep(std::time::Duration::from_millis(20));
    }
    // 2 files outside keep/ (~640 B each, over the 1500 B cap only with all three): the kept one is never counted or swept
    assert_eq!(rec::sweep(&cfg), 0);
    let cfg2 = RecCfg { max_total: 1000, ..cfg };
    assert_eq!(rec::sweep(&cfg2), 1, "the oldest goes first");
    assert!(rec::find(&dir, 1, None).is_empty());
    assert_eq!(rec::find(&dir, 2, None).len(), 1);
    assert_eq!(rec::find(&dir, 3, None).len(), 1, "kept");
    let _ = std::fs::remove_dir_all(&dir);
}

#[test]
fn marks_index_downs_and_executions() {
    let b = record_ev(4, 14.0, true);
    let rp = Replay::load(&b, None, 0, Log::Null).unwrap();
    let k: Vec<(u8, u8, u8)> = rp.marks.iter().map(|m| (m.kind, m.actor, m.victim)).collect();
    assert_eq!(k, vec![(MARK_DOWN, 1, 2), (MARK_EXEC, 1, 2), (MARK_DEATH, 0xFF, 3)], "marks {:?}", rp.marks);
    let t: Vec<f64> = rp.marks.iter().map(|m| m.t).collect();
    for (got, want) in t.iter().zip([6.0, 8.0, 10.0]) {
        assert!((got - want).abs() < 0.3, "mark times {:?}", t);
    }
    let line = rp.marks_line();
    assert!(line.starts_with("T2RM ") && line.matches(':').count() == 9, "{}", line);
}

#[test]
fn log_lines_and_info_json() {
    let b = record_ev(4, 14.0, true);
    let recs = rec::read_all(&b).unwrap();
    let inf = replay::info(&recs).unwrap();
    // matchd's own lines for the match are in the recording, without the "[sid]" prefix, in time order
    assert!(inf.log.iter().any(|(_, l)| l.starts_with("created: map")), "log {:?}", inf.log);
    assert!(inf.log.iter().any(|(_, l)| l.contains("joined")), "log {:?}", inf.log);
    assert!(inf.log.iter().any(|(_, l)| l.starts_with("death: slot 2")), "log {:?}", inf.log);
    assert!(inf.log.iter().all(|(_, l)| !l.starts_with('[')), "prefix kept: {:?}", inf.log);
    assert!(inf.log.windows(2).all(|w| w[0].0 <= w[1].0));
    // the replay ignores them
    let rp = Replay::load(&b, None, 0, Log::Null).unwrap();
    assert_eq!(rp.marks.len(), 3);
    let j = json::parse(&replay::info_json(&b).unwrap().dump()).unwrap();
    assert_eq!(j.get("roster").and_then(|r| r.get("1")).and_then(|e| e.get("team")).and_then(|t| t.as_i64()), Some(1));
    assert!(j.get("roster").and_then(|r| r.get("3")).is_some());
    let marks = match j.get("marks") {
        Some(json::Json::Arr(v)) => v.clone(),
        other => panic!("marks {:?}", other.map(|x| x.dump())),
    };
    assert_eq!(marks.len(), 3);
    assert_eq!(marks[1].dump(), json::parse(&marks[1].dump()).unwrap().dump());
    assert!(j.get("start_unix").and_then(|v| v.as_i64()).unwrap_or(0) > 1_600_000_000);
    assert!(j.get("log_lines").and_then(|v| v.as_i64()).unwrap_or(0) >= 3);
    assert!(j.get("marks_error").is_none());
    assert_eq!(j.get("sid").map(|v| v.as_string().len()), Some(8));
    // closed by the daemon with no MATCH OVER line: "ended" falls back to the close reason
    assert!(j.get("closed").is_some_and(|c| !matches!(c, json::Json::Null)));
    assert_eq!(j.get("ended").map(|v| v.dump()), j.get("closed").map(|v| v.dump()));
}

/// The daemon re-syncs a match after the create (vote winner map, then the mode at the start): the recording's facts and the
/// replay take the map of the last re-sync before the first player packet, and the latest mode. A map re-sync after the match runs
/// is ignored, as the live server does.
#[test]
fn resync_map_and_mode() {
    let dir = tmpdir("resync");
    let mut srv = Server::new("s", BTreeMap::new(), Rng::new(7), Log::Null, 30.0);
    srv.rec_cfg = Some(RecCfg { dir: dir.clone(), keep_h: 6.0, max_total: 1 << 40, max_file: 1 << 30 });
    let sid: u32 = 0x00BEEF01;
    let create = |map: i64, mode: &str| {
        json::parse(&format!(
            "{{\"op\": \"create\", \"sid\": {}, \"gen\": 9, \"roster\": {{\"0\": {{\"name\": \"P0\", \"team\": 0}}, \"1\": {{\"name\": \"P1\", \"team\": 1}}}}, \"map\": {}, \"spawns\": 8, \"mode\": \"{}\", \"lives\": 20, \"duration\": 300}}",
            sid, map, mode
        ))
        .unwrap()
    };
    srv.control(&create(12, ""), 1000.0).unwrap();
    srv.control(&create(5, ""), 1007.0);
    srv.control(&create(5, "supply-raid"), 1030.0);
    let mut ps: Vec<Player> = (0..2).map(|s| Player { slot: s, addr: format!("10.1.0.{}:5000", s).parse().unwrap(), chan: EventChannel::new(), seq: 0, n: 0 }).collect();
    let mut t = 1030.0;
    for p in ps.iter_mut() {
        let mut h = vec![0x00];
        h.extend_from_slice(&sid.to_le_bytes());
        h.push(p.slot);
        srv.datagram(&h, p.addr, t);
        let mut body = format!("P{}", p.slot).into_bytes();
        body.resize(64, 0);
        let d = p.dgram(sid, W::HELLO, &body);
        srv.datagram(&d, p.addr, t);
    }
    while t < 1034.0 {
        t += 1.0 / 30.0;
        for p in ps.iter_mut() {
            let d = p.state(sid, t);
            srv.datagram(&d, p.addr, t);
        }
        srv.tick(t);
        srv.flush();
        srv.udp_out.clear();
    }
    srv.control(&create(7, ""), t); // after the start: the live match keeps map 5
    srv.control(&json::parse(&format!("{{\"op\": \"close\", \"sid\": {}}}", sid)).unwrap(), t);
    let files = rec::find(&dir, sid, Some(9));
    assert_eq!(files.len(), 1);
    let b = std::fs::read(&files[0]).unwrap();
    let _ = std::fs::remove_dir_all(&dir);
    let inf = replay::info(&rec::read_all(&b).unwrap()).unwrap();
    assert_eq!(inf.meta.map, 5, "vote winner map");
    assert_eq!(inf.meta.mode, "supply-raid");
    let j = replay::info_json(&b).unwrap();
    assert_eq!(j.get("map").and_then(|v| v.as_i64()), Some(5));
    assert_eq!(j.get("mode").map(|v| v.as_string()).as_deref(), Some("supply-raid"));
    let rp = Replay::load(&b, None, 0, Log::Null).unwrap();
    assert_eq!(rp.meta.map, 5, "the replay loads the played map");
}
