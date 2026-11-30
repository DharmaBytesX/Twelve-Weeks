//! Unlock progress restore (op 0xAC -> 0xAD) and the customization copy upload (op 0xAE -> 0xAF), re/restore-1126/SPEC.md.
//! The ext keeps unlock progress in its own sealed file; a rename / reinstall / new PC lost it. The server answers the account's career
//! counters (the client raises its own to max(local, server)) and keeps a copy of the whole customization file per account.
use super::*;
use crate::clock;
use parking_lot::Mutex;
use rusqlite::{params, Connection, OptionalExtension};
use std::collections::{BTreeMap, HashMap};
use std::sync::LazyLock;

pub const OP_RESTORE: u8 = 0xAC;
pub const OP_RESTORE_REPLY: u8 = 0xAD;
pub const OP_CZCOPY: u8 = 0xAE;
pub const OP_CZCOPY_REPLY: u8 = 0xAF;

const RESTORE_CACHE_S: f64 = 60.0;
const RESTORE_EVERY_S: f64 = 30.0;
const CZCOPY_MAX: usize = 16 * 1024;
const CZCOPY_EVERY_S: f64 = 240.0;
const CZCOPY_STALE_S: f64 = 600.0;
const CZCOPY_KEEP: i64 = 20;

/// account key (steam id or install id) -> (time, reply text)
static RESTORE_CACHE: LazyLock<Mutex<HashMap<String, (f64, String)>>> = LazyLock::new(|| Mutex::new(HashMap::new()));
/// token -> time of its last answered request
static RESTORE_LAST: LazyLock<Mutex<HashMap<String, f64>>> = LazyLock::new(|| Mutex::new(HashMap::new()));

fn col_s(c: &Connection, sql: &str, p: impl rusqlite::Params) -> rusqlite::Result<Vec<String>> {
    let mut st = c.prepare(sql)?;
    let v = st.query_map(p, |r| r.get::<_, String>(0))?.collect::<rusqlite::Result<Vec<_>>>()?;
    Ok(v)
}

fn has_table(c: &Connection, t: &str) -> rusqlite::Result<bool> {
    Ok(c.query_row("SELECT 1 FROM sqlite_master WHERE type='table' AND name=?", [t], |_| Ok(())).optional()?.is_some())
}

/// (account key, steam id, the account's tokens, achievement keys to read)
fn account(c: &Connection, token: &str) -> rusqlite::Result<Option<(String, i64, Vec<String>, Vec<String>)>> {
    let sid: i64 = c.query_row("SELECT steamid FROM players WHERE token=?", [token], |r| r.get::<_, Option<i64>>(0)).optional()?.flatten().unwrap_or(0);
    let iid = crate::clan::clan::token_id(token);
    let mut toks: Vec<String> = if sid != 0 {
        col_s(c, "SELECT token FROM players WHERE steamid=?", [sid])?
    } else {
        col_s(c, "SELECT token FROM players WHERE lower(substr(token, 41, 24))=?", [&iid])?
    };
    if !toks.iter().any(|t| t.eq_ignore_ascii_case(token)) {
        let known = c.query_row("SELECT 1 FROM players WHERE token=?", [token], |_| Ok(())).optional()?.is_some();
        if !known {
            return Ok(None);
        }
        toks.push(token.to_string());
    }
    // the achievement rows live under "s:<steam id>" or, for an account whose clan never moved to the Steam key, under a token id: read them all, max per label
    let mut keys: Vec<String> = Vec::new();
    if sid != 0 {
        keys.push(format!("s:{}", sid));
    }
    for t in &toks {
        let k = crate::clan::clan::token_id(t);
        if !keys.contains(&k) {
            keys.push(k);
        }
    }
    let akey = if sid != 0 { format!("s:{}", sid) } else { iid };
    Ok(Some((akey, sid, toks, keys)))
}

fn in_list(n: usize) -> String {
    vec!["?"; n].join(",")
}

/// the reply text of an account (the SPEC table): v=1, matches, wins, flawless, streak, count, best, mapwin
fn restore_text(c: &Connection, toks: &[String], keys: &[String]) -> rusqlite::Result<(String, usize)> {
    let mut lines: Vec<String> = vec!["v=1".to_string()];
    let mut ach: BTreeMap<i64, i64> = BTreeMap::new();
    if has_table(c, "ach_count")? && !keys.is_empty() {
        let q = format!("SELECT lab, MAX(n) FROM ach_count WHERE key IN ({}) GROUP BY lab", in_list(keys.len()));
        let mut st = c.prepare(&q)?;
        let mut rows = st.query(rusqlite::params_from_iter(keys.iter()))?;
        while let Some(r) = rows.next()? {
            ach.insert(r.get::<_, i64>(0)?, r.get::<_, Option<i64>>(1)?.unwrap_or(0));
        }
    }
    let ms = has_table(c, "match_stats")? && !toks.is_empty();
    let tq = in_list(toks.len());
    let tp = || rusqlite::params_from_iter(toks.iter());
    let a = |l: i64| ach.get(&l).copied().unwrap_or(0);
    if a(200) > 0 {
        lines.push(format!("matches\t{}", a(200)));
    }
    if a(201) > 0 {
        lines.push(format!("wins\t{}", a(201)));
    }
    if ms {
        let n: i64 = c.query_row(&format!("SELECT COUNT(*) FROM match_stats WHERE token IN ({}) AND win=1 AND deaths=0", tq), tp(), |r| r.get(0))?;
        if n > 0 {
            lines.push(format!("flawless\t{}", n));
        }
    }
    let mut streak = a(23);
    if streak <= 0 && has_table(c, "pstats")? && !toks.is_empty() {
        streak = c.query_row(&format!("SELECT MAX(streak) FROM pstats WHERE token IN ({})", tq), tp(), |r| r.get::<_, Option<i64>>(0))?.unwrap_or(0);
    }
    if streak > 0 {
        lines.push(format!("streak\t{}", streak));
    }
    for (l, n) in &ach {
        if (1..=63).contains(l) && *n > 0 {
            lines.push(format!("count\t{}\t{}", l, n));
        }
    }
    if ms {
        let (d, e, rv, h): (Option<i64>, Option<i64>, Option<i64>, Option<i64>) = c.query_row(
            &format!("SELECT MAX(downs), MAX(execs), MAX(revives), MAX(heads) FROM match_stats WHERE token IN ({})", tq),
            tp(),
            |r| Ok((r.get(0)?, r.get(1)?, r.get(2)?, r.get(3)?)),
        )?;
        for (lab, v) in [(1, d), (2, e), (3, rv), (4, h)] {
            if let Some(v) = v.filter(|v| *v > 0) {
                lines.push(format!("best\t{}\t{}", lab, v));
            }
        }
        let mut st = c.prepare(&format!("SELECT upper(trim(map)), COUNT(*) FROM match_stats WHERE token IN ({}) AND win=1 AND map IS NOT NULL AND trim(map)<>'' GROUP BY upper(trim(map)) ORDER BY 1", tq))?;
        let mut rows = st.query(tp())?;
        while let Some(r) = rows.next()? {
            let m: String = r.get(0)?;
            let n: i64 = r.get(1)?;
            let m: String = m.chars().filter(|ch| *ch != '\t' && *ch != '\n' && *ch != '\r').collect();
            if n > 0 && !m.is_empty() {
                lines.push(format!("mapwin\t{}\t{}", m, n));
            }
        }
    }
    // (~4 KB cap: whole lines only)
    let mut out = String::new();
    let mut k = 0usize;
    for l in &lines {
        if out.len() + l.len() + 1 > 4000 {
            break;
        }
        if !out.is_empty() {
            out.push('\n');
        }
        out.push_str(l);
        k += 1;
    }
    Ok((out, k))
}

/// Op 0xAC [64B token][u8 ver=1] -> 0xAD the account's career counters (read only; cached 60 s per account; one request per token per 30 s)
pub fn restore_op(pl: &[u8]) -> Option<Vec<u8>> {
    if pl.len() < 65 || pl[64] != 1 {
        return None;
    }
    let token = tok64(pl).to_lowercase();
    if !is_token(&token) {
        return None;
    }
    let now = clock::now();
    {
        let mut l = RESTORE_LAST.lock();
        if l.get(&token).is_some_and(|t| now - *t < RESTORE_EVERY_S) {
            return None; // (rate limit: the ext retries at its next menu visit)
        }
        if l.len() > 20000 {
            l.retain(|_, t| now - *t < 3600.0);
        }
        l.insert(token.clone(), now);
    }
    let r = db::db_read(|c| {
        let Some((akey, sid, toks, keys)) = account(c, &token)? else { return Ok(None) };
        if let Some((t, txt)) = RESTORE_CACHE.lock().get(&akey).cloned() {
            if now - t < RESTORE_CACHE_S {
                return Ok(Some((sid, txt, 0usize, true)));
            }
        }
        let (txt, k) = restore_text(c, &toks, &keys)?;
        {
            let mut m = RESTORE_CACHE.lock();
            if m.len() > 5000 {
                m.retain(|_, v| now - v.0 < RESTORE_CACHE_S);
            }
            m.insert(akey, (now, txt.clone()));
        }
        Ok(Some((sid, txt, k, false)))
    });
    let name = get_name(&token);
    match r {
        Ok(Some((sid, txt, k, cached))) => {
            let k = if cached { txt.lines().count() } else { k };
            dlog!("RESTORE", if name.is_empty() { tag(&token) } else { name }, sid, format!("lines={}", k), if cached { "(cached)" } else { "" });
            Some(msg(OP_RESTORE_REPLY, txt.as_bytes()))
        }
        Ok(None) => {
            dlog!("RESTORE", tag(&token), "unknown account - v=1 only");
            Some(msg(OP_RESTORE_REPLY, b"v=1"))
        }
        Err(e) => {
            dlog!("RESTORE failed", tag(&token), e);
            None
        }
    }
}

struct Upload {
    uid: u32,
    parts: u8,
    next: u8,
    buf: Vec<u8>,
    t0: f64,
    drop: bool,
}
/// token -> the upload being reassembled
static CZ_UP: LazyLock<Mutex<HashMap<String, Upload>>> = LazyLock::new(|| Mutex::new(HashMap::new()));
/// token -> time its last upload started (1 per 4 min)
static CZ_LAST: LazyLock<Mutex<HashMap<String, f64>>> = LazyLock::new(|| Mutex::new(HashMap::new()));

fn cz_store(token: &str, text: &[u8]) -> db::DbResult<(i64, usize)> {
    let now = clock::now();
    db::with_write(|c| {
        c.execute_batch(
            "CREATE TABLE IF NOT EXISTS cz_copy(steamid INTEGER, token TEXT, at REAL, bytes INTEGER, text TEXT);
             CREATE INDEX IF NOT EXISTS cz_copy_sid ON cz_copy(steamid, at);
             CREATE INDEX IF NOT EXISTS cz_copy_tok ON cz_copy(token, at);",
        )?;
        let row: Option<Option<i64>> = c.query_row("SELECT steamid FROM players WHERE token=?", [token], |r| r.get::<_, Option<i64>>(0)).optional()?;
        let Some(sid) = row else { return Ok((-1, 0)) }; // (a token the server never saw: nothing stored)
        let sid = sid.unwrap_or(0);
        let txt = String::from_utf8_lossy(text).into_owned();
        c.execute("INSERT INTO cz_copy(steamid, token, at, bytes, text) VALUES(?,?,?,?,?)", params![sid, token, now, text.len() as i64, txt])?;
        // newest 20 per account (steam id; a token without one is its own account)
        if sid != 0 {
            c.execute(
                "DELETE FROM cz_copy WHERE steamid=?1 AND rowid NOT IN (SELECT rowid FROM cz_copy WHERE steamid=?1 ORDER BY at DESC LIMIT ?2)",
                params![sid, CZCOPY_KEEP],
            )?;
        } else {
            c.execute(
                "DELETE FROM cz_copy WHERE steamid=0 AND token=?1 AND rowid NOT IN (SELECT rowid FROM cz_copy WHERE steamid=0 AND token=?1 ORDER BY at DESC LIMIT ?2)",
                params![token, CZCOPY_KEEP],
            )?;
        }
        Ok((sid, text.len()))
    })
}

/// Op 0xAE [64B token][u8 ver=1][u32 LE upload id][u8 part][u8 parts][u8 len][len bytes] -> 0xAF "ok" for every part.
/// Parts come in order (one request at a time); the whole file (<= 16 KB) goes into cz_copy, newest 20 per account; 1 upload per token per 4 min.
pub fn czcopy_op(pl: &[u8]) -> Option<Vec<u8>> {
    if pl.len() < 72 || pl[64] != 1 {
        return Some(msg(OP_CZCOPY_REPLY, b"bad"));
    }
    let token = tok64(pl).to_lowercase();
    if !is_token(&token) {
        return None;
    }
    let uid = u32::from_le_bytes([pl[65], pl[66], pl[67], pl[68]]);
    let (part, parts, len) = (pl[69], pl[70], pl[71] as usize);
    if parts == 0 || part >= parts || pl.len() < 72 + len {
        return Some(msg(OP_CZCOPY_REPLY, b"bad"));
    }
    let data = &pl[72..72 + len];
    let now = clock::now();
    let done: Option<Vec<u8>> = {
        let mut ups = CZ_UP.lock();
        ups.retain(|_, u| now - u.t0 < CZCOPY_STALE_S);
        if part == 0 {
            let mut last = CZ_LAST.lock();
            // (a restart from part 0 of an upload not finished yet - the ext's 60 s no-reply retry, same or new id - is not a new upload)
            let too_soon = last.get(&token).is_some_and(|t| now - *t < CZCOPY_EVERY_S) && !ups.get(&token).is_some_and(|u| !u.drop);
            if last.len() > 20000 {
                last.retain(|_, t| now - *t < 3600.0);
            }
            if !too_soon {
                last.insert(token.clone(), now);
            }
            ups.insert(token.clone(), Upload { uid, parts, next: 0, buf: Vec::new(), t0: now, drop: too_soon });
        }
        match ups.get_mut(&token) {
            Some(u) if u.uid == uid && u.parts == parts && u.next == part => {
                if u.buf.len() + data.len() > CZCOPY_MAX {
                    u.drop = true;
                }
                if !u.drop {
                    u.buf.extend_from_slice(data);
                }
                u.next += 1;
                if u.next == u.parts {
                    let u = ups.remove(&token);
                    u.filter(|u| !u.drop).map(|u| u.buf)
                } else {
                    None
                }
            }
            _ => None, // (a part out of order / of an upload we do not hold: acknowledged, ignored; the ext restarts from part 0)
        }
    };
    if let Some(buf) = done {
        match cz_store(&token, &buf) {
            Ok((-1, _)) => dlog!("CZCOPY", tag(&token), "unknown token - not stored"),
            Ok((sid, n)) => {
                let name = get_name(&token);
                dlog!("CZCOPY", if name.is_empty() { tag(&token) } else { name }, sid, n);
            }
            Err(e) => dlog!("CZCOPY failed", tag(&token), e),
        }
    }
    Some(msg(OP_CZCOPY_REPLY, b"ok"))
}

/// (selftest) forget the caches and the uploads in progress
pub fn restore_reset() {
    RESTORE_CACHE.lock().clear();
    RESTORE_LAST.lock().clear();
    CZ_UP.lock().clear();
    CZ_LAST.lock().clear();
}
