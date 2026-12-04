#pragma once

// Pure rules of tools/ext/interrogation_hud.c: the intel bar segments, the
// unlock-stage pips, the marker progress ring, the hold prompt bar, and the
// distance text. No engine, network, widget or clock of its own.
// Tests: mod/tests/interrogation_hud_core_test.cpp.

#include <cstdint>
#include <cstdio>
#include <cmath>

namespace net::interrogation_hud::core {

    // ext constants.
    constexpr int kSegs   = 5;   // intel bar segments (one per interrogation, capped at need)
    constexpr int kPips   = 3;   // unlock stage pips
    constexpr int kRn     = 24;  // round progress widget segments
    constexpr int kRp     = 24;  // fill pieces per marker arc
    constexpr int kRing   = 3 * kRp; // 3 arcs of kRp pieces
    constexpr float kMkCX = 120.0f; // marker circle centre inside box
    constexpr float kMkCY = 105.0f;

    // The intel bar: one segment per interrogation, capped at `need`.
    inline int SegmentCount(int p, int need) noexcept
    {
        if (need <= 0) need = 5;
        return p >= need ? kSegs : (p * kSegs + need - 1) / need;
    }

    // The unlock-stage pips: stages done, capped at kPips.
    inline int PipCount(int st) noexcept
    {
        if (st < 0) return 0;
        return st > kPips ? kPips : st;
    }

    // Marker progress ring: `frac` (0..1) over the whole safe = 3 arcs of kRp
    // pieces. Returns the number of fully-lit pieces and, when a piece is
    // partially filled, its index and alpha. All outputs are optional (null ok).
    // A finished stage stays solid (its checkpoint); the piece being filled gets
    // the fractional alpha so the fill is continuous at any frame rate.
    struct RingFill {
        int   full  = 0;   // fully lit pieces (0..kRing)
        int   lead  = -1;  // the partially filled piece index (-1 = none)
        float alpha = 1.0f;// the lead piece's alpha (0..1)
    };

    inline RingFill RingPieces(float frac) noexcept
    {
        RingFill r;
        if (frac < 0.0f) frac = 0.0f;
        if (frac > 1.0f) frac = 1.0f;
        const float total = frac * static_cast<float>(kRing);
        const int full = static_cast<int>(total);
        float part = total - static_cast<float>(full);
        r.full = full > kRing ? kRing : (full < 0 ? 0 : full);
        if (r.full < kRing && part > 0.0f) {
            if (part < 0.03f) part = 0.0f; // snap tiny slivers off
            if (part > 0.0f) {
                r.lead = r.full;
                r.alpha = part;
            }
        }
        return r;
    }

    // Hold prompt progress bar fraction: stages done + the stage in progress
    // (live percent 0..100), over 3 stages. Clamped to [0, 1].
    inline float ProgressFrac(int stagesDone, float livePercent) noexcept
    {
        float tgt = (static_cast<float>(stagesDone) +
                     (livePercent < 0.0f ? 0.0f : livePercent > 100.0f ? 100.0f : livePercent) / 100.0f) / 3.0f;
        if (tgt < 0.0f) tgt = 0.0f;
        if (tgt > 1.0f) tgt = 1.0f;
        return tgt;
    }

    // The distance text written to a marker: "42 m", or empty when unknown.
    inline void DistanceText(char* out, size_t n, int distM) noexcept
    {
        if (!out || n == 0) return;
        out[0] = 0;
        if (distM < 0) return;
        std::snprintf(out, n, "%d m", distM);
    }

} // namespace net::interrogation_hud::core
