// Standalone harness for the pure interrogation core (no game headers / no Windows):
//   g++ -std=c++17 -Wall -Wextra -Werror -pedantic -I mod/src/net/interrogation
//       mod/tests/interrogation_core_test.cpp -o /tmp/interrogation_core_test && /tmp/interrogation_core_test
//
// Covers the wire parse, reply parse, live predicate, part awards, tie-break
// bonus, and lockbox position lookup.

#include "interrogation-core.hpp"

#include <cstdio>
#include <cstring>

namespace {

    using namespace net::interrogation::core;

    int fails = 0;
    void Check(bool ok, const char* what)
    {
        std::printf("%s %s\n", ok ? "ok  " : "FAIL", what);
        if (!ok) ++fails;
    }

    // A tiny lockbox table: map 0 team 0 has 2 candidates; other maps/teams empty.
    Lockbox g_tables[2][2] = {};
    Lockbox TableOf(int map, int team)
    {
        if (map < 0 || map >= 2 || team < 0 || team >= 2) return Lockbox{};
        return g_tables[team][0]; // ignore map index beyond range check for the test
    }

    void WireTests()
    {
        uint8_t buf[3] = {5, 1, 2};
        Wire w;
        Check(ParseWire(buf, sizeof buf, w) && w.victim == 5 && w.state == kStart && w.killer == 2,
              "start wire parses");

        uint8_t done[3] = {5, 2, 0xff};
        Check(ParseWire(done, sizeof done, w) && w.state == kDone, "done wire parses");

        uint8_t stopped[3] = {5, 3, 1};
        Check(ParseWire(stopped, sizeof stopped, w) && w.state == kStopped, "stopped wire parses");

        uint8_t dial[3] = {0, 4, 0};
        Check(ParseWire(dial, sizeof dial, w) && w.state == kDialTick, "dial tick wire parses");

        uint8_t unlock[3] = {1, 5, 3};
        Check(ParseWire(unlock, sizeof unlock, w) && w.state == kUnlockInterrupted, "unlock interrupted wire parses");

        Check(!ParseWire(buf, 2, w), "a 2-byte body is rejected");
        Check(!ParseWire(nullptr, 3, w), "a null body is rejected");
    }

    void ReplyTests()
    {
        ReplyState s;
        ParseReply("on=1 map=3 team=1 need=5 kpi=1 p0=2 p1=4 rev0=0 rev1=1 box0=0 box1=2 st0=1 st1=3 h0=50 h1=100 win=1 ended=0 hold=18 sp=3", s);
        Check(s.ok == 1 && s.on == 1 && s.map == 3 && s.team == 1 && s.need == 5 && s.kpi == 1,
              "reply parses header fields");
        Check(s.p[0] == 2 && s.p[1] == 4 && s.rev[0] == 0 && s.rev[1] == 1,
              "reply parses p / rev");
        Check(s.box[0] == 0 && s.box[1] == 2 && s.st[0] == 1 && s.st[1] == 3,
              "reply parses box / st");
        Check(s.h[0] == 50 && s.h[1] == 100 && s.win == 1 && s.ended == 0 && s.hold == 18.0f && s.sp == 3,
              "reply parses h / win / hold / sp");

        ParseReply("on=0", s);
        Check(s.ok == 1 && s.on == 0 && s.need == 0 && s.win == -1,
              "on=0 reply is still a valid reply");

        ParseReply(nullptr, s);
        Check(s.ok == 0 && s.on == 0 && s.win == -1, "missing reply is zeroed");
    }

    void NeedTests()
    {
        ReplyState s;
        s.need = 0;
        Check(Need(s) == 5, "missing need defaults to 5");
        s.need = 3;
        Check(Need(s) == 3, "an explicit need is kept");
    }

    void LiveTests()
    {
        ReplyState s; s.ok = 1; s.on = 1;
        Check(Live(s, 6, false) == true, "substate 6 + on=1 is live");
        Check(Live(s, 5, false) == false, "substate 5 (not in match) is not live");
        Check(Live(s, 6, true) == false, "t2r-no-interrogation.txt opts out");
        s.ok = 0;
        Check(Live(s, 6, false) == false, "no reply yet is not live");
    }

    void AwardTests()
    {
        Check(AwardDeny() == 50, "interrogation denied = 50 parts");
        Check(AwardUnlock() == 30, "unlock interrupted = 30 parts");
        Check(AwardStage() == 250, "lockbox stage = 250 parts");
    }

    void BonusTests()
    {
        const char* label = nullptr;
        // winner opened its box -> Blowout Win 1000
        Check(MatchBonus(0, 5, 2, 3, 0, &label) == 1000 &&
              label && std::strcmp(label, "Blowout Win") == 0, "box opened -> blowout win");

        // server recorded the win -> Blowout Win 1000
        Check(MatchBonus(0, 5, 2, 0, 0, &label) == 1000 &&
              std::strcmp(label, "Blowout Win") == 0, "server win -> blowout win");

        // intel differ by >= 3 -> Clear Victory 600
        Check(MatchBonus(0, 5, 2, 0, -1, &label) == 600 &&
              std::strcmp(label, "Clear Victory") == 0, "difference >= 3 -> clear victory");

        // differ by exactly 2 -> Minor Win 300
        Check(MatchBonus(0, 5, 3, 0, -1, &label) == 300 &&
              std::strcmp(label, "Minor Win") == 0, "difference == 2 -> minor win");

        // equal intel, no box opened -> no bonus
        Check(MatchBonus(0, 5, 5, 0, -1, &label) == 0 && label == nullptr,
              "equal intel -> no bonus");

        // invalid win -> no bonus
        Check(MatchBonus(-1, 5, 2, 0, -1, &label) == 0, "invalid win -> no bonus");
    }

    void LockboxTests()
    {
        // map 0 team 0: 2 candidates at (1,2,3) and (4,5,6), box index 1
        g_tables[0][0].n = 2;
        g_tables[0][0].pos[0][0] = 1; g_tables[0][0].pos[0][1] = 2; g_tables[0][0].pos[0][2] = 3;
        g_tables[0][0].pos[1][0] = 4; g_tables[0][0].pos[1][1] = 5; g_tables[0][0].pos[1][2] = 6;
        g_tables[0][0].yaw[0] = 0.5f; g_tables[0][0].yaw[1] = 1.5f;

        ReplyState s; s.map = 0; s.team = 0; s.box[0] = 1;
        float p[3] = {-1, -1, -1};
        Check(LockboxPos(s, 0, TableOf, p) == true &&
              p[0] == 4.0f && p[1] == 5.0f && p[2] == 6.0f, "chosen candidate position");

        float y = 0;
        Check(LockboxYaw(s, 0, TableOf, y) == true && y == 1.5f, "chosen candidate yaw");

        // unknown box wraps: box=5 % 2 = 1 -> candidate 1
        s.box[0] = 5;
        Check(LockboxPos(s, 0, TableOf, p) == true && p[0] == 4.0f, "box index wraps");

        // no candidates -> false
        g_tables[0][1].n = 0;
        Check(LockboxPos(s, 1, TableOf, p) == false, "no candidates -> false");

        // bad map / team -> false
        ReplyState bad; bad.map = 99;
        Check(LockboxPos(bad, 0, TableOf, p) == false, "bad map -> false");
    }

} // namespace

int main()
{
    WireTests();
    ReplyTests();
    NeedTests();
    LiveTests();
    AwardTests();
    BonusTests();
    LockboxTests();
    std::printf("%s\n", fails ? "INTERROGATION_CORE_TEST_FAIL" : "INTERROGATION_CORE_TEST_OK");
    return fails ? 1 : 0;
}
