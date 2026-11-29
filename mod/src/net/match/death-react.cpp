// Native death-reaction owner (tools/ext/deathreact.c). The tables, gates,
// direction, wire shape and timers are pure in death-react-core.hpp; this file
// owns the frame state, the engine calls, the safetyhook and the net event.
//
// Burning FX / voice: the private vox_burn.h / burnscream.h / burnscream.pcm
// assets are absent from this tree and are deliberately NOT included. A burn
// kill plays the directional clip only; the engine's own fire groups / scream
// are left to whatever the caller's burn feature supplies.

#include "death-react.hpp"

#include "log.hpp"             // TO1_LOG before engine/script.hpp
#include "loader/boot.hpp"
#include "engine/anim-prims.hpp"
#include "engine/exe_side.hpp"
#include "engine/frame.hpp"
#include "engine/local-player.hpp"
#include "engine/object.hpp"
#include "engine/script.hpp"
#include "net/base/net-common.hpp"
#include "net/game/net-hooks.hpp"
#include "net/game/player-status.hpp"
#include "net/match/downed-bridge.hpp"
#include "net/match/match.hpp"
#include "net/match/net-player.hpp"
#include "net/online/net-session.hpp"
#include "sid/sid.hpp"

#include <safetyhook.hpp>

#include <cmath>
#include <cstdint>
#include <cstring>

namespace net::match::death_react {

    namespace {

        namespace core = net::match::death_react::core;

        // Health::ApplyDamage (exe+0x1FEB9A0), the same target net-hooks.cpp
        // uses. SafetyHookInline's trampoline copies the bytes at the target at
        // creation time, so a second inline hook here chains with the existing
        // one in either install order. No raw detours / VirtualAlloc patching.
        constexpr uintptr_t kRvaHealthApplyDamage = 0x1FEB9A0;

        struct OwnState {
            bool active = false;
            bool released = false;
            uint8_t kind = 0, dir = 0, wc = 0, prone = 0;
            const char* clip = nullptr;
            uint64_t sid = 0;
            float dur = 0.0f;
            uint64_t start = 0, release = 0, fail = 0, ragFrame = 0;
            uint64_t lastReapply = 0;
            int reapplies = 0;
        };

        struct PeerState {
            core::Received seen{};    // the victim's announcement (0x72)
            bool deadLatch = false;
            bool active = false;
            bool pre = false;         // clip started on a LIVING puppet
            bool released = false;
            uint64_t handle = 0, clipSid = 0;
            const char* clip = nullptr;
            float dur = 0.0f;
            uint64_t start = 0, end = 0, preFrame = 0, ragFrame = 0;
            uint64_t lastReapply = 0;
            int reapplies = 0;
        };

        OwnState g_own;
        PeerState g_peers[kMaxNetPlayers];
        uint8_t g_epoch = 0;
        bool g_installed = false;

        uint64_t NowMs() noexcept
        {
            const double ms = engine::frame::NowMs();
            return ms > 0.0 ? static_cast<uint64_t>(ms) : 1ull;
        }

        uint64_t T60() noexcept { return engine::frame::T60(); }

        // The sidecars are polled through exe_side's cached existence check
        // (the ext re-read t2r-death-react.txt every 2 s).
        bool OptedIn() noexcept
        {
            return engine::exe_side::Exists("t2r-death-react.txt");
        }

        bool BurnOptedOut() noexcept
        {
            return engine::exe_side::Exists("t2r-no-burn-death.txt");
        }

        bool Busy() noexcept
        {
            return g_own.active || net::player_status::LocalInPairedMove();
        }

        // ext dr_loc_of / uc4_my_loc: pos xyz at 0..2, quat xyzw at 4..7 of a
        // 16-float locator. The engine seam only exposes the eight live values.
        void Loc16(const float src[8], float dst[16]) noexcept
        {
            std::memset(dst, 0, sizeof(float) * 16);
            if (!src) return;
            for (int i = 0; i < 3; ++i) dst[i] = src[i];
            for (int i = 0; i < 4; ++i) dst[4 + i] = src[4 + i];
        }

        bool MyLoc(float out[16]) noexcept
        {
            float v[8];
            if (!engine::object::LocalPlayerWorld(v)) return false;
            Loc16(v, out);
            return true;
        }

        bool PeerLoc(uint8_t slot, float out[16]) noexcept
        {
            if (slot >= kMaxNetPlayers) return false;
            const StringId64 body = NetPlayers::BySlot(slot).npcSid;
            if (!body) return false;
            float v[8];
            if (!engine::object::EntityWorld(body, v)) return false;
            Loc16(v, out);
            return true;
        }

        int DirOfVictim(uint8_t attackerSlot) noexcept
        {
            float body[16], attacker[16];
            if (!MyLoc(body)) return 0;
            if (attackerSlot >= kMaxNetPlayers || !PeerLoc(attackerSlot, attacker))
                return 0;                       // ext: no shooter locator -> front
            return core::DirectionFrom(body, attacker);
        }

        int DirOfPuppet(uint8_t slot) noexcept
        {
            float victim[16], attacker[16];
            if (!PeerLoc(slot, victim) || !MyLoc(attacker)) return 0;
            return core::DirectionFrom(victim, attacker);
        }

        // get-animation-phase(entity, ANIM_LAYER 2, clip sid), decoded like the
        // ext's psync_phase. -1 means no layer (or an impossible reply).
        float Phase(uint64_t entity, uint64_t sid) noexcept
        {
            if (!entity || !sid) return -1.0f;
            const uint64_t r = DC::Call<"get-animation-phase">(entity, 2u, sid);
            if (r == ~0ULL) return -1.0f;
            const uint32_t lo = static_cast<uint32_t>(r);
            float f = -1.0f;
            std::memcpy(&f, &lo, 4);
            return std::isfinite(f) && f >= 0.0f && f <= 1.01f ? f : -1.0f;
        }

        // The ext's animate_end_blend: stop-animating(entity, ANIM_LAYER 2,
        // blend, clip sid, 0). A blend of exactly 0 drops the layer abruptly.
        void EndClip(uint64_t entity, uint64_t sid, float blend) noexcept
        {
            if (!entity || !sid) return;
            DC::Call<"stop-animating">(entity, 2u, blend, sid, 0u);
        }

        void Send(const core::Announcement& a) noexcept
        {
            uint8_t body[core::kMsgLen];
            core::BuildAnnouncement(body, a);
            for (uint8_t i = 0; i < kAnnounceSends; ++i)
                net::session::SendEventRaw(kMsgDeathReact, body,
                                           static_cast<uint8_t>(sizeof body),
                                           kBroadcast);
        }

        void StartOwn(int kind, uint8_t wc, int dir, bool prone,
                      uint64_t weapon, float damage) noexcept
        {
            if (g_own.active) return;
            const StringId64 entity = SID("player");
            float dur = 0.0f;
            int family = core::kFamilyNpc;
            const char* clip = core::PickClip(
                core::kFamilyNpc, kind, dir, prone,
                [entity](const char* name) {
                    return engine::anim::Len(entity, name);
                }, &dur, &family);
            if (!clip) {
                TO1_LOG("[death-react] no clip loaded for %s / %s%s - normal death",
                        core::KindName(kind), core::DirName(dir),
                        prone ? " (prone)" : "");
                return;
            }
            const uint64_t r = engine::anim::AnimateFrom(
                entity, clip, core::kBlend, 0.0f);
            if (!r || r == ~0ULL) {
                TO1_LOG("[death-react] animate_(%s) failed (%llx) - normal death",
                        clip, static_cast<unsigned long long>(r));
                return;
            }

            g_own = OwnState{};
            g_own.active = true;
            g_own.kind = static_cast<uint8_t>(kind);
            g_own.dir = static_cast<uint8_t>(dir);
            g_own.wc = wc;
            g_own.prone = prone ? 1 : 0;
            g_own.clip = clip;
            g_own.sid = SID(clip);
            g_own.dur = dur;
            g_own.start = T60() ? T60() : 1;
            g_own.release = g_own.start + core::ToT60(core::ReleaseSeconds(dur));
            g_own.fail = g_own.start + core::ToT60(dur + core::kFailAfterClipSec);

            core::Announcement a;
            a.kind = static_cast<uint8_t>(kind);
            a.dir = static_cast<uint8_t>(dir);
            a.wc = wc;
            a.epoch = ++g_epoch;
            a.prone = prone ? 1 : 0;
            Send(a);
            TO1_LOG("[death-react] OWN %s - %s / %s, weapon %llx (class %s), "
                    "%.1f dmg: %s clip %s -> %llx (%.2f s, ragdoll handover %.2f s in, "
                    "epoch %u)", core::KindName(kind), core::DirName(dir),
                    prone ? "prone" : "standing",
                    static_cast<unsigned long long>(weapon),
                    core::WeaponClassName(wc), damage,
                    family == core::kFamilyEllie ? "ellie" : "npc", clip,
                    static_cast<unsigned long long>(r), dur,
                    core::ReleaseSeconds(dur), a.epoch);
        }

        void StartPuppet(uint8_t slot, const NetPlayer& p, int kind, uint8_t wc,
                         int dir, bool prone, bool pre,
                         const core::Announcement* announce) noexcept
        {
            PeerState& s = g_peers[slot];
            if (s.active) return;
            const StringId64 entity = p.npcSid;
            if (!entity || !p.IsActiveRemote()) return;

            float dur = 0.0f;
            int family = core::kFamilyNpc;
            const char* clip = core::PickClip(
                core::kFamilyNpc, kind, dir, prone,
                [entity](const char* name) {
                    return engine::anim::Len(entity, name);
                }, &dur, &family);
            if (!clip) return;
            const uint64_t r = engine::anim::AnimateFrom(
                entity, clip, core::kBlend, 0.0f);
            if (!r || r == ~0ULL) return;

            const uint64_t t = T60() ? T60() : 1;
            s = PeerState{};
            s.active = true;
            s.pre = pre;
            s.handle = entity;
            s.clip = clip;
            s.clipSid = SID(clip);
            s.dur = dur;
            s.start = t;
            s.end = t + core::ToT60(core::ReleaseSeconds(dur));
            s.preFrame = engine::frame::Count() ? engine::frame::Count() : 1;
            if (pre) s.seen.ms = NowMs();
            if (announce) core::NoteAccepted(s.seen, *announce, NowMs());
            TO1_LOG("[death-react] slot %u %s - %s / %s, class %s: %s clip %s "
                    "-> %llx (%.2f s, %s)", slot, pre ? "PRE-START" : "puppet",
                    core::KindName(kind), core::DirName(dir),
                    core::WeaponClassName(wc),
                    family == core::kFamilyEllie ? "ellie" : "npc", clip,
                    static_cast<unsigned long long>(r), dur,
                    pre ? "lethal hp held" : "no pre-start");
        }

        void StopPeer(uint8_t slot, const char* why) noexcept
        {
            PeerState& s = g_peers[slot];
            if (!s.active) return;
            EndClip(s.handle, s.clipSid, 0.3f);
            if (why)
                TO1_LOG("[death-react] slot %u clip %s stopped (%s)",
                        slot, s.clip ? s.clip : "?", why);
            s = PeerState{};
        }

        void PreStart(uint8_t slot) noexcept
        {
            const PeerState& old = g_peers[slot];
            const core::Announcement& a = old.seen.msg;
            if (a.kind != core::DR_FLAME || a.wc != core::DR_WC_MOLO || a.prone)
                return;                          // ext pre-starts only this case
            if (!net::player_status::MatchLive() || !downed_bridge::kEnabled)
                return;
            if (!net::player_status::PuppetAlive(slot)) return;
            const NetPlayer& p = NetPlayers::BySlot(slot);
            if (p.EngineOwned()) return;         // an execution owns the body
            if (old.active && old.handle == p.npcSid) return;
            StartPuppet(slot, p, core::DR_FLAME, a.wc, a.dir, false, true, nullptr);
        }

        // Fallback when the victim's announcement is missing / stale: the ext's
        // g_dr_shot slot, here reconstructed from HealthLedger.lastLocalHitAt
        // (our hit on this puppet) and its replicated weapon.
        void TryOwnShot(uint8_t slot, const NetPlayer& p) noexcept
        {
            PeerState& s = g_peers[slot];
            if (s.active || !p.IsActiveRemote() || !p.npcSid || p.EngineOwned())
                return;
            const double nowSec = net::match::Get().NowSec();
            const double hitAt = p.ledger.lastLocalHitAt;
            if (!(hitAt > -1000.0) || nowSec < hitAt
                || nowSec - hitAt > HealthLedger::kLedgerResyncSec)
                return;
            const uint64_t w = p.puppetWeapon;
            const uint8_t wc = core::ClassifyWeapon(
                w, w == SID("flamethrower"), w == core::kMolotov);
            const bool prone = downed_bridge::Installed()
                && net::player_status::PuppetDownState(slot) > 0;
            int kind = 0;
            if (wc == core::DR_WC_FLAME || wc == core::DR_WC_MOLO)
                kind = core::DR_FLAME;
            else if (prone && wc != core::DR_WC_NONE)
                kind = core::DR_DOWNED;
            else if (wc == core::DR_WC_SNIPER)
                kind = core::DR_SNIPER;
            if (!core::TriggerAllowed(kind, wc, true, false, OptedIn(),
                                      BurnOptedOut(), prone))
                return;
            StartPuppet(slot, p, kind, wc, DirOfPuppet(slot), prone, false, nullptr);
        }

        void TickOwn() noexcept
        {
            if (!g_own.active) return;
            const uint64_t t = T60();
            float ph = -1.0f;
            if (!g_own.released)
                ph = Phase(SID("player"), g_own.sid);
            if (!g_own.released) {
                const double el = static_cast<double>(t - g_own.start) / 60.0;
                if (core::ReapplyDue(ph, el, g_own.dur, g_own.reapplies,
                                     NowMs(), g_own.lastReapply)) {
                    g_own.lastReapply = NowMs();
                    ++g_own.reapplies;
                    engine::anim::AnimateFrom(SID("player"), g_own.clip,
                        core::kReapplyBlend,
                        core::ReapplyPhase(el, g_own.dur));
                }
                if (t >= g_own.release || t >= g_own.fail) {
                    // The engine's Death setup stays owned by the caller; this
                    // owner only forces the death if the lethal hit never landed.
                    net::hooks::ForceLocalDeath(
                        t >= g_own.fail ? "death react (failsafe)" : "death react");
                    EndClip(SID("player"), g_own.sid, 0.10f);
                    g_own.released = true;
                    g_own.ragFrame = engine::frame::Count() ? engine::frame::Count() : 1;
                    TO1_LOG("[death-react] own %s over - death handed to the "
                            "engine, clip layer cleared", g_own.clip);
                    return;
                }
            }
            if (g_own.released
                && engine::frame::Count() >= g_own.ragFrame
                && engine::frame::Count() - g_own.ragFrame >= core::kHoldEndFrames)
                g_own = OwnState{};
        }

        void TickPeers() noexcept
        {
            for (int i = 0; i < kMaxNetPlayers; ++i) {
                const uint8_t slot = static_cast<uint8_t>(i);
                const NetPlayer& p = NetPlayers::BySlot(i);
                PeerState& s = g_peers[i];

                const bool netDead = p.dead || p.dying;
                if (!netDead) s.deadLatch = false;
                else if (!s.deadLatch) {
                    s.deadLatch = true;
                    const core::Received& seen = s.seen;
                    const bool fresh = seen.ms && NowMs() >= seen.ms
                        && NowMs() - seen.ms < core::kDedupeMs
                        && seen.msg.kind >= core::DR_DOWNED
                        && seen.msg.kind <= core::DR_FLAME;
                    if (!fresh) TryOwnShot(slot, p);
                }

                if (!s.active) continue;
                if (!p.IsActiveRemote() || p.npcSid != s.handle) {
                    StopPeer(slot, "body gone");
                    continue;
                }
                const uint64_t t = T60();
                const uint64_t frame = engine::frame::Count();
                if (s.pre && !s.released && !netDead
                    && frame >= s.preFrame
                    && frame - s.preFrame >= core::kPreHoldFrames) {
                    StopPeer(slot, "announced death never arrived");
                    continue;
                }
                if (!s.released && t < s.end) {
                    const double el = static_cast<double>(t - s.start) / 60.0;
                    if (core::ReapplyDue(Phase(s.handle, s.clipSid), el, s.dur,
                                         s.reapplies, NowMs(), s.lastReapply)) {
                        s.lastReapply = NowMs();
                        ++s.reapplies;
                        engine::anim::AnimateFrom(s.handle, s.clip,
                            core::kReapplyBlend,
                            core::ReapplyPhase(el, s.dur));
                    }
                }
                if (!s.released && t >= s.end) {
                    s.released = true;
                    s.ragFrame = frame ? frame : 1;
                }
                if (s.released && frame >= s.ragFrame
                    && frame - s.ragFrame >= core::kHoldEndFrames)
                    StopPeer(slot, "handover done");
            }
        }

        // ---- local damage safetyhook -----------------------------------------
        SafetyHookInline g_damageHook;

        char __fastcall HkHealthApplyDamage(uintptr_t health, float amount,
                                            char a3, char a4, char a5, char a6)
        {
            if (!g_damageHook || boot::ExtLoaded())
                return g_damageHook.fastcall<char>(health, amount, a3, a4, a5, a6);
            if (health && amount > 0.0f && amount < 100000.0f
                && net::session::IsConnected()) {
                const uintptr_t me = NetPlayers::LocalPtr();
                if (me && health == *reinterpret_cast<uintptr_t*>(me + 0x610)) {
                    const Match& m = net::match::Get();
                    const double now = m.NowSec();
                    const bool fresh = m.local.lastDamageAt > -1000.0
                        && now >= m.local.lastDamageAt
                        && now - m.local.lastDamageAt <= 0.5;
                    const int from = m.local.lastDamagerSlot;
                    const uint8_t attacker = fresh && from >= 0 && from < kMaxNetPlayers
                        ? static_cast<uint8_t>(from) : kBroadcast;
                    const uint64_t w = fresh ? m.local.lastDamageWeapon : 0;
                    const uint8_t wc = core::ClassifyWeapon(
                        w, w == SID("flamethrower"), w == core::kMolotov);
                    const bool prone = net::player_status::LocalDowned();
                    int kind = 0;
                    if (wc == core::DR_WC_FLAME || wc == core::DR_WC_MOLO)
                        kind = core::DR_FLAME;
                    else if (prone && wc != core::DR_WC_NONE)
                        kind = core::DR_DOWNED;
                    else if (wc == core::DR_WC_SNIPER)
                        kind = core::DR_SNIPER;
                    if (kind)
                        OnOwnDamage(kind, w, attacker, amount, prone);
                }
            }
            return g_damageHook.fastcall<char>(health, amount, a3, a4, a5, a6);
        }

    } // namespace

    void Install()
    {
        if (g_installed || boot::ExtLoaded()) return;
        g_damageHook = safetyhook::create_inline(
            reinterpret_cast<void*>(g_base + kRvaHealthApplyDamage),
            reinterpret_cast<void*>(HkHealthApplyDamage));
        g_installed = static_cast<bool>(g_damageHook);
        TO1_LOG("[death-react] safetyhook on Health::ApplyDamage: %s",
                g_installed ? "installed" : "not installed (exe build differs)");
    }

    bool Installed() noexcept
    {
        return g_installed && !boot::ExtLoaded();
    }

    void Tick()
    {
        if (boot::ExtLoaded()) return;
        if (!net::player_status::MatchLive()) {
            Reset();
            return;
        }
        TickPeers();
        TickOwn();
    }

    void Reset()
    {
        g_own = OwnState{};
        for (PeerState& s : g_peers) s = PeerState{};
        g_epoch = 0;
    }

    void OnOwnDamage(int kind, uint64_t weapon, uint8_t attackerSlot,
                     float damage, bool downed)
    {
        if (boot::ExtLoaded() || !net::player_status::MatchLive()) return;
        if (kind < core::DR_DOWNED || kind > core::DR_FLAME) return;
        if (!(damage > 0.0f) || damage >= 100000.0f) return;
        const uint8_t wc = core::ClassifyWeapon(
            weapon, weapon == SID("flamethrower"), weapon == core::kMolotov);
        const bool prone = downed || (downed_bridge::Installed()
            && net::player_status::LocalDowned());
        if (!core::TriggerAllowed(kind, wc, true, Busy(), OptedIn(),
                                  BurnOptedOut(), prone))
            return;
        StartOwn(kind, wc, DirOfVictim(attackerSlot), prone, weapon, damage);
    }

    void Handle(uint8_t sender, const uint8_t* data, uint8_t len)
    {
        if (boot::ExtLoaded() || sender >= kMaxNetPlayers) return;
        const uint64_t now = NowMs();
        core::Received& seen = g_peers[sender].seen;
        if (!core::ShouldAcceptWire(seen, data, len, now)) return;
        core::Announcement in{};
        if (!core::DecodeAnnouncement(data, len, in)) return;
        core::NoteAccepted(seen, in, now);
        TO1_LOG("[death-react] slot %u announces %s death - %s, class %s%s",
                sender, core::KindName(in.kind), core::DirName(in.dir),
                core::WeaponClassName(in.wc), in.prone ? ", prone" : "");
        PreStart(sender);
    }

    bool OwnHoldActive() noexcept
    {
        return !boot::ExtLoaded() && g_own.active && !g_own.released;
    }

    bool PuppetPreHold(int slot) noexcept
    {
        if (boot::ExtLoaded() || slot < 0 || slot >= kMaxNetPlayers) return false;
        const PeerState& s = g_peers[slot];
        if (!s.active || !s.pre || s.released) return false;
        const uint64_t frame = engine::frame::Count();
        return (frame < s.preFrame
                || frame - s.preFrame < core::kPreHoldFrames) && T60() < s.end;
    }

    bool PuppetBusy(int slot) noexcept
    {
        if (boot::ExtLoaded() || slot < 0 || slot >= kMaxNetPlayers) return false;
        const PeerState& s = g_peers[slot];
        if (!s.active) return false;
        const uint64_t frame = engine::frame::Count();
        return s.released
            ? (frame < s.ragFrame || frame - s.ragFrame < core::kHoldEndFrames)
            : T60() < s.end;
    }

} // namespace net::match::death_react
