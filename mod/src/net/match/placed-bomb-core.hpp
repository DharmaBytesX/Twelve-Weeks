#pragma once

#include <cstdint>

// Pure core of tools/ext/placedbomb2013.c.
namespace net::match::placed_bomb::core {

    // capacity / arming / blast
    inline constexpr int kMax = 12;                  // PB_MAX
    inline constexpr int kCapOwner = 3;              // PB_CAP_OWNER
    inline constexpr int kMsgMine = 0x62;            // MSG_MINE
    inline constexpr float kArmS = 1.0f;             // PB_ARM_S
    inline constexpr float kRadius = 3.0f;           // PB_RADIUS
    inline constexpr float kFuseS = 1.25f;           // PB_FUSE_S
    inline constexpr float kRestH = 0.045f;          // PB_REST_H
    inline constexpr float kAhead = 0.46f;           // PB_AHEAD
    inline constexpr float kRight = 0.085f;          // PB_RIGHT
    inline constexpr uint64_t kPipeSid = 0xcf576d288d014eacULL;
    inline constexpr uint64_t kTrapSid = 0x15e921059eff70c9ULL;
    inline constexpr float kFloorBelow = 1.5f;
    inline constexpr float kFloorAbove = 1.8f;
    inline constexpr float kListenR = 8.0f;
    inline constexpr float kFadeM = 2.0f;
    inline constexpr float kMarkS = 10.0f;

    // Bomb Expert trigger-to-blast x1 / x1 / x0.9 / x0.7.
    inline constexpr float kFuseMul[4] = { 1.0f, 1.0f, 0.9f, 0.7f };
    // Explosion Expert blast radius x1 / x1.2 / x1.4.
    inline constexpr float kRadiusMul[3] = { 1.0f, 1.2f, 1.4f };

    [[nodiscard]] inline float FuseS(int bombExpert) noexcept
    {
        return kFuseS * kFuseMul[bombExpert & 3];
    }

    [[nodiscard]] inline float Radius(int explosionExpert) noexcept
    {
        int lv = explosionExpert;
        if (lv < 0) lv = 0;
        if (lv > 2) lv = 2;
        return kRadius * kRadiusMul[lv];
    }

    // 3-D squared-distance check, no LOS.
    [[nodiscard]] inline bool Near(const float pos[3], const float p[3], float r) noexcept
    {
        const float dx = pos[0] - p[0];
        const float dy = pos[1] - p[1];
        const float dz = pos[2] - p[2];
        return dx * dx + dy * dy + dz * dz < r * r;
    }

    // MSG_MINE ops.
    enum MineOp {
        kPlace = 1,
        kTrigger = 2,
        kRemove = 3,
        kShot = 4,
        kMarked = 5,
        kPlantStart = 6
    };

} // namespace net::match::placed_bomb::core
