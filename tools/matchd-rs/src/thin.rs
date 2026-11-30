//! Per-receiver State rate for protocol 72 (the dedicated egress cut): a sender that is far from a receiver and outside its
//! view goes to that receiver at FAR_HZ instead of every frame, a dead sender at DEAD_HZ. Everything that matters still goes at once.
//!
//! Never skipped (any mode): a frame with an anim keyframe (the deltas after it are encoded against it), a full weapon / melee value
//! (the receiver's kSlowWindow "same" rule needs it), a shot count, a flag change since the last frame that receiver got, and any
//! frame while the receiver's own link owes it an event block (events, acks). Before the match runs, every frame goes.
//!
//! Full rate when the receiver (its camera, from its own States) has the sender within NEAR_M, or within VIEW_M inside a VIEW_DEG
//! half-angle cone, or (aiming) inside a SCOPE_DEG half-angle cone at any distance; it stays full for HOLD_S after that ends.
//!
//! Sequence (mode 2): the receiver's loss counter (ext ns_on_anim -> the 0xCA loss trailer -> the daemon's loss gate) counts gaps,
//! so a skipped frame must not leave one. Each (sender, receiver) stream is renumbered: +1 per forwarded frame, plus the sender's
//! REAL gaps seen here since the last frame that receiver got, so real uplink loss still shows. kSlowWindow stays safe because a full
//! weapon / melee frame is never skipped (the renumbered distance is never larger than the real one).
//!
//! T2R_MATCHD_THIN: 0 = off (every frame, sender sequence), 1 = log only (decides and counts, sends every frame: the default),
//! 2 = on.
use std::collections::HashMap;

#[derive(Clone, Copy, Debug)]
pub struct Cfg {
    pub mode: u8,
    pub far_hz: f64,
    pub dead_hz: f64,
    pub near_m: f64,
    pub view_m: f64,
    pub view_cos: f64,
    pub scope_cos: f64,
    pub hold_s: f64,
}

fn env_f(k: &str, d: f64) -> f64 {
    std::env::var(k).ok().and_then(|v| v.trim().parse::<f64>().ok()).unwrap_or(d)
}

impl Cfg {
    pub fn from_env() -> Cfg {
        let mode = std::env::var("T2R_MATCHD_THIN").ok().and_then(|v| v.trim().parse::<u8>().ok()).unwrap_or(1).min(2);
        Cfg {
            mode,
            far_hz: env_f("T2R_THIN_FAR_HZ", 15.0).clamp(1.0, 60.0),
            dead_hz: env_f("T2R_THIN_DEAD_HZ", 5.0).clamp(1.0, 60.0),
            near_m: env_f("T2R_THIN_NEAR_M", 25.0),
            view_m: env_f("T2R_THIN_VIEW_M", 80.0),
            view_cos: env_f("T2R_THIN_VIEW_DEG", 55.0).to_radians().cos(),
            scope_cos: env_f("T2R_THIN_SCOPE_DEG", 12.0).to_radians().cos(),
            hold_s: env_f("T2R_THIN_HOLD_S", 0.5),
        }
    }
    pub fn off() -> Cfg {
        Cfg { mode: 0, ..Cfg::default_on() }
    }
    pub fn default_on() -> Cfg {
        Cfg {
            mode: 2,
            far_hz: 15.0,
            dead_hz: 5.0,
            near_m: 25.0,
            view_m: 80.0,
            view_cos: 55f64.to_radians().cos(),
            scope_cos: 12f64.to_radians().cos(),
            hold_s: 0.5,
        }
    }
}

/// What one receiver sees (from its own latest State).
#[derive(Clone, Copy, Debug, Default)]
struct Eye {
    at: [f64; 3],
    fwd: Option<[f64; 3]>,
    aiming: bool,
}

#[derive(Clone, Copy, Debug, Default)]
struct Pair {
    last_fwd: f64,
    out_seq: u32,
    sent_any: bool,
    lost_seen: u64,
    flags: u32,
    full_until: f64,
}

#[derive(Clone, Copy, Debug, Default)]
pub struct ThinStats {
    pub frames: u64,
    pub bytes: u64,
    /// frames (and their bytes) skipped (mode 2) or that would be skipped (mode 1)
    pub skip_frames: u64,
    pub skip_bytes: u64,
    /// why frames went at full rate although the pair was not "relevant": keyframe / slow field / shots / flags / events owed
    pub forced: u64,
    /// pair decisions that were relevant (near / view / scope / hold)
    pub relevant: u64,
    pub far: u64,
    pub dead: u64,
}

pub struct Thin {
    pub cfg: Cfg,
    eyes: HashMap<u8, Eye>,
    pairs: HashMap<(u8, u8), Pair>,
    /// sender -> (last real sequence, real gaps seen)
    rx: HashMap<u8, (u32, u64)>,
    pub stats: ThinStats,
}

/// camera forward = +Z through the camera quaternion (checked on the np62 A/B dump: mean cos 0.976 against camera-to-player)
pub fn forward(q: [f64; 4]) -> [f64; 3] {
    let (x, y, z, w) = (q[0], q[1], q[2], q[3]);
    [2.0 * (x * z + w * y), 2.0 * (y * z - w * x), 1.0 - 2.0 * (x * x + y * y)]
}

/// What a frame carries that forbids skipping it.
#[derive(Clone, Copy, Debug, Default)]
pub struct Frame {
    pub anim_key: bool,
    pub slow_full: bool,
    /// a slow field sent as "same" (wire_s3 View::slow_same)
    pub slow_same: bool,
    pub shots: bool,
    pub flags: u32,
}

impl Thin {
    pub fn new(cfg: Cfg) -> Thin {
        Thin { cfg, eyes: HashMap::new(), pairs: HashMap::new(), rx: HashMap::new(), stats: ThinStats::default() }
    }

    pub fn renumbers(&self) -> bool {
        self.cfg.mode == 2
    }

    /// A State from `slot` came in: its eye (camera or, without one, its position) and its real sequence gaps.
    pub fn note(&mut self, slot: u8, seq: u32, pos: [f64; 3], cam: Option<([f64; 3], [f64; 4])>, aiming: bool) {
        let eye = match cam {
            Some((c, q)) => Eye { at: c, fwd: Some(forward(q)), aiming },
            None => Eye { at: [pos[0], pos[1] + 1.6, pos[2]], fwd: None, aiming },
        };
        self.eyes.insert(slot, eye);
        let e = self.rx.entry(slot).or_insert((seq, 0));
        let d = seq.wrapping_sub(e.0) as i32;
        if (2..1024).contains(&d) {
            e.1 += (d - 1) as u64; // frames lost on the sender's uplink
        }
        // forward: the new base; a jump forward or far back (a restarted sender): the new base, not loss; a little back (reordered,
        // duplicate): ignored
        if d > 0 || d <= -1024 {
            e.0 = seq;
        }
    }

    /// A player left: forget its eye (what it sees). Its pairs keep their renumbered sequence: a player that comes back without a
    /// restart still holds the old anchors, and a sequence that went back would be dropped by every receiver for ~1000 frames.
    pub fn forget(&mut self, slot: u8) {
        self.eyes.remove(&slot);
    }

    fn relevant(&self, s_pos: [f64; 3], r: u8) -> bool {
        let Some(e) = self.eyes.get(&r) else { return true };
        let t = [s_pos[0] - e.at[0], s_pos[1] + 1.2 - e.at[1], s_pos[2] - e.at[2]];
        let d = (t[0] * t[0] + t[1] * t[1] + t[2] * t[2]).sqrt();
        if d <= self.cfg.near_m {
            return true;
        }
        let Some(f) = e.fwd else { return d <= self.cfg.view_m };
        let c = (t[0] * f[0] + t[1] * f[1] + t[2] * f[2]) / d.max(1e-6);
        if e.aiming && c >= self.cfg.scope_cos {
            return true;
        }
        d <= self.cfg.view_m && c >= self.cfg.view_cos
    }

    /// Should this frame of sender `s` go to receiver `r` now. `running`: the match clock runs; `dead`: the sender is dead;
    /// `owed`: r's own link owes it an event block; `len`: the frame's size (stats).
    #[allow(clippy::too_many_arguments)]
    pub fn decide(&mut self, s: u8, r: u8, s_pos: [f64; 3], fr: Frame, dead: bool, running: bool, owed: bool, len: usize, now: f64) -> bool {
        self.stats.frames += 1;
        self.stats.bytes += len as u64;
        if self.cfg.mode == 0 {
            return true;
        }
        let rel = self.relevant(s_pos, r);
        let hold_s = self.cfg.hold_s;
        let p = self.pairs.entry((s, r)).or_default();
        let forced = fr.anim_key || fr.slow_full || fr.shots || fr.flags != p.flags || owed || !p.sent_any;
        let go = if !running {
            true
        } else if rel && !dead {
            p.full_until = now + hold_s;
            self.stats.relevant += 1;
            true
        } else if now < p.full_until && !dead {
            self.stats.relevant += 1;
            true
        } else {
            let hz = if dead { self.cfg.dead_hz } else { self.cfg.far_hz };
            if dead {
                self.stats.dead += 1;
            } else {
                self.stats.far += 1;
            }
            let due = now - p.last_fwd >= 1.0 / hz - 0.004;
            if !due && forced {
                self.stats.forced += 1;
            }
            due || forced
        };
        if !go {
            self.stats.skip_frames += 1;
            self.stats.skip_bytes += len as u64;
            if self.cfg.mode == 1 {
                // log only: counted, sent all the same (the pair's clock and flags follow what was actually sent)
                p.last_fwd = now;
                p.flags = fr.flags;
                p.sent_any = true;
                return true;
            }
            return false;
        }
        p.last_fwd = now;
        p.flags = fr.flags;
        p.sent_any = true;
        true
    }

    /// The sequence the forwarded frame carries to `r` (mode 2: the renumbered stream; else the sender's own).
    pub fn seq_out(&mut self, s: u8, r: u8, real: u32) -> u32 {
        if self.cfg.mode != 2 {
            return real;
        }
        let lost = self.rx.get(&s).map(|e| e.1).unwrap_or(0);
        let p = self.pairs.entry((s, r)).or_default();
        let gaps = lost.saturating_sub(p.lost_seen).min(1000) as u32;
        p.lost_seen = lost;
        p.out_seq = p.out_seq.wrapping_add(1 + gaps);
        if p.out_seq == 0 {
            p.out_seq = 1;
        }
        p.out_seq
    }

    /// The sequence of the last frame of `s` that `r` got (a carrier re-sends it so the receiver drops the State as a duplicate);
    /// None when renumbering is off (the carrier keeps the sender's) or nothing went yet.
    pub fn last_out(&self, s: u8, r: u8) -> Option<u32> {
        if self.cfg.mode != 2 {
            return None;
        }
        self.pairs.get(&(s, r)).filter(|p| p.out_seq != 0).map(|p| p.out_seq)
    }
}
