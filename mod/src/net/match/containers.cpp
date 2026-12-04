#include "containers.hpp"

#include "containers-core.hpp"

#include "loader/boot.hpp"
#include "log.hpp" // script.hpp template diagnostics
#include "engine/flag.hpp"
#include "engine/frame.hpp"
#include "engine/local-player.hpp"
#include "engine/ptr.hpp"
#include "engine/script.hpp"
#include "net/game/player-status.hpp"
#include "net/match/net-player.hpp"
#include "net/online/net-session.hpp"
#include "net/protocol/net-protocol.hpp"

#include <windows.h>

#include <algorithm>
#include <cmath>
#include <cstdint>
#include <cstdio>
#include <cstring>
#include <string>

namespace net::match::containers {

    namespace {

        namespace core = net::match::containers::core;

        constexpr int   kLogCap = 40;
        constexpr int   kRefMax = 4;
        constexpr float kCoordMax = 100000.0f;

        // The ext's fixed candidate list. -1 means the object's own locator.
        const char* const kJoints[] = {
            "drawer", "cab-r", "cab-l", "cab-r-short",
            "cab-l-short", "door", "door-l", "door-r", "handle"
        };

        struct OwnedDef {
            std::string name;
            float       p[3] = {};
            float       lift = 0.0f;
        };

        struct Registration {
            OwnedDef defs[core::kCL_MAX];
            int      n = 0;
            bool     have = false;
        };

        struct RefPose {
            float w[8] = {};
            int   joint = -1;
        };

        struct TakenTx {
            uint8_t  ci = 0;
            uint8_t  roll = 0;
            uint8_t  left = 0;
            uint64_t at = 0;
        };

        struct State {
            uint32_t seed = 0;
            bool     active = false;
            uint64_t liveMs = 0;
            uint64_t seedTxMs = 0;
            uint64_t seedRqMs = 0;
            uint64_t seedUntilMs = 0;
            int      n = 0;

            OwnedDef defs[core::kCL_MAX];
            core::ContainerState c[core::kCL_MAX];
            RefPose  refs[core::kCL_MAX][kRefMax];
            int      nref[core::kCL_MAX] = {};
            bool     refDone[core::kCL_MAX] = {};
            bool     kill[core::kCL_MAX] = {};
            bool     moved[core::kCL_MAX] = {};
            uint64_t handle[core::kCL_MAX] = {};
            int      item[core::kCL_MAX] = {};
            TakenTx  tx[8];
        };

        Registration g_reg;
        State        g;
        int          g_logN = 0;

        bool ExtOwns() noexcept { return boot::ExtLoaded(); }

        bool LogCap() noexcept { return g_logN < kLogCap ? (++g_logN, true) : false; }

        uint64_t NowMs() noexcept
        {
            const double ms = engine::frame::NowMs();
            return ms > 0.0 ? static_cast<uint64_t>(ms) : 0ull;
        }

        bool Sidecar(const char* file) noexcept { return engine::flag::Present(file); }

        bool OptIn() noexcept { return Sidecar(core::kOptIn); }

        bool Finite3(const float p[3]) noexcept
        {
            return p && std::isfinite(p[0]) && std::isfinite(p[1]) && std::isfinite(p[2]);
        }

        bool ValidDef(const ContainerDef& d) noexcept
        {
            if (!d.name || !*d.name)
                return false;
            if (!Finite3(d.p) || !std::isfinite(d.lift))
                return false;
            if (std::fabs(d.p[0]) > kCoordMax || std::fabs(d.p[1]) > kCoordMax
                || std::fabs(d.p[2]) > kCoordMax || std::fabs(d.lift) > kCoordMax)
                return false;
            return true;
        }

        void ClearRuntime()
        {
            if (g.active && LogCap())
                TO1_LOG("[CLOOT] match over - runtime state cleared\n");
            g = State{};
        }

        void Send(const uint8_t* body, uint8_t len) noexcept
        {
            ::net::session::SendEventRaw(core::kMsgCLOOT, body, len, kBroadcastSlot);
        }

        void SendSeed() noexcept
        {
            uint8_t body[core::kSeedLen] = {};
            core::EncodeSeed(g.seed, body);
            Send(body, static_cast<uint8_t>(sizeof body));
        }

        void SendAsk() noexcept
        {
            uint8_t body[core::kAskLen] = {};
            core::EncodeAsk(body);
            Send(body, static_cast<uint8_t>(sizeof body));
        }

        void QueueTaken(int ci, int roll, uint64_t now) noexcept
        {
            for (auto& t : g.tx) {
                if (t.left)
                    continue;
                t.ci = static_cast<uint8_t>(ci);
                t.roll = static_cast<uint8_t>(roll);
                t.left = 3;
                t.at = now;
                return;
            }
        }

        bool ReadLocatorWords(uintptr_t locator, float out[8]) noexcept
        {
            if (!locator || locator == static_cast<uintptr_t>(-1))
                return false;
            const uintptr_t pos = ::LOCATOR::GET_LOCATOR_POSITION_PTR(locator);
            const uintptr_t rot = DC::Call<"get-locator-rotation">(locator);
            if (!engine::ptr::Readable(pos, 12) || !engine::ptr::Readable(rot, 16))
                return false;
            std::memcpy(out, reinterpret_cast<const void*>(pos), 12);
            out[3] = 0.0f;
            std::memcpy(out + 4, reinterpret_cast<const void*>(rot), 16);
            for (int i = 0; i < 8; ++i) {
                if (!std::isfinite(out[i]) || std::fabs(out[i]) > kCoordMax)
                    return false;
            }
            const float qn = out[4] * out[4] + out[5] * out[5]
                           + out[6] * out[6] + out[7] * out[7];
            return qn > 0.25f && qn < 4.0f;
        }

        uintptr_t PartLocator(const OwnedDef& def, int joint) noexcept
        {
            const StringId64 object = SID(def.name.c_str());
            if (joint < 0)
                return ::LOCATOR::GET_LOCATOR(object);
            return ::LOCATOR::GET_JOINT_LOCATOR(object, SID(kJoints[joint]));
        }

        void CaptureRefs(int ci)
        {
            g.refDone[ci] = true;
            g.nref[ci] = 0;
            char list[160] = {};
            for (int k = -1; k < static_cast<int>(sizeof(kJoints) / sizeof(kJoints[0]))
                 && g.nref[ci] < kRefMax; ++k) {
                float w[8] = {};
                if (!ReadLocatorWords(PartLocator(g.defs[ci], k), w))
                    continue;
                RefPose& ref = g.refs[ci][g.nref[ci]];
                std::memcpy(ref.w, w, sizeof ref.w);
                ref.joint = k;
                ++g.nref[ci];
                const char* part = k < 0 ? "<object>" : kJoints[k];
                const size_t used = std::strlen(list);
                if (used + std::strlen(part) + 2 < sizeof list)
                    std::snprintf(list + used, sizeof list - used, " %s", part);
            }
            if (LogCap()) {
                TO1_LOG("[CLOOT] %s follows %d moving part(s):%s\n",
                        g.defs[ci].name.c_str(), g.nref[ci], g.nref[ci] ? list : " none (the loot stays put)");
            }
        }

        void Follow(int ci)
        {
            if (Sidecar(core::kNoFollow) || !g.nref[ci] || !g.handle[ci])
                return;
            float cur[8] = {};
            if (!ReadLocatorWords(::LOCATOR::GET_LOCATOR(static_cast<StringId64>(g.handle[ci])), cur))
                return;

            const OwnedDef& def = g.defs[ci];
            const float p0[3] = { def.p[0], def.p[1] + def.lift, def.p[2] };
            float best[3] = { p0[0], p0[1], p0[2] };
            float bm = 0.0f;
            int   bk = -1;
            for (int k = 0; k < g.nref[ci]; ++k) {
                const RefPose& ref = g.refs[ci][k];
                float w[8] = {};
                if (!ReadLocatorWords(PartLocator(def, ref.joint), w))
                    continue;
                float target[3] = {};
                const float m = core::FollowTarget(ref.w, w, p0, target);
                if (m > 0.004f && m < 3.0f && m > bm) {
                    bm = m;
                    bk = k;
                    std::memcpy(best, target, sizeof best);
                }
            }
            if (bk < 0 && !g.moved[ci])
                return;

            const float dx = best[0] - cur[0];
            const float dy = best[1] - cur[1];
            const float dz = best[2] - cur[2];
            if (dx * dx + dy * dy + dz * dz < 0.0004f) {
                if (bk < 0)
                    g.moved[ci] = false;
                return;
            }
            if (!g.moved[ci] && bk >= 0 && LogCap()) {
                TO1_LOG("[CLOOT] %s opens (%s moved the pickup spot %.2f m) - the pickup follows it\n",
                        def.name.c_str(), g.refs[ci][bk].joint < 0 ? "<object>"
                                                                 : kJoints[g.refs[ci][bk].joint],
                        static_cast<double>(bm));
            }
            g.moved[ci] = bk >= 0;

            float q[4] = { cur[4], cur[5], cur[6], cur[7] };
            const float qn = q[0] * q[0] + q[1] * q[1] + q[2] * q[2] + q[3] * q[3];
            if (!(qn > 0.25f && qn < 4.0f)) {
                q[0] = q[1] = q[2] = 0.0f;
                q[3] = 1.0f;
            }
            const uint64_t frame = MEMORY::ALLOC_BOUND_FRAME(
                Vector3(best[0], best[1], best[2]),
                Quaternion(q[0], q[1], q[2], q[3]));
            if (frame)
                ::LOCATOR::SET_OBJECT_LOCATOR(static_cast<StringId64>(g.handle[ci]), frame);
        }

        void KillLocal(int ci) noexcept
        {
            const uint64_t h = g.handle[ci];
            g.handle[ci] = 0;
            if (h && ::ENTITY::DOES_EXIST(static_cast<StringId64>(h)))
                DC::Call<"kill-entity">(static_cast<StringId64>(h));
        }

        void TakenLocal(int ci, uint64_t now, uint32_t seed) noexcept
        {
            const int roll = g.c[ci].rolls - 1;
            if (roll < 0)
                return;
            core::NoteTaken(g.c[ci], roll, now, seed, ci);
            if (g.handle[ci] && ::ENTITY::DOES_EXIST(static_cast<StringId64>(g.handle[ci])))
                KillLocal(ci);
            g.item[ci] = core::kEmptyLoot;
            QueueTaken(ci, roll, now);
            if (LogCap()) {
                TO1_LOG("[CLOOT] %s roll %d taken - respawn in %.0f s\n",
                        g.defs[ci].name.c_str(), roll,
                        static_cast<double>(core::DelayMs(seed, ci, roll)) / 1000.0);
            }
        }

        bool Authority() noexcept
        {
            return ::net::session::Role() != NetRole::Client;
        }

        bool SenderNear(int ci, uint8_t slot) noexcept
        {
            const NetPlayer& peer = NetPlayers::BySlot(static_cast<int>(slot));
            if (!peer.IsActiveRemote() || !peer.hasState)
                return false;
            const PlayerNetState& s = peer.State();
            const float dx = s.posX - g.defs[ci].p[0];
            const float dy = s.posY - g.defs[ci].p[1];
            const float dz = s.posZ - g.defs[ci].p[2];
            return dx * dx + dz * dz <= 16.0f * 16.0f && std::fabs(dy) <= 8.0f;
        }

        void Begin(uint64_t now)
        {
            g.liveMs = now;
            g.n = g_reg.have ? g_reg.n : 0;
            for (int i = 0; i < g.n; ++i) {
                g.defs[i] = g_reg.defs[i];
                g.c[i] = core::ContainerState{};
                g.c[i].taken = -1;
                g.c[i].due = now + core::kCL_START_MS + 250ull * static_cast<uint64_t>(i);
            }
            g.active = g.n > 0;
            if (LogCap()) {
                TO1_LOG("[CLOOT] match live: %d registered container(s)%s\n",
                        g.n, g.n ? "" : " - no map registration, untouched");
            }
        }

    } // namespace

    bool RegisterMap(const ContainerDef* defs, int n)
    {
        if (ExtOwns())
            return false;
        if (!defs || n < 1 || n > core::kCL_MAX)
            return false;
        OwnedDef copy[core::kCL_MAX];
        for (int i = 0; i < n; ++i) {
            if (!ValidDef(defs[i]))
                return false;
            copy[i].name = defs[i].name;
            std::memcpy(copy[i].p, defs[i].p, sizeof copy[i].p);
            copy[i].lift = defs[i].lift;
        }
        for (int i = 0; i < n; ++i)
            g_reg.defs[i] = copy[i];
        g_reg.n = n;
        g_reg.have = true;
        return true;
    }

    void OnEvent(uint8_t senderSlot, const uint8_t* data, uint8_t size)
    {
        if (ExtOwns() || !data || !OptIn())
            return;
        if (!net::player_status::MatchLive())
            return;
        const int me = ::net::session::MySlot();
        if (me >= 0 && static_cast<int>(senderSlot) == me)
            return;
        if (senderSlot >= kMaxNetPlayers)
            return;

        core::Wire w;
        if (!core::Decode(data, size, w))
            return;
        const uint64_t now = NowMs();

        if (w.op == core::kAskSeed) {
            if (Authority() && g.seed) {
                SendSeed();
                if (LogCap())
                    TO1_LOG("[CLOOT] seed %08x sent to slot %u (asked)\n", g.seed, static_cast<unsigned>(senderSlot));
            }
            return;
        }
        if (w.op == core::kSeed) {
            // The host is slot 0 in this protocol (see net-replication.cpp). The
            // first non-zero seed seen wins; a forged one is ignored.
            if (senderSlot != 0 || !w.seed)
                return;
            if (!g.seed) {
                g.seed = w.seed;
                g.seedUntilMs = 0;
                if (LogCap())
                    TO1_LOG("[CLOOT] seed %08x from slot %u\n", g.seed, static_cast<unsigned>(senderSlot));
            } else if (g.seed != w.seed && LogCap()) {
                TO1_LOG("[CLOOT] seed %08x from slot %u differs from ours %08x - ignored\n",
                        w.seed, static_cast<unsigned>(senderSlot), g.seed);
            }
            return;
        }
        if (w.op != core::kTaken || !g.active || !g.seed)
            return;
        if (w.ci >= g.n || w.roll > g.c[w.ci].rolls)
            return;
        if (!SenderNear(w.ci, senderSlot)) {
            if (LogCap()) {
                TO1_LOG("[CLOOT] taken %s roll %u from slot %u dropped (bad roll / too far)\n",
                        g.defs[w.ci].name.c_str(), static_cast<unsigned>(w.roll), static_cast<unsigned>(senderSlot));
            }
            return;
        }
        const bool wasHold = g.c[w.ci].st == core::kHold
                          && g.c[w.ci].rolls - 1 == static_cast<int>(w.roll);
        core::NoteTaken(g.c[w.ci], w.roll, now, g.seed, w.ci);
        if (wasHold) {
            g.kill[w.ci] = true;
            if (LogCap()) {
                TO1_LOG("[CLOOT] %s roll %u taken by slot %u - our copy removed, respawn in %.0f s\n",
                        g.defs[w.ci].name.c_str(), static_cast<unsigned>(w.roll), static_cast<unsigned>(senderSlot),
                        static_cast<double>(core::DelayMs(g.seed, w.ci, w.roll)) / 1000.0);
            }
        }
    }

    void Tick()
    {
        if (ExtOwns())
            return;
        const bool live = net::player_status::MatchLive();
        if (!live || !OptIn()) {
            if (g.liveMs)
                ClearRuntime();
            return;
        }
        const uint64_t now = NowMs();
        if (!g.liveMs)
            Begin(now);
        if (!g.active)
            return;

        // The stored lift is used as-is. The async static-world height probe has
        // no accepted native seam in this worktree, so it is intentionally absent.
        (void)Sidecar(core::kNoHeight);

        if (Authority()) {
            if (!g.seed) {
                g.seed = static_cast<uint32_t>(
                    core::Mix(now * 0x9E3779B97F4A7C15ULL ^ static_cast<uint64_t>(::GetCurrentProcessId())));
                if (!g.seed)
                    g.seed = 1;
                g.seedTxMs = 0;
                g.seedUntilMs = now + 60000;
                if (LogCap())
                    TO1_LOG("[CLOOT] seed %08x (we host)\n", g.seed);
            }
            if (g.seed && now < g.seedUntilMs && now >= g.seedTxMs) {
                SendSeed();
                g.seedTxMs = now + 5000;
            }
        } else if (!g.seed && now - g.liveMs > 3000 && now >= g.seedRqMs) {
            SendAsk();
            g.seedRqMs = now + 3000;
        }

        for (auto& t : g.tx) {
            if (!t.left || now < t.at)
                continue;
            uint8_t body[core::kTakenLen] = {};
            core::EncodeTaken(t.ci, t.roll, body);
            Send(body, static_cast<uint8_t>(sizeof body));
            t.at = now + (t.left == 3 ? 250ull : 500ull);
            --t.left;
        }

        if (!g.seed || now - g.liveMs < static_cast<uint64_t>(core::kCL_START_MS)
            || !engine::local_player::Ptr())
            return;

        for (int i = 0; i < g.n; ++i) {
            core::ContainerState& c = g.c[i];
            if (g.kill[i]) {
                g.kill[i] = false;
                KillLocal(i);
            }
            if (c.st == core::kCool) {
                if (core::CoolElapsed(c, now))
                    c.st = core::kWait;
                else
                    continue;
            }
            if (c.st == core::kHold) {
                if (now - c.spawned_ms > 300)
                    Follow(i);
                if (now - c.spawned_ms > 800 && g.handle[i]
                    && !::ENTITY::DOES_EXIST(static_cast<StringId64>(g.handle[i])))
                    TakenLocal(i, now, g.seed);
                continue;
            }
            if (!core::RollReady(c, now))
                continue;
            if (!g.refDone[i])
                CaptureRefs(i);

            const int roll = c.rolls++;
            const int li = core::LootIndex(g.seed, i, roll);
            const core::Loot& loot = core::LootAt(li);
            g.item[i] = li;
            const uint64_t delay = core::DelayMs(g.seed, i, roll);
            if (!loot.item) {
                c.st = core::kCool;
                c.due = now + delay;
                if (LogCap()) {
                    TO1_LOG("[CLOOT] %s roll %d -> empty (re-roll in %.0f s)\n",
                            g.defs[i].name.c_str(), roll, static_cast<double>(delay) / 1000.0);
                }
                continue;
            }
            if (core::ShouldSkipTakenRoll(c, roll)) {
                c.st = core::kCool;
                c.due = now + delay;
                if (LogCap()) {
                    TO1_LOG("[CLOOT] %s roll %d -> %s was already taken - respawn in %.0f s\n",
                            g.defs[i].name.c_str(), roll, loot.item, static_cast<double>(delay) / 1000.0);
                }
                continue;
            }

            // Ammo is spawned as the core item/count: no accepted native seam maps
            // a generic ammo roll to a gun the local player carries.
            const float p[3] = { g.defs[i].p[0], g.defs[i].p[1] + g.defs[i].lift, g.defs[i].p[2] };
            const uint64_t h = DC::Call_V2<"spawn-item-pickup">(
                SID(loot.item),
                MEMORY::ALLOC_BOUND_FRAME(Vector3(p[0], p[1], p[2]), Quaternion()),
                loot.count, 1, 0);
            if (!h || h == static_cast<uint64_t>(-1)) {
                ++c.fails;
                c.st = core::kCool;
                c.due = now + 10000;
                --c.rolls; // the same roll again, not a consumed one
                if (LogCap()) {
                    TO1_LOG("[CLOOT] %s roll %d -> %s x%u spawn failed (%llx), try %u/%d\n",
                            g.defs[i].name.c_str(), roll, loot.item, static_cast<unsigned>(loot.count),
                            static_cast<unsigned long long>(h), static_cast<unsigned>(c.fails), core::kFailMax);
                }
                continue;
            }
            g.handle[i] = h;
            g.moved[i] = false;
            c.st = core::kHold;
            c.spawned_ms = now;
            if (LogCap()) {
                TO1_LOG("[CLOOT] %s roll %d -> %s x%u at %.1f %.1f %.1f (handle %llx)\n",
                        g.defs[i].name.c_str(), roll, loot.item, static_cast<unsigned>(loot.count),
                        static_cast<double>(p[0]), static_cast<double>(p[1]), static_cast<double>(p[2]),
                        static_cast<unsigned long long>(h));
            }
        }
    }

    bool ClContainerNear(const float* p, float r)
    {
        if (!p) return true;
        if (g.n <= 0) return true;                 // unknown map/table: old rule, everything blocked
        if (g.n > core::kCL_MAX) return true;
        const float r2 = r * r;
        for (int i = 0; i < g.n; ++i) {
            const float* q = g.defs[i].p;
            const float dx = q[0] - p[0], dz = q[2] - p[2], dy = q[1] - p[1];
            if (dx * dx + dz * dz <= r2 && dy > -2.5f && dy < 2.5f) return true;
        }
        return false;
    }

    void Reset()
    {
        if (ExtOwns())
            return;
        ClearRuntime();
        g_logN = 0;
        engine::flag::Reset();
    }

} // namespace net::match::containers
