// Standalone harness for the pure voxchar core (no game / engine headers):
//   g++ -std=c++17 -Wall -Wextra -Werror -pedantic -I mod/src -I mod/src/net/audio mod/tests/voxchar_core_test.cpp -o /tmp/opencode/voxchar_core_test && /tmp/opencode/voxchar_core_test

#include "voxchar-core.hpp"

#include <cassert>
#include <cstdint>
#include <cstdio>
#include <cstring>

namespace {

    namespace core = net::audio::voxchar::core;

    void TestGroups()
    {
        assert(std::strcmp(core::kGroupNames[0][0], "any-scar-male") == 0);
        assert(std::strcmp(core::kGroupNames[0][1], "any-scar-female") == 0);
        assert(std::strcmp(core::kGroupNames[1][0], "any-militia-male") == 0);
        assert(std::strcmp(core::kGroupNames[1][1], "any-militia-female") == 0);

        assert(core::kGroupKeys[0][0] == 0x45a32dfe7b49a37dULL);
        assert(core::kGroupKeys[0][1] == 0x24f11b2eaaca2ea0ULL);
        assert(core::kGroupKeys[1][0] == 0x50430924422a85e1ULL);
        assert(core::kGroupKeys[1][1] == 0xe17f17c18075c294ULL);

        assert(std::strcmp(core::GroupName(0, false), "any-scar-male") == 0);
        assert(std::strcmp(core::GroupName(0, true), "any-scar-female") == 0);
        assert(std::strcmp(core::GroupName(1, false), "any-militia-male") == 0);
        assert(std::strcmp(core::GroupName(1, true), "any-militia-female") == 0);
        assert(core::GroupName(-1, false) == nullptr);
        assert(core::GroupName(2, true) == nullptr);

        assert(core::GroupKey(0, false) == 0x45a32dfe7b49a37dULL);
        assert(core::GroupKey(0, true)  == 0x24f11b2eaaca2ea0ULL);
        assert(core::GroupKey(1, false) == 0x50430924422a85e1ULL);
        assert(core::GroupKey(1, true)  == 0xe17f17c18075c294ULL);
        assert(core::GroupKey(9, false) == 0);
    }

    void TestFaction()
    {
        assert(core::IsFaction(0));
        assert(core::IsFaction(1));
        assert(!core::IsFaction(-1));
        assert(!core::IsFaction(2));

        assert(core::FactionForSlot(0, true) == 0);
        assert(core::FactionForSlot(0, false) == 1);
        assert(core::FactionForSlot(1, true) == 1);
        assert(core::FactionForSlot(1, false) == 0);
        assert(core::FactionForSlot(-1, true) == -1);
        assert(core::FactionForSlot(2, false) == -1);
    }

    void TestFemaleMode()
    {
        assert(core::ParseFemaleMode("off") == core::kOff);
        assert(core::ParseFemaleMode("0") == core::kOff);
        assert(core::ParseFemaleMode("show") == core::kShow);
        assert(core::ParseFemaleMode("always") == core::kAlways);
        assert(core::ParseFemaleMode("female") == core::kAlways);
        assert(core::ParseFemaleMode("2") == core::kAlways);
        assert(core::ParseFemaleMode("mixed") == core::kMixed);
        assert(core::ParseFemaleMode("1") == core::kMixed);
        assert(core::ParseFemaleMode("") == core::kMixed);
        assert(core::ParseFemaleMode("unknown") == core::kMixed);
        assert(core::ParseFemaleMode(nullptr) == core::kMixed);
        assert(core::ParseFemaleMode("garbage") == core::kMixed);

        assert(!core::FemaleShown(core::kOff));
        assert(core::FemaleShown(core::kShow));
        assert(core::FemaleShown(core::kMixed));
        assert(core::FemaleShown(core::kAlways));

        assert(!core::FemaleLookIndex(0));
        assert(!core::FemaleLookIndex(5));
        assert(core::FemaleLookIndex(6));
        assert(core::FemaleLookIndex(7));
        assert(!core::FemaleLookIndex(8));
    }

    core::Observation Obs(uintptr_t ctl, uint64_t nowMs, bool alive = true,
                          uintptr_t vt = 0x2000, uintptr_t owner = 0,
                          bool engineHasCharacter = false)
    {
        core::Observation o;
        o.ctl = ctl;
        o.vt = vt;
        o.owner = owner;
        o.nowMs = nowMs;
        o.alive = alive;
        o.engineHasCharacter = engineHasCharacter;
        return o;
    }

    void TestNoteForgetReset()
    {
        core::State s;
        core::Reset(s);
        assert(s.drops == 0 && s.sets == 0);

        // Dedupe by ctl.
        assert(core::Note(s, Obs(0x100, 10)));
        assert(core::Note(s, Obs(0x100, 20, true, 0x3000)));
        int count = 0;
        for (int i = 0; i < core::kMaxPending; ++i) if (s.pending[i].ctl == 0x100) ++count;
        assert(count == 1);
        assert(s.pending[0].vt == 0x3000); // refreshed on dedupe

        // 16-slot cap.
        core::Reset(s);
        for (int i = 0; i < core::kMaxPending; ++i) {
            assert(core::Note(s, Obs(static_cast<uintptr_t>(0x1000 + i), 100)));
        }
        assert(!core::Note(s, Obs(0xDEAD, 100)));

        // Forget / Reset.
        core::Forget(s, 0x1005);
        bool found = false;
        for (int i = 0; i < core::kMaxPending; ++i) if (s.pending[i].ctl == 0x1005) found = true;
        assert(!found);
        // Slot freed can be reused.
        assert(core::Note(s, Obs(0xBEEF, 100)));

        core::Reset(s);
        for (int i = 0; i < core::kMaxPending; ++i) assert(s.pending[i].ctl == 0);
        assert(s.drops == 0 && s.sets == 0);
    }

    void TestDecidePrecedence()
    {
        core::State s;
        core::Reset(s);
        assert(core::Note(s, Obs(0xA0, 1000, true, 0x2000, 0)));
        int idx = 0;
        for (; idx < core::kMaxPending; ++idx) if (s.pending[idx].ctl == 0xA0) break;
        assert(idx < core::kMaxPending);

        // !alive -> Drop kVtableChanged
        core::Decision d = core::Decide(s, idx, Obs(0xA0, 1100, false, 0x2000, 0), 0, false);
        assert(d.action == core::kDrop && d.reason == core::kVtableChanged && d.log);
        assert(s.pending[idx].ctl == 0);

        // changed owner -> Drop kOwnerChanged
        core::Reset(s);
        assert(core::Note(s, Obs(0xA1, 1000, true, 0x2000, 0)));
        idx = 0; for (; idx < core::kMaxPending; ++idx) if (s.pending[idx].ctl == 0xA1) break;
        // First observation learns owner but has unknown faction: skip, owner learned.
        d = core::Decide(s, idx, Obs(0xA1, 1100, true, 0x2000, 0x1111), -1, false);
        assert(d.action == core::kSkip); // learned, unknown faction
        assert(s.pending[idx].owner == 0x1111);
        d = core::Decide(s, idx, Obs(0xA1, 1200, true, 0x2000, 0x2222), 0, false);
        assert(d.action == core::kDrop && d.reason == core::kOwnerChanged);

        // first non-null owner learned and continue (no drop/set)
        core::Reset(s);
        assert(core::Note(s, Obs(0xA2, 1000)));
        idx = 0; for (; idx < core::kMaxPending; ++idx) if (s.pending[idx].ctl == 0xA2) break;
        d = core::Decide(s, idx, Obs(0xA2, 1100, true, 0x2000, 0x3333), -1, false);
        assert(d.action == core::kSkip);
        assert(s.pending[idx].owner == 0x3333);
        // Same learned owner with valid faction should continue to Set.
        d = core::Decide(s, idx, Obs(0xA2, 1200, true, 0x2000, 0x3333), 0, false);
        assert(d.action == core::kSet);

        // no owner -> skip until now-since>30000 then Drop kNoOwner
        core::Reset(s);
        assert(core::Note(s, Obs(0xA3, 1000)));
        idx = 0; for (; idx < core::kMaxPending; ++idx) if (s.pending[idx].ctl == 0xA3) break;
        d = core::Decide(s, idx, Obs(0xA3, 31000, true, 0x2000, 0), 0, false);
        assert(d.action == core::kSkip);
        d = core::Decide(s, idx, Obs(0xA3, 31001, true, 0x2000, 0), 0, false);
        assert(d.action == core::kDrop && d.reason == core::kNoOwner);

        // engineHasCharacter -> Drop kEngineSet
        core::Reset(s);
        assert(core::Note(s, Obs(0xA4, 1000)));
        idx = 0; for (; idx < core::kMaxPending; ++idx) if (s.pending[idx].ctl == 0xA4) break;
        d = core::Decide(s, idx, Obs(0xA4, 1100, true, 0x2000, 0x4444, true), 0, false);
        assert(d.action == core::kDrop && d.reason == core::kEngineSet);

        // valid faction -> Set with group/key and log
        core::Reset(s);
        assert(core::Note(s, Obs(0xA5, 1000)));
        idx = 0; for (; idx < core::kMaxPending; ++idx) if (s.pending[idx].ctl == 0xA5) break;
        d = core::Decide(s, idx, Obs(0xA5, 1100, true, 0x2000, 0x5555, false), 1, true);
        assert(d.action == core::kSet);
        assert(d.reason == core::kNone);
        assert(d.group && std::strcmp(d.group, "any-militia-female") == 0);
        assert(d.key == 0xe17f17c18075c294ULL);
        assert(d.log);
        assert(s.pending[idx].ctl == 0);

        // invalid faction -> skip until >30000 then Drop kUnknownFaction
        core::Reset(s);
        assert(core::Note(s, Obs(0xA6, 1000)));
        idx = 0; for (; idx < core::kMaxPending; ++idx) if (s.pending[idx].ctl == 0xA6) break;
        d = core::Decide(s, idx, Obs(0xA6, 31000, true, 0x2000, 0x6666, false), -1, false);
        assert(d.action == core::kSkip);
        d = core::Decide(s, idx, Obs(0xA6, 31001, true, 0x2000, 0x6666, false), -1, false);
        assert(d.action == core::kDrop && d.reason == core::kUnknownFaction);
    }

    void TestLogCaps()
    {
        // 21st drop / 61st set not logged.
        core::State s;
        core::Reset(s);

        for (uint32_t i = 0; i < 21; ++i) {
            const uintptr_t ctl = static_cast<uintptr_t>(0x10000 + i);
            assert(core::Note(s, Obs(ctl, 1000)));
            int idx = 0; for (; idx < core::kMaxPending; ++idx) if (s.pending[idx].ctl == ctl) break;
            core::Decision d = core::Decide(s, idx, Obs(ctl, 1100, false, 0x2000, 0), 0, false);
            assert(d.action == core::kDrop);
            if (i < 20) assert(d.log);
            else assert(!d.log);
        }
        assert(s.drops == 21);

        core::Reset(s);
        for (uint32_t i = 0; i < 61; ++i) {
            const uintptr_t ctl = static_cast<uintptr_t>(0x20000 + i);
            assert(core::Note(s, Obs(ctl, 1000)));
            int idx = 0; for (; idx < core::kMaxPending; ++idx) if (s.pending[idx].ctl == ctl) break;
            core::Decision d = core::Decide(s, idx, Obs(ctl, 1100, true, 0x2000, 0x7777, false), 0, false);
            assert(d.action == core::kSet);
            if (i < 60) assert(d.log);
            else assert(!d.log);
        }
        assert(s.sets == 61);
    }

} // namespace

int main()
{
    TestGroups();
    TestFaction();
    TestFemaleMode();
    TestNoteForgetReset();
    TestDecidePrecedence();
    TestLogCaps();
    std::printf("voxchar_core_test: ok\n");
    return 0;
}
