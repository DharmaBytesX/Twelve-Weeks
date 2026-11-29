#pragma once

// Pure data / rules of tools/ext/joelmm.c: the nine motion-match set swaps from a
// stock Abby / Ellie pose database to the contributed Joel one. No process scan,
// memory write, thread or file access lives here -- the guarded native owner does
// that. This tree does not ship the Joel paks, so the owner stays inert until a
// private `joelmm_built.h` defines JOELMM_BUILT=1.

#include "sid/sid.hpp"

#include <cstddef>
#include <cstdint>

namespace net::match::joelmm::core {

    inline constexpr int      kN        = 9;
    inline constexpr int      kSlots    = 16;
    inline constexpr uint64_t kType     = 0x6c8560e6f65267ecULL;
    inline constexpr size_t   kRecordBytes = 0x708;
    inline constexpr size_t   kNameOffset  = 0x6f8;
    inline constexpr size_t   kTypeOffset  = 0x700;

    struct Pair { const char* stock; const char* joel; };

    inline constexpr Pair kPairs[kN] = {
        {"abby-player-explore-run", "joel-player-explore-run"},
        {"abby-player-explore-walk", "joel-player-explore-walk"},
        {"abby-player-tense-run", "joel-player-tense-run"},
        {"ellie-player-crouch", "joel-player-crouch"},
        {"ellie-player-tense-sprint", "joel-player-tense-sprint"},
        {"ellie-player-tense-walk", "joel-player-tense-walk"},
        {"ellie-player-tense-goto-smallstep", "joel-player-tense-goto-smallstep"},
        {"ellie-player-uneasy-run", "joel-player-uneasy-run"},
        {"ellie-player-uneasy-walk", "joel-player-uneasy-walk"},
    };

    struct State {
        uint64_t stock[kN] = {};
        uint64_t joel[kN]  = {};
        int      mode = -1;      // 1 = Joel written, 0 = stock written, -1 = nothing yet
        int      scans = 0;
    };

    // Resolve both sides' SIDs once (the ext's jm_stock / jm_joel lazily in the tick).
    inline void Init(State& s) noexcept
    {
        for (int i = 0; i < kN; ++i) {
            s.stock[i] = ToStringId64(kPairs[i].stock);
            s.joel[i]  = ToStringId64(kPairs[i].joel);
        }
    }

    // Which row a resident record's name SID belongs to, or -1.
    [[nodiscard]] inline int Find(const State& s, uint64_t nameSid) noexcept
    {
        for (int i = 0; i < kN; ++i)
            if (nameSid == s.stock[i] || nameSid == s.joel[i])
                return i;
        return -1;
    }

    // A resident slot is valid only while its type qword is still JM_TYPE and its
    // name is one of this row's two SIDs (the ext's re-scan-on-stale rule).
    [[nodiscard]] inline bool SlotValid(const State& s, int row, uint64_t nameSid,
                                        uint64_t typeSid) noexcept
    {
        return typeSid == kType && row >= 0 && row < kN
            && (nameSid == s.stock[row] || nameSid == s.joel[row]);
    }

    [[nodiscard]] inline uint64_t Desired(const State& s, int row, bool joel) noexcept
    {
        return row >= 0 && row < kN ? (joel ? s.joel[row] : s.stock[row]) : 0;
    }

    // ext: a female life (or the opt-out) writes the stock sid back.
    [[nodiscard]] inline bool Wanted(bool female, bool optOut) noexcept
    {
        return !female && !optOut;
    }

} // namespace net::match::joelmm::core
