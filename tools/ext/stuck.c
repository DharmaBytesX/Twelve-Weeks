// stuck.c - FIX STUCK PLAYER: a body that cannot move out of a spot gets the engine's own hold prompt ("Fix stuck player", interact) and is put back
// on the last place where it walked freely. Included after rejoin.c. Logs 'stuck: ...'. t2r-no-unstuck.txt = off.
//
// Stuck = STK_MS of wanting to move in at least two opposite directions (W and S, or A and D; the left stick the same way) while the body stays
// within STK_R metres. Pushing against one wall is one direction: no prompt. Or: the body is STK_UNDER_M below the lowest spawner (under the map).
// Never while dead, downed, in a paired move, in the spawn routine, in a menu, in the intro / at the match end, or within STK_HURT_MS of a hit.
// The fix: hold interact STK_HOLD_MS; a hit stops it. Target: the own trail (a point every 1 m walked), the newest point at least STK_BACK_M away;
// no trail (stuck since the spawn) or a second fix within STK_AGAIN_MS: the nearest good spawner.
#define STK_MS 5000
#define STK_R 0.30f
#define STK_UNDER_M 15.0f
#define STK_HURT_MS 6000
#define STK_HOLD_MS 1500
#define STK_BACK_M 3.0f
#define STK_AGAIN_MS 20000
#define STK_TRAIL 24
static struct {
    int off, n, head, shown, again;
    uint64_t next, anchor_at, hurt_at, held_at, done_at, dir_ms[4], free_at;
    float anchor[3], hp, trail[STK_TRAIL][4];
} g_stk = {.off = -1};
static int stk_off(void) {
    if (g_stk.off < 0) { FILE *f = exe_side_open("t2r-no-unstuck.txt", "r"); g_stk.off = f != NULL; if (f) fclose(f); if (g_stk.off) xlog("stuck: off (t2r-no-unstuck.txt)"); }
    return g_stk.off;
}
// directions the player wants: bit 0 forward, 1 back, 2 left, 3 right
static int stk_dirs(void) {
    int d = 0;
    if (game_focused()) {
        static const int K[4] = {'W', 'S', 'A', 'D'};
        for (int i = 0; i < 4; i++) if (GetAsyncKeyState(K[i]) & 0x8000) d |= 1 << i;
    }
    WORD b; BYTE l, r; SHORT x = 0, y = 0;
    if (pad_state(&b, &l, &r, &x, &y)) {
        if (y > 18000) d |= 1;
        if (y < -18000) d |= 2;
        if (x < -18000) d |= 4;
        if (x > 18000) d |= 8;
    }
    if ((d & 3) == 3) d &= ~3;                             // (both keys at once = no direction)
    if ((d & 12) == 12) d &= ~12;
    return d;
}
static void stk_restart(const float *p, uint64_t now) {
    g_stk.anchor[0] = p[0]; g_stk.anchor[1] = p[1]; g_stk.anchor[2] = p[2];
    g_stk.anchor_at = now; g_stk.held_at = 0;
    memset(g_stk.dir_ms, 0, sizeof g_stk.dir_ms);
}
static float stk_floor(void) {                              // the lowest good spawner's height (1e9 = unknown)
    float y = 1e9f;
    for (int i = 1; i <= g_spn_n; i++) if (!(g_spn_bad_on && g_spn_bad[i]) && g_spn[i][1] < y) y = g_spn[i][1];
    return y;
}
static void stk_fix(const float *w, uint64_t now) {
    float rot[4] = {w[4], w[5], w[6], w[7]}, best[3];
    const char *how = NULL;
    float lo = stk_floor();
    if (!g_stk.again) {
        for (int k = 0; k < g_stk.n && !how; k++) {        // the newest first
            const float *t = g_stk.trail[(g_stk.head - 1 - k + 2 * STK_TRAIL) % STK_TRAIL];
            if (st_d3(t, w) < STK_BACK_M || (lo < 1e8f && t[1] < lo - 2.0f)) continue;
            memcpy(best, t, 12); how = "own trail";
        }
    }
    if (!how) {
        float bd = 1e9f;
        for (int i = 1; i <= g_spn_n; i++) {
            float d = st_d3(g_spn[i], w);
            if ((g_spn_bad_on && g_spn_bad[i]) || d < 1.5f || d >= bd) continue;
            bd = d; memcpy(best, g_spn[i], 12); how = "nearest spawner";
        }
    }
    if (!how) { xlog("stuck: nowhere to go (%d trail points, %d spawners)", g_stk.n, g_spn_n); return; }
    best[1] += 0.05f;
    float d = st_d3(best, w);
    teleport_player_to(best, rot);
    xlog("stuck: fixed - %.2f %.2f %.2f -> %.2f %.2f %.2f (%.1f m, %s)", w[0], w[1], w[2], best[0], best[1], best[2], d, how);
    g_stk.again = 0;
}
static void stk_tick(void) {
    uint64_t now = GetTickCount64();
    if (match_substate() != 6) { g_stk.n = g_stk.head = 0; g_stk.done_at = g_stk.held_at = g_stk.anchor_at = 0; g_stk.hp = 0.0f; g_stk.again = 0; return; }
    if (g_stk.held_at || g_stk.shown) {                    // the prompt is a per-frame request
        float f = g_stk.held_at ? (float)(now - g_stk.held_at) / STK_HOLD_MS : 0.0f;
        if (g_stk.shown) world_prompt(SID_PLAYER, "Fix stuck player", f > 0.99f ? 0.99f : f);
    }
    if (now < g_stk.next) return;
    uint64_t dt = g_stk.next ? now - g_stk.next + 100 : 100;
    g_stk.next = now + 100;
    if (dt > 300) dt = 300;
    if (stk_off()) return;
    uint32_t me = *(uint32_t *)VMA(HM_MYSLOT);
    uint8_t *lc = lobby_obj();
    float w[8];
    int alive = me < T2R_MAX_PEERS && lc && !IsBadReadPtr(lc + 0x2ca4, 1) && !lc[0x2ca4] && !g_in_spawn && spn_slot(me, w) == 1;
    float hp = alive ? local_hp() : 0.0f;
    if (hp < g_stk.hp - 0.5f) g_stk.hurt_at = now;
    g_stk.hp = hp;
    int busy = !alive || g_downed || g_down_dying || g_getup_pre || g_exec_until || hrx_busy_own() || mdu_in_pair() || psync_active() || hud_menu_up() || !actor_can_act();
    if (busy || !(w[0] == w[0])) {
        g_stk.shown = 0; g_stk.held_at = 0; g_stk.anchor_at = 0;
        if (!alive) { g_stk.n = g_stk.head = 0; g_stk.again = 0; }
        return;
    }
    if (!g_stk.anchor_at) stk_restart(w, now);
    { static uint64_t sr; if (now >= sr) { sr = now + 3000; spawners_refresh(); } }
    float lo = stk_floor();
    int under = lo < 1e8f && w[1] < lo - STK_UNDER_M;
    if (st_d3(w, g_stk.anchor) > STK_R) {
        // moving: the trail (a point per metre, on foot: no jump / fall), and the wait starts again
        float vy = w[1] - g_stk.anchor[1];
        if (!under && vy < 0.35f && vy > -0.35f) {
            const float *t = g_stk.n ? g_stk.trail[(g_stk.head + STK_TRAIL - 1) % STK_TRAIL] : NULL;
            if (!t || st_d3(t, w) >= 1.0f) {
                memcpy(g_stk.trail[g_stk.head], w, 12);
                g_stk.head = (g_stk.head + 1) % STK_TRAIL;
                if (g_stk.n < STK_TRAIL) g_stk.n++;
            }
        }
        stk_restart(w, now);
    } else {
        int d = stk_dirs();
        if (d) g_stk.free_at = now;
        else if (now - g_stk.free_at > 2500 && !g_stk.shown) stk_restart(w, now);      // (gave up trying: standing still is no struggle)
        for (int i = 0; i < 4; i++) if (d & (1 << i)) g_stk.dir_ms[i] += dt;
    }
    uint64_t sum = g_stk.dir_ms[0] + g_stk.dir_ms[1] + g_stk.dir_ms[2] + g_stk.dir_ms[3];
    int both = (g_stk.dir_ms[0] >= 1200 && g_stk.dir_ms[1] >= 1200) || (g_stk.dir_ms[2] >= 1200 && g_stk.dir_ms[3] >= 1200);
    int stuck = (both && sum >= 3000 && now - g_stk.anchor_at >= STK_MS) || under;
    int calm = now - g_stk.hurt_at >= STK_HURT_MS && (!g_stk.done_at || now - g_stk.done_at >= 3000);
    int show = stuck && calm;
    if (show != g_stk.shown) {
        g_stk.shown = show;
        static int nl;
        if (show && LOGCAP(nl, 30)) xlog("stuck: prompt up at %.2f %.2f %.2f (%s, hp %.0f, %d trail points)", w[0], w[1], w[2], under ? "under the map" : "no way out in both directions", hp, g_stk.n);
    }
    if (!show) { g_stk.held_at = 0; return; }
    spawners_refresh();
    if (!interact_down()) { g_stk.held_at = 0; return; }
    if (!g_stk.held_at) g_stk.held_at = now;
    if (now - g_stk.held_at < STK_HOLD_MS) return;
    g_stk.again = g_stk.done_at && now - g_stk.done_at < STK_AGAIN_MS;      // still stuck after the first fix: the spawner this time
    stk_fix(w, now);
    g_stk.done_at = now; g_stk.shown = 0; g_stk.held_at = 0; g_stk.anchor_at = 0;
}
