// Standalone harness for the pure clan-perk core (no game headers / no Windows):
//   g++ -std=c++17 -Wall -Wextra -Werror -pedantic -I mod/src
//       mod/tests/clanperk_core_test.cpp -o /tmp/clanperk_core_test && /tmp/clanperk_core_test
//
// Covers tools/ext/clanperk.h: the daemon's "pk=" tail, caps, struggling rule,
// the per-spawn pick / clip rules, the 0xE2 labels and the card wording. Runtime
// inventory, widgets, sound and time stay in the native owner.

#include "net/social/clanperk-core.hpp"

#include <cstdio>
#include <cstring>
#include <string>

namespace {

    using namespace net::clan::perk::core;

    int fails = 0;
    void Check(bool ok, const char* what)
    {
        std::printf("%s %s\n", ok ? "ok  " : "FAIL", what);
        if (!ok) ++fails;
    }

    void ParseTests()
    {
        State s{};
        ParseTail("x=1 pk=3 pks=9 pkc0=1 pkn0=2 pkg0=1 pkl0=1 pkr0=3 pkm0=Lila_B"
                  " pkc1=2 pkn1=3 pkg1=0 pkl1=2 pkr1=1 pkm1=Ava_C"
                  " pkc2=3 pkn2=4 pkg2=1 pkl2=3 pkr2=2 pkm2=Bella_D tail=1", s);
        Check(s.n == 3 && s.streak == 9, "parse n / clamped streak");
        Check(s.p[0].cat == 1 && s.p[0].cap == 2 && s.p[0].female == 1 && s.p[0].look == 1
              && s.p[0].role == 3 && std::strcmp(s.p[0].name, "Lila B") == 0,
              "parse first perk (underscore folded to a space)");
        Check(s.p[2].cat == 3 && s.p[2].cap == 2 && s.p[2].role == 2
              && std::strcmp(s.p[2].name, "Bella D") == 0, "parse third perk");

        State old{};
        ParseTail("k=1 h=2", old);
        Check(old.n == 0 && old.streak == 0, "old daemon sends no perk tail");

        State clamp{};
        ParseTail("pk=2 pks=42 pkc0=1 pkg0=9 pkn0=9 pkm0=X pkc1=5 pkg1=1 pkn1=2 pkm1=Y", clamp);
        Check(clamp.streak == 9, "streak clamps to 9");
        Check(clamp.n == 2 && clamp.p[0].cap == kCapMax[0] && clamp.p[4].cap == kCapMax[4],
              "over-cap values clamp to the category maximum");
        Check(clamp.p[0].cat == 1 && std::strcmp(clamp.p[0].name, "X") == 0,
              "a zero cap entry is dropped but a valid one survives");

        State trunc{};
        ParseTail("pk=1 pkc0=1 pkn0=1 pkm0=Very_Long_Member_Name_That_Does_Not_Fit", trunc);
        Check(std::strlen(trunc.p[0].name) == sizeof trunc.p[0].name - 1,
              "member name truncated to the wire buffer");

        State fallback{};
        ParseTail("pk=1 pkc0=2 pkn0=1", fallback);
        Check(std::strcmp(fallback.p[1].name, "Your clan") == 0, "unnamed donor falls back");
    }

    void RuleTests()
    {
        Check(Struggling(0, 0, 0, 1) == kWhyNone, "no losses: no reason");
        Check(Struggling(2, 0, 0, 1) == kBad2, "two lives lost: reason 1");
        Check(Struggling(1, 4, 0, 1) == kBehind, "one loss behind by four: reason 2");
        Check(Struggling(1, 0, 2, 1) == kBehind, "one loss on a streak: reason 2");
        Check(Struggling(0, 0, 3, 1) == kStreak, "three clan losses on spawn one: reason 3");
        Check(Struggling(0, 0, 3, 2) == kWhyNone, "same streak later in the match: no reason");

        Check(kGrantGapMs == 90000, "grant gap is 90 s");
        Check(GrantDue(0, 100000, 0) == false && GrantDue(1, 100000, 0) == true,
              "grant needs arming");
        Check(GrantDue(1, 89999, 1000) == false && GrantDue(1, 91000, 1000) == true,
              "grant waits the full 90 s");

        Check(ClipExtra(10, 3, 30) == 10, "one whole magazine is added below the cap");
        Check(ClipExtra(0, 29, 30) == 1, "unknown magazine defaults to six, clipped to the cap");
        Check(ClipExtra(10, 30, 30) == 0, "no rounds above the 2013 reserve cap");
        Check(ClipExtra(10, 3, 0) == 10, "no known pool: no upper clamp");
    }

    void PickTests()
    {
        State s{};
        s.n = 3;
        s.p[kMedkit].cat = 1; s.p[kMedkit].cap = 2;
        s.p[kClip].cat = 2; s.p[kClip].cap = 3;
        s.p[kParts].cat = 3; s.p[kParts].cap = 2;
        const unsigned all = (1u << kMedkit) | (1u << kClip) | (1u << kParts);

        int used[kN] = {};
        Check(PickItem(s, used, all) == kMedkit, "medkit first when nothing has been used");
        used[kMedkit] = 1;
        Check(PickItem(s, used, all) == kClip, "least-used eligible item wins next");
        used[kClip] = 1;
        Check(PickItem(s, used, all) == kParts, "then crafting supplies");
        used[kParts] = 2;
        Check(PickItem(s, used, all) == kMedkit, "capped parts are skipped, medkit has room");
        used[kMedkit] = 2; used[kClip] = 3; used[kParts] = 2;
        Check(PickItem(s, used, all) == -1, "all caps reached: no item");
        used[kN - 1] = 0;
        Check(PickItem(s, used, 0) == -1, "spawn moment without an allowed item: nothing");
    }

    void ReportTests()
    {
        int used[kN] = { 3, 2, 1, 4, 5 };
        int l31 = 0, l32 = 0;
        PackUses(used, l31, l32);
        Check(l31 == (3 | (2 << 4) | (1 << 8)), "0xE2 label 31 packs med / ammo / mat");
        Check(l32 == (4 | (5 << 4)), "0xE2 label 32 packs food / water");

        int over[kN] = { 99, -1, 16, 0, 0 };
        PackUses(over, l31, l32);
        Check(l31 == (15 | (15 << 8)) && l32 == 0, "label counts clamp to 0..15");

        uint8_t pl[48] = {};
        pl[9] = 1;
        pl[10] = 7;
        pl[11] = 3;
        int use2[kN] = { 2, 1, 0, 4, 0 };
        const int nl = AppendUses(pl, 1, use2);
        Check(nl == 3 && pl[10] == 7 && pl[11] == 3,
              "existing report labels are left untouched");
        Check(pl[13] == 31 && pl[14] == 0x12 && pl[15] == 0
              && pl[16] == 32 && pl[17] == 4 && pl[18] == 0,
              "uses are appended as labels 31 / 32 with little-endian counts");
        int none[kN] = {};
        Check(AppendUses(pl, nl, none) == 3, "zero uses append no new label");

        pl[9] = 12;
        int full[kN] = { 1, 0, 0, 1, 0 };
        Check(AppendUses(pl, 12, full) == 12, "a full report drops the extra labels");
    }

    void TextTests()
    {
        char t[256];
        CardText(t, sizeof t, "Lila", 1, 1, false);
        Check(std::strcmp(t, "LILA PROVIDED YOU WITH A MEDKIT") == 0, "English card line");
        CardText(t, sizeof t, "Lila", 2, 1, true);
        Check(std::strcmp(t, "LILA PRZYSLALA CI ZAPASOWY MAGAZYNEK") == 0,
              "Polish card line agrees with the donor's gender");
        CardText(t, sizeof t, "", 0, 0, false);
        Check(std::strcmp(t, "YOUR CLAN") == 0, "unknown category: donor name alone");

        Summary(t, sizeof t, State{}, false);
        Check(t[0] == 0, "empty clan has no summary");
        State s{};
        s.n = 1; s.p[kClip].cat = 2; s.p[kClip].cap = 3;
        std::strcpy(s.p[kClip].name, "Ava");
        Summary(t, sizeof t, s, false);
        Check(std::strcmp(t, "clip x3 (Ava)") == 0, "summary names the item and donor");

        Check(VoiceDue(30000, 0) && !VoiceDue(30000, 10001) && VoiceDue(30000, 10000),
              "donor voice is at most every 20 s");
        Check(kSprintRegenMul > 1.0f && kSprintDelayMul < 1.0f && kBleedMul > 1.0f,
              "passive multipliers keep their ext direction");
    }

}   // namespace

int main()
{
    ParseTests();
    RuleTests();
    PickTests();
    ReportTests();
    TextTests();
    if (fails) {
        std::printf("%d clan perk core checks FAILED\n", fails);
        return 1;
    }
    std::printf("clanperk core: all checks passed\n");
    return 0;
}
