#pragma once

#include "down-cam-core.hpp"

namespace engine::down_cam::data {

// tools/dcam_gen.py -> dcam_tracks.h is PRIVATE and is not shipped here. The
// owner below is inert without it (zero tracks => no candidates => no camera).
//
// A build that owns the generated data defines TO1_DATA_DOWN_CAM_TRACKS and
// supplies these two symbols from its own translation unit. This header never
// includes the absent header unconditionally, so the default build needs no
// private data to compile or link.

#if defined(TO1_DATA_DOWN_CAM_TRACKS)
    extern const core::Track kGeneratedTracks[];
    extern const size_t      kGeneratedTrackCount;

    inline const core::Track* Tracks(size_t* count) noexcept
    {
        if (count) *count = kGeneratedTrackCount;
        return kGeneratedTracks;
    }
#else
    inline const core::Track* Tracks(size_t* count) noexcept
    {
        if (count) *count = 0;
        return nullptr;   // no authored tracks: BeginDown has no candidates
    }
#endif

} // namespace engine::down_cam::data
