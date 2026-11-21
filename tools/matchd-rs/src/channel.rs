//! Reliable event channel, one per link (winmm's event channel, same wire block). Port of tools/matchd/channel.py.
//!
//! Block: [u8 ackCount][ackCount x u32 id][u8 count][count x (u32 id, u8 type, u8 sender, u8 target, u8 size, data)].
//! Resend every 0.1 s until acked, give up after 5 s, dedupe incoming ids (last 4096).

use std::collections::{HashSet, VecDeque};

pub const RESEND_S: f64 = 0.1;
pub const EXPIRE_S: f64 = 5.0;
pub const MAX_PAYLOAD: usize = 200;
pub const RECENT_CAP: usize = 4096;

#[derive(Clone, Debug)]
pub struct Pending {
    pub id: u32,
    pub etype: u8,
    pub sender: u8,
    pub target: u8,
    pub data: Vec<u8>,
    pub first: f64,
    pub last: f64,
}

/// (type, sender, target, data)
pub type Event = (u8, u8, u8, Vec<u8>);

#[derive(Default)]
pub struct EventChannel {
    pub pending: Vec<Pending>,
    pub acks: Vec<u32>,
    recent: VecDeque<u32>,
    recent_set: HashSet<u32>,
    next_id: u32,
    pub expired: u64,
}

impl EventChannel {
    pub fn new() -> Self {
        EventChannel { next_id: 1, ..Default::default() }
    }

    pub fn queue(&mut self, etype: u8, sender: u8, target: u8, data: &[u8], now: f64) {
        let data = data[..data.len().min(MAX_PAYLOAD)].to_vec();
        self.pending.push(Pending { id: self.next_id, etype, sender, target, data, first: now, last: 0.0 });
        self.next_id = self.next_id.wrapping_add(1);
        if self.next_id == 0 {
            self.next_id = 1;
        }
    }

    /// True when a write would carry something (acks or an event due for (re)send).
    pub fn due(&self, now: f64) -> bool {
        if !self.acks.is_empty() {
            return true;
        }
        self.pending.iter().any(|e| now - e.first <= EXPIRE_S && (e.last <= 0.0 || now - e.last >= RESEND_S))
    }

    pub fn write_block(&mut self, now: f64) -> Vec<u8> {
        self.write_block_cap(now, 1024)
    }

    pub fn write_block_cap(&mut self, now: f64, cap: usize) -> Vec<u8> {
        let n0 = self.pending.len();
        self.pending.retain(|e| now - e.first <= EXPIRE_S);
        self.expired += (n0 - self.pending.len()) as u64;
        let mut out = Vec::new();
        let k = self.acks.len().min(255);
        if 1 + k * 4 > cap {
            return out;
        }
        out.push(k as u8);
        for a in &self.acks[..k] {
            out.extend_from_slice(&a.to_le_bytes());
        }
        self.acks.drain(..k);
        if out.len() + 1 > cap {
            return out;
        }
        let cpos = out.len();
        out.push(0);
        let mut count = 0usize;
        for e in self.pending.iter_mut() {
            if e.last > 0.0 && now - e.last < RESEND_S {
                continue;
            }
            let need = 8 + e.data.len();
            if out.len() + need > cap || count >= 255 {
                break;
            }
            out.extend_from_slice(&e.id.to_le_bytes());
            out.extend_from_slice(&[e.etype, e.sender, e.target, e.data.len() as u8]);
            out.extend_from_slice(&e.data);
            e.last = now;
            count += 1;
        }
        out[cpos] = count as u8;
        out
    }

    /// Apply acks, return the NEW events (duplicates acked, not returned). Bounds-checked like the Python: a short block
    /// ends the read where it runs out.
    pub fn read_block(&mut self, buf: &[u8]) -> Vec<Event> {
        let mut out = Vec::new();
        let n = buf.len();
        let mut o = 0usize;
        if o >= n {
            return out;
        }
        let ackc = buf[o] as usize;
        o += 1;
        for _ in 0..ackc {
            if o + 4 > n {
                return out;
            }
            let a = u32::from_le_bytes(buf[o..o + 4].try_into().unwrap());
            o += 4;
            self.pending.retain(|e| e.id != a);
        }
        if o >= n {
            return out;
        }
        let cnt = buf[o] as usize;
        o += 1;
        for _ in 0..cnt {
            if o + 8 > n {
                return out;
            }
            let eid = u32::from_le_bytes(buf[o..o + 4].try_into().unwrap());
            let (et, snd, tgt, sz) = (buf[o + 4], buf[o + 5], buf[o + 6], buf[o + 7] as usize);
            o += 8;
            if o + sz > n {
                return out;
            }
            self.acks.push(eid);
            if !self.seen(eid) {
                out.push((et, snd, tgt, buf[o..o + sz].to_vec()));
            }
            o += sz;
        }
        out
    }

    fn seen(&mut self, eid: u32) -> bool {
        if self.recent_set.contains(&eid) {
            return true;
        }
        if self.recent.len() >= RECENT_CAP {
            if let Some(old) = self.recent.pop_front() {
                self.recent_set.remove(&old);
            }
        }
        self.recent.push_back(eid);
        self.recent_set.insert(eid);
        false
    }
}
