// ported from tools/ext/weather.c. Pure rules live in weather-core.hpp; the
// host/client wire, sidecar files, render-setting, camera and pinned-RVA hook
// seams stay here.

#include "weather.hpp"

#include "weather-data.hpp"

#include "boot.hpp"
#include "log.hpp"               // script.hpp's template diagnostics use TO1_LOG
#include "engine/exe_side.hpp"
#include "engine/flag.hpp"
#include "engine/lobby.hpp"
#include "engine/ptr.hpp"
#include "engine/render-camera.hpp"
#include "engine/script.hpp"
#include "net/online/net-config.hpp"
#include "net/online/net-session.hpp"
#include "net/protocol/net-protocol.hpp"

#include <windows.h>

#include <safetyhook.hpp>

#include <atomic>
#include <cstdio>
#include <cstdint>
#include <cstring>

namespace net::match::weather {

    namespace {

        namespace core = net::match::weather::core;

        core::State   g;
        core::BedState g_beds;
        int      g_mask = core::kDefaultMask;
        uint64_t g_maskAt = 0;
        uint64_t g_forceAt = 0;
        float    g_force = 0.0f;
        bool     g_haveForce = false;
        int      g_logN = 0;
        int      g_pinN = 0;
        int      g_shiftN = 0;

        // ---- pinned exe seam (ext 1.6.10721 RVAs) -----------------------------
        constexpr uintptr_t kRvaGate  = 0x1bc9dc0; // region_task_gate_active
        constexpr uintptr_t kRvaSpawn = 0x1bc9ab0; // region aux SfxProcess spawn
        constexpr uintptr_t kRvaStop  = 0x1bc8420; // region aux stop
        constexpr uintptr_t kRvaVoice = 0x1aa5ba0; // AudioManager voice command
        constexpr uintptr_t kRvaMgr   = 0x1270a80; // subsystem table getter (0xb, 0)

        // The ext verifies these exact prologues before its detours; we do the
        // same before handing the address to safetyhook::create_inline.
        static const uint8_t kGatePrologue[14] = {
            0x48, 0x89, 0x5c, 0x24, 0x10, 0x48, 0x89, 0x6c, 0x24, 0x18,
            0x56, 0x57, 0x41, 0x56
        };
        static const uint8_t kSpawnPrologue[16] = {
            0x48, 0x89, 0x5c, 0x24, 0x18, 0x55, 0x56, 0x57, 0x48, 0x8d,
            0xac, 0x24, 0x80, 0xfc, 0xff, 0xff
        };
        static const uint8_t kStopPrologue[16] = {
            0x40, 0x53, 0x48, 0x83, 0xec, 0x30, 0x48, 0xb8, 0x64, 0xc9,
            0x10, 0x17, 0x8d, 0x60, 0xb3, 0x05
        };

        SafetyHookInline      g_gateHook;
        SafetyHookInline      g_spawnHook;
        SafetyHookInline      g_stopHook;
        std::atomic<bool>     g_installTried{false};
        std::atomic<uint8_t>  g_hooked{0};
        std::atomic<bool>     g_bedsLive{false};
        std::atomic<long>     g_gateHit[2] = { {0}, {0} };
        std::atomic<long>     g_fadeLog{0};
        int                   g_probeN = 0;

        // ext's cache of region-record pointer -> bed class (0 / 1 / 2).
        struct NameCache { uint8_t* p = nullptr; uint8_t c = 0; } g_classCache[1024];

        // ext's per-aux name / class cache, used by the fade logs.
        struct AuxName { uint8_t* aux = nullptr; char name[96] = {}; int cls = 0; } g_auxNames[128];
        int g_auxNameI = 0;

        // Deferred stop (fade-out then kill) and fresh-bed fade-in queues.
        struct PendingKill { uint8_t* aux = nullptr; uint64_t a2 = 0; uint64_t killAt = 0; } g_kills[64];
        struct PendingIn   { uint8_t* aux = nullptr; uint64_t t0 = 0; int tries = 0; float fade = 0.0f; } g_fades[64];

        // Private camera-hold symbols (ext g_spl_hold): copied in by AddHoldSymbol.
        struct HoldSym { char name[96] = {}; } g_holds[32];
        int g_nHolds = 0;

        // Guarded generated data (sp_lighting.h) contributions, separate from the
        // producer seams so a producer symbol is not lost when the map changes.
        int         g_dataMap = -2;        // -2 unresolved, -1 no matching table
        int         g_nGenHolds = 0;
        const char* g_genHolds[16] = {};
        core::Volume g_vols[core::kMaxVolumes];
        int         g_nVols = 0;
        float       g_lastCam[3] = { 0.0f, 0.0f, 0.0f };
        uint64_t    g_camAt = 0;
        bool        g_haveCam = false;

        uint8_t* Base() noexcept { return reinterpret_cast<uint8_t*>(::GetModuleHandleW(nullptr)); }

        bool ExtOwns() noexcept { return boot::ExtLoaded(); }

        bool LogCap() noexcept { return g_logN < 40 ? (++g_logN, true) : false; }

        bool PrologueOk(uintptr_t rva, const uint8_t* bytes, size_t n) noexcept
        {
            uint8_t* exe = Base();
            return exe && engine::ptr::Readable(reinterpret_cast<uintptr_t>(exe) + rva, 32)
                && !std::memcmp(exe + rva, bytes, n);
        }

        template <typename Hook>
        bool HookAt(Hook& hook, uintptr_t rva, void* fn) noexcept
        {
            try {
                hook = safetyhook::create_inline(Base() + rva, fn);
            }
            catch (...) {
                return false;
            }
            return static_cast<bool>(hook);
        }

        // ext mpsnow_winter / wx_winter_map: the lobby's map index resolves
        // through the same map table the vote uses.
        const char* CurrentMapName() noexcept
        {
            uint8_t* lc = engine::lobby::RawObject();
            if (!lc || !engine::ptr::Readable(reinterpret_cast<uintptr_t>(lc), 0x20))
                return nullptr;
            const int idx = lc[0x18];
            if (idx < 0 || idx >= net::config::MapCount())
                return nullptr;
            return net::config::Map(idx).name;
        }

        bool WinterMap() noexcept
        {
            const char* name = CurrentMapName();
            return name && std::strcmp(name, core::kWinterMap) == 0;
        }

        // Lobby names are short ("Supermarket"); generated levels are pack names
        // ("pat-jackson-supermarket"). A case-insensitive substring ties them
        // together without hard-coding a private map index in the native owner.
        bool ContainsCI(const char* hay, const char* needle) noexcept
        {
            if (!hay || !needle || !*needle)
                return false;
            const auto lower = [](unsigned char c) noexcept {
                return c >= 'A' && c <= 'Z' ? static_cast<unsigned char>(c + ('a' - 'A')) : c;
            };
            for (const char* p = hay; *p; ++p) {
                size_t k = 0;
                while (needle[k] && p[k]
                       && lower(static_cast<unsigned char>(p[k]))
                          == lower(static_cast<unsigned char>(needle[k])))
                    ++k;
                if (!needle[k])
                    return true;
            }
            return false;
        }

        int ResolveDataMap() noexcept
        {
            const char* name = CurrentMapName();
            const int count = data::Count();
            if (!name || count <= 0)
                return -1;
            for (int i = 0; i < count; ++i)
                if (ContainsCI(data::Level(i), name))
                    return i;
            return -1;
        }

        // Register the generated map's doorways / hold symbols once per map and
        // cache its interior volumes for the per-camera test. Tick() re-resolves
        // the map every frame; Reset() drops the cache so a level reload refeds.
        void FeedGenerated() noexcept
        {
            const int idx = ResolveDataMap();
            if (idx == g_dataMap)
                return;
            g_dataMap = idx;
            g_nGenHolds = 0;
            g_nVols = 0;
            core::ClearOpenings(g);
            if (idx < 0)
                return;

            core::Opening openings[core::kMaxOpenings];
            const int nOpen = data::Openings(idx, openings, core::kMaxOpenings);
            for (int i = 0; i < nOpen; ++i)
                (void)core::AddOpening(g, openings[i].box);
            const char* holds[16] = {};
            const int nHold = data::Holds(idx, holds, 16);
            for (int i = 0; i < nHold && g_nGenHolds < 16; ++i)
                if (holds[i])
                    g_genHolds[g_nGenHolds++] = holds[i];
            g_nVols = data::Volumes(idx, g_vols, core::kMaxVolumes);
            if (nOpen || nHold || g_nVols)
                TO1_LOG("[WEATHER] generated SP lighting data: %d doorways, %d wind holds, %d interior volumes\n",
                        nOpen, nHold, g_nVols);
        }

        // ext imm_spl_regions_tick's camera snapshot: camera inside an SP convex
        // volume, with a teleport flagged on a fresh snapshot, >8 m move or a
        // long gap. The camera itself comes from the read-only native observer.
        void UpdateCameraState(uint64_t now) noexcept
        {
            if (g_nVols <= 0)
                return;                    // leave producer-fed state untouched
            float pos[3] = {}, fwd[3] = {};
            if (!engine::render_camera::Get(pos, fwd))
                return;
            const float dx = pos[0] - g_lastCam[0];
            const float dy = pos[1] - g_lastCam[1];
            const float dz = pos[2] - g_lastCam[2];
            const bool jump = !g_haveCam || now - g_camAt >= 500
                || dx * dx + dy * dy + dz * dz > 64.0f;
            g_lastCam[0] = pos[0];
            g_lastCam[1] = pos[1];
            g_lastCam[2] = pos[2];
            g_camAt = now;
            g_haveCam = true;
            core::SetInside(g, core::InsideVolumes(g_vols, g_nVols, pos));
            if (jump)
                core::NoteCameraJump(g);
        }

        // ext reads t2r-weather-force.txt every frame; cache the float for 2 s
        // so the per-frame layer path never touches the disk.
        bool Force(float& out, uint64_t now) noexcept
        {
            if (now - g_forceAt < 2000 && g_haveForce) {
                out = g_force;
                return true;
            }
            g_forceAt = now;
            FILE* f = engine::exe_side::Open(core::kForce, "r");
            if (!f) {
                g_haveForce = false;
                return false;
            }
            float v = 1.0f;
            if (std::fscanf(f, "%f", &v) != 1 || v < 0.0f || v > 1.0f)
                v = 1.0f;
            std::fclose(f);
            g_force = v;
            g_haveForce = true;
            out = v;
            return true;
        }

        void RefreshMask(uint64_t now) noexcept
        {
            if (now - g_maskAt <= 2000)
                return;
            g_maskAt = now;
            g_mask = core::kDefaultMask;
            FILE* f = engine::exe_side::Open(core::kLayerFile, "r");
            if (!f)
                return;
            int v = core::kDefaultMask;
            if (std::fscanf(f, "%d", &v) != 1)
                v = core::kDefaultMask;
            std::fclose(f);
            g_mask = v;
        }

        // override-render-settings(sid, 0, 0, 0, prio, 0, 1, 0, strength), the
        // same per-frame native the ext's imm_rs_call wraps.
        void ApplyLayer(int i, float strength) noexcept
        {
            const core::Layer& l = core::kLayers[i];
            DC::Call<"override-render-settings">(SID(l.sym), 0.0f, 0.0f, 0,
                                                 static_cast<uint64_t>(l.prio),
                                                 0, 1, 0, strength);
        }

        // ext wx_shift. Rewrite the symbol's seven persistent distance keys to
        // stock + d, only when d moved by >= 0.05 m (or is returning to stock).
        void ApplyDistanceShift(float d) noexcept
        {
            if (!core::ShiftNeeded(d, g.shifted))
                return;
            const uint64_t group = SID(core::kLayers[0].sym);
            for (const core::DistKey& k : core::kDist) {
                const float v = k.stock + d;
                uint32_t bits = 0;
                std::memcpy(&bits, &v, sizeof bits);
                DC::Call<"change-render-setting-value-float">(group, SID(k.key),
                                                              static_cast<uint64_t>(bits));
            }
            g.shifted = d;
        }

        // ext's wind pin: x=1, z=0 on the three fixed patrol symbols plus any
        // private camera-hold symbols registered by AddHoldSymbol().
        void ApplyWindPin() noexcept
        {
            uint32_t xb = 0, zb = 0;
            const float one = core::kDirXVal, zero = core::kDirZVal;
            std::memcpy(&xb, &one, sizeof xb);
            std::memcpy(&zb, &zero, sizeof zb);
            const uint64_t kx = SID(core::kDirX), kz = SID(core::kDirZ);
            int n = 0;
            const auto pin = [&](const char* sym) noexcept {
                const uint64_t group = SID(sym);
                DC::Call<"change-render-setting-value-float">(group, kx, static_cast<uint64_t>(xb));
                DC::Call<"change-render-setting-value-float">(group, kz, static_cast<uint64_t>(zb));
                ++n;
            };
            for (const char* sym : core::kDirSymbols)
                pin(sym);
            for (int i = 0; i < g_nHolds; ++i)
                pin(g_holds[i].name);
            for (int i = 0; i < g_nGenHolds; ++i)
                pin(g_genHolds[i]);
            if (g_pinN < 3 && LogCap()) {
                ++g_pinN;
                TO1_LOG("[WEATHER] wind direction pinned to (1,0) on %d symbol(s)\n", n);
            }
        }

        void Send(float tgt) noexcept
        {
            if (!net::session::IsConnected())
                return;
            uint8_t pod[core::kPodBytes] = {};
            core::Encode(pod, tgt);
            net::session::SendEventRaw(static_cast<uint8_t>(core::kMsg), pod,
                                       static_cast<uint8_t>(sizeof pod), core::kBroadcast);
        }

        // ---- storm wind-bed hook seam ----------------------------------------
        const char* RegionName(uint8_t* rg) noexcept
        {
            if (!rg || !engine::ptr::Readable(reinterpret_cast<uintptr_t>(rg), 8))
                return nullptr;
            const char* nm = *reinterpret_cast<const char* const*>(rg);
            if (!nm || !engine::ptr::Readable(reinterpret_cast<uintptr_t>(nm), 64))
                return nullptr;
            return nm;
        }

        int Classify(uint8_t* rg) noexcept
        {
            if (!rg)
                return 0;
            const unsigned h = (static_cast<unsigned>(reinterpret_cast<uintptr_t>(rg) >> 4)) & 1023u;
            if (g_classCache[h].p == rg)
                return g_classCache[h].c;
            const int c = core::BedClass(RegionName(rg));
            g_classCache[h].p = rg;
            g_classCache[h].c = static_cast<uint8_t>(c);
            return c;
        }

        int FindAux(uint8_t* aux) noexcept
        {
            for (int i = 0; i < 128; ++i)
                if (g_auxNames[i].aux == aux)
                    return i;
            return -1;
        }

        void ProbeLog(const char* what, const char* nm, uint8_t* aux) noexcept
        {
            if (g_probeN >= 300)
                return;
            ++g_probeN;
            float pos[3] = { 0.0f, 0.0f, 0.0f }, fwd[3] = { 0.0f, 0.0f, 0.0f };
            const bool haveCam = engine::render_camera::Get(pos, fwd);
            TO1_LOG("[WEATHER] audio bed %s %s aux %p | camera %s%.1f %.1f %.1f storm %.2f beds %d/%d\n",
                    what, nm ? nm : "?", static_cast<void*>(aux),
                    haveCam ? "" : "unavailable ",
                    static_cast<double>(pos[0]), static_cast<double>(pos[1]),
                    static_cast<double>(pos[2]), static_cast<double>(g.env),
                    g_beds.on[0] ? 1 : 0, g_beds.on[1] ? 1 : 0);
        }

        // ext wxa_proc: validate the SfxProcess aux and resolve its process.
        uint8_t* Proc(uint8_t* aux) noexcept
        {
            if (!aux || !engine::ptr::Readable(reinterpret_cast<uintptr_t>(aux), 0x28)
                || *reinterpret_cast<const uint64_t*>(aux) != core::kAuxMagic)
                return nullptr;
            uint8_t* h = *reinterpret_cast<uint8_t**>(aux + 0x18);
            const uint32_t id = *reinterpret_cast<const uint32_t*>(aux + 0x20);
            if (!h || !id || !engine::ptr::Readable(reinterpret_cast<uintptr_t>(h), 16))
                return nullptr;
            uint8_t* pr = *reinterpret_cast<uint8_t**>(h + 8);
            if (!pr || !engine::ptr::Readable(reinterpret_cast<uintptr_t>(pr), 0x4a0)
                || *reinterpret_cast<const uint32_t*>(pr + 0x94) != id)
                return nullptr;
            return pr;
        }

        void VoiceCmd(uint32_t voice, uint32_t mode, float t) noexcept
        {
            uint8_t* exe = Base();
            if (!voice || !exe
                || !engine::ptr::Readable(reinterpret_cast<uintptr_t>(exe) + kRvaMgr, 16)
                || !engine::ptr::Readable(reinterpret_cast<uintptr_t>(exe) + kRvaVoice, 16))
                return;
            using GetMgr = void*(__fastcall*)(int, int);
            void* mgr = reinterpret_cast<GetMgr>(exe + kRvaMgr)(0xb, 0);
            if (!mgr)
                return;
            using Cmd = void(__fastcall*)(void*, uint32_t, uint32_t, float, float);
            reinterpret_cast<Cmd>(exe + kRvaVoice)(mgr, voice, mode, t, 0.0f);
        }

        void FlushKill(int i) noexcept
        {
            uint8_t* aux = g_kills[i].aux;
            g_kills[i].aux = nullptr;
            // A level that unloaded meanwhile destroyed the aux: skip the kill.
            if (Proc(aux) && g_stopHook)
                g_stopHook.fastcall<void>(aux, g_kills[i].a2);
        }

        uint8_t __fastcall HkGate(uint8_t* rg) noexcept
        {
            const uint8_t r = g_gateHook.fastcall<uint8_t>(rg);
            const int cls = r || !g_bedsLive.load(std::memory_order_relaxed) ? 0 : Classify(rg);
            if (cls > 0 && g_beds.on[cls - 1]) {
                g_gateHit[cls - 1].fetch_add(1, std::memory_order_relaxed);
                return 1;
            }
            return r;
        }

        void* __fastcall HkSpawn(uint8_t* aux, uint8_t* rg) noexcept
        {
            const bool mine = g_bedsLive.load(std::memory_order_relaxed) && aux
                && engine::ptr::Readable(reinterpret_cast<uintptr_t>(aux), 16)
                && *reinterpret_cast<const uint64_t*>(aux) == core::kAuxMagic;
            if (mine) {
                // Re-entered while fading out: the old bed goes now.
                for (int i = 0; i < 64; ++i)
                    if (g_kills[i].aux == aux)
                        FlushKill(i);
                ProbeLog("START", RegionName(rg), aux);
            }
            void* result = g_spawnHook.fastcall<void*>(aux, rg);
            if (mine) {
                const int cls = Classify(rg);
                int k = FindAux(aux);
                if (k < 0)
                    k = (g_auxNameI++) & 127;
                g_auxNames[k].aux = aux;
                g_auxNames[k].cls = cls;
                const char* nm = RegionName(rg);
                std::snprintf(g_auxNames[k].name, sizeof g_auxNames[k].name, "%s", nm ? nm : "?");
                if (!engine::flag::Present(core::kNoBedFade, 120)) {
                    const float fade = core::FadeSeconds(cls, g.env);
                    for (int i = 0; i < 64; ++i) {
                        if (g_fades[i].aux)
                            continue;
                        g_fades[i].aux = aux;
                        g_fades[i].t0 = ::GetTickCount64();
                        g_fades[i].tries = 0;
                        g_fades[i].fade = fade;
                        break;
                    }
                }
            }
            return result;
        }

        void __fastcall HkStop(uint8_t* aux, uint64_t a2) noexcept
        {
            if (g_bedsLive.load(std::memory_order_relaxed) && aux
                && engine::ptr::Readable(reinterpret_cast<uintptr_t>(aux), 0x28)
                && *reinterpret_cast<const uint64_t*>(aux) == core::kAuxMagic) {
                const int k = FindAux(aux);
                const int cls = k >= 0 ? g_auxNames[k].cls : 0;
                const char* nm = k >= 0 ? g_auxNames[k].name : nullptr;
                ProbeLog("STOP", nm, aux);
                for (int i = 0; i < 64; ++i)
                    if (g_fades[i].aux == aux)
                        g_fades[i].aux = nullptr;

                uint8_t* pr = Proc(aux);
                if (pr && engine::ptr::Readable(reinterpret_cast<uintptr_t>(pr), 0x494)) {
                    const uint32_t voice = *reinterpret_cast<const uint32_t*>(pr + 0x1d0);
                    if (voice && !(*reinterpret_cast<const uint64_t*>(pr + 0x180) & 2)
                        && !engine::flag::Present(core::kNoBedFade, 120)) {
                        for (int i = 0; i < 64; ++i) {
                            if (g_kills[i].aux)
                                continue;
                            const float fade = core::FadeSeconds(cls, g.env);
                            VoiceCmd(voice, 6, fade);             // fade-out-and-stop
                            *reinterpret_cast<uint64_t*>(pr + 0x180) |= 2;
                            const uint64_t now = ::GetTickCount64();
                            g_kills[i].aux = aux;
                            g_kills[i].a2 = a2;
                            g_kills[i].killAt = core::KillAtMs(now, fade);
                            if (g_fadeLog.fetch_add(1, std::memory_order_relaxed) < 120)
                                TO1_LOG("[WEATHER] audio bed fade-out %.1f s %s voice %u storm %.2f\n",
                                        static_cast<double>(fade), nm ? nm : "?", voice,
                                        static_cast<double>(g.env));
                            return;
                        }
                    }
                }
            }
            g_stopHook.fastcall<void>(aux, a2);
        }

        // ext wxa_tick: due deferred kills and fade-ins of freshly spawned beds.
        void BedTick(uint64_t now) noexcept
        {
            for (int i = 0; i < 64; ++i)
                if (g_kills[i].aux && (!g_bedsLive.load(std::memory_order_relaxed)
                                       || now >= g_kills[i].killAt))
                    FlushKill(i);

            for (int i = 0; i < 64; ++i) {
                if (!g_fades[i].aux)
                    continue;
                uint8_t* pr = Proc(g_fades[i].aux);
                if (!pr) {
                    if (++g_fades[i].tries > 40 || !g_bedsLive.load(std::memory_order_relaxed))
                        g_fades[i].aux = nullptr;
                    continue;
                }
                const uint32_t voice = *reinterpret_cast<const uint32_t*>(pr + 0x1d0);
                const uint64_t flags = *reinterpret_cast<const uint64_t*>(pr + 0x180);
                int how = 0;
                if (!voice && !(flags & 1)
                    && engine::ptr::Writable(reinterpret_cast<uintptr_t>(pr), 0x494)) {
                    *reinterpret_cast<float*>(pr + 0x490) = g_fades[i].fade;
                    how = 1;                       // update will send the command
                } else if (voice && now - g_fades[i].t0 < 400) {
                    VoiceCmd(voice, 0xa, g_fades[i].fade);
                    how = 2;                       // just started: send it by hand
                }
                if (how && g_fadeLog.fetch_add(1, std::memory_order_relaxed) < 120) {
                    const int k = FindAux(g_fades[i].aux);
                    TO1_LOG("[WEATHER] audio bed fade-in %.1f s %s (%s) storm %.2f\n",
                            static_cast<double>(g_fades[i].fade),
                            k >= 0 ? g_auxNames[k].name : "?",
                            how == 1 ? "field +0x490" : "voice cmd 0xa",
                            static_cast<double>(g.env));
                }
                g_fades[i].aux = nullptr;
            }
        }

    } // namespace

    void Install() noexcept
    {
        if (g_installTried.exchange(true, std::memory_order_acq_rel))
            return;
        if (ExtOwns() || !engine::flag::Absent(core::kNoAudio, 120)
            || !PrologueOk(kRvaGate, kGatePrologue, sizeof kGatePrologue)
            || !PrologueOk(kRvaSpawn, kSpawnPrologue, sizeof kSpawnPrologue)
            || !PrologueOk(kRvaStop, kStopPrologue, sizeof kStopPrologue)) {
            g_installTried.store(false, std::memory_order_release);
            return;
        }
        bool ok = true;
        ok &= HookAt(g_gateHook, kRvaGate, reinterpret_cast<void*>(&HkGate));
        ok &= HookAt(g_spawnHook, kRvaSpawn, reinterpret_cast<void*>(&HkSpawn));
        ok &= HookAt(g_stopHook, kRvaStop, reinterpret_cast<void*>(&HkStop));
        g_hooked.store(ok ? 1 : 0, std::memory_order_release);
        TO1_LOG("[WEATHER] region bed hooks %s (gate 0x%llx, spawn 0x%llx, stop 0x%llx)\n",
                ok ? "installed" : "NOT installed",
                static_cast<unsigned long long>(kRvaGate),
                static_cast<unsigned long long>(kRvaSpawn),
                static_cast<unsigned long long>(kRvaStop));
    }

    bool AddOpening(const float box[6]) noexcept { return core::AddOpening(g, box); }
    void SetCameraInside(bool inside) noexcept { core::SetInside(g, inside); }
    void NoteCameraJump() noexcept { core::NoteCameraJump(g); }

    bool AddHoldSymbol(const char* sym) noexcept
    {
        if (!sym || !*sym || g_nHolds >= 32)
            return false;
        std::snprintf(g_holds[g_nHolds].name, sizeof g_holds[0].name, "%s", sym);
        ++g_nHolds;
        return true;
    }

    void OnWire(int senderSlot, const uint8_t* data, uint8_t size) noexcept
    {
        (void)senderSlot;
        if (ExtOwns())
            return;
        float v = 0.0f;
        if (!core::Decode(data, size, v))
            return;                       // short pod / unknown version: ignore
        const uint64_t now = ::GetTickCount64();
        const bool wasOn = g.hostTgt > 0.0f;
        core::Receive(g, now, v);
        if (wasOn != (v > 0.0f) && LogCap())
            TO1_LOG("[WEATHER] host storm %s (strength %.2f)\n",
                    v > 0.0f ? "ON" : "off", static_cast<double>(v));
    }

    void Tick(uint64_t now) noexcept
    {
        if (ExtOwns())
            return;

        const bool inMatch = engine::lobby::InMatch();
        const float dt = core::FrameDt(now, g.lastMs, g.haveMs);
        if (!inMatch || engine::flag::Present(core::kOff, 120)) {
            BedTick(now);                  // due fade-out kills before the bed goes dark
            g_bedsLive.store(false, std::memory_order_release);
            g_beds = core::BedState{};
            if (g.planned && LogCap())
                TO1_LOG("[WEATHER] match over / off - storms reset (%u played)\n",
                        static_cast<unsigned>(g.nstorm));
            if (inMatch && g.shifted != 0.0f)
                ApplyDistanceShift(0.0f);     // flag off mid-match: stock distances back
            core::Reset(g);
            g_dataMap = -2;                   // re-register generated data next tick
            return;
        }

        // Generated sp_lighting data is optional; when absent these seams stay
        // producer-fed / empty. It is fed inside a match (including force-file
        // storms on another map), so the doorway / wind-pin inputs are ready
        // before the ramp and camera state are evaluated below.
        FeedGenerated();
        UpdateCameraState(now);

        float tgt = 0.0f;
        float forced = 0.0f;
        if (Force(forced, now)) {
            tgt = forced;                     // every map, no host needed
        } else if (!WinterMap()) {
            return;
        } else if (net::session::IsHost()) {
            bool send = false;
            const uint32_t seed = static_cast<uint32_t>(now) * 2654435761u + 1u;
            tgt = core::HostTarget(g, now, seed, send);
            if (send)
                Send(tgt);
        } else {
            tgt = core::ClientTarget(g, now);
        }

        // Lazily install once the ext is known not to own the exe. Hooks persist
        // for the session; t2r-no-weather-audio.txt keeps them inert when present.
        Install();
        const bool audioOn = g_hooked.load(std::memory_order_acquire) == 1
            && engine::flag::Absent(core::kNoAudio, 120);
        g_bedsLive.store(audioOn, std::memory_order_release);

        const float prev = core::StepEnv(g, now, tgt);
        if (((prev <= 0.0f) != (g.env <= 0.0f)
             || (prev < 1.0f) != (g.env < 1.0f)) && LogCap())
            TO1_LOG("[WEATHER] storm strength %.2f -> %.2f (target %.2f)\n",
                    static_cast<double>(prev), static_cast<double>(g.env),
                    static_cast<double>(tgt));

        BedTick(now);
        if (audioOn)
            (void)core::UpdateBeds(g_beds, g.env);

        const float vis = core::Ease(g.env, engine::flag::Present(core::kLinear, 120));

        // The ext pins the direction every 2 s, even while calm, so the ramp
        // never blends the gust direction (only its amplitude).
        if (!engine::flag::Present(core::kDirPin, 120) && core::DirPinDue(g, now)) {
            core::DirPinDone(g, now);
            ApplyWindPin();
        }

        if (g.env <= core::kQuietEps) {
            if (g.shifted != 0.0f)
                ApplyDistanceShift(0.0f);
            g.door = 0.0f;
            g.camJump = false;
            return;                           // no call -> every layer clears at once
        }

        RefreshMask(now);
        const bool fullIn = engine::flag::Present(core::kIndoor, 120);
        const bool gate = !fullIn && engine::flag::Present(core::kGate, 120);

        // ext's doorway distance: while inside, move the camera-relative fog
        // distances out by the distance to the nearest opened doorway, slewed at
        // 12 m/s. With no openings registered the target is 0 (open-air case).
        float targetD = 0.0f;
        if (!fullIn && !gate && g.camInside) {
            float pos[3] = {}, fwd[3] = {};
            if (engine::render_camera::Get(pos, fwd))
                targetD = core::DoorDistance(g, pos);
        }
        core::StepDoor(g, targetD, dt);
        ApplyDistanceShift(g.door);
        if (g.door > 0.5f && g_shiftN < 8 && LogCap()) {
            ++g_shiftN;
            TO1_LOG("[WEATHER] indoors - storm fog distances moved out %.1f m (nearest doorway)\n",
                    static_cast<double>(g.door));
        }

        // The gate flag uses the old camera-global scale. The ext's indoor weight
        // is a continuous interior blend; this tree has a binary inside test.
        const float indoorWeight = gate && g.camInside ? 1.0f : 0.0f;
        for (int i = 0; i < 3; ++i) {
            if (!core::LayerOn(g_mask, i))
                continue;
            ApplyLayer(i, core::LayerStrength(i, vis, indoorWeight, gate));
        }
    }

    void Reset() noexcept
    {
        core::Reset(g);
        g_beds = core::BedState{};
        g_bedsLive.store(false, std::memory_order_release);
        g_mask = core::kDefaultMask;
        g_maskAt = 0;
        g_forceAt = 0;
        g_force = 0.0f;
        g_haveForce = false;
        g_logN = 0;
        g_pinN = 0;
        g_shiftN = 0;
        g_probeN = 0;
        g_auxNameI = 0;
        g_fadeLog.store(0, std::memory_order_relaxed);
        for (auto& c : g_classCache) c = NameCache{};
        for (auto& a : g_auxNames) a = AuxName{};
        for (auto& k : g_kills) k = PendingKill{};
        for (auto& f : g_fades) f = PendingIn{};
        for (auto& h : g_gateHit) h.store(0, std::memory_order_relaxed);
        // Hooks, producer hold symbols and flag caches persist; generated data
        // and map-specific openings are re-fed by the next Tick.
        g_dataMap = -2;
        g_nGenHolds = 0;
        g_nVols = 0;
        g_camAt = 0;
        g_haveCam = false;
        core::ClearOpenings(g);
    }

    int BedMask() noexcept
    {
        int mask = 0;
        for (int i = 0; i < 2; ++i)
            if (g_beds.on[i])
                mask |= 1 << i;
        return mask;
    }

} // namespace net::match::weather
