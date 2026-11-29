#pragma once

// Native sole owner of tools/ext/sp_parity.c. The pure rules (config pools,
// sprint window, FireEffect drop set, effort / reload SIDs and census limits)
// live in sp-parity-core.hpp; the engine, sidecar and network seams stay here.
//
// boot::FrameTick() calls Tick(now) every frame; net-replication.cpp calls
// Reset() on a match / level reset. Install() is idempotent and is also called
// lazily by Tick(), because both call sites only drive the frame tick.

#include <cstdint>

namespace net::audio::sp_parity {

    // Install the FireEffect filter and the sound-request sidecar hook. Safe to
    // call more than once; hooks persist across Reset().
    void Install();

    // One frame: bag gate, own / puppet config swaps, Agility quiet state,
    // global levels and the opt-in sound / camera census.
    void Tick(uint64_t nowMs);

    // Restore config slots and clear per-match state. Pools, the one-shot bag
    // gate latch and installed hooks are deliberately preserved.
    void Reset();

} // namespace net::audio::sp_parity
