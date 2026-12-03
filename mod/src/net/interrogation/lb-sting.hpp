#pragma once

// Lockbox stage-stinger PCM (ext `lb_sting.h` / `lb_sting.pcm`, reference
// tools/rip_lockbox_stings.py + `lb_sting.c` `#include "lb_sting.h"` +
// `.incbin "lb_sting.pcm"`). The generated header + 16-bit mono PCM blob are
// PHYSICALLY OUT-OF-TREE in the reference tree; nothing is fabricated.
//
// Build with `-DTO1_LB_STING` and supply `lb_sting.h` + `lb_sting.pcm`
// (kinds `LBS_OURS1..LBS_OURS3`,`LBS_THEIRS1..LBS_THEIRS3`,`LBS_WARN`,
// `LBS_COUNT`, offsets `LBS_OFF`, lengths `LBS_N`, `LBS_RATE`, `LBS_NAME`,
// `lb_sting_blob`) on the include path. Without it, `LbStingPlay()` is inert.

#include <cstdint>
#include <cstddef>

#ifdef TO1_LB_STING
    #include "lb_sting.h"
    // ext `.section .rdata ... .incbin "lb_sting.pcm"`
    extern const int16_t lb_sting_blob[];
    #define TO1_LB_STING_AVAILABLE 1
#else
    #define TO1_LB_STING_AVAILABLE 0
#endif

namespace net::interrogation::lbsting {

#if TO1_LB_STING_AVAILABLE
    inline bool Available() noexcept { return true; }
    inline int  Count() noexcept { return LBS_COUNT; }
    inline int  Rate() noexcept { return LBS_RATE; }
#else
    inline bool Available() noexcept { return false; }
    inline int  Count() noexcept { return 0; }
    inline int  Rate() noexcept { return 48000; }
#endif

} // namespace net::interrogation::lbsting
