#pragma once

// Pure rules of tools/ext/voipspike.c (dev-builds-only VOIP stage-2 spike: runtime PCM through
// the game's audio engine, positional on a body joint, with reverb/occlusion/ducking/volume groups).
// Pure: PCM burst generation, cycle timing, cull-tap event logging, FNV-1a runtime hash. No engine,
// Windows, file IO, clock, or hooks live here; the native owner (voipspike.cpp) supplies those.
// Tests: none standalone (engine-bound); exercised through net/audio/voipspike.cpp when a game build
// is available. The deep sound-engine muting (snd group user scale) is a declared seam: it needs the
// settings object which this tree does not expose, so it is compiled out unless provided.

#include <cmath>
#include <cstdint>
#include <cstring>

namespace net::audio::voipspike::core {

    // ---- ext constants (ported verbatim) -------------------------------------

    inline constexpr int      VSP_RATE        = 48000;   // samples/s
    inline constexpr int      VSP_N           = VSP_RATE * 2;   // 2 s burst
    inline constexpr int      VSP_CHUNK       = 960;            // 20 ms per buffer (3 queued = 60 ms)
    inline constexpr float    VSP_RANGE       = 150.0f;         // sfx-info range raised for our burst
    inline constexpr int      VSP_GROUP       = 2;              // record +0xf "group 2" cycles
    inline constexpr const char* VSP_DEFAULT_NAME = "sfx-switchblade-unholster-grab";
    inline constexpr const char* VSP_FALLBACK     = "sfx-weapon-pistol-colt-1911-clip-eject";
    inline constexpr uint64_t VSP_CYCLE_MS    = 12000;          // cycle period
    inline constexpr uint64_t VSP_BURST_MS    = 1000;           // stage 1 -> stage 2
    inline constexpr uint64_t VSP_WAVEOUT_MS  = 6000;           // stage 2 -> stage 3
    inline constexpr int      VSP_CEV_N       = 16;             // cull event ring

    inline constexpr uint64_t kFnvOffset = 0xCBF29CE484222325ULL;
    inline constexpr uint64_t kFnvPrime  = 0x100000001B3ULL;

    // Runtime FNV-1a 64 (ext fnv64_rt): hashes runtime strings such as the sidecar sound name.
    inline uint64_t Fnv64Rt(const char* s) noexcept
    {
        uint64_t h = kFnvOffset;
        if (s)
            while (*s)
                h = kFnvPrime * (h ^ static_cast<unsigned char>(*s++));
        return h;
    }

    // ---- external-tone grain callback contract (ext vsp_desc / vsp_cb) ---------
    //
    // mode 0 = start check, 1 = give buffer (fill d->ptr/size/last/fmt/rate), 2 = release,
    // 3 = voice done. Returns 0 = ok, 1 = not ready, 2 = end.
    struct VspDesc {
        const int16_t* ptr = nullptr;
        uint32_t  size = 0;
        uint32_t  f0c = 0, f10 = 0, f14 = 0;
        uint64_t  loop = 0;
        uint32_t  last = 0, fmt = 0;
        float     rate = 0.0f;
        uint32_t  f2c = 0;
        uint64_t  f30 = 0;
    };
    using VspCb = int (*)(uint64_t, uint64_t, VspDesc*, uint32_t, uint32_t, uint8_t, int);

    // Generate the 0.15 s beep burst (600 Hz + 1.2 kHz) every 0.4 s; gaps show the reverb tail.
    // Fills `pcm[VSP_N]`; pure, no engine call.
    inline void GenBurst(int16_t pcm[VSP_N]) noexcept
    {
        for (int i = 0; i < VSP_N; ++i) {
            int ph = i % (VSP_RATE * 2 / 5);                 // 0.4 s period
            float e = ph < VSP_RATE * 3 / 20 ? 1.0f : 0.0f;  // 0.15 s on
            float t = static_cast<float>(i) / VSP_RATE;
            float v = e * 14000.0f * (std::sin(6.2831853f * 600.0f * t)
                                      + 0.4f * std::sin(6.2831853f * 1200.0f * t)) / 1.4f;
            pcm[i] = static_cast<int16_t>(v > 32767.0f ? 32767 : v < -32768.0f ? -32768 : static_cast<int>(v));
        }
    }

    // ---- spawn cull tap event (ext g_vsp_cev / vsp_cull_tap / vsp_cev_drain) -----
    //
    // clipfx's sfx_cull_log calls VspCullTap() with (code, spawnInfo+0xf8, value, limit). The tap
    // records spawn info +0x80 (the sound's sid); only our burst sid / control sid are logged.
    enum class CullCode : uint32_t { None = 0, OutOfRange = 1, OutOfHeight = 2 };

    struct CullEvent {
        bool   ready = false;
        bool   ours = false;     // burst (ours) vs control (stock)
        bool   ok = false;       // SPAWN vs REFUSED
        uint32_t code = 0;       // cull code when refused
        float  v = 0.0f, l = 0.0f;   // range / height at refusal
        float  r0 = 0.0f, h0 = 0.0f; // sfx-info range / height before our raise
    };

    class CullRing {
    public:
        // Called by clipfx's cull logger. `pp` is spawn info +0xf8; the sound sid lives at +0x80.
        void Tap(uint32_t code, const uint8_t* pp, float v, float l,
                 uint64_t burstSid, uint64_t controlSid) noexcept
        {
            if (!pp) return;
            uint64_t sid = 0;
            if (reinterpret_cast<uintptr_t>(pp + 0x80) && pp) {
                // read sid at pp+0x80 guarded by caller; here we trust pp+0x80 is readable
                std::memcpy(&sid, pp + 0x80, sizeof sid);
            }
            if (!sid || (sid != burstSid && sid != controlSid)) return;

            CullEvent& e = events_[w_++ & (VSP_CEV_N - 1)];
            e.ready = true;
            e.ours = (sid == burstSid);
            e.ok = false;            // set by the spawn hook wrapper once IsSfxParamsCulled answers
            e.code = code;
            e.v = v;
            e.l = l;
            e.r0 = -1.0f;
            e.h0 = -1.0f;
        }

        // The spawn hook wrapper records whether the spawn succeeded and the pre-raise range/height.
        // Matches the latest unresolved tap event (the cull logger sets g_tapSi just before the
        // engine calls the spawn hook, so the latest pending event is ours).
        void Record(bool ok, float r0, float h0) noexcept
        {
            for (int i = VSP_CEV_N - 1; i >= 0; --i) {
                CullEvent& e = events_[i];
                if (!e.ready || e.ok) continue;
                e.ok = ok;
                e.r0 = r0;
                e.h0 = h0;
                e.ready = false; // consumed
                return;
            }
        }

        void Drain() noexcept
        {
            for (int i = 0; i < VSP_CEV_N; ++i) {
                CullEvent& e = events_[i];
                if (!e.ready || !e.ok) continue;
                // logged by the owner (needs xlog); here just mark consumed
                e.ready = false;
            }
        }

        int Count() const noexcept
        {
            int n = 0;
            for (int i = 0; i < VSP_CEV_N; ++i) if (events_[i].ready) ++n;
            return n;
        }

    private:
        CullEvent events_[VSP_CEV_N]{};
        int w_ = 0;
    };

    // ---- cycle state ---------------------------------------------------------
    struct Cycle {
        uint64_t t0 = 0;          // cycle start (GetTickCount64)
        int      stage = 1;       // 1 control, 2 native burst, 3 waveOut copy
        int      cycle = 0;       // cycle counter
        bool     isPeer = false;  // target alternates peer / own
        uint64_t ent = 0;         // target body handle / SID_PLAYER
        int      grpWant = 0;     // record group for this burst
        int      muteGrp = -1;    // snd group user scale to mute (-1 = none)
        float    vol = 1.0f;      // this cycle's muted-slider volume
        bool     on = false;      // t2r-voip-spike.txt present
    };

    // The ext plays a 12 s cycle: control -> native burst (patched grain, PCM from callback)
    // -> waveOut copy (old route), alternating remote puppet / own body.
    inline bool CycleTime(uint64_t now, uint64_t& nextChk, Cycle& c) noexcept
    {
        if (now < nextChk) return false;
        nextChk = now + 2000;   // sidecar re-read every 2 s
        return true;
    }

} // namespace net::audio::voipspike::core
