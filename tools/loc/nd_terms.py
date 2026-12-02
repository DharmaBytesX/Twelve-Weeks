"""The game's own wording per language (weapons, items, crafting, skills, actions, multiplayer menu, factions) for the translator.

  python tools/loc/nd_terms.py            -> tools/local/loc/terms/<code>.json for every target language (outside git: game text)
  python tools/loc/nd_terms.py --show fr  print the French list

A term = a short English text of the game (at most 4 words / 32 characters, no markup) from the name categories below (by the text id's
name in text2/sid-lookup), plus every game text whose English equals one of our catalog keys. Per language the term's translation is
the most common one among the ids with that English text. translate.py puts the list into the prompt so our translations use the
official names ("Molotov", "Trap Mine", "Seraphites" ... as the game calls them in that language). TLOU2 has no Factions modes, so
our mode names (Supply Raid, Survivors ...) are not in it: they are translated, then reviewed by native speakers."""
import json
import os
import re
import sys
from collections import Counter, defaultdict

HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, HERE)
import langs  # noqa: E402
import locdata  # noqa: E402
import ndtext  # noqa: E402

OUT = os.path.join(ndtext.LOCAL, "terms")
# text id name -> category (first match wins); ids whose name matches SKIP are descriptions / tutorials, not names
CATS = [
    ("weapon", re.compile(r"^(INPUT_WEAPON_|MENU_WEAPON_|HUD_WEAPON_|PICKUP_.*(RIFLE|PISTOL|SHOTGUN|BOW|REVOLVER|SMG|LAUNCHER|THROWER))")),
    ("item", re.compile(r"^(HUD_PICKUP_|PICKUP_)")),
    ("crafting", re.compile(r"^(HUD_CRAFTING_|HUD_WORKBENCH_)")),
    ("skill", re.compile(r"^(HUD_UPGRADE_|ROGUE_TRAIT_)")),
    ("action", re.compile(r"^(INPUT_GEN_|INPUT_MENU_|MENU_PROMPT_)")),
    ("multiplayer", re.compile(r"^(MENU_MULTIPLAYER|MENU_MP_|HUD_SCORE_)")),
    ("menu", re.compile(r"^(MENU_TITLE_|MENU_SCREEN_|MENU_CONFIRM_)")),
]
SKIP = re.compile(r"(DESC|DESCRIPTION|TUTORIAL|_TTS|_TOK\d|HINT|TEXT$|_BODY|_INFO)")
FACTIONS = ("WLF", "Washington Liberation Front", "Seraphites", "Seraphite", "Scars", "Wolves", "Fireflies", "Firefly", "Rattlers",
            "Infected", "Clicker", "Runner", "Stalker", "Shambler", "Bloater")
MARKUP = re.compile(r"[<>|\[\]{}\\%]")
MAX_WORDS, MAX_CHARS = 4, 32


def short(t):
    t = t.strip()
    return t and len(t) <= MAX_CHARS and len(t.split()) <= MAX_WORDS and not MARKUP.search(t) and "\n" not in t


def collect():
    tabs = ndtext.tables()
    names = ndtext.names()
    eng = {sid: t.decode("utf-8", "replace") for sid, t in tabs["eng"].items()}
    keys = set()
    for code in locdata.codes() or ["pl"]:
        keys |= {k.strip().lower() for _, k, _, _, _ in locdata.load(code)}
    fac = {f.lower() for f in FACTIONS}
    picked = defaultdict(list)      # English (as the game writes it, first seen) -> [(sid, category)]
    canon = {}
    for sid, t in eng.items():
        if not short(t):
            continue
        n = names.get(sid, "")
        low = t.strip().lower()
        cat = None
        if low in fac:
            cat = "faction"
        elif low in keys:
            cat = "ours"
        elif not SKIP.search(n):
            cat = next((c for c, rx in CATS if rx.search(n)), None)
        if not cat:
            continue
        canon.setdefault(low, t.strip())
        picked[low].append((sid, cat))
    return tabs, canon, picked


def build(tabs, canon, picked, lang):
    tab = tabs[lang.engine]
    out = []
    for low in sorted(picked, key=lambda x: canon[x].lower()):
        ids = picked[low]
        c = Counter()
        for sid, _ in ids:
            tr = tab.get(sid, b"").decode("utf-8", "replace").strip()
            if tr and not MARKUP.search(tr):
                c[tr] += 1
        if not c:
            continue
        tr = c.most_common(1)[0][0]
        cats = sorted({cat for _, cat in ids})
        out.append({"en": canon[low], "tr": tr, "cat": "/".join(cats)})
    return out


# terms where the game's only text with that English means something else (a storeroom, an untranslated label): the word to use instead
OVERRIDE = {("ru", "parts"): "Детали", ("ru", "supplies"): "Припасы", ("it", "supplies"): "Provviste", ("ja", "supplies"): "物資",
            ("ko", "supplies"): "보급품", ("fi", "supplies"): "Tarvikkeet", ("sv", "supplies"): "Förnödenheter"}


def load(code):
    """the term list of a language, [] when nd_terms.py has not been run on this machine"""
    p = os.path.join(OUT, "%s.json" % code)
    if not os.path.exists(p):
        return []
    return [dict(x, tr=OVERRIDE.get((code, x["en"].lower()), x["tr"])) for x in json.load(open(p, encoding="utf-8"))["terms"]]


# (older multiplayer texts use another form of address in some languages)
STYLE = re.compile(r"^(ROGUE_|HUD_UPGRADE_|MENU_WEAPON_|HUD_TUTORIAL|TUTORIAL|MENU_)")


def not_fragment(en):
    return en[:1].isupper() and en.endswith(".")


def style(code, n=30):
    """[(English, the game's text)]: up to n full sentences of the game that speak to the player, for the form of address and the tone"""
    lang = langs.get(code)
    try:
        tabs, names = ndtext.tables(), ndtext.names()
    except (OSError, KeyError, SystemExit):
        return []
    tab, out, seen = tabs.get(lang.engine, {}), [], set()
    for sid in sorted(tabs["eng"]):
        en = tabs["eng"][sid].decode("utf-8", "replace").strip()
        if not (30 <= len(en) <= 130) or MARKUP.search(en.replace("%", "")) or not not_fragment(en) or en in seen:
            continue
        if not re.search(r"\b(you|your)\b", en, re.I) or not STYLE.search(names.get(sid, "")):
            continue
        tr = tab.get(sid, b"").decode("utf-8", "replace").strip()
        if tr and tr != en and not MARKUP.search(tr.replace("%", "")):
            seen.add(en)
            out.append((en, tr))
    step = max(1, len(out) // n)
    return out[::step][:n]


def main():
    if "--show" in sys.argv:
        code = sys.argv[sys.argv.index("--show") + 1]
        for t in load(langs.get(code).code):
            print("%-12s %-34s %s" % (t["cat"], t["en"], t["tr"]))
        return
    tabs, canon, picked = collect()
    os.makedirs(OUT, exist_ok=True)
    for l in langs.TARGETS:
        terms = build(tabs, canon, picked, l)
        json.dump({"lang": l.code, "engine": l.engine, "terms": terms}, open(os.path.join(OUT, "%s.json" % l.code), "w", encoding="utf-8"),
                  ensure_ascii=False, indent=0)
    print("nd_terms: %d English terms -> %s/<code>.json for %d languages" % (len(picked), OUT, len(langs.TARGETS)))


if __name__ == "__main__":
    main()
