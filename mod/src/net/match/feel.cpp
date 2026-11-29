// Native feel owner (tools/ext/feel.c): blood trails / pools, wounded gait,
// injured overlay, walk key and visual-only additive hit reactions. The tables,
// gaps, wire shape and hysteresis live in feel-core.hpp (pure C++17); this file
// owns frames, locators, particle spawns, script calls, slots and sidecars.
//
// No safetyhook is installed here: the ext's recv_hit / damage hooks are not
// available as a native seam, so the caller supplies NoteVictimHit() from its
// victim-damage producer. All engine work goes through the existing seams.
//
// The blood particle MODULES are deliberately NOT pinned here. bloodbuild.cpp
// already owns the shared particle-module-pool reference API (BbPin) and pins
// its own blood/wipe modules; taking a second reference to the same pool from
// this file without factoring that helper into a shared file would double
// ref/unref (or underflow after a pool rebuild). The part-blood-and-gore /
// part-kit-blood-and-gore groups are asked through ArmorFxSpawn's own retry
// and fallback; a shared pin helper is left to the caller if staging demands
// one.

#include "feel.hpp"

#include "log.hpp"              // TO1_LOG before engine/script.hpp (it uses it in a template)
#include "loader/boot.hpp"
#include "engine/anim-prims.hpp"
#include "engine/exe_side.hpp"
#include "engine/frame.hpp"
#include "engine/local-player.hpp"
#include "engine/object.hpp"
#include "engine/pad.hpp"
#include "engine/script.hpp"
#include "engine/vfx.hpp"

#include "net/base/net-common.hpp"
#include "net/game/player-status.hpp"
#include "net/match/bloodbuild.hpp"
#include "net/match/net-player.hpp"
#include "net/online/net-session.hpp"
#include "sid/sid.hpp"

#include <cmath>
#include <cstdint>
#include <cstdio>
#include <cstring>

namespace net::match::feel {

    namespace {

        namespace core = net::match::feel::core;

        constexpr int kUs = kMaxNetPlayers;             // ext T2R_US
        constexpr int kBodies = kMaxNetPlayers + 1;     // puppets + us

        struct BloodState {
            core::BloodBody body{};
            uint64_t handle = 0;
        };

        struct Reaction {
            uint64_t pendingFrame = 0;
            uint64_t last = 0, lastLight = 0, clearAt = 0;
            uint64_t ent = 0;
            int pendingClip = -1;
            bool pendingHeavy = false;
        };

        struct OwnHit {
            uint64_t frame = 0, weapon = 0;
            uint8_t slot = 0;
            float damage = 0.0f;
        };

        struct MoveSample {
            float x = 0.0f, z = 0.0f, speed = 0.0f;
            uint64_t ms = 0;
            bool ok = false;
        };

        BloodState g_blood[kBodies];
        Reaction g_react[kBodies];
        OwnHit g_ownHit;
        MoveSample g_move;
        uint32_t g_roll = 0;
        uint64_t g_bloodLast = 0;

        bool g_installed = false;
        bool g_fxReady = false, g_wgReady = false;
        core::FxConfig g_fx;

        uint64_t g_wgWalk = 0, g_wgRun = SID("run"), g_wgSprint = SID("sprint");
        int g_wgPct = core::kDefaultWoundedPct;
        float g_wgMax = 100.0f;
        uint64_t g_wgMaxAt = 0, g_wgAt = 0;
        bool g_wgOn = false, g_ioOn = false;

        engine::pad::CommandWatch* g_holdWatch = nullptr;
        engine::pad::CommandWatch* g_toggleWatch = nullptr;
        bool g_walkToggled = false, g_togPrev = false, g_walkPrev = false;

        uint64_t Frame() noexcept
        {
            const uint64_t f = engine::frame::Count();
            return f ? f : 1;
        }

        bool OptOut(const char* file) noexcept { return engine::exe_side::Exists(file); }

        bool LiveBody() noexcept
        {
            return net::player_status::MatchLive()
                && net::player_status::LocalAlive()
                && net::player_status::LocalDownState() == core::kUp
                && !net::player_status::LocalInPairedMove();
        }

        // ---- blood FX config (t2r-blood-fx.txt, read once) --------------------
        void LoadFx() noexcept
        {
            if (g_fxReady) return;
            g_fxReady = true;
            core::InitDefaultFx(g_fx);
            FILE* f = engine::exe_side::Open("t2r-blood-fx.txt", "r");
            if (f) {
                char line[512];
                while (std::fgets(line, static_cast<int>(sizeof line), f))
                    for (int k = 0; k < core::kFxKinds; ++k)
                        if (core::ParseFxLine(line, g_fx))
                            break;
                std::fclose(f);
                TO1_LOG("[feel] blood: t2r-blood-fx.txt read");
            }
            for (int k = 0; k < core::kFxKinds; ++k)
                TO1_LOG("[feel] blood: %s = %d effect(s), first %s",
                        core::kFxKey[k], g_fx.set[k].n,
                        g_fx.set[k].n ? g_fx.set[k].name[0] : "(none)");
        }

        bool SpawnFx(int kind, uint64_t handle, uint64_t frame, const char* why) noexcept
        {
            (void)why;                              // used by the debug log only
            LoadFx();
            // SP has no crawl splatter / drip groups in MP: the old-particles
            // sidecar puts them back (the ext's old_blood_particles()).
            if (kind != core::kFxPool && !OptOut("t2r-old-blood-particles.txt"))
                return false;
            const core::FxSet& set = g_fx.set[kind];
            if (!set.n || !handle) return false;
            const unsigned i = kind == core::kFxPool
                ? core::PoolVariant(frame, static_cast<unsigned>(set.n)) : 0u;
            const uint64_t r = engine::vfx::ArmorFxSpawn(set.id[i], handle, "root");
            const bool ok = r != 0 && r != ~0ULL;
            TO1_LOG("[feel] blood %s (%s) %s on %llx -> %llx",
                    core::kFxKey[kind], why, set.name[i],
                    static_cast<unsigned long long>(handle),
                    static_cast<unsigned long long>(r));
            return ok;
        }

        uint8_t PeerBloodState(int slot) noexcept
        {
            const NetPlayer& p = NetPlayers::BySlot(slot);
            const uint8_t down = net::player_status::PuppetDownState(slot);
            if (p.dead || p.dying) {
                if (g_blood[slot].body.state != core::kUp || down)
                    return core::kDead;
                return core::kUp;
            }
            return down == 1 ? core::kDowned : down == 2 ? core::kDying : core::kUp;
        }

        void TickBlood(uint64_t frame, float frameMs) noexcept
        {
            if (OptOut("t2r-no-blood.txt")) {
                for (BloodState& b : g_blood) b.body = core::BloodBody{};
                return;
            }
            float me[8];
            if (!engine::object::LocalPlayerWorld(me)) return;
            if (!std::isfinite(me[0]) || !std::isfinite(me[2])) return;

            for (int i = 0; i < kBodies; ++i) {
                BloodState& b = g_blood[i];
                uint8_t state = core::kUp;
                uint64_t handle = 0;
                float world[8];

                if (i == kUs) {
                    state = net::player_status::LocalDownState() == core::kDowned
                        ? core::kDowned
                        : net::player_status::LocalDownState() == core::kDying
                            ? core::kDying : core::kUp;
                    handle = SID("player");
                    std::memcpy(world, me, sizeof world);
                } else {
                    const NetPlayer& p = NetPlayers::BySlot(i);
                    state = PeerBloodState(i);
                    if (!p.active || !p.npcSid || !engine::object::EntityWorld(p.npcSid, world)) {
                        b.body.state = core::kUp;
                        continue;
                    }
                    handle = p.npcSid;
                }
                if (state == core::kUp) {
                    core::StepBloodBody(b.body, state, 0.0f, 0.0f, frame, frameMs);
                    continue;
                }
                if (!handle) continue;
                const float x = world[0], z = world[2];
                const float dx = x - me[0], dz = z - me[2];
                if (!std::isfinite(x) || !std::isfinite(z)
                    || std::fabs(x) > 1e5f || std::fabs(z) > 1e5f
                    || dx * dx + dz * dz > core::kBloodRangeM * core::kBloodRangeM) {
                    b.body.posValid = false;
                    continue;
                }

                const core::BloodAction action = core::StepBloodBody(
                    b.body, state, x, z, frame, frameMs);
                if (action == core::kActNone) continue;
                if (!core::BloodSpawnDue(frame, g_bloodLast, frameMs)) continue;
                g_bloodLast = frame;

                const int kind = action == core::kActTrail ? core::kFxTrail : core::kFxPool;
                const char* why = action == core::kActDeadPool ? "death"
                                : action == core::kActPool ? "lying" : "crawl";
                bool spawned = SpawnFx(kind, handle, frame, why);
                if (!spawned) {
                    // The pool groups often refuse a bound-frame spawn: one
                    // trail splat marks the spot instead (and the ext retries
                    // only the fallback, once, with the gap cleared).
                    g_bloodLast = 0;
                    spawned = SpawnFx(core::kFxTrail, handle, frame, "pool fallback");
                }
                core::CommitBloodAction(b.body, action, spawned, frame, x, z);
            }
        }

        // ---- wounded gait / injured overlay ------------------------------------
        void SetMoveTypes(bool wounded) noexcept
        {
            const uint64_t w = wounded ? g_wgWalk : SID("walk");
            DC::Call<"set-walk-type">(w);
            DC::Call<"set-run-type">(g_wgRun);
            // The ext's skill-sync exhausted sprint override (g_sk_exhausted)
            // has no native producer yet: the configured sprint type is used.
            DC::Call<"set-sprint-type">(g_wgSprint);
        }

        void LoadWoundedConfig() noexcept
        {
            if (g_wgReady) return;
            g_wgReady = true;
            g_wgWalk = SID("walk-uneasy");
            g_wgRun = SID("run");
            g_wgSprint = SID("sprint");
            g_wgPct = core::kDefaultWoundedPct;
            FILE* f = engine::exe_side::Open("t2r-wounded-gait.txt", "r");
            if (f) {
                char line[256], value[64];
                while (std::fgets(line, static_cast<int>(sizeof line), f)) {
                    if (std::sscanf(line, " walk=%63s", value) == 1)
                        g_wgWalk = SID(value);
                    else if (std::sscanf(line, " run=%63s", value) == 1)
                        g_wgRun = SID(value);
                    else if (std::sscanf(line, " sprint=%63s", value) == 1)
                        g_wgSprint = SID(value);
                    else
                        std::sscanf(line, " pct=%d", &g_wgPct);
                }
                std::fclose(f);
                TO1_LOG("[feel] wounded gait: t2r-wounded-gait.txt read (pct %d)", g_wgPct);
            }
            if (g_wgPct < 1 || g_wgPct > 99) g_wgPct = core::kDefaultWoundedPct;
        }

        void TickWounded(uint64_t frame, float frameMs) noexcept
        {
            const uint64_t gap = core::SecsToFrames(0.33f, frameMs);
            if (g_wgAt && frame - g_wgAt < gap && frame >= g_wgAt) return;
            g_wgAt = frame;

            const bool gaitOff = OptOut("t2r-no-wounded-gait.txt");
            const bool overlayOff = OptOut("t2r-no-injured-overlay.txt");
            if (!gaitOff && !overlayOff) LoadWoundedConfig();

            if (!g_wgMaxAt || frame - g_wgMaxAt > core::SecsToFrames(30.0f, frameMs)) {
                g_wgMaxAt = frame;
                const uint64_t r = DC::Call<"get-player-max-health">();
                const uint32_t lo = static_cast<uint32_t>(r);
                float f = 0.0f;
                std::memcpy(&f, &lo, sizeof f);
                if (r != ~0ULL && lo > 0x10000 && std::isfinite(f)
                    && f >= 10.0f && f < 100000.0f)
                    g_wgMax = f;
                else if (r != ~0ULL && static_cast<int32_t>(lo) >= 10
                         && static_cast<int32_t>(lo) < 100000)
                    g_wgMax = static_cast<float>(static_cast<int32_t>(lo));
            }

            const float hp = LiveBody() ? engine::local_player::Health() : -1.0f;

            if (gaitOff) {
                if (g_wgOn) {
                    SetMoveTypes(false);
                    g_wgOn = false;
                    TO1_LOG("[feel] wounded gait OFF - restored");
                }
            } else {
                const bool want = core::WoundedOn(g_wgOn, hp, g_wgMax, g_wgPct);
                if (want != g_wgOn) {
                    g_wgOn = want;
                    SetMoveTypes(want);
                    TO1_LOG("[feel] wounded gait %s (hp %.0f / %.0f)",
                            want ? "ON" : "restored", hp, g_wgMax);
                } else if (want) {
                    SetMoveTypes(true);          // scripts reset styles on mode changes
                }
            }

            if (overlayOff) {
                if (g_ioOn) {
                    DC::Call<"player-clear-injured-overlay">();
                    g_ioOn = false;
                    TO1_LOG("[feel] injured overlay OFF - cleared");
                }
            } else {
                const bool want = core::WoundedOn(g_ioOn, hp, g_wgMax, g_wgPct);
                if (want != g_ioOn) {
                    g_ioOn = want;
                    if (want) DC::Call<"player-force-injured">();
                    else DC::Call<"player-clear-injured-overlay">();
                    TO1_LOG("[feel] injured overlay %s (hp %.0f / %.0f)",
                            want ? "ON" : "cleared", hp, g_wgMax);
                }
            }
        }

        // ---- walk key (SP's partial-movement script, MP never starts it) -------
        void TickWalkKey() noexcept
        {
            if (OptOut("t2r-no-walk-key.txt") || !g_holdWatch || !g_toggleWatch) {
                g_walkToggled = g_togPrev = g_walkPrev = false;
                return;
            }
            bool active = false;
            if (LiveBody()) {
                const uint64_t mode = DC::Call<"get-partial-move-input-mode">();
                if (mode != ~0ULL && mode == SID("toggle-mode")) {
                    const bool pressed = engine::pad::Held("partial-move-toggle");
                    if (pressed && !g_togPrev) g_walkToggled = !g_walkToggled;
                    g_togPrev = pressed;
                    active = g_walkToggled;
                } else {
                    g_togPrev = false;
                    active = engine::pad::Held("partial-move-hold");
                }
            } else {
                g_walkToggled = g_togPrev = false;
            }
            float lx = 0.0f, ly = 0.0f;
            const bool moving = engine::pad::LeftStick(lx, ly)
                && (std::fabs(lx) > 0.01f || std::fabs(ly) > 0.01f);
            (void)lx; (void)ly;
            if (active != g_walkPrev || (active && moving)) {
                g_walkPrev = active;
                if (active) {
                    DC::Call<"joypad-set-stick-scale">(SID("move"), 0.85f);
                    TO1_LOG("[feel] walk key held (move stick scale 0.85, like SP)");
                } else {
                    DC::Call<"joypad-set-stick-scale">(SID("move"), 1.0f);
                    TO1_LOG("[feel] walk key released");
                }
            }
        }

        // ---- hit reactions ------------------------------------------------------
        bool MeleeWeapon(uint64_t weapon) noexcept
        {
            return core::IsBlowWeapon(weapon)
                && !core::BaseWeaponIsGun(core::BaseWeapon(weapon));
        }

        bool BladeWeapon(uint64_t weapon) noexcept
        {
            const uint64_t b = core::BaseWeapon(weapon);
            return b == SID("dagger-scar-lev-player")
                || b == SID("knife-survival-mel-player")
                || b == SID("tomahawk") || b == SID("hatchet-modern")
                || b == SID("hatchet") || b == SID("machete")
                || b == SID("machete-scar");
        }

        bool OwnBusy() noexcept
        {
            return !LiveBody();
        }

        bool PuppetBusy(int slot) noexcept
        {
            if (!net::player_status::PuppetAlive(slot)
                || net::player_status::PuppetDownState(slot) != 0
                || net::player_status::PuppetDeadHere(slot)) return true;
            return NetPlayers::BySlot(slot).EngineOwned();
        }

        uint64_t PlayGesture(uint64_t entity, int clip) noexcept
        {
            const uint64_t params = DC::Call<"alloc-gesture-play-params">();
            if (!params || params == ~0ULL) return ~0ULL;
            return DC::Call<"gesture_">(entity, SID(core::ClipName(clip)), params);
        }

        bool StartReaction(int who, int clip, bool heavy, const char* how) noexcept
        {
            (void)heavy; (void)how;                 // used by the debug log only
            Reaction& r = g_react[who];
            const uint64_t entity = who == kUs ? SID("player") : NetPlayers::BySlot(who).npcSid;
            if (!entity) return false;
            const float len = engine::anim::Len(entity, core::AnimName(clip));
            const uint64_t result = PlayGesture(entity, clip);
            const uint64_t frame = Frame();
            r.last = frame;
            r.ent = entity;
            r.clearAt = core::ClearFrame(len, frame, engine::frame::DeltaMs());
            TO1_LOG("[feel] hitreact: %s %s clip %d (%s) additive upper body, "
                    "no root / input / speed -> %llx",
                    how, heavy ? "heavy" : "light", clip, core::ClipName(clip),
                    static_cast<unsigned long long>(result));
            return result != ~0ULL;
        }

        void SendReaction(int clip, bool heavy) noexcept
        {
            if (OptOut("t2r-hit-react-no-net.txt") || !net::session::IsConnected()) return;
            uint8_t body[core::kMsgLen];
            core::EncodeWire(body, clip, heavy);
            net::session::SendEventRaw(kMsgHitReact, body,
                                       static_cast<uint8_t>(sizeof body), kBroadcastSlot);
        }

        void TickMove() noexcept
        {
            float loc[8];
            const double now = engine::frame::NowMs();
            if (!engine::object::LocalPlayerWorld(loc)) {
                g_move.ok = false;
                return;
            }
            if (g_move.ok && now > static_cast<double>(g_move.ms)
                && now - static_cast<double>(g_move.ms) < 400.0) {
                const float dt = static_cast<float>(now - static_cast<double>(g_move.ms)) * 0.001f;
                const float dx = loc[0] - g_move.x, dz = loc[2] - g_move.z;
                const float v = std::sqrt(dx * dx + dz * dz) / dt;
                if (v < 15.0f) g_move.speed += (v - g_move.speed) * 0.5f;
                else g_move.speed = 0.0f;
            } else {
                g_move.speed = 0.0f;
            }
            g_move.x = loc[0];
            g_move.z = loc[2];
            g_move.ms = static_cast<uint64_t>(now);
            g_move.ok = true;
        }

        void TickOwnReaction(uint64_t frame, float frameMs) noexcept
        {
            if (!g_ownHit.frame) return;
            const uint64_t at = g_ownHit.frame;
            const uint64_t weapon = g_ownHit.weapon;
            const uint8_t slot = g_ownHit.slot;
            const float damage = g_ownHit.damage;
            (void)damage;                           // used by the debug log only
            g_ownHit = OwnHit{};
            if (frame < at || frame - at > core::SecsToFrames(0.2f, frameMs)) return;

            const bool heavy = core::IsHeavy(weapon);
            const bool melee = MeleeWeapon(weapon);
            Reaction& r = g_react[kUs];
            if (!core::OwnReactionDue(frame, r.last, r.lastLight, melee, heavy, frameMs))
                return;
            if (OwnBusy()) return;

            float own[8], attacker[8];
            if (!engine::object::LocalPlayerWorld(own)) return;
            const NetPlayer& p = NetPlayers::BySlot(slot);
            if (!p.npcSid || !engine::object::EntityWorld(p.npcSid, attacker)) return;

            const int dir = core::DirectionFrom(own, attacker);
            const bool left = core::SideFrom(own, attacker) > 0.0f;
            const bool crouched = (DC::Call<"player-is-crouched?">() & 0xff) != 0;
            const bool running = g_move.ok && g_move.speed > 2.5f;
            int zone = 0;
            const uint64_t entity = SID("player");
            const int clip = core::PickReaction(dir, core::NextRoll(g_roll), heavy,
                running, left, crouched,
                [entity](int id) { return engine::anim::Len(entity, core::AnimName(id)) > 0.0f; },
                &zone);
            if (clip < 0) {
                TO1_LOG("[feel] hitreact: slot %u dmg %.0f - zone %s, no clip on our body",
                        slot, damage, core::kZoneNames[zone]);
                return;
            }
            if (!StartReaction(kUs, clip, heavy, "own body")) return;
            if (!heavy) r.lastLight = frame;
            SendReaction(clip, heavy);
        }

        void TickPeerReaction(int slot, uint64_t frame, float frameMs) noexcept
        {
            Reaction& r = g_react[slot];
            if (!r.pendingFrame) return;
            const uint64_t at = r.pendingFrame;
            const int clip = r.pendingClip;
            const bool heavy = r.pendingHeavy;
            r.pendingFrame = 0;
            if (frame < at || frame - at > core::SecsToFrames(0.25f, frameMs)) return;
            if (!net::player_status::MatchLive() || PuppetBusy(slot)) return;
            if (!core::PeerReactionDue(frame, r.last, frameMs)) return;
            const uint64_t handle = NetPlayers::BySlot(slot).npcSid;
            if (!handle || engine::anim::Len(handle, core::AnimName(clip)) <= 0.0f) return;
            StartReaction(slot, clip, heavy, "puppet");
        }

        void TickClear(uint64_t frame) noexcept
        {
            for (int i = 0; i < kBodies; ++i) {
                Reaction& r = g_react[i];
                if (!core::ClearDue(frame, r.clearAt)) continue;
                r.clearAt = 0;
                if (i == kUs ? OwnBusy() : PuppetBusy(i)) continue;
                if (!r.ent) continue;
                DC::Call<"clear-gesture">(r.ent, ~0ULL, core::kHrxClearBlendSec, 0u);
            }
        }

        void TickReactions(uint64_t frame, float frameMs) noexcept
        {
            TickMove();
            if (OptOut("t2r-no-hit-react.txt")) return;
            TickOwnReaction(frame, frameMs);
            for (int slot = 0; slot < kMaxNetPlayers; ++slot)
                TickPeerReaction(slot, frame, frameMs);
            TickClear(frame);
        }

    } // namespace

    void Install()
    {
        if (g_installed || boot::ExtLoaded()) return;
        // The engine learns the bound command bit when Held()/Watch() asks;
        // no inline hook is needed for either the hold or the toggle mode.
        g_holdWatch = engine::pad::Watch("partial-move-hold");
        g_toggleWatch = engine::pad::Watch("partial-move-toggle");
        g_roll = static_cast<uint32_t>(engine::frame::NowMs()) | 1u;
        g_installed = true;
        TO1_LOG("[feel] installed (blood, wounded gait / overlay, walk key, "
                "hit reactions; opcode 0x73 pinned locally)");
    }

    bool Installed() noexcept { return g_installed && !boot::ExtLoaded(); }

    void Tick()
    {
        if (boot::ExtLoaded() || !g_installed) return;
        const uint64_t frame = engine::frame::Count();
        if (!frame) return;
        const float frameMs = engine::frame::DeltaMs();
        engine::vfx::RetryTick();
        TickBlood(frame, frameMs);
        TickWounded(frame, frameMs);
        TickWalkKey();
        TickReactions(frame, frameMs);
    }

    void Reset()
    {
        if (boot::ExtLoaded()) return;
        if (g_wgOn) SetMoveTypes(false);
        if (g_ioOn) DC::Call<"player-clear-injured-overlay">();
        for (BloodState& b : g_blood) b = BloodState{};
        for (Reaction& r : g_react) r = Reaction{};
        g_ownHit = OwnHit{};
        g_move = MoveSample{};
        g_bloodLast = 0;
        g_wgOn = g_ioOn = false;
        g_walkToggled = g_togPrev = g_walkPrev = false;
        g_wgAt = g_wgMaxAt = 0;
    }

    void NoteVictimHit(uint8_t slot, uint64_t weapon, float damage,
                       float hpBefore, float hpAfter)
    {
        if (boot::ExtLoaded() || !g_installed || !net::player_status::MatchLive()) return;
        if (slot >= kMaxNetPlayers) return;
        if (!core::OwnHitAllowed(weapon, damage, hpBefore, hpAfter)) return;

        // The ext's recv_hit path notes a melee blow on the victim's screen
        // before the visual flinch (bloodbuild's wound placement).
        if (MeleeWeapon(weapon))
            bloodbuild::NoteMeleeBlow(kUs, BladeWeapon(weapon));

        if (OptOut("t2r-no-hit-react.txt")) return;
        const uint64_t frame = Frame();
        g_ownHit.frame = frame;
        g_ownHit.weapon = weapon;
        g_ownHit.slot = slot;
        g_ownHit.damage = damage;
    }

    void Handle(uint8_t sender, const uint8_t* data, uint8_t len)
    {
        if (boot::ExtLoaded() || !g_installed || sender >= kMaxNetPlayers) return;
        core::Wire wire;
        if (!core::DecodeWire(data, len, wire)) return;
        if (OptOut("t2r-no-hit-react.txt") || OptOut("t2r-hit-react-no-net.txt")) return;
        Reaction& r = g_react[sender];
        r.pendingFrame = Frame();
        r.pendingClip = wire.clip;
        r.pendingHeavy = wire.heavy;
    }

} // namespace net::match::feel
