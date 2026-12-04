#include "itemspots.hpp"

#include "log.hpp"
#include "engine/flag.hpp"
#include "engine/frame.hpp"
#include "engine/lobby.hpp"
#include "net/online/net-session.hpp"
#include "net/protocol/net-protocol.hpp"
#include "match.hpp"

#include <windows.h>

#include <cstring>

namespace net::match::itemspots {

    namespace {

        struct Cell {
            int st = 0;                 // 0 wait, 1 hold, 2 cool, 3 claim
            int rolls = 0;
            int taken = -1;
            int item = -1;
            uint64_t handle = 0;
            uint64_t due = 0;
            uint64_t spawnedMs = 0;
            uint64_t claimMs = 0;
            int winRoll = -1, winSlot = -1;
            uint64_t bag = 0;
        };

        struct State {
            uint32_t seed = 0;
            bool seedKnown = false;
            bool active = false;
            int map = -1;
            int n = 0;
            int satGot = 0;
            uint64_t liveMs = 0;
            uint64_t seedTxMs = 0, seedRqMs = 0, seedTxUntil = 0;
            core::Spot spots[core::kIspMax];
            Cell cells[core::kIspMax];
            bool scavenger2 = false;
        };

        State g;
        SpawnFn g_spawn = nullptr;
        RemoveFn g_remove = nullptr;
        ConsumeFn g_consume = nullptr;

        bool OffFlag() { return engine::flag::Present("t2r-no-itemspots.txt"); }
        bool SatOff() { return !engine::flag::Present("t2r-map-satchels.txt"); }      // 2013 satchels OFF; sidecar on
        bool SatchelDisabled() { return engine::flag::Present("t2r-no-satchel.txt"); }
        bool ScavOld() { return engine::flag::Present("t2r-scav-satchel-old.txt"); }
        bool NoSatchelScale() { return engine::flag::Present("t2r-no-satchel-scale.txt"); }
        bool NoSdLongray() { return engine::flag::Present("t2r-no-sd-longray.txt"); }   // reserved
        bool IsHost() { return net::session::IsHost(); }
        int Me() { return net::session::MySlot(); }
        uint64_t Now() { return ::GetTickCount64(); }

        bool HasSatSpots()
        {
            for (int i = 0; i < g.n; ++i) if (core::IsSatSpot(g.spots[i])) return true;
            return false;
        }

        void Send(uint8_t op, const uint8_t* payload, uint8_t plen, uint8_t target)
        {
            uint8_t buf[8];
            buf[0] = op;
            if (plen) std::memcpy(buf + 1, payload, plen);
            net::session::SendEventRaw(static_cast<uint8_t>(core::kMsgIspot), buf,
                                       static_cast<uint8_t>(1 + plen), target);
        }

        void SendSeed()
        {
            uint8_t b[4] = {
                static_cast<uint8_t>(g.seed),
                static_cast<uint8_t>(g.seed >> 8),
                static_cast<uint8_t>(g.seed >> 16),
                static_cast<uint8_t>(g.seed >> 24)
            };
            Send(1, b, 4, kBroadcastSlot);
            g.seedTxMs = Now();
            g.seedTxUntil = g.seedTxMs + 60000;
        }

        void AskSeed()
        {
            const uint64_t now = Now();
            if (now - g.seedRqMs < 2000) return;
            g.seedRqMs = now;
            Send(0, nullptr, 0, 0);   // ask host
        }

        const char* ItemOf(int spot, int r)
        {
            if (r == core::kIspSatchel) return "parts";
            const core::Spot& s = g.spots[spot];
            if (r < 0 || r >= s.n) return nullptr;
            return s.c[r].item;
        }

        void Remove(uint64_t& handle)
        {
            if (handle && g_remove) g_remove(handle);
            handle = 0;
        }

        void Spawn(int spot)
        {
            Cell& c = g.cells[spot];
            const core::Spot& s = g.spots[spot];
            const int n = s.n;
            int r = core::Roll(s, g.seed, spot, c.rolls);
            const bool satchelSpot = core::IsSatSpot(s);
            const bool satchel = !SatchelDisabled() && !SatOff();
            if (satchelSpot) r = satchel ? core::kIspSatchel : -1;
            else if (satchel && g.n > 1 && !HasSatSpots()) {
                const int a = static_cast<int>(g.seed % static_cast<uint32_t>(g.n));
                const int b = (a + g.n / 2) % g.n;
                if (c.rolls == 0 && (spot == a || spot == b)) r = core::kIspSatchel;
            }
            if (!satchelSpot && satchel && core::Rnd(g.seed, spot, c.rolls, 11) % 100 < core::kIspSatPct)
                r = core::kIspSatchel;
            if (r == core::kIspSatchel && g.satGot >= core::kIspSatMax) r = -1;   // one player at most kIspSatMax
            // build-199/202 Scavenger II+ books an execution satchel immediately.
            if (g.scavenger2 && !ScavOld() && r != core::kIspSatchel) r = core::kIspSatchel;

            Remove(c.handle); Remove(c.bag);
            c.item = r;
            ++c.rolls;

            const uint64_t now = Now();
            c.due = now + core::RespawnMs(s);
            c.spawnedMs = now;
            c.st = (r >= 0 || r == core::kIspSatchel) ? 1 : 2;   // hold or cool
            c.claimMs = 0;

            if (r < 0 && r != core::kIspSatchel) return;
            const char* item = ItemOf(spot, r);
            if (!item) return;

            SpawnArgs args;
            args.item = item;
            const float up = core::Up(item, NoSatchelScale());
            args.pos[0] = s.p[0]; args.pos[1] = s.p[1] + s.dy + up; args.pos[2] = s.p[2];
            args.q[0]=s.q[0]; args.q[1]=s.q[1]; args.q[2]=s.q[2]; args.q[3]=s.q[3];
            args.count = core::Count(item);
            args.spot = spot; args.roll = c.rolls - 1; args.slot = -1;
            c.handle = g_spawn ? g_spawn(args) : 0;

            if (r == core::kIspSatchel && !engine::flag::Present("t2r-no-satchel-bag.txt"))
                c.bag = c.handle;   // visible bag shares pickup handle seam

            (void)NoSdLongray();
        }

    } // namespace

    void SetSpawnFn(SpawnFn fn) { g_spawn = fn; }
    void SetRemoveFn(RemoveFn fn) { g_remove = fn; }
    void SetConsumeFn(ConsumeFn fn) { g_consume = fn; }

    bool Off() { return OffFlag(); }
    uint32_t Seed() { return g.seed; }

    void Reset()
    {
        g = State{};
        g.seedKnown = false;
    }

    void ClearSpots() { g.n = 0; for (Cell& c : g.cells) c = Cell{}; }

    int RegisterSpot(const core::Spot& s)
    {
        if (g.n >= core::kIspMax) return -1;
        g.spots[g.n] = s;
        g.cells[g.n] = Cell{};
        return g.n++;
    }

    void NoteScavenger(bool scavenger2) { g.scavenger2 = scavenger2; }

    void Tick(uint64_t now)
    {
        if (Off()) return;
        if (engine::lobby::Substate() != engine::lobby::kSubstateInMatch) { g.active = false; return; }
        if (!g.active) { g.active = true; g.liveMs = now; }
        if (!g.seedKnown) {
            if (IsHost()) { g.seed = static_cast<uint32_t>(now ^ 0x9E3779B9u); g.seedKnown = true; SendSeed(); }
            else AskSeed();
        } else if (IsHost() && now < g.seedTxUntil && now - g.seedTxMs > 30000) SendSeed();

        for (int i = 0; i < g.n; ++i) {
            Cell& c = g.cells[i];
            const uint64_t start = g.liveMs + core::kIspStartMs + core::kIspStaggerMs * static_cast<uint64_t>(i);
            if (c.st == 0) {
                if (now >= start) Spawn(i);
                continue;
            }
            // claim timeout: no GRANT for 4 s, claimer keeps its item
            if (c.st == 3 && now - c.claimMs > 4000) { c.st = 1; }
            if (now >= c.due && c.st != 3) Spawn(i);
        }
    }

    void NotePickup(int spot, int roll, int slot)
    {
        if (Off() || spot < 0 || spot >= g.n) return;
        Cell& c = g.cells[spot];
        if (g.spots[spot].shared) { c.due = Now() + core::RespawnMs(g.spots[spot]); Spawn(spot); return; } // local copy
        if (c.taken >= roll) return;
        c.taken = roll;
        if (IsHost()) {
            // first claim of that roll wins
            if (c.winRoll == roll) { /* later claims hear same grant */ }
            else { c.winRoll = roll; c.winSlot = slot; }
            const int winner = c.winSlot;
            uint8_t b[3] = { static_cast<uint8_t>(spot), static_cast<uint8_t>(roll), static_cast<uint8_t>(winner) };
            Send(3, b, 3, kBroadcastSlot);   // GRANT x3
            c.st = 2; c.due = Now() + core::RespawnMs(g.spots[spot]);
            Remove(c.handle);
        } else {
            c.st = 3; c.claimMs = Now();
            uint8_t b[2] = { static_cast<uint8_t>(spot), static_cast<uint8_t>(roll) };
            Send(2, b, 2, 0);   // CLAIM to host

        }
    }

    void OnEvent(uint8_t sender, const uint8_t* data, uint8_t size)
    {
        if (Off() || !data || size < 1) return;
        const uint8_t op = data[0];
        const uint8_t* p = data + 1;
        const int plen = static_cast<int>(size) - 1;
        if (op == 0) { if (IsHost()) SendSeed(); return; }                                  // ask seed
        if (op == 1 && plen >= 4) {                                                         // seed
            if (IsHost()) return;
            g.seed = static_cast<uint32_t>(p[0]) | (static_cast<uint32_t>(p[1]) << 8)
                   | (static_cast<uint32_t>(p[2]) << 16) | (static_cast<uint32_t>(p[3]) << 24);
            g.seedKnown = true; return;
        }
        if (op == 2 && plen >= 2) {                                                         // CLAIM -> host
            if (!IsHost()) return;
            const int spot = p[0], roll = p[1];
            if (spot < 0 || spot >= g.n) return;
            Cell& c = g.cells[spot];
            if (c.winRoll != roll) { c.winRoll = roll; c.winSlot = sender; }
            uint8_t b[3] = { p[0], p[1], static_cast<uint8_t>(c.winSlot) };
            Send(3, b, 3, kBroadcastSlot);
            return;
        }
        if (op == 3 && plen >= 3) {                                                         // GRANT
            const int spot = p[0], roll = p[1], winner = p[2];
            if (spot < 0 || spot >= g.n) return;
            Cell& c = g.cells[spot];
            if (winner != Me()) {
                // loser's engine handed the item locally: take it back out
                if (g_consume) g_consume(Me(), ItemOf(spot, c.item), core::Count(ItemOf(spot, c.item)));
                Remove(c.handle);
            } else {
                if (winner == Me() && ItemOf(spot, c.item) &&
                    std::strcmp(ItemOf(spot, c.item), "parts") == 0) {
                    ++g.satGot;
                    net::match::Get().stats[Me()].parts += core::kIspSatParts;   // satchel clan supplies
                }
            }
            c.st = 2; c.due = Now() + core::RespawnMs(g.spots[spot]);
            if (c.item == core::kIspSatchel || c.item >= 0) Remove(c.handle);
            return;
        }
    }

} // namespace net::match::itemspots
