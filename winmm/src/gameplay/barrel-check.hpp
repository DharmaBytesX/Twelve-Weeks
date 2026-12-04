#pragma once

#include <cstdint>

namespace gameplay::barrelcheck {

    extern bool g_enabled;
    extern bool g_drawDebug;
    extern float g_rHandVOffset;
    extern float g_rHandHOffset;
    extern float g_bodyPull;

    void Tick();

    bool ShotBlocked();

    void LatchProjectile(uintptr_t process);

    // fromProjectile: the impact comes from a projectile (arrow, bolt), not a bullet fired this frame.
    bool ImpactBlocked(uintptr_t bulletArgs, bool fromProjectile = false);

    // hk_Shot: a local shot left the weapon (bow / crossbow release included); records the blocked state at that moment.
    void NoteLocalRelease();

    void NotifyDeniedImpact();
}
