// Standalone harness for the pure CLAN cores (no game headers / no Windows):
//   g++ -std=c++17 -Wall -Wextra -Werror -pedantic
//       -I mod/src/net/online -I mod/src/net/social
//       mod/tests/clan_core_test.cpp -o /tmp/clan_core_test && /tmp/clan_core_test
//
// Covers the port of tools/ext/t2r-ext.c (ClanT / ClanParse / EvWanted /
// PmReady / AwardHook) and tools/ext/clan13.h (Cl13Parse / Cards / Thread /
// WeekRows / DayParas / Clip / Wrap). The runtime wire modules are tested by
// syntax checks; only the pure data cores are exercised here.

#include "clan-state.hpp"
#include "clan-page-core.hpp"

#include <cstdio>
#include <cstring>
#include <string>

namespace {

    int fails = 0;
    void Check(bool ok, const char* what)
    {
        std::printf("%s %s\n", ok ? "ok  " : "FAIL", what);
        if (!ok) ++fails;
    }

    float Est(const char* t, float pt)
    {
        float w = 0.0f;
        for (const unsigned char* q = reinterpret_cast<const unsigned char*>(t); *q; ++q)
            if ((*q & 0xC0) != 0x80)
                w += (*q == ' ' ? 0.4f : 0.7f) * pt;
        return w;
    }

    // ---- clan-state pure core --------------------------------------------------

    void StateTests()
    {
        net::clan::State c;
        Check(net::clan::ParseState("fac=1 st=1 day=3 h=12 s=40 need=60 lday=2 levk=2 "
                                    "lmh=771 ev=1 evn=2 ag1=4 rk=3 dt=1 ro=2", c),
              "0xE1 state parses");
        Check(c.ok && c.fac == 1 && c.st == 1 && c.day == 3 && c.lday == 2
              && c.levk == 2 && c.lmh == 771 && c.ev == 1 && c.evn == 2
              && c.ag[0] == 4 && c.rk == 3 && c.dt == 1 && c.ro == 2,
              "0xE1 fields map to the ext ClanT layout (incl. build-201 ro)");

        net::clan::State bad;
        Check(net::clan::ParseState("nonsense", bad) && bad.ok && bad.fac == 0,
              "unrecognised keys are skipped (ext behaviour)");
        Check(!net::clan::ParseState(nullptr, bad), "null 0xE1 text refused");
        Check(bad.ro == 0, "an older daemon without ro leaves the plain role");

        // EvWanted: a played result beats an announcement; a missing day holds (-1).
        net::clan::EventBook ev;
        Check(net::clan::EventWanted(c, ev) == 1, "announcement due on st=1 + ev");
        ev.annDay = c.day;
        Check(net::clan::EventWanted(c, ev) == 0, "announcement already seen");
        ev.outDay = 3;                      // result due for day 3, state says day 2
        Check(net::clan::EventWanted(c, ev) == -1, "day not in yet -> -1");
        c.lday = 3;
        Check(net::clan::EventWanted(c, ev) == 2, "event result due (levk=2)");
        c.levk = 0;
        Check(net::clan::EventWanted(c, ev) == 0, "quiet day -> nothing due");

        // PmReady: the server booked our day, with a fresh match tag.
        Check(net::clan::PmReady(c, 3, 0) == true, "post-match ready with new tag");
        Check(net::clan::PmReady(c, 2, 0) == false, "wrong day");
        c.lmh = 771;
        Check(net::clan::PmReady(c, 3, 771) == false, "same match tag -> not ready");
        Check(net::clan::PmReady(c, 3, 0) == true, "changed tag -> ready");

        // AwardHook tally: uppercase, fold the 6th distinct row into the 5th.
        net::clan::PmRow rows[net::clan::kPmRows];
        int n = 0;
        for (int i = 0; i < 6; ++i) {
            char l[8];
            std::snprintf(l, sizeof l, "lab%d", i);
            net::clan::NoteAwardRow(rows, n, l, 10 + i);
        }
        net::clan::NoteAwardRow(rows, n, "headshot", 7);
        Check(n == net::clan::kPmRows, "award tally caps at 5 rows");
        Check(std::strcmp(rows[0].label, "LAB0") == 0 && rows[0].count == 1
              && rows[0].parts == 10 && rows[4].count == 3 && rows[4].parts == 36,
              "award labels uppercased, overflow folded into the last row");
        net::clan::NoteAwardRow(rows, n, nullptr, 5);
        Check(n == net::clan::kPmRows, "null award label ignored");
    }

    void TailTests()
    {
        net::clan::State c;
        Check(net::clan::ParseState("st=1 day=3 pk=1 pks=4 pkc0=1 pkn0=2 pkg0=1 "
                                    "pkl0=2 pkr0=1 pkm0=Lila_B sc=2 sci0=1 scd0=3 "
                                    "scg0=0 scl0=2 scm0=Cameron", c),
              "0xE1 tails parse after the numeric key table");
        Check(c.st == 1 && c.day == 3 && c.perks.n == 1 && c.perks.streak == 4
              && c.perks.p[0].cat == 1 && c.perks.p[0].cap == 2
              && std::strcmp(c.perks.p[0].name, "Lila B") == 0,
              "perk tail snapshot (n / streak / donor)");
        Check(c.status.n == 1 && c.status.e[0].code == net::clan::card::core::kHungry
              && c.status.e[0].day == 3 && std::strcmp(c.status.e[0].name, "Cameron") == 0,
              "status tail snapshot");

        net::clan::State old;
        Check(net::clan::ParseState("st=1 day=3", old) && old.perks.n == 0
              && old.status.n == 0, "an old daemon sends neither tail");
    }

    // ---- clan-page-core: layout / asker / latch / awards / grids --------------

    void PageCoreTests()
    {
        using namespace net::clan::page;

        Check(C13_ST == 4 && C13_OVST == 2 && C13_SV_N == 20
              && C13_JD_ROWS == 7 && C13_JD_Y0 == 540.0f
              && C13_JD_DY == 176.0f && C13_JD_H == 166.0f && C13_JP == 5
              && C13_RDS_ROWS == 4 && C13_NTAB == 5 && C13_GR == 14
              && C13_MS_ROWS == 8 && C13_REFRESH_MS == 30000,
              "layout / tab / refresh constants match clan13.c");
        Check(C13_JT_X == 2400.0f && C13_JT_W == 1300.0f
              && C13_JT_Y0 == 900.0f && C13_JT_Y1 == 1880.0f
              && C13_JT_PT == 33.0f && C13_JT_LINE == 57.0f
              && C13_JT_CAP_H == 44.0f && C13_JT_GAP == 30.0f,
              "JT_* constants match the current clan13_widgets.py column");
        Check(kFirstAskMs == 2500 && kHaveAskMs == 5000
              && kStatsWaitMs == 3000 && kStatsPostRetryMs == 2500
              && kStatsPostWindowMs == 25000 && kStatsMaxTries == 4,
              "ask / stats retry timings match cl13_net_tick");

        // ORD[5][4] of cl13_net_tick, exactly (section 5 is the stats latch).
        const int want[C13_NTAB][4] = {
            {4, 3, 1, 2}, {1, 4, 3, 2}, {3, 1, 4, 2}, {6, 2, 1, 3}, {4, 1, 3, 2}
        };
        bool ordOk = true;
        for (int t = 0; t < C13_NTAB; ++t) {
            int got[4] = {};
            ordOk = ordOk && AskOrder(t, got, 4) == 4;
            for (int k = 0; k < 4; ++k) ordOk = ordOk && got[k] == want[t][k];
        }
        Check(ordOk, "per-tab ask order is the ext's ORD[5][4]");
        Check(ClampTab(-1) == 4 && ClampTab(7) == 2
              && !InAskOrder(T_OV, 5) && InAskOrder(T_JR, 6),
              "tab wrap and tab section membership");

        // test_clan13_tabswitch.py: settle before the tab changes.
        TabSwitch sw;
        bool settleOk = true;
        const int seq[] = { 3, 3, 1, 4, 0, 2, 3, 1, 4, 2 };
        for (int t : seq) {
            const int prev = sw.tab;
            const bool changed = SwitchTab(sw, t);
            if (changed) {
                settleOk = settleOk && sw.prev == prev && sw.tab == ClampTab(t);
                for (int k = 0; k < C13_NTAB; ++k)
                    settleOk = settleOk && sw.alpha[k] == 1;  // settled first
            }
            settleOk = settleOk && changed == (ClampTab(t) != prev);
        }
        SettleTab(sw);
        Check(settleOk && sw.tab == 2 && sw.fx == 0 && sw.alpha[T_JR] == 1,
              "rapid tab switches settle every group before changing tab");

        // One request at a time; focused tab's sections first, then refresh.
        int have[8] = {};
        std::uint64_t due[8] = {};
        std::uint64_t now = 0;
        int ord[4] = {};
        const int n = AskOrder(T_JR, ord, 4);
        Check(n == 4 && NextSection(ord, n, have, due, nullptr, now) == 6,
              "journal tab asks section 6 first");
        have[6] = 1;
        now = 100;
        Check(NextSection(ord, n, have, due, nullptr, now) == 2,
              "then the rest of the journal tab's order");
        std::uint64_t nextAsk[8] = {};
        nextAsk[2] = 1000;
        Check(NextSection(ord, n, have, due, nextAsk, now) == 1,
              "a section on backoff is skipped");
        Check(NextSection(kLegacyOrder, 6, have, due, nullptr, now) == 1,
              "the legacy six-section cycle is unchanged with no tab");
        Check(AskBackoff(false) == 2500 && AskBackoff(true) == 5000,
              "ordinary backoff is 2500 then 5000 ms");
        have[1] = 1;
        due[1] = 100;
        Check(!SectionDue(1, have, due, 30000 - 1)
              && SectionDue(1, have, due, 30100),
              "a fetched section is re-asked after C13_REFRESH_MS");

        // Section 5: accept asked day or an older daemon's day 0; re-ask a
        // different day; retry empty post replies for 25 s, max 4 asks.
        StatsProgress p;
        AcceptStatsReply(3, 3, 2, false, 1000, 0, p);
        Check(p.got && p.tries == 0, "match stats of the asked day accepted");
        AcceptStatsReply(3, 0, 2, false, 1100, 0, p);
        Check(p.got, "day 0 from an older daemon accepted");
        AcceptStatsReply(3, 7, 2, false, 1200, 0, p);
        Check(!p.got && p.next == 1200 && !p.wait,
              "a reply for another raid is re-asked immediately");
        AcceptStatsReply(3, 3, 0, true, 2000, 0, p);
        Check(!p.got && p.next == 4500 && p.tries == 0,
              "empty post-match reply retries at +2500 ms");
        AcceptStatsReply(3, 3, 0, true, 25000, 0, p);
        Check(p.got, "empty post-match reply after 25 s is accepted");
        AcceptStatsReply(3, 3, 0, true, 0, 0, p);
        Check(!p.got && StatsAskAction(true, p, false, true, 2499)
              == StatsAction::None
              && StatsAskAction(true, p, false, true, 2500)
              == StatsAction::Ask
              && StatsAskAction(true, p, true, true, 2500)
              == StatsAction::None
              && StatsAskAction(true, p, false, false, 2500)
              == StatsAction::None,
              "section 5 waits 2500 ms, one ask at a time, daemon probed");
        p.wait = true;
        Check(StatsAskAction(true, p, false, true, 99999) == StatsAction::None,
              "a section-5 ask already in flight is not repeated");
        p.wait = false;
        Check(StatsWaitDeadline(2500) == 5500,
              "no reply within 3000 ms releases xs_wait");
        p.wait = false;
        p.tries = kStatsMaxTries;
        p.got = false;
        Check(StatsAskAction(true, p, false, true, 99999)
              == StatsAction::GiveUp,
              "match stats give up after 4 tries");

        // Post-match day: ask days-done + 1, clamp days done to 0..83.
        Check(PostAskDay(0) == 1 && PostAskDay(82) == 83
              && ClampedPostAskDay(0) == 1 && ClampedPostAskDay(83) == 84
              && ClampedPostAskDay(-4) == 1 && ClampedPostAskDay(500) == 84
              && ClampAskDay(-3) == 1 && ClampAskDay(90) == 84,
              "post-match ask day = days done + 1, clamped to 1..84");
        Check(PostDoneDays(-4) == 0 && PostDoneDays(90) == 83
              && WeekOfDoneDays(0) == 1 && WeekOfDoneDays(83) == 12
              && DowOfDoneDays(0) == 1 && DowOfDoneDays(6) == 7
              && DowOfDoneDays(7) == 1,
              "clamped day maps to week 1..12 and day of week 1..7");

        // Seen sidecar: parse "jid day" and fold the newest ids from a reply.
        Seen s;
        Check(SeenParse("123 7", s) && s.jid == 123 && s.day == 7,
              "seen sidecar parses both fields");
        Check(SeenParse("456", s) && s.jid == 456 && s.day == 0,
              "a day-less seen sidecar is tolerated (ext sscanf rule)");
        Check(!SeenParse("", s), "an empty seen sidecar is not a valid line");
        Data sd;
        sd.nj = 2; sd.j[0].id = 100; sd.j[1].id = 120;
        sd.nd = 2; sd.d[0].id = 90;  sd.d[1].id = 130;
        sd.nm = 1; sd.m[0].day = 12;
        s = FoldSeen(sd, s);
        char seenLine[32];
        FormatSeen(seenLine, sizeof seenLine, s);
        Check(s.jid == 130 && s.day == 12
              && std::strcmp(seenLine, "130 12\n") == 0
              && SeenEqual(s, FoldSeen(sd, s)),
              "seen fold takes max journal / day id and raid day");

        // Awards: rare stats first, one per player, deaths need a top >= 2.
        Player x[4] = {};
        x[0].execs = 2;
        x[1].revives = 1;
        x[2].heads = 3;
        x[3].deaths = 2;
        Award aw[4];
        Awards(x, 4, aw);
        Check(aw[0].stat == 1 && aw[0].lead && aw[1].stat == 2 && aw[1].lead
              && aw[2].stat == 3 && aw[2].lead && aw[3].stat == 5
              && aw[3].lead,
              "awards hand executions / revives / headshots / deaths to leaders");
        Player lone[1] = {};
        lone[0].deaths = 1;
        Award loneAw[1];
        Awards(lone, 1, loneAw);
        Check(loneAw[0].stat == 5 && !loneAw[0].lead,
              "a single death is not a lead, but can be a fallback award");
        Player none[1] = {};
        Award noneAw[1];
        Awards(none, 1, noneAw);
        Check(noneAw[0].stat == -1, "all-zero stats award nothing");
        Player tie[2] = {};
        tie[0].kills = 5; tie[0].parts = 10;
        tie[1].kills = 5; tie[1].parts = 1;
        Award tieAw[2];
        Awards(tie, 2, tieAw);
        Check(tieAw[0].stat == 4 && tieAw[1].stat == 0,
              "parts leader gets parts, the tied downer falls back to DOWNS");
        Check(std::strcmp(AwardWord(1), "EXECUTIONS") == 0
              && std::strcmp(AwardWord(5), "DEATHS") == 0
              && std::strcmp(AwardRole(1, 1), "EXECUTIONER") == 0
              && std::strcmp(AwardRole(1, 0), "FINISHER") == 0
              && std::strcmp(AwardRole(-1, 0), "SURVIVOR") == 0
              && std::strcmp(AwardExpr(5, 1), "dead") == 0,
              "award words, lead roles and faces match the ext");

        Player sect[3] = {};
        sect[0].team = 0; sect[0].parts = 2; sect[0].kills = 1;
        sect[1].team = 0; sect[1].parts = 5; sect[1].kills = 0;
        sect[2].team = 1; sect[2].parts = 9; sect[2].kills = 9;
        int si[3] = {};
        Check(PlayerSection(sect[0], 0) == 0 && PlayerSection(sect[2], 0) == 1
              && PlayerSection(sect[0], -1) == 0
              && PlayerSection(sect[2], -1) == 1,
              "match-stats sections put our team first when known");
        Check(OrderPlayers(sect, 3, 0, 0, si, 3) == 2 && si[0] == 1 && si[1] == 0
              && OrderPlayers(sect, 3, 0, 1, si, 3) == 1 && si[0] == 2,
              "player rows are sorted by parts then downs");

        // Grids / row clipping: cl13_grid built from a parsed snapshot.
        Check(RaidWeek(0) == 1 && RaidWeek(1) == 1
              && RaidWeek(7) == 1 && RaidWeek(8) == 2,
              "raid rows are grouped by 7-day weeks");
        Data gd;
        gd.nu = 2;
        gd.np = 3;
        std::strcpy(gd.p[0].role, "LEAD");
        std::strcpy(gd.p[1].role, "GUARD");
        std::strcpy(gd.p[2].role, "LEAD");
        gd.nm = 3;
        gd.m[0].day = 1; gd.m[1].day = 8; gd.m[2].day = 15;
        gd.jtop = 2;
        gd.nd = 3;
        gd.d[0].day = 1; gd.d[0].week = 1;
        gd.d[1].day = 2; gd.d[1].week = 1;
        gd.d[2].day = 8; gd.d[2].week = 2;
        Grid grid;
        BuildGrid(gd, T_OV, grid);
        Check(grid.nrow == 1 && grid.ncol[0] == 2, "overview status grid");
        BuildGrid(gd, T_SV, grid);
        Check(grid.nrow == 2 && grid.ncol[0] == 2 && grid.ncol[1] == 1
              && grid.item[0][0] == 0 && grid.item[0][1] == 2
              && grid.item[1][0] == 1,
              "survivors grid groups by first-seen role");
        BuildGrid(gd, T_RD, grid);
        Check(grid.nrow == 3 && grid.key[0] == 1 && grid.key[1] == 2
              && grid.key[2] == 3, "raids grid groups by week, newest first");
        BuildGrid(gd, T_JR, grid);
        Check(grid.nrow == 2 && grid.key[0] == 2 && grid.key[1] == 1
              && grid.ncol[0] == 1 && grid.ncol[1] == 2,
              "journal grid walks weeks from newest to oldest");
        GridView gv;
        gv.fr[T_JR] = 1; gv.fc[T_JR] = 1; gv.want[T_JR] = 1;
        Check(GridFocus(T_JR, grid, gv) == 1 && gv.roff[T_JR] == 0,
              "grid focus stays on the newest journal day");
        Check(GridStep(T_JR, grid, gv, 0, 1) && gv.fr[T_JR] == 0
              && gv.fc[T_JR] == 0,
              "moving right past the last journal day runs into the next week");
        BuildGrid(gd, T_MS, 10, grid);
        Check(grid.nrow == 10 && grid.ncol[0] == 1
              && kViewRows[T_MS] == C13_MS_ROWS,
              "missions grid keeps 10 rows, C13_MS_ROWS of them visible");
        Check(SlideWindowOffset(10, 7, 8, 0) == 2
              && SlideWindowOffset(10, 7, 6, 2) == 2
              && SlideWindowOffset(3, 7, 2, 0) == 0,
              "focus window slides minimally and clamps at the ends");
        Check(JournalRowOffset(10, 8, 0) == 2
              && RaidRowOffset(10, 8, 0) == 5
              && MatchRowOffset(10, 8, 0) == 1,
              "journal / raid / match row heights clip the same window");
        const int src[5] = { 10, 11, 12, 13, 14 };
        int dst[3] = {};
        Check(ClipRows(src, 5, 2, dst, 3) == 3 && dst[0] == 12 && dst[2] == 14
              && ClipRows(src, 5, 5, dst, 3) == 0,
              "row clipper bounds the visible slice");
        Check(JournalRoom(C13_JT_Y0) == 16 && JournalRoom(C13_JT_Y1) <= 0,
              "journal pane room follows the JT_Y0/JT_Y1 limits");
    }

    // ---- clan-page-core parse / wrap -----------------------------------------

    void PostMatchTests()
    {
        using namespace net::clan::page;
        Check(PostWon(0, 0, 1, 0) == 1 && PostWon(1, 0, 1, 0) == 0,
              "post won uses the native winner byte and our team");
        Check(PostWon(kPostDrawWinner, 0, 9, 1) == -1,
              "post won maps the native draw byte to -1");
        Check(PostWon(-1, 0, 5, 3) == 1 && PostWon(-1, 0, 3, 5) == 0
              && PostWon(-1, 0, 4, 4) == -1,
              "post won's lives fallback is from our point of view");
        Check(PostWon(-1, -1, 9, 0) == -1,
              "post won never guesses a winner without a team");

        char map[32]{};
        PostMapName(map, sizeof map, "supermarket");
        Check(std::strcmp(map, "SUPERMARKET") == 0, "post map uppercases ASCII");
        PostMapName(map, sizeof map, nullptr);
        Check(std::strcmp(map, "MATCH") == 0, "post map falls back to MATCH");
        char small[4]{};
        PostMapName(small, sizeof small, "abcdef");
        Check(std::strcmp(small, "ABC") == 0 && sizeof small == 4,
              "post map truncates and stays NUL-terminated");
        PostMapName(nullptr, 8, "supermarket"); // no crash on a null sink

        const uint64_t stamp = 100000;
        Check(!ScoreboardAdvance(2, true, false, false, stamp, stamp).push,
              "scoreboard phase 2 does not push");
        Check(ScoreboardAdvance(0, false, false, false, stamp, 0).phase == 2
              && !ScoreboardAdvance(0, false, false, false, stamp, 0).push,
              "no report means no scoreboard");
        Check(ScoreboardAdvance(0, false, true, false, stamp, stamp).phase == 0,
              "a blocked scoreboard waits on phase 0");
        Check(ScoreboardAdvance(0, false, false, true, stamp, stamp).phase == 2,
              "t2r-no-clan13.txt skips the scoreboard");
        const ScoreboardDecision push = ScoreboardAdvance(0, false, false, false, stamp, stamp);
        Check(push.phase == 1 && push.push && !push.close,
              "an unblocked report pushes the scoreboard");
        Check(!ScoreboardAdvance(1, true, false, false, stamp + kSbWatchdogMs - 1, stamp).close,
              "the watchdog does not fire a millisecond early");
        const ScoreboardDecision watchdog =
            ScoreboardAdvance(1, true, false, false, stamp + kSbWatchdogMs, stamp);
        Check(watchdog.phase == 2 && watchdog.close,
              "the watchdog closes a stuck scoreboard");
        Check(ScoreboardAdvance(1, false, false, false, stamp + kSbWatchdogMs, stamp).phase == 2
              && !ScoreboardAdvance(1, false, false, false, stamp + kSbWatchdogMs, stamp).close,
              "a scoreboard that left on its own needs no watchdog pop");
        Check(ScoreboardAdvance(1, true, false, false, stamp - 1, stamp).phase == 1,
              "a clock earlier than the stamp cannot underflow the watchdog");
    }

    void PageParseTests()
    {
        using namespace net::clan::page;
        Data d;
        char sec1[] =
            "H\t2\t3\tW\t50\tSTEADY\t12\t3\n"
            "P\tAnn\tLEAD\th\tALIVE\texpr\tpx1\tBOND\tsister\ttag\tlately\tic\n";
        // The H row is a header, not a data row (the ext's Cl13Parse returns
        // only the counted P/J/Q/D/G/... rows, not the H line).
        Check(Parse(d, 1, sec1) == 1 && d.ok && d.week == 2 && d.dow == 3
              && d.fk == 'W' && d.morale == 50 && d.alive == 12 && d.np == 1,
              "section 1 header + roster parsed");
        Check(std::strcmp(d.p[0].name, "Ann") == 0 && d.p[0].st == 'h'
              && std::strcmp(d.p[0].pid, "px1") == 0, "roster fields");

        char sec2[] =
            "H\t2\t3\tW\t50\tSTEADY\t12\t3\n"
            "J\t9\tc\tT3\tb3\tgood\ta1\t3\t9\t2\t\t\t0\n"
            "J\t8\tc\tOTHER\tbo\t\t\t0\t8\t2\t\t\t0\n"
            "J\t7\tc\tT2\tb2\t\ta1\t2\t7\t2\t\t\t0\n"
            "J\t6\tc\tT1\tb1\t\ta1\t1\t6\t2\t\t\t0\n";
        Check(Parse(d, 2, sec2) == 4 && d.nj == 4, "hand made journal parsed");
        int cards[C13_NJ], thread[8];
        const int nc = Cards(d, cards, C13_NJ);
        Check(nc == 2 && cards[0] == 0 && cards[1] == 1,
              "cards: one per arc, newest step first");
        const int tn = Thread(d, 0, thread, 4);
        Check(tn == 3 && d.j[thread[0]].step == 1 && d.j[thread[2]].step == 3,
              "thread oldest -> newest");
        const int tn2 = Thread(d, 0, thread, 2);
        Check(tn2 == 2 && d.j[thread[0]].step == 2 && d.j[thread[1]].step == 3,
              "thread capped to the newest 2 steps");
        Check(Thread(d, 1, thread, 4) == 1 && thread[0] == 1,
              "a row without an arc is its own card");

        char garbage[] = "zzz";
        Check(Parse(d, 2, garbage) == -1, "garbage refused");
        Check(Parse(d, 6, const_cast<char*>("H")) == -1, "short header refused");

        char st5[] =
            "H\t2\t3\tW\t50\tSTEADY\t12\t3\n"
            "X\t3\tHill\t1\t2\n"
            "Q\tAnn\t0\t1\t5\t3\t2\t2\t1\t1\t320\t0\t104\n"
            "Q\tBob\t1\t0\t-1\t-1\t-1\t-1\t-1\t-1\t-1\t1\n";
        Check(Parse(d, 5, st5) == 3 && d.xn == 2 && d.xday == 3
              && d.xwin == 1 && std::strcmp(d.xmap, "Hill") == 0 && d.have[5],
              "match stats parsed");
        Check(std::strcmp(d.x[0].name, "Ann") == 0 && d.x[0].me
              && d.x[0].kills == 5 && d.x[0].deaths == 2 && d.x[0].parts == 320
              && d.x[1].team == 1 && d.x[1].kills == -1 && d.x[1].left,
              "match stats fields");
        Check(d.x[0].head == 104 && d.x[1].head == 0,
              "head id read (older daemon rows have none)");

        char sec6[] =
            "H\t3\t1\tW\t60\tSTEADY\t11\t2\n"
            "K\t1\t84\n"
            "D\t0\t1\t1\t101\tFOUNDING\tcalm\tHill\t1\t4\t4\t3\t3\t0\t0\t0\n"
            "D\t1\t2\t1\t102\tDAY ONE\tcalm\tHill\t0\t2\t4\t2\t3\t1\t1\t1\n"
            "G\t1\tTHE FIRST DAY\twe made it through the first night\n";
        Check(Parse(d, 6, sec6) == 4 && d.nd == 2 && d.ng == 1
              && d.jweek == 1 && d.jtop == 84, "section 6 journal page parsed");
        int rows[C13_ND], paras[C13_NG];
        Check(WeekRows(d, 1, rows, C13_ND) == 2 && rows[0] == 0 && rows[1] == 1,
              "journal week rows in file order");
        Check(DayParas(d, 1, paras, C13_NG) == 1 && paras[0] == 0,
              "a day's paragraphs grouped");
        Check(std::strcmp(d.d[1].title, "DAY ONE") == 0 && d.d[1].fresh,
              "journal day fields");

        char empty[] = "";
        Check(Parse(d, 5, empty) == 0 && d.have[5] && d.xn == 0,
              "empty section 5 reply (older daemon)");

        // Clip / Wrap: pure text, the caller supplies Est (the ext uses the
        // engine's text measurement).
        char out[128];
        Clip(out, sizeof out, "one two three four five six seven eight", 8.0f * 0.7f,
             1.0f, 2, Est);
        Check(std::strstr(out, "one") == out && std::strstr(out, "...") != nullptr,
              "clip ends the last line with '...'");
        Wrap(out, sizeof out, "one two\n\nthree four five", 12.0f * 0.7f, 1.0f, 4, Est);
        Check(std::strstr(out, "one two\n\nthree four") != nullptr,
              "wrap keeps explicit paragraph breaks");
    }

    void RollCallTests()
    {
        net::clan::page::Data d;
        char text[] = "H ignored\nE\tw\t7\t2\t38\t31\t49\nR\tLILA\tW/f/204/happy\n";
        Check(net::clan::page::ParseRollCall(d, text) == 1,
              "section 7 parses one roll-call face");
        Check(d.have[net::clan::page::C13_NR] && d.roll.kind == 'w' && d.roll.remembered == 38
              && std::strcmp(d.roll.name[0], "LILA") == 0, "roll-call snapshot fields");

        char empty[] = "";
        Check(net::clan::page::ParseRollCall(d, empty) == 0
              && d.have[net::clan::page::C13_NR] && d.roll.count == 0,
              "an empty section-7 reply is a settled empty roll");

        using net::clan::page::RollCallRetryDue;
        Check(!RollCallRetryDue(0, 1000, 1000), "the first ask is immediate, not a retry");
        Check(!RollCallRetryDue(1, 1600, 1000), "a retry waits more than 600 ms");
        Check(RollCallRetryDue(1, 1601, 1000), "a retry goes out after 600 ms");
        Check(!RollCallRetryDue(net::clan::page::kRollCallMaxAsks, 5000, 1000),
              "four asks is the cap");
    }

} // namespace

int main()
{
    StateTests();
    TailTests();
    PageCoreTests();
    PostMatchTests();
    PageParseTests();
    RollCallTests();
    std::printf("%s\n", fails ? "CLAN_CORE_TEST_FAIL" : "CLAN_CORE_TEST_OK");
    return fails ? 1 : 0;
}
