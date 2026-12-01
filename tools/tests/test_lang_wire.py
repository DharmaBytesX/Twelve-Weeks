"""The language byte on the wire (ext / launcher -> daemon) is one table in five places: tools/loc/langs.py WIRE (-> the ext's
tools/ext/loc_langs.h), tools/daemon.py LANG_WIRE, tools/daemon-rs/src/d/sess.rs LANG_WIRE and release/launcher/src/i18n/languages.js WIRE.
Also: the server text files tools/loc/srv/<code>.txt are valid and texts_x.rs is up to date, and the {name} template check works.
Run: python tools/tests/test_lang_wire.py"""
import json
import os
import re
import subprocess
import sys

HERE = os.path.dirname(os.path.abspath(__file__))
TOOLS = os.path.dirname(HERE)
ROOT = os.path.dirname(TOOLS)
sys.path.insert(0, os.path.join(TOOLS, "loc"))
sys.path.insert(0, os.path.join(TOOLS, "features"))
import langs  # noqa: E402

FAILS = []


def check(cond, what):
    print(("ok   " if cond else "FAIL ") + what)
    if not cond:
        FAILS.append(what)


def strs(text):
    return re.findall(r"['\"]([A-Za-z]{2}(?:-[A-Za-z0-9]{2,4})?)['\"]", text)


W = list(langs.WIRE)
check(W[:3] == ["en", "pl", "es"], "langs.WIRE starts en, pl, es (what older clients send)")
py = open(os.path.join(TOOLS, "daemon.py"), encoding="utf-8").read()
m = re.search(r"^LANG_WIRE = \((.*?)\)", py, re.S | re.M)
check(m and strs(m.group(1)) == W, "tools/daemon.py LANG_WIRE == langs.WIRE")
rs = open(os.path.join(TOOLS, "daemon-rs", "src", "d", "sess.rs"), encoding="utf-8").read()
m = re.search(r"pub const LANG_WIRE: \[&str; (\d+)\] = \[(.*?)\];", rs, re.S)
check(m and strs(m.group(2)) == W and int(m.group(1)) == len(W), "daemon-rs sess.rs LANG_WIRE == langs.WIRE")
js = open(os.path.join(ROOT, "release", "launcher", "src", "i18n", "languages.js"), encoding="utf-8").read()
m = re.search(r"const WIRE = \[(.*?)\];", js, re.S)
check(m and strs(m.group(1)) == W, "launcher languages.js WIRE == langs.WIRE")
h = open(os.path.join(TOOLS, "ext", "loc_langs.h"), encoding="utf-8").read()
rows = re.findall(r'\{"([\w-]+)", "(\w*)", [^}]*?, (\d+)\},', h)
check(rows and all(langs.get(c).wire == int(w) for c, e, w in rows if c != "qps"), "loc_langs.h wire column == langs.WIRE")
# the launcher's registry knows every game language with its wire byte, the plural rules match tools/loc/langs.py
node = subprocess.run(["node", "-e", "const L=require(process.argv[1]);console.log(JSON.stringify(L.LANGUAGES.map(l=>[l.code,l.daemonByte,l.pluralRule])))",
                       os.path.join(ROOT, "release", "launcher", "src", "i18n", "languages.js")], capture_output=True, text=True, encoding="utf-8")
if node.returncode == 0:
    reg = {c: (b, r) for c, b, r in json.loads(node.stdout)}
    rule = {0: "en", 1: "fr", 2: "pl", 3: "ru", 4: "cs", 5: "none"}
    check(all(reg.get(c) and reg[c][0] == W.index(c) for c in W), "launcher registry: every wire language with its byte")
    check(all(reg[c][1] == rule[langs.get(c).plural] for c in W), "launcher registry: plural rule per language == langs.py")
else:
    print("skip launcher registry (no node)")
# server texts
r = subprocess.run([sys.executable, os.path.join(TOOLS, "loc", "gen_srv.py"), "--check"], capture_output=True, text=True)
check(r.returncode == 0, "tools/loc/srv/*.txt valid, texts_x.rs up to date " + r.stdout.strip()[-300:])
# {name} templates (server texts, launcher)
import loc_check  # noqa: E402
fr, pl, ja = langs.get("fr"), langs.get("pl"), langs.get("ja")
good = [(fr, "Build {v} ({n} files)", "Version {v} ({n} {n|fichier|fichiers})"), (pl, "{size} ({n} files)", "{size} ({n} {n|plik|pliki|plików})"),
        (fr, "Kicked: {r}", "Expulsé : {r}"), (fr, "{name!} joined", "{name!} a rejoint")]
bad = [(fr, "Build {v}", "Version {x}"), (fr, "Build {v}", "Version"), (fr, "{n} files", "{n} {n|a|b|c}"), (ja, "{n} files", "{n} {n|ファイル|ファイル}"),
       (fr, "{name!} joined", "{name} a rejoint"), (fr, "Build {v}", "Version {v")]
check(all(loc_check.check_named(l, k, t) == "" for l, k, t in good), "check_named accepts good templates")
check(all(loc_check.check_named(l, k, t) for l, k, t in bad), "check_named rejects bad templates")
print("FAILED: %d" % len(FAILS) if FAILS else "all passed")
sys.exit(1 if FAILS else 0)
