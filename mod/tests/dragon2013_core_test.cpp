// Standalone harness for the pure Dragon's Buckshot burn core (no game headers / no Windows):
//   g++ -std=c++17 -Wall -Wextra -Werror -pedantic -I mod/src/net/match
//       mod/tests/dragon2013_core_test.cpp -o /tmp/dragon2013_core_test && /tmp/dragon2013_core_test
//
// Covers tools/ext/dragon2013.c's config bounds, MSG_DRAGON wire, burn tick hit
// packet, shooter-side ignite / tick / stop and observer-side fx state. The
// runtime module (dragon2013.cpp) is checked by a syntax compile; only the pure
// core runs here.

#include "dragon2013-core.hpp"

#include <cmath>
#include <cstdint>
#include <cstdio>
#include <cstring>
#include <limits>

namespace {

    using namespace net::match::dragon2013::core;

    int fails = 0;
    void Check(bool ok, const char* what)
    {
        std::printf("%s %s\n", ok ? "ok  " : "FAIL", what);
        if (!ok)
            ++fails;
    }

    void ConfigTests()
    {
        Config c;
        Check(kMsgDragon == 0xB7 && std::strcmp(kAmmo, "ammo-dragon-fire") == 0,
              "message id and ammo name");
        Check(std::strcmp(kNoBurn, "t2r-no-dragon-burn.txt") == 0
              && std::strcmp(kConfig, "t2r-dragon.txt") == 0, "sidecar file names");
        Check(c.dmg == kDmg && c.tick == kTick && c.dur == kDur
              && kDmg == 10.0f && kTick == 0.5f && kDur == 2.0f, "default config");

        Check(ValidConfig(0.0f, 0.1f, 0.0f) && ValidConfig(199.9f, 5.0f, 20.0f),
              "config bounds are inclusive where the ext file is");
        Check(!ValidConfig(200.0f, 0.5f, 2.0f) && !ValidConfig(-0.1f, 0.5f, 2.0f),
              "damage must be 0..199");
        Check(!ValidConfig(10.0f, 0.09f, 2.0f) && !ValidConfig(10.0f, 5.1f, 2.0f),
              "tick must be 0.1..5");
        Check(!ValidConfig(10.0f, 0.5f, -0.1f) && !ValidConfig(10.0f, 0.5f, 20.1f),
              "duration must be 0..20");

        Check(ApplyConfigValues(7.0f, 0.25f, 1.5f, c)
              && c.dmg == 7.0f && c.tick == 0.25f && c.dur == 1.5f,
              "ApplyConfigValues accepts and stores valid numbers");
        Check(!ApplyConfigValues(200.0f, 0.5f, 2.0f, c) && c.dmg == 7.0f
              && c.tick == 0.25f && c.dur == 1.5f,
              "ApplyConfigValues leaves the config alone on bad numbers");
        Check(DragonGun(0x1234, 0x1234) && !DragonGun(0x1235, 0x1234)
              && !DragonGun(0, 0) && !DragonGun(0, 0x1234),
              "only the Dragon weapon sid ignites");
        Check(TickMs(c) == 250 && DurMs(c) == 1500, "seconds to milliseconds");
    }

    void WireTests()
    {
        const Wire w = MakeWire(3, 2.04f);
        Check(w.victim == 3 && w.tenths == 20, "secs round to tenths");
        uint8_t b[2] = {};
        Wire mutableWire = w;
        EncodeWire(mutableWire, b);
        Check(b[0] == 3 && b[1] == 20, "wire is [victim][tenths]");

        Wire d{};
        Check(DecodeWire(b, sizeof b, d) && d.victim == 3 && d.tenths == 20,
              "decode the two-byte wire");
        Check(TenthsToSecs(20) == 2.0f && TenthsToSecs(0) == 0.0f
              && TenthsToSecs(250) == 25.0f, "tenths to seconds");
        Check(SecsToTenths(0.04f) == 0 && SecsToTenths(0.06f) == 1,
              "tenths round half up");
        Check(SecsToTenths(-2.0f) == 0 && SecsToTenths(1.0e9f) == 250,
              "tenths clamp to 0..250");

        Check(!DecodeWire(b, 1, d) && !DecodeWire(nullptr, sizeof b, d),
              "decode refuses short / null input");
        const uint8_t badVictim[2] = { 8, 20 };
        const uint8_t badTenths[2] = { 3, 251 };
        Check(!DecodeWire(badVictim, sizeof badVictim, d), "victim must be 0..7");
        Check(!DecodeWire(badTenths, sizeof badTenths, d), "tenths must be <=250");
        const uint8_t padded[3] = { 2, 10, 0xee };
        Check(DecodeWire(padded, sizeof padded, d) && d.victim == 2 && d.tenths == 10,
              "a trailing byte is ignored");
    }

    void HitPacketTests()
    {
        const uint64_t weapon = 0x1122334455667788ULL;
        const uint64_t ammo = 0xfedcba9876543210ULL;
        uint8_t p[kHitPacketLen] = {};
        BuildHitPacket(weapon, ammo, 12.5f, p);
        Check(p[0] == 0x88 && p[7] == 0x11 && p[8] == 0x10 && p[15] == 0xfe,
              "weapon / ammo are little-endian u64");
        Check(p[16] == 0 && p[17] == 0 && p[18] == 0x48 && p[19] == 0x41,
              "damage is a little-endian f32");
        Check(p[20] == 0 && p[21] == 0, "the two trailing bytes are zero");

        HitPacket hp;
        Check(DecodeHitPacket(p, sizeof p, hp) && hp.weapon == weapon
              && hp.ammo == ammo && hp.damage == 12.5f, "decode a hit packet");
        uint64_t w = 0, a = 0;
        float dmg = 0.0f;
        Check(DecodeHitPacket(p, sizeof p, w, a, dmg)
              && w == weapon && a == ammo && dmg == 12.5f, "decode with out params");
        Check(!DecodeHitPacket(p, kHitPacketLen - 1, hp)
              && !DecodeHitPacket(nullptr, sizeof p, hp), "short / null packet refused");

        BuildHitPacket(weapon, ammo, 100000.0f, p);
        Check(DecodeHitPacket(p, sizeof p, hp) && hp.damage == 100000.0f,
              "damage at the sanity limit is accepted");
        BuildHitPacket(weapon, ammo, 100001.0f, p);
        Check(!DecodeHitPacket(p, sizeof p, hp), "damage above the limit refused");
        BuildHitPacket(weapon, ammo, -1.0f, p);
        Check(!DecodeHitPacket(p, sizeof p, hp), "negative damage refused");
        BuildHitPacket(weapon, ammo, std::numeric_limits<float>::quiet_NaN(), p);
        Check(!DecodeHitPacket(p, sizeof p, hp), "NaN damage refused");
        BuildHitPacket(weapon, ammo, std::numeric_limits<float>::infinity(), p);
        Check(!DecodeHitPacket(p, sizeof p, hp), "infinite damage refused");
    }

    void BurnTests()
    {
        Config cfg;
        Check(ApplyConfigValues(10.0f, 0.5f, 2.0f, cfg), "burn test config");
        Burn b;
        Check(b.until_ms == 0 && b.next_ms == 0 && b.h == 0
              && b.ticks == 0 && b.total == 0.0f, "burn starts empty");

        Check(Ignite(b, 1000, 77, cfg) && b.until_ms == 3000
              && b.next_ms == 1500 && b.h == 77, "fresh ignite sets both timers");
        Check(!Ignite(b, 1100, 0, cfg) && b.until_ms == 3000,
              "a missing handle cannot ignite / refresh");
        Check(!TickDue(b, 1499, cfg) && b.next_ms == 1500, "no tick before the first 500 ms");
        Check(TickDue(b, 1500, cfg) && b.next_ms == 2000, "first tick at 1500 ms");
        Check(!TickDue(b, 1999, cfg), "no tick before the next 500 ms");
        Check(TickDue(b, 2000, cfg) && b.next_ms == 2500, "second tick at 2000 ms");

        b.ticks = 2;
        b.total = 20.0f;
        Check(!Ignite(b, 1600, 77, cfg) && b.until_ms == 3600
              && b.next_ms == 2500 && b.ticks == 2 && b.total == 20.0f,
              "a refresh restarts the time but never stacks ticks");
        Check(!TickDue(b, 3600, cfg), "no tick once the burn ran out");

        Stop(b);   // the runtime's tick loop stops an expired burn before a new hit
        Check(Ignite(b, 4000, 99, cfg) && b.until_ms == 6000
              && b.next_ms == 4500 && b.h == 99 && b.ticks == 0 && b.total == 0.0f,
              "a new handle after expiry is a fresh burn");
        Check(!ShouldStop(4000, b, true, true, 99, false, false, false),
              "an active burn keeps going");
        Check(ShouldStop(6000, b, true, true, 99, false, false, false),
              "burnt out after the duration");
        Check(!ShouldStop(5999, b, true, true, 99, false, false, false),
              "not before the duration");
        Check(ShouldStop(4000, b, false, true, 99, false, false, false),
              "match ended");
        Check(ShouldStop(4000, b, true, false, 99, false, false, false),
              "burn switched off");
        Check(ShouldStop(4000, b, true, true, 100, false, false, false),
              "body handle changed (respawn)");
        Check(ShouldStop(4000, b, true, true, 99, true, false, false),
              "body gone");
        Check(ShouldStop(4000, b, true, true, 99, false, true, false),
              "victim went down");
        Check(ShouldStop(4000, b, true, true, 99, false, false, true),
              "dead / grace");

        Stop(b);
        Check(b.until_ms == 0 && b.next_ms == 0 && b.h == 0
              && b.ticks == 0 && b.total == 0.0f, "Stop zeroes the burn");
        Check(!ShouldStop(9999, b, false, false, 0, true, true, true),
              "a stopped burn needs no further stop");
    }

    void VisibleTests()
    {
        Visible v;
        Check(v.until_ms == 0 && v.h == 0 && !v.lit, "observer starts dark");
        Check(!Burning(v, 1000), "nothing burning initially");

        Show(v, 1000, 42, 2.0f);
        Check(Burning(v, 1000) && !Burning(v, 3000) && v.h == 42 && !v.lit,
              "show starts a two-second burn");
        v.lit = true;
        Show(v, 1500, 42, 2.0f);
        Check(Burning(v, 2999) && !Burning(v, 3500) && v.until_ms == 3500 && v.lit,
              "same handle refreshes, keeping the engine burn flag");

        Show(v, 2000, 43, 1.0f);
        Check(v.h == 43 && v.until_ms == 3000 && !v.lit,
              "a new handle resets the old fx state");
        Hide(v);
        Check(v.until_ms == 0 && v.h == 0 && !v.lit && !Burning(v, 2500),
              "hide puts the fire out");
        Show(v, 3000, 44, 0.0f);
        Check(v.until_ms == 0 && v.h == 0, "showing zero seconds puts it out");
    }

}   // namespace

int main()
{
    ConfigTests();
    WireTests();
    HitPacketTests();
    BurnTests();
    VisibleTests();
    if (fails) {
        std::printf("%d dragon2013 core checks FAILED\n", fails);
        return 1;
    }
    std::printf("dragon2013 core: all checks passed\n");
    return 0;
}
