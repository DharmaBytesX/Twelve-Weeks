#pragma once

#include <cmath>
#include <cstddef>
#include <cstdint>
#include <cstring>

// Pure rules of the downed ("downcam") render camera, ported from
// tools/ext/downcam.c (and the render filter / xv_body helpers in t2r-ext.c).
// No engine headers, no Windows, no IO, no hooks: standalone C++17.
//
// The camera is only authored while the local player is down: a front-first
// candidate cut chosen by two async rays, a hold, then a smoothstep hand-back
// to the live game camera. All numbers below are the ext's final measured
// values; nothing here starts a camera or touches the engine.

namespace engine::down_cam::core {

    enum class State : uint8_t { Off = 0, Choosing = 1, Hold = 2, Blend = 3 };
    enum class Variant : uint8_t { Run = 0, Front = 1, Behind = 2, Left = 3, Right = 4 };

    inline constexpr float    kRunSpeedMs      = 3.0f;      // DCAM_RUN_MS
    inline constexpr float    kControlBlendS   = 1.0f;      // DCAM_CONTROL_BLEND_S
    inline constexpr float    kAbortBlendS     = 0.5f;      // DCAM_ABORT_BLEND_S
    inline constexpr float    kMinHoldS        = 0.6f;      // DCAM_MIN_HOLD_S
    inline constexpr uint64_t kMaxHoldMs       = 8000;      // cap: control never reported
    inline constexpr float    kEaseSpanS       = 1.6f;      // lens ease-out span
    inline constexpr float    kPitchMinDeg     = -75.0f;
    inline constexpr float    kPitchMaxDeg     = 35.0f;
    inline constexpr float    kDegToRad        = 0.0174532925f;
    inline constexpr float    kDefaultGameFov  = 73.74f;    // XCAM_T2_DEFAULT_FOV
    inline constexpr float    kFovCapDeg       = 80.0f;     // downcam's attacker-framing cap
    inline constexpr float    kFovScaleMin     = 15.0f;     // mf_scale guard
    inline constexpr float    kFovScaleMax     = 130.0f;
    inline constexpr float    kFrontZ          = 0.3f;      // t->k[0].p[2] > 0.3f
    inline constexpr float    kRayClear        = 0.98f;     // t >= 0.98 = clear
    inline constexpr float    kScoreTie        = 1e-4f;
    inline constexpr size_t   kMaxCandidates   = 6;         // DCAM_NCAND

    // Collision / lens guards (downcam.c dcam_frame + t2r-ext.c dlg_filter).
    inline constexpr float kWallMarginM = 0.25f;   // lens stays this far on our side
    inline constexpr float kWallMinM    = 0.35f;   // ...and at least this far from upper body
    inline constexpr float kBodyMarginM = 0.12f;   // capsule inflation
    inline constexpr float kFloorOffsetM = 0.07f; // me[1] - 0.05 + 0.12
    inline constexpr float kArmMin       = 0.2f;
    inline constexpr float kArmInK       = 0.4f;   // per-60fps pull-in
    inline constexpr float kArmOutK      = 0.08f;  // per-60fps push-out
    inline constexpr float kAimElevMin   = 0.21f;  // 12 deg
    inline constexpr float kAimElevMax   = 0.42f;  // 24 deg

    // Generated-track key / track layout (tools/dcam_gen.py -> dcam_tracks.h).
    // Positions are (left, up, forward) in the player's ALIGN frame at the hit.
    struct Key {
        float t   = 0.0f;
        float p[3] = { 0.0f, 0.0f, 0.0f };
        float fov = 0.0f;
    };

    struct Track {
        int         variant = 0;
        const char* clip    = nullptr;
        int         cam     = 0;
        float       dur     = 0.0f;
        int         n       = 0;
        const Key*  k       = nullptr;
    };

    // ext: run -> 0; stationary -> 0 front, 1 behind, 2 left, 3 right;
    // an unknown side (-1) falls back to front.
    inline Variant VariantFor(bool running, int shotDir) noexcept
    {
        if (running)
            return Variant::Run;
        switch (shotDir) {
        case 1:  return Variant::Behind;
        case 2:  return Variant::Left;
        case 3:  return Variant::Right;
        default: return Variant::Front;
        }
    }

    // ext: the clips' first camera starts ahead of the character when p[2] > 0.3.
    inline bool IsFront(const Track& t) noexcept
    {
        return t.n > 0 && t.k && t.k[0].p[2] > kFrontZ;
    }

    // Stable two-pass order: front-facing cameras first, original table order
    // inside a pass. Ties in the ray score therefore keep this order.
    inline size_t OrderCandidates(const Track* table, size_t n, Variant variant,
                                  const char* clip, const Track* out[],
                                  size_t cap) noexcept
    {
        size_t count = 0;
        if (!table || !clip || !out)
            return 0;
        for (int pass = 0; pass < 2; ++pass) {
            for (size_t i = 0; i < n && count < cap; ++i) {
                const Track& t = table[i];
                if (t.variant != static_cast<int>(variant) || !t.clip
                    || std::strcmp(t.clip, clip) != 0)
                    continue;
                if ((pass == 0) == IsFront(t))
                    out[count++] = &t;
            }
        }
        return count;
    }

    // ext dcam_key_at: linear interpolation between keys, clamped at the ends.
    inline void KeyAt(const Track& t, float time, float p[3], float* fov) noexcept
    {
        if (!p || !t.k || t.n <= 0)
            return;
        const Key* a = t.k;
        if (time <= a[0].t || t.n == 1) {
            for (int i = 0; i < 3; ++i) p[i] = a[0].p[i];
            if (fov) *fov = a[0].fov;
            return;
        }
        if (time >= a[t.n - 1].t) {
            for (int i = 0; i < 3; ++i) p[i] = a[t.n - 1].p[i];
            if (fov) *fov = a[t.n - 1].fov;
            return;
        }
        int i = 0;
        while (i < t.n - 2 && a[i + 1].t <= time) ++i;
        const float span = a[i + 1].t - a[i].t;
        const float u = span > 0.0f ? (time - a[i].t) / span : 0.0f;
        for (int j = 0; j < 3; ++j)
            p[j] = a[i].p[j] + (a[i + 1].p[j] - a[i].p[j]) * u;
        if (fov) *fov = a[i].fov + (a[i + 1].fov - a[i].fov) * u;
    }

    // ext dcam_world: world = our root now + R(yaw0) * (left, up, forward).
    inline void WorldAt(const Track& t, float time, const float root[3],
                        const float left[2], const float fwd[2],
                        float out[3], float* fov) noexcept
    {
        float p[3] = {};
        KeyAt(t, time, p, fov);
        out[0] = root[0] + left[0] * p[0] + fwd[0] * p[2];
        out[1] = root[1] + p[1];
        out[2] = root[2] + left[1] * p[0] + fwd[1] * p[2];
    }

    // ext dcam_tick's score: a failed kick / a near-full hit counts clear (1),
    // otherwise how far the ray got. Two rays per candidate (start and +1 s).
    inline float RayFractionScore(float t) noexcept
    {
        return (t < 0.0f || t >= kRayClear) ? 1.0f : t;
    }

    inline float RayScore(float r0, float r1) noexcept
    {
        return RayFractionScore(r0) + RayFractionScore(r1);
    }

    // Highest score wins; exact ties keep the earlier (front-first) candidate.
    inline int ChooseCandidate(const float scores[], int n) noexcept
    {
        if (!scores || n <= 0)
            return -1;
        int best = 0;
        float bv = scores[0];
        for (int i = 1; i < n; ++i)
            if (scores[i] > bv + kScoreTie) {
                bv = scores[i];
                best = i;
            }
        return best;
    }

    // ext's hand-back weight: smoothstep(1 - u), 0 once the blend is over.
    inline float BlendWeight(uint64_t nowMs, uint64_t beginMs, float secs) noexcept
    {
        if (secs <= 0.0f || nowMs < beginMs)
            return 1.0f;
        const double u = static_cast<double>(nowMs - beginMs) / (1000.0 * secs);
        if (u >= 1.0)
            return 0.0f;
        const float f = static_cast<float>(u < 0.0 ? 0.0 : u);
        return 1.0f - f * f * (3.0f - 2.0f * f);
    }

    inline float EaseOutCubic(float seconds) noexcept
    {
        float e = seconds / kEaseSpanS;
        e = e < 0.0f ? 0.0f : e > 1.0f ? 1.0f : e;
        const float r = 1.0f - e;
        return 1.0f - r * r * r;
    }

    inline float LensDistance(float seconds) noexcept { return 2.9f - 0.4f * EaseOutCubic(seconds); }
    inline float LensFov(float seconds) noexcept { return 66.0f - 6.0f * EaseOutCubic(seconds); }

    inline float CapFov(float f) noexcept { return f > kFovCapDeg ? kFovCapDeg : f; }

    // Tangent-space adaptation to the user's FOV option (meleefov.c mf_scale).
    inline float ScaleFov(float f, float ratio) noexcept
    {
        if (!(ratio > 0.0f) || std::fabs(ratio - 1.0f) < 0.002f)
            return f;
        const float rad = f * 0.5f * 3.14159265f / 180.0f;
        float r = 2.0f * std::atan(std::tan(rad) * ratio) * 180.0f / 3.14159265f;
        return r < kFovScaleMin ? kFovScaleMin : r > kFovScaleMax ? kFovScaleMax : r;
    }

    inline float FovRatio(float gameFov) noexcept
    {
        if (!(gameFov > 0.0f))
            return 1.0f;
        return std::tan(gameFov * 0.5f * 3.14159265f / 180.0f)
             / std::tan(kDefaultGameFov * 0.5f * 3.14159265f / 180.0f);
    }

    // ext's render-basis guard: -75 deg (down) .. +35 deg (up), with the
    // travel direction used when the view has no horizontal part.
    inline void ClampPitch(float f[3], float fallbackX, float fallbackZ) noexcept
    {
        if (!f) return;
        float h = std::sqrt(f[0] * f[0] + f[2] * f[2]);
        if (h < 1e-4f) {
            f[0] = fallbackX; f[2] = fallbackZ;
            h = std::sqrt(f[0] * f[0] + f[2] * f[2]);
            if (h < 1e-4f) { f[0] = 0.0f; f[2] = 1.0f; h = 1.0f; }
        }
        float p = std::atan2(f[1], h);
        const float lo = kPitchMinDeg * kDegToRad, hi = kPitchMaxDeg * kDegToRad;
        p = p < lo ? lo : p > hi ? hi : p;
        const float c = std::cos(p);
        f[0] = f[0] / h * c;
        f[2] = f[2] / h * c;
        f[1] = std::sin(p);
    }

    inline float SegmentDistance(const float p[3], const float a[3], const float b[3]) noexcept
    {
        const float ab[3] = { b[0] - a[0], b[1] - a[1], b[2] - a[2] };
        const float ap[3] = { p[0] - a[0], p[1] - a[1], p[2] - a[2] };
        const float l2 = ab[0] * ab[0] + ab[1] * ab[1] + ab[2] * ab[2];
        float u = l2 > 1e-6f ? (ab[0] * ap[0] + ab[1] * ap[1] + ab[2] * ap[2]) / l2 : 0.0f;
        u = u < 0.0f ? 0.0f : u > 1.0f ? 1.0f : u;
        const float dx = p[0] - (a[0] + ab[0] * u);
        const float dy = p[1] - (a[1] + ab[1] * u);
        const float dz = p[2] - (a[2] + ab[2] * u);
        return std::sqrt(dx * dx + dy * dy + dz * dz);
    }

    // dlg_filter's wall limit: 0.25 m off the wall, never closer than 0.35 m
    // to the upper body. A clear ray (-1 / no job) gives the unlimited target.
    inline float WallLimit(float wallDistance) noexcept
    {
        const float want = wallDistance >= 0.0f ? wallDistance - kWallMarginM : 99.0f;
        return want < kWallMinM ? kWallMinM : want;
    }

    inline float FloorY(float rootY) noexcept { return rootY - 0.05f + 0.12f; }

    // ext xcam_k / xcam_vspring: frame-rate independent factor and critically
    // damped spring toward a lead point at most `lead` metres from `cur`.
    inline float SpringK(float f, float dt) noexcept
    {
        return 1.0f - std::pow(1.0f - f, dt * 60.0f);
    }

    inline void SpringAxis(float& x, float& v, float k, float dt) noexcept
    {
        const float kd = k * dt;
        const float e = 1.0f / (1.0f + kd + 0.48f * kd * kd + 0.235f * kd * kd * kd);
        const float f = (v + k * x) * dt;
        v = (v - k * f) * e;
        x = (x + f) * e;
    }

    inline void Spring3(float cur[3], float vel[3], const float target[3],
                        float k, float lead, float dt) noexcept
    {
        const float d[3] = { target[0] - cur[0], target[1] - cur[1], target[2] - cur[2] };
        const float l = std::sqrt(d[0] * d[0] + d[1] * d[1] + d[2] * d[2]);
        const float m = l < lead ? l : lead;
        const float led[3] = {
            cur[0] + (l > 1e-6f ? d[0] / l * m : 0.0f),
            cur[1] + (l > 1e-6f ? d[1] / l * m : 0.0f),
            cur[2] + (l > 1e-6f ? d[2] / l * m : 0.0f)
        };
        for (int i = 0; i < 3; ++i) {
            float x = led[i] - target[i];
            SpringAxis(x, vel[i], k, dt);
            cur[i] += (target[i] + x) - led[i];
        }
    }

    inline float ApproachArm(float arm, float target, float dt) noexcept
    {
        const float k = target < arm ? kArmInK : kArmOutK;
        return arm + (target - arm) * SpringK(k, dt);
    }

    // ext dir_around: 0 front, 1 behind, 2 left, 3 right from a locator's
    // quaternion (xyzw) and a world point. Used by the native shot-direction
    // probe; pure so it stays testable.
    inline int DirAround(const float loc[8], const float pt[3]) noexcept
    {
        if (!loc || !pt) return -1;
        const float qx = loc[4], qy = loc[5], qz = loc[6], qw = loc[7];
        const float fx = 2.0f * (qx * qz + qw * qy);
        const float fz = 1.0f - 2.0f * (qx * qx + qy * qy);
        const float dx = pt[0] - loc[0], dz = pt[2] - loc[2];
        const float fwd = fx * dx + fz * dz;
        const float side = fz * dx - fx * dz;       // >0: their left
        return fwd >= std::fabs(side) ? 0
             : -fwd >= std::fabs(side) ? 1
             : side > 0.0f ? 2 : 3;
    }

    enum class HoldDecision : uint8_t { Keep = 0, BlendControl, BlendAbort, HardStop };

    // ext dcam_tick's st-2 decisions, in the same priority order. `heldMs` is
    // measured from the cut, `downMs` from the down event.
    inline HoldDecision DecideHold(bool downed, bool dying, bool paired,
                                   uint64_t downMs, float cutS, uint64_t heldMs,
                                   bool fallNotLied) noexcept
    {
        if (!downed)
            return HoldDecision::BlendAbort;
        const bool control = downMs >= static_cast<uint64_t>(cutS * 1000.0f) && !fallNotLied;
        if (control && heldMs >= static_cast<uint64_t>(kMinHoldS * 1000.0f))
            return HoldDecision::BlendControl;
        if (paired)
            return HoldDecision::HardStop;
        if (dying)
            return HoldDecision::BlendAbort;
        if (heldMs > kMaxHoldMs)
            return HoldDecision::BlendControl;
        return HoldDecision::Keep;
    }

} // namespace engine::down_cam::core
