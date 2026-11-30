// Standalone harness for the pure flashlight core (no game headers / no Windows):
//   g++ -std=c++17 -Wall -Wextra -Werror -pedantic -I mod/src/net/match
//       mod/tests/flashlight_core_test.cpp -o /tmp/flashlight_core_test && /tmp/flashlight_core_test
//
// Covers wire round-trip / legacy / pitch reject / direction, verdict marked / nomark /
// timeout, remote stale / aim / puppet, fog, source shrink / grow, and pool prologue.

#include "flashlight-core.hpp"

#include <cmath>
#include <cstdint>
#include <cstdio>
#include <cstring>

namespace {

    using namespace net::match::flashlight::core;

    int fails = 0;
    void Check(bool ok, const char* what)
    {
        std::printf("%s %s\n", ok ? "ok  " : "FAIL", what);
        if (!ok)
            ++fails;
    }

    bool Near(float a, float b, float eps = 1e-5f)
    {
        return std::fabs(a - b) <= eps;
    }

    void WireTests()
    {
        Wire w{};
        w.on = true;
        w.yaw = 1234;
        w.pitch = -567;
        w.haveAim = true;
        uint8_t b[5] = {};
        Encode(w, b);
        Check(b[0] == 1, "encode on bit");
        int16_t y = 0, p = 0;
        std::memcpy(&y, b + 1, 2);
        std::memcpy(&p, b + 3, 2);
        Check(y == 1234 && p == -567, "encode yaw/pitch little-endian");

        Wire d{};
        Check(Decode(b, sizeof b, d) && d.on && d.haveAim && d.yaw == 1234 && d.pitch == -567,
              "decode 5-byte round-trip");

        uint8_t legacy[1] = { 1 };
        Wire l{};
        Check(Decode(legacy, 1, l) && l.on && !l.haveAim, "legacy len 1 decodes on without aim");
        uint8_t legacyOff[1] = { 0 };
        Check(Decode(legacyOff, 1, l) && !l.on && !l.haveAim, "legacy len 1 decodes off");

        uint8_t legacyOut[1] = { 0xff };
        EncodeLegacy(false, legacyOut);
        Check(legacyOut[0] == 0, "encode legacy off");
        EncodeLegacy(true, legacyOut);
        Check(legacyOut[0] == 1, "encode legacy on");

        Check(!Decode(b, 0, d), "decode rejects empty");
        Check(!Decode(nullptr, 5, d), "decode rejects null");

        uint8_t bad[5] = { 1, 0, 0, 0, 0 };
        int16_t pBad = 16000;   // 1.6 rad
        std::memcpy(bad + 3, &pBad, 2);
        Check(!Decode(bad, sizeof bad, d), "decode rejects pitch >= 1.6 rad");
        pBad = -16000;
        std::memcpy(bad + 3, &pBad, 2);
        Check(!Decode(bad, sizeof bad, d), "decode rejects pitch <= -1.6 rad");
        pBad = 15999;
        std::memcpy(bad + 3, &pBad, 2);
        Check(Decode(bad, sizeof bad, d) && d.haveAim, "decode accepts pitch just under 1.6 rad");
    }

    void DirectionTests()
    {
        Wire w{};
        w.on = true;
        w.yaw = 0;
        w.pitch = 0;
        w.haveAim = true;
        float v[3] = {};
        Check(Direction(w, v) && Near(v[0], 0.0f) && Near(v[1], 0.0f) && Near(v[2], 1.0f),
              "direction yaw 0 pitch 0 is +Z");

        // yaw 90 deg = pi/2 rad -> 15708 in x10000 units: x=sin(yaw)*cos(pitch)=1, z=cos(yaw)*cos(pitch)~0
        w.yaw = 15708;
        w.pitch = 0;
        Check(Direction(w, v) && Near(v[0], 1.0f, 1e-3f) && Near(v[1], 0.0f, 1e-3f)
              && Near(v[2], 0.0f, 1e-2f), "direction yaw ~90 deg points +X");

        w.yaw = 0;
        w.pitch = 1570;   // ~0.157 rad
        Check(Direction(w, v) && Near(v[1], std::sin(0.157f), 1e-4f)
              && Near(v[0], 0.0f, 1e-4f) && v[2] > 0.0f, "direction pitch raises Y");

        Wire noAim{};
        noAim.on = true;
        noAim.haveAim = false;
        Check(!Direction(noAim, v), "direction returns false without aim");
    }

    void VerdictTests()
    {
        Verdict v{};
        Press(v, 1000, 10, 20, 30, 0, false);
        Check(v.hold_ms == 1000 && !v.fired && v.mark_ok0 == 10 && v.mark_fail0 == 20
              && v.nomark0 == 30 && v.tgt0 == 0 && !v.bomb, "press captures state");

        Verdict m{};
        Press(m, 100, 1, 2, 3, 0, false);
        Check(Decide(m, 120, false, 2, 2, 3) == VerdictResult::kNoToggle,
              "marked by markOk change => NoToggle");
        Check(m.fired && m.hold_ms == 0, "marked verdict consumed");
        Check(Decide(m, 200, false, 2, 2, 3) == VerdictResult::kNone, "consumed verdict stays None");

        Verdict p{};
        Press(p, 100, 1, 2, 3, 0, false);
        Check(Decide(p, 120, true, 1, 2, 3) == VerdictResult::kNoToggle, "pinged => NoToggle");

        Verdict b{};
        Press(b, 100, 1, 2, 3, 0, true);
        Check(Decide(b, 120, false, 1, 2, 3) == VerdictResult::kNoToggle, "bomb press => NoToggle");

        Verdict n{};
        Press(n, 100, 1, 2, 3, 99, false);
        Check(Decide(n, 120, false, 1, 2, 4) == VerdictResult::kToggle, "nomark counter change => Toggle");

        Verdict f{};
        Press(f, 100, 1, 2, 3, 99, false);
        Check(Decide(f, 120, false, 1, 3, 3) == VerdictResult::kToggle, "markFail change => Toggle");

        Verdict t{};
        Press(t, 100, 1, 2, 3, 42, false);
        Check(Decide(t, 399, false, 1, 2, 3) == VerdictResult::kNone, "pending before timeout");
        Check(Decide(t, 400, false, 1, 2, 3) == VerdictResult::kToggle, "timeout => Toggle");

        Verdict z{};
        Press(z, 100, 1, 2, 3, 0, false);
        Check(Decide(z, 139, false, 1, 2, 3) == VerdictResult::kNone, "no target waits for 40 ms");
        Check(Decide(z, 140, false, 1, 2, 3) == VerdictResult::kToggle,
              "no target and no mark at 40 ms => nomark Toggle");

        Verdict hold{};
        Check(Decide(hold, 100, false, 0, 0, 0) == VerdictResult::kNone, "no press => None");
    }

    void RemoteTests()
    {
        Remote r{};
        const float dir[3] = { 0.0f, 0.0f, 1.0f };
        Note(r, 1000, true, dir);
        Check(r.on && r.have && r.ts == 1000 && r.aim_ts == 1000, "note stores on/aim/ts");
        Check(Near(r.dir[2], 1.0f) && Near(r.sm[2], 1.0f), "first aim seeds sm");

        const float dir2[3] = { 1.0f, 0.0f, 0.0f };
        Note(r, 1100, true, dir2);
        Check(Near(r.dir[0], 1.0f) && Near(r.sm[2], 1.0f), "later aim does not reseed sm");
        Check(r.aim_ts == 1100, "aim ts updated");

        Check(Fresh(r, 7100), "fresh at stale boundary");
        Check(!Fresh(r, 7101), "stale after 6000 ms");
        Check(AimFresh(r, 2100), "aim fresh at boundary");
        Check(!AimFresh(r, 2101), "aim stale after 1000 ms");

        Note(r, 1200, false, nullptr);
        Check(!r.on && !r.have, "off clears have");
        Check(!Fresh(r, 1200), "off is not fresh");

        Remote p{};
        Note(p, 0, true, dir);
        Check(PuppetWant(p, 100, 120.0f, false), "puppet wanted at range");
        Check(!PuppetWant(p, 100, 120.1f, false), "puppet not wanted past range");
        Check(!PuppetWant(p, 100, 10.0f, true), "puppet not wanted when downed");
        Check(!PuppetWant(p, 7000, 10.0f, false), "puppet not wanted when stale");

        Remote s{};
        const float a[3] = { 0.0f, 0.0f, 1.0f };
        const float bdir[3] = { 1.0f, 0.0f, 0.0f };
        Note(s, 0, true, a);
        Note(s, 10, true, bdir);
        bool ok = Smooth(s);
        Check(ok, "smooth returns true for normal magnitude");
        Check(s.sm[0] > 0.0f && s.sm[2] > 0.0f, "smooth lerps toward target");
        Check(Near(std::sqrt(s.sm[0] * s.sm[0] + s.sm[1] * s.sm[1] + s.sm[2] * s.sm[2]), 1.0f, 1e-5f),
              "smooth renormalizes");

        Remote tiny{};
        tiny.dir[0] = 0.01f; tiny.dir[1] = 0.0f; tiny.dir[2] = 0.0f;
        tiny.sm[0] = 0.01f; tiny.sm[1] = 0.0f; tiny.sm[2] = 0.0f;
        tiny.have = true; tiny.on = true;
        Check(!Smooth(tiny), "smooth returns false when magnitude <= 0.2");
    }

    void FogTests()
    {
        FogConfig c{};
        Check(ParseFogMult("0.05", c) && Near(c.mult, 0.05f), "parse fog default");
        Check(ParseFogMult("0", c) && Near(c.mult, 0.0f), "parse fog zero");
        Check(ParseFogMult("1", c) && Near(c.mult, 1.0f), "parse fog one");
        Check(ParseFogMult(" 0.35 \n", c) && Near(c.mult, 0.35f), "parse fog with whitespace");
        FogConfig bad = c;
        Check(!ParseFogMult("-0.1", bad), "reject fog below range");
        Check(!ParseFogMult("1.1", bad), "reject fog above range");
        Check(!ParseFogMult("", bad), "reject empty fog");
        Check(!ParseFogMult("abc", bad), "reject non-numeric fog");
        Check(!ParseFogMult(nullptr, bad), "reject null fog");
        Check(Near(FogGlobal(true), 1.0f), "fog global readable");
        Check(Near(FogGlobal(false), 0.35f), "fog global unreadable fallback");
    }

    void SourceTests()
    {
        SourceCal s{};
        Check(Near(s.want, 0.12f) && Near(s.cur, 0.12f), "source init");

        // ray hit close: want shrinks, cur shrinks immediately
        s.cur = 0.5f; s.want = 0.5f; s.last_ms = 0;
        float v = UpdateSource(s, 1000, 0.2f, 0.85f); // hit*rayLen-0.15 = 0.02 -> clamp 0.12
        Check(Near(s.want, 0.12f) && Near(v, 0.12f), "source shrinks immediately");

        // no hit: want goes to 0.7
        SourceCal g{};
        g.cur = 0.12f; g.want = 0.12f; g.last_ms = 1000;
        v = UpdateSource(g, 1100, 1.0f, 0.85f);
        Check(Near(g.want, 0.70f), "no hit sets want to max");
        Check(g.cur > 0.12f && g.cur < 0.70f, "source grows gradually");
        Check(Near(g.cur, 0.32f, 1e-4f), "source grows at 2 m/s for 0.1s");

        // grow never past want
        SourceCal c{};
        c.cur = 0.65f; c.want = 0.65f; c.last_ms = 0;
        v = UpdateSource(c, 1000, 0.7f, 0.85f); // want = 0.7*0.85-0.15 = 0.445
        Check(Near(c.want, 0.445f) && Near(v, 0.445f), "shrink clamps to want");

        SourceCal cap{};
        cap.cur = 0.69f; cap.want = 0.69f; cap.last_ms = 1000;
        v = UpdateSource(cap, 2000, 1.0f, 0.85f); // dt clamped to 0.2, want 0.7
        Check(Near(cap.want, 0.70f) && Near(v, 0.70f), "grow clamped to want and dt");

        SourceCal init{};
        init.cur = 0.0f; init.want = 0.0f; init.last_ms = 1000;
        v = UpdateSource(init, 1100, 1.0f, 0.85f);
        Check(Near(v, 0.70f) || Near(init.cur, init.want), "zero cur snaps to want");
    }

    void PrologueTests()
    {
        const uint8_t ok[8] = { 0x48, 0x89, 0x5c, 0x24, 0x08, 0x48, 0x8b, 0xda };
        Check(PoolPrologueOk(ok), "pool prologue accepted");
        uint8_t bad[8];
        std::memcpy(bad, ok, 8);
        bad[7] = 0xdb;
        Check(!PoolPrologueOk(bad), "pool prologue rejects wrong byte");
        Check(!PoolPrologueOk(nullptr), "pool prologue rejects null");
    }

}   // namespace

int main()
{
    WireTests();
    DirectionTests();
    VerdictTests();
    RemoteTests();
    FogTests();
    SourceTests();
    PrologueTests();
    if (fails) {
        std::printf("%d flashlight core checks FAILED\n", fails);
        return 1;
    }
    std::printf("flashlight core: all checks passed\n");
    return 0;
}
