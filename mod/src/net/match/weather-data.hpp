#pragma once

#include "weather-core.hpp"

#include <cstring>

// Guarded bridge to tools/maps/sp_lighting.py -> sp_lighting.h, the generated
// SP data that feeds weather.c's doorway fog shift and wind pin. That header is
// read-only generated tooling data, never edited or unconditionally included by
// this tree. The baseline build is inert: Count() == 0, every accessor returns
// nothing, and weather::Tick() keeps the producer seams / open-air defaults.
//
// A build that owns the data has two guarded choices:
//
//   1. TO1_WEATHER_SP_DATA and a private "weather_sp_data.hpp" on the include
//      path. That header supplies these functions in namespace
//      net::match::weather::data (the same signatures as the inert fallbacks):
//        int Count() noexcept;                                  // map entries
//        const char* Level(int i) noexcept;                     // pack level
//        int Openings(int i, core::Opening* out, int cap) noexcept;
//        int Holds(int i, const char** out, int cap) noexcept;
//        int Volumes(int i, core::Volume* out, int cap) noexcept;
//
//   2. T2R_DATA_SP_LIGHTING and the generated "sp_lighting.h" on the include
//      path (the ext's own generated tables). The wrappers below convert its
//      SplOpen / SplHold / SplVol rows; no mod source touches the generated
//      file, and the default build neither sees nor needs it.
//
// Map indices are the generated table indices (ext's g_imm_cam_k). The owner
// resolves the active one by matching the lobby map name against Level().

#if defined(TO1_WEATHER_SP_DATA) && __has_include("weather_sp_data.hpp")
#include "weather_sp_data.hpp"
#define TO1_WEATHER_SP_EXTERNAL 1

#elif defined(T2R_DATA_SP_LIGHTING) && __has_include("sp_lighting.h")
#include "sp_lighting.h"     // generated, read-only: g_spl / g_splOpen / g_splHold
#define TO1_WEATHER_SP_LEGACY 1
#endif

namespace net::match::weather::data {

#if defined(TO1_WEATHER_SP_LEGACY)

    inline int Count() noexcept { return SPL_N; }

    inline const char* Level(int i) noexcept
    {
        return i >= 0 && i < SPL_N ? g_spl[i].level : nullptr;
    }

    // SplOpen boxes are [x0, x1, y0, y1, z0, z1].
    inline int Openings(int i, core::Opening* out, int cap) noexcept
    {
        if (!out || cap <= 0 || i < 0 || i >= SPL_N)
            return 0;
        int n = 0;
        for (int a = 0; a < SPL_NOPEN && n < cap; ++a) {
            if (g_splOpen[a].map != i)
                continue;
            out[n++] = core::FromSpBox(g_splOpen[a].box);
        }
        return n;
    }

    inline int Holds(int i, const char** out, int cap) noexcept
    {
        if (!out || cap <= 0 || i < 0 || i >= SPL_N)
            return 0;
        int n = 0;
        for (int a = 0; a < SPL_NHOLD && n < cap; ++a)
            if (g_splHold[a].map == i)
                out[n++] = g_splHold[a].sym;
        return n;
    }

    inline int Volumes(int i, core::Volume* out, int cap) noexcept
    {
        if (!out || cap <= 0 || i < 0 || i >= SPL_N)
            return 0;
        int n = 0;
        const auto& src = g_spl[i];
        for (int v = 0; v < src.nvol && n < cap && n < core::kMaxVolumes; ++v) {
            core::Volume& dst = out[n++];
            dst.nface = src.vol[v].nface > core::kMaxFaces
                      ? core::kMaxFaces : src.vol[v].nface;
            for (int f = 0; f < dst.nface; ++f)
                std::memcpy(dst.face[f], src.vol[v].f[f], sizeof dst.face[f]);
        }
        return n;
    }

#elif !defined(TO1_WEATHER_SP_EXTERNAL)

    inline int Count() noexcept { return 0; }
    inline const char* Level(int) noexcept { return nullptr; }
    inline int Openings(int, core::Opening*, int) noexcept { return 0; }
    inline int Holds(int, const char**, int) noexcept { return 0; }
    inline int Volumes(int, core::Volume*, int) noexcept { return 0; }

#endif // data guard

} // namespace net::match::weather::data
