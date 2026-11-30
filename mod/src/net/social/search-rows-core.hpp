#pragma once

#include <cstdio>
#include <cstring>

// Pure form of tools/ext/t2r-ext.c SrchNameWrite's text rewrite. The native
// settext hook calls this for every write to one of the eight lobby name widgets
// on find-match-menu; the engine / winmm owns those writes, so observing only the
// mod's own SetText calls is not enough. No engine calls live here.

namespace net::social::search_rows::core {

    inline constexpr int kLobbyNone   = 0;
    inline constexpr int kLobbyBack   = 1;   // " (lobby)"   -> READY
    inline constexpr int kLobbySummary = 2;  // " (summary)" -> IN SUMMARY
    inline constexpr int kLobbyNew    = 3;   // " (new)"     -> NEW
    inline constexpr int kNameCap     = 48;
    inline constexpr int kTextCap     = 96;

    struct Rewrite {
        char text[kTextCap]{};
        int  tab = 0;      // 0 none, 1 our team, 2 enemy, 3 not searching
        int  lobby = kLobbyNone;
        bool openSeat = false;   // a blank template row while a lobby search is up
    };

    // ext fr_seat_text: the template's "SEARCHING" / "SZUKANIE" row, an empty
    // row, or an explicit OPEN SEAT marker.
    [[nodiscard]] inline bool SeatText(const char* n) noexcept
    {
        if (!n || !n[0]) return true;
        if (!std::strcmp(n, "SEARCHING") || !std::strcmp(n, "SZUKANIE")) return true;
        return std::strstr(n, "OPEN SEAT") != nullptr
            || std::strstr(n, "WOLNE MIEJSCE") != nullptr;
    }

    // Cut the daemon's relative team marker / "not searching" suffix and the
    // persistent-lobby suffix from the shown name. `lobbyUi` is the ext's
    // g_lobby_ui: while a lobby search owns the rows, blank template rows become
    // open seats (friends13 draws the small grey OPEN in lbSt).
    [[nodiscard]] inline Rewrite RewriteName(const char* t, bool lobbyUi) noexcept
    {
        Rewrite r;
        if (!t) return r;
        const char* mk = std::strstr(t, " [T");
        const char* ns = std::strstr(t, "not searching");
        if (mk && mk[3] >= '1' && mk[3] <= '2' && mk[4] == ']') {
            r.tab = mk[3] == '1' ? 1 : 2;
            std::snprintf(r.text, sizeof r.text, "%.*s%s",
                static_cast<int>(mk - t), t, mk + 5);
        } else if (ns) {
            const char* pp = std::strstr(t, " (party");
            if (pp && pp < ns)
                std::snprintf(r.text, sizeof r.text, "%.*s",
                    static_cast<int>(pp - t), t);
            else
                std::snprintf(r.text, sizeof r.text, "%s", t);
            r.tab = 3;
        } else {
            std::snprintf(r.text, sizeof r.text, "%s", t);
        }
        r.text[kTextCap - 1] = 0;

        const char* s = r.text;
        const char* a = std::strstr(s, " (lobby)");
        const char* z = std::strstr(s, " (summary)");
        const char* nw = std::strstr(s, " (new)");
        const char* cut = a ? a : z ? z : nw;
        if (cut) {
            r.lobby = a ? kLobbyBack : z ? kLobbySummary : kLobbyNew;
            char cutName[kTextCap];
            std::snprintf(cutName, sizeof cutName, "%.*s%s",
                static_cast<int>(cut - s), s,
                cut + (a ? 8 : z ? 10 : 6));
            std::memcpy(r.text, cutName, sizeof r.text);
            if (r.lobby == kLobbySummary) r.tab = 3;
        }
        if (!r.lobby && lobbyUi
            && (!std::strcmp(r.text, "SEARCHING") || !std::strcmp(r.text, "SZUKANIE"))) {
            r.text[0] = 0;
            r.openSeat = true;
        }
        return r;
    }

} // namespace net::social::search_rows::core
