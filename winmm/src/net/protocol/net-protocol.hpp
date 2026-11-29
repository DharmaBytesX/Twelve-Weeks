#pragma once

#include <cstdint>
#include <cstddef>
#include <cstring>

#ifndef NET_PROTOCOL_HAS_STRINGID
using NetSid64 = uint64_t;
#endif

// Net slot count: THE one constant for the player count (4v4 = 8). Build with -DT2R_NET_SLOTS=<n> for another
// count (4 = the original client, 9 = the 4v4 + 1 test build). Everything sized per player follows it: the peer
// table, the net player records, the anim replay slots, the per-slot match state, the roster on the wire.
#ifndef T2R_NET_SLOTS
#define T2R_NET_SLOTS 8
#endif
static_assert(T2R_NET_SLOTS >= 4 && T2R_NET_SLOTS <= 9,
              "T2R_NET_SLOTS: 4..9 (the spectator candidate list holds kMaxNetPlayers - 1 <= 8 entries)");

constexpr uint32_t kNetMagic = 0x4F523254;   // 'T2RO'
// Peer wire protocol: 41 = the original 4-slot client, 42 = 8 slots, 42 + (n - 8) for other counts, so builds
// with different slot counts never parse each other's roster (the same numbers as the byte-patched build).
// T2R_NET_STATE2 (packed State, net-state2.hpp) adds 10: 52 for 8 slots.
// T2R_NET_PACK (requires T2R_NET_STATE2) adds 20 instead: the AnimCmd list rides inside the State packet as an
// anim-codec2.hpp section (keyframes + deltas), no msg 7 is sent, the State is the net-state3.hpp bitstream and the
// host / hub may send Bundles (msg 8): 72 for 8 slots (62 was the State2 form of it, never shipped).
#ifndef T2R_NET_STATE2
#define T2R_NET_STATE2 0
#endif
#ifndef T2R_NET_PACK
#define T2R_NET_PACK 0
#endif
#ifndef T2R_ANIM2_SCALE
#define T2R_ANIM2_SCALE 0
#endif
#if T2R_NET_PACK && !T2R_NET_STATE2
#error "T2R_NET_PACK needs T2R_NET_STATE2"
#endif
constexpr uint16_t kProtocolVersion = (T2R_NET_SLOTS == 4 ? 41 : 42 + (T2R_NET_SLOTS - 8)) + (T2R_NET_PACK ? 30 : T2R_NET_STATE2 ? 10 : 0) + (T2R_NET_PACK && T2R_ANIM2_SCALE ? 1 : 0);
constexpr uint16_t kNetDefaultPort = 7777;
constexpr int      kMaxAnimCmdDwords = 1280;
constexpr int      kMaxNetPlayers = T2R_NET_SLOTS;
constexpr int      kNetNameLen = 24;           // player display name
constexpr int      kNetLookLen = 40;           // look/model string ("marlene-player")
constexpr uint8_t  kInvalidSlot = 0xFF;
constexpr uint8_t  kBroadcastSlot = 0xFF;         // event target: everyone
constexpr float    kNetTimeoutSeconds = 5.0f;         // silence -> peer dropped
constexpr float    kHelloResendSeconds = 0.5f;         // client join retry
constexpr float    kJoinGiveUpSeconds = 10.0f;
constexpr float    kEventResendSeconds = 0.1f;         // reliable event retry
constexpr float    kEventExpireSeconds = 5.0f;         // give up resending after
constexpr int      kMaxPerks = 16;

enum class NetPacketType : uint8_t {
    Hello = 1,   // client -> host : "let me in" (HelloPayload)
    Welcome = 2,   // host -> client : "you are slot N" (RosterPayload, yourSlot set)
    Reject = 3,   // host -> client : version mismatch / server full (RejectPayload)
    Roster = 4,   // host -> all    : membership changed (RosterPayload)
    State = 5,   // both ways      : PlayerNetState (+ embedded reliable events)
    Goodbye = 6,   // either way     : clean disconnect
    AnimCmd = 7,   // both ways      : AnimCmdPayload -- the sender's captured AnimCmdList
    Bundle = 8,    // host -> client : protocol 62 only. Several State bodies in one datagram, each entry
                   //                  [u8 slot][u32 seq][u8 len, or u8 0x80 | len & 0x7F + u8 len >> 7][body]
                   //                  to the payload's end; header sequence = entry count (diagnostics only)
};

enum class NetRejectReason : uint8_t {
    VersionMismatch = 1,
    ServerFull = 2,
};

#pragma pack(push, 1)

struct NetPacketHeader {
    uint32_t magic;        // kNetMagic
    uint16_t version;      // kProtocolVersion
    uint8_t  type;         // NetPacketType
    uint8_t  senderSlot;
    uint32_t sequence;
};
static_assert(sizeof(NetPacketHeader) == 12, "header layout");

struct HelloPayload {
    char name[kNetNameLen];
    char look[kNetLookLen];
};
static_assert(sizeof(HelloPayload) == 64, "HelloPayload layout");

constexpr uint8_t kTeamUnknown = 0xFF;

struct RosterEntry {
    uint8_t slot;
    uint8_t active;                 // 1 = occupied
    uint8_t team;                   // matchmaker team (0=Seraphites, 1=WLF; kTeamUnknown=unresolved).
    // Host-authoritative: the host stamps it from its complete match
    // roster, so no client depends on its own private matchmaker copy.
    char    name[kNetNameLen];
    char    look[kNetLookLen];
};
static_assert(sizeof(RosterEntry) == 67, "RosterEntry layout");

struct RosterPayload {
    uint8_t     yourSlot;           // only meaningful in Welcome; kInvalidSlot otherwise
    uint8_t     count;              // entries used
    RosterEntry players[kMaxNetPlayers];
};
static_assert(sizeof(RosterPayload) == 2 + 67 * kMaxNetPlayers, "RosterPayload layout (grows with kMaxNetPlayers: 270 for 4, 538 for 8)");

struct RejectPayload {
    uint8_t  reason;                // NetRejectReason
    uint16_t hostVersion;
};
static_assert(sizeof(RejectPayload) == 3, "RejectPayload layout");

struct PlayerNetState {
    float posX, posY, posZ;
    float rotX, rotY, rotZ, rotW;
    uint8_t isAiming;
    uint8_t isCrouched;
    uint8_t isProne;
    uint8_t isSprinting;
    uint8_t isJumping;
    uint8_t isFiring;
    uint8_t isReloading;
    uint8_t inMelee;
    uint8_t inDebugFly;
    uint8_t inBackpack;
    uint8_t isMnk;
    // Weapon-IK feather fade, 0..255 == 0..1. The engine's gate for two-handed weapon
    // grip IK: 0 while the weapon is stowed, ramps across draw/holster, 1 with it out.
    // Read off the local player's own arm controller (engine::GetWeaponIkFade) and
    // replayed onto the puppet as the weapon-ik-feather MASTER weight -- the puppet
    // cannot derive it itself (our replay replaces its anim-state layer walk wholesale,
    // so ND's own NPC emitter never runs and the IK is never applied).
    uint8_t weaponIk;
    uint8_t aimSideLeft;
    NetSid64 weaponId;
    NetSid64 meleeAction;
    uint32_t shotCount;
    float    health;
    float camPosX, camPosY, camPosZ;
    float camRotX, camRotY, camRotZ, camRotW;
    float    animSpine[20];
    uint16_t eventBytes;
    uint8_t  eventBuf[1024];
};
static_assert(offsetof(PlayerNetState, eventBuf) == 175, "PlayerNetState fixed-part layout");
static_assert(sizeof(PlayerNetState) == 1199, "PlayerNetState layout");

inline size_t NetStateWireSize(uint16_t eventBytes)
{
    return offsetof(PlayerNetState, eventBuf) + eventBytes;
}


constexpr int kMaxAnimCmdBytes = 4068;
struct AnimCmdPayload {
    uint32_t skelId; // sender's ArtItemSkeleton id (*(u32*)(skel+52))
    uint32_t sendMs;
    uint8_t  dictEpoch;
    uint16_t bits;
    uint8_t  data[kMaxAnimCmdBytes];
};
static_assert(offsetof(AnimCmdPayload, data) == 11, "AnimCmdPayload fixed-part layout");
static_assert(sizeof(AnimCmdPayload) == 4079, "AnimCmdPayload layout");

inline size_t NetAnimCmdWireSize(uint16_t bits)
{
    return offsetof(AnimCmdPayload, data) + ((static_cast<size_t>(bits) + 7u) / 8u);
}

constexpr size_t kMaxPacketSize = sizeof(NetPacketHeader) + sizeof(PlayerNetState);

constexpr size_t kPathMtuPayload = 1472;

enum NetEventType : uint8_t {
    NEVT_OPEN_DOOR,          // DoorOpenEvent
    NEVT_CHAT,               // string
    NEVT_THROWPROJECTILE,    // ProjectileThrowEvent
    NEVT_TAKE_DAMAGE,        // PlayerDamageEvent
    NEVT_PLAYER_DEATH,       // PlayerDeathEvent
    NEVT_PLAYER_MELEE_ATTACK,// melee action sid
    NEVT_MATCH_TIMER_SYNC,   // MatchStateSync
    NEVT_FIRE_SHOT,          // FireShotEvent
    NEVT_MATCH_OVER,         // MatchOverEvent
    NEVT_MARK_PLAYER,        // AimMarkEvent
    NEVT_VOX_LINE,           // VoxLineEvent
    NEVT_RESPAWN_REQUEST,
    NEVT_RESPAWN_GRANT,
    NEVT_PING,
    NEVT_SUSPICIOUS_PROCESS,
    NEVT_DEBUGGING,
    NEVT_PLAYER_EXECUTION,   // ExecutionEvent -- the move is starting, play your half
    NEVT_EXECUTION_REQUEST,  // ExecutionRequestEvent -- may I execute you?
    NEVT_EXECUTION_REPLY,    // ExecutionReplyEvent   -- yes / no
};

struct ExecutionEvent {
    uint8_t  victimSlot;
    NetSid64 moveSID;
};
static_assert(sizeof(ExecutionEvent) == 9, "ExecutionEvent layout");

// A finisher is agreed BEFORE either machine commits to it. The attacker asks, the victim
// answers, and only an accepted request releases a puppet or starts a move. Without this both
// players could commit simultaneously and each end up holding a corpse for someone still alive
// -- reconcilable only after the fact, and only if both messages arrived.
struct ExecutionRequestEvent {
    uint8_t victimSlot;
};
static_assert(sizeof(ExecutionRequestEvent) == 1, "ExecutionRequestEvent layout");

struct ExecutionReplyEvent {
    uint8_t attackerSlot;
    uint8_t accepted;   // 0 = refused
};
static_assert(sizeof(ExecutionReplyEvent) == 2, "ExecutionReplyEvent layout");

struct AimMarkEvent {
    uint8_t markedSlot;
};
static_assert(sizeof(AimMarkEvent) == 1, "AimMarkEvent layout");

struct VoxLineEvent {
    uint8_t  speakerSlot;
    NetSid64 lineSID;
};
static_assert(sizeof(VoxLineEvent) == 9, "VoxLineEvent layout");

struct ProjectileThrowEvent {
    float    fromPos[3];
    float    toPos[3];
    float    vel[3];
    NetSid64 throwableSID;
};
static_assert(sizeof(ProjectileThrowEvent) == 44, "ProjectileThrowEvent layout");


struct MatchStateSync {
    uint8_t  timerRunning;
    float    timerRemaining;
    float    timerDuration;
    uint8_t  teamLives[2];
};
static_assert(sizeof(MatchStateSync) == 11, "MatchStateSync layout");

struct RespawnGrantEvent {
    NetSid64 spawnerSid; // which to1-spawn-point-N the host chose
    uint8_t  slot;
    uint8_t  team;
};
static_assert(sizeof(RespawnGrantEvent) == 10, "RespawnGrantEvent layout");

struct PlayerDamageEvent {
    NetSid64 weaponSID;
    NetSid64 weaponAmmoSID;
    float    damage;
    uint8_t  lethalClaim;
    uint8_t  headshot;
};
static_assert(sizeof(PlayerDamageEvent) == 22, "PlayerDamageEvent layout");

struct PlayerDeathEvent {
    NetSid64 weaponSID;
    uint8_t  headshotKill;
    uint8_t  victimSlot;
    uint8_t  killerSlot;
};
static_assert(sizeof(PlayerDeathEvent) == 11, "PlayerDeathEvent layout");

struct DoorOpenEvent {
    NetSid64 doorSid;
    NetSid64 stateSid;
};
static_assert(sizeof(DoorOpenEvent) == 16, "DoorOpenEvent layout");

struct FireShotEvent {
    float ori[4];
    float org[4];
    float launchVel[3];
};
static_assert(sizeof(FireShotEvent) == 44, "FireShotEvent layout");

struct MatchOverEvent {
    int8_t winner;
};
static_assert(sizeof(MatchOverEvent) == 1, "MatchOverEvent layout");

struct PingEvent {
    uint32_t sendMs;
    uint16_t hostPingMs;
    uint8_t  reply;
};
static_assert(sizeof(PingEvent) == 7, "PingEvent layout");

struct DebuggingEvent {
    uint16_t flags;
};
static_assert(sizeof(DebuggingEvent) == 2, "DebuggingEvent layout");

constexpr int kNetProcessNameLen = 64;

struct SuspiciousProcessEvent {
    uint32_t pid;
    char     processName[kNetProcessNameLen];
};
static_assert(sizeof(SuspiciousProcessEvent) == 68, "SuspiciousProcessEvent layout");

#pragma pack(pop)
