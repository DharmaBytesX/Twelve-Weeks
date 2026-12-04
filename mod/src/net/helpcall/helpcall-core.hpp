#pragma once

// Pure rules of tools/ext/helpcall.c: the ping / help-call wire, the cooldowns,
// the nearest-standing-teammate computation, and the notice text. No engine,
// network, sidecar or clock of its own.
// Tests: mod/tests/helpcall_core_test.cpp.

#include <cstdint>
#include <cstdio>
#include <cmath>

namespace net::helpcall::core {

    enum Kind : uint8_t {
        kPing = 1,   // a standing player pressed MARK on a downed teammate
        kHelp = 2,   // a downed player pressed the call button
    };

    // ext constants (ms unless noted).
    constexpr uint64_t kMarkMs  = 6000;   // marker over a pinged / calling downed teammate
    constexpr uint64_t kHelpCdMs = 9000;  // call button cooldown
    constexpr uint64_t kPingCdMs = 2500;  // one ping per target in this time
    constexpr uint64_t kFirstMs  = 1200;  // no call in the first moments of the down
    constexpr float    kRange    = 150.0f;// ping range (metres to the downed body)

    // The peer wire: [u8 kind][u8 downed slot] (2 bytes).
    struct Wire {
        uint8_t kind = 0;
        uint8_t slot = 0;
    };

    inline bool ParseWire(const uint8_t* buf, uint64_t len, Wire& out) noexcept
    {
        out = Wire{};
        if (!buf || len < 2) return false;
        out.kind = buf[0];
        out.slot = buf[1];
        return out.kind == kPing || out.kind == kHelp;
    }

    // Pure: distance between two positions (3D, like ext hc_dist).
    inline float Dist(const float* a, const float* b) noexcept
    {
        if (!a || !b) return -1.0f;
        const float dx = a[0] - b[0], dy = a[1] - b[1], dz = a[2] - b[2];
        return std::sqrt(dx * dx + dy * dy + dz * dz);
    }

    // Pure: are we the nearest standing teammate to the downed one?
    //   myDist        our distance to the downed body (< 0 = unknown)
    //   pingerDist    the pinger's distance (< 0 = no pinger / unknown)
    //   havePinger    whether pingerDist is meaningful
    //   otherDists    distances of every other standing teammate (may be null)
    //   nOthers       count of otherDists
    //   nearerThanPinger set to 1 when no standing teammate is closer than us
    //                     than the pinger is, else 0 (ext sets it unconditionally).
    // Returns 1 = we are closest, 0 = someone else is closer, -1 = positions unknown.
    inline int Closest(float myDist, float pingerDist, int havePinger,
                       int nOthers, const float* otherDists,
                       int* nearerThanPinger) noexcept
    {
        if (nearerThanPinger) *nearerThanPinger = 1;
        if (myDist < 0.0f) return -1;
        if (havePinger && pingerDist >= 0.0f && pingerDist < myDist)
            *nearerThanPinger = 0;
        for (int i = 0; i < nOthers; ++i) {
            const float d = otherDists ? otherDists[i] : -1.0f;
            if (d >= 0.0f && d < myDist) return 0;
        }
        return 1;
    }

    // Pure: build the notice text for a ping / help call.
    //   closest  1 = nobody standing is nearer than us, 0 = somebody is
    //   help     true for a help call, false for a ping
    inline void NoticeText(char* out, size_t n, const char* name, int distM,
                           int closest, bool help) noexcept
    {
        if (!out || n == 0) return;
        out[0] = 0;
        if (!name) return;
        if (distM >= 0) {
            if (closest == 1)
                std::snprintf(out, n, help ? "%s is calling for help - %d m - you're closest"
                                           : "%s needs a revive - %d m - you're closest",
                              name, distM);
            else
                std::snprintf(out, n, help ? "%s is calling for help - %d m"
                                           : "%s needs a revive - %d m",
                              name, distM);
        } else if (closest == 1) {
            std::snprintf(out, n, help ? "%s is calling for help - you're closest"
                                       : "%s needs a revive - you're closest",
                          name);
        } else {
            std::snprintf(out, n, help ? "%s is calling for help"
                                       : "%s needs a revive",
                          name);
        }
    }

    // The receive spam gate: ignore repeats of the same target within this many ms.
    constexpr uint64_t kSpamGateMs = 1500;

    // build-202 hc_beat: two quick beats then rest. t = seconds into phase 0..1; 0..1.
    inline float Beat(float t) noexcept
    {
        const float d1 = (t - 0.04f) / 0.055f, d2 = (t - 0.20f) / 0.055f;
        const float b1 = std::exp(-d1 * d1), b2 = 0.75f * std::exp(-d2 * d2);
        return b1 > b2 ? b1 : b2;
    }

} // namespace net::helpcall::core
