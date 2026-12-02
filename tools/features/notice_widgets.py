"""to1/launch-notice: the unfinished-state notice shown once per game start. t2r-ext (notice.c) pushes it on the MP menu
while the TWELVE WEEKS entry page still covers the screen, so the notice is already there when that page fades out.

Look = the game's own message box (msgbox_widgets.py): the screen nearly black, the title with a hairline, the text (t2r-ext fills it: English
with <font color> emphasis, the loc tables translate it piece by piece), an I ACKNOWLEDGE box locked for READ_S seconds (countdown in its label)
and two buttons (CLOSE / CLOSE, DON'T SHOW AGAIN) greyed until the box is ticked; the focused button has the white frame.

Canvas 3840 x 2160. Text slots are sized for the longer language (PL)."""
import copy
import json
import os

import t2guid
import msgbox_widgets as mb
from clan_widgets import Builder, _templates

PAGE = "launch-notice"
W, H = mb.W, mb.H
WHITE, BODY = mb.WHITE, mb.BODY
LINE = mb.LINE_H
BULLET_IN = 48
# (name, kind, lines): kind p = paragraph, b = bullet; lines = the slot height in text lines (the longer language)
SLOTS = [("lnP0", "p", 2), ("lnB0", "b", 2), ("lnB1", "b", 2), ("lnB2", "b", 2), ("lnB3", "b", 1), ("lnP1", "p", 3)]
GAP = {"p": 34, "b": 16}


def layout():
    """-> dict of y offsets (box-relative) + the content height"""
    y = mb.TOP
    L = {}
    for i, (nm, k, n) in enumerate(SLOTS):
        L[nm] = y
        y += n * LINE
        if i + 1 < len(SLOTS):
            y += GAP["b"] if k == "b" and SLOTS[i + 1][1] == "b" else GAP["p"]
    y += 40
    L["check"] = y
    y += 52 + 44
    L["h"] = y - mb.CY
    return L


def _page(main, pre):
    """an empty menu page: the dim in its own group (faded with the box) -> (builder, anim-group guid)"""
    t, root0, anim0 = _templates(main)
    b = Builder(t)
    root = copy.deepcopy(root0); root.update(guid=t2guid.guid())
    anim = copy.deepcopy(anim0); anim.update(guid=t2guid.guid(), parent=root["guid"])
    b.items += [root]
    mb.dim(b, b.group(pre + "DimG", root["guid"], b.bleed())["guid"], pre)
    anim["depth"] = float(len(b.items)) * 0.01
    b.items.append(anim)
    return b, anim["guid"]


def _done(main, b):
    w = {k: copy.deepcopy(v) for k, v in main.items() if k != "items"}
    w["items"] = b.items
    return w


def build_page(main):
    b, a = _page(main, "ln")
    L = layout()
    box, _f = mb.panel(b, a, "ln", L["h"], "TWELVE WEEKS IS UNFINISHED", ("CLOSE", "CLOSE, DON'T SHOW AGAIN"), name="lnBox")
    for nm, k, n in SLOTS:
        x = BULLET_IN if k == "b" else 0
        if k == "b":
            b.rect(nm + "Dot", box, b.tl(4, L[nm] + 30, 12, 12), mb.GREY, 255)
        mb.body(b, nm, box, L[nm], n, "", x=x, w=mb.FW - x)
    # I ACKNOWLEDGE: box (frame, tick) + label (the countdown is part of the label while it is locked)
    cg = b.group("lnCheck", box, b.tl(0, L["check"], 1400, 52))["guid"]
    b.rect("lnCheckBg", cg, b.tl(0, 0, 52, 52), mb.TILE, mb.TILE_A)
    b.frame("lnCheckFr", cg, b.tl(0, 0, 52, 52), WHITE, 255, 3.0)
    mb.tick(b, "lnTick", cg, 12, 14, 30, 26, WHITE)
    mb.label(b, "lnAck", cg, 84, 26, 1300, 80, "I ACKNOWLEDGE", mb.BTN_PT)
    mb.twin(b, "lnAck")                 # (the countdown: ui_text_db)
    return _done(main, b)


def add_notice_page(wdir):
    main = json.load(open(os.path.join(wdir, "to1", "main-menu.widget.json"), encoding="utf-8"))
    json.dump(build_page(main), open(os.path.join(wdir, "to1", PAGE + ".widget.json"), "w", encoding="utf-8"), indent=4)
    return 1


# ---- to1/kick-notice (a notification that has to be closed): the admin kick / AFK
# removal text as a box on the MP menu that stays until CLOSE, instead of the 12 s toast next to the title. The message box look
# (msgbox_widgets.py): t2r-ext kicknote.c fills it and moves the foot for the number of text lines; one CLOSE button (focused; locked for
# a moment so a held button does not close it unread).
KICK_PAGE = "kick-notice"
KICK_LINES = 2                         # the height the page is built for (kicknote.c kn_fit moves the foot for other line counts)
KICK_MAX = 6                           # the text slot's lines (= kicknote.c KN_MAX)


def kick_h(lines):
    return mb.TOP - mb.CY + lines * LINE + 40      # = mbox.c mb_body_h


def build_kick_page(main):
    b, a = _page(main, "kn")
    box, _f = mb.panel(b, a, "kn", kick_h(KICK_LINES), "KICKED FROM THE MATCH", ("CLOSE",), name="knBox")
    mb.body(b, "knMsg", box, mb.TOP, KICK_MAX, "")
    next(i for i in b.items if i["name"] == "knBtn0Fo")["visible"] = 1
    return _done(main, b)


def add_kick_page(wdir):
    main = json.load(open(os.path.join(wdir, "to1", "main-menu.widget.json"), encoding="utf-8"))
    json.dump(build_kick_page(main), open(os.path.join(wdir, "to1", KICK_PAGE + ".widget.json"), "w", encoding="utf-8"), indent=4)
    return 1
