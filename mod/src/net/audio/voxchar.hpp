#pragma once

// Native owner of voxchar (ported from tools/ext/voxchar.c): a player body
// whose head has no voice gets its faction's voice group.
//
// No new wire message: every controller is judged locally from engine state
// already on this client. boot::ExtLoaded() yields every public entry while the
// legacy ext is loaded. The hook installs once after engine::frame::Count() >= 3
// and stays installed; Reset() clears pending state only.

#include <cstdint>

namespace net::audio::voxchar {

    void Tick(uint64_t nowMs);
    void Reset();

} // namespace net::audio::voxchar
