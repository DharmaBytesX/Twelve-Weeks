#pragma once

// Native sole owner of tools/ext/immersion.c's remaining SP-feel scope: our own
// breath / effort voice plus the health screen, stun blur, end-of-match mix and
// the heartbeat / tinnitus / blast-muffle cores. The near-miss split row stays in
// net/audio/near-miss.* and is deliberately not touched here.
//
// All timings, hysteresis, envelopes and line picks live in immersion-core.hpp
// and immersion-feel-core.hpp; this header is only the feed / query surface.
// boot::FrameTick() calls Tick() in the Audio phase; net-replication.cpp calls
// Reset() on session reset. boot::ExtLoaded() yields every entry point while the
// legacy ext is the bridge.
//
// Sinks that exist in this tree are live: `say` on SID("player") for the voice,
// override-render-settings for the health screen / stun blur and
// set-per-frame-mixer-override for the end duck. Heartbeat / tinnitus waves need
// the private sp_hud_audio data and stay behind TO1_SP_HUD_PCM
// (immersion-pcm.hpp). The blast producer (camera shake + world muffle + tinnitus)
// is exposed as NoteBlast() because this tree has no general explosion-note hook;
// it is inert until a producer calls it. The sidecars are read-only.

#include "immersion-core.hpp"
#include "immersion-feel-core.hpp"

#include <cstdint>

namespace net::audio::immersion {

    // Stamp an own throw (molotov / bomb / bottle). `nowMs` is GetTickCount64;
    // the core only plays a throw line inside 400 ms of the stamp. The native
    // feed comes from bomb_roll.cpp's throw-projectile hook (slot < 0 = ours).
    void NoteThrow(uint64_t nowMs) noexcept;

    // General blast-note producer seam (ext imm_blast_note). `kind` follows the
    // ext's EX13_* values (kind 2 = molotov: shake only). No caller exists yet in
    // the native tree, so the blast / shake / muffle path stays dormant.
    void NoteBlast(int kind, const float pos[3]) noexcept;

    void Tick(uint64_t now);
    void Reset();

} // namespace net::audio::immersion
