// uidump.c - dev-only menu page dump.
// Included by t2r-ext.c after voice.c. On with t2r-ui-dump.txt next to the exe. Whenever the top page of the menu or title stack changes (and on
// F6 with the game focused), 800 ms later the gui2 trees are written to t2r-ui-dump-<n>.txt next to the exe, one widget per line, depth-first.
// Roots: the menu stack's top page ("anim-group" of MENU_STACK), the title stack's top page, then "canvas" (HUD + our own widgets).
// (run 1: the stock OPTIONS / CONTROLS / CUSTOMIZE CONTROLS rows are NOT under "canvas" - only the page roots hold them.)
// Each line: depth, indent, name, path id, vtable exe+rva, alpha (+0x3bc), screen rect (ui_rect_ss: x0 y0 x1 y1, 3840x2160 space), then what the
// engine's own getters answer (DC natives gui2-get-widget-*): class, text, image, state, flags, z, visible - strings quoted, ids as hex - and
// the first 0x40 bytes after the vtable (raw fields). Max 200 dumps per run, 8000 widgets per dump, depth 28.
#ifndef T2R_RELEASE
static void uid_val(char *o, size_t on, uint64_t v) {             // a native's answer: a readable C string pointer is quoted, else hex
    if (v == ~0ULL) { snprintf(o, on, "-"); return; }
    const char *s = (const char *)(uintptr_t)v;
    if (v > 0x10000 && v < 0x7fffffffffffULL && !IsBadReadPtr(s, 1)) {
        int n = 0, ok = 1;
        while (n < 120 && !IsBadReadPtr(s + n, 1) && s[n]) { unsigned char c = (unsigned char)s[n]; if (c < 0x20 && c != '\n' && c != '\t') { ok = 0; break; } n++; }
        if (ok && n > 0 && (n == 120 || !IsBadReadPtr(s + n, 1))) {
            char t[128]; int k = 0;
            for (int i = 0; i < n && k < 120; i++) t[k++] = s[i] == '\n' ? '|' : s[i] == '"' ? '\'' : s[i];
            t[k] = 0; snprintf(o, on, "\"%s%s\"", t, n == 120 ? "..." : ""); return;
        }
    }
    snprintf(o, on, "%llx", (unsigned long long)v);
}
static uint64_t uid_dc(uint64_t *sid, const char *nm, uint64_t id) {
    if (!*sid) *sid = fnv64(nm);
    uint64_t a[2] = {id, 0};
    return dc_call(*sid, 1, a);
}
static int uid_walk(FILE *f, uint64_t root, int maxn) {
    uint8_t *exe = (uint8_t *)GetModuleHandleW(NULL);
    static uint64_t st[8000]; static uint8_t sd[8000];
    static uint64_t s_cls, s_txt, s_img, s_sta, s_flg, s_z, s_vis;
    int sp = 0, n = 0;
    st[sp] = root; sd[sp++] = 0;
    while (sp > 0 && n < maxn) {
        uint64_t id = st[--sp]; int d = sd[sp];
        uint8_t *w = g2_find(id);
        uint64_t vt = w && !IsBadReadPtr(w, 8) ? (uint64_t)(*(uint8_t **)w - exe) : 0;
        float x0 = 0, y0 = 0, x1 = 0, y1 = 0; int rok = w ? ui_rect_ss(id, &x0, &y0, &x1, &y1) : 0;
        char raw[0x40 * 3 + 1] = {0};
        if (w && !IsBadReadPtr(w + 8, 0x40)) for (int i = 0; i < 0x40; i++) snprintf(raw + i * 3, 4, "%02x ", w[8 + i]);
        char cls[160] = "-", txt[160] = "-", img[160] = "-", sta[160] = "-", flg[40] = "-", z[40] = "-", vis[40] = "-";
        if (w) {
            uid_val(cls, sizeof cls, uid_dc(&s_cls, "gui2-get-widget-class", id));
            uid_val(txt, sizeof txt, uid_dc(&s_txt, "gui2-get-widget-text", id));
            uid_val(img, sizeof img, uid_dc(&s_img, "gui2-get-widget-image", id));
            uid_val(sta, sizeof sta, uid_dc(&s_sta, "gui2-get-widget-state", id));
            snprintf(flg, sizeof flg, "%llx", (unsigned long long)uid_dc(&s_flg, "gui2-get-widget-flags", id));
            { uint64_t zv = uid_dc(&s_z, "gui2-get-widget-z", id); union { uint32_t u; float f; } zz = {(uint32_t)zv}; snprintf(z, sizeof z, "%llx/%.2f", (unsigned long long)zv, (double)zz.f); }
            snprintf(vis, sizeof vis, "%llx", (unsigned long long)uid_dc(&s_vis, "gui2-widget-visible", id));
        }
        fprintf(f, "%2d %*s%s %016llx exe+%llx a%.2f", d, d * 2, "", w ? g2_name(w) : "-", (unsigned long long)id, (unsigned long long)vt, w ? (double)*(float *)(w + 0x3bc) : -1.0);
        if (rok) fprintf(f, " rect %.1f %.1f %.1f %.1f", (double)x0, (double)y0, (double)x1, (double)y1); else fprintf(f, " rect -");
        fprintf(f, " | class %s text %s image %s state %s flags %s z %s vis %s | %s\n", cls, txt, img, sta, flg, z, vis, raw);
        n++;
        if (d >= 28) continue;
        uint64_t kids[600]; int nk = 0;                    // children pushed in reverse so the walk prints them in order
        uint64_t c = 0;
        ((void (*)(uint64_t *, uint64_t))(exe + RVA_GUI2_CHILD))(&c, id);
        for (int guard = 0; c && guard < 600; guard++) {
            kids[nk++] = c;
            uint64_t nx = 0;
            ((void (*)(uint64_t *, uint64_t))(exe + RVA_GUI2_SIBLING))(&nx, c);
            if (!nx || nx == c) break;
            c = nx;
        }
        for (int i = nk - 1; i >= 0 && sp < 8000; i--) { st[sp] = kids[i]; sd[sp++] = (uint8_t)(d + 1); }
    }
    return n;
}
static void uid_dump(const char *why, int page_only) {
    static int ndump;
    if (ndump >= 200 || !g2_ok()) return;
    char fn[64]; snprintf(fn, sizeof fn, "t2r-ui-dump-%03d.txt", ndump);
    FILE *f = exe_side_open(fn, "w");
    if (!f) { xlog("uidump: cannot write %s", fn); return; }
    ndump++;
    typedef uint64_t (*fn_top)(uint64_t);
    typedef uint64_t (*fn_wid)(const char *, uint64_t);
    uint64_t mt = top_page(), tt = ((fn_top)VMA(0x18000E110))(TITLE_STACK);
    fprintf(f, "# %s | menu top %llx, title top %llx | columns: depth name id vtable alpha rect(x0 y0 x1 y1) | engine getters | raw[+8..+0x48]\n", why,
            (unsigned long long)mt, (unsigned long long)tt);
    int total = 0;
    struct { const char *what; uint64_t root; } R[3] = {
        {"MENU PAGE (menu stack top, anim-group)", mt ? ((fn_wid)VMA(0x18000E180))("anim-group", MENU_STACK) : 0},
        {"TITLE PAGE (title stack top, anim-group)", tt ? ((fn_wid)VMA(0x18000E180))("anim-group", TITLE_STACK) : 0},
        {"CANVAS", g2_find(fnv64("canvas")) ? fnv64("canvas") : fnv64("canvas.hudRoot")}};
    for (int r = 0; r < (page_only ? 2 : 3); r++) {
        uint64_t root = R[r].root;
        if (!root || root == ~0ULL || !g2_find(root)) { fprintf(f, "## %s: none (%llx)\n", R[r].what, (unsigned long long)root); continue; }
        fprintf(f, "## %s root %llx\n", R[r].what, (unsigned long long)root);
        total += uid_walk(f, root, 8000);
    }
    fclose(f);
    xlog("uidump: %s -> %s (%d widgets)", why, fn, total);
}
static void uid_tick(void) {
    static int on = -1; static uint64_t last_m, last_t, due, burst_at; static int fk, burst_n;
    if (on < 0) { FILE *f = exe_side_open("t2r-ui-dump.txt", "r"); on = f != NULL; if (f) fclose(f); if (on) xlog("uidump: on (t2r-ui-dump.txt): every new menu / title page and F6 -> t2r-ui-dump-NNN.txt"); }
    if (!on) return;
    typedef uint64_t (*fn_top)(uint64_t);
    uint64_t now = GetTickCount64(), m = top_page(), t = ((fn_top)VMA(0x18000E110))(TITLE_STACK);
    if (m != last_m || t != last_t) { last_m = m; last_t = t; if (m || t) due = now + 800; }
    int k = game_focused() && (GetAsyncKeyState(VK_F6) & 0x8000);
    // (F6 while a rebind prompt is open would be bound as the new key) F6 = a burst: 12 page-only dumps 400 ms apart, the first 1 s
    // after the press - press it on the row, then click the cell and hold the new key: the prompt, the fill and the result are all caught.
    if (k && !fk) { burst_n = 12; burst_at = now + 1000; xlog("uidump: F6 - burst of 12 page dumps, 400 ms apart, starting in 1 s"); }
    fk = k;
    if (burst_n > 0 && now >= burst_at) { char why[64]; snprintf(why, sizeof why, "F6 burst %d/12 (menu top %llx)", 13 - burst_n, (unsigned long long)m); uid_dump(why, 1); burst_n--; burst_at = now + 400; }
    if (due && now >= due) { due = 0; char why[96]; snprintf(why, sizeof why, "page change: menu top %llx, title top %llx", (unsigned long long)m, (unsigned long long)t); uid_dump(why, 0); }
}
#else
static void uid_tick(void) {}
#endif
