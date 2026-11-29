// Standalone pure-rule tests for net/match/bloodbuild-core.hpp.
// g++ -std=c++17 -Wall -Wextra -Werror -pedantic -I mod/src -I mod/src/net/match
//     mod/tests/bloodbuild_core_test.cpp -o /tmp/opencode/bloodbuild_core_test
//     && /tmp/opencode/bloodbuild_core_test

#include "bloodbuild-core.hpp"

#include <cassert>
#include <cmath>
#include <cstdint>
#include <cstring>

using namespace net::match::bloodbuild::core;

namespace {

    bool Near(float a, float b) { return std::fabs(a - b) < 0.0001f; }

    void TestConstants()
    {
        assert(kWoundZones == 6 && kWoundMax == 6);
        assert(kZoneWeight[0] == 2 && kZoneWeight[1] == 3 && kZoneWeight[2] == 3);
        assert(kZoneWeight[3] == 3 && kZoneWeight[4] == 2 && kZoneWeight[5] == 2);
        assert(!std::strcmp(kZoneJoint[0], "headb"));
        assert(!std::strcmp(kZoneJoint[1], "spineb"));
        assert(!std::strcmp(kZoneJoint[2], "spinec"));
        assert(!std::strcmp(kZoneJoint[3], "spined"));
        assert(!std::strcmp(kZoneJoint[4], "l_clavicle"));
        assert(!std::strcmp(kZoneJoint[5], "l_deltoid_helper"));
        assert(kBodyThreshold == 45.0f && kFaceThreshold == 75.0f);
        assert(kCrawlDirtPerStep == 12.5f && kCrawlBloodPerStep == 4.0f);
        assert(kMudCap == 8 && kSpeedEma == 0.12f && kTeleportSpeed == 8.0f);
    }

    void TestHashAndZones()
    {
        assert(Hash(0) == 0u);
        assert(Hash(1) == 1753845952u);
        assert(Hash(12345) == 2435775735u);
        assert(Hash(0xffffffffu) == 1734902346u);
        assert(Hash(1) != Hash(2));

        // One seed per remainder of Hash(seed) % 15: the 2/3/3/3/2/2 buckets.
        const uint32_t residueSeed[15] = {
            0, 4, 14, 7, 11, 29, 17, 1, 28, 9, 13, 24, 6, 3, 60
        };
        const int zoneForResidue[15] = {
            0, 0, 1, 1, 1, 2, 2, 2, 3, 3, 3, 4, 4, 5, 5
        };
        int counts[6] = {};
        for (int r = 0; r < 15; r++) {
            assert(Hash(residueSeed[r]) % 15u == static_cast<uint32_t>(r));
            const int z = PickZone(residueSeed[r]);
            assert(z == zoneForResidue[r]);
            counts[z]++;
        }
        for (int k = 0; k < kWoundZones; k++)
            assert(counts[k] == kZoneWeight[k]);
        for (uint32_t seed = 0; seed < 4096; seed++) {
            const int z = PickZone(seed);
            assert(z >= 0 && z < kWoundZones);
        }
    }

    void TestHits()
    {
        // hit zone seed = (uint32)(hpAfter * 16) * 2654435761 + i * 40503
        assert(HitZoneSeed(100.0f, 0) == 0xdab89240u);
        assert(HitZoneSeed(100.0f, 1) == 0xdab89240u + kSeedStep);
        assert(HitZoneSeed(1000000.0f, 0) == 0xc9d0e400u); // wraps like the ext
        assert(PickZone(HitZoneSeed(100.0f, 0)) == 4);

        assert(HitWoundCount(5.99f) == 0);
        assert(HitWoundCount(6.0f) == 1);
        assert(HitWoundCount(34.99f) == 1);
        assert(HitWoundCount(35.0f) == 2);
        assert(HitWoundCount(100.0f) == 2);
        assert(HitWoundCount(35.0f, 5) == 1);
        assert(HitWoundCount(35.0f, 4) == 2);
        assert(HitWoundCount(35.0f, 6) == 0);
        assert(HitWoundCount(6.0f, 6) == 0);
        assert(HitWoundDelay(0) == 250.0);
        assert(HitWoundDelay(1) == 340.0);
    }

    void TestEscalationAndNearby()
    {
        Escalation e = Escalate(44.999f, false, false, false);
        assert(Near(e.blood, 44.999f) && !e.body && !e.mouth && !e.hand);
        e = Escalate(45.0f, false, false, false);
        assert(e.body && !e.mouth && !e.hand);
        e = Escalate(74.999f, false, false, false);
        assert(e.body && !e.mouth && !e.hand);
        e = Escalate(75.0f, false, false, false);
        assert(e.body && e.mouth && e.hand);
        e = Escalate(120.0f, false, false, false);
        assert(e.blood == 100.0f && e.body && e.mouth && e.hand);
        e = Escalate(75.0f, true, true, true);
        assert(!e.body && !e.mouth && !e.hand);   // already staged: never re-queue
        e = Escalate(75.0f, true, false, false);
        assert(!e.body && e.mouth && e.hand);

        assert(kBodyDelayMs == 120.0 && kMouthDelayMs == 300.0 && kHandDelayMs == 500.0);
        assert(NearbyHit(5.0f, 0.0f));             // the 5 m boundary is inclusive
        assert(NearbyHit(3.0f, 4.0f));
        assert(!NearbyHit(5.0001f, 0.0f));
        assert(!NearbyHit(0.0f, -5.0001f));
        assert(NearbyHit(std::nanf(""), 0.0f));    // ext rejects only d2 > 25
        assert(kDownBlood == 12.0f && kNearbyBlood == 8.0f);
        assert(kNearbyBodyDelayMs == 200.0);
    }

    void TestCrawl()
    {
        // A 1 m move in 50 ms is 20 m/s: teleport -> v = 0, speed decays by EMA,
        // but the decayed speed still clears the 0.35 m/s metre gate.
        CrawlStep s = StepCrawl(1.0f, 0.0f, 1.0f, 0.0f, 50.0f, true);
        assert(Near(s.speed, 0.88f) && Near(s.crawlM, 1.0f));
        // A 2 m move in 1 s is 2 m/s: 10 -> 10 + (2 - 10) * 0.12 = 9.04.
        s = StepCrawl(10.0f, 0.0f, 2.0f, 0.0f, 1000.0f, true);
        assert(Near(s.speed, 9.04f) && Near(s.crawlM, 2.0f));
        // Standing still while getting up: speed still updates, metres do not.
        s = StepCrawl(10.0f, 0.0f, 2.0f, 0.0f, 1000.0f, false);
        assert(Near(s.speed, 9.04f) && s.crawlM == 0.0f);
        // Below the 0.35 m/s gate, no crawl metres are added.
        s = StepCrawl(0.0f, 0.0f, 0.5f, 0.0f, 1000.0f, true);
        assert(Near(s.speed, 0.06f) && s.crawlM == 0.0f);

        assert(!CrawlDue(1.999f) && CrawlDue(2.0f) && CrawlDue(2.001f));
        assert(CrawlDirt(87.5f) == 100.0f);
        assert(CrawlDirt(99.0f) == 100.0f);
        assert(Near(CrawlDirt(10.0f), 22.5f));
        assert(Near(CrawlBlood(10.0f), 14.0f));
        assert(MudAllowed(7) && !MudAllowed(8) && !MudAllowed(99));
    }

    void TestPairsAndAbort()
    {
        PairAmounts a = PairAmountsFor(true);
        assert(a.victimBlood == 40.0f && a.attackerBlood == 22.0f);
        a = PairAmountsFor(false);
        assert(a.victimBlood == 14.0f && a.attackerBlood == 0.0f);
        assert(kThroatBlood == 12.0f);
        assert(PairZoneSeed(0x1234u) == 0x9d329fbu);
        assert(PickZone(PairZoneSeed(0)) >= 0);

        assert(KillFrameDelayMs(0.0f) == 1200.0);
        assert(KillFrameDelayMs(0.2f) == 1200.0);
        assert(Near(static_cast<float>(KillFrameDelayMs(0.2001f)), 200.1f));
        assert(KillFrameDelayMs(3.5f) == 3500.0);
        assert(KillFrameDelayMs(3.5001f) == 3500.0);
        assert(KillFrameDelayMs(-1.0f) == 1200.0);

        assert(!AbortDue(1060.0, 1000.0));         // exactly now + 60 is kept
        assert(AbortDue(1060.0001, 1000.0));
        assert(!AbortDue(1059.9, 1000.0));
        assert(!AbortDue(500.0, 1000.0));
    }

    void TestInterrogationAndGxb()
    {
        assert(InterrogateBlood(0) == 3.0f);
        assert(InterrogateBlood(1) == 25.0f);
        assert(InterrogateBlood(2) == 25.0f);
        assert(InterrogateBlood(-1) == 25.0f);
        assert(kGxbWoundBlood == 12.0f && kGxbWoundDelayMs == 30.0);
        assert(DueTime(1000.0, 30.0) == 1030.0);
        assert(PoolVariant(1, 0) == 1);
        assert(PoolVariant(100, 1) == 6);
        assert(PoolVariant(12345, 2) == 7);
        assert(PoolVariant(0xffffffffULL, 3) == 1);
        for (uint64_t f = 0; f < 100; f++)
            for (unsigned p = 0; p < 100; p++) {
                const unsigned v = PoolVariant(f, p);
                assert(v >= 1 && v <= 8);
            }
    }

    void TestMeleeKind()
    {
        // FNV-1a is the mod's SID() hash, so the pure SID tables are exact.
        assert(Fnv1a64("") == 0xcbf29ce484222325ULL);
        assert(Fnv1a64("a") == 0xaf63dc4c8601ec8cULL);
        assert(Fnv1a64("hatchet") == 0x2bb2c011d62c43c8ULL);
        assert(Fnv1a64("machete") == 0x14a29fcb8457079cULL);
        assert(Fnv1a64("blood-pool-01") == 0x57d66c4ee0538e80ULL);
        assert(Fnv1a64(nullptr) == 0xcbf29ce484222325ULL);

        assert(MeleeClassOf(Fnv1a64("hatchet")) == k1HBlade);
        assert(MeleeClassOf(Fnv1a64("machete-scar")) == kMachete);
        assert(MeleeClassOf(Fnv1a64("fireman-axe")) == k2HBlunt);
        assert(MeleeClassOf(Fnv1a64("crowbar")) == k1HBlunt);
        assert(MeleeClassOf(0) == kNotMelee);
        assert(BaseWeapon(Fnv1a64("pistol-glock-supp")) == Fnv1a64("pistol-glock"));
        assert(BaseWeapon(Fnv1a64("shotgun-dragon")) == Fnv1a64("shotgun-baserri-over-under"));
        assert(IsGun(Fnv1a64("rifle-vepr")) && IsGun(Fnv1a64("bow-explosive")));
        assert(IsKnife(Fnv1a64("dagger-scar-lev-player")));
        assert(!IsKnife(Fnv1a64("switchblade")));

        // invalid weapon / damage -> no melee note at all.
        assert(MeleeKind(0, 17.0f) == kMeleeNotBlow);
        assert(MeleeKind(~0ULL, 17.0f) == kMeleeNotBlow);
        assert(MeleeKind(Fnv1a64("hatchet"), 0.0f) == kMeleeNotBlow);
        assert(MeleeKind(Fnv1a64("hatchet"), -1.0f) == kMeleeNotBlow);
        assert(MeleeKind(Fnv1a64("hatchet"), std::nanf("")) == kMeleeNotBlow);
        assert(MeleeKind(Fnv1a64("hatchet"), 40.0001f) == kMeleeNotBlow);

        // blade classes, with 40 damage still valid.
        assert(MeleeKind(Fnv1a64("hatchet"), 40.0f) == kMeleeBlade);
        assert(MeleeKind(Fnv1a64("hatchet-modern"), 25.0f) == kMeleeBlade);
        assert(MeleeKind(Fnv1a64("tomahawk"), 25.0f) == kMeleeBlade);
        assert(MeleeKind(Fnv1a64("machete"), 34.0f) == kMeleeBlade);
        assert(MeleeKind(Fnv1a64("machete-scar"), 34.0f) == kMeleeBlade);

        // blunt / fists / unlisted ids -> 0 (a blow, but not a blade).
        assert(MeleeKind(Fnv1a64("crowbar"), 20.0f) == kMeleeBlunt);
        assert(MeleeKind(Fnv1a64("lead-pipe"), 20.0f) == kMeleeBlunt);
        assert(MeleeKind(Fnv1a64("baseball-bat"), 20.0f) == kMeleeBlunt);
        assert(MeleeKind(Fnv1a64("fireman-axe"), 20.0f) == kMeleeBlunt);
        assert(MeleeKind(Fnv1a64("abby-unarmed"), 17.0f) == kMeleeBlunt);
        assert(MeleeKind(Fnv1a64("some-unlisted-id"), 17.0f) == kMeleeBlunt);
        assert(MeleeKind(Fnv1a64("switchblade"), 17.0f) == kMeleeBlunt);

        // guns (including clones / aliases), the two knife ids and the bomb SIDs -> -1.
        assert(MeleeKind(Fnv1a64("rifle-vepr"), 17.0f) == kMeleeNotBlow);
        assert(MeleeKind(Fnv1a64("rifle-vepr-supp"), 17.0f) == kMeleeNotBlow);
        assert(MeleeKind(Fnv1a64("pistol-glock-supp"), 17.0f) == kMeleeNotBlow);
        assert(MeleeKind(Fnv1a64("shotgun-dragon"), 17.0f) == kMeleeNotBlow);
        assert(MeleeKind(Fnv1a64("flamethrower"), 17.0f) == kMeleeNotBlow);
        assert(MeleeKind(Fnv1a64("dagger-scar-lev-player"), 17.0f) == kMeleeNotBlow);
        assert(MeleeKind(Fnv1a64("knife-survival-mel-player"), 17.0f) == kMeleeNotBlow);
        assert(MeleeKind(kBombExplosionSid, 200.0f) == kMeleeNotBlow);
        assert(MeleeKind(kMolotovSid, 17.0f) == kMeleeNotBlow);
        assert(MeleeKind(kPipeBombSid, 17.0f) == kMeleeNotBlow);
    }

    void TestGoreRules()
    {
        assert(kGxArrow == 0x8000 && kGxMaxShots == 6);
        assert(kWoundHead == 0 && kWoundSpine == 3);
        assert(Near(kGxPoolDelayMs, 1400.0));

        assert(GoreClass(Fnv1a64("pistol-beretta")) == 1);
        assert(GoreClass(Fnv1a64("pistol-glock-supp")) == 1);          // clone normalised
        assert(GoreClass(Fnv1a64("rifle-vepr")) == 2);
        assert(GoreClass(Fnv1a64("rifle-vepr-supp")) == 2);
        assert(GoreClass(Fnv1a64("shotgun-shorty")) == 4);
        assert(GoreClass(Fnv1a64("shotgun-dragon")) == 4);             // dragon's buckshot
        assert(GoreClass(Fnv1a64("rifle-remington-bolt")) == 8);
        assert(GoreClass(Fnv1a64("rifle-vintage")) == 8);
        assert(GoreClass(0) == 0);

        assert(GoreKnee(4, true) && !GoreKnee(2, true));               // knee only on a shotgun
        assert(GoreZone(kAimHead, false) == kWoundHead);
        assert(GoreZone(kAimTorso, false) == kWoundSpine);
        assert(GoreZone(kAimKnee, true) == -1);                        // no mask for a knee

        const uint16_t shots[6] = { 100, 500, kGxArrow | 700, 900, 0, 0 };
        assert(!IsLastGoreShot(shots, 4, 0));
        assert(!IsLastGoreShot(shots, 4, 1));                          // shot #3 follows
        assert(!IsLastGoreShot(shots, 4, 2));                          // an arrow row itself
        assert(IsLastGoreShot(shots, 4, 3));
        const uint16_t tailArrow[6] = { 100, kGxArrow | 500, 0, 0, 0, 0 };
        assert(IsLastGoreShot(tailArrow, 2, 0));                       // the arrow is skipped
        assert(!IsLastGoreShot(nullptr, 0, 0));

        assert(GoreWanted(0, kWoundHead) && GoreWanted(8, kWoundSpine));
        assert(!GoreWanted(-1, kWoundHead) && !GoreWanted(0, -1));
        assert(GorePoolWanted(0, true) && !GorePoolWanted(0, false));
        assert(!GorePoolWanted(-1, true));
    }

}

int main()
{
    TestConstants();
    TestHashAndZones();
    TestHits();
    TestEscalationAndNearby();
    TestCrawl();
    TestPairsAndAbort();
    TestInterrogationAndGxb();
    TestMeleeKind();
    TestGoreRules();
    return 0;
}
