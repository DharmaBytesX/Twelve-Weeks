#include "nrbox.hpp"

#include "log.hpp"
#include "engine/flag.hpp"
#include "engine/frame.hpp"
#include "engine/lobby.hpp"
#include "engine/script.hpp"
#include "sid/sid.hpp"

#include <windows.h>

#include <cstring>

namespace net::match::nrbox {

    namespace {

        // One crate over one stock supply box, keyed by spawner hash.
        struct Crate {
            uint64_t hash = 0;          // winmm spawner name hash
            uint64_t obj = 0;           // spawned crate object

            bool open = false;
            int  tried = 0;             // spawn attempts (3 max)

            float pos[4] = {0, 0, 0, 1}; // crate placement
            float q[4]   = {0, 0, 0, 1};

            int marker = -1;            // SP listen-mode marker 0/1
            int kin = 0;                // kinematic locked
            int kinTries = 0;
            int flr = 0;                // 0 same floor, 1 above, 2 below

            uint64_t revealMs = 0;      // loot revealed at +120 ms
            uint64_t animUntil = 0;     // open/close clip running until
            uint64_t lootAt = 0;        // loot layout pass frame
        };

        struct State {
            Crate crates[core::kNrbMax];
            int n = 0;                  // standing crates

            // old-mode delayed feedback (seams; no raw hfx call)
            uint64_t sndAt = 0, hapAt = 0;
            uint64_t sndStart = 0, hapStart = 0;
        };

        State g;

        SpawnFn g_spawn = nullptr;
        AnimateFn g_anim = nullptr;
        SetLocatorFn g_setLocator = nullptr;
        HideFn g_hide = nullptr;
        KinematicFn g_kin = nullptr;

        // match_substate >= 5 (boxes usable)
        bool InMatch5() { return engine::lobby::Substate() >= 5; }
        uint64_t Now() { return ::GetTickCount64(); }

        void Animate(uint64_t obj, const char* clip)
        {
            if (g_anim && obj) g_anim(obj, clip, 0.5f);
        }

        void Marker(int i, bool on)
        {
            if (i < 0 || i >= core::kNrbMax) return;
            Crate& c = g.crates[i];
            if (!c.obj || c.marker == on) return;
            if (Off() || OldOpen()) return;
            if (engine::flag::Present("t2r-no-crate-marker.txt")) return;
            c.marker = on;
            // SP listen-mode-visible + buddy-draw: native consumer seam
        }

        // open edge: `open` clip + sounds in the same frame, loot +120 ms.
        void StartOpen(int i, bool local)
        {
            Crate& c = g.crates[i];
            const uint64_t now = Now();

            c.open = true;
            c.animUntil = now + core::kAnimMs;
            c.lootAt = engine::frame::Count() ? engine::frame::Count() : 1;
            c.revealMs = now + core::kRevealMs;

            Animate(c.obj, "open");
            Marker(i, false);

            // `t2r-crate-clip-sounds.txt` = clip events only (no extra sound).
            if (local) {
                g.sndStart = now + core::kInsertMs;   // backpack insert +370 ms
                g.hapStart = now + core::kHapticMs;   // unlock haptic +120 ms
            }

            if (engine::flag::Present("t2r-crate-own-sounds.txt")
                && !engine::flag::Present("t2r-no-boxsound.txt")) {
                const char* kSfx[3] = {
                    "sfx-t2r-igc-loot-crate-open-hinge",
                    "sfx-t2r-igc-loot-crate-open-latch",
                    "sfx-t2r-igc-loot-crate-open-lid"
                };
                for (const char* sfx : kSfx) AUDIO::PLAY_SOUND(SID(sfx));
            }

            (void)engine::flag::Present("t2r-crate-clip-sounds.txt");
        }

    } // namespace

    void SetSpawnFn(SpawnFn fn) { g_spawn = fn; }
    void SetAnimateFn(AnimateFn fn) { g_anim = fn; }
    void SetSetLocatorFn(SetLocatorFn fn) { g_setLocator = fn; }
    void SetHideFn(HideFn fn) { g_hide = fn; }
    void SetKinematicFn(KinematicFn fn) { g_kin = fn; }

    bool Off() { return engine::flag::Present("t2r-old-supplybox.txt"); }   // old stock chest only
    bool OldOpen() { return engine::flag::Present("t2r-old-crate-open.txt"); }

    void Reset() { g = State{}; }

    int NoteBox(uint64_t hash, const float pos[3], const float q[4])
    {
        if (Off()) return -1;

        // find existing crate, else claim a free slot, keyed by spawner hash
        int i = -1;
        for (int j = 0; j < core::kNrbMax; ++j)
            if (g.crates[j].hash == hash && g.crates[j].obj) { i = j; break; }
        if (i < 0)
            for (int j = 0; j < core::kNrbMax; ++j)
                if (!g.crates[j].hash) { i = j; g.crates[j].hash = hash; break; }
        if (i < 0) return -1;

        Crate& c = g.crates[i];
        if (c.obj || c.tried >= 3) return i;
        ++c.tried;

        // spawn rl-cache-crate-military over the stock chest
        float p4[4] = { pos[0], pos[1], pos[2], 1.0f };
        float q4[4] = { q[0], q[1], q[2], q[3] };
        const uint64_t obj = g_spawn ? g_spawn(core::kCrateActor, p4, q4) : 0;
        if (!obj || obj == ~0ULL) return i;   // failed spawn: stock chest stays

        c.obj = obj;
        ++g.n;
        c.open = false;
        c.pos[0] = pos[0]; c.pos[1] = pos[1]; c.pos[2] = pos[2]; c.pos[3] = 1.0f;
        std::memcpy(c.q, q, 16);
        if (g_setLocator) g_setLocator(obj, c.pos, c.q);
        Marker(i, true);
        return i;
    }

    bool OpenStart(uint64_t hash, bool local)
    {
        if (Off() || OldOpen() || g.n == 0) return false;
        for (int i = 0; i < core::kNrbMax; ++i)
            if (g.crates[i].hash == hash && g.crates[i].obj) { StartOpen(i, local); return true; }
        return false;
    }

    void NoteClose(int i)
    {
        if (i < 0 || i >= core::kNrbMax) return;
        Crate& c = g.crates[i];
        c.open = false;
        c.revealMs = 0;
        c.animUntil = Now() + core::kAnimMs;
        Animate(c.obj, "close");
        Marker(i, true);
    }

    int FloorState(int i) { return i >= 0 && i < core::kNrbMax ? g.crates[i].flr : 0; }
    int CrateCount() { return g.n; }

    void Tick(uint64_t now)
    {
        if (!Off()) {
            // hide the stock chest every frame (native hide-object seam)
            for (int i = 0; i < core::kNrbMax; ++i)
                if (g.crates[i].obj && g.crates[i].hash && g_hide) g_hide(g.crates[i].obj);

            // delayed backpack-insert / haptic seams
            if (g.sndStart && now >= g.sndStart) g.sndStart = 0;
            if (g.hapStart && now >= g.hapStart) g.hapStart = 0;

            // kinematic lock: don't freeze lid/latch while a clip runs
            if (!engine::flag::Present("t2r-no-crate-lock.txt") && g_kin) {
                for (int i = 0; i < core::kNrbMax; ++i) {
                    Crate& c = g.crates[i];
                    if (!c.obj || c.kin || c.kinTries >= 60) continue;
                    ++c.kinTries;
                    if (g_kin(c.obj) >= 0) c.kin = 1;
                }
            }

            // floor state for radar (read-only; player-y producer is a consumer seam)
            if (!engine::flag::Present("t2r-no-box-floor.txt") && g.n && InMatch5()) {
                for (int i = 0; i < core::kNrbMax; ++i) {
                    Crate& c = g.crates[i];
                    if (!c.hash) continue;
                    c.flr = core::FloorState(0.0f, c.flr);
                }
            }
        }

        // leave match / off: engine freed props
        if (!InMatch5() || Off()) { if (g.n) Reset(); return; }
    }

} // namespace net::match::nrbox
