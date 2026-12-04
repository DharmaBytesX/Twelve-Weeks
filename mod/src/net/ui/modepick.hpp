#pragma once

#include "modepick-core.hpp"

#include <cstdint>

// Native `modepick.c`: FIND MATCH -> SUPPLY RAID / INTERROGATION / QUICK MATCH /
// PRIVATE MATCH. op 0xBC/0xBD. `t2r-no-modepick`, `t2r-no-private`,
// `t2r-test-autofind`. `PrivateLobbyOpenFn` native `privlobby` seam.
namespace net::ui::modepick {

    using PrivateOpenFn = void (*)(const char* why);
    void SetPrivateOpenFn(PrivateOpenFn fn);
    void SetPrivateOffFn(bool (*fn)());
    void SetPartyMemberFn(bool (*fn)());
    void SetPartyReadyPressFn(void (*fn)());
    void SetSteamConnectedFn(bool (*fn)());

    void Reset();
    void Tick(uint64_t now);
    void OnReply(const char* text);

    bool Open(); int Sel(); int Mode(); bool Forced(); bool AnyOk();
    int  Q(int k); bool Have(); int Queued(); int Mm();

    void Pick(int k); void Close(const char* why, bool refocus);

} // namespace net::ui::modepick
