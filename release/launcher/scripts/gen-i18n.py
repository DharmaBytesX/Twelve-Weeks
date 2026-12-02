"""Builds src/i18n/game-<code>.json: the text of the game data the launcher shows (skill / weapon / class / mission / booster names and
descriptions) in one language, taken from the mod's own table tools/loc/<code>/*.txt ("EN => text" lines, {1} {2} placeholders) - the same
strings the in-game GEAR UP shows.  Run from release/launcher:
    python scripts/gen-i18n.py            Polish (game-pl.json)
    python scripts/gen-i18n.py fr pt-BR   those languages (every code with a tools/loc/<code> folder: --all)
Prints the strings of src/gamedata.js that have no line yet (for Polish those must be added to src/i18n/pl.json by hand)."""
import glob, json, os, re, sys
HERE = os.path.dirname(os.path.abspath(__file__))
SRC_ROOT = os.environ.get("T2R_SRC_ROOT") or os.path.join(HERE, "..", "..", "..")   # T2R_SRC_ROOT: as gen-gamedata.py
_args = [a for a in sys.argv[1:] if not a.startswith("-")]
if "--all" in sys.argv:
    _args = sorted(os.path.basename(os.path.dirname(f)) for f in glob.glob(os.path.join(SRC_ROOT, "tools", "loc", "*", "*.txt")))
    _args = sorted(set(a for a in _args if a not in ("srv", "en")))
CODES = _args or ["pl"]
if len(CODES) > 1:
    import subprocess
    sys.exit(max(subprocess.call([sys.executable, os.path.abspath(__file__), c]) for c in CODES))
CODE = CODES[0]
LOC = os.path.join(SRC_ROOT, "tools", "loc", CODE)
loc = {}
for f in sorted(glob.glob(os.path.join(LOC, "*.txt"))):
    for line in open(f, encoding="utf-8"):
        line = line.rstrip("\n")
        if not line or line.startswith("##") or " => " not in line:
            continue
        en, tr = line.split(" => ", 1)
        loc.setdefault(en, tr)
def norm(s):
    return s.replace("|gen:flashlight|", "the mark button").replace("|gen:jump|", "jump").replace("  ", " ").strip()
nloc = {norm(k): v for k, v in loc.items()}
g = open(os.path.join(HERE, "..", "src", "gamedata.js"), encoding="utf-8").read()
G = json.loads(g[g.index("= ") + 2: g.rindex(";")])
need = []
for s in G["skills"]:
    need += [s["name"]] + s["desc"]
for slot in G["weapons"].values():
    for w in slot:
        need += [w["name"], w["desc"]]
for c in G["classes"]:
    need += [c["name"], c["desc"]]
need += [m["name"] for m in G["missions"].values()] + list(G["boosters"].values())
out, missing = {}, []
for s in need:
    k = norm(s)
    if k in nloc:
        out[s] = re.sub(r"\{(\d)\}", r"{\1}", nloc[k])
    elif s.upper() in nloc:
        out[s] = nloc[s.upper()]
    else:
        missing.append(s)
# a few terms of the clan screens / GEAR UP the launcher reuses verbatim
for k in ("GEAR UP", "NOTHING", "Nothing", "No Small Firearm", "No Large Firearm", "No Purchasable", "RATE OF FIRE:", "RELOAD SPEED:", "DAMAGE:", "ACCURACY:", "EQUIPPED", "SELECT", "BACK", "CONFIRM",
          "WLF", "SERAPHITES", "HEALTHY: %d", "HUNGRY: %d", "SICK: %d", "NEEDED PER DAY:", "%d SURVIVORS", "WEEK %d: DAY %d", "RESET LOADOUT", "CUSTOM LOADOUT %d", "NOT ENOUGH POINTS",
          "Spend your loadout points elsewhere.", "QUIT", "OPTIONS", "LOADING"):
    if k in loc:
        out[k] = re.sub(r"\{(\d)\}", r"{\1}", loc[k])
for slot in G["weapons"].values():                      # "SUPPRESSED HUNTING RIFLE": the game's own line when it has one
    for w in slot:
        if w["supIcon"]:
            k = "SUPPRESSED " + w["name"]
            if k in loc: out[k] = loc[k]
# a string the Polish table no longer has keeps the line the launcher shipped before (the game shows English for it then)
_prev = os.path.join(HERE, "..", "src", "i18n", "game-%s.json" % CODE)
if os.path.exists(_prev):
    _old = json.load(open(_prev, encoding="utf-8"))
    for m in list(missing):
        if m in _old: out[m] = _old[m]; missing.remove(m)
    for m in _old:                                      # lines only the launcher shows (translate.py --surface lgame) stay
        out.setdefault(m, _old[m])
ROMAN = ["", "I", "II", "III"]
for s in G["skills"]:                                   # "JACK OF ALL TRADES II" rows
    if s["name"] in out:
        for k in range(1, s["levels"] + 1):
            out["%s %s" % (s["name"], ROMAN[k])] = "%s %s" % (out[s["name"]], ROMAN[k])
os.makedirs(os.path.join(HERE, "..", "src", "i18n"), exist_ok=True)
json.dump(out, open(os.path.join(HERE, "..", "src", "i18n", "game-%s.json" % CODE), "w", encoding="utf-8"), ensure_ascii=False, indent=1)
print("game-%s.json:" % CODE, len(out), "game strings;", len(missing), "missing:")
for m in missing:
    print("  -", m)
