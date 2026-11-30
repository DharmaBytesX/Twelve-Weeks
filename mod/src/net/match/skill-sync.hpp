#pragma once

// Native peer-skill owner (ext MSG_SK_SYNC 0x50). The core owns the validated
// rows, LP check and effective-skill expansion; this header is the only seam
// the audio consumers need.
//
// No new network message: the pinned byte is NEVT_SKILLS in net-protocol.hpp.
// Ticks belong in boot::FrameTick(), resets in net::replication::ResetRuntime().

#include "skill-sync-core.hpp"

#include <cstdint>

namespace net::match::skill_sync {

    void Tick();
    void OnEvent(uint8_t senderSlot, uint8_t type,
                 const uint8_t* data, uint8_t size);

    // Effective level of a peer's skill; 0 for an unknown / stale peer. The
    // Agility accessor is what remote footsteps use (byte 8 includes Lone Wolf).
    int AgilityLevel(int slot) noexcept;
    int SkillLevel(int slot, int id) noexcept;

    // True until the peer's MSG_SK_SYNC feed goes stale. Gift receipt treats an
    // unknown peer optimistically but a KNOWN peer without Crafter II as a lie.
    bool PeerKnown(int slot) noexcept;
    int  KnownSkillLevel(int slot, int id) noexcept;

    // Local equivalents, expanded through the same core rules as the wire feed:
    // the four authored rows plus Jack of All Trades and Lone Wolf grants.
    // Gift cadence / carry caps must read EFFECTIVE levels, not raw rows.
    bool LocalAlone() noexcept;
    int  LocalEffectiveLevel(int id) noexcept;

    void Reset();

}
