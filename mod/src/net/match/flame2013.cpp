#include "flame2013.hpp"

#include "flame2013-core.hpp"

#include "loader/boot.hpp"
#include "log.hpp" // script.hpp template diagnostics
#include "engine/exe_side.hpp"
#include "engine/flag.hpp"
#include "engine/frame.hpp"
#include "engine/local-player.hpp"
#include "engine/ptr.hpp"
#include "engine/script.hpp"
#include "net/game/net-engine.hpp"
#include "net/game/player-status.hpp"
#include "net/match/hit-rel.hpp"
#include "net/match/net-player.hpp"
#include "net/online/net-session.hpp"

#include <safetyhook.hpp>

#include <algorithm>
#include <cmath>
#include <cstdint>
#include <cstdio>
#include <cstring>

namespace net::match::flame2013 {

    namespace {

        namespace core = net::match::flame2013::core;

        constexpr int kLogCap = 40;
        constexpr uint64_t kFireKeepAliveT60 = static_cast<uint64_t>(core::kSendKeepAliveT60);

        // npc-fire-weapon guard (tools/ext/flame2013.c lines 67-105). The ext
        // swaps rec+8 through hook_rec8; we inline-hook the resolved rec+8
        // function instead, but only after its first bytes are verified.
        constexpr int    kNpcFireLogCap = 6;      // swallow / opt-in lines, total
        constexpr int    kInstallLogCap = 4;
        constexpr uint64_t kLookupRetryMs = 500;   // script records load late on the first frame
        constexpr size_t kRecordReadBytes = static_cast<size_t>(SCRIPT_FUNC_INDEX + 1) * sizeof(uint64_t);
        constexpr size_t kPrologueBytes = 16;      // enough for an x64 inline-hook patch
        constexpr size_t kPlayerReadBytes = 12128 + sizeof(uint64_t); // GetPlayerWeaponId reads player+12128

        core::Config g_cfg;
        core::Peer   g_peers[kMaxNetPlayers] = {};
        uint64_t     g_nextHitMs[kMaxNetPlayers] = {};
        uint64_t     g_engineFireT60[kMaxNetPlayers] = {}; // ext: g_fl_eng[slot]
        uint64_t     g_lastSendT60 = 0;
        bool         g_ownOn = false;
        int          g_prevClip = -1;
        uint64_t     g_clipDropFrame = 0;
        int          g_logN = 0;
        int          g_npcFireLogN = 0;
        int          g_npcFireOptIn = -1; // ext: g_fl_npc_fire_ok, read once after first match

        SafetyHookInline g_npcFireHook;
        bool g_installTried = false;      // permanent inert after a verified-rejection
        bool g_npcFireHooked = false;
        bool g_lookupTried = false;
        bool g_lookupMissLogged = false;
        uint64_t g_lastLookupMs = 0;
        int  g_installLogN = 0;

        bool ExtOwns() noexcept { return boot::ExtLoaded(); }
        bool LogCap() noexcept { return g_logN < kLogCap ? (++g_logN, true) : false; }
        bool NpcFireLogCap() noexcept { return g_npcFireLogN < kNpcFireLogCap ? (++g_npcFireLogN, true) : false; }

        uint64_t NowMs() noexcept
        {
            const double ms = ::engine::frame::NowMs();
            return ms > 0.0 ? static_cast<uint64_t>(ms) : 0ull;
        }

        uint64_t NowT60() noexcept
        {
            return ::engine::frame::T60();
        }

        bool SidecarPresent(const char* name) noexcept
        {
            return ::engine::flag::Present(name, 120);
        }

        bool Off() noexcept { return SidecarPresent(core::kNoFlame); }
        bool FxOff() noexcept { return SidecarPresent(core::kNoFx); }
        bool NpcFireOptIn() noexcept { return SidecarPresent(core::kNpcFire); }

        void RefreshConfig() noexcept
        {
            static uint64_t s_lastCheck = 0;
            static bool s_have = false;
            static core::Config s_cached;
            const uint64_t now = NowMs();
            if (s_have && now - s_lastCheck < 2000) {
                g_cfg = s_cached;
                return;
            }
            s_lastCheck = now;
            core::Config cfg;
            FILE* f = ::engine::exe_side::Open(core::kConfig, "r");
            if (f) {
                float d = cfg.dmg, t = cfg.tick, r = cfg.range, r0 = cfg.r0, sp = cfg.spread;
                if (std::fscanf(f, "%f %f %f %f %f", &d, &t, &r, &r0, &sp) == 5) {
                    cfg.ApplyValues(d, t, r, r0, sp);
                }
                std::fclose(f);
            }
            s_cached = cfg;
            s_have = true;
            g_cfg = cfg;
        }

        bool LocalPos(float out[3]) noexcept
        {
            if (!out) return false;
            const uint64_t pos = DC::Call<"player-position">();
            if (!pos || pos == ~0ULL) return false;
            if (!::engine::ptr::Readable(static_cast<uintptr_t>(pos), 12)) return false;
            const float* p = reinterpret_cast<const float*>(static_cast<uintptr_t>(pos));
            if (!std::isfinite(p[0] + p[1] + p[2])) return false;
            out[0] = p[0]; out[1] = p[1]; out[2] = p[2];
            return true;
        }

        bool AimDir(float dir[3]) noexcept
        {
            if (!dir) return false;
            const uint64_t rd = DC::Call<"camera-get-dir-through-reticle">();
            if (!rd || rd == ~0ULL) return false;
            if (!::engine::ptr::Readable(static_cast<uintptr_t>(rd), 12)) return false;
            const float* d = reinterpret_cast<const float*>(static_cast<uintptr_t>(rd));
            const float l = std::sqrt(d[0] * d[0] + d[1] * d[1] + d[2] * d[2]);
            if (!(l > 0.5f) || !(l < 1.5f)) return false;
            dir[0] = d[0] / l;
            dir[1] = d[1] / l;
            dir[2] = d[2] / l;
            return true;
        }

        bool CurrentWeaponIsFlame() noexcept
        {
            const uint64_t w = net::engine::GetPlayerWeaponId(::engine::local_player::Ptr());
            if (!w) return false;
            // Compare against known flame weapon sid; base weapon resolution is engine-owned.
            return w == SID("flamethrower") || w == core::Fnv1a64("flamethrower");
        }

        bool LocalFiring() noexcept
        {
            if (!CurrentWeaponIsFlame()) { g_prevClip = -1; g_clipDropFrame = 0; return false; }
            const float hp = ::engine::local_player::Health();
            if (!(hp > 0.0f)) return false;
            if (!net::player_status::MatchLive()) return false;

            // Clip-drop heuristic: flamethrower drains while firing.
            int clip = -1;
            const uint64_t w = net::engine::GetPlayerWeaponId(::engine::local_player::Ptr());
            if (w) {
                uint64_t a1[2] = { w, 0 };
                const uint64_t cl = DC::Call<"get-player-weapon-ammo-in-clip">(a1[0]);
                if (cl != ~0ULL) clip = static_cast<int>(static_cast<uint32_t>(cl));
            }
            if (clip >= 0 && g_prevClip >= 0 && clip < g_prevClip)
                g_clipDropFrame = ::engine::frame::Count() ? ::engine::frame::Count() : 1;
            g_prevClip = clip;
            if (clip == 0) return false;

            const uint64_t isf = DC::Call<"player-is-firing?">();
            const bool firingScript = isf != ~0ULL && (isf & 0xff);
            const bool droppedRecently = g_clipDropFrame && (::engine::frame::Count() - g_clipDropFrame <= 15);
            return firingScript || droppedRecently;
        }

        void SendFlameState(bool on) noexcept
        {
            if (!net::session::IsConnected()) return;
            uint8_t out[1] = {};
            core::Encode(on ? 1 : 0, out);
            net::session::SendEventRaw(kMsgFlame, out, sizeof out, kBroadcastSlot);
            g_lastSendT60 = NowT60();
        }

        bool PeerPos(int slot, float out[3], bool& downed) noexcept
        {
            if (!out) return false;
            if (slot < 0 || slot >= kMaxNetPlayers) return false;
            NetPlayer& p = NetPlayers::BySlot(slot);
            if (!p.active || p.IsLocal() || !p.spawned || p.dead) return false;
            if (net::player_status::PuppetDeadOrGrace(slot)) return false;
            const float* pos = p.stateNew.posX ? &p.stateNew.posX : nullptr;
            // PlayerNetState has posX,posY,posZ as first three floats.
            const float* pp = &p.State().posX;
            if (!pp || !std::isfinite(pp[0] + pp[1] + pp[2])) return false;
            out[0] = pp[0]; out[1] = pp[1]; out[2] = pp[2];
            downed = net::player_status::PuppetDowned(slot);
            (void)pos;
            return true;
        }

        void DoConeDamage(const float origin[3], const float dir[3]) noexcept
        {
            const uint64_t now = NowMs();
            const int me = net::session::MySlot();
            for (int sl = 0; sl < kMaxNetPlayers; ++sl) {
                if (sl == me) continue;
                if (net::player_status::PuppetDeadOrGrace(sl)) continue;
                if (net::player_status::PuppetDeadHere(sl)) continue;
                if (!NetPlayers::BySlot(sl).IsActiveRemote()) continue;
                if (NetPlayers::SlotIsFriendly(sl)) continue;

                float body[3] = {};
                bool downed = false;
                if (!PeerPos(sl, body, downed)) continue;

                float along = 0.0f, lat = 0.0f;
                if (!core::ConeHit(body, origin, dir, g_cfg, downed, along, lat)) continue;
                if (now < g_nextHitMs[sl]) continue;

                uint8_t hit[core::kHitPacketLen] = {};
                core::BuildHitPacket(SID("flamethrower"), g_cfg.dmg, hit);
                ::net::match::hitrel::SendHit(hit, sizeof hit, static_cast<uint8_t>(sl));
                g_nextHitMs[sl] = now + static_cast<uint64_t>(g_cfg.tick * 1000.0f);
                if (LogCap()) {
                    TO1_LOG("[FLAME2013] tick slot=%d along=%.2f lat=%.2f dmg=%.1f\n",
                            sl, static_cast<double>(along), static_cast<double>(lat),
                            static_cast<double>(g_cfg.dmg));
                }
            }
        }

        void TickOwnFlame() noexcept
        {
            RefreshConfig();
            if (Off()) {
                if (g_ownOn) {
                    g_ownOn = false;
                    SendFlameState(false);
                }
                return;
            }

            const bool fire = LocalFiring();
            if (fire != g_ownOn) {
                g_ownOn = fire;
                SendFlameState(fire);
                if (LogCap()) TO1_LOG("[FLAME2013] own flame %s\n", fire ? "ON" : "OFF");
            } else if (fire && core::KeepAliveDue(NowT60(), g_lastSendT60)) {
                SendFlameState(true);
            }

            if (!fire) return;
            float origin[3] = {};
            float dir[3] = {};
            if (!LocalPos(origin) || !AimDir(dir)) return;
            origin[0] += dir[0] * 0.6f;
            origin[1] += dir[1] * 0.6f + 1.0f;
            origin[2] += dir[2] * 0.6f;
            DoConeDamage(origin, dir);
        }

        void TickPeerFx() noexcept
        {
            if (Off() || FxOff()) return;
            // FX is intentionally inert unless a validated puppet asset/attach path exists.
            // We keep peer state for hit/gating decisions, but avoid spawning arbitrary assets.
        }

        // ---- npc-fire-weapon guard ---------------------------------------------------------
        // DC::Call<"npc-fire-weapon"> enters rec->val[SCRIPT_FUNC_INDEX]. The large DcValue
        // return uses the hidden-pointer ABI (MSVC x64: RCX=ret, RDX=argc, R8=argv, R9=sec).
        // The ext writes its thunk into rec+8 (hook_rec8); we inline-hook the function itself,
        // and only after the resolved address is proven to be real executable x64 prologue code.
        using NpcFireFn = void(__fastcall*)(DcValue*, int, DcValue*, uint64_t);

        bool BytesEq(const uint8_t* p, const uint8_t* pat, size_t n) noexcept
        {
            return !std::memcmp(p, pat, n);
        }

        bool SaneStack8(uint8_t v) noexcept
        {
            return v >= 0x10 && v <= 0x80 && (v & 7) == 0;
        }

        bool SaneStack32(uint32_t v) noexcept
        {
            return v >= 0x20 && v <= 0x4000 && (v & 15) == 0;
        }

        // Exact short prefixes of canonical MSVC x64 prologues seen in this exe's natives
        // (engine/patterns.hpp). Stack immediates must be sane allocations; an unrecognised
        // first byte sequence means we never hand the address to safetyhook.
        bool PrologueOk(const uint8_t* p) noexcept
        {
            static constexpr uint8_t kHome[][5] = {
                { 0x48, 0x89, 0x5c, 0x24, 0x08 }, // mov [rsp+8],rbx
                { 0x48, 0x89, 0x5c, 0x24, 0x10 },
                { 0x48, 0x89, 0x5c, 0x24, 0x18 },
                { 0x48, 0x89, 0x6c, 0x24, 0x10 }, // mov [rsp+10],rbp
                { 0x48, 0x89, 0x6c, 0x24, 0x18 },
                { 0x48, 0x89, 0x74, 0x24, 0x18 }, // mov [rsp+18],rsi
                { 0x48, 0x89, 0x7c, 0x24, 0x18 }, // mov [rsp+18],rdi
            };
            for (const auto& pat : kHome)
                if (BytesEq(p, pat, sizeof pat)) return true;

            static constexpr uint8_t kSub8[] = { 0x48, 0x83, 0xec };              // sub rsp,imm8
            static constexpr uint8_t kSub32[] = { 0x48, 0x81, 0xec };              // sub rsp,imm32
            static constexpr uint8_t kPushRbxSub8[] = { 0x40, 0x53, 0x48, 0x83, 0xec };
            static constexpr uint8_t kPushRbxSub32[] = { 0x40, 0x53, 0x48, 0x81, 0xec };
            static constexpr uint8_t kPushRbpRsiRdi[] = { 0x55, 0x56, 0x57 };
            static constexpr uint8_t kPushRbpR14R15[] = { 0x55, 0x41, 0x56, 0x41, 0x57 };
            static constexpr uint8_t kPushRbpRsiRdiSub8[] = { 0x55, 0x56, 0x57, 0x48, 0x83, 0xec };
            static constexpr uint8_t kPushR14R15Sub8[] = { 0x41, 0x56, 0x41, 0x57, 0x48, 0x83, 0xec };

            if (BytesEq(p, kSub8, sizeof kSub8)) return SaneStack8(p[3]);
            if (BytesEq(p, kSub32, sizeof kSub32)) {
                uint32_t imm = 0;
                std::memcpy(&imm, p + sizeof kSub32, sizeof imm);
                return SaneStack32(imm);
            }
            if (BytesEq(p, kPushRbxSub8, sizeof kPushRbxSub8)) return SaneStack8(p[sizeof kPushRbxSub8]);
            if (BytesEq(p, kPushRbxSub32, sizeof kPushRbxSub32)) {
                uint32_t imm = 0;
                std::memcpy(&imm, p + sizeof kPushRbxSub32, sizeof imm);
                return SaneStack32(imm);
            }
            return BytesEq(p, kPushRbpRsiRdi, sizeof kPushRbpRsiRdi)
                || BytesEq(p, kPushRbpR14R15, sizeof kPushRbpR14R15)
                || (BytesEq(p, kPushRbpRsiRdiSub8, sizeof kPushRbpRsiRdiSub8)
                    && SaneStack8(p[sizeof kPushRbpRsiRdiSub8]))
                || (BytesEq(p, kPushR14R15Sub8, sizeof kPushR14R15Sub8)
                    && SaneStack8(p[sizeof kPushR14R15Sub8]));
        }

        // engine::ptr::Readable only rules out non-committed / no-access pages; a
        // DcCallFunc must also be in an executable image section before we patch it.
        bool ExecutableCode(uintptr_t p, size_t bytes) noexcept
        {
            MEMORY_BASIC_INFORMATION mbi{};
            if (!::VirtualQuery(reinterpret_cast<const void*>(p), &mbi, sizeof mbi))
                return false;
            if (mbi.State != MEM_COMMIT)
                return false;
            constexpr DWORD kExec = PAGE_EXECUTE | PAGE_EXECUTE_READ
                                  | PAGE_EXECUTE_READWRITE | PAGE_EXECUTE_WRITECOPY;
            if (!(mbi.Protect & kExec) || (mbi.Protect & (PAGE_NOACCESS | PAGE_GUARD)))
                return false;
            const uintptr_t end = reinterpret_cast<uintptr_t>(mbi.BaseAddress) + mbi.RegionSize;
            return p + bytes <= end;
        }

        void InstallFail(const char* reason) noexcept
        {
            if (g_installLogN >= kInstallLogCap) return;
            ++g_installLogN;
            TO1_LOG("[FLAME2013] npc-fire guard inert (%s)\n", reason);
        }

        // ext: flame_is_gun(held) || (launcher_built() && held == fnv64(LAUNCHER_ID)).
        // LAUNCHER_ID is "t2r-launcher" in tools/ext/t2r-ext.c, the Launcher SID used by
        // expbow2013.cpp; "bow-explosive" shares the same clone path in this mod.
        bool HeldFlameOrLauncher(uint64_t held) noexcept
        {
            if (!held || held == ~0ULL) return false;
            return held == SID("flamethrower") || held == core::Fnv1a64("flamethrower")
                || held == SID("t2r-launcher") || held == SID("bow-explosive");
        }

        // ext: peer = t2r_peer(sl); peer[4] && *(u64*)(peer+0x60) == h. Native seams:
        // active / remote / spawned network slot, npcSid handle, readable player object.
        bool FindNpcFirePeer(uint64_t handle, int& slotOut) noexcept
        {
            for (int i = 0; i < kMaxNetPlayers; ++i) {
                NetPlayer& p = NetPlayers::BySlot(i);
                if (!p.active || p.IsLocal() || !p.spawned) continue;
                if (p.npcSid != handle) continue;
                if (!::engine::ptr::Readable(p.Ptr(), kPlayerReadBytes)) continue;
                slotOut = i;
                return true;
            }
            return false;
        }

        void __fastcall NpcFireGuardHook(DcValue* ret, int argc, DcValue* argv, uint64_t sec) noexcept
        {
            const uint64_t t60 = NowT60();
            bool swallow = false;

            if (argc >= 1 && t60 && argv
                && ::engine::ptr::Readable(reinterpret_cast<uintptr_t>(argv), sizeof argv->val[0])) {
                int slot = -1;
                if (FindNpcFirePeer(argv->val[0], slot)) {
                    const uint64_t held = net::engine::GetPlayerWeaponId(NetPlayers::BySlot(slot).Ptr());
                    const bool gun = HeldFlameOrLauncher(held);
                    if (gun) {
                        // ext reads t2r-flame-npc-fire.txt once, on the first match.
                        if (g_npcFireOptIn < 0)
                            g_npcFireOptIn = NpcFireOptIn() ? 1 : 0;
                        const bool first = g_engineFireT60[slot] == 0;
                        g_engineFireT60[slot] = t60;
                        if (first && NpcFireLogCap()) {
                            TO1_LOG("[FLAME2013] npc-fire slot=%d weapon=%llx action=%s\n",
                                    slot, static_cast<unsigned long long>(held),
                                    g_npcFireOptIn > 0 ? "let-through (crash test)" : "swallowed");
                        }
                        swallow = core::NpcFireGuard(gun, g_npcFireOptIn > 0);
                    }
                }
            }

            if (swallow) {
                if (ret && ::engine::ptr::Writable(reinterpret_cast<uintptr_t>(ret), sizeof ret->val[0]))
                    ret->val[0] = 0;
                return; // no flame on a puppet: the replay crashes on a non-NPC owner
            }
            if (g_npcFireHook)
                g_npcFireHook.fastcall<void>(ret, argc, argv, sec); // original for every other call
        }

    } // namespace

    void Install()
    {
        if (g_npcFireHooked || g_installTried) return;
        if (ExtOwns()) return; // the ext owns rec+8; leave the retry state for later

        const uint64_t now = NowMs();
        if (g_lookupTried && now - g_lastLookupMs < kLookupRetryMs) return;
        g_lookupTried = true;
        g_lastLookupMs = now;

        const DcValue* rec = DcManager::Lookup(SID("npc-fire-weapon"));
        if (!rec || !::engine::ptr::Readable(reinterpret_cast<uintptr_t>(rec), kRecordReadBytes)) {
            if (!g_lookupMissLogged) {
                g_lookupMissLogged = true;
                TO1_LOG("[FLAME2013] npc-fire guard waiting for 'npc-fire-weapon' script record\n");
            }
            return; // guarded retry on a later frame (~500 ms)
        }

        const uint64_t raw = rec->val[SCRIPT_FUNC_INDEX];
        if (!raw || raw == ~0ULL) {
            InstallFail("rec+8 has no function");
            g_installTried = true;
            return;
        }
        const uintptr_t fn = static_cast<uintptr_t>(raw);
        if (!::engine::ptr::Readable(fn, kPrologueBytes) || !ExecutableCode(fn, kPrologueBytes)
            || !PrologueOk(reinterpret_cast<const uint8_t*>(fn))) {
            InstallFail("rec+8 is not verified executable x64 prologue code");
            g_installTried = true;
            return;
        }

        try {
            g_npcFireHook = safetyhook::create_inline(reinterpret_cast<void*>(fn),
                                                      reinterpret_cast<void*>(&NpcFireGuardHook));
        } catch (...) {
            InstallFail("safetyhook create_inline threw");
            g_installTried = true;
            return;
        }
        if (!g_npcFireHook) {
            InstallFail("safetyhook create_inline returned no hook");
            g_installTried = true;
            return;
        }
        g_npcFireHooked = true;
        TO1_LOG("[FLAME2013] npc-fire guard hooked rec+8 npc-fire-weapon at 0x%llx\n",
                static_cast<unsigned long long>(fn));
    }

    void Tick()
    {
        if (ExtOwns()) return;
        if (!net::player_status::MatchLive()) {
            g_ownOn = false;
            return;
        }
        TickOwnFlame();
        TickPeerFx();
    }

    void OnEvent(uint8_t senderSlot, const uint8_t* data, uint8_t size)
    {
        if (ExtOwns() || !data) return;
        if (senderSlot >= kMaxNetPlayers) return;
        bool on = false;
        if (!core::Decode(data, size, on)) return;
        core::Note(g_peers[senderSlot], NowT60(), on);
        if (LogCap()) {
            TO1_LOG("[FLAME2013] peer %u flame %s\n", static_cast<unsigned>(senderSlot),
                    on ? "ON" : "OFF");
        }
    }

    void Reset()
    {
        for (auto& p : g_peers) p = core::Peer{};
        std::memset(g_nextHitMs, 0, sizeof g_nextHitMs);
        std::memset(g_engineFireT60, 0, sizeof g_engineFireT60);
        g_lastSendT60 = 0;
        g_ownOn = false;
        g_prevClip = -1;
        g_clipDropFrame = 0;
        g_logN = 0;
        g_cfg = core::Config{};
        // g_npcFireLogN / g_npcFireOptIn are process-lifetime caps like the ext's
        // static log counter and g_fl_npc_fire_ok; the installed hook stays too.
    }

    bool EngineFireSeen(int slot, uint64_t withinT60)
    {
        if (ExtOwns() || slot < 0 || slot >= kMaxNetPlayers) return false;
        const uint64_t seen = g_engineFireT60[slot];
        const uint64_t now = NowT60();
        if (!seen || !now || now < seen) return false;
        return now - seen <= withinT60;
    }

} // namespace net::match::flame2013
