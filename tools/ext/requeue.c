// requeue.c - the queue stays after a match: after a match ends, everybody in that
// queue goes straight to finding match (the lobby waits for everyone to be done with the post-match summary screens etc.), and the text changes from
// "Finding match.." to "Waiting for players.." for that duration. Included after friends13.c. Log prefix 'requeue:'.
//
// Server side: tools/requeue.py + daemon MatchMaker.end - every player still in the match at its end whose ext asked with 0xE3 flag 0x20 (this file is
// compiled in, jip_ask) gets a ticket; its next search is HELD until every other ticket holder of that match searches too (or went offline / cancelled /
// 120 s passed). Client side, here:
//   1. armed when the match ended while we were in it (match state 6 + the match-over byte lobby +0x2ca4: the end banner / scoreboard hold). A kick (admin /
//      AFK: msg_hook g_kick_ms) or leaving before the end never arms it; 300 s after the end it is given up (the server's ticket is gone by then too).
//   2. back on the MP menu (to1/main-menu on top, session state 2) with every post-match screen done - the scoreboard (clan13x), the supply counter
//      (to1/clan-postmatch), a clan event screen, no GEAR UP navigation - and 1.5 s settled: ask the daemon (op 0xBC sub 0, the mode-count poll; its 0xBD
//      reply carries "rq=1" while we hold a ticket). Yes: push to1/find-match-menu like move_rejoin_tick / the party follow do (winmm's page tick starts the
//      search; the daemon keeps our mode pick). An old daemon (no rq key) / no ticket: nothing happens, the player presses FIND MATCH as before.
//      A party member never pushes: the leader's search takes the ready members along (friends13.c fr_party_tick).
//   3. on the search page while a ticket is open: the same poll every 1.5 s; "rqw=<n>" (n > 0: our search waits for n players still on their post-match
//      screens) = the status label reads WAITING FOR PLAYERS... instead of winmm's FINDING MATCH... (settext_hook swaps the text, PL row in loc_pl.h).
// Cancelling the search (back on the search page) works as before: winmm sends 0x02, the daemon drops the ticket, the next poll clears the text.
// Off: t2r-no-requeue.txt next to the exe (no flag 0x20, no auto search, no text swap).
// 4. (lobby launch) the daemon starts a
//    lobby at 8/8 at once, or with 4+ players after T2R_MM_SIMPLE_WAIT_S without a new one; its 0xBD reply then carries " sw=<s> swn=<n>" (s until that
//    start). On the search page (any search, ticket or not) the same poll runs every RQ_SW_POLL_MS; the status label reads WAITING FOR MORE PLAYERS... m:ss,
//    counted down locally between polls (settext_hook, g_sw_left). An old daemon sends no sw key: FINDING MATCH... as before.
#define RQ_SW_POLL_MS 2000
#define RQ_ARM_MS 300000                 // = the daemon's T2R_REQUEUE_TICKET_S default (tools/requeue.py ticket_s)
// (the persistent lobby now comes right after the post-match summary: 3-4 seconds of the plain MP menu there were confusing and FIND MATCH
// pressed in that gap could break the search) the MP menu showed for 1.5 s of settle plus the ticket check's round trip.
// The ticket is now checked while the post-match screens are still up (RQ_PRE_MS), so a fresh yes pushes the search 0.6 s after the menu is on top.
// (The pages that can still come after the menu - clan post-match, event, GEAR UP - are their own gates below: g_pm / cl13_post_active / g_ev / g_lo_state.)
#define RQ_SETTLE_MS 600                 // MP menu on top this long before the push
#define RQ_PRE_MS 3000                   // the ticket check's rate while the post-match screens are up
#define RQ_FRESH_MS 4000                 // a yes this young pushes at once (no second check)
#define RQ_POLL_MS 1500                  // the waiting-text poll on the search page (modepick polls its counts at the same rate)
static struct {
    uint64_t armed, end_at, menu_since, asked_at, poll_at, chk, ans_t, pre_at;
    int off, ans_rq, ans_w, asked, pushed, ans_s, ans_b, ans_p;
} g_rq = {.off = -1, .ans_rq = -1};
static int g_sw_ans = -1, g_sw_n;            // the last reply's sw= / swn= (-1 = no countdown)
static uint64_t g_sw_t, g_sw_poll;
static volatile LONG g_rqp_busy, g_rqp_have;
static uint8_t g_rqp_req[66];
static char g_rqp_rep[160];
static int rq_off(void) {
    uint64_t now = GetTickCount64();
    if (g_rq.off < 0 || now - g_rq.chk > 5000) {
        g_rq.chk = now;
        FILE *f = exe_side_open("t2r-no-requeue.txt", "r");
        int o = f != NULL; if (f) fclose(f);
        if (o != g_rq.off) xlog("requeue: %s", o ? "off (t2r-no-requeue.txt)" : "on (the queue stays after a match)");
        g_rq.off = o;
    }
    return g_rq.off;
}
static DWORD WINAPI rqp_worker(LPVOID arg) {
    (void)arg;
    HMODULE ws = LoadLibraryA("ws2_32.dll");
    t2r_sin a;
    t2r_net net;
    LONG res = 2;
    if (ws && hm_server(&a) && t2r_net_load(&net, ws)) {
        uint8_t frame[3 + sizeof g_rqp_req];
        int n = (int)sizeof g_rqp_req + 1;
        frame[0] = (uint8_t)n; frame[1] = 0; frame[2] = 0xBC;
        memcpy(frame + 3, g_rqp_req, sizeof g_rqp_req);
        char rep[sizeof g_rqp_rep + 4];
        int got = t2r_rpc(&net, &a, frame, n + 2, rep, (int)sizeof rep - 1, 2000, 2000, 2000, NULL);
        int ln = got >= 3 ? (rep[0] & 0xff) + ((rep[1] & 0xff) << 8) : 0;
        if (ln >= 1 && got >= ln + 2 && (uint8_t)rep[2] == 0xBD && ln - 1 < (int)sizeof g_rqp_rep) {
            memcpy(g_rqp_rep, rep + 3, (size_t)ln - 1);
            g_rqp_rep[ln - 1] = 0;
            res = 1;
        }
    }
    InterlockedExchange(&g_rqp_have, res);
    InterlockedExchange(&g_rqp_busy, 0);
    return 0;
}
static int rqp_ask(void) {                  // op 0xBC [token][sub 0 = poll][0]: no side effect on the daemon
    static char tok[65];
    if (!tok[0] && !clan_token(tok)) { tok[0] = 0; return 0; }
    if (g_rqp_have || InterlockedCompareExchange(&g_rqp_busy, 1, 0)) return 0;
    memcpy(g_rqp_req, tok, 64);
    g_rqp_req[64] = 0; g_rqp_req[65] = 0;
    HANDLE h = CreateThread(NULL, 0, rqp_worker, NULL, 0, NULL);
    if (!h) { InterlockedExchange(&g_rqp_busy, 0); return 0; }
    CloseHandle(h);
    return 1;
}
static void rqp_parse(const char *t, int *rq, int *w) {      // "... rq=<0|1> rqw=<n> [rqs=<s> rqb=<n> rqp=<n>]" (an old daemon sends neither: no ticket)
    char k[16];
    int v, n;
    *rq = 0; *w = 0;
    g_rq.ans_s = g_rq.ans_b = g_rq.ans_p = 0;
    g_sw_ans = -1; g_sw_n = 0;
    while (sscanf(t, " %15[^= ]=%d%n", k, &v, &n) == 2) {
        if (!strcmp(k, "sw")) g_sw_ans = v;              // s until our lobby starts without more players
        else if (!strcmp(k, "swn")) g_sw_n = v;          // players in that lobby
        else if (!strcmp(k, "rq")) *rq = v;
        else if (!strcmp(k, "rqw")) *w = v;
        else if (!strcmp(k, "rqs")) g_rq.ans_s = v;      // (persistent lobby) s until the next match forms anyway
        else if (!strcmp(k, "rqb")) g_rq.ans_b = v;      // members back (searching)
        else if (!strcmp(k, "rqp")) g_rq.ans_p = v;      // members still on the post-match screens
        t += n;
    }
}
// the status label of the search page shows winmm's text again through settext_hook (which swaps it while g_rq_waiting is set)
static void rq_label_refresh(void) {
    typedef void (*fn_settext)(uint64_t, const char *);
    uint64_t w = ui_w("anim-group.statusLabel");
    if (w) ((fn_settext)VMA(0x180064450))(w, "FINDING MATCH...");
}
static void rq_disarm(const char *why) {
    if (g_rq.armed) xlog("requeue: %s", why);
    g_rq.armed = 0; g_rq.menu_since = 0; g_rq.asked = 0;
}
// The search was pushed 0.6 s after the supply counter closed, before the clan event
// screen and the mission picker came up (neither came at all, and the match ran the server's auto mission). Held while ms_requeue_hold says
// so (clanbox.c cg_due). An event screen or a pick that is due holds it until it is done; while the server's answer is still missing the hold
// ends after RQ_MS_HOLD_MS of MP menu time per match end.
#define RQ_MS_HOLD_MS 15000
static int rq_ms_hold(uint64_t now) {
    static uint64_t for_end, held, last_t; static const char *last; static int gave;
    const char *why = NULL;
    if (for_end != g_rq.end_at) { for_end = g_rq.end_at; held = 0; last_t = 0; last = NULL; gave = 0; }
    int hold = ms_requeue_hold(&why);
    if (!hold) {
        if (last && !gave) xlog("requeue: %s done - the search goes on", last);
        last = NULL; last_t = 0; return 0;
    }
    if (hold == 2 && !cg_off()) { if (why != last) { last = why; xlog("requeue: search held for %s", why); } last_t = now; return 1; }
    if (gave) return 0;
    if (last_t && now - last_t < 250) held += now - last_t;      // (MP menu time only: the event / mission pages in between do not count)
    last_t = now;
    if (held > RQ_MS_HOLD_MS) { gave = 1; xlog("requeue: still waiting for %s after %d s on the MP menu - searching anyway", why, RQ_MS_HOLD_MS / 1000); return 0; }
    if (why != last) { last = why; xlog("requeue: search held for %s", why); }
    return 1;
}
static int cg_search_waits(void) { return g_cg.want || (g_rq.armed && !g_rq.pushed) || fr_party_member(); }      // clan13.c: a search goes on after the pick, the page closes by itself
static void requeue_tick(void) {
    static uint64_t P_MM, P_FM;
    if (!P_MM) { P_MM = page_id("main-menu"); P_FM = page_id("find-match-menu"); }
    uint64_t now = GetTickCount64();
    int off = rq_off();
    uint8_t sub = match_substate();
    uint8_t *lo = lobby_obj();
    if (!off && sub == 6 && lo && !IsBadReadPtr(lo + 0x2ca4, 1) && lo[0x2ca4]) {      // 1. the match ended while we were in it
        if (!g_rq.armed) xlog("requeue: match over - we search again by ourselves once the post-match screens are done (if the server keeps our ticket)");
        if (!g_rq.armed) cg_back(CG_REQ);
        g_rq.armed = g_rq.end_at = now; g_rq.pushed = 0; g_rq.asked = 0; g_rq.menu_since = 0;
    }
    int rq = -1, w = 0;
    if (g_rqp_have) {
        if (g_rqp_have == 1) { rqp_parse(g_rqp_rep, &rq, &w); g_sw_t = now; }
        InterlockedExchange(&g_rqp_have, 0);
        g_rq.ans_rq = rq; g_rq.ans_w = rq == 1 ? w : 0;
        g_rq.ans_t = now;
    }
    // the ticket check runs ahead, while the post-match screens are up: the push below then needs no round trip of its own
    if (!off && g_rq.armed && !g_rq.pushed && sub != 6 && !g_rqp_busy && !g_rqp_have && now >= g_rq.pre_at && rqp_ask()) g_rq.pre_at = now + RQ_PRE_MS;
    if (g_rq.armed && g_kick_ms > g_rq.armed) rq_disarm("kicked from the match - no requeue");
    if (g_rq.armed && now - g_rq.armed > RQ_ARM_MS) rq_disarm("no MP menu within 300 s of the match end - given up");
    int st = *(volatile int *)VMA(0x180167968);
    uint64_t top = top_page();
    // 3. WAITING FOR PLAYERS... while the daemon holds our search for the others of the last match
    // (also when the search was pushed by someone else - the player's own FIND MATCH press or the A/B autofind - within 300 s of our last match end;
    // the label and the lobby rows stayed FINDING MATCH... / plain then. The daemon's answer decides: no ticket, no lobby.)
    int onfm = !off && top == P_FM && st == 3 && sub != 6 && ((g_rq.pushed && now - g_rq.pushed < RQ_ARM_MS) || (g_rq.end_at && now - g_rq.end_at < RQ_ARM_MS));
    if (onfm && !g_rqp_busy && now >= g_rq.poll_at) { g_rq.poll_at = now + RQ_POLL_MS; rqp_ask(); }
    int wt = onfm && g_rq.ans_rq == 1 && g_rq.ans_w > 0;
    // 4. the lobby-start countdown, any search on the search page (a requeue wait above keeps its own text)
    int onsp = !off && top == P_FM && st == 3 && sub != 6;
    if (onsp && !onfm && !g_rqp_busy && !g_rqp_have && now >= g_sw_poll && rqp_ask()) g_sw_poll = now + RQ_SW_POLL_MS;
    {
        int l = -1;
        if (onsp && !wt && g_sw_ans >= 0 && now - g_sw_t < 3 * RQ_SW_POLL_MS + 2000) {      // (a stale answer: no countdown)
            int64_t ms = (int64_t)g_sw_ans * 1000 - (int64_t)(now - g_sw_t);
            l = ms > 0 ? (int)((ms + 999) / 1000) : 0;
        }
        if (l != g_sw_left) {
            int was = g_sw_left;
            g_sw_left = l;
            if (top == P_FM && st == 3) rq_label_refresh();
            if ((was < 0) != (l < 0)) {
                static int nl;
                if (nl++ < 40) {
                    if (l >= 0) xlog("requeue: lobby of %d - starts without more players in %d s (WAITING FOR MORE PLAYERS...)", g_sw_n, l);
                    else xlog("requeue: lobby countdown off (FINDING MATCH...)");
                }
            }
        }
    }
    // (persistent lobby) the label's lobby part: members back / members and the countdown, counted down locally between the 1.5 s polls
    {
        int l = 0, b = 0, p = 0;
        if (wt) {
            b = g_rq.ans_b; p = g_rq.ans_p;
            int64_t ms = (int64_t)g_rq.ans_s * 1000 - (int64_t)(now - g_rq.ans_t);
            l = g_rq.ans_s > 0 ? (ms > 0 ? (int)((ms + 999) / 1000) : 0) : 0;
        }
        if (l != g_rq_left || b != g_rq_back || p != g_rq_post) {
            int chg = b != g_rq_back || p != g_rq_post;
            g_rq_left = l; g_rq_back = b; g_rq_post = p;
            if (wt && wt == g_rq_waiting && top == P_FM && st == 3) rq_label_refresh();
            if (chg && wt) { static int nl; if (nl++ < 40) xlog("requeue: lobby %d/%d back, next match in %d s at the latest", b, b + p, l); }
        }
    }
    if (!onfm && g_rq.pushed && top != P_FM && now - g_rq.pushed > 3000) g_rq.pushed = 0;     // (left the search page: cancelled or matched; the push needs a few frames)
    if (wt != g_rq_waiting) {
        g_rq_waiting = wt;
        xlog("requeue: search page reads %s%s", wt ? "WAITING FOR PLAYERS..." : "FINDING MATCH...", wt ? "" : " again");
        if (wt) { static int nw; if (nw++ < 40) xlog("requeue: waiting for %d player(s) still on the post-match screens", g_rq.ans_w); }
        if (top == P_FM && st == 3) rq_label_refresh();
    }
    // 2. back on the MP menu, every post-match screen done: search again
    if (!g_rq.armed || g_rq.pushed) return;
    if (off) { rq_disarm("off"); return; }
    if (sub == 6 || top != P_MM || st != 2 || g_pm.pending || cl13_post_active() || g_ev.pending || g_lo_state != LO_NONE || g_mm_back
        || ms_world_busy() || rf_hold() || rc_busy() || cb_busy()) { g_rq.menu_since = 0; g_rq.asked = 0; return; }      // (not before a side pick's scene reload - its level load drops the session)
    if (cg_back(CG_REQ)) { rq_disarm("BACK on the clan's risk box - press FIND MATCH"); return; }
    if (rq_ms_hold(now)) { g_rq.menu_since = 0; return; }       // the clan event screen + the mission picker come first (ms_requeue_hold)
    if (g_steam_only && !steam_connected()) { g_rq.menu_since = 0; return; }           // (FIND MATCH is refused then anyway)
    if (fr_in_party() && !g_f13.me_leader) { rq_disarm("party member - the leader's search takes us along (ready state kept)"); return; }
    if (!g_rq.menu_since) { g_rq.menu_since = now; return; }
    if (now - g_rq.menu_since < RQ_SETTLE_MS) return;
    if (!g_rq.asked && !(g_rq.ans_rq == 1 && now - g_rq.ans_t < RQ_FRESH_MS)) {      // (a fresh yes from the check ahead: no second one)
        if (!g_rqp_busy && !g_rqp_have && rqp_ask()) { g_rq.asked = 1; g_rq.asked_at = now; g_rq.ans_rq = -2; }
        return;
    }
    if (g_rq.ans_rq == -2) {                                   // the answer is on its way
        if (now - g_rq.asked_at > 8000) rq_disarm("the server did not answer the ticket check - press FIND MATCH");
        return;
    }
    if (g_rq.ans_rq != 1) { rq_disarm(g_rq.ans_rq == 0 ? "the server has no ticket for us (cancelled / timed out / older server) - nothing pushed" : "no answer from the server - nothing pushed"); return; }
    if (!cg_gate(CG_REQ)) return;                              // YOUR CLAN IS AT RISK before a match of an attack (clanbox.c; it goes on by itself after 15 s)
    g_rq.armed = 0; g_rq.pushed = now; g_rq.poll_at = now + 500;
    g_pq_auto = now;                                           // (a party leader's own push: fr_search_gate lets it through like the follow push)
    push_page_now("to1/find-match-menu");
    xlog("requeue: post-match screens done, %.1f s after the match end, %.1f s on the MP menu - search page pushed (same mode; the lobby waits for the others of the last match)",
         (now - g_rq.end_at) / 1000.0, (now - g_rq.menu_since) / 1000.0);
}

// ---- closing the window in a match is not a way around the clan left-early day -------------------------------------------
// Closing the game window in a match (Alt+F4, the title bar X) dropped the session like a crash, and the daemon excused crashes: the clan kept its
// day. Just before the window handles the close, we tell the daemon (op 0xBC sub 3, waited for: the reply comes after the daemon stored it, so it
// lands before the session drops); the daemon then counts the drop as the player's own leave. A crash never gets here (no close message).
// A thread-local WH_CALLWNDPROC hook on the window thread sees the sent WM_SYSCOMMAND SC_CLOSE / WM_CLOSE before the window procedure runs.
static HHOOK g_cw_hook;
static volatile LONG g_cw_sent;
static char g_cw_tok[65];
static void cw_notify(const char *what) {
    if (match_substate() != 6 || !g_cw_tok[0] || InterlockedCompareExchange(&g_cw_sent, 1, 0)) return;     // (in a match, once)
    HMODULE ws = LoadLibraryA("ws2_32.dll");
    t2r_sin a;
    t2r_net net;
    int ok = 0;
    if (ws && hm_server(&a) && t2r_net_load(&net, ws)) {
        uint8_t frame[3 + 66];
        frame[0] = 67; frame[1] = 0; frame[2] = 0xBC;
        memcpy(frame + 3, g_cw_tok, 64);
        frame[3 + 64] = 3; frame[3 + 65] = 0;
        char rep[512];
        int sent = 0;
        int got = t2r_rpc(&net, &a, frame, (int)sizeof frame, rep, (int)sizeof rep - 1, 700, 700, 900, &sent);
        ok = sent && got >= 3 && (uint8_t)rep[2] == 0xBD;
    }
    xlog("clan: the game window is closing in a match (%s) - the server was told %s (the leave counts as your own)", what, ok ? "and answered" : "NOT (no answer)");
    if (!ok) InterlockedExchange(&g_cw_sent, 0);                  // (WM_CLOSE after SC_CLOSE tries once more)
}
static LRESULT CALLBACK cw_proc(int code, WPARAM wp, LPARAM lp) {
    if (code == HC_ACTION && lp) {
        const CWPSTRUCT *c = (const CWPSTRUCT *)lp;
        if (c->message == WM_SYSCOMMAND && (c->wParam & 0xFFF0) == SC_CLOSE) cw_notify("Alt+F4 / close");
        else if (c->message == WM_CLOSE) cw_notify("WM_CLOSE");
    }
    return CallNextHookEx(NULL, code, wp, lp);
}
static BOOL CALLBACK cw_find(HWND h, LPARAM lp) {                   // the game's own visible top-level window (not owned by another)
    DWORD pid = 0, tid = GetWindowThreadProcessId(h, &pid);
    if (pid != GetCurrentProcessId() || !IsWindowVisible(h) || GetWindow(h, GW_OWNER)) return TRUE;
    *(DWORD *)lp = tid;
    return FALSE;
}
static void close_watch_tick(void) {
    static int tried;
    static uint64_t next;
    if (g_cw_hook || tried > 5) return;
    uint64_t now = GetTickCount64();
    if (now < next) return;
    next = now + 2000;
    if (!g_cw_tok[0] && !clan_token(g_cw_tok)) { g_cw_tok[0] = 0; return; }
    HWND fg = fg_wnd();
    DWORD pid = 0, tid = fg ? GetWindowThreadProcessId(fg, &pid) : 0;
    if (pid != GetCurrentProcessId()) { tid = 0; EnumWindows(cw_find, (LPARAM)&tid); }   // (in front or not: a player who alt-tabs at boot is watched too)
    if (!tid) return;                                                // (the game window's thread is the one that gets the close)
    tried++;
    g_cw_hook = SetWindowsHookExW(WH_CALLWNDPROC, cw_proc, NULL, tid);
    xlog("clan: window-close watch on the window thread %lu %s", (unsigned long)tid, g_cw_hook ? "installed" : "FAILED");
}
