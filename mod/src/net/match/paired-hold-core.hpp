#pragma once

// Pure rules for the native paired-move death hooks (tools/ext/paired.c's vdf_*
// and set_hp_hook / peer_dead_hook gates). No engine header, no Windows, no
// clock, no hook lives here: paired-hooks.cpp supplies the paired state, the
// wall clock, the body pointers and the safetyhook calls. Tests:
// mod/tests/paired_hold_core_test.cpp.
//
// The ext withholds the engine's own Death ANIM while our body plays the victim
// half of a lethal pair, and holds the executed puppet's lethal HP until BOTH
// halves are over (the victim half can run ~1.3 s longer than ours). The mod's
// own execution system supplies the move time / clip lengths through the paired
// bridge; when a clip length is unknown the pure rules fall back to killS + the
// ext's victim tail, capped so a stale state can never hold a death forever.

#include <algorithm>
#include <cstdint>

namespace net::anim::paired::hold::core {

    // paired.hpp kFLethal, mirrored here so this header stays standalone.
    inline constexpr uint32_t kLethalBit = 0x01;

    inline constexpr double kMaxHoldMs = 4000.0;   // ext's longest kick-pair victim half + slack
    inline constexpr double kVicTailMs = 1300.0;  // ext: the victim half outruns ours by up to 1.3 s

    struct Gate {
        int      role = 0;          // 1 attacker, 2 victim, 0 idle (paired.hpp)
        int      kind = 0;          // paired.hpp Kind
        uint32_t flags = 0;
        bool     ownVictimBody = false;  // entVic == SID("player")
        int      vic = -1;          // the executed slot on this screen
        double   nowMs = 0.0;
        double   t0Ms = 0.0;        // move start on the shared clock
        float    attDur = 0.0f;     // attacker half length (s), 0 = unknown
        float    vicDur = 0.0f;     // victim half length (s), 0 = unknown
        float    killS = 0.0f;      // move time of the kill (s), 0 = unknown
    };

    // The HP / corpse hold runs until the longer of the two halves is over.
    inline double HoldWindowMs(const Gate& g) noexcept
    {
        double d = static_cast<double>(std::max(g.attDur, g.vicDur)) * 1000.0;
        if (!(d > 0.0) && g.killS > 0.0f)
            d = static_cast<double>(g.killS) * 1000.0 + kVicTailMs;
        if (!(d > 0.0))
            d = kMaxHoldMs;
        return std::min(d, kMaxHoldMs);
    }

    inline bool InWindow(const Gate& g) noexcept
    {
        if (g.t0Ms <= 0.0 || g.nowMs < g.t0Ms)
            return true;                  // no start stamp yet: do not drop a fresh hold
        return g.nowMs - g.t0Ms < HoldWindowMs(g);
    }

    // Our own body plays the victim half: withhold the Death anim side, the
    // death controller's clear-all and the player's list clear-all (ext vdf_*).
    inline bool OwnDeathAnimHold(const Gate& g) noexcept
    {
        return g.role == 2 && g.ownVictimBody && (g.flags & kLethalBit) != 0
            && InWindow(g);
    }

    // The attacker holds the executed puppet's lethal HP until BOTH halves end.
    inline bool PuppetLethalHold(const Gate& g, int slot) noexcept
    {
        return g.role == 1 && (g.flags & kLethalBit) != 0
            && slot >= 0 && slot == g.vic && InWindow(g);
    }

    // peer_dead_hook only holds the puppet while our ATTACKER half is still on
    // (ext psync_attacked_slot): a longer victim half must not keep a corpse alive.
    inline bool PuppetDeadHold(const Gate& g, int slot) noexcept
    {
        if (g.role != 1 || slot < 0 || slot != g.vic)
            return false;
        double d = static_cast<double>(g.attDur) * 1000.0;
        if (!(d > 0.0) && g.killS > 0.0f)
            d = static_cast<double>(g.killS) * 1000.0;
        if (!(d > 0.0))
            d = kMaxHoldMs;
        if (g.t0Ms <= 0.0 || g.nowMs < g.t0Ms)
            return true;
        return g.nowMs - g.t0Ms < std::min(d, kMaxHoldMs);
    }

    inline bool DeferListClear(const Gate& g) noexcept { return OwnDeathAnimHold(g); }
    inline bool WithholdCtrlClear(const Gate& g) noexcept { return OwnDeathAnimHold(g); }
    inline bool DetachDeathAction(const Gate& g) noexcept { return OwnDeathAnimHold(g); }

    // A held lethal set is applied only while the recorded body is still the
    // executed puppet (a respawn / disconnect replaces the handle).
    inline bool ApplyHeldHp(bool sameBody, bool slotStillHeld) noexcept
    {
        return sameBody && !slotStillHeld;
    }

} // namespace net::anim::paired::hold::core
