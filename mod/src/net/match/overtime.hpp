#pragma once

#include "overtime-core.hpp"

#include <cstdint>

// Native `overtime.c`: hold the match clock at kOtFloor while a team is out of
// lives until elimination. t2r-no-overtime (host), t2r-ot-fixed-cap (60 s),
// t2r-dev-match-minutes (N), t2r-test-keep-empty-team.
namespace net::match::overtime {

    void Reset(); void Tick(uint64_t now);
    bool Active(); int Left(); bool Hud();   // g_ot_hud / g_ot_left
    int  State();

} // namespace net::match::overtime
