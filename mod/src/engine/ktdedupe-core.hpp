#pragma once

#include <cstdint>

// build-202 ktdedupe.h (R-LFYG): one physical key = one character. Two
// producers push keys (low-level hook src=0, game-thread raw-input src=1).
// On Windows a key the hook ate never reaches raw input; under Wine/Proton
// both see it. Shared per-vk record; a producer behind the other's count
// with the other's last push < kKtWinMs old is the same event -> drop.
// Pure C++17; no Win32.
namespace engine::ktdedupe {

    inline constexpr uint64_t kKtWinMs = 250;   // raw gate runs once a frame

    struct KtDedupe {
        uint32_t n[2][256]{};
        uint64_t t[2][256]{};

        // 1 = duplicate of what the other producer pushed: do not push.
        bool Drop(int src, int vk, uint64_t now) noexcept
        {
            const int o = src ^ 1;
            vk &= 255;
            if (n[o][vk] > n[src][vk] && now - t[o][vk] < kKtWinMs) {
                n[src][vk]++;
                return true;
            }
            if (n[o][vk] > n[src][vk]) n[o][vk] = n[src][vk];
            n[src][vk]++;
            t[src][vk] = now;
            return false;
        }

        void Reset() noexcept { *this = KtDedupe{}; }
    };

} // namespace engine::ktdedupe
