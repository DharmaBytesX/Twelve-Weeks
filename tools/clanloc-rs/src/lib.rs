//! The clan journal in every game language. The clan code writes English (and its own Polish); this crate takes a finished English text, finds the template each
//! of its sentences came from (data/en.txt, made by tools/loc/clan_units.py from the clan code's tables) and puts the language's translation of that template in
//! its place, with the names, numbers and phrases of the sentence. Nothing translated is stored: the caller translates a reply just before it goes out.
//! A text with a sentence that is not known, or not translated yet, comes back as None and the caller keeps the English.
//!
//! Translations (data/<code>.txt, one line per line of en.txt, written by tools/loc/translate.py) use the same {slots} and may switch on a survivor's gender:
//! {A?masculine|feminine}. A phrase stands in a sentence in its base form; the translations are worded for that.
use std::collections::HashMap;
use std::sync::OnceLock;

const EN: &str = include_str!("../data/en.txt");
const ALIAS: &str = include_str!("../data/alias.txt");
const NAMES: &str = include_str!("../data/names.txt");
const MAX_DEPTH: u32 = 7;

include!("langs.rs");

#[derive(Debug, Clone, PartialEq)]
enum Tok {
    Lit(String),              // lower case (ASCII)
    Var(String),              // {slot}
    Sw(char, String, String), // {A?masculine|feminine}
}

struct Unit {
    toks: Vec<Tok>,
    line: usize, // of en.txt
    lits: usize, // literal characters: the more, the better the match
    phrase: bool,
}

struct Book {
    units: Vec<Unit>,
    by_word: HashMap<String, Vec<u32>>, // the rarest literal word of a unit -> units
    bare: Vec<u32>,                     // units without a literal word
    exact: HashMap<String, u32>,        // phrases without slots, lower case
    vocab: HashMap<String, u32>,        // lower-case words of the templates
    names: HashMap<String, char>,       // lower-case name -> gender
}

fn lower(s: &str) -> String {
    s.to_ascii_lowercase()
}

fn parse(s: &str, fold: bool) -> Vec<Tok> {
    let p = |x: &str| if fold { lower(x) } else { x.to_string() };
    let mut out = Vec::new();
    let mut lit = String::new();
    let mut rest = s;
    while let Some(i) = rest.find('{') {
        let Some(j) = rest[i..].find('}') else { break };
        lit.push_str(&rest[..i]);
        if !lit.is_empty() {
            out.push(Tok::Lit(p(&lit)));
            lit.clear();
        }
        let key = &rest[i + 1..i + j];
        let sw = key.split_once('?').and_then(|(l, v)| v.split_once('|').map(|(m, f)| (l, m, f)));
        match sw {
            Some((l, m, f)) if l.len() == 1 => out.push(Tok::Sw(l.chars().next().unwrap_or('A'), p(m), p(f))),
            _ => out.push(Tok::Var(key.to_string())),
        }
        rest = &rest[i + j + 1..];
    }
    lit.push_str(rest);
    if !lit.is_empty() {
        out.push(Tok::Lit(p(&lit)));
    }
    out
}

fn words(s: &str) -> impl Iterator<Item = &str> {
    let edge = |c: char| c == '\u{27}' || c == '.';
    s.split(move |c: char| !(c.is_alphanumeric() || edge(c))).map(move |w| w.trim_matches(edge)).filter(|w| !w.is_empty())
}

/// the literal words of a unit that stand whole (a word glued to a slot, "{A}'s", is not one)
fn whole_words(toks: &[Tok]) -> Vec<&str> {
    let mut out = Vec::new();
    for (i, t) in toks.iter().enumerate() {
        if let Tok::Lit(l) = t {
            let mut s: &str = l;
            if i > 0 {
                s = s.find(' ').map_or("", |k| &s[k..]);
            }
            if i + 1 < toks.len() {
                s = s.rfind(' ').map_or("", |k| &s[..k]);
            }
            out.extend(words(s));
        }
    }
    out
}

fn book() -> &'static Book {
    static B: OnceLock<Book> = OnceLock::new();
    B.get_or_init(|| {
        let mut units = Vec::new();
        let mut push = |line: usize, phrase: bool, text: &str| {
            let t = if phrase { text } else { text.trim_end_matches('.') };
            let toks = parse(t, true);
            let lits = toks.iter().map(|t| if let Tok::Lit(l) = t { l.len() } else { 0 }).sum();
            units.push(Unit { toks, line, lits, phrase });
        };
        let lines: Vec<&str> = EN.lines().collect();
        for (i, l) in lines.iter().enumerate() {
            let (k, t) = l.split_once('\t').unwrap_or(("U", l));
            push(i, k == "P", t);
        }
        for l in ALIAS.lines() {
            if let Some((n, t)) = l.split_once('\t') {
                if let Ok(n) = n.parse::<usize>() {
                    push(n - 1, lines[n - 1].starts_with('P'), t);
                }
            }
        }
        let mut vocab: HashMap<String, u32> = HashMap::new();
        for u in &units {
            for w in whole_words(&u.toks) {
                *vocab.entry(w.to_string()).or_insert(0) += 1;
            }
        }
        let mut by_word: HashMap<String, Vec<u32>> = HashMap::new();
        let (mut bare, mut exact, mut bare_exact) = (Vec::new(), HashMap::new(), Vec::new());
        for (i, u) in units.iter().enumerate() {
            if u.phrase && u.toks.len() == 1 {
                if let Tok::Lit(l) = &u.toks[0] {
                    exact.entry(l.clone()).or_insert(i as u32);
                    bare_exact.push((no_article(l).to_string(), i as u32));
                    continue;
                }
            }
            match whole_words(&u.toks).into_iter().min_by_key(|w| vocab[*w]) {
                Some(w) => by_word.entry(w.to_string()).or_default().push(i as u32),
                None => bare.push(i as u32),
            }
        }
        for (l, i) in bare_exact {
            exact.entry(l).or_insert(i);
        }
        let names = NAMES.lines().filter_map(|l| l.split_once('\t')).map(|(n, g)| (lower(n), g.chars().next().unwrap_or('n'))).collect();
        Book { units, by_word, bare, exact, vocab, names }
    })
}

/// the translations of a language by line of en.txt ("" = none); "en" = the English itself (coverage checks)
fn table(code: &str) -> Option<&'static [&'static str]> {
    type Cells = HashMap<&'static str, OnceLock<Vec<&'static str>>>;
    static T: OnceLock<Cells> = OnceLock::new();
    let t = T.get_or_init(|| LANGS.iter().map(|x| x.0).chain(["en"]).map(|c| (c, OnceLock::new())).collect());
    let v = t.get(code)?.get_or_init(|| {
        if code == "en" {
            return EN.lines().map(|l| l.split_once('\t').map_or(l, |x| x.1)).collect();
        }
        LANGS.iter().find(|x| x.0 == code).map(|x| x.1.lines().collect()).unwrap_or_default()
    });
    if v.is_empty() {
        None
    } else {
        Some(v)
    }
}

/// whether the journal exists in this language (English and the clan code's own Polish are not translated here)
pub fn has(code: &str) -> bool {
    LANGS.iter().any(|x| x.0 == code && !x.1.is_empty())
}

/// "pt-br" / "zh_hans" ... -> the code of the language as it is written here
pub fn code(lang: &str) -> Option<&'static str> {
    let l = lang.trim().replace('_', "-");
    LANGS.iter().map(|x| x.0).find(|c| c.eq_ignore_ascii_case(&l))
}

#[derive(Clone, Default)]
struct Caps {
    v: Vec<(String, String)>, // slot -> the text of it
    g: Vec<(char, char)>,     // person letter -> gender
}

impl Caps {
    fn get(&self, k: &str) -> Option<&str> {
        self.v.iter().find(|x| x.0 == k).map(|x| x.1.as_str())
    }
    fn gender(&self, l: char) -> char {
        if let Some(x) = self.g.iter().find(|x| x.0 == l) {
            return x.1;
        }
        let n = self.get(&l.to_string()).map(lower).unwrap_or_default();
        book().names.get(&n).copied().unwrap_or('n')
    }
}

const PRON: [(&str, [&str; 3]); 9] = [
    ("he", ["he", "she", "they"]),
    ("him", ["him", "her", "them"]),
    ("his", ["his", "her", "their"]),
    ("hes", ["he's", "she's", "they're"]),
    ("himself", ["himself", "herself", "themself"]),
    ("has", ["has", "has", "have"]),
    ("was", ["was", "was", "were"]),
    ("is", ["is", "is", "are"]),
    ("title", ["brother", "sister", "friend"]),
];

/// "A_he" -> the person's letter and the three forms
fn pron(key: &str) -> Option<(char, &'static [&'static str; 3])> {
    let (l, k) = key.split_once('_')?;
    let c = l.chars().next()?;
    if l.len() != 1 || !c.is_ascii_uppercase() {
        return None;
    }
    let k = lower(k);
    PRON.iter().find(|p| p.0 == k).map(|p| (c, &p.1))
}

fn is_person(key: &str) -> bool {
    matches!(key, "A" | "B" | "C" | "D" | "AW" | "name" | "who")
}

const NUM: [&str; 11] = ["no", "one", "two", "three", "four", "five", "six", "seven", "eight", "nine", "ten"];

fn number(s: &str) -> Option<String> {
    let t = s.trim_start_matches('-');
    if !t.is_empty() && t.len() < 12 && t.bytes().all(|b| b.is_ascii_digit() || b == b'-' || b == b':') {
        return Some(s.to_string());
    }
    let l = lower(s);
    NUM.iter().position(|n| *n == l).map(|i| i.to_string())
}

/// a survivor's name: one of the name lists, or 1-3 capitalised words that no template uses as ordinary words
fn person_ok(s: &str) -> bool {
    if s.is_empty() || s.len() > 40 || s.starts_with(' ') || s.ends_with(' ') {
        return false;
    }
    let l = lower(s);
    if book().names.contains_key(&l) || l == "someone" {
        return true;
    }
    let word = |w: &str| {
        w.chars().next().is_some_and(|c| c.is_uppercase() || c.is_numeric())
            && w.chars().all(|c| c.is_alphanumeric() || matches!(c, '-' | '\u{27}' | '_' | '.'))
            && !lower(w).ends_with("\u{27}s")
            && !book().vocab.contains_key(lower(w).trim_matches('.'))
    };
    s.split(' ').count() <= 3 && s.split(' ').all(word)
}

fn split_list(s: &str) -> Option<Vec<&str>> {
    let (head, last) = match s.rfind(" and ").or_else(|| s.rfind(" AND ")) {
        Some(i) => (&s[..i], Some(&s[i + 5..])),
        None => (s, None),
    };
    let mut v: Vec<&str> = head.split(", ").collect();
    v.extend(last);
    if v.len() > 1 && v.iter().all(|x| !x.is_empty()) {
        Some(v)
    } else {
        None
    }
}

fn no_article(l: &str) -> &str {
    ["a ", "an ", "the "].iter().find_map(|a| l.strip_prefix(a)).unwrap_or(l)
}

/// the line of a phrase without slots; "a rusted {item}" and "the {item}" find the list's "a whetstone"
fn b_exact(l: &str) -> Option<usize> {
    let b = book();
    b.exact.get(l).or_else(|| b.exact.get(no_article(l))).map(|i| b.units[*i as usize].line)
}

struct Tr<'a> {
    code: &'a str,
    caps: bool, // an upper-case English that the language writes in sentence case: a name gets its small letters back
    tab: &'static [&'static str],
}

impl Tr<'_> {
    fn text_of(&self, line: usize) -> Option<&'static str> {
        self.tab.get(line).copied().filter(|s| !s.is_empty())
    }

    /// a slot's text in the language
    fn value(&self, key: &str, s: &str, depth: u32) -> Option<String> {
        if is_person(key) {
            if lower(s) == "someone" {
                return self.phrase(s, depth);
            }
            return person_ok(s).then(|| self.name(s));
        }
        if s.is_empty() || s.starts_with(' ') || s.ends_with(' ') || depth > MAX_DEPTH {
            return None;
        }
        if let Some(n) = number(s) {
            return Some(n);
        }
        if let Some(t) = self.phrase(s, depth) {
            return Some(t);
        }
        let names = matches!(key, "names" | "list");
        if matches!(key, "map" | "kmap" | "ymap" | "prev_map" | "dest") {
            // a map the tables do not know keeps its own name
            let m = s.strip_prefix("the ").or_else(|| s.strip_prefix("The ")).unwrap_or(s);
            if m.len() < 30 && m.split(' ').all(|w| w.starts_with(|c: char| c.is_uppercase() || c == '(' || c.is_numeric())) {
                return Some(self.name(m));
            }
        }
        let v = match split_list(s) {
            Some(v) => v,
            None if names => vec![s],
            None => return None,
        };
        let one = |x: &&str| {
            if names && person_ok(x) {
                return Some(self.name(x));
            }
            number(x).or_else(|| self.phrase(x, depth + 1))
        };
        let r: Option<Vec<String>> = v.iter().map(one).collect();
        r.map(|r| r.join(self.comma()))
    }

    fn name(&self, s: &str) -> String {
        if !self.caps || s.chars().filter(|c| c.is_alphabetic()).count() < 2 {
            return s.to_string();
        }
        let mut up = true;
        let one = |c: char| {
            let t: String = if up { c.to_string() } else { c.to_lowercase().collect() };
            up = !(c.is_alphanumeric() || c == '\u{27}');
            t
        };
        s.chars().map(one).collect()
    }

    fn cjk(&self) -> bool {
        matches!(self.code, "ja" | "zh-Hans" | "zh-Hant")
    }

    fn comma(&self) -> &'static str {
        if self.cjk() {
            "、"
        } else {
            ", "
        }
    }

    /// a phrase of the list (with or without slots; "the " is optional)
    fn phrase(&self, s: &str, depth: u32) -> Option<String> {
        let l = lower(s);
        if let Some(t) = b_exact(&l).and_then(|i| self.text_of(i)) {
            return Some(t.to_string());
        }
        self.best(s, true, depth + 1)
    }

    /// the unit that fits the whole of `s` with the most literal text, in the language
    fn best(&self, s: &str, phrase: bool, depth: u32) -> Option<String> {
        if depth > MAX_DEPTH {
            return None;
        }
        let b = book();
        let l = lower(s);
        let mut c: Vec<u32> = b.bare.clone();
        for w in words(&l) {
            if let Some(v) = b.by_word.get(w) {
                c.extend(v);
            }
        }
        c.retain(|i| b.units[*i as usize].phrase == phrase && b.units[*i as usize].lits <= s.len());
        c.sort_by_key(|i| (std::cmp::Reverse(b.units[*i as usize].lits), *i));
        c.dedup();
        for i in c {
            let u = &b.units[i as usize];
            let Some(tr) = self.text_of(u.line) else { continue };
            let mut caps = Caps::default();
            if self.fit(&u.toks, s, &l, 0, &mut caps, depth) {
                if let Some(t) = self.fill(tr, &caps, depth) {
                    return Some(t);
                }
            }
        }
        None
    }

    /// match the tokens against s[pos..] to the end (l = s in lower case, the same byte positions)
    fn fit(&self, toks: &[Tok], s: &str, l: &str, pos: usize, caps: &mut Caps, depth: u32) -> bool {
        let Some(t) = toks.first() else { return pos == s.len() };
        let rest = &toks[1..];
        match t {
            Tok::Lit(x) => l[pos..].starts_with(x.as_str()) && self.fit(rest, s, l, pos + x.len(), caps, depth),
            Tok::Sw(p, m, f) => {
                for (x, g) in [(m, 'm'), (f, 'f')] {
                    if l[pos..].starts_with(x.as_str()) && self.fit_gender((*p, g), rest, s, l, pos + x.len(), caps, depth) {
                        return true;
                    }
                }
                false
            }
            Tok::Var(k) => {
                if let Some((p, forms)) = pron(k) {
                    for (x, g) in forms.iter().zip(['m', 'f', 'n']) {
                        let end = pos + x.len();
                        if l[pos..].starts_with(x) && !l[end..].starts_with(|c: char| c.is_alphanumeric()) && self.fit_gender((p, g), rest, s, l, end, caps, depth) {
                            return true;
                        }
                    }
                    return false;
                }
                for e in ends(rest, l, pos) {
                    let v = &s[pos..e];
                    match caps.get(k) {
                        Some(old) if !old.eq_ignore_ascii_case(v) => {}
                        Some(_) => {
                            if self.fit(rest, s, l, e, caps, depth) {
                                return true;
                            }
                        }
                        None => {
                            if self.value(k, v, depth + 1).is_none() {
                                continue;
                            }
                            let n = (caps.v.len(), caps.g.len());
                            caps.v.push((k.clone(), v.to_string()));
                            if self.fit(rest, s, l, e, caps, depth) {
                                return true;
                            }
                            caps.v.truncate(n.0);
                            caps.g.truncate(n.1);
                        }
                    }
                }
                false
            }
        }
    }

    #[allow(clippy::too_many_arguments)]
    fn fit_gender(&self, g: (char, char), rest: &[Tok], s: &str, l: &str, pos: usize, caps: &mut Caps, depth: u32) -> bool {
        let n = (caps.v.len(), caps.g.len());
        caps.g.push(g);
        if self.fit(rest, s, l, pos, caps, depth) {
            return true;
        }
        caps.v.truncate(n.0);
        caps.g.truncate(n.1);
        false
    }

    fn fill(&self, tr: &str, caps: &Caps, depth: u32) -> Option<String> {
        let mut out = String::new();
        for t in parse(tr, false) {
            match t {
                Tok::Lit(x) => out.push_str(&x),
                Tok::Sw(p, m, f) => out.push_str(if caps.gender(p) == 'f' { &f } else { &m }),
                Tok::Var(k) => match caps.get(&k) {
                    Some(v) => {
                        let v = self.value(&k, v, depth + 1)?;
                        glue(self.code, &mut out, &v);
                    }
                    None if self.code == "en" => {
                        // coverage checks: the English pronoun again
                        let (p, forms) = pron(&k)?;
                        let g = caps.g.iter().find(|x| x.0 == p).map_or('n', |x| x.1);
                        let w = forms[if g == 'm' { 0 } else if g == 'f' { 1 } else { 2 }];
                        out.push_str(&if k[2..].starts_with(|c: char| c.is_uppercase()) { cap(w) } else { w.to_string() });
                    }
                    None => return None,
                },
            }
        }
        Some(out)
    }

    /// one sentence; None when no unit fits
    fn sentence(&self, s: &str) -> Option<String> {
        let dot = s.ends_with('.') && !s.ends_with("..");
        let core = if dot { &s[..s.len() - 1] } else { s };
        let whole = || {
            let t = if core.len() < 120 { self.value("", core, 1) } else { None };
            // a headline loses its question mark
            t.or_else(|| self.best(&format!("{core}?"), false, 0).map(|t| t.trim_end_matches(['?', '？', ';', ' ', '\u{a0}', '¿']).to_string()))
        };
        let mut t = self.best(core, false, 0).or_else(whole)?;
        while t.ends_with('.') || t.ends_with('。') {
            t.pop();
        }
        if dot {
            t.push_str(match self.code {
                "ja" | "zh-Hans" | "zh-Hant" => "。",
                "th" => "",
                _ => ".",
            });
        }
        if s.starts_with(|c: char| c.is_uppercase()) {
            t = cap(&t);
        }
        Some(t)
    }

    fn body(&self, s: &str) -> Option<String> {
        let ps = pieces(s);
        let mut out = String::new();
        let mut i = 0;
        'next: while i < ps.len() {
            for n in 1..=3.min(ps.len() - i) {
                if let Some(t) = self.sentence(&s[ps[i].0..ps[i + n - 1].1]) {
                    if !out.is_empty() && !(self.cjk() && out.ends_with(['。', '」', '！', '？', '”'])) {
                        out.push(' ');
                    }
                    out.push_str(&t);
                    i += n;
                    continue 'next;
                }
            }
            return None;
        }
        Some(out)
    }
}

/// a slot's text after a preposition: "de" + "le bureau" = "du bureau", "de" + "Amy" = "d'Amy" (French), "a" + "el" = "al" (Spanish), ...
fn glue(code: &str, out: &mut String, v: &str) {
    let rules: &[(&str, &str, &str)] = match code {
        "fr" => &[("de ", "le ", "du "), ("de ", "les ", "des "), ("à ", "le ", "au "), ("à ", "les ", "aux ")],
        "es" | "es-419" => &[("de ", "el ", "del "), ("a ", "el ", "al ")],
        "pt" | "pt-BR" => &[
            ("de ", "o ", "do "),
            ("de ", "a ", "da "),
            ("de ", "os ", "dos "),
            ("de ", "as ", "das "),
            ("em ", "o ", "no "),
            ("em ", "a ", "na "),
            ("em ", "os ", "nos "),
            ("em ", "as ", "nas "),
            ("a ", "o ", "ao "),
            ("por ", "o ", "pelo "),
            ("por ", "a ", "pela "),
        ],
        "it" => &[
            ("di ", "il ", "del "),
            ("di ", "la ", "della "),
            ("di ", "i ", "dei "),
            ("di ", "le ", "delle "),
            ("di ", "gli ", "degli "),
            ("di ", "l'", "dell'"),
            ("a ", "il ", "al "),
            ("a ", "la ", "alla "),
            ("a ", "l'", "all'"),
            ("da ", "il ", "dal "),
            ("da ", "la ", "dalla "),
            ("da ", "l'", "dall'"),
            ("in ", "il ", "nel "),
            ("in ", "la ", "nella "),
            ("in ", "l'", "nell'"),
            ("su ", "il ", "sul "),
            ("su ", "la ", "sulla "),
            ("su ", "l'", "sull'"),
        ],
        _ => &[],
    };
    // the preposition has to be a whole word
    let after = |out: &str, w: &str| out.strip_suffix(w).is_some_and(|h| h.is_empty() || h.ends_with([' ', '(', '«', '\u{a0}', '\u{27}', '’']));
    for (w, art, both) in rules {
        if let Some(r) = v.strip_prefix(art) {
            if after(out, w) {
                out.truncate(out.len() - w.len());
                out.push_str(both);
                out.push_str(r);
                return;
            }
        }
    }
    if code == "fr" && v.starts_with(['A', 'E', 'I', 'O', 'U', 'É', 'È', 'Ê', 'a', 'e', 'i', 'o', 'u', 'é', 'è', 'ê', 'â', 'î', 'ô']) {
        for (w, e) in [("de ", "d'"), ("que ", "qu'"), ("De ", "D'"), ("Que ", "Qu'")] {
            if after(out, w) {
                out.truncate(out.len() - w.len());
                out.push_str(e);
            }
        }
    }
    out.push_str(v);
}

/// where a slot at `pos` may end: at each place the text after it starts
fn ends(rest: &[Tok], l: &str, pos: usize) -> Vec<usize> {
    let mut out = Vec::new();
    match rest.first() {
        None => out.push(l.len()),
        Some(Tok::Lit(x)) => {
            let mut from = pos;
            while let Some(i) = l[from..].find(x.as_str()) {
                if from + i > pos {
                    out.push(from + i);
                }
                from += i + l[from + i..].chars().next().map_or(1, char::len_utf8);
                if out.len() > 40 || from >= l.len() {
                    break;
                }
            }
        }
        Some(_) => {}
    }
    out
}

fn cap(s: &str) -> String {
    let mut c = s.chars();
    match c.next() {
        Some(f) => f.to_uppercase().collect::<String>() + c.as_str(),
        None => String::new(),
    }
}

/// byte ranges of the sentences: a full stop, "!", "?" or "…" (with closing quotes), a space, then a capital, a digit, a quote or a bracket
fn pieces(s: &str) -> Vec<(usize, usize)> {
    let cs: Vec<(usize, char)> = s.char_indices().collect();
    let mut out = Vec::new();
    let (mut a, mut i) = (0, 0);
    while i < cs.len() {
        if matches!(cs[i].1, '.' | '!' | '?' | '…') {
            let mut j = i + 1;
            while j < cs.len() && matches!(cs[j].1, '"' | '\u{27}' | ')') {
                j += 1;
            }
            let end = cs.get(j).map_or(s.len(), |x| x.0);
            let mut k = j;
            while k < cs.len() && cs[k].1.is_whitespace() {
                k += 1;
            }
            if k > j && k < cs.len() && (cs[k].1.is_ascii_uppercase() || cs[k].1.is_ascii_digit() || matches!(cs[k].1, '"' | '\u{27}' | '(')) {
                out.push((a, end));
                a = cs[k].0;
                i = k;
                continue;
            }
        }
        i += 1;
    }
    out.push((a, s.trim_end().len().max(a)));
    out
}

fn upper(code: &str, s: &str) -> String {
    match code {
        "tr" => s.replace('i', "İ").to_uppercase(),
        "el" => s
            .to_uppercase()
            .chars()
            .map(|c| match c {
                'Ά' => 'Α',
                'Έ' => 'Ε',
                'Ή' => 'Η',
                'Ί' => 'Ι',
                'Ό' => 'Ο',
                'Ύ' => 'Υ',
                'Ώ' => 'Ω',
                c => c,
            })
            .collect(),
        _ => s.to_uppercase(),
    }
}

fn all_caps(s: &str) -> bool {
    s.chars().any(char::is_uppercase) && !s.chars().any(char::is_lowercase)
}

/// "DAY 4: rest" -> the number and the rest
fn day_prefix(s: &str) -> Option<(&str, &str)> {
    let r = s.strip_prefix("DAY ")?;
    let n = r.bytes().take_while(u8::is_ascii_digit).count();
    if n == 0 {
        return None;
    }
    r[n..].strip_prefix(": ").map(|t| (&r[..n], t))
}

/// A finished English text in the language; None = keep the English.
pub fn translate(code: &str, text: &str) -> Option<String> {
    let tr = Tr { code, caps: false, tab: table(code)? };
    let s = text.trim();
    if s.is_empty() {
        return Some(String::new());
    }
    if let Some((n, r)) = day_prefix(s) {
        // "DAY 4: THE HEADLINE. The story."
        return Some(format!("{}{} {}", tr.phrase(&format!("DAY {n}"), 0)?, if code == "fr" { "\u{a0}:" } else { ":" }, mixed(&tr, r)?));
    }
    mixed(&tr, s)
}

/// A headline in sentence case: an upper-case English one is not upper case in the language (the client writes titles that way).
pub fn title(code: &str, text: &str) -> Option<String> {
    let s = text.trim();
    let tr = Tr { code, caps: all_caps(s), tab: table(code)? };
    if s.is_empty() {
        return Some(String::new());
    }
    let t = tr.body(s)?;
    Some(if tr.caps { cap(&t) } else { t })
}

/// The caller cut the English at the end ("..." / "…"): the whole sentences before the cut in the language. None = not one whole sentence.
pub fn translate_cut(code: &str, text: &str) -> Option<String> {
    let s = text.trim();
    if let Some(t) = translate(code, s) {
        return Some(t);
    }
    if !(s.ends_with('…') || s.ends_with("...")) {
        return None;
    }
    let ps = pieces(s);
    let last = ps.last().filter(|_| ps.len() > 1)?;
    translate(code, s[..last.0].trim_end())
}

/// letters a line takes: a full-width letter is two, a mark over or under a letter none
fn width(c: char) -> usize {
    match c as u32 {
        0x0E31 | 0x0E34..=0x0E3A | 0x0E47..=0x0E4E | 0x0300..=0x036F => 0,
        0x1100..=0x115F | 0x2E80..=0xA4CF | 0xAC00..=0xD7A3 | 0xF900..=0xFAFF | 0xFE30..=0xFE4F | 0xFF00..=0xFF60 => 2,
        _ => 1,
    }
}

/// A text of at most `bytes` bytes: whole sentences, else whole words.
pub fn fit(t: String, bytes: usize) -> String {
    if t.len() <= bytes {
        return t;
    }
    let mut e = bytes;
    while !t.is_char_boundary(e) {
        e -= 1;
    }
    let stop = t[..e].char_indices().filter(|(_, c)| matches!(c, '.' | '!' | '?' | '。' | '！' | '？')).map(|(i, c)| i + c.len_utf8()).last();
    let cut = stop.filter(|i| i * 2 > e).or_else(|| t[..e].rfind(' ').filter(|i| i * 2 > e)).unwrap_or(e);
    t[..cut].to_string()
}

/// One line of at most `max` letters and `bytes` bytes: whole sentences when they fit, else words and "…".
pub fn widget(code: &str, text: &str, max: usize, bytes: usize) -> Option<String> {
    let t = translate(code, text)?;
    let room = |n: usize| {
        // the byte length of the longest start that fits with n letters to spare
        let (mut w, mut e) = (0, 0);
        for (i, c) in t.char_indices() {
            w += width(c);
            e = i + c.len_utf8();
            if w + n > max || e + 3 * n > bytes {
                return i;
            }
        }
        e
    };
    let fit = room(0);
    if fit == t.len() {
        return Some(t);
    }
    let end = |(i, c): (usize, char)| {
        let e = i + c.len_utf8();
        let stop = matches!(c, '。' | '！' | '？') || (matches!(c, '.' | '!' | '?' | ';') && t[e..].starts_with(' '));
        (stop && e <= fit && e * 3 >= fit).then_some(e)
    };
    if let Some(e) = t.char_indices().filter_map(end).last() {
        return Some(t[..e].to_string());
    }
    let e = room(1);
    let spaced = !matches!(code, "ja" | "zh-Hans" | "zh-Hant" | "th");
    let cut = if spaced { t[..e].rfind(' ').filter(|i| i * 2 > e).unwrap_or(e) } else { t[..e].rfind(['、', '，', ' ']).filter(|i| i * 2 > e).unwrap_or(e) };
    let head = t[..cut].trim_end_matches([' ', ',', ';', ':', '、', '，', '–', '—', '-', '…']);
    Some(format!("{head}…"))
}

/// an upper-case headline in front of a text stays upper case
fn mixed(tr: &Tr, s: &str) -> Option<String> {
    if all_caps(s) {
        return Some(upper(tr.code, &tr.body(s)?));
    }
    if let Some(&(a, b)) = pieces(s).first() {
        if b < s.len() && all_caps(&s[a..b]) && s[a..b].len() > 3 {
            return Some(format!("{} {}", upper(tr.code, &tr.body(&s[a..b])?), tr.body(s[b..].trim_start())?));
        }
    }
    tr.body(s)
}

/// The sentences of an English text that the language cannot say yet (checks).
pub fn unknown<'a>(code: &str, text: &'a str) -> Vec<&'a str> {
    let Some(tab) = table(code) else { return vec![text] };
    let tr = Tr { code, caps: false, tab };
    let s = text.trim();
    let s = day_prefix(s).map_or(s, |x| x.1);
    pieces(s).into_iter().map(|(a, b)| &s[a..b]).filter(|p| tr.sentence(p).is_none()).collect()
}

fn bare_label(code: &str, t: String) -> String {
    let arts: &[&str] = match code {
        "fr" => &["le ", "la ", "les ", "l'", "l’", "un ", "une "],
        "es" | "es-419" => &["el ", "la ", "los ", "las ", "un ", "una "],
        "it" => &["il ", "lo ", "la ", "i ", "gli ", "le ", "l'", "l’", "un ", "uno ", "una ", "un'", "un’"],
        "pt" | "pt-BR" => &["o ", "a ", "os ", "as ", "um ", "uma "],
        "de" => &["der ", "die ", "das ", "ein ", "eine "],
        "nl" => &["de ", "het ", "een "],
        "el" => &["ο ", "η ", "το ", "οι ", "τα ", "ένας ", "μια ", "ένα "],
        "hu" => &["a ", "az ", "egy "],
        _ => &[],
    };
    // (the capital letter of a place name stays: "La Colina" is a name)
    match arts.iter().find_map(|a| t.strip_prefix(a)) {
        Some(r) if !r.is_empty() => r.to_string(),
        _ => t,
    }
}

/// A short label ("SICK BAY", "Scout", "WEEK 2 - DAY 3", "STORY - RAID - DAY 4 - STEP 2"): each part of it; an unknown part makes it None.
pub fn label(code: &str, text: &str) -> Option<String> {
    let tr = Tr { code, caps: false, tab: table(code)? };
    let part = |p: &str| {
        let p = p.trim();
        let t = tr.phrase(p, 0).or_else(|| tr.best(p, false, 0).map(|t| t.trim_end_matches(['.', '。']).to_string()))?;
        // a label has the article only where the English has it
        let l = lower(p);
        Some(if no_article(&l) == l { bare_label(code, t) } else { t })
    };
    let parts: Option<Vec<String>> = text.split(" - ").map(part).collect();
    let t = parts?.join(" - ");
    Some(if all_caps(text) { upper(code, &t) } else { t })
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn english_comes_back_as_itself() {
        assert_eq!(translate("en", "Zorblax quibbled the frobnicator sideways."), None);
        assert_eq!(translate("xx", "Selah is gone."), None);
        assert_eq!(translate("en", "Selah is gone.").as_deref(), Some("Selah is gone."));
        assert_eq!(translate("en", "DAY 4: SELAH IS GONE.").as_deref(), Some("DAY 4: SELAH IS GONE."));
        assert_eq!(label("en", "WEEK 2 - DAY 3").as_deref(), Some("WEEK 2 - DAY 3"));
        let mut o = "venait de ".to_string();
        glue("fr", &mut o, "le bureau");
        assert_eq!(o, "venait du bureau");
        let mut o = "le lit de ".to_string();
        glue("fr", &mut o, "Amy");
        assert_eq!(o, "le lit d'Amy");
        assert_eq!(title("en", "SELAH IS GONE").as_deref(), Some("Selah is gone"));
        assert_eq!(translate_cut("en", "Selah is gone. Nobody kn…").as_deref(), Some("Selah is gone."));
        assert_eq!(widget("en", "Selah is gone. Selah is gone. Selah is gone.", 30, 150).as_deref(), Some("Selah is gone. Selah is gone."));
        assert_eq!(widget("en", "Selah is gone.", 10, 150).as_deref(), Some("Selah is…"));
    }
}
