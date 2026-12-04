#include "net/match/placed-bomb-core.hpp"

#include <cmath>
#include <cstdio>

int main()
{
    int fails = 0;
    auto Check = [&](bool ok, const char* what) {
        std::printf("%s %s\n", ok ? "ok  " : "FAIL", what);
        if (!ok) ++fails;
    };

    namespace core = net::match::placed_bomb::core;

    Check(core::kMsgMine == 0x62 && core::kMax == 12 && core::kCapOwner == 3, "MSG_MINE / PB_MAX / cap");
    Check(core::kArmS == 1.0f && core::kRadius == 3.0f && core::kFuseS == 1.25f, "arm / radius / fuse");

    Check(std::fabs(core::FuseS(3) - 0.875f) < 0.001f && core::FuseS(0) == 1.25f, "Bomb Expert");

    Check(std::fabs(core::Radius(1) - 3.6f) < 0.001f
          && std::fabs(core::Radius(2) - 4.2f) < 0.001f
          && std::fabs(core::Radius(99) - 4.2f) < 0.001f
          && std::fabs(core::Radius(-1) - 3.0f) < 0.001f,
          "Explosion Expert");

    float p[3] = { 0, 0, 0 }, q[3] = { 1, 0, 0 };
    Check(core::Near(p, q, 1.5f) && !core::Near(p, q, 0.5f), "3D near");

    if (fails) { std::printf("%d placed bomb core checks FAILED\n", fails); return 1; }
    std::puts("placed bomb core: all checks passed");
    return 0;
}
