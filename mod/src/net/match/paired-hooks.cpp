// Native owner of tools/ext/paired.c's vdf_* hooks and t2r-ext.c's
// set_hp_hook / peer_dead_hook. Pure gates live in paired-hold-core.hpp.

#include "paired-hooks.hpp"

#include "log.hpp"          // TO1_LOG must precede engine/script.hpp (TO1_LOG in templates)
#include "boot.hpp"
#include "engine/local-player.hpp"
#include "engine/ptr.hpp"
#include "net-player.hpp"
#include "net/anim/paired.hpp"
#include "paired-hold-core.hpp"

#include <windows.h>

#include <safetyhook.hpp>

#include <atomic>
#include <cstddef>
#include <cstdint>
#include <cstring>

namespace net::anim::paired::hold {

    namespace {

        namespace core = net::anim::paired::hold::core;

        // Pinned exe offsets (ext: VDF_COMP_VT, VDF_DEATH_STATE and the five
        // function bases). All VAs are relative to 0x140000000.
        constexpr uintptr_t kCompVtRva = 0x2ca7958;
        constexpr uintptr_t kStartRva  = 0x2028660;
        constexpr uintptr_t kCtrlRva   = 0x20280a0;
        constexpr uintptr_t kListRva   = 0x2029960;
        constexpr uintptr_t kSetHpRva  = 0x1fecf70;
        constexpr uintptr_t kDeadRva   = 0x500b0;
        constexpr uint64_t  kDeathState = 0xb05f8bdc266380cdULL;

        static const uint8_t kCtrlPrologue[12] = {
            0x48, 0x89, 0x5c, 0x24, 0x18, 0x55, 0x56, 0x57, 0x48, 0x83, 0xec, 0x40
        };
        static const uint8_t kListPrologue[15] = {
            0x48, 0x89, 0x5c, 0x24, 0x08, 0x48, 0x89, 0x6c, 0x24, 0x10,
            0x48, 0x89, 0x74, 0x24, 0x18
        };
        static const uint8_t kSetHpPrologue[15] = {
            0x48, 0x89, 0x5C, 0x24, 0x08, 0x48, 0x89, 0x74, 0x24, 0x10,
            0x57, 0x48, 0x83, 0xEC, 0x20
        };
        static const uint8_t kDeadPrologue[19] = {
            0x56, 0x57, 0x48, 0x81, 0xEC, 0x28, 0x04, 0x00, 0x00,
            0x48, 0x8B, 0x05, 0x00, 0x86, 0x0E, 0x00, 0x48, 0x31, 0xE0
        };

        uint8_t* Base() noexcept
        {
            return reinterpret_cast<uint8_t*>(::GetModuleHandleW(nullptr));
        }

        template <typename T>
        bool Load(uintptr_t at, T& out) noexcept
        {
            if (!engine::ptr::Readable(at, sizeof(T)))
                return false;
            out = *reinterpret_cast<const T*>(at);
            return true;
        }

        uint8_t* Local() noexcept
        {
            return reinterpret_cast<uint8_t*>(engine::local_player::Ptr());
        }

        // ext vdf_comp: the death-action controller at player+0x2fd0, pinned by
        // its class vtable and by its back-reference to the player.
        uint8_t* DeathComp(uint8_t* me) noexcept
        {
            uintptr_t comp = 0;
            if (!me || !Load(reinterpret_cast<uintptr_t>(me) + 0x2fd0, comp))
                return nullptr;
            if (!comp || !engine::ptr::Readable(comp, 0x240))
                return nullptr;
            const uint8_t* exe = Base();
            if (!exe)
                return nullptr;
            uintptr_t vptr = 0, back = 0;
            if (!Load(comp, vptr) || !Load(comp + 0x118, back))
                return nullptr;
            if (vptr != reinterpret_cast<uintptr_t>(exe + kCompVtRva) || back != reinterpret_cast<uintptr_t>(me))
                return nullptr;
            return reinterpret_cast<uint8_t*>(comp);
        }

        uint8_t* AnimList(uint8_t* me) noexcept
        {
            uintptr_t list = 0;
            if (!me || !Load(reinterpret_cast<uintptr_t>(me) + 0x50b8, list))
                return nullptr;
            return reinterpret_cast<uint8_t*>(list);
        }

        uint64_t DeathState(uint8_t* me) noexcept
        {
            uintptr_t m = 0, st = 0, d = 0;
            if (!me || !Load(reinterpret_cast<uintptr_t>(me) + 0x98, m) || !m)
                return 0;
            if (!Load(m, st) || !st)
                return 0;
            if (!Load(st + 0x10, d) || !d)
                return 0;
            uint64_t name = 0;
            if (!Load(d + 0x18, name))
                return 0;
            return name;
        }

        int SlotOfEnginePtr(uintptr_t proc) noexcept
        {
            if (!proc || proc < 0x10000)
                return -1;
            for (int s = 0; s < kMaxNetPlayers; ++s) {
                const NetPlayer& p = NetPlayers::BySlot(s);
                if (p.IsActiveRemote() && p.Ptr() == proc)
                    return s;
            }
            return -1;
        }

        int SlotOfComp(uintptr_t comp) noexcept
        {
            if (!comp || !engine::ptr::Readable(comp + 0x40, 8))
                return -1;
            for (int s = 0; s < kMaxNetPlayers; ++s) {
                const NetPlayer& p = NetPlayers::BySlot(s);
                const uintptr_t proc = p.Ptr();
                uintptr_t hc = 0;
                if (p.IsActiveRemote() && proc && Load(proc + 0x610, hc) && hc == comp)
                    return s;
            }
            return -1;
        }

        core::Gate Gate() noexcept
        {
            const State& ps = net::anim::paired::Get();
            core::Gate g;
            g.role = ps.role;
            g.kind = ps.kind;
            g.flags = ps.flags;
            g.ownVictimBody = ps.entVic == SID("player");
            g.vic = ps.vic;
            g.nowMs = net::anim::paired::Ms();
            g.t0Ms = ps.t0Ms;
            g.attDur = ps.attDur;
            g.vicDur = ps.vicDur;
            g.killS = ps.killS;
            return g;
        }

        // "vdf_active()": our own lethal victim half, from its start until the
        // limp at its end. The limp latch makes every later hook pass through.
        std::atomic<bool> g_limpDone{ false };
        std::atomic<uint32_t> g_holdUid{ 0 };
        bool OwnHoldActive(const core::Gate& g) noexcept
        {
            return !g_limpDone.load(std::memory_order_acquire) && core::OwnDeathAnimHold(g);
        }

        SafetyHookInline g_startHook;
        SafetyHookInline g_ctrlClearHook;
        SafetyHookInline g_listClearHook;
        SafetyHookInline g_setHpHook;
        SafetyHookInline g_deadHook;

        std::atomic<bool> g_tried{ false };
        uint8_t* g_deferredList = nullptr;
        int      g_deferredLayer = -1;
        bool     g_sawHold = false;

        struct HeldHp {
            uintptr_t comp = 0;
            uintptr_t proc = 0;
            int32_t   hp = 0;
            int       slot = -1;
            uint32_t  uid = 0;
        } g_held;

        void __fastcall HkDeathStart(uint8_t* ctrl, uint64_t layer, uint8_t* action)
        {
            const core::Gate g = Gate();
            uint8_t* me = Local();
            if (action && ctrl == DeathComp(me) && OwnHoldActive(g)
                && engine::ptr::Writable(reinterpret_cast<uintptr_t>(action) + 0x38, 24)) {
                const uintptr_t fts = *reinterpret_cast<const uintptr_t*>(action + 0x48);
                // Only a real FadeToState action plays an animation. The inert
                // move-action the ragdoll itself starts has +0x38/+0x40/+0x48
                // all null; withholding that one re-queued the ragdoll forever.
                if (fts && engine::ptr::Readable(fts, 0x18)) {
                    *reinterpret_cast<uintptr_t*>(action + 0x48) = 0;
                    *reinterpret_cast<uintptr_t*>(action + 0x40) = 0;
                    *reinterpret_cast<uintptr_t*>(action + 0x38) = 0;
                }
            }
            g_startHook.fastcall<void>(ctrl, layer, action);
        }

        void __fastcall HkCtrlClear(uint8_t* ctrl, uint64_t layer, uint64_t all)
        {
            uint8_t* me = Local();
            if (OwnHoldActive(Gate()) && ctrl == DeathComp(me))
                return;
            g_ctrlClearHook.fastcall<void>(ctrl, layer, all);
        }

        void __fastcall HkListClear(uint8_t* list, uint64_t layer)
        {
            uint8_t* me = Local();
            if (OwnHoldActive(Gate()) && list && list == AnimList(me)) {
                g_deferredList = list;
                g_deferredLayer = static_cast<int>(layer);
                return;
            }
            g_listClearHook.fastcall<void>(list, layer);
        }

        void __fastcall HkSetHp(uint8_t* comp, int32_t hp)
        {
            if (hp < 1 && g_setHpHook) {
                const core::Gate g = Gate();
                const int slot = SlotOfComp(reinterpret_cast<uintptr_t>(comp));
                int32_t current = 0;
                const bool readable = Load(reinterpret_cast<uintptr_t>(comp) + 0x40, current);
                // ext: a body already dead at the kill passes through; no second
                // death, no 2-frame respawn from a stale held lethal set.
                if (readable && current >= 1 && core::PuppetLethalHold(g, slot)) {
                    g_held.comp = reinterpret_cast<uintptr_t>(comp);
                    g_held.proc = NetPlayers::BySlot(slot).Ptr();
                    g_held.hp = hp;
                    g_held.slot = slot;
                    g_held.uid = net::anim::paired::Get().uid;
                    hp = 1;
                }
            }
            g_setHpHook.fastcall<void>(comp, hp);
        }

        uint8_t __fastcall HkPeerDead(uint8_t* peer)
        {
            const uint8_t dead = g_deadHook.fastcall<uint8_t>(peer);
            if (!dead)
                return 0;
            const int slot = SlotOfEnginePtr(reinterpret_cast<uintptr_t>(peer));
            return core::PuppetDeadHold(Gate(), slot) ? 0 : dead;
        }

        bool PrologueOk(uintptr_t rva, const uint8_t* bytes, size_t n) noexcept
        {
            const uint8_t* exe = Base();
            return exe && engine::ptr::Readable(reinterpret_cast<uintptr_t>(exe) + rva, n)
                && !std::memcmp(exe + rva, bytes, n);
        }

        template <typename Hook>
        bool HookAt(Hook& hook, uintptr_t rva, void* fn) noexcept
        {
            try {
                hook = safetyhook::create_inline(Base() + rva, fn);
            }
            catch (...) {
                return false;
            }
            return static_cast<bool>(hook);
        }

        void ApplyHeldHp()
        {
            if (!g_held.comp || !g_setHpHook)
                return;
            const uintptr_t comp = g_held.comp;
            const uintptr_t proc = g_held.proc;
            const int slot = g_held.slot;
            const int32_t hp = g_held.hp;

            const core::Gate g = Gate();
            const bool sameBody = proc && slot >= 0 && NetPlayers::BySlot(slot).Ptr() == proc;
            const bool apply = core::ApplyHeldHp(sameBody, core::PuppetLethalHold(g, slot));
            g_held = HeldHp{};                       // one shot only
            if (!apply)
                return;
            uintptr_t now = 0;
            if (!Load(proc + 0x610, now) || now != comp)
                return;                              // respawn / disconnect replaced the puppet
            g_setHpHook.fastcall<void>(reinterpret_cast<uint8_t*>(comp), hp);
            TO1_LOG("[PAIREDHOLD] held lethal hp %d applied to slot%d at the end of the pair\n",
                    static_cast<int>(hp), slot);
        }

        void ReleaseDeferredAndLimp()
        {
            if (g_deferredList && g_listClearHook) {
                uint8_t* list = g_deferredList;
                const uint64_t layer = static_cast<uint64_t>(g_deferredLayer);
                g_deferredList = nullptr;
                g_deferredLayer = -1;
                g_listClearHook.fastcall<void>(list, layer);
            }

            // paired::End() keeps the uid for consumer dedupe, so the uid cannot
            // tell us the half ended: the active -> inactive transition below
            // (g_sawHold set in Tick) is the only limp trigger.
            if (!g_sawHold || g_limpDone.load(std::memory_order_acquire))
                return;
            g_sawHold = false;

            uint8_t* me = Local();
            uint8_t* c = DeathComp(me);
            if (!c || DeathState(me) != kDeathState)
                return;
            const uintptr_t vptr = *reinterpret_cast<const uintptr_t*>(c);
            if (!engine::ptr::Readable(vptr, 0x40))
                return;
            using Ragdoll = void(__fastcall*)(uint8_t*, uint64_t, uint64_t);
            const Ragdoll rag = reinterpret_cast<Ragdoll>(
                *reinterpret_cast<const uintptr_t*>(vptr + 0x38));
            if (!rag)
                return;
            g_limpDone.store(true, std::memory_order_release); // the ragdoll's own Start action must pass
            rag(c, 1, 0);
        }

    } // namespace

    void Install()
    {
        if (g_tried.exchange(true, std::memory_order_acq_rel))
            return;
        if (boot::ExtLoaded()) {
            g_tried.store(false, std::memory_order_release);
            return;
        }
        uint8_t* exe = Base();
        if (!exe)
            return;

        // The controller Start hook must land on the real base function, not a
        // re-used vtable slot: the mod checks the slot instead of writing it.
        uintptr_t slotFn = 0;
        const bool startOk = Load(reinterpret_cast<uintptr_t>(exe + kCompVtRva) + 0x28, slotFn)
            && slotFn == reinterpret_cast<uintptr_t>(exe + kStartRva);

        bool ok = true;
        if (startOk)
            ok &= HookAt(g_startHook, kStartRva, reinterpret_cast<void*>(&HkDeathStart));
        if (PrologueOk(kCtrlRva, kCtrlPrologue, sizeof kCtrlPrologue))
            ok &= HookAt(g_ctrlClearHook, kCtrlRva, reinterpret_cast<void*>(&HkCtrlClear));
        if (PrologueOk(kListRva, kListPrologue, sizeof kListPrologue))
            ok &= HookAt(g_listClearHook, kListRva, reinterpret_cast<void*>(&HkListClear));
        if (PrologueOk(kSetHpRva, kSetHpPrologue, sizeof kSetHpPrologue))
            ok &= HookAt(g_setHpHook, kSetHpRva, reinterpret_cast<void*>(&HkSetHp));
        if (PrologueOk(kDeadRva, kDeadPrologue, sizeof kDeadPrologue))
            ok &= HookAt(g_deadHook, kDeadRva, reinterpret_cast<void*>(&HkPeerDead));

        if (!ok)
            TO1_LOG("[PAIREDHOLD] one or more engine prologues differed - the missing gates pass through\n");
        else
            TO1_LOG("[PAIREDHOLD] five inline gates installed (death anim / two clear-alls / "
                    "held hp / peer dead)\n");
    }

    void Tick()
    {
        if (boot::ExtLoaded())
            return;
        ApplyHeldHp();

        const State& ps = net::anim::paired::Get();
        const core::Gate g = Gate();
        // Use the raw hold decision, not OwnHoldActive(): once g_limpDone is set
        // the wrapper is false even while the half's tail still plays, and we
        // must not lose the latch that arms the next pair.
        if (core::OwnDeathAnimHold(g)) {
            if (g_holdUid.load(std::memory_order_acquire) != ps.uid) {
                g_holdUid.store(ps.uid, std::memory_order_release);
                g_limpDone.store(false, std::memory_order_release);
            }
            g_sawHold = true;
            return;
        }
        ReleaseDeferredAndLimp();
    }

    void Reset()
    {
        g_deferredList = nullptr;
        g_deferredLayer = -1;
        g_sawHold = false;
        g_limpDone.store(false, std::memory_order_release);
        g_holdUid.store(0, std::memory_order_release);
        g_held = HeldHp{};
    }

} // namespace net::anim::paired::hold
