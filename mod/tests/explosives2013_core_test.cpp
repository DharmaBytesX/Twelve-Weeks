// Standalone harness for the pure 2013 explosives core (no game headers / no Windows):
//   g++ -std=c++17 -Wall -Wextra -Werror -pedantic -I mod/src/net/match
//       mod/tests/explosives2013_core_test.cpp -o /tmp/ex13_core_test && /tmp/ex13_core_test
//
// Covers tools/ext/explosives2013.c's ring table, band / ratio / damage,
// nearest-first piece absorption, the 5-byte blast result, probe / origin
// geometry (including the molotov's asymmetric wall origins) and fire windows.

#include "explosives2013-core.hpp"

#include <cmath>
#include <cstdint>
#include <cstdio>
#include <cstring>

namespace {

    using namespace net::match::explosives2013::core;

    int fails = 0;
    void Check(bool ok, const char* what)
    {
        std::printf("%s %s\n", ok ? "ok  " : "FAIL", what);
        if (!ok)
            ++fails;
    }

    bool Close(float a, float b)
    {
        return std::fabs(a - b) < 0.0001f;
    }

    bool Same(const Point& p, float x, float y, float z)
    {
        return Close(p.x, x) && Close(p.y, y) && Close(p.z, z);
    }

    void RingTests()
    {
        Check(kMsgBlastRes == 0x93 && kProbes == 6 && kOrigins == 5, "message id / probe counts");
        Check(kMinRatio == 0.25f && kKillArmourDmg == 200.0f && kHelmetAbsorbs, "rule constants");
        Check(kFireDps == 20.0f && kFireReach == 4.5f && kFireCore == 3.0f
              && kFireHot == 2.0f && kFireDy == 1.5f && kFireDyUp == 3.0f,
              "fire constants");
        Check(kNone == 0 && kNail == 1 && kMolo == 2 && kStun == 3
              && kPBomb == 4 && kLaunch == 5, "kind ids");
        Check(kOut == 0 && kFlinch == 1 && kOuter == 2 && kInner == 3 && kKill == 4,
              "band ids");

        const Ring& n = kRings[kNail];
        Check(Close(n.kill, 2.0f) && Close(n.r1, 3.5f) && Close(n.r2, 5.0f)
              && Close(n.r3, 5.0f) && Close(n.m1, 0.6f) && Close(n.m2, 0.25f),
              "nail ring 2 / 3.5 / 5 / 5 x0.6 / x0.25");
        const Ring& m = kRings[kMolo];
        Check(Close(m.kill, 1.6f) && Close(m.r1, 3.0f) && Close(m.r2, 4.5f)
              && Close(m.r3, 4.5f) && Close(m.m1, 0.5f) && Close(m.m2, 0.25f),
              "molotov ring 1.6 / 3 / 4.5 / 4.5 x0.5 / x0.25");
        const Ring& p = kRings[kPBomb];
        Check(Close(p.kill, 3.0f) && Close(p.r1, 4.5f) && Close(p.r2, 6.0f)
              && Close(p.r3, 6.0f) && Close(p.m1, 0.6f) && Close(p.m2, 0.2f),
              "placed bomb ring 3 / 4.5 / 6 / 6 x0.6 / x0.2");
        const Ring& g = kRings[kLaunch];
        Check(Close(g.kill, 0.0f) && Close(g.r1, 2.5f) && Close(g.r2, 6.0f)
              && Close(g.r3, 8.0f) && Close(g.m1, 1.2f) && Close(g.m2, 0.55f),
              "base [5] group-getter ring 0 / 2.5 / 6 / 8 x1.2 / x0.55");
        Check(Close(kLauncherRing.kill, 0.0f) && Close(kLauncherRing.r1, 3.25f)
              && Close(kLauncherRing.r2, 5.0f) && Close(kLauncherRing.r3, 5.0f)
              && Close(kLauncherRing.m1, 0.55f) && Close(kLauncherRing.m2, 0.30f),
              "launcher ring 0 / 3.25 / 5 / 5 x0.55 / x0.30");
        Check(&RingFor(kMolo, false) == &kRings[kMolo]
              && &RingFor(kLaunch, true) == &kLauncherRing
              && &RingFor(kNail, true) == &kLauncherRing
              && &RingFor(99, false) == &kRings[kNone], "RingFor selects the launcher override");
    }

    void BandRatioDamageTests()
    {
        const Ring& nail = kRings[kNail];
        Check(BandFor(1.99f, nail, 1.0f) == kKill, "inside the kill band");
        Check(BandFor(2.0f, nail, 1.0f) == kInner, "kill boundary belongs to inner");
        Check(BandFor(3.5f, nail, 1.0f) == kInner, "R1 boundary is inner");
        Check(BandFor(3.51f, nail, 1.0f) == kOuter, "past R1 is outer");
        Check(BandFor(5.0f, nail, 1.0f) == kOuter, "R2 boundary is outer (no flinch band)");
        Check(BandFor(5.01f, nail, 1.0f) == kOut, "past R3 is out");
        Check(BandFor(2.39f, nail, 1.2f) == kKill && BandFor(2.41f, nail, 1.2f) == kInner,
              "skill scale multiplies every threshold");
        const Ring& group = kRings[kLaunch];
        Check(BandFor(6.1f, group, 1.0f) == kFlinch && BandFor(8.0f, group, 1.0f) == kFlinch
              && BandFor(8.01f, group, 1.0f) == kOut, "a ring with R3 > R2 has a flinch band");

        Check(Close(RatioFor(2, kInner), 1.0f / 3.0f), "ratio is reached / 6");
        Check(Close(RatioFor(6, kOuter), 1.0f), "6 of 6 = full ratio");
        Check(Close(RatioFor(1, kKill), 1.0f / 3.0f), "kill doubles a low ratio");
        Check(Close(RatioFor(3, kKill), 1.0f), "kill reaches full ratio at 3 probes");
        Check(Close(RatioFor(6, kKill), 1.0f) && Close(RatioFor(0, kKill), 0.0f),
              "kill ratio clamps at 1 and starts at 0");

        Check(Close(DamageFor(kKill, nail, 100.0f, false, 0.4f, 100.0f, 0.0f), 100.0f),
              "kill band is the target's full hp");
        Check(Close(DamageFor(kInner, nail, 100.0f, false, 0.5f, 100.0f, 0.0f), 30.0f),
              "inner uses m1 x current hp x ratio");
        Check(Close(DamageFor(kOuter, nail, 100.0f, false, 0.5f, 100.0f, 0.0f), 12.0f),
              "outer uses m2 and floors");
        Check(Close(DamageFor(kOuter, kLauncherRing, 100.0f, true, 0.5f, 100.0f, 150.0f), 22.0f),
              "launcher base overrides current hp");
        Check(Close(DamageFor(kInner, nail, 100.0f, false, 0.01f, 100.0f, 0.0f), 0.0f),
              "damage under 1 is nothing");
        Check(DamageFor(kFlinch, nail, 100.0f, false, 1.0f, 100.0f, 0.0f) == 0.0f
              && DamageFor(kOut, nail, 100.0f, false, 1.0f, 100.0f, 0.0f) == 0.0f,
              "flinch / out deal no damage");
    }

    void ArmourTests()
    {
        float h = 0.0f, v = 0.0f, a = 0.0f;
        float rest = ArmourAbsorb(50.0f, 2.0f, 0.0f, 30.0f, 100.0f, h, v, a);
        Check(Close(rest, 0.0f) && Close(a, 50.0f) && Close(h, 0.0f) && Close(v, 80.0f),
              "burst above the head: helmet first, then the vest");

        rest = ArmourAbsorb(50.0f, 0.0f, 0.0f, 30.0f, 40.0f, h, v, a);
        Check(Close(rest, 0.0f) && Close(a, 50.0f) && Close(h, 20.0f) && Close(v, 0.0f),
              "ground burst: vest first, then the helmet");

        rest = ArmourAbsorb(50.0f, 2.0f, 0.0f, 10.0f, 10.0f, h, v, a);
        Check(Close(rest, 30.0f) && Close(a, 20.0f) && h == 0.0f && v == 0.0f,
              "both pools soak what they can and remaining damage passes");

        rest = ArmourAbsorb(10.0f, 0.0f, 0.0f, 0.005f, 0.0f, h, v, a);
        Check(h == 0.0f && v == 0.0f, "pools below 0.01 are zeroed");
        rest = ArmourAbsorb(0.0f, 0.0f, 0.0f, 30.0f, 40.0f, h, v, a);
        Check(Close(rest, 0.0f) && Close(a, 0.0f), "no damage absorbs nothing");
    }

    void WireTests()
    {
        const BlastResult r{ kMolo, 4, kInner, 77.9f, 300.0f };
        uint8_t b[5] = {};
        EncodeResult(r, b);
        Check(b[0] == kMolo && b[1] == 4 && b[2] == kInner && b[3] == 77 && b[4] == 255,
              "encode kind / reached / band / damage / absorbed as bytes");

        BlastResult d{};
        Check(DecodeResult(b, sizeof b, d) && d.kind == kMolo && d.reached == 4
              && d.band == kInner && Close(d.damage, 77.0f) && Close(d.absorbed, 255.0f),
              "decode round trip");
        Check(!DecodeResult(b, 4, d) && !DecodeResult(nullptr, sizeof b, d),
              "decode rejects short / null buffers");

        const BlastResult neg{ kNail, 0, kOut, -5.0f, -1.0f };
        EncodeResult(neg, b);
        Check(b[3] == 0 && b[4] == 0, "negative wire values clamp to zero");
        Check(std::strcmp(RingName(kOut), "out of reach") == 0
              && std::strcmp(RingName(kFlinch), "flinch") == 0
              && std::strcmp(RingName(kOuter), "outer ring") == 0
              && std::strcmp(RingName(kInner), "inner ring") == 0
              && std::strcmp(RingName(kKill), "KILL BAND") == 0
              && std::strcmp(RingName(9), "?") == 0, "ring names");
    }

    void GeometryTests()
    {
        Check(Close(Dist3(Point{ 0, 0, 0 }, Point{ 3, 4, 0 }), 5.0f), "3-D distance");
        const Point burst{ 0, 0, 0 }, feet{ 4, 0, 0 };
        Check(Close(DistanceWithLag(burst, feet, Point{ -2, 0, 0 }), 2.0f),
              "rewind picks the closer past position");
        Check(Close(DistanceWithLag(burst, feet, Point{ 3, 0, 0 }), 4.0f),
              "a farther past position is ignored");
        Check(Close(DistanceWithLag(burst, feet, Point{ 0, 100, 0 }), 4.0f),
              "the rewind shifts x / z only");

        const Point p0{ 0, 0, 0 }, east{ 4, 0, 0 }, north{ 0, 0, 4 };
        const Point head = ProbePoint(p0, east, 0, 1.0f);
        const Point thigh = ProbePoint(p0, east, 3, 1.0f);
        const Point other = ProbePoint(p0, east, 4, 1.0f);
        Check(Same(head, 0.0f, 1.60f, 0.0f), "head probe height");
        Check(Same(thigh, 0.0f, 0.60f, 0.20f) && Same(other, 0.0f, 0.60f, -0.20f),
              "thigh probes use the perpendicular side of the burst-body line");
        Check(Same(ProbePoint(p0, north, 3, 1.0f), -0.20f, 0.60f, 0.0f),
              "side direction rotates with the burst");
        Check(Same(ProbePoint(p0, p0, 3, 1.0f), 0.20f, 0.60f, 0.0f),
              "a burst directly overhead falls back to +x");
        Check(Close(ProbePoint(p0, east, 0, 0.5f).y, 0.80f), "stance scale scales heights");

        Point o[kOrigins];
        OriginPoints(burst, feet, kNail, o);
        Check(Same(o[0], 0.0f, 0.5f, 0.0f) && Same(o[1], 0.0f, 0.8f, 0.0f)
              && Same(o[2], 0.25f, 1.0f, 0.0f),
              "blast origins: +0.5 / +0.8 / +1.0 leaned toward the victim");
        Check(Same(o[3], 0.0f, 0.5f, 0.0f) && Same(o[4], 0.0f, 0.5f, 0.0f),
              "non-molotov origins 3 / 4 copy origin 0");
        OriginPoints(burst, feet, kMolo, o);
        Check(Same(o[3], 0.0f, 0.8f, 0.35f) && Same(o[4], 0.0f, 0.8f, -0.35f),
              "molotov origins are 0.35 m to each side of the burst-body line");
        OriginPoints(burst, north, kMolo, o);
        Check(Same(o[2], 0.0f, 1.0f, 0.25f) && Same(o[3], -0.35f, 0.8f, 0.0f)
              && Same(o[4], 0.35f, 0.8f, 0.0f), "molotov asymmetry rotates with the burst");
    }

    void FireTests()
    {
        FireField f{};
        f.ms = 1000;
        f.slot = 1;
        f.at[0] = 0.0f; f.at[1] = 0.5f; f.at[2] = 0.0f;
        const Point feet{ 0, 0, 0 };
        Check(FireReach(f, feet, 1.0f), "a patch at waist height reaches a body at our feet");
        f.at[1] = 3.0f;
        Check(FireReach(f, feet, 1.0f), "the upward window reaches +3 m");
        f.at[1] = 3.01f;
        Check(!FireReach(f, feet, 1.0f), "past +3 m the fire is on another floor");
        f.at[1] = -1.5f;
        Check(FireReach(f, feet, 1.0f), "-1.5 m is inside the window");
        f.at[1] = -1.51f;
        Check(!FireReach(f, feet, 1.0f), "below -1.5 m is out");
        f.at[1] = 0.0f; f.at[0] = 4.5f;
        Check(FireReach(f, feet, 1.0f), "4.5 m reach is inclusive");
        f.at[0] = 4.51f;
        Check(!FireReach(f, feet, 1.0f), "past 4.5 m is out of reach");
        Check(FireReach(f, feet, 1.2f), "Explosion Expert widens the fire reach");

        f.at[0] = 1.9f; f.at[1] = 0.9f;
        Check(HotCoreGeometry(f, feet, 1.0f), "inside the 2 m hot core");
        f.at[0] = 2.0f; f.at[1] = 0.0f;
        Check(!HotCoreGeometry(f, feet, 1.0f), "the hot core radius is strict");
        f.at[0] = 0.0f; f.at[1] = 1.0f;
        Check(!HotCoreGeometry(f, feet, 1.0f), "the hot core vertical window is strict");
        f.at[1] = 0.0f;

        Check(HotCore(f, feet, 1.0f, f.ms + 6999), "hot core alive before 7 s");
        Check(!HotCore(f, feet, 1.0f, f.ms + 7000), "hot core expires at 7 s");
        f.ms = 6999;
        Check(HotCore(f, feet, 1.0f), "clock-free form reads ms as age");
        f.ms = 7000;
        Check(!HotCore(f, feet, 1.0f), "clock-free form expires at 7000 ms");

        Check(Close(FireTick(0.25f), 5.0f) && Close(FireTick(0.5f), 10.0f),
              "20 hp/s ticks");
        Check(Close(FireTick(0.9f), 10.0f), "a long gap is capped at 0.5 s");
        Check(FireTick(0.0f) == 0.0f && FireTick(-1.0f) == 0.0f,
              "no gap means no fire damage");
    }

    void SidecarTests()
    {
        Check(std::strcmp(kOldMolotov, "t2r-old-molotov.txt") == 0
              && std::strcmp(kNo2013, "t2r-no-molotov-2013.txt") == 0
              && std::strcmp(kNoFireHot, "t2r-no-fire-hot.txt") == 0
              && std::strcmp(kNailKills, "t2r-nail-kills.txt") == 0
              && std::strcmp(kOff, "t2r-2013-explosives-off.txt") == 0
              && std::strcmp(kDevBlastTest, "t2r-blasttest.txt") == 0,
              "sidecar names");
    }

}   // namespace

int main()
{
    RingTests();
    BandRatioDamageTests();
    ArmourTests();
    WireTests();
    GeometryTests();
    FireTests();
    SidecarTests();
    if (fails) {
        std::printf("%d explosives2013 core checks FAILED\n", fails);
        return 1;
    }
    std::printf("explosives2013 core: all checks passed\n");
    return 0;
}
