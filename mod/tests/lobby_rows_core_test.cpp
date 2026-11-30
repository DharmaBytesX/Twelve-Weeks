// Standalone harness for the pure lobby-row widget mapping:
//   g++ -std=c++17 -Wall -Wextra -Werror -pedantic -I mod/src/net/social
//       mod/tests/lobby_rows_core_test.cpp -o /tmp/lobby_rows_core_test
//       && /tmp/lobby_rows_core_test
//
// Covers the friends13.c lobby tab / ready / status rules; no game headers.

#include "lobby-rows-core.hpp"

#include <cstdio>

namespace {

    using namespace net::social::lobby_rows::core;

    int fails = 0;
    void Check(bool ok, const char* what)
    {
        std::printf("%s %s\n", ok ? "ok  " : "FAIL", what);
        if (!ok) ++fails;
    }

} // namespace

int main()
{
    const bool enemy[3] = { false, true, false };
    Check(MatchTab(0, enemy, 3) == Tab::Blue
          && MatchTab(1, enemy, 3) == Tab::Blue
          && MatchTab(2, enemy, 3) == Tab::Red
          && MatchTab(3, enemy, 3) == Tab::Blue
          && MatchTab(4, enemy, 3) == Tab::None,
          "MATCH FOUND tabs put us first, then our team, then the enemy");

    Check(SearchTab(0, 1, false) == Tab::None
          && SearchTab(1, 1, false) == Tab::Blue
          && SearchTab(2, 2, false) == Tab::Red
          && SearchTab(3, 3, false) == Tab::Grey
          && SearchTab(4, 0, false) == Tab::None,
          "SEARCHING tabs start at row 1 and follow the relative markers");
    Check(SearchTab(1, 1, true) == Tab::None,
          "a persistent lobby has no relative tabs");

    const int mates[2] = { 1, 0 };
    Check(PartyTab(0, false, false, mates, 2) == Tab::Grey
          && PartyTab(0, true, false, mates, 2) == Tab::Green
          && PartyTab(0, false, true, mates, 2) == Tab::Green
          && PartyTab(1, false, false, mates, 2) == Tab::Green
          && PartyTab(2, false, false, mates, 2) == Tab::Grey,
          "pre-search party tabs follow ready / leader bits");

    Check(PartyReady(false, true, false, false) == Ready::NotReady
          && PartyReady(false, true, true, false) == Ready::Ready
          && PartyReady(true, true, false, false) == Ready::None
          && PartyReady(false, false, false, true) == Ready::None,
          "a found match or a claimed row drops the party ready line");

    Check(LobbyStatus(0, 0, false) == Status::Ready
          && LobbyStatus(1, 1, false) == Status::Ready
          && LobbyStatus(2, 2, false) == Status::InSummary
          && LobbyStatus(3, 3, false) == Status::New
          && LobbyStatus(4, 0, true) == Status::Open
          && LobbyStatus(5, 0, false) == Status::None,
          "lobby statuses use READY / summary / NEW / OPEN for bounded rows");

    std::printf("lobby-rows-core: %s\n", fails ? "FAILED" : "all tests passed");
    return fails ? 1 : 0;
}
