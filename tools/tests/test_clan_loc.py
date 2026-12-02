"""The clan journal in every game language (tools/clanloc-rs): the sentence list is in step with the clan tables, every language file fits it, every translation
keeps its {slots}, and every language of the game's list is in the crate.   Run: python tools/tests/test_clan_loc.py"""
import os
import re
import subprocess
import sys

HERE = os.path.dirname(os.path.abspath(__file__))
LOC = os.path.join(HERE, "..", "loc")
DATA = os.path.join(HERE, "..", "clanloc-rs", "data")
sys.path.insert(0, LOC)
import langs  # noqa: E402
import translate  # noqa: E402

FAILS = []


def check(cond, what):
    print(("ok   " if cond else "FAIL ") + what)
    if not cond:
        FAILS.append(what)


r = subprocess.run([sys.executable, "-X", "utf8", os.path.join(LOC, "clan_units.py"), "--check"], capture_output=True, text=True)
check(r.returncode == 0, "en.txt / alias.txt / names.txt are what the clan tables give now " + r.stderr.strip())
rows = translate.clan_rows()
rs = open(os.path.join(HERE, "..", "clanloc-rs", "src", "langs.rs"), encoding="utf-8").read()
listed = set(re.findall(r'\("([A-Za-z0-9-]+)", include_str', rs))
want = {c for c in langs.WIRE if c not in ("en", "pl")}
check(listed == want, "langs.rs has every language (%s)" % ", ".join(sorted(listed ^ want)))
for code in sorted(want):
    p = os.path.join(DATA, code + ".txt")
    tr = open(p, encoding="utf-8").read().splitlines() if os.path.isfile(p) else []
    if not tr:
        print("     %s: no journal yet (English)" % code)
        continue
    check(len(tr) == len(rows), "%s: %d lines, en.txt %d" % (code, len(tr), len(rows)))
    bad = [(i + 1, translate.check_clan(en, t)) for i, ((_k, en), t) in enumerate(zip(rows, tr)) if t and translate.check_clan(en, t)]
    n = sum(1 for t in tr if t)
    check(not bad, "%s: slots kept in all %d translations (%d of %d lines) %s" % (code, n, n, len(rows), bad[:3] or ""))
print("%d failed" % len(FAILS) if FAILS else "all ok")
sys.exit(1 if FAILS else 0)
