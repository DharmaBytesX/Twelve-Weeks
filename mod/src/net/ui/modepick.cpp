#include "modepick.hpp"

#include "log.hpp"                  // TO1_LOG must precede engine/script.hpp
#include "engine/flag.hpp"
#include "engine/menu-input.hpp"
#include "engine/script.hpp"        // MENU2 / AUDIO
#include "engine/widget.hpp"
#include "net/base/net-account.hpp"
#include "net/match/match-liveness.hpp"
#include "net/online/daemon-rpc.hpp"
#include "net/protocol/net-protocol.hpp"
#include "sid/sid.hpp"

#include <winsock2.h>
#include <windows.h>

#include <cstring>

namespace net::ui::modepick {

    namespace {

        constexpr const char* kBox = "anim-group.modeBox";
        constexpr const char* kArrow = "anim-group.modeArrow";
        constexpr const char* kFindMatch = "anim-group.menuList.FindMatch";
        constexpr const char* kSearchPage = "to1/find-match-menu";
        constexpr const char* kPrivatePage = "to1/privlobby";
        constexpr uint64_t kTokenLen = 64;

        // What is happening in the box.
        enum Chosen { kNoPick = 0, kWaitingAck = 1, kAcked = 2 };

        struct State {
            // visibility
            bool open = false;
            bool shown = false;
            int  fadeDir = 0;               // 0 resting, 1 in, -1 out
            uint64_t fadeT0 = 0;
            uint64_t cycleMs = 0;           // sfx-cycle 150 ms floor

            // input edges (seed true so a key held on arrival does not fire)
            bool hSel = true, hBack = true, hLeft = true, hUp = true, hDown = true;

            // selection
            int sel = 0;
            int hover = -1;
            bool dirty = true;

            // daemon answer (op 0xBD)
            core::Reply reply{};

            // a pick being sent / acknowledged
            Chosen chosen = kNoPick;
            bool sent = false;
            int pick = 0;
            uint64_t chosenAt = 0;
            uint64_t pollAt = 0;
            uint64_t fillAt = 0;

            int mm = -1;                    // daemon mode of our match
            int queued = -1;                // mode of last search we started

            uint64_t lastBox = 0;
            uint64_t openFrame = 0;
            uint64_t frame = 0;
        };

        State g;

        PrivateOpenFn g_privateOpen = nullptr;
        bool (*g_privateOff)() = nullptr;
        bool (*g_partyMember)() = nullptr;
        void (*g_partyReadyPress)() = nullptr;
        bool (*g_steamConnected)() = nullptr;

        // ---- sidecars / external gates --------------------------------------

        bool Off() { return engine::flag::Present("t2r-no-modepick.txt"); }
        bool PrivateOff() { return g_privateOff ? g_privateOff() : engine::flag::Present("t2r-no-private.txt"); }
        bool Autofind() { return engine::flag::Present("t2r-test-autofind.txt"); }
        bool PartyMember() { return g_partyMember ? g_partyMember() : false; }
        bool SteamOk() { return !g_steamConnected || g_steamConnected(); }

        bool InMatch() { return net::match::liveness::Live(); }
        bool MainMenuTop() { return engine::widget::TopPage() == engine::widget::PageId("main-menu"); }

        // ---- widgets ---------------------------------------------------------

        void SetVisible(const char* path, bool on)
        {
            if (uint64_t w = engine::widget::Page(path)) engine::widget::Visible(w, on);
        }

        void SetText(const char* path, const char* text)
        {
            if (uint64_t w = engine::widget::Page(path)) engine::widget::SetText(w, text ? text : "");
        }

        void Show(bool on, bool /*anim*/)
        {
            g.shown = on;
            g.fadeDir = 0;              // fade timing is left to the page owner
            SetVisible(kBox, on);
            SetVisible(kArrow, on);
        }

        void CycleSfx(uint64_t now)
        {
            if (now - g.cycleMs < core::kSfxFloorMs) return;
            g.cycleMs = now;
            AUDIO::PLAY_SOUND(SID("sfx-cycle"));
        }

        bool Disabled(int k)
        {
            if (k == core::kMkPriv) return PrivateOff();
            return g.reply.have && g.reply.forced && (k != g.reply.mode || k >= core::kModeN);
        }

        // ---- daemon op 0xBC / 0xBD ------------------------------------------

        bool MkqAsk(uint8_t sub, uint8_t mode)
        {
            sockaddr_in addr{};
            if (!net::daemon::Addr(&addr) || !net::account::HaveToken()) return false;

            const char* token = net::account::Token();
            if (!token || std::strlen(token) != kTokenLen) return false;

            // request: [token64][sub][mode]
            uint8_t req[kTokenLen + 2];
            std::memcpy(req, token, kTokenLen);
            req[kTokenLen] = sub;
            req[kTokenLen + 1] = mode;

            // wire frame: [u16 len][op 0xBC][payload]
            uint8_t frame[3 + kTokenLen + 2];
            const int n = static_cast<int>(kTokenLen + 2 + 1);   // payload + op
            frame[0] = static_cast<uint8_t>(n);
            frame[1] = 0;
            frame[2] = core::kMkOp;
            std::memcpy(frame + 3, req, kTokenLen + 2);

            char reply[128];
            const int got = net::daemon::Rpc(addr, frame, n + 2, reply, sizeof reply - 1,
                                             2000, 2000, 2000, nullptr);

            const int len = got >= 3
                ? (static_cast<uint8_t>(reply[0]) | (static_cast<uint8_t>(reply[1]) << 8)) : 0;
            const bool ok = len >= 1 && got >= len + 2
                && static_cast<uint8_t>(reply[2]) == core::kMkRep && len < static_cast<int>(sizeof reply);

            if (!ok) return false;

            char text[128];
            std::memcpy(text, reply + 3, static_cast<size_t>(len - 1));
            text[len - 1] = 0;
            OnReply(text);
            return true;
        }

        // ---- page transitions ------------------------------------------------

        void Search()
        {
            // winmm's find-match page starts the search itself.
            MENU2::PUSH_PAGE(MenuStack::hudMenuStack, kSearchPage);
        }

        void OpenPrivate()
        {
            AUDIO::PLAY_SOUND(SID("sfx-select"));
            Close("private match", false);
            if (g_privateOpen) g_privateOpen("mode box");
            else MENU2::PUSH_PAGE(MenuStack::hudMenuStack, kPrivatePage);
        }

        // ---- widget fill -----------------------------------------------------

        void Fill()
        {
            char path[96];
            char count[48];

            for (int k = 0; k < core::kMkN; ++k) {
                const char* label = k < core::kModeN ? core::kModes[k].label
                                  : k == core::kMkPriv ? "PRIVATE MATCH" : "QUICK MATCH";

                std::snprintf(path, sizeof path, "anim-group.modeBox.modeRow%d.mpNm%d", k, k);
                SetText(path, label);

                // PRIVATE MATCH has no player count.
                if (k == core::kMkPriv) {
                    std::snprintf(path, sizeof path, "anim-group.modeBox.modeRow%d.mpCntG%d", k, k);
                    SetVisible(path, false);
                    continue;
                }

                std::snprintf(path, sizeof path,
                              "anim-group.modeBox.modeRow%d.mpCntG%d.mpCnt%d", k, k, k);
                std::snprintf(count, sizeof count, "%d", Q(k));
                SetText(path, g.reply.have ? count : "...");
            }
        }

    } // namespace

    // ---- injection seams -----------------------------------------------------

    void SetPrivateOpenFn(PrivateOpenFn fn) { g_privateOpen = fn; }
    void SetPrivateOffFn(bool (*fn)()) { g_privateOff = fn; }
    void SetPartyMemberFn(bool (*fn)()) { g_partyMember = fn; }
    void SetPartyReadyPressFn(void (*fn)()) { g_partyReadyPress = fn; }
    void SetSteamConnectedFn(bool (*fn)()) { g_steamConnected = fn; }

    // ---- queries -------------------------------------------------------------

    bool Open() { return g.open; }
    int Sel() { return g.sel; }
    int Mode() { return g.reply.mode; }
    bool Forced() { return g.reply.forced != 0; }
    bool AnyOk() { return g.reply.any != 0; }
    bool Have() { return g.reply.have != 0; }
    int Queued() { return g.queued; }
    int Mm() { return g.mm; }

    int Q(int k)
    {
        if (k >= 0 && k < core::kModeN) return g.reply.q[k];
        return g.reply.qa;   // QUICK MATCH: everyone searching
    }

    // ---- replies / picks -----------------------------------------------------

    void OnReply(const char* text)
    {
        core::Reply r;
        core::ParseReply(text, r);
        if (r.mm >= 0) g.mm = r.mm;
        if (r.have) { g.reply = r; g.dirty = true; }
        if (g.chosen == kWaitingAck && g.sent) g.chosen = kAcked;
    }

    void Close(const char* /*why*/, bool /*refocus*/)
    {
        g.open = false;
        g.chosen = kNoPick;
        g.sent = false;
        Show(false, true);
    }

    void Pick(int k)
    {
        if (k < 0 || k >= core::kMkN || Disabled(k)) return;
        if (k == core::kMkPriv) { OpenPrivate(); return; }

        g.chosen = kWaitingAck;
        g.sent = false;
        g.chosenAt = ::GetTickCount64();
        g.pick = k;
        AUDIO::PLAY_SOUND(SID("sfx-select"));
        Show(false, true);
    }

    void Reset() { g = State{}; }

    // ---- per-frame -----------------------------------------------------------

    void TickClosed(bool sel, bool click, uint64_t now);
    void TickOpen(bool sel, bool back, bool left, bool up, bool down, bool click, uint64_t now);
    void TickChosen(uint64_t now);

    void Tick(uint64_t now)
    {
        ++g.frame;

        // The box lives only on the main menu with no match.
        if (InMatch() || !MainMenuTop()) {
            if (g.open) { g.open = false; g.chosen = kNoPick; g.sent = false; }
            Show(false, false);
            return;
        }

        // The page's widgets may be built a frame late.
        const uint64_t box = engine::widget::Page(kBox);
        if (!box) return;

        // A fresh page instance: closed, edges seeded as held.
        if (box != g.lastBox) {
            g.lastBox = box;
            g.open = false;
            g.chosen = kNoPick;
            g.hSel = g.hBack = g.hLeft = g.hUp = g.hDown = true;
            Show(false, false);
        }

        // input edges
        const bool sel = engine::menu_input::CommandEdge(SID("menu-select"), g.hSel);
        const bool back = engine::menu_input::CommandEdge(SID("menu-back"), g.hBack);
        const bool left = engine::menu_input::CommandEdge(SID("menu-left"), g.hLeft);
        const bool up = engine::menu_input::CommandEdge(SID("menu-up"), g.hUp);
        const bool down = engine::menu_input::CommandEdge(SID("menu-down"), g.hDown);
        const bool click = engine::menu_input::ClickEdge();

        if (!g.open) {
            TickClosed(sel, click, now);
            return;
        }

        TickOpen(sel, back, left, up, down, click, now);
    }

    // box closed: FIND MATCH -> open / party / search
    void TickClosed(bool sel, bool click, uint64_t now)
    {
        if (g.shown) Show(false, false);

        // a select counts only on the focused FIND MATCH row; a click on it counts too
        const uint64_t findMatch = engine::widget::Page(kFindMatch);
        const bool fmFocused = engine::widget::MouseOver(findMatch, true);
        if (!((sel || click) && fmFocused)) return;

        if (!SteamOk()) return;

        if (PartyMember()) {
            // party member's FIND MATCH is READY UP / UNREADY, not a search
            AUDIO::PLAY_SOUND(SID("sfx-select"));
            if (g_partyReadyPress) g_partyReadyPress();
            return;
        }

        if (Off() || Autofind()) {
            AUDIO::PLAY_SOUND(SID("sfx-select"));
            Search();
            return;
        }

        g.open = true;
        g.openFrame = g.frame;
        g.dirty = true;
        g.chosen = kNoPick;
        g.sent = false;
        g.pollAt = 0;
        g.hover = -1;
        g.sel = g.reply.mode >= 0 && g.reply.mode < core::kMkPriv ? g.reply.mode : 0;

        Fill();
        Show(true, true);
        AUDIO::PLAY_SOUND(SID("sfx-open"));
        (void)now;
    }

    // box open: move / pick / poll / fill
    void TickOpen(bool sel, bool back, bool left, bool up, bool down, bool click, uint64_t now)
    {
        // the press that opened it does not act
        if (g.frame <= g.openFrame + 1) return;

        if (g.chosen != kNoPick) { TickChosen(now); return; }

        if (back || left) { CycleSfx(now); Close(back ? "back" : "left", true); return; }

        if (up) {
            for (int k = g.sel - 1; k >= 0; --k)
                if (!Disabled(k)) { g.sel = k; CycleSfx(now); break; }
        }
        if (down) {
            for (int k = g.sel + 1; k < core::kMkN; ++k)
                if (!Disabled(k)) { g.sel = k; CycleSfx(now); break; }
        }

        // click picks (hover seam `mpHit` inert without widgets); select not mouse
        if (click && !sel) { Pick(g.sel); return; }
        if (sel && !engine::menu_input::SelectIsMouse()) { Pick(g.sel); return; }

        // poll live search counts (op 0xBC sub 0 -> 0xBD)
        if (now >= g.pollAt && MkqAsk(0, 0)) g.pollAt = now + core::kPollMs;

        if (g.dirty || now - g.fillAt > 500) { g.dirty = false; g.fillAt = now; Fill(); }
    }

    // a pick: send op 0xBC sub 1, wait for ack up to kAckMs, then search
    void TickChosen(uint64_t now)
    {
        if (g.chosen == kWaitingAck && !g.sent) {
            // QUICK MATCH needs daemon `any=1`; an old daemon falls back to mode 0
            if (g.pick >= core::kModeN && !AnyOk()) g.pick = 0;
            const uint8_t mode = static_cast<uint8_t>(g.pick >= core::kModeN ? core::kMkAny : g.pick);
            if (MkqAsk(1, mode)) g.sent = true;
        }

        if (g.chosen == kAcked || now - g.chosenAt > core::kAckMs) {
            g.queued = g.pick;
            g.mm = -1;
            g.chosen = kNoPick;
            Close("picked", false);
            Search();
        }
    }

} // namespace net::ui::modepick
