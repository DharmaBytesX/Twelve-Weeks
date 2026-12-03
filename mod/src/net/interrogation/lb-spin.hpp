#pragma once

// 2013 safe-lock-spin world sound (ext `safe_lock_spin.pcm`, mono s16 48 kHz,
// `LB_SPIN_N 32256`, `lb_spin_blob`, `.incbin`, `lb_spin_at` ->
// `pcm_play_at_range(...,0.6,48000,lb,6.0,35.0)`). The PCM blob is PHYSICALLY
// OUT-OF-TREE; nothing is fabricated.
//
// Build with `-DTO1_LB_SPIN` and provide `safe_lock_spin.pcm`. Without it,
// `SpinBlob()` is null and `LbSpinAt()` is inert. Native sink: engine::pcm::PlayAtRange.

#include <cstdint>

#ifdef TO1_LB_SPIN
    extern const int16_t lb_spin_blob[];
    #define TO1_LB_SPIN_AVAILABLE 1
#else
    #define TO1_LB_SPIN_AVAILABLE 0
#endif

namespace net::interrogation::lbspin {

    inline constexpr int kSamples = 32256;   // ext LB_SPIN_N (0.67 s @48kHz mono s16)
    inline constexpr int kRate    = 48000;
    inline constexpr float kGain  = 0.6f, kNear = 6.0f, kFar = 35.0f, kYOffset = 0.8f;

    inline bool Available() noexcept
    {
#if TO1_LB_SPIN_AVAILABLE
        return true;
#else
        return false;
#endif
    }
    inline const int16_t* Blob() noexcept
    {
#if TO1_LB_SPIN_AVAILABLE
        return lb_spin_blob;
#else
        return nullptr;
#endif
    }

} // namespace net::interrogation::lbspin
