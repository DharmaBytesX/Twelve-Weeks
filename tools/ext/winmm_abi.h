// winmm address table client (re/winmm-source-build.md, part 2). Opt-in: build t2r-ext.c with -DT2R_WINMM_ABI.
//
// The ext names winmm functions and globals by their address in the byte-patched v1.08 winmm (VMA(0x18...), base
// 0x180000000). A winmm built from source (winmm/src/loader/t2r-abi.cpp) exports `t2r_abi`, a table sorted by that
// old address; with T2R_WINMM_ABI, VMA() looks every address up there, so the same ext source runs on both DLLs:
//   * legacy winmm (no `t2r_abi` export): VMA() = the old fixed-offset formula, nothing changes;
//   * source winmm: a mapped address gives the symbol's address in that image (offsets inside a DATA object kept);
//     an unmapped address gives the middle of a read-only 64 KiB run of 0xCC bytes (t2r_abi_trap), so a byte check fails (the ext's
//     hook_fail path turns that feature off), a call traps (int3) and a write faults, instead of acting on whatever
//     code happens to sit at the old offset. t2r_abi_misses / t2r_abi_miss[] list them for the log.
#ifndef T2R_WINMM_ABI_H
#define T2R_WINMM_ABI_H
#ifdef T2R_WINMM_ABI

#include <stdint.h>
#include <string.h>
#include <windows.h>

typedef struct { uint64_t old_vma, addr; uint32_t old_size, kind; } t2r_abi_entry;      // = t2r::abi::Entry (24 bytes)
typedef struct {
    uint32_t magic, version, count, entry_size;
    const t2r_abi_entry *entries;
    uint64_t old_base, stub_pool, stub_size;
} t2r_abi_table;                                                                        // = t2r::abi::Table (48 bytes)
_Static_assert(sizeof(t2r_abi_entry) == 24, "t2r_abi entry layout (winmm/src/loader/t2r-abi.hpp)");
_Static_assert(sizeof(t2r_abi_table) == 48, "t2r_abi table layout (winmm/src/loader/t2r-abi.hpp)");

#define T2R_ABI_MAGIC 0x41523254u          // 'T2RA'
#define T2R_ABI_TRAP_BYTES 0x10000

static const t2r_abi_table *g_abi;         // NULL: legacy winmm
static volatile LONG g_abi_state;          // 0 not looked up, 1 looked up
static uint8_t *t2r_abi_trap;
static volatile LONG t2r_abi_misses;
#define T2R_ABI_MISS_MAX 256
static uint64_t t2r_abi_miss[T2R_ABI_MISS_MAX];   // first unmapped old addresses (in order of first use)

static void t2r_abi_init(uintptr_t winmm) {
    if (!winmm) return;                    // before the ext found winmm: try again on the next VMA()
    typedef const t2r_abi_table *(*abi_fn)(void);
    abi_fn f = (abi_fn)(void *)GetProcAddress((HMODULE)winmm, "t2r_abi");
    const t2r_abi_table *t = f ? f() : NULL;
    if (t && (t->magic != T2R_ABI_MAGIC || t->version != 1 || t->entry_size != sizeof(t2r_abi_entry))) t = NULL;
    if (t) {
        uint8_t *p = (uint8_t *)VirtualAlloc(NULL, T2R_ABI_TRAP_BYTES, MEM_RESERVE | MEM_COMMIT, PAGE_READWRITE);
        DWORD old;
        if (p) { memset(p, 0xCC, T2R_ABI_TRAP_BYTES); VirtualProtect(p, T2R_ABI_TRAP_BYTES, PAGE_READONLY, &old); }
        t2r_abi_trap = p ? p + T2R_ABI_TRAP_BYTES / 2 : NULL;   // the middle: byte checks also read in front of a site (c - 5, cmp[-2])
    }
    g_abi = t;
    InterlockedExchange(&g_abi_state, 1);
}

// each first miss -> one line in t2r-abi-miss.log (game folder): old address + the ext code that asked (RVA in t2r-ext.dll)
static void t2r_abi_log_miss(uint64_t old, void *ra) {
    HMODULE self = NULL;
    GetModuleHandleExA(GET_MODULE_HANDLE_EX_FLAG_FROM_ADDRESS | GET_MODULE_HANDLE_EX_FLAG_UNCHANGED_REFCOUNT, (LPCSTR)(void *)t2r_abi_log_miss, &self);
    char line[96];
    int n = wsprintfA(line, "miss 0x%08X%08X from t2r-ext+0x%X\r\n", (unsigned)(old >> 32), (unsigned)old,
                      (unsigned)((uintptr_t)ra - (uintptr_t)self));
    HANDLE h = CreateFileA("t2r-abi-miss.log", FILE_APPEND_DATA, FILE_SHARE_READ | FILE_SHARE_WRITE, NULL, OPEN_ALWAYS, FILE_ATTRIBUTE_NORMAL, NULL);
    if (h != INVALID_HANDLE_VALUE) { DWORD w; WriteFile(h, line, (DWORD)n, &w, NULL); CloseHandle(h); }
}
__attribute__((noinline)) static uintptr_t t2r_vma(uintptr_t winmm, uint64_t old) {
    if (!g_abi_state) t2r_abi_init(winmm);
    const t2r_abi_table *t = g_abi;
    if (!t) return winmm + (uintptr_t)(old - 0x180000000ULL);          // legacy winmm: its own fixed addresses
    uint32_t lo = 0, hi = t->count;                                    // first entry above old
    while (lo < hi) { uint32_t mid = (lo + hi) / 2; if (t->entries[mid].old_vma <= old) lo = mid + 1; else hi = mid; }
    if (lo) {
        const t2r_abi_entry *e = &t->entries[lo - 1];
        if (old - e->old_vma < (e->old_size ? e->old_size : 1)) return (uintptr_t)(e->addr + (old - e->old_vma));
    }
    for (LONG i = 0, n = t2r_abi_misses < T2R_ABI_MISS_MAX ? t2r_abi_misses : T2R_ABI_MISS_MAX; i < n; i++)
        if (t2r_abi_miss[i] == old) return (uintptr_t)t2r_abi_trap;
    LONG k = InterlockedIncrement(&t2r_abi_misses) - 1;
    if (k < T2R_ABI_MISS_MAX) { t2r_abi_miss[k] = old; t2r_abi_log_miss(old, __builtin_return_address(0)); }
    return (uintptr_t)t2r_abi_trap;
}

// A function the ext hooks at its entry: a source winmm calls it through a pointer, published as a kSlot entry
// (winmm/src/loader/t2r-hook.hpp) under old | T2R_ABI_SLOT_KEY. Swap in `hook`; *orig gets the pointer's old value,
// the function itself, which the hook calls the way it called the prologue trampoline on the byte-patched winmm.
// 1 = hooked; 0 = no slot (legacy winmm, or no SLOT row for `old`): the caller goes on with its byte-patch path.
#define T2R_ABI_SLOT_KEY 0x8000000000000000ULL
#define T2R_ABI_KIND_SLOT 3u
// The hook slot of `old`, or NULL (legacy winmm, or no SLOT row). A caller that checks a prologue before hooking
// skips that check when this is not NULL: a source winmm's entry bytes are not v1.08's.
static void *volatile *t2r_abi_slot_at(uintptr_t winmm, uint64_t old) {
    if (!g_abi_state) t2r_abi_init(winmm);
    const t2r_abi_table *t = g_abi;
    if (!t) return NULL;
    uint64_t key = old | T2R_ABI_SLOT_KEY;
    uint32_t lo = 0, hi = t->count;
    while (lo < hi) { uint32_t mid = (lo + hi) / 2; if (t->entries[mid].old_vma < key) lo = mid + 1; else hi = mid; }
    if (lo >= t->count || t->entries[lo].old_vma != key || t->entries[lo].kind != T2R_ABI_KIND_SLOT) return NULL;
    return (void *volatile *)(uintptr_t)t->entries[lo].addr;
}
#define t2r_abi_has_slot(old) (t2r_abi_slot_at((uintptr_t)g_winmm, (old)) != NULL)
// 1 = a winmm built from source (it has the table): code the ext used to read out of v1.08 instructions is a function or
// a variable there, looked up by its old address like any other entry
static int t2r_abi_source_at(uintptr_t winmm) { if (!g_abi_state) t2r_abi_init(winmm); return g_abi != NULL; }
#define t2r_abi_source() t2r_abi_source_at((uintptr_t)g_winmm)
static int t2r_abi_hook_at(uintptr_t winmm, uint64_t old, void *hook, void **orig) {
    void *volatile *slot = hook ? t2r_abi_slot_at(winmm, old) : NULL;
    if (!slot) return 0;
    if (orig) *orig = *slot;                       // published before the swap: the hook may run at once on another thread
    InterlockedExchangePointer((PVOID volatile *)slot, hook);
    return 1;
}
#define t2r_abi_hook(old, hook, orig) t2r_abi_hook_at((uintptr_t)g_winmm, (old), (hook), (orig))

#undef VMA
#define VMA(x) t2r_vma((uintptr_t)g_winmm, (uint64_t)(x))

#else
#define t2r_abi_hook(old, hook, orig) ((void)(old), (void)(hook), (void)(orig), 0)   // legacy-only build: always the byte-patch path
#define t2r_abi_has_slot(old) ((void)(old), 0)
#define t2r_abi_source() 0
#endif
#endif
