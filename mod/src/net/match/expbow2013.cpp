#include "expbow2013.hpp"

#include "expbow2013-core.hpp"
#include "explosives2013-core.hpp"

#include "loader/boot.hpp"
#include "log.hpp"             // TO1_LOG before engine/script.hpp
#include "engine/exe_side.hpp"
#include "engine/flag.hpp"
#include "engine/frame.hpp"
#include "engine/local-player.hpp"
#include "engine/ptr.hpp"
#include "engine/raycast.hpp"
#include "engine/script.hpp"
#include "net/game/net-engine.hpp"
#include "net/game/player-status.hpp"
#include "net/match/net-player.hpp"
#include "net/online/net-session.hpp"
#include "net-protocol.hpp"

#include <safetyhook.hpp>

#include <algorithm>
#include <atomic>
#include <cmath>
#include <cstdint>
#include <cstdio>
#include <cstring>

namespace net::match::expbow2013 {

    namespace {

        namespace core = net::match::expbow2013::core;
        namespace xcore = net::match::explosives2013::core;

        static_assert(core::kMsgBurst == NEVT_EXPBOW_BURST,
                      "MSG_EXPBOW_BURST must stay pinned to NEVT_EXPBOW_BURST (0x7B)");
        static_assert(core::kBurstLen == 13, "EXPBOW burst body must be 13 bytes");

        constexpr uintptr_t kRvaArrowUpdate = 0x1198510;
        constexpr uintptr_t kRvaGetLocator = 0x133DB30;

        // FUN_141198510's entry (ext expbow2013.c): 24 bytes, no RIP-relative
        // operand. The mid hook only records the projectile in RCX; no engine
        // state is changed.
        constexpr uint8_t kArrowPrologue[24] = {
            0x48, 0x8b, 0xc4, 0x48, 0x89, 0x58, 0x10, 0x48,
            0x89, 0x70, 0x18, 0x48, 0x89, 0x78, 0x20, 0x55,
            0x41, 0x54, 0x41, 0x55, 0x41, 0x56, 0x41, 0x57
        };

        constexpr int kLogCap = 30;
        constexpr int kArrows = 8;
        constexpr int kRing = 16;
        constexpr int kJudges = 8;
        constexpr uint64_t kJudgeTtlMs = 2000;

        struct Judge {
            uint64_t ms = 0;
            uint8_t  thrower = 0xFF;
            float    pos[3] = {};
        };

        core::BurstFilter g_filter[kMaxNetPlayers] = {};
        core::ArrowTracker g_trackers[kArrows] = {};
        bool               g_trackerLauncher[kArrows] = {};
        uint64_t           g_arrowRing[kRing] = {};
        std::atomic<uint64_t> g_arrowSeq{ 0 };
        uint64_t           g_seenSeq = 0;
        uint64_t           g_heldUntilFrame = 0;
        uint64_t           g_lastGun = 0;
        Judge              g_judges[kJudges] = {};
        SafetyHookMid      g_arrowHook;
        bool               g_hookTried = false;
        bool               g_hookOn = false;
        int                g_logN = 0;

        bool ExtOwns() noexcept { return boot::ExtLoaded(); }
        bool LogCap() noexcept { return g_logN < kLogCap ? (++g_logN, true) : false; }

        uint64_t NowMs() noexcept
        {
            const double ms = ::engine::frame::NowMs();
            return ms > 0.0 ? static_cast<uint64_t>(ms) : 1ull;
        }

        uint64_t NowFrame() noexcept
        {
            const uint64_t f = ::engine::frame::Count();
            return f ? f : 1ull;
        }

        bool Sidecar(const char* name) noexcept
        {
            return ::engine::flag::Present(name, 120);
        }

        bool NoDetonation() noexcept { return Sidecar("t2r-no-expbow-det.txt"); }
        bool CurrentHpRule() noexcept { return Sidecar("t2r-launcher-cur-hp.txt"); }
        bool ExplosivesOff() noexcept { return Sidecar("t2r-no-explosives2013.txt"); }

        uint8_t LocalSlot() noexcept
        {
            const int me = net::session::MySlot();
            if (me < 0 || me >= kMaxNetPlayers)
                return 0xFF;
            return static_cast<uint8_t>(me);
        }

        bool ValidPos(const float p[3]) noexcept
        {
            if (!p || !std::isfinite(p[0] + p[1] + p[2])) return false;
            return std::fabs(p[0]) < 1.0e6f && std::fabs(p[1]) < 1.0e6f
                && std::fabs(p[2]) < 1.0e6f;
        }

        uintptr_t ModuleBase() noexcept
        {
            return reinterpret_cast<uintptr_t>(::GetModuleHandleW(nullptr));
        }

        bool ArrowGun(uint64_t w) noexcept
        {
            return w == SID("bow-explosive") || w == SID("t2r-launcher");
        }

        bool LocalPos(float out[3]) noexcept
        {
            if (!out) return false;
            const uint64_t pos = DC::Call<"player-position">();
            if (!pos || pos == ~0ULL) return false;
            const uintptr_t p = static_cast<uintptr_t>(pos);
            if (!::engine::ptr::Readable(p, 12)) return false;
            const float* v = reinterpret_cast<const float*>(p);
            if (!ValidPos(v)) return false;
            out[0] = v[0]; out[1] = v[1]; out[2] = v[2];
            return true;
        }

        // ext eb_arrow_loc: the projectile object must be readable, then the
        // locator at +0x100 is asked for its live position pointer. No position
        // is reported when either seam is unreadable.
        bool ArrowPos(uint64_t handle, float out[3]) noexcept
        {
            if (!out || !handle) return false;
            const uintptr_t obj = static_cast<uintptr_t>(handle);
            if (!::engine::ptr::Readable(obj, 0x180)) return false;
            const uintptr_t fn = ModuleBase() + kRvaGetLocator;
            const uintptr_t locator = obj + 0x100;
            if (!::engine::ptr::Readable(locator, sizeof(uintptr_t))) return false;

            using Fn = const float* (*)(uintptr_t, float*);
            float scratch[16] = {};
            const float* p = reinterpret_cast<Fn>(fn)(locator, scratch);
            if (!p || !::engine::ptr::Readable(reinterpret_cast<uintptr_t>(p), 12)
                || !ValidPos(p))
                return false;
            out[0] = p[0]; out[1] = p[1]; out[2] = p[2];
            return true;
        }

        void HkArrowUpdate(SafetyHookContext& ctx)
        {
            const uint64_t handle = ctx.rcx;
            if (!handle) return;
            const uint64_t i = g_arrowSeq.fetch_add(1, std::memory_order_relaxed) + 1;
            g_arrowRing[i & (kRing - 1)] = handle;
        }

        void EnsureHook() noexcept
        {
            if (g_hookTried || ExtOwns() || NoDetonation()
                || ::engine::frame::Count() < 3)
                return;
            g_hookTried = true;
            const uintptr_t target = ModuleBase() + kRvaArrowUpdate;
            if (!::engine::ptr::Readable(target, sizeof kArrowPrologue)
                || std::memcmp(reinterpret_cast<const void*>(target),
                               kArrowPrologue, sizeof kArrowPrologue) != 0) {
                TO1_LOG("[EXPBOW2013] arrow update prologue differs - native detonation stays off\n");
                return;
            }
            g_arrowHook = safetyhook::create_mid(
                reinterpret_cast<void*>(target), &HkArrowUpdate);
            g_hookOn = static_cast<bool>(g_arrowHook);
            if (LogCap()) {
                TO1_LOG("[EXPBOW2013] arrow update mid hook: %s\n",
                        g_hookOn ? "installed" : "not installed");
            }
        }

        void EnqueueJudge(const float pos[3], uint8_t thrower) noexcept
        {
            if (!ValidPos(pos)) return;
            int k = 0;
            uint64_t oldest = UINT64_MAX;
            for (int i = 0; i < kJudges; ++i) {
                if (!g_judges[i].ms) { k = i; break; }
                if (g_judges[i].ms < oldest) { oldest = g_judges[i].ms; k = i; }
            }
            g_judges[k].ms = NowMs();
            g_judges[k].thrower = thrower;
            std::memcpy(g_judges[k].pos, pos, sizeof g_judges[k].pos);
        }

        // The observer's carrier projectile is an engine asset: without it we
        // do not put a fake explosion into the world (damage is judged locally).
        bool CarrierReady() noexcept
        {
            static uint64_t last = 0;
            static bool have = false;
            static bool ready = false;
            const uint64_t now = NowMs();
            if (have && now - last < 2000)
                return ready;
            last = now;
            have = true;
            const bool loaded = DcManager::LoadActorByName(
                core::kCarrier, AssetType::Gameplay, false);
            const DcValue* native = DcManager::Lookup(SID("*arrow-explosive-explosion*"));
            ready = loaded && native != nullptr;
            return ready;
        }

        void SpawnCarrierFx(const float pos[3]) noexcept
        {
            if (!CarrierReady() || !ValidPos(pos)) return;
            ENTITY::SPAWN_EXPLOSION(SID("*arrow-explosive-explosion*"),
                                    Vector3(pos[0], pos[1], pos[2]));
        }

        bool ProbeClear(const xcore::Point& origin, const xcore::Point& probe,
                        float& tOut) noexcept
        {
            tOut = -2.0f;
            const Vector3 from{ origin.x, origin.y, origin.z };
            const Vector3 to{ probe.x, probe.y, probe.z };
            const uint64_t job = ::engine::raycast::KickWorldRay(from, to);
            if (!job) {
                tOut = -1.0f;
                return true;
            }
            for (int i = 0; i < 4; ++i) {
                const float t = ::engine::raycast::RayT(job);
                if (t >= -1.5f) {
                    tOut = t;
                    return t < 0.0f || t >= 0.999f;
                }
            }
            return false;
        }

        // Victim-side judging of an Explosive Bow burst, using the same 2013
        // ring / six probes the explosives2013 owner uses for Launcher blasts.
        void JudgeLocal(const Judge& j) noexcept
        {
            if (!net::player_status::MatchLive() || ExplosivesOff()) return;
            const uint8_t me = LocalSlot();
            if (j.thrower != me && j.thrower < kMaxNetPlayers
                && NetPlayers::SlotIsFriendly(static_cast<int>(j.thrower)))
                return;

            float feetPos[3] = {};
            if (!LocalPos(feetPos)) return;
            const float hp = ::engine::local_player::Health();
            if (!(hp > 0.0f)) return;

            const xcore::Point burst{ j.pos[0], j.pos[1], j.pos[2] };
            const xcore::Point feet{ feetPos[0], feetPos[1], feetPos[2] };
            const xcore::Point body{ feetPos[0], feetPos[1] + 0.9f, feetPos[2] };
            const xcore::Point noLag{};
            const xcore::Ring& ring = xcore::RingFor(xcore::kLaunch, false);
            if (xcore::DistanceWithLag(burst, body, noLag) > ring.r3 + 1.0f)
                return;

            xcore::Point origins[xcore::kOrigins] = {};
            xcore::OriginPoints(burst, body, xcore::kLaunch, origins);
            int reached = 0;
            int best = xcore::kOut;
            for (int i = 0; i < xcore::kProbes; ++i) {
                const xcore::Point probe = xcore::ProbePoint(feet, burst, i, 1.0f);
                bool clear = false;
                for (int k = 0; k < 3; ++k) {
                    float t = -2.0f;
                    if (ProbeClear(origins[k], probe, t)) {
                        clear = true;
                        break;
                    }
                }
                if (!clear) continue;
                ++reached;
                const int band = xcore::BandFor(
                    xcore::DistanceWithLag(burst, probe, noLag), ring, 1.0f);
                if (band > best) best = band;
            }
            const float ratio = xcore::RatioFor(reached, best);
            if (ratio < xcore::kMinRatio) return;
            const float dmg = xcore::DamageFor(
                best, ring, hp, false, ratio, hp,
                core::DamageBase(hp, CurrentHpRule()));
            if (!(dmg >= 1.0f)) return;

            const uintptr_t target = NetPlayers::LocalPtr();
            uintptr_t attacker = target;
            if (j.thrower < kMaxNetPlayers) {
                const uintptr_t remote = NetPlayers::BySlot(
                    static_cast<int>(j.thrower)).Ptr();
                if (remote) attacker = remote;
            }
            if (!target || !attacker) return;
            net::engine::FireAttack(target, attacker, SID("bow-explosive"),
                                    0, dmg, false);
            if (LogCap()) {
                TO1_LOG("[EXPBOW2013] burst from slot %u: band=%s reached=%d dmg=%.0f\n",
                        static_cast<unsigned>(j.thrower), xcore::RingName(best),
                        reached, static_cast<double>(dmg));
            }
        }

        void ProcessJudges(uint64_t now) noexcept
        {
            for (Judge& j : g_judges) {
                if (!j.ms) continue;
                const Judge local = j;
                j = Judge{};
                if (now - local.ms > kJudgeTtlMs) continue;
                JudgeLocal(local);
            }
        }

        void TickTrackedArrows(uint64_t frame, const float* shooterNow) noexcept
        {
            const uint64_t seq = g_arrowSeq.load(std::memory_order_relaxed);
            if (seq > g_seenSeq + kRing)
                g_seenSeq = seq - kRing;
            for (uint64_t s = g_seenSeq; s < seq; ++s) {
                const uint64_t handle = g_arrowRing[(s + 1) & (kRing - 1)];
                g_seenSeq = s + 1;
                if (!handle) continue;
                int found = -1, free = -1;
                for (int i = 0; i < kArrows; ++i) {
                    if (g_trackers[i].a == handle) found = i;
                    else if (!g_trackers[i].a && free < 0) free = i;
                }
                if (found >= 0) {
                    g_trackers[found].seen_f = frame;
                    continue;
                }
                if (free < 0 || frame > g_heldUntilFrame || !shooterNow)
                    continue;
                core::ArrowTracker& tr = g_trackers[free];
                tr = core::ArrowTracker{};
                tr.a = handle;
                tr.born_f = frame;
                tr.seen_f = frame;
                std::memcpy(tr.from, shooterNow, sizeof tr.from);
                g_trackerLauncher[free] = g_lastGun == SID("t2r-launcher");
            }

            for (int i = 0; i < kArrows; ++i) {
                core::ArrowTracker& tr = g_trackers[i];
                if (!tr.a) continue;
                float position[3] = {};
                const float* pos = nullptr;
                if (frame - tr.seen_f <= 2 && ArrowPos(tr.a, position))
                    pos = position;
                const bool landed = core::Update(tr, frame, tr.a, pos, shooterNow);
                if (landed) {
                    const bool launcher = g_trackerLauncher[i];
                    g_trackerLauncher[i] = false;
                    if (LogCap()) {
                        TO1_LOG("[EXPBOW2013] own explosive arrow landed at (%.2f %.2f %.2f) - %s\n",
                                static_cast<double>(tr.p[0]), static_cast<double>(tr.p[1]),
                                static_cast<double>(tr.p[2]), launcher ? "Launcher" : "Bow");
                    }
                    NoteDetonation(tr.p, launcher);
                }
            }
        }

    } // namespace

    void NoteDetonation(const float pos[3], bool launcher)
    {
        if (ExtOwns() || !ValidPos(pos)) return;
        if (!net::player_status::MatchLive()) return;

        float at[3] = { pos[0], core::DetY(pos[1]), pos[2] };
        core::Burst burst;
        std::memcpy(burst.pos, at, sizeof at);
        burst.launcher = launcher;
        uint8_t out[core::kBurstLen] = {};
        core::EncodeBurst(burst, out);
        if (net::session::IsConnected()) {
            net::session::SendEventRaw(static_cast<uint8_t>(core::kMsgBurst),
                                       out, static_cast<uint8_t>(sizeof out),
                                       kBroadcastSlot);
        }

        const uint8_t me = LocalSlot();
        if (launcher) {
            // The explosives2013 owner owns the Launcher's 2013 ring, cloud and
            // stun judging; do not also run the bow judge here.
            net::match::explosives2013::QueueLauncher(at, me);
        }
        else {
            EnqueueJudge(at, me);
        }
        if (LogCap()) {
            TO1_LOG("[EXPBOW2013] own blast at (%.2f %.2f %.2f) - NEVT_EXPBOW_BURST sent (%s)\n",
                    static_cast<double>(at[0]), static_cast<double>(at[1]),
                    static_cast<double>(at[2]), launcher ? "Launcher" : "Bow");
        }
    }

    void OnEvent(uint8_t senderSlot, const uint8_t* data, uint8_t size)
    {
        if (ExtOwns() || senderSlot >= kMaxNetPlayers) return;
        if (senderSlot == LocalSlot()) return;
        if (!net::player_status::MatchLive()) return;

        core::Burst burst;
        if (!core::DecodeBurst(data, size, burst)) return;
        const uint64_t now = NowMs();
        const core::BurstVerdict verdict = core::Judge(
            static_cast<const core::BurstFilter&>(g_filter[senderSlot]),
            now, burst.pos);
        if (verdict != core::BurstVerdict::kAccept)
            return;
        core::Accept(g_filter[senderSlot], now, burst.pos);

        if (burst.launcher) {
            net::match::explosives2013::QueueLauncher(burst.pos, senderSlot);
            return;
        }
        EnqueueJudge(burst.pos, senderSlot);

        // A carrier copy is only safe where its engine explosion cannot also
        // damage us: the bow's 2013 ring owns the close-in damage.
        float self[3] = {};
        if (LocalPos(self)) {
            const float dx = self[0] - burst.pos[0];
            const float dy = self[1] - burst.pos[1];
            const float dz = self[2] - burst.pos[2];
            if (dx * dx + dy * dy + dz * dz <= 9.0f * 9.0f)
                return;
        }
        SpawnCarrierFx(burst.pos);
    }

    void Tick()
    {
        if (ExtOwns()) return;
        EnsureHook();
        const uint64_t frame = NowFrame();
        const uint64_t now = NowMs();

        if (!net::player_status::MatchLive()) {
            g_heldUntilFrame = 0;
            g_lastGun = 0;
            g_seenSeq = g_arrowSeq.load(std::memory_order_relaxed);
            for (auto& tr : g_trackers) tr = core::ArrowTracker{};
            std::memset(g_trackerLauncher, 0, sizeof g_trackerLauncher);
            ProcessJudges(now);
            return;
        }

        const uint64_t weapon = net::engine::GetPlayerWeaponId(
            static_cast<uintptr_t>(::engine::local_player::Ptr()));
        if (ArrowGun(weapon)) {
            g_heldUntilFrame = frame + 120;   // 2 s at 60 fps
            g_lastGun = weapon;
        }

        float self[3] = {};
        const float* shooterNow = LocalPos(self) ? self : nullptr;
        TickTrackedArrows(frame, shooterNow);
        ProcessJudges(now);
    }

    void Reset()
    {
        if (ExtOwns()) return;
        for (auto& f : g_filter) f = core::BurstFilter{};
        for (auto& tr : g_trackers) tr = core::ArrowTracker{};
        std::memset(g_trackerLauncher, 0, sizeof g_trackerLauncher);
        std::memset(g_arrowRing, 0, sizeof g_arrowRing);
        g_arrowSeq.store(0, std::memory_order_relaxed);
        g_seenSeq = 0;
        g_heldUntilFrame = 0;
        g_lastGun = 0;
        for (Judge& j : g_judges) j = Judge{};
        g_logN = 0;
    }

} // namespace net::match::expbow2013
