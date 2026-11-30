// Standalone harness for the pure 2013 Explosive Bow / Launcher core
// (no game headers / no Windows):
//   g++ -std=c++17 -Wall -Wextra -Werror -pedantic -I mod/src/net/match
//       mod/tests/expbow2013_core_test.cpp -o /tmp/expbow2013_core_test && /tmp/expbow2013_core_test
//
// Covers tools/ext/expbow2013.c's burst wire, rate / duplicate filter, damage
// base rule and unwound-arrow detonation state. The runtime module
// (expbow2013.cpp) is checked by a syntax compile; only the pure core runs here.

#include "expbow2013-core.hpp"

#include <cmath>
#include <cstdint>
#include <cstdio>
#include <cstring>
#include <limits>

namespace {

    using namespace net::match::expbow2013::core;

    int fails = 0;
    void Check(bool ok, const char* what)
    {
        std::printf("%s %s\n", ok ? "ok  " : "FAIL", what);
        if (!ok)
            ++fails;
    }

    void ConstantsTests()
    {
        Check(kMsgBurst == 0x7B && std::strcmp(kCarrier, "pipe-bomb-manny") == 0,
              "message id and burst carrier");
        Check(kBaseHp == 100.0f && kLauncherR1 == 3.25f && kLauncherR2 == 5.0f
              && kLauncherM1 == 0.55f && kLauncherM2 == 0.30f,
              "2013 Launcher ring radii and multipliers");
    }

    void WireTests()
    {
        const Burst b{ { 1.5f, -2.25f, 3.5f }, true };
        uint8_t out[kBurstLen] = {};
        EncodeBurst(b, out);
        Check(out[0] == 0 && out[1] == 0 && out[2] == 0xc0 && out[3] == 0x3f,
              "first coordinate is a little-endian f32");
        Check(out[4] == 0 && out[5] == 0 && out[6] == 0x10 && out[7] == 0xc0,
              "second coordinate is a little-endian f32");
        Check(out[8] == 0 && out[9] == 0 && out[10] == 0x60 && out[11] == 0x40,
              "third coordinate is a little-endian f32");
        Check(out[12] == 1, "byte 12 marks the Launcher");

        Burst d{};
        Check(DecodeBurst(out, sizeof out, d) && d.launcher
              && d.pos[0] == 1.5f && d.pos[1] == -2.25f && d.pos[2] == 3.5f,
              "decode a current burst");

        uint8_t legacy[kBurstLegacyLen] = {};
        EncodeBurstLegacy(b, legacy);
        Check(DecodeBurst(legacy, sizeof legacy, d) && !d.launcher
              && d.pos[0] == 1.5f && d.pos[2] == 3.5f,
              "the 12-byte legacy sender reads as Explosive Bow");
        Check(DecodeBurst(out, kBurstLegacyLen, d) && !d.launcher,
              "a trailing flag byte is ignored on a short message");
        out[12] = 2;
        Check(DecodeBurst(out, sizeof out, d) && !d.launcher,
              "only a flag of exactly 1 means Launcher");

        Check(!DecodeBurst(out, kBurstLegacyLen - 1, d)
              && !DecodeBurst(nullptr, sizeof out, d), "short / null burst refused");

        const Burst nan{ { std::numeric_limits<float>::quiet_NaN(), 0.0f, 0.0f }, false };
        EncodeBurst(nan, out);
        Check(!DecodeBurst(out, sizeof out, d), "NaN coordinate refused");
        const Burst inf{ { 0.0f, std::numeric_limits<float>::infinity(), 0.0f }, false };
        EncodeBurst(inf, out);
        Check(!DecodeBurst(out, sizeof out, d), "infinite coordinate refused");
        const Burst huge{ { 1.0e6f, 0.0f, 0.0f }, false };
        EncodeBurst(huge, out);
        Check(!DecodeBurst(out, sizeof out, d), "coordinate at 1e6 refused");
        const Burst edge{ { 999999.0f, 0.0f, 0.0f }, false };
        EncodeBurst(edge, out);
        Check(DecodeBurst(out, sizeof out, d) && d.pos[0] == 999999.0f,
              "coordinate just below 1e6 accepted");
    }

    void FilterTests()
    {
        BurstFilter f;
        const float p[3] = { 1.0f, 2.0f, 3.0f };
        Check(Judge(f, 1000, p) == BurstVerdict::kAccept
              && f.last_ms == 1000 && f.have && f.at[0] == 1.0f,
              "first burst is accepted and recorded");
        Check(Judge(f, 1300, p) == BurstVerdict::kTooSoon && f.last_ms == 1000,
              "too soon before 400 ms even at the same point");
        Check(Judge(f, 1500, p) == BurstVerdict::kDuplicate && f.last_ms == 1000,
              "same point within 600 ms is a duplicate");
        const float near[3] = { 1.2f, 2.0f, 3.0f };
        Check(Judge(f, 1599, near) == BurstVerdict::kDuplicate,
              "a point within 0.5 m is a duplicate");
        const float far[3] = { 1.6f, 2.0f, 3.0f };
        Check(Judge(f, 1600, far) == BurstVerdict::kAccept
              && f.last_ms == 1600 && f.at[0] == 1.6f,
              "at 600 ms a far point is accepted, updating the filter");
        Check(Judge(f, 1900, far) == BurstVerdict::kTooSoon,
              "the rate check still comes first after a fresh accept");
        Check(Judge(f, 2000, far) == BurstVerdict::kDuplicate && f.last_ms == 1600,
              "at 400 ms the duplicate check applies (rate boundary is strict)");
        Check(Judge(f, 2200, far) == BurstVerdict::kAccept && f.last_ms == 2200,
              "at 600 ms the same point is no longer a duplicate");

        const BurstFilter& cf = f;
        Check(Judge(cf, 2800, far) == BurstVerdict::kAccept && f.last_ms == 2200,
              "a const filter decides without recording");
        BurstFilter g;
        g.last_ms = 100;
        Check(Judge(g, 500, p) == BurstVerdict::kAccept,
              "a filter with no previous position cannot call a duplicate");
    }

    void DamageTests()
    {
        Check(DamageBase(75.0f, true) == 75.0f, "current-health rule uses the hp passed in");
        Check(DamageBase(75.0f, false) == 100.0f, "default rule uses the 2013 100 hp base");
        Check(std::fabs(DetY(2.0f) - 2.35f) < 1.0e-6f, "burst is lifted 35 cm");
    }

    void ArrowTests()
    {
        const float shooter0[3] = { 0.0f, 0.0f, 0.0f };
        const float shooterBack[3] = { -4.0f, 0.0f, 0.0f };
        const float arrow0[3] = { 0.0f, 0.0f, 0.0f };

        // An arrow moving with the shooter never arms, however still it is.
        ArrowTracker stringArrow;
        for (uint64_t frame = 1; frame <= 6; ++frame) {
            const float p[3] = { static_cast<float>(frame) * 0.01f, 0.0f, 0.0f };
            Check(!Update(stringArrow, frame, 0x10, p, shooter0),
                  "arrow on the string never detonates");
        }
        Check(!stringArrow.armed && stringArrow.a == 0x10,
              "the string arrow stays unarmed and tracked");

        // Arm from the shooter's position NOW, then stop: three still frames detonate.
        ArrowTracker stillArrow;
        Check(!Update(stillArrow, 1, 0x20, arrow0, shooter0) && stillArrow.have
              && !stillArrow.armed, "first position is known but not armed");
        Check(!Update(stillArrow, 2, 0x20, arrow0, shooterBack)
              && stillArrow.armed && stillArrow.still == 1,
              "4 m from the shooter NOW arms the arrow and starts the still count");
        Check(!Update(stillArrow, 3, 0x20, arrow0, shooterBack)
              && stillArrow.still == 2, "two still frames are not enough");
        Check(Update(stillArrow, 4, 0x20, arrow0, shooterBack)
              && stillArrow.still == 3 && stillArrow.a == 0,
              "three still frames detonate and release the tracker");

        // A sudden drop from flight speed to body speed counts as the hit.
        ArrowTracker speedArrow;
        const float pos1[3] = { 1.0f, 0.0f, 0.0f };
        const float pos2[3] = { 1.1f, 0.0f, 0.0f };
        Check(!Update(speedArrow, 1, 0x30, arrow0, shooterBack), "speed test: first position");
        Check(!Update(speedArrow, 2, 0x30, pos1, shooterBack)
              && speedArrow.vmax > 0.3f, "speed test: flight speed becomes vmax");
        Check(Update(speedArrow, 3, 0x30, pos2, shooterBack)
              && speedArrow.still == 3,
              "speed drop below 20% of vmax detonates immediately");

        // No update callback for more than four frames means it stuck / vanished.
        ArrowTracker goneArrow;
        Check(!Update(goneArrow, 10, 0x40, arrow0, shooterBack)
              && goneArrow.armed && goneArrow.have, "gone test: armed arrow");
        for (uint64_t frame = 11; frame <= 14; ++frame)
            Check(!Update(goneArrow, frame, 0x40, nullptr, shooterBack),
                  "no detonate while gone for at most four frames");
        Check(Update(goneArrow, 15, 0x40, nullptr, shooterBack) && goneArrow.a == 0,
              "gone for five frames detonates");

        // An armed arrow that never lands is dropped after eight seconds (480 frames).
        ArrowTracker flying;
        bool detonated = false;
        for (uint64_t frame = 1; frame <= kDropFrames + 2; ++frame) {
            const float p[3] = { static_cast<float>(frame) * 0.1f, 0.0f, 0.0f };
            if (Update(flying, frame, 0x50, p, shooterBack))
                detonated = true;
        }
        Check(!detonated && flying.armed && flying.a == 0,
              "an arrow still flying after 8 s is dropped without a detonation");

        // A different handle is a different arrow: the old state is not inherited.
        const float farPos[3] = { 5.0f, 0.0f, 0.0f };
        ArrowTracker switched;
        Check(!Update(switched, 1, 0x60, arrow0, shooter0), "switch test: first arrow");
        Check(!Update(switched, 2, 0x61, farPos, shooter0)
              && switched.a == 0x61 && switched.born_f == 2 && switched.armed,
              "a new arrow handle resets and re-arms from the shooter NOW");
        Check(!Update(switched, 3, 0, nullptr, shooter0) && switched.a == 0,
              "a zero handle clears the tracker");
    }

}   // namespace

int main()
{
    ConstantsTests();
    WireTests();
    FilterTests();
    DamageTests();
    ArrowTests();
    if (fails) {
        std::printf("%d expbow2013 core checks FAILED\n", fails);
        return 1;
    }
    std::printf("expbow2013 core: all checks passed\n");
    return 0;
}
