#pragma once

// Native sole owner of tools/ext/joelmm.c (Joel locomotion on male lives), kept
// inert because the generated Joel paks / `joelmm_built.h` are not in this tree.
// The pure names, record layout and selection rules live in joelmm-core.hpp.
//
// BUILT WITH THE PAKS: define JOELMM_BUILT=1 (a private generated header is
// included below when present) and supply the resident material records. The
// owner then scans committed writable non-image regions for the 0x708-byte
// settings records, caches up to 16 slots per set and rewrites the name qword at
// +0x6f8. A female life or t2r-no-joel-mm.txt restores the stock sid. The scan
// runs on a below-normal-priority thread, exactly like the ext.
//
// WITHOUT THE PAKS (this checkout): Tick()/Reset() are no-ops. Rewriting the
// sids would point the matcher at pose databases that are not resident (the
// ext's night70 finding: sprint carried on walking with no movement key held).
// The faction-look / female producer is not ported, so SetFemale(bool) is the
// explicit seam for a future owner.

#include "joelmm-core.hpp"

#include <cstdint>

namespace net::match::joelmm {

    // Producer seam for the life-in-progress gender. Defaults to male (the ext's
    // faction_looks_off() answer on a stock build). Call before the spawn.
    void SetFemale(bool female) noexcept;

    void Tick(uint64_t nowMs, uint64_t frame) noexcept;
    void Reset() noexcept;

} // namespace net::match::joelmm
