// Standalone C++17 test for engine::ktdedupe::KtDedupe (build-202 ktdedupe.h).
#include "engine/ktdedupe-core.hpp"

#include <cstdio>

int main()
{
    int fails = 0;
    auto Check = [&](bool ok, const char* what) {
        std::printf("%s %s\n", ok ? "ok  " : "FAIL", what);
        if (!ok) ++fails;
    };

    engine::ktdedupe::KtDedupe d;
    // src 0 (hook) sees a key first; src 1 (raw) sees the same key <250 ms.
    Check(!d.Drop(0, 'A', 1000), "first producer is kept");
    Check(d.Drop(1, 'A', 1000 + 10), "second producer <250 ms is a duplicate");
    Check(!d.Drop(1, 'B', 1000 + 10), "a different key is kept");
    // held-key repeats pair by count.
    Check(!d.Drop(0, 'A', 1000 + 400), "hook repeat kept when other is stale");
    Check(d.Drop(1, 'A', 1000 + 410), "raw repeat pairs with hook repeat");
    // stale unmatched count cleared.
    Check(!d.Drop(1, 'C', 5000), "unmatched other count is forgotten");
    // >250 ms window: not a duplicate.
    Check(!d.Drop(1, 'A', 10000), "same key >250 ms later is kept");
    d.Reset();
    Check(!d.Drop(1, 'A', 1), "Reset clears state");

    if (fails) { std::printf("%d ktdedupe checks FAILED\n", fails); return 1; }
    std::printf("ktdedupe core: all checks passed\n");
    return 0;
}
