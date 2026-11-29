#pragma once

#include "clancard-core.hpp"

#include <cstdint>

// Native owner for tools/ext/clancard.c: the spawn-only perk-pop card and the
// ESC-menu CLAN NEWS rows. The pure wording / parse / animation core is
// clancard-core.hpp; every widget, sound and timing seam is here.
//
// The ext's cc_show() return contract is kept exactly:
//   1 = queued (the caller must not fall back to a toast),
//   0 = no widgets in this GUI pak (fall back),
//   2 = not a spawn moment (drop silently).
// Both owners yield while t2r-ext.dll is loaded. The perk-pop widgets only
// exist in the private GUI pak; without them Show() returns 0 and the perk
// owner uses the styled notification toast instead.
namespace net::clan::card {

    int  Show(const core::Card& c, bool spawnMoment);
    bool Busy();                 // a card is queued or on screen (buy-hint lane owner)
    void Tick(uint64_t now);     // once per frame from boot::Session
    void Reset();                // session teardown

} // namespace net::clan::card
