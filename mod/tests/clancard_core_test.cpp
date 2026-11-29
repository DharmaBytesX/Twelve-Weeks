// Standalone harness for the pure clan-card core (no game headers / no Windows):
//   g++ -std=c++17 -Wall -Wextra -Werror -pedantic -I mod/src
//       mod/tests/clancard_core_test.cpp -o /tmp/clancard_core_test && /tmp/clancard_core_test
//
// Covers tools/ext/clancard.h + clancard.c: the daemon's "sc=" status tail,
// the moment gate, card / pause wording, the colour markup and the pop schedule.
// Native widget writes and timers stay in clancard.cpp.

#include "net/social/clancard-core.hpp"

#include <cmath>
#include <cstdio>
#include <cstring>
#include <string>

namespace {

    using namespace net::clan::card::core;

    int fails = 0;
    void Check(bool ok, const char* what)
    {
        std::printf("%s %s\n", ok ? "ok  " : "FAIL", what);
        if (!ok) ++fails;
    }

    void GateTests()
    {
        Check(ExprOf(kHungry) == kHungryEx && ExprOf(kSad) == kSadEx,
              "hungry / sad portrait expressions");
        Check(ExprOf(kSick) == kSickEx && ExprOf(kInjured) == kSickEx
              && ExprOf(kDead) == kDeadEx, "sick / injured / dead expressions");
        Check(ExprOf(kRecovered) == kHappy && ExprOf(kPerk) == kHappy,
              "recovered and perk use a happy face");
        Check(ExprOf(kNew) == kNeutral && ExprOf(kDepressed) == kNeutral,
              "new / depressed are neutral");

        Check(!Allowed(kPerk, false, true) && !Allowed(kPerk, true, false),
              "a perk pop needs both a live match and the spawn moment");
        Check(Allowed(kPerk, true, true), "perk pop at spawn");
        Check(!Allowed(kHungry, true, true), "status never becomes a game card");
    }

    void ParseTests()
    {
        Status s{};
        ParseStatus("k=1 sc=3 sci0=1 scd0=9 scg0=0 scl0=2 scm0=Cameron"
                    " sci1=4 scd1=9 scg1=1 scl1=3 scm1=Ava"
                    " sci2=2 scx2=8 scd2=10 scm2=Bo", s);
        Check(s.n == 3, "parse three status events");
        Check(s.e[0].code == kHungry && s.e[0].day == 9 && s.e[0].look == 2
              && std::strcmp(s.e[0].name, "Cameron") == 0, "parse first event");
        Check(s.e[1].code == kDead && s.e[1].female == 1 && s.e[1].look == 3,
              "parse second event");
        Check(s.e[2].code == kDepressed, "scx carries the extended state");

        Status none{};
        ParseStatus("k=1 h=2", none);
        Check(none.n == 0, "old daemon sends no status tail");
        ParseStatus(nullptr, none);
        Check(none.n == 0, "null text is safe");

        Status bad{};
        ParseStatus(" sc=3 sci0=0 sci1=99 sci2=3 scm2=Xi", bad);
        Check(bad.n == 1 && bad.e[0].code == kSick, "malformed / unknown codes are skipped");
        Check(std::strcmp(bad.e[0].name, "Xi") == 0, "valid event name preserved");

        Status fallback{};
        ParseStatus(" sc=1 sci0=1", fallback);
        Check(std::strcmp(fallback.e[0].name, "Someone") == 0, "missing member name falls back");
    }

    void CardTests()
    {
        Card c{};
        StatusCard(c, kHungry, "Cameron", 0, 2, false);
        Check(c.kind == kHungry && c.expr == kHungryEx && c.look == 2 && c.secs == 5.0f,
              "status card header");
        Check(std::strcmp(c.name, "Cameron") == 0
              && std::strcmp(c.line, "HAS GONE HUNGRY") == 0, "English status line");
        StatusCard(c, kHungry, "Ava", 1, 0, true);
        Check(std::strcmp(c.line, "JEST GLODNA") == 0, "Polish status agrees with gender");
        StatusCard(c, kDead, "Bo", 0, 0, false);
        Check(std::strcmp(c.line, "DID NOT MAKE IT") == 0, "death line");

        const std::uint32_t a = EventId("Cameron", kHungry, 9);
        Check(a == EventId("Cameron", kHungry, 9)
              && a != EventId("Cameron", kHungry, 10)
              && a != EventId("Cameron", kSad, 9), "shown-once id keys name + code + day");
    }

    void TextTests()
    {
        Card c{};
        c.name[0] = 0;
        std::strcpy(c.name, "Lila");
        c.icon = 1; c.female = 1; c.role = 1;
        char t[256];

        CardText(t, sizeof t, c, false);
        Check(std::strcmp(t, "LILA PROVIDED YOU WITH A <font color=\"#D2352C\">HEALTH KIT</font>!") == 0,
              "English pop uses char-34 colour markup");
        CardText(t, sizeof t, c, true);
        Check(std::strcmp(t, "LILA PRZYSLALA CI <font color=\"#D2352C\">APTECZKE</font>!") == 0,
              "Polish pop uses the female verb");

        c.icon = 2;
        CardText(t, sizeof t, c, false);
        Check(std::string(t).find("SPARE CLIP") != std::string::npos
              && std::string(t).find("#E0A21A") != std::string::npos,
              "clip pop uses the ammo accent");

        CardSub(t, sizeof t, c, false, false);
        Check(std::strcmp(t, "MEDIC - FROM YOUR CLAN") == 0, "WLF role subline");
        CardSub(t, sizeof t, c, false, true);
        Check(std::strcmp(t, "HEALER - FROM YOUR CLAN") == 0, "Seraphite role subline");
        CardSub(t, sizeof t, c, true, false);
        Check(std::strcmp(t, "MEDYK - Z TWOJEGO KLANU") == 0, "Polish role subline");

        PauseRow(t, sizeof t, kHungry, "Cameron", 0, false);
        Check(std::strcmp(t, "<font color=\"#8C8C8C\">HUNGRY</font>  Cameron") == 0,
              "pause row greys the state word and keeps the name white");
        PauseRow(t, sizeof t, kDepressed, "Ava", 1, true);
        Check(std::string(t).find("ZALAMANA") != std::string::npos, "Polish pause row is gendered");
    }

    void ScheduleTests()
    {
        Check(kQN == 4 && kSlideMs == 550 && kFadeInMs == 250
              && kHoldMs == 3500 && kFadeOutMs == 450,
              "ext card queue and timings");
        Check(kPopX == 60.0f && kPopY == 1304.0f && kScale == 0.55f,
              "resting position and scale");
        Check(kLeaf[1] && std::strcmp(kLeaf[1], "popBand") == 0
              && std::strcmp(kLeaf[5], "popSb") == 0,
              "the five pop leaves are addressed by index");

        PopFrame p = Animate(0, kSlideMs + kHoldMs);
        Check(std::fabs(p.x - (kPopX - 240.0f)) < 0.001f && p.master == 0.0f
              && !p.done, "card starts off-screen and transparent");
        p = Animate(kSlideMs, kSlideMs + kHoldMs);
        Check(std::fabs(p.x - kPopX) < 0.001f && p.master == 1.0f && p.band == 1.0f,
              "card rests on screen after the slide");
        p = Animate(kSlideMs + kHoldMs + kFadeOutMs, kSlideMs + kHoldMs);
        Check(p.done && p.master == 0.0f, "fade-out finishes the card");
        Check(Clamp01(-1.0f) == 0.0f && Clamp01(2.0f) == 1.0f && Ease(1.0f) == 1.0f,
              "easing helpers clamp");

        const char* rows[kEvMax] = { "a", "b", nullptr, nullptr };
        const std::uint32_t h = RowHash(rows, 2);
        Check(h != 0 && h != RowHash(rows, 1), "pause-row hash follows visible content");
    }

}   // namespace

int main()
{
    GateTests();
    ParseTests();
    CardTests();
    TextTests();
    ScheduleTests();
    if (fails) {
        std::printf("%d clan card core checks FAILED\n", fails);
        return 1;
    }
    std::printf("clancard core: all checks passed\n");
    return 0;
}
