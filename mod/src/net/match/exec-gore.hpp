#pragma once

#include <cstdint>

// Native exec-gore producer (tools/ext/t2r-ext.c exec_gore, the bloodbuild half):
// gun-execution shots have no projectile hit on the victim's screen, so SP's
// blood mask / pool are stamped from the move's shot schedule instead. The mod
// already owns bloodbuild's GunWound() / GunPool() sinks; this owner supplies a
// guarded producer from the paired shot schedule and the real local shot.
//
// All rules live in bloodbuild-core.hpp (GoreClass / GoreKnee / GoreZone /
// IsLastGoreShot / GoreWanted / GorePoolWanted). No Gore_Spawn hook: the gore
// particle / decal path stays with the engine. No network message: every screen
// reads the same paired move and schedule.
//
// There is still no native gunexec_aim.h producer, so an exec is inert until a
// producer stamps paired::BeginGunExec* / SetShotSchedule().

namespace net::match::exec_gore {

    // Arm (or re-arm) for the current paired gun exec. Idempotent per move uid;
    // Tick calls it on the active transition so a caller never has to.
    void Begin();

    // A real local shot: latch the held weapon's SID from weapon+0x840 (the
    // class comes from the held weapon, never from the pair). Safe to call on
    // every shot; does nothing when no gun exec is armed or the ext is loaded.
    void NoteShot(uintptr_t weapon);

    // Once per frame: consume the due (non-arrow) shots from paired::NextShot()
    // and feed bloodbuild's wound mask / last-shot pool. Safe before Begin().
    void Tick();

    // Match reset / disconnect: clear the armed move and the latched weapon.
    void Reset();

}
