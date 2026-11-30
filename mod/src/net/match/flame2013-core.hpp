#pragma once

// Pure core of the 2013 flamethrower port (tools/ext/flame2013.c).
// No engine / Windows headers: standalone C++17 testable from
// mod/tests/flame2013_core_test.cpp.
//
// The owner owns the hooks, clocks, sidecar files, puppet state, ray jobs and
// damage delivery. This header holds only the config bounds, cone geometry,
// peer timing, the two wire packets and the npc-fire guard.

#include <cmath>
#include <cstddef>
#include <cstdint>
#include <cstring>

namespace net::match::flame2013::core {

    inline constexpr uint8_t kMsgFlame = 0x90;
    inline constexpr int kStartClip = 30;

    // g_fl_* in the ext; 75 / 0.1 s killed far too fast, so the live defaults
    // are the tuned ones (t2r-flame.txt can override all five).
    inline constexpr float kDmg = 20.0f;
    inline constexpr float kTick = 0.25f;
    inline constexpr float kRange = 6.5f;
    inline constexpr float kR0 = 0.30f;
    inline constexpr float kSpread = 0.14f;

    inline constexpr int kPeerExpireT60 = 48;      // ~0.8 s at 60 Hz
    inline constexpr int kSendKeepAliveT60 = 15;   // ~0.25 s at 60 Hz
    inline constexpr std::size_t kHitPacketLen = 22;
    inline constexpr const char* kAmmo = "ammo-flamethrower";

    inline constexpr const char* kNoFlame = "t2r-no-flame.txt";
    inline constexpr const char* kNoFx = "t2r-no-flame-fx.txt";
    inline constexpr const char* kConfig = "t2r-flame.txt";
    inline constexpr const char* kNpcFire = "t2r-flame-npc-fire.txt";

    // FNV-1a 64, the same hash as the mod's SID() / the ext's fnv64().
    constexpr uint64_t Fnv1a64(const char* s) noexcept
    {
        uint64_t h = 0xcbf29ce484222325ULL;
        if (s)
            while (*s)
                h = (h ^ static_cast<unsigned char>(*s++)) * 0x100000001b3ULL;
        return h;
    }

    inline constexpr uint64_t kAmmoSid = Fnv1a64(kAmmo);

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

        inline uint64_t Swap64(uint64_t v) noexcept
        {
            return ((v & 0x00000000000000ffULL) << 56)
                 | ((v & 0x000000000000ff00ULL) << 40)
                 | ((v & 0x0000000000ff0000ULL) << 24)
                 | ((v & 0x00000000ff000000ULL) << 8)
                 | ((v & 0x000000ff00000000ULL) >> 8)
                 | ((v & 0x0000ff0000000000ULL) >> 24)
                 | ((v & 0x00ff000000000000ULL) >> 40)
                 | ((v & 0xff00000000000000ULL) >> 56);
        }

        inline void StoreLe32(uint8_t* out, uint32_t v) noexcept
        {
            const uint32_t x = LittleEndian() ? v : Swap32(v);
            std::memcpy(out, &x, sizeof x);
        }

        inline void StoreLe64(uint8_t* out, uint64_t v) noexcept
        {
            const uint64_t x = LittleEndian() ? v : Swap64(v);
            std::memcpy(out, &x, sizeof x);
        }

        inline uint32_t LoadLe32(const uint8_t* in) noexcept
        {
            uint32_t x = 0;
            std::memcpy(&x, in, sizeof x);
            return LittleEndian() ? x : Swap32(x);
        }

        inline uint64_t LoadLe64(const uint8_t* in) noexcept
        {
            uint64_t x = 0;
            std::memcpy(&x, in, sizeof x);
            return LittleEndian() ? x : Swap64(x);
        }

    }   // namespace detail

    // ---- config (owner parses t2r-flame.txt) -----------------------------------------------
    inline bool ValidConfig(float dmg, float tick, float range,
                            float r0, float spread) noexcept
    {
        return dmg > 0.0f && dmg < 1000.0f
            && tick >= 0.02f && tick < 2.0f
            && range > 0.5f && range < 40.0f
            && r0 >= 0.0f && r0 < 5.0f
            && spread >= 0.0f && spread < 2.0f;
    }

    struct Config {
        float dmg = kDmg;
        float tick = kTick;
        float range = kRange;
        float r0 = kR0;
        float spread = kSpread;

        bool ApplyValues(float d, float t, float r, float a, float s) noexcept
        {
            if (!ValidConfig(d, t, r, a, s))
                return false;
            dmg = d;
            tick = t;
            range = r;
            r0 = a;
            spread = s;
            return true;
        }

        bool ApplyValues(const float v[5]) noexcept
        {
            return v && ApplyValues(v[0], v[1], v[2], v[3], v[4]);
        }
    };

    inline bool ApplyValues(Config& cfg, float d, float t, float r,
                            float a, float s) noexcept
    {
        return cfg.ApplyValues(d, t, r, a, s);
    }

    // ---- MSG_FLAME: [u8 on/off] -------------------------------------------------------------
    inline void Encode(int on, uint8_t out[1]) noexcept
    {
        out[0] = on != 0 ? 1 : 0;
    }

    inline bool Decode(const uint8_t* data, std::size_t len, bool& on) noexcept
    {
        if (!data || len < 1)
            return false;
        on = data[0] != 0;
        return true;
    }

    // ---- cone: muzzle + 0.6 m along the aim, lateral radius r0 + spread * along ------------
    struct ConeSample {
        float along = 0.0f;
        float lat = 0.0f;
        float limit = 0.0f;
        bool  inside = false;
    };

    inline ConeSample ConeProbe(const float probe[3], const float origin[3],
                                const float dir[3], const Config& cfg) noexcept
    {
        ConeSample s;
        if (!probe || !origin || !dir)
            return s;
        const float vx = probe[0] - origin[0];
        const float vy = probe[1] - origin[1];
        const float vz = probe[2] - origin[2];
        s.along = vx * dir[0] + vy * dir[1] + vz * dir[2];
        const float px = vx - s.along * dir[0];
        const float py = vy - s.along * dir[1];
        const float pz = vz - s.along * dir[2];
        s.lat = std::sqrt(px * px + py * py + pz * pz);
        s.limit = cfg.r0 + cfg.spread * s.along;
        s.inside = s.along >= 0.0f && s.along <= cfg.range && s.lat <= s.limit;
        return s;
    }

    // Nearest lat / limit wins, not nearest along: the ext picks the sample
    // deepest inside the cone. Standing: 0.35 / 0.95 / 1.5 m; downed: 0.25 m.
    inline bool ConeHit(const float bodyFeet[3], const float origin[3],
                        const float dir[3], const Config& cfg, bool downed,
                        float& along, float& lat) noexcept
    {
        if (!bodyFeet)
            return false;
        static constexpr float kStand[3] = { 0.35f, 0.95f, 1.5f };
        static constexpr float kLie[1] = { 0.25f };
        const float* heights = downed ? kLie : kStand;
        const int n = downed ? 1 : 3;
        float best = 1.0e9f;
        bool found = false;
        for (int k = 0; k < n; k++) {
            const float probe[3] = { bodyFeet[0], bodyFeet[1] + heights[k], bodyFeet[2] };
            const ConeSample s = ConeProbe(probe, origin, dir, cfg);
            if (!s.inside)
                continue;
            const float kk = s.limit > 0.0f ? s.lat / s.limit : 0.0f;
            if (kk < best) {
                best = kk;
                found = true;
                along = s.along;
                lat = s.lat;
            }
        }
        return found;
    }

    // ---- peer state ------------------------------------------------------------------------
    struct Peer {
        uint64_t t60 = 0;
        bool     on = false;
    };

    inline void Note(Peer& peer, uint64_t t60, bool on) noexcept
    {
        peer.on = on;
        peer.t60 = t60 ? t60 : 1;             // ext: g_t60 ? g_t60 : 1
    }

    inline bool Active(const Peer& peer, uint64_t t60) noexcept
    {
        if (!peer.on || !peer.t60 || t60 < peer.t60)
            return false;
        return t60 - peer.t60 <= static_cast<uint64_t>(kPeerExpireT60);
    }

    inline bool KeepAliveDue(uint64_t t60, uint64_t lastSendT60) noexcept
    {
        return t60 >= lastSendT60
            && t60 - lastSendT60 >= static_cast<uint64_t>(kSendKeepAliveT60);
    }

    // ---- hit packet: [u64 weapon][u64 ammo-flamethrower][f32 dmg][u8 0][u8 0] --------------
    inline void BuildHitPacket(uint64_t weaponSid, float damage,
                               uint8_t out[kHitPacketLen]) noexcept
    {
        detail::StoreLe64(out, weaponSid);
        detail::StoreLe64(out + 8, kAmmoSid);
        uint32_t bits = 0;
        std::memcpy(&bits, &damage, sizeof bits);
        detail::StoreLe32(out + 16, bits);
        out[20] = 0;
        out[21] = 0;
    }

    inline bool DecodeHitPacket(const uint8_t* in, std::size_t len,
                                uint64_t& weaponSid, float& damage) noexcept
    {
        if (!in || len < kHitPacketLen)
            return false;
        uint32_t bits = detail::LoadLe32(in + 16);
        std::memcpy(&damage, &bits, sizeof damage);
        if (!std::isfinite(damage))
            return false;
        weaponSid = detail::LoadLe64(in);
        return detail::LoadLe64(in + 8) == kAmmoSid;
    }

    // The engine's npc-fire-weapon replay on a flamethrower / Launcher puppet
    // crashes (non-NPC owner); swallow it unless the crash-test sidecar opts in.
    inline bool NpcFireGuard(bool isFlameGunOrLauncher, bool optIn) noexcept
    {
        return isFlameGunOrLauncher && !optIn;
    }

}   // namespace net::match::flame2013::core
