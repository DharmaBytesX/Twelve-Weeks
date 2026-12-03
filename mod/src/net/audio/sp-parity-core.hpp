#pragma once

#include <cmath>
#include <cstddef>
#include <cstdint>
#include <cstring>
#include <initializer_list>

// Pure rules for tools/ext/sp_parity.c. No Windows, engine, file, clock, PCM or
// network calls live here: the native owner supplies the config pointers,
// sidecars, positions, handles and a slot writer. mod/tests/sp_parity_core_test.cpp
// exercises these rules without the game.

namespace net::audio::sp_parity::core {

    inline constexpr std::size_t  kPeers         = 8;
    inline constexpr std::size_t  kPrefixOff     = 0x10;   // mesh-audio-config +0x10 = name prefix ptr
    inline constexpr std::size_t  kEcCfg         = 0x218;  // EffectControl config pointers
    inline constexpr std::size_t  kEcTypes       = 0x2b8;  // EffectControl config types
    inline constexpr std::size_t  kEcCount       = 0x308;  // config count (<= 20)
    inline constexpr std::size_t  kCfgSize       = 0x90;
    inline constexpr std::size_t  kMaxConfigs    = 20;
    inline constexpr std::size_t  kPoolSlots     = 24;
    inline constexpr uint64_t     kFileMs        = 2000;
    inline constexpr uint64_t     kTickMs        = 250;
    inline constexpr int          kAgiWindow     = 8;
    inline constexpr uint64_t     kAgiSampleAgeMs = 600;
    inline constexpr uint64_t     kAgiHoldMs     = 600;
    inline constexpr float        kSprintMaxMps  = 15.0f;
    inline constexpr float        kEffortRangeM  = 20.0f;
    inline constexpr float        kEffortRangeMaxM = 1000.0f;
    inline constexpr std::size_t  kCensusRing    = 512;
    inline constexpr std::size_t  kCensusDedupe  = 2048;
    inline constexpr std::size_t  kCensusLineCap = 1500;
    inline constexpr std::size_t  kCameraLineCap = 1200;
    inline constexpr std::size_t  kReloadMax     = 128;
    inline constexpr uint64_t     kBpEffect      = 0x0f65d48cdf39b41bULL;   // fnv64("bp-effect")

    constexpr uint64_t Fnv64(const char* s) noexcept
    {
        uint64_t h = 0xCBF29CE484222325ULL;
        if (!s)
            return h;
        while (*s)
            h = 0x100000001B3ULL * (h ^ static_cast<unsigned char>(*s++));
        return h;
    }

    // A config's prefix is a NUL-terminated char* at +0x10. whole=false is the
    // ext's "starts with" test; whole=true is the exact name test used for
    // "mlb-" and "abby-".
    inline bool PrefixIs(const uint8_t* cfg, const char* want, bool whole) noexcept
    {
        if (!cfg || !want)
            return false;
        const char* p = *reinterpret_cast<const char* const*>(cfg + kPrefixOff);
        if (!p)
            return false;
        std::size_t n = 0;
        while (want[n])
            ++n;
        for (std::size_t i = 0; i < n; ++i)
            if (p[i] != want[i])
                return false;
        return !whole || p[n] == 0;
    }

    // The private copy keeps the mesh SID / category and every other byte; only
    // the prefix pointer is rewritten by the owner after the copy.
    inline bool CopyNeedsRefresh(const uint8_t* orig, const uint8_t* copy) noexcept
    {
        if (!orig || !copy)
            return false;
        for (std::size_t i = 0; i < kCfgSize; ++i) {
            if (i >= kPrefixOff && i < kPrefixOff + sizeof(const char*))
                continue;
            if (orig[i] != copy[i])
                return true;
        }
        return false;
    }

    inline bool WantsMlb(const uint8_t* cfg, std::uint32_t) noexcept
    {
        return PrefixIs(cfg, "mlb-", true);
    }

    inline bool WantsBag(const uint8_t* cfg, std::uint32_t type) noexcept
    {
        return type == 3 && PrefixIs(cfg, "backpack-", false);
    }

    inline bool WantsFoley(const uint8_t* cfg, std::uint32_t type) noexcept
    {
        return type != 3 && PrefixIs(cfg, "mlb-", true);
    }

    struct ConfigPool {
        const char*  prefix = nullptr;
        int          n = 0;
        const uint8_t* orig[kPoolSlots] = {};
        alignas(16) uint8_t copy[kPoolSlots][kCfgSize] = {};
    };

    struct ConfigSlotView {
        uint8_t**         slots = nullptr;       // ec + 0x218
        const uint32_t*   types = nullptr;       // ec + 0x2b8
        std::uint32_t     count = 0;             // ec + 0x308
    };

    // Swap exactly the matching config pointers. `writeSlot` owns the atomic /
    // VirtualQuery-checked write. restore=true only writes slots this pool owns;
    // otherwise a foreign config is never touched and a changed original is
    // refreshed in place before its copy is reused.
    template<class WriteSlot>
    int SwapConfigSlots(ConfigPool& pool, const ConfigSlotView& ec, bool restore,
                        bool (*want)(const uint8_t*, std::uint32_t),
                        WriteSlot&& writeSlot) noexcept
    {
        if (!ec.slots || !want || ec.count > kMaxConfigs)
            return 0;
        int swaps = 0;
        for (std::uint32_t i = 0; i < ec.count; ++i) {
            uint8_t** slot = &ec.slots[i];
            if (!*slot)
                continue;
            const uint8_t* cfg = *reinterpret_cast<const uint8_t* const*>(slot);
            if (!cfg)
                continue;

            int owned = -1;
            for (int k = 0; k < pool.n; ++k)
                if (cfg == pool.orig[k] || cfg == pool.copy[k]) {
                    owned = k;
                    break;
                }
            if (restore) {
                if (owned >= 0) {
                    writeSlot(slot, const_cast<uint8_t*>(pool.orig[owned]));
                    ++swaps;
                }
                continue;
            }
            if (owned >= 0)
                continue;                       // idempotent: never re-swap our own slot
            const uint32_t type = ec.types ? ec.types[i] : 0;
            if (!want(cfg, type))
                continue;

            int k = -1;
            for (int j = 0; j < pool.n; ++j)
                if (pool.orig[j] == cfg) { k = j; break; }
            if (k < 0) {
                if (pool.n >= static_cast<int>(kPoolSlots))
                    continue;
                k = pool.n++;
                pool.orig[k] = cfg;
                std::memcpy(pool.copy[k], cfg, kCfgSize);
            } else if (CopyNeedsRefresh(pool.orig[k], pool.copy[k])) {
                std::memcpy(pool.copy[k], cfg, kCfgSize);
            }
            // The ext rewrites the private copy's prefix pointer on BOTH paths
            // (fresh copy and DC-reload refresh) before publishing the slot.
            // Do it here so every owner gets the same bytes; CopyNeedsRefresh
            // ignores [0x10,0x18), so this does not disturb refresh detection.
            std::memcpy(pool.copy[k] + kPrefixOff, &pool.prefix, sizeof pool.prefix);
            writeSlot(slot, pool.copy[k]);
            ++swaps;
        }
        return swaps;
    }

    struct SprintTracker {
        uint64_t h = 0;
        uint64_t sprintUntil = 0;
        uint64_t t[kAgiWindow] = {};
        float    x[kAgiWindow] = {};
        float    z[kAgiWindow] = {};
        int      n = 0;
        int      head = 0;
    };

    // 250 ms samples: compare the newest sample with the newest one at least
    // 600 ms old. A detected sprint holds for another 600 ms so a single odd
    // sample does not flicker the quiet state.
    inline bool ObserveSprint(SprintTracker& st, uint64_t handle, uint64_t nowMs,
                              float x, float z, float threshold) noexcept
    {
        if (st.h != handle) {
            st = SprintTracker{};
            st.h = handle;
        }
        const int cur = st.head;
        st.t[cur] = nowMs;
        st.x[cur] = x;
        st.z[cur] = z;
        st.head = (cur + 1) % kAgiWindow;
        if (st.n < kAgiWindow)
            ++st.n;

        bool active = nowMs < st.sprintUntil;
        for (int k = 1; k < st.n; ++k) {
            const int i = (st.head + kAgiWindow - k) % kAgiWindow;
            if (st.t[i] == 0 || nowMs < st.t[i] || nowMs - st.t[i] < kAgiSampleAgeMs)
                continue;
            const float dt = static_cast<float>(nowMs - st.t[i]) * 0.001f;
            if (dt <= 0.0f)
                continue;
            const float dx = st.x[cur] - st.x[i], dz = st.z[cur] - st.z[i];
            const float v = std::sqrt(dx * dx + dz * dz) / dt;
            if (v > threshold && v < kSprintMaxMps)
                st.sprintUntil = nowMs + kAgiHoldMs;
            break;                              // the ext uses the NEWEST old sample only
        }
        return nowMs < st.sprintUntil || active;
    }

    struct AgilityDecision {
        bool quiet = false;
        bool soft  = false;
    };

    inline AgilityDecision DecideAgility(int level, bool sprintActive,
                                         bool sprintAudibleOptOut,
                                         bool fxDropAvailable) noexcept
    {
        AgilityDecision d;
        d.quiet = level >= 2 && (!sprintAudibleOptOut || !sprintActive);
        d.soft = d.quiet && fxDropAvailable;
        return d;
    }

    enum class FxKind : uint8_t { kOther, kFoot, kGear, kTouch, kWeapon };

    inline FxKind ClassifyFx(uint64_t type) noexcept
    {
        if (type == Fnv64("foot-effect"))              return FxKind::kFoot;
        if (type == Fnv64("gear-effect-upper")
            || type == Fnv64("gear-effect-lower"))     return FxKind::kGear;
        if (type == Fnv64("hand-effect-left")
            || type == Fnv64("hand-effect-right")
            || type == Fnv64("arm-effect-left")
            || type == Fnv64("arm-effect-right")
            || type == Fnv64("body-impact-effect"))    return FxKind::kTouch;
        if (type == Fnv64("weapon-effect"))            return FxKind::kWeapon;
        return FxKind::kOther;
    }

    struct FireDropInput {
        uint64_t type = 0;
        uint64_t name = 0;                      // cfxe "name" pair (foot / gear)
        uint64_t suffix = 0;                    // cfxe "suffix" pair (weapon)
        bool quiet = false;
        bool soft = false;
        bool deadOrDowned = false;
        bool sidearmKeep = false;               // one of the six pistol draw / holster names
    };

    inline bool IsWeaponTouchSuffix(uint64_t suffix) noexcept
    {
        return suffix == Fnv64("wpn-pat") || suffix == Fnv64("wpn-lift")
            || suffix == Fnv64("wpn-grab") || suffix == Fnv64("wpn-brush")
            || suffix == Fnv64("prone-wpn-pat") || suffix == Fnv64("pat");
    }

    inline bool ShouldDropFx(const FireDropInput& in) noexcept
    {
        if (!in.quiet || !in.soft || in.deadOrDowned)
            return false;
        switch (ClassifyFx(in.type)) {
        case FxKind::kFoot:
            return in.name != Fnv64("dland");
        case FxKind::kGear:
            return !in.sidearmKeep;
        case FxKind::kTouch:
            return true;
        case FxKind::kWeapon:
            return IsWeaponTouchSuffix(in.suffix);
        case FxKind::kOther:
            return false;
        }
        return false;
    }

    // ext SPP_EFFORT_NAMES: the engine's vox-eff-gen-* movement events. Pain,
    // death, melee and callout lines are deliberately absent.
    inline constexpr const char* const kEffortNames[] = {
        "climb-0-5m", "climb-1-0m", "climb-1-5m", "climb-2-0m", "climb-finish",
        "climb-finish-relaxed", "climb-into", "climb-into-relaxed", "climb-into-sml",
        "climb-into-xsml", "climb-ledge", "climb-med", "climb-sml", "climb-strggl",
        "climb-struggle", "climb-struggle-relaxed", "climb-xsml", "crouch",
        "crouch-enter", "crouch-enter-combat", "crouch-exit", "crouch-exit-combat",
        "crouch-run", "crouch-run-combat", "dodge", "dodge-roll", "drop",
        "fight-dodge", "fight-dodge-hvy", "fight-dodge-lrg-long", "fight-dodge-lrg-short",
        "fight-dodge-med", "fight-dodge-sml", "fight-recover-med", "fight-recover-sml",
        "jump-lrg", "jump-lrg-combat", "jump-med", "jump-med-always-play",
        "jump-med-combat", "jump-small", "jump-sml", "jump-sml-combat", "jump-xsml",
        "land-injrd", "land-injure", "land-injured", "land-lrg", "land-lrg-combat",
        "land-lrg-panic", "land-med", "land-med-combat", "land-med-panic", "land-ml",
        "land-sml", "land-sml-combat", "land-sml-panic", "land-xsml",
        "lose-balance-med", "lose-balance-sml", "prone-crawl-exit",
        "prone-crawl-exit-combat", "prone-enter", "prone-enter-combat",
        "recover-lrg", "recover-sml", "slide", "slide-finish", "vault-crouch",
        "vault-jump", "vault-jump-combat", "vault-land", "vault-land-combat",
        "vault-sprint", "vault-stand", "vault-wounded", "vault-wounded-close",
        "vault-wounded-crouch", "wounded-recover-med", "wounded-recover-sml",
        "breath-exhausted-recover", "breath-sprint-recover-1",
        "breath-sprint-recover-2", "carry-stumble", "pull-into-sml", "climb-fatigued",
        "prone-crawl-mouth-closed", "prone-crawl-mouth-open", "breath-fight-med",
        "breath-fight-sml", "throw-object", "swim-drowning-panicked"
    };

    inline bool IsEffortSid(uint64_t sid) noexcept
    {
        for (const char* name : kEffortNames) {
            char full[96];
            std::size_t n = 0;
            const char* p = "vox-eff-gen-";
            while (*p && n + 1 < sizeof full) full[n++] = *p++;
            p = name;
            while (*p && n + 1 < sizeof full) full[n++] = *p++;
            full[n] = 0;
            if (Fnv64(full) == sid)
                return true;
        }
        return false;
    }

    inline constexpr const char* const kReloadEvents[] = {
        "vox-event-player-reload-weapon-sp", "vox-event-player-reload-weapon-wh",
        "vox-event-player-reload-end", "vox-event-player-reload-end-wh",
        "vox-event-friendly-reload-weapon"
    };

    inline bool IsReloadSid(uint64_t sid) noexcept
    {
        for (const char* name : kReloadEvents)
            if (Fnv64(name) == sid)
                return true;
        if (sid == Fnv64("t2r-silenced-reload-vox"))
            return false;                       // our sentinel, not an authored shout
        for (const char* who : { "abb-", "ell-" })
            for (const char* how : { "sp", "wh" })
                for (int i = 1; i <= 10; ++i) {
                    char b[64];
                    std::size_t n = 0;
                    for (const char* p = who; *p && n + 1 < sizeof b; ++p) b[n++] = *p;
                    for (const char* p = "gen-reload-weapon-"; *p && n + 1 < sizeof b; ++p) b[n++] = *p;
                    for (const char* p = how; *p && n + 1 < sizeof b; ++p) b[n++] = *p;
                    for (const char* p = "-"; *p && n + 1 < sizeof b; ++p) b[n++] = *p;
                    const char a = static_cast<char>('0' + (i / 100) % 10);
                    const char c = static_cast<char>('0' + (i / 10) % 10);
                    const char d = static_cast<char>('0' + i % 10);
                    if (n + 3 < sizeof b) { b[n++] = a; b[n++] = c; b[n++] = d; }
                    b[n] = 0;
                    if (Fnv64(b) == sid)
                        return true;
                }
        return false;
    }

    // t2r-effort-range.txt: first float in metres. 0 = no range gate;
    // negative / >= 1000 / unparsable = the 20 m default.
    inline float ParseEffortRange(const char* text) noexcept
    {
        if (!text || !*text)
            return kEffortRangeM;
        const char* p = text;
        while (*p == ' ' || *p == '\t') ++p;
        bool sign = false;
        if (*p == '+' || *p == '-') { sign = *p == '-'; ++p; }
        bool digit = false;
        double v = 0.0;
        for (; *p >= '0' && *p <= '9'; ++p) { digit = true; v = v * 10.0 + (*p - '0'); }
        if (*p == '.') {
            ++p;
            double scale = 0.1;
            for (; *p >= '0' && *p <= '9'; ++p) { digit = true; v += (*p - '0') * scale; scale *= 0.1; }
        }
        if (!digit)
            return kEffortRangeM;
        if (sign) v = -v;
        if (v < 0.0 || v >= static_cast<double>(kEffortRangeMaxM))
            return kEffortRangeM;
        return static_cast<float>(v);
    }

    struct CensusEntry {
        uint64_t   sid = 0;
        uintptr_t  obj = 0;       // host-supplied identity (0 = other)
        uint32_t   kind = 0;      // 0 sound, 1 clip event
        uint32_t   seq = 0;
    };

    inline void RingAdd(CensusEntry (&ring)[kCensusRing], int& n, int& head,
                        const CensusEntry& e) noexcept
    {
        ring[head] = e;
        head = (head + 1) % kCensusRing;
        if (n < static_cast<int>(kCensusRing))
            ++n;
    }

    // Dedupe key folded the way the ext folds it: SID, kind and owner class.
    inline uint64_t CensusKey(uint64_t sid, uint32_t kind, uint32_t whoClass) noexcept
    {
        return sid ^ (static_cast<uint64_t>(kind & 3) << 62)
                   ^ (static_cast<uint64_t>(whoClass & 3) << 54);
    }

    inline bool SeenBefore(uint64_t (&seen)[kCensusDedupe], int& n, int& head,
                           uint64_t key) noexcept
    {
        for (int i = 0; i < n; ++i)
            if (seen[i] == key && key)
                return true;
        seen[head] = key;
        head = (head + 1) % kCensusDedupe;
        if (n < static_cast<int>(kCensusDedupe))
            ++n;
        return false;
    }

    // ext's once-per-process bag-foley NOP check. p points at exe+0x38b3df.
    inline bool BagGateBytes(const uint8_t* p, bool& alreadyPatched) noexcept
    {
        // build-202 reference `T2R_EXE_L` (tlou-ii-l.exe review; private asset): exe-l wants 0x58.
#ifdef T2R_EXE_L
        static const uint8_t want[9] = { 0x40, 0x84, 0xf6, 0x0f, 0x84,
                                         0x58, 0x2b, 0x00, 0x00 };
#else
        static const uint8_t want[9] = { 0x40, 0x84, 0xf6, 0x0f, 0x84,
                                         0x57, 0x2b, 0x00, 0x00 };
#endif
        static const uint8_t nop6[6] = { 0x66, 0x0f, 0x1f, 0x44, 0x00, 0x00 };
        alreadyPatched = false;
        if (!p)
            return false;
        if (!std::memcmp(p, want, sizeof want))
            return true;
        alreadyPatched = !std::memcmp(p + 3, nop6, sizeof nop6);
        return false;
    }

} // namespace net::audio::sp_parity::core
