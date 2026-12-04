#pragma once

#include "placed-bomb-core.hpp"

#include <cstdint>

// Native `placedbomb2013.c`: 2013 placed proximity nail bomb. `t2r-no-placed-bomb`,
// `t2r-old-trap`, `t2r-pb-pipe-look`, `t2r-pb-pipe-blast`, `t2r-trap-vol`, `t2r-dev-plant`.
namespace net::match::placed_bomb {

    using SpawnFn = uint64_t (*)(const char* weaponSid, const float pos[3], const float normal[3]);
    using RemoveFn = void (*)(uint64_t);
    using BlastFn = void (*)(const float pos[3], float radius, int ownerSlot);
    void SetSpawnFn(SpawnFn fn); void SetRemoveFn(RemoveFn fn); void SetBlastFn(BlastFn fn);

    void Reset(); void Tick(uint64_t now);
    void OnEvent(uint8_t sender, const uint8_t* data, uint8_t size);

    bool Place(const float pos[3], int ownerSlot, int bombExpert=0, int explosionExpert=0); // returns id
    void Trigger(uint16_t id, int bySlot); void Shot(uint16_t id); void Remove(uint16_t id);
    // 3-D proximity: enemy `slot` at `pos` inside `radius` triggers `id`.
    void NoteProximity(uint16_t id, int slot, const float pos[3], bool friendly);

    bool MineNear(const float p[3], float r);   // pb_mine_near
    bool Off();
    int  Count();

    // native `pb_spawn_sp` seam uses SpawnFn; `t2r-old-trap` pipe look.
    uint16_t NextId();

} // namespace net::match::placed_bomb
