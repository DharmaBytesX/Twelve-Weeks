#pragma once

// Native sole owner of the ported directional death reaction (ext deathreact.c).
// The pure rules live in death-react-core.hpp; locators, clip lengths, frames,
// wall time, slots, the wire and the engine calls stay in death-react.cpp.
//
// Every entry point yields while boot::ExtLoaded(), so the loaded t2r-ext.dll
// keeps its own announcements, clips and opt-in files. The caller wires
// Install() once after net::hooks::InstallMultiplayerHooks(), Tick() from the
// frame tick and Reset() from the session reset. The byte is pinned HERE as
// kMsgDeathReact (0x72); net-protocol.hpp mirrors it as NEVT_DEATHREACT for dispatch only,
// with no opcode renumbering.
//
// Burn FX / burning scream data (vox_burn.h, burnscream.h/.pcm) is private and
// absent in this tree: the native owner plays the burn DEATH CLIP but spawns no
// fire groups and requests no voice. No missing header is ever included.

#include "death-react-core.hpp"

#include <cstdint>

namespace net::match::death_react {

    // ext MSG_DEATHREACT. The byte is owned here; the shared protocol registry only
    // mirrors it for dispatch (wired by the caller).
    inline constexpr uint8_t kMsgDeathReact = 0x72;
    inline constexpr uint8_t kAnnounceSends = 3;    // ext sends the 5 bytes 3x
    inline constexpr uint8_t kBroadcast = 0xFF;     // kBroadcastSlot

    void Install();
    void Tick();
    void Reset();

    bool Installed() noexcept;

    // Lethal-hit entry. `kind` is one of core::DR_*; the owner re-derives the
    // weapon class from `weapon` and re-checks every gate. `attackerSlot` may be
    // 0xFF (unknown attacker: the direction falls back to front, as the ext
    // does for a flame kill without a shooter locator). Callers feed this from
    // the downed / lethal-hit path; the installed safetyhook also feeds the
    // standing engine-damage path.
    void OnOwnDamage(int kind, uint64_t weapon, uint8_t attackerSlot,
                     float damage, bool downed);

    // Native receive path for opcode 0x72; ignores everything while ext owns it.
    void Handle(uint8_t sender, const uint8_t* data, uint8_t len);

    // Seams for the caller's paired-move / health hooks (the ext withholds the
    // engine's Death anim and a pre-started puppet's lethal hp through hooks
    // owned by paired.c; those hooks are NOT installed by this module).
    bool OwnHoldActive() noexcept;              // withhold own Death anim side
    bool PuppetPreHold(int slot) noexcept;      // hold a lethal hp write on a puppet
    bool PuppetBusy(int slot) noexcept;         // hold a puppet's ragdoll hand-over

} // namespace net::match::death_react
