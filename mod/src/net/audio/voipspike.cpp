#include "voipspike.hpp"

#include "voipspike-core.hpp"

#include "engine/exe_side.hpp"
#include "engine/object.hpp"
#include "engine/pcm.hpp"
#include "engine/ptr.hpp"
#include "engine/script.hpp"
#include "loader/boot.hpp"
#include "log.hpp"
#include "net/match/match.hpp"
#include "net/match/net-player.hpp"
#include "sid/sid.hpp"

#include <safetyhook.hpp>
#include <windows.h>

#include <atomic>
#include <cmath>
#include <cstdio>
#include <cstring>

namespace net::audio::voipspike {
namespace {

    namespace core = net::audio::voipspike::core;

    // ---- engine data seams (read / write one engine global each; not t2r-ext-abi code patching) -
    // ext read these straight off the module base (exe + RVA). We do the same via GetModuleHandle,
    // which is the mod's established pattern (see net-patches.cpp g_base, expbow2013.cpp, etc.).
    inline uint8_t* ExeBase()
    {
        return reinterpret_cast<uint8_t*>(::GetModuleHandleW(nullptr));
    }

    // ext: *(void **)(exe + 0x9625ba0) = the external-tone grain callback slot the engine calls.
    inline void** CallbackSlot()
    {
        return reinterpret_cast<void**>(ExeBase() + 0x9625ba0);
    }

    // ext: settings object via a function pointer stored at exe + 0x1270a80, called (0xb, 0);
    // group user-scale float at o + 0x1d8f8 + 4 * g (groups 0..0x40; 64 = general volume).
    inline float* GroupUserScale(int g)
    {
        if (g < 0 || g > 0x40)
            return nullptr;
        uint8_t* exe = ExeBase();
        using FnSettings = uint8_t * (__cdecl *)(unsigned, unsigned);
        uint8_t* o = reinterpret_cast<FnSettings>(*reinterpret_cast<uintptr_t*>(exe + 0x1270a80))(0xb, 0);
        if (!o || !engine::ptr::Readable(reinterpret_cast<uintptr_t>(o), 0x1d9fc) || !o[0x80])
            return nullptr;
        return reinterpret_cast<float*>(o + 0x1d8f8 + 4 * g);
    }

    // ---- ext globals mirrored ------------------------------------------------

    int16_t g_vsp_pcm[core::VSP_N]{};
    std::atomic<LONG> g_vsp_pos{-1};
    std::atomic<LONG> g_vsp_calls[4]{};
    std::atomic<LONG> g_vsp_logged{0};
    char g_vsp_name[96] = "sfx-switchblade-unholster-grab";  // core::VSP_DEFAULT_NAME
    uint32_t g_vsp_flags = 0;
    uint64_t g_vsp_sid = 0;
    uint64_t g_vsp_ctl_sid = 0;
    uint8_t g_vsp_info[0x100]{};
    uint8_t* g_vsp_info_src = nullptr;
    float g_vsp_info_r0 = -1.0f, g_vsp_info_h0 = -1.0f;
    int g_vsp_oldgrp = -1;
    int g_vsp_grp_want = 0;

    // spawn-hook trampoline (original exe+0x1ddbc10) installed via safetyhook::create_inline
    SafetyHookInline g_spawnHook;
    bool g_spawnHookInstalled = false;

    // cull-tap ring (filled by clipfx's sfx_cull_log via CullTap, drained / recorded here)
    core::CullRing g_cevRing;
    std::atomic<const uint8_t*> g_tapSi{nullptr};
    std::atomic<uint32_t> g_tapCode{0};
    std::atomic<float> g_tapV{0.0f}, g_tapL{0.0f};

    // tick state
    bool g_on = false;
    bool g_have_name = false;
    int g_stage = 1;
    int g_cycle = 0;
    bool g_is_peer = false;
    uint64_t g_ent = 0;
    int g_mute_grp = -1;
    float g_gv_old = -1.0f;
    float g_vol = 1.0f;
    uint64_t g_t0 = 0;
    uint64_t g_next_chk = 0;

    // ---- spawn hook wrapper (ext vsp_spawnok) ---------------------------------
    //
    // Wraps exe+0x1ddbc10 (the SfxSpawnInfo pre-spawn / IsSfxParamsCulled check). For our burst /
    // control sid it raises the sfx-info range (si+0x190 -> +0x4c range, +0x50 height) to
    // VSP_RANGE, records the pre-raise range/height, calls the original, then logs the cull event.
    // Replaces the ext's alloc_near trampoline + inline 0xE9 patch with a safetyhook inline hook.
    char VspSpawnok(uint8_t* si)
    {
        uint64_t sid = 0;
        if (si && !IsBadReadPtr(si + 0x178, 8))
            std::memcpy(&sid, si + 0x178, sizeof sid);

        const bool ours = sid && sid == g_vsp_sid;
        const bool ctl = sid && sid == g_vsp_ctl_sid;
        float r0 = -1.0f, h0 = -1.0f;

        if (ours && !IsBadReadPtr(si + 0x190, 8)) {
            uint8_t* inf = *reinterpret_cast<uint8_t**>(si + 0x190);
            if (inf && inf != g_vsp_info && !IsBadReadPtr(inf, sizeof g_vsp_info)) {
                if (inf != g_vsp_info_src) {
                    std::memcpy(g_vsp_info, inf, sizeof g_vsp_info);
                    g_vsp_info_r0 = *reinterpret_cast<float*>(inf + 0x4c);
                    g_vsp_info_h0 = *reinterpret_cast<float*>(inf + 0x50);
                    float* r = reinterpret_cast<float*>(g_vsp_info + 0x4c);
                    float* h = reinterpret_cast<float*>(g_vsp_info + 0x50);
                    if (*r < core::VSP_RANGE) *r = core::VSP_RANGE;
                    if (*h > 0.0f && *h < core::VSP_RANGE) *h = core::VSP_RANGE;
                    MemoryBarrier();
                    g_vsp_info_src = inf;
                }
                *reinterpret_cast<uint8_t**>(si + 0x190) = g_vsp_info;
            }
            r0 = g_vsp_info_r0;
            h0 = g_vsp_info_h0;
        }
        else if (ctl && !IsBadReadPtr(si + 0x190, 8)) {
            uint8_t* inf = *reinterpret_cast<uint8_t**>(si + 0x190);
            if (inf && !IsBadReadPtr(inf + 0x4c, 8)) {
                r0 = *reinterpret_cast<float*>(inf + 0x4c);
                h0 = *reinterpret_cast<float*>(inf + 0x50);
            }
        }

        const char ok = g_spawnHook.fastcall<char>(si);

        // record the cull event if this spawn info matches the cull logger's params
        const bool hit = g_tapSi.load(std::memory_order_acquire) == (si + 0xf8);
        if (hit && (ours || ctl)) {
            g_cevRing.Record(ok != 0, r0, h0);
            TO1_LOG("voip spike: spawn check %s -> %s (sfx-info range %.1f m, height %.1f m%s)\n",
                ours ? "burst (ours)" : "control (stock)",
                ok ? "SPAWN" : "REFUSED", r0, h0,
                ours ? ", ours raised to 150" : ", engine's own");
            if (!ok && g_tapCode.load(std::memory_order_acquire)) {
                TO1_LOG("voip spike:   cull code %u: %.2f / %.2f\n",
                    g_tapCode.load(std::memory_order_acquire),
                    g_tapV.load(std::memory_order_acquire),
                    g_tapL.load(std::memory_order_acquire));
            }
        }
        if (hit)
            g_tapSi.store(nullptr, std::memory_order_release);
        return ok;
    }

    void InstallSpawnHook()
    {
        if (g_spawnHookInstalled) return;
        uint8_t* exe = ExeBase();
        uint8_t* f = exe + 0x1ddbc10;
        static const uint8_t pro[12] = {0x40, 0x56, 0x57, 0x41, 0x57, 0x48, 0x81, 0xec,
                                        0xf0, 0x00, 0x00, 0x00};  // push rsi; push rdi; push r15; sub rsp,0xf0
        if (std::memcmp(f, pro, sizeof pro)) {
            TO1_LOG("voip spike: spawn check exe+0x1ddbc10 differs - range raise not installed\n");
            return;
        }
        try {
            g_spawnHook = safetyhook::create_inline(f, reinterpret_cast<void*>(&VspSpawnok));
        }
        catch (...) {
            TO1_LOG("voip spike: spawn hook threw - range raise not installed\n");
            return;
        }
        if (!g_spawnHook) {
            TO1_LOG("voip spike: spawn hook failed - range raise not installed\n");
            return;
        }
        g_spawnHookInstalled = true;
        TO1_LOG("voip spike: spawn check exe+0x1ddbc10 wrapped (safetyhook inline) - burst gets "
                "sfx-info range %.0f m\n", core::VSP_RANGE);
    }

} // namespace

    bool Enabled()
    {
        return g_on && net::match::Get().InLiveMatch();
    }

    void CullTap(uint32_t code, const uint8_t* pp, float v, float l)
    {
        if (!pp) return;
        g_tapSi.store(pp, std::memory_order_release);
        g_tapCode.store(code, std::memory_order_release);
        g_tapV.store(v, std::memory_order_release);
        g_tapL.store(l, std::memory_order_release);
    }

    int PatchGrainType(const char* name, int patch)
    {
        uint8_t* exe = ExeBase();
        using FnHash = uint32_t (*)(uint8_t*, const char*, uint64_t);
        using FnSfx = uint8_t* (*)(uint8_t*, uint32_t);
        uint64_t hs = reinterpret_cast<FnHash>(*reinterpret_cast<uintptr_t*>(exe + 0x2674fd0))
            (nullptr, name, 0xCBF29CE484222325ULL);
        int found = 0, nb = 0;
        for (int li = 0; li < 2; li++) {
            uint8_t* bank = *reinterpret_cast<uint8_t**>(exe + (li ? 0x9626dc8 : 0x9626de0));
            for (int guard = 0; bank && guard < 2000; guard++, nb++) {
                if (IsBadReadPtr(bank, 0x1f0)) break;
                uint8_t* next = *reinterpret_cast<uint8_t**>(bank + 0x1e8);
                if (*(uint32_t*)bank == 0x6b6c4253 && *(uint16_t*)(bank + 0x1d8)) {
                    uint32_t i = reinterpret_cast<FnHash>(*reinterpret_cast<uintptr_t*>(exe + 0x2645cb0))
                        (bank, name, hs);
                    if (i < 0x80000000u) {
                        uint8_t* sfx = reinterpret_cast<FnSfx>(
                            *reinterpret_cast<uintptr_t*>(exe + 0x2654870))(bank, i);
                        if (sfx && !IsBadReadPtr(sfx, 0x28) && *(int16_t*)(sfx + 0x12) == 1) {
                            uint32_t fl = *(uint32_t*)(sfx + 4);
                            g_vsp_flags = fl;
                            uint64_t tb = *reinterpret_cast<uint64_t*>(
                                bank + (fl & 0x40 ? 0x168 : (fl >> 9) & 1 ? 0x178 : 0x148));
                            uint8_t* g = bank + tb + *reinterpret_cast<uint64_t*>(sfx + 0x20);
                            if (!IsBadWritePtr(g, 16)) {
                                uint8_t ty = g[3] & 0x7f, was = g[3];
                                if (patch && ty == 1)
                                    g[3] = (uint8_t)((g[3] & 0x80) | 0x38);
                                if (!patch && ty == 0x38)
                                    g[3] = (uint8_t)((g[3] & 0x80) | 1);
                                if (!IsBadWritePtr(sfx + 0xf, 1)) {
                                    if (patch && g_vsp_oldgrp < 0)
                                        g_vsp_oldgrp = sfx[0xf];
                                    if (patch && sfx[0xf] != g_vsp_grp_want) {
                                        sfx[0xf] = (uint8_t)g_vsp_grp_want;
                                        TO1_LOG("voip spike: %s record group %d -> %d (own %d)\n",
                                            name, sfx[0xf], g_vsp_grp_want, g_vsp_oldgrp);
                                    }
                                    if (!patch && g_vsp_oldgrp >= 0)
                                        sfx[0xf] = (uint8_t)g_vsp_oldgrp;
                                }
                                found++;
                                if (was != g[3]) {
                                    TO1_LOG("voip spike: %s in bank %p (list %d) idx %u group %u "
                                            "grain %p type %u -> %u\n",
                                        name, (void*)bank, li, i, sfx[0xf], (void*)g, ty,
                                        g[3] & 0x7f);
                                }
                            }
                        }
                    }
                }
                bank = next;
            }
        }
        static int lastf = -1;
        if (found != lastf) {
            lastf = found;
            TO1_LOG("voip spike: %s: %d loaded copies (%d banks scanned)\n", name, found, nb);
        }
        return found;
    }

    // external-tone grain callback (ext vsp_cb): the engine asks for 20 ms buffers; fill from
    // the native burst PCM.
    int VspCb(uint64_t h, uint64_t user, core::VspDesc* d, uint32_t id0, uint32_t id1,
              uint8_t buf, int mode)
    {
        if (mode >= 0 && mode < 4)
            g_vsp_calls[mode].fetch_add(1, std::memory_order_relaxed);
        int r = 0, n = 0;
        LONG p = g_vsp_pos.load(std::memory_order_relaxed);
        if (mode == 1 && d) {
            if (p < 0 || p >= core::VSP_N)
                r = 2;
            else {
                n = (core::VSP_N - p) < core::VSP_CHUNK ? (core::VSP_N - p) : core::VSP_CHUNK;
                std::memset(d, 0, sizeof *d);
                d->ptr = g_vsp_pcm + p;
                d->size = static_cast<uint32_t>(n) * 2;
                d->last = (p + n >= core::VSP_N) ? 1 : 0;
                d->fmt = 0;
                d->rate = static_cast<float>(core::VSP_RATE);
                g_vsp_pos.store((p + n >= core::VSP_N) ? -1 : p + n,
                                std::memory_order_relaxed);
            }
        }
        if (g_vsp_logged.fetch_add(1, std::memory_order_relaxed) <= 3000)
            TO1_LOG("voip spike: cb mode %d handle %llx user %llx id %08x/%08x buf %d pos %ld -> %d "
                    "(%d samples%s)\n",
                    mode, (unsigned long long)h, (unsigned long long)user, id0, id1, buf, p, r, n,
                    (n && p + n >= core::VSP_N) ? ", last" : "");
        return r;
    }

    // peer probe: head-to-head distance own head vs peer head (ext vsp_peer_probe / vsp_head)
    void PeerProbe(uint64_t peer, const char* what)
    {
        float a[3] = {0, 0, 0}, b[3] = {0, 0, 0};
        bool ha = engine::object::JointLocator(SID("player"), "headb", a, nullptr);
        bool hb = peer && engine::object::JointLocator(
            reinterpret_cast<StringId64>(peer), "headb", b, nullptr);
        float d = ha && hb
            ? std::sqrt((a[0]-b[0])*(a[0]-b[0]) + (a[1]-b[1])*(a[1]-b[1]) + (a[2]-b[2])*(a[2]-b[2]))
            : -1.0f;
        TO1_LOG("voip spike: peer probe (%s) handle %llx -> process %p, head-to-head %.1f m "
                "(own %s, peer %s at %.1f %.1f %.1f)\n",
                what, (unsigned long long)peer, reinterpret_cast<void*>(peer), d,
                ha ? "ok" : "NONE", hb ? "ok" : "NONE",
                hb ? b[0] : 0.0f, hb ? b[1] : 0.0f, hb ? b[2] : 0.0f);
    }

    // play-sound-at-joint on a body at the named joint (spined retry if refused)
    uint64_t PlayAtJoint(uint64_t sid, uint64_t ent, const char* joint)
    {
        uint64_t a[5] = {sid, ent, core::Fnv64Rt(joint), 0, 0};
        return DC::Call<"play-sound-at-joint">(a[0], a[1], a[2], a[3], a[4]);
    }

    void Tick(uint64_t now)
    {
        // sidecar re-read every 2 s (ext: now >= next_chk)
        if (!g_have_name || now >= g_next_chk) {
            g_next_chk = now + 2000;
            if (std::FILE* f = engine::exe_side::Open("t2r-voip-spike.txt", "r")) {
                char ln[200] = "";
                if (!g_have_name && std::fgets(ln, sizeof ln, f)) {
                    ln[std::strcspn(ln, "\r\n ")] = 0;
                    if (ln[0]) std::snprintf(g_vsp_name, sizeof g_vsp_name, "%s", ln);
                    TO1_LOG("voip spike: on - sound %s, fallback %s (marker vsp-1123g)\n",
                            g_vsp_name, core::VSP_FALLBACK);
                }
                g_have_name = true;
                std::fclose(f);
                g_on = true;
            }
            else {
                g_on = false;
            }
        }
        if (g_on && !net::match::Get().InLiveMatch())
            g_on = false; // leave the match: turn off

        if (!g_on)
            return;

        if (!g_vsp_sid) {
            g_vsp_sid = core::Fnv64Rt(g_vsp_name);
            g_vsp_ctl_sid = core::Fnv64Rt("sfx-switchblade-hit-face-skin");
            InstallSpawnHook();
        }
        // drain any cull events logged by clipfx
        g_cevRing.Drain();

        // install the external waveform callback at exe+0x9625ba0
        void** slot = CallbackSlot();
        if (!*slot) {
            core::GenBurst(g_vsp_pcm);
            *slot = reinterpret_cast<void*>(&VspCb);
            TO1_LOG("voip spike: external waveform callback installed at exe+0x9625ba0\n");
        }
        else if (*slot != reinterpret_cast<void*>(&VspCb)) {
            static int warned = 0;
            if (!warned)
                TO1_LOG("voip spike: exe+0x9625ba0 already holds %p - not ours, stop\n", *slot);
            return;
        }

        const char* tgt = g_is_peer ? "peer" : "own";

        if (g_t0 && now - g_t0 < core::VSP_CYCLE_MS) {
            if (g_stage == 1 && now - g_t0 >= core::VSP_BURST_MS) {
                // stage 2: native burst (patched grain, PCM from callback)
                g_stage = 2;
                const char* nm = g_vsp_name;
                if (!PatchGrainType(nm, 1)) {
                    nm = core::VSP_FALLBACK;
                    if (!PatchGrainType(nm, 1))
                        TO1_LOG("voip spike: neither %s nor %s patchable - no burst\n",
                                g_vsp_name, core::VSP_FALLBACK);
                }
                {
                    LARGE_INTEGER q, f;
                    QueryPerformanceCounter(&q);
                    QueryPerformanceFrequency(&f);
                    TO1_LOG("voip spike: qpc %lld (freq %lld) native burst %d %s vol %.2f\n",
                            (long long)q.QuadPart, (long long)f.QuadPart, g_cycle, tgt, g_vol);
                }
                g_vsp_pos.store(0, std::memory_order_relaxed);
                uint64_t r = PlayAtJoint(core::Fnv64Rt(nm), g_ent, "headb");
                TO1_LOG("voip spike: native burst %s on %s %llx/headb -> %llx (flags %x)\n",
                        nm, tgt, (unsigned long long)g_ent, (unsigned long long)r, g_vsp_flags);
                if (!r || r == ~0ULL) {
                    uint64_t b[5] = {core::Fnv64Rt(nm), g_ent, core::Fnv64Rt("spined"), 0, 0};
                    r = DC::Call<"play-sound-at-joint">(b[0], b[1], b[2], b[3], b[4]);
                    TO1_LOG("voip spike: native burst retry %s on %s %llx/spined -> %llx\n",
                            nm, tgt, (unsigned long long)g_ent, (unsigned long long)r);
                }
                if ((!r || r == ~0ULL) && g_is_peer)
                    PeerProbe(g_ent, "burst refused");
            }
            else if (g_stage == 2 && now - g_t0 >= core::VSP_WAVEOUT_MS) {
                // stage 3: waveOut copy
                g_stage = 3;
                if (g_gv_old >= 0.0f && g_mute_grp >= 0) {
                    if (float* u = GroupUserScale(g_mute_grp)) {
                        *u = g_gv_old;
                        TO1_LOG("voip spike: group %d user scale restored %.3f\n",
                                g_mute_grp, g_gv_old);
                    }
                    g_gv_old = -1.0f;
                    g_mute_grp = -1;
                }
                {
                    LARGE_INTEGER q, f;
                    QueryPerformanceCounter(&q);
                    QueryPerformanceFrequency(&f);
                    TO1_LOG("voip spike: qpc %lld (freq %lld) waveOut copy %d %s vol 1.00\n",
                            (long long)q.QuadPart, (long long)f.QuadPart, g_cycle, tgt);
                }
                int ok = g_is_peer
                    ? static_cast<int>(engine::pcm::PlayAt(g_vsp_pcm, core::VSP_N, 1.0f,
                                                           core::VSP_RATE,
                                                           reinterpret_cast<StringId64>(g_ent)).slot)
                    : static_cast<int>(engine::pcm::PlayRaw(g_vsp_pcm, core::VSP_N, 1.0f,
                                                            core::VSP_RATE).slot);
                TO1_LOG("voip spike: waveOut copy on %s %llx -> %d (native cb: start %ld give %ld "
                        "release %ld done %ld)\n",
                        tgt, (unsigned long long)g_ent, ok,
                        g_vsp_calls[0].load(), g_vsp_calls[1].load(),
                        g_vsp_calls[2].load(), g_vsp_calls[3].load());
            }
            return;
        }

        // ---- new cycle ---------------------------------------------------------
        if (g_gv_old >= 0.0f && g_mute_grp >= 0) {
            if (float* u = GroupUserScale(g_mute_grp)) {
                *u = g_gv_old;
                TO1_LOG("voip spike: group %d user scale restored %.3f\n", g_mute_grp, g_gv_old);
            }
            g_gv_old = -1.0f;
            g_mute_grp = -1;
        }

        g_t0 = now;
        g_stage = 1;
        g_cycle++;

        uint64_t peer = 0;
        for (int s = 0; s < kMaxNetPlayers && !peer; s++) {
            NetPlayer& p = NetPlayers::BySlot(s);
            if (p.Exists())
                peer = p.npcSid;
        }
        g_is_peer = peer && ((g_cycle & 1) != 0);
        g_ent = g_is_peer ? peer : SID("player");
        tgt = g_is_peer ? "peer" : "own";

        // vsp-1123f own-body schedule (6 phases): record group 0 / 2, then muted slider groups
        if (g_is_peer) {
            g_vsp_grp_want = 0;
            g_mute_grp = -1;
        }
        else {
            static const int GW[6] = {0, core::VSP_GROUP, 0, core::VSP_GROUP, 0, core::VSP_GROUP};
            static const int MG[6] = {-1, -1, 0, core::VSP_GROUP, core::VSP_GROUP, 0};
            int ph = (g_cycle / 2) % 6;
            g_vsp_grp_want = GW[ph];
            g_mute_grp = MG[ph];
        }
        g_vol = g_mute_grp >= 0 ? 0.0f : 1.0f;

        if (g_mute_grp >= 0) {
            if (float* u = GroupUserScale(g_mute_grp)) {
                g_gv_old = *u;
                *u = 0.0f;
                TO1_LOG("voip spike: group %d user scale %.3f -> 0 for 6 s\n",
                        g_mute_grp, g_gv_old);
            }
            else {
                TO1_LOG("voip spike: group %d user scale not reachable - no mute this cycle\n",
                        g_mute_grp);
                g_mute_grp = -1;
            }
        }

        if (g_is_peer)
            PeerProbe(g_ent, "cycle start");

        {
            LARGE_INTEGER q, f;
            QueryPerformanceCounter(&q);
            QueryPerformanceFrequency(&f);
            TO1_LOG("voip spike: qpc %lld (freq %lld) control %d %s vol %.2f\n",
                    (long long)q.QuadPart, (long long)f.QuadPart, g_cycle, tgt, g_vol);
        }
        uint64_t a[5] = {core::Fnv64Rt("sfx-switchblade-hit-face-skin"), g_ent,
                         core::Fnv64Rt("spined"), 0, 0};
        uint64_t r = DC::Call<"play-sound-at-joint">(a[0], a[1], a[2], a[3], a[4]);
        TO1_LOG("voip spike: control sfx-switchblade-hit-face-skin on %s %llx -> %llx "
                "(peer handle %llx)\n",
                tgt, (unsigned long long)g_ent, (unsigned long long)r,
                (unsigned long long)peer);
    }

    void Reset()
    {
        g_on = false;
        g_have_name = false;
        g_stage = 1;
        g_cycle = 0;
        g_is_peer = false;
        g_ent = 0;
        g_mute_grp = -1;
        g_vsp_grp_want = 0;
        g_gv_old = -1.0f;
        g_vol = 1.0f;
        g_t0 = 0;
        g_next_chk = 0;
        g_vsp_pos.store(-1, std::memory_order_relaxed);
        for (int i = 0; i < 4; ++i) g_vsp_calls[i].store(0, std::memory_order_relaxed);
        g_vsp_logged.store(0, std::memory_order_relaxed);
        g_vsp_info_src = nullptr;
        g_vsp_oldgrp = -1;
        g_tapSi.store(nullptr, std::memory_order_release);
    }

} // namespace net::audio::voipspike
