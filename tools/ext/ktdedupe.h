// R-LFYG: one physical key = one character in the chat line / rename box. Two producers push keys (gearup13.c: the low-level hook thread and
// the game thread's raw-input gate). On Windows a key the hook ate never reaches raw input; under Wine / Proton both see it ("HHeelloo cchhaatt").
// Shared per-vk record: each producer counts its pushes and stamps the time; a producer whose count is behind the other's, with the other's last
// push < KTD_WIN_MS old, is looking at the same key event: drop it (count it, do not push). A held key repeats on both streams and pairs the same
// way. Stale unmatched counts (a key only one producer saw) are cleared at the next push. Pure logic, no Win32: tools/tests/ktdedupe_harness.c.
#ifndef KTDEDUPE_H
#define KTDEDUPE_H
#include <stdint.h>
#define KTD_WIN_MS 250   // the raw gate runs once a frame: longer than a slow frame; held-key repeats pair by count, not by time
static struct { uint32_t n[2][256]; uint64_t t[2][256]; } g_ktd;   // [producer 0 = hook, 1 = raw input][vk]
static int ktd_drop(int src, int vk, uint64_t now) {   // 1 = a duplicate of what the other producer pushed: do not push; call under kt_push's lock
    int o = src ^ 1; vk &= 255;
    if (g_ktd.n[o][vk] > g_ktd.n[src][vk] && now - g_ktd.t[o][vk] < KTD_WIN_MS) { g_ktd.n[src][vk]++; return 1; }
    if (g_ktd.n[o][vk] > g_ktd.n[src][vk]) g_ktd.n[o][vk] = g_ktd.n[src][vk];   // the other's push was never seen here: forget it
    g_ktd.n[src][vk]++; g_ktd.t[src][vk] = now;
    return 0;
}
#endif
