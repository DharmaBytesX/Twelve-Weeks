#pragma once

#include "clipfx-core.hpp"
#include "sid/sid.hpp"

#include <cstdint>

// Ported from tools/ext/clipfx.c: TLOU2's own anim `part-effect` events fired through the
// ENGINE's event path. A takedown / melee blood effect (blood streams, ribbons, sprays, wall
// splatters, skin blood masks) is a `part-effect` anim event (type 0xc0d9313c7f55b23e): a
// {type, frame, count, params {key, value}} entry the clip carries. The engine fires them
// itself for the clips it plays; a feature that wants an SP-exact effect on a body it drives
// (a psync puppet, our own half) builds the same call the engine's NdGameObject::HandleEvent
// default case makes.
//
// Pure rules live in clipfx-core.hpp; this owner adds the exe code check, the sidecar
// toggles, the handle -> object lookup, the non-finite-joint guard, the native sidearm
// replay and a safetyhook inline watch on FireEffect itself (no vtable patch / raw detour).
// The watch records engine part-effects by body and resolves the engine-vs-ours verdict;
// events fired through `Fire` are tagged so they are never counted as engine events. When
// the legacy ext owns the game the vtable slot points outside the exe and `Fire` refuses.

namespace engine::clipfx {

    // The clip's effect event. 24 bytes, laid out exactly as the engine reads it.
    using Entry = core::Entry;
    static_assert(sizeof(Entry) == 24, "anim effect event entry is 24 bytes");

    inline constexpr uint64_t kType = core::kType;

    // t2r-clipfx-off.txt next to the exe: the old spawn-particles-at-joint path, no clip
    // event. Cached 2 s (ext ClipfxOff / CfxeFile).
    bool Off();

    // The ext's generic cached sidecar test (CfxeFile): `name` next to the exe, re-checked
    // at most every 2 s. `*cache` starts at -1.
    bool File(const char* name, int* cache, uint64_t* chk);

    // ent (SID_PLAYER or a body handle) -> the body process. nullptr = not found (ext
    // CfxeObjOf).
    uint8_t* ObjOf(uint64_t ent);

    // Fire one clip event on `obj` exactly as NdGameObject::HandleEvent's default case does.
    // ownBuilder: true = the object's own effect-info builder (vtable +0x508; correct for our
    // own player), false = the base builder (used for puppets: no remote-player state touched).
    // Returns the FireEffect result's first word (0 on refusal). ext ClipfxFire.
    uint64_t Fire(uint8_t* obj, uint64_t clip, const Entry* e, bool ownBuilder);

    // Role-aware form used by takedown owners: the ext drops bm-* blood masks on the
    // ATTACKER when t2r-clipfx-no-att-masks.txt is present. The four-argument form
    // above is the victim / general path (attackerRole = false).
    uint64_t Fire(uint8_t* obj, uint64_t clip, const Entry* e, bool ownBuilder,
                  bool attackerRole);

    // The exe code check (ext CfxeCheck): true once, cached. false = the engine path cannot be
    // trusted and `Fire` refuses (the caller falls back to plain spawn-particles).
    bool Check();

    // ---- FireEffect filter seam (native sp_parity owner) ----------------------
    // A view over the EffectAnimInfo `Fire` builds just before it calls the
    // engine's FireEffect. `raw` lets a consumer read other fields. The native
    // FireEffect watch (Install) observes engine-fired calls directly; this seam still only
    // sees events fired through `Fire`, with our own events tagged so the verdict never counts
    // them as engine events.
    struct FireInfoView {
        uint8_t*               raw = nullptr;
        uint64_t               type = 0;      // info + 0x30
        const uint8_t*         owner = nullptr; // info + 0x58: process handle
        const Entry*           entry = nullptr;// info + 0x388: anim event entry
    };

    // Return true to suppress the event (`Fire` zeroes the result and skips the
    // original FireEffect). `seen` runs first, for census / diagnostics.
    using FireFilter = bool (*)(const FireInfoView& view) noexcept;
    using FireSeen   = void (*)(const FireInfoView& view) noexcept;

    void SetFireFilter(FireFilter fn) noexcept;
    void SetFireSeen(FireSeen fn) noexcept;

    // {ptr, id} handle -> live process (the ext's CfxeHandleObj). Guarded reads;
    // nullptr when stale / unreadable.
    uint8_t* ObjectFromHandle(const uint8_t* handle) noexcept;

    // ---- native owner lifecycle ----------------------------------------------

    // Install the FireEffect watch with safetyhook::create_inline at the function
    // entry (exe+0x38a260), after verifying the 17-byte prologue. Yields to the
    // legacy ext (boot::ExtLoaded()) and never patches a vtable slot directly.
    // Safe to call every frame; idempotent.
    void Install();

    // Once per frame: drains the sidearm dispatch queue, checks engine sound
    // processes and the diagnostics ring. Only active in match substate 3..7;
    // yields while the legacy ext is loaded. Uses engine::frame::T60().
    void Tick();

    // Clear ring / verdicts / queues / dedupe / persistent entry caches. Hooks
    // stay installed and the FireEffect tag is untouched.
    void Reset();

    // t2r-clipfx-no-att-masks.txt next to the exe, cached 2 s (ext ClipfxNoAttMasks).
    bool NoAttMasks();

    // ---- engine watch (for the takedown owner) --------------------------------

    // Arm the watch for one paired move (ext g_cfxe_watch / t60_0); resets the
    // per-kind verdicts to unknown. WatchOff() stops recording.
    void Watch(uint64_t sinceT60) noexcept;
    void WatchOff() noexcept;

    // -1 unknown, 0 engine silent, 1 engine dispatches this kind itself.
    int Verdict(bool own) noexcept;

    // Engine part-effect on `obj` at/after `since` (same name, or any name).
    bool EngineHad(uint64_t name, const uint8_t* obj, uint64_t since) noexcept;

    // Resolve / latch the verdict for one kind after `elapsedMs` from that
    // kind's first clip event. Returns core::Verdict as an int (-1..2 semantics
    // are the enum's order: Wait, Silent, Engine, Late).
    int ResolveVerdict(bool own, uint64_t name, const uint8_t* obj,
                       double elapsedMs) noexcept;

}
