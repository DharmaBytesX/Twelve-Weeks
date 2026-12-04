#pragma once

#include <cstdint>
#include <cstdio>
#include <cstring>
#include <cstdlib>
#include <cstring>

// Pure core of tools/ext/privlobby.c.
namespace net::ui::privlobby::core {

    // daemon op 0xF8 / 0xF9, version 1.
    inline constexpr int kOp = 0xF8;
    inline constexpr int kRep = 0xF9;
    inline constexpr int kVer = 1;

    inline constexpr int kNMem = 8;                 // PL_NMEM
    inline constexpr int kCodeLen = 5;              // PL_CODE_LEN
    inline constexpr int kAuto = 255;               // PL_AUTO
    inline constexpr int kMapVote = -1;             // PL_MAP_VOTE
    inline constexpr int kMapRandom = -2;           // PL_MAP_RANDOM

    enum Sub {
        kState = 1,
        kCreate,
        kJoin,
        kLeave,
        kSet,
        kTeam,
        kKick,
        kStart,
        kRulesSub,      // `kRules` would clash with the kRules[] table
        kCancel
    };

    enum Rule {
        kParts = 0, kLives, kInv, kDmg, kDown, kResp, kCraft, kFf, kRadar,
        kGlim, kMode, kTime, kTeams, kLate, kMaxp, kAfk, kPing, kRuleN
    };

    struct RuleDef {
        const char* key;
        const char* label;
        int def;
        int nv;
        int v[12];
    };

    // = tools/private_lobby.py RULES, same order.
    inline constexpr RuleDef kRules[kRuleN] = {
        { "parts",  "PARTS EARNED",  100, 6,  {50, 100, 150, 200, 300, 500, 0,0,0,0,0,0} },
        { "lives",  "TEAM LIVES",    20, 11,  {5, 10, 15, 20, 25, 30, 40, 50, 75, 100, 0, 0} },
        { "invuln", "INVINCIBILITY", 0,  2,   {0, 1, 0,0,0,0,0,0,0,0,0,0} },
        { "dmg",    "DAMAGE MODEL",  0,  2,   {0, 1, 0,0,0,0,0,0,0,0,0,0} },
        { "downed", "DOWNED SYSTEM", 1,  2,   {1, 0, 0,0,0,0,0,0,0,0,0,0} },
        { "resp",   "RESPAWN TIMER", 0,  5,   {0, 3, 5, 10, 15, 0,0,0,0,0,0,0} },
        { "craft",  "FREE CRAFTING", 0,  2,   {0, 1, 0,0,0,0,0,0,0,0,0,0} },
        { "ff",     "FRIENDLY FIRE", 0,  2,   {0, 1, 0,0,0,0,0,0,0,0,0,0} },
        { "radar",  "RADAR",         1,  2,   {1, 0, 0,0,0,0,0,0,0,0,0,0} },
        { "glim",   "GUN LIMITS",    1,  2,   {1, 0, 0,0,0,0,0,0,0,0,0,0} },
        { "mode",   "MODE",          0,  2,   {0, 1, 0,0,0,0,0,0,0,0,0,0} },
        { "time",   "MATCH TIME",    0,  6,   {0, 5, 10, 15, 20, 30, 0,0,0,0,0,0} },
        { "teams",  "TEAMS",         0,  3,   {0, 1, 2, 0,0,0,0,0,0,0,0,0} },
        { "late",   "LATE JOIN",     1,  2,   {1, 0, 0,0,0,0,0,0,0,0,0,0} },
        { "maxp",   "MAX PLAYERS",   8,  7,   {2, 3, 4, 5, 6, 7, 8, 0,0,0,0,0} },
        { "afk",    "AFK REMOVAL",   0,  2,   {0, 1, 0,0,0,0,0,0,0,0,0,0} },
        { "ping",   "PING LIMIT",    0,  2,   {0, 1, 0,0,0,0,0,0,0,0,0,0} },
    };

    struct State {
        int ok = 0, in = 0, own = 0, me = 0, st = 0, go = 0, n = 0;
        int map = kMapVote;
        unsigned long long pool = 0, av = 0;
        int r[kRuleN];
        char err[16] = {}, code[8] = {};
        char nm[kNMem][24] = {};
        int tm[kNMem] = {};
        int host[kNMem] = {};
    };

    // next/previous allowed value (wraps).
    [[nodiscard]] inline int Step(int i, int v, int d) noexcept
    {
        int k = 0;
        for (; k < kRules[i].nv; ++k)
            if (kRules[i].v[k] == v) break;
        if (k >= kRules[i].nv) k = 0;
        return kRules[i].v[(k + kRules[i].nv + d) % kRules[i].nv];
    }

    inline void Copy(char* dst, size_t cap, const char* src) noexcept
    {
        if (!dst || !cap) return;
        size_t len = src ? std::strlen(src) : 0;
        if (len >= cap) len = cap - 1;
        if (len && src) std::memcpy(dst, src, len);
        dst[len] = 0;
    }

    // `pl_parse_state`: "k=v ...", PR_* defaults, pN/tN/hN members.
    inline int ParseState(const char* t, State& o) noexcept
    {
        o = State{};
        for (int i = 0; i < kRuleN; ++i) o.r[i] = kRules[i].def;
        for (int k = 0; k < kNMem; ++k) o.tm[k] = kAuto;
        if (!t) return 0;

        char k[16], v[48];
        int n = 0, got = 0;
        while (std::sscanf(t, " %15[^= ]=%47s%n", k, v, &n) == 2) {
            t += n;
            ++got;

            if (!std::strcmp(k, "ok")) o.ok = std::atoi(v);
            else if (!std::strcmp(k, "err")) Copy(o.err, sizeof o.err, v);
            else if (!std::strcmp(k, "in")) o.in = std::atoi(v);
            else if (!std::strcmp(k, "code")) Copy(o.code, sizeof o.code, v);
            else if (!std::strcmp(k, "own")) o.own = std::atoi(v);
            else if (!std::strcmp(k, "me")) o.me = std::atoi(v);
            else if (!std::strcmp(k, "st")) o.st = std::atoi(v);
            else if (!std::strcmp(k, "go")) o.go = std::atoi(v);
            else if (!std::strcmp(k, "n")) {
                o.n = std::atoi(v);
                if (o.n < 0) o.n = 0;
                if (o.n > kNMem) o.n = kNMem;
            }
            else if (!std::strcmp(k, "map")) o.map = std::atoi(v);
            else if (!std::strcmp(k, "pool")) o.pool = std::strtoull(v, nullptr, 16);
            else if (!std::strcmp(k, "av")) o.av = std::strtoull(v, nullptr, 16);
            else if ((k[0] == 'p' || k[0] == 't' || k[0] == 'h')
                     && k[1] >= '0' && k[1] <= '9' && !k[2]) {
                int m = k[1] - '0';
                if (m < kNMem) {
                    if (k[0] == 'p') {
                        Copy(o.nm[m], sizeof o.nm[m], v);
                        for (char* c = o.nm[m]; *c; ++c)
                            if (*c == '_') *c = ' ';
                    } else if (k[0] == 't') {
                        o.tm[m] = std::atoi(v);
                    } else {
                        o.host[m] = std::atoi(v);
                    }
                }
            } else {
                for (int i = 0; i < kRuleN; ++i)
                    if (!std::strcmp(k, kRules[i].key)) { o.r[i] = std::atoi(v); break; }
            }
        }
        return got;
    }

} // namespace net::ui::privlobby::core
