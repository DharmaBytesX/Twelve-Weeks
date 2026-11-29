// Standalone C++17 tests for net/match/weather-core.hpp (pure blizzard rules).
// No engine / net / file / render dependency.

#include "weather-core.hpp"
#include "weather-data.hpp"

#include <cmath>
#include <cstdio>
#include <cstring>

namespace core = net::match::weather::core;

static int g_fail = 0;

static void check(bool ok, const char* what)
{
    if (!ok) {
        std::printf("FAIL: %s\n", what);
        ++g_fail;
    }
}

static bool near(float a, float b, float eps = 1e-4f)
{
    return std::fabs(a - b) <= eps;
}

static void TestWire()
{
    uint8_t m[4] = {};
    core::Encode(m, 1.0f);
    check(m[0] == 1 && m[1] == 1, "pod version and on bit");
    check(m[2] == 0x10 && m[3] == 0x27, "pod strength 10000 little endian");
    float v = -1.0f;
    check(core::Decode(m, sizeof m, v) && near(v, 1.0f), "full strength round trip");

    core::Encode(m, 0.0f);
    check(m[1] == 0 && m[2] == 0 && m[3] == 0, "clear pod");
    check(core::Decode(m, sizeof m, v) && near(v, 0.0f), "clear round trip");

    core::Encode(m, 2.0f);
    check(m[2] == 0x10 && m[3] == 0x27, "strength clamped to one");

    m[0] = 2;
    check(!core::Decode(m, sizeof m, v), "unknown version rejected");
    m[0] = 1;
    check(!core::Decode(m, 3, v), "short pod rejected");
    check(!core::Decode(nullptr, 4, v), "null pod rejected");

    const uint8_t staleOn[4] = {1, 0, 0x10, 0x27};
    check(core::Decode(staleOn, 4, v) && near(v, 0.0f), "on=0 hard clears stale u16");

    core::Encode(m, 0.12345f);
    check(core::Decode(m, 4, v) && near(v, 0.1235f, 1e-4f), "strength scaled by 10000");
}

static void TestRand()
{
    uint32_t a = 0, b = 0;
    const uint32_t x = core::Next(a, 12345);
    const uint32_t y = core::Next(a, 12345);
    check(a == y && x != y, "rng advanced");
    check(x != 0 && y != 0 && x != y, "xorshift produces distinct values");
    b = 12345;
    check(core::Next(b, 999) == x, "seed only used when rng is zero");
    check(core::Rand(a, 12345, 90, 300) >= 90 && core::Rand(a, 12345, 90, 300) <= 300,
          "rand stays in range");
}

static void TestHostSchedule()
{
    core::State s;
    bool send = false;
    const uint64_t t0 = 100000;
    const float tgt = core::HostTarget(s, t0, 12345, send);
    check(near(tgt, 0.0f), "no storm immediately");
    check(send, "first tick sends a pod");
    check(s.planned && s.t0 == t0 && s.nstorm == 0, "planned on first host tick");
    check(s.nextOn >= t0 + 90000ull && s.nextOn <= t0 + 300000ull, "first storm 90..300 s");
    check(s.nextOff >= s.nextOn + 80000ull && s.nextOff <= s.nextOn + 140000ull,
          "hold 60..120 s plus 20 s ramp");

    const uint64_t firstOff = s.nextOff;
    check(near(core::HostTarget(s, s.nextOn, 12345, send), 1.0f), "storm target on");
    check(near(core::HostTarget(s, firstOff - 1, 12345, send), 1.0f), "target holds to end");
    check(near(core::HostTarget(s, firstOff, 12345, send), 0.0f), "storm target off");
    check(s.nstorm == 1, "one storm completed");
    if (s.nextOn != 0)
        check(s.nextOn >= firstOff + 170000ull && s.nextOn <= firstOff + 380000ull,
              "second gap 150..360 s plus ramp");

    // The second storm is a 70 % roll and there can be at most two.
    core::State s2;
    uint32_t probe = 0;
    core::Next(probe, 777);
    core::Next(probe, 777);
    const uint32_t roll = core::Next(probe, 777) % 100;
    check(roll < 70, "probe seed rolls a second storm");
    core::HostTarget(s2, 0, 777, send);
    core::HostTarget(s2, s2.nextOn, 777, send);
    core::HostTarget(s2, s2.nextOff, 777, send);
    check(s2.nextOn != 0 && s2.nstorm == 1, "second storm scheduled when roll < 70");
    core::HostTarget(s2, s2.nextOff, 777, send);     // same tick again: no re-roll
    core::State s3;
    s3.planned = true;
    s3.nextOn = 500;
    s3.nextOff = 1000;
    s3.nstorm = 2;
    check(near(core::HostTarget(s3, 1000, 777, send), 0.0f) && s3.nextOn == 0,
          "no third storm");
}

static void TestClientStale()
{
    core::State s;
    check(near(core::ClientTarget(s, 5000), 0.0f), "never heard from host -> calm");
    core::Receive(s, 1000, 0.75f);
    check(near(core::ClientTarget(s, 5000), 0.75f), "fresh host target");
    check(near(core::ClientTarget(s, 11000), 0.0f), "host silent 10 s -> calm");
    core::Receive(s, 10000, 3.0f);
    check(near(s.hostTgt, 1.0f), "received strength clamped");
}

static void TestRampAndEase()
{
    core::State s;
    const float prev = core::StepEnv(s, 0, 1.0f);
    check(near(prev, 0.0f) && s.env > 0.0f && s.env < 1.0f, "ramp starts slowly");
    // 400 ms steps stay under the ext's 500 ms hitch fallback (which uses 16 ms).
    for (int i = 1; i <= 50; ++i)
        core::StepEnv(s, static_cast<uint64_t>(i) * 400, 1.0f);
    check(near(s.env, 1.0f), "50 x 0.4 s steps reach full storm in 20 s");
    for (int i = 51; i <= 100; ++i)
        core::StepEnv(s, static_cast<uint64_t>(i) * 400, 0.0f);
    check(near(s.env, 0.0f), "symmetric ramp back to calm");

    check(near(core::Ease(0.0f, false), 0.0f), "smoothstep zero at start");
    check(near(core::Ease(1.0f, false), 1.0f), "smoothstep one at end");
    check(near(core::Ease(0.5f, false), 0.5f), "smoothstep midpoint");
    check(near(core::Ease(0.25f, false), 0.15625f), "smoothstep eases the low end");
    check(near(core::Ease(0.25f, true), 0.25f), "linear opt-out keeps env");
}

static void TestLayersAndMask()
{
    check(near(core::LayerStrength(0, 1.0f, 0.0f, true), 1.0f), "outdoor blizzard full");
    check(near(core::LayerStrength(0, 1.0f, 0.6f, true), 0.4f), "gated by indoor weight");
    check(near(core::LayerStrength(0, 1.0f, 0.6f, false), 1.0f), "no gate -> full indoors");
    check(near(core::LayerStrength(2, 1.0f, 1.0f, true), 1.0f), "cloth wind never scales");
    check(near(core::LayerStrength(3, 1.0f, 0.0f, false), 0.0f), "bad layer is zero");
    check(core::LayerOn(core::kDefaultMask, 0) && core::LayerOn(core::kDefaultMask, 2),
          "default mask has all three layers");
    check(!core::LayerOn(1, 1) && core::LayerOn(3, 1), "file mask selects layers");
}

static void TestBeds()
{
    core::BedState b;
    check(core::UpdateBeds(b, 0.02f) == 0, "below middle threshold -> none");
    check(core::UpdateBeds(b, 0.03f) == 1, "middle wind on at 0.03");
    check(core::UpdateBeds(b, 0.06f) == 3, "blizzard on at 0.06");
    check(core::UpdateBeds(b, 0.05f) == 0, "falling below 0.30 clears both beds");
    check(core::UpdateBeds(b, 0.02f) == 0, "still below thresholds on the way down");
}

static void TestDoorShift()
{
    check(!core::ShiftNeeded(0.0f, 0.0f), "no shift needed when both zero");
    check(!core::ShiftNeeded(0.01f, 0.0f), "tiny move ignored");
    check(core::ShiftNeeded(0.1f, 0.0f), "0.1 m move rewrites keys");
    check(core::ShiftNeeded(0.0f, 0.1f), "return to zero rewrites keys");
    check(!core::ShiftNeeded(0.11f, 0.1f), "within 0.05 m is stable");

    check(near(core::SlewDoor(0.0f, 4.0f, 0.016f, true), 4.0f), "camera jump snaps");
    check(near(core::SlewDoor(0.0f, 4.0f, 0.3f, false), 4.0f), "hitch snaps");
    check(near(core::SlewDoor(0.0f, 4.0f, 0.016f, false), 12.0f * 0.016f), "slew capped at 12 m/s");
    check(near(core::SlewDoor(9.0f, 1.0f, 0.016f, false), 9.0f - 12.0f * 0.016f),
          "slew symmetric downwards");
}

static void TestFrameDtAndStepDoor()
{
    check(near(core::FrameDt(1000, 900, false), 0.016f), "no stamp -> 16 ms fallback");
    check(near(core::FrameDt(1000, 900, true), 0.1f), "normal 100 ms frame");
    check(near(core::FrameDt(1000, 400, true), 0.016f), "500 ms+ hitch -> 16 ms");
    check(near(core::FrameDt(900, 1000, true), 0.016f), "backwards clock -> 16 ms");

    core::State s;
    check(near(core::StepDoor(s, 4.0f, 0.016f), 12.0f * 0.016f), "door slews at 12 m/s");
    check(!s.camJump, "jump flag consumed by the slew");
    core::NoteCameraJump(s);
    check(s.camJump, "producer arms the jump");
    check(near(core::StepDoor(s, 9.0f, 0.016f), 9.0f), "jump snaps to target");
    check(!s.camJump, "jump is one-shot");
    core::NoteCameraJump(s);
    core::StepDoor(s, 1.0f, 0.3f);
    check(!s.camJump, "hitch also consumes the jump");
    check(near(s.door, 1.0f), "hitch snaps to target");
}

static void TestOpeningsAndDoorDistance()
{
    core::State s;
    const float cam[3] = { 0.0f, 0.0f, 0.0f };
    check(near(core::DoorDistance(s, cam), 0.0f), "no openings -> open air");

    const float bad[6] = { 2.0f, 0.0f, 0.0f, 1.0f, 1.0f, 1.0f };
    check(!core::AddOpening(s, bad), "lo > hi rejected");
    const float nanBox[6] = { 0.0f, 0.0f, 0.0f, 1.0f, 1.0f,
                              std::nanf("") };
    check(!core::AddOpening(s, nanBox), "non-finite box rejected");
    check(!core::AddOpening(s, nullptr), "null box rejected");

    // Doorway plane x in [4,5], y in [-1,1], z in [-1,1] (min xyz, max xyz).
    const float doorA[6] = { 4.0f, -1.0f, -1.0f, 5.0f, 1.0f, 1.0f };
    check(core::AddOpening(s, doorA), "one opening registered");
    check(near(core::DoorDistance(s, cam), 4.0f), "distance to the AABB face");
    const float inside[3] = { 4.5f, 0.0f, 0.0f };
    check(near(core::DoorDistance(s, inside), 0.0f), "camera in doorway -> no shift");
    const float offset[3] = { 4.0f, 3.0f, 4.0f };
    check(near(core::DoorDistance(s, offset), std::sqrt(13.0f)),
          "axis overshoots combined (2 m + 3 m)");

    // A nearer opening wins regardless of registration order.
    const float doorB[6] = { 1.0f, -1.0f, -1.0f, 2.0f, 1.0f, 1.0f };
    check(core::AddOpening(s, doorB), "second opening registered");
    check(near(core::DoorDistance(s, cam), 1.0f), "nearest opening wins");
    check(near(core::DoorDistance(s, nullptr), 0.0f), "null camera is zero");

    core::State full;
    const float tiny[6] = { 0.0f, 0.0f, 0.0f, 1.0f, 1.0f, 1.0f };
    for (int i = 0; i < core::kMaxOpenings; ++i)
        check(core::AddOpening(full, tiny), "opening accepted");
    check(!core::AddOpening(full, tiny), "bounded registry refuses overflow");
    core::ClearOpenings(full);
    check(full.nOpenings == 0, "clear empties the registry");
    check(near(core::DoorDistance(full, cam), 0.0f), "cleared registry -> open air");

    core::SetInside(s, true);
    check(s.camInside, "interior test producer");
    core::SetInside(s, false);
    check(!s.camInside, "interior test cleared");
}

static void TestVolumesAndSpBox()
{
    // A synthetic convex box: x in [0,1], y in [0,2], z in [0,3].
    core::Volume v;
    v.nface = 6;
    v.face[0][0] = 1.0f;  v.face[0][3] = 1.0f;
    v.face[1][0] = -1.0f; v.face[1][3] = 0.0f;
    v.face[2][1] = 1.0f;  v.face[2][3] = 2.0f;
    v.face[3][1] = -1.0f; v.face[3][3] = 0.0f;
    v.face[4][2] = 1.0f;  v.face[4][3] = 3.0f;
    v.face[5][2] = -1.0f; v.face[5][3] = 0.0f;
    const float inside[3] = { 0.5f, 1.0f, 1.5f };
    const float outside[3] = { 2.0f, 1.0f, 1.5f };
    check(core::InVolume(v, inside), "camera inside SP interior volume");
    check(!core::InVolume(v, outside), "camera outside SP interior volume");
    check(core::InsideVolumes(&v, 1, inside), "inside any volume -> inside");
    check(!core::InsideVolumes(&v, 1, outside), "no volume hit -> outside");
    check(!core::InsideVolumes(nullptr, 1, inside), "null volumes -> outside");
    check(!core::InsideVolumes(&v, 1, nullptr), "null camera -> outside");
    v.nface = 0;
    check(!core::InVolume(v, inside), "empty volume never hits");

    const float sp[6] = { -501.4f, -501.0f, 17.8f, 20.6f, 255.7f, 260.7f };
    const core::Opening o = core::FromSpBox(sp);
    check(near(o.box[0], -501.4f) && near(o.box[1], 17.8f)
          && near(o.box[2], 255.7f) && near(o.box[3], -501.0f)
          && near(o.box[4], 20.6f) && near(o.box[5], 260.7f),
          "SplOpen x0 x1 y0 y1 z0 z1 -> min xyz / max xyz");
    const core::Opening empty = core::FromSpBox(nullptr);
    check(near(empty.box[0], 0.0f) && near(empty.box[5], 0.0f),
          "null SplBox is an empty AABB");
}

static void TestGeneratedData()
{
    namespace data = net::match::weather::data;
#if defined(TO1_WEATHER_SP_LEGACY)
    check(data::Count() > 0, "generated sp_lighting table present");
    check(data::Level(0) && std::strstr(data::Level(0), "supermarket") != nullptr,
          "generated level is the winter map pack");
    core::Opening openings[core::kMaxOpenings];
    const int nOpen = data::Openings(0, openings, core::kMaxOpenings);
    check(nOpen == SPL_NOPEN, "all generated openings copied");
    check(near(openings[0].box[0], -501.4f) && near(openings[0].box[1], 17.8f)
          && near(openings[0].box[2], 255.7f),
          "generated first opening converted to min xyz");
    const char* holds[16] = {};
    const int nHold = data::Holds(0, holds, 16);
    check(nHold == SPL_NHOLD, "all generated wind holds copied");
    check(holds[0] && std::strstr(holds[0], "supermarket") != nullptr,
          "generated hold symbol copied");
    core::Volume vols[core::kMaxVolumes];
    const int nVol = data::Volumes(0, vols, core::kMaxVolumes);
    check(nVol > 0 && nVol <= g_spl[0].nvol, "generated interior volumes copied");
    check(vols[0].nface > 0 && vols[0].nface <= core::kMaxFaces,
          "volume face count bounded");
    check(data::Openings(-1, openings, core::kMaxOpenings) == 0,
          "bad map index -> no openings");
#else
    check(data::Count() == 0, "baseline build has no generated SP data");
    check(data::Level(0) == nullptr, "no generated level");
    check(data::Volumes(0, nullptr, 0) == 0, "no generated volumes");
#endif
}

static void TestDirPin()
{
    core::State s;
    check(core::DirPinDue(s, 1000), "first pin is due immediately");
    core::DirPinDone(s, 1000);
    check(!core::DirPinDue(s, 2999), "not due before 2 s");
    check(core::DirPinDue(s, 3000), "due at 2 s");
    core::DirPinDone(s, 3000);
    check(core::DirPinDue(s, 70000), "still due after a long hitch");

    check(near(core::kDirXVal, 1.0f) && near(core::kDirZVal, 0.0f),
          "pin values are (1,0)");
    check(std::strcmp(core::kDirSymbols[0], "*pat-rs-pat-forest-blizzard*") == 0,
          "blizzard symbol pinned first");
}

static void TestBedHooks()
{
    check(core::BedClass(nullptr) == 0, "null region is not a bed");
    check(core::BedClass("env-pat-ride-middle-ext") == 1, "middle region class 1");
    check(core::BedClass("amb-pat-ride-middle-wind-bleed-01") == 1,
          "middle prefix match");
    check(core::BedClass("env-pat-ride-blizzard-ext") == 2, "blizzard region class 2");
    check(core::BedClass("env-pat-ride-middle-extra") == 1,
          "prefix match accepts suffixes");
    check(core::BedClass("pat-rs-pat-forest") == 0, "unrelated region untouched");

    bool none[2] = { false, false };
    bool middle[2] = { true, false };
    bool both[2] = { true, true };
    check(core::GateAnswer(1, false, 0, none) == 1, "engine answer always wins");
    check(core::GateAnswer(0, false, 1, middle) == 0, "weather not live -> engine answer");
    check(core::GateAnswer(0, true, 0, none) == 0, "non-bed never forced");
    check(core::GateAnswer(0, true, 1, middle) == 1, "live middle bed forced on");
    check(core::GateAnswer(0, true, 2, middle) == 0, "blizzard switch off -> unchanged");
    check(core::GateAnswer(0, true, 2, both) == 1, "live blizzard bed forced on");

    check(near(core::FadeSeconds(1, 0.5f), core::kStormFadeS), "class bed uses storm fade");
    check(near(core::FadeSeconds(2, 0.89f), core::kStormFadeS), "below 0.9 -> storm fade");
    check(near(core::FadeSeconds(2, 0.9f), core::kFadeS), "at 0.9 -> door fade");
    check(near(core::FadeSeconds(0, 0.1f), core::kFadeS), "non-bed uses door fade");
    check(core::KillAtMs(1000, core::kFadeS) == 1000 + 1500 + 150,
          "kill is fade + 0.15 s");
    check(core::KillAtMs(0, core::kStormFadeS) == 6150, "storm fade kill stamp");
}

int main()
{
    TestWire();
    TestRand();
    TestHostSchedule();
    TestClientStale();
    TestRampAndEase();
    TestLayersAndMask();
    TestBeds();
    TestDoorShift();
    TestFrameDtAndStepDoor();
    TestOpeningsAndDoorDistance();
    TestVolumesAndSpBox();
    TestGeneratedData();
    TestDirPin();
    TestBedHooks();

    if (g_fail) {
        std::printf("weather_core_test: %d failure(s)\n", g_fail);
        return 1;
    }
    std::printf("weather_core_test: all checks passed\n");
    return 0;
}
