"""Where the workbench of CUSTOMIZE | WEAPONS stands in each menu scene: bench_places.json -> tools/ext/bench_places.h (read by
tools/ext/customize_weapons.c). The json is written by hand or by the level editor's workbench placer.

    python tools/features/bench_places.py            writes the header
    python tools/features/bench_places.py --check    compares it with the one on disk
    python tools/features/bench_places.py --lines    prints the lines (t2r-bench-places.txt next to the exe = a live test in dev builds)

Frames: bench.pos = the bench model's origin in the level (metres, Y up), bench.yaw = degrees about +Y, 0 = the bench's front (+z) faces
world +Z. Everything else is in the bench's frame: x along the bench, y up, z towards the player.
bench.offset [x, y, z] and bench.turn (degrees) are optional: the bench MODEL alone is moved by offset (bench frame) and turned by turn; the
gun, the lamps and the camera keep pos / yaw. bench.actor can be any bench of the game ("" = no model): menu_scenes lists it, build_dll ships
its pak.
guns (optional): what single models have of their own there, [{"gun": "<weapon>/<model key>" (gun_models.h), ...}]. move / turn = how far it is
moved (bench frame, metres) and turned (degrees about x, y, z: y first, then x, then z) on its first side, move2 / turn2 = on its other side.
A bench.actor that starts with "t2r-pf-" is no actor but a bench cut out of a level: the build makes a copy of that level with only the bench
left, moved to its place, as one more level of the menu scene (menu_scenes.bench_levels). Moving it needs a build.
camera = its own camera: pitch, yaw (off the bench's), fov (degrees, across), dist (metres), side, at (what it looks at, off the gun's middle)."""
import json
import math
import os
import re
import sys

HERE = os.path.dirname(os.path.abspath(__file__))
SRC = os.path.join(HERE, "bench_places.json")
OUT = os.path.join(os.path.dirname(HERE), "ext", "bench_places.h")
LEVEL = "t2r-pf-"
SCENES = {"wlf": 1, "ser": 2}               # = menu_scenes.py name -> side


def _num(v, n, what):
    assert isinstance(v, list) and len(v) == n and all(isinstance(x, (int, float)) and not isinstance(x, bool) and abs(x) < 1e5 for x in v), \
        "%s: %d numbers expected, not %r" % (what, n, v)
    return " ".join("%.3f" % x for x in v)


def actors():
    """the bench models the json names"""
    d = json.load(open(SRC, encoding="utf-8"))
    return sorted(a for a in {s["bench"]["actor"] for s in d["scenes"].values()} - {"", "-"} if not a.startswith(LEVEL))


def levels():
    """{scene: (prefab name, position, yaw)} of the benches that are levels: bench_models.py place's arguments"""
    out = {}
    for name, s in json.load(open(SRC, encoding="utf-8"))["scenes"].items():
        b = s["bench"]
        if b["actor"].startswith(LEVEL):
            y, (x, h, z) = math.radians(b["yaw"]), b.get("offset", [0, 0, 0])
            c, n = math.cos(y), math.sin(y)
            out[name] = (b["actor"][len(LEVEL):], [b["pos"][0] + x * c + z * n, b["pos"][1] + h, b["pos"][2] - x * n + z * c], b["yaw"] + b.get("turn", 0))
    return out


def gun_ids():
    """<weapon>/<model key> of every model in tools/ext/gun_models.h"""
    out, weapon = set(), None
    for ln in open(os.path.join(os.path.dirname(HERE), "ext", "gun_models.h"), encoding="utf-8"):
        m = re.match(r'    \{"([^"]+)", "', ln)
        if m:
            weapon = m.group(1)
        m = re.match(r'        \{"([^"]+)", "', ln)
        if m and weapon:
            out.add(weapon + "/" + m.group(1))
    return out


def gun_lines(sc, name, guns):
    out, ids, seen = [], gun_ids(), set()
    for g in guns:
        what = "%s.guns %s" % (name, g.get("gun"))
        assert set(g) <= {"gun", "move", "turn", "move2", "turn2", "camera"}, "%s: keys %s" % (what, sorted(g))
        assert g["gun"] in ids, "%s: no such gun in gun_models.h" % what
        assert g["gun"] not in seen, "%s: twice" % what
        seen.add(g["gun"])
        own = [x for k in ("move", "turn", "move2", "turn2") for x in g.get(k, [0, 0, 0])]
        _num(own, 12, what)
        if any(own):
            out.append("gpos %d %s %s" % (sc, g["gun"], _num(own, 12, what)))
        if "camera" in g:
            c = g["camera"]
            assert set(c) == {"pitch", "yaw", "fov", "dist", "side", "at"}, "%s.camera: keys %s" % (what, sorted(c))
            assert -89 <= c["pitch"] <= 89 and 5 <= c["fov"] <= 120 and c["dist"] >= 0.1, "%s.camera: %s" % (what, c)
            out.append("gcam %d %s %s" % (sc, g["gun"], _num([c[k] for k in ("pitch", "yaw", "fov", "dist", "side")] + c["at"], 8, what)))
    return out


def lines(d):
    assert d.get("format") == 1, "format 1 expected"
    out = []
    assert set(d["scenes"]) <= set(SCENES), "unknown scene in %s" % sorted(d["scenes"])
    for name, sc in SCENES.items():
        if name not in d["scenes"]:
            continue
        s = d["scenes"][name]
        want = {"bench": {"pos", "yaw", "actor"}, "gun": {"spot", "long"}, "camera": {"pitch", "fov", "near", "far", "scale", "side"},
                "lamps_long": {"move", "gain"}}
        assert set(s) - {"guns"} == set(want) | {"lamps"}, "%s: keys %s" % (name, sorted(s))
        for k, v in want.items():
            assert set(s[k]) - ({"offset", "turn"} if k == "bench" else set()) == v, "%s.%s: keys %s" % (name, k, sorted(s[k]))
        b, g, c = s["bench"], s["gun"], s["camera"]
        assert not b["actor"] or (len(b["actor"]) < 40 and " " not in b["actor"]), "%s: actor %r" % (name, b["actor"])
        own = b.get("offset", [0, 0, 0]) + [b.get("turn", 0)]
        own = " " + _num(own, 4, name + ".bench offset / turn") if any(own) else ""
        out.append("bench %d %s %s%s" % (sc, _num(b["pos"] + [b["yaw"]], 4, name + ".bench"), b["actor"] or "-", own))
        out.append("gun %d %s" % (sc, _num(g["spot"] + g["long"], 6, name + ".gun")))
        cam = [c[k] for k in ("pitch", "fov", "near", "far", "scale", "side")]
        _num(cam, 6, name + ".camera")
        assert 0 < cam[0] < 90 and 5 < cam[1] < 120 and 0.2 < cam[2] < cam[3] and cam[4] > 0.1, "%s.camera: %s" % (name, cam)
        out.append("cam %d %s" % (sc, _num(cam, 6, name + ".camera")))
        assert len(s["lamps"]) == 3, "%s: three lamps expected" % name
        for i, l in enumerate(s["lamps"]):
            assert set(l) == {"pos", "aim", "color", "intensity", "cone", "shadow"}, "%s lamp %d: keys %s" % (name, i, sorted(l))
            out.append("lamp %d %d %s" % (sc, i, _num(l["pos"] + l["aim"] + l["color"] + [l["intensity"], l["cone"], int(bool(l["shadow"]))], 12, "%s lamp %d" % (name, i))))
        out.append("long %d %s" % (sc, _num(s["lamps_long"]["move"] + [s["lamps_long"]["gain"]], 4, name + ".lamps_long")))
        out += gun_lines(sc, name, s.get("guns", []))
    return out


def header(d):
    return ("// written by tools/features/bench_places.py from bench_places.json. Do not edit by hand.\n"
            "static const char CZW_PLACES[] =" + chr(10) + chr(10).join('    "%s%sn"' % (l, chr(92)) for l in lines(d)) + ";" + chr(10))


def main():
    d = json.load(open(SRC, encoding="utf-8"))
    if "--lines" in sys.argv:
        print("\n".join(lines(d)))
        return 0
    new = header(d)
    if "--check" in sys.argv:
        same = os.path.exists(OUT) and open(OUT, encoding="utf-8").read() == new
        print("bench places: " + ("same" if same else "DIFFERENT"))
        return 0 if same else 1
    open(OUT, "w", encoding="utf-8", newline="\n").write(new)
    return 0


if __name__ == "__main__":
    sys.exit(main())
