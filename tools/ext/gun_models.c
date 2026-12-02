// gun_models.c - the picked gun models in a match (the list: gun_models.h, the page: customize_weapons.c). Included by customize.c after
// customize_compose.c (cz_slot_name, g_cz).
//
// The model: the engine's own override. Every weapon process is set up by exe 0x141164a00 (this, ret, spawner); spawner+0x28 = the spawn
// info: +0x40 / +0x48 the owner's process handle, +0x50 the model override (0 = the art def's model), +0xb0 the weapon id. The hook sets
// +0x50 to the owner's pick and puts it back after. Only the exact weapon ids of GM_GUN: a suppressed clone has its own can, the Dragon's
// Buckshot its own look - they keep theirs. A model the level has not loaded is not used (exe 0x141a51e10), the standard one stays.
// Muzzle point and reload magazine belong to the weapon in the game data, not to the model: exe 0x1411619f0(weapon process) gives the
// firearm art record every user of those reads, so for a picked model it gives a copy with that model's muzzle (+0x108) and magazine (+0x38).
// The others: MSG_GUN_MODELS (fl_send, about once a second) carries our picks, the newest per slot is kept with the sender's name; it shows
// from that player's next gun. Off: t2r-no-gun-models.txt next to the exe (also stops sending).
#define MSG_GUN_MODELS 0x5A             // peer msg (ours): gun_models.h gm_msg (GM_MSG_LEN bytes)
typedef void *(*fn_gm_init)(uint8_t *, void *, uint8_t *);
static fn_gm_init g_gm_init_tramp;
static void *g_gm_fa_tramp;             // (never called: the hook is the whole function)
static int g_gm_hooks = -1;             // 1 = both in, 0 = not (no picks in matches)
static struct { uint8_t ok, pick[GM_NGUN_C]; char nm[0x19]; } g_gm_rx[T2R_MAX_PEERS];
static struct { uint64_t w, sid; uint64_t until; uint32_t tid; } g_gm_force;      // the page's next bench gun: this weapon gets this model

static int gm_off(void) {
    static uint64_t next; static int off;
    uint64_t now = GetTickCount64();
    if (now >= next) { next = now + 2000; FILE *f = exe_side_open("t2r-no-gun-models.txt", "r"); off = f != NULL; if (f) fclose(f); }
    return off;
}
static int gm_gun_sid(uint64_t w) {
    static uint64_t id[GM_NGUN_C];
    if (!id[GM_NGUN_C - 1]) for (int g = 0; g < GM_NGUN; g++) id[g] = fnv64(GM_GUN[g].weapon);
    for (int g = 0; g < GM_NGUN; g++) if (id[g] == w) return g;
    return -1;
}
static uint64_t gm_sid(int g, int m) {                  // the model's actor id; 0 = the standard actor (nothing to override)
    static uint64_t id[GM_NGUN_C][GM_NMODEL];
    if (g < 0 || g >= GM_NGUN || m <= 0 || m >= GM_GUN[g].n || !strcmp(GM_GUN[g].m[m].actor, GM_GUN[g].m[0].actor)) return 0;
    if (!id[g][m]) id[g][m] = fnv64(GM_GUN[g].m[m].actor);
    return id[g][m];
}
// the actor is loaded in the level that runs (the engine's resource table)
static int gm_loaded(uint64_t sid) {
    uint8_t *exe = (uint8_t *)GetModuleHandleW(NULL);
    static int ok = -1;
    if (ok < 0) {
        static const uint8_t p[14] = {0x48, 0x83, 0xec, 0x28, 0x44, 0x8b, 0x91, 0x08, 0x01, 0x00, 0x00, 0x4c, 0x8b, 0xc2};
        ok = !IsBadReadPtr(exe + 0x1a51e10, sizeof p) && !memcmp(exe + 0x1a51e10, p, sizeof p);
        if (!ok) xlog("gun models: exe code at 1a51e10 differs - no picked models");
    }
    if (!ok) return 0;
    uint8_t *mgr = ((uint8_t *(*)(int, int))(exe + 0x1270a80))(6, 0);
    if (!mgr || IsBadReadPtr(mgr, 0x110) || !*(uint64_t *)(mgr + 0x78) || !*(uint32_t *)(mgr + 0x108)) return 0;
    return ((char (*)(uint8_t *, uint64_t))(exe + 0x1a51e10))(mgr, sid) != 0;
}
static int gm_model_loaded(int g, int m) { uint64_t s = gm_sid(g, m); return !s || gm_loaded(s); }
// a player's pick (-1 = we ourselves); the slot's picks are used only while its name is the sender's (a slot changes hands between matches)
static int gm_pick(int slot, int g) {
    if (g < 0 || gm_off()) return 0;
    int m;
    if (slot < 0) { cz_load(); m = g_cz.gun[g]; }
    else {
        char nm[0x19];
        if (slot >= T2R_MAX_PEERS || !g_gm_rx[slot].ok) return 0;
        cz_slot_name((uint32_t)slot, nm);
        if (nm[0] && g_gm_rx[slot].nm[0] && strcmp(nm, g_gm_rx[slot].nm)) return 0;
        m = g_gm_rx[slot].pick[g];
    }
    return m < GM_GUN[g].n ? m : 0;
}
// the revolver's free long barrel is left off (upgrades_after_spawn, upgsync): slot -1 = ours
static int gm_no_long_barrel(int slot) {
    static int g = -2;
    if (g == -2) g = gm_gun_of("pistol-revolver-taurus");
    int m = gm_pick(slot, g);
    return m > 0 && GM_GUN[g].m[m].actor != NULL && (GM_GUN[g].m[m].flags & GMF_SHORT) != 0;
}
// whose process is it: -1 = ours, a slot = that player's puppet, -2 = nobody's we know
static int gm_owner(const uint8_t *info) {
    uint8_t *p = pst_obj(*(uint8_t **)(info + 0x40), *(uint32_t *)(info + 0x48));
    if (!p) return -2;
    typedef uint8_t *(*fn_proc)(uint64_t);
    if (p == ((fn_proc)VMA(0x18000A200))(SID_PLAYER)) return -1;
    for (int s = 0; s < T2R_MAX_PEERS; s++) {
        uint64_t h = puppet_handle((uint32_t)s);
        if (h && ((fn_proc)VMA(0x18000A200))(h) == p) return s;
    }
    return -2;
}
static void *gm_init_hook(uint8_t *self, void *ret, uint8_t *sp) {
    uint8_t *info = sp && !IsBadReadPtr(sp + 0x28, 8) ? *(uint8_t **)(sp + 0x28) : NULL;
    uint64_t old = 0; int set = 0;
    if (info && !IsBadWritePtr(info, 0xb8)) {
        const uint64_t w = *(uint64_t *)(info + 0xb0);
        const int g = gm_gun_sid(w);
        if (g >= 0 && !*(uint64_t *)(info + 0x50)) {
            uint64_t sid = 0; int who = -3, m = 0;
            if (g_gm_force.w == w && GetTickCount64() < g_gm_force.until && g_gm_force.tid == GetCurrentThreadId()) { sid = g_gm_force.sid; g_gm_force.w = 0; }
            else if (GM_GUN[g].n > 1 && (who = gm_owner(info)) >= -1) { m = gm_pick(who, g); sid = gm_sid(g, m); }
            if (sid) {
                const int there = gm_loaded(sid);
                if (there) { old = *(uint64_t *)(info + 0x50); *(uint64_t *)(info + 0x50) = sid; set = 1; }
                static int nl; if (LOGCAP(nl, 60)) xlog("gun models: %s of %s %d = %s%s", GM_GUN[g].weapon, who == -3 ? "the bench" : who < 0 ? "ours" : "slot", who, who == -3 ? "(page)" : GM_GUN[g].m[m].key, there ? "" : " - NOT loaded in this level, standard model");
            }
        }
    }
    void *r = g_gm_init_tramp(self, ret, sp);
    if (set) *(uint64_t *)(info + 0x50) = old;
    return r;
}
// the firearm art record of a weapon process: the game's, or for a picked model a copy of it with the model's own muzzle and magazine. The
// copies are kept (a reload of the game data gives another source record: another copy, at most 8 per model)
typedef struct { const uint8_t *src; uint8_t *copy; } gm_fa_t;
static gm_fa_t g_gm_fa[GM_NGUN_C][GM_NMODEL][8];
static uint8_t *gm_fa_copy(int g, int m, uint8_t *fa) {
    const gm_model_t *M = &GM_GUN[g].m[m];
    gm_fa_t *row = g_gm_fa[g][m];
    for (int i = 0; i < 8; i++) {
        if (__atomic_load_n(&row[i].copy, __ATOMIC_ACQUIRE) && row[i].src == fa) return row[i].copy;
        if (row[i].copy) continue;
        static LONG busy;
        if (InterlockedCompareExchange(&busy, 1, 0)) return fa;                     // another thread makes one: the game's record this time
        if (!row[i].copy && !IsBadReadPtr(fa - 0x10, 0x210)) {
            uint8_t *mem = VirtualAlloc(NULL, 0x240, MEM_COMMIT | MEM_RESERVE, PAGE_READWRITE);
            float *src = *(float **)(fa + 0x108);
            if (mem) {
                memcpy(mem, fa - 0x10, 0x210);
                uint8_t *c = mem + 0x10;
                if (src && !IsBadReadPtr(src, 16)) {
                    float *v = (float *)(mem + 0x220);
                    memcpy(v, src, 16);
                    v[1] += M->my; v[2] += M->mz;
                    *(float **)(c + 0x108) = v;
                }
                if (M->mag && *(uint64_t *)(c + 0x38) && gm_loaded(fnv64(M->mag))) *(uint64_t *)(c + 0x38) = fnv64(M->mag);
                row[i].src = fa;
                __atomic_store_n(&row[i].copy, c, __ATOMIC_RELEASE);
            }
        }
        InterlockedExchange(&busy, 0);
        return row[i].copy && row[i].src == fa ? row[i].copy : fa;
    }
    return fa;
}
static uint8_t *gm_fa_hook(uint8_t *self) {                // = exe 0x1411619f0
    uint8_t *exe = (uint8_t *)GetModuleHandleW(NULL);
    const uint64_t w = *(uint64_t *)(self + 0x840);
    uint8_t *art = ((uint8_t *(*)(uint64_t))(exe + 0x1163aa0))(w);
    uint8_t *fa = art ? *(uint8_t **)(art + 0x128) : NULL;
    const uint64_t sid = *(uint64_t *)(self + 0x550);
    if (!fa || !sid) return fa;
    const int g = gm_gun_sid(w);
    if (g < 0) return fa;
    for (int m = 1; m < GM_GUN[g].n; m++)
        if (sid == gm_sid(g, m)) return GM_GUN[g].m[m].my != 0.0f || GM_GUN[g].m[m].mz != 0.0f || GM_GUN[g].m[m].mag ? gm_fa_copy(g, m, fa) : fa;
    return fa;
}
static void gm_install(void) {
    if (g_gm_hooks >= 0) return;
    g_gm_hooks = 0;
    if (gm_off()) { g_gm_hooks = -1; return; }
    // push rbx; push rsi; push rdi; push r12; push r13; push r14; push r15; sub rsp,490h
    static const uint8_t in[18] = {0x40, 0x53, 0x56, 0x57, 0x41, 0x54, 0x41, 0x55, 0x41, 0x56, 0x41, 0x57, 0x48, 0x81, 0xec, 0x90, 0x04, 0x00};
    // sub rsp,28h; mov rcx,[rcx+840h]; call GetWeaponArtDef (the whole function is replaced, the trampoline is never called)
#ifdef T2R_EXE_L
    static const uint8_t fa[16] = {0x48, 0x83, 0xec, 0x28, 0x48, 0x8b, 0x89, 0x40, 0x08, 0x00, 0x00, 0xe8, 0xf0, 0x20, 0x00, 0x00};
#else
    static const uint8_t fa[16] = {0x48, 0x83, 0xec, 0x28, 0x48, 0x8b, 0x89, 0x40, 0x08, 0x00, 0x00, 0xe8, 0xa0, 0x20, 0x00, 0x00};
#endif
    uint8_t *exe = (uint8_t *)GetModuleHandleW(NULL);
    // (the sub's last byte is the 19th: a whole-instruction cut)
    static uint8_t in19[19];
    memcpy(in19, in, sizeof in);
    if (memcmp(exe + 0x1164a00, in, sizeof in) || exe[0x1164a00 + 18] != 0 || memcmp(exe + 0x11619f0, fa, sizeof fa)) {
        xlog("gun models: exe code differs - picked models are not shown in matches");
        return;
    }
    if (!xb_hook_exe(0x1164a00, in19, 19, (void *)gm_init_hook, "gun models: weapon set-up 0x141164a00", (void **)&g_gm_init_tramp)) return;
    g_gm_hooks = xb_hook_exe(0x11619f0, fa, 16, (void *)gm_fa_hook, "gun models: firearm art 0x1411619f0", &g_gm_fa_tramp) ? 1 : 0;
    xlog("gun models: hooks %s (list %04x, %d guns)", g_gm_hooks ? "in" : "half in - standard muzzle points", gm_table_id(), GM_NGUN);
}
// ---- net
static uint8_t g_gm_tx;
static void gm_changed(void) { g_gm_tx++; }
static void gm_net_send(uint8_t to) {
    if (!g_send_tramp || gm_off()) return;
    cz_load();
    uint8_t b[GM_MSG_LEN];
    g_send_tramp(MSG_GUN_MODELS, b, (uint64_t)gm_msg(g_cz.gun, g_gm_tx, b), to);
}
static void gm_net_recv(uint32_t slot, const uint8_t *buf, uint64_t len) {
    if (slot >= T2R_MAX_PEERS || !buf) return;
    uint8_t pick[GM_NGUN_C];
    if (len > 255 || !gm_recv(buf, (int)len, pick)) {
        static int nl; if (LOGCAP(nl, 12)) xlog("gun models: slot %u message rejected (len %llu, version %u: another list)", slot, (unsigned long long)len, len ? buf[0] : 0);
        return;
    }
    char nm[0x19];
    cz_slot_name(slot, nm);
    if (!g_gm_rx[slot].ok || memcmp(g_gm_rx[slot].pick, pick, sizeof pick) || strcmp(nm, g_gm_rx[slot].nm)) {
        memcpy(g_gm_rx[slot].pick, pick, sizeof pick);
        memcpy(g_gm_rx[slot].nm, nm, sizeof nm);
        g_gm_rx[slot].ok = 1;
        static int nl; if (LOGCAP(nl, 40)) {
            char b[200]; int n = 0;
            for (int g = 0; g < GM_NGUN && n < (int)sizeof b - 40; g++) if (pick[g]) n += snprintf(b + n, sizeof b - (size_t)n, " %s=%s", GM_GUN[g].weapon, GM_GUN[g].m[pick[g]].key);
            xlog("gun models: slot %u picks:%s (from its next gun)", slot, n ? b : " all standard");
        }
    }
}
