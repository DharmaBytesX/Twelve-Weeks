#pragma once

// Pure rules of tools/ext/gunlimit.c: the per-team gun limit table, the limit
// mask of a loadout, blocked-row computation, the fallback-class pick, and the
// daemon reply parse / apply. No engine, network, sidecar or clock of its own.
// Tests: mod/tests/gunlimit_core_test.cpp.

#include <cstdint>
#include <cstdio>
#include <cstdlib>
#include <cstring>

namespace net::gunlimit::core {

    // tools/ext/gunlimit.c GL_TABLE -- the table order is the wire's bit order
    // and must equal tools/gunlimit.py LIMITS.
    struct LimitRow {
        const char* ids[3];   // weapon sid variants that count as this gun
        int         max;      // max per team
        const char* name;     // display name ("TACTICAL SHOTGUN")
    };

    inline constexpr LimitRow kTable[] = {
        {{"shotgun-tactical", "shotgun-tactical-supp", nullptr}, 1, "TACTICAL SHOTGUN"},
    };
    inline constexpr int kTableCount = static_cast<int>(sizeof(kTable) / sizeof(kTable[0]));

    // The limit mask of a loadout: bit i set when any of its 3 weapon rows carries
    // a gun from GL_TABLE[i]. `ids` are the row weapon sid strings (null-terminated
    // array, up to 3 entries, owner supplies them from the live weapon tables /
    // lobby object). Returns 0 when the loadout carries no limited gun.
    inline uint32_t MaskOf(const char* const* ids, int nIds) noexcept
    {
        uint32_t m = 0;
        for (int i = 0; i < kTableCount; ++i) {
            for (int k = 0; k < 3 && kTable[i].ids[k]; ++k) {
                for (int j = 0; j < nIds; ++j) {
                    if (ids[j] && std::strcmp(ids[j], kTable[i].ids[k]) == 0) {
                        m |= 1u << i;
                        break;
                    }
                }
            }
        }
        return m;
    }

    // The display name of the limited gun carried by `mask`, or nullptr.
    inline const char* NameOf(uint32_t mask) noexcept
    {
        for (int i = 0; i < kTableCount; ++i)
            if (mask >> i & 1u) return kTable[i].name;
        return nullptr;
    }

    // ext gl_detail_prefix: the blocked-row description starts with this (the
    // caller strips the <font ...> tags for plain text). Format: %s = gun name.
    inline constexpr const char* DetailPrefix() noexcept
    {
        return "<font color=\"#d23c32\">Too many of %s on team.</font>\n\n";
    }

    // The limited guns of `mask` that teammates already hold up to the max (bit i
    // set when gun i is taken on the team). A row whose mask intersects `blocked`
    // is dimmed "TOO MANY" and refused.
    inline uint32_t Blocked(uint32_t mask, uint32_t full) noexcept
    {
        return mask & full;
    }

    // The max of the limited gun carried by `mask` (1 for the tactical shotgun).
    inline int MaxOf(uint32_t mask) noexcept
    {
        for (int i = 0; i < kTableCount; ++i)
            if (mask >> i & 1u) return kTable[i].max;
        return 0;
    }

    // First candidate loadout (preset classes then custom slots) whose limit mask
    // does not intersect `blocked` and that `valid` accepts; -1 when none. The
    // owner supplies each candidate's (mask, valid) pair, e.g. from lo_of(row).
    template <class MaskFn, class ValidFn>
    int Fallback(uint32_t blocked, int nCandidates, MaskFn maskOf, ValidFn valid) noexcept
    {
        for (int r = 0; r < nCandidates; ++r) {
            if (!valid(r)) continue;
            if (!(maskOf(r) & blocked)) return r;
        }
        return -1;
    }

    // ---- daemon reply (op 0xDF): "on=.. team=.. mask=.. deny=.. full=.. pend=.." ----
    struct Reply {
        int   on   = 0;   // limits are on this match
        int   team = 0;   // our team (0/1)
        uint32_t mask = 0; // guns the server holds for us ("held")
        uint32_t deny = 0; // a claim the server refused
        uint32_t full = 0; // guns teammates hold up to the max (dimmed rows)
        uint32_t pend = 0; // a claim still being ranked (~0.6 s of `pend`)
    };

    inline void ParseReply(const char* t, Reply& r) noexcept
    {
        r = Reply{};
        if (!t) return;
        char k[16], v[32];
        int n = 0;
        while (std::sscanf(t, " %15[^= ]=%31s%n", k, v, &n) == 2) {
            int x = std::atoi(v);
            if (!std::strcmp(k, "on"))      r.on = x;
            else if (!std::strcmp(k, "team")) r.team = x & 1;
            else if (!std::strcmp(k, "mask")) r.mask = static_cast<uint32_t>(x);
            else if (!std::strcmp(k, "deny")) r.deny = static_cast<uint32_t>(x);
            else if (!std::strcmp(k, "full")) r.full = static_cast<uint32_t>(x);
            else if (!std::strcmp(k, "pend")) r.pend = static_cast<uint32_t>(x);
            t += n;
        }
    }

    // Apply a finished reply to the running state (pure: returns the new state;
    // the owner writes it to its own statics). `answered` is the request mask this
    // reply answers. `full` is applied only while `on`; `pend` only while `on`.
    struct State {
        uint32_t held   = 0;
        uint32_t deny   = 0;
        uint32_t full   = 0;
        uint32_t pend   = 0;
        uint32_t answered = 0;   // the request mask the last reply answered
        int      on     = 0;
        int      team   = 0;
    };

    inline State ApplyReply(const Reply& r, State s, uint32_t answered) noexcept
    {
        s.held   = r.mask;
        s.deny   = r.deny;
        s.full   = r.on ? r.full : 0;
        s.pend   = r.on ? r.pend : 0;
        s.answered = answered;
        s.on     = r.on;
        s.team   = r.team;
        return s;
    }

} // namespace net::gunlimit::core
