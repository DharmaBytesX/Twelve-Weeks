// tools/ext/winmm_abi.h against a fake source-built winmm (this exe exports `t2r_abi`), and the legacy path
// (a module without the export). Built and run by tools/tests/test_winmm_abi.py.
//   winmm_abi_harness.exe table    VMA() through the table: FUNC / DATA / offsets / misses -> trap; SLOT hooks
//   winmm_abi_harness.exe legacy   VMA() on a module without t2r_abi = the fixed-offset formula
#include <stdint.h>
#include <stdio.h>
#include <string.h>
#include <windows.h>

static HMODULE g_winmm;
#define VMA(x) ((uintptr_t)g_winmm + ((x) - 0x180000000ULL))     // as in t2r-ext.c
#define T2R_WINMM_ABI
#include "../ext/winmm_abi.h"

static int fails;
#define CHECK(c, what) do { if (c) printf("ok   %s\n", what); else { printf("FAIL %s\n", what); fails++; } } while (0)

static int fake_lookup(void) { return 7; }
static int fake_match[16];
static uint8_t fake_peers[3 * 0x40];
static int fake_impl(int x) { return x + 1; }
static int (*volatile fake_slot)(int) = fake_impl;      // = t2r::hook::Slot<&fake_impl>::fn
static int (*fake_orig)(int);
static int fake_hook(int x) { return fake_orig(x) * 10; }
static t2r_abi_entry E[4];
static t2r_abi_table T;

__declspec(dllexport) const t2r_abi_table *t2r_abi(void) { return &T; }

int main(int argc, char **argv) {
    if (argc > 1 && !strcmp(argv[1], "legacy")) {
        g_winmm = GetModuleHandleA("kernel32.dll");
        CHECK(VMA(0x180001000ULL) == (uintptr_t)g_winmm + 0x1000, "legacy winmm (no t2r_abi): VMA = base + (x - 0x180000000)");
        CHECK(g_abi == NULL && t2r_abi_misses == 0, "legacy winmm: no table, no misses");
        return fails != 0;
    }
    E[0] = (t2r_abi_entry){0x18000A190ULL, (uint64_t)(uintptr_t)fake_lookup, 0, 1};
    E[1] = (t2r_abi_entry){0x180135388ULL, (uint64_t)(uintptr_t)fake_match, sizeof fake_match, 2};
    E[2] = (t2r_abi_entry){0x180167CC0ULL, (uint64_t)(uintptr_t)fake_peers, sizeof fake_peers, 2};
    E[3] = (t2r_abi_entry){0x18000A190ULL | T2R_ABI_SLOT_KEY, (uint64_t)(uintptr_t)&fake_slot, 0, T2R_ABI_KIND_SLOT};   // sorts last
    T = (t2r_abi_table){T2R_ABI_MAGIC, 1, 4, sizeof(t2r_abi_entry), E, 0x180000000ULL, 0, 0};
    g_winmm = GetModuleHandleA(NULL);

    CHECK(((int (*)(void))VMA(0x18000A190ULL))() == 7, "FUNC entry: the call reaches the mapped function");
    CHECK((int *)VMA(0x180135388ULL) == &fake_match[0], "DATA entry: object start");
    CHECK((int *)(VMA(0x180135388ULL) + 8) == &fake_match[2], "DATA entry: VMA(base) + offset");
    CHECK((int *)VMA(0x180135388ULL + 8) == &fake_match[2], "DATA entry: VMA(base + offset) keeps the offset");
    CHECK((uint8_t *)VMA(0x180167CC0ULL + 0x40 * 2 + 1) == &fake_peers[0x81], "DATA entry: last record of a table");
    CHECK(t2r_abi_misses == 0, "no misses for mapped addresses");

    uint8_t *t1 = (uint8_t *)VMA(0x180135388ULL + sizeof fake_match);
    CHECK(t1 == t2r_abi_trap && t1 && t1[0] == 0xCC && t1[-T2R_ABI_TRAP_BYTES / 2] == 0xCC && t1[T2R_ABI_TRAP_BYTES / 2 - 1] == 0xCC, "one past a DATA object: the 0xCC trap page");
    CHECK((uint8_t *)VMA(0x18000A191ULL) == t2r_abi_trap, "inside a FUNC (not its entry): trap (code sites need source hooks)");
    CHECK((uint8_t *)VMA(0x180001000ULL) == t2r_abi_trap, "below every entry: trap");
    CHECK(t2r_abi_misses == 3 && t2r_abi_miss[0] == 0x180135388ULL + sizeof fake_match && t2r_abi_miss[2] == 0x180001000ULL, "misses recorded in order");
    (void)VMA(0x180001000ULL);
    CHECK(t2r_abi_misses == 3, "a repeated miss is recorded once");
    CHECK(!t2r_abi_hook(0x180135388ULL, (void *)fake_hook, (void **)&fake_orig) && !fake_orig, "no SLOT row: not hooked, orig untouched");
    CHECK(t2r_abi_hook(0x18000A190ULL, (void *)fake_hook, (void **)&fake_orig) && fake_orig == fake_impl, "SLOT row: hooked, orig = the function");
    CHECK(fake_slot(4) == 50, "calls through the slot reach the hook, the hook reaches the function");
    CHECK(((int (*)(void))VMA(0x18000A190ULL))() == 7, "the FUNC entry at the same old address is unchanged");
    CHECK(t2r_abi_misses == 3, "slot lookups never count as misses");
    MEMORY_BASIC_INFORMATION mi;
    CHECK(VirtualQuery(t2r_abi_trap, &mi, sizeof mi) && mi.Protect == PAGE_READONLY, "trap page is read-only (a write faults)");
    return fails != 0;
}
