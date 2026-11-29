#pragma once

// Pure rules of tools/ext/weather.c: host-authoritative random blizzards on the
// winter map, the 0xAC peer pod, the 20 s strength ramp / smoothstep, the three
// blizzard render layers, the doorway-distance fog shift, the wind-direction pin
// and the storm audio-bed thresholds. No engine, file, render-setting, net or
// hook seam lives here; the guarded native owner does that.
//
// Inputs with private / generated sources are producer-fed (weather::AddOpening,
// weather::SetCameraInside, weather::AddHoldSymbol) and are also filled from the
// guarded sp_lighting bridge in weather-data.hpp when a build owns that data.
// With neither source the three fixed symbols are still pinned and the doorway
// shift stays at 0, exactly like a storm seen from the open. The region-gate /
// bed lifecycle rules are pure here; the owner installs the pinned-RVA
// safetyhook inline hooks that consume them.

#include <algorithm>
#include <cmath>
#include <cstdint>
#include <cstring>

namespace net::match::weather::core {

    // ext MSG_WEATHER, pinned to the exact byte for cutover interop.
    inline constexpr uint8_t  kMsg       = 0xAC;
    inline constexpr uint8_t  kVersion   = 1;
    inline constexpr uint8_t  kBroadcast = 0xff;
    inline constexpr uint8_t  kPodBytes  = 4;      // [u8 ver][u8 on][u16 strength*10000]

    inline constexpr float    kRampS      = 20.0f;
    inline constexpr uint32_t kFirstMin   = 90;
    inline constexpr uint32_t kFirstMax   = 300;
    inline constexpr uint32_t kGapMin     = 150;
    inline constexpr uint32_t kGapMax     = 360;
    inline constexpr uint32_t kHoldMin    = 60;
    inline constexpr uint32_t kHoldMax    = 120;
    inline constexpr uint32_t kMaxStorms  = 2;
    inline constexpr uint32_t kSecondRoll = 70;    // wx_rand(0,99) < 70
    inline constexpr uint64_t kSendMs     = 1000;
    inline constexpr uint64_t kStaleMs    = 10000; // client: host silent 10 s -> clear sky
    inline constexpr float    kQuietEps   = 0.001f;
    inline constexpr float    kPodScale   = 10000.0f;

    inline constexpr const char* kWinterMap = "Supermarket";
    inline constexpr const char* kForce     = "t2r-weather-force.txt";
    inline constexpr const char* kOff       = "t2r-no-weather.txt";
    inline constexpr const char* kLinear    = "t2r-weather-linear.txt";
    inline constexpr const char* kLayerFile = "t2r-weather-layers.txt";
    inline constexpr const char* kNoAudio   = "t2r-no-weather-audio.txt";
    inline constexpr const char* kNoBedFade = "t2r-no-bed-fade.txt";
    inline constexpr const char* kGate      = "t2r-weather-gate.txt";
    inline constexpr const char* kIndoor    = "t2r-weather-indoor.txt";
    inline constexpr const char* kDirPin    = "t2r-weather-dirpin.txt";

    // ext's persistent wind pin (wx wind): x=1, z=0 every 2 s on the blizzard /
    // cloudy / base symbols (plus the private g_spl_hold list, fed by the owner).
    inline constexpr uint64_t kDirPinEveryMs = 2000;
    inline constexpr float    kDirXVal = 1.0f;
    inline constexpr float    kDirZVal = 0.0f;

    // ext's door geometry: opened doorway AABBs {min[3], max[3]}, nearest one to
    // the camera while inside; camera position comes from the native render camera.
    inline constexpr int kMaxOpenings = 64;

    // SP interior volumes (sp_lighting.h SplVol): convex half-spaces
    // n.x * p.x + n.y * p.y + n.z * p.z <= d, at most eight faces each.
    inline constexpr int kMaxFaces   = 8;
    inline constexpr int kMaxVolumes = 16;

    struct Volume {
        int   nface = 0;
        float face[kMaxFaces][4]{};
    };

    struct Layer {
        const char* sym;
        int         prio;
    };
    // SP's task-gated patrol regions, applied here with the per-frame native
    // override-render-settings (0 = blizzard, 1 = height, 2 = cloth wind).
    inline constexpr Layer kLayers[3] = {
        {"*pat-rs-pat-forest-blizzard*", 300},
        {"*pat-rs-pat-forest-blizzard-height*", 350},
        {"*pat-rs-pat-forest-blizzard-cloth-wind*", 5},
    };
    inline constexpr int kDefaultMask = 0x7;

    // Camera-distance keys moved out by the doorway distance (ext WX_DIST).
    // Applied to kLayers[0].sym, stock + d, only when d actually changes.
    struct DistKey {
        const char* key;
        float       stock;
    };
    inline constexpr float kOpenSlew = 12.0f;     // m/s
    inline constexpr DistKey kDist[7] = {
        {"new-volumetrics:fog-start-distance", 3.0f},
        {"new-volumetrics:layer-fog-0:fog-horizontal-end-dist", 50.0f},
        {"new-volumetrics:sky-fog-horizontal-start-dist", 15.0f},
        {"new-volumetrics:sky-fog-horizontal-end-dist", 400.0f},
        {"fog:distance-start", -91.0f},
        {"post:dof-focus-plane-dist", 14.0f},
        {"misc:far-cull-distance", 100.0f},
    };

    // Wind-direction pin: the ext pins x=1, z=0 on these three symbols every 2 s.
    // The private camera-hold symbols are an owner-side producer seam.
    inline constexpr const char* kDirSymbols[3] = {
        "*pat-rs-pat-forest-blizzard*",
        "*pat-rs-pat-cloudy*",
        "*pat-rs-pat*",
    };
    inline constexpr const char* kDirX = "wind:joint-wind-direction-x";
    inline constexpr const char* kDirZ = "wind:joint-wind-direction-z";

    // Storm wind-bed thresholds (ext WXA_ON / WXA_OFF_FALL) and the exact region
    // name prefixes the ext classifies as class 1 (middle wind) / class 2
    // (blizzard). Anything else keeps the engine's own task-gated answer.
    inline constexpr float kBedOn[2]      = {0.03f, 0.06f};  // middle, blizzard
    inline constexpr float kBedOffFall[2] = {0.30f, 0.30f};
    inline constexpr float kBedEps        = 1e-5f;
    inline constexpr const char* kBedNames[2] = {"middle wind", "blizzard"};
    inline constexpr const char* kNoAudioName = "t2r-no-weather-audio.txt";
    inline constexpr float    kFadeS       = 1.5f;   // ext WXA_FADE
    inline constexpr float    kStormFadeS  = 6.0f;   // ext WXA_STORM_FADE
    inline constexpr float    kFadeStormEnv = 0.9f;  // class bed uses storm fade below env
    inline constexpr uint64_t kKillExtraMs = 150;    // ext: kill after fade + 0.15 s
    inline constexpr uint64_t kAuxMagic = 0x01386ce5b3a92451ULL; // ext SfxProcess aux

    inline constexpr const char* kMidNames[] = {
        "env-pat-ride-middle-ext", "amb-pat-ride-middle-wind-bleed-",
        "amb-pat-ride-middle-wind-and-tree-bleed-",
        "amb-pat-ride-middle-wind-whistle-int-",
        "emt-pat-ride-middle-pine-tree-movement-lp-",
        "emt-quad-pat-ride-middle-pine-tree-movement-quad-lp-",
        "emt-pat-wood-window-rattle-cone-", "emt-pat-metal-fence-rattle-lp-",
        "emt-pat-razor-wire-movement-lp-", "emt-pat-wood-structure-ticks-lp-",
        "emt-pat-metal-vessel-ticks-lp-",
        "emt-pat-metal-thin-office-ceiling-a-interior-lp-",
    };
    inline constexpr const char* kBlzNames[] = {"env-pat-ride-blizzard-ext"};

    // An opened doorway AABB: {min x/y/z, max x/y/z} in world metres. Registered
    // by the owner from private sp_lighting / sp_maps data when it is available.
    struct Opening { float box[6]; };

    // sp_lighting.h's SplOpen boxes are [x0, x1, y0, y1, z0, z1]; the doorway
    // distance works on {min xyz, max xyz}. Convert without trusting the source
    // ordering beyond the documented layout.
    [[nodiscard]] inline Opening FromSpBox(const float sp[6]) noexcept
    {
        Opening o{};
        if (sp) {
            o.box[0] = sp[0]; o.box[1] = sp[2]; o.box[2] = sp[4];
            o.box[3] = sp[1]; o.box[4] = sp[3]; o.box[5] = sp[5];
        }
        return o;
    }

    // ext imm_spl_hit(sm, cp, 0, 0): inside any convex volume means inside the
    // SP interior. A volume with no faces is never a hit.
    [[nodiscard]] inline bool InVolume(const Volume& v, const float p[3]) noexcept
    {
        if (!p || v.nface <= 0 || v.nface > kMaxFaces)
            return false;
        for (int f = 0; f < v.nface; ++f) {
            const float* n = v.face[f];
            if (n[0] * p[0] + n[1] * p[1] + n[2] * p[2] > n[3])
                return false;
        }
        return true;
    }

    [[nodiscard]] inline bool InsideVolumes(const Volume* vols, int n,
                                            const float p[3]) noexcept
    {
        if (!vols || !p)
            return false;
        for (int i = 0; i < n; ++i)
            if (InVolume(vols[i], p))
                return true;
        return false;
    }

    struct State {
        float    env = 0.0f;          // ramped storm strength (the wire target is hostTgt)
        float    hostTgt = 0.0f;      // last host pod value
        uint64_t hostAt = 0;          // last pod receipt (0 = never)
        uint64_t lastMs = 0;          // ramp dt stamp
        bool     haveMs = false;
        uint64_t lastSend = 0;        // host 1 s pod cadence
        uint32_t nstorm = 0;          // storms completed (max 2)
        bool     planned = false;
        uint64_t t0 = 0;
        uint64_t nextOn = 0;
        uint64_t nextOff = 0;
        uint32_t rng = 0;
        float    door = 0.0f;         // slewed doorway distance written to the fog keys
        float    shifted = 0.0f;      // last distance written (ShiftNeeded gate)
        bool     camInside = false;   // producer-fed interior test (ext g_imm_cam_in)
        bool     camJump = false;     // producer-fed teleport / spawn flag
        uint64_t dirAt = 0;           // last wind pin (2 s cadence)
        Opening  openings[kMaxOpenings]{};
        int      nOpenings = 0;
    };

    inline void Reset(State& s) noexcept { s = State{}; }

    // Producer seams for the private interior/opening data. With no producer,
    // DoorDistance() is 0 (the open-air case) and the stock distances stay put.
    inline bool AddOpening(State& s, const float box[6]) noexcept
    {
        if (!box || s.nOpenings >= kMaxOpenings)
            return false;
        for (int a = 0; a < 3; ++a) {
            const float lo = box[a], hi = box[3 + a];
            if (!std::isfinite(lo) || !std::isfinite(hi) || lo > hi)
                return false;
        }
        std::memcpy(s.openings[s.nOpenings].box, box, sizeof s.openings[0].box);
        ++s.nOpenings;
        return true;
    }

    inline void ClearOpenings(State& s) noexcept { s.nOpenings = 0; }
    inline void SetInside(State& s, bool inside) noexcept { s.camInside = inside; }
    inline void NoteCameraJump(State& s) noexcept { s.camJump = true; }

    // ext weather_tick's doorway distance: sum the squared axis overshoot of
    // each AABB and keep the nearest. A camera inside any door box gives d = 0,
    // which is why the shift fades continuously to nothing at the threshold.
    [[nodiscard]] inline float DoorDistance(const State& s, const float cam[3]) noexcept
    {
        if (!cam || s.nOpenings <= 0)
            return 0.0f;
        float best = 1e9f;
        for (int i = 0; i < s.nOpenings; ++i) {
            const float* b = s.openings[i].box;
            float q = 0.0f;
            for (int a = 0; a < 3; ++a) {
                const float v = cam[a];
                const float lo = b[a], hi = b[3 + a];
                const float e = v < lo ? lo - v : v > hi ? v - hi : 0.0f;
                q += e * e;
            }
            if (q < best)
                best = q;
        }
        return best < 1e8f ? std::sqrt(best) : 0.0f;
    }

    // ext wx_rand: xorshift32, seeded from GetTickCount64() on the first call.
    // The seed is passed in so this stays pure / testable.
    inline uint32_t Next(uint32_t& rng, uint32_t seed) noexcept
    {
        uint32_t x = rng ? rng : seed;
        x ^= x << 13;
        x ^= x >> 17;
        x ^= x << 5;
        rng = x;
        return x;
    }

    inline uint32_t Rand(uint32_t& rng, uint32_t seed, uint32_t lo, uint32_t hi) noexcept
    {
        if (hi < lo)
            return lo;
        return lo + Next(rng, seed) % (hi - lo + 1u);
    }

    // ext wx_send / wx_recv: [1][on][u16 strength*10000], little-endian u16.
    inline void Encode(uint8_t out[kPodBytes], float tgt) noexcept
    {
        const float v = std::clamp(tgt, 0.0f, 1.0f);
        const uint16_t s = static_cast<uint16_t>(v * kPodScale + 0.5f);
        out[0] = kVersion;
        out[1] = v > 0.0f ? 1u : 0u;
        out[2] = static_cast<uint8_t>(s & 0xffu);
        out[3] = static_cast<uint8_t>((s >> 8) & 0xffu);
    }

    // Returns false for a short pod or an unknown version. `on == 0` is a hard
    // clear even when the u16 carries a stale value (ext wx_recv).
    [[nodiscard]] inline bool Decode(const uint8_t* buf, uint64_t len, float& out) noexcept
    {
        if (!buf || len < kPodBytes || buf[0] != kVersion)
            return false;
        const uint16_t s = static_cast<uint16_t>(buf[2] | (static_cast<uint16_t>(buf[3]) << 8));
        const float v = buf[1] ? static_cast<float>(s) / kPodScale : 0.0f;
        out = std::clamp(v, 0.0f, 1.0f);
        return true;
    }

    inline void Receive(State& s, uint64_t now, float v) noexcept
    {
        s.hostTgt = std::clamp(v, 0.0f, 1.0f);
        s.hostAt = now;
    }

    [[nodiscard]] inline float ClientTarget(const State& s, uint64_t now) noexcept
    {
        return s.hostAt != 0 && now - s.hostAt < kStaleMs ? s.hostTgt : 0.0f;
    }

    // ext's host planner: roll storm 1 on the first tick, then at most one more
    // (70 % chance) after each storm ends. Returns the current strength target;
    // `send` says the 1 s pod is due. `seed` is only used while rng is zero.
    inline float HostTarget(State& s, uint64_t now, uint32_t seed, bool& send) noexcept
    {
        if (!s.planned) {
            s.planned = true;
            s.t0 = now;
            s.nstorm = 0;
            s.nextOn = now + 1000ull * Rand(s.rng, seed, kFirstMin, kFirstMax);
            s.nextOff = s.nextOn + 1000ull * (static_cast<uint64_t>(kRampS)
                + Rand(s.rng, seed, kHoldMin, kHoldMax));
        }
        float tgt = 0.0f;
        if (s.nextOn != 0 && now >= s.nextOn && now < s.nextOff) {
            tgt = 1.0f;
        } else if (s.nextOn != 0 && now >= s.nextOff) {
            ++s.nstorm;
            if (s.nstorm < kMaxStorms && Rand(s.rng, seed, 0, 99) < kSecondRoll) {
                s.nextOn = now + 1000ull * (static_cast<uint64_t>(kRampS)
                    + Rand(s.rng, seed, kGapMin, kGapMax));
                s.nextOff = s.nextOn + 1000ull * (static_cast<uint64_t>(kRampS)
                    + Rand(s.rng, seed, kHoldMin, kHoldMax));
            } else {
                s.nextOn = 0;
            }
        }
        send = s.lastSend == 0 || now - s.lastSend >= kSendMs;
        if (send)
            s.lastSend = now;
        return tgt;
    }

    // ext weather_tick's ramp: dt is capped at 500 ms, a hitch falls back to
    // 16 ms, so a storm always takes ~20 s of frame time to cross.
    inline float StepEnv(State& s, uint64_t now, float tgt) noexcept
    {
        const float dt = s.haveMs && now >= s.lastMs && now - s.lastMs < 500
                       ? static_cast<float>(now - s.lastMs) * 0.001f : 0.016f;
        s.haveMs = true;
        s.lastMs = now;
        const float step = dt / kRampS;
        const float prev = s.env;
        s.env = s.env < tgt ? (s.env + step > tgt ? tgt : s.env + step)
                            : (s.env - step < tgt ? tgt : s.env - step);
        return prev;
    }

    // Smoothstep unless t2r-weather-linear.txt exists: zero slope at both ends.
    [[nodiscard]] inline float Ease(float env, bool linear) noexcept
    {
        return linear ? env : env * env * (3.0f - 2.0f * env);
    }

    // ext's earlier camera-global gate: the first two layers scale by (1 -
    // indoor weight) when t2r-weather-gate.txt is present; cloth wind never does.
    [[nodiscard]] inline float LayerStrength(int i, float vis, float indoorWeight,
                                             bool gate) noexcept
    {
        if (i < 0 || i >= 3)
            return 0.0f;
        return i < 2 ? vis * (1.0f - (gate ? indoorWeight : 0.0f)) : vis;
    }

    // The default layer mask is 7; the file value is only a bit mask, so any
    // extra bits are ignored exactly as ext's `mask & (1 << i)` loop does.
    [[nodiscard]] inline bool LayerOn(int mask, int i) noexcept
    {
        return i >= 0 && i < 3 && (mask & (1 << i)) != 0;
    }

    // One frame's dt in seconds, with the ext's hitch / backwards-time guard.
    // Shared by the strength ramp and the doorway slew so they use the same clock.
    [[nodiscard]] inline float FrameDt(uint64_t now, uint64_t last, bool have) noexcept
    {
        return have && now >= last && now - last < 500
             ? static_cast<float>(now - last) * 0.001f : 0.016f;
    }

    [[nodiscard]] inline float SlewDoor(float cur, float target, float dt,
                                        bool jump) noexcept
    {
        if (jump || dt > 0.25f)
            return target;
        const float m = kOpenSlew * dt;
        return target > cur + m ? cur + m : target < cur - m ? cur - m : target;
    }

    // ext's 12 m/s slew towards the nearest doorway distance, snapped on a
    // camera teleport or a long hitch. A producer jump is consumed once here.
    inline float StepDoor(State& s, float target, float dt) noexcept
    {
        const bool jump = s.camJump || dt > 0.25f;
        s.camJump = false;
        s.door = SlewDoor(s.door, target, dt, jump);
        return s.door;
    }

    // The wind pin runs every 2 s, including while the sky is calm.
    [[nodiscard]] inline bool DirPinDue(const State& s, uint64_t now) noexcept
    {
        return s.dirAt == 0 || (now >= s.dirAt && now - s.dirAt >= kDirPinEveryMs);
    }
    inline void DirPinDone(State& s, uint64_t now) noexcept { s.dirAt = now; }

    struct BedState {
        bool  on[2] = {false, false};
        float prev = -1.0f;
    };

    // ext wxa_update: beds switch on as soon as the ramp starts and off at
    // 0.30 while falling, with a rising/ falling hysteresis. Returns a 2-bit
    // mask of beds now on; the region-gate hook reads b.on[] directly.
    inline int UpdateBeds(BedState& b, float env) noexcept
    {
        const bool falling = b.prev >= 0.0f && env < b.prev - kBedEps;
        b.prev = env;
        int mask = 0;
        for (int i = 0; i < 2; ++i) {
            const bool nowOn = b.on[i]
                ? (!(falling && env <= kBedOffFall[i]) && env > 0.01f)
                : (env >= kBedOn[i] && !falling);
            b.on[i] = nowOn;
            if (nowOn)
                mask |= 1 << i;
        }
        return mask;
    }

    [[nodiscard]] inline bool StartsWith(const char* s, const char* prefix) noexcept
    {
        if (!s || !prefix)
            return false;
        while (*prefix) {
            if (*s++ != *prefix++)
                return false;
        }
        return true;
    }

    // ext wxa_class: 0 = not a storm bed, 1 = middle wind (wind starts),
    // 2 = blizzard (full storm). Prefix match, middle list checked first.
    [[nodiscard]] inline int BedClass(const char* name) noexcept
    {
        if (!name)
            return 0;
        for (const char* p : kMidNames)
            if (StartsWith(name, p))
                return 1;
        for (const char* p : kBlzNames)
            if (StartsWith(name, p))
                return 2;
        return 0;
    }

    // ext wxa_gate_hook: the engine's answer always wins; while the weather is
    // live a storm bed answers "active" too, but only while its switch is on.
    [[nodiscard]] inline uint8_t GateAnswer(uint8_t engineAnswer, bool live,
                                            int cls, const bool on[2]) noexcept
    {
        if (engineAnswer || !live || cls < 1 || cls > 2)
            return engineAnswer;
        return on[cls - 1] ? 1u : engineAnswer;
    }

    // ext wxa_fade_s: a class bed follows the storm ramp (6 s) below env 0.9,
    // every other case (and opt-out) uses the 1.5 s door crossfade.
    [[nodiscard]] inline float FadeSeconds(int cls, float env) noexcept
    {
        return cls > 0 && env < kFadeStormEnv ? kStormFadeS : kFadeS;
    }

    // ext's deferred kill: fade time + 0.15 s, so the ramp finishes first.
    [[nodiscard]] inline uint64_t KillAtMs(uint64_t now, float fade) noexcept
    {
        return now + static_cast<uint64_t>(fade * 1000.0f) + kKillExtraMs;
    }

    // ext wx_shift: only rewrite the persistent distance keys when d moved by
    // >= 0.05 m, or when leaving the shifted state.
    [[nodiscard]] inline bool ShiftNeeded(float d, float shifted) noexcept
    {
        return !(std::fabs(d - shifted) < 0.05f && (d > 0.0f || shifted == 0.0f));
    }

} // namespace net::match::weather::core
