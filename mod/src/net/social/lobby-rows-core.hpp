#pragma once

// Pure forms of tools/ext/friends13.c's fr_lobby_tabs / fr_lobby_party_marks /
// fr_lobby_party_marks' lobby status mapping. The native owner resolves the rows
// (engine lobby / SEARCHING text mirror / daemon party snapshot) and only uses
// these rules to decide which bounded widget leaves to write. No engine calls
// live here.

namespace net::social::lobby_rows::core {

    inline constexpr int kRows = 8;

    // Values match the friends13_widgets.py tab leaves ("", tabGrey, ...).
    enum class Tab : int { None = 0, Grey = 1, Green = 2, Blue = 3, Red = 4 };

    // The two-line party tag's ready line (pmReady / pmNot).
    enum class Ready : int { None = 0, Ready = 1, NotReady = 2, InSummary = 3 };

    // The one-line lbSt tag while a persistent lobby owns the search.
    enum class Status : int { None = 0, Ready = 1, InSummary = 2, New = 3, Open = 4 };

    // ext fr_lobby_tabs: row 0 is us (blue); a found player's row follows the
    // our-team-first roster order (red for the enemy team).
    [[nodiscard]] inline Tab MatchTab(int row, const bool enemy[], int n) noexcept
    {
        if (row == 0) return Tab::Blue;
        if (row > 0 && row - 1 < n) return enemy[row - 1] ? Tab::Red : Tab::Blue;
        return Tab::None;
    }

    // ext fr_lobby_tabs on find-match-menu while searching: row 0 is left as
    // the engine wrote it; [T1] = our team (blue), [T2] = enemy (red), a party
    // mate who stopped searching = grey. A persistent lobby has no relative tabs.
    [[nodiscard]] inline Tab SearchTab(int row, int srchTab, bool lobby) noexcept
    {
        if (row == 0 || lobby) return Tab::None;
        return srchTab == 1 ? Tab::Blue
            : srchTab == 2 ? Tab::Red
            : srchTab == 3 ? Tab::Grey
            : Tab::None;
    }

    // ext fr_lobby_tabs before FIND MATCH: our row is green once ready (or when
    // we lead), otherwise grey; a mate's row follows its ready bit.
    [[nodiscard]] inline Tab PartyTab(int row, bool meReady, bool meLeader,
        const int mateReady[], int mateN) noexcept
    {
        if (row == 0) return (meReady || meLeader) ? Tab::Green : Tab::Grey;
        const int i = row - 1;
        return (i >= 0 && i < mateN && mateReady[i]) ? Tab::Green : Tab::Grey;
    }

    // ext fr_lobby_party_marks: a match (or a search that owns the rows) drops
    // the ready line; on the menu a ready player / the leader reads READY and
    // everyone else NOT READY.
    [[nodiscard]] inline Ready PartyReady(bool found, bool idle, bool leader,
        bool ready) noexcept
    {
        if (found || !idle) return Ready::None;
        return (leader || ready) ? Ready::Ready : Ready::NotReady;
    }

    // ext lst[]: row 0 (us) is always READY in a lobby search; the other rows
    // carry the daemon's relative suffix or become an OPEN seat.
    [[nodiscard]] inline Status LobbyStatus(int row, int srchLobby, bool seat) noexcept
    {
        if (row == 0) return Status::Ready;
        if (srchLobby == 1) return Status::Ready;
        if (srchLobby == 2) return Status::InSummary;
        if (srchLobby == 3) return Status::New;
        return seat ? Status::Open : Status::None;
    }

} // namespace net::social::lobby_rows::core
