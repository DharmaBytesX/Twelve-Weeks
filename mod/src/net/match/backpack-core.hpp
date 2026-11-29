#pragma once

// Pure core of the build-199 stance-aware backpack port (tools/ext/backpack.c).
// No engine / Windows headers: standalone C++17 testable from mod/tests/backpack_core_test.cpp.
//
// The wire stays compatible with the older 12-byte phase message: a legacy sender
// reads as a standing owner, while a current sender appends one stance byte.

#include <cmath>
#include <cstddef>
#include <cstdint>
#include <cstring>

namespace net::match::backpack::core {

    enum Phase : uint8_t { kIdle = 0, kOpen = 1, kClosing = 2, kAbort = 3 };
    inline constexpr int kPhaseN = 4;

    inline const char* PhaseName(int phase) noexcept
    {
        static const char* const names[kPhaseN] = { "idle", "open", "closing", "abort" };
        return phase >= 0 && phase < kPhaseN ? names[phase] : "?";
    }

    inline bool ValidPhase(int phase) noexcept
    {
        return phase >= kIdle && phase <= kAbort;
    }

    enum Stance : uint8_t { kStand = 0, kCrouch = 1, kProne = 2, kSupine = 3, kStanceN = 4 };

    inline const char* StanceName(int stance) noexcept
    {
        static const char* const names[kStanceN] = { "stand", "crouch", "prone", "supine" };
        return stance >= 0 && stance < kStanceN ? names[stance] : "?";
    }

    inline bool ValidStance(int stance) noexcept
    {
        return stance >= kStand && stance < kStanceN;
    }

    enum Clip : uint8_t { kNone = 0, kIntro = 1, kLoop = 2, kOutro = 3 };
    inline constexpr int kClipN = 4;

    inline const char* ClipName(int clip) noexcept
    {
        static const char* const names[kClipN] = { "none", "intro", "loop", "outro" };
        return clip >= 0 && clip < kClipN ? names[clip] : "?";
    }

    // ---- wire ----------------------------------------------------------------------------
    inline constexpr uint8_t BP_VER = 1;
    inline constexpr std::size_t BP_MSG_LEGACY_LEN = 12;
    inline constexpr std::size_t BP_MSG_LEN = 13;

#pragma pack(push, 1)
    struct BpMsg {
        uint8_t  ver, phase, bagoff, seq;
        uint32_t el_ms;
        uint16_t enter_ms, leave_ms;
        uint8_t  stance;
    };
#pragma pack(pop)
    static_assert(sizeof(BpMsg) == BP_MSG_LEN, "BpMsg layout");
    static_assert(offsetof(BpMsg, el_ms) == 4, "BpMsg el_ms offset");
    static_assert(offsetof(BpMsg, stance) == 12, "BpMsg stance offset");

    inline void Encode(const BpMsg& m, uint8_t* out) noexcept
    {
        std::memcpy(out, &m, BP_MSG_LEN);   // always writes the trailing stance byte
    }

    // Accepts the current 13-byte message and a 12-byte legacy sender (stance = stand).
    // Invalid versions / phases are dropped; the stance byte is masked to 0..3.
    inline bool Decode(const uint8_t* data, std::size_t len, BpMsg& out) noexcept
    {
        if (!data || len < BP_MSG_LEGACY_LEN)
            return false;
        BpMsg m{};
        std::memcpy(&m, data, len < BP_MSG_LEN ? len : BP_MSG_LEN);
        if (m.ver != BP_VER || !ValidPhase(m.phase))
            return false;
        m.stance = len < BP_MSG_LEN ? static_cast<uint8_t>(kStand)
                                    : static_cast<uint8_t>(m.stance & 3u);
        out = m;
        return true;
    }

    // ---- clip lengths (anim-abby-player-backpack.pak, 30 fps) -----------------------------
    inline constexpr double kIntroMs[kStanceN] = { 1567.0, 1567.0, 2500.0, 2100.0 };
    inline constexpr double kLoopMs[kStanceN]  = { 7400.0, 7400.0, 10000.0, 10000.0 };
    inline constexpr double kOutroMs[kStanceN] = { 1800.0, 1600.0, 2533.0, 2333.0 };

    // ---- stance measurement / follow -----------------------------------------------------
    inline constexpr unsigned kRawProne  = 1u;
    inline constexpr unsigned kRawSupine = 2u;
    inline constexpr unsigned kRawCrouch = 4u;

    inline int MeasureStance(unsigned raw) noexcept
    {
        // supine first: a supine body may answer prone? too
        return (raw & kRawSupine) ? kSupine
             : (raw & kRawProne)  ? kProne
             : (raw & kRawCrouch) ? kCrouch
                                  : kStand;
    }

    inline int MeasureStance(bool prone, bool supine, bool crouched) noexcept
    {
        return MeasureStance((prone ? kRawProne : 0u) | (supine ? kRawSupine : 0u)
                             | (crouched ? kRawCrouch : 0u));
    }

    // A stand -> crouch read at the close is the standing loop's own crouch pose: the
    // engine plays the CROUCH outro, so latch that for the close (and the track row).
    inline int ClosingStance(int latched, int measured) noexcept
    {
        return latched == kStand && measured == kCrouch ? kCrouch : latched;
    }

    enum class FollowOutcome : uint8_t { kNone, kIdleSample, kConfirmed };

    // Pure one-step state machine: idle samples every 100 ms, open every 250 ms, closing
    // every 100 ms (but no switch); two consecutive differing samples confirm a change.
    // stand -> crouch is ignored while open (the standing loop IS crouch-craft-idle);
    // closing / abort never switch the latched stance. Callers send on kConfirmed.
    inline FollowOutcome FollowStep(int phase, double now, int measured,
                                    int& stance, int& idle, int& candidate,
                                    int& candidateN, double& nextMs) noexcept
    {
        if (now < nextMs)
            return FollowOutcome::kNone;
        if (phase == kIdle) {
            nextMs = now + 100.0;
            idle = measured;
            return FollowOutcome::kIdleSample;
        }
        nextMs = now + (phase == kClosing ? 100.0 : 250.0);
        if (phase != kOpen || measured == stance
            || (stance == kStand && measured == kCrouch)) {
            candidateN = 0;
            return FollowOutcome::kNone;
        }
        if (measured != candidate) {
            candidate = measured;
            candidateN = 0;
        }
        if (++candidateN < 2)
            return FollowOutcome::kNone;
        stance = measured;
        candidateN = 0;
        return FollowOutcome::kConfirmed;
    }

    struct StanceTracker {
        int    stance = kStand;
        int    idle = kStand;
        int    candidate = kStand;
        int    candidateN = 0;
        double nextMs = 0;

        FollowOutcome Tick(int phase, double now, int measured) noexcept
        {
            return FollowStep(phase, now, measured, stance, idle, candidate,
                              candidateN, nextMs);
        }
    };

    // ---- outro timing --------------------------------------------------------------------
    inline constexpr double kOutroHardCapMs = 4000.0;

    inline double OutroIdleMs(int stance) noexcept
    {
        const double d = kOutroMs[stance & 3];
        return d > 1600.0 ? d - 100.0 : 1500.0;
    }

    // bagStillOff = the owner's bag has not come back on yet.
    inline bool OutroOverdue(int stance, double elapsedMs, bool bagStillOff) noexcept
    {
        return elapsedMs > kOutroHardCapMs || (!bagStillOff && elapsedMs > OutroIdleMs(stance));
    }

    // ---- track rows / chunks -------------------------------------------------------------
    inline constexpr double kBptDt = 25.0;
    inline constexpr int kBptN = 320;
    inline constexpr int kBptNC = kStanceN * 3 + 1;   // row 0 unused; BPT_C(stance, clip)
    inline constexpr int kBptChunkN = 24;
    inline constexpr int kBptrChunkN = 16;
    inline constexpr std::size_t kBptStride = 7;
    inline constexpr std::size_t kBptrStride = 15;
    inline constexpr std::size_t kChunkHeaderLen = 6;

    constexpr int BPT_C(int stance, int clip) noexcept { return stance * 3 + clip; }

    inline constexpr uint32_t kBptMagic1  = 0x31545042u;   // "BPT1": rows 0..3 only
    inline constexpr uint32_t kBptMagic2  = 0x32545042u;   // "BPT2": kBptNC rows
    inline constexpr uint32_t kBptrMagic1 = 0x31525042u;   // "BPR1"
    inline constexpr uint32_t kBptrMagic2 = 0x32525042u;   // "BPR2"

    inline bool ValidChunkRow(int row) noexcept { return row >= 1 && row < kBptNC; }
    inline bool ValidChunkRange(unsigned first, unsigned n) noexcept
    {
        return first <= static_cast<unsigned>(kBptN)
            && n <= static_cast<unsigned>(kBptN) - first;
    }
    inline bool ValidChunk(int row, unsigned first, unsigned n,
                           std::size_t len, std::size_t stride) noexcept
    {
        return ValidChunkRow(row) && ValidChunkRange(first, n)
            && len >= kChunkHeaderLen
            && len - kChunkHeaderLen >= static_cast<std::size_t>(n) * stride;
    }

    // ---- own recording clip choice -------------------------------------------------------
    struct OwnClipChoice {
        int    clip = kNone;
        double ms = 0;
    };

    inline double LoopClock(double ms, double periodMs) noexcept
    {
        if (!(periodMs > 0.0))
            return 0.0;
        const double r = std::fmod(ms, periodMs);
        return r < 0.0 ? r + periodMs : r;
    }

    inline OwnClipChoice ChooseOwnClip(int phase, double elapsedMs, int stance,
                                       double recLoopT0, double nowMs) noexcept
    {
        const int st = stance & 3;
        if (phase == kClosing)
            return { kOutro, elapsedMs };
        if (recLoopT0 > 0.0)   // the stance changed while open: clock the NEW stance's loop
            return { kLoop, LoopClock(nowMs - recLoopT0, kLoopMs[st]) };
        if (elapsedMs < kIntroMs[st])
            return { kIntro, elapsedMs };
        return { kLoop, LoopClock(elapsedMs - kIntroMs[st], kLoopMs[st]) };
    }

    // ---- sample validators ---------------------------------------------------------------
    inline bool ValidSample(const float* v) noexcept
    {
        return std::isfinite(v[0] + v[1] + v[2])
            && std::fabs(v[0]) < 3.0f && std::fabs(v[1]) < 3.0f
            && std::fabs(v[2]) < 3.0f;
    }

    inline float QuatNormSq(const float* q) noexcept
    {
        return q[0] * q[0] + q[1] * q[1] + q[2] * q[2] + q[3] * q[3];
    }

    inline bool ValidQuat(const float* q) noexcept
    {
        const float n = QuatNormSq(q);
        return std::isfinite(n) && n > 0.8f && n < 1.2f;
    }

    inline bool ValidRootSample(const float* v) noexcept
    {
        return ValidSample(v) && ValidQuat(v + 3);
    }

}   // namespace net::match::backpack::core
