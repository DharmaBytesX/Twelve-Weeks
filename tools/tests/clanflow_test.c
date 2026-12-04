// clanflow_test.c - the rules of clanbox.c without the game: what comes before a search, the box's answers, its texts (test_clanflow.py builds and runs it)
#include <stdint.h>
#include <stdio.h>
#include <string.h>
#include <stdlib.h>
#include <windows.h>
#define MIS_N 64
#define VMA(a) ((a) == 0x180189bb3 ? (uintptr_t)&g_srch : (uintptr_t)&g_ses)
#define xlog(...) ((void)0)
#define LOGCAP(a, b) ((a)++ < (b))
typedef struct { int ok, fac, st, day, h, hu, s, lday, ev, evn, levk, rc, lmh; } clan_t;
typedef struct { int ok, mi, mp, mr[MIS_N], mg[3], mev; } meta_t;
typedef struct { int foc; float h; } mb_t;
static struct { int pending; } g_ev, g_pm;
static clan_t C = {1, 1, 1, 20, 20, 3, 2};
static meta_t M = {1};
static int g_srch = 1, g_ses = 2, g_sub, g_no_clan, g_test_autofind, g_lds_hold, g_lo_state, g_ms_offer_day = -1, g_unconf, g_click_edge, g_hov = -1, g_sel, g_backk, g_member, g_gone, g_picked, g_wanted;
enum { LO_NONE };
static LONG g_ms_day_rx = -1, g_meta_rx, g_clan_fail;
static uint64_t g_move_ms;
static uint64_t T = 1000000, g_top = 1;
#define GetTickCount64() T
#define GetAsyncKeyState(k) 0
static int game_focused(void) { return 0; }
static const char *loc_tr(const char *s) { return s; }
static clan_t clan_get(void) { return C; }
static meta_t meta_get(void) { return M; }
static int ev_wanted(const clan_t *c) { (void)c; return g_wanted; }
static int ev_kind_at(int s) { static const int A[7] = {15, 30, 35, 50, 65, 75, 80}; if (s < 5 || s > 80 || s % 5) return 0; for (int i = 0; i < 7; i++) if (A[i] == s) return 2; return 1; }
static int ev_win_start(int day) { for (int s = day; s >= 0 && s > day - 3; s--) if (ev_kind_at(s)) return s; return -1; }
static int ev_loss_pct(int day, int tier) { static const int E[4] = {60, 40, 20, 10}, A[4] = {100, 60, 40, 20}; return (day == 15 || day == 30 ? E : A)[tier]; }
static int ms_pick_unconfirmed(int d) { (void)d; return g_unconf; }
static const struct { const char *name, *unit; int g[8]; } MIS[MIS_N] = {[2] = {"Executions", "Executions", {2, 4, 7, 12}}};
#define MIS_VALID(x) ((x) >= 1 && (x) < MIS_N && MIS[(x)].name)
static int mis_goal_m(const meta_t *m, int id, int k) { return m->mi == id && m->mg[k] > 0 ? m->mg[k] : MIS[id].g[k]; }
static int mis_growth(int n, int k) { return n * (k + 5) / 100 + 1; }
static FILE *exe_side_open(const char *n, const char *m) { (void)n; (void)m; return NULL; }
static uint64_t page_id(const char *p) { return !strcmp(p, "main-menu") ? 1 : !strcmp(p, "find-match-menu") ? 2 : !strcmp(p, "clan-box") ? 3 : 9; }
static uint64_t top_page(void) { return g_top; }
static uint64_t fnv64(const char *s) { (void)s; return 77; }
static int g_never;
static void push_page(const char *p) { (void)p; if (!g_never) g_top = 3; }
static uint64_t g_below = 1;
static void pop_page(void) { g_top = g_below; }
static uint64_t cl13_page_id(void) { return 4; }
static int menu_edge(uint64_t sid, int *h) { int on = sid == 77 ? g_backk : sid == 0x6695c5b7921bb5ddULL ? g_sel : 0, e = on && !*h; *h = on; return e; }
static int ui_select_is_mouse(void) { return 0; }
static void ui_sfx(const char *s) { (void)s; }
static int g_denied;
static void ui_deny(const char *s) { (void)s; g_denied++; }
static uint64_t ui_w(const char *p) { (void)p; return 1; }
static void w_alpha(uint64_t w, float a) { (void)w; (void)a; }
static void w_pivot(uint64_t w, float x, float y) { (void)w; (void)x; (void)y; }
static void ln_put(const char *p, float *l, float a) { (void)p; *l = a; }
static float nr_twf(const char *t, float pt) { return (float)strlen(t) * pt * 0.55f; }
static void nr_bar(const char *p, float a, float b, float y, float f) { (void)p; (void)a; (void)b; (void)y; (void)f; }
#define MB_FW 1902.0f
static char msg[400], note[96], big[96], lose[3][96];
static void mb_text(const char *p, const char *t) {
    if (strstr(p, ".cbMsg")) snprintf(msg, sizeof msg, "%s", t);
    if (strstr(p, ".cbNote")) snprintf(note, sizeof note, "%s", t);
    if (strstr(p, ".cbBig")) snprintf(big, sizeof big, "%s", t);
    for (int k = 0; k < 3; k++) { char q[8]; snprintf(q, sizeof q, ".cbTl%d", k); if (strstr(p, q)) snprintf(lose[k], sizeof lose[k], "%s", t); }
}
static void mb_vis(const char *p, int on) { (void)p; (void)on; }
static int mb_due(const char *p, uint64_t k, uint64_t v) { (void)p; (void)k; (void)v; return 1; }
static void mb_begin(mb_t *m, float h) { m->h = h; }
static void mb_height(mb_t *m, const char *a, const char *b, float h) { (void)a; (void)b; m->h = h; }
static void mb_draw(mb_t *m, const char *a, const char *b, const char *t, const char *const *bt, int n, int f) { (void)m; (void)a; (void)b; (void)t; (void)bt; (void)n; (void)f; }
static int mb_hover(const mb_t *m) { (void)m; return g_hov; }
static int ln_busy(void) { return 0; }
static int kn_busy(void) { return 0; }
static int rc_busy(void) { return 0; }
static int ms_switching(void) { return 0; }
static int match_substate(void) { return g_sub; }
#include "../ext/clanbox.c"
static int cl13_enabled(void) { return 1; }
static void cl13_pick_go(int id) { g_picked = id; }
static void cl13_ms_upper(char *d, size_t n, const char *s) { snprintf(d, n, "%s", s); }
static int cl13_post_active(void) { return 0; }
static int fr_party_member(void) { return g_member; }
static int rf_hold(void) { return 0; }
static int cg_no_steam(void) { return 0; }
static int cg_search_waits(void) { return 0; }
static void mk_search_go(void) { g_gone++; g_top = 2; g_ses = 3; }
static int fails;
#define CHECK(c, w) do { int ok_ = (c); printf("%s %s\n", ok_ ? "ok  " : "FAIL", w); if (!ok_) fails++; } while (0)
static void run(int ms) { for (int t = 0; t < ms; t += 16) { T += 16; cb_tick(); } }
static void find(void) { if (cg_gate(CG_FIND)) mk_search_go(); }
static void reset(int day) {
    memset(&g_cb, 0, sizeof g_cb); memset(&g_cg, 0, sizeof g_cg); g_cg.horde_day = g_cg.known_day = g_cg.pulled_day = -1;
    memset(&M, 0, sizeof M); M.ok = 1; C.day = day; C.st = 1; g_top = 1; g_ses = 2; g_sub = 0; g_gone = 0; g_wanted = 0; g_unconf = 0; g_ms_noshow = 0; g_ms_fails = 0; g_ms_open_day = -1; g_clan_fail = 0; g_below = 1; g_never = 0; g_picked = 0; g_ms_day_rx = -1; g_mm_back = 0; g_member = 0; T += 1000000;
}
static void mission(int cnt, int a, int b, int c) { M.mi = 2; M.mp = cnt; M.mev = 1; M.mg[0] = a; M.mg[1] = b; M.mg[2] = c; }
static void press(int *k) { *k = 1; run(32); *k = 0; run(32); }
int main(void) {
    reset(23); find(); CHECK(g_gone == 1 && !g_cb.st, "no event: the search starts at once");
    reset(20); mission(0, 2, 4, 7); find(); CHECK(g_gone == 1, "a growth event with its mission running: no box");
    reset(20); find(); CHECK(!g_gone && g_cg.want, "a pick is due: FIND MATCH waits");
    run(40000); CHECK(!g_gone, "and waits for as long as it takes");
    mission(0, 2, 4, 7); run(100); CHECK(g_gone == 1 && !g_cg.want, "the mission runs: the search goes on by itself");
    reset(20); g_wanted = 1; find(); run(40000); CHECK(!g_gone, "an event screen is due: FIND MATCH waits");
    reset(23); g_wanted = -1; find(); run(14000); CHECK(!g_gone, "the day is not in yet: it waits");
    run(2000); CHECK(g_gone == 1, "at most 15 s");
    reset(23); C.st = 2; g_wanted = 0; find(); CHECK(g_gone == 1, "no living clan: nothing is in the way");
    for (int s = 2; s <= 3; s++) { reset(23); C.st = s; CHECK(!cg_gate(CG_REQ) && !cg_gate(CG_FOLLOW), s == 2 ? "a dead clan: no search after the match, no follow before the side pick" : "a clan that survived: the same"); }
    reset(23); CHECK(cg_gate(CG_REQ) && cg_gate(CG_FOLLOW), "the new side picked: they go on");
    C.st = 1;
    // the risk box
    reset(37); mission(1, 4, 7, 12); find(); CHECK(!g_gone && g_cb.st == 1 && g_cb.r.pct == 100 && g_cb.r.match == 3, "last match of an attack, nothing reached: 100%");
    run(300); CHECK(g_cb.st == 3 && strstr(msg, "last match") && strstr(msg, "Get 3 more executions or your whole clan is lost."), "its text");
    CHECK(!strcmp(note, "MATCH 3 OF 3") && strstr(big, "100%") && !strcmp(lose[0], "4  LOSE 60%") && !strcmp(lose[2], "12  LOSE 20%"), "note, percent, tiers");
    g_sel = 1; run(200); CHECK(!g_gone && g_cb.st == 3 && !g_cb.ans, "a key held from the press before does nothing"); g_sel = 0; run(800);
    run(60000); CHECK(g_cb.st == 3, "FIND MATCH's own box never goes on by itself");
    press(&g_sel); run(400); CHECK(g_gone == 1 && !g_cb.st, "FIND MATCH searches");
    reset(36); mission(5, 4, 7, 12); g_cg.known_day = 35; find(); run(1000);
    CHECK(g_cb.r.pct == 60 && strstr(msg, "The Seraphites attack in <font color=\"#E6E6E6\">2 matches</font>.") && strstr(msg, "Get 2 more executions to lose 40% instead."), "second match, first tier reached: 60%");
    press(&g_backk); run(400); CHECK(!g_gone && !g_cb.st && !g_cg.want, "BACK: no search");
    run(5000); CHECK(!g_gone && !g_cb.st, "and it stays away");
    find(); run(400); CHECK(g_cb.st == 3, "the next press asks again");
    g_top = 1; run(50); CHECK(!g_cb.st && !g_gone && !g_cg.want, "the page popped by the engine = BACK");
    reset(31); mission(8, 2, 4, 7); find(); run(400); CHECK(g_cb.r.pct == 10 && strstr(msg, "as well prepared"), "an early attack, every tier reached: 10%");
    reset(37); mission(6, 4, 7, 12); g_cg.horde_day = 35; find(); run(400); CHECK(strstr(msg, "before the horde arrives.") && strstr(msg, "Get 1 more execution to lose 40% instead."), "a horde, one to go");
    reset(37); M.mi = 2; find(); run(400); CHECK(g_cb.r.mi == 0 && g_cb.r.pct == 100 && strstr(msg, "No mission is running"), "a mission that does not count for the event");
    // the search after a match, the party follow
    for (int how = CG_REQ; how <= CG_FOLLOW; how++) {
        reset(37); mission(1, 4, 7, 12);
        int go = 0;
        for (int t = 0; t < 14500 && !go; t += 16) { T += 16; cb_tick(); if (g_top == 1 && !g_cb.st) go = cg_gate(how); }
        CHECK(!go && g_cb.st == 3 && strstr(note, "CONTINUES IN 1 S"), how == CG_REQ ? "requeue: the box counts down" : "follow: the box counts down");
        for (int t = 0; t < 3000 && !go; t += 16) { T += 16; cb_tick(); if (g_top == 1 && !g_cb.st) go = cg_gate(how); }
        CHECK(go && !g_cg.pass, "and goes on by itself, once");
        CHECK(!cg_gate(how), "the next search asks again");
        run(1000); press(&g_backk); run(400); CHECK(cg_back(how) && !cg_back(how), "BACK is told once");
    }
    reset(37); mission(1, 4, 7, 12); g_never = 1; find(); run(8000); CHECK(g_gone == 1, "a page that never comes up lets the search go on");
    reset(20); g_ms_noshow = 1; find(); CHECK(g_gone == 1, "a pick that never comes up lets the search go on");
    // the server's own rounding, the two searches at once, a pick that fails, private matches
    { cg_risk_t q; reset(36); mission(5, 4, 7, 12); cg_risk(&q); CHECK(q.size == 25 && q.lost == 16, "25 survivors at 60%: 16, as the server counts"); }
    reset(37); mission(1, 4, 7, 12); find(); run(1000); press(&g_sel); run(400); g_gone = 0; g_top = 1; g_ses = 2; g_cg.pass = 1; CHECK(cg_gate(CG_REQ), "a yes counts for whichever search starts");
    reset(37); mission(1, 4, 7, 12); find(); run(1000); press(&g_backk); run(400); CHECK(cg_back(CG_REQ) && cg_back(CG_FOLLOW), "BACK stops the waiting searches too");
    reset(20); cg_pick_failed(20); find(); CHECK(!g_gone, "one failed pick: still due"); cg_pick_failed(20); run(100); CHECK(g_gone == 1, "two: nobody is held");
    reset(20); g_clan_fail = 3; find(); CHECK(g_gone == 1, "the server is down: nobody is held");
    reset(20); cg_private(); g_top = 2; g_ses = 3; run(500); CHECK(!g_mm_back, "a private match's search is left alone");
    reset(20); find(); g_top = 8; run(3000); CHECK(!g_cg.want, "another page opened: the press is over");
    reset(37); mission(1, 4, 7, 12); g_ses = 3; g_srch = 0; find(); run(1000); press(&g_sel); run(400); CHECK(g_gone == 1, "a stale session state 3 does not stop it"); g_srch = 1;
    reset(37); mission(1, 4, 7, 12); find(); run(500); g_top = 8; run(50); g_below = 1; g_top = 3; run(1500); CHECK(g_top == 1, "a box page left on the stack is popped");
    // a search that is on already
    reset(20); g_top = 2; g_ses = 3; run(50); CHECK(g_mm_back == 1 && g_cg.want == CG_FIND, "searching with a pick due: out of it");
    g_mm_back = 0; run(500); g_top = 1; g_ses = 2; run(500); CHECK(!g_gone && g_cg.want, "back on the menu it waits for the pick"); mission(0, 2, 4, 7); run(100); CHECK(g_gone == 1, "then searches on");
    M.mi = 0; run(6000); CHECK(!g_mm_back, "once a day only");
    reset(20); g_top = 2; g_ses = 3; g_member = 1; run(50); CHECK(!g_mm_back, "a party member is not taken out");
    // START THIS MISSION?
    reset(35); g_top = g_below = 4; cb_pick_open(2); run(400); CHECK(g_cb.st == 3 && cb_on_top(), "the mission box is up over the clan page");
    run(1000); press(&g_backk); run(400); CHECK(!g_picked && !g_cb.st && g_top == 4, "BACK: no mission"); CHECK(!cb_on_top(), "the clan page has its keys back");
    cb_pick_open(2); run(1200); press(&g_sel); run(400); CHECK(g_picked == 2, "START MISSION sends it");
    reset(35); g_top = g_below = 4; cb_pick_open(2); run(50); g_top = 1; run(50); CHECK(!g_cb.st && !g_picked, "the page gone: no mission");
    printf(fails ? "FAILED: %d\n" : "all ok\n", fails);
    return fails != 0;
}
