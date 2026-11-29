#pragma once

// Pure feel / cosmetic rules from tools/ext/immersion.c that have a native sink
// in this tree (health screen, stun blur, end duck) plus the heartbeat, tinnitus
// and blast rules whose private PCM / camera sinks are still data-gated. No
// engine call, file read or PCM access lives here.

#include <algorithm>
#include <cmath>
#include <cstdint>

namespace net::audio::immersion::feel {

    // ---- low-health screen ------------------------------------------------------

    inline constexpr float kHealthHigh = 0.60f;
    inline constexpr float kHealthMid  = 0.30f;
    inline constexpr float kPainSeconds = 0.5f;

    [[nodiscard]] inline float HealthTarget(float frac) noexcept
    {
        if (frac >= kHealthHigh) return 0.0f;
        if (frac > kHealthMid) return 0.5f * (kHealthHigh - frac) / (kHealthHigh - kHealthMid);
        const float f = frac < 0.0f ? 0.0f : frac;
        return 0.5f + 0.5f * (kHealthMid - f) / kHealthMid;
    }

    struct ScreenState {
        float env = 0.0f;      // health vignette envelope
        float pain = 0.0f;     // short damage pulse
        float denv = 0.0f;     // downed red bleedout vignette
        float kenv = 0.0f;     // downed dark edge vignette
        float prevHp = -1.0f;
    };

    struct ScreenInput {
        float dt = 0.016f;
        bool  live = false;
        bool  inMatch = false;
        bool  optOut = false;
        bool  downed = false;
        bool  dead = false;
        bool  crossbow = false;
        float hp = 0.0f;
        float maxHp = 100.0f;
        float extraPain = 0.0f;   // melee-hit / hitfx contribution
    };

    struct ScreenResult {
        float low = 0.0f;
        float dark = 0.0f;
        float pain = 0.0f;
    };

    inline float Slew(float cur, float target, float step) noexcept
    {
        if (step > 0.0f && cur + step > target) return target;
        if (step < 0.0f && cur + step < target) return target;
        return cur + step;
    }

    inline ScreenResult StepScreen(ScreenState& s, const ScreenInput& in) noexcept
    {
        const float dt = std::clamp(in.dt, 0.0f, 0.1f);
        const bool feature = in.inMatch && !in.optOut && !in.dead;

        // The downed vignettes fade more slowly than the standing health screen
        // and carry through a special execution on us; no paired-move producer
        // exists in the native tree, so `downed` is the only input here.
        const float wantDown = feature && in.downed ? 1.0f : 0.0f;
        const float downStep = (wantDown > s.denv ? 2.5f : -0.9f) * dt;
        const float darkStep = (wantDown > s.kenv ? 4.0f : -2.0f) * dt;
        if (feature) {
            s.denv = Slew(s.denv, 0.45f * wantDown, downStep);
            s.kenv = Slew(s.kenv, wantDown, darkStep);
        } else {
            s.denv = 0.0f;
            s.kenv = 0.0f;
        }

        ScreenResult out;
        out.dark = s.kenv > 1.0f ? 1.0f : s.kenv;
        out.low = s.denv;
        out.pain = s.pain;

        if (!(feature && in.live && in.hp > 0.0f)) {
            s.env = 0.0f;
            s.prevHp = -1.0f;
            s.pain = 0.0f;
            out.low = std::max(s.env, s.denv);
            out.pain = 0.0f;
            return out;
        }

        const float mx = in.maxHp > 10.0f ? in.maxHp : 100.0f;
        const float frac = in.hp / mx;
        float target = HealthTarget(frac);
        if (in.crossbow && target < 0.6f) target = 0.6f;
        s.env = Slew(s.env, target, (target > s.env ? 1.5f : -0.7f) * dt);

        if (s.prevHp > 0.0f && s.prevHp - in.hp >= 5.0f) {
            float p = 0.45f + (s.prevHp - in.hp) / mx * 2.0f;
            s.pain = std::max(s.pain, std::min(p, 1.0f));
        }
        s.prevHp = in.hp;
        s.pain = std::max(0.0f, s.pain - dt / kPainSeconds);
        s.pain = std::max(s.pain, in.extraPain);

        out.low = std::max(s.env, s.denv);
        if (out.low > 1.0f) out.low = 1.0f;
        out.pain = s.pain;
        return out;
    }

    // ---- stun blur ---------------------------------------------------------------

    [[nodiscard]] inline float StunBlur(float elapsedSec, float totalSec) noexcept
    {
        if (!(totalSec > 0.0f) || elapsedSec < 0.0f || elapsedSec >= totalSec)
            return 0.0f;
        const float end = totalSec - 0.1f;
        if (elapsedSec >= end) return 0.0f;
        if (elapsedSec < 0.2f) return elapsedSec / 0.2f;
        if (elapsedSec < 0.8f) return 1.0f;
        if (end <= 0.8f) return 1.0f;
        const float u = (elapsedSec - 0.8f) / (end - 0.8f);
        return 0.5f * (1.0f + std::cos(3.14159265f * u));
    }

    // ---- heartbeat ---------------------------------------------------------------

    inline constexpr float kHeartGain = 0.30f;
    inline constexpr uint64_t kHeartFadeMs = 2500;

    struct HeartState {
        uint64_t nextMs = 0;
        uint64_t fadeFrom = 0;
        int  wasOn = 0;
        int  beats = 0;
        float lastIv = 1.25f;
        float armHp = 0.0f;
    };

    struct HeartCue {
        bool  play = false;
        float gain = 0.0f;
        float intervalSec = 0.0f;
    };

    inline HeartCue StepHeart(HeartState& s, uint64_t nowMs, float hp,
                              float maxHp, bool on, bool enabled) noexcept
    {
        if (!enabled) {
            s = HeartState{};
            return {};
        }
        const float mx = maxHp > 10.0f ? maxHp : 100.0f;
        if (on) {
            s.fadeFrom = 0;
            if (!s.wasOn || hp < s.armHp - 0.08f * mx) {
                s.beats = 0;
                s.armHp = hp;
            }
        } else if (s.wasOn && s.fadeFrom == 0) {
            s.fadeFrom = nowMs;
        }
        s.wasOn = on ? 1 : 0;

        float gain = kHeartGain;
        float iv = 0.0f;
        if (on) {
            float frac = hp / mx;
            frac = std::clamp(frac, 0.0f, 0.30f) / 0.30f;
            iv = 0.55f + (1.25f - 0.55f) * frac;
        } else if (s.fadeFrom != 0 && nowMs - s.fadeFrom < kHeartFadeMs) {
            const float u = static_cast<float>(nowMs - s.fadeFrom) / static_cast<float>(kHeartFadeMs);
            const float f = 1.0f - u;
            gain = kHeartGain * f * f;
            iv = s.lastIv + (1.6f - s.lastIv) * u;
        } else {
            s.nextMs = 0;
            s.fadeFrom = 0;
            return {};
        }
        if (nowMs < s.nextMs)
            return {};
        if (on)
            s.lastIv = iv;
        s.nextMs = nowMs + static_cast<uint64_t>(iv * 1000.0f);

        int beat = -1;
        if (on) {
            beat = s.beats++;
            if (beat >= 6) return {};
            if (beat == 4) gain *= 0.5f;
            else if (beat == 5) gain *= 0.2f;
        } else if (s.beats >= 6) {
            s.nextMs = 0;
            s.fadeFrom = 0;
            return {};
        }
        (void)beat;
        return {true, gain, iv};
    }

    // ---- tinnitus / blast muffle / shake ----------------------------------------

    inline constexpr float kTinnitusNearM = 2.5f;
    inline constexpr float kTinnitusFarM = 5.0f;
    inline constexpr uint64_t kTinnitusCooldownMs = 4000;
    inline constexpr float kTinnitusPlayGain = 0.55f;
    inline constexpr uint64_t kMuffleOnMs = 1100;

    struct TinnitusState {
        uint64_t lastMs = 0;
    };

    [[nodiscard]] inline float TinnitusGain(float distM) noexcept
    {
        if (!std::isfinite(distM) || distM > kTinnitusFarM) return 0.0f;
        if (distM <= kTinnitusNearM) return 1.0f;
        return 1.0f - 0.75f * (distM - kTinnitusNearM) / (kTinnitusFarM - kTinnitusNearM);
    }

    [[nodiscard]] inline float TinnitusOffer(const TinnitusState& s, uint64_t nowMs,
                                             float distM) noexcept
    {
        if (s.lastMs != 0 && nowMs - s.lastMs < kTinnitusCooldownMs) return 0.0f;
        return TinnitusGain(distM);
    }

    inline void TinnitusPlayed(TinnitusState& s, uint64_t nowMs) noexcept
    {
        s.lastMs = nowMs;
    }

    struct MuffleState {
        uint64_t from = 0;
        uint64_t until = 0;
    };

    inline void MuffleBlast(MuffleState& s, uint64_t nowMs) noexcept
    {
        if (s.from == 0 || nowMs >= s.until) s.from = nowMs;
        s.until = nowMs + kMuffleOnMs;
    }

    [[nodiscard]] inline bool MuffleActive(const MuffleState& s, uint64_t nowMs) noexcept
    {
        return s.until != 0 && nowMs < s.until;
    }

    [[nodiscard]] inline float BlastShake(float distM, bool molotov) noexcept
    {
        const float range = molotov ? 10.0f : 25.0f;
        const float peak = molotov ? 1.2f : 2.4f;
        if (!std::isfinite(distM) || distM >= range) return 0.0f;
        const float u = 1.0f - distM / range;
        return peak * u * u;
    }

    [[nodiscard]] inline float GunShake(float distM, int cls) noexcept
    {
        if (!std::isfinite(distM) || distM > 16.0f || cls < 2) return 0.0f;
        const float base = cls == 2 ? 0.9f : 0.55f;
        const float u = 1.0f - distM / 16.0f;
        return base * u * std::sqrt(u);
    }

    // ---- end-of-match mix --------------------------------------------------------

    [[nodiscard]] inline bool EndDuckActive(uint64_t elapsedMs) noexcept
    {
        return elapsedMs >= 400 && elapsedMs <= 9000;
    }

} // namespace net::audio::immersion::feel
