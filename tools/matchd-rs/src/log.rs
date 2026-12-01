//! Log handle shared by the server, its matches, pickers and loot: stdout with a time stamp, or captured lines (tests).

use std::sync::{Arc, Mutex};

#[derive(Clone)]
pub enum Log {
    Stdout,
    Capture(Arc<Mutex<Vec<String>>>),
    Null,
}

impl Log {
    pub fn line(&self, s: &str) {
        match self {
            Log::Stdout => {
                use std::io::Write;
                let mut o = std::io::stdout().lock();
                let _ = writeln!(o, "{} {}", clock_hms(), s);
                let _ = o.flush();
            }
            Log::Capture(v) => v.lock().unwrap().push(s.to_string()),
            Log::Null => {}
        }
    }

    /// A child log that prefixes every line (the match's "[sid]").
    pub fn prefixed(&self, prefix: String) -> PLog {
        PLog { log: self.clone(), prefix, tap: None }
    }
}

/// Lines held for the match recording at most (a match that logs faster than it ticks drops the excess, never grows).
pub const TAP_MAX: usize = 4096;

#[derive(Clone)]
pub struct PLog {
    log: Log,
    prefix: String,
    /// a copy of every line (without the prefix) for the match recording (K_LOG), shared by the clones the match hands to its loot and
    /// spawn pickers; drained by the match on each tick
    tap: Option<Arc<Mutex<Vec<String>>>>,
}

impl PLog {
    pub fn line(&self, s: &str) {
        self.log.line(&format!("{} {}", self.prefix, s));
        if let Some(t) = &self.tap {
            let mut v = t.lock().unwrap();
            if v.len() < TAP_MAX {
                v.push(s.to_string());
            }
        }
    }

    /// This log with a tap (set before the log is cloned into the match's parts, so every clone shares it).
    pub fn tapped(mut self) -> PLog {
        self.tap = Some(Arc::new(Mutex::new(Vec::new())));
        self
    }

    /// The lines since the last call (empty without a tap).
    pub fn drain_tap(&self) -> Vec<String> {
        match &self.tap {
            Some(t) => std::mem::take(&mut *t.lock().unwrap()),
            None => Vec::new(),
        }
    }
}

/// Local wall-clock HH:MM:SS, the daemon's time.strftime('%H:%M:%S') (the live server runs CET, the daemon log uses local time).
fn clock_hms() -> String {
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
