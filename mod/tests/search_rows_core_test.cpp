// Standalone harness for the pure SEARCHING-row settext rewrite:
//   g++ -std=c++17 -Wall -Wextra -Werror -pedantic -I mod/src/net/social
//       mod/tests/search_rows_core_test.cpp -o /tmp/search_rows_core_test
//       && /tmp/search_rows_core_test
//
// Covers tools/ext/t2r-ext.c SrchNameWrite's marker cut, lobby suffixes and
// blank template rows; no game headers / no Windows.

#include "search-rows-core.hpp"

#include <cstdio>
#include <cstring>

namespace {

    using namespace net::social::search_rows::core;

    int fails = 0;
    void Check(bool ok, const char* what)
    {
        std::printf("%s %s\n", ok ? "ok  " : "FAIL", what);
        if (!ok) ++fails;
    }

    void MarkerTests()
    {
        Rewrite r = RewriteName("Ellie [T1]", false);
        Check(std::strcmp(r.text, "Ellie") == 0 && r.tab == 1,
              "[T1] is cut and remembered as our team");

        r = RewriteName("Abby [T2]", false);
        Check(std::strcmp(r.text, "Abby") == 0 && r.tab == 2,
              "[T2] is cut and remembered as the enemy");

        r = RewriteName("Sam (party lead - not searching)", false);
        Check(std::strcmp(r.text, "Sam") == 0 && r.tab == 3,
              "a party mate who stopped searching shows the bare name");

        r = RewriteName("No marker", false);
        Check(std::strcmp(r.text, "No marker") == 0 && r.tab == 0,
              "an unmarked name is kept verbatim");
    }

    void LobbyTests()
    {
        Rewrite r = RewriteName("Ellie (lobby)", false);
        Check(std::strcmp(r.text, "Ellie") == 0 && r.lobby == kLobbyBack,
              "(lobby) means a member is back (READY)");

        r = RewriteName("Abby (summary)", false);
        Check(std::strcmp(r.text, "Abby") == 0 && r.lobby == kLobbySummary && r.tab == 3,
              "(summary) means IN SUMMARY and a grey tab");

        r = RewriteName("Sam (new)", false);
        Check(std::strcmp(r.text, "Sam") == 0 && r.lobby == kLobbyNew,
              "(new) means a player straight from the queue");

        r = RewriteName("SEARCHING", true);
        Check(r.text[0] == 0 && r.openSeat,
              "a template SEARCHING row is blanked while a lobby search owns the rows");

        r = RewriteName("SZUKANIE", false);
        Check(std::strcmp(r.text, "SZUKANIE") == 0 && !r.openSeat,
              "without a lobby search the template row is left alone");

        r = RewriteName("Ellie [T1] (lobby)", false);
        Check(std::strcmp(r.text, "Ellie") == 0 && r.tab == 1 && r.lobby == kLobbyBack,
              "the team marker and the lobby suffix are both cut from one write");
    }

    void SeatTests()
    {
        Check(SeatText("") && SeatText("SEARCHING") && SeatText("SZUKANIE"),
              "empty and template rows are open seats");
        Check(SeatText("OPEN SEAT") && SeatText("WOLNE MIEJSCE"),
              "explicit OPEN SEAT markers are open seats");
        Check(!SeatText("Ellie") && !SeatText("Abby (lobby)"),
              "real names are not seats");
    }

} // namespace

int main()
{
    MarkerTests();
    LobbyTests();
    SeatTests();
    std::printf("search-rows-core: %s\n", fails ? "FAILED" : "all tests passed");
    return fails ? 1 : 0;
}
