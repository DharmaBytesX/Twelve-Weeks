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

    // build-202 hc_ping_tick send side. `slot` a downed teammate. Cooldown
    // kPingCdMs; `t2r-no-downed-ping.txt`; in match; not downed. Sends
    // NEVT_HELPCALL [kPing][slot], marks + rushes. Caller supplies the aim
    // (native `hc_aimed_downed` tag_project seam is not auto-driven).
    bool SendPing(uint8_t slot);

    // NEVT_HELPCALL receive path.
    void OnEvent(uint8_t senderSlot, const uint8_t* data, uint8_t size);

    // Session / level reset: drop marks, cooldowns and the button latch.
    void Reset();

    // A live marker over a downed teammate (ext g_hc_mark). `help` says the downed
    // player called it themselves. Returns false once the mark expired.
    bool Mark(uint8_t slot, bool& help);

    // The downed teammate we pinged ourselves (ext g_hc_rush: sprint bypass while
    // running towards them), or -1.
    int RushSlot();

    // ext hc_rush_towards: with a live rush, sprint bypass while moving towards
    // the body (cos>=0.8, d>2, v^2>=0.25). Clears rush if no longer downed.
    bool RushTowards(float vx, float vz);

    // build-202 hc_glow_of: the glowing-name / body-outline driver. `slot` a
    // downed teammate with a live mark, in a match. `pulse` = fade * (0.35 +
    // 0.65 * hc_beat(ph)); `help` = own-call (red, faster 1.1 s vs amber 1.4 s).
    // Returns false when no glow. Native nametag / highlight_hook consumer seam.
    bool GlowOf(uint8_t slot, float& pulse, bool& help);

    // build-202 hc_tag_line text: "+ 23 m" / "+ CALLING FOR HELP  23 m".
    // `dist` metres (rounded); `help` own call. Rendering stays a native
    // nametag consumer seam (no native hc_text_c here).
    void TagLine(char* out, size_t n, float dist, bool help);

    // build-202 t2r-no-tags: with nametags off the old plain marker may draw;
    // with them on the name/outline glow is used instead (hc_draw `!g_no_tags`).
    bool NoTags();

} // namespace net::helpcall
