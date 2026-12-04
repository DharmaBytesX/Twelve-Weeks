// ported from tools/ext/paired.c (the g_ps surface bloodbuild reads; the wire / placement are
// not ported -- the mod's own execution system drives the halves)

#include "paired.hpp"

#include "engine/frame.hpp"

namespace net::anim::paired {

    namespace {

        State  g_ps;            // ext g_ps (the subset above)
        uint32_t g_counter;     // ext g_psCounter

        AbortFn g_abortFn;      // ext paired.c: psync_abort -> the consumer's cancel (BbCancelPair)

        // ext g_ps.t0 / g_frame at the move's start. Both clocks are advanced by
        // boot::FrameTick before any producer below runs.
        void StampStart(State& s)
        {
            s.t0Ms = Ms();
            s.startFrame = engine::frame::Count();
            s.shotI = 0;
        }

        void CopyShots(State& s, const uint16_t* shots, const uint8_t* aim, int nshot)
        {
            s.nshot = 0;
            s.shotI = 0;
            if (!shots || !aim)
                return;
            if (nshot < 0)
                nshot = 0;
            if (nshot > 6)
                nshot = 6;
            for (int i = 0; i < nshot; ++i) {
                s.shots[i] = shots[i];
                s.aim[i] = aim[i];
            }
            s.nshot = nshot;
        }

    }

    const State& Get()
    {
        return g_ps;
    }

    double Ms()
    {
        return engine::frame::NowMs();
    }

    bool Active()
    {
        return g_ps.role != 0;
    }

    void BeginAttacker(int attSlot, int vicSlot, uint64_t vicSid, uint64_t weapon, uint64_t move, float killS)
    {
        g_ps = State{};
        g_ps.role = 1;
        g_ps.kind = kMeleeExec;
        g_ps.uid = ++g_counter;
        g_ps.att = attSlot;             // our own slot (ext g_ps.att)
        g_ps.vic = vicSlot;
        g_ps.entAtt = SID("player");
        g_ps.entVic = vicSid;
        g_ps.flags = kFLethal;          // the mod's execution kills the victim
        g_ps.weapon = weapon;
        g_ps.move = move;
        g_ps.killS = killS;
        StampStart(g_ps);
    }

    void BeginRevive(int attSlot, int vicSlot, uint64_t vicSid, uint64_t move, float killS)
    {
        g_ps = State{};
        g_ps.role = 1;
        g_ps.kind = kRevive;
        g_ps.uid = ++g_counter;
        g_ps.att = attSlot;
        g_ps.vic = vicSlot;
        g_ps.entAtt = SID("player");
        g_ps.entVic = vicSid;
        g_ps.flags = 0;                 // revive is not lethal
        g_ps.move = move;
        g_ps.killS = killS;
        StampStart(g_ps);
    }

    void BeginVictim(int attSlot, int vicSlot, uint64_t attSid, uint64_t move, float killS)
    {
        g_ps = State{};
        g_ps.role = 2;
        g_ps.kind = kMeleeExec;
        g_ps.uid = ++g_counter;
        g_ps.att = attSlot;
        g_ps.vic = vicSlot;             // our own slot (ext g_ps.vic)
        g_ps.entAtt = attSid;
        g_ps.entVic = SID("player");
        g_ps.flags = kFLethal;          // we are being executed: the attacker's half kills us
        g_ps.weapon = 0;                // not carried on the sync event
        g_ps.move = move;
        g_ps.killS = killS;
        StampStart(g_ps);
    }

    void BeginPulloutAttacker(int attSlot, int vicSlot, uint64_t vicSid,
                              uint64_t uid, uint64_t move)
    {
        g_ps = State{};
        g_ps.role = 1;
        g_ps.kind = kCtxdown;
        g_ps.uid = static_cast<uint32_t>(uid ? uid : ++g_counter);
        g_ps.att = attSlot;
        g_ps.vic = vicSlot;
        g_ps.entAtt = SID("player");
        g_ps.entVic = vicSid;
        g_ps.flags = 0;                 // the counter, not a lethal execution
        g_ps.move = move;
        StampStart(g_ps);
    }

    void BeginPulloutVictim(int attSlot, int vicSlot, uint64_t attSid,
                            uint64_t uid, uint64_t move)
    {
        g_ps = State{};
        g_ps.role = 2;
        g_ps.kind = kCtxdown;
        g_ps.uid = static_cast<uint32_t>(uid ? uid : ++g_counter);
        g_ps.att = attSlot;
        g_ps.vic = vicSlot;
        g_ps.entAtt = attSid;
        g_ps.entVic = SID("player");
        g_ps.flags = 0;
        g_ps.move = move;
        StampStart(g_ps);
    }

    void BeginGunExec(int attSlot, int vicSlot, uint64_t vicSid, uint64_t weapon,
                      uint64_t move, float killS,
                      const uint16_t* shots, const uint8_t* aim, int nshot)
    {
        BeginAttacker(attSlot, vicSlot, vicSid, weapon, move, killS);
        g_ps.kind = kGunExec;
        CopyShots(g_ps, shots, aim, nshot);
    }

    void BeginGunExecVictim(int attSlot, int vicSlot, uint64_t attSid, uint64_t move,
                            float killS,
                            const uint16_t* shots, const uint8_t* aim, int nshot)
    {
        BeginVictim(attSlot, vicSlot, attSid, move, killS);
        g_ps.kind = kGunExec;
        CopyShots(g_ps, shots, aim, nshot);
    }

    void SetDurations(float attDur, float vicDur) noexcept
    {
        g_ps.attDur = attDur > 0.0f ? attDur : 0.0f;
        g_ps.vicDur = vicDur > 0.0f ? vicDur : 0.0f;
    }

    void SetShotSchedule(const uint16_t* shots, const uint8_t* aim, int nshot)
    {
        CopyShots(g_ps, shots, aim, nshot);
    }

    int NextShot()
    {
        if (g_ps.role == 0 || g_ps.nshot <= 0)
            return -1;
        if (g_ps.shotI < 0)
            g_ps.shotI = 0;
        for (int i = g_ps.shotI; i < g_ps.nshot && i < 6; ++i) {
            if (g_ps.shots[i] & 0x8000)
                continue;
            g_ps.shotI = i + 1;
            return i;
        }
        g_ps.shotI = g_ps.nshot;
        return -1;
    }

    void End(bool aborted)
    {
        if (aborted && g_abortFn)
            g_abortFn(g_ps.att, g_ps.vic);
        g_ps.role = 0;
        g_ps.kind = 0;
        g_ps.att = -1;
        g_ps.vic = -1;
        g_ps.entAtt = 0;
        g_ps.entVic = 0;
        g_ps.flags = 0;
        g_ps.weapon = 0;
        g_ps.move = 0;
        g_ps.killS = 0.0f;
        g_ps.t0Ms = 0.0;
        g_ps.startFrame = 0;
        g_ps.attDur = 0.0f;
        g_ps.vicDur = 0.0f;
        g_ps.nshot = 0;
        g_ps.shotI = 0;
        for (int i = 0; i < 6; ++i) {
            g_ps.shots[i] = 0;
            g_ps.aim[i] = 0;
        }
        // uid is kept: a consumer dedupes on it and a cleared uid must not re-fire the same
        // move. The next Begin* bumps it.
    }

    void SetAbortHandler(AbortFn fn)
    {
        g_abortFn = fn;
    }

    void Reset()
    {
        g_ps = State{};
        g_counter = 0;
    }

}
