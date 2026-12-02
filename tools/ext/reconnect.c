// RECONNECT? on the MP menu (to1/reconnect, tools/features/reconnect_widgets.py): the connection to a running match was lost and the server still holds
// the spot. The box shows the match (map, mode, lives or interrogation state, match clock) and the time that is left; RECONNECT or LEAVE MATCH, or the
// time runs out and it closes by itself.
//   rc_offer()   puts it up (the next time the MP menu is on top, after the title, the launch notice and the kick box)
//   rc_update()  a newer match state while it is up
//   rc_answer()  1 RECONNECT, 2 LEAVE MATCH, 3 the time ran out (once), 0 nothing yet
// Fed by rejoin.c (the server's held spot, op 0x9A) and by the dev file t2r-test-reconnect.txt
// ("<map index> <mode 0 supply raid / 1 interrogation> <held seconds>"; a release build never reads it). Its clock, lives and stages run, so the texts change.
// Texts: mb_text (double-buffered twins, written only on change). Logs: 'reconnect: ...'. Included from t2r-ext.c after kicknote.c.
#define RC_BOX "anim-group.rcBox"
#define RC_CARD RC_BOX ".rcCard"
#define RC_H 968.0f                    // = reconnect_widgets.BOX_H
#define RC_BAR_YC 949.0f               // = reconnect_widgets.BAR_Y + BAR_H / 2
typedef struct { int map, interrogation, lives[2], seg[2], pip[2]; uint64_t clock_end; } rc_match_t;    // clock_end: tick (ms) the match clock reads 0:00
static struct { int st, pushes, ans, test; uint64_t pushed_at, until, total; rc_match_t m; } g_rc;      // st: 0 none, 1 due, 2 pushed, 3 up
static uint64_t g_rc_page;
static mb_t g_rc_mb;
static const char *mf_map_name(int i);
static const char *mf_map_img(int i);
static void nr_bar(const char *path_f, float x0, float x1, float y_mid, float frac);
static int rc_busy(void) { return g_rc.st != 0; }
static int rc_offer(const rc_match_t *m, int held_ms) {       // 0 = no page in this build
    if (!g_rc_page) g_rc_page = page_id("reconnect");
    if (!g_rc_page || held_ms <= 0) return 0;
    g_rc.m = *m; g_rc.total = (uint64_t)held_ms; g_rc.until = GetTickCount64() + (uint64_t)held_ms; g_rc.ans = 0; g_rc.pushes = 0;
    if (g_rc.st != 3) g_rc.st = 1;
    xlog("reconnect: due (map %d, %s, %d s held)", m->map, m->interrogation ? "interrogation" : "supply raid", held_ms / 1000);
    return 1;
}
static void rc_update(const rc_match_t *m) { if (g_rc.st) g_rc.m = *m; }
static void rc_left(int ms) { if (g_rc.st && !g_rc.ans) g_rc.until = GetTickCount64() + (uint64_t)(ms > 0 ? ms : 0); }      // the server's own count
static void rc_total(int ms) { if (ms > 0) g_rc.total = (uint64_t)ms; }
static int g_rc_drop;                                        // the server has no spot any more: the box closes without an answer
static void rc_cancel(void) { if (g_rc.st == 3) g_rc_drop = 1; else if (g_rc.st) g_rc.st = 0; }
static int rc_answer(void) { int a = g_rc.ans; g_rc.ans = 0; return a; }
static void rc_test(uint64_t now) {
    static int done;
    if (!done) {
        done = 1;
        FILE *f = exe_side_open("t2r-test-reconnect.txt", "r");
        int mp = 0, mode = 0, s = 90;
        if (!f) return;
        if (fscanf(f, "%d %d %d", &mp, &mode, &s) < 1) mp = 0;
        fclose(f);
        rc_match_t m = {mp, mode != 0, {13, 9}, {3, 5}, {0, 1}, now + 462000};
        g_rc.test = rc_offer(&m, s * 1000);
    }
    if (!g_rc.test || !g_rc.st) return;
    rc_match_t m = g_rc.m;
    int k = (int)((g_rc.total - (g_rc.until > now ? g_rc.until - now : 0)) / 4000);
    m.lives[0] = 13 - k % 4; m.lives[1] = 9 - k % 3; m.seg[0] = k % 6; m.pip[1] = k % 4;
    rc_update(&m);
}
static void rc_draw(uint64_t now, int focus) {
    static const char *const BTNS[2] = {"LEAVE MATCH", "RECONNECT"};
    char b[96], p[96];
    const rc_match_t *m = &g_rc.m;
    mb_draw(&g_rc_mb, RC_BOX, "rc", "RECONNECT?", BTNS, 2, focus);
    mb_text(RC_BOX ".rcMsg", "You lost connection to a match that is still running.\nYour spot, score and items are kept until the time is up.");
    if (mb_due(RC_CARD ".rcClip.rcMap", 5, (uint64_t)m->map + 1)) {
        snprintf(b, sizeof b, "streaming/menus/to1/map-pvp-%s.png", mf_map_img(m->map));
        ui_image(RC_CARD ".rcClip.rcMap", b);
    }
    mb_text(RC_CARD ".rcMapNm", mf_map_name(m->map));
    mb_text(RC_CARD ".rcMode", m->interrogation ? "INTERROGATION" : "SUPPLY RAID");
    int cs = m->clock_end > now ? (int)((m->clock_end - now) / 1000) : 0;
    snprintf(b, sizeof b, "%02d:%02d", cs / 60, cs % 60);
    mb_text(RC_CARD ".rcClock", b);
    mb_vis(RC_CARD ".rcLives", !m->interrogation);
    mb_vis(RC_CARD ".rcInt", m->interrogation);
    if (!m->interrogation) {
        snprintf(b, sizeof b, "%d", m->lives[0]); mb_text(RC_CARD ".rcLives.rcLa", b);
        snprintf(b, sizeof b, "%d", m->lives[1]); mb_text(RC_CARD ".rcLives.rcLb", b);
    } else for (int r = 0; r < 2; r++) {
        for (int i = 0; i < 5; i++) { snprintf(p, sizeof p, RC_CARD ".rcInt.rcF%d%d", r, i); mb_vis(p, i < m->seg[r]); }
        for (int i = 0; i < 3; i++) { snprintf(p, sizeof p, RC_CARD ".rcInt.rcPf%d%d", r, i); mb_vis(p, i < m->pip[r]); }
    }
    uint64_t left = g_rc.until > now ? g_rc.until - now : 0;
    int ls = (int)((left + 999) / 1000);
    snprintf(b, sizeof b, "%d:%02d", ls / 60, ls % 60);
    mb_text(RC_BOX ".rcHeld", "SPOT HELD");
    mb_text(RC_BOX ".rcLeft", b);
    mb_text(RC_BOX ".rcFoot.rcNote", "Leaving counts as quitting.");
    nr_bar(RC_BOX ".rcBarF", 0.0f, MB_FW, RC_BAR_YC, g_rc.total ? (float)left / (float)g_rc.total : 0.0f);
}
static void rc_page(int entered) {
    static uint64_t t0, out_at; static int h_sel, h_back, h_l, h_r, gone, hov_last, focus;
    static float a_grp, a_dim;
    uint64_t now = GetTickCount64();
    if (entered) {
        g_rc.st = 3; t0 = now; out_at = 0; gone = 0; hov_last = -1; focus = 1;
        h_sel = h_back = h_l = h_r = 1;              // whatever is held when the page opens
        a_grp = a_dim = -1.0f;
        mb_begin(&g_rc_mb, RC_H);
        xlog("reconnect: page up");
    }
    if (gone) { w_alpha(ui_w("anim-group"), 0.0f); w_alpha(ui_w("rcDimG"), 0.0f); return; }
    if (g_rc_drop) { g_rc_drop = 0; if (!out_at) { out_at = now; xlog("reconnect: the spot is gone - closed"); } }
    int sel = menu_edge(0x6695c5b7921bb5ddULL /* menu-select */, &h_sel), back = menu_edge(fnv64("menu-back"), &h_back);
    int lf = menu_edge(0xe087ad207d99e6a0ULL /* menu-left */, &h_l), rt = menu_edge(0xa23d5059e72fc835ULL /* menu-right */, &h_r);
    if (out_at) {                                   // leaving: box + dim fade out in 0.25 s, then the page pops
        float f = 1.0f - (float)(now - out_at) / 250.0f;
        if (f < 0.0f) f = 0.0f;
        w_alpha(ui_w("anim-group"), f); w_alpha(ui_w("rcDimG"), f);
        if (now - out_at >= 250) { gone = 1; g_rc.st = 0; pop_page(); xlog("reconnect: closed (%d)", g_rc.ans); }
        return;
    }
    int hov = mb_hover(&g_rc_mb), f0 = focus;
    if (hov >= 0 && hov != hov_last) focus = hov;
    hov_last = hov;
    if (lf) focus = 0;
    if (rt) focus = 1;
    if (focus != f0) ui_sfx("sfx-cycle");
    if (back) ui_sfx("sfx-menu-error");             // (an answer is needed, or the time runs out)
    int act = g_click_edge && hov >= 0 ? hov : sel && !ui_select_is_mouse() && now - t0 > 400 ? focus : -1;
    if (act >= 0) { g_rc.ans = act == 1 ? 1 : 2; out_at = now; ui_sfx("sfx-select"); xlog("reconnect: %s", act == 1 ? "RECONNECT" : "LEAVE MATCH"); }
    else if (now >= g_rc.until) { g_rc.ans = 3; out_at = now; xlog("reconnect: the time ran out"); }
    rc_draw(now, focus);
    float fin = (float)(now - t0) / 250.0f; if (fin > 1.0f) fin = 1.0f;
    ln_put("anim-group", &a_grp, fin);
    ln_put("rcDimG", &a_dim, fin);
}
static int rc_click_hit(void) { return mb_hover(&g_rc_mb) >= 0; }
// once a frame (main tick, after kn_tick)
static void rc_tick(void) {
    uint64_t top = top_page(), now = GetTickCount64();
    static uint64_t PMAIN, last_top;
    if (!PMAIN) PMAIN = page_id("main-menu");
    int entered = top != last_top;
    last_top = top;
    if (g_rc_page && top == g_rc_page) {
        if (g_rc.st == 0) { w_alpha(ui_w("anim-group"), 0.0f); w_alpha(ui_w("rcDimG"), 0.0f); return; }    // popped, still drawn 1-2 frames
        rc_test(now);
        rc_page(entered || g_rc.st != 3);
        return;
    }
    if (g_rc.st == 3) { g_rc.st = 0; xlog("reconnect: page gone (closed another way)"); return; }
    if (top != PMAIN || g_lds_hold || ln_busy() || kn_busy()) return;
    rc_test(now);
    if (!g_rc.st) return;
    if (now >= g_rc.until) { g_rc.st = 0; g_rc.ans = 3; xlog("reconnect: the time ran out before the box came up"); return; }
    if (g_rc.st == 2) {
        if (now - g_rc.pushed_at <= 1500) return;
        if (g_rc.pushes >= 3) { g_rc.st = 0; xlog("reconnect: to1/reconnect never came up - dropped"); return; }
    }
    push_page("to1/reconnect");
    g_rc.st = 2; g_rc.pushes++; g_rc.pushed_at = now;
    xlog("reconnect: to1/reconnect pushed (try %d)", g_rc.pushes);
}
