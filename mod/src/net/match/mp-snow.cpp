// ported from tools/ext/mpsnow.c. Pure rules live in mp-snow-core.hpp; the
// material-table / render-setting / file / look seams stay here.

#include "mp-snow.hpp"

#if __has_include("mp_snow_built.h")
#  include "mp_snow_built.h"
#endif
#ifndef T2R_MP_SNOW_BUILT
#  define T2R_MP_SNOW_BUILT 0
#endif

#include "log.hpp"
#include "engine/armor-rig.hpp"
#include "engine/exe_side.hpp"
#include "engine/flag.hpp"
#include "engine/lobby.hpp"
#include "engine/ptr.hpp"
#include "engine/script.hpp"     // log.hpp must precede script.hpp
#include "net/online/net-config.hpp"

#include <windows.h>

#include <cstdint>
#include <cstdio>
#include <cstring>

namespace net::match::mp_snow {

    namespace {
        core::State g;
        bool g_allIndoor = false;
    } // namespace (always present: the producer seam works in both builds)

#if T2R_MP_SNOW_BUILT

#  ifndef MP_SNOW_NTABLES
#    define MP_SNOW_NTABLES 0
#    define MP_SNOW_TABLES {0}
#  endif
#  ifndef MP_SNOW_WINTER_LOOKS
#    define MP_SNOW_WINTER_LOOKS 0
#  endif

    namespace {

        const uint64_t g_tables[MP_SNOW_NTABLES > 0 ? MP_SNOW_NTABLES : 1] = MP_SNOW_TABLES;

        bool LogCap(int& n, int cap) noexcept
        {
            return n < cap ? (++n, true) : false;
        }

        // ext mpsnow_winter: the engine lobby byte +0x18 is the map index; the
        // authoritative name comes from the same map table the vote uses.
        bool WinterMap() noexcept
        {
            uint8_t* lc = engine::lobby::RawObject();
            if (!lc || !engine::ptr::Readable(reinterpret_cast<uintptr_t>(lc), 0x20))
                return false;
            const int idx = lc[0x18];
            if (idx < 0 || idx >= net::config::MapCount())
                return false;
            return core::WinterMap(net::config::Map(idx).name);
        }

        // ext's two file switches, read only. The force file carries one float;
        // an unreadable / out-of-range value falls back to the ext's default.
        bool Forced(float& out) noexcept
        {
            const char* name = core::kForce;
            FILE* f = engine::exe_side::Open(name, "r");
            bool xpak = false;
            if (!f) {
                name = core::kXpak;
                f = engine::exe_side::Open(name, "r");
                xpak = true;
            }
            if (!f)
                return false;
            float v = 0.0f;
            if (std::fscanf(f, "%f", &v) != 1 || v < 0.0f || v > 1.0f)
                v = core::ForceDefault(xpak);
            std::fclose(f);
            out = core::ClampStrength(v);
            return true;
        }

        void SetFloat(uint64_t group, const char* key, float v) noexcept
        {
            DC::Call<"change-render-setting-value-float">(group, SID(key), v);
        }

        void HoldMeltRegion() noexcept
        {
            DC::Call<"override-render-settings">(SID(core::kMeltLayer),
                                                 0.0f, 0.0f, 0, 310, 0, 1, 0, 1.0f);
        }

        void ApplyCap() noexcept
        {
            const uint64_t g = SID(core::kAccumLayer);
            SetFloat(g, core::kMaxCoverageKey, core::kCoverCap);
            SetFloat(g, core::kTaskBeginKey, core::kTaskBegin);
        }

        void ApplyTables(float v, uint64_t& result) noexcept
        {
            result = 0;
            for (int i = 0; i < MP_SNOW_NTABLES; ++i)
                result = DC::Call<"set-table-shader-material-values-param">(
                    g_tables[i], v);
        }

        int s_nlog = 0;

    } // namespace

    void SetAllIndoor(bool allIndoor) noexcept { g_allIndoor = allIndoor; }

    void Tick(uint64_t nowMs, uint64_t frame) noexcept
    {
        // The SP interior snow-decay region is held every frame while snow was
        // wanted on the last slow tick (ext mpsnow_melt_frame). It is what makes
        // a body under a roof melt while one in the open is re-fed by snowfall.
        if (g.onWinter && !engine::flag::Present(core::kOff, 120)
            && engine::lobby::InMatch())
            HoldMeltRegion();

        if (frame % core::kSlowEvery)
            return;
        const bool off = engine::flag::Present(core::kOff, 120);
        const bool inMatch = engine::lobby::InMatch();
        float want = 0.0f;
        const char* why = off ? "off" : inMatch ? "" : "no match";
        if (!off && inMatch) {
            float f = 0.0f;
            if (Forced(f)) {
                want = f;
                why = core::kForce;
            } else if (WinterMap()) {
                want = core::kLevel;
                why = "winter map";
            } else {
                why = "not a winter map";
            }
        }

        // The melt-frame gate and the cap use the PRE-melt winter answer; only
        // the garment strength is scaled by the melt state (ext lines 122/135/139).
        const bool onWinter = want > 0.0f;
        g.onWinter = onWinter;
        core::StepMelt(g, nowMs, onWinter, g_allIndoor);
        want = core::Strength(want, g);

        if (onWinter && nowMs - g.capAtMs >= 2000) {
            g.capAtMs = nowMs;
            ApplyCap();
            if (LogCap(s_nlog, 3))
                TO1_LOG("[MPSNOW] accumulation cap %.2f / task-begin %.2f\n",
                        static_cast<double>(core::kCoverCap),
                        static_cast<double>(core::kTaskBegin));
        }

        // Every value, 0 included, is re-asserted every 2 s while a match runs:
        // a level load can restore the re-pointed rows to their build default 1.0
        // (full snow). Off / no-match writes 0 once and then stays quiet. The ext
        // uses its own `at` stamp here, never the melt wall-time stamp.
        const float last = g.applied;
        if (want == last && (nowMs - g.appliedAtMs < 2000 || std::strcmp(why, "no match") == 0
                             || std::strcmp(why, "off") == 0))
            return;
        uint64_t r = 0;
        ApplyTables(want, r);
        (void)r;
        if (want != last && LogCap(s_nlog, 8))
            TO1_LOG("[MPSNOW] snow strength %.2f in %d table(s) (%s)\n",
                    static_cast<double>(want), MP_SNOW_NTABLES, why);
        g.applied = want;
        g.appliedAtMs = nowMs;
    }

    void Reset() noexcept
    {
        g = core::State{};
        g_allIndoor = false;
        s_nlog = 0;
    }

#else // !T2R_MP_SNOW_BUILT

    void SetAllIndoor(bool allIndoor) noexcept { g_allIndoor = allIndoor; }

    void Tick(uint64_t nowMs, uint64_t frame) noexcept
    {
        (void)nowMs;
        (void)frame;
        // No re-pointed material tables ship here: touching them would leave
        // every garment at the build default 1.0 (full snow), not 0.20.
    }

    void Reset() noexcept { g = core::State{}; g_allIndoor = false; }

#endif // T2R_MP_SNOW_BUILT

} // namespace net::match::mp_snow
