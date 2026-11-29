#pragma once

// Pure rules for the native voxchar owner (ported from tools/ext/voxchar.c).
// No Windows, engine, DC, net or log includes: the owner supplies observations,
// the wall clock, faction/female resolution and the actual SetCharacter call.
// Tests: mod/tests/voxchar_core_test.cpp.

#include <cstddef>
#include <cstdint>

namespace net::audio::voxchar::core {

    inline constexpr int kMaxPending   = 16;
    inline constexpr uint64_t kGiveUpMs = 30000;
    inline constexpr uint32_t kMaxDropLogs = 20;
    inline constexpr uint32_t kMaxSetLogs  = 60;
    inline constexpr int kFactionCount = 2;

    inline constexpr const char* kGroupNames[kFactionCount][2] = {
        { "any-scar-male", "any-scar-female" },
        { "any-militia-male", "any-militia-female" }
    };

    inline constexpr uint64_t kGroupKeys[kFactionCount][2] = {
        { 0x45a32dfe7b49a37dULL, 0x24f11b2eaaca2ea0ULL },
        { 0x50430924422a85e1ULL, 0xe17f17c18075c294ULL }
    };

    enum FemaleMode { kOff = 0, kShow = 1, kMixed = 2, kAlways = 3 };
    enum DropReason { kNone = 0, kVtableChanged = 1, kOwnerChanged = 2, kNoOwner = 3, kUnknownFaction = 4, kEngineSet = 5 };
    enum Action { kSkip = 0, kSet = 1, kDrop = 2 };

    struct Pending {
        uintptr_t ctl     = 0;
        uint64_t  key     = 0;
        uint64_t  sinceMs = 0;
        uintptr_t vt      = 0;
        uintptr_t owner   = 0;
    };

    struct Observation {
        uintptr_t ctl      = 0;
        uintptr_t vt       = 0;
        uintptr_t owner    = 0;
        uint64_t  nowMs    = 0;
        bool      alive    = false;
        bool      engineHasCharacter = false;
    };

    struct Decision {
        Action      action = kSkip;
        DropReason  reason = kNone;
        const char* group  = nullptr;
        uint64_t    key    = 0;
        bool        log    = false;
    };

    struct State {
        Pending  pending[kMaxPending]{};
        uint32_t drops = 0;
        uint32_t sets  = 0;
    };

    inline bool StrEq(const char* a, const char* b) noexcept
    {
        if (a == b) return true;
        if (!a || !b) return false;
        while (*a && *b) {
            if (*a != *b) return false;
            ++a; ++b;
        }
        return *a == *b;
    }

    inline FemaleMode ParseFemaleMode(const char* s) noexcept
    {
        if (!s) return kMixed;
        if (StrEq(s, "off") || StrEq(s, "0")) return kOff;
        if (StrEq(s, "show")) return kShow;
        if (StrEq(s, "always") || StrEq(s, "female") || StrEq(s, "2")) return kAlways;
        // mixed/1/empty/unknown/null=mixed
        return kMixed;
    }

    inline bool FemaleShown(FemaleMode m) noexcept
    {
        return m >= kShow;
    }

    inline bool IsFaction(int fac) noexcept
    {
        return fac == 0 || fac == 1;
    }

    inline int FactionForSlot(int ownFac, bool friendly) noexcept
    {
        if (!IsFaction(ownFac)) return -1;
        return friendly ? ownFac : (ownFac ^ 1);
    }

    inline bool FemaleLookIndex(int idx) noexcept
    {
        return idx == 6 || idx == 7;
    }

    inline const char* GroupName(int fac, bool female) noexcept
    {
        if (!IsFaction(fac)) return nullptr;
        return kGroupNames[fac][female ? 1 : 0];
    }

    inline uint64_t GroupKey(int fac, bool female) noexcept
    {
        if (!IsFaction(fac)) return 0;
        return kGroupKeys[fac][female ? 1 : 0];
    }

    inline void Reset(State& s) noexcept
    {
        s = State{};
    }

    // Dedupe by ctl, first free slot, publish ctl last, false when full.
    inline bool Note(State& s, const Observation& obs) noexcept
    {
        if (!obs.ctl) return false;
        int freeIdx = -1;
        for (int i = 0; i < kMaxPending; ++i) {
            if (s.pending[i].ctl == obs.ctl) {
                // Already pending: refresh liveness snapshot but keep the original
                // owner/since/key as the ext does (dedupe, no re-publish).
                s.pending[i].vt = obs.vt;
                return true;
            }
            if (s.pending[i].ctl == 0 && freeIdx < 0)
                freeIdx = i;
        }
        if (freeIdx < 0) return false;
        Pending& p = s.pending[freeIdx];
        p.ctl = 0;
        p.key = 0;
        p.sinceMs = obs.nowMs;
        p.vt = obs.vt;
        p.owner = 0;
        p.ctl = obs.ctl; // publish last
        return true;
    }

    inline void Forget(State& s, uintptr_t ctl) noexcept
    {
        if (!ctl) return;
        for (int i = 0; i < kMaxPending; ++i) {
            if (s.pending[i].ctl == ctl) {
                s.pending[i] = Pending{};
                return;
            }
        }
    }

    inline Decision Decide(State& s, int index, const Observation& obs,
                           int fac, bool female) noexcept
    {
        Decision d;
        if (index < 0 || index >= kMaxPending) return d;
        Pending& p = s.pending[index];
        if (!p.ctl) return d;

        auto drop = [&](DropReason reason) noexcept {
            d.action = kDrop;
            d.reason = reason;
            d.log = (++s.drops <= kMaxDropLogs);
            p = Pending{};
            return d;
        };

        if (!obs.alive)
            return drop(kVtableChanged);

        if (obs.owner && p.owner && obs.owner != p.owner)
            return drop(kOwnerChanged);

        if (obs.owner && !p.owner) {
            p.owner = obs.owner;
            // first non-null owner learned and continue
        }

        if (!obs.owner) {
            if (obs.nowMs - p.sinceMs > kGiveUpMs)
                return drop(kNoOwner);
            return d; // skip
        }

        if (obs.engineHasCharacter)
            return drop(kEngineSet);

        if (IsFaction(fac)) {
            d.action = kSet;
            d.group = GroupName(fac, female);
            d.key = GroupKey(fac, female);
            d.log = (++s.sets <= kMaxSetLogs);
            p = Pending{};
            return d;
        }

        if (obs.nowMs - p.sinceMs > kGiveUpMs)
            return drop(kUnknownFaction);

        return d; // skip
    }

} // namespace net::audio::voxchar::core
