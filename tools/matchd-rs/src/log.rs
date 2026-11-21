//! Log handle shared by the server, its matches, pickers and loot: stdout with a time stamp, or captured lines (tests).

use std::cell::RefCell;
use std::rc::Rc;

#[derive(Clone)]
pub enum Log {
    Stdout,
    Capture(Rc<RefCell<Vec<String>>>),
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
            Log::Capture(v) => v.borrow_mut().push(s.to_string()),
            Log::Null => {}
        }
    }

    /// A child log that prefixes every line (the match's "[sid]").
    pub fn prefixed(&self, prefix: String) -> PLog {
        PLog { log: self.clone(), prefix }
    }
}

#[derive(Clone)]
pub struct PLog {
    log: Log,
    prefix: String,
}

impl PLog {
    pub fn line(&self, s: &str) {
        self.log.line(&format!("{} {}", self.prefix, s));
    }
}

/// UTC HH:MM:SS (the Python logs use local time; the region boxes run UTC).
fn clock_hms() -> String {
    let t = std::time::SystemTime::now().duration_since(std::time::UNIX_EPOCH).map(|d| d.as_secs()).unwrap_or(0);
    format!("{:02}:{:02}:{:02}", (t / 3600) % 24, (t / 60) % 60, t % 60)
}
