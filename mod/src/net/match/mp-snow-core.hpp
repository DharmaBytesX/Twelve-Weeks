#pragma once

// Pure rules of tools/ext/mpsnow.c: winter-map garment snow strength, runtime
// accumulation cap / task-begin and the all-bodies-indoor melt / regrow clock.
// No engine, material-table, file or camera seam lives here. The guarded native
// owner stays inert unless a private `mp_snow_built.h` supplies the re-pointed
// material tables (T2R_MP_SNOW_BUILT=1).

#include <algorithm>
#include <cmath>
#include <cstdint>
#include <cstring>

namespace net::match::mp_snow::core {

    inline constexpr float kLevel     = 0.20f;   // garment strength on the winter map
    inline constexpr float kCoverCap  = 0.10f;   // particles:snow-maximum-coverage
    inline constexpr float kTaskBegin = 0.0f;    // particles:snow-task-begin-coverage
    inline constexpr float kMeltS     = 20.0f;   // all bodies indoors: LEVEL -> 0
    inline constexpr float kRegrowS   = 60.0f;   // someone outdoors: 0 -> LEVEL
    inline constexpr int   kSlowEvery = 15;      // strength / melt tick
    inline constexpr int   kHoodEvery = 10;      // winter Seraphite hood tick

    inline constexpr const char* kWinterMap = "Supermarket";
    inline constexpr const char* kOff       = "t2r-no-mp-snow.txt";
    inline constexpr const char* kNoWinterLooks = "t2r-no-winter-looks.txt";
    inline constexpr const char* kForce     = "t2r-mp-snow-force.txt";
    inline constexpr const char* kXpak      = "t2r-snow-xpak-test.txt";
    inline constexpr const char* kAccumLayer = "*pat-rs-pat-snow-accum*";
    inline constexpr const char* kMeltLayer  = "*rs-pat-chalet-snow-accum-interior*";
    inline constexpr const char* kMaxCoverageKey  = "particles:snow-maximum-coverage";
    inline constexpr const char* kTaskBeginKey    = "particles:snow-task-begin-coverage";

    [[nodiscard]] inline bool WinterMap(const char* map) noexcept
    {
        return map && std::strcmp(map, kWinterMap) == 0;
    }

    // ext: an unreadable / out-of-range force file falls back to LEVEL, except
    // the cross-pak test file whose default is 0.5. Values are clamped to 0..1.
    [[nodiscard]] inline float ForceDefault(bool xpak) noexcept
    {
        return xpak ? 0.5f : kLevel;
    }

    [[nodiscard]] inline float ClampStrength(float v) noexcept
    {
        if (!std::isfinite(v)) return 0.0f;
        return std::clamp(v, 0.0f, 1.0f);
    }

    struct State {
        float    melt = 0.0f;           // 0 fresh .. 1 fully melted
        float    applied = -1.0f;       // last strength written to the tables
        bool     onWinter = false;      // last slow tick: snow wanted (ext mpsnow_on_winter)
        uint64_t lastMs = 0;            // melt wall-time stamp (ext mt)
        bool     haveMs = false;        // a stamp was taken (ext's `mt ?` truth check)
        uint64_t capAtMs = 0;           // accumulation-cap re-assert stamp
        uint64_t appliedAtMs = 0;       // table re-assert stamp (ext at); NOT lastMs
    };

    // One slow tick of the melt clock. Wall time is capped at 1 s per step so a
    // hitch cannot jump a body from bare to white.
    inline void StepMelt(State& s, uint64_t nowMs, bool onWinter,
                         bool allIndoor) noexcept
    {
        const float dt = s.haveMs && nowMs >= s.lastMs
                       ? static_cast<float>(nowMs - s.lastMs) * 0.001f : 0.0f;
        s.lastMs = nowMs;
        s.haveMs = true;
        const float d = std::min(dt, 1.0f);
        const float w = onWinter && allIndoor ? 1.0f : 0.0f;
        s.melt += w * d / kMeltS - (1.0f - w) * d / kRegrowS;
        s.melt = std::clamp(s.melt, 0.0f, 1.0f);
        if (!onWinter)
            s.melt = 0.0f;
    }

    [[nodiscard]] inline float Strength(float want, const State& s) noexcept
    {
        return ClampStrength(want * (1.0f - s.melt));
    }

} // namespace net::match::mp_snow::core
