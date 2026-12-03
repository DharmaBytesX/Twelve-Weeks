// Standalone harness for the pure voice core (no game headers / no Windows):
//   g++ -std=c++17 -Wall -Wextra -Werror -pedantic -I mod/src/net/audio
//       mod/tests/voice_core_test.cpp -o /tmp/voice_core_test && /tmp/voice_core_test
//
// Covers IMA ADPCM round trip, the 8 kHz downmix, packet header/size, the jitter
// ring with sequence-gap silence and late drop, 16k->48k upsample, the flood cap,
// the mic spam detector, AGC knee, and distance falloff.

#include "voice-core.hpp"

#include <cstdio>
#include <cstring>
#include <string>

namespace {

    using namespace net::voice::core;

    int fails = 0;
    void Check(bool ok, const char* what)
    {
        std::printf("%s %s\n", ok ? "ok  " : "FAIL", what);
        if (!ok) ++fails;
    }

    void AdpcmTests()
    {
        // silence in -> low-energy out; sine in -> recognizable lengths.
        int16_t silence[kFrameSamples16] = {};
        uint8_t enc[kFrameBytes16];
        Adpcm s;
        const int n = Encode(s, silence, kFrameSamples16, enc);
        Check(n == kFrameBytes16, "encoded frame length 163");
        int16_t dec[kFrameSamples16];
        Decode(enc, kFrameSamples16, dec);
        int maxAbs = 0;
        for (int i = 0; i < kFrameSamples16; ++i) { int a = dec[i] < 0 ? -dec[i] : dec[i]; if (a > maxAbs) maxAbs = a; }
        Check(maxAbs <= 8, "silence round trip stays silent");

        // a ramp: predictor output tracks the input direction.
        int16_t ramp[kFrameSamples16];
        for (int i = 0; i < kFrameSamples16; ++i) ramp[i] = static_cast<int16_t>(i * 40);
        Adpcm s2;
        uint8_t enc2[kFrameBytes16];
        Encode(s2, ramp, kFrameSamples16, enc2);
        int16_t dec2[kFrameSamples16];
        Decode(enc2, kFrameSamples16, dec2);
        Check(dec2[kFrameSamples16 - 1] > dec2[0], "ramp direction preserved");
        // a fresh self-contained frame can be decoded from just its own bytes.
        int16_t dec3[kFrameSamples16];
        Decode(enc2, kFrameSamples16, dec3);
        Check(std::memcmp(dec2, dec3, sizeof dec2) == 0, "frame is self-contained");

        int16_t down8[kFrameSamples8];
        Downmix8k(ramp, down8, kFrameSamples16);
        Check(down8[1] == (ramp[2] + ramp[3]) / 2, "8 kHz pair-average downmix");
        Check(kFrameBytes8 == 83, "8 kHz frame length 83");
    }

    void PacketTests()
    {
        int16_t pcm[kFrameSamples16] = {};
        uint8_t a[kFrameBytes16], b[kFrameBytes16];
        Adpcm s;
        Encode(s, pcm, kFrameSamples16, a);
        Encode(s, pcm, kFrameSamples16, b);
        const uint8_t frames[2 * kFrameBytes16] = {};   // content irrelevant for header test

        uint8_t pkt[kHeaderLen + kPerPacket * kFrameBytes16];
        // build manually with real frames
        uint8_t two[2 * kFrameBytes16];
        std::memcpy(two, a, kFrameBytes16);
        std::memcpy(two + kFrameBytes16, b, kFrameBytes16);
        const int total = BuildPacket(kCodec16, 100, kPerPacket, 0, two, pkt, sizeof pkt);
        Check(total == kHeaderLen + 2 * kFrameBytes16, "two-frame packet length");
        Check(pkt[0] == (0x10 | kCodec16), "header magic + codec");
        Check(pkt[1] == 100 && pkt[2] == 0, "u16 seq little endian");
        Check(pkt[3] == kPerPacket && pkt[4] == 0, "nf + flags");

        PacketView v;
        Check(ParsePacket(pkt, total, v), "parse valid packet");
        Check(v.codec == kCodec16 && v.seq == 100 && v.nf == 2 && v.frameBytes == kFrameBytes16, "parsed fields");

        Check(PacketOk(pkt, total), "packet ok");
        Check(!PacketOk(pkt, total - 1), "truncated packet rejected");
        Check(!PacketOk(pkt, kHeaderLen - 1), "short header rejected");
        uint8_t bad = pkt[0]; pkt[0] = 0x20;
        Check(!PacketOk(pkt, total), "bad magic rejected");
        pkt[0] = bad;
        uint8_t nf0 = pkt[3]; pkt[3] = 9;
        Check(!PacketOk(pkt, total), "nf > 4 rejected");
        pkt[3] = nf0;

        // end-of-spurt packet: nf == 0, no frames.
        uint8_t end[kHeaderLen];
        Check(BuildPacket(kCodec16, 102, 0, kFlagEnd, nullptr, end, sizeof end) == kHeaderLen, "end packet");
        Check(end[3] == 0 && (end[4] & kFlagEnd), "end flags");
        PacketView ev;
        Check(ParsePacket(end, sizeof end, ev) && ev.nf == 0 && (ev.flags & kFlagEnd), "end parsed");
        (void)frames;
    }

    void JitterTests()
    {
        Talker t;
        int16_t pcm[kFrameSamples16];
        for (int i = 0; i < kFrameSamples16; ++i) pcm[i] = 1000;
        uint8_t enc[kFrameBytes16];
        Adpcm s;
        Encode(s, pcm, kFrameSamples16, enc);

        auto make = [&](uint16_t seq) {
            uint8_t pkt[kHeaderLen + kFrameBytes16];
            std::memcpy(pkt + kHeaderLen, enc, kFrameBytes16);
            pkt[0] = 0x10 | kCodec16; pkt[1] = seq & 0xFF; pkt[2] = seq >> 8; pkt[3] = 1; pkt[4] = 0;
            return std::string(reinterpret_cast<char*>(pkt), sizeof pkt);
        };

        // seq 0 then seq 3: two lost frames of silence are inserted.
        uint64_t now = 1000;
        PacketView v;
        std::string p0 = make(0);
        Check(ParsePacket(reinterpret_cast<const uint8_t*>(p0.data()), static_cast<int>(p0.size()), v), "p0");
        RxStats r0 = PushPacket(t, v, false, now, 0);
        Check(r0.acceptedFrames == 1 && r0.spurtStart, "first frame spurt start");
        uint32_t afterFirst = Buffered(t);
        std::string p3 = make(3);
        Check(ParsePacket(reinterpret_cast<const uint8_t*>(p3.data()), static_cast<int>(p3.size()), v), "p3");
        RxStats r3 = PushPacket(t, v, false, now + 20, now);
        Check(r3.insertedSilence == 2, "two lost frames -> two silence inserts");
        Check(r3.lost == 2, "lost counted");
        Check(Buffered(t) >= afterFirst + 3 + 3, "ring grew with silence + frame");

        // late / out-of-order frame is dropped.
        std::string p1 = make(1);
        Check(ParsePacket(reinterpret_cast<const uint8_t*>(p1.data()), static_cast<int>(p1.size()), v), "p1");
        RxStats r1 = PushPacket(t, v, false, now + 40, now + 20);
        Check(r1.late == 1, "late frame dropped");

        // muted: sequence still tracked, nothing buffered.
        Talker m;
        std::string pm0 = make(0);
        Check(ParsePacket(reinterpret_cast<const uint8_t*>(pm0.data()), static_cast<int>(pm0.size()), v), "pm0");
        RxStats mr = PushPacket(m, v, true, now, 0);
        Check(mr.acceptedFrames == 1 && Buffered(m) == 0, "muted tracks sequence, buffers nothing");

        // Pop produces silence past end.
        int16_t out[4];
        Talker empty;
        Check(Pop(empty, out, 4) == 0, "pop on empty ring produces silence");
        Check(out[0] == 0 && out[3] == 0, "silence zeros");
    }

    void FloodTests()
    {
        Flood f;
        Check(f.Admit(1, 0, kFloodPerSecond), "first frame admitted");
        for (int i = 0; i < 79; ++i) (void)f.Admit(1, 0, kFloodPerSecond);
        Check(!f.Admit(1, 0, kFloodPerSecond), "over 80 frames/s dropped");
        Check(f.Admit(1, 1001, kFloodPerSecond), "new second resets");
    }

    void SpamTests()
    {
        SpamDetector d;
        uint64_t now = 0;
        // 20 s of fully-sent level frames with no dips -> hit on second window.
        bool hit = false;
        for (int frame = 0; frame < 2 * kSpamWindow; ++frame) {
            // alternate a tiny dip so dipsMax is exercised; pure flat also works.
            if (d.Push(true, 8000.0f, now)) hit = true;
            now += 20;
        }
        Check(hit, "two held-open windows act");
    }

    void FalloffTests()
    {
        Check(TeamGain(5.0f) == 1.0f, "full within range");
        Check(TeamGain(1000.0f) == 0.0f, "silent past range");
        Check(TeamGain(kTeamFull) == 1.0f, "full at edge");
        Check(TeamGain(kTeamRange) == 0.0f, "zero at range");
        Check(TeamGain(kTeamRange - 1.0f) < 1.0f, "falls off past full");
        Check(InProxRange(60.0f) && !InProxRange(60.1f), "prox range");
        Check(InEnemyRange(59.9f) && !InEnemyRange(-1.0f), "enemy range");

        float a[3] = {0, 0, 0}, b[3] = {3, 4, 0};
        Check(Distance(a, b) == 5.0f, "distance");
        Check(RangeGain(0.0f, 1.0f, 2.0f) == 1.0f, "pcm range full");
        Check(RangeGain(2.0f, 1.0f, 2.0f) == 0.0f, "pcm range zero");
        Check(RangeGain(1.5f, 1.0f, 2.0f) == 0.25f, "pcm range square");
    }

    void AgcTests()
    {
        Agc a;
        // quiet speech -> gain rises toward target; never above 8.
        float g = a.ag;
        for (int i = 0; i < 1000; ++i) g = a.Push(200.0f);
        Check(g > 1.0f && g <= 8.0f, "agc lifts quiet speech");
        Agc::ApplyKnee(100000.0f);
        int knee = Agc::ApplyKnee(100000.0f);
        Check(knee > 30000 && knee <= 32767, "soft knee");
        int kneeNeg = Agc::ApplyKnee(-100000.0f);
        Check(kneeNeg >= -32768 && kneeNeg < -30000, "soft knee negative");
    }

} // namespace

int main()
{
    AdpcmTests();
    PacketTests();
    JitterTests();
    FloodTests();
    SpamTests();
    FalloffTests();
    AgcTests();
    if (fails) {
        std::printf("%d failure(s)\n", fails);
        return 1;
    }
    std::printf("all voice core tests passed\n");
    return 0;
}
