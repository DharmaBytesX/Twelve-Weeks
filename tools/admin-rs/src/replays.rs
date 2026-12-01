//! Match recordings on the admin site (read only).
//!
//! The pull job on the web box fills `<update-data>/replays` (recordings, match info, daemon lines) and
//! `<update-data>/matchlogs` (player match logs, brotli). This module lists them, shows one match and hands out the
//! files. Nothing here writes. Names that reach the file system are checked against fixed patterns first, and every
//! resolved path must stay under the data root.
use std::collections::HashMap;
use std::fs::File;
use std::io::{self, Read, Write};
use std::path::{Path, PathBuf};
use std::sync::{Mutex, OnceLock};
use std::time::UNIX_EPOCH;

use serde_json::{json, Value};

/// Matches older than this many days (by their date folder) drop off the list; kept ones stay.
const LIST_DAYS: i64 = 7;
/// Largest zip we write: plain zip, no zip64 records.
const ZIP_LIMIT: u64 = 3_900_000_000;

/// `<sid 8 hex>-<gen 8 hex>`
pub fn valid_id(s: &str) -> bool {
    let b = s.as_bytes();
    b.len() == 17 && b[8] == b'-' && b.iter().enumerate().all(|(i, c)| i == 8 || matches!(c, b'0'..=b'9' | b'a'..=b'f'))
}

/// `YYYYMMDD`
pub fn valid_date(s: &str) -> bool {
    s.len() == 8 && s.bytes().all(|c| c.is_ascii_digit())
}

/// An upload id of a player log (`<id>.log.br`): plain file name characters only.
fn valid_upload_id(s: &str) -> bool {
    !s.is_empty() && s.len() <= 80 && !s.starts_with('.') && s.bytes().all(|c| c.is_ascii_alphanumeric() || c == b'_' || c == b'-' || c == b'.') && !s.contains("..")
}

fn days_from_civil(y: i64, m: i64, d: i64) -> i64 {
    let y = if m <= 2 { y - 1 } else { y };
    let era = y.div_euclid(400);
    let yoe = y - era * 400;
    let doy = (153 * (if m > 2 { m - 3 } else { m + 9 }) + 2) / 5 + d - 1;
    let doe = yoe * 365 + yoe / 4 - yoe / 100 + doy;
    era * 146097 + doe - 719468
}

fn civil_from_days(z: i64) -> (i64, i64, i64) {
    let z = z + 719468;
    let era = z.div_euclid(146097);
    let doe = z - era * 146097;
    let yoe = (doe - doe / 1460 + doe / 36524 - doe / 146096) / 365;
    let y = yoe + era * 400;
    let doy = doe - (365 * yoe + yoe / 4 - yoe / 100);
    let mp = (5 * doy + 2) / 153;
    let d = doy - (153 * mp + 2) / 5 + 1;
    let m = if mp < 10 { mp + 3 } else { mp - 9 };
    (if m <= 2 { y + 1 } else { y }, m, d)
}

/// `YYYYMMDD` (UTC) of a unix time.
fn utc_date(t: i64) -> String {
    let (y, m, d) = civil_from_days(t.div_euclid(86400));
    format!("{:04}{:02}{:02}", y, m, d)
}

fn date_days(s: &str) -> Option<i64> {
    if !valid_date(s) {
        return None;
    }
    Some(days_from_civil(s[0..4].parse().ok()?, s[4..6].parse().ok()?, s[6..8].parse().ok()?))
}

/// `path` resolved, only if it is a regular file under `root` (symlinks pointing out are refused).
fn safe_file(root: &Path, path: &Path) -> Option<PathBuf> {
    let r = root.canonicalize().ok()?;
    let p = path.canonicalize().ok()?;
    (p.starts_with(&r) && p.is_file()).then_some(p)
}

fn dated_dirs(base: &Path) -> Vec<(String, PathBuf)> {
    let mut v = Vec::new();
    if let Ok(rd) = std::fs::read_dir(base) {
        for e in rd.flatten() {
            let n = e.file_name().to_string_lossy().into_owned();
            if valid_date(&n) && e.path().is_dir() {
                v.push((n, e.path()));
            }
        }
    }
    v
}

struct Found {
    json: PathBuf,
    dir: PathBuf,
    kept: bool,
}

/// The folder holding `<id>.json`: the keep folder first, then the dated ones.
fn find(root: &Path, id: &str) -> Option<Found> {
    if !valid_id(id) {
        return None;
    }
    let base = root.join("replays");
    let mut dirs = vec![(true, base.join("keep"))];
    dirs.extend(dated_dirs(&base).into_iter().map(|(_, p)| (false, p)));
    for (kept, dir) in dirs {
        let j = dir.join(format!("{}.json", id));
        if let Some(j) = safe_file(root, &j) {
            return Some(Found { json: j, dir, kept });
        }
    }
    None
}

type CacheMap = HashMap<PathBuf, (u64, u64, Value)>;

fn cache() -> &'static Mutex<CacheMap> {
    static C: OnceLock<Mutex<CacheMap>> = OnceLock::new();
    C.get_or_init(|| Mutex::new(HashMap::new()))
}

/// A match json, parsed; unchanged files come from a small cache (size + mtime).
fn load_json(p: &Path) -> Option<Value> {
    let md = std::fs::metadata(p).ok()?;
    let mt = md.modified().ok().and_then(|t| t.duration_since(UNIX_EPOCH).ok()).map(|d| d.as_nanos() as u64).unwrap_or(0);
    if let Some((s, m, v)) = cache().lock().ok()?.get(p) {
        if *s == md.len() && *m == mt {
            return Some(v.clone());
        }
    }
    if md.len() > 8 << 20 {
        return None;
    }
    let v: Value = serde_json::from_slice(&std::fs::read(p).ok()?).ok()?;
    if !v.is_object() {
        return None;
    }
    let mut c = cache().lock().ok()?;
    if c.len() > 20000 {
        c.clear();
    }
    c.insert(p.to_path_buf(), (md.len(), mt, v.clone()));
    Some(v)
}

fn s_of<'a>(v: &'a Value, k: &str) -> &'a str {
    v.get(k).and_then(Value::as_str).unwrap_or("")
}

fn i_of(v: &Value, k: &str) -> i64 {
    v.get(k).and_then(|x| x.as_i64().or_else(|| x.as_f64().map(|f| f as i64))).unwrap_or(0)
}

/// The daemon's map list (daemon-rs d/maps.rs MAPLIST): the 8 base maps, then the SP maps at fixed indices. Map pack maps come after
/// (index 25 on) and differ per server, so they show as "map N".
const MAP_NAMES: [&str; 25] = [
    "Forest", "Gas Station", "School", "Shipyard", "Resort", "Seraphite Camp", "Houses", "Hospital",
    "Hardware Store", "Motel", "Hillcrest", "TV Station", "Train Station", "Downtown", "Lodge", "Jackson Suburbs", "Suburbs",
    "Bookstore (Part I)", "Hillside", "Capitol Hill Shops", "Convention Center", "Overpass", "Chase", "Supermarket", "Plaza (Part I)",
];

/// The match file's "map": matchd writes the map index (matchd-replay info --json), older or hand-made files a name.
fn map_label(v: &Value) -> String {
    match v.get("map") {
        Some(Value::String(s)) => s.clone(),
        Some(x) => match x.as_i64() {
            Some(i) => usize::try_from(i).ok().and_then(|i| MAP_NAMES.get(i)).map(|s| s.to_string()).unwrap_or_else(|| format!("map {}", i)),
            None => String::new(),
        },
        None => String::new(),
    }
}

fn roster_names(v: &Value) -> Vec<String> {
    let mut out: Vec<String> = Vec::new();
    if let Some(Value::Object(r)) = v.get("roster") {
        for p in r.values() {
            let n = s_of(p, "name");
            if !n.is_empty() && !out.iter().any(|x| x == n) {
                out.push(n.to_string());
            }
        }
    }
    out
}

fn log_names(v: &Value) -> Vec<String> {
    v.get("logs").and_then(Value::as_array).map(|a| a.iter().map(|l| s_of(l, "name").to_string()).filter(|n| !n.is_empty()).collect()).unwrap_or_default()
}

fn has_file(root: &Path, dir: &Path, name: &str) -> Option<u64> {
    safe_file(root, &dir.join(name)).and_then(|p| std::fs::metadata(p).ok()).map(|m| m.len())
}

struct Row {
    start: i64,
    id: String,
    value: Value,
    hay: String,
}

fn rows(root: &Path, now: i64) -> Vec<Row> {
    let base = root.join("replays");
    let first = utc_date(now - LIST_DAYS * 86400);
    let mut dirs: Vec<(bool, String, PathBuf)> = vec![(true, "keep".into(), base.join("keep"))];
    for (n, p) in dated_dirs(&base) {
        if n >= first {
            dirs.push((false, n, p));
        }
    }
    let mut seen: HashMap<String, usize> = HashMap::new();
    let mut out: Vec<Row> = Vec::new();
    for (kept, dname, dir) in dirs {
        let Ok(rd) = std::fs::read_dir(&dir) else { continue };
        for e in rd.flatten() {
            let fname = e.file_name().to_string_lossy().into_owned();
            let Some(id) = fname.strip_suffix(".json") else { continue };
            if !valid_id(id) {
                continue;
            }
            let Some(jp) = safe_file(root, &e.path()) else { continue };
            let Some(v) = load_json(&jp) else { continue };
            let start = i_of(&v, "start_unix");
            let names = roster_names(&v);
            let logs = v.get("logs").and_then(Value::as_array).map(|a| a.len()).unwrap_or(0);
            let marks = v.get("marks").and_then(Value::as_array).map(|a| a.len()).unwrap_or(0);
            let is_kept = kept || v.get("kept").and_then(Value::as_bool).unwrap_or(false);
            let value = json!({
                "id": id, "date": if kept { Value::Null } else { Value::String(dname.clone()) }, "kept": is_kept,
                "map": map_label(&v), "mode": s_of(&v, "mode"), "dur_s": i_of(&v, "dur_s"), "start_unix": start,
                "players": names, "nplayers": names.len(), "nmarks": marks, "nlogs": logs,
                "ended": v.get("ended").cloned().unwrap_or(Value::Null), "box": s_of(&v, "box"),
                "size_xz": i_of(&v, "size_xz"),
            });
            let mut hay = format!("{} {} {}", id, map_label(&v), s_of(&v, "mode"));
            for n in names.iter().chain(log_names(&v).iter()) {
                hay.push(' ');
                hay.push_str(n);
            }
            let row = Row { start, id: id.to_string(), value, hay: hay.to_lowercase() };
            match seen.get(id) {
                Some(&i) => {
                    if kept {
                        out[i] = row;
                    }
                }
                None => {
                    seen.insert(id.to_string(), out.len());
                    out.push(row);
                }
            }
        }
    }
    out.sort_by(|a, b| b.start.cmp(&a.start).then_with(|| b.id.cmp(&a.id)));
    out
}

/// The list: last 7 days plus everything kept, newest first, filtered by `q` (player name, map, mode or sid), paged.
pub fn list(root: &Path, q: &str, page: usize, per: usize, now: i64) -> Value {
    let per = per.clamp(1, 100);
    let page = page.max(1);
    let terms: Vec<String> = q.split_whitespace().map(|t| t.to_lowercase()).collect();
    let all = rows(root, now);
    let hit: Vec<&Row> = all.iter().filter(|r| terms.iter().all(|t| r.hay.contains(t.as_str()))).collect();
    let total = hit.len();
    let items: Vec<Value> = hit.into_iter().skip((page - 1) * per).take(per).map(|r| r.value.clone()).collect();
    json!({"ok": true, "total": total, "page": page, "per": per, "pages": total.div_ceil(per).max(1), "q": q, "days": LIST_DAYS, "matches": items})
}

fn mmss(t: i64) -> String {
    let t = t.max(0);
    format!("{}:{:02}", t / 60, t % 60)
}

/// One match: header, roster, marks (with names), the files that exist, the linked player logs.
pub fn detail(root: &Path, id: &str) -> Value {
    let Some(f) = find(root, id) else { return json!({"ok": false, "error": "no such recording"}) };
    let Some(v) = load_json(&f.json) else { return json!({"ok": false, "error": "the match info file is unreadable"}) };
    let mut roster: Vec<(i64, String, i64)> = Vec::new();
    let mut by_slot: HashMap<i64, String> = HashMap::new();
    if let Some(Value::Object(r)) = v.get("roster") {
        for (k, p) in r {
            let Ok(slot) = k.parse::<i64>() else { continue };
            let name = s_of(p, "name").to_string();
            by_slot.insert(slot, name.clone());
            roster.push((slot, name, i64_or(p.get("team"), -1)));
        }
    }
    roster.sort();
    let name_of = |slot: i64| -> Value {
        if slot == 255 {
            Value::Null
        } else {
            by_slot.get(&slot).map(|n| Value::String(n.clone())).unwrap_or_else(|| Value::String(format!("slot {}", slot)))
        }
    };
    let mut marks = Vec::new();
    if let Some(a) = v.get("marks").and_then(Value::as_array) {
        for m in a {
            let Some(m) = m.as_array() else { continue };
            let n = |i: usize| m.get(i).and_then(|x| x.as_f64()).unwrap_or(0.0);
            let (t, kind, actor, victim) = (n(0) as i64, n(1) as i64, n(2) as i64, n(3) as i64);
            marks.push(json!({"t": t, "at": mmss(t), "kind": kind, "actor": actor, "victim": victim, "actor_name": name_of(actor), "victim_name": name_of(victim)}));
        }
    }
    let stem = f.dir.join(id);
    let file = |suffix: &str| has_file(root, &f.dir, &format!("{}{}", stem.file_name().and_then(|s| s.to_str()).unwrap_or(""), suffix));
    let mut logs = Vec::new();
    if let Some(a) = v.get("logs").and_then(Value::as_array) {
        for l in a {
            let size = log_path(root, s_of(l, "file")).and_then(|p| std::fs::metadata(p).ok()).map(|m| m.len());
            logs.push(json!({"slot": l.get("slot").cloned().unwrap_or(Value::Null), "name": s_of(l, "name"), "file": s_of(l, "file"), "present": size.is_some(), "size_br": size}));
        }
    }
    let roster_json: Vec<Value> = roster.iter().map(|(s, n, t)| json!({"slot": s, "name": n, "team": t})).collect();
    json!({
        "ok": true, "id": id, "kept": f.kept || v.get("kept").and_then(Value::as_bool).unwrap_or(false),
        "sid": s_of(&v, "sid"), "gen": s_of(&v, "gen"), "map": map_label(&v), "mode": s_of(&v, "mode"), "seed": v.get("seed").cloned().unwrap_or(Value::Null),
        "dur_s": i_of(&v, "dur_s"), "length": mmss(i_of(&v, "dur_s")), "start_unix": i_of(&v, "start_unix"), "ended": v.get("ended").cloned().unwrap_or(Value::Null),
        "box": s_of(&v, "box"), "size_raw": i_of(&v, "size_raw"), "size_xz": i_of(&v, "size_xz"),
        "roster": roster_json, "marks": marks, "marks_error": v.get("marks_error").cloned().unwrap_or(Value::Null), "logs": logs,
        "files": {"rec": file(".t2rr.xz"), "daemon": file(".daemon.txt.xz"), "matchd": file(".matchd.txt.xz")},
    })
}

fn i64_or(v: Option<&Value>, d: i64) -> i64 {
    v.and_then(|x| x.as_i64()).unwrap_or(d)
}

/// Where a player log named by a match json lives. The pull job writes `file` as an upload id, optionally with a date
/// folder in front and the `.log.br` suffix behind; all of those forms resolve to `matchlogs/<date>/<id>.log.br`.
fn log_path(root: &Path, file: &str) -> Option<PathBuf> {
    let parts: Vec<&str> = file.split(['/', '\\']).filter(|p| !p.is_empty()).collect();
    let last = parts.last()?;
    let id = last.strip_suffix(".log.br").or_else(|| last.strip_suffix(".br")).or_else(|| last.strip_suffix(".json")).unwrap_or(last);
    if !valid_upload_id(id) {
        return None;
    }
    if parts.iter().any(|p| p.contains("..")) {
        return None;
    }
    let base = root.join("matchlogs");
    let mut dates: Vec<String> = Vec::new();
    if parts.len() >= 2 && valid_date(parts[parts.len() - 2]) {
        dates.push(parts[parts.len() - 2].to_string());
    } else {
        let mut all: Vec<String> = dated_dirs(&base).into_iter().map(|(n, _)| n).collect();
        all.sort_by(|a, b| b.cmp(a));
        dates = all;
    }
    for d in dates {
        if let Some(p) = safe_file(root, &base.join(&d).join(format!("{}.log.br", id))) {
            return Some(p);
        }
    }
    None
}

/// A download that is a file as stored.
pub struct FileDl {
    pub path: PathBuf,
    pub size: u64,
    pub name: String,
    pub ctype: &'static str,
}

pub enum Dl {
    File(FileDl),
    /// (entry name, brotli file) pairs, written as one zip of decompressed logs.
    Zip { name: String, entries: Vec<(String, PathBuf)> },
}

/// `kind`: rec, daemon, matchd, logs.
pub fn download(root: &Path, id: &str, kind: &str) -> Option<Dl> {
    let f = find(root, id)?;
    let (suffix, ctype) = match kind {
        "rec" => (".t2rr.xz", "application/x-xz"),
        "daemon" => (".daemon.txt.xz", "application/x-xz"),
        "matchd" => (".matchd.txt.xz", "application/x-xz"),
        "logs" => {
            let v = load_json(&f.json)?;
            let mut entries: Vec<(String, PathBuf)> = Vec::new();
            for l in v.get("logs").and_then(Value::as_array)? {
                let Some(p) = log_path(root, s_of(l, "file")) else { continue };
                let slot = l.get("slot").and_then(Value::as_i64).map(|s| s.to_string()).unwrap_or_else(|| "x".into());
                let clean: String = s_of(l, "name").chars().map(|c| if c.is_ascii_alphanumeric() || c == '-' || c == '_' { c } else { '_' }).take(24).collect();
                let mut name = format!("slot{}-{}.log", slot, clean);
                let mut n = 2;
                while entries.iter().any(|(e, _)| *e == name) {
                    name = format!("slot{}-{}-{}.log", slot, clean, n);
                    n += 1;
                }
                entries.push((name, p));
            }
            if entries.is_empty() {
                return None;
            }
            return Some(Dl::Zip { name: format!("{}-player-logs.zip", id), entries });
        }
        _ => return None,
    };
    let path = safe_file(root, &f.dir.join(format!("{}{}", id, suffix)))?;
    let size = std::fs::metadata(&path).ok()?.len();
    Some(Dl::File(FileDl { path, size, name: format!("{}{}", id, suffix), ctype }))
}

// ---------------------------------------------------------------- streaming zip of decompressed logs

fn crc_table() -> &'static [u32; 256] {
    static T: OnceLock<[u32; 256]> = OnceLock::new();
    T.get_or_init(|| {
        let mut t = [0u32; 256];
        for (i, e) in t.iter_mut().enumerate() {
            let mut c = i as u32;
            for _ in 0..8 {
                c = if c & 1 != 0 { 0xEDB88320 ^ (c >> 1) } else { c >> 1 };
            }
            *e = c;
        }
        t
    })
}

fn crc_update(mut c: u32, data: &[u8]) -> u32 {
    let t = crc_table();
    for &b in data {
        c = t[((c ^ b as u32) & 0xff) as usize] ^ (c >> 8);
    }
    c
}

struct Counted<'a> {
    w: &'a mut dyn Write,
    n: u64,
}

impl Write for Counted<'_> {
    fn write(&mut self, b: &[u8]) -> io::Result<usize> {
        self.w.write_all(b)?;
        self.n += b.len() as u64;
        if self.n > ZIP_LIMIT {
            return Err(io::Error::new(io::ErrorKind::Other, "zip too large"));
        }
        Ok(b.len())
    }
    fn flush(&mut self) -> io::Result<()> {
        self.w.flush()
    }
}

/// Writes a zip (stored entries, sizes and CRC in data descriptors, so nothing is held in memory) of the
/// decompressed logs. A file that cannot be read or decoded is stored as a short text note instead of failing the zip.
pub fn write_zip(entries: &[(String, PathBuf)], out: &mut dyn Write) -> io::Result<()> {
    let mut o = Counted { w: out, n: 0 };
    let mut central: Vec<u8> = Vec::new();
    let dos_time: u16 = 0;
    let dos_date: u16 = (1 << 5) | 1 | ((2000 - 1980) << 9);
    for (name, path) in entries {
        let off = o.n as u32;
        let nb = name.as_bytes();
        let mut h = Vec::with_capacity(30 + nb.len());
        h.extend_from_slice(&0x04034b50u32.to_le_bytes());
        h.extend_from_slice(&20u16.to_le_bytes());
        h.extend_from_slice(&0x0808u16.to_le_bytes()); // data descriptor + utf-8 names
        h.extend_from_slice(&0u16.to_le_bytes()); // stored
        h.extend_from_slice(&dos_time.to_le_bytes());
        h.extend_from_slice(&dos_date.to_le_bytes());
        h.extend_from_slice(&[0u8; 12]); // crc, sizes: in the descriptor
        h.extend_from_slice(&(nb.len() as u16).to_le_bytes());
        h.extend_from_slice(&0u16.to_le_bytes());
        h.extend_from_slice(nb);
        o.write_all(&h)?;
        let mut crc = 0xFFFF_FFFFu32;
        let mut size = 0u64;
        let mut buf = vec![0u8; 64 * 1024];
        let mut src: Box<dyn Read> = match File::open(path) {
            Ok(f) => Box::new(brotli::Decompressor::new(f, 64 * 1024)),
            Err(_) => Box::new(io::Cursor::new(b"(log file missing)\n".to_vec())),
        };
        loop {
            match src.read(&mut buf) {
                Ok(0) => break,
                Ok(n) => {
                    crc = crc_update(crc, &buf[..n]);
                    size += n as u64;
                    o.write_all(&buf[..n])?;
                }
                Err(_) => {
                    let note = b"\n(log file damaged, the rest is missing)\n";
                    crc = crc_update(crc, note);
                    size += note.len() as u64;
                    o.write_all(note)?;
                    break;
                }
            }
        }
        let crc = !crc;
        if size > u32::MAX as u64 {
            return Err(io::Error::new(io::ErrorKind::Other, "log too large for zip"));
        }
        let mut d = Vec::new();
        d.extend_from_slice(&0x08074b50u32.to_le_bytes());
        d.extend_from_slice(&crc.to_le_bytes());
        d.extend_from_slice(&(size as u32).to_le_bytes());
        d.extend_from_slice(&(size as u32).to_le_bytes());
        o.write_all(&d)?;
        central.extend_from_slice(&0x02014b50u32.to_le_bytes());
        central.extend_from_slice(&20u16.to_le_bytes());
        central.extend_from_slice(&20u16.to_le_bytes());
        central.extend_from_slice(&0x0808u16.to_le_bytes());
        central.extend_from_slice(&0u16.to_le_bytes());
        central.extend_from_slice(&dos_time.to_le_bytes());
        central.extend_from_slice(&dos_date.to_le_bytes());
        central.extend_from_slice(&crc.to_le_bytes());
        central.extend_from_slice(&(size as u32).to_le_bytes());
        central.extend_from_slice(&(size as u32).to_le_bytes());
        central.extend_from_slice(&(nb.len() as u16).to_le_bytes());
        central.extend_from_slice(&[0u8; 8]); // extra, comment, disk, internal attrs
        central.extend_from_slice(&0u32.to_le_bytes()); // external attrs
        central.extend_from_slice(&off.to_le_bytes());
        central.extend_from_slice(nb);
    }
    let cd_off = o.n as u32;
    o.write_all(&central)?;
    let mut e = Vec::new();
    e.extend_from_slice(&0x06054b50u32.to_le_bytes());
    e.extend_from_slice(&[0u8; 4]);
    e.extend_from_slice(&(entries.len() as u16).to_le_bytes());
    e.extend_from_slice(&(entries.len() as u16).to_le_bytes());
    e.extend_from_slice(&(central.len() as u32).to_le_bytes());
    e.extend_from_slice(&cd_off.to_le_bytes());
    e.extend_from_slice(&0u16.to_le_bytes());
    o.write_all(&e)?;
    o.flush()
}

#[cfg(test)]
mod tests {
    use super::*;

    fn tmp(tag: &str) -> PathBuf {
        let p = std::env::temp_dir().join(format!("t2r-replays-test-{}-{}", tag, std::process::id()));
        let _ = std::fs::remove_dir_all(&p);
        std::fs::create_dir_all(&p).unwrap();
        p
    }

    fn br(data: &[u8]) -> Vec<u8> {
        let mut out = Vec::new();
        {
            let mut w = brotli::CompressorWriter::new(&mut out, 4096, 5, 20);
            w.write_all(data).unwrap();
        }
        out
    }

    const NOW: i64 = 1_800_000_000;

    fn put(p: &Path, data: &[u8]) {
        std::fs::create_dir_all(p.parent().unwrap()).unwrap();
        std::fs::write(p, data).unwrap();
    }

    fn tree(tag: &str) -> PathBuf {
        let root = tmp(tag);
        let today = utc_date(NOW);
        let old = utc_date(NOW - 12 * 86400);
        let rp = root.join("replays");
        let m1 = json!({"sid": "0000abcd", "gen": "0000ef01", "map": "Hometown", "mode": "supply", "seed": 5, "dur_s": 754, "start_unix": NOW - 3600,
            "roster": {"0": {"name": "Alice", "team": 0}, "1": {"name": "Bob", "team": 1}},
            "marks": [[12.5, 1, 0, 1], [30, 2, 1, 0], [61, 3, 255, 1]], "box": "fra", "size_raw": 1000, "size_xz": 100,
            "logs": [{"slot": 0, "name": "Alice", "file": format!("{}/up1.log.br", today)}, {"slot": 1, "name": "Bob", "file": "up2"}], "kept": false});
        put(&rp.join(&today).join("0000abcd-0000ef01.json"), m1.to_string().as_bytes());
        put(&rp.join(&today).join("0000abcd-0000ef01.t2rr.xz"), b"recording-bytes");
        put(&rp.join(&today).join("0000abcd-0000ef01.daemon.txt.xz"), b"daemon-bytes");
        let m2 = json!({"sid": "0000abce", "gen": "00000001", "map": "Lakeside", "mode": "holdout", "dur_s": 100, "start_unix": NOW - 100,
            "roster": {"0": {"name": "Carol", "team": 0}}, "marks": [], "logs": []});
        put(&rp.join(&today).join("0000abce-00000001.json"), m2.to_string().as_bytes());
        let m3 = json!({"sid": "0000aaaa", "gen": "00000002", "map": "Old", "mode": "supply", "dur_s": 100, "start_unix": NOW - 12 * 86400,
            "roster": {"0": {"name": "Dave", "team": 0}}, "marks": [], "logs": []});
        put(&rp.join(&old).join("0000aaaa-00000002.json"), m3.to_string().as_bytes());
        let m4 = json!({"sid": "0000bbbb", "gen": "00000003", "map": "Kept Map", "mode": "supply", "dur_s": 100, "start_unix": NOW - 20 * 86400,
            "roster": {"0": {"name": "Erin", "team": 0}}, "marks": [], "logs": [], "kept": true});
        put(&rp.join("keep").join("0000bbbb-00000003.json"), m4.to_string().as_bytes());
        put(&root.join("matchlogs").join(&today).join("up1.log.br"), &br(b"line one\nline two\n"));
        put(&root.join("matchlogs").join(&today).join("up2.log.br"), &br(b"bob log\n"));
        root
    }

    #[test]
    fn map_index_names() {
        assert_eq!(map_label(&json!({"map": 5})), "Seraphite Camp");
        assert_eq!(map_label(&json!({"map": 12})), "Train Station");
        assert_eq!(map_label(&json!({"map": 31})), "map 31");
        assert_eq!(map_label(&json!({"map": "Hometown"})), "Hometown");
        assert_eq!(map_label(&json!({})), "");
    }

    #[test]
    fn id_patterns() {
        assert!(valid_id("0000abcd-0000ef01"));
        assert!(!valid_id("0000ABCD-0000ef01"));
        assert!(!valid_id("../../etc/passwd"));
        assert!(!valid_id("0000abcd-0000ef0"));
        assert!(!valid_id("0000abcd_0000ef01"));
        assert!(valid_date("20261201"));
        assert!(!valid_date("2026120"));
        assert!(!valid_date("2026120a"));
        assert_eq!(utc_date(0), "19700101");
        assert_eq!(date_days("20000301").unwrap() - date_days("20000229").unwrap(), 1);
    }

    #[test]
    fn list_window_search_and_pages() {
        let root = tree("list");
        let v = list(&root, "", 1, 50, NOW);
        let ids: Vec<&str> = v["matches"].as_array().unwrap().iter().map(|m| m["id"].as_str().unwrap()).collect();
        // newest first; the 12-day-old match is outside the window, the kept one stays
        assert_eq!(ids, vec!["0000abce-00000001", "0000abcd-0000ef01", "0000bbbb-00000003"]);
        assert_eq!(v["total"], 3);
        assert_eq!(list(&root, "alice", 1, 50, NOW)["total"], 1);
        assert_eq!(list(&root, "LAKESIDE", 1, 50, NOW)["total"], 1);
        assert_eq!(list(&root, "0000abcd", 1, 50, NOW)["total"], 1);
        assert_eq!(list(&root, "bob supply", 1, 50, NOW)["total"], 1);
        assert_eq!(list(&root, "dave", 1, 50, NOW)["total"], 0);
        assert_eq!(list(&root, "erin", 1, 50, NOW)["matches"][0]["kept"], true);
        let p2 = list(&root, "", 2, 2, NOW);
        assert_eq!(p2["pages"], 2);
        assert_eq!(p2["matches"].as_array().unwrap().len(), 1);
        let _ = std::fs::remove_dir_all(&root);
    }

    #[test]
    fn detail_marks_and_files() {
        let root = tree("detail");
        let d = detail(&root, "0000abcd-0000ef01");
        assert_eq!(d["ok"], true);
        assert_eq!(d["map"], "Hometown");
        assert_eq!(d["length"], "12:34");
        assert_eq!(d["roster"][1]["name"], "Bob");
        assert_eq!(d["marks"][0]["at"], "0:12");
        assert_eq!(d["marks"][0]["actor_name"], "Alice");
        assert_eq!(d["marks"][0]["victim_name"], "Bob");
        assert_eq!(d["marks"][1]["kind"], 2);
        assert!(d["marks"][2]["actor_name"].is_null());
        assert_eq!(d["files"]["rec"], 15);
        assert!(d["files"]["matchd"].is_null());
        assert_eq!(d["logs"][0]["present"], true);
        assert_eq!(d["logs"][1]["present"], true);
        assert_eq!(detail(&root, "0000bbbb-00000003")["kept"], true);
        assert_eq!(detail(&root, "ffffffff-ffffffff")["ok"], false);
        let _ = std::fs::remove_dir_all(&root);
    }

    #[test]
    fn traversal_is_rejected() {
        let root = tree("trav");
        for bad in ["../replays/x", "..", "0000abcd-0000ef01/../x", "0000abcd-0000ef01\\..\\x", "%2e%2e", "0000abcd-0000ef01.json"] {
            assert_eq!(detail(&root, bad)["ok"], false, "{}", bad);
            assert!(download(&root, bad, "rec").is_none(), "{}", bad);
        }
        assert!(download(&root, "0000abcd-0000ef01", "../x").is_none());
        // a match json whose log entry points outside: not resolved
        let today = utc_date(NOW);
        let evil = json!({"map": "x", "logs": [{"slot": 0, "name": "x", "file": "../../../etc/passwd"}, {"slot": 1, "name": "y", "file": "..\\..\\x"}]});
        put(&root.join("replays").join(&today).join("00000001-00000001.json"), evil.to_string().as_bytes());
        assert!(download(&root, "00000001-00000001", "logs").is_none());
        assert!(log_path(&root, "../up1").is_none());
        assert!(log_path(&root, "a/b/../../up1").is_none());
        let _ = std::fs::remove_dir_all(&root);
    }

    #[test]
    fn file_download_paths() {
        let root = tree("dl");
        match download(&root, "0000abcd-0000ef01", "rec") {
            Some(Dl::File(f)) => {
                assert_eq!(f.size, 15);
                assert_eq!(f.name, "0000abcd-0000ef01.t2rr.xz");
            }
            _ => panic!("rec"),
        }
        assert!(download(&root, "0000abcd-0000ef01", "daemon").is_some());
        assert!(download(&root, "0000abcd-0000ef01", "matchd").is_none());
        let _ = std::fs::remove_dir_all(&root);
    }

    // minimal zip reader for the test: walks the central directory (the way real unzip tools read it)
    fn read_zip(z: &[u8]) -> Vec<(String, Vec<u8>, u32)> {
        let u16at = |i: usize| u16::from_le_bytes([z[i], z[i + 1]]) as usize;
        let u32at = |i: usize| u32::from_le_bytes([z[i], z[i + 1], z[i + 2], z[i + 3]]);
        let eocd = z.len() - 22;
        assert_eq!(u32at(eocd), 0x06054b50);
        let n = u16at(eocd + 10);
        let mut p = u32at(eocd + 16) as usize;
        let mut out = Vec::new();
        for _ in 0..n {
            assert_eq!(u32at(p), 0x02014b50);
            let crc = u32at(p + 16);
            let size = u32at(p + 24) as usize;
            let nl = u16at(p + 28);
            let off = u32at(p + 42) as usize;
            let name = String::from_utf8(z[p + 46..p + 46 + nl].to_vec()).unwrap();
            assert_eq!(u32at(off), 0x04034b50);
            let lnl = u16at(off + 26);
            let start = off + 30 + lnl;
            out.push((name, z[start..start + size].to_vec(), crc));
            p += 46 + nl;
        }
        out
    }

    #[test]
    fn zip_of_decompressed_logs() {
        let root = tree("zip");
        let Some(Dl::Zip { name, entries }) = download(&root, "0000abcd-0000ef01", "logs") else { panic!("zip") };
        assert_eq!(name, "0000abcd-0000ef01-player-logs.zip");
        let mut buf: Vec<u8> = Vec::new();
        write_zip(&entries, &mut buf).unwrap();
        let files = read_zip(&buf);
        assert_eq!(files.len(), 2);
        assert_eq!(files[0].0, "slot0-Alice.log");
        assert_eq!(files[0].1, b"line one\nline two\n");
        assert_eq!(files[1].1, b"bob log\n");
        assert_eq!(files[1].2, !crc_update(0xFFFF_FFFF, b"bob log\n"));
        // known CRC-32 check value
        assert_eq!(!crc_update(0xFFFF_FFFF, b"123456789"), 0xCBF43926);
        let _ = std::fs::remove_dir_all(&root);
    }
}
