// Standalone C++17 tests for net/audio/immersion-core.hpp (pure breath/effort rules).
// No engine, audio or file dependency: the `say` sink is a recording double.

#include "immersion-core.hpp"

#include <cstdio>
#include <string>
#include <unordered_set>
#include <vector>

namespace core = net::audio::immersion::core;

static int g_fail = 0;

static void check(bool ok, const char* what)
{
    if (!ok) {
        std::printf("FAIL: %s\n", what);
        ++g_fail;
    }
}

struct RecordingSink final : core::Sink {
    std::vector<std::string> tried;
    std::unordered_set<std::string> accept;

    bool TrySay(const char* e) noexcept override
    {
        tried.emplace_back(e);
        return accept.count(e) != 0;
    }

    void clear() { tried.clear(); }
};

static core::Inputs Base(uint64_t now)
{
    core::Inputs in;
    in.nowMs = now;
    in.live = true;
    in.maxHp = 100.0f;
    in.hp = 100.0f;
    return in;
}

static void TestSayGap()
{
    core::State s;
    RecordingSink k;
    k.accept.insert(core::kSprintRecover1);
    const char* pair[2] = {core::kSprintRecover1, core::kSprintExhausted};

    check(core::Say(s, core::kSprint, pair, 2, false, 1000, k), "first say accepted");
    check(core::Say(s, core::kSprint, pair, 2, false, 2000, k) == false, "gap suppresses");
    check(core::Say(s, core::kSprint, pair, 2, false, 1000 + core::kGapMs, k),
          "say accepted after gap");
}

static void TestSayFallbackAndMemory()
{
    core::State s;
    RecordingSink k;
    k.accept.insert(core::kSprintRecover2);       // only the fallback resolves
    const char* pair[2] = {core::kSprintRecover1, core::kSprintRecover2};

    check(core::Say(s, core::kSprint, pair, 2, false, 0, k), "fallback accepted");
    check(s.pick[core::kSprint] == 1, "remembered the fallback slot");
    k.clear();
    check(core::Say(s, core::kSprint, pair, 2, false, 3000, k), "remembered slot retried");
    check(k.tried.size() == 1 && k.tried[0] == core::kSprintRecover2,
          "remembered slot tried first");

    // A refused memory is forgotten, not terminal.
    core::State s2;
    RecordingSink k2;
    check(core::Say(s2, core::kSprint, pair, 2, false, 0, k2) == false, "all refused");
    check(s2.dead[core::kSprint], "kind marked dead after all refused");
    check(core::Say(s2, core::kSprint, pair, 2, false, 9000, k2) == false, "dead stays silent");
}

static void TestSprintPantOnStop()
{
    core::State s;
    RecordingSink k;
    k.accept.insert(core::kSprintRecover1);

    core::Inputs a = Base(1000);
    a.sprinting = true;
    check(!core::Poll(s, a, k), "no pant while sprinting");

    core::Inputs b = Base(4600);                  // 4600 - 1000 = 3600 >= 3500
    b.sprinting = false;
    check(core::Poll(s, b, k), "pant on sprint stop after 3.5s");
    check(k.tried.size() == 1 && k.tried[0] == core::kSprintRecover1, "pant line used");

    // A short sprint does not trigger a pant.
    core::State s2;
    RecordingSink k2;
    k2.accept.insert(core::kSprintRecover1);
    core::Inputs c = Base(0);
    c.sprinting = true;
    core::Poll(s2, c, k2);
    core::Inputs d = Base(2000);
    d.sprinting = false;
    check(!core::Poll(s2, d, k2), "no pant after short sprint");
}

static void TestHealAndWound()
{
    core::State s;
    RecordingSink k;
    k.accept.insert(core::kHealCombat);
    k.accept.insert(core::kWoundIdle);

    core::Inputs a = Base(1000);                  // baseline 100 hp
    core::Poll(s, a, k);

    core::Inputs b = Base(1100);                  // one big heal step
    b.hp = 130.0f;
    check(core::Poll(s, b, k), "heal exhale on 25% step");

    // Drop below 30 % -> wound line after 1500 ms.
    core::Inputs c = Base(3000);
    c.hp = 20.0f;
    check(!core::Poll(s, c, k), "wound not immediate");
    core::Inputs d = Base(4600);
    d.hp = 20.0f;
    check(core::Poll(s, d, k), "wound line after 1500ms");
}

static void TestStealthAndThrow()
{
    core::State s;
    RecordingSink k;
    k.accept.insert(core::kStealthClosed);
    k.accept.insert(core::kThrowSmall);

    core::Inputs a = Base(0);                     // first position sample
    a.havePos = true;
    a.x = 0.0f; a.z = 0.0f;
    core::Poll(s, a, k);

    core::Inputs b = Base(3000);                  // still + hidden starts the 2500ms timer
    b.havePos = true;
    b.x = 0.0f; b.z = 0.0f;
    b.hidden = true;
    check(!core::Poll(s, b, k), "stealth waits out the first 2500ms");

    core::Inputs c = Base(8500);                  // past 2500 + rand(2500)
    c.havePos = true;
    c.x = 0.0f; c.z = 0.0f;
    c.hidden = true;
    check(core::Poll(s, c, k), "stealth breath after still+crouch");

    core::Inputs d = Base(8600);
    d.ownThrowMs = 8500;                          // own throw 100ms ago
    check(core::Poll(s, d, k), "throw effort within 400ms");

    core::Inputs e = Base(10000);
    e.ownThrowMs = 8500;                          // stale stamp, ignored
    check(!core::Poll(s, e, k), "stale throw stamp ignored");
}

static void TestFemaleAndDead()
{
    core::State s;
    RecordingSink k;
    k.accept.insert(core::kThrowSmall);
    core::Inputs a = Base(0);
    a.female = true;
    a.ownThrowMs = 0;
    check(!core::Poll(s, a, k), "female skips generic lines");
    check(k.tried.empty(), "female makes no say attempt");

    // No input that can play, but female off and a throw stamp: silence because
    // the throw line is not accepted (dead).
    core::State s2;
    RecordingSink k2;
    core::Inputs b = Base(0);
    b.ownThrowMs = 0;
    check(!core::Poll(s2, b, k2), "no cues with no activity");
}

int main()
{
    TestSayGap();
    TestSayFallbackAndMemory();
    TestSprintPantOnStop();
    TestHealAndWound();
    TestStealthAndThrow();
    TestFemaleAndDead();

    if (g_fail) {
        std::printf("immersion_core_test: %d failure(s)\n", g_fail);
        return 1;
    }
    std::printf("immersion_core_test: all checks passed\n");
    return 0;
}
