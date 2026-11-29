#pragma once

// Native sole owner of tools/ext/mpsnow.c (winter-map garment snow + Seraphite
// hoods). All constants / melt rules live in mp-snow-core.hpp. This tree does
// not ship the re-pointed material tables, so Tick()/Reset() are inert until a
// private `mp_snow_built.h` defines T2R_MP_SNOW_BUILT=1 and the generated tables
// (`MP_SNOW_TABLES`, `MP_SNOW_NTABLES`, `MP_SNOW_WINTER_LOOKS`) are supplied.
//
// With no generated data, writing the tables would leave every garment at the
// build default 1.0 (full snow) instead of the intended 0.20 -- the ext's own
// "never touched is not no snow" warning -- so the owner must stay off.
//
// `SetAllIndoor(bool)` is the melt producer seam: the ext counted the camera and
// every peer body against its interior volumes; this tree has no interior table
// ported, so a future owner supplies the verdict. Sidecars are read-only.

#include "mp-snow-core.hpp"

#include <cstdint>

namespace net::match::mp_snow {

    // Producer seam for "every body in the match is indoors" (ext mpsnow_all_indoor).
    void SetAllIndoor(bool allIndoor) noexcept;

    void Tick(uint64_t nowMs, uint64_t frame) noexcept;
    void Reset() noexcept;

} // namespace net::match::mp_snow
