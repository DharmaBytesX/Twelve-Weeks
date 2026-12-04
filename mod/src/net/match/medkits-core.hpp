#pragma once

#include <cstdint>

// Pure core of tools/ext/medkits.c.
namespace net::match::medkits::core {

    inline constexpr int kMkMax = 16;
    inline constexpr uint64_t kMkStartMs = 8000;
    inline constexpr uint64_t kMkStaggerMs = 250;
    inline constexpr int kMkMinS = 180;              // loot pass 180..240 s
    inline constexpr int kMkSpanS = 61;
    inline constexpr float kMkUp = 0.005f;           // origin at bottom; +0.5 cm
    inline constexpr uint64_t kMkSeenMs = 12000;
    inline constexpr int kMsgMedkit = 0x67;
    inline constexpr uint64_t kHealthKitSid = 0xa4311670996f650aULL;
    inline constexpr float kPickupRange = 4.0f, kPickupY = 2.5f;

    enum St { kWait = 0, kHold, kCool, kEngine };

    struct Pt { float p[3]; };
    struct TableRow { int map; const Pt* pts; int n; };

    // SplitMix64.
    [[nodiscard]] inline uint64_t Mix(uint64_t x) noexcept
    {
        x += 0x9E3779B97F4A7C15ULL;
        x = (x ^ (x >> 30)) * 0xBF58476D1CE4E5B9ULL;
        x = (x ^ (x >> 27)) * 0x94D049BB133111EBULL;
        return x ^ (x >> 31);
    }

    // hash-derived 110..240 s (now kMkMinS + span); pure of kit + cycle.
    [[nodiscard]] inline uint64_t DelayMs(int kit, int cycle) noexcept
    {
        return 1000ULL * (kMkMinS + Mix(0x4D4B4954ULL ^ (static_cast<uint64_t>(kit + 1) << 20)
                                          ^ static_cast<uint64_t>(cycle + 1)) % kMkSpanS);
    }

} // namespace net::match::medkits::core
