#pragma once

// Private bridge for the generated built-in bag tracks (tools/ext/bp_track.h, made by
// tools/bp_track_from_bin.py). The generated table is NOT shipped with the mod: a build
// that owns the data defines TO1_BP_TRACK_DATA and supplies a private
// "bp_track_generated.hpp" on the include path. It is included inside this namespace and
// must declare the ext's unqualified names:
//   static const struct { uint8_t c; uint16_t i; float v[3]; } BPT_H[];  #define BPT_H_N ...
//   static const struct { uint8_t c; uint16_t i; float v[7]; } BPTR_H[]; #define BPTR_H_N ...
// With the macro / header absent the arrays below are inert (zero seeds); backpack.cpp
// then logs honestly that no built-in seeds are compiled. Never add the private header
// to the repository.

#include <cstdint>

namespace net::match::backpack {

#if defined(TO1_BP_TRACK_DATA) && __has_include("bp_track_generated.hpp")
#  include "bp_track_generated.hpp"

    inline constexpr bool kHaveBuiltInTrackSeeds = true;

#else

    struct BptSeedRow { uint8_t c; uint16_t i; float v[3]; };
    struct BptrSeedRow { uint8_t c; uint16_t i; float v[7]; };

    inline constexpr BptSeedRow BPT_H[1] = {};
    inline constexpr int BPT_H_N = 0;
    inline constexpr BptrSeedRow BPTR_H[1] = {};
    inline constexpr int BPTR_H_N = 0;

    inline constexpr bool kHaveBuiltInTrackSeeds = false;

#endif

}   // namespace net::match::backpack
