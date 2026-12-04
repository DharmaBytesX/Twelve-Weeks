"""The Military Sniper's own ammo pool (dc_data_patches MILSNIPER_AMMO): the real build functions on copies of the game's files.

Run: python tools/tests/test_milsniper_ammo.py [game dc1 dir]   (default: re/gamebin/dc1 of this tree, else T2R_MAIN_ROOT's)
"""
import os
import shutil
import struct
import sys
import tempfile

HERE = os.path.dirname(os.path.abspath(__file__))
sys.path[:0] = [os.path.join(HERE, "..", "features"), HERE]

import dc_data_patches as D            # noqa: E402
import weapon_clone                    # noqa: E402
from dcfile import DcFile, fnv         # noqa: E402
from weapon_clone import find_symbol, map_get   # noqa: E402
from test_assault_ammo_1125 import _dc1         # noqa: E402


def main():
    src = _dc1()
    tmp = tempfile.mkdtemp(prefix="milsniper-ammo-")
    try:
        dc1 = os.path.join(tmp, "dc1")
        shutil.copytree(src, dc1)
        wg = os.path.join(dc1, "weapon-gameplay.bin")
        weapon_clone.clone_weapon(dc1, D.MILSNIPER_SRC, D.MILSNIPER, None, None, None, D.MILSNIPER_ACTOR, {D.CAN_JOINT: 0}, D.MILSNIPER_MUZZLE_DZ or None)
        D.patch_m14_gameplay(wg, D.MILSNIPER, D.MILSNIPER_STATS)
        before = DcFile(open(wg, "rb").read())
        D.patch_milsniper_ammo(wg)
        inv = os.path.join(dc1, "player-inventory.bin")
        D.patch_player_inventory(inv)
        D.patch_milsniper_ammo_item(inv)

        def rows(f):
            ao = find_symbol(f, "*ammo-to-weapon-array*")
            n, arr = f.q(ao) & 0xffffffff, f.q(ao + 8)
            return [(f.q(arr + 16 * i), f.q(arr + 16 * i + 8)) for i in range(n)]

        def ammo(f, gun):
            sa = f.q(f.q(map_get(f, find_symbol(f, "*weapon-gameplay-defs*"), fnv(gun)) + 0x10))
            return [f.q(f.q(sa + 8) + 8 * i) for i in range(f.q(sa) & 0xffffffff)]

        g = DcFile(open(wg, "rb").read())
        key, own, hunt = fnv(D.MILSNIPER), fnv(D.MILSNIPER_AMMO), fnv(D.MILSNIPER_AMMO_SRC)
        assert ammo(before, D.MILSNIPER) == [hunt], "before: shared"
        assert ammo(g, D.MILSNIPER) == [own] and ammo(g, D.MILSNIPER_SRC) == [hunt]
        assert rows(g) == [(own if w == key else a, w) for a, w in rows(before)], "other ammo users changed"
        assert [a for a, w in rows(g) if w == key] == [own] and [w for a, w in rows(g) if a == own] == [key]

        f = DcFile(open(inv, "rb").read())
        t, m = D._inv_item(f, D.MILSNIPER_AMMO), D._inv_item(f, D.MILSNIPER_AMMO_SRC)
        assert [o for o in range(0, 0xa8, 8) if f.q(t + o) != f.q(m + o)] == [0x0, 0x8, 0x88]
        assert [o for o in range(0, 0xa8, 8) if bool(f.is_ptr(t + o)) != bool(f.is_ptr(m + o))] == [], "pointer slots"
        assert struct.unpack_from("<I", f.data, t + 0x88)[0] == 13

        b = DcFile(open(os.path.join(src, "bullet-settings.bin"), "rb").read())
        D.patch_milsniper_ammo_bullet(b)
        D.patch_assault_ammo_bullet(b)
        b = DcFile(b.save())
        x, y = find_symbol(b, D.MILSNIPER_AMMO), find_symbol(b, D.MILSNIPER_AMMO_SRC)
        assert [o for o in range(0, 0x160, 8) if b.q(x + o) != b.q(y + o)] == [0x158], "bullet copy differs"

        for rel in ("ext/t2r-ext.c",):
            assert f'#define MILSNIPER_AMMO "{D.MILSNIPER_AMMO}"' in open(os.path.join(HERE, "..", rel), encoding="utf-8", errors="replace").read()
        print("OK: the Military Sniper has its own ammo pool")
    finally:
        shutil.rmtree(tmp, ignore_errors=True)


if __name__ == "__main__":
    main()
