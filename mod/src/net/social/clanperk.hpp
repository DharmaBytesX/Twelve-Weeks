#pragma once

#include "clanperk-core.hpp"

#include <cstdint>

// Native owner for tools/ext/clanperk.c: the clan's 0xE1 "pk=" surplus, the
// struggle-driven spawn grants, the passive sprint / bleed effects, the report
// counters and the gear-up line. The pure rules live in clanperk-core.hpp;
// inventory, ammo, widgets, sound and clocks stay here and yield to t2r-ext.
//
// Every use is booked through net::clan::NotePerkUse(), so the 0xE2 report
// appends labels 31 / 32 exactly like ext cp_report_labels(); Report() clears
// the counters. The private perk-voice PCM assets are not shipped, so the
// member voice line is an inert seam (documented in the .cpp).
namespace net::clan::perk {

    // Once per frame from boot::Session, only while a match can be live.
    void Tick(uint64_t now);

    // End of NetPlayers::GiveLocalLoadout(): one grant per struggling streak.
    void OnSpawn();

    // ev_down: downer / victim slots, including 255 when unknown.
    void NoteDown(uint8_t downer, uint8_t victim);

    // The sprint meter emptied for the first time this match.
    void NoteExhausted();

    // Fortitude-equivalent bleed-out stretch for a player without Fortitude.
    float BleedMultiplier();

    // clancard's card began sliding (or the toast fallback fired): stinger now,
    // voice 500 ms later (the voice asset is absent, so no PCM is produced).
    void CardStarted(int perk, bool female);

    // The GEAR UP line: "YOUR CLAN SENT: medkit x2 (Tyler), ...", "" when idle.
    const char* GearUpLine();

    // Match arm (net::gui2::StartMatch) and session teardown.
    void Reset();

} // namespace net::clan::perk
