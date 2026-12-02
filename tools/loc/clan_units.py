#!/usr/bin/env python3
"""The English of the clan journal as translatable units: tools/daemon-rs/data/clan_tables.json (the clan code's text tables) -> tools/clanloc-rs/data/en.txt,
names.txt, alias.txt.  Run it again after the tables change; translations are kept by their English text (tools/loc/translate.py --surface clan).

  en.txt     one unit per line:  <kind> TAB <English>    kind U = a sentence or a title, P = a phrase that fills a {slot} (an item, a place, an illness ...)
  alias.txt  <1-based line of en.txt> TAB <another English wording of the same unit> ("they" conjugation of a "{A_he} walks" sentence)
  names.txt  <survivor name> TAB <m | f | n>

The daemon builds the English text as always; tools/clanloc-rs recognises each sentence of it by these units and puts the translation in its place.
--check: write nothing, fail when a file is out of step with the tables (tools/tests/test_clan_loc.py)."""
import json
import os
import re
import sys

HERE = os.path.dirname(os.path.abspath(__file__))
TABLES = os.path.join(HERE, "..", "daemon-rs", "data", "clan_tables.json")
OUT = os.path.join(HERE, "..", "clanloc-rs", "data")
SPLIT = re.compile(r"(?<=[.!?…])([\"')]*)\s+(?=[A-Z\"'(0-9{])")


def plain(x):
    """the JSON's {"$d": [[k, v], ..]} / {"$s": [..]} wrappers as dict / list"""
    if isinstance(x, dict):
        if "$d" in x:
            return {json.dumps(k): plain(v) for k, v in x["$d"]}
        if "$s" in x:
            return list(x["$s"])
        return {k: plain(v) for k, v in x.items()}
    return [plain(v) for v in x] if isinstance(x, list) else x


def sentences(t):
    """the sentences of a template (the runtime splits the finished text the same way)"""
    out, i = [], 0
    for m in SPLIT.finditer(t):
        out.append(t[i:m.end(1)].strip())
        i = m.end()
    out.append(t[i:].strip())
    return [s for s in out if s]


IRREGULAR = {"is": "are", "was": "were", "has": "have", "does": "do", "goes": "go"}
NOT_VERB = {"always", "perhaps", "afterwards", "towards", "besides", "sometimes", "thus", "upstairs", "downstairs", "this", "its", "as", "us", "across", "less", "unless"}


def they_fix(t):
    """the wording for a survivor who is "they" (clan_saga.they_fix)"""
    def sub(m):
        w = m.group(2)
        if w in IRREGULAR:
            return m.group(1) + " " + IRREGULAR[w]
        if w in NOT_VERB or not w.endswith("s") or w.endswith(("ss", "us")):
            return m.group(0)
        if w.endswith("ies") and len(w) > 5:
            return m.group(1) + " " + w[:-3] + "y"
        if w.endswith(("shes", "ches", "xes", "sses", "zes")):
            return m.group(1) + " " + w[:-2]
        return m.group(1) + " " + w[:-1]
    return re.sub(r"(\{[A-D]_[Hh]e\}) ([a-z]+)\b", sub, t)


SAME_AS = {"{D} has been gone {dgo}": "{D} has been {dgo}"}             # {dgo} is "gone 3 days": a table line that says "gone gone 3 days"
FIXED_SENTENCES = [
    "Nobody in the camp has seen one in years.", "{A} fell ill the day before.", "{A} fell ill {n} days earlier.", "{A} had been ill for a day.",
    "{A} had been ill for {n} days.", "{A} has been ill since yesterday.", "{A} has been ill for {n} days.", "{A} died {ago}.", "Last time on {map}: day {n}.",
    "Last time on {map}: day {n}, won.", "Last time on {map}: day {n}, lost.", "The haul before this one came in on day {n}.", "The last we buried: {list}.",
    "Still down: {list}.", "{n} of us are still here.", "The ledger goes on from day {n}.", "Where we stand.", "{E} attack", "Infected horde"]
FIXED_PHRASES = [
    "{n} people", "{n} days", "one day", "a day", "after {n} days", "after one day", "{n} days ago", "in {n} days", "in one day", "today", "yesterday", "once", "twice", "{n} times",
    "a win", "a loss", "a plain day", "again", "Someone", "sickness", "a sickness", "work", "one execution", "{n} executions", "one teammate",
    "{n} teammates", "one headshot", "{n} headshots", "one round", "{n} rounds", "one can", "{n} cans", "one unit", "{n} units", "{n} left", "none left", "gone {n} days", "gone since yesterday", "second", "third", "fourth", "fifth", "sixth", "seventh",
    "{A} (day {n})", "{A} (since day {n})", "one new person", "CAMP LOG", "STORY", "DAY {n}", "STEP {n}", "WEEK {n}", "Brother", "Sister", "Friend", "Command", "Wolf", "Scar", "Wolves", "Scars"]


def main():
    d = json.load(open(TABLES, encoding="utf-8"))

    def tab(m, n):
        return plain(d[m][n])
    texts, phrases = [], []
    tx, ph = texts.append, phrases.append

    # ---- sentences
    for rows in tab("clan_alife", "POOLS").values():
        for r in rows:
            tx(r[2])
    for r in tab("clan_alife", "REG").values():
        tx(r[3])
    for m in ("clan_arcs_text", "clan_arcs_text2"):
        for k in ("TEXT", "TEXT2"):
            if k in d[m]:
                for r in tab(m, k).values():
                    tx(r[0] + ".")
                    tx(r[2])
    for r in tab("clan_chronicle", "REG").values():
        tx(r[3])
    for rows in tab("clan_journal_text", "POOLS").values():
        for r in rows:
            tx(r[1])
    for rows in tab("clan_saga", "POOLS").values():
        for r in rows:
            tx(r[1])
    for k in ("LINES", "LINES_SICK"):
        for rows in tab("clan_story", k).values():
            for r in rows:
                tx(r[1])
    for r in tab("clan_story", "_RICH_ROWS"):
        tx(r[1])
    for k in ("_KID_PLAIN", "_SOLO_DEATH"):
        for r in tab("clan_story", k).values():
            tx(r[0])
    for m in ("clan_story_spores", "clan_story_pl", "clan_story_solo"):
        for r in tab(m, "ROWS"):
            tx(r[2])
    for k in ("TICKER_HUNGRY", "TICKER_SICK", "TICKER_HEALTHY", "TICKER_DEAD"):
        for r in tab("clan_story_data", k):
            tx(r)
    tx(d["clan_story_data"]["TICKER_RARE_SICK"])
    for r in tab("clan_status", "LINES")["en"].values():
        for s in (r if isinstance(r, list) else [r]):
            tx(s.replace("%s", "{A}"))
    for r in tab("clan_loot_data2", "SENT_EN"):
        tx(r.replace("{who}", "{A}").replace("{Loc}", "{loc}"))
    for r in tab("clan_loot_data2", "HOOKS"):
        tx(r[0])
    for r in tab("clan_loot_data2", "FLAVOR").values():
        for x in r:
            tx(x[0])
    for r in tab("clan_perks", "LINES").values():
        for x in r[0]:
            tx(x.replace("{n}", "{A}"))
    for r in tab("clan_chronicle", "HABIT_SHORT"):
        tx(r[0].replace("{his}", "{A_his}"))
    texts.extend(FIXED_SENTENCES)

    # ---- phrases
    for fk in tab("clan_alife_lex", "PLACES").values():
        for r in fk.values():
            ph(r[0])
    for k, i in (("GOODS", 1), ("PROJECTS", 1), ("GROUPS", 1), ("INJURIES", 0), ("KEEPS", 0), ("JOBS", 1), ("SKILLS", 1), ("ORIGINS", 1)):
        for r in tab("clan_alife_lex", k).values():
            ph(r[i])
    for r in tab("clan_alife_lex", "PROG").values():
        ph(r[0])
    for r in tab("clan_alife_lex", "SEASONS"):
        ph(r[0])
    for r in tab("clan_alife", "TRAIT_LABEL").values():
        ph(r[0])
    for k in ("SPOTS", "TASKS", "PLACES", "WISHES"):
        for r in tab("clan_arcs_text", k):
            ph(r[0])
    for r in tab("clan_arcs_text", "KEEPS").values():
        ph(r[0])
    for r in tab("clan_arcs_text", "REL").values():
        ph(r["m"][0])
        ph(r["f"][0])
    for r in tab("clan_chronicle", "PASTS"):
        ph(r[2])
    for r in tab("clan_chronicle", "TEMPER_LABEL").values():
        ph(r[0])
    for r in tab("clan_chronicle", "WHENS"):
        ph(r[0])
    for r in tab("clan_chronicle", "USE").values():
        ph(r[1])
        ph("{n} " + r[2])
        ph(r[2])
        if r[1].startswith("a "):
            ph("the " + r[1][2:])
    for r in tab("clan_chronicle", "KEEP").values():
        ph(r[0])
    for short in tab("clan_chronicle_maps", "EN_SHORT").values():
        ph(short)
    for m in tab("clan_chronicle_maps", "PL"):
        ph(m)
    for r in tab("clan_journal_text", "CAPTIONS").values():
        ph(r)
    for r in tab("clan_journal_text", "EVENT_NAMES"):
        ph(r)
    for r in tab("clan_journal_text", "LACK").values():
        ph(r)
    for it in tab("clan_loot", "ITEMS").values():
        ph("%s %s" % ("an" if it["en1"][:1].lower() in "aeiou" else "a", it["en1"]))
        if it["enn"] != "-":
            ph("{n} " + it["enn"])
            ph(it["enn"])
    for r in tab("clan_loot", "CONDS"):
        ph("%s %s {item}" % ("an" if r[0][:1].lower() in "aeiou" else "a", r[0]))
        ph("{n} %s {items}" % r[0])
    for rows in tab("clan_loot_data2", "MICRO").values():
        for r in rows:
            ph(r[0])
    ph("{loc}, near {place}")
    for r in tab("clan_loot_data2", "NOTES"):
        ph(r[0])
    for r in tab("clan_perks", "ITEM").values():
        ph(r[0])
    for fk in tab("clan_saga", "CAMPS").values():
        for r in fk:
            ph(r)
    maps = list(tab("clan_saga_data", "MAPS").values()) + [tab("clan_saga_data", "GENERIC")]
    for mv in maps:
        for p in mv["places"]:
            ph(p)
        for kind, a in mv["air"]:
            ph(("the smell of " if kind == "s" else "the sound of ") + a)
            ph(a)
    for k in ("SITES", "CLOTHS", "CAUSES", "POSSESSIONS"):
        for r in tab("clan_saga_data", k):
            ph(r)
    for r in tab("clan_saga_data", "POSSESSIONS"):
        ph(re.sub(r"^(a|an) ", "the ", r))
    for r in tab("clan_saga_data", "JOBS").values():
        ph(r)
    for r in tab("clan_saga_data", "FEARS"):
        ph(r[0])
        ph(r[1])
    for r in tab("clan_saga_data", "WEAPONS").values():
        ph(r[0])
        ph(r[1])
    for k, r in tab("clan_story_data", "ROLES").items():
        ph(k)
        ph(r[0])
        ph(r[1])
    for r in tab("clan_story_data", "ILLNESS").values():
        ph(r[0])
        ph(r[1])
        ph(r[2])
    for fk in tab("clan_story_data", "FACTION").values():
        ph(fk["plural"])
        ph(fk["leader"])
        for x in fk["places"]:
            ph(x)
        ph("the " + fk["enemies"])
    for r in tab("clan_story_data", "INFECTED"):
        ph(r)
        ph(r + "s")
        ph("a " + r)
        ph("two " + r + "s")
    for r in tab("clan_story_pl", "AGO"):
        ph(r)
    for r in tab("clan_story", "NUMW"):
        ph(r)
    phrases.extend(FIXED_PHRASES)
    for k in ("STATE_WORD", "STATE_WORD2", "BOND_WORD"):
        for r in tab("clan_ingame", k)["en"].values():
            ph(r)
    for k in ("CAP", "ARC_TAG", "SAGA_TAG", "DIARY_TAG"):
        for r in tab("clan_ingame", k).values():
            ph(r)
    for r in tab("clan_ingame", "CAT_LABEL")["en"]:
        ph(r)
    for r in tab("clan_chronicle", "BOND_LABEL")["en"].values():
        ph(r)
    for r in tab("clan_story_pl", "MORALE"):
        ph(r)

    seen, out = set(), []

    def add(kind, s):
        s = re.sub(r"\s+", " ", s).strip()
        s = s.replace("_him}self", "_himself}")
        key = (kind, s.rstrip(".").lower() if kind == "U" else s.lower())
        if s and key not in seen:
            seen.add(key)
            out.append((kind, s))
    for t in texts:
        for s in sentences(t):
            if s.rstrip(".") not in SAME_AS:
                add("U", s)
    n_u = len(out)
    for p in phrases:
        add("P", p)
    check = "--check" in sys.argv[1:]
    os.makedirs(OUT, exist_ok=True)

    def write(f, lines):
        if check:
            if open(os.path.join(OUT, f), encoding="utf-8").read() != "".join(x + "\n" for x in lines):
                raise SystemExit("clan_units: tools/clanloc-rs/data/%s is out of step with the clan tables: run tools/loc/clan_units.py" % f)
            return
        with open(os.path.join(OUT, f), "w", encoding="utf-8", newline="\n") as h:
            h.write("".join(x + "\n" for x in lines))
    write("en.txt", ["%s\t%s" % x for x in out])
    al = [(i + 1, they_fix(s)) for i, (_k, s) in enumerate(out) if they_fix(s) != s]
    fears = {r[1] for r in tab("clan_saga_data", "FEARS")}                # "flinches at ..." after "they": "flinch at ..."
    al += [(i + 1, they_fix("{A_he} " + s)[len("{A_he} "):]) for i, (k, s) in enumerate(out) if k == "P" and s in fears]
    line = {s: i + 1 for i, (_k, s) in enumerate(out)}
    al += [(line[b], a) for a, b in SAME_AS.items()]
    write("alias.txt", ["%d\t%s" % x for x in al])
    sd = d["clan_story_data"]
    fem, neu = set(plain(sd["FEMALE_2013"])), set(plain(sd["NEUTRAL_2013"]))
    names = {}
    for n in sd["FIRST_2013"]:
        names.setdefault(n, "f" if n in fem else "n" if n in neu else "m")
    for k in ("EXTRA_WLF", "EXTRA_SERA"):
        for n, g in sd[k]:
            names.setdefault(n, g)
    for n in sd["LAST_2013"] + d["clan_loot_data2"]["NAMES"]:
        names.setdefault(n, "n")
    write("names.txt", ["%s\t%s" % x for x in sorted(names.items())])
    print("clan_units: %d sentences, %d phrases, %d chars, %d aliases, %d names" % (n_u, len(out) - n_u, sum(len(s) for _, s in out), len(al), len(names)))


if __name__ == "__main__":
    main()
