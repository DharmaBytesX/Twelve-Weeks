#pragma once

#include <cstdint>

// Native owner of tools/ext/helpcall.c: the downed-teammate ping / call feature on
// NEVT_HELPCALL (0x9D). Pure rules live in helpcall-core.hpp.
//
// The wire is [u8 kind 1 ping / 2 help][u8 downed slot]; a call is always sent by
// the downed player and a ping by a standing teammate. This module handles the
// receive side (marker state + "needs a revive" notice) and the local call button
// while downed. It yields to the legacy ext whenever boot::ExtLoaded().
//
// Honest gaps, all documented at the call sites:
//   - the enemy-mark button latch (exe 0x18013A7D0) has no native seam, so a ping
//     cannot be produced locally (receiving one still works);
//   - there is no native world prompt (ext world_prompt "Call for help" glyph), so
//     the prompt is not drawn; the call button itself is read;
//   - the voice lines (VX_ALLYDOWN / VX_DOWNED) have no native mapping.

namespace net::helpcall {

    // pings a local standing player makes against one target (ext g_hc_ping_ready).
    void Tick();

    // NEVT_HELPCALL receive path.
    void OnEvent(uint8_t senderSlot, const uint8_t* data, uint8_t size);

    // Session / level reset: drop marks, cooldowns and the button latch.
    void Reset();

    // A live marker over a downed teammate (ext g_hc_mark). `help` says the downed
    // player called it themselves. Returns false once the mark expired.
    bool Mark(uint8_t slot, bool& help);

    // The downed teammate we pinged ourselves (ext g_hc_rush: sprint bypass while
    // running towards them), or -1. Always -1 until a native ping producer exists.
    int RushSlot();

} // namespace net::helpcall
