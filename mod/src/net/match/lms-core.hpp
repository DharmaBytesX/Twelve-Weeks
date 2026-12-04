#pragma once

#include <cstdint>

// Pure core of tools/ext/lms.c (2013 Last One Standing / Sudden Death).
namespace net::match::lms::core {

    enum State { kNone = 0, kHunt, k1V1, kLast, kLow8, kSuddenDeath };

    inline constexpr uint64_t kStableMs = 400;       // counts must stay 0.4 s
    inline constexpr uint64_t k1V1Ms = 1500;
    inline constexpr uint64_t kLastMs = 5000;
    inline constexpr uint64_t kAwardMs = 10000;
    inline constexpr uint64_t kHighlightMs = 5000;
    inline constexpr uint64_t kCycleMs = 31000;      // 3 in / 5 on / 3 out / 20 off
    inline constexpr uint64_t kFadeMs = 3000, kOnMs = 8000, kOffStartMs = 11000;
    inline constexpr int kAwardPartsSupply = 500;    // +parts; Interrogation 200
    inline constexpr int kAwardPartsInterrogation = 200;

    [[nodiscard]] inline int Count(int pool, int alive) noexcept { return pool <= 0 ? alive : pool + alive; }

    [[nodiscard]] inline int TeamDiff(int ourCount, int enemyCount) noexcept { return ourCount - enemyCount; }

    // ours - theirs for Interrogation (g_int.p) or Supply Raid pools+alive.
    [[nodiscard]] inline int TeamDiff(int ourPool, int ourAlive, int enPool, int enAlive) noexcept
    {
        return Count(ourPool, ourAlive) - Count(enPool, enAlive);
    }

    // FGC team adjustment (supplybox evaluate-group-choice).
    [[nodiscard]] inline int FgcAdjust(int diff) noexcept
    {
        if (diff >= 5) return 2;
        if (diff >= 3) return 1;
        if (diff <= -5) return -2;
        if (diff <= -3) return -1;
        return 0;
    }

    // late-join step (2013 team-performance-items): minutes gone -1, +2/4/6.
    [[nodiscard]] inline int LateFgc(int teamAdjust, int lateAdjust) noexcept
    {
        if (lateAdjust == -4) return teamAdjust - 4;
        if (lateAdjust < 0 && teamAdjust > lateAdjust) return lateAdjust;
        return teamAdjust;
    }

    [[nodiscard]] inline int LateAdjust(float elapsedSecs, int diff) noexcept
    {
        int late = 0;
        if (elapsedSecs >= 480.0f) late = -4;
        else if (elapsedSecs >= 360.0f) late = -3;
        else if (elapsedSecs >= 240.0f) late = -2;
        else if (elapsedSecs >= 120.0f) late = -1;
        if (diff >= 1 && diff <= 3 && late == 0) { /* caller adds +2*d to parts, not fgc */ }
        return late;
    }

    [[nodiscard]] inline int LateParts(float elapsedSecs, int diff) noexcept
    {
        // round half away from zero like builtin_roundf
        const float v = elapsedSecs / 60.0f - 1.0f;
        int pts = v >= 0.0f ? static_cast<int>(v + 0.5f) : static_cast<int>(v - 0.5f);
        if (diff >= 1 && diff <= 3) pts += 2 * diff;
        return pts;
    }

    // Enemy highlight alpha 0..1, 31 s cycle.
    [[nodiscard]] inline float HlAlpha(uint64_t t0, uint64_t now, bool inMatch) noexcept
    {
        if (!t0 || !inMatch || now < t0) return 0.0f;
        const uint64_t t = (now - t0) % kCycleMs;
        if (t < kFadeMs) return static_cast<float>(t) / static_cast<float>(kFadeMs);
        if (t < kOnMs) return 1.0f;
        if (t < kOffStartMs) return 1.0f - static_cast<float>(t - kOnMs) / static_cast<float>(kFadeMs);
        return 0.0f;
    }

} // namespace net::match::lms::core
