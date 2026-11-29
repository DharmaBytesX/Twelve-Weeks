#pragma once

#include <cstdint>

namespace net::clan { struct State; }

// Native owner for tools/ext/clanend.c: the clan end screens the ext shows on
// to1/clan-side when a clan has died (st 2) or survived twelve weeks (st 3).
// The pure phases, roll-call parse, pacing and wording are in clanend-core.hpp;
// this owner supplies widgets, input, the 0xB6 section-7 ask and page hand-off.
//
// It yields to t2r-ext.dll and to a missing private GUI pak: TakeOver() is the
// only gate that can hand the side page stage away from choose.cpp, and it
// requires the end group to be present in the loaded widgets. The private
// chalk-stroke / dust tables and clanend.pcm are not shipped, so those writes
// are explicit inert seams (documented in the .cpp).
namespace net::clan::end {

    bool Enabled();     // t2r-no-clanend.txt absent (the old end card stays otherwise)
    bool Available();   // anim-group.end + its core leaves exist in the loaded pak

    // side_tick's `ce_enabled() && end widgets` takeover of the finished side
    // page. `sideStage` is choose-core's stage; kEndScreen means already ours.
    bool TakeOver(const State& c, bool sideUp, int sideStage);

    // ce_enter(): choose calls this when it yields the side page to the owner.
    void Enter(const State& c, uint64_t now);

    // ce_tick(): driven from boot's Session tick while choose is on the end
    // stage. START A NEW CLAN hands back to choose; BACK closes the side page.
    void Tick(uint64_t now);

    void Reset();

} // namespace net::clan::end
