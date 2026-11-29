// Standalone harness for the pure clan-end core (no game headers / no Windows):
//   g++ -std=c++17 -Wall -Wextra -Werror -pedantic -I mod/src
//       mod/tests/clanend_core_test.cpp -o /tmp/clanend_core_test && /tmp/clanend_core_test
//
// Covers tools/ext/clanend.c's op 0xB6 section-7 roll call, entry gate / phases,
// roll pacing, the non-skippable input contract, rank / stat timings and the
// stats rows. Widgets, PCM and menu edges stay in the native owner.

#include "net/social/clanend-core.hpp"

#include <cmath>
#include <cstdio>
#include <cstring>
#include <string>

namespace {

    using namespace net::clan::end::core;

    int fails = 0;
    void Check(bool ok, const char* what)
    {
        std::printf("%s %s\n", ok ? "ok  " : "FAIL", what);
        if (!ok) ++fails;
    }

    void GateTests()
    {
        Clan c;
        c.ok = 1; c.st = 3;
        Check(TakeOver(c, true, 0, false, true), "finished clan takes the side stage over");
        Check(!TakeOver(c, true, kEndScreen, false, true),
              "an existing end stage is not re-entered");
        Check(!TakeOver(c, false, 0, false, true), "the side page must be up");
        Check(!TakeOver(c, true, 0, true, true), "t2r-no-clanend.txt keeps the old card");
        Check(!TakeOver(c, true, 0, false, false), "no end widgets: inert");
        c.st = 2;
        Check(TakeOver(c, true, 0, false, true), "a lost clan also takes over");
        c.st = 1;
        Check(!TakeOver(c, true, 0, false, true), "a living clan does not");
        c.ok = 0; c.st = 3;
        Check(!TakeOver(c, true, 0, false, true), "no clan state: no page");

        c.ok = 1; c.rw = 2; c.rl = 1;
        const int key = PageKey(c);
        c.rl = 2;
        Check(key != PageKey(c), "the replay key includes the clans-lost counter");
        c.rl = 1;
        Check(key == PageKey(c), "same outcome: back from the journal replays nothing");
        c.h = 2; c.hu = 1; c.s = 0;
        Check(Alive(c) == 3, "alive is the three survivor buckets");

        Check(SceneIndex(true, false) == 0 && SceneIndex(true, true) == 1
              && SceneIndex(false, false) == 2 && SceneIndex(false, true) == 3,
              "the four key-art scenes mirror ext CE.si");
        char art[96];
        ArtPath(3, 4, art, sizeof art);
        Check(std::strcmp(art, "streaming/t2r/clanend/ce-lost-ser-L4.png") == 0,
              "lost Seraphite layer path");
    }

    void RollTests()
    {
        const char* text = "H header ignored\n"
                           "E\tw\t7\t2\t38\t31\t49\n"
                           "R\tLILA\tW/f/204/happy\n"
                           "R\tRUDY\tW/m/118/happy\n"
                           "junk\n";
        Roll r = ParseRoll(text);
        Check(r.kind == 'w' && r.declared == 7 && r.more == 2 && r.remembered == 38
              && r.raidsWon == 31 && r.raids == 49, "parse the E line");
        Check(r.count == 2 && std::strcmp(r.name[0], "LILA") == 0
              && std::strcmp(r.pid[1], "W/m/118/happy") == 0, "parse R lines and skip junk");
        Check(ParseRoll(nullptr).count == 0, "a missing reply is an empty roll");

        char pic[96];
        Check(PortraitPath(r.pid[0], pic, sizeof pic)
              && std::strcmp(pic, "streaming/t2r/icons/c13p-204_happy.png") == 0,
              "portrait path from the member pid");
        Check(!PortraitPath("broken", pic, sizeof pic), "malformed pid has no portrait");

        Roll demo{};
        FoldDemo(demo, true);
        Check(demo.count == kRoll && demo.more == 16 && demo.remembered == 38
              && std::strcmp(demo.name[6], "LUIS") == 0, "demo roll fills all seven faces");
        FoldDemo(demo, false);
        Check(std::strcmp(demo.pid[6], "W/m/104/dead") == 0,
              "lost demo strikes the last face");

        char sub[128];
        RollSubtitle(sub, sizeof sub, true, 7, 2, 38, 23);
        Check(std::strcmp(sub, "+ 2 MORE WALKED OUT    -    38 REMEMBERED") == 0,
              "win subline mentions the walk-outs");
        RollSubtitle(sub, sizeof sub, true, 7, 0, 38, 23);
        Check(std::strcmp(sub, "38 REMEMBERED") == 0, "win subline without extras");
        RollSubtitle(sub, sizeof sub, false, 7, 0, 38, 0);
        Check(std::strcmp(sub, "38 REMEMBERED    -    NONE WALKED OUT") == 0,
              "loss subline");
        RollSubtitle(sub, sizeof sub, true, 0, 0, 0, 23);
        Check(std::strcmp(sub, "23 WALKED OUT") == 0, "empty roll falls back to survivors");
        RollSubtitle(sub, sizeof sub, false, 0, 0, 0, 0);
        Check(std::strcmp(sub, "NONE WALKED OUT") == 0, "empty lost roll");
    }

    void PacingTests()
    {
        Check(std::fabs(RollEnd(1.9f, true, 1, true) - 2.8f) < 0.001f,
              "win roll end with one face");
        Check(std::fabs(RollEnd(1.9f, true, 7, false) - (1.9f + 0.85f + 0.96f + 1.2f + 0.2f + 0.3f)) < 0.001f,
              "loss roll end includes seven chalk strikes");
        Check(std::fabs(RollEnd(1.9f, false, 0, true) - 2.5f) < 0.001f,
              "no faces: only the short wait");
        Check(TitleReady(3.0f, 2.8f) && !TitleReady(2.9f, 2.8f),
              "CONTINUE waits until the roll has settled");

        Check(RollClock(1.9f, 1.5f, false) == 1.9f && RollClock(1.9f, 2.2f, false) == 2.2f
              && RollClock(1.9f, 3.0f, false) == 1.9f,
              "roll clock follows a late reply but never passes 2.6 s");
        Check(RollAskDue(2.0f, false, false, true, 0, 1000, 0) == false,
              "a seen reply stops the retry");
        Check(RollAskDue(2.6f, false, false, false, 0, 1000, 0) == false,
              "no ask after the 2.6 s deadline");
        Check(RollAskDue(2.0f, false, false, false, 0, 1000, 400) == false,
              "asks are at least 600 ms apart");
        Check(RollAskDue(2.0f, false, false, false, 0, 1000, 399) == true,
              "the first ask can go out immediately");
        Check(RollAskDue(2.0f, false, false, false, 4, 1000, 0) == false,
              "four asks is the cap");
        Check(RollAskDue(2.0f, true, false, false, 0, 1000, 0) == false,
              "the demo roll does not ask the daemon");
        Check(RollFillDue(2.6f, false, false) && !RollFillDue(2.6f, false, true)
              && !RollFillDue(2.6f, true, false), "the empty roll is filled once at 2.6 s");

        Check(RankBeatDelay(true) == 2.4f && RankBeatDelay(false) == 2.8f,
              "win trucks earlier than the loss dollies in");
        Check(!RankBeatDue(kWait, true, false, 3000, 0, true)
              && RankBeatDue(kGo, true, false, 2400, 0, true)
              && !RankBeatDue(kGo, true, true, 3000, 0, true),
              "CONTINUE starts the rank beat, once");
        Check(HoldClock(true, true, 5000, 0), "entry hand-off holds the clock");
        Check(!HoldClock(true, true, 10000, 0), "hand-off hold is capped at 9 s");
        Check(!HoldClock(false, true, 1000, 0), "no hold without the entry cover");
    }

    void StatsTests()
    {
        Check(std::fabs(StatsTime(true, 84, 1.5f) - 4.0f) < 0.001f,
              "win stats follow the last chalk stroke");
        Check(std::fabs(StatsTime(false, 47, 0.0f) - 3.85f) < 0.001f,
              "loss stats follow the week the clan fell");
        Check(StatsUp(5.0f, 4.0f) && !StatsUp(4.4f, 4.0f),
              "stats fade in over half a second");

        Clan c;
        c.day = 47; c.rw = 1; c.rl = 2; c.mx = 12; c.h = 2; c.hu = 1; c.s = 0;
        Roll r = ParseRoll("E\tw\t7\t2\t38\t31\t49\nR\tLILA\tW/f/204/happy\n");
        StatRow rows[4];
        FillStats(rows, true, false, c, r, 0.0f, 4.0f);
        Check(std::strcmp(rows[0].value, "3") == 0
              && std::strcmp(rows[0].label, "SURVIVORS WALKED OUT") == 0,
              "win stat 1: survivors");
        Check(std::strcmp(rows[2].value, "38") == 0
              && std::strcmp(rows[2].label, "LOST ON THE WAY") == 0,
              "win stat 3 uses the daemon's remembered count");
        Check(std::strcmp(rows[3].value, "31 / 49") == 0,
              "win stat 4 uses raid wins / played");

        FillStats(rows, true, false, c, Roll{}, 0.0f, 4.0f);
        Check(std::strcmp(rows[2].label, "CLANS SURVIVED") == 0
              && std::strcmp(rows[3].value, "2") == 0,
              "an old daemon falls back to the clan counters");

        FillStats(rows, true, true, c, Roll{}, 0.0f, 4.0f);
        Check(std::strcmp(rows[3].value, "31 / 49") == 0,
              "the test page always shows the demo raid tally");

        FillStats(rows, false, false, c, r, 5.3f, 4.5f);
        Check(std::strcmp(rows[0].value, "47") == 0
              && std::strcmp(rows[1].label, "MOST SURVIVORS") == 0,
              "loss stats: days and peak survivors");
        Check(std::strcmp(rows[3].value, "<font color=\"#e04848\">2</font>") == 0,
              "clans lost ticks up to the real count");
        FillStats(rows, false, false, c, r, 3.0f, 4.5f);
        Check(std::strcmp(rows[3].value, "<font color=\"#e04848\">1</font>") == 0,
              "before the tick the counter shows one less");
    }

    void InputTests()
    {
        Check(DecideInput(kArt, true, true, true) == kNoneDecision,
              "the art is never skippable");
        Check(DecideInput(kGo, true, false, true) == kNoneDecision,
              "the camera move is never skippable");
        Check(DecideInput(kRank, true, true, true) == kNoneDecision,
              "the rank beat plays whole; back does nothing");
        Check(DecideInput(kWait, true, false, true) == kContinue,
              "CONTINUE is the only live edge while waiting");
        Check(DecideInput(kWait, false, true, false) == kNoneDecision,
              "action / back are inert before the stats");
        Check(DecideInput(kDone, true, true, true) == kNewClan,
              "on the stats page select starts a new clan first");
        Check(DecideInput(kDone, false, true, true) == kJournal,
              "action opens the journal");
        Check(DecideInput(kDone, false, false, true) == kBack,
              "back closes the page");
        Check(DecideInput(kDone, false, false, false) == kNoneDecision,
              "no edge: stay on the stats");

        Check(TickReturn(kNewClan) == 1 && TickReturn(kBack) == 2
              && TickReturn(kContinue) == 0 && TickReturn(kJournal) == 0,
              "the ext ce_tick return contract is preserved");
        Check(AfterContinue(kWait) == kGo && AfterContinue(kArt) == kArt,
              "continue advances only from the wait phase");
        Check(AfterRankBeat(kGo, true) == kRank && AfterRankBeat(kGo, false) == kGo,
              "the rank beat starts on its deadline");
        Check(AfterStats(kRank, true) == kDone && AfterStats(kRank, false) == kRank,
              "the stats phase ends the sequence");
    }

}   // namespace

int main()
{
    GateTests();
    RollTests();
    PacingTests();
    StatsTests();
    InputTests();
    if (fails) {
        std::printf("%d clan end core checks FAILED\n", fails);
        return 1;
    }
    std::printf("clanend core: all checks passed\n");
    return 0;
}
