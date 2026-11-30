#pragma once

// Pure core of the 2013 Explosive Bow / Launcher port (tools/ext/expbow2013.c).
// No engine / Windows headers: standalone C++17 testable from
// mod/tests/expbow2013_core_test.cpp.
//
// The owner supplies the game handles, frames and file switches; this header
// only decides what goes on the wire, whether a burst is fresh, and when an
// unwound arrow has landed.

#include <cmath>
#include <cstddef>
#include <cstdint>
#include <cstring>

namespace net::match::expbow2013::core {

    inline constexpr uint8_t kMsgBurst = 0x7B;
    inline constexpr const char* kCarrier = "pipe-bomb-manny";
    inline constexpr float kBaseHp = 100.0f;
    inline constexpr float kLauncherR1 = 3.25f;
    inline constexpr float kLauncherR2 = 5.0f;
    inline constexpr float kLauncherM1 = 0.55f;
    inline constexpr float kLauncherM2 = 0.30f;
    inline constexpr std::size_t kBurstLegacyLen = 12;
    inline constexpr std::size_t kBurstLen = 13;

    namespace detail {

        inline bool LittleEndian() noexcept
        {
            const uint16_t one = 1;
            return *reinterpret_cast<const uint8_t*>(&one) == 1;
        }

        inline uint32_t Swap32(uint32_t v) noexcept
        {
            return ((v & 0x000000ffu) << 24) | ((v & 0x0000ff00u) << 8)
                 | ((v & 0x00ff0000u) >> 8) | ((v & 0xff000000u) >> 24);
        }

        inline uint32_t FloatBits(float f) noexcept
        {
            uint32_t bits = 0;
            std::memcpy(&bits, &f, sizeof bits);
            return bits;
        }

        inline float FloatFromBits(uint32_t bits) noexcept
        {
            float f = 0.0f;
            std::memcpy(&f, &bits, sizeof f);
            return f;
        }

        inline void StoreLe32(uint8_t* out, uint32_t v) noexcept
        {
            const uint32_t x = LittleEndian() ? v : Swap32(v);
            std::memcpy(out, &x, sizeof x);
        }

        inline uint32_t LoadLe32(const uint8_t* in) noexcept
        {
            uint32_t x = 0;
            std::memcpy(&x, in, sizeof x);
            return LittleEndian() ? x : Swap32(x);
        }

    }   // namespace detail

    // ---- MSG_EXPBOW_BURST wire: [f32 pos 3][u8 launcher?] ----------------------------------
    struct Burst {
        float pos[3] = {};
        bool launcher = false;
    };

    inline void EncodeBurst(const Burst& burst, uint8_t out[kBurstLen]) noexcept
    {
        for (int i = 0; i < 3; ++i)
            detail::StoreLe32(out + static_cast<std::size_t>(i) * 4,
                              detail::FloatBits(burst.pos[i]));
        out[12] = burst.launcher ? 1 : 0;
    }

    // The pre-Launcher message had no flag byte; old senders read as Explosive Bow.
    inline void EncodeBurstLegacy(const Burst& burst, uint8_t out[kBurstLegacyLen]) noexcept
    {
        for (int i = 0; i < 3; ++i)
            detail::StoreLe32(out + static_cast<std::size_t>(i) * 4,
                              detail::FloatBits(burst.pos[i]));
    }

    inline bool DecodeBurst(const uint8_t* in, std::size_t len, Burst& out) noexcept
    {
        if (!in || len < kBurstLegacyLen)
            return false;
        float p[3] = {};
        for (int i = 0; i < 3; ++i)
            p[i] = detail::FloatFromBits(detail::LoadLe32(in + static_cast<std::size_t>(i) * 4));
        if (!std::isfinite(p[0] + p[1] + p[2]))
            return false;
        for (int i = 0; i < 3; ++i)
            if (std::fabs(p[i]) >= 1.0e6f)
                return false;
        out.pos[0] = p[0];
        out.pos[1] = p[1];
        out.pos[2] = p[2];
        out.launcher = len >= kBurstLen && in[12] == 1;
        return true;
    }

    // ---- peer-message rate / duplicate filter ---------------------------------------------
    inline constexpr uint64_t kRateMs = 400;
    inline constexpr uint64_t kDuplicateMs = 600;
    inline constexpr float kDuplicateDist = 0.5f;

    struct BurstFilter {
        uint64_t last_ms = 0;
        float at[3] = {};
        bool have = false;
    };

    enum class BurstVerdict : uint8_t { kAccept, kTooSoon, kDuplicate };

    // Pure decision: the too-soon check comes first, exactly as in expbow_recv.
    inline BurstVerdict Judge(const BurstFilter& filter, uint64_t now,
                              const float pos[3]) noexcept
    {
        const uint64_t age = now - filter.last_ms;   // same unsigned wrap as the runtime
        if (filter.last_ms && age < kRateMs)
            return BurstVerdict::kTooSoon;
        if (filter.last_ms && filter.have && age < kDuplicateMs) {
            const float d = std::fabs(filter.at[0] - pos[0])
                          + std::fabs(filter.at[1] - pos[1])
                          + std::fabs(filter.at[2] - pos[2]);
            if (d < kDuplicateDist)
                return BurstVerdict::kDuplicate;
        }
        return BurstVerdict::kAccept;
    }

    inline void Accept(BurstFilter& filter, uint64_t now, const float pos[3]) noexcept
    {
        filter.last_ms = now;
        std::memcpy(filter.at, pos, sizeof filter.at);
        filter.have = true;
    }

    // The stateful form used by the receiver: an accepted burst becomes the next
    // reference point. A const filter gets the decision only.
    inline BurstVerdict Judge(BurstFilter& filter, uint64_t now, const float pos[3]) noexcept
    {
        const BurstVerdict v = Judge(static_cast<const BurstFilter&>(filter), now, pos);
        if (v == BurstVerdict::kAccept)
            Accept(filter, now, pos);
        return v;
    }

    inline float DamageBase(float hp, bool currentHpRule) noexcept
    {
        return currentHpRule ? hp : kBaseHp;
    }

    // ---- own arrow detonation tracker -----------------------------------------------------
    inline constexpr float kArmDistSq = 9.0f;       // 3 m from the shooter, squared
    inline constexpr float kStillDistSq = 0.0004f;  // 0.02 m of movement, squared
    inline constexpr float kMinSpeed = 0.3f;
    inline constexpr float kSpeedDropRatio = 0.2f;
    inline constexpr uint64_t kGoneFrames = 4;
    inline constexpr uint64_t kDropFrames = 480;    // 8 s at 60 fps
    inline constexpr float kDetYOffset = 0.35f;

    struct ArrowTracker {
        uint64_t a = 0;
        uint64_t seen_f = 0;
        uint64_t born_f = 0;
        uint64_t loc_f = 0;
        float p[3] = {};
        float from[3] = {};
        float vmax = 0.0f;
        int still = 0;
        bool have = false;
        bool armed = false;
    };

    // One call per frame per tracked arrow. posOrNull == nullptr means the arrow
    // was not updated that frame: the timer still runs, but seen_f does not move.
    // shooterNow is the shooter's locator today (falling back to the spawn point).
    // Returns true only when an armed arrow has landed and should detonate.
    inline bool Update(ArrowTracker& tr, uint64_t frame, uint64_t handle,
                       const float* posOrNull, const float* shooterNow) noexcept
    {
        if (!handle) {
            tr = ArrowTracker{};
            return false;
        }
        if (tr.a != handle) {
            tr = ArrowTracker{};
            tr.a = handle;
            tr.born_f = frame;
            tr.seen_f = frame;
            if (shooterNow)
                std::memcpy(tr.from, shooterNow, sizeof tr.from);
        }

        if (posOrNull) {
            tr.seen_f = frame;
            const float dx = posOrNull[0] - tr.p[0];
            const float dy = posOrNull[1] - tr.p[1];
            const float dz = posOrNull[2] - tr.p[2];
            const float d2 = dx * dx + dy * dy + dz * dz;
            const float* o = shooterNow ? shooterNow : tr.from;
            const float fx = posOrNull[0] - o[0];
            const float fy = posOrNull[1] - o[1];
            const float fz = posOrNull[2] - o[2];

            if (!tr.armed && fx * fx + fy * fy + fz * fz > kArmDistSq) {
                tr.armed = true;
                tr.still = 0;
            }
            if (tr.have && d2 < kStillDistSq)
                ++tr.still;
            else
                tr.still = 0;

            if (tr.have && frame > tr.loc_f) {
                const float v = std::sqrt(d2) / static_cast<float>(frame - tr.loc_f);
                if (tr.armed) {
                    if (v > tr.vmax)
                        tr.vmax = v;
                    else if (tr.vmax > kMinSpeed && v < tr.vmax * kSpeedDropRatio
                             && tr.still < 3)
                        tr.still = 3;
                }
            }

            std::memcpy(tr.p, posOrNull, sizeof tr.p);
            tr.have = true;
            tr.loc_f = frame;
        }

        const bool gone = frame - tr.seen_f > kGoneFrames;
        if (tr.armed && tr.have && (tr.still >= 3 || gone)) {
            tr.a = 0;
            return true;
        }
        if (gone || frame - tr.born_f > kDropFrames) {
            tr.a = 0;
            return false;
        }
        return false;
    }

    inline float DetY(float y) noexcept
    {
        return y + kDetYOffset;
    }

}   // namespace net::match::expbow2013::core
