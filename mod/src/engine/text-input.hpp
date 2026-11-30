#pragma once

#include <cstddef>
#include <cstdint>

// One shared keyboard sampler for every native text field (chat, the FRIENDS
// add-name and MESSAGES lines, and the GEAR UP loadout name box). It owns the
// one "a text field is active" gate, so two panels cannot both claim the keyboard.
//
// When t2r-ext is absent, Install() adds the gearup13.c pair: a dedicated-thread
// WH_KEYBOARD_LL hook (with to-unicode layout translation, eaten-key up tracking
// and a 500 ms poll watchdog / 1500 ms thread stop) plus a gate on the game's
// GetRawInputData import for systems where the low-level hook never sees a key.
// While no field is active both pass everything through, and when neither could
// be installed the sampler falls back to polled Win32 state + ToUnicode, exactly
// as before. The ext's own hook stays authoritative while the ext is loaded.
//
// BeginFrame() is called once from boot::FrameTick, before any panel Tick(). Panels
// then read Down/Edge and drain Next() for printable characters.

namespace engine::text_input {

    // Install once after NetTick() has settled ExtLoaded() (the caller gates it).
    // Idempotent: the low-level hook thread itself is started lazily by Begin().
    void Install();

    enum class Owner : uint8_t {
        None    = 0,
        Chat    = 1,
        Friends = 2,
        GearUp  = 3,
    };

    struct Key {
        int      vk = 0;
        uint32_t ch = 0;      // translated Unicode point, 0 for control / unmapped keys
        bool     down = true; // currently only rising edges are queued
    };

    void BeginFrame();

    bool Down(int vk);
    bool Edge(int vk);
    // Read and clear one key's rising edge. Used for keys that must not also reach the
    // menu (chat's Enter-to-open / Enter-to-send).
    bool TakeEdge(int vk);

    bool Next(Key& out);

    // UTF-8 clipboard paste, shared by every editor. false = no text / no focus.
    bool Paste(char* out, size_t cap);

    // Only one owner may hold the typing gate; Begin returns false for a second one.
    bool Begin(Owner owner);
    void End(Owner owner);
    bool Active();
    Owner Holder();

    void Reset();

} // namespace engine::text_input
