#include "medkits.hpp"

#include "medkits-table.hpp"

#include "log.hpp"
#include "engine/flag.hpp"
#include "engine/lobby.hpp"
#include "net/online/net-session.hpp"
#include "net/protocol/net-protocol.hpp"

#include <windows.h>

#include <cstring>

namespace net::match::medkits {

    namespace {

        struct Kit {
            int st = core::kWait;
            int cycle = 0, taken = -2;
            float p[3]{};
            uint64_t handle = 0, due = 0, spawnedMs = 0;
        };

        struct State {
            bool active = false;
            int map = -1, n = 0;
            uint64_t liveMs = 0;
            Kit k[core::kMkMax];
            int qty = 0; bool qtyOk = false;
        };

        State g;
        SpawnFn g_spawn = nullptr;
        RemoveFn g_remove = nullptr;
        bool g_shared = false;

        bool Off() { return engine::flag::Present("t2r-no-medkit-respawn.txt"); }
        bool InMatch() { return engine::lobby::Substate() == engine::lobby::kSubstateInMatch; }
        int Me() { return net::session::MySlot(); }
        uint64_t Now() { return ::GetTickCount64(); }

        void Send(const uint8_t* b, uint8_t len, uint8_t target)
        {
            net::session::SendEventRaw(static_cast<uint8_t>(core::kMsgMedkit), b, len, target);
        }

        void Taken(int ki, uint64_t now)
        {
            Kit& c = g.k[ki];
            const int n = c.cycle - 1;
            c.taken = n;
            if (c.handle && g_remove) g_remove(c.handle);
            c.handle = 0;
            c.st = core::kCool;
            c.due = now + core::DelayMs(ki, n);
            uint8_t m[3] = { 2, static_cast<uint8_t>(ki), static_cast<uint8_t>(n) };
            Send(m, 3, kBroadcastSlot);
        }

        void SpawnKit(int ki)
        {
            Kit& c = g.k[ki];
            const int n = c.cycle;
            if (c.taken >= n) { c.cycle++; c.st = core::kCool; c.due = Now() + core::DelayMs(ki, n); return; }
            float pos[3] = { c.p[0], c.p[1] + core::kMkUp, c.p[2] };
            SpawnArgs a; a.item = "health-kit"; a.pos[0]=pos[0]; a.pos[1]=pos[1]; a.pos[2]=pos[2];
            a.count = 1; a.kit = ki; a.cycle = n;
            uint64_t h = g_spawn ? g_spawn(a) : 0;
            if (!h || h == ~0ULL) { c.st = core::kCool; c.due = Now() + 10000; return; }
            c.handle = h; c.st = core::kHold; c.spawnedMs = Now(); c.cycle = n + 1;
        }

    } // namespace

    void SetSpawnFn(SpawnFn fn) { g_spawn = fn; }
    void SetRemoveFn(RemoveFn fn) { g_remove = fn; }
    bool Shared() { return g_shared; }

    void Reset() { g = State{}; g_shared = engine::flag::Present("t2r-medkit-shared.txt"); }

    int RegisterSpot(const float p[3])
    {
        if (!p || g.n >= core::kMkMax) return -1;
        Kit& c = g.k[g.n]; c.p[0]=p[0]; c.p[1]=p[1]; c.p[2]=p[2]; c.st = core::kWait; c.taken = -2;
        return g.n++;
    }

    void NoteHealthKitQty(int qty)
    {
        if (g.qtyOk && qty > g.qty && g.n > 0) {
            // nearest active kit within range -> taken
            int best = -1; float bestD = core::kPickupRange;
            for (int i = 0; i < g.n; ++i) {
                Kit& c = g.k[i];
                if (c.st != core::kHold && c.st != core::kEngine) continue;
                const float dx = c.p[0], dz = c.p[2];   // caller player pos not wired; range check left to consumer
                (void)dx; (void)dz; best = i; break;
            }
            if (best >= 0) { Taken(best, Now()); }
        }
        g.qty = qty; g.qtyOk = true;
    }

    void NotePickup(int kit) { if (kit >= 0 && kit < g.n) Taken(kit, Now()); }

    void OnEvent(uint8_t sender, const uint8_t* data, uint8_t size)
    {
        if (!data || size < 3 || !g.active || !InMatch()) return;
        if (sender == static_cast<uint8_t>(Me())) return;
        if (!g_shared) return;                                  // per-player kits
        if (data[0] != 2) return;                               // MSG_MEDKIT op2 taken
        const int ki = data[1], n = static_cast<int>(static_cast<int8_t>(data[2]));
        if (ki < 0 || ki >= g.n) return;
        Kit& c = g.k[ki];
        if (n > c.taken) c.taken = n;
        if (c.st == core::kHold && c.cycle - 1 == n) {
            if (c.handle && g_remove) g_remove(c.handle);
            c.handle = 0; c.st = core::kCool; c.due = Now() + core::DelayMs(ki, n);
        }
    }

    void Tick(uint64_t now)
    {
        if (Off()) return;
        if (!InMatch()) { if (g.active || g.liveMs) Reset(); return; }
        if (!g.liveMs) {
            g.liveMs = now; g.active = true; g.n = 0;
            // `MK_TAB` added-map kits (engine `to1-healthkit-N` spawners take precedence)
            const int map = engine::lobby::MapIndex();
            g.map = map;
            for (size_t t = 0; t < sizeof(MK_TAB)/sizeof(*MK_TAB); ++t)
                if (MK_TAB[t].map == map)
                    for (int i = 0; i < MK_TAB[t].n && g.n < core::kMkMax; ++i) {
                        Kit& c = g.k[g.n]; std::memcpy(c.p, MK_TAB[t].p[i].p, 12);
                        c.st = core::kWait; c.due = now + core::kMkStartMs + core::kMkStaggerMs * static_cast<uint64_t>(g.n); c.taken = -2;
                        g.n++;
                    }
            g.active = g.n > 0;
        }
        if (!g.active || !g_spawn) return;
        for (int i = 0; i < g.n; ++i) {
            Kit& c = g.k[i];
            if (c.handle && c.st == core::kHold && now - c.spawnedMs > 800) { /* drops_alive consumer seam */ }
            if (c.st == core::kCool) { if (now >= c.due) c.st = core::kWait; else continue; }
            if (c.st != core::kWait || now < c.due) continue;
            SpawnKit(i);
        }
    }

} // namespace net::match::medkits
