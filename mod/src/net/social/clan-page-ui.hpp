#pragma once

// Native owner of the to1/clan13 CLAN page (build-202 clan13.c) C++ half:
// page push / adopt / leave, tab switching, input (keys / pad / mouse), the
// MISSIONS tab rendering through engine::widget, and the pick-locked UI
// (cl13_pick_locked). Pure rules live in clan-page-core.hpp / mission-core.hpp;
// page data in clan-page-data.*; mission state in mission.*.
//
// JSON / widget layout for to1/clan13 is intentionally NOT shipped here: every
// widget write is fail-closed (engine::widget::Page returns 0), so a missing
// pak leaves the page state machine running with no visible output. The
// five-tab rendering beyond the MISSIONS tab stays ext-owned until the widget
// JSON exists; this owner renders the shared header / tab strip / prompts and
// the mission tab.
//
// Native owner yields to a loaded ext (boot::ExtLoaded()) and to the page-off
// sidecar (t2r-no-clan13.txt). It adopts a to1/clan13 already on the stack
// (e.g. an ext push or clanend::PushJournal) and only pops what it pushed.

#include <cstdint>

namespace net::clan::pageui {

    // Once per frame (boot::Session, after net::clan::page::Tick). `now` is
    // the GetTickCount64 clock.
    void Tick(uint64_t now);

    // Session teardown.
    void Reset();

    // Push to1/clan13 onto the HUD menu stack (fail closed if the page id is
    // unknown / the page is already on the stack). `tab` is 0..4 (T_MS=4).
    void Push(int tab);
    void Push();                    // opens on MISSIONS when a pick is due

    // cl13_set_tab: wrap 0..4, refill on change. Also drives nrui::Go for
    // extension tabs >= 5 (nrui::SetClanGo wiring).
    void SetTab(int tab, const char* why);
    void Go(int tab, const char* why);   // nrui::Go callback

    bool Active();                  // to1/clan13 is up and native-owned
    int  Tab();                     // current tab 0..4
    bool PickLocked();              // cl13_pick_locked
    int  MissionRows();             // ms_n

    // Ext cl13_close's deny path, exposed for tests / ext bridging.
    void DenyClose();               // pick-locked: refocus T_MS + deny

} // namespace net::clan::pageui
