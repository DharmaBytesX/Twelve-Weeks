#pragma once

#include <cstdint>

#include "dedicated-core.hpp"

// Native owner of tools/ext/dedicated.c: the client side of dedicated match servers.
//
// A dedicated match (dedns) is a region matchd that is NOT a player: every slot is a
// player, every client is a normal client, and matchd plays winmm's host towards each
// client. It is detected by the 0x04 record's relay ip:port matching one of the region
// endpoints the daemon listed through op 0xC5. The latch runs once per session:
//   - slot 0: the game turns a 0x04 record slot 0 into HostGameRelay; the latch then calls
//     JoinGameRelay(slot 0) so we register with matchd as slot 0 and join like a client;
//   - carrier States: a lone player has no other player's State to carry matchd's events.
//     matchd sends a marker body (0, -10000, 0) or repeats another player's sequence with
//     a fresh event block. CarrierSkip drops the body before the puppet/row/team path but
//     the event block is still read by net::session::HandleState;
//   - spawn reports (MSG_SRVSPN 0xA1) and region pings (0xC4/0xC5).
//
// Honest residual: the native tree has no world spawner enumeration (the ext read the
// interrogation spawn-picker tables), so the spawn report op 1 / op 2 is not sent. Its
// wire is ported and tested in dedicated-core.hpp; SetSpawnerTable() is the seam a future
// native producer can fill. Region pings and the capability report are live.
//
// Yields completely while t2r-ext.dll is loaded. t2r-no-dedicated.txt next to the exe
// still reports the region preference but advertises canPlay=0 and opens no dedicated
// match. t2r-dedicated.txt `pref=0..3` overrides the REGION PREFERENCE row (0 ANY,
// 1 NORTH AMERICA, 2 EUROPE, 3 ASIA-PACIFIC).

namespace net::match::dedicated {

    // The matchd carrier gate used by net::session::HandleState. true = drop the State
    // body before PushState/OnState; the caller still reads its event block.
    bool CarrierSkip(uint8_t slot, float x, float y, float z, uint32_t seq);

    // The state path accepted this slot's body/sequence (call after PushState).
    void NoteAccepted(uint8_t slot, uint32_t seq);

    // This session is a dedicated match (netdirect's voice-only path).
    bool IsDedicated();

    // Once a frame. Latch the session, reset on teardown, drive the menu region report.
    void Tick();

    // Session reset (net::replication::ResetRuntime / net::match::Reset).
    void Reset();

    // Optional native spawner table seam. `rows[0..n)` are spawners 1..n of `map`.
    // Currently no producer exists (documented residual); the report stays off while empty.
    void SetSpawnerTable(const core::SpawnRow* rows, int n, int map);

} // namespace net::match::dedicated
