#pragma once

// Pure core of tools/ext/clanend.c: the op 0xB6 section-7 roll call, the entry
// gate / phases, the continued-but-never-skipped pacing, the rank/stat timings
// and the stats wording. No engine calls, no Windows:
// mod/tests/clanend_core_test.cpp builds this standalone. The native owner
// (clanend.cpp) supplies widgets, PCM, menu edges and the clock.
//
// The ext's ce_tick return contract is kept by TickReturn(): 1 = START A NEW
// CLAN, 2 = back / close, 0 = keep going. kJournal is the separate "READ THE
// JOURNAL" edge (the ext pushes to1/clan13 without returning a value).

#include <cctype>
#include <cstddef>
#include <cstdint>
#include <cstdio>
#include <cstdlib>
#include <cstring>
#include <string>

namespace net::clan::end::core {

    constexpr int kSection = 7;   // op 0xB6 section: the roll call (5 = raid stats, 6 = journal)
    constexpr int kRoll = 7;
    constexpr int kEndScreen = 10; // choose-core's reserved side-page stage
    constexpr int kClanSurvivedDay = 84;
    constexpr float kRollWait = 1.9f;
    constexpr float kRollFillAt = 2.6f;
    constexpr int kRollAsks = 4;
    constexpr std::uint64_t kRollAskGapMs = 600;
    constexpr std::uint64_t kHoldCapMs = 9000;
    constexpr float kWinRankAt = 2.4f, kLostRankAt = 2.8f;

    // ext CE.ph (0 = page gone / back from the journal is handled by the owner).
    enum Phase { kNone = 0, kArt = 1, kWait, kGo, kRank, kDone };
    enum Decision { kNoneDecision = 0, kContinue, kNewClan, kBack, kJournal };

    // The 0xE1 clan state fields the page needs (ext clan_t).
    struct Clan {
        int ok = 0, fac = 0, st = 0, day = 0;
        int rw = 0, rl = 0, mx = 0, h = 0, hu = 0, s = 0;
    };

    inline int Alive(const Clan& c) { return c.h + c.hu + c.s; }

    // ext ce_enter(): back from the journal is only "already finished" when the
    // outcome / ranks still match; any other run replays from the art.
    inline int PageKey(const Clan& c)
    {
        const int rw = c.rw < 0 ? 0 : c.rw > 0xfff ? 0xfff : c.rw;
        const int rl = c.rl < 0 ? 0 : c.rl > 0xfff ? 0xfff : c.rl;
        return (c.st << 24) | (rw << 12) | rl;
    }

    // side_tick: on entering the side page with a finished clan, take the stage
    // over from the old end card when the flag is absent and the end group exists.
    inline bool TakeOver(const Clan& c, bool sideUp, int sideStage, bool disabled, bool endWidgets)
    {
        return sideUp && sideStage != kEndScreen && c.ok != 0
            && (c.st == 2 || c.st == 3) && !disabled && endWidgets;
    }

    inline bool SceneIsWin(int st) { return st == 3; }
    inline int SceneIndex(bool win, bool seraphite) { return (win ? 0 : 2) + (seraphite ? 1 : 0); }

    inline void ArtPath(int scene, int layer, char* out, std::size_t n)
    {
        static const char* const kScene[4] = { "wlf", "ser", "lost-wlf", "lost-ser" };
        const int s = scene >= 0 && scene < 4 ? scene : 0;
        std::snprintf(out, n, "streaming/t2r/clanend/ce-%s-L%d.png", kScene[s], layer);
    }

    // ext ce_ingest(): tab-separated "E kind n more remembered won played" and
    // "R name pid" lines; the daemon may split them across updates, so the last
    // complete snapshot wins. Unknown / short lines are skipped.
    struct Roll {
        char kind = 0;
        int declared = 0, count = 0, more = 0, remembered = 0;
        int raidsWon = 0, raids = 0;
        char name[kRoll][28]{};
        char pid[kRoll][24]{};
    };

    inline Roll ParseRoll(const char* text)
    {
        Roll r;
        if (!text) return r;
        std::string src(text);
        std::size_t pos = 0;
        while (pos < src.size()) {
            const std::size_t end = src.find('\n', pos);
            const std::size_t stop = end == std::string::npos ? src.size() : end;
            std::string parts[8];
            int nf = 0;
            std::size_t at = pos;
            while (nf < 8) {
                const std::size_t tab = src.find('\t', at);
                const std::size_t last = (tab == std::string::npos || tab > stop) ? stop : tab;
                parts[nf++] = src.substr(at, last > at ? last - at : 0);
                if (tab == std::string::npos || tab >= stop) break;
                at = tab + 1;
            }
            if (parts[0] == "E" && nf >= 7) {
                r.kind = parts[1][0] ? parts[1][0] : 0;
                r.declared = std::atoi(parts[2].c_str());
                r.more = std::atoi(parts[3].c_str());
                r.remembered = std::atoi(parts[4].c_str());
                r.raidsWon = std::atoi(parts[5].c_str());
                r.raids = std::atoi(parts[6].c_str());
            } else if (parts[0] == "R" && nf >= 3 && r.count < kRoll) {
                const std::size_t i = static_cast<std::size_t>(r.count++);
                std::snprintf(r.name[i], sizeof r.name[i], "%.27s", parts[1].c_str());
                std::snprintf(r.pid[i], sizeof r.pid[i], "%.23s", parts[2].c_str());
            }
            if (end == std::string::npos) break;
            pos = end + 1;
        }
        return r;
    }

    // t2r-ce-test.txt demo faces (eight is enough for the seven slots). The
    // lost demo strikes the last face by swapping its expression for "dead".
    inline void FoldDemo(Roll& r, bool win)
    {
        static const char* const kName[kRoll] = { "LILA", "RUDY", "SOFIA", "ABEL", "GUS", "LEAH", "LUIS" };
        static const char* const kPid[kRoll] = {
            "W/f/204/happy", "W/m/118/happy", "W/f/123/happy", "W/m/117/happy",
            "W/m/101/happy", "W/f/128/happy", "W/m/104/neutral"
        };
        r = Roll{};
        r.kind = 1; r.declared = kRoll; r.count = kRoll;
        r.more = 16; r.remembered = 38; r.raidsWon = 31; r.raids = 49;
        for (int i = 0; i < kRoll; ++i) {
            std::snprintf(r.name[i], sizeof r.name[i], "%s", kName[i]);
            std::snprintf(r.pid[i], sizeof r.pid[i], "%s", kPid[i]);
            if (!win) {
                char* slash = std::strrchr(r.pid[i], '/');
                if (slash) std::snprintf(slash + 1, sizeof r.pid[i] - static_cast<std::size_t>(slash + 1 - r.pid[i]), "%s", "dead");
            }
        }
    }

    // c13p-<look>_<expression>.png; a malformed pid is shown as a silhouette.
    inline bool PortraitPath(const char* pid, char* out, std::size_t n)
    {
        if (!pid || !n) return false;
        char a[16] = {}, s[16] = {}, m[16] = {}, e[20] = {};
        int consumed = 0;
        const int got = std::sscanf(pid, "%15[^/]/%15[^/]/%15[^/]/%19s%n", a, s, m, e, &consumed);
        if (got != 4 || pid[consumed]) return false;
        std::snprintf(out, n, "streaming/t2r/icons/c13p-%s_%s.png", m, e);
        return true;
    }

    // ---- pacing (all seconds are relative to the phase clock) ---------------
    inline float Ease(float u) { u = u < 0.0f ? 0.0f : u > 1.0f ? 1.0f : u; return u * u * (3.0f - 2.0f * u); }
    inline float Ramp(float t, float a, float b) { return Ease((t - a) / (b - a)); }

    // ce_roll_end(): the faces, their chalk strikes and the subline settle.
    inline float RollEnd(float wait, bool rollOk, int rollN, bool win)
    {
        if (!rollOk) return wait + 0.6f;
        if (win) return wait + 0.6f + 0.16f * static_cast<float>(rollN - 1) + 0.3f;
        return wait + 0.85f + 0.16f * 6.0f + 0.2f * static_cast<float>(rollN - 1)
             + 0.2f + 0.3f;
    }

    inline bool TitleReady(float t, float rollEndSecs) { return t >= rollEndSecs + 0.2f; }

    // The clock waits at 1.9 s for the daemon's faces, but never past 2.6 s.
    inline float RollClock(float wait, float t, bool rollOk)
    {
        return !rollOk && t < kRollFillAt && t > wait ? t : wait;
    }
    inline bool RollAskDue(float t, bool test, bool rollOk, bool replySeen,
                           int asks, std::uint64_t now, std::uint64_t lastAsk)
    {
        return !test && !rollOk && !replySeen && t < kRollFillAt && asks < kRollAsks
            && now - lastAsk > kRollAskGapMs;
    }
    inline bool RollFillDue(float t, bool rollOk, bool filled)
    {
        return !rollOk && !filled && t >= kRollFillAt;
    }

    inline void RollSubtitle(char* out, std::size_t n, bool win, int faces,
                             int more, int remembered, int alive)
    {
        if (faces == 0) {
            if (win) std::snprintf(out, n, "%d WALKED OUT", alive);
            else std::snprintf(out, n, "%s", "NONE WALKED OUT");
            return;
        }
        if (win && more > 0)
            std::snprintf(out, n, "+ %d MORE WALKED OUT    -    %d REMEMBERED", more, remembered);
        else if (win)
            std::snprintf(out, n, "%d REMEMBERED", remembered);
        else
            std::snprintf(out, n, "%d REMEMBERED    -    NONE WALKED OUT", remembered);
    }

    inline float RankBeatDelay(bool win) { return win ? kWinRankAt : kLostRankAt; }
    inline bool RankBeatDue(Phase phase, bool begun, bool rankStarted,
                            std::uint64_t now, std::uint64_t pressedAt, bool win)
    {
        if (phase != kGo && phase != kRank) return false;
        if (!begun || rankStarted) return false;
        const std::uint64_t ms = static_cast<std::uint64_t>(RankBeatDelay(win) * 1000.0f);
        return now - pressedAt >= ms;
    }

    // ce_stats_t(): the rank beat's clock when the four stat rows start.
    inline float StatsTime(bool win, int day, float tDone)
    {
        if (win) return 1.1f + tDone + 0.3f + 1.1f;
        int fw = day / 7;
        if (fw > 11) fw = 11;
        return 0.25f + fw * 0.2f + 0.5f + 0.15f + 0.35f + 0.25f + 1.15f;
    }
    inline bool StatsUp(float rankTime, float statsTimeSecs)
    {
        return rankTime >= statsTimeSecs + 0.5f;
    }

    struct StatRow { char value[48]{}; char label[40]{}; };

    inline void FillStats(StatRow rows[4], bool win, bool test, const Clan& c,
                          const Roll& roll, float rankTime, float statsTimeSecs)
    {
        const bool have = test || roll.kind != 0;
        const int rem = test ? 38 : roll.remembered;
        const int won = test ? 31 : roll.raidsWon;
        const int played = test ? 49 : roll.raids;
        for (int i = 0; i < 4; ++i) { rows[i] = StatRow{}; }
        if (win) {
            std::snprintf(rows[0].value, sizeof rows[0].value, "%d", Alive(c));
            std::snprintf(rows[0].label, sizeof rows[0].label, "%s", "SURVIVORS WALKED OUT");
            std::snprintf(rows[1].value, sizeof rows[1].value, "%d", c.mx);
            std::snprintf(rows[1].label, sizeof rows[1].label, "%s", "MOST AT ONCE");
            if (have) {
                std::snprintf(rows[2].value, sizeof rows[2].value, "%d", rem);
                std::snprintf(rows[2].label, sizeof rows[2].label, "%s", "LOST ON THE WAY");
                std::snprintf(rows[3].value, sizeof rows[3].value, "%d / %d", won, played);
                std::snprintf(rows[3].label, sizeof rows[3].label, "%s", "RAIDS WON");
            } else {
                std::snprintf(rows[2].value, sizeof rows[2].value, "%d", c.rw);
                std::snprintf(rows[2].label, sizeof rows[2].label, "%s", "CLANS SURVIVED");
                std::snprintf(rows[3].value, sizeof rows[3].value, "%d", c.rl);
                std::snprintf(rows[3].label, sizeof rows[3].label, "%s", "CLANS LOST");
            }
        } else {
            std::snprintf(rows[0].value, sizeof rows[0].value, "%d", c.day);
            std::snprintf(rows[0].label, sizeof rows[0].label, "%s", "DAYS SURVIVED");
            std::snprintf(rows[1].value, sizeof rows[1].value, "%d", c.mx);
            std::snprintf(rows[1].label, sizeof rows[1].label, "%s", "MOST SURVIVORS");
            std::snprintf(rows[2].value, sizeof rows[2].value, "%d", c.rw);
            std::snprintf(rows[2].label, sizeof rows[2].label, "%s", "CLANS SURVIVED");
            const int tick = rankTime >= statsTimeSecs + 0.75f;
            const int lost = tick ? c.rl : (c.rl > 0 ? c.rl - 1 : 0);
            std::snprintf(rows[3].value, sizeof rows[3].value,
                          "<font color=%c#e04848%c>%d</font>", 34, 34, lost);
            std::snprintf(rows[3].label, sizeof rows[3].label, "%s", "CLANS LOST");
        }
    }

    // A press during art / GO / rank does nothing; only CONTINUE and the two
    // stats prompts act, and BACK is inert until the stats are up.
    inline Decision DecideInput(Phase phase, bool select, bool activate, bool back)
    {
        if (phase == kWait) return select ? kContinue : kNoneDecision;
        if (phase == kDone) {
            if (select) return kNewClan;
            if (activate) return kJournal;
            if (back) return kBack;
        }
        return kNoneDecision;
    }

    inline int TickReturn(Decision d)
    {
        return d == kNewClan ? 1 : d == kBack ? 2 : 0;
    }

    // The first page after launch holds black while the entry / loading cover
    // fades, with a hard cap so a stuck hand-off cannot freeze the page.
    inline bool HoldClock(bool hold, bool handoff, std::uint64_t now, std::uint64_t holdAt)
    {
        return hold && handoff && now - holdAt < kHoldCapMs;
    }

    inline Phase AfterContinue(Phase phase) { return phase == kWait ? kGo : phase; }
    inline Phase AfterRankBeat(Phase phase, bool due) { return due ? kRank : phase; }
    inline Phase AfterStats(Phase phase, bool up) { return up ? kDone : phase; }

} // namespace net::clan::end::core
