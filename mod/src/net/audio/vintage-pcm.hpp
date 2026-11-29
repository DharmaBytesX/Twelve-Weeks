#pragma once

#include "vintage-core.hpp"

#include "engine/pcm.hpp"

#include "sid/sid.hpp"

// Guarded baked-data sink for the Part I hunting-rifle gunshot. The normal owner loads
// t2r-maps/part1/p1-vintage.pcm at runtime in vintage.cpp (the launcher stages it with
// the Part I pack); this header is only for a build that bakes the same wave into a
// private generated header. Without the macro it is inert: no samples, no voices.
//
// Build with -DTO1_VINTAGE_PCM and supply a private `vintage_pcm_data.hpp` declaring
// these UNQUALIFIED names inside the already-open net::audio::vintage::pcm namespace
// (the include below is deliberately inside it, as in downed-vox-data.hpp):
//   extern const engine::pcm::Sample kVintagePcm[];   // mono s16 blob, both waves
//   inline constexpr int kVintagePcmRate = ...;       // sample rate of that blob
//   inline constexpr int kVintagePcmOwnOff = ...;     // wave 0, in samples
//   inline constexpr int kVintagePcmOwnN = ...;       // wave 0 frame count
//   inline constexpr int kVintagePcmOtherOff = ...;   // wave 1 (the positional wave)
//   inline constexpr int kVintagePcmOtherN = ...;
// A shim over the generator's T2RVPCM1 header/offsets works as-is. No private file is a
// hard build dependency; the packaged-file path in the owner needs none of these names.

#if defined(TO1_VINTAGE_PCM) && __has_include("vintage_pcm_data.hpp")
#  include "vintage_pcm_data.hpp"
#  define TO1_VINTAGE_EXTERNAL_PCM 1
#endif

namespace net::audio::vintage::pcm {

#if defined(TO1_VINTAGE_EXTERNAL_PCM)

    inline constexpr bool kHave = true;

    inline const engine::pcm::Sample* Frames(int wave) noexcept
    {
        if (wave == 0)
            return kVintagePcm + kVintagePcmOwnOff;
        if (wave == 1)
            return kVintagePcm + kVintagePcmOtherOff;
        return nullptr;
    }

    inline int FrameCount(int wave) noexcept
    {
        return wave == 0 ? kVintagePcmOwnN : wave == 1 ? kVintagePcmOtherN : 0;
    }

    inline int Rate() noexcept { return kVintagePcmRate; }

    inline bool Play(int wave, float gain, bool own, StringId64 ent) noexcept
    {
        const engine::pcm::Sample* src = Frames(wave);
        const int n = FrameCount(wave);
        if (!src || n < 2 || Rate() <= 0)
            return false;
        const engine::pcm::Voice v = own
            ? engine::pcm::Play(src, n, gain, gain, Rate())
            : engine::pcm::PlayAtEntityRange(src, n, gain, Rate(), ent,
                                             core::kShotNearM, core::kShotFarM);
        return engine::pcm::Live(v);
    }

#else

    inline constexpr bool kHave = false;

    inline const engine::pcm::Sample* Frames(int) noexcept { return nullptr; }
    inline int FrameCount(int) noexcept { return 0; }
    inline int Rate() noexcept { return 0; }
    inline bool Play(int, float, bool, StringId64) noexcept { return false; }

#endif

} // namespace net::audio::vintage::pcm
