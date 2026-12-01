// Player wiki: pages stored as one JSON file next to the news file (<db dir>/wiki.json by default).
// Readers: GET /api/wiki answers only while the file's "public" flag is on (pages marked hidden are left out).
// Admins (web-admins.txt): GET /api/admin/wiki sees everything, POST /api/admin/wiki saves / deletes pages and
// flips "public". Every write is validated here, backed up to wiki-backups/ and written atomically.
// Languages: "langs" = [{code, name, ui: {key: text}}]; a page's translations live in page.tr[code]
// = {title, lead, infobox: {title, caption, bands: [{name, rows: [{k, v}]}]}, sections: [{h, text}], updated, base}.
// Translated sections / bands / rows line up with the English ones by position; an empty field shows the English text.
// "base" = the English page's "updated" when the translation was saved (newer English = the translation is behind).
// Translators (wiki-translators.txt: "<steam id> <lang> [<lang>...]") may only write translations and the
// language's own name / UI words for their languages.
use crate::news::{pretty, Fail};
use crate::util::{local, now};
use serde_json::{json, Map, Value};
use std::fs;
use std::io::{self, Write};
use std::path::{Path, PathBuf};
use std::sync::Mutex;

const KEEP_BACKUPS: usize = 50;
const MAX_PAGES: usize = 500;
const MAX_FILE: usize = 16_000_000;
const MAX_LANGS: usize = 20;
const MAX_UI: usize = 80;
const MAX_BANDS: usize = 6;
const MAX_ROWS: usize = 24;
const MAX_SECTIONS: usize = 40;
const MAX_CATS: usize = 10;

/// Who is writing: a web admin (everything) or a translator (translations of these languages only).
pub enum Role<'a> {
    Admin,
    Translator(&'a [String]),
}

impl Role<'_> {
    fn may_translate(&self, lang: &str) -> bool {
        match self {
            Role::Admin => true,
            Role::Translator(l) => l.iter().any(|x| x == lang),
        }
    }
}

pub struct Wiki {
    path: PathBuf,
    write: Mutex<()>,
}

fn invalid<T>(s: String) -> Result<T, Fail> {
    Err(Fail::Invalid(s))
}

impl Wiki {
    pub fn new(path: PathBuf) -> Wiki {
        Wiki { path, write: Mutex::new(()) }
    }

    /// The whole file: {"public": bool, "pages": [...]}. A missing file = an empty, hidden wiki.
    fn load(&self) -> Result<Map<String, Value>, Fail> {
        let raw = match fs::read(&self.path) {
            Ok(b) => b,
            Err(e) if e.kind() == io::ErrorKind::NotFound => return Ok(empty()),
            Err(_) => return Err(Fail::Io("OSError")),
        };
        match serde_json::from_slice::<Value>(&raw) {
            Ok(Value::Object(mut m)) => {
                if !matches!(m.get("pages"), Some(Value::Array(_))) {
                    m.insert("pages".into(), json!([]));
                }
                let p = m.get("public").and_then(Value::as_bool).unwrap_or(false);
                m.insert("public".into(), Value::Bool(p));
                if !matches!(m.get("langs"), Some(Value::Array(_))) {
                    m.insert("langs".into(), json!([]));
                }
                Ok(m)
            }
            _ => Err(Fail::Corrupt),
        }
    }

    /// Public view: None while the wiki is not public (or the file is unreadable).
    pub fn public(&self) -> Option<Value> {
        let m = self.load().ok()?;
        if !m.get("public").and_then(Value::as_bool).unwrap_or(false) {
            return None;
        }
        let pages: Vec<Value> = pages(&m).iter().filter(|p| !p.get("hidden").and_then(Value::as_bool).unwrap_or(false)).cloned().collect();
        Some(json!({"public": true, "langs": m.get("langs").cloned().unwrap_or(json!([])), "pages": pages}))
    }

    pub fn admin(&self) -> Result<Value, Fail> {
        Ok(Value::Object(self.load()?))
    }

    /// action: "save" {page, old?} | "delete" {slug} | "public" {value} | "lang" {lang: {code, name, ui}} |
    /// "lang_delete" {code} | "translate" {slug, lang, tr (null = remove)}. Returns the log line.
    /// A translator may only use "translate" and "lang" for its own languages.
    pub fn apply(&self, body: &Map<String, Value>, role: &Role) -> Result<String, Fail> {
        let _g = self.write.lock().unwrap_or_else(|e| e.into_inner());
        let mut m = self.load()?;
        let mut list = pages(&m).to_vec();
        let action = body.get("action").and_then(Value::as_str).unwrap_or("");
        if matches!(role, Role::Translator(_)) && action != "translate" && action != "lang" {
            return invalid("translators can only save translations".into());
        }
        let line = match action {
            "translate" => {
                let slug = body.get("slug").and_then(Value::as_str).unwrap_or("");
                let lang = body.get("lang").and_then(Value::as_str).unwrap_or("");
                if !role.may_translate(lang) {
                    return invalid(format!("you cannot write {} translations", lang));
                }
                if !langs(&m).iter().any(|l| l.get("code").and_then(Value::as_str) == Some(lang)) {
                    return invalid("add the language first".into());
                }
                let i = match list.iter().position(|p| p.get("slug").and_then(Value::as_str) == Some(slug)) {
                    Some(i) => i,
                    None => return invalid("no such page".into()),
                };
                let page = list[i].as_object_mut().ok_or(Fail::Corrupt)?;
                let base = page.get("updated").cloned().unwrap_or(json!(0));
                let mut tr = match page.get("tr") {
                    Some(Value::Object(t)) => t.clone(),
                    _ => Map::new(),
                };
                let line = match body.get("tr") {
                    None | Some(Value::Null) => {
                        if tr.remove(lang).is_none() {
                            return invalid("this page has no such translation".into());
                        }
                        format!("wiki: page {} translation {} removed", slug, lang)
                    }
                    Some(v) => {
                        let mut t = clean_tr(v)?;
                        t.insert("updated".into(), json!(now() as i64));
                        t.insert("base".into(), base);
                        tr.insert(lang.to_string(), Value::Object(t));
                        format!("wiki: page {} translation {} saved", slug, lang)
                    }
                };
                page.insert("tr".into(), Value::Object(tr));
                line
            }
            "lang" => {
                let l = clean_lang(body.get("lang").unwrap_or(&Value::Null))?;
                let code = l["code"].as_str().unwrap_or("").to_string();
                if !role.may_translate(&code) {
                    return invalid(format!("you cannot change the {} language", code));
                }
                let mut ls = langs(&m).to_vec();
                match ls.iter().position(|x| x.get("code").and_then(Value::as_str) == Some(code.as_str())) {
                    Some(i) => ls[i] = Value::Object(l),
                    None => {
                        if ls.len() >= MAX_LANGS {
                            return invalid(format!("at most {} languages", MAX_LANGS));
                        }
                        ls.push(Value::Object(l))
                    }
                }
                m.insert("langs".into(), Value::Array(ls));
                format!("wiki: language {} saved", code)
            }
            "lang_delete" => {
                let code = body.get("code").and_then(Value::as_str).unwrap_or("").to_string();
                let mut ls = langs(&m).to_vec();
                let n = ls.len();
                ls.retain(|x| x.get("code").and_then(Value::as_str) != Some(code.as_str()));
                if ls.len() == n {
                    return invalid("no such language".into());
                }
                m.insert("langs".into(), Value::Array(ls));
                // the translations stay in the pages (a re-added language gets them back); the backups have them too
                format!("wiki: language {} removed", code)
            }
            "save" => {
                let mut page = clean_page(body.get("page").unwrap_or(&Value::Null))?;
                let slug = page["slug"].as_str().unwrap_or("").to_string();
                let old = match body.get("old") {
                    Some(Value::String(s)) if !s.is_empty() => s.clone(),
                    _ => slug.clone(),
                };
                page.insert("updated".into(), json!(now() as i64));
                // translations are written only through "translate": keep the stored ones (also across a new address)
                let keep_tr = list.iter().find(|p| p.get("slug").and_then(Value::as_str) == Some(old.as_str())).and_then(|p| p.get("tr")).cloned();
                if let Some(t) = keep_tr {
                    page.insert("tr".into(), t);
                }
                let at_old = list.iter().position(|p| p.get("slug").and_then(Value::as_str) == Some(old.as_str()));
                let at_new = list.iter().position(|p| p.get("slug").and_then(Value::as_str) == Some(slug.as_str()));
                if at_new.is_some() && at_new != at_old {
                    return invalid(format!("a page with the address \"{}\" already exists", slug));
                }
                match at_old {
                    Some(i) => list[i] = Value::Object(page),
                    None => {
                        if list.len() >= MAX_PAGES {
                            return invalid(format!("the wiki is full ({} pages)", MAX_PAGES));
                        }
                        list.push(Value::Object(page))
                    }
                }
                if old != slug {
                    format!("wiki: page {} saved (was {})", slug, old)
                } else {
                    format!("wiki: page {} saved", slug)
                }
            }
            "delete" => {
                let slug = body.get("slug").and_then(Value::as_str).unwrap_or("");
                let n = list.len();
                list.retain(|p| p.get("slug").and_then(Value::as_str) != Some(slug));
                if list.len() == n {
                    return invalid("no such page".into());
                }
                format!("wiki: page {} deleted", slug)
            }
            "public" => {
                let v = match body.get("value") {
                    Some(Value::Bool(b)) => *b,
                    _ => return invalid("value must be true or false".into()),
                };
                m.insert("public".into(), Value::Bool(v));
                format!("wiki: public = {}", v)
            }
            _ => return invalid("unknown action".into()),
        };
        m.insert("pages".into(), Value::Array(list));
        let data = pretty(&m).map_err(|_| Fail::Io("OSError"))?;
        if data.len() > MAX_FILE {
            return invalid("the wiki file would be too large".into());
        }
        backup(&self.path).map_err(|_| Fail::Io("OSError"))?;
        atomic(&self.path, &data).map_err(|_| Fail::Io("OSError"))?;
        Ok(line)
    }
}

fn empty() -> Map<String, Value> {
    let mut m = Map::new();
    m.insert("public".into(), Value::Bool(false));
    m.insert("langs".into(), json!([]));
    m.insert("pages".into(), json!([]));
    m
}

fn pages(m: &Map<String, Value>) -> &[Value] {
    match m.get("pages") {
        Some(Value::Array(a)) => a,
        _ => &[],
    }
}

fn langs(m: &Map<String, Value>) -> &[Value] {
    match m.get("langs") {
        Some(Value::Array(a)) => a,
        _ => &[],
    }
}

/// Language codes: "pl", "pt-br", "zh-hans" (lower case; "en" is the base text, never a translation).
pub fn lang_ok(s: &str) -> bool {
    let mut it = s.splitn(2, '-');
    let a = it.next().unwrap_or("");
    let b = it.next();
    s != "en"
        && (2..=3).contains(&a.len())
        && a.bytes().all(|c| c.is_ascii_lowercase())
        && b.map_or(true, |b| (2..=4).contains(&b.len()) && b.bytes().all(|c| c.is_ascii_lowercase() || c.is_ascii_digit()))
}

fn clean_lang(v: &Value) -> Result<Map<String, Value>, Fail> {
    let l = match v {
        Value::Object(m) => m,
        _ => return invalid("language must be an object".into()),
    };
    let code = s(l.get("code"), "language code", 8)?.to_lowercase();
    if !lang_ok(&code) {
        return invalid("language code: like pl, de, pt-br (not en)".into());
    }
    let name = s(l.get("name"), "language name", 40)?;
    if name.is_empty() {
        return invalid("the language needs a name (in that language, like Polski)".into());
    }
    let mut ui = Map::new();
    match l.get("ui") {
        None | Some(Value::Null) => {}
        Some(Value::Object(u)) => {
            if u.len() > MAX_UI {
                return invalid(format!("at most {} interface words", MAX_UI));
            }
            for (k, x) in u {
                if k.is_empty() || k.chars().count() > 60 || k.chars().any(char::is_control) {
                    return invalid("bad interface word key".into());
                }
                let t = s(Some(x), &format!("interface word {}", k), 200)?;
                if !t.is_empty() {
                    ui.insert(k.clone(), json!(t));
                }
            }
        }
        _ => return invalid("ui must be an object".into()),
    }
    let mut out = Map::new();
    out.insert("code".into(), json!(code));
    out.insert("name".into(), json!(name));
    out.insert("ui".into(), Value::Object(ui));
    Ok(out)
}

/// A translation: only text. Pictures, gold bars, address, groups and flags come from the English page.
fn clean_tr(v: &Value) -> Result<Map<String, Value>, Fail> {
    let p = match v {
        Value::Object(m) => m,
        _ => return invalid("translation must be an object".into()),
    };
    let mut out = Map::new();
    out.insert("title".into(), json!(s(p.get("title"), "title", 80)?));
    out.insert("lead".into(), json!(s(p.get("lead"), "intro", 4000)?));
    let ib = match p.get("infobox") {
        None | Some(Value::Null) => Value::Null,
        Some(Value::Object(b)) => {
            let mut bands = Vec::new();
            for (i, x) in arr(b.get("bands"), "infobox bands", MAX_BANDS)?.iter().enumerate() {
                let mut rows = Vec::new();
                for (j, r) in arr(x.get("rows"), "infobox rows", MAX_ROWS)?.iter().enumerate() {
                    let w = format!("infobox band {} row {}", i + 1, j + 1);
                    rows.push(json!({"k": s(r.get("k"), &format!("{} label", w), 40)?, "v": s(r.get("v"), &format!("{} value", w), 300)?}));
                }
                bands.push(json!({"name": s(x.get("name"), "infobox band name", 40)?, "rows": rows}));
            }
            json!({"title": s(b.get("title"), "infobox title", 80)?, "caption": s(b.get("caption"), "infobox caption", 200)?, "bands": bands})
        }
        _ => return invalid("infobox must be an object".into()),
    };
    out.insert("infobox".into(), ib);
    let mut secs = Vec::new();
    for (i, x) in arr(p.get("sections"), "sections", MAX_SECTIONS)?.iter().enumerate() {
        let what = format!("section {}", i + 1);
        secs.push(json!({"h": s(x.get("h"), &format!("{} heading", what), 80)?, "text": s(x.get("text"), &format!("{} text", what), 20_000)?}));
    }
    out.insert("sections".into(), Value::Array(secs));
    Ok(out)
}

fn s(v: Option<&Value>, what: &str, max: usize) -> Result<String, Fail> {
    let t = match v {
        None | Some(Value::Null) => "",
        Some(Value::String(s)) => s.as_str(),
        _ => return invalid(format!("{} must be text", what)),
    };
    let t = t.trim();
    if t.chars().count() > max {
        return invalid(format!("{} is longer than {} characters", what, max));
    }
    if t.chars().any(|c| c.is_control() && c != '\n' && c != '\t') {
        return invalid(format!("{} has control characters", what));
    }
    Ok(t.replace("\r\n", "\n"))
}

fn arr<'a>(v: Option<&'a Value>, what: &str, max: usize) -> Result<&'a [Value], Fail> {
    match v {
        None | Some(Value::Null) => Ok(&[]),
        Some(Value::Array(a)) if a.len() <= max => Ok(a),
        Some(Value::Array(_)) => invalid(format!("{}: at most {}", what, max)),
        _ => invalid(format!("{} must be a list", what)),
    }
}

pub fn slug_ok(s: &str) -> bool {
    !s.is_empty() && s.len() <= 60 && s.bytes().all(|b| b.is_ascii_lowercase() || b.is_ascii_digit() || b == b'-')
}

/// Images are site files only: assets/... with plain characters, no "..".
pub fn image_ok(p: &str) -> bool {
    p.is_empty()
        || (p.starts_with("assets/") && p.len() <= 200 && !p.contains("..") && p.bytes().all(|b| b.is_ascii_alphanumeric() || b"/_-.".contains(&b)))
}

fn clean_page(v: &Value) -> Result<Map<String, Value>, Fail> {
    let p = match v {
        Value::Object(m) => m,
        _ => return invalid("page must be an object".into()),
    };
    let slug = s(p.get("slug"), "address", 60)?;
    if !slug_ok(&slug) {
        return invalid("address: 1-60 characters, a-z, 0-9 and -".into());
    }
    let title = s(p.get("title"), "title", 80)?;
    if title.is_empty() {
        return invalid("the page needs a title".into());
    }
    let mut out = Map::new();
    out.insert("slug".into(), json!(slug));
    out.insert("title".into(), json!(title));
    out.insert("category".into(), json!(s(p.get("category"), "category", 40)?));
    out.insert("preset".into(), json!(s(p.get("preset"), "preset", 20)?));
    out.insert("lead".into(), json!(s(p.get("lead"), "intro", 4000)?));
    out.insert("infobox".into(), clean_infobox(p.get("infobox"))?);
    let mut secs = Vec::new();
    for (i, x) in arr(p.get("sections"), "sections", MAX_SECTIONS)?.iter().enumerate() {
        let what = format!("section {}", i + 1);
        secs.push(json!({"h": s(x.get("h"), &format!("{} heading", what), 80)?, "text": s(x.get("text"), &format!("{} text", what), 20_000)?}));
    }
    out.insert("sections".into(), Value::Array(secs));
    let mut cats = Vec::new();
    for x in arr(p.get("cats"), "categories", MAX_CATS)? {
        let c = s(Some(x), "category", 40)?;
        if !c.is_empty() {
            cats.push(json!(c));
        }
    }
    out.insert("cats".into(), Value::Array(cats));
    out.insert("hidden".into(), Value::Bool(p.get("hidden").and_then(Value::as_bool).unwrap_or(false)));
    out.insert("home".into(), Value::Bool(p.get("home").and_then(Value::as_bool).unwrap_or(false)));
    Ok(out)
}

fn clean_infobox(v: Option<&Value>) -> Result<Value, Fail> {
    let b = match v {
        None | Some(Value::Null) => return Ok(Value::Null),
        Some(Value::Object(m)) => m,
        _ => return invalid("infobox must be an object".into()),
    };
    let image = s(b.get("image"), "infobox picture", 200)?;
    if !image_ok(&image) {
        return invalid("infobox picture must be a file under assets/".into());
    }
    let mut bands = Vec::new();
    for (i, x) in arr(b.get("bands"), "infobox bands", MAX_BANDS)?.iter().enumerate() {
        let mut rows = Vec::new();
        for (j, r) in arr(x.get("rows"), "infobox rows", MAX_ROWS)?.iter().enumerate() {
            let w = format!("infobox band {} row {}", i + 1, j + 1);
            rows.push(json!({"k": s(r.get("k"), &format!("{} label", w), 40)?, "v": s(r.get("v"), &format!("{} value", w), 300)?}));
        }
        bands.push(json!({"name": s(x.get("name"), "infobox band name", 40)?, "rows": rows}));
    }
    Ok(json!({
        "title": s(b.get("title"), "infobox title", 80)?,
        "image": image,
        "caption": s(b.get("caption"), "infobox caption", 200)?,
        "gold": b.get("gold").and_then(Value::as_bool).unwrap_or(false),
        "bands": bands,
    }))
}

fn atomic(path: &Path, data: &[u8]) -> io::Result<()> {
    let tmp = PathBuf::from(format!("{}.tmp.{}", path.display(), std::process::id()));
    let res = (|| {
        let mut f = fs::File::create(&tmp)?;
        f.write_all(data)?;
        f.flush()?;
        f.sync_all()?;
        fs::rename(&tmp, path)
    })();
    if res.is_err() {
        let _ = fs::remove_file(&tmp);
    }
    res
}

fn backup(path: &Path) -> io::Result<()> {
    if !path.is_file() {
        return Ok(());
    }
    let d = path.parent().map(Path::to_path_buf).unwrap_or_default().join("wiki-backups");
    fs::create_dir_all(&d)?;
    let t = now();
    let l = local(t.floor() as i64);
    let ms = ((t - t.floor()) * 1000.0) as u32;
    let name = format!("wiki-{:04}{:02}{:02}-{:02}{:02}{:02}-{:03}.json", l.year, l.mon, l.day, l.hour, l.min, l.sec, ms.min(999));
    fs::copy(path, d.join(name))?;
    let mut old: Vec<String> = fs::read_dir(&d)?
        .filter_map(|e| e.ok())
        .filter_map(|e| e.file_name().into_string().ok())
        .filter(|f| f.starts_with("wiki-") && f.ends_with(".json"))
        .collect();
    old.sort();
    if old.len() > KEEP_BACKUPS {
        for f in &old[..old.len() - KEEP_BACKUPS] {
            let _ = fs::remove_file(d.join(f));
        }
    }
    Ok(())
}

/// Every picture under site/assets/wiki (one level of sub folders), for the editor's picker: "assets/wiki/...".
pub fn assets(site: &Path) -> Vec<String> {
    let root = site.join("assets").join("wiki");
    let mut out = Vec::new();
    let mut walk = |dir: &Path, pre: &str| {
        if let Ok(rd) = fs::read_dir(dir) {
            for e in rd.filter_map(|e| e.ok()) {
                let name = match e.file_name().into_string() {
                    Ok(n) => n,
                    Err(_) => continue,
                };
                if name.starts_with('.') || name.starts_with('_') {
                    continue;
                }
                let low = name.to_lowercase();
                let is_img = [".png", ".jpg", ".jpeg", ".webp", ".gif"].iter().any(|x| low.ends_with(x));
                if is_img && e.path().is_file() {
                    out.push(format!("assets/wiki/{}{}", pre, name));
                } else if pre.is_empty() && e.path().is_dir() {
                    if let Ok(rd2) = fs::read_dir(e.path()) {
                        for e2 in rd2.filter_map(|e| e.ok()) {
                            if let Ok(n2) = e2.file_name().into_string() {
                                let l2 = n2.to_lowercase();
                                if !n2.starts_with('.') && [".png", ".jpg", ".jpeg", ".webp", ".gif"].iter().any(|x| l2.ends_with(x)) {
                                    out.push(format!("assets/wiki/{}/{}", name, n2));
                                }
                            }
                        }
                    }
                }
            }
        }
    };
    walk(&root, "");
    out.retain(|p| image_ok(p));
    out.sort();
    out
}
