// customize_weapons.c - CUSTOMIZE | WEAPONS (to1/customize-weapons): the workbench view.
// Widgets: tools/features/customize_weapons_widgets.py (the page) and customize_widgets.build_switch (the CHARACTER | WEAPONS switch in
// the header of both pages). Included by customize.c after customize_stage.c (uses CZ, CZS and the stage's camera and lights).
//
// The way in and back: TAB, pad View, or a click on the other name in the switch. The screen goes black, the page is pushed or popped and
// the stage changes under the black, then it lifts (czw_vis drives both pages' alpha: Gui2 draws over the fade). BACK / Esc is popped by
// the engine at once, so there the black starts with the pop.
// The stage: the two character models wait CZS_HIDE_Y over their places, the No Return workbench (t2r-hub-workbench) stands where the
// front model stood, the gun lies on it, the menu camera looks down at it and the three photo-mode lights shine on it. Drag / L2 / R2
// turns the gun. The objects are made once per visit of CUSTOMIZE, moved out of sight when not shown, removed when the stage goes off
// (spawn-object / set-object-locator / kill-entity in the menu world: the same calls as the send-off birds, sendoff.c).
// The guns are real weapon objects made as the story workbench makes them (ss-workbench: spawn-weapon-process, then kill-entity): a weapon
// object hides the parts its default joint list names (suppressor, upgrade parts), a plain prop of the same actor draws them all. When the
// native gives nothing the plain prop is used.
// The bench and the gun actors come with the menu scene's actor list (tools/features/menu_scenes.py BENCH_ACTORS / BENCH_GUN_ACTORS); a
// gun whose actor is missing is logged and the bench stays empty.
// Tuning without a rebuild, t2r-cz-bench.txt (read when the view opens): "cam pitch fov k" (k = distance factor), "light k",
// "bench y z" (metres added to the bench's height / depth), "proc 0" = the guns as plain props, "off 1" = no objects. t2r-no-customize-weapons.txt: no switch.
// This page only shows guns: there is one model per gun (STANDARD) and nothing here changes a match.

typedef struct { const char *weapon, *name, *icon, *actor; float yc, zc, len, half; } czw_gun_t;
// the model's own frame: z forward (muzzle), y up, x thin. yc / zc = its middle, len = its length, half = half its thickness
// (measured from the LOD 0 meshes of the eight paks without the suppressor, which the gun's default joint list hides). The actor names
// are the engine's: remap.txt of the game folder gives the pak (pistol-beretta = pistol-a-semi-auto, rifle-mpx5 = rifle-autorifle4,
// rifle-remington-bolt = rifle-rembrandt-bolt).
static const czw_gun_t CZW_GUN[] = {
    {"pistol-beretta", "9MM PISTOL", "streaming/t2r/icons/colt.png", "pistol-beretta", 0.016f, 0.060f, 0.216f, 0.019f},
    {"pistol-cz75-enforcer", "ENFORCER", "streaming/t2r/icons/cz75.png", "pistol-deagle-mp", 0.018f, 0.085f, 0.297f, 0.023f},
    {"rifle-m14-semi", "SEMI-AUTO RIFLE", "streaming/t2r/icons/m14.png", "rifle-m14-dark", 0.021f, 0.233f, 1.051f, 0.028f},
    {"rifle-mpx5", "FULL-AUTO RIFLE", "hud/weapons/guns/rifle-mpx5/mpx5.png", "rifle-mpx5", -0.002f, 0.197f, 0.632f, 0.035f},
    {"rifle-burst", "BURST RIFLE", "streaming/t2r/icons/burst-rifle.png", "rifle-brst", 0.043f, 0.146f, 0.820f, 0.033f},
    {"rifle-remington-bolt", "HUNTING RIFLE", "hud/weapons/guns/rifle-remington-bolt/remington-bolt.png", "rifle-remington-bolt", 0.047f, 0.243f, 1.092f, 0.049f},
    {"rifle-frontier", "FRONTIER RIFLE", "streaming/t2r/icons/frontier.png", "rifle-marlin-lever", 0.000f, 0.217f, 1.036f, 0.026f},
    {"shotgun-tactical", "TACTICAL SHOTGUN", "streaming/t2r/icons/tac-shotgun.png", "shotgun-pump-stock-black", 0.003f, 0.198f, 0.967f, 0.028f},
};
#define CZW_NGUN ((int)(sizeof CZW_GUN / sizeof *CZW_GUN))
#define CZW_BAR_X0 250.0f                    // = customize_weapons_widgets.py BAR_X0 / CELL / CELL_GAP
#define CZW_BAR_CELL 190.0f
#define CZW_BAR_GAP 22.0f
#define CZW_BENCH_ACTOR "t2r-hub-workbench"
#define CZW_TOP_Y 1.02f                      // the bench's table top over its origin; the model's x 0 .. 1.9, z -1.03 (wall side) .. 0.03
#define CZW_GUN_X 0.95f
#define CZW_GUN_Z (-0.30f)
#define CZW_CX 0.95f                         // the bench's middle on the floor: it stands on the stage spot
#define CZW_CZ (-0.50f)
#define CZW_RAD 0.01745329f
#define CZW_HOLD_MS 450                      // black between the cut and the fade in (a first visit loads the bench's textures)

static struct {
    int up, quiet, closing, back_f;
    uint64_t enter_ms, key;
    int gun;                                     // kept between visits
    int hv_gun, hv_q, hv_e, hv_pb;
    int h_l, h_r, h_back, h_esc, h_pv, h_nx, h_q, h_e;
    uint64_t t_l, t_r;
    int step;                                    // the fill writes a few transforms a frame
} CZW;
static struct {
    int bench;                                   // the stage shows the bench
    int h_tab, go;                               // the switch key's state; go: 1 to WEAPONS, -1 back (under the fade out)
    uint64_t t_go, show_at;                      // when the fade out began / when the page may fade in
    uint64_t b_obj, g_obj[CZW_NGUN];
    uint8_t g_bad[CZW_NGUN], b_bad;
    uint64_t t_place;                            // the locators were last sent
    int shown;                                   // the gun the locators were last sent for (-1 = all hidden)
    float yaw, drag_x, yaw_sent; int drag;
    float pitch, fov, k, light, by, bz; int off, proc;
} CZWS = {.pitch = 42.0f, .fov = 50.0f, .k = 1.0f, .light = 1.0f, .proc = 1, .shown = -1};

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
    if (pad_state(&pb, &l, &r, &x, &y) && (pb & 0x0020)) now = 1;                                                       // View / touchpad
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
    if (CZWS.go > 0 && top == cz_page_id()) { CZWS.bench = 1; CZWS.shown = -1; CZWS.yaw = 0; push_page("to1/customize-weapons"); }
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
        if (n == 4 && !strcmp(k, "cam")) { CZWS.pitch = a; CZWS.fov = b > 5.0f ? b : 50.0f; CZWS.k = c > 0.1f ? c : 1.0f; }
        else if (n >= 2 && !strcmp(k, "light")) CZWS.light = a;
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
// the story workbench's own call: (weapon, locator, 1 ammo, 1, 1, name, 1, 0, no bundles). It is made out of sight: over the stage
static uint64_t czw_spawn_gun(const float *fp, int gi) {
    if (CZWS.proc) {
        static __attribute__((aligned(16))) float tp[4], tq[4] = {0, 0, 0, 1};
        tp[0] = fp[0]; tp[1] = fp[1] + CZS_HIDE_Y + 2.0f * (float)gi; tp[2] = fp[2]; tp[3] = 1.0f;
        uint64_t la[5] = {(uint64_t)tp, (uint64_t)tq, 0, 0, 0};
        uint64_t bf = dc_call(0x871ec52cc86b7427ULL /* alloc-bound-frame */, 5, la);
        if (bf && bf != ~0ULL) {
            uint64_t a[12] = {fnv64(CZW_GUN[gi].weapon), bf, 1, 1, 1, (uint64_t)"customize-bench-gun", 1, 0, 0, 0, 0, 0};
            uint64_t o = dc_call(fnv64("spawn-weapon-process"), 12, a);
            xlog("customize: bench: spawn-weapon-process %s -> %llx", CZW_GUN[gi].weapon, (unsigned long long)o);
            if (o && o != ~0ULL) return o;
        }
    }
    return czw_spawn(CZW_GUN[gi].actor);
}
// where the gun's middle is, in the world
static void czw_gun_mid(const float *fp, float yaw, float *out) { czw_world(fp, yaw, CZW_GUN_X, CZW_TOP_Y + CZW_GUN[CZW.gun].half, CZW_GUN_Z, out); }
// the camera: in front of the bench, looking down at the gun, which sits right of the list (a third of the half picture off the middle)
static void czw_bench_cam(const float *fp, float yaw, float *pose) {
    const czw_gun_t *g = &CZW_GUN[CZW.gun];
    float mid[3]; czw_gun_mid(fp, yaw, mid);
    const float th = tanf(CZWS.fov * 0.5f * CZW_RAD);
    float d = g->len / (1.06f * th) * CZWS.k;                        // the gun takes about half of the picture's width
    if (d < 0.62f) d = 0.62f;
    const float p = CZWS.pitch * CZW_RAD, off = atanf(0.30f * th);
    pose[0] = mid[0] + sinf(yaw) * d * cosf(p); pose[1] = mid[1] + d * sinf(p); pose[2] = mid[2] + cosf(yaw) * d * cosf(p);
    pose[3] = yaw / CZW_RAD + 180.0f + off / CZW_RAD;              // (a smaller yaw is to the right: turned left, the gun moves right)
    while (pose[3] > 180.0f) pose[3] -= 360.0f;
    pose[4] = CZWS.pitch; pose[5] = CZWS.fov;
}
// every frame the bench is shown: the objects are made, the gun follows the list and the drag
static void czw_bench_tick(const float *fp, float yaw, uint64_t now) {
    if (CZWS.off) return;
    if (!CZWS.b_obj && !CZWS.b_bad) { CZWS.b_obj = czw_spawn(CZW_BENCH_ACTOR); CZWS.b_bad = !CZWS.b_obj; CZWS.shown = -1; }
    const int gi = CZW.gun;
    if (!CZWS.g_obj[gi] && !CZWS.g_bad[gi]) { CZWS.g_obj[gi] = czw_spawn_gun(fp, gi); CZWS.g_bad[gi] = !CZWS.g_obj[gi]; CZWS.shown = -1; }
    float cx, cy; int lb = game_focused() && (GetAsyncKeyState(VK_LBUTTON) & 0x8000) != 0, have = ui_cursor_canvas(&cx, &cy);
    if (lb && have && !czw_going()) {
        if (!CZWS.drag && cx > 1500.0f && cy > 450.0f && cy < 1900.0f) { CZWS.drag = 1; CZWS.drag_x = cx; }
        else if (CZWS.drag == 1) { CZWS.yaw += (cx - CZWS.drag_x) * 0.25f; CZWS.drag_x = cx; }
        else if (!CZWS.drag) CZWS.drag = 2;                           // pressed elsewhere: not a drag until it is let go
    } else CZWS.drag = 0;
    { WORD pb = 0; BYTE l = 0, r = 0; SHORT lx, ly; if (pad_state(&pb, &l, &r, &lx, &ly)) CZWS.yaw += ((float)r - (float)l) / 255.0f * 3.0f; }
    if (CZWS.yaw > 360.0f) CZWS.yaw -= 360.0f; else if (CZWS.yaw < -360.0f) CZWS.yaw += 360.0f;
    const int moved = CZWS.shown != gi || CZWS.yaw != CZWS.yaw_sent;
    if (!moved && now - CZWS.t_place < 500) return;                   // (sent again twice a second: a fresh object takes its place late)
    const uint64_t t = CZWS.t_place; CZWS.t_place = now;
    if (CZWS.shown != gi || now - t >= 400) {
        float p[3]; czw_world(fp, yaw, 0, 0, 0, p);
        const float q[4] = {0, sinf(yaw * 0.5f), 0, cosf(yaw * 0.5f)};
        if (CZWS.b_obj) czw_put(CZWS.b_obj, p, q);
        for (int i = 0; i < CZW_NGUN; i++)
            if (i != gi && CZWS.g_obj[i]) { float h[3] = {fp[0], fp[1] + CZS_HIDE_Y + 2.0f * (float)i, fp[2]}; const float q0[4] = {0, 0, 0, 1}; czw_put(CZWS.g_obj[i], h, q0); }
    }
    if (CZWS.g_obj[gi]) {
        // lying on its side: rolled -90 degrees about the barrel (its top away from the camera), the muzzle to the right and a little away
        const czw_gun_t *g = &CZW_GUN[gi];
        const float y = yaw + (110.0f + CZWS.yaw) * CZW_RAD;
        const float qy[4] = {0, sinf(y * 0.5f), 0, cosf(y * 0.5f)}, qr[4] = {0, 0, -0.70710678f, 0.70710678f};
        float q[4], mid[3], o[3]; const float c[3] = {0, g->yc, g->zc};
        czw_qmul(qy, qr, q); czw_rot(q, c, o); czw_gun_mid(fp, yaw, mid);
        const float p[3] = {mid[0] - o[0], mid[1] - o[1], mid[2] - o[2]};
        czw_put(CZWS.g_obj[gi], p, q);
    }
    CZWS.shown = gi; CZWS.yaw_sent = CZWS.yaw;
}
// the bench is not shown: its objects wait over the stage (a visit's first switch made them)
static void czw_bench_hide(const float *fp) {
    if (CZWS.shown < 0) return;
    const float q0[4] = {0, 0, 0, 1};
    float h[3] = {fp[0], fp[1] + CZS_HIDE_Y + 20.0f, fp[2]};
    if (CZWS.b_obj) czw_put(CZWS.b_obj, h, q0);
    for (int i = 0; i < CZW_NGUN; i++) if (CZWS.g_obj[i]) { h[1] += 2.0f; czw_put(CZWS.g_obj[i], h, q0); }
    CZWS.shown = -1; CZWS.drag = 0;
}
// the stage went off (the page left, a match found, another scene): the objects are removed
static void czw_bench_drop(void) {
    int n = 0;
    if (CZWS.b_obj) { uint64_t o = CZWS.b_obj; if (live_proc(o)) { dc_call(fnv64("kill-entity"), 1, &o); n++; } }
    for (int i = 0; i < CZW_NGUN; i++) if (CZWS.g_obj[i]) { uint64_t o = CZWS.g_obj[i]; if (live_proc(o)) { dc_call(fnv64("kill-entity"), 1, &o); n++; } }
    if (n) xlog("customize: bench: %d object(s) removed", n);
    CZWS.b_obj = 0; memset(CZWS.g_obj, 0, sizeof CZWS.g_obj); memset(CZWS.g_bad, 0, sizeof CZWS.g_bad); CZWS.b_bad = 0;
    CZWS.bench = 0; CZWS.shown = -1; CZWS.drag = 0;
}
// the story workbench's lights in the three photo-mode slots: position, colour, aim and cone of rt-workbench-c-1 / -a-1 / -b-1 (light level
// workbench-lights-a; its 4th, char-bounce, is for the character's face). Same frame: the bench model is the story's, same corners.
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
    for (int i = 0; i < 3; i++) {
        uint8_t *q = s + i * 0x70;
        memset(q, 0, 0x70);
        float *pos = (float *)(q + 0x10), *tgt = (float *)(q + 0x20), *col = (float *)(q + 0x30);
        czw_world(fp, yaw, L[i].x, L[i].y, L[i].z, pos); pos[3] = 1.0f;
        czw_world(fp, yaw, L[i].x + L[i].dx, L[i].y + L[i].dy, L[i].z + L[i].dz, tgt); tgt[3] = 1.0f;
        col[0] = L[i].r; col[1] = L[i].g; col[2] = L[i].b;
        *(float *)(q + 0x40) = L[i].i * CZWS.light * g_czs_light_k;
        *(float *)(q + 0x44) = 1.0f;
        *(float *)(q + 0x48) = L[i].cone;
        *(float *)(q + 0x4c) = L[i].cone * 0.7f;
        *(uint32_t *)(q + 0x54) = i == 1;
        *(float *)(q + 0x64) = 0.1f;
        *(uint32_t *)(q + 0x00) = L[i].i * CZWS.light > 0.0f;
    }
}

// ------------------------------------------------------------------ the page
static void czw_scan(void) {
    float cx, cy;
    CZW.hv_gun = -1; CZW.hv_q = CZW.hv_e = 0;
    CZW.hv_pb = nr_prompt_hover();
    if (g_pad_mode || !ui_cursor_canvas(&cx, &cy)) return;
    if (cy >= CZ_BAR_CY - 60.0f && cy < CZ_BAR_CY + 60.0f)
        for (int i = 0; i < CZW_NGUN; i++) { float x = CZW_BAR_X0 + (float)i * (CZW_BAR_CELL + CZW_BAR_GAP); if (cx >= x && cx < x + CZW_BAR_CELL) CZW.hv_gun = i; }
    CZW.hv_q = ui_mouse_over("anim-group.guns.gnQHit", 1);
    CZW.hv_e = ui_mouse_over("anim-group.guns.gnEHit", 1);
}
static int czw_click_hit(void) {
    if (!CZW.up || CZW.quiet || czw_going()) return 0;
    czw_scan();
    return CZW.hv_gun >= 0 || CZW.hv_q || CZW.hv_e || CZW.hv_pb == 0 || czw_switch_over(1);
}
static void czw_set_gun(int i, const char *why) {
    i = (i + CZW_NGUN) % CZW_NGUN;
    if (i == CZW.gun) return;
    CZW.gun = i; CZWS.yaw = 0; CZW.key = 0;
    ui_sfx("sfx-cycle");
    xlog("customize: weapons - %s (%s)", CZW_GUN[i].name, why);
}
static void czw_fill(void) {
    uint64_t key = 1u + (uint64_t)CZW.gun + ((uint64_t)(CZW.hv_gun + 1) << 8) + ((uint64_t)g_pad_mode << 16) + ((uint64_t)(uint32_t)(g_loc_cur + 1) << 32);
    if (key == CZW.key) return;
    CZW.key = key;
    char p[48];
    for (int i = 0; i < CZW_NGUN; i++) {
        snprintf(p, sizeof p, "anim-group.guns.gn%d", i);
        w_alpha(ui_w(p), i == CZW.gun ? 1.0f : i == CZW.hv_gun ? 0.6f : CZ_TAB_A_OFF);
    }
    ui_text("anim-group.title", loc_tr("CUSTOMIZE"));
    ui_text("anim-group.titleSub", loc_tr("WEAPONS"));
    ui_text("anim-group.drag", loc_tr("DRAG TO TURN"));
    ui_text("anim-group.gnName", loc_tr(CZW_GUN[CZW.gun].name));
    ui_image("anim-group.cd.cdPic", CZW_GUN[CZW.gun].icon);
    ui_text("anim-group.cd.cdNm", loc_tr("STANDARD"));
    czw_switch_fill();
    const nr_prompt_t pr[1] = {{"menu:back", NULL, loc_tr("BACK"), 1}};
    nr_prompts(pr, 1);
}
static void czw_enter(void) {
    const int g = CZW.gun;
    memset(&CZW, 0, sizeof CZW);
    CZW.gun = g;
    CZW.up = 1; CZW.enter_ms = GetTickCount64();
    CZW.h_l = CZW.h_r = CZW.h_back = CZW.h_esc = CZW.h_pv = CZW.h_nx = CZW.h_q = CZW.h_e = 1;       // held on arrival = not a press
    CZW.t_l = CZW.t_r = ~0ULL;
    CZWS.h_tab = 1;
    czw_read_file();
    w_alpha(ui_w("anim-group"), 0.0f);
    xlog("customize: weapons page up (%s)", CZW_GUN[CZW.gun].name);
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
    int back = menu_edge(fnv64("menu-back"), &CZW.h_back);
    int esc_now = game_focused() && (GetAsyncKeyState(VK_ESCAPE) & 0x8000) != 0, esc = esc_now && !CZW.h_esc;
    CZW.h_esc = esc_now;
    int kq = game_focused() && (GetAsyncKeyState('Q') & 0x8000) != 0, ke = game_focused() && (GetAsyncKeyState('E') & 0x8000) != 0;
    static int own_pv, own_nx;
    int tab_l = tab_edge_kc(kq, &CZW.h_q, "menu-prev-tab", &CZW.h_pv, &own_pv), tab_r = tab_edge_kc(ke, &CZW.h_e, "menu-next-tab", &CZW.h_nx, &own_nx);
    int sw = czw_switch_key();
    czw_scan();
    int click = g_click_edge;
    if (!CZW.quiet && !czw_going()) {
        if (back || esc || (click && CZW.hv_pb == 0)) czw_close(esc ? "Esc" : back ? "menu-back" : "BACK clicked");
        else if (sw || (click && czw_switch_over(1))) czw_go(-1, sw ? "TAB / View" : "CHARACTER clicked");
        else if (tab_l || left || (click && CZW.hv_q)) czw_set_gun(CZW.gun - 1, "previous");
        else if (tab_r || right || (click && CZW.hv_e)) czw_set_gun(CZW.gun + 1, "next");
        else if (click && CZW.hv_gun >= 0) czw_set_gun(CZW.hv_gun, "clicked");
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
