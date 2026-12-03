#pragma once

#include <cstddef>
#include <cstdint>

// Native owner of tools/ext/gearup13.c: the 2013 GEAR UP page -- one tick-driven
// page ("to1/gearup13") with a loadout LIST view and a loadout EDIT view, the
// custom-loadout / name files, and the lobby-object write path.
//
// The pure rules (index mapping, option build/equality, LP and name rules) are
// in gearup13-core.hpp. This owner supplies the page stack, widgets, input,
// clock, locale, skill/weapon data and the guarded lobby writes. It is a sole
// owner only while t2r-ext.dll is absent; an ext-pushed page is adopted, never
// pushed twice.
//
// Tick() runs once per frame from boot::FrameTick in tick::Session(), before
// nrui::Tick() and before net::requeue::Tick(). Reset() runs from
// net::replication::ResetRuntime().

namespace net::ui::gearup13 {

    void Tick(uint64_t now);
    void Reset();

    // True while this owner replaces the stock loadout / picker flow (the ext is
    // not installed and t2r-no-gearup13.txt is absent). net-gui2 uses this to
    // stand down; the 2013 page owns the same widgets and input.
    bool Enabled();

    // The native page is on top of the HUD menu stack and owns input.
    bool Active();

    // Mid-match CHANGE LOADOUT: opened from the pause menu's changeLoadout
    // button or F1. Takes a snapshot and applies the pick at the next spawn.
    // No-op when the ext is installed, outside a live match, or already open.
    void OpenMatchChange();

    // The active loadout's four authored skill rows (slot 1..3 + the fourth
    // skill), in ext MSG_SK_SYNC order. Empty rows are id / level 0. This is
    // the native seam that replaces the ext's g_sk4_cur + launcher JSON for
    // skill sync and the Crafter consumer.
    void LocalSkillRows(uint8_t id[4], uint8_t lv[4]) noexcept;
    int  LocalSkillLevel(int id) noexcept;

    // ---- gunlimit seams (net/gunlimit/gunlimit.cpp calls these; no header cycle -
    // gearup13.hpp does not include gunlimit.hpp and vice versa) ----------------

    // The limit mask of loadout idx: bit i set when any of its 3 weapon rows
    // (Row(ws,row).sid for ws 0=large,1=small,2=purch) carries a gun from the
    // gunlimit table. 0 when it carries none.
    uint32_t LoadoutLimitMask(int idx) noexcept;

    // The limit mask of the loadout the player intends to spawn with: the
    // pending pick (g_pending) when one exists, else the lobby object's.
    uint32_t IntendedLimitMask() noexcept;

    // First candidate loadout (preset classes then created custom slots) whose
    // limit mask does not intersect `blocked` and that is a valid loadout;
    // -1 when none.
    int FirstAllowedLoadout(uint32_t blocked) noexcept;

    // Apply a mid-match gunlimit switch to loadout `idx`: pending + SnapTake()
    // + WriteLobby(copy,true). Never calls SelectLoadout() (no recursion back
    // through PickRefused). No-op outside a live match or for a bad index.
    void ApplyGunlimitSwitch(int idx) noexcept;

    // Public wrapper of the static LoadoutNameText below (the name the page
    // draws for loadout idx).
    const char* LoadoutName(int idx, char* out, size_t cap) noexcept;

} // namespace net::ui::gearup13
