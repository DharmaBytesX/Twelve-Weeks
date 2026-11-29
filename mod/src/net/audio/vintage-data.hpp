#pragma once

#include "vintage-core.hpp"

#include <cstdint>

// Guarded bolt-carrier data for the Vintage Rifle. The ext generates
// tools/ext/vintage_bolt_built.h (VBL_CAR[row][level] = the rechamber clip SIDs for
// level 0/1/2, T2R_VBL_N rows) from the private re-timed hunting-rifle animation
// copies. That header is not in this tree, so the default build has an empty table:
// kHave = false, kCount = 0, Carrier() = 0, and the pure core's default bolt cycles.
//
// Build with -DTO1_VINTAGE_BOLT_DATA and supply a private `vintage_bolt_built.h`
// defining T2R_VBL_N and VBL_CAR[][3] (core::kBoltLevels columns). RowFor/ClipFor/CycleFor
// are thin wrappers over vintage-core.hpp's pure row/clip/cycle rules, used only in
// this guarded path; without it they are inert stubs.
//
// HONEST GAP: the ext also answers a raw overlay find-entry detour (vbl_answer) so the
// re-timed clips are installed on our body. There is no native owner for find-entry in
// this port, so that detour is deliberately NOT reproduced here. This wrapper exposes
// the carrier rows only; no claim is made that the animation override runs natively.
// No ext edit, generated file or sidecar is required to compile the default build.

#if defined(TO1_VINTAGE_BOLT_DATA) && __has_include("vintage_bolt_built.h")
#  include "vintage_bolt_built.h"
#  define TO1_VINTAGE_EXTERNAL_BOLT 1
#endif

namespace net::audio::vintage::data {

#if defined(TO1_VINTAGE_EXTERNAL_BOLT)

    inline constexpr bool kHave = true;
    inline constexpr int  kCount = static_cast<int>(T2R_VBL_N);

    inline int Rows() noexcept
    {
        return kCount > core::kBoltPoolEntries ? core::kBoltPoolEntries : kCount;
    }

    inline uint64_t Carrier(int row, int level) noexcept
    {
        if (row < 0 || row >= Rows() || level < 0 || level >= core::kBoltLevels)
            return 0;
        return VBL_CAR[row][level];
    }

    inline int RowFor(uint64_t clipSid) noexcept
    {
        return core::BoltRowFor(&VBL_CAR[0][0], Rows(), clipSid);
    }

    inline uint64_t ClipFor(int row, int level) noexcept
    {
        return core::BoltClipFor(&VBL_CAR[0][0], Rows(), row, level);
    }

    inline float CycleFor(int level) noexcept
    {
        return core::BoltCycleFor(level, nullptr);
    }

#else

    inline constexpr bool kHave = false;
    inline constexpr int  kCount = 0;

    inline int      Rows() noexcept { return 0; }
    inline uint64_t Carrier(int, int) noexcept { return 0; }
    inline int      RowFor(uint64_t) noexcept { return -1; }
    inline uint64_t ClipFor(int, int) noexcept { return 0; }
    inline float    CycleFor(int) noexcept { return core::kBoltCycles[0]; }

#endif

} // namespace net::audio::vintage::data
