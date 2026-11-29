#pragma once

// Native sole owner of tools/ext/weather.c: host-authoritative random blizzards
// on the winter map. All schedule / wire / ramp / easing / layer / doorway /
// wind-pin / bed rules live in weather-core.hpp; this header is the engine seam.
//
// boot::FrameTick() calls Tick() in the Session phase (after NetTick settled the
// host/client role); net-replication.cpp calls OnWire() for NEVT_WEATHER (0xAC)
// and Reset() on session reset. Tick() lazily calls Install() once the ext is
// known not to be loaded. OnWire() is the only receiver -- the payload is decoded
// by the tested core, so a short pod or unknown version is ignored.
//
// LIVE: the three SP blizzard render layers (eased 20 s ramp), the persistent
// wind-direction pin on the three fixed patrol symbols, the region-gate / bed
// lifecycle hooks and the 4-byte host strength pod. t2r-no-weather.txt,
// t2r-weather-force.txt, t2r-weather-linear.txt, t2r-weather-layers.txt,
// t2r-weather-dirpin.txt, t2r-no-weather-audio.txt and t2r-no-bed-fade.txt are
// read-only switches, as in the ext.
//
// DATA-FED (guarded by weather-data.hpp): a build with
// T2R_DATA_SP_LIGHTING / TO1_WEATHER_SP_DATA supplies the generated
// sp_lighting.h tables (openings, hold symbols, interior volumes). Tick()
// resolves the active table by lobby map name, registers its boxes and hold
// symbols, and derives the interior test from the render camera and the convex
// volumes. The baseline build has none of that data, so the producer seams
// below remain the only source and the doorway distance is 0 (open air).
//
// PRODUCER-FED:
//   AddOpening() / SetCameraInside() / NoteCameraJump() supply the opened
//   doorway AABBs and interior test when generated data is absent. Until they
//   are called the doorway distance is 0 (open air), so the fog distances keep
//   their stock values. AddHoldSymbol() supplies extra camera-hold symbols for
//   the wind pin; the three fixed symbols are always pinned.
//
// The doorway distance uses the native final render camera observer
// (engine/render-camera.hpp) instead of the ext's g_imm_cam snapshot; its 300 ms
// freshness is slightly stricter than the ext's 500 ms. The indoor weight used
// by t2r-weather-gate.txt is binary (inside / outside) for the same reason.

#include "weather-core.hpp"

#include <cstdint>

namespace net::match::weather {

    // NEVT_WEATHER 0xAC body. `senderSlot` is accepted but the ext trusts any
    // peer's pod; the host's own planner re-decides its target each frame.
    void OnWire(int senderSlot, const uint8_t* data, uint8_t size) noexcept;

    // Called every frame. Lazily installs the region hooks once, then drives the
    // storm ramp, wind pin, doorway shift, layers and bed lifecycle.
    void Tick(uint64_t now) noexcept;
    void Reset() noexcept;

    // ---- producer seams for private / generated data -------------------------
    // Opened doorway box {min x/y/z, max x/y/z} for the active match. Returns
    // false when the box is malformed or the bounded registry is full.
    bool AddOpening(const float box[6]) noexcept;
    void SetCameraInside(bool inside) noexcept;
    void NoteCameraJump() noexcept;
    // Extra symbol to pin alongside core::kDirSymbols (copy made; bounded).
    bool AddHoldSymbol(const char* sym) noexcept;

    // Region-gate / bed lifecycle hooks. Idempotent, yields while the ext owns
    // the exe, and refuses to install when any pinned prologue differs.
    void Install() noexcept;

    // 2-bit mask of beds currently switched on (bit 0 middle, bit 1 blizzard).
    // Consumed by the gate hooks; useful for diagnostics.
    [[nodiscard]] int BedMask() noexcept;

} // namespace net::match::weather
