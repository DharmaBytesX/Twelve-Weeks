#pragma once

// Pure rules of tools/ext/immersion.c's SP breath / effort voice pass. No engine,
// audio, file or network seam lives here: the native owner supplies the sampled
// world state and a `say` sink, and this core owns the timings / hysteresis /
// first-accepted-line memory. Nothing on the wire is produced (local only).

#include <array>
#include <cmath>
#include <cstdint>

namespace net::audio::immersion::core {

    inline constexpr uint64_t kGapMs = 2600;
    inline constexpr int kKinds = 6;

    enum Kind : int {
        kSprint = 0,
        kWound  = 1,
        kHeal   = 2,
        kStealth = 3,
        kThrow  = 4,
        kHeart  = 5,
    };

    inline constexpr std::array<const char*, kKinds> kSwitch = {
        "t2r-no-sprint-breath.txt", "t2r-no-wounded-breath.txt",
        "t2r-no-heal-breath.txt", "t2r-no-stealth-breath.txt",
        "t2r-no-throw-effort.txt", "t2r-no-heartbeat.txt",
    };

    inline constexpr const char* kSprintRecover1 = "vox-eff-gen-breath-sprint-recover-1";
    inline constexpr const char* kSprintRecover2 = "vox-eff-gen-breath-sprint-recover-2";
    inline constexpr const char* kSprintExhausted = "vox-eff-gen-breath-exhausted-recover";
    inline constexpr const char* kHealCombat = "vox-eff-gen-breath-heal-finish-combat";
    inline constexpr const char* kHealCalm = "vox-eff-gen-breath-heal-finish";
    inline constexpr const char* kWoundMoving = "vox-eff-gen-breath-fight-injured";
    inline constexpr const char* kWoundIdle = "vox-eff-gen-breath-idle-sore";
    inline constexpr const char* kStealthClosed = "vox-eff-gen-breath-stealth-mouth-closed";
    inline constexpr const char* kStealthOpen = "vox-eff-gen-breath-stealth-mouth-open";
    inline constexpr const char* kThrowSmall = "vox-eff-gen-effort-sml";
    inline constexpr const char* kThrowMedium = "vox-eff-gen-effort-med";

    // The ext's `say(ent, event, 2, 0)` result. A refused event is ~0ULL; any
    // other answer means the line was accepted and consumes the shared gap.
    struct Sink {
        virtual ~Sink() = default;
        virtual bool TrySay(const char* event) noexcept = 0;
    };

    struct State {
        uint64_t lastMs = 0;
        uint64_t lastPollMs = 0;
        uint64_t sprintSince = 0;
        uint64_t stillSince = 0;
        uint64_t nextWound = 0;
        uint64_t nextStealth = 0;
        uint64_t throwSeen = 0;
        float prevHp = -1.0f;
        float lastX = 0.0f;
        float lastZ = 0.0f;
        int  wasSprint = 0;
        int  havePos = 0;
        int  hpLow = 0;
        int  sprintFlip = 0;
        int  stealthFlip = 0;
        int  pick[kKinds] = {-1, -1, -1, -1, -1, -1};
        bool dead[kKinds] = {};
        uint32_t rng = 0;

        void Seed(uint64_t nowMs) noexcept
        {
            uint32_t x = static_cast<uint32_t>(nowMs * 2654435761u);
            rng = x ? x : 0x9E3779B9u;
        }

        uint32_t Next() noexcept
        {
            uint32_t x = rng ? rng : 0x9E3779B9u;
            x ^= x << 13;
            x ^= x >> 17;
            x ^= x << 5;
            rng = x;
            return x;
        }

        uint32_t Rand(uint32_t span) noexcept
        {
            return span ? Next() % span : 0;
        }
    };

    struct Inputs {
        uint64_t nowMs = 0;
        bool     live = false;
        bool     sprinting = false;
        float    hp = 0.0f;
        float    maxHp = 100.0f;
        bool     havePos = false;
        float    x = 0.0f;
        float    z = 0.0f;
        bool     hidden = false;       // crouched or prone (the engine's stance answers)
        uint64_t ownThrowMs = 0;      // stamped by the owner's own-throw producer
        bool     female = false;      // ext skips every generic line on a female look
        bool     enabled[kKinds] = {true, true, true, true, true, true};
    };

    inline void Reset(State& s) noexcept
    {
        s = State{};
    }

    // First accepted line wins; a remembered take is retried first and forgotten
    // if the engine refuses it. Forced lines (heal / throw) ignore the shared gap.
    inline bool Say(State& s, Kind k, const char* const* events, int n,
                    bool force, uint64_t nowMs, Sink& sink) noexcept
    {
        if (k < 0 || k >= kKinds || !events || n <= 0)
            return false;
        if (s.dead[k])
            return false;
        if (!force && s.lastMs != 0 && nowMs - s.lastMs < kGapMs)
            return false;

        const int start = s.pick[k] >= 0 ? s.pick[k] : 0;
        for (int i = start; i < n; ++i) {
            if (sink.TrySay(events[i])) {
                s.pick[k] = i;
                s.lastMs = nowMs;
                return true;
            }
            if (s.pick[k] >= 0) {
                s.pick[k] = -1;
                return false;
            }
        }
        s.dead[k] = true;
        return false;
    }

    // One 100 ms poll of the ext's six-branch state machine. Returns true when a
    // voice was accepted this poll (for owner logging only).
    inline bool Poll(State& s, const Inputs& in, Sink& sink) noexcept
    {
        if (!in.live) {
            s.sprintSince = 0;
            s.stillSince = 0;
            s.wasSprint = 0;
            s.prevHp = -1.0f;
            s.hpLow = 0;
            return false;
        }
        if (s.lastPollMs != 0 && in.nowMs - s.lastPollMs < 100)
            return false;
        s.lastPollMs = in.nowMs;
        if (s.rng == 0)
            s.Seed(in.nowMs);
        if (in.female)
            return false;

        bool played = false;

        // Sprint pant plays on the STOP, after at least 3.5 s of running.
        if (in.sprinting) {
            if (s.sprintSince == 0)
                s.sprintSince = in.nowMs;
            s.wasSprint = 1;
        } else if (s.wasSprint) {
            if (s.sprintSince != 0 && in.nowMs - s.sprintSince >= 3500 && in.enabled[kSprint]) {
                const char* pair[2] = {
                    (s.sprintFlip++ & 1) ? kSprintRecover2 : kSprintRecover1,
                    kSprintExhausted,
                };
                played = Say(s, kSprint, pair, 2, false, in.nowMs, sink) || played;
            }
            s.wasSprint = 0;
            s.sprintSince = 0;
        }

        const float mx = in.maxHp > 10.0f ? in.maxHp : 100.0f;
        if (in.hp > 0.0f) {
            // A heal lands as one big step; slow regen never triggers the exhale.
            if (s.prevHp >= 0.0f && in.hp - s.prevHp > mx * 0.25f && in.enabled[kHeal]) {
                const char* pair[2] = {kHealCombat, kHealCalm};
                played = Say(s, kHeal, pair, 2, true, in.nowMs, sink) || played;
            }
            s.prevHp = in.hp;

            if (in.hp <= mx * 0.30f) {
                if (!s.hpLow) {
                    s.hpLow = 1;
                    s.nextWound = in.nowMs + 1500;
                }
            } else if (in.hp > mx * 0.40f) {
                s.hpLow = 0;
            }
            if (s.hpLow && in.nowMs >= s.nextWound && in.enabled[kWound]) {
                const char* moving[2] = {kWoundMoving, kWoundIdle};
                const char* idle[2] = {kWoundIdle, kWoundMoving};
                const char* const* pair = in.sprinting ? moving : idle;
                if (Say(s, kWound, pair, 2, false, in.nowMs, sink)) {
                    s.nextWound = in.nowMs + 5500 + s.Rand(3500);
                    played = true;
                } else {
                    s.nextWound = in.nowMs + 1000;
                }
            }
        }

        // Crouched / prone and less than 0.05 m of XZ movement over the poll.
        bool still = false;
        if (in.havePos && std::isfinite(in.x) && std::isfinite(in.z)) {
            if (s.havePos) {
                const float dx = in.x - s.lastX, dz = in.z - s.lastZ;
                still = dx * dx + dz * dz < 0.05f * 0.05f;
            }
            s.lastX = in.x;
            s.lastZ = in.z;
            s.havePos = 1;
        }
        if (still && in.hidden) {
            if (s.stillSince == 0) {
                s.stillSince = in.nowMs;
                s.nextStealth = in.nowMs + 2500 + s.Rand(2500);
            }
            if (in.nowMs >= s.nextStealth && in.enabled[kStealth]) {
                const char* pair[2] = {
                    (s.stealthFlip++ & 1) ? kStealthOpen : kStealthClosed,
                    (s.stealthFlip & 1) ? kStealthOpen : kStealthClosed,
                };
                played = Say(s, kStealth, pair, 2, false, in.nowMs, sink) || played;
                s.nextStealth = in.nowMs + 7000 + s.Rand(5000);
            }
        } else {
            s.stillSince = 0;
        }

        // Our own throw is a rising stamp from the native throw producer.
        if (in.ownThrowMs != 0 && in.ownThrowMs != s.throwSeen) {
            s.throwSeen = in.ownThrowMs;
            if (in.nowMs - in.ownThrowMs < 400 && in.enabled[kThrow]) {
                const char* pair[2] = {kThrowSmall, kThrowMedium};
                played = Say(s, kThrow, pair, 2, true, in.nowMs, sink) || played;
            }
        }
        return played;
    }

} // namespace net::audio::immersion::core
