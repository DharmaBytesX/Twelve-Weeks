#pragma once
#include <cstdint>
#include <cstddef>
#include <windows.h>
// Native `keybind.c`: PUSH TO TALK / MARK rebind + raw-input gate.
namespace engine::keybind {
    void KeyName(int vk, char* b, int n);
    bool KeyGlyph(int vk, char* b, int n);
    int PttVk();
    int MarkVk();
    void SetPttVk(int vk);
    void SetMarkVk(int vk);
    bool GateActive(uint64_t now);
    void NoteGate(uint64_t until);
    uint64_t GateUntil();
    void Tick(uint64_t now);           // MARK key -> flashlight-toggle + gate
    void Reset();
    // raw-input gate hooks used by engine::text_input
    bool NoteKeybindMouse(bool gate, uint16_t& flags, uint8_t& mdown, int b);
}
