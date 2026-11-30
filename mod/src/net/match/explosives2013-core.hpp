#pragma once

// Pure core of the 2013 explosives port (tools/ext/explosives2013.c).
// No engine / Windows headers: standalone C++17 testable from
// mod/tests/explosives2013_core_test.cpp.
//
// The owner keeps the explode queue, ray jobs, clocks, skill scaling, sidecar
// checks and hit delivery. What lives here is the arithmetic the ext code
// applies to a burst: ring table, probe / origin geometry, lag rewind, band,
// ratio, damage, piece absorption, fire windows and the result wire bytes.

#include <cmath>
#include <cstddef>
#include <cstdint>

namespace net::match::explosives2013::core {

    inline constexpr uint8_t kMsgBlastRes = 0x93;

    enum Kind : uint8_t {
        kNone = 0,
        kNail = 1,
        kMolo = 2,
        kStun = 3,
        kPBomb = 4,
        kLaunch = 5
    };

    inline constexpr int kProbes = 6;
    inline constexpr int kOrigins = 5;
    inline constexpr float kMinRatio = 0.25f;
    inline constexpr float kKillArmourDmg = 200.0f;
    inline constexpr float kFireDps = 20.0f;
    inline constexpr float kFireReach = 4.5f;
    inline constexpr float kFireCore = 3.0f;
    inline constexpr float kFireHot = 2.0f;
    inline constexpr float kFireDy = 1.5f;
    inline constexpr float kFireDyUp = 3.0f;
    inline constexpr uint64_t kFireHotMs = 7000;
    inline constexpr bool kHelmetAbsorbs = true;

    // ---- rings ----------------------------------------------------------------------------
    struct Ring {
        float kill, r1, r2, r3, m1, m2;
    };

    // EX13_RING: [0] / [3] are unused; [5] is the group-getter's ring. The
    // explosive bow arrow of a Launcher owner uses kLauncherRing instead.
    inline constexpr Ring kRings[6] = {
        { 0.0f, 0.0f, 0.0f, 0.0f, 0.0f,  0.0f  },
        { 2.0f, 3.5f, 5.0f, 5.0f, 0.6f,  0.25f },
        { 1.6f, 3.0f, 4.5f, 4.5f, 0.5f,  0.25f },
        { 0.0f, 0.0f, 0.0f, 0.0f, 0.0f,  0.0f  },
        { 3.0f, 4.5f, 6.0f, 6.0f, 0.6f,  0.2f  },
        { 0.0f, 2.5f, 6.0f, 8.0f, 1.2f,  0.55f }
    };

    // `*gren-launcher-explosion-factions*` PLAYER ring (explosions.bin 0x1120).
    inline constexpr Ring kLauncherRing = { 0.0f, 3.25f, 5.0f, 5.0f, 0.55f, 0.30f };

    inline const Ring& RingFor(int kind, bool launcher) noexcept
    {
        if (launcher)
            return kLauncherRing;
        return kind > kNone && kind <= kLaunch ? kRings[kind] : kRings[kNone];
    }

    enum Band : uint8_t { kOut = 0, kFlinch = 1, kOuter = 2, kInner = 3, kKill = 4 };

    inline int BandFor(float d, const Ring& ring, float scale) noexcept
    {
        if (d < ring.kill * scale)  return kKill;
        if (d <= ring.r1 * scale)   return kInner;
        if (d <= ring.r2 * scale)   return kOuter;
        if (d <= ring.r3 * scale)   return kFlinch;
        return kOut;
    }

    inline float RatioFor(int reached, int band) noexcept
    {
        float ratio = static_cast<float>(reached) / static_cast<float>(kProbes);
        if (band == kKill) {                 // kill: reached / (0.5 * probes)
            ratio *= 2.0f;
            if (ratio > 1.0f)
                ratio = 1.0f;
        }
        return ratio;
    }

    // currentHpBase is the target's current hp; the owner supplies launcherBase
    // (expbow DamageBase) for a Launcher arrow. Everything but a kill floors.
    inline float DamageFor(int band, const Ring& ring, float hp, bool launcher,
                           float ratio, float currentHpBase,
                           float launcherBase) noexcept
    {
        if (band != kKill && band != kInner && band != kOuter)
            return 0.0f;
        const float base = launcher ? launcherBase : currentHpBase;
        const float dmg = band == kKill ? hp
                        : (band == kInner ? ring.m1 : ring.m2) * base * ratio;
        const float floored = std::floor(dmg);
        return floored >= 1.0f ? floored : 0.0f;
    }

    // ---- distance / lag --------------------------------------------------------------------
    struct Point {
        float x = 0.0f, y = 0.0f, z = 0.0f;
    };

    inline float Dist3(const Point& a, const Point& b) noexcept
    {
        const float dx = a.x - b.x, dy = a.y - b.y, dz = a.z - b.z;
        return std::sqrt(dx * dx + dy * dy + dz * dz);
    }

    // The ext rewinds only x / z: the victim's y is the current one. The blast
    // is judged at whichever is closer, now or where the thrower saw us.
    inline float DistanceWithLag(const Point& burst, const Point& p,
                                 const Point& shift) noexcept
    {
        const float now = Dist3(burst, p);
        const Point then{ p.x + shift.x, p.y, p.z + shift.z };
        const float past = Dist3(burst, then);
        return past < now ? past : now;
    }

    // ---- armour: every piece within 5 m soaks nearest first --------------------------------
    inline float ArmourAbsorb(float dmg, float burstY, float feetY,
                              float helm, float vest,
                              float& newHelm, float& newVest,
                              float& absorbed) noexcept
    {
        newHelm = helm;
        newVest = vest;
        absorbed = 0.0f;
        if (!(dmg > 0.0f))
            return dmg;

        const bool helmFirst = kHelmetAbsorbs && burstY > feetY + 1.45f;
        float pool[2] = { helm, vest };
        const int order[2] = { helmFirst ? 0 : 1, helmFirst ? 1 : 0 };
        float rest = dmg;
        for (int k = 0; k < 2; k++) {
            float& v = pool[order[k]];
            const float soak = v > 0.0f ? (v < rest ? v : rest) : 0.0f;
            v -= soak;
            rest -= soak;
        }
        for (int i = 0; i < 2; i++)
            if (pool[i] < 0.01f)
                pool[i] = 0.0f;
        newHelm = pool[0];
        newVest = pool[1];
        absorbed = dmg - rest;
        return rest;
    }

    // ---- MSG_BLASTRES: [u8 kind][u8 reached][u8 band][u8 dmg][u8 absorbed] ------------------
    struct BlastResult {
        int   kind = kNone;
        int   reached = 0;
        int   band = kOut;
        float damage = 0.0f;
        float absorbed = 0.0f;
    };

    inline uint8_t ClampByte(float v) noexcept
    {
        if (!(v > 0.0f))
            return 0;
        return v > 255.0f ? 255 : static_cast<uint8_t>(v);
    }

    inline uint8_t ClampByte(int v) noexcept
    {
        if (v < 0)
            return 0;
        return v > 255 ? 255 : static_cast<uint8_t>(v);
    }

    inline void EncodeResult(const BlastResult& r, uint8_t out[5]) noexcept
    {
        out[0] = ClampByte(r.kind);
        out[1] = ClampByte(r.reached);
        out[2] = ClampByte(r.band);
        out[3] = ClampByte(r.damage);
        out[4] = ClampByte(r.absorbed);
    }

    inline bool DecodeResult(const uint8_t* data, std::size_t len,
                             BlastResult& out) noexcept
    {
        if (!data || len < 5)
            return false;
        out.kind = data[0];
        out.reached = data[1];
        out.band = data[2];
        out.damage = static_cast<float>(data[3]);
        out.absorbed = static_cast<float>(data[4]);
        return true;
    }

    inline const char* RingName(int band) noexcept
    {
        static const char* const names[5] = {
            "out of reach", "flinch", "outer ring", "inner ring", "KILL BAND"
        };
        return band >= kOut && band <= kKill ? names[band] : "?";
    }

    // ---- probe geometry: head / chest / pelvis / thighs / foot ------------------------------
    inline constexpr float kProbeH[kProbes] = { 1.60f, 1.25f, 0.95f, 0.60f, 0.60f, 0.15f };
    inline constexpr float kProbeSide[kProbes] = { 0.0f, 0.0f, 0.0f, 0.2f, -0.2f, 0.0f };

    inline Point ProbePoint(const Point& feet, const Point& burst,
                            int i, float stanceScale) noexcept
    {
        const int k = i >= 0 && i < kProbes ? i : 0;
        const float dx = burst.x - feet.x;
        const float dz = burst.z - feet.z;
        float hx = -dz, hz = dx;
        float hl = std::sqrt(hx * hx + hz * hz);
        if (hl < 0.001f) {                   // straight above / below: pick +x
            hx = 1.0f;
            hz = 0.0f;
            hl = 1.0f;
        }
        hx /= hl;
        hz /= hl;
        return Point{ feet.x + hx * kProbeSide[k], feet.y + kProbeH[k] * stanceScale,
                      feet.z + hz * kProbeSide[k] };
    }

    // O0 / O1 clear the floor under a ground burst, O2 leans 0.25 m toward the
    // victim; a molotov bursts ON the wall it hit, so its last two origins sit
    // 0.35 m to either side of the burst-body line. Other kinds copy O0.
    inline void OriginPoints(const Point& burst, const Point& body, int kind,
                             Point out[kOrigins]) noexcept
    {
        const Point base{ burst.x, burst.y + 0.5f, burst.z };
        out[0] = base;
        out[1] = Point{ burst.x, burst.y + 0.8f, burst.z };
        const float dx = burst.x - body.x, dz = burst.z - body.z;
        float tl = std::sqrt(dx * dx + dz * dz);
        if (tl < 0.001f)
            tl = 1.0f;
        const float tx = -dx / tl * 0.25f, tz = -dz / tl * 0.25f;
        out[2] = Point{ burst.x + tx, burst.y + 1.0f, burst.z + tz };
        out[3] = base;
        out[4] = base;
        if (kind == kMolo) {
            float px = -tz, pz = tx;
            const float pl = std::sqrt(px * px + pz * pz);
            if (pl > 0.0001f) {
                px = px / pl * 0.35f;
                pz = pz / pl * 0.35f;
            }
            out[3] = Point{ burst.x + px, burst.y + 0.8f, burst.z + pz };
            out[4] = Point{ burst.x - px, burst.y + 0.8f, burst.z - pz };
        }
    }

    // ---- fire windows ----------------------------------------------------------------------
    struct FireField {
        uint64_t ms = 0;                     // burst timestamp (or its age, see HotCore)
        int      slot = -1;
        float    at[3] = { 0.0f, 0.0f, 0.0f };
    };

    inline bool FireReach(const FireField& f, const Point& feet,
                          float scale) noexcept
    {
        const float dx = f.at[0] - feet.x, dz = f.at[2] - feet.z;
        const float dy = f.at[1] - feet.y;
        const float h2 = dx * dx + dz * dz;
        const float reach = kFireReach * scale;
        return h2 <= reach * reach && dy >= -kFireDy && dy <= kFireDyUp;
    }

    inline bool HotCoreGeometry(const FireField& f, const Point& feet,
                                float scale) noexcept
    {
        const float dx = f.at[0] - feet.x, dz = f.at[2] - feet.z;
        const float dy = f.at[1] - feet.y;
        const float h2 = dx * dx + dz * dz;
        const float hot = kFireHot * scale;
        return h2 < hot * hot && dy > -1.0f && dy < 1.0f;
    }

    // 4-argument form: ms is an absolute timestamp, nowMs the current clock.
    inline bool HotCore(const FireField& f, const Point& feet, float scale,
                        uint64_t nowMs) noexcept
    {
        const uint64_t age = nowMs > f.ms ? nowMs - f.ms : 0;
        return HotCoreGeometry(f, feet, scale) && age < kFireHotMs;
    }

    // Clock-free form: ms is the field's age in ms (the ext gates at 7 s).
    inline bool HotCore(const FireField& f, const Point& feet,
                        float scale) noexcept
    {
        return HotCoreGeometry(f, feet, scale) && f.ms < kFireHotMs;
    }

    // gap > 1 s means a NEW burn: the owner resets the gap before calling.
    inline float FireTick(float gap) noexcept
    {
        if (!(gap > 0.0f))
            return 0.0f;
        return kFireDps * (gap > 0.5f ? 0.5f : gap);
    }

    // ---- sidecars (owner opens them) --------------------------------------------------------
    inline constexpr const char* kOldMolotov = "t2r-old-molotov.txt";
    inline constexpr const char* kNo2013 = "t2r-no-molotov-2013.txt";
    inline constexpr const char* kNoFireHot = "t2r-no-fire-hot.txt";
    inline constexpr const char* kNailKills = "t2r-nail-kills.txt";
    inline constexpr const char* kOff = "t2r-2013-explosives-off.txt";
    inline constexpr const char* kDevBlastTest = "t2r-blasttest.txt";

}   // namespace net::match::explosives2013::core
