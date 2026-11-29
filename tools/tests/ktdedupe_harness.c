// Offline check of tools/ext/ktdedupe.h (R-LFYG: one key press = one character on Windows and Wine)
#include <stdio.h>
#include "../ext/ktdedupe.h"
static int fails;
#define CHECK(c, what) do { if (!(c)) { printf("FAIL %s\n", what); fails++; } else printf("ok   %s\n", what); } while (0)
int main(void) {
    int pushed = 0;
    // Wine: hook then raw for the same key -> one char
    pushed += !ktd_drop(0, 'H', 1000); pushed += !ktd_drop(1, 'H', 1030);
    CHECK(pushed == 1, "wine: hook + raw of one key = 1 push");
    // Wine, raw first
    pushed = 0; pushed += !ktd_drop(1, 'E', 2000); pushed += !ktd_drop(0, 'E', 2005);
    CHECK(pushed == 1, "wine: raw + hook of one key = 1 push");
    // Windows: hook only, three presses
    pushed = 0; for (int i = 0; i < 3; i++) pushed += !ktd_drop(0, 'L', 3000 + i * 400);
    CHECK(pushed == 3, "windows: hook-only presses all pass");
    // Windows: raw catches a key the hook missed, long after earlier hook pushes
    CHECK(!ktd_drop(1, 'L', 9000), "windows: raw-only key after stale hook counts passes");
    // double letter typed fast on Wine: LL = 2 pushes
    pushed = 0; pushed += !ktd_drop(0, 'O', 10000); pushed += !ktd_drop(1, 'O', 10010);
    pushed += !ktd_drop(0, 'O', 10100); pushed += !ktd_drop(1, 'O', 10110);
    CHECK(pushed == 2, "wine: two quick presses of one key = 2 pushes");
    // held key repeats on both streams
    pushed = 0; for (int i = 0; i < 5; i++) { pushed += !ktd_drop(0, 'A', 20000 + i * 33); pushed += !ktd_drop(1, 'A', 20010 + i * 33); }
    CHECK(pushed == 5, "wine: held key, 5 repeats = 5 pushes");
    // raw lags the hook by a lot (slow frame), still inside window
    pushed = 0; pushed += !ktd_drop(0, 'B', 30000); pushed += !ktd_drop(1, 'B', 30200);
    CHECK(pushed == 1, "wine: raw 200 ms late = 1 push");
    // different keys never dedupe each other
    pushed = 0; pushed += !ktd_drop(0, 'C', 40000); pushed += !ktd_drop(1, 'D', 40001);
    CHECK(pushed == 2, "different vk = 2 pushes");
    return fails ? 1 : 0;
}
