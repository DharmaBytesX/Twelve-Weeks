#pragma once

// Native mission state for the 2013 CLAN page: the per-match daily-mission
// counters (ext g_mis_cnt / mis_book), the 0xE9 meta snapshot, and the
// build-202 pick latch (ms_pick_unconfirmed / cl13_pick_due / cl13_pick_locked).
// Pure rules live in mission-core.hpp; this module only owns the mutable state
// and the match edge. No widget or page is owned here.
//
// Producers:
//   net::clan::NoteAward()      -> NoteAward()       (the 0xE2 award path)
//   net::ui::mfnr's 0xE9 reply  -> NoteMeta()
//   a mission picker            -> NotePickSent()
// Consumers:
//   net::ui::achieve's 0xA9 mis[] -> MatchCount()
//   net::clan::page              -> RunningMissionCount() / PickDue() / PickLocked()

#include "mission-core.hpp"

#include <cstdint>

namespace net::clan::mission {

    // Once per frame from boot::FrameTick after match::liveness::Tick. Clears
    // the per-match counters on the live edge, like the ext's memset.
    void Tick(uint64_t now);

    // Session reset: counters, meta snapshot and the pick latch.
    void Reset();
    void ResetMatch();

    int  MatchCount(int id);            // this match's count of mission id 1..63
    int  RunningMissionCount();         // cl13_fill_ms: m.mp + (in match ? g_mis_cnt[mi] : 0)

    void NoteAward(const char* label);  // mis_book: one of our awards
    void NoteMeta(const Meta& meta);    // 0xE9 reply (also bumps the reply count)
    void NotePickSent(int day, uint64_t now); // 0xEF was sent: hold the picker

    bool PickUnconfirmed(int day);      // ms_pick_unconfirmed
    bool PickDue();                     // cl13_pick_due
    bool PickLocked(int rows, bool chosen); // cl13_pick_locked

    bool HaveMeta();                    // cl13_have(T_MS): meta_get().ok
    const Meta& MetaState();
    int  MetaReplies();                 // 0xE9 replies seen (ext g_meta_rx)

} // namespace net::clan::mission
