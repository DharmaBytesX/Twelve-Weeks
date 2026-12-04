// Native owner of the to1/clan13 CLAN page C++ half. See clan-page-ui.hpp.
// No widget JSON is shipped: every engine::widget write is fail-closed.
// Pure rules: clan-page-core.hpp (tabs / grids / clipping), mission-core.hpp
// (pick-due / pick-locked / mission rows / goals / event payouts).

#include "clan-page-ui.hpp"

#include "clan-page-core.hpp"
#include "clan-page-data.hpp"
#include "mission.hpp"
#include "mission-core.hpp"

#include "log.hpp"              // TO1_LOG must precede engine/script.hpp
#include "boot.hpp"
#include "engine/locale.hpp"
#include "engine/menu-input.hpp"
#include "engine/script.hpp"    // MENU2 / DC / MenuStack / AUDIO
#include "engine/widget.hpp"
#include "engine/window.hpp"
#include "net/online/clan-state.hpp"
#include "net/ui/denynote.hpp"
#include "net/ui/nrui.hpp"
#include "net/ui/mfnr-core.hpp" // pure mission meta/table helpers (reuse)
#include "sid/sid.hpp"

#include <windows.h>

#include <algorithm>
#include <cstdio>
#include <cstring>

namespace net::clan::pageui {

    namespace {

        namespace cp = net::clan::page;
        namespace ms = net::clan::mission;
        namespace mf = net::ui::mfnr::core;
        namespace nrui = net::ui::nrui;

        constexpr int kNTab = cp::C13_NTAB;
        constexpr int kMsRows = ms::kMissionPickRows;   // C13_MS_ROWS
        constexpr int kMsTx = 452;                       // C13_MS_TX
        constexpr int kMsTx1 = 1800;                     // MS_TX1
        constexpr uint64_t kPickRetryMs = 6000;          // ext cl13_pick_send retry
        constexpr int kPickMaxTries = 2;                 // give up after 12 s
        constexpr uint64_t kMetaPollMs = 2500;           // ext b_poll
        constexpr uint64_t kSfxMinMs = 150;              // cl13_sfx floor

        constexpr const char* kPickLockedMsg =
            "Choose a mission first. The event's three matches count for your clan "
            "only with a mission running.";

        // cl13_prompts' click actions.
        enum Pa { C13A_NONE, C13A_JOURNAL, C13A_TABS, C13A_BACK, C13A_STATS,
                  C13A_PICK, C13A_DAY, C13A_WEEK };

        struct Runtime {
            bool up = false;
            bool ownPush = false;
            bool wasOnStack = false;
            bool closing = false;
            bool dirty = true;

            int tab = cp::T_OV;
            int prevTab = -1;
            uint64_t tabT0 = 0;
            uint64_t enterMs = 0;
            uint64_t sfxMs = 0;
            uint64_t frame = 0;
            uint64_t now = 0;

            int fr[kNTab]{};
            int fc[kNTab]{};
            int roff[kNTab]{};
            int coff[kNTab][cp::C13_GR]{};
            int want[kNTab]{};

            // input latches (initialised true: a key held on entry does not fire)
            bool hSel = true, hBack = true, hEsc = true;
            bool hPrev = true, hNext = true;
            bool hQ = true, hE = true;
            bool hUp = true, hDown = true, hLeft = true, hRight = true;
            uint64_t tUp = ~uint64_t{0}, tDown = ~uint64_t{0};
            uint64_t tLeft = ~uint64_t{0}, tRight = ~uint64_t{0};
            int hvTab = -1, hvPb = -1, hvR = -1, hvC = -1;
            uint64_t clickF = 0;

            // MISSIONS tab
            int msRows[kMsRows]{};
            int msN = 0;
            bool msChosen = false;
            uint64_t msChosenAt = 0;
            int msTries = 0;
            uint64_t msPollAt = 0;
            int pa[nrui::core::kNPrompt]{};
            int npa = 0;
        } g;

        bool Disabled()
        {
            return boot::ExtLoaded() || cp::Flags().pageOff;
        }

        uint64_t PageId() { return engine::widget::PageId("clan13"); }

        bool OnStack()
        {
            const uint64_t id = PageId();
            return id && MENU2::IS_PAGE_ON_STACK(MenuStack::hudMenuStack, id);
        }

        bool IsTop()
        {
            const uint64_t id = PageId();
            return id && MENU2::GET_TOP_PAGE_IN_STACK(MenuStack::hudMenuStack) == id;
        }

        void Sfx(const char* name)
        {
            AUDIO::PLAY_SOUND(SID(name));
        }

        void SfxCycle(uint64_t now)
        {
            if (now - g.sfxMs >= kSfxMinMs) { g.sfxMs = now; Sfx("sfx-cycle"); }
        }

        const char* Tr(const char* s) { return engine::locale::Translate(s); }

        // ---- widget helpers (all inert when the pak lacks the widget) -------
        uint64_t W(const char* rel) { return engine::widget::Page(rel); }
        void Vis(const char* rel, bool on) { if (uint64_t w = W(rel)) engine::widget::Visible(w, on); }
        void Txt(const char* rel, const char* text) { if (uint64_t w = W(rel)) engine::widget::SetText(w, text ? text : ""); }
        void Img(const char* rel, const char* path) { if (uint64_t w = W(rel)) engine::widget::SetImage(w, path); }
        void Piv(const char* rel, float x, float y) { if (uint64_t w = W(rel)) engine::widget::Pivot(w, x, y); }
        void Scl(const char* rel, float sx, float sy) { if (uint64_t w = W(rel)) engine::widget::Scale(w, sx, sy); }
        void Alp(const char* rel, float a) { if (uint64_t w = W(rel)) engine::widget::Alpha(w, a); }

        void MsTxt(char* d, size_t n, const char* s)   // cl13_ms_upper
        {
            size_t i = 0;
            for (; s && s[i] && i + 1 < n; ++i) {
                unsigned char c = static_cast<unsigned char>(s[i]);
                d[i] = static_cast<char>((c >= 'a' && c <= 'z') ? c - 32 : c);
            }
            d[i] = 0;
        }

        void LitText(const char* rel, const char* text, bool lit)   // cl13_lit_text (fit/font inert)
        {
            (void)lit;
            Txt(rel, text ? text : "");
        }

        void BarFrac(const char* relF, float x0, float x1, float y, float frac)   // nr_bar
        {
            if (frac < 0.0f) frac = 0.0f;
            if (frac > 1.0f) frac = 1.0f;
            const bool on = frac > 0.004f;
            Vis(relF, on);
            if (!on) return;
            Piv(relF, x0, y);
            Scl(relF, (x1 - x0) * frac / nrui::core::kRuleW0, 1.0f);
        }

        // ---- clan state snapshot --------------------------------------------
        bool ClanOk() { return net::clan::HaveState() && net::clan::Get().ok != 0; }
        int  ClanDay() { return net::clan::HaveState() ? net::clan::Get().day : 0; }
        int  ClanSize() { const net::clan::State& c = net::clan::Get(); return c.h + c.hu + c.s; }
        bool PickLockedNow() { return ms::PickLocked(g.msN, g.msChosen); }

        // ---- tab switching (cl13_set_tab) -----------------------------------
        int WrapTab(int t)
        {
            const int n = kNTab;
            return ((t % n) + n) % n;
        }

        void SetTabCore(int t, uint64_t now)
        {
            t = WrapTab(t);
            if (t == g.tab) return;
            g.prevTab = g.tab; g.tab = t; g.tabT0 = now;
            g.dirty = true;
            SfxCycle(now);
            cp::SetTab(g.tab);
            TO1_LOG("clan13: tab %d\n", t);
        }

        // ---- mission rows (cl13_ms_rows) ------------------------------------
        void RefillMsRows()
        {
            const mf::Meta& m = ms::MetaState();
            const bool active = ms::PickDue() || g.msChosen;
            const int n = ms::MissionRows(m, active, g.msRows, kMsRows);
            if (n != g.msN) {
                g.msN = n;
                if (g.fr[cp::T_MS] >= n) g.fr[cp::T_MS] = n ? n - 1 : 0;
                g.dirty = true;
            }
        }

        bool MissionRunning()   // cl13_ms_running
        {
            const mf::Meta& m = ms::MetaState();
            return m.ok && mf::MissionValid(m.mi) && g.msN == 0;
        }

        // ---- 0xEF pick (cl13_pick_send) -------------------------------------
        void PickSend(const char* why)
        {
            if (g.tab != cp::T_MS || g.msN == 0 || g.msChosen) return;
            const int fr = g.fr[cp::T_MS];
            if (fr < 0 || fr >= g.msN) return;
            const int id = g.msRows[fr];
            if (id <= 0) return;
            const uint64_t now = g.now;
            if (cp::SendMissionPick(id)) {
                g.msChosen = true; g.msChosenAt = now; g.msTries = 1; g.dirty = true;
                ms::NotePickSent(ClanDay(), now);
                Sfx("sfx-select");
                TO1_LOG("clan13: missions: chose %s (%s)\n",
                        mf::MissionValid(id) ? mf::MissionDefOf(id).name : "?", why);
            }
        }

        void PickRetryTick()
        {
            if (!g.msChosen) return;
            const uint64_t now = g.now;
            const mf::Meta& m = ms::MetaState();
            if (m.mi) {                                 // the server confirmed the pick
                g.msChosen = false; g.dirty = true;
                return;
            }
            if (now - g.msChosenAt < kPickRetryMs) return;
            if (g.msTries < kPickMaxTries && g.fr[cp::T_MS] < g.msN) {
                const int id = g.msRows[g.fr[cp::T_MS]];
                if (id > 0 && cp::SendMissionPick(id)) {
                    ++g.msTries; g.msChosenAt = now; g.dirty = true;
                    ms::NotePickSent(ClanDay(), now);
                }
            } else {                                    // the server never answered
                g.msChosen = false; g.dirty = true;
            }
        }

        // 0xE8 meta poll while up on the mission tab / a pick is due.
        void MetaPollTick()
        {
            if (g.tab != cp::T_MS && !ms::PickDue()) return;
            const uint64_t now = g.now;
            if (now < g.msPollAt) return;
            g.msPollAt = now + kMetaPollMs;
            if (cp::PollMissionMeta()) g.dirty = true;
        }

        // ---- pick-locked UI --------------------------------------------------
        void PickLockedDeny(uint64_t now)
        {
            if (g.tab != cp::T_MS) SetTabCore(cp::T_MS, now);
            RefillMsRows();
            net::denynote::Show(kPickLockedMsg, 4.0f);
            Sfx("sfx-menu-error");
            g.dirty = true;
        }

        // ---- grid + focus (cl13_gstep / page::GridStep) ---------------------
        cp::GridView View()
        {
            cp::GridView v;
            std::memcpy(v.fr, g.fr, sizeof v.fr); std::memcpy(v.fc, g.fc, sizeof v.fc);
            std::memcpy(v.roff, g.roff, sizeof v.roff); std::memcpy(v.coff, g.coff, sizeof v.coff);
            std::memcpy(v.want, g.want, sizeof v.want);
            return v;
        }
        void StoreView(const cp::GridView& v)
        {
            std::memcpy(g.fr, v.fr, sizeof g.fr); std::memcpy(g.fc, v.fc, sizeof g.fc);
            std::memcpy(g.roff, v.roff, sizeof g.roff); std::memcpy(g.coff, v.coff, sizeof g.coff);
            std::memcpy(g.want, v.want, sizeof g.want);
        }

        void GridStep(int t, int dr, int dc)
        {
            cp::Grid gd;
            cp::Data empty{};
            const int missions = (t == cp::T_MS) ? g.msN : 0;
            cp::BuildGrid(empty, t, missions, gd);   // MISSIONS uses the mission count; other tabs need real data
            if (t == cp::T_MS) { /* grid already built from msN */ }
            else {
                const cp::Data& d = cp::Snapshot();
                cp::BuildGrid(d, t, gd);
            }
            cp::GridView v = View();
            if (cp::GridStep(t, gd, v, dr, dc)) { StoreView(v); g.dirty = true; SfxCycle(g.now); }
        }

        // ---- prompts (cl13_prompts) -----------------------------------------
        void BuildPrompts(bool show)
        {
            nrui::Prompt it[nrui::core::kNPrompt];
            int n = 0;
            const int t = g.tab;
            auto add = [&](const char* kb, const char* pad, const char* label,
                           bool on, int a) {
                if (n >= nrui::core::kNPrompt) return;
                it[n].kb = kb; it[n].pad = pad; it[n].label = label; it[n].on = on;
                g.pa[n] = a; ++n;
            };
            if (show && t == cp::T_OV) add("menu:select", nullptr, "JOURNAL", false, C13A_JOURNAL);
            if (show && t == cp::T_MS && !MissionRunning())
                add("menu:select", nullptr, g.msChosen ? "MISSION STARTED" : "SELECT",
                    g.msN > 0 && !g.msChosen, C13A_PICK);
            add("menu:prev+menu:next", nullptr, "TABS", true, C13A_TABS);
            add("menu:back", nullptr, "BACK", !PickLockedNow(), C13A_BACK);
            g.npa = n;
            nrui::Prompts(it, n);
            nrui::PromptHoverFx();
        }

        // ---- header ----------------------------------------------------------
        void Header()
        {
            const net::clan::State& c = net::clan::Get();
            const char* parent = (c.fac == 'S' || c.fac == 1) ? "SERAPHITE CLAN" : "WLF CLAN";
            const char* page = nrui::TabLabel(g.tab);
            nrui::Header(parent, page);
            int day = c.day; if (day < 1) day = 1;
            int wk = day / 7 + 1; int dw = (day - 1) % 7 + 1;
            int survived = c.ok ? c.h + c.hu + c.s : 0;
            nrui::Week(wk, dw, survived);
        }

        // ---- mission tab rendering (cl13_fill_ms / cl13_fill_ms_run) --------
        void FillMissionRunning(const mf::Meta& m, const net::clan::State& c);
        void TxtName(char* d, size_t n, const char* s) { MsTxt(d, n, s); }

        void Ladder(bool pick, int id, int cnt, int reached, const char* un,
                    bool atk, bool sur, int es, int size, int rep, const mf::Meta& m)
        {
            if (uint64_t lg = W("anim-group.ms.msLad"))
                engine::widget::Pivot(lg, pick ? 1872.0f : 0.0f, pick ? 380.0f : 0.0f);
            char b[200], p[200], t[96];
            for (int k = 0; k < 3; ++k) {
                const int goal = mf::MissionGoalM(m, id, k);
                const int st = pick ? (k == 0 ? 1 : 2)
                             : k < reached ? 0 : k == reached ? 1 : 2;
                const int bo = ms::MissionBoost(rep, k);
                const float y = 580.0f + 300.0f * static_cast<float>(k);
                std::snprintf(p, sizeof p, "anim-group.ms.msLad.msPi%d", k);
                Img(p, st == 0 ? "streaming/t2r/icons/c13-ms-check.png"
                              : st == 1 ? "streaming/t2r/icons/c13-ms-cur.png"
                                        : "streaming/t2r/icons/c13-ms-lock.png");
                std::snprintf(p, sizeof p, "anim-group.ms.msLad.msTl%d", k);
                std::snprintf(b, sizeof b, "TIER %d", k + 1); Txt(p, b);
                std::snprintf(p, sizeof p, "anim-group.ms.msLad.msTg%d", k);
                if (!pick && st == 1 && cnt < goal) std::snprintf(b, sizeof b, "%d TO GO", goal - cnt);
                else b[0] = 0; Txt(p, b);
                std::snprintf(t, sizeof t, "%d %s", goal, un ? un : "");
                std::snprintf(p, sizeof p, "anim-group.ms.msLad.msGo%d", k); LitText(p, t, pick || st == 1);
                std::snprintf(p, sizeof p, "anim-group.ms.msLad.msCn%d", k);
                if (pick) b[0] = 0;
                else std::snprintf(b, sizeof b, "%d | %d", st == 2 ? 0 : (cnt < goal ? cnt : goal), goal);
                LitText(p, b, st != 2);

                char rw[2][48] = {{0}, {0}}; int nr = 0;
                if (atk) std::snprintf(rw[nr++], 48, "LOSE %d%%", mf::EventLossPct(es, k + 1));
                else if (sur) { int sv = ms::MissionGrowth(size, k);
                                std::snprintf(rw[nr++], 48, sv == 1 ? "+%d SURVIVOR" : "+%d SURVIVORS", sv); }
                std::snprintf(rw[nr++], 48, pick ? (bo == 1 ? "+%d BOOSTER" : "+%d BOOSTERS")
                                                 : "x%d BOOSTERS", bo);
                float x = kMsTx + 24.0f;   // + Unlocks width (fit is inert)
                for (int q = 0; q < 2; ++q) {
                    char base[96]; std::snprintf(base, sizeof base, "anim-group.ms.msLad.msC%d_%d", q, k);
                    char pb[128], pt[128];
                    std::snprintf(pb, sizeof pb, "%sBg", base); Vis(pb, q < nr); Alp(pb, st == 2 ? 0.55f : 1.0f);
                    std::snprintf(pt, sizeof pt, "%sTx", base); Vis(pt, q < nr);
                    if (q < nr) { nrui::Chip(base, Tr(rw[q]), x, 0.0f, 30.0f); }
                }
                std::snprintf(p, sizeof p, "anim-group.ms.msLad.msB%dF", k);
                BarFrac(p, kMsTx, kMsTx1, y + 253.0f,
                        pick || st == 2 || goal <= 0 ? 0.0f
                            : static_cast<float>(cnt < goal ? cnt : goal) / static_cast<float>(goal));
                if (st == 1) nrui::FrameAt("anim-group.ms.msLad.msFo", 148.0f, y, 256.0f, 164.0f, !pick);
            }
        }

        void FillMissionTab()
        {
            const mf::Meta& m = ms::MetaState();
            const net::clan::State& c = net::clan::Get();
            char b[240], p[170], u[100], un[40];
            RefillMsRows();

            // running mission -> status page (unless t2r-clan-ms-old.txt)
            const bool msOld = cp::Flags().msOld;
            if (MissionRunning() && !msOld) { FillMissionRunning(m, c); return; }

            Vis("anim-group.ms.msPrg", false);
            Txt("anim-group.ms.msTitle", Tr("CHOOSE A MISSION"));
            Txt("anim-group.ms.msSub", g.msN ? Tr("YOU HAVE 3 MATCHES TO COMPLETE YOUR MISSION") : "");
            if (uint64_t w = W("anim-group.ms.msSub"))
                engine::widget::Pivot(w, 148.0f + nrui::core::Est(Tr("CHOOSE A MISSION"), 39.0f) + 60.0f, 464.0f);
            const bool lad = g.msN > 0;
            Vis("anim-group.ms.msLad", lad); Vis("anim-group.ms.msRunIc", lad);
            Vis("anim-group.ms.msRunNm", lad); Vis("anim-group.ms.msPrgDay", lad);
            for (int i = 0; i < kMsRows; ++i) {
                char gp[96]; std::snprintf(gp, sizeof gp, "anim-group.ms.msRow%d", i);
                Vis(gp, i < g.msN);
                if (i >= g.msN) continue;
                const int id = g.msRows[i], rep = (id > 0 && id < mf::kMisN) ? m.mr[id] : 0;
                const bool lit = i == g.fr[cp::T_MS] || g.hvR == i;
                char tile[112]; std::snprintf(tile, sizeof tile, "anim-group.ms.msRow%dBg", i); Alp(tile, lit ? 215.0f / 255.0f : 175.0f / 255.0f);
                TxtName(u, sizeof u, mf::MissionValid(id) ? mf::MissionDefOf(id).name : "");
                char pn[128]; std::snprintf(pn, sizeof pn, "anim-group.ms.msRow%d.msNm%d", i, i); LitText(pn, u, lit);
                std::snprintf(b, sizeof b, "DONE %dX", rep);
                char pr[128]; std::snprintf(pr, sizeof pr, "anim-group.ms.msRow%d.msRp%d", i, i); Txt(pr, rep ? b : "");
            }
            if (g.msN == 0) {                               // nothing to choose
                Vis("anim-group.ms.msLad", false); return;
            }
            nrui::FrameAt("anim-group.ms.msLad.msFo", 148.0f - 1872.0f,
                          560.0f + 128.0f * static_cast<float>(g.fr[cp::T_MS]) - 380.0f, 1660.0f, 112.0f, g.tab == cp::T_MS);
            const int id = g.msRows[g.fr[cp::T_MS]];
            const int rep = (id > 0 && id < mf::kMisN) ? m.mr[id] : 0;
            TxtName(u, sizeof u, mf::MissionValid(id) ? mf::MissionDefOf(id).name : "");
            TxtName(un, sizeof un, mf::MissionValid(id) ? mf::MissionDefOf(id).unit : "");
            Img("anim-group.ms.msRunIc", ms::MissionIconPath(id));
            Txt("anim-group.ms.msRunNm", u);
            Txt("anim-group.ms.msPrgDay", Tr("3 MATCHES - THE FURTHER YOU GET, THE MORE YOU WIN"));
            const int size = ClanSize();
            const int es = mf::EventWinStart(c.day);
            const int ek = es >= 0 ? mf::EventKindAt(es) : 0;
            Ladder(true, id, -1, 0, un, ek == 2, ek != 2, es, size, rep, m);
            Txt("anim-group.ms.msRep",
                ek == 2 ? (b[0] = 0, std::snprintf(b, sizeof b, "NO MARK: LOSE %d%%", mf::EventLossPct(es, 0)), b)
                        : "NOTHING IS PAID BELOW THE FIRST TIER.");
            if (rep > 0) std::snprintf(b, sizeof b, "COMPLETED %d TIME%s BEFORE: THE GOALS ARE HIGHER.", rep, rep == 1 ? "" : "S");
            else b[0] = 0; Txt("anim-group.ms.msRep2", b);
            Txt("anim-group.ms.msStatus", g.msChosen ? "MISSION STARTED" : "");
        }

        void FillMissionRunning(const mf::Meta& m, const net::clan::State& c)
        {
            char b[240], p[170], u[100], un[40];
            const int id = m.mi, rep = (id > 0 && id < mf::kMisN) ? m.mr[id] : 0;
            const int cnt = ms::RunningMissionCount();     // R-3UQE: + g_mis_cnt while in match
            const int top = mf::MissionGoalM(m, id, 2);
            int reached = 0; for (int k = 0; k < 3; ++k) if (cnt >= mf::MissionGoalM(m, id, k)) reached = k + 1;
            int match = 3 - m.ml + 1; if (match < 1) match = 1; if (match > 3) match = 3;
            TxtName(u, sizeof u, mf::MissionValid(id) ? mf::MissionDefOf(id).name : "");
            TxtName(un, sizeof un, mf::MissionValid(id) ? mf::MissionDefOf(id).unit : "");
            const int size = ClanSize();
            const int es = mf::EventWinStart(c.day); const int ek = es >= 0 ? mf::EventKindAt(es) : 0;
            const bool atk = m.mev && ek == 2, sur = m.mev && ek == 1;
            Txt("anim-group.ms.msTitle", Tr("CURRENT MISSION")); Txt("anim-group.ms.msSub", "");
            for (int i = 0; i < kMsRows; ++i) { std::snprintf(p, sizeof p, "anim-group.ms.msRow%d", i); Vis(p, false); }
            Txt("anim-group.ms.msRep", ""); Txt("anim-group.ms.msRep2", ""); Txt("anim-group.ms.msStatus", "");
            Vis("anim-group.ms.msPrg", true); Vis("anim-group.ms.msLad", true);
            Vis("anim-group.ms.msRunIc", true); Vis("anim-group.ms.msRunNm", true); Vis("anim-group.ms.msPrgDay", true);
            Img("anim-group.ms.msRunIc", ms::MissionIconPath(id)); Txt("anim-group.ms.msRunNm", u);
            Txt("anim-group.ms.msPrgDay", reached >= 3 ? "COMPLETE"
                : atk ? "ENEMY ATTACK - THE FURTHER YOU GET, THE FEWER YOU LOSE"
                : sur ? "NEW SURVIVORS - THE FURTHER YOU GET, THE MORE JOIN"
                      : "THE FURTHER YOU GET, THE MORE BOOSTERS");
            std::snprintf(b, sizeof b, "%d | 3", match); Txt("anim-group.ms.msPrg.msRunMatch", b);
            for (int k = 0; k < 3; ++k) {
                std::snprintf(p, sizeof p, "anim-group.ms.msPrg.msRunPip%d", k);
                Img(p, k + 1 < match ? "streaming/t2r/icons/c13-ms-pip1.png"
                        : k + 1 == match ? "streaming/t2r/icons/c13-ms-pip2.png"
                                         : "streaming/t2r/icons/c13-ms-pip0.png");
            }
            std::snprintf(b, sizeof b, "%d", cnt); Txt("anim-group.ms.msPrg.msPrgNum", b); Txt("anim-group.ms.msPrg.msPrgLb", un);
            Piv("anim-group.ms.msPrg.msPrgLb", 2020.0f + nrui::core::Est(b, 135.0f) + 40.0f, 1224.0f);
            BarFrac("anim-group.ms.msPrg.msBarF", 2020.0f, 3700.0f, 1360.0f,
                    top > 0 ? static_cast<float>(cnt < top ? cnt : top) / static_cast<float>(top) : 1.0f);
            for (int k = 0; k < 3; ++k) {
                const int goal = mf::MissionGoalM(m, id, k);
                const float x = 2020.0f + (top > 0 ? 1680.0f * static_cast<float>(goal) / static_cast<float>(top) : 0.0f);
                std::snprintf(p, sizeof p, "anim-group.ms.msPrg.msTk%d", k);
                if (uint64_t w = W(p)) { engine::widget::Pivot(w, x - 2.0f, 1344.0f); engine::widget::Alpha(w, cnt >= goal ? 1.0f : 0.47f); }
                std::snprintf(p, sizeof p, "anim-group.ms.msPrg.msTkLb%d", k);
                std::snprintf(b, sizeof b, "%d", goal); LitText(p, b, cnt >= goal); Piv(p, x - 100.0f, 1408.0f);
            }
            Ladder(false, id, cnt, reached, un, atk, sur, es, size, rep, m);
            if (rep > 0) std::snprintf(b, sizeof b, "NOTHING IS PAID BELOW TIER 1 - COMPLETED %d TIME%s BEFORE: GOALS ARE HIGHER", rep, rep == 1 ? "" : "S");
            else std::snprintf(b, sizeof b, "NOTHING IS PAID BELOW TIER 1");
            Txt("anim-group.ms.msPrg.msFoot", b);
        }

        // ---- cl13_msg for the mission tab -----------------------------------
        const char* MissionMsg(char* b, size_t n)
        {
            const mf::Meta& m = ms::MetaState();
            if (!m.ok) return "LOADING THE MISSIONS";
            if (MissionRunning()) return "";
            if (m.mi && mf::MissionValid(m.mi) && !g.msChosen) {
                std::snprintf(b, n, "MISSION RUNNING: %s", mf::MissionDefOf(m.mi).name);
                for (char* q = b + 17; *q; ++q) if (*q >= 'a' && *q <= 'z') *q = static_cast<char>(*q - 32);
                return b;
            }
            if (g.msN == 0 && !g.msChosen) return "NO MISSION TO CHOOSE RIGHT NOW - THE NEXT CLAN EVENT BRINGS ONE";
            return "";
        }

        // ---- render ----------------------------------------------------------
        void Fill()
        {
            // hide non-mission tabs (their rendering is ext-owned / not shipped)
            static const char* const kGrp[kNTab] = {
                "anim-group.ov", "anim-group.sv", "anim-group.rds", "anim-group.jrn", "anim-group.ms" };
            for (int k = 0; k < kNTab; ++k) Vis(kGrp[k], k == g.tab);

            Header();
            nrui::DrawTabs(g.tab, g.hvTab);

            bool show = true;
            char msg[160] = {};
            if (g.tab == cp::T_MS) {
                RefillMsRows();
                show = ms::HaveMeta();   // cl13_have(T_MS): meta_get().ok
                if (!show) { std::snprintf(msg, sizeof msg, "%s", Tr("LOADING THE MISSIONS")); show = false; }
                else {
                    char mbuf[160] = {};
                    const char* mm = MissionMsg(mbuf, sizeof mbuf);
                    std::snprintf(msg, sizeof msg, "%s", mm);
                    show = (msg[0] == 0);   // ext `show = !msg[0]`
                }
            }
            Txt("anim-group.ldTx", msg); Vis("anim-group.ldTx", msg[0] != 0);
            BuildPrompts(show);

            if (!show) return;
            if (g.tab == cp::T_MS) FillMissionTab();
            // other tabs: no native rendering (ext-owned / widget JSON deferred)
        }

        // ---- input edges -----------------------------------------------------
        bool Edge(const char* cmd, bool& held)
        {
            return engine::menu_input::CommandEdge(SID(cmd), held);
        }
        bool Rep(const char* cmd, bool& held, uint64_t& next)
        {
            return engine::menu_input::CommandRepeat(SID(cmd), held, next, g.now);
        }

    } // namespace

    // ---- public --------------------------------------------------------------

    void Reset()
    {
        g = Runtime{};
        nrui::SetClanGo(&Go);
    }

    bool Active() { return g.up && IsTop() && !Disabled(); }
    int  Tab() { return g.tab; }
    bool PickLocked() { return PickLockedNow(); }
    int  MissionRows() { return g.msN; }

    void SetTab(int tab, const char* why)
    {
        (void)why;
        if (!Disabled()) SetTabCore(tab, g.now);
    }

    void Go(int tab, const char* why)   // nrui::Go for tabs 0..4 -> here
    {
        if (tab < 0) return;
        if (tab < kNTab) { SetTab(tab, why); return; }
        // extension tabs are driven by nrui itself; nothing to do here
    }

    void Push(int tab)
    {
        if (Disabled()) return;
        const uint64_t id = PageId();
        if (!id) return;                       // fail closed if the page id is 0
        if (MENU2::IS_PAGE_ON_STACK(MenuStack::hudMenuStack, id)) return;  // adopt
        cp::SetTab(WrapTab(tab));
        MENU2::PUSH_PAGE(MenuStack::hudMenuStack, "to1/clan13");
        g.ownPush = true;
    }

    void Push()
    {
        Push(ms::PickDue() ? cp::T_MS : cp::T_OV);
    }

    void DenyClose()
    {
        PickLockedDeny(g.now);
    }

    void Tick(uint64_t now)
    {
        g.now = now;
        nrui::SetClanGo(&Go);
        if (Disabled()) {
            if (g.up) { g.up = false; g.wasOnStack = false; }
            return;
        }

        const uint64_t id = PageId();
        if (!id) return;                       // fail closed: no to1/clan13 page

        const bool onStack = MENU2::IS_PAGE_ON_STACK(MenuStack::hudMenuStack, id);
        const bool top = MENU2::GET_TOP_PAGE_IN_STACK(MenuStack::hudMenuStack) == id;

        if (onStack && !g.up) {                // enter / adopt
            g.up = true; g.closing = false; g.dirty = true;
            g.enterMs = now; g.prevTab = -1;
            g.hSel = g.hBack = g.hEsc = g.hPrev = g.hNext = true;
            g.hQ = g.hE = g.hUp = g.hDown = g.hLeft = g.hRight = true;
            g.hvTab = g.hvPb = g.hvR = g.hvC = -1;
            g.msChosen = false; g.msTries = 0; g.msN = 0;
            g.msPollAt = 0; g.clickF = 0;
            // a native push or an ext push may have set the tab already;
            // cp::Tab()==-1 means the legacy cycle, keep our current tab
            const int want = cp::Tab();
            if (want >= 0 && want < kNTab) g.tab = want;
            cp::SetTab(g.tab);
            if (ms::PickDue()) { g.tab = cp::T_MS; cp::SetTab(cp::T_MS); }
            RefillMsRows();
        }

        if (g.up && !onStack) {                // left the page
            cp::SaveSeen();
            g.up = false; g.wasOnStack = false; g.closing = false; g.ownPush = false;
            return;
        }

        g.wasOnStack = onStack;
        if (!g.up) return;
        if (!top) return;                      // a child page is on top; don't steal input
        if (g.closing) return;

        ++g.frame;
        cp::Tick();                            // shared 0xB6/0xB7 data
        MetaPollTick();
        PickRetryTick();
        RefillMsRows();

        // ---- input ----------------------------------------------------------
        const bool sel = Edge("menu-select", g.hSel);
        const bool back = Edge("menu-back", g.hBack);
        const bool escNow = engine::window::KeyDown(VK_ESCAPE);
        const bool esc = escNow && !g.hEsc; g.hEsc = escNow;
        bool up = Rep("menu-up", g.hUp, g.tUp);
        bool down = Rep("menu-down", g.hDown, g.tDown);
        bool left = Rep("menu-left", g.hLeft, g.tLeft);
        bool right = Rep("menu-right", g.hRight, g.tRight);
        const int wn = engine::menu_input::WheelNotches();
        const bool click = engine::menu_input::ClickEdge();

        // Q / E keys + pad bumpers, one step per frame
        const bool qNow = engine::window::KeyDown('Q');
        const bool eNow = engine::window::KeyDown('E');
        bool tabL = (qNow && !g.hQ) || Edge("menu-prev-tab", g.hPrev);
        bool tabR = (eNow && !g.hE) || Edge("menu-next-tab", g.hNext);
        g.hQ = qNow; g.hE = eNow;

        g.hvTab = nrui::TabHover();
        g.hvPb = nrui::PromptHover();
        // (row hover is a render-side concern; native scan is inert without widgets)

        const bool locked = PickLockedNow();
        const int hvPbN = g.hvPb;
        const int pa = (click && hvPbN >= 0 && hvPbN < g.npa) ? g.pa[hvPbN] : C13A_NONE;

        bool clickActed = false;
        if (pa) clickActed = true;

        // ---- pick-locked UI (build-202 R-5S9F) ------------------------------
        if ((back || esc || pa == C13A_BACK) && locked) {
            PickLockedDeny(now);
            // swallow the keys: cannot leave while a pick is due
            up = down = left = right = false;
            tabL = tabR = false;
        } else if (back || esc || pa == C13A_BACK) {
            // close: only pop what we pushed; menu-back pops itself
            cp::SaveSeen();
            if (!back && g.ownPush && IsTop()) {   // Esc / BACK click
                DC::Call<"menu2-pop-page">(MenuStack::hudMenuStack, 0);
            }
            g.closing = true; g.dirty = true;
            return;
        }

        // ---- movement -------------------------------------------------------
        const int t = g.tab;
        if (up) GridStep(t, -1, 0);
        if (down) GridStep(t, 1, 0);
        if (left) GridStep(t, 0, -1);
        if (right) GridStep(t, 0, 1);
        for (int k = 0, n = wn < 0 ? -wn : wn; k < n; ++k) GridStep(t, wn > 0 ? -1 : 1, 0);

        // ---- tabs -----------------------------------------------------------
        if (tabL) { SetTabCore(g.tab - 1, now); }
        else if (tabR) { SetTabCore(g.tab + 1, now); }
        if (pa == C13A_TABS) SetTabCore(g.tab + 1, now);
        if (pa == C13A_PICK) PickSend("SELECT clicked");

        // ---- select ---------------------------------------------------------
        bool selEff = sel;
        if (clickActed) selEff = false;
        if (g.clickF && (g.frame - g.clickF) <= 8) selEff = false;   // a click already acted

        if (pa) g.clickF = g.frame;
        if (click && !clickActed) {
            if (g.hvTab >= 0) { nrui::Go(g.hvTab, "tab clicked"); g.clickF = g.frame; selEff = false; }
            else if (g.hvTab == -2) { SetTabCore(g.tab - 1, now); g.clickF = g.frame; selEff = false; }
            else if (g.hvTab == -3) { SetTabCore(g.tab + 1, now); g.clickF = g.frame; selEff = false; }
        }
        if (selEff && g.tab == cp::T_MS) PickSend("select");
        else if (selEff && g.tab == cp::T_OV) { /* journal hand-off is ext-owned */ }

        // ---- render ---------------------------------------------------------
        if (g.dirty || (g.frame % 90) == 0) { g.dirty = false; Fill(); }
    }

} // namespace net::clan::pageui
