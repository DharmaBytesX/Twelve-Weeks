"""CUSTOMIZE | WEAPONS (to1/customize-weapons): the workbench view (tools/ext/customize_weapons.c).

The same header as CUSTOMIZE with the CHARACTER | WEAPONS switch, a bar of gun pictures (Q / E or a click: one gun each), the gun's name
with a rule, one card per model of that gun (a check on the one that is used, a padlock on one that is not unlocked), a drag hint and the prompts. The right part stays clear: the
bench with the gun on it is drawn there by the game, in the menu scene.
Widget space 3840 x 2160. Images: the gun bar + Q / E + the cards + the check + the padlock, under gui2's 32."""
import copy
import json
import os
import re
import sys

HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, HERE)
import nr_style as nr  # noqa: E402
import t2guid  # noqa: E402
import customize_widgets as CW  # noqa: E402
from clan_widgets import Builder, _templates  # noqa: E402

PAGE = "customize-weapons"
# (weapon id, shown name, HUD picture, its models' cards (name, picture)) - the list is tools/ext/gun_models.h GM_GUN (read here)
def _guns():
    src = open(os.path.join(HERE, "..", "ext", "gun_models.h"), encoding="utf-8").read()
    src = src.replace('GM_IC "', '"streaming/t2r/icons/').replace('GM_HUD "', '"hud/weapons/guns/')
    out = []
    for line in src.split("\n"):
        m = re.match(r'    \{"([^"]+)", "([^"]+)", "([^"]+)", (\d+), \{', line)
        if m:
            out.append((m.group(1), m.group(2), m.group(3), []))
            continue
        m = re.match(r'        \{"([^"]+)", "([^"]+)", "([^"]+)", [-0-9.]', line)
        if m and out:             # the card's picture: a 3D render of the model (tools/models/gun_cards.py)
            out[-1][3].append((m.group(2), CW.ICONS + "czw-%s-%s.png" % (out[-1][0], m.group(1))))
    return tuple((w, n, ic, tuple(c)) for w, n, ic, c in out)


GUNS = _guns()
NCARD = 5                                      # = gun_models.h GM_NMODEL
CELL, CELL_GAP, BAR_X0 = 190, 22, 310          # gun bar: = customize_weapons.c CZW_BAR_*
NSLOT = 5                                      # the bar shows this many of the guns; < and > say that there are more that way
BAR_PW, BAR_PH = 170, 84
BAR_X1 = BAR_X0 + NSLOT * (CELL + CELL_GAP) - CELL_GAP
L_X, R_X = BAR_X0 - 40, BAR_X1 + 40
Q_X, E_X = 174, R_X + 96
NAME_X, NAME_CY = CW.ITEM_X, CW.ITEM_CY
RULE_X1 = 1310
FADE = "streaming/t2r/clan/menu-shade.png"
FADES = {"bgLeft0": (-2300, -2500, 4100, 7000, 255), "bgLeft1": (-2300, -2500, 4100, 7000, 255), "bgLeft2": (-2300, -2500, 4100, 7000, 255),
         "bgRight": (2950, -2500, 4600, 7000, 190), "bgLow": (-2500, 1560, 9000, 4200, 230), "bgTop": (-2500, -3790, 9000, 4200, 200),
         # soft black behind the gun bar and the CHARACTER | WEAPONS switch (top right), and behind the prompts (bottom right): they
         # were hard to read over the lit table. The shade's own edges fade over 1/4 of its width and 1/8 of its height
         "bgSwitch": (900, -1250, 5400, 1800, 255), "bgPrompts": (1150, 1620, 5200, 2400, 255)}
BENCH_CX = 2500                                # the drag hint: under the gun


def window(gun):
    """the first gun the bar shows: the chosen one in the middle, except near the ends (= customize_weapons.c czw_off)"""
    return max(0, min(gun - NSLOT // 2, len(GUNS) - NSLOT))


def build_page(main):
    t, root0, anim0 = _templates(main)
    b = Builder(t)
    root = copy.deepcopy(root0); root.update(guid=t2guid.guid())
    anim = copy.deepcopy(anim0); anim.update(guid=t2guid.guid(), parent=root["guid"])
    b.items += [root, anim]
    a = anim["guid"]
    # the list's side is nearly black and clears over the middle; the other edges darken a little (the gun lies in a pool of light). The
    # main menu's feathered shade, stretched so that one feather is on the screen: strips of rects would show as bands over a lit table
    for n, (x, y, gw, gh, al) in FADES.items():
        b.image(n, a, b.tl(x, y, gw, gh), FADE, 0xFFFFFFFF, al)
    b.text("title", a, CW.tlm(CW.HEAD_X, CW.HEAD_CY - 45, 440, 90), "CUSTOMIZE", CW.HEAD_PT, CW.PREV, tracking=2)
    b.rect("titleDiv", a, b.tl(CW.HEAD_DIV_X - 1, CW.HEAD_CY - 25, 2, 50), CW.WHITE, CW.LINE_A * 2)
    b.text("titleSub", a, CW.tlm(CW.HEAD_SUB_X, CW.HEAD_CY - 45, 900, 90), "WEAPONS", CW.HEAD_PT, CW.WHITE, tracking=2)
    b.rect("titleRule", a, b.tl(CW.HEAD_RULE_X0, CW.HEAD_CY - 1, CW.SW_RULE_X1 - CW.HEAD_RULE_X0, 2), CW.WHITE, CW.LINE_A)
    CW.build_switch(b, a, 1)
    # ------------------------------------------------------------ the gun bar
    g = b.group("guns", a, b.tl(0, 0, 3840, 2160))["guid"]
    b.image("gnQ", g, b.ctr(Q_X, CW.BAR_CY, CW.GLYPH, CW.GLYPH), "menu:prev", CW.WHITE)
    b.rect("gnQHit", g, b.ctr(Q_X, CW.BAR_CY, 100, 100), CW.WHITE, CW.HIT_A)
    for i in range(NSLOT):
        x = BAR_X0 + i * (CELL + CELL_GAP) + CELL / 2
        b.image(f"gn{i}", g, b.ctr(x, CW.BAR_CY, BAR_PW, BAR_PH), GUNS[i][2], CW.WHITE, CW.TAB_A_OFF, scaleMode="StretchAspect")
    for n, x, s in (("gnL", L_X, "<"), ("gnR", R_X, ">")):
        b.text(n, g, b.ctr(x, CW.BAR_CY - 10, 80, 90), s, 56, CW.WHITE, align=1)
        b.rect(n + "Hit", g, b.ctr(x, CW.BAR_CY, 76, 110), CW.WHITE, CW.HIT_A)
    b.image("gnE", g, b.ctr(E_X, CW.BAR_CY, CW.GLYPH, CW.GLYPH), "menu:next", CW.WHITE)
    b.rect("gnEHit", g, b.ctr(E_X, CW.BAR_CY, 100, 100), CW.WHITE, CW.HIT_A)
    # ------------------------------------------------------------ the gun's name + rule, the model cards
    b.text("gnName", a, CW.tlm(NAME_X, NAME_CY - 40, 1000, 80), GUNS[0][1], CW.ITEM_PT, CW.WHITE, tracking=2)
    b.rect("gnRule", a, b.tl(CW.GRID_X, NAME_CY + 46, RULE_X1 - CW.GRID_X, 2), CW.WHITE, CW.LINE_A)      # (under the name: it never has to move)
    for i in range(NCARD):
        x, y = CW.card_xy(i)
        c = b.group(f"cd{i}", a, b.tl(x, y, CW.CARD_W, CW.CARD_H), visible=1 if i == 0 else 0)["guid"]
        b.rect(f"cdCard{i}", c, b.fill(), 0xFF2A2826, 255)
        b.image(f"cdPic{i}", c, b.tl(0, 0, CW.CARD_W, CW.CARD_H), GUNS[0][3][0][1], CW.WHITE, 255, scaleMode="StretchAspect")
        b.text(f"cdNm{i}", c, b.tl(22, 196, CW.CARD_W - 74, 70), "STANDARD", 24, 0xFFE6E6E6, tracking=1, multiline=1, valign=2)
        b.rect(f"cdTop{i}", c, b.tl(0, -1, CW.CARD_W, 2), 0xFFDADADA, 255, visible=1 if i == 0 else 0)
        b.rect(f"cdBot{i}", c, b.tl(0, CW.CARD_H - 1, CW.CARD_W, 2), 0xFFDADADA, 255, visible=1 if i == 0 else 0)
        b.image(f"cdEq{i}", c, b.tl(CW.CARD_W - 24 - 64, CW.CARD_H - 10 - 64, 64, 64), CW.ICONS + "cz-check.png", CW.WHITE, 255, visible=1 if i == 0 else 0)
        b.image(f"cdLock{i}", c, b.tl(24, 10, 64, 64), CW.ICONS + "cz-lock.png", CW.WHITE, 255, visible=0)     # (shown by nothing yet)
    b.text("drag", a, b.ctr(BENCH_CX, 2002, 1000, 70), "DRAG TO TURN", 34, CW.PROMPT, align=1, tracking=5)
    nr.prompt_slots(b, a, 3)
    w = {k: copy.deepcopy(v) for k, v in main.items() if k != "items"}
    w["items"] = b.items
    return w


LOCK_PIC_A = 120                               # a locked model's picture and name are dimmed


def preview(wdir, out_dir, gun=0, backdrop=None, model=0, locked=()):
    """Offline picture of the page, the models in locked drawn locked (the bench itself is the game's: a plain dark backdrop stands in for it)."""
    import tempfile
    import widget_preview
    sys.path.insert(0, os.path.join(HERE, "..", "models"))
    import real_icons
    import customize_icons
    from PIL import Image
    main = json.load(open(os.path.join(wdir, "to1", "main-menu.widget.json"), encoding="utf-8"))
    page = build_page(main)
    by = {i["name"]: i for i in page["items"]}
    by["gnName"]["text"] = GUNS[gun][1]
    for i in range(NCARD):
        m = GUNS[gun][3]
        by[f"cd{i}"]["visible"] = int(i < len(m))
        if i < len(m):
            by[f"cdPic{i}"]["path"], by[f"cdNm{i}"]["text"] = m[i][1], m[i][0]
            by[f"cdTop{i}"]["visible"] = by[f"cdBot{i}"]["visible"] = int(i == model)
            by[f"cdEq{i}"]["visible"] = int(i == model)
            if i in locked:
                by[f"cdLock{i}"]["visible"] = 1
                by[f"cdPic{i}"]["color.a"] = LOCK_PIC_A
                by[f"cdNm{i}"]["tint.start"] = by[f"cdNm{i}"]["tint.end"] = CW.DIM
    off = window(gun)
    for i in range(NSLOT):
        by[f"gn{i}"]["path"] = GUNS[off + i][2]
        by[f"gn{i}"]["color.a"] = 255 if off + i == gun else CW.TAB_A_OFF
    by["gnL"]["visible"], by["gnR"]["visible"] = int(off > 0), int(off + NSLOT < len(GUNS))
    nr.demo_prompts(by, [("", "EQUIP", False, "menu:select"), ("Z", "ZOOM IN", True, None), ("", "BACK", True, "menu:back")])
    os.makedirs(out_dir, exist_ok=True)
    icd = os.path.join(tempfile.gettempdir(), "cz-icons")
    os.makedirs(icd, exist_ok=True)
    for n, fn in customize_icons.ICONS.items():
        fn().save(os.path.join(icd, n + ".png"))
    real_icons.MOD_DIRS.append(icd)
    bg = os.path.join(tempfile.gettempdir(), "cz-weapons-bg.png")
    im = Image.open(backdrop).convert("RGBA").resize((1920, 1080)) if backdrop else Image.new("RGBA", (1920, 1080), (34, 30, 26, 255))
    shade = real_icons.mod("menu-shade.png")                # (the preview draws no picture that starts off the screen: the fades go into the backdrop)
    for n, (x, y, gw, gh, al) in FADES.items():
        by[n]["visible"] = 0
        if shade is not None:
            part = shade.convert("RGBA").transform((1920, 1080), Image.AFFINE, (2 * shade.width / gw, 0, -x * shade.width / gw,
                                                                                0, 2 * shade.height / gh, -y * shade.height / gh), Image.BILINEAR)
            part.putalpha(part.getchannel("A").point(lambda v, al=al: v * al // 255))
            im.alpha_composite(part)
    im.convert("RGB").save(bg)
    tmp = os.path.join(tempfile.gettempdir(), "t2r-cz-weapons.widget.json")
    json.dump(page, open(tmp, "w", encoding="utf-8"))
    return [widget_preview.render(tmp, os.path.join(out_dir, "weapons.png"), bg=bg)]


if __name__ == "__main__":
    for p in preview(sys.argv[1], sys.argv[2], int(sys.argv[3]) if len(sys.argv) > 3 else 0, sys.argv[4] if len(sys.argv) > 4 else None):
        print(p)
