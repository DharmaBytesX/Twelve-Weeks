#pragma once

// Pure core of the map container loot layer (tools/ext/containers.c).
// No engine / Windows headers: standalone C++17 testable from mod/tests/containers_core_test.cpp.
//
// Rolls and delays are pure functions of (match seed, container, roll number) so every
// client agrees without per-roll traffic. The seed is host-authoritative; only "taken"
// is replicated. The owner handles time, trust, spawning and entity lifetime.

#include <cmath>
#include <cstddef>
#include <cstdint>
#include <cstring>

namespace net::match::containers::core {

    inline constexpr uint8_t kMsgCLOOT = 0x66;
    inline constexpr int kCL_MAX = 16;                 // containers per map (13 is the most: Downtown)
    inline constexpr int kCL_START_MS = 8000;          // after the match goes live
    inline constexpr int kCL_MIN_S = 120;              // re-roll delay, 120..150 s
    inline constexpr int kCL_SPAN_S = 31;
    inline constexpr int kFailMax = 3;                 // ext: c->fails >= 3 stops rolling

    enum Op : uint8_t { kAskSeed = 0, kSeed = 1, kTaken = 2 };

    // ---- loot table -----------------------------------------------------------------------
    // Weights sum to 100. Counts are 2013 box sizes (an ingredient = 4 units; ammo = the
    // small pickup); gear rarity rises from shiv to pipe bomb. Index 0 is the empty roll.
    struct Loot {
        const char* item;
        uint8_t     count;
        uint8_t     weight;
    };

    inline constexpr int kEmptyLoot = 0;
    inline constexpr Loot kLoot[] = {
        { nullptr,           0, 28 },                                             // empty
        { "alcohol",         4,  4 }, { "rag",             4,  4 },
        { "canister",        4,  3 }, { "explosive",       4,  3 },
        { "binding",         4,  3 }, { "blade",           4,  3 },
        { "ammo-pistol",     3,  5 }, { "ammo-revolver",   2,  2 },
        { "ammo-rifle-vepr", 3,  3 }, { "ammo-shotgun",    2,  3 },
        { "ammo-rifle",      2,  3 }, { "ammo-shotgun-baserri", 2, 2 },
        { "shiv",            1,  9 }, { "smoke-bomb",      1,  8 },
        { "molotov",         1,  7 }, { "health-kit",      1,  6 },
        { "pipe-bomb",       1,  4 },
    };
    inline constexpr int kLootN = 18;
    static_assert(sizeof(kLoot) / sizeof(kLoot[0]) == static_cast<std::size_t>(kLootN),
                  "kLoot table size");

    inline const Loot& LootAt(int index) noexcept
    {
        return kLoot[index >= 0 && index < kLootN ? index : kEmptyLoot];
    }

    // ---- deterministic rolls --------------------------------------------------------------
    inline uint64_t Mix(uint64_t x) noexcept            // splitmix64 finaliser (cl_mix)
    {
        x += 0x9E3779B97F4A7C15ULL;
        x = (x ^ (x >> 30)) * 0xBF58476D1CE4E5B9ULL;
        x = (x ^ (x >> 27)) * 0x94D049BB133111EBULL;
        return x ^ (x >> 31);
    }

    inline uint64_t RollSeed(uint32_t seed, int ci, int n, int salt) noexcept
    {
        return Mix((static_cast<uint64_t>(seed) << 32)
                   ^ (static_cast<uint64_t>(ci + 1) << 16)
                   ^ (static_cast<uint64_t>(n + 1) << 4)
                   ^ static_cast<uint64_t>(salt));
    }

    inline int LootIndex(uint32_t seed, int ci, int n) noexcept
    {
        int total = 0;
        for (int i = 0; i < kLootN; ++i)
            total += kLoot[i].weight;
        int r = static_cast<int>(RollSeed(seed, ci, n, 1) % static_cast<uint64_t>(total));
        for (int i = 0; i < kLootN; ++i) {
            if (r < kLoot[i].weight)
                return i;
            r -= kLoot[i].weight;
        }
        return kEmptyLoot;
    }

    inline uint64_t DelayMs(uint32_t seed, int ci, int n) noexcept
    {
        return 1000ULL * (static_cast<uint64_t>(kCL_MIN_S)
                          + RollSeed(seed, ci, n, 2) % static_cast<uint64_t>(kCL_SPAN_S));
    }

    inline bool EmptyRoll(uint32_t seed, int ci, int n) noexcept
    {
        return LootIndex(seed, ci, n) == kEmptyLoot;
    }

    // ---- wire -----------------------------------------------------------------------------
    // ask  = [u8 op]                     len 1
    // seed = [u8 op][u32 LE seed]        len 5   (seed 0 decodes, the owner ignores it)
    // taken= [u8 op][u8 ci][u8 roll]     len 3
    inline constexpr std::size_t kAskLen = 1;
    inline constexpr std::size_t kSeedLen = 5;
    inline constexpr std::size_t kTakenLen = 3;

#pragma pack(push, 1)
    struct Wire {
        Op       op;
        uint32_t seed;
        uint8_t  ci, roll;
    };
#pragma pack(pop)
    static_assert(sizeof(Wire) == 7, "Wire layout");
    static_assert(offsetof(Wire, op) == 0, "Wire op offset");
    static_assert(offsetof(Wire, seed) == 1, "Wire seed offset");
    static_assert(offsetof(Wire, ci) == 5, "Wire ci offset");
    static_assert(offsetof(Wire, roll) == 6, "Wire roll offset");

    inline void EncodeAsk(uint8_t* out) noexcept
    {
        out[0] = static_cast<uint8_t>(kAskSeed);
    }

    inline void EncodeSeed(uint32_t seed, uint8_t* out) noexcept
    {
        out[0] = static_cast<uint8_t>(kSeed);
        out[1] = static_cast<uint8_t>(seed);
        out[2] = static_cast<uint8_t>(seed >> 8);
        out[3] = static_cast<uint8_t>(seed >> 16);
        out[4] = static_cast<uint8_t>(seed >> 24);
    }

    inline void EncodeTaken(uint8_t ci, uint8_t roll, uint8_t* out) noexcept
    {
        out[0] = static_cast<uint8_t>(kTaken);
        out[1] = ci;
        out[2] = roll;
    }

    inline void EncodeAsk(const Wire&, uint8_t* out) noexcept { EncodeAsk(out); }
    inline void EncodeSeed(const Wire& w, uint8_t* out) noexcept { EncodeSeed(w.seed, out); }
    inline void EncodeTaken(const Wire& w, uint8_t* out) noexcept { EncodeTaken(w.ci, w.roll, out); }

    inline bool Decode(const uint8_t* data, std::size_t len, Wire& out) noexcept
    {
        if (!data || len < kAskLen)
            return false;
        Wire w{};
        w.op = static_cast<Op>(data[0]);
        if (w.op == kAskSeed) {
            // no payload
        } else if (w.op == kSeed) {
            if (len < kSeedLen)
                return false;
            w.seed = static_cast<uint32_t>(data[1])
                   | (static_cast<uint32_t>(data[2]) << 8)
                   | (static_cast<uint32_t>(data[3]) << 16)
                   | (static_cast<uint32_t>(data[4]) << 24);
        } else if (w.op == kTaken) {
            if (len < kTakenLen)
                return false;
            w.ci = data[1];
            w.roll = data[2];
        } else {
            return false;                              // unknown op
        }
        out = w;
        return true;
    }

    // ---- container state ------------------------------------------------------------------
    enum St : uint8_t { kWait = 0, kHold = 1, kCool = 2 };

    struct ContainerState {
        St       st = kWait;
        int      rolls = 0;
        int      taken = -1;                           // highest roll reported taken
        uint64_t due = 0, spawned_ms = 0;
        uint8_t  fails = 0;
    };

    inline void NoteTaken(ContainerState& c, int roll, uint64_t now,
                          uint32_t seed, int ci) noexcept
    {
        if (roll > c.taken)
            c.taken = roll;
        c.st = kCool;                                  // the owner kills its local pickup
        c.due = now + DelayMs(seed, ci, roll);
    }

    inline bool CoolElapsed(const ContainerState& c, uint64_t now) noexcept
    {
        return c.st == kCool && now >= c.due;          // owner promotes cool -> wait
    }

    inline bool RollReady(const ContainerState& c, uint64_t now) noexcept
    {
        return c.st == kWait && now >= c.due && c.fails < kFailMax;
    }

    inline bool ShouldSkipTakenRoll(const ContainerState& c, int roll) noexcept
    {
        return c.taken >= roll;
    }

    // ---- sidecars -------------------------------------------------------------------------
    inline constexpr const char* kOptIn = "t2r-container-loot.txt";
    inline constexpr const char* kNoHeight = "t2r-no-container-height.txt";
    inline constexpr const char* kNoFollow = "t2r-no-container-follow.txt";

    // ---- follow the opening drawer / door -------------------------------------------------
    inline void QuatRotate(const float q[4], const float v[3], float out[3]) noexcept
    {
        const float tx = 2.0f * (q[1] * v[2] - q[2] * v[1]);
        const float ty = 2.0f * (q[2] * v[0] - q[0] * v[2]);
        const float tz = 2.0f * (q[0] * v[1] - q[1] * v[0]);
        out[0] = v[0] + q[3] * tx + (q[1] * tz - q[2] * ty);
        out[1] = v[1] + q[3] * ty + (q[2] * tx - q[0] * tz);
        out[2] = v[2] + q[3] * tz + (q[0] * ty - q[1] * tx);
    }

    // pos' = J + q * q0^-1 * (p0 - J0); returns how far that moves the pickup (m).
    inline float FollowTarget(const float j0[8], const float j[8],
                              const float p0[3], float out[3]) noexcept
    {
        const float inv0[4] = { -j0[4], -j0[5], -j0[6], j0[7] };
        const float rel[3] = { p0[0] - j0[0], p0[1] - j0[1], p0[2] - j0[2] };
        float loc[3], w[3];
        QuatRotate(inv0, rel, loc);
        QuatRotate(j + 4, loc, w);
        out[0] = j[0] + w[0];
        out[1] = j[1] + w[1];
        out[2] = j[2] + w[2];
        const float dx = out[0] - p0[0];
        const float dy = out[1] - p0[1];
        const float dz = out[2] - p0[2];
        return std::sqrt(dx * dx + dy * dy + dz * dz);
    }

}   // namespace net::match::containers::core
