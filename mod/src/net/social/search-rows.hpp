#pragma once

#include <cstddef>
#include <cstdint>

// Native mirror of the ext's g_srchTab / g_srchName / g_srchLob producers
// (t2r-ext.c SrchNameWrite / settext_hook): the SEARCHING page's rows carry
// " [T1]" / " [T2]" after a searcher's name (T1 = our team, T2 = the enemy),
// "not searching" for a party mate, and " (lobby)" / " (summary)" / " (new)"
// for a persistent-lobby searcher. The text is cut from the actual gui2 write
// and kept per row for the FRIENDS panel's lobby-row decorations.
//
// While t2r-ext is loaded its own pinned settext hook is authoritative and
// these writers yield; when it is absent the native settext hook drives the
// same path. MATCH FOUND rows are reordered from the read-only engine lobby
// (RosterSorted / RosterName), exactly as in SrchNameWrite.

namespace net::social::search_rows {

    // Call once per frame (boot FrameTick): resolve the eight row handles on
    // find-match-menu, apply writes seen before a row was found, and clear on leave.
    void Tick();

    void Reset();

    // 0 = no marker, 1 = our team ([T1]), 2 = enemy ([T2]),
    // 3 = party mate not searching / still in the post-match screens.
    int         Tab(int row);
    const char* Name(int row);         // "" when the row has no captured name

    // ext g_srchLob: 1 = READY (back), 2 = IN SUMMARY, 3 = NEW.
    int LobbyStatus(int row);

    // ext g_lobby_ui: friends13 sets this while a persistent lobby owns the
    // search; blank template rows then become open seats (Status = OPEN).
    void SetLobbyUi(bool on);
    bool LobbyUi();

} // namespace net::social::search_rows
