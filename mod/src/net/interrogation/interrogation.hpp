#pragma once

#include <cstdint>

// Native owner of tools/ext/interrogation.c: the 2013 Interrogation mode on
// daemon op 0xDC / 0xDD plus the peer wire NEVT_INTERROGATE (0x60). The server
// decides whether a match is Interrogation and keeps the counters; this owner
// acts and reports: it asks the daemon once a match goes live, books
// interrogations at their kill frame, reports kills/deaths, drives the
// lockbox-unlock hold and progress, hands out the 2013 part awards (+50 deny /
// +30 unlock interrupted / +250 per stage), and posts the 2013 banners and feed
// lines. It is a sole owner only while t2r-ext.dll is absent and
// t2r-no-interrogation.txt is absent.
//
// Pure rules (wire, reply, awards, tie-break, lockbox data) live in
// interrogation-core.hpp / lockbox-data.hpp; this owner supplies the daemon
// worker thread, the clock, the sidecar opt-out, the notifications and the
// peer wire. Honest gaps, all documented at the call sites:
//   - the lockbox props / safe-dial pose / collision blocks have no native
//     spawn or animate seam, so no physical lockbox is spawned (markers alone
//     mark the spot when the positions are known);
//   - the hold-to-continue "Interrogating" prompt / world prompt has no native
//     widget seam, so it is not drawn;
//   - lobby lives / clock writes (+0x2b84/+0x2b8c/+0x2b94) have no native
//     write seam, so the tie-break clock-end and the lives top-up stay inert;
//   - winmm's match-end call (exe 0x180062B00) has no native seam, so the
//     match-end on a lockbox win is not triggered;
//   - the lockbox stage / spin PCM blobs are absent, so the stage stingers and
//     the dial spin sound are inert;
//   - mname/kill_at are not visible here: pair detection uses
//     net::anim::paired::Get() + gameplay::melee2013::ByMove() mapping to
//     kInterrogate/kIntShiv.
//
// Tick() runs once per frame from boot::FrameTick in tick::Session(), before
// net::requeue::Tick(). Reset() runs from net::replication::ResetRuntime().

namespace net::interrogation {

    // True while Interrogation mode is active: not opted out, a daemon reply
    // came back, the server said on=1, and we are in a running match.
    bool Active();

    // Tick: poll the daemon with the live unlock percent, drain and apply
    // replies, book running interrogations at their kill frame, drive the
    // lockbox hold and the 2013 banners / feed lines. No-op while the ext is
    // loaded or opted out.
    void Tick(uint64_t now);

    // NEVT_INTERROGATE receive path: [u8 victim][u8 state][u8 killer/team].
    // Handles dial ticks (safe sfx), unlock-interrupted (+30) and
    // interrogation-stopped (+50 deny) news from peers.
    void OnEvent(uint8_t senderSlot, const uint8_t* data, uint8_t size);

    // Read-only snapshot for the HUD owner (interrogation_hud). Live = int_live.
    struct Snapshot {
        // ReplyState mirrors core::ReplyState; filled in full.
        // (callers include interrogation-core.hpp)
        // -- fields inlined to avoid a forced include here; HUD includes core.
        int   on = 0, map = -1, team = 0, need = 0, kpi = 0, win = -1, ended = 0, sp = 0;
        int   p[2] = {0, 0}, rev[2] = {0, 0}, box[2] = {0, 0}, st[2] = {0, 0}, h[2] = {0, 0};
        float hold = 0.0f;
        bool  ok = false;
        // ext int_total_s
        float totalSecs = 4.6f;
        // ext g_int_target (-1 none), g_int_hold_frames, g_lb_hold_frames, g_lb_holding
        int      target = -1;
        uint64_t intHoldFrames = 0;
        uint64_t lbHoldFrames = 0;
        int      lbHolding = 0;
        // ext g_int_ended_sent
        bool     endedSent = false;
        // int_live()
        bool     live = false;
    };
    bool ReadSnapshot(Snapshot& out);

    // ext int_lockbox(team, pos): a team's lockbox position for this match.
    bool LockboxPos(int team, float out[3]);
    // ext int_lockbox_yaw(team, yaw): the crate lid side, false when unset.
    bool LockboxYaw(int team, float& yaw);

    // ext int_lockbox_phase. No match decided / no intel full -> 0.
    int  LockboxPhase();
    // ext int_phase_info. 1 attacker, 2 defender. `target`/`home` when known.
    int  PhaseInfo(int team, float target[3], float home[3]);
    // ext int_near_lockbox (horizontal r; enemy-located safe keeps 30 m).
    bool NearLockbox(const float p[3], float r, int team);
    // ext int_spawn_zone_active + `t2r-int-zones-off.txt`.
    bool SpawnZoneActive();
    // ext int_spawn_zone_bad. `p` spawner; `team`.
    bool SpawnZoneBad(const float p[3], int team);
    void NoteSpawnZoneRelax(bool relax);
    // ext int_defense_bonus: actor downed/executed enemy while own team defends
    // and actor within 15 m of own lockbox. `actorPos` may be null (unknown).
    bool DefenseBonus(int actorSlot, int victimSlot, const float actorPos[3]);

    // ext int_total_s / gx kill_s.
    float TotalSecs();
    void  SetTotalSecs(float secs);

    // ext winmm match-end on a lockbox win. `winningTeam`. Native `DC::Call`
    // seam `match-end` + `net::clan::NoteAward("Interrogation",1)`.
    void ApplyMatchEnd(int winningTeam);

    // Lockbox prop seam (no spawn in tree): `SpawnLockbox` records pos/yaw.
    void SpawnLockbox(int team, const float pos[3], float yaw);
    void OpenLockbox(int team);          // ext int_safe_evt / open + sfx
    bool LockboxOpened(int team);

    // `g_lb_obj` / `g_lb_safe` native prop seams (no spawn in tree).
    void SetLockboxObject(int team, uint64_t obj);
    uint64_t LockboxObject(int team);
    void SetLockboxSafe(int team, bool safe);
    bool LockboxSafe(int team);

    // Native `g_in_spawn`-style input-lock seam (ext force-crouch / input-lock).
    void SetInputLocked(bool locked);
    bool InputLocked();

    // Session / level reset: drop the reply latch, the event queue, the run
    // latch and the hold progress.
    void Reset();

} // namespace net::interrogation
