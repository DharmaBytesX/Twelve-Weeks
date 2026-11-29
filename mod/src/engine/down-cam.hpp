#pragma once

// Native owner of the downed camera. Port of tools/ext/downcam.c's authored
// ("SP down-cam") branch: candidate selection, the hold, the springs / lens
// and the smoothstep hand-back, plus a NEW write-capable render-camera filter
// at FUN_141477750 (RVA 0x1477750). The read-only engine::render_camera
// observer at +15 bytes is left untouched and keeps observing our result.
//
// Inert by default: the authored track table is private (down-cam-tracks.hpp),
// t2r-sp-down-cam.txt is the opt-in, t2r-no-down-cam.txt disables, and the
// native owner yields completely while boot::ExtLoaded() is true. The default
// shake / torso-dip path remains with the ext / render-camera chain.
//
// Install() is safe to call twice. Tick() is called once per gameplay frame;
// Reset() clears state (level reload / test helper).

namespace engine::down_cam {

    void Install();
    void Tick();
    void Reset();

} // namespace engine::down_cam
