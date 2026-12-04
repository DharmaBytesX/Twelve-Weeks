// Corner peeking: a shot leaves on the camera's line, and the camera sits about half a metre to the right of the body. Someone whose whole body is behind a
// corner could aim and shoot past it while the other side saw an elbow. Rule here: the gun is held back (the engine's own "wall in the way" pose, no shot)
// while the camera's line is free but a wall close to us hides our head AND the body next to it from the point we aim at.
//   - camera line: the engine's camera ray (player+0x3278, exe 0x140c72440), from its point next to our head, mask 0x1b07 (what bullets stop on).
//     Anything on that line within 1 m past the corner = normal, nothing is held back.
//   - four lines from us to the aimed point, all four must hit within 2.2 m: the head's middle (mask 0x1b07), the head's top +0.28 m (so aiming over low
//     cover stays possible), a point 0.30 m to the hidden side (a thin post or a small tree does not count) and the chest (a low beam does not count).
//   - a line that starts inside a wall says nothing. Two samples in a row hold the gun back, one free sample lets it go.
// The hold itself: peek_hook (from the aim-block update wrapper) sets the controller's one-shot "blocked" byte (obj+0x2C4, read and zeroed by 0x140A890D0).
// t2r-no-peek-block.txt next to the exe: off. Log "peek:".
#define PEEK_NEAR 2.2f
#define PEEK_LEN 60.0f
static struct { uint64_t j[5]; float len[5]; uint64_t kicked, last; int streak; } g_peek;
static void peek_reset(void) { memset(&g_peek, 0, sizeof g_peek); g_peek_block = 0; }
static void peek_tick(int live) {
    typedef uint8_t *(*fn_me)(void);
    typedef void *(*fn_aim)(void *, void *);
    static int off = -1, nl; static uint64_t at;
    if (feel_flag("t2r-no-peek-block.txt", &at, &off, 180) || !live) { if (g_peek_block || g_peek.kicked) peek_reset(); return; }
#ifndef T2R_RELEASE
    {   // test: t2r-peek-test.txt = the gun is always held back (does the engine's blocked state really stop the shot?)
        static int tst = -1; static uint64_t tat;
        if (feel_flag("t2r-peek-test.txt", &tat, &tst, 60)) { g_peek_block = 1; return; }
    }
#endif
    // the answers of the last lines
    if (g_peek.kicked && g_frame > g_peek.kicked) {
        float d[5]; int hit[5];
        for (int i = 0; i < 5; i++) {
            float t = g_peek.j[i] ? ray_t(g_peek.j[i]) : -1.0f;
            hit[i] = t >= 0.0f && t < 0.999f;
            d[i] = t * g_peek.len[i];
        }
        g_peek.kicked = 0;
        float far_ = 0;
        int all = 1;
        for (int i = 1; i < 5; i++) {
            if (!g_peek.j[i] || !hit[i] || d[i] < 0.03f || d[i] > PEEK_NEAR) all = 0;
            if (hit[i] && d[i] > far_) far_ = d[i];
        }
        int cam = g_peek.j[0] && (!hit[0] || d[0] > far_ + 1.0f);
        if (all && cam) { if (g_peek.streak < 2) g_peek.streak++; } else g_peek.streak = 0;
        int want = g_peek.streak >= 2;
        if (want != g_peek_block && LOGCAP(nl, 200))
            xlog("peek: gun %s (camera line %s %.1f m; head %.2f, top %.2f, side %.2f, chest %.2f m)", want ? "held back, only the camera sees past the wall" : "free again",
                 hit[0] ? "to" : "free", hit[0] ? (double)d[0] : 0.0, hit[1] ? (double)d[1] : -1.0, hit[2] ? (double)d[2] : -1.0, hit[3] ? (double)d[3] : -1.0, hit[4] ? (double)d[4] : -1.0);
        g_peek_block = want;
    }
    if (g_peek.kicked || g_t60 - g_peek.last < 2) return;
    uint64_t none = 0, ar = dc_call(fnv64("player-is-aiming?"), 0, &none);
    int aim = ar != ~0ULL && (ar & 0xff);
    if (!aim) { uint64_t fr = dc_call(fnv64("player-is-firing?"), 0, &none); aim = fr != ~0ULL && (fr & 0xff); }
    if (!aim) { if (g_peek_block || g_peek.streak) peek_reset(); return; }
    uint64_t pr = dc_call(fnv64("player-is-prone?"), 0, &none);
    if (pr != ~0ULL && (pr & 0xff)) { peek_reset(); return; }
    uint8_t *exe = (uint8_t *)GetModuleHandleW(NULL), *pl = ((fn_me)(exe + 0xdabea0))();
    if (!pl || IsBadReadPtr(pl, 0x5530)) return;
    uint8_t *aimo = *(uint8_t **)(pl + 0x3278);
    if (!aimo || ((uintptr_t)aimo & 7) || (uintptr_t)aimo < 0x10000 || IsBadReadPtr(aimo, 0x40) || *(uint8_t **)aimo != pl) return;
    float out[12] __attribute__((aligned(16))) = {0}, hd[3];
    ((fn_aim)(exe + 0xc72440))(aimo, out);
    const float *org = out + 4, *dir = out + 8;
    float dd = dir[0] * dir[0] + dir[1] * dir[1] + dir[2] * dir[2];
    if (!__builtin_isfinite(org[0] + org[1] + org[2] + dir[0] + dir[1] + dir[2]) || dd < 0.25f || dd > 4.0f || !gx_joint_pos(SID_PLAYER, "headb", hd)) return;
    float inv = 1.0f / sqrtf(dd), f[3] = {dir[0] * inv, dir[1] * inv, dir[2] * inv};
    hd[1] += 0.10f;
    float t = (hd[0] - org[0]) * f[0] + (hd[1] - org[1]) * f[1] + (hd[2] - org[2]) * f[2];
    if (t < 0.0f || t > 6.0f) return;
    float c[3] = {org[0] + t * f[0], org[1] + t * f[1], org[2] + t * f[2]};          // the camera line next to our head
    float sx = c[0] - hd[0], sz = c[2] - hd[2], k = sx * f[0] + sz * f[2], fl = f[0] * f[0] + f[2] * f[2];
    if (fl > 1e-4f) { sx -= k * f[0] / fl; sz -= k * f[2] / fl; }                    // sideways part only
    float sl = sqrtf(sx * sx + sz * sz);
    g_peek.last = g_t60;
    if (sl < 0.12f) { g_peek.streak = 0; g_peek_block = 0; return; }                 // scope view: the camera sits at the eye
    float ux = sx / sl, uz = sz / sl;
    float e[3] = {c[0] + PEEK_LEN * f[0], c[1] + PEEK_LEN * f[1], c[2] + PEEK_LEN * f[2]};
    float p[5][3] = {{c[0], c[1], c[2]}, {hd[0], hd[1], hd[2]}, {hd[0], hd[1] + 0.18f, hd[2]}, {hd[0] - 0.30f * ux, hd[1], hd[2] - 0.30f * uz}, {hd[0], hd[1] - 0.42f, hd[2]}};
    for (int i = 0; i < 5; i++) {
        float b[3] = {e[0] - p[i][0], e[1] - p[i][1], e[2] - p[i][2]}, l = sqrtf(b[0] * b[0] + b[1] * b[1] + b[2] * b[2]);
        float q[3] = {e[0], e[1], e[2]};
        if (i) { for (int n = 0; n < 3; n++) q[n] = p[i][n] + b[n] / l * 4.0f; l = 4.0f; }   // our own lines: only what is close matters
        g_peek.len[i] = l;
        g_peek.j[i] = i < 2 ? world_ray_kick_m(p[i], q, SID_PLAYER, 0x1b07) : world_ray_kick(p[i], q);
    }
    g_peek.kicked = g_frame;
}
