// Standalone harness for the pure build-199 backpack core (no game headers / no Windows):
//   g++ -std=c++17 -Wall -Wextra -Werror -pedantic -I mod/src/net/match
//       mod/tests/backpack_core_test.cpp -o /tmp/bp_core_test && /tmp/bp_core_test
//
// Covers tools/ext/backpack.c's wire, stance sampling / follow, outro timing, recording
// clip choice, per-stance track rows, chunk validation and sample validators. The runtime
// module (backpack.cpp) is checked by a syntax compile; only the pure core runs here.

#include "backpack-core.hpp"

#include <cmath>
#include <cstdint>
#include <cstdio>
#include <cstring>

namespace {

    using namespace net::match::backpack::core;

    int fails = 0;
    void Check(bool ok, const char* what)
    {
        std::printf("%s %s\n", ok ? "ok  " : "FAIL", what);
        if (!ok)
            ++fails;
    }

    void WireTests()
    {
        BpMsg m{};
        m.ver = BP_VER; m.phase = kOpen; m.bagoff = 1; m.seq = 7;
        m.el_ms = 1234; m.enter_ms = 156; m.leave_ms = 0xffff; m.stance = kProne;

        uint8_t b[BP_MSG_LEN] = {};
        Encode(m, b);
        Check(b[0] == 1 && b[1] == 1 && b[2] == 1 && b[3] == 7, "encode header bytes");
        Check(b[4] == 0xd2 && b[5] == 0x04 && b[6] == 0 && b[7] == 0, "encode el_ms little-endian");
        Check(b[8] == 156 && b[9] == 0 && b[10] == 0xff && b[11] == 0xff, "encode swap times");
        Check(b[12] == kProne, "encode always writes the stance byte");

        BpMsg d{};
        Check(Decode(b, sizeof b, d) && d.ver == 1 && d.phase == kOpen && d.bagoff == 1
              && d.seq == 7 && d.el_ms == 1234 && d.enter_ms == 156
              && d.leave_ms == 0xffff && d.stance == kProne, "decode 13-byte message");

        BpMsg legacy{};
        Check(Decode(b, BP_MSG_LEGACY_LEN, legacy) && legacy.stance == kStand
              && legacy.el_ms == 1234 && legacy.phase == kOpen, "legacy 12-byte sender reads as stand");

        uint8_t bad[BP_MSG_LEN];
        std::memcpy(bad, b, sizeof bad);
        bad[0] = 2;
        Check(!Decode(bad, sizeof bad, d), "decode rejects a bad version");
        std::memcpy(bad, b, sizeof bad);
        bad[1] = kAbort + 1;
        Check(!Decode(bad, sizeof bad, d), "decode rejects a bad phase");
        Check(!Decode(b, BP_MSG_LEGACY_LEN - 1, d), "decode rejects a short message");
        Check(!Decode(nullptr, sizeof b, d), "decode rejects a null message");
        std::memcpy(bad, b, sizeof bad);
        bad[12] = 0xff;
        Check(Decode(bad, sizeof bad, d) && d.stance == kSupine, "decode masks the stance byte");
        Check(std::strcmp(PhaseName(kClosing), "closing") == 0
              && std::strcmp(StanceName(kSupine), "supine") == 0
              && std::strcmp(ClipName(kOutro), "outro") == 0, "phase / stance / clip names");
    }

    void StanceMeasureTests()
    {
        Check(MeasureStance(kRawProne | kRawSupine | kRawCrouch) == kSupine,
              "supine wins over prone and crouch");
        Check(MeasureStance(kRawProne | kRawCrouch) == kProne, "prone wins over crouch");
        Check(MeasureStance(kRawCrouch) == kCrouch, "crouch alone");
        Check(MeasureStance(0u) == kStand, "no stance flags = stand");
        Check(MeasureStance(true, true, true) == kSupine, "bool measurement has the same priority");
        Check(MeasureStance(true, false, true) == kProne, "bool measurement: prone before crouch");
        Check(ClosingStance(kStand, kCrouch) == kCrouch, "stand -> crouch at the close");
        Check(ClosingStance(kStand, kProne) == kStand, "no other close conversion");
        Check(ClosingStance(kCrouch, kCrouch) == kCrouch, "crouch stays crouch at the close");
    }

    void FollowTests()
    {
        StanceTracker t;
        Check(t.Tick(kIdle, 0.0, kCrouch) == FollowOutcome::kIdleSample
              && t.idle == kCrouch && t.nextMs == 100.0, "idle latches at 0, next sample at 100");
        Check(t.Tick(kIdle, 50.0, kStand) == FollowOutcome::kNone
              && t.idle == kCrouch, "no idle sample before 100 ms");
        Check(t.Tick(kIdle, 100.0, kStand) == FollowOutcome::kIdleSample
              && t.idle == kStand && t.nextMs == 200.0, "idle sample every 100 ms");

        t.stance = t.idle;
        t.candidateN = 0;
        t.nextMs = 250.0;
        Check(t.Tick(kOpen, 249.0, kProne) == FollowOutcome::kNone, "open waits 250 ms");
        Check(t.Tick(kOpen, 250.0, kProne) == FollowOutcome::kNone
              && t.candidateN == 1, "first differing sample only arms the candidate");
        Check(t.Tick(kOpen, 499.0, kProne) == FollowOutcome::kNone, "second sample not before 500 ms");
        Check(t.Tick(kOpen, 500.0, kProne) == FollowOutcome::kConfirmed
              && t.stance == kProne && t.candidateN == 0 && t.nextMs == 750.0,
              "two consecutive differing samples confirm at 500 ms");

        // A different candidate resets the consecutive count.
        StanceTracker r;
        r.stance = kProne;
        r.nextMs = 0.0;
        Check(r.Tick(kOpen, 0.0, kCrouch) == FollowOutcome::kNone && r.candidateN == 1,
              "the first read arms a new candidate");
        Check(r.Tick(kOpen, 250.0, kSupine) == FollowOutcome::kNone && r.candidateN == 1,
              "a different read resets the consecutive count");
        Check(r.Tick(kOpen, 500.0, kSupine) == FollowOutcome::kConfirmed && r.stance == kSupine,
              "the new stance confirms after two of its own samples");

        // stand -> crouch is the standing loop, never a switch while open.
        StanceTracker s;
        s.stance = kStand;
        s.nextMs = 0.0;
        Check(s.Tick(kOpen, 0.0, kCrouch) == FollowOutcome::kNone
              && s.candidateN == 0, "stand -> crouch ignored while open (first sample)");
        Check(s.Tick(kOpen, 250.0, kCrouch) == FollowOutcome::kNone
              && s.stance == kStand, "stand -> crouch ignored while open (second sample)");
        Check(s.Tick(kOpen, 500.0, kStand) == FollowOutcome::kNone
              && s.stance == kStand, "a stand read while open changes nothing");

        // Closing samples every 100 ms but never switches; abort keeps the 250 ms cadence.
        StanceTracker c;
        c.stance = kCrouch;
        c.nextMs = 0.0;
        Check(c.Tick(kClosing, 0.0, kProne) == FollowOutcome::kNone
              && c.nextMs == 100.0, "closing samples at 100 ms");
        Check(c.Tick(kClosing, 100.0, kProne) == FollowOutcome::kNone
              && c.nextMs == 200.0 && c.stance == kCrouch, "closing never switches stance");
        StanceTracker a;
        a.stance = kStand;
        a.nextMs = 0.0;
        Check(a.Tick(kAbort, 0.0, kSupine) == FollowOutcome::kNone
              && a.nextMs == 250.0 && a.stance == kStand, "abort samples at 250 ms, no switch");
        Check(a.Tick(kAbort, 250.0, kSupine) == FollowOutcome::kNone
              && a.stance == kStand, "abort never confirms");

        // Exact sample counts: idle 0..1000 every 100 ms = 11, open every 250 ms = 5.
        StanceTracker count;
        int idleN = 0, openN = 0;
        for (int now = 0; now <= 1000; now += 50)
            if (count.Tick(kIdle, now, kStand) == FollowOutcome::kIdleSample)
                ++idleN;
        count.nextMs = 0.0;
        for (int now = 0; now <= 1000; now += 50)
            if (count.Tick(kOpen, now, kStand) == FollowOutcome::kNone
                && now % 250 == 0)
                ++openN;
        Check(idleN == 11, "idle: 11 samples in 1000 ms");
        Check(openN == 5, "open: 5 sample opportunities in 1000 ms");
    }

    void OutroTests()
    {
        Check(OutroIdleMs(kStand) == 1700.0, "stand outro waits 1700 ms");
        Check(OutroIdleMs(kCrouch) == 1500.0, "crouch outro waits 1500 ms");
        Check(OutroIdleMs(kProne) == 2433.0, "prone outro waits 2433 ms");
        Check(OutroIdleMs(kSupine) == 2233.0, "supine outro waits 2233 ms");
        Check(!OutroOverdue(kStand, 1650.0, true), "bag still off before the stand threshold");
        Check(OutroOverdue(kStand, 1750.0, false), "bag back on after the stand threshold");
        Check(!OutroOverdue(kStand, 3900.0, true), "no early idle with the bag off");
        Check(OutroOverdue(kStand, 4001.0, true), "hard 4000 ms cap");
        Check(!OutroOverdue(kCrouch, 1500.0, false), "crouch threshold is strict");
        Check(OutroOverdue(kCrouch, 1600.0, false), "crouch idle after 1600 ms");
        Check(!OutroOverdue(kProne, 2400.0, false), "prone waits its longer outro");
        Check(OutroOverdue(kProne, 2500.0, false), "prone idle after 2433 ms");
    }

    void TrackRowTests()
    {
        Check(kBptN == 320 && kBptDt == 25.0 && kBptNC == 13, "track shape: 13 rows x 320 x 25 ms");
        Check(BPT_C(kStand, kIntro) == 1 && BPT_C(kStand, kOutro) == 3,
              "stand rows stay the legacy 1..3");
        Check(BPT_C(kCrouch, kIntro) == 4 && BPT_C(kProne, kIntro) == 7
              && BPT_C(kSupine, kOutro) == 12, "per-stance rows 4..12");
        Check(kBptMagic1 == 0x31545042u && kBptMagic2 == 0x32545042u
              && kBptrMagic1 == 0x31525042u && kBptrMagic2 == 0x32525042u,
              "BPT1/BPT2/BPR1/BPR2 magic values");
        Check(ValidChunkRow(1) && ValidChunkRow(12) && !ValidChunkRow(0)
              && !ValidChunkRow(13), "chunk row must be 1..12");
    }

    void ClipChoiceTests()
    {
        OwnClipChoice c = ChooseOwnClip(kClosing, 900.0, kStand, 0.0, 900.0);
        Check(c.clip == kOutro && c.ms == 900.0, "closing records the outro row");
        c = ChooseOwnClip(kOpen, 100.0, kStand, 0.0, 100.0);
        Check(c.clip == kIntro && c.ms == 100.0, "stand intro before 1567 ms");
        c = ChooseOwnClip(kOpen, 1567.0, kStand, 0.0, 1567.0);
        Check(c.clip == kLoop && c.ms == 0.0, "stand loop starts at 1567 ms");
        c = ChooseOwnClip(kOpen, 1600.0, kStand, 0.0, 1600.0);
        Check(c.clip == kLoop && c.ms == 33.0, "stand loop clock is intro-relative");
        c = ChooseOwnClip(kOpen, 2400.0, kProne, 0.0, 2400.0);
        Check(c.clip == kIntro && c.ms == 2400.0, "prone intro runs to 2500 ms");
        c = ChooseOwnClip(kOpen, 2600.0, kProne, 0.0, 2600.0);
        Check(c.clip == kLoop && c.ms == 100.0, "prone loop is 10000 ms");
        c = ChooseOwnClip(kOpen, 3000.0, kProne, 8000.0, 9000.0);
        Check(c.clip == kLoop && c.ms == 1000.0, "rec_loop_t0 retargets the loop clock");
        c = ChooseOwnClip(kOpen, 3000.0, kSupine, 8000.0, 19000.0);
        Check(c.clip == kLoop && c.ms == 1000.0, "retargeted loop wraps at 10000 ms");
        Check(std::fabs(LoopClock(-100.0, 7400.0) - 7300.0) < 1e-9,
              "loop clock wraps negative times");
        Check(LoopClock(100.0, 0.0) == 0.0, "zero loop length is inert");
        const OwnClipChoice loopChoice = ChooseOwnClip(kOpen, 2600.0, kProne, 0.0, 2600.0);
        Check(loopChoice.clip == kLoop && BPT_C(kProne, loopChoice.clip) == 8,
              "own sample writes the stance's loop row");
    }

    void ChunkTests()
    {
        Check(kBptStride == 7 && kBptrStride == 15 && kChunkHeaderLen == 6,
              "chunk strides and header size");
        Check(ValidChunkRange(0, kBptN) && ValidChunkRange(319, 1)
              && ValidChunkRange(kBptN, 0), "chunk ranges inside the track");
        Check(!ValidChunkRange(319, 2) && !ValidChunkRange(kBptN + 1, 0),
              "chunk range past the track refused");
        Check(ValidChunk(1, 0, kBptChunkN, 6 + kBptChunkN * 7, 7), "full spinec chunk");
        Check(ValidChunk(12, 100, kBptrChunkN, 6 + kBptrChunkN * 15, 15), "full root chunk");
        Check(!ValidChunk(1, 0, kBptChunkN, 6 + kBptChunkN * 7 - 1, 7),
              "truncated spinec chunk refused");
        Check(!ValidChunk(0, 0, 1, 6 + 7, 7), "row 0 refused");
        Check(!ValidChunk(13, 0, 1, 6 + 7, 7), "row 13 refused");
        Check(!ValidChunk(1, 319, 2, 6 + 2 * 7, 7), "range past 320 refused");
    }

    void ValidatorTests()
    {
        const float good[3] = { 0.1f, -0.2f, 2.99f };
        Check(ValidSample(good), "finite samples under 3 m accepted");
        const float nan[3] = { std::nanf(""), 0.0f, 0.0f };
        Check(!ValidSample(nan), "NaN sample refused");
        const float inf[3] = { INFINITY, 0.0f, 0.0f };
        Check(!ValidSample(inf), "infinite sample refused");
        const float big[3] = { 3.0f, 0.0f, 0.0f };
        Check(!ValidSample(big), "sample at the 3 m limit refused");

        const float q[4] = { 0.0f, 0.0f, 0.0f, 1.0f };
        Check(ValidQuat(q) && QuatNormSq(q) == 1.0f, "unit quaternion accepted");
        const float small[4] = { 0.0f, 0.0f, 0.0f, 0.85f };
        Check(!ValidQuat(small), "quaternion below the norm range refused");
        const float zero[4] = { 0.0f, 0.0f, 0.0f, 0.0f };
        Check(!ValidQuat(zero), "zero quaternion refused");
        const float root[7] = { 0.1f, 0.2f, -0.3f, 0.0f, 0.0f, 0.0f, 1.0f };
        Check(ValidRootSample(root), "root locator accepted");
        const float badRoot[7] = { 0.1f, 0.2f, -0.3f, 0.5f, 0.0f, 0.0f, 0.5f };
        Check(!ValidRootSample(badRoot), "root locator with a bad quaternion refused");
    }

}   // namespace

int main()
{
    WireTests();
    StanceMeasureTests();
    FollowTests();
    OutroTests();
    TrackRowTests();
    ClipChoiceTests();
    ChunkTests();
    ValidatorTests();
    if (fails) {
        std::printf("%d backpack core checks FAILED\n", fails);
        return 1;
    }
    std::printf("backpack core: all checks passed\n");
    return 0;
}
