#include "privlobby.hpp"

#include "log.hpp"                  // TO1_LOG must precede engine/script.hpp
#include "engine/flag.hpp"
#include "engine/lobby.hpp"
#include "engine/script.hpp"        // MENU2
#include "net/base/net-account.hpp"
#include "net/match/match-liveness.hpp"
#include "net/online/daemon-rpc.hpp"
#include "net/protocol/net-protocol.hpp"

#include <winsock2.h>
#include <windows.h>

#include <cstring>

namespace net::ui::privlobby {

    namespace {

        constexpr const char* kLobbyPage = "to1/private13";
        constexpr const char* kSettingsPage = "to1/private13s";
        constexpr const char* kSearchPage = "to1/find-match-menu";
        constexpr size_t kTokenLen = 64;
        constexpr size_t kMaxArg = 47;

        struct Runtime {
            core::State s{};

            int have = 0, fails = 0, goSeen = 0, launches = 0, reopen = 0;

            uint64_t pollAt = 0, msgUntil = 0;

            // queued writes, in order; a write to the same key replaces a waiting one
            int qn = 0;
            int qSub[8]{};
            char qArg[8][kMaxArg + 1]{};

            unsigned seq = 0, setSeq = 0, inflightSeq = 0;
            int inflightSub = 0, wantCreate = 0;
        };

        // in-match private rules (op 0xF8 sub 9 `pm=1 ...`, `pv_*`)
        struct PrivateRules {
            int on = 0;
            int r[core::kRuleN]{};
            char mid[16]{};
            uint64_t pollAt = 0;
            int asked = 0;
        };

        Runtime g;
        PrivateRules g_pv;

        bool PvLive() { return g_pv.on && engine::lobby::Substate() == engine::lobby::kSubstateInMatch; }

    } // namespace

    bool Off()
    {
#ifdef T2R_RELEASE
        return true;                                     // public release locks private matches
#endif
        return engine::flag::Present("t2r-no-private.txt");
    }

    bool Have() { return g.have != 0; }
    const core::State& State() { return g.s; }

    void Open(const char* /*why*/) { if (!Off()) MENU2::PUSH_PAGE(MenuStack::hudMenuStack, kLobbyPage); }

    void Reset() { g = Runtime{}; g_pv = PrivateRules{}; }

    // one request at a time; daemon op 0xF8 [token][ver1][sub][arg] -> 0xF9.
    bool Ask(int sub, const char* arg)
    {
        if (Off()) return false;

        sockaddr_in addr{};
        if (!net::daemon::Addr(&addr) || !net::account::HaveToken()) return false;
        const char* token = net::account::Token();
        if (!token || std::strlen(token) != kTokenLen) return false;

        uint8_t req[kTokenLen + 3 + kMaxArg + 1];
        std::memcpy(req, token, kTokenLen);
        req[kTokenLen] = core::kVer;
        req[kTokenLen + 1] = static_cast<uint8_t>(sub);

        size_t argLen = arg ? std::strlen(arg) : 0;
        if (argLen > kMaxArg) argLen = kMaxArg;
        if (argLen) std::memcpy(req + kTokenLen + 2, arg, argLen);
        const int reqLen = static_cast<int>(kTokenLen + 2 + argLen);

        uint8_t frame[3 + kTokenLen + 3 + kMaxArg + 1];
        const int n = reqLen + 1;                        // + op
        frame[0] = static_cast<uint8_t>(n);
        frame[1] = static_cast<uint8_t>(n >> 8);
        frame[2] = core::kOp;
        std::memcpy(frame + 3, req, reqLen);

        char reply[1400];
        const int got = net::daemon::Rpc(addr, frame, n + 2, reply, sizeof reply - 1,
                                         2000, 2500, 2500, nullptr);

        const int len = got >= 3
            ? (static_cast<uint8_t>(reply[0]) | (static_cast<uint8_t>(reply[1]) << 8)) : 0;
        if (len >= 1 && got >= len + 2
            && static_cast<uint8_t>(reply[2]) == core::kRep && len - 1 < static_cast<int>(sizeof reply)) {
            char text[1400];
            std::memcpy(text, reply + 3, static_cast<size_t>(len - 1));
            text[len - 1] = 0;
            core::State s;
            if (core::ParseState(text, s)) { g.s = s; g.have = 1; }
            net::daemon::MarkAlive();
        }

        g.inflightSub = sub;
        g.inflightSeq = ++g.seq;
        if (sub != core::kState && sub != core::kRulesSub) g.setSeq = g.inflightSeq;
        return true;
    }

    void Queue(int sub, const char* arg)
    {
        if (!arg) arg = "";

        // ordered writes; a write to the same key replaces the waiting one
        int at = g.qn;
        for (int i = 0; i < g.qn; ++i)
            if (g.qSub[i] == sub && (sub == core::kSet || sub == core::kTeam)) { at = i; break; }

        if (at >= 8) { at = 7; g.qn = 7; }              // drop oldest
        g.qSub[at] = sub;
        std::snprintf(g.qArg[at], sizeof g.qArg[at], "%s", arg);
        if (at == g.qn) ++g.qn;
        g.pollAt = 0;
    }

    void Create() { Queue(core::kCreate, ""); }
    void Join(const char* code) { Queue(core::kJoin, code ? code : ""); }
    void Leave() { Queue(core::kLeave, ""); }
    void Set(const char* keyEqInt) { Queue(core::kSet, keyEqInt ? keyEqInt : ""); }
    void Kick(int member) { char b[16]; std::snprintf(b, sizeof b, "%d", member); Queue(core::kKick, b); }
    void Start() { Queue(core::kStart, ""); }
    void Cancel() { Queue(core::kCancel, ""); }

    void Team(int member, int team)
    {
        char b[32];
        std::snprintf(b, sizeof b, "%d=%d", member, team);
        Queue(core::kTeam, b);
    }

    void Tick(uint64_t now)
    {
        if (Off()) return;

        // drain queued writes, in order
        if (g.qn > 0) {
            const int sub = g.qSub[0];
            char arg[kMaxArg + 1];
            std::snprintf(arg, sizeof arg, "%s", g.qArg[0]);
            for (int i = 1; i < g.qn; ++i) {
                g.qSub[i - 1] = g.qSub[i];
                std::memcpy(g.qArg[i - 1], g.qArg[i], sizeof g.qArg[0]);
            }
            --g.qn;
            Ask(sub, arg);
        }

        // state poll
        if (now >= g.pollAt && Ask(core::kState, "")) g.pollAt = now + 500;

        // launch: owner's START -> a new `go` pushes the search page for every member
        if (g.s.in && g.s.st == 1 && g.s.go > g.goSeen) {
            ++g.goSeen;
            ++g.launches;
            MENU2::PUSH_PAGE(MenuStack::hudMenuStack, kSearchPage);
        }

        // in-match rules (op 0xF8 sub 9), once
        if (engine::lobby::Substate() == engine::lobby::kSubstateInMatch && !g_pv.asked) {
            Ask(core::kRulesSub, "");
            g_pv.asked = 1;
        }
    }

    // ---- `pv_*` in-match rules ----------------------------------------------

    bool PrivateMatch() { return PvLive(); }

    int PvRule(int i)
    {
        if (i < 0 || i >= core::kRuleN) return 0;
        return PvLive() ? g_pv.r[i] : core::kRules[i].def;
    }

    int PvParts(int amount, int /*slot*/, bool own)
    {
        if (own || amount <= 0 || !PvLive()) return amount;
        const int pct = g_pv.r[core::kParts];
        if (pct == 100 || pct <= 0 || pct > 1000) return amount;
        const int a = (amount * pct + 50) / 100;
        return a > 0 ? a : 1;
    }

    bool PvInvuln() { return PvRule(core::kInv) == 1; }
    bool PvDownedOff() { return PvRule(core::kDown) == 0; }
    bool PvRadarOff() { return PvRule(core::kRadar) == 0; }

    int PvRespSecs()
    {
        const int s = PvRule(core::kResp);
        return s > 0 && s <= 60 ? s : 0;
    }

    void NotePrivateRules(bool on, const int r[core::kRuleN], const char* mid)
    {
        g_pv.on = on;
        if (r) std::memcpy(g_pv.r, r, sizeof g_pv.r);
        if (mid) std::snprintf(g_pv.mid, sizeof g_pv.mid, "%s", mid);
    }

    // `pv_solo_keep`: no-peer 30 s leave switched off for private match; match
    // clock runs from here when alone. Native match-clock seam (no raw VA).
    void SoloKeep(uint64_t /*now*/) { /* engine::lobby match-start clock write */ }

} // namespace net::ui::privlobby
