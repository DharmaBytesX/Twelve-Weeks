#pragma once

// Pure rules for net/match/feel.cpp, transcribed from tools/ext/feel.c (and the
// MSG_HITREACT wire in tools/ext/t2r-ext.c). No engine header, Windows, clock,
// file IO, logging, hooks or global state lives here: the native owner supplies
// locators, frames, particle spawns, scripts, slots and sidecars.
// Tests: mod/tests/feel_core_test.cpp.
//
// The ext opcode is 0x73 (MSG_HITREACT). It is NOT added to net-protocol.hpp
// here; the native owner pins kMsgHitReact locally and sends the 2-byte body
// with SendEventRaw(0x73, ..., kBroadcastSlot).

#include <cmath>
#include <cstddef>
#include <cstdint>

namespace net::match::feel::core {

    constexpr uint64_t kFnvOffset = 0xCBF29CE484222325ULL;
    constexpr uint64_t kFnvPrime = 0x100000001B3ULL;

    constexpr uint64_t Hash(const char* s) noexcept
    {
        uint64_t h = kFnvOffset;
        if (s)
            while (*s)
                h = kFnvPrime * (h ^ static_cast<unsigned char>(*s++));
        return h;
    }

    // ---- blood FX config (ext BFX_KEY / BFX_DEF / blood_fx_parse) --------------
    enum FxKind : int { kFxPool = 0, kFxTrail = 1, kFxDrips = 2, kFxKinds = 3 };
    inline constexpr int kFxMax = 8;                     // ext BLOOD_FX_MAX
    inline constexpr int kFxNameCap = 40;                // ext g_bfx_nm[][40]
    inline constexpr const char* const kFxKey[kFxKinds] = { "pool", "trail", "drips" };
    inline constexpr const char* const kFxDefault[kFxKinds] = {
        "blood-pool-01 blood-pool-02 blood-pool-03 blood-pool-04 "
        "blood-pool-05 blood-pool-06 blood-pool-07 blood-pool-08",
        "blood-splatter-trail", "blood-drips"
    };

    struct FxSet {
        uint64_t id[kFxMax]{};
        char     name[kFxMax][kFxNameCap]{};
        int      n = 0;
    };

    struct FxConfig {
        FxSet set[kFxKinds];
    };

    namespace detail {
        constexpr bool Space(char c) noexcept
        {
            return c == ' ' || c == '\t' || c == '\r' || c == '\n';
        }

        inline void Copy(char dst[kFxNameCap], const char* s, std::size_t n) noexcept
        {
            std::size_t i = 0;
            for (; i < n && i + 1 < static_cast<std::size_t>(kFxNameCap); ++i)
                dst[i] = s[i];
            dst[i] = 0;
        }
    }

    // A whitespace-separated effect list. "-" means "none" (it is skipped),
    // at most 8 ids are kept, and each token is hashed with fnv64.
    inline FxSet ParseFxSet(const char* text) noexcept
    {
        FxSet out;
        if (!text) return out;
        const char* p = text;
        while (*p && out.n < kFxMax) {
            while (*p && detail::Space(*p)) ++p;
            const char* start = p;
            while (*p && !detail::Space(*p)) ++p;
            if (p == start) break;
            const std::size_t len = static_cast<std::size_t>(p - start);
            if (!(len == 1 && start[0] == '-')) {
                uint64_t h = kFnvOffset;
                for (std::size_t i = 0; i < len; ++i)
                    h = kFnvPrime * (h ^ static_cast<unsigned char>(start[i]));
                out.id[out.n] = h;
                detail::Copy(out.name[out.n], start, len);
                ++out.n;
            }
        }
        return out;
    }

    // One "pool|trail|drips <list>" line. The key must start the line and be
    // followed by whitespace (the ext's strncmp + separator test); later
    // matches in the same line are ignored.
    inline bool ParseFxLine(const char* line, FxConfig& cfg) noexcept
    {
        if (!line) return false;
        for (int k = 0; k < kFxKinds; ++k) {
            const char* key = kFxKey[k];
            std::size_t n = 0;
            while (key[n]) ++n;
            std::size_t i = 0;
            for (; i < n; ++i)
                if (line[i] != key[i]) break;
            if (i == n && detail::Space(line[n])) {
                cfg.set[k] = ParseFxSet(line + n + 1);
                return true;
            }
        }
        return false;
    }

    inline void InitDefaultFx(FxConfig& cfg) noexcept
    {
        for (int k = 0; k < kFxKinds; ++k)
            cfg.set[k] = ParseFxSet(kFxDefault[k]);
    }

    // ext: (g_frame * 2654435761u >> 7) % n; pool variants are 0-based ids.
    // n == 0 has no variant (the owner never spawns an empty set).
    inline unsigned PoolVariant(uint64_t frame, unsigned variants) noexcept
    {
        return variants ? static_cast<unsigned>(((frame * 2654435761ULL) >> 7) % variants) : 0u;
    }

    // ext secs_frames(): frame time clamped to 5..50 ms, rounded to nearest.
    inline uint64_t SecsToFrames(float seconds, float frameMs) noexcept
    {
        if (!std::isfinite(seconds) || !(seconds > 0.0f)) return 0;
        if (!std::isfinite(frameMs)) return 0;
        const float ms = frameMs < 5.0f ? 5.0f : frameMs > 50.0f ? 50.0f : frameMs;
        return static_cast<uint64_t>(seconds * 1000.0f / ms + 0.5f);
    }

    // Unsigned frame arithmetic. A future stamp is never due.
    inline bool DueAfterFrames(uint64_t frame, uint64_t since, uint64_t gap) noexcept
    {
        if (frame < since) return false;
        return frame - since >= gap;
    }

    // ---- blood bodies (ext BLOOD_* / blood_body / blood_spawn) ----------------
    inline constexpr float kBloodGapSec = 0.17f;
    inline constexpr float kBloodRangeM = 45.0f;
    inline constexpr float kBloodTrailStartSec = 0.75f;
    inline constexpr float kBloodTrailPeriodSec = 0.45f;
    inline constexpr uint64_t kBloodTrailMax = 16;
    inline constexpr uint64_t kBloodPoolMax = 2;
    inline constexpr float kBloodPoolStillSec = 1.2f;
    inline constexpr float kBloodPoolSepM = 2.5f;
    inline constexpr float kBloodDeadPoolSec = 1.25f;
    inline constexpr float kBloodTeleportSpeed = 8.0f;   // m/s: a net snap is not motion
    inline constexpr float kBloodSpeedEma = 0.12f;
    inline constexpr float kBloodCrawlGate = 0.35f;      // EMA speed that counts as crawling

    enum BodyState : uint8_t { kUp = 0, kDowned = 1, kDying = 2, kDead = 3 };
    enum BloodAction : uint8_t { kActNone = 0, kActTrail = 1, kActPool = 2, kActDeadPool = 3 };

    struct BloodBody {
        uint8_t  state = kUp;
        float    px = 0.0f, pz = 0.0f;
        bool     posValid = false;
        float    speed = 0.0f;
        uint64_t stillSince = 0, lastTrail = 0, downAt = 0, deadAt = 0;
        uint64_t trails = 0, pools = 0, deadPool = 0;
        float    poolX = 0.0f, poolZ = 0.0f;
        bool     poolValid = false;
    };

    // Global rate limit: the ext spawns nothing within BLOOD_GAP frames, but
    // always allows the first spawn (g_blood_last == 0).
    inline bool BloodSpawnDue(uint64_t frame, uint64_t lastSpawn, float frameMs) noexcept
    {
        if (!frame || (lastSpawn && frame < lastSpawn)) return false;
        if (!lastSpawn) return true;
        return DueAfterFrames(frame, lastSpawn, SecsToFrames(kBloodGapSec, frameMs));
    }

    // Speed EMA in m/s, with the ext's teleport cutoff. A body whose previous
    // position was invalid keeps its old speed (no velocity from a snap).
    inline float StepSpeed(float speed, bool posValid, float px, float pz,
                           float x, float z, float frameMs) noexcept
    {
        if (!posValid || !(frameMs > 0.0f)) return speed;
        const float dx = x - px, dz = z - pz;
        float v = std::sqrt(dx * dx + dz * dz) * 1000.0f / frameMs;
        if (!std::isfinite(v) || v > kBloodTeleportSpeed) v = 0.0f;
        return speed + (v - speed) * kBloodSpeedEma;
    }

    inline bool PoolSpotDue(bool valid, float x, float z, float poolX,
                            float poolZ) noexcept
    {
        if (!valid) return true;
        const float dx = x - poolX, dz = z - poolZ;
        return dx * dx + dz * dz > kBloodPoolSepM * kBloodPoolSepM;
    }

    // Trail cadence after a down: 0.75 s start, one per 0.45 s, cap 16.
    inline bool TrailDue(const BloodBody& b, uint64_t frame, float frameMs) noexcept
    {
        if (b.trails >= kBloodTrailMax) return false;
        return DueAfterFrames(frame, b.lastTrail, SecsToFrames(kBloodTrailPeriodSec, frameMs))
            && DueAfterFrames(frame, b.downAt, SecsToFrames(kBloodTrailStartSec, frameMs));
    }

    // Advance one body's state / motion and return the effect it wants. The
    // owner checks the range, locators and the global gap, then spawns and
    // calls CommitBloodAction(). A dying body does nothing; a dead body gets
    // exactly one settled pool; a crawling body gets trails; a body that lay
    // still for 1.2 s grows a pool (at most two, 2.5 m apart).
    inline BloodAction StepBloodBody(BloodBody& b, uint8_t state, float x, float z,
                                     uint64_t frame, float frameMs) noexcept
    {
        const uint64_t now = frame ? frame : 1;
        if (state != b.state) {
            if (state == kDowned && b.state == kUp) {
                b.trails = b.pools = 0;
                b.stillSince = now;
                b.downAt = now;
                b.posValid = false;
                b.poolValid = false;
                b.deadPool = 0;
            }
            if (state == kDead && b.state != kDead) {
                b.deadAt = now;
                b.deadPool = 0;
            }
            if (state == kUp) {
                b.deadPool = 0;
                b.poolValid = false;
            }
            b.state = state;
        }
        if (state == kUp || !std::isfinite(x) || !std::isfinite(z)) return kActNone;
        b.speed = StepSpeed(b.speed, b.posValid, b.px, b.pz, x, z, frameMs);
        b.px = x;
        b.pz = z;
        b.posValid = true;

        if (state == kDead) {
            if (!b.deadPool
                && DueAfterFrames(now, b.deadAt, SecsToFrames(kBloodDeadPoolSec, frameMs)))
                return kActDeadPool;
            return kActNone;
        }
        if (state == kDying) return kActNone;

        if (b.speed > kBloodCrawlGate) {
            b.stillSince = now;
            return TrailDue(b, now, frameMs) ? kActTrail : kActNone;
        }
        if (b.pools < kBloodPoolMax
            && DueAfterFrames(now, b.stillSince, SecsToFrames(kBloodPoolStillSec, frameMs))
            && PoolSpotDue(b.poolValid, x, z, b.poolX, b.poolZ))
            return kActPool;
        return kActNone;
    }

    // The ext records the spot and burns one pool slot even when the pool
    // group refused to spawn (the trail fallback marks the same spot). A
    // failed trail does not advance the trail cadence.
    inline void CommitBloodAction(BloodBody& b, BloodAction action, bool spawned,
                                  uint64_t frame, float x, float z) noexcept
    {
        const uint64_t now = frame ? frame : 1;
        if (action == kActTrail) {
            if (spawned) {
                b.lastTrail = now;
                ++b.trails;
            }
        } else if (action == kActPool) {
            ++b.pools;
            b.poolX = x;
            b.poolZ = z;
            b.poolValid = true;
        } else if (action == kActDeadPool) {
            b.deadPool = 1;
        }
    }

    // ---- wounded gait / injured overlay hysteresis (ext pct / pct+8 / hp<0) ---
    inline constexpr int kDefaultWoundedPct = 30;

    inline bool LowHealth(float hp, float maxHp, int pct) noexcept
    {
        return hp > 0.0f && hp <= maxHp * static_cast<float>(pct) * 0.01f;
    }

    inline bool HighHealth(float hp, float maxHp, int pct) noexcept
    {
        return hp < 0.0f || hp > maxHp * static_cast<float>(pct + 8) * 0.01f;
    }

    // Once on, the state holds through the 8-point band; heal, down/death
    // (hp < 0) or match end (the owner passes hp = -1) clears it.
    inline bool WoundedOn(bool on, float hp, float maxHp, int pct) noexcept
    {
        return on ? !HighHealth(hp, maxHp, pct) : LowHealth(hp, maxHp, pct);
    }

    // ---- hit reactions (ext HRX_* / hrx_* / MSG_HITREACT) ----------------------
    inline constexpr float kHrxCooldownSec = 0.25f;
    inline constexpr float kHrxGrazeDelaySec = 1.0f;
    inline constexpr float kHrxLightGapSec = 1.0f;
    inline constexpr float kHrxClearAtSec = 0.50f;
    inline constexpr float kHrxClearBlendSec = 0.25f;
    inline constexpr float kHrxMaxLenSec = 0.65f;
    inline constexpr int kHrxN = 19;
    inline constexpr int kHrxCrouch0 = 13;
    inline constexpr int kZoneN = 13;
    inline constexpr uint8_t kMsgLen = 2;              // [u8 clip][u8 flags]
    inline constexpr uint8_t kFlagHeavy = 1;

    enum Zone : int {
        HZ_FL_SHLDR, HZ_FR_SHLDR, HZ_FL_HIP, HZ_FR_HIP, HZ_STOMACH,
        HZ_BL_SHLDR, HZ_BR_SHLDR, HZ_BL_HIP, HZ_BR_HIP,
        HZ_BACK_HIGH, HZ_BACK_LOW, HZ_SIDE_L, HZ_SIDE_R
    };

    inline constexpr const char* const kZoneNames[kZoneN] = {
        "front-l-shldr", "front-r-shldr", "front-l-hip", "front-r-hip",
        "front-stomach", "back-l-shldr", "back-r-shldr", "back-l-hip",
        "back-r-hip", "back-high", "back-low", "side-l", "side-r"
    };
    inline constexpr const char* const kCrouchNames[6] = {
        "front-l-shldr", "front-r-shldr", "back-l-shldr",
        "back-r-shldr", "side-l-hip", "side-r-hip"
    };
    inline constexpr const char* const kDirNames[4] = { "front", "behind", "left", "right" };

    // Exact HRX_CLIP[] ids (0..12 standing, 13..18 crouched) from the ext.
    inline constexpr const char* const kGestureClips[kHrxN] = {
        "gesture-ellie-idle-ub-hr-front-l-shldr-add",
        "gesture-ellie-idle-ub-hr-front-r-shldr-add",
        "gesture-ellie-idle-ub-hr-front-l-hip-add",
        "gesture-ellie-idle-ub-hr-front-r-hip-add",
        "gesture-ellie-idle-ub-hr-front-stomach-add",
        "gesture-ellie-idle-ub-hr-back-l-shldr-add",
        "gesture-ellie-idle-ub-hr-back-r-shldr-add",
        "gesture-ellie-idle-ub-hr-back-l-hip-add",
        "gesture-ellie-idle-ub-hr-back-r-hip-add",
        "gesture-ellie-idle-ub-hr-back-high-add",
        "gesture-ellie-idle-ub-hr-back-low-add",
        "gesture-ellie-idle-ub-hr-side-l-shldr-add",
        "gesture-ellie-idle-ub-hr-side-r-shldr-add",
        "gesture-ellie-idle-crouch-ub-hr-front-l-shldr-add",
        "gesture-ellie-idle-crouch-ub-hr-front-r-shldr-add",
        "gesture-ellie-idle-crouch-ub-hr-back-l-shldr-add",
        "gesture-ellie-idle-crouch-ub-hr-back-r-shldr-add",
        "gesture-ellie-idle-crouch-ub-hr-side-l-hip-add",
        "gesture-ellie-idle-crouch-ub-hr-side-r-hip-add"
    };

    inline const char* ClipName(int id) noexcept
    {
        return id >= 0 && id < kHrxN ? kGestureClips[id] : nullptr;
    }

    // ext hrx_clip_of(): the anim behind a gesture def has "gesture-" cut off.
    inline const char* AnimName(int id) noexcept
    {
        const char* c = ClipName(id);
        return c ? c + 8 : nullptr;
    }

    // ext's base_weapon(): the silent clones and the Dragon's Buckshot alias.
    struct CloneRow { uint64_t clone, base; };
    inline constexpr CloneRow kClones[] = {
        { Hash("rifle-vepr-supp"), Hash("rifle-vepr") },
        { Hash("rifle-remington-bolt-supp"), Hash("rifle-remington-bolt") },
        { Hash("pistol-beretta-supp"), Hash("pistol-beretta") },
        { Hash("pistol-glock-supp"), Hash("pistol-glock") },
        { Hash("rifle-mpx5-supp"), Hash("rifle-mpx5") },
        { Hash("rifle-m14-semi-supp"), Hash("rifle-m14-semi") },
        { Hash("pistol-cz75-enforcer-supp"), Hash("pistol-cz75-enforcer") },
        { Hash("shotgun-tactical-supp"), Hash("shotgun-tactical") },
        { Hash("rifle-burst-supp"), Hash("rifle-burst") },
        { Hash("rifle-frontier-supp"), Hash("rifle-frontier") },
    };

    constexpr uint64_t BaseWeapon(uint64_t weapon) noexcept
    {
        for (const CloneRow& r : kClones)
            if (weapon == r.clone) return r.base;
        if (weapon == Hash("shotgun-dragon"))
            return Hash("shotgun-baserri-over-under");
        return weapon;
    }

    inline constexpr uint64_t kGunSids[] = {
        Hash("rifle-vepr"), Hash("rifle-remington-bolt"), Hash("rifle-mpx5"),
        Hash("rifle-m14-semi"), Hash("rifle-burst"), Hash("shotgun-remington-pump"),
        Hash("shotgun-baserri-over-under"), Hash("shotgun-tactical"),
        Hash("bow-ellie"), Hash("crossbow"), Hash("pistol-beretta"),
        Hash("pistol-glock"), Hash("pistol-revolver-taurus"),
        Hash("pistol-cz75-enforcer"), Hash("rifle-galil"), Hash("pistol-xcaliber"),
        Hash("pistol-el-diablo"), Hash("shotgun-shorty"), Hash("rifle-frontier"),
        Hash("rifle-milsniper"), Hash("pistol-snubby"),
        Hash("rifle-assault-firefly-ellie-player"), Hash("bow-explosive"),
        Hash("flamethrower"), Hash("rifle-vintage"), Hash("t2r-launcher")
    };

    constexpr bool BaseWeaponIsGun(uint64_t base) noexcept
    {
        for (uint64_t g : kGunSids)
            if (g == base) return true;
        return false;
    }

    // ext hrx_heavy()'s H[] verbatim. A non-gun (a melee blow) is heavy too;
    // the crossbow is a gun here and keeps its own bolt reaction.
    inline constexpr uint64_t kHeavySids[] = {
        Hash("shotgun-remington-pump"), Hash("shotgun-baserri-over-under"),
        Hash("shotgun-tactical"), Hash("shotgun-shorty"),
        Hash("rifle-remington-bolt"), Hash("rifle-milsniper"),
        Hash("pistol-revolver-taurus"), Hash("pistol-el-diablo"),
        Hash("rifle-frontier"), Hash("bow-ellie"), Hash("rifle-vintage")
    };

    constexpr bool IsHeavy(uint64_t weapon) noexcept
    {
        const uint64_t b = BaseWeapon(weapon);
        for (uint64_t h : kHeavySids)
            if (h == b) return true;
        return !BaseWeaponIsGun(b);
    }

    constexpr bool IsCrossbow(uint64_t weapon) noexcept
    {
        return weapon && BaseWeapon(weapon) == Hash("crossbow");
    }

    inline constexpr uint64_t kBombExplosionSid = 0xa1130a6d7634cb3aULL;
    inline constexpr uint64_t kMolotovSid = 0x2a3164cb4a1c95d9ULL;
    inline constexpr uint64_t kPipeBombSid = 0xcf576d288d014eacULL;

    // The ext's bullet-or-blow gate (melee rows + fists, never an explosion,
    // molotov or crossbow bolt). Unknown non-gun ids are fists here.
    inline bool IsBlowWeapon(uint64_t weapon) noexcept
    {
        if (!weapon || weapon == ~0ULL || IsCrossbow(weapon)) return false;
        const uint64_t b = BaseWeapon(weapon);
        if (b == kBombExplosionSid || b == kMolotovSid || b == kPipeBombSid) return false;
        return !BaseWeaponIsGun(b);
    }

    inline bool OwnHitAllowed(uint64_t weapon, float damage,
                              float hpBefore, float hpAfter) noexcept
    {
        if (weapon == 0 || weapon == ~0ULL) return false;
        if (!(damage > 0.0f) || damage >= 150.0f) return false;
        if (!(hpAfter > 0.0f) || !(hpBefore - hpAfter >= 0.5f)) return false;
        if (IsCrossbow(weapon)) return false;
        return BaseWeaponIsGun(BaseWeapon(weapon)) || IsBlowWeapon(weapon);
    }

    // Direction / lateral side from the ext's 16-float locators: pos at 0..2,
    // quat xyzw at 4..7. side > 0 means the attacker is on our left.
    inline int DirectionFrom(const float body[16], const float attacker[16]) noexcept
    {
        if (!body || !attacker) return 0;
        const float fx = 2.0f * (body[4] * body[6] + body[7] * body[5]);
        const float fz = 1.0f - 2.0f * (body[4] * body[4] + body[5] * body[5]);
        const float dx = attacker[0] - body[0], dz = attacker[2] - body[2];
        if (!std::isfinite(fx) || !std::isfinite(fz)
            || !std::isfinite(dx) || !std::isfinite(dz)) return 0;
        const float fwd = fx * dx + fz * dz;
        const float side = fz * dx - fx * dz;
        const float s = std::fabs(side);
        if (fwd >= s) return 0;
        if (-fwd >= s) return 1;
        return side > 0.0f ? 2 : 3;
    }

    inline float SideFrom(const float body[16], const float attacker[16]) noexcept
    {
        if (!body || !attacker) return 0.0f;
        const float fx = 2.0f * (body[4] * body[6] + body[7] * body[5]);
        const float fz = 1.0f - 2.0f * (body[4] * body[4] + body[5] * body[5]);
        const float side = fz * (attacker[0] - body[0]) - fx * (attacker[2] - body[2]);
        return std::isfinite(side) ? side : 0.0f;
    }

    // ext hrx_pick's zone roll (0..99) and stance mapping. The crouch set has
    // only six clips; the standing clip is the fallback when a crouch one is
    // not loaded on that body.
    inline int ZoneFrom(int dir, uint32_t roll, bool heavy, bool running,
                        bool left) noexcept
    {
        if (dir < 0 || dir > 3) return HZ_STOMACH;
        const uint32_t r = roll % 100;
        switch (dir) {
        case 0:
            return heavy
                ? (r < 70 ? (left ? HZ_FL_SHLDR : HZ_FR_SHLDR) : HZ_STOMACH)
                : (r < 45 ? (left ? HZ_FL_HIP : HZ_FR_HIP)
                          : r < 75 ? HZ_STOMACH
                                   : (left ? HZ_FL_SHLDR : HZ_FR_SHLDR));
        case 1:
            return heavy
                ? ((r < 75 || running) ? (left ? HZ_BL_SHLDR : HZ_BR_SHLDR) : HZ_BACK_HIGH)
                : (r < 60 ? (left ? HZ_BL_HIP : HZ_BR_HIP) : HZ_BACK_LOW);
        case 2: return HZ_SIDE_L;
        default: return HZ_SIDE_R;
        }
    }

    inline int CrouchClipId(int zone) noexcept
    {
        switch (zone) {
        case HZ_FL_SHLDR: case HZ_FL_HIP: return kHrxCrouch0 + 0;
        case HZ_FR_SHLDR: case HZ_FR_HIP: case HZ_STOMACH: return kHrxCrouch0 + 1;
        case HZ_BL_SHLDR: case HZ_BL_HIP: case HZ_BACK_HIGH: return kHrxCrouch0 + 2;
        case HZ_BR_SHLDR: case HZ_BR_HIP: case HZ_BACK_LOW: return kHrxCrouch0 + 3;
        case HZ_SIDE_L: return kHrxCrouch0 + 4;
        default: return kHrxCrouch0 + 5;
        }
    }

    // `has(id)` asks the owner whether the clip is loaded on the body. The
    // preferred crouch id is tried first, then the standing id of that zone.
    // zoneOut receives the zone name index even when no clip is available.
    template <class HasClip>
    int PickReaction(int dir, uint32_t roll, bool heavy, bool running, bool left,
                     bool crouched, HasClip has, int* zoneOut = nullptr) noexcept
    {
        const int z = ZoneFrom(dir, roll, heavy, running, left);
        if (zoneOut) *zoneOut = z >= 0 && z < kZoneN ? z : 0;
        const int id = crouched ? CrouchClipId(z) : z;
        if (has(id)) return id;
        if (crouched && has(z)) return z;
        return -1;
    }

    // ext hrx_rnd()'s xorshift32, seeded from a wall clock by the owner.
    inline uint32_t NextRoll(uint32_t& state) noexcept
    {
        if (!state) state = 0x9E3779B9u;
        state ^= state << 13;
        state ^= state >> 17;
        state ^= state << 5;
        return state;
    }

    struct Wire {
        uint8_t clip = 0;
        bool    heavy = false;
    };

    inline void EncodeWire(uint8_t out[kMsgLen], int clip, bool heavy) noexcept
    {
        if (!out) return;
        out[0] = clip >= 0 && clip < kHrxN ? static_cast<uint8_t>(clip) : 0;
        out[1] = heavy ? kFlagHeavy : 0;
    }

    inline bool DecodeWire(const uint8_t* data, uint8_t len, Wire& out) noexcept
    {
        if (!data || len < kMsgLen || data[0] >= kHrxN) return false;
        out.clip = data[0];
        out.heavy = (data[1] & kFlagHeavy) != 0;
        return true;
    }

    // ext's per-body gaps. A gun hit waits out the 1.0 s grazing protection
    // since ANY last reaction and (for a light hit) the 1.0 s light gap;
    // a melee blow only waits 0.25 s. Peers use the 0.25 s cooldown.
    inline bool OwnReactionDue(uint64_t frame, uint64_t last, uint64_t lastLight,
                               bool melee, bool heavy, float frameMs) noexcept
    {
        if (last && !DueAfterFrames(frame, last,
                SecsToFrames(melee ? kHrxCooldownSec : kHrxGrazeDelaySec, frameMs)))
            return false;
        if (!melee && !heavy && lastLight
            && !DueAfterFrames(frame, lastLight, SecsToFrames(kHrxLightGapSec, frameMs)))
            return false;
        return true;
    }

    inline bool PeerReactionDue(uint64_t frame, uint64_t last, float frameMs) noexcept
    {
        return !last || DueAfterFrames(frame, last,
                                       SecsToFrames(kHrxCooldownSec, frameMs));
    }

    // ext: a clip longer than HRX_MAX_LEN is released at 0.50 s, blend 0.25.
    inline uint64_t ClearFrame(float animLen, uint64_t start, float frameMs) noexcept
    {
        return animLen > kHrxMaxLenSec ? start + SecsToFrames(kHrxClearAtSec, frameMs) : 0;
    }

    inline bool ClearDue(uint64_t frame, uint64_t clearAt) noexcept
    {
        return clearAt != 0 && frame >= clearAt;
    }

} // namespace net::match::feel::core
