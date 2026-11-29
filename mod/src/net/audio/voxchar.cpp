// Native voxchar owner (ported from tools/ext/voxchar.c). Pure rules live in
// voxchar-core.hpp; this file owns the SetCharacter hook, controller liveness /
// owner / faction / look seams, the t2r-female.txt read-only cache, and the
// repair call through the SafetyHook trampoline.
//
// Honest gaps: no private vox2.bin head->group table, so this only repairs
// controllers that the engine left without a character (group key 0 / +0x660 0);
// female is a look-based approximation (FemaleLookIndex on NetPlayer look);
// pinned RVA/prologue 0x336b20 (18 bytes) - install is skipped when they differ;
// no live A/B was run in this workspace.

#include "log.hpp"

#include "voxchar.hpp"

#include "voxchar-core.hpp"

#include "boot.hpp"
#include "engine/armor-rig.hpp"
#include "engine/exe_side.hpp"
#include "engine/frame.hpp"
#include "engine/ptr.hpp"
#include "net/audio/vox-effort-core.hpp"
#include "net/match/net-player.hpp"
#include "net/online/jip-report.hpp"
#include "net/ui/customize.hpp"

#include <safetyhook.hpp>
#include <windows.h>

#include <atomic>
#include <cstdint>
#include <cstdio>
#include <cstring>

namespace net::audio::voxchar {

    namespace {

        namespace core = net::audio::voxchar::core;

        constexpr uintptr_t kRvaSetCharacter = 0x336b20;
        constexpr uint8_t kPrologue[18] = {
            0x48, 0x89, 0x5C, 0x24, 0x10,       // mov [rsp+10],rbx
            0x48, 0x89, 0x74, 0x24, 0x18,       // mov [rsp+18],rsi
            0x55,                               // push rbp
            0x57,                               // push rdi
            0x41, 0x54,                         // push r12
            0x41, 0x56,                         // push r14
            0x41, 0x57                          // push r15
        };

        SafetyHookInline g_hook;
        bool g_hookTried = false;
        bool g_hooked = false;

        std::atomic_flag g_lock = ATOMIC_FLAG_INIT;
        core::State g_state;

        // Female sidecar cache (read-only): re-read every 120 frames.
        uint64_t g_femaleModeFrame = 0;
        core::FemaleMode g_femaleMode = core::kMixed;
        bool g_femaleModeInit = false;

        struct ImageBounds {
            uintptr_t base = 0;
            uintptr_t lo = 0;    // base + 0x1000
            uintptr_t hi = 0;    // base + SizeOfImage
        };

        ImageBounds Image() noexcept
        {
            static ImageBounds b;
            static bool init = false;
            if (init) return b;
            init = true;
            const HMODULE mod = ::GetModuleHandleW(nullptr);
            if (!mod) return b;
            const auto* base = reinterpret_cast<const uint8_t*>(mod);
            if (!engine::ptr::Readable(reinterpret_cast<uintptr_t>(base), sizeof(IMAGE_DOS_HEADER)))
                return b;
            const auto* dos = reinterpret_cast<const IMAGE_DOS_HEADER*>(base);
            if (dos->e_magic != IMAGE_DOS_SIGNATURE) return b;
            const auto ntOff = static_cast<uintptr_t>(dos->e_lfanew);
            if (!engine::ptr::Readable(reinterpret_cast<uintptr_t>(base + ntOff), sizeof(IMAGE_NT_HEADERS)))
                return b;
            const auto* nt = reinterpret_cast<const IMAGE_NT_HEADERS*>(base + ntOff);
            if (nt->Signature != IMAGE_NT_SIGNATURE) return b;
            b.base = reinterpret_cast<uintptr_t>(base);
            b.lo = b.base + 0x1000;
            b.hi = b.base + nt->OptionalHeader.SizeOfImage;
            return b;
        }

        bool VtImageValid(uintptr_t vt) noexcept
        {
            const ImageBounds b = Image();
            if (!b.base) return false;
            return vt >= b.lo && vt + 0x180 <= b.hi;
        }

        class SpinGuard {
        public:
            explicit SpinGuard(std::atomic_flag& f) noexcept : f_(f)
            {
                while (f_.test_and_set(std::memory_order_acquire)) {
                    ::YieldProcessor();
                }
            }
            ~SpinGuard() { f_.clear(std::memory_order_release); }
            SpinGuard(const SpinGuard&) = delete;
            SpinGuard& operator=(const SpinGuard&) = delete;
        private:
            std::atomic_flag& f_;
        };

        bool CtlReadable(uintptr_t ctl) noexcept
        {
            return ctl != 0
                && engine::ptr::Readable(ctl, 8)
                && engine::ptr::Readable(ctl + 0x660, 8);
        }

        bool Alive(uintptr_t ctl, uintptr_t capturedVt) noexcept
        {
            if (!CtlReadable(ctl)) return false;
            const auto* vtSlot = reinterpret_cast<const uintptr_t*>(ctl);
            const uintptr_t nowVt = *vtSlot;
            return capturedVt != 0 && nowVt == capturedVt && VtImageValid(nowVt);
        }

        uintptr_t OwnerProcess(uintptr_t ctl) noexcept
        {
            if (!engine::ptr::Readable(ctl + 0x50, 16)) return 0;
            const uintptr_t slotPtr = *reinterpret_cast<const uintptr_t*>(ctl + 0x50);
            const uint32_t gen = *reinterpret_cast<const uint32_t*>(ctl + 0x58);
            if (!slotPtr || !engine::ptr::Readable(slotPtr, 16)) return 0;
            const uintptr_t proc = *reinterpret_cast<const uintptr_t*>(slotPtr + 8);
            if (!proc || !engine::ptr::Readable(proc + 0x94, 4)) return 0;
            const uint32_t procGen = *reinterpret_cast<const uint32_t*>(proc + 0x94);
            if (procGen != gen) return 0;
            return proc;
        }

        uint64_t CtlCharacter(uintptr_t ctl) noexcept
        {
            if (!engine::ptr::Readable(ctl + 0x660, 8)) return ~0ULL;
            return *reinterpret_cast<const uint64_t*>(ctl + 0x660);
        }

        core::FemaleMode ReadFemaleModeFile() noexcept
        {
            FILE* f = engine::exe_side::Open("t2r-female.txt", "r");
            if (!f) return core::kMixed;
            char buf[64]{};
            const size_t n = std::fread(buf, 1, sizeof(buf) - 1, f);
            std::fclose(f);
            buf[n] = 0;
            // Trim leading/trailing whitespace and line endings.
            char* s = buf;
            while (*s == ' ' || *s == '\t' || *s == '\r' || *s == '\n') ++s;
            char* e = s + std::strlen(s);
            while (e > s && (e[-1] == ' ' || e[-1] == '\t' || e[-1] == '\r' || e[-1] == '\n'))
                *--e = 0;
            // Normalize to lowercase ASCII for token matching.
            for (char* p = s; *p; ++p) {
                if (*p >= 'A' && *p <= 'Z') *p = static_cast<char>(*p - 'A' + 'a');
            }
            if (*s == 0) return core::kMixed;
            return core::ParseFemaleMode(s);
        }

        core::FemaleMode FemaleModeCached() noexcept
        {
            const uint64_t frame = engine::frame::Count();
            if (!g_femaleModeInit || (frame % 120ULL) == 0ULL || frame != g_femaleModeFrame) {
                // Re-read every 120 frames; cheap cache otherwise.
                if (!g_femaleModeInit || (frame % 120ULL) == 0ULL) {
                    g_femaleMode = ReadFemaleModeFile();
                    g_femaleModeInit = true;
                }
                g_femaleModeFrame = frame;
            }
            return g_femaleMode;
        }

        int OwnFaction() noexcept
        {
            const int side = net::ui::customize::CurrentSide();
            if (core::IsFaction(side)) return side;
            const int jipTeam = net::jip::OwnTeam();
            if (core::IsFaction(jipTeam)) return jipTeam;
            const NetPlayer* local = NetPlayers::Local();
            if (local) return (local->team == 1) ? 1 : 0;
            return 0;
        }

        struct Speaker {
            bool found = false;
            int fac = -1;
            bool female = false;
            int slot = -1; // -1 for local body
        };

        Speaker ResolveSpeaker(uintptr_t ownerProc) noexcept
        {
            Speaker sp;
            if (!ownerProc) return sp;

            const NetPlayer* local = NetPlayers::Local();
            const uintptr_t localPtr = NetPlayers::LocalPtr();
            const bool mine = (localPtr != 0 && ownerProc == localPtr);

            const core::FemaleMode fmode = FemaleModeCached();
            const bool looksOn = engine::armor_rig::FactionLooksOn();
            const bool femaleGate = core::FemaleShown(fmode) && looksOn;

            if (mine) {
                sp.found = true;
                sp.slot = -1;
                sp.fac = OwnFaction();
                sp.female = false;
                if (femaleGate && local) {
                    const char* look = local->LookOrDefault();
                    const int li = net::audio::effort::core::LookIndex(look);
                    sp.female = net::audio::effort::core::FemaleLook(look)
                             || core::FemaleLookIndex(li);
                }
                return sp;
            }

            for (const NetPlayer& p : NetPlayers::Remotes()) {
                if (!p.active) continue;
                const uintptr_t pPtr = p.Ptr();
                if (!pPtr || pPtr != ownerProc) continue;
                sp.found = true;
                sp.slot = p.netSlot;
                const int own = OwnFaction();
                sp.fac = core::FactionForSlot(own, NetPlayers::SlotIsFriendly(p.netSlot));
                sp.female = false;
                if (femaleGate) {
                    const char* look = p.LookOrDefault();
                    const int li = net::audio::effort::core::LookIndex(look);
                    sp.female = net::audio::effort::core::FemaleLook(look)
                             || core::FemaleLookIndex(li);
                }
                return sp;
            }

            return sp;
        }

        const char* DropReasonName(core::DropReason r) noexcept
        {
            switch (r) {
            case core::kVtableChanged:  return "vtable changed: freed";
            case core::kOwnerChanged:   return "owner changed: re-instanced";
            case core::kNoOwner:        return "no owner";
            case core::kUnknownFaction: return "unknown faction";
            case core::kEngineSet:      return "engine set character";
            default:                    return "unknown";
            }
        }

        uint64_t __fastcall SetCharacterHook(void* ctl, uint64_t key, uint64_t flag)
        {
            const uint64_t r = g_hook.fastcall<uint64_t>(ctl, key, flag);
            if (ctl) {
                const uintptr_t c = reinterpret_cast<uintptr_t>(ctl);
                if (engine::ptr::Readable(c + 0x660, 8)
                    && *reinterpret_cast<const uint64_t*>(c + 0x660) == 0) {
                    uintptr_t vt = 0;
                    if (engine::ptr::Readable(c, 8))
                        vt = *reinterpret_cast<const uintptr_t*>(c);
                    if (VtImageValid(vt)) {
                        core::Observation obs;
                        obs.ctl = c;
                        obs.vt = vt;
                        obs.owner = 0;
                        obs.nowMs = static_cast<uint64_t>(::GetTickCount64());
                        obs.alive = true;
                        obs.engineHasCharacter = false;
                        SpinGuard guard(g_lock);
                        core::Note(g_state, obs);
                    }
                }
            }
            return r;
        }

        void TryInstall() noexcept
        {
            if (g_hooked || g_hookTried) return;
            if (boot::ExtLoaded()) return;
            if (engine::frame::Count() < 3) return;
            g_hookTried = true;

            const ImageBounds b = Image();
            if (!b.base) {
                TO1_LOG("[VOXCHAR] no module image bounds, not hooked\n");
                return;
            }
            const uintptr_t target = b.base + kRvaSetCharacter;
            if (!engine::ptr::Readable(target, sizeof(kPrologue))
                || std::memcmp(reinterpret_cast<const void*>(target), kPrologue, sizeof(kPrologue)) != 0) {
                TO1_LOG("[VOXCHAR] SetCharacter prologue differs at %p, not hooked\n",
                        reinterpret_cast<void*>(target));
                return;
            }

            g_hook = safetyhook::create_inline(reinterpret_cast<void*>(target),
                                               reinterpret_cast<void*>(&SetCharacterHook));
            if (!g_hook) {
                TO1_LOG("[VOXCHAR] SetCharacter hook install failed\n");
                return;
            }
            g_hooked = true;
            TO1_LOG("[VOXCHAR] SetCharacter hooked (no-voice body gets faction group)\n");
        }

    } // namespace

    void Tick(uint64_t nowMs)
    {
        if (boot::ExtLoaded()) return;
        TryInstall();
        if (!g_hooked) return;

        for (int i = 0; i < core::kMaxPending; ++i) {
            uintptr_t ctl = 0;
            uintptr_t vt = 0;
            {
                SpinGuard guard(g_lock);
                ctl = g_state.pending[i].ctl;
                vt = g_state.pending[i].vt;
            }
            if (!ctl) continue;

            const bool alive = Alive(ctl, vt);
            uintptr_t owner = 0;
            uint64_t character = 0;
            if (alive) {
                owner = OwnerProcess(ctl);
                character = CtlCharacter(ctl);
            }

            core::Observation obs;
            obs.ctl = ctl;
            obs.vt = vt;
            obs.owner = owner;
            obs.nowMs = nowMs;
            obs.alive = alive;
            obs.engineHasCharacter = (character != 0 && character != ~0ULL);

            int fac = -1;
            bool female = false;
            int slotForLog = -1;
            if (alive && owner) {
                const Speaker sp = ResolveSpeaker(owner);
                if (sp.found) {
                    fac = sp.fac;
                    female = sp.female;
                    slotForLog = sp.slot;
                }
            }

            core::Decision d;
            {
                SpinGuard guard(g_lock);
                // Re-check ctl still matches this slot (hook may have changed it).
                if (g_state.pending[i].ctl != ctl) continue;
                d = core::Decide(g_state, i, obs, fac, female);
            }

            if (d.action == core::kDrop) {
                if (d.log) {
                    TO1_LOG("[VOXCHAR] pending %p dropped (%s)\n",
                            reinterpret_cast<void*>(ctl), DropReasonName(d.reason));
                }
            } else if (d.action == core::kSet) {
                if (d.group && d.key) {
                    g_hook.fastcall<uint64_t>(reinterpret_cast<void*>(ctl), d.key, 1ULL);
                    if (d.log) {
                        char who[32];
                        if (slotForLog < 0) std::snprintf(who, sizeof(who), "our body");
                        else std::snprintf(who, sizeof(who), "slot %d", slotForLog);
                        uint64_t after = CtlCharacter(ctl);
                        TO1_LOG("[VOXCHAR] %s had no voice -> %s (key %llx) -> character %llx\n",
                                who, d.group,
                                static_cast<unsigned long long>(d.key),
                                static_cast<unsigned long long>(after));
                    }
                }
            }
        }
    }

    void Reset()
    {
        if (boot::ExtLoaded()) return;
        SpinGuard guard(g_lock);
        core::Reset(g_state);
        g_femaleModeInit = false;
        g_femaleModeFrame = 0;
        g_femaleMode = core::kMixed;
    }

} // namespace net::audio::voxchar
