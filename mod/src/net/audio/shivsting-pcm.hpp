#pragma once

#include "engine/pcm.hpp"

#include <cstdint>

// Private PCM guard for tools/ext/shiv_sting.c. The baseline build has no
// shiv_sting.pcm / shiv_drums.pcm data, so every accessor is an inert no-op.
//
// New builds define TO1_SHIV_STING_PCM and supply
// `shiv_sting_pcm_data.hpp`, a private header which defines these accessors in
// namespace net::audio::shivsting::pcm:
//   StingLeft/Right(cue), StingFrames(cue), StingRate(cue), StingK(), StingName(cue),
//   DrumLeft/Right(pick), DrumFrames(pick), DrumRate(), DrumK(), DrumName(pick).
// Legacy builds which still pass T2R_DATA_SHIV_STING / T2R_DATA_SHIV_DRUMS and
// the generated shiv_sting.h / shiv_drums.h keep working through the wrappers
// below. No private header is a hard build or runtime dependency.

#if defined(TO1_SHIV_STING_PCM) && __has_include("shiv_sting_pcm_data.hpp")
#include "shiv_sting_pcm_data.hpp"
#define TO1_SHIVSTING_EXTERNAL_PCM 1

#elif defined(T2R_DATA_SHIV_STING) && __has_include("shiv_sting.h")
#include "shiv_sting.h"     // generated (private): shs_blob, SHS_OFF, SHS_LEN, SHS_RATES, SHS_K, SHS_NAME
#define TO1_SHIVSTING_LEGACY_STING 1
#endif

#if !defined(TO1_SHIVSTING_EXTERNAL_PCM) && defined(T2R_DATA_SHIV_DRUMS) && __has_include("shiv_drums.h")
#include "shiv_drums.h"     // generated (private): shd_blob, SHD_OFF, SHD_LEN, SHD_RATE, SHD_K
#define TO1_SHIVSTING_LEGACY_DRUMS 1
#endif

namespace net::audio::shivsting::pcm {

#if defined(TO1_SHIVSTING_EXTERNAL_PCM)

    inline constexpr bool kHaveSting = true;
    inline constexpr bool kHaveDrums  = true;

#else

#if defined(TO1_SHIVSTING_LEGACY_STING)
    inline constexpr bool kHaveSting = true;
#else
    inline constexpr bool kHaveSting = false;
#endif
#if defined(TO1_SHIVSTING_LEGACY_DRUMS)
    inline constexpr bool kHaveDrums = true;
#else
    inline constexpr bool kHaveDrums = false;
#endif

#if defined(TO1_SHIVSTING_LEGACY_STING)
    inline const engine::pcm::Sample* StingLeft(int cue) noexcept
    {
        return reinterpret_cast<const engine::pcm::Sample*>(shs_blob) + SHS_OFF[cue];
    }
    inline const engine::pcm::Sample* StingRight(int cue) noexcept
    {
        return StingLeft(cue) + SHS_LEN[cue];
    }
    inline int StingFrames(int cue) noexcept { return SHS_LEN[cue]; }
    inline int StingRate(int cue) noexcept { return SHS_RATES[cue]; }
    inline int StingK() noexcept { return SHS_K; }
    inline const char* StingName(int cue) noexcept { return SHS_NAME[cue]; }
#else
    inline const engine::pcm::Sample* StingLeft(int) noexcept { return nullptr; }
    inline const engine::pcm::Sample* StingRight(int) noexcept { return nullptr; }
    inline int StingFrames(int) noexcept { return 0; }
    inline int StingRate(int) noexcept { return 0; }
    inline int StingK() noexcept { return 0; }
    inline const char* StingName(int) noexcept { return "?"; }
#endif

#if defined(TO1_SHIVSTING_LEGACY_DRUMS)
    inline const engine::pcm::Sample* DrumLeft(int pick) noexcept
    {
        return reinterpret_cast<const engine::pcm::Sample*>(shd_blob) + SHD_OFF[pick];
    }
    inline const engine::pcm::Sample* DrumRight(int pick) noexcept
    {
        return DrumLeft(pick) + SHD_LEN[pick];
    }
    inline int DrumFrames(int pick) noexcept { return SHD_LEN[pick]; }
    inline int DrumRate() noexcept { return SHD_RATE; }
    inline int DrumK() noexcept { return SHD_K; }
    inline const char* DrumName(int) noexcept { return "drums"; }
#else
    inline const engine::pcm::Sample* DrumLeft(int) noexcept { return nullptr; }
    inline const engine::pcm::Sample* DrumRight(int) noexcept { return nullptr; }
    inline int DrumFrames(int) noexcept { return 0; }
    inline int DrumRate() noexcept { return 0; }
    inline int DrumK() noexcept { return 0; }
    inline const char* DrumName(int) noexcept { return "?"; }
#endif

#endif // TO1_SHIVSTING_EXTERNAL_PCM

    inline bool PlaySting(int cue, float gain,
                          engine::pcm::Voice& l, engine::pcm::Voice& r)
    {
        const int n = StingFrames(cue);
        const int rate = StingRate(cue);
        if (!kHaveSting || n <= 0 || rate <= 0)
            return false;
        return engine::pcm::PlayStereoRaw(StingLeft(cue), StingRight(cue),
                                          n, gain, rate, l, r);
    }

    inline bool PlayDrums(int pick, float gain,
                          engine::pcm::Voice& l, engine::pcm::Voice& r)
    {
        const int n = DrumFrames(pick);
        const int rate = DrumRate();
        if (!kHaveDrums || n <= 0 || rate <= 0)
            return false;
        return engine::pcm::PlayStereoRaw(DrumLeft(pick), DrumRight(pick),
                                          n, gain, rate, l, r);
    }

} // namespace net::audio::shivsting::pcm
