#pragma once

#include <cstdint>

namespace gameplay::weapons {

    enum class Slot : std::uint8_t { Primary, Secondary, Purchasable };

    inline constexpr int kEmpty = -1;
    constexpr bool CanBeEmpty(Slot s) { return s != Slot::Secondary; }

    struct Weapon {
        const char* name;
        const char* icon;
        const char* sid;
        std::uint32_t lpCost;
        std::uint32_t startingAmmoAmount;
        std::uint32_t ammoCost;    // parts per ammo refill (backpack)
        std::uint32_t ammoAmount;  // rounds granted per refill
        const char* desc;        // backpack blurb for the weapon
        const char* ammoDesc;    // backpack blurb when buying its ammo
    };

    struct WeaponPurchasable {
        const char* name;
        const char* icon;
        const char* sid;
        std::uint32_t lpCost;      // loadout points to carry the slot
        std::uint32_t startingAmmoAmount;
        std::uint32_t buyCost;     // parts to buy the weapon in match
        std::uint32_t ammoCost;    // parts per ammo refill
        std::uint32_t ammoAmount;  // rounds granted per refill
        const char* desc;
        const char* ammoDesc;
    };

    inline constexpr Weapon kPrimary[] = {
        {
            .name = "VEPR RIFLE",
            .icon = "hud/weapons/guns/rifle-vepr/vepr.png",
            .sid = "rifle-vepr",
            .lpCost = 2,
            .startingAmmoAmount = 9,
            .ammoCost = 150,
            .ammoAmount = 5,
            .desc = "Full-auto rifle. Steady damage at mid range.",
            .ammoDesc = "Rifle rounds for your Vepr.",
        },
        {
            .name = "HUNTING RIFLE",
            .icon = "hud/weapons/guns/rifle-remington-bolt/remington-bolt.png",
            .sid = "rifle-remington-bolt",
            .lpCost = 2,
            .startingAmmoAmount = 5,
            .ammoCost = 250,
            .ammoAmount = 5,
            .desc = "Bolt-action. One shot, one kill at range.",
            .ammoDesc = "Long rifle rounds for your hunting rifle.",
        },
        {
            .name = "DOUBLE BARREL",
            .icon = "hud/weapons/guns/shotgun-baserri-over-under/baserri.png",
            .sid = "shotgun-baserri-over-under",
            .lpCost = 2,
            .startingAmmoAmount = 4,
            .ammoCost = 280,
            .ammoAmount = 4,
            .desc = "Two barrels, devastating up close.",
            .ammoDesc = "Shells for your double barrel.",
        },
        {
            .name = "BOW",
            .icon = "hud/weapons/guns/bow-ellie/bow.png",
            .sid = "bow-ellie",
            .lpCost = 2,
            .startingAmmoAmount = 7,
            .ammoCost = 200,
            .ammoAmount = 4,
            .desc = "Silent and lethal. Arrows can be recovered.",
            .ammoDesc = "Arrows for your bow.",
        },
    };

    inline constexpr Weapon kSecondary[] = {
        {
            .name = "BERETTA",
            .icon = "hud/weapons/guns/pistol-beretta/beretta.png",
            .sid = "pistol-beretta",
            .lpCost = 0,   // was 1 (winmm_patches.py: lp-9mm-free)
            .startingAmmoAmount = 10,
            .ammoCost = 150,
            .ammoAmount = 5,
            .desc = "Reliable sidearm with a fast draw.",
            .ammoDesc = "Pistol rounds for your Beretta.",
        },
        {
            .name = "REVOLVER",
            .icon = "hud/weapons/guns/pistol-revolver-taurus/revolver.png",
            .sid = "pistol-revolver-taurus",
            .lpCost = 0,   // was 2 (winmm_patches.py: lp-revolver-free)
            .startingAmmoAmount = 7,
            .ammoCost = 180,
            .ammoAmount = 4,
            .desc = "Heavy hitting, slow to reload.",
            .ammoDesc = "Revolver rounds for your revolver.",
        },
        {
            .name = "GLOCK",
            .icon = "hud/weapons/guns/pistol-glock/glock.png",
            .sid = "pistol-glock",
            .lpCost = 1,
            .startingAmmoAmount = 10,
            .ammoCost = 150,
            .ammoAmount = 5,
            .desc = "Larger magazine, lighter per shot.",
            .ammoDesc = "Pistol rounds for your Glock.",
        },
    };

    inline constexpr WeaponPurchasable kPurchasable[] = {
        {
            .name = "PUMP SHOTGUN",
            .icon = "hud/weapons/guns/shotgun-remington-pump/remington-pump.png",
            .sid = "shotgun-remington-pump",
            .lpCost = 4,
            .startingAmmoAmount = 2,
            .buyCost = 400,
            .ammoCost = 480,
            .ammoAmount = 2,
            .desc = "Pump action with a tighter spread.",
            .ammoDesc = "Shells for your pump shotgun.",
        },
        {
            .name = "HUNTING PISTOL",
            .icon = "hud/weapons/guns/pistol-xcaliber/xcaliber.png",
            .sid = "pistol-xcaliber",
            .lpCost = 3,
            .startingAmmoAmount = 3,
            .buyCost = 350,
            .ammoCost = 250,
            .ammoAmount = 6,
            .desc = "Precision sidearm, huge stopping power.",
            .ammoDesc = "Rounds for your hunting pistol.",
        },
        {
            .name = "GALIL RIFLE",
            .icon = "hud/weapons/guns/rifle-galil/galil.png",
            .sid = "rifle-galil",
            .lpCost = 3,
            .startingAmmoAmount = 15,
            .buyCost = 400,
            .ammoCost = 300,
            .ammoAmount = 25,
            .desc = "Full-auto rifle with a deep magazine.",
            .ammoDesc = "Rifle rounds for your Galil.",
        },
        {
            .name = "MPX5",
            .icon = "hud/weapons/guns/rifle-mpx5/mpx5.png",
            .sid = "rifle-mpx5",
            .lpCost = 3,   // was 6 (winmm_patches.py: lp-mpx5-3)
            .startingAmmoAmount = 15,
            .buyCost = 400,
            .ammoCost = 250,
            .ammoAmount = 15,
            .desc = "High rate of fire, low recoil, close range.",
            .ammoDesc = "Submachine gun rounds for your MPX5.",
        },
        {
            .name = "CROSSBOW",
            .icon = "hud/weapons/guns/crossbow/crossbow.png",
            .sid = "crossbow",
            .lpCost = 3,   // was 2 (winmm_patches.py: lp-crossbow-3)
            .startingAmmoAmount = 4,
            .buyCost = 350,
            .ammoCost = 285,
            .ammoAmount = 4,
            .desc = "Silent, and bolts can be recovered.",
            .ammoDesc = "Bolts for your crossbow.",
        },
    };

    inline constexpr int kPrimaryCount = int(sizeof(kPrimary) / sizeof(kPrimary[0]));
    inline constexpr int kSecondaryCount = int(sizeof(kSecondary) / sizeof(kSecondary[0]));
    inline constexpr int kPurchasableCount = int(sizeof(kPurchasable) / sizeof(kPurchasable[0]));

    // t2r-ext weapon tables: the ext builds longer tables (cloned rows, suppressed variants, the Snubby, the MPX5) and
    // swaps them in. v1.08 kept the tables constant; the ext repointed the five rip-relative leas that load them (Get
    // 0x180018a3a / a93 / acb, FUN_180018b60 0x180018b96 / bb8) and rewrote two u32[3] count tables (0x1800a0da4, the
    // one Count / Valid / Get read; 0x1800a7bc4, the GEAR UP picker's). Here they are variables, read on every call
    // (tools/winmm_abi/abi_map.txt IMM / DATA rows).
    inline const Weapon* volatile g_primary = kPrimary;
    inline const Weapon* volatile g_secondary = kSecondary;
    inline const WeaponPurchasable* volatile g_purchasable = kPurchasable;
    inline volatile std::uint32_t g_counts[3] = { std::uint32_t(kPrimaryCount), std::uint32_t(kSecondaryCount), std::uint32_t(kPurchasableCount) };
    inline volatile std::uint32_t g_pickerCounts[3] = { std::uint32_t(kPrimaryCount), std::uint32_t(kSecondaryCount), std::uint32_t(kPurchasableCount) };

    inline int Count(Slot s)
    {
        const unsigned i = static_cast<unsigned>(s);
        return i < 3 ? static_cast<int>(g_counts[i]) : 0;
    }

    // rows the GEAR UP picker lists (the ext lists the base guns there; a suppressed variant is picked as its level)
    inline int PickerCount(Slot s)
    {
        const unsigned i = static_cast<unsigned>(s);
        return i < 3 ? static_cast<int>(g_pickerCounts[i]) : 0;
    }

    inline bool Valid(Slot s, int index) { return index >= 0 && index < Count(s); }

    inline const WeaponPurchasable* AtPurchasable(int index)
    {
        return Valid(Slot::Purchasable, index) ? &g_purchasable[index] : nullptr;
    }

    struct View {
        const char* name;
        const char* icon;
        const char* sid;
        std::uint32_t lpCost;
        std::uint32_t startingAmmoAmount;
        std::uint32_t buyCost;
        std::uint32_t ammoCost;
        std::uint32_t ammoAmount;
        const char* desc;
        const char* ammoDesc;
    };

    inline View Get(Slot s, int index)
    {
        if (!Valid(s, index)) return { "", "", "", 0, 0, 0, 0, 0, "", "" };
        switch (s) {
        case Slot::Primary: {
            const Weapon& w = g_primary[index];
            return { w.name, w.icon, w.sid, w.lpCost, w.startingAmmoAmount, 0, w.ammoCost, w.ammoAmount, w.desc, w.ammoDesc };
        }
        case Slot::Secondary: {
            const Weapon& w = g_secondary[index];
            return { w.name, w.icon, w.sid, w.lpCost, w.startingAmmoAmount, 0, w.ammoCost, w.ammoAmount, w.desc, w.ammoDesc };
        }
        case Slot::Purchasable: {
            const WeaponPurchasable& w = g_purchasable[index];
            return { w.name, w.icon, w.sid, w.lpCost, w.startingAmmoAmount, w.buyCost, w.ammoCost, w.ammoAmount, w.desc, w.ammoDesc };
        }
        }
        return { "", "", "", 0, 0, 0, 0, 0, "", "" };
    }
}