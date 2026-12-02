"""CUSTOMIZE | WEAPONS: the page (customize_weapons_widgets), the code (customize_weapons.c) and the menu scenes name the same guns, the
switch fits beside the header rule, and the loaded pictures stay under gui2's 32."""
import os
import re
import sys

HERE = os.path.dirname(os.path.abspath(__file__))
TOOLS = os.path.dirname(HERE)
sys.path.insert(0, os.path.join(TOOLS, "features"))


def src(name):
    return open(os.path.join(TOOLS, "ext", name), encoding="utf-8").read()


def test_guns_agree():
    import customize_weapons_widgets as W
    import menu_scenes
    import gun_models
    c = src("customize_weapons.c")
    h = src("gun_models.h")
    std = re.findall(r'^        \{"standard", "STANDARD", "([^"]+)",', h, re.M)
    assert len(std) == len(W.GUNS) and all(g[3][0][0] == "STANDARD" and len(g[3]) <= W.NCARD for g in W.GUNS)
    assert all(a in menu_scenes.BENCH_GUN_ACTORS for a in std)
    assert all(a in menu_scenes.BENCH_GUN_ACTORS for a in gun_models.bench_actors())
    assert int(re.search(r"define GM_NMODEL (\d+)", h).group(1)) == W.NCARD
    pics = W.NSLOT + W.NCARD * 2 + 2 + 1 + 4
    assert pics < 32, "pictures on the page: %d" % pics        # gun bar, cards + checks, keys, shade, prompts
    assert re.search(r'CZW_BENCH_ACTOR "([^"]+)"', c).group(1) in menu_scenes.BENCH_ACTORS
    for sc in menu_scenes.MENU_SCENES:
        if sc["side"]:
            assert set(menu_scenes.BENCH_ACTORS + menu_scenes.BENCH_GUN_ACTORS) <= set(sc["actors"])


def test_layout_constants_agree():
    import customize_weapons_widgets as W
    import customize_widgets as C
    c, m = src("customize_weapons.c"), src("customize.c")

    def val(text, name):
        return float(re.search(r"#define %s ([0-9.]+)f" % name, text).group(1))
    assert val(c, "CZW_BAR_X0") == W.BAR_X0 and val(c, "CZW_BAR_CELL") == W.CELL and val(c, "CZW_BAR_GAP") == W.CELL_GAP
    assert int(re.search(r"define CZW_NSLOT (\d+)", c).group(1)) == W.NSLOT <= len(W.GUNS)
    assert val(m, "CZ_HEAD_RULE_X1") == C.SW_RULE_X1 and val(m, "CZ_FAC_X1") == C.RIGHT_X
    assert C.SW_RULE_X1 < C.SW_KEY_X and C.SW_W_X + C.SW_W_W <= C.RIGHT_X
    assert C.FAC_Y > C.HEAD_CY + 55                     # the other-faction note starts under the switch's click area


if __name__ == "__main__":
    test_guns_agree()
    test_layout_constants_agree()
    print("customize weapons: OK")
