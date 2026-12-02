"""Checks of the translation tables (run by tools/ext/build_ext.py before every ext build; exit code 1 = a check failed).

  python tools/loc/loc_check.py               every check, every language folder
  python tools/loc/loc_check.py --lang fr     one language
  python tools/loc/loc_check.py --baseline    rewrite tools/loc/width-baseline.txt with today's width findings (after checking them in game)
  python tools/loc/loc_check.py --quick       no width check (build_ext uses it when PIL / the fonts are missing)

Checks:
  keys          every translated key exists in the English catalog (translate.SOURCE_LANGS) - a stale key fails; per language the
                keys still missing are counted (machine translation fills them, translate.py)
  placeholders  {N} / {=N} name a capture the key has, every number / name capture of the key is used (a %s right after a word is the
                English plural ending and may be dropped), {N|..} sits on a number capture and has the language's count of plural forms
                (tools/loc/langs.py), no printf specifier in a translation, braces balanced, rich-text tags and line breaks as in the key
  width         the translation's width in the game's font against the English one (widget_preview.FONT x GAME_TEXT_SCALE for Latin /
                Cyrillic / Greek - the wrap model of the widget previews: the game's menu face when it is cached, else Bahnschrift; the game's own CJK / Thai fonts from core.psarc for
                those scripts): wider than RATIO x English + SLACK em fails, unless the (language, key) is in width-baseline.txt (an
                unreviewed machine translation, tools/loc/<code>/80-machine.txt, only warns)
  headers       tools/ext/loc_langs.h and every loc_<code>.h are what gen_loc.py would write now (sources edited, gen_loc not run)
  pseudo        the pseudo language (gen_loc.py --pseudo) covers every key and keeps its captures
"""
import argparse
import os
import re
import sys

HERE = os.path.dirname(os.path.abspath(__file__))
TOOLS = os.path.dirname(HERE)
sys.path.insert(0, HERE)
sys.path.insert(0, os.path.join(TOOLS, "features"))
import langs  # noqa: E402
import locdata  # noqa: E402

RATIO, SLACK = 1.6, 3.0
BASELINE = os.path.join(HERE, "width-baseline.txt")
_SPEC = re.compile(r"%%|%(?:\.\d+|\d*)(?:l|ll|z)*[dusfxc]")
_REF = re.compile(r"\{(=?)(\d+)((?:\|[^{}|]*)*)\}")
_ID = re.compile(r"^[a-z0-9_]+(?:\.[a-z0-9_]+)+$")
_TAG = re.compile(r"<[^<>\n]+>|\|[a-z0-9_-]+:[^|\n]*\||\|[a-z0-9_-]+\|")
# game fonts per script (core.psarc fonts/), extracted into tools/local/loc/fonts when a width check needs them
GAME_FONTS = {"ja": "SIE-UtrilloPro-DB.otf", "ko": "asianfont-R.ttf", "zh-Hans": "HeiSASC-Medium_0.ttf", "zh-Hant": "HeiSASC-Medium_0.ttf",
              "thai": "SSTThai-Medium-PUA.otf"}


def specs(key):
    """[(kind 'n' / 's', start, end)] of the printf captures of a key"""
    return [("n" if m.group(0)[-1] in "dufx" else "s", m.start(), m.end()) for m in _SPEC.finditer(key) if m.group(0) != "%%"]


def check_pair(lang, key, tr):
    """'' = fine, else what is wrong with translation tr of key in language lang (a langs.Lang)"""
    sp = specs(key)
    if _SPEC.sub("", tr.replace("%%", "")) != tr.replace("%%", "") and re.search(r"%(?:\.\d+|\d*)(?:l|ll|z)*[dusfxc]", tr):
        return "printf specifier in the translation (write {N})"
    if tr.count("{") != tr.count("}"):
        return "unbalanced braces"
    used = set()
    for m in _REF.finditer(tr):
        n = int(m.group(2))
        if not 1 <= n <= len(sp):
            return "{%d} but the key has %d capture(s)" % (n, len(sp))
        if m.group(3):
            forms = m.group(3)[1:].split("|")
            if sp[n - 1][0] != "n":
                return "plural {%d|..} on a text capture" % n
            if lang.plural == 5:
                return "plural forms in a language without them"
            if len(forms) not in (len(lang.forms), 1) and not (lang.plural == 2 and len(forms) == 3):
                return "{%d|..} has %d forms, %s needs %d (%s)" % (n, len(forms), lang.code, len(lang.forms), "|".join(lang.forms))
        else:
            used.add(n)
    if re.search(r"\{[^{}]*\}", _REF.sub("", tr)):
        return "malformed {..}"
    for i, (kind, s, e) in enumerate(sp, 1):
        if i in used or i in {int(m.group(2)) for m in _REF.finditer(tr)}:
            continue
        suffix = kind == "s" and (key[s - 1:s].isalnum() or key[e:].startswith(" LEFT") or key[:s].rstrip().endswith(("%d", "%s")))
        if not suffix:
            return "capture %d of the key is not used" % i
    if sorted(_TAG.findall(key)) != sorted(_TAG.findall(_REF.sub("", tr))):
        return "rich-text tags differ from the key"
    if key.count("\n") != tr.count("\n"):
        return "line breaks differ from the key (%d vs %d)" % (key.count("\n"), tr.count("\n"))
    return ""


_NAMED = re.compile(r"\{(\w+)(!?)((?:\|[^{}|]*)*)\}")


def check_named(lang, key, tr):
    """check_pair for {name} templates (server texts, the launcher): '' = fine, else what is wrong"""
    if tr.count("{") != tr.count("}"):
        return "unbalanced braces"
    if re.search(r"\{[^{}]*\}", _NAMED.sub("", tr)):
        return "malformed {..}"
    want = {m.group(1) + m.group(2) for m in _NAMED.finditer(key) if not m.group(3)} | {m.group(1) for m in _NAMED.finditer(key) if m.group(3)}
    got = set()
    for m in _NAMED.finditer(tr):
        if m.group(3):
            forms = m.group(3)[1:].split("|")
            if lang.plural == 5:
                return "plural forms in a language without them"
            if len(forms) != len(lang.forms):
                return "{%s|..} has %d forms, %s needs %d (%s)" % (m.group(1), len(forms), lang.code, len(lang.forms), "|".join(lang.forms))
            if m.group(1) not in {x.group(1) for x in _NAMED.finditer(key)}:
                return "plural on {%s}, which the key does not have" % m.group(1)
        else:
            got.add(m.group(1) + m.group(2))
    plural_only = {m.group(1) for m in _NAMED.finditer(key) if m.group(3)}
    if (got | plural_only) - want - plural_only or (want - plural_only) - got:
        return "placeholders %s, the key has %s" % (sorted(got), sorted(want - plural_only))
    if key.count("\n") != tr.count("\n"):
        return "line breaks differ from the key"
    return ""


# ---------------------------------------------------------------- width

_fonts = {}


def _font(script, pt=20):
    import widget_preview as wp
    from PIL import ImageFont
    k = (script, pt)
    if k in _fonts:
        return _fonts[k]
    path = wp.FONT
    if script in GAME_FONTS:
        path = _game_font(GAME_FONTS[script])
        if not path:
            _fonts[k] = None
            return None
    # basic layout always: PIL picks up libraqm (another shaper, other widths) wherever one is on PATH (the msys toolchain has one)
    f = ImageFont.truetype(path, int(pt * wp.GAME_TEXT_SCALE * 8), layout_engine=ImageFont.Layout.BASIC)
    _fonts[k] = f
    return f


def _game_font(name):
    import ndtext
    d = os.path.join(ndtext.LOCAL, "fonts")
    p = os.path.join(d, name)
    if os.path.exists(p):
        return p
    try:
        a = ndtext._archive()
        data = a.get("fonts/" + name)
    except Exception:
        return None
    os.makedirs(d, exist_ok=True)
    open(p, "wb").write(data)
    return p


def width(text, script="latin"):
    f = _font(script)
    if f is None:
        return None
    t = _REF.sub("00", _SPEC.sub("00", text)).replace("%%", "%")
    t = _TAG.sub("", t)
    return f.getlength(t) / 8.0


def game_face():
    """True when the widths come from the game's own menu face (widget_preview.real_font); the baseline is measured with it"""
    import widget_preview as wp
    return wp.FONT != os.path.join(os.environ.get("WINDIR", r"C:\Windows"), "Fonts", "bahnschrift.ttf")


def em():
    return _font("latin").size / 8.0


def check_width(lang, rows):
    """[(key, en width, tr width)] over the limit"""
    out = []
    e = em()
    for g, k, v, rk, rv in rows:
        if "\n" in k or len(k) > 60 or _ID.match(k):
            continue                        # wrapped text (the box wraps, no fixed width) / a text id as the key (no English to compare)
        we, wt = width(k), width(v, lang.script)
        if we is None or wt is None:
            return None
        if wt > we * RATIO + SLACK * e:
            out.append((k, we, wt))
    return out


def load_baseline():
    s = set()
    if os.path.exists(BASELINE):
        for line in open(BASELINE, encoding="utf-8"):
            line = line.rstrip("\n")
            if line and not line.startswith("#") and "\t" in line:
                c, k = line.split("\t", 1)
                s.add((c, k.replace("\\n", "\n")))
    return s


# ---------------------------------------------------------------- main

def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--lang")
    ap.add_argument("--quick", action="store_true")
    ap.add_argument("--baseline", action="store_true")
    a = ap.parse_args()
    if hasattr(sys.stdout, "reconfigure"):
        sys.stdout.reconfigure(encoding="utf-8", errors="replace")
    import gen_loc
    import translate
    codes = [langs.get(a.lang).code] if a.lang else locdata.codes()
    cat = {k.replace("%u", "%d") for _, k in translate.catalog()}
    nd = {k for k, _, _ in gen_loc.load_nd_ids()}
    errors, notes = [], []
    base = load_baseline()
    new_base = []
    width_ok = not a.quick
    if width_ok:
        try:
            import PIL  # noqa: F401
            width_ok = _font("latin") is not None
        except Exception:
            width_ok = False
            notes.append("width check skipped (no PIL / Bahnschrift)")
    for code in codes:
        lang = langs.get(code)
        rows = gen_loc.rows_with_fallback(code)
        own = {r[1].replace("%u", "%d") for r in locdata.load(code)}
        stale = [k for k in own if k not in cat and k.upper() not in cat and k not in {c.upper() for c in cat}]
        for k in stale:
            errors.append("%s: key not in the English catalog (stale?): %s" % (code, k[:80]))
        missing = [k for k in cat if k not in own and k not in nd]
        if code not in translate.SOURCE_LANGS:
            notes.append("%s: %d of %d keys translated, %d missing (%d shown from the game's own text)" % (code, len(cat) - len(missing), len(cat),
                                                                                                    len(missing), len(nd)))
        for g, k, v, rk, rv in rows:
            why = check_pair(lang, k, v)
            if why:
                errors.append("%s: [%s] %s -> %s: %s" % (code, g[:30], k[:60], v[:60], why))
        if width_ok:
            w = check_width(lang, rows)
            if w is None:
                notes.append("%s: width check skipped (no font for script %s: the game's core.psarc is needed)" % (code, lang.script))
            else:
                mf = os.path.join(HERE, code, translate.OUT_FILE)
                machine = {locdata._un(l.split(" => ", 1)[0]).strip() for l in open(mf, encoding="utf-8")
                           if " => " in l and not l.startswith("#")} if os.path.exists(mf) else set()
                machine |= {k.upper() for k in machine}         # (the "(+upper)" twins locdata makes of them)
                warn = 0
                for k, we, wt in w:
                    if a.baseline:
                        new_base.append((code, k))
                    elif (k in machine or not game_face()) and (code, k) not in base:
                        warn += 1               # machine translation, not reviewed yet: listed, the build goes on
                    elif (code, k) not in base:
                        errors.append("%s: too wide (%.0f vs English %.0f units): %s -> %s" % (code, wt, we, k[:50], dict((r[1], r[2]) for r in rows)[k][:50]))
                notes.append("%s: width: %d over the limit, %d of them known (width-baseline.txt)%s" % (
                    code, len(w), sum(1 for k, _, _ in w if (code, k) in base),
                    ", %d new ones only warn (%s)" % (warn, "unreviewed machine translations: shorten them or add them to the baseline after review"
                                                       if game_face() else "measured with the Bahnschrift stand-in: the game's menu face is not cached")
                    if warn else ""))
    # generated headers up to date
    for code in locdata.codes():
        cid = langs.get(code).cid
        p = os.path.join(TOOLS, "ext", "loc_%s.h" % cid)
        want = gen_loc.render_header(code, gen_loc.rows_with_fallback(code), gen_loc.probes(code))
        if not os.path.exists(p) or open(p, encoding="utf-8").read() != want:
            errors.append("tools/ext/loc_%s.h is stale: run python tools/loc/gen_loc.py" % cid)
    p = os.path.join(TOOLS, "ext", "loc_langs.h")
    if not os.path.exists(p) or open(p, encoding="utf-8").read() != gen_loc.render_langs(locdata.codes()):
        errors.append("tools/ext/loc_langs.h is stale: run python tools/loc/gen_loc.py")
    # server texts in more languages (tools/loc/srv/<code>.txt -> the Rust daemon's texts_x.rs)
    import gen_srv
    srv_text, _, srv_bad = gen_srv.render()
    errors += ["srv: " + b for b in srv_bad]
    if not os.path.exists(gen_srv.RS_OUT) or open(gen_srv.RS_OUT, encoding="utf-8").read() != srv_text:
        errors.append("tools/daemon-rs/src/d/texts_x.rs is stale: run python tools/loc/gen_srv.py")
    # pseudo language
    for _, k in translate.catalog():
        ps = gen_loc.pseudo(k)
        why = check_pair(langs.get("en"), k, ps)
        if why:
            errors.append("pseudo: %s -> %s: %s" % (k[:60], ps[:60], why))
            break
    if a.baseline and not (width_ok and game_face()):
        print("loc_check: --baseline needs the game's menu face (widget_preview.real_font: the game's core.psarc) and PIL")
        return 1
    if a.baseline:
        if a.lang:
            new_base += [(c, k) for c, k in base if c != codes[0]]
        lines = ["# Translations wider than loc_check.RATIO x English + SLACK em that are accepted (language<TAB>key): checked in game, or (pl)",
                 "# shipped before this check existed. A long word in a wide box is fine; a label in a fixed box is not.",
                 "# Rewritten by python tools/loc/loc_check.py --baseline; a new entry over the limit fails the ext build until it is shortened or added here."]
        lines += ["%s\t%s" % (c, k.replace("\n", "\\n")) for c, k in sorted(new_base)]
        open(BASELINE, "w", encoding="utf-8", newline="\n").write("\n".join(lines) + "\n")
        print("width-baseline.txt: %d entries" % len(new_base))
    for n in notes:
        print("loc_check: " + n)
    for e in errors[:60]:
        print("loc_check: FAIL " + e)
    if len(errors) > 60:
        print("loc_check: ... %d more" % (len(errors) - 60))
    print("loc_check: %s (%d language folder(s), %d catalog keys)" % ("FAILED: %d problem(s)" % len(errors) if errors else "ok", len(codes), len(cat)))
    return 1 if errors else 0


if __name__ == "__main__":
    sys.exit(main())
