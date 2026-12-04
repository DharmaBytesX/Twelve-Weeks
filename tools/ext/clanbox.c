// The clan event flow (tools/features/clanbox_widgets.py, to1/clan-box): nothing of a clan event can be missed or skipped by pressing on.
//   1. the event screen (to1/clan-event) comes before any search; its announcement takes no key until its text is there and can not be closed into the
//      menu (ev_tick), it leads straight to the mission pick
//   2. the mission pick (clan13.c MISSIONS) has no way out until a mission runs; a pick goes through START THIS MISSION? (cb_pick_open)
//   3. before every match of an attack's three matches YOUR CLAN IS AT RISK is up: what is lost with what is reached now. BACK or FIND MATCH.
// Every way into the public search asks cg_gate() first: FIND MATCH (modepick.c mk_search), the search after a match (requeue.c), a party member's follow
// (friends13.c). It returns 1 = search now; 0 = not yet (the event screen, the pick or the box comes first), ask again. The last two go on by themselves
// after CB_AUTO_MS (a lobby must not wait for one player). Not asked: RECONNECT and an admin's team move (back into the same match), private matches.
// A pick the server does not take (two choices of a day without a mission, or no answer at all) locks nobody out: cg_pick_free.
// Waiting for the server (the last match's day, the mission data) ends after CG_UNSURE_MS; a page that never comes up lets the search go on.
// Off: t2r-no-clanflow.txt (searches start at once, as before). Logs: 'clan flow: ...'. Included from t2r-ext.c after reconnect.c.
#define CB_BOX "anim-group.cbBox"
#define CB_PICK CB_BOX ".cbPick"
#define CB_RISK CB_BOX ".cbRisk"
#define CB_MIS CB_RISK ".cbMis"
#define CB_H_PICK 700.0f               // = clanbox_widgets.py
#define CB_H_RISK 870.0f
#define CB_BIG_PT 150.0f
#define CB_L1_Y 367.0f
#define CB_L2_Y 440.0f
#define CB_BAR_YC 761.0f
#define CB_TICK_Y 746.0f
#define CB_TL_Y 787.0f
#define CB_TL_W 620.0f
#define CB_AUTO_MS 15000
#define CB_RED(s) "<font color=\"#fd6d51\">" s "</font>"
#define CB_EM(s) "<font color=\"#E6E6E6\">" s "</font>"
#define CG_UNSURE_MS 15000
enum { CG_FIND = 1, CG_REQ, CG_FOLLOW };
enum { CB_K_PICK = 1, CB_K_RISK };
typedef struct { int day, start, match, pct, size, lost, reached, cnt, goal[3], mi, foe; } cg_risk_t;      // foe: 0 not known, 1 Seraphites, 2 WLF, 3 a horde
static struct { int st, kind, how, pushes, ans, id; uint64_t pushed_at, due_at; cg_risk_t r; } g_cb;       // st: 0 none, 1 due, 2 pushed, 3 up; ans: 1 yes, 2 back
static int g_ms_fails, g_ms_open_day = -1;      // picks of that clan day that started no mission; the day whose pick is free again (2 of them)
static uint64_t g_ms_wait_until;       // feature_missions: no push before that (the page was left while the server is down)
static struct { int priv, want, pass, pass_day, back, horde_day, known_day, pulled_day; uint64_t priv_at, off_at, want_at, pass_at, wait_at, wait_last; } g_cg = {.horde_day = -1, .known_day = -1, .pulled_day = -1};
static uint64_t g_cb_page;
static mb_t g_cb_mb;
static int g_ms_noshow;                // feature_missions: the mission pick was pushed 4 times and never came up
static int cl13_enabled(void);
static uint64_t cl13_page_id(void);
static void cl13_pick_go(int id);
static int cg_search_waits(void);
static void cl13_ms_upper(char *d, size_t n, const char *src);
static int cl13_post_active(void);
static int fr_party_member(void);
static int rf_hold(void);
static int cg_no_steam(void);          // FIND MATCH is off: the Steam helper is not connected
static void mk_search_go(void);
static void ui_deny(const char *msg);
static volatile int g_mm_back;
static int cb_busy(void) { return g_cb.st != 0; }
static int cg_off(void) {
    static int off = -1;
    if (off < 0) { FILE *f = exe_side_open("t2r-no-clanflow.txt", "r"); off = f != NULL; if (f) fclose(f); if (off) xlog("clan flow: off (t2r-no-clanflow.txt)"); }
    return off;
}
static int cg_pick_free(int day) { return g_clan_fail >= 3 || (day >= 0 && g_ms_open_day == day); }     // the pick holds nobody (the server is down / refuses it)
static void cg_pick_failed(int day) {
    static int fday = -1;
    if (fday != day) { fday = day; g_ms_fails = 0; }
    if (++g_ms_fails >= 2 && g_ms_open_day != day) { g_ms_open_day = day; xlog("clan flow: %d picks of day %d started no mission - the pick holds nobody today", g_ms_fails, day); }
}
// what comes before the next search: 2 = an event screen or a mission pick is due, 1 = not known yet (the day / the mission data is on its way), 0 = nothing
static int cg_due(const char **why) {
    clan_t c = clan_get();
    if (g_no_clan || !c.ok) return 0;
    int ev = ev_wanted(&c);
    if (g_ev.pending || ev > 0) { *why = "the clan event screen"; return 2; }
    if (ev < 0) { *why = "the result of the last match"; return 1; }
    if (c.st != 1 || !c.fac || c.rc || ev_win_start(c.day) < 0) return 0;         // (no living clan, or no event in its three matches: nothing to choose)
    if (g_ms_day_rx >= 0 && g_meta_rx == g_ms_day_rx) { *why = "the mission data of the new day"; return 1; }
    meta_t m = meta_get();
    if (!m.ok) { *why = "the mission data"; return 1; }
    if (m.mi || ms_pick_unconfirmed(c.day) || g_ms_noshow || cg_pick_free(c.day) || (!cl13_enabled() && g_ms_offer_day == c.day)) return 0;      // running, a pick on its way, or no page to pick on
    *why = "the mission pick"; return 2;
}
static int cg_risk(cg_risk_t *r) {     // 1 = the match about to be played is one of an attack's three
    clan_t c = clan_get();
    meta_t m = meta_get();
    memset(r, 0, sizeof *r);
    if (g_no_clan || !c.ok || c.st != 1 || !c.fac || c.rc) return 0;
    int s = ev_win_start(c.day);
    if (s < 0 || ev_kind_at(s) != 2) return 0;
    r->day = c.day; r->start = s; r->match = c.day - s + 1; r->size = c.h + c.hu + c.s;
    if (m.ok && MIS_VALID(m.mi) && m.mev) {
        r->mi = m.mi; r->cnt = m.mp;
        for (int k = 0; k < 3; k++) { r->goal[k] = mis_goal_m(&m, m.mi, k); if (r->cnt >= r->goal[k]) r->reached = k + 1; }
    }
    r->pct = ev_loss_pct(s, r->reached);
    { float f = (float)((float)r->size * ((float)r->pct / 100.0f)); r->lost = (int)f; if ((float)r->lost < f) r->lost++; }      // clan.py: ceil of the float32 product (25 x 60% = 16)
    if (r->lost > r->size) r->lost = r->size;
    r->foe = g_cg.horde_day == s ? 3 : g_cg.known_day != s ? 0 : c.fac == 1 ? 1 : 2;
    return 1;
}
static void cb_open(int kind, int how, int id) {
    memset(&g_cb, 0, sizeof g_cb);
    g_cb.kind = kind; g_cb.how = how; g_cb.id = id; g_cb.st = 1; g_cb.due_at = GetTickCount64();
    if (kind == CB_K_RISK) cg_risk(&g_cb.r);
}
static void cb_pick_open(int id) { if (!g_cb.st) { cb_open(CB_K_PICK, 0, id); xlog("clan flow: START THIS MISSION? (%s)", MIS[id].name); } }
// An ended clan (it died or survived) has its event result, its end screens and CHOOSE YOUR SIDE first: no search after a match and no party
// follow before the new side is picked (the search after the match had come before the end screens, which showed only once the player left
// the lobby). FIND MATCH itself is not held: when the side page fails, the veil watchdog frees the MP menu and that player must still be able to play.
static int cg_clan_over(void) { clan_t c = clan_get(); return c.ok && (c.st == 2 || c.st == 3); }
static int cg_gate(int how) {
    const char *why = "";
    uint64_t now = GetTickCount64();
    if (g_no_clan || cg_off()) return 1;
    if (how != CG_FIND && cg_clan_over()) {
        static uint64_t said;
        if (now - said > 10000) { said = now; xlog("clan flow: the clan ended - the %s waits for its end screens and the new side", how == CG_REQ ? "search after the match" : "party follow"); }
        return 0;
    }
    int due = cg_due(&why);
    if (due == 1 && how == CG_REQ) due = 0;      // (requeue.c rq_ms_hold has waited already)
    if (due == 1) {                    // not known yet: not for ever
        if (!g_cg.wait_at || now - g_cg.wait_last > 5000) { g_cg.wait_at = now; xlog("clan flow: the search waits for %s", why); }
        g_cg.wait_last = now;
        if (now - g_cg.wait_at > CG_UNSURE_MS) { static int nl; if (LOGCAP(nl, 20)) xlog("clan flow: still waiting for %s after %d s - the search goes on", why, CG_UNSURE_MS / 1000); due = 0; }
    } else g_cg.wait_at = 0;
    if (due) {
        if (how == CG_FIND && !g_cg.want) { g_cg.want = how; g_cg.want_at = now; xlog("clan flow: FIND MATCH waits for %s", why); if (due == 1) ui_deny("LOADING THE CLAN"); }
        return 0;
    }
    cg_risk_t r;
    if (!cg_risk(&r)) return 1;
    if (g_cg.pass && g_cg.pass_day == r.day && now - g_cg.pass_at < 60000) { g_cg.pass = 0; return 1; }
    if (!g_cb.st) {
        g_cg.back = 0;
        cb_open(CB_K_RISK, how, 0);
        xlog("clan flow: YOUR CLAN IS AT RISK due (day %d, match %d of 3, %d%%, mission %d at %d)", r.day, r.match, r.pct, r.mi, r.cnt);
    }
    return 0;
}
static int cg_back(int how) { int b = g_cg.back >> how & 1; g_cg.back &= ~(1 << how); return b; }      // BACK on the box (told to each search once)
static void cg_private(void) { g_cg.want = 0; g_cg.priv = 1; g_cg.priv_at = GetTickCount64(); }      // privlobby.c: a private match's search, none of this is for it
static int cg_searching(void) { int s = *(volatile int *)VMA(0x180167968); return s == 4 || (s == 3 && *(volatile uint8_t *)VMA(0x180189bb3)); }      // (3 without the flag: a leftover, mk_search_go clears it)
static void cb_done(void) {            // the box is gone: its answer
    int kind = g_cb.kind, how = g_cb.how, ans = g_cb.ans, id = g_cb.id;
    g_cb.st = 0;
    xlog("clan flow: box closed (%s: %s)", kind == CB_K_PICK ? "mission" : "risk", ans == 1 ? "yes" : "back");
    if (kind == CB_K_PICK) { if (ans == 1) cl13_pick_go(id); return; }
    if (ans == 1) {
        g_cg.pass = how; g_cg.pass_day = g_cb.r.day; g_cg.pass_at = GetTickCount64();
        if (how == CG_FIND) { g_cg.want = how; g_cg.want_at = g_cg.pass_at; }
    } else { g_cg.back = 1 << CG_REQ | 1 << CG_FOLLOW; g_cg.want = g_cg.pass = 0; }     // (one BACK stops every search that is waiting)
}
// ---- the page
static const char *cb_unit(int id, int n) {       // "executions" / "execution"
    static char b[2][24]; static int k;
    char *o = b[k ^= 1];
    const char *u = MIS[id].unit;
    size_t i = 0;
    for (; u[i] && i < sizeof b[0] - 1; i++) o[i] = u[i] >= 'A' && u[i] <= 'Z' ? (char)(u[i] + 32) : u[i];
    if (n == 1 && i > 1 && o[i - 1] == 's') i--;
    o[i] = 0;
    return o;
}
// Each line is one whole text (other languages order a sentence their own way and bend the unit by the number): the first line is translated
// here, so that the second one, after the newline, is a key of its own when the box text is set.
static void cb_risk_msg(const cg_risk_t *r, char *b, size_t n) {
    static const char *const LAST[4] = {
        "This is the " CB_EM("last match") " before the attack.", "This is the " CB_EM("last match") " before the Seraphite attack.",
        "This is the " CB_EM("last match") " before the WLF attack.", "This is the " CB_EM("last match") " before the horde arrives."};
    static const char *const SOON[4] = {
        "The attack comes in " CB_EM("%d matches") ".", "The Seraphites attack in " CB_EM("%d matches") ".",
        "The WLF attacks in " CB_EM("%d matches") ".", "The horde arrives in " CB_EM("%d matches") "."};
    char l1[240], l2[200];
    if (!r->mi) snprintf(l2, sizeof l2, "No mission is running for it.");
    else if (r->reached >= 3) snprintf(l2, sizeof l2, "Your clan is as well prepared as it can be.");
    else {
        int more = r->goal[r->reached] - r->cnt;
        const char *u1 = cb_unit(r->mi, 1), *un = cb_unit(r->mi, 2);          // ("Get 1 more down ..." is a key of its own, the rest a %d one)
        if (r->pct >= 100) { if (more == 1) snprintf(l2, sizeof l2, "Get 1 more %s or your whole clan is lost.", u1); else snprintf(l2, sizeof l2, "Get %d more %s or your whole clan is lost.", more, un); }
        else if (more == 1) snprintf(l2, sizeof l2, "Get 1 more %s to lose %d%% instead.", u1, ev_loss_pct(r->start, r->reached + 1));
        else snprintf(l2, sizeof l2, "Get %d more %s to lose %d%% instead.", more, un, ev_loss_pct(r->start, r->reached + 1));
    }
    if (r->match >= 3) snprintf(l1, sizeof l1, "%s", LAST[r->foe & 3]);
    else snprintf(l1, sizeof l1, SOON[r->foe & 3], 4 - r->match);
    snprintf(b, n, "%s\n%s", loc_tr(l1), l2);
}
static void cb_draw_pick(void) {
    char b[160], p[96], u[64];
    meta_t m = meta_get();
    clan_t c = clan_get();
    int id = g_cb.id, s = ev_win_start(c.day), atk = s >= 0 && ev_kind_at(s) == 2, left = s >= 0 ? 3 - (c.day - s) : 3;
    cl13_ms_upper(u, sizeof u, MIS[id].name); mb_text(CB_PICK ".cbName", u);
    cl13_ms_upper(u, sizeof u, MIS[id].unit);
    for (int k = 0; k < 3; k++) {
        snprintf(p, sizeof p, CB_PICK ".cbT%d", k); snprintf(b, sizeof b, "TIER %d", k + 1); mb_text(p, b);
        snprintf(p, sizeof p, CB_PICK ".cbG%d", k); snprintf(b, sizeof b, "%d %s", mis_goal_m(&m, id, k), u); mb_text(p, b);
        snprintf(p, sizeof p, CB_PICK ".cbL%d", k);
        if (atk) snprintf(b, sizeof b, CB_RED("LOSE %d%%"), ev_loss_pct(s, k + 1));
        else { int sv = mis_growth(c.h + c.hu + c.s, k); snprintf(b, sizeof b, sv == 1 ? "+%d SURVIVOR" : "+%d SURVIVORS", sv); }
        mb_text(p, b);
    }
    if (left == 1) snprintf(b, sizeof b, "You have 1 match. The mission cannot be changed.");
    else snprintf(b, sizeof b, "You have %d matches. The mission cannot be changed.", left);
    mb_text(CB_PICK ".cbPickMsg", b);
}
static void cb_draw_risk(void) {
    char b[400], p[96], u[64];
    const cg_risk_t *r = &g_cb.r;
    cb_risk_msg(r, b, sizeof b); mb_text(CB_RISK ".cbMsg", b);
    snprintf(u, sizeof u, "%d%%", r->pct);
    snprintf(b, sizeof b, CB_RED("%s"), u); mb_text(CB_RISK ".cbBig", b);
    mb_text(CB_RISK ".cbAt1", CB_RED("OF YOUR POPULATION AT RISK"));
    snprintf(b, sizeof b, "%d OF %d SURVIVORS DIE IF YOU GET NO FURTHER", r->lost, r->size); mb_text(CB_RISK ".cbAt2", b);
    mb_vis(CB_MIS, r->mi != 0);
    int top = r->goal[2], mid = r->mi && top > 0;
    if (mid) {
        cl13_ms_upper(u, sizeof u, MIS[r->mi].name); mb_text(CB_MIS ".cbMisNm", u);
        snprintf(b, sizeof b, CB_EM("%d") " / %d", r->cnt, top); mb_text(CB_MIS ".cbMisC", b);
    }
    if (!mb_due(CB_RISK, 6, 1)) return;             // (the places: once the box is up, and while its first frames settle)
    snprintf(u, sizeof u, "%d%%", r->pct);
    float x = nr_twf(u, CB_BIG_PT) + 60.0f, right = 0.0f;
    w_pivot(ui_w(CB_RISK ".cbAt1"), x, CB_L1_Y); w_pivot(ui_w(CB_RISK ".cbAt2"), x, CB_L2_Y);
    if (!mid) return;
    nr_bar(CB_MIS ".cbBarF", 0.0f, MB_FW, CB_BAR_YC, (float)(r->cnt < top ? r->cnt : top) / (float)top);
    for (int k = 2; k >= 0; k--) {
        int have = r->cnt >= r->goal[k];
        float tx = MB_FW * (float)r->goal[k] / (float)top;
        snprintf(p, sizeof p, CB_MIS ".cbTk%d", k); w_pivot(ui_w(p), tx - 3.0f, CB_TICK_Y); w_alpha(ui_w(p), have ? 1.0f : 110.0f / 255.0f);
        snprintf(u, sizeof u, "%d  LOSE %d%%", r->goal[k], ev_loss_pct(r->start, k + 1));
        if (k < 2 && tx > right) tx = right;                 // (the next one's label starts here)
        right = tx - nr_twf(u, 34.0f) - 30.0f;
        snprintf(p, sizeof p, CB_MIS ".cbTl%d", k); w_pivot(ui_w(p), tx - CB_TL_W, CB_TL_Y);
        if (have) snprintf(b, sizeof b, CB_EM("%s"), u); else snprintf(b, sizeof b, "%s", u);
        mb_text(p, b);
    }
}
static void cb_draw(uint64_t now, uint64_t auto_at, int focus) {
    static const char *const B_PICK[2] = {"BACK", "START MISSION"}, *const B_RISK[2] = {"BACK", "FIND MATCH"};
    int pick = g_cb.kind == CB_K_PICK;
    char b[96] = "";
    mb_height(&g_cb_mb, CB_BOX, "cb", pick ? CB_H_PICK : CB_H_RISK);
    mb_draw(&g_cb_mb, CB_BOX, "cb", pick ? "START THIS MISSION?" : "YOUR CLAN IS AT RISK", pick ? B_PICK : B_RISK, 2, focus);
    mb_vis(CB_PICK, pick); mb_vis(CB_RISK, !pick);
    if (pick) cb_draw_pick(); else cb_draw_risk();
    if (!pick && auto_at) snprintf(b, sizeof b, "MATCH %d OF 3  -  CONTINUES IN %d S", g_cb.r.match, auto_at > now ? (int)((auto_at - now + 999) / 1000) : 0);
    else if (!pick) snprintf(b, sizeof b, "MATCH %d OF 3", g_cb.r.match);
    mb_text(CB_BOX ".cbFoot.cbNote", b);
}
static void cb_page(int entered) {
    static uint64_t t0, out_at, auto_at; static int h_sel, h_back, h_l, h_r, h_esc, hov_last, focus;
    static float a_grp, a_dim;
    uint64_t now = GetTickCount64();
    int esc = game_focused() && (GetAsyncKeyState(VK_ESCAPE) & 0x8000) != 0;
    if (entered) {
        g_cb.st = 3; t0 = now; out_at = 0; hov_last = -1; focus = 1;
        h_sel = h_back = h_l = h_r = h_esc = 1;      // whatever is held when the page opens
        a_grp = a_dim = -1.0f;
        auto_at = g_cb.kind == CB_K_RISK && g_cb.how != CG_FIND ? now + CB_AUTO_MS : 0;
        mb_begin(&g_cb_mb, CB_H_RISK);
        ui_sfx("sfx-open");
        xlog("clan flow: box up (%s)", g_cb.kind == CB_K_PICK ? "mission" : "risk");
    }
    int sel = menu_edge(0x6695c5b7921bb5ddULL /* menu-select */, &h_sel), back = menu_edge(fnv64("menu-back"), &h_back);
    int lf = menu_edge(0xe087ad207d99e6a0ULL /* menu-left */, &h_l), rt = menu_edge(0xa23d5059e72fc835ULL /* menu-right */, &h_r);
    if (esc && !h_esc) back = 1;
    h_esc = esc;
    if (out_at) {                                   // leaving: box + dim fade out in 0.25 s, then the page pops
        float f = 1.0f - (float)(now - out_at) / 250.0f;
        if (f < 0.0f) f = 0.0f;
        w_alpha(ui_w("anim-group"), f); w_alpha(ui_w("cbDimG"), f);
        if (now - out_at >= 250) { pop_page(); cb_done(); }
        return;
    }
    int hov = mb_hover(&g_cb_mb), f0 = focus;
    if (hov >= 0 && hov != hov_last) focus = hov;
    hov_last = hov;
    if (lf) focus = 0;
    if (rt) focus = 1;
    if (focus != f0) ui_sfx("sfx-cycle");
    int act = g_click_edge && hov >= 0 ? hov : sel && !ui_select_is_mouse() && now - t0 > 600 ? focus : back ? 0 : -1;
    if (g_test_autofind && act < 0 && now - t0 > 3000) act = 1;                                   // A/B test aid
    if (act < 0 && auto_at && now >= auto_at) { act = 1; xlog("clan flow: the risk box went on by itself"); }
    if (act >= 0) { g_cb.ans = act == 1 ? 1 : 2; out_at = now; ui_sfx("sfx-select"); }
    cb_draw(now, auto_at, focus);
    float fin = (float)(now - t0) / 250.0f; if (fin > 1.0f) fin = 1.0f;
    ln_put("anim-group", &a_grp, fin);
    ln_put("cbDimG", &a_dim, fin);
}
static int cb_click_hit(void) { return mb_hover(&g_cb_mb) >= 0; }
static int cb_on_top(void) { return g_cb.kind == CB_K_PICK && g_cb_page && top_page() == g_cb_page; }      // clan13.c: the clan page stays up under its box
static void cb_tick(void) {            // once a frame (main tick, after rc_tick)
    static uint64_t PMAIN, PFM, PEV, last_top;
    uint64_t top = top_page(), now = GetTickCount64();
    if (!PMAIN) { PMAIN = page_id("main-menu"); PFM = page_id("find-match-menu"); PEV = page_id("clan-event"); g_cb_page = page_id("clan-box"); }
    int entered = top != last_top;
    last_top = top;
    if (g_cb_page && top == g_cb_page) {
        static uint64_t left_f;
        if (g_cb.st) left_f = 0;
        else if (!left_f) left_f = now;
        else if (now - left_f > 800) { left_f = now; pop_page(); xlog("clan flow: a box page with no box - popped"); }       // (covered by another page while it was up)
        if (!g_cb.st) { w_alpha(ui_w("anim-group"), 0.0f); w_alpha(ui_w("cbDimG"), 0.0f); return; }    // popped, still drawn 1-2 frames
        cb_page(entered || g_cb.st != 3);
        return;
    }
    if (g_cb.st == 3) {                // the engine pops a page on menu-back by itself; or the match / the title came
        if (!g_cb.ans) g_cb.ans = 2;
        cb_done();
        return;
    }
    if (g_cb.st) {
        if (top != (g_cb.kind == CB_K_PICK ? cl13_page_id() : PMAIN)) { if (now - g_cb.due_at > 3000) { g_cb.st = 0; xlog("clan flow: another page came up - the box is dropped (asked again)"); } return; }
        g_cb.due_at = now;
        if (g_cb.kind == CB_K_RISK && (g_lds_hold || ln_busy() || kn_busy() || rc_busy() || g_ev.pending)) return;
        if (g_cb.st == 2) {
            if (now - g_cb.pushed_at <= 1500) return;
            if (g_cb.pushes >= 3) { xlog("clan flow: to1/clan-box never came up - going on without it"); g_cb.ans = 1; cb_done(); return; }
        }
        push_page("to1/clan-box");
        g_cb.st = 2; g_cb.pushes++; g_cb.pushed_at = now;
        return;
    }
    int ses = *(volatile int *)VMA(0x180167968), sub = match_substate();
    if (g_cg.priv && now - g_cg.priv_at > 10000 && top != PFM && (top == PMAIN || sub == 6)) g_cg.priv = 0;
    // FIND MATCH was pressed, then the player went to another page (not one of this flow) or joined a party: the press is over
    if (g_cg.want) {
        int away = top != PMAIN && top != PFM && top != PEV && top != cl13_page_id() && !g_pm.pending && !cl13_post_active() && !ln_busy() && !kn_busy() && !rc_busy();
        if (!away) g_cg.off_at = now;
        if (now - g_cg.off_at > 2000 || fr_party_member()) { g_cg.want = 0; xlog("clan flow: FIND MATCH is dropped (%s)", fr_party_member() ? "party member" : "another page"); }
    } else g_cg.off_at = now;
    // FIND MATCH was pressed: on with it once everything that comes first is done
    if (g_cg.want) {
        if (now - g_cg.want_at > 300000 || sub == 6 || (now - g_cg.want_at > 5000 && (top == PFM || cg_searching()))) g_cg.want = 0;      // (5 s: a search just left is still winding down)
        else if (top == PMAIN && !cg_searching() && !ln_busy() && !kn_busy() && !rc_busy() && !rf_hold() && !g_pm.pending && !cl13_post_active() && g_lo_state == LO_NONE && !ms_switching() &&
                 !cg_no_steam() && cg_gate(g_cg.want)) { g_cg.want = 0; xlog("clan flow: search page pushed"); mk_search_go(); }
    }
    // a search is on, but an event screen or a mission pick is due after all (the server's answer came late): out of it once a day, then on with it
    if (top == PFM && ses == 3 && sub != 6 && !g_mm_back && !g_test_autofind && !rf_hold() && !fr_party_member() && !cg_off() && !g_cg.priv && !(g_move_ms && now - g_move_ms < 90000)) {
        const char *why = "";
        clan_t c = clan_get();
        if (c.ok && c.day != g_cg.pulled_day && cg_due(&why) == 2) {
            g_cg.pulled_day = c.day; g_cg.want = CG_FIND; g_cg.want_at = now; g_mm_back = 1;
            xlog("clan flow: searching, but %s is due - back to the MP menu for it", why);
        }
    }
}
