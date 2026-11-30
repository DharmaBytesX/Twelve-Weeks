// Standalone harness for the pure container loot core (no game headers / no Windows):
//   g++ -std=c++17 -Wall -Wextra -Werror -pedantic -I mod/src/net/match
//       mod/tests/containers_core_test.cpp -o /tmp/containers_core_test && /tmp/containers_core_test
//
// Covers tools/ext/containers.c's constants, loot table, deterministic rolls / delays,
// wire, container state and follow-the-container quaternion math. The runtime module
// (containers.cpp) is checked separately; only the pure core runs here.

#include "containers-core.hpp"

#include <cmath>
#include <cstdint>
#include <cstdio>
#include <cstring>

namespace {

    using namespace net::match::containers::core;

    int fails = 0;
    void Check(bool ok, const char* what)
    {
        std::printf("%s %s\n", ok ? "ok  " : "FAIL", what);
        if (!ok)
            ++fails;
    }

    bool Near(float a, float b, float eps = 1e-4f)
    {
        return std::fabs(a - b) <= eps;
    }

    // Independent splitmix64 / roll reference. Deliberately does not call the core's Mix.
    uint64_t RefMix(uint64_t x)
    {
        x += 0x9E3779B97F4A7C15ULL;
        x = (x ^ (x >> 30)) * 0xBF58476D1CE4E5B9ULL;
        x = (x ^ (x >> 27)) * 0x94D049BB133111EBULL;
        return x ^ (x >> 31);
    }

    uint64_t RefRoll(uint32_t seed, int ci, int n, int salt)
    {
        return RefMix(((static_cast<uint64_t>(seed) << 32)
                       ^ (static_cast<uint64_t>(ci + 1) << 16)
                       ^ (static_cast<uint64_t>(n + 1) << 4))
                      ^ static_cast<uint64_t>(salt));
    }

    const char* const kRefItems[kLootN] = {
        nullptr, "alcohol", "rag", "canister", "explosive", "binding", "blade",
        "ammo-pistol", "ammo-revolver", "ammo-rifle-vepr", "ammo-shotgun",
        "ammo-rifle", "ammo-shotgun-baserri",
        "shiv", "smoke-bomb", "molotov", "health-kit", "pipe-bomb"
    };
    const uint8_t kRefCounts[kLootN] = { 0, 4, 4, 4, 4, 4, 4, 3, 2, 3, 2, 2, 2, 1, 1, 1, 1, 1 };
    const uint8_t kRefWeights[kLootN] = { 28, 4, 4, 3, 3, 3, 3, 5, 2, 3, 3, 3, 2, 9, 8, 7, 6, 4 };

    int RefLootIndex(uint32_t seed, int ci, int n)
    {
        int total = 0;
        for (int i = 0; i < kLootN; ++i)
            total += kRefWeights[i];
        int r = static_cast<int>(RefRoll(seed, ci, n, 1) % static_cast<uint64_t>(total));
        for (int i = 0; i < kLootN; ++i) {
            if (r < kRefWeights[i])
                return i;
            r -= kRefWeights[i];
        }
        return 0;
    }

    uint64_t RefDelayMs(uint32_t seed, int ci, int n)
    {
        return 1000ULL * (120ULL + RefRoll(seed, ci, n, 2) % 31ULL);
    }

    void ConstantsTests()
    {
        Check(kMsgCLOOT == 0x66 && kCL_MAX == 16 && kCL_START_MS == 8000
              && kCL_MIN_S == 120 && kCL_SPAN_S == 31, "ext constants");
        Check(kAskSeed == 0 && kSeed == 1 && kTaken == 2, "op codes");
        Check(kLootN == 18 && kEmptyLoot == 0, "loot table size / empty index");
        Check(std::strcmp(kOptIn, "t2r-container-loot.txt") == 0
              && std::strcmp(kNoHeight, "t2r-no-container-height.txt") == 0
              && std::strcmp(kNoFollow, "t2r-no-container-follow.txt") == 0,
              "sidecar names");
    }

    void WireTests()
    {
        uint8_t ask[kAskLen] = {};
        EncodeAsk(ask);
        Check(ask[0] == kAskSeed, "ask encodes one op byte");

        uint8_t seed[kSeedLen] = {};
        EncodeSeed(0x12345678u, seed);
        Check(seed[0] == kSeed && seed[1] == 0x78 && seed[2] == 0x56
              && seed[3] == 0x34 && seed[4] == 0x12, "seed encodes u32 little-endian");

        uint8_t taken[kTakenLen] = {};
        EncodeTaken(3, 7, taken);
        Check(taken[0] == kTaken && taken[1] == 3 && taken[2] == 7,
              "taken encodes [op][container][roll]");

        Wire w{};
        Check(Decode(ask, sizeof ask, w) && w.op == kAskSeed && w.seed == 0
              && w.ci == 0 && w.roll == 0, "decode ask");
        Check(Decode(seed, sizeof seed, w) && w.op == kSeed && w.seed == 0x12345678u,
              "decode seed");
        Check(Decode(taken, sizeof taken, w) && w.op == kTaken && w.ci == 3
              && w.roll == 7, "decode taken");

        // ext accepts any trailing bytes after a complete message.
        uint8_t padded[kSeedLen + 1] = {};
        std::memcpy(padded, seed, kSeedLen);
        padded[kSeedLen] = 0xaa;
        Check(Decode(padded, sizeof padded, w) && w.op == kSeed && w.seed == 0x12345678u,
              "decode ignores trailing bytes");

        uint8_t zero[kSeedLen] = {};
        EncodeSeed(0u, zero);
        Check(Decode(zero, sizeof zero, w) && w.op == kSeed && w.seed == 0,
              "seed 0 decodes (the owner ignores it)");

        // Legacy / truncated frames and bad ops never reach the owner.
        Check(!Decode(nullptr, kAskLen, w), "decode rejects null");
        Check(!Decode(ask, 0, w), "decode rejects an empty frame");
        Check(!Decode(seed, kSeedLen - 1, w), "decode rejects a short seed frame");
        Check(!Decode(taken, kTakenLen - 1, w), "decode rejects a short taken frame");
        uint8_t bad[kTakenLen] = {};
        bad[0] = 3;
        Check(!Decode(bad, sizeof bad, w), "decode rejects an unknown op");
        bad[0] = 0xff;
        Check(!Decode(bad, sizeof bad, w), "decode rejects op 0xff");

        Wire full{ kSeed, 0xaabbccddu, 4, 9 };
        uint8_t outSeed[kSeedLen] = {};
        uint8_t outTaken[kTakenLen] = {};
        EncodeSeed(full, outSeed);
        EncodeTaken(full, outTaken);
        Check(outSeed[1] == 0xdd && outTaken[1] == 4 && outTaken[2] == 9,
              "Wire overloads encode the same frames");
    }

    void LootTests()
    {
        int sum = 0;
        bool exact = true;
        for (int i = 0; i < kLootN; ++i) {
            sum += kLoot[i].weight;
            const Loot& l = LootAt(i);
            const bool sameItem = (kRefItems[i] == nullptr && l.item == nullptr)
                               || (kRefItems[i] != nullptr && l.item != nullptr
                                   && std::strcmp(l.item, kRefItems[i]) == 0);
            exact = exact && sameItem && l.count == kRefCounts[i]
                    && l.weight == kRefWeights[i];
        }
        Check(sum == 100, "loot weights sum to 100");
        Check(exact, "loot table matches ext item / count / weight exactly");
        Check(LootAt(kLootN).item == nullptr && LootAt(-1).item == nullptr,
              "LootAt clamps out-of-range indices to the empty entry");
    }

    void RollDelayTests()
    {
        Check(Mix(0ULL) == 0xe220a8397b1dcdafULL
              && Mix(1ULL) == 0x910a2dec89025cc1ULL
              && Mix(0x0123456789abcdefULL) == 0x157a3807a48faa9dULL,
              "splitmix64 finaliser matches reference vectors");

        const uint32_t seed = 0x00C0FFEEu;
        struct Expect { int ci, n, index; uint64_t delay; };
        const Expect kExpect[] = {
            { 0, 0, 14, 133000 }, { 0, 1, 11, 127000 }, { 0, 2, 15, 128000 },
            { 0, 3, 15, 145000 }, { 0, 4, 14, 127000 }, { 0, 5,  8, 143000 },
            { 1, 0, 15, 137000 }, { 1, 1, 15, 145000 }, { 1, 2, 14, 122000 },
            { 1, 3, 10, 135000 }, { 1, 4, 16, 149000 }, { 1, 5,  6, 126000 },
            { 2, 0,  6, 122000 }, { 2, 1,  0, 141000 }, { 2, 2,  5, 134000 },
            { 2, 3,  0, 120000 }, { 2, 4, 15, 143000 }, { 2, 5, 10, 130000 },
            { 3, 0, 12, 135000 }, { 3, 1, 14, 144000 }, { 3, 2,  8, 128000 },
            { 3, 3, 13, 145000 }, { 3, 4,  5, 137000 }, { 3, 5, 15, 137000 },
        };
        bool all = true;
        for (const Expect& e : kExpect) {
            const int li = LootIndex(seed, e.ci, e.n);
            const uint64_t d = DelayMs(seed, e.ci, e.n);
            all = all && li == e.index && d == e.delay
                  && li == RefLootIndex(seed, e.ci, e.n)
                  && d == RefDelayMs(seed, e.ci, e.n)
                  && RollSeed(seed, e.ci, e.n, 1) == RefRoll(seed, e.ci, e.n, 1)
                  && RollSeed(seed, e.ci, e.n, 2) == RefRoll(seed, e.ci, e.n, 2);
        }
        Check(all, "known-seed rolls / delays match independent recomputation");
        Check(RollSeed(seed, 7, 9, 3) == RefRoll(seed, 7, 9, 3), "RollSeed salt 3");

        bool range = true;
        for (int ci = 0; ci < kCL_MAX; ++ci) {
            for (int n = 0; n < 64; ++n) {
                const uint64_t d = DelayMs(seed, ci, n);
                range = range && d >= 120000ULL && d <= 150000ULL && d % 1000ULL == 0;
            }
        }
        Check(range, "delay stays in 120000..150000 ms, whole seconds");

        Check(EmptyRoll(seed, 2, 1) && EmptyRoll(seed, 2, 3)
              && !EmptyRoll(seed, 0, 0), "EmptyRoll tracks the empty table entry");
        int empties = 0, loaded = 0;
        for (int n = 0; n < 100; ++n) {
            if (EmptyRoll(seed, 5, n)) ++empties;
            else ++loaded;
        }
        Check(empties > 0 && loaded > 0, "100 rolls produce both empty and loaded results");
    }

    void StateTests()
    {
        const uint32_t seed = 0x00C0FFEEu;
        ContainerState c;
        Check(c.st == kWait && c.rolls == 0 && c.taken == -1 && c.due == 0
              && c.spawned_ms == 0 && c.fails == 0, "container state defaults");

        c.due = kCL_START_MS;
        Check(!RollReady(c, kCL_START_MS - 1) && RollReady(c, kCL_START_MS),
              "first roll waits for the start delay");
        c.fails = kFailMax;
        Check(!RollReady(c, kCL_START_MS + 1), "three failed spawns stop rolls");
        c.fails = 0;

        const uint64_t now = 100000;
        NoteTaken(c, 5, now, seed, 2);
        Check(c.st == kCool && c.taken == 5 && c.due == now + DelayMs(seed, 2, 5),
              "NoteTaken cools the container for the full delay");
        Check(!RollReady(c, c.due + 1) && !CoolElapsed(c, c.due - 1)
              && CoolElapsed(c, c.due), "cool state needs the owner to promote it to wait");
        c.st = kWait;
        Check(RollReady(c, c.due) && !RollReady(c, c.due - 1),
              "respawn is ready exactly at the due time");

        Check(ShouldSkipTakenRoll(c, 4) && ShouldSkipTakenRoll(c, 5)
              && !ShouldSkipTakenRoll(c, 6), "skip rolls at or below the reported taken roll");
        NoteTaken(c, 2, now + 1000, seed, 2);
        Check(c.taken == 5, "a lower reported roll never lowers taken");
        c.rolls = 6;                                   // the owner advanced past roll 5
        Check(!ShouldSkipTakenRoll(c, c.rolls), "the next unreported roll still spawns");
    }

    void FollowTests()
    {
        const float s = std::sqrt(0.5f);
        float out[3] = {};

        const float qId[4] = { 0.0f, 0.0f, 0.0f, 1.0f };
        const float v[3] = { 1.0f, -2.0f, 3.0f };
        QuatRotate(qId, v, out);
        Check(Near(out[0], v[0]) && Near(out[1], v[1]) && Near(out[2], v[2]),
              "identity quaternion leaves a vector unchanged");

        const float qz[4] = { 0.0f, 0.0f, s, s };
        const float px[3] = { 1.0f, 0.0f, 0.0f };
        QuatRotate(qz, px, out);
        Check(Near(out[0], 0.0f) && Near(out[1], 1.0f) && Near(out[2], 0.0f),
              "90 degrees about +Z maps +X to +Y");
        const float qx[4] = { s, 0.0f, 0.0f, s };
        const float py[3] = { 0.0f, 1.0f, 0.0f };
        QuatRotate(qx, py, out);
        Check(Near(out[0], 0.0f) && Near(out[1], 0.0f) && Near(out[2], 1.0f),
              "90 degrees about +X maps +Y to +Z");

        const float p0[3] = { 4.0f, 5.0f, 6.0f };
        // Joint words are pos xyzw then quat xyzw: p[3] is the ignored pos w.
        const float jClosed[8] = { 1.0f, 2.0f, 3.0f, 1.0f, 0.0f, 0.0f, 0.0f, 1.0f };
        float m = FollowTarget(jClosed, jClosed, p0, out);
        Check(Near(m, 0.0f) && Near(out[0], p0[0]) && Near(out[1], p0[1])
              && Near(out[2], p0[2]), "closed joint pose leaves the pickup at p0");

        const float jTurn0[8] = { 0.0f, 0.0f, 0.0f, 1.0f, 0.0f, 0.0f, 0.0f, 1.0f };
        const float jTurn[8]  = { 0.0f, 0.0f, 0.0f, 1.0f, 0.0f, 0.0f, s, s };
        const float pr[3] = { 1.0f, 0.0f, 0.0f };
        m = FollowTarget(jTurn0, jTurn, pr, out);
        Check(Near(out[0], 0.0f) && Near(out[1], 1.0f) && Near(out[2], 0.0f)
              && Near(m, std::sqrt(2.0f)), "90-degree follow about the joint carries the pickup");

        const float jOff0[8] = { 1.0f, 0.0f, 0.0f, 1.0f, 0.0f, 0.0f, 0.0f, 1.0f };
        const float jOff[8]  = { 1.0f, 0.0f, 0.0f, 1.0f, 0.0f, 0.0f, s, s };
        const float po[3] = { 2.0f, 0.0f, 0.0f };
        m = FollowTarget(jOff0, jOff, po, out);
        Check(Near(out[0], 1.0f) && Near(out[1], 1.0f) && Near(out[2], 0.0f)
              && Near(m, std::sqrt(2.0f)), "follow rotates about an offset pivot");

        const float jMoved[8] = { 1.0f, 0.0f, 0.0f, 1.0f, 0.0f, 0.0f, 0.0f, 1.0f };
        m = FollowTarget(jTurn0, jMoved, p0, out);
        Check(Near(out[0], p0[0] + 1.0f) && Near(out[1], p0[1])
              && Near(out[2], p0[2]) && Near(m, 1.0f),
              "follow tracks a pure translation of the joint");

        // The core does not validate joint words; that is the owner's / test's job.
        const float jNaN[8] = { 0.0f, 0.0f, 0.0f, 1.0f, 0.0f, 0.0f, 0.0f,
                                std::nanf("") };
        FollowTarget(jNaN, jNaN, p0, out);
        Check(std::isnan(out[0]) || std::isnan(out[1]) || std::isnan(out[2]),
              "core passes NaN through (owner validates finite joints)");
    }

}   // namespace

int main()
{
    ConstantsTests();
    WireTests();
    LootTests();
    RollDelayTests();
    StateTests();
    FollowTests();
    if (fails) {
        std::printf("%d containers core checks FAILED\n", fails);
        return 1;
    }
    std::printf("containers core: all checks passed\n");
    return 0;
}
