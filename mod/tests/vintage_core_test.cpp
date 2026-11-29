// Standalone pure-rule tests for net/audio/vintage-core.hpp.
// g++ -std=c++17 -Wall -Wextra -Werror -pedantic -I mod/src -I mod/src/net/audio
//     mod/tests/vintage_core_test.cpp -o /tmp/opencode/vintage_core_test
//     && /tmp/opencode/vintage_core_test

#include "vintage-core.hpp"

#include <cassert>
#include <cstring>

using namespace net::audio::vintage::core;

namespace {

    struct PcmFile {
        std::array<uint8_t, 20 + 8 * 2 + 32> b{};
        PcmFile(bool valid = true)
        {
            std::memcpy(b.data(), kPcmMagic, sizeof kPcmMagic);
            auto put = [&](size_t at, uint32_t v) {
                for (int i = 0; i < 4; ++i) b[at + i] = static_cast<uint8_t>(v >> (8 * i));
            };
            put(8, valid ? 1u : 2u);
            put(12, 44100u);
            put(16, 2u);
            put(20, 0u); put(24, 8u);
            put(28, 8u); put(32, 8u);
        }
    };

    void TestConstants()
    {
        assert(kWaveOwn == 0 && kWaveOther == 1 && kWaveCount == 2);
        assert(kDefaultGainOwn == 1.0f && kDefaultGainOther == 1.2f);
        assert(kShotNearM == 15.0f && kShotFarM == 150.0f);
        assert(kPcmRateMin == 8000u);
        assert(kPcmRateMax == 96000u && kPcmWaveMax == 63u);
        assert(kBoltLevels == 3 && kBoltCycles[0] == 0.95f);
    }

    void TestPcm()
    {
        PcmFile good;
        PcmView v;
        assert(ParsePcm(good.b.data(), good.b.size(), v) == PcmStatus::Ok);
        assert(v.rate == 44100 && v.count == 2 && v.sampleFrames == 16);
        assert(v.offset[0] == 0 && v.length[0] == 8);
        assert(v.offset[1] == 8 && v.length[1] == 8);

        PcmFile badVersion(false);
        assert(ParsePcm(badVersion.b.data(), badVersion.b.size(), v) == PcmStatus::Invalid);
        PcmFile badMagic;
        badMagic.b[0] = 'X';
        assert(ParsePcm(badMagic.b.data(), badMagic.b.size(), v) == PcmStatus::Invalid);
        assert(ParsePcm(nullptr, good.b.size(), v) == PcmStatus::Invalid);
        assert(ParsePcm(good.b.data(), 36, v) == PcmStatus::Invalid);
        assert(ParsePcm(good.b.data(), 30, v) == PcmStatus::Invalid);
        PcmFile badRate;
        badRate.b[14] = 0x01;
        assert(ParsePcm(badRate.b.data(), badRate.b.size(), v) == PcmStatus::Invalid);
        PcmFile badCount;
        badCount.b[16] = 1;
        assert(ParsePcm(badCount.b.data(), badCount.b.size(), v) == PcmStatus::Invalid);
        PcmFile badWave;
        badWave.b[24] = 32;                    // length beyond the payload
        assert(ParsePcm(badWave.b.data(), badWave.b.size(), v) == PcmStatus::Invalid);

        assert(GainValid(0.0f) && GainValid(4.0f) && GainValid(kDefaultGainOwn));
        assert(!GainValid(-0.1f) && !GainValid(4.1f));
        assert(!GainValid(std::nanf("")));
    }

    void TestOwn()
    {
        const uint64_t vid = 0x1234;
        OwnState s;
        assert(!SampleOwn(s, vid, 8, vid).fire);   // first sighting only arms the clip
        assert(SampleOwn(s, vid, 7, vid).fire);
        assert(s.clip == 7);
        assert(SampleOwn(s, vid, 6, vid).fire);
        assert(!SampleOwn(s, vid, 9, vid).fire);   // reload / clip increase
        assert(!SampleOwn(s, 0x999, 6, vid).fire);
        assert(s.clip == -1 && s.weapon == 0x999);
        assert(!SampleOwn(s, vid, 4, vid).fire);   // weapon swap clears the old clip
    }

    void TestPeer()
    {
        const uint64_t vid = 0x1234;
        PeerState s;
        PeerSample p;
        p.present = p.spawned = p.hasState = true;
        p.weaponId = vid;
        p.handle = 0x55;
        p.isFiring = 1;
        assert(SamplePeer(s, 0, p, vid).fire);
        assert(!SamplePeer(s, 0, p, vid).fire);     // falling edge only

        PeerState s2;
        p.isFiring = 1;
        assert(SamplePeer(s2, 1, p, vid).fire);
        p.deadHere = true;
        assert(!SamplePeer(s2, 1, p, vid).fire);
        assert(s2.was[1] == 1);
        p.deadHere = false;
        assert(!SamplePeer(s2, 1, p, vid).fire);
        p.isFiring = 0;
        assert(!SamplePeer(s2, 1, p, vid).fire);
        assert(s2.was[1] == 0);
        p.isFiring = 1;
        assert(SamplePeer(s2, 1, p, vid).fire);

        PeerState s3;
        p.handle = 0;
        assert(!SamplePeer(s3, 2, p, vid).fire);
        p.handle = 0x55;
        p.weaponId = 0x999;
        assert(!SamplePeer(s3, 2, p, vid).fire);
        p.dead = true;
        assert(!SamplePeer(s3, 2, p, vid).fire);
        assert(!SamplePeer(s3, 8, p, vid).fire);   // invalid slot inert
    }

    void TestBolt()
    {
        const float good[3] = { 0.9f, 0.8f, 0.7f };
        const float partial[3] = { 0.9f, 0.1f, 0.7f };
        assert(BoltCycleFor(0, nullptr) == 0.95f);
        assert(BoltCycleFor(2, nullptr) == 0.75f);
        assert(BoltCycleFor(1, good) == 0.8f);
        assert(BoltCycleFor(1, partial) == 0.85f);
        assert(BoltCycleFor(5, good) == 0.95f);

        uint64_t carrier[2 * kBoltLevels] = {
            11, 12, 13,
            21, 22, 23
        };
        assert(BoltRowFor(carrier, 2, 21) == 1);
        assert(BoltRowFor(carrier, 2, 99) == -1);
        assert(BoltClipFor(carrier, 2, 1, 2) == 23);
        assert(BoltClipFor(carrier, 2, 1, 3) == 0);
        assert(BoltAnswerAllowed(1, 2, true, true, false, true));
        assert(!BoltAnswerAllowed(0, 2, true, true, false, true));
        assert(!BoltAnswerAllowed(3, 2, true, true, false, true));
        assert(!BoltAnswerAllowed(1, 0, true, true, false, true));
        assert(!BoltAnswerAllowed(1, 2, false, true, false, true));
        assert(!BoltAnswerAllowed(1, 2, true, true, true, true));
        assert(!BoltAnswerAllowed(1, 2, true, true, false, false));
    }

}

int main()
{
    TestConstants();
    TestPcm();
    TestOwn();
    TestPeer();
    TestBolt();
    return 0;
}
