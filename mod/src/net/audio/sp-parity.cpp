// Native sole owner of tools/ext/sp_parity.c. The pure rules live in
// sp-parity-core.hpp; this file only supplies the engine, sidecar and network
// seams. No ext / wire changes.

#include "sp-parity.hpp"

#include "sp-parity-core.hpp"

#include "log.hpp"          // TO1_LOG must precede engine/script.hpp
#include "engine/clipfx.hpp"
#include "engine/exe_side.hpp"
#include "engine/lobby.hpp"
#include "engine/local-player.hpp"
#include "engine/object.hpp"
#include "engine/ptr.hpp"
#include "engine/render-camera.hpp"
#include "engine/script.hpp"
#include "gameplay/slowdown.hpp"
#include "net/audio/footsteps.hpp"
#include "net/match/net-player.hpp"
#include "net/game/player-status.hpp"
#include "net/match/skill-sync.hpp"

#include <windows.h>

#include <safetyhook.hpp>

#include <atomic>
#include <cmath>
#include <cstdint>
#include <cstdio>
#include <cstring>

namespace net::audio::sp_parity {

    namespace {

        namespace core = net::audio::sp_parity::core;

        constexpr char kOwnOff[]        = "t2r-sp-ownsteps-off.txt";
        constexpr char kPuppetBag[]     = "t2r-sp-puppet-bag.txt";
        constexpr char kBagGateOff[]    = "t2r-sp-bag-gate-off.txt";
        constexpr char kSprintAudible[] = "t2r-agility-sprint-audible.txt";
        constexpr char kFxDropOff[]     = "t2r-agility-fxdrop-off.txt";
        constexpr char kGrunts[]        = "t2r-agility-grunts.txt";
        constexpr char kEffortRange[]   = "t2r-effort-range.txt";
        constexpr char kCensus[]        = "t2r-sp-snd-census.txt";
        constexpr char kReloadVox[]     = "t2r-reload-vox.txt";

        constexpr uint64_t kVoiceEffect = 0x36b7cf45b65a6305ULL;
        constexpr uint64_t kNameSid     = core::Fnv64("name");
        constexpr uint64_t kSuffixSid   = core::Fnv64("suffix");
        constexpr uint64_t kRelaxedSid  = core::Fnv64("t2r-silenced-reload-vox");

        constexpr uintptr_t kEcVtableRva = 0x2b27490;
        constexpr uintptr_t kGateRva     = 0x38b3df;
        constexpr uintptr_t kSndHookRva  = 0x1dd7630;

        // Set once the callbacks are registered on clipfx::Fire's native seam.
        // That seam is what gates Agility's soft (event-drop) silence; the ext's
        // engine-side vtable watcher is deliberately not ported.
        std::atomic<int> g_clipSeam{ 0 };

        uint8_t* Exe() noexcept
        {
            return reinterpret_cast<uint8_t*>(::GetModuleHandleW(nullptr));
        }

        uint64_t Now() noexcept { return ::GetTickCount64(); }

        // ---- sidecars: every file is re-checked at most every 2 s -------------

        struct CachedFile {
            std::atomic<int>      cache{ -1 };
            std::atomic<uint64_t> at{ 0 };
            std::atomic_flag      busy = ATOMIC_FLAG_INIT;
        };

        bool Present(const char* name, CachedFile& f, uint64_t now)
        {
            const uint64_t stamp = f.at.load(std::memory_order_acquire);
            int v = f.cache.load(std::memory_order_acquire);
            if (v >= 0 && stamp && now >= stamp && now - stamp < core::kFileMs)
                return v != 0;
            while (f.busy.test_and_set(std::memory_order_acquire)) { }
            v = f.cache.load(std::memory_order_relaxed);
            const uint64_t cur = f.at.load(std::memory_order_relaxed);
            if (v < 0 || cur == 0 || (now >= cur && now - cur >= core::kFileMs)) {
                const bool had = v >= 0;
                const bool wasOn = had && v != 0;
                f.at.store(now, std::memory_order_relaxed);
                v = engine::exe_side::Exists(name) ? 1 : 0;
                f.cache.store(v, std::memory_order_release);
                if (had && wasOn != (v != 0))
                    TO1_LOG("[SPPAR] %s %s\n", name, v ? "present" : "gone");
            }
            f.busy.clear(std::memory_order_release);
            return v != 0;
        }

        CachedFile g_ownOff, g_puppetBag, g_gateOff, g_sprintAudible,
                   g_fxDropOff, g_grunts, g_censusFile, g_reloadVox;

        struct CachedNumber {
            std::atomic<float>    value{ core::kEffortRangeM };
            std::atomic<uint64_t> at{ 0 };
            std::atomic_flag      busy = ATOMIC_FLAG_INIT;
        } g_effortRange;

        float EffortRange(uint64_t now)
        {
            const uint64_t stamp = g_effortRange.at.load(std::memory_order_acquire);
            const float cached = g_effortRange.value.load(std::memory_order_acquire);
            if (stamp && now >= stamp && now - stamp < core::kFileMs)
                return cached;
            float value = cached;
            while (g_effortRange.busy.test_and_set(std::memory_order_acquire)) { }
            const uint64_t cur = g_effortRange.at.load(std::memory_order_relaxed);
            if (cur == 0 || (now >= cur && now - cur >= core::kFileMs)) {
                g_effortRange.at.store(now, std::memory_order_relaxed);
                value = core::kEffortRangeM;
                if (engine::exe_side::Exists(kEffortRange)) {
                    if (FILE* f = engine::exe_side::Open(kEffortRange, "r")) {
                        char text[128] = {};
                        const std::size_t n = std::fread(text, 1, sizeof(text) - 1, f);
                        text[n] = 0;
                        std::fclose(f);
                        value = core::ParseEffortRange(text);
                    }
                }
                g_effortRange.value.store(value, std::memory_order_release);
            }
            g_effortRange.busy.clear(std::memory_order_release);
            return value;
        }

        // ---- engine guard seams ----------------------------------------------

        bool CfgReadable(const uint8_t* cfg, const char* want) noexcept
        {
            if (!cfg || !engine::ptr::Readable(reinterpret_cast<uintptr_t>(cfg), core::kCfgSize))
                return false;
            const char* p = *reinterpret_cast<const char* const*>(cfg + core::kPrefixOff);
            if (!p || !want)
                return false;
            std::size_t n = 0;
            while (want[n]) ++n;
            return engine::ptr::Readable(reinterpret_cast<uintptr_t>(p), n + 1);
        }

        bool WantMlb(const uint8_t* cfg, uint32_t type) noexcept
        {
            return CfgReadable(cfg, "mlb-") && core::WantsMlb(cfg, type);
        }

        bool WantBag(const uint8_t* cfg, uint32_t type) noexcept
        {
            return CfgReadable(cfg, "backpack-") && core::WantsBag(cfg, type);
        }

        bool WantFoley(const uint8_t* cfg, uint32_t type) noexcept
        {
            return CfgReadable(cfg, "mlb-") && core::WantsFoley(cfg, type);
        }

        core::ConfigPool g_own{ "abby-" }, g_mute{ "" },
                         g_agi{ "" },     g_agiSoft{ "abby-" };

        bool InPool(const core::ConfigPool& p, const uint8_t* cfg) noexcept
        {
            const uint8_t* first = &p.copy[0][0];
            return cfg >= first && cfg < first + sizeof p.copy;
        }

        bool ForeignPool(const uint8_t* cfg) noexcept
        {
            return InPool(g_own, cfg) || InPool(g_mute, cfg)
                || InPool(g_agi, cfg) || InPool(g_agiSoft, cfg);
        }

        // The core's want callback never sees a foreign copy: that would double
        // swap a config another pool already owns.
        bool WantMlbFree(const uint8_t* cfg, uint32_t type) noexcept
        {
            return !ForeignPool(cfg) && WantMlb(cfg, type);
        }
        bool WantBagFree(const uint8_t* cfg, uint32_t type) noexcept
        {
            return !ForeignPool(cfg) && WantBag(cfg, type);
        }
        bool WantFoleyFree(const uint8_t* cfg, uint32_t type) noexcept
        {
            return !ForeignPool(cfg) && WantFoley(cfg, type);
        }

        void WriteSlot(uint8_t** slot, uint8_t* value) noexcept
        {
            if (!slot || !engine::ptr::Writable(reinterpret_cast<uintptr_t>(slot), sizeof(void*)))
                return;
            ::InterlockedExchangePointer(reinterpret_cast<void* volatile*>(slot), value);
        }

        uint8_t* g_tracked[core::kPeers + 1] = {};
        bool     g_warnedEc = false;

        void Track(uint8_t* ec) noexcept
        {
            if (!ec)
                return;
            for (uint8_t* p : g_tracked)
                if (p == ec)
                    return;
            for (uint8_t*& p : g_tracked)
                if (!p) { p = ec; return; }
        }

        uint8_t* EcOf(uintptr_t obj) noexcept
        {
            if (!obj || !engine::ptr::Readable(obj + 0x1c8, sizeof(void*)))
                return nullptr;
            uint8_t* ec = *reinterpret_cast<uint8_t**>(obj + 0x1c8);
            if (!ec || !engine::ptr::Readable(reinterpret_cast<uintptr_t>(ec), core::kEcCount + 4))
                return nullptr;
            const uintptr_t vt = *reinterpret_cast<uintptr_t*>(ec);
            uint8_t* exe = Exe();
            if (!exe || vt != reinterpret_cast<uintptr_t>(exe) + kEcVtableRva) {
                if (!g_warnedEc) {
                    g_warnedEc = true;
                    TO1_LOG("[SPPAR] EffectControl vtable exe+%llx, not exe+%llx: left alone\n",
                            static_cast<unsigned long long>(vt - reinterpret_cast<uintptr_t>(exe)),
                            static_cast<unsigned long long>(kEcVtableRva));
                }
                return nullptr;
            }
            const uint32_t n = *reinterpret_cast<const uint32_t*>(ec + core::kEcCount);
            if (n > core::kMaxConfigs)
                return nullptr;
            Track(ec);
            return ec;
        }

        core::ConfigSlotView View(uint8_t* ec) noexcept
        {
            return { reinterpret_cast<uint8_t**>(ec + core::kEcCfg),
                     reinterpret_cast<const uint32_t*>(ec + core::kEcTypes),
                     *reinterpret_cast<const uint32_t*>(ec + core::kEcCount) };
        }

        int Swap(core::ConfigPool& pool, uint8_t* ec, bool restore,
                 bool (*want)(const uint8_t*, uint32_t) noexcept, const char* what) noexcept
        {
            (void)what;
            if (!ec)
                return 0;
            const int n = core::SwapConfigSlots(pool, View(ec), restore, want, WriteSlot);
            if (n && !restore)
                TO1_LOG("[SPPAR] %s: %d slot(s)\n", what, n);
            return n;
        }

        void RestoreAll(uint8_t* ec) noexcept
        {
            if (!ec)
                return;
            Swap(g_own, ec, true, WantMlb, "restore own");
            Swap(g_mute, ec, true, WantBag, "restore puppet bag");
            Swap(g_agi, ec, true, WantFoley, "restore agility mute");
            Swap(g_agiSoft, ec, true, WantFoley, "restore agility soft");
        }

        // ---- per-peer Agility state -------------------------------------------

        struct AgiReport {
            std::atomic<int> foot{ 0 }, gear{ 0 }, grunt{ 0 }, land{ 0 }, touch{ 0 };
            uint8_t  was = 255;
            uint64_t chgAt = 0, sumAt = 0;

            void Clear() noexcept
            {
                foot.store(0, std::memory_order_relaxed);
                gear.store(0, std::memory_order_relaxed);
                grunt.store(0, std::memory_order_relaxed);
                land.store(0, std::memory_order_relaxed);
                touch.store(0, std::memory_order_relaxed);
                was = 255;
                chgAt = sumAt = 0;
            }
        };

        struct AgiSlot {
            core::SprintTracker sprint;
            std::atomic<uintptr_t> obj{ 0 };
            std::atomic<uint8_t>   quiet{ 0 }, soft{ 0 }, posOk{ 0 };
            std::atomic<float>     pos[3] = {};
            float    synthX = 0.0f;
            AgiReport report;
        };

        AgiSlot g_agiSlots[kMaxNetPlayers];
        float   g_listener[3] = {};
        bool    g_listenerOk = false;
        std::atomic<uintptr_t> g_me{ 0 };
        std::atomic<uintptr_t> g_pup[kMaxNetPlayers]{};
        std::atomic<int>       g_reportTotal{ 0 };

        bool PeerEligible(const NetPlayer& p, int slot) noexcept
        {
            return slot >= 0 && slot < kMaxNetPlayers
                && p.active && !p.isLocal && p.spawned && p.npcSid
                && !p.dead && !p.dying
                && net::player_status::PuppetAlive(slot)
                && !net::player_status::PuppetDeadHere(slot)
                && !net::player_status::PuppetDowned(slot);
        }

        bool InterpolatedXZ(const NetPlayer& p, float& x, float& y, float& z) noexcept
        {
            if (!p.hasState)
                return false;
            const PlayerNetState& s = p.State();
            const PlayerNetState& o = p.Prev();
            const float a = p.InterpAlpha();
            x = o.posX + (s.posX - o.posX) * a;
            y = o.posY + (s.posY - o.posY) * a;
            z = o.posZ + (s.posZ - o.posZ) * a;
            return std::isfinite(x) && std::isfinite(y) && std::isfinite(z);
        }

        void Report(int slot, int mode, uint64_t now)
        {
            if (slot < 0 || slot >= kMaxNetPlayers)
                return;
            AgiReport& r = g_agiSlots[slot].report;
            if (mode != r.was && now >= r.chgAt && now - r.chgAt >= 1000
                && g_reportTotal.load() < 80) {
                g_reportTotal.fetch_add(1);
                TO1_LOG("[AGILITY] slot %d foley %s (Agility II peer%s)\n", slot,
                        mode ? "MUTED" : "audible again",
                        mode == 2 ? ": foot + cloth events dropped, landing impact kept quiet"
                                  : mode == 1 ? ": prefix mute only, no event drop" : "");
                r.was = static_cast<uint8_t>(mode);
                r.chgAt = now;
            }
            if (!mode) { r.sumAt = 0; return; }
            if (!r.sumAt) { r.sumAt = now; return; }
            if (now - r.sumAt < 10000)
                return;
            r.sumAt = now;
            const int f = r.foot.exchange(0), g = r.gear.exchange(0), v = r.grunt.exchange(0),
                      l = r.land.exchange(0), t = r.touch.exchange(0);
            if (f || g || v || l || t)
                TO1_LOG("[AGILITY] slot %d quiet - last 10 s: %d foot, %d cloth, %d hand touch, "
                        "%d grunt dropped; %d landing kept\n", slot, f, g, t, v, l);
        }

        void ClearAgility(int slot, uint64_t now)
        {
            AgiSlot& s = g_agiSlots[slot];
            if (s.quiet.load() || s.soft.load())
                Report(slot, 0, now);
            s.obj.store(0, std::memory_order_release);
            s.quiet.store(0, std::memory_order_release);
            s.soft.store(0, std::memory_order_release);
            s.posOk.store(0, std::memory_order_release);
            s.sprint = core::SprintTracker{};
            s.synthX = 0.0f;
            g_pup[slot].store(0, std::memory_order_release);
        }

        void AgilityTick(int slot, uint8_t* pec, uint64_t now)
        {
            AgiSlot& s = g_agiSlots[slot];
            NetPlayer& p = NetPlayers::BySlot(slot);
            const uint64_t h = p.npcSid;
            uint8_t* obj = reinterpret_cast<uint8_t*>(p.Ptr());
            s.obj.store(reinterpret_cast<uintptr_t>(obj), std::memory_order_release);

            bool sprint = false;
            float x = 0.0f, y = 0.0f, z = 0.0f;
            if (InterpolatedXZ(p, x, y, z)) {
                if (s.sprint.h != h)
                    s.synthX = 0.0f;
                const float threshold = footsteps::SprintSpeed() * gameplay::slowdown::Mul();
                sprint = core::ObserveSprint(s.sprint, h, now, x, z, threshold);
                s.pos[0].store(x, std::memory_order_release);
                s.pos[1].store(y, std::memory_order_release);
                s.pos[2].store(z, std::memory_order_release);
                s.posOk.store(1, std::memory_order_release);
            } else {
                float speed = 0.0f;
                bool have = footsteps::GroundSpeed(static_cast<uint8_t>(slot), speed)
                         && std::isfinite(speed) && speed >= 0.0f;
                if (have) {
                    if (s.sprint.h != h)
                        s.synthX = 0.0f;
                    // GroundSpeed has no position; integrate it into a synthetic
                    // X track so the same sprint window still sees the speed.
                    const float threshold = footsteps::SprintSpeed() * gameplay::slowdown::Mul();
                    s.synthX += speed * static_cast<float>(core::kTickMs) * 0.001f;
                    sprint = core::ObserveSprint(s.sprint, h, now, s.synthX, 0.0f, threshold);
                } else {
                    s.sprint = core::SprintTracker{};
                }
                s.posOk.store(0, std::memory_order_release);
            }

            const int level = net::match::skill_sync::AgilityLevel(slot);
            const bool sprintAudible = Present(kSprintAudible, g_sprintAudible, now);
            const bool fxAvailable = !Present(kFxDropOff, g_fxDropOff, now)
                                  && g_clipSeam.load(std::memory_order_acquire) == 1;
            const core::AgilityDecision d = core::DecideAgility(
                level, sprint, sprintAudible, fxAvailable);
            s.quiet.store(d.quiet ? 1 : 0, std::memory_order_release);
            s.soft.store(d.soft ? 1 : 0, std::memory_order_release);

            if (d.soft) {
                Swap(g_agi, pec, true, WantFoley, "agility mute restore");
                Swap(g_agiSoft, pec, false, WantFoleyFree, "agility soft foley");
            } else if (d.quiet) {
                Swap(g_agiSoft, pec, true, WantFoley, "agility soft restore");
                Swap(g_agi, pec, false, WantFoleyFree, "agility muted foley");
            } else {
                Swap(g_agi, pec, true, WantFoley, "agility mute restore");
                Swap(g_agiSoft, pec, true, WantFoley, "agility soft restore");
            }
            Report(slot, d.quiet ? (d.soft ? 2 : 1) : 0, now);
        }

        void OwnAndPuppetTick(uint8_t substate, uint64_t now)
        {
            static uint64_t next = 0;
            if (now < next)
                return;
            next = now + core::kTickMs;

            const uint8_t* me = reinterpret_cast<const uint8_t*>(engine::local_player::Ptr());
            g_me.store(reinterpret_cast<uintptr_t>(me), std::memory_order_release);
            if (substate < 3 || substate > 7) {
                for (int i = 0; i < kMaxNetPlayers; ++i)
                    g_agiSlots[i].quiet.store(0, std::memory_order_release);
                return;
            }

            uint8_t* ownEc = EcOf(reinterpret_cast<uintptr_t>(me));
            if (ownEc)
                Swap(g_own, ownEc, Present(kOwnOff, g_ownOff, now),
                     WantMlbFree, "own foley (SP player set)");

            float world[8] = {};
            g_listenerOk = engine::object::LocalPlayerWorld(world);
            if (g_listenerOk) {
                g_listener[0] = world[0];
                g_listener[1] = world[1];
                g_listener[2] = world[2];
            }

            const bool bagOn = Present(kPuppetBag, g_puppetBag, now);
            for (int slot = 0; slot < kMaxNetPlayers; ++slot) {
                NetPlayer& p = NetPlayers::BySlot(slot);
                if (!PeerEligible(p, slot)) {
                    ClearAgility(slot, now);
                    continue;
                }
                uint8_t* obj = reinterpret_cast<uint8_t*>(p.Ptr());
                uint8_t* pec = EcOf(reinterpret_cast<uintptr_t>(obj));
                if (pec)
                    Swap(g_mute, pec, bagOn, WantBagFree, "puppet worn bag");
                AgilityTick(slot, pec, now);
            }
        }

        // ---- one-shot bag gate ------------------------------------------------

        bool g_gateDone = false;

        void BagGateTick(uint8_t substate)
        {
            if (g_gateDone || substate != 6)
                return;
            g_gateDone = true;
            if (Present(kBagGateOff, g_gateOff, Now())) {
                TO1_LOG("[SPPAR] bag foley gate NOT patched (%s)\n", kBagGateOff);
                return;
            }
            uint8_t* exe = Exe();
            if (!exe || !engine::ptr::Readable(reinterpret_cast<uintptr_t>(exe) + kGateRva, 9)) {
                TO1_LOG("[SPPAR] bag gate bytes unreadable - not patched\n");
                return;
            }
            bool already = false;
            if (!core::BagGateBytes(exe + kGateRva, already)) {
                TO1_LOG("[SPPAR] bag foley gate %s\n",
                        already ? "already patched" : "code differs - not patched");
                return;
            }
            uint8_t* word = reinterpret_cast<uint8_t*>(
                (reinterpret_cast<uintptr_t>(exe + kGateRva) + 1) & ~static_cast<uintptr_t>(7));
            if (!engine::ptr::Writable(reinterpret_cast<uintptr_t>(word), 8))
                return;
            static const uint8_t nop6[6] = { 0x66, 0x0f, 0x1f, 0x44, 0x00, 0x00 };
            uint64_t patch = *reinterpret_cast<const uint64_t*>(word);
            std::memcpy(reinterpret_cast<uint8_t*>(&patch) + 2, nop6, sizeof nop6);
            DWORD old = 0;
            if (!::VirtualProtect(word, 8, PAGE_EXECUTE_READWRITE, &old))
                return;
            ::InterlockedExchange64(reinterpret_cast<volatile LONG64*>(word),
                                    static_cast<LONG64>(patch));
            ::VirtualProtect(word, 8, old, &old);
            ::FlushInstructionCache(::GetCurrentProcess(), word, 8);
            TO1_LOG("[SPPAR] bag foley gate patched (exe+0x38b3e2 je -> nop6)\n");
        }

        // ---- global levels ----------------------------------------------------

        uint64_t g_globalT0 = 0;
        bool     g_globalDone = false;

        void GlobalLevels(uint8_t substate, uint64_t now)
        {
            if (substate != 6) {
                g_globalT0 = 0;
                g_globalDone = false;
                return;
            }
            if (!g_globalT0) { g_globalT0 = now; return; }
            if (g_globalDone || now - g_globalT0 < 8000)
                return;
            g_globalDone = true;
            static const char* const levels[] = {
                "hud", "misc-fx", "particle", "particle-shrub", "particle-override",
                "rain-snow-lens-flare-mats"
            };
            TO1_LOG("[SPPAR] global levels (L = loaded):");
            for (const char* name : levels) {
                const uint64_t loaded = DC::Call<"is-level-loaded?">(core::Fnv64(name));
                (void)loaded;
                TO1_LOG(" %s[%s]", name, loaded && loaded != ~0ULL ? "L" : "-");
            }
            TO1_LOG("\n");
        }

        // ---- census (opt-in) --------------------------------------------------

        struct CensusSlot {
            std::atomic<uint32_t> seq{ 0 };
            uint64_t sid = 0;
            uintptr_t obj = 0;
            uint32_t kind = 0;
        };

        CensusSlot              g_ring[core::kCensusRing];
        std::atomic<uint32_t>   g_ringSeq{ 0 };
        std::atomic<bool>       g_census{ false };
        bool                    g_censusArmed = false;
        uint32_t                g_lastSeq = 0;
        uint64_t                g_seen[core::kCensusDedupe] = {};
        int                     g_seenN = 0, g_seenHead = 0, g_lines = 0;
        uint64_t                g_camNext = 0;
        int                     g_camCount = 0;

        void RingAdd(uint32_t kind, uint64_t sid, uintptr_t obj)
        {
            if (!g_census.load(std::memory_order_acquire) || !sid)
                return;
            const uint32_t i = g_ringSeq.fetch_add(1, std::memory_order_relaxed) + 1;
            CensusSlot& e = g_ring[i & (core::kCensusRing - 1)];
            e.seq.store(0, std::memory_order_release);
            e.sid = sid;
            e.obj = obj;
            e.kind = kind;
            e.seq.store(i, std::memory_order_release);
        }

        int Who(uintptr_t obj) noexcept
        {
            if (!obj)
                return 0;
            if (obj == g_me.load(std::memory_order_acquire))
                return 1;
            for (int i = 0; i < kMaxNetPlayers; ++i)
                if (obj == g_pup[i].load(std::memory_order_acquire))
                    return 2;
            return 3;
        }

        void OnFireSeen(const engine::clipfx::FireInfoView& view) noexcept
        {
            RingAdd(1, view.type,
                    reinterpret_cast<uintptr_t>(engine::clipfx::ObjectFromHandle(view.owner)));
        }

        uint64_t Pair(const engine::clipfx::Entry* e, uint64_t key) noexcept
        {
            if (!e || !engine::ptr::Readable(reinterpret_cast<uintptr_t>(e), sizeof(*e)))
                return 0;
            const uint64_t (*pairs)[2] = e->pairs;
            const uint32_t n = e->n;
            if (!pairs || !n || n > 64
                || !engine::ptr::Readable(reinterpret_cast<uintptr_t>(pairs), 16 * n))
                return 0;
            for (uint32_t i = 0; i < n; ++i)
                if (pairs[i][0] == key)
                    return pairs[i][1];
            return 0;
        }

        int SlotFor(uintptr_t obj) noexcept
        {
            if (!obj)
                return -1;
            for (int i = 0; i < kMaxNetPlayers; ++i)
                if (obj == g_agiSlots[i].obj.load(std::memory_order_acquire))
                    return i;
            return -1;
        }

        bool SidearmKeep(uint64_t name) noexcept
        {
            static const uint64_t keep[] = {
                core::Fnv64("sfx-gear-pistol-unholster-canvas"),
                core::Fnv64("sfx-gear-pistol-holster-canvas"),
                core::Fnv64("gear-lower-pistol-leg-unholster"),
                core::Fnv64("gear-lower-pistol-leg-holster"),
                core::Fnv64("gear-upper-pistol-unholster"),
                core::Fnv64("gear-upper-pistol-holster")
            };
            for (uint64_t sid : keep)
                if (sid == name)
                    return true;
            return false;
        }

        std::atomic<int> g_logEffort{ 0 }, g_logRange{ 0 };

        bool OnFireFilter(const engine::clipfx::FireInfoView& view) noexcept
        {
            const uintptr_t obj = reinterpret_cast<uintptr_t>(
                engine::clipfx::ObjectFromHandle(view.owner));
            const int slot = SlotFor(obj);
            if (slot < 0)
                return false;
            AgiSlot& s = g_agiSlots[slot];
            if (!s.quiet.load(std::memory_order_acquire))
                return false;
            const uint64_t now = Now();

            if (view.type == kVoiceEffect) {
                const uint64_t name = Pair(view.entry, kNameSid);
                // Pain / death / melee / callout voices also arrive as
                // voice-effect; only the exact vox-eff-gen-* movement set may
                // be silenced.
                if (!name || !core::IsEffortSid(name))
                    return false;
                if (!Present(kGrunts, g_grunts, now)) {
                    if (g_logEffort.fetch_add(1) < 24)
                        TO1_LOG("[AGILITY] dropped %016llx of slot %d (not sprinting)\n",
                                static_cast<unsigned long long>(name), slot);
                    s.report.grunt.fetch_add(1, std::memory_order_relaxed);
                    return true;
                }
                const float range = EffortRange(now);
                if (range > 0.0f && s.posOk.load(std::memory_order_acquire) && g_listenerOk) {
                    const float dx = s.pos[0].load(std::memory_order_relaxed) - g_listener[0];
                    const float dy = s.pos[1].load(std::memory_order_relaxed) - g_listener[1];
                    const float dz = s.pos[2].load(std::memory_order_relaxed) - g_listener[2];
                    const float dist = std::sqrt(dx * dx + dy * dy + dz * dz);
                    if (dist > range) {
                        if (g_logRange.fetch_add(1) < 24)
                            TO1_LOG("[EFFORT] dropped %016llx of slot %d at %.1f m (limit %.1f m)\n",
                                    static_cast<unsigned long long>(name), slot,
                                    static_cast<double>(dist), static_cast<double>(range));
                        return true;
                    }
                }
                return false;
            }

            if (!s.soft.load(std::memory_order_acquire)
                || net::player_status::PuppetDeadHere(slot)
                || net::player_status::PuppetDowned(slot))
                return false;

            core::FireDropInput in;
            in.type = view.type;
            in.name = Pair(view.entry, kNameSid);
            in.suffix = Pair(view.entry, kSuffixSid);
            in.quiet = true;
            in.soft = true;
            in.sidearmKeep = SidearmKeep(in.name);
            if (!core::ShouldDropFx(in))
                return false;
            switch (core::ClassifyFx(in.type)) {
            case core::FxKind::kFoot:  s.report.foot.fetch_add(1, std::memory_order_relaxed); break;
            case core::FxKind::kGear:  s.report.gear.fetch_add(1, std::memory_order_relaxed); break;
            case core::FxKind::kTouch: s.report.touch.fetch_add(1, std::memory_order_relaxed); break;
            case core::FxKind::kWeapon:s.report.touch.fetch_add(1, std::memory_order_relaxed); break;
            case core::FxKind::kOther: break;
            }
            return true;
        }

        void CameraLog(uint64_t now)
        {
            if (now < g_camNext || g_camCount >= static_cast<int>(core::kCameraLineCap))
                return;
            g_camNext = now + 250;
            float cp[3] = {}, cf[3] = {}, head[3] = {}, world[8] = {};
            if (!engine::render_camera::Get(cp, cf)
                || !engine::object::LocalPlayerWorld(world)
                || !engine::object::JointLocator(SID("player"), "headb", head, nullptr))
                return;
            float pf[3] = {};
            engine::render_camera::ForwardFromQuaternion(world + 4, pf);
            const float align = cf[0] * pf[0] + cf[1] * pf[1] + cf[2] * pf[2];
            (void)align;
            ++g_camCount;
            TO1_LOG("[SPPAR] cam pos %.3f %.3f %.3f fwd %.4f %.4f %.4f head %.3f %.3f %.3f align %.3f\n",
                    cp[0], cp[1], cp[2], cf[0], cf[1], cf[2],
                    head[0], head[1], head[2], align);
        }

        void CensusTick(uint8_t substate, uint64_t now)
        {
            if (substate != 6) {
                if (g_censusArmed)
                    TO1_LOG("[SPPAR] census end (%d distinct lines)\n", g_lines);
                g_censusArmed = false;
                g_census.store(false, std::memory_order_release);
                return;
            }
            engine::clipfx::SetFireSeen(OnFireSeen);
            if (!g_censusArmed) {
                g_censusArmed = true;
                g_lines = 0;
                g_seenN = 0;
                g_seenHead = 0;
                g_camCount = 0;
                g_camNext = 0;
                g_lastSeq = g_ringSeq.load(std::memory_order_acquire);
                const bool on = Present(kCensus, g_censusFile, now);
                if (on)
                    Install();
                g_census.store(on, std::memory_order_release);
                TO1_LOG("[SPPAR] census %s (%s)\n", on ? "ON" : "off", kCensus);
            }
            if (!g_census.load(std::memory_order_acquire))
                return;

            for (int slot = 0; slot < kMaxNetPlayers; ++slot) {
                NetPlayer& p = NetPlayers::BySlot(slot);
                g_pup[slot].store(p.active && !p.isLocal ? reinterpret_cast<uintptr_t>(p.Ptr()) : 0,
                                  std::memory_order_release);
            }
            CameraLog(now);

            const uint32_t end = g_ringSeq.load(std::memory_order_acquire);
            if (end - g_lastSeq > core::kCensusRing)
                g_lastSeq = end - static_cast<uint32_t>(core::kCensusRing);
            for (uint32_t q = g_lastSeq + 1; q - 1 != end && g_lines < static_cast<int>(core::kCensusLineCap); ++q) {
                CensusSlot& e = g_ring[q & (core::kCensusRing - 1)];
                if (e.seq.load(std::memory_order_acquire) != q)
                    continue;
                const uint64_t key = core::CensusKey(e.sid, e.kind, static_cast<uint32_t>(Who(e.obj)));
                if (core::SeenBefore(g_seen, g_seenN, g_seenHead, key))
                    continue;
                ++g_lines;
                TO1_LOG("[SPPAR] %s %s %016llx\n", e.kind ? "fx" : "snd",
                        Who(e.obj) == 1 ? "own" : Who(e.obj) == 2 ? "puppet" : "other",
                        static_cast<unsigned long long>(e.sid));
            }
            g_lastSeq = end;
        }

        // ---- sound-request hook (census + reload shout silence) ---------------

        SafetyHookMid g_sndHook;
        int           g_sndTried = 0;
        std::atomic<int> g_logReload{ 0 };

        void OnSoundRequest(SafetyHookContext& ctx)
        {
            const uint64_t sid = static_cast<uint64_t>(ctx.rdx);
            const uintptr_t owner = static_cast<uintptr_t>(ctx.r8);
            uint8_t* obj = engine::clipfx::ObjectFromHandle(reinterpret_cast<const uint8_t*>(owner));
            RingAdd(0, sid, reinterpret_cast<uintptr_t>(obj));
            if (!core::IsReloadSid(sid))
                return;
            const uint64_t now = Now();
            if (Present(kReloadVox, g_reloadVox, now))
                return;
            ctx.rdx = kRelaxedSid;
            if (g_logReload.fetch_add(1) < 30)
                TO1_LOG("[VOX] reload shout dropped %016llx (%s)\n",
                        static_cast<unsigned long long>(sid),
                        obj == reinterpret_cast<uint8_t*>(g_me.load(std::memory_order_acquire))
                            ? "own body" : obj ? "another body" : "none");
        }

        void InstallSoundHook()
        {
            if (g_sndTried)
                return;
            g_sndTried = -1;
            uint8_t* exe = Exe();
            if (!exe || !engine::ptr::Readable(reinterpret_cast<uintptr_t>(exe) + kSndHookRva, 5)) {
                TO1_LOG("[SPPAR] sound request prologue unreadable - hook not installed\n");
                return;
            }
            static const uint8_t prologue[5] = { 0x48, 0x89, 0x5c, 0x24, 0x08 };
            if (std::memcmp(exe + kSndHookRva, prologue, sizeof prologue)) {
                TO1_LOG("[SPPAR] sound request prologue differs - hook not installed\n");
                return;
            }
            try {
                g_sndHook = safetyhook::create_mid(exe + kSndHookRva, OnSoundRequest);
                if (!g_sndHook) {
                    TO1_LOG("[SPPAR] sound request hook failed\n");
                    return;
                }
            } catch (...) {
                TO1_LOG("[SPPAR] sound request hook threw\n");
                return;
            }
            g_sndTried = 1;
            TO1_LOG("[SPPAR] sound request hook installed at exe+%llx\n",
                    static_cast<unsigned long long>(kSndHookRva));
        }

    } // namespace

    void Install()
    {
        if (g_clipSeam.load(std::memory_order_acquire) == 0) {
            engine::clipfx::SetFireSeen(OnFireSeen);
            engine::clipfx::SetFireFilter(OnFireFilter);
            g_clipSeam.store(1, std::memory_order_release);
            TO1_LOG("[SPPAR] native FireEffect filter seam registered (native events only)\n");
        }
        InstallSoundHook();
    }

    void Tick(uint64_t nowMs)
    {
        Install();
        const uint8_t substate = engine::lobby::Substate();
        BagGateTick(substate);
        OwnAndPuppetTick(substate, nowMs);
        GlobalLevels(substate, nowMs);
        CensusTick(substate, nowMs);
    }

    void Reset()
    {
        for (uint8_t* ec : g_tracked)
            RestoreAll(ec);
        std::memset(g_tracked, 0, sizeof g_tracked);

        for (int i = 0; i < kMaxNetPlayers; ++i) {
            AgiSlot& s = g_agiSlots[i];
            ClearAgility(i, 0);
            s.report.Clear();
        }
        g_listenerOk = false;
        g_listener[0] = g_listener[1] = g_listener[2] = 0.0f;

        for (CensusSlot& e : g_ring)
            e.seq.store(0, std::memory_order_release);
        g_ringSeq.store(0, std::memory_order_release);
        g_census.store(false, std::memory_order_release);
        g_censusArmed = false;
        g_lastSeq = 0;
        std::memset(g_seen, 0, sizeof g_seen);
        g_seenN = g_seenHead = g_lines = 0;
        g_camNext = 0;
        g_camCount = 0;

        g_globalT0 = 0;
        g_globalDone = false;
        g_reportTotal.store(0);
        g_logEffort.store(0);
        g_logRange.store(0);
        g_logReload.store(0);
        // g_gateDone and the installed hooks deliberately persist.
    }

} // namespace net::audio::sp_parity
