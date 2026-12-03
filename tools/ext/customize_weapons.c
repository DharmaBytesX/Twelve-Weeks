// customize_weapons.c - the WEAPONS mode of CUSTOMIZE: the workbench view, the guns of the tab bar, the CHARACTER | WEAPONS switch.
// Widgets: tools/features/customize_widgets.py (the CUSTOMIZE page: tabGn*, sw). The page itself (grid, hover, EQUIP, prompts,
// CHALLENGES) is customize.c's: a gun is a category of it. Included by customize.c after customize_stage.c (uses CZ, CZS and the stage's
// camera and lights).
//
// The way in and back: TAB, pad View, or a click on the other name in the switch. A bench that stands near the characters (czw_near) is in the
// scene all the time, so are they: the camera glides over in CZW_GLIDE_S (czw_glide) while the page stays up and its cards become the other side's (czw_parts).
// A bench far from them: the screen goes black, the page and the stage change under the black, then it lifts (czw_vis drives the page's alpha:
// Gui2 draws over the fade), and the models wait out of sight.
// The stage: the two character models wait CZS_HIDE_Y over their places, the No Return workbench (t2r-hub-workbench) stands at its place of
// the menu scene (bench_places.json, written by hand or by the level editor's placer -> bench_places.h), the focused model of the gun lies
// on it, the menu camera looks down at it and the three photo-mode lights shine on it. F / pad X = FLIP WEAPON: it turns over to its other
// side. Z / R3 zooms. A chosen model drops onto the table with a small bounce while the camera glides nearer or farther, so every gun fills
// the picture. The objects are made once per visit of CUSTOMIZE, moved out of sight when not shown, removed when the stage goes off
// (spawn-object / set-object-locator / kill-entity in the menu world: the same calls as the send-off birds, sendoff.c).
// The guns are real weapon objects made as the story workbench makes them (ss-workbench: spawn-weapon-process, then kill-entity): a weapon
// object hides the parts its default joint list names (suppressor, upgrade parts), a plain prop of the same actor draws them all. When the
// native gives nothing the plain prop is used. A weapon object also makes its sling (an own process); the bench's guns are made without.
// The bench and the gun actors come with the menu scene's actor list (tools/features/menu_scenes.py BENCH_ACTORS / BENCH_GUN_ACTORS); a
// gun whose actor is missing is logged and the bench stays empty.
// Dev builds: t2r-bench-places.txt next to the exe (the lines of bench_places.py --lines) is read again every 2 s while the view is open.
// t2r-cz-bench.txt (read when the view opens): "light k", "drop h" (metres a chosen gun falls, 0 = none), "proc 0" = the guns as plain
// props, "off 1" = no objects. t2r-no-customize-weapons.txt: no switch.
// EQUIP saves the model in the profile file; it is used from the next gun made in a match and told to the other players (gun_models.c).
#include "bench_places.h"                        // CZW_PLACES, written by tools/features/bench_places.py

// The guns and their models: gun_models.h GM_GUN. A model the menu scene has not loaded (a build without the paks) has no card. The actor names
// are the engine's: remap.txt of the game folder gives the pak (pistol-beretta = pistol-a-semi-auto, rifle-mpx5 = rifle-autorifle4,
// rifle-remington-bolt = rifle-rembrandt-bolt).
#define CZW_NGUN GM_NGUN
static int apply_bundle_proc(uint64_t pid, const char *bundle, uint64_t *ret);      // t2r-ext.c (upgsync)
#define CZW_BAR_X0 420.0f                    // = customize_widgets.py WP_BAR_X0 / WP_CELL / WP_GAP / WP_NSLOT
#define CZW_NSLOT 5                          // the bar shows this many of the guns
#define CZW_BAR_CELL 150.0f
#define CZW_BAR_GAP 24.0f
#define CZW_RAD 0.01745329f
#define CZW_NOBJ (GM_NGUN_C * GM_NMODEL)
#define CZW_GLIDE_S 0.9f                     // the camera's way between the characters and the bench (= the level editor's preview)
#define CZW_NEAR_M 12.0f                     // how far a bench can be from the characters' camera for it
#define CZW_HOLD_MS 450                      // black between the cut and the fade in (a first visit loads the bench's textures)

// where the bench stands in a menu scene (bench_places.py has the units): everything but the bench's own place is in the bench's frame
// (x along it, y up, z towards the player)
// czw_own_t = what one model has of its own there: moved and turned (degrees; [0] on its first side, [1] flipped), its camera
typedef struct { float mv[2][3], tn[2][3], pitch, yaw, fov, dist, side, at[3]; uint8_t pose, cam; } czw_own_t;
typedef struct { float pos[3], yaw, off[3], turn; char actor[40]; float spot[3], lng[3], pitch, fov, near_m, far_m, scale, side; float lamp[3][12], lmove[3], lgain; uint8_t ok; czw_own_t own[CZW_NOBJ]; } czw_place_t;
static czw_place_t g_czw_place[3];               // by menu scene: 1 WLF, 2 Seraphites
static struct {
    int bench;                                   // the stage shows the bench
    int made, glide;                             // this visit: the place files are read; 1 = the bench is near: it stays, the camera glides
    int stay;                                    // the near bench has its gun
    float mix; double mix_s;                     // 0 = the camera is at the characters .. 1 = at the bench (even steps), when it last moved
    float turn; int turn_ok;                     // the turn between the two (degrees): its way round is chosen when the camera leaves the characters
    int h_tab, go;                               // the switch key's state; go: 1 to WEAPONS, -1 back (under the fade out)
    uint64_t t_go, t_sw, show_at;                      // when the fade out began / when the page may fade in
    uint64_t b_obj, g_obj[CZW_NOBJ], g_part[CZW_NOBJ];      // per model: the object, when it gets its long barrel (0 = no / done)
    uint64_t g_rest[CZW_NOBJ];                   // a revolver: when its rest clip is played (0 = no / done)
    uint8_t g_bad[CZW_NOBJ], g_tries[CZW_NOBJ], b_bad;
    uint64_t t_place;                            // the locators were last sent
    int shown;                                   // the model (czw_oi) the locators were last sent for (-1 = all hidden)
    int gun, model;                              // what lies on the bench (GM_GUN[gun].m[model]); the gun is kept between visits
    int pv_k; uint64_t pv_at;                    // the focused model that is not shown yet, and since when it has the focus
    int ccat;                                    // the outfit category the page goes back to
    int flip; double flip_s; float flip_sent;    // FLIP WEAPON: 1 = on its other side, when the turn began (0 = none runs)
    float lk;                                    // the lamps' strength for this model (gun_models.h lamp), eased
    float light, drop_h; int off, proc, cut;     // cut: never glide
    char b_actor[40];                            // the bench object's actor
    float cd, cz; double cam_s;                  // the camera's eased distance (by the gun's length) / zoom, and when it last moved
    float cv[8];                                 // the rest of it, eased: distance, tan of half its view, pitch, yaw off the bench's, side, at x y z
    int drop_gun; uint64_t drop_wait; double drop_s; float h_sent;   // the gun that fell, when its fall may begin, when it began (0 = waits out of sight)
} CZWS = {.light = 1.0f, .drop_h = 0.14f, .proc = 1, .shown = -1, .drop_gun = -1, .ccat = CZ_TORSO};

static int czw_oi(void) { return CZWS.gun * GM_NMODEL + CZWS.model; }
static const gm_model_t *czw_m(void) { return &GM_GUN[CZWS.gun].m[CZWS.model]; }
static const czw_place_t *czw_pl(void);
static int czw_enabled(void) { static int off = -1; if (off < 0) { FILE *f = exe_side_open("t2r-no-customize-weapons.txt", "r"); off = f != NULL; if (f) fclose(f); } return !off; }
static int czw_going(void) { return CZWS.go != 0; }
static void czw_read_file(void);
static void czw_places_load(int first);
static void czw_show(int g, int m);
// how much of the page is drawn through a switch: 1 = all
static float czw_vis(uint64_t now) {
    if (CZWS.go) { float f = 1.0f - (float)(now - CZWS.t_go) / 160.0f; return f < 0.0f ? 0.0f : f; }
    if (!CZWS.show_at) return 1.0f;
    if (now < CZWS.show_at) return 0.0f;
    float f = (float)(now - CZWS.show_at) / 300.0f;
    if (f >= 1.0f) { CZWS.show_at = 0; return 1.0f; }
    return f;
}
// near (the camera glides) the page stays up: only the cards and the names go away for a moment and come back as the other side's, and the
// faction marks on the floor wait for the characters (user 12-03: "the ui briefly disappears when transitioning")
#define CZW_PART_OUT 125
#define CZW_LOGO_B (110.0f / 255.0f)         // the back mark's own strength (customize_widgets BACK_A)
static void czw_parts(uint64_t now, float marks) {
    static int lp = -1, lm = -1;
    float f = 1.0f;
    if (!CZWS.glide) marks = 1.0f;
    else if (CZWS.go) f = 1.0f - (float)(now - CZWS.t_go) / (float)CZW_PART_OUT;
    else if (CZWS.t_sw) f = (float)(now - CZWS.t_sw) / 180.0f;
    const int p = (int)((f < 0.0f ? 0.0f : f > 1.0f ? 1.0f : f) * 24.0f + 0.5f), m = (int)(marks * 24.0f + 0.5f);
    if (now - CZ.enter_ms < 40) lp = lm = -1;
    if (p != lp) { lp = p; w_alpha(ui_w("anim-group.grid"), (float)p / 24.0f); w_alpha(ui_w("anim-group.secName"), (float)p / 24.0f); w_alpha(ui_w("anim-group.titleSub"), (float)p / 24.0f); }
    if (m != lm) {
        static const char *const W[] = {"logoF", "chkF", "chkB", "mdlName", "logoB"};
        char b[40];
        lm = m;
        for (int i = 0; i < 5; i++) { snprintf(b, sizeof b, "anim-group.%s", W[i]); w_alpha(ui_w(b), (float)m / 24.0f * (i == 4 ? CZW_LOGO_B : 1.0f)); }
    }
}
// the switch's mouse areas: the OTHER name is the button
static int czw_switch_over(void) { return czw_enabled() && ui_mouse_over(cz_wp() ? "anim-group.sw.swCHit" : "anim-group.sw.swWHit", 1); }
static void czw_switch_fill(void) {
    ui_text("anim-group.sw.swKt", g_pad_mode ? loc_tr("VIEW") : "TAB");
    const int wp = cz_wp();
    char t[96];
    snprintf(t, sizeof t, wp ? "<font color=\"#8E8A84\">%s</font>" : "%s", loc_tr("CHARACTER")); ui_text("anim-group.sw.swCTx", t);
    snprintf(t, sizeof t, wp ? "%s" : "<font color=\"#8E8A84\">%s</font>", loc_tr("WEAPONS")); ui_text("anim-group.sw.swWTx", t);
    ui_visible("anim-group.sw.swCUl", !wp); ui_visible("anim-group.sw.swWUl", wp);
    ui_visible("anim-group.sw", czw_enabled() && !g_czc_tip);
}
static int czw_switch_key(void) {
    WORD pb = 0; BYTE l, r; SHORT x, y;
    int now = game_focused() && (GetAsyncKeyState(VK_TAB) & 0x8000) && !(GetAsyncKeyState(VK_MENU) & 0x8000);      // (Alt+Tab is not a press)
    if (pad_ui(&pb, &l, &r, &x, &y) && (pb & 0x0020)) now = 1;                                                       // View / touchpad
    int e = now && !CZWS.h_tab;
    CZWS.h_tab = now;
    return e && czw_enabled();
}
// start the switch: dir 1 = to the bench, -1 = back to the characters
static void czw_go(int dir, const char *why) {
    if (CZWS.go || !czw_enabled() || (CZS.on && (!CZS.cam_ready || CZS.swap_t0))) return;      // (an exchange on the stage, or it is still opening)
    CZWS.go = dir; CZWS.t_go = GetTickCount64();
    ui_sfx("sfx-select");
    if (CZWS.glide) { g_cz_zoom = 0; g_cz_zoom_u = 1.0f; if (dir > 0 && CZWS.mix <= 0.0f) CZWS.cd = 0; }
    else fade_to_black(0.16f, 0.10f + CZW_HOLD_MS / 1000.0f, 0.35f);
    xlog("customize: switching to %s (%s)%s", dir > 0 ? "WEAPONS" : "CHARACTER", why, CZWS.glide ? ": the camera glides" : "");
}
static void czw_go_tick(uint64_t now) {
    if (!CZWS.go || now - CZWS.t_go < (CZWS.glide ? CZW_PART_OUT : 190)) return;
    if (top_page() == cz_page_id() && CZ.up && !CZ.quiet && !CZ.closing) {
        g_cz_zoom = 0; g_cz_zoom_u = 1.0f;
        if (CZWS.go > 0 && !cz_wp()) {
            CZWS.bench = 1; CZWS.ccat = CZ.cat;
            CZ.cat = CZ_NCAT + CZWS.gun;
            czw_read_file(); czw_places_load(1);
            if (!CZWS.glide) { CZWS.shown = -1; CZWS.cd = 0; czw_show(CZWS.gun, cz_equipped(CZ.cat)); }       // (near: it lies there)
        } else if (CZWS.go < 0 && cz_wp()) { CZWS.bench = 0; CZ.cat = CZWS.ccat; }
        CZ.foc[CZ.cat] = cz_eq_row(CZ.cat); CZ.off[CZ.cat] = 0; CZ.key = 0;
        cz_keep_visible();
        xlog("customize: %s", cz_wp() ? "WEAPONS" : "CHARACTER");
    }
    CZWS.show_at = CZWS.glide ? CZWS.t_go + (uint64_t)(CZW_GLIDE_S * 1000.0f) - 200 : now + CZW_HOLD_MS;
    CZWS.go = 0; CZWS.t_sw = now;
}

// ------------------------------------------------------------------ the bench on the stage (called by czs_tick)
static void czw_read_file(void) {
    FILE *f = exe_side_open("t2r-cz-bench.txt", "r");
    if (!f) return;
    char ln[96];
    while (fgets(ln, sizeof ln, f)) {
        char k[16]; float a = 0;
        int n = sscanf(ln, "%15s %f", k, &a);
        if (n >= 2 && !strcmp(k, "light")) CZWS.light = a;
        else if (n >= 2 && !strcmp(k, "drop") && a >= 0.0f && a < 1.0f) CZWS.drop_h = a;
        else if (n >= 2 && !strcmp(k, "proc")) CZWS.proc = a > 0.5f;
        else if (n >= 2 && !strcmp(k, "off")) CZWS.off = a > 0.5f;
        else if (n >= 2 && !strcmp(k, "glide")) CZWS.cut = a < 0.5f;
    }
    fclose(f);
}
static int czw_bench_on(void) { return CZWS.bench; }
// ---- the places
static int czw_place_line(czw_place_t *T, const char *ln) {       // one line of CZW_PLACES / t2r-bench-places.txt: 1 = taken
    char k[8]; int sc = 0, at = 0;
    if (sscanf(ln, "%7s %d%n", k, &sc, &at) < 2 || sc < 1 || sc > 2) return 0;
    czw_place_t *P = &T[sc];
    const char *q = ln + at;
    float v[12];
    if (!strcmp(k, "bench")) {
        char a[40];                              // (the last four, the model's own offset and turn, can be missing: 0)
        const int n = sscanf(q, "%f %f %f %f %39s %f %f %f %f", v, v + 1, v + 2, v + 3, a, v + 4, v + 5, v + 6, v + 7);
        if (n != 5 && n != 9) return 0;
        if (n == 5) memset(v + 4, 0, 16);
        memcpy(P->pos, v, 12); P->yaw = v[3] * CZW_RAD; memcpy(P->off, v + 4, 12); P->turn = v[7] * CZW_RAD; snprintf(P->actor, sizeof P->actor, "%s", strcmp(a, "-") && strncmp(a, "t2r-pf-", 7) ? a : "");      // (t2r-pf-: an own level of the scene)
        P->ok = 1;
        return 1;
    }
    if (!strcmp(k, "gun")) {
        if (sscanf(q, "%f %f %f %f %f %f", v, v + 1, v + 2, v + 3, v + 4, v + 5) != 6) return 0;
        memcpy(P->spot, v, 12); memcpy(P->lng, v + 3, 12);
        return 1;
    }
    if (!strcmp(k, "cam")) {
        if (sscanf(q, "%f %f %f %f %f %f", v, v + 1, v + 2, v + 3, v + 4, v + 5) != 6 || v[0] <= 0 || v[0] >= 90 || v[1] < 5 || v[1] > 120 || v[2] < 0.2f || v[3] <= v[2] || v[4] < 0.1f) return 0;
        P->pitch = v[0]; P->fov = v[1]; P->near_m = v[2]; P->far_m = v[3]; P->scale = v[4]; P->side = v[5];
        return 1;
    }
    if (!strcmp(k, "lamp")) {
        int i = -1, b = 0;
        if (sscanf(q, "%d%n", &i, &b) < 1 || i < 0 || i > 2) return 0;
        q += b;
        for (int n = 0; n < 12; n++) { char *e; v[n] = strtof(q, &e); if (e == q) return 0; q = e; }
        memcpy(P->lamp[i], v, sizeof v);
        return 1;
    }
    if (!strcmp(k, "gpos") || !strcmp(k, "gcam")) {               // one model's own place / camera: <weapon>/<model key>
        char id[64]; int b = 0;
        if (sscanf(q, "%63s%n", id, &b) < 1) return 0;
        char *sl = strchr(id, '/');
        if (!sl) return 0;
        *sl = 0;
        const int g = gm_gun_of(id), m = gm_model_of(g, sl + 1), nv = k[1] == 'p' ? 12 : 8;
        if (m < 0) return 0;
        q += b;
        for (int n = 0; n < nv; n++) { char *e; v[n] = strtof(q, &e); if (e == q) return 0; q = e; }
        czw_own_t *O = &P->own[g * GM_NMODEL + m];
        if (nv == 12) { memcpy(O->mv[0], v, 12); memcpy(O->tn[0], v + 3, 12); memcpy(O->mv[1], v + 6, 12); memcpy(O->tn[1], v + 9, 12); O->pose = 1; return 1; }
        if (v[0] < -89.0f || v[0] > 89.0f || v[2] < 5 || v[2] > 120 || v[3] < 0.1f) return 0;
        O->pitch = v[0]; O->yaw = v[1]; O->fov = v[2]; O->dist = v[3]; O->side = v[4]; memcpy(O->at, v + 5, 12); O->cam = 1;
        return 1;
    }
    if (!strcmp(k, "long")) {
        if (sscanf(q, "%f %f %f %f", v, v + 1, v + 2, v + 3) != 4) return 0;
        memcpy(P->lmove, v, 12); P->lgain = v[3];
        return 1;
    }
    return 0;
}
static void czw_places_load(int first) {
    static int have, seen;
    if (!have) {
        have = 1;
        char ln[200]; int n = 0;
        for (const char *q = CZW_PLACES; *q; ) {
            const char *e = strchr(q, 10);
            const size_t l = e ? (size_t)(e - q) : strlen(q);
            if (l < sizeof ln) { memcpy(ln, q, l); ln[l] = 0; n += czw_place_line(g_czw_place, ln); }
            q += l + (e != NULL);
        }
        xlog("customize: bench: %d place lines", n);
    }
#ifndef T2R_RELEASE
    static uint64_t next;
    const uint64_t now = GetTickCount64();
    if (!first && now < next) return;
    next = now + 2000;
    FILE *f = exe_side_open("t2r-bench-places.txt", "r");
    if (!f) return;
    static czw_place_t T[3];
    memcpy(T, g_czw_place, sizeof T);
    char ln[200]; int n = 0, sc, had[3] = {0};
    while (fgets(ln, sizeof ln, f)) {            // (a scene the file has starts without any model's own place: a removed one goes away)
        if (sscanf(ln, "%*7s %d", &sc) == 1 && (sc == 1 || sc == 2) && !had[sc]) { had[sc] = 1; memset(T[sc].own, 0, sizeof T[sc].own); }
        n += czw_place_line(T, ln);
    }
    fclose(f);
    if (memcmp(T, g_czw_place, sizeof T)) {
        memcpy(g_czw_place, T, sizeof T);
        CZWS.shown = -1; CZWS.cd = 0;
        xlog("customize: bench: t2r-bench-places.txt read (%d lines, %d)", n, ++seen);
    }
#else
    (void)first; (void)seen;
#endif
}
static const czw_place_t *czw_pl(void) { return &g_czw_place[g_ms_cur == 2 ? 2 : 1]; }
// a point of the bench's own frame in the world
static void czw_world(float x, float y, float z, float *out) {
    const czw_place_t *P = czw_pl();
    const float s = sinf(P->yaw), c = cosf(P->yaw);
    out[0] = P->pos[0] + x * c + z * s; out[1] = P->pos[1] + y; out[2] = P->pos[2] - x * s + z * c;
}
static void czw_qmul(const float *a, const float *b, float *o) {
    o[0] = a[3] * b[0] + a[0] * b[3] + a[1] * b[2] - a[2] * b[1];
    o[1] = a[3] * b[1] - a[0] * b[2] + a[1] * b[3] + a[2] * b[0];
    o[2] = a[3] * b[2] + a[0] * b[1] - a[1] * b[0] + a[2] * b[3];
    o[3] = a[3] * b[3] - a[0] * b[0] - a[1] * b[1] - a[2] * b[2];
}
static void czw_rot(const float *q, const float *v, float *o) {
    const float tx = 2.0f * (q[1] * v[2] - q[2] * v[1]), ty = 2.0f * (q[2] * v[0] - q[0] * v[2]), tz = 2.0f * (q[0] * v[1] - q[1] * v[0]);
    o[0] = v[0] + q[3] * tx + q[1] * tz - q[2] * ty;
    o[1] = v[1] + q[3] * ty + q[2] * tx - q[0] * tz;
    o[2] = v[2] + q[3] * tz + q[0] * ty - q[1] * tx;
}
static void czw_put(uint64_t obj, const float *pos, const float *q) {
    static __attribute__((aligned(16))) float tp[4], tq[4];
    if (!live_proc(obj)) return;
    memcpy(tp, pos, 12); tp[3] = 1.0f; memcpy(tq, q, 16);
    uint64_t a[5] = {(uint64_t)tp, (uint64_t)tq, 0, 0, 0};
    uint64_t bf = dc_call(0x871ec52cc86b7427ULL /* alloc-bound-frame */, 5, a);
    if (!bf || bf == ~0ULL) return;
    uint64_t la[2] = {obj, bf};
    dc_call(fnv64("set-object-locator"), 2, la);
}
static uint64_t czw_spawn(const char *actor) {
    uint64_t a[9] = {fnv64(actor), fnv64("SimpleAttachable"), 0, 0, 1, 0, 0, 0, 0};
    uint64_t o = dc_call(fnv64("spawn-object"), 9, a);
    if (o == ~0ULL) o = 0;
    xlog("customize: bench: spawn-object %s -> %llx%s", actor, (unsigned long long)o, o ? "" : " (not loaded in this scene?)");
    return o;
}
// the story workbench's own call: (weapon, locator, 1 ammo, 1, 1, name, 1, 0, no bundles). It is made out of sight: over the stage.
// g_gm_force: the weapon set-up hook (gun_models.c) gives this one the model
static uint64_t czw_spawn_gun(const float *fp, int gi, int mi) {
    const gm_gun_t *g = &GM_GUN[gi];
    if (CZWS.proc) {
        static __attribute__((aligned(16))) float tp[4], tq[4] = {0, 0, 0, 1};
        tp[0] = fp[0]; tp[1] = fp[1] + CZS_HIDE_Y + 2.0f * (float)gi; tp[2] = fp[2]; tp[3] = 1.0f;
        uint64_t la[5] = {(uint64_t)tp, (uint64_t)tq, 0, 0, 0};
        uint64_t bf = dc_call(0x871ec52cc86b7427ULL /* alloc-bound-frame */, 5, la);
        if (bf && bf != ~0ULL) {
            uint64_t a[12] = {fnv64(g->weapon), bf, 1, 1, 1, (uint64_t)"customize-bench-gun", 1, 0, 0, 0, 0, 0};
            // no sling: the weapon's set-up reads the strap's actor from its art record (+0x50, +0x58 in the second holster; 0 = none) in this
            // very call, so the two are 0 while it runs. On the bench the strap fell through the table
            uint8_t *art = g_gm_hooks == 1 ? ((uint8_t *(*)(uint64_t))((uint8_t *)GetModuleHandleW(NULL) + 0x1163aa0))(a[0]) : NULL;
            uint64_t sl[2] = {0, 0}; DWORD op = 0;
            const int nos = art && !IsBadReadPtr(art + 0x50, 16) && VirtualProtect(art + 0x50, 16, PAGE_READWRITE, &op);
            if (nos) { memcpy(sl, art + 0x50, 16); memset(art + 0x50, 0, 16); }
            g_gm_force.sid = gm_sid(gi, mi); g_gm_force.tid = GetCurrentThreadId(); g_gm_force.until = GetTickCount64() + 1000; g_gm_force.w = a[0];
            uint64_t o = dc_call(fnv64("spawn-weapon-process"), 12, a);
            if (nos) { memcpy(art + 0x50, sl, 16); VirtualProtect(art + 0x50, 16, op, &op); }
            const int used = g_gm_force.w == 0;
            g_gm_force.w = 0;
            xlog("customize: bench: spawn-weapon-process %s (%s) -> %llx%s", g->weapon, g->m[mi].key, (unsigned long long)o, used ? "" : " - the model was not set");
            if (o && o != ~0ULL && (used || !gm_sid(gi, mi))) return o;
            if (o && o != ~0ULL) { uint8_t *p = live_proc(o); if (p) dc_call(fnv64("kill-entity"), 1, &o); }
        }
    }
    return czw_spawn(g->m[mi].actor);
}
// animate_(gun, "idle", {28 blend-in 0, 32 hold}): the held single-frame clip of customize_stage.c czs_pose_play, in place
static uint64_t czw_rest_play(uint64_t obj) {
    uint64_t aa[4] = {fnv64("single-frame"), 16, 2, 1};
    uint64_t arr = dc_call(fnv64("#%alloc-array"), 4, aa);
    if (!arr || arr == ~0ULL || IsBadReadPtr((void *)arr, 8)) return ~0ULL;
    uint64_t *tab = *(uint64_t **)arr;
    if (!tab || IsBadReadPtr(tab, 16)) return ~0ULL;
    uint8_t *e[2] = {(uint8_t *)tab[0], (uint8_t *)tab[1]};
    for (int k = 0; k < 2; k++) if (!e[k] || alloc_entry_bad((void *)arr, e[k], 16)) return ~0ULL;
    const float blend = 0.0f;
    *(int32_t *)e[0] = 28; memcpy(e[0] + 8, &blend, 4);
    *(int32_t *)e[1] = 32; *(uint8_t *)(e[1] + 8) = 1;
    uint64_t a[3] = {obj, fnv64("idle"), arr};
    return dc_call(fnv64("animate_"), 3, a);
}
// the camera's distance for a gun and the tan of half its view; the gun's length sets it
static float czw_dist(float *th) {
    const float len = czw_m()->len;
    float d;
    const czw_place_t *P = czw_pl();
    *th = tanf(P->fov * 0.5f * CZW_RAD);
    d = len / (1.2f * *th);
    if (d < P->near_m) d = P->near_m;
    if (d > P->far_m) { d = P->far_m; *th = len / (1.2f * d); }
    return d;
}
// 0 = a pistol's distance .. 1 = the farthest: long guns lie nearer the bench's middle and the lamp goes up and opens for them
static float czw_far(float d) { const czw_place_t *P = czw_pl(); float u = (d - P->near_m) / (P->far_m - P->near_m + 0.001f); return u < 0.0f ? 0.0f : u > 1.0f ? 1.0f : u; }
// where the gun's middle is, in the world: h over the table, dz towards the player
static void czw_gun_mid(float u, float h, float dz, float *out) { const czw_place_t *P = czw_pl(); czw_world(P->spot[0] + P->lng[0] * u, P->spot[1] + P->lng[1] * u + h, P->spot[2] + P->lng[2] * u + dz, out); }
// the camera: the story workbench's upgrade view (gun laid on the table, logged in No Return: 68.5 degrees down, 39.6 across). The gun's
// length sets the distance, so each takes about the same part of the picture: near for a pistol, far at most, past that a little
// wider. It eases there. The gun sits right of the list (side = its part of the half picture off the middle): the camera stands to its left, for a
// turn would roll the picture at this pitch. ZOOM goes CZW_ZOOM of the way in, the
// wheel / right stick (g_cz_zoom_u, as on the CHARACTER side) less or more.
#define CZW_ZOOM 0.38f
static double czw_now_s(void) {
    static LARGE_INTEGER f; LARGE_INTEGER c;
    if (!f.QuadPart) QueryPerformanceFrequency(&f);
    QueryPerformanceCounter(&c);
    return (double)c.QuadPart / (double)f.QuadPart;
}
static void czw_bench_cam(float *pose) {
    const czw_place_t *P = czw_pl();
    const czw_own_t *O = &P->own[czw_oi()];
    float mid[3], th, d = czw_dist(&th);
    // where it goes: the one of all guns, or this model's own
    const float V[8] = {O->cam ? O->dist : d * P->scale, O->cam ? tanf(O->fov * 0.5f * CZW_RAD) : th, O->cam ? O->pitch : P->pitch, O->cam ? O->yaw : 0,
                        O->cam ? O->side : P->side, O->cam ? O->at[0] : 0, O->cam ? O->at[1] : 0, O->cam ? O->at[2] : 0};
    float *C = CZWS.cv;
    const double s = czw_now_s();
    float dt = (float)(s - CZWS.cam_s);
    CZWS.cam_s = s;
    if (dt > 0.1f) dt = 0.1f;
    if (CZWS.cd <= 0.0f) { CZWS.cd = d; CZWS.cz = 0; memcpy(C, V, sizeof V); }               // the view opens: there at once
    const float e = 1.0f - expf(-dt / 0.16f), lk = czw_m()->lamp > 0.0f && g_ms_cur != 2 ? czw_m()->lamp : 1.0f;       // (the Seraphite bench has weak lamps: nothing burns out there, M24 and bow came out too dark 12-03)
    if (CZWS.lk <= 0.0f) CZWS.lk = lk;
    CZWS.lk += (lk - CZWS.lk) * (1.0f - expf(-dt / 0.25f));
    CZWS.cd += (d - CZWS.cd) * e; CZWS.cz += ((g_cz_zoom && cz_wp() ? g_cz_zoom_u : 0.0f) - CZWS.cz) * e;
    for (int i = 0; i < 8; i++) C[i] += (i == 3 ? remainderf(V[i] - C[i], 360.0f) : V[i] - C[i]) * e;       // (the yaw the short way round)
    czw_gun_mid(czw_far(CZWS.cd), 0.02f, 0, mid);
    const float sb = sinf(P->yaw), cb = cosf(P->yaw), yaw = P->yaw + C[3] * CZW_RAD;
    mid[0] += C[5] * cb + C[7] * sb; mid[1] += C[6]; mid[2] += C[7] * cb - C[5] * sb;
    d = C[0] * powf(1.0f - CZW_ZOOM, CZWS.cz); th = C[1];
    const float p = C[2] * CZW_RAD, side = C[4] * th * d;
    pose[0] = mid[0] + sinf(yaw) * d * cosf(p) - cosf(yaw) * side;
    pose[1] = mid[1] + d * sinf(p);
    pose[2] = mid[2] + cosf(yaw) * d * cosf(p) + sinf(yaw) * side;
    pose[3] = yaw / CZW_RAD + 180.0f;
    pose[3] = remainderf(pose[3], 360.0f);
    pose[4] = C[2]; pose[5] = 2.0f * atanf(th) / CZW_RAD;
}
// every frame of the stage, before the camera: is the bench near the characters (cam = their camera), how far is the camera on its way
static int czw_near(const float *cam) {
    if (!czw_enabled()) return CZWS.glide = 0;
    if (!CZWS.made) { CZWS.made = 1; czw_read_file(); czw_places_load(1); } else czw_places_load(0);
    const czw_place_t *P = czw_pl();
    const float x = P->pos[0] - cam[0], y = P->pos[1] - cam[1], z = P->pos[2] - cam[2];
    const int on = P->ok && !CZWS.off && !CZWS.cut && x * x + z * z < CZW_NEAR_M * CZW_NEAR_M && fabsf(y) < 5.0f;
    if (on != CZWS.glide) {
        CZWS.glide = on;
        xlog("customize: bench: %.1f m from the characters' camera: %s", sqrtf(x * x + y * y + z * z), on ? "it stays, the camera glides" : "out of the scene, black between");
    }
    if (on && !CZWS.stay) { CZWS.stay = 1; if (!CZWS.bench) czw_show(CZWS.gun, cz_equipped(CZ_NCAT + CZWS.gun)); }
    if (!on) CZWS.stay = 0;
    return on;
}
static float czw_mix(void) {                     // 0 = the characters .. 1 = the bench
    const int to = CZWS.go ? CZWS.go > 0 : CZWS.bench;
    const double s = czw_now_s();
    float dt = (float)(s - CZWS.mix_s);
    CZWS.mix_s = s;
    if (!CZWS.glide) CZWS.mix = (float)CZWS.bench;
    else {
        if (dt > 0.1f) dt = 0.1f;
        const float st = dt / CZW_GLIDE_S, r = (float)to - CZWS.mix;
        CZWS.mix = fabsf(r) <= st ? (float)to : CZWS.mix + (r > 0.0f ? st : -st);
    }
    if (CZWS.mix <= 0.0f) CZWS.turn_ok = 0;
    return CZWS.mix * CZWS.mix * (3.0f - 2.0f * CZWS.mix);
}
// pose = the characters' camera -> the camera s of the way to the bench: a straight line, the shorter turn
static void czw_glide(float s, float *pose) {
    float b[6];
    czw_bench_cam(b);
    // (nearly a half turn: were the shorter way asked for every frame, a small change of either end could turn it round on the way)
    const float w = b[3] - pose[3];
    CZWS.turn = CZWS.turn_ok ? CZWS.turn + remainderf(w - CZWS.turn, 360.0f) : remainderf(w, 360.0f);
    CZWS.turn_ok = 1;
    for (int i = 0; i < 6; i++) pose[i] += (i == 3 ? CZWS.turn : b[i] - pose[i]) * s;
}
// the fall of a chosen gun: its height over the table t seconds after it was let go (fall, two bounces, rest). *over: it lies still
#define CZW_DROP_G 6.0f                      // softer than real, so that the fall can be seen
#define CZW_DROP_E 0.34f                     // speed kept by a bounce
static float czw_drop(float t, int *over) {
    float v = sqrtf(2.0f * CZW_DROP_G * CZWS.drop_h), u = v / CZW_DROP_G;
    *over = 0;
    if (t < u) return CZWS.drop_h - 0.5f * CZW_DROP_G * t * t;
    t -= u;
    for (int i = 0; i < 2; i++) {
        v *= CZW_DROP_E; u = 2.0f * v / CZW_DROP_G;
        if (t < u) return v * t - 0.5f * CZW_DROP_G * t * t;
        t -= u;
    }
    *over = 1;
    return 0.0f;
}
// this model lies on the bench from now on: it drops in, on its first side
static void czw_show(int g, int m) {
    CZWS.gun = g; CZWS.model = m >= 0 && m < GM_GUN[g].n ? m : 0;
    CZWS.drop_gun = -1; CZWS.flip = 0; CZWS.flip_s = 0; CZWS.pv_k = CZWS.model;
}
// the bench follows the page's focus: a new gun at once, another model of it once the focus has stayed (as the outfit's preview)
static void czw_follow(uint64_t now) {
    const int g = cz_gun(CZ.cat);
    if (g < 0) return;
    int k = cz_r2k(CZ.fac, cz_sex(), CZ.cat, CZ.foc[CZ.cat]);
    if (k < 0) k = 0;
    if (g != CZWS.gun) { czw_show(g, k); return; }
    if (k != CZWS.pv_k) { CZWS.pv_k = k; CZWS.pv_at = now; }
    if (k != CZWS.model && now - CZWS.pv_at >= CZS_PV_MS) czw_show(g, k);
}
// FLIP WEAPON: the gun is turned over about its barrel and swung round, so that it lies on its other side with the muzzle to the left, upright
// in the picture as before. On the way it stands on edge, and it is lifted by what it needs then: no part comes under the table. A bow turns
// over about its limbs.
#define CZW_FLIP_S 0.55f
static float czw_flip_len(void) { return CZW_FLIP_S + 0.20f * czw_far(CZWS.cd > 0.0f ? CZWS.cd : 0.0f); }
static void czw_flip(const char *why) {
    if (!CZWS.bench || CZWS.off || CZWS.drop_gun != czw_oi() || CZWS.drop_s == 0) return;
    int over = 0;
    czw_drop((float)(czw_now_s() - CZWS.drop_s), &over);
    if (!over || (CZWS.flip_s != 0 && czw_now_s() - CZWS.flip_s < czw_flip_len())) return;       // (it still falls / a turn runs)
    CZWS.flip = !CZWS.flip; CZWS.flip_s = czw_now_s();
    ui_sfx("sfx-cycle");
    xlog("customize: bench: %s on its %s side (%s)", czw_m()->label, CZWS.flip ? "other" : "first", why);
}
static float czw_flip_at(void) {                 // 0 = the first side .. 1 = the other
    float t = CZWS.flip_s == 0 ? 1.0f : (float)(czw_now_s() - CZWS.flip_s) / czw_flip_len();
    if (t >= 1.0f) return (float)CZWS.flip;
    t = t * t * (3.0f - 2.0f * t);
    return CZWS.flip ? t : 1.0f - t;
}
// the gun's turn and place on the bench (its frame) for a flip f: q = its turn, mid = its middle over the table, as czw_gun_mid's h / dz
static void czw_lie(const gm_model_t *g, float u, float f, float yaw, float *q, float *h, float *dz) {
    const int bow = (g->flags & GMF_BOW) != 0;
    const float t = f * 3.14159265f, c = cosf(t), s = sinf(t);
    // lying on its side: rolled -90 degrees about the barrel (its top away from the camera), the muzzle to the right and a little away (the story's
    // lying pistol: 22 degrees; a long gun 12, clear of the tray at the back). (a bow: its limbs, the model's y, take the muzzle's place)
    const float y = yaw + (112.0f - 10.0f * u + (bow ? 90.0f : f * (136.0f + 20.0f * u))) * CZW_RAD;
    const float qy[4] = {0, sinf(y * 0.5f), 0, cosf(y * 0.5f)}, r = (bow ? 0.0f : t) - 1.57079633f, qr[4] = {0, 0, sinf(r * 0.5f), cosf(r * 0.5f)};
    czw_qmul(qy, qr, q);
    if (bow) { const float qb[4] = {0, sinf(t * 0.5f), 0, cosf(t * 0.5f)}; float q1[4]; czw_qmul(q, qb, q1); memcpy(q, q1, sizeof q1); }
    *h = (c > 0.0f ? g->half * c : -g->half2 * c) + g->hy * s + 0.01f * s + 0.15f * u * s;
    *dz = bow ? 0.0f : 0.32f * g->len * s;       // (its far end swings past the shelves at the back of the bench)
}
// the model's own place and turn there (bench frame; B = about y by the bench's yaw): q = B E B' q, its middle moves by B mv. E = y, then x, then z.
// f = the flip: between its two sides it goes evenly
static void czw_own_lie(const czw_own_t *O, float f, float yaw, float *q, float *mid) {
    if (!O->pose) return;
    float m[3], a[3], s[3], c[3];
    for (int i = 0; i < 3; i++) {
        m[i] = O->mv[0][i] + (O->mv[1][i] - O->mv[0][i]) * f;
        a[i] = (O->tn[0][i] + (O->tn[1][i] - O->tn[0][i]) * f) * CZW_RAD * 0.5f;
        s[i] = sinf(a[i]); c[i] = cosf(a[i]);
    }
    const float qx[4] = {s[0], 0, 0, c[0]}, qy[4] = {0, s[1], 0, c[1]}, qz[4] = {0, 0, s[2], c[2]};
    const float b[4] = {0, sinf(yaw * 0.5f), 0, cosf(yaw * 0.5f)}, bi[4] = {0, -b[1], 0, b[3]};
    float t[4], u[4];
    czw_qmul(b, qy, t); czw_qmul(t, qx, u); czw_qmul(u, qz, t); czw_qmul(t, bi, u);
    czw_qmul(u, q, t); memcpy(q, t, sizeof t);
    czw_rot(b, m, t);
    for (int i = 0; i < 3; i++) mid[i] += t[i];
}
// every frame the bench is shown: the objects are made, the gun follows the page
static void czw_bench_tick(const float *fp, uint64_t now) {
    if (CZWS.off) return;
    czw_places_load(0);
    czw_follow(now);
    const czw_place_t *P = czw_pl();
    const float yaw = P->yaw;
    if (strcmp(CZWS.b_actor, P->actor)) {        // (the other scene's bench, a live change of the places file)
        if (CZWS.b_obj && live_proc(CZWS.b_obj)) { uint64_t o = CZWS.b_obj; dc_call(fnv64("kill-entity"), 1, &o); }
        CZWS.b_obj = 0; CZWS.b_bad = 0;
        snprintf(CZWS.b_actor, sizeof CZWS.b_actor, "%s", P->actor);
    }
    if (!CZWS.b_obj && !CZWS.b_bad && P->actor[0]) { CZWS.b_obj = czw_spawn(P->actor); CZWS.b_bad = !CZWS.b_obj; CZWS.shown = -1; }
    const int gi = czw_oi(); int fresh = 0;             // (the model's object)
    if (!CZWS.g_obj[gi] && !CZWS.g_bad[gi]) {
        CZWS.g_obj[gi] = czw_spawn_gun(fp, CZWS.gun, CZWS.model); CZWS.g_bad[gi] = !CZWS.g_obj[gi]; CZWS.shown = -1; CZWS.drop_gun = -1; fresh = 1;
        // the revolver's long barrel is a part given to the gun (FREE_BUNDLES); the short one goes without
        const int rev = !strcmp(GM_GUN[CZWS.gun].weapon, "pistol-revolver-taurus");
        CZWS.g_part[gi] = rev && CZWS.model == 0 ? now + 120 : 0;
        CZWS.g_rest[gi] = rev ? now + 60 : 0; CZWS.g_tries[gi] = 0;
    }
    // the revolver's own rest clip (weapon-art idle: taurus-idle) holds the trigger pulled, 46 degrees. Lying on the bench it holds the
    // other pistols' clip, idle, whose trigger is forward. A gun just made can be too young for it: a few tries
    if (CZWS.g_rest[gi] && now >= CZWS.g_rest[gi]) {
        CZWS.g_rest[gi] = 0;
        if (CZWS.g_obj[gi] && live_proc(CZWS.g_obj[gi])) {
            const uint64_t r = czw_rest_play(CZWS.g_obj[gi]);
            const int ok = r && r != ~0ULL;
            if (!ok && ++CZWS.g_tries[gi] < 8) CZWS.g_rest[gi] = now + 150;
            xlog("customize: bench: revolver rest clip -> %llx (%s)", (unsigned long long)r, ok ? "held" : "no");
        }
    }
    if (CZWS.g_part[gi] && now >= CZWS.g_part[gi]) {
        uint64_t ret = 0; CZWS.g_part[gi] = 0;
        if (CZWS.g_obj[gi] && live_proc(CZWS.g_obj[gi])) { int ok = apply_bundle_proc(CZWS.g_obj[gi], LONG_BARREL_BUNDLE, &ret); xlog("customize: bench: long barrel %s", ok ? "given" : "NOT given"); }
    }
    // the fall begins when the picture is there (a new object a moment later: it is drawn late)
    if (CZWS.drop_gun != gi) { CZWS.drop_gun = gi; CZWS.drop_s = 0; CZWS.drop_wait = now + (fresh ? 250 : 50); }
    if (CZWS.drop_s == 0 && now >= CZWS.drop_wait && (!CZWS.show_at || now >= CZWS.show_at + 200)) CZWS.drop_s = czw_now_s();
    int over = 0;                                                     // (lying still: h stays 0, nothing more is sent)
    const float h = CZWS.drop_s == 0 ? CZS_HIDE_Y : czw_drop((float)(czw_now_s() - CZWS.drop_s), &over);
    const float f = czw_flip_at();
    const int moved = CZWS.shown != gi || f != CZWS.flip_sent || h != CZWS.h_sent;
    if (!moved && now - CZWS.t_place < 500) return;                   // (sent again twice a second: a fresh object takes its place late)
    const uint64_t t = CZWS.t_place; CZWS.t_place = now;
    if (CZWS.shown != gi || now - t >= 400) {
        const float by = yaw + P->turn, q[4] = {0, sinf(by * 0.5f), 0, cosf(by * 0.5f)};
        float bp[3];
        czw_world(P->off[0], P->off[1], P->off[2], bp);
        if (CZWS.b_obj) czw_put(CZWS.b_obj, bp, q);
        for (int i = 0; i < CZW_NOBJ; i++)
            if (i != gi && CZWS.g_obj[i]) { float o[3] = {fp[0], fp[1] + CZS_HIDE_Y + 2.0f * (float)i, fp[2]}; const float q0[4] = {0, 0, 0, 1}; czw_put(CZWS.g_obj[i], o, q0); }
    }
    if (CZWS.g_obj[gi]) {
        const gm_model_t *g = czw_m();
        float th, q[4], lh, dz, mid[3], o[3]; const float c[3] = {0, g->yc, g->zc};
        const float u = czw_far(czw_dist(&th));
        czw_lie(g, u, f, yaw, q, &lh, &dz);
        czw_gun_mid(u, lh, dz, mid);
        czw_own_lie(&P->own[gi], f, yaw, q, mid);
        // in the air the muzzle points up a little: never so much that the other end is under the table
        float a = h >= CZS_HIDE_Y || (g->flags & GMF_BOW) ? 0.0f : 1.4f * h / g->len;
        if (a > 0.16f) a = 0.16f;
        if (a > 0.0f) {
            const float y = yaw + (112.0f - 10.0f * u) * CZW_RAD;
            const float qt[4] = {-cosf(y) * sinf(a * 0.5f), 0, sinf(y) * sinf(a * 0.5f), cosf(a * 0.5f)};
            float q1[4]; czw_qmul(qt, q, q1); memcpy(q, q1, sizeof q);
        }
        czw_rot(q, c, o);
        const float p[3] = {mid[0] - o[0], mid[1] - o[1] + h, mid[2] - o[2]};
        czw_put(CZWS.g_obj[gi], p, q);
    }
    CZWS.shown = gi; CZWS.flip_sent = f; CZWS.h_sent = h;
}
// the bench is not shown: its objects wait over the stage (a visit's first switch made them)
static void czw_bench_hide(const float *fp) {
    if (CZWS.shown < 0) return;
    const float q0[4] = {0, 0, 0, 1};
    float h[3] = {fp[0], fp[1] + CZS_HIDE_Y + 20.0f, fp[2]};
    if (CZWS.b_obj) czw_put(CZWS.b_obj, h, q0);
    for (int i = 0; i < CZW_NOBJ; i++) if (CZWS.g_obj[i]) { h[1] += 2.0f; czw_put(CZWS.g_obj[i], h, q0); }
    CZWS.shown = -1; CZWS.drop_gun = -1; CZWS.flip = 0; CZWS.flip_s = 0; CZWS.cd = 0;
}
// the stage went off (the page left, a match found, another scene): the objects are removed
static void czw_bench_drop(void) {
    int n = 0;
    if (CZWS.b_obj) { uint64_t o = CZWS.b_obj; if (live_proc(o)) { dc_call(fnv64("kill-entity"), 1, &o); n++; } }
    for (int i = 0; i < CZW_NOBJ; i++) if (CZWS.g_obj[i]) { uint64_t o = CZWS.g_obj[i]; if (live_proc(o)) { dc_call(fnv64("kill-entity"), 1, &o); n++; } }
    if (n) xlog("customize: bench: %d object(s) removed", n);
    memset(CZWS.g_rest, 0, sizeof CZWS.g_rest);
    CZWS.b_obj = 0; memset(CZWS.g_obj, 0, sizeof CZWS.g_obj); memset(CZWS.g_bad, 0, sizeof CZWS.g_bad); CZWS.b_bad = 0;
    CZWS.bench = 0; CZWS.shown = -1; CZWS.drop_gun = -1; CZWS.flip = 0; CZWS.flip_s = 0; CZWS.cd = 0;
    CZWS.mix = 0; CZWS.glide = CZWS.stay = CZWS.made = 0;
}
// the bench's three lamps in the three photo-mode slots (bench_places.json; first values = the story workbench's rt-workbench-c-1 / -a-1 / -b-1 of
// light level workbench-lights-a; its 4th, char-bounce, is for the character's face). For a long gun they go up and open (lamps_long).
// "light k" (t2r-cz-bench.txt) tunes the strength. Not the CHARACTER side's light setting: that one is for the models
static void czw_bench_lights(void) {
    if (!CZS.lights) { czs_lights_off(); return; }
    uint8_t *s = czs_pm_slots();
    if (!s) return;
    if (!CZS.lit) { if (!czs_pm_gate(1)) { CZS.lights = 0; return; } CZS.lit = 1; }
    const czw_place_t *P = czw_pl();
    const float u = CZWS.cd > 0.0f ? czw_far(CZWS.cd) : 0.0f, *m = P->lmove;
    for (int i = 0; i < 3; i++) {
        const float *L = P->lamp[i], k = L[9] * CZWS.light * (CZWS.lk > 0.0f ? CZWS.lk : 1.0f);             // position, aim, colour, strength, cone, shadow
        uint8_t *q = s + i * 0x70;
        memset(q, 0, 0x70);
        float *pos = (float *)(q + 0x10), *tgt = (float *)(q + 0x20), *col = (float *)(q + 0x30);
        czw_world(L[0] + m[0] * u, L[1] + m[1] * u, L[2] + m[2] * u, pos); pos[3] = 1.0f;
        czw_world(L[3] + m[0] * u, L[4] + m[1] * u, L[5] + m[2] * u, tgt); tgt[3] = 1.0f;
        col[0] = L[6]; col[1] = L[7]; col[2] = L[8];
        *(float *)(q + 0x40) = k * (1.0f + (P->lgain - 1.0f) * u);      // (the higher lamp still lights the table)
        *(float *)(q + 0x44) = 1.0f;
        *(float *)(q + 0x48) = L[10];
        *(float *)(q + 0x4c) = L[10] * 0.7f;
        *(uint32_t *)(q + 0x54) = L[11] > 0.5f;
        *(float *)(q + 0x64) = 0.1f;
        *(uint32_t *)(q + 0x00) = k > 0.0f;
    }
}

// the lamps on the way: the slots hold the characters' lights; each goes over to the bench's lamp of its slot (one that is off there or here
// only gets brighter or darker in its place)
static void czw_mix_lights(float m) {
    if (m <= 0.0f) return;
    uint8_t *s = czs_pm_slots(), A[3 * 0x70];
    if (!s) return;
    memcpy(A, s, sizeof A);
    czw_bench_lights();
    if (m >= 1.0f || !CZS.lights) return;
    for (int i = 0; i < 3; i++) {
        uint8_t *a = A + i * 0x70, *b = s + i * 0x70;
        const int ao = *(uint32_t *)a != 0, bo = *(uint32_t *)b != 0;
        const float ka = ao ? *(float *)(a + 0x40) : 0.0f, kb = bo ? *(float *)(b + 0x40) : 0.0f;
        if (ao && bo) {
            static const uint8_t off[] = {0x10, 0x14, 0x18, 0x20, 0x24, 0x28, 0x30, 0x34, 0x38, 0x48, 0x4c, 0x50};
            for (unsigned n = 0; n < sizeof off; n++) { float *p = (float *)(b + off[n]); const float v = *(float *)(a + off[n]); *p = v + (*p - v) * m; }
            if (m < 0.5f) *(uint32_t *)(b + 0x54) = *(uint32_t *)(a + 0x54);
        } else if (ao) memcpy(b, a, 0x70);
        *(float *)(b + 0x40) = ka + (kb - ka) * m;
    }
}

// ------------------------------------------------------------------ the guns of the tab bar (customize.c fills and scans the rest of the page)
static void czw_reset(void) { CZWS.bench = 0; CZWS.go = 0; CZWS.mix = 0; CZWS.made = 0; CZWS.h_tab = 1; }       // a visit begins
// the first gun the bar shows: the chosen one in the middle, except near the ends
static int czw_off(void) { const int o = cz_gun(CZ.cat) - CZW_NSLOT / 2, hi = CZW_NGUN - CZW_NSLOT; return o < 0 || hi < 0 ? 0 : o > hi ? hi : o; }
static int czw_more(int dir) { return dir < 0 ? czw_off() > 0 : czw_off() + CZW_NSLOT < CZW_NGUN; }
static int czw_bar_at(float cx, float cy) {
    if (g_pad_mode || cy < CZ_BAR_CY - 55.0f || cy >= CZ_BAR_CY + 55.0f) return -1;
    for (int i = 0; i < CZW_NSLOT && czw_off() + i < CZW_NGUN; i++) {
        const float x = CZW_BAR_X0 + (float)i * (CZW_BAR_CELL + CZW_BAR_GAP);
        if (cx >= x - CZW_BAR_GAP / 2.0f && cx < x + CZW_BAR_CELL + CZW_BAR_GAP / 2.0f) return CZ_NCAT + czw_off() + i;
    }
    return -1;
}
// the mode's own widgets, on and off (from cz_fill): the guns, < and >
static void czw_bar_fill(void) {
    const int wp = cz_wp();
    char p[64];
    for (int i = 0; i < CZW_NSLOT; i++) {
        const int g = czw_off() + i, on = wp && g < CZW_NGUN;
        snprintf(p, sizeof p, "anim-group.tabs.tabGn%d", i);
        ui_visible(p, on);
        if (!on) continue;
        ui_image(p, GM_GUN[g].icon);
        w_alpha(ui_w(p), CZ_NCAT + g == CZ.cat ? 1.0f : CZ_NCAT + g == CZ.hv_tab ? 0.6f : CZ_TAB_A_OFF);
    }
    ui_visible("anim-group.tabs.tabGnL", wp && czw_more(-1)); ui_visible("anim-group.tabs.tabGnR", wp && czw_more(1));
    if (wp) { w_alpha(ui_w("anim-group.tabs.tabGnL"), CZ.hv_q ? 1.0f : 0.7f); w_alpha(ui_w("anim-group.tabs.tabGnR"), CZ.hv_e ? 1.0f : 0.7f); }
}
