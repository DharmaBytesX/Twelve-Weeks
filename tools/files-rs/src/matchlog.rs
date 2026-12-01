//! POST /matchlog: a player's match log (brotli, as the launcher sent it) stored for the replay pull job to link to a match.
//! Layout: <root>/<YYYYMMDD UTC>/<id>.log.br + <id>.json. The body is never decompressed here. The client address is only used
//! for the rate limit and is not stored.
use crate::http::{gmtime, now_secs, pct_decode};
use serde_json::{json, Value};
use std::fs::{self, File};
use std::io::{self, Write};
use std::path::{Path, PathBuf};

pub const MAX_BODY: u64 = 8 * 1024 * 1024;
pub const RATE_N: usize = 30;
pub const RATE_WINDOW: f64 = 3600.0;
const MAX_RAW: u64 = 1 << 30;

pub struct LogError {
    pub status: u16,
    pub msg: String,
}

fn err(status: u16, msg: impl Into<String>) -> LogError {
    LogError { status, msg: msg.into() }
}

/// The optional request headers (already read as strings; name, version and launcher are still percent-encoded).
#[derive(Default, Clone, Copy)]
pub struct Headers<'a> {
    pub log_name: &'a str,
    pub log_size: Option<&'a str>,
    pub name: Option<&'a str>,
    pub steam: Option<&'a str>,
    pub version: Option<&'a str>,
    pub launcher: Option<&'a str>,
}

pub struct Saved {
    pub id: String,
    pub dir: PathBuf,
}

/// Basename of the uploaded file name, only [A-Za-z0-9._-], must look like t2r-match-*.log.
pub fn clean_log_name(raw: &str) -> Option<String> {
    let base = raw.rsplit(['/', '\\']).next().unwrap_or("");
    if base.is_empty() || base.len() > 120 {
        return None;
    }
    if !base.chars().all(|c| c.is_ascii_alphanumeric() || c == '.' || c == '_' || c == '-') {
        return None;
    }
    if !(base.starts_with("t2r-match-") && base.ends_with(".log")) || base.contains("..") {
        return None;
    }
    Some(base.to_string())
}

fn text_field(v: Option<&str>, max: usize, decode: bool) -> Result<String, LogError> {
    let raw = v.unwrap_or("").trim();
    let s = if decode { pct_decode(raw, false).ok_or_else(|| err(400, "bad header encoding"))? } else { raw.to_string() };
    let s: String = s.chars().filter(|c| !c.is_control()).collect();
    Ok(s.trim().chars().take(max).collect())
}

fn rand_hex(n: usize) -> String {
    use std::io::Read;
    let mut b = vec![0u8; n];
    if File::open("/dev/urandom").and_then(|mut f| f.read_exact(&mut b)).is_err() {
        let mut x = (now_secs() * 1e9) as u64 ^ (std::process::id() as u64) << 32;
        for v in b.iter_mut() {
            x ^= x << 13;
            x ^= x >> 7;
            x ^= x << 17;
            *v = x as u8;
        }
    }
    b.iter().map(|x| format!("{:02x}", x)).collect()
}

pub fn save_matchlog(root: &Path, body: &[u8], h: &Headers, now: i64) -> Result<Saved, LogError> {
    if body.is_empty() {
        return Err(err(400, "empty body"));
    }
    if body.len() as u64 > MAX_BODY {
        return Err(err(413, "log too large"));
    }
    let log_name = clean_log_name(h.log_name).ok_or_else(|| err(400, "bad log name"))?;
    let raw_size = match h.log_size.map(str::trim).filter(|s| !s.is_empty()) {
        None => None,
        Some(s) => match s.parse::<u64>() {
            Ok(n) if n <= MAX_RAW => Some(n),
            _ => return Err(err(400, "bad log size")),
        },
    };
    let steam = text_field(h.steam, 30, false)?;
    if !steam.is_empty() && !(steam.len() >= 15 && steam.len() <= 20 && steam.bytes().all(|c| c.is_ascii_digit())) {
        return Err(err(400, "bad steam id"));
    }
    let name = text_field(h.name, 40, true)?;
    let version = text_field(h.version, 60, true)?;
    let launcher = text_field(h.launcher, 30, true)?;
    let (y, mo, d, hh, mm, ss) = gmtime(now);
    let day = format!("{:04}{:02}{:02}", y, mo, d);
    let dir = root.join(&day);
    fs::create_dir_all(&dir).map_err(|_| err(500, "could not store the log"))?;
    let mut id = String::new();
    for _ in 0..20 {
        let c = format!("{:02}{:02}{:02}-{}", hh, mm, ss, rand_hex(4));
        if !dir.join(format!("{}.json", c)).exists() && !dir.join(format!("{}.log.br", c)).exists() {
            id = c;
            break;
        }
    }
    if id.is_empty() {
        return Err(err(500, "could not store the log"));
    }
    let io_err = |_: io::Error| err(500, "could not store the log");
    let tmp = dir.join(format!("{}.log.br.part", id));
    File::create(&tmp).and_then(|mut f| f.write_all(body)).map_err(io_err)?;
    let meta = json!({
        "id": id, "log_name": log_name, "received": now,
        "name": name, "steam": steam, "version": version, "launcher": launcher,
        "utc_start": Value::Null, "utc_end": Value::Null, "slot": Value::Null, "build": Value::Null,
        "size": raw_size, "size_br": body.len(), "sid": Value::Null, "gen": Value::Null,
    });
    let jtmp = dir.join(format!("{}.json.part", id));
    let res = File::create(&jtmp)
        .and_then(|mut f| f.write_all(meta.to_string().as_bytes()))
        .and_then(|_| fs::rename(&tmp, dir.join(format!("{}.log.br", id))))
        .and_then(|_| fs::rename(&jtmp, dir.join(format!("{}.json", id))));
    if let Err(e) = res {
        let _ = fs::remove_file(&tmp);
        let _ = fs::remove_file(&jtmp);
        let _ = fs::remove_file(dir.join(format!("{}.log.br", id)));
        return Err(io_err(e));
    }
    Ok(Saved { id, dir })
}

#[cfg(test)]
mod tests {
    use super::*;

    fn tmp(tag: &str) -> PathBuf {
        let d = std::env::temp_dir().join(format!("t2r-mlog-{}-{}", tag, std::process::id()));
        let _ = fs::remove_dir_all(&d);
        d
    }

    const LN: &str = "t2r-match-20260101-120000-map.log";

    #[test]
    fn names() {
        assert_eq!(clean_log_name(LN).as_deref(), Some(LN));
        assert_eq!(clean_log_name("C:\\x\\logs\\t2r-match-1-a.log").as_deref(), Some("t2r-match-1-a.log"));
        assert_eq!(clean_log_name("../t2r-match-1.log/x"), None);
        assert_eq!(clean_log_name("t2r-play.log"), None);
        assert_eq!(clean_log_name("t2r-match-a b.log"), None);
        assert_eq!(clean_log_name(""), None);
    }

    #[test]
    fn stores_and_refuses() {
        let root = tmp("ok");
        let h = Headers {
            log_name: LN,
            log_size: Some("12345"),
            name: Some("Bob%20%3Cx%3E"),
            steam: Some("76561190000000001"),
            version: Some("build 1"),
            launcher: Some("0.1.60"),
        };
        let s = save_matchlog(&root, b"\x1b\x05brotli", &h, 1_800_000_000).ok().unwrap();
        assert!(s.dir.ends_with("20270115"));
        assert_eq!(fs::read(s.dir.join(format!("{}.log.br", s.id))).unwrap(), b"\x1b\x05brotli");
        let j: Value = serde_json::from_slice(&fs::read(s.dir.join(format!("{}.json", s.id))).unwrap()).unwrap();
        assert_eq!(j["name"], "Bob <x>");
        assert_eq!(j["steam"], "76561190000000001");
        assert_eq!(j["size"], 12345);
        assert_eq!(j["size_br"], 8);
        assert!(j["sid"].is_null() && j["gen"].is_null() && j.get("token_hash").is_none() && j.get("ip").is_none());
        let bad = |h: Headers, body: &[u8]| save_matchlog(&root, body, &h, 1_800_000_000).err().unwrap().status;
        assert_eq!(bad(Headers { log_name: "x.log", ..h }, b"a"), 400);
        assert_eq!(bad(h, b""), 400);
        assert_eq!(bad(h, &vec![0u8; MAX_BODY as usize + 1]), 413);
        assert_eq!(bad(Headers { steam: Some("12ab"), ..h }, b"a"), 400);
        assert_eq!(bad(Headers { log_size: Some("-1"), ..h }, b"a"), 400);
        assert_eq!(fs::read_dir(&s.dir).unwrap().count(), 2);
        let _ = fs::remove_dir_all(&root);
    }
}
