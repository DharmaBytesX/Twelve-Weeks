#pragma once

// Native sole owner of tools/ext/expbow2013.c. Pure burst / arrow rules live in
// expbow2013-core.hpp; this header is the engine-facing surface.
//
// boot::FrameTick() calls Tick(), net-replication.cpp dispatches
// NEVT_EXPBOW_BURST (0x7B) to OnEvent() and ResetRuntime() calls Reset().
// Every entry yields while t2r-ext.dll is loaded; the two ext sidecars are
// read-only. Launcher blasts are handed to the explosives2013 owner.

#include "explosives2013.hpp"

#include <cstdint>

namespace net::match::expbow2013 {

    void Tick();
    void OnEvent(uint8_t senderSlot, const uint8_t* data, uint8_t size);
    void Reset();

    // Called once for our own explosive arrow / Launcher blast. Lifts the impact
    // point, broadcasts the 13-byte NEVT_EXPBOW_BURST and enqueues victim-side
    // judging (explosives2013::QueueLauncher for Launcher blasts).
    void NoteDetonation(const float pos[3], bool launcher);

} // namespace net::match::expbow2013
