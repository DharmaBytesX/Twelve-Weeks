#pragma once

#include <cstdint>

// Pure core of tools/ext/revive2013.c.
namespace net::match::revive2013::core {

    inline constexpr int kMaxSpd100=160;          // RVNR_MAX_SPD 1.6 x100
    inline constexpr float kMaxSpd=1.6f;
    inline constexpr float kSkipSpd=1.3f;         // RVNR_SKIP_SPD
    inline constexpr float kTailMs=800.0f;        // RV_TAIL_MS
    inline constexpr float kMaxAnchor=3.0f;       // stale puppet anchor
    inline constexpr float kOnTop=0.2f;
    inline constexpr float kReviveSeconds=5.0f;
    inline constexpr int kSegEnter=0,kSegLoop=1,kSegFinish=2;

    // speed that ends `clipMs` in `leftMs`, x1..x1.6.
    [[nodiscard]] inline float Spd(double clipMs,double leftMs) noexcept
    { if(leftMs<1.0)return kMaxSpd; float s=(float)(clipMs/leftMs); return s<1.0f?1.0f:s>kMaxSpd?kMaxSpd:s; }

    // FINISH skip/speed. `finMs`,`maxSkipMs`.
    struct Fin { double skip=0; float speed=1.0f; float blend=0.12f; };
    [[nodiscard]] inline Fin Finish(double finMs,double leftMs,double maxSkipMs,float blend) noexcept
    { Fin f; f.speed=Spd(finMs,leftMs); if(leftMs<1.0||finMs/leftMs>kMaxSpd){ f.skip=finMs-leftMs*kSkipSpd; double mx=maxSkipMs; if(f.skip>mx)f.skip=mx; if(f.skip<0)f.skip=0; f.speed=Spd(finMs-f.skip,leftMs); if(f.skip>0&&blend<0.30f)blend=0.30f;} f.blend=blend; return f; }

} // namespace net::match::revive2013::core
