// Standalone harness for the build-202 clan13 mission core (no game headers /
// no Windows):
//   g++ -std=c++17 -Wall -Wextra -Werror -pedantic -I mod/src
//       mod/tests/mission_core_test.cpp -o /tmp/mission_core_test && /tmp/mission_core_test
//
// Covers cl13_fill_ms (R-3UQE), ms_pick_unconfirmed / cl13_pick_due /
// cl13_pick_locked (R-5S9F) and mis_book's award -> mission mapping. The
// mutable counters / meta snapshot / pick timer stay in mission.cpp.

#include "net/social/mission-core.hpp"

#include "net/ui/mfnr-core.hpp"

#include <cstdio>

namespace {

    using namespace net::clan::mission;

    int fails = 0;
    void Check(bool ok, const char* what)
    {
        std::printf("%s %s\n", ok ? "ok  " : "FAIL", what);
        if (!ok) ++fails;
    }

    void CountTests()
    {
        Check(LiveCount(7, true, 3) == 10, "in match: server mp + this match's count");
        Check(LiveCount(7, false, 3) == 7, "menu: the server mp already holds the match");
        Check(LiveCount(8, false, 8) == 8, "R-3UQE: the old match is not counted twice (8 + 8)");
    }

    void PickTests()
    {
        constexpr uint64_t kNow = 1000000;
        Check(PickUnconfirmed(true, 4, 4, false, kNow, kNow + 1000),
              "a sent pick holds the picker until the reply");
        Check(!PickUnconfirmed(true, 4, 5, false, kNow, kNow + 1000),
              "a pick for another day does not hold this day");
        Check(!PickUnconfirmed(true, 4, 4, true, kNow, kNow + 1000),
              "an answered pick releases the picker");
        Check(!PickUnconfirmed(true, 4, 4, false, kNow, kNow + kPickWaitMs + 1),
              "the pick wait is given up after 5 min");
        Check(PickUnconfirmed(false, -1, 0, false, 0, kNow) == false,
              "no pick sent: nothing unconfirmed");

        net::ui::mfnr::core::Meta m;
        m.ok = 1;
        Check(PickDue(true, 1, true, m, 5, false),
              "alive clan on an event day with no mission: pick due");
        Check(!PickDue(true, 1, true, m, 5, true),
              "a pick waiting for its answer blocks another push");
        Check(!PickDue(true, 1, true, m, 8, false),
              "no event covers that day: no pick");
        m.mi = 2;
        Check(!PickDue(true, 1, true, m, 5, false),
              "a mission already runs: no pick");
        m.mi = 0; m.ok = 0;
        Check(!PickDue(true, 1, true, m, 5, false),
              "no meta state: no pick");
        m.ok = 1;
        Check(!PickDue(true, 2, true, m, 5, false), "dead clan: no pick");
        Check(!PickDue(true, 1, false, m, 5, false), "no faction: no pick");
        Check(!PickDue(false, 1, true, m, 5, false), "no clan state: no pick");

        Check(PickLocked(true, 3, false), "a due pick with rows locks the page");
        Check(!PickLocked(true, 0, false), "no rows: the page may close");
        Check(!PickLocked(true, 3, true), "a choice in flight keeps the old rules");
        Check(!PickLocked(false, 3, false), "not due: no lock");
    }

    void AwardTests()
    {
        const AwardBook down = BookAward("Downed Enemy", false);
        Check(down.daily == 1 && down.extra == 0, "Downed Enemy -> mission 1");

        const AwardBook ex = BookAward("Execution", false);
        Check(ex.daily == 2, "Execution -> mission 2");

        const AwardBook special = BookAward("Special Execution", false);
        Check(special.daily == 2 && special.extra == 7,
              "Special Execution -> missions 2 and 7");

        const AwardBook inter = BookAward("Interrogation", false);
        Check(inter.daily == 2 && inter.extra == 7,
              "Interrogation -> missions 2 and 7");

        Check(BookAward("Revive", false).daily == 3, "Revive -> mission 3");
        Check(BookAward("Headshot", false).daily == 4, "Headshot -> mission 4");
        Check(BookAward("Marked Enemy", false).daily == 5, "Marked Enemy -> mission 5");
        Check(BookAward("Heal Teammate", true).daily == 6,
              "Heal Teammate counts on every second tick");
        Check(BookAward("Heal Teammate", false).daily == 0,
              "the odd heal tick does not count");
        Check(BookAward("Gift", false).daily == 10, "Gift -> mission 10");
        Check(BookAward("Shiv Kill", false).daily == 12, "Shiv Kill -> mission 12");

        Check(BookAward("assist", false).extra == 54, "label match is case-insensitive");
        Check(BookAward("Team Revenge", false).extra == 55, "Team Revenge -> challenge 55");
        Check(BookAward("Streak Stopped", false).extra == 56, "Streak Stopped -> challenge 56");
        Check(BookAward("Retaliation", false).extra == 57, "Retaliation -> challenge 57");
        Check(BookAward("Rapid Kill", false).extra == 58, "Rapid Kill -> challenge 58");
        Check(BookAward("Kill While Hurt", false).extra == 59, "Kill While Hurt -> challenge 59");
        Check(BookAward("Last One Standing", false).extra == 60, "Last One Standing -> challenge 60");
        Check(BookAward("Craft", false).extra == 61, "Craft -> challenge 61");
        Check(BookAward("Interrogation Denied", false).extra == 62,
              "Interrogation Denied -> challenge 62");
        Check(BookAward("Marked Target Killed", false).extra == 63,
              "Marked Target Killed -> challenge 63");
        Check(BookAward("Unknown Award", false).daily == 0
              && BookAward("Unknown Award", false).extra == 0,
              "an unknown award counts nothing");

        int counts[kMisN]{};
        AddBook(counts, kMisN, BookAward("Downed Enemy", false));
        AddBook(counts, kMisN, BookAward("Downed Enemy", false));
        AddBook(counts, kMisN, BookAward("Special Execution", false));
        Check(counts[1] == 2 && counts[2] == 1 && counts[7] == 1,
              "AddBook folds the daily and extra counters");
        AddBook(counts, kMisN, AwardBook{1, 1});
        Check(counts[1] == 3, "a duplicate daily/extra is counted once");
    }

    void MissionRowTests()
    {
        net::ui::mfnr::core::Meta m;
        m.ok = 1;
        int rows[kMissionPickRows];
        int n = MissionRows(m, false, rows, kMissionPickRows);
        Check(n == 0, "no rows when no pick is due");

        n = MissionRows(m, true, rows, kMissionPickRows);
        Check(n == 6, "six daily live missions");
        bool firstSix = true;
        for (int i = 0; i < 6; ++i) if (rows[i] != i + 1) firstSix = false;
        Check(firstSix, "daily rows are ids 1..6");

        // grey out mission 3: dropped from the first pass.
        m.mr[3] = 5;
        n = MissionRows(m, true, rows, kMissionPickRows);
        Check(n == 5, "a mission completed 5 times is greyed out");
        bool has3 = false;
        for (int i = 0; i < n; ++i) if (rows[i] == 3) has3 = true;
        Check(!has3, "greyed mission is not listed");

        // every daily greyed out: fall back to all six.
        for (int id = 1; id <= 6; ++id) m.mr[id] = 5;
        n = MissionRows(m, true, rows, kMissionPickRows);
        Check(n == 6, "fallback lists all six when every daily is greyed out");

        // execution offers from p1..p3.
        net::ui::mfnr::core::Meta e;
        e.ok = 1;
        e.p[0] = 7; e.p[1] = 48; e.p[2] = 3;   // exec, exec, not-exec
        n = MissionRows(e, true, rows, kMissionPickRows);
        Check(n == 8, "six dailies + two execution offers");
        Check(rows[6] == 7 && rows[7] == 48, "exec offers appended after dailies");

        e.mr[7] = 5;
        n = MissionRows(e, true, rows, kMissionPickRows);
        Check(n == 7, "exec offer with mr>=5 dropped");

        Check(MissionIsExec(7) && MissionIsExec(52) && !MissionIsExec(6)
              && !MissionIsExec(64), "exec mission id range");

        Check(MissionBoost(0, 0) == 1 && MissionBoost(0, 2) == 2
              && MissionBoost(3, 1) == 3 && MissionBoost(99, 2) == 3,
              "mis_boost rows");
        Check(MissionGrowth(100, 0) == 5 && MissionGrowth(100, 1) == 7
              && MissionGrowth(100, 2) == 10 && MissionGrowth(3, 0) == 1,
              "mis_growth ceil");

        Check(MissionIconPath(1) != nullptr && MissionIconPath(999) != nullptr,
              "icon always has a fail-closed fallback");
    }

}   // namespace

int main()
{
    CountTests();
    PickTests();
    AwardTests();
    MissionRowTests();
    if (fails) {
        std::printf("%d mission core checks FAILED\n", fails);
        return 1;
    }
    std::printf("mission core: all checks passed\n");
    return 0;
}
