// ============================================================================
//  net-stats.cpp -- game packet counters. See net-stats.hpp. Measurement only:
//  every entry point returns at once when the counters are off, and none of them
//  changes a packet, a decision or a timing.
// ============================================================================
#include <Windows.h>
#include <share.h>
#include <cmath>
#include <cstdarg>
#include <cstdio>
#include <cstring>

#include "net-stats.hpp"
#include "net-protocol.hpp"
#if T2R_NET_STATE2
#include "net-state2.hpp"
#if T2R_NET_PACK
#include "net-state3.hpp"
#endif
#endif

// the AnimCmd decoder (anim-codec.cpp), for the sender self-check
uint32_t NetAnimDecode(int senderSlot, const uint8_t* data, uint32_t nBits, uint8_t epoch,
                       uint32_t* out, uint32_t maxDwords);
// clears one sender slot's rx dictionary, replay bank and sequence baseline (anim-rx.cpp)
void NetAnimClearSlot(int slot);

namespace netstats {

    bool g_on = false;

    namespace {

        constexpr int kTypes = 9;                     // NetPacketType 1..8
        constexpr int kSlots = kMaxNetPlayers;
        constexpr uint64_t kWindowMs = 10000;

        // AnimCmdList opcodes (anim-internal.hpp)
        enum : uint32_t { OP_HEADER = 0x03, OP_TERM = 0x04, OP_CLIP = 0x07, OP_BLEND = 0x08, OP_FEATHER = 0x09 };
        inline uint32_t CmdOp(uint32_t d0) { return d0 & 0xFFFF; }
        inline uint32_t CmdSize(uint32_t d0) { return d0 >> 16; }
        inline uint32_t F2B(float f) { uint32_t u; memcpy(&u, &f, 4); return u; }
        inline float B2F(uint32_t b) { float f; memcpy(&f, &b, 4); return f; }

        // phase residual buckets: |r| == 0, <= 1, <= 3, <= 15, <= 255, larger, (not packable)
        constexpr int kResBuckets = 7;
        // State field groups
        enum { SG_POS, SG_ROT, SG_FLAGS, SG_IDS, SG_SHOTHP, SG_CAM, SG_SPINE, SG_COUNT };

        struct Counters {
            uint64_t txPkt[kTypes][2], txBytes[kTypes][2];   // [type][0 own, 1 forward]
            uint64_t rxPkt[kTypes], rxBytes[kTypes];

            uint64_t animFrames, animKey, animRaw, animBits, animBitsMax;
            uint64_t group[G_COUNT], field[F_COUNT], refs, refDefs;
            uint64_t shapePrev, shapeRing, shapeMiss;
            uint64_t phaseRes[kResBuckets];
            uint64_t weightSame, weightChanged;
            uint64_t selfOk, selfFail, selfDecodeFail;
            uint32_t selfFirstBadDword;

            uint64_t rxCount[2][kSlots], rxLost[2][kSlots], rxHeld[2][kSlots];
            uint32_t rxMaxGapMs[2][kSlots], rxHeldRunMax[2][kSlots];
            uint64_t animRx[kSlots][R_COUNT];

            uint64_t a2N[4], a2Bytes[4], a2Edit, a2Dwords;   // anim-codec2 sections by kind (1 K, 2 D, 3 raw K)
            uint64_t bTx, bTxEntries, bRx, bRxEntries;        // Bundle datagrams and the State entries in them
            uint64_t pose[3];                                 // rendered puppet poses: blended / newest alone / oldest alone
            uint64_t stateFrames, stateDirty[SG_COUNT], posOutOfRange;
            uint64_t s2Packs, s2Bytes, s2Raw, s2Fail, s2Max;
            uint64_t s2Bad, s2Exact;           // unpack failed / exact fields (flags, ids, shots, health, events) differ
            uint64_t s3Stale;                  // received States with an unconfirmed weapon / melee "same"
            uint64_t s2Why[8];                 // all-raw causes: pos rot flags exact cam spine - unpack
            double   s2PosMm, s2RotDeg, s2CamMm, s2CamDeg, s2SpineDeg;
            double   posErrMaxMm, rotErrMaxDeg, spineErrMaxDeg;
            uint64_t updates;
        };

        Counters g_win, g_total;
        volatile long g_poseN[3];                   // PoseFrame counts (the anim job increments them; moved into g_win per window)
        FILE*    g_file = nullptr;
        bool     g_initDone = false;
        uint64_t g_winStartMs = 0;
        uint64_t g_sessionStartMs = 0;
        int      g_role = 0, g_mySlot = -1, g_peers = 0;

        // per sender receive state (not reset per window)
        struct RxTrack { bool have; uint32_t lastSeq; uint64_t lastMs; uint64_t seenAtTick; uint32_t heldRun; };
        RxTrack  g_rx[2][kSlots];
        uint64_t g_rxCountAtTick[2][kSlots];

        // AnimCmd shape history
        constexpr int kShapeRing = 16;
        uint64_t g_shapeRing[kShapeRing];
        int      g_shapeRingN = 0, g_shapeRingAt = 0;
        uint64_t g_prevShape = 0, g_prevPrevShape = 0;
        static uint32_t g_prevList[kMaxAnimCmdDwords], g_prevPrevList[kMaxAnimCmdDwords];
        uint32_t g_prevN = 0, g_prevPrevN = 0;

        // the self-check decodes into our own slot's rx dictionary (no peer sends from our slot). It is cleared
        // when we take or leave a slot, so nothing of ours stays for a later peer in that slot, and the check
        // starts on a keyframe (every clip reference carries its definition)
        int  g_selfSlot = -1;
        bool g_selfArmed = false;

        void SelfRelease()
        {
            if (g_selfSlot >= 0 && g_selfSlot < kSlots) NetAnimClearSlot(g_selfSlot);
            g_selfSlot = -1;
            g_selfArmed = false;
        }

        PlayerNetState g_lastState;
        bool g_haveLastState = false;

        uint64_t NowMs() { return GetTickCount64(); }

        void OpenLog()
        {
            char path[MAX_PATH];
            const DWORD n = GetModuleFileNameA(nullptr, path, MAX_PATH);
            if (n == 0 || n >= MAX_PATH) return;
            char* slash = nullptr;
            for (char* p = path; *p; ++p)
                if (*p == '\\' || *p == '/') slash = p;
            if (!slash) return;
            slash[1] = 0;
            strcat_s(path, "t2r-netstats.log");
            g_file = _fsopen(path, "a", _SH_DENYWR);
        }

        // t2r-netstats-dump.on next to the exe: the encoded AnimCmd lists go to t2r-animdump.bin as
        // [u32 dwords][u8 keyframe][u8 raw fallback][u16 0][u32 tick ms][dwords...], up to kDumpFrames lists per process
        // (offline material for the AnimCmd delta codec; the lists hold clip ids and poses, no player data)
        constexpr uint32_t kDumpFrames = 36000;
        FILE*    g_dump = nullptr;
        uint32_t g_dumpN = 0;
        // same flag: our own State's fixed part per sent frame to t2r-statedump.bin as [u32 tick ms][175 bytes] (offline
        // material for the State packing; test instances only)
        FILE*    g_sdump = nullptr;
        uint32_t g_sdumpN = 0;

        bool FlagFileNextToExe(const char* name = "t2r-netstats.on")
        {
            char path[MAX_PATH];
            const DWORD n = GetModuleFileNameA(nullptr, path, MAX_PATH);
            if (n == 0 || n >= MAX_PATH) return false;
            char* slash = nullptr;
            for (char* p = path; *p; ++p)
                if (*p == '\\' || *p == '/') slash = p;
            if (!slash) return false;
            slash[1] = 0;
            strcat_s(path, name);
            return GetFileAttributesA(path) != INVALID_FILE_ATTRIBUTES;
        }

        void Out(const char* fmt, ...)
        {
            if (!g_file) return;
            va_list ap;
            va_start(ap, fmt);
            vfprintf(g_file, fmt, ap);
            va_end(ap);
        }

        const char* TypeName(int t)
        {
            static const char* k[kTypes] = { "?", "Hello", "Welcome", "Reject", "Roster", "State", "Goodbye", "AnimCmd", "Bundle" };
            return (t >= 0 && t < kTypes) ? k[t] : "?";
        }

        double Pct(uint64_t a, uint64_t b) { return b ? 100.0 * (double)a / (double)b : 0.0; }

        // ---- quantization models (what a packed State would lose) ----
        double QuatAngleDeg(const float* a, const float* b)
        {
            double d = (double)a[0] * b[0] + (double)a[1] * b[1] + (double)a[2] * b[2] + (double)a[3] * b[3];
            const double na = std::sqrt((double)a[0] * a[0] + (double)a[1] * a[1] + (double)a[2] * a[2] + (double)a[3] * a[3]);
            const double nb = std::sqrt((double)b[0] * b[0] + (double)b[1] * b[1] + (double)b[2] * b[2] + (double)b[3] * b[3]);
            if (na < 1e-9 || nb < 1e-9) return 0.0;
            d = std::fabs(d / (na * nb));
            if (d > 1.0) d = 1.0;
            return 2.0 * std::acos(d) * (180.0 / 3.14159265358979323846);
        }

        // smallest-three in 32 bits: 2-bit index of the largest component, three 10-bit components in [-1/sqrt2, 1/sqrt2]
        void QuatSmallest3(const float* q, float* out)
        {
            double v[4] = { q[0], q[1], q[2], q[3] };
            const double n = std::sqrt(v[0] * v[0] + v[1] * v[1] + v[2] * v[2] + v[3] * v[3]);
            if (n < 1e-9) { memcpy(out, q, 16); return; }
            for (double& x : v) x /= n;
            int big = 0;
            for (int i = 1; i < 4; i++) if (std::fabs(v[i]) > std::fabs(v[big])) big = i;
            const double sgn = v[big] < 0 ? -1.0 : 1.0;
            constexpr double kLim = 0.70710678118654752;
            constexpr int kMax = 1023;
            double r[4];
            double sum = 0.0;
            for (int i = 0; i < 4; i++) {
                if (i == big) continue;
                double x = v[i] * sgn;
                int qi = (int)std::lround((x + kLim) / (2.0 * kLim) * kMax);
                if (qi < 0) qi = 0;
                if (qi > kMax) qi = kMax;
                r[i] = (double)qi / kMax * (2.0 * kLim) - kLim;
                sum += r[i] * r[i];
            }
            r[big] = std::sqrt(sum < 1.0 ? 1.0 - sum : 0.0);
            for (int i = 0; i < 4; i++) out[i] = (float)r[i];
        }

        // ---- AnimCmd helpers ----
        // the value the receiver gets for a packed phase / weight (mirrors PutPhase/GetPhase, PutWeight/GetWeight)
        uint32_t QPhase(uint32_t bits)
        {
            const float f = B2F(bits);
            if (f >= 0.0f && f < 255.99f) return F2B((float)(uint32_t)(f * 256.0f + 0.5f) * (1.0f / 256.0f));
            return bits;
        }
        uint32_t QWeight(uint32_t bits)
        {
            const float f = B2F(bits);
            if (f >= 0.0f && f <= 1.0f) return F2B((float)(uint32_t)(f * 65535.0f + 0.5f) * (1.0f / 65535.0f));
            return bits;
        }

        // the list as the receiver decodes it: packed commands carry quantized phase / weight, raw escapes are exact,
        // the stream ends at the terminator. Returns dwords, 0 if the list has no terminator.
        uint32_t ExpectedList(const uint32_t* c, uint32_t n, uint32_t* out)
        {
            uint32_t o = 0;
            for (uint32_t i = 0; i < n; ) {
                const uint32_t sz = CmdSize(c[i]), op = CmdOp(c[i]);
                if (sz == 0 || i + sz > n) return 0;
                memcpy(out + o, c + i, sz * 4);
                if (op == OP_CLIP && sz == 6 && c[i + 4] < 64u)
                    out[o + 5] = QPhase(c[i + 5]);
                else if (op == OP_BLEND && sz == 6 && c[i + 1] < 64u && c[i + 2] < 64u && c[i + 3] < 64u) {
                    if (c[i + 5] != F2B(1.0f) && c[i + 5] != F2B(0.0f)) out[o + 5] = QWeight(c[i + 5]);
                }
                else if (op == OP_FEATHER && sz == 12 && c[i + 2] < 64u && c[i + 3] < 64u && c[i + 4] < 16u &&
                         (c[i + 6] | c[i + 7] | c[i + 8] | c[i + 9]) == 0u) {
                    if (c[i + 5] != F2B(1.0f)) out[o + 5] = QWeight(c[i + 5]);
                }
                o += sz;
                if (op == OP_TERM && sz == 2) return o;
                i += sz;
            }
            return 0;
        }

        // shape = everything except clip phases and blend / feather weights
        uint64_t ShapeHash(const uint32_t* c, uint32_t n)
        {
            uint64_t h = 1469598103934665603ull;
            auto mix = [&](uint32_t v) { h ^= v; h *= 1099511628211ull; };
            for (uint32_t i = 0; i < n; ) {
                const uint32_t sz = CmdSize(c[i]), op = CmdOp(c[i]);
                if (sz == 0 || i + sz > n) break;
                for (uint32_t k = 0; k < sz; k++) {
                    const bool skip = k == 5 && ((op == OP_CLIP && sz == 6) || (op == OP_BLEND && sz == 6) || (op == OP_FEATHER && sz == 12));
                    mix(skip ? 0u : c[i + k]);
                }
                i += sz;
            }
            mix(n);
            return h;
        }

        int ResBucket(int64_t r)
        {
            if (r < 0) r = -r;
            return r == 0 ? 0 : r <= 1 ? 1 : r <= 3 ? 2 : r <= 15 ? 3 : r <= 255 ? 4 : 5;
        }

        // same shape over three frames: phase residual against 2*prev - prevprev (Q8.8 units), weights unchanged or not
        void PredictionStats(const uint32_t* c, uint32_t n)
        {
            if (g_prevN != n || g_prevPrevN != n) return;
            for (uint32_t i = 0; i < n; ) {
                const uint32_t sz = CmdSize(c[i]), op = CmdOp(c[i]);
                if (sz == 0 || i + sz > n) return;
                if (op == OP_CLIP && sz == 6) {
                    const float f0 = B2F(c[i + 5]), f1 = B2F(g_prevList[i + 5]), f2 = B2F(g_prevPrevList[i + 5]);
                    const bool ok = f0 >= 0.0f && f0 < 255.99f && f1 >= 0.0f && f1 < 255.99f && f2 >= 0.0f && f2 < 255.99f;
                    if (ok) {
                        const int64_t q0 = (int64_t)(uint32_t)(f0 * 256.0f + 0.5f), q1 = (int64_t)(uint32_t)(f1 * 256.0f + 0.5f),
                                      q2 = (int64_t)(uint32_t)(f2 * 256.0f + 0.5f);
                        g_win.phaseRes[ResBucket(q0 - (2 * q1 - q2))]++;
                    }
                    else g_win.phaseRes[6]++;
                }
                else if ((op == OP_BLEND && sz == 6) || (op == OP_FEATHER && sz == 12)) {
                    if (c[i + 5] == g_prevList[i + 5]) g_win.weightSame++; else g_win.weightChanged++;
                }
                i += sz;
            }
        }

        void Add(Counters& t, const Counters& w)
        {
            for (int i = 0; i < kTypes; i++) for (int j = 0; j < 2; j++) { t.txPkt[i][j] += w.txPkt[i][j]; t.txBytes[i][j] += w.txBytes[i][j]; }
            for (int i = 0; i < kTypes; i++) { t.rxPkt[i] += w.rxPkt[i]; t.rxBytes[i] += w.rxBytes[i]; }
            t.animFrames += w.animFrames; t.animKey += w.animKey; t.animRaw += w.animRaw; t.animBits += w.animBits;
            if (w.animBitsMax > t.animBitsMax) t.animBitsMax = w.animBitsMax;
            for (int i = 0; i < G_COUNT; i++) t.group[i] += w.group[i];
            for (int i = 0; i < F_COUNT; i++) t.field[i] += w.field[i];
            t.refs += w.refs; t.refDefs += w.refDefs;
            t.shapePrev += w.shapePrev; t.shapeRing += w.shapeRing; t.shapeMiss += w.shapeMiss;
            for (int i = 0; i < kResBuckets; i++) t.phaseRes[i] += w.phaseRes[i];
            t.weightSame += w.weightSame; t.weightChanged += w.weightChanged;
            if (!t.selfFail && w.selfFail) t.selfFirstBadDword = w.selfFirstBadDword;
            t.selfOk += w.selfOk; t.selfFail += w.selfFail; t.selfDecodeFail += w.selfDecodeFail;
            for (int k = 0; k < 2; k++) for (int s2 = 0; s2 < kSlots; s2++) {
                t.rxCount[k][s2] += w.rxCount[k][s2]; t.rxLost[k][s2] += w.rxLost[k][s2]; t.rxHeld[k][s2] += w.rxHeld[k][s2];
                if (w.rxMaxGapMs[k][s2] > t.rxMaxGapMs[k][s2]) t.rxMaxGapMs[k][s2] = w.rxMaxGapMs[k][s2];
                if (w.rxHeldRunMax[k][s2] > t.rxHeldRunMax[k][s2]) t.rxHeldRunMax[k][s2] = w.rxHeldRunMax[k][s2];
            }
            for (int s2 = 0; s2 < kSlots; s2++) for (int r = 0; r < R_COUNT; r++) t.animRx[s2][r] += w.animRx[s2][r];
            for (int i = 0; i < 4; i++) { t.a2N[i] += w.a2N[i]; t.a2Bytes[i] += w.a2Bytes[i]; }
            t.a2Edit += w.a2Edit; t.a2Dwords += w.a2Dwords;
            t.bTx += w.bTx; t.bTxEntries += w.bTxEntries; t.bRx += w.bRx; t.bRxEntries += w.bRxEntries;
            for (int i = 0; i < 3; i++) t.pose[i] += w.pose[i];
            t.stateFrames += w.stateFrames; t.posOutOfRange += w.posOutOfRange;
            t.s2Packs += w.s2Packs; t.s2Bytes += w.s2Bytes; t.s2Raw += w.s2Raw; t.s2Fail += w.s2Fail;
            if (w.s2Max > t.s2Max) t.s2Max = w.s2Max;
            t.s2Bad += w.s2Bad; t.s2Exact += w.s2Exact; t.s3Stale += w.s3Stale;
            for (int i = 0; i < 8; i++) t.s2Why[i] += w.s2Why[i];
            if (w.s2PosMm > t.s2PosMm) t.s2PosMm = w.s2PosMm;
            if (w.s2RotDeg > t.s2RotDeg) t.s2RotDeg = w.s2RotDeg;
            if (w.s2CamMm > t.s2CamMm) t.s2CamMm = w.s2CamMm;
            if (w.s2CamDeg > t.s2CamDeg) t.s2CamDeg = w.s2CamDeg;
            if (w.s2SpineDeg > t.s2SpineDeg) t.s2SpineDeg = w.s2SpineDeg;
            for (int i = 0; i < SG_COUNT; i++) t.stateDirty[i] += w.stateDirty[i];
            if (w.posErrMaxMm > t.posErrMaxMm) t.posErrMaxMm = w.posErrMaxMm;
            if (w.rotErrMaxDeg > t.rotErrMaxDeg) t.rotErrMaxDeg = w.rotErrMaxDeg;
            if (w.spineErrMaxDeg > t.spineErrMaxDeg) t.spineErrMaxDeg = w.spineErrMaxDeg;
            t.updates += w.updates;
        }

        void Print(const Counters& c, const char* what, double seconds)
        {
            SYSTEMTIME st;
            GetLocalTime(&st);
            const char* role = g_role == 1 ? "host" : g_role == 2 ? "client" : "none";
            Out("[%02u:%02u:%02u] %s %.1f s, role %s, slot %d, peers %d, updates %llu\n", st.wHour, st.wMinute, st.wSecond,
                what, seconds, role, g_mySlot, g_peers, (unsigned long long)c.updates);
            if (seconds <= 0.0) seconds = 1.0;
            uint64_t txAll = 0, rxAll = 0;
            for (int t = 1; t < kTypes; t++) {
                const uint64_t ob = c.txBytes[t][0], fb = c.txBytes[t][1], rb = c.rxBytes[t];
                txAll += ob + fb; rxAll += rb;
                if (!c.txPkt[t][0] && !c.txPkt[t][1] && !c.rxPkt[t]) continue;
                Out("  %-8s tx own %llu pkt %.1f KB/s (%.1f B/pkt), fwd %llu pkt %.1f KB/s | rx %llu pkt %.1f KB/s (%.1f B/pkt)\n",
                    TypeName(t), (unsigned long long)c.txPkt[t][0], ob / 1024.0 / seconds, c.txPkt[t][0] ? (double)ob / c.txPkt[t][0] : 0.0,
                    (unsigned long long)c.txPkt[t][1], fb / 1024.0 / seconds,
                    (unsigned long long)c.rxPkt[t], rb / 1024.0 / seconds, c.rxPkt[t] ? (double)rb / c.rxPkt[t] : 0.0);
            }
            Out("  total    tx %.1f KB/s, rx %.1f KB/s (datagram = game header + payload + transport framing + 28 B IP/UDP)\n",
                txAll / 1024.0 / seconds, rxAll / 1024.0 / seconds);

            if (c.animFrames) {
                uint64_t gsum = 0;
                for (int i = 0; i < G_COUNT; i++) gsum += c.group[i];
                Out("  anim tx  frames %llu, keyframes %llu, raw fallbacks %llu, bits avg %.0f max %llu\n",
                    (unsigned long long)c.animFrames, (unsigned long long)c.animKey, (unsigned long long)c.animRaw,
                    (double)c.animBits / c.animFrames, (unsigned long long)c.animBitsMax);
                Out("  anim bits by group: clip %.1f%%, blend %.1f%%, feather %.1f%%, header/end %.1f%%, flip/0B/0D %.1f%%, raw escape %.1f%%\n",
                    Pct(c.group[G_CLIP], gsum), Pct(c.group[G_BLEND], gsum), Pct(c.group[G_FEATHER], gsum),
                    Pct(c.group[G_HDRTERM], gsum), Pct(c.group[G_SLOTOP], gsum), Pct(c.group[G_RAWESC], gsum));
                Out("  anim bits by field: clip/feather refs %.1f%% (%llu refs, %llu with definition), slots %.1f%%, phase %.1f%%, weight %.1f%%\n",
                    Pct(c.field[F_REF], gsum), (unsigned long long)c.refs, (unsigned long long)c.refDefs,
                    Pct(c.field[F_SLOT], gsum), Pct(c.field[F_PHASE], gsum), Pct(c.field[F_WEIGHT], gsum));
                const uint64_t sh = c.shapePrev + c.shapeRing + c.shapeMiss;
                uint64_t rs = 0;
                for (int i = 0; i < kResBuckets; i++) rs += c.phaseRes[i];
                Out("  anim shape: same as last frame %.1f%%, in last %d %.1f%%, new %.1f%%\n",
                    Pct(c.shapePrev, sh), kShapeRing, Pct(c.shapeRing, sh), Pct(c.shapeMiss, sh));
                Out("  anim phase residual vs linear prediction (1/256 frame): 0 %.1f%%, <=1 %.1f%%, <=3 %.1f%%, <=15 %.1f%%, <=255 %.1f%%, more %.1f%%, unpacked %.1f%%; weights unchanged %.1f%%\n",
                    Pct(c.phaseRes[0], rs), Pct(c.phaseRes[1], rs), Pct(c.phaseRes[2], rs), Pct(c.phaseRes[3], rs),
                    Pct(c.phaseRes[4], rs), Pct(c.phaseRes[5], rs), Pct(c.phaseRes[6], rs),
                    Pct(c.weightSame, c.weightSame + c.weightChanged));
                Out("  anim self-check: ok %llu, mismatch %llu (first at dword %u), decode failed %llu\n",
                    (unsigned long long)c.selfOk, (unsigned long long)c.selfFail, c.selfFirstBadDword,
                    (unsigned long long)c.selfDecodeFail);
            }
            if (const uint64_t a2 = c.a2N[1] + c.a2N[2] + c.a2N[3]) {
                auto avg = [&](int k) { return c.a2N[k] ? (double)c.a2Bytes[k] / c.a2N[k] : 0.0; };
                Out("  anim2 tx sections %llu, avg %.1f B (list %.0f dwords): K %llu avg %.1f B, D %llu avg %.1f B (%llu edit), raw K %llu avg %.1f B\n",
                    (unsigned long long)a2, (double)(c.a2Bytes[1] + c.a2Bytes[2] + c.a2Bytes[3]) / a2, (double)c.a2Dwords / a2,
                    (unsigned long long)c.a2N[1], avg(1), (unsigned long long)c.a2N[2], avg(2), (unsigned long long)c.a2Edit,
                    (unsigned long long)c.a2N[3], avg(3));
            }
            if (c.bTx || c.bRx)
                Out("  bundle   tx %llu (%.2f entries each), rx %llu (%.2f entries each)\n",
                    (unsigned long long)c.bTx, c.bTx ? (double)c.bTxEntries / c.bTx : 0.0,
                    (unsigned long long)c.bRx, c.bRx ? (double)c.bRxEntries / c.bRx : 0.0);
            if (c.pose[0] + c.pose[1] + c.pose[2]) {
                const double n = (double)(c.pose[0] + c.pose[1] + c.pose[2]);
                Out("  anim pose frames %llu: blended %.1f%%, newest alone %.1f%%, behind every stored pose %.1f%%\n",
                    (unsigned long long)n, 100.0 * c.pose[0] / n, 100.0 * c.pose[1] / n, 100.0 * c.pose[2] / n);
            }
            for (int s = 0; s < kSlots; s++) {
                if (!c.rxCount[0][s] && !c.rxCount[1][s]) continue;
                Out("  rx slot %d: State %llu lost %llu max gap %u ms held %llu (run max %u) | AnimCmd %llu lost %llu max gap %u ms held %llu (run max %u) | anim rejects decode %llu rig %llu invalid %llu no keyframe %llu\n",
                    s, (unsigned long long)c.rxCount[0][s], (unsigned long long)c.rxLost[0][s], c.rxMaxGapMs[0][s],
                    (unsigned long long)c.rxHeld[0][s], c.rxHeldRunMax[0][s],
                    (unsigned long long)c.rxCount[1][s], (unsigned long long)c.rxLost[1][s], c.rxMaxGapMs[1][s],
                    (unsigned long long)c.rxHeld[1][s], c.rxHeldRunMax[1][s],
                    (unsigned long long)c.animRx[s][R_DECODE], (unsigned long long)c.animRx[s][R_RIG],
                    (unsigned long long)c.animRx[s][R_INVALID], (unsigned long long)c.animRx[s][R_NOBASE]);
            }
            if (c.stateFrames) {
                const uint64_t f = c.stateFrames;
                Out("  State changed per frame: pos %.1f%%, rot %.1f%%, flags %.1f%%, weapon/melee ids %.1f%%, shots/health %.1f%%, cam %.1f%%, spine %.1f%%\n",
                    Pct(c.stateDirty[SG_POS], f), Pct(c.stateDirty[SG_ROT], f), Pct(c.stateDirty[SG_FLAGS], f),
                    Pct(c.stateDirty[SG_IDS], f), Pct(c.stateDirty[SG_SHOTHP], f), Pct(c.stateDirty[SG_CAM], f),
                    Pct(c.stateDirty[SG_SPINE], f));
                Out("  State packed error: pos max %.3f mm (%llu out of 24-bit range), rot max %.4f deg, spine max %.4f deg\n",
                    c.posErrMaxMm, (unsigned long long)c.posOutOfRange, c.rotErrMaxDeg, c.spineErrMaxDeg);
            }
            if (c.s2Packs) {
                Out("  State2 packed: %llu packets, body avg %.1f B max %llu B (incl. events), all-raw fallbacks %llu, did not fit %llu\n",
                    (unsigned long long)c.s2Packs, (double)c.s2Bytes / c.s2Packs, (unsigned long long)c.s2Max,
                    (unsigned long long)c.s2Raw, (unsigned long long)c.s2Fail);
                Out("  State2 wire error (sent vs unpacked): pos max %.3f mm, rot max %.4f deg, cam pos max %.3f mm, cam rot max %.4f deg, spine max %.4f deg, exact fields differ %llu, unpack failed %llu\n",
                    c.s2PosMm, c.s2RotDeg, c.s2CamMm, c.s2CamDeg, c.s2SpineDeg, (unsigned long long)c.s2Exact, (unsigned long long)c.s2Bad);
                if (c.s3Stale) Out("  State rx: weapon / melee kept (unconfirmed same) %llu\n", (unsigned long long)c.s3Stale);
                if (c.s2Raw)
                    Out("  State2 all-raw causes: pos %llu, rot %llu, flags %llu, exact %llu, cam %llu, spine %llu, unpack %llu\n",
                        (unsigned long long)c.s2Why[0], (unsigned long long)c.s2Why[1], (unsigned long long)c.s2Why[2],
                        (unsigned long long)c.s2Why[3], (unsigned long long)c.s2Why[4], (unsigned long long)c.s2Why[5],
                        (unsigned long long)c.s2Why[7]);
            }
            fflush(g_file);
        }

        void FlushWindow(uint64_t now)
        {
            for (int i = 0; i < 3; i++) g_win.pose[i] = (uint64_t)_InterlockedExchange(&g_poseN[i], 0);
            if (g_win.updates || g_win.txPkt[5][0] || g_win.rxPkt[5])
                Print(g_win, "window", (double)(now - g_winStartMs) / 1000.0);
            Add(g_total, g_win);
            g_win = Counters{};
            g_winStartMs = now;
        }
    }

    void Init()
    {
        if (g_initDone) return;
        g_initDone = true;
        char v[8] = {};
        const DWORD n = GetEnvironmentVariableA("T2R_NETSTATS", v, sizeof v);
        const bool env = n > 0 && n < sizeof v && v[0] == '1';
        if (!env && !FlagFileNextToExe()) return;
        OpenLog();
        if (!g_file) return;
        g_on = true;
        g_winStartMs = g_sessionStartMs = NowMs();
        if (FlagFileNextToExe("t2r-netstats-dump.on")) {
            char path[MAX_PATH];
            const DWORD n2 = GetModuleFileNameA(nullptr, path, MAX_PATH);
            char* slash = nullptr;
            if (n2 && n2 < MAX_PATH) for (char* p = path; *p; ++p) if (*p == '\\' || *p == '/') slash = p;
            if (slash) {
                slash[1] = 0;
                char sp[MAX_PATH];
                strcpy_s(sp, path); strcat_s(sp, "t2r-statedump.bin"); g_sdump = _fsopen(sp, "wb", _SH_DENYWR);
                strcat_s(path, "t2r-animdump.bin"); g_dump = _fsopen(path, "wb", _SH_DENYWR);
            }
        }
        Out("---- net counters on (protocol %u, %d slots) ----\n", (unsigned)kProtocolVersion, kMaxNetPlayers);
        fflush(g_file);
    }

    void Tx(uint8_t type, bool forward, size_t datagramBytes)
    {
        if (!g_on || type >= kTypes) return;
        g_win.txPkt[type][forward ? 1 : 0]++;
        g_win.txBytes[type][forward ? 1 : 0] += datagramBytes;
    }

    void Rx(uint8_t type, size_t datagramBytes)
    {
        if (!g_on || type >= kTypes) return;
        g_win.rxPkt[type]++;
        g_win.rxBytes[type] += datagramBytes;
    }

    void RxSeq(int kind, int slot, uint32_t seq)
    {
        if (!g_on || kind < 0 || kind > 1 || slot < 0 || slot >= kSlots) return;
        RxTrack& t = g_rx[kind][slot];
        const uint64_t now = NowMs();
        g_win.rxCount[kind][slot]++;
        if (t.have) {
            const int32_t d = (int32_t)(seq - t.lastSeq);
            if (d > 1 && d < 1024) g_win.rxLost[kind][slot] += (uint64_t)(d - 1);
            const uint64_t gap = now - t.lastMs;
            if (gap < 600000 && gap > g_win.rxMaxGapMs[kind][slot]) g_win.rxMaxGapMs[kind][slot] = (uint32_t)gap;
        }
        if (!t.have || (int32_t)(seq - t.lastSeq) > 0) t.lastSeq = seq;
        t.have = true;
        t.lastMs = now;
    }

    void StateTx(const PlayerNetState& s)
    {
        if (!g_on) return;
        g_win.stateFrames++;
        if (g_sdump && g_sdumpN < kDumpFrames) {
            const uint32_t ms = (uint32_t)NowMs();
            fwrite(&ms, 4, 1, g_sdump);
            fwrite(&s, 1, offsetof(PlayerNetState, eventBuf), g_sdump);
            if (++g_sdumpN == kDumpFrames || (g_sdumpN % 600) == 0) fflush(g_sdump);
        }
        if (g_haveLastState) {
            const PlayerNetState& p = g_lastState;
            if (memcmp(&s.posX, &p.posX, 12)) g_win.stateDirty[SG_POS]++;
            if (memcmp(&s.rotX, &p.rotX, 16)) g_win.stateDirty[SG_ROT]++;
            if (memcmp(&s.isAiming, &p.isAiming, offsetof(PlayerNetState, weaponId) - offsetof(PlayerNetState, isAiming))) g_win.stateDirty[SG_FLAGS]++;
            if (s.weaponId != p.weaponId || s.meleeAction != p.meleeAction) g_win.stateDirty[SG_IDS]++;
            if (s.shotCount != p.shotCount || memcmp(&s.health, &p.health, 4)) g_win.stateDirty[SG_SHOTHP]++;
            if (memcmp(&s.camPosX, &p.camPosX, 28)) g_win.stateDirty[SG_CAM]++;
            if (memcmp(s.animSpine, p.animSpine, sizeof s.animSpine)) g_win.stateDirty[SG_SPINE]++;
        }
        memcpy(&g_lastState, &s, offsetof(PlayerNetState, eventBuf));
        g_haveLastState = true;

        const float pos[3] = { s.posX, s.posY, s.posZ };
        for (float x : pos) {
            const double mm = (double)x * 1000.0;
            if (!(std::fabs(mm) < 8388607.0)) { g_win.posOutOfRange++; continue; }
            const double e = std::fabs(mm - std::nearbyint(mm));
            if (e > g_win.posErrMaxMm) g_win.posErrMaxMm = e;
        }
        float q[4];
        const float rot[4] = { s.rotX, s.rotY, s.rotZ, s.rotW };
        QuatSmallest3(rot, q);
        const double re = QuatAngleDeg(rot, q);
        if (re > g_win.rotErrMaxDeg) g_win.rotErrMaxDeg = re;
        for (int k = 0; k < 5; k++) {
            QuatSmallest3(&s.animSpine[k * 4], q);
            const double e = QuatAngleDeg(&s.animSpine[k * 4], q);
            if (e > g_win.spineErrMaxDeg) g_win.spineErrMaxDeg = e;
        }
    }

    void StateStale() { if (g_on) g_win.s3Stale++; }

    void StatePack(const PlayerNetState& s, const uint8_t* body, size_t bytes, bool rawFallback, uint8_t why)
    {
        if (!g_on) return;
        if (!bytes) { g_win.s2Fail++; return; }
        g_win.s2Packs++;
        g_win.s2Bytes += bytes;
        if (bytes > g_win.s2Max) g_win.s2Max = bytes;
        if (rawFallback) {
            g_win.s2Raw++;
            for (int i = 0; i < 8; i++) if (why & (1u << i)) g_win.s2Why[i]++;
        }
#if T2R_NET_STATE2
        static PlayerNetState d;
#if T2R_NET_PACK
        state3::SlowRx hint = state3::SlowRx::From(s, 0);
        if (!state3::Unpack(body, bytes, d, nullptr, nullptr, &hint, 0)) { g_win.s2Bad++; return; }
#else
        if (!state2::Unpack(body, bytes, d)) { g_win.s2Bad++; return; }
#endif
        auto mm = [](const float* a, const float* b) {
            double m = 0;
            for (int i = 0; i < 3; i++) { const double e = std::fabs((double)a[i] - b[i]) * 1000.0; if (e > m) m = e; }
            return m;
        };
        auto deg = [](const float* a, const float* b) { return memcmp(a, b, 16) ? state2::QuatErrDeg(a, b) : 0.0; };
        double e = mm(&s.posX, &d.posX);         if (e > g_win.s2PosMm) g_win.s2PosMm = e;
        e = deg(&s.rotX, &d.rotX);               if (e > g_win.s2RotDeg) g_win.s2RotDeg = e;
        e = mm(&s.camPosX, &d.camPosX);          if (e > g_win.s2CamMm) g_win.s2CamMm = e;
        e = deg(&s.camRotX, &d.camRotX);         if (e > g_win.s2CamDeg) g_win.s2CamDeg = e;
        for (int k = 0; k < 5; k++) { e = deg(&s.animSpine[k * 4], &d.animSpine[k * 4]); if (e > g_win.s2SpineDeg) g_win.s2SpineDeg = e; }
        const size_t fl0 = offsetof(PlayerNetState, isAiming), fl1 = offsetof(PlayerNetState, aimSideLeft) + 1;
        if (memcmp(reinterpret_cast<const uint8_t*>(&s) + fl0, reinterpret_cast<const uint8_t*>(&d) + fl0, fl1 - fl0) ||
            s.weaponId != d.weaponId || s.meleeAction != d.meleeAction || s.shotCount != d.shotCount ||
            memcmp(&s.health, &d.health, 4))
            g_win.s2Exact++;
#else
        (void)s; (void)body; (void)why;
#endif
    }

    void Tick(int role, int mySlot, int peers)
    {
        if (!g_initDone) Init();
        if (!g_on) return;
        g_role = role; g_mySlot = mySlot; g_peers = peers;
        g_win.updates++;
        // held = an update with no new accepted packet from a sender that sent within the last second
        const uint64_t now = NowMs();
        for (int k = 0; k < 2; k++) {
            for (int s = 0; s < kSlots; s++) {
                RxTrack& t = g_rx[k][s];
                const uint64_t cnt = g_total.rxCount[k][s] + g_win.rxCount[k][s];
                if (!t.have || now - t.lastMs > 1000) { g_rxCountAtTick[k][s] = cnt; t.heldRun = 0; continue; }
                if (cnt == g_rxCountAtTick[k][s]) {
                    g_win.rxHeld[k][s]++;
                    if (++t.heldRun > g_win.rxHeldRunMax[k][s]) g_win.rxHeldRunMax[k][s] = t.heldRun;
                }
                else t.heldRun = 0;
                g_rxCountAtTick[k][s] = cnt;
            }
        }
        if (now - g_winStartMs >= kWindowMs) FlushWindow(now);
    }

    void SessionEnd()
    {
        if (!g_on) return;
        const uint64_t now = NowMs();
        FlushWindow(now);
        Print(g_total, "SESSION", (double)(now - g_sessionStartMs) / 1000.0);
        g_total = Counters{};
        g_sessionStartMs = g_winStartMs = now;
        memset(g_rx, 0, sizeof g_rx);
        memset(g_rxCountAtTick, 0, sizeof g_rxCountAtTick);
        g_shapeRingN = g_shapeRingAt = 0;
        g_prevShape = g_prevPrevShape = 0;
        g_prevN = g_prevPrevN = 0;
        g_haveLastState = false;
        SelfRelease();
    }

    // encoder bits are held until the packet is final: an encode the packer refused (raw fallback) or a packet
    // that is not sent does not count
    namespace { uint64_t g_pendGroup[G_COUNT], g_pendField[F_COUNT], g_pendRefs, g_pendRefDefs; }

    void AnimEncBegin()
    {
        if (!g_on) return;
        memset(g_pendGroup, 0, sizeof g_pendGroup);
        memset(g_pendField, 0, sizeof g_pendField);
        g_pendRefs = g_pendRefDefs = 0;
    }

    void AnimGroup(int group, uint32_t bits)
    {
        if (!g_on || group < 0 || group >= G_COUNT) return;
        g_pendGroup[group] += bits;
    }

    void AnimField(int field, uint32_t bits)
    {
        if (!g_on || field < 0 || field >= F_COUNT) return;
        g_pendField[field] += bits;
        if (field == F_REF) { g_pendRefs++; if (bits > 11) g_pendRefDefs++; }
    }

    void AnimTxList(const uint32_t* list, uint32_t n, const uint8_t* packet, uint32_t bits, uint8_t epoch,
                    bool keyframe, bool rawFallback)
    {
        if (!g_on || !list || !n || n > (uint32_t)kMaxAnimCmdDwords) return;
        g_win.animFrames++;
        if (g_dump && g_dumpN < kDumpFrames) {
            const uint32_t hdr[3] = { n, (uint32_t)(keyframe ? 1u : 0u) | (rawFallback ? 0x100u : 0u), (uint32_t)NowMs() };
            fwrite(hdr, 4, 3, g_dump);
            fwrite(list, 4, n, g_dump);
            if (++g_dumpN == kDumpFrames || (g_dumpN % 600) == 0) fflush(g_dump);
        }
        if (keyframe) g_win.animKey++;
        if (rawFallback) g_win.animRaw++;
        g_win.animBits += bits;
        if (bits > g_win.animBitsMax) g_win.animBitsMax = bits;
        if (rawFallback) g_win.group[G_RAWESC] += bits;
        else {
            for (int i = 0; i < G_COUNT; i++) g_win.group[i] += g_pendGroup[i];
            for (int i = 0; i < F_COUNT; i++) g_win.field[i] += g_pendField[i];
            g_win.refs += g_pendRefs; g_win.refDefs += g_pendRefDefs;
        }
        AnimEncBegin();

        // shape repeat
        const uint64_t h = ShapeHash(list, n);
        if (g_prevN && h == g_prevShape) g_win.shapePrev++;
        else {
            bool inRing = false;
            for (int i = 0; i < g_shapeRingN; i++) if (g_shapeRing[i] == h) { inRing = true; break; }
            if (inRing) g_win.shapeRing++; else g_win.shapeMiss++;
        }
        if (h == g_prevShape && g_prevShape == g_prevPrevShape) PredictionStats(list, n);
        bool have = false;
        for (int i = 0; i < g_shapeRingN; i++) if (g_shapeRing[i] == h) { have = true; break; }
        if (!have) {
            g_shapeRing[g_shapeRingAt] = h;
            g_shapeRingAt = (g_shapeRingAt + 1) % kShapeRing;
            if (g_shapeRingN < kShapeRing) g_shapeRingN++;
        }
        memcpy(g_prevPrevList, g_prevList, g_prevN * 4);
        g_prevPrevN = g_prevN; g_prevPrevShape = g_prevShape;
        memcpy(g_prevList, list, n * 4);
        g_prevN = n; g_prevShape = h;

        // sender self-check: decode our own packet with our own (never received) slot's dictionary. It sees every
        // packet we encode, in order, so it tracks our tx dictionary exactly like a lossless receiver.
        if (g_mySlot != g_selfSlot) {
            SelfRelease();
            if (g_mySlot >= 0 && g_mySlot < kSlots) { g_selfSlot = g_mySlot; NetAnimClearSlot(g_selfSlot); }
        }
        if (g_selfSlot < 0 || !packet || !bits) return;
        if (!g_selfArmed) {
            if (!keyframe || rawFallback) return;
            g_selfArmed = true;
        }
        static uint32_t dec[kMaxAnimCmdDwords], exp[kMaxAnimCmdDwords];
        const uint32_t dn = NetAnimDecode(g_selfSlot, packet, bits, epoch, dec, kMaxAnimCmdDwords);
        if (!dn) { g_win.selfDecodeFail++; return; }
        uint32_t en;
        if (rawFallback) { memcpy(exp, list, n * 4); en = n; }
        else en = ExpectedList(list, n, exp);
        uint32_t bad = 0xFFFFFFFFu;
        if (en != dn) bad = en < dn ? en : dn;
        else for (uint32_t i = 0; i < dn; i++) if (dec[i] != exp[i]) { bad = i; break; }
        if (bad == 0xFFFFFFFFu) g_win.selfOk++;
        else {
            if (!g_win.selfFail) g_win.selfFirstBadDword = bad;
            g_win.selfFail++;
        }
    }

    void BundleTx(uint32_t entries) { if (g_on) { g_win.bTx++; g_win.bTxEntries += entries; } }
    void BundleRx(uint32_t entries) { if (g_on) { g_win.bRx++; g_win.bRxEntries += entries; } }
    void PoseFrame(int kind) { if (g_on && kind >= 0 && kind < 3) _InterlockedIncrement(&g_poseN[kind]); }

    void Anim2Tx(const uint32_t* list, uint32_t n, uint8_t kind, uint32_t bytes, uint64_t editTotal)
    {
        static uint64_t lastEdit = 0;
        if (!g_on || kind < 1 || kind > 3) return;
        g_win.a2N[kind]++; g_win.a2Bytes[kind] += bytes; g_win.a2Dwords += n;
        if (editTotal >= lastEdit) g_win.a2Edit += editTotal - lastEdit;
        lastEdit = editTotal;
        if (g_dump && g_dumpN < kDumpFrames && list && n && n <= (uint32_t)kMaxAnimCmdDwords) {   // same dump as v1: the pre-encode list
            const uint32_t hdr[3] = { n, (uint32_t)kind << 16, (uint32_t)NowMs() };
            fwrite(hdr, 4, 3, g_dump);
            fwrite(list, 4, n, g_dump);
            if (++g_dumpN == kDumpFrames || (g_dumpN % 600) == 0) fflush(g_dump);
        }
    }

    void AnimRx(int slot, int result)
    {
        if (!g_on || slot < 0 || slot >= kSlots || result < 0 || result >= R_COUNT) return;
        g_win.animRx[slot][result]++;
    }
}
