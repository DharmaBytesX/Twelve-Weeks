"""CUSTOMIZE | WEAPONS (to1/customize-weapons): the workbench view (tools/ext/customize_weapons.c).

The same header as CUSTOMIZE with the CHARACTER | WEAPONS switch, a bar of gun pictures (Q / E or a click: one gun each), the gun's name
with a rule, one card per model of that gun (STANDARD only for now), a drag hint and the BACK prompt. The right part stays clear: the
bench with the gun on it is drawn there by the game, in the menu scene.
Widget space 3840 x 2160. Images: the gun bar + Q / E + the card + the check, under gui2's 32."""
import copy
import json
import os
import sys

HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, HERE)
import nr_style as nr  # noqa: E402
import t2guid  # noqa: E402
import customize_widgets as CW  # noqa: E402
from clan_widgets import Builder, _templates  # noqa: E402

PAGE = "customize-weapons"
# (weapon id, shown name, HUD picture) - the order is customize_weapons.c CZW_GUN (tests/test_customize_weapons.py compares them)
GUNS = (
    ("pistol-beretta", "9MM PISTOL", "streaming/t2r/icons/colt.png"),
    ("pistol-cz75-enforcer", "ENFORCER", "streaming/t2r/icons/cz75.png"),
    ("rifle-m14-semi", "SEMI-AUTO RIFLE", "streaming/t2r/icons/m14.png"),
    ("rifle-mpx5", "FULL-AUTO RIFLE", "hud/weapons/guns/rifle-mpx5/mpx5.png"),
    ("rifle-burst", "BURST RIFLE", "streaming/t2r/icons/burst-rifle.png"),
    ("rifle-remington-bolt", "HUNTING RIFLE", "hud/weapons/guns/rifle-remington-bolt/remington-bolt.png"),
    ("rifle-frontier", "FRONTIER RIFLE", "streaming/t2r/icons/frontier.png"),
    ("shotgun-tactical", "TACTICAL SHOTGUN", "streaming/t2r/icons/tac-shotgun.png"),
)
CELL, CELL_GAP, BAR_X0 = 190, 22, 250          # gun bar: = customize_weapons.c CZW_BAR_*
BAR_PW, BAR_PH = 170, 84
Q_X, E_X = 174, BAR_X0 + len(GUNS) * (CELL + CELL_GAP) + 50
NAME_X, NAME_CY = CW.ITEM_X, CW.ITEM_CY
RULE_X1 = 1310
FADE = "streaming/t2r/clan/menu-shade.png"
BENCH_CX = 2500                                # the drag hint: under the gun


def build_page(main):
    t, root0, anim0 = _templates(main)
    b = Builder(t)
    root = copy.deepcopy(root0); root.update(guid=t2guid.guid())
    anim = copy.deepcopy(anim0); anim.update(guid=t2guid.guid(), parent=root["guid"])
    b.items += [root, anim]
    a = anim["guid"]
    # the list's side is nearly black and clears over the middle; the other edges darken a little (the gun lies in a pool of light). The
    # main menu's feathered shade, stretched so that one feather is on the screen: strips of rects would show as bands over a lit table
    for n, (x, y, gw, gh, al) in {"bgLeft0": (-2300, -2500, 4100, 7000, 255), "bgLeft1": (-2300, -2500, 4100, 7000, 255),
                                  "bgLeft2": (-2300, -2500, 4100, 7000, 255), "bgRight": (2950, -2500, 4600, 7000, 190),
                                  "bgLow": (-2500, 1560, 9000, 4200, 230), "bgTop": (-2500, -3790, 9000, 4200, 200)}.items():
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
    for i, (_w, _n, ic) in enumerate(GUNS):
        x = BAR_X0 + i * (CELL + CELL_GAP) + CELL / 2
        b.image(f"gn{i}", g, b.ctr(x, CW.BAR_CY, BAR_PW, BAR_PH), ic, CW.WHITE, CW.TAB_A_OFF, scaleMode="StretchAspect")
    b.image("gnE", g, b.ctr(E_X, CW.BAR_CY, CW.GLYPH, CW.GLYPH), "menu:next", CW.WHITE)
    b.rect("gnEHit", g, b.ctr(E_X, CW.BAR_CY, 100, 100), CW.WHITE, CW.HIT_A)
    # ------------------------------------------------------------ the gun's name + rule, the model card
    b.text("gnName", a, CW.tlm(NAME_X, NAME_CY - 40, 1000, 80), GUNS[0][1], CW.ITEM_PT, CW.WHITE, tracking=2)
    b.rect("gnRule", a, b.tl(CW.GRID_X, NAME_CY + 46, RULE_X1 - CW.GRID_X, 2), CW.WHITE, CW.LINE_A)      # (under the name: it never has to move)
    x, y = CW.card_xy(0)
    c = b.group("cd", a, b.tl(x, y, CW.CARD_W, CW.CARD_H))["guid"]
    b.rect("cdCard", c, b.fill(), 0xFF2A2826, 255)
    b.image("cdPic", c, b.ctr(CW.CARD_W / 2, 112, 250, 124), GUNS[0][2], CW.WHITE, 255, scaleMode="StretchAspect")
    b.text("cdNm", c, b.tl(22, 196, CW.CARD_W - 74, 70), "STANDARD", 24, 0xFFE6E6E6, tracking=1, multiline=1, valign=2)
    b.rect("cdTop", c, b.tl(0, -1, CW.CARD_W, 2), 0xFFDADADA, 255)
    b.rect("cdBot", c, b.tl(0, CW.CARD_H - 1, CW.CARD_W, 2), 0xFFDADADA, 255)
    b.image("cdEq", c, b.tl(CW.CARD_W - 24 - 64, CW.CARD_H - 10 - 64, 64, 64), CW.ICONS + "cz-check.png", CW.WHITE, 255)
    b.text("drag", a, b.ctr(BENCH_CX, 2002, 1000, 70), "DRAG TO TURN", 34, CW.PROMPT, align=1, tracking=5)
    nr.prompt_slots(b, a, 2)
    w = {k: copy.deepcopy(v) for k, v in main.items() if k != "items"}
    w["items"] = b.items
    return w


def preview(wdir, out_dir, gun=0, backdrop=None):
    """Offline picture of the page (the bench itself is the game's: a plain dark backdrop stands in for it)."""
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
    by["cdPic"]["path"] = GUNS[gun][2]
    by[f"gn{gun}"]["color.a"] = 255
    nr.demo_prompts(by, [("Z", "ZOOM IN", True, None), ("", "BACK", True, "menu:back")])
    os.makedirs(out_dir, exist_ok=True)
    icd = os.path.join(tempfile.gettempdir(), "cz-icons")
    os.makedirs(icd, exist_ok=True)
    for n, fn in customize_icons.ICONS.items():
        fn().save(os.path.join(icd, n + ".png"))
    real_icons.MOD_DIRS.append(icd)
    bg = os.path.join(tempfile.gettempdir(), "cz-weapons-bg.png")
    (Image.open(backdrop).convert("RGB").resize((1920, 1080)) if backdrop else Image.new("RGB", (1920, 1080), (34, 30, 26))).save(bg)
    tmp = os.path.join(tempfile.gettempdir(), "t2r-cz-weapons.widget.json")
    json.dump(page, open(tmp, "w", encoding="utf-8"))
    return [widget_preview.render(tmp, os.path.join(out_dir, "weapons.png"), bg=bg)]


if __name__ == "__main__":
    for p in preview(sys.argv[1], sys.argv[2], int(sys.argv[3]) if len(sys.argv) > 3 else 0, sys.argv[4] if len(sys.argv) > 4 else None):
        print(p)
