//! Log lines in the daemon's format ("[HH:MM:SS] CATEGORY args...") with the daemon's per-category rate limit (_log_allow in
//! tools/daemon.py): each category may burst `burst` lines, then `per_s` lines per second; the rest is counted and summed up
//! in one LOG-SUPPRESSED line per category and 5 s. STATUS-like categories are never limited.
//!
//! Sinks: stdout, a file with size rotation (relay.log -> relay.log.1 ... .keep), or captured lines (tests).
//! Times are local, as the daemon's.

use std::collections::HashMap;
use std::io::Write;
use std::sync::{Arc, Mutex};
use std::time::Instant;

pub enum Sink {
    Stdout,
    File { path: String, max_bytes: u64, keep: u32, f: Option<std::fs::File>, size: u64 },
    Capture(Arc<Mutex<Vec<String>>>),
    Null,
}

struct Cat {
    tok: f64,
    t: Instant,
    supp: u64,
    last_sum: Instant,
}

pub struct Log {
    pub sink: Sink,
    burst: f64,
    per_s: f64,
    cats: HashMap<String, Cat>,
}

const UNLIMITED: [&str; 5] = ["STATUS", "LOG-SUPPRESSED", "relay", "RELAY-STATUS", "UDP-HEALTH"];

/// Local wall-clock HH:MM:SS, the daemon's time.strftime('%H:%M:%S') (the live server runs CET, the daemon log uses local time).
pub fn clock_hms() -> String {
    let (h, m, s) = local_hms();
    format!("{:02}:{:02}:{:02}", h, m, s)
}

#[cfg(windows)]
fn local_hms() -> (u16, u16, u16) {
    #[repr(C)]
    struct SystemTime {
        year: u16,
        month: u16,
        dow: u16,
        day: u16,
        hour: u16,
        minute: u16,
        second: u16,
        ms: u16,
    }
    #[link(name = "kernel32")]
    extern "system" {
        fn GetLocalTime(st: *mut SystemTime);
    }
    let mut st = SystemTime { year: 0, month: 0, dow: 0, day: 0, hour: 0, minute: 0, second: 0, ms: 0 };
    unsafe { GetLocalTime(&mut st) };
    (st.hour, st.minute, st.second)
}

#[cfg(unix)]
fn local_hms() -> (u16, u16, u16) {
    #[repr(C)]
    struct Tm {
        sec: i32,
        min: i32,
        hour: i32,
        mday: i32,
        mon: i32,
        year: i32,
        wday: i32,
        yday: i32,
        isdst: i32,
        gmtoff: i64,
        zone: *const u8,
    }
    extern "C" {
        fn localtime_r(t: *const i64, out: *mut Tm) -> *mut Tm;
    }
    let t = std::time::SystemTime::now().duration_since(std::time::UNIX_EPOCH).map(|d| d.as_secs() as i64).unwrap_or(0);
    let mut tm = Tm { sec: 0, min: 0, hour: 0, mday: 0, mon: 0, year: 0, wday: 0, yday: 0, isdst: 0, gmtoff: 0, zone: std::ptr::null() };
    if unsafe { localtime_r(&t, &mut tm) }.is_null() {
        return (((t / 3600) % 24) as u16, ((t / 60) % 60) as u16, (t % 60) as u16);
    }
    (tm.hour as u16, tm.min as u16, tm.sec as u16)
}

impl Log {
    pub fn new(sink: Sink) -> Log {
        let f = |k: &str, v: f64| std::env::var(k).ok().and_then(|s| s.trim().parse::<f64>().ok()).unwrap_or(v);
        Log { sink, burst: f("T2R_LOG_BURST", 200.0), per_s: f("T2R_LOG_PER_S", 40.0), cats: HashMap::new() }
    }

    pub fn capture() -> (Log, Arc<Mutex<Vec<String>>>) {
        let v = Arc::new(Mutex::new(Vec::new()));
        (Log::new(Sink::Capture(v.clone())), v)
    }

    pub fn file(path: &str, max_mb: f64, keep: u32) -> Log {
        Log::new(Sink::File { path: path.to_string(), max_bytes: (max_mb * 1024.0 * 1024.0) as u64, keep, f: None, size: 0 })
    }

    /// A line of category `cat` (the daemon's first log() argument): "cat rest".
    pub fn log(&mut self, cat: &str, rest: &str) {
        let key: String = cat.chars().take(24).collect();
        self.write_limited(&key, cat, rest);
    }

    /// An EVT line ("EVT kind rest"); its rate-limit key is "EVT <kind>" as in the daemon.
    pub fn evt(&mut self, kind: &str, rest: &str) {
        let key = format!("EVT {}", kind.chars().take(20).collect::<String>());
        self.write_limited(&key, &format!("EVT {}", kind), rest);
    }

    fn write_limited(&mut self, key: &str, head: &str, rest: &str) {
        if !UNLIMITED.contains(&key) && !self.allow(key) {
            return;
        }
        let line = if rest.is_empty() { format!("[{}] {}", clock_hms(), head) } else { format!("[{}] {} {}", clock_hms(), head, rest) };
        self.emit(line);
    }

    fn allow(&mut self, key: &str) -> bool {
        let now = Instant::now();
        let (burst, per_s) = (self.burst, self.per_s);
        if !self.cats.contains_key(key) {
            if self.cats.len() > 256 {
                return true;
            }
            self.cats.insert(key.to_string(), Cat { tok: burst, t: now, supp: 0, last_sum: now });
        }
        let c = self.cats.get_mut(key).expect("cat");
        c.tok = burst.min(c.tok + now.duration_since(c.t).as_secs_f64() * per_s);
        c.t = now;
        if c.tok >= 1.0 {
            c.tok -= 1.0;
            return true;
        }
        c.supp += 1;
        if now.duration_since(c.last_sum).as_secs_f64() >= 5.0 && c.supp > 0 {
            let n = c.supp;
            c.supp = 0;
            c.last_sum = now;
            let l = format!("[{}] LOG-SUPPRESSED {} {} lines in the last 5 s (> {:.0} per second)", clock_hms(), key, n, per_s);
            self.emit(l);
        }
        false
    }

    /// Write a line as it is (no rate limit).
    pub fn emit(&mut self, line: String) {
        match &mut self.sink {
            Sink::Stdout => {
                let mut o = std::io::stdout().lock();
                let _ = writeln!(o, "{}", line);
                let _ = o.flush();
            }
            Sink::File { path, max_bytes, keep, f, size } => {
                if f.is_none() {
                    *f = std::fs::OpenOptions::new().create(true).append(true).open(&*path).ok();
                    *size = f.as_ref().and_then(|h| h.metadata().ok()).map(|m| m.len()).unwrap_or(0);
                }
                if let Some(h) = f.as_mut() {
                    let _ = writeln!(h, "{}", line);
                    *size += line.len() as u64 + 1;
                }
                if *size >= *max_bytes {
                    *f = None; // close before the rename (Windows)
                    for i in (1..=*keep).rev() {
                        let src = if i == 1 { path.clone() } else { format!("{}.{}", path, i - 1) };
                        let dst = format!("{}.{}", path, i);
                        if std::path::Path::new(&src).exists() {
                            let _ = std::fs::remove_file(&dst);
                            let _ = std::fs::rename(&src, &dst);
                        }
                    }
                    *size = 0;
                }
            }
            Sink::Capture(v) => v.lock().unwrap_or_else(|e| e.into_inner()).push(line),
            Sink::Null => {}
        }
    }
}
