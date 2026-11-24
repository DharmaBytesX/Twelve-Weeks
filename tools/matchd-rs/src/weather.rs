//! The host's storm schedule (weather.c weather_tick, the `wx_is_host()` branch), run by the match server for a dedicated match.
//! Port of tools/matchd/weather.py: first storm 90..300 s after the match goes live, each 20 + 60..120 s long; a second one with 70 %
//! (max 2 per match) 20 + 150..360 s after the first ended; the target (0 / 1) goes out every second as [1][on][u16 strength x 10000].

use crate::rng::Rng;

pub const WX_RAMP_S: f64 = 20.0;
const WX_FIRST: (i64, i64) = (90, 300);
const WX_GAP: (i64, i64) = (150, 360);
const WX_HOLD: (i64, i64) = (60, 120);
const WX_MAX_STORMS: u32 = 2;
const WX_SECOND_PCT: i64 = 70;
const SEND_EVERY_S: f64 = 1.0;

#[derive(Default)]
pub struct Weather {
    planned: bool,
    nstorm: u32,
    next_on: f64,
    next_off: f64,
    last_send: Option<f64>,
}

impl Weather {
    pub fn new() -> Weather {
        Weather::default()
    }

    /// The storm target (0.0 / 1.0) at `now`, planning on the first call.
    pub fn target(&mut self, now: f64, rng: &mut Rng) -> f64 {
        if !self.planned {
            self.planned = true;
            self.next_on = now + rng.range_incl(WX_FIRST.0, WX_FIRST.1) as f64;
            self.next_off = self.next_on + WX_RAMP_S + rng.range_incl(WX_HOLD.0, WX_HOLD.1) as f64;
        }
        let mut tgt = 0.0;
        if self.next_on != 0.0 && self.next_on <= now && now < self.next_off {
            tgt = 1.0;
        } else if self.next_on != 0.0 && now >= self.next_off {
            self.nstorm += 1;
            if self.nstorm < WX_MAX_STORMS && rng.range_incl(0, 99) < WX_SECOND_PCT {
                self.next_on = now + WX_RAMP_S + rng.range_incl(WX_GAP.0, WX_GAP.1) as f64;
                self.next_off = self.next_on + WX_RAMP_S + rng.range_incl(WX_HOLD.0, WX_HOLD.1) as f64;
            } else {
                self.next_on = 0.0;
            }
        }
        tgt
    }

    /// The MSG_WEATHER payload when one is due (every second), else None.
    pub fn due(&mut self, now: f64, rng: &mut Rng) -> Option<Vec<u8>> {
        let tgt = self.target(now, rng);
        if let Some(l) = self.last_send {
            if now - l < SEND_EVERY_S {
                return None;
            }
        }
        self.last_send = Some(now);
        let s = (tgt * 10000.0 + 0.5) as u16;
        let mut m = vec![1u8, (tgt > 0.0) as u8];
        m.extend_from_slice(&s.to_le_bytes());
        Some(m)
    }
}
