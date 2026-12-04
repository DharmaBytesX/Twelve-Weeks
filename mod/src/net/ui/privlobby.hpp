#pragma once

#include "privlobby-core.hpp"

#include <cstdint>

// Native `privlobby.c`: PRIVATE MATCH. `to1/private13`, `to1/private13s`,
// daemon op 0xF8/0xF9. `t2r-no-private`, `T2R_RELEASE`, `T2R_PRIVATE=0`.
namespace net::ui::privlobby {

    void Open(const char* why);              // push to1/private13
    void Reset(); void Tick(uint64_t now);   // STATE poll + queue + go->mk_search + reopen

    bool Off(); bool Have(); const core::State& State();

    bool Ask(int sub, const char* arg);      // one request at a time
    void Queue(int sub, const char* arg);
    void Create(); void Join(const char* code); void Leave(); void Set(const char* keyEqInt); void Team(int member,int team); void Kick(int member); void Start(); void Cancel();

    bool PrivateMatch();                     // pm=1 in match (op 0xF8 sub 9)
    int  PvRule(int i); int PvParts(int amount,int slot,bool own); bool PvInvuln(); bool PvDownedOff(); int PvRespSecs(); bool PvRadarOff();
    void SoloKeep(uint64_t now);             // `pv_solo_keep`

    // native seams called from the engine hooks (no raw VA)
    void NotePrivateRules(bool on,const int r[core::kRuleN],const char* mid);

} // namespace net::ui::privlobby
