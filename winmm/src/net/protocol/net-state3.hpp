#pragma once
// ============================================================================
//  net-state3.hpp -- packed State (msg 5) wire layout, protocol 72 (T2R_NET_PACK).
//
//  Same contract as net-state2.hpp: the receiver unpacks into the unchanged
//  PlayerNetState, every packed form is self-validating (the sender decodes its
//  own packet and sends the all-raw form if anything is out of tolerance), and
//  each packet is self-contained except for two slow fields (below), so a lost
//  packet costs nothing and the hub can read and forward any packet as it is.
//
//  The fixed part is a bitstream (MSB first) instead of whole bytes:
//    body:  eventBytes (u8 < 128 | u8 0x80 + low 7 bits, u8 >> 7)
//           bits, zero-padded to a byte:
//             [1] A        an AnimCmd section follows the bits
//             [1] hp8      ? [8] health as a whole number 0..255 : [32] f32 bits
//             [2] pos      0: 3 x [20] mm  1: 3 x [24] mm  2: 3 x [32] f32
//             [2] rot      0: zero  1: yaw only [17] angle  2: [40] q40  3: 4 x [32]
//             [1] flagsRaw ? 13 x [8] : [12] (11 bools, aimSideLeft) + ik ([1] 0/255 ? [1] is255 : [8])
//             [1] shots    ? [5] n-1 + [n] shotCount : 0
//             [2] weapon   0: zero  1: same  2: [64]
//             [2] melee    0: zero  1: same  2: [64]  3: = weaponId
//             [2] cam      0: zero  1: ([1] ? 3 x [13] : 3 x [16]) mm from pos + [40] q40  2: 7 x [32]
//             [1] spineRaw ? 20 x [32] : per bone [1] present, [1] q40 ? [40] : [1] w<0 + 3 x [10]
//           A ? section length (as eventBytes) + section (anim-codec2.hpp)
//           event block (eventBytes)
//
//  "same" (weapon, melee): the value has not changed in the last kSlowWindow
//  sequences. The sender sends the full value for kSlowWindow sequences after
//  every change and on every kSlowWindow-th sequence. A receiver takes "same"
//  only if its copy is from no more than kSlowWindow sequences back; otherwise
//  it keeps its copy until the next full value (at most kSlowWindow later).
//  The hub never needs these two fields.
//
//  small spine quat: q / sign(w), the vector part in [-0.25, 0.25] as 10 bits each
//  (max error ~0.05 degrees). yaw: 2 * atan2(y, w) over [-2pi, 2pi) as 17 bits.
// ============================================================================
#include "net-state2.hpp"

namespace state3 {

    using state2::AllZero;
    using state2::Finite;
    using state2::kFlagBytes;
    using state2::kMaxAnimSection;
    using state2::kWeaponIkByte;
    using state2::QuatPack;
    using state2::QuatUnpack;
    using state2::UnitQuat;

    constexpr uint32_t kSlowWindow = 12;

    // worst case: every field raw
    constexpr size_t kMaxBits = 1 + (1 + 32) + (2 + 96) + (2 + 128) + (1 + 104) + (1 + 5 + 32) + (2 + 64) + (2 + 64) + (2 + 224) + (1 + 640);
    constexpr size_t kMaxFixed = 2 + (kMaxBits + 7) / 8 + 2;          // eventBytes + bits + section length
    constexpr size_t kMaxBody = kMaxFixed + kMaxAnimSection + sizeof(PlayerNetState::eventBuf);
    static_assert(sizeof(NetPacketHeader) + kMaxBody <= 4096, "a State with its AnimCmd section must fit the relay's 4096 B payload");
    constexpr size_t kHeadBytes = 2;                                  // eventBytes (1) + at least one byte of bits

    // ---- MSB-first bit writer / reader ----
    struct BW {
        uint8_t* p; size_t cap; size_t bit; bool ok;
        void put(uint64_t v, int n)
        {
            for (int i = n - 1; i >= 0; --i) {
                const size_t by = bit >> 3;
                if (by >= cap) { ok = false; return; }
                if (!(bit & 7)) p[by] = 0;
                if ((v >> i) & 1u) p[by] |= (uint8_t)(0x80u >> (bit & 7));
                bit++;
            }
        }
        void f32(float f) { uint32_t u; memcpy(&u, &f, 4); put(u, 32); }
        void sgn(int64_t v, int n) { put((uint64_t)v & ((1ull << n) - 1), n); }
        size_t bytes() const { return (bit + 7) >> 3; }
    };
    struct BR {
        const uint8_t* p; size_t len; size_t bit; bool ok;
        uint64_t get(int n)
        {
            uint64_t v = 0;
            for (int i = 0; i < n; i++) {
                const size_t by = bit >> 3;
                if (by >= len) { ok = false; return 0; }
                v = (v << 1) | ((p[by] >> (7 - (bit & 7))) & 1u);
                bit++;
            }
            return v;
        }
        float f32() { const uint32_t u = (uint32_t)get(32); float f; memcpy(&f, &u, 4); return f; }
        int64_t sgn(int n) { uint64_t u = get(n); if (u & (1ull << (n - 1))) u |= ~((1ull << n) - 1); return (int64_t)u; }
        size_t bytes() const { return (bit + 7) >> 3; }
    };

    // ---- slow fields (weapon, melee) ----
    struct SlowTx {                          // sender: last value and the sequence it last changed at
        uint64_t w = 0, m = 0;
        uint32_t wChg = 0, mChg = 0;
        bool have = false;
        void Note(const PlayerNetState& s, uint32_t seq)
        {
            if (!have || s.weaponId != w) { w = s.weaponId; wChg = seq; }
            if (!have || s.meleeAction != m) { m = s.meleeAction; mChg = seq; }
            have = true;
        }
        bool Full(uint32_t chg, uint32_t seq) const { return !have || (uint32_t)(seq - chg) < kSlowWindow || (seq % kSlowWindow) == 0; }
    };
    struct SlowRx {                          // receiver: the copy and the newest sequence it is known good at
        uint64_t w = 0, m = 0;
        uint32_t wSeq = 0, mSeq = 0;
        bool wHave = false, mHave = false;
        static SlowRx From(const PlayerNetState& s, uint32_t seq)
        {
            SlowRx r; r.w = s.weaponId; r.m = s.meleeAction; r.wSeq = r.mSeq = seq; r.wHave = r.mHave = true; return r;
        }
    };

    inline void PutLen(BW& w, uint32_t n)
    {
        if (n < 128) w.put(n, 8);
        else { w.put(0x80u | (n & 0x7Fu), 8); w.put(n >> 7, 8); }
    }

    inline bool HpSmall(float h, uint32_t* k)
    {
        if (!Finite(h) || h < 0.0f || h > 255.0f) return false;
        const uint32_t i = (uint32_t)h;
        const float f = (float)i;
        if (memcmp(&f, &h, 4) != 0) return false;                     // whole number, and not -0.0
        *k = i;
        return true;
    }

    inline bool MmIn(float f, double lim) { return state2::MmOk(f, lim); }
    inline bool YawOnly(const float* q) { return q[0] == 0.0f && q[2] == 0.0f && UnitQuat(q); }

    constexpr double kPi = 3.14159265358979323846;
    constexpr uint32_t kYawSteps = 1u << 17;
    inline uint32_t YawPack(const float* q)
    {
        const double th = 2.0 * std::atan2((double)q[1], (double)q[3]);          // (-2pi, 2pi]
        long k = std::lround((th + 2.0 * kPi) / (4.0 * kPi) * kYawSteps);
        return (uint32_t)((k % (long)kYawSteps + (long)kYawSteps) % (long)kYawSteps);
    }
    inline void YawUnpack(uint32_t k, float* q)
    {
        const double th = (double)k * (4.0 * kPi) / kYawSteps - 2.0 * kPi;
        q[0] = 0.0f; q[1] = (float)std::sin(th * 0.5); q[2] = 0.0f; q[3] = (float)std::cos(th * 0.5);
    }

    constexpr double kSmallLim = 0.25;
    constexpr int kSmallMax = 1023;
    inline bool SmallQuat(const float* q, uint32_t* out)                        // sign bit + 3 x 10 bits
    {
        double v[4] = { q[0], q[1], q[2], q[3] };
        const double n = std::sqrt(v[0] * v[0] + v[1] * v[1] + v[2] * v[2] + v[3] * v[3]);
        if (!(n > 0.0)) return false;
        const bool neg = v[3] < 0.0;
        uint32_t o = neg ? 1u : 0u;
        for (int i = 0; i < 3; i++) {
            const double x = (neg ? -v[i] : v[i]) / n;
            if (std::fabs(x) > kSmallLim) return false;
            long qi = std::lround((x + kSmallLim) / (2.0 * kSmallLim) * kSmallMax);
            if (qi < 0) qi = 0;
            if (qi > kSmallMax) qi = kSmallMax;
            o = (o << 10) | (uint32_t)qi;
        }
        *out = o;
        return true;
    }
    inline void SmallUnpack(uint32_t b, float* q)
    {
        const bool neg = (b >> 30) & 1u;
        double v[3], s = 0.0;
        for (int i = 0; i < 3; i++) {
            const uint32_t qi = (b >> (20 - 10 * i)) & 0x3FFu;
            v[i] = (double)qi / kSmallMax * (2.0 * kSmallLim) - kSmallLim;
            s += v[i] * v[i];
        }
        const double w = std::sqrt(s < 1.0 ? 1.0 - s : 0.0);
        const double g = neg ? -1.0 : 1.0;
        q[0] = (float)(g * v[0]); q[1] = (float)(g * v[1]); q[2] = (float)(g * v[2]); q[3] = (float)(g * w);
    }

    // one encode; raw = the all-raw form (exact by construction)
    inline bool PackOnce(const PlayerNetState& s, const SlowTx* tx, uint32_t seq, const uint8_t* events, uint16_t eventBytes,
                         uint8_t* out, size_t cap, size_t* outLen, bool raw, const uint8_t* anim, uint16_t animLen)
    {
        BW h{ out, cap, 0, true };
        PutLen(h, eventBytes);
        if (!h.ok) return false;
        const size_t head = h.bytes();
        BW w{ out + head, cap - head, 0, true };
        w.put(animLen ? 1u : 0u, 1);
        uint32_t hk = 0;
        if (!raw && HpSmall(s.health, &hk)) { w.put(1, 1); w.put(hk, 8); }
        else { w.put(0, 1); w.f32(s.health); }

        const float* pos = &s.posX;
        int pm = 2;
        if (!raw) {
            if (MmIn(pos[0], 524287.0) && MmIn(pos[1], 524287.0) && MmIn(pos[2], 524287.0)) pm = 0;
            else if (MmIn(pos[0], 8388607.0) && MmIn(pos[1], 8388607.0) && MmIn(pos[2], 8388607.0)) pm = 1;
        }
        w.put((uint32_t)pm, 2);
        for (int i = 0; i < 3; i++) {
            if (pm == 2) w.f32(pos[i]);
            else w.sgn(state2::Mm(pos[i]), pm == 0 ? 20 : 24);
        }

        const float* rot = &s.rotX;
        if (AllZero(rot, 4)) w.put(0, 2);
        else if (!raw && YawOnly(rot)) { w.put(1, 2); w.put(YawPack(rot), 17); }
        else if (!raw && UnitQuat(rot)) { w.put(2, 2); w.put(QuatPack(rot), 40); }
        else { w.put(3, 2); for (int i = 0; i < 4; i++) w.f32(rot[i]); }

        const uint8_t* fl = &s.isAiming;
        bool flRaw = raw;
        for (int i = 0; i < (int)kFlagBytes && !flRaw; i++) if (i != kWeaponIkByte && fl[i] > 1) flRaw = true;
        w.put(flRaw ? 1u : 0u, 1);
        if (flRaw) for (int i = 0; i < (int)kFlagBytes; i++) w.put(fl[i], 8);
        else {
            uint32_t bits = 0;
            for (int i = 0; i < 11; i++) if (fl[i]) bits |= 1u << i;
            if (s.aimSideLeft) bits |= 1u << 11;
            w.put(bits, 12);
            if (s.weaponIk == 0 || s.weaponIk == 255) { w.put(1, 1); w.put(s.weaponIk == 255 ? 1u : 0u, 1); }
            else { w.put(0, 1); w.put(s.weaponIk, 8); }
        }

        if (s.shotCount) {
            int n = 32;
            while (n > 1 && !((s.shotCount >> (n - 1)) & 1u)) n--;
            w.put(1, 1); w.put((uint32_t)(n - 1), 5); w.put(s.shotCount, n);
        }
        else w.put(0, 1);

        const bool fullW = !tx || tx->Full(tx->wChg, seq);
        if (!s.weaponId) w.put(0, 2);
        else if (!fullW) w.put(1, 2);
        else { w.put(2, 2); w.put(s.weaponId, 64); }
        const bool fullM = !tx || tx->Full(tx->mChg, seq);
        if (s.meleeAction && s.meleeAction == s.weaponId) w.put(3, 2);
        else if (!s.meleeAction) w.put(0, 2);
        else if (!fullM) w.put(1, 2);
        else { w.put(2, 2); w.put(s.meleeAction, 64); }

        const float* cam = &s.camPosX;
        if (AllZero(cam, 7)) w.put(0, 2);
        else {
            const bool pr = (pm == 2);
            int32_t d[3] = {};
            bool relOk = !raw && UnitQuat(&s.camRotX);
            for (int i = 0; i < 3 && relOk; i++) {
                if (!Finite(cam[i]) || !Finite(pos[i])) { relOk = false; break; }
                const double dd = ((double)cam[i] - state2::PosBase(pos[i], pr)) * 1000.0;
                if (std::fabs(dd) >= 32767.0) { relOk = false; break; }
                d[i] = state2::MmD((double)cam[i] - state2::PosBase(pos[i], pr));
            }
            if (relOk) {
                w.put(1, 2);
                const bool shortRel = d[0] > -4096 && d[0] < 4096 && d[1] > -4096 && d[1] < 4096 && d[2] > -4096 && d[2] < 4096;
                w.put(shortRel ? 1u : 0u, 1);
                for (int i = 0; i < 3; i++) w.sgn(d[i], shortRel ? 13 : 16);
                w.put(QuatPack(&s.camRotX), 40);
            }
            else { w.put(2, 2); for (int i = 0; i < 7; i++) w.f32(cam[i]); }
        }

        bool spRaw = raw;
        for (int k = 0; k < 5 && !spRaw; k++) {
            const float* q = &s.animSpine[k * 4];
            if (!AllZero(q, 4) && !UnitQuat(q)) spRaw = true;
        }
        w.put(spRaw ? 1u : 0u, 1);
        if (spRaw) for (int i = 0; i < 20; i++) w.f32(s.animSpine[i]);
        else for (int k = 0; k < 5; k++) {
            const float* q = &s.animSpine[k * 4];
            if (AllZero(q, 4)) { w.put(0, 1); continue; }
            w.put(1, 1);
            uint32_t sb = 0;
            if (SmallQuat(q, &sb)) { w.put(0, 1); w.put(sb, 31); }
            else { w.put(1, 1); w.put(QuatPack(q), 40); }
        }
        if (!w.ok) return false;

        size_t n = head + w.bytes();
        if (animLen) {
            BW l{ out + n, cap - n, 0, true };
            PutLen(l, animLen);
            if (!l.ok) return false;
            n += l.bytes();
            if (n + animLen > cap) return false;
            memcpy(out + n, anim, animLen);
            n += animLen;
        }
        if (n + eventBytes > cap) return false;
        if (eventBytes) memcpy(out + n, events, eventBytes);
        *outLen = n + eventBytes;
        return true;
    }

    // Unpack a body into `st`. False = malformed: drop the packet. rx / seq: the sender's slow-field copy (nullptr:
    // "same" leaves weaponId / meleeAction as zero). stale: a "same" field could not be confirmed (the copy was kept).
    inline bool Unpack(const uint8_t* body, size_t len, PlayerNetState& st, const uint8_t** anim = nullptr, uint16_t* animLen = nullptr,
                       SlowRx* rx = nullptr, uint32_t seq = 0, bool* stale = nullptr)
    {
        if (anim) *anim = nullptr;
        if (animLen) *animLen = 0;
        if (stale) *stale = false;
        memset(&st, 0, offsetof(PlayerNetState, eventBuf));
        if (len < kHeadBytes) return false;
        size_t o = 0;
        uint32_t ev = body[o++];
        if (ev & 0x80u) { if (o >= len) return false; ev = (ev & 0x7Fu) | ((uint32_t)body[o++] << 7); }
        if (ev > sizeof st.eventBuf || o + ev > len) return false;
        const size_t fixedEnd = len - ev;
        BR r{ body + o, fixedEnd - o, 0, true };
        const bool hasA = r.get(1) != 0;
        if (r.get(1)) st.health = (float)r.get(8); else st.health = r.f32();
        const uint32_t pm = (uint32_t)r.get(2);
        if (pm == 3) return false;
        float* pos = &st.posX;
        for (int i = 0; i < 3; i++) {
            if (pm == 2) pos[i] = r.f32();
            else pos[i] = (float)((double)r.sgn(pm == 0 ? 20 : 24) / 1000.0);
        }
        switch (r.get(2)) {
        case 0: break;
        case 1: YawUnpack((uint32_t)r.get(17), &st.rotX); break;
        case 2: QuatUnpack(r.get(40), &st.rotX); break;
        default: for (int i = 0; i < 4; i++) (&st.rotX)[i] = r.f32(); break;
        }
        uint8_t* fl = &st.isAiming;
        if (r.get(1)) for (int i = 0; i < (int)kFlagBytes; i++) fl[i] = (uint8_t)r.get(8);
        else {
            const uint32_t bits = (uint32_t)r.get(12);
            for (int i = 0; i < 11; i++) fl[i] = (bits >> i) & 1u;
            st.aimSideLeft = (bits >> 11) & 1u;
            if (r.get(1)) st.weaponIk = r.get(1) ? 255 : 0;
            else st.weaponIk = (uint8_t)r.get(8);
        }
        if (r.get(1)) { const int n = (int)r.get(5) + 1; st.shotCount = (uint32_t)r.get(n); }

        bool stW = false, stM = false;
        const uint32_t wc = (uint32_t)r.get(2);
        if (wc == 3) return false;
        uint64_t wv = 0;
        bool wExact = true;
        if (wc == 2) wv = r.get(64);
        else if (wc == 1) {
            if (rx && rx->wHave && (uint32_t)(seq - rx->wSeq) <= kSlowWindow) wv = rx->w;
            else { wv = rx ? rx->w : 0; wExact = false; stW = true; }
        }
        const uint32_t mc = (uint32_t)r.get(2);
        uint64_t mv = 0;
        bool mExact = true;
        if (mc == 2) mv = r.get(64);
        else if (mc == 3) { mv = wv; mExact = wExact; }
        else if (mc == 1) {
            if (rx && rx->mHave && (uint32_t)(seq - rx->mSeq) <= kSlowWindow) mv = rx->m;
            else { mv = rx ? rx->m : 0; mExact = false; stM = true; }
        }
        st.weaponId = wv;
        st.meleeAction = mv;

        float* cam = &st.camPosX;
        switch (r.get(2)) {
        case 0: break;
        case 1: {
            const int nb = r.get(1) ? 13 : 16;
            int64_t d[3];
            for (int i = 0; i < 3; i++) d[i] = r.sgn(nb);
            for (int i = 0; i < 3; i++) cam[i] = (float)((double)pos[i] + (double)d[i] / 1000.0);
            QuatUnpack(r.get(40), &st.camRotX);
            break;
        }
        case 2: for (int i = 0; i < 7; i++) cam[i] = r.f32(); break;
        default: return false;
        }
        if (r.get(1)) for (int i = 0; i < 20; i++) st.animSpine[i] = r.f32();
        else for (int k = 0; k < 5; k++) {
            if (!r.get(1)) continue;
            if (r.get(1)) QuatUnpack(r.get(40), &st.animSpine[k * 4]);
            else SmallUnpack((uint32_t)r.get(31), &st.animSpine[k * 4]);
        }
        if (!r.ok) return false;
        size_t n = o + r.bytes();
        if (hasA) {
            if (n >= fixedEnd) return false;
            uint32_t al = body[n++];
            if (al & 0x80u) { if (n >= fixedEnd) return false; al = (al & 0x7Fu) | ((uint32_t)body[n++] << 7); }
            if (al == 0 || al > kMaxAnimSection || n + al > fixedEnd) return false;
            if (anim) *anim = body + n;
            if (animLen) *animLen = (uint16_t)al;
            n += al;
        }
        if (n != fixedEnd) return false;
        st.eventBytes = (uint16_t)ev;
        if (ev) memcpy(st.eventBuf, body + fixedEnd, ev);

        // commit the slow-field copy: an exact value at a sequence not older than the copy's
        if (rx) {
            if (wExact && (!rx->wHave || (int32_t)(seq - rx->wSeq) >= 0)) { rx->w = wv; rx->wSeq = seq; rx->wHave = true; }
            if (mExact && (!rx->mHave || (int32_t)(seq - rx->mSeq) >= 0)) { rx->m = mv; rx->mSeq = seq; rx->mHave = true; }
        }
        if (stale) *stale = stW || stM;
        return true;
    }

    // Pack `s` (sequence `seq`, slow-field tracker `tx`, already Note()d for this seq) with an event block and an
    // optional AnimCmd section. Returns the body length, 0 if it does not fit.
    inline size_t Pack(const PlayerNetState& s, const SlowTx* tx, uint32_t seq, const uint8_t* events, uint16_t eventBytes,
                       uint8_t* out, size_t cap, bool* rawFallback = nullptr, uint8_t* why = nullptr,
                       const uint8_t* anim = nullptr, uint16_t animLen = 0)
    {
        if (rawFallback) *rawFallback = false;
        if (why) *why = 0;
        if (animLen > kMaxAnimSection || !anim) animLen = 0;
        for (int pass = 0; pass < 2; pass++) {
            size_t n = 0;
            if (!PackOnce(s, tx, seq, events, eventBytes, out, cap, &n, pass == 1, anim, animLen)) return 0;
            static PlayerNetState chk;                                  // game thread only
            SlowRx hint = SlowRx::From(s, seq);
            if (!Unpack(out, n, chk, nullptr, nullptr, &hint, seq)) { if (why && pass == 0) *why = 0x80; continue; }
            const uint8_t bad = state2::CloseEnoughWhy(s, chk);
            if (!bad && chk.eventBytes == eventBytes) {
                if (rawFallback) *rawFallback = (pass == 1);
                return n;
            }
            if (why && pass == 0) *why = bad ? bad : 0x80;
        }
        return 0;
    }
}
