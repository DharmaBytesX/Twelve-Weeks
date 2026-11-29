#pragma once

// Guarded private PCM sink for the SP heartbeat / tinnitus (tools/ext/immersion.c's
// sp_hud_audio.h / sp_hud_audio.pcm, the SH_* waves). The wave table is game-derived
// and does not ship here, so all playback lives in this header behind
// TO1_SP_HUD_PCM, exactly like near-miss-pcm.hpp / sendoff-pcm.hpp.
//
// Build with -DTO1_SP_HUD_PCM and supply a private
// net/audio/sp_hud_audio_data.hpp declaring these UNQUALIFIED names. The header is
// included below from inside the already-open `pcm` namespace, so it must NOT wrap
// them in another namespace:
//   extern const engine::pcm::Sample kBlob[];    // heartbeat then tinnitus, back to back
//   inline constexpr int kHeartOff, kHeartLen;   // ext SH_HB_N / SH_BEAT_N
//   inline constexpr int kTinOff,   kTinLen;     // ext SH_TN_N
//   inline constexpr int kRate;                  // ext SH_RATE
//
// Without the macro the sink is inert: all timer / gain / hysteresis rules in
// immersion-feel-core.hpp still run and are covered by the standalone test, but no
// voice is produced and no tinnitus cooldown is armed by an inaudible tone.

#include "engine/pcm.hpp"

namespace net::audio::immersion::pcm {

#if defined(TO1_SP_HUD_PCM)
#  include "sp_hud_audio_data.hpp"

    inline constexpr bool kHave = true;

    inline bool PlayHeart(float gain, engine::pcm::Voice& out)
    {
        out = engine::pcm::Play(kBlob + kHeartOff, kHeartLen, gain, gain, kRate);
        return engine::pcm::Live(out);
    }

    inline bool PlayTinnitus(float gain, engine::pcm::Voice& out)
    {
        out = engine::pcm::Play(kBlob + kTinOff, kTinLen, gain, gain, kRate);
        return engine::pcm::Live(out);
    }

#else

    inline constexpr bool kHave = false;

    inline bool PlayHeart(float, engine::pcm::Voice&) { return false; }
    inline bool PlayTinnitus(float, engine::pcm::Voice&) { return false; }

#endif

} // namespace net::audio::immersion::pcm
