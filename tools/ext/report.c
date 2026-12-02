// REPORT PLAYER from the ESC menu ("make a box similar like the ARE YOU SURE box when you try to leave match, but make it open when you click
// a warning icon button next to voip speaker in esc menu that will allow to report a player for various reasons: Cheating, Exploiting, VOIP Abuse
// (music/slurs), etc and a box that will allow them to describe the report, remember to lock input when typing in the box").
//
// Widgets: to1/pause-menu team<t>_row<r>_rpIcon / rpIconH (the icon left of the row's speaker) and rpBox (tools/features/report_widgets.py).
// Included after voice.c (row names: rankbadge.c g_rkb_sbn / g_rkb_sbw; the typing line: chat.c ced_*; the key catcher: gearup13.c kt_*).
//
// Open: a click on a row's icon (every other player's row), or Y on a pad on the ESC menu (the first other player; < > picks another).
// The box: the player (< NAME >), 7 reasons (one is picked), WHAT HAPPENED? (optional, 200 characters), SEND REPORT / CANCEL.
// Input while the box is up:
//   - keyboard: the catcher is on the whole time (g_kt_on), so no key reaches the game or the ESC menu under the box. Not typing: arrows / WASD move,
//     Space / Enter pick, Esc / Backspace go back (close). Typing in the field (Enter / a click / A on it): every key is text; Enter or Tab ends typing,
//     Esc ends typing too. The chat (Enter to type, P = FRIENDS) stands down while the box is up (chat.c g_rp_up).
//   - pad (XInput or the game's own controller read, pad_ui): d-pad / left stick move, A pick, B back. The menu commands are disabled for the game every frame the box is up and
//     for 400 ms after (joypad-disable-commands, as the chat locks the weapon cross), so the ESC menu under it never moves or selects.
//   - mouse: the click gate keeps every click from the menu under the box (rp_gate); hover moves the focus, a click acts.
// Send: own worker thread, two short requests to the daemon (the launcher's report path, daemon.py ac_report_op / anticheat.add_report):
//   0xD6 [token] -> 0xD7 "n=..\nm|<mid>|<age>\np|<mid>|<slot>|<steamid>|<name>.." (the players of our last 3 matches), the named player of the newest
//   match that has him -> 0xD4 [token][1][reasons][slot][8 hex mid][u16 len][text] -> 0xD5 "ok=1 code=R12" / "ok=0 err=..".
//   The server books it with the player's steam id and the match id (roster), opens an anti-cheat case and asks for demos.
//   reasons: the server's bits (aimbot 1, wallhack 2, speed 4, griefing 8, other 16; daemon reportbox-1125 adds cheating 32, exploiting 64, abuse 128 -
//   an older server keeps bits & 31, so those read "other"); the text always starts with the reason's name in [ ], so nothing is lost either way.
// Log prefix "report:".

#define RP_N 7
static const char *const RP_TAG[RP_N] = {"CHEATING", "EXPLOITING", "VOICE ABUSE", "CHAT ABUSE", "OFFENSIVE NAME", "GRIEFING", "OTHER"};   // = report_widgets.REASONS
static const uint8_t RP_BITS[RP_N] = {32, 64, 128, 128, 128, 8, 16};
enum { RPF_PLAYER, RPF_R0, RPF_FIELD = RPF_R0 + RP_N, RPF_SEND, RPF_CANCEL };
enum { RPP_FORM, RPP_SENDING, RPP_SENT };
#define RP_BOX "anim-group.rpBox"
#define RP_PANEL RP_BOX ".rpPanelG"
#define RP_BODY RP_PANEL ".rpBody"

static struct {
    int open, shown, phase, focus, reason, fo_vis, hov_last, ncand, ci;
    char cand[8][48];
    char err[128], msg[256];
    uint64_t t0, block_until;
    WORD pb; uint64_t rep_at; int rep_dir;
} g_rp;
static ced_t g_rp_ed;

// ------------------------------------------------------------------ worker (one report at a time)
static volatile LONG g_rp_busy, g_rp_res;            // res: 0 none yet, 1 sent, 2 refused / failed (g_rp_wmsg says why)
static char g_rp_wname[48], g_rp_wtext[640], g_rp_wmsg[128];
static uint8_t g_rp_wbits;

static int rp_name_eq(const char *a, const char *b) {   // a = the server roster's name (cut to 31 characters there), b = the scoreboard's
    if (!a || !b || !a[0]) return 0;
    return strlen(a) >= 31 ? !_strnicmp(a, b, strlen(a)) : !_stricmp(a, b);
}
static DWORD WINAPI rp_worker(LPVOID arg) {
    (void)arg;
    static char rep[65536];
    static uint8_t fr[3 + 64 + 13 + 640];
    char tok[65], mid[9] = {0}, why[96] = "no answer";
    int slot = -1, ok = 0;
    HMODULE ws = LoadLibraryA("ws2_32.dll");
    t2r_sin a; t2r_net net;
    if (!clan_token(tok)) snprintf(why, sizeof why, "no token");
    else if (ws && hm_server(&a) && t2r_net_load(&net, ws)) {
        // 1. who was in our matches (newest first), and which slot the named player had in the newest one he was in
        fr[0] = 65; fr[1] = 0; fr[2] = 0xD6;
        memcpy(fr + 3, tok, 64);
        int got = t2r_rpc(&net, &a, fr, 67, rep, (int)sizeof rep - 1, 2500, 2500, 4000, NULL);
        int ln = got >= 3 ? (rep[0] & 0xff) + ((rep[1] & 0xff) << 8) : 0;
        if (ln >= 1 && got >= ln + 2 && (uint8_t)rep[2] == 0xD7) {
            rep[ln + 2] = 0;
            srv_mark_alive();
            int nm = 0, np = 0;
            for (char *l = rep + 3; l && *l; ) {
                char *e = strchr(l, '\n');
                if (e) *e = 0;
                if (l[0] == 'm' && l[1] == '|') nm++;
                else if (l[0] == 'p' && l[1] == '|' && slot < 0) {          // p|<mid>|<slot>|<steamid>|<name> (the newest match comes first)
                    np++;
                    char *f[5] = {0}; int k = 0;
                    for (char *p = l; k < 5 && p; k++) { f[k] = p; p = strchr(p, '|'); if (p) *p++ = 0; }
                    if (k == 5 && strlen(f[1]) == 8 && rp_name_eq(f[4], g_rp_wname)) { memcpy(mid, f[1], 8); slot = atoi(f[2]); }
                }
                l = e ? e + 1 : NULL;
            }
            xlog("report: the server lists %d match(es), %d other player(s); '%s' %s", nm, np, g_rp_wname, slot >= 0 ? "found" : "not among them");
            if (slot < 0) snprintf(why, sizeof why, "not listed");
        }
        // 2. the report
        if (slot >= 0 && slot < 256) {
            int tl = (int)strlen(g_rp_wtext);
            if (tl > 600) tl = 600;
            int pay = 64 + 1 + 1 + 1 + 8 + 2 + tl, n = pay + 1;
            fr[0] = (uint8_t)n; fr[1] = (uint8_t)(n >> 8); fr[2] = 0xD4;
            memcpy(fr + 3, tok, 64);
            fr[67] = 1; fr[68] = g_rp_wbits; fr[69] = (uint8_t)slot;
            memcpy(fr + 70, mid, 8);
            fr[78] = (uint8_t)tl; fr[79] = (uint8_t)(tl >> 8);
            memcpy(fr + 80, g_rp_wtext, (size_t)tl);
            got = t2r_rpc(&net, &a, fr, 3 + pay, rep, 512, 2500, 2500, 4000, NULL);
            ln = got >= 3 ? (rep[0] & 0xff) + ((rep[1] & 0xff) << 8) : 0;
            if (ln >= 1 && got >= ln + 2 && (uint8_t)rep[2] == 0xD5 && ln < 500) {
                rep[ln + 2] = 0;
                srv_mark_alive();
                if (strstr(rep + 3, "ok=1")) { const char *c = strstr(rep + 3, "code="); snprintf(why, sizeof why, "%s", c ? c + 5 : ""); ok = 1; }
                else { const char *e = strstr(rep + 3, "err="); snprintf(why, sizeof why, "%s", e ? e + 4 : rep + 3); }
                xlog("report: '%s' match %s slot %d reasons %u -> %s", g_rp_wname, mid, slot, g_rp_wbits, rep + 3);
            } else xlog("report: no answer to the report itself (%d bytes)", got);
        }
    }
    snprintf(g_rp_wmsg, sizeof g_rp_wmsg, "%s", why);
    InterlockedExchange(&g_rp_res, ok ? 1 : 2);
    InterlockedExchange(&g_rp_busy, 0);
    return 0;
}
static int rp_send(void) {
    if (g_rp.ci < 0 || g_rp.ci >= g_rp.ncand || g_rp.reason < 0) return 0;
    if (InterlockedCompareExchange(&g_rp_busy, 1, 0)) return 0;
    snprintf(g_rp_wname, sizeof g_rp_wname, "%s", g_rp.cand[g_rp.ci]);
    if (g_rp_ed.len) snprintf(g_rp_wtext, sizeof g_rp_wtext, "[%s] %s", RP_TAG[g_rp.reason], g_rp_ed.b);
    else snprintf(g_rp_wtext, sizeof g_rp_wtext, "[%s]", RP_TAG[g_rp.reason]);
    g_rp_wbits = RP_BITS[g_rp.reason];
    InterlockedExchange(&g_rp_res, 0);
    HANDLE h = CreateThread(NULL, 0, rp_worker, NULL, 0, NULL);
    if (!h) { InterlockedExchange(&g_rp_busy, 0); return 0; }
    CloseHandle(h);
    xlog("report: sending '%s' (%s, %d characters of text)", g_rp_wname, RP_TAG[g_rp.reason], g_rp_ed.nch);
    return 1;
}
static const char *rp_why_text(const char *w) {      // the server's reason -> the player's line
    if (!strcmp(w, "too many reports today")) return "YOU HAVE SENT TOO MANY REPORTS TODAY.";
    if (!strcmp(w, "already reported")) return "YOU ALREADY REPORTED THIS PLAYER TODAY.";
    if (!strcmp(w, "not listed") || !strcmp(w, "no such player") || !strcmp(w, "not in that match") || !strcmp(w, "match too old"))
        return "THIS PLAYER CAN NOT BE REPORTED FROM HERE. USE REPORT A PLAYER IN THE LAUNCHER.";
    return "THE SERVER DID NOT ANSWER. TRY AGAIN.";
}

// ------------------------------------------------------------------ open / close
static int rp_esc_page(void) { return match_substate() == 6 && hud_menu_up() && top_page() == ch_pause_page(); }
static int rp_row_ok(const char *nm) { return nm && nm[0] && strncmp(nm, "PLAYER ", 7) && strcmp(nm, "-") && !mfnr_is_me(nm); }
static void rp_cands(void) {
    g_rp.ncand = 0;
    for (int i = 0; i < 8; i++) if (g_rkb_sbw[i] && rp_row_ok(g_rkb_sbn[i])) snprintf(g_rp.cand[g_rp.ncand++], 48, "%s", g_rkb_sbn[i]);
}
static void rp_open(const char *nm) {
    if (g_rp.open || g_ch_ed.on || g_lq.open || !ui_w(RP_BOX)) return;
    rp_cands();
    if (!g_rp.ncand) return;
    g_rp.ci = 0;
    for (int i = 0; nm && i < g_rp.ncand; i++) if (!strcmp(g_rp.cand[i], nm)) g_rp.ci = i;
    g_rp.open = 1; g_rp.shown = 0; g_rp.phase = RPP_FORM; g_rp.focus = RPF_R0; g_rp.reason = -1; g_rp.fo_vis = -1; g_rp.hov_last = -1;
    g_rp.err[0] = g_rp.msg[0] = 0; g_rp.t0 = GetTickCount64(); g_rp.pb = 0xFFFF; g_rp.rep_at = 0;
    memset(&g_rp_ed, 0, sizeof g_rp_ed);
    kt_raw_install();
    InterlockedExchange(&g_kt_on, 1);                    // (the catcher stays on while the box is up: no key reaches the ESC menu under it)
    kt_keepalive();
    { int vk; uint32_t ch; while (kt_next(&vk, &ch)) {} }
    g_rp_up = 1;
    ui_sfx("sfx-select");
    xlog("report: box opened for '%s' (%d player(s) to pick from)", g_rp.cand[g_rp.ci], g_rp.ncand);
}
static void rp_close(const char *why) {
    if (!g_rp.open) return;
    g_rp.open = 0; g_rp_ed.on = 0; g_rp_up = 0;
    InterlockedExchange(&g_kt_on, 0);
    g_rp.block_until = GetTickCount64() + 400;
    if (g_rp.shown) { g_rp.shown = 0; ui_visible(RP_BOX, 0); }
    xlog("report: box closed (%s)", why);
}
static int rp_gate(void) { return g_rp.open && g_rp.shown; }   // (ui_click_gate_tick: no click reaches the ESC menu or another feature under the box; the press goes to g_rp_click)

// ------------------------------------------------------------------ the row icons (every other player's row of the ESC scoreboard)
static void rp_rows_tick(int esc) {
    static int vis[8], hov[8];
    for (int i = 0; i < 8; i++) {
        int t = i / 4, r = i % 4;
        char p[96], ph[96];
        snprintf(p, sizeof p, "anim-group.scoreboard.team%d_row%d_rpIcon", t, r);
        snprintf(ph, sizeof ph, "anim-group.scoreboard.team%d_row%d_rpIconH", t, r);
        int on = esc && !g_rp.open && g_rkb_sbw[i] && rp_row_ok(g_rkb_sbn[i]);
        if (!on) { if (vis[i]) { ui_visible(p, 0); ui_visible(ph, 0); vis[i] = hov[i] = 0; } continue; }
        int h = ui_mouse_over(p, 0) || ui_mouse_over(ph, 0);
        if (!vis[i] || h != hov[i]) { ui_visible(p, !h); ui_visible(ph, h); vis[i] = 1; hov[i] = h; }
        if (!h) w_alpha(ui_w(p), 0.45f);
        if (h && g_click_edge && game_focused()) { rp_open(g_rkb_sbn[i]); return; }
    }
}

// ------------------------------------------------------------------ focus moves
static void rp_move(int dx, int dy) {
    int f = g_rp.focus, f0 = f;
    if (dy) {
        if (f == RPF_PLAYER) f = dy > 0 ? RPF_R0 : RPF_PLAYER;
        else if (f >= RPF_R0 && f < RPF_FIELD) {
            int i = f - RPF_R0 + 2 * dy;
            f = i < 0 ? RPF_PLAYER : i >= RP_N ? RPF_FIELD : RPF_R0 + i;
        } else if (f == RPF_FIELD) f = dy > 0 ? RPF_SEND : RPF_R0 + RP_N - 1;
        else f = dy > 0 ? f : RPF_FIELD;
    }
    if (dx) {
        if (f == RPF_PLAYER && g_rp.ncand > 1) { g_rp.ci = (g_rp.ci + g_rp.ncand + dx) % g_rp.ncand; ui_sfx("sfx-cycle"); }
        else if (f >= RPF_R0 && f < RPF_FIELD) { int i = f - RPF_R0; if (dx > 0 && i % 2 == 0 && i + 1 < RP_N) f++; else if (dx < 0 && i % 2 == 1) f--; }
        else if (f == RPF_SEND && dx > 0) f = RPF_CANCEL;
        else if (f == RPF_CANCEL && dx < 0) f = RPF_SEND;
    }
    if (g_rp.phase == RPP_SENT) f = RPF_CANCEL;
    if (f != f0) { g_rp.focus = f; ui_sfx("sfx-cycle"); }
}
static void rp_type_start(void) {
    if (g_rp.phase != RPP_FORM) return;
    int len = g_rp_ed.len, nch = g_rp_ed.nch; char keep[CH_BUF]; memcpy(keep, g_rp_ed.b, sizeof keep);
    memset(&g_rp_ed, 0, sizeof g_rp_ed);
    memcpy(g_rp_ed.b, keep, sizeof keep); g_rp_ed.len = len; g_rp_ed.caret = len; g_rp_ed.nch = nch;
    g_rp_ed.on = 1; g_rp_ed.t0 = g_rp_ed.edit = GetTickCount64();      // (ced_start without its reset of the text; the catcher is already on)
    g_rp.focus = RPF_FIELD;
    ui_sfx("sfx-select");
}
static void rp_act(void) {                            // select on the focused item
    uint64_t now = GetTickCount64();
    int f = g_rp.focus;
    if (g_rp.phase == RPP_SENT || f == RPF_CANCEL) { ui_sfx("sfx-select"); rp_close(g_rp.phase == RPP_SENT ? "closed after sending" : "CANCEL"); return; }
    if (g_rp.phase == RPP_SENDING) return;
    if (f == RPF_PLAYER && g_rp.ncand > 1) { g_rp.ci = (g_rp.ci + 1) % g_rp.ncand; ui_sfx("sfx-cycle"); return; }
    if (f >= RPF_R0 && f < RPF_FIELD) { g_rp.reason = f - RPF_R0; g_rp.err[0] = 0; ui_sfx("sfx-select"); return; }
    if (f == RPF_FIELD) { rp_type_start(); return; }
    if (f == RPF_SEND) {
        if (g_rp.reason < 0) { snprintf(g_rp.err, sizeof g_rp.err, "PICK A REASON FIRST."); g_rp.focus = RPF_R0; ui_sfx("sfx-cycle"); return; }
        if (rp_send()) { g_rp.phase = RPP_SENDING; g_rp.err[0] = 0; ui_sfx("sfx-select"); }
        (void)now;
    }
}

// ------------------------------------------------------------------ drawing
static void rp_draw(uint64_t now) {
    char b[CH_BUF + 64];
    int form = g_rp.phase != RPP_SENT;
    ui_text(RP_PANEL ".rpTitle", form ? "REPORT PLAYER" : "REPORT SENT");
    ui_visible(RP_BODY, form);
    ui_visible(RP_PANEL ".rpMsg", !form);
    if (!form) ui_text(RP_PANEL ".rpMsg", g_rp.msg);
    // the player
    ui_text(RP_BODY ".rpPlName", g_rp.ci < g_rp.ncand ? g_rp.cand[g_rp.ci] : "");
    ui_visible(RP_BODY ".rpPlHl", g_rp.focus == RPF_PLAYER);
    float aa = g_rp.ncand > 1 ? (g_rp.focus == RPF_PLAYER ? 1.0f : 0.6f) : 0.15f;
    w_alpha(ui_w(RP_BODY ".rpPlPrev"), aa); w_alpha(ui_w(RP_BODY ".rpPlNext"), aa);
    // the reasons
    for (int i = 0; i < RP_N; i++) {
        char p[96];
        snprintf(p, sizeof p, RP_BODY ".rpR%d.rpR%dHl", i, i); ui_visible(p, g_rp.focus == RPF_R0 + i);
        snprintf(p, sizeof p, RP_BODY ".rpR%d.rpR%dOn", i, i); ui_visible(p, g_rp.reason == i);
        snprintf(p, sizeof p, RP_BODY ".rpR%d.rpR%dTx", i, i); w_alpha(ui_w(p), g_rp.reason == i || g_rp.focus == RPF_R0 + i ? 1.0f : 0.72f);
    }
    // the field
    if (g_rp_ed.on) ced_show(&g_rp_ed, b, sizeof b, now);
    else snprintf(b, sizeof b, "%s", g_rp_ed.b);
    ui_text(RP_BODY ".rpFld.rpFldTx", b);
    ui_visible(RP_BODY ".rpFld.rpFldPh", !g_rp_ed.on && !g_rp_ed.len);
    ui_visible(RP_BODY ".rpFld.rpFldFo", g_rp_ed.on || g_rp.focus == RPF_FIELD);
    w_alpha(ui_w(RP_BODY ".rpFld.rpFldFo"), g_rp_ed.on ? 1.0f : 0.55f);
    snprintf(b, sizeof b, "%d / %d", g_rp_ed.nch, CH_MAXC);
    ui_text(RP_BODY ".rpTxCnt", b);
    ui_text(RP_PANEL ".rpErr", g_rp.err);
    // the buttons
    ui_visible(RP_PANEL ".rpBtn0", form);
    ui_text(RP_PANEL ".rpBtn0.rpBtn0Tx", g_rp.phase == RPP_SENDING ? "SENDING..." : "SEND REPORT");
    w_alpha(ui_w(RP_PANEL ".rpBtn0"), g_rp.phase == RPP_SENDING ? 0.5f : g_rp.reason < 0 ? 0.6f : 1.0f);
    ui_text(RP_PANEL ".rpBtn1.rpBtn1Tx", form ? "CANCEL" : "CLOSE");
    if (g_rp.focus != g_rp.fo_vis) {
        g_rp.fo_vis = g_rp.focus;
        ui_visible(RP_PANEL ".rpBtn0.rpBtn0Fo", g_rp.focus == RPF_SEND);
        ui_visible(RP_PANEL ".rpBtn1.rpBtn1Fo", g_rp.focus == RPF_CANCEL);
    }
    // the prompts under the box
    ui_visible(RP_BOX ".rpHint.rpHintIc0", !g_rp_ed.on && form);
    ui_text(RP_BOX ".rpHint.rpHintTx0", g_rp_ed.on ? "ENTER  DONE TYPING" : form ? "SELECT" : "");
    ui_visible(RP_BOX ".rpHint.rpHintIc1", !g_rp_ed.on);
    ui_text(RP_BOX ".rpHint.rpHintTx1", g_rp_ed.on ? "" : form ? "CANCEL" : "CLOSE");
    float fin = (float)(now - g_rp.t0) / 200.0f;          // fades in like the leave box (0.2 s)
    w_alpha(ui_w(RP_BOX), fin > 1.0f ? 1.0f : fin < 0.0f ? 0.0f : fin);
}

// ------------------------------------------------------------------ the pad: the game's menu commands are off while the box is up (and just after it)
static void rp_pad_block(void) {
    static const char *const MC[] = {"menu-up", "menu-down", "menu-left", "menu-right", "menu-select", "menu-back", "menu-next-tab", "menu-prev-tab",
                                     "menu-start", "menu-alt-select"};
    for (int i = 0; i < (int)(sizeof MC / sizeof *MC); i++) { uint64_t c = fnv64(MC[i]); dc_call(fnv64("joypad-disable-commands"), 1, &c); }
}
static WORD rp_pad_edges(WORD *held_out) {                // raw XInput: the buttons that went down this frame; the left stick counts as the d-pad
    WORD bt = 0; BYTE lt, rt; SHORT lx, ly;
    if (!pad_ui(&bt, &lt, &rt, &lx, &ly)) bt = 0;
    if (ly > 16000) bt |= 0x0001; if (ly < -16000) bt |= 0x0002; if (lx < -16000) bt |= 0x0004; if (lx > 16000) bt |= 0x0008;
    WORD e = (WORD)(bt & ~g_rp.pb);
    uint64_t now = GetTickCount64();
    WORD dirs = (WORD)(bt & 0x000F);                      // held direction: repeats after 400 ms, every 130 ms
    if (e & 0x000F) g_rp.rep_at = now + 400;
    else if (dirs && g_rp.rep_at && now >= g_rp.rep_at) { e |= dirs; g_rp.rep_at = now + 130; }
    g_rp.pb = bt;
    if (held_out) *held_out = bt;
    return e;
}

// ------------------------------------------------------------------ every frame
static void rp_tick(void) {
    static int off = -1;
    if (off < 0) { FILE *f = exe_side_open("t2r-no-report.txt", "r"); off = f != NULL; if (f) fclose(f); xlog("report: REPORT PLAYER on the ESC menu %s", off ? "off (t2r-no-report.txt)" : "on"); }
    uint64_t now = GetTickCount64();
    int esc = !off && rp_esc_page() && ui_w(RP_BOX) != 0;
    if (now < g_rp.block_until) rp_pad_block();
    rp_rows_tick(esc && !g_ch_ed.on && !g_lq.open);
    if (esc && !g_rp.open && !g_ch_ed.on && !g_lq.open && game_focused()) {       // a pad's Y on the ESC menu
        static WORD py; WORD bt = 0; BYTE lt, rt; SHORT lx, ly;
        if (!pad_ui(&bt, &lt, &rt, &lx, &ly)) bt = 0;
        if ((bt & 0x8000) && !(py & 0x8000)) { rp_cands(); if (g_rp.ncand) rp_open(g_rp.cand[0]); }
        py = bt;
    }
    if (!g_rp.open) { g_rp_up = 0; if (g_rp.shown) { g_rp.shown = 0; ui_visible(RP_BOX, 0); } return; }
    if (!esc) { rp_close("the ESC menu closed"); return; }
    if (!game_focused()) { if (g_rp_ed.on) g_rp_ed.on = 0; return; }        // (alt-tab: typing ends; the box stays)
    g_rp_up = 1;
    kt_keepalive();
    rp_pad_block();
    if (!g_rp.shown) { g_rp.shown = 1; g_rp.fo_vis = -1; ui_visible(RP_BOX, 1); }
    // the worker's answer
    LONG res = g_rp_res;
    if (g_rp.phase == RPP_SENDING && res && !g_rp_busy) {
        InterlockedExchange(&g_rp_res, 0);
        if (res == 1) {
            g_rp.phase = RPP_SENT; g_rp.focus = RPF_CANCEL; g_rp_ed.on = 0;
            snprintf(g_rp.msg, sizeof g_rp.msg, "THANK YOU. EVERY REPORT IS REVIEWED.\n%s  -  %s\n%s", g_rp.cand[g_rp.ci], loc_tr(RP_TAG[g_rp.reason]), g_rp_wmsg);   // (the reason in the active language: the line itself is a name)
            ui_sfx("sfx-select");
        } else {
            g_rp.phase = RPP_FORM;
            snprintf(g_rp.err, sizeof g_rp.err, "%s", rp_why_text(g_rp_wmsg));
            ui_sfx("sfx-cycle");
        }
    }
    // keys (the catcher has them all)
    if (g_rp_ed.on) {
        int r = ced_tick(&g_rp_ed);
        if (r == CED_SEND || r == CED_TAB) { g_rp_ed.on = 0; g_rp.focus = RPF_SEND; ui_sfx("sfx-cycle"); }
        else if (r == CED_CANCEL) { g_rp_ed.on = 0; g_rp.focus = RPF_FIELD; }
    } else {
        int vk; uint32_t ch;
        while (g_rp.open && kt_next(&vk, &ch)) {
            if (g_rp.focus == RPF_FIELD && g_rp.phase == RPP_FORM && ch >= 0x20 && vk != VK_SPACE && !(GetAsyncKeyState(VK_CONTROL) & 0x8000)) {
                rp_type_start(); ced_put(&g_rp_ed, ch); break;     // a letter on the focused field starts typing there (W / A / S / D too; the rest of the queue is the editor's)
            }
            switch (vk) {
            case VK_UP: case 'W': rp_move(0, -1); break;
            case VK_DOWN: case 'S': rp_move(0, 1); break;
            case VK_LEFT: case 'A': rp_move(-1, 0); break;
            case VK_RIGHT: case 'D': rp_move(1, 0); break;
            case VK_TAB: rp_move(0, (GetAsyncKeyState(VK_SHIFT) & 0x8000) ? -1 : 1); break;
            case VK_RETURN: case VK_SPACE: rp_act(); break;
            case VK_ESCAPE: case VK_BACK: ui_sfx("sfx-select"); rp_close("Esc"); break;
            default: break;
            }
        }
        if (!g_rp.open) return;
    }
    // pad
    WORD held;
    WORD pe = rp_pad_edges(&held);
    if (pe) {
        if (g_rp_ed.on) { if (pe & 0x3000) { g_rp_ed.on = 0; g_rp.focus = (pe & 0x1000) ? RPF_SEND : RPF_FIELD; ui_sfx("sfx-cycle"); } }   // A / B end typing
        else {
            if (pe & 0x0001) rp_move(0, -1);
            if (pe & 0x0002) rp_move(0, 1);
            if (pe & 0x0004) rp_move(-1, 0);
            if (pe & 0x0008) rp_move(1, 0);
            if (pe & 0x1000) rp_act();
            else if (pe & 0x2000) { ui_sfx("sfx-select"); rp_close("B"); return; }
        }
    }
    if (!g_rp.open) return;
    // mouse: hover moves the focus, a click acts on what is under it
    int hov = -1;
    if (ui_mouse_over(RP_PANEL ".rpBtn0", 1) && g_rp.phase != RPP_SENT) hov = RPF_SEND;
    else if (ui_mouse_over(RP_PANEL ".rpBtn1", 1)) hov = RPF_CANCEL;
    else if (g_rp.phase != RPP_SENT) {
        if (ui_mouse_over(RP_BODY ".rpFld", 0)) hov = RPF_FIELD;
        else if (ui_mouse_over(RP_BODY ".rpPlName", 0) || ui_mouse_over(RP_BODY ".rpPlPrev", 0) || ui_mouse_over(RP_BODY ".rpPlNext", 0)) hov = RPF_PLAYER;
        else for (int i = 0; i < RP_N && hov < 0; i++) { char p[64]; snprintf(p, sizeof p, RP_BODY ".rpR%d", i); if (ui_mouse_over(p, 0)) hov = RPF_R0 + i; }
    }
    if (hov >= 0 && hov != g_rp.hov_last && !g_rp_ed.on) { if (g_rp.focus != hov) ui_sfx("sfx-cycle"); g_rp.focus = hov; }
    g_rp.hov_last = hov;
    int click = g_rp_click; g_rp_click = 0;              // (the click gate keeps the click from everyone else while the box is up: g_rp_click)
    if (click && hov >= 0) {
        if (g_rp_ed.on && hov != RPF_FIELD) g_rp_ed.on = 0;
        g_rp.focus = hov;
        if (hov == RPF_PLAYER) {                                  // the arrows: left half = previous, right half = next
            int prev = ui_mouse_over(RP_BODY ".rpPlPrev", 0);
            if (g_rp.ncand > 1) { g_rp.ci = (g_rp.ci + g_rp.ncand + (prev ? -1 : 1)) % g_rp.ncand; ui_sfx("sfx-cycle"); }
        } else if (hov != RPF_FIELD || !g_rp_ed.on) rp_act();
    } else if (click && g_rp_ed.on) g_rp_ed.on = 0;        // a click elsewhere ends typing
    if (!g_rp.open) return;
    rp_draw(now);
}
