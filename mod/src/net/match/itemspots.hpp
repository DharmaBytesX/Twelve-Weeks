#pragma once

#include "itemspots-core.hpp"

#include <cstdint>

// Native `itemspots.c`: random respawning pickups at hand-placed spots.
// Deterministic rolls (seed, spot, roll); host first-claim wins; shared spots
// per-player; supply satchel; `t2r-no-itemspots.txt`, `t2r-no-satchel*`,
// `t2r-map-satchels.txt`, `t2r-scav-satchel-old.txt`, `t2r-no-satchel-scale.txt`.
// No generated map table is shipped; RegisterSpot() is the native seam.
namespace net::match::itemspots {

    // Native spawn / remove / consume seams (no generated SceneEditor table).
    struct SpawnArgs {
        const char* item = nullptr;
        float pos[3] = {0, 0, 0};
        float q[4] = {0, 0, 0, 1};
        uint64_t count = 1;
        int spot = -1, roll = 0, slot = -1;
        uint64_t handle = 0;
    };
    using SpawnFn   = uint64_t (*)(const SpawnArgs& args);      // returns handle
    using RemoveFn  = void (*)(uint64_t handle);
    using ConsumeFn = void (*)(int slot, const char* item, uint64_t count);

    void SetSpawnFn(SpawnFn fn);
    void SetRemoveFn(RemoveFn fn);
    void SetConsumeFn(ConsumeFn fn);

    void Reset();
    void Tick(uint64_t now);
    void OnEvent(uint8_t senderSlot, const uint8_t* data, uint8_t size);

    int RegisterSpot(const core::Spot& s);   // returns spot index or -1
    void ClearSpots();

    void NotePickup(int spot, int roll, int slot);   // pickup taken; CLAIM / shared respawn
    void NoteScavenger(bool scavenger2);             // Scavenger II+ satchel seam

    uint32_t Seed();
    bool Off();

} // namespace net::match::itemspots
