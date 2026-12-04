"""Every purchasable has its own ammo pool (dc_data_patches OWN_AMMO): the real build functions on copies of the game's files.

Run: python tools/tests/test_own_ammo.py [game dc1 dir]   (default: re/gamebin/dc1 of this tree, else T2R_MAIN_ROOT's)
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
    tmp = tempfile.mkdtemp(prefix="own-ammo-")
    try:
        dc1 = os.path.join(tmp, "dc1")
        shutil.copytree(src, dc1)
        for mod in (os.path.join(HERE, "..", "..", "re", "modfs", "bin", "dc1"), os.path.join(src, "..", "..", "modfs", "bin", "dc1")):
            if os.path.isdir(mod):                      # the build starts from the mod's own copies of these
                for n in ("weapon-gameplay.bin", "player-inventory.bin", "weapon-art.bin", "weapon-damages.bin", "weapon-upgrades.bin"):
                    if os.path.exists(os.path.join(mod, n)):
                        shutil.copy(os.path.join(mod, n), os.path.join(dc1, n))
                break
        wg = os.path.join(dc1, "weapon-gameplay.bin")
        for base, new, stats in (("shotgun-remington-pump", D.TAC, D.TAC_STATS), ("shotgun-baserri-over-under", D.SHORTY, D.SHORTY_STATS),
                                 (D.VZ58_SRC, D.VZ58, D.VZ58_STATS), ("pistol-revolver-taurus", D.DIABLO, D.DIABLO_STATS),
                                 (D.MILSNIPER_SRC, D.MILSNIPER, D.MILSNIPER_STATS)):
            weapon_clone.clone_weapon(dc1, base, new, None, None, None, None, None, upgrades=False)
            D.patch_m14_gameplay(wg, new, stats)
        D.patch_m14_gameplay(wg, D.ASSAULT, D.ASSAULT_STATS)
        inv = os.path.join(dc1, "player-inventory.bin")
        D.patch_player_inventory(inv)
        items = DcFile(open(inv, "rb").read())
        D.add_gift_item(inv)
        D.patch_milsniper_ammo_item(inv)
        D.add_own_ammo_items(inv)
        D.patch_assault_ammo_item(inv)
        D.patch_assault_ammo(wg)
        D.patch_milsniper_ammo(wg)
        D.patch_diablo_ammo(wg)
        before = DcFile(open(wg, "rb").read())
        D.patch_own_ammo(wg)
        bp = os.path.join(dc1, "bullet-settings.bin")
        b = DcFile(open(bp, "rb").read())
        D.patch_milsniper_ammo_bullet(b)
        for gun, own, s, cap in D.OWN_AMMO:
            D._ammo_bullet_copy(b, own, s)
        D.patch_assault_ammo_bullet(b)
        open(bp, "wb").write(b.save())

        def rows(f):
            ao = find_symbol(f, "*ammo-to-weapon-array*")
            n, arr = f.q(ao) & 0xffffffff, f.q(ao + 8)
            return [(f.q(arr + 16 * i), f.q(arr + 16 * i + 8)) for i in range(n)]

        def ammo(f, gun):
            sa = f.q(f.q(map_get(f, find_symbol(f, "*weapon-gameplay-defs*"), fnv(gun)) + 0x10))
            return [f.q(f.q(sa + 8) + 8 * i) for i in range(f.q(sa) & 0xffffffff)]

        g = DcFile(open(wg, "rb").read())
        own = {fnv(gun): (fnv(o), fnv(s)) for gun, o, s, cap in D.OWN_AMMO}
        want = [(own[w][0] if w in own and a == own[w][1] else a, w) for a, w in rows(before)]
        assert rows(g) == want, "other ammo users changed"
        for gun, o, s, cap in D.OWN_AMMO:
            assert ammo(before, gun)[0] == fnv(s), gun + ": before"
            assert ammo(g, gun)[0] == fnv(o), gun
            assert [w for a, w in rows(g) if a == fnv(o)] == [fnv(gun)], gun + ": users"
        for gun, s in ((D.TAC, "ammo-shotgun"), (D.SHORTY, "ammo-shotgun-baserri"), ("rifle-mpx5", "ammo-rifle-mpx5"), ("rifle-vepr", "ammo-rifle-vepr")):
            assert ammo(g, gun) == ammo(before, gun) and ammo(g, gun)[0] == fnv(s), gun + " changed"
            assert fnv(gun) in [w for a, w in rows(g) if a == fnv(s)], gun + " lost its ammo"

        f = DcFile(open(inv, "rb").read())
        mo = find_symbol(f, "*player-inventory-t2*")
        mo0 = find_symbol(items, "*player-inventory-t2*")
        assert (f.q(mo) & 0xffffffff) == (items.q(mo0) & 0xffffffff) + 1 + len(D.OWN_AMMO)
        keys = [f.q(f.q(mo + 8) + 8 * i) for i in range(f.q(mo) & 0xffffffff)]
        assert keys == sorted(keys), "item map not sorted"
        for gun, o, s, cap in D.OWN_AMMO:
            t, m = map_get(f, mo, fnv(o)), D._inv_item(f, s)
            diff = [x for x in range(0, 0xc0, 8) if f.q(t + x) != f.q(m + x)]
            assert diff == ([0x0, 0x88] if cap else [0x0]), (o, [hex(x) for x in diff])
            assert [x for x in range(0, 0xc0, 8) if bool(f.is_ptr(t + x)) != bool(f.is_ptr(m + x))] == [], "pointer slots"
            assert struct.unpack_from("<I", f.data, t + 0x88)[0] == (cap or struct.unpack_from("<I", f.data, m + 0x88)[0])
        D.verify_own_ammo(dc1)

        ext = open(os.path.join(HERE, "..", "ext", "t2r-ext.c"), encoding="utf-8", errors="replace").read()
        for name, gun in (("PUMP_AMMO", 0), ("DBL_AMMO", 1), ("GALIL_AMMO", 2), ("VZ58_AMMO", 3)):
            assert f'#define {name} "{D.OWN_AMMO[gun][1]}"' in ext, name
        print("OK: every purchasable has its own ammo pool")
    finally:
        shutil.rmtree(tmp, ignore_errors=True)


if __name__ == "__main__":
    main()
