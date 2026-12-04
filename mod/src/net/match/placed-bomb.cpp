#include "placed-bomb.hpp"

#include "engine/flag.hpp"
#include "engine/lobby.hpp"
#include "net/online/net-session.hpp"
#include "net/protocol/net-protocol.hpp"
#include "sid/sid.hpp"

#include <windows.h>

#include <cstring>

namespace net::match::placed_bomb {

    namespace {

        // one placed mine; shared by owner + peers (first trigger wins)
        struct Mine {
            bool used = false;
            bool armed = false;
            bool boomed = false;
            uint16_t id = 0;
            int owner = -1;
            float pos[3] = { 0, 0, 0 };
            uint64_t placedMs = 0;
            uint64_t trigMs = 0;
            uint64_t handle = 0;
            float radius = core::kRadius;
            float fuseS = core::kFuseS;
        };

        struct State {
            Mine mines[core::kMax];
            int n = 0;
            uint8_t seq = 0;
        };

        State g;
        SpawnFn g_spawn = nullptr;
        RemoveFn g_remove = nullptr;
        BlastFn g_blast = nullptr;

        bool InMatch() { return engine::lobby::Substate() == engine::lobby::kSubstateInMatch; }
        int Me() { return net::session::MySlot(); }
        uint64_t Now() { return ::GetTickCount64(); }

        void Send(uint8_t op, const uint8_t* payload, uint8_t plen)
        {
            uint8_t buf[16];
            buf[0] = op;
            if (plen) std::memcpy(buf + 1, payload, plen);
            net::session::SendEventRaw(core::kMsgMine, buf,
                                       static_cast<uint8_t>(1 + plen), kBroadcastSlot);
        }

        void Boom(Mine& m)
        {
            if (m.boomed) return;
            m.boomed = true;
            if (g_blast) g_blast(m.pos, m.radius, m.owner);
            if (m.handle && g_remove) { g_remove(m.handle); m.handle = 0; }
        }

        void RemoveLocal(Mine& m)
        {
            m.used = false;
            if (m.handle && g_remove) { g_remove(m.handle); m.handle = 0; }
            --g.n;
        }

        Mine* Find(uint16_t id)
        {
            for (Mine& m : g.mines)
                if (m.used && m.id == id) return &m;
            return nullptr;
        }

    } // namespace

    void SetSpawnFn(SpawnFn fn) { g_spawn = fn; }
    void SetRemoveFn(RemoveFn fn) { g_remove = fn; }
    void SetBlastFn(BlastFn fn) { g_blast = fn; }

    bool Off() { return engine::flag::Present("t2r-no-placed-bomb.txt"); }
    int Count() { return g.n; }
    uint16_t NextId() { return ++g.seq; }

    void Reset()
    {
        for (Mine& m : g.mines) m = Mine{};
        g.n = 0;
        g.seq = 0;
    }

    // place a 2013 proximity nail bomb on the floor; per-owner cap kCapOwner.
    bool Place(const float pos[3], int ownerSlot, int bombExpert, int explosionExpert)
    {
        if (Off() || !InMatch() || !pos) return false;

        int owned = 0;
        for (const Mine& m : g.mines)
            if (m.used && !m.boomed && m.owner == ownerSlot) ++owned;
        if (owned >= core::kCapOwner) return false;

        int idx = -1;
        for (int k = 0; k < core::kMax; ++k)
            if (!g.mines[k].used) { idx = k; break; }
        if (idx < 0) return false;

        Mine& m = g.mines[idx];
        m = Mine{};
        m.used = true;
        m.id = NextId();
        m.owner = ownerSlot;
        m.pos[0] = pos[0];
        m.pos[1] = pos[1] + core::kRestH;
        m.pos[2] = pos[2];
        m.placedMs = Now();
        m.radius = core::Radius(explosionExpert);
        m.fuseS = core::FuseS(bombExpert);

        float p3[3] = { m.pos[0], m.pos[1], m.pos[2] };
        float normal[3] = { 0.0f, 1.0f, 0.0f };
        const bool oldLook = engine::flag::Present("t2r-old-trap.txt")
            || engine::flag::Present("t2r-pb-pipe-look.txt");
        const char* sid = oldLook ? "pipe-bomb" : "trap-bomb";
        m.handle = g_spawn ? g_spawn(sid, p3, normal) : 0;
        ++g.n;

        // MSG_MINE op1 place [id u16][pos xyz]
        uint8_t payload[14];
        payload[0] = static_cast<uint8_t>(m.id);
        payload[1] = static_cast<uint8_t>(m.id >> 8);
        std::memcpy(payload + 2, m.pos, 12);
        Send(core::kPlace, payload, 14);
        return true;
    }

    void Trigger(uint16_t id, int /*bySlot*/)
    {
        Mine* m = Find(id);
        if (!m || !m->armed || m->boomed) return;
        if (m->trigMs == 0) m->trigMs = Now();
        uint8_t payload[2] = { static_cast<uint8_t>(id), static_cast<uint8_t>(id >> 8) };
        Send(core::kTrigger, payload, 2);
    }

    void Shot(uint16_t id)
    {
        uint8_t payload[2] = { static_cast<uint8_t>(id), static_cast<uint8_t>(id >> 8) };
        Send(core::kShot, payload, 2);
        Mine* m = Find(id);
        if (m && m->armed) m->trigMs = Now();   // enemy fire detonates at once
    }

    void Remove(uint16_t id)
    {
        Mine* m = Find(id);
        if (!m) return;
        RemoveLocal(*m);
        uint8_t payload[2] = { static_cast<uint8_t>(id), static_cast<uint8_t>(id >> 8) };
        Send(core::kRemove, payload, 2);
    }

    // `pb_mine_near`: no spawner within r of a live mine (any team).
    bool MineNear(const float p[3], float r)
    {
        if (!p) return false;
        for (const Mine& m : g.mines)
            if (m.used && !m.boomed && core::Near(m.pos, p, r)) return true;
        return false;
    }

    // 3-D proximity trigger: `slot` enemy of `m.owner` inside `radius`.
    void NoteProximity(uint16_t id, int slot, const float pos[3], bool friendly)
    {
        Mine* m = Find(id);
        if (!m || !m->used || m->boomed || !m->armed) return;
        if (slot == m->owner || friendly || !pos) return;   // mine ignores owner's team
        if (core::Near(m->pos, pos, m->radius)) Trigger(id, slot);
    }

    void OnEvent(uint8_t sender, const uint8_t* data, uint8_t size)
    {
        if (!data || size < 1) return;
        const uint8_t op = data[0];
        const uint8_t* p = data + 1;
        const int plen = static_cast<int>(size) - 1;

        if (op == core::kPlace && plen >= 14) {
            Mine m;
            m.used = true;
            m.id = static_cast<uint16_t>(p[0] | (p[1] << 8));
            std::memcpy(m.pos, p + 2, 12);
            m.owner = sender;
            m.placedMs = Now();
            for (Mine& x : g.mines)
                if (!x.used) { x = m; ++g.n; break; }
            return;
        }

        if (plen < 2) return;
        const uint16_t id = static_cast<uint16_t>(p[0] | (p[1] << 8));
        Mine* m = Find(id);
        if (!m) return;

        if (op == core::kRemove) {
            RemoveLocal(*m);
        } else if (op == core::kTrigger || op == core::kShot) {
            if (m->armed) m->trigMs = Now();
        }
    }

    void Tick(uint64_t now)
    {
        if (Off()) return;
        for (Mine& m : g.mines) {
            if (!m.used || m.boomed) continue;
            if (!m.armed && now - m.placedMs >= static_cast<uint64_t>(core::kArmS * 1000.0f))
                m.armed = true;   // PB_ARM_S
            if (m.armed && m.trigMs && now - m.trigMs >= static_cast<uint64_t>(m.fuseS * 1000.0f))
                Boom(m);          // PB_FUSE_S x Bomb Expert
        }
    }

} // namespace net::match::placed_bomb
