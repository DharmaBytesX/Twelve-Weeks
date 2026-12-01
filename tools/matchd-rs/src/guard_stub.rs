//! Event guard hooks: the default build passes every event through unchanged and reports nothing.
//! A deployment can build with `--features private` to plug in its own implementation (./private/guard.rs, same API).

/// What happens to one relayed event.
pub enum Verdict {
    Pass,
    Drop,
    Replace(Vec<u8>),
}

/// One note for the daemon (sent as {"ev": "ac", ...} by the server).
pub struct Note {
    pub slot: u8,
    pub kind: &'static str,
    pub n: u32,
    pub v1: f64,
    pub v2: f64,
    pub w: String,
    pub act: &'static str,
    pub detail: String,
}

#[derive(Default)]
pub struct Guard;

impl Guard {
    pub fn new() -> Guard {
        Guard
    }
    pub fn on_state(&mut self, _slot: u8, _pos: [f64; 3], _hp: f64, _weapon: Option<u64>, _now: f64) {}
    pub fn on_spawn(&mut self, _slot: u8, _now: f64) {}
    pub fn on_death(&mut self, _slot: u8, _now: f64) {}
    pub fn on_downed(&mut self, _slot: u8, _downed: bool, _now: f64) {}
    pub fn on_leave(&mut self, _slot: u8) {}
    pub fn on_event(&mut self, _slot: u8, _etype: u8, _target: u8, _data: &[u8], _now: f64) -> Verdict {
        Verdict::Pass
    }
    pub fn drain(&mut self, _now: f64) -> Vec<Note> {
        Vec::new()
    }
}
