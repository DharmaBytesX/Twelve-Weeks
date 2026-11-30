#pragma once

#include <cstdint>

namespace net::match::flame2013 {

    inline constexpr uint8_t kMsgFlame = 0x90; // 1 byte

    void Install();
    void Tick();
    void OnEvent(uint8_t senderSlot, const uint8_t* data, uint8_t size);
    void Reset();

    // Did the engine's npc-fire-weapon replay fire on this slot's puppet within
    // the last `withinT60` ticks (engine::frame::T60 units)? Mirrors the ext's
    // g_fl_eng[] observation; false while the ext owns, for an invalid slot, or
    // when no engine fire has been seen. Useful for an FX fallback, not needed
    // by the damage path (which owns the visible flame itself).
    bool EngineFireSeen(int slot, uint64_t withinT60);

} // namespace net::match::flame2013
