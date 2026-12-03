#pragma once

#include <cstddef>
#include <cstdint>

// Ported from tools/ext/netsmooth.c ("remote players' motion", re/netcode.md). The ext
// wraps winmm's remote-player placement with a per-slot jitter buffer: each msg-5 state
// (pos + quat) is stamped with the sender time of the msg-7 list carrying the same sequence,
// a playout clock runs at real time one adaptive delay behind the least-delayed sender, and
// the puppet's locator is lerped/slerped between samples (with capped extrapolation and a
// decaying error correction instead of a snap). Sender clock rebase + 15.625 ms dequantisation
// keep a long-uptime sender's float timeline exact. "net stats:" every 10 s is the acceptance log.
//
// This is the PURE CORE: the sample ring, msg-5/msg-7 pairing, jitter/loss/delay estimation,
// playout clock, interpolation / extrapolation / correction, stutter metrics and statistics.
// It is engine-free and single-threaded (all feeds run on the game thread), using a double
// millisecond timeline supplied by the caller (native bridge: engine::frame::NowMs()).
//
// The pure core itself stays engine-free. On top of it, Twelve-Weeks-Main commit 5c1f540
// (tools/ext/netsmooth.c) is ported NATIVELY in the second half of this header: the shared
// msg-5/msg-7 send gate is applied directly in net-session's SendPhase(), and the anim-clock
// target is read by anim-rx's UpdatePlayClock(). The reference's winmm apply/recv/SendRaw
// hooks are unnecessary here because this tree owns the network stack and feeds the core
// straight from net-session (OnState/OnAnim). Relay dedup, host-bw gating and root-vec4
// interpolation are NOT ported.
//
// Wire format is unchanged: this reads the pos/quat already decoded from PlayerNetState and
// the sendMs already decoded from AnimCmdPayload. No ext wire ID or packet layout is touched.

namespace net::netsmooth {

    // ext T2R_MAX_PEERS = 8 (slots 0..7, slot 0 = host). kSlots is deliberately independent
    // of the protocol's kMaxNetPlayers so this core stays standalone/testable; the bridge
    // bounds-checks the protocol slot before calling in.
    inline constexpr int kSlots       = 8;
    inline constexpr int kRingSize    = 64;    // NS_RING: msg-5 samples per peer
    inline constexpr int kM7Size      = 32;    // NS_M7: recent msg-7 (seq,t) pairs
    inline constexpr int kDqN         = 24;    // NS_DQ_N: least-squares dequant window
    inline constexpr int kPairWindow  = 24;    // how far back a msg 7 pairs with a msg 5

    inline constexpr double kDelayMinMs  = 16.0;   // NS_DMIN
    inline constexpr double kDelayFloor  = 24.0;   // NS_DFLOOR
    inline constexpr double kDelayMaxMs  = 200.0;  // NS_DMAX
    inline constexpr double kExtrapMaxMs = 100.0;  // NS_EXTRAP_MS
    inline constexpr float  kMaxSpeed    = 0.010f; // NS_MAX_SPEED: 10 m/s, per ms
    inline constexpr float  kTeleportM   = 4.0f;   // NS_TELEPORT_M
    inline constexpr float  kSnapM       = 1.5f;   // NS_SNAP_M
    inline constexpr double kTauMs       = 100.0;  // NS_TAU_MS: correction decay
    inline constexpr double kJitterK     = 1.3;    // NS_JK
    inline constexpr double kJpkTauMs    = 2000.0; // NS_JPK_TAU_MS
    inline constexpr double kDcurDown    = 0.008;  // NS_DCUR_DOWN: 8 ms/s
    inline constexpr double kDcurUpHyst  = 6.0;    // NS_DCUR_UP_HYST
    inline constexpr double kDcurDnHyst  = 12.0;   // NS_DCUR_DN_HYST
    inline constexpr double kDqQ         = 15.625; // NS_DQ_Q: Windows timer tick
    inline constexpr float  kStutterMps  = 3.0f;   // NS_STUTTER_MPS
    inline constexpr double kLeadK       = 0.5;    // ext g_nsLeadK
    inline constexpr double kLeadMaxMs   = 60.0;   // ext g_nsLeadMax
    inline constexpr double kLogEveryMs  = 10000.0;

    // The locator the caller writes (ext NsVecInterp's final pos/quat).
    struct Transform {
        float pos[3]{ 0.0f, 0.0f, 0.0f };
        float quat[4]{ 0.0f, 0.0f, 0.0f, 1.0f };
    };

    // ext NsSlot's 10 s counters (the fields the "net stats:" line actually reads).
    struct Stats {
        uint32_t states = 0, lost5 = 0, anims = 0, lost7 = 0;
        uint32_t frames = 0, extrap = 0, hold = 0, snap = 0, corr = 0;
        uint32_t resync = 0, tele = 0, rebase = 0, dequant = 0;
        uint32_t stutterNative = 0, stutterSmooth = 0, moving = 0;
        double   delaySum = 0, lagSum = 0, corrMax = 0, jitterMax = 0;
        uint32_t lagN = 0;
        // Latest estimates (ext s->sdt / s->si / s->jmean / s->loss) for the log line.
        double   frameMs = 0, sampleMs = 0, jitterMean = 0, lossEwma = 0;
        // Dead-reckoning prediction error: next real sample vs prediction from earlier ones.
        double   predCvSum = 0, predHoldSum = 0, predMaxCv = 0, predMaxHold = 0;
        uint32_t predN = 0;
        double   predGapCvSum = 0, predGapHoldSum = 0;
        uint32_t predGapN = 0;
    };

    // ext NsReset: clear a slot's stream state but keep its sender-time base (a sender that
    // rewinds a little is not a new clock domain). ResetAll() also drops the base/dequantiser.
    void Reset(uint8_t slot);
    void ResetAll();

    // ext NsOnState: one msg-5 sample. `nowMs` is the local receive time (monotonic ms).
    void OnState(uint8_t slot, uint32_t seq, const float pos[3], const float quat[4],
                 double nowMs);

    // ext PaRecvHook's msg-7 pipeline: NsRebase -> NsDequant -> NsOnAnim. `sendMs` is the raw
    // sender clock carried by AnimCmdPayload; `nowMs` is the local arrival time.
    void OnAnim(uint8_t slot, uint32_t seq, uint32_t sendMs, double nowMs);

    // ext NsLocator's pure playout core. Produces the smoothed transform at `nowMs`.
    // `onewayMs` is half the measured RTT (ext PsyncOneway) and feeds the prediction lead;
    // pass 0 for no lead. `handover`, when supplied, is the current native placement: the
    // ext blends from it to the buffered placement over NS_BLEND_MS (100 ms) on a puppet's
    // first frames / after a gap, and uses it for the native-vs-smoothed stutter metric.
    // Returns false while the buffer is unprimed (!synced or < 2 samples) or the samples are
    // unusable — the caller then keeps its existing placement.
    bool Sample(uint8_t slot, double nowMs, double onewayMs, Transform& out,
                const Transform* handover = nullptr);

    // Diagnostics. StatsFor() is valid for every slot; ResetStats() is the 10 s roll-over.
    const Stats& StatsFor(uint8_t slot);
    void ResetStats(uint8_t slot);
    bool Primed(uint8_t slot) noexcept;
    bool Enabled(uint8_t slot) noexcept;   // synced && primed (ext !g_nsOff && !R_ok guard)

    // =====================================================================================
    // Twelve-Weeks-Main commit 5c1f540 -- native send cap + anim-clock target.
    //
    // The reference patched winmm's msg-5/msg-7 send decision and its animation replay clock.
    // This tree owns the network stack, so both are applied as ordinary native code:
    //   * net-session's SendPhase() calls NsSendGate() once per frame; 0 skips the State +
    //     AnimCmd pair, exactly the reference's shared gate.
    //   * anim-rx's UpdatePlayClock() asks NsClockSrc() for the netsmooth target when primed,
    //     falling back to its own (newest - 25 ms) target otherwise.
    // No winmm patching, no address table, no site slots.
    //
    // `t2r-net-sendcap.txt` = Hz; 0/absent = every frame; 1..19 clamps to 20; negative = 0;
    // unreadable/invalid = 0. Re-read every 5 s from bridge::Tick().
    // =====================================================================================

    inline constexpr int kSendCapMinHz      = 20;                  // ext: hz 1..19 -> 20
    inline constexpr int kSendCapDefaultHz  = 30;                  // reference parity value
    inline constexpr int kSendCapPeriodMs   = 5000;                // ext re-read every 5 s
    inline constexpr const char* kSendCapFile = "t2r-net-sendcap.txt";

    extern volatile int      g_nsCapHz;                            // effective Hz; 0 = every frame
    extern volatile uint32_t g_nsCapOk;                            // frames sent through the gate
    extern volatile uint32_t g_nsCapSkip;                          // frames skipped by the gate
    extern double            g_nsNextSend;
    extern int               g_capLogged;

    double   NsNowMs();                                            // QPC / steady_clock
    int      NsSendGate();                                         // shared msg-5 + msg-7 decision
    int      NsSendGateAt(double nowMs);                           // same decision with injected time
    int      NsDefaultSendCapHz();                                 // native default (0 = every frame)
    int      NsSendCapHz();                                        // g_nsCapHz
    uint32_t NsCapOk();                                            // g_nsCapOk
    uint32_t NsCapSkip();                                          // g_nsCapSkip
    int      NsClampSendCapHz(int hz);                             // hz>0&&hz<20 -> 20; hz<0 -> 0
    void     NsSetSendCapHz(int hz);                               // clamped store
    void     NsSetSendCapHzDefault();                              // NsDefaultSendCapHz()
    void     NsReadSendCapFile(const char* path);                  // pure-core file read

    // ---- anim replay clock target, produced by Sample() and consumed by anim-rx -----------
    struct NsAnimT { volatile float tgt = 0.0f; volatile int valid = 0; };
    extern NsAnimT g_nsAnim[kSlots];
    // slot in range && valid ? target : caller's default (native anim-rx 25 ms target).
    float NsClockSrc(int slot, float def);

} // namespace net::netsmooth
