"""The WEAPONS mode of CUSTOMIZE: the page (customize_widgets), the code (customize_weapons.c) and the menu scenes name the same guns, the
switch fits beside the header rule, the loaded pictures stay under gui2's 32, the bench's place file and its table in the code agree."""
import os
import re
import sys

HERE = os.path.dirname(os.path.abspath(__file__))
TOOLS = os.path.dirname(HERE)
sys.path.insert(0, os.path.join(TOOLS, "features"))


def src(name):
    return open(os.path.join(TOOLS, "ext", name), encoding="utf-8").read()


def test_guns_agree():
    import customize_widgets as W
    import menu_scenes
    import gun_models
    h = src("gun_models.h")
    guns = W.wp_guns()
    std = re.findall(r'^        \{"standard", "STANDARD", "([^"]+)",', h, re.M)
    assert len(std) == len(guns) == int(re.search(r"define GM_NGUN_C (\d+)", h).group(1))
    assert all(g[3][0][0] == "STANDARD" and 0 < len(g[3]) <= int(re.search(r"define GM_NMODEL (\d+)", h).group(1)) <= W.NCARD for g in guns)
    assert all(a in menu_scenes.BENCH_GUN_ACTORS for a in std)
    assert all(a in menu_scenes.BENCH_GUN_ACTORS for a in gun_models.bench_actors())
    for sc in menu_scenes.MENU_SCENES:
        if sc["side"]:
            assert set(menu_scenes.BENCH_ACTORS + menu_scenes.BENCH_GUN_ACTORS) <= set(sc["actors"])


def test_places():
    import bench_places as B
    import json
    import menu_scenes
    d = json.load(open(B.SRC, encoding="utf-8"))
    assert open(B.OUT, encoding="utf-8").read() == B.header(d), "run tools/features/bench_places.py"
    assert set(d["scenes"]) == {"wlf", "ser"}
    assert all(s["bench"]["actor"] in menu_scenes.BENCH_ACTORS for s in d["scenes"].values() if s["bench"]["actor"] and not s["bench"]["actor"].startswith(B.LEVEL))


def test_pictures():
    """what is drawn at once: CHARACTER = 12 cards, WEAPONS = the guns of the bar and their cards (hidden widgets load nothing)"""
    import customize_widgets as W
    pre = 10 + 2                                          # the preload strip
    keys = 2 + 3                                          # Q / E, the prompts
    weapons = W.WP_NSLOT + max(len(g[3]) for g in W.wp_guns()) + 1 + 1        # the bar, the cards, their blur, the soft black
    assert pre + keys + weapons < 32, pre + keys + weapons


def test_layout_constants_agree():
    import customize_widgets as C
    c, m = src("customize_weapons.c"), src("customize.c")

    def val(text, name):
        return float(re.search(r"#define %s ([0-9.]+)f" % name, text).group(1))
    assert val(c, "CZW_BAR_X0") == C.WP_BAR_X0 and val(c, "CZW_BAR_CELL") == C.WP_CELL and val(c, "CZW_BAR_GAP") == C.WP_GAP
    assert int(re.search(r"define CZW_NSLOT (\d+)", c).group(1)) == C.WP_NSLOT <= len(C.wp_guns())
    assert C.BAR_LL[1] <= C.WP_L_X and C.WP_R_X <= C.BAR_LR[0], "the gun bar runs into the bar's lines"
    assert val(m, "CZ_HEAD_RULE_X1") == C.SW_RULE_X1 and val(m, "CZ_FAC_X1") == C.RIGHT_X
    assert C.SW_RULE_X1 < C.SW_KEY_X and C.SW_W_X + C.SW_W_W <= C.RIGHT_X
    assert C.FAC_Y > C.HEAD_CY + 55                     # the other-faction note starts under the switch's click area


if __name__ == "__main__":
    test_guns_agree()
    test_places()
    test_pictures()
    test_layout_constants_agree()
    print("customize weapons: OK")
