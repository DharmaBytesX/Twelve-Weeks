// Standalone pure-rule tests for engine/clipfx-core.hpp.
// g++ -std=c++17 -Wall -Wextra -Werror -pedantic -I mod/src -I mod/src/engine
//     mod/tests/clipfx_core_test.cpp -o /tmp/opencode/clipfx_core_test
//     && /tmp/opencode/clipfx_core_test

#include "clipfx-core.hpp"

#include <cassert>
#include <cmath>
#include <cstring>
#include <initializer_list>
#include <limits>

using namespace engine::clipfx::core;

namespace {

    void TestConstants()
    {
        assert(kType == 0xc0d9313c7f55b23eULL);
        assert(kName == 0xc4bcadba8e631b86ULL);
        assert(kJoint == 0x52e7fc8056bc65d7ULL);
        assert(kActor == 0xdcccc5391c47d4daULL);
        assert(kPlayer == 0x4580fab03b7eb9c0ULL);
        assert(kVoiceEffect == 0x36b7cf45b65a6305ULL);
        assert(kScreenBlood == 0x4b1e84fb0b3138b4ULL);
        assert(kRibbonStream == 0xb9d9c3db6fb35cf7ULL);
        assert(kSfxTypes[0] == 0xe46e61567f7193feULL);
        assert(kSfxTypes[1] == 0x1415b308f53e0accULL);
        assert(kSfxTypes[2] == 0x07cf0d54e310e1b1ULL);
        assert(kSidearmSids[0] == 0x1c868031f39f0db2ULL);
        assert(kSidearmSids[5] == 0x10b18d989a75115fULL);
        assert(kPairCap == 64 && kRingCap == 64 && kQueueCap == 16);
        assert(kDiagCap == 32 && kSuffixNames == 18);
        assert(kLagMs == 70.0 && kLateMs == 400.0 && kLateTotalMs == 470.0);
        assert(kSidecarMs == 2000 && kFiniteLimit == 1e6f);
    }

    void TestPair()
    {
        uint64_t pairs[][2] = {
            {0x11, 0xaa}, {kName, 0x1111}, {0x22, 0xbb},
            {kName, 0x2222}, {kActor, kPlayer}
        };
        Entry e{ kType, 1.0f, 5, pairs };
        uint64_t v = 0;
        assert(Pair(&e, kName, v) && v == 0x1111);       // first match wins
        assert(EntryName(&e) == 0x1111);
        assert(HasActorPlayer(&e));
        assert(!Pair(&e, 0x33, v));
        assert(!Pair(nullptr, kName, v));
        Entry noPairs{ kType, 0.0f, 3, nullptr };
        assert(EntryName(&noPairs) == 0 && !HasActorPlayer(&noPairs));

        uint64_t capped[kPairCap][2] = {};
        for (uint32_t i = 0; i < kPairCap; ++i) {
            capped[i][0] = kName;
            capped[i][1] = i + 1;
        }
        Entry big{ kType, 0.0f, kPairCap + 10, capped };
        assert(EntryName(&big) == 1);                    // scan stops at the cap
        capped[63][1] = 9999;
        big.n = kPairCap;
        assert(EntryName(&big) == 1);
    }

    void TestVariant()
    {
        uint64_t pairs[][2] = {
            {kName, 7}, {kActor, kPlayer}, {kJoint, 0x55},
            {kActor, 0x999}, {0x77, 0x88}
        };
        Entry e{ kType, 3.0f, 5, pairs };
        uint64_t out[kPairCap][2] = {};
        const uint32_t n = WithoutPair(&e, kActor, out);
        assert(n == 3);
        assert(out[0][0] == kName && out[0][1] == 7);
        assert(out[1][0] == kJoint && out[1][1] == 0x55);
        assert(out[2][0] == 0x77 && out[2][1] == 0x88);
        const Entry self = WithPairs(e, out, n);
        assert(self.frame == 3.0f && self.type == kType && self.n == 3);
        assert(!HasActorPlayer(&self));
        assert(WithoutPair(nullptr, kActor, out) == 0);
    }

    void TestPositionAndJoint()
    {
        float good[3] = { 1.0f, -2.5f, 999999.0f };
        assert(PositionFinite(good));
        const float nanPos[3] = { std::nanf(""), 0.0f, 0.0f };
        const float infPos[3] = { 0.0f, std::numeric_limits<float>::infinity(), 0.0f };
        const float huge[3] = { 0.0f, 1e6f, 0.0f };
        assert(!PositionFinite(nanPos) && !PositionFinite(infPos));
        assert(!PositionFinite(huge) && !PositionFinite(nullptr));

        assert(ChooseJoint(true, true) == JointChoice::Keep);
        assert(ChooseJoint(true, false) == JointChoice::Keep);
        assert(ChooseJoint(false, true) == JointChoice::Replace);
        assert(ChooseJoint(false, false) == JointChoice::Skip);
    }

    void TestVerdict()
    {
        assert(Decide(-1, 69.9, true, true) == Verdict::Wait);
        assert(Decide(-1, 70.0, true, false) == Verdict::Engine);
        assert(Decide(-1, 70.0, false, true) == Verdict::Engine);
        assert(Decide(-1, 70.0, false, false) == Verdict::Silent);
        assert(Decide(1, 10.0, false, false) == Verdict::Engine);
        assert(Decide(0, 200.0, false, true) == Verdict::Silent);
        assert(Decide(-1, 470.0, true, true) == Verdict::Engine);
        assert(Decide(-1, 470.1, true, true) == Verdict::Late);
        assert(Decide(0, 471.0, false, false) == Verdict::Late);
    }

    void TestRing()
    {
        assert(RingIndex(63) == 63 && RingIndex(64) == 0 && RingIndex(65) == 1);
        RingEntry ring[kRingCap] = {};
        const uint8_t obj1 = 0, obj2 = 0;
        ring[RingIndex(64)].name = 0x1234;
        ring[RingIndex(64)].obj = &obj1;
        ring[RingIndex(64)].t60 = 100;
        ring[RingIndex(65)].name = 0x9999;
        ring[RingIndex(65)].obj = &obj2;
        ring[RingIndex(65)].t60 = 100;
        assert(HadSince(ring, 0x1234, &obj1, 100, true));
        assert(HadSince(ring, 0x7777, &obj1, 100, false));
        assert(!HadSince(ring, 0x1234, &obj1, 101, true));
        assert(!HadSince(ring, 0x1234, &obj2, 100, true));
        assert(!HadSince(ring, 0x1234, &obj1, 100, false) == false);
        assert(!HadSince(nullptr, 1, &obj1, 0, false));
    }

    void TestSidearm()
    {
        for (int k = 0; k < 6; ++k)
            for (uint64_t t : kSfxTypes)
                assert(SasfxKind(t, kSidearmSids[k]) == k);
        assert(SasfxKind(kSfxTypes[0], 0x1234) == -1);
        assert(SasfxKind(0x1234, kSidearmSids[0]) == -1);
        assert(!std::strcmp(CullReason(1), "out of range (distance m / max range + 3 m)"));
        assert(!std::strcmp(CullReason(0xb), "owner object gone"));
        assert(!std::strcmp(CullReason(77), "other"));

        assert(SuffixAllowed("-military", false) && SuffixAllowed("-leather", false));
        assert(SuffixAllowed("-parka", true) && !SuffixAllowed("-leather", true));
        assert(!SuffixAllowed("-cotton", false));
        assert(!std::strcmp(SuffixFor("-leather", true), "-parka"));
        assert(!std::strcmp(SuffixFor("-leather", false), "-leather"));
        assert(!std::strcmp(SuffixFor("?", true), "-cotton"));
        assert(!std::strcmp(SuffixFor("?", false), "-military"));

        char name[96];
        MakeSidearmName(name, sizeof name, 0, nullptr);
        assert(!std::strcmp(name, "sfx-gear-pistol-unholster-canvas"));
        MakeSidearmName(name, sizeof name, 2, "-military");
        assert(!std::strcmp(name, "sfx-gear-lower-pistol-leg-unholster-military"));
        MakeSidearmName(name, sizeof name, 5, "-parka");
        assert(!std::strcmp(name, "sfx-gear-upper-pistol-holster-parka"));
        MakeSidearmName(name, sizeof name, 9, nullptr);
        assert(name[0] == 0);
        MakeSidearmName(name, 8, 2, "-military");
        assert(std::strlen(name) == 7);                   // truncated, still NUL

        char all[kSuffixNames][48] = {};
        int n = 0;
        for (int h = 0; h < 2; ++h) {
            MakeSidearmName(all[n++], 48, h, nullptr);
            for (const char* s : { "-military", "-jeans", "-leather" })
                MakeSidearmName(all[n++], 48, h + 2, s);
            for (const char* s : { "-cotton", "-wind", "-skin", "-parka", "-leather" })
                MakeSidearmName(all[n++], 48, h + 4, s);
        }
        assert(n == static_cast<int>(kSuffixNames));      // 18 bank names
        for (int i = 0; i < n; ++i)
            assert(all[i][0] && std::strlen(all[i]) < 48);
    }

    void TestReplay()
    {
        ReplayLast last[kReplaySlots] = {};
        const uint8_t body = 0;
        assert(!ShouldReplay(last, false, true, 0, 0, 0, &body, 10));
        assert(ShouldReplay(last, true, true, 0, 0, 0, &body, 10));
        assert(!ShouldReplay(last, true, true, 0, 0, 0, &body, 21));
        assert(ShouldReplay(last, true, true, 0, 0, 1, &body, 21)); // dedupe is per kind
        assert(ShouldReplay(last, true, true, 0, 0, 0, &body, 22));
        assert(!ShouldReplay(last, true, false, 0x55, 0, 2, &body, 40));
        assert(!ShouldReplay(last, true, false, 0, 3, 2, &body, 40));
        assert(ShouldReplay(last, true, false, 0, 0, 2, &body, 40));
        assert(!ShouldReplay(last, true, true, 0, 0, -1, &body, 50));
    }

    void TestSjf()
    {
        assert(kSjfModeOwner == 1 && kSjfModeJoint == 3);
        assert(kSjfSiteRva == 0x1ddc747 && kSjfLocatorRva == 0x1ddc779);
        assert(kSjfModeOffset == 0x1c0 && kSjfOwnerHandleOffset == 0x198);
        assert(kSjfOwnerObjectOffset == 0x8 && kSjfPosOffset == 0x100);
        assert(ShouldJointFallback(3, false, true, true, false));
        assert(!ShouldJointFallback(1, false, true, true, false)); // engine already re-attached
        assert(!ShouldJointFallback(3, true, true, true, false));  // joint was found
        assert(!ShouldJointFallback(3, false, false, true, false));// no owner handle
        assert(!ShouldJointFallback(3, false, true, false, false));// exe bytes differ
        assert(!ShouldJointFallback(3, false, true, true, true));  // sidecar opted out
    }

}

int main()
{
    TestConstants();
    TestPair();
    TestVariant();
    TestPositionAndJoint();
    TestVerdict();
    TestRing();
    TestSidearm();
    TestReplay();
    TestSjf();
    return 0;
}
