"""Machine-translate our English UI text into every language of the game (first pass; native speakers review it after).

  python tools/loc/translate.py plan    [--lang fr,de|all] [--limit N] [--show]   what would be sent (no API call): keys, requests, tokens, cost
  python tools/loc/translate.py submit  [--lang ..] [--limit N] --key-file PATH [--sync]
                                         send the pending keys: a Message Batch (default, half price) or, with --sync, plain requests
                                         (small dry runs: --lang fr --limit 20 --sync)
  python tools/loc/translate.py repair  [--lang ..] --key-file PATH
                                         send the translations that are too wide for the UI or wrongly all capitals once more (plain requests)
  python tools/loc/translate.py collect [--batch ID] --key-file PATH [--wait]        fetch finished batches into the cache
  python tools/loc/translate.py write   [--lang ..]                                  cache -> tools/loc/<code>/80-machine.txt
  python tools/loc/translate.py status                                               batches sent and not collected yet
  --surface srv | launcher   the same for the server texts (-> tools/loc/srv/<code>.txt, then gen_srv.py) or the launcher's strings
                             (-> release/launcher/src/i18n/<code>.json, then release/launcher/scripts/gen-i18n.py <code>)

What is sent: every English key of the catalog (tools/loc/<code>/*.txt of the human-made languages, grouped as there) that the target
language does not define in a hand-made file, minus the keys of tools/loc/nd-ids.txt (the game's own translation is shown for those).
Cache: tools/local/loc/tcache/<code>.json keyed by a hash of (English key, prompt version) - a key is sent again only when the English
text (or PROMPT_VERSION) changes. Results are checked (placeholders, plural forms, tags, length) before they are cached; rejects are
listed and sent again next time.

Model: Claude Haiku (MODEL), the game's own wording per language in the prompt (tools/loc/nd_terms.py; run it first on a machine with
the game), structured JSON output. The API key is read from --key-file (or ANTHROPIC_API_KEY); it is never printed, logged or written.
Never run this from an agent conversation for the translation itself: the script is the cheap path (batch price, cached prompt).
"""
import argparse
import glob
import hashlib
import json
import os
import re
import sys
import time

HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, HERE)
import langs  # noqa: E402
import locdata  # noqa: E402
import ndtext  # noqa: E402

MODEL = "claude-haiku-5-5"
PRICE_IN, PRICE_OUT, PRICE_CACHE_READ = 0.10, 0.50, 0.01    # $ / M tokens (Haiku 5.5, prompts under 100 k tokens); batch = half
PRICE_CACHE_WRITE = 0.125
MAX_TOKENS = 32000
EFFORT = "high"
PROMPT_VERSION = 3           # bump when the prompt changes in a way that should re-translate everything
CHUNK = 40                   # strings per request
OUT_FILE = "80-machine.txt"
SOURCE_LANGS = ("pl",)       # hand-made languages whose files define the English catalog (keys + groups)
STATE = os.path.join(ndtext.LOCAL, "tcache")
BATCHES = os.path.join(STATE, "batches.json")
SPEND = os.path.join(STATE, "spend.json")       # [{"what", "usd"}] what the API calls cost so far (from their usage numbers)

_SPEC = re.compile(r"%%|%(?:\.\d+|\d*)(?:l|ll|z)*[dusfxc]")
_TAG = re.compile(r"<[^<>\n]+>|\|[^|\n]+\|")


# ---------------------------------------------------------------- catalog

def catalog():
    """[(group, key)] of the English source, file order, unique; group keeps its "(+upper)" mark (the twins are made by locdata)"""
    out, seen = [], set()
    for code in SOURCE_LANGS:
        for f in sorted(glob.glob(os.path.join(HERE, code, "*.txt"))):
            group = os.path.basename(f)
            for line in open(f, encoding="utf-8", newline="").read().split("\n"):
                line = line.rstrip("\r")
                if line.startswith("## "):
                    group = line[3:].strip()
                    continue
                if not line.strip() or line.startswith("#") or " => " not in line:
                    continue
                k = locdata._un(line.split(" => ", 1)[0]).strip()
                n = k.replace("%u", "%d")
                if n in seen:
                    continue
                seen.add(n)
                out.append((group, k))
    return out


def nd_keys():
    import gen_loc
    return {k for k, _, _ in gen_loc.load_nd_ids()} if SURFACE == "ext" else set()


# ---------------------------------------------------------------- other surfaces (--surface): same cache / prompt / batch machinery
#   srv       the daemons' server -> player texts (English of tools/daemon-rs/src/d/texts.rs SRV_TEXT; {name} placeholders)
#             -> tools/loc/srv/<code>.txt  (then python tools/loc/gen_srv.py)
#   launcher  the launcher's own strings (release/launcher/src/i18n/en.json; {name} placeholders, {n|..} plurals)
#             -> release/launcher/src/i18n/<code>.json  (a language whose table is hand-made there, pl / es, is never sent)
SURFACE = "ext"
ROOT = os.path.dirname(os.path.dirname(HERE))
LAUNCHER_I18N = os.path.join(ROOT, "release", "launcher", "src", "i18n")
LAUNCHER_HAND = ("pl",)          # es.json is hand-made too, but partial: only its missing keys are sent
SURFACE_GROUP = {"srv": "Server message shown to one player in the game (a toast or a kick box)",
                 "launcher": "The game's launcher window (desktop app: play, update, clan, loadout, settings, news)",
                 "lgame": "Names and descriptions of weapons, skills, missions and menu buttons, shown in the launcher's loadout screen",
                 "ticker": "A line about one survivor of the player's clan ({A} is that person's name), shown one after another in a news ticker. Grim, dry, sometimes funny"}
SURFACE_GROUP["clan"] = "Clan journal: one sentence or headline; sentences next to each other often belong to one story"
SURFACE_GROUP["clanp"] = "Clan journal: a phrase that is put into a sentence at a {slot}, or a short label"
LAUNCHER_SURF = ("launcher", "lgame", "ticker")
CLAN_DATA = os.path.join(ROOT, "tools", "clanloc-rs", "data")
CLAN_CHECK = re.compile(r"\{([^{}]*)\}")
CLAN_PRON = re.compile(r"^([A-D])_(he|him|his|hes|himself|has|was|is|title)$", re.I)


def clan_rows():
    """[(kind U / P, English)] of the clan journal (tools/loc/clan_units.py), in the order of en.txt"""
    return [tuple(x.split("\t", 1)) for x in open(os.path.join(CLAN_DATA, "en.txt"), encoding="utf-8").read().splitlines()]


def clan_slots(en):
    """(the slots a translation must keep, the person letters it may switch on)"""
    must, people = set(), set()
    for k in CLAN_CHECK.findall(en):
        m = CLAN_PRON.match(k) or re.match(r"^([A-D])\?", k)
        if m:
            people.add(m.group(1))
            continue
        must.add(k)
        if re.match(r"^[A-D]$", k):
            people.add(k)
    return must, people


def check_clan(en, tr):
    must, people = clan_slots(en)
    got = set()
    for k in CLAN_CHECK.findall(tr):
        m = re.match(r"^([A-D])\?[^|]*\|[^|]*$", k)
        if m:
            if m.group(1) not in people:
                return "{%s?..|..}: no such person here" % m.group(1)
            continue
        if k not in must:
            return "{%s} is not a slot of the English" % k
        got.add(k)
    if must - got:
        return "missing " + " ".join("{%s}" % k for k in sorted(must - got))
    if re.search(r"[{}|]", CLAN_CHECK.sub("", tr)) or "\n" in tr or "\t" in tr:
        return "malformed braces"
    if not tr.strip():
        return "empty"
    return ""
_ROMAN = re.compile(r" (I|II|III)$")


def ticker_lines():
    """the English templates of the launcher's offline camp ticker (src/ticker.js)"""
    t = open(os.path.join(ROOT, "release", "launcher", "src", "ticker.js"), encoding="utf-8").read()
    d = json.loads(re.search(r"const TICKER = (\{.*?\});", t, re.S).group(1))
    return list(dict.fromkeys(d["hungry"] + d["sick"] + d["healthy"] + [d["rare"]]))


def _srv_english():
    import gen_srv
    return gen_srv.english()


def surface_catalog():
    if SURFACE == "srv":
        return [(SURFACE_GROUP["srv"], en) for en, _ in _srv_english().values()]
    if SURFACE == "ticker":
        return [(SURFACE_GROUP["ticker"], k) for k in ticker_lines()]
    if SURFACE == "clan":
        rows = sorted(clan_rows(), key=lambda x: x[0])           # phrases first: the sentences are worded around them
        return list(dict.fromkeys((SURFACE_GROUP["clan" if k == "U" else "clanp"], t) for k, t in rows))
    if SURFACE == "lgame":          # the game strings of the launcher (the Polish table has them all); "SKILL II" rows are made by gen-i18n.py
        pl = json.load(open(os.path.join(LAUNCHER_I18N, "game-pl.json"), encoding="utf-8"))
        return [(SURFACE_GROUP["lgame"], k) for k in pl if "%" not in k and not (_ROMAN.search(k) and _ROMAN.sub("", k) in pl)]
    if SURFACE == "launcher":
        en = json.load(open(os.path.join(LAUNCHER_I18N, "en.json"), encoding="utf-8"))
        return [(SURFACE_GROUP["launcher"], k) for k in (en if isinstance(en, list) else en.keys()) if re.search(r"[A-Za-z]{2}", k)]
    return catalog()


def cache_name(code):
    return code if SURFACE == "ext" else "%s-%s" % (SURFACE, code)


def human_keys(code):
    """keys the language defines in its hand-made files (everything but OUT_FILE)"""
    if SURFACE == "srv":
        return set()                # tools/loc/srv/<code>.txt is the output (a hand-edited line there is kept by write)
    if SURFACE in ("ticker", "clan"):
        return set()
    if SURFACE in LAUNCHER_SURF:    # what the launcher's table has already (es.json by hand; game-<code>.json from the in-game table)
        p = os.path.join(LAUNCHER_I18N, ("game-" if SURFACE == "lgame" else "") + code + ".json")
        return set(json.load(open(p, encoding="utf-8"))) if (SURFACE == "lgame" or code in ("pl", "es")) and os.path.exists(p) else set()
    keys = set()
    for f in sorted(glob.glob(os.path.join(HERE, code, "*.txt"))):
        if os.path.basename(f) == OUT_FILE:
            continue
        for line in open(f, encoding="utf-8").read().split("\n"):
            if " => " in line and not line.startswith("#"):
                keys.add(locdata._un(line.split(" => ", 1)[0]).strip().replace("%u", "%d"))
    return keys


_IDS = {}


def id_english(key):
    """the English of a key that is a text id ("ach.<id>.title"): the achievement table's; "" = unknown (never sent: the model would invent it)"""
    if not _IDS:
        sys.path.insert(0, os.path.dirname(HERE))
        import achievements
        for x in achievements.ACH:
            _IDS["ach.%s.title" % x["id"]] = x["title"]
            _IDS["ach.%s.desc" % x["id"]] = x["desc"]
    return _IDS.get(key, "")


def is_id(key):
    return SURFACE == "ext" and re.match(r"^[a-z0-9_]+(?:\.[a-z0-9_]+)+$", key) is not None


def khash(key):
    if is_id(key):
        key = key + "\0" + id_english(key)        # another English text = another translation
    return hashlib.sha1(("%d\0%s" % (PROMPT_VERSION, key)).encode("utf-8")).hexdigest()[:16]


def load_cache(code):
    p = os.path.join(STATE, cache_name(code) + ".json")
    return json.load(open(p, encoding="utf-8")) if os.path.exists(p) else {}


def save_cache(code, c):
    os.makedirs(STATE, exist_ok=True)
    p = os.path.join(STATE, cache_name(code) + ".json")
    json.dump(c, open(p + ".tmp", "w", encoding="utf-8"), ensure_ascii=False, indent=0, sort_keys=True)
    os.replace(p + ".tmp", p)


def pending(code, limit=None):
    """[(group, key)] still to translate for a language"""
    if (SURFACE in LAUNCHER_SURF and code in LAUNCHER_HAND) or (SURFACE in ("srv", "clan") and code == "pl"):
        return []
    cache, hk, nd = load_cache(code), human_keys(code), nd_keys()
    out = []
    for g, k in surface_catalog():
        if k in nd or k.replace("%u", "%d") in hk or khash(k) in cache or not re.search(r"[A-Za-z]{2}", k):
            continue
        if is_id(k) and not id_english(k):
            continue
        out.append((g, k))
        if limit and len(out) >= limit:
            break
    return out


# ---------------------------------------------------------------- prompt

def source_form(key):
    """English key -> the form the model sees: printf captures as {1} {2} .. (in order), %% as %  (srv / launcher keys: as they are)"""
    if SURFACE != "ext":
        return key, len(set(re.findall(r"\{(\w+)", key)))
    if is_id(key):
        return id_english(key), 0
    n = [0]

    def rep(m):
        if m.group(0) == "%%":
            return "%"
        n[0] += 1
        return "{%d}" % n[0]
    return _SPEC.sub(rep, key), n[0]


def captures(key):
    """capture kinds of a key in order: 'n' number, 's' text"""
    return ["n" if m.group(0)[-1] in "dufx" else "s" for m in _SPEC.finditer(key) if m.group(0) != "%%"]


def system_prompt(lang):
    import nd_terms
    terms = nd_terms.load(lang.code)
    forms = "|".join(lang.forms)
    t = [
        "You translate the user interface text of Twelve Weeks, a fan-made online multiplayer mode for the video game The Last of Us Part II "
        "(team matches, clans of survivors, supplies, survival skills, loadouts). Translate from English into %s (%s)." % (lang.name, lang.code),
        "",
        "Rules:",
        "- Write what the game would show: short, natural UI wording in %s, the same tone as the game's own %s text. Keep UPPER CASE where the "
        "English is upper case, Title Case where the language uses it for titles, sentence case otherwise." % (lang.name, lang.name),
        "- Use the game's own official %s names from the term list below for every weapon, item, skill, faction, mode, menu and action "
        "that appears there. Do not invent another name for a listed term. The list often has a name in capitals because the game shows it as a "
        "heading: inside a sentence write it in normal sentence case with the right grammar form (case, gender, article).",
        "- Address the player in one form in every string: the form (formal or informal) that most of the game's own sentences below use. The same for verbs "
        "that describe a skill or item (\"Start with a shiv\", \"Get 25% more Parts\"): one verb form everywhere.",
        "- Keep who does what. In a skill or item description a verb without a subject is done by the player, also in the middle of a sentence "
        "(\"Enemies drop ammo, automatically pick it up\": the player picks it up).",
        "- Before you answer check each line for a reversed or lost meaning (less sway = a steadier aim, reduced / increased, yours / the enemy's, "
        "and / or, only / also) and that no number or condition is missing.",
        "- Natural, correct grammar, as a professional game translator writes it. Never a word-for-word copy of the English.",
    ]
    if SURFACE == "ticker":
        t += [
            "- {A} is a person's name, filled in at run time. Keep it, unchanged. The name cannot be inflected: word the sentence so that the bare name "
            "is right (it is the subject, or stands after a colon). No possessive or case ending on it.",
            "- Where a word must agree with the person's gender write {A?masculine|feminine}: whole words or endings, for example "
            "\"{A} est {A?tombé|tombée} malade.\" Use it only where the language needs it; gender-neutral wording is better. Languages without gender: never.",
            "- Keep the joke, the tone and the final full stop.",
        ]
    elif SURFACE == "clan":
        t = [x for x in t if "UI wording" not in x and "Address the player" not in x and "verb without a subject" not in x]
        t += [
            "- This is the journal of a camp of survivors after the end of the world: short stories about the clan's people, written by the people of the camp. "
            "Tone: plain, dry, literary, sometimes dark, sometimes funny. Translate like a good novel translator: natural %s prose, not word for word. "
            "'You' is the player, one person, always in the familiar singular form (tu, du, ты, ty, 너), never the polite or the plural form (French tu / ton, never vous or votre; Russian ты; Czech ty with -l jsi; Korean 너 or no pronoun, never 당신). 'We' is the camp. Past tense stays past, present stays present." % lang.name,
            "- {slots} are filled in at run time. Keep every slot exactly as written, each one at least once. What they hold: {A} {B} {C} {D} {AW} {name} a person's "
            "name; {names} {list} a list of names; {A_role} a job like scout; {map} {kmap} {ymap} {prev_map} the bare name of a raid place (Hospital, Downtown); "
            "{place} {place2} {kplace} {dest} {camp} {spot} a place; {E} {enemies} {enemy} {enemy_n} {leader} {grp} a group of people; {ill} {ill_a} an illness; "
            "{cure} {goal} {item} {items} {item_pl} {item_short} {loot_list} {thing} {kitem} {kitem_a} {kfind} {keep} {proj} {poss} {dpos} {wpn} things; "
            "{site} {inj} a body part / an injury; {cause} what hurt somebody; {sup} {need} {short} {lost} {gain} {n} {k} {kills} {deaths} {x} {r} {hs} {dw} {kd} {day} numbers; "
            "{nd_in} {nd_after} {nd_ago} {ago} {kd_ago} {when} a time like '3 days ago'; {dn_p} {ex_t} 'twice', '3 times'; {hs_p} {ex_p} {rv_p} '3 headshots'; "
            "{smell} {sound} {air} what one smells or hears; {prog} how far the work is.",
            "- 'slots' of a string lists exactly the slots its translation has: all of them, no other. A sentence whose list has no {A} has no name for person A: "
            "write a pronoun, an ending, {A?masculine|feminine} or a noun ('our friend', 'the body'), never {A}. A name that is in the list never drops out, also where "
            "your language would leave it out.",
            "- A name or phrase in a slot always stands in its basic form (nominative, as in a dictionary, with or without an article as that phrase has it) and cannot "
            "be inflected or contracted. Word the sentence so that this is correct: make it the subject, put it after a colon, a dash or in brackets, or after a word "
            "that does not change it. Never a case ending, possessive ending or particle glued to a slot unless it is right for every value.",
            "- {A_he} {A_him} {A_his} {A_himself} {A_has} {A_title} ... in the English are only English pronouns of person A: never write them. Use your own pronouns and "
            "endings, and where they depend on the person's gender write {A?masculine|feminine} (whole words or endings): \"{A?Il|Elle} est {A?parti|partie}.\" "
            "The letters B, C, D the same way. Languages without grammatical gender: never. Gender-neutral wording is better where it is natural.",
            "- A phrase (group 'a phrase'): translate it alone, in its basic form: a thing or place as a noun in the nominative (singular or plural as in the English), with the "
            "article your language would use after a colon; a phrase that starts with a preposition or verb ('behind the counter', 'drove a city bus', 'in two days') keeps that "
            "kind. {n} + thing: the wording after a number that fits most numbers. UPPER CASE labels stay UPPER CASE, proper place names keep their capital.",
            "- {E}, {enemies} and {grp} are plural. 'a rusted {item}' and the like: the gender of the thing is unknown, so word the condition without agreement "
            "('{item}, rust all over'). The player's gender is unknown too: word sentences with 'you' without agreement. Never double forms such as (e), /in, o/a.",
            "- A headline (no full stop) stays a headline. Keep quotation marks as your language writes them. Keep the final full stop, question or exclamation mark.",
            "- The journal's 'Scars' / 'the Scars' are the Seraphites as the WLF call them, 'Wolves' are the WLF, 'raid' is an attack on a place, 'the Prophet', 'Elders': use "
            "the game's own words from the term list.",
        ]
    elif SURFACE == "ext":
        t += [
            "- {1} {2} ... are values filled in at run time (numbers or names). Keep each one exactly once (unless the English uses it "
            "only as an English plural ending, see below); you may move them to fit the grammar.",
            "- A {N} that directly follows a word (\"Point{2}\", \"round{2}\") is the English plural ending \"s\": leave {N} out and use a plural form "
            "that follows the NUMBER it belongs to, the value before that word: \"{1} Point{2}\" becomes \"{1} {1|..}\", never {2|..}.",
            "- Plural forms: where the word next to number {N} must agree with it, write {N|%s} - the %s forms of that word for the number "
            "in this order (example: \"{1} {1|%s}\"). %s" % (forms, lang.name, "|".join("form-" + f for f in lang.forms),
                                                             "This language has no plural forms: never write {N|...}." if lang.plural == 5 else ""),
            "- A {N} next to a name, team or item (\"{1} JOIN\", \"{1} AMMO\") is a text, not a number: no plural forms for it. Never turn a number "
            "written in the English (\"3 MATCHES\") into {N}.",
        ]
    else:
        t += [
            "- {name} placeholders ({v}, {n}, {size}, {name!} ...) are values filled in at run time. Keep every one exactly as written (same name, "
            "same marks); you may move them to fit the grammar. Never translate the name inside the braces.",
            "- The plural template {n|..} prints only the word, never the number: keep {n} itself too (\"{n} {n|..}\").",
            "- Plural forms: where a word must agree with the number {n}, write {n|%s} - the %s forms of that word in this order (an English "
            "{n|..} template: give your language's forms). %s" % (forms, lang.name,
                                                                "This language has no plural forms: never write {n|...}." if lang.plural == 5 else ""),
        ]
    t += [
        "- Keep rich-text tags (<font ...>, </font>, |icon|), the text \\n (a line break) and leading / trailing spaces exactly as in the English.",
        "- Keep as they are: Twelve Weeks, THE LAST OF US, player and clan names, key names (E, Esc, F1, LMB), weapon model names "
        "(SPECTER, ENFORCER, EL DIABLO, MPX5, VEPR, GALIL), WLF, file names, numbers.",
        "- The translation should not be much longer than the English%s: prefer the shorter natural wording." % ("" if SURFACE == "clan" else " (UI space is limited)"),
        "- Each string comes with its screen (group). Translate the meaning for that screen.",
        "- Answer with one item per input id, the translation only.",
        "",
    ]
    ex = nd_terms.style(lang.code)
    if ex:
        t += ["How the game itself speaks to the player (English => its official %s):" % lang.name] + ["%s => %s" % x for x in ex] + [""]
    t.append("Term list (English => the game's official %s):" % lang.name)
    if terms:
        t += ["%s => %s" % (x["en"], x["tr"]) for x in terms]
    else:
        t.append("(none available)")
    return "\n".join(t)


SCHEMA = {
    "type": "object",
    "properties": {"items": {"type": "array", "items": {"type": "object", "properties": {"id": {"type": "string"}, "tr": {"type": "string"}},
                                                         "required": ["id", "tr"], "additionalProperties": False}}},
    "required": ["items"], "additionalProperties": False,
}


def requests_for(lang, rows, chunk=CHUNK):
    """[(custom_id, params, [(id, group, key)])] in chunks of CHUNK"""
    sysp = system_prompt(lang)
    out = []
    if SURFACE == "clan":
        chunk = min(chunk, 30)                  # long sentences: an answer with its thinking has to fit in MAX_TOKENS
    for i in range(0, len(rows), chunk):
        part = rows[i:i + chunk]
        items = [("s%d" % (j + 1), g, k) for j, (g, k) in enumerate(part)]
        rows_ = [{"id": sid, "group": g, "en": source_form(k)[0]} for sid, g, k in items]
        if SURFACE == "clan":
            for r, (_sid, _g, k) in zip(rows_, items):
                r["slots"] = " ".join("{%s}" % x for x in sorted(clan_slots(k)[0])) or "none"
        user = json.dumps(rows_, ensure_ascii=False, indent=0)
        params = {
            "model": MODEL,
            "max_tokens": MAX_TOKENS,
            "system": [{"type": "text", "text": sysp, "cache_control": {"type": "ephemeral"}}],
            "messages": [{"role": "user", "content": "Translate these strings into %s:\n%s" % (lang.name, user)}],
            "output_config": {"effort": EFFORT, "format": {"type": "json_schema", "schema": SCHEMA}},
        }
        cid = "%s%s-%d-%s" % ("" if SURFACE == "ext" else {"lgame": "g", "clan": "j"}.get(SURFACE, SURFACE[0]) + "-", lang.cid, i // chunk, hashlib.sha1(user.encode("utf-8")).hexdigest()[:8])
        out.append((cid, params, items))
    return out


# ---------------------------------------------------------------- checks

def check(lang, key, tr):
    """'' = fine, else the reason the translation is rejected"""
    import loc_check
    if is_id(key) and re.search(r"\bach\.\w+", tr):
        return "the text id instead of a translation"
    if re.search(r"(?i)\b(en|english) text\b|text missing|needs english", tr) and not re.search(r"(?i)english", key):
        return "a note instead of a translation"
    if SURFACE == "ticker":
        bare = re.sub(r"\{A\?[^|{}]*\|[^|{}]*\}", "", tr)
        if "{A}" not in bare:
            return "{A} (the name) is missing"
        if re.search(r"[{}|]", bare.replace("{A}", "")) or "\n" in tr:
            return "malformed braces: only {A} and {A?masculine|feminine}"
        return ""
    if SURFACE == "clan":
        return check_clan(key, tr)
    if SURFACE != "ext":
        return loc_check.check_named(lang, key, from_model(key, tr))
    return loc_check.check_pair(lang, key, from_model(key, tr))


def from_model(key, tr):
    """the model's text -> our source format ({N} stay, real line breaks as \\n)"""
    return tr.replace("\r", "")


# ---------------------------------------------------------------- API

def client(key_file):
    try:
        import anthropic
    except ImportError:
        raise SystemExit("translate: the anthropic package is missing (pip install anthropic)")
    key = None
    if key_file:
        try:
            key = open(key_file, encoding="utf-8-sig").read().strip()
        except (OSError, UnicodeDecodeError) as e:
            raise SystemExit("translate: cannot read the key file (%s)" % type(e).__name__)
        # one printable token only: the http library quotes an illegal header value in its error, which would print the key
        if not re.fullmatch(r"[!-~]+", key):
            raise SystemExit("translate: the key file must hold the key alone (one line, no spaces)")
    elif not os.environ.get("ANTHROPIC_API_KEY"):
        raise SystemExit("translate: give --key-file PATH (or set ANTHROPIC_API_KEY)")
    return anthropic.Anthropic(api_key=key) if key else anthropic.Anthropic()


def load_spend():
    return json.load(open(SPEND, encoding="utf-8")) if os.path.exists(SPEND) else []


def usd(u, batch):
    """what one answer cost, from its usage block"""
    t = ((u.input_tokens or 0) * PRICE_IN + (u.cache_read_input_tokens or 0) * PRICE_CACHE_READ
         + (u.cache_creation_input_tokens or 0) * PRICE_CACHE_WRITE + (u.output_tokens or 0) * PRICE_OUT) / 1e6
    return t / 2 if batch else t


def charge(what, amount):
    os.makedirs(STATE, exist_ok=True)
    sp = load_spend() + [{"what": what, "usd": round(amount, 6)}]
    json.dump(sp, open(SPEND + ".tmp", "w", encoding="utf-8"), indent=1)
    os.replace(SPEND + ".tmp", SPEND)
    print("translate: %s cost $%.4f, $%.4f so far" % (what, amount, sum(x["usd"] for x in sp)))


def most(reqs, batch):
    """the most these requests can cost: no cache hits, one token per prompt byte, every answer (with its thinking) at MAX_TOKENS"""
    n_in = sum(len(json.dumps(p, ensure_ascii=False).encode("utf-8")) for p in reqs)
    t = (n_in * PRICE_CACHE_WRITE + len(reqs) * MAX_TOKENS * PRICE_OUT) / 1e6
    return t / 2 if batch else t


def check_cap(reqs, batch, cap):
    """stop before anything is sent when the money spent + the open batches + this run could pass the cap"""
    spent = sum(x["usd"] for x in load_spend())
    held = sum(b.get("most", 0) for b in load_batches() if not b["collected"])
    m = most(reqs, batch)
    print("translate: spent $%.4f, open batches at most $%.2f, this run at most $%.2f, cap $%.2f" % (spent, held, m, cap))
    if spent + held + m > cap:
        raise SystemExit("translate: not sent, it could pass the cap (--cap)")
    return m


def take(lang, items, msg_text, cache, rejects):
    try:
        data = json.loads(msg_text)
    except ValueError:
        rejects.append(("*", "answer is not JSON"))
        return 0
    got = {x.get("id"): x.get("tr", "") for x in data.get("items", []) if isinstance(x, dict)}
    n = 0
    for sid, g, k in items:
        tr = got.get(sid)
        if tr is None:
            rejects.append((k, "missing in the answer"))
            continue
        tr = from_model(k, tr)
        why = check(lang, k, tr)
        if why:
            rejects.append((k, why + ": " + tr))
            continue
        cache[khash(k)] = {"en": k, "tr": tr, "group": g, "model": MODEL}
        n += 1
    return n


def text_of(msg):
    return "".join(b.text for b in msg.content if getattr(b, "type", "") == "text")


def load_batches():
    return json.load(open(BATCHES, encoding="utf-8")) if os.path.exists(BATCHES) else []


def save_batches(b):
    os.makedirs(STATE, exist_ok=True)
    json.dump(b, open(BATCHES + ".tmp", "w", encoding="utf-8"), ensure_ascii=False, indent=1)
    os.replace(BATCHES + ".tmp", BATCHES)


def cmd_submit(a):
    todo = [(l, requests_for(l, pending(l.code, a.limit))) for l in a.langs]
    todo = [(l, r) for l, r in todo if r]
    if not todo:
        print("translate: nothing pending")
        return
    worst = check_cap([p for _, rr in todo for _, p, _ in rr], not a.sync, a.cap)
    c = client(a.key_file)
    if a.sync:
        for l, reqs in todo:
            cache, rej, n = load_cache(l.code), [], 0
            for cid, params, items in reqs:
                msg = c.messages.create(**dict(params, max_tokens=16000))      # (more needs streaming)
                charge("%s (sync)" % cid, usd(msg.usage, False))
                if msg.stop_reason == "refusal":
                    rej.append(("*", "refused (%s)" % cid))
                    continue
                n += take(l, items, text_of(msg), cache, rej)
                u = msg.usage
                print("  %s: in %d (cache read %d, write %d), out %d" % (cid, u.input_tokens, u.cache_read_input_tokens or 0,
                                                                         u.cache_creation_input_tokens or 0, u.output_tokens))
            save_cache(l.code, cache)
            report(l, n, rej)
        return
    from anthropic.types.message_create_params import MessageCreateParamsNonStreaming
    from anthropic.types.messages.batch_create_params import Request
    reqs, meta = [], {}
    for l, rr in todo:
        for cid, params, items in rr:
            reqs.append(Request(custom_id=cid, params=MessageCreateParamsNonStreaming(**params)))
            meta[cid] = {"lang": l.code, "items": items, "surface": SURFACE}
    b = c.messages.batches.create(requests=reqs)
    bs = load_batches()
    bs.append({"id": b.id, "created": time.strftime("%Y-%m-%d %H:%M"), "requests": meta, "collected": False, "most": worst})
    save_batches(bs)
    print("translate: batch %s sent: %d requests, %d strings, %s" % (b.id, len(reqs), sum(len(m["items"]) for m in meta.values()),
                                                                    ", ".join(l.code for l, _ in todo)))
    print("  then: python tools/loc/translate.py collect --key-file <path> --wait")


# common words that must not stay English (names of weapons, modes and products may)
UI_WORDS = set("parts rifle pistol boosters booster settings files verify repair launcher party sharpshooter interrogation burst supply raid "
               "agility reviver collector explosion downs heals revives match ping".split()) - {"ping", "match"}


def issues(l):
    """{key: (problem for the model, badness)} of the cached translations: capitals the English has not, far wider than the English"""
    import loc_check
    cache, out = load_cache(l.code), {}
    for g, k in surface_catalog():
        c = cache.get(khash(k))
        if not c:
            continue
        en, tr = re.sub(r"\{[^{}]*\}", "", source_form(k)[0]), re.sub(r"\{[^{}]*\}", "", c["tr"])
        bad, why = 0.0, []
        if l.script in ("latin", "cyrillic", "greek") and any(x.islower() for x in en) and sum(x.isupper() for x in tr) > 3 and not any(x.islower() for x in tr):
            why.append("all capitals, the English is not: use the capitalisation of the English")
            bad += 1
        left = [w for w in re.findall(r"[A-Za-z]{4,}", re.sub(r"<[^>]*>|[|][^|]*[|]", "", tr)) if w.lower() in UI_WORDS and w.lower() in en.lower()]
        if left and (l.script != "latin" or "parts" in (w.lower() for w in left)) and l.code not in ("fr", "it"):
            why.append("English words left (%s): translate them, with the game's own term where the list has one" % ", ".join(sorted(set(left))))
            bad += 1
        if SURFACE == "ext" and len(k) <= 60 and not is_id(k):
            for ek, et in ((k, c["tr"]), (k.upper(), c["tr"].upper()) if g.endswith("(+upper)") else (k, c["tr"])):
                w = loc_check.check_width(l, [(g, ek, et, ek, et)])
                if w:
                    bad = max(bad, w[0][2] / w[0][1])
                    why.append("too long for its box (%d %% of the English width, at most about %d %%): use a clearly shorter wording or a usual "
                               "abbreviation with the same meaning" % (100 * w[0][2] / w[0][1], 160))
                    break
        if why:
            out[k] = ("; ".join(why), bad)
    return out


def cmd_repair(a):
    c = None
    todo = []
    for l in a.langs:
        iss = issues(l)
        rows = [(g, k) for g, k in surface_catalog() if k in iss]
        if rows:
            todo.append((l, iss, requests_for(l, rows, 12)))     # (the model thinks long about these: small groups fit the answer limit)
    print("translate: to repair: " + (", ".join("%s %d" % (l.code, len(i)) for l, i, _ in todo) or "nothing"))
    if not todo:
        return
    for l, iss, reqs in todo:
        cache = load_cache(l.code)
        for cid, params, items in reqs:
            params["messages"] = [{"role": "user", "content": "These translations into %s have a problem each. Give each a better translation that fixes "
                                   "its problem and keeps the meaning of the English:\n%s" % (l.name, json.dumps(
                                       [{"id": sid, "group": g, "en": source_form(k)[0], "now": cache[khash(k)]["tr"], "problem": iss[k][0]}
                                        for sid, g, k in items], ensure_ascii=False, indent=0))}]
    check_cap([p for _, _, rr in todo for _, p, _ in rr], False, a.cap)
    c = client(a.key_file)
    for l, iss, reqs in todo:
        cache, rej, n = load_cache(l.code), [], 0
        old = dict(cache)
        for cid, params, items in reqs:
            msg = c.messages.create(**dict(params, max_tokens=16000))
            charge("repair %s" % cid, usd(msg.usage, False))
            if msg.stop_reason != "refusal":
                n += take(l, items, text_of(msg), cache, rej)
        save_cache(l.code, cache)
        now = issues(l)
        back = [k for k in iss if k in now and now[k][1] >= iss[k][1]]          # not better: keep the old one
        for k in back:
            cache[khash(k)] = old[khash(k)]
        save_cache(l.code, cache)
        print("translate: %s: %d had a problem, %d left" % (l.code, len(iss), len(issues(l))))
        for k, why in rej[:10]:
            print("   - %s: %s" % (k[:60], why[:120]))


def cmd_collect(a):
    c = client(a.key_file)
    bs = load_batches()
    for b in bs:
        if b["collected"] or (a.batch and b["id"] != a.batch):
            continue
        while True:
            st = c.messages.batches.retrieve(b["id"])
            if st.processing_status == "ended" or not a.wait:
                break
            print("  %s: %s, %d processing" % (b["id"], st.processing_status, st.request_counts.processing))
            time.sleep(60)
        if st.processing_status != "ended":
            print("translate: batch %s still %s" % (b["id"], st.processing_status))
            continue
        global SURFACE
        caches, rej, n, cost = {}, {}, {}, 0.0
        for r in c.messages.batches.results(b["id"]):
            m = b["requests"].get(r.custom_id)
            if not m:
                continue
            l = langs.get(m["lang"])
            SURFACE = m.get("surface", "ext")
            ck = (SURFACE, l.code)
            cache = caches.setdefault(ck, load_cache(l.code))
            rj = rej.setdefault(ck, [])
            if r.result.type != "succeeded":
                rj.append(("*", "%s %s" % (r.custom_id, r.result.type)))
                continue
            cost += usd(r.result.message.usage, True)
            if r.result.message.stop_reason == "refusal":
                rj.append(("*", "refused (%s)" % r.custom_id))
                continue
            n[ck] = n.get(ck, 0) + take(l, [tuple(x) for x in m["items"]], text_of(r.result.message), cache, rj)
        for (surf, code), cache in caches.items():
            SURFACE = surf
            save_cache(code, cache)
            report(langs.get(code), n.get((surf, code), 0), rej.get((surf, code), []))
        b["collected"] = True
        save_batches(bs)
        charge("batch " + b["id"], cost)


def report(lang, n, rej):
    print("translate: %s: %d translations cached, %d rejected (sent again next time)" % (lang.code, n, len(rej)))
    for k, why in rej[:20]:
        print("   - %s: %s" % (k[:60], why[:160]))


def write_srv(l, cache):
    en = _srv_english()
    d = os.path.join(HERE, "srv")
    p = os.path.join(d, l.code + ".txt")
    old = {}
    if os.path.exists(p):                   # a line a reviewer edited (marked "# reviewed" at its end) is kept as it is
        for line in open(p, encoding="utf-8"):
            if " => " in line and line.rstrip().endswith("# reviewed"):
                old[line.split(" => ", 1)[0].strip()] = line.rstrip("\n")
    lines = ["# Server texts in %s - machine translation (%s, tools/loc/translate.py --surface srv), NOT REVIEWED unless a line ends" % (l.name, MODEL),
             "# in '# reviewed'. key => text; {name} placeholders as in the English. Then: python tools/loc/gen_srv.py", ""]
    n = 0
    for key, (e, _) in en.items():
        if key in old:
            lines.append(old[key])
            n += 1
            continue
        c = cache.get(khash(e))
        if c:
            lines.append("%s => %s" % (key, c["tr"].replace("\n", " ")))
            n += 1
    os.makedirs(d, exist_ok=True)
    open(p, "w", encoding="utf-8", newline="\n").write("\n".join(lines) + "\n")
    print("translate: tools/loc/srv/%s.txt: %d of %d texts" % (l.code, n, len(en)))


def write_launcher(l, cache):
    if l.code in LAUNCHER_HAND:
        return
    p = os.path.join(LAUNCHER_I18N, {"lgame": "game-", "ticker": "ticker-"}.get(SURFACE, "") + l.code + ".json")
    out = json.load(open(p, encoding="utf-8")) if os.path.exists(p) else {}
    n = 0
    for _, k in surface_catalog():
        c = cache.get(khash(k))
        if c and k not in out:
            out[k] = c["tr"]
            n += 1
    json.dump(out, open(p, "w", encoding="utf-8", newline="\n"), ensure_ascii=False, indent=1)
    print("translate: release/launcher/src/i18n/%s: %d strings (%d new)" % (os.path.basename(p), len(out), n))


def write_clan(l, cache):
    """tools/clanloc-rs/data/<code>.txt: the translations in the order of en.txt (an empty line = none yet)"""
    rows = clan_rows()
    bare = lambda t: not re.search(r"\w", CLAN_CHECK.sub("", t))              # "{A}, {B}." is the same in every language
    out = [(cache.get(khash(t)) or {}).get("tr", "") or (t if bare(t) else "") for _k, t in rows]
    open(os.path.join(CLAN_DATA, l.code + ".txt"), "w", encoding="utf-8", newline="\n").write("".join(x + "\n" for x in out))
    print("translate: tools/clanloc-rs/data/%s.txt: %d of %d" % (l.code, sum(1 for x in out if x), len(out)))


def cmd_write(a):
    for l in a.langs:
        cache = load_cache(l.code)
        if not cache:
            continue
        if SURFACE == "srv":
            write_srv(l, cache)
            continue
        if SURFACE == "clan":
            write_clan(l, cache)
            continue
        if SURFACE in LAUNCHER_SURF:
            write_launcher(l, cache)
            continue
        hk, nd = human_keys(l.code), nd_keys()
        by = {}
        for g, k in catalog():
            e = cache.get(khash(k))
            if e and k not in nd and k.replace("%u", "%d") not in hk:
                by.setdefault(g, []).append((k, e["tr"]))
        d = os.path.join(HERE, l.code)
        os.makedirs(d, exist_ok=True)
        lines = ["# Machine translation (%s, tools/loc/translate.py) - NOT REVIEWED YET. Reviewers: correct a line here, or move it into" % MODEL,
                 "# a hand-made file of this folder (a key defined there wins and is never sent again). Regenerated by translate.py write.", ""]
        n = 0
        for g, rows in by.items():
            lines.append("## " + g)
            for k, tr in rows:
                lines.append("%s => %s" % (k.replace("\n", "\\n"), tr.replace("\n", "\\n")))
                n += 1
            lines.append("")
        open(os.path.join(d, OUT_FILE), "w", encoding="utf-8", newline="\n").write("\n".join(lines))
        print("translate: tools/loc/%s/%s: %d lines" % (l.code, OUT_FILE, n))
    print("  then: python tools/loc/gen_loc.py   (and python tools/loc/loc_check.py)")


def cmd_plan(a):
    tot_req = tot_in = tot_out = 0
    for l in a.langs:
        rows = pending(l.code, a.limit)
        reqs = requests_for(l, rows) if rows else []
        sys_tok = len(system_prompt(l)) // 3 if reqs else 0
        src = sum(len(source_form(k)[0]) for _, k in rows)
        t_in = sys_tok * len(reqs) + src // 3 + 60 * len(rows)
        t_out = int(src / 3 * 1.6) + 15 * len(rows)
        tot_req += len(reqs); tot_in += t_in; tot_out += t_out
        print("%-8s %5d keys  %3d requests  ~%7d in / %6d out tokens" % (l.code, len(rows), len(reqs), t_in, t_out))
        if a.show and reqs:
            cid, params, items = reqs[0]
            print("---- system (%d chars) ----\n%s\n---- user ----\n%s\n----" % (len(params["system"][0]["text"]), params["system"][0]["text"][:3000],
                                                                                params["messages"][0]["content"][:3000]))
    # the system prompt repeats per request: after the first one it is mostly cache reads
    cost = (tot_in * PRICE_CACHE_READ + tot_out * PRICE_OUT) / 1e6 / 2
    worst = (tot_in * PRICE_IN + tot_out * PRICE_OUT) / 1e6 / 2
    print("total: %d requests, ~%d input / %d output tokens: about $%.2f with the prompt cached, $%.2f without (batch price)" %
          (tot_req, tot_in, tot_out, cost, worst))


def cmd_status(a):
    for b in load_batches():
        print("%s  %s  %d requests  %s" % (b["id"], b["created"], len(b["requests"]), "collected" if b["collected"] else "OPEN"))


def main():
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument("cmd", choices=("plan", "submit", "repair", "collect", "write", "status"))
    ap.add_argument("--lang", default="all", help="mod codes (tools/loc/langs.py), comma separated, or all (the 24 targets)")
    ap.add_argument("--limit", type=int, help="at most N keys per language (dry runs)")
    ap.add_argument("--key-file", help="file holding the Anthropic API key (never printed)")
    ap.add_argument("--sync", action="store_true", help="plain requests instead of a batch (small runs)")
    ap.add_argument("--batch", help="collect only this batch id")
    ap.add_argument("--wait", action="store_true", help="collect: wait until the batches end")
    ap.add_argument("--cap", type=float, default=20.0, help="submit: never let the total spent pass this many dollars (default 20)")
    ap.add_argument("--show", action="store_true", help="plan: print the first request of each language")
    ap.add_argument("--surface", default="ext", choices=("ext", "srv", "launcher", "lgame", "ticker", "clan"),
                    help="ext = the in-game text (default), srv = the server's texts, launcher = the launcher's strings, lgame = the game names "
                         "in the launcher that the in-game table lacks (after gen-i18n.py), ticker = its camp ticker lines, clan = the server's clan journal (after clan_units.py)")
    a = ap.parse_args()
    global SURFACE
    SURFACE = a.surface
    if hasattr(sys.stdout, "reconfigure"):
        sys.stdout.reconfigure(encoding="utf-8", errors="replace")
    a.langs = langs.TARGETS if a.lang == "all" else [langs.get(x.strip()) for x in a.lang.split(",") if x.strip()]
    a.langs = [l for l in a.langs if l.code not in SOURCE_LANGS or a.lang != "all"]
    run = {"plan": cmd_plan, "submit": cmd_submit, "repair": cmd_repair, "collect": cmd_collect, "write": cmd_write, "status": cmd_status}
    try:
        run[a.cmd](a)
    except Exception as e:
        if type(e).__module__.split(".")[0] != "anthropic":
            raise
        # no traceback: the status and the API's own message are all there is to know
        body = getattr(e, "body", None)
        why = body.get("error", {}).get("message", "") if isinstance(body, dict) and isinstance(body.get("error"), dict) else ""
        raise SystemExit("translate: API error %s %s: %s" % (type(e).__name__, getattr(e, "status_code", ""), why)) from None


if __name__ == "__main__":
    main()
