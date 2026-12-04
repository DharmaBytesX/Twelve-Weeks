#pragma once

// Build-202 clan13 mission rules (tools/ext/clan13.c: cl13_fill_ms R-3UQE,
// cl13_pick_due / cl13_pick_locked R-5S9F, ms_pick_unconfirmed) and the
// award -> daily-mission tally of tools/ext/t2r-ext.c mis_book(). Pure C++17:
// mod/tests/mission_core_test.cpp builds it standalone. The runtime owner is
// mission.cpp (per-match counters, the 0xE9 meta snapshot and the pick timer).
//
// The mission table / event calendar are the existing pure mfnr core
// (mfnr-core.hpp), not a second copy: this header only adds the build-202
// gating the native CLAN page data producer needs.

#include "../ui/mfnr-core.hpp"

#include <cstdint>

namespace net::clan::mission {

    using Meta = net::ui::mfnr::core::Meta;

    inline constexpr int kMisN = net::ui::mfnr::core::kMisN;
    // ms_pick_unconfirmed: a lost pick reply is given up after 5 min.
    inline constexpr std::uint64_t kPickWaitMs = 300000;

    inline bool SameLabel(const char* a, const char* b) noexcept
    {
        if (!a || !b) return false;
        while (*a && *b) {
            unsigned char ca = static_cast<unsigned char>(*a++);
            unsigned char cb = static_cast<unsigned char>(*b++);
            if (ca >= 'A' && ca <= 'Z') ca = static_cast<unsigned char>(ca - 'A' + 'a');
            if (cb >= 'A' && cb <= 'Z') cb = static_cast<unsigned char>(cb - 'A' + 'a');
            if (ca != cb) return false;
        }
        return *a == 0 && *b == 0;
    }

    // cl13_ms_rows uses a cap of C13_MS_ROWS (8); the caller passes `max`.
    inline constexpr int kMissionPickRows = 8;

    // MIS_IS_EXEC: the weapon-execution missions (ids 7 and 40..52) the server
    // offers through meta p1..p3 in addition to the six daily missions.
    [[nodiscard]] inline bool MissionIsExec(int id) noexcept
    {
        return id >= 7 && id < net::ui::mfnr::core::kMisN;
    }

    // mis_boost: one-use boosters of tier 0..2 after `rep` completions
    // (clan.py BOOSTER_ROWS). Clamped to the R[10] table.
    [[nodiscard]] inline int MissionBoost(int rep, int tier) noexcept
    {
        static constexpr int kRows[10] = {1, 1, 2, 2, 3, 3, 3, 3, 3, 3};
        int i = (rep < 0 ? 0 : rep) + tier;
        if (i > 9) i = 9;
        return kRows[i];
    }

    // mis_growth: members a growth event brings at tier 0..2 (= clan.py GROWTH,
    // ceil(size x 5/7/10 %) in float32). `size` is the clan population.
    [[nodiscard]] inline int MissionGrowth(int size, int tier) noexcept
    {
        static constexpr float kPct[3] = {0.05f, 0.07f, 0.10f};
        if (tier < 0) tier = 0;
        if (tier > 2) tier = 2;
        const float v = static_cast<float>(size) * kPct[tier];
        const int n = static_cast<int>(v);
        return static_cast<float>(n) < v ? n + 1 : n;
    }

    // cl13_ms_rows: the pick list. Active only while a pick is due / a choice
    // is in flight. Six daily live missions with `mr[id] < 5`, falling back to
    // all six live when every one is greyed out, plus up to three weapon-
    // execution offers from meta p1..p3 (exec + valid + `mr[id] < 5`), capped
    // at `max`. Returns the count written into `out`.
    [[nodiscard]] inline int MissionRows(const Meta& m, bool active,
                                         int* out, int max) noexcept
    {
        if (!out || max < 1) return 0;
        int n = 0;
        if (active) {
            for (int id = 1; id <= 6 && n < max; ++id) {
                if (!net::ui::mfnr::core::MissionValid(id)) continue;
                if (m.mr[id] < 5) out[n++] = id;
            }
            if (n == 0) {
                for (int id = 1; id <= 6 && n < max; ++id) {
                    if (net::ui::mfnr::core::MissionValid(id)) out[n++] = id;
                }
            }
            for (int k = 0; k < 3 && n < max; ++k) {
                const int id = m.p[k];
                if (id > 0 && MissionIsExec(id)
                    && net::ui::mfnr::core::MissionValid(id) && m.mr[id] < 5)
                    out[n++] = id;
            }
        }
        return n;
    }

    // cl13_ms_icon: the row / running mission icon. Missing private icons fall
    // back to the damage-marker badge (never a fabricated asset path).
    [[nodiscard]] inline const char* MissionIconPath(int id) noexcept
    {
        switch (id) {
        case 1:  return "streaming/t2r/icons/skill-damage-marker.png";
        case 2:  case 7: return "streaming/t2r/icons/skill-executioner.png";
        case 3:  return "streaming/t2r/icons/skill-reviver.png";
        case 4:  return "streaming/t2r/icons/skill-sharpshooter.png";
        case 5:  return "streaming/t2r/icons/c13-binoculars.png";
        case 6:  return "streaming/t2r/icons/skill-firstaid.png";
        case 8:  return "streaming/t2r/icons/c13-molotov.png";
        case 9:  return "streaming/t2r/icons/c13-pipebomb.png";
        case 10: return "streaming/t2r/icons/skill-crafter.png";
        case 11: return "streaming/t2r/icons/skill-brawler.png";
        case 12: return "streaming/t2r/icons/c13-shiv.png";
        case 13: return "streaming/t2r/icons/skill-hawk.png";
        case 14: case 48: return "hud/weapons/guns/pistol-beretta/beretta.png";
        case 15: case 49: return "hud/weapons/guns/pistol-revolver-taurus/revolver-brl.png";
        case 16: case 52: return "streaming/t2r/icons/shorty.png";
        case 17: case 41: return "hud/weapons/guns/rifle-remington-bolt/remington-bolt.png";
        case 18: case 44: return "streaming/t2r/icons/m14.png";
        case 19: case 47: return "streaming/t2r/icons/burst-rifle.png";
        case 20: case 42: return "hud/weapons/guns/bow-ellie/bow.png";
        case 40: return "hud/weapons/guns/rifle-vepr/vepr-scp.png";
        case 43: return "hud/weapons/guns/rifle-mpx5/mpx5.png";
        case 45: return "streaming/t2r/icons/tac-shotgun.png";
        case 46: return "streaming/t2r/icons/frontier.png";
        case 50: return "hud/weapons/guns/pistol-glock/glock.png";
        case 51: return "streaming/t2r/icons/cz75.png";
        default: return "streaming/t2r/icons/skill-damage-marker.png";
        }
    }

    // cl13_fill_ms (build-202 R-3UQE): after a match the server's mp already
    // holds the match; g_mis_cnt keeps the old value until the next match
    // starts, so the match's own count is added only while it runs.
    inline int LiveCount(int serverCount, bool inMatch, int matchCount) noexcept
    {
        return serverCount + (inMatch ? matchCount : 0);
    }

    // ms_pick_unconfirmed (build-202 R-5S9F): a pick sent for this clan day
    // holds the picker until a meta reply arrives after it; 5 min cap.
    inline bool PickUnconfirmed(bool sent, int sentDay, int day, bool answered,
                                std::uint64_t sentAt, std::uint64_t now) noexcept
    {
        if (!sent || sentDay != day) return false;
        if (answered) return false;
        if (now >= sentAt && now - sentAt > kPickWaitMs) return false;
        return true;
    }

    // cl13_pick_due: alive clan, no running mission, an event in its three
    // matches, and no pick already waiting for its answer.
    inline bool PickDue(bool clanOk, int clanSt, bool faction, const Meta& meta,
                        int day, bool unconfirmed) noexcept
    {
        return clanOk && clanSt == 1 && faction && meta.ok && !meta.mi
            && net::ui::mfnr::core::EventWinStart(day) >= 0 && !unconfirmed;
    }

    // cl13_pick_locked: a due pick with rows and no choice in flight.
    inline bool PickLocked(bool due, int rows, bool chosen) noexcept
    {
        return due && rows > 0 && !chosen;
    }

    // mis_book's result: the daily mission counter and (optionally) the
    // special-execution mission 7 or a CUSTOMIZE challenge id 54..63.
    struct AwardBook {
        int daily = 0;
        int extra = 0;
    };

    // One of our awards -> its mission counters. `healNow` folds Heal Teammate
    // to one count per two 1 s ticks (the caller owns the tick parity).
    inline AwardBook BookAward(const char* label, bool healNow) noexcept
    {
        AwardBook b;
        if (SameLabel(label, "Downed Enemy")) b.daily = 1;
        else if (SameLabel(label, "Execution")) b.daily = 2;
        else if (SameLabel(label, "Special Execution") || SameLabel(label, "Interrogation")) {
            b.daily = 2;
            b.extra = 7;
        } else if (SameLabel(label, "Revive")) b.daily = 3;
        else if (SameLabel(label, "Headshot")) b.daily = 4;
        else if (SameLabel(label, "Marked Enemy")) b.daily = 5;
        else if (SameLabel(label, "Heal Teammate")) b.daily = healNow ? 6 : 0;
        else if (SameLabel(label, "Gift")) b.daily = 10;
        else if (SameLabel(label, "Shiv Kill")) b.daily = 12;

        static const struct { const char* label; int id; } kCza[] = {
            {"Assist", 54}, {"Team Revenge", 55}, {"Streak Stopped", 56},
            {"Retaliation", 57}, {"Rapid Kill", 58}, {"Kill While Hurt", 59},
            {"Last One Standing", 60}, {"Craft", 61},
            {"Interrogation Denied", 62}, {"Marked Target Killed", 63},
        };
        for (const auto& c : kCza)
            if (SameLabel(label, c.label)) {
                b.extra = c.id;
                break;
            }
        return b;
    }

    inline void AddBook(int* counts, int n, const AwardBook& b) noexcept
    {
        if (!counts) return;
        if (b.daily > 0 && b.daily < n) ++counts[b.daily];
        if (b.extra > 0 && b.extra < n && b.extra != b.daily) ++counts[b.extra];
    }

} // namespace net::clan::mission
