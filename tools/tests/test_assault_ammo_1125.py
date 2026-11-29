"""The Assault Rifle's own ammo pool (dc_data_patches ASSAULT_AMMO): the real build functions on copies of the game's files.

Run: python tools/tests/test_assault_ammo_1125.py [game dc1 dir]   (default: re/gamebin/dc1 of this tree, else T2R_MAIN_ROOT's)
"""
import os
import shutil
import struct
import sys
import tempfile

HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, os.path.join(HERE, "..", "features"))

import dc_data_patches as D            # noqa: E402
from dcfile import DcFile, fnv         # noqa: E402
from weapon_clone import find_symbol, map_get   # noqa: E402


def _dc1():
    if len(sys.argv) > 1:
        return sys.argv[1]
    for root in (os.path.join(HERE, "..", ".."), os.environ.get("T2R_MAIN_ROOT", "")):
        p = os.path.join(root, "re", "gamebin", "dc1")
        if os.path.isfile(os.path.join(p, "weapon-gameplay.bin")):
            return p
    raise SystemExit("no game dc1 (re/gamebin/dc1); pass its path")


def main():
    src = _dc1()
    tmp = tempfile.mkdtemp(prefix="assault-ammo-")
    try:
        dc1 = os.path.join(tmp, "dc1")
        os.makedirs(dc1)
        for n in ("weapon-gameplay", "weapon-art", "weapon-damages", "player-inventory"):
            shutil.copy(os.path.join(src, n + ".bin"), dc1)
        wg = os.path.join(dc1, "weapon-gameplay.bin")
        D.patch_m14_gameplay(wg, D.ASSAULT, D.ASSAULT_STATS)
        D.patch_assault_ammo(wg)
        D.patch_player_inventory(os.path.join(dc1, "player-inventory.bin"))
        D.patch_assault_ammo_item(os.path.join(dc1, "player-inventory.bin"))
        D.verify_assault(dc1)

        g = DcFile(open(wg, "rb").read())
        mo = find_symbol(g, "*weapon-gameplay-defs*")
        ao = find_symbol(g, "*ammo-to-weapon-array*")
        n, arr = g.q(ao) & 0xffffffff, g.q(ao + 8)
        pairs = [(g.q(arr + 16 * i), g.q(arr + 16 * i + 8)) for i in range(n)]
        m4 = fnv(D.ASSAULT)
        assert [a for a, w in pairs if w == m4] == [fnv(D.ASSAULT_AMMO)], "M4 fed by another ammo"
        assert m4 not in [w for a, w in pairs if a == fnv(D.ASSAULT_AMMO_SRC)], "FAR ammo still feeds the M4"
        assert [w for a, w in pairs if a == fnv(D.ASSAULT_AMMO)][0] == m4, "M4 not the first user of its ammo"
        far = g.q(map_get(g, mo, fnv("rifle-mpx5")) + 0x10)
        sa = g.q(far)
        assert [g.q(g.q(sa + 8) + 8 * i) for i in range(g.q(sa) & 0xffffffff)] == [fnv(D.ASSAULT_AMMO_SRC)], "FAR ammo list changed"

        inv = DcFile(open(os.path.join(dc1, "player-inventory.bin"), "rb").read())
        t = D._inv_item(inv, D.ASSAULT_AMMO)
        assert struct.unpack_from("<I", inv.data, t + 0x88)[0] == 50
        far_item = D._inv_item(inv, D.ASSAULT_AMMO_SRC)
        ic = inv.q(far_item + 0x38)
        assert bytes(inv.data[ic:ic + 34]) == b"hud/weapons/ammo/ammo-rifle-556.png"[:34], "FAR item icon changed"

        b = DcFile(open(os.path.join(src, "bullet-settings.bin"), "rb").read())
        D.patch_assault_ammo_bullet(b)
        b = DcFile(b.save())
        bt, bm = find_symbol(b, D.ASSAULT_AMMO), find_symbol(b, D.ASSAULT_AMMO_SRC)
        assert [o for o in range(0, 0x160, 8) if b.q(bt + o) != b.q(bm + o)] == [0x158], "bullet copy differs"
        print("OK: the Assault Rifle has its own ammo pool")
    finally:
        shutil.rmtree(tmp, ignore_errors=True)


if __name__ == "__main__":
    main()
