#include "lms.hpp"

#include "lms-core.hpp"

#include "engine/flag.hpp"
#include "engine/lobby.hpp"
#include "match.hpp"
#include "net/game/net-replication.hpp"
#include "net/interrogation/interrogation.hpp"
#include "net/match/match-liveness.hpp"
#include "net/online/clan-state.hpp"
#include "net/online/net-session.hpp"
#include "net/ui/notify.hpp"

#include <windows.h>

#include <cstring>

namespace net::match::lms {

    namespace {

        struct Runtime {
            bool armed = false;
            int lives0 = 0;
            int key[4]{}, keySeen[4]{};
            uint64_t keyAt = 0;
            int st = core::kNone;
            uint64_t stT0 = 0;
            int steps = 0;
            bool paid = false;
            bool boxSent = false;
            bool uberBox = false;
            uint64_t hlT0 = 0;
            bool lateDone = false;
            float lateElapsed = -1.0f;
            bool lateFgcDone = false;
            bool chalCounted = false;
            bool tookPart = false;
            bool zoneRelax = false;
        };

        Runtime g;

        bool Off() { return engine::flag::Present("t2r-no-lms.txt"); }
        bool InMatch() { return engine::lobby::Substate() == engine::lobby::kSubstateInMatch; }
        bool IntMode() { return net::interrogation::Active(); }
        int MySlot() { return net::session::MySlot(); }

        void Popup(const char* text)
        {
            net::notify::Push(net::notify::NTF_REVIVE, text, 7.0f);
        }

        void HlStart(uint64_t at) { g.hlT0 = at; }

        void Award(const char* why)
        {
            (void)why;
            if (g.paid) return;
            const int me = MySlot();
            if (me < 0 || me >= kMaxNetPlayers) return;
            g.paid = true;
            if (!g.tookPart && !engine::flag::Present("t2r-idle-pays-old.txt")) return;
            if (engine::flag::Present("t2r-no-survived-bonus.txt")) return;
            const int amount = IntMode() ? core::kAwardPartsInterrogation : core::kAwardPartsSupply;
            net::replication::AwardParts(amount, me, "Last One Standing");
            net::clan::NoteAward("Last One Standing", amount);
        }

        void LateJoinInternal(float el, int diff)
        {
            if (g.lateDone) return;
            g.lateDone = true;
            g.lateElapsed = el;
            const int pts = core::LateParts(el, diff);
            if (pts > 0) {
                const int me = MySlot();
                if (me >= 0 && me < kMaxNetPlayers)
                    net::replication::AwardParts(100 * pts, me, "Late Join Bonus");
            }
        }

    } // namespace

    void Reset()
    {
        g = Runtime{};
        g.lateElapsed = -1.0f;
    }

    void NoteParticipated() { g.tookPart = true; }
    bool TookPart() { return g.tookPart; }

    float HlAlpha() { return core::HlAlpha(g.hlT0, ::GetTickCount64(), InMatch()); }
    int State() { return g.st; }
    bool UberBox() { return g.uberBox; }
    bool TakeUberBox() { if (!g.uberBox) return false; g.uberBox = false; return true; }
    bool LastStandingCounted() { return g.chalCounted; }
    int TeamDiff()
    {
        // lms_team_diff. Interrogation uses g_int; otherwise pools + alive.
        if (IntMode()) {
            net::interrogation::Snapshot sn;
            if (net::interrogation::ReadSnapshot(sn) && sn.ok && sn.on && (sn.team == 0 || sn.team == 1))
                return sn.p[sn.team] - sn.p[sn.team ^ 1];
            return 0;
        }
        int alive[2] = { 0, 0 };
        const int me = MySlot();
        for (int s = 0; s < kMaxNetPlayers; ++s) {
            const NetPlayer& p = NetPlayers::BySlot(s);
            if (!p.active || p.dead || p.dying) continue;
            const bool mine = (s == me) || NetPlayers::SlotIsFriendly(s);
            alive[mine ? 0 : 1]++;
        }
        // pools readable seam (0 when no reinforcement count)
        return core::TeamDiff(0, alive[0], 0, alive[1]);
    }

    void NoteLateFgcUsed() { g.lateFgcDone = true; }
    bool LateFgcDone() { return g.lateFgcDone; }
    int LateApply(int fgc, int late) { return core::LateFgc(fgc, late); }

    int FgcAdjust(int* teamOut, int* lateOut)
    {
        const int diff = TeamDiff();
        const int adj = core::FgcAdjust(diff);
        if (teamOut) *teamOut = adj;
        if (lateOut) *lateOut = 0;
        if (g.lateElapsed >= 0.0f && !g.lateFgcDone) {
            if (lateOut) *lateOut = core::LateAdjust(g.lateElapsed, diff);
        }
        return diff;
    }

    void NoteLateJoin(float elapsedSecs, int diff) { LateJoinInternal(elapsedSecs, diff); }

    void Tick(uint64_t now)
    {
        if (!InMatch()) { Reset(); return; }
        if (IntMode() || Off()) return;

        // alive pools come from net::match (Supply Raid); read once both teams present
        // (caller may feed via reset; we read readable match data)
        int alive[2] = { 0, 0 };
        const int me = MySlot();
        for (int s = 0; s < kMaxNetPlayers; ++s) {
            const NetPlayer& p = NetPlayers::BySlot(s);
            if (!p.active || p.dead || p.dying) continue;
            const bool mine = (s == me) || NetPlayers::SlotIsFriendly(s);
            alive[mine ? 0 : 1]++;
        }

        // pools from engine::lobby (0 when unreadable -> not armed)
        int poolOur = 0, poolEn = 0;   // native `pool` read seam; 0 = no reinforcement count
        const int ourCount = core::Count(poolOur, alive[0]);
        const int enCount = core::Count(poolEn, alive[1]);

        if (!g.armed) {
            if (alive[0] < 1 || alive[1] < 1) return;
            g.armed = true; g.lives0 = poolOur;
            for (int i = 0; i < 4; ++i) g.key[i] = g.keySeen[i] = -99;
        }

        int k[4] = { ourCount, enCount, poolOur, poolEn };
        if (std::memcmp(k, g.keySeen, sizeof k) != 0) { std::memcpy(g.keySeen, k, sizeof k); g.keyAt = now; }
        if (now - g.keyAt >= core::kStableMs && std::memcmp(k, g.key, sizeof k) != 0) {
            std::memcpy(g.key, k, sizeof k);
            const int cT = k[0], cE = k[1];
            int st = core::kNone;
            if (cT > 1 && cE == 1 && poolEn <= 0) st = core::kHunt;
            else if (cT == 1 && cE == 1 && poolOur <= 0 && poolEn <= 0) st = core::k1V1;
            else if (cT == 1 && poolOur <= 0) st = core::kLast;
            else if (poolOur == 8 && g.lives0 > 8) st = core::kLow8;
            else if (poolOur == 0 && (g.lives0 > 0 || engine::flag::Present("t2r-lms-sd-pool0.txt"))) st = core::kSuddenDeath;
            if (cT == 1 && poolOur <= 0 && !g.boxSent) { g.boxSent = true; g.uberBox = true; }
            if (st && st != g.st) { g.st = st; g.stT0 = now; g.steps = 0; }
        }

        if (!g.st) return;
        const uint64_t t = now - g.stT0;
        int* s = &g.steps;
        switch (g.st) {
        case core::kHunt:
            if (!(*s & 1)) { *s |= 1; Popup("Last enemy left, hunt them down!"); }
            break;
        case core::kLow8:
            if (!(*s & 1)) { *s |= 1; Popup("Only 8 Reinforcements Left"); }
            break;
        case core::k1V1:
            if (t >= core::k1V1Ms && !(*s & 1)) { *s |= 1; Popup("One vs One!"); Award("one vs one"); }
            break;
        case core::kLast:
            if (t >= core::kLastMs && !(*s & 1)) {
                *s |= 1; Popup("Last One Standing"); HlStart(now + core::kHighlightMs);
                const int meSlot = MySlot();
                if (meSlot >= 0 && g.tookPart) {
                    g.chalCounted = true;
                    net::clan::NoteAward("Last One Standing", 1);   // challenge id 60
                }
            }
            if (t >= core::kAwardMs && !(*s & 2)) { *s |= 2; Award("last one standing"); }
            break;
        case core::kSuddenDeath:
            if (t >= core::kLastMs && !(*s & 1)) { *s |= 1; Popup("Sudden Death"); HlStart(now + core::kHighlightMs); }
            break;
        default: break;
        }
    }

} // namespace net::match::lms
