// Native owner of tools/ext/clipfx.c: fire path, sidearm foley and the
// safetyhook FireEffect watch. Pure decisions live in clipfx-core.hpp.

#include "clipfx.hpp"

#include "log.hpp"          // TO1_LOG must precede engine/script.hpp (it uses it in a template)
#include "engine/script.hpp"
#include "engine/ptr.hpp"
#include "engine/local-player.hpp"
#include "engine/exe_side.hpp"
#include "engine/frame.hpp"
#include "engine/lobby.hpp"
#include "loader/boot.hpp"
#include "net/audio/voipspike.hpp"

#include <windows.h>

#include <safetyhook.hpp>

#include <atomic>
#include <climits>
#include <cmath>
#include <cstddef>
#include <cstdint>
#include <cstdio>
#include <cstdlib>
#include <cstring>

namespace engine::clipfx {

    namespace {

        namespace core = engine::clipfx::core;

        constexpr uintptr_t kFireRva = 0x38a260;    // EffectControl::FireEffect
        constexpr uintptr_t kSlotRva = 0x2b274d8;   // game EffectControl vtable +0x48
        constexpr uintptr_t kCtorRva = 0x1c2ec30;   // EffectAnimInfo ctor
        constexpr uintptr_t kDfltRva = 0x1b04824;   // HandleEvent default case
        constexpr uintptr_t kBaseRva = 0x1b0c160;   // Character base effect-info builder

        using Ctor = void(__fastcall*)(void*);
        using Builder = void(__fastcall*)(void*, void*, void*);

        static const uint8_t kFirePrologue[17] = {
            0x40, 0x53, 0x57, 0x41, 0x54, 0x41, 0x55, 0x41, 0x56,
            0x41, 0x57, 0x48, 0x81, 0xec, 0xb8, 0x04, 0x00
        };
        static const uint8_t kCtorBytes[24] = {
            0x48, 0x89, 0x5c, 0x24, 0x08, 0x48, 0x89, 0x6c, 0x24, 0x10, 0x48, 0x89,
            0x74, 0x24, 0x18, 0x48, 0x89, 0x7c, 0x24, 0x20, 0x41, 0x54, 0x41, 0x56
        };
        // build-202 `T2R_EXE_L` (tlou-ii-l.exe; private asset): exe-l dflt tail 0x6b 0x13 0xd8.
#ifdef T2R_EXE_L
        static const uint8_t kDfltBytes[16] = {
            0x33, 0xd2, 0x48, 0x8d, 0x4d, 0x50, 0x41, 0xb8, 0xb0, 0x03,
            0x00, 0x00, 0xe8, 0x6b, 0x13, 0xd8
        };
#else
        static const uint8_t kDfltBytes[16] = {
            0x33, 0xd2, 0x48, 0x8d, 0x4d, 0x50, 0x41, 0xb8, 0xb0, 0x03,
            0x00, 0x00, 0xe8, 0x6b, 0xcc, 0xd6
        };
#endif
        static const uint8_t kBaseBytes[14] = {
            0x48, 0x83, 0xec, 0x48, 0x48, 0x8b, 0x81, 0xc8, 0x01, 0x00,
            0x00, 0x4d, 0x8b, 0xd8
        };

        // SfxProcess joint fallback (ext clipfx.c install_sfx_joint_fallback):
        // the failed joint-lookup branch of the per-frame position update, the
        // mode-1 locator path it reuses, and the three pinned reads around it.
        static const uint8_t kSjfSite[11] = {
            0x45, 0x84, 0xff, 0x74, 0x63, 0x41, 0xb8, 0x80, 0x00, 0x00, 0x00
        };
        static const uint8_t kSjfLocator[12] = {
            0x48, 0x8d, 0x8f, 0x00, 0x01, 0x00, 0x00, 0x48, 0x8d, 0x54, 0x24, 0x30
        };
        static const uint8_t kSjfOwner[10] = {
            0x48, 0x8b, 0x83, 0x98, 0x01, 0x00, 0x00, 0x48, 0x85, 0xc0
        };
        static const uint8_t kSjfMode[6] = { 0x8b, 0x93, 0xc0, 0x01, 0x00, 0x00 };
        // build-202 `T2R_EXE_L` (tlou-ii-l.exe; private asset): exe-l mode2 0x58 vs 0x50.
#ifdef T2R_EXE_L
        static const uint8_t kSjfMode2[8] = {
            0x85, 0xd2, 0x0f, 0x84, 0x58, 0x02, 0x00, 0x00
        };
#else
        static const uint8_t kSjfMode2[8] = {
            0x85, 0xd2, 0x0f, 0x84, 0x50, 0x02, 0x00, 0x00
        };
#endif
        constexpr uintptr_t kSjfOwnerRva = 0x1ddc32f;
        constexpr uintptr_t kSjfModeRva  = 0x1ddc539;
        constexpr uintptr_t kSjfMode2Rva = 0x1ddc557;

        uint8_t* Exe() noexcept
        {
            static uint8_t* base = reinterpret_cast<uint8_t*>(::GetModuleHandleW(nullptr));
            return base;
        }

        uint64_t Load64(const uint8_t* p) noexcept
        {
            if (!p || !engine::ptr::Readable(reinterpret_cast<uintptr_t>(p), 8))
                return 0;
            return *reinterpret_cast<const uint64_t*>(p);
        }

        uint32_t Load32(const uint8_t* p) noexcept
        {
            if (!p || !engine::ptr::Readable(reinterpret_cast<uintptr_t>(p), 4))
                return 0;
            return *reinterpret_cast<const uint32_t*>(p);
        }

        bool EntryReadable(const Entry* e) noexcept
        {
            if (!e || !engine::ptr::Readable(reinterpret_cast<uintptr_t>(e), sizeof(Entry)))
                return false;
            if (!e->pairs)
                return false;
            const uint32_t n = e->n < core::kPairCap ? e->n : core::kPairCap;
            return engine::ptr::Readable(reinterpret_cast<uintptr_t>(e->pairs),
                                         static_cast<std::size_t>(n) * 16);
        }

        std::atomic<int>   g_ok{ -1 };      // exe code verified (cached)
        std::atomic<int>   g_baseOk{ -1 };
        std::atomic<bool>  g_hookTried{ false };
        std::atomic<bool>  g_installed{ false };
        SafetyHookInline   g_fireHook;

        std::atomic<bool>  g_sjfTried{ false };
        std::atomic<bool>  g_sjfBuildOk{ false };
        SafetyHookMid      g_sjfHook;

        // sp_parity's census / drop callbacks only see events this owner fires.
        std::atomic<FireFilter> g_filter{ nullptr };
        std::atomic<FireSeen>   g_seen{ nullptr };

        // Engine watch: ring written on engine threads, read on the game frame.
        std::atomic<DWORD>    g_oursTid{ 0 };
        std::atomic<int>      g_watch{ 0 };
        std::atomic<uint64_t> g_watchSince{ 0 };
        std::atomic<uint64_t> g_ringSeq{ 0 };
        core::RingEntry       g_ring[core::kRingCap] = {};
        std::atomic<int>      g_verdict[2] = { { -1 }, { -1 } };

        bool OurThread() noexcept
        {
            return ::GetCurrentThreadId() == g_oursTid.load(std::memory_order_acquire);
        }

        void RingAdd(uint64_t name, const uint8_t* obj) noexcept
        {
            const uint64_t seq = g_ringSeq.load(std::memory_order_relaxed) + 1;
            core::RingEntry& r = g_ring[core::RingIndex(seq)];
            r.t60 = 0;                       // publication: no torn reads on the frame thread
            r.name = name;
            r.obj = obj;
            r.t60 = engine::frame::T60() ? engine::frame::T60() : 1;
            g_ringSeq.store(seq, std::memory_order_release);
        }

        uint64_t RingSeq() noexcept { return g_ringSeq.load(std::memory_order_acquire); }

        // ---- persistent entry caches (Reset clears them) ----------------------

        struct JointCache {
            const Entry* src = nullptr;
            uint64_t     fb = 0;
            Entry        e{};
            uint64_t     pairs[core::kPairCap][2] = {};
        };
        JointCache g_jointCache[core::kSelfCache];
        int        g_jointN = 0;
        uint64_t   g_jointLogged[16] = {};
        int        g_jointLoggedN = 0;

        struct SelfCache {
            const Entry* src = nullptr;
            Entry        e{};
            uint64_t     pairs[core::kPairCap][2] = {};
        };
        SelfCache g_selfCache[core::kSelfCache];
        int       g_selfN = 0;

        // ---- sidearm foley state ---------------------------------------------

        struct SidearmEvent {
            std::atomic<int> ready{ 0 };
            int              kind = -1;
            int              own = 0;
            uint8_t*         obj = nullptr;
            uint64_t         handle = 0;
            uint64_t         joint = 0;
            uint32_t         id = 0;
        };
        SidearmEvent          g_queue[core::kQueueCap];
        std::atomic<uint32_t> g_queueW{ 0 };

        struct DiagEvent {
            std::atomic<int> ready{ 0 };
            int              kind = 0;   // 0 spawn culled, 1 play failed, 2 started
            uint32_t         code = 0;
            float            value = 0.0f;
            float            limit = 0.0f;
            char             name[72] = {};
        };
        DiagEvent             g_diag[core::kDiagCap];
        std::atomic<uint32_t> g_diagW{ 0 };

        struct ProcessCheck {
            uint64_t at = 0, handle = 0, joint = 0;
            uint32_t id = 0;
            int      kind = -1, own = 0;
        };
        ProcessCheck g_checks[8];

        core::ReplayLast g_replay[core::kReplaySlots] = {};

        char     g_sidearmNames[core::kSuffixNames][48] = {};
        uint64_t g_sidearmSid[core::kSuffixNames] = {};
        bool     g_sidearmReady = false;

        void InitSidearmNames() noexcept
        {
            if (g_sidearmReady)
                return;
            int n = 0;
            for (int h = 0; h < 2; ++h) {
                core::MakeSidearmName(g_sidearmNames[n++], 48, h, nullptr);
                for (const char* s : { "-military", "-jeans", "-leather" })
                    core::MakeSidearmName(g_sidearmNames[n++], 48, h + 2, s);
                for (const char* s : { "-cotton", "-wind", "-skin", "-parka", "-leather" })
                    core::MakeSidearmName(g_sidearmNames[n++], 48, h + 4, s);
            }
            for (int i = 0; i < static_cast<int>(core::kSuffixNames); ++i)
                g_sidearmSid[i] = SID(g_sidearmNames[i]);
            g_sidearmReady = true;
        }

        const char* KnownSidearmName(const uint8_t* block, char* out,
                                     std::size_t cap) noexcept
        {
            if (!out || !cap)
                return nullptr;
            out[0] = 0;
            if (!block || !engine::ptr::Readable(reinterpret_cast<uintptr_t>(block), 0x88))
                return nullptr;
            const uint64_t sid = *reinterpret_cast<const uint64_t*>(block + 0x80);
            for (int i = 0; i < static_cast<int>(core::kSuffixNames); ++i)
                if (sid && sid == g_sidearmSid[i])
                    return g_sidearmNames[i];
            std::size_t n = 0;
            for (; n + 1 < cap && block[n] >= 0x20 && block[n] < 0x7f; ++n)
                out[n] = static_cast<char>(block[n]);
            out[n] = 0;
            for (int i = 0; i < static_cast<int>(core::kSuffixNames); ++i)
                if (n >= 4 && !std::strcmp(out, g_sidearmNames[i]))
                    return g_sidearmNames[i];
            return nullptr;
        }

        void PushDiag(int kind, uint32_t code, float value, float limit,
                      const char* name) noexcept
        {
            if (!name)
                return;
            const uint32_t w = g_diagW.fetch_add(1, std::memory_order_relaxed) + 1;
            DiagEvent& e = g_diag[w & (core::kDiagCap - 1)];
            if (e.ready.load(std::memory_order_acquire))
                return;                                  // 32 in one frame: drop
            e.kind = kind;
            e.code = code;
            e.value = value;
            e.limit = limit;
            std::snprintf(e.name, sizeof e.name, "%s", name);
            e.ready.store(1, std::memory_order_release);
        }

        void QueueSidearm(int kind, uint8_t* obj, bool own, const void* out,
                          uint64_t joint) noexcept
        {
            if (!obj || kind < 0 || kind >= 6 || OurThread())
                return;
            const uint32_t w = g_queueW.fetch_add(1, std::memory_order_relaxed) + 1;
            SidearmEvent& e = g_queue[w & (core::kQueueCap - 1)];
            if (e.ready.load(std::memory_order_acquire))
                return;                                  // 16 in one frame: drop
            e.obj = obj;
            e.own = own ? 1 : 0;
            e.kind = kind;
            e.joint = joint;
            e.handle = out ? Load64(static_cast<const uint8_t*>(out)) : 0;
            e.id = out ? Load32(static_cast<const uint8_t*>(out) + 8) : 0;
            e.ready.store(1, std::memory_order_release);
        }

        // Our own FireEffect calls are tagged; the watch must only record the
        // engine's dispatch. Called before the trampoline, like ext's hook.
        void* FireEffectWatch(void* ec, void* out, uint8_t* info)
        {
            if (!g_fireHook || !info)
                return g_fireHook ? g_fireHook.fastcall<void*>(ec, out, info) : nullptr;
            const bool ours = OurThread();
            const uint64_t type = Load64(info + 0x30);
            const Entry* e = reinterpret_cast<const Entry*>(Load64(info + 0x388));
            uint64_t name = 0;
            int kind = -1;
            if (EntryReadable(e))
                name = core::EntryName(e);
            if (!ours && out)
                kind = core::SasfxKind(type, name);
            if (!ours && g_watch.load(std::memory_order_acquire)
                && type == core::kType && EntryReadable(e)) {
                uint8_t* owner = ObjectFromHandle(info + 0x58);
                RingAdd(name, owner);
            }
            void* result = g_fireHook.fastcall<void*>(ec, out, info);
            if (kind >= 0 && !ours) {
                uint8_t* owner = ObjectFromHandle(info + 0x58);
                const bool own = owner && owner == reinterpret_cast<uint8_t*>(
                    engine::local_player::Ptr());
                QueueSidearm(kind, owner, own, out, Load64(info));
            }
            return result;
        }

        bool SlotAccepted(uint64_t slot, uint8_t* exe) noexcept
        {
            if (slot == reinterpret_cast<uintptr_t>(exe + kFireRva))
                return true;
            return g_installed.load(std::memory_order_acquire)
                && slot == reinterpret_cast<uintptr_t>(&FireEffectWatch);
        }

        // ---- event gates / variants ------------------------------------------

        // The ext's particle names start with "bm-"; only their SIDs reach this
        // owner, so the known SP blood-mask set is hashed once here.
        bool IsBloodMask(uint64_t sid) noexcept
        {
            static const uint64_t masks[] = {
                SID("bm-arrow-left-shoulder-skin-eff"), SID("bm-arrow-right-shoulder-skin-eff"),
                SID("bm-blood-clear-eff"), SID("bm-blood-restore-knife"),
                SID("bm-blood-restore-shot"), SID("bm-blood-splatter-body"),
                SID("bm-bloody-hand"), SID("bm-dcl-blood-slice"),
                SID("bm-dynamic-blood-slash"), SID("bm-ellie-head-right"),
                SID("bm-ellie-melee-mouth"), SID("bm-ellie-melee-nose"),
                SID("bm-face"), SID("bm-headshot-player"),
                SID("bm-knife-wound-cloth"), SID("bm-knife-wound-skin")
            };
            for (uint64_t m : masks)
                if (sid && sid == m)
                    return true;
            return false;
        }

        uint32_t JointIndex(const Entry* e) noexcept
        {
            if (!EntryReadable(e))
                return ~0u;
            const uint32_t n = e->n < core::kPairCap ? e->n : core::kPairCap;
            for (uint32_t i = 0; i < n; ++i)
                if (e->pairs[i][0] == core::kJoint)
                    return i;
            return ~0u;
        }

        // The joint's world position reads finite (ext CfxeJointSidOk); missing /
        // unreadable counts as NOT finite, so a bad joint is swapped / skipped.
        bool JointReadsFinite(uint64_t ent, uint64_t jsid)
        {
            const uintptr_t loc = LOCATOR::GET_JOINT_LOCATOR(ent, jsid);
            if (!loc || loc == ~static_cast<uintptr_t>(0)
                || !engine::ptr::Readable(loc, 16))
                return false;
            const uintptr_t p = LOCATOR::GET_LOCATOR_POSITION_PTR(loc);
            if (!p || p == ~static_cast<uintptr_t>(0)
                || !engine::ptr::Readable(p, 12))
                return false;
            float t[3];
            std::memcpy(t, reinterpret_cast<const void*>(p), sizeof t);
            return core::PositionFinite(t);
        }

        const Entry* SafeJoint(uint64_t ent, const Entry* e)
        {
            if (!e || !e->pairs)
                return e;
            const uint32_t ji = JointIndex(e);
            if (ji == ~0u)
                return e;
            const uint64_t j = e->pairs[ji][1];
            if (JointReadsFinite(ent, j))
                return e;

            static const char* const fallback[] = { "r_wrist", "neck", "spineb", "pelvis" };
            uint64_t fb = 0;
            for (const char* name : fallback) {
                const uint64_t c = SID(name);
                if (c != j && JointReadsFinite(ent, c)) { fb = c; break; }
            }
            const core::JointChoice choice = core::ChooseJoint(false, fb != 0);
            bool seen = false;
            for (int i = 0; i < g_jointLoggedN; ++i)
                if (g_jointLogged[i] == j) { seen = true; break; }
            if (!seen && g_jointLoggedN < 16) {
                g_jointLogged[g_jointLoggedN++] = j;
                TO1_LOG("[CLIPFX] joint %016llx of an event on a body reads non-finite - %s\n",
                    static_cast<unsigned long long>(j),
                    choice == core::JointChoice::Replace
                        ? "fired on the nearest finite joint instead"
                        : "event skipped (no finite joint)");
            }
            if (choice == core::JointChoice::Skip || !EntryReadable(e))
                return nullptr;

            for (int i = 0; i < g_jointN; ++i)
                if (g_jointCache[i].src == e && g_jointCache[i].fb == fb)
                    return &g_jointCache[i].e;
            if (g_jointN >= static_cast<int>(core::kSelfCache))
                return nullptr;
            JointCache& slot = g_jointCache[g_jointN];
            uint32_t n = core::WithoutPair(e, 0, slot.pairs); // copy all, then patch joint
            if (!n)
                return nullptr;
            slot.pairs[ji][1] = fb;
            slot.src = e;
            slot.fb = fb;
            slot.e = core::WithPairs(*e, slot.pairs, n);
            return &slot.e;
        }

        // For a puppet the SP clip's "actor player" splatter must land on that
        // body, not at our feet: keep a persistent entry without the actor pair.
        const Entry* SelfVariant(const Entry* e)
        {
            if (!e || !core::HasActorPlayer(e) || !EntryReadable(e))
                return e;
            for (int i = 0; i < g_selfN; ++i)
                if (g_selfCache[i].src == e)
                    return &g_selfCache[i].e;
            if (g_selfN >= static_cast<int>(core::kSelfCache))
                return e;
            SelfCache& slot = g_selfCache[g_selfN];
            const uint32_t n = core::WithoutPair(e, core::kActor, slot.pairs);
            if (!n)
                return e;
            slot.src = e;
            slot.e = core::WithPairs(*e, slot.pairs, n);
            return &slot.e;
        }

        bool FilterEvent(const FireFilter& filter, const FireSeen& seen,
                         uint8_t* info, const Entry* fallback) noexcept
        {
            if (!filter && !seen)
                return false;
            FireInfoView view;
            view.raw = info;
            if (engine::ptr::Readable(reinterpret_cast<uintptr_t>(info) + 0x30, 8))
                view.type = *reinterpret_cast<const uint64_t*>(info + 0x30);
            if (engine::ptr::Readable(reinterpret_cast<uintptr_t>(info) + 0x58, 8))
                view.owner = *reinterpret_cast<const uint8_t* const*>(info + 0x58);
            if (engine::ptr::Readable(reinterpret_cast<uintptr_t>(info) + 0x388, 8))
                view.entry = *reinterpret_cast<const Entry* const*>(info + 0x388);
            else
                view.entry = fallback;
            if (seen)
                seen(view);
            return filter && filter(view);
        }

        // ---- sidearm helpers --------------------------------------------------

        // FireEffect's worn gear suffix: highest priority config wins, type 3
        // (worn bag) and empty strings skipped (ext SasfxSuffix).
        const char* GearSuffix(const uint8_t* obj, bool upper) noexcept
        {
            if (!obj || !engine::ptr::Readable(reinterpret_cast<uintptr_t>(obj) + 0x1c8, 8))
                return nullptr;
            const uint8_t* ec = *reinterpret_cast<const uint8_t* const*>(obj + 0x1c8);
            if (!ec || !engine::ptr::Readable(reinterpret_cast<uintptr_t>(ec), 0x310))
                return nullptr;
            const uint32_t n = *reinterpret_cast<const uint32_t*>(ec + 0x308);
            if (n > 20)
                return nullptr;
            int best = INT32_MIN;
            const char* found = nullptr;
            for (uint32_t i = 0; i < n; ++i) {
                if (*reinterpret_cast<const uint32_t*>(ec + 0x2b8 + 4 * i) == 3)
                    continue;
                const uint8_t* cfg = *reinterpret_cast<const uint8_t* const*>(ec + 0x218 + 8 * i);
                if (!cfg || !engine::ptr::Readable(reinterpret_cast<uintptr_t>(cfg), 0x90))
                    continue;
                const char* s = *reinterpret_cast<const char* const*>(cfg + (upper ? 0x30 : 0x38));
                if (!s || !engine::ptr::Readable(reinterpret_cast<uintptr_t>(s), 1) || !*s)
                    continue;
                const int pr = *reinterpret_cast<const int16_t*>(cfg + 0x1a);
                if (pr > best) { best = pr; found = s; }
            }
            return found;
        }

        uint64_t EntityOf(const uint8_t* obj, bool own, int& slot) noexcept
        {
            slot = -1;
            if (own)
                return SID("player");
            const uint8_t me = engine::lobby::LocalSlot();
            for (int s = 0; s < static_cast<int>(engine::lobby::kRosterMax); ++s) {
                if (s == me)
                    continue;
                uint8_t* peer = engine::lobby::PeerRecord(s);
                if (!peer || !engine::ptr::Readable(reinterpret_cast<uintptr_t>(peer) + 0x60, 8))
                    continue;
                const uint64_t h = *reinterpret_cast<const uint64_t*>(peer + 0x60);
                if (h && ObjOf(h) == obj) { slot = s; return h; }
            }
            return 0;
        }

        struct ProcInfo {
            float    gain = 0.0f;
            float    pos[3] = { 0.0f, 0.0f, 0.0f };
            uint32_t mode = 0, voice = 0;
            bool     started = false, playing = false;
        };

        bool ProcLive(uint64_t handle, uint32_t id, ProcInfo& pi) noexcept
        {
            const uint8_t* p = reinterpret_cast<const uint8_t*>(handle);
            if (!p || !id || !engine::ptr::Readable(reinterpret_cast<uintptr_t>(p) + 8, 8))
                return false;
            const uint8_t* o = *reinterpret_cast<const uint8_t* const*>(p + 8);
            if (!o || !engine::ptr::Readable(reinterpret_cast<uintptr_t>(o), 0x1d8)
                || *reinterpret_cast<const uint32_t*>(o + 0x94) != id)
                return false;
            pi.gain = *reinterpret_cast<const float*>(o + 0x170);
            pi.mode = *reinterpret_cast<const uint32_t*>(o + 0x1c0);
            pi.voice = *reinterpret_cast<const uint32_t*>(o + 0x1d0);
            pi.started = (*reinterpret_cast<const uint64_t*>(o + 0x180) & 1) != 0;
            std::memcpy(pi.pos, o + 0x100, sizeof pi.pos);
            uint8_t* exe = Exe();
            if (!exe || !engine::ptr::Readable(reinterpret_cast<uintptr_t>(exe) + 0x1270a80, 16)
                || !engine::ptr::Readable(reinterpret_cast<uintptr_t>(exe) + 0x1a8fa70, 16))
                return true;
            using GetMgr = void*(__fastcall*)(int, int);
            using IsPlaying = uint8_t(__fastcall*)(void*, uint32_t);
            void* mgr = reinterpret_cast<GetMgr>(exe + 0x1270a80)(0xb, 0);
            pi.playing = mgr && pi.voice
                ? reinterpret_cast<IsPlaying>(exe + 0x1a8fa70)(mgr, pi.voice) != 0 : false;
            return true;
        }

        bool ReplayEnabled() noexcept
        {
            static int cache = -1;
            static uint64_t at = 0;
            return File("t2r-sidearm-sfx-replay.txt", &cache, &at);
        }

        void DrainSidearm(uint64_t t60)
        {
            InitSidearmNames();
            const bool replay = ReplayEnabled();
            for (uint32_t i = 0; i < core::kQueueCap; ++i) {
                SidearmEvent& e = g_queue[i];
                if (!e.ready.exchange(0, std::memory_order_acq_rel))
                    continue;
                const bool own = e.own != 0;
                if (e.handle && e.id) {
                    for (ProcessCheck& c : g_checks)
                        if (!c.at) {
                            c.at = t60 + 6;             // ~100 ms later (ext)
                            c.handle = e.handle;
                            c.id = e.id;
                            c.kind = e.kind;
                            c.own = own;
                            c.joint = e.joint;
                            break;
                        }
                }
                if (!replay || (!own && (e.handle || e.id))
                    || e.kind < 0 || e.kind >= 6)
                    continue;
                if (!core::ShouldReplay(g_replay, replay, own, e.handle, e.id,
                                        e.kind, e.obj, t60))
                    continue;
                int slot = -1;
                const uint64_t ent = EntityOf(e.obj, own, slot);
                if (!ent)
                    continue;
                char name[96];
                const char* joint = "r_wrist";
                if (e.kind < 2) {
                    core::MakeSidearmName(name, sizeof name, e.kind, nullptr);
                } else {
                    const bool upper = e.kind >= 4;
                    core::MakeSidearmName(name, sizeof name, e.kind,
                        core::SuffixFor(GearSuffix(e.obj, upper), upper));
                    if (!upper)
                        joint = "r_upper_leg";
                }
                const uint64_t r = DC::Call<"play-sound-at-joint">(
                    SID(name), ent, SID(joint), 0, 0);
                (void)r;
                static int logged;
                if (logged++ < 40)
                    TO1_LOG("[CLIPFX] sidearm sfx: replay %s on %s at %s -> %llx "
                        "(engine handle %llx/%x)\n", name,
                        own ? "our own player" : "another body", joint,
                        static_cast<unsigned long long>(r),
                        static_cast<unsigned long long>(e.handle), e.id);
            }
        }

        void CheckProcesses(uint64_t t60)
        {
            for (ProcessCheck& c : g_checks) {
                if (!c.at || t60 < c.at)
                    continue;
                c.at = 0;
                ProcInfo pi;
                const bool live = ProcLive(c.handle, c.id, pi);
                const char* nm = c.kind >= 0 && c.kind < 6
                    ? core::SidearmBase(c.kind) : "sound";
                (void)nm;
                if (!live) {
                    PushDiag(0, 0xb, 0.0f, 0.0f, nm);
                    continue;
                }
                static int logged;
                if (logged++ < 32)
                    TO1_LOG("[CLIPFX] sidearm sfx: %s on %s 100 ms later: %s, "
                        "mode %u%s, started %d, voice %x %s, at (%.2f %.2f %.2f), gain %g\n",
                        nm, c.own ? "our own player" : "another body",
                        pi.started ? "live" : "gone", pi.mode,
                        pi.mode == 1 && c.joint ? " (joint missing: plays at the body)" : "",
                        pi.started ? 1 : 0, pi.voice, pi.playing ? "playing" : "NOT playing",
                        pi.pos[0], pi.pos[1], pi.pos[2], pi.gain);
            }
        }

        void DrainDiag()
        {
            for (uint32_t i = 0; i < core::kDiagCap; ++i) {
                DiagEvent& e = g_diag[i];
                if (!e.ready.exchange(0, std::memory_order_acq_rel))
                    continue;
                if (e.kind == 0)
                    TO1_LOG("[CLIPFX] sfx spawn culled: %s - code %u %s: %.2f / %.2f\n",
                        e.name, e.code, core::CullReason(e.code), e.value, e.limit);
                else if (e.kind == 1)
                    TO1_LOG("[CLIPFX] sfx play failed: %s - PlaySfx result %u\n", e.name, e.code);
                else
                    TO1_LOG("[CLIPFX] sfx play started: %s - voice %x\n", e.name, e.code);
            }
        }

    } // namespace

    bool File(const char* name, int* cache, uint64_t* chk)
    {
        if (!name || !cache || !chk)
            return false;
        const uint64_t now = ::GetTickCount64();
        if (*cache < 0 || now - *chk > core::kSidecarMs) {
            *chk = now;
            *cache = engine::exe_side::Exists(name) ? 1 : 0;
        }
        return *cache != 0;
    }

    bool Off()
    {
        static int cache = -1;
        static uint64_t at = 0;
        return File("t2r-clipfx-off.txt", &cache, &at);
    }

    bool NoAttMasks()
    {
        static int cache = -1;
        static uint64_t at = 0;
        return File("t2r-clipfx-no-att-masks.txt", &cache, &at);
    }

    uint8_t* ObjOf(uint64_t ent)
    {
        if (!ent)
            return nullptr;
        if (ent == SID("player"))
            return reinterpret_cast<uint8_t*>(engine::local_player::Ptr());
        return reinterpret_cast<uint8_t*>(
            static_cast<uintptr_t>(DcManager::LookupObject(ent)));
    }

    bool Check()
    {
        const int cached = g_ok.load(std::memory_order_acquire);
        if (cached >= 0)
            return cached != 0;
        uint8_t* exe = Exe();
        if (!exe || !engine::ptr::Readable(reinterpret_cast<uintptr_t>(exe) + kFireRva, 17))
            return false;
        const uint64_t slot = Load64(exe + kSlotRva);
        const bool ok =
            !std::memcmp(exe + kCtorRva, kCtorBytes, sizeof kCtorBytes)
            && (g_installed.load(std::memory_order_acquire)
                || !std::memcmp(exe + kFireRva, kFirePrologue, sizeof kFirePrologue))
            && !std::memcmp(exe + kDfltRva, kDfltBytes, sizeof kDfltBytes)
            && SlotAccepted(slot, exe);
        g_ok.store(ok ? 1 : 0, std::memory_order_release);
        if (!ok)
            TO1_LOG("[CLIPFX] exe code / FireEffect slot differs (ctor / FireEffect / "
                "event handler) - clip events fall back to spawn-particles-at-joint\n");
        return ok;
    }

    // ---- SfxProcess joint fallback owner (ext clipfx.c) ------------------------

    bool SjfBytes(uintptr_t rva, const uint8_t* bytes, size_t n) noexcept
    {
        uint8_t* exe = Exe();
        return exe && engine::ptr::Readable(reinterpret_cast<uintptr_t>(exe) + rva, n)
            && !std::memcmp(exe + rva, bytes, n);
    }

    bool SjfBuildOk() noexcept
    {
        return SjfBytes(core::kSjfSiteRva, kSjfSite, sizeof kSjfSite)
            && SjfBytes(core::kSjfLocatorRva, kSjfLocator, sizeof kSjfLocator)
            && SjfBytes(kSjfOwnerRva, kSjfOwner, sizeof kSjfOwner)
            && SjfBytes(kSjfModeRva, kSjfMode, sizeof kSjfMode)
            && SjfBytes(kSjfMode2Rva, kSjfMode2, sizeof kSjfMode2);
    }

    bool SjfOptedOut() noexcept
    {
        static int cache = -1;
        static uint64_t at = 0;
        const uint64_t now = ::GetTickCount64();
        if (cache < 0 || now - at > core::kSidecarMs) {
            at = now;
            cache = engine::exe_side::Exists("t2r-sfx-joint-fallback-off.txt") ? 1 : 0;
        }
        return cache != 0;
    }

    void SjfFallback(SafetyHookContext& ctx)
    {
        if (!g_sjfBuildOk.load(std::memory_order_acquire))
            return;
        const uintptr_t proc = ctx.rbx;
        if (!engine::ptr::Readable(proc + core::kSjfModeOffset, 4)
            || !engine::ptr::Writable(proc + core::kSjfModeOffset, 4)
            || !engine::ptr::Readable(proc + core::kSjfOwnerHandleOffset, 8))
            return;
        const uint32_t mode = *reinterpret_cast<const uint32_t*>(proc + core::kSjfModeOffset);
        const uintptr_t ownerHandle =
            *reinterpret_cast<const uintptr_t*>(proc + core::kSjfOwnerHandleOffset);
        const bool ownerValid = ownerHandle != 0
            && engine::ptr::Readable(ownerHandle + core::kSjfOwnerObjectOffset, 8);
        // The pinned test r15b,r15b / je at the site: a non-zero byte takes the
        // failed-lookup (mode-1 locator) path, zero keeps the joint position.
        const bool jointFound = (ctx.r15 & 0xffu) == 0;
        if (!core::ShouldJointFallback(mode, jointFound, ownerValid, true, SjfOptedOut()))
            return;
        *reinterpret_cast<uint32_t*>(proc + core::kSjfModeOffset) = core::kSjfModeOwner;
        ctx.rdi = *reinterpret_cast<const uintptr_t*>(ownerHandle + core::kSjfOwnerObjectOffset);
        ctx.rip = reinterpret_cast<uintptr_t>(Exe()) + core::kSjfLocatorRva;
    }

    void InstallSjf()
    {
        if (g_sjfTried.exchange(true, std::memory_order_acq_rel))
            return;
        uint8_t* exe = Exe();
        if (!exe || !SjfBuildOk()) {
            TO1_LOG("[CLIPFX] SfxProcess joint-lookup bytes differ - fallback not installed\n");
            return;
        }
        if (SjfOptedOut()) {
            TO1_LOG("[CLIPFX] SfxProcess joint fallback off (t2r-sfx-joint-fallback-off.txt)\n");
            return;
        }
        try {
            g_sjfHook = safetyhook::create_mid(exe + core::kSjfSiteRva, &SjfFallback);
        }
        catch (...) {
            TO1_LOG("[CLIPFX] SfxProcess mid hook threw - fallback not installed\n");
            return;
        }
        if (!g_sjfHook) {
            TO1_LOG("[CLIPFX] SfxProcess mid hook failed - fallback not installed\n");
            return;
        }
        g_sjfBuildOk.store(true, std::memory_order_release);
        TO1_LOG("[CLIPFX] SfxProcess joint fallback at exe+%llx (safetyhook mid; mode 1 at "
                "the owner's locator)\n", static_cast<unsigned long long>(core::kSjfSiteRva));
    }

    SafetyHookInline g_cullHook;
    void CullLogWatch(void* mgr, uint32_t code, const char* params, uint64_t flags,
                      float value, float limit)
    {
        net::audio::voipspike::CullTap(code, reinterpret_cast<const uint8_t*>(params), value,
                                       limit);
        if (g_cullHook)
            g_cullHook.fastcall<void>(mgr, code, params, flags, value, limit);
    }

    void InstallCullLogger()
    {
        static bool tried = false;
        if (tried) return;
        tried = true;
        uint8_t* exe = Exe();
        if (!exe) return;
        try {
            g_cullHook = safetyhook::create_inline(exe + 0x1a92110,
                reinterpret_cast<void*>(&CullLogWatch));
        } catch (...) {
            TO1_LOG("[CLIPFX] cull logger inline hook threw - voipspike cull tap not installed\n");
            return;
        }
        if (!g_cullHook) {
            TO1_LOG("[CLIPFX] cull logger inline hook failed - voipspike cull tap not installed\n");
            return;
        }
        TO1_LOG("[CLIPFX] cull logger exe+0x1a92110 watched (safetyhook inline) - voipspike cull tap "
                "installed\n");
    }

    void Install()
    {
        if (g_hookTried.exchange(true, std::memory_order_acq_rel))
            return;
        if (boot::ExtLoaded()) {                 // legacy ext owns the FireEffect slot
            g_hookTried.store(false, std::memory_order_release);
            return;
        }
        InstallSjf();                            // independent SfxProcess position-update gate
        InstallCullLogger();                     // engine spawn-cull logger -> voipspike cull tap
        uint8_t* exe = Exe();
        g_ok.store(-1, std::memory_order_release);
        if (!exe || !Check()
            || !engine::ptr::Readable(reinterpret_cast<uintptr_t>(exe) + kFireRva,
                                      sizeof kFirePrologue)
            || std::memcmp(exe + kFireRva, kFirePrologue, sizeof kFirePrologue)) {
            TO1_LOG("[CLIPFX] FireEffect prologue differs - engine watch not installed\n");
            return;
        }
        try {
            g_fireHook = safetyhook::create_inline(exe + kFireRva,
                reinterpret_cast<void*>(&FireEffectWatch));
        } catch (...) {
            TO1_LOG("[CLIPFX] FireEffect inline hook threw - engine watch not installed\n");
            return;
        }
        if (!g_fireHook) {
            TO1_LOG("[CLIPFX] FireEffect inline hook failed - engine watch not installed\n");
            return;
        }
        g_installed.store(true, std::memory_order_release);
        g_ok.store(1, std::memory_order_release);
        InitSidearmNames();
        TO1_LOG("[CLIPFX] FireEffect watched at exe+%llx (safetyhook inline; no vtable "
            "patch) - engine part-effects recorded, our events tagged\n",
            static_cast<unsigned long long>(kFireRva));
    }

    void Tick()
    {
        Install();
        if (boot::ExtLoaded())
            return;
        const uint8_t sub = engine::lobby::Substate();
        if (sub < 3 || sub > 7)
            return;
        const uint64_t t60 = engine::frame::T60();
        DrainSidearm(t60);
        CheckProcesses(t60);
        DrainDiag();
    }

    void Reset()
    {
        g_ringSeq.store(0, std::memory_order_release);
        for (core::RingEntry& r : g_ring)
            r = {};
        g_watch.store(0, std::memory_order_release);
        g_watchSince.store(0, std::memory_order_release);
        for (auto& v : g_verdict)
            v.store(-1, std::memory_order_release);
        for (SidearmEvent& e : g_queue) {
            e.ready.store(0, std::memory_order_release);
            e.kind = -1; e.own = 0; e.obj = nullptr;
            e.handle = e.joint = 0; e.id = 0;
        }
        g_queueW.store(0, std::memory_order_release);
        for (DiagEvent& e : g_diag) {
            e.ready.store(0, std::memory_order_release);
            e.kind = 0; e.code = 0; e.value = e.limit = 0.0f; e.name[0] = 0;
        }
        g_diagW.store(0, std::memory_order_release);
        for (ProcessCheck& c : g_checks)
            c = {};
        for (core::ReplayLast& r : g_replay)
            r = {};
        g_jointN = g_jointLoggedN = g_selfN = 0;
        for (auto& c : g_jointCache) c = {};
        for (uint64_t& j : g_jointLogged) j = 0;
        for (auto& c : g_selfCache) c = {};
        g_ok.store(-1, std::memory_order_release);
        g_baseOk.store(-1, std::memory_order_release);
        // Deliberately keep g_fireHook / g_installed / g_hookTried: the hooks stay.
    }

    void Watch(uint64_t sinceT60) noexcept
    {
        g_watchSince.store(sinceT60, std::memory_order_release);
        for (auto& v : g_verdict)
            v.store(-1, std::memory_order_release);
        g_watch.store(1, std::memory_order_release);
    }

    void WatchOff() noexcept { g_watch.store(0, std::memory_order_release); }

    int Verdict(bool own) noexcept
    {
        return g_verdict[own ? 0 : 1].load(std::memory_order_acquire);
    }

    bool EngineHad(uint64_t name, const uint8_t* obj, uint64_t since) noexcept
    {
        const uint64_t seq = RingSeq();
        if (!seq)
            return false;
        return core::HadSince(g_ring, name, obj, since, true);
    }

    int ResolveVerdict(bool own, uint64_t name, const uint8_t* obj,
                       double elapsedMs) noexcept
    {
        const int idx = own ? 0 : 1;
        const int v = g_verdict[idx].load(std::memory_order_acquire);
        const uint64_t since = g_watchSince.load(std::memory_order_acquire);
        const uint64_t seq = RingSeq();
        const bool same = seq != 0 && core::HadSince(g_ring, name, obj, since, true);
        const bool any = seq != 0 && core::HadSince(g_ring, 0, obj, since, false);
        const core::Verdict answer = core::Decide(v, elapsedMs, same, any);
        if (answer == core::Verdict::Engine)
            g_verdict[idx].store(1, std::memory_order_release);
        else if (answer == core::Verdict::Silent)
            g_verdict[idx].store(0, std::memory_order_release);
        return static_cast<int>(answer);
    }

    void SetFireFilter(FireFilter fn) noexcept
    {
        g_filter.store(fn, std::memory_order_release);
    }

    void SetFireSeen(FireSeen fn) noexcept
    {
        g_seen.store(fn, std::memory_order_release);
    }

    uint8_t* ObjectFromHandle(const uint8_t* handle) noexcept
    {
        if (!handle || !engine::ptr::Readable(reinterpret_cast<uintptr_t>(handle), 12))
            return nullptr;
        const uint8_t* p = *reinterpret_cast<const uint8_t* const*>(handle);
        const uint32_t id = *reinterpret_cast<const uint32_t*>(handle + 8);
        if (!p || !id || !engine::ptr::Readable(reinterpret_cast<uintptr_t>(p) + 8, 8))
            return nullptr;
        uint8_t* obj = *reinterpret_cast<uint8_t* const*>(p + 8);
        if (!obj || !engine::ptr::Readable(reinterpret_cast<uintptr_t>(obj) + 0x94, 4)
            || *reinterpret_cast<const uint32_t*>(obj + 0x94) != id)
            return nullptr;
        return obj;
    }

    uint64_t Fire(uint8_t* obj, uint64_t clip, const Entry* e, bool ownBuilder)
    {
        return Fire(obj, clip, e, ownBuilder, false);
    }

    uint64_t Fire(uint8_t* obj, uint64_t clip, const Entry* e, bool ownBuilder,
                  bool attackerRole)
    {
        if (!obj || !e || !Check())
            return 0;
        uint8_t* exe = Exe();
        const uint8_t* me = reinterpret_cast<const uint8_t*>(engine::local_player::Ptr());

        const uint64_t name = core::EntryName(e);
        // SP's screen blood is a full-screen attacker effect: never on a puppet.
        if (name == core::kScreenBlood && obj != me)
            return 0;
        // MP attackers wear NPC looks; their bm-* UVs are Abby's / Ellie's layout.
        if (attackerRole && NoAttMasks() && IsBloodMask(name))
            return 0;

        int baseOk = g_baseOk.load(std::memory_order_acquire);
        if (baseOk < 0) {
            baseOk = !std::memcmp(exe + kBaseRva, kBaseBytes, sizeof kBaseBytes) ? 1 : 0;
            g_baseOk.store(baseOk, std::memory_order_release);
            if (!baseOk)
                TO1_LOG("[CLIPFX] base effect-info builder 0x141b0c160 differs - "
                    "puppets use their own builder\n");
        }

        const bool own = obj == me;
        if (own) {
            e = SafeJoint(SID("player"), e);
            if (!e)
                return 0;
        } else {
            if (engine::ptr::Readable(reinterpret_cast<uintptr_t>(obj) + 0xc0, 8)
                && *reinterpret_cast<const uint64_t*>(obj + 0xc0)) {
                e = SafeJoint(*reinterpret_cast<const uint64_t*>(obj + 0xc0), e);
                if (!e)
                    return 0;
            }
            if (core::HasActorPlayer(e))
                e = SelfVariant(e);
        }

        void** vt = *reinterpret_cast<void***>(obj);
        uint8_t* ec = *reinterpret_cast<uint8_t**>(obj + 0x1c8);
        if (!vt || !ec || !engine::ptr::Readable(reinterpret_cast<uintptr_t>(vt) + 0x508, 8))
            return 0;
        const uint64_t lo = reinterpret_cast<uintptr_t>(exe);
        const uint64_t hi = lo + 0x4800000;
        const uint64_t builderVa = reinterpret_cast<uintptr_t>(vt[0x508 / 8]);
        if (builderVa < lo || builderVa >= hi)
            return 0;
        void* builder = (ownBuilder || !baseOk)
            ? vt[0x508 / 8] : reinterpret_cast<void*>(exe + kBaseRva);

        void** evt = *reinterpret_cast<void***>(ec);
        if (!evt || !engine::ptr::Readable(reinterpret_cast<uintptr_t>(evt) + 0x48, 8))
            return 0;
        const uint64_t fireVa = reinterpret_cast<uintptr_t>(evt[0x48 / 8]);
        // The ext's out-of-exe vtable hook is refused by Check(); an installed
        // native inline hook leaves the slot at the original FireEffect RVA.
        if (!SlotAccepted(fireVa, exe))
            return 0;

        static __attribute__((aligned(32))) uint8_t info[0x400];
        struct Msg {
            uint64_t anim;
            const Entry* ev;
            uint64_t aux;
            uint8_t mirror;
            uint8_t pad[7];
        } msg = { clip, e, 0, 0, { 0 } };
        uint64_t out[2] = { 0, 0 };
        std::memset(info, 0, 0x3b0);

        // Tag the thread around the call so FireEffectWatch never records our
        // own events as engine dispatches (ext g_cfxe_ours_tid).
        const DWORD previousTid = g_oursTid.load(std::memory_order_relaxed);
        g_oursTid.store(::GetCurrentThreadId(), std::memory_order_release);
        reinterpret_cast<Ctor>(exe + kCtorRva)(info);
        reinterpret_cast<Builder>(builder)(obj, &msg, info);

        if (FilterEvent(g_filter.load(std::memory_order_acquire),
                        g_seen.load(std::memory_order_acquire), info, e)) {
            std::memset(out, 0, sizeof out);
        } else {
            using FireFn = void*(__fastcall*)(void*, void*, void*);
            reinterpret_cast<FireFn>(evt[0x48 / 8])(ec, out, info);
        }
        g_oursTid.store(previousTid, std::memory_order_release);
        return out[0] ? out[0] : 1;
    }

} // namespace engine::clipfx
