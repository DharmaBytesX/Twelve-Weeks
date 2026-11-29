"""REPORT PLAYER ("make a box similar like the ARE YOU SURE box when you try to leave match, but make it open when you click a warning
icon button next to voip speaker in esc menu that will allow to report a player for various reasons: Cheating, Exploiting, VOIP Abuse (music/slurs),
etc and a box that will allow them to describe the report, remember to lock input when typing in the box"). t2r-ext report.c drives all of it.

to1/pause-menu (the ESC menu):
  team<t>_row<r>_rpIcon / rpIconH   the warning icon (report_icon.py art) left of the row's speaker (voice_widgets vcIcon), hidden; rpIconH is the same
                                    icon in amber, shown under the cursor. report.c shows them on every other player's row; sbteam.c moves them with the row.
  rpBox (depth 40, above the page)  the box in the ARE YOU SURE look (pause_restyle_widgets.add_leave_box = notice_widgets' kick notice):
    rpDim, rpPanelG > rpPanel(+Fr), rpTitle, rpRule,
      rpBody > rpPlHl / rpPlPrev / rpPlName / rpPlNext (the player, < > to change), rpRsLab, rpR<i> > Hl / Bx / On / Tx (7 reasons, 2 columns),
               rpTxLab, rpTxCnt, rpFld > Bg / Fr / Fo / Tx / Ph (the description, 200 characters),
      rpMsg (the result text, hidden), rpErr (one red line above the buttons),
      rpBtn0 (SEND REPORT) / rpBtn1 (CANCEL) > Bg / Fr / Fo / Tx,
    rpHint > rpHintIc0 / rpHintTx0 / rpHintIc1 / rpHintTx1 (prompts under the box)
Call AFTER voice_widgets.add_voice_rows (the speaker's place). Idempotent; returns the widget count.
"""
import json
import os
import re
import copy

import t2guid
from clan_widgets import Builder, _templates

W, H = 3840, 2160
BW, PAD = 1800, 112
WHITE, BODY, DIM, FRAME, FOCUS, FILL, BTN_FILL = 0xFFECE9E2, 0xFFB2AEA6, 0xFF787670, 0xFF4E4E4E, 0xFFE6E6E6, 0xFF090A0C, 0xFF060708
RED, AMBER = 0xFFFD6D51, 0xFFFFB040
TITLE_PT, NAME_PT, ROW_PT, LAB_PT, FLD_PT, BTN_PT, HINT_PT, MSG_PT = 64, 52, 34, 30, 34, 46, 34, 46
REASONS = ("CHEATING", "EXPLOITING", "VOICE ABUSE (MUSIC / SLURS)", "CHAT ABUSE", "OFFENSIVE NAME", "GRIEFING", "OTHER")   # = report.c RP_REASON
Y_TITLE, Y_RULE, Y_PL, PL_H = 84, 224, 254, 96
Y_RSLAB, Y_RS0, RS_DY, RS_H = 374, 430, 80, 72
Y_TXLAB, Y_FLD, FLD_H = 760, 812, 290       # (4 lines of 200 characters fit at FLD_PT)
Y_ERR, Y_BTN, BTN_W, BTN_H, BTN_GAP = 1118, 1180, 688, 124, 40
BH = Y_BTN + BTN_H + 80
DEPTH = 40.0
RP_W, RP_H, RP_GAP = 54, 48, 12          # = voice_widgets SB_W / SB_H; the icon sits RP_GAP left of the speaker


def box_xy():
    return (W - BW) / 2, (H - BH) / 2 - 40


def add_report_box(b, parent):
    bx, by = box_xy()
    inner = BW - 2 * PAD
    top = b.group("rpBox", parent, b.tl(0, 0, W, H), visible=0, depth=DEPTH)["guid"]
    b.rect("rpDim", top, b.bleed(), 0xFF000000, 215)
    box = b.group("rpPanelG", top, b.tl(bx, by, BW, BH))["guid"]
    b.rect("rpPanel", box, b.fill(), FILL, 246)
    b.frame("rpPanelFr", box, b.fill(), 0xFF464646, 255, 2.0)
    b.text("rpTitle", box, b.tl(PAD, Y_TITLE, inner, 110), "REPORT PLAYER", TITLE_PT, WHITE, align=1, tracking=6)
    b.line("rpRule", box, PAD, Y_RULE, BW - PAD, Y_RULE, 0xFF3A3A3A, 255, 2.0)
    body = b.group("rpBody", box, b.fill())["guid"]
    # the player: < NAME > (left / right, or a click on the arrows, picks another player of the match)
    b.rect("rpPlHl", body, b.tl(PAD, Y_PL, inner, PL_H), 0xFFFFFFFF, 14, visible=0)
    cx = PAD + inner / 2
    b.text("rpPlPrev", body, b.tl(cx - 560, Y_PL, 90, PL_H), "<", NAME_PT, BODY, align=1)
    b.text("rpPlName", body, b.tl(cx - 460, Y_PL, 920, PL_H), "", NAME_PT, WHITE, align=1, tracking=2)
    b.text("rpPlNext", body, b.tl(cx + 470, Y_PL, 90, PL_H), ">", NAME_PT, BODY, align=1)
    b.text("rpRsLab", body, b.tl(PAD, Y_RSLAB, 900, 44), "REASON", LAB_PT, DIM, tracking=5)
    colw = inner / 2
    for i, label in enumerate(REASONS):
        x, y = PAD + (i % 2) * colw, Y_RS0 + (i // 2) * RS_DY
        g = b.group("rpR%d" % i, body, b.tl(x, y, colw - 20, RS_H))["guid"]
        b.rect("rpR%dHl" % i, g, b.fill(), 0xFFFFFFFF, 14, visible=0)
        b.frame("rpR%dBx" % i, g, b.tl(16, 20, 32, 32), FRAME, 255, 3.0)
        b.rect("rpR%dOn" % i, g, b.tl(24, 28, 16, 16), RED, 255, visible=0)
        b.text("rpR%dTx" % i, g, b.tl(70, 0, colw - 110, RS_H), label, ROW_PT, BODY, tracking=2)
    b.text("rpTxLab", body, b.tl(PAD, Y_TXLAB, 900, 44), "WHAT HAPPENED?", LAB_PT, DIM, tracking=5)
    b.text("rpTxCnt", body, b.tl(PAD + inner - 400, Y_TXLAB, 400, 44), "0 / 200", LAB_PT, DIM, align=2, tracking=3)
    f = b.group("rpFld", body, b.tl(PAD, Y_FLD, inner, FLD_H))["guid"]
    b.rect("rpFldBg", f, b.fill(), 0xFF101114, 255)
    b.frame("rpFldFr", f, b.fill(), FRAME, 255, 2.0)
    b.frame("rpFldFo", f, b.fill(), FOCUS, 255, 4.0, visible=0)
    b.text("rpFldTx", f, b.tl(24, 16, inner - 48, FLD_H - 32), "", FLD_PT, WHITE, multiline=1, valign=0, tracking=2)
    b.text("rpFldPh", f, b.tl(24, 16, inner - 48, FLD_H - 32), "Optional. Tell us what happened.", FLD_PT, DIM, multiline=1, valign=0, tracking=2)
    b.text("rpMsg", box, b.tl(PAD, Y_RULE + 90, inner, 640), "", MSG_PT, BODY, align=1, multiline=1, valign=0, tracking=3, visible=0)
    b.text("rpErr", box, b.tl(PAD, Y_ERR, inner, 50), "", LAB_PT, RED, align=1, tracking=3)
    x0 = (BW - 2 * BTN_W - BTN_GAP) / 2
    for i, label in enumerate(("SEND REPORT", "CANCEL")):
        g = b.group("rpBtn%d" % i, box, b.tl(x0 + i * (BTN_W + BTN_GAP), Y_BTN, BTN_W, BTN_H))["guid"]
        b.rect("rpBtn%dBg" % i, g, b.fill(), BTN_FILL, 255)
        b.frame("rpBtn%dFr" % i, g, b.fill(), FRAME, 255, 2.0)
        b.frame("rpBtn%dFo" % i, g, b.fill(), FOCUS, 255, 4.0, visible=0)
        b.text("rpBtn%dTx" % i, g, b.fill(), label, BTN_PT, WHITE, align=1, tracking=4)
    hg = b.group("rpHint", top, b.tl(bx, by + BH + 44, BW, 60))["guid"]
    b.image("rpHintIc0", hg, b.tl(0, 2, 56, 56), "menu:select", 0xFFFFFFFF)
    b.text("rpHintTx0", hg, b.tl(76, 0, 600, 60), "SELECT", HINT_PT, DIM, tracking=4)
    b.image("rpHintIc1", hg, b.tl(560, 2, 56, 56), "menu:back", 0xFFFFFFFF)
    b.text("rpHintTx1", hg, b.tl(636, 0, 700, 60), "CANCEL", HINT_PT, DIM, tracking=4)
    return top


def add_report_rows(items):
    """team<t>_row<r>_rpIcon(+H) next to each vcIcon (= the speaker's place, voice_widgets.add_voice_rows) of this page's items. Returns the count."""
    items[:] = [i for i in items if not re.match(r"team\d_row\d_rpIcon(H)?$", i["name"])]
    n = 0
    for vc in [i for i in items if re.match(r"team\d_row\d_vcIcon$", i["name"])]:
        for suf, tint in (("", 0xFFFFFFFF), ("H", AMBER)):
            v = copy.deepcopy(vc)
            v.update({"guid": t2guid.guid(), "name": vc["name"][:-len("vcIcon")] + "rpIcon" + suf, "visible": 0, "path": "streaming/t2r/icons/report.png",
                      "tint.start": tint, "tint.end": tint, "pivotAs.x": float(vc["pivotAs.x"]) - RP_GAP - RP_W,
                      "rectSizeDelta.width": float(RP_W), "rectSizeDelta.height": float(RP_H)})
            items.append(v)
            n += 1
    return n


def add_report(wdir):
    """to1/pause-menu: the row icons + the box. Idempotent. Returns the number of widgets added."""
    path = os.path.join(wdir, "to1", "pause-menu.widget.json")
    if not os.path.exists(path):
        return 0
    w = json.load(open(path, encoding="utf-8"))
    items = w["items"]
    n = add_report_rows(items)
    if not any(i["name"] == "rpBox" for i in items):
        main = json.load(open(os.path.join(wdir, "to1", "main-menu.widget.json"), encoding="utf-8"))
        t, _, _ = _templates(main)
        anim = next(i for i in items if i["name"] == "anim-group")
        b = Builder(t)
        add_report_box(b, anim["guid"])
        items.extend(b.items)
        n += len(b.items)
    json.dump(w, open(path, "w", encoding="utf-8"), indent=4)
    return n
