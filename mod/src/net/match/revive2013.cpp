#include "revive2013.hpp"

#include "engine/flag.hpp"
#include "engine/lobby.hpp"
#include "net/anim/paired.hpp"
#include "net/match/downed-state.hpp"
#include "net/match/net-player.hpp"
#include "net/online/net-session.hpp"
#include "sid/sid.hpp"

#include <windows.h>

namespace net::match::revive2013 {

    namespace {

        struct Runtime {
            int vic = 0;                // our own body is the revived half
            int unarm = 0;              // reviver holstered weapon (native seam)
            uint64_t t0 = 0;
            uint32_t uid = 0;
            bool fin = false;           // revive booked -> FINISH segment
            uint64_t finMs = 0;
            bool rvnr = false;          // kneel help-up chain
            bool prone = false;         // prone reviver / prone variant
            uint32_t rvnrSet = 0;
        };

        Runtime g;

        const net::anim::paired::State& Ps() { return net::anim::paired::Get(); }

    } // namespace

    // ---- sidecars ------------------------------------------------------------

    bool Off() { return engine::flag::Present("t2r-old-revive.txt"); }   // old gesture hand-out
    bool ReviveNr() { return !engine::flag::Present("t2r-revive-2013.txt"); }   // kneel help-up; sidecar = 2013 pair
    bool ProneReviver() { return g.prone; }

    // ---- pure timing (also in revive2013-core.hpp) --------------------------

    double LeftMs(int /*vic*/, float progress, float sum)
    {
        if (sum <= 0.0f) return core::kReviveSeconds * 1000.0;
        const double left = (1.0 - progress) / sum * 1000.0;
        return left > 0.0 ? left : 0.0;
    }

    // ---- psync pair (ENTER -> LOOP -> FINISH), native `paired` bridge -------

    bool Start(uint32_t vic)
    {
        if (Off()) return false;
        if (vic >= kMaxNetPlayers) return false;
        if (net::match::downed::IsDown()) return false;                 // reviver can't be downed
        if (engine::lobby::Substate() != engine::lobby::kSubstateInMatch) return false;

        // kneel help-up chain when `revive_nr` clips are loaded; native table seam.
        g.rvnr = ReviveNr();
        g.rvnrSet = g.prone ? 1u : 0u;

        net::anim::paired::BeginRevive(
            net::session::MySlot(),
            static_cast<int>(vic),
            NetPlayers::BySlot(vic).npcSid,
            SID("revive-enter"),
            core::kReviveSeconds);

        g.t0 = ::GetTickCount64();
        g.uid = Ps().uid;
        g.fin = false;
        return true;                                                    // no raw psync; `paired::kRevive`
    }

    void Cancel(const char* /*why*/)                                    // `psync_abort`, both halves blend out
    {
        if (MoveMine() && !g.fin) net::anim::paired::End(true);
    }

    bool Complete(uint32_t who)                                         // `rv_ps_complete`
    {
        if (!MoveMine() || Ps().vic != static_cast<int>(who)) return false;
        if (!g.fin) { g.fin = true; g.finMs = ::GetTickCount64(); }
        return true;                                                    // a move of ours handles the stand-up
    }

    void FinishRemote(uint32_t target)                                  // `rv_ps_finish_remote` (MSG_REVIVE)
    {
        if (!MoveActive() || Ps().vic != static_cast<int>(target) || g.fin) return;
        g.fin = true;
        g.finMs = ::GetTickCount64();
    }

    void Ended(const char* /*why*/, bool cancelled)                     // `rv_ps_ended`
    {
        net::anim::paired::End(cancelled);
    }

    bool MoveActive() { return Ps().role != 0 && Ps().kind == net::anim::paired::kRevive; }
    bool MoveMine()   { return Ps().role == 1 && Ps().kind == net::anim::paired::kRevive; }
    bool VictimMove() { return Ps().role == 2 && Ps().kind == net::anim::paired::kRevive; }
    bool ProneMove()  { return g.rvnr && g.rvnrSet == 1 && MoveActive(); }

    // ---- revived side --------------------------------------------------------

    bool VictimBegin(uint32_t slot)                                     // `rv_victim_begin`
    {
        if (Off() || slot >= kMaxNetPlayers) return false;
        if (!net::match::downed::IsDown()) return false;                // lying downed, alive
        if (engine::lobby::Substate() != engine::lobby::kSubstateInMatch) return false;
        g.vic = 1;
        return true;                                                    // `paired` victim half; no raw `uc4_stop`
    }

    void VictimCancel(const char* /*why*/) { g.vic = 0; }

    // ---- per frame -----------------------------------------------------------

    void Tick(uint64_t /*now*/)
    {
        if (!MoveActive()) { g.vic = 0; g.fin = false; }
    }

    void Reset() { g = Runtime{}; }

} // namespace net::match::revive2013
