#pragma once
// ============================================================================
//  net-state2.hpp -- packed State (msg 5) wire layout, protocol 52 (T2R_NET_STATE2).
//
//  The receiver unpacks into the unchanged PlayerNetState before anything reads
//  it, so every consumer (NetPlayer::PushState, the ext's apply hook, the record
//  offsets) sees the same struct as before. Only the bytes on the wire change.
//
//  Every field is ABSOLUTE in every packet (no baseline, no cache), so a lost
//  packet heals on the next one and the hub can store / forward any packet.
//  Every packed form is SELF-VALIDATING: a value the compact form cannot carry
//  (out of range, not a unit quat, a flag byte > 1, NaN) is sent as its raw
//  bytes under a mask bit, and the sender checks the whole packet decodes back
//  within tolerance (else it sends the all-raw form). Little endian throughout.
//
//  body:
//    +0  u16 eventBytes             (event block length; the block is the body's tail)
//    +2  u16 mask                   (S2_* below)
//    +4  f32 health                 (exact)
//    +8  pos     P_RAW ? 3 x f32 : 3 x i24 millimetres
//        rot     R_ZERO ? - : R_RAW ? 4 x f32 : q40
//        flags   F_RAW ? 13 bytes (isAiming..aimSideLeft) : u16 bits (11 bools + aimSideLeft at bit 11) + u8 weaponIk
//        u32 shotCount
//        weapon  W ? u64 weaponId
//        melee   M ? u64 meleeAction : MEQW ? = weaponId : 0
//        cam     C ? (C_RAW ? 7 x f32 : 3 x i16 mm relative to pos + q40) : all zero
//        spine   S_RAW ? 20 x f32 : for k 0..4: S0 << k ? q40 : 0,0,0,0
//    then the event block (eventBytes)
//
//  q40 = 40 bits: [1:0] index of the largest |component|, [2] sign of it (the
//  sender's hemisphere is kept, so interpolation sees no sign flips), [14:3]
//  [26:15] [38:27] the other three in [-1/sqrt2, 1/sqrt2] as 12 bits. Max error
//  ~0.04 degrees.
// ============================================================================
#include <cmath>
#include <cstdint>
#include <cstring>
#include "net-protocol.hpp"

namespace state2 {

    enum : uint16_t {
        S2_P_RAW = 1u << 0, S2_R_RAW = 1u << 1, S2_R_ZERO = 1u << 2, S2_F_RAW = 1u << 3,
        S2_W = 1u << 4, S2_M = 1u << 5, S2_MEQW = 1u << 6, S2_C = 1u << 7, S2_C_RAW = 1u << 8,
        S2_S_RAW = 1u << 9, S2_S0 = 1u << 10,   // S0..S4 = bits 10..14
#if T2R_NET_PACK
        S2_A = 1u << 15,                        // the frame's AnimCmd section rides here (anim-codec2.hpp)
        S2_KNOWN = 0xFFFFu,
#else
        S2_KNOWN = 0x7FFFu,
#endif
    };
    constexpr size_t kHeadBytes = 8;                                  // eventBytes, mask, health
    constexpr size_t kMaxFixed = kHeadBytes + 12 + 16 + 13 + 4 + 8 + 8 + 28 + 80;   // 177
#if T2R_NET_PACK
    // T2R_NET_PACK: after the spine, S2_A ? (u8 len < 128 | u8 0x80 + len low 7 bits, u8 len >> 7) + section : nothing.
    // The section is part of the fixed part, so a forward without events (eventBytes 0, tail cut) keeps it.
    // The whole datagram must fit the relay's 4096-byte payload with a full event block, so the section is capped
    // (a packed keyframe is ~300 B; only a list the codec refuses goes raw, 10 + 2 + 4 bytes per dword).
    constexpr size_t kMaxAnimSection = 2880;
    constexpr size_t kMaxBody = kMaxFixed + 2 + kMaxAnimSection + sizeof(PlayerNetState::eventBuf);
    static_assert(sizeof(NetPacketHeader) + kMaxBody <= 4096, "a State with its AnimCmd section must fit the relay's 4096 B payload");
#else
    constexpr size_t kMaxBody = kMaxFixed + sizeof(PlayerNetState::eventBuf);
#endif
    constexpr size_t kFlagBytes = offsetof(PlayerNetState, weaponId) - offsetof(PlayerNetState, isAiming);   // 13
    static_assert(kFlagBytes == 13, "isAiming..aimSideLeft");
    constexpr int kWeaponIkByte = 11;                                 // weaponIk inside the 13 flag bytes

    // ---- little-endian byte writer / reader ----
    struct W {
        uint8_t* p; size_t cap, n; bool ok;
        void bytes(const void* s, size_t k) { if (n + k > cap) { ok = false; return; } memcpy(p + n, s, k); n += k; }
        void u8(uint8_t v) { bytes(&v, 1); }
        void u16(uint16_t v) { bytes(&v, 2); }
        void u32(uint32_t v) { bytes(&v, 4); }
        void u64(uint64_t v) { bytes(&v, 8); }
        void f32(float v) { bytes(&v, 4); }
        void i24(int32_t v) { const uint32_t u = (uint32_t)v; const uint8_t b[3] = { (uint8_t)u, (uint8_t)(u >> 8), (uint8_t)(u >> 16) }; bytes(b, 3); }
        void u40(uint64_t v) { bytes(&v, 5); }
    };
    struct R {
        const uint8_t* p; size_t len, n; bool ok;
        void bytes(void* d, size_t k) { if (!ok || n + k > len) { ok = false; memset(d, 0, k); return; } memcpy(d, p + n, k); n += k; }
        uint8_t u8() { uint8_t v; bytes(&v, 1); return v; }
        uint16_t u16() { uint16_t v; bytes(&v, 2); return v; }
        uint32_t u32() { uint32_t v; bytes(&v, 4); return v; }
        uint64_t u64() { uint64_t v; bytes(&v, 8); return v; }
        float f32() { float v; bytes(&v, 4); return v; }
        int32_t i24() { uint8_t b[3]; bytes(b, 3); uint32_t u = b[0] | (b[1] << 8) | ((uint32_t)b[2] << 16); if (u & 0x800000u) u |= 0xFF000000u; return (int32_t)u; }
        uint64_t u40() { uint64_t v = 0; bytes(&v, 5); return v; }
    };

    inline bool Finite(float f) { return std::isfinite(f); }
    inline bool AllZero(const float* q, int n) { for (int i = 0; i < n; i++) if (q[i] != 0.0f) return false; return true; }
    inline bool UnitQuat(const float* q)
    {
        for (int i = 0; i < 4; i++) if (!Finite(q[i])) return false;
        const double n = (double)q[0] * q[0] + (double)q[1] * q[1] + (double)q[2] * q[2] + (double)q[3] * q[3];
        return std::fabs(n - 1.0) < 2e-3;
    }

    constexpr double kQLim = 0.70710678118654752;
    constexpr int kQMax = 4095;

    inline uint64_t QuatPack(const float* q)
    {
        double v[4] = { q[0], q[1], q[2], q[3] };
        const double n = std::sqrt(v[0] * v[0] + v[1] * v[1] + v[2] * v[2] + v[3] * v[3]);
        for (double& x : v) x /= n;
        int big = 0;
        for (int i = 1; i < 4; i++) if (std::fabs(v[i]) > std::fabs(v[big])) big = i;
        const bool neg = v[big] < 0.0;
        uint64_t out = (uint64_t)big | (neg ? 4ull : 0ull);
        int sh = 3;
        for (int i = 0; i < 4; i++) {
            if (i == big) continue;
            const double x = neg ? -v[i] : v[i];            // the largest is made positive, the sign bit restores it
            long qi = std::lround((x + kQLim) / (2.0 * kQLim) * kQMax);
            if (qi < 0) qi = 0;
            if (qi > kQMax) qi = kQMax;
            out |= (uint64_t)qi << sh;
            sh += 12;
        }
        return out;
    }

    inline void QuatUnpack(uint64_t b, float* q)
    {
        const int big = (int)(b & 3u);
        const bool neg = (b & 4u) != 0;
        double r[4];
        double sum = 0.0;
        int sh = 3;
        for (int i = 0; i < 4; i++) {
            if (i == big) continue;
            const uint32_t qi = (uint32_t)(b >> sh) & 0xFFFu;
            r[i] = (double)qi / kQMax * (2.0 * kQLim) - kQLim;
            sum += r[i] * r[i];
            sh += 12;
        }
        r[big] = std::sqrt(sum < 1.0 ? 1.0 - sum : 0.0);
        for (int i = 0; i < 4; i++) q[i] = (float)(neg ? -r[i] : r[i]);
    }

    // angle between the two rotations: both are normalised first (the game's quats are up to 2e-3 off unit length, see
    // UnitQuat; without this a 0.999-long quat read as ~3.6 degrees and every such packet went all raw)
    inline double QuatErrDeg(const float* a, const float* b)
    {
        const double na = std::sqrt((double)a[0] * a[0] + (double)a[1] * a[1] + (double)a[2] * a[2] + (double)a[3] * a[3]);
        const double nb = std::sqrt((double)b[0] * b[0] + (double)b[1] * b[1] + (double)b[2] * b[2] + (double)b[3] * b[3]);
        if (!(na > 0.0) || !(nb > 0.0)) return 180.0;
        double d = ((double)a[0] * b[0] + (double)a[1] * b[1] + (double)a[2] * b[2] + (double)a[3] * b[3]) / (na * nb);
        if (d < 0.0) return 180.0;                                // a hemisphere flip is an error here
        if (d > 1.0) d = 1.0;
        return 2.0 * std::acos(d) * (180.0 / 3.14159265358979323846);
    }

    inline bool MmOk(float f, double lim) { if (!Finite(f)) return false; const double mm = (double)f * 1000.0; return std::fabs(mm) < lim; }
    inline int32_t Mm(float f) { return (int32_t)std::lround((double)f * 1000.0); }
    inline int32_t MmD(double d) { return (int32_t)std::lround(d * 1000.0); }
    // the position the receiver will have (cam offsets are relative to it, so they add no error of their own)
    inline double PosBase(float f, bool raw) { return raw ? (double)f : Mm(f) / 1000.0; }

    // the compact mask for this state (no raw fallback decided yet)
    inline uint16_t MaskFor(const PlayerNetState& s)
    {
        uint16_t m = 0;
        if (!MmOk(s.posX, 8388607.0) || !MmOk(s.posY, 8388607.0) || !MmOk(s.posZ, 8388607.0)) m |= S2_P_RAW;
        const float* rot = &s.rotX;
        if (AllZero(rot, 4)) m |= S2_R_ZERO; else if (!UnitQuat(rot)) m |= S2_R_RAW;
        const uint8_t* fl = &s.isAiming;
        for (int i = 0; i < (int)kFlagBytes; i++) if (i != kWeaponIkByte && fl[i] > 1) { m |= S2_F_RAW; break; }
        if (s.weaponId) m |= S2_W;
        if (s.meleeAction) m |= (s.weaponId && s.meleeAction == s.weaponId) ? S2_MEQW : S2_M;
        const float* cam = &s.camPosX;
        if (!AllZero(cam, 7)) {
            m |= S2_C;
            const bool pr = (m & S2_P_RAW) != 0;
            auto relOk1 = [&](float c, float p) {
                if (!Finite(c) || !Finite(p)) return false;
                return std::fabs(((double)c - PosBase(p, pr)) * 1000.0) < 32767.0;
            };
            const bool relOk = relOk1(s.camPosX, s.posX) && relOk1(s.camPosY, s.posY) && relOk1(s.camPosZ, s.posZ);
            if (!relOk || !UnitQuat(&s.camRotX)) m |= S2_C_RAW;
        }
        bool spineRaw = false;
        uint16_t sp = 0;
        for (int k = 0; k < 5; k++) {
            const float* q = &s.animSpine[k * 4];
            if (AllZero(q, 4)) continue;
            if (!UnitQuat(q)) spineRaw = true;
            sp |= (uint16_t)(S2_S0 << k);
        }
        m |= spineRaw ? S2_S_RAW : sp;
        return m;
    }

    inline void PackFixed(W& w, const PlayerNetState& s, uint16_t m, const uint8_t* anim = nullptr, uint16_t animLen = 0)
    {
        w.u16(m);
        w.f32(s.health);
        if (m & S2_P_RAW) { w.f32(s.posX); w.f32(s.posY); w.f32(s.posZ); }
        else { w.i24(Mm(s.posX)); w.i24(Mm(s.posY)); w.i24(Mm(s.posZ)); }
        if (!(m & S2_R_ZERO)) {
            if (m & S2_R_RAW) w.bytes(&s.rotX, 16); else w.u40(QuatPack(&s.rotX));
        }
        const uint8_t* fl = &s.isAiming;
        if (m & S2_F_RAW) w.bytes(fl, kFlagBytes);
        else {
            uint16_t bits = 0;
            for (int i = 0; i < 11; i++) if (fl[i]) bits |= (uint16_t)(1u << i);
            if (s.aimSideLeft) bits |= 1u << 11;
            w.u16(bits);
            w.u8(s.weaponIk);
        }
        w.u32(s.shotCount);
        if (m & S2_W) w.u64(s.weaponId);
        if (m & S2_M) w.u64(s.meleeAction);
        if (m & S2_C) {
            if (m & S2_C_RAW) w.bytes(&s.camPosX, 28);
            else {
                const bool pr = (m & S2_P_RAW) != 0;
                const int32_t d[3] = { MmD((double)s.camPosX - PosBase(s.posX, pr)), MmD((double)s.camPosY - PosBase(s.posY, pr)),
                                       MmD((double)s.camPosZ - PosBase(s.posZ, pr)) };
                for (int32_t v : d) w.u16((uint16_t)(int16_t)v);
                w.u40(QuatPack(&s.camRotX));
            }
        }
        if (m & S2_S_RAW) w.bytes(s.animSpine, sizeof s.animSpine);
        else for (int k = 0; k < 5; k++) if (m & (S2_S0 << k)) w.u40(QuatPack(&s.animSpine[k * 4]));
#if T2R_NET_PACK
        if (m & S2_A) {
            if (animLen < 128) w.u8((uint8_t)animLen);
            else { w.u8((uint8_t)(0x80u | (animLen & 0x7Fu))); w.u8((uint8_t)(animLen >> 7)); }
            w.bytes(anim, animLen);
        }
#else
        (void)anim; (void)animLen;
#endif
    }

    // Unpack a body into `st` (fixed part + eventBytes + eventBuf). False = malformed: drop the packet.
    // anim / animLen (T2R_NET_PACK): the AnimCmd section inside `body` (nullptr / 0 = none).
    inline bool Unpack(const uint8_t* body, size_t len, PlayerNetState& st, const uint8_t** anim = nullptr, uint16_t* animLen = nullptr)
    {
        if (anim) *anim = nullptr;
        if (animLen) *animLen = 0;
        memset(&st, 0, offsetof(PlayerNetState, eventBuf));
        if (len < kHeadBytes) return false;
        R r{ body, len, 0, true };
        const uint16_t evBytes = r.u16();
        if (evBytes > sizeof st.eventBuf || (size_t)evBytes + kHeadBytes > len) return false;
        r.len = len - evBytes;                                    // the fixed part must end exactly at the event block
        const uint16_t m = r.u16();
        if (m & ~S2_KNOWN) return false;
        st.health = r.f32();
        if (m & S2_P_RAW) { st.posX = r.f32(); st.posY = r.f32(); st.posZ = r.f32(); }
        else { st.posX = (float)(r.i24() / 1000.0); st.posY = (float)(r.i24() / 1000.0); st.posZ = (float)(r.i24() / 1000.0); }
        if (!(m & S2_R_ZERO)) {
            if (m & S2_R_RAW) r.bytes(&st.rotX, 16); else QuatUnpack(r.u40(), &st.rotX);
        }
        uint8_t* fl = &st.isAiming;
        if (m & S2_F_RAW) r.bytes(fl, kFlagBytes);
        else {
            const uint16_t bits = r.u16();
            for (int i = 0; i < 11; i++) fl[i] = (bits >> i) & 1u;
            st.aimSideLeft = (bits >> 11) & 1u;
            st.weaponIk = r.u8();
        }
        st.shotCount = r.u32();
        if (m & S2_W) st.weaponId = r.u64();
        if (m & S2_M) st.meleeAction = r.u64();
        else if (m & S2_MEQW) st.meleeAction = st.weaponId;
        if (m & S2_C) {
            if (m & S2_C_RAW) r.bytes(&st.camPosX, 28);
            else {
                const int16_t dx = (int16_t)r.u16(), dy = (int16_t)r.u16(), dz = (int16_t)r.u16();
                st.camPosX = (float)((double)st.posX + dx / 1000.0);
                st.camPosY = (float)((double)st.posY + dy / 1000.0);
                st.camPosZ = (float)((double)st.posZ + dz / 1000.0);
                QuatUnpack(r.u40(), &st.camRotX);
            }
        }
        if (m & S2_S_RAW) r.bytes(st.animSpine, sizeof st.animSpine);
        else for (int k = 0; k < 5; k++) if (m & (S2_S0 << k)) QuatUnpack(r.u40(), &st.animSpine[k * 4]);
#if T2R_NET_PACK
        if (m & S2_A) {
            uint32_t al = r.u8();
            if (al & 0x80u) al = (al & 0x7Fu) | ((uint32_t)r.u8() << 7);
            if (!r.ok || al == 0 || al > kMaxAnimSection || r.n + al > r.len) return false;
            if (anim) *anim = body + r.n;
            if (animLen) *animLen = (uint16_t)al;
            r.n += al;
        }
#endif
        if (!r.ok || r.n != r.len) return false;
        st.eventBytes = evBytes;
        if (evBytes) memcpy(st.eventBuf, body + (len - evBytes), evBytes);
        return true;
    }

    // which field groups of a decoded state are out of tolerance (0 = close enough)
    enum : uint8_t { S2_BAD_POS = 1, S2_BAD_ROT = 2, S2_BAD_FLAGS = 4, S2_BAD_EXACT = 8, S2_BAD_CAM = 16, S2_BAD_SPINE = 32 };
    inline uint8_t CloseEnoughWhy(const PlayerNetState& a, const PlayerNetState& b)
    {
        auto mm = [](float x, float y) { return memcmp(&x, &y, 4) == 0 || std::fabs((double)x - (double)y) <= 0.0011; };
        auto q = [](const float* x, const float* y) { return memcmp(x, y, 16) == 0 || QuatErrDeg(x, y) < 0.1; };
        uint8_t r = 0;
        if (!mm(a.posX, b.posX) || !mm(a.posY, b.posY) || !mm(a.posZ, b.posZ)) r |= S2_BAD_POS;
        if (!q(&a.rotX, &b.rotX)) r |= S2_BAD_ROT;
        if (memcmp(&a.isAiming, &b.isAiming, kFlagBytes)) r |= S2_BAD_FLAGS;
        if (a.weaponId != b.weaponId || a.meleeAction != b.meleeAction || a.shotCount != b.shotCount || memcmp(&a.health, &b.health, 4))
            r |= S2_BAD_EXACT;
        if (!mm(a.camPosX, b.camPosX) || !mm(a.camPosY, b.camPosY) || !mm(a.camPosZ, b.camPosZ) || !q(&a.camRotX, &b.camRotX)) r |= S2_BAD_CAM;
        for (int k = 0; k < 5; k++) if (!q(&a.animSpine[k * 4], &b.animSpine[k * 4])) r |= S2_BAD_SPINE;
        return r;
    }

    // Tolerance check of a decoded state against the original (pos / cam 1 mm, quats 0.1 deg, everything else exact).
    inline bool CloseEnough(const PlayerNetState& a, const PlayerNetState& b)
    {
        auto mm = [](float x, float y) { return memcmp(&x, &y, 4) == 0 || std::fabs((double)x - (double)y) <= 0.0011; };
        auto q = [](const float* x, const float* y) { return memcmp(x, y, 16) == 0 || QuatErrDeg(x, y) < 0.1; };
        if (!mm(a.posX, b.posX) || !mm(a.posY, b.posY) || !mm(a.posZ, b.posZ)) return false;
        if (!q(&a.rotX, &b.rotX)) return false;
        if (memcmp(&a.isAiming, &b.isAiming, kFlagBytes)) return false;
        if (a.weaponId != b.weaponId || a.meleeAction != b.meleeAction || a.shotCount != b.shotCount) return false;
        if (memcmp(&a.health, &b.health, 4)) return false;
        if (!mm(a.camPosX, b.camPosX) || !mm(a.camPosY, b.camPosY) || !mm(a.camPosZ, b.camPosZ)) return false;
        if (!q(&a.camRotX, &b.camRotX)) return false;
        for (int k = 0; k < 5; k++) if (!q(&a.animSpine[k * 4], &b.animSpine[k * 4])) return false;
        return true;
    }

    // Pack `s` with an event block. Returns the body length, 0 if it does not fit. `rawFallback` reports that the
    // compact form failed its own decode check and the all-raw form was sent.
    inline size_t Pack(const PlayerNetState& s, const uint8_t* events, uint16_t eventBytes, uint8_t* out, size_t cap,
                       bool* rawFallback = nullptr, uint8_t* why = nullptr, const uint8_t* anim = nullptr, uint16_t animLen = 0)
    {
        if (rawFallback) *rawFallback = false;
        if (why) *why = 0;
#if T2R_NET_PACK
        if (animLen > kMaxAnimSection) animLen = 0;                    // the codec never makes one (its cap is the same)
        const uint16_t am = (anim && animLen) ? (uint16_t)S2_A : (uint16_t)0;
#else
        const uint16_t am = 0;
#endif
        for (int pass = 0; pass < 2; pass++) {
            uint16_t m = MaskFor(s);
            if (pass == 1) {                                           // all raw: exact by construction
                m = (uint16_t)((m & (S2_R_ZERO | S2_W | S2_M | S2_MEQW | S2_C)) | S2_P_RAW | S2_F_RAW | S2_S_RAW);
                if (!(m & S2_R_ZERO)) m |= S2_R_RAW;
                if (m & S2_C) m |= S2_C_RAW;
            }
            m |= am;
            W w{ out, cap, 0, true };
            w.u16(eventBytes);
            PackFixed(w, s, m, anim, animLen);
            if (eventBytes) w.bytes(events, eventBytes);
            if (!w.ok) return 0;
            static PlayerNetState chk;                                  // game thread only
            if (!Unpack(out, w.n, chk)) { if (why && pass == 0) *why = 0x80; continue; }
            const uint8_t bad = CloseEnoughWhy(s, chk);
            if (!bad) {
                if (rawFallback) *rawFallback = (pass == 1);
                return w.n;
            }
            if (why && pass == 0) *why = bad;                         // what sent this one all raw
        }
        return 0;
    }
}
