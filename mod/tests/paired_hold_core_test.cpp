// Standalone pure-rule tests for net/match/paired-hold-core.hpp.
// g++ -std=c++17 -Wall -Wextra -Werror -pedantic -I mod/src -I mod/src/net/match
//     mod/tests/paired_hold_core_test.cpp -o /tmp/opencode/paired_hold_core_test
//     && /tmp/opencode/paired_hold_core_test

#include "paired-hold-core.hpp"

#include <cassert>
#include <cmath>

using namespace net::anim::paired::hold::core;

namespace {

    bool Near(double a, double b) { return std::fabs(a - b) < 1e-3; }

    Gate Victim(double now = 500.0)
    {
        Gate g;
        g.role = 2;
        g.kind = 2;
        g.flags = kLethalBit;
        g.ownVictimBody = true;
        g.vic = 0;
        g.t0Ms = 0.0;
        g.nowMs = now;
        g.attDur = 0.0f;
        g.vicDur = 0.0f;
        g.killS = 2.0f;
        return g;
    }

    Gate Attacker(double now = 500.0)
    {
        Gate g = Victim(now);
        g.role = 1;
        g.ownVictimBody = false;
        return g;
    }

    void TestWindows()
    {
        assert(Near(kMaxHoldMs, 4000.0) && Near(kVicTailMs, 1300.0));
        Gate g = Attacker();
        assert(Near(HoldWindowMs(g), 3300.0));          // killS + victim tail
        g.attDur = 1.0f;
        g.vicDur = 2.3f;
        assert(Near(HoldWindowMs(g), 2300.0));          // the longer clip wins
        g.vicDur = 9.0f;
        assert(Near(HoldWindowMs(g), kMaxHoldMs));      // stale state is capped

        g = Attacker();
        g.t0Ms = 1000.0;
        g.nowMs = 1200.0;
        assert(InWindow(g));
        g.nowMs = 4300.0;
        assert(!InWindow(g));
        g.nowMs = 0.0;                                  // no start stamp: keep the hold
        assert(InWindow(g));
    }

    void TestOwnDeathAnimHold()
    {
        Gate g = Victim();
        assert(OwnDeathAnimHold(g));
        assert(DeferListClear(g) && WithholdCtrlClear(g) && DetachDeathAction(g));
        g.role = 1;
        assert(!OwnDeathAnimHold(g));
        g = Victim();
        g.ownVictimBody = false;                        // a puppet's half is not ours
        assert(!OwnDeathAnimHold(g));
        g = Victim();
        g.flags = 0;                                    // non-lethal pair
        assert(!OwnDeathAnimHold(g));
        g = Victim();
        g.killS = 2.0f;
        g.t0Ms = 1000.0;
        g.nowMs = 4300.0;                               // past killS + 1.3 s
        assert(!OwnDeathAnimHold(g));
    }

    void TestPuppetHolds()
    {
        Gate g = Attacker();
        assert(PuppetLethalHold(g, 0));
        assert(!PuppetLethalHold(g, 1));                // only the executed slot
        assert(!PuppetLethalHold(g, -1));
        g.role = 2;
        assert(!PuppetLethalHold(g, 0));                // a victim holds no puppet

        g = Attacker();
        assert(PuppetDeadHold(g, 0));
        assert(!PuppetDeadHold(g, 1));
        g.role = 2;
        assert(!PuppetDeadHold(g, 0));

        g = Attacker(3100.0);                           // killS = 2 s: attacker half over
        g.t0Ms = 1000.0;                                // 2.1 s into the move
        assert(!PuppetDeadHold(g, 0));                  // but the HP hold runs to 3.3 s
        assert(PuppetLethalHold(g, 0));
    }

    void TestApply()
    {
        assert(ApplyHeldHp(true, false));
        assert(!ApplyHeldHp(true, true));               // still held: never apply twice
        assert(!ApplyHeldHp(false, false));             // respawn / disconnect dropped it
        assert(!ApplyHeldHp(false, true));
    }

}

int main()
{
    TestWindows();
    TestOwnDeathAnimHold();
    TestPuppetHolds();
    TestApply();
    return 0;
}
