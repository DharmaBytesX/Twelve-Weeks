#include "overtime.hpp"

#include "overtime-core.hpp"

#include "log.hpp"
#include "engine/exe_side.hpp"
#include "engine/flag.hpp"
#include "engine/lobby.hpp"
#include "engine/script.hpp"        // DC::Call<"match-end">
#include "net/interrogation/interrogation.hpp"
#include "net/match/match.hpp"
#include "net/match/net-player.hpp"
#include "net/online/net-session.hpp"
#include "net/ui/notify.hpp"

#include <windows.h>

#include <cstdio>
#include <cstring>

namespace net::match::overtime {

    namespace {

        struct Runtime {
            int state = core::kNone;        // none / holding / released
            uint64_t t0 = 0;
            uint64_t lastLog = 0;
            uint64_t emptySince = 0;

            int al0 = 0, en0 = 0;           // lives at start
            int saidNo = 0;

            bool had[2] = { false, false }; // team had players at start
            int emptyTeam = 0;
            int endedEmpty = 0;

            bool hud = false;               // OVERTIME on match timer / pause menu
            int left = -1;                  // seconds left, -1 no cap, 0 released
        };

        Runtime g;

        bool Off() { return engine::flag::Present("t2r-no-overtime.txt"); }
        bool FixedCap() { return engine::flag::Present("t2r-ot-fixed-cap.txt"); }
        bool KeepEmpty() { return engine::flag::Present("t2r-test-keep-empty-team.txt"); }

        bool IntMode() { return net::interrogation::Active(); }   // no overtime in Interrogation
        bool InMatch() { return engine::lobby::Substate() == engine::lobby::kSubstateInMatch; }
        bool IsHost() { return net::session::IsHost(); }          // overtime decision is host's
        uint64_t Now() { return ::GetTickCount64(); }

        // DEV `t2r-dev-match-minutes.txt`: N -> match clock N minutes, once per match.
        int DevMinutes()
        {
            FILE* f = engine::exe_side::Open("t2r-dev-match-minutes.txt", "r");
            if (!f) return 0;
            int v = 0;
            if (std::fscanf(f, "%d", &v) != 1) v = 0;
            std::fclose(f);
            return v > 0 && v <= 600 ? v : 0;
        }

        // players in match per team (downed still counts; left players don't)
        void TeamCounts(int n[2])
        {
            n[0] = n[1] = 0;
            const int self = net::session::MySlot();

            for (int i = 0; i < kMaxNetPlayers; ++i) {
                const NetPlayer& p = NetPlayers::BySlot(i);
                if (!p.active) continue;
                if (i == self || NetPlayers::SlotIsFriendly(i)) n[p.team & 1]++;
            }
        }

        void Release(float duration, float rem, bool run)
        {
            g.state = core::kReleased;
            if (g.left >= 0) g.left = 0;
            if (run && rem > core::kOtReleaseRemaining) {
                engine::lobby::SetClock(duration, core::kOtReleaseRemaining, nullptr, nullptr);
            }
        }

    } // namespace

    bool Active() { return g.state == core::kHolding; }
    int Left() { return g.left; }
    bool Hud() { return g.hud; }
    int State() { return g.state; }

    void Reset() { g = Runtime{}; }

    void Tick(uint64_t now)
    {
        float duration = 0.0f, remaining = 0.0f;
        bool run = false, expired = false;
        if (!engine::lobby::ClockState(duration, remaining, run, expired)) { if (g.state) Reset(); return; }
        if (!InMatch() || expired) { if (g.state) Reset(); return; }

        // ---- dev match length --------------------------------------------
        static float devDone = 0.0f;
        const int devMin = DevMinutes();
        if (devMin && run && duration > 0.0f && g.state == core::kNone && devDone != duration) {
            const float want = devMin * 60.0f;
            if (duration < want) {
                const float add = want - duration;
                engine::lobby::SetClock(duration + add, remaining + add, nullptr, nullptr);
                duration += add;
                remaining += add;
            }
            devDone = duration;
        }

        // ---- sudden death -------------------------------------------------
        const int ourLives = net::match::Get().BlueLives();
        const int enemyLives = net::match::Get().RedLives();
        const bool sd = core::SuddenDeath(ourLives, enemyLives);

        // ---- start --------------------------------------------------------
        if (g.state == core::kNone) {
            if (!core::ShouldStart(run, duration, remaining, sd, IntMode(), Off())) return;

            g.state = core::kHolding;
            g.t0 = g.lastLog = now;
            g.al0 = ourLives; g.en0 = enemyLives;
            g.hud = true;
            g.left = FixedCap() ? core::kOtMaxS : -1;

            // hold the clock at kOtFloor; keep elapsed unchanged
            if (run && remaining < core::kOtFloor) {
                const float d = core::kOtFloor - remaining;
                engine::lobby::SetClock(duration + d, remaining + d, nullptr, nullptr);
                duration += d; remaining += d;
            }

            int counts[2];
            TeamCounts(counts);
            g.had[0] = counts[0] > 0;
            g.had[1] = counts[1] > 0;
            return;
        }

        // ---- released -----------------------------------------------------
        if (g.state != core::kHolding) { if (g.left > 0) g.left = 0; return; }

        // release conditions: cap / lives back / opt-out
        const char* why = nullptr;
        if (FixedCap() && now - g.t0 >= static_cast<uint64_t>(core::kOtMaxS) * 1000ULL)
            why = "t2r-ot-fixed-cap.txt: 60 s cap reached";
        else if (!sd)
            why = "both teams have lives again (no team can be eliminated)";
        else if (Off())
            why = "t2r-no-overtime.txt";

        if (why) { Release(duration, remaining, run); return; }

        // keep holding the clock
        if (run && remaining < core::kOtFloor)
            engine::lobby::SetClock(duration, core::kOtFloor, nullptr, nullptr);

        if (FixedCap()) {
            const uint64_t e = now - g.t0;
            g.left = e >= static_cast<uint64_t>(core::kOtMaxS) * 1000ULL
                ? 0 : static_cast<int>((static_cast<uint64_t>(core::kOtMaxS) * 1000ULL - e + 999) / 1000);
        } else {
            g.left = -1;
        }

        // ---- a team left entirely -----------------------------------------
        int counts[2];
        TeamCounts(counts);
        const int emptyTeam = (g.had[0] && g.had[1] && !KeepEmpty())
            ? (counts[0] == 0 && counts[1] > 0 ? 0
             : counts[1] == 0 && counts[0] > 0 ? 1 : -1)
            : -1;

        if (emptyTeam < 0) {
            g.emptySince = 0;
        } else if (!g.emptySince || g.emptyTeam != emptyTeam) {
            g.emptySince = now;
            g.emptyTeam = emptyTeam;
        } else if (!g.endedEmpty && now - g.emptySince >= core::kOtEmptyMs) {
            g.endedEmpty = 1;
            net::notify::Push(net::notify::NTF_REVIVE, "The other team left the match", 5.0f);
            DC::Call<"match-end">(emptyTeam ^ 1);   // eliminated team loses; other wins
            return;
        }
    }

} // namespace net::match::overtime
