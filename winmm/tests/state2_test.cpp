// Round-trip test of the packed State layout (src/net/protocol/net-state2.hpp). Host build, no game:
//   clang-cl /std:c++20 /EHsc /O2 /I src/net/protocol tests/state2_test.cpp /Fe:state2_test.exe
#include <cstdio>
#include <cstdlib>
#include <random>
#include "net-state2.hpp"

static std::mt19937 g_rng(12345);
static float U(float a, float b) { return std::uniform_real_distribution<float>(a, b)(g_rng); }

static void RandQuat(float* q)
{
    double v[4], n = 0;
    for (double& x : v) { x = U(-1, 1); n += x * x; }
    n = std::sqrt(n);
    for (int i = 0; i < 4; i++) q[i] = (float)(v[i] / n);
}

static PlayerNetState RandState(int kind)
{
    PlayerNetState s{};
    s.posX = U(-3000, 3000); s.posY = U(-200, 200); s.posZ = U(-3000, 3000);
    RandQuat(&s.rotX);
    uint8_t* fl = &s.isAiming;
    for (int i = 0; i < 13; i++) fl[i] = (uint8_t)(g_rng() & 1);
    s.weaponIk = (uint8_t)(g_rng() & 255);
    s.weaponId = (g_rng() & 3) ? ((uint64_t)g_rng() << 32 | g_rng()) : 0;
    s.meleeAction = (g_rng() & 1) ? 0 : ((g_rng() & 1) ? s.weaponId : ((uint64_t)g_rng() << 32 | g_rng()));
    s.shotCount = g_rng() % 1000;
    s.health = U(0, 100);
    if (g_rng() & 3) {
        s.camPosX = s.posX + U(-5, 5); s.camPosY = s.posY + U(-5, 5); s.camPosZ = s.posZ + U(-5, 5);
        RandQuat(&s.camRotX);
    }
    for (int k = 0; k < 5; k++) if (g_rng() & 7) RandQuat(&s.animSpine[k * 4]);
    switch (kind) {
    case 1: s.posY = -10000.0f; break;                         // the hub's carrier: pos out of the i24 range -> raw
    case 2: s.isFiring = 7; break;                             // a flag byte > 1 -> raw flags
    case 3: s.rotW = 2.0f; break;                              // not a unit quat -> raw rot
    case 4: s.camPosX = s.posX + 100.0f; break;                // cam further than 32 m -> raw cam
    case 5: s.animSpine[2] = 5.0f; break;                      // spine not unit -> raw spine
    case 6: s.health = std::nanf(""); break;                   // NaN health stays exact (raw bits)
    case 7: memset(&s.rotX, 0, 16); break;                     // zero rotation
    case 8:                                                    // the game's quats: up to 2e-3 off unit length (UnitQuat accepts)
        for (float* q : { &s.rotX, &s.camRotX, &s.animSpine[0], &s.animSpine[8], &s.animSpine[16] })
            for (int i = 0; i < 4; i++) q[i] *= 0.9992f;
        break;
    default: break;
    }
    return s;
}

// vectors for the hub's parser (matchd wire.py state2_*): [u32 len][body][f32 x y z][f32 hp][u8 inMelee] per record
static void WriteVectors(const char* path)
{
    FILE* f = fopen(path, "wb");
    if (!f) return;
    static uint8_t buf[state2::kMaxBody];
    for (int it = 0; it < 2000; it++) {
        PlayerNetState s = RandState(it < 1500 ? 0 : 1 + it % 7);
        uint8_t ev[64];
        const uint16_t evn = (uint16_t)(it % 3 == 0 ? 1 + it % 63 : 0);
        for (int i = 0; i < evn; i++) ev[i] = (uint8_t)(it + i);
        const uint32_t len = (uint32_t)state2::Pack(s, ev, evn, buf, sizeof buf);
        static PlayerNetState d;
        state2::Unpack(buf, len, d);
        fwrite(&len, 4, 1, f); fwrite(buf, 1, len, f);
        fwrite(&d.posX, 4, 3, f); fwrite(&d.health, 4, 1, f); fwrite(&d.inMelee, 1, 1, f);
    }
    fclose(f);
}

int main(int argc, char** argv)
{
    if (argc > 2 && !strcmp(argv[1], "--vectors")) { WriteVectors(argv[2]); return 0; }
    int fails = 0, raw = 0;
    size_t total = 0, n = 0, maxLen = 0;
    double qmax = 0, pmax = 0;
    static uint8_t buf[state2::kMaxBody];
    for (int it = 0; it < 200000; it++) {
        const int kind = it < 160000 ? 0 : 1 + it % 8;
        PlayerNetState s = RandState(kind);
        uint8_t ev[64];
        const uint16_t evn = (uint16_t)(g_rng() % 3 == 0 ? g_rng() % 64 : 0);
        for (int i = 0; i < evn; i++) ev[i] = (uint8_t)g_rng();
        bool rf = false;
        const size_t len = state2::Pack(s, ev, evn, buf, sizeof buf, &rf);
        if (!len) { printf("pack failed kind %d\n", kind); fails++; continue; }
        raw += rf;
        if (rf && (kind == 0 || kind == 8)) { printf("compact form refused, kind %d\n", kind); fails++; }
        static PlayerNetState d;
        if (!state2::Unpack(buf, len, d) || !state2::CloseEnough(s, d) || d.eventBytes != evn || memcmp(d.eventBuf, ev, evn)) {
            printf("round trip failed kind %d\n", kind); fails++; continue;
        }
        if (kind == 0) {
            total += len - evn; n++;
            if (len - evn > maxLen) maxLen = len - evn;
            const double e = state2::QuatErrDeg(&s.rotX, &d.rotX);
            if (e > qmax) qmax = e;
            const double pe = std::fabs((double)s.posX - d.posX);
            if (pe > pmax) pmax = pe;
        }
        // a truncated or padded body must be rejected
        if (len > 2 && state2::Unpack(buf, len - 1, d)) { printf("truncated body accepted kind %d\n", kind); fails++; }
    }
    {   // the hub's carrier (matchd server_state): pos raw (0,-10000,0), rot raw (0,0,0,1), health 100, 3 event bytes
        uint8_t c[64]; size_t k = 0;
        auto put = [&](const void* v, size_t m) { memcpy(c + k, v, m); k += m; };
        const uint16_t evn = 3, mask = state2::S2_P_RAW | state2::S2_R_RAW; const float hp = 100.0f;
        const float pos[3] = { 0.0f, -10000.0f, 0.0f }, rot[4] = { 0, 0, 0, 1 };
        const uint16_t fl = 0; const uint8_t ik = 0; const uint32_t shot = 0; const uint8_t ev[3] = { 1, 2, 3 };
        put(&evn, 2); put(&mask, 2); put(&hp, 4); put(pos, 12); put(rot, 16); put(&fl, 2); put(&ik, 1); put(&shot, 4); put(ev, 3);
        static PlayerNetState d;
        if (!state2::Unpack(c, k, d) || d.posY != -10000.0f || d.rotW != 1.0f || d.health != 100.0f || d.eventBytes != 3 || d.eventBuf[2] != 3) {
            printf("carrier unpack failed\n"); fails++;
        }
    }
    printf("fixed part avg %.1f B max %zu B (was 177 incl. eventBytes), raw fallbacks %d, quat max err %.4f deg, pos max err %.3f mm, fails %d\n",
           (double)total / n, maxLen, raw, qmax, pmax * 1000.0, fails);
    return fails ? 1 : 0;
}
