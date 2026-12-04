"""test_msgbox.py - the boxes in the game's own message box look: the numbers of msgbox_widgets.py / the pages and of the drivers (mbox.c,
launchnote.c, kicknote.c, reconnect.c, report.c, privlobby.c, gearup13.c, t2r-ext.c) agree, every box has the widgets mbox.c lays out, every widget
path a driver writes exists, and every text that changes while a box is up has its hidden twin (a gui2 text whose string changes draws nothing for a
frame). No game files needed.   python tools/tests/test_msgbox.py"""
import os
import re
import sys

ROOT = os.path.dirname(os.path.dirname(os.path.dirname(os.path.abspath(__file__))))
sys.path.insert(0, os.path.join(ROOT, "tools", "features"))
import msgbox_widgets as mb  # noqa: E402
import notice_widgets as nw  # noqa: E402
import pause_restyle_widgets as pr  # noqa: E402
import clanbox_widgets as cb  # noqa: E402
import reconnect_widgets as rw  # noqa: E402
import report_widgets as rp  # noqa: E402
import private13_widgets as pv  # noqa: E402
import gearup13_widgets as gu  # noqa: E402
from clan_widgets import Builder, _templates  # noqa: E402

FAILS = []


def check(cond, what):
    print(("ok   " if cond else "FAIL ") + what)
    if not cond:
        FAILS.append(what)


def src(f):
    return open(os.path.join(ROOT, "tools", "ext", f), encoding="utf-8").read()


base = {"guid": 0, "parent": 0, "name": "", "visible": 1, "rotation": 0.0, "depth": 0.0, "color.a": 255, "animation": {"keyframes": {}}}
CLS = {"gameTitle": "Text", "lobbyBg": "Image", "titleUnderline": "Polyline", "onlineDot": "Ellipse", "lobbyPanel": "Group"}
names = ("gameTitle", "lobbyBg", "titleUnderline", "onlineDot", "lobbyPanel", "root", "anim-group")
main = {"version": 1, "items": [dict(base, name=n, guid=i + 1, **{"class": CLS.get(n, "Group")}) for i, n in enumerate(names)]}
m = src("mbox.c")


def val(text, name):
    return float(re.search(r"#define %s\s+([0-9.]+)f?\b" % name, text).group(1))


for n in ("X0", "FW", "PT", "BTN_PT", "CY", "TOP", "BTN_Y", "BTN_H", "BTN_PAD", "BTN_GAP", "TITLE_GAP", "LINE_H"):
    check(val(m, "MB_" + n) == getattr(mb, n), "MB_%s" % n)
check(val(m, "MB_BTN_TXY") == mb.BTN_H / 2 + round(mb.BTN_PT * mb.DY), "MB_BTN_TXY")
check(val(src("launchnote.c"), "LN_H") == nw.layout()["h"], "LN_H")
check(val(src("reconnect.c"), "RC_H") == rw.BOX_H and val(src("reconnect.c"), "RC_BAR_YC") == rw.BAR_Y + rw.BAR_H / 2, "RC_H, RC_BAR_YC")
c = src("clanbox.c")
for n, v in (("CB_H_PICK", cb.H_PICK), ("CB_H_RISK", cb.H_RISK), ("CB_BIG_PT", cb.BIG_PT), ("CB_L1_Y", cb.top(cb.L1_CY, 80, mb.BTN_PT)), ("CB_L2_Y", cb.top(cb.L2_CY, 70, 36)),
             ("CB_BAR_YC", cb.BAR_Y + cb.BAR_H / 2), ("CB_TICK_Y", cb.TICK_Y), ("CB_TL_Y", cb.top(cb.TL_CY, 60, cb.TL_PT)), ("CB_TL_W", cb.TL_W)):
    check(val(c, n) == v, n)
check(val(src("report.c"), "RP_H_FORM") == rp.BOX_H, "RP_H_FORM")
check(val(src("kicknote.c"), "KN_MAX") == nw.KICK_MAX, "KN_MAX")
check(nw.kick_h(2) == mb.TOP - mb.CY + 2 * mb.LINE_H + 40, "kick_h = mb_body_h")


def paths(items):
    by = {i["guid"]: i for i in items}
    out = {}
    for i in items:
        p, j = [], i
        while j and j["name"] != "root":
            p.append(j["name"])
            j = by.get(j["parent"])
        out[".".join(reversed(p))] = i
    return out


def stub(fn):
    t, root, anim = _templates(main)
    b = Builder(t)
    r = dict(root, guid=101, parent=0)
    a = dict(anim, guid=102, parent=101)
    b.items += [r, a]
    fn(b, 102)
    return b.items


def boxes():
    yield "ln", nw.build_page(main)["items"], "anim-group.lnBox", 2, ("launchnote.c",), ("lnCheck.lnAck",)
    yield "kn", nw.build_kick_page(main)["items"], "anim-group.knBox", 1, ("kicknote.c",), ()
    yield "rc", rw.build_page(main)["items"], "anim-group.rcBox", 2, ("reconnect.c",), ("rcLeft", "rcCard.rcClock", "rcCard.rcLives.rcLa", "rcCard.rcLives.rcLb")
    yield "cb", cb.build_page(main)["items"], "anim-group.cbBox", 2, ("clanbox.c",), ("cbFoot.cbNote",)
    yield "lq", stub(pr.add_leave_box), "anim-group.lqBox.lqPanelG", 2, (), ()
    yield "rp", stub(rp.add_report_box), "anim-group.rpBox.rpPanelG", 2, ("report.c",), (
        "rpTitle", "rpBody.rpPl.rpPlName", "rpBody.rpTxCnt", "rpBody.rpFld.rpFldTx", "rpFoot.rpHint", "rpFoot.rpErr", "rpFoot.rpBtn0.rpBtn0Tx", "rpFoot.rpBtn1.rpBtn1Tx")


def panel_ok(tag, P, panel, pre, nbtn, twins):
    want = [f"{pre}Title", f"{pre}Rule", f"{pre}Foot", f"{pre}Foot.{pre}FootRule"]
    for i in range(nbtn):
        f = f"{pre}Foot.{pre}Btn{i}"
        want += [f, f"{f}.{pre}Btn{i}Hit", f"{f}.{pre}Btn{i}Tx", f"{f}.{pre}Btn{i}Fo", f"{f}.{pre}Btn{i}Fo.{pre}Btn{i}Fill"] + [f"{f}.{pre}Btn{i}Fo.{pre}Btn{i}Fr{s}" for s in "TBLR"]
    miss = [w for w in want if panel + "." + w not in P]
    check(not miss, "%s: the widgets mbox.c lays out%s" % (tag, (": missing " + ", ".join(miss)) if miss else ""))
    miss = [w for w in twins if panel + "." + w + "B" not in P]
    check(not miss, "%s: %d changing texts have their twin%s" % (tag, len(twins), (": missing " + ", ".join(miss)) if miss else ""))
    miss = [w for w in twins if panel + "." + w + "B" in P and P[panel + "." + w + "B"]["visible"]]
    check(not miss, "%s: twins hidden" % tag)


for pre, items, panel, nbtn, files, twins in boxes():
    P = paths(items)
    check(len(P) == len(items), "%s: names unique" % pre)
    panel_ok(pre, P, panel, pre, nbtn, twins)
    g = P[panel]
    check(g["pivotAs.y"] >= 0 and g["pivotAs.y"] + g["rectSizeDelta.height"] <= mb.H, "%s: box inside the screen" % pre)
    for f in files:
        s = src(f)
        defs = dict(re.findall(r'#define ((?:R[PC]|CB)_[A-Z]+) ((?:(?:R[PC]|CB)_[A-Z]+ )?"[^"]*")', s))

        def full(e):
            for _ in range(3):
                e = re.sub(r"\b(?:R[PC]|CB)_[A-Z]+\b", lambda k: defs.get(k.group(0), k.group(0)), e)
            return "".join(re.findall(r'"([^"]*)"', e))
        s = re.sub(r'(?m)^#define .*$', '', s)
        used = {full(e) for e in re.findall(r'(?:(?:(?:R[PC]|CB)_[A-Z]+ )?"(?:anim-group)?[.A-Za-z0-9-]*\.[A-Za-z0-9.-]+")', s)}
        used = {u for u in used if u.startswith("anim-group.") and "%" not in u and not u.startswith("anim-group.scoreboard")}
        miss = sorted(u for u in used if u not in P)
        check(used and not miss, "%s: %d widget paths of %s exist%s" % (pre, len(used), f, (": missing " + ", ".join(miss)) if miss else ""))

# the two boxes inside bigger pages: by name
for tag, mod, pre, twins in (("cd", pv, "cd", ["cdErr", "cdKeys"] + ["cdCh%d" % k for k in range(pv.CODE_LEN)]), ("nb", gu, "nb", ["nbField", "nbHint"])):
    t = open(mod.__file__, encoding="utf-8").read()
    for w in twins:
        w2 = re.sub(r"cdCh\d", "cdCh{k}", w)
        check('mb.twin(b, "%s")' % w in t or 'mb.twin(b, f"%s")' % w2 in t, "%s: %s has its twin" % (tag, w))

# changing texts go through mb_text (never a plain ui_text) in every box driver
for f in ("launchnote.c", "kicknote.c", "reconnect.c", "report.c", "clanbox.c"):
    check(not re.search(r"\bui_text(_raw)?\(", src(f)), "%s: every text through mb_text" % f)
check('ui_text_raw("anim-group.nb' not in src("gearup13.c") and 'pl_text("anim-group.cdBox' not in src("privlobby.c"), "name box / code box texts through mb_text")
# every text the boxes show has a Polish line
pl = open(os.path.join(ROOT, "tools", "ext", "loc_pl.h"), encoding="utf-8").read()
for s in ("RECONNECT?", "RECONNECT", "LEAVE MATCH", "STAY", "JOIN", "CANCEL", "CREATE", "SAVE", "SPOT HELD", "Leaving counts as quitting.", "Up to 20 letters.",
          "You lost connection to a match that is still running.", "Your spot, score and items are kept until the time is up.", "will suffer.",
          "You are about to leave the match. Your clan", "You are about to leave the match.", "Type the lobby code your friend sees.", "SUPPLY RAID", "INTERROGATION",
          "This match can no longer be joined.", "Fix stuck player", "START THIS MISSION?", "START MISSION", "YOUR CLAN IS AT RISK", "OF YOUR POPULATION AT RISK",
          "%d OF %d SURVIVORS DIE IF YOU GET NO FURTHER", "This is the <font color=\"#E6E6E6\">last match</font> before the Seraphite attack.", "The horde arrives in <font color=\"#E6E6E6\">%d matches</font>.", "MATCH %d OF 3", "MATCH %d OF 3  -  CONTINUES IN %d S",
          "Get %d more downs or your whole clan is lost.", "Get 1 more gift to lose %d%% instead.", "CHOOSE MISSION", "NORTH AMERICA", "EUROPE", "ASIA-PACIFIC", "ANY"):
    check('{"%s", ' % s.replace('"', '\\"') in pl, "Polish: " + s)
print("FAILED: %d" % len(FAILS) if FAILS else "all ok")
sys.exit(1 if FAILS else 0)
