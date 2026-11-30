#pragma once

#include <cstdint>

// Native port of tools/ext/chat.c (build 199 + lobby chat from 200/201): the in-game
// MATCH / TEAM / PARTY / LOBBY line stores, their editor and the HUD / ESC / FIND MATCH
// panels. The pure packet / filter / reply core lives in chat-core.hpp (and its own
// standalone test); this file owns the engine seams.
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

    // Session reset: line stores, editor, RPC queue, dedupe and resends.
    void Reset();

} // namespace net::chat
