// voipspike.c (included by t2r-ext.c, dev builds only) - VOIP stage 2 spike: can runtime PCM play through the GAME's audio
// engine, positional on a body joint, with the engine's reverb / occlusion / ducking / volume groups? Not the VOIP feature.
//
// Static decode (exe 1.6.10721, re/voip-spike-1123.md):
//   - Scream (snd_*) has EXTERNAL_TONE grains (grain type 0x38): the grain's PCM comes from a game callback, 16-bit mono / stereo.
//     The callback pointer is the sound init param +0x38, stored at exe+0x9625ba0 by snd init (exe+0x263dfa0). TLOU2's init
//     (exe+0x1a93d20) never sets it (0 from the defaults exe+0x2637f20), and no shipped bank has a 0x38 grain.
//   - cb(u64 handle, u64 user, desc *d, u32 id0, u32 id1, u8 buf, int mode): mode 0 = start check (d = id list), 1 = give buffer
//     `buf` (0..2) in *d (0 = ok, 1 = not ready, 2 = end), 2 = buffer released, 3 = voice done. Buffers are queued with
//     snd_SynthQueueVoiceBuffer (exe+0x26189b0) from the external tick exe+0x2657820; the voice is started by the same
//     snd_StartVoice (exe+0x2661300) as a normal tone grain, so pan / distance / group volume / aux (reverb) sends are the sound's.
//   - A type-1 tone grain and a 0x38 grain read the same tone record; +0xa0 (the tone's sample rate float, nonzero) is the id.
// Test: t2r-voip-spike.txt next to the exe (line 1 = sound name, default below). In a match, a 12 s cycle (see vsp_tick): a stock
// control event, the patched sound through play-sound-at-joint (PCM from vsp_cb, the native route), then the same PCM through the
// ext's waveOut mixer (pcm_play_at, the old route), alternating remote puppet / own body, every other pair at 25 % group volume.
// The file removed: the grain bytes and the group volume are restored.
#ifndef T2R_RELEASE
typedef struct { const int16_t *ptr; uint32_t size, f0c, f10, f14; uint64_t loop; uint32_t last, fmt; float rate; uint32_t f2c; uint64_t f30; } vsp_desc;
#define VSP_RATE 48000
#define VSP_N (VSP_RATE * 2)          // 2 s burst
#define VSP_CHUNK 960                 // 20 ms per buffer (3 queued = 60 ms)
static int16_t g_vsp_pcm[VSP_N];
static volatile LONG g_vsp_pos = -1;  // next sample of the native burst, -1 = no burst
static volatile LONG g_vsp_calls[4], g_vsp_logged;
static char g_vsp_name[96] = "sfx-switchblade-unholster-grab";   // single tone, in wpn-melee-switchblade (the bank whose hit events play on puppets)
#define VSP_FALLBACK "sfx-weapon-pistol-colt-1911-clip-eject"           // run 2 sound (played on the own body only; sound flags 0x108)
static uint32_t g_vsp_flags;                                         // flags (+4) of the last patched copy
#define VSP_GROUP 2                // record +0xf in the "group 2" cycles (run 5: ~4x quieter than its own group 0)
static int g_vsp_oldgrp = -1;      // the record's own group byte (restored with the grain)
static int g_vsp_grp_want = 0;     // vsp-1123f: the record group byte for this cycle's burst (0 = the sound's own, 2 = run 5's)
static double vsp_ms(void) { static LARGE_INTEGER f; LARGE_INTEGER q; if (!f.QuadPart) QueryPerformanceFrequency(&f); QueryPerformanceCounter(&q); return (double)q.QuadPart * 1000.0 / (double)f.QuadPart; }
// one log line per callback (= per buffer the engine asks for), capped at 3000 a session so a stuck voice cannot flood the log
static int vsp_cb(uint64_t h, uint64_t user, vsp_desc *d, uint32_t id0, uint32_t id1, uint8_t buf, int mode) {
    if (mode >= 0 && mode < 4) InterlockedIncrement(&g_vsp_calls[mode]);
    int r = 0, n = 0; LONG p = g_vsp_pos;
    if (mode == 1 && d) {
        if (p < 0 || p >= VSP_N) r = 2;
        else {
            n = VSP_N - p < VSP_CHUNK ? VSP_N - p : VSP_CHUNK;
            memset(d, 0, sizeof *d);
            d->ptr = g_vsp_pcm + p; d->size = (uint32_t)n * 2; d->last = p + n >= VSP_N; d->fmt = 0; d->rate = (float)VSP_RATE;
            InterlockedExchange(&g_vsp_pos, p + n >= VSP_N ? -1 : p + n);
        }
    }
    if (InterlockedIncrement(&g_vsp_logged) <= 3000)
        xlog("voip spike: cb t %.1f ms mode %d handle %llx user %llx id %08x/%08x buf %d pos %ld -> %d (%d samples%s) thread %lu", vsp_ms(), mode,
             (unsigned long long)h, (unsigned long long)user, id0, id1, buf, p, r, n, n && p + n >= VSP_N ? ", last" : "", GetCurrentThreadId());
    return r;
}
// every loaded copy of the sound (a bank can be loaded more than once, e.g. per weapon owner; the find call only returns the first):
// walk both loaded-bank lists (exe+0x9626de0 / +0x9626dc8, next at +0x1e8, 'SBlk' magic, sound count +0x1d8) and look the name up in
// each with the bank's own hash lookup (exe+0x2645cb0). mode 1 = patch type 1 -> 0x38, 0 = restore 0x38 -> 1. Returns copies found.
static int vsp_patch_all(const char *name, int patch) {
    uint8_t *exe = (uint8_t *)GetModuleHandleW(NULL);
    typedef uint32_t (*fn_look)(uint8_t *, const char *, uint64_t);
    typedef uint8_t *(*fn_sfx)(uint8_t *, uint32_t);
    typedef uint64_t (*fn_hash)(const char *, uint64_t);
    if (*(void **)(exe + 0x9626df8)) { static int w; if (!w++) xlog("voip spike: custom sound hash hook set (exe+0x9626df8) - lookup by fnv may miss"); }
    uint64_t hs = ((fn_hash)(exe + 0x2674fd0))(name, 0xcbf29ce484222325ULL);
    int found = 0, nb = 0;
    for (int li = 0; li < 2; li++) {
        uint8_t *bank = *(uint8_t **)(exe + (li ? 0x9626dc8 : 0x9626de0));
        for (int guard = 0; bank && guard < 2000; guard++, nb++) {
            if (IsBadReadPtr(bank, 0x1f0)) break;
            uint8_t *next = *(uint8_t **)(bank + 0x1e8);
            if (*(uint32_t *)bank == 0x6b6c4253 && *(uint16_t *)(bank + 0x1d8)) {
                uint32_t i = ((fn_look)(exe + 0x2645cb0))(bank, name, hs);
                if (i < 0x80000000u) {
                    uint8_t *sfx = ((fn_sfx)(exe + 0x2654870))(bank, i);
                    if (sfx && !IsBadReadPtr(sfx, 0x28) && *(int16_t *)(sfx + 0x12) == 1) {
                        uint32_t fl = *(uint32_t *)(sfx + 4); g_vsp_flags = fl;
                        uint64_t tb = *(uint64_t *)(bank + (fl & 0x40 ? 0x168 : (fl >> 9) & 1 ? 0x178 : 0x148));
                        uint8_t *g = bank + tb + *(uint64_t *)(sfx + 0x20);
                        if (!IsBadWritePtr(g, 16)) {
                            uint8_t ty = g[3] & 0x7f, was = g[3];
                            if (patch && ty == 1) g[3] = (uint8_t)((g[3] & 0x80) | 0x38);
                            if (!patch && ty == 0x38) g[3] = (uint8_t)((g[3] & 0x80) | 1);
                            if (!IsBadWritePtr(sfx + 0xf, 1)) {
                                if (patch && g_vsp_oldgrp < 0) g_vsp_oldgrp = sfx[0xf];
                                if (patch && sfx[0xf] != g_vsp_grp_want) { xlog("voip spike: %s record group %d -> %d (own %d)", name, sfx[0xf], g_vsp_grp_want, g_vsp_oldgrp); sfx[0xf] = (uint8_t)g_vsp_grp_want; }
                                if (!patch && g_vsp_oldgrp >= 0) sfx[0xf] = (uint8_t)g_vsp_oldgrp;
                            }
                            found++;
                            if (was != g[3]) xlog("voip spike: %s in bank %p (list %d) idx %u group %u grain %p type %u -> %u", name, (void *)bank, li, i, sfx[0xf], (void *)g, ty, g[3] & 0x7f);
                        }
                    }
                }
            }
            bank = next;
        }
    }
    static int lastf = -1; if (found != lastf) { lastf = found; xlog("voip spike: %s: %d loaded copies (%d banks scanned)", name, found, nb); }
    return found;
}
// The cycle (12 s, gate file on, in a match). Targets alternate: odd cycles the first remote puppet (net record +0x60, the handle
// knife_hit_native plays sfx-switchblade-hit-* on), even cycles the own body. vsp-1123f: peer cycles = record group 0, no mute, our
// burst's spawn check sees a 150 m range (vsp_spawnok); own cycles = 6 phases (record group 0 / 2, then slider groups 8 / 16 / 64
// muted, set BEFORE the control, restored at the next cycle).
// Peer probe (decode, re/voip-spike-1123.md): play-sound-at-joint (exe+0x1eed490) returns 0 when its body arg does not resolve
// (exe+0x1b0a970(handle) = NULL) or when the sound process spawn under that body is refused (exe+0x1eee910 -> NULL). Each peer
// call logs the resolved process and the head-to-head distance; a refused burst is retried with play-sound-at-position
// (sid, &xyz, 0, 0) at the peer's head (no parent body: a fixed point, the fallback route).
//   t=0    control: sfx-switchblade-hit-face-skin (stock, unpatched) on the target at spined - proves the handle can play anything
//   t=1 s  native burst: the patched single-tone sound on the target at headb (spined retry if refused), PCM from vsp_cb
//   t=6 s  waveOut copy of the same PCM on the same body (pcm_play_at), dry reference for the recording
// Every event logs "voip spike: qpc <counter> (freq <f>) <what> <cycle> <target> vol <v>" for the recording alignment
// (re/voip-spike-1123/pcap.exe captures the game process, tapwav.py cuts it at these lines).
static void vsp_qpc_log(const char *what, int cycle, const char *tgt, float vol) {
    LARGE_INTEGER q, f; QueryPerformanceCounter(&q); QueryPerformanceFrequency(&f);
    xlog("voip spike: qpc %lld (freq %lld) %s %d %s vol %.2f", (long long)q.QuadPart, (long long)f.QuadPart, what, cycle, tgt, vol);
}
// head position of a body (get-joint-locator + the locator position helper, as cfx_joint_finite); 0 = none
static int vsp_head(uint64_t body, float *xyz) {
    typedef char (*fn_lpos)(void *, float *);
    uint64_t ja[2] = {body, fnv64("headb")}; float t[4];
    uint64_t loc = dc_call(0x6b8812bd30c5cd5dULL /* get-joint-locator */, 2, ja);
    if (!loc || loc == ~0ULL || IsBadReadPtr((void *)loc, 16) || !((fn_lpos)VMA(0x1800171E0))((void *)loc, t)) return 0;
    for (int i = 0; i < 3; i++) { if (!__builtin_isfinite(t[i])) return 0; xyz[i] = t[i]; }
    return 1;
}
static float g_vsp_peer_xyz[3]; static int g_vsp_peer_ok;
static void vsp_peer_probe(uint64_t peer, const char *what) {
    uint8_t *exe = (uint8_t *)GetModuleHandleW(NULL);
    void *proc = ((void *(*)(uint64_t))(exe + 0x1b0a970))(peer);
    float a[3], b[3]; int ha = vsp_head(SID_PLAYER, a), hb = vsp_head(peer, b);
    g_vsp_peer_ok = hb; if (hb) memcpy(g_vsp_peer_xyz, b, sizeof b);
    float d = ha && hb ? sqrtf((a[0] - b[0]) * (a[0] - b[0]) + (a[1] - b[1]) * (a[1] - b[1]) + (a[2] - b[2]) * (a[2] - b[2])) : -1.0f;
    xlog("voip spike: peer probe (%s) handle %llx -> process %p, head-to-head %.1f m (own head %s, peer head %s at %.1f %.1f %.1f)", what,
         (unsigned long long)peer, proc, d, ha ? "ok" : "NONE", hb ? "ok" : "NONE", hb ? b[0] : 0.0f, hb ? b[1] : 0.0f, hb ? b[2] : 0.0f);
}
// vsp-1123f remote proof (decode: clipfx.c + re/voip-spike-1123.md "Spawn cull"): every SfxSpawnInfo passes exe+0x1ddbc10 before
// the process is spawned. It calls AudioManager::IsSfxParamsCulled (exe+0x1a90640 -> exe+0x1a8fc60) with params = spawn info
// +0xf8; params +0x98 (= spawn info +0x190) points at the sound's sfx-info, whose +0x4c is the range (refused when the listener is
// further than range + 3 m, code 1) and +0x50 the height range (code 2). Refused spawns go to the cull logger exe+0x1a92110
// (clipfx.c replaces it with sfx_cull_log, which calls vsp_cull_tap with params = spawn info +0xf8). The wrapper below gives OUR sound
// only (params +0x80 = spawn info +0x178 = its sid; run 6 read +0x80 and matched nothing) a private copy of its sfx-info with both ranges raised to VSP_RANGE; the stock control keeps the engine's own.
#define VSP_RANGE 150.0f
static uint64_t g_vsp_sid, g_vsp_ctl_sid;
static uint8_t g_vsp_info[0x100], *g_vsp_info_src;
static float g_vsp_info_r0, g_vsp_info_h0;
typedef char (*fn_spawnok)(uint8_t *);
static fn_spawnok g_vsp_spawnok_tramp;
typedef struct { volatile LONG ready; int ours; int ok; uint32_t code; float v, l, r0, h0; } vsp_cev;
static vsp_cev g_vsp_cev[16];
static volatile LONG g_vsp_cev_w;
static const uint8_t *volatile g_vsp_tap_si;
static volatile uint32_t g_vsp_tap_code; static volatile float g_vsp_tap_v, g_vsp_tap_l;
static void vsp_cull_tap(uint32_t code, const uint8_t *pp, float v, float l) {     // pp = spawn info +0xf8 (the logger's params)
    if (!pp || IsBadReadPtr(pp + 0x80, 8)) return;
    uint64_t sid = *(const uint64_t *)(pp + 0x80);
    if (!sid || (sid != g_vsp_sid && sid != g_vsp_ctl_sid)) return;
    g_vsp_tap_code = code; g_vsp_tap_v = v; g_vsp_tap_l = l; MemoryBarrier(); g_vsp_tap_si = pp;
}
static char vsp_spawnok(uint8_t *si) {
    uint64_t sid = si && !IsBadReadPtr(si + 0x178, 8) ? *(uint64_t *)(si + 0x178) : 0;    // params (+0xf8) name block +0x80
    int ours = sid && sid == g_vsp_sid, ctl = sid && sid == g_vsp_ctl_sid;
    float r0 = -1.0f, h0 = -1.0f;
    if (ours && !IsBadReadPtr(si + 0x190, 8)) {
        uint8_t *inf = *(uint8_t **)(si + 0x190);
        if (inf && inf != g_vsp_info && !IsBadReadPtr(inf, sizeof g_vsp_info)) {
            if (inf != g_vsp_info_src) {
                memcpy(g_vsp_info, inf, sizeof g_vsp_info);
                g_vsp_info_r0 = *(float *)(inf + 0x4c); g_vsp_info_h0 = *(float *)(inf + 0x50);
                if (*(float *)(g_vsp_info + 0x4c) < VSP_RANGE) *(float *)(g_vsp_info + 0x4c) = VSP_RANGE;
                if (*(float *)(g_vsp_info + 0x50) > 0.0f && *(float *)(g_vsp_info + 0x50) < VSP_RANGE) *(float *)(g_vsp_info + 0x50) = VSP_RANGE;
                MemoryBarrier(); g_vsp_info_src = inf;
            }
            *(uint8_t **)(si + 0x190) = g_vsp_info;          // this spawn (and the process built from it) reads the private copy
        }
        r0 = g_vsp_info_r0; h0 = g_vsp_info_h0;
    } else if (ctl && !IsBadReadPtr(si + 0x190, 8)) {
        uint8_t *inf = *(uint8_t **)(si + 0x190);
        if (inf && !IsBadReadPtr(inf + 0x4c, 8)) { r0 = *(float *)(inf + 0x4c); h0 = *(float *)(inf + 0x50); }
    }
    char ok = g_vsp_spawnok_tramp(si);
    if (ours || ctl) {
        vsp_cev *e = &g_vsp_cev[InterlockedIncrement(&g_vsp_cev_w) & 15];
        if (!e->ready) {
            int hit = g_vsp_tap_si == si + 0xf8;
            e->ours = ours; e->ok = ok; e->code = hit ? g_vsp_tap_code : 0; e->v = hit ? g_vsp_tap_v : 0.0f; e->l = hit ? g_vsp_tap_l : 0.0f;
            e->r0 = r0; e->h0 = h0; MemoryBarrier(); e->ready = 1;
        }
        if (g_vsp_tap_si == si + 0xf8) g_vsp_tap_si = NULL;
    }
    return ok;
}
static void vsp_cev_drain(void) {
    for (int i = 0; i < 16; i++) {
        vsp_cev *e = &g_vsp_cev[i];
        if (!e->ready) continue;
        MemoryBarrier();
        xlog("voip spike: spawn check %s -> %s (sfx-info range %.1f m, height %.1f m%s)%s", e->ours ? "burst (ours)" : "control (stock)",
             e->ok ? "SPAWN" : "REFUSED", e->r0, e->h0, e->ours ? ", ours raised to 150" : ", engine's own",
             e->ok ? "" : e->code == 1 ? " - cull code 1 out of range" : e->code == 2 ? " - cull code 2 out of height" : e->code ? " - other cull code" : " - no cull code seen");
        if (!e->ok && e->code) xlog("voip spike:   cull code %u: %.2f / %.2f", e->code, e->v, e->l);
        MemoryBarrier();
        e->ready = 0;
    }
}
static int vsp_spawn_hook_install(void) {
    static int done;
    if (done) return done > 0;
    uint8_t *exe = (uint8_t *)GetModuleHandleW(NULL), *f = exe + 0x1ddbc10;
    static const uint8_t pro[12] = {0x40, 0x56, 0x57, 0x41, 0x57, 0x48, 0x81, 0xec, 0xf0, 0x00, 0x00, 0x00};  // push rsi; push rdi; push r15; sub rsp,0xf0
    if (memcmp(f, pro, sizeof pro)) { done = -1; xlog("voip spike: spawn check exe+0x1ddbc10 differs (%02x %02x %02x) - no range raise", f[0], f[1], f[2]); return 0; }
    uint8_t *t = alloc_near(f, 0x100);
    DWORD old;
    if (!t || !VirtualProtect(t, 0x100, PAGE_EXECUTE_READWRITE, &old)) { done = -1; xlog("voip spike: no stub memory near exe+0x1ddbc10"); return 0; }
    memcpy(t, pro, sizeof pro);                                              // trampoline: the prologue, then back to +0xc
    int64_t d = (f + 12) - (t + 12 + 5), d2 = (t + 0x40) - (f + 5);
    if (d != (int32_t)d || d2 != (int32_t)d2) { done = -1; xlog("voip spike: stub out of rel32 reach"); return 0; }
    t[12] = 0xE9; *(int32_t *)(t + 13) = (int32_t)d;
    uint8_t *j = t + 0x40;                                                   // entry jump target: mov rax, wrapper; jmp rax
    j[0] = 0x48; j[1] = 0xB8; *(uint64_t *)(j + 2) = (uint64_t)vsp_spawnok; j[10] = 0xFF; j[11] = 0xE0;
    FlushInstructionCache(GetCurrentProcess(), t, 0x100);
    g_vsp_spawnok_tramp = (fn_spawnok)t;
    VirtualProtect(f, 5, PAGE_EXECUTE_READWRITE, &old);
    f[0] = 0xE9; *(int32_t *)(f + 1) = (int32_t)d2;
    VirtualProtect(f, 5, old, &old);
    FlushInstructionCache(GetCurrentProcess(), f, 5);
    done = 1;
    xlog("voip spike: spawn check exe+0x1ddbc10 wrapped: %s gets sfx-info range %.0f m, the stock control keeps the engine's", g_vsp_name, VSP_RANGE);
    return 1;
}
// Run 6 finding: snd_SetMasterVolume is overwritten every frame. exe+0x1a9a600 (loop 1a9b210..1a9b59f) recomputes group g = 0..64 as
// mix-state curve (exe+0x92af5b4 + 4 * category(g), jump table 1a9f758) * the settings object's per-group user scale (+0x1d8f8 + 4 * g,
// read by exe+0x1a8bcb0, index <= 0x40; options sfx / music / dialog = groups 0 / 1 / 2), stores it at +0x1d9fc + 4 * g and calls
// snd_SetMasterVolume(g, v). Group 64 = general volume (exe+0x1a8a6f0). vsp-1123g mutes through the user scale instead (the slider's own
// input), restored 6 s later.
static float *vsp_uscale(int g) {
    uint8_t *exe = (uint8_t *)GetModuleHandleW(NULL);
    uint8_t *o = ((uint8_t *(*)(unsigned, unsigned))(exe + 0x1270a80))(0xb, 0);
    if (!o || g < 0 || g > 0x40 || IsBadReadPtr(o, 0x1d9fc) || !o[0x80]) return NULL;
    return (float *)(o + 0x1d8f8 + 4 * g);
}
static void vsp_tick(void) {
    static uint64_t next_chk, t0, ent; static int on, have_name, stage, cycle, is_peer, mute_grp = -1;
    static int grp = -1; static float gv_old = -1.0f, vol = 1.0f;
    uint64_t now = GetTickCount64();
    uint8_t *exe = (uint8_t *)GetModuleHandleW(NULL);
    typedef float (*fn_getv)(int);
    if (now >= next_chk) {
        next_chk = now + 2000;
        FILE *f = exe_side_open("t2r-voip-spike.txt", "r");
        int was = on; on = f != NULL;
        if (f) {
            char ln[200] = "";
            if (!have_name) {
                if (fgets(ln, sizeof ln, f)) { ln[strcspn(ln, "\r\n ")] = 0; if (ln[0]) snprintf(g_vsp_name, sizeof g_vsp_name, "%s", ln); }
                xlog("voip spike: on - sound %s, fallback %s (marker vsp-1123g)", g_vsp_name, VSP_FALLBACK);
            }
            have_name = 1; fclose(f);
        }
        if (was && !on) {
            int n = vsp_patch_all(g_vsp_name, 0) + vsp_patch_all(VSP_FALLBACK, 0);
            if (gv_old >= 0.0f && mute_grp >= 0) { float *u = vsp_uscale(mute_grp); if (u) *u = gv_old; gv_old = -1.0f; mute_grp = -1; }
            xlog("voip spike: off, %d copies restored, group volume restored", n);
        }
    }
    if (!on || match_substate() != 6) return;
    if (!g_vsp_sid) { g_vsp_sid = fnv64_rt(g_vsp_name); g_vsp_ctl_sid = fnv64_rt("sfx-switchblade-hit-face-skin"); vsp_spawn_hook_install(); }
    vsp_cev_drain();
    void **slot = (void **)(exe + 0x9625ba0);
    if (!*slot) {
        for (int i = 0; i < VSP_N; i++) {       // 0.15 s beeps (600 Hz + 1.2 kHz) every 0.4 s: the gaps show the reverb tail
            int ph = i % (VSP_RATE * 2 / 5); float e = ph < VSP_RATE * 3 / 20 ? 1.0f : 0.0f;
            float t = (float)i / VSP_RATE;
            g_vsp_pcm[i] = (int16_t)(e * 14000.0f * (sinf(6.2831853f * 600.0f * t) + 0.4f * sinf(6.2831853f * 1200.0f * t)) / 1.4f);
        }
        *slot = (void *)vsp_cb;
        xlog("voip spike: external waveform callback installed at exe+0x9625ba0");
    } else if (*slot != (void *)vsp_cb) { static int w; if (!w++) xlog("voip spike: exe+0x9625ba0 already holds %p - not ours, stop", *slot); return; }
    const char *tgt = is_peer ? "peer" : "own";
    if (t0 && now - t0 < 12000) {
        if (stage == 1 && now - t0 >= 1000) {           // native burst
            stage = 2;
            const char *nm = g_vsp_name;
            if (!vsp_patch_all(nm, 1)) { nm = VSP_FALLBACK; if (!vsp_patch_all(nm, 1)) { xlog("voip spike: neither %s nor %s loaded - no burst", g_vsp_name, VSP_FALLBACK); return; } }
            if (grp < 0) {
                typedef uint32_t (*fn_find)(void *, const char *, uint8_t **, void *); uint8_t *bank = NULL;
                uint32_t i = ((fn_find)(exe + 0x2646c40))(NULL, nm, &bank, NULL);
                if (i < 0x80000000u && bank) { grp = ((int (*)(uint8_t *, int))(exe + 0x26364b0))(bank, (int)i); xlog("voip spike: %s volume group %d (master %.3f)", nm, grp, grp >= 0 ? ((fn_getv)(exe + 0x2639350))(grp) : -1.0f); }
            }
            xlog("voip spike: groups now 0 = %.3f, 2 = %.3f, 8 = %.3f, 16 = %.3f, 64 = %.3f (record group of the burst %d)", ((fn_getv)(exe + 0x2639350))(0),
                 ((fn_getv)(exe + 0x2639350))(2), ((fn_getv)(exe + 0x2639350))(8), ((fn_getv)(exe + 0x2639350))(16), ((fn_getv)(exe + 0x2639350))(64), g_vsp_grp_want);
            vsp_qpc_log("native burst", cycle, tgt, vol);
            InterlockedExchange(&g_vsp_pos, 0);
            uint64_t a[5] = {fnv64_rt(nm), ent, fnv64("headb"), 0, 0};
            uint64_t r = dc_call(fnv64("play-sound-at-joint"), 5, a);
            xlog("voip spike: native burst %s on %s %llx/headb -> %llx (flags %x)", nm, tgt, (unsigned long long)ent, (unsigned long long)r, g_vsp_flags);
            if (!r || r == ~0ULL) {
                uint64_t b[5] = {fnv64_rt(nm), ent, fnv64("spined"), 0, 0};
                r = dc_call(fnv64("play-sound-at-joint"), 5, b);
                xlog("voip spike: native burst retry %s on %s %llx/spined -> %llx", nm, tgt, (unsigned long long)ent, (unsigned long long)r);
            }
            if ((!r || r == ~0ULL) && is_peer) {
                vsp_peer_probe(ent, "burst refused");
                if (g_vsp_peer_ok) {
                    static uint64_t sid_pos; if (!sid_pos) sid_pos = 0xd23641eaf7e6b787ULL;    // play-sound-at-position (record exe+0x9557cb0)
                    uint64_t c[4] = {fnv64_rt(nm), (uint64_t)(uintptr_t)g_vsp_peer_xyz, 0, 0};
                    vsp_qpc_log("native burst", cycle, "peerpos", vol);
                    r = dc_call(sid_pos, 4, c);
                    xlog("voip spike: native burst %s at-position %.1f %.1f %.1f (peer head) -> %llx", nm, g_vsp_peer_xyz[0], g_vsp_peer_xyz[1], g_vsp_peer_xyz[2], (unsigned long long)r);
                }
            }
        } else if (stage == 2 && now - t0 >= 6000) {    // waveOut copy
            stage = 3;
            if (gv_old >= 0.0f && mute_grp >= 0) { float *u = vsp_uscale(mute_grp); if (u) *u = gv_old; xlog("voip spike: group %d user scale restored %.3f (applied now %.3f)", mute_grp, gv_old, ((fn_getv)(exe + 0x2639350))(mute_grp)); gv_old = -1.0f; mute_grp = -1; }
            vsp_qpc_log("waveOut copy", cycle, tgt, 1.0f);
            int ok = is_peer ? pcm_play_at(g_vsp_pcm, VSP_N, 1.0f, VSP_RATE, ent) : pcm_play_rate(g_vsp_pcm, VSP_N, 1.0f, VSP_RATE);
            xlog("voip spike: waveOut copy on %s %llx -> %d (native cb so far: start %ld give %ld release %ld done %ld)", tgt, (unsigned long long)ent, ok,
                 g_vsp_calls[0], g_vsp_calls[1], g_vsp_calls[2], g_vsp_calls[3]);
        }
        return;
    }
    // new cycle: restore the group, pick the target, play the control
    if (gv_old >= 0.0f && mute_grp >= 0) { float *u = vsp_uscale(mute_grp); if (u) *u = gv_old; xlog("voip spike: group %d user scale restored %.3f", mute_grp, gv_old); gv_old = -1.0f; mute_grp = -1; }
    t0 = now; stage = 1; cycle++;
    uint64_t peer = 0; for (int s = 0; s < T2R_MAX_PEERS && !peer; s++) peer = finpos_handle(s);
    is_peer = peer && (cycle & 1); ent = is_peer ? peer : SID_PLAYER; tgt = is_peer ? "peer" : "own";
    // vsp-1123f own-body schedule (6 phases): record group 0 / 2 at full volume (the level question), then the slider groups
    // 8 / 16 / 64 (the groups the options page writes, ext log "sfx volume groups changed") each muted, then 64 muted with record group 2
    if (is_peer) { g_vsp_grp_want = 0; mute_grp = -1; }
    else {
        // vsp-1123g: record group 0 / 2, then the user scale of the burst's own group muted (0 / 2: burst silent?), then the other group muted
        // (burst stays). The control (stock knife) is in whatever group its record names; the log line "volume group" gives it.
        static const int GW[6] = {0, VSP_GROUP, 0, VSP_GROUP, 0, VSP_GROUP}, MG[6] = {-1, -1, 0, VSP_GROUP, VSP_GROUP, 0};
        int ph = (cycle / 2) % 6; g_vsp_grp_want = GW[ph]; mute_grp = MG[ph];
    }
    vol = mute_grp >= 0 ? 0.0f : 1.0f;                  // vol = this cycle's muted slider group (0) or none (1); the log names the group
    xlog("voip spike: cycle %d %s: record group %d, muted group %d", cycle, tgt, g_vsp_grp_want, mute_grp);
    if (mute_grp >= 0) {
        float *u = vsp_uscale(mute_grp);
        if (u) { gv_old = *u; *u = 0.0f; xlog("voip spike: group %d user scale %.3f -> 0 for 6 s (applied was %.3f)", mute_grp, gv_old, ((fn_getv)(exe + 0x2639350))(mute_grp)); }
        else { xlog("voip spike: group %d user scale not reachable - no mute this cycle", mute_grp); mute_grp = -1; }
    }
    if (is_peer) vsp_peer_probe(ent, "cycle start");
    vsp_qpc_log("control", cycle, tgt, vol);
    uint64_t a[5] = {fnv64("sfx-switchblade-hit-face-skin"), ent, fnv64("spined"), 0, 0};
    uint64_t r = dc_call(fnv64("play-sound-at-joint"), 5, a);
    xlog("voip spike: control sfx-switchblade-hit-face-skin on %s %llx -> %llx (peer handle %llx)", tgt, (unsigned long long)ent, (unsigned long long)r, (unsigned long long)peer);
}
#endif
