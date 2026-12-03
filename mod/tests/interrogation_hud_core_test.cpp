// Standalone harness for the pure interrogation HUD core (no game headers / no Windows):
//   g++ -std=c++17 -Wall -Wextra -Werror -pedantic -I mod/src/net/interrogation_hud
//       mod/tests/interrogation_hud_core_test.cpp -o /tmp/interrogation_hud_core_test && /tmp/interrogation_hud_core_test
//
// Covers the intel segments, unlock pips, progress ring, hold bar fraction, and distance text.

#include "interrogation-hud-core.hpp"

#include <cstdio>
#include <cstring>

namespace {

    using namespace net::interrogation_hud::core;

    int fails = 0;
    void Check(bool ok, const char* what)
    {
        std::printf("%s %s\n", ok ? "ok  " : "FAIL", what);
        if (!ok) ++fails;
    }

    void SegmentTests()
    {
        Check(SegmentCount(0, 5) == 0, "no interrogations -> no segments");
        Check(SegmentCount(1, 5) == 1, "one interrogation -> one segment (ceil 1/5*5=1)");
        Check(SegmentCount(2, 5) == 2, "two interrogations -> two segments");
        Check(SegmentCount(5, 5) == 5, "five interrogations -> five segments");
        Check(SegmentCount(6, 5) == 5, "more than need -> capped at 5");
        Check(SegmentCount(3, 3) == 5, "need 3, 3 done -> need met, 5 segments");
        Check(SegmentCount(0, 0) == 0, "need 0 defaults to 5, none done -> 0");
        Check(SegmentCount(7, 3) == 5, "need 3, 7 done -> capped at 5");
    }

    void PipTests()
    {
        Check(PipCount(0) == 0, "no stages -> no pips");
        Check(PipCount(1) == 1, "one stage -> one pip");
        Check(PipCount(2) == 2, "two stages -> two pips");
        Check(PipCount(3) == 3, "three stages -> three pips (capped)");
        Check(PipCount(4) == 3, "more than 3 -> capped at 3");
        Check(PipCount(-1) == 0, "negative -> 0");
    }

    void RingTests()
    {
        RingFill r = RingPieces(0.0f);
        Check(r.full == 0 && r.lead == -1, "empty frac -> nothing lit");

        r = RingPieces(1.0f);
        Check(r.full == kRing && r.lead == -1, "full frac -> all lit, no lead");

        r = RingPieces(0.5f);
        // half of 72 = 36 full pieces, nothing partial exactly
        Check(r.full == 36 && r.lead == -1, "half -> 36 full, no lead");

        r = RingPieces(0.5f + 1.0f / (2.0f * kRing));
        // just over half: 36 full + lead piece 36 with small alpha
        Check(r.full == 36 && r.lead == 36 && r.alpha > 0.0f && r.alpha <= 1.0f,
              "just over half -> lead piece with alpha");

        r = RingPieces(0.999f);
        Check(r.full == 71 && r.lead == 71 && r.alpha > 0.9f, "near full -> 71 full + lead");

        r = RingPieces(-0.5f);
        Check(r.full == 0 && r.lead == -1, "negative -> clamped to empty");

        r = RingPieces(2.0f);
        Check(r.full == kRing && r.lead == -1, "over 1 -> clamped to full");
    }

    void ProgressTests()
    {
        Check(ProgressFrac(0, 0.0f) == 0.0f, "no stages, no progress -> 0");
        Check(ProgressFrac(1, 0.0f) == 1.0f / 3.0f, "one stage -> 1/3");
        Check(ProgressFrac(2, 50.0f) == 2.5f / 3.0f, "two stages + half -> 2.5/3");
        Check(ProgressFrac(3, 100.0f) == 1.0f, "three stages + full -> 1");
        Check(ProgressFrac(0, 150.0f) == 1.0f / 3.0f, "live over 100 clamped to 100 -> 1/3");
        Check(ProgressFrac(3, -50.0f) == 1.0f, "3 stages + negative live -> 1");
    }

    void DistanceTests()
    {
        char buf[16];
        DistanceText(buf, sizeof buf, 42);
        Check(std::strcmp(buf, "42 m") == 0, "distance text");

        DistanceText(buf, sizeof buf, -1);
        Check(buf[0] == 0, "unknown distance is empty");

        DistanceText(buf, sizeof buf, 0);
        Check(std::strcmp(buf, "0 m") == 0, "zero distance");

        buf[0] = 'X';
        DistanceText(nullptr, 0, 42);
        Check(buf[0] == 'X', "null output is untouched");
    }

} // namespace

int main()
{
    SegmentTests();
    PipTests();
    RingTests();
    ProgressTests();
    DistanceTests();
    std::printf("%s\n", fails ? "INTERROGATION_HUD_CORE_TEST_FAIL" : "INTERROGATION_HUD_CORE_TEST_OK");
    return fails ? 1 : 0;
}
