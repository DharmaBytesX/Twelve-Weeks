#pragma once

#include "revive2013-core.hpp"

#include <cstdint>

// Native `revive2013.c`: 2013 Factions revive psync pair. `t2r-old-revive`,
// `t2r-revive-2013`, `t2r-no-engine-sfx`, `t2r-no-revive-sound`. `PS_REVIVE`.
// Kneel help-up (`revive_nr`) uses `Spd`/`Finish`; clip tables are a native seam.
namespace net::match::revive2013 {

    bool Off(); bool ReviveNr(); bool ProneReviver();

    // `rv_left_ms`. `progress`,`sum`.
    double LeftMs(int vic,float progress,float sum);

    // `rv_ps_start`. `vic`. Returns true if paired move started (`paired::kRevive`).
    bool Start(uint32_t vic);
    void Cancel(const char* why);            // `psync_abort`
    bool Complete(uint32_t who);             // `rv_ps_complete`
    void FinishRemote(uint32_t target);      // `rv_ps_finish_remote` (MSG_REVIVE)
    void Ended(const char* why,bool cancelled);
    void Tick(uint64_t now);

    bool VictimBegin(uint32_t slot);         // `rv_victim_begin`
    void VictimCancel(const char* why);
    bool MoveActive(); bool MoveMine(); bool VictimMove(); bool ProneMove();

    void Reset();

} // namespace net::match::revive2013
