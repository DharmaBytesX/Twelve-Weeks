// Native port of tools/ext/friends13.c -> the in-game FRIENDS / PARTY panel.
// The ext module is the behavioural reference; this is native C++ in the mod's idiom.

#include "friends13.hpp"

#include <winsock2.h>
#include <windows.h>

#include "log.hpp"          // TO1_LOG must precede engine/script.hpp (it uses it in a template)
#include "net-protocol.hpp"
#include "engine/exe_side.hpp"
#include "engine/flag.hpp"
#include "engine/frame.hpp"
#include "engine/locale.hpp"
#include "engine/lobby.hpp"
#include "engine/menu-input.hpp"
#include "engine/script.hpp"
#include "engine/text-input.hpp"
#include "engine/widget.hpp"
#include "engine/window.hpp"
#include "daemon-rpc.hpp"
#include "net-account.hpp"
#include "net-gui2.hpp"
#include "net-matchmaking.hpp"
#include "chat/chat-core.hpp"
#include "net/chat/chat.hpp"
#include "loader/boot.hpp"
#include "net/match/match-liveness.hpp"
#include "net/online/clan-state.hpp"
#include "net/online/requeue.hpp"
#include "net/ui/settext-core.hpp"
#include "net/ui/settext-hook.hpp"
#include "net/ui/postmatch-screens.hpp"
#include "notify.hpp"
#include "notice.hpp"
#include "friends-state.hpp"
#include "lobby-rows-core.hpp"
#include "rank-badge.hpp"
#include "search-rows.hpp"
#include "search-rows-core.hpp"

#include <atomic>
#include <cmath>
#include <cstdio>
#include <cstring>

namespace net::friends13 {

    namespace {

        using social::Action;
        using social::Row;
        using social::RowKind;
        using social::State;
        namespace lcore = net::social::lobby_rows::core;
        namespace scrcore = net::social::search_rows::core;
        namespace search_rows = net::social::search_rows;

        constexpr int    kLeftRows = 6;
        constexpr int    kRightRows = 7;
        constexpr int    kMsgRows = 5;          // ext FM_NV: conversation tiles on screen
        constexpr int    kQuickN = 4;           // ext FM_NQ
        constexpr int    kToastN = 6;
        constexpr size_t kTokenLen = 64;
        constexpr size_t kArgMax = 480;         // ext FR_ARGMAX (S_MSG = "<id>\n<text>")
        constexpr size_t kMsgArg = 420;         // ext FM_MSG_ARG (the daemon's text cap)
        constexpr size_t kRepCap = 60000;       // ext: state + up to 24000 bytes of thread
        constexpr size_t kThreadAllowance = 24000;
        constexpr size_t kReqLen = 64 + 3 + kArgMax;
        constexpr int    kSubMsg = 13;          // S_MSG (not in social::Action)
        constexpr uint8_t kSubChat = static_cast<uint8_t>(NetDaemonChatSub::kSay); // S_CHAT, sub 14
        constexpr uint8_t kOpReq = static_cast<uint8_t>(NetDaemonOp::kFriendsRequest);
        constexpr uint8_t kOpRep = static_cast<uint8_t>(NetDaemonOp::kFriendsReply);
        constexpr uint64_t kFlagMs = 5000;
        constexpr uint64_t kActionCoolMs = 600;
        constexpr uint64_t kOpenCoolMs = 1200;
        constexpr uint64_t kAutoWindowMs = 8000;
        constexpr uint64_t kFakeSearchMs = 9000;
        constexpr float    kRankRes46 = 120.0f;   // ext RKB_RES46 (reserved badge width before a 46 pt name)
        constexpr float    kNamePivotX = 36.0f;   // authored pivot of a row's name widget
        constexpr float    kNamePivotY = 40.0f;

        enum ToastKind { kToastRequest, kToastInvite, kToastGood, kToastBad, kToastInfo };

        struct ToastItem {
            int kind = kToastInfo;
            char id[40]{};
            char name[36]{};
            char text[160]{};
            float secs = 0.0f;
            uint64_t readyAt = 0;
        };

        struct NetState {
            bool  have = false;
            int   ver = 0;
            int   fails = 0, okOnce = 0;
            uint64_t nextPoll = 0, okAt = 0;
            bool  actPending = false;
            int   actSub = 0;
            bool  actInflight = false;
            char  actArg[64]{};
            Action actCode = Action::None;
            int   nfBefore = 0;
            uint64_t tseen[32]{};
            int   ntseen = 0;
            char  msg[200]{};
            uint64_t msgUntil = 0;
            int   lastNf = 0, lastNi = 0, lastNm = 0, lastNpi = 0;

            // Private messages (sub 13 / 14): a queued send, the awaited reply and
            // the open conversation's thread. All arrays are bounded.
            bool  sendPending = false, sendInflight = false, fetch = false;
            char  with[40]{};
            char  wname[40]{};
            uint64_t selMs = 0;
            int   heldAtParse = 0;
            int   nth = 0;
            bool  haveThread = false;
            social::ThreadLine thread[social::kMaxThread]{};
            int   qf = 0;
            char  sendArg[kMsgArg]{};
        };

        struct PanelState {
            bool up = false, closing = false, dirty = true, typing = false;
            int  col = 0, foc[3]{}, off[3]{};
            int  blen = 0, caret = 0;
            char buf[40]{};
            uint64_t enterMs = 0, closeMs = 0, typMs = 0, editMs = 0;
            uint64_t backFrame = 0;
            uint64_t bsMs = 0;              // build-202 R-J9TL: last typing-key / backspace stamp

            // MESSAGES editor: the SAME Owner::Friends gate as `buf` above; at most
            // one of `typing` and `msgTyping` is ever true.
            bool  msgTyping = false;
            char  msgBuf[kMsgArg]{};
            int   msgLen = 0, msgCaret = 0, msgChars = 0;
            uint64_t msgEditMs = 0;
        };

        // One MESSAGES list entry: recent conversations first, then other friends.
        struct MsgEntry {
            char id[40]{}, name[36]{}, status[12]{}, text[132]{};
            int me = 0, unread = 0;
        };
        constexpr int kMsgEntries = 64;
        MsgEntry g_msgEntries[kMsgEntries]{};
        int      g_msgN = 0;

        // Hover boxes of the MESSAGES tiles / chip row / typing line (canvas-local).
        int  g_hvMsgQ = -1;
        bool g_hvMsgField = false;
        float g_qx[kQuickN]{}, g_qw[kQuickN]{};

        // Typed message state carried across the engine's Backspace page re-push.
        struct MsgHeld {
            bool valid = false, typing = false;
            int  col = 1, foc[3]{}, off[3]{}, caret = 0, chars = 0, qf = 0;
            char with[40]{}, wname[40]{}, buf[kMsgArg]{};
            int  len = 0;
            uint64_t typMs = 0;
        } g_msgHeld;
        bool g_fromPause = false;

        struct ToastState {
            int st = 0;                    // 0 idle, 1 in, 2 hold, 3 out
            ToastItem it;
            uint64_t t0 = 0, tOut = 0, cool = 0;
            float leftMs = 0.0f, totalMs = 0.0f;
            uint64_t last = 0;
            int off = -1, missing = 0;
            uint64_t gw = 0;               // ext T13.gw: the card group's handle
            int qa = -1, qx = -1, qb = -1; // ext T13.qa/qx/qb: quantised write dedup
            float fy = 0.0f, fn = 0.0f;    // ext GuFade's tFillY / tFillN alpha
            int   qfy = -1, qfn = -1;      // ext GuFade's quantised write dedup
            uint64_t gfMs = 0;             // ext g_gfMs: GuFade's last tick
            bool  hud = false;             // ext g_ft_hud: in-match HUD copy vs menu card
        };

        // ext friends13.c FT_* (the toast card's keyframes). build-202: the
        // in-match HUD copy slides from the right at FT_HY; the menu card is
        // bottom centre FT_MX/FT_MY and rises from below. Authored widget
        // position is not used; FtPlace() writes the pivot every time it shows.
        constexpr float kFtX = 2480.0f, kFtHudY = 1500.0f;
        constexpr float kFtMx = 1155.0f, kFtMy = 1690.0f;   // build-202 FT_MX / FT_MY
        constexpr float kFtW = 1240.0f, kFtH = 180.0f;
        constexpr float kFtInMs = 260.0f, kFtOutMs = 220.0f;

        struct MenuHeld {
            bool sel = false, up = false, down = false, left = false, right = false;
            bool back = false, prev = false, next = false, act = false;
        };

        // ext fr_lobby_* dedup state: the engine / winmm rewrites the lobby rows
        // every frame while searching, so a repeated write can make a text stop
        // drawing. Top changes and a session reset force one fresh pass.
        struct LobbyDecorState {
            uint64_t top = 0;
            int      shown = 0;
            char     count[24]{};
            char     name[lcore::kRows][48]{};
            lcore::Tab    tab[lcore::kRows]{};
            bool          party[lcore::kRows]{};
            bool          leader[lcore::kRows]{};
            lcore::Ready  ready[lcore::kRows]{};
            lcore::Status status[lcore::kRows]{};
            bool          seat[lcore::kRows]{};
            char          header[net::ui::settext::core::kTextCap]{};
            char          rankName[lcore::kRows][48]{};
            bool          rankMe[lcore::kRows]{};
            int           rankRole = 0;
            uint64_t      rankAt = 0;
            bool          forced = true;
        };

        State          g_state;
        NetState       g_net;
        PanelState     g_panel;
        ToastState     g_toast;
        ToastItem      g_queue[kToastN];
        int            g_queueN = 0;

        std::atomic<int> g_busy{ 0 }, g_have{ 0 };
        std::atomic<int> g_repLen{ 0 };
        uint8_t        g_job[kReqLen]{};
        int            g_jobN = 0;
        char           g_rep[kRepCap + 16]{};
        char           g_tok[kTokenLen + 1]{};

        int            g_off = -1, g_offChk = 0;
        MenuHeld       g_held;
        bool           g_hSel = false, g_hUp = false, g_hDown = false;
        bool           g_hLeft = false, g_hRight = false, g_hBack = false;
        bool           g_hPrev = false, g_hNext = false, g_hAct = false;
        bool           g_hP = false, g_hPadNext = false;
        uint64_t       g_repUp = 0, g_repDown = 0;
        bool           g_keyCur[256]{}, g_keyPrev[256]{};
        uint64_t       g_autoPush = 0, g_openAt = 0, g_lastMemberPress = 0;
        bool           g_armedOpen = false;

        // Click-to-nav (ext F13.hv_col / hv_row / hv_back / hv_sel / hv_act and g_clickEdge).
        // The left-button edge is sampled every frame in Tick() -- even while the panel is
        // closed -- so a button held across the page opening never counts as a click. The
        // hover boxes are the ext's pinned friends13_widgets.py canvas geometry, read through
        // the native engine::window::CursorCanvas (ext UiCursorCanvas). t2r-no-mouse-nav.txt
        // opts the whole mouse path out, like engine::widget::MouseOver's gate.
        bool           g_lbHeld = false, g_click = false;
        uint64_t       g_clickFrame = 0;          // ext F13.click_f (drop the click's menu-select)
        int            g_hvCol = -1, g_hvRow = -1;
        bool           g_hvBack = false, g_hvSel = false, g_hvAct = false;

        struct RecentLine { char text[300]{}; uint64_t at = 0; };
        RecentLine     g_recent[8];
        int            g_recentN = 0;
        LobbyDecorState g_lobbyDecor;

        // ---- helpers ----------------------------------------------------------------
        const char* Tr(const char* en, const char* pl) { return social::Tr(en, pl); }

        uint64_t Now() { return GetTickCount64(); }

        bool Pl() { return engine::locale::IsPolish(); }

        // notice.c kind-'p' lines carrying a private message show at once (and ask
        // for the state immediately); requests / invites give way to their card.
        bool IsMessageLine(const char* t)
        {
            if (!t || !t[0]) return false;
            static const char* const kPrefix[] = {
                "MESSAGE FROM ", "WIADOMOŚĆ OD "
            };
            for (const char* p : kPrefix)
                if (!std::strncmp(t, p, std::strlen(p))) return true;
            return false;
        }

        void Sfx(const char* name) { AUDIO::PLAY_SOUND(SID(name)); }

        uint64_t PageId(const char* page);

        bool FeatureEnabled()
        {
            const uint64_t now = Now();
            if (g_off < 0 || now - g_offChk > kFlagMs) {
                g_offChk = now;
                const int o = engine::flag::Absent("t2r-no-ingame-friends.txt",
                    static_cast<int>(kFlagMs * 60 / 1000)) ? 0 : 1;
                if (g_off != o) {
                    g_off = o;
                    TO1_LOG("friendsui: in-game FRIENDS panel %s\n",
                        o ? "on" : "off (t2r-no-ingame-friends.txt)");
                }
            }
            return g_off == 0;
        }

        bool ToastCardEnabled()
        {
            if (g_toast.off < 0)
                g_toast.off = engine::flag::Absent("t2r-no-friend-toast.txt") ? 0 : 1;
            if (g_toast.off || g_toast.missing) return false;
            // The card lives in tools/features/friends13_widgets.py. Until those defs
            // are in the mod's pak the handle is 0: fall back to the plain toast path
            // exactly like the ext's t2r-no-friend-toast.txt does.
            const uint64_t top = engine::widget::TopPage();
            if (!g_toast.missing && (top == PageId("main-menu") || top == PageId("find-match-menu"))
                && !engine::widget::Page("anim-group.frToast")) {
                g_toast.missing = 1;
                TO1_LOG("friendsui: frToast widgets absent - plain toasts instead\n");
            }
            return !g_toast.missing;
        }

        // ext UiText / UiVisible / WScale on a page-relative path. A missing widget
        // resolves to 0 and every write is inert, which is the honest gate for the
        // widget definitions that live in tools/features/friends13_widgets.py.
        void UiText(const char* path, const char* text)
        {
            engine::widget::SetText(engine::widget::Page(path), text ? text : "");
        }
        void UiVisible(const char* path, bool on)
        {
            engine::widget::Visible(engine::widget::Page(path), on);
        }
        void UiAlpha(const char* path, float a)
        {
            engine::widget::Alpha(engine::widget::Page(path), a);
        }
        void Fit(const char* path, const char* text, float box, float pt)
        {
            const char* t = engine::locale::Translate(text ? text : "");
            const uint64_t w = engine::widget::Page(path);
            if (!w) return;
            engine::widget::SetText(w, t);
            float est = engine::widget::TextWidth(t, 1.0f) * pt;
            if (est <= 0.0f) est = 1.0f;
            float sc = est > box ? box / est : 1.0f;
            if (sc < 0.6f) sc = 0.6f;
            engine::widget::Scale(w, sc, sc);
        }

        uint64_t PageId(const char* page) { return engine::widget::PageId(page); }

        void PushPage(const char* page)
        {
            if (!MENU2::IS_PAGE_ON_STACK(MenuStack::hudMenuStack, PageId(page)))
                MENU2::PUSH_PAGE(MenuStack::hudMenuStack, page);
        }
        void PopPage()
        {
            DC::Call<"menu2-pop-page">(MenuStack::hudMenuStack, 0);
        }

        void SampleKeys()
        {
            for (int i = 0; i < 256; i++) {
                g_keyPrev[i] = g_keyCur[i];
                g_keyCur[i] = engine::text_input::Down(i);   // one shared sampler (native hooks when ext absent)
            }
        }
        bool KeyDown(int vk) { return g_keyCur[vk & 0xff]; }
        bool KeyEdge(int vk) { return g_keyCur[vk & 0xff] && !g_keyPrev[vk & 0xff]; }

        void SampleMenu()
        {
            MenuHeld h;
            h.sel   = DC::JOYPAD_COMMAND_ACTIVE(SID("menu-select"));
            h.up    = DC::JOYPAD_COMMAND_ACTIVE(SID("menu-up"));
            h.down  = DC::JOYPAD_COMMAND_ACTIVE(SID("menu-down"));
            h.left  = DC::JOYPAD_COMMAND_ACTIVE(SID("menu-left"));
            h.right = DC::JOYPAD_COMMAND_ACTIVE(SID("menu-right"));
            h.back  = DC::JOYPAD_COMMAND_ACTIVE(SID("menu-back"));
            h.prev  = DC::JOYPAD_COMMAND_ACTIVE(SID("menu-prev"));
            h.next  = DC::JOYPAD_COMMAND_ACTIVE(SID("menu-next"));
            h.act   = DC::JOYPAD_COMMAND_ACTIVE(SID("menu-action"));
            g_held = h;
        }
        bool MenuEdge(bool now, bool& held) { bool e = now && !held; held = now; return e; }

        // ext GuRep: menu edge + key repeat (400 ms then 110 ms).
        bool Repeat(bool down, bool& held, uint64_t& next, uint64_t now)
        {
            bool fire = false;
            if (down && !held) { fire = true; next = now + 400; }
            else if (down && held && now >= next) { fire = true; next = now + 110; }
            held = down;
            return fire;
        }

        // ---- plain / card toasts -----------------------------------------------------
        static float itMs(float secs) { return secs * 1000.0f; }

        void QueueAction(Action code, int sub, const char* arg);

        void PlainToast(const char* text, float secs)
        {
            if (!text || !text[0]) return;
            const float s = secs > 0.0f ? secs : 5.0f;
            if (!net::notify::Push(net::notify::NTF_SERVER, text, s))
                HUD::SHOW_NOTIFICATION(text, s, 1);
        }

        void FtPush(int kind, const char* id, const char* name, const char* text,
            float secs, uint64_t delayMs)
        {
            if (!ToastCardEnabled()) {
                if (kind == kToastGood || kind == kToastBad || kind == kToastInfo)
                    PlainToast(text, secs);
                return;
            }
            id = id ? id : "";
            name = name ? name : "";
            text = text ? text : "";
            for (int i = 0; i < g_queueN; i++)
                if (g_queue[i].kind == kind
                    && (id[0] ? !std::strcmp(g_queue[i].id, id)
                              : !std::strcmp(g_queue[i].text, text))) return;
            if (g_toast.st && g_toast.it.kind == kind
                && (id[0] ? !std::strcmp(g_toast.it.id, id)
                          : !std::strcmp(g_toast.it.text, text))) return;
            if (g_queueN >= kToastN) {
                int k = 0;
                for (int i = 0; i < g_queueN; i++)
                    if (g_queue[i].kind != kToastRequest && g_queue[i].kind != kToastInvite) {
                        k = i; break;
                    }
                std::memmove(g_queue + k, g_queue + k + 1,
                    static_cast<size_t>(g_queueN - k - 1) * sizeof(g_queue[0]));
                g_queueN--;
            }
            ToastItem& it = g_queue[g_queueN++];
            it = ToastItem{};
            it.kind = kind;
            std::snprintf(it.id, sizeof it.id, "%s", id);
            std::snprintf(it.name, sizeof it.name, "%s", name);
            std::snprintf(it.text, sizeof it.text, "%s", text);
            it.secs = secs;
            it.readyAt = Now() + delayMs;
        }

        bool FtActionable(int kind) { return kind == kToastRequest || kind == kToastInvite; }

        bool FtPending(const ToastItem& it)
        {
            if (!FtActionable(it.kind) || !g_net.have) return true;
            if (it.kind == kToastRequest) {
                for (int i = 0; i < g_state.ni; i++)
                    if (!std::strcmp(g_state.in[i].id, it.id)) return true;
            } else {
                for (int i = 0; i < g_state.npi; i++)
                    if (!std::strcmp(g_state.pinv[i].id, it.id)) return true;
            }
            return false;
        }

        // ext FtP: "anim-group.frToast.<leaf>" (a rotating static buffer like the
        // ext's 4-slot one; every caller consumes the returned pointer immediately).
        const char* FtP(const char* leaf)
        {
            static char b[4][64];
            static int n = 0;
            char* o = b[n++ & 3];
            std::snprintf(o, 64, "anim-group.frToast.%s", leaf);
            return o;
        }

        float FtEase(float k)
        {
            if (k < 0.0f) k = 0.0f;
            if (k > 1.0f) k = 1.0f;
            return 1.0f - (1.0f - k) * (1.0f - k) * (1.0f - k);
        }

        // ext FtCursor: the cursor relative to the card's RESTING place (its pivot
        // slides during the tween, but hover is measured against the final spot).
        bool FtCursor(float& rx, float& ry)
        {
            float cx = 0.0f, cy = 0.0f;
            if (g_toast.hud || !engine::window::CursorCanvas(&cx, &cy)) return false;   // no cursor on the HUD copy
            rx = cx - (g_toast.hud ? kFtX : kFtMx);
            ry = cy - (g_toast.hud ? kFtHudY : kFtMy);
            return true;
        }

        // build-202 ft_place: d = slide offset (0 = resting). HUD copy slides
        // from the right at kFtX/kFtHudY; menu card rises from below at kFtMx/kFtMy.
        void FtPlace(uint64_t gw, float d)
        {
            if (!gw) return;
            if (g_toast.hud) engine::widget::Pivot(gw, kFtX + d, kFtHudY);
            else engine::widget::Pivot(gw, kFtMx, kFtMy + d * 0.5f);
        }

        // ext FtFill: fill every leaf of the card once (on show / page rebuild).
        // The widget leaves are tKick / tName / tSub / tInfo / tAc0..4 / tIc /
        // tKe[YN] / tKt[YN] / tLb[YN] / tMore / tBar (friends13_widgets.py).
        void FtCardFill()
        {
            if (!g_toast.st) return;
            const ToastItem& it = g_toast.it;
            const bool act = FtActionable(it.kind);
            for (int k = 0; k < 5; k++) {
                char l[8];
                std::snprintf(l, sizeof l, "tAc%d", k);
                UiVisible(FtP(l), k == it.kind);
            }
            const char* icon = it.kind == kToastRequest
                ? "streaming/t2r/icons/notify-revive.png"
                : it.kind == kToastBad ? "streaming/t2r/icons/notify-warn.png"
                : "streaming/t2r/icons/notify-info.png";
            engine::widget::SetImage(engine::widget::Page(FtP("tIc")), icon);
            UiText(FtP("tKick"), it.kind == kToastRequest
                ? Tr("FRIEND REQUEST", "ZAPROSZENIE DO ZNAJOMYCH")
                : it.kind == kToastInvite ? Tr("PARTY INVITE", "ZAPROSZENIE DO GRUPY")
                : Tr("FRIENDS", "ZNAJOMI"));
            UiVisible(FtP("tName"), act);
            UiVisible(FtP("tSub"), act);
            UiVisible(FtP("tInfo"), !act);
            if (act) {
                Fit(FtP("tName"), it.name, 640.0f, 54.0f);
                Fit(FtP("tSub"), it.kind == kToastRequest
                    ? Tr("WANTS TO BE YOUR FRIEND", "CHCE ZOSTAĆ TWOIM ZNAJOMYM")
                    : Tr("INVITES YOU TO A PARTY", "ZAPRASZA CIĘ DO GRUPY"), 650.0f, 33.0f);
                UiText(FtP("tInfo"), "");
            } else {
                UiText(FtP("tName"), "");
                UiText(FtP("tSub"), "");
                UiText(FtP("tInfo"), it.text);
            }
            for (int c = 0; c < 2; c++) {
                const char key = c ? 'N' : 'Y';
                char l[8];
                std::snprintf(l, sizeof l, "tKe%c", key); UiVisible(FtP(l), act);
                std::snprintf(l, sizeof l, "tKt%c", key); UiVisible(FtP(l), act);
                std::snprintf(l, sizeof l, "tLb%c", key); UiVisible(FtP(l), act);
                const char* lab = !act ? "" : c == 0
                    ? (it.kind == kToastRequest ? Tr("ACCEPT", "PRZYJMIJ") : Tr("JOIN", "DOŁĄCZ"))
                    : Tr("DECLINE", "ODRZUĆ");
                Fit(FtP(l), lab, 232.0f, 38.0f);
            }
            char m[16];
            std::snprintf(m, sizeof m, "+%d", g_queueN);
            UiText(FtP("tMore"), g_queueN > 0 ? m : "");
            engine::widget::Scale(engine::widget::Page(FtP("tBar")), 1.0f, 1.0f);
            g_toast.qa = g_toast.qx = g_toast.qb = -1;
            g_toast.qfy = g_toast.qfn = -1;
            g_toast.gfMs = 0;
        }

        void FtTick(uint64_t now, bool panelUp, bool menuVisible, bool hud)
        {
            float dt = g_toast.last ? static_cast<float>(now - g_toast.last) : 16.0f;
            g_toast.last = now;
            if (dt > 100.0f) dt = 100.0f;

            // ext FtTick's FRIENDS-page branch: the page shows everything, so the
            // pending actionable cards are dropped and a showing one is ended.
            if (panelUp) {
                int k = 0;
                for (int i = 0; i < g_queueN; i++)
                    if (!FtActionable(g_queue[i].kind))
                        g_queue[k++] = g_queue[i];
                g_queueN = k;
                if (g_toast.st && FtActionable(g_toast.it.kind)) {
                    g_toast.st = 3;
                    g_toast.tOut = now;
                }
            }
            g_toast.hud = hud;
            const bool ok = !panelUp && (menuVisible || hud);
            if (g_toast.st && !ok) {
                // the menu stopped showing: the card leaves at once (its remaining
                // time stays with the queued item), as in the ext.
                g_toast.st = 0;
                g_toast.cool = now + 350;
                UiVisible("anim-group.frToast", false);
                return;
            }
            const uint64_t gw = engine::widget::Page("anim-group.frToast");
            if (!g_toast.st) {
                if (!ok || now < g_toast.cool || !gw) return;
                int pick = -1;
                for (int i = 0; i < g_queueN && pick < 0; i++)
                    if (now >= g_queue[i].readyAt && FtPending(g_queue[i])) pick = i;
                if (pick < 0) return;
                g_toast.it = g_queue[pick];
                std::memmove(g_queue + pick, g_queue + pick + 1,
                    static_cast<size_t>(g_queueN - pick - 1) * sizeof(g_queue[0]));
                g_queueN--;
                g_toast.st = 1;
                g_toast.gw = gw;
                g_toast.t0 = now;
                g_toast.tOut = 0;
                g_toast.leftMs = g_toast.totalMs = itMs(g_toast.it.secs);
                g_toast.fy = g_toast.fn = 0.0f;
                FtCardFill();
                UiAlpha("anim-group.frToast", 0.0f);
                FtPlace(gw, 85.0f);              // build-202 ft_place slide-in first place
                UiVisible("anim-group.frToast", true);
                return;
            }
            if (!gw) { g_toast.st = 0; return; }
            if (gw != g_toast.gw) {          // the page was rebuilt under us
                g_toast.gw = gw;
                FtCardFill();
                UiVisible("anim-group.frToast", true);
            }

            const bool act = FtActionable(g_toast.it.kind);
            float cx = 0.0f, cy = 0.0f;
            const bool cur = FtCursor(cx, cy);
            const bool hov = cur && cx >= 0.0f && cx <= kFtW && cy >= 0.0f && cy <= kFtH;
            const bool hy = act && hov && cx >= 852.0f && cx <= 852.0f + 340.0f
                && cy >= 26.0f && cy <= 88.0f;
            const bool hn = act && hov && cx >= 852.0f && cx <= 852.0f + 340.0f
                && cy >= 98.0f && cy <= 160.0f;
            // ext GuFade: exponential smoothing (tau 45 ms, dt capped 50), target
            // 0/1, quantised to 1/24, topped out at the widget's baked Fill alpha
            // (14/255, GuFadeMax): a hover only brightens the chip slightly.
            const float gfdt = g_toast.gfMs ? static_cast<float>(now - g_toast.gfMs) : 16.0f;
            g_toast.gfMs = now;
            const float gfk = 1.0f - std::exp(-(gfdt > 50.0f ? 50.0f : gfdt) / 45.0f);
            g_toast.fy += ((hy ? 1.0f : 0.0f) - g_toast.fy) * gfk;
            g_toast.fn += ((hn ? 1.0f : 0.0f) - g_toast.fn) * gfk;
            constexpr float kFillMax = 14.0f / 255.0f;
            const int qfy = static_cast<int>(g_toast.fy * 24.0f + 0.5f);
            const int qfn = static_cast<int>(g_toast.fn * 24.0f + 0.5f);
            if (qfy != g_toast.qfy) {
                g_toast.qfy = qfy;
                UiAlpha(FtP("tFillY"), static_cast<float>(qfy) / 24.0f * kFillMax);
            }
            if (qfn != g_toast.qfn) {
                g_toast.qfn = qfn;
                UiAlpha(FtP("tFillN"), static_cast<float>(qfn) / 24.0f * kFillMax);
            }

            if (g_toast.st != 3) {
                if (!hov)
                    g_toast.leftMs -= dt;     // the cursor on the card stops the clock
                if (g_toast.st == 1 && static_cast<float>(now - g_toast.t0) >= kFtInMs) {
                    g_toast.st = 2;
                    g_toast.tOut = now;
                }
                bool ky = KeyEdge('Y'), kn = KeyEdge('N');
                if (g_click && act && (hy || hn)) { ky = hy; kn = hn; }
                if (act && (ky || kn)) {
                    Action a = ky
                        ? (g_toast.it.kind == kToastRequest ? Action::Accept : Action::Join)
                        : (g_toast.it.kind == kToastRequest ? Action::DeclineRequest
                            : Action::DeclineParty);
                    const int sub = ky ? (g_toast.it.kind == kToastRequest ? 4 : 7)
                        : (g_toast.it.kind == kToastRequest ? 5 : 8);
                    QueueAction(a, sub, g_toast.it.id);
                    g_toast.st = 3;
                    g_toast.tOut = now;
                } else if (g_toast.leftMs <= 0.0f || (act && !FtPending(g_toast.it))) {
                    g_toast.st = 3;
                    g_toast.tOut = now;
                }
            }

            // ext FtTick's keyframes: slide in from +170 (ease-out cubic) + fade
            // over 260 ms, hold, then slide +70 (ease-in, p*p) + fade over 220 ms.
            // Alpha is quantised to 1/32 and the slide to 0.5 canvas units, so a
            // rebuilt page's re-assert only writes when the value actually changed.
            float a = 1.0f, dx = 0.0f;
            if (g_toast.st == 1) {
                const float e = FtEase(static_cast<float>(now - g_toast.t0) / kFtInMs);
                a = e;
                dx = (1.0f - e) * 170.0f;
            } else if (g_toast.st == 3) {
                const float p = static_cast<float>(now - g_toast.tOut) / kFtOutMs;
                if (p >= 1.0f) {
                    g_toast.st = 0;
                    g_toast.cool = now + 350;
                    UiVisible("anim-group.frToast", false);
                    return;
                }
                a = 1.0f - p;
                dx = p * p * 70.0f;
            }
            const int qa = static_cast<int>(a * 32.0f + 0.5f);
            const int qx = static_cast<int>(dx * 2.0f + 0.5f);
            if (qa != g_toast.qa) {
                g_toast.qa = qa;
                UiAlpha("anim-group.frToast", static_cast<float>(qa) / 32.0f);
            }
            if (qx != g_toast.qx) {
                g_toast.qx = qx;
                FtPlace(gw, static_cast<float>(qx) * 0.5f);   // build-202 ft_place
            }
            const float frac = g_toast.totalMs > 0.0f ? g_toast.leftMs / g_toast.totalMs : 0.0f;
            const int qb = static_cast<int>((frac < 0.0f ? 0.0f : frac) * 200.0f + 0.5f);
            if (qb != g_toast.qb) {
                g_toast.qb = qb;
                const float f = static_cast<float>(qb) / 200.0f;
                engine::widget::Scale(engine::widget::Page(FtP("tBar")),
                    f > 0.002f ? f : 0.002f, 1.0f);
            }
            if (!(engine::frame::Count() % 90))
                g_toast.qa = g_toast.qx = -1;  // re-asserted twice a second (ext FtTick)
        }

        uint64_t Hash(const char* kind, const char* id)
        {
            uint64_t h = 1469598103934665603ULL;
            for (const char* p = kind; *p; ++p) h = (h ^ static_cast<uint8_t>(*p)) * 1099511628211ULL;
            for (const char* p = id; *p; ++p) h = (h ^ static_cast<uint8_t>(*p)) * 1099511628211ULL;
            return h;
        }
        bool SeenBefore(uint64_t h)
        {
            for (int i = 0; i < 32 && i < g_net.ntseen; i++)
                if (g_net.tseen[i] == h) return true;
            return false;
        }
        bool Noted(const char* name)
        {
            const uint64_t now = Now();
            for (const RecentLine& l : g_recent)
                if (l.text[0] && now - l.at < 600000 && name[0] && std::strstr(l.text, name))
                    return true;
            return false;
        }

        void ToastNewRequests(const State* d, bool panelUp)
        {
            int shown = 0;
            for (int k = 0; k < 2; k++) {
                const int n = k ? d->npi : d->ni;
                for (int i = 0; i < n; i++) {
                    const social::Request* r = k ? &d->pinv[i] : &d->in[i];
                    const uint64_t h = Hash(k ? "i" : "r", r->id);
                    if (SeenBefore(h)) continue;
                    g_net.tseen[g_net.ntseen++ & 31] = h;
                    if (panelUp) continue;
                    if (ToastCardEnabled()) {
                        if (shown >= 3) continue;
                        FtPush(k ? kToastInvite : kToastRequest, r->id, r->name, "",
                            k ? 16.0f : 12.0f, 0);
                        shown++;
                        continue;
                    }
                    if (shown >= 2 || Noted(r->name)) continue;
                    char m[200];
                    if (k)
                        std::snprintf(m, sizeof m, Tr("PARTY: %s invited you to a party. Press P to open FRIENDS and join.",
                            "GRUPA: %s zaprasza cię do grupy. Wciśnij P, aby otworzyć ZNAJOMYCH i dołączyć."), r->name);
                    else
                        std::snprintf(m, sizeof m, Tr("%s sent you a friend request. Press P to open FRIENDS.",
                            "%s wysyła ci zaproszenie do znajomych. Wciśnij P, aby otworzyć ZNAJOMYCH."), r->name);
                    PlainToast(m, 9.0f);
                    shown++;
                }
            }
        }

        // ---- RPC --------------------------------------------------------------------
        DWORD WINAPI Worker(LPVOID)
        {
            uint8_t job[kReqLen];
            std::memcpy(job, g_job, static_cast<size_t>(g_jobN));
            int res = 3;
            sockaddr_in a{};
            if (net::daemon::Addr(&a)) {
                uint8_t frame[2 + 1 + kReqLen];
                const int n = g_jobN + 1;
                frame[0] = static_cast<uint8_t>(n);
                frame[1] = static_cast<uint8_t>(n >> 8);
                frame[2] = kOpReq;
                std::memcpy(frame + 3, job, static_cast<size_t>(g_jobN));
                // A thread reply can be ~24 KB on top of the state; keep the 60 KB
                // receive buffer off the worker's small stack. The frame length is
                // 16-bit, so this is well within the wire format.
                static char rep[sizeof g_rep + 16];
                int sent = 0;
                const int got = net::daemon::Rpc(a, frame, n + 2, rep,
                    static_cast<int>(sizeof rep) - 1, 2500, 3500, 3500, &sent);
                if (sent) res = 2;
                const int ln = got >= 3
                    ? (rep[0] & 0xff) + ((rep[1] & 0xff) << 8) : 0;
                if (ln >= 2 && got >= ln + 2 && static_cast<uint8_t>(rep[2]) == kOpRep
                    && static_cast<size_t>(ln - 1) < kRepCap) {
                    std::memcpy(g_rep, rep + 3, static_cast<size_t>(ln - 1));
                    g_rep[ln - 1] = 0;
                    g_repLen.store(ln - 1);
                    res = 1;
                    net::daemon::MarkAlive();
                }
            }
            g_have.store(res);
            g_busy.store(0);
            return 0;
        }

        bool Start(int sub, const char* arg)
        {
            if (g_busy.load()) return false;
            if (!g_tok[0]) {
                const char* tok = net::account::Token();
                if (!tok || std::strlen(tok) < kTokenLen) return false;
                std::memcpy(g_tok, tok, kTokenLen);
                g_tok[kTokenLen] = 0;
            }
            std::memset(g_job, 0, sizeof g_job);
            std::memcpy(g_job, g_tok, kTokenLen);
            g_job[kTokenLen] = 1;                     // ver
            g_job[kTokenLen + 1] = static_cast<uint8_t>(Pl() ? 1 : 0);
            g_job[kTokenLen + 2] = static_cast<uint8_t>(sub);
            size_t al = arg ? std::strlen(arg) : 0;
            if (al > kArgMax) al = kArgMax;
            if (al) std::memcpy(g_job + kTokenLen + 3, arg, al);
            g_jobN = static_cast<int>(kTokenLen + 3 + al);

            g_busy.store(1);
            HANDLE h = CreateThread(nullptr, 0, Worker, nullptr, 0, nullptr);
            if (!h) { g_busy.store(0); return false; }
            CloseHandle(h);
            return true;
        }

        void Msg(const char* text, bool good)
        {
            std::snprintf(g_net.msg, sizeof g_net.msg, "<font color=\"#%s\">%s</font>",
                good ? "7CB494" : "F2625A", text ? text : "");
            g_net.msgUntil = Now() + 6000;
            g_panel.dirty = true;
        }

        void QueueAction(Action code, int sub, const char* arg)
        {
            g_net.actSub = sub;
            std::snprintf(g_net.actArg, sizeof g_net.actArg, "%s", arg ? arg : "");
            g_net.actCode = code;
            g_net.actPending = true;
            g_net.nfBefore = g_state.nf;
            Sfx("sfx-select");
            TO1_LOG("friendsui: action %d (sub %d %s)\n", static_cast<int>(code), sub,
                sub == 3 ? "<typed>" : g_net.actArg);
        }

        void NetTick(uint64_t now, bool panelUp, bool menuOk)
        {
            const int have = g_have.exchange(0);
            if (have == 1) {
                State tmp;
                if (social::Parse(&tmp, g_rep, static_cast<size_t>(g_repLen.load()))) {
                    // ext fr_net_tick: messages pass the same chat slur filter before
                    // anything is copied into the owner state.
                    for (int i = 0; i < tmp.nrc; i++)
                        net::chat::core::Censor(tmp.recent[i].text);
                    for (int i = 0; i < tmp.nth; i++)
                        net::chat::core::Censor(tmp.thread[i].text);
                    if (g_net.actInflight) {
                        if (!tmp.ok) {
                            Msg(social::ErrorText(tmp.err), false);
                            Sfx("sfx-menu-error");
                            if (!panelUp && ToastCardEnabled())
                                FtPush(kToastBad, "", "", social::ErrorText(tmp.err), 5.5f, 0);
                        } else {
                            const char* ok = social::OkText(g_net.actCode, tmp.nf > g_net.nfBefore);
                            Msg(ok, true);
                            if (!panelUp && ToastCardEnabled() && ok[0])
                                FtPush(kToastGood, "", "", ok, 4.5f, 0);
                        }
                        g_net.actInflight = false;
                    }
                    if (g_net.sendInflight) {
                        if (!tmp.ok) {
                            const char* err = !std::strcmp(tmp.err, "rate")
                                ? Tr("TOO MANY MESSAGES - WAIT A MOMENT", "ZA DUŻO WIADOMOŚCI - POCZEKAJ CHWILĘ")
                                : !std::strcmp(tmp.err, "notfriend")
                                ? Tr("YOU CAN ONLY MESSAGE FRIENDS", "WIADOMOŚCI MOŻNA PISAĆ TYLKO DO ZNAJOMYCH")
                                : social::ErrorText(tmp.err);
                            Msg(err, false);
                            Sfx("sfx-menu-error");
                            TO1_LOG("friendsui: message refused: %s\n", tmp.err);
                        } else {
                            TO1_LOG("friendsui: message sent\n");
                        }
                        g_net.sendInflight = false;
                    }
                    // The thread belongs to the open conversation only; a send reply
                    // carries its own optimistic thread, so never overwrite that.
                    if (tmp.hasChat && g_net.with[0] && !std::strcmp(tmp.chatWith, g_net.with)
                        && !g_net.sendPending && tmp.nth >= 0 && tmp.nth <= social::kMaxThread) {
                        size_t bytes = 0;
                        for (int i = 0; i < tmp.nth; i++)
                            bytes += std::strlen(tmp.thread[i].text) + 1;
                        if (bytes <= kThreadAllowance) {
                            std::memcpy(g_net.thread, tmp.thread, sizeof g_net.thread);
                            g_net.nth = tmp.nth;
                            g_net.haveThread = true;
                            g_panel.dirty = true;
                        }
                    }
                    const int oldUnread = g_state.unreadTotal;
                    g_state = tmp;
                    g_net.have = true;
                    ++g_net.ver;
                    g_net.okAt = now;
                    g_net.fails = 0;
                    g_net.okOnce = 1;
                    g_net.heldAtParse = net::notice::HeldFriendMessages();
                    if (g_state.unreadTotal > oldUnread)
                        g_net.nextPoll = 0;   // a new message also wants its notice line now
                    if (g_state.nf != g_net.lastNf || g_state.nm != g_net.lastNm
                        || g_state.ni != g_net.lastNi || g_state.npi != g_net.lastNpi) {
                        g_net.lastNf = g_state.nf;
                        g_net.lastNm = g_state.nm;
                        g_net.lastNi = g_state.ni;
                        g_net.lastNpi = g_state.npi;
                        TO1_LOG("friendsui: state: %d friends, %d requests in, %d out, %d party invites, party of %d%s\n",
                            g_state.nf, g_state.ni, g_state.no, g_state.npi, g_state.nm,
                            g_state.meLeader ? " (leader)" : "");
                    }
                    ToastNewRequests(&g_state, panelUp);
                    g_panel.dirty = true;
                } else {
                    g_net.actInflight = false;
                    g_net.sendInflight = false;
                    g_net.nextPoll = now + 10000;
                }
            } else if (have == 2 || have == 3) {
                g_net.fails++;
                if (g_net.actInflight) {
                    Msg(Tr("NO ANSWER FROM THE SERVER", "SERWER NIE ODPOWIADA"), false);
                    if (!panelUp && ToastCardEnabled())
                        FtPush(kToastBad, "", "", Tr("NO ANSWER FROM THE SERVER", "SERWER NIE ODPOWIADA"),
                            5.5f, 0);
                    g_net.actInflight = false;
                }
                if (g_net.sendInflight) {
                    Msg(Tr("MESSAGE NOT SENT - NO ANSWER FROM THE SERVER",
                        "NIE WYSŁANO - SERWER NIE ODPOWIADA"), false);
                    g_net.sendInflight = false;
                }
                g_net.nextPoll = now + (g_net.fails < 3 ? 6000 : 20000);
                // No "older server - stop asking" latch: a daemon restart made the
                // friends panel dead for the whole session. Back off, then try again.
                if (g_net.fails == 3)
                    TO1_LOG("friendsui: the server did not answer op 0xD8 3 times - asking every 20 s\n");
                g_panel.dirty = true;
            }
            if (g_busy.load()) return;
            if (g_net.actPending) {
                if (Start(g_net.actSub, g_net.actArg)) {
                    g_net.actPending = false;
                    g_net.actInflight = true;
                }
                return;
            }
            if (g_net.sendPending) {
                if (Start(kSubMsg, g_net.sendArg)) {
                    g_net.sendPending = false;
                    g_net.sendInflight = true;
                }
                return;
            }
            const bool threadUp = panelUp && g_net.with[0]
                && (g_panel.col == 2 || !g_state.hasParty);
            if (threadUp && g_net.fetch && now - g_net.selMs >= 200) {
                if (Start(kSubChat, g_net.with)) {
                    g_net.fetch = false;
                    g_net.nextPoll = now + 3000;
                }
                return;
            }
            if (!(menuOk || panelUp) || now < g_net.nextPoll) return;
            if (Start(threadUp ? kSubChat : 1, threadUp ? g_net.with : ""))
                g_net.nextPoll = now + (panelUp ? 3000 : g_state.hasParty ? 2500 : 15000);
        }

        // ---- MESSAGES: list, editor, thread, quick replies ----------------------------
        // ext friends13_widgets.py "msg" group geometry (canvas units, group-local).
        constexpr float kMsgX = 148.0f, kMsgW = 1676.0f;
        constexpr float kMsgYTop = 470.0f, kMsgYLow = 760.0f;
        constexpr float kMsgTy = 54.0f, kMsgTdy = 146.0f;
        constexpr float kMsgTw = 560.0f, kMsgTh = 130.0f;
        constexpr float kMsgPx = 600.0f, kMsgPw = 1076.0f;
        constexpr float kMsgQy = 752.0f, kMsgQh = 46.0f, kMsgQGap = 16.0f;
        constexpr float kMsgQpt = 30.0f;
        constexpr float kMsgFy = 826.0f, kMsgFh = 96.0f;
        constexpr float kMsgFpt = 39.0f;

        bool MsgAvail() { return g_net.have && engine::widget::Page("anim-group.msg") != 0; }

        bool MsgShown(float* my)
        {
            if (!MsgAvail()) return false;
            if (!g_state.hasParty) { *my = kMsgYLow; return true; }
            if (g_panel.col == 2) { *my = kMsgYTop; return true; }
            return false;
        }

        int MsgListBuild()
        {
            int n = 0;
            for (int i = 0; i < g_state.nrc && i < social::kMaxRecent && n < kMsgEntries; i++) {
                const social::Recent& r = g_state.recent[i];
                MsgEntry& e = g_msgEntries[n++];
                e = MsgEntry{};
                std::snprintf(e.id, sizeof e.id, "%s", r.id);
                std::snprintf(e.name, sizeof e.name, "%s", r.name);
                std::snprintf(e.text, sizeof e.text, "%s", r.text);
                e.me = r.me;
                e.unread = r.unread;
                for (int k = 0; k < g_state.nf && k < social::kMaxFriends; k++)
                    if (!std::strcmp(g_state.friends[k].id, r.id)) {
                        std::snprintf(e.status, sizeof e.status, "%s", g_state.friends[k].status);
                        if (!e.name[0])
                            std::snprintf(e.name, sizeof e.name, "%s", g_state.friends[k].name);
                    }
            }
            for (int k = 0; k < g_state.nf && k < social::kMaxFriends && n < kMsgEntries; k++) {
                const social::Friend& f = g_state.friends[k];
                bool dup = false;
                for (int i = 0; i < g_state.nrc && i < social::kMaxRecent && !dup; i++)
                    dup = !std::strcmp(g_state.recent[i].id, f.id);
                if (dup) continue;
                MsgEntry& e = g_msgEntries[n++];
                e = MsgEntry{};
                std::snprintf(e.id, sizeof e.id, "%s", f.id);
                std::snprintf(e.name, sizeof e.name, "%s", f.name);
                std::snprintf(e.status, sizeof e.status, "%s", f.status);
            }
            g_msgN = n;
            return n;
        }

        int MsgFind(const char* id)
        {
            if (!id || !id[0]) return -1;
            for (int i = 0; i < g_msgN; i++)
                if (!std::strcmp(g_msgEntries[i].id, id)) return i;
            return -1;
        }

        void MsgWindow(int n)
        {
            if (n <= 0) { g_panel.foc[2] = g_panel.off[2] = 0; return; }
            if (g_panel.foc[2] >= n) g_panel.foc[2] = n - 1;
            if (g_panel.foc[2] < 0) g_panel.foc[2] = 0;
            if (g_panel.foc[2] < g_panel.off[2]) g_panel.foc[2] = g_panel.off[2];
            if (g_panel.foc[2] >= g_panel.off[2] + kMsgRows)
                g_panel.off[2] = g_panel.foc[2] - kMsgRows + 1;
            if (g_panel.off[2] > n - kMsgRows) g_panel.off[2] = n - kMsgRows;
            if (g_panel.off[2] < 0) g_panel.off[2] = 0;
        }

        void MsgAge(int age, char* out, size_t n)
        {
            if (age < 60) std::snprintf(out, n, "%s", Tr("NOW", "TERAZ"));
            else if (age < 3600)
                std::snprintf(out, n, Tr("%d MIN AGO", "%d MIN TEMU"), age / 60);
            else if (age < 86400)
                std::snprintf(out, n, Tr("%d H AGO", "%d GODZ. TEMU"), age / 3600);
            else
                std::snprintf(out, n, Tr("%d D AGO", "%d DNI TEMU"), age / 86400);
        }

        // The message editor: same Owner::Friends gate as the ADD-name field. All
        // moves stay on UTF-8 boundaries; no editor-specific keyboard hook exists.
        bool MsgAllowed(uint32_t cp)
        {
            if (!net::chat::core::Drawable(cp)) return false;
            if (cp >= 0x80) return true;
            return (cp >= 'a' && cp <= 'z') || (cp >= 'A' && cp <= 'Z')
                || (cp >= '0' && cp <= '9') || cp == ' ' || cp == '-' || cp == '_'
                || cp == '.' || cp == ':' || cp == '[' || cp == ']' || cp == '?'
                || cp == '!' || cp == '\'' || cp == ',' || cp == '+' || cp == '/'
                || cp == '(' || cp == ')';
        }
        int MsgPrevCh(int i)
        {
            if (i > 0) i--;
            while (i > 0 && (static_cast<unsigned char>(g_panel.msgBuf[i]) & 0xC0) == 0x80) i--;
            return i;
        }
        int MsgNextCh(int i)
        {
            if (i < g_panel.msgLen) i++;
            while (i < g_panel.msgLen && (static_cast<unsigned char>(g_panel.msgBuf[i]) & 0xC0) == 0x80) i++;
            return i;
        }
        void MsgCut(int from, int to)
        {
            if (from < 0 || to > g_panel.msgLen || from >= to) return;
            std::memmove(g_panel.msgBuf + from, g_panel.msgBuf + to,
                static_cast<size_t>(g_panel.msgLen - to + 1));
            g_panel.msgLen -= to - from;
            g_panel.msgCaret = from;
            g_panel.msgChars = 0;
            for (int i = 0; i < g_panel.msgLen; i++)
                if ((static_cast<unsigned char>(g_panel.msgBuf[i]) & 0xC0) != 0x80)
                    g_panel.msgChars++;
            g_panel.msgEditMs = Now();
            g_panel.dirty = true;
        }
        void MsgPut(uint32_t cp)
        {
            if (!MsgAllowed(cp) || g_panel.msgChars >= static_cast<int>(net::chat::core::kMaxChars))
                return;
            char u[4];
            size_t k = 0;
            if (!net::chat::core::PutUtf8(u, sizeof u, &k, cp) || k == 0) return;
            if (g_panel.msgLen + static_cast<int>(k) + 1 >= static_cast<int>(kMsgArg)) return;
            std::memmove(g_panel.msgBuf + g_panel.msgCaret + k, g_panel.msgBuf + g_panel.msgCaret,
                static_cast<size_t>(g_panel.msgLen - g_panel.msgCaret + 1));
            std::memcpy(g_panel.msgBuf + g_panel.msgCaret, u, k);
            g_panel.msgLen += static_cast<int>(k);
            g_panel.msgCaret += static_cast<int>(k);
            g_panel.msgChars++;
            g_panel.msgBuf[g_panel.msgLen] = 0;
            g_panel.msgEditMs = Now();
            g_panel.dirty = true;
        }
        void MsgPaste()
        {
            char utf8[512];
            if (!engine::text_input::Paste(utf8, sizeof utf8)) return;
            const size_t n = std::strlen(utf8);
            const unsigned char* s = reinterpret_cast<const unsigned char*>(utf8);
            for (size_t i = 0; i < n;) {
                int l = 0;
                uint32_t cp = net::chat::core::Utf8Next(s + i, n - i, &l);
                if (l <= 0) break;
                i += static_cast<size_t>(l);
                MsgPut(cp == '\n' || cp == '\r' || cp == '\t' ? ' ' : cp);
            }
        }
        void MsgTypingStart()
        {
            if (g_panel.msgTyping || g_panel.typing || !g_net.with[0]) return;
            if (!engine::text_input::Begin(engine::text_input::Owner::Friends)) return;
            g_panel.msgBuf[0] = 0;
            g_panel.msgLen = g_panel.msgCaret = g_panel.msgChars = 0;
            g_panel.msgTyping = true;
            g_panel.msgEditMs = Now();
            g_msgHeld.valid = false;
            Sfx("sfx-select");
            g_panel.dirty = true;
        }
        void MsgTypingStop()
        {
            if (!g_panel.msgTyping) return;
            g_panel.msgTyping = false;
            engine::text_input::End(engine::text_input::Owner::Friends);
            g_msgHeld.valid = false;
            g_panel.dirty = true;
        }

        const char* Quick(int k, bool shown)
        {
            // The chip labels and the text actually sent both go through the
            // locale table (with the inline Polish fallback), like every other
            // ported string; the sent form stays lower-case as in the ext.
            if (k < 0 || k >= kQuickN) k = 0;
            if (shown) {
                switch (k) {
                case 1: return Tr("ONE MORE?", "JESZCZE JEDEN?");
                case 2: return Tr("INVITE ME", "ZAPROŚ MNIE");
                case 3: return Tr("REVIVE ME", "OŻYW MNIE");
                default: return Tr("GG", "GG");
                }
            }
            switch (k) {
            case 1: return Tr("one more?", "jeszcze jeden?");
            case 2: return Tr("invite me", "zaproś mnie");
            case 3: return Tr("revive me", "ożyw mnie");
            default: return Tr("gg", "gg");
            }
        }

        void MsgSend(const char* text)
        {
            if (!g_net.with[0] || !text || !text[0]) return;
            if (g_net.sendPending || g_net.sendInflight) {
                Msg(Tr("SENDING - WAIT A MOMENT", "WYSYŁANIE - CHWILĘ"), false);
                Sfx("sfx-menu-error");
                return;
            }
            char t[kMsgArg];
            if (net::chat::core::Clean(text, std::strlen(text), t, sizeof t,
                static_cast<int>(net::chat::core::kMaxChars)) <= 0) return;
            net::chat::core::Censor(t);
            size_t cap = kMsgArg - std::strlen(g_net.with) - 1;
            size_t tl = std::strlen(t);
            if (tl > cap) {
                tl = cap;
                while (tl > 0 && (static_cast<unsigned char>(t[tl]) & 0xC0) == 0x80) tl--;
                t[tl] = 0;
            }
            std::snprintf(g_net.sendArg, sizeof g_net.sendArg, "%s\n%s", g_net.with, t);
            g_net.sendPending = true;
            if (g_net.nth >= social::kMaxThread) {
                std::memmove(&g_net.thread[0], &g_net.thread[1],
                    sizeof g_net.thread[0] * (social::kMaxThread - 1));
                g_net.nth = social::kMaxThread - 1;
            }
            social::ThreadLine& line = g_net.thread[g_net.nth++];
            line = social::ThreadLine{};
            std::snprintf(line.text, sizeof line.text, "%s", t);
            line.me = 1;
            line.age = 0;
            g_net.haveThread = true;
            Sfx("sfx-select");
            g_panel.dirty = true;
            TO1_LOG("friendsui: message queued (%d bytes)\n", static_cast<int>(tl));
        }

        void MsgSendTyped()
        {
            if (g_panel.msgLen) MsgSend(g_panel.msgBuf);
            // Enter sends and leaves the line open for the next one.
            g_panel.msgBuf[0] = 0;
            g_panel.msgLen = g_panel.msgCaret = g_panel.msgChars = 0;
            g_panel.msgEditMs = Now();
            g_panel.dirty = true;
        }

        void MsgTypingTick(uint64_t now)
        {
            bool send = false, cancel = false;
            engine::text_input::Key key;
            while (engine::text_input::Next(key)) {
                if (key.vk == VK_RETURN) { send = true; break; }
                if (key.vk == VK_ESCAPE) { cancel = true; break; }
                switch (key.vk) {
                case VK_BACK: MsgCut(MsgPrevCh(g_panel.msgCaret), g_panel.msgCaret); break;
                case VK_DELETE: MsgCut(g_panel.msgCaret, MsgNextCh(g_panel.msgCaret)); break;
                case VK_LEFT: g_panel.msgCaret = MsgPrevCh(g_panel.msgCaret); g_panel.msgEditMs = now; break;
                case VK_RIGHT: g_panel.msgCaret = MsgNextCh(g_panel.msgCaret); g_panel.msgEditMs = now; break;
                case VK_HOME: g_panel.msgCaret = 0; g_panel.msgEditMs = now; break;
                case VK_END: g_panel.msgCaret = g_panel.msgLen; g_panel.msgEditMs = now; break;
                default:
                    if (!KeyDown(VK_CONTROL) && key.ch >= 0x20) MsgPut(key.ch);
                    break;
                }
            }
            if (KeyDown(VK_CONTROL) && KeyEdge('V')) MsgPaste();
            if (cancel) MsgTypingStop();
            else if (send) MsgSendTyped();
        }

        void MsgHoldForBack()
        {
            g_msgHeld = MsgHeld{};
            g_msgHeld.valid = true;
            g_msgHeld.typing = g_panel.msgTyping;
            for (int c = 0; c < 3; c++) {
                g_msgHeld.foc[c] = g_panel.foc[c];
                g_msgHeld.off[c] = g_panel.off[c];
            }
            g_msgHeld.col = g_panel.col;
            g_msgHeld.caret = g_panel.msgCaret;
            g_msgHeld.chars = g_panel.msgChars;
            g_msgHeld.qf = g_net.qf;
            g_msgHeld.len = g_panel.msgLen;
            g_msgHeld.typMs = g_panel.msgEditMs;
            std::snprintf(g_msgHeld.with, sizeof g_msgHeld.with, "%s", g_net.with);
            std::snprintf(g_msgHeld.wname, sizeof g_msgHeld.wname, "%s", g_net.wname);
            std::snprintf(g_msgHeld.buf, sizeof g_msgHeld.buf, "%s", g_panel.msgBuf);
        }

        void MsgRestoreAfterBack()
        {
            if (!g_msgHeld.valid) return;
            g_panel.col = g_msgHeld.col;
            for (int c = 0; c < 3; c++) {
                g_panel.foc[c] = g_msgHeld.foc[c];
                g_panel.off[c] = g_msgHeld.off[c];
            }
            std::snprintf(g_net.with, sizeof g_net.with, "%s", g_msgHeld.with);
            std::snprintf(g_net.wname, sizeof g_net.wname, "%s", g_msgHeld.wname);
            std::snprintf(g_panel.msgBuf, sizeof g_panel.msgBuf, "%s", g_msgHeld.buf);
            g_panel.msgLen = g_msgHeld.len;
            g_panel.msgCaret = g_msgHeld.caret;
            g_panel.msgChars = g_msgHeld.chars;
            g_panel.msgEditMs = g_msgHeld.typMs;
            g_net.qf = g_msgHeld.qf;
            if (g_msgHeld.typing && g_net.with[0]
                && engine::text_input::Begin(engine::text_input::Owner::Friends)) {
                g_panel.msgTyping = true;
            } else {
                g_panel.msgTyping = false;
            }
            g_msgHeld.valid = false;
            g_panel.backFrame = 0;
            g_panel.dirty = true;
            TO1_LOG("friendsui: page up again (message text kept, %d characters, caret %d)\n",
                g_panel.msgLen, g_panel.msgCaret);
        }

        void MsgPick(int idx)
        {
            if (idx < 0 || idx >= g_msgN) return;
            const MsgEntry& e = g_msgEntries[idx];
            if (!std::strcmp(g_net.with, e.id)) return;
            if (g_panel.msgTyping && g_panel.msgLen) MsgTypingStop();
            std::snprintf(g_net.with, sizeof g_net.with, "%s", e.id);
            std::snprintf(g_net.wname, sizeof g_net.wname, "%s", e.name);
            g_net.nth = 0;
            g_net.haveThread = false;
            g_net.fetch = true;
            g_net.selMs = Now();
            g_msgHeld.valid = false;
            g_panel.dirty = true;
        }

        void MsgOpenId(const char* id)
        {
            MsgListBuild();
            const int i = MsgFind(id);
            if (i < 0) return;
            g_panel.col = 2;
            g_panel.foc[2] = i;
            MsgWindow(g_msgN);
            MsgPick(i);
            g_panel.dirty = true;
            Sfx("sfx-select");
        }

        void MsgField(uint64_t now)
        {
            float my = 0.0f;
            if (!MsgShown(&my)) return;
            char b[kMsgArg + 96];
            if (g_panel.msgTyping) {
                const bool caret = now - g_panel.msgEditMs < 450
                    || ((now - g_panel.msgEditMs) / 530) % 2 == 0;
                const unsigned g = caret ? 0xD9 : 0x26;
                std::snprintf(b, sizeof b, "%.*s<font color=\"#%02X%02X%02X\">|</font>%s",
                    g_panel.msgCaret, g_panel.msgBuf, g, g, g,
                    g_panel.msgBuf + g_panel.msgCaret);
            } else if (g_net.with[0]) {
                std::snprintf(b, sizeof b, "<font color=\"#8C8C8C\">%s</font>",
                    Tr("ENTER OR CLICK TO TYPE A MESSAGE", "ENTER LUB KLIKNIJ, ABY NAPISAĆ"));
            } else b[0] = 0;
            Fit("anim-group.msg.mF.mFTx", b, kMsgPw - 340.0f, kMsgFpt);
            char count[32];
            std::snprintf(count, sizeof count, "%d / %d", g_panel.msgChars,
                static_cast<int>(net::chat::core::kMaxChars));
            UiText("anim-group.msg.mF.mFCnt", g_panel.msgTyping ? count : "");
        }

        void MsgFill()
        {
            float my = 0.0f;
            if (!engine::widget::Page("anim-group.msg")) return;
            const bool on = MsgShown(&my);
            UiVisible("anim-group.msg", on);
            if (!on) return;
            const uint64_t group = engine::widget::Page("anim-group.msg");
            engine::widget::Pivot(group, kMsgX, my);

            const int n = MsgListBuild();
            if (g_net.with[0]) {
                const int i = MsgFind(g_net.with);
                if (i >= 0) g_panel.foc[2] = i;
            }
            MsgWindow(n);
            char a[240], p[128], b[600];
            const int un = UnreadTotal();
            if (un > 0)
                std::snprintf(a, sizeof a, Tr("%d NEW  |  FRIENDS ONLY", "NOWE: %d  |  TYLKO ZNAJOMI"), un);
            else
                std::snprintf(a, sizeof a, "%s", Tr("FRIENDS ONLY", "TYLKO ZNAJOMI"));
            std::snprintf(b, sizeof b, "%s  |  %s", Tr("MESSAGES", "WIADOMOŚCI"), a);
            Fit("anim-group.msg.msSec", b, kMsgW, 36.0f);

            for (int i = 0; i < kMsgRows; i++) {
                const int idx = g_panel.off[2] + i;
                std::snprintf(p, sizeof p, "anim-group.msg.mR%d", i);
                UiVisible(p, idx < n);
                if (idx >= n) continue;
                const MsgEntry& e = g_msgEntries[idx];
                const bool open = g_net.with[0] && !std::strcmp(e.id, g_net.with);
                const bool hov = g_hvCol == 2 && g_hvRow == i;
                char nm[80], tx[200];
                net::chat::core::Clean(e.name, std::strlen(e.name), nm, sizeof nm, 24);
                net::chat::core::Clean(e.text, std::strlen(e.text), tx, sizeof tx, 60);
                std::snprintf(p, sizeof p, "anim-group.msg.mR%d.mRNm%d", i, i);
                Fit(p, nm, kMsgTw - 120.0f, 36.0f);
                if (tx[0])
                    std::snprintf(b, sizeof b, "%s%s", e.me ? Tr("YOU: ", "TY: ") : "", tx);
                else
                    social::StatusWord(e.status, b, sizeof b);
                std::snprintf(p, sizeof p, "anim-group.msg.mR%d.mRLt%d", i, i);
                Fit(p, b, kMsgTw - 56.0f, 24.0f);
                const bool ub = e.unread > 0 && !open;
                std::snprintf(p, sizeof p, "anim-group.msg.mR%d.mRUb%d", i, i);
                UiVisible(p, ub);
                std::snprintf(p, sizeof p, "anim-group.msg.mR%d.mRUt%d", i, i);
                UiVisible(p, ub);
                if (ub) {
                    char c[8];
                    std::snprintf(c, sizeof c, "%d", e.unread > 9 ? 9 : e.unread);
                    UiText(p, c);
                }
                std::snprintf(p, sizeof p, "anim-group.msg.mR%d.mREd%d", i, i);
                UiVisible(p, open);
                std::snprintf(p, sizeof p, "anim-group.msg.mR%d.mRFill%d", i, i);
                UiVisible(p, open || hov);
            }
            const int more = n - (g_panel.off[2] + kMsgRows);
            if (more > 0)
                std::snprintf(a, sizeof a, Tr("+ %d MORE", "+ JESZCZE %d"), more);
            else a[0] = 0;
            UiText("anim-group.msg.mMore", a);

            const char* empty = !n
                ? Tr("NO FRIENDS YET - ADD ONE ON THE RIGHT", "NIE MASZ JESZCZE ZNAJOMYCH - DODAJ KOGOŚ PO PRAWEJ")
                : !g_net.with[0] ? Tr("PICK A CHAT ON THE LEFT", "WYBIERZ ROZMOWĘ PO LEWEJ")
                : !g_net.haveThread ? Tr("LOADING", "WCZYTYWANIE")
                : !g_net.nth ? Tr("NO MESSAGES YET - SAY HI", "BRAK WIADOMOŚCI - NAPISZ COŚ") : "";
            Fit("anim-group.msg.mTh.mThE", empty, kMsgPw - 80.0f, 33.0f);
            const int start = g_net.nth > social::kMaxThread ? g_net.nth - social::kMaxThread : 0;
            const int shown = g_net.nth - start;
            char who[80];
            net::chat::core::Clean(g_net.wname, std::strlen(g_net.wname), who, sizeof who, 24);
            for (int k = 0; k < social::kMaxThread; k++) {
                char np[96], tp[96];
                std::snprintf(np, sizeof np, "anim-group.msg.mTh.mThN%d", k);
                std::snprintf(tp, sizeof tp, "anim-group.msg.mTh.mThT%d", k);
                if (!g_net.with[0] || k >= shown ||
                    start + k < 0 || start + k >= social::kMaxThread) {
                    UiText(np, "");
                    UiText(tp, "");
                    continue;
                }
                const social::ThreadLine& l = g_net.thread[start + k];
                char ag[32], tx[300];
                MsgAge(l.age, ag, sizeof ag);
                const int full = net::chat::core::Clean(l.text, std::strlen(l.text),
                    tx, sizeof tx - 4, 127);
                if (full > 130) std::strcat(tx, "...");
                std::snprintf(b, sizeof b, "<font color=\"%s\">%s</font>   %s",
                    net::chat::NameColorOf(who, l.me, l.me ? "#D9D86A" : "#B4B4B4"),
                    l.me ? Tr("YOU", "TY") : who, ag);
                Fit(np, b, kMsgPw - 80.0f, 24.0f);
                Fit(tp, tx, kMsgPw - 80.0f, 33.0f);
            }

            std::snprintf(a, sizeof a, "%s", engine::menu_input::PadMode()
                ? Tr("QUICK REPLY  -  LEFT / RIGHT, ACTION SENDS", "SZYBKA ODPOWIEDŹ  -  LEWO / PRAWO, AKCJA WYSYŁA")
                : Tr("QUICK REPLY  -  1 - 4", "SZYBKA ODPOWIEDŹ  -  1 - 4"));
            Fit("anim-group.msg.mQL", g_net.with[0] ? a : "", kMsgPw, 24.0f);
            float nat[kQuickN], sum = 0.0f;
            for (int k = 0; k < kQuickN; k++) {
                nat[k] = engine::widget::TextWidth(Quick(k, true), 1.0f) * kMsgQpt + 32.0f;
                sum += nat[k];
            }
            const float extra = (kMsgPw - kMsgQGap * (kQuickN - 1) - sum) / kQuickN;
            float x = kMsgPx;
            for (int k = 0; k < kQuickN; k++) {
                char bd[64];
                std::snprintf(bd, sizeof bd, "anim-group.msg.mQ%d", k);
                std::snprintf(p, sizeof p, "%sBg", bd);
                UiVisible(p, g_net.with[0] != 0 && g_net.qf != k);
                std::snprintf(p, sizeof p, "%sTx", bd);
                UiVisible(p, g_net.with[0] != 0 && g_net.qf != k);
                std::snprintf(p, sizeof p, "%sFBg", bd);
                UiVisible(p, g_net.with[0] != 0 && g_net.qf == k);
                std::snprintf(p, sizeof p, "%sFTx", bd);
                UiVisible(p, g_net.with[0] != 0 && g_net.qf == k);
                const float w = k == kQuickN - 1 ? kMsgPx + kMsgPw - x : nat[k] + extra;
                g_qx[k] = x;
                g_qw[k] = w > 0.0f ? w : 0.0f;
                std::snprintf(p, sizeof p, "%sTx", bd);
                Fit(p, Quick(k, true), w - 8.0f, kMsgQpt);
                std::snprintf(p, sizeof p, "%sFTx", bd);
                Fit(p, Quick(k, true), w - 8.0f, kMsgQpt);
                x += w + kMsgQGap;
            }

            UiVisible("anim-group.msg.mF", g_net.with[0] != 0);
            UiVisible("anim-group.msg.mF.mFUl", g_panel.msgTyping);
            UiText("anim-group.msg.mF.mFKey", g_panel.msgTyping
                ? Tr("ENTER SENDS", "ENTER WYSYŁA") : "");
            MsgField(Now());
        }

        void MsgInput(bool sel, bool up, bool down, bool left, bool right,
            int wheel, bool click, bool act)
        {
            const int n = MsgListBuild();
            int foc = g_panel.foc[2];
            bool moved = false;
            if (click && g_hvCol == 2 && g_hvRow >= 0) {
                foc = g_panel.off[2] + g_hvRow;
                g_panel.col = 2;
                moved = true;
            }
            if (up && n) { foc = (foc + n - 1) % n; moved = true; }
            if (down && n) { foc = (foc + 1) % n; moved = true; }
            if (wheel && n) { foc -= wheel; moved = true; }
            if (moved && n) {
                if (foc < 0) foc = 0;
                if (foc >= n) foc = n - 1;
                g_panel.foc[2] = foc;
                MsgWindow(n);
                MsgPick(foc);
                Sfx("sfx-cycle");
                g_panel.dirty = true;
            }
            if (left) { g_net.qf = (g_net.qf + kQuickN - 1) % kQuickN; Sfx("sfx-cycle"); g_panel.dirty = true; }
            if (right) { g_net.qf = (g_net.qf + 1) % kQuickN; Sfx("sfx-cycle"); g_panel.dirty = true; }
            int q = -1;
            for (int k = 0; k < kQuickN; k++)
                if (KeyEdge('1' + k) || KeyEdge(VK_NUMPAD1 + k)) q = k;
            if (click && g_hvMsgQ >= 0) q = g_hvMsgQ;
            if (act && q < 0) q = g_net.qf;
            if (q >= 0 && g_net.with[0]) {
                g_net.qf = q;
                MsgSend(Quick(q, false));
            }
            if ((sel || (click && g_hvMsgField)) && g_net.with[0]) MsgTypingStart();
            else if (sel && !g_net.with[0] && n) MsgPick(foc);
            else if (sel) Sfx("sfx-menu-error");
        }

        // Tab / Q / E / LB / RB cycle PARTY (if any) -> FRIENDS -> MESSAGES (if any).
        int LeftN();
        int ColStep(int dir)
        {
            for (int k = 0; k < 3; k++) {
                const int c = (g_panel.col + 3 + dir) % 3;
                g_panel.col = c;
                if (c == 1 || (c == 0 && LeftN() > 0) || (c == 2 && MsgAvail())) return c;
            }
            g_panel.col = 1;
            return 1;
        }

        // ---- panel ------------------------------------------------------------------
        int LeftN() { return g_state.hasParty ? g_state.nm + 2 : 0; }

        void RowPath(char* out, size_t n, int col, int i, const char* leaf)
        {
            std::snprintf(out, n, "anim-group.%s.%cRow%d.%c%s%d",
                col ? "rt" : "lf", col ? 'r' : 'l', i, col ? 'r' : 'l', leaf, i);
        }

        void SetRow(int col, int i, bool vis, int tone, const char* name,
            const char* st, const char* tag, const char* ac, bool foc, bool hov,
            bool playerRow = true, bool mine = false)
        {
            char g[96], p[160], rp[160];
            std::snprintf(g, sizeof g, "anim-group.%s.%cRow%d", col ? "rt" : "lf",
                col ? 'r' : 'l', i);
            UiVisible(g, vis);
            if (!vis) return;
            for (int k = 0; k < 5; k++) {
                std::snprintf(p, sizeof p, "%s.%cBd%d_%d", g, col ? 'r' : 'l', k, i);
                UiVisible(p, k == tone);
            }
            // rank badge (ext FrSetRow / rkb_draw_me): a PLAYER row shows the 0xBF
            // badge and its name moves right by the reserved width; our own row uses
            // the native clan 0xE1 role instead of the 0xBF lookup. An action row
            // ("ADD A FRIEND" ...) keeps the plain layout (no rank-0 fallback).
            // rRk/rRn leaves come from rank_badge_widgets.py; absent widgets are inert.
            RowPath(p, sizeof p, col, i, "Rk");
            RowPath(rp, sizeof rp, col, i, "Rn");
            const bool hasBadge = mine
                ? ::net::rank_badge::DrawBadgeRole(p, rp, name, playerRow,
                    ::net::clan::OwnRole())
                : ::net::rank_badge::DrawBadge(p, rp, name, playerRow);
            RowPath(p, sizeof p, col, i, "Nm");
            engine::widget::Pivot(engine::widget::Page(p),
                kNamePivotX + (hasBadge ? kRankRes46 : 0.0f), kNamePivotY);
            Fit(p, name, (col ? 920.0f : 680.0f) - (hasBadge ? kRankRes46 : 0.0f), 47.0f);
            RowPath(p, sizeof p, col, i, "St");  Fit(p, st, col ? 850.0f : 620.0f, 33.0f);
            RowPath(p, sizeof p, col, i, "Tg");  Fit(p, tag, 540.0f, 33.0f);
            RowPath(p, sizeof p, col, i, "Ac");  Fit(p, ac, 560.0f, 33.0f);
            RowPath(p, sizeof p, col, i, "Fill"); UiVisible(p, foc || hov);
            RowPath(p, sizeof p, col, i, "Frame"); UiVisible(p, foc);
        }

        void Window(int n)
        {
            if (n <= 0) { g_panel.foc[1] = g_panel.off[1] = 0; return; }
            if (g_panel.foc[1] >= n) g_panel.foc[1] = n - 1;
            if (g_panel.foc[1] < 0) g_panel.foc[1] = 0;
            if (g_panel.foc[1] < g_panel.off[1]) g_panel.foc[1] = g_panel.off[1];
            if (g_panel.foc[1] >= g_panel.off[1] + kRightRows)
                g_panel.off[1] = g_panel.foc[1] - kRightRows + 1;
            if (g_panel.off[1] > n - kRightRows) g_panel.off[1] = n - kRightRows;
            if (g_panel.off[1] < 0) g_panel.off[1] = 0;
        }

        int RightRows(Row* r)
        {
            return social::Rows(&g_state, r,
                1 + social::kMaxInvites + 2 * kRightRows + social::kMaxFriends);
        }

        // ext FrScan: hit-test the panel's rows and footer prompts in the 3840x2160
        // canvas. The boxes are pinned to friends13_widgets.py (ext FR_NL=6 /
        // FR_RROWS=7 -- the same rows Fill() draws); no widget lookup is needed, so a
        // missing GUI pak only hides the highlight, it never faults. A right-list row
        // scrolled out of the window is not hoverable (ext's off[1] + row >= rows).
        void ScanHover(int ln, int nr)
        {
            g_hvCol = g_hvRow = -1;
            g_hvBack = g_hvSel = g_hvAct = false;
            g_hvMsgQ = -1;
            g_hvMsgField = false;
            if (!engine::flag::Absent("t2r-no-mouse-nav.txt")) return;
            float cx = 0.0f, cy = 0.0f;
            if (!engine::window::CursorCanvas(&cx, &cy)) return;
            float my = 0.0f;
            bool msgUp = false;
            if (MsgShown(&my)) {
                msgUp = true;
                const float lx = cx - kMsgX, ly = cy - my;
                for (int i = 0; i < kMsgRows && g_panel.off[2] + i < g_msgN; i++)
                    if (lx >= 0.0f && lx <= kMsgTw
                        && ly >= kMsgTy + kMsgTdy * i
                        && ly <= kMsgTy + kMsgTdy * i + kMsgTh)
                        g_hvCol = 2, g_hvRow = i;
                if (g_net.with[0])
                    for (int k = 0; k < kQuickN; k++)
                        if (g_qw[k] > 0.0f && lx >= g_qx[k] && lx <= g_qx[k] + g_qw[k]
                            && ly >= kMsgQy && ly <= kMsgQy + kMsgQh)
                            g_hvMsgQ = k;
                if (g_net.with[0] && lx >= kMsgPx && lx <= kMsgPx + kMsgPw
                    && ly >= kMsgFy && ly <= kMsgFy + kMsgFh)
                    g_hvMsgField = true;
            }
            constexpr int kLY[kLeftRows] = { 540, 710, 880, 1050, 1260, 1410 };
            constexpr int kLH[kLeftRows] = { 150, 150, 150, 150, 130, 130 };
            if (!msgUp && cx >= 300.0f && cx <= 1700.0f)
                for (int i = 0; i < ln && i < kLeftRows; i++)
                    if (cy >= kLY[i] && cy <= kLY[i] + kLH[i])
                        g_hvCol = 0, g_hvRow = i;
            if (cx >= 1900.0f && cx <= 3540.0f)
                for (int i = 0; i < kRightRows; i++)
                    if (cy >= 540.0f + 160.0f * i && cy <= 680.0f + 160.0f * i)
                        g_hvCol = 1, g_hvRow = i;
            if (g_hvCol == 1 && g_panel.off[1] + g_hvRow >= nr)
                g_hvCol = g_hvRow = -1;
            g_hvBack = cx >= 250.0f && cx <= 730.0f && cy >= 1880.0f && cy <= 1970.0f;
            g_hvSel  = cx >= 740.0f && cx < 1500.0f && cy >= 1880.0f && cy <= 1970.0f;
            g_hvAct  = cx >= 1500.0f && cx < 2260.0f && cy >= 1880.0f && cy <= 1970.0f;
        }

        Action RowPrimary(int col, const Row* rows, int nr);
        Action RowSecondary(int col, const Row* rows, int nr);

        // The ext's status-line key hints. They switch with the active editor /
        // column and with pad mode; a widget missing from the GUI pak stays inert.
        void KeyHints()
        {
            const bool pad = engine::menu_input::PadMode();
            const char* s;
            if (g_panel.msgTyping || g_panel.typing)
                s = Tr("ENTER SEND     ESC STOP TYPING     CTRL+V PASTE     LEFT / RIGHT / HOME / END MOVE     BACKSPACE / DELETE ERASE",
                    "ENTER WYŚLIJ     ESC KONIEC PISANIA     CTRL+V WKLEJ     STRZAŁKI / HOME / END PRZESUWAJĄ     BACKSPACE / DELETE KASUJE");
            else if (g_panel.col == 2 && MsgAvail())
                s = pad
                    ? Tr("STICK / D-PAD  PICK A CHAT     LEFT / RIGHT  QUICK REPLY     THE PROMPTS BELOW DO IT     BUMPERS  SWITCH LIST     BACK  CLOSE",
                        "GAŁKA / KRZYŻAK WYBIERZ ROZMOWĘ     LEWO / PRAWO SZYBKA ODPOWIEDŹ     PRZYCISKI NA DOLE WYKONUJĄ     ZDERZAKI ZMIEŃ LISTĘ     WSTECZ ZAMKNIJ")
                    : Tr("CLICK OR W / S PICK A CHAT     ENTER TYPE     1 - 4 QUICK REPLY     TAB SWITCH LIST     P OR ESC CLOSE",
                        "KLIKNIJ LUB W / S WYBIERZ ROZMOWĘ     ENTER PISZ     1 - 4 SZYBKA ODPOWIEDŹ     TAB ZMIEŃ LISTĘ     P LUB ESC ZAMKNIJ");
            else
                s = pad
                    ? Tr("STICK / D-PAD  SELECT     THE PROMPTS BELOW DO IT     BUMPERS  SWITCH LIST     BACK  CLOSE",
                        "GAŁKA / KRZYŻAK ZAZNACZ     PRZYCISKI NA DOLE WYKONUJĄ     ZDERZAKI ZMIEŃ LISTĘ     WSTECZ ZAMKNIJ")
                    : Tr("CLICK OR W / S SELECT     ENTER OR THE PROMPT BELOW DOES IT     X SECOND ACTION     M MESSAGE     R READY     L LEAVE PARTY     TAB SWITCH LIST     P OR ESC CLOSE",
                        "KLIKNIJ LUB W / S ZAZNACZ     ENTER LUB PRZYCISK NA DOLE WYKONUJE     X DRUGA AKCJA     M WIADOMOŚĆ     R GOTOWY     L OPUŚĆ GRUPĘ     TAB ZMIEŃ LISTĘ     P LUB ESC ZAMKNIJ");
            Fit("anim-group.keyTx", s, 3500.0f, 24.0f);
        }

        // Footer prompts: MESSAGES sends a picked quick reply instead of
        // reusing a friend row's action (ext fr_screen's col == 2 branch).
        void FooterPrompts(const Row* rows, int nr)
        {
            char ql[96];
            std::snprintf(ql, sizeof ql, Tr("SEND \"%s\"", "WYŚLIJ \"%s\""), Quick(g_net.qf, true));
            const bool pad = engine::menu_input::PadMode();
            if (g_panel.col == 2 && MsgAvail()) {
                const char* sel = g_panel.msgTyping ? Tr("SEND", "WYŚLIJ")
                    : pad ? ql : Tr("TYPE A MESSAGE", "NAPISZ WIADOMOŚĆ");
                Fit("anim-group.pSelTx", sel, 900.0f, 33.0f);
                Fit("anim-group.pActTx", pad ? Tr("ACTION", "AKCJA") : ql, 900.0f, 33.0f);
                Fit("anim-group.pSwTx", Tr("SWITCH LIST", "ZMIEŃ LISTĘ"), 900.0f, 33.0f);
                return;
            }
            const char* pri = social::ActionLabel(&g_state, RowPrimary(g_panel.col, rows, nr));
            const char* sec = social::ActionLabel(&g_state, RowSecondary(g_panel.col, rows, nr));
            Fit("anim-group.pSelTx", pri[0] ? pri : Tr("SELECT", "WYBIERZ"), 900.0f, 33.0f);
            Fit("anim-group.pActTx", sec[0] ? sec : Tr("ACTION", "AKCJA"), 900.0f, 33.0f);
            Fit("anim-group.pSwTx", Tr("SWITCH LIST", "ZMIEŃ LISTĘ"), 900.0f, 33.0f);
        }

        void Fill()
        {
            char a[240], b[240], c[240], d[240];
            UiText("anim-group.hd.hdKick", Tr("PARTY AND FRIENDS", "GRUPA I ZNAJOMI"));
            UiText("anim-group.hd.hdTitle", Tr("FRIENDS", "ZNAJOMI"));
            const bool show = g_net.have;
            const char* ld = !show
                ? (!g_busy.load() && g_net.fails >= 2
                    ? Tr("THE SERVER DID NOT ANSWER", "SERWER NIE ODPOWIADA")
                    : Tr("LOADING YOUR FRIENDS", "WCZYTYWANIE ZNAJOMYCH")) : "";
            UiText("anim-group.ldTx", ld);
            UiVisible("anim-group.ldTx", !show);
            UiVisible("anim-group.lf", show);
            UiVisible("anim-group.rt", show);
            UiText("anim-group.pBackTx", Tr("BACK", "WSTECZ"));
            if (!show) return;
            Fit("anim-group.hd.hdMe", g_state.meName, 1300.0f, 47.0f);
            std::snprintf(a, sizeof a, Tr("YOUR FRIEND ID  %s", "TWOJE ID  %s"), g_state.meId);
            Fit("anim-group.hd.hdId", a, 1400.0f, 33.0f);
            int ln = LeftN();
            if (g_panel.foc[0] >= ln) g_panel.foc[0] = ln ? ln - 1 : 0;
            if (!ln && g_panel.col == 0) g_panel.col = 1;
            UiText("anim-group.lf.lTitle", Tr("PARTY", "GRUPA"));
            if (g_state.hasParty) {
                std::snprintf(a, sizeof a, "%d / %d%s%s", g_state.nm,
                    g_state.pmax ? g_state.pmax : 4,
                    g_state.meLeader ? Tr("  -  YOU ARE THE LEADER", "  -  JESTEŚ LIDEREM") : "",
                    g_state.searching ? Tr("  -  SEARCHING", "  -  SZUKA MECZU") : "");
                Fit("anim-group.lf.lSub", a, 980.0f, 33.0f);
            } else UiText("anim-group.lf.lSub", "");
            UiText("anim-group.lf.lNone", Tr("NO PARTY YET. INVITE A FRIEND FROM THE LIST ON THE RIGHT - A PARTY QUEUES TOGETHER AND PLAYS ON ONE TEAM.",
                "JESZCZE NIE MASZ GRUPY. ZAPROŚ ZNAJOMEGO Z LISTY PO PRAWEJ - GRUPA SZUKA MECZU RAZEM I GRA W JEDNEJ DRUŻYNIE."));
            UiVisible("anim-group.lf.lNone", !ln);

            Row rows[1 + social::kMaxInvites + 2 * kRightRows + social::kMaxFriends];
            int nr = RightRows(rows);
            Window(nr);
            for (int i = 0; i < kLeftRows; i++) {
                const bool foc = g_panel.col == 0 && g_panel.foc[0] == i;
                if (i >= ln) { SetRow(0, i, false, 0, "", "", "", "", false, false); continue; }
                Action pri = Action::None, sec = Action::None;
                social::RowActions(&g_state, 0, i, rows, nr, pri, sec);
                if (i < g_state.nm) {
                    const social::Member& m = g_state.m[i];
                    std::snprintf(a, sizeof a, "%s%s", m.name, m.me ? Tr("  (YOU)", "  (TY)") : "");
                    const char* word = social::StatusWord(m.status, b, sizeof b);
                    std::snprintf(c, sizeof c, "%s%s%s%s",
                        m.leader ? "<font color=\"#3FA9F5\">" : "",
                        i == 0 && g_state.hasParty ? Tr("LEADER  ", "LIDER  ") : "",
                        m.ready ? Tr("READY  ", "GOTOWY  ") : "", word);
                    SetRow(0, i, true, social::Tone(social::Presence(m.status)), a, c,
                        i == 0 && g_state.hasParty ? Tr("PARTY", "GRUPA") : "",
                        social::ActionLabel(&g_state, pri), foc, g_hvCol == 0 && g_hvRow == i,
                        true, m.me != 0);
                } else if (i == g_state.nm) {
                    SetRow(0, i, true, 0, Tr("READY UP", "GOTOWY"), "", "",
                        social::ActionLabel(&g_state, pri), foc,
                        g_hvCol == 0 && g_hvRow == i, false);
                } else {
                    SetRow(0, i, true, 0, g_state.meLeader ? Tr("DISBAND PARTY", "ROZWIĄŻ GRUPĘ")
                        : Tr("LEAVE PARTY", "OPUŚĆ GRUPĘ"), "", "",
                        social::ActionLabel(&g_state, pri), foc,
                        g_hvCol == 0 && g_hvRow == i, false);
                }
            }
            for (int k = 0; k < kRightRows; k++) {
                const int i = g_panel.off[1] + k;
                const bool foc = g_panel.col == 1 && g_panel.foc[1] == i;
                if (i >= nr) { SetRow(1, k, false, 0, "", "", "", "", false, false); continue; }
                const Row& r = rows[i];
                Action pri = Action::None, sec = Action::None;
                social::RowActions(&g_state, 1, i, rows, nr, pri, sec);
                const char* name = "", *st = "", *tag = "";
                int tone = 0;
                bool playerRow = true;   // ADD A FRIEND is an action row (no rank fallback)
                if (r.kind == RowKind::Add) {
                    name = Tr("ADD A FRIEND", "DODAJ ZNAJOMEGO");
                    tag = Tr("TYPE A NAME OR A STEAM ID", "WPISZ NAZWĘ LUB ID STEAM");
                    playerRow = false;
                } else if (r.kind == RowKind::PartyInvite) {
                    const social::Request& q = g_state.pinv[r.idx];
                    name = q.name; tag = Tr("PARTY INVITE", "ZAPROSZENIE DO GRUPY");
                } else if (r.kind == RowKind::Request) {
                    const social::Request& q = g_state.in[r.idx];
                    name = q.name; tag = Tr("FRIEND REQUEST", "ZAPROSZENIE DO ZNAJOMYCH");
                } else if (r.kind == RowKind::Friend) {
                    const social::Friend& f = g_state.friends[r.idx];
                    name = f.name;
                    st = social::StatusWord(f.status, b, sizeof b);
                    tone = social::Tone(social::Presence(f.status));
                } else if (r.kind == RowKind::Outgoing) {
                    name = g_state.out[r.idx].name;
                    tag = Tr("REQUEST SENT", "ZAPROSZENIE WYSŁANE");
                }
                std::snprintf(d, sizeof d, "%s", social::ActionLabel(&g_state, pri));
                SetRow(1, k, true, tone, name, st, tag, d, foc,
                    g_hvCol == 1 && g_hvRow == k, playerRow);
            }
            MsgFill();
            if (Now() < g_net.msgUntil) Fit("anim-group.msgTx", g_net.msg, 1700.0f, 33.0f);
            else UiText("anim-group.msgTx", "");
            KeyHints();
            FooterPrompts(rows, nr);
        }

        Action RowPrimary(int col, const Row* rows, int nr)
        {
            Action pri = Action::None, sec = Action::None;
            const int foc = col ? g_panel.foc[1] : g_panel.foc[0];
            if (foc >= 0 && (col ? foc < nr : true))
                social::RowActions(&g_state, col, foc, rows, nr, pri, sec);
            return pri;
        }
        Action RowSecondary(int col, const Row* rows, int nr)
        {
            Action pri = Action::None, sec = Action::None;
            const int foc = col ? g_panel.foc[1] : g_panel.foc[0];
            if (foc >= 0 && (col ? foc < nr : true))
                social::RowActions(&g_state, col, foc, rows, nr, pri, sec);
            return sec;
        }

        void PageAlpha(float f)
        {
            UiAlpha("anim-group", f);
        }

        void Enter()
        {
            const bool restoring = g_msgHeld.valid;
            const bool fromPause = g_fromPause;
            g_fromPause = false;
            if (g_panel.msgTyping)
                engine::text_input::End(engine::text_input::Owner::Friends);
            g_panel = PanelState{};
            g_panel.up = true;
            g_panel.enterMs = Now();
            g_panel.col = g_state.hasParty ? 0 : 1;
            if (fromPause && UnreadTotal() > 0 && MsgAvail()) g_panel.col = 2;
            if (g_panel.col == 2 && MsgAvail()) {
                MsgListBuild();
                MsgWindow(g_msgN);
                if (!g_net.with[0] && g_msgN > 0) MsgPick(0);
            }
            g_net.fetch = g_net.with[0] != 0;
            g_net.selMs = 0;
            g_net.nextPoll = 0;          // opening the page asks at once
            g_net.msgUntil = 0;
            g_hvMsgQ = -1;
            g_hvMsgField = false;
            for (int k = 0; k < kQuickN; k++) g_qx[k] = g_qw[k] = 0.0f;
            g_hSel = g_hUp = g_hDown = g_hLeft = g_hRight = false;
            g_hBack = g_hPrev = g_hNext = g_hAct = false;
            g_repUp = g_repDown = 0;
            if (restoring) MsgRestoreAfterBack();
            Sfx("sfx-open");
        }
        void Close()
        {
            MsgTypingStop();
            g_msgHeld.valid = false;
            g_panel.closing = true;
            g_panel.closeMs = Now();
        }

        // ---- text entry -------------------------------------------------------------
        void Edited() { g_panel.editMs = Now(); g_panel.dirty = true; }

        int PrevCh(int i)
        {
            if (i > 0) i--;
            while (i > 0 && (static_cast<unsigned char>(g_panel.buf[i]) & 0xC0) == 0x80) i--;
            return i;
        }
        int NextCh(int i)
        {
            if (i < g_panel.blen) i++;
            while (i < g_panel.blen && (static_cast<unsigned char>(g_panel.buf[i]) & 0xC0) == 0x80) i++;
            return i;
        }
        void Cut(int from, int to)
        {
            if (from < 0 || to > g_panel.blen || from >= to) return;
            std::memmove(g_panel.buf + from, g_panel.buf + to,
                static_cast<size_t>(g_panel.blen - to + 1));
            g_panel.blen -= to - from;
            g_panel.caret = from;
            Edited();
        }
        bool Allowed(unsigned char c)
        {
            return (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z')
                || (c >= '0' && c <= '9') || c == ' ' || c == '-' || c == '_'
                || c == '.' || c == ':' || c == '[' || c == ']' || c >= 0x80;
        }
        void Insert(const char* t, int n)
        {
            char f[128];
            int fn = 0;
            for (int i = 0; i < n && fn < static_cast<int>(sizeof f); i++)
                if (Allowed(static_cast<unsigned char>(t[i]))) f[fn++] = t[i];
            if (fn <= 0 || g_panel.blen + fn > 39) return;
            std::memmove(g_panel.buf + g_panel.caret + fn, g_panel.buf + g_panel.caret,
                static_cast<size_t>(g_panel.blen - g_panel.caret + 1));
            std::memcpy(g_panel.buf + g_panel.caret, f, static_cast<size_t>(fn));
            g_panel.caret += fn;
            g_panel.blen += fn;
            g_panel.buf[g_panel.blen] = 0;
            Edited();
        }
        int VkChar(int vk, bool shift)
        {
            if (vk >= 'A' && vk <= 'Z') return shift ? vk : vk + 32;
            if (vk >= '0' && vk <= '9') return vk;
            if (vk == VK_SPACE) return ' ';
            if (vk == VK_OEM_MINUS) return shift ? '_' : '-';
            if (vk == VK_OEM_PERIOD) return shift ? ':' : '.';
            if (vk == VK_OEM_1) return shift ? ':' : ';';
            if (vk == VK_OEM_4) return shift ? '{' : '[';
            if (vk == VK_OEM_6) return shift ? '}' : ']';
            return 0;
        }
        void Paste()
        {
            char utf8[128];
            if (!engine::text_input::Paste(utf8, sizeof utf8)) return;
            Insert(utf8, static_cast<int>(std::strlen(utf8)));
        }
        void TypingTick(uint64_t now)
        {
            // build-202 R-J9TL: every typing key held stamps bsMs so a typed
            // letter that reads as menu-back (escape rebound to e.g. C) cannot
            // cancel typing; only a real menu-back with no typing key down
            // (pad B / right click) cancels.
            if (KeyDown(VK_BACK)) g_panel.bsMs = now;
            for (int vk = 0x30; vk <= 0x6F; vk++)
                if ((vk >= 0x30 && vk <= 0x39) || (vk >= 0x41 && vk <= 0x5A) || (vk >= 0x60 && vk <= 0x6F)) {
                    if (KeyDown(vk)) { g_panel.bsMs = now; break; }
                }
            for (int vk = 0xBA; vk <= 0xDF; vk++)
                if (vk <= 0xC0 || vk >= 0xDB) { if (KeyDown(vk)) { g_panel.bsMs = now; break; } }
            if (KeyDown(VK_SPACE)) g_panel.bsMs = now;
            if (KeyEdge(VK_LEFT))  g_panel.caret = PrevCh(g_panel.caret);
            if (KeyEdge(VK_RIGHT)) g_panel.caret = NextCh(g_panel.caret);
            if (KeyEdge(VK_HOME))  g_panel.caret = 0;
            if (KeyEdge(VK_END))   g_panel.caret = g_panel.blen;
            if (KeyEdge(VK_BACK))  Cut(PrevCh(g_panel.caret), g_panel.caret);
            if (KeyEdge(VK_DELETE)) Cut(g_panel.caret, NextCh(g_panel.caret));
            if (KeyDown(VK_CONTROL) && KeyEdge('V')) Paste();
            else {
                const bool shift = KeyDown(VK_SHIFT);
                for (int vk = '0'; vk <= 'Z'; vk++) {
                    if (!KeyEdge(vk)) continue;
                    int c = VkChar(vk, shift);
                    if (c) { char b[2] = { static_cast<char>(c), 0 }; Insert(b, 1); }
                }
                const int oem[] = { VK_OEM_MINUS, VK_OEM_PERIOD, VK_OEM_1, VK_OEM_4, VK_OEM_6 };
                for (int vk : oem) {
                    if (!KeyEdge(vk)) continue;
                    int c = VkChar(vk, shift);
                    if (c) { char b[2] = { static_cast<char>(c), 0 }; Insert(b, 1); }
                }
            }
            Fit("anim-group.rt.inp.inpLbl", Tr("ADD A FRIEND  -  PLAYER NAME OR STEAM ID",
                "DODAJ ZNAJOMEGO  -  NAZWA GRACZA LUB ID STEAM"), 1060.0f, 33.0f);
            Fit("anim-group.rt.inp.inpPh", g_panel.blen ? "" :
                Tr("TYPE A NAME OR A STEAM ID", "WPISZ NAZWĘ LUB ID STEAM"), 1060.0f, 47.0f);
            UiText("anim-group.rt.inp.inpTx", g_panel.buf);
            const bool caretOn = now - g_panel.editMs < 500;
            UiVisible("anim-group.rt.inp.inpCar", caretOn);
        }
        void TypingStart()
        {
            if (g_panel.msgTyping) return;   // the MESSAGES editor holds the one gate
            if (!engine::text_input::Begin(engine::text_input::Owner::Friends)) return;
            g_panel.typing = true;
            g_panel.blen = g_panel.caret = 0;
            g_panel.buf[0] = 0;
            g_panel.typMs = g_panel.editMs = Now();
            Edited();
        }
        void TypingStop()
        {
            engine::text_input::End(engine::text_input::Owner::Friends);
            g_panel.typing = false;
        }
        void SendTyped()
        {
            while (g_panel.blen > 0 && g_panel.buf[g_panel.blen - 1] == ' ') g_panel.buf[--g_panel.blen] = 0;
            if (g_panel.blen < 2) {
                Msg(Tr("TYPE AT LEAST 2 CHARACTERS", "WPISZ CO NAJMNIEJ 2 ZNAKI"), false);
                Sfx("sfx-menu-error");
                g_panel.caret = g_panel.blen;
                Edited();
                return;
            }
            char t[40];
            std::snprintf(t, sizeof t, "%s", g_panel.buf);
            QueueAction(Action::Add, 3, t);
            TypingStop();
        }

        void Do(Action code, int col, int idx, const Row* rows, int nr)
        {
            if (code == Action::None) return;
            char id[44] = "";
            if (col == 0 && idx < g_state.nm)
                std::snprintf(id, sizeof id, "%s", g_state.m[idx].id);
            else if (col == 1 && idx >= 0 && idx < nr) {
                const Row& r = rows[idx];
                const char* src = r.kind == RowKind::PartyInvite ? g_state.pinv[r.idx].id
                    : r.kind == RowKind::Request ? g_state.in[r.idx].id
                    : r.kind == RowKind::Friend ? g_state.friends[r.idx].id
                    : r.kind == RowKind::Outgoing ? g_state.out[r.idx].id : "";
                std::snprintf(id, sizeof id, "%s", src);
            }
            switch (code) {
            case Action::Type:    TypingStart(); Sfx("sfx-select"); break;
            case Action::Invite:  QueueAction(code, 6, id); break;
            case Action::Accept:  QueueAction(code, 4, id); break;
            case Action::Join:    QueueAction(code, 7, id); break;
            case Action::DeclineParty:
            case Action::DeclineRequest:
            case Action::Remove:
            case Action::Cancel:  QueueAction(code, 5, id); break;
            case Action::Promote: QueueAction(code, 11, id); break;
            case Action::Kick:    QueueAction(code, 10, id); break;
            case Action::Ready:   QueueAction(code, 12, social::MyReady(&g_state) ? "0" : "1"); break;
            case Action::Leave:   QueueAction(code, 9, ""); break;
            default: break;
            }
        }

        void PageTick(uint64_t now, uint64_t top)
        {
            (void) top;
            if (!g_panel.up) Enter();
            if (g_panel.closing) {
                if (g_panel.closeMs && now - g_panel.closeMs >= 170) {
                    PopPage();
                    g_panel.closing = false;
                    g_panel.up = false;
                    g_panel.closeMs = 0;
                    return;
                }
                PageAlpha(1.0f - static_cast<float>(now - g_panel.closeMs) / 170.0f);
                return;
            }
            bool selEdge = MenuEdge(g_held.sel, g_hSel);
            bool upEdge = Repeat(g_held.up, g_hUp, g_repUp, now);
            bool downEdge = Repeat(g_held.down, g_hDown, g_repDown, now);
            bool leftEdge = MenuEdge(g_held.left, g_hLeft);
            bool rightEdge = MenuEdge(g_held.right, g_hRight);
            bool back = MenuEdge(g_held.back, g_hBack);
            bool prev = MenuEdge(g_held.prev, g_hPrev);
            bool next = MenuEdge(g_held.next, g_hNext);
            bool act = MenuEdge(g_held.act, g_hAct);
            bool esc = KeyEdge(VK_ESCAPE);

            // Click-to-nav (ext FrScan + the click_f gate): a row click ONLY moves the
            // selection -- a mouse-sourced menu-select always belongs to the engine's
            // focused row, so it is dropped for a few frames after any click. An action
            // then needs the footer prompt (hv_sel / hv_act) or a key / pad button.
            bool click = g_click;
            if (click) g_clickFrame = engine::frame::Count() ? engine::frame::Count() : 1;

            Row rows[1 + social::kMaxInvites + 2 * kRightRows + social::kMaxFriends];
            int nr = RightRows(rows);
            int ln = LeftN();
            ScanHover(ln, nr);

            if (g_panel.typing) {
                TypingTick(now);
                const bool kbBs = KeyDown(VK_BACK) || (g_panel.bsMs && now - g_panel.bsMs < 300);
                if (esc || (back && !kbBs)) { TypingStop(); esc = back = false; }   // build-202 R-J9TL
                else if (KeyEdge(VK_RETURN)) SendTyped();
                else if (click && !g_hvBack
                    && !(g_hvCol == 1 && g_hvRow == 0 && g_panel.off[1] == 0))
                    TypingStop();                  // a click elsewhere leaves the field
                back = false;
                if (!g_hvBack) click = false;      // BACK still closes while typing
                selEdge = upEdge = downEdge = leftEdge = rightEdge = 0;
                prev = next = act = false;
            }
            if (g_panel.msgTyping) {
                MsgTypingTick(now);                // Enter sends; Escape stops the line
                MsgField(now);
                if (click && g_hvSel) MsgSendTyped();
                else if (click && g_hvMsgQ >= 0) {
                    g_net.qf = g_hvMsgQ;
                    MsgSend(Quick(g_net.qf, false));
                } else if (click && !g_hvMsgField && !g_hvBack) MsgTypingStop();
                esc = back = false;
                if (!g_hvBack) click = false;
                selEdge = upEdge = downEdge = leftEdge = rightEdge = 0;
                prev = next = act = false;
            }
            if (esc || (click && g_hvBack)) { Close(); return; }
            if (back) {
                g_panel.backFrame = engine::frame::Count() ? engine::frame::Count() : 1;
                if (g_panel.msgTyping) MsgHoldForBack();
            }
            if (g_panel.backFrame && engine::frame::Count() >= g_panel.backFrame + 6) {
                if (g_msgHeld.valid) {
                    // The engine popped and re-pushed the page: Enter() restored the
                    // text; do not close. Without a re-push the held state is inert.
                    g_panel.backFrame = 0;
                    g_msgHeld.valid = false;
                } else {
                    Close();
                    return;
                }
            }
            if (KeyEdge('P') && !g_panel.msgTyping) { Close(); return; }

            if (KeyEdge('W')) upEdge = true;
            if (KeyEdge('S')) downEdge = true;
            bool x = KeyEdge('X') || KeyEdge(VK_DELETE);
            bool r = KeyEdge('R'), l = KeyEdge('L');
            bool m = KeyEdge('M');
            bool sw = KeyEdge(VK_TAB) || KeyEdge('Q') || KeyEdge('E');
            if (!g_net.have) { selEdge = upEdge = downEdge = x = r = l = m = 0; }
            if (selEdge && g_clickFrame && engine::frame::Count() - g_clickFrame <= 8)
                selEdge = false;                   // the engine's select rode on the click
            int col = g_panel.col;
            int n = col == 2 ? MsgListBuild() : (col ? nr : ln);
            int foc = g_panel.foc[col];

            if (col == 2 || (click && (g_hvCol == 2 || g_hvMsgQ >= 0 || g_hvMsgField))) {
                // MESSAGES owns W/S/stick, 1-4, pad left/right + ACTION and the chips.
                if (col != 2 && click) g_panel.col = 2;
                MsgInput(selEdge, upEdge, downEdge, leftEdge, rightEdge, 0, click, act || x);
                PageAlpha(1.0f);
                Fill();
                return;
            }
            if (upEdge && n) { foc = (foc + n - 1) % n; Sfx("sfx-cycle"); }
            if (downEdge && n) { foc = (foc + 1) % n; Sfx("sfx-cycle"); }
            if (sw || prev || next || leftEdge || rightEdge) {
                col = ColStep((prev || leftEdge) ? -1 : 1);
                g_panel.col = col;
                n = col == 2 ? MsgListBuild() : (col ? nr : ln);
                foc = g_panel.foc[col];
                Sfx("sfx-cycle");
                if (col == 2 && !g_net.with[0] && n) MsgPick(0);
            }
            bool clkRow = false;
            if (click && g_hvRow >= 0) {
                const int ci = g_hvCol;
                const int ri = ci == 2 ? g_panel.off[2] + g_hvRow
                    : ci ? g_panel.off[1] + g_hvRow : g_hvRow;
                col = ci; g_panel.col = col;       // hovered row becomes the focus
                foc = ri;
                n = col == 2 ? MsgListBuild() : (col ? nr : ln);
                Sfx("sfx-cycle");
                clkRow = true;
            }
            if (click && !clkRow && g_hvSel && !g_panel.typing) selEdge = true;
            if (click && !clkRow && g_hvAct && !g_panel.typing) act = true;
            if (foc < 0) foc = 0;
            if (n && foc >= n) foc = n - 1;
            g_panel.foc[col] = foc;
            if (col == 2) {
                MsgInput(selEdge, false, false, false, false, 0, false, false);
                PageAlpha(1.0f);
                Fill();
                return;
            }
            Action pri = Action::None, sec = Action::None;
            social::RowActions(&g_state, col, foc, rows, nr, pri, sec);
            if (r) { Action ap, as; social::RowActions(&g_state, 0, 0, rows, nr, ap, as); Do(ap, 0, 0, rows, nr); }
            if (l) { Action ap, as; social::RowActions(&g_state, 0, g_state.nm + 1, rows, nr, ap, as); Do(ap, 0, g_state.nm + 1, rows, nr); }
            if (m && col == 1 && foc >= 0 && foc < nr && rows[foc].kind == RowKind::Friend)
                MsgOpenId(g_state.friends[rows[foc].idx].id);
            if (selEdge) Do(pri, col, foc, rows, nr);
            if (x || act) Do(sec, col, foc, rows, nr);
            PageAlpha(1.0f);
            Fill();
        }

        // ---- party rule -------------------------------------------------------------
        bool InPartyState() { return g_net.have && g_state.hasParty && g_state.nm >= 2; }
        bool IsMemberState() { return InPartyState() && !g_state.meLeader; }
        bool ReadyState() { return social::MyReady(&g_state) != 0; }

        bool GateSearch()
        {
            if (!g_net.have || !g_state.hasParty || g_state.nm < 2) return false;
            const uint64_t now = Now();
            if (g_state.meLeader) {
                for (int i = 0; i < g_state.nm; i++)
                    if (!g_state.m[i].me && !g_state.m[i].leader && !g_state.m[i].ready)
                        TO1_LOG("friendsui: leader searches, %s is not ready yet (the daemon waits for it)\n",
                            g_state.m[i].name);
                return false;
            }
            if (g_autoPush && now - g_autoPush < kAutoWindowMs) {
                g_autoPush = 0;
                return false;
            }
            TO1_LOG("friendsui: a member's search request outside the follow-the-leader push - page popped, ready state unchanged\n");
            return true;
        }
        void NoteAutoPushState() { g_autoPush = Now(); }

        void ReadyPress()
        {
            const uint64_t now = Now();
            if (now - g_lastMemberPress < kActionCoolMs) return;
            g_lastMemberPress = now;
            const bool r = ReadyState();
            QueueAction(Action::Ready, 12, r ? "0" : "1");
            TO1_LOG("friendsui: member's FIND MATCH = %s%s\n", r ? "UNREADY" : "READY UP",
                !r && g_state.lsearch ? " (the leader searches: we follow)" : "");
        }

        // The daemon snapshot gives us the party state, ready bits and the leader's
        // search flag, so the follow rule itself is native; PartyStatus() maps the
        // ext's raw session byte onto net::matchmaking::State for that rule. The
        // lobby decorations below use the raw engine byte directly, exactly like
        // fr_lobby_*, and read the SEARCHING rows from the shared settext mirror.
        int PartyStatus()
        {
            const auto st = net::matchmaking::GetState();
            if (st == net::matchmaking::State::Matched) return 3;
            if (st == net::matchmaking::State::Searching) return 2;
            return 1;
        }

        bool MenuVisible()
        {
            if (net::match::liveness::Live() || net::match::liveness::MatchEndHold()) return false;
            const uint64_t top = engine::widget::TopPage();
            return top == PageId("main-menu") || top == PageId("find-match-menu");
        }

        void PartyTick(uint64_t now, uint64_t top, uint64_t pMain)
        {
            static int lat = 0, inSearch = 0, prevReady = 0;
            static uint64_t pushedAt = 0, fakeAt = 0;
            static bool labelSet = false;
            const bool mem = IsMemberState() && MenuVisible();
            if (mem || labelSet) {
                const char* t = mem ? (ReadyState() ? Tr("UNREADY", "NIEGOTOWY") : Tr("READY UP", "GOTOWY"))
                                    : "FIND MATCH";
                if (top == pMain) {
                    UiText("anim-group.menuList.FindMatch.label0", t);
                    labelSet = mem;
                }
            }
            int mePresence = -1;
            for (int i = 0; i < g_state.nm; i++)
                if (g_state.m[i].me) mePresence = social::Presence(g_state.m[i].status);
            const uint64_t pFm = PageId("find-match-menu");
            if (InPartyState() && !g_state.meLeader && top == pFm && mePresence >= 0 && mePresence < 3
                && now - g_autoPush > kFakeSearchMs) {   // build-202 party queue: a party leader is never held
                if (!fakeAt) fakeAt = now;
                else if (now - fakeAt > kFakeSearchMs) {
                    fakeAt = 0; lat = inSearch = 0;
                    if (MENU2::IS_PAGE_ON_STACK(MenuStack::hudMenuStack, pFm)) {
                        PopPage();
                        net::ui::postmatch::NoteMmRefused();   // build-202 g_mm_back
                    }
                }
            } else fakeAt = 0;

            // build-202 party queue: a member that followed the leader into a
            // search returns to the MP menu when the leader leaves that search
            // (presence search -> menu/launcher/off; not a match found). Ready
            // stays; the leader's next FIND MATCH takes us along again.
            {
                static int lp = -1;
                int lpn = -1;
                if (InPartyState() && !g_state.meLeader)
                    for (int i = 0; i < g_state.nm; i++)
                        if (g_state.m[i].leader && !g_state.m[i].me)
                            lpn = social::Presence(g_state.m[i].status);
                const uint64_t pFm2 = PageId("find-match-menu");
                if (lp == 3 && lpn >= 0 && lpn < 3 && top == pFm2
                    && engine::lobby::PartyStatus() == 3
                    && !engine::lobby::InMatch()
                    && !net::ui::postmatch::MmBackActive()
                    && MENU2::IS_PAGE_ON_STACK(MenuStack::hudMenuStack, pFm2)) {
                    PopPage();
                    net::ui::postmatch::NoteMmRefused();
                    lat = inSearch = 0;
                }
                lp = lpn;
            }
            const int r = ReadyState() ? 1 : 0;
            if (r && !prevReady) lat = 0;
            prevReady = r;
            const bool ls = mem && g_state.lsearch != 0;
            if (!ls) { lat = inSearch = 0; return; }
            const int st = PartyStatus();
            if (inSearch) {
                if (top == pMain && st < 3 && now - pushedAt > 4000) {
                    inSearch = 0;
                    QueueAction(Action::Ready, 12, "0");
                }
                return;
            }
            if (lat || !r || top != pMain || st != 2) return;
            lat = inSearch = 1;
            pushedAt = g_autoPush = now;
            PushPage("to1/find-match-menu");
            TO1_LOG("friendsui: the leader searches and we are ready - search page pushed (the party queues together)\n");
        }

        void LobbyPath(char* out, size_t cap, int row, const char* leaf)
        {
            std::snprintf(out, cap,
                "anim-group.lobbyPanel.lobbyList.Player%d.%s", row, leaf);
        }

        void CopyRowName(char* dst, size_t cap, const char* src)
        {
            if (!src) { dst[0] = 0; return; }
            std::snprintf(dst, cap, "%s", src);
        }

        bool SameRowName(const char* a, const char* b)
        {
            return a && b && _stricmp(a, b) == 0;
        }

        // ext fr_lobby_party_rows: before FIND MATCH the lobby lists our party
        // mates in rows 1.. and the header reads "n / 8". Searching / matched
        // rows belong to winmm, so a disappearing party only clears them on a
        // menu state (and never blinks out a live search).
        void LobbyPartyRows(int st, bool force)
        {
            const bool want = g_net.have && g_state.hasParty
                && st >= 0 && st <= 2 && MenuVisible();
            if (!want) {
                if (g_lobbyDecor.shown && st >= 0 && st <= 2) {
                    for (int r = 1; r <= g_lobbyDecor.shown; r++) {
                        char p[112];
                        LobbyPath(p, sizeof p, r, "nameLabel");
                        UiText(p, "");
                        g_lobbyDecor.name[r][0] = 0;
                    }
                    if (std::strcmp(g_lobbyDecor.count, "1 / 8")) {
                        UiText("anim-group.lobbyPanel.lobbyCount", "1 / 8");
                        std::snprintf(g_lobbyDecor.count, sizeof g_lobbyDecor.count, "1 / 8");
                    }
                }
                g_lobbyDecor.shown = 0;
                return;
            }

            int r = 1;
            for (int i = 0; i < g_state.nm && r < lcore::kRows; i++) {
                if (g_state.m[i].me || !g_state.m[i].name[0]) continue;
                const int row = r++;
                char p[112];
                LobbyPath(p, sizeof p, row, "nameLabel");
                if (force || std::strcmp(g_lobbyDecor.name[row], g_state.m[i].name))
                    UiText(p, g_state.m[i].name);
                CopyRowName(g_lobbyDecor.name[row], sizeof g_lobbyDecor.name[row],
                    g_state.m[i].name);
            }
            for (int k = r; k <= g_lobbyDecor.shown; k++) {
                char p[112];
                LobbyPath(p, sizeof p, k, "nameLabel");
                UiText(p, "");
                g_lobbyDecor.name[k][0] = 0;
            }
            char count[24];
            std::snprintf(count, sizeof count, "%d / 8", r);
            if (force || std::strcmp(count, g_lobbyDecor.count)) {
                UiText("anim-group.lobbyPanel.lobbyCount", count);
                CopyRowName(g_lobbyDecor.count, sizeof g_lobbyDecor.count, count);
            }
            g_lobbyDecor.shown = r - 1;
        }

        void WriteLobbyTabs(const lcore::Tab tabs[lcore::kRows], bool force)
        {
            static const char* const kLeaf[5] =
                { "", "tabGrey", "tabGreen", "tabBlue", "tabRed" };
            for (int r = 0; r < lcore::kRows; r++) {
                if (!force && g_lobbyDecor.tab[r] == tabs[r]) continue;
                for (int k = 1; k <= 4; k++) {
                    char p[112];
                    LobbyPath(p, sizeof p, r, kLeaf[k]);
                    UiVisible(p, tabs[r] == static_cast<lcore::Tab>(k));
                }
                g_lobbyDecor.tab[r] = tabs[r];
            }
        }

        void LobbyTabs(int st, uint64_t top, int found, const bool enemy[],
            bool lobby, bool force)
        {
            lcore::Tab tabs[lcore::kRows]{};
            if (found >= 0) {
                for (int r = 0; r < lcore::kRows; r++)
                    tabs[r] = lcore::MatchTab(r, enemy, found);
            } else if (lobby) {
                // ext's empty branch: a persistent lobby owns the rows, so no
                // relative team tabs are drawn over its READY / OPEN statuses.
            } else if (st >= 3 && top == PageId("find-match-menu")) {
                for (int r = 1; r < lcore::kRows; r++)
                    tabs[r] = lcore::SearchTab(r, search_rows::Tab(r), false);
            } else if (g_net.have && g_state.hasParty && g_state.nm >= 2) {
                tabs[0] = lcore::PartyTab(0, ReadyState() != 0, g_state.meLeader != 0,
                    nullptr, 0);
                if (st <= 2) {
                    int mateReady[social::kMaxMembers]{};
                    int n = 0;
                    for (int i = 0; i < g_state.nm && n < social::kMaxMembers; i++) {
                        if (g_state.m[i].me || !g_state.m[i].name[0]) continue;
                        mateReady[n++] = g_state.m[i].ready;
                    }
                    for (int r = 1; r < lcore::kRows; r++)
                        tabs[r] = lcore::PartyTab(r, false, false, mateReady, n);
                }
            }
            WriteLobbyTabs(tabs, force);
        }

        // ext fr_lobby_names: only a MATCH FOUND roster rewrites the name labels;
        // the engine owns them while searching (the settext hook cuts the daemon's
        // [T1] / [T2] suffixes from that same write).
        void LobbyNames(int found, const int idx[], bool force)
        {
            if (found <= 0) return;
            for (int k = 0; k < found; k++) {
                char nm[49];
                if (!engine::lobby::RosterName(idx[k], nm, sizeof nm) || !nm[0]) continue;
                const int row = k + 1;
                char p[112];
                LobbyPath(p, sizeof p, row, "nameLabel");
                if (force || std::strcmp(g_lobbyDecor.name[row], nm))
                    UiText(p, nm);
                CopyRowName(g_lobbyDecor.name[row], sizeof g_lobbyDecor.name[row], nm);
            }
        }

        void LobbyRanks(int used, const char names[lcore::kRows][48],
            const bool me[lcore::kRows], uint64_t now, bool force)
        {
            const int ownRole = net::clan::OwnRole();
            bool same = !force && now - g_lobbyDecor.rankAt < 1000
                && ownRole == g_lobbyDecor.rankRole;
            for (int r = 0; r < lcore::kRows && same; r++)
                if (me[r] != g_lobbyDecor.rankMe[r]
                    || std::strcmp(names[r], g_lobbyDecor.rankName[r]))
                    same = false;
            if (same) return;

            for (int r = 0; r < lcore::kRows; r++) {
                char base[112], icon[128], num[128];
                std::snprintf(base, sizeof base,
                    "anim-group.lobbyPanel.lobbyList.Player%d", r);
                std::snprintf(icon, sizeof icon, "%s.rkIcon", base);
                std::snprintf(num, sizeof num, "%s.rkNum", base);
                if (r >= used)
                    net::rank_badge::DrawBadgeRole(icon, num, "", false, 0);
                else if (me[r])
                    net::rank_badge::DrawMe(icon, num, 0, 0, ownRole);
                else
                    net::rank_badge::DrawBadge(icon, num, names[r], true);
                CopyRowName(g_lobbyDecor.rankName[r], sizeof g_lobbyDecor.rankName[r],
                    names[r]);
                g_lobbyDecor.rankMe[r] = me[r];
            }
            g_lobbyDecor.rankRole = ownRole;
            g_lobbyDecor.rankAt = now;
        }

        const char* LobbyStatusText(lcore::Status st, char* out, size_t cap)
        {
            switch (st) {
            case lcore::Status::Ready:
                std::snprintf(out, cap, "<font color=\"#B4B6BA\">%s</font>",
                    Tr("READY", "GOTOWY"));
                break;
            case lcore::Status::InSummary:
                std::snprintf(out, cap, "<font color=\"#6E7074\">%s</font>",
                    Tr("IN SUMMARY", "W PODSUMOWANIU"));
                break;
            case lcore::Status::New:
                std::snprintf(out, cap, "<font color=\"#8FB88A\">%s</font>",
                    Tr("NEW", "NOWY"));
                break;
            case lcore::Status::Open:
                std::snprintf(out, cap, "<font color=\"#5A5C60\">%s</font>",
                    Tr("OPEN", "WOLNE"));
                break;
            default:
                out[0] = 0;
                break;
            }
            return out;
        }

        void LobbyHeader(bool lobby, int left, bool force)
        {
            char header[net::ui::settext::core::kTextCap]{};
            if (lobby) {
                char label[64];
                if (left > 0)
                    std::snprintf(label, sizeof label, "%s",
                        Tr("NEXT MATCH IN", "NASTĘPNY MECZ ZA"));
                else
                    std::snprintf(label, sizeof label, "%s", Tr("STARTING", "START"));
                net::ui::settext::core::LobbyHeader(header, sizeof header, label, left);
            }
            if (!force && !std::strcmp(header, g_lobbyDecor.header)) return;
            CopyRowName(g_lobbyDecor.header, sizeof g_lobbyDecor.header, header);
            if (!lobby) {
                net::ui::settext_hook::ClearLobbyCount();
                return;                         // winmm's "n / 8" shows again
            }
            const uint64_t w = engine::widget::Page("anim-group.lobbyPanel.lobbyCount");
            net::ui::settext_hook::SetLobbyCount(w, header);
            // A direct write covers a game build where the raw setter hook could
            // not be installed. When it is installed this same write is tagged as
            // ours and the hook swaps it to the identical header exactly once.
            UiText("anim-group.lobbyPanel.lobbyCount", header);
        }

        void LobbyMarks(int st, int found, bool lobby, int left,
            const char names[lcore::kRows][48], const bool me[lcore::kRows],
            int used, bool force)
        {
            bool party[lcore::kRows]{}, leader[lcore::kRows]{};
            lcore::Ready ready[lcore::kRows]{};
            const bool inParty = g_net.have && g_state.hasParty && g_state.nm >= 2;
            if (inParty) {
                for (int r = 0; r < used && r < lcore::kRows; r++) {
                    const social::Member* m = nullptr;
                    if (me[r]) {
                        for (int i = 0; i < g_state.nm; i++)
                            if (g_state.m[i].me) { m = &g_state.m[i]; break; }
                    } else if (names[r][0]) {
                        for (int i = 0; i < g_state.nm && !m; i++)
                            if (!g_state.m[i].me && g_state.m[i].name[0]
                                && SameRowName(g_state.m[i].name, names[r]))
                                m = &g_state.m[i];
                    }
                    if (!m) continue;
                    party[r] = true;
                    leader[r] = m->leader != 0;
                    const bool idle = st <= 2 || search_rows::Tab(r) == 3;
                    ready[r] = lcore::PartyReady(found >= 0, idle,
                        m->leader != 0, m->ready != 0);
                }
            }

            lcore::Status status[lcore::kRows]{};
            bool seat[lcore::kRows]{};
            for (int r = 0; r < lcore::kRows; r++) {
                seat[r] = lobby && r > 0
                    && scrcore::SeatText(search_rows::Name(r));
                status[r] = lobby
                    ? lcore::LobbyStatus(r, search_rows::LobbyStatus(r), seat[r])
                    : lcore::Status::None;
                if (lobby) ready[r] = lcore::Ready::None; // lbSt replaces the tag
            }

            for (int r = 1; r < lcore::kRows; r++) {
                const bool had = g_lobbyDecor.seat[r];
                if (!force && seat[r] == had) continue;
                if (!lobby && !seat[r] && !had) continue; // ext fr_lobby_open_seats early-out
                char p[112];
                LobbyPath(p, sizeof p, r, "spinner");
                UiAlpha(p, seat[r] ? 0.0f : 1.0f);
                g_lobbyDecor.seat[r] = seat[r];
            }

            LobbyHeader(lobby, left, force);

            for (int r = 0; r < lcore::kRows; r++) {
                if (!force && status[r] == g_lobbyDecor.status[r]) continue;
                char p[112], t[160];
                LobbyPath(p, sizeof p, r, "lbSt");
                UiVisible(p, status[r] != lcore::Status::None);
                if (status[r] != lcore::Status::None)
                    UiText(p, LobbyStatusText(status[r], t, sizeof t));
                g_lobbyDecor.status[r] = status[r];
            }

            for (int r = 0; r < lcore::kRows; r++) {
                if (!force && party[r] == g_lobbyDecor.party[r]
                    && leader[r] == g_lobbyDecor.leader[r]
                    && ready[r] == g_lobbyDecor.ready[r])
                    continue;
                char p[112];
                LobbyPath(p, sizeof p, r, "partyBar");
                UiVisible(p, party[r]);
                LobbyPath(p, sizeof p, r, "pmRole");
                UiVisible(p, party[r] && !lobby);
                if (party[r])
                    UiText(p, leader[r] ? Tr("PARTY LEAD", "LIDER GRUPY")
                                        : Tr("PARTY", "GRUPA"));
                LobbyPath(p, sizeof p, r, "pmReady");
                UiVisible(p, ready[r] == lcore::Ready::Ready);
                if (ready[r] == lcore::Ready::Ready)
                    UiText(p, Tr("READY", "GOTOWY"));
                LobbyPath(p, sizeof p, r, "pmNot");
                UiVisible(p, ready[r] == lcore::Ready::NotReady
                    || ready[r] == lcore::Ready::InSummary);
                if (ready[r] == lcore::Ready::NotReady)
                    UiText(p, Tr("NOT READY", "NIEGOTOWY"));
                else if (ready[r] == lcore::Ready::InSummary)
                    UiText(p, Tr("IN SUMMARY", "W PODSUMOWANIU"));
                g_lobbyDecor.party[r] = party[r];
                g_lobbyDecor.leader[r] = leader[r];
                g_lobbyDecor.ready[r] = ready[r];
            }
        }

        // Full native twin of ext fr_button_tick's lobby writers. The ext is
        // authoritative while loaded; without it the raw engine session byte,
        // the read-only roster and the shared SEARCHING text mirror drive every
        // row. Missing widgets stay inert (UiText / UiVisible resolve to 0).
        void LobbyDecorations(uint64_t top)
        {
            if (boot::ExtLoaded()) return;
            const uint64_t pMain = PageId("main-menu");
            const uint64_t pFm = PageId("find-match-menu");
            if (top != pMain && top != pFm) return;

            const int st = engine::lobby::PartyStatus();
            if (st < 0) {
                g_lobbyDecor = LobbyDecorState{};
                g_lobbyDecor.top = top;
                search_rows::SetLobbyUi(false);
                net::ui::settext_hook::ClearLobbyCount();
                return;
            }
            const bool force = g_lobbyDecor.top != top;
            if (force) {
                g_lobbyDecor = LobbyDecorState{};
                g_lobbyDecor.top = top;
            }

            int left = 0, back = 0, post = 0;
            net::requeue::LobbyCounts(left, back, post);
            const bool lobby = st == 3 && top == pFm && back + post > 0;
            search_rows::SetLobbyUi(lobby);

            int idx[engine::lobby::kRosterMax]{};
            int en[engine::lobby::kRosterMax]{};
            int found = -1;
            // build-202: MATCH FOUND only (st==4); state 3 searching keeps the
            // daemon's relative [T1]/[T2], never a stale match roster.
            if (st == 4 && top != pMain && engine::lobby::Ready())
                found = engine::lobby::RosterSorted(idx, en);
            const bool enemy[engine::lobby::kRosterMax] = {
                en[0] != 0, en[1] != 0, en[2] != 0, en[3] != 0,
                en[4] != 0, en[5] != 0, en[6] != 0, en[7] != 0
            };

            char names[lcore::kRows][48]{};
            bool me[lcore::kRows]{};
            int used = 0;
            if (found >= 0) {
                used = found + 1;
                me[0] = true;
                for (int k = 0; k < found; k++)
                    engine::lobby::RosterName(idx[k], names[k + 1],
                        sizeof names[0]);
            } else if (st >= 3 && top == pFm) {
                used = lcore::kRows;
                me[0] = true;
                for (int r = 1; r < lcore::kRows; r++)
                    CopyRowName(names[r], sizeof names[r], search_rows::Name(r));
            } else {
                used = 1;
                me[0] = true;
                if (g_net.have && g_state.hasParty && st <= 2) {
                    for (int i = 0; i < g_state.nm && used < lcore::kRows; i++) {
                        if (g_state.m[i].me || !g_state.m[i].name[0]) continue;
                        CopyRowName(names[used], sizeof names[used],
                            g_state.m[i].name);
                        ++used;
                    }
                }
            }

            LobbyPartyRows(st, force);
            LobbyNames(found, idx, force);
            LobbyTabs(st, top, found, enemy, lobby, force);
            LobbyRanks(used, names, me, Now(), force);
            LobbyMarks(st, found, lobby, left, names, me, used, force);
        }

        void ButtonTick(uint64_t now)
        {
            static bool heldPad = false;
            // ext: never open on the first look (a pad button held on arrival).
            if (!g_armedOpen) {
                g_armedOpen = true;
                heldPad = g_held.next;
                return;
            }
            // build-202 R-J9TL: no P / RB while the menu chat types. The held
            // state still follows the key; a key held when typing closes does
            // not open the page either.
            const bool chatTyping = engine::text_input::Holder() == engine::text_input::Owner::Chat;
            const bool kp = KeyEdge('P') && !chatTyping;
            const bool pad = !chatTyping && MenuEdge(g_held.next, heldPad) && !KeyEdge('E');
            if (!(kp || pad) || now - g_openAt < kOpenCoolMs) return;
            g_openAt = now;
            TO1_LOG("friendsui: %s on the MP menu - pushing to1/friends13\n",
                kp ? "P" : "menu-next (pad)");
            PushPage("to1/friends13");
        }

        void ButtonDecorations(uint64_t top)
        {
            if (top != PageId("main-menu") && top != PageId("find-match-menu")) return;
            if (!g_net.have) { UiText("anim-group.friendsBtn.badge", ""); return; }
            const int badge = UnreadTotal();   // requests + invites + unread messages
            char b[32];
            std::snprintf(b, sizeof b, "%d", badge);
            UiText("anim-group.friendsBtn.badge", badge > 0 ? b : "");
            if (g_state.hasParty)
                std::snprintf(b, sizeof b, Tr("PARTY %d/%d", "GRUPA %d/%d"),
                    g_state.nm, g_state.pmax ? g_state.pmax : 4);
            else
                std::snprintf(b, sizeof b, Tr("%d ONLINE", "%d ONLINE"), g_state.no);
            UiText("anim-group.friendsBtn.status", b);
        }

    } // namespace

    // ---- public API ----------------------------------------------------------------
    bool Enabled() { return FeatureEnabled(); }

    void Tick()
    {
        if (!FeatureEnabled()) return;
        SampleKeys();
        SampleMenu();

        // ext UiClickGateTick: the left-button rising edge, sampled every frame even
        // with the panel closed so a button held across the page opening is not a click.
        const bool lb = engine::window::KeyDown(VK_LBUTTON);
        g_click = lb && !g_lbHeld;
        g_lbHeld = lb;

        const uint64_t now = Now();
        const uint64_t top = engine::widget::TopPage();
        const uint64_t pMain = PageId("main-menu");
        const bool panel = top == PageId("friends13");
        const bool menuVisible = MenuVisible();
        if (!menuVisible) {
            search_rows::SetLobbyUi(false);
            net::ui::settext_hook::ClearLobbyCount();
        }

        NetTick(now, panel, menuVisible);
        FtTick(now, panel, menuVisible, net::match::liveness::Live() && !panel);

        if (!panel) {
            if (g_panel.up) {
                g_panel.up = false;
                g_panel.typing = false;
                if (g_panel.msgTyping)
                    engine::text_input::End(engine::text_input::Owner::Friends);
                g_panel.msgTyping = false;
                // g_msgHeld stays valid for one frame: the engine re-pushes the
                // page on Backspace and Enter() restores the typed message.
            }
            if (menuVisible) {
                if (top == pMain || top == PageId("find-match-menu")) ButtonDecorations(top);
                ButtonTick(now);
                PartyTick(now, top, pMain);
                LobbyDecorations(top);
            }
            return;
        }
        PageTick(now, top);
    }

    bool InParty() { return InPartyState(); }
    bool IsMember() { return IsMemberState(); }
    bool Ready() { return ReadyState(); }
    void MemberReadyPress() { ReadyPress(); }
    bool SearchGate() { return GateSearch(); }
    void NoteAutoPush() { NoteAutoPushState(); }
    bool PanelOpen() { return g_panel.up; }

    void OpenFromPause()
    {
        static uint64_t last = 0;
        const uint64_t now = Now();
        if (!FeatureEnabled() || g_panel.up
            || engine::widget::TopPage() == PageId("friends13")
            || now - last < 800) return;
        last = now;
        g_openAt = now;
        g_fromPause = true;      // consumed by Enter(): unread opens column 2
        g_net.nextPoll = 0;
        TO1_LOG("friendsui: P on the ESC menu - pushing to1/friends13 over the match\n");
        PushPage("to1/friends13");
    }

    int UnreadTotal()
    {
        const int u = g_net.have ? social::UnreadTotal(&g_state) : 0;
        const int h = net::notice::HeldFriendMessages() - g_net.heldAtParse;
        return u + (h > 0 ? h : 0);
    }

    bool Toast(const char* text, float secs)
    {
        if (!FeatureEnabled() || !ToastCardEnabled()) return false;
        if (!MenuVisible()) return false;
        const bool msg = IsMessageLine(text);
        const float life = secs >= 2.0f && secs < 60.0f ? secs : 6.0f;
        FtPush(kToastInfo, "", "", text ? text : "", life, msg ? 0 : 1800);
        if (msg) g_net.nextPoll = 0;   // a private message wants the state (and unread) now
        return true;
    }
    void NoteSeen(const char* text)
    {
        RecentLine& l = g_recent[g_recentN++ & 7];
        std::snprintf(l.text, sizeof l.text, "%s", text ? text : "");
        l.at = Now();
    }

    void InstallNoticeHooks()
    {
        net::notice::Hooks h{};
        h.friendsToast = &net::friends13::Toast;
        h.friendsNoteSeen = &net::friends13::NoteSeen;
        h.friendsEnabled = &net::friends13::Enabled;
        net::notice::SetHooks(h);
    }

    void Reset()
    {
        g_state = State{};
        g_net = NetState{};
        g_panel = PanelState{};
        g_toast = ToastState{};
        g_queueN = 0;
        for (MsgEntry& e : g_msgEntries) e = MsgEntry{};
        g_msgN = 0;
        g_msgHeld = MsgHeld{};
        g_fromPause = false;
        g_hvMsgQ = -1;
        g_hvMsgField = false;
        for (int k = 0; k < kQuickN; k++) g_qx[k] = g_qw[k] = 0.0f;
        g_lobbyDecor = LobbyDecorState{};
        search_rows::SetLobbyUi(false);
        net::ui::settext_hook::ClearLobbyCount();
        g_busy.store(0);
        g_have.store(0);
        g_repLen.store(0);
        g_tok[0] = 0;
        g_autoPush = g_openAt = g_lastMemberPress = 0;
        g_armedOpen = false;
        g_lbHeld = g_click = false;
        g_clickFrame = 0;
        g_hvCol = g_hvRow = -1;
        g_hvBack = g_hvSel = g_hvAct = false;
        g_hSel = g_hUp = g_hDown = g_hLeft = g_hRight = false;
        g_hBack = g_hPrev = g_hNext = g_hAct = g_hP = g_hPadNext = false;
        g_repUp = g_repDown = 0;
        engine::text_input::End(engine::text_input::Owner::Friends);
        std::memset(g_keyCur, 0, sizeof g_keyCur);
        std::memset(g_keyPrev, 0, sizeof g_keyPrev);
        g_net.actSub = 0;
        g_net.actCode = Action::None;
    }

}
