#pragma once

// Pure core of the flashlight toggle / aim-sync / puppet-light port (tools/ext/flashlight.c).
// No engine / Windows headers: standalone C++17 testable from mod/tests/flashlight_core_test.cpp.

#include <cmath>
#include <cstddef>
#include <cstdint>
#include <cstdlib>
#include <cstring>

namespace net::match::flashlight::core {

    inline constexpr uint8_t kMsgFlash = 0xAB;
    inline constexpr uint64_t kAimMs = 80;
    inline constexpr uint64_t kAimStaleMs = 1000;
    inline constexpr uint64_t kVerdictMs = 300;
    inline constexpr uint64_t kHbMs = 1500;
    inline constexpr uint64_t kStaleMs = 6000;
    inline constexpr float kRange = 120.0f;
    inline constexpr unsigned kMaxPup = 4;
    inline constexpr uint64_t kWinmmRva = 0x32b73;   // base + 0x180032b73

    inline constexpr uint8_t kWinmmOrig[2] = { 0xFF, 0xD6 };
    inline constexpr uint8_t kWinmmPatch[2] = { 0x66, 0x90 };

    inline constexpr const char* kOn = "t2r-flashlight-on.txt";
    inline constexpr const char* kPuppets = "t2r-flashlight-puppets.txt";
    inline constexpr const char* kKeyT = "t2r-flashlight-key-t.txt";
    inline constexpr const char* kNoDefPatch = "t2r-flashlight-nodefpatch.txt";
    inline constexpr const char* kNoFogFix = "t2r-no-fls-fogfix.txt";
    inline constexpr const char* kFogMult = "t2r-fls-fogmult.txt";
    inline constexpr const char* kSrcNear = "t2r-fls-src-near.txt";
    inline constexpr const char* kPoolNoSrc = "t2r-fls-pool-nosrc.txt";
    inline constexpr const char* kOwnAim = "t2r-fls-own-aim.txt";
    inline constexpr const char* kNoLShadow = "t2r-no-lshadow.txt";

    // ---- wire ----------------------------------------------------------------------------
    // [u8 bit0 on][i16 yaw x10000 LE][i16 pitch x10000 LE], legacy len 1.
    struct Wire {
        bool on = false;
        int16_t yaw = 0;
        int16_t pitch = 0;
        bool haveAim = false;
    };

    inline void Encode(const Wire& w, uint8_t out[5]) noexcept
    {
        out[0] = w.on ? 1u : 0u;
        std::memcpy(out + 1, &w.yaw, 2);
        std::memcpy(out + 3, &w.pitch, 2);
    }

    inline void EncodeLegacy(bool on, uint8_t out[1]) noexcept
    {
        out[0] = on ? 1u : 0u;
    }

    inline bool Decode(const uint8_t* data, std::size_t len, Wire& out) noexcept
    {
        if (!data || len < 1)
            return false;
        Wire w{};
        w.on = (data[0] & 1u) != 0;
        if (len >= 5) {
            int16_t y = 0, p = 0;
            std::memcpy(&y, data + 1, 2);
            std::memcpy(&p, data + 3, 2);
            const float ph = static_cast<float>(p) * 0.0001f;
            if (!(ph > -1.6f && ph < 1.6f))
                return false;
            // reject the exact 1.6 rad boundary despite float scaling artifacts
            if (p <= -16000 || p >= 16000)
                return false;
            w.yaw = y;
            w.pitch = p;
            w.haveAim = true;
        }
        out = w;
        return true;
    }

    inline bool Direction(const Wire& w, float out[3]) noexcept
    {
        if (!w.haveAim)
            return false;
        const float yw = static_cast<float>(w.yaw) * 0.0001f;
        const float ph = static_cast<float>(w.pitch) * 0.0001f;
        const float cp = std::cos(ph);
        out[0] = std::sin(yw) * cp;
        out[1] = std::sin(ph);
        out[2] = std::cos(yw) * cp;
        return true;
    }

    // ---- toggle verdict ------------------------------------------------------------------
    struct Verdict {
        uint64_t hold_ms = 0;
        bool fired = false;
        uint32_t mark_ok0 = 0;
        uint32_t mark_fail0 = 0;
        uint32_t nomark0 = 0;
        uint64_t tgt0 = 0;
        bool bomb = false;
    };

    inline void Press(Verdict& v, uint64_t now, uint32_t markOk, uint32_t markFail,
                      uint32_t nomark, uint64_t target, bool bombPress) noexcept
    {
        v.hold_ms = now;
        v.fired = false;
        v.mark_ok0 = markOk;
        v.mark_fail0 = markFail;
        v.nomark0 = nomark;
        v.tgt0 = target;
        v.bomb = bombPress;
    }

    enum class VerdictResult { kNone, kNoToggle, kToggle };

    inline VerdictResult Decide(Verdict& v, uint64_t now, bool pinged, uint32_t markOk,
                                uint32_t markFail, uint32_t nomark) noexcept
    {
        if (!v.hold_ms || v.fired)
            return VerdictResult::kNone;
        const uint64_t age = now - v.hold_ms;
        const bool marked = markOk != v.mark_ok0 || pinged || v.bomb;
        bool nomarkHit = nomark != v.nomark0 || markFail != v.mark_fail0;
        if (!marked && v.tgt0 == 0 && age >= 40)
            nomarkHit = true;
        if (marked) {
            v.fired = true;
            v.hold_ms = 0;
            return VerdictResult::kNoToggle;
        }
        if (nomarkHit || age >= kVerdictMs) {
            v.fired = true;
            v.hold_ms = 0;
            return VerdictResult::kToggle;
        }
        return VerdictResult::kNone;
    }

    // ---- remote state --------------------------------------------------------------------
    struct Remote {
        bool on = false;
        bool have = false;
        uint64_t ts = 0;
        uint64_t aim_ts = 0;
        float dir[3] = {};
        float sm[3] = {};
    };

    inline void Note(Remote& r, uint64_t now, bool on, const float* dirOrNull) noexcept
    {
        r.on = on;
        r.ts = now;
        if (on && dirOrNull) {
            r.dir[0] = dirOrNull[0];
            r.dir[1] = dirOrNull[1];
            r.dir[2] = dirOrNull[2];
            if (!r.have) {
                r.sm[0] = r.dir[0];
                r.sm[1] = r.dir[1];
                r.sm[2] = r.dir[2];
            }
            r.have = true;
            r.aim_ts = now;
        } else if (!on) {
            r.have = false;
        }
    }

    inline bool Fresh(const Remote& r, uint64_t now) noexcept
    {
        return r.on && now - r.ts <= kStaleMs;
    }

    inline bool AimFresh(const Remote& r, uint64_t now) noexcept
    {
        return r.have && now - r.aim_ts <= kAimStaleMs;
    }

    inline bool Smooth(Remote& r) noexcept
    {
        r.sm[0] += (r.dir[0] - r.sm[0]) * 0.25f;
        r.sm[1] += (r.dir[1] - r.sm[1]) * 0.25f;
        r.sm[2] += (r.dir[2] - r.sm[2]) * 0.25f;
        const float m = std::sqrt(r.sm[0] * r.sm[0] + r.sm[1] * r.sm[1] + r.sm[2] * r.sm[2]);
        if (m > 0.0f) {
            r.sm[0] /= m;
            r.sm[1] /= m;
            r.sm[2] /= m;
        }
        return m > 0.2f;
    }

    // ---- puppet / fog / source / pool ----------------------------------------------------
    inline bool PuppetWant(const Remote& r, uint64_t now, float distance, bool downed) noexcept
    {
        return Fresh(r, now) && !downed && distance <= kRange;
    }

    struct FogConfig {
        float mult = 0.05f;
    };

    inline bool ParseFogMult(const char* text, FogConfig& out) noexcept
    {
        if (!text)
            return false;
        char* end = nullptr;
        const float v = std::strtof(text, &end);
        if (end == text)
            return false;
        while (*end == ' ' || *end == '\t' || *end == '\r' || *end == '\n')
            ++end;
        if (*end != '\0')
            return false;
        if (!(v >= 0.0f && v <= 1.0f))
            return false;
        out.mult = v;
        return true;
    }

    inline float FogGlobal(bool playerKeyReadable) noexcept
    {
        return playerKeyReadable ? 1.0f : 0.35f;
    }

    struct SourceCal {
        float want = 0.12f;
        float cur = 0.12f;
        uint64_t last_ms = 0;
    };

    inline float UpdateSource(SourceCal& s, uint64_t now, float hitT, float rayLen = 0.85f) noexcept
    {
        const float fmax = 0.70f;
        float w = fmax;
        if (hitT >= 0.0f && hitT < 0.999f)
            w = hitT * rayLen - 0.15f;
        if (w < 0.12f) w = 0.12f;
        if (w > fmax) w = fmax;
        s.want = w;

        float dt = 0.0f;
        if (s.last_ms && now > s.last_ms)
            dt = static_cast<float>(now - s.last_ms) * 0.001f;
        if (dt > 0.2f) dt = 0.2f;
        s.last_ms = now;

        if (s.cur <= 0.0f || s.want < s.cur)
            s.cur = s.want;
        else {
            s.cur += 2.0f * dt;
            if (s.cur > s.want)
                s.cur = s.want;
        }
        return s.cur;
    }

    inline bool PoolPrologueOk(const uint8_t* bytes) noexcept
    {
        static const uint8_t pro[8] = { 0x48, 0x89, 0x5c, 0x24, 0x08, 0x48, 0x8b, 0xda };
        if (!bytes)
            return false;
        return std::memcmp(bytes, pro, 8) == 0;
    }

}   // namespace net::match::flashlight::core
