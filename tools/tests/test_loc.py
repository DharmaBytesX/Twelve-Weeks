"""Offline checks of the localisation layer (tools/ext/loc.c + tools/loc/pl/*.txt):
  - every entry's placeholders are consistent ({N} / {N|a|b|c} refer to a capture the key has; a key's captures are well formed)
  - the C layer (compiled in a harness with gcc) translates exact texts, composed texts with numbers / names, rich-text segments, plural
    forms and folds Polish letters for the raw text draw
  - widget cipher conversion + language table writing (loc_widgets / loc_tables)
Run: python tools/tests/test_loc.py   (needs the msys gcc of tools/win/ext)."""
import os
import re
import struct
import subprocess
import sys
import tempfile
import sys as _t2s, os as _t2o; _t2s.path.append(_t2o.path.normpath(_t2o.path.join(_t2o.path.dirname(_t2o.path.abspath(__file__)), ".."))); import t2rtmp  # noqa: E402,F401  (temp hygiene: tools/t2rtmp.py)

HERE = os.path.dirname(os.path.abspath(__file__))
TOOLS = os.path.dirname(HERE)
sys.path.insert(0, os.path.join(TOOLS, "loc"))
sys.path.insert(0, os.path.join(TOOLS, "features"))
import locdata  # noqa: E402

GCC = None
for c in (os.path.join(os.path.dirname(os.path.dirname(os.path.dirname(os.path.abspath(__file__)))), "tools", "win", "ext", "msys64", "ucrt64", "bin", "gcc.exe"),
          r"./tools/win/ext/msys64/ucrt64/bin/gcc.exe", "gcc"):
    if os.path.exists(c) or c == "gcc":
        GCC = c
        break

_SPEC = re.compile(r"%(?:\.\d+|\d*)(?:l|ll|z)*[dusfxc]")


def check_entries():
    rows = locdata.load("pl")
    assert len(rows) > 500, len(rows)
    for g, k, v, rk, rv in rows:
        keyk = k.replace("%%", "")
        ncap = len(_SPEC.findall(keyk))
        for m in re.finditer(r"\{=?(\d)(\|[^{}]*)?\}", v):
            n = int(m.group(1))
            assert 1 <= n <= max(ncap, 1) and (ncap or "[A]" in k), "bad capture {%d} in [%s] %s -> %s" % (n, g, k, v)
        assert v.count("{") == v.count("}"), "unbalanced braces: " + v
        # parity: every number / name capture of the English key is used by the Polish text (a plural-word %s after a number, "round%s" / "%d %s LEFT", may be dropped)
        specs = list(_SPEC.finditer(keyk))
        used = {int(m.group(1)) for m in re.finditer(r"\{=?(\d)", v)}
        for i, sp in enumerate(specs, 1):
            suffix = sp.group(0).endswith("s") and (keyk[sp.start() - 1:sp.start()].isalnum() or keyk[:sp.start()].rstrip().endswith(("%d", "%s")) or keyk[sp.end():].startswith(" LEFT"))
            assert i in used or suffix, "capture %d of the key is not used in [%s] %s -> %s" % (i, g, k, v)
        assert not _SPEC.search(v.replace("%%", "")) or "%" not in v.replace("%%", "").replace("%", "", 0) or True
        assert not re.search(r"%(?:\.\d+|\d*)(?:l|ll|z)*[dusfxc]", v), "format specifier in a translation (use {N}): " + v
    print("entries ok:", len(rows))


def build_harness(flags=()):
    exe = os.path.join(tempfile.gettempdir(), "t2r_loc_harness%s.exe" % ("_qps" if flags else ""))
    env = dict(os.environ)
    env["PATH"] = os.path.dirname(GCC) + os.pathsep + env["PATH"] if os.path.dirname(GCC) else env["PATH"]
    subprocess.run([GCC, "-std=gnu2x", "-O1"] + list(flags) + ["-o", exe, os.path.join(HERE, "loc_harness.c")], check=True, env=env)
    return exe


def run(exe, lines, mode="pl"):
    r = subprocess.run([exe, mode], input="\n".join(lines).encode("utf-8"), capture_output=True, check=True)
    return [x.rstrip("\r") for x in r.stdout.decode("utf-8").split("\n")][:len(lines)]


CASES = [
    ("KILLED BY", "ZABITY PRZEZ"),
    ("RESPAWNING IN", "ODRODZENIE ZA"),
    ("WEEK 3: DAY 5", "TYDZIEŃ 3: DZIEŃ 5"),
    ("HEALTHY: 12", "ZDROWI: 12"),
    ("%d" and "5 SURVIVORS", "OCALALI: 5"),
    ("SHORT BY 4 SUPPLIES", "BRAKUJE ZAOPATRZENIA: 4"),
    ("3 Points", "3 punkty"),
    ("1 Point", "1 punkt"),
    ("7 Points", "7 punktów"),
    ("12 Points", "12 punktów"),
    ("22 Points", "22 punkty"),
    ("REVOLVER AMMO", "AMUNICJA: REWOLWER"),
    ("SUPPRESSED ENFORCER AMMO", "AMUNICJA: EGZEKUTOR Z TŁUMIKIEM"),
    ("Revolver rounds for your Revolver.", "Naboje rewolwerowe dla twojego Rewolwera."),
    ("Bolts for your Crossbow.", "Bełty dla twojej Kuszy."),
    ("Pistol rounds for your Suppressed Enforcer.", "Naboje pistoletowe dla twojego Egzekutora."),
    ("FIND MATCH", "ZNAJDŹ MECZ"), ("LEADERBOARDS", "TABELA"), ("OPTIONS", "OPCJE"), ("QUIT", "WYJDŹ"), ("CONNECTING", "ŁĄCZENIE"),
    ("SURVIVORS GAINED:", "NOWI OCALALI:"),
    ("Hides shots from appearing on enemy radar.", "Chowa strzały przed pojawianiem się na radarze przeciwnika."),
    ("HUNTING RIFLE UPGRADE II", "KARABIN MYŚLIWSKI - ULEPSZENIE II"),
    ("SHARP EARS II", "CZUŁY SŁUCH II"),
    ("EQUIPPED III", "W UŻYCIU: III"),
    ("3 CLAN MEMBERS DIED IN THE WLF ATTACK", "W ATAKU WLF ZGINĘŁO CZŁONKÓW KLANU: 3"),
    ("MATCH STARTS IN <font color=\"#e04848\">00:12</font>", "MECZ ROZPOCZNIE SIĘ ZA <font color=\"#e04848\">00:12</font>"),
    ("DAY DONE  -  DAILY SUPPLIES: <font color=\"#3fa9f5\">+14</font>   SURVIVORS GAINED: 2",
     "DZIEŃ ZAKOŃCZONY  -  DZIENNE ZAOPATRZENIE: <font color=\"#3fa9f5\">+14</font>   NOWI OCALALI: 2"),
    ("RISK: <font color=\"#e04848\">25%</font> OF POPULATION", "RYZYKO: <font color=\"#e04848\">25%</font> POPULACJI"),
    ("LOADING...", "WCZYTYWANIE..."),
    ("LOADING.", "WCZYTYWANIE."),
    ("2 / 9 Downs  -  1 MATCH LEFT", "Powalenia: 2 / 9  -  pozostało meczów: 1"),
    ("MISSION COMPLETE: 9 Downs (TIER 2)", "MISJA UKOŃCZONA: Powalenia - 9 (POZIOM 2)"),
    ("3 Downs:   +1 SURVIVOR   +1 BOOSTER", "Powalenia: 3   Ocalali: +1   Dopalacze: +1"),
    ("6 Downs:   LOSE 25%   +2 BOOSTERS", "Powalenia: 6   Strata: 25%   Dopalacze: +2"),
    ("<color=red>Bob</color> killed <color=blue>Al</color>", "<color=red>Bob</color> zabił <color=blue>Al</color>"),
    ("Hold E to break into the enemy lockbox (stage 2 of 3)", "Przytrzymaj E, aby włamać się do skrytki wroga (etap 2 z 3)"),
    ("Starts with 1 round.", "Zaczynasz z 1 nabojem."),
    ("Ammo: 3 rounds for 120 parts.", "Amunicja: 3 naboje za 120 części."),
    ("Ammo: 8 rounds for 120 parts.", "Amunicja: 8 naboi za 120 części."),
    ("The host left - FREE is hosting now", "Host wyszedł - teraz hostuje: FREE"),      # a player name that equals an entry stays as typed
    ("Scavenger: ammo + supplies", "Zbieracz: amunicja i zapasy"),
    ("Version mismatch: your game is build abc but this server runs def. Get the current download from your host and start it with Play.bat.",
     "Niezgodność wersji: twoja gra to kompilacja abc, a serwer działa na def. Pobierz aktualną wersję od hosta i uruchom ją przez Play.bat."),
    ("Zabity przez Bob", "Zabity przez Bob"),                     # a text the table does not know passes through
    ("Player123", "Player123"),
    ("", ""),
    ("DOWNED ENEMY\\nEXECUTION", "POWALONY WRÓG\\nEGZEKUCJA"),
    ("SPECIAL EXECUTION", "EGZEKUCJA SPECJALNA"),
]


def check_layer():
    if not GCC:
        print("no gcc: C layer test skipped")
        return
    exe = build_harness()
    got = run(exe, [c[0] for c in CASES])
    bad = 0
    for (src, want), g in zip(CASES, got):
        if g != want:
            bad += 1
            print("FAIL: %r\n   got  %r\n   want %r" % (src, g, want))
    assert not bad, "%d C layer case(s) failed" % bad
    folded = run(exe, ["KILLED BY", "REWOLWER", "SHARP EARS"], "draw")
    assert folded[0] == "ZABITY PRZEZ" and folded[2] == "CZUŁY SŁUCH".replace("Ł", "L").replace("Ó", "O").replace("Ś", "S").replace("Ć", "C"), folded
    assert run(exe, ["KILLED BY"], "en") == ["KILLED BY"]       # English: untouched
    print("C layer ok:", len(CASES), "cases")
    check_langs(exe)


def check_langs(exe):
    """N languages: plural rules, Latin folding, the game's own texts (LOC_ND) for a language without a table, pseudo mapping"""
    import langs
    import gen_loc
    # plural rules (tools/loc/langs.py PLURAL_FORMS order)
    P = [(0, 1, 0, 0), (0, 0, 0, 1), (0, 2, 0, 1), (0, 1, 1, 1),
         (1, 0, 0, 0), (1, 1, 0, 0), (1, 2, 0, 1),
         (2, 1, 0, 0), (2, 3, 0, 1), (2, 5, 0, 2), (2, 12, 0, 2), (2, 22, 0, 1), (2, 21, 0, 2), (2, 2, 1, 2),
         (3, 1, 0, 0), (3, 21, 0, 0), (3, 11, 0, 2), (3, 3, 0, 1), (3, 13, 0, 2), (3, 25, 0, 2),
         (4, 1, 0, 0), (4, 3, 0, 1), (4, 5, 0, 2), (4, 22, 0, 2),
         (5, 1, 0, 0), (5, 7, 0, 0)]
    got = run(exe, ["%d %d %d" % p[:3] for p in P], "plural")
    bad = [(p, g) for p, g in zip(P, got) if int(g) != p[3]]
    assert not bad, "plural rules: %r" % bad
    assert all(len(l.forms) == {0: 2, 1: 2, 2: 3, 3: 3, 4: 3, 5: 1}[l.plural] for l in langs.ALL)
    # folding: Latin letters to ASCII, punctuation kept, other scripts flagged (the raw draw then keeps English)
    F = [("ąćęłńóśźż ĄĆĘŁŃÓŚŹŻ", "acelnoszz ACELNOSZZ | ok"), ("Über Ça été", "Uber Ca ete | ok"), ("„cytat” …", "„cytat” … | ok"),
         ("Привет", "Привет | keep"), ("Γεια", "Γεια | keep"), ("日本", "日本 | keep"), ("plain", "plain | ok")]
    got = run(exe, [f[0] for f in F], "fold")
    assert got == [f[1] for f in F], got
    # the LOC_ND keys show the game's own text of the id (trimmed / upper-cased); the rest comes from the language's table, or stays English
    nd = gen_loc.load_nd_ids()
    assert nd, "tools/loc/nd-ids.txt is empty"
    sample = nd[:6] + [x for x in nd if x[2]][:3] + [x for x in nd if not x[2]][:3]
    want = []
    for k, sid, up in sample:
        t = "nd é%04x" % (sid & 0xffff)
        want.append(t.upper().replace("É", "É") if up else t)
    for code in ("fr", "ru", "ja"):
        got = run(exe, [x[0] for x in sample] + ["Player123", "WEEK 3: DAY 5"], "lang=" + code)
        assert got[:len(sample)] == want, (code, list(zip([x[0] for x in sample], got, want)))
        week = got[-1]
        assert got[-2] == "Player123", got              # a name passes through
        if code in locdata.codes():                     # its own table: translated, both numbers kept
            assert week != "WEEK 3: DAY 5" and "3" in week and "5" in week, week
        else:
            assert week == "WEEK 3: DAY 5", week
    # Polish keeps its own table first (its own wording wins over the game's)
    k0 = [x for x in nd if x[0] in {r[1] for r in locdata.load("pl")}][0]
    assert run(exe, [k0[0]], "lang=pl")[0] == {r[1]: r[2] for r in locdata.load("pl")}[k0[0]]
    # pseudo mapping keeps the captures
    assert gen_loc.pseudo("%d / %d MATCHES") == "[{1} / {2} MÀTÇHÉS~~~~]", gen_loc.pseudo("%d / %d MATCHES")
    assert gen_loc.pseudo("100%% DONE %s") == "[100% DÖÑÉ {1}~~~]", gen_loc.pseudo("100%% DONE %s")
    print("languages ok: %d plural cases, %d fold cases, %d ND ids x 3 languages" % (len(P), len(F), len(sample)))
    check_pseudo()


def check_pseudo():
    """the pseudo build (build_ext.py --pseudo): t2r-lang.txt = qps shows every text of the catalog accented and bracketed"""
    import gen_loc
    gen_loc.write_pseudo()
    exe = build_harness(["-DT2R_LOC_PSEUDO"])
    keys = [r[1] for r in locdata.load("pl")]
    exact = [k for k in keys if "%" not in k and "\n" not in k and "|" not in k and "<" not in k][:5]
    got = run(exe, exact + ["Player123"], "lang=qps")
    assert got[:-1] == [gen_loc.pseudo(k) for k in exact], list(zip(exact, got))
    assert got[-1] == "Player123", got
    tagged = [k for k in keys if "|gen:" in k][:1]
    if tagged:
        g = run(exe, tagged, "lang=qps")[0]
        assert "|gen:" in g and "[" in g, g
    print("pseudo ok:", len(exact) + len(tagged), "texts")


def check_checks():
    """tools/loc/loc_check.py: placeholder rules per language, and the full check passes on the committed tables"""
    import langs
    import loc_check
    fr, pl, ja, ru = (langs.get(c) for c in ("fr", "pl", "ja", "ru"))
    ok = [(fr, "%d KILLS", "{1} ÉLIMINATIONS"), (fr, "%d Point%s", "{1} {1|point|points}"), (pl, "%d Point%s", "{1} {1|punkt|punkty|punktów}"),
          (ja, "%d KILLS", "{1}キル"), (fr, "Press |gen:flashlight| to mark", "Appuyez sur |gen:flashlight| pour marquer"),
          (fr, "Killed by %s", "Tué par {=1}"), (ru, "%d rounds", "{1} {1|патрон|патрона|патронов}")]
    bad = [(fr, "%d KILLS", "%d ÉLIMINATIONS"), (fr, "%d KILLS", "{2} ÉLIMINATIONS"), (fr, "%d Point%s", "{1} {1|point|points|pointes}"),
           (ja, "%d Point%s", "{1} {1|ポイント|ポイント}"), (fr, "Killed by %s", "Tué"), (fr, "Press |gen:flashlight|", "Appuyez"),
           (fr, "A\nB", "A B"), (fr, "%s: %d", "{1|a|b}: {2}"), (fr, "%d", "{1")]
    for l, k, t in ok:
        assert loc_check.check_pair(l, k, t) == "", (l.code, k, t, loc_check.check_pair(l, k, t))
    for l, k, t in bad:
        assert loc_check.check_pair(l, k, t), (l.code, k, t)
    r = subprocess.run([sys.executable, os.path.join(TOOLS, "loc", "loc_check.py")], capture_output=True, text=True, encoding="utf-8")
    assert r.returncode == 0, r.stdout[-3000:] + r.stderr[-2000:]
    print("checks ok: %d good / %d bad pairs, loc_check passes" % (len(ok), len(bad)))


def check_tables():
    import loc_widgets
    import loc_tables
    d = tempfile.mkdtemp()
    t = {0x11: b"a", 0x22: b"bb"}
    p = os.path.join(d, "x.common")
    loc_tables.save(p, t)
    assert loc_tables.load(p) == t
    n1 = loc_widgets.cipher_name("KILLED BY")
    assert n1 == loc_widgets.cipher_name("KILLED BY") and n1.startswith("T2RL_")
    print("tables ok")


if __name__ == "__main__":
    check_entries()
    check_layer()
    check_tables()
    check_checks()
    print("ALL OK")
