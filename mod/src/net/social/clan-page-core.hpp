#pragma once

// Pure core of tools/ext/clan13.h and the data-side helpers of clan13.c: the
// parse of the daemon's op 0xB7 text (tools/clan_ingame.py), the journal's
// story-thread grouping, the box clippers, the tab ask order / section-5
// verification, the NEW-marker sidecar fold, awards and the 2D row windows.
// No engine / Windows calls -- mod/tests/clan_core_test.cpp builds it
// standalone. The runtime asker lives in clan-page-data.*; every NR widget
// write in clan13.c stays ext-owned (the mod has no to1/clan13 page).

#include "clanend-core.hpp"

#include <cstddef>
#include <cstdint>
#include <cstdio>
#include <cstdlib>
#include <cstring>

namespace net::clan::page {

    constexpr int C13_NP = 40;
    constexpr int C13_NJ = 24;
    constexpr int C13_NL = 72;
    constexpr int C13_NS = 5;
    constexpr int C13_NM = 8;
    constexpr int C13_NT = 32;
    constexpr int C13_NU = 4;
    constexpr int C13_NX = 12;
    constexpr int C13_ND = 86;
    constexpr int C13_NG = 48;
    constexpr int C13_NR = 7;          // section 7 = clanend's roll call (op 0xB6)

    // Layout / ask constants of clan13.c (the JT_* values are parity-checked
    // against tools/features/clan13_widgets.py by test_clan13_consts.py).
    constexpr int C13_ST = 4;          // status cards / roster grid columns
    constexpr int C13_OVST = 2;        // overview status cards (one row)
    constexpr int C13_SV_N = 20;       // survivors page size
    constexpr int C13_JD_ROWS = 7;     // journal day rows of a shown week (NJD)
    constexpr float C13_JD_Y0 = 540.0f;
    constexpr float C13_JD_DY = 176.0f;
    constexpr float C13_JD_H = 166.0f;
    constexpr int C13_JP = 5;          // journal reading-pane paragraph slots (NJP)
    constexpr float C13_JT_X = 2400.0f;
    constexpr float C13_JT_W = 1300.0f;
    constexpr float C13_JT_Y0 = 900.0f;
    constexpr float C13_JT_Y1 = 1880.0f;
    constexpr float C13_JT_PT = 33.0f;
    constexpr float C13_JT_LINE = 57.0f;
    constexpr float C13_JT_CAP_H = 44.0f;
    constexpr float C13_JT_GAP = 30.0f;
    constexpr int C13_RDS_ROWS = 4;    // raids rows
    constexpr int C13_NTAB = 5;
    constexpr int C13_GR = 14;         // rows per 2D tab grid
    constexpr int C13_MS_ROWS = 8;     // missions tab rows
    constexpr int C13_NAW = 6;         // match-stat award buckets
    constexpr std::uint64_t C13_REFRESH_MS = 30000;

    // Retry constants of cl13_net_tick. The ordinary 1..4/6 sections back off
    // 2500 ms before their first reply and 5000 ms after it; a match-stats
    // (section 5) ask waits 3000 ms, and a post-match empty reply is re-asked
    // every 2500 ms for at most 25 s / 4 asks without a reply.
    constexpr std::uint64_t kFirstAskMs = 2500;
    constexpr std::uint64_t kHaveAskMs = 5000;
    constexpr std::uint64_t kStatsWaitMs = 3000;
    constexpr std::uint64_t kStatsPostRetryMs = 2500;
    constexpr std::uint64_t kStatsPostWindowMs = 25000;
    constexpr int kStatsMaxTries = 4;
    constexpr std::uint64_t kSbWatchdogMs = 600000;   // ext g_pm.sb_at watchdog

    // ce_ui's roll-call retry: while the art has not reached 2.6 s, at most
    // four asks, 600 ms apart. The request reuses ex[6..7] (the seen day slot).
    constexpr std::uint64_t kRollCallWindowMs = 2600;
    constexpr std::uint64_t kRollCallRetryMs  = 600;
    constexpr int kRollCallMaxAsks = 4;

    enum Tab { T_OV = 0, T_SV = 1, T_RD = 2, T_JR = 3, T_MS = 4 };

    // cl13_net_tick's ORD[C13_NTAB][4]: the focused tab's sections first.
    // Section 5 is NOT here: it is asked only when the stats list is opened.
    constexpr int kAskOrder[C13_NTAB][4] = {
        {4, 3, 1, 2}, {1, 4, 3, 2}, {3, 1, 4, 2}, {6, 2, 1, 3}, {4, 1, 3, 2}
    };
    // The mod's legacy cycle when no tab has been set (all six sections).
    constexpr int kLegacyOrder[6] = { 1, 2, 3, 4, 6, 5 };
    constexpr int kViewRows[C13_NTAB] = { 1, 3, 2, 3, 8 };
    constexpr int kViewCols[C13_NTAB] = { 4, 7, 3, 7, 1 };

    struct Person {
        char name[28], role[28], st, stw[20], expr[14], pid[24], bond[28],
             bondty[20], tag[160], lately[176], icon[14];
    };
    struct Story {
        long id{};
        char cap[64], title[96], body[1720], tone[8], arc[16];
        int step{}, day{}, week{};
        char pid[24], who[28];
        int fresh{}, more{};
    };
    struct Timeline {
        long card{};
        int day{}, fresh{};
        char text[104];
    };
    struct Supply {
        char label[20];
        int stock{}, days{}, need{};
    };
    struct Raid {
        int day{};
        char map[32];
        int win{}, sup{}, need{}, fresh{};
        int got[5]{}, needc[5]{};
    };
    struct Thing {
        int day{}, fresh{};
        char qty[12], name[64], icon[20];
    };
    struct Member {
        char name[28], role[28], state[12], stw[24], pid[24], line[160];
    };
    struct DayEntry {
        int day{}, dow{}, week{};
        long id{};
        char title[80], tone[8], map[36];
        int win{}, sup{}, need{}, h{}, u{}, s{}, dn{}, fresh{};
    };
    struct Paragraph {
        int day{};
        char cap[48], text[760];
    };
    struct Player {
        char name[28];
        int team{}, me{}, kills{}, downs{}, deaths{}, revives{}, execs{},
            heads{}, parts{}, left{}, head{}, rk{}, wk{};
    };

    // The end page's section-7 reply uses the same wire grammar as clanend's
    // worker snapshot; both consumers read this one pure type.
    using RollCall = net::clan::end::core::Roll;

    struct Data {
        int have[8]{};          // sections 1..7 that arrived
        int nd{}, ng{}, jweek{}, jtop{};
        DayEntry d[C13_ND];
        Paragraph g[C13_NG];
        int xday{}, xwin{}, xn{};
        char xmap[32]{};
        Player x[C13_NX];
        RollCall roll{};        // section 7 (op 0xB6) for clanend's roll call
        int ok{}, week{}, dow{}, morale{}, alive{}, worst{}, done{}, won{},
            lost{}, maxsz{};
        char fk{}, label[28]{};
        int np{}, nj{}, nl{}, ns{}, nm{}, nt{}, nu{};
        Person p[C13_NP];
        Story j[C13_NJ];
        Timeline l[C13_NL];
        Supply s[C13_NS];
        Raid m[C13_NM];
        Thing t[C13_NT];
        Member u[C13_NU];
    };

    // cl13_seen_t: the "jid day" line of t2r-clan13-seen.txt (NEW markers).
    struct Seen {
        long jid = 0;
        int  day = 0;
    };

    // cl13_aw_t: one headline award per player in MATCH STATS.
    struct Award {
        int stat = -1;
        int lead = 0;
    };

    // c13grid_t from clan13.c: a tab's rows of item indexes into Data.
    struct Grid {
        int nrow = 0;
        int ncol[C13_GR]{};
        int item[C13_GR][C13_NP]{};
        int key[C13_GR]{};              // week of a raids / journal row
    };

    // The focus / window state of cl13_gwin (kept pure; no widget handles).
    struct GridView {
        int fr[C13_NTAB]{};
        int fc[C13_NTAB]{};
        int roff[C13_NTAB]{};
        int coff[C13_NTAB][C13_GR]{};
        int want[C13_NTAB]{};
    };

    // The section-5 request state of cl13_net_tick (xs_* in C13).
    struct StatsProgress {
        bool got = true;
        bool wait = false;
        int  tries = 0;
        std::uint64_t next = 0;
    };

    enum class StatsAction { None, Ask, GiveUp };

    inline void Cp(char* d, size_t n, const char* s)
    {
        if (!n || !s) return;
        size_t l = std::strlen(s);
        if (l >= n) l = n - 1;
        std::memcpy(d, s, l);
        d[l] = 0;
    }

    // split a line in place at TABs: f[i] = fields (empty ones included)
    inline int Fields(char* line, char** f, int max)
    {
        int n = 0;
        char* p = line;
        while (n < max) {
            f[n++] = p;
            char* t = std::strchr(p, '\t');
            if (!t) break;
            *t = 0;
            p = t + 1;
        }
        return n;
    }

    inline void Nums(const char* s, int* o, int n)
    {
        for (int i = 0; i < n; ++i) {
            char* e = nullptr;
            o[i] = static_cast<int>(std::strtol(s, &e, 10));
            s = *e ? e + 1 : e;
        }
    }

    // Parse one reply (section sec) into d; `text` is modified. -1 = invalid.
    inline int Parse(Data& d, int sec, char* text)
    {
        if (sec < 1 || sec > 6 || !text)
            return -1;
        char* f[24];
        int rows = 0;
        if (!text[0]) {
            d.have[sec] = 1;
            if (sec == 5) { d.xday = 0; d.xn = 0; }
            else if (sec == 6) { d.nd = d.ng = 0; d.jweek = d.jtop = 0; }
            else d.ok = 0;
            return 0;
        }
        if (sec == 1) d.np = 0;
        else if (sec == 2) d.nj = d.nl = 0;
        else if (sec == 4) d.nu = 0;
        else if (sec == 5) d.xn = d.xday = 0;
        else if (sec == 6) { d.nd = d.ng = 0; d.jweek = d.jtop = 0; }
        else d.ns = d.nm = d.nt = 0;

        int got_h = 0;
        for (char* ln = text; ln && *ln;) {
            char* nl = std::strchr(ln, '\n');
            if (nl) *nl = 0;
            const int nf = Fields(ln, f, 24);
            const char k = f[0][0];
            if (k == 'X' && nf >= 5 && sec == 5) {
                d.xday = std::atoi(f[1]);
                Cp(d.xmap, sizeof d.xmap, f[2]);
                d.xwin = f[3][0] == '1' ? 1 : f[3][0] == '0' ? 0 : -1;
                ++rows;
            } else if (k == 'Q' && nf >= 12 && sec == 5 && d.xn < C13_NX) {
                Player& x = d.x[d.xn++];
                x = Player{};
                Cp(x.name, sizeof x.name, f[1]);
                x.team = std::atoi(f[2]);
                x.me = std::atoi(f[3]) != 0;
                x.kills = std::atoi(f[4]);
                x.downs = std::atoi(f[5]);
                x.deaths = std::atoi(f[6]);
                x.revives = std::atoi(f[7]);
                x.execs = std::atoi(f[8]);
                x.heads = std::atoi(f[9]);
                x.parts = std::atoi(f[10]);
                x.left = std::atoi(f[11]) != 0;
                x.head = nf >= 13 ? std::atoi(f[12]) : 0;
                x.rk  = nf >= 15 ? std::atoi(f[13]) : -1;
                x.wk  = nf >= 15 ? std::atoi(f[14]) : 0;
                ++rows;
            } else if (k == 'K' && nf >= 3 && sec == 6) {
                d.jweek = std::atoi(f[1]);
                d.jtop = std::atoi(f[2]);
                ++rows;
            } else if (k == 'D' && nf >= 16 && sec == 6 && d.nd < C13_ND) {
                DayEntry& e = d.d[d.nd++];
                e = DayEntry{};
                e.day = std::atoi(f[1]);
                e.dow = std::atoi(f[2]);
                e.week = std::atoi(f[3]);
                e.id = std::atol(f[4]);
                Cp(e.title, sizeof e.title, f[5]);
                Cp(e.tone, sizeof e.tone, f[6]);
                Cp(e.map, sizeof e.map, f[7]);
                e.win = f[8][0] == '1' ? 1 : f[8][0] == '0' ? 0 : -1;
                e.sup = std::atoi(f[9]);
                e.need = std::atoi(f[10]);
                e.h = std::atoi(f[11]);
                e.u = std::atoi(f[12]);
                e.s = std::atoi(f[13]);
                e.dn = std::atoi(f[14]);
                e.fresh = std::atoi(f[15]) != 0;
                ++rows;
            } else if (k == 'G' && nf >= 4 && sec == 6 && d.ng < C13_NG) {
                Paragraph& g = d.g[d.ng++];
                g = Paragraph{};
                g.day = std::atoi(f[1]);
                Cp(g.cap, sizeof g.cap, f[2]);
                Cp(g.text, sizeof g.text, f[3]);
                ++rows;
            } else if (k == 'H' && nf >= 8) {
                d.done = nf >= 12 ? std::atoi(f[8]) : 0;
                d.won = nf >= 12 ? std::atoi(f[9]) : 0;
                d.lost = nf >= 12 ? std::atoi(f[10]) : 0;
                d.maxsz = nf >= 12 ? std::atoi(f[11]) : 0;
                d.ok = 1;
                d.week = std::atoi(f[1]);
                d.dow = std::atoi(f[2]);
                d.fk = f[3][0];
                d.morale = std::atoi(f[4]);
                Cp(d.label, sizeof d.label, f[5]);
                d.alive = std::atoi(f[6]);
                d.worst = std::atoi(f[7]);
                got_h = 1;
            } else if (k == 'P' && nf >= 12 && sec == 1 && d.np < C13_NP) {
                Person& p = d.p[d.np++];
                p = Person{};
                Cp(p.name, sizeof p.name, f[1]);
                Cp(p.role, sizeof p.role, f[2]);
                p.st = f[3][0];
                Cp(p.stw, sizeof p.stw, f[4]);
                Cp(p.expr, sizeof p.expr, f[5]);
                Cp(p.pid, sizeof p.pid, f[6]);
                Cp(p.bond, sizeof p.bond, f[7]);
                Cp(p.bondty, sizeof p.bondty, f[8]);
                Cp(p.tag, sizeof p.tag, f[9]);
                Cp(p.lately, sizeof p.lately, f[10]);
                Cp(p.icon, sizeof p.icon, f[11]);
                ++rows;
            } else if (k == 'J' && nf >= 13 && sec == 2 && d.nj < C13_NJ) {
                Story& j = d.j[d.nj++];
                j = Story{};
                j.id = std::atol(f[1]);
                Cp(j.cap, sizeof j.cap, f[2]);
                Cp(j.title, sizeof j.title, f[3]);
                Cp(j.body, sizeof j.body, f[4]);
                Cp(j.tone, sizeof j.tone, f[5]);
                Cp(j.arc, sizeof j.arc, f[6]);
                j.step = std::atoi(f[7]);
                j.day = std::atoi(f[8]);
                j.week = std::atoi(f[9]);
                Cp(j.pid, sizeof j.pid, f[10]);
                Cp(j.who, sizeof j.who, f[11]);
                j.fresh = std::atoi(f[12]) != 0;
                j.more = nf >= 14 ? std::atoi(f[13]) : 0;
                ++rows;
            } else if (k == 'L' && nf >= 5 && sec == 2 && d.nl < C13_NL) {
                Timeline& l = d.l[d.nl++];
                l = Timeline{};
                l.card = std::atol(f[1]);
                l.day = std::atoi(f[2]);
                Cp(l.text, sizeof l.text, f[3]);
                l.fresh = std::atoi(f[4]) != 0;
                ++rows;
            } else if (k == 'S' && nf >= 5 && sec == 3 && d.ns < C13_NS) {
                Supply& s = d.s[d.ns++];
                Cp(s.label, sizeof s.label, f[1]);
                s.stock = std::atoi(f[2]);
                s.days = std::atoi(f[3]);
                s.need = std::atoi(f[4]);
                ++rows;
            } else if (k == 'U' && nf >= 7 && sec == 4 && d.nu < C13_NU) {
                Member& u = d.u[d.nu++];
                u = Member{};
                Cp(u.name, sizeof u.name, f[1]);
                Cp(u.role, sizeof u.role, f[2]);
                Cp(u.state, sizeof u.state, f[3]);
                Cp(u.stw, sizeof u.stw, f[4]);
                Cp(u.pid, sizeof u.pid, f[5]);
                Cp(u.line, sizeof u.line, f[6]);
                ++rows;
            } else if (k == 'M' && nf >= 9 && sec == 3 && d.nm < C13_NM) {
                Raid& m = d.m[d.nm++];
                m = Raid{};
                m.day = std::atoi(f[1]);
                Cp(m.map, sizeof m.map, f[2]);
                m.win = f[3][0] == '1' ? 1 : f[3][0] == '0' ? 0 : -1;
                m.sup = std::atoi(f[4]);
                m.need = std::atoi(f[5]);
                m.fresh = std::atoi(f[6]) != 0;
                Nums(f[7], m.got, 5);
                Nums(f[8], m.needc, 5);
                ++rows;
            } else if (k == 'T' && nf >= 6 && sec == 3 && d.nt < C13_NT) {
                Thing& t = d.t[d.nt++];
                t = Thing{};
                t.day = std::atoi(f[1]);
                Cp(t.qty, sizeof t.qty, f[2]);
                Cp(t.name, sizeof t.name, f[3]);
                Cp(t.icon, sizeof t.icon, f[4]);
                t.fresh = std::atoi(f[5]) != 0;
                ++rows;
            }
            ln = nl ? nl + 1 : nullptr;
        }
        if (!got_h)
            return -1;
        d.have[sec] = 1;
        return rows;
    }

    // Section 7 is a roll-call snapshot, not one of the 0xB7 journal sections:
    // its "E ... / R name pid" text is parsed by the clanend core. An empty
    // reply is a valid (empty) roll, so have[7] is still set.
    inline int ParseRollCall(Data& d, char* text)
    {
        d.roll = net::clan::end::core::ParseRoll(text);
        d.have[C13_NR] = 1;
        return d.roll.count;
    }

    // A later retry after the first ask at page-open (ext ce_ui's 600 ms gate).
    inline bool RollCallRetryDue(int asks, std::uint64_t now, std::uint64_t lastAsk)
    {
        return asks > 0 && asks < kRollCallMaxAsks
            && now - lastAsk > kRollCallRetryMs;
    }

    // One card per story arc, its newest step; rows without an arc are single cards.
    inline int Cards(const Data& d, int* idx, int max)
    {
        int n = 0;
        for (int i = 0; i < d.nj && n < max; ++i) {
            bool dup = false;
            if (d.j[i].arc[0])
                for (int k = 0; k < n; ++k)
                    if (!std::strcmp(d.j[idx[k]].arc, d.j[i].arc)) { dup = true; break; }
            if (!dup) idx[n++] = i;
        }
        return n;
    }

    // The steps of card j (oldest -> newest, capped at the newest `max`).
    inline int Thread(const Data& d, int j, int* idx, int max)
    {
        int all[C13_NJ], n = 0;
        if (j < 0 || j >= d.nj || max < 1)
            return 0;
        if (!d.j[j].arc[0]) { idx[0] = j; return 1; }
        for (int i = d.nj - 1; i >= 0; --i)
            if (!std::strcmp(d.j[i].arc, d.j[j].arc)) all[n++] = i;
        for (int a = 1; a < n; ++a) {         // stable insertion by step
            const int v = all[a];
            int b = a - 1;
            while (b >= 0 && d.j[all[b]].step > d.j[v].step) {
                all[b + 1] = all[b];
                --b;
            }
            all[b + 1] = v;
        }
        const int from = n > max ? n - max : 0;
        int o = 0;
        for (int i = from; i < n; ++i) idx[o++] = all[i];
        return o;
    }

    inline int WeekRows(const Data& d, int week, int* idx, int max)
    {
        int n = 0;
        for (int i = 0; i < d.nd && n < max; ++i)
            if (d.d[i].week == week) idx[n++] = i;
        return n;
    }

    inline int DayParas(const Data& d, int day, int* idx, int max)
    {
        int n = 0;
        for (int i = 0; i < d.ng && n < max; ++i)
            if (d.g[i].day == day) idx[n++] = i;
        return n;
    }

    // ---- tab ask order / retry (cl13_net_tick) -------------------------------

    // cl13_set_tab's wrap (modulo, including negatives); SetTab itself rejects
    // values outside 0..4 before it reaches the page.
    inline int ClampTab(int tab)
    {
        return (tab % C13_NTAB + C13_NTAB) % C13_NTAB;
    }

    // The alpha / tween bookkeeping of the tab-switch fix: cl13_set_tab calls
    // cl13_settle BEFORE changing the tab, so a group abandoned mid-fade is
    // put back to alpha 1 and the tween table is emptied. Pure state only;
    // the mod has no widget page to write these values to.
    struct TabSwitch {
        int tab = T_OV;
        int prev = -1;
        int alpha[C13_NTAB]{ 1, 1, 1, 1, 1 };
        int fx = 0;
    };

    inline void SettleTab(TabSwitch& s)
    {
        for (int k = 0; k < C13_NTAB; ++k) s.alpha[k] = 1;
        s.fx = 0;                        // cl13_fx_reset
    }

    inline bool SwitchTab(TabSwitch& s, int tab)
    {
        const int t = ClampTab(tab);
        if (t == s.tab) return false;
        SettleTab(s);                    // must happen before prev/tab change
        s.prev = s.tab;
        s.tab = t;
        s.fx = 1;                        // the new tab's entrance is queued
        return true;
    }

    // The tab's 4 sections, focused tab first. Section 5 is deliberately not
    // in this list: in the ext it is asked only by the stats-list latch.
    inline int AskOrder(int tab, int* out, int max)
    {
        if (!out || max < 1)
            return 0;
        const int t = ClampTab(tab);
        int n = 0;
        for (int k = 0; k < 4 && n < max; ++k)
            out[n++] = kAskOrder[t][k];
        return n;
    }

    inline bool InAskOrder(int tab, int section)
    {
        const int t = ClampTab(tab);
        for (int k = 0; k < 4; ++k)
            if (kAskOrder[t][k] == section) return true;
        return false;
    }

    inline bool SectionDue(int section, const int* have,
                           const std::uint64_t* okAt, std::uint64_t now)
    {
        return section >= 1 && section <= 6 && have && okAt
            && (!have[section] || now - okAt[section] >= C13_REFRESH_MS);
    }

    // One request at a time: first due section of `order` that is not on its
    // own backoff. With kLegacyOrder this is the mod's old six-section cycle.
    inline int NextSection(const int* order, int n, const int* have,
                           const std::uint64_t* okAt, const std::uint64_t* nextAsk,
                           std::uint64_t now)
    {
        if (!order) return 0;
        for (int k = 0; k < n; ++k) {
            const int s = order[k];
            if (!SectionDue(s, have, okAt, now)) continue;
            if (nextAsk && s >= 1 && s <= 6 && now < nextAsk[s]) continue;
            return s;
        }
        return 0;
    }

    inline std::uint64_t AskBackoff(bool have)
    {
        return have ? kHaveAskMs : kFirstAskMs;
    }

    // ---- section 5 (MATCH STATS) verification --------------------------------

    // A reply is for the raid asked for when its day matches, or is 0 (an
    // older daemon that does not report the day). Any other day is ignored
    // and the ask is repeated immediately. A post-match scoreboard that
    // arrives with no players before the server books the match retries
    // every 2500 ms for up to 25 s; any reply restarts the ask counter.
    inline void AcceptStatsReply(int askedDay, int replyDay, int players,
                                 bool post, std::uint64_t now,
                                 std::uint64_t openedAt, StatsProgress& p)
    {
        p.wait = false;
        p.tries = 0;                    // ext C13.tries[5] = 0 on every reply
        if (replyDay != askedDay && replyDay != 0) {
            p.got = false;
            p.next = now;               // reply for another raid: ask again now
            return;
        }
        if (post && players == 0 && now < openedAt + kStatsPostWindowMs) {
            p.got = false;              // server has not booked the match yet
            p.next = now + kStatsPostRetryMs;
            return;
        }
        p.got = true;
    }

    inline StatsAction StatsAskAction(bool open, const StatsProgress& p,
                                      bool busy, bool probed, std::uint64_t now)
    {
        if (!open || p.got || p.wait || busy || !probed || now < p.next)
            return StatsAction::None;
        return p.tries >= kStatsMaxTries ? StatsAction::GiveUp : StatsAction::Ask;
    }

    inline std::uint64_t StatsWaitDeadline(std::uint64_t askedAt)
    {
        return askedAt + kStatsWaitMs;  // xs_wait is cleared after 3000 ms
    }

    // ---- post-match day latch (cl13_post_open / test_clan_post_day.py) -------

    // The server books a match under the clan day AFTER it: g_pm.day + 1.
    inline int PostAskDay(int postDay) { return postDay + 1; }

    // Days already done, clamped to the journal's 0..83 range (12 weeks).
    inline int PostDoneDays(int postDay)
    {
        int d = postDay < 0 ? 0 : postDay;
        return d > 83 ? 83 : d;
    }

    // Clamp the ASK day (not the days-done value) to the journal's 1..84 range.
    inline int ClampAskDay(int askDay)
    {
        const int d = PostDoneDays(askDay > 0 ? askDay - 1 : 0);
        return d + 1;
    }

    inline int ClampedPostAskDay(int postDay)
    {
        return ClampAskDay(PostAskDay(postDay));
    }

    inline int WeekOfDoneDays(int d) { return d / 7 + 1; }
    inline int DowOfDoneDays(int d)  { return d % 7 + 1; }

    // ---- post-match scoreboard producers / sequencing ---------------------------

    // ext g_end_won: 1 win, 0 loss, -1 draw / unknown. `winner` is the native
    // MM_WINNER_* value (2 = draw); `blueLives` / `redLives` are already from
    // OUR point of view (net::match::Match::BlueLives / RedLives), so the
    // fallback never guesses a faction when the winner byte is missing.
    constexpr int kPostDrawWinner = 2;

    inline int PostWon(int winner, int myTeam, int blueLives, int redLives)
    {
        if (winner == kPostDrawWinner)
            return -1;
        if (winner >= 0 && myTeam >= 0)
            return winner == myTeam ? 1 : 0;
        if (myTeam < 0)
            return -1;
        if (blueLives == redLives)
            return -1;
        return blueLives > redLives ? 1 : 0;
    }

    // ext t2r-ext.c's title-card map latch: uppercase ASCII, "MATCH" when the
    // native map name is missing. The header writer always gets a NUL-terminated
    // buffer, even when the source string is longer than the widget field.
    inline void PostMapName(char* dst, std::size_t cap, const char* name)
    {
        if (!dst || cap == 0)
            return;
        if (!name || !*name) {
            const char* fallback = "MATCH";
            std::size_t i = 0;
            for (; i + 1 < cap && fallback[i]; ++i)
                dst[i] = fallback[i];
            dst[i] = 0;
            return;
        }
        std::size_t i = 0;
        for (; i + 1 < cap && name[i]; ++i)
            dst[i] = (name[i] >= 'a' && name[i] <= 'z')
                   ? static_cast<char>(name[i] - 32) : name[i];
        dst[i] = 0;
    }

    // ext FeatureClan's g_pm.sb: 0 = scoreboard due, 1 = up / waiting,
    // 2 = done (the supply counter may now be pushed). `blocked` folds the
    // ext's g_loState / mission-queue gate; `pageOff` is t2r-no-clan13.txt.
    // A push is only requested while we own the MP menu; if another module
    // pushed to1/clan13x first the caller adopts it by passing pageUp = true.
    struct ScoreboardDecision {
        int  phase = 2;
        bool push = false;
        bool close = false;         // watchdog: close the page we pushed
    };

    inline ScoreboardDecision ScoreboardAdvance(int phase, bool pageUp,
        bool blocked, bool pageOff, std::uint64_t now, std::uint64_t stamp)
    {
        ScoreboardDecision out;
        if (!stamp)                  // no report / no page to sequence
            return out;
        if (phase <= 0) {
            if (pageOff)             // ext cl13_post_open() refused: straight to PM
                return out;
            if (blocked)
                return ScoreboardDecision{ 0, false, false };
            return ScoreboardDecision{ 1, true, false };
        }
        if (phase == 1) {
            if (!pageUp)             // ext cl13_post_end() / our own close edge
                return out;
            if (now > stamp && now - stamp >= kSbWatchdogMs)
                return ScoreboardDecision{ 2, false, true };
            return ScoreboardDecision{ 1, false, false };
        }
        return out;
    }

    // ---- NEW markers (t2r-clan13-seen.txt) -----------------------------------

    inline bool SeenParse(const char* text, Seen& out)
    {
        out = Seen{};
        if (!text) return false;
        return std::sscanf(text, "%ld %d", &out.jid, &out.day) >= 1;
    }

    // cl13_seen_save: the newest journal / day id and raid day seen on screen.
    inline Seen FoldSeen(const Data& d, Seen s)
    {
        for (int i = 0; i < d.nj && i < C13_NJ; ++i)
            if (d.j[i].id > s.jid) s.jid = d.j[i].id;
        for (int i = 0; i < d.nd && i < C13_ND; ++i)
            if (d.d[i].id > s.jid) s.jid = d.d[i].id;
        for (int i = 0; i < d.nm && i < C13_NM; ++i)
            if (d.m[i].day > s.day) s.day = d.m[i].day;
        return s;
    }

    inline bool SeenEqual(const Seen& a, const Seen& b)
    {
        return a.jid == b.jid && a.day == b.day;
    }

    inline void FormatSeen(char* dst, size_t n, const Seen& s)
    {
        if (n) std::snprintf(dst, n, "%ld %d\n", s.jid, s.day);
    }

    // ---- MATCH STATS awards (clan13.h cl13_awards) ----------------------------

    constexpr int kAwardOrder[C13_NAW] = { 1, 2, 3, 5, 0, 4 };
    constexpr float kAwardWeight[C13_NAW] = { 1.0f, 1.0f, 1.0f, 1.0f, 0.9f, 0.7f };

    inline int XValue(const Player& x, int stat)
    {
        return stat == 0 ? x.kills : stat == 1 ? x.execs : stat == 2 ? x.revives
             : stat == 3 ? x.heads : stat == 4 ? x.parts : x.deaths;
    }

    inline void Awards(const Player* x, int n, Award* aw, int max = C13_NX)
    {
        if (!x || !aw || max < 1) return;
        if (n > max) n = max;
        if (n < 0) n = 0;
        int top[C13_NAW] = {};
        for (int i = 0; i < n; ++i) {
            aw[i].stat = -1;
            aw[i].lead = 0;
            for (int s = 0; s < C13_NAW; ++s)
                if (XValue(x[i], s) > top[s]) top[s] = XValue(x[i], s);
        }
        // Rarer stats first; a leader is the only holder of a positive top
        // value (deaths need at least 2). One award per player.
        for (int k = 0; k < C13_NAW; ++k) {
            const int s = kAwardOrder[k];
            if (top[s] < (s == 5 ? 2 : 1)) continue;
            int who = -1, holders = 0;
            for (int i = 0; i < n; ++i)
                if (XValue(x[i], s) == top[s]) { ++holders; who = i; }
            if (holders == 1 && who >= 0 && aw[who].stat < 0) {
                aw[who].stat = s;
                aw[who].lead = 1;
            }
        }
        // Whoever has none gets his best stat relative to the match's top.
        for (int i = 0; i < n; ++i) {
            if (aw[i].stat >= 0) continue;
            float best = 0.0f;
            for (int k = 0; k < C13_NAW; ++k) {
                const int s = kAwardOrder[k];
                const int v = XValue(x[i], s);
                if (v <= 0 || top[s] <= 0) continue;
                const float r = static_cast<float>(v) / static_cast<float>(top[s])
                              * kAwardWeight[s];
                if (r > best + 0.0001f) { best = r; aw[i].stat = s; }
            }
        }
    }

    inline const char* AwardWord(int stat)
    {
        static const char* const W[C13_NAW] = {
            "DOWNS", "EXECUTIONS", "REVIVES", "HEADSHOTS", "PARTS", "DEATHS"
        };
        return stat >= 0 && stat < C13_NAW ? W[stat] : "";
    }

    inline const char* AwardRole(int stat, int lead)
    {
        static const char* const L[C13_NAW] = {
            "KILLER", "EXECUTIONER", "MEDIC", "MARKSMAN", "RAIDER", "CANNON FODDER"
        };
        static const char* const A[C13_NAW] = {
            "FIGHTER", "FINISHER", "SUPPORT", "SHOT", "SCAVENGER", "ROOKIE"
        };
        return stat < 0 || stat >= C13_NAW ? "SURVIVOR" : lead ? L[stat] : A[stat];
    }

    inline const char* AwardExpr(int stat, int lead)
    {
        return !lead ? "neutral" : stat == 0 || stat == 1 ? "angry"
             : stat == 2 || stat == 3 ? "perk" : stat == 4 ? "happy"
             : stat == 5 ? "dead" : "neutral";
    }

    inline int PlayerSection(const Player& x, int mine)
    {
        return mine >= 0 ? (x.team == mine ? 0 : 1) : (x.team == 1 ? 1 : 0);
    }

    // Player indexes of one team section, most parts then most downs first.
    inline int OrderPlayers(const Player* x, int n, int mine, int sect,
                            int* idx, int max)
    {
        if (!x || !idx || max < 1) return 0;
        int m = 0;
        for (int i = 0; i < n && m < max; ++i)
            if (PlayerSection(x[i], mine) == sect) idx[m++] = i;
        for (int a = 1; a < m; ++a) {
            const int t = idx[a];
            int b = a;
            while (b > 0 && (x[idx[b - 1]].parts < x[t].parts
                          || (x[idx[b - 1]].parts == x[t].parts
                              && x[idx[b - 1]].kills < x[t].kills))) {
                idx[b] = idx[b - 1];
                --b;
            }
            idx[b] = t;
        }
        return m;
    }

    // ---- 2D grids and row clipping (cl13_grid / cl13_gwin) --------------------

    inline int RaidWeek(int day) { return day > 0 ? (day - 1) / 7 + 1 : 1; }

    inline void BuildGrid(const Data& d, int tab, int missions, Grid& g)
    {
        g = Grid{};
        const int t = ClampTab(tab);
        if (t == T_OV) {
            g.nrow = d.nu > 0 ? 1 : 0;
            g.ncol[0] = d.nu < C13_ST ? d.nu : C13_ST;
            for (int i = 0; i < g.ncol[0]; ++i) g.item[0][i] = i;
        } else if (t == T_SV) {
            for (int i = 0; i < d.np && i < C13_NP; ++i) {
                int r = 0;
                for (; r < g.nrow; ++r) {
                    const int first = g.item[r][0];
                    if (first >= 0 && !std::strcmp(d.p[first].role, d.p[i].role))
                        break;
                }
                if (r == g.nrow) {
                    if (g.nrow >= C13_GR) r = C13_GR - 1;
                    else g.nrow++;
                }
                if (g.ncol[r] < C13_NP) g.item[r][g.ncol[r]++] = i;
            }
        } else if (t == T_RD) {
            for (int i = 0; i < d.nm && i < C13_NM; ++i) {
                const int wk = RaidWeek(d.m[i].day);
                if (!g.nrow || g.key[g.nrow - 1] != wk) {
                    if (g.nrow >= C13_GR) break;
                    g.key[g.nrow++] = wk;
                }
                const int r = g.nrow - 1;
                if (g.ncol[r] < C13_NP) g.item[r][g.ncol[r]++] = i;
            }
        } else if (t == T_JR) {
            const int top = d.jtop > 0 ? d.jtop : 1;
            int idx[C13_ND];
            for (int wk = top; wk >= 1 && g.nrow < C13_GR; --wk) {
                const int n = WeekRows(d, wk, idx, C13_ND);
                if (n <= 0) continue;
                const int r = g.nrow++;
                g.key[r] = wk;
                for (int c = 0; c < n && c < C13_NP; ++c)
                    g.item[r][g.ncol[r]++] = idx[c];
            }
        } else if (t == T_MS) {
            g.nrow = missions < 0 ? 0 : missions < C13_GR ? missions : C13_GR;
            for (int r = 0; r < g.nrow; ++r) {
                g.ncol[r] = 1;
                g.item[r][0] = r;
            }
        }
    }

    inline void BuildGrid(const Data& d, int tab, Grid& g)
    {
        BuildGrid(d, tab, 0, g);
    }

    // Slide an offset minimally so [off, off + rows) holds `focus`.
    inline int SlideWindowOffset(int count, int rows, int focus, int off)
    {
        if (count <= 0 || rows < 1) return 0;
        if (focus < 0) focus = 0;
        if (focus >= count) focus = count - 1;
        if (focus < off) off = focus;
        if (focus >= off + rows) off = focus - rows + 1;
        if (off > count - rows) off = count - rows;
        return off < 0 ? 0 : off;
    }

    inline int ClipRows(const int* src, int n, int off, int* dst, int max)
    {
        if (!src || !dst || max < 1 || n <= 0 || off < 0 || off >= n) return 0;
        int k = 0;
        while (k < max && off + k < n) {
            dst[k] = src[off + k];
            ++k;
        }
        return k;
    }

    inline int JournalRowOffset(int count, int focus, int off)
    {
        return SlideWindowOffset(count, C13_JD_ROWS, focus, off);
    }
    inline int RaidRowOffset(int count, int focus, int off)
    {
        return SlideWindowOffset(count, C13_RDS_ROWS, focus, off);
    }
    inline int MatchRowOffset(int count, int focus, int off)
    {
        return SlideWindowOffset(count, C13_MS_ROWS, focus, off);
    }

    // Lines still available in the journal reading pane below y.
    inline int JournalRoom(float y)
    {
        return static_cast<int>((C13_JT_Y1 - y - C13_JT_CAP_H) / C13_JT_LINE);
    }

    inline int GridFocus(int tab, const Grid& g, GridView& v)
    {
        const int t = ClampTab(tab);
        const int vr = kViewRows[t], vc = kViewCols[t];
        if (g.nrow <= 0) {
            v.fr[t] = v.fc[t] = v.roff[t] = 0;
            return -1;
        }
        if (v.fr[t] >= g.nrow) v.fr[t] = g.nrow - 1;
        if (v.fr[t] < 0) v.fr[t] = 0;
        const int r = v.fr[t];
        if (g.ncol[r] <= 0) {
            v.fc[t] = 0;
            return -1;
        }
        if (v.fc[t] >= g.ncol[r]) v.fc[t] = g.ncol[r] - 1;
        if (v.fc[t] < 0) v.fc[t] = 0;
        v.roff[t] = SlideWindowOffset(g.nrow, vr, r, v.roff[t]);
        for (int q = 0; q < g.nrow && q < C13_GR; ++q) {
            int* co = &v.coff[t][q];
            const int n = g.ncol[q];
            if (q == r) {
                if (v.fc[t] < *co) *co = v.fc[t];
                if (v.fc[t] >= *co + vc) *co = v.fc[t] - vc + 1;
            }
            *co = SlideWindowOffset(n, vc, q == r ? v.fc[t] : *co, *co);
        }
        return g.item[r][v.fc[t]];
    }

    // dr / dc step with the column remembered across rows. The journal runs
    // on into the neighbouring week at a row's ends (cl13_gstep); the caller
    // follows Grid.key[fr[T_JR]] to ask for that week's paragraphs.
    inline bool GridStep(int tab, const Grid& g, GridView& v, int dr, int dc)
    {
        const int t = ClampTab(tab);
        if (g.nrow <= 0) return false;
        int r = v.fr[t], c = v.fc[t];
        const int r0 = r, c0 = c;
        if (dc) {
            c += dc;
            if (t == T_JR && c >= g.ncol[r] && r > 0) { --r; c = 0; }
            else if (t == T_JR && c < 0 && r + 1 < g.nrow) {
                ++r;
                c = g.ncol[r] > 0 ? g.ncol[r] - 1 : 0;
            }
            if (c < 0) c = 0;
            if (g.ncol[r] > 0 && c >= g.ncol[r]) c = g.ncol[r] - 1;
            v.want[t] = c;
        }
        if (dr) {
            r += dr;
            if (r < 0) r = 0;
            if (r >= g.nrow) r = g.nrow - 1;
            c = v.want[t] < g.ncol[r] ? v.want[t] : g.ncol[r] - 1;
            if (c < 0) c = 0;
        }
        if (r == r0 && c == c0) return false;
        v.fr[t] = r;
        v.fc[t] = c;
        return true;
    }

    using Estimate = float (*)(const char*, float);

    // Greedy word wrap into a box; the cut ends in "...". Pure: Est is supplied
    // by the caller (the ext uses the engine's text measurement here).
    inline void Clip(char* dst, size_t n, const char* src, float boxw,
                     float pt, int maxlines, Estimate Est)
    {
        if (!n || !Est) return;
        dst[0] = 0;
        if (!src || !*src || maxlines < 1) return;
        char line[256], word[128];
        size_t o = 0, ll = 0;
        int lines = 1, cut = 0;
        const float sp = Est(" ", pt);
        float lw = 0.0f;
        line[0] = 0;
        const char* p = src;
        while (*p && !cut) {
            while (*p == ' ') ++p;
            size_t wl = 0;
            while (*p && *p != ' ' && wl < sizeof(word) - 1) word[wl++] = *p++;
            word[wl] = 0;
            if (!wl) break;
            const float ww = Est(word, pt);
            if (ll && lw + sp + ww > boxw) {
                if (lines >= maxlines) { cut = 1; break; }
                ++lines;
                if (o + 1 < n) dst[o++] = ' ';
                ll = 0; lw = 0.0f; line[0] = 0;
            }
            if (o + wl + 5 >= n) { cut = 1; break; }
            if (ll) {
                dst[o++] = ' ';
                lw += sp;
                line[ll++] = ' ';
            }
            std::memcpy(dst + o, word, wl);
            o += wl;
            if (ll + wl < sizeof(line) - 1) {
                std::memcpy(line + ll, word, wl);
                ll += wl;
                line[ll] = 0;
            }
            lw += ww;
        }
        dst[o] = 0;
        if (cut || *p) {
            char tmp[300];
            for (;;) {
                std::snprintf(tmp, sizeof tmp, "%s...", line);
                if (Est(tmp, pt) <= boxw || !ll) break;
                char* sp_ = std::strrchr(line, ' ');
                if (!sp_) { ll = 0; line[0] = 0; break; }
                const size_t keep = static_cast<size_t>(sp_ - line);
                dst[o - (ll - keep)] = 0;
                o -= ll - keep;
                line[keep] = 0;
                ll = keep;
            }
            while (o > 0 && (dst[o - 1] == ' ' || dst[o - 1] == ','
                             || dst[o - 1] == ';')) dst[--o] = 0;
            if (o + 4 < n) std::memcpy(dst + o, "...", 4);
        }
    }

    // Wrap with explicit line breaks (the journal's reading pane). Returns the
    // number of lines written.
    inline int Wrap(char* dst, size_t n, const char* src, float boxw,
                    float pt, int maxlines, Estimate Est)
    {
        if (!n || !Est) return 0;
        dst[0] = 0;
        if (!src || !*src || maxlines < 1) return 0;
        char line[320], word[128];
        size_t o = 0, ll = 0;
        int lines = 1, cut = 0;
        const float sp = Est(" ", pt);
        float lw = 0.0f;
        line[0] = 0;
        const char* p = src;
        while (*p && !cut) {
            int brk = 0;
            while (*p == ' ' || *p == '\n') { if (*p == '\n') ++brk; ++p; }
            if (!*p) break;
            size_t wl = 0;
            while (*p && *p != ' ' && *p != '\n' && wl < sizeof(word) - 1)
                word[wl++] = *p++;
            word[wl] = 0;
            const float ww = Est(word, pt);
            const int nl = !o ? 0 : brk > 1 ? 2 : brk == 1 ? 1
                         : (ll && lw + sp + ww > boxw) ? 1 : 0;
            if (nl) {
                if (lines + nl > maxlines || o + static_cast<size_t>(nl) + 5 >= n) {
                    cut = 1;
                    break;
                }
                for (int k = 0; k < nl; ++k) dst[o++] = '\n';
                lines += nl;
                ll = 0; lw = 0.0f; line[0] = 0;
            }
            if (o + wl + 6 >= n) { cut = 1; break; }
            if (ll) {
                dst[o++] = ' ';
                lw += sp;
                if (ll < sizeof(line) - 1) line[ll++] = ' ';
            }
            std::memcpy(dst + o, word, wl);
            o += wl;
            if (ll + wl < sizeof(line) - 1) {
                std::memcpy(line + ll, word, wl);
                ll += wl;
                line[ll] = 0;
            }
            lw += ww;
        }
        dst[o] = 0;
        if (cut) {
            char tmp[340];
            for (;;) {
                std::snprintf(tmp, sizeof tmp, "%s...", line);
                if (Est(tmp, pt) <= boxw || !ll) break;
                char* sp_ = std::strrchr(line, ' ');
                if (!sp_) {
                    o -= ll;
                    dst[o] = 0;
                    ll = 0; line[0] = 0;
                    break;
                }
                const size_t keep = static_cast<size_t>(sp_ - line);
                o -= ll - keep;
                dst[o] = 0;
                line[keep] = 0;
                ll = keep;
            }
            while (o > 0 && (dst[o - 1] == ' ' || dst[o - 1] == ','
                             || dst[o - 1] == ';')) dst[--o] = 0;
            if (o + 4 < n) std::memcpy(dst + o, "...", 4);
        }
        return lines;
    }

} // namespace net::clan::page
