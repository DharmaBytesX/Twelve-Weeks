#pragma once

#include <cstddef>
#include <cstdio>
#include <cstring>

// Pure string rules of tools/ext/t2r-ext.c's settext_hook and friends13.c's
// fr_lobby_head / requeue text swap. The native owner feeds them with strings
// already resolved through engine::locale::Tr; no engine calls live here.

namespace net::ui::settext::core {

    constexpr size_t kTextCap = 192;

    // ext: a 0 LP cost reads FREE on every winmm-filled picker / loadout row.
    [[nodiscard]] inline bool FreeLp(const char* t, char* out, size_t cap) noexcept
    {
        if (!out || cap == 0 || !t || t[0] != '0' || t[1] != ' '
            || t[2] != 'L' || t[3] != 'P' || (t[4] && t[4] != ' '))
            return false;
        std::snprintf(out, cap, "FREE%s", t + 4);
        return true;
    }

    // ext g_rq_waiting swap: the search-status label while the queue is held for
    // the previous match's players.
    [[nodiscard]] inline bool WaitingLabel(const char* t) noexcept
    {
        return t && !std::strcmp(t, "FINDING MATCH...");
    }

    // ext: while the persistent lobby owns the search, append members-back /
    // members-in-lobby and the time until the match forms anyway (digits only).
    inline void AppendLobbyCounts(char* out, size_t cap, const char* label,
        int left, int back, int post) noexcept
    {
        if (!out || cap == 0) return;
        const int total = back + post;
        if (total <= 0) {
            std::snprintf(out, cap, "%s", label ? label : "");
            return;
        }
        if (left > 0)
            std::snprintf(out, cap, "%s   %d/%d   %d:%02d", label ? label : "",
                back, total, left / 60, left % 60);
        else
            std::snprintf(out, cap, "%s   %d/%d", label ? label : "", back, total);
    }

    // friends13.c fr_lobby_head: replace winmm's "n / 8" on lobbyCount with the
    // countdown (or STARTING once it reaches zero).
    inline void LobbyHeader(char* out, size_t cap, const char* label,
        int left) noexcept
    {
        if (!out || cap == 0) return;
        if (left > 0)
            std::snprintf(out, cap, "<font color=\"#8C8C8C\">%s</font>   %d:%02d",
                label ? label : "", left / 60, left % 60);
        else
            std::snprintf(out, cap, "<font color=\"#8C8C8C\">%s</font>",
                label ? label : "");
    }

} // namespace net::ui::settext::core
