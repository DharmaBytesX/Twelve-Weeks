#pragma once

#include <cstdint>
#include <cstddef>
#include <cstring>

#ifndef NET_PROTOCOL_HAS_STRINGID
using NetSid64 = uint64_t;
#endif

constexpr uint32_t kNetMagic = 0x4F523254;   // 'T2RO'
// was tools/features/slots8.py (8-player / 4v4 support). The shipped base binary was compiled
// with kMaxNetPlayers = 4, so slots8.py relocated the 4-entry tables and unrolled loops to 8.
// The source is already driven entirely by kMaxNetPlayers, so the port is just the constants:
// 8 net slots and the roster/protocol bump (0x29 -> 0x2A) that keeps a 4-slot build from
// parsing an 8-slot roster. Rebuild with -DTO1_SLOTS4=1 for a 4-player client.
#ifdef TO1_SLOTS4
constexpr int      kMaxNetPlayers = 4;
constexpr uint16_t kProtocolVersion = 41;
#else
constexpr int      kMaxNetPlayers = 8;
constexpr uint16_t kProtocolVersion = 42;
#endif
constexpr uint16_t kNetDefaultPort = 7777;
constexpr int      kMaxAnimCmdDwords = 1280;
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
static_assert(sizeof(RosterPayload) == 270, "RosterPayload layout (grows with kMaxNetPlayers)");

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

    // Ported from tools/ext/glass.c (MSG_GLASS): a broken window piece. Pinned to the ext's
    // own byte 0x7A so the two transports interoperate during the cutover.
    //   [u8 1][u64 pane id][u32 piece][u8 nargs][nargs x 16B event arg slots]   one break
    //   [u8 2][u8 n][n x ([u64 pane id][u32 piece])]                           panes broken here
    NEVT_GLASS = 0x7A,

    // Ported from tools/ext/scopeglint.c (MSG_GLINT): [u8 on] -- that player is scoped in /
    // out. Pinned to the ext's own byte 0x91 so the two transports interoperate during the
    // cutover.
    NEVT_SCOPE_GLINT = 0x91,

    // Ported from tools/ext/backpack.c (MSG_BACKPACK): the TAB backpack (crafting / shop) as
    // other players see it. One byte carries three shapes, dispatched on data[0] (see
    // net/match/backpack.cpp):
    //   [u8 1][u8 phase][u8 bagoff][u8 seq][u32 ms][u16 enter][u16 leave][u8 stance]  owner
    //     phase (a 12-byte legacy sender decodes as stand)
    //   [u8 0x54][u8 row][u16 first][u8 n][u8 0][n x {u8 has, i16 x,y,z}]  spinec track chunk
    //   [u8 0x55][u8 row][u16 first][u8 n][u8 0][n x {u8 has, i16 x,y,z,w}] root track chunk
    //     row = stance * 3 + clip (1..12), stride 7 / 15; row 0 is unused.
    // Pinned to the ext's own byte 0x5B so the two transports interoperate during the cutover.
    NEVT_BACKPACK = 0x5B,

    // ---- reserved ext opcodes (melee + downed + gift) ------------------------------------
    // These are the ext's own peer-message bytes, pinned here at their EXACT values so the
    // two transports interoperate during the cutover (never renumber the low 0..18 events
    // above). This registry is the single source of truth; each feature module owns its
    // payload layout and dispatches its bytes from a native bridge that no-ops while
    // t2r-ext.dll is loaded (see FEATURES.md / PHASE1.md).
    NEVT_DOWNED      = 0x43,   // ext MSG_DOWNED: [u8 state][u8 downer][u8 knockDir+1][u8 mix][u8 bleed+0.5][u8 epoch] (net/match/downed-state.hpp)
    NEVT_REVIVE      = 0x44,   // ext MSG_REVIVE: [u8 target] -- sent by the reviver, names the revived slot
    // ext MSG_UC4_REACH 0x47: [u8 downed target][u8 1 reaching / 0 stopped][u8 revive secs x10]
    // [u8 psync pair]. Broadcast by the reviver; the downed player pauses its bleed-out and
    // every client's revive ring reads the aggregated hold from it.
    NEVT_REACH       = 0x47,
    // ext MSG_STUNNED 0x45: the sender's local stun lock started. The receiver stamps the
    // peer-stun rising edge that feeds the music "enemy stunned" (5.0) input. Pinned to the
    // ext's exact byte for cutover interop.
    NEVT_STUNNED     = 0x45,   // StunnedEvent
    // ext MSG_STUN_BURST 0x4F (t2r-ext.c stun_burst_recv): the thrower's own stun-bomb burst
    // point, sent at the frame its copy explodes (~0.1 s before the stun is judged). Payload is
    // [f32 pos x3]; a current ext build appends [u64 sid], which older peers omit. Pinned to the
    // ext's exact byte for cutover interop. Feeds the native stun-tone owner.
    NEVT_STUN_BURST  = 0x4F,   // StunBurstEvent
    NEVT_ARMOR_HIT   = 0x4A,   // ext MSG_ARMOR_HIT: [u8 victim][u8 piece][u8 broke][f32 absorbed][f32 left]
    NEVT_PSYNC       = 0x4B,   // ext MSG_PSYNC: paired-move lifecycle / ping / pong / ack
    NEVT_HIT_REL     = 0x6C,   // ext MSG_HIT_REL: reliable one-shot hits (net/match/hit-rel.hpp)
    // ext MSG_XBOLT 0x6E (t2r-ext.c): the victim's crossbow-bolt keep-alive / clear, pinned to
    // the ext's exact byte for cutover interop. See CrossbowBoltEvent for the payload.
    NEVT_XBOLT       = 0x6E,   // CrossbowBoltEvent
    NEVT_DODGE_SWING = 0x97,   // ext MSG_DODGE_SWING: a free melee swing was armed
    NEVT_DODGE_RES   = 0x98,   // ext MSG_DODGE_RES: a blow was dodged, play the miss
    NEVT_DODGE_PRESS = 0x99,   // ext MSG_DODGE_PRESS: dodge pressed (immune / dir / clip sid)
    NEVT_HITREACT2   = 0x9A,   // ext MSG_HITREACT2: [u8 flags][u64 clip][u16 cut ms]
    // ext MSG_DEATHREACT 0x72 (tools/ext/deathreact.c): [u8 kind][u8 dir][u8 weaponClass]
    // [u8 epoch][u8 prone], broadcast 3x by the lethal-hit owner. Pinned to the ext byte.
    NEVT_DEATHREACT  = 0x72,   // net/match/death-react.hpp
    // ext MSG_HITREACT 0x73 (tools/ext/feel.c): [u8 clip 0..18][u8 flags, bit0 heavy].
    // Distinct from NEVT_HITREACT2 above (the melee 0x9A bridge). Pinned to the ext byte.
    NEVT_HITREACT    = 0x73,   // net/match/feel.hpp
    // ext MSG_KFWEAPON 0x94 (killfeed.c): [u8 victimSlot][u64 LE weaponSID]
    // [u8 1 = downing weapon]. Broadcast by the victim so a peer can resolve the
    // weapon icon for its kill / down row (net/ui/kill-feed-icons.cpp).
    NEVT_KFWEAPON    = 0x94,
    NEVT_MEX         = 0x9C,   // ext MSG_MEX: melee exchange window
    // ext MSG_HELPCALL 0x9D (tools/ext/helpcall.c): [u8 kind 1 ping / 2 help][u8 downed slot].
    // Pinned to the ext's own byte for cutover interop. Handled by net/helpcall/*.
    NEVT_HELPCALL    = 0x9D,   // HelpCallEvent
    NEVT_MV3         = 0x9E,   // ext MSG_MV3: melee-v3 bubble / inputs / hash
    // ext MSG_INTERROGATE 0x60 (tools/ext/interrogation.c): [u8 victim slot][u8 1 start / 2 done / 3 stopped / 4 dial tick / 5 unlock interrupted][u8 killer/team].
    // Pinned to the ext's own byte for cutover interop. Handled by net/interrogation/*.
    NEVT_INTERROGATE = 0x60,   // InterrogateEvent

    // ext MSG_WEATHER 0xAC (tools/ext/weather.c): the host's current blizzard strength.
    // Pinned to the ext's exact byte for cutover interop. See WeatherEvent for the
    // 4-byte body; the host broadcasts it every second and clients go calm after 10 s.
    NEVT_WEATHER     = 0xAC,   // WeatherEvent

    // ext MSG_SRVSPN 0xA1 (tools/ext/dedicated.c): matchd spawn report to slot 0
    // (op 1 spawner table / op 2 visibility), parsed by net/match/dedicated-core.hpp.
    NEVT_SRVSPN      = 0xA1,
    // ext MSG_VOICE 0xD0 (tools/ext/voice.c): a voice packet
    // [0x10|codec][u16 seq][u8 nf][u8 flags][frames], parsed by net/audio/voice-core.hpp.
    // Sent direct (netdirect kind 4) on the Steam helper; this reliable event is the fallback.
    NEVT_VOICE       = 0xD0,

    // ext MSG_SHOTRAY 0xAF: where the sender's shot actually flew (immersion.c whizz-bys).
    // Pinned to the ext's exact byte for cutover interop. NOTE: 0xAF is also a daemon tag inside
    // the 0xE3 report (NetDaemonOp::kAfkTrailer) -- a different wire, so there is no collision.
    NEVT_SHOTRAY     = 0xAF,   // ShotRayEvent

    // ext MSG_CHAT 0xC7 (chat.c). Pinned to the ext's exact byte. This is NOT the legacy
    // NEVT_CHAT (0x01, a plain string log event); chat's own payload is validated by
    // net/chat/chat-core.hpp before it reaches the line stores. A short line keeps the
    // ext's v1 layout; a line too long for the native event's 255-byte size byte uses the
    // native v2 fragment layout defined there.
    NEVT_CHAT_C7     = 0xC7,   // [u8 ver][u8 chan][u16 seq][u16 bytes][UTF-8 text]

    // Crafter gift stock / hand-out (tools/ext/gift.c), pinned to the ext's exact bytes.
    // Stock is broadcast to everyone; a give and its answer are direct to one slot.
    NEVT_GIFT       = 0x53,   // [u8 kind]                 giver -> receiver
    NEVT_GIFT_STOCK = 0x56,   // [u8 roomMask & 0xF]       to 0xff
    NEVT_GIFT_ACK   = 0x57,   // [u8 1 taken / 0 refused]  receiver -> giver

    // ext MSG_SK_SYNC 0x50 (tools/ext/skills.h): the sender's four 2013 skill
    // rows plus its EFFECTIVE Agility level, pinned to the ext's exact byte so
    // an ext client and a native client keep the same peer-skill feed.
    //   [u8 id x4][u8 level x4][u8 agility <= 3]       broadcast, ~1.9 s
    NEVT_SKILLS     = 0x50,

    // CUSTOMIZE outfit (tools/ext/customize_compose.c MSG_CUSTOM_LOOK), pinned to the
    // ext's exact byte. Body is customize-core.hpp `core::Msg()`: [u8 ver][u16 table id]
    // [u8 counter][2 x ([u8 sex][7 x u8 worn index])] -- kMsgLen bytes, broadcast.
    NEVT_CUSTOM_LOOK = 0x59,

    // 2013 container loot (tools/ext/containers.c), pinned to MSG_CLOOT 0x66.
    // [u8 op] ask seed; [u8 op][u32 LE seed] host answer; [u8 op][u8 ci][u8 roll] taken.
    // Opt-in only: t2r-container-loot.txt (net/match/containers.*).
    NEVT_CLOOT       = 0x66,

    // 2013 Explosive Bow / Launcher (tools/ext/expbow2013.c), pinned to MSG_EXPBOW_BURST 0x7B.
    // [f32 pos x3][u8 launcher flag]; legacy 12-byte bodies have no flag byte and decode
    // as Explosive Bow. The owner also queues Launcher judging in explosives2013.*.
    NEVT_EXPBOW_BURST = 0x7B,

    // 2013 flamethrower (tools/ext/flame2013.c), pinned to MSG_FLAME 0x90.
    // [u8 on/off] -- keep-alives repeat the current state, never a damage payload.
    NEVT_FLAME       = 0x90,

    // 2013 explosives result (tools/ext/explosives2013.c), pinned to MSG_BLASTRES 0x93.
    // [u8 kind][u8 probes reached][u8 band][u8 damage][u8 absorbed], victim -> thrower.
    // 0x93 is also a daemon tag inside 0xE3/0xE5 reports, a different wire.
    NEVT_BLASTRES    = 0x93,

    // Dragon's Buckshot burn (tools/ext/dragon2013.c), pinned to MSG_DRAGON 0xB7.
    // [u8 victim][u8 tenths] -- ignite / refresh only; burn ticks use reliable hits.
    // 0xB7 is also NetDaemonOp::kClanPageRep on the daemon socket, a different wire.
    NEVT_DRAGON      = 0xB7,

    // Flashlight aim / on-off (tools/ext/flashlight.c), pinned to MSG_FLASH 0xAB.
    // [u8 bit0 on][i16 yaw x10000 LE][i16 pitch x10000 LE]; legacy 1-byte bodies accepted.
    // 0xAB is also NetDaemonOp::kAchLive on the daemon socket, a different wire.
    NEVT_FLASH       = 0xAB,
};

// ---- other wire opcodes introduced by the ext -> mod port -------------------------------
// One source of truth for every byte that goes on a wire. Peer events use NetEventType above;
// the direct-melee helper, the daemon RPC services and the backpack payload versions live
// here so a feature module never has to pin its own copy of an ext byte. Values are the ext's
// exact numbers -- do not renumber them (they must interoperate during cutover).
enum class NetDirectOp : uint8_t {
    kData  = 0x05,   // direct peer payload (ext netdirect.c)
    kHello = 0x06,   // direct peer handshake
    kAck   = 0x07,   // direct peer handshake reply
};

enum class NetDaemonOp : uint8_t {
    kAfkTrailer     = 0xAF,   // 4-byte tag inside the 0xE3 report: [0xAF][u16 idle s][flags]
    kJipTeamSwap    = 0xA7,   // trailing [u8 n][n x (slot, team)] block in the 0xE5 reply
    // 2013 CLAN state / page / post-match report (tools/ext/t2r-ext.c, clan13.c).
    // Same server socket as every other daemon RPC here; pinned to the ext bytes so an
    // ext client and a mod client can talk to the same daemon during the cutover.
    kClanPageReq    = 0xB6,   // [64B token][u8 lang][u8 section][u32 seen id][u16 day][u8 cap=1]
    kClanPageRep    = 0xB7,   // "<section text>" (tab-separated rows, parsed by clan-page-core.hpp)
    kClanStateRead  = 0xE0,   // [64B token] -> kClanStateReply
    kClanStateReply = 0xE1,   // "fac=1 st=1 day=3 ..." (parsed by clan-state.hpp)
    kClanReport     = 0xE2,   // [64B token][u32 seq][u32 parts][u8 flags][u8 n][n x (u8 label,u16 count)]
    // REPORT PLAYER (tools/ext/report.c, build 202): [64B token]->0xD7 match list, [64B token][1][bits][slot][8B mid][u16 len][text]->0xD5.
    kReportListReq  = 0xD6,   // [64B token] -> kReportListRep
    kReportListRep  = 0xD7,   // "n=..\nm|<mid>|<age>\np|<mid>|<slot>|<steamid>|<name>.."
    kReportReq      = 0xD4,   // [64B token][u8 1][u8 bits][u8 slot][8B mid][u16 len][text] -> kReportRep
    kReportRep      = 0xD5,   // "ok=1 code=R12" / "ok=0 err=.."
    kClanChooseSide = 0xE4,   // [64B token][u8 side+1][u8 caps=0x01] -> kClanStateReply
    // Build-191 map vote (tools/daemon.py T2R_MAP_VOTE / tools/ext/mfnr.c).
    // Both requests answer with the same 0xEB state text; the option byte is
    // written only by 0xEC. Names pinned to the ext bytes for cutover.
    kMapVoteRead    = 0xEA,   // [64B token] -> kMapVoteReply
    kMapVoteReply   = 0xEB,   // "st=1 n=3 m0=... v0=... my=-1 w=-1 pc=2 ..."
    kMapVoteSend    = 0xEC,   // [64B token][u8 option] -> kMapVoteReply
    // 2013 one-use boosters / daily missions (tools/ext/t2r-ext.c, clan.py).
    // Same daemon socket; names pinned to the ext bytes. Both requests answer
    // with the same 0xE9 meta text; 0xEE is the state-changing booster pick.
    kMetaRead       = 0xE8,   // [64B token] -> kMetaReply
    kMetaReply      = 0xE9,   // "v=1 bc1=2 ... bp=3 ba=0 bn=4 mi=1 mp=2 ... mf=8"
    kBoosterPick    = 0xEE,   // [64B token][u8 booster id] -> kMetaReply
    kMissionPick    = 0xEF,   // [64B token][u8 mission id] -> kMetaReply (build-202 clan13 CHOOSE MISSION)
    // Achievements client half (tools/ext/achieve.c). Same ext bytes, added as
    // names only -- no existing opcode is moved during cutover.
    kAchReport      = 0xA9,   // [64B token][u32 seq][u8 n][n x (u8 label,u16 count)] -> table
    kAchTable       = 0xAA,   // [64B token] -> "ACH <unlocked> <tot>\n<rows>\n[LIVE 1]"
    kAchLive        = 0xAB,   // [64B token][u8 n][n x (u8 label,u16 count)] -> table
    kNoticePoll     = 0xBA,
    kNoticeReply    = 0xBB,
    kRequeuePoll    = 0xBC,
    kRequeueReply   = 0xBD,
    kRankTable      = 0xBF,   // request and reply are the same byte
    kFriendsRequest = 0xD8,
    kFriendsReply   = 0xD9,
    // Per-team gun limit (tools/ext/gunlimit.c, op 0xDE / 0xDF): [64B token][u16 mask] ->
    // "on=.. team=.. mask=.. deny=.. full=.. pend=..".
    kGunlimitReq   = 0xDE,   // [64B token][u16 intended limit mask] -> kGunlimitRep
    kGunlimitRep   = 0xDF,   // key=value reply, parsed by net/gunlimit/gunlimit-core.hpp
    // Interrogation mode (tools/ext/interrogation.c, op 0xDC / 0xDD): [64B token][u8 sub][u16 seq][u8 arg] ->
    // key=value reply.
    kInterrogatReq = 0xDC,   // [64B token][u8 sub][u16 seq][u8 arg] -> kInterrogatRep
    kInterrogatRep = 0xDD,   // key=value reply, parsed by net/interrogation/interrogation-core.hpp
    // Dedicated match client half (tools/ext/dedicated.c, op 0xC4 / 0xC5):
    // [64B token][u8 canPlay][u8 n][n x (u8 index,u16 rtt)][u8 pref] -> kDedicatedCapsReply.
    kDedicatedCaps      = 0xC4,
    kDedicatedCapsReply = 0xC5,   // [u8 n][n x (u8 iplen, ip, u16 port)], parsed by dedicated-core.hpp
    kJipClockReport = 0xE3,
    kJipClockReply  = 0xE5,
};

// 0xD8 sub-ops used by the in-game chat (tools/social.py). The 0xD8/0xD9 op pair is
// already registered above; these are the exact sub-byte values from chat.c, kept here
// so no feature module pins its own copy of a wire number.
enum class NetDaemonChatSub : uint8_t {
    kSay   = 14,  // S_CHAT
    kPSay  = 15,  // CH_S_PSAY
    kPChat = 16,  // CH_S_PCHAT
    kMLog  = 17,  // CH_S_MLOG (server-side report-log copy)
    kLSay  = 18,  // CH_S_LSAY
    kLChat = 19,  // CH_S_LCHAT
    kMute  = 20,  // CH_S_MUTE (Twelve-Weeks-Main 5c1f540 social.py S_MUTE): "am I muted"
    kACHAT = 22,  // CH_S_ACHAT (5c1f540 social.py S_ACHAT): the admin lines of our match; arg = last id seen
};

enum class NetBackpackPayload : uint8_t {
    kPhase      = 1,    // MSG_BACKPACK phase broadcast (BP_VER 1)
    kSpinec     = 0x54, // recorded spine-c track chunk (BPT1 / BPT2 files)
    kRoot       = 0x55, // recorded root track chunk (BPR1 / BPR2 files)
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

// ext MSG_STUNNED payload is [u8 dir+1][u8 frame parity]; only byte 0 is read by the ext and
// by us. 0 = front, 1 = back, 2 = left, 3 = right (ext g_stunDir). `dir` here is already +1.
struct StunnedEvent {
    uint8_t dirPlusOne;
};
static_assert(sizeof(StunnedEvent) == 1, "StunnedEvent layout");

// ext MSG_SHOTRAY payload (17 bytes): [u8 reserved][f32 origin x3][i8 dir*127 x3][u8 len m].
// Kept byte-identical to the ext so the two transports can interoperate during cutover.
// `len == 0` means unknown; the ext receiver then uses 120 m.
struct ShotRayEvent {
    uint8_t reserved;
    float   origin[3];
    int8_t  dir[3];
    uint8_t lenM;
};
static_assert(sizeof(ShotRayEvent) == 17, "ShotRayEvent layout");

// ext MSG_WEATHER payload (4 bytes): [u8 ver 1][u8 on][u16 strength x 10000].
// Broadcast by the host to 0xff. WeatherEvent is the wire shape; the owner decodes
// the raw bytes through weather-core.hpp so version / length validation and the
// `on == 0` hard clear use the same tested rules as the ext.
struct WeatherEvent {
    uint8_t  ver;
    uint8_t  on;
    uint16_t strength;
};
static_assert(sizeof(WeatherEvent) == 4, "WeatherEvent layout");

// ext MSG_STUN_BURST payload: [f32 pos x3] ([u64 sid] is appended by a current build and is
// optional here -- the native receiver reads only the fixed 12-byte prefix). The ext rejects
// non-finite / absurd coordinates before using the point; that validation lives in the owner.
struct StunBurstEvent {
    float pos[3];
};
static_assert(sizeof(StunBurstEvent) == 12, "StunBurstEvent layout");

// ext MSG_XBOLT payload: [u8 state 1 bolt in / 0 out][u8 shoulder 0 left / 1 right]
// [u8 shooter slot][u8 pull 1 came out alive (pull / heal), 0 down / death / match end].
// Broadcast by the victim; the native crossbow-HUD owner uses `state` + `hitMs` (stamped on
// receive) for the impact / pulse loop and `pull` for the pulled-out cue.
struct CrossbowBoltEvent {
    uint8_t state;
    uint8_t shoulder;
    uint8_t shooter;
    uint8_t pull;
};
static_assert(sizeof(CrossbowBoltEvent) == 4, "CrossbowBoltEvent layout");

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
