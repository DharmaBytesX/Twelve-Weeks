#include "net/match/itemspots-core.hpp"

#include <cstdio>

int main()
{
    int fails = 0;
    auto Check = [&](bool ok, const char* what) {
        std::printf("%s %s\n", ok ? "ok  " : "FAIL", what);
        if (!ok) ++fails;
    };

    namespace core = net::match::itemspots::core;

    Check(core::Mix(1) != core::Mix(2), "mix differs");
    Check(core::Rnd(7, 1, 2, 3) == core::Rnd(7, 1, 2, 3), "deterministic roll input");

    core::Spot s;
    s.n = 2;
    s.c[0].item = "molotov"; s.c[0].weight = 1;
    s.c[1].item = "shiv";    s.c[1].weight = 3;
    const int r0 = core::Roll(s, 42, 0, 0);
    Check(r0 >= 0 && r0 < s.n, "roll picks a candidate");
    Check(core::Roll(s, 42, 0, 0) == r0, "same seed/spot/roll -> same item");

    core::Spot empty; Check(core::Roll(empty, 1, 0, 0) == -1, "empty spot stays empty");
    core::Spot bad; bad.n = 1; bad.c[0].item = "health-small";
    Check(core::Roll(bad, 1, 0, 0) == -1, "health-small unavailable renormalises to empty");

    core::Spot sat; sat.n = 1; sat.c[0].item = "parts";
    Check(core::IsSatSpot(sat), "dedicated satchel spot");
    Check(core::Count("parts") == 2 && core::Count("alcohol") == 2 && core::Count("x") == 1, "pickup counts");
    Check(core::Up("ammo-arrow") == 0.017f && core::Up("health-kit") == 0.003f && core::Up("x") == core::kIspPickupUp, "lift");
    Check(core::FillPct(s) == core::kIspFillPct && core::RespawnMs(s) == core::kIspRespawnMs, "fill/respawn defaults");
    s.fillPct = 25; s.respawnSec = 30;
    Check(core::FillPct(s) == 25 && core::RespawnMs(s) == 30000, "per-spot fill/respawn");

    if (fails) { std::printf("%d itemspots core checks FAILED\n", fails); return 1; }
    std::printf("itemspots core: all checks passed\n");
    return 0;
}
