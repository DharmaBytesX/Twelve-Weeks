#pragma once

#include <cstdint>

// Native owner of tools/ext/interrogation_hud.c: the Interrogation HUD as
// widgets (under canvas.hudRoot). It only READS net::interrogation's state:
// the server reply, lockbox positions, the running interrogation / unlock
// progress. Widgets: t2rIntHud, t2rIntMk0, t2rIntMk1, t2rIntPr; t2rIntRn is
// optional. A pak without them falls back to a plain text HUD; missing widgets
// / assets fail closed. Opt out: t2r-no-int-hud.txt.
//
// Pure rules (segment count, pip count, ring pieces, progress fraction,
// distance text, IH_* constants) live in interrogation-hud-core.hpp. This owner
// supplies guarded widget writes; it has NO attachable-widget dependency and no
// native world-to-screen projection seam, so markers are placed only when the
// engine widget already tracks the safe (pivot writes fail closed) -- the text
// fallback keeps the intel readable. Draw() runs inside the match-HUD draw
// block of net::replication::Tick, next to net::notify::Draw().
//
// Honest gaps: no native tag_project / attachable-widget producer, generated
// widget JSON / GUI pak absent, LB stage icons (NTF_LB1O..NTF_LB3T) absent.

namespace net::interrogation_hud {

    // Draw the HUD this frame (guarded widgets + text fallback). No-op while
    // Interrogation is not live, ended, hidden, or opted out.
    void Draw();

    // World->screen `tag_project` seam. `c` = {x,y,z,1}; fills sx/sy (+scale).
    // `SetProject` installs a native projection callback; absent -> pivot fails closed.
    using ProjectFn = bool (*)(const float c[4], float& sx, float& sy, float* scale);
    void SetProject(ProjectFn fn);
    bool TagProject(const float c[4], float& sx, float& sy, float* scale);

    // Session / level reset.
    void Reset();

} // namespace net::interrogation_hud
