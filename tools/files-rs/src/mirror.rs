//! Last-resort mirror of the slim game data (`/files/mirror/<sha256>`, stored in `<data>/blobs/mirror/`).
//!
//! The launcher only asks for these files after every GitHub attempt failed, so this path must never turn into the normal download route.
//! Hard limits, all checked here (not in the launcher):
//!  - a daily byte budget (T2R_MIRROR_DAILY_GB, default 50, UTC day), counted on the bytes really sent (a Range request counts its slice);
//!  - at most T2R_MIRROR_PER_IP (default 2) concurrent mirror downloads per client address;
//!  - at most T2R_MIRROR_MAX (default 20) concurrent mirror downloads in total;
//!  - over any limit: 503 with Retry-After, and a transfer that runs the budget out is cut (the launcher resumes with Range later).
//! The prefix is T2R_MIRROR_PREFIX (default "mirror"): `/files/<prefix>/<sha>` -> `blobs/<prefix>/<sha>`. A budget of 0 turns the mirror off.
//! The counters live in memory: a restart of t2r-files starts a new day's budget.

use std::collections::HashMap;
use std::sync::atomic::{AtomicU64, Ordering};
use std::sync::Mutex;
use std::time::{SystemTime, UNIX_EPOCH};

#[derive(Debug, PartialEq, Eq, Clone, Copy)]
pub enum Deny {
    Budget,
    Busy,
    IpBusy,
}

#[derive(Default)]
struct State {
    day: u64,
    used: u64,
    active: usize,
    ips: HashMap<String, usize>,
}

pub struct Mirror {
    pub prefix: String,
    budget: u64,
    max: usize,
    per_ip: usize,
    st: Mutex<State>,
}

pub struct Guard<'a> {
    m: &'a Mirror,
    ip: String,
    masked: String,
    name: String,
    sent: AtomicU64,
}

fn env_num(k: &str, d: f64) -> f64 {
    std::env::var(k).ok().and_then(|v| v.trim().parse().ok()).unwrap_or(d)
}

fn unix_secs() -> u64 {
    SystemTime::now().duration_since(UNIX_EPOCH).map(|d| d.as_secs()).unwrap_or(0)
}

/// 203.0.113.9 -> 203.0.x.x ; 2001:db8:1:2::3 -> 2001:db8:x
pub fn mask_ip(ip: &str) -> String {
    if ip.contains(':') {
        let g: Vec<&str> = ip.split(':').take(2).collect();
        return format!("{}:x", g.join(":"));
    }
    let g: Vec<&str> = ip.split('.').collect();
    if g.len() == 4 {
        format!("{}.{}.x.x", g[0], g[1])
    } else {
        "x".into()
    }
}

impl Mirror {
    pub fn new(prefix: &str, budget_gb: f64, max: usize, per_ip: usize) -> Mirror {
        Mirror {
            prefix: prefix.trim_matches('/').to_string(),
            budget: (budget_gb.max(0.0) * 1073741824.0) as u64,
            max,
            per_ip,
            st: Mutex::new(State::default()),
        }
    }

    pub fn from_env() -> Mirror {
        let prefix = std::env::var("T2R_MIRROR_PREFIX").ok().filter(|p| !p.trim().is_empty()).unwrap_or_else(|| "mirror".into());
        let prefix: String = prefix.trim_matches('/').chars().filter(|c| c.is_ascii_alphanumeric() || *c == '-' || *c == '_').collect();
        let prefix = if prefix.is_empty() { "mirror".to_string() } else { prefix };
        Mirror::new(&prefix, env_num("T2R_MIRROR_DAILY_GB", 50.0), env_num("T2R_MIRROR_MAX", 20.0) as usize, env_num("T2R_MIRROR_PER_IP", 2.0) as usize)
    }

    pub fn describe(&self) -> String {
        format!("mirror /files/{}/ | {} GB/day | {} total, {} per address", self.prefix, self.budget / 1073741824, self.max, self.per_ip)
    }

    /// Seconds until the next UTC midnight, capped at an hour (a launcher that retries sooner is told the truth by the next 503).
    pub fn retry_after(&self, reason: Deny) -> u64 {
        match reason {
            Deny::Budget => (86400 - unix_secs() % 86400).clamp(60, 3600),
            Deny::Busy => 60,
            Deny::IpBusy => 30,
        }
    }

    pub fn admit(&self, ip: &str, name: &str) -> Result<Guard<'_>, Deny> {
        self.admit_day(ip, name, unix_secs() / 86400)
    }

    fn roll(st: &mut State, day: u64) {
        if st.day != day {
            st.day = day;
            st.used = 0;
        }
    }

    fn admit_day(&self, ip: &str, name: &str, day: u64) -> Result<Guard<'_>, Deny> {
        let mut st = self.st.lock().unwrap_or_else(|e| e.into_inner());
        Self::roll(&mut st, day);
        if self.budget == 0 || st.used >= self.budget {
            return Err(Deny::Budget);
        }
        if st.active >= self.max {
            return Err(Deny::Busy);
        }
        if st.ips.get(ip).copied().unwrap_or(0) >= self.per_ip {
            return Err(Deny::IpBusy);
        }
        st.active += 1;
        *st.ips.entry(ip.to_string()).or_insert(0) += 1;
        Ok(Guard { m: self, ip: ip.to_string(), masked: mask_ip(ip), name: name.chars().take(12).collect(), sent: AtomicU64::new(0) })
    }

    fn add_day(&self, n: u64, day: u64) -> bool {
        let mut st = self.st.lock().unwrap_or_else(|e| e.into_inner());
        Self::roll(&mut st, day);
        st.used = st.used.saturating_add(n);
        st.used < self.budget
    }

    pub fn used_today(&self) -> u64 {
        self.st.lock().unwrap_or_else(|e| e.into_inner()).used
    }
}

impl<'a> Guard<'a> {
    pub fn start_log(&self, start: u64, len: u64) {
        crate::log!("mirror start {} client {} range {}+{} | {} MB used today", self.name, self.masked, start, len, self.m.used_today() / 1048576);
    }

    /// Count `n` sent bytes; false = the day's budget is used up, stop this transfer.
    pub fn add(&self, n: u64) -> bool {
        self.sent.fetch_add(n, Ordering::Relaxed);
        self.m.add_day(n, unix_secs() / 86400)
    }
}

impl Drop for Guard<'_> {
    fn drop(&mut self) {
        {
            let mut st = self.m.st.lock().unwrap_or_else(|e| e.into_inner());
            st.active = st.active.saturating_sub(1);
            if let Some(c) = st.ips.get_mut(&self.ip) {
                *c = c.saturating_sub(1);
                if *c == 0 {
                    st.ips.remove(&self.ip);
                }
            }
        }
        crate::log!("mirror end {} client {} sent {} bytes | {} MB used today", self.name, self.masked, self.sent.load(Ordering::Relaxed), self.m.used_today() / 1048576);
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    const GB: u64 = 1 << 30;

    #[test]
    fn per_ip_and_global_caps() {
        let m = Mirror::new("mirror", 50.0, 3, 2);
        let a1 = m.admit_day("1.2.3.4", "x", 5).unwrap();
        let _a2 = m.admit_day("1.2.3.4", "x", 5).unwrap();
        assert_eq!(m.admit_day("1.2.3.4", "x", 5).err(), Some(Deny::IpBusy));
        let _b = m.admit_day("5.6.7.8", "x", 5).unwrap();
        assert_eq!(m.admit_day("9.9.9.9", "x", 5).err(), Some(Deny::Busy));
        drop(a1);
        assert!(m.admit_day("1.2.3.4", "x", 5).is_ok());
    }

    #[test]
    fn budget_counts_sent_bytes_and_rolls_over() {
        let m = Mirror::new("mirror", 1.0, 20, 2);
        let g = m.admit_day("1.2.3.4", "x", 7).unwrap();
        assert!(m.add_day(GB / 2, 7)); // a partial (Range) transfer counts only what it sent
        assert!(m.admit_day("5.6.7.8", "x", 7).is_ok());
        assert!(!m.add_day(GB, 7)); // budget used up mid-transfer: stop it
        assert_eq!(m.admit_day("5.6.7.8", "x", 7).err(), Some(Deny::Budget));
        assert!(m.admit_day("5.6.7.8", "x", 8).is_ok()); // next UTC day
        drop(g);
    }

    #[test]
    fn zero_budget_is_off() {
        let m = Mirror::new("mirror", 0.0, 20, 2);
        assert_eq!(m.admit_day("1.2.3.4", "x", 1).err(), Some(Deny::Budget));
    }

    #[test]
    fn masks() {
        assert_eq!(mask_ip("203.0.113.9"), "203.0.x.x");
        assert_eq!(mask_ip("2001:db8:1:2::3"), "2001:db8:x");
    }
}
