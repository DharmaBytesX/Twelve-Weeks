#pragma once

#include "nrbox-core.hpp"

#include <cstdint>

// Native `nrbox.c`: No Return supply crate over stock boxes. `t2r-old-supplybox`,
// `t2r-old-crate-open`, `t2r-no-crate-marker`, `t2r-crate-clip-sounds`,
// `t2r-crate-own-sounds`, `t2r-no-boxsound`, `t2r-no-crate-lock`, `t2r-no-box-floor`.
namespace net::match::nrbox {

    using SpawnFn = uint64_t (*)(const char* actor, const float pos[4], const float q[4]);
    using AnimateFn = uint64_t (*)(uint64_t obj, const char* clip, float blend);
    using SetLocatorFn = bool (*)(uint64_t obj, const float pos[4], const float q[4]);
    using HideFn = void (*)(uint64_t obj);
    using KinematicFn = int (*)(uint64_t obj);

    void SetSpawnFn(SpawnFn fn); void SetAnimateFn(AnimateFn fn);
    void SetSetLocatorFn(SetLocatorFn fn); void SetHideFn(HideFn fn); void SetKinematicFn(KinematicFn fn);

    void Reset(); void Tick(uint64_t now);

    int  NoteBox(uint64_t spawnerHash, const float pos[3], const float q[4]); // returns crate idx / -1
    bool OpenStart(uint64_t spawnerHash, bool local);
    void NoteClose(int i);
    bool Off(); bool OldOpen();

    int  FloorState(int i);   // 0 same 1 up 2 down
    int  CrateCount();

} // namespace net::match::nrbox
