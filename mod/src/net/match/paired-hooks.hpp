#pragma once

// Native owner of the paired-move engine gates in tools/ext/paired.c and
// tools/ext/t2r-ext.c: withhold the engine Death anim on our own victim half,
// defer the two clear-alls, ragdoll from the half's final pose at the end, hold
// the executed puppet's lethal HP until BOTH halves are over and keep that
// puppet from reading dead while our attacker half still plays.
//
// All decisions live in paired-hold-core.hpp. This owner supplies the engine
// pointers, the pinned prologue checks and five safetyhook inline hooks (no
// vtable writes / raw detours), one per base engine function:
//   0x142028660 death-controller action Start (the vtable slot 0x28 target)
//   0x1420280a0 death-controller clear-all-actions
//   0x142029960 player anim-list clear-all-actions
//   0x1fecf70   health-component hp setter
//   0x500b0     peer-is-dead query
// Every entry yields completely while the legacy ext is loaded.

namespace net::anim::paired::hold {

    // Idempotent; call after NetTick has settled boot::ExtLoaded().
    void Install();

    // Once per frame: release the deferred clear-all / ragdoll at the end of
    // our held victim half and apply a held lethal hp at the end of a held
    // attacker half. Safe before Install().
    void Tick();

    // Match reset / disconnect. Hooks stay installed; all latches clear.
    void Reset();

}
