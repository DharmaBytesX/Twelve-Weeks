// Standalone harness for the pure intwarp core (no game headers / no Windows):
//   g++ -std=c++17 -Wall -Wextra -Werror -pedantic -I mod/src/net/intwarp
//       mod/tests/intwarp_core_test.cpp -o /tmp/intwarp_core_test && /tmp/intwarp_core_test
//
// Covers the smoothstep, energy, rate function, clip<->real mapping, and the
// total extra ms the warp adds.

#include "intwarp-core.hpp"

#include <cstdio>
#include <cmath>

namespace {

    using namespace net::intwarp::core;

    int fails = 0;
    void Check(bool ok, const char* what)
    {
        std::printf("%s %s\n", ok ? "ok  " : "FAIL", what);
        if (!ok) ++fails;
    }

    void SmoothstepTests()
    {
        Check(Smoothstep(0.0) == 0.0, "smoothstep(0) = 0");
        Check(Smoothstep(1.0) == 1.0, "smoothstep(1) = 1");
        Check(Smoothstep(-0.5) == 0.0, "smoothstep clamps below 0");
        Check(Smoothstep(2.0) == 1.0, "smoothstep clamps above 1");
        Check(std::fabs(Smoothstep(0.5) - 0.5) < 1e-9, "smoothstep(0.5) = 0.5");
    }

    void EnergyTests()
    {
        // The table is float; compare with a float-sized tolerance, not 1e-9.
        Check(std::fabs(Energy(0.0) - 1.285) < 1e-4, "energy at the start");
        Check(std::fabs(Energy(50.0) - 1.285) < 1e-4, "energy at frame 0 centre");
        Check(std::fabs(Energy(150.0) - 1.818) < 1e-4, "energy at frame 1 centre");
        Check(std::fabs(Energy(6350.0) - 2.922) < 1e-4, "energy at the last frame");
        Check(std::fabs(Energy(100000.0) - 2.922) < 1e-4, "energy clamps at the end");
    }

    void RateClipTests()
    {
        // Outside the slowed sections the rate is 1.
        Check(std::fabs(RateClip(100.0) - 1.0) < 1e-9, "before the first section -> rate 1");
        Check(std::fabs(RateClip(5000.0) - 1.0) < 1e-9, "after the second section -> rate 1");

        // Inside the first section the rate is <= 1 and the hold is the slowest.
        const double rHold = RateClip(kHoldC);
        Check(rHold <= 1.0 && rHold > 0.0, "hold centre rate is in (0, 1]");
        Check(rHold <= kHoldR + 0.01, "hold centre is near the hold rate");

        // Inside a section the rate never exceeds 1.
        for (double c = 350.0; c <= 1650.0; c += 100.0)
            Check(RateClip(c) <= 1.0001 && RateClip(c) > 0.0, "section 1 rate in (0, 1]");
    }

    void RealClipRoundTripTests()
    {
        // RealMs(0) = 0
        Check(std::fabs(RealMs(0.0) - 0.0) < 1e-9, "RealMs(0) = 0");

        // Round-trip: clip -> real -> clip is the identity (within precision).
        for (double c = 0.0; c <= static_cast<double>(kN); c += 337.0) {
            const double r = RealMs(c);
            const double back = ClipMs(r);
            Check(std::fabs(back - c) < 0.02, "clip->real->clip round trip");
        }

        // Beyond the table, real ms continues linearly.
        const double rBeyond = RealMs(static_cast<double>(kN) + 100.0);
        const double rTableEnd = RealMs(static_cast<double>(kN));
        Check(std::fabs(rBeyond - (rTableEnd + 100.0)) < 1e-6, "beyond the table is linear");
    }

    void ExtraTests()
    {
        // The shipped ext code (tools/ext/intwarp.c: iw_extra_total) computes
        // 1632.256809 ms for the current sections/energy table. The 4.6 s ->
        // 7.98 s comment in that file predates the round-3 section changes and
        // does not match the code, so pin the value the code actually yields.
        const double extra = ExtraTotal();
        Check(std::fabs(extra - 1632.256809) < 1e-3, "extra matches the ext table (1632.26 ms)");

        // Past the last section the shift is constant: the whole tail is
        // shifted by ExtraTotal.
        Check(std::fabs(ExtraAt(RealMs(4600.0)) - extra) < 1e-6,
              "the kill at clip 4600 carries the total shift");
        Check(std::fabs(ExtraAt(RealMs(static_cast<double>(kN))) - extra) < 1e-9,
              "the shift is flat after the last section");

        // ExtraAt(0) = 0
        Check(std::fabs(ExtraAt(0.0)) < 1e-9, "ExtraAt(0) = 0");
    }

    void RateRealTests()
    {
        const double rEnd = RateReal(static_cast<double>(kN) + 1000.0);
        Check(std::fabs(rEnd - 1.0f) < 0.01, "RateReal beyond the warp is 1");
    }

} // namespace

int main()
{
    SmoothstepTests();
    EnergyTests();
    RateClipTests();
    RealClipRoundTripTests();
    ExtraTests();
    RateRealTests();
    std::printf("%s\n", fails ? "INTWARP_CORE_TEST_FAIL" : "INTWARP_CORE_TEST_OK");
    return fails ? 1 : 0;
}
