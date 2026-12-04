// Players walk through each other. The player's mover (PlayerCollisionOwner, vtable exe+0x2CA41E8) collides with the layers of its filter's mask (bit = the
// engine's Collide::Layer); the other players' bodies are layer 5 (Npc), 6 (AlliedNpc), 26 (SimpleNpc). The engine itself clears those bits in slot 0x1E8
// (exe 0x140B46290) when the player must not touch characters; here they go away in every filter of our own mover:
//   - slot 0x1E8 (the filter's layer setup) and slot 0x128 (exe 0x140B46170, called by the mover on its own copy of the filter before each cast).
// Only our mover: the bodies keep their colliders, so shots, melee hits, grabs and sight lines are unchanged. While we swing in melee the bodies stay solid
// (the engine's attack steps stop at the other body). t2r-solid-players.txt next to the exe: off (bodies block again). Log "pass:".
#define PASS_VT_RVA 0x2CA41E8
#define PASS_SETUP_RVA 0xB46290
#define PASS_CAST_RVA 0xB46170
#define PASS_LAYERS ((1ULL << 5) | (1ULL << 6) | (1ULL << 26) | (1ULL << 41))
typedef void (*fn_pass)(void *, uint8_t *);
static fn_pass g_pass_setup, g_pass_cast;
static volatile int g_pass_on;
static volatile LONG g_pass_n[2], g_pass_cut[2], g_pass_ext[2];
static void pass_cut(int k, uint8_t *flt) {
    if (!g_pass_on || !flt) return;
    InterlockedIncrement(&g_pass_n[k]);
    uint64_t *m = (uint64_t *)flt;                                    // filter: +0 mask, or (byte +0x28 set) a pointer to a shared one with the mask at +0x20
    if (flt[0x28]) {
        InterlockedIncrement(&g_pass_ext[k]);
        uint8_t *sh = *(uint8_t **)flt;
        if (!sh || k) return;                                         // a shared filter is only changed where the engine itself sets it up
        m = (uint64_t *)(sh + 0x20);
    }
    if (*m & PASS_LAYERS) { *m &= ~PASS_LAYERS; InterlockedIncrement(&g_pass_cut[k]); }
}
static void pass_setup_hook(void *self, uint8_t *flt) { g_pass_setup(self, flt); pass_cut(0, flt); }
static void pass_cast_hook(void *self, uint8_t *flt) { g_pass_cast(self, flt); pass_cut(1, flt); }
static int pass_slot(uint8_t *exe, uint32_t off, uint32_t rva, void *fn, fn_pass *orig) {
    void **slot = (void **)(exe + PASS_VT_RVA + off);
    DWORD old;
    if (IsBadReadPtr(slot, 8) || *slot != (void *)(exe + rva)) { hook_fail("pass: the mover's vtable (exe+2ca41e8) differs - not hooked"); return 0; }
    *orig = (fn_pass)*slot;
    if (!VirtualProtect(slot, 8, PAGE_READWRITE, &old)) { hook_fail("pass: vtable slot not writable"); return 0; }
    *slot = fn;
    VirtualProtect(slot, 8, old, &old);
    return 1;
}
static void pass_tick(int in_match) {
    static int off = -1, inst, was = -1, nl; static uint64_t at;
    int o = feel_flag("t2r-solid-players.txt", &at, &off, 180);
    if (!inst && in_match) {
        uint8_t *exe = (uint8_t *)GetModuleHandleW(NULL);
        inst = 1;
        if (pass_slot(exe, 0x1E8, PASS_SETUP_RVA, (void *)pass_setup_hook, &g_pass_setup) && pass_slot(exe, 0x128, PASS_CAST_RVA, (void *)pass_cast_hook, &g_pass_cast))
            xlog("pass: players walk through each other (mover slots 1e8 + 128 wrapped)");
    }
    int on = in_match && !o;
    if (on && !(g_t60 & 1)) {
        uint64_t me = SID_PLAYER, r = dc_call(SID_IN_MELEE_ATTACK, 1, &me);
        if (r != ~0ULL && (r & 0xff)) on = 0;
    } else if (on) on = was > 0;
    g_pass_on = on;
    if (on != was && LOGCAP(nl, 12))
        xlog("pass: other players are %s (setup %ld filters, %ld changed, %ld shared; casts %ld, %ld changed, %ld shared)", on ? "passed through" : "solid",
             g_pass_n[0], g_pass_cut[0], g_pass_ext[0], g_pass_n[1], g_pass_cut[1], g_pass_ext[1]);
    was = on;
}
