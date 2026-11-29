// ported from tools/ext/joelmm.c. The pure names / layout / selection rules are
// in joelmm-core.hpp; the process scan and the guarded writes are here.

#include "joelmm.hpp"

#if __has_include("joelmm_built.h")
#  include "joelmm_built.h"
#endif
#ifndef JOELMM_BUILT
#  define JOELMM_BUILT 0
#endif

#include "log.hpp"
#include "engine/flag.hpp"
#include "engine/lobby.hpp"
#include "engine/ptr.hpp"

#include <windows.h>

#include <cstdint>

namespace net::match::joelmm {

    namespace {
        core::State g;
        bool g_female = false;
    } // namespace (always present: the producer seam works in both builds)

#if JOELMM_BUILT

    namespace {

        uint64_t* volatile g_slots[core::kN][core::kSlots] = {};
        volatile int g_nslot[core::kN] = {};
        volatile int g_scanning = 0;
        volatile int g_scanDone = 0;
        int      g_tries = 0;
        int      g_state = -1;
        uint64_t g_nextCheck = 0;
        uint64_t g_offAt = 0;
        bool     g_off = false;
        static uint8_t g_buf[1u << 20];

        // ext jm_scan: walk committed, readable non-image regions on a
        // below-normal-priority thread. A copy-on-write / read-only match is
        // counted and logged but never written.
        DWORD WINAPI Scan(LPVOID)
        {
            const uint64_t t0 = ::GetTickCount64();
            ::SetThreadPriority(::GetCurrentThread(), THREAD_PRIORITY_BELOW_NORMAL);
            uint8_t* a = nullptr;
            uint64_t readMb = 0;
            int nAll = 0, roHits = 0;
            MEMORY_BASIC_INFORMATION mi{};
            while (::VirtualQuery(a, &mi, sizeof mi) == sizeof mi) {
                uint8_t* b = static_cast<uint8_t*>(mi.BaseAddress);
                const bool rw = (mi.Protect & PAGE_READWRITE) != 0;
                if (mi.State == MEM_COMMIT
                    && !(mi.Protect & (PAGE_GUARD | PAGE_NOACCESS))
                    && (mi.Protect & (PAGE_READWRITE | PAGE_READONLY | PAGE_WRITECOPY))
                    && mi.Type != MEM_IMAGE) {
                    for (size_t off = 0; off < mi.RegionSize; off += sizeof g_buf) {
                        SIZE_T want = mi.RegionSize - off < sizeof g_buf
                                    ? mi.RegionSize - off : sizeof g_buf;
                        SIZE_T got = 0;
                        if (!::ReadProcessMemory(::GetCurrentProcess(), b + off,
                                                 g_buf, want, &got) || got < 16)
                            continue;
                        readMb += got;
                        for (size_t i = 0; i + 16 <= got; i += 8) {
                            if (*reinterpret_cast<const uint64_t*>(g_buf + i + 8)
                                != core::kType)
                                continue;
                            const uint64_t name = *reinterpret_cast<const uint64_t*>(g_buf + i);
                            const int row = core::Find(g, name);
                            if (row < 0)
                                continue;
                            if (!rw) {
                                if (++roHits <= 6)
                                    TO1_LOG("[JOELMM] %s at %p is in a NON-writable "
                                            "region (type %lx prot %lx): not patched\n",
                                            core::kPairs[row].stock,
                                            static_cast<void*>(b + off + i),
                                            static_cast<unsigned long>(mi.Type),
                                            static_cast<unsigned long>(mi.Protect));
                                break;
                            }
                            if (g_nslot[row] < core::kSlots)
                                g_slots[row][g_nslot[row]] =
                                    reinterpret_cast<uint64_t*>(b + off + i);
                            g_nslot[row] = g_nslot[row] + 1;
                            ++nAll;
                            break;
                        }
                        ::Sleep(0);
                    }
                }
                a = b + mi.RegionSize;
                if (reinterpret_cast<uint64_t>(a) >= 0x7fffffff0000ULL)
                    break;
            }
            TO1_LOG("[JOELMM] scan #%d done in %llu ms (read %llu MB): %d slot(s), "
                    "%d read-only copies%s\n", g_tries,
                    static_cast<unsigned long long>(::GetTickCount64() - t0),
                    static_cast<unsigned long long>(readMb >> 20), nAll, roHits,
                    nAll ? "" : " - no pose-database sid resident, staying idle");
            for (int k = 0; k < core::kN; ++k)
                TO1_LOG("[JOELMM]   %-36s %d slot(s)\n", core::kPairs[k].stock,
                        g_nslot[k]);
            g_scanDone = 1;
            g_scanning = 0;
            return 0;
        }

        // ext jm_apply: rewrite only slots that still hold one of the two SIDs.
        void Apply(bool joel)
        {
            int changed = 0, bad = 0;
            for (int k = 0; k < core::kN; ++k) {
                const int n = g_nslot[k] < core::kSlots ? g_nslot[k] : core::kSlots;
                for (int s = 0; s < n; ++s) {
                    uint64_t* p = g_slots[k][s];
                    if (!p || !engine::ptr::Writable(reinterpret_cast<uintptr_t>(p), 16)) {
                        ++bad;
                        continue;
                    }
                    const uint64_t cur = p[0];
                    if (!core::SlotValid(g, k, cur, p[1])) {
                        ++bad;
                        continue;
                    }
                    const uint64_t want = core::Desired(g, k, joel);
                    if (cur != want) {
                        ::InterlockedExchange64(reinterpret_cast<volatile LONG64*>(p),
                                                static_cast<LONG64>(want));
                        ++changed;
                    }
                }
            }
            if (bad) {
                g_scanDone = 0;
                for (int k = 0; k < core::kN; ++k)
                    g_nslot[k] = 0;
            }
            TO1_LOG("[JOELMM] apply %s: %d record(s) rewritten, %d stale slot(s)\n",
                    joel ? "JOEL (male life)" : "stock", changed, bad);
        }

    } // namespace

    void SetFemale(bool female) noexcept { g_female = female; }

    void Tick(uint64_t nowMs, uint64_t frame) noexcept
    {
        core::Init(g);
        if (frame < g_nextCheck)
            return;
        g_nextCheck = frame + 30;
        const uint8_t st = engine::lobby::Substate();
        if (st < 3 || st > 6) {
            g_state = -1;
            return;                         // the DC is rewritten per level anyway
        }
        if (nowMs - g_offAt > 2000) {
            g_offAt = nowMs;
            g_off = engine::flag::Present("t2r-no-joel-mm.txt", 120);
        }
        if (!g_scanDone) {
            if (!g_scanning && g_tries < 4) {
                ++g_tries;
                g_scanning = 1;
                for (int k = 0; k < core::kN; ++k)
                    g_nslot[k] = 0;
                HANDLE h = ::CreateThread(nullptr, 0, Scan, nullptr, 0, nullptr);
                if (h)
                    ::CloseHandle(h);
                else
                    g_scanning = 0;
            }
            return;
        }
        const int want = core::Wanted(g_female, g_off) ? 1 : 0;
        if (want == g_state)
            return;
        Apply(want == 1);
        g_state = want;
    }

    void Reset() noexcept
    {
        g_scanDone = 0;
        g_scanning = 0;
        g_tries = 0;
        g_state = -1;
        g_nextCheck = 0;
        for (int k = 0; k < core::kN; ++k)
            g_nslot[k] = 0;
    }

#else // !JOELMM_BUILT

    void SetFemale(bool female) noexcept { g_female = female; }

    void Tick(uint64_t nowMs, uint64_t frame) noexcept
    {
        (void)nowMs;
        (void)frame;
        // The Joel paks are not in this tree; rewriting the sids would point the
        // matcher at pose databases that are not resident.
    }

    void Reset() noexcept {}

#endif // JOELMM_BUILT

} // namespace net::match::joelmm
