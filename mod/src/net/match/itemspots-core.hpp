#pragma once

#include <cstddef>
#include <cstdint>
#include <cstring>

// Pure core of tools/ext/itemspots.c: deterministic rolls, fill / respawn,
// weighted candidate pick, satchel rules, spawn counts and placement lift.
namespace net::match::itemspots::core {

    inline constexpr int kIspMax = 128;
    inline constexpr int kIspMaxC = 40;
    inline constexpr int kIspFillPct = 70;
    inline constexpr uint64_t kIspRespawnMs = 60000;
    inline constexpr uint64_t kIspStartMs = 8000;
    inline constexpr uint64_t kIspStaggerMs = 60;
    inline constexpr int kIspSatchel = 90;        // roll result; not a candidate index
    inline constexpr int kIspSatPct = 12;
    inline constexpr int kIspSatParts = 100;
    inline constexpr int kIspSatMax = 6;
    inline constexpr int kMsgIspot = 0x68;
    inline constexpr int kIspTabChunk = 56;
    inline constexpr float kIspPickupUp = 0.06f;

    struct Candidate {
        const char* item = nullptr;
        float off[3] = {0, 0, 0};
        float q[4] = {0, 0, 0, 1};
        int weight = 1;
    };

    struct Spot {
        float p[3] = {0, 0, 0};
        float q[4] = {0, 0, 0, 1};
        int n = 0;
        Candidate c[kIspMaxC];
        float dy = 0.0f;
        bool shared = false;          // per-player copy; no claim/grant
        int fillPct = 0;              // 0 -> kIspFillPct
        int respawnSec = 0;           // 0 -> kIspRespawnMs
    };

    // SplitMix64 (ext isp_mix).
    [[nodiscard]] inline uint64_t Mix(uint64_t x) noexcept
    {
        x += 0x9E3779B97F4A7C15ULL;
        x = (x ^ (x >> 30)) * 0xBF58476D1CE4E5B9ULL;
        x = (x ^ (x >> 27)) * 0x94D049BB133111EBULL;
        return x ^ (x >> 31);
    }

    [[nodiscard]] inline uint64_t Rnd(uint32_t seed, int spot, int roll, int salt) noexcept
    {
        return Mix((static_cast<uint64_t>(seed) << 32)
                 ^ (static_cast<uint64_t>(spot + 1) << 16)
                 ^ (static_cast<uint64_t>(roll + 1) << 4)
                 ^ static_cast<uint64_t>(salt));
    }

    [[nodiscard]] inline int FillPct(const Spot& s) noexcept { return s.fillPct > 0 ? s.fillPct : kIspFillPct; }
    [[nodiscard]] inline uint64_t RespawnMs(const Spot& s) noexcept
    {
        return s.respawnSec > 0 ? static_cast<uint64_t>(s.respawnSec) * 1000ULL : kIspRespawnMs;
    }

    // spawn-item-pickup refuses health-small in MP.
    [[nodiscard]] inline bool KindOk(const char* item) noexcept
    {
        return !item || std::strcmp(item, "health-small") != 0;
    }

    // Dedicated satchel spot: one candidate `parts`, always filled.
    [[nodiscard]] inline bool IsSatSpot(const Spot& s) noexcept
    {
        return s.n == 1 && s.c[0].item && std::strcmp(s.c[0].item, "parts") == 0;
    }

    // Weighted pick of one candidate; -1 = empty. Deterministic (seed, spot, roll).
    [[nodiscard]] inline int Roll(const Spot& s, uint32_t seed, int spot, int roll) noexcept
    {
        if (s.n <= 0) return -1;
        uint64_t tot = 0;
        for (int k = 0; k < s.n; ++k)
            if (KindOk(s.c[k].item)) tot += static_cast<uint64_t>(s.c[k].weight > 0 ? s.c[k].weight : 1);
        if (!tot) return -1;
        uint64_t x = Rnd(seed, spot, roll, 3) % tot;
        for (int k = 0; k < s.n; ++k) {
            if (!KindOk(s.c[k].item)) continue;
            const uint64_t w = static_cast<uint64_t>(s.c[k].weight > 0 ? s.c[k].weight : 1);
            if (x < w) return k;
            x -= w;
        }
        return 0;
    }

    // Pickup count for an item (ammo box size, ingredients 2, parts 2, else 1).
    [[nodiscard]] inline uint64_t Count(const char* it) noexcept
    {
        if (!it) return 1;
        struct Row { const char* n; int c; };
        static constexpr Row kTab[] = {
            {"ammo-pistol",6},{"ammo-revolver",5},{"ammo-revolver-joel",5},
            {"ammo-rifle",4},{"ammo-rifle-vepr",5},{"ammo-rifle-mpx5",8},{"ammo-rifle-tommy",3},
            {"ammo-shotgun",4},{"ammo-shotgun-baserri",4},{"ammo-arrow",3},{"ammo-crossbow",3},
            {"alcohol",2},{"rag",2},{"canister",2},{"explosive",2},{"binding",2},{"blade",2},{"parts",2}
        };
        for (const Row& r : kTab) if (std::strcmp(r.n, it) == 0) return static_cast<uint64_t>(r.c);
        return 1;
    }

    // Surface lift. Unknown -> 6 cm. `noSatchelScale` ignores satchel scaling.
    [[nodiscard]] inline float Up(const char* item, bool noSatchelScale = false) noexcept
    {
        (void)noSatchelScale;
        if (!item) return kIspPickupUp;
        struct Flush { const char* id; };
        static constexpr const char* kFlush[] = {
            "health-kit","health-small","alcohol","rag","canister","explosive","binding","blade",
            "ammo-pistol","ammo-revolver","ammo-revolver-joel","ammo-rifle","ammo-rifle-vepr",
            "ammo-rifle-mpx5","ammo-rifle-tommy","ammo-shotgun","ammo-shotgun-baserri"
        };
        for (const char* id : kFlush) if (std::strcmp(item, id) == 0) return 0.003f;
        if (std::strcmp(item,"ammo-arrow")==0 || std::strcmp(item,"ammo-crossbow")==0) return 0.017f;
        if (std::strcmp(item,"molotov")==0) return 0.090f;
        if (std::strcmp(item,"smoke-bomb")==0) return 0.005f;
        if (std::strcmp(item,"pipe-bomb")==0) return 0.046f;
        if (std::strcmp(item,"stun-bomb")==0) return 0.046f;
        if (std::strcmp(item,"trap-mine")==0) return 0.003f;
        if (std::strcmp(item,"shiv")==0) return 0.038f;
        return kIspPickupUp;
    }

    // v' = v + 2w(u x v) + 2u x (u x v), ext isp_rotv.
    inline void RotV(const float q[4], const float v[3], float out[3]) noexcept
    {
        const float cx = q[1]*v[2]-q[2]*v[1], cy = q[2]*v[0]-q[0]*v[2], cz = q[0]*v[1]-q[1]*v[0];
        out[0] = v[0] + 2*(q[3]*cx + q[1]*cz - q[2]*cy);
        out[1] = v[1] + 2*(q[3]*cy + q[2]*cx - q[0]*cz);
        out[2] = v[2] + 2*(q[3]*cz + q[0]*cy - q[1]*cx);
    }

} // namespace net::match::itemspots::core
