// anim2_test.cpp -- offline check of the AnimCmd v2 codec (src/net/anim/anim-codec2.hpp) on recorded lists.
//
//   anim2_test <animdump.bin>...   (dump record: [u32 n][u32 flags][u32 ms][n dwords], pre-encode lists)
//
// Every frame is encoded and decoded through a model of the v1 reference dictionary; the decoded list must
// equal Quantize(list) bit for bit. Then the same stream runs with packet loss: every decoded list must
// still be exact (a list is either right or refused), and the refusals are counted.
#include "../src/net/anim/anim-codec2.hpp"
#include <cstdio>
#include <cstdlib>
#include <vector>
#include <unordered_map>

using namespace anim2;

namespace {

constexpr uint32_t kDictCap = 1023, kDictRepeat = 8;

// sender's dictionary: v1 rules (a key's def rides its first kDictRepeat uses, and every forced keyframe)
struct TxDict {
    std::unordered_map<uint64_t, uint32_t> idx;
    std::vector<uint64_t> keys;
    std::vector<uint32_t> sent, pend;
    bool forceDefs = false;
    void begin() { pend.assign(sent.size(), 0); }
    void rollback() { pend.assign(sent.size(), 0); }
    void commit() { for (size_t i = 0; i < pend.size() && i < sent.size(); i++) sent[i] += pend[i]; pend.assign(sent.size(), 0); }
    void putRef(W& w, uint64_t key) {
        auto it = idx.find(key);
        uint32_t i;
        if (it == idx.end()) {
            if (keys.size() >= kDictCap) { w.ok = false; return; }
            i = (uint32_t)keys.size(); idx[key] = i; keys.push_back(key); sent.push_back(0); pend.push_back(0);
        } else i = it->second;
        if (pend.size() < sent.size()) pend.resize(sent.size(), 0);
        const bool def = forceDefs || sent[i] + pend[i] < kDictRepeat;
        w.put(def ? 1u : 0u, 1); w.put(i, 10);
        if (def) { w.put(key, 64); pend[i]++; }
    }
};
// the sender resolving its own indices (self-check decode)
struct SelfDict {
    const TxDict* tx;
    bool getRef(R& r, uint64_t& key) {
        const bool def = r.get(1) != 0;
        const uint32_t i = (uint32_t)r.get(10);
        if (def) { key = r.get(64); return r.ok; }
        if (!r.ok || i >= tx->keys.size()) return false;
        key = tx->keys[i]; return true;
    }
};
// receiver's dictionary
struct RxDict {
    uint64_t key[1024]; bool have[1024] = {};
    bool getRef(R& r, uint64_t& k) {
        const bool def = r.get(1) != 0;
        const uint32_t i = (uint32_t)r.get(10);
        if (!r.ok) return false;
        if (def) { k = r.get(64); if (!r.ok) return false; key[i] = k; have[i] = true; return true; }
        if (!have[i]) return false;
        k = key[i]; return true;
    }
};

struct Frame { uint32_t flags, ms; std::vector<uint32_t> l; };

std::vector<Frame> Load(const char* path) {
    std::vector<Frame> v;
    FILE* f = nullptr; fopen_s(&f, path, "rb");
    if (!f) { printf("cannot open %s\n", path); return v; }
    for (;;) {
        uint32_t h[3];
        if (fread(h, 4, 3, f) != 3) break;
        if (h[0] == 0 || h[0] > kMaxDw) break;
        Frame fr; fr.flags = h[1]; fr.ms = h[2]; fr.l.resize(h[0]);
        if (fread(fr.l.data(), 4, h[0], f) != h[0]) break;
        v.push_back(std::move(fr));
    }
    fclose(f);
    return v;
}

uint32_t SkelOf(const std::vector<uint32_t>& l) {
    for (uint32_t i = 0; i < l.size(); ) { const uint32_t sz = Sz(l[i]); if (!sz) break; if (Op(l[i]) == OP_CLIP) return l[i + 1]; i += sz; }
    return 0;
}

// run one stream. lossPct 0 = lossless. keyMs: K interval. defMs: forced-def keyframe interval.
int Run(const std::vector<Frame>& fr, double lossPct, uint32_t keyMs, uint32_t defMs, bool verbose, unsigned seed) {
    static Tx tx; static Rx rx;
    tx = Tx(); rx = Rx(); tx.keyMs = keyMs;
    TxDict td; SelfDict sd{&td}; RxDict rd;
    static uint32_t q[kMaxDw], out[kMaxDw];
    static uint8_t sec[kMaxDw * 4 + 64];
    uint64_t bytes = 0, frames = 0, lost = 0, okN = 0, bad = 0, rejNoK = 0, rejDict = 0, rejOther = 0, maxLen = 0, quantFail = 0;
    uint32_t lastDefMs = 0; bool first = true;
    srand(seed);
    for (const Frame& f : fr) {
        const uint32_t n = (uint32_t)f.l.size();
        if (!Quantize(f.l.data(), n, q)) { quantFail++; continue; }
        bool wantK = false;
        td.forceDefs = false;
        if (first || f.ms - lastDefMs >= defMs) { td.forceDefs = true; wantK = true; lastDefMs = f.ms; first = false; }
        const uint32_t len = tx.Encode(f.l.data(), n, f.ms, SkelOf(f.l), 0, wantK, sec, sizeof sec, td, sd);
        if (!len) { printf("  encode failed at frame %llu (n %u)\n", (unsigned long long)frames, n); return 1; }
        td.commit();
        frames++; bytes += len; if (len > maxLen) maxLen = len;
        const bool drop = lossPct > 0 && (rand() % 10000) < (int)(lossPct * 100);
        if (drop) { lost++; continue; }
        int why = 0;
        const uint32_t on = rx.Decode(sec, len, out, kMaxDw, rd, &why);
        if (!on) { if (why == 2) rejNoK++; else if (why == 3) rejDict++; else rejOther++; continue; }
        if (on != n || memcmp(out, q, (size_t)n * 4)) {
            bad++;
            if (bad <= 3) {
                printf("  MISMATCH frame %llu kind %u n %u/%u\n", (unsigned long long)frames, sec[0] & 3, on, n);
                for (uint32_t i = 0; i < n && i < on; i++) if (out[i] != q[i]) { printf("    dw %u: got %08x want %08x (cmd op at?)\n", i, out[i], q[i]); break; }
            }
            continue;
        }
        okN++;
    }
    const TxStats& s = tx.st;
    printf("  loss %4.1f%% key %ums: %llu frames, avg %.1f B (max %llu) | K %llu avg %.1f B, D %llu avg %.1f B, edit D %llu avg %.1f B, rawK %llu avg %.1f B\n",
           lossPct, keyMs, (unsigned long long)frames, frames ? (double)bytes / frames : 0.0, (unsigned long long)maxLen,
           (unsigned long long)s.k, s.k ? (double)s.kBytes / s.k : 0.0, (unsigned long long)s.d, s.d ? (double)s.dBytes / s.d : 0.0,
           (unsigned long long)s.dEdit, s.dEdit ? (double)s.dEditBytes / s.dEdit : 0.0,
           (unsigned long long)s.rawk, s.rawk ? (double)s.rawkBytes / s.rawk : 0.0);
    if (verbose)
        printf("     K causes: shape %llu, age %llu, forced %llu, big D %llu, self-check %llu | quantize refused %llu\n",
               (unsigned long long)s.kShape, (unsigned long long)s.kAge, (unsigned long long)s.kForced, (unsigned long long)s.kBigD,
               (unsigned long long)s.kCheck, (unsigned long long)quantFail);
    printf("     delivered %llu exact, %llu WRONG | lost %llu, refused: no K %llu, dictionary %llu, other %llu\n",
           (unsigned long long)okN, (unsigned long long)bad, (unsigned long long)lost, (unsigned long long)rejNoK,
           (unsigned long long)rejDict, (unsigned long long)rejOther);
    return bad || (lossPct == 0 && (rejNoK || rejDict || rejOther)) ? 1 : 0;
}

} // namespace

int main(int argc, char** argv) {
    int fails = 0;
    for (int a = 1; a < argc; a++) {
        const std::vector<Frame> fr = Load(argv[a]);
        if (fr.empty()) { fails++; continue; }
        uint64_t dw = 0; for (const Frame& f : fr) dw += f.l.size();
        const double secs = (fr.back().ms - fr.front().ms) / 1000.0;
        printf("%s: %zu frames over %.1f s (%.1f fps), %.1f dwords/frame\n", argv[a], fr.size(), secs, secs > 0 ? fr.size() / secs : 0.0,
               (double)dw / fr.size());
        fails += Run(fr, 0, 200, 1500, true, 1);
        fails += Run(fr, 0, 100, 1500, false, 1);
        fails += Run(fr, 0, 400, 1500, false, 1);
        fails += Run(fr, 2, 200, 1500, false, 2);
        fails += Run(fr, 10, 200, 1500, false, 3);
        // hostile input: every section with random bit flips / truncation must decode or refuse, never crash or overrun
        {
            static Tx tx; static Rx rx; tx = Tx(); rx = Rx();
            TxDict td; SelfDict sd{&td}; RxDict rd;
            static uint8_t sec[kMaxDw * 4 + 64], bad[kMaxDw * 4 + 64];
            static uint32_t out[kMaxDw];
            uint64_t tried = 0, took = 0;
            srand(7);
            for (const Frame& f : fr) {
                const uint32_t len = tx.Encode(f.l.data(), (uint32_t)f.l.size(), f.ms, SkelOf(f.l), 0, false, sec, sizeof sec, td, sd);
                td.commit();
                if (!len) continue;
                rx.Decode(sec, len, out, kMaxDw, rd);              // keep the receiver in step
                for (int t = 0; t < 8; t++) {
                    memcpy(bad, sec, len);
                    uint32_t bl = len;
                    if (t & 1) bl = (uint32_t)(rand() % len + 1);
                    for (int k = 0; k < 1 + t; k++) bad[rand() % bl] ^= (uint8_t)(1u << (rand() % 8));
                    Rx probe = rx;                                 // a copy: the real stream continues untouched
                    RxDict pd = rd;
                    tried++;
                    if (probe.Decode(bad, bl, out, kMaxDw, pd)) took++;
                }
            }
            printf("  fuzz: %llu corrupted sections, %llu decoded to some list (AnimListValid gates those), no crash\n",
                   (unsigned long long)tried, (unsigned long long)took);
        }
    }
#ifdef ANIM2_BITSTATS
    for (int k = 0; k < 3; k++)
        printf("D field kind %d: %llu fields, %.2f bits avg, %.1f%% coded 0\n", k, (unsigned long long)g_cnt[k],
               g_cnt[k] ? (double)g_bits[k] / g_cnt[k] : 0.0, g_cnt[k] ? 100.0 * g_zero[k] / g_cnt[k] : 0.0);
#endif
    printf(fails ? "FAILED (%d)\n" : "all ok\n", fails);
    return fails ? 1 : 0;
}
