// Standalone C++17 tests for net/match/mp-snow-core.hpp (pure winter-snow rules).
// No engine / material-table / file dependency.

#include "mp-snow-core.hpp"

#include <cmath>
#include <cstdio>

namespace core = net::match::mp_snow::core;

static int g_fail = 0;

static void check(bool ok, const char* what)
{
    if (!ok) {
        std::printf("FAIL: %s\n", what);
        ++g_fail;
    }
}

static bool near(float a, float b, float eps = 1e-5f)
{
    return std::fabs(a - b) <= eps;
}

static void TestMapAndForce()
{
    check(core::WinterMap("Supermarket"), "exact winter map");
    check(!core::WinterMap("supermarket"), "case sensitive");
    check(!core::WinterMap("Supermarket2"), "no prefix match");
    check(!core::WinterMap(nullptr), "null map");
    check(near(core::ForceDefault(false), core::kLevel), "force default is level");
    check(near(core::ForceDefault(true), 0.5f), "xpak default is 0.5");
}

static void TestClamp()
{
    check(near(core::ClampStrength(core::kLevel), core::kLevel), "keeps valid value");
    check(near(core::ClampStrength(-1.0f), 0.0f), "clamps negative");
    check(near(core::ClampStrength(2.0f), 1.0f), "clamps above one");
    check(near(core::ClampStrength(std::nanf("")), 0.0f), "nan -> zero");
}

static void TestMeltWhenAllIndoor()
{
    core::State s;
    core::StepMelt(s, 1000, true, true);       // dt comes from the second call
    check(near(s.melt, 0.0f), "no dt on first stamp");
    core::StepMelt(s, 11000, true, true);      // 10 s capped to 1 s
    check(s.melt > 0.0f && s.melt < 1.0f, "all indoor raises melt by at most one second");
    check(near(s.melt, 1.0f / core::kMeltS), "melt step = dt / 20");

    const float want = core::Strength(core::kLevel, s);
    check(want < core::kLevel && want > 0.0f, "melt reduces garment strength");
    check(near(want, core::kLevel * (1.0f - s.melt)), "strength = want * (1 - melt)");
}

static void TestRegrowWhenSomeoneOutdoor()
{
    core::State s;
    core::StepMelt(s, 0, true, true);
    core::StepMelt(s, 5000, true, true);       // melt a little
    const float melted = s.melt;
    core::StepMelt(s, 10000, true, false);     // someone outdoors
    check(s.melt < melted, "outdoor body regrows snow");
    check(near(s.melt, melted - 1.0f / core::kRegrowS), "regrow step = dt / 60");
    check(s.melt >= 0.0f, "melt never negative");
}

static void TestOffWinterClearsMelt()
{
    core::State s;
    core::StepMelt(s, 0, true, true);
    core::StepMelt(s, 20000, true, true);      // melt fully
    check(s.melt > 0.0f, "melted before leaving winter");
    core::StepMelt(s, 21000, false, true);
    check(near(s.melt, 0.0f), "leaving winter hard-clears melt");
}

static void TestCapAndStampIndependence()
{
    core::State s;
    check(s.applied == -1.0f, "no strength applied initially");
    check(s.appliedAtMs == 0, "apply stamp starts zero");
    core::StepMelt(s, 5000, true, false);
    // The melt stamp is overwritten by StepMelt; the apply stamp is not. This is
    // the exact bug the ext's separate `at` variable avoids.
    check(s.lastMs == 5000, "melt stamp advanced");
    check(s.appliedAtMs == 0, "apply stamp untouched by melt");
}

static void TestConstants()
{
    check(core::kSlowEvery == 15 && core::kHoodEvery == 10, "slow / hood tick rates");
    check(core::kMeltS == 20.0f && core::kRegrowS == 60.0f, "melt / regrow seconds");
}

int main()
{
    TestMapAndForce();
    TestClamp();
    TestMeltWhenAllIndoor();
    TestRegrowWhenSomeoneOutdoor();
    TestOffWinterClearsMelt();
    TestCapAndStampIndependence();
    TestConstants();

    if (g_fail) {
        std::printf("mp_snow_core_test: %d failure(s)\n", g_fail);
        return 1;
    }
    std::printf("mp_snow_core_test: all checks passed\n");
    return 0;
}
