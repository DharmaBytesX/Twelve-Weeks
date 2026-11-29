// Standalone pure-rule tests for net/match/feel-core.hpp.
// g++ -std=c++17 -Wall -Wextra -Werror -pedantic -I mod/src -I mod/src/net/match
//     mod/tests/feel_core_test.cpp -o /tmp/opencode/feel_core_test
//     && /tmp/opencode/feel_core_test

#include "feel-core.hpp"

#include <cassert>
#include <cmath>
#include <cstring>
#include <initializer_list>

using namespace net::match::feel::core;

namespace {

    uint64_t RefHash(const char* s)
    {
        uint64_t h = 0xcbf29ce484222325ULL;
        while (*s) h = (h ^ static_cast<unsigned char>(*s++)) * 0x100000001b3ULL;
        return h;
    }

    void TestConstants()
    {
        assert(kFnvOffset == 0xcbf29ce484222325ULL && kFnvPrime == 0x100000001B3ULL);
        assert(Hash("") == kFnvOffset);
        assert(Hash("blood-pool-01") == RefHash("blood-pool-01"));
        assert(Hash("a") == 0xaf63dc4c8601ec8cULL);
        assert(kFxMax == 8 && kFxKinds == 3 && kFxNameCap == 40);
        assert(std::strcmp(kFxKey[0], "pool") == 0);
        assert(std::strcmp(kFxKey[1], "trail") == 0);
        assert(std::strcmp(kFxKey[2], "drips") == 0);
        assert(kBloodGapSec == 0.17f && kBloodRangeM == 45.0f);
        assert(kBloodTrailStartSec == 0.75f && kBloodTrailPeriodSec == 0.45f);
        assert(kBloodTrailMax == 16 && kBloodPoolMax == 2);
        assert(kBloodPoolStillSec == 1.2f && kBloodPoolSepM == 2.5f);
        assert(kBloodDeadPoolSec == 1.25f && kBloodTeleportSpeed == 8.0f);
        assert(kBloodSpeedEma == 0.12f && kBloodCrawlGate == 0.35f);
        assert(kDefaultWoundedPct == 30);
        assert(kHrxCooldownSec == 0.25f && kHrxGrazeDelaySec == 1.0f);
        assert(kHrxLightGapSec == 1.0f && kHrxClearAtSec == 0.50f);
        assert(kHrxClearBlendSec == 0.25f && kHrxMaxLenSec == 0.65f);
        assert(kHrxN == 19 && kHrxCrouch0 == 13 && kZoneN == 13);
        assert(kMsgLen == 2 && kFlagHeavy == 1);
    }

    void TestFxConfig()
    {
        FxConfig cfg;
        InitDefaultFx(cfg);
        assert(cfg.set[kFxPool].n == 8 && cfg.set[kFxTrail].n == 1 && cfg.set[kFxDrips].n == 1);
        assert(cfg.set[kFxPool].id[0] == Hash("blood-pool-01"));
        assert(cfg.set[kFxPool].id[7] == Hash("blood-pool-08"));
        assert(cfg.set[kFxTrail].id[0] == Hash("blood-splatter-trail"));
        assert(cfg.set[kFxDrips].id[0] == Hash("blood-drips"));
        assert(std::strcmp(cfg.set[kFxPool].name[7], "blood-pool-08") == 0);

        FxSet s = ParseFxSet(" -  foo\tbar\r\nbaz ");
        assert(s.n == 3);
        assert(s.id[0] == Hash("foo") && s.id[1] == Hash("bar") && s.id[2] == Hash("baz"));
        assert(ParseFxSet(nullptr).n == 0 && ParseFxSet("-").n == 0);
        s = ParseFxSet("a b c d e f g h i j");
        assert(s.n == 8 && s.id[7] == Hash("h"));
        assert(std::strlen(s.name[7]) == 1);

        assert(ParseFxLine("pool fx-a fx-b", cfg));
        assert(cfg.set[kFxPool].n == 2 && cfg.set[kFxPool].id[1] == Hash("fx-b"));
        assert(cfg.set[kFxTrail].n == 1);                      // other keys untouched
        assert(ParseFxLine("trail\t-", cfg));
        assert(cfg.set[kFxTrail].n == 0);
        assert(ParseFxLine("drips - blood-drips", cfg));
        assert(cfg.set[kFxDrips].n == 1 && cfg.set[kFxDrips].id[0] == Hash("blood-drips"));
        assert(!ParseFxLine("pooled fx", cfg));
        assert(!ParseFxLine("pool-fx", cfg));
        assert(!ParseFxLine(" pool fx", cfg));
        assert(!ParseFxLine(nullptr, cfg));
        assert(ParseFxLine("pool fx\n", cfg) && cfg.set[kFxPool].n == 1);
    }

    void TestTiming()
    {
        assert(PoolVariant(0, 0) == 0);
        for (uint64_t f : { 0ULL, 1ULL, 2ULL, 100ULL, 123456789ULL })
            for (unsigned n : { 1u, 3u, 8u })
                assert(PoolVariant(f, n) == static_cast<unsigned>(((f * 2654435761ULL) >> 7) % n));

        assert(SecsToFrames(0.0f, 16.0f) == 0);
        assert(SecsToFrames(-1.0f, 16.0f) == 0);
        assert(SecsToFrames(1.0f, 10.0f) == 100);
        assert(SecsToFrames(0.17f, 5.0f) == 34);
        assert(SecsToFrames(1.0f, 1.0f) == 200);            // clamped to 5 ms
        assert(SecsToFrames(1.0f, 100.0f) == 20);           // clamped to 50 ms
        assert(SecsToFrames(0.45f, 50.0f) == 9);
        assert(SecsToFrames(0.45f, 16.0f) == 28);
        assert(SecsToFrames(1.0f, 0.0f) == 200);          // clamped like any short frame
        assert(DueAfterFrames(0, 0, 0));
        assert(!DueAfterFrames(9, 10, 1));                  // a future stamp
        assert(!DueAfterFrames(109, 100, 10) && DueAfterFrames(110, 100, 10));
    }

    void TestBloodMotion()
    {
        assert(BloodSpawnDue(1, 0, 16.0f));
        assert(!BloodSpawnDue(0, 0, 16.0f));
        const uint64_t gap = SecsToFrames(kBloodGapSec, 16.0f);
        assert(gap == 11);
        assert(!BloodSpawnDue(100 + gap - 1, 100, 16.0f));
        assert(BloodSpawnDue(100 + gap, 100, 16.0f));
        assert(!BloodSpawnDue(99, 100, 16.0f));

        assert(StepSpeed(0.0f, false, 0, 0, 1, 0, 100.0f) == 0.0f);
        assert(StepSpeed(0.0f, true, 0, 0, 1, 0, 0.0f) == 0.0f);
        assert(StepSpeed(0.0f, true, 0, 0, 1, 0, 100.0f) == 0.0f);   // 10 m/s snaps
        assert(StepSpeed(0.0f, true, 0, 0, 8, 0, 1000.0f) == 8.0f * 0.12f); // exactly 8
        assert(std::fabs(StepSpeed(1.0f, true, 0, 0, 0, 0, 100.0f) - 0.88f) < 1e-6f);

        assert(PoolSpotDue(false, 1, 1, 1, 1));
        assert(!PoolSpotDue(true, 3.5f, 0, 1, 0));
        assert(!PoolSpotDue(true, 1 + 2.5f, 0, 1, 0));      // strictly > 2.5
        assert(PoolSpotDue(true, 1 + 2.51f, 0, 1, 0));
        assert(PoolSpotDue(true, 1 + 2.0f, 2.0f, 1, 0));    // diagonal
    }

    void TestBloodBody()
    {
        BloodBody b;
        assert(b.state == kUp);
        assert(StepBloodBody(b, kDowned, 0, 0, 1, 10.0f) == kActNone);
        assert(b.downAt == 1 && b.stillSince == 1 && b.state == kDowned);
        assert(StepBloodBody(b, kDowned, 0, 0, 100, 10.0f) == kActNone);
        assert(StepBloodBody(b, kDowned, 0, 0, 121, 10.0f) == kActPool);   // 1.2 s still
        CommitBloodAction(b, kActPool, false, 121, 0, 0);                 // refused: mark spot
        assert(b.pools == 1 && b.poolValid && b.poolX == 0);
        assert(StepBloodBody(b, kDowned, 4, 0, 130, 10.0f) == kActPool);   // > 2.5 m away
        CommitBloodAction(b, kActPool, true, 130, 4, 0);
        assert(b.pools == 2);
        assert(StepBloodBody(b, kDowned, 4, 0, 500, 10.0f) == kActNone);    // cap 2

        BloodBody c;
        StepBloodBody(c, kDowned, 0, 0, 1, 10.0f);
        assert(StepBloodBody(c, kDying, 0, 0, 200, 10.0f) == kActNone);     // dying: no FX
        assert(StepBloodBody(c, kDead, 0, 0, 201, 10.0f) == kActNone);
        assert(StepBloodBody(c, kDead, 0, 0, 325, 10.0f) == kActNone);
        assert(StepBloodBody(c, kDead, 0, 0, 326, 10.0f) == kActDeadPool);  // 1.25 s
        CommitBloodAction(c, kActDeadPool, true, 326, 0, 0);
        assert(StepBloodBody(c, kDead, 0, 0, 900, 10.0f) == kActNone);      // exactly one

        BloodBody d;
        StepBloodBody(d, kDowned, 0, 0, 1, 100.0f);
        int trails = 0;
        for (uint64_t f = 2; f <= 400; ++f) {
            const float x = static_cast<float>(f) * 0.05f;
            const BloodAction a = StepBloodBody(d, kDowned, x, 0, f, 100.0f);
            if (a == kActTrail) {
                ++trails;
                CommitBloodAction(d, kActTrail, true, f, x, 0);
            }
        }
        assert(trails == static_cast<int>(kBloodTrailMax));
        assert(d.trails == kBloodTrailMax && d.lastTrail > 0);

        BloodBody e;
        StepBloodBody(e, kDowned, 0, 0, 1, 100.0f);
        assert(StepBloodBody(e, kDowned, 100, 0, 2, 100.0f) == kActNone);  // teleport clamp
        assert(e.speed == 0.0f);
        assert(StepBloodBody(e, kDowned, NAN, 0, 3, 100.0f) == kActNone && e.speed == 0.0f);
        StepBloodBody(e, kUp, 0, 0, 4, 100.0f);
        assert(e.state == kUp && !e.poolValid);
    }

    void TestHysteresis()
    {
        assert(LowHealth(30.0f, 100.0f, 30));
        assert(!LowHealth(30.01f, 100.0f, 30));
        assert(!LowHealth(0.0f, 100.0f, 30));
        assert(!HighHealth(38.0f, 100.0f, 30));
        assert(HighHealth(38.01f, 100.0f, 30));
        assert(HighHealth(-1.0f, 100.0f, 30));
        assert(!HighHealth(0.0f, 100.0f, 30));
        assert(!WoundedOn(false, 35.0f, 100.0f, 30));
        assert(WoundedOn(true, 35.0f, 100.0f, 30));        // inside the 8-point band
        assert(WoundedOn(true, 38.0f, 100.0f, 30));
        assert(!WoundedOn(true, 38.1f, 100.0f, 30));
        assert(!WoundedOn(true, -1.0f, 100.0f, 30));       // down / dead / match end
    }

    void TestWeapons()
    {
        assert(BaseWeapon(Hash("rifle-vepr-supp")) == Hash("rifle-vepr"));
        assert(BaseWeapon(Hash("shotgun-dragon")) == Hash("shotgun-baserri-over-under"));
        assert(BaseWeapon(Hash("pistol-glock")) == Hash("pistol-glock"));
        assert(BaseWeaponIsGun(Hash("crossbow")));
        assert(!BaseWeaponIsGun(Hash("bare-hands")));
        assert(IsHeavy(Hash("shotgun-shorty")));
        assert(IsHeavy(Hash("rifle-milsniper")));
        assert(IsHeavy(Hash("bow-ellie")));
        assert(IsHeavy(Hash("rifle-frontier-supp")));        // silent clone
        assert(IsHeavy(Hash("bare-hands")));               // any non-gun is a blow
        assert(!IsHeavy(Hash("rifle-vepr")));
        assert(!IsHeavy(Hash("crossbow")));                // its own bolt reaction
        assert(IsCrossbow(Hash("crossbow")));
        assert(!IsCrossbow(Hash("bow-ellie")));
        assert(IsBlowWeapon(Hash("bare-hands")));
        assert(!IsBlowWeapon(Hash("crossbow")));
        assert(!IsBlowWeapon(kBombExplosionSid));
        assert(!IsBlowWeapon(kMolotovSid));
        assert(!IsBlowWeapon(kPipeBombSid));

        assert(OwnHitAllowed(Hash("rifle-vepr"), 30.0f, 100.0f, 70.0f));
        assert(OwnHitAllowed(Hash("bare-hands"), 20.0f, 100.0f, 80.0f));
        assert(!OwnHitAllowed(Hash("rifle-vepr"), 150.0f, 100.0f, 70.0f));
        assert(!OwnHitAllowed(Hash("rifle-vepr"), 0.0f, 100.0f, 100.0f));
        assert(!OwnHitAllowed(Hash("rifle-vepr"), 30.0f, 30.0f, 0.0f));
        assert(!OwnHitAllowed(Hash("rifle-vepr"), 30.0f, 50.0f, 49.9f));
        assert(!OwnHitAllowed(Hash("crossbow"), 30.0f, 100.0f, 70.0f));
        assert(!OwnHitAllowed(kMolotovSid, 30.0f, 100.0f, 70.0f));
        assert(!OwnHitAllowed(0, 30.0f, 100.0f, 70.0f));
    }

    void TestClipsAndZones()
    {
        assert(kZoneN == 13 && kHrxCrouch0 == 13 && kHrxN == 19);
        assert(std::strcmp(kZoneNames[0], "front-l-shldr") == 0);
        assert(std::strcmp(kZoneNames[4], "front-stomach") == 0);
        assert(std::strcmp(kZoneNames[12], "side-r") == 0);
        assert(std::strcmp(kCrouchNames[0], "front-l-shldr") == 0);
        assert(std::strcmp(kCrouchNames[1], "front-r-shldr") == 0);
        assert(std::strcmp(kCrouchNames[2], "back-l-shldr") == 0);
        assert(std::strcmp(kCrouchNames[3], "back-r-shldr") == 0);
        assert(std::strcmp(kCrouchNames[4], "side-l-hip") == 0);
        assert(std::strcmp(kCrouchNames[5], "side-r-hip") == 0);
        assert(std::strcmp(kDirNames[0], "front") == 0 && std::strcmp(kDirNames[3], "right") == 0);
        assert(std::strcmp(ClipName(0), "gesture-ellie-idle-ub-hr-front-l-shldr-add") == 0);
        assert(std::strcmp(ClipName(18), "gesture-ellie-idle-crouch-ub-hr-side-r-hip-add") == 0);
        assert(ClipName(-1) == nullptr && ClipName(19) == nullptr);
        assert(std::strcmp(AnimName(0), "ellie-idle-ub-hr-front-l-shldr-add") == 0);
        assert(AnimName(19) == nullptr);

        assert(ZoneFrom(0, 69, true, false, false) == HZ_FR_SHLDR);
        assert(ZoneFrom(0, 70, true, false, false) == HZ_STOMACH);
        assert(ZoneFrom(0, 0, true, false, true) == HZ_FL_SHLDR);
        assert(ZoneFrom(0, 44, false, false, false) == HZ_FR_HIP);
        assert(ZoneFrom(0, 45, false, false, false) == HZ_STOMACH);
        assert(ZoneFrom(0, 75, false, false, true) == HZ_FL_SHLDR);
        assert(ZoneFrom(1, 74, true, false, false) == HZ_BR_SHLDR);
        assert(ZoneFrom(1, 75, true, false, false) == HZ_BACK_HIGH);
        assert(ZoneFrom(1, 75, true, true, false) == HZ_BR_SHLDR);  // running reaches back
        assert(ZoneFrom(1, 59, false, false, true) == HZ_BL_HIP);
        assert(ZoneFrom(1, 60, false, false, false) == HZ_BACK_LOW);
        assert(ZoneFrom(2, 99, false, false, false) == HZ_SIDE_L);
        assert(ZoneFrom(3, 0, true, true, true) == HZ_SIDE_R);

        assert(CrouchClipId(HZ_FL_SHLDR) == 13 && CrouchClipId(HZ_FL_HIP) == 13);
        assert(CrouchClipId(HZ_FR_HIP) == 14 && CrouchClipId(HZ_STOMACH) == 14);
        assert(CrouchClipId(HZ_BL_SHLDR) == 15 && CrouchClipId(HZ_BACK_HIGH) == 15);
        assert(CrouchClipId(HZ_BR_SHLDR) == 16 && CrouchClipId(HZ_BACK_LOW) == 16);
        assert(CrouchClipId(HZ_SIDE_L) == 17 && CrouchClipId(HZ_SIDE_R) == 18);

        int zone = -1;
        assert(PickReaction(0, 0, true, false, false, true,
                            [](int id) { return id == 14; }, &zone) == 14);
        assert(zone == HZ_FR_SHLDR);
        assert(PickReaction(0, 0, true, false, false, true,
                            [](int id) { return id == HZ_FR_SHLDR; }, &zone) == HZ_FR_SHLDR);
        assert(PickReaction(0, 0, true, false, false, true,
                            [](int) { return false; }, &zone) == -1);
        assert(zone == HZ_FR_SHLDR);
        assert(PickReaction(2, 0, false, false, false, false,
                            [](int id) { return id == HZ_SIDE_L; }) == HZ_SIDE_L);
    }

    void TestDirectionAndRoll()
    {
        float body[16]{}, att[16]{};
        body[7] = 1.0f;
        att[0] = 0.0f; att[2] = 2.0f;
        assert(DirectionFrom(body, att) == 0);              // front
        att[2] = -2.0f;
        assert(DirectionFrom(body, att) == 1);              // behind
        att[2] = 0.0f; att[0] = 2.0f;
        assert(DirectionFrom(body, att) == 2 && SideFrom(body, att) > 0.0f);   // left
        att[0] = -2.0f;
        assert(DirectionFrom(body, att) == 3 && SideFrom(body, att) < 0.0f);   // right
        att[0] = 0.0f; att[2] = NAN;
        assert(DirectionFrom(body, att) == 0);
        assert(DirectionFrom(nullptr, att) == 0 && SideFrom(body, nullptr) == 0.0f);

        uint32_t state = 12345;
        uint32_t want = state;
        want ^= want << 13; want ^= want >> 17; want ^= want << 5;
        assert(NextRoll(state) == want && state == want);
        uint32_t zero = 0;
        assert(NextRoll(zero) != 0 && zero != 0);
    }

    void TestWire()
    {
        uint8_t b[kMsgLen] = { 0xFF, 0xFF };
        EncodeWire(b, 0, false);
        assert(b[0] == 0 && b[1] == 0);
        Wire w;
        assert(DecodeWire(b, sizeof b, w) && w.clip == 0 && !w.heavy);
        EncodeWire(b, kHrxN - 1, true);
        assert(b[0] == 18 && b[1] == kFlagHeavy);
        assert(DecodeWire(b, sizeof b, w) && w.clip == 18 && w.heavy);
        b[1] = 0x05;                                        // unknown flags bits ignored
        assert(DecodeWire(b, sizeof b, w) && w.heavy);
        assert(!DecodeWire(b, 1, w));
        assert(!DecodeWire(nullptr, 2, w));
        b[0] = kHrxN;
        assert(!DecodeWire(b, 2, w));
        EncodeWire(b, -1, false);
        assert(b[0] == 0);
        EncodeWire(b, kHrxN, false);
        assert(b[0] == 0);
        EncodeWire(nullptr, 5, false);                      // no crash
    }

    void TestReactionGaps()
    {
        assert(OwnReactionDue(100, 0, 0, false, false, 10.0f));
        const uint64_t graze = SecsToFrames(kHrxGrazeDelaySec, 10.0f);
        const uint64_t meleeGap = SecsToFrames(kHrxCooldownSec, 10.0f);
        assert(graze == 100 && meleeGap == 25);
        assert(!OwnReactionDue(100 + graze - 1, 100, 0, false, true, 10.0f));
        assert(OwnReactionDue(100 + graze, 100, 0, false, true, 10.0f));
        assert(!OwnReactionDue(100 + meleeGap - 1, 100, 0, true, false, 10.0f));
        assert(OwnReactionDue(100 + meleeGap, 100, 0, true, false, 10.0f));
        assert(!OwnReactionDue(199, 0, 100, false, false, 10.0f));  // light gap
        assert(OwnReactionDue(200, 0, 100, false, false, 10.0f));
        assert(OwnReactionDue(150, 0, 100, true, false, 10.0f));    // melee ignores light gap
        assert(PeerReactionDue(100, 0, 10.0f));
        assert(!PeerReactionDue(124, 100, 10.0f));
        assert(PeerReactionDue(125, 100, 10.0f));

        assert(ClearFrame(0.65f, 100, 10.0f) == 0);
        assert(ClearFrame(0.66f, 100, 10.0f) == 150);       // 0.50 s at 10 ms
        assert(!ClearDue(149, 150) && ClearDue(150, 150));
        assert(!ClearDue(500, 0));
    }

} // namespace

int main()
{
    TestConstants();
    TestFxConfig();
    TestTiming();
    TestBloodMotion();
    TestBloodBody();
    TestHysteresis();
    TestWeapons();
    TestClipsAndZones();
    TestDirectionAndRoll();
    TestWire();
    TestReactionGaps();
    return 0;
}
