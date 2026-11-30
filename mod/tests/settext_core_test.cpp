// Standalone harness for the pure settext string rules:
//   g++ -std=c++17 -Wall -Wextra -Werror -pedantic -I mod/src/net/ui
//       mod/tests/settext_core_test.cpp -o /tmp/settext_core_test
//       && /tmp/settext_core_test
//
// Covers the ext's 0 LP, requeue and persistent-lobby header rewrites.

#include "settext-core.hpp"

#include <cstdio>
#include <cstring>

namespace {

    using namespace net::ui::settext::core;

    int fails = 0;
    void Check(bool ok, const char* what)
    {
        std::printf("%s %s\n", ok ? "ok  " : "FAIL", what);
        if (!ok) ++fails;
    }

} // namespace

int main()
{
    char out[kTextCap];

    Check(FreeLp("0 LP", out, sizeof out) && !std::strcmp(out, "FREE"),
          "0 LP becomes FREE");
    Check(FreeLp("0 LP |lock|", out, sizeof out) && !std::strcmp(out, "FREE |lock|"),
          "the locked-row trailer is kept");
    Check(!FreeLp("10 LP", out, sizeof out) && !FreeLp("0 LPx", out, sizeof out),
          "a different cost is not rewritten");

    Check(WaitingLabel("FINDING MATCH...") && !WaitingLabel("WAITING FOR PLAYERS..."),
          "only the finding label is swapped");

    AppendLobbyCounts(out, sizeof out, "WAITING FOR PLAYERS...", 95, 2, 3);
    Check(!std::strcmp(out, "WAITING FOR PLAYERS...   2/5   1:35"),
          "the held-ticket label carries members and the countdown");
    AppendLobbyCounts(out, sizeof out, "WAITING FOR PLAYERS...", 0, 2, 3);
    Check(!std::strcmp(out, "WAITING FOR PLAYERS...   2/5"),
          "once the countdown ends only the members remain");
    AppendLobbyCounts(out, sizeof out, "WAITING FOR PLAYERS...", 95, 0, 0);
    Check(!std::strcmp(out, "WAITING FOR PLAYERS..."),
          "no held members means no digits");

    LobbyHeader(out, sizeof out, "NEXT MATCH IN", 125);
    Check(!std::strcmp(out, "<font color=\"#8C8C8C\">NEXT MATCH IN</font>   2:05"),
          "the lobby header shows m:ss");
    LobbyHeader(out, sizeof out, "START", 0);
    Check(!std::strcmp(out, "<font color=\"#8C8C8C\">START</font>"),
          "a finished countdown shows STARTING / START only");

    std::printf("settext-core: %s\n", fails ? "FAILED" : "all tests passed");
    return fails ? 1 : 0;
}
