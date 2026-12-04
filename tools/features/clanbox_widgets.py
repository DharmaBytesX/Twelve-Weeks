"""to1/clan-box: the two boxes of a clan event (tools/ext/clanbox.c fills and drives them), in the message box look (msgbox_widgets.py).
  cbPick  START THIS MISSION? over the mission pick: the mission, its three tiers and what each one brings
  cbRisk  YOUR CLAN IS AT RISK before a match of an attack: the share of the clan that is lost with what is reached now, the mission's progress
The foot note counts down before a search that goes on by itself (hidden twin). Constants = clanbox.c CB_*."""
import json
import os

import msgbox_widgets as mb
import nr_style as nr
from notice_widgets import _done, _page

PAGE = "clan-box"
H_PICK, H_RISK = 700, 870                    # content heights
NAME_CY, NAME_PT = mb.TOP + 46, 69
ROW_Y, ROW_H = mb.TOP + 150, 92              # the three tiers of cbPick
GOAL_X = 330
BIG_PT = 150
RISK_Y = mb.TOP + 2 * mb.LINE_H + 70
BIG_CY, L1_CY, L2_CY = RISK_Y + 90, RISK_Y + 58, RISK_Y + 126
MIS_Y = RISK_Y + 260                         # the hairline over the mission
MIS_CY, BAR_Y, BAR_H = MIS_Y + 76, MIS_Y + 152, 6
TICK_Y, TICK_H, TL_CY, TL_PT, TL_W = BAR_Y - 12, 30, BAR_Y + 56, 34, 620


def top(cy, h, pt):
    """the y mb.label() gives a label on cy"""
    return cy - h / 2 + round(pt * mb.DY)


def build_page(main):
    b, a = _page(main, "cb")
    box, foot = mb.panel(b, a, "cb", H_RISK, "YOUR CLAN IS AT RISK", ("BACK", "FIND MATCH"), name="cbBox")
    h = mb.CY + H_RISK
    g = b.group("cbPick", box, b.tl(0, 0, mb.FW, h), visible=0)["guid"]
    mb.label(b, "cbName", g, 0, NAME_CY, mb.FW, 100, "", NAME_PT)
    for k in range(3):
        cy = ROW_Y + k * ROW_H + 45
        mb.label(b, f"cbT{k}", g, 0, cy, 300, 80, f"TIER {k + 1}", 36, mb.GREY)
        mb.label(b, f"cbG{k}", g, GOAL_X, cy, 800, 80, "", mb.PT)
        mb.label(b, f"cbL{k}", g, mb.FW - 700, cy, 700, 80, "", mb.PT, right=1)
        if k < 2:
            mb.rule(b, f"cbR{k}", g, 0, ROW_Y + k * ROW_H + 90, mb.FW)
    mb.body(b, "cbPickMsg", g, ROW_Y + 3 * ROW_H + 30, 1, "")
    g = b.group("cbRisk", box, b.tl(0, 0, mb.FW, h), visible=0)["guid"]
    mb.body(b, "cbMsg", g, mb.TOP, 2, "")
    mb.label(b, "cbBig", g, 0, BIG_CY, 900, 200, "", BIG_PT)
    mb.label(b, "cbAt1", g, 500, L1_CY, 1300, 80, "", mb.BTN_PT)
    mb.label(b, "cbAt2", g, 500, L2_CY, 1300, 70, "", 36, mb.GREY)
    m = b.group("cbMis", g, b.tl(0, 0, mb.FW, h), visible=0)["guid"]
    mb.rule(b, "cbMisR", m, 0, MIS_Y, mb.FW)
    mb.label(b, "cbMisNm", m, 0, MIS_CY, 1200, 90, "", mb.PT)
    mb.label(b, "cbMisC", m, mb.FW - 900, MIS_CY, 900, 90, "", mb.PT, mb.GREY, right=1)
    nr.bar(b, m, "cbBar", 0, mb.FW, BAR_Y, BAR_H)
    for k in range(3):
        b.rect(f"cbTk{k}", m, b.tl(mb.FW - 3, TICK_Y, 3, TICK_H), mb.WHITE, 255)
        mb.label(b, f"cbTl{k}", m, mb.FW - TL_W, TL_CY, TL_W, 60, "", TL_PT, mb.GREY, right=1)
    mb.note(b, "cbNote", foot, "")
    mb.twin(b, "cbNote")
    return _done(main, b)


def add_clanbox_page(wdir):
    main = json.load(open(os.path.join(wdir, "to1", "main-menu.widget.json"), encoding="utf-8"))
    json.dump(build_page(main), open(os.path.join(wdir, "to1", PAGE + ".widget.json"), "w", encoding="utf-8"), indent=4)
    return 1
