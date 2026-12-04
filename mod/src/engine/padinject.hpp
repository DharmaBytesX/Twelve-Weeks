#pragma once
#include <cstdint>
// Native `padinject` seam: virtual pad command injection. `Press` requests a
// command; `Tick` applies it. (full Joypad::Update reader hook is a native seam;
// `DC::JOYPAD_COMMAND_ACTIVE` + injected command table.)
namespace engine::padinject {
    bool Press(const char* command, uint64_t ms);
    bool PressHeld(const char* command, uint64_t ms);
    bool Active(const char* command);
    void Tick(uint64_t now);
    void Reset();
}
