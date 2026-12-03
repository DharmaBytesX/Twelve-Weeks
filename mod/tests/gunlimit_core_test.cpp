// Standalone harness for the pure gunlimit core (no game headers / no Windows):
//   g++ -std=c++17 -Wall -Wextra -Werror -pedantic -I mod/src/net/gunlimit
//       mod/tests/gunlimit_core_test.cpp -o /tmp/gunlimit_core_test && /tmp/gunlimit_core_test
//
// Covers the GL_TABLE limit mask, blocked rows, the fallback-class pick, and the
// daemon reply parse / apply.

#include "gunlimit-core.hpp"

#include <cstdio>
#include <cstring>

namespace {

    using namespace net::gunlimit::core;

    int fails = 0;
    void Check(bool ok, const char* what)
    {
        std::printf("%s %s\n", ok ? "ok  " : "FAIL", what);
        if (!ok) ++fails;
    }

    // A tiny candidate loadout: mask + validity. maskOf(r) returns its limit mask.
    int masks[8] = {};
    bool valid[8] = {};
    int maskOf(int r) { return masks[r]; }
    bool isValid(int r) { return valid[r]; }

    void TableTests()
    {
        Check(kTableCount == 1, "one limit row");
        Check(std::strcmp(kTable[0].ids[0], "shotgun-tactical") == 0, "tactical shotgun id");
        Check(kTable[0].ids[1] && std::strcmp(kTable[0].ids[1], "shotgun-tactical-supp") == 0, "suppressed variant id");
        Check(kTable[0].ids[2] == nullptr, "third id slot unused");
        Check(kTable[0].max == 1, "max 1 per team");
        Check(std::strcmp(kTable[0].name, "TACTICAL SHOTGUN") == 0, "display name");
    }

    void MaskTests()
    {
        const char* a[3] = {"shotgun-tactical", "m1911", nullptr};
        Check(MaskOf(a, 2) == 1u, "shotgun-tactical sets bit 0");
        const char* b[3] = {"shotgun-tactical-supp", "m1911", nullptr};
        Check(MaskOf(b, 2) == 1u, "suppressed variant sets bit 0");
        const char* c[3] = {"m1911", "m4", nullptr};
        Check(MaskOf(c, 2) == 0u, "no limited gun -> mask 0");
        const char* d[3] = {nullptr, nullptr, nullptr};
        Check(MaskOf(d, 3) == 0u, "all-null ids -> mask 0");
        Check(MaskOf(nullptr, 0) == 0u, "no ids -> mask 0");
    }

    void NameTests()
    {
        Check(std::strcmp(NameOf(1u), "TACTICAL SHOTGUN") == 0, "bit 0 names the shotgun");
        Check(NameOf(0u) == nullptr, "mask 0 has no name");
        Check(NameOf(2u) == nullptr, "unknown bit has no name");
    }

    void DetailPrefixTests()
    {
        char buf[160];
        std::snprintf(buf, sizeof buf, DetailPrefix(), "TACTICAL SHOTGUN");
        Check(std::strcmp(buf,
            "<font color=\"#d23c32\">Too many of TACTICAL SHOTGUN on team.</font>\n\n") == 0,
            "detail prefix matches ext gl_detail_prefix");
    }

    void BlockedTests()
    {
        Check(Blocked(1u, 1u) == 1u, "a taken gun blocks its row");
        Check(Blocked(1u, 0u) == 0u, "nothing taken -> nothing blocked");
        Check(Blocked(0u, 1u) == 0u, "no limited gun -> nothing blocked");
    }

    void FallbackTests()
    {
        // class row 1 and custom row 3 are valid but both carry the shotgun (blocked)
        // -> row 2 (mask 0, valid) wins.
        masks[0] = 1u; valid[0] = true;
        masks[1] = 1u; valid[1] = true;
        masks[2] = 0u; valid[2] = true;
        masks[3] = 1u; valid[3] = true;
        Check(Fallback(1u, 4, maskOf, isValid) == 2, "first valid non-blocked loadout wins");

        // everything blocked or invalid -> -1
        masks[0] = 1u; valid[0] = true;
        masks[1] = 1u; valid[1] = true;
        Check(Fallback(1u, 2, maskOf, isValid) == -1, "no allowed loadout -> -1");

        // invalid candidates are skipped even when unblocked
        masks[0] = 0u; valid[0] = false;
        masks[1] = 0u; valid[1] = true;
        Check(Fallback(0u, 2, maskOf, isValid) == 1, "invalid candidates are skipped");

        // nothing blocked: first valid wins
        masks[0] = 1u; valid[0] = true;
        masks[1] = 0u; valid[1] = true;
        Check(Fallback(0u, 2, maskOf, isValid) == 0, "nothing blocked -> first valid");
    }

    void ReplyTests()
    {
        Reply r;
        ParseReply("on=1 team=0 mask=1 deny=0 full=1 pend=0", r);
        Check(r.on == 1 && r.team == 0 && r.mask == 1 && r.deny == 0 && r.full == 1 && r.pend == 0,
              "reply parses all six fields");

        ParseReply("on=0 team=1 mask=0 deny=0 full=0 pend=0", r);
        Check(r.on == 0 && r.team == 1 && r.mask == 0 && r.deny == 0 && r.full == 0 && r.pend == 0,
              "limits off reply");

        ParseReply(nullptr, r);
        Check(r.on == 0 && r.mask == 0 && r.full == 0, "missing reply is zeroed");

        ParseReply("foo=1 on=1 bar=2", r);
        Check(r.on == 1 && r.mask == 0, "unrecognised keys are skipped");
    }

    void ApplyTests()
    {
        State s{};
        Reply r;
        ParseReply("on=1 team=1 mask=2 deny=1 full=3 pend=1", r);
        s = ApplyReply(r, s, 2u);
        Check(s.on == 1 && s.team == 1 && s.held == 2 && s.deny == 1 && s.full == 3 &&
              s.pend == 1 && s.answered == 2,
              "apply stores held / deny / full / pend / answered");

        ParseReply("on=0 team=0 mask=5 deny=5 full=7 pend=7", r);
        s = ApplyReply(r, s, 5u);
        Check(s.on == 0 && s.team == 0 && s.held == 5 && s.deny == 5 && s.full == 0 &&
              s.pend == 0 && s.answered == 5,
              "limits off clears full and pend, keeps held / deny / answered");
    }

} // namespace

int main()
{
    TableTests();
    MaskTests();
    NameTests();
    DetailPrefixTests();
    BlockedTests();
    FallbackTests();
    ReplyTests();
    ApplyTests();
    std::printf("%s\n", fails ? "GUNLIMIT_CORE_TEST_FAIL" : "GUNLIMIT_CORE_TEST_OK");
    return fails ? 1 : 0;
}
