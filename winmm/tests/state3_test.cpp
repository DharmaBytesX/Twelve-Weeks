// Round-trip test of the protocol 72 State layout (src/net/protocol/net-state3.hpp). Host build, no game:
//   clang-cl /std:c++20 /EHsc /O2 /I src/net/protocol tests/state3_test.cpp /Fe:state3_test.exe
//   state3_test.exe [statedump.bin ...]    replays real frames ([u32 ms][175 B] records) at 0 / 2 / 10 % loss
//   state3_test.exe --vectors out.bin       vectors for the hub's parser (matchd_state2.py)
#include <cstdio>
#include <cstdlib>
#include <random>
#include <vector>
#include "net-state3.hpp"

static std::mt19937 g_rng(12345);
static float U(float a, float b) { return std::uniform_real_distribution<float>(a, b)(g_rng); }

static void RandQuat(float* q, float spread = 1.0f)
{
    double v[4], n = 0;
    for (int i = 0; i < 3; i++) v[i] = U(-spread, spread);
    v[3] = U(-1, 1) + (spread < 1.0f ? 2.0 : 0.0);
    for (double x : v) n += x * x;
    n = std::sqrt(n);
    for (int i = 0; i < 4; i++) q[i] = (float)(v[i] / n);
}

static PlayerNetState RandState(int kind)
{
    PlayerNetState s{};
    s.posX = U(-3000, 3000); s.posY = U(-200, 200); s.posZ = U(-3000, 3000);
    if (g_rng() & 1) { const float a = U(-6.3f, 6.3f); s.rotY = std::sin(a * 0.5f); s.rotW = std::cos(a * 0.5f); }
    else RandQuat(&s.rotX);
    uint8_t* fl = &s.isAiming;
    for (int i = 0; i < 13; i++) fl[i] = (uint8_t)(g_rng() & 1);
    s.weaponIk = (g_rng() & 1) ? (uint8_t)(g_rng() & 255) : ((g_rng() & 1) ? 255 : 0);
    s.weaponId = (g_rng() & 3) ? ((uint64_t)g_rng() << 32 | g_rng()) : 0;
    s.meleeAction = (g_rng() & 1) ? 0 : ((g_rng() & 1) ? s.weaponId : ((uint64_t)g_rng() << 32 | g_rng()));
    s.shotCount = (g_rng() & 1) ? g_rng() % 1000 : g_rng();
    s.health = (g_rng() & 1) ? (float)(g_rng() % 256) : U(0, 100);
    if (g_rng() & 3) {
        const float r = (g_rng() & 1) ? 4.0f : 30.0f;
        s.camPosX = s.posX + U(-r, r); s.camPosY = s.posY + U(-r, r); s.camPosZ = s.posZ + U(-r, r);
        RandQuat(&s.camRotX);
    }
    for (int k = 0; k < 5; k++) if (g_rng() & 7) RandQuat(&s.animSpine[k * 4], (g_rng() & 3) ? 0.2f : 1.0f);
    switch (kind) {
    case 1: s.posY = -10000.0f; break;
    case 2: s.isFiring = 7; break;
    case 3: s.rotW = 2.0f; break;
    case 4: s.camPosX = s.posX + 100.0f; break;
    case 5: s.animSpine[2] = 5.0f; break;
    case 6: s.health = std::nanf(""); break;
    case 7: memset(&s.rotX, 0, 16); break;
    case 8:
        for (float* q : { &s.rotX, &s.camRotX, &s.animSpine[0], &s.animSpine[8], &s.animSpine[16] })
            for (int i = 0; i < 4; i++) q[i] *= 0.9992f;
        break;
    case 9: s.health = -0.0f; break;
    case 10: s.posX = 9000.0f; break;                            // 24-bit position
    default: break;
    }
    return s;
}

static int Fuzz()
{
    int fails = 0;
    static uint8_t buf[state3::kMaxBody];
    uint8_t ev[64];
    size_t bytes = 0, raw = 0;
    for (int it = 0; it < 200000; it++) {
        const int kind = it % 11;
        PlayerNetState s = RandState(kind);
        const uint16_t evn = (uint16_t)((g_rng() & 3) ? 0 : g_rng() % 64);
        for (int i = 0; i < evn; i++) ev[i] = (uint8_t)g_rng();
        uint8_t an[300];
        const uint16_t al = (uint16_t)((g_rng() & 1) ? 1 + g_rng() % 300 : 0);
        for (int i = 0; i < al; i++) an[i] = (uint8_t)g_rng();
        bool rf = false;
        const size_t len = state3::Pack(s, nullptr, 0, ev, evn, buf, sizeof buf, &rf, nullptr, al ? an : nullptr, al);
        PlayerNetState d;
        const uint8_t* ap = nullptr; uint16_t alen = 0;
        if (!len || !state3::Unpack(buf, len, d, &ap, &alen) || !state2::CloseEnough(s, d) || d.eventBytes != evn ||
            memcmp(d.eventBuf, ev, evn) || alen != al || (al && memcmp(ap, an, al))) {
            if (fails < 10) printf("fuzz fail it %d kind %d len %zu\n", it, kind, len);
            fails++;
            continue;
        }
        if (rf) raw++;
        bytes += len;
        for (size_t cut = 1; cut <= 3 && cut < len; cut++)
            if (state3::Unpack(buf, len - cut, d)) { if (fails < 10) printf("truncated body accepted kind %d\n", kind); fails++; }
    }
    printf("fuzz: 200000 states, %d fails, avg %.1f B, all-raw %zu\n", fails, (double)bytes / 200000, raw);
    return fails;
}

struct Rec { uint32_t ms; PlayerNetState s; };

static int Replay(const char* path)
{
    FILE* f = fopen(path, "rb");
    if (!f) { printf("cannot open %s\n", path); return 1; }
    std::vector<Rec> recs;
    for (;;) {
        Rec r{};
        if (fread(&r.ms, 4, 1, f) != 1) break;
        if (fread(&r.s, 1, offsetof(PlayerNetState, eventBuf), f) != offsetof(PlayerNetState, eventBuf)) break;
        recs.push_back(r);
    }
    fclose(f);
    int fails = 0;
    static uint8_t buf[state3::kMaxBody], buf2[state2::kMaxBody];
    for (int lossPct : { 0, 2, 10, 50 }) {
        std::mt19937 lr(777);
        state3::SlowTx tx;
        state3::SlowRx rx;
        size_t b3 = 0, b2 = 0, n = 0, got = 0, stale = 0, wrong = 0, raw = 0;
        uint32_t seq = 0;
        for (const Rec& r : recs) {
            seq++;
            tx.Note(r.s, seq);
            bool rf = false;
            const size_t len = state3::Pack(r.s, &tx, seq, nullptr, 0, buf, sizeof buf, &rf);
            const size_t len2 = state2::Pack(r.s, nullptr, 0, buf2, sizeof buf2);
            if (!len) { fails++; continue; }
            n++; b3 += len; b2 += len2; if (rf) raw++;
            if ((int)(lr() % 100) < lossPct) continue;
            PlayerNetState d;
            bool st = false;
            if (!state3::Unpack(buf, len, d, nullptr, nullptr, &rx, seq, &st)) { fails++; continue; }
            got++;
            if (st) { stale++; continue; }                          // kept the old copy: the same as a lost packet
            if (!state2::CloseEnough(r.s, d)) { if (wrong < 5) printf("  wrong at seq %u\n", seq); wrong++; }
        }
        printf("%s loss %d%%: %zu frames, state3 avg %.1f B vs state2 %.1f B (%.0f%%), all-raw %zu, received %zu, stale %zu, wrong %zu\n",
               path, lossPct, n, (double)b3 / n, (double)b2 / n, 100.0 * b3 / b2, raw, got, stale, wrong);
        fails += (int)wrong;
    }
    return fails;
}

// [u32 len][body][f32 x y z][f32 hp][u8 inMelee][u16 animLen][u16 eventBytes] per record
static void WriteVectors(const char* path)
{
    FILE* f = fopen(path, "wb");
    if (!f) return;
    static uint8_t buf[state3::kMaxBody];
    for (int it = 0; it < 3000; it++) {
        PlayerNetState s = RandState(it < 2000 ? 0 : it % 11);
        uint8_t ev[40], an[200];
        const uint16_t evn = (uint16_t)((it % 3) ? 0 : 1 + it % 40);
        const uint16_t al = (uint16_t)((it % 2) ? 1 + it % 200 : 0);
        for (int i = 0; i < evn; i++) ev[i] = (uint8_t)(i + it);
        for (int i = 0; i < al; i++) an[i] = (uint8_t)(i * 7 + it);
        const uint32_t len = (uint32_t)state3::Pack(s, nullptr, 0, ev, evn, buf, sizeof buf, nullptr, nullptr, al ? an : nullptr, al);
        PlayerNetState d;
        state3::Unpack(buf, len, d);
        fwrite(&len, 4, 1, f);
        fwrite(buf, 1, len, f);
        fwrite(&d.posX, 4, 3, f);
        fwrite(&d.health, 4, 1, f);
        fwrite(&d.inMelee, 1, 1, f);
        fwrite(&al, 2, 1, f);
        fwrite(&evn, 2, 1, f);
    }
    fclose(f);
    printf("vectors written\n");
}

int main(int argc, char** argv)
{
    if (argc == 3 && !strcmp(argv[1], "--vectors")) { WriteVectors(argv[2]); return 0; }
    if (argc == 3 && !strcmp(argv[1], "--body")) {                 // decode one body (e.g. the hub's server_state)
        FILE* f = fopen(argv[2], "rb");
        if (!f) return 1;
        static uint8_t b[state3::kMaxBody];
        const size_t n = fread(b, 1, sizeof b, f);
        fclose(f);
        PlayerNetState d;
        const bool ok = state3::Unpack(b, n, d);
        printf("%s: pos %.3f %.3f %.3f rot %.3f %.3f %.3f %.3f health %.1f events %u\n", ok ? "ok" : "MALFORMED",
               d.posX, d.posY, d.posZ, d.rotX, d.rotY, d.rotZ, d.rotW, d.health, d.eventBytes);
        return ok ? 0 : 1;
    }
    int fails = Fuzz();
    for (int i = 1; i < argc; i++) fails += Replay(argv[i]);
    printf("%s\n", fails ? "FAIL" : "PASS");
    return fails ? 1 : 0;
}
