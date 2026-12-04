#pragma once

#include <cstdint>

// Native port of tools/ext/chat.c (build 199 + lobby chat from 200/201): the in-game
// MATCH / TEAM / PARTY / LOBBY line stores, their editor and the HUD / ESC / FIND MATCH
// panels. The pure packet / filter / reply core lives in chat-core.hpp (and its own
// standalone test); this file owns the engine seams.
//
// Twelve-Weeks-Main 5c1f540 (tools/ext/chat.c) ported on top:
//   - ADMIN PURPLE (#B070E0) admin lines of the match (server S_ACHAT 22, per-match
//     id reset, first-poll skips lines older than 30 s; name forced, no role lookup);
//   - per-line `team` tag: a TEAM / PARTY line shown on MATCH too carries
//     (TEAM CHAT)/(CZAT DRUŻYNY) or (PARTY)/(GRUPA) in the source tab's colour;
//     TEAM goes to TEAM + MATCH, PARTY to PARTY + MATCH (named); no unread dot for
//     a MATCH copy while its own tab is picked;
//   - repeat system notes refresh the newest identical row (Note, `ch_note`);
//   - scrolled-back rows: TabRowsOff + g_scroll, Up/Down/PgUp/PgDn while typing
//     (CED_*; the ext's wheel / d-pad has no native seam);
//   - server mute (S_MUTE 20, `muted`/`mute`/`why`; typing line stays closed and
//     the tab gets YOU ARE MUTED); server-admin + slur rework in chat-core;
//   - LOBBY chat during the countdown (session state 4); `nolobby` reset;
//   - REPORT PLAYER stand-down (net::report::Active, `g_rp_up`);
//   - per-match + per-peer dedupe resets (core::Receiver; ktdedupe-style key
//     dedupe ported pure in core::KtDedupe, honestly unwired).
//
// Wire: peer chat is NEVT_CHAT_C7 (0xC7, pinned in net-protocol.hpp) through the one
// net::session event channel. Server chat / the report-log copy are 0xD8 sub-ops 14..19
// through net::daemon::Rpc with a chat-sized 420-byte argument (friends13 keeps its own
// 100-byte arg cap; there is no shared reply registry to widen).
//
// Typing uses engine::text_input: one shared keyboard source and one typing gate.
// Its native WH_KEYBOARD_LL / raw-input pair and the menu / HUD settext hooks are
// owned by engine::text_input and net::ui::settext_hook, installed only when
// t2r-ext is absent; chat itself installs neither.

namespace net::chat {

    // Once per frame from boot::FrameTick, after friends13 (party / unread state).
    void Tick(uint64_t now);

    // Called from the peer event dispatcher for NEVT_CHAT_C7. `data` is the raw event
    // payload (6..255 bytes); slot is the sender's net slot.
    void NotePeer(uint8_t slot, const uint8_t* data, uint8_t size);

    // Ext ch_pause_owns(): the chat panel owns the CLAN NEWS slot on the ESC
    // menu when chat is enabled and its widgets exist in the loaded GUI pak.
    // clancard's pause rows yield to it rather than double-owning the slot.
    bool PauseOwns();

    // ext ch_name_col / build-202: role colour for a chat name. Own role from
    // net::clan::OwnRole; others from the 0xBF rank table. `base` when role 0.
    const char* NameColorOf(const char* who, bool own, const char* base);

    // Session reset: line stores, editor, RPC queue, dedupe and resends.
    void Reset();

} // namespace net::chat
