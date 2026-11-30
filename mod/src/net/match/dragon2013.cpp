#include "dragon2013.hpp"

#include "dragon2013-core.hpp"

#include "loader/boot.hpp"
#include "log.hpp"             // TO1_LOG before engine/script.hpp
#include "engine/exe_side.hpp"
#include "engine/flag.hpp"
#include "engine/frame.hpp"
#include "engine/local-player.hpp"
#include "engine/ptr.hpp"
#include "engine/script.hpp"
#include "engine/vfx.hpp"
#include "net/game/player-status.hpp"
#include "net/match/hit-rel.hpp"
#include "net/match/net-player.hpp"
#include "net/online/net-session.hpp"
#include "net-protocol.hpp"

#include <algorithm>
#include <cmath>
#include <cstdint>
#include <cstdio>
#include <cstring>

namespace net::match::dragon2013 {

    namespace {

        namespace core = net::match::dragon2013::core;

        static_assert(core::kMsgDragon == NEVT_DRAGON,
                      "MSG_DRAGON must stay pinned to NEVT_DRAGON (0xB7)");
        static_assert(core::kHitPacketLen == 22, "Dragon hit body is 22 bytes");

        constexpr int kLogCap = 40;
        constexpr int kFxCap = 12;
        constexpr std::size_t kVisCount = static_cast<std::size_t>(kMaxNetPlayers) + 1;
        constexpr std::size_t kSelfVis = static_cast<std::size_t>(kMaxNetPlayers);

        struct FxGroup {
            const char* particle = nullptr;
            const char* joint = nullptr;
        };

        // deathreact.c's BD_FX: the hand-spawned fire groups used when the engine's
        // own burn state is unavailable (our own body, or a puppet it refuses to light).
        constexpr FxGroup kBurnFx[] = {
            { "fire-torso-upper", "spined" },
            { "fire-torso-lower", "spinea" },
            { "fire-head", "headb" },
            { "fire-arm-upper", "l_shoulder" },
            { "fire-arm-upper", "r_shoulder" },
            { "fire-arm-lower", "l_elbow" },
            { "fire-arm-lower", "r_elbow" },
            { "fire-leg-upper", "l_upper_leg" },
            { "fire-leg-upper", "r_upper_leg" },
            { "fire-leg-lower", "l_knee" },
            { "fire-leg-lower", "r_knee" },
            { "fire-torso-upper-flame", "spined" },
        };

        core::Config       g_cfg;
        core::Burn         g_burn[kMaxNetPlayers] = {};
        core::Visible      g_vis[kVisCount] = {};
        uint64_t           g_visFx[kVisCount][kFxCap] = {};
        uint8_t            g_visFxN[kVisCount] = {};
        bool               g_sendingTick = false;
        int                g_logN = 0;

        bool ExtOwns() noexcept { return boot::ExtLoaded(); }
        bool LogCap() noexcept { return g_logN < kLogCap ? (++g_logN, true) : false; }

        uint64_t NowMs() noexcept
        {
            const double ms = engine::frame::NowMs();
            return ms > 0.0 ? static_cast<uint64_t>(ms) : 1ull;
        }

        bool Sidecar(const char* name) noexcept
        {
            return engine::flag::Present(name, 120);
        }

        bool Off() noexcept { return Sidecar(core::kNoBurn); }

        void RefreshConfig() noexcept
        {
            static uint64_t last = 0;
            static bool have = false;
            static core::Config cached;
            const uint64_t now = NowMs();
            if (have && now - last < 2000) {
                g_cfg = cached;
                return;
            }
            last = now;
            core::Config cfg;
            if (FILE* f = engine::exe_side::Open(core::kConfig, "r")) {
                float d = cfg.dmg, t = cfg.tick, u = cfg.dur;
                if (std::fscanf(f, "%f %f %f", &d, &t, &u) == 3)
                    core::ApplyConfigValues(d, t, u, cfg);
                std::fclose(f);
            }
            cached = cfg;
            have = true;
            g_cfg = cfg;
        }

        uint8_t LocalSlot() noexcept
        {
            const int me = net::session::MySlot();
            if (me < 0 || me >= kMaxNetPlayers)
                return 0xFF;
            return static_cast<uint8_t>(me);
        }

        uint64_t SelfHandle() noexcept
        {
            const uintptr_t p = NetPlayers::LocalPtr();
            return p && engine::ptr::Readable(p, 0x180) ? static_cast<uint64_t>(p) : 0;
        }

        // A puppet handle is the NPC's script SID; the engine object behind it must
        // still be committed before any script / FX call touches it.
        uint64_t PuppetHandle(uint8_t slot) noexcept
        {
            if (slot >= kMaxNetPlayers) return 0;
            NetPlayer& p = NetPlayers::BySlot(static_cast<int>(slot));
            if (!p.active || p.IsLocal() || !p.spawned || p.dead || !p.npcSid)
                return 0;
            const uintptr_t obj = static_cast<uintptr_t>(DcManager::LookupObject(p.npcSid));
            if (!obj || !engine::ptr::Readable(obj, 0x180))
                return 0;
            return static_cast<uint64_t>(p.npcSid);
        }

        void SendBurnWire(uint8_t victim, float secs) noexcept
        {
            if (!net::session::IsConnected()) return;
            uint8_t out[2] = {};
            core::Wire wire = core::MakeWire(victim, secs);
            core::EncodeWire(wire, out);
            net::session::SendEventRaw(static_cast<uint8_t>(core::kMsgDragon),
                                       out, sizeof out, kBroadcastSlot);
        }

        void KillVisFx(std::size_t idx) noexcept
        {
            for (uint8_t i = 0; i < g_visFxN[idx]; ++i)
                if (g_visFx[idx][i])
                    engine::vfx::KillParticles(g_visFx[idx][i]);
            g_visFxN[idx] = 0;
            std::memset(g_visFx[idx], 0, sizeof g_visFx[idx]);
        }

        void PutOut(std::size_t idx, core::Visible& vis) noexcept
        {
            KillVisFx(idx);
            if (vis.lit && vis.h && idx != kSelfVis)
                DC::Call<"npc-put-out-fire">(vis.h);
            core::Hide(vis);
        }

        void ShowBurn(std::size_t idx, uint64_t handle, float secs) noexcept
        {
            if (idx >= kVisCount) return;
            core::Visible& vis = g_vis[idx];
            if (!(secs > 0.0f) || !handle) {
                PutOut(idx, vis);
                return;
            }
            const uint64_t old = vis.h;
            const bool same = vis.until_ms && old == handle;
            core::Show(vis, NowMs(), handle, secs);
            if (same)
                return;   // same body: the engine keeps its fire, only the deadline moves

            PutOut(idx, vis);
            core::Show(vis, NowMs(), handle, secs);

            bool lit = false;
            if (idx != kSelfVis && handle) {
                DC::Call<"npc-set-on-fire">(handle, 0, SID("person-on-fire"));
                const uint64_t answer = DC::Call<"npc-is-on-fire?">(handle);
                lit = answer != ~0ULL && (answer & 0xff) != 0;
            }
            vis.lit = lit;

            if (!lit) {
                const uintptr_t fxOwner = idx == kSelfVis
                    ? static_cast<uintptr_t>(handle)
                    : static_cast<uintptr_t>(DcManager::LookupObject(handle));
                for (const FxGroup& fx : kBurnFx) {
                    if (g_visFxN[idx] >= kFxCap) break;
                    const uint64_t h = engine::vfx::ArmorFxSpawn(
                        SID(fx.particle), fxOwner, fx.joint);
                    if (h && h != ~0ULL)
                        g_visFx[idx][g_visFxN[idx]++] = h;
                }
            }
            if (LogCap()) {
                TO1_LOG("[DRAGON2013] vis %zu set alight %.1f s - engine burn %s, %u groups by hand\n",
                        idx, static_cast<double>(secs), lit ? "ON" : "off",
                        static_cast<unsigned>(g_visFxN[idx]));
            }
        }

        void StopBurn(uint8_t slot, const char* why) noexcept
        {
            if (slot >= kMaxNetPlayers || !g_burn[slot].until_ms) return;
            if (LogCap()) {
                TO1_LOG("[DRAGON2013] our burn on slot %u ends (%s) - %d ticks, %.0f damage\n",
                        static_cast<unsigned>(slot), why, g_burn[slot].ticks,
                        static_cast<double>(g_burn[slot].total));
            }
            core::Stop(g_burn[slot]);
            SendBurnWire(slot, 0.0f);
            ShowBurn(static_cast<std::size_t>(slot), 0, 0.0f);
        }

    } // namespace

    void NoteSentHit(const uint8_t* buf, uint64_t len, uint8_t victim)
    {
        if (ExtOwns() || g_sendingTick || !buf || len < core::kHitPacketLen)
            return;
        if (victim >= kMaxNetPlayers || victim == LocalSlot())
            return;

        uint64_t weapon = 0, ammo = 0;
        float damage = 0.0f;
        if (!core::DecodeHitPacket(buf, static_cast<std::size_t>(len),
                                   weapon, ammo, damage))
            return;
        if (!core::DragonGun(weapon, SID("shotgun-dragon"))
            || ammo == SID(core::kAmmo)
            || !(damage > 0.0f) || damage >= core::kDamageLimit)
            return;
        if (!net::player_status::MatchLive()) return;

        RefreshConfig();
        if (Off() || !(g_cfg.dur > 0.0f) || !(g_cfg.dmg > 0.0f))
            return;

        const uint64_t handle = PuppetHandle(victim);
        if (!handle || net::player_status::PuppetDowned(static_cast<int>(victim))
            || net::player_status::PuppetDeadOrGrace(static_cast<int>(victim))
            || NetPlayers::SlotIsFriendly(static_cast<int>(victim)))
            return;

        const uint64_t now = NowMs();
        const bool fresh = core::Ignite(g_burn[victim], now, handle, g_cfg);
        if (LogCap()) {
            TO1_LOG("[DRAGON2013] shell hit %.1f on slot %u - %s, burn %.0f every %.2f s for %.1f s\n",
                    static_cast<double>(damage), static_cast<unsigned>(victim),
                    fresh ? "set alight" : "burn restarted",
                    static_cast<double>(g_cfg.dmg), static_cast<double>(g_cfg.tick),
                    static_cast<double>(g_cfg.dur));
        }
        SendBurnWire(victim, g_cfg.dur);
        ShowBurn(static_cast<std::size_t>(victim), handle, g_cfg.dur);
    }

    void OnEvent(uint8_t senderSlot, const uint8_t* data, uint8_t size)
    {
        if (ExtOwns() || senderSlot >= kMaxNetPlayers) return;
        core::Wire wire;
        if (!core::DecodeWire(data, size, wire)) return;
        if (!net::player_status::MatchLive()) return;

        const uint8_t me = LocalSlot();
        if (wire.victim == me) {
            ShowBurn(kSelfVis, SelfHandle(), core::TenthsToSecs(wire.tenths));
            if (LogCap()) {
                TO1_LOG("[DRAGON2013] slot %u says we burn %.1f s\n",
                        static_cast<unsigned>(senderSlot),
                        static_cast<double>(core::TenthsToSecs(wire.tenths)));
            }
            return;
        }
        const uint64_t handle = PuppetHandle(wire.victim);
        ShowBurn(static_cast<std::size_t>(wire.victim), handle,
                 core::TenthsToSecs(wire.tenths));
        if (LogCap()) {
            TO1_LOG("[DRAGON2013] slot %u says slot %u burns %.1f s\n",
                    static_cast<unsigned>(senderSlot),
                    static_cast<unsigned>(wire.victim),
                    static_cast<double>(core::TenthsToSecs(wire.tenths)));
        }
    }

    void Tick()
    {
        if (ExtOwns()) return;
        RefreshConfig();
        const uint64_t now = NowMs();
        const bool inMatch = net::player_status::MatchLive();
        const bool enabled = !Off();

        for (uint8_t slot = 0; slot < kMaxNetPlayers; ++slot) {
            if (!g_burn[slot].until_ms) continue;
            const uint64_t handle = PuppetHandle(slot);
            if (core::ShouldStop(now, g_burn[slot], inMatch, enabled, handle,
                                 handle == 0,
                                 net::player_status::PuppetDowned(static_cast<int>(slot)),
                                 net::player_status::PuppetDeadOrGrace(static_cast<int>(slot)))) {
                StopBurn(slot, !inMatch ? "left the match"
                           : !enabled ? "burn switched off"
                           : handle != g_burn[slot].h ? "body changed"
                           : net::player_status::PuppetDowned(static_cast<int>(slot))
                               ? "went down"
                               : "burnt out / dead");
                continue;
            }
            if (!core::TickDue(g_burn[slot], now, g_cfg)) continue;

            uint8_t hit[core::kHitPacketLen] = {};
            core::BuildHitPacket(SID("shotgun-dragon"), SID(core::kAmmo),
                                 g_cfg.dmg, hit);
            g_sendingTick = true;
            net::match::hitrel::SendHit(hit, sizeof hit, slot);
            g_sendingTick = false;
            ++g_burn[slot].ticks;
            g_burn[slot].total += g_cfg.dmg;
            if (LogCap()) {
                TO1_LOG("[DRAGON2013] burn tick on slot %u - %.0f\n",
                        static_cast<unsigned>(slot), static_cast<double>(g_cfg.dmg));
            }
        }

        for (std::size_t i = 0; i < kVisCount; ++i) {
            core::Visible& vis = g_vis[i];
            if (!vis.until_ms) continue;
            if (!inMatch) {
                PutOut(i, vis);
                continue;
            }
            if (!core::Burning(vis, now)) {
                PutOut(i, vis);
                continue;
            }
            if (i == kSelfVis) {
                const uint64_t handle = SelfHandle();
                if (!handle || handle != vis.h
                    || !net::player_status::LocalAlive()
                    || net::player_status::LocalDowned()) {
                    PutOut(i, vis);
                }
                continue;
            }
            const uint8_t slot = static_cast<uint8_t>(i);
            const uint64_t handle = PuppetHandle(slot);
            if (!handle || handle != vis.h
                || net::player_status::PuppetDowned(static_cast<int>(slot))
                || net::player_status::PuppetDeadOrGrace(static_cast<int>(slot))) {
                PutOut(i, vis);
            }
        }
    }

    void Reset()
    {
        if (ExtOwns()) return;
        for (auto& burn : g_burn)
            core::Stop(burn);
        for (std::size_t i = 0; i < kVisCount; ++i) {
            PutOut(i, g_vis[i]);
        }
        g_sendingTick = false;
        g_logN = 0;
    }

} // namespace net::match::dragon2013
