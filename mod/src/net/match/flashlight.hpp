#pragma once

#include <cstdint>

namespace net::match::flashlight {

    // Resolve and validate the pinned winmm turn-off site once, after the ext
    // presence answer has settled. Does nothing while t2r-ext.dll is loaded.
    void Install();

    void Tick();
    void OnEvent(uint8_t senderSlot, const uint8_t* data, uint8_t size);
    void Reset();

} // namespace net::match::flashlight
