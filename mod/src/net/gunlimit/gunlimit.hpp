#pragma once

#include <cstdint>

// Native owner of tools/ext/gunlimit.c: the per-team gun limit (daemon-arbitrated
// op 0xDE / 0xDF). The daemon decides which limited guns a team may hold; this
// owner reports the intended loadout's mask, applies replies, dims blocked rows
// ("TOO MANY") and refuses a pick whose gun a teammate already holds up to the
// max. It is a sole owner only while t2r-ext.dll is absent and
// t2r-no-gunlimit.txt is absent.
//
// Pure rules (table, mask, reply parse/apply) live in gunlimit-core.hpp; this
// owner supplies the daemon worker thread, the clock, the sidecar opt-out, the
// refusal buzz / notice and the spawn-time switch. SpawnFix() is the native
// `gl_spawn_fix` seam; it uses the async cache and never blocks. A native
// spawn-kit producer must call it before the kit; until wired, a spawn could
// briefly carry a gun the daemon later refuses.
//
// Tick() runs once per frame from boot::FrameTick in tick::Session(), before
// net::requeue::Tick(). Reset() runs from net::replication::ResetRuntime().

namespace net::gunlimit {

    // True while the restriction is shown / enforced: limits on, a fresh daemon
    // answer (< 8 s), and not GEAR UP list/edit unless the match is counting down.
    bool Active();

    // True when loadout `idx`'s mask intersects `full` (teammates hold that gun
    // up to the max): dimmed "TOO MANY" in the list and refused on selection.
    // Only meaningful when Active().
    bool RowBlocked(int idx);

    // A user selection of loadout `idx` was refused: the refusal buzz (300 ms
    // throttle) + the "Too many of <GUN> on team." notice; returns true when
    // the pick must not be taken.
    bool PickRefused(int idx);

    // Tick: poll the daemon with the intended loadout's mask, drain and apply
    // replies, force a switch to the first allowed loadout when the daemon
    // refused the intended gun, and drive the held menu notice. No-op while the
    // ext is loaded or opted out.
    void Tick(uint64_t now);

    // build-202 `gl_spawn_fix`: before the kit, switch a loadout whose limited
    // gun is taken to the first allowed. Non-blocking (async daemon cache).
    // No-op when off / no limited gun / not in match context.
    void SpawnFix();

    // Session reset: clear every limit latch (the held notice, the in-flight
    // request state, the daemon answer).
    void Reset();

} // namespace net::gunlimit
