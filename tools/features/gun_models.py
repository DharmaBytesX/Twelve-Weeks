"""Gun models a player can pick (CUSTOMIZE | WEAPONS): the paks the build ships and the actors the MP level and the menu scenes load.

The list the game code uses is tools/ext/gun_models.h (GM_GUN); tests/test_gun_models.py compares the two. A picked model is drawn by
the game itself (a weapon's spawn info has a model override, tools/ext/gun_models.c), so nothing in weapon-art.bin changes. A model must
be in the level's actor list, or the game code keeps the standard one.

Every pak costs about 3 slots of the engine's geometry table (geo_count.py). Off unless T2R_GUN_MODELS=1 (the geometry count is near
the build's limit, so a build has to choose it)."""
import os
import re
import struct
import sys
import tempfile

HERE = os.path.dirname(os.path.abspath(__file__))
TOOLS = os.path.dirname(HERE)
sys.path.insert(0, os.path.join(TOOLS, "models"))
ON = os.environ.get("T2R_GUN_MODELS", "0") == "1"
SP = "sp-common.psarc"
# rifle-base / pump rig: the models were made for NPC guns and hang some parts on other joints than the player's gun, whose animations
# move the parts. The influences move to the player gun's joints (rebind.remap_joints, as the Tactical Shotgun's TAC_RIG_REMAP).
PUMP_RIG = {5: 6, 22: 27}                           # pump -> pump_base, lever_reload_door -> shotgun_load_door
MAG_RIG = {1: 2}                                    # the M14 of the MP level has its magazine on joint 2, these on joint 1
DBL_RIG = {31: 36, 33: 37, 32: 39, 34: 40}          # = dbl_barrel.SHELL_REMAP
# actor (engine name) -> how its pak is made. pak = the game's file, archive = where it is, old = rename (same length: a copy next to the
# game's own actor), remap = joints, textures = the pak's own archive has textures MP does not mount, drop = parts removed.
# plain = the game's pak from sp-common (mounted in MP) unchanged: nothing is shipped
PAKS = {
    "t2r-wm-beretta": dict(pak="pistol-a-semi-auto", old="pistol-beretta"),                  # (the game's pak carries the Colt in the mod)
    "pistol-cz75-dina": dict(plain=1),
    "pistol-colt-1911-silver": dict(plain=1),
    "pistol-colt-1911-dark": dict(plain=1),
    "pistol-revolver-scar": dict(plain=1),
    "rifle-winchester-lever": dict(plain=1),
    "rifle-remington-81": dict(pak="rifle-rembrandt-81", remap=MAG_RIG),
    "rifle-mini-14-wood": dict(pak="rifle-mini-14-wood", archive="world-patrol-departure.psarc", remap=MAG_RIG, textures=1),
    "t2r-m14-no-scope": dict(pak="rifle-m14-sniper", old="rifle-m14-sniper", remap={1: 2, 24: 23}, drop=r"scope|crosshair"),
    "t2r-shotgun-tactical-old": dict(pak="shotgun-pump-stock-black", old="shotgun-pump-stock-black", remap=PUMP_RIG),
    "shotgun-remington-pump-sawedoff": dict(pak="shotgun-rembrandt-pump-sawedoff", remap=PUMP_RIG),
    "shotgun-pump-stock": dict(pak="shotgun-pump-stock", archive="world-game-start.psarc", remap=PUMP_RIG),
    "shotgun-dbl-barrel-scar": dict(pak="shotgun-dbl-barrel-scar", remap=DBL_RIG),
    "shotgun-baserri-over-under": dict(plain=1),
    "rifle-bolt-m24": dict(pak="rifle-bolt-m24", cover=1),
    "bow-lev": dict(plain=1),
}
MAGS = ["rifle-remington-81-mag", "rifle-mini-14-mag"]        # the magazine in the hand while reloading (plain sp-common actors)
COPIES = [a for a, s in PAKS.items() if s.get("old")]         # own actor names: actor97.txt needs them


def level_adds():
    return ["actor " + a for a in list(PAKS) + MAGS] if ON else []


def bench_actors():
    return list(PAKS) if ON else []


def _read(pak, archive):
    import dsar_list
    game = os.environ.get("T2_GAME", ".")
    d, ent, bs, bsz = dsar_list.open_files(os.path.join(game, "build", "pc", "main", archive))
    return dsar_list.extract(d, ent, bs, bsz, "actor97/" + pak + ".pak")


def _load(data):
    import ndpak
    with tempfile.NamedTemporaryFile(suffix=".pak", delete=False) as f:
        f.write(data)
    try:
        return ndpak.Pak(f.name)
    finally:
        os.unlink(f.name)


def _drop_parts(data, pat):
    """every triangle of the submeshes whose name matches -> degenerate (all LODs), same file size"""
    p, out, n = _load(data), bytearray(data), 0
    for sm in p.submeshes:
        if not re.search(pat, sm["name"].split("|")[-1].lower()):
            continue
        idx = p.indices(sm)
        for t in range(0, len(idx), 3):
            struct.pack_into("<3H", out, sm["index"] + 2 * t, idx[t], idx[t], idx[t])
            n += 1
    assert n, "no part matches %r" % pat
    return bytes(out), n


def _m24_cover(data):
    """The M24's magazine cover is painted like the stock, a pale strip across its metal floor plate that reads as a part sticking through
    (user 12-03). Its texture coordinates move onto the plate's own metal, in every LOD (same file size)."""
    p, out, n = _load(data), bytearray(data), 0
    for sm in p.submeshes:
        pos = p.positions(sm)
        st = [s for s in sm["streams"] if s["type"] == 65]
        if pos is None or not st:
            continue
        st, idx, par = st[0], p.indices(sm), list(range(len(pos)))

        def root(a):
            while par[a] != a:
                par[a] = par[par[a]]
                a = par[a]
            return a
        for t in range(0, len(idx), 3):
            for k in (1, 2):
                par[root(idx[t])] = root(idx[t + k])
        shells = {}
        for v in range(len(pos)):
            shells.setdefault(root(v), []).append(v)
        bits, stride = st["bits"], sum(st["bits"])
        for vs in shells.values():
            if not all(0.1035 < pos[v][2] < 0.2075 and 0.0215 < pos[v][1] < 0.0345 and abs(pos[v][0]) < 0.0185 for v in vs):
                continue
            for v in vs:
                uv = (0.7535 - (pos[v][1] - 0.022) / 0.012 * 0.006, 0.505 + (pos[v][2] - 0.105) / 0.101 * 0.2)
                bo = st["buf"] * 8 + v * stride
                for c in range(2):
                    b = bits[c]
                    raw = max(0, min((1 << b) - 1, round((uv[c] - st["off"][c]) / st["scale"][c])))
                    at, sh = bo >> 3, bo & 7
                    w = int.from_bytes(out[at:at + 8], "little")
                    out[at:at + 8] = (w & ~(((1 << b) - 1) << sh) | raw << sh).to_bytes(8, "little")
                    bo += b
                n += 1
    assert n, "no magazine cover found"
    return bytes(out), n


def build_one(actor, source=None):
    """-> (pak file name, bytes, what was done) of a shipped model; source = the game's pak when it is already read"""
    import rebind
    s = PAKS[actor]
    arc = s.get("archive", SP)
    data = source if source is not None else _read(s["pak"], arc)
    done = []
    if s.get("textures"):
        import pak_graft
        import texfix
        rep = {}
        data = pak_graft.compact_trailer(texfix.fix(data, [arc], rep))
        assert not rep["left"], "%s: textures found nowhere: %s" % (actor, rep["left"])
        done.append("%d of %d textures put in" % (rep["injected"], rep["textures"]))
    if s.get("drop"):
        data, n = _drop_parts(data, s["drop"])
        done.append("%d triangles removed" % n)
    if s.get("cover"):
        data, n = _m24_cover(data)
        done.append("magazine cover repainted, %d vertices" % n)
    if s.get("remap"):
        buf = bytearray(data)
        moved = rebind.remap_joints(buf, _load(data), s["remap"])
        assert any(moved.values()), "%s: nothing on joints %s" % (actor, s["remap"])
        data = bytes(buf)
        done.append("joints moved %s" % {"%d>%d" % (a, s["remap"][a]): n for a, n in moved.items() if n})
    name = s["pak"]
    if s.get("old"):
        import rename_pak
        data, n = rename_pak.rename(data, s["old"], actor)
        assert n, "%s: no name to change" % actor
        name = actor
        done.append("%d names changed" % n)
    return name, data, ", ".join(done)


def stage(stage_dir, paths, order):
    """build_dll: writes the shipped model paks to the stage and lists them"""
    if not ON:
        return
    os.makedirs(os.path.join(stage_dir, "actor97"), exist_ok=True)
    for actor, s in PAKS.items():
        if s.get("plain"):
            continue
        name, data, done = build_one(actor)
        p = "actor97/" + name + ".pak"
        assert p not in paths, "%s is already shipped: a second build of it would replace that one" % p
        open(os.path.join(stage_dir, p), "wb").write(data)
        for lst in (paths, order):
            lst.insert(lst.index("actor97/rifle-autorifle4.pak") + 1, p)
        print("gun model: %s (%s)" % (actor, done))


if __name__ == "__main__":          # python gun_models.py <out dir>: builds the shipped paks there (a check without a build)
    for a, s in PAKS.items():
        if not s.get("plain"):
            nm, dat, what = build_one(a)
            open(os.path.join(sys.argv[1], nm + ".pak"), "wb").write(dat)
            print("%-34s %8d bytes  %s" % (a, len(dat), what))
