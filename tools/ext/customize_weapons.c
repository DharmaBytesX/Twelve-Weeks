// customize_weapons.c - CUSTOMIZE | WEAPONS (to1/customize-weapons): the workbench view.
// Widgets: tools/features/customize_weapons_widgets.py (the page) and customize_widgets.build_switch (the CHARACTER | WEAPONS switch in
// the header of both pages). Included by customize.c after customize_stage.c (uses CZ, CZS and the stage's camera and lights).
//
// The way in and back: TAB, pad View, or a click on the other name in the switch. The screen goes black, the page is pushed or popped and
// the stage changes under the black, then it lifts (czw_vis drives both pages' alpha: Gui2 draws over the fade). BACK / Esc is popped by
// the engine at once, so there the black starts with the pop.
// The stage: the two character models wait CZS_HIDE_Y over their places, the No Return workbench (t2r-hub-workbench) stands where the
// front model stood, the gun lies on it, the menu camera looks down at it and the three photo-mode lights shine on it. Drag / L2 / R2
// turns the gun, Z / R3 zooms. A chosen gun drops onto the table with a small bounce while the camera glides nearer or farther, so every
// gun fills the picture. The objects are made once per visit of CUSTOMIZE, moved out of sight when not shown, removed when the stage goes off
// (spawn-object / set-object-locator / kill-entity in the menu world: the same calls as the send-off birds, sendoff.c).
// The guns are real weapon objects made as the story workbench makes them (ss-workbench: spawn-weapon-process, then kill-entity): a weapon
// object hides the parts its default joint list names (suppressor, upgrade parts), a plain prop of the same actor draws them all. When the
// native gives nothing the plain prop is used.
// The bench and the gun actors come with the menu scene's actor list (tools/features/menu_scenes.py BENCH_ACTORS / BENCH_GUN_ACTORS); a
// gun whose actor is missing is logged and the bench stays empty.
// Tuning without a rebuild, t2r-cz-bench.txt (read when the view opens): "cam pitch fov k" (k = distance factor), "light k", "lamp x" (metres
// along the bench added to the lights), "far m" (farthest camera), "drop h" (metres a chosen gun falls, 0 = none),
// "bench y z" (metres added to the bench's height / depth), "proc 0" = the guns as plain props, "off 1" = no objects. t2r-no-customize-weapons.txt: no switch.
// A card shows its model on the bench and makes it the gun's model (click; up / down + EQUIP with keys or the pad): saved in the profile file,
// used from the next gun made in a match, told to the other players (gun_models.c).

// The guns and their models: gun_models.h GM_GUN. A model the menu scene has not loaded (a build without the paks) has no card. The actor names
// are the engine's: remap.txt of the game folder gives the pak (pistol-beretta = pistol-a-semi-auto, rifle-mpx5 = rifle-autorifle4,
// rifle-remington-bolt = rifle-rembrandt-bolt).
#define CZW_NGUN GM_NGUN
static int apply_bundle_proc(uint64_t pid, const char *bundle, uint64_t *ret);      // t2r-ext.c (upgsync)
#define CZW_BAR_X0 310.0f                    // = customize_weapons_widgets.py BAR_X0 / CELL / CELL_GAP / NSLOT
#define CZW_NSLOT 5                          // the bar shows this many of the guns
#define CZW_BAR_CELL 190.0f
#define CZW_BAR_GAP 22.0f
#define CZW_BENCH_ACTOR "t2r-hub-workbench"
#define CZW_TOP_Y 1.02f                      // the bench's table top over its origin; the model's x 0 .. 1.9, z -1.03 (wall side) .. 0.03
#define CZW_GUN_X 0.80f                      // (the lamp's reflection on the table then lies right of the gun, as in the story)
#define CZW_GUN_Z (-0.30f)
#define CZW_CX 0.95f                         // the bench's middle on the floor: it stands on the stage spot
#define CZW_CZ (-0.50f)
#define CZW_RAD 0.01745329f
#define CZW_NOBJ (GM_NGUN_C * GM_NMODEL)
#define CZW_HOLD_MS 450                      // black between the cut and the fade in (a first visit loads the bench's textures)

static struct {
    int up, quiet, closing, back_f;
    uint64_t enter_ms, key;
    int gun;                                     // kept between visits
    int model;                                   // the model shown (GM_GUN[gun].m)
    int hv_gun, hv_card, hv_q, hv_e, hv_l, hv_r, hv_pb;
    int h_l, h_r, h_u, h_d, h_sel, h_back, h_esc, h_pv, h_nx, h_q, h_e, h_z;
    uint64_t t_l, t_r, t_u, t_d;
    int n, list[GM_NMODEL];                      // the cards: models of this gun that are loaded
    int step;                                    // the fill writes a few transforms a frame
} CZW;
static struct {
    int bench;                                   // the stage shows the bench
    int h_tab, go;                               // the switch key's state; go: 1 to WEAPONS, -1 back (under the fade out)
    uint64_t t_go, show_at;                      // when the fade out began / when the page may fade in
    uint64_t b_obj, g_obj[CZW_NOBJ], g_part[CZW_NOBJ];      // per model: the object, when it gets its long barrel (0 = no / done)
    uint64_t g_rest[CZW_NOBJ];                   // a revolver: when its rest clip is played (0 = no / done)
    uint8_t g_bad[CZW_NOBJ], g_tries[CZW_NOBJ], b_bad;
    uint64_t t_place;                            // the locators were last sent
    int shown;                                   // the model (czw_oi) the locators were last sent for (-1 = all hidden)
    float yaw, drag_x, yaw_sent; int drag;
    float pitch, fov, k, light, by, bz, lamp, far_m, drop_h; int off, proc;
    float cd, cth, cz; double cam_s; int zoom;   // the camera's eased distance / tan of half its view / zoom, and when it last moved
    int drop_gun; uint64_t drop_wait; double drop_s; float h_sent;   // the gun that fell, when its fall may begin, when it began (0 = waits out of sight)
} CZWS = {.pitch = 68.5f, .fov = 39.6f, .k = 1.0f, .light = 1.0f, .by = -25.0f, .lamp = -0.12f, .far_m = 2.0f, .drop_h = 0.14f, .proc = 1, .shown = -1, .drop_gun = -1};

static int czw_oi(void) { return CZW.gun * GM_NMODEL + CZW.model; }
static const gm_model_t *czw_m(void) { return &GM_GUN[CZW.gun].m[CZW.model]; }
static int czw_enabled(void) { static int off = -1; if (off < 0) { FILE *f = exe_side_open("t2r-no-customize-weapons.txt", "r"); off = f != NULL; if (f) fclose(f); } return !off; }
static uint64_t czw_page_id(void) { static uint64_t id; if (!id) id = page_id("customize-weapons"); return id; }
static int czw_going(void) { return CZWS.go != 0; }
// how much of the page (CUSTOMIZE or WEAPONS) is drawn through a switch: 1 = all
static float czw_vis(uint64_t now) {
    if (CZWS.go) { float f = 1.0f - (float)(now - CZWS.t_go) / 160.0f; return f < 0.0f ? 0.0f : f; }
    if (!CZWS.show_at) return 1.0f;
    if (now < CZWS.show_at) return 0.0f;
    float f = (float)(now - CZWS.show_at) / 300.0f;
    if (f >= 1.0f) { CZWS.show_at = 0; return 1.0f; }
    return f;
}
// the switch's mouse areas: on the page that is open, the OTHER name (and the key box's side) is the button
static int czw_switch_over(int on_weapons) { return czw_enabled() && ui_mouse_over(on_weapons ? "anim-group.sw.swCHit" : "anim-group.sw.swWHit", 1); }
static void czw_switch_fill(void) {
    ui_text("anim-group.sw.swKt", g_pad_mode ? loc_tr("VIEW") : "TAB");
    ui_text("anim-group.sw.swCTx", loc_tr("CHARACTER"));
    ui_text("anim-group.sw.swWTx", loc_tr("WEAPONS"));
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
    fade_to_black(0.16f, 0.10f + CZW_HOLD_MS / 1000.0f, 0.35f);
    xlog("customize: switching to %s (%s)", dir > 0 ? "WEAPONS" : "CHARACTER", why);
}
static void czw_go_tick(uint64_t now) {
    if (!CZWS.go || now - CZWS.t_go < 190) return;
    uint64_t top = top_page();
    if (CZWS.go > 0 && top == cz_page_id()) { CZWS.bench = 1; CZWS.shown = -1; CZWS.yaw = 0; CZWS.cd = 0; CZWS.zoom = 0; CZWS.drop_gun = -1; push_page("to1/customize-weapons"); }
    else if (CZWS.go < 0 && top == czw_page_id()) { CZWS.bench = 0; CZW.closing = 1; pop_page(); }
    CZWS.show_at = now + CZW_HOLD_MS;
    CZWS.go = 0;
}

// ------------------------------------------------------------------ the bench on the stage (called by czs_tick)
static void czw_read_file(void) {
    FILE *f = exe_side_open("t2r-cz-bench.txt", "r");
    if (!f) return;
    char ln[96];
    while (fgets(ln, sizeof ln, f)) {
        char k[16]; float a = 0, b = 0, c = 0;
        int n = sscanf(ln, "%15s %f %f %f", k, &a, &b, &c);
        if (n == 4 && !strcmp(k, "cam")) { CZWS.pitch = a; CZWS.fov = b > 5.0f ? b : 39.6f; CZWS.k = c > 0.1f ? c : 1.0f; }
        else if (n >= 2 && !strcmp(k, "light")) CZWS.light = a;
        else if (n >= 2 && !strcmp(k, "lamp")) CZWS.lamp = a;
        else if (n >= 2 && !strcmp(k, "far") && a > 0.5f) CZWS.far_m = a;
        else if (n >= 2 && !strcmp(k, "drop") && a >= 0.0f && a < 1.0f) CZWS.drop_h = a;
        else if (n >= 3 && !strcmp(k, "bench")) { CZWS.by = a; CZWS.bz = b; }
        else if (n >= 2 && !strcmp(k, "proc")) CZWS.proc = a > 0.5f;
        else if (n >= 2 && !strcmp(k, "off")) CZWS.off = a > 0.5f;
    }
    fclose(f);
}
static int czw_bench_on(void) { return CZWS.bench; }
// a point of the bench's own frame in the world: the bench's middle stands on fp and its front (+z) faces the stage camera
static void czw_world(const float *fp, float yaw, float x, float y, float z, float *out) {
    const float s = sinf(yaw), c = cosf(yaw), dx = x - CZW_CX, dz = z - CZW_CZ + CZWS.bz;
    out[0] = fp[0] + dx * c + dz * s; out[1] = fp[1] + y + CZWS.by; out[2] = fp[2] - dx * s + dz * c;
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
            g_gm_force.sid = gm_sid(gi, mi); g_gm_force.tid = GetCurrentThreadId(); g_gm_force.until = GetTickCount64() + 1000; g_gm_force.w = a[0];
            uint64_t o = dc_call(fnv64("spawn-weapon-process"), 12, a);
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
#define CZW_NEAR 0.80f
static float czw_dist(float *th) {
    const float len = czw_m()->len;
    float d;
    *th = tanf(CZWS.fov * 0.5f * CZW_RAD);
    d = len / (1.2f * *th);
    if (d < CZW_NEAR) d = CZW_NEAR;
    if (d > CZWS.far_m) { d = CZWS.far_m; *th = len / (1.2f * d); }
    return d;
}
// 0 = a pistol's distance .. 1 = the farthest: long guns lie nearer the bench's middle and the lamp goes up and opens for them
static float czw_far(float d) { float u = (d - CZW_NEAR) / (CZWS.far_m - CZW_NEAR + 0.001f); return u < 0.0f ? 0.0f : u > 1.0f ? 1.0f : u; }
// where the gun's middle is, in the world
static void czw_gun_mid(const float *fp, float yaw, float u, float *out) { czw_world(fp, yaw, CZW_GUN_X + 0.10f * u, CZW_TOP_Y + czw_m()->half, CZW_GUN_Z - 0.06f * u, out); }
// the camera: the story workbench's upgrade view (gun laid on the table, logged in No Return: 68.5 degrees down, 39.6 across). The gun's
// length sets the distance, so each takes about the same part of the picture: CZW_NEAR for a pistol, far_m at most, past that a little
// wider. It eases there. The gun sits right of the list (0.30 of the half picture off the middle): the camera stands to its left, for a
// turn would roll the picture at this pitch. ZOOM goes CZW_ZOOM of the way in.
#define CZW_ZOOM 0.38f
static double czw_now_s(void) {
    static LARGE_INTEGER f; LARGE_INTEGER c;
    if (!f.QuadPart) QueryPerformanceFrequency(&f);
    QueryPerformanceCounter(&c);
    return (double)c.QuadPart / (double)f.QuadPart;
}
static void czw_bench_cam(const float *fp, float yaw, float *pose) {
    float mid[3], th, d = czw_dist(&th);
    const double s = czw_now_s();
    float dt = (float)(s - CZWS.cam_s);
    CZWS.cam_s = s;
    if (dt > 0.1f) dt = 0.1f;
    if (CZWS.cd <= 0.0f) { CZWS.cd = d; CZWS.cth = th; CZWS.cz = 0; }                        // the view opens: there at once
    const float e = 1.0f - expf(-dt / 0.16f);
    CZWS.cd += (d - CZWS.cd) * e; CZWS.cth += (th - CZWS.cth) * e; CZWS.cz += ((CZWS.zoom ? 1.0f : 0.0f) - CZWS.cz) * e;
    czw_gun_mid(fp, yaw, czw_far(CZWS.cd), mid);
    d = CZWS.cd * CZWS.k * (1.0f - CZW_ZOOM * CZWS.cz); th = CZWS.cth;
    const float p = CZWS.pitch * CZW_RAD, side = 0.30f * th * d;
    pose[0] = mid[0] + sinf(yaw) * d * cosf(p) - cosf(yaw) * side;
    pose[1] = mid[1] + d * sinf(p);
    pose[2] = mid[2] + cosf(yaw) * d * cosf(p) + sinf(yaw) * side;
    pose[3] = yaw / CZW_RAD + 180.0f;
    while (pose[3] > 180.0f) pose[3] -= 360.0f;
    pose[4] = CZWS.pitch; pose[5] = 2.0f * atanf(th) / CZW_RAD;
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
// every frame the bench is shown: the objects are made, the gun follows the list and the drag
static void czw_bench_tick(const float *fp, float yaw, uint64_t now) {
    if (CZWS.off) return;
    if (!CZWS.b_obj && !CZWS.b_bad) { CZWS.b_obj = czw_spawn(CZW_BENCH_ACTOR); CZWS.b_bad = !CZWS.b_obj; CZWS.shown = -1; }
    const int gi = czw_oi(); int fresh = 0;             // (the model's object)
    if (!CZWS.g_obj[gi] && !CZWS.g_bad[gi]) {
        CZWS.g_obj[gi] = czw_spawn_gun(fp, CZW.gun, CZW.model); CZWS.g_bad[gi] = !CZWS.g_obj[gi]; CZWS.shown = -1; CZWS.drop_gun = -1; fresh = 1;
        // the revolver's long barrel is a part given to the gun (FREE_BUNDLES); the short one goes without
        const int rev = !strcmp(GM_GUN[CZW.gun].weapon, "pistol-revolver-taurus");
        CZWS.g_part[gi] = rev && CZW.model == 0 ? now + 120 : 0;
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
    float cx, cy; int lb = game_focused() && (GetAsyncKeyState(VK_LBUTTON) & 0x8000) != 0, have = ui_cursor_canvas(&cx, &cy);
    if (lb && have && !czw_going()) {
        if (!CZWS.drag && cx > 1500.0f && cy > 450.0f && cy < 1900.0f) { CZWS.drag = 1; CZWS.drag_x = cx; }
        else if (CZWS.drag == 1) { CZWS.yaw += (cx - CZWS.drag_x) * 0.25f; CZWS.drag_x = cx; }
        else if (!CZWS.drag) CZWS.drag = 2;                           // pressed elsewhere: not a drag until it is let go
    } else CZWS.drag = 0;
    CZWS.yaw += pad_ui_turn();                    // (the right stick, L2 / R2)
    if (CZWS.yaw > 360.0f) CZWS.yaw -= 360.0f; else if (CZWS.yaw < -360.0f) CZWS.yaw += 360.0f;
    // the fall begins when the picture is there (a new object a moment later: it is drawn late)
    if (CZWS.drop_gun != gi) { CZWS.drop_gun = gi; CZWS.drop_s = 0; CZWS.drop_wait = now + (fresh ? 250 : 50); }
    if (CZWS.drop_s == 0 && now >= CZWS.drop_wait && (!CZWS.show_at || now >= CZWS.show_at + 200)) CZWS.drop_s = czw_now_s();
    int over = 0;                                                     // (lying still: h stays 0, nothing more is sent)
    const float h = CZWS.drop_s == 0 ? CZS_HIDE_Y : czw_drop((float)(czw_now_s() - CZWS.drop_s), &over);
    const int moved = CZWS.shown != gi || CZWS.yaw != CZWS.yaw_sent || h != CZWS.h_sent;
    if (!moved && now - CZWS.t_place < 500) return;                   // (sent again twice a second: a fresh object takes its place late)
    const uint64_t t = CZWS.t_place; CZWS.t_place = now;
    if (CZWS.shown != gi || now - t >= 400) {
        float p[3]; czw_world(fp, yaw, 0, 0, 0, p);
        const float q[4] = {0, sinf(yaw * 0.5f), 0, cosf(yaw * 0.5f)};
        if (CZWS.b_obj) czw_put(CZWS.b_obj, p, q);
        for (int i = 0; i < CZW_NOBJ; i++)
            if (i != gi && CZWS.g_obj[i]) { float h[3] = {fp[0], fp[1] + CZS_HIDE_Y + 2.0f * (float)i, fp[2]}; const float q0[4] = {0, 0, 0, 1}; czw_put(CZWS.g_obj[i], h, q0); }
    }
    if (CZWS.g_obj[gi]) {
        // lying on its side: rolled -90 degrees about the barrel (its top away from the camera), the muzzle to the right and a little away (the story's lying pistol: 22 degrees;
        // a long gun 12, clear of the tray at the back)
        // (a bow: its limbs, the model's y, take the muzzle's place: turned a quarter)
        const gm_model_t *g = czw_m();
        const int bow = (g->flags & GMF_BOW) != 0;
        float th;
        const float u = czw_far(czw_dist(&th)), y = yaw + (112.0f - 10.0f * u + CZWS.yaw + (bow ? 90.0f : 0.0f)) * CZW_RAD;
        const float qy[4] = {0, sinf(y * 0.5f), 0, cosf(y * 0.5f)}, qr[4] = {0, 0, -0.70710678f, 0.70710678f};
        float q[4], mid[3], o[3]; const float c[3] = {0, g->yc, g->zc};
        czw_qmul(qy, qr, q);
        // in the air the muzzle points up a little: never so much that the other end is under the table
        float a = h >= CZS_HIDE_Y || bow ? 0.0f : 1.4f * h / g->len;
        if (a > 0.16f) a = 0.16f;
        if (a > 0.0f) {
            const float qt[4] = {-cosf(y) * sinf(a * 0.5f), 0, sinf(y) * sinf(a * 0.5f), cosf(a * 0.5f)};
            float q1[4]; czw_qmul(qt, q, q1); memcpy(q, q1, sizeof q);
        }
        czw_rot(q, c, o); czw_gun_mid(fp, yaw, u, mid);
        const float p[3] = {mid[0] - o[0], mid[1] - o[1] + h, mid[2] - o[2]};
        czw_put(CZWS.g_obj[gi], p, q);
    }
    CZWS.shown = gi; CZWS.yaw_sent = CZWS.yaw; CZWS.h_sent = h;
}
// the bench is not shown: its objects wait over the stage (a visit's first switch made them)
static void czw_bench_hide(const float *fp) {
    if (CZWS.shown < 0) return;
    const float q0[4] = {0, 0, 0, 1};
    float h[3] = {fp[0], fp[1] + CZS_HIDE_Y + 20.0f, fp[2]};
    if (CZWS.b_obj) czw_put(CZWS.b_obj, h, q0);
    for (int i = 0; i < CZW_NOBJ; i++) if (CZWS.g_obj[i]) { h[1] += 2.0f; czw_put(CZWS.g_obj[i], h, q0); }
    CZWS.shown = -1; CZWS.drag = 0; CZWS.drop_gun = -1; CZWS.cd = 0;
}
// the stage went off (the page left, a match found, another scene): the objects are removed
static void czw_bench_drop(void) {
    int n = 0;
    if (CZWS.b_obj) { uint64_t o = CZWS.b_obj; if (live_proc(o)) { dc_call(fnv64("kill-entity"), 1, &o); n++; } }
    for (int i = 0; i < CZW_NOBJ; i++) if (CZWS.g_obj[i]) { uint64_t o = CZWS.g_obj[i]; if (live_proc(o)) { dc_call(fnv64("kill-entity"), 1, &o); n++; } }
    if (n) xlog("customize: bench: %d object(s) removed", n);
    memset(CZWS.g_rest, 0, sizeof CZWS.g_rest);
    CZWS.b_obj = 0; memset(CZWS.g_obj, 0, sizeof CZWS.g_obj); memset(CZWS.g_bad, 0, sizeof CZWS.g_bad); CZWS.b_bad = 0;
    CZWS.bench = 0; CZWS.shown = -1; CZWS.drag = 0; CZWS.drop_gun = -1; CZWS.cd = 0;
}
// the story workbench's lights in the three photo-mode slots: position, colour, aim and cone of rt-workbench-c-1 / -a-1 / -b-1 (light level
// workbench-lights-a; its 4th, char-bounce, is for the character's face), moved along the bench by lamp: the bright spot stays by the gun. Same frame: the bench model is the story's, same corners.
// Strength: their 0.9 : 2 : 1, times 0.8 (photo mode's unit is another one: "light k" tunes it).
static void czw_bench_lights(const float *fp, float yaw) {
    static const struct { float x, y, z, dx, dy, dz, r, g, b, i, cone; } L[3] = {
        {0.79f, 1.95f, -0.13f, 0.46f, -0.87f, 0.17f, 0.44f, 0.55f, 0.71f, 0.72f, 80.0f},
        {1.22f, 1.97f, -0.46f, -0.14f, -0.97f, 0.19f, 0.67f, 0.57f, 0.47f, 1.60f, 65.0f},
        {1.22f, 1.97f, -0.46f, -0.14f, -0.97f, 0.19f, 0.77f, 0.54f, 0.35f, 0.80f, 70.0f}};
    if (!CZS.lights) { czs_lights_off(); return; }
    uint8_t *s = czs_pm_slots();
    if (!s) return;
    if (!CZS.lit) { if (!czs_pm_gate(1)) { CZS.lights = 0; return; } CZS.lit = 1; }
    // the Seraphite menu scene is a night: its exposure shows the same lamps far brighter (seen in game: at 0.3 the table was burnt out,
    // at 0.2 it was still brighter than on the WLF side). Not the CHARACTER page's light setting: that one is for the models
    const float lk = CZWS.light * (g_ms_cur == 2 ? 0.15f : 1.0f);
    const float u = CZWS.cd > 0.0f ? czw_far(CZWS.cd) : 0.0f, lx = CZWS.lamp + 0.10f * u, ly = 0.55f * u, lz = -0.06f * u;
    for (int i = 0; i < 3; i++) {
        uint8_t *q = s + i * 0x70;
        memset(q, 0, 0x70);
        float *pos = (float *)(q + 0x10), *tgt = (float *)(q + 0x20), *col = (float *)(q + 0x30);
        czw_world(fp, yaw, L[i].x + lx, L[i].y + ly, L[i].z + lz, pos); pos[3] = 1.0f;
        czw_world(fp, yaw, L[i].x + lx + L[i].dx, L[i].y + ly + L[i].dy, L[i].z + lz + L[i].dz, tgt); tgt[3] = 1.0f;
        col[0] = L[i].r; col[1] = L[i].g; col[2] = L[i].b;
        *(float *)(q + 0x40) = L[i].i * lk * (1.0f + 0.6f * u);          // (the higher lamp still lights the table; 1.1 was too bright)
        *(float *)(q + 0x44) = 1.0f;
        *(float *)(q + 0x48) = L[i].cone;
        *(float *)(q + 0x4c) = L[i].cone * 0.7f;
        *(uint32_t *)(q + 0x54) = i == 1;
        *(float *)(q + 0x64) = 0.1f;
        *(uint32_t *)(q + 0x00) = L[i].i * lk > 0.0f;
    }
}

// ------------------------------------------------------------------ the page
static void czw_card_xy(int i, float *x, float *y) { *x = CZ_X0 + (float)(i % 3) * (CZ_CARD_W + CZ_GAP); *y = CZ_GRID_Y + (float)(i / 3) * (CZ_CARD_H + CZ_GAP); }
// the cards: the models of this gun the menu scene has; the shown one is always one of them
static void czw_list(int pick_too) {
    const int g = CZW.gun; int at = -1;
    CZW.n = 0;
    for (int m = 0; m < GM_GUN[g].n; m++) if (gm_model_loaded(g, m)) CZW.list[CZW.n++] = m;
    if (pick_too) CZW.model = g_cz.gun[g] < GM_GUN[g].n ? g_cz.gun[g] : 0;
    for (int i = 0; i < CZW.n; i++) if (CZW.list[i] == CZW.model) at = i;
    if (at < 0) CZW.model = 0;
}
// the first gun the bar shows: the chosen one in the middle, except near the ends
static int czw_off(void) { const int o = CZW.gun - CZW_NSLOT / 2, hi = CZW_NGUN - CZW_NSLOT; return o < 0 || hi < 0 ? 0 : o > hi ? hi : o; }
static int czw_more(int dir) { return dir < 0 ? czw_off() > 0 : czw_off() + CZW_NSLOT < CZW_NGUN; }
static void czw_scan(void) {
    float cx, cy;
    CZW.hv_gun = CZW.hv_card = -1; CZW.hv_q = CZW.hv_e = CZW.hv_l = CZW.hv_r = 0;
    CZW.hv_pb = nr_prompt_hover();
    if (g_pad_mode || !ui_cursor_canvas(&cx, &cy)) return;
    if (cy >= CZ_BAR_CY - 60.0f && cy < CZ_BAR_CY + 60.0f)
        for (int i = 0; i < CZW_NSLOT && czw_off() + i < CZW_NGUN; i++) { float x = CZW_BAR_X0 + (float)i * (CZW_BAR_CELL + CZW_BAR_GAP); if (cx >= x && cx < x + CZW_BAR_CELL) CZW.hv_gun = czw_off() + i; }
    for (int i = 0; i < CZW.n; i++) { float x, y; czw_card_xy(i, &x, &y); if (cx >= x && cx < x + CZ_CARD_W && cy >= y && cy < y + CZ_CARD_H) CZW.hv_card = i; }
    CZW.hv_l = czw_more(-1) && ui_mouse_over("anim-group.guns.gnLHit", 1);
    CZW.hv_r = czw_more(1) && ui_mouse_over("anim-group.guns.gnRHit", 1);
    CZW.hv_q = CZW.hv_l || ui_mouse_over("anim-group.guns.gnQHit", 1);
    CZW.hv_e = CZW.hv_r || ui_mouse_over("anim-group.guns.gnEHit", 1);
}
static int czw_click_hit(void) {
    if (!CZW.up || CZW.quiet || czw_going()) return 0;
    czw_scan();
    return CZW.hv_gun >= 0 || CZW.hv_card >= 0 || CZW.hv_q || CZW.hv_e || CZW.hv_pb >= 0 || czw_switch_over(1);
}
static void czw_set_gun(int i, const char *why) {
    i = (i + CZW_NGUN) % CZW_NGUN;
    if (i == CZW.gun) return;
    CZW.gun = i; CZWS.yaw = 0; CZWS.drop_gun = -1; CZW.key = 0;
    czw_list(1);
    ui_sfx("sfx-cycle");
    xlog("customize: weapons - %s, %s (%s)", GM_GUN[i].name, czw_m()->label, why);
}
static void czw_set_model(int at, const char *why) {          // at: the card
    if (at < 0 || at >= CZW.n || CZW.list[at] == CZW.model) return;
    CZW.model = CZW.list[at]; CZWS.drop_gun = -1; CZW.key = 0;
    ui_sfx("sfx-cycle");
    xlog("customize: weapons - %s shows %s (%s)", GM_GUN[CZW.gun].name, czw_m()->label, why);
}
static void czw_equip(const char *why) {
    if (g_cz.gun[CZW.gun] == CZW.model) return;
    g_cz.gun[CZW.gun] = (uint8_t)CZW.model; CZW.key = 0;
    cz_save();
    gm_changed();
    ui_sfx("sfx-select");
    xlog("customize: weapons - %s = %s (%s; from the next gun of a match)", GM_GUN[CZW.gun].weapon, czw_m()->key, why);
}
static void czw_fill(void) {
    const int eq = g_cz.gun[CZW.gun];
    uint64_t key = 1u + (uint64_t)CZW.gun + ((uint64_t)(CZW.hv_gun + 1) << 8) + ((uint64_t)g_pad_mode << 16) + ((uint64_t)CZWS.zoom << 18) + ((uint64_t)CZW.model << 20) +
                   ((uint64_t)eq << 24) + ((uint64_t)CZW.n << 28) + ((uint64_t)CZW.hv_l << 62) + ((uint64_t)CZW.hv_r << 63) + ((uint64_t)(uint32_t)(g_loc_cur + 1) << 32);
    if (key == CZW.key) return;
    CZW.key = key;
    char p[64];
    for (int i = 0; i < CZW_NSLOT; i++) {
        const int g = czw_off() + i;
        snprintf(p, sizeof p, "anim-group.guns.gn%d", i);
        ui_visible(p, g < CZW_NGUN);
        if (g >= CZW_NGUN) continue;
        ui_image(p, GM_GUN[g].icon);
        w_alpha(ui_w(p), g == CZW.gun ? 1.0f : g == CZW.hv_gun ? 0.6f : CZ_TAB_A_OFF);
    }
    ui_visible("anim-group.guns.gnL", czw_more(-1)); w_alpha(ui_w("anim-group.guns.gnL"), CZW.hv_l ? 1.0f : 0.7f);
    ui_visible("anim-group.guns.gnR", czw_more(1)); w_alpha(ui_w("anim-group.guns.gnR"), CZW.hv_r ? 1.0f : 0.7f);
    ui_text("anim-group.title", loc_tr("CUSTOMIZE"));
    ui_text("anim-group.titleSub", loc_tr("WEAPONS"));
    ui_text("anim-group.drag", loc_tr(g_pad_mode ? "RIGHT STICK  TURN" : "DRAG TO TURN"));
    ui_text("anim-group.gnName", loc_tr(GM_GUN[CZW.gun].name));
    for (int i = 0; i < GM_NMODEL; i++) {
        const gm_model_t *m = i < CZW.n ? &GM_GUN[CZW.gun].m[CZW.list[i]] : NULL;
        snprintf(p, sizeof p, "anim-group.cd%d", i); ui_visible(p, m != NULL);
        if (!m) continue;
        snprintf(p, sizeof p, "anim-group.cd%d.cdPic%d", i, i);
        char pic[96]; snprintf(pic, sizeof pic, GM_IC "czw-%s-%s.png", GM_GUN[CZW.gun].weapon, m->key); ui_image(p, pic);
        snprintf(p, sizeof p, "anim-group.cd%d.cdNm%d", i, i); ui_text(p, loc_tr(m->label));
        snprintf(p, sizeof p, "anim-group.cd%d.cdTop%d", i, i); ui_visible(p, CZW.list[i] == CZW.model);
        snprintf(p, sizeof p, "anim-group.cd%d.cdBot%d", i, i); ui_visible(p, CZW.list[i] == CZW.model);
        snprintf(p, sizeof p, "anim-group.cd%d.cdEq%d", i, i); ui_visible(p, CZW.list[i] == eq);
    }
    czw_switch_fill();
    const nr_prompt_t pr[3] = {{"menu:select", "menu:select", loc_tr("EQUIP"), CZW.model != eq}, {"Z", "R3", loc_tr(CZWS.zoom ? "ZOOM OUT" : "ZOOM IN"), 1}, {"menu:back", NULL, loc_tr("BACK"), 1}};
    nr_prompts(pr, 3);
}
static void czw_enter(void) {
    const int g = CZW.gun;
    memset(&CZW, 0, sizeof CZW);
    CZW.gun = g;
    cz_load();
    czw_list(1);
    CZW.up = 1; CZW.enter_ms = GetTickCount64();
    CZW.h_l = CZW.h_r = CZW.h_u = CZW.h_d = CZW.h_sel = CZW.h_back = CZW.h_esc = CZW.h_pv = CZW.h_nx = CZW.h_q = CZW.h_e = CZW.h_z = 1;       // held on arrival = not a press
    CZW.t_l = CZW.t_r = CZW.t_u = CZW.t_d = ~0ULL;
    CZWS.h_tab = 1;
    czw_read_file();
    w_alpha(ui_w("anim-group"), 0.0f);
    xlog("customize: weapons page up (%s, %d of %d models in this scene)", GM_GUN[CZW.gun].name, CZW.n, GM_GUN[CZW.gun].n);
}
static void czw_close(const char *how) {
    if (CZW.closing || CZW.quiet) return;
    xlog("customize: weapons back (%s)", how);
    CZW.quiet = 1;
    CZW.back_f = g_frame ? (int)g_frame : 1;              // (menu-back pops the page in the engine; judged 6 frames later, as CHALLENGES)
    CZWS.show_at = GetTickCount64() + CZW_HOLD_MS;
    fade_to_black(0.0f, CZW_HOLD_MS / 1000.0f, 0.35f);
    w_alpha(ui_w("anim-group"), 0.0f);
}
// the page is left, whoever popped it: the characters come back
static void czw_left(uint64_t top) {
    if (CZWS.bench && !CZWS.show_at) { fade_to_black(0.0f, CZW_HOLD_MS / 1000.0f, 0.35f); CZWS.show_at = GetTickCount64() + CZW_HOLD_MS; }
    CZW.up = 0; CZWS.bench = 0; CZWS.h_tab = 1;
    xlog("customize: weapons page left (top now %s)", page_name(top));
}
static void czw_tick(void) {
    if (!CZW.up) czw_enter();
    if (CZW.closing) return;
    uint64_t now = GetTickCount64();
    int left = gu_rep(&CZW.h_l, &CZW.t_l, fnv64("menu-left")), right = gu_rep(&CZW.h_r, &CZW.t_r, fnv64("menu-right"));
    int up = gu_rep(&CZW.h_u, &CZW.t_u, fnv64("menu-up")), down = gu_rep(&CZW.h_d, &CZW.t_d, fnv64("menu-down"));
    int sel = menu_edge(0x6695c5b7921bb5ddULL /* menu-select */, &CZW.h_sel);
    int back = menu_edge(fnv64("menu-back"), &CZW.h_back);
    int esc_now = game_focused() && (GetAsyncKeyState(VK_ESCAPE) & 0x8000) != 0, esc = esc_now && !CZW.h_esc;
    CZW.h_esc = esc_now;
    int kq = game_focused() && (GetAsyncKeyState('Q') & 0x8000) != 0, ke = game_focused() && (GetAsyncKeyState('E') & 0x8000) != 0;
    static int own_pv, own_nx;
    int tab_l = tab_edge_kc(kq, &CZW.h_q, "menu-prev-tab", &CZW.h_pv, &own_pv), tab_r = tab_edge_kc(ke, &CZW.h_e, "menu-next-tab", &CZW.h_nx, &own_nx);
    int z_now = game_focused() && (GetAsyncKeyState('Z') & 0x8000) != 0;
    { WORD pb = 0; BYTE l, r; SHORT x, y; if (pad_ui(&pb, &l, &r, &x, &y) && (pb & 0x0080) && !(pb & 0x0040)) z_now = 1; }      // R3 (with L3: the dev freecam)
    int zm = z_now && !CZW.h_z;
    CZW.h_z = z_now;
    int sw = czw_switch_key();
    czw_scan();
    int click = g_click_edge, at = 0;
    for (int i = 0; i < CZW.n; i++) if (CZW.list[i] == CZW.model) at = i;
    if (!CZW.quiet && !czw_going()) {
        if (back || esc || (click && CZW.hv_pb == 2)) czw_close(esc ? "Esc" : back ? "menu-back" : "BACK clicked");
        else if (sw || (click && czw_switch_over(1))) czw_go(-1, sw ? "TAB / View" : "CHARACTER clicked");
        else if (zm || (click && CZW.hv_pb == 1)) { CZWS.zoom = !CZWS.zoom; ui_sfx("sfx-select"); }
        else if (tab_l || left || (click && CZW.hv_q)) czw_set_gun(CZW.gun - 1, "previous");
        else if (tab_r || right || (click && CZW.hv_e)) czw_set_gun(CZW.gun + 1, "next");
        else if (click && CZW.hv_gun >= 0) czw_set_gun(CZW.hv_gun, "clicked");
        else if (click && CZW.hv_card >= 0) { czw_set_model(CZW.hv_card, "clicked"); czw_equip("clicked"); }
        else if (up || down) czw_set_model(at + (down ? 1 : -1), down ? "down" : "up");
        else if ((sel && !click) || (click && CZW.hv_pb == 0)) czw_equip(sel ? "menu-select" : "EQUIP clicked");
    }
    if (CZW.back_f && g_frame >= (uint64_t)CZW.back_f + 6) {
        CZW.back_f = 0;
        if (top_page() == czw_page_id() && !CZW.closing) { pop_page(); CZW.closing = 1; xlog("customize: weapons closed"); return; }
    }
    if (CZW.quiet) return;
    czw_fill();
    {
        float f = czw_vis(now);
        static int lq = -1; int q = (int)(f * 24.0f + 0.5f);
        if (now - CZW.enter_ms < 40) lq = -1;
        if (q != lq) { lq = q; w_alpha(ui_w("anim-group"), (float)q / 24.0f); }
    }
}
