#pragma once

// Native owner of tools/ext/intwarp.c: the slowed hold of the fist
// Interrogation. The pure core (intwarp-core.hpp) is an exact transliteration
// of the ext's clip<->real move-time mapping (`ExtraTotal = 1632.256809 ms`,
// kill at clip 4600 -> real 7983.86 s-shifted). 
//
// Honest gap: there is NO native animation-speed signal (no `iw_tick` clock
// pull, no `gx_melee_begin`/`ex_begin` exec-camera hook, no paired hook that
// advances `g_iw.base`; the native paired move clock is already real ms). So
// `Warped()` stays FALSE and the intwarp owner applies no slow-down: the pure
// mapping is present for a future producer that can report an animation-slowed
// signal. Wiring point: net::audio::intvox sets `BeginIn::warped`.
//
// No engine, audio, network or clock of its own; every query forwards to core.

#include <cstdint>

namespace net::intwarp {

    // ext g_iw.on: is the slowed hold active on THIS move? false unless a real
    // animation-slowed signal exists (none native yet).
    bool Warped();

    // Pure core forwards (clip ms <-> real ms of the move).
    double RateClip(double c);   // playback rate at clip ms
    double RealMs(double c);     // clip ms -> real ms
    double ClipMs(double r);     // real ms -> clip ms
    double ExtraAt(double realMs); // ms of move time lost to the slow-down
    float  RateReal(double r);   // playback rate at real ms
    double ExtraTotal();         // total ms the whole warp adds

    // Native animation-speed seam. `SetWarped`/`NoteAnimSpeed` report a real
    // slowed hold; `Begin`/`End` bracket a fist interrogation; `AdvanceBase`
    // advances the move clock. With no signal `Warped()` stays false (no slow-down).
    void SetWarped(bool on);
    void NoteAnimSpeed(double speed);   // 1.0 = normal; <1 = slowed
    void Begin(double baseClipMs);
    void End();
    void AdvanceBase(double realMs);
    double Base();                       // clip base ms
    double RealRate();                   // current playback rate at base
    void Reset();

} // namespace net::intwarp
