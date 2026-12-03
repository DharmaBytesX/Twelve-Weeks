#pragma once

#include <cstdint>

// Native owner of tools/ext/voipspike.c (dev-builds-only VOIP stage-2 spike): runtime PCM played
// positionally through the game's audio engine on a body joint, plus a waveOut reference copy, with
// QPC logging for capture alignment. Not the proximity VOIP feature.
//
// Engine seams used (no t2r-ext-abi / no raw VA code-patch architecture):
//   - play-sound-at-joint / play-sound-at-position via DC::Call<...> (engine script caller)
//   - engine::pcm::PlayAt / PlayRaw for the waveOut reference copy
//   - engine::object::JointLocator(SID("player"), "headb", ...) and NetPlayers::BySlot(s).npcSid
//     for head positions (ext finpos_handle / get-joint-locator)
//   - net::match::Get().InLiveMatch() for the in-match gate (ext match_substate()==6)
//   - engine::exe_side::Open("t2r-voip-spike.txt") for the opt-in sidecar
//   - safetyhook::create_inline at exe_base + 0x1ddbc10 for the SfxSpawnInfo range-raise wrapper
//     (ext wrote an inline trampoline at that RVA; we install a safetyhook inline hook instead)
//   - two engine data seams in engine/snd.hpp: the external-tone callback slot
//     (ext exe+0x9625ba0) and the snd group user-scale pointer (ext exe+0x1270a80 settings object).
//
// Private / engine-internal parts that this tree does not expose (bank-walk grain patching,
// master-volume group user scale) are declared as seams returning "not available" defaults so the
// feature compiles and its structure is ported; they are not fabricated.
// Opt-out: none beyond t2r-voip-spike.txt presence (dev builds only). Yields to boot::ExtLoaded().

namespace net::audio::voipspike {

    void Tick(uint64_t now);   // once per frame from boot::FrameTick
    void Reset();              // session / level reset
    bool Enabled();            // sidecar present and in a live match

    // Called by clipfx's cull logger (sfx_cull_log) to record the spawn cull reason of our burst
    // / control sound. `pp` is spawn info +0xf8; the sound sid lives at pp - 0xf8 + 0x80 = +0x80.
    void CullTap(uint32_t code, const uint8_t* pp, float v, float l);

    // Bank-walk grain-type patch (ext vsp_patch_all): patches the external-tone grain of every
    // loaded copy of `name` to type 0x38 (patch=1) or restores it to type 1 (patch=0). Returns the
    // number of copies patched; 0 when the bank-walk internals are not exposed in this build.
    int PatchGrainType(const char* name, int patch);

} // namespace net::audio::voipspike
