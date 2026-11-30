// Native mirror of tools/ext/t2r-ext.c SrchNameWrite / g_srchTab / g_srchName.
// The rewrite now runs from the native raw settext hook (or from the mod's own
// SetText fallback when that hook cannot be installed), so it sees winmm's
// SEARCHING-row writes instead of only the mod's.

#include "search-rows.hpp"
#include "search-rows-core.hpp"

#include "engine/frame.hpp"
#include "engine/lobby.hpp"
#include "engine/widget.hpp"

#include <cstdio>
#include <cstring>

namespace net::social::search_rows {

    namespace {

        namespace core = net::social::search_rows::core;

        constexpr int    kRows    = 8;
        constexpr int    kPending = 128;  // ext namerim's pending-write ring size
        constexpr uint64_t kResolveFrames = 120;

        struct Pending { uint64_t w; char text[96]; };
        Pending  g_pending[kPending];
        unsigned g_pi = 0;

        uint64_t g_handle[kRows]{};
        uint64_t g_resolvedAt = 0;
        int      g_tab[kRows]{};
        int      g_lobby[kRows]{};
        char     g_name[kRows][core::kNameCap]{};
        bool     g_lobbyUi = false;

        thread_local char g_rewrite[core::kTextCap];

        void Observe(uint64_t widget, const char** text, void* user);

        int ObserverId()
        {
            static int id = 0;
            if (!id)
                id = engine::widget::AddTextObserver(&Observe, nullptr, 0);
            return id;
        }

        bool OnSearchPage()
        {
            return engine::widget::TopPage()
                == engine::widget::PageId("find-match-menu");
        }

        // ext's MATCH FOUND branch: row r shows the r-th player of the our-team-first
        // order; a placeholder ("PLAYER n") stays. The lobby is only read here.
        const char* MatchFoundName(int row, const char* text, char* buf, size_t cap)
        {
            if (row < 1 || engine::lobby::PartyStatus() < 3 || !engine::lobby::Ready())
                return text;
            int idx[engine::lobby::kRosterMax]{};
            int enemy[engine::lobby::kRosterMax]{};
            const int n = engine::lobby::RosterSorted(idx, enemy);
            if (n <= 0 || row - 1 >= n)
                return text;
            bool known = false;
            for (int i = 0; i < engine::lobby::RosterCount(); ++i) {
                char nm[49];
                if (engine::lobby::RosterName(i, nm, sizeof nm)
                    && !std::strncmp(nm, text, 0x30)) {
                    known = true;
                    break;
                }
            }
            if (!known)
                return text;
            char nm[49];
            if (!engine::lobby::RosterName(idx[row - 1], nm, sizeof nm) || !nm[0])
                return text;
            std::snprintf(buf, cap, "%s", nm);
            return buf;
        }

        // ext SrchNameWrite's handle lookup: re-resolve the 8 name widgets (the page
        // rebuilds rows) and replay the newest pending write for any handle that moved.
        void Resolve();

        void Process(uint64_t widget, const char* text, bool allowRewrite,
            const char** out)
        {
            if (!widget || !text)
                return;
            if (!OnSearchPage()) {
                for (int r = 0; r < kRows; ++r) {
                    g_handle[r] = 0;
                    g_tab[r] = 0;
                    g_lobby[r] = 0;
                    g_name[r][0] = 0;
                }
                g_resolvedAt = 0;
                return;
            }

            int row = -1;
            for (int r = 0; r < kRows; ++r)
                if (g_handle[r] == widget) { row = r; break; }
            if (row < 0) {
                // A row's text can be written before the page's handles are known:
                // keep the newest write like the ext's settext hook does.
                Pending& p = g_pending[g_pi++ % kPending];
                p.w = widget;
                std::snprintf(p.text, sizeof p.text, "%s", text);
                // ext: re-resolve on a [T marker write, throttled to 30 frames.
                if (!g_handle[0] || std::strstr(text, " [T")
                    || engine::frame::Count() - g_resolvedAt >= kResolveFrames)
                    Resolve();
                return;
            }

            char roster[core::kTextCap];
            text = MatchFoundName(row, text, roster, sizeof roster);
            const core::Rewrite rw = core::RewriteName(text, g_lobbyUi);
            g_tab[row] = rw.tab;
            g_lobby[row] = rw.lobby;
            std::snprintf(g_name[row], sizeof g_name[row], "%s", rw.text);
            if (allowRewrite && out) {
                std::snprintf(g_rewrite, sizeof g_rewrite, "%s", rw.text);
                *out = g_rewrite;
            }
        }

        void Resolve()
        {
            for (int r = 0; r < kRows; ++r) {
                char p[96];
                std::snprintf(p, sizeof p,
                    "anim-group.lobbyPanel.lobbyList.Player%d.nameLabel", r);
                g_handle[r] = engine::widget::Page(p);
            }
            g_resolvedAt = engine::frame::Count();
            for (unsigned k = 1; k <= kPending; ++k) {
                const Pending& p = g_pending[(g_pi - k) % kPending];
                if (!p.w)
                    continue;
                for (int r = 0; r < kRows; ++r)
                    if (g_handle[r] == p.w) {
                        Process(p.w, p.text, false, nullptr);
                        break;
                    }
            }
        }

        void Observe(uint64_t widget, const char** text, void*)
        {
            if (!text || !*text)
                return;
            Process(widget, *text, true, text);
        }

    } // namespace

    void Tick()
    {
        ObserverId();
        if (!OnSearchPage()) {
            for (int r = 0; r < kRows; ++r) {
                g_handle[r] = 0;
                g_tab[r] = 0;
                g_lobby[r] = 0;
                g_name[r][0] = 0;
            }
            g_resolvedAt = 0;
            return;
        }
        const uint64_t frame = engine::frame::Count();
        if (!g_handle[0] || frame - g_resolvedAt >= kResolveFrames)
            Resolve();
    }

    void Reset()
    {
        for (int r = 0; r < kRows; ++r) {
            g_handle[r] = 0;
            g_tab[r] = 0;
            g_lobby[r] = 0;
            g_name[r][0] = 0;
        }
        std::memset(g_pending, 0, sizeof g_pending);
        g_pi = 0;
        g_resolvedAt = 0;
        g_lobbyUi = false;
    }

    int Tab(int row) { return row >= 0 && row < kRows ? g_tab[row] : 0; }

    const char* Name(int row)
    {
        return row >= 0 && row < kRows ? g_name[row] : "";
    }

    int LobbyStatus(int row)
    {
        return row >= 0 && row < kRows ? g_lobby[row] : 0;
    }

    void SetLobbyUi(bool on) { g_lobbyUi = on; }
    bool LobbyUi() { return g_lobbyUi; }

} // namespace net::social::search_rows
