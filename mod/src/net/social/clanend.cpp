// Native port of tools/ext/clanend.c (side_tick stage 10): the clan end pages
// that replace the old end card when a clan died or survived twelve weeks.
// The gates, phases, roll-call parse, pacing and wording are pure in
// clanend-core.hpp; this owner owns widgets, menu edges, the shared 0xB6
// section-7 ask and the hand-off back to net::ui::choose.
//
// Not shipped with the mod (explicit inert seams, not guesses): the private
// clanend_data.h / clanend_seg.h stroke + dust tables and clanend.pcm. The
// state machine, texts, portraits and the five-layer camera drift run without
// them; the chalk strokes, dust and music/bed voices do not. A missing GUI
// group makes Available() false, so choose keeps the old end card and this
// owner never writes a widget.

#include "clanend.hpp"

#include "clanend-core.hpp"

#include "log.hpp"          // TO1_LOG must precede engine/script.hpp (MENU2 uses it)
#include "boot.hpp"
#include "engine/exe_side.hpp"
#include "engine/flag.hpp"
#include "engine/frame.hpp"
#include "engine/locale.hpp"
#include "engine/menu-input.hpp"
#include "engine/script.hpp" // MENU2 / MenuStack
#include "engine/widget.hpp"
#include "net/online/clan-state.hpp"
#include "net/social/clan-page-core.hpp"  // T_JR
#include "net/social/clan-page-data.hpp"
#include "net/ui/choose.hpp"

#include <windows.h>

#include <algorithm>
#include <cmath>
#include <cstdio>
#include <cstring>

namespace net::clan::end {

    namespace {

        using namespace core;

        constexpr int kLayers = 5;
        constexpr float kCanvasX = 1920.0f, kCanvasY = 1080.0f;
        constexpr float kFpx = 3200.0f;
        // Ext CE_DEPTH lives in the private clanend_data.h. A uniform spread
        // keeps the authored parallax drift alive when the table is absent;
        // it is deliberately not dressed up as the private numbers.
        constexpr float kDepth(int i) { return 1.0f + 1.8f * static_cast<float>(i); }
        static const char* const kOrd[10] = {
            "FIRST", "SECOND", "THIRD", "FOURTH", "FIFTH",
            "SIXTH", "SEVENTH", "EIGHTH", "NINTH", "TENTH"
        };

        struct Runtime {
            int  ph = kNone;
            bool win = false, fac = false, test = false, finished = false;
            Clan clan;                  // the 0xE1 fields FillStats() needs later
            int  si = 0, rank = 1, old = 0, day = 0, rw = 0, rl = 0, mx = 0, alive = 0;
            uint64_t t0 = 0, tp = 0, tr = 0;
            bool hSel = true, hAct = true, hBack = true;
            bool fadeIn = false, hold = false;   // HoldClock seam: no native producer
            uint64_t holdAt = 0;
            int  rollVer = 0, rollN = 0, rollOk = 0, rollFilled = 0;
            float rollWait = kRollWait;
            Roll roll;
        } g;

        float Clamp(float a) { return a < 0.0f ? 0.0f : a > 1.0f ? 1.0f : a; }
        // The ext's ce_ramp(), sharing core::Ease() so the pacing is identical.
        float RampClamp(float t, float a, float b) { return Ease((t - a) / (b - a)); }

        uint64_t E(const char* rel)
        {
            char p[160];
            std::snprintf(p, sizeof p, "anim-group.end.%s", rel);
            return engine::widget::Page(p);
        }
        void EA(const char* rel, float a)
        {
            const uint64_t w = E(rel);
            if (w) engine::widget::Alpha(w, Clamp(a));
        }
        void EV(const char* rel, bool on)
        {
            const uint64_t w = E(rel);
            if (w) engine::widget::Visible(w, on);
        }
        void EP(const char* rel, float x, float y)
        {
            const uint64_t w = E(rel);
            if (w) engine::widget::Pivot(w, x, y);
        }
        void ES(const char* rel, float s)
        {
            const uint64_t w = E(rel);
            if (w) engine::widget::Scale(w, s, s);
        }
        void ET(const char* rel, const char* text)
        {
            const uint64_t w = E(rel);
            if (w && text) engine::widget::SetText(w, text);
        }
        void EI(const char* rel, const char* path)
        {
            const uint64_t w = E(rel);
            if (w && path) engine::widget::SetImage(w, path);
        }

        core::Clan ToCore(const State& c)
        {
            core::Clan o;
            o.ok = c.ok; o.fac = c.fac; o.st = c.st; o.day = c.day;
            o.rw = c.rw; o.rl = c.rl; o.mx = c.mx;
            o.h = c.h; o.hu = c.hu; o.s = c.s;
            return o;
        }

        // ch_music_live()/the lobby playlist duck are ext mixer seams with no
        // native producer. The clock hold is likewise inert: neither
        // t2rEnter's hand-off nor loadseq's cover is fed into this owner, so
        // HoldClock() simply resolves to "not held".
        void FillRoll(const Roll& r)
        {
            g.roll = r;
            g.rollN = r.count;
            g.rollOk = r.count > 0;
            for (int i = 0; i < kRoll; ++i) {
                char path[80];
                std::snprintf(path, sizeof path, "ceUI.ceP%d", i);
                EV(path, i < g.rollN);
                if (i >= g.rollN)
                    continue;
                char sub[96], img[96], name[28];
                float x = kCanvasX - static_cast<float>(g.rollN - 1) * 138.0f - 112.0f
                        + 276.0f * static_cast<float>(i);
                EP(path, x, 1440.0f);
                if (PortraitPath(r.pid[i], img, sizeof img)) {
                    std::snprintf(sub, sizeof sub, "ceUI.ceP%d.ceP%dImg", i, i);
                    EI(sub, img);
                    if (!g.win)
                        EA(sub, 0.85f);      // the dead faces are dimmed
                }
                std::snprintf(name, sizeof name, "%s", r.name[i]);
                for (char* q = name; *q; ++q)
                    if (*q >= 'a' && *q <= 'z') *q = static_cast<char>(*q - 32);
                std::snprintf(sub, sizeof sub, "ceUI.ceP%d.ceP%dName", i, i);
                ET(sub, name);
            }
            char line[160];
            RollSubtitle(line, sizeof line, g.win, g.rollN, r.more, r.remembered, g.alive);
            ET("ceUI.ceRollSub", line);
            EV("ceUI.ceRollHdr", g.rollN > 0);
            TO1_LOG("clanend: roll call %d faces (%s)\n", g.rollN,
                    g.test ? "demo" : "server");
        }

        void DemoRoll()
        {
            Roll r;
            FoldDemo(r, g.win);
            FillRoll(r);
        }

        void RollTick(float t, uint64_t now)
        {
            if (g.test && !g.rollOk && t > 0.3f) {
                DemoRoll();
            } else if (!g.rollOk) {
                const int ver = net::clan::page::Version(kSection);
                if (ver != g.rollVer) {
                    g.rollVer = ver;
                    FillRoll(net::clan::page::Snapshot().roll);
                }
                // The shared asker owns the ext's 600 ms / 2.6 s / four-try
                // retry (kRollCall* in clan-page-core.hpp); this owner only
                // waits for the section version it will fill from.
                if (RollFillDue(t, g.rollOk != 0, g.rollFilled != 0)) {
                    g.rollFilled = 1;
                    if (!g.rollOk) FillRoll(net::clan::page::Snapshot().roll);
                }
            }
            g.rollWait = RollClock(g.rollWait, t, g.rollOk != 0);
        }

        // The five key-art layers drift from the camera model. The private
        // depth table is absent (see above); the rest of the ext framing math
        // is kept so a supplied texture set still moves as authored.
        void Art(float t, uint64_t now)
        {
            float X = 0.05f * std::sin(t * 0.25f), A, Y = 0.0f;
            if (g.win) {
                A = 0.5f * std::exp(-t / 2.6f);
                if (g.tp) {
                    const float d = static_cast<float>(now - g.tp) / 1000.0f;
                    const float a = 2.9f / 6.75f;
                    X += d <= 1.5f ? a * d * d : a * 2.25f + 3.0f * a * (d - 1.5f);
                    Y = 0.25f * X / 3.7f;
                }
            } else {
                A = 0.6f * (1.0f - std::exp(-t / 6.0f));
                X = -0.25f * A + 0.03f * std::sin(t * 0.25f);
                if (g.tp) {
                    const float d = static_cast<float>(now - g.tp) / 1000.0f;
                    A = std::min(4.4f, A + 0.55f * d * d);
                }
            }
            for (int i = 0; i < kLayers; ++i) {
                const float dz = kDepth(i), dd = std::max(0.6f, dz - A);
                const float s = dz / dd;
                float sx = -kFpx * X / dd, sy = kFpx * Y / dd;
                const float lo0 = -kCanvasX * (s - 1.0f);
                const float hi = kCanvasX * (s - 1.0f);
                const float rr = kCanvasX - (g.win ? 3200.0f : kCanvasX) * s;
                const float lo = std::max(lo0, rr);
                sx = std::min(hi, std::max(lo, sx));
                const float vy = kCanvasY * (s - 1.0f);
                sy = std::min(vy, std::max(-vy, sy));
                char p[40];
                std::snprintf(p, sizeof p, "ceArt.ceL%d", i);
                ES(p, s);
                EP(p, kCanvasX + sx, kCanvasY + sy);
            }
            static uint32_t grain = 77;
            if (!(engine::frame::Count() & 1)) {
                grain = grain * 1664525u + 1013904223u;
                EP("ceGrain", -512.0f + static_cast<float>(grain >> 8 & 511),
                   -512.0f + static_cast<float>(grain >> 20 & 511));
            }
        }

        void Ui(float t, uint64_t now)
        {
            const float ui = g.tp ? 1.0f - RampClamp(static_cast<float>(now - g.tp) / 1000.0f,
                                                     0.0f, 0.8f) : 1.0f;
            EA("ceUI", ui);
            if (ui <= 0.0f)
                return;
            const float a1 = RampClamp(t, 0.5f, 1.1f), a2 = RampClamp(t, 0.8f, 1.6f);
            EA("ceUI.ceDay", a1 * 0.8f);
            EA("ceUI.ceDayLine", a1);
            EA("ceUI.ceTitle", a2);
            EP("ceUI.ceTitle", 320.0f, 290.0f + 28.0f * (1.0f - a2));
            RollTick(t, now);

            const float r0 = g.rollWait;
            EA("ceUI.ceRollHdr", RampClamp(t, r0, r0 + 0.4f));
            for (int i = 0; i < g.rollN; ++i) {
                const float ti = r0 + 0.25f + 0.16f * static_cast<float>(i);
                const float ap = RampClamp(t, ti, ti + 0.35f);
                char p[80];
                std::snprintf(p, sizeof p, "ceUI.ceP%d", i);
                EA(p, ap);
                EP(p, kCanvasX - static_cast<float>(g.rollN - 1) * 138.0f - 112.0f
                      + 276.0f * static_cast<float>(i), 1440.0f + 36.0f * (1.0f - ap));
                // The private chalk-strike masks are absent; the faces still
                // reveal on their authored beats, a whole stroke at a time.
                if (!g.win) {
                    const float ts = r0 + 0.85f + 0.16f * 6.0f + 0.2f * static_cast<float>(i);
                    const float us = (t - ts) / 0.14f;
                    std::snprintf(p, sizeof p, "ceUI.ceP%d.ceP%dStr", i, i);
                    EV(p, us > 0.0f);
                    if (us > 0.0f) {
                        std::snprintf(p, sizeof p, "ceUI.ceP%d.ceP%dStr.ceP%dStrImg", i, i, i);
                        EA(p, std::min(1.0f, us));
                    }
                }
            }
            const float re = RollEnd(r0, g.rollOk != 0, g.rollN, g.win);
            EA("ceUI.ceRollSub", RampClamp(t, re - 0.3f, re + 0.1f));
            float ac = RampClamp(t, re + 0.2f, re + 0.6f);
            if (g.tp) {
                const float d = static_cast<float>(now - g.tp) / 1000.0f;
                ac *= 1.0f + 0.6f * std::exp(-d * 9.0f);
            }
            EA("ceUI.ceCont", ac);
            if (g.ph == kArt && TitleReady(t, re))
                g.ph = kWait;
        }

        void Rank(float rt)
        {
            // Without CE_STROKES the chalk schedule collapses to its nominal
            // end; StatsTime() still uses that end so the pacing stays tied.
            constexpr float kNominalDone = 1.4f;
            const float ts = StatsTime(g.win, g.day, kNominalDone);
            StatRow rows[4];
            FillStats(rows, g.win, g.test, g.clan, g.roll, rt, ts);
            for (int i = 0; i < 4; ++i) {
                char p[80];
                const float ai = RampClamp(rt, ts + 0.1f * static_cast<float>(i),
                                           0.5f + 0.1f * static_cast<float>(i) + ts);
                std::snprintf(p, sizeof p, "cePage.ceStats.ceSV%d", i);
                ET(p, rows[i].value);
                EA(p, ai);
                std::snprintf(p, sizeof p, "cePage.ceStats.ceSL%d", i);
                ET(p, rows[i].label);
                EA(p, ai);
                if (i) {
                    std::snprintf(p, sizeof p, "cePage.ceStats.ceSD%d", i);
                    EA(p, RampClamp(rt, ts, ts + 0.6f) * 0.6f);
                }
            }
            EA("cePage.ceBtns", RampClamp(rt, ts + 0.5f, ts + 1.0f));
            if (g.ph == kRank && StatsUp(rt, ts)) {
                g.ph = kDone;
                g.finished = true;
                TO1_LOG("clanend: stats up - START A NEW CLAN / READ THE JOURNAL\n");
            }
        }

        void PushJournal()
        {
            const uint64_t id = engine::widget::PageId("clan13");
            if (!id || MENU2::IS_PAGE_ON_STACK(MenuStack::hudMenuStack, id))
                return;                      // an ext / earlier push is adopted
            net::clan::page::SetTab(net::clan::page::T_JR);
            MENU2::PUSH_PAGE(MenuStack::hudMenuStack, "to1/clan13");
            TO1_LOG("clanend: READ THE JOURNAL - pushed to1/clan13\n");
        }

        void ExitToPick(uint64_t now)
        {
            net::ui::choose::StartAfterEnd(now);
        }

    } // namespace

    bool Enabled() { return engine::flag::Absent("t2r-no-clanend.txt"); }

    bool Available()
    {
        static uint64_t last = 0;
        static bool ok = false;
        const uint64_t now = engine::frame::T60();
        if (!last || now - last > 180) {   // 3 s, the same widget probe as clancard
            last = now;
            ok = engine::widget::Page("anim-group.end") != 0
              && E("ceUI") != 0 && E("ceArt.ceL0") != 0 && E("cePage") != 0;
        }
        return ok;
    }

    bool TakeOver(const State& c, bool sideUp, int sideStage)
    {
        return core::TakeOver(ToCore(c), sideUp, sideStage, !Enabled(), Available());
    }

    void Enter(const State& c, uint64_t now)
    {
        g = Runtime{};
        const core::Clan core = ToCore(c);
        g.clan = core;
        g.win = SceneIsWin(c.st);
        g.fac = c.fac == 2;
        g.si = SceneIndex(g.win, g.fac);
        g.day = c.day; g.rw = c.rw; g.rl = c.rl; g.mx = c.mx;
        g.alive = Alive(core);
        // build-202: rank = 1 + clans survived (a new player is RANK 1); old rank = rank - 1.
        int nth = c.rw < 1 ? 1 : c.rw;
        g.rank = nth + 1;
        g.old = g.rank - 1;
        g.test = engine::flag::Present("t2r-ce-test.txt");
        g.t0 = now;
        g.ph = kArt;
        g.hSel = g.hAct = g.hBack = true;
        g.rollWait = kRollWait;
        // A journal push leaves this runtime intact: choose holds the end
        // stage while clan13 is temporarily on top, so the finished stats
        // page is still showing when the side page comes back (ext's "back
        // from the journal" path). Enter is only reached for a fresh run.

        char b[160], path[96];
        for (int i = 0; i < kLayers; ++i) {
            std::snprintf(path, sizeof path, "ceArt.ceL%d", i);
            char img[128];
            ArtPath(g.si, i, img, sizeof img);
            EI(path, img);
        }
        std::snprintf(b, sizeof b, "DAY %d", g.win ? kClanSurvivedDay : g.day);
        ET("ceUI.ceDay", b);
        ET("ceUI.ceTitle", g.win ? "YOUR CLAN SURVIVED"
                                 : "<font color=\"#e04848\">YOUR CLAN IS GONE</font>");
        ET("ceUI.ceRollHdr", g.win ? "THEY MADE IT" : "THE LAST OF THEM");
        ET("ceUI.ceRollSub", "");
        std::snprintf(b, sizeof b, "RANK %d", g.rank);
        ET("cePage.ceRank.ceRankT", b);
        if (nth <= 10)
            std::snprintf(b, sizeof b, "YOUR %s CLAN TO SURVIVE", kOrd[nth - 1]);
        else
            std::snprintf(b, sizeof b, "YOUR %dTH CLAN TO SURVIVE", nth);
        ET("cePage.ceRank.ceRankS", b);
        std::snprintf(b, sizeof b, "RANK %d", g.old);
        ET("cePage.ceRank.ceOldT", g.old >= 1 ? b : "");
        std::snprintf(b, sizeof b, "WEEK %d OF 12",
                      std::min(12, g.day / 7 + 1));
        ET("cePage.ceTally.ceWk", b);
        std::snprintf(b, sizeof b, "THE CLAN FELL %d DAYS SHORT",
                      kClanSurvivedDay - g.day > 0 ? kClanSurvivedDay - g.day : 0);
        ET("cePage.ceTally.ceWkS", b);

        engine::widget::Visible(engine::widget::Page("anim-group.intro"), false);
        engine::widget::Visible(engine::widget::Page("anim-group.side"), false);
        engine::widget::Visible(engine::widget::Page("anim-group.end"), true);
        EV("ceArt", true);
        EV("ceScratch", true);
        EV("ceVig", true);
        EV("ceGrain", true);
        EV("ceUI", true);
        EV("cePage.ceRank", g.win);
        EV("cePage.ceTally", !g.win);
        g.fadeIn = true;
        engine::widget::Alpha(engine::widget::Page("anim-group.end"), 0.003f);
        EA("ceFade", 0.0f);

        // The section-7 ask reuses ex[6..7]'s day slot. ce_enter sends one
        // immediately; the asker's bounded retry covers the rest.
        net::clan::page::NoteRollCall(!g.test);
        g.rollVer = net::clan::page::Version(kSection);
        TO1_LOG("clanend: %s page up (faction %s, day %d, rank %d -> %d, won %d lost %d)\n",
                g.win ? "SURVIVED" : "CLAN GONE", g.fac ? "SER" : "WLF",
                g.day, g.old, g.rank, g.rw, g.rl);
    }

    void Tick(uint64_t now)
    {
        if (boot::ExtLoaded())
            return;
        if (!net::ui::choose::Active()
            || net::ui::choose::Stage() != kEndScreen
            || !net::ui::choose::SidePageUp())
            return;                 // a journal page is temporarily on top
        if (!g.ph)
            return;

        // The hold seam resolves to false (no native entry / loading producer).
        if (HoldClock(g.hold, false, now, g.holdAt))
            return;
        const float t = static_cast<float>(now - g.t0) / 1000.0f;

        bool sel = engine::menu_input::CommandEdge(SID("menu-select"), g.hSel);
        bool act = engine::menu_input::CommandEdge(SID("menu-action"), g.hAct);
        bool back = engine::menu_input::CommandEdge(SID("menu-back"), g.hBack);
        // A mouse click shares menu-select; on the stats page only the two
        // prompts act, anywhere else it is the CONTINUE press.
        if (sel && engine::menu_input::SelectIsMouse()) {
            const bool onJournal = engine::widget::MouseOver(
                E("cePage.ceBtns.ceBtnBText"), true)
                || engine::widget::MouseOver(E("cePage.ceBtns.ceBtnBIcon"), true);
            const bool onStart = engine::widget::MouseOver(
                E("cePage.ceBtns.ceBtnAText"), true)
                || engine::widget::MouseOver(E("cePage.ceBtns.ceBtnAIcon"), true);
            if (g.ph == kDone) {
                if (onJournal) { act = true; sel = false; }
                else if (!onStart) sel = false;
            } else {
                act = false;
            }
        }

        // Not skippable: a press during art / GO / rank does nothing.
        const Decision d = DecideInput(static_cast<Phase>(g.ph), sel, act, back);
        if (g.ph == kWait && d == kContinue) {
            g.tp = now;
            g.ph = AfterContinue(static_cast<Phase>(g.ph));
            TO1_LOG("clanend: continue at %.1f s\n", t);
        }
        const float rt = g.tr ? static_cast<float>(now - g.tr) / 1000.0f : -1.0f;
        if (RankBeatDue(static_cast<Phase>(g.ph), g.tp != 0, g.tr != 0,
                        now, g.tp, g.win)) {
            g.tr = now;
            g.ph = AfterRankBeat(static_cast<Phase>(g.ph), true);
            TO1_LOG("clanend: rank beat (%s)\n", g.win ? "chalk rank" : "tally");
        }

        if (g.fadeIn) {
            const float fa = RampClamp(t, 0.0f, 0.45f);
            engine::widget::Alpha(engine::widget::Page("anim-group.end"),
                                  fa < 0.003f ? 0.003f : fa);
            if (fa >= 1.0f) g.fadeIn = false;
        }
        Art(t, now);
        EA("ceFade", 1.0f - RampClamp(t, 0.0f, 1.2f));
        Ui(t, now);

        float pa = 0.0f;
        if (g.tp) {
            const float dsec = static_cast<float>(now - g.tp) / 1000.0f;
            pa = g.win ? RampClamp(dsec, 1.0f, 2.2f) : RampClamp(dsec, 1.4f, 2.6f);
            if (!g.win) EA("ceFade", RampClamp(dsec, 1.2f, 2.6f));
        }
        if (g.finished && !g.tp) pa = 1.0f;
        EA("cePage", pa);
        if (rt >= 0.0f)
            Rank(rt);                 // rank text + the four stat rows
        if (TickReturn(d) == 1) {
            net::clan::page::NoteRollCall(false);
            TO1_LOG("clanend: START A NEW CLAN\n");
            EV("ceArt", false);
            EV("ceScratch", false);
            EV("ceVig", false);
            EV("ceGrain", false);
            EV("ceUI", false);
            ExitToPick(now);
            return;
        }
        if (d == kJournal) {
            PushJournal();
            return;
        }
        if (TickReturn(d) == 2) {
            net::clan::page::NoteRollCall(false);
            TO1_LOG("clanend: back - page closed\n");
            net::ui::choose::CloseEnd();
        }
    }

    void Reset()
    {
        if (g.ph)
            net::clan::page::NoteRollCall(false);
        g = Runtime{};
    }

} // namespace net::clan::end
