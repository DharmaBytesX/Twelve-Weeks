#include "mission.hpp"

#include "net/match/match-liveness.hpp"
#include "net/online/clan-state.hpp"
#include "log.hpp"

#include <windows.h>

#include <cstring>

namespace net::clan::mission {

    namespace {

        struct Runtime {
            int  count[kMisN]{};       // ext g_mis_cnt: this match's mission counters
            int  healTicks = 0;        // ext g_mis_heal_ticks
            Meta meta{};               // last 0xE9 snapshot
            bool haveMeta = false;
            int  metaRx = 0;           // ext g_meta_rx: replies received

            bool     pickSent = false; // ext g_ms_sent_day >= 0
            int      pickDay = -1;
            int      pickRx = 0;       // g_meta_rx at send
            uint64_t pickAt = 0;

            bool wasLive = false;
        };

        Runtime g;

    } // namespace

    void Reset()
    {
        g = Runtime{};
    }

    void ResetMatch()
    {
        std::memset(g.count, 0, sizeof g.count);
        g.healTicks = 0;
    }

    void Tick(uint64_t now)
    {
        (void)now;
        const bool live = net::match::liveness::Live();
        if (live && !g.wasLive)
            ResetMatch();
        g.wasLive = live;
    }

    int MatchCount(int id)
    {
        return id > 0 && id < kMisN ? g.count[id] : 0;
    }

    int RunningMissionCount()
    {
        const int id = g.meta.mi;
        const int match = id > 0 && id < kMisN ? g.count[id] : 0;
        // build-202 R-3UQE: only while that match runs.
        return net::clan::mission::LiveCount(g.meta.mp, net::match::liveness::Live(), match);
    }

    void NoteAward(const char* label)
    {
        if (!label) return;
        bool healNow = false;
        if (net::clan::mission::SameLabel(label, "Heal Teammate"))
            healNow = ((++g.healTicks & 1) == 0);
        net::clan::mission::AddBook(g.count, kMisN, net::clan::mission::BookAward(label, healNow));
    }

    void NoteMeta(const Meta& meta)
    {
        g.meta = meta;
        g.haveMeta = true;
        ++g.metaRx;
    }

    void NotePickSent(int day, uint64_t now)
    {
        g.pickSent = true;
        g.pickDay = day;
        g.pickRx = g.metaRx;
        g.pickAt = now;
    }

    bool PickUnconfirmed(int day)
    {
        if (!g.pickSent || g.pickDay != day)
            return false;
        const bool answered = g.metaRx != g.pickRx;
        const uint64_t now = GetTickCount64();
        if (answered || (now >= g.pickAt && now - g.pickAt > net::clan::mission::kPickWaitMs)) {
            TO1_LOG("missions: the pick of day %d is %s\n", day,
                    answered ? "answered" : "still unanswered after 5 min - the picker may come back");
            g.pickSent = false;
            g.pickDay = -1;
            return false;
        }
        return true;
    }

    bool PickDue()
    {
        if (!net::clan::HaveState())
            return false;
        const net::clan::State& c = net::clan::Get();
        return net::clan::mission::PickDue(c.ok != 0, c.st, c.fac != 0, g.meta, c.day,
                             PickUnconfirmed(c.day));
    }

    bool PickLocked(int rows, bool chosen)
    {
        return net::clan::mission::PickLocked(PickDue(), rows, chosen);
    }

    bool HaveMeta() { return g.haveMeta; }
    const Meta& MetaState() { return g.meta; }
    int MetaReplies() { return g.metaRx; }

} // namespace net::clan::mission
