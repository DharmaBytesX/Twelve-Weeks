#pragma once

#include <cstddef>
#include "net-player.hpp"
#include "net-matchmaker-protocol.hpp"
#include "net-timer.hpp"
#include "gameplay/perks/perk.hpp"
#include "gameplay/loadout/weapons.hpp"

namespace net::match {

    inline constexpr int kStartLives = 20;
    inline constexpr float kMatchSeconds = 15.0f * 60.0f;   // 15:00
    inline constexpr float kForceKillDamage = 250.0f;

    struct MatchInfo {
        char          relayIp[16];          // relay IPv4, dotted, nul-terminated
        uint16_t      relayPort;
        uint32_t      sessionId;
        uint8_t       map;                  // server-selected map id for this match
        uint8_t       yourSlot;             // 0 = host
        uint8_t       playerCount;          // entries valid in roster[]
        uint8_t       yourSpawn;            // your assigned spawn point (1-indexed; 0 = none)
        uint8_t       yourTeam;             // your matchmaker-assigned team (0 = SERAPHITES, 1 = WLF)
        MMRosterEntry roster[MM_MAX_SLOTS]; // slot + name + loadout + team for each player
    };

    enum class Source : uint8_t { None, DirectIp, Matchmade };

    //     Idle               game's official main menu
    //     FrontEndLoading    MP menu LEVEL streaming in
    //     FrontEnd           MP front-end live in-level
    //     LoadingPlaceSpawn  map task loading; its exit places us on our spawn
    //     LoadingAssets      MP asset levels streaming
    //     LoadingWaitStart   at the server's load barrier
    //     Live               match live; HUD by replication

    enum class Phase : uint8_t {
        Idle, FrontEndLoading, FrontEnd,
        LoadingPlaceSpawn, LoadingAssets, LoadingWaitStart,
        Live, End
    };

    enum class EndSeq : uint8_t { Idle, Scoreboard };
    enum class ResetReason : uint8_t { LeaveToMenu, SessionLost, Dissolved, AbortToMenu };

    struct PlayerStats { int kills = 0; int deaths = 0; int parts = 0; };

    struct SlotMatchState {
        bool  dead = false;
        float respawnGrace = 0.0f;
        float grantCooldown = 0.0f;
    };

    struct LocalPlayerState {
        // ---- respawn countdown (NetTimer-driven; see net-timer.hpp) --------
        NetTimer respawnTimer;                // 10s countdown
        int      respawnLastSec = -1;         // last whole-second a tick beep played on
        bool     wasDead = false;             // previous-frame Death state (edge detector)
        bool     respawnPending = false;
        float    respawnPendingSec = 0.0f;    // seconds since ask (re-ask at kGrantTimeoutSec)

        float    healProgress = 0.0f; // last frame's player-get-heal-progress
        float    healPeak = 0.0f; // highest progress seen during this heal

        // ---- kill attribution (victim side) --------------------------------
        int      firstLethalSlot = -1;
        uint64_t firstLethalWeapon = 0;
        bool     firstLethalHead = false;
        int      lastDamagerSlot = -1;
        uint64_t lastDamageWeapon = 0;
        bool     lastDamageHead = false;
        float    lastDamageAt = -1000.0f;     // seconds, same clock as Match::NowSec()

        int      killerSlot = -1;

        // out of lives spectate
        bool     elimSpec = false;
        float    elimSpecTime = 0.0f;
        int      specTargetSlot = -1;
        float    specOrphan = 0.0f;
        bool     specStuckLogged = false;
    };

    class Match {
    public:
        MatchInfo info{};
        Source    source = Source::None;

        bool started = false;             // MM_START received (everyone loaded)
        bool aborted = false;             // MM_ABORT received (match torn down)
        int  lobbyPhase = -1;             // server lobby phase: -1 none, 0 found, 1 map, 2 countdown
        int  lobbyCountdown = 0;          // server countdown seconds during phase 2

        // ---- relay-handoff latch ----------------------------------------------
        bool relayStarted = false;

        // ---- v1.08 object layout -------------------------------------------------
        // t2r-ext.dll reads this object's fields at their offsets in the original 4-slot client
        // (phase +0x2B80, matchTimer +0x2B8C, stats +0x2B98, local +0x2BF8, perkIds +0x2C70 ...;
        // tools/winmm_abi/ext_uses.json "match_ctx_offsets", static_asserts below the class).
        // With more slots, the per-slot arrays that grow live outside the object (static members:
        // the same `M.players[i]` syntax at every use) and the object keeps their v1.08 room, so
        // every other field stays where the ext reads it. Same storage plan as the byte-patched
        // 8-slot build (re/winmm-8slots.md): the stats rows grow in place over slotState (8 rows =
        // the 96 bytes of 4 stats + 4 slotState rows), slotState and (more than 8 slots) the stats
        // rows move out; the ext finds the moved tables through the .t2r8 descriptor (t2r-abi.cpp).
#if T2R_NET_SLOTS == 4
        NetPlayer players[kMaxNetPlayers];
#else
        static NetPlayer players[kMaxNetPlayers];
        alignas(NetPlayer) uint8_t abiPlayersRoom_[4 * 0xA70] = {}; // v1.08: NetPlayer players[4] (same start: +0x1C0)
#endif

        Phase phase = Phase::Idle;
        int teamLives[2] = { kStartLives, kStartLives };
        NetTimer matchTimer;
#if T2R_NET_SLOTS == 4
        PlayerStats stats[kMaxNetPlayers];
        SlotMatchState slotState[kMaxNetPlayers];
#elif T2R_NET_SLOTS <= 8
        PlayerStats stats[kMaxNetPlayers];                   // in place: v1.08 stats[4] + slotState[4] = 8 rows
#if T2R_NET_SLOTS < 8
        uint8_t abiStatsRoom_[(8 - kMaxNetPlayers) * 12] = {};
#endif
        static SlotMatchState slotState[kMaxNetPlayers];
#else
        static PlayerStats stats[kMaxNetPlayers];
        static SlotMatchState slotState[kMaxNetPlayers];
        uint8_t abiStatsRoom_[8 * 12] = {};                       // v1.08: stats[4] + slotState[4]
#endif
        LocalPlayerState local;

        int loadoutPrim = gameplay::weapons::kEmpty;
        int loadoutSec = 0;
        int loadoutPurch = gameplay::weapons::kEmpty; // purchasable starts unslotted

        // stats[].parts is the scoreboard total. Spendable balance is that minus partsSpent
        int  partsSpent = 0;
        bool purchasableOwned = false;
        int  purchasableAmmo = 0; // carried through death, so you dont get given ammo on spawn

        gameplay::PerkIds perkIds = gameplay::PerkId::NONE;
        gameplay::PerkId  perkSlots[gameplay::kMaxEquippedPerks] = {};

        float nowSec = 0.0f;

        // ---- result section -----------------------------------------------------
        // Final match state, latched by gui2::BeginMatchOver() so the scoreboard shows the
        // values at the instant the match ended - ticks/events keep arriving during the
        // 10s hold, and the clock is stopped there too. finalWinner is the absolute
        // winning team latched at match-over (0/1, 2=draw, -1=unknown).
        int      finalBlueLives = 0;
        int      finalRedLives  = 0;
        float    finalSeconds   = 0.0f;
        int      finalWinner    = -1;
        EndSeq   endSeq            = EndSeq::Idle;
        uint64_t scoreboardShownMs = 0;
        bool     matchArmed = false;
        uint64_t matchLiveMs = 0;

        bool IsMatchmade() const { return source == Source::Matchmade; }
        Phase GetPhase() const   { return phase; }
        void  SetPhase(Phase p)  { phase = p; }
        bool  InLiveMatch() const { return phase == Phase::Live; }

        int TeamOf(int slot);
        int MyTeam() const;
        int  LivesForTeam(int absTeam) const;
        void DecrementLivesForTeam(int absTeam);  // the ONLY way a life is ever spent
        void SetLivesAbsolute(int t0, int t1);
        int  BlueLives() const;                   // viewer relative (blue = OUR side)
        int  RedLives() const;

        // ---- clock (thin wrappers over matchTimer; start/teardown stay in gui2) -
        void         TickMatch(float dt)                   { matchTimer.Tick(dt); }
        bool         MatchRunning() const                  { return matchTimer.Running(); }
        bool         MatchExpired() const                  { return matchTimer.Expired(); }
        NetTimerSync MatchSnapshot() const                 { return matchTimer.Snapshot(); }
        void         ApplyMatchSync(const NetTimerSync& s) { matchTimer.ApplySync(s); }

        float NowSec() const { return nowSec; }
        int MapIndex() const;
        void ClearMatchmade();
        int SpawnCount() const;
        void TickRelayHandoff();
        void Reset(ResetReason reason);        // through a hook slot (match.cpp)
        void ResetImpl(ResetReason reason);
        void FinishDeferredHookRemoval();
        void EnsurePlayersInit();

    private:
        bool playersInit = false;
        friend struct MatchAbi;
    };

    // The v1.08 offsets the ext depends on. They hold for clang-cl (the MSVC x64 layout the
    // original client was built with) at every slot count; the byte-patched binary has the same
    // values (tools/features/slots8_players.py, slots8_misc.py, re/winmm-8slots.md).
    struct MatchAbi {
#if defined(__clang__)
#pragma clang diagnostic push
#pragma clang diagnostic ignored "-Winvalid-offsetof"
#endif
        static_assert(sizeof(NetPlayer) == 0xA70, "NetPlayer record: 0xA70 bytes (v1.08)");
        static_assert(offsetof(Match, lobbyPhase) == 0x1B4, "Match::lobbyPhase (v1.08 +0x1B4)");
        static_assert(offsetof(Match, lobbyCountdown) == 0x1B8, "Match::lobbyCountdown (v1.08 +0x1B8)");
#if T2R_NET_SLOTS == 4
        static_assert(offsetof(Match, players) == 0x1C0, "Match::players (v1.08 +0x1C0)");
#else
        static_assert(offsetof(Match, abiPlayersRoom_) == 0x1C0, "Match: v1.08 players[4] room at +0x1C0");
#endif
        static_assert(offsetof(Match, phase) == 0x2B80, "Match::phase (v1.08 +0x2B80)");
        static_assert(offsetof(Match, teamLives) == 0x2B84, "Match::teamLives (v1.08 +0x2B84)");
        static_assert(offsetof(Match, matchTimer) == 0x2B8C, "Match::matchTimer (v1.08 +0x2B8C)");
#if T2R_NET_SLOTS <= 8
        static_assert(offsetof(Match, stats) == 0x2B98, "Match::stats (v1.08 +0x2B98)");
#endif
        static_assert(offsetof(Match, local) == 0x2BF8, "Match::local (v1.08 +0x2BF8)");
        static_assert(offsetof(Match, perkIds) == 0x2C70, "Match::perkIds (v1.08 +0x2C70)");
        static_assert(offsetof(Match, playersInit) == 0x2CC0, "Match::playersInit (v1.08 +0x2CC0)");
        // t2r-ext dedicated.c reads the relay handoff at g_theMatch + these offsets (v1.08 0x180135388 + 0x10 / 0x14 / 0x19)
        static_assert(offsetof(Match, info) == 0, "Match::info (v1.08 +0)");
        static_assert(offsetof(MatchInfo, relayPort) == 0x10 && offsetof(MatchInfo, sessionId) == 0x14 && offsetof(MatchInfo, yourSlot) == 0x19,
                      "MatchInfo relay port / session id / slot (v1.08 +0x10 / +0x14 / +0x19)");
        static_assert(sizeof(Match) == 0x2CC8, "Match: 0x2CC8 bytes (v1.08: the next .data object is at 0x180138050 = 0x180135388 + 0x2CC8)");
#if defined(__clang__)
#pragma clang diagnostic pop
#endif
    };

    Match& Get();

}
