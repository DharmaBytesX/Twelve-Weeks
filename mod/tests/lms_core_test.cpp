#include "net/match/lms-core.hpp"

#include <cstdio>

int main()
{
    int fails = 0;
    auto Check = [&](bool ok, const char* what) {
        std::printf("%s %s\n", ok ? "ok  " : "FAIL", what);
        if (!ok) ++fails;
    };

    namespace core = net::match::lms::core;

    Check(core::Count(0, 3) == 3 && core::Count(4, 2) == 6, "pool+alive when pool>0; alive when pool<=0");
    Check(core::TeamDiff(5, 4, 3, 4) == 2, "team diff");
    Check(core::FgcAdjust(5) == 2 && core::FgcAdjust(3) == 1 && core::FgcAdjust(-5) == -2 && core::FgcAdjust(-3) == -1 && core::FgcAdjust(0) == 0, "fgc adjust");
    Check(core::LateFgc(0, -4) == -4 && core::LateFgc(1, -1) == -1 && core::LateFgc(-2, -1) == -2, "late fgc");
    Check(core::LateParts(120.0f, 1) == 3, "late parts +2*d");
    Check(core::LateParts(60.0f, 0) == 0, "late parts none before 2 min");

    Check(core::HlAlpha(1000, 1000, true) == 0.0f, "highlight start");
    Check(core::HlAlpha(1000, 2500, true) > 0.4f && core::HlAlpha(1000, 2500, true) < 0.6f, "fade in");
    Check(core::HlAlpha(1000, 6000, true) == 1.0f, "full");
    Check(core::HlAlpha(1000, 10500, true) > 0.4f && core::HlAlpha(1000, 10500, true) < 0.6f, "fade out");
    Check(core::HlAlpha(1000, 25000, true) == 0.0f, "off");
    Check(core::HlAlpha(1000, 6000, false) == 0.0f, "no match no highlight");
    Check(core::HlAlpha(0, 6000, true) == 0.0f, "not started");

    if (fails) { std::printf("%d lms core checks FAILED\n", fails); return 1; }
    std::printf("lms core: all checks passed\n");
    return 0;
}
