// keybind.c - PUSH TO TALK / MARK rebind on OPTIONS > MULTIPLAYER. Included by t2r-ext.c after voice.c (needs padinject.c, nrui.c, chat.c,
// gearup13.c's raw input gate).
//
// The flow copies the game's own PC rebind page (CONTROLS > KEYBOARD custom scheme: pc/menu/page-button-remap-pc, engine class
// Menu2::ButtonSchemeEditPage; rows pc/menu/list-items/item-button-remap-default-pc; cell -column-prim-kbm-pc / -column-item-pc /
// -text-pc; timeline measured from a screen recording of it):
//  1. select the row (SPACE / ENTER / pad A on the focused row, or a click on it): the cell widens 288 -> 358, black tile + focused
//     outline, "HOLD NEW INPUT" (cipher BUTTON_REMAP_HOLD_NEW_INPUT).
//  2. press a key or mouse button: the text gives way to the progress view - old glyph slides left 90, new glyph right 90 (0.25 s), the
//     arrow stays; the grey bar fills from the left (356 units at ~240 / s = KB_HOLD_S).
//  3. let go before the bar is full: the bar drains (KB_DRAIN_S) and the cell asks again.
//  4. full = bound: the cell shows the new glyph (pc/html/pc/<key>.svg, the names the game's own prompts use; KB_GLYPH); the row's
//     normal / focused look comes back.
//  On a focused row (not taking a key): V = unbind (back to the default: V for PUSH TO TALK, the game's Flashlight key for MARK), the
//  native page's "V UNBIND". Esc while taking a key = cancel (the native cancel is not in the clip; Esc never leaves the page here).
//  A left click while taking a key = cancel too (the left button is never bound: it is the menus' select and the game's fire).
// While a key is taken the game gets no keyboard / mouse button input at all (gearup13.c kt_raw_eat: g_kb_gate_until), so the held key
// never moves the menu focus, selects a row or leaves the page; the gate stays up after the bind until every key and button is up.
//
// Widgets (tools/features/names_widgets.py): rows buttonPttKey / buttonMarkKey (t2r-button-remap.widget, 150 high, action
// "send-event t2r-rebind-ptt" / "-mark" that no script answers), cells anim-group.kcPtt / kcMark (358 x 108, key_cell) placed here every
// frame at the row's right end (the options anim-group spans the 3840 x 2160 root: pivotAs = canvas units; A/B). A cell whose row
// is scrolled out of the list is hidden.
// Settings: t2r-settings.txt fields 19 / 20 (g_ptt_vk, g_mark_vk; 0 = the default). feature_settings_persist saves them.
// MARK in a match: the MARK key's down edge injects the engine command flashlight-toggle (padinj_press), the same command the game's own
// Flashlight key sends: winmm's mark read (FUN_18001c370, re/decomp_markfn.c) and our flashlight toggle (fls_toggle_edge) both see it.
// The game's Flashlight key keeps working; an unset MARK cell shows "FLASHLIGHT KEY".

static void kb_key_name(int vk, char *b, int n) {
    static const struct { int vk; const char *nm; } T[] = {
        {VK_MBUTTON, "MOUSE 3"}, {VK_XBUTTON1, "MOUSE 4"}, {VK_XBUTTON2, "MOUSE 5"}, {VK_RBUTTON, "MOUSE 2"}, {VK_CAPITAL, "CAPS LOCK"},
        {VK_SPACE, "SPACE"}, {VK_RETURN, "ENTER"}, {VK_TAB, "TAB"}, {VK_SHIFT, "SHIFT"}, {VK_LSHIFT, "LEFT SHIFT"}, {VK_RSHIFT, "RIGHT SHIFT"},
        {VK_CONTROL, "CTRL"}, {VK_LCONTROL, "LEFT CTRL"}, {VK_RCONTROL, "RIGHT CTRL"}, {VK_MENU, "ALT"}, {VK_LMENU, "LEFT ALT"}, {VK_RMENU, "RIGHT ALT"},
        {VK_UP, "UP"}, {VK_DOWN, "DOWN"}, {VK_LEFT, "LEFT"}, {VK_RIGHT, "RIGHT"}, {VK_INSERT, "INSERT"}, {VK_HOME, "HOME"}, {VK_END, "END"},
        {VK_PRIOR, "PAGE UP"}, {VK_NEXT, "PAGE DOWN"}, {VK_NUMPAD0, "NUM 0"}, {VK_OEM_3, "`"}, {VK_OEM_MINUS, "-"}, {VK_OEM_PLUS, "="},
        {VK_OEM_4, "["}, {VK_OEM_6, "]"}, {VK_OEM_5, "\\"}, {VK_OEM_1, ";"}, {VK_OEM_7, "'"}, {VK_OEM_COMMA, ","}, {VK_OEM_PERIOD, "."}, {VK_OEM_2, "/"},
    };
    for (size_t i = 0; i < sizeof T / sizeof *T; i++) if (T[i].vk == vk) { snprintf(b, n, "%s", T[i].nm); return; }
    if ((vk >= '0' && vk <= '9') || (vk >= 'A' && vk <= 'Z')) { snprintf(b, n, "%c", vk); return; }
    if (vk >= VK_F1 && vk <= VK_F24) { snprintf(b, n, "F%d", vk - VK_F1 + 1); return; }
    if (vk > VK_NUMPAD0 && vk <= VK_NUMPAD9) { snprintf(b, n, "NUM %d", vk - VK_NUMPAD0); return; }
    char t[48] = "";
    UINT sc = MapVirtualKeyA((UINT)vk, 0 /* MAPVK_VK_TO_VSC */);
    if (sc && GetKeyNameTextA((LONG)(sc << 16), t, sizeof t) > 0) {
        for (char *p = t; *p; p++) if (*p >= 'a' && *p <= 'z') *p = (char)(*p - 32);
        snprintf(b, n, "%s", t);
        return;
    }
    snprintf(b, n, "KEY 0x%02X", vk);
}
// The game's own key glyph of a VK: the input prompt name table in tlou-ii.exe (near exe+0x2e7ab18: "return space single-quote comma minus
// period forward-slash zero..nine semicolon equals open-bracket backslash close-bracket tilde a..z numpad0..9 tab lshift rshift shift lctrl
// rctrl ctrl lalt ralt alt enter newline esc f1..f12 pause del backspace pageup pagedown home capslock numpad-add -subtract -multiply
// -divide -decimal insert ... mouse-1-click..mouse-5-click"), drawn as "%s%s.svg" with the prefix "pc/html/pc/". No entry for the arrow
// keys, END, F13+ and the rest: those cells show the key name (kb_key_name) instead. 0 = no glyph.
static int kb_glyph(int vk, char *b, int n) {
    static const struct { int vk; const char *nm; } G[] = {
        {VK_SPACE, "space"}, {VK_RETURN, "enter"}, {VK_OEM_7, "single-quote"}, {VK_OEM_COMMA, "comma"}, {VK_OEM_MINUS, "minus"},
        {VK_OEM_PERIOD, "period"}, {VK_OEM_2, "forward-slash"}, {VK_OEM_1, "semicolon"}, {VK_OEM_PLUS, "equals"}, {VK_OEM_4, "open-bracket"},
        {VK_OEM_5, "backslash"}, {VK_OEM_6, "close-bracket"}, {VK_OEM_3, "tilde"}, {VK_TAB, "tab"}, {VK_LSHIFT, "lshift"}, {VK_RSHIFT, "rshift"},
        {VK_SHIFT, "shift"}, {VK_LCONTROL, "lctrl"}, {VK_RCONTROL, "rctrl"}, {VK_CONTROL, "ctrl"}, {VK_LMENU, "lalt"}, {VK_RMENU, "ralt"},
        {VK_MENU, "alt"}, {VK_ESCAPE, "esc"}, {VK_PAUSE, "pause"}, {VK_DELETE, "del"}, {VK_BACK, "backspace"}, {VK_PRIOR, "pageup"},
        {VK_NEXT, "pagedown"}, {VK_HOME, "home"}, {VK_CAPITAL, "capslock"}, {VK_ADD, "numpad-add"}, {VK_SUBTRACT, "numpad-subtract"},
        {VK_MULTIPLY, "numpad-multiply"}, {VK_DIVIDE, "numpad-divide"}, {VK_DECIMAL, "numpad-decimal"}, {VK_INSERT, "insert"},
        {VK_LBUTTON, "mouse-1-click"}, {VK_RBUTTON, "mouse-2-click"}, {VK_MBUTTON, "mouse-3-click"}, {VK_XBUTTON1, "mouse-4-click"},
        {VK_XBUTTON2, "mouse-5-click"},
    };
    static const char *const D[10] = {"zero", "one", "two", "three", "four", "five", "six", "seven", "eight", "nine"};
    const char *nm = NULL;
    char one[2] = {0, 0};
    for (size_t i = 0; i < sizeof G / sizeof *G && !nm; i++) if (G[i].vk == vk) nm = G[i].nm;
    if (!nm && vk >= 'A' && vk <= 'Z') { one[0] = (char)(vk - 'A' + 'a'); nm = one; }
    if (!nm && vk >= '0' && vk <= '9') nm = D[vk - '0'];
    char np[12];
    if (!nm && vk >= VK_NUMPAD0 && vk <= VK_NUMPAD9) { snprintf(np, sizeof np, "numpad%d", vk - VK_NUMPAD0); nm = np; }
    char fk[8];
    if (!nm && vk >= VK_F1 && vk <= VK_F12) { snprintf(fk, sizeof fk, "f%d", vk - VK_F1 + 1); nm = fk; }
    if (!nm) return 0;
    snprintf(b, n, "pc/html/pc/%s.svg", nm);
    return 1;
}
static int kb_ptt_vk(void) { return g_ptt_vk ? g_ptt_vk : VC_KEYS[g_voice_key >= 0 && g_voice_key < 6 ? g_voice_key : 0]; }
static int kb_cur_vk(int which) { return which == 0 ? kb_ptt_vk() : g_mark_vk; }      // (0 = MARK unset: the game's Flashlight key)
static void kb_cell_text(int which, char *b, int n) {
    if (which == 0) { kb_key_name(kb_ptt_vk(), b, n); return; }
    if (g_mark_vk) kb_key_name(g_mark_vk, b, n); else snprintf(b, n, "FLASHLIGHT KEY");
}
#define KB_CELL_WIDE 358.0f          // (names_widgets.py CELL_WIDE: the cell group; the 288 cell is centred in it)
#define KB_CELL_H 108.0f
#define KB_HOLD_S 1.45f              // the native bar: 356 units at ~240 / s (SPEC.md, clip frames 21-01-46)
#define KB_DRAIN_S 0.8f              // full bar back to empty after an early release (SPEC.md)
#define KB_SLIDE_S 0.25f             // old / new glyphs slide apart (text-pc keyframes 0.25 -> 0.5)
#define KB_SLIDE 90.0f
static struct {
    int on, which, vk, post;         // on: taking a key for row `which`; vk: the key held now (0 = none yet); post: gate held after the end
    float fill;                      // 0..1
    uint64_t key_at, last_ms, post_until;
    uint8_t held[256];               // down when the take began (or a key already used): ignored until released
} g_kb;
static void kb_save(int which, int vk) {
    if (which == 0) g_ptt_vk = vk; else g_mark_vk = vk;
    char b[48];
    kb_cell_text(which, b, sizeof b);
    xlog("keybind: %s set to %s (vk 0x%02x)%s", which ? "MARK" : "PUSH TO TALK", b, vk, vk ? "" : " - the default");
    ui_sfx("sfx-select");
}
// the path of a cell part: the progress view's parts (Bar, Old / OldT, Arw, New / NewT) are children of <nm>Pg (key_cell)
static void kb_path(char *p, size_t n, const char *nm, const char *part) {
    static const char *const PG[] = {"Bar", "Old", "OldT", "Arw", "New", "NewT"};
    for (size_t i = 0; i < sizeof PG / sizeof *PG; i++)
        if (!strcmp(part, PG[i])) { snprintf(p, n, "anim-group.%s.%sPg.%s%s", nm, nm, nm, part); return; }
    snprintf(p, n, "anim-group.%s.%s%s", nm, nm, part);
}
static void kb_part(const char *nm, const char *part, int on) {
    char p[112];
    kb_path(p, sizeof p, nm, part);
    ui_visible(p, on);
}
static uint64_t kb_partw(const char *nm, const char *part) {
    char p[112];
    kb_path(p, sizeof p, nm, part);
    return ui_w(p);
}
static void kb_part_s(const char *nm, const char *part, const char *val, int img) {
    char p[112];
    kb_path(p, sizeof p, nm, part);
    if (img) ui_image(p, val); else ui_text(p, val);
}
// a glyph slot (Ic in the cell; Old / New in the progress view): the key's svg, or (no glyph in the game) the key name in the text part
static void kb_show_key(const char *nm, const char *img_part, const char *txt_part, int vk, int which_unset) {
    char g[64], t[48];
    if (vk && kb_glyph(vk, g, sizeof g)) {
        kb_part_s(nm, img_part, g, 1); kb_part(nm, img_part, 1); kb_part(nm, txt_part, 0);
        return;
    }
    if (vk) kb_key_name(vk, t, sizeof t); else kb_cell_text(which_unset, t, sizeof t);
    kb_part_s(nm, txt_part, t, 0); kb_part(nm, txt_part, 1); kb_part(nm, img_part, 0);
}
static void kb_hide_key(const char *nm, const char *img_part, const char *txt_part) { kb_part(nm, img_part, 0); kb_part(nm, txt_part, 0); }
static int kb_row_focused(const char *row) {
    typedef char (*fn_focus)(uint64_t);
    char p[96];
    snprintf(p, sizeof p, "anim-group.list.contents.%s", row);
    uint64_t w = ui_w(p);
    return w && ((fn_focus)VMA(0x180068BF0))(w) != 0;
}
// one cell: next to its row, shown only while the row is inside the list's rect. Returns 1 while shown (*rx0.. = the row's canvas rect).
static int kb_cell(const char *nm, const char *row, int which, float lx0, float ly0, float lx1, float ly1, int have_list, int foc,
                   float *rx0, float *ry0, float *rx1, float *ry1) {
    char p[96];
    snprintf(p, sizeof p, "anim-group.%s", nm);
    uint64_t g = ui_w(p);
    if (!g) return 0;
    float x0, y0, x1, y1;
    snprintf(p, sizeof p, "anim-group.list.contents.%s", row);
    uint64_t rw = ui_w(p);
    int in = rw && ui_rect_ss(rw, &x0, &y0, &x1, &y1);
    if (in && have_list && (y0 < ly0 - 2.0f || y1 > ly1 + 2.0f || x1 > lx1 + 200.0f)) in = 0;
    if (!in) { w_visible(g, 0); return 0; }
    *rx0 = x0; *ry0 = y0; *rx1 = x1; *ry1 = y1;
    float cx = x1 - 40.0f - KB_CELL_WIDE, cy = (y0 + y1) / 2.0f - KB_CELL_H / 2.0f;
    w_pivot(g, cx, cy);
    w_visible(g, 1);
    int taking = g_kb.on && g_kb.which == which, prog = taking && g_kb.vk;
    kb_part(nm, "Bg", !taking); kb_part(nm, "ON", !taking && !foc); kb_part(nm, "OF", !taking && foc);
    kb_part(nm, "BgW", taking); kb_part(nm, "OW", taking); kb_part(nm, "Ask", taking && !prog); kb_part(nm, "Pg", prog);
    if (!taking) {
        kb_show_key(nm, foc ? "Ic" : "IcN", foc ? "Tx" : "TxN", kb_cur_vk(which), which);    // (primaryKeyboardIcon's tint: normal / focused)
        kb_hide_key(nm, foc ? "IcN" : "Ic", foc ? "TxN" : "Tx");
        kb_part(nm, "OldT", 0); kb_part(nm, "NewT", 0);
    } else {
        kb_hide_key(nm, "Ic", "Tx"); kb_hide_key(nm, "IcN", "TxN");
        if (prog) {
            static float last_fill[2] = {-1.0f, -1.0f};
            if (g_kb.fill != last_fill[which]) { last_fill[which] = g_kb.fill; w_scale(kb_partw(nm, "Bar"), g_kb.fill > 0.001f ? g_kb.fill : 0.001f, 1.0f); }
            float t = (float)(GetTickCount64() - g_kb.key_at) / (KB_SLIDE_S * 1000.0f);
            if (t > 1.0f) t = 1.0f;
            float mx = KB_CELL_WIDE / 2.0f, my = KB_CELL_H / 2.0f;
            w_pivot(kb_partw(nm, "Old"), mx - KB_SLIDE * t, my); w_pivot(kb_partw(nm, "OldT"), mx - KB_SLIDE * t, my);
            w_pivot(kb_partw(nm, "New"), mx + KB_SLIDE * t, my); w_pivot(kb_partw(nm, "NewT"), mx + KB_SLIDE * t, my);
            kb_show_key(nm, "Old", "OldT", kb_cur_vk(which), which);
            kb_show_key(nm, "New", "NewT", g_kb.vk, which);
        } else { kb_part(nm, "OldT", 0); kb_part(nm, "NewT", 0); }
    }
    static int logged[2];
    if (!logged[which]) { logged[which] = 1; xlog("keybind: %s cell at canvas %.0f,%.0f (row %.0f,%.0f - %.0f,%.0f)", nm, cx, cy, x0, y0, x1, y1); }
    return 1;
}
// (A/B: the native "[ESC] BACK" legend drew over the right-hand boxed prompt of our pages pushed over OPTIONS: CHANGE NAME and the
// key-capture pages). That legend is not part of the options page: it is menu-root.widget's root.legend Reference
// (button-legend-horiz-right-aligned), one shared legend the engine fills for whatever page is on top. Its full path is not known, so it is
// found once by name in the widget tree (a widget "legend" with no to1/ page above it) and held at alpha 0 while one of our pages is on top.
static uint8_t *kb_legend_find(void) {
    if (!g2_ok()) return NULL;
    uint8_t *exe = (uint8_t *)GetModuleHandleW(NULL);
    static uint64_t q[4000]; static uint8_t dp[4000], to1[4000];
    int qh = 0, qt = 0, seen = 0;
    q[qt] = g2_find(fnv64("canvas")) ? fnv64("canvas") : fnv64("canvas.hudRoot"); dp[qt] = 0; to1[qt++] = 0;
    while (qh < qt) {
        uint64_t par = q[qh]; int d = dp[qh], in = to1[qh]; qh++;
        if (d >= 7) continue;
        uint64_t c = 0;
        ((void (*)(uint64_t *, uint64_t))(exe + RVA_GUI2_CHILD))(&c, par);
        for (int guard = 0; c && guard < 400 && qt < 4000; guard++) {
            seen++;
            uint8_t *w = g2_find(c);
            if (w) {
                const char *nm = g2_name(w);
                int t = in || !strncmp(nm, "to1/", 4);
                if (!t && !strcmp(nm, "legend")) { xlog("keybind: menu legend found (id %016llx, depth %d, %d widgets walked)", (unsigned long long)c, d + 1, seen); return w; }
                q[qt] = c; dp[qt] = (uint8_t)(d + 1); to1[qt++] = (uint8_t)t;
            }
            uint64_t nx = 0;
            ((void (*)(uint64_t *, uint64_t))(exe + RVA_GUI2_SIBLING))(&nx, c);
            if (!nx || nx == c) break;
            c = nx;
        }
    }
    xlog("keybind: menu legend NOT found (%d widgets walked)", seen);
    return NULL;
}
static void kb_legend_tick(int ours) {
    static uint8_t *leg; static int hid, tries; static uint64_t next_try;
    typedef void (*fn_alpha)(uint8_t *, float);
    fn_alpha set = (fn_alpha)((uint8_t *)GetModuleHandleW(NULL) + RVA_WIDGET_ALPHA);
    if (leg && IsBadWritePtr(leg, 0x3c0)) leg = NULL;
    if (!ours) { if (hid && leg) set(leg, 1.0f); hid = 0; leg = NULL; tries = 0; return; }      // (found again on every entry: a rebuilt menu root moves it)
    uint64_t now = GetTickCount64();
    if (!leg && tries < 4 && now >= next_try) { tries++; next_try = now + 3000; leg = kb_legend_find(); }
    if (leg) { set(leg, 0.0f); hid = 1; }
}
// The key reads while a key is taken go to the real GetAsyncKeyState, not t2r_gaks: the raw-input gate below (gearup13.c kt_raw_eat, g_kb_gate_until)
// marks every key it eats in g_kt_rdown, and t2r_gaks answers "up" for a marked key until its key-up, so the held key was never seen and the
// bar never filled (202 smoke HOLD NEW INPUT stayed up with B held). "(GetAsyncKeyState)(vk)" skips the t2r_gaks macro.
#define KB_KEY(vk) ((GetAsyncKeyState)(vk))
static int kb_any_down(void) {                     // any key or mouse button down (VK 0x01..0xFE)
    for (int vk = 1; vk < 255; vk++) if (KB_KEY(vk) & 0x8000) return 1;
    return 0;
}
static void kb_end(const char *why, uint64_t now) {
    xlog("keybind: %s rebind %s", g_kb.which ? "MARK" : "PUSH TO TALK", why);
    g_kb.on = 0; g_kb.vk = 0; g_kb.fill = 0.0f;
    g_kb.post = 1; g_kb.post_until = now + 3000;    // (the gate stays until every key / button is up: no key repeat reaches the menu)
}
static void kb_take_tick(uint64_t now) {           // one frame of "taking a key" (g_kb.on)
    float dt = (float)(now - g_kb.last_ms) / 1000.0f;
    if (dt < 0.0f || dt > 0.25f) dt = 0.0f;
    g_kb.last_ms = now;
    g_kb_gate_until = now + 250;
    int esc = (KB_KEY(VK_ESCAPE) & 0x8000) != 0, lmb = (KB_KEY(VK_LBUTTON) & 0x8000) != 0;
    if (esc && !g_kb.held[VK_ESCAPE]) { ui_sfx("sfx-menu-back"); kb_end("cancelled (Esc)", now); return; }
    if (lmb && !g_kb.held[VK_LBUTTON]) { ui_sfx("sfx-menu-back"); kb_end("cancelled (left click)", now); return; }
    if (!lmb) g_kb.held[VK_LBUTTON] = 0;            // (the click that selected the row: a later click cancels)
    if (g_kb.vk && (KB_KEY(g_kb.vk) & 0x8000)) {                 // holding: fill
        g_kb.fill += dt / KB_HOLD_S;
        if (g_kb.fill >= 1.0f) {
            int vk = g_kb.vk;
            kb_save(g_kb.which, vk);
            kb_end("done", now);
            return;
        }
        return;
    }
    for (int vk = 2; vk < 255; vk++) {                                        // a new key / button (not the left button: vk 1)
        int d = (KB_KEY(vk) & 0x8000) != 0;
        if (!d) { g_kb.held[vk] = 0; continue; }
        if (g_kb.held[vk] || vk == VK_ESCAPE) continue;
        if (vk == VK_SHIFT || vk == VK_CONTROL || vk == VK_MENU) continue;   // (the L / R codes come too)
        if (vk == VK_LWIN || vk == VK_RWIN || vk == VK_APPS || vk == VK_SNAPSHOT || vk == VK_NUMLOCK || vk == VK_SCROLL) continue;
        if (!g_kb.vk) g_kb.key_at = now;                                      // (a key after an early release goes on from the bar's level)
        g_kb.vk = vk;
        { static int n; if (LOGCAP(n, 12)) xlog("keybind: holding vk 0x%02x for %s (bar %.2f)", vk, g_kb.which ? "MARK" : "PUSH TO TALK", g_kb.fill); }
        return;
    }
    if (g_kb.vk) {                                                            // released early: drain, then ask again
        g_kb.fill -= dt / KB_DRAIN_S;
        if (g_kb.fill <= 0.0f) { g_kb.fill = 0.0f; g_kb.vk = 0; }
    }
}
static void feature_keybind(void) {
    static uint64_t P_OPT, P_NE;
    if (!P_OPT) { P_OPT = page_id("options-menu-multiplayer"); P_NE = page_id("name-entry"); }
    uint64_t top = top_page(), now = GetTickCount64();
    kb_legend_tick(top == P_NE);
    if (g_kb.post) {
        if (kb_any_down() && now < g_kb.post_until) g_kb_gate_until = now + 250;
        else g_kb.post = 0;
    }
    static int h_sel, v_was;
    if (top != P_OPT) {
        if (g_kb.on) kb_end("cancelled (the options page closed)", now);
        h_sel = 1;                                  // (a select held over the page change is not a row select)
        return;
    }
    if (g_kb.on && !game_focused()) kb_end("cancelled (the game lost focus)", now);
    static const char *const ROW[2] = {"buttonPttKey", "buttonMarkKey"}, *const CELL[2] = {"kcPtt", "kcMark"};
    int foc[2] = {kb_row_focused(ROW[0]), kb_row_focused(ROW[1])};
    int sel = menu_edge(0x6695c5b7921bb5ddULL /* menu-select */, &h_sel);
    if (g_kb.on) kb_take_tick(now);
    float lx0 = 0, ly0 = 0, lx1 = 0, ly1 = 0;
    uint64_t l = ui_w("anim-group.list");
    int hl = l && ui_rect_ss(l, &lx0, &ly0, &lx1, &ly1);
    float r[2][4];
    int shown[2];
    for (int k = 0; k < 2; k++) shown[k] = kb_cell(CELL[k], ROW[k], k, lx0, ly0, lx1, ly1, hl, foc[k], &r[k][0], &r[k][1], &r[k][2], &r[k][3]);
    if (g_kb.on || g_kb.post || !game_focused()) { v_was = 1; return; }
    int v = (GetAsyncKeyState('V') & 0x8000) != 0, v_edge = v && !v_was;
    v_was = v;
    for (int k = 0; k < 2; k++) {
        if (!foc[k] || !shown[k]) continue;
        if (sel) {
            if (ui_select_is_mouse()) {            // a click selects the row under the cursor only (modepick.c /)
                float mx, my;
                if (!ui_cursor_canvas(&mx, &my) || mx < r[k][0] || mx > r[k][2] || my < r[k][1] || my > r[k][3]) continue;
            }
            memset(&g_kb, 0, sizeof g_kb);
            g_kb.on = 1; g_kb.which = k; g_kb.last_ms = now;
            for (int vk = 1; vk < 256; vk++) g_kb.held[vk] = (KB_KEY(vk) & 0x8000) != 0;     // (the select key itself)
            kt_raw_install();
            g_kb_gate_until = now + 250;
            xlog("keybind: %s rebind - HOLD NEW INPUT", k ? "MARK" : "PUSH TO TALK");
            return;
        }
        if (v_edge) {                               // the native page's V UNBIND: back to the default
            if ((k == 0 && g_ptt_vk) || (k == 1 && g_mark_vk)) kb_save(k, 0);
            return;
        }
    }
}
// MARK key in a match: a press = the flashlight-toggle command for ~120 ms (focused, not typing in chat)
static void keybind_mark_tick(void) {
    static int was;
    int vk = g_mark_vk;
    int d = vk && game_focused() && !g_ch_ed.on && match_substate() == 6 && (GetAsyncKeyState(vk) & 0x8000);
    if (d && !was) {
        int ok = padinj_press("flashlight-toggle", 120);
        static int logged;
        if (logged < 6) { logged++; xlog("keybind: MARK key press -> flashlight-toggle %s", ok ? "injected" : "NOT injected (command bit not learned yet)"); }
    }
    was = d;
}
