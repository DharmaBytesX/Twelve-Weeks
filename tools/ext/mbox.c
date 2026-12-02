// The message box of every box of ours (tools/features/msgbox_widgets.py: the look of the game's own message box). The page holds the widgets;
// this file places what follows the text's width in the active language (the rule after the title, the buttons from the right), moves the foot for
// another content height, finds the button under the cursor and writes the texts.
// Texts: a gui2 text whose string changes draws nothing for a frame. mb_text writes through the hidden twin "<name>B" (ui_text_db) when the page has
// one, and only when the string changed, so a countdown or a score never blinks and an idle box costs no path lookups.
// One box is up at a time: mb_open() when a box comes up starts the write cache over. Included from t2r-ext.c before launchnote.c.
#define MB_X0 969.0f                   // = msgbox_widgets.py
#define MB_FW 1902.0f
#define MB_PT 45.0f
#define MB_BTN_PT 41.0f
#define MB_CY 50.0f
#define MB_TOP 122.0f
#define MB_BTN_Y 40.0f
#define MB_BTN_H 88.0f
#define MB_BTN_PAD 28.0f
#define MB_BTN_GAP 24.0f
#define MB_TITLE_GAP 48.0f
#define MB_BTN_TXY 47.0f               // the label centre in a button: BTN_H / 2 + round(BTN_PT * DY)
#define MB_LINE_H 77.0f
#define MB_NBTN 2
static float nr_twf(const char *t, float pt);
static float nr_cwf(const unsigned char *q);
static void nr_rule(const char *path, float x, float y, float w);
static void nr_frame_draw(const char *base, const float *v);
static void ui_text_db(const char *path, const char *t);
static uint64_t db_hash(const char *t);

// ---- the write cache
#define MB_NC 128
static struct { uint64_t p, v; } g_mb_c[MB_NC];
static uint64_t g_mb_f0;
static void mb_open(void) { memset(g_mb_c, 0, sizeof g_mb_c); g_mb_f0 = g_frame; }
static int mb_settle(void) { return g_frame - g_mb_f0 < 12 && !(g_frame % 5); }      // (the page's widgets may not be there yet on the first frame)
static int mb_due(const char *path, uint64_t kind, uint64_t v) {      // 1 = write it (changed, or the box just came up)
    uint64_t p = db_hash(path) ^ (kind << 1);
    for (int i = 0, k = (int)(p % MB_NC); i < MB_NC; i++, k = (k + 1) % MB_NC) {
        if (g_mb_c[k].p == p) { if (g_mb_c[k].v == v && !mb_settle()) return 0; g_mb_c[k].v = v; return 1; }
        if (!g_mb_c[k].p) { g_mb_c[k].p = p; g_mb_c[k].v = v; return 1; }
    }
    return 1;
}
static void mb_text(const char *path, const char *t) {
    if (!mb_due(path, 1, db_hash(t))) return;
    char pb[160]; snprintf(pb, sizeof pb, "%sB", path);
    if (ui_w(pb)) ui_text_db(path, t); else ui_text(path, t);
}
static void mb_vis(const char *path, int on) { if (mb_due(path, 2, (uint64_t)(on != 0) + 1)) ui_visible(path, on); }
static void mb_alpha(const char *path, float a) { if (mb_due(path, 3, (uint64_t)(a * 1000.0f) + 1)) w_alpha(ui_w(path), a); }

// ---- layout
typedef struct { uint64_t key; int foc, n; float x0[MB_NBTN], x1[MB_NBTN], top, h; } mb_t;
static float mb_top(float h) { return floorf((1080.0f - (h + MB_BTN_Y + MB_BTN_H) / 2.0f) / 2.0f + 0.5f) * 2.0f - MB_CY; }
static float mb_body_h(int lines) { return MB_TOP - MB_CY + (float)lines * MB_LINE_H + 40.0f; }
static void mb_begin(mb_t *m, float h) { memset(m, 0, sizeof *m); m->foc = -2; m->h = h; m->top = mb_top(h); mb_open(); }
// another content height: the foot goes under it, the whole box stays in the middle of the screen
static void mb_height(mb_t *m, const char *panel, const char *pre, float h) {
    char p[160];
    if (!mb_due(panel, 4, (uint64_t)h + 1)) return;
    m->h = h; m->top = mb_top(h);
    w_pivot(ui_w(panel), MB_X0, m->top);
    snprintf(p, sizeof p, "%s.%sFoot", panel, pre);
    w_pivot(ui_w(p), 0.0f, MB_CY + h);
}
// every frame the box is up: the title, the buttons (NULL = not there), the focused one (-1 none)
static void mb_draw(mb_t *m, const char *panel, const char *pre, const char *title, const char *const *btn, int n, int foc) {
    char p[160], t[200];
    uint64_t key = db_hash(title);
    if (n > MB_NBTN) n = MB_NBTN;
    for (int i = 0; i < n; i++) key = (key ^ (btn[i] ? db_hash(btn[i]) : 7)) * 1099511628211ULL;
    if (key != m->key || mb_settle()) {
        m->key = key; m->n = n; m->foc = -2;
        snprintf(p, sizeof p, "%s.%sTitle", panel, pre);
        mb_text(p, title);
        float tw = nr_twf(title, MB_PT);
        snprintf(p, sizeof p, "%s.%sRule", panel, pre);
        nr_rule(p, tw + MB_TITLE_GAP, MB_CY, MB_FW - tw - MB_TITLE_GAP);
        float x = MB_FW;
        for (int i = n - 1; i >= 0; i--) {
            snprintf(p, sizeof p, "%s.%sFoot.%sBtn%d", panel, pre, pre, i);
            m->x0[i] = m->x1[i] = -1.0f;
            mb_vis(p, btn[i] != NULL);
            if (!btn[i]) continue;
            float w = nr_twf(btn[i], MB_BTN_PT) + 2.0f * MB_BTN_PAD, fr[4] = {0.0f, 0.0f, w, MB_BTN_H};
            x -= w;
            m->x0[i] = x; m->x1[i] = x + w;
            w_pivot(ui_w(p), x, MB_BTN_Y);
            snprintf(t, sizeof t, "%s.%sBtn%dHit", p, pre, i); w_scale(ui_w(t), w / 1000.0f, 1.0f);
            snprintf(t, sizeof t, "%s.%sBtn%dFo.%sBtn%dFill", p, pre, i, pre, i); w_scale(ui_w(t), w / 1000.0f, 1.0f);
            snprintf(t, sizeof t, "%s.%sBtn%dFo.%sBtn%dFr", p, pre, i, pre, i); nr_frame_draw(t, fr);
            snprintf(t, sizeof t, "%s.%sBtn%dTx", p, pre, i); mb_text(t, btn[i]);
            w_pivot(ui_w(t), w * 0.5f, MB_BTN_TXY);
            snprintf(t, sizeof t, "%s.%sBtn%dTxB", p, pre, i);
            if (ui_w(t)) w_pivot(ui_w(t), w * 0.5f, MB_BTN_TXY);
            x -= MB_BTN_GAP;
        }
    }
    if (m->foc != foc) {
        m->foc = foc;
        for (int i = 0; i < n; i++) if (btn[i]) { snprintf(p, sizeof p, "%s.%sFoot.%sBtn%d.%sBtn%dFo", panel, pre, pre, i, pre, i); ui_visible(p, i == foc); }
    }
}
// the button under the cursor (-1 none), from the laid out places
static int mb_hover(const mb_t *m) {
    float cx, cy;
    if (!m->key || g_pad_mode || !ui_cursor_canvas(&cx, &cy)) return -1;
    float y = m->top + MB_CY + m->h + MB_BTN_Y;
    if (cy < y || cy > y + MB_BTN_H) return -1;
    for (int i = 0; i < m->n; i++) if (m->x1[i] > 0.0f && cx >= MB_X0 + m->x0[i] && cx <= MB_X0 + m->x1[i]) return i;
    return -1;
}
// is the cursor on the box at all (the caller's own area: full width, from the title to the buttons)
static int mb_over(const mb_t *m) {
    float cx, cy;
    return ui_cursor_canvas(&cx, &cy) && cx >= MB_X0 - 60.0f && cx <= MB_X0 + MB_FW + 60.0f && cy >= m->top && cy <= m->top + MB_CY + m->h + MB_BTN_Y + MB_BTN_H + 40.0f;
}
// lines of the text as it is drawn (active language, colour tags skipped) in a box w wide: a greedy wrap with the font's own widths
static int mb_lines(const char *s, float pt, float w) {
    const char *tr = loc_tr(s);
    int lines = 1, tag = 0;
    float col = 0.0f, word = 0.0f, sp = nr_cwf((const unsigned char *)" ") * pt * 1.06f;
    for (const unsigned char *q = (const unsigned char *)(tr ? tr : s);; q++) {
        if (*q == '<') tag = 1;
        if (tag) { if (!*q) break; if (*q == '>') tag = 0; continue; }
        if (*q == ' ' || *q == '\n' || !*q) {
            if (word > 0.0f) { if (col > 0.0f && col + sp + word > w) { lines++; col = word; } else col += (col > 0.0f ? sp : 0.0f) + word; word = 0.0f; }
            if (*q == '\n') { lines++; col = 0.0f; }
            if (!*q) break;
            continue;
        }
        if ((*q & 0xC0) != 0x80) word += nr_cwf(q) * pt * 1.06f;
    }
    return lines;
}
