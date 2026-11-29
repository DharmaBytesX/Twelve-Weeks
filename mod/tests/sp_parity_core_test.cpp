// Standalone pure-rule tests for net/audio/sp-parity-core.hpp.
// g++ -std=c++17 -Wall -Wextra -Werror -pedantic -I mod/src -I mod/src/net/audio
//     mod/tests/sp_parity_core_test.cpp -o /tmp/opencode/sp_parity_core_test
//     && /tmp/opencode/sp_parity_core_test

#include "sp-parity-core.hpp"

#include <cassert>
#include <cstring>

using namespace net::audio::sp_parity::core;

namespace {

    struct Cfg {
        alignas(16) uint8_t b[kCfgSize] = {};
        const char prefix[16];
        explicit Cfg(const char* p) : prefix{} {
            std::strcpy(const_cast<char*>(prefix), p);
            *reinterpret_cast<const char**>(b + kPrefixOff) = prefix;
        }
    };

    void TestConstants()
    {
        assert(kPoolSlots == 24 && kCfgSize == 0x90 && kMaxConfigs == 20);
        assert(kTickMs == 250 && kFileMs == 2000);
        assert(kAgiWindow == 8 && kAgiSampleAgeMs == 600 && kAgiHoldMs == 600);
        assert(kEffortRangeM == 20.0f && kEffortRangeMaxM == 1000.0f);
        assert(BagGateBytes == BagGateBytes);
    }

    void TestPrefixAndCopy()
    {
        Cfg mlb("mlb-"), abby("abby-"), bag("backpack-mlb-");
        assert(PrefixIs(mlb.b, "mlb-", true));
        assert(!PrefixIs(abby.b, "mlb-", true));
        assert(PrefixIs(bag.b, "backpack-", false));
        assert(!PrefixIs(bag.b, "backpack-", true));
        assert(WantsMlb(mlb.b, 0));
        assert(!WantsMlb(bag.b, 0));
        assert(WantsBag(bag.b, 3) && !WantsBag(bag.b, 0));
        assert(WantsFoley(mlb.b, 0) && !WantsFoley(mlb.b, 3));

        uint8_t copy[kCfgSize];
        std::memcpy(copy, mlb.b, sizeof copy);
        assert(!CopyNeedsRefresh(mlb.b, copy));
        copy[0] = 0x7f;
        assert(CopyNeedsRefresh(mlb.b, copy));
        std::memcpy(copy, mlb.b, sizeof copy);
        const char* p = *reinterpret_cast<const char* const*>(copy + kPrefixOff);
        assert(std::strcmp(p, "mlb-") == 0);
    }

    void TestSwap()
    {
        Cfg a("mlb-"), b("mlb-"), other("other");
        uint8_t* slots[4] = {
            reinterpret_cast<uint8_t*>(&a), reinterpret_cast<uint8_t*>(&b),
            reinterpret_cast<uint8_t*>(&other), nullptr
        };
        uint32_t types[4] = { 0, 0, 0, 0 };
        ConfigSlotView ec{ slots, types, 4 };
        ConfigPool pool;
        pool.prefix = "abby-";

        int writes = 0;
        auto write = [&](uint8_t** slot, uint8_t* value) {
            *reinterpret_cast<uint8_t**>(slot) = value;
            ++writes;
        };
        auto swap = [&]() {
            return SwapConfigSlots(pool, ec, false, WantsFoley, write);
        };
        assert(swap() == 2 && pool.n == 2);
        assert(writes == 2);
        assert(PrefixIs(reinterpret_cast<const uint8_t*>(slots[0]), "abby-", true));
        assert(PrefixIs(reinterpret_cast<const uint8_t*>(slots[1]), "abby-", true));
        assert(!PrefixIs(reinterpret_cast<const uint8_t*>(slots[2]), "abby-", true));
        // The core rewrites the private copy's prefix on allocation; every
        // other byte (mesh sid at +8, suffixes, priorities) stays as authored.
        assert(PrefixIs(pool.copy[0], "abby-", true));
        assert(!std::memcmp(pool.copy[0], a.b, kPrefixOff));
        assert(!std::memcmp(pool.copy[0] + kPrefixOff + sizeof(const char*),
                            a.b + kPrefixOff + sizeof(const char*),
                            kCfgSize - kPrefixOff - sizeof(const char*)));
        assert(PrefixIs(a.b, "mlb-", true));   // the engine's config is not written

        // Idempotent and skips a config already in another pool.
        assert(swap() == 0);
        ConfigPool foreign;
        foreign.prefix = "empty-";
        foreign.orig[0] = other.b;
        foreign.n = 1;
        assert(SwapConfigSlots(foreign, ec, false, WantsMlb, write) == 0);

        // Opt-out restores only the two owned slots.
        writes = 0;
        assert(SwapConfigSlots(pool, ec, true, WantsFoley, write) == 2);
        assert(writes == 2);
        assert(PrefixIs(reinterpret_cast<const uint8_t*>(slots[0]), "mlb-", true));
        assert(PrefixIs(reinterpret_cast<const uint8_t*>(slots[1]), "mlb-", true));

        // Like the ext, the pool keeps ownership after a restore: re-enabling a
        // sidecar does not re-swap the same original again.
        assert(swap() == 0);
        a.b[3] = 0x42;
        assert(swap() == 0);   // our slot is skipped, no refresh yet
        a.b[3] = 0x43;        // simulate a restored slot with mutated bytes
        ConfigPool refresh;
        refresh.prefix = "quiet-";
        refresh.orig[0] = a.b;
        refresh.n = 0;
        uint8_t* one[1] = { reinterpret_cast<uint8_t*>(&a) };
        ConfigSlotView oneEc{ one, types, 1 };
        assert(SwapConfigSlots(refresh, oneEc, false, WantsFoley, write) == 1);
        // A new copy of a mutated original gets this pool's prefix too (the
        // refresh path uses the same rewrite).
        assert(PrefixIs(refresh.copy[0], "quiet-", true));
        assert(!std::memcmp(refresh.copy[0] + kPrefixOff + sizeof(const char*),
                            a.b + kPrefixOff + sizeof(const char*),
                            kCfgSize - kPrefixOff - sizeof(const char*)));
    }

    void TestAgilityAndFx()
    {
        SprintTracker st;
        st.h = 0x1234;
        ObserveSprint(st, 0x1234, 1000, 0.0f, 0.0f, 4.6f);
        ObserveSprint(st, 0x1234, 1250, 1.0f, 0.0f, 4.6f);
        ObserveSprint(st, 0x1234, 1600, 2.0f, 0.0f, 4.6f);
        assert(!ObserveSprint(st, 0x1234, 1850, 20.0f, 0.0f, 4.6f)); // 31 m/s is rejected
        SprintTracker st2;
        st2.h = 0x1234;
        ObserveSprint(st2, 0x1234, 1000, 0.0f, 0.0f, 4.6f);
        ObserveSprint(st2, 0x1234, 1250, 1.0f, 0.0f, 4.6f);
        ObserveSprint(st2, 0x1234, 1600, 2.0f, 0.0f, 4.6f);
        assert(ObserveSprint(st2, 0x1234, 1850, 5.0f, 0.0f, 4.6f)); // ~6.7 m/s
        assert(ObserveSprint(st2, 0x1234, 2000, 5.0f, 0.0f, 4.6f)); // hold through 2450 ms

        AgilityDecision off = DecideAgility(1, false, false, true);
        assert(!off.quiet && !off.soft);
        AgilityDecision soft = DecideAgility(2, false, false, true);
        assert(soft.quiet && soft.soft);
        AgilityDecision mute = DecideAgility(2, true, true, false);
        assert(!mute.quiet && !mute.soft);
        AgilityDecision quiet = DecideAgility(2, false, false, false);
        assert(quiet.quiet && !quiet.soft);

        FireDropInput foot;
        foot.type = Fnv64("foot-effect");
        foot.name = Fnv64("run-1");
        foot.quiet = foot.soft = true;
        assert(ShouldDropFx(foot));
        foot.name = Fnv64("dland");
        assert(!ShouldDropFx(foot));
        foot.name = 0;
        foot.deadOrDowned = true;
        assert(!ShouldDropFx(foot));
        foot.deadOrDowned = false;
        foot.type = Fnv64("gear-effect-upper");
        foot.name = Fnv64("sfx-gear-pistol-unholster-canvas");
        foot.sidearmKeep = true;
        assert(!ShouldDropFx(foot));
        foot.sidearmKeep = false;
        assert(ShouldDropFx(foot));
        foot.type = Fnv64("hand-effect-left");
        assert(ShouldDropFx(foot));
        foot.type = Fnv64("weapon-effect");
        foot.suffix = Fnv64("wpn-pat");
        assert(ShouldDropFx(foot));
        foot.suffix = Fnv64("reload");
        assert(!ShouldDropFx(foot));
        foot.type = Fnv64("dialog-effect");
        assert(!ShouldDropFx(foot));
    }

    void TestSidSetsAndRange()
    {
        assert(IsEffortSid(Fnv64("vox-eff-gen-climb-1-0m")));
        assert(IsEffortSid(Fnv64("vox-eff-gen-breath-sprint-recover-2")));
        assert(!IsEffortSid(Fnv64("vox-eff-gen-pain-medium")));
        assert(IsReloadSid(Fnv64("vox-event-player-reload-weapon-sp")));
        assert(IsReloadSid(Fnv64("abb-gen-reload-weapon-sp-001")));
        assert(IsReloadSid(Fnv64("ell-gen-reload-weapon-wh-010")));
        assert(!IsReloadSid(Fnv64("vox-event-player-reload-end-nope")));
        assert(!IsReloadSid(Fnv64("t2r-silenced-reload-vox")));

        assert(ParseEffortRange("12.5") == 12.5f);
        assert(ParseEffortRange("0") == 0.0f);
        assert(ParseEffortRange("-1") == kEffortRangeM);
        assert(ParseEffortRange("1000") == kEffortRangeM);
        assert(ParseEffortRange("junk") == kEffortRangeM);
        assert(ParseEffortRange(nullptr) == kEffortRangeM);
    }

    void TestCensusAndBagGate()
    {
        CensusEntry ring[kCensusRing];
        int n = 0, head = 0;
        for (int i = 0; i < 600; ++i)
            RingAdd(ring, n, head, CensusEntry{ static_cast<uint64_t>(i), 0, 0, 0 });
        assert(n == kCensusRing && head == 88);

        uint64_t seen[kCensusDedupe] = {};
        int sn = 0, sh = 0;
        const uint64_t key = CensusKey(0x1234, 1, 2);
        assert(!SeenBefore(seen, sn, sh, key));
        assert(SeenBefore(seen, sn, sh, key));
        assert(sn == 1);

        const uint8_t want[9] = { 0x40, 0x84, 0xf6, 0x0f, 0x84, 0x57, 0x2b, 0x00, 0x00 };
        const uint8_t nop[9] = { 0x40, 0x84, 0xf6, 0x66, 0x0f, 0x1f, 0x44, 0x00, 0x00 };
        const uint8_t bad[9] = {};
        bool already = true;
        assert(BagGateBytes(want, already) && !already);
        assert(!BagGateBytes(nop, already) && already);
        assert(!BagGateBytes(bad, already) && !already);
    }

}

int main()
{
    TestConstants();
    TestPrefixAndCopy();
    TestSwap();
    TestAgilityAndFx();
    TestSidSetsAndRange();
    TestCensusAndBagGate();
    return 0;
}
