#pragma once

#include <cstdint>

// Pure rules for tools/ext/shiv_sting.c. No engine, audio, file or clock calls:
// the native owner supplies the current time, in-match gate, mixer volume and
// voice state. Keeping these rules here lets the constants / dedupe / fades be
// tested without the game or the private PCM blobs.

namespace net::audio::shivsting::core {

    inline constexpr float    kLevel            = 0.9f;    // ext SHS_LEVEL
    inline constexpr uint64_t kDedupeMs         = 2500;    // ext SHS_DEDUPE_MS
    inline constexpr float    kDrumLevel        = 0.75f;   // ext SHD_LEVEL
    inline constexpr int      kDrumFadeMs       = 350;     // ext SHD_FADE_MS
    inline constexpr uint64_t kDrumHoldMs       = 4000;    // ext SHD_HOLD_MS
    inline constexpr int      kMatchLeaveFadeMs = 60;      // native/ext match-leave cut

    inline constexpr const char* kMusicPlaylist = "music-playlist-rogue-player-death";
    inline constexpr const char* kAlertNeedle   = "stealth-back";
    inline constexpr const char* kNoStingFlag   = "t2r-no-shiv-sting.txt";
    inline constexpr const char* kNoMusicFlag   = "t2r-no-shiv-music.txt";

    inline bool Contains(const char* name, const char* needle) noexcept
    {
        if (!name || !needle || !*needle)
            return false;
        for (const char* p = name; *p; ++p) {
            const char* a = p;
            const char* b = needle;
            while (*a && *b && *a == *b) { ++a; ++b; }
            if (!*b)
                return true;
        }
        return false;
    }

    // ext: last && now - last < SHS_DEDUPE_MS. A clock going backwards is not a
    // recent duplicate, matching the unsigned wrap in the ext's comparison.
    inline bool Dedupe(uint64_t nowMs, uint64_t lastMs) noexcept
    {
        return lastMs != 0 && nowMs >= lastMs && nowMs - lastMs < kDedupeMs;
    }

    inline uint64_t HoldUntil(uint64_t nowMs) noexcept
    {
        return nowMs + kDrumHoldMs;
    }

    // The death-sting duck uses at least the authored drum fade. Longer authored
    // fades are honoured; non-positive fades stay immediate.
    inline int DrumFadeMs(int fadeMs) noexcept
    {
        return fadeMs > 0 && fadeMs < kDrumFadeMs ? kDrumFadeMs : fadeMs;
    }

    inline float StingGain(float musicVolume) noexcept
    {
        const float v = musicVolume > 0.0f ? musicVolume : 0.0f;
        return kLevel * v;
    }

    inline float DrumGain(float musicVolume) noexcept
    {
        const float v = musicVolume > 0.0f ? musicVolume : 0.0f;
        return kDrumLevel * v;
    }

    // The ext's alert sting is loud only for a back shiv on a victim that was
    // not already stunned (g_stun_until / g_t60).
    inline bool BackAlert(const char* name, bool stunned) noexcept
    {
        return !stunned && Contains(name, kAlertNeedle);
    }

    // One take from a pool, never the same take twice in a row. The two draws
    // are supplied by the owner's RNG so this remains deterministic in tests.
    inline int Pick(int k, uint32_t r0, uint32_t r1, int prev) noexcept
    {
        if (k <= 1)
            return 0;
        int p = static_cast<int>(r0 % static_cast<uint32_t>(k));
        if (p == prev)
            p = (p + 1 + static_cast<int>(r1 % static_cast<uint32_t>(k - 1))) % k;
        return p;
    }

    inline int RemainingMs(uint64_t nowMs, uint64_t t0, int frames, int rate) noexcept
    {
        if (!t0 || frames <= 0 || rate <= 0 || nowMs < t0)
            return 0;
        const int64_t total = static_cast<int64_t>(frames) * 1000LL / rate;
        const int64_t elapsed = static_cast<int64_t>(nowMs - t0);
        const int64_t left = total - elapsed;
        return left > 0 ? static_cast<int>(left) : 0;
    }

    struct MusicStartDecision {
        bool     start     = false;  // in a live match and not deduped
        bool     deduped   = false;
        bool     notInPlay = false;
        bool     cutMusic  = false;  // cut / hold / nowatch the combat music
        bool     cutOld    = false;  // duck an already-running drum take
        bool     noVolume  = false;
        uint64_t holdUntil = 0;
        float    gain      = 0.0f;
    };

    inline MusicStartDecision MusicStart(uint64_t nowMs, uint64_t lastMs,
                                         bool inPlay, bool drumsLive,
                                         float musicVolume) noexcept
    {
        MusicStartDecision d;
        d.gain = DrumGain(musicVolume);
        d.noVolume = d.gain <= 0.0f;
        d.holdUntil = HoldUntil(nowMs);
        if (Dedupe(nowMs, lastMs)) {
            d.deduped = true;
            return d;
        }
        if (!inPlay) {
            d.notInPlay = true;
            return d;
        }
        d.start = true;
        d.cutMusic = true;
        d.cutOld = drumsLive && !d.noVolume;
        return d;
    }

    struct StingStartDecision {
        bool  start     = false;
        bool  deduped   = false;
        bool  notInPlay = false;
        bool  alert     = false;
        bool  cutStun   = false;
        bool  cutOld    = false;
        bool  noVolume  = false;
        float gain      = 0.0f;
    };

    inline StingStartDecision StingStart(uint64_t nowMs, uint64_t lastMs,
                                         bool inPlay, const char* name,
                                         bool stunned, bool stingLive,
                                         float musicVolume) noexcept
    {
        StingStartDecision d;
        d.gain = StingGain(musicVolume);
        d.noVolume = d.gain <= 0.0f;
        if (Dedupe(nowMs, lastMs)) {
            d.deduped = true;
            return d;
        }
        if (!inPlay) {
            d.notInPlay = true;
            return d;
        }
        d.start = true;
        d.alert = BackAlert(name, stunned);
        d.cutStun = true;
        d.cutOld = stingLive && !d.noVolume;
        return d;
    }

    struct CueTickDecision {
        bool forget = false;
        bool cut    = false;
        int  fadeMs = 0;
    };

    inline CueTickDecision CueTick(bool live, bool inPlay) noexcept
    {
        CueTickDecision d;
        if (!live)
            d.forget = true;
        else if (!inPlay) {
            d.cut = true;
            d.fadeMs = kMatchLeaveFadeMs;
        }
        return d;
    }

} // namespace net::audio::shivsting::core
