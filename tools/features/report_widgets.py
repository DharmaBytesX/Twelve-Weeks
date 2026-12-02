"""REPORT PLAYER ("make a box similar like the ARE YOU SURE box when you try to leave match, but make it open when you click a warning
icon button next to voip speaker in esc menu that will allow to report a player for various reasons: Cheating, Exploiting, VOIP Abuse (music/slurs),
etc and a box that will allow them to describe the report, remember to lock input when typing in the box"). t2r-ext report.c drives all of it.

to1/pause-menu (the ESC menu):
  team<t>_row<r>_rpIcon / rpIconH   the warning icon (report_icon.py art) left of the row's speaker (voice_widgets vcIcon), hidden; rpIconH is the same
                                    icon in amber, shown under the cursor. report.c shows them on every other player's row; sbteam.c moves them with the row.
  rpBox (depth 40, above the page)  the game's own message box (msgbox_widgets.py):
    rpBlur / rpDim, rpPanelG > rpTitle(B), rpRule,
      rpBody > rpPl > Hl / Prev / Name(B) / Next (the player, < > to change), rpR<i> > Hl / On / Tx (7 reasons, 2 columns),
               rpTxLab, rpTxCnt(B), rpFld > Bg / Fr / Fo / Tx(B) / Ph (the description, 200 characters),
      rpMsg (the result text, hidden),
      rpFoot > rpHint(B) / rpErr(B) (the line left of the buttons), rpBtn0 (SEND REPORT) / rpBtn1 (CANCEL) > Hit / Fo / Tx(B)
  (B) = has the hidden twin of a text that changes while the box is up (mbox.c mb_text)
Call AFTER voice_widgets.add_voice_rows (the speaker's place). Idempotent; returns the widget count.
"""
import json
import os
import re
import copy

import msgbox_widgets as mb
import t2guid
from clan_widgets import Builder, _templates

W, H = 3840, 2160
AMBER = 0xFFFFB040
REASONS = ("CHEATING", "EXPLOITING", "VOICE ABUSE (MUSIC / SLURS)", "CHAT ABUSE", "OFFENSIVE NAME", "GRIEFING", "OTHER")   # = report.c RP_REASON
Y_PL, PL_H = mb.CY + 60, 88
Y_RS0, RS_DY, RS_H = mb.CY + 180, 96, 84
Y_TXLAB, Y_FLD, FLD_H = mb.CY + 580, mb.CY + 650, 310       # (4 lines of 200 characters fit)
BOX_H = 1000                                                # content height (= report.c RP_H_FORM)
ROW_PT, LAB_PT = 36, 32
DEPTH = 40.0
RP_W, RP_H, RP_GAP = 54, 48, 12          # = voice_widgets SB_W / SB_H; the icon sits RP_GAP left of the speaker


def _focus(b, name, g, w, h):
    """the focused row: a light fill with a white line above and below"""
    hl = b.group(name, g, b.tl(0, 0, w, h), visible=0)["guid"]
    b.rect(name + "F", hl, b.tl(0, 0, w, h), 0xFFFFFFFF, 30)
    b.rect(name + "T", hl, b.tl(0, 0, w, 4), 0xFFFFFFFF, 255)
    b.rect(name + "B", hl, b.tl(0, h - 4, w, 4), 0xFFFFFFFF, 255)


def add_report_box(b, parent):
    top = b.group("rpBox", parent, b.tl(0, 0, W, H), visible=0, depth=DEPTH)["guid"]
    mb.dim(b, top, "rp")
    box, foot = mb.panel(b, top, "rp", BOX_H, "REPORT PLAYER", ("SEND REPORT", "CANCEL"), name="rpPanelG")
    mb.twin(b, "rpTitle")
    body = b.group("rpBody", box, b.tl(0, 0, mb.FW, mb.CY + BOX_H))["guid"]
    # the player: < NAME > (left / right, or a click on the arrows, picks another player of the match)
    pg = b.group("rpPl", body, b.tl(0, Y_PL, mb.FW, PL_H))["guid"]
    _focus(b, "rpPlHl", pg, mb.FW, PL_H)
    mb.label(b, "rpPlLab", pg, 28, PL_H / 2, 400, 80, "PLAYER", LAB_PT, mb.GREY)
    mb.label(b, "rpPlPrev", pg, mb.FW - 28 - 1020, PL_H / 2, 60, 80, "<", mb.PT, mb.WHITE)
    mb.label(b, "rpPlName", pg, mb.FW - 28 - 960, PL_H / 2, 900, 80, "", mb.PT, mb.WHITE, center=1)
    mb.twin(b, "rpPlName")
    mb.label(b, "rpPlNext", pg, mb.FW - 28 - 60, PL_H / 2, 60, 80, ">", mb.PT, mb.WHITE, right=1)
    colw = (mb.FW - 40) / 2
    for i, lab in enumerate(REASONS):
        x, y = (i % 2) * (colw + 40), Y_RS0 + (i // 2) * RS_DY
        g = b.group("rpR%d" % i, body, b.tl(x, y, colw, RS_H))["guid"]
        b.rect("rpR%dBg" % i, g, b.tl(0, 0, colw, RS_H), mb.TILE, 150)
        _focus(b, "rpR%dHl" % i, g, colw, RS_H)
        mb.tick(b, "rpR%dOn" % i, g, colw - 72, 28, 36, 30, mb.ACC)
        mb.label(b, "rpR%dTx" % i, g, 28, RS_H / 2, colw - 130, 80, lab, ROW_PT, mb.WHITE)
    b.text("rpTxLab", body, b.tl(0, Y_TXLAB, 900, 56), "WHAT HAPPENED?", LAB_PT, mb.GREY)
    b.text("rpTxCnt", body, b.tl(mb.FW - 400, Y_TXLAB, 400, 56), "0 | 200", LAB_PT, mb.GREY, align=2)
    mb.twin(b, "rpTxCnt")
    f = b.group("rpFld", body, b.tl(0, Y_FLD, mb.FW, FLD_H))["guid"]
    mb.field(b, "rpFld", f, 0, 0, mb.FW, FLD_H)
    b.text("rpFldTx", f, b.tl(28, 18, mb.FW - 56, FLD_H - 36), "", ROW_PT, mb.WHITE, multiline=1, valign=0)
    mb.twin(b, "rpFldTx")
    b.text("rpFldPh", f, b.tl(28, 18, mb.FW - 56, FLD_H - 36), "Optional. Tell us what happened.", ROW_PT, mb.GREY, multiline=1, valign=0)
    b.text("rpMsg", box, b.tl(0, mb.TOP, mb.FW, 3 * mb.LINE_H), "", mb.PT, mb.BODY, multiline=1, valign=0, visible=0)
    mb.note(b, "rpHint", foot)
    mb.twin(b, "rpHint")
    mb.note(b, "rpErr", foot, col=mb.RED)
    mb.twin(b, "rpErr")
    for n in ("rpBtn0Tx", "rpBtn1Tx"):
        mb.twin(b, n)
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
