// Standalone pure-rule tests for net/audio/shivsting-core.hpp.
// g++ -std=c++17 -Wall -Wextra -Werror -pedantic -I mod/src
//     -I mod/src/net/audio mod/tests/shivsting_core_test.cpp
//     -o /tmp/opencode/shivsting_core_test && /tmp/opencode/shivsting_core_test

#include "shivsting-core.hpp"

#include <cassert>
#include <cstring>

using namespace net::audio::shivsting::core;

namespace {

    void TestConstants()
    {
        assert(kLevel == 0.9f);
        assert(kDedupeMs == 2500);
        assert(kDrumLevel == 0.75f);
        assert(kDrumFadeMs == 350);
        assert(kDrumHoldMs == 4000);
        assert(kMatchLeaveFadeMs == 60);
        assert(std::strcmp(kMusicPlaylist, "music-playlist-rogue-player-death") == 0);
        assert(std::strcmp(kAlertNeedle, "stealth-back") == 0);
        assert(std::strcmp(kNoStingFlag, "t2r-no-shiv-sting.txt") == 0);
        assert(std::strcmp(kNoMusicFlag, "t2r-no-shiv-music.txt") == 0);
    }

    void TestDedupeHoldFade()
    {
        assert(!Dedupe(1000, 0));
        assert(Dedupe(3499, 1000));
        assert(!Dedupe(3500, 1000));
        assert(!Dedupe(500, 1000));
        assert(HoldUntil(1000) == 5000);
        assert(DrumFadeMs(0) == 0);
        assert(DrumFadeMs(-1) == -1);
        assert(DrumFadeMs(40) == 350);
        assert(DrumFadeMs(349) == 350);
        assert(DrumFadeMs(350) == 350);
        assert(DrumFadeMs(400) == 400);
    }

    void TestGainsAndAlert()
    {
        assert(StingGain(1.0f) == 0.9f);
        assert(DrumGain(1.0f) == 0.75f);
        assert(StingGain(0.0f) == 0.0f);
        assert(DrumGain(-1.0f) == 0.0f);
        assert(BackAlert("shiv-stealth-back-left", false));
        assert(!BackAlert("shiv-stealth-back-left", true));
        assert(!BackAlert("shiv-front", false));
        assert(!BackAlert(nullptr, false));
    }

    void TestPickNoRepeat()
    {
        assert(Pick(1, 0, 0, -1) == 0);
        assert(Pick(0, 0, 0, -1) == 0);
        for (uint32_t r0 = 0; r0 < 6; ++r0) {
            for (uint32_t r1 = 0; r1 < 4; ++r1) {
                for (int prev = 0; prev < 3; ++prev) {
                    const int p = Pick(3, r0, r1, prev);
                    assert(p >= 0 && p < 3);
                    assert(p != prev);
                }
            }
        }
        assert(Pick(3, 0, 0, -1) == 0);
        assert(Pick(3, 0, 0, 0) == 1);
        assert(Pick(3, 2, 0, 2) == 0);
    }

    void TestRemainingMs()
    {
        assert(RemainingMs(1500, 1000, 44100, 44100) == 500);
        assert(RemainingMs(3000, 1000, 44100, 44100) == 0);
        assert(RemainingMs(2000, 1000, 44100, 22050) == 1000);
        assert(RemainingMs(2000, 1000, 44100, 0) == 0);
        assert(RemainingMs(1000, 1000, 0, 44100) == 0);
    }

    void TestStartDecisions()
    {
        const MusicStartDecision music = MusicStart(1000, 0, true, true, 1.0f);
        assert(music.start && music.cutMusic && music.cutOld);
        assert(!music.deduped && !music.notInPlay && !music.noVolume);
        assert(music.holdUntil == 5000);
        assert(music.gain == 0.75f);

        const MusicStartDecision md = MusicStart(2000, 100, true, true, 1.0f);
        assert(md.deduped && !md.start && !md.cutMusic && !md.cutOld);
        const MusicStartDecision mn = MusicStart(2000, 0, false, true, 1.0f);
        assert(mn.notInPlay && !mn.start);
        const MusicStartDecision mv = MusicStart(2000, 0, true, true, 0.0f);
        assert(mv.start && mv.cutMusic && mv.noVolume && !mv.cutOld);

        const StingStartDecision sting = StingStart(
            1000, 0, true, "shiv-stealth-back", false, true, 1.0f);
        assert(sting.start && sting.alert && sting.cutStun && sting.cutOld);
        assert(!sting.deduped && !sting.notInPlay && !sting.noVolume);
        assert(sting.gain == 0.9f);

        const StingStartDecision sd = StingStart(
            2000, 100, true, "shiv-stealth-back", false, true, 1.0f);
        assert(sd.deduped && !sd.start && !sd.alert && !sd.cutStun);
        const StingStartDecision sn = StingStart(
            2000, 0, false, "shiv-stealth-back", false, true, 1.0f);
        assert(sn.notInPlay && !sn.start);
        const StingStartDecision ss = StingStart(
            2000, 0, true, "shiv-stealth-back", true, true, 1.0f);
        assert(ss.start && !ss.alert && ss.cutStun);
        const StingStartDecision sv = StingStart(
            2000, 0, true, "shiv-front", false, true, 0.0f);
        assert(sv.start && sv.noVolume && !sv.cutOld && !sv.alert);
    }

    void TestCueTick()
    {
        const CueTickDecision none = CueTick(true, true);
        assert(!none.forget && !none.cut && none.fadeMs == 0);
        const CueTickDecision done = CueTick(false, true);
        assert(done.forget && !done.cut);
        const CueTickDecision left = CueTick(true, false);
        assert(!left.forget && left.cut && left.fadeMs == 60);
    }

}

int main()
{
    TestConstants();
    TestDedupeHoldFade();
    TestGainsAndAlert();
    TestPickNoRepeat();
    TestRemainingMs();
    TestStartDecisions();
    TestCueTick();
    return 0;
}
