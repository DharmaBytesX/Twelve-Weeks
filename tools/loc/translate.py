"""Machine-translate our English UI text into every language of the game (first pass; native speakers review it after).

  python tools/loc/translate.py plan    [--lang fr,de|all] [--limit N] [--show]   what would be sent (no API call): keys, requests, tokens, cost
  python tools/loc/translate.py submit  [--lang ..] [--limit N] --key-file PATH [--sync]
                                         send the pending keys: a Message Batch (default, half price) or, with --sync, plain requests
                                         (small dry runs: --lang fr --limit 20 --sync)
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
PROMPT_VERSION = 1           # bump when the prompt changes in a way that should re-translate everything
CHUNK = 40                   # strings per request
OUT_FILE = "80-machine.txt"
SOURCE_LANGS = ("pl",)       # hand-made languages whose files define the English catalog (keys + groups)
STATE = os.path.join(ndtext.LOCAL, "tcache")
BATCHES = os.path.join(STATE, "batches.json")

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
LAUNCHER_HAND = ("pl", "es")
SURFACE_GROUP = {"srv": "Server message shown to one player in the game (a toast or a kick box)",
                 "launcher": "The game's launcher window (desktop app: play, update, clan, loadout, settings, news)"}


def _srv_english():
    import gen_srv
    return gen_srv.english()


def surface_catalog():
    if SURFACE == "srv":
        return [(SURFACE_GROUP["srv"], en) for en, _ in _srv_english().values()]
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
    if SURFACE == "launcher":
        p = os.path.join(LAUNCHER_I18N, code + ".json")
        return set(json.load(open(p, encoding="utf-8"))) if code in LAUNCHER_HAND and os.path.exists(p) else set()
    keys = set()
    for f in sorted(glob.glob(os.path.join(HERE, code, "*.txt"))):
        if os.path.basename(f) == OUT_FILE:
            continue
        for line in open(f, encoding="utf-8").read().split("\n"):
            if " => " in line and not line.startswith("#"):
                keys.add(locdata._un(line.split(" => ", 1)[0]).strip().replace("%u", "%d"))
    return keys


def khash(key):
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
    if (SURFACE == "launcher" and code in LAUNCHER_HAND) or (SURFACE == "srv" and code == "pl"):
        return []
    cache, hk, nd = load_cache(code), human_keys(code), nd_keys()
    out = []
    for g, k in surface_catalog():
        if k in nd or k.replace("%u", "%d") in hk or khash(k) in cache or not re.search(r"[A-Za-z]{2}", k):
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
        "that appears there. Do not invent another name for a listed term." % lang.name,
    ]
    if SURFACE == "ext":
        t += [
            "- {1} {2} ... are values filled in at run time (numbers or names). Keep each one exactly once (unless the English uses it "
            "only as an English plural ending, see below); you may move them to fit the grammar.",
            "- A {N} that directly follows a word (\"Point{2}\", \"round{2}\") is the English plural ending \"s\": drop it and use a plural form instead.",
            "- Plural forms: where the word next to number {N} must agree with it, write {N|%s} - the %s forms of that word for the number "
            "in this order (example: \"{1} {1|%s}\"). %s" % (forms, lang.name, "|".join("form-" + f for f in lang.forms),
                                                             "This language has no plural forms: never write {N|...}." if lang.plural == 5 else ""),
        ]
    else:
        t += [
            "- {name} placeholders ({v}, {n}, {size}, {name!} ...) are values filled in at run time. Keep every one exactly as written (same name, "
            "same marks); you may move them to fit the grammar. Never translate the name inside the braces.",
            "- Plural forms: where a word must agree with the number {n}, write {n|%s} - the %s forms of that word in this order (an English "
            "{n|..} template: give your language's forms). %s" % (forms, lang.name,
                                                                "This language has no plural forms: never write {n|...}." if lang.plural == 5 else ""),
        ]
    t += [
        "- Keep rich-text tags (<font ...>, </font>, |icon|), the text \\n (a line break) and leading / trailing spaces exactly as in the English.",
        "- Keep as they are: Twelve Weeks, THE LAST OF US, player and clan names, key names (E, Esc, F1, LMB), weapon model names "
        "(SPECTER, ENFORCER, EL DIABLO, MPX5, VEPR, GALIL), WLF, file names, numbers.",
        "- The translation should not be much longer than the English (UI space is limited): prefer the shorter natural wording.",
        "- Each string comes with its screen (group). Translate the meaning for that screen.",
        "- Answer with one item per input id, the translation only.",
        "",
        "Term list (English => the game's official %s):" % lang.name,
    ]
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


def requests_for(lang, rows):
    """[(custom_id, params, [(id, group, key)])] in chunks of CHUNK"""
    sysp = system_prompt(lang)
    out = []
    for i in range(0, len(rows), CHUNK):
        part = rows[i:i + CHUNK]
        items = [("s%d" % (j + 1), g, k) for j, (g, k) in enumerate(part)]
        user = json.dumps([{"id": sid, "group": g, "en": source_form(k)[0]} for sid, g, k in items], ensure_ascii=False, indent=0)
        params = {
            "model": MODEL,
            "max_tokens": 16000,
            "system": [{"type": "text", "text": sysp, "cache_control": {"type": "ephemeral"}}],
            "messages": [{"role": "user", "content": "Translate these strings into %s:\n%s" % (lang.name, user)}],
            "output_config": {"effort": "low", "format": {"type": "json_schema", "schema": SCHEMA}},
        }
        cid = "%s%s-%d-%s" % ("" if SURFACE == "ext" else SURFACE[0] + "-", lang.cid, i // CHUNK, hashlib.sha1(user.encode("utf-8")).hexdigest()[:8])
        out.append((cid, params, items))
    return out


# ---------------------------------------------------------------- checks

def check(lang, key, tr):
    """'' = fine, else the reason the translation is rejected"""
    import loc_check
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
        key = open(key_file, encoding="utf-8").read().strip()
        if not key:
            raise SystemExit("translate: the key file is empty")
    elif not os.environ.get("ANTHROPIC_API_KEY"):
        raise SystemExit("translate: give --key-file PATH (or set ANTHROPIC_API_KEY)")
    return anthropic.Anthropic(api_key=key) if key else anthropic.Anthropic()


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
    c = client(a.key_file)
    if a.sync:
        for l, reqs in todo:
            cache, rej, n = load_cache(l.code), [], 0
            for cid, params, items in reqs:
                msg = c.messages.create(**params)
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
    bs.append({"id": b.id, "created": time.strftime("%Y-%m-%d %H:%M"), "requests": meta, "collected": False})
    save_batches(bs)
    print("translate: batch %s sent: %d requests, %d strings, %s" % (b.id, len(reqs), sum(len(m["items"]) for m in meta.values()),
                                                                    ", ".join(l.code for l, _ in todo)))
    print("  then: python tools/loc/translate.py collect --key-file <path> --wait")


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
        caches, rej, n = {}, {}, {}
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
    p = os.path.join(LAUNCHER_I18N, l.code + ".json")
    out = json.load(open(p, encoding="utf-8")) if os.path.exists(p) else {}
    n = 0
    for _, k in surface_catalog():
        c = cache.get(khash(k))
        if c and k not in out:
            out[k] = c["tr"]
            n += 1
    json.dump(out, open(p, "w", encoding="utf-8", newline="\n"), ensure_ascii=False, indent=1)
    print("translate: release/launcher/src/i18n/%s.json: %d strings (%d new); game names: python release/launcher/scripts/gen-i18n.py %s"
          % (l.code, len(out), n, l.code))


def cmd_write(a):
    for l in a.langs:
        cache = load_cache(l.code)
        if not cache:
            continue
        if SURFACE == "srv":
            write_srv(l, cache)
            continue
        if SURFACE == "launcher":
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
    ap.add_argument("cmd", choices=("plan", "submit", "collect", "write", "status"))
    ap.add_argument("--lang", default="all", help="mod codes (tools/loc/langs.py), comma separated, or all (the 24 targets)")
    ap.add_argument("--limit", type=int, help="at most N keys per language (dry runs)")
    ap.add_argument("--key-file", help="file holding the Anthropic API key (never printed)")
    ap.add_argument("--sync", action="store_true", help="plain requests instead of a batch (small runs)")
    ap.add_argument("--batch", help="collect only this batch id")
    ap.add_argument("--wait", action="store_true", help="collect: wait until the batches end")
    ap.add_argument("--show", action="store_true", help="plan: print the first request of each language")
    ap.add_argument("--surface", default="ext", choices=("ext", "srv", "launcher"),
                    help="ext = the in-game text (default), srv = the server's texts, launcher = the launcher's strings")
    a = ap.parse_args()
    global SURFACE
    SURFACE = a.surface
    if hasattr(sys.stdout, "reconfigure"):
        sys.stdout.reconfigure(encoding="utf-8", errors="replace")
    a.langs = langs.TARGETS if a.lang == "all" else [langs.get(x.strip()) for x in a.lang.split(",") if x.strip()]
    a.langs = [l for l in a.langs if l.code not in SOURCE_LANGS or a.lang != "all"]
    {"plan": cmd_plan, "submit": cmd_submit, "collect": cmd_collect, "write": cmd_write, "status": cmd_status}[a.cmd](a)


if __name__ == "__main__":
    main()
