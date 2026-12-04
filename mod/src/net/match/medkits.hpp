#pragma once

#include "medkits-core.hpp"

#include <cstdint>

// Native `medkits.c`: health kits + respawn. MSG_MEDKIT 0x67, per-player
// (t2r-medkit-shared), `t2r-no-medkit-respawn`. Generated `medkits.h` table
// shipped as `medkits-table.hpp`; `RegisterSpot` adds maps.
namespace net::match::medkits {

    struct SpawnArgs { const char* item; float pos[3]; uint64_t count; int kit; int cycle; };
    using SpawnFn = uint64_t (*)(const SpawnArgs&);
    using RemoveFn = void (*)(uint64_t);
    void SetSpawnFn(SpawnFn fn);
    void SetRemoveFn(RemoveFn fn);

    void Reset();
    void Tick(uint64_t now);
    void OnEvent(uint8_t senderSlot, const uint8_t* data, uint8_t size);

    int  RegisterSpot(const float p[3]);
    void NoteHealthKitQty(int qty);   // engine health-kit count seam
    void NotePickup(int kit);         // local pickup
    bool Shared();                    // t2r-medkit-shared.txt

} // namespace net::match::medkits
