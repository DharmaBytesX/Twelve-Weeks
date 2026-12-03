#pragma once

// Pure rules of tools/ext/interrogation.c: the server-reply state, the peer wire,
// the daemon request fields, the 2013 part awards, the tie-break verdict, and the
// interrogation/live predicates. No engine, network, sidecar or clock of its own.
// The lockbox position table lives in tools/ext/lockboxes.h; the owner supplies a
// lookup callback. Tests: mod/tests/interrogation_core_test.cpp.

#include <cstdint>
#include <cstdio>
#include <cstdlib>
#include <cmath>
#include <cstring>

namespace net::interrogation::core {

    // ext MSG_INTERROGATE 0x60: [u8 victim slot][u8 state][u8 killer/team].
    enum WireState : uint8_t {
        kStart              = 1,   // an interrogation pair started on a victim
        kDone               = 2,   // the interrogation finished (victim dead)
        kStopped            = 3,   // the interrogator was downed / killed before the kill frame
        kDialTick           = 4,   // [lockbox team] someone works that safe's dial
        kUnlockInterrupted  = 5,   // [lockbox team][shooter slot] an unlocker was hit
    };

    // The peer wire: [u8 victim][u8 state][u8 killer/team] (3 bytes).
    struct Wire {
        uint8_t victim = 0;
        uint8_t state  = 0;
        uint8_t killer = 0;
    };

    inline bool ParseWire(const uint8_t* buf, uint64_t len, Wire& out) noexcept
    {
        out = Wire{};
        if (!buf || len < 3) return false;
        out.victim = buf[0];
        out.state  = buf[1];
        out.killer = buf[2];
        return true;
    }

    // 2013 constants.
    constexpr int    kDenyParts   = 50;   // killing / downing an interrogator mid-hold
    constexpr float  kLbRange     = 1.7f; // m (horizontal) to the lockbox
    constexpr int    kLbParts     = 250;  // per lockbox stage
    constexpr int    kUnlockParts = 30;   // "Unlock Interrupted"
    constexpr int    kLivesFloor  = 5;    // top up team lives below this
    constexpr int    kLivesAdd    = 10;   // ... by this, both teams
    constexpr int    kNeedDefault = 5;    // interrogations to reveal (2013: 5)

    // The daemon reply (op 0xDD): "on=.. map=.. team=.. need=.. kpi=.. p0=.. p1=..
    // rev0=.. rev1=.. box0=.. box1=.. st0=.. st1=.. h0=.. h1=.. win=.. ended=..
    // hold=.. sp=..".
    struct ReplyState {
        int   ok   = 0;   // a reply (or failure) came back
        int   on   = 0;   // this match is Interrogation
        int   map  = -1;  // daemon MAPS index
        int   team = 0;   // our team
        int   need = 0;   // interrogations needed to reveal the enemy lockbox
        int   kpi  = 0;
        int   p[2] = {0, 0};   // interrogations done per team
        int   rev[2] = {0, 0}; // team has located the ENEMY lockbox
        int   box[2] = {0, 0}; // chosen lockbox candidate index per team
        int   st[2] = {0, 0};  // lockbox stages done per team (0..3)
        int   h[2] = {0, 0};   // percent of the stage being unlocked right now
        int   win  = -1; // winning team or -1
        int   ended = 0;
        int   sp   = 0;  // unlock speed steps so far
        float hold = 0.0f; // seconds one unlock stage takes now
    };

    inline void ParseReply(const char* t, ReplyState& s) noexcept
    {
        s = ReplyState{};
        s.win = -1;
        if (!t) return;
        char k[16], v[32];
        int n = 0;
        while (std::sscanf(t, " %15[^= ]=%31s%n", k, v, &n) == 2) {
            int x = std::atoi(v);
            if (!std::strcmp(k, "on"))      s.on = x;
            else if (!std::strcmp(k, "map")) s.map = x;
            else if (!std::strcmp(k, "team")) s.team = x & 1;
            else if (!std::strcmp(k, "need")) s.need = x;
            else if (!std::strcmp(k, "kpi")) s.kpi = x;
            else if (!std::strcmp(k, "p0")) s.p[0] = x;
            else if (!std::strcmp(k, "p1")) s.p[1] = x;
            else if (!std::strcmp(k, "rev0")) s.rev[0] = x;
            else if (!std::strcmp(k, "rev1")) s.rev[1] = x;
            else if (!std::strcmp(k, "box0")) s.box[0] = x;
            else if (!std::strcmp(k, "box1")) s.box[1] = x;
            else if (!std::strcmp(k, "st0")) s.st[0] = x;
            else if (!std::strcmp(k, "st1")) s.st[1] = x;
            else if (!std::strcmp(k, "h0")) s.h[0] = x;
            else if (!std::strcmp(k, "h1")) s.h[1] = x;
            else if (!std::strcmp(k, "win")) s.win = x;
            else if (!std::strcmp(k, "ended")) s.ended = x;
            else if (!std::strcmp(k, "hold")) s.hold = static_cast<float>(std::atof(v));
            else if (!std::strcmp(k, "sp")) s.sp = x;
            t += n;
        }
        s.ok = 1;
    }

    // The interrogations needed to reveal, defaulting to 5.
    inline int Need(const ReplyState& s) noexcept
    {
        return s.need > 0 ? s.need : kNeedDefault;
    }

    // An Interrogation match is running: substate 6, server said on=1, not opted out.
    inline bool Live(const ReplyState& s, int matchSubstate, bool noInt) noexcept
    {
        return !noInt && s.ok && s.on && matchSubstate == 6;
    }

    // The score banner's mode label.
    inline const char* ModeLabel() noexcept { return "INTERROGATION"; }

    // 2013 part awards.
    constexpr int AwardDeny()   { return kDenyParts; }
    constexpr int AwardUnlock() { return kUnlockParts; }
    constexpr int AwardStage()  { return kLbParts; }

    // The end-of-match team bonus (mode lambda 0x3d80): BLOWOUT_WIN 1000 when the
    // winner opened its box or the server already recorded the win, CLEAR_VICTORY
    // 600 when the intel counters differ by >= 3, MINOR_WIN 300 when by exactly 2.
    inline int MatchBonus(int win, int pWin, int pOther, int stWin,
                          int serverWin, const char** labelOut) noexcept
    {
        if (labelOut) *labelOut = nullptr;
        if (win < 0 || win > 1) return 0;
        const int d = pWin - pOther;
        if (stWin >= 3 || serverWin == win) {
            if (labelOut) *labelOut = "Blowout Win";
            return 1000;
        }
        if (d >= 3) {
            if (labelOut) *labelOut = "Clear Victory";
            return 600;
        }
        if (d == 2) {
            if (labelOut) *labelOut = "Minor Win";
            return 300;
        }
        return 0;
    }

    // ---- lockbox positions --------------------------------------------------
    // A team's lockbox candidate table. The owner fills this from
    // tools/ext/lockboxes.h (LOCKBOXES[map][team]) and supplies box/pos/yaw.
    struct Lockbox {
        int n = 0;                       // candidate count
        float pos[6][3] = {};            // candidate positions
        float yaw[6] = {};               // candidate lid-side yaws (1000 = unset)
    };

    // A team's lockbox position for this match (the daemon picked box[team]).
    // Returns 0 when the map / team / box are unknown or there are no candidates.
    template <class TableFn>
    bool LockboxPos(const ReplyState& s, int team, TableFn tableOf, float out[3]) noexcept
    {
        if (s.map < 0 || team < 0 || team > 1) return false;
        const Lockbox& lb = tableOf(s.map, team);
        if (lb.n <= 0) return false;
        const int bi = s.box[team] % lb.n;
        out[0] = lb.pos[bi][0];
        out[1] = lb.pos[bi][1];
        out[2] = lb.pos[bi][2];
        return true;
    }

    // 3D distance between two points (used for the lockbox range check).
    inline float Dist(const float* a, const float* b) noexcept
    {
        if (!a || !b) return -1.0f;
        const float dx = a[0] - b[0], dy = a[1] - b[1], dz = a[2] - b[2];
        return std::sqrt(dx * dx + dy * dy + dz * dz);
    }

    // The lockbox lid-side yaw (wall normal) for the chosen candidate, or false
    // when the table has none (yaw >= 100 means unset).
    template <class TableFn>
    bool LockboxYaw(const ReplyState& s, int team, TableFn tableOf, float& yaw) noexcept
    {
        if (s.map < 0 || team < 0 || team > 1) return false;
        const Lockbox& lb = tableOf(s.map, team);
        if (lb.n <= 0) return false;
        const int bi = s.box[team] % lb.n;
        const float y = lb.yaw[bi];
        if (y > 100.0f) return false;   // ext: > 100 = unset
        yaw = y;
        return true;
    }

} // namespace net::interrogation::core
