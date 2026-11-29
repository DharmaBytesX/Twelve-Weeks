// ============================================================================
//  anim-codec2.hpp -- AnimCmd v2 wire codec (protocol 52, T2R_NET_STATE2): keyframes + deltas.
//
//  Self-contained (no engine, no Windows): the game and tests/anim2_test.cpp share it.
//
//  WHAT IT CARRIES: the same list the v1 codec (anim-codec.cpp) delivers -- phases as Q8.8,
//  weights as 16 bits, everything else exact. Quantize() is that rule. The receiver's
//  list is bit-identical to Quantize(sender's list).
//
//  SECTION (bytes, inside the State2 packet):
//    u8  b0      [1:0] kind (1 = K, 2 = D, 3 = raw K), [5:2] kid (K counter mod 16)
//    u16 sendMs  low 16 bits of the sender's clock (receiver unwraps)
//    K / raw K:  u32 skelId, u8 dictEpoch, u16 sendMs high bits (the receiver's sendMs anchor)
//    bitstream (MSB first) to the end of the section
//
//  K (keyframe): the full list. Per command a prefix code, then its fields (v1 field codecs);
//    every CLIP also carries its phase step (Q8.8 change since the sender's previous frame).
//    Commands v1 sent raw (0x0F, the leg-fix IK plugin) are packed here.
//  D (delta): against the K named by kid. Same shape as the K (commands, slots, ids, modes): only
//    the fields follow, in command order: phase vs K phase + n * step, weight vs K, 0x0F d3 vs K.
//    Other shape: an edit script over the K's commands (keep run with its fields, drop run, insert
//    one command in K form), so a clip starting or ending costs its commands, not a new K.
//    Loss of a D costs that frame only; loss of a K costs the Ds up to the next K.
//  raw K: [16] dword count + dwords (the encoder refused the list).
//
//  The encoder decodes every section it writes (Rx mirror, sender's dictionary) and compares it
//  with Quantize(list); a mismatch falls back to a raw K. So a codec bug costs bytes, never a pose.
// ============================================================================
#pragma once
#include <cstdint>
#include <cstring>

namespace anim2 {

enum : uint32_t {
    OP_HEADER = 0x03, OP_TERM = 0x04, OP_CLIP = 0x07, OP_BLEND = 0x08, OP_FEATHER = 0x09,
    OP_FLIP = 0x0A, OP_MIRROR = 0x0B, OP_EMPTY = 0x0D, OP_0F = 0x0F, OP_PLUGIN = 0x19,
};
constexpr uint64_t SID_LEGFIXIK = 0xAE11F3FB9EB0B934ull;
constexpr uint32_t kMaxDw = 1280;          // kMaxAnimCmdDwords
constexpr uint32_t kMaxN = 31;             // D frames per K at most (5-bit n)
#ifndef T2R_ANIM2_SCALE
#define T2R_ANIM2_SCALE 0
#endif
constexpr uint32_t kNBits = T2R_ANIM2_SCALE ? 14 : 5;
enum : uint8_t { KIND_K = 1, KIND_D = 2, KIND_RAWK = 3 };
constexpr uint32_t kSecHeadD = 3, kSecHeadK = 10;

static inline uint32_t Op(uint32_t d0) { return d0 & 0xFFFF; }
static inline uint32_t Sz(uint32_t d0) { return d0 >> 16; }
static inline uint32_t Mk(uint32_t op, uint32_t sz) { return (sz << 16) | op; }
static inline uint32_t F2B(float f) { uint32_t u; memcpy(&u, &f, 4); return u; }
static inline float    B2F(uint32_t b) { float f; memcpy(&f, &b, 4); return f; }
static inline uint64_t U64(const uint32_t* p) { uint64_t v; memcpy(&v, p, 8); return v; }

// ---- bit I/O, MSB first ------------------------------------------------------
struct W {
    uint8_t* buf; uint32_t cap, pos; bool ok;
    W(uint8_t* b, uint32_t capBytes) : buf(b), cap(capBytes * 8u), pos(0), ok(true) {}
    void put(uint64_t v, int n) {
        if (!ok || pos + (uint32_t)n > cap) { ok = false; return; }
        for (int i = n - 1; i >= 0; --i, ++pos) {
            const uint8_t m = (uint8_t)(0x80u >> (pos & 7));
            if ((v >> i) & 1ull) buf[pos >> 3] |= m; else buf[pos >> 3] &= (uint8_t)~m;
        }
    }
};
struct R {
    const uint8_t* buf; uint32_t n, pos; bool ok;
    R(const uint8_t* b, uint32_t bits) : buf(b), n(bits), pos(0), ok(true) {}
    uint64_t get(int k) {
        if (!ok || pos + (uint32_t)k > n) { ok = false; return 0; }
        uint64_t v = 0;
        for (int i = 0; i < k; ++i, ++pos) v = (v << 1) | (uint64_t)((buf[pos >> 3] >> (7 - (pos & 7))) & 1u);
        return v;
    }
};

// ---- quantization: exactly what the v1 field codecs deliver --------------------
static inline uint32_t QPhase(uint32_t bits) {
    const float f = B2F(bits);
    if (f >= 0.0f && f < 255.99f) return F2B((float)(uint32_t)(f * 256.0f + 0.5f) * (1.0f / 256.0f));
    return bits;
}
static inline bool PhaseQ(uint32_t bits, int32_t& q) {           // bits is a Q8.8 value -> q
    const float f = B2F(bits);
    if (!(f >= 0.0f && f < 255.99f)) return false;
    const uint32_t k = (uint32_t)(f * 256.0f + 0.5f);
    if (F2B((float)k * (1.0f / 256.0f)) != bits) return false;
    q = (int32_t)k;
    return true;
}
static inline uint32_t PhaseFromQ(int32_t q) { return F2B((float)(uint32_t)q * (1.0f / 256.0f)); }
static inline uint32_t QWeight(uint32_t bits) {
    if (bits == F2B(1.0f) || bits == F2B(0.0f)) return bits;
    const float f = B2F(bits);
    if (f >= 0.0f && f <= 1.0f) return F2B((float)(uint32_t)(f * 65535.0f + 0.5f) * (1.0f / 65535.0f));
    return bits;
}
static inline bool WeightQ(uint32_t bits, uint32_t& q) {
    const float f = B2F(bits);
    if (!(f >= 0.0f && f <= 1.0f)) return false;
    const uint32_t k = (uint32_t)(f * 65535.0f + 0.5f);
    if (k > 65535u || F2B((float)k * (1.0f / 65535.0f)) != bits) return false;
    q = k;
    return true;
}
static inline uint32_t WeightFromQ(uint32_t q) { return F2B((float)q * (1.0f / 65535.0f)); }

// which commands the packer handles (everything else crosses as a RAW escape, exact)
static inline bool Packable(const uint32_t* c, uint32_t sz) {
    switch (Op(c[0])) {
    case OP_CLIP:    return sz == 6 && c[4] < 64u;
    case OP_BLEND:   return sz == 6 && c[1] < 64u && c[2] < 64u && c[3] < 64u;
    case OP_FEATHER: return sz == 12 && c[2] < 64u && c[3] < 64u && c[4] < 16u && !U64(&c[6]) && !U64(&c[8]);
    case OP_HEADER: case OP_TERM: return sz == 2;
    case OP_FLIP: case OP_MIRROR: case OP_EMPTY: return sz == 2 && c[1] < 64u;
    case OP_0F:      return sz == 4 && c[1] < 64u && c[2] < 64u;
    case OP_PLUGIN:  return sz == 10 && U64(&c[2]) == SID_LEGFIXIK && !c[1] && !c[4] && !c[5] && !c[8] && !c[9] && c[6] < 64u && c[7] < 64u;
    default:         return false;
    }
}

// in -> what the receiver will have. false = the list does not tile.
static inline bool Quantize(const uint32_t* in, uint32_t n, uint32_t* out) {
    if (n == 0 || n > kMaxDw) return false;
    memcpy(out, in, (size_t)n * 4);
    for (uint32_t i = 0; i < n; ) {
        const uint32_t sz = Sz(in[i]);
        if (sz == 0 || i + sz > n) return false;
        if (Packable(&in[i], sz)) {
            const uint32_t op = Op(in[i]);
            if (op == OP_CLIP) out[i + 5] = QPhase(in[i + 5]);
            else if (op == OP_BLEND || op == OP_FEATHER) out[i + 5] = QWeight(in[i + 5]);
        }
        i += sz;
    }
    return true;
}

// ---- fields: the dwords a D may change ---------------------------------------
enum : uint8_t { FK_PHASE = 0, FK_WEIGHT = 1, FK_D3 = 2 };
struct Field { uint16_t at; uint8_t kind; };
constexpr uint32_t kMaxFields = 512;

// fields of a (quantized) list + its shape (the list with the field dwords zeroed). false = no tile.
static inline bool Fields(const uint32_t* l, uint32_t n, Field* f, uint32_t& nf) {
    nf = 0;
    for (uint32_t i = 0; i < n; ) {
        const uint32_t sz = Sz(l[i]);
        if (sz == 0 || i + sz > n) return false;
        if (Packable(&l[i], sz)) {
            const uint32_t op = Op(l[i]);
            uint8_t k = 0xFF; uint32_t at = 0;
            if (op == OP_CLIP) { k = FK_PHASE; at = i + 5; }
            else if (op == OP_BLEND || op == OP_FEATHER) { k = FK_WEIGHT; at = i + 5; }
            else if (op == OP_0F) { k = FK_D3; at = i + 3; }
            if (k != 0xFF) { if (nf >= kMaxFields) return false; f[nf].at = (uint16_t)at; f[nf].kind = k; nf++; }
        }
        i += sz;
    }
    return true;
}
static inline bool SameShape(const uint32_t* a, uint32_t na, const uint32_t* b, uint32_t nb, const Field* f, uint32_t nf) {
    if (na != nb) return false;
    uint32_t j = 0;
    for (uint32_t i = 0; i < na; i++) {
        if (j < nf && f[j].at == i) { j++; continue; }
        if (a[i] != b[i]) return false;
    }
    return true;
}

// ---- small codes ---------------------------------------------------------------
static inline uint32_t Zig(int32_t v) { return ((uint32_t)v << 1) ^ (uint32_t)(v >> 31); }
static inline int32_t  Unzig(uint32_t u) { return (int32_t)(u >> 1) ^ -(int32_t)(u & 1); }
static inline int BitLen(uint32_t v) { int n = 0; while (v) { n++; v >>= 1; } return n; }
// step: '0' = 0, else '1' + [4] (len-1) + [len] zigzag (len 1..16); larger steps are sent as 0 (prediction off)
static inline void PutStep(W& w, int32_t s) {
    const uint32_t z = Zig(s);
    const int L = BitLen(z);
    if (z == 0 || L > 16) { w.put(0, 1); return; }
    w.put(1, 1); w.put((uint32_t)(L - 1), 4); w.put(z, L);
}
static inline int32_t StepOf(int32_t s) { const uint32_t z = Zig(s); return (z == 0 || BitLen(z) > 16) ? 0 : s; }
static inline int32_t GetStep(R& r) {
    if (!r.get(1)) return 0;
    const int L = (int)r.get(4) + 1;
    return Unzig((uint32_t)r.get(L));
}
// v1-style field codecs on the quantized value (the value IS already what crosses)
static inline void PutPhaseK(W& w, uint32_t bits) {
    int32_t q;
    if (PhaseQ(bits, q)) { w.put(1, 1); w.put((uint32_t)q, 16); return; }
    w.put(0, 1); w.put(bits, 32);
}
static inline uint32_t GetPhaseK(R& r) { return r.get(1) ? PhaseFromQ((int32_t)r.get(16)) : (uint32_t)r.get(32); }
static inline void PutWeightK(W& w, uint32_t bits) {
    uint32_t q;
    if (WeightQ(bits, q)) { w.put(1, 1); w.put(q, 16); return; }
    w.put(0, 1); w.put(bits, 32);
}
static inline uint32_t GetWeightK(R& r) { return r.get(1) ? WeightFromQ((uint32_t)r.get(16)) : (uint32_t)r.get(32); }
static inline void PutSlot(W& w, uint32_t slot, uint32_t top) {
    const int32_t d = (int32_t)top - (int32_t)slot;
    if (d >= 0 && d <= 2) { w.put((uint32_t)d, 2); return; }
    w.put(3u, 2); w.put(slot, 6);
}
static inline uint32_t GetSlot(R& r, uint32_t top) {
    const uint32_t c = (uint32_t)r.get(2);
    return c <= 2 ? top - c : (uint32_t)r.get(6);
}
static inline void PutMode(W& w, uint32_t d4) {
    if (d4 == 1u) { w.put(1, 1); return; }
    w.put(0, 1);
    if (d4 == 2u) w.put(0u, 2); else if (d4 == 6u) w.put(1u, 2); else { w.put(2u, 2); w.put(d4, 32); }
}
static inline uint32_t GetMode(R& r) {
    if (r.get(1)) return 1u;
    const uint32_t c = (uint32_t)r.get(2);
    return c == 0 ? 2u : c == 1 ? 6u : (uint32_t)r.get(32);
}
static inline void PutD3(W& w, uint32_t v) { if (v < 65536u) { w.put(0, 1); w.put(v, 16); } else { w.put(1, 1); w.put(v, 32); } }
static inline uint32_t GetD3(R& r) { return r.get(1) ? (uint32_t)r.get(32) : (uint32_t)r.get(16); }

// K command prefix codes
enum : uint32_t {
    C_CLIP, C_BLENDW, C_BLEND1, C_BLEND0, C_0F, C_LEGFIX, C_FEATHER, C_HEADER, C_TERM, C_FLIP, C_MIRROR, C_EMPTY, C_RAW, C_COUNT
};
struct Code { uint8_t bits, len; };
static const Code kCodes[C_COUNT] = {
    {0x0, 2},  {0x1, 2},  {0x4, 3},  {0x5, 3},  {0xC, 4},  {0xD, 4},          // 00 01 100 101 1100 1101
    {0x1C, 5}, {0x1D, 5}, {0x3C, 6}, {0x3D, 6}, {0x3E, 6}, {0x7E, 7}, {0x7F, 7} // 11100 11101 111100 111101 111110 1111110 1111111
};
static inline void PutCode(W& w, uint32_t c) { w.put(kCodes[c].bits, kCodes[c].len); }
static inline uint32_t GetCode(R& r) {
    uint32_t v = 0;
    for (int len = 1; len <= 7; len++) {
        v = (v << 1) | (uint32_t)r.get(1);
        if (!r.ok) return C_COUNT;
        for (uint32_t c = 0; c < C_COUNT; c++) if (kCodes[c].len == len && kCodes[c].bits == v) return c;
    }
    return C_COUNT;
}


// ---- K store (both sides): the last keyframe as the receiver has it --------------
constexpr uint32_t kMaxCmds = kMaxDw / 2;
struct KStore {
    uint32_t l[kMaxDw]; uint32_t n = 0;
    Field f[kMaxFields]; uint32_t nf = 0;
    int32_t step[kMaxFields];                  // per field (phase fields only; 0 elsewhere)
    uint16_t cmdAt[kMaxCmds]; int16_t cmdField[kMaxCmds]; uint32_t nc = 0;   // commands: start dword, field index or -1
    uint32_t hoisted = 0;                      // skel the K hoisted (inserted CLIPs in a D use it)
    uint8_t kid = 0; bool have = false;
    uint16_t msLo = 0;                         // the K's sendMs low bits (D age check)
};
static inline uint32_t FirstSkel(const uint32_t* l, uint32_t n) {
    for (uint32_t i = 0; i < n; ) { const uint32_t sz = Sz(l[i]); if (!sz || i + sz > n) return 0; if (Op(l[i]) == OP_CLIP) return l[i + 1]; i += sz; }
    return 0;
}
// fills f / nf / cmd table of K from K.l / K.n
static inline bool Index(KStore& K) {
    if (!Fields(K.l, K.n, K.f, K.nf)) return false;
    K.nc = 0;
    uint32_t fi = 0;
    for (uint32_t i = 0; i < K.n; ) {
        const uint32_t sz = Sz(K.l[i]);
        if (K.nc >= kMaxCmds) return false;
        K.cmdAt[K.nc] = (uint16_t)i;
        K.cmdField[K.nc] = (fi < K.nf && K.f[fi].at >= i && K.f[fi].at < i + sz) ? (int16_t)fi++ : (int16_t)-1;
        K.nc++;
        i += sz;
    }
    return fi == K.nf;
}

// the pose-slot cursor after a command (top-relative slot coding): writers advance it, readers and RAW do not
static inline uint32_t TopAfter(const uint32_t* c, uint32_t sz, uint32_t top) {
    if (!Packable(c, sz)) return top;
    switch (Op(c[0])) {
    case OP_CLIP: return c[4] + 1;
    case OP_BLEND: case OP_FEATHER: return c[3] + 1;
    case OP_FLIP: case OP_MIRROR: case OP_EMPTY: return c[1] + 1;
    default: return top;
    }
}
// offset of a packable command's field dword in the command (0 = none)
static inline uint32_t FieldOff(const uint32_t* c, uint32_t sz) {
    if (!Packable(c, sz)) return 0;
    switch (Op(c[0])) { case OP_CLIP: case OP_BLEND: case OP_FEATHER: return 5; case OP_0F: return 3; default: return 0; }
}

// ---- dictionary interface ---------------------------------------------------------
// TxDict: void putRef(W&, uint64_t key)  (writes [1] def, [10] idx, [64] key if def)
// RxDict: bool getRef(R&, uint64_t& key)

// one command, K form. withStep: CLIPs carry their phase step (K bodies; inserts in a D do not).
template <class TxDict>
static bool EncodeCmd(W& w, const uint32_t* c, uint32_t sz, uint32_t& top, uint32_t hoisted, bool withStep, int32_t step, TxDict& dict) {
    const uint32_t op = Op(c[0]);
    if (!Packable(c, sz)) {
        if (sz > 255) return false;
        PutCode(w, C_RAW); w.put(sz, 8);
        for (uint32_t k = 0; k < sz; k++) w.put(c[k], 32);
        return w.ok;
    }
    switch (op) {
    case OP_CLIP: {
        PutCode(w, C_CLIP);
        const bool same = c[1] == hoisted;
        w.put(same ? 1u : 0u, 1); if (!same) w.put(c[1], 32);
        dict.putRef(w, U64(&c[2]));
        PutSlot(w, c[4], top);
        PutPhaseK(w, c[5]);
        if (withStep) PutStep(w, step);
        break;
    }
    case OP_BLEND: {
        const bool w1 = c[5] == F2B(1.0f), w0 = c[5] == F2B(0.0f);
        PutCode(w, w1 ? C_BLEND1 : w0 ? C_BLEND0 : C_BLENDW);
        PutSlot(w, c[1], top); PutSlot(w, c[2], top); PutSlot(w, c[3], top);
        PutMode(w, c[4]);
        if (!w1 && !w0) PutWeightK(w, c[5]);
        break;
    }
    case OP_FEATHER: {
        PutCode(w, C_FEATHER);
        w.put(c[1] == 0u ? 1u : 0u, 1); if (c[1]) w.put(c[1], 32);
        PutSlot(w, c[2], top); PutSlot(w, c[3], top);
        w.put(c[4], 4);
        { const bool w1 = c[5] == F2B(1.0f); w.put(w1 ? 1u : 0u, 1); if (!w1) PutWeightK(w, c[5]); }
        dict.putRef(w, U64(&c[10]));
        break;
    }
    case OP_HEADER: { PutCode(w, C_HEADER); const bool s = c[1] < 64u; w.put(s ? 1u : 0u, 1); w.put(c[1], s ? 6 : 32); break; }
    case OP_TERM:   { PutCode(w, C_TERM); const bool s = c[1] < 256u; w.put(s ? 1u : 0u, 1); w.put(c[1], s ? 8 : 32); break; }
    case OP_FLIP: case OP_MIRROR: case OP_EMPTY:
        PutCode(w, op == OP_FLIP ? C_FLIP : op == OP_MIRROR ? C_MIRROR : C_EMPTY);
        PutSlot(w, c[1], top);
        break;
    case OP_0F:
        PutCode(w, C_0F);
        PutSlot(w, c[1], top); PutSlot(w, c[2], top);
        PutD3(w, c[3]);
        break;
    case OP_PLUGIN:
        PutCode(w, C_LEGFIX);
        PutSlot(w, c[6], top); PutSlot(w, c[7], top);
        break;
    default: return false;
    }
    top = TopAfter(c, sz, top);
    return w.ok;
}

// one command, K form, appended at out[o]. step: the CLIP's step (withStep), else 0.
template <class RxDict>
static bool DecodeCmd(R& r, uint32_t* out, uint32_t& o, uint32_t maxDw, uint32_t& top, uint32_t hoisted, bool withStep,
                      int32_t& step, RxDict& dict) {
    step = 0;
    auto room = [&](uint32_t k) { return o + k <= maxDw; };
    const uint32_t code = GetCode(r);
    if (!r.ok || code >= C_COUNT) return false;
    const uint32_t at = o;
    switch (code) {
    case C_CLIP: {
        const uint32_t skel = r.get(1) ? hoisted : (uint32_t)r.get(32);
        uint64_t key = 0;
        if (!r.ok || !dict.getRef(r, key)) return false;
        const uint32_t slot = GetSlot(r, top);
        const uint32_t ph = GetPhaseK(r);
        if (withStep) step = GetStep(r);
        if (!r.ok || !room(6)) return false;
        out[o++] = Mk(OP_CLIP, 6); out[o++] = skel; memcpy(&out[o], &key, 8); o += 2; out[o++] = slot; out[o++] = ph;
        break;
    }
    case C_BLENDW: case C_BLEND1: case C_BLEND0: {
        const uint32_t a = GetSlot(r, top), b = GetSlot(r, top), d = GetSlot(r, top);
        const uint32_t md = GetMode(r);
        const uint32_t wt = code == C_BLEND1 ? F2B(1.0f) : code == C_BLEND0 ? F2B(0.0f) : GetWeightK(r);
        if (!r.ok || !room(6)) return false;
        out[o++] = Mk(OP_BLEND, 6); out[o++] = a; out[o++] = b; out[o++] = d; out[o++] = md; out[o++] = wt;
        break;
    }
    case C_FEATHER: {
        const uint32_t d1 = r.get(1) ? 0u : (uint32_t)r.get(32);
        const uint32_t sa = GetSlot(r, top), sb = GetSlot(r, top);
        const uint32_t md = (uint32_t)r.get(4);
        const uint32_t wt = r.get(1) ? F2B(1.0f) : GetWeightK(r);
        uint64_t fb = 0;
        if (!r.ok || !dict.getRef(r, fb) || !room(12)) return false;
        out[o++] = Mk(OP_FEATHER, 12); out[o++] = d1; out[o++] = sa; out[o++] = sb; out[o++] = md; out[o++] = wt;
        memset(&out[o], 0, 16); o += 4;
        memcpy(&out[o], &fb, 8); o += 2;
        break;
    }
    case C_HEADER: { const uint32_t s = (uint32_t)r.get(1); const uint32_t v = (uint32_t)r.get(s ? 6 : 32); if (!r.ok || !room(2)) return false; out[o++] = Mk(OP_HEADER, 2); out[o++] = v; break; }
    case C_TERM:   { const uint32_t s = (uint32_t)r.get(1); const uint32_t v = (uint32_t)r.get(s ? 8 : 32); if (!r.ok || !room(2)) return false; out[o++] = Mk(OP_TERM, 2); out[o++] = v; break; }
    case C_FLIP: case C_MIRROR: case C_EMPTY: {
        const uint32_t slot = GetSlot(r, top);
        if (!r.ok || !room(2)) return false;
        out[o++] = Mk(code == C_FLIP ? OP_FLIP : code == C_MIRROR ? OP_MIRROR : OP_EMPTY, 2); out[o++] = slot;
        break;
    }
    case C_0F: {
        const uint32_t a = GetSlot(r, top), b = GetSlot(r, top);
        const uint32_t d3 = GetD3(r);
        if (!r.ok || !room(4)) return false;
        out[o++] = Mk(OP_0F, 4); out[o++] = a; out[o++] = b; out[o++] = d3;
        break;
    }
    case C_LEGFIX: {
        const uint32_t a = GetSlot(r, top), b = GetSlot(r, top);
        if (!r.ok || !room(10)) return false;
        out[o++] = Mk(OP_PLUGIN, 10); out[o++] = 0; memcpy(&out[o], &SID_LEGFIXIK, 8); o += 2;
        out[o++] = 0; out[o++] = 0; out[o++] = a; out[o++] = b; out[o++] = 0; out[o++] = 0;
        break;
    }
    case C_RAW: {
        const uint32_t sz = (uint32_t)r.get(8);
        if (!r.ok || sz == 0 || !room(sz)) return false;
        for (uint32_t k = 0; k < sz; k++) out[o++] = (uint32_t)r.get(32);
        if (!r.ok || Sz(out[at]) != sz) return false;
        if (Packable(&out[at], sz)) return false;          // the encoder packs these: a RAW one is not ours
        return true;                                       // top: unchanged across RAW
    }
    default: return false;
    }
    if (!Packable(&out[at], o - at)) return false;         // decoded values the encoder could not have sent
    top = TopAfter(&out[at], o - at, top);
    return true;
}

// K body (after the section head). fieldStep: per field of `l` (FK_PHASE entries used).
template <class TxDict>
static bool EncodeKBody(W& w, const uint32_t* l, uint32_t n, const int32_t* fieldStep, TxDict& dict) {
    const uint32_t hoisted = FirstSkel(l, n);
    w.put(hoisted, 32);
    uint32_t top = 0, fi = 0;
    for (uint32_t i = 0; i < n && w.ok; ) {
        const uint32_t sz = Sz(l[i]);
        if (!sz || i + sz > n) return false;
        const bool hasField = FieldOff(&l[i], sz) != 0;
        if (!EncodeCmd(w, &l[i], sz, top, hoisted, true, hasField ? fieldStep[fi] : 0, dict)) return false;
        if (hasField) fi++;
        const bool end = Op(l[i]) == OP_TERM;
        i += sz;
        if (end) return w.ok && i == n;                   // the list ends at its TERM
    }
    return false;
}
// K body -> K (list, steps, index). false on failure.
template <class RxDict>
static bool DecodeKBody(R& r, KStore& K, RxDict& dict) {
    K.hoisted = (uint32_t)r.get(32);
    uint32_t o = 0, top = 0, fi = 0;
    static int32_t steps[kMaxFields];
    for (;;) {
        const uint32_t at = o;
        int32_t st = 0;
        if (!DecodeCmd(r, K.l, o, kMaxDw, top, K.hoisted, true, st, dict)) return false;
        if (FieldOff(&K.l[at], o - at)) { if (fi >= kMaxFields) return false; steps[fi++] = st; }
        if (Op(K.l[at]) == OP_TERM) break;
    }
    K.n = o;
    if (!Index(K) || K.nf != fi) return false;
    for (uint32_t j = 0; j < fi; j++) K.step[j] = K.f[j].kind == FK_PHASE ? steps[j] : 0;
    return true;
}

// ---- D body ---------------------------------------------------------------------
// phase: '0' = predicted; '10' + [4] zigzag-1 (residual 1..16 away); '110' + [16] Q8.8; '111' + [32] exact
static inline int32_t PhasePred(int32_t step, uint32_t n) {
    if (T2R_ANIM2_SCALE) {
        const int64_t p = (int64_t)step * (int64_t)n + 128;
        return (int32_t)(p >= 0 ? p / 256 : -((255 - p) / 256));
    }
    return (int32_t)n * step;
}
static inline void PutPhaseD(W& w, uint32_t t, uint32_t k, int32_t step, uint32_t n) {
    int32_t qt, qk;
    if (PhaseQ(t, qt)) {
        if (PhaseQ(k, qk)) {
            const int32_t res = qt - (qk + PhasePred(step, n));
            if (res == 0) { w.put(0, 1); return; }
            const uint32_t z = Zig(res);
            if (z <= 16) { w.put(2, 2); w.put(z - 1, 4); return; }
        }
        w.put(6, 3); w.put((uint32_t)qt, 16); return;
    }
    w.put(7, 3); w.put(t, 32);
}
static inline bool GetPhaseD(R& r, uint32_t k, int32_t step, uint32_t n, uint32_t& t) {
    if (!r.get(1)) {
        int32_t qk; if (!PhaseQ(k, qk)) return false;
        const int32_t q = qk + PhasePred(step, n);
        if (q < 0 || q > 65535) return false;
        t = PhaseFromQ(q); return true;
    }
    if (!r.get(1)) {
        int32_t qk; if (!PhaseQ(k, qk)) return false;
        const int32_t q = qk + PhasePred(step, n) + Unzig((uint32_t)r.get(4) + 1);
        if (q < 0 || q > 65535) return false;
        t = PhaseFromQ(q); return true;
    }
    if (!r.get(1)) { t = PhaseFromQ((int32_t)r.get(16)); return true; }
    t = (uint32_t)r.get(32); return true;
}
// weight: '0' = as K; '10' + [16]; '110' = 1.0; '1110' = 0.0; '1111' + [32]
static inline void PutWeightD(W& w, uint32_t t, uint32_t k) {
    if (t == k) { w.put(0, 1); return; }
    uint32_t q;
    if (t == F2B(1.0f)) { w.put(6, 3); return; }
    if (t == F2B(0.0f)) { w.put(14, 4); return; }
    if (WeightQ(t, q)) { w.put(2, 2); w.put(q, 16); return; }
    w.put(15, 4); w.put(t, 32);
}
static inline uint32_t GetWeightD(R& r, uint32_t k) {
    if (!r.get(1)) return k;
    if (!r.get(1)) return WeightFromQ((uint32_t)r.get(16));
    if (!r.get(1)) return F2B(1.0f);
    if (!r.get(1)) return F2B(0.0f);
    return (uint32_t)r.get(32);
}
// 0x0F d3: '0' = as K; '10' + [16]; '11' + [32]
static inline void PutD3D(W& w, uint32_t t, uint32_t k) {
    if (t == k) { w.put(0, 1); return; }
    if (t < 65536u) { w.put(2, 2); w.put(t, 16); return; }
    w.put(3, 2); w.put(t, 32);
}
static inline uint32_t GetD3D(R& r, uint32_t k) {
    if (!r.get(1)) return k;
    return r.get(1) ? (uint32_t)r.get(32) : (uint32_t)r.get(16);
}
#ifdef ANIM2_BITSTATS
inline uint64_t g_bits[8], g_cnt[8], g_zero[8];   // per field kind: bits, fields, fields coded '0'
#endif
// the field of K command j, coded against K. cur = the new value.
static inline void PutFieldD(W& w, const KStore& K, uint32_t fi, uint32_t cur, uint32_t n) {
    const uint32_t at = K.f[fi].at;
#ifdef ANIM2_BITSTATS
    struct Probe { W& w; uint32_t p0; uint8_t k; ~Probe() { g_bits[k] += w.pos - p0; g_cnt[k]++; if (w.pos - p0 == 1) g_zero[k]++; } } probe{w, w.pos, K.f[fi].kind};
#endif
    switch (K.f[fi].kind) {
    case FK_PHASE:  PutPhaseD(w, cur, K.l[at], K.step[fi], n); break;
    case FK_WEIGHT: PutWeightD(w, cur, K.l[at]); break;
    default:        PutD3D(w, cur, K.l[at]); break;
    }
}
static inline bool GetFieldD(R& r, const KStore& K, uint32_t fi, uint32_t n, uint32_t& v) {
    const uint32_t at = K.f[fi].at;
    switch (K.f[fi].kind) {
    case FK_PHASE:  if (!GetPhaseD(r, K.l[at], K.step[fi], n, v)) return false; break;
    case FK_WEIGHT: v = GetWeightD(r, K.l[at]); break;
    default:        v = GetD3D(r, K.l[at]); break;
    }
    return r.ok;
}
// run length 1..: '0' + [3] (1..8), '1' + [10] (1..1024)
static inline void PutRun(W& w, uint32_t L) { if (L <= 8) { w.put(0, 1); w.put(L - 1, 3); } else { w.put(1, 1); w.put(L - 1, 10); } }
static inline uint32_t GetRun(R& r) { return r.get(1) ? (uint32_t)r.get(10) + 1 : (uint32_t)r.get(3) + 1; }

// D body: [5] n, [1] edits.
//   no edits: the K's fields in order (the shape is the K's).
//   edits: a script over the K's commands: [2] 0 keep run (+ each kept command's field, coded vs K),
//          1 drop run, 2 insert one command (K form, no step), 3 end. Shapes the K does not have cost
//          their commands, not a new K.
static inline bool SameCmd(const uint32_t* a, uint32_t sa, const uint32_t* b, uint32_t sb) {
    if (sa != sb) return false;
    const uint32_t fo = FieldOff(a, sa);
    if (fo != FieldOff(b, sb)) return false;
    for (uint32_t k = 0; k < sa; k++) if (k != fo || !fo) { if (a[k] != b[k]) return false; }
    return true;
}
constexpr uint32_t kMaxLcsCells = 160000;

template <class TxDict>
static bool EncodeDBody(W& w, const KStore& K, const uint32_t* l, uint32_t n, bool sameShape, uint32_t nn, TxDict& dict) {
    w.put(nn, kNBits);
    if (sameShape) {
        w.put(0, 1);
        for (uint32_t j = 0; j < K.nf; j++) PutFieldD(w, K, j, l[K.f[j].at], nn);
        return w.ok;
    }
    w.put(1, 1);
    // the new list's commands
    static uint16_t at[kMaxCmds]; uint32_t mc = 0;
    for (uint32_t i = 0; i < n; ) { const uint32_t sz = Sz(l[i]); if (!sz || i + sz > n || mc >= kMaxCmds) return false; at[mc++] = (uint16_t)i; i += sz; }
    const uint32_t kc = K.nc;
    if ((kc + 1) * (mc + 1) > kMaxLcsCells) return false;
    static uint16_t L[kMaxLcsCells];
    auto Lc = [&](uint32_t i, uint32_t j) -> uint16_t& { return L[i * (mc + 1) + j]; };
    auto kszOf = [&](uint32_t i) { return Sz(K.l[K.cmdAt[i]]); };
    auto szOf = [&](uint32_t j) { return Sz(l[at[j]]); };
    for (int i = (int)kc; i >= 0; i--)
        for (int j = (int)mc; j >= 0; j--) {
            if (i == (int)kc || j == (int)mc) { Lc(i, j) = 0; continue; }
            if (SameCmd(&K.l[K.cmdAt[i]], kszOf(i), &l[at[j]], szOf(j))) Lc(i, j) = (uint16_t)(Lc(i + 1, j + 1) + 1);
            else { const uint16_t a = Lc(i + 1, j), b = Lc(i, j + 1); Lc(i, j) = a > b ? a : b; }
        }
    uint32_t i = 0, j = 0, top = 0;
    while ((i < kc || j < mc) && w.ok) {
        if (i < kc && j < mc && SameCmd(&K.l[K.cmdAt[i]], kszOf(i), &l[at[j]], szOf(j)) && Lc(i, j) == Lc(i + 1, j + 1) + 1) {
            uint32_t run = 0;
            while (i + run < kc && j + run < mc && run < 1024 &&
                   SameCmd(&K.l[K.cmdAt[i + run]], kszOf(i + run), &l[at[j + run]], szOf(j + run)) &&
                   Lc(i + run, j + run) == Lc(i + run + 1, j + run + 1) + 1) run++;
            w.put(0, 2); PutRun(w, run);
            for (uint32_t k = 0; k < run; k++) {
                const uint32_t* c = &l[at[j + k]];
                const uint32_t sz = szOf(j + k);
                const int16_t fi = K.cmdField[i + k];
                if (fi >= 0) PutFieldD(w, K, (uint32_t)fi, c[FieldOff(c, sz)], nn);
                top = TopAfter(c, sz, top);
            }
            i += run; j += run;
        } else if (i < kc && (j >= mc || Lc(i + 1, j) >= Lc(i, j + 1))) {
            uint32_t run = 0;
            while (i + run < kc && run < 1024 && (j >= mc || Lc(i + run + 1, j) >= Lc(i + run, j + 1)) &&
                   !(j < mc && SameCmd(&K.l[K.cmdAt[i + run]], kszOf(i + run), &l[at[j]], szOf(j)) && Lc(i + run, j) == Lc(i + run + 1, j + 1) + 1))
                run++;
            if (!run) return false;
            w.put(1, 2); PutRun(w, run);
            i += run;
        } else {
            w.put(2, 2);
            if (!EncodeCmd(w, &l[at[j]], szOf(j), top, K.hoisted, false, 0, dict)) return false;
            j++;
        }
    }
    w.put(3, 2);
    return w.ok;
}
template <class RxDict>
static uint32_t DecodeDBody(R& r, const KStore& K, uint32_t* out, uint32_t maxDw, RxDict& dict) {
    if (!K.have) return 0;
    const uint32_t nn = (uint32_t)r.get(kNBits);
    if (!r.ok || nn == 0) return 0;
    if (!r.get(1)) {
        if (K.n > maxDw) return 0;
        memcpy(out, K.l, (size_t)K.n * 4);
        for (uint32_t j = 0; j < K.nf; j++) if (!GetFieldD(r, K, j, nn, out[K.f[j].at])) return 0;
        return r.ok ? K.n : 0;
    }
    uint32_t o = 0, i = 0, top = 0;
    for (;;) {
        const uint32_t op = (uint32_t)r.get(2);
        if (!r.ok) return 0;
        if (op == 3) break;
        if (op == 0 || op == 1) {
            const uint32_t run = GetRun(r);
            if (!r.ok || i + run > K.nc) return 0;
            if (op == 1) { i += run; continue; }
            for (uint32_t k = 0; k < run; k++, i++) {
                const uint32_t* c = &K.l[K.cmdAt[i]];
                const uint32_t sz = Sz(c[0]);
                if (o + sz > maxDw) return 0;
                memcpy(&out[o], c, (size_t)sz * 4);
                const int16_t fi = K.cmdField[i];
                if (fi >= 0 && !GetFieldD(r, K, (uint32_t)fi, nn, out[o + FieldOff(c, sz)])) return 0;
                top = TopAfter(&out[o], sz, top);
                o += sz;
            }
            continue;
        }
        int32_t st;
        if (!DecodeCmd(r, out, o, maxDw, top, K.hoisted, false, st, dict)) return 0;
    }
    // a list ends at its TERM, and only there
    for (uint32_t p = 0; p < o; ) { const uint32_t sz = Sz(out[p]); if (!sz || p + sz > o) return 0; if (Op(out[p]) == OP_TERM) return p + sz == o ? o : 0; p += sz; }
    return 0;
}

// ---- section head, for the session layer (before the decode) ---------------------------
// isK: K / raw K (skelId, epoch, the full sendMs are in it). D: only sendMs's low 16 bits; the session
// unwraps them against the sender's last full value and takes skelId / epoch from the sender's last K.
struct Head { bool ok, isK; uint8_t kind, kid; uint16_t msLo; uint32_t skelId, sendMs; uint8_t epoch; };
static inline Head Peek(const uint8_t* sec, uint32_t len) {
    Head h{};
    if (!sec || len < kSecHeadD) return h;
    h.kind = sec[0] & 3; h.kid = (sec[0] >> 2) & 15;
    memcpy(&h.msLo, sec + 1, 2);
    if (h.kind == KIND_D) { h.ok = true; return h; }
    if ((h.kind != KIND_K && h.kind != KIND_RAWK) || len < kSecHeadK) return h;
    uint16_t hi; memcpy(&hi, sec + 8, 2);
    memcpy(&h.skelId, sec + 3, 4); h.epoch = sec[7];
    h.sendMs = ((uint32_t)hi << 16) | h.msLo;
    h.isK = h.ok = true;
    return h;
}
// a D's full sendMs from its low bits and the sender's last full one (within +-32 s)
static inline uint32_t UnwrapMs(uint32_t last, uint16_t lo) { return last + (uint32_t)(int32_t)(int16_t)(uint16_t)(lo - (uint16_t)last); }

// ---- receiver: one per sender --------------------------------------------------------
struct Rx {
    KStore K;
    // Decode one section. out = the list (dwords), returns its length, 0 = rejected.
    // why: 1 = malformed, 2 = D without its K (lost / older K), 3 = K / dictionary decode failed
    template <class RxDict>
    uint32_t Decode(const uint8_t* sec, uint32_t len, uint32_t* out, uint32_t maxDw, RxDict& dict, int* why = nullptr) {
        auto fail = [&](int y) { if (why) *why = y; return 0u; };
        if (len < kSecHeadD) return fail(1);
        const uint8_t kind = sec[0] & 3, kid = (sec[0] >> 2) & 15;
        uint16_t msLo; memcpy(&msLo, sec + 1, 2);
        if (kind == KIND_D) {
            if (!K.have || K.kid != kid) return fail(2);
            if ((uint16_t)(msLo - K.msLo) >= 1000u) return fail(2);   // a D is never 1 s past its K: stale kid
            R r(sec + kSecHeadD, (len - kSecHeadD) * 8u);
            const uint32_t n = DecodeDBody(r, K, out, maxDw, dict);
            return n ? n : fail(1);
        }
        if (kind != KIND_K && kind != KIND_RAWK) return fail(1);
        if (len < kSecHeadK) return fail(1);
        R r(sec + kSecHeadK, (len - kSecHeadK) * 8u);
        K.have = false;
        if (kind == KIND_RAWK) {
            const uint32_t n = (uint32_t)r.get(16);
            if (!r.ok || n == 0 || n > kMaxDw) return fail(1);
            for (uint32_t k = 0; k < n; k++) K.l[k] = (uint32_t)r.get(32);
            if (!r.ok) return fail(1);
            K.n = n;
            if (!Index(K)) return fail(1);
            for (uint32_t j = 0; j < K.nf; j++) K.step[j] = 0;
            K.hoisted = FirstSkel(K.l, K.n);
        } else if (!DecodeKBody(r, K, dict)) return fail(3);
        if (K.n > maxDw) return fail(1);
        memcpy(out, K.l, (size_t)K.n * 4);
        K.kid = kid; K.msLo = msLo; K.have = true;
        return K.n;
    }
    void Reset() { K.have = false; }
};

// ---- sender -----------------------------------------------------------------------------
struct TxStats { uint64_t k, d, dEdit, rawk, kBytes, dBytes, dEditBytes, rawkBytes, kShape, kAge, kForced, kBigD, kCheck; };

struct Tx {
    KStore K;                                  // the last K we sent, as the receiver has it
    uint32_t prev[kMaxDw]; uint32_t prevN = 0; bool havePrev = false;
    uint32_t sinceK = 0; uint32_t kMs = 0; uint32_t kBytes = 0;
    uint8_t nextKid = 0;
    bool forceK = true;
    uint32_t keyMs = 200;                      // a K at least this often (bounds the hold after a lost K)
    TxStats st{};
    Rx mirror;                                 // self-check decoder

    void Reset() { forceK = true; havePrev = false; K.have = false; mirror.Reset(); }

    // Encode `list` into `out` (section bytes). Returns the section length, 0 on failure.
    // wantK: the caller wants a K now (dictionary keyframe, epoch change).
    // tx: the sender's dictionary (putRef); self: resolves the sender's own indices (self-check).
    // A D may define dictionary refs (inserted commands); the caller commits its pending defs for any section.
    template <class TxDict, class SelfRxDict>
    uint32_t Encode(const uint32_t* list, uint32_t n, uint32_t nowMs, uint32_t skelId, uint8_t epoch, bool wantK,
                    uint8_t* out, uint32_t cap, TxDict& tx, SelfRxDict& self) {
        static uint32_t q[kMaxDw], chk[kMaxDw];
        static Field f[kMaxFields];
        static int32_t step[kMaxFields];
        if (cap < kSecHeadK + 4) return 0;
        const uint16_t msLo = (uint16_t)nowMs;
        uint32_t nf = 0;
        if (!(Quantize(list, n, q) && Fields(q, n, f, nf))) return RawK(list, n, nowMs, skelId, epoch, out, cap);

        // ---- D? ----
        const bool age = (uint32_t)(nowMs - kMs) >= keyMs || sinceK + 1 > kMaxN;
        if (!(forceK || wantK) && K.have && !age) {
            const bool shape = SameShape(q, n, K.l, K.n, f, nf);
            tx.begin();
            W w(out + kSecHeadD, cap - kSecHeadD);
            const uint32_t nn = T2R_ANIM2_SCALE ? PhaseScale(q, n, sinceK + 1) : sinceK + 1;
            if (EncodeDBody(w, K, q, n, shape, nn, tx)) {
                const uint32_t len = kSecHeadD + (w.pos + 7) / 8;
                out[0] = (uint8_t)(KIND_D | (K.kid << 2)); memcpy(out + 1, &msLo, 2);
                if (len * 2 <= kBytes + kSecHeadD) {           // a D bigger than half a K: send a K instead
                    const uint32_t cn = mirror.Decode(out, len, chk, kMaxDw, self);
                    if (cn == n && !memcmp(chk, q, (size_t)n * 4)) {
                        sinceK = sinceK + 1;
                        if (shape) { st.d++; st.dBytes += len; } else { st.dEdit++; st.dEditBytes += len; }
                        Remember(q, n);
                        return len;
                    }
                    st.kCheck++;
                } else st.kBigD++;
            } else st.kShape++;
            tx.rollback();
        } else if (forceK || wantK) st.kForced++;
        else if (age && K.have) st.kAge++;
        else st.kShape++;

        // ---- K ----
        const bool stepOk = havePrev && SameShape(q, n, prev, prevN, f, nf);
        for (uint32_t j = 0; j < nf; j++) {
            step[j] = 0;
            int32_t a, b;
            if (stepOk && f[j].kind == FK_PHASE && PhaseQ(q[f[j].at], a) && PhaseQ(prev[f[j].at], b)) step[j] = StepOf(a - b);
        }
        const uint8_t kid = nextKid;
        out[0] = (uint8_t)(KIND_K | (kid << 2)); memcpy(out + 1, &msLo, 2); memcpy(out + 3, &skelId, 4); out[7] = epoch;
        { const uint16_t hi = (uint16_t)(nowMs >> 16); memcpy(out + 8, &hi, 2); }
        tx.begin();
        W w(out + kSecHeadK, cap - kSecHeadK);
        if (!EncodeKBody(w, q, n, step, tx)) { tx.rollback(); return RawK(list, n, nowMs, skelId, epoch, out, cap); }
        const uint32_t len = kSecHeadK + (w.pos + 7) / 8;
        const uint32_t cn = mirror.Decode(out, len, chk, kMaxDw, self);
        if (cn != n || memcmp(chk, q, (size_t)n * 4)) { st.kCheck++; tx.rollback(); return RawK(list, n, nowMs, skelId, epoch, out, cap); }
        nextKid = (uint8_t)((kid + 1) & 15);
        K = mirror.K;
        sinceK = 0; kMs = nowMs; kBytes = len; forceK = false;
        st.k++; st.kBytes += len;
        Remember(q, n);
        return len;
    }

    uint32_t PhaseScale(const uint32_t* q, uint32_t n, uint32_t frames) const {
        static int32_t cand[kMaxFields];
        uint32_t nc = 0;
        for (uint32_t i = 0; i < n; ) {
            const uint32_t sz = Sz(q[i]);
            if (!sz || i + sz > n) break;
            if (Op(q[i]) == OP_CLIP && Packable(&q[i], sz)) {
                for (uint32_t c = 0; c < K.nc; c++) {
                    const uint32_t* kc = &K.l[K.cmdAt[c]];
                    const int16_t fi = K.cmdField[c];
                    if (fi < 0 || Op(kc[0]) != OP_CLIP || kc[2] != q[i + 2] || kc[3] != q[i + 3] || kc[4] != q[i + 4]) continue;
                    int32_t a, b;
                    const int32_t st = K.step[fi];
                    if (st > 0 && PhaseQ(q[i + 5], a) && PhaseQ(kc[5], b) && a > b && nc < kMaxFields)
                        cand[nc++] = (int32_t)(((int64_t)(a - b) * 256 + st / 2) / st);
                    break;
                }
            }
            i += sz;
        }
        if (!nc) return frames * 256u;
        for (uint32_t i = 1; i < nc; i++) {
            const int32_t v = cand[i];
            uint32_t j = i;
            while (j > 0 && cand[j - 1] > v) { cand[j] = cand[j - 1]; j--; }
            cand[j] = v;
        }
        int32_t s = cand[nc / 2];
        if (s < 1) s = 1;
        if (s > 16383) s = 16383;
        return (uint32_t)s;
    }

    void Remember(const uint32_t* q, uint32_t n) { memcpy(prev, q, (size_t)n * 4); prevN = n; havePrev = true; }

    uint32_t RawK(const uint32_t* list, uint32_t n, uint32_t nowMs, uint32_t skelId, uint8_t epoch, uint8_t* out, uint32_t cap) {
        if (n == 0 || n > kMaxDw || cap < kSecHeadK + 2) return 0;
        const uint8_t kid = nextKid;
        const uint16_t msLo = (uint16_t)nowMs, msHi = (uint16_t)(nowMs >> 16);
        out[0] = (uint8_t)(KIND_RAWK | (kid << 2)); memcpy(out + 1, &msLo, 2); memcpy(out + 3, &skelId, 4); out[7] = epoch; memcpy(out + 8, &msHi, 2);
        W w(out + kSecHeadK, cap - kSecHeadK);
        w.put(n, 16);
        for (uint32_t k = 0; k < n; k++) w.put(list[k], 32);
        if (!w.ok) return 0;
        const uint32_t len = kSecHeadK + (w.pos + 7) / 8;
        struct NoDict { bool getRef(R&, uint64_t&) { return false; } } nd;
        static uint32_t chk[kMaxDw];
        if (mirror.Decode(out, len, chk, kMaxDw, nd) != n) { K.have = false; return 0; }
        nextKid = (uint8_t)((kid + 1) & 15);
        K = mirror.K;
        sinceK = 0; kMs = 0; kBytes = len; forceK = false;   // kMs 0: the next frame tries a real K
        havePrev = false;
        st.rawk++; st.rawkBytes += len;
        return len;
    }
};

} // namespace anim2
