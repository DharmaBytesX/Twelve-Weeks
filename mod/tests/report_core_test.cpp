// Standalone harness for the pure report core (no game headers / no Windows):
//   g++ -std=c++17 -Wall -Wextra -Werror -pedantic -I mod/src/net/report
//       mod/tests/report_core_test.cpp -o /tmp/report_core_test && /tmp/report_core_test

#include "report-core.hpp"

#include <cstdio>
#include <cstring>

namespace {
    using namespace net::report::core;
    int fails = 0;
    void Check(bool ok, const char* what) { std::printf("%s %s\n", ok ? "ok  " : "FAIL", what); if (!ok) ++fails; }
}

int main()
{
    // constants
    Check(kReasons == 7, "RP_N 7");
    Check(kBits[0] == 32 && kBits[1] == 64 && kBits[2] == 128 && kBits[3] == 128
        && kBits[4] == 128 && kBits[5] == 8 && kBits[6] == 16, "RP_BITS");
    Check(std::strcmp(kTag[0], "CHEATING") == 0 && std::strcmp(kTag[1], "EXPLOITING") == 0
        && std::strcmp(kTag[2], "VOICE ABUSE") == 0 && std::strcmp(kTag[3], "CHAT ABUSE") == 0
        && std::strcmp(kTag[4], "OFFENSIVE NAME") == 0 && std::strcmp(kTag[5], "GRIEFING") == 0
        && std::strcmp(kTag[6], "OTHER") == 0, "RP_TAG");
    Check(kMaxText == 200 && kMaxTextWire == 600, "200 ui / 600 wire");

    // name matching
    Check(NameEq("Andy", "andy"), "name case-insensitive");
    Check(!NameEq("Andy", "and"), "no partial match");
    Check(!NameEq(nullptr, "x"), "null rejected");
    Check(!NameEq("x", nullptr), "null rejected 2");
    {
        char a[32]; std::snprintf(a, sizeof a, "0123456789012345678901234567890"); // server name cut to 31
        Check(NameEq(a, "0123456789012345678901234567890EXTRA"), "len>=31 strncasecmp prefix");
    }

    // row ok
    Check(RowOk("Bob", false), "real row");
    Check(!RowOk("Bob", true), "self rejected");
    Check(!RowOk("PLAYER 1", false), "PLAYER n rejected");
    Check(!RowOk("-", false), "dash rejected");
    Check(!RowOk("", false), "empty rejected");

    // wrap text
    {
        char o[128];
        WrapText(0, "walls", o, sizeof o); Check(std::strcmp(o, "[CHEATING] walls") == 0, "[tag] text");
        WrapText(2, nullptr, o, sizeof o); Check(std::strcmp(o, "[VOICE ABUSE]") == 0, "[tag] only");
        WrapText(99, "x", o, sizeof o); Check(std::strcmp(o, "[OTHER] x") == 0, "bad reason -> OTHER");
    }

    // payload len
    Check(PayloadLen(0) == 64 + 1 + 1 + 1 + 8 + 2, "payload base");
    Check(PayloadLen(600) == 64 + 1 + 1 + 1 + 8 + 2 + 600, "payload 600");
    Check(PayloadLen(1000) == 64 + 1 + 1 + 1 + 8 + 2 + 600, "payload clamps 600");
    Check(PayloadLen(-1) == 64 + 1 + 1 + 1 + 8 + 2, "negative -> 0");

    // 0xD7 match list
    {
        const char* rep = "n=2\nm|abcdef12|10\nm|01234567|3\np|abcdef12|3|76561198000000000|Andy\np|01234567|1|76561198000000001|Bob\n";
        char mid[kMidLen + 1] = {}; int slot = -1, nm = -1, np = -1;
        Check(ParseMatchList(rep, "andy", mid, slot, &nm, &np), "named player found");
        Check(std::strcmp(mid, "abcdef12") == 0, "mid 8 hex");
        Check(slot == 3, "slot from newest match");
        Check(nm == 2, "match count"); Check(np == 1, "player count counts until slot found");
        char mid2[kMidLen + 1]; int s2 = -1;
        Check(!ParseMatchList(rep, "Nobody", mid2, s2), "not listed");
        Check(s2 == -1, "slot -1 when not found");
    }

    // 0xD5 report reply
    {
        int ok = -1; char code[64];
        Check(ParseReportReply("ok=1 code=R12", ok, code, sizeof code) && ok == 1
            && std::strcmp(code, "R12") == 0, "ok=1 code");
        Check(ParseReportReply("ok=0 err=too many reports today", ok, code, sizeof code)
            && ok == 0 && std::strcmp(code, "too many reports today") == 0, "ok=0 err");
    }

    // why text
    Check(std::strcmp(WhyText("too many reports today"), "YOU HAVE SENT TOO MANY REPORTS TODAY.") == 0, "too many");
    Check(std::strcmp(WhyText("already reported"), "YOU ALREADY REPORTED THIS PLAYER TODAY.") == 0, "already");
    Check(std::strcmp(WhyText("not listed"),
        "THIS PLAYER CAN NOT BE REPORTED FROM HERE. USE REPORT A PLAYER IN THE LAUNCHER.") == 0, "not listed");
    Check(std::strcmp(WhyText("no such player"),
        "THIS PLAYER CAN NOT BE REPORTED FROM HERE. USE REPORT A PLAYER IN THE LAUNCHER.") == 0, "no such player");
    Check(std::strcmp(WhyText("garbage"), "THE SERVER DID NOT ANSWER. TRY AGAIN.") == 0, "default");

    std::printf("%s\n", fails ? "REPORT_CORE_TEST_FAIL" : "REPORT_CORE_TEST_OK");
    return fails ? 1 : 0;
}
