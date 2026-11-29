// Standalone pure-rule tests for engine/down-cam-core.hpp.
// g++ -std=c++17 -Wall -Wextra -Werror -pedantic -I mod/src -I mod/src/engine
//     mod/tests/downcam_core_test.cpp -o /tmp/opencode/downcam_core_test
//     && /tmp/opencode/downcam_core_test

#include "down-cam-core.hpp"

#include <cassert>
#include <cmath>
#include <cstring>

using namespace engine::down_cam::core;

namespace {

    Track MakeTrack(int variant, const char* clip, int cam, float firstZ, float dur)
    {
        static Key keys[8][2];
        static int used = 0;
        Key* k = keys[used++];
        k[0] = Key{ 0.0f, { 0.0f, 0.0f, firstZ }, 66.0f };
        k[1] = Key{ dur, { 1.0f, 0.2f, firstZ - 0.5f }, 60.0f };
        return Track{ variant, clip, cam, dur, 2, k };
    }

    void TestConstantsAndVariants()
    {
        assert(kRunSpeedMs == 3.0f && kControlBlendS == 1.0f && kAbortBlendS == 0.5f);
        assert(kMinHoldS == 0.6f && kMaxHoldMs == 8000 && kEaseSpanS == 1.6f);
        assert(kMaxCandidates == 6 && kPitchMinDeg == -75.0f && kPitchMaxDeg == 35.0f);
        assert(VariantFor(true, 1) == Variant::Run);
        assert(VariantFor(false, 0) == Variant::Front);
        assert(VariantFor(false, 1) == Variant::Behind);
        assert(VariantFor(false, 2) == Variant::Left);
        assert(VariantFor(false, 3) == Variant::Right);
        assert(VariantFor(false, -1) == Variant::Front);   // unknown shot side
        assert(VariantFor(false, 9) == Variant::Front);
    }

    void TestCandidates()
    {
        Track table[5] = {
            MakeTrack(1, "clipA", 1, 0.1f, 1.2f),
            MakeTrack(1, "clipA", 2, 0.9f, 1.0f),
            MakeTrack(1, "clipB", 3, 0.5f, 1.4f),
            MakeTrack(1, "clipA", 4, -0.2f, 1.1f),
            MakeTrack(2, "clipA", 5, 2.0f, 1.0f)
        };
        assert(!IsFront(table[0]) && IsFront(table[1]) && IsFront(table[2]));
        const Track* out[6] = {};
        const size_t n = OrderCandidates(table, 5, Variant::Front, "clipA", out, 6);
        assert(n == 3);
        assert(out[0] == &table[1] && out[1] == &table[0] && out[2] == &table[3]);
        const size_t capped = OrderCandidates(table, 5, Variant::Front, "clipA", out, 1);
        assert(capped == 1 && out[0] == &table[1]);
        assert(OrderCandidates(table, 5, Variant::Front, "missing", out, 6) == 0);
    }

    void TestTrackSampling()
    {
        Track t = MakeTrack(1, "clip", 1, 0.7f, 2.0f);
        float p[3], fov = 0.0f;
        KeyAt(t, -1.0f, p, &fov);
        assert(p[0] == 0.0f && p[2] == 0.7f && fov == 66.0f);
        KeyAt(t, 1.0f, p, &fov);
        assert(std::fabs(p[0] - 0.5f) < 1e-6f && std::fabs(fov - 63.0f) < 1e-6f);
        KeyAt(t, 99.0f, p, &fov);
        assert(p[0] == 1.0f && fov == 60.0f);

        const float root[3] = { 10.0f, 1.0f, -4.0f };
        const float left[2] = { 1.0f, 0.0f };   // yaw basis: left = (fz, -fx), fwd = (fx, fz)
        const float fwd[2] = { 0.0f, 1.0f };
        float world[3];
        WorldAt(t, 0.0f, root, left, fwd, world, &fov);
        assert(world[0] == 10.0f && world[1] == 1.0f && std::fabs(world[2] - (-3.3f)) < 1e-6f);
    }

    void TestRayScores()
    {
        assert(RayFractionScore(-1.0f) == 1.0f);       // failed kick counts clear
        assert(RayFractionScore(-2.0f) == 1.0f);
        assert(RayFractionScore(0.98f) == 1.0f);
        assert(RayFractionScore(0.25f) == 0.25f);
        assert(RayScore(-1.0f, -1.0f) == 2.0f);
        assert(std::fabs(RayScore(0.2f, 0.3f) - 0.5f) < 1e-6f);

        const float scores[3] = { 1.4f, 1.4f, 1.5f };
        assert(ChooseCandidate(scores, 3) == 2);       // tie keeps the earlier one
        const float tie[3] = { 1.5f, 1.5f, 1.5f };
        assert(ChooseCandidate(tie, 3) == 0);
        assert(ChooseCandidate(nullptr, 0) == -1);
    }

    void TestBlendAndLens()
    {
        assert(BlendWeight(1000, 1000, 1.0f) == 1.0f);
        assert(std::fabs(BlendWeight(1500, 1000, 1.0f) - 0.5f) < 1e-6f);
        assert(BlendWeight(2000, 1000, 1.0f) == 0.0f);
        assert(BlendWeight(3000, 1000, 1.0f) == 0.0f);
        assert(std::fabs(BlendWeight(1250, 1000, 0.5f) - 0.5f) < 1e-6f);
        assert(std::fabs(BlendWeight(1000, 2000, 1.0f) - 1.0f) < 1e-6f);

        assert(EaseOutCubic(0.0f) == 0.0f);
        assert(std::fabs(EaseOutCubic(1.6f) - 1.0f) < 1e-6f);
        assert(std::fabs(EaseOutCubic(0.8f) - 0.875f) < 1e-5f);
        assert(LensDistance(0.0f) == 2.9f && std::fabs(LensDistance(1.6f) - 2.5f) < 1e-6f);
        assert(LensFov(0.0f) == 66.0f && std::fabs(LensFov(1.6f) - 60.0f) < 1e-6f);
        assert(CapFov(60.0f) == 60.0f && CapFov(80.0f) == 80.0f && CapFov(120.0f) == 80.0f);
        assert(ScaleFov(60.0f, 1.0f) == 60.0f);
        assert(ScaleFov(60.0f, 1.1f) > 60.0f && ScaleFov(60.0f, 1.1f) < 130.0f);
        assert(FovRatio(kDefaultGameFov) > 0.99f && FovRatio(kDefaultGameFov) < 1.01f);
    }

    void TestClamps()
    {
        const float lo = kPitchMinDeg * kDegToRad, hi = kPitchMaxDeg * kDegToRad;
        float f[3] = { 1.0f, -20.0f, 0.0f };
        ClampPitch(f, 0.0f, 1.0f);
        assert(std::fabs(std::asin(f[1]) - lo) < 1e-5f);
        f[0] = 1.0f; f[1] = 20.0f; f[2] = 0.0f;
        ClampPitch(f, 0.0f, 1.0f);
        assert(std::fabs(std::asin(f[1]) - hi) < 1e-5f);
        f[0] = 0.0f; f[1] = 1.0f; f[2] = 0.0f;   // degenerate: use fallback axis
        ClampPitch(f, 1.0f, 0.0f);
        assert(std::fabs(std::sqrt(f[0] * f[0] + f[1] * f[1] + f[2] * f[2]) - 1.0f) < 1e-5f);
        assert(f[0] > 0.0f && f[2] == 0.0f);

        assert(WallLimit(-1.0f) == 99.0f);
        assert(std::fabs(WallLimit(1.0f) - 0.75f) < 1e-6f);
        assert(WallLimit(0.3f) == kWallMinM);
        assert(std::fabs(FloorY(1.0f) - 1.07f) < 1e-6f);
        const float p[3] = { 1.0f, 0.0f, 0.0f }, a[3] = { 0.0f, 0.0f, 0.0f }, b[3] = { 0.0f, 2.0f, 0.0f };
        assert(std::fabs(SegmentDistance(p, a, b) - 1.0f) < 1e-6f);

        assert(SpringK(0.4f, 1.0f / 60.0f) > 0.39f && SpringK(0.4f, 1.0f / 60.0f) < 0.41f);
        assert(ApproachArm(1.0f, 0.2f, 1.0f / 60.0f) < 1.0f);
        assert(ApproachArm(0.2f, 1.0f, 1.0f / 60.0f) > 0.2f);
        const float loc[8] = { 0.0f, 0.0f, 0.0f, 0.0f, 0.0f, 0.0f, 0.0f, 1.0f };
        const float ahead[3] = { 0.0f, 0.0f, 2.0f }, behind[3] = { 0.0f, 0.0f, -2.0f };
        const float leftPt[3] = { 2.0f, 0.0f, 0.0f }, rightPt[3] = { -2.0f, 0.0f, 0.0f };
        assert(DirAround(loc, ahead) == 0 && DirAround(loc, behind) == 1);
        assert(DirAround(loc, leftPt) == 2 && DirAround(loc, rightPt) == 3);
    }

    void TestTimers()
    {
        // Before the cut point, holding is kept even after the minimum hold.
        assert(DecideHold(true, false, false, 100, 0.7f, 2000, false) == HoldDecision::Keep);
        // Control + min hold -> 1 s smoothstep.
        assert(DecideHold(true, false, false, 700, 0.7f, 600, false) == HoldDecision::BlendControl);
        assert(DecideHold(true, false, false, 700, 0.7f, 599, false) == HoldDecision::Keep);
        // The fall's lying moment has not happened yet: still hold.
        assert(DecideHold(true, false, false, 700, 0.7f, 1000, true) == HoldDecision::Keep);
        // Up / revived and dying use the abort blend.
        assert(DecideHold(false, false, false, 100, 0.7f, 700, false) == HoldDecision::BlendAbort);
        assert(DecideHold(true, true, false, 100, 0.7f, 700, false) == HoldDecision::BlendAbort);
        // A paired move on us cuts; the 8 s cap hands back even without control.
        assert(DecideHold(true, false, true, 100, 0.7f, 700, false) == HoldDecision::HardStop);
        assert(DecideHold(true, false, false, 100, 0.7f, 8001, true) == HoldDecision::BlendControl);
    }

}

int main()
{
    TestConstantsAndVariants();
    TestCandidates();
    TestTrackSampling();
    TestRayScores();
    TestBlendAndLens();
    TestClamps();
    TestTimers();
    return 0;
}
