#pragma once

// Pure rules of tools/ext/voice.c: IMA ADPCM (16 kHz 163 B / 8 kHz 83 B self-contained
// 20 ms frames), the voice packet header, the per-talker jitter ring with 16k->48k linear
// upsample and sequence-gap silence, the per-slot flood cap, the 2-frame packet builder,
// the mic spam detector, and the team / proximity distance falloff. No engine, socket,
// waveIn or clock of its own. The native owner (voice.cpp) supplies capture, transport
// (netdirect kind 4 / MSG_VOICE 0xD0) and output through engine::pcm. Playback through a
// streaming engine callback (voice.c's external-tone grain + patched sfx-info) has no
// native seam; see PHASE1.md. Tests: mod/tests/voice_core_test.cpp.

#include <cmath>
#include <cstdint>
#include <cstring>

namespace net::voice::core {

    // ext MSG_VOICE + wire (voice.c).
    constexpr uint8_t  kMsgVoice      = 0xD0;
    constexpr int      kRateIn        = 16000;
    constexpr int      kFrameSamples16 = 320;     // 20 ms at 16 kHz
    constexpr int      kFrameSamples8  = 160;     // 20 ms at 8 kHz
    constexpr int      kFrameBytes16   = 3 + kFrameSamples16 / 2;   // 163
    constexpr int      kFrameBytes8    = 3 + kFrameSamples8 / 2;    // 83
    constexpr int      kPerPacket      = 2;       // two 20 ms frames per packet
    constexpr int      kHeaderLen      = 5;       // [0x10|codec][u16 seq][u8 nf][u8 flags]
    constexpr uint8_t  kCodec16        = 1;
    constexpr uint8_t  kCodec8         = 2;
    constexpr uint8_t  kFlagEnd        = 1;
    constexpr int      kMaxPacketFrames = 4;
    constexpr int      kRing          = 48000;    // per talker, 1 s at 48 kHz
    constexpr int      kOutSamples    = 960;      // 20 ms at 48 kHz
    constexpr uint64_t kHangMs        = 400;
    constexpr float    kProxSend      = 60.0f;    // metres
    constexpr float    kEnemyRange    = kProxSend;
    constexpr int      kFloodPerSecond = 80;      // frames, match path
    constexpr int      kFloodLobbyPerSecond = 40; // packets, lobby helper
    constexpr int      kMaxTxQueue    = 64;
    constexpr int      kMaxPeers      = 16;

    // teammate falloff defaults (t2r-voice.txt teamfull=/teamexp=/teamrange=)
    constexpr float kTeamFull  = 10.0f;
    constexpr float kTeamExp   = 0.6f;
    constexpr float kTeamRange = 100.0f;

    // AGC (voice.c): target speech RMS, frames under the floor are not speech.
    constexpr float kAgcTarget = 5000.0f;
    constexpr float kAgcFloor  = 150.0f;

    // ---------------------------------------------------------------- IMA ADPCM
    inline constexpr int16_t kStep[89] = {
        7, 8, 9, 10, 11, 12, 13, 14, 16, 17, 19, 21, 23, 25, 28, 31, 34, 37, 41, 45, 50, 55, 60, 66, 73, 80, 88, 97,
        107, 118, 130, 143, 157, 173, 190, 209, 230, 253, 279, 307, 337, 371, 408, 449, 494, 544, 598, 658, 724, 796,
        876, 963, 1060, 1166, 1282, 1411, 1552, 1707, 1878, 2066, 2272, 2499, 2749, 3024, 3327, 3660, 4026, 4428, 4871,
        5358, 5894, 6484, 7132, 7845, 8630, 9493, 10442, 11487, 12635, 13899, 15289, 16818, 18500, 20350, 22385, 24623,
        27086, 29794, 32767};
    inline constexpr int8_t kIdx[16] = {-1, -1, -1, -1, 2, 4, 6, 8, -1, -1, -1, -1, 2, 4, 6, 8};

    struct Adpcm {
        int pred = 0;
        int idx  = 0;
    };

    inline int AdpcmStep(Adpcm& s, int code) noexcept
    {
        const int st = kStep[s.idx];
        int diff = st >> 3;
        if (code & 4) diff += st;
        if (code & 2) diff += st >> 1;
        if (code & 1) diff += st >> 2;
        s.pred += (code & 8) ? -diff : diff;
        if (s.pred > 32767) s.pred = 32767; else if (s.pred < -32768) s.pred = -32768;
        s.idx += kIdx[code & 15];
        if (s.idx < 0) s.idx = 0; else if (s.idx > 88) s.idx = 88;
        return s.pred;
    }

    // encode n samples (n even) into out: [i16 pred][u8 idx][n/2 bytes]; returns bytes. s carries across frames.
    inline int Encode(Adpcm& s, const int16_t* in, int n, uint8_t* out) noexcept
    {
        const int16_t p = static_cast<int16_t>(s.pred);
        std::memcpy(out, &p, 2);
        out[2] = static_cast<uint8_t>(s.idx);
        for (int i = 0; i < n; ++i) {
            const int st = kStep[s.idx];
            int d = in[i] - s.pred;
            int code = 0;
            if (d < 0) { code = 8; d = -d; }
            if (d >= st) { code |= 4; d -= st; }
            if (d >= st >> 1) { code |= 2; d -= st >> 1; }
            if (d >= st >> 2) code |= 1;
            AdpcmStep(s, code);
            if (i & 1) out[3 + i / 2] |= static_cast<uint8_t>(code << 4);
            else       out[3 + i / 2] = static_cast<uint8_t>(code);
        }
        return 3 + n / 2;
    }

    inline void Decode(const uint8_t* in, int n, int16_t* out) noexcept
    {
        Adpcm s;
        int16_t p = 0;
        std::memcpy(&p, in, 2);
        s.pred = p;
        s.idx = in[2] > 88 ? 88 : in[2];
        for (int i = 0; i < n; ++i)
            out[i] = static_cast<int16_t>(AdpcmStep(s, (in[3 + i / 2] >> ((i & 1) ? 4 : 0)) & 15));
    }

    // 8 kHz: pair average downmix from a 16 kHz frame.
    inline void Downmix8k(const int16_t* pcm16, int16_t* out8, int n16) noexcept
    {
        for (int i = 0; i < n16 / 2; ++i)
            out8[i] = static_cast<int16_t>((pcm16[2 * i] + pcm16[2 * i + 1]) / 2);
    }

    inline float Rms(const int16_t* s, int n) noexcept
    {
        if (!s || n <= 0) return 0.0f;
        double a = 0.0;
        for (int i = 0; i < n; ++i) a += static_cast<double>(s[i]) * s[i];
        return static_cast<float>(std::sqrt(a / n));
    }

    // ---------------------------------------------------------------- packet
    struct PacketView {
        uint8_t       codec = 0;
        uint16_t      seq   = 0;
        uint8_t       nf    = 0;
        uint8_t       flags = 0;
        const uint8_t* frames = nullptr;
        int           frameBytes = 0;
    };

    inline int FrameBytes(uint8_t codec) noexcept
    {
        return codec == kCodec16 ? kFrameBytes16 : codec == kCodec8 ? kFrameBytes8 : 0;
    }

    // header + size check of a voice packet.
    inline bool PacketOk(const uint8_t* b, int n) noexcept
    {
        if (!b || n < kHeaderLen || (b[0] & 0xF0) != 0x10) return false;
        const int codec = b[0] & 15;
        const int fb = FrameBytes(static_cast<uint8_t>(codec));
        return fb != 0 && b[3] <= kMaxPacketFrames && n >= kHeaderLen + b[3] * fb;
    }

    inline bool ParsePacket(const uint8_t* b, int n, PacketView& out) noexcept
    {
        out = PacketView{};
        if (!PacketOk(b, n)) return false;
        out.codec = static_cast<uint8_t>(b[0] & 15);
        out.seq = static_cast<uint16_t>(b[1] | (b[2] << 8));
        out.nf = b[3];
        out.flags = b[4];
        out.frames = b + kHeaderLen;
        out.frameBytes = FrameBytes(out.codec);
        return true;
    }

    // [0x10|codec][u16 seq][u8 nf][u8 flags][frames]. nf==0 end-of-spurt packet has no frames.
    inline int BuildPacket(uint8_t codec, uint16_t seq, uint8_t nf, uint8_t flags,
                           const uint8_t* frames, uint8_t* out, int cap) noexcept
    {
        const int fb = FrameBytes(codec);
        if (fb == 0 || nf > kMaxPacketFrames || !out) return 0;
        if (nf && !frames) return 0;
        const int total = kHeaderLen + nf * fb;
        if (cap < total) return 0;
        out[0] = static_cast<uint8_t>(0x10 | codec);
        out[1] = static_cast<uint8_t>(seq & 0xFF);
        out[2] = static_cast<uint8_t>(seq >> 8);
        out[3] = nf;
        out[4] = flags;
        for (int k = 0; k < nf; ++k) std::memcpy(out + kHeaderLen + k * fb, frames + k * fb, static_cast<size_t>(fb));
        return total;
    }

    // ---------------------------------------------------------------- jitter ring (48 kHz out)
    struct Talker {
        int16_t  ring[kRing]{};
        uint32_t r = 0, w = 0;                    // free running, mod kRing
        uint16_t nextSeq = 0;
        bool     haveSeq = false;
        int16_t  last16 = 0;                      // 3x upsampler joins frames with it
        int16_t  lastOut = 0;
        uint32_t lost = 0, late = 0, dropped = 0, frames = 0, spurts = 0;
    };

    inline uint32_t Buffered(const Talker& t) noexcept { return t.w - t.r; }

    // 16 kHz -> 48 kHz linear, into the ring (drops oldest on overrun).
    inline void Push48(Talker& t, const int16_t* x16, int n) noexcept
    {
        static const int16_t kSilence[kFrameSamples16]{};
        const int16_t* src = x16 ? x16 : kSilence;
        for (int i = 0; i < n; ++i) {
            const int a = t.last16, b = src[i];
            if (Buffered(t) + 3 > static_cast<uint32_t>(kRing)) { t.r += 3; ++t.dropped; }
            t.ring[t.w++ % kRing] = static_cast<int16_t>((2 * a + b) / 3);
            t.ring[t.w++ % kRing] = static_cast<int16_t>((a + 2 * b) / 3);
            t.ring[t.w++ % kRing] = static_cast<int16_t>(b);
            t.last16 = static_cast<int16_t>(b);
        }
    }

    inline void PushSilence(Talker& t, int n16) noexcept { Push48(t, nullptr, n16); }

    struct RxStats {
        int  acceptedFrames = 0;
        int  late           = 0;
        int  lost           = 0;
        int  insertedSilence = 0;
        bool spurtStart     = false;
        bool endSpurt       = false;
    };

    // decode + sequence handling for one already-checked packet.
    inline RxStats PushPacket(Talker& t, const PacketView& v, bool muted, uint64_t nowMs,
                              uint64_t lastRxMs) noexcept
    {
        RxStats s;
        if (v.nf == 0) {
            if (v.flags & kFlagEnd) {
                // end of spurt: stop waiting for more (hang back kHangMs)
                s.endSpurt = true;
            }
            return s;
        }
        if (lastRxMs == 0 || nowMs - lastRxMs > 1000 || !t.haveSeq) {
            t.haveSeq = false;
            ++t.spurts;
            s.spurtStart = true;
        }
        for (int k = 0; k < v.nf; ++k) {
            const uint16_t sq = static_cast<uint16_t>(v.seq + k);
            if (t.haveSeq) {
                const int16_t dd = static_cast<int16_t>(sq - t.nextSeq);
                if (dd < 0) { ++t.late; ++s.late; continue; }
                if (dd > 0 && dd <= 5 && !muted) {               // lost frames: silence keeps timing
                    for (int g = 0; g < dd; ++g) { PushSilence(t, kFrameSamples16); ++s.insertedSilence; }
                    t.lost += static_cast<uint32_t>(dd);
                    s.lost += dd;
                }
                else if (dd > 5) { t.lost += static_cast<uint32_t>(dd); s.lost += dd; }
            }
            t.nextSeq = static_cast<uint16_t>(sq + 1);
            t.haveSeq = true;

            int16_t pcm[kFrameSamples16];
            const uint8_t* fr = v.frames + k * v.frameBytes;
            if (v.codec == kCodec16) {
                Decode(fr, kFrameSamples16, pcm);
            }
            else {                                               // 8 kHz: linear upsample to 16 kHz
                int16_t p8[kFrameSamples8];
                Decode(fr, kFrameSamples8, p8);
                for (int i = 0; i < kFrameSamples8; ++i) {
                    const int nx = i + 1 < kFrameSamples8 ? p8[i + 1] : p8[i];
                    pcm[2 * i] = p8[i];
                    pcm[2 * i + 1] = static_cast<int16_t>((p8[i] + nx) / 2);
                }
            }
            // level handled by caller; count only here
            ++t.frames;
            ++s.acceptedFrames;
            if (!muted) Push48(t, pcm, kFrameSamples16);
        }
        return s;
    }

    // pull `n` 48 kHz samples; returns samples produced (rest is silence in `out`), clears `lastOut`.
    inline int Pop(Talker& t, int16_t* out, int n) noexcept
    {
        int produced = 0;
        for (int i = 0; i < n; ++i) {
            if (t.r < t.w) { out[i] = t.ring[t.r++ % kRing]; t.lastOut = out[i]; ++produced; }
            else out[i] = 0;
        }
        return produced;
    }

    // ---------------------------------------------------------------- flood cap
    class Flood {
    public:
        // `cap` frames/s (kFloodPerSecond match, kFloodLobbyPerSecond lobby packets).
        bool Admit(uint8_t frames, uint64_t nowMs, int cap = kFloodPerSecond) noexcept
        {
            if (nowMs - win_ >= 1000) { win_ = nowMs; cnt_ = 0; }
            cnt_ += frames ? frames : 1;
            return cnt_ <= static_cast<uint32_t>(cap);
        }
        void Reset() noexcept { win_ = 0; cnt_ = 0; }
    private:
        uint64_t win_ = 0;
        uint32_t cnt_ = 0;
    };

    // ---------------------------------------------------------------- mic spam detector
    constexpr int kSpamWindow = 1000;             // 20 s of 20 ms frames
    class SpamDetector {
    public:
        int  act = 1;
        float dutyMin = 0.90f;
        float dipsMax = 0.10f;

        // push one 20 ms frame; `sent` was it sent; rms its level. Returns true when a hit
        // should act now (two hits in a row + act): a 60 s mic cut.
        bool Push(bool sent, float rms, uint64_t nowMs) noexcept
        {
            const float d = rms > 1.0f ? 20.0f * std::log10(rms) : 0.0f;
            db_[i_] = static_cast<uint8_t>(d < 0 ? 0 : d > 96 ? 96 : d);
            sent_[i_] = sent ? 1 : 0;
            i_ = (i_ + 1) % kSpamWindow;
            if (n_ < kSpamWindow) ++n_;
            if (nowMs < next_) return false;
            next_ = nowMs + 10000;
            if (n_ < kSpamWindow) return false;
            int ns = 0, dips = 0;
            for (int k = 0; k < kSpamWindow; ++k) {
                const int a = (i_ + k) % kSpamWindow;
                if (!sent_[a]) continue;
                ++ns;
                int mx = 0;
                for (int o = -25; o <= 25; ++o) {
                    const int b = (a + o + kSpamWindow) % kSpamWindow;
                    if (sent_[b] && db_[b] > mx) mx = db_[b];
                }
                if (db_[a] + 12 <= mx) ++dips;
            }
            if (!ns) { run_ = 0; return false; }
            const float duty = ns / static_cast<float>(kSpamWindow);
            const float dipf = dips / static_cast<float>(ns);
            const bool hit = duty >= dutyMin && dipf <= dipsMax;
            run_ = hit ? run_ + 1 : 0;
            if (hit && run_ >= 2 && act) { run_ = 0; return true; }
            return false;
        }
        void ResetClock() noexcept { n_ = 0; i_ = 0; run_ = 0; next_ = 0; }
        int Run() const noexcept { return run_; }
    private:
        uint8_t db_[kSpamWindow]{};
        uint8_t sent_[kSpamWindow]{};
        int i_ = 0, n_ = 0, run_ = 0;
        uint64_t next_ = 0;
    };

    // ---------------------------------------------------------------- AGC
    // voice.c: long-term speech level -> gain (0.5x..8x), slow rise/fall; knee-limited caller side.
    struct Agc {
        float ag = 1.0f;
        float ldb = -1000.0f;
        int   nsp = 0;
        // returns the suggested gain; `speechFrames` counts frames over the floor.
        float Push(float rms) noexcept
        {
            if (rms > kAgcFloor) {
                const float fdb = 20.0f * std::log10(rms);
                if (ldb < -500.0f) ldb = fdb;
                else ldb += (fdb - ldb) * (nsp < 75 ? 0.08f : fdb > ldb ? 0.004f : 0.0017f);
                ++nsp;
                float want = kAgcTarget / std::pow(10.0f, ldb / 20.0f);
                want = want < 0.5f ? 0.5f : want > 8.0f ? 8.0f : want;
                ag += (want - ag) * 0.05f;
            }
            return ag;
        }
        static int16_t ApplyKnee(float v) noexcept
        {
            const float av = v < 0 ? -v : v;
            float o = v;
            if (av > 24000.0f) { const float k = 24000.0f + (av - 24000.0f) / (1.0f + (av - 24000.0f) / 8767.0f); o = v < 0 ? -k : k; }
            return static_cast<int16_t>(o > 32767 ? 32767 : o < -32768 ? -32768 : o);
        }
    };

    // ---------------------------------------------------------------- distance / falloff
    inline float Distance(const float a[3], const float b[3]) noexcept
    {
        const float dx = a[0] - b[0], dy = a[1] - b[1], dz = a[2] - b[2];
        return std::sqrt(dx * dx + dy * dy + dz * dz);
    }

    // proximity send/receive range for enemies; teammates are not range-limited.
    inline bool InProxRange(float d) noexcept { return d >= 0.0f && d <= kProxSend; }
    inline bool InEnemyRange(float d) noexcept { return d >= 0.0f && d <= kEnemyRange; }

    // voice gain from distance. Full within `full`, smooth to silence at `range`;
    // `exp` shapes the curve. 1.0 at d <= full, 0.0 at d >= range.
    inline float Falloff(float d, float full, float exp, float range) noexcept
    {
        if (d <= full) return 1.0f;
        if (d >= range) return 0.0f;
        const float t = (d - full) / (range - full);
        return std::pow(1.0f - t, exp < 0.0f ? 0.0f : exp);
    }

    inline float TeamGain(float d, float full = kTeamFull, float exp = kTeamExp, float range = kTeamRange) noexcept
    {
        return Falloff(d, full, exp, range);
    }

    // match the native engine::pcm::PlayAtRange square falloff for callers that pass
    // a raw range instead of the team curve.
    inline float RangeGain(float d, float rnear, float rfar) noexcept
    {
        if (d <= rnear) return 1.0f;
        if (d >= rfar) return 0.0f;
        const float t = (rfar - d) / (rfar - rnear);
        return t * t;
    }

} // namespace net::voice::core
