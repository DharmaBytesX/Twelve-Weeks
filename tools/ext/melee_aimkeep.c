// melee_aimkeep.c - the player's aim survives a paired move (included from t2r-ext.c after melee_dodge.c; LF file).
//
// The camera sometimes aims in a different direction than the mouse was pointing after shivs and the like. Measured in the report logs..(1282 ext logs, 724 execution / takedown / finisher cameras with both lines): the engine camera's
// azimuth round us at the hand-back's end ('xcam: hand-back path of X: ... azimuth ended A deg', xcam_orbit: the base = the live engine camera) against the
// one at the move's start ('exec cam: start yaw S from the game camera position'): median 32 deg apart, 280 of 724 over 45 deg, 124 over 90 deg - every move
// kind (shiv-stealth-back median 47, hunting-rifle-execution 40, pipe-execute 31, shiv-ground-execution 32, the ctxdown wall finishers 80-170). At the hand-
// back the engine camera stands a median 28 deg from behind our body ('behindcam: ps41 ...', 997 lines): it ends near the body's new facing, not the aim the
// player had. Which engine rule turns it (the move's animated camera exit, the melee camera target, the clip-turned body) is not isolated; the fix does not
// depend on it.
//
// The fix: one keeper for every paired move on our body (psync pairs: pins, takedowns, finishers, wall / half-wall finishers, executions, shivs, the ground
// shiv, pull-outs; plus an execution / finisher camera without a pair). Every free frame the live aim (camera-get-dir-through-reticle: yaw + pitch) is kept;
// when a paired move or a cinematic camera takes over, that aim is the player's. When the move hands the camera back (psync over, the finisher camera gone,
// the execution camera in its hand-back / way out) and we stand (not downed / dead), the live engine camera is turned onto that aim with the engine's own
// camera-aim-override-direction (melee_pullout.c A/B argument order (-yaw, pitch) turned MP's live camera 23 -> 4 deg in 5 frames), then
// camera-cancel-aim-override. Under the cinematic camera's hand-back the turn is not seen (the blend lands on the restored aim); with no cinematic camera
// shown it is eased (<= AIMK_STEP_DEG a frame). Ends within AIMK_TOL_DEG or after AIMK_MAX_MS.
// t2r-aimkeep-old.txt = measure only (the same log line, no turn): the before / after proof on one build. t2r-aimkeep-nopitch.txt = yaw only.
// Proof: 'aimkeep: <move> - aim before yaw Y pitch P; at the hand-back the live camera yaw Y1 pitch P1 (D deg off) -> ...'.
#define AIMK_FRESH_MS 250     // the kept free aim must be this recent when the move starts
#define AIMK_MAX_MS 600       // the restore gives up after this (after the hand-back cameras are gone)
#define AIMK_HOLD_MS 3000     // A/B: while xcam's hand-back / behindcam ps41 still show their lens the restore keeps going, up to this
#define AIMK_TOL_DEG 2.0f
#define AIMK_STEP_DEG 18.0f   // [TUNING] deg / frame while the live camera is what is shown
static int aimk_old(void) { static int off = -1; static uint64_t chk; return ov_off("t2r-aimkeep-old.txt", &off, &chk); }
static int aimk_nopitch(void) { static int off = -1; static uint64_t chk; return ov_off("t2r-aimkeep-nopitch.txt", &off, &chk); }
static struct {
    float fy, fp; uint64_t fms;               // the last free aim
    int busy;                                 // a paired move / cinematic camera had the camera last frame
    int pend; float y0, p0; uint64_t t0; char what[56];   // the player's aim at the move's start
    int run; uint64_t rt0; float e0, y1, p1; int frames, ovr;
    uint32_t n, nfix, nold;
    int cam, duel;                            // this move showed a cinematic camera / started as our duel's own pair
    uint64_t post_at; float post_e0;          // the check 250 ms after the override is let go (does the camera keep the heading?)
    float fy_d;                               // how far the free aim moved since the tick before (the look calibration takes still frames only)
    int lk;                                   // this restore writes the engine's look state (aimk_look), not camera-aim-override-direction
} g_aimk;
// v2 (A/B 06:0x: camera-aim-override-direction had NO effect at the hand-back - 37 frames of it, the camera stayed 128 deg off - while the
// execution camera's hand-back orbit (it eases onto the live ENGINE camera) and behindcam ps41 (it holds a lens behind our body because the engine
// camera stands far round from it) showed the lens). The restore now goes where the heading lives: the engine's look update (exe 0x1407e38b0:
// out = in - stick * k; [0] = yaw deg, wrapping at +-180, [1] = pitch; vz_look_hook / look_hook forward every update here). On still free frames
// each look state is calibrated against the camera (world yaw = s * look yaw + offset, s = +-1, the sign the one that stays put after the player turns;
// pitch the same); at the hand-back the saved aim is written into the calibrated states. Under the execution camera (its hand-back orbit eases onto the
// engine camera = now the saved aim) in one go, with the live camera shown eased (<= AIMK_STEP_DEG a frame). A write the engine undoes (the state
// moved between two updates - not the player's input, which is out - in) is written again until the hand-back cameras are gone; the player's own input
// after the aim is back stays the player's. behindcam ps41 neither engages nor holds while it runs (g_aimk_hb, melee_spcam.c): its lens would stand
// where the engine camera is not. t2r-aimkeep-look-old.txt = the camera-aim-override path (the A/B build).
static int aimk_look_old(void) { static int off = -1; static uint64_t chk; return ov_off("t2r-aimkeep-look-old.txt", &off, &chk); }
#define AIMK_LK_N 4
typedef struct {
    void *st; uint64_t ms; uint32_t calls;
    float ly, lp;                             // the last update's output (ours if we wrote it)
    int have, nst, sy, sp;                    // calibrated: sy / sp = +-1 (0 = not yet)
    float oy[2], op[2], ay[2], ap[2];         // per sign (+1, -1): the offset world - s * look, its summed drift over still samples
    int wrote, outside, at;                   // this restore: writes, moves of the state between updates (not ours, not input), the aim reached
    float ty, tp;                             // this restore's look target
} aimk_lk_t;
static aimk_lk_t g_aimk_lk[AIMK_LK_N];
static uint32_t g_aimk_lk_seen;
static float aimk_wrap(float a);
static void aimk_look(void *st, float *out, float in0, float in1, const float *lim) {
    uint64_t now = GetTickCount64();
    int k = -1;
    for (int i = 0; i < AIMK_LK_N; i++) if (g_aimk_lk[i].st == st) { k = i; break; }
    if (k < 0) {      // a new state: a free slot, else the one not updated for longest
        uint64_t old = ~0ULL; k = 0;
        for (int i = 0; i < AIMK_LK_N; i++) { uint64_t m = g_aimk_lk[i].st ? g_aimk_lk[i].ms : 0; if (m < old) { old = m; k = i; } }
        memset(&g_aimk_lk[k], 0, sizeof g_aimk_lk[k]); g_aimk_lk[k].st = st;
        static int nn; if (LOGCAP(nn, 12)) xlog("aimkeep look: new look state %p (slot %d) - yaw %.1f pitch %.1f, limits %s", st, k, (double)out[0], (double)out[1],
                                               lim ? "read" : "none");
    }
    aimk_lk_t *L = &g_aimk_lk[k];
    L->ms = now; L->calls++; g_aimk_lk_seen++;
    if (g_aimk.run && g_aimk.lk && L->sy) {     // the restore
        float mv = __builtin_fabsf(aimk_wrap(in0 - L->ly)) + (L->sp ? __builtin_fabsf(in1 - L->lp) : 0.0f);
        if (L->wrote && mv > 0.5f) {             // the state moved between two updates: not our write, not the player's input - the engine set it
            L->outside++; L->at = 0;
            static int no; if (LOGCAP(no, 60)) xlog("aimkeep look: %s - look state %p was set to yaw %.1f pitch %.1f between two updates (we wrote %.1f %.1f): written again",
                                                    g_aimk.what, st, (double)in0, (double)in1, (double)L->ly, (double)L->lp);
        }
        if (!L->at) {
            float dy = aimk_wrap(L->ty - out[0]), dp = L->sp ? L->tp - out[1] : 0.0f, d = dy, e = dp;
            if (!g_xcam_on) {                    // the live camera is shown: eased; under the execution camera its own hand-back orbit eases onto it
                float c = AIMK_STEP_DEG; d *= 0.5f; e *= 0.5f;
                if (d > c) d = c; if (d < -c) d = -c; if (e > c) e = c; if (e < -c) e = -c;
                if (__builtin_fabsf(dy) < 0.6f) d = dy;
                if (__builtin_fabsf(dp) < 0.6f) e = dp;
            }
            float ny = aimk_wrap(out[0] + d), np = out[1] + e;
            if (lim && lim[0] >= lim[1] && lim[0] - lim[1] < 359.0f) { if (ny > lim[0]) ny = lim[0]; if (ny < lim[1]) ny = lim[1]; }
            if (lim && lim[2] >= lim[3]) { if (np > lim[2]) np = lim[2]; if (np < lim[3]) np = lim[3]; }
            out[0] = ny; out[1] = np; L->wrote++;
            if (__builtin_fabsf(aimk_wrap(L->ty - ny)) <= AIMK_TOL_DEG * 0.5f && (!L->sp || __builtin_fabsf(L->tp - np) <= AIMK_TOL_DEG * 0.5f)) L->at = 1;
        }
        L->ly = out[0]; L->lp = out[1];
        return;
    }
    // calibration: still free frames only (no paired move / camera of ours, the aim and this state both still)
    int still = !g_aimk.busy && !g_aimk.run && g_aimk.fms && now - g_aimk.fms <= 50 && g_aimk.fy_d < 0.1f
             && __builtin_fabsf(aimk_wrap(out[0] - in0)) < 0.02f && __builtin_fabsf(out[1] - in1) < 0.02f;
    if (still) {
        for (int i = 0; i < 2; i++) {
            float sg = i ? -1.0f : 1.0f, oy = aimk_wrap(g_aimk.fy - sg * out[0]), op = g_aimk.fp - sg * out[1];
            if (L->have) { L->ay[i] += __builtin_fabsf(aimk_wrap(oy - L->oy[i])); L->ap[i] += __builtin_fabsf(op - L->op[i]); }
            L->oy[i] = oy; L->op[i] = op;
        }
        L->have = 1; L->nst++;
        for (int a = 0; a < 2; a++) {            // the sign whose offset stays put while the other one drifts by twice each turn
            float *ac = a ? L->ap : L->ay; int *sg = a ? &L->sp : &L->sy, s0 = *sg;
            if (ac[0] > 300.0f || ac[1] > 300.0f) { ac[0] *= 0.5f; ac[1] *= 0.5f; }
            if (ac[1] > 20.0f && ac[0] < 0.15f * ac[1]) *sg = 1;
            else if (ac[0] > 20.0f && ac[1] < 0.15f * ac[0]) *sg = -1;
            else if (*sg && ac[*sg > 0 ? 0 : 1] > 0.5f * ac[*sg > 0 ? 1 : 0]) *sg = 0;      // its own offset drifts too: not a world heading (any more)
            if (*sg != s0) {
                int j = (*sg ? *sg : s0) > 0 ? 0 : 1;
                static int nc; if (LOGCAP(nc, 40)) xlog("aimkeep look: state %p %s %s after %d still samples: world %s = %+d * look %+.1f (drift %.1f vs %.1f for the other sign)",
                    st, a ? "pitch" : "yaw", *sg ? "calibrated" : "LOST its calibration", L->nst, a ? "pitch" : "yaw", *sg ? *sg : s0, (double)(a ? L->op : L->oy)[j],
                    (double)ac[j], (double)ac[1 - j]);
            }
        }
    }
    L->ly = out[0]; L->lp = out[1];
}
// the restore's start: the look target of every calibrated state updated in the last 200 ms; 0 = none (the override path then)
static int aimk_look_arm(float y, float p) {
    uint64_t now = GetTickCount64(); int n = 0;
    for (int i = 0; i < AIMK_LK_N; i++) {
        aimk_lk_t *L = &g_aimk_lk[i];
        L->wrote = L->outside = L->at = 0;
        if (!L->st || !L->sy || now - L->ms > 200) continue;
        L->ty = aimk_wrap((float)L->sy * aimk_wrap(y - L->oy[L->sy > 0 ? 0 : 1]));
        L->tp = L->sp ? (float)L->sp * (p - L->op[L->sp > 0 ? 0 : 1]) : 0.0f;
        n++;
    }
    return n;
}
static int aimk_look_state(int *wrote, int *outside) {     // all armed states at the aim?
    uint64_t now = GetTickCount64(); int at = 1, any = 0; *wrote = *outside = 0;
    for (int i = 0; i < AIMK_LK_N; i++) {
        aimk_lk_t *L = &g_aimk_lk[i];
        if (!L->st || !L->sy || now - L->ms > 200) continue;
        any = 1; at &= L->at; *wrote += L->wrote; *outside += L->outside;
    }
    return any && at;
}
static int aimk_dir(float *yaw, float *pit) {
    uint64_t none = 0, rd = dc_call(fnv64("camera-get-dir-through-reticle"), 0, &none);
    if (!rd || rd == ~0ULL || IsBadReadPtr((void *)rd, 12)) return 0;
    float c[3]; memcpy(c, (void *)rd, 12);
    float h = __builtin_sqrtf(c[0] * c[0] + c[2] * c[2]);
    if (!__builtin_isfinite(c[0] + c[1] + c[2]) || h + __builtin_fabsf(c[1]) < 0.5f) return 0;
    *yaw = __builtin_atan2f(c[0], c[2]) * 57.29578f; *pit = __builtin_atan2f(c[1], h > 1e-3f ? h : 1e-3f) * 57.29578f;
    return 1;
}
static float aimk_wrap(float a) { while (a > 180.0f) a -= 360.0f; while (a < -180.0f) a += 360.0f; return a; }
// A/B 06:3x (pull-out kill, round 1): camera-get-dir-through-reticle reads the SHOWN lens - under behindcam ps41 it read the hold's lens
// (yaw -12 = our body's facing -16, pitch easing to its -10 deg) while the engine camera stood ~143 deg (behindcam's own release line: 159 deg round
// from behind our body), ~9 deg from the aim 134. And the eased override stepped from the shown yaw, i.e. pushed the engine camera toward the hold's lens.
// So the keeper measures and steers the ENGINE camera: the lens icam_filter receives (melee_spcam.c s41b_filter stores its +Z axis every frame).
// Its forward sign is learned on free frames against the shown camera (no stage of ours changes the lens then).
static int g_aimk_esg;
static int aimk_eng(float *yaw, float *pit) {
    if (!g_s41b.e_ok || gsh_now() - g_s41b.e_t > 0.25 || !g_aimk_esg) return 0;
    float sg = (float)g_aimk_esg, x = g_s41b.ef[0] * sg, z = g_s41b.ef[1] * sg, v = g_s41b.efv * sg;
    *yaw = __builtin_atan2f(x, z) * 57.29578f; *pit = __builtin_atan2f(v, 1.0f) * 57.29578f;
    return 1;
}
static int aimk_s41_old(void) { static int off = -1; static uint64_t chk; return ov_off("t2r-aimkeep-s41-old.txt", &off, &chk); }
static void aimk_cancel(void) { if (g_aimk.ovr) { uint64_t none = 0; dc_call(mo_cam_sid("camera-cancel-aim-override", fnv64("camera-cancel-aim-override")), 0, &none); g_aimk.ovr = 0; } }
static void aimk_finish(const char *why) {
    float y, p; int ok = aimk_dir(&y, &p);
    aimk_cancel();
    xlog("aimkeep: %s - restore %s after %d frames / %llu ms: live camera now yaw %.0f pitch %.0f, %.1f deg from the aim before (was %.0f deg off at the hand-back) [%u restored, %u measured only, %u moves]",
         g_aimk.what, why, g_aimk.frames, (unsigned long long)(GetTickCount64() - g_aimk.rt0), ok ? (double)y : 0.0, ok ? (double)p : 0.0,
         ok ? (double)__builtin_fabsf(aimk_wrap(y - g_aimk.y0)) : -1.0, (double)g_aimk.e0, g_aimk.nfix, g_aimk.nold, g_aimk.n);
    g_aimk.run = 0; g_aimk.lk = 0; g_aimk_hb = 0; g_aimk.post_at = GetTickCount64() + 250; g_aimk.post_e0 = g_aimk.e0;
}
static void aimk_tick(void) {
    uint64_t now = GetTickCount64();
    int dead = match_substate() != 6 || g_downed || g_down_dying || local_hp() <= 0.0f;
    int cam = g_xcam_on || g_fincam_on || g_pcam.want, busy = psync_active() || cam;
    if (dead) {
        if (g_aimk.run) aimk_finish("dropped: we are down / dead / out of the match");
        g_aimk.pend = 0; g_aimk.busy = busy; return;
    }
    if (busy && !g_aimk.busy) {               // a move / cinematic camera takes the camera: the aim the player had
        if (g_aimk.run) aimk_finish("cut: the next move starts");
        if (g_aimk.fms && now - g_aimk.fms <= AIMK_FRESH_MS) {
            g_aimk.cam = 0; g_aimk.duel = mdu_in_pair();
            g_aimk.pend = 1; g_aimk.y0 = g_aimk.fy; g_aimk.p0 = g_aimk.fp; g_aimk.t0 = now; g_aimk.n++;
            snprintf(g_aimk.what, sizeof g_aimk.what, "%s", g_xcam_on ? g_xcam_name : psync_active() ? "paired move" : "finisher camera");
        }
    }
    g_aimk.busy = busy;
    if (g_aimk.pend && cam) g_aimk.cam = 1;
    if (!busy && !g_aimk.run) { float y, p; if (aimk_dir(&y, &p)) {
        g_aimk.fy_d = g_aimk.fms && now - g_aimk.fms < 100 ? __builtin_fabsf(aimk_wrap(y - g_aimk.fy)) + __builtin_fabsf(p - g_aimk.fp) : 99.0f;
        g_aimk.fy = y; g_aimk.fp = p; g_aimk.fms = now;
        if (g_s41b.e_ok && gsh_now() - g_s41b.e_t < 0.1 && !g_s41b.on) {
            float ya = __builtin_atan2f(g_s41b.ef[0], g_s41b.ef[1]) * 57.29578f; int sg = 0;
            if (__builtin_fabsf(aimk_wrap(ya - y)) < 8.0f) sg = 1; else if (__builtin_fabsf(aimk_wrap(ya + 180.0f - y)) < 8.0f) sg = -1;
            if (sg && sg != g_aimk_esg) { static int ns; if (LOGCAP(ns, 6)) xlog("aimkeep: the engine camera's forward is its %s axis (free frame: shown yaw %.0f)", sg > 0 ? "+Z" : "-Z", (double)y); g_aimk_esg = sg; }
        } } }
    if (g_aimk.pend && g_xcam_on && !strcmp(g_aimk.what, "paired move")) snprintf(g_aimk.what, sizeof g_aimk.what, "%s", g_xcam_name);   // (the pair's camera names it)
    // the hand-back: the pair is over, no engine animated camera, and the execution camera (if any) is on its way back
    if (g_aimk.pend && !psync_active() && !g_fincam_on && (!g_xcam_on || g_ehb_on || g_xcam_out) && !g_pul_ovr_on) {
        g_aimk.pend = 0;
        if (now - g_aimk.t0 > 30000) return;                       // (a stale aim: not the player's any more)
        // a plain duel -hit pair (no cinematic camera) leaves the camera to the duel's own lock on the partner (force-melee-camera-target)
        if (g_aimk.duel && !g_aimk.cam) { static int nd; if (LOGCAP(nd, 20)) xlog("aimkeep: a duel pair with no cinematic camera - the aim is left to the duel's camera lock"); return; }
        float y, p; if (!aimk_dir(&y, &p)) return;
        float sy0 = y, sp0 = p; int eng = aimk_eng(&y, &p);
        g_aimk.y1 = y; g_aimk.p1 = p;
        float ey = aimk_wrap(y - g_aimk.y0), ep = aimk_nopitch() ? 0.0f : p - g_aimk.p0;
        { static int nh; if (LOGCAP(nh, 200)) xlog("aimkeep: %s - at the hand-back the shown lens is yaw %.0f pitch %.0f, the engine camera %s yaw %.0f pitch %.0f", g_aimk.what,
              (double)sy0, (double)sp0, eng ? "(measured)" : "(NOT readable - the shown lens is used)", (double)y, (double)p); }
        g_aimk.e0 = __builtin_sqrtf(ey * ey + ep * ep);
        int old = aimk_old();
        xlog("aimkeep: %s - aim before yaw %.0f pitch %.0f; at the hand-back (%llu ms after the start, %s) the live camera yaw %.0f pitch %.0f = %.0f deg off (yaw %+.0f, pitch %+.0f) -> %s",
             g_aimk.what, (double)g_aimk.y0, (double)g_aimk.p0, (unsigned long long)(now - g_aimk.t0), g_xcam_on ? (g_ehb_on ? "under the execution camera's hand-back" : "under the execution camera's way out") : "live camera shown",
             (double)y, (double)p, (double)g_aimk.e0, (double)ey, (double)ep, old ? "measured only (t2r-aimkeep-old.txt)" : g_aimk.e0 <= AIMK_TOL_DEG ? "already there" : "turned back");
        if (old) { g_aimk.nold++; return; }
        g_aimk.run = 1; g_aimk.rt0 = now; g_aimk.frames = 0; g_aimk.nfix++;
        g_aimk.lk = !aimk_look_old() && aimk_look_arm(g_aimk.y0, aimk_nopitch() ? g_aimk.p1 : g_aimk.p0) > 0;
        g_aimk_hb = !aimk_s41_old();      // behindcam ps41 stands aside for the whole hand-back (any path; t2r-aimkeep-s41-old.txt = its old rule)
        { static int nl; if (LOGCAP(nl, 200)) xlog("aimkeep: %s - restore path: %s", g_aimk.what,
              g_aimk.lk ? "the engine look state (calibrated); behindcam ps41 stands aside"
              : aimk_look_old() ? "camera-aim-override-direction (t2r-aimkeep-look-old.txt)"
              : g_aimk_lk_seen ? "camera-aim-override-direction - no calibrated look state (the player has not turned and stopped since the start)"
              : "camera-aim-override-direction - the look update hook saw no call (not installed?)"); }
    }
    if (g_aimk.post_at && now >= g_aimk.post_at) {     // proof that the camera-cancel-aim-override leaves the heading where the override put it
        g_aimk.post_at = 0; float y, p;
        if (aimk_dir(&y, &p)) xlog("aimkeep: %s - 250 ms after the override was let go the live camera is yaw %.0f pitch %.0f = %.1f deg from the aim before (was %.0f off at the hand-back)%s",
                                   g_aimk.what, (double)y, (double)p, (double)__builtin_fabsf(aimk_wrap(y - g_aimk.y0)), (double)g_aimk.post_e0,
                                   __builtin_fabsf(aimk_wrap(y - g_aimk.y0)) > 10.0f ? " - NOT KEPT (the player turned it, or the cancel restored the old heading)" : "");
    }
    if (!g_aimk.run) return;
    if (busy && !g_xcam_on) { aimk_finish("cut: a paired move / animated camera took the camera"); return; }
    int hb_cam = g_xcam_on || g_s41b.on || g_fincam_on;
    float y, p; if (!aimk_dir(&y, &p)) return;
    float shy = y; int eng = aimk_eng(&y, &p);
    // A/B probe (pull-out kill: 37 frames of override, the live camera stayed 128 deg off): who shows the lens and whether the engine camera moves
    if ((g_aimk.frames % 4) == 0) { static int nt; uint64_t none = 0, cm = dc_call(fnv64("is-current-camera-melee?"), 0, &none);
        if (LOGCAP(nt, 400)) xlog("aimkeep trace: %s +%llu ms frame %d - shown yaw %.0f, %s yaw %.0f pitch %.0f (%.0f deg off the aim); xcam %d w %.2f out %d ehb %d, behindcam %d, fincam %d, pcam %d, melee camera %d",
            g_aimk.what, (unsigned long long)(now - g_aimk.rt0), g_aimk.frames, (double)shy, eng ? "engine" : "shown (engine not readable)", (double)y, (double)p, (double)__builtin_fabsf(aimk_wrap(y - g_aimk.y0)), g_xcam_on, (double)g_xcam_w, g_xcam_out, g_ehb_on,
            g_s41b.on, g_fincam_on, g_pcam.want, cm == ~0ULL ? -1 : (int)(cm & 0xff));
        if (g_aimk.lk) for (int i = 0; i < AIMK_LK_N; i++) { aimk_lk_t *L = &g_aimk_lk[i];
            if (L->st && L->sy && now - L->ms <= 200 && LOGCAP(nt, 400)) xlog("aimkeep trace:   look state %p yaw %.1f pitch %.1f, target %.1f %.1f, %d writes, %d engine sets, %s",
                L->st, (double)L->ly, (double)L->lp, (double)L->ty, (double)L->tp, L->wrote, L->outside, L->at ? "at the aim" : "turning"); } }
    if (g_aimk.lk) {      // the look-state path: aimk_look turns it; this ends it once the aim is back and the hand-back cameras are gone
        int w, o, at = aimk_look_state(&w, &o);
        if (at && !g_xcam_on && !g_s41b.on && !g_fincam_on) { char b[96]; snprintf(b, sizeof b, "done (look state: %d writes, %d engine sets)", w, o); aimk_finish(b); }
        g_aimk.frames++;
        return;
    }
    float ey = aimk_wrap(g_aimk.y0 - y), ep = aimk_nopitch() ? 0.0f : g_aimk.p0 - p;
    if (__builtin_fabsf(ey) <= AIMK_TOL_DEG && __builtin_fabsf(ep) <= AIMK_TOL_DEG) {      // there: let go once no hand-back camera of ours shows a lens
        aimk_cancel();
        if (!g_xcam_on && !g_s41b.on && !g_fincam_on) { aimk_finish("done"); return; }
        if (now - g_aimk.rt0 > AIMK_HOLD_MS) { aimk_finish("done (the hand-back cameras outlasted the hold)"); return; }
        g_aimk.frames++; return;
    }
    // (after the check above: a restore already at the aim ends as done, not timed out - A/B 06:5x logged 'timed out ... 0.0 deg from the aim')
    if (now - g_aimk.rt0 > (hb_cam ? AIMK_HOLD_MS : AIMK_MAX_MS)) { aimk_finish(hb_cam ? "timed out under the hand-back cameras" : "timed out"); return; }
    // under the cinematic camera (its weight still high) the whole way in one go; with the live camera shown, eased
    int hid = g_xcam_on && g_xcam_w >= 0.5f;
    float cap = hid ? 180.0f : AIMK_STEP_DEG, sy = 0.5f * ey, sp = 0.5f * ep;
    if (hid) { sy = ey; sp = ep; }
    if (sy > cap) sy = cap; if (sy < -cap) sy = -cap; if (sp > cap) sp = cap; if (sp < -cap) sp = -cap;
    float ty = aimk_wrap(y + sy), tp = p + sp;
    if (tp > 70.0f) tp = 70.0f; if (tp < -70.0f) tp = -70.0f;
    float a = -ty, b = tp;                                         // (-yaw, pitch): melee_pullout.c's A/B-proven argument order
    uint64_t ar[2] = {0, 0}; memcpy(&ar[0], &a, 4); memcpy(&ar[1], &b, 4);
    dc_call(mo_cam_sid("camera-aim-override-direction", fnv64("camera-aim-override-direction")), 2, ar);
    g_aimk.ovr = 1; g_aimk.frames++;
}
