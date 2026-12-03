#pragma once

// Pure rules of tools/ext/intwarp.c: the slowed-hold playback-rate function for
// the fist-interrogation pair, the clip-ms <-> real-ms mapping table, and the
// total extra ms the warp adds. No engine, audio, network or clock of its own.
// Tests: mod/tests/intwarp_core_test.cpp.

#include <cstdint>
#include <cmath>

namespace net::intwarp::core {

    // ext constants.
    constexpr int    kN       = 7000;   // table entries (1 per clip ms)
    constexpr double kHoldC   = 1500.0; // settled-mount hold centre (clip ms)
    constexpr double kHoldL   = 300.0;  // hold length (clip ms)
    constexpr double kHoldE   = 120.0;  // hold smoothstep in/out (clip ms)
    constexpr double kHoldR   = 0.20;   // hold rate
    constexpr double kRamp    = 250.0;  // section ease in/out (clip ms)
    constexpr double kELow    = 2.0;    // energy low threshold
    constexpr double kEHigh   = 3.6;    // energy high threshold
    constexpr double kEStat   = 1.6;    // "almost still" energy threshold
    constexpr double kMMov    = 0.72;   // moving floor rate
    constexpr double kMStat   = 0.60;   // almost-still floor rate

    // The two slowed sections [from, to, lowest rate] and the per-100-ms-frame
    // motion energy of fist-interrogate-enter-left (attacker + victim halves,
    // 3-tap smoothed, frame i centred at 100 i + 50 ms).
    inline constexpr double kSec[2][3] = {
        {350.0, 1650.0, 0.20},
        {2400.0, 4250.0, 0.60},
    };
    inline constexpr float kEnergy[] = {
        1.285f, 1.818f, 2.774f, 3.089f, 2.889f, 2.744f, 2.65f, 2.424f, 2.22f, 2.277f,
        2.302f, 2.325f, 2.676f, 2.805f, 2.533f, 2.33f, 2.025f, 1.821f, 1.845f, 2.191f,
        2.877f, 2.754f, 1.86f, 1.445f, 1.382f, 1.255f, 1.317f, 1.418f, 1.336f, 1.203f,
        1.053f, 0.906f, 0.848f, 0.815f, 0.745f, 0.705f, 0.827f, 1.56f, 2.375f, 2.332f,
        1.873f, 1.565f, 1.582f, 1.611f, 1.426f, 1.348f, 1.607f, 2.257f, 2.929f, 2.922f,
    };
    inline constexpr int kEnergyCount = static_cast<int>(sizeof(kEnergy) / sizeof(kEnergy[0]));

    // Smoothstep.
    inline double Smoothstep(double u) noexcept
    {
        if (u <= 0.0) return 0.0;
        if (u >= 1.0) return 1.0;
        return u * u * (3.0 - 2.0 * u);
    }

    // Motion energy at clip ms `c`.
    inline double Energy(double c) noexcept
    {
        const double f = (c - 50.0) / 100.0;
        if (f <= 0.0) return static_cast<double>(kEnergy[0]);
        if (f >= static_cast<double>(kEnergyCount - 1))
            return static_cast<double>(kEnergy[kEnergyCount - 1]);
        const int i = static_cast<int>(f);
        return static_cast<double>(kEnergy[i]) +
            (static_cast<double>(kEnergy[i + 1]) - static_cast<double>(kEnergy[i])) * (f - i);
    }

    // The playback rate at clip ms `c`.
    inline double RateClip(double c) noexcept
    {
        double r = 1.0;
        for (int k = 0; k < 2; ++k) {
            const double a = kSec[k][0], b = kSec[k][1];
            if (c <= a || c >= b) continue;
            const double w  = Smoothstep((c - a) / kRamp);
            const double w2 = Smoothstep((b - c) / kRamp);
            const double ww = w2 < w ? w2 : w;
            const double e = Energy(c);
            const double m = kMMov - (kMMov - kMStat) * Smoothstep((kEStat - e) / 0.6);
            const double rr = m + (1.0 - m) * Smoothstep((e - kELow) / (kEHigh - kELow));
            r = 1.0 - (1.0 - rr) * ww;
        }
        const double h0 = kHoldC - kHoldL * 0.5;
        if (c > h0 && c < h0 + kHoldL) {
            const double w  = Smoothstep((c - h0) / kHoldE);
            const double w2 = Smoothstep((h0 + kHoldL - c) / kHoldE);
            const double ww = w2 < w ? w2 : w;
            const double rh = 1.0 - (1.0 - kHoldR) * ww;
            if (rh < r) r = rh;
        }
        return r;
    }

    // Build (lazily) the real-ms table: tab[i] = real ms at clip ms i.
    // Thread-unsafe by design (built once at boot, read-only after).
    inline const double* Table() noexcept
    {
        static double tab[kN + 1];
        static bool   ok = false;
        if (!ok) {
            tab[0] = 0.0;
            for (int i = 1; i <= kN; ++i)
                tab[i] = tab[i - 1] + 1.0 / RateClip(static_cast<double>(i) - 0.5);
            ok = true;
        }
        return tab;
    }

    // Clip ms -> real ms of the move.
    inline double RealMs(double c) noexcept
    {
        const double* tab = Table();
        if (c <= 0.0) return c;
        if (c >= static_cast<double>(kN))
            return tab[kN] + (c - static_cast<double>(kN));
        const int i = static_cast<int>(c);
        const double f = c - static_cast<double>(i);
        return tab[i] + (tab[i + 1] - tab[i]) * f;
    }

    // Real ms of the move -> clip ms (binary search over the table).
    inline double ClipMs(double r) noexcept
    {
        const double* tab = Table();
        if (r <= 0.0) return r;
        if (r >= tab[kN]) return static_cast<double>(kN) + (r - tab[kN]);
        int lo = 0, hi = kN;
        while (hi - lo > 1) {
            const int mid = (lo + hi) / 2;
            if (tab[mid] <= r) lo = mid; else hi = mid;
        }
        return static_cast<double>(lo) +
            (r - tab[lo]) / (tab[lo + 1] - tab[lo]);
    }

    // ms of move time lost to the slow-down by real ms `realMs` of the move.
    inline double ExtraAt(double realMs) noexcept
    {
        return realMs - ClipMs(realMs);
    }

    // Playback rate at real ms `r` (finite difference over a 6 ms window).
    inline float RateReal(double r) noexcept
    {
        const double d = ClipMs(r + 6.0) - ClipMs(r);
        return d > 0.05 ? static_cast<float>(d / 6.0) : 1.0f;
    }

    // Total ms the whole warp adds (everything after the last section is shifted
    // by this amount).
    inline double ExtraTotal() noexcept
    {
        const double* tab = Table();
        return tab[kN] - static_cast<double>(kN);
    }

} // namespace net::intwarp::core
