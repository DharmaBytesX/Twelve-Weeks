// Standalone harness for the pure 2013 flamethrower core (no game headers / no Windows):
//   g++ -std=c++17 -Wall -Wextra -Werror -pedantic -I mod/src/net/match
//       mod/tests/flame2013_core_test.cpp -o /tmp/fl13_core_test && /tmp/fl13_core_test
//
// Covers tools/ext/flame2013.c's config bounds, cone sampling, peer timing,
// MSG_FLAME, the 22-byte flame hit packet and the npc-fire-weapon guard.

#include "flame2013-core.hpp"

#include <cmath>
#include <cstdint>
#include <cstdio>
#include <cstring>

namespace {

    using namespace net::match::flame2013::core;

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

    void ConfigTests()
    {
        Check(kMsgFlame == 0x90 && kStartClip == 30, "message id and starting clip");
        Check(Close(kDmg, 20.0f) && Close(kTick, 0.25f) && Close(kRange, 6.5f)
              && Close(kR0, 0.30f) && Close(kSpread, 0.14f), "tuned defaults");
        Check(std::strcmp(kNoFlame, "t2r-no-flame.txt") == 0
              && std::strcmp(kNoFx, "t2r-no-flame-fx.txt") == 0
              && std::strcmp(kConfig, "t2r-flame.txt") == 0
              && std::strcmp(kNpcFire, "t2r-flame-npc-fire.txt") == 0,
              "sidecar names");

        Check(kAmmoSid == 0x5ab43ce08c2d9ff0ULL, "ammo-flamethrower FNV-1a sid");
        Check(ValidConfig(20.0f, 0.25f, 6.5f, 0.30f, 0.14f), "defaults are valid");
        Check(!ValidConfig(0.0f, 0.25f, 6.5f, 0.30f, 0.14f)
              && !ValidConfig(1000.0f, 0.25f, 6.5f, 0.30f, 0.14f)
              && ValidConfig(999.0f, 0.25f, 6.5f, 0.30f, 0.14f), "dmg bounds");
        Check(!ValidConfig(20.0f, 0.019f, 6.5f, 0.30f, 0.14f)
              && ValidConfig(20.0f, 0.02f, 6.5f, 0.30f, 0.14f)
              && ValidConfig(20.0f, 1.99f, 6.5f, 0.30f, 0.14f)
              && !ValidConfig(20.0f, 2.0f, 6.5f, 0.30f, 0.14f), "tick bounds");
        Check(!ValidConfig(20.0f, 0.25f, 0.5f, 0.30f, 0.14f)
              && ValidConfig(20.0f, 0.25f, 0.51f, 0.30f, 0.14f)
              && !ValidConfig(20.0f, 0.25f, 40.0f, 0.30f, 0.14f), "range bounds");
        Check(ValidConfig(20.0f, 0.25f, 6.5f, 0.0f, 0.0f)
              && !ValidConfig(20.0f, 0.25f, 6.5f, 5.0f, 0.14f)
              && !ValidConfig(20.0f, 0.25f, 6.5f, 0.30f, 2.0f), "r0 / spread bounds");

        Config cfg;
        Check(cfg.ApplyValues(35.0f, 0.2f, 5.0f, 0.2f, 0.1f)
              && Close(cfg.dmg, 35.0f) && Close(cfg.tick, 0.2f)
              && Close(cfg.range, 5.0f) && Close(cfg.r0, 0.2f)
              && Close(cfg.spread, 0.1f), "member ApplyValues writes all five fields");
        Check(!cfg.ApplyValues(0.0f, 0.2f, 5.0f, 0.2f, 0.1f)
              && Close(cfg.dmg, 35.0f), "invalid values leave the config alone");
        const float v[5] = { 21.0f, 0.3f, 7.0f, 0.4f, 0.2f };
        Check(cfg.ApplyValues(v) && Close(cfg.dmg, 21.0f) && Close(cfg.spread, 0.2f),
              "array overload");
        Check(!cfg.ApplyValues(nullptr), "null config row refused");
        Check(ApplyValues(cfg, 20.0f, 0.25f, 6.5f, 0.30f, 0.14f)
              && Close(cfg.dmg, kDmg) && Close(cfg.range, kRange), "free ApplyValues overload");
    }

    void WireTests()
    {
        uint8_t b[1] = {};
        Encode(1, b);
        Check(b[0] == 1, "encode firing");
        bool on = false;
        Check(Decode(b, sizeof b, on) && on, "decode firing");
        Encode(0, b);
        Check(b[0] == 0 && Decode(b, sizeof b, on) && !on, "encode / decode stopped");
        Encode(7, b);
        Check(b[0] == 1 && Decode(b, sizeof b, on) && on, "any nonzero byte means firing");
        Check(!Decode(b, 0, on) && !Decode(nullptr, sizeof b, on), "decode rejects short / null");
    }

    void ConeTests()
    {
        const Config cfg;
        const float origin[3] = { 0, 1.5f, 0 };
        const float dir[3] = { 0, 0, 1 };
        const float probe[3] = { 0, 1.5f, 3 };
        const ConeSample s = ConeProbe(probe, origin, dir, cfg);
        Check(Close(s.along, 3.0f) && Close(s.lat, 0.0f)
              && Close(s.limit, 0.30f + 0.14f * 3.0f) && s.inside,
              "cone probe: along, lateral distance and expanding limit");
        const float behind[3] = { 0, 1.5f, -1 };
        Check(!ConeProbe(behind, origin, dir, cfg).inside, "points behind the muzzle are rejected");
        const float far[3] = { 0, 1.5f, 6.6f };
        Check(!ConeProbe(far, origin, dir, cfg).inside, "points past the range are rejected");
        const float wide[3] = { 1.0f, 1.5f, 3 };
        Check(!ConeProbe(wide, origin, dir, cfg).inside, "points outside the cone are rejected");
        Check(!ConeProbe(nullptr, origin, dir, cfg).inside, "null probe refused");

        const float feet[3] = { 0, 0, 3 };
        float along = -1.0f, lat = -1.0f;
        Check(ConeHit(feet, origin, dir, cfg, false, along, lat)
              && Close(along, 3.0f) && Close(lat, 0.0f),
              "standing hit picks the nearest-to-axis sample (head at 1.5 m)");
        Check(!ConeHit(feet, origin, dir, cfg, true, along, lat),
              "the downed sample at 0.25 m misses the same cone");

        const float lowOrigin[3] = { 0, 0.6f, 0 };
        const float lowFeet[3] = { 0, 0, 2 };
        Check(ConeHit(lowFeet, lowOrigin, dir, cfg, false, along, lat)
              && Close(along, 2.0f) && Close(lat, 0.25f),
              "standing samples use 0.35 / 0.95 / 1.5 m and choose the deepest");
        Check(ConeHit(lowFeet, lowOrigin, dir, cfg, true, along, lat)
              && Close(lat, 0.35f), "downed bodies sample only 0.25 m");

        const float farFeet[3] = { 0, 0, 7 };
        Check(!ConeHit(farFeet, origin, dir, cfg, false, along, lat), "no hit past range");
        Check(!ConeHit(nullptr, origin, dir, cfg, false, along, lat), "null body refused");
    }

    void PeerTests()
    {
        Peer p;
        Check(!p.on && p.t60 == 0, "default peer state");
        Note(p, 100, true);
        Check(p.on && p.t60 == 100 && Active(p, 100) && Active(p, 148)
              && !Active(p, 149), "peer state expires 48 ticks after the stamp");
        Note(p, 200, false);
        Check(!p.on && !Active(p, 200), "a stop message clears activity");
        Note(p, 0, true);
        Check(p.t60 == 1 && Active(p, 49) && !Active(p, 50),
              "tick 0 is recorded as tick 1");
        Check(!Active(p, 0), "a clock behind the stamp is inactive");
        Check(!KeepAliveDue(14, 0) && KeepAliveDue(15, 0)
              && KeepAliveDue(100, 85) && !KeepAliveDue(99, 85),
              "keep-alive is due at 15 ticks");
        Check(!KeepAliveDue(10, 20), "a clock behind the last send is not due");
    }

    void HitPacketTests()
    {
        const uint64_t weapon = Fnv1a64("flamethrower");
        uint8_t p[kHitPacketLen] = {};
        BuildHitPacket(weapon, 12.5f, p);
        Check(p[0] == 0x2f && p[1] == 0x20 && p[2] == 0x51 && p[3] == 0xc2
              && p[4] == 0xca && p[5] == 0x1c && p[6] == 0x37 && p[7] == 0x4c,
              "weapon sid is stored little-endian");
        Check(p[8] == 0xf0 && p[9] == 0x9f && p[10] == 0x2d && p[11] == 0x8c
              && p[12] == 0xe0 && p[13] == 0x3c && p[14] == 0xb4 && p[15] == 0x5a,
              "ammo-flamethrower sid is stored little-endian");
        Check(p[20] == 0 && p[21] == 0, "trailing two bytes stay zero");

        uint64_t w = 0;
        float dmg = 0.0f;
        Check(DecodeHitPacket(p, sizeof p, w, dmg) && w == weapon && Close(dmg, 12.5f),
              "decode the 22-byte hit packet");
        Check(!DecodeHitPacket(p, 21, w, dmg) && !DecodeHitPacket(nullptr, sizeof p, w, dmg),
              "decode rejects short / null packets");
        p[8] = 0;
        Check(!DecodeHitPacket(p, sizeof p, w, dmg), "decode refuses a foreign ammo sid");
    }

    void NpcFireTests()
    {
        Check(NpcFireGuard(true, false), "swallow npc-fire for a flame-like held weapon");
        Check(!NpcFireGuard(true, true), "crash-test sidecar lets it through");
        Check(!NpcFireGuard(false, false) && !NpcFireGuard(false, true),
              "other guns always pass");
    }

}   // namespace

int main()
{
    ConfigTests();
    WireTests();
    ConeTests();
    PeerTests();
    HitPacketTests();
    NpcFireTests();
    if (fails) {
        std::printf("%d flame2013 core checks FAILED\n", fails);
        return 1;
    }
    std::printf("flame2013 core: all checks passed\n");
    return 0;
}
