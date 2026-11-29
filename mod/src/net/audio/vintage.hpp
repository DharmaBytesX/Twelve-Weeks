#pragma once

// Sole native owner of the Vintage Rifle gunshot (ported from tools/ext/vintage.c).
// The Part I hunting-rifle wave (t2r-maps/part1/p1-vintage.pcm, staged with the Part I
// pack by the launcher) plays our shot 2D and the other players' shots on their puppets
// at 15..150 m; with no wave the hunting rifle's own TLOU2 shot event is played at the
// joint instead, so the gun is never silent. No new wire message; the peers' firing
// byte, weapon id and body come from the existing replicated player state.
//
// TO1_VINTAGE_BUILT is the cutover, default-off here: the ext still owns this feature
// until the packaged rifle-vintage data and the generated bolt carrier header
// (tools/ext/vintage_bolt_built.h, see vintage-data.hpp) have been verified. Building
// the mod with -DTO1_VINTAGE_BUILT=1 enables the native owner; boot::ExtLoaded()
// yields every entry to the ext while it is loaded. Logs are tagged "[VINTAGE] ...".
//
// Pure shot rules live in vintage-core.hpp (untouched); the runtime PCM loader lives in
// vintage.cpp, with the optional private-data guards in vintage-pcm.hpp /
// vintage-data.hpp.

#ifndef TO1_VINTAGE_BUILT
#define TO1_VINTAGE_BUILT 0
#endif

namespace net::audio::vintage {

    // The feature is live only in a built native mod, with no ext loaded, in a running match.
    bool Enabled() noexcept;

    // One attempt per tick: load the Part I wave if it has not been tried yet, then poll
    // our clip and each peer's firing byte. Called from boot::FrameTick.
    void Tick();

    // Clear the own clip/weapon latch, the peer firing edges and the shot log cap.
    // The loaded PCM, the sidecar gains and the one-shot load attempt survive.
    void Reset() noexcept;

} // namespace net::audio::vintage
