#pragma once

#include <cstdint>

namespace net::match::explosives2013 {

    inline constexpr uint8_t kMsgBlastRes = 0x93; // victim -> thrower, 5 bytes

    void QueueLauncher(const float pos[3], uint8_t thrower);
    void Tick();
    void OnEvent(uint8_t senderSlot, const uint8_t* data, uint8_t size);
    void Reset();

} // namespace net::match::explosives2013
