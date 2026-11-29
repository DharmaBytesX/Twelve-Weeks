// Native port of tools/ext/clancard.c: the spawn-only perk-pop card and the
// ESC-menu CLAN NEWS rows. Widget handles come from engine::widget (0 when the
// private GUI pak is absent, which is the ext's "no widgets -> toast" signal);
// no detours, no raw text hooks and no duplicate chat-pause ownership.

#include "clancard.hpp"
#include "clanperk.hpp"

#include "log.hpp"          // TO1_LOG / SID / AUDIO must precede engine/script.hpp
#include "boot.hpp"
#include "engine/exe_side.hpp"
#include "engine/flag.hpp"
#include "engine/frame.hpp"
#include "engine/locale.hpp"
#include "engine/script.hpp"
#include "engine/widget.hpp"
#include "net/chat/chat.hpp"
#include "net/match/downed-state.hpp"
#include "net/match/match-liveness.hpp"
#include "net/online/clan-state.hpp"
#include "net/ui/net-gui2.hpp"

#include <windows.h>

#include <cmath>
#include <cstdio>
#include <cstring>

namespace net::clan::card {

    namespace {

        using namespace core;

        // ext clancard.c's PW_* / CC_* constants (the widget leaf order is kLeaf).
        constexpr int kPwRow = 0, kPwBand = 1, kPwBig = 2, kPwPt = 3, kPwTx = 4, kPwSb = 5;
        constexpr int kPwN = 6;
        constexpr float kTxX = kPopX + 380.0f - 30.0f;   // CC_PT_X + CC_PT_U - 30
        constexpr float kTxY = 260.0f - 80.0f - 50.0f;   // CC_TX_Y
        constexpr float kSbY = 260.0f - 15.0f - 22.0f;   // CC_SB_Y

        struct Runtime {
            Card queue[kQN];
            int  qn = 0;
            Card cur;
            uint64_t w[kPwN]{};
            uint64_t page = 0, t0 = 0, until = 0, setFrame = 0;
            int  st = 0;                 // 0 idle, 1 written (one frame), 2 shown
            float la[kPwN]{};
            bool pauseUp = false, waited = false;
            uint64_t pauseGroup = 0, pauseAt = 0;
            uint32_t pauseHash = 0;
        } g;

        bool PopEnabled() { return engine::flag::Absent("t2r-no-clan-card.txt"); }
        bool StatusEnabled() { return engine::flag::Absent("t2r-no-clan-status.txt"); }
        bool PortraitsEnabled() { return engine::flag::Present("t2r-clan-portraits.txt"); }

        bool Resolve()
        {
            static uint64_t lastTry = 0;
            const uint64_t now = GetTickCount64();
            const uint64_t page = engine::widget::TopPage();
            if (!page)
                return false;
            if (page == g.page && g.w[kPwRow])
                return true;
            if (lastTry && now - lastTry < 1000)
                return false;
            lastTry = now;
            std::memset(g.w, 0, sizeof g.w);
            g.page = 0;
            char path[96];
            for (int i = 0; i < kPwN; ++i) {
                const char* leaf = kLeaf[i];
                if (leaf)
                    std::snprintf(path, sizeof path, "perkPop.perkPopRow.%s", leaf);
                else
                    std::snprintf(path, sizeof path, "perkPop.perkPopRow");
                g.w[i] = engine::widget::Hud(path);
                if (!g.w[i]) {
                    TO1_LOG("[CARD] %s not in hud-root (older gui2-widgets.pak) - perk pops keep the toast\n", path);
                    std::memset(g.w, 0, sizeof g.w);
                    return false;
                }
            }
            g.page = page;
            TO1_LOG("[CARD] perkPop widgets found (page %llx) - perk pop card on\n",
                    static_cast<unsigned long long>(page));
            return true;
        }

        float CardScale()
        {
            float scale = kScale;
            FILE* f = engine::exe_side::Open("t2r-clan-card-scale.txt", "r");
            if (f) {
                float v = 0.0f;
                if (std::fscanf(f, "%f", &v) == 1 && v >= 0.2f && v <= 1.5f)
                    scale = v;
                std::fclose(f);
            }
            return scale;
        }

        void Apply(int i, float a)
        {
            if (net::gui2::MenuUp())
                a = 0.0f;                 // the card keeps its timeline under a menu
            if (std::fabs(a - g.la[i]) > 0.01f) {
                engine::widget::Alpha(g.w[i], a);
                g.la[i] = a;
            }
        }

        void Start(const Card& c, uint64_t now)
        {
            char line[260], sub[96];
            const bool pl = engine::locale::IsPolish();
            CardText(line, sizeof line, c, pl);
            CardSub(sub, sizeof sub, c, pl, net::clan::HaveState()
                    && net::clan::Get().fac == 2);
            engine::widget::SetText(g.w[kPwTx], line);
            engine::widget::SetText(g.w[kPwSb], sub);
            engine::widget::SetImage(g.w[kPwBig], kIcon[PerkIndex(c.icon)]);

            bool portrait = c.pic[0] && PortraitsEnabled();
            if (portrait) {
                char pp[96];
                std::snprintf(pp, sizeof pp, "streaming/t2r/icons/c13p-%s.png", c.pic);
                engine::widget::SetImage(g.w[kPwPt], pp);
            } else if (PortraitsEnabled() && net::clan::HaveState()
                       && net::clan::Get().fac >= 1 && net::clan::Get().fac <= 2) {
                char pp[96];
                std::snprintf(pp, sizeof pp, "streaming/t2r/portraits/%c/%c/%d_happy.png",
                              net::clan::Get().fac == 2 ? 'S' : 'W',
                              c.female ? 'f' : 'm', c.look & 3);
                engine::widget::SetImage(g.w[kPwPt], pp);
                portrait = true;
            }
            for (int i = 0; i < kPwN; ++i) {
                engine::widget::Alpha(g.w[i], 0.0f);
                g.la[i] = 0.0f;
                engine::widget::Visible(g.w[i], i == kPwPt ? portrait : true);
            }
            engine::widget::Alpha(g.w[kPwRow], 0.0f);
            engine::widget::Visible(g.w[kPwRow], false);
            engine::widget::Pivot(g.w[kPwRow], kPopX - 240.0f, kPopY);
            const float scale = CardScale();
            engine::widget::Scale(g.w[kPwRow], scale, scale);
            TO1_LOG("[CARD] show \"%s\" / \"%s\"%s\n", line, sub,
                    portrait ? " (portrait)" : "");
            g.cur = c;
            g.st = 1;
            g.setFrame = engine::frame::Count();
            (void)now;
        }

        void End()
        {
            engine::widget::Alpha(g.w[kPwRow], 0.0f);
            engine::widget::Visible(g.w[kPwRow], false);
            g.st = 0;
        }

        void Drive(uint64_t now)
        {
            const PopFrame f = core::Animate(now - g.t0, g.until - g.t0);
            if (f.done) {
                End();
                return;
            }
            Apply(kPwRow, f.master);
            if (f.master > 0.0f)
                engine::widget::Visible(g.w[kPwRow], true);
            engine::widget::Pivot(g.w[kPwRow], f.x, f.y);
            Apply(kPwBand, f.band);
            Apply(kPwPt, f.portrait);
            engine::widget::Pivot(g.w[kPwTx], kTxX + f.textDx, kTxY);
            Apply(kPwTx, f.text);
            engine::widget::Pivot(g.w[kPwSb], kTxX + f.subDx, kSbY);
            Apply(kPwSb, f.sub);
            Apply(kPwBig, f.icon);
        }

        void PauseTick(uint64_t now)
        {
            const uint64_t group = engine::widget::Page("anim-group.pauseStatus");
            g.pauseUp = group != 0;
            if (!group) {
                if (g.pauseGroup)
                    TO1_LOG("[CARD] pause menu closed\n");
                g.pauseGroup = 0;
                g.pauseHash = 0;
                return;
            }
            // ch_pause_owns(): when the chat block sits in the CLAN NEWS slot the
            // status rows hide and stay quiet; this owner never fights it.
            if (net::chat::PauseOwns()) {
                if (g.pauseGroup != group) {
                    g.pauseGroup = group;
                    g.pauseHash = 0;
                    engine::widget::Visible(group, false);
                    TO1_LOG("[CARD] pause menu - CLAN NEWS gives its place to the chat\n");
                }
                return;
            }
            const Status& st = StatusEnabled() ? net::clan::Status() : Status{};
            const bool pl = engine::locale::IsPolish();
            char rows[kEvMax][120];
            int n = st.n > kEvMax ? kEvMax : st.n;
            const char* rp[kEvMax];
            for (int i = 0; i < n; ++i) {
                PauseRow(rows[i], sizeof rows[i], st.e[i].code, st.e[i].name,
                         st.e[i].female, pl);
                rp[i] = rows[i];
            }
            for (int i = n; i < kEvMax; ++i)
                rp[i] = "";
            const uint32_t hash = RowHash(rp, kEvMax);
            if (g.pauseGroup == group && hash == g.pauseHash && now - g.pauseAt < 3000)
                return;
            if (g.pauseGroup != group)
                TO1_LOG("[CARD] pause menu list - %d update(s)\n", n);
            g.pauseGroup = group;
            g.pauseHash = hash;
            g.pauseAt = now;
            if (!n) {
                engine::widget::Visible(group, false);
                return;
            }
            for (int i = 0; i < kEvMax; ++i) {
                char p[48];
                std::snprintf(p, sizeof p, "anim-group.pauseStatus.pst%d", i);
                engine::widget::SetText(engine::widget::Page(p), rp[i]);
            }
            engine::widget::Visible(group, true);
        }

    } // namespace

    int Show(const core::Card& c, bool spawnMoment)
    {
        if (boot::ExtLoaded())
            return 0;
        if (!core::Allowed(c.kind, net::match::liveness::Live(), spawnMoment))
            return 2;
        if (!PopEnabled() || !Resolve())
            return 0;
        for (int i = 0; i < g.qn; ++i)
            if (g.queue[i].icon == c.icon && !std::strcmp(g.queue[i].name, c.name))
                return 1;
        if (g.qn >= kQN) {
            std::memmove(g.queue, g.queue + 1, sizeof g.queue[0] * (kQN - 1));
            g.qn = kQN - 1;
        }
        g.queue[g.qn++] = c;
        TO1_LOG("[CARD] perk pop queued: perk %d from \"%s\" (head %d, %s)\n",
                c.icon, c.name, c.look, c.female ? "f" : "m");
        return 1;
    }

    bool Busy() { return !boot::ExtLoaded() && (g.qn != 0 || g.st != 0); }

    void Tick(uint64_t now)
    {
        if (boot::ExtLoaded())
            return;
        if (!net::match::liveness::Live()) {
            g.qn = 0;
            g.st = 0;
            g.waited = false;
            g.page = 0;
            return;
        }
        // Perf: the pauseStatus path walk only pays off on / around the ESC menu.
        if (!(engine::frame::Count() % 20) && (g.pauseUp || net::gui2::MenuUp()))
            PauseTick(now);

        const uint64_t page = engine::widget::TopPage();
        if (g.st && page != g.page)
            g.st = 0;
        if (!g.st) {
            if (!g.qn)
                return;
            // The card shares its HUD lane with the buy hint (no native producer
            // in this port, so that one is simply absent) and never draws over
            // a menu or a downed / dying player.
            if (net::gui2::MenuUp() || net::match::downed::IsDown()
                || net::match::downed::LocalDying()) {
                if (!g.waited)
                    TO1_LOG("[CARD] card waits for the HUD lane to clear\n");
                g.waited = true;
                return;
            }
            if (!Resolve()) {
                g.qn = 0;
                return;
            }
            g.waited = false;
            const Card c = g.queue[0];
            std::memmove(g.queue, g.queue + 1, sizeof g.queue[0] * static_cast<size_t>(--g.qn));
            Start(c, now);
            return;
        }
        if (g.st == 1) {
            if (engine::frame::Count() <= g.setFrame)
                return;
            g.st = 2;
            g.t0 = now;
            g.until = now + kSlideMs + kHoldMs;
            perk::CardStarted(g.cur.icon - 1, g.cur.female != 0);
        }
        Drive(now);
    }

    void Reset()
    {
        g = Runtime{};
    }

} // namespace net::clan::card
