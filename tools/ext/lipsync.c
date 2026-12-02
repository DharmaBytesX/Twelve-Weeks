// lipsync.c - voice chat moves the talker's mouth.
// Included by t2r-ext.c after voice.c (uses g_vc, vc_talker, puppet_handle, ob_proc, xlog, exe_side_open).
//
// There is no talk clip in the game data (anim-ellie/abby-player-facial, anim-ellie-facial-idles hold flinch / effort / breathing / idle only).
// The engine's own lip sync (offline decode):
//   VoxController::GetLipsyncArticulation (exe+0x32bf50, vtable slot +0xf0 of 7 VoxController vtables) returns NdLipsyncArticulationBlend
//   (0x24 bytes: +0x00 u32 A.time_ms, +0x04 u8 A.phoneme[6], +0x0a u8 A.weight[6] (0..100), +0x10 the same for record B, +0x20 u32 now_ms;
//   now == 0xffffffff = no articulation) from the vox record's "LIPS" stream. The face articulation component (vtable 0x142e5dcb0, Update
//   exe+0x161df50) gets the talker's VoxController from character->vt[0x648](), interpolates A -> B at now, smooths 41 phoneme weights and
//   plays the character's per-emotion phoneme poses additively on the face (the path the interrogation lines already move MP mouths with).
// So: our slot function calls the original and, for the VoxController of a body that talks on voice chat, returns our own blend instead
// (A.time = B.time = now = 0 -> t = 0, phonemes from A only). The phonemes change every 70-140 ms from LIP_SET, weight from the talker's
// voice level (vc_talker.level, the icon's level). The engine's own smoother does the rest.
//
// The phonemes alone do nothing (lip tests 1-3 on A jaw followed time since spawn only). A vox line first makes the face Update start a
//   facial anim: exe+0x161e165..0x161e22e asks VoxController slot +0x90 for the line's facial anim id and, with none, slot +0x140 (exe+0x32d4e0,
//   "is the vox line in a talking state") - true = play the default talk facial anim 0x47df71a444e20378 (exe+0x141e870f0) before the
//   articulation. So slot +0x140 is hooked too: called from the face Update (return address exe+0x161e1c0 only) for a body that talks on voice
//   chat it says true, the engine starts the same facial anim a vox line does, then reads our phonemes.
//
// t2r-lip-test.txt next to the exe (A/B, finds which phonemes open the mouth): EVERY VoxController gets one phoneme at weight 100, the
//   phoneme steps 1..40 every 3 s, 41 = mix ("lip test: phoneme N" in the log). A number in the file = that step only (41 = mix,
//   42 = talk facial anim only, no phonemes; controls for the measure itself: 43 = a real vox intro line on our body (winmm's vox play),
//   44 = the "shout" emotion pose on our body (player-set-emotion, 1.5 s weight 1) and the CUSTOMIZE stage models (npc-set-emotion)).
//   "N hold" = step N stays on (no 3 s steps, no measure) - for screenshots of the CUSTOMIZE stage faces (the jaw locator measure cannot see the
//   face layer: lip test 5, a real vox line and the shout pose read the same as nothing). Every "on" half also says "talking" to the face Update (slot +0x140).
// t2r-lip.txt "set=a,b,c..." = the phoneme set for voice chat (default LIP_SET); "off" = no mouth movement.
#define LIP_VT_SLOT 0xf0
#define LIP_FN_RVA 0x32bf50
#define LIP_MAX 10
typedef struct { uint32_t at; uint8_t ph[6], w[6]; uint32_t bt; uint8_t bph[6], bw[6]; uint32_t now; } lip_blend;   // 0x24
typedef void *(*lip_fn_art)(void *vc, lip_blend *out);
typedef unsigned char (*lip_fn_talk)(void *vc);
#define LIP_TALK_SLOT 0x140
#define LIP_TALK_RVA 0x32d4e0
#define LIP_TALK_RA 0x161e1c0       // the face Update's call of slot +0x140
static lip_fn_art g_lip_orig;
static lip_fn_talk g_lip_talk_orig;
static struct {
    int hooked, test, test_fixed, test_hold, off, nset; uint8_t set[40];
    struct { int slot; volatile float amp; uint64_t until; uint32_t seed; } b[LIP_MAX];   // slot = the talker (-1 = our own body), resolved at call time
    volatile LONG m_vc, m_own, own_ok;                   // diag: matches by fresh controller / by owner; calls whose controller has an owner
    volatile LONG nb;
    uint64_t test_t0, next_cfg, tclk, tlast; int test_last; volatile int test_ovr;
    volatile LONG hits, ours, talks;
    struct { uint32_t ra; volatile LONG n; } ra[8];
    struct { void *vc; volatile LONG n; } seen[8];      // diag: the VoxControllers the face Update asks about   // test: who asks for the articulation (return address RVA, exe+0x161e28e = the face articulation Update)
} g_lip;
// default phoneme set: all 40 - the "mix" (a random pair of all 40 every 90 ms, weights 100 / 40) is what opened the CUSTOMIZE stage face
// with the talk hook (lip test 6). t2r-lip.txt "set=" narrows it.
static const uint8_t LIP_SET[] = {1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15, 16, 17, 18, 19, 20,
                                  21, 22, 23, 24, 25, 26, 27, 28, 29, 30, 31, 32, 33, 34, 35, 36, 37, 38, 39, 40};
static uint32_t lip_rand(uint32_t *s) { *s = *s * 1664525u + 1013904223u; return *s >> 8; }
static void *lip_vc_of(uint8_t *obj);
static uint8_t *lip_body(int slot) {
    if (slot < 0) return vdf_player();
    uint64_t h = puppet_handle((uint32_t)slot);
    return h ? (uint8_t *)ob_proc(h) : NULL;
}
static int lip_find(void *vc, uint64_t now) {
    int n = g_lip.nb;
    if (n <= 0) return -1;
    // (lip test 7b, A+B the heap is compacted every frame - a controller pointer taken in our tick is stale by the time the face
    // Update asks. The talker's body and its controller are looked up fresh here; the controller's owner (vch_owner, voxchar.c) as well.)
    uint8_t *o = vch_owner(vc);
    if (o) InterlockedIncrement(&g_lip.own_ok);
    for (int i = 0; i < n && i < LIP_MAX; i++) {
        if (now >= g_lip.b[i].until) continue;
        uint8_t *body = lip_body(g_lip.b[i].slot);
        if (!body) continue;
        if (o && o == body) { InterlockedIncrement(&g_lip.m_own); return i; }
        if (lip_vc_of(body) == vc) { InterlockedIncrement(&g_lip.m_vc); return i; }
    }
    return -1;
}
static unsigned char lip_talk(void *vc) {
    unsigned char r = g_lip_talk_orig(vc);
    if (r || g_lip.off) return r;
    if ((uint32_t)((uintptr_t)__builtin_return_address(0) - (uintptr_t)GetModuleHandleW(NULL)) != LIP_TALK_RA) return r;
    if (g_lip.test) { if (g_lip.test_ovr && g_lip.test_ovr <= 42) { InterlockedIncrement(&g_lip.talks); return 1; } return r; }
    int i = lip_find(vc, GetTickCount64());
    if (i < 0 || g_lip.b[i].amp <= 0.02f) return r;
    InterlockedIncrement(&g_lip.talks);
    return 1;
}
static void *lip_art(void *vc, lip_blend *out) {
    void *r = g_lip_orig(vc, out);
    InterlockedIncrement(&g_lip.hits);
    for (int i = 0; i < 8; i++) {
        if (g_lip.seen[i].vc == vc) { InterlockedIncrement(&g_lip.seen[i].n); break; }
        if (!g_lip.seen[i].vc) { g_lip.seen[i].vc = vc; InterlockedIncrement(&g_lip.seen[i].n); break; }
    }
    if (g_lip.test) {
        uint32_t ra = (uint32_t)((uintptr_t)__builtin_return_address(0) - (uintptr_t)GetModuleHandleW(NULL));
        for (int i = 0; i < 8; i++) {
            if (g_lip.ra[i].ra == ra) { InterlockedIncrement(&g_lip.ra[i].n); break; }
            if (!g_lip.ra[i].ra) { g_lip.ra[i].ra = ra; InterlockedIncrement(&g_lip.ra[i].n); break; }
        }
    }
    if (!out || g_lip.off) return r;
    if (g_lip.test) {
        int p = g_lip.test_ovr;
        if (p < 1 || p > 41) return r;                                    // 42 = the talk facial anim only
        memset(out, 0, sizeof *out);
        if (p == 41) {                                                    // "mix": the voice chat model with every phoneme (a new pair every 90 ms)
            uint32_t s = 0x2545f491u ^ (uint32_t)(GetTickCount64() / 90); lip_rand(&s);
            out->ph[0] = (uint8_t)(1 + lip_rand(&s) % 40); out->w[0] = 100;
            out->ph[1] = (uint8_t)(1 + lip_rand(&s) % 40); out->w[1] = 40;
            if (out->ph[1] == out->ph[0]) out->ph[1] = out->w[1] = 0;
        } else { out->ph[0] = (uint8_t)p; out->w[0] = 100; }
        return r;
    }
    if (!g_lip.nset) return r;
    uint64_t now = GetTickCount64();
    for (int i = lip_find(vc, now); i >= 0; i = -1) {
        float a = g_lip.b[i].amp; if (a <= 0.02f) return r;
        if (a > 1.0f) a = 1.0f;
        uint32_t s = g_lip.b[i].seed ^ (uint32_t)(now / 90);          // a new mouth shape every 90 ms (the engine smooths between them)
        lip_rand(&s);
        memset(out, 0, sizeof *out);
        out->ph[0] = g_lip.set[lip_rand(&s) % g_lip.nset]; out->w[0] = (uint8_t)(a * 100.0f);
        out->ph[1] = g_lip.set[lip_rand(&s) % g_lip.nset]; out->w[1] = (uint8_t)(a * 40.0f);
        if (out->ph[1] == out->ph[0]) out->ph[1] = out->w[1] = 0;
        InterlockedIncrement(&g_lip.ours);
        return r;
    }
    return r;
}
static void lip_hook(void) {
    if (g_lip.hooked) return;
    static const uint64_t VT[] = {0x142b09a78ULL, 0x142b0fce0ULL, 0x142b6f830ULL, 0x142c4e940ULL, 0x142c4eb10ULL, 0x142ced4f8ULL, 0x142ced6f8ULL};
    uint8_t *exe = (uint8_t *)GetModuleHandleW(NULL), *fn = exe + LIP_FN_RVA, *ft = exe + LIP_TALK_RVA;
    g_lip_orig = (lip_fn_art)fn; g_lip_talk_orig = (lip_fn_talk)ft;
    int n = 0, nt = 0, bad = 0;
    for (size_t i = 0; i < sizeof VT / sizeof *VT; i++)
        for (int k = 0; k < 2; k++) {
            // VT[] = the +0xf0 slot itself (vtable + LIP_VT_SLOT), read from A; slot +0x140 = VT[] + 0x50 (same in all 7, checked offline)
            void **slot = (void **)(exe + (VT[i] - 0x140000000ULL) + (k ? LIP_TALK_SLOT - LIP_VT_SLOT : 0));
            void *want = k ? (void *)ft : (void *)fn, *ours = k ? (void *)lip_talk : (void *)lip_art;
            if (IsBadReadPtr(slot, 8)) { bad++; continue; }
            if (*slot != ours) {
                if (*slot != want) { bad++; continue; }
                DWORD old;
                if (!VirtualProtect(slot, 8, PAGE_READWRITE, &old)) { bad++; continue; }
                *slot = ours;
                VirtualProtect(slot, 8, old, &old);
            }
            if (k) nt++; else n++;
        }
    g_lip.hooked = n ? 1 : -1;
    xlog("lipsync: articulation slot +0x%x patched in %d, talk slot +0x%x in %d of %d VoxController vtables%s (marker lip-1124o)", LIP_VT_SLOT, n, LIP_TALK_SLOT, nt, (int)(sizeof VT / sizeof *VT), bad ? " - some slots differ" : "");
}
static void lip_cfg(void) {
    g_lip.off = 0; g_lip.test = 0; g_lip.test_fixed = 0; g_lip.test_hold = 0;
    g_lip.nset = 0;
    for (size_t i = 0; i < sizeof LIP_SET && LIP_SET[i] && g_lip.nset < 40; i++) g_lip.set[g_lip.nset++] = LIP_SET[i];
    FILE *f = exe_side_open("t2r-lip-test.txt", "r");
    if (f) { int p = 0; char w[16] = {0}; int k = fscanf(f, "%d %15s", &p, w); if (k >= 1 && p >= 1 && p <= 44) g_lip.test_fixed = p; if (k == 2 && !strcmp(w, "hold") && g_lip.test_fixed) g_lip.test_hold = 1; fclose(f); g_lip.test = 1; }
    f = exe_side_open("t2r-lip.txt", "r");
    if (f) {
        char ln[256];
        while (fgets(ln, sizeof ln, f)) {
            ln[strcspn(ln, "\r\n")] = 0;
            if (!strcmp(ln, "off")) g_lip.off = 1;
            else if (!strncmp(ln, "set=", 4)) {
                g_lip.nset = 0;
                for (char *p = ln + 4; *p && g_lip.nset < 40; ) { int v = (int)strtol(p, &p, 10); if (v >= 1 && v <= 40) g_lip.set[g_lip.nset++] = (uint8_t)v; while (*p == ',' || *p == ' ') p++; if (*p && (*p < '0' || *p > '9')) break; }
            }
        }
        fclose(f);
    }
}
// the VoxController of a body (character->vt[0x648]); NULL when it cannot be read
static void *lip_vc_of(uint8_t *obj) {
    if (!obj || IsBadReadPtr(obj, 8)) return NULL;
    void **vt = *(void ***)obj;
    uint8_t *exe = (uint8_t *)GetModuleHandleW(NULL);
    if (!vt || IsBadReadPtr(vt + 0x648 / 8, 8)) return NULL;
    uint8_t *fn = (uint8_t *)vt[0x648 / 8];
    if (fn < exe || fn > exe + 0x4000000 || IsBadReadPtr(fn, 10)) return NULL;   // not an exe method: not a character
    // every character class shares one getter (exe+47f330, tlou-ii-l.exe exe+47fca0; its bytes are unique in both). A stale body is another
    // object: slot 0x648 of its class is some other method, and the call wrote through a wild pointer (crash exe+133da84, 5 players).
    static const uint8_t get[10] = {0x48,0x8b,0x81,0xb8,0x22,0x00,0x00, 0x48,0x85,0xc0};
    if (memcmp(fn, get, sizeof get)) return NULL;
    void *vc = ((void *(*)(void *))fn)(obj);
    return vc && !IsBadReadPtr(vc, 0x40) ? vc : NULL;
}
// phoneme test measure: the jaw joint's rotation relative to headb. Each 3 s step = no override for 1.5 s (the engine smoother settles; the
// baseline at 1.2 s, max deviation 1.2-1.5 s = the body's own motion), then the phoneme on (max deviation 2.0-3.0 s). on - off = the phoneme.
static struct { float base[4]; int base_ok, n_off, n_on; float off, on; } g_lip_m[3];   // [0] [1] = CUSTOMIZE stage models, [2] = own body (SID_PLAYER) in a match
static struct { float s_off, s_on; int n; } g_lip_acc[3][42];
static int xbx_loc(uint64_t ent, const char *joint, float *p, float *q);
static int lip_rel(int f, float r[4]) {
    uint64_t id = f < 2 ? CZS.m[f].id : (match_substate() == 6 ? SID_PLAYER : 0);
    if (!id) return 0;
    float pj[3], qj[4], ph[3], qh[4];
    if (!xbx_loc(id, "jaw", pj, qj) || !xbx_loc(id, "headb", ph, qh)) { static int nl; if (LOGCAP(nl, 4)) xlog("lip test: model %d has no jaw / headb locator", f); return 0; }
    float x = -qh[0], y = -qh[1], z = -qh[2], w = qh[3];                // rel = conj(qh) * qj (xyzw)
    r[0] = w * qj[0] + x * qj[3] + y * qj[2] - z * qj[1];
    r[1] = w * qj[1] - x * qj[2] + y * qj[3] + z * qj[0];
    r[2] = w * qj[2] + x * qj[1] - y * qj[0] + z * qj[3];
    r[3] = w * qj[3] - x * qj[0] - y * qj[1] - z * qj[2];
    return 1;
}
static void lip_measure(int f, uint64_t t) {
    float r[4];
    if (!lip_rel(f, r)) return;
    if (!g_lip_m[f].base_ok) { memcpy(g_lip_m[f].base, r, sizeof r); g_lip_m[f].base_ok = 1; return; }
    float d = fabsf(r[0] * g_lip_m[f].base[0] + r[1] * g_lip_m[f].base[1] + r[2] * g_lip_m[f].base[2] + r[3] * g_lip_m[f].base[3]);
    if (d > 1.0f) d = 1.0f;
    float deg = 2.0f * acosf(d) * 57.29578f;
    if (t < 1500) { if (deg > g_lip_m[f].off) g_lip_m[f].off = deg; g_lip_m[f].n_off++; }
    else if (t >= 2000) { if (deg > g_lip_m[f].on) g_lip_m[f].on = deg; g_lip_m[f].n_on++; }
}
static void lip_put(int *n, int slot, float amp, uint32_t seed) {
    if (*n >= LIP_MAX || !lip_body(slot)) return;
    g_lip.b[*n].slot = slot; g_lip.b[*n].amp = amp; g_lip.b[*n].seed = seed; g_lip.b[*n].until = GetTickCount64() + 250;
    (*n)++;
}
static void lip_tick(void) {
    uint64_t now = GetTickCount64();
    if (now >= g_lip.next_cfg) { g_lip.next_cfg = now + 3000; int was = g_lip.test, wset = g_lip.nset; lip_cfg(); if (was != g_lip.test || wset != g_lip.nset) xlog("lipsync: %s, %d phoneme(s) in the voice set%s", g_lip.test ? "PHONEME TEST" : "voice chat", g_lip.nset, g_lip.off ? " (off: t2r-lip.txt)" : ""); }
    if (!g_lip.hooked) lip_hook();
    if (g_lip.hooked < 0) return;
    if (g_lip.test && g_lip.test_hold) {                  // screenshots: the step stays on; 43 / 44 are re-sent (vox every 4 s, shout every 1.2 s)
        static uint64_t next; static int lastp;
        int p = g_lip.test_fixed;
        g_lip.test_ovr = p;
        if (p != lastp) { next = 0; lastp = p; xlog("lip test: HOLD step %d", p); }
        if (now >= next && (p == 43 || p == 44)) {
            next = now + (p == 43 ? 4000 : 1200);
            if (p == 43 && match_substate() == 6) {
                const char *const *scr = (const char *const *)VMA(0x1800A7660);
                ((void (*)(uint64_t, uint32_t, uint64_t))VMA(0x18004B800))(0, *(uint32_t *)VMA(0x180138090), fnv64(scr[(now / 4000) % 7]));
            } else if (p == 44) {
                float secs = 1.5f, fade = 0.1f, w = 1.0f;
                if (match_substate() == 6) { uint64_t a[4] = {fnv64("shout")}; memcpy(&a[1], &secs, 4); memcpy(&a[2], &fade, 4); memcpy(&a[3], &w, 4); dc_call(fnv64("player-set-emotion"), 4, a); }
                for (int m = 0; m < 2; m++) {
                    if (!CZS.m[m].id) continue;
                    uint64_t a[5] = {CZS.m[m].id, fnv64("shout")}; memcpy(&a[2], &secs, 4); memcpy(&a[3], &fade, 4); memcpy(&a[4], &w, 4);
                    uint64_t r = dc_call(fnv64("npc-set-emotion"), 5, a);
                    static int nl; if (LOGCAP(nl, 6)) xlog("lip test: stage model %d shout -> %llx", m, (unsigned long long)r);
                }
            }
        }
        return;
    }
    if (g_lip.test) {
        // the test clock runs only while a body can be measured (a solo match ends after ~25 s: the steps go on in the next one)
        float rr[4]; int any = 0;
        for (int f = 0; f < 3; f++) any |= lip_rel(f, rr);
        uint64_t dt = g_lip.tlast ? now - g_lip.tlast : 0; g_lip.tlast = now;
        if (!any) { g_lip.test_ovr = 0; return; }
        g_lip.tclk += dt > 100 ? 100 : dt;
        uint64_t step = g_lip.tclk / 3000, t = g_lip.tclk % 3000;
        int idx = (int)(step % 41), p = g_lip.test_fixed ? g_lip.test_fixed : idx ? idx : 41;     // 41 = mix
        if ((int)step != g_lip.test_last) {
            int lp = g_lip.test_last < 0 ? -1 : g_lip.test_fixed ? g_lip.test_fixed : (g_lip.test_last % 41) ? g_lip.test_last % 41 : 41;
            for (int f = 0; f < 3 && lp > 0; f++)
                if (g_lip_m[f].n_off && g_lip_m[f].n_on) {
                    xlog("lip test: phoneme %d model %d jaw off %.2f on %.2f deg (samples %d / %d)", lp, f, (double)g_lip_m[f].off, (double)g_lip_m[f].on, g_lip_m[f].n_off, g_lip_m[f].n_on);
                    g_lip_acc[f][lp].s_off += g_lip_m[f].off; g_lip_acc[f][lp].s_on += g_lip_m[f].on; g_lip_acc[f][lp].n++;
                }
            if (idx == 0 && g_lip.test_last >= 0) {
                xlog("lip test: cycle done (articulation calls so far %ld, talk says %ld)", (long)g_lip.hits, (long)g_lip.talks);
                for (int i = 0; i < 8 && g_lip.ra[i].ra; i++) xlog("lip test:   caller exe+0x%x x%ld%s", g_lip.ra[i].ra, (long)g_lip.ra[i].n, g_lip.ra[i].ra == 0x161e28e ? " (face articulation Update)" : "");
                for (int f = 0; f < 3; f++) {
                    char ln[900]; int o = 0;
                    for (int q = 1; q <= 41 && o < (int)sizeof ln - 24; q++) if (g_lip_acc[f][q].n) o += snprintf(ln + o, sizeof ln - o, " %d:%.1f", q, (double)((g_lip_acc[f][q].s_on - g_lip_acc[f][q].s_off) / g_lip_acc[f][q].n));
                    if (o) xlog("lip test: model %d mean on-off deg:%s", f, ln);
                }
            }
            memset(g_lip_m, 0, sizeof g_lip_m);
            g_lip.test_last = (int)step;
        }
        int was_ovr = g_lip.test_ovr;
        g_lip.test_ovr = t >= 1500 ? p : 0;
        if (!was_ovr && g_lip.test_ovr == 43) {           // control: a real vox line (it moves MP mouths)
            const char *const *scr = (const char *const *)VMA(0x1800A7660);
            ((void (*)(uint64_t, uint32_t, uint64_t))VMA(0x18004B800))(0, *(uint32_t *)VMA(0x180138090), fnv64(scr[(int)(step % 7)]));
        } else if (!was_ovr && g_lip.test_ovr == 44) {    // control: the shout emotion pose
            uint64_t a[4] = {fnv64("shout")}; float secs = 1.5f, fade = 0.1f, w = 1.0f;
            memcpy(&a[1], &secs, 4); memcpy(&a[2], &fade, 4); memcpy(&a[3], &w, 4);
            dc_call(fnv64("player-set-emotion"), 4, a);
        }
        if (t >= 1200) for (int f = 0; f < 3; f++) lip_measure(f, t);
        return;
    }
    g_lip.test_t0 = 0; g_lip.test_last = -1; g_lip.test_ovr = 0; g_lip.tlast = 0;
    if (!g_vc.on || match_substate() != 6) { g_lip.nb = 0; return; }
    int n = 0;
    uint32_t me = *(uint32_t *)VMA(0x180138090);
    if (g_vc.txing) lip_put(&n, -1, (float)g_vc.level_me / 1000.0f * 2.5f, 0x9e3779b9u);
    for (uint32_t s = 0; s < T2R_MAX_PEERS; s++) {
        if (s == me) continue;
        vc_talker *t = &g_vc.t[s];
        if (!t->last_rx || now - t->last_rx > 300) continue;
        lip_put(&n, (int)s, t->level * 2.5f, 0x85ebca6bu * (s + 1));
    }
    g_lip.nb = n;
    static uint64_t next_log; static int nl;
    if (n && now >= next_log && LOGCAP(nl, 20)) {
        char ln[400]; int o = 0;
        for (int i = 0; i < 8 && g_lip.seen[i].vc; i++) o += snprintf(ln + o, sizeof ln - o, " %p x%ld", g_lip.seen[i].vc, (long)g_lip.seen[i].n);
        uint8_t *o0 = g_lip.seen[0].vc ? vch_owner(g_lip.seen[0].vc) : NULL;
        uintptr_t eb = (uintptr_t)GetModuleHandleW(NULL);
        for (int i = 0; i < 8 && g_lip.seen[i].vc; i++) {
            uint8_t *v = (uint8_t *)g_lip.seen[i].vc;
            if (IsBadReadPtr(v, 0x80)) continue;
            xlog("lipsync diag:   vc %p vt exe+%llx +30 %p +38 %x +50 %p +58 %x owner %p", v, (unsigned long long)(*(uintptr_t *)v - eb), *(void **)(v + 0x30), *(uint32_t *)(v + 0x38),
                 *(void **)(v + 0x50), *(uint32_t *)(v + 0x58), (void *)vch_owner(v));
        }
        for (uint32_t s = 0; s < T2R_MAX_PEERS; s++) {
            uint8_t *c = lip_body((int)s);                                // looked up fresh: the g_pa_chr copy can be a removed body
            if (!c || IsBadReadPtr(c, 8)) continue;
            uint8_t *v = (uint8_t *)lip_vc_of(c);
            xlog("lipsync diag:   slot %u body %p vt exe+%llx -> vt[0x648] vc %p (vt exe+%llx owner %p)", s, c, (unsigned long long)(*(uintptr_t *)c - eb), v,
                 v ? (unsigned long long)(*(uintptr_t *)v - eb) : 0ULL, v ? (void *)vch_owner(v) : NULL);
        }
        uint8_t *me = vdf_player(), *mv = me ? (uint8_t *)lip_vc_of(me) : NULL;
        xlog("lipsync diag:   our body %p -> vc %p owner %p", me, mv, mv ? (void *)vch_owner(mv) : NULL);
        xlog("lipsync diag: face asks for%s | talking slot %d (first controller's owner %p) | matches by controller %ld, by owner %ld, calls with an owner %ld",
             o ? ln : " nothing", g_lip.b[0].slot, (void *)o0, (long)g_lip.m_vc, (long)g_lip.m_own, (long)g_lip.own_ok);
    }
    if (n && now >= next_log && LOGCAP(nl, 20)) { next_log = now + 30000; xlog("lipsync: %d talking bod%s, articulation calls %ld, ours %ld, talk %ld", n, n == 1 ? "y" : "ies", (long)g_lip.hits, (long)g_lip.ours, (long)g_lip.talks); }
}
static void feature_lipsync(void) { lip_tick(); }
