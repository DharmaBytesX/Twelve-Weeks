#pragma once

// Native sole owner of the ported TLOU2 single-player "feel" features
// (tools/ext/feel.c): blood trails + pools, wounded gait, injured overlay,
// walk key and visual-only additive hit reactions. Pure rules are in
// feel-core.hpp; locators, frames, particles, script calls, slots, sidecars
// and the wire stay in feel.cpp.
//
// Every entry point yields while boot::ExtLoaded(), so a loaded t2r-ext.dll
// keeps its own features. The caller wires Install() once (after the other net
// hooks), Tick() from the frame tick and Reset() from the session reset; the
// victim-damage producer calls NoteVictimHit(). The byte is pinned HERE as
// kMsgHitReact (0x73); net-protocol.hpp mirrors it as NEVT_HITREACT for dispatch only,
// with no opcode renumbering.
//
// All nine sidecars are read-only. The victim decides its own reaction and
// broadcasts the 2-byte clip id / flags packet on kBroadcastSlot (0xFF).

#include "feel-core.hpp"

#include <cstdint>

namespace net::match::feel {

    // ext MSG_HITREACT: [u8 clip id 0..18][u8 flags, bit0 = heavy].
    inline constexpr uint8_t kMsgHitReact = 0x73;
    inline constexpr uint8_t kBroadcastSlot = 0xFF;

    void Install();
    void Tick();
    void Reset();

    bool Installed() noexcept;

    // A hit that reached US: queues a visual-only reaction. `slot` is the
    // attacker's net slot, `weapon` its replicated sid, hpBefore/After are the
    // victim's health across the hit. Everything is re-checked here; the tick
    // picks zone / direction / stance and plays the gesture. Also called by
    // the melee-hit path (via bloodbuild::NoteMeleeBlow by the caller).
    void NoteVictimHit(uint8_t slot, uint64_t weapon, float damage,
                       float hpBefore, float hpAfter);

    // Native receive path for opcode 0x73: validates len >= 2, clip < 19 and
    // sender < kMaxNetPlayers, then queues the clip on that player's puppet.
    void Handle(uint8_t sender, const uint8_t* data, uint8_t len);

} // namespace net::match::feel
