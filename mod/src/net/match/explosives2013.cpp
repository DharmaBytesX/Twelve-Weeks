#include "explosives2013.hpp"

#include "explosives2013-core.hpp"

#include "loader/boot.hpp"
#include "log.hpp" // script.hpp template diagnostics
#include "engine/exe_side.hpp"
#include "engine/flag.hpp"
#include "engine/frame.hpp"
#include "engine/local-player.hpp"
#include "engine/ptr.hpp"
#include "engine/raycast.hpp"
#include "engine/script.hpp"
#include "net/game/net-engine.hpp"
#include "net/game/player-status.hpp"
#include "net/match/hit-rel.hpp"
#include "net/match/net-player.hpp"
#include "net/online/net-session.hpp"

#include <algorithm>
#include <cmath>
#include <cstdint>
#include <cstdio>
#include <cstring>

namespace net::match::explosives2013 {

    namespace {

        namespace core = net::match::explosives2013::core;

        struct Burst {
            uint8_t  kind = core::kNone;
            uint8_t  thrower = 0xFF;
            bool     launcher = false; // ring selection: Launcher PLAYER ring
            uint64_t ms = 0;
            float    pos[3] = {};
        };

        struct LauncherBurst {
            uint8_t  thrower = 0xFF;
            uint64_t ms = 0;
            float    pos[3] = {};
        };

        constexpr int kMaxBursts = 8;
        constexpr int kMaxLauncher = 8;
        constexpr int kMaxFireFields = 16;
        constexpr uint64_t kBurstTtlMs = 15000;
        constexpr uint64_t kFireLifeMs = 14000;
        constexpr uint64_t kFireTickCooldownMs = 250;
        constexpr int kLogCap = 40;

        Burst         g_bursts[kMaxBursts];
        int           g_burstN = 0;
        LauncherBurst g_launch[kMaxLauncher];
        int           g_launchN = 0;

        core::FireField g_fires[kMaxFireFields];
        int             g_fireN = 0;
        uint64_t        g_fireTickMs[kMaxNetPlayers] = {}; // per-victim cooldown (local is kMaxNetPlayers-1 slot unused; use local-only)

        uint64_t g_lastLocalFireMs = 0;
        float    g_lastLocalHp = -1.0f;
        uint64_t g_lastLocalFireLogMs = 0;

        int g_logN = 0;

        bool ExtOwns() noexcept { return boot::ExtLoaded(); }
        bool LogCap() noexcept { return g_logN < kLogCap ? (++g_logN, true) : false; }

        uint64_t NowMs() noexcept
        {
            const double ms = ::engine::frame::NowMs();
            return ms > 0.0 ? static_cast<uint64_t>(ms) : 0ull;
        }

        bool SidecarPresent(const char* name) noexcept
        {
            return ::engine::flag::Present(name, 120);
        }

        bool Off() noexcept
        {
            return SidecarPresent(core::kOff);
        }

        bool OldMolotov() noexcept
        {
            return SidecarPresent(core::kOldMolotov);
        }

        bool No2013Fire() noexcept
        {
            return SidecarPresent(core::kNo2013);
        }

        bool NoFireHot() noexcept
        {
            return SidecarPresent(core::kNoFireHot);
        }

        bool NailKills() noexcept
        {
            return SidecarPresent(core::kNailKills);
        }

        float Finite3(const float p[3]) noexcept
        {
            return p[0] + p[1] + p[2];
        }

        bool ValidPos(const float p[3]) noexcept
        {
            return p && std::isfinite(Finite3(p));
        }

        void ClearBurst(Burst& b) noexcept { b = Burst{}; }
        void ClearLauncher(LauncherBurst& b) noexcept { b = LauncherBurst{}; }

        void PruneBursts(uint64_t now) noexcept
        {
            for (int i = 0; i < kMaxBursts; ++i) {
                if (g_bursts[i].kind == core::kNone) continue;
                if (g_bursts[i].ms && now - g_bursts[i].ms > kBurstTtlMs)
                    ClearBurst(g_bursts[i]);
            }
            for (int i = 0; i < kMaxLauncher; ++i) {
                if (g_launch[i].ms == 0) continue;
                if (now - g_launch[i].ms > kBurstTtlMs)
                    ClearLauncher(g_launch[i]);
            }
        }

        void PruneFires(uint64_t now) noexcept
        {
            for (int i = 0; i < kMaxFireFields; ++i) {
                if (g_fires[i].ms == 0) continue;
                if (now - g_fires[i].ms > kFireLifeMs)
                    g_fires[i] = core::FireField{};
            }
        }

        int PushBurst(const Burst& in) noexcept
        {
            // Replace oldest slot.
            int k = 0;
            uint64_t best = UINT64_MAX;
            for (int i = 0; i < kMaxBursts; ++i) {
                if (g_bursts[i].kind == core::kNone) { k = i; break; }
                if (g_bursts[i].ms < best) { best = g_bursts[i].ms; k = i; }
            }
            g_bursts[k] = in;
            return k;
        }

        int PushLauncher(const LauncherBurst& in) noexcept
        {
            int k = 0;
            uint64_t best = UINT64_MAX;
            for (int i = 0; i < kMaxLauncher; ++i) {
                if (g_launch[i].ms == 0) { k = i; break; }
                if (g_launch[i].ms < best) { best = g_launch[i].ms; k = i; }
            }
            g_launch[k] = in;
            return k;
        }

        void PushFireField(int slot, const float pos[3], uint64_t now) noexcept
        {
            if (!ValidPos(pos)) return;
            int k = 0;
            uint64_t best = UINT64_MAX;
            for (int i = 0; i < kMaxFireFields; ++i) {
                if (g_fires[i].ms == 0) { k = i; break; }
                if (g_fires[i].ms < best) { best = g_fires[i].ms; k = i; }
            }
            g_fires[k].ms = now;
            g_fires[k].slot = slot;
            g_fires[k].at[0] = pos[0];
            g_fires[k].at[1] = pos[1];
            g_fires[k].at[2] = pos[2];
        }

        bool LocalPos(float out[3]) noexcept
        {
            if (!out) return false;
            // Prefer locator/script position via local player ptr; fall back to player-position.
            const uintptr_t lp = ::engine::local_player::Ptr();
            if (lp && ::engine::ptr::Readable(lp + 0x100, 0x20)) {
                // Read transform position from known player offset used elsewhere: +0x100 has pos in some builds,
                // but avoid guessing raw offsets; use script call.
            }
            const uint64_t pos = DC::Call<"player-position">();
            if (!pos || pos == ~0ULL) return false;
            if (!::engine::ptr::Readable(static_cast<uintptr_t>(pos), 12)) return false;
            const float* p = reinterpret_cast<const float*>(static_cast<uintptr_t>(pos));
            if (!std::isfinite(p[0] + p[1] + p[2])) return false;
            out[0] = p[0]; out[1] = p[1]; out[2] = p[2];
            return true;
        }

        float LocalHp() noexcept
        {
            return ::engine::local_player::Health();
        }

        float SkillScale(int slot, bool molotov) noexcept
        {
            // Conservative default: no skill scaling unless we can prove teammate/self relationship.
            (void)slot; (void)molotov;
            return 1.0f;
        }

        bool IsSelfThrower(uint8_t slot) noexcept
        {
            const int me = net::session::MySlot();
            return me >= 0 && slot == static_cast<uint8_t>(me);
        }

        bool IsTeammateThrower(uint8_t slot) noexcept
        {
            if (slot >= kMaxNetPlayers) return false;
            return NetPlayers::SlotIsFriendly(static_cast<int>(slot));
        }

        const char* KindName(int kind) noexcept
        {
            switch (kind) {
            case core::kNail: return "nail bomb";
            case core::kMolo: return "molotov";
            case core::kStun: return "stun";
            case core::kPBomb: return "placed nail bomb";
            case core::kLaunch: return "launcher";
            default: return "explosive";
            }
        }

        uint64_t WeaponSidFor(int kind, uint8_t slot) noexcept
        {
            (void)slot;
            switch (kind) {
            case core::kMolo: return SID("molotov");
            case core::kNail: return SID("pipe-bomb-explosion");
            case core::kPBomb: return SID("pipe-bomb-explosion");
            case core::kLaunch: return SID("gren-launcher-explosion-factions");
            default: return 0;
            }
        }

        bool ProbeClear(const core::Point& origin, const core::Point& probe,
                        float& tOut) noexcept
        {
            tOut = -2.0f;
            Vector3 from{ origin.x, origin.y, origin.z };
            Vector3 to{ probe.x, probe.y, probe.z };
            const uint64_t job = ::engine::raycast::KickWorldRay(from, to);
            if (!job) {
                // No job: do not count as hidden block.
                tOut = -1.0f;
                return true;
            }
            // Read on next frame in ext; in this owner, attempt a few reads in the same tick window.
            // If unavailable, fail closed (not reached) to avoid damage through unknown geometry.
            for (int i = 0; i < 4; ++i) {
                const float t = ::engine::raycast::RayT(job);
                if (t >= -1.5f) {
                    tOut = t;
                    if (t < 0.0f || t >= 0.999f) return true;
                    return false;
                }
                // No result yet.
            }
            return false;
        }

        void SendBlastResult(uint8_t thrower, const core::BlastResult& r) noexcept
        {
            if (IsSelfThrower(thrower)) return;
            if (thrower >= kMaxNetPlayers) return;
            if (!net::session::IsConnected()) return;
            uint8_t out[5] = {};
            core::EncodeResult(r, out);
            net::session::SendEventRaw(kMsgBlastRes, out, sizeof out, thrower);
        }

        void ApplyLocalBlastDamage(const Burst& b, int reached, int band, float dmg,
                                   float absorbed) noexcept
        {
            const float hp = LocalHp();
            if (!(hp > 0.0f) || !(dmg > 0.0f)) return;

            const uint64_t weapon = WeaponSidFor(b.kind, b.thrower);
            const uintptr_t target = NetPlayers::LocalPtr();
            uintptr_t attacker = 0;
            if (b.thrower < kMaxNetPlayers)
                attacker = NetPlayers::BySlot(b.thrower).Ptr();
            if (!attacker && IsSelfThrower(b.thrower))
                attacker = target;

            if (target && attacker) {
                // Let the engine apply damage; down/kill rules are engine-owned here.
                // Nail/pbomb can be tuned by sidecar; default to non-kill down behavior by capping.
                float apply = dmg;
                if ((b.kind == core::kNail || b.kind == core::kPBomb || b.kind == core::kLaunch)
                    && !NailKills() && band == core::kKill) {
                    apply = std::min(hp - 1.0f, 199.0f);
                    if (apply < 1.0f) apply = 1.0f;
                }
                net::engine::FireAttack(target, attacker, weapon, 0, apply, false);
                if (LogCap()) {
                    TO1_LOG("[EXP2013] %s from slot %u: band=%s reached=%d dmg=%.0f absorbed=%.0f\n",
                            KindName(b.kind), static_cast<unsigned>(b.thrower),
                            core::RingName(band), reached, static_cast<double>(dmg),
                            static_cast<double>(absorbed));
                }
            }

            core::BlastResult r;
            r.kind = b.kind;
            r.reached = reached;
            r.band = band;
            r.damage = dmg;
            r.absorbed = absorbed;
            SendBlastResult(b.thrower, r);
        }

        void JudgeBurst(const Burst& b) noexcept
        {
            if (Off() || OldMolotov()) return;
            if (!net::player_status::MatchLive()) return;
            if (b.kind == core::kMolo && No2013Fire()) {
                // Still allow fire fields? No2013 disables 2013 molotov behavior in ext; keep inert for damage.
            }

            float pos[3] = {};
            if (!LocalPos(pos)) return;
            const float hp = LocalHp();
            if (!(hp > 0.0f)) return;

            const core::Point burst{ b.pos[0], b.pos[1], b.pos[2] };
            const core::Point feet{ pos[0], pos[1], pos[2] };
            const core::Point body{ pos[0], pos[1] + 0.9f, pos[2] };

            // Friendly fire: ignore teammate bursts except self? ext ignored teammate.
            if (!IsSelfThrower(b.thrower) && b.thrower < kMaxNetPlayers && IsTeammateThrower(b.thrower)) {
                return;
            }

            const float scale = SkillScale(b.thrower, b.kind == core::kMolo);
            const core::Ring& ring = core::RingFor(b.kind, b.launcher);
            const float reach = ring.r3 * scale + 1.0f;
            const float dist = core::DistanceWithLag(burst, body, core::Point{0,0,0});
            if (dist > reach) return;

            core::Point origins[core::kOrigins];
            core::OriginPoints(burst, body, b.kind, origins);

            int reached = 0;
            int bestBand = core::kOut;
            const int nOrigins = (b.kind == core::kMolo) ? core::kOrigins : 3;
            for (int i = 0; i < core::kProbes; ++i) {
                const core::Point probe = core::ProbePoint(feet, burst, i, 1.0f);
                bool clear = false;
                for (int k = 0; k < nOrigins; ++k) {
                    float t = -2.0f;
                    if (ProbeClear(origins[k], probe, t)) { clear = true; break; }
                }
                if (!clear) continue;
                ++reached;
                const float d = core::DistanceWithLag(burst, probe, core::Point{0,0,0});
                const int band = core::BandFor(d, ring, scale);
                if (band > bestBand) bestBand = band;
            }

            float ratio = core::RatioFor(reached, bestBand);
            if (bestBand == core::kOut || ratio < core::kMinRatio) {
                core::BlastResult r;
                r.kind = b.kind; r.reached = reached; r.band = bestBand; r.damage = 0; r.absorbed = 0;
                SendBlastResult(b.thrower, r);
                return;
            }
            if (bestBand == core::kFlinch) {
                core::BlastResult r;
                r.kind = b.kind; r.reached = reached; r.band = bestBand; r.damage = 0; r.absorbed = 0;
                SendBlastResult(b.thrower, r);
                return;
            }

            // Armour is engine-managed; we cannot safely mutate vest/helm internals here.
            // Report absorbed as 0 and let engine absorb through FireAttack where applicable.
            const float rawDmg = core::DamageFor(bestBand, ring, hp, b.launcher, ratio, hp, 100.0f);
            if (rawDmg < 1.0f) return;
            ApplyLocalBlastDamage(b, reached, bestBand, rawDmg, 0.0f);
        }

        void ProcessQueues() noexcept
        {
            if (ExtOwns() || Off() || OldMolotov()) return;
            const uint64_t now = NowMs();
            PruneBursts(now);

            for (int i = 0; i < kMaxBursts; ++i) {
                if (g_bursts[i].kind == core::kNone) continue;
                Burst b = g_bursts[i];
                ClearBurst(g_bursts[i]);
                if (b.kind == core::kMolo) {
                    PushFireField(b.thrower, b.pos, now);
                }
                JudgeBurst(b);
            }
            for (int i = 0; i < kMaxLauncher; ++i) {
                if (g_launch[i].ms == 0) continue;
                LauncherBurst l = g_launch[i];
                ClearLauncher(g_launch[i]);
                Burst b;
                b.kind = core::kLaunch;
                b.thrower = l.thrower;
                b.launcher = true;
                b.ms = l.ms ? l.ms : now;
                std::memcpy(b.pos, l.pos, sizeof b.pos);
                JudgeBurst(b);
            }
        }

        void TickFire() noexcept
        {
            if (ExtOwns() || Off() || OldMolotov() || No2013Fire()) return;
            if (!net::player_status::MatchLive()) return;
            const uint64_t now = NowMs();
            PruneFires(now);

            float pos[3] = {};
            if (!LocalPos(pos)) return;
            const float hp = LocalHp();
            if (!(hp > 0.0f)) {
                g_lastLocalHp = -1.0f;
                return;
            }

            const core::Point feet{ pos[0], pos[1], pos[2] };
            bool inFire = false;
            int src = -1;
            for (int i = 0; i < kMaxFireFields; ++i) {
                if (g_fires[i].ms == 0) continue;
                if (g_fires[i].slot >= 0 && g_fires[i].slot < kMaxNetPlayers
                    && IsTeammateThrower(static_cast<uint8_t>(g_fires[i].slot))) {
                    continue;
                }
                const float scale = 1.0f;
                if (!core::FireReach(g_fires[i], feet, scale)) continue;
                inFire = true;
                src = g_fires[i].slot;
                if (!NoFireHot() && core::HotCore(g_fires[i], feet, scale, now)) {
                    // hot core: allow time-based burn when oracle is silent
                }
            }

            const float prev = g_lastLocalHp;
            g_lastLocalHp = hp;
            if (!inFire || prev < 0.0f) return;

            if (now - g_lastLocalFireMs < kFireTickCooldownMs) return;
            const float gap = g_lastLocalFireMs ? static_cast<float>(now - g_lastLocalFireMs) / 1000.0f : 0.25f;
            g_lastLocalFireMs = now;

            float due = core::FireTick(gap);
            if (!(due > 0.0f)) return;
            const float want = hp - due;
            if (want <= 0.0f) {
                // Lethal fire: apply large damage through engine seam.
                const uintptr_t target = NetPlayers::LocalPtr();
                uintptr_t attacker = target;
                if (src >= 0 && src < kMaxNetPlayers) {
                    uintptr_t p = NetPlayers::BySlot(src).Ptr();
                    if (p) attacker = p;
                }
                net::engine::FireAttack(target, attacker, SID("molotov"), 0, std::max(hp, 200.0f), false);
                return;
            }

            // Best-effort burn: set health via script call when available.
            uint64_t a[2] = { SID("player"), 0 };
            uint32_t bits = 0;
            std::memcpy(&bits, &want, sizeof bits);
            a[1] = bits;
            DC::Call<"set-object-health">(a[0], want);
            if (LogCap() && now - g_lastLocalFireLogMs > 500) {
                g_lastLocalFireLogMs = now;
                TO1_LOG("[EXP2013] fire tick %.1f hp %.1f->%.1f src=%d\n",
                        static_cast<double>(due), static_cast<double>(hp),
                        static_cast<double>(want), src);
            }
        }

    } // namespace

    void QueueLauncher(const float pos[3], uint8_t thrower)
    {
        if (ExtOwns() || Off() || OldMolotov()) return;
        if (!ValidPos(pos)) return;
        LauncherBurst b;
        b.thrower = thrower;
        b.ms = NowMs();
        std::memcpy(b.pos, pos, sizeof b.pos);
        PushLauncher(b);
    }

    void Tick()
    {
        if (ExtOwns()) return;
        if (!net::player_status::MatchLive()) {
            // keep queues bounded but do not process damage outside live match
            PruneBursts(NowMs());
            PruneFires(NowMs());
            g_lastLocalHp = -1.0f;
            return;
        }
        ProcessQueues();
        TickFire();
    }

    void OnEvent(uint8_t senderSlot, const uint8_t* data, uint8_t size)
    {
        if (ExtOwns() || !data) return;
        if (Off() || OldMolotov()) return;
        // Only 0x93 result is owned by this module's OnEvent.
        core::BlastResult r;
        if (!core::DecodeResult(data, size, r)) return;
        if (LogCap()) {
            TO1_LOG("[EXP2013] our %s on slot %u: %u/6 %s dmg=%u abs=%u\n",
                    KindName(r.kind), static_cast<unsigned>(senderSlot),
                    static_cast<unsigned>(r.reached), core::RingName(r.band),
                    static_cast<unsigned>(r.damage), static_cast<unsigned>(r.absorbed));
        }
    }

    void Reset()
    {
        for (auto& b : g_bursts) b = Burst{};
        for (auto& b : g_launch) b = LauncherBurst{};
        for (auto& f : g_fires) f = core::FireField{};
        std::memset(g_fireTickMs, 0, sizeof g_fireTickMs);
        g_burstN = 0;
        g_launchN = 0;
        g_fireN = 0;
        g_lastLocalFireMs = 0;
        g_lastLocalHp = -1.0f;
        g_lastLocalFireLogMs = 0;
        g_logN = 0;
    }

} // namespace net::match::explosives2013
