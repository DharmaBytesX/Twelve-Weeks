//! Match recording (T2R_MATCHD_REC_DIR): everything a client of the match could have been sent, as the hub got it.
//!
//! A recording is the INPUT of the hub, not its output: every accepted uplink packet (HELLO, State with its event block, AnimCmd,
//! GOODBYE) with its slot and arrival time, every event the server authored (send_event: clock, grants, loot, weather, verdict,
//! honours), and the daemon's control requests for the match. A replay feeds the same packets into a `Match` (replay.rs), so the
//! forwarding, event relay, carriers and Bundles a reviewer's client gets are the live code path. The per-receiver output (thinning,
//! event block resends) is not stored: it is derived again for the reviewer.
//!
//! File: "T2RR" u16 version, then records [u8 kind][u8 slot][u16 len][u32 t_ms][len bytes]. t_ms = ms since the recording began.
//! The first record is META (JSON). Written to <dir>/<sid>-<gen>-<unix>.t2rr.part, renamed to .t2rr on close. Files older than
//! T2R_MATCHD_REC_KEEP_H hours, or past T2R_MATCHD_REC_MAX_MB in total (oldest first), are deleted by `sweep`; files in <dir>/keep
//! (moved there by the daemon's "rec_keep" for a reported match) are never swept here.

use std::fs::File;
use std::io::{BufWriter, Write};
use std::path::{Path, PathBuf};

pub const MAGIC: &[u8; 4] = b"T2RR";
pub const VERSION: u16 = 1;
pub const HDR: usize = 8;

/// META: JSON {sid, gen, map, mode, duration, lives, spawns, roster, seed, state_hz, unix, matchd}
pub const K_META: u8 = 1;
/// UP: one uplink game packet (header + body) from relay slot `slot`
pub const K_UP: u8 = 2;
/// SRV: a server-authored event: data = [u8 type][u8 target][payload]
pub const K_SRV: u8 = 3;
/// CTL: a control request for this match after create (roster, join, intstate, end, create again), JSON as received
pub const K_CTL: u8 = 4;
/// END: JSON {why}, the last record
pub const K_END: u8 = 5;
/// LOG: one of matchd's own log lines for this match (text, without the "[sid]" prefix; no addresses: the match log has none)
pub const K_LOG: u8 = 6;

pub struct Recorder {
    w: Option<BufWriter<File>>,
    pub path: PathBuf,
    t0: f64,
    pub bytes: u64,
    pub max_bytes: u64,
    /// the daemon asked to keep this recording (a player report): moved into <dir>/keep on close
    pub keep: bool,
    pub failed: bool,
    last_now: f64,
}

pub struct RecCfg {
    pub dir: PathBuf,
    pub keep_h: f64,
    pub max_total: u64,
    pub max_file: u64,
}

impl RecCfg {
    /// None unless T2R_MATCHD_REC_DIR is set (recording is off by default).
    pub fn from_env() -> Option<RecCfg> {
        let dir = std::env::var("T2R_MATCHD_REC_DIR").ok().filter(|v| !v.trim().is_empty())?;
        let num = |k: &str, d: f64| std::env::var(k).ok().and_then(|v| v.trim().parse::<f64>().ok()).unwrap_or(d);
        Some(RecCfg {
            dir: PathBuf::from(dir.trim()),
            keep_h: num("T2R_MATCHD_REC_KEEP_H", 6.0),
            max_total: (num("T2R_MATCHD_REC_MAX_MB", 2000.0) * 1e6) as u64,
            max_file: (num("T2R_MATCHD_REC_FILE_MB", 400.0) * 1e6) as u64,
        })
    }
}

pub fn unix_now() -> u64 {
    std::time::SystemTime::now().duration_since(std::time::UNIX_EPOCH).map(|d| d.as_secs()).unwrap_or(0)
}

impl Recorder {
    pub fn create(cfg: &RecCfg, sid: u32, gen: i64, now: f64) -> std::io::Result<Recorder> {
        std::fs::create_dir_all(&cfg.dir)?;
        let path = cfg.dir.join(format!("{:08x}-{:08x}-{}.t2rr.part", sid, gen as u32, unix_now()));
        let f = File::create(&path)?;
        let mut w = BufWriter::with_capacity(64 * 1024, f);
        w.write_all(MAGIC)?;
        w.write_all(&VERSION.to_le_bytes())?;
        Ok(Recorder { w: Some(w), path, t0: now, bytes: 6, max_bytes: cfg.max_file, keep: false, failed: false, last_now: now })
    }

    pub fn put(&mut self, kind: u8, slot: u8, now: f64, data: &[u8]) {
        if self.failed || data.len() > u16::MAX as usize {
            return;
        }
        if self.bytes + (HDR + data.len()) as u64 > self.max_bytes {
            self.failed = true; // over the per-file cap: stop here, the file up to now stays readable
            return;
        }
        let Some(w) = self.w.as_mut() else { return };
        self.last_now = self.last_now.max(now);
        let t = ((now - self.t0).max(0.0) * 1000.0) as u32;
        let mut h = [0u8; HDR];
        h[0] = kind;
        h[1] = slot;
        h[2..4].copy_from_slice(&(data.len() as u16).to_le_bytes());
        h[4..8].copy_from_slice(&t.to_le_bytes());
        if w.write_all(&h).and_then(|_| w.write_all(data)).is_err() {
            self.failed = true; // disk full or gone: the match goes on unrecorded
            return;
        }
        self.bytes += (HDR + data.len()) as u64;
    }

    /// The `now` of the newest record written.
    pub fn last_now(&self) -> f64 {
        self.last_now
    }

    /// Flush, rename .part -> .t2rr (into keep/ when asked). Returns the final path.
    pub fn finish(&mut self, why: &str) -> Option<PathBuf> {
        let now = self.last_now;
        let why_json = crate::json::Json::obj(vec![("why", crate::json::Json::str(why))]).dump();
        self.put(K_END, 0, now, why_json.as_bytes());
        let mut w = self.w.take()?;
        let _ = w.flush();
        drop(w);
        let name = self.path.file_name()?.to_string_lossy().trim_end_matches(".part").to_string();
        let dir = self.path.parent()?.to_path_buf();
        let dest = if self.keep {
            let k = dir.join("keep");
            let _ = std::fs::create_dir_all(&k);
            k.join(&name)
        } else {
            dir.join(&name)
        };
        std::fs::rename(&self.path, &dest).ok()?;
        Some(dest)
    }
}

impl Drop for Recorder {
    fn drop(&mut self) {
        if let Some(mut w) = self.w.take() {
            let _ = w.flush();
        }
    }
}

/// Delete finished recordings (not keep/, not .part) older than keep_h, then the oldest until the total is under max_total.
/// Returns the number deleted.
pub fn sweep(cfg: &RecCfg) -> usize {
    let Ok(rd) = std::fs::read_dir(&cfg.dir) else { return 0 };
    let mut files: Vec<(std::time::SystemTime, u64, PathBuf)> = Vec::new();
    for e in rd.flatten() {
        let p = e.path();
        if p.extension().map_or(true, |x| x != "t2rr") {
            continue;
        }
        if let Ok(md) = e.metadata() {
            if md.is_file() {
                files.push((md.modified().unwrap_or(std::time::UNIX_EPOCH), md.len(), p));
            }
        }
    }
    files.sort();
    let now = std::time::SystemTime::now();
    let mut total: u64 = files.iter().map(|f| f.1).sum();
    let mut n = 0;
    for (mt, len, p) in files {
        let age_h = now.duration_since(mt).map(|d| d.as_secs_f64() / 3600.0).unwrap_or(0.0);
        if age_h > cfg.keep_h || total > cfg.max_total {
            if std::fs::remove_file(&p).is_ok() {
                total = total.saturating_sub(len);
                n += 1;
            }
        }
    }
    n
}

/// Find a recording of (sid, gen) in dir or dir/keep (finished files only).
pub fn find(dir: &Path, sid: u32, gen: Option<i64>) -> Vec<PathBuf> {
    let pre = match gen {
        Some(g) => format!("{:08x}-{:08x}-", sid, g as u32),
        None => format!("{:08x}-", sid),
    };
    let mut out = Vec::new();
    for d in [dir.to_path_buf(), dir.join("keep")] {
        if let Ok(rd) = std::fs::read_dir(&d) {
            for e in rd.flatten() {
                let n = e.file_name().to_string_lossy().to_string();
                if n.starts_with(&pre) && n.ends_with(".t2rr") {
                    out.push(e.path());
                }
            }
        }
    }
    out.sort();
    out
}

// ---------------------------------------------------------------- reading

#[derive(Clone, Debug)]
pub struct Rec {
    pub kind: u8,
    pub slot: u8,
    pub t_ms: u32,
    pub data: Vec<u8>,
}

/// Read a whole recording. A cut tail (a crash mid-write) ends the list without an error.
pub fn read_all(bytes: &[u8]) -> Result<Vec<Rec>, String> {
    if bytes.len() < 6 || &bytes[..4] != MAGIC {
        return Err("not a T2RR recording".into());
    }
    let ver = u16::from_le_bytes([bytes[4], bytes[5]]);
    if ver != VERSION {
        return Err(format!("recording version {} (this build reads {})", ver, VERSION));
    }
    let mut o = 6;
    let mut out = Vec::new();
    while o + HDR <= bytes.len() {
        let kind = bytes[o];
        let slot = bytes[o + 1];
        let len = u16::from_le_bytes([bytes[o + 2], bytes[o + 3]]) as usize;
        let t_ms = u32::from_le_bytes(bytes[o + 4..o + 8].try_into().unwrap());
        if o + HDR + len > bytes.len() {
            break;
        }
        out.push(Rec { kind, slot, t_ms, data: bytes[o + HDR..o + HDR + len].to_vec() });
        o += HDR + len;
    }
    Ok(out)
}
