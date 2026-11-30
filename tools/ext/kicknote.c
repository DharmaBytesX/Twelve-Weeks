// Kick notice (a notification that has to be closed, like the launch notice): an admin kick or the AFK
// removal was a 12 s toast next to the menu title (in the match it was cut by the match end the next frame, then it came back ~27 s later
// on the menu) - easy to miss. Now the kick text opens to1/kick-notice (tools/features/notice_widgets.py build_kick_page) on the MP menu:
// dim + box (KICKED FROM THE MATCH, the reason / the AFK seconds), one CLOSE button. It stays until closed (select / back / click; the first
// KN_LOCK_MS ignore input so a held button cannot close it unread).
//   - the text comes from the daemon in the game's language (op 0x11 right before the 0x0d back-to-menu, msg_hook; or the notice poll's
//     kind-p note when the session socket was gone, notice.c); both are parsed (English + Polish) into English lines the loc layer
//     translates (tools/loc/pl/11-notice.txt). The admin's reason is shown as typed.
//   - the admin team move ("TEAMS: ...") is not a kick: it keeps its toast and searches again by itself.
//   - while due / up the clan pages wait (feature_clan: kn_busy()); it waits for the TWELVE WEEKS title and the launch notice.
//   - older gui2-widgets.pak without the page: the toast as before.
// t2r-test-autofind.txt: closes itself after 3 s.   Logs: 'kick notice: ...'.   Included from t2r-ext.c after launchnote.c.
#define KN_LOCK_MS 800
static struct { int st, pushes; uint64_t pushed_at, set_at; char text[300], msg[400]; const char *title; } g_kn;   // st: 0 none, 1 due, 2 pushed, 3 up
static uint64_t g_kn_page;
static int kn_busy(void) { return g_kn.st >= 1 && g_kn.st <= 3; }
// daemon text (tools/daemon.py SRV_TEXT kicked / kicked_why / afk_kicked, EN + PL) -> the box's message
static void kn_parse(const char *t, char *out, size_t n) {
    char r[200] = "";
    const char *q = strstr(t, "Reason: \"");
    if (!q) q = strstr(t, "Pow\xc3\xb3" "d: \"");
    if (q) {
        q = strchr(q, '"') + 1;
        const char *e = strrchr(q, '"');
        size_t k = 0;
        for (const char *p = q; *p && p != e && k + 1 < sizeof r; p++) if (*p != '<' && *p != '>') r[k++] = *p;
        r[k] = 0;
    }
    // packet loss limit (daemon SRV_TEXT loss_kicked / loss_kicked_free): "... lost <pct>% of its packets for over <s> seconds (limit <lim>%) ..." /
    // PL "... gubiÅo <pct>% pakietÃ³w przez ponad <s> s (limit <lim>%) ...". It showed the admin text before (no Reason, no "ping").
    const char *ls = strstr(t, "of its packets") ? strstr(t, "lost ") : strstr(t, "pakiet") ? strstr(t, "gubi") : NULL;
    if (ls) {
        int v[3] = {0, 0, 0}, k = 0;
        for (const char *c = ls; *c && k < 3; c++) if (*c >= '0' && *c <= '9') { v[k++] = atoi(c); while (c[1] >= '0' && c[1] <= '9') c++; }
        int now_ok = strstr(t, "search again now") || strstr(t, "od razu");
        g_kn.title = "REMOVED FOR PACKET LOSS";
        if (k == 3) snprintf(out, n, now_ok ? "YOUR CONNECTION LOST %d PERCENT OF ITS PACKETS FOR OVER %d SECONDS (LIMIT %d PERCENT). YOU CAN SEARCH AGAIN NOW."
                                            : "YOUR CONNECTION LOST %d PERCENT OF ITS PACKETS FOR OVER %d SECONDS (LIMIT %d PERCENT), THE SECOND TIME IN A SHORT WHILE.", v[0], v[1], v[2]);
        else snprintf(out, n, "YOUR CONNECTION LOST TOO MANY PACKETS.");
        return;
    }
    // ping limit: "... your ping to the host was <ms> ms for over <s> seconds (limit <lim> ms)." / PL "... ping do hosta wynosi\xc5\x82 <ms> ms przez ponad <s> s (limit <lim> ms)."
    const char *pg = strstr(t, "ping");
    if (pg) {
        int v[3] = {0, 0, 0}, k = 0;
        for (const char *c = pg; *c && k < 3; c++) if (*c >= '0' && *c <= '9') { v[k++] = atoi(c); while (c[1] >= '0' && c[1] <= '9') c++; }
        g_kn.title = "KICKED FOR HIGH PING";
        if (k == 3) snprintf(out, n, "YOUR PING TO THE HOST WAS <font color=\"#ECE9E2\">%d MS</font> FOR OVER %d SECONDS. THE LIMIT IS %d MS.", v[0], v[1], v[2]);
        else snprintf(out, n, "YOUR PING TO THE HOST WAS TOO HIGH.");
        return;
    }
    g_kn.title = "KICKED FROM THE MATCH";
    int secs = 0;
    const char *a = strstr(t, "no input for ");
    if (a) secs = atoi(a + 13);
    else if ((a = strstr(t, "przez ")) && strstr(t, "(AFK)")) secs = atoi(a + 6);
    if (secs > 0) snprintf(out, n, "NO INPUT FOR %d SECONDS (AFK).", secs);
    else if (r[0]) snprintf(out, n, "AN ADMIN REMOVED YOU FROM THE MATCH. REASON: <font color=\"#ECE9E2\">%s</font>", r);
    else snprintf(out, n, "AN ADMIN REMOVED YOU FROM THE MATCH.");
}
// msg_hook / notice.c: a kick text came in. 1 = the box takes it (the caller shows no toast), 0 = no page in this build (toast as before).
static int kn_set(const char *t) {
    if (!t || msg_is_move(t)) return 0;
    if (!g_kn_page) g_kn_page = page_id("kick-notice");
    if (!g_kn_page) { static int nl; if (LOGCAP(nl, 2)) xlog("kick notice: no to1/kick-notice page (older gui2-widgets.pak) - toast"); return 0; }
    uint64_t now = GetTickCount64();
    if (!strcmp(g_kn.text, t) && now - g_kn.set_at < 120000ULL) return 1;      // the same kick twice (0x11 + the notice poll note)
    snprintf(g_kn.text, sizeof g_kn.text, "%s", t);
    kn_parse(t, g_kn.msg, sizeof g_kn.msg);
    g_kn.set_at = now; g_kn.pushes = 0;
    if (g_kn.st != 3) g_kn.st = 1;
    xlog("kick notice: \"%.120s\" -> due (substate %d)", t, (int)match_substate());
    return 1;
}
// A notice to start through the launcher: the same box for a plain notice (title + English text the loc layer translates).
// One box at a time: a kick box already due / up keeps its place (1 = the box has it or will show it, 0 = no page in this build).
static int kn_note(const char *title, const char *msg) {
    if (!g_kn_page) g_kn_page = page_id("kick-notice");
    if (!g_kn_page) return 0;
    if (kn_busy()) return 1;
    snprintf(g_kn.text, sizeof g_kn.text, "%s", title);
    snprintf(g_kn.msg, sizeof g_kn.msg, "%s", msg);
    g_kn.title = title;
    g_kn.set_at = GetTickCount64(); g_kn.pushes = 0; g_kn.st = 1;
    xlog("kick notice: note \"%s\" -> due (substate %d)", title, (int)match_substate());
    return 1;
}
// The page (notice_widgets.py kick_layout) keeps 3 text lines for knMsg (LINE 76 units each, then 64 to the button). A message that wraps to a 4th
// line ran into the CLOSE button. Lines are estimated by a greedy
// word wrap of the shown text (translated, tags removed) at KN_LINE_CH characters;
// a 37-character line fits and a 41 one does not, so 36 errs toward one line too many (a little more room, never an overlap). 4 lines: the text moves up 20 and the button down 36
// (gaps 36 / 44 / 44 to the rule, the button and the box edge). 5+: also scaled down to 4 lines' height, centred again.
#define KN_LINE_CH 36
#define KN_MSG_X 112.0f      // kick_layout: PAD, msg y, button x / y, inner width
#define KN_MSG_Y 280.0f
#define KN_BTN_X 500.0f
#define KN_BTN_Y 572.0f
#define KN_INNER 1416.0f
static int kn_lines(const char *s) {
    char t[512]; size_t k = 0;
    for (const char *p = s; *p && k + 1 < sizeof t; p++) {
        if (*p == '<') { while (*p && *p != '>') p++; if (!*p) break; continue; }
        t[k++] = *p;
    }
    t[k] = 0;
    int lines = 1, col = 0;
    for (char *w = strtok(t, " "); w; w = strtok(NULL, " ")) {
        int n = 0;
        for (const unsigned char *c = (const unsigned char *)w; *c; c++) if ((*c & 0xC0) != 0x80) n++;
        if (col && col + 1 + n > KN_LINE_CH) { lines++; col = n; }
        else col += (col ? 1 : 0) + n;
    }
    return lines;
}
static void kn_fit(void) {
    const char *tr = loc_tr(g_kn.msg);
    int n = kn_lines(tr ? tr : g_kn.msg);
    float s = n > 4 ? 4.0f / (float)n : 1.0f;
    float dy = n >= 4 ? -20.0f : 0.0f;
    uint64_t m = ui_w("anim-group.knBox.knMsg"), b = ui_w("anim-group.knBox.knBtn");
    w_scale(m, s, s);
    w_pivot(m, KN_MSG_X + KN_INNER * (1.0f - s) * 0.5f, KN_MSG_Y + dy);
    w_pivot(b, KN_BTN_X, KN_BTN_Y + (n >= 4 ? 36.0f : 0.0f));
    static int nl; if (LOGCAP(nl, 6)) xlog("kick notice: text ~%d line(s) - text %+.0f, button %+.0f, scale %.2f", n, dy, n >= 4 ? 36.0f : 0.0f, s);
}
static void kn_page(int entered) {
    static uint64_t t0, out_at; static int h_sel, h_back, gone, hov_last, refill;
    static float a_grp, a_dim, a_btn;
    uint64_t now = GetTickCount64();
    if (entered) {
        g_kn.st = 3; t0 = now; out_at = 0; gone = 0; hov_last = -1; refill = 10;
        h_sel = h_back = 1;                         // whatever is held when the page opens
        a_grp = a_dim = a_btn = -1.0f;
        xlog("kick notice: page up - \"%.120s\"", g_kn.msg);
    }
    if (entered || (refill && !--refill)) {
        ui_text("anim-group.knBox.knTitle", g_kn.title ? g_kn.title : "KICKED FROM THE MATCH");
        ui_text("anim-group.knBox.knMsg", g_kn.msg);
        ui_text("anim-group.knBox.knBtn.knBtnTx", "CLOSE");
        ui_text("anim-group.knHint.knHintTx", "CLOSE");
        kn_fit();
    }
    if (gone) { w_alpha(ui_w("anim-group"), 0.0f); w_alpha(ui_w("knDimG"), 0.0f); return; }
    int sel = menu_edge(0x6695c5b7921bb5ddULL /* menu-select */, &h_sel);
    int back = menu_edge(fnv64("menu-back"), &h_back);
    if (out_at) {                                   // leaving: box + dim fade out in 0.25 s, then the page pops
        float f = 1.0f - (float)(now - out_at) / 250.0f;
        if (f < 0.0f) f = 0.0f;
        w_alpha(ui_w("anim-group"), f); w_alpha(ui_w("knDimG"), f);
        if (now - out_at >= 250) { gone = 1; g_kn.st = 0; pop_page(); xlog("kick notice: closed"); }
        return;
    }
    int locked = now - t0 < KN_LOCK_MS;
    int hov = ui_mouse_over("anim-group.knBox.knBtn", 1);
    if (hov && hov != hov_last && !locked) ui_sfx("sfx-cycle");
    hov_last = hov;
    int act = !locked && ((g_click_edge && hov) || (sel && !ui_select_is_mouse()) || back);
    if (g_test_autofind && now - t0 > 3000) { act = 1; xlog("test autofind: kick notice closed"); }
    if (act) { out_at = now; ui_sfx("sfx-select"); }
    float fin = (float)(now - t0) / 250.0f; if (fin > 1.0f) fin = 1.0f;
    ln_put("anim-group", &a_grp, fin);
    ln_put("knDimG", &a_dim, fin);
    ln_put("anim-group.knBox.knBtn", &a_btn, locked ? 0.5f : 1.0f);
}
static int kn_click_hit(void) { return ui_mouse_over("anim-group.knBox.knBtn", 1); }
// once a frame (main tick, after ln_tick): push the box when the MP menu is on top, the title has gone and the launch notice is done
static void kn_tick(void) {
    uint64_t top = top_page(), now = GetTickCount64();
    static uint64_t PMAIN, last_top;
    if (!PMAIN) PMAIN = page_id("main-menu");
    int entered = top != last_top;
    last_top = top;
    if (g_kn_page && top == g_kn_page) {
        if (g_kn.st == 0) { w_alpha(ui_w("anim-group"), 0.0f); w_alpha(ui_w("knDimG"), 0.0f); return; }    // popped, still drawn 1-2 frames
        kn_page(entered || g_kn.st != 3);
        return;
    }
    if (g_kn.st == 3) { g_kn.st = 0; xlog("kick notice: page gone (closed another way)"); return; }
    if (!g_kn.st || top != PMAIN || g_lds_hold || ln_busy()) return;
    if (g_kn.st == 2) {
        if (now - g_kn.pushed_at <= 1500) return;
        if (g_kn.pushes >= 3) { g_kn.st = 0; xlog("kick notice: to1/kick-notice never came up - dropped"); return; }
    }
    push_page("to1/kick-notice");
    g_kn.st = 2; g_kn.pushes++; g_kn.pushed_at = now;
    xlog("kick notice: to1/kick-notice pushed (try %d)", g_kn.pushes);
}
