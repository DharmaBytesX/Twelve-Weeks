// settings_probe.c (dev): ND SettingsControl slot-pool probe (int3 at exe+1552b4d = SettingsControl::AllocSetting assert
// "iSlotIndex < m_maxNumSettings", settings.cpp 0xae, "Ran out of settings! index %d max %d", menu, after many menu-world reloads).
// Layout (disassembled from exe+15529f0 AllocSetting): the control object is the exe global at exe+8d60110 (the thunks at 1551060.. pass it in rcx).
// Pool p (the edx argument) owns a 0x200-byte used-bitmap at obj + p*0x200 (64 qwords, bit set = slot used; AllocSetting takes the first zero bit via
// not/tzcnt, then bts), its slot array pointer at obj + 0x9608 + p*8 (slot stride 0xA0), and the limit m_maxNumSettings is a u32 at obj + 0x9990.
// Every 5 s while t2r-settings-probe.txt exists next to the exe: popcount of each pool's bitmap; a line "settings probe: ..." (xlog) when any pool changed
// (pool:used, max, total), plus the first sample. A leak shows as a pool whose count rises by a fixed step at every menu world load and never falls.
// Wiring (tools/ext/t2r-ext.c, next to the other per-frame PF() ticks, e.g. after PF(melee_defmax_tick());):
//   #include "settings_probe.c"      (anywhere above the tick, after xlog)
//   PF(settings_probe_tick());
// ---- settings bucket guard (crash: int3 at exe+15538c1 = SettingsControl::NewSetting assert
// "m_numUsedBuckets < kMaxSettingsBuckets", settings.cpp 0x14d, on a worker thread inside a fist wall pair's victim half).
// NewSetting (exe+15534f0: rcx = the control object exe+8d60110, r8 = the setting's value address, 9th argument = the priority) keeps ONE bucket per
// distinct priority: the priority list is u32[] at obj+0x9860, its count at obj+0x998c, max 0x4b (75); a value address inside
// [exe+834fb70, exe+83541b0) gets +0x791a on its priority first. Buckets are freed when empty (A/B probe: at most 22 in use, max index 21, over
// whole sessions), so 75 means a burst of distinct priorities in one frame. The hook:
//  - logs once per 2 s when the bucket count passes 40: the new priority, the caller (return address) and the whole priority list;
//  - when all 75 buckets are taken and the priority is new, the setting goes into the nearest existing priority instead of the engine's assert
//    (one line per 2 s, "settings guard: ... REDIRECTED"). The value then blends with a neighbouring priority, which beats a crash.
// Opt-out: t2r-settings-guard-off.txt next to the exe (no hook).
typedef uint64_t (*fn_newset)(uint64_t, uint64_t, uint64_t, uint64_t, uint64_t, uint64_t, uint64_t, uint64_t, uint64_t, uint64_t, uint64_t, uint64_t);
static fn_newset g_newset_tramp;
static volatile LONG g_sguard_redirects;
// ---- settings pool fail-soft (Sam..GetAJob R-8FG5 / R-WUXS / R-KYR8 / R-U699 / R-63B5, R-SKUF int3 at exe+1552b4d on EVERY start,
// during the menu world load; slot index always 0x2cc = 716, one priority bucket full). AllocSetting (exe+15529f0) asserts when the bucket's
// bitmap has no slot under m_maxNumSettings (obj+0x9990). Its only caller, NewSetting (call at exe+15538ee), handles a null return (je exe+1553ad2:
// unlock, return 0), and all 23 NewSetting callers test rax before they touch the setting. So the first instruction of the assert block
// (exe+1552a6c, xor edx,edx; mov [rsp+50h],rbx) becomes a jmp to a stub: count, keep the slot index (rdi) and the bucket (r15), xor eax,eax,
// jmp to the function's own epilogue (exe+1552b94). The setting is then not applied (the value keeps its default / lower-priority value)
// instead of the crash. The NewSetting hook below notes the caller of every setting that came back empty, for the log.
// Opt-out: t2r-no-settings-failsoft.txt next to the exe.
#define SPF_SITE 0x1552a6c
#define SPF_EPI  0x1552b94
static volatile LONG *g_spf_cnt;
static volatile uint64_t *g_spf_last;          // [0] slot index, [1] bucket
static volatile uint64_t g_spf_ra, g_spf_val, g_spf_prio;
static volatile LONG g_spf_nulls;
static void settings_failsoft_install(void) {
    FILE *nf = exe_side_open("t2r-no-settings-failsoft.txt", "r");
    if (nf) { fclose(nf); xlog("settings fail-soft: off (t2r-no-settings-failsoft.txt)"); return; }
    uint8_t *base = (uint8_t *)GetModuleHandleW(NULL), *c = base + SPF_SITE;
    static const uint8_t want_pre[] = {0x48, 0x3b, 0xf8, 0x0f, 0x82, 0xf5, 0x00, 0x00, 0x00};   // cmp rdi, rax ; jb exe+1552b61 (slot under the limit: fine)
    static const uint8_t want[] = {0x33, 0xd2, 0x48, 0x89, 0x5c, 0x24, 0x50};                    // xor edx, edx ; mov [rsp+50h], rbx
    static const uint8_t want_epi[] = {0x48, 0x83, 0xc4, 0x30, 0x41, 0x5f, 0x5f, 0x5e, 0xc3};   // add rsp, 30h ; pop r15 ; pop rdi ; pop rsi ; ret
    if (memcmp(c - 9, want_pre, 9) || memcmp(c, want, 7) || memcmp(base + SPF_EPI, want_epi, 9)) { hook_miss(c, 7, "settings fail-soft: exe code differs, not installed"); return; }
    uint8_t *stub = alloc_near(c, 128);
    if (!stub) { hook_fail("settings fail-soft: no stub memory"); return; }
    uint8_t *data = stub + 64;
    g_spf_cnt = (volatile LONG *)data;
    g_spf_last = (volatile uint64_t *)(data + 8);
    int n = 0;
    stub[n++] = 0xf0; stub[n++] = 0xff; stub[n++] = 0x05;                              // lock inc dword [rip+cnt]
    *(int32_t *)(stub + n) = (int32_t)(data - (stub + n + 4)); n += 4;
    stub[n++] = 0x48; stub[n++] = 0x89; stub[n++] = 0x3d;                              // mov [rip+last], rdi (slot index)
    *(int32_t *)(stub + n) = (int32_t)((data + 8) - (stub + n + 4)); n += 4;
    stub[n++] = 0x4c; stub[n++] = 0x89; stub[n++] = 0x3d;                              // mov [rip+last+8], r15 (bucket)
    *(int32_t *)(stub + n) = (int32_t)((data + 16) - (stub + n + 4)); n += 4;
    stub[n++] = 0x31; stub[n++] = 0xc0;                                                // xor eax, eax (no setting)
    stub[n++] = 0xe9;                                                                  // jmp exe+SPF_EPI
    *(int32_t *)(stub + n) = (int32_t)((base + SPF_EPI) - (stub + n + 4)); n += 4;
    FlushInstructionCache(GetCurrentProcess(), stub, n);
    DWORD old;
    if (!VirtualProtect(c, 5, PAGE_EXECUTE_READWRITE, &old)) { hook_fail("settings fail-soft: site not writable"); return; }
    uint8_t j[5] = {0xe9};
    *(int32_t *)(j + 1) = (int32_t)(stub - (c + 5));
    memcpy(c, j, 5);
    VirtualProtect(c, 5, old, &old);
    FlushInstructionCache(GetCurrentProcess(), c, 5);
    xlog("settings fail-soft: installed at exe+%x (stub %p) - a full settings bucket drops the new setting instead of the int3 at exe+1552b4d", SPF_SITE, (void *)stub);
}
static void settings_failsoft_tick(void) {
    static LONG seen; static ULONGLONG last;
    if (!g_spf_cnt || *g_spf_cnt == seen) return;
    LONG now = *g_spf_cnt;
    ULONGLONG t = GetTickCount64();
    if (seen >= 3 && t - last < 5000) return;          // the first 3 at once, then one line per 5 s
    last = t;
    uint8_t *exe = (uint8_t *)GetModuleHandleA(NULL), *obj = exe + 0x8d60110;
    uint64_t bucket = g_spf_last[1];
    uint32_t mx = *(volatile uint32_t *)(obj + 0x9990), prio = bucket < 0x4b ? *(volatile uint32_t *)(obj + 0x9860 + bucket * 4) : 0;
    uint64_t ra = g_spf_ra, val = g_spf_val;
    xlog("settings fail-soft: %ld setting(s) not applied, the settings pool was full (total %ld; bucket %llu priority %u, slot index %llu, max %u; "
         "last empty NewSetting: caller exe+%llx, value at exe+%llx, priority %llu, %ld empty so far) - was the exe+1552b4d crash",
         (long)(now - seen), (long)now, (unsigned long long)bucket, prio, (unsigned long long)g_spf_last[0], mx,
         ra ? (unsigned long long)(ra - (uint64_t)exe) : 0ULL, val ? (unsigned long long)(val - (uint64_t)exe) : 0ULL,
         (unsigned long long)g_spf_prio, (long)g_spf_nulls);
    seen = now;
}
static uint64_t newset_hook(uint64_t obj, uint64_t a2, uint64_t val, uint64_t a4, uint64_t a5, uint64_t a6, uint64_t a7, uint64_t a8,
                            uint64_t prio, uint64_t a10, uint64_t a11, uint64_t a12) {
    uint8_t *o = (uint8_t *)obj, *exe = (uint8_t *)GetModuleHandleA(NULL);
    uint32_t n = *(volatile uint32_t *)(o + 0x998c);
    if (n > 40 && n <= 0x4b) {
        uint32_t adj = (uint32_t)prio + (val >= (uint64_t)(exe + 0x834fb70) && val < (uint64_t)(exe + 0x83541b0) ? 0x791a : 0);
        const uint32_t *pl = (const uint32_t *)(o + 0x9860);
        int found = 0; for (uint32_t i = 0; i < n; i++) if (pl[i] == adj) { found = 1; break; }
        if (!found) {
            static volatile ULONGLONG last_log;
            ULONGLONG now = GetTickCount64();
            void *ra = __builtin_return_address(0);
            uint32_t best = adj; int redirect = 0;
            if (n >= 0x4b) {      // full: pick the nearest existing priority this address can reach (an in-range address only reaches buckets >= 0x791a)
                uint32_t off = adj - (uint32_t)prio; uint64_t bd = ~0ULL;
                for (uint32_t i = 0; i < n; i++) {
                    if (pl[i] < off) continue;
                    uint64_t d = pl[i] > adj ? pl[i] - adj : adj - pl[i];
                    if (d < bd) { bd = d; best = pl[i]; }
                }
                if (bd != ~0ULL) { prio = (prio & ~0xffffffffULL) | (uint64_t)(best - off); redirect = 1; InterlockedIncrement(&g_sguard_redirects); }
            }
            if (now - last_log >= 2000) {
                last_log = now;
                char b[760]; size_t k = 0;
                for (uint32_t i = 0; i < n && k < sizeof b - 12; i++) k += (size_t)snprintf(b + k, sizeof b - k, " %u", pl[i]);
                uintptr_t rr = (uintptr_t)ra - (uintptr_t)exe;
                xlog("settings guard: %u of 75 buckets in use, new priority %u (value at exe+%llx, caller exe+%llx, thread %lu)%s%s; priorities:%s",
                     n, adj, (unsigned long long)(val - (uint64_t)exe), (unsigned long long)rr, GetCurrentThreadId(),
                     redirect ? " - FULL, REDIRECTED to " : "", redirect ? "the nearest bucket" : "", b);
                if (redirect) xlog("settings guard: redirected to priority %u (%ld redirects so far)", best, (long)g_sguard_redirects);
            }
        }
    }
    uint64_t r = g_newset_tramp(obj, a2, val, a4, a5, a6, a7, a8, prio, a10, a11, a12);
    if (!r) {                     // no setting (the fail-soft above, or the engine's own null path): note who asked, for settings_failsoft_tick
        g_spf_ra = (uint64_t)(uintptr_t)__builtin_return_address(0); g_spf_val = val; g_spf_prio = (uint32_t)prio;
        InterlockedIncrement(&g_spf_nulls);
    }
    return r;
}
static void settings_guard_install(void) {
    static int done;
    if (done) return;
    done = 1;
    if (GetFileAttributesA("t2r-settings-guard-off.txt") != INVALID_FILE_ATTRIBUTES) { xlog("settings guard: off (t2r-settings-guard-off.txt)"); return; }
    // mov [rsp+10h], rbx; push rbp; push rsi; push rdi; push r12; push r13; push r14; push r15 (16 bytes, no rip-relative operand)
    static const uint8_t P[16] = {0x48, 0x89, 0x5C, 0x24, 0x10, 0x55, 0x56, 0x57, 0x41, 0x54, 0x41, 0x55, 0x41, 0x56, 0x41, 0x57};
    int ok = hfix_patch(0x15534F0, P, 16, (void *)newset_hook, (void **)&g_newset_tramp, "settings NewSetting");
    xlog("settings guard: NewSetting hook %s", ok ? "installed (log past 40 buckets, redirect at 75)" : "NOT installed (prologue mismatch)");
}
static void settings_probe_tick(void) {
    static uint64_t at; static int on = -1; static uint64_t chk; static uint16_t last[80]; static int have;
    static int spf_done;
    if (!spf_done) { spf_done = 1; settings_failsoft_install(); }
    settings_guard_install();
    settings_failsoft_tick();
    uint64_t now = GetTickCount64();
    if (now - at < 5000) return;
    at = now;
    if (now - chk > 15000 || on < 0) { chk = now; on = GetFileAttributesA("t2r-settings-probe.txt") != INVALID_FILE_ATTRIBUTES; }
    if (!on) return;
    uint8_t *obj = (uint8_t *)GetModuleHandleA(NULL) + 0x8d60110;
    if (IsBadReadPtr(obj + 0x9608, 0x390)) return;
    uint32_t mx = *(volatile uint32_t *)(obj + 0x9990);
    uint16_t cur[80]; int total = 0, changed = !have, np = 0;
    for (int p = 0; p < 75; p++) {
        const uint64_t *bm = (const uint64_t *)(obj + (size_t)p * 0x200);
        if (IsBadReadPtr(bm, 0x200)) { cur[p] = 0; continue; }
        int n = 0; for (int k = 0; k < 64; k++) n += __builtin_popcountll(bm[k]);
        cur[p] = (uint16_t)n; total += n; np = p + 1;
        if (cur[p] != last[p]) changed = 1;
    }
    if (!changed) return;
    char b[900]; size_t o = 0;
    for (int p = 0; p < np && o < sizeof b - 24; p++) if (cur[p]) o += (size_t)snprintf(b + o, sizeof b - o, " %d:%u", p, (unsigned)cur[p]);
    memcpy(last, cur, sizeof cur); have = 1;
    xlog("settings probe: max %u, used total %d, pools (index:used)%s", mx, total, b);
}
