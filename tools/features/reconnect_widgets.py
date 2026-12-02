"""to1/reconnect: RECONNECT? on the MP menu after the connection to a running match was lost (tools/ext/reconnect.c fills and drives it). The message
box (msgbox_widgets.py) with a map card: the map's picture, its name top left, the lives with the faction logos or the interrogation state top right,
the mode bottom left, the match clock bottom right; under it the time the spot is still held, with a bar.

Every text that changes while the box is up has the hidden twin (twin()): the clock, both lives, the held time. Constants = reconnect.c RC_*."""
import json
import os

import interrogation_hud_widgets as ih
import msgbox_widgets as mb
import nr_style as nr
from choose_widgets import LOGO
from notice_widgets import _done, _page

PAGE = "reconnect"
MAP_Y, MAP_H, INSET = mb.CY + 266, 470, 44
HELD_CY = MAP_Y + MAP_H + 60 + 40
BAR_Y, BAR_H = MAP_Y + MAP_H + 160, 6
BOX_H = 968                                  # content height
ART_H = mb.FW * 9 // 16
Z, ROW_DY = 1.55, 70                         # the interrogation rows: the HUD's own, larger
LOGO_WH = {"W": (414, 504), "S": (258, 504)}
STRIP, NSTRIP, STRIP_A = 7, 30, 13         # the dark edges: nested rects (side by side ones would show seams), together about 80 %


def _logo(b, g, name, k, cx, cy, h):
    w = h * LOGO_WH[k][0] / LOGO_WH[k][1]
    b.image(name, g, b.tl(cx - w / 2, cy - h / 2, w, h), LOGO[k], 0xFFECECEC, 255)


def build_page(main):
    b, a = _page(main, "rc")
    box, foot = mb.panel(b, a, "rc", BOX_H, "RECONNECT?", ("LEAVE MATCH", "RECONNECT"), name="rcBox")
    mb.body(b, "rcMsg", box, mb.TOP, 2, "You lost connection to a match that is still running.\nYour spot, score and items are kept until the time is up.")
    # the map card: the 16:9 picture cropped by a clip group, darker at the top and the bottom under the texts
    card = b.group("rcCard", box, b.tl(0, MAP_Y, mb.FW, MAP_H))["guid"]
    clip = b.group("rcClip", card, b.tl(0, 0, mb.FW, MAP_H))
    clip["isMaskOrClip"] = 1
    b.image("rcMap", clip["guid"], b.tl(0, -(ART_H - MAP_H) // 2, mb.FW, ART_H), "streaming/menus/to1/map-pvp-forest.png", 0xFFFFFFFF, 255)
    for i in range(NSTRIP):
        h = (i + 1) * STRIP
        b.rect(f"rcSt{i}", clip["guid"], b.tl(0, 0, mb.FW, h), 0xFF000000, STRIP_A)
        b.rect(f"rcSb{i}", clip["guid"], b.tl(0, MAP_H - h, mb.FW, h), 0xFF000000, STRIP_A)
    mb.rule(b, "rcMapT", card, 0, 0, mb.FW)
    mb.rule(b, "rcMapB", card, 0, MAP_H, mb.FW)
    r, ty = mb.FW - INSET, 69
    mb.label(b, "rcMapNm", card, INSET, ty, 900, 90, "", mb.PT)
    mb.label(b, "rcMode", card, INSET, MAP_H - 59, 900, 90, "", mb.PT)
    mb.label(b, "rcClock", card, r - 400, MAP_H - 59, 400, 80, "", 36, mb.BODY, right=1)
    mb.twin(b, "rcClock")
    lv = b.group("rcLives", card, b.tl(0, 0, mb.FW, MAP_H), visible=0)["guid"]
    mb.label(b, "rcLb", lv, r - 110, ty, 110, 90, "", mb.PT, right=1)
    mb.label(b, "rcLa", lv, r - 370, ty, 110, 90, "", mb.PT, right=1)
    for n in ("rcLa", "rcLb"):
        mb.twin(b, n)
    b.rect("rcLsep", lv, b.tl(r - 210, ty - 26, 4, 52), mb.WHITE, 90)
    _logo(b, lv, "rcLogoW", "W", r - 385, ty, 76)
    _logo(b, lv, "rcLogoS", "S", r - 100, ty, 88)
    it = b.group("rcInt", card, b.tl(0, 0, mb.FW, MAP_H), visible=0)["guid"]
    x0, h = r - ih.CONT_W * Z, ih.SEG_H * Z
    lx = ih.SEGS * ih.SEG_W + (ih.SEGS - 1) * ih.SEG_GAP + ih.LOCK_GAP
    for row, col in enumerate((ih.BLUE, ih.RED)):
        y = ty - 18 + row * ROW_DY
        for i in range(ih.SEGS):
            x = x0 + i * (ih.SEG_W + ih.SEG_GAP) * Z
            b.rect(f"rcT{row}{i}", it, b.tl(x, y, ih.SEG_W * Z, h), 0xFFFFFFFF, 90)
            b.rect(f"rcF{row}{i}", it, b.tl(x, y, ih.SEG_W * Z, h), col, 255, visible=0)
        ih._padlock(b, it, f"rcK{row}", x0 + lx * Z, y - 10 * Z, col, 235, 0.9 * Z)
        for k in range(ih.PIPS):
            x = x0 + (lx + ih.LOCK_W + ih.PIP_LGAP + k * (ih.PIP_W + ih.PIP_GAP)) * Z
            b.rect(f"rcPt{row}{k}", it, b.tl(x, y, ih.PIP_W * Z, h), 0xFFFFFFFF, 90)
            b.rect(f"rcPf{row}{k}", it, b.tl(x, y, ih.PIP_W * Z, h), col, 255, visible=0)
        _logo(b, it, f"rcIlogo{row}", "WS"[row], x0 - 52, y + h / 2, 60)
    mb.label(b, "rcHeld", box, 0, HELD_CY, 900, 80, "SPOT HELD", mb.BTN_PT, mb.GREY)
    mb.label(b, "rcLeft", box, mb.FW - 500, HELD_CY, 500, 80, "", mb.PT, right=1)
    mb.twin(b, "rcLeft")
    nr.bar(b, box, "rcBar", 0, mb.FW, BAR_Y, BAR_H)
    mb.note(b, "rcNote", foot, "Leaving counts as quitting.")
    return _done(main, b)


def add_reconnect_page(wdir):
    main = json.load(open(os.path.join(wdir, "to1", "main-menu.widget.json"), encoding="utf-8"))
    json.dump(build_page(main), open(os.path.join(wdir, "to1", PAGE + ".widget.json"), "w", encoding="utf-8"), indent=4)
    return 1
