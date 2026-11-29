// Standalone C++17 tests for net/audio/immersion-feel-core.hpp (pure feel rules).

#include "immersion-feel-core.hpp"

#include <cmath>
#include <cstdio>

namespace feel = net::audio::immersion::feel;

static int g_fail = 0;

static void check(bool ok, const char* what)
{
    if (!ok) {
        std::printf("FAIL: %s\n", what);
        ++g_fail;
    }
}

static bool near(float a, float b, float eps = 1e-4f)
{
    return std::fabs(a - b) <= eps;
}

static void TestHealthTarget()
{
    check(near(feel::HealthTarget(1.0f), 0.0f), "full health -> no vignette");
    check(near(feel::HealthTarget(0.6f), 0.0f), "60% -> start of low band");
    check(near(feel::HealthTarget(0.3f), 0.5f), "30% -> mid band");
    check(near(feel::HealthTarget(0.0f), 1.0f), "0% -> full vignette");
    check(feel::HealthTarget(0.45f) > feel::HealthTarget(0.55f), "monotonic low band");
    check(feel::HealthTarget(0.15f) > feel::HealthTarget(0.25f), "monotonic critical band");
}

static void TestScreenEnvelope()
{
    feel::ScreenState s;
    feel::ScreenInput in;
    in.dt = 0.1f;
    in.live = true;
    in.inMatch = true;
    in.hp = 10.0f;                                 // 10% -> target 0.83

    float last = 0.0f;
    for (int i = 0; i < 20; ++i) {
        const feel::ScreenResult r = feel::StepScreen(s, in);
        check(r.low >= last - 0.001f, "health envelope does not drop while low");
        last = r.low;
    }
    check(last > 0.7f, "health envelope reaches the low band");

    // Damage pulse: a 20-point hit opens the pulse, then it decays.
    feel::ScreenState s2;
    feel::ScreenInput a;
    a.dt = 0.016f; a.live = true; a.inMatch = true; a.hp = 100.0f;
    feel::StepScreen(s2, a);
    feel::ScreenInput b = a;
    b.hp = 80.0f;
    feel::ScreenResult hit = feel::StepScreen(s2, b);
    check(hit.pain > 0.0f, "damage opens pain pulse");

    // Off-live clears the standing envelope and the pain at once.
    feel::ScreenInput off = b;
    off.live = false;
    feel::ScreenResult cleared = feel::StepScreen(s2, off);
    check(near(cleared.pain, 0.0f), "pain cleared off-live");
}

static void TestDownedVignette()
{
    feel::ScreenState s;
    feel::ScreenInput in;
    in.dt = 0.1f;
    in.inMatch = true;
    in.downed = true;                              // downed bleeds even when not 'live'

    for (int i = 0; i < 20; ++i) feel::StepScreen(s, in);
    feel::ScreenResult r = feel::StepScreen(s, in);
    check(r.dark > 0.9f, "downed dark vignette rises");
    check(r.low > 0.3f, "downed red vignette rises");

    in.downed = false;
    for (int i = 0; i < 30; ++i) feel::StepScreen(s, in);
    r = feel::StepScreen(s, in);
    check(near(r.dark, 0.0f), "downed vignette clears after standing");
}

static void TestStunBlur()
{
    check(near(feel::StunBlur(0.0f, 3.5f), 0.0f), "blur starts at zero");
    check(near(feel::StunBlur(0.2f, 3.5f), 1.0f), "blur full at 0.2s");
    check(near(feel::StunBlur(0.5f, 3.5f), 1.0f), "blur holds");
    const float tail = feel::StunBlur(2.0f, 3.5f);
    check(tail > 0.0f && tail < 1.0f, "blur fades in the tail");
    check(near(feel::StunBlur(3.5f, 3.5f), 0.0f), "blur zero at end");
}

static void TestHeartbeat()
{
    feel::HeartState s;
    int beats = 0;
    for (uint64_t t = 0; t < 10000; t += 100) {
        const feel::HeartCue c = feel::StepHeart(s, t, 15.0f, 100.0f, true, true);
        if (c.play) ++beats;
    }
    check(beats == 6, "exactly four full beats then two fading beats");

    // On -> off leaves a short tail, then silence.
    feel::HeartState s2;
    feel::StepHeart(s2, 0, 15.0f, 100.0f, true, true);
    int tail = 0;
    for (uint64_t t = 100; t < 6000; t += 100) {
        if (feel::StepHeart(s2, t, 90.0f, 100.0f, false, true).play) ++tail;
    }
    check(tail > 0 && tail <= 2, "heartbeat fades out with at most two beats");
}

static void TestTinnitusMuffleShake()
{
    check(near(feel::TinnitusGain(2.0f), 1.0f), "tinnitus full inside 2.5m");
    check(feel::TinnitusGain(3.75f) > 0.0f && feel::TinnitusGain(3.75f) < 1.0f,
          "tinnitus falls between 2.5 and 5m");
    check(near(feel::TinnitusGain(6.0f), 0.0f), "tinnitus zero past 5m");

    feel::TinnitusState t;
    check(feel::TinnitusOffer(t, 1000, 2.0f) > 0.0f, "tinnitus offer accepted");
    feel::TinnitusPlayed(t, 1000);
    check(near(feel::TinnitusOffer(t, 2000, 2.0f), 0.0f), "tinnitus cooldown 4s");
    check(feel::TinnitusOffer(t, 5000, 2.0f) > 0.0f, "tinnitus re-offered after cooldown");

    feel::MuffleState m;
    feel::MuffleBlast(m, 1000);
    check(feel::MuffleActive(m, 1500), "muffle active inside 1.1s");
    check(!feel::MuffleActive(m, 2200), "muffle released after 1.1s");

    check(feel::BlastShake(5.0f, false) > 0.0f, "blast shakes nearby");
    check(near(feel::BlastShake(30.0f, false), 0.0f), "blast shake zero past 25m");
    check(feel::GunShake(5.0f, 3) > 0.0f, "gun shake nearby");
    check(near(feel::GunShake(5.0f, 1), 0.0f), "gun shake ignores low class");
}

static void TestEndDuck()
{
    check(!feel::EndDuckActive(399), "no duck before 400ms");
    check(feel::EndDuckActive(400), "duck at 400ms");
    check(feel::EndDuckActive(9000), "duck at 9000ms");
    check(!feel::EndDuckActive(9001), "no duck after 9000ms");
}

int main()
{
    TestHealthTarget();
    TestScreenEnvelope();
    TestDownedVignette();
    TestStunBlur();
    TestHeartbeat();
    TestTinnitusMuffleShake();
    TestEndDuck();

    if (g_fail) {
        std::printf("immersion_feel_core_test: %d failure(s)\n", g_fail);
        return 1;
    }
    std::printf("immersion_feel_core_test: all checks passed\n");
    return 0;
}
