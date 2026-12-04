#pragma once

#include <cstdint>

// Native owner of the Crafter gift wire (tools/ext/gift.c) when t2r-ext.dll is
// absent. boot::ExtLoaded() is the only cutover: every send, inventory write,
// award and prompt feed here no-ops while the ext is loaded.
//
// Wire bytes are the ext's exact values from net-protocol.hpp:
//   NEVT_GIFT_STOCK 0x56 [u8 roomMask & 0xF]        to everyone
//   NEVT_GIFT       0x53 [u8 kind]                  giver -> receiver
//   NEVT_GIFT_ACK   0x57 [u8 1 taken / 0 refused]   receiver -> giver
// No hook, detour, toggle or low net event is added.
namespace net::gift {

    inline constexpr bool kEnabled = true;

    void Install();
    void Tick();
    void OnEvent(uint8_t sender, uint8_t type, const uint8_t* data, uint8_t size);
    void Reset();
    bool Installed() noexcept;

    // Native crafting producers replace the ext's sk_crafter_gift: craft-menu
    // quantity edges call NoteCrafted with the effective Crafter cadence
    // (III = every 2nd, II = every 3rd, below II discards progress; the
    // t2r-no-crafter-gift.txt opt-out clears the box), and a 0 -> 1 gift item
    // edge calls NoteGiftKind. NoteCrafted grants the box, tops the radial count
    // to the carried box plus its queue, and waits behind a carried one.
    void NoteGiftKind(int kind);
    void NoteCrafted(int kind);

    // build-202 `g_in_spawn` seam: suppress no-Crafter-II clearing while in the
    // spawn-kit window. No native producer is wired yet (default false).
    void SetInSpawn(bool inSpawn);

} // namespace net::gift
