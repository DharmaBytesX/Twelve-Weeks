#pragma once

#include <cstdint>

// Pure core of tools/ext/overtime.c.
namespace net::match::overtime::core {

    inline constexpr float kOtStart = 2.0f;    // s on clock when overtime starts
    inline constexpr float kOtFloor = 30.0f;   // s held while overtime runs
    inline constexpr int kOtMaxS = 60;         // t2r-ot-fixed-cap.txt only
    inline constexpr uint64_t kOtEmptyMs = 5000;
    inline constexpr float kOtReleaseRemaining = 2.0f;

    enum State { kNone=0, kHolding=1, kReleased=2 };

    [[nodiscard]] inline bool ShouldStart(bool run, float duration, float remaining,
                                          bool suddenDeath, bool intMode, bool off) noexcept
    {
        return run && duration>0.0f && remaining<=kOtStart && suddenDeath && !intMode && !off;
    }

    [[nodiscard]] inline bool SuddenDeath(int ourLives, int enemyLives) noexcept { return ourLives<=0 || enemyLives<=0; }

} // namespace net::match::overtime::core
