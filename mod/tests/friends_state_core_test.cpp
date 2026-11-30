// Standalone harness for the pure 0xD9 friends / private-message state core:
//   g++ -std=c++17 -Wall -Wextra -Werror -pedantic -I mod/src
//       mod/tests/friends_state_core_test.cpp -o /tmp/friends_state_core_test
//       && /tmp/friends_state_core_test
//
// The only non-pure dependency of friends-state.cpp is engine::locale::Tr; it is
// stubbed below. No game headers, no Windows, no test framework.

#include "net/social/friends-state.cpp"

#include <cstdio>
#include <cstring>
#include <string>

namespace engine::locale {
    const char* Tr(const char* en, const char*) { return en; }
}

namespace {

    using namespace net::social;

    int fails = 0;
    void Check(bool ok, const char* what)
    {
        std::printf("%s %s\n", ok ? "ok  " : "FAIL", what);
        if (!ok) ++fails;
    }

    // A realistic 0xD9 reply: requests, invites, 12 "recent" entries (one with an
    // empty id, so 11 are stored into a 10-slot ring), an unread map and a 15-line
    // chat thread (so the newest 12 survive). Unknown keys are interleaved.
    std::string Reply()
    {
        std::string s = R"({"ok":1,"me":{"id":"ME123","name":"Me"},"max":4,)"
                        R"("in":[{"id":"R1","name":"Requester"}],)"
                        R"("pinv":[{"id":"I1","name":"Inviter"}],"recent":[)";
        for (int i = 0; i < 12; ++i) {
            if (i) s += ',';
            char b[320];
            if (i == 3) {
                std::snprintf(b, sizeof b,
                    R"({"id":"","name":"Ghost","t":"ignored","me":0,"age":0,"unread":99})");
            } else if (i == 0) {
                std::snprintf(b, sizeof b,
                    R"({"id":"u0","name":"Alice","t":"you nigger","me":0,"age":3,"unread":2,"extra":[1,2,{"q":"z"}]})");
            } else if (i == 1) {
                std::snprintf(b, sizeof b,
                    R"({"id":"u1","name":"nigger","t":"hello","me":1,"age":9,"unread":0})");
            } else if (i == 2) {
                std::snprintf(b, sizeof b,
                    R"({"id":"u2","name":"\u0104dam","t":"hi","me":0,"age":7,"unread":5})");
            } else if (i == 10) {
                const std::string longText(200, 'x');
                std::snprintf(b, sizeof b,
                    R"({"id":"u10","name":"Long","t":"%s","me":0,"age":1,"unread":1})",
                    longText.c_str());
            } else {
                std::snprintf(b, sizeof b,
                    R"({"id":"u%d","name":"Player%d","t":"msg%d","me":%d,"age":%d,"unread":0})",
                    i, i, i, i & 1, i);
            }
            s += b;
        }
        s += R"(],"unread":{"u0":2,"u1":5,"u2":-3,"u3":0,"u4":1},)"
             R"("chat":{"with":"u0","msgs":[)";
        for (int i = 0; i < 15; ++i) {
            if (i) s += ',';
            char b[192];
            if (i == 14)
                std::snprintf(b, sizeof b,
                    R"({"id":"x","t":"you nigger","me":1,"age":0,"extra":{"k":true}})");
            else
                std::snprintf(b, sizeof b,
                    R"({"id":"x","t":"m%d","me":%d,"age":%d,"extra":[false,null]})",
                    i, i & 1, 100 - i);
            s += b;
        }
        s += R"(]}})";
        return s;
    }

    void TestReply()
    {
        const std::string reply = Reply();
        State d;
        Check(Parse(&d, reply.data(), reply.size()), "0xD9 reply parses");
        Check(d.ok == 1 && !std::strcmp(d.meId, "ME123"), "existing state fields intact");
        Check(d.ni == 1 && d.npi == 1, "requests and party invites unchanged");

        // recent: bounded, empty ids dropped, known keys read, text censored
        Check(d.nrc == kMaxRecent, "recent is bounded to 10");
        Check(!std::strcmp(d.recent[0].id, "u0") && d.recent[0].age == 3
              && d.recent[0].unread == 2 && d.recent[0].me == 0, "recent keys read");
        Check(!std::strcmp(d.recent[0].text, "you ******"), "recent text censored");
        Check(!std::strcmp(d.recent[1].name, "nigger"), "names are not censored");
        Check(!std::strcmp(d.recent[2].name, "\xC4\x84" "dam"), "UTF-8 escape preserved");
        Check(std::strlen(d.recent[9].text) == 131, "long text cut to buffer - 1");
        for (int i = 0; i < d.nrc; ++i)
            Check(d.recent[i].id[0] != 0, "stored recent has an id");

        // unread: only positive integers count
        Check(d.unreadTotal == 8 && UnreadTotal(&d) == 8, "unread sums positive values");
        Check(Badge(&d) == d.ni + d.npi + d.unreadTotal, "badge includes unread");
        Check(Badge(&d) == 10, "badge value");
        Check(UnreadTotal(nullptr) == 0 && Badge(nullptr) == 0, "null-safe accessors");

        // chat: entered object opens the thread, oldest lines shift out
        Check(d.hasChat == 1 && !std::strcmp(d.chatWith, "u0"), "chat object and partner");
        Check(d.nth == kMaxThread, "thread is bounded to 12");
        Check(!std::strcmp(d.thread[0].text, "m3"), "oldest lines shifted out");
        Check(!std::strcmp(d.thread[11].text, "you ******") && d.thread[11].me == 1
              && d.thread[11].age == 0, "newest line censored with keys intact");
    }

    void TestEmptyChatAndStrictness()
    {
        const char* emptyChat = R"({"ok":1,"me":{"id":"ME","name":"Me"},"chat":{"with":"z"}})";
        State d;
        Check(Parse(&d, emptyChat, std::strlen(emptyChat)) && d.hasChat == 1 && d.nth == 0
              && !std::strcmp(d.chatWith, "z"), "empty chat still marks an open thread");

        const char* noMe = R"({"ok":1,"chat":{"with":"z","msgs":[{"t":"hi"}]}})";
        Check(!Parse(&d, noMe, std::strlen(noMe)), "missing me.id still fails with chat");

        const char* invalid = R"({"ok":1,"me":{"name":"Me"}})";
        Check(!Parse(&d, invalid, std::strlen(invalid)) && d.meId[0] == 0
              && d.hasChat == 0 && d.nth == 0 && d.nrc == 0 && d.unreadTotal == 0,
              "parse clears the state before reading");
    }

} // namespace

int main()
{
    TestReply();
    TestEmptyChatAndStrictness();
    std::printf("%d failure(s)\n", fails);
    return fails ? 1 : 0;
}
