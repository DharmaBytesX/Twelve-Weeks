#pragma once

// Native sole owner of tools/ext/dragon2013.c. Pure burn / wire rules live in
// dragon2013-core.hpp; this header is the engine-facing surface.
//
// boot::FrameTick() calls Tick(), net-replication.cpp dispatches NEVT_DRAGON
// (0xB7) to OnEvent() and ResetRuntime() calls Reset(). hit-rel.cpp calls
// NoteSentHit() for every 22-byte type-3 hit we send. Every entry yields while
// t2r-ext.dll is loaded, and the two ext sidecars are read-only.

#include <cstdint>

namespace net::match::dragon2013 {

    void Tick();
    void OnEvent(uint8_t senderSlot, const uint8_t* data, uint8_t size);
    void Reset();

    // Called by net::match::hitrel::SendHit before the hit goes out. Own burn
    // ticks are rejected by their ammo SID and by the in-progress guard, so a
    // tick can never re-ignite its own target.
    void NoteSentHit(const uint8_t* buf, uint64_t len, uint8_t victim);

} // namespace net::match::dragon2013
