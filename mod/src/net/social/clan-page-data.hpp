#pragma once

// Native asker / snapshot for the 2013 in-game CLAN page data
// (tools/ext/clan13.c Cl13Ask / Cl13NetTick / Cl13Ingest, parsed by the pure
// clan-page-core.hpp port of clan13.h). Wire: daemon 0xB6 request ->
// 0xB7 section text, exact ext bytes pinned in net-protocol.hpp.
//
// The mod has no to1/clan13 widget page, so rendering / motion / portraits /
// the mission view stay ext-owned. The request loop, the bounded 64 KB replies,
// the per-tab ask order, the section-5 day check, the NEW-marker sidecar and
// the parsed snapshot are native, so any mod-side consumer can read the same
// data without the ext. Section 7 carries clanend's roll call through the same
// 0xB6 ex[6..7] day slot; its bounded retry lives here too. The post-match
// `won` / `map` inputs now come from
// net::clan::NotePostResult() (BeginMatchOver); this module only latches the
// asked day and owns the section-5 settle used by the scoreboard page.

#include "clan-page-core.hpp"

#include <cstdint>

namespace net::clan::page {

    void Tick();
    void Reset();

    const Data& Snapshot();

    bool Have(int section);            // sections 1..6
    int  Version(int section);         // replies seen (drives a UI refill)
    bool Busy();                       // a request is waiting on its timer
    // A post-match section-5 ask has settled with an empty list (reply or the
    // 25 s / 4-try give-up). The scoreboard owner closes itself on this.
    bool StatsDone();

    // 0..4 selects the tab whose ORD sections are asked first (exactly the
    // ext's cl13_net_tick order). -1 restores the mod's legacy six-section
    // cycle; that is the default so existing consumers see no behaviour change.
    void SetTab(int tab);
    int  Tab();

    // The section-5 reply is for the raid of that day; 0 = no stats wanted.
    // A post-match day latch can call this with ClampAskDay(PostAskDay()).
    void NoteStatsDay(int day);
    // The section-6 reply carries the paragraphs of that week (0 = newest).
    void NoteJournalWeek(int week);
    // Arm / disarm the section-7 roll-call ask used by the clan-end page.
    // Opening clears the old roll and asks immediately; retries follow ce_ui's
    // 600 ms / 2.6 s / four-ask rule. The request reuses ex[6..7]'s seen day.
    void NoteRollCall(bool open);
    bool RollCallOpen();
    // Newest journal id / raid day seen (the "NEW" markers).
    void NoteSeen(long journalId, int day);
    // 0 = English, 1 = Polish (ext FeedLang()).
    void SetLang(uint8_t lang);

    // build-202 clan13.c mission seams (R-3UQE / R-5S9F). The five-tab
    // to1/clan13 page is still ext-owned, so these are the data-side owners a
    // native page (or the ext bridge) can query:
    //   MissionRunningCount  cl13_fill_ms: m.mp + (in match ? g_mis_cnt[mi] : 0)
    //   MissionPickDue       cl13_pick_due (alive clan, no mission, event day)
    //   MissionPickLocked    cl13_pick_locked (due + rows + no choice in flight)
    //   MissionHaveMeta      cl13_have(T_MS): meta_get().ok
    int  MissionRunningCount();
    bool MissionPickDue();
    bool MissionPickLocked(int rows, bool chosen);
    bool MissionHaveMeta();

    // build-202 clan13 mission RPC. PollMissionMeta sends op 0xE8 [token] and
    // folds a 0xE9 reply into mission::NoteMeta. SendMissionPick sends op 0xEF
    // [token][u8 id]; `sent` is set when the request went out even if the reply
    // was lost (ext clan_send). Both fail closed without daemon addr / token.
    bool PollMissionMeta();
    bool SendMissionPick(int id);

    // ext cl13_seen_save: fold the newest ids from the snapshot and write
    // "jid day" to t2r-clan13-seen.txt. Reset() calls this on the existing
    // reset edge (there is no native page-close hook); a future page owner can
    // call it when the page is left. Read back by Tick on first use.
    void SaveSeen();

    // Equivalent of ext cl13_post_end(): stop asking section 5 and persist the
    // seen marker when the post-match scoreboard is popped. Idempotent so an
    // ext page handler and the mod's own close edge cannot double-write. The
    // day latch stays closed until a new report calls NoteStatsDay(-1), so a
    // still-pending supply counter cannot re-arm the finished section-5 ask.
    void NoteScoreboardClosed();

    // Sidecars read next to the exe, polled like the ext (every ~5 s).
    struct SidecarFlags {
        bool pageOff = false;        // t2r-no-clan13.txt: skip all asks
        bool portraitsOff = false;   // t2r-no-clan-portraits.txt: no native writer
        bool flickerOld = false;     // t2r-clan13-flicker-old.txt: no native writer
        bool msOld = false;          // t2r-clan-ms-old.txt: no native mission page
    };
    SidecarFlags Flags();            // t2r-clan-test.txt is dev-only and ignored

} // namespace net::clan::page
