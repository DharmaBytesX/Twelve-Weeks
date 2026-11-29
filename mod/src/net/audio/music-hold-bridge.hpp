#pragma once

// The engine-facing sink for the pure music_hold state. The ext called
// play-music-stinger / get-current-music-playlist directly; native features
// only talk to music_hold, and this adapter is the one place that issues the DC
// calls. Installed once from boot::PreNet(); there is no state to reset.

namespace net::audio::music_hold_bridge {

    void Init();

}
