"""The game's own message box as a layout for every box of ours (stock menu/message-box-yes-no_ingame.widget: no panel, the screen nearly black,
the title at the left with a hairline to its right, sentence text, a hairline, the buttons right aligned under it, the focused one outlined).

Every box is a group <pre> placed by panel(): local y 0..50 = above the title's centre line, the content starts at TOP, the second hairline and the
buttons are the group <pre>Foot at y CY + h. tools/ext/mbox.c fills titles and buttons (their places follow the text's width in the active language),
moves the foot for another content height and double-buffers every text that changes while the box is up (twin(): the "<name>B" copy).
Constants = mbox.c MB_*."""
import nr_style as nr

W, H = 3840, 2160
FW, X0 = 1902, 969                    # content width (stock), its left edge
PT, BTN_PT, SMALL_PT = 45, 41, 36
CY = 50                               # the title's centre line inside the group
TOP = CY + 72                         # where the content starts
FOOT_H, BTN_Y, BTN_H = 140, 40, 88    # the foot: hairline at 0, buttons from BTN_Y
BTN_PAD, BTN_GAP, TITLE_GAP = 28, 24, 48
WHITE, BODY, GREY, ACC, RED = 0xFFE6E6E6, 0xFFBDBDBD, 0xFF8C8C8C, 0xFFD9D86A, 0xFFFD6D51
LINE_A, DIM_A = 60, 232
LINE_H = 77                           # one text line at PT
TILE, TILE_A = 0xFF080808, 200
# a vertically centred label is drawn about 0.08 x its size too high by the engine (measured on the old ARE YOU SURE? buttons)
DY = 0.08


def top_y(h):
    """canvas y of the group for a content height of h: title + content + foot in the middle of the screen"""
    return round((1080 - (h + BTN_Y + BTN_H) / 2) / 2) * 2 - CY


def dim(b, parent, pre):
    b.image(pre + "Blur", parent, b.bleed(), "general-textures/blur-background.png", 0xFFFFFFFF, 255)
    b.rect(pre + "Dim", parent, b.bleed(), 0xFF000000, DIM_A)


def label(b, name, g, x, cy, w, h, text, pt, col=WHITE, right=0, center=0, **kw):
    """a one-line text whose capitals sit in the middle of cy"""
    y = cy - h / 2 + round(pt * DY)
    align = 1 if center else 2 if right else 0
    return b.text(name, g, b.tl(x, y, w, h), text, pt, col, align=align, **kw)


def twin(b, name):
    """the hidden copy <name>B of a text that changes while it is on screen (t2r-ext ui_text_db: a gui2 text whose string changes draws nothing for a frame)"""
    it = next(i for i in b.items if i["name"] == name)
    return b.add("Text", name + "B", it["parent"], **{k: v for k, v in it.items() if k not in ("guid", "parent", "name", "class", "visible", "depth")}, visible=0)


def rule(b, name, g, x, y, w):
    return b.add("Polyline", name, g, **b.tl(x, y - 5, w, 10), **b.col(WHITE), closed=0, lineWidth=2.0, pointsUv=[0.0, 0.5, 1.0, 0.5], **{"color.a": LINE_A})


def panel(b, parent, pre, h, title, buttons, name=None, x=X0, y=None):
    """-> (the group's guid, the foot's guid). buttons: their English labels, left to right."""
    g = b.group(name or pre, parent, b.tl(x, top_y(h) if y is None else y, FW, CY + h + FOOT_H))["guid"]
    label(b, pre + "Title", g, 0, CY, FW, 100, title, PT)
    # built 1000 long with its left end as the pivot: mbox.c places it after the title
    b.add("Polyline", pre + "Rule", g, **nr.lpiv(nr.est(title, PT) + TITLE_GAP, CY - 5, nr.RULE_W0, 10), **b.col(WHITE), closed=0, lineWidth=2.0,
          pointsUv=[0.0, 0.5, 1.0, 0.5], **{"color.a": LINE_A})
    f = b.group(pre + "Foot", g, b.tl(0, CY + h, FW, FOOT_H))["guid"]
    rule(b, pre + "FootRule", f, 0, 0, FW)
    for i, lab in enumerate(buttons):
        bg = b.group(f"{pre}Btn{i}", f, b.tl(FW - 300 * (len(buttons) - i), BTN_Y, 1200, BTN_H))["guid"]
        n = f"{pre}Btn{i}"
        b.rect(n + "Hit", bg, nr.lpiv(0, 0, nr.RULE_W0, BTN_H), 0xFFFFFFFF, nr.HIT_A)
        fo = b.group(n + "Fo", bg, b.tl(0, 0, 1200, BTN_H), visible=0)["guid"]
        b.rect(n + "Fill", fo, nr.lpiv(0, 0, nr.RULE_W0, BTN_H), 0xFFFFFFFF, 28)
        nr.focus_frame(b, fo, n + "Fr", visible=1)
        # the label's pivot is its centre: mbox.c puts it in the middle of the laid out button
        b.text(n + "Tx", bg, {"anchorMinN.x": 0.0, "anchorMinN.y": 0.0, "anchorMaxN.x": 0.0, "anchorMaxN.y": 0.0, "pivotN.x": 0.5, "pivotN.y": 0.5,
                              "pivotAs.x": 150.0, "pivotAs.y": BTN_H / 2 + round(BTN_PT * DY), "rectSizeDelta.width": 1100.0, "rectSizeDelta.height": float(BTN_H)},
               lab, BTN_PT, WHITE, align=1)
    return g, f


def body(b, name, g, y, lines, text, x=0, w=FW, pt=PT, col=BODY, **kw):
    return b.text(name, g, b.tl(x, y, w, lines * LINE_H), text, pt, col, multiline=1, valign=0, **kw)


def note(b, name, f, text="", col=GREY, w=1000, pt=SMALL_PT, visible=1):
    """a small line at the left of the buttons"""
    return b.text(name, f, b.tl(0, BTN_Y - 6 + round(pt * DY), w, BTN_H + 12), text, pt, col, multiline=1, valign=1, visible=visible)


def field(b, name, g, x, y, w, h, focus=1):
    b.rect(name + "Bg", g, b.tl(x, y, w, h), TILE, TILE_A)
    b.frame(name + "Fr", g, b.tl(x, y, w, h), WHITE, LINE_A, 2.0)
    if focus:
        b.frame(name + "Fo", g, b.tl(x, y, w, h), WHITE, 255, 2.0, visible=0)


def tick(b, name, g, x, y, w, h, col, lw=5.0, visible=0):
    it = b.add("Polyline", name, g, **b.tl(x, y, w, h), **b.col(col), closed=0, lineWidth=lw, pointsUv=[0.0, 0.53, 0.35, 1.0, 1.0, 0.0], **{"color.a": 255})
    it["visible"] = visible
    return it


def demo(items, pre, focus=-1):
    """lay the title and the buttons out in a built page the way mbox.c does (offline previews)"""
    by = {i["name"]: i for i in items}
    tw = width(by[pre + "Title"]["text"], PT)
    by[pre + "Rule"].update({"pivotAs.x": float(tw + TITLE_GAP), "rectSizeDelta.width": float(FW - tw - TITLE_GAP)})
    n = 0
    while f"{pre}Btn{n}" in by:
        n += 1
    x = FW
    for i in reversed(range(n)):
        nm = f"{pre}Btn{i}"
        w = width(by[nm + "Tx"]["text"], BTN_PT) + 2 * BTN_PAD
        x -= w
        by[nm]["pivotAs.x"] = float(x)
        for k in ("Hit", "Fill"):
            by[nm + k]["rectSizeDelta.width"] = float(w)
        nr.demo_frame(by, nm + "Fr", 0, 0, w, BTN_H)
        by[nm + "Tx"]["pivotAs.x"] = w / 2
        by[nm + "Fo"]["visible"] = int(i == focus)
        x -= BTN_GAP


_CWF = None


def width(t, pt):
    """= nrui.c nr_twf"""
    global _CWF
    if _CWF is None:
        import os
        import re
        src = open(os.path.join(os.path.dirname(os.path.abspath(__file__)), "..", "ext", "nrui.c"), encoding="utf-8").read()
        _CWF = [float(v) for v in re.findall(r"([0-9.]+)f", re.search(r"NR_CWF\[95\] = \{(.*?)\};", src, re.S).group(1))]
    return sum(_CWF[ord(c) - 32] if 32 <= ord(c) < 127 else 0.66 for c in t) * pt * 1.06
