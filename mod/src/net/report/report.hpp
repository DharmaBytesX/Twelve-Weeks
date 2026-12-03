#pragma once

#include <cstdint>

// Native owner of tools/ext/report.c (reference Twelve-Weeks-Main, build 202):
// REPORT PLAYER from the ESC menu. Pure rules (7 reasons + bits, text wrapper,
// 0xD7 match-list parse, 0xD5 result parse, name match, payload layout, failure
// lines) live in report-core.hpp. This owner supplies the daemon worker (op
// 0xD6->0xD7 then 0xD4->0xD5, one report at a time, `net::daemon`,
// `net::account::Token`, `srv_mark_alive`), `t2r-no-report.txt`, and a guarded
// `anim-group.rpBox` widget scaffolding. Sole owner only while t2r-ext.dll is
// absent.
//
// Honest gaps (no native seam / generated asset here):
//   - `anim-group.rpBox` + `team<t>_row<r>_rpIcon/H` + `to1/pause-menu`
//     generated widgets (report_widgets.py output) absent; guarded writes fail
//     closed; `t2r/features/report_icon.py` art not resident;
//   - `sbteam`/`rankbadge` row-name integration, `mfnr_is_me`, `g_kt_on`
//     key-catcher, `g_rp_up` chat stand-down, `g_rp.cand` source
//     `g_rkb_sbn/g_rkb_sbw`, mouse click gate `rp_gate`, pad raw reads, and
//     `joypad-disable-commands` are partial;
//   - `engine::text_input::Owner` has no `Report` member; typing is scaffolded;
//   - `ui_sfx("sfx-select")`, pause page `ch_pause_page`, `hud_menu_up`,
//     match-substate gate `rp_esc_page` read paths not fully verified;
//   - the `#ifdef TO1_REPORT_WIDGETS` generated-pak path is inert without a GUI
//     pak; nothing fabricated.
//
// Tick() from boot::FrameTick; Reset() from net::replication::ResetRuntime().

namespace net::report {

    void Tick(uint64_t now);                 // drive the box + drain the worker
    void Reset();                            // drop latch + cancel worker intent

    bool Active();                           // box up
    bool Gate();                             // rp_gate: swallow clicks under the box
    void Open(const char* name);             // open for `name` (or first other)
    void Close(const char* why);

    bool Send();                             // submit (one at a time)
    bool Busy();
    int  LastResult();                       // 0 none, 1 sent, 2 refused/failed
    const char* LastMessage();

    // convenience: emit `**` nothing; kept minimal
} // namespace net::report
