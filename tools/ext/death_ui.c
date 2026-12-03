// ---------------------------------------------------------------- death screen, victim POV
// Included by t2r-ext.c (one translation unit). Log prefix 'death ui:'. Off: t2r-no-death-ui.txt next to the exe (polled every 2 s;
// winmm's own to1/death-banner then shows as before).
//
// A little after the kill frame (DU_DELAY_MS from when our hp reaches 0 / the player enters the engine's Death state - the same frame an execution victim's client
// kills itself, a bleed-out or a shot) the screen cuts to black in DU_CUT_MS (a near-cut, TLOU2 SP), audio untouched (the killing
// shot / blow plays on); as the black lands TLOU2 SP's death sting plays (gbl-hud.bnk t2-death-stinger-shorter, ripped by
// tools/rip_t2_death_sting.py: the game's sound events are silent in MP and *music-playlist-player-death* is an empty playlist =
// the music cut, which the stinger layer still does at the death edge). Then, over the black, fading in:
//   - a TLOU2 SP death tip, native look (hud-post-death-tip's icon0 / label0 copied into hud-root, the SP illustration
//     streaming/large/death-tips/<name>.png): one tip list shared with the loading screen (tips.h T2R_TIPS)
//     on a fitting SP picture; one per death, rotating
//   - KILLED BY: the killer's name, the weapon's icon and name (guns from the GEAR UP tables = the loadout icons incl. Shorty /
//     El Diablo / suppressed rows, melee weapons, shiv, FISTS for an unarmed execution, molotov / nail bomb)
//   - RESPAWNING IN n: winmm's real respawn timer (lobby +0x2bf8: +0 duration, +4 remaining s, +8 running; winmm shows ceil)
//   - "SPECTATE TEAMMATE" (E / interact) when a teammate is alive: the tip and card fade out, winmm's own spectate camera is
//     switched on (lobby +0x2c44, the out-of-lives spectate: candidates through spectate_ok = teammates with a sane camera) and
//     the black lifts onto it; the countdown stays as a small overlay; the same button brings the death screen back.
// At remaining <= 1 s everything fades to black (DU_FINAL_MS); the respawn's own fade from black (trade_tick) follows, our black
// leaves under it. The match end takes priority: the whole death screen fades out (DU_END_MS) for the VICTORY / DEFEAT banner.
// winmm's death banner (to1/death-banner, DAT_180189b98) is kept hidden while ours is up; winmm's text draws (radar, tags) follow
// our black (g_dui_text_alpha in radar_text_stub).
#include "death_sting.h"
__asm__(".section .rdata,\"dr\"\n.balign 4\n.globl ds_blob\nds_blob:\n.incbin \"death_sting.pcm\"\n.text\n");
extern const int16_t ds_blob[];

// timing: the black comes a little AFTER the kill (as in TLOU2 SP: you see your character die / the execution gore at
// the shot), then the fade itself is fast; the tip / card / countdown come up right as the black lands. 0.25 s = TLOU2 SP's
// kill -> fade start (the engine's own, "Override Death Time" in its debug menu, is not in the data);
// t2r-death-delay.txt next to the exe ("<ms>", 0..3000) overrides it for tuning, read at each match start.
#define DU_DELAY_MS    83       // kill frame -> the fade to black starts (5 frames at 60 fps) (an execution victim's kill frame is our death edge)
#define DU_CUT_MS      70       // the fade to black itself (near a cut)
#define DU_LAND        (g_du_delay + g_du_cut)   // black is full: death screen comes up
// the SP death animations clashed with the instant cut. Default now: the stinger plays AT the death edge, the world stays
// visible while our body's death plays (DU_LEAD_MS, or the death-reaction clip's length, capped DU_LEAD_MAX_MS), then a slow fade to black
// (DU_SOFT_CUT_MS) and the death screen widgets fade in (DU_SOFT_UI_MS). t2r-death-screen-delay.txt = lead in seconds (e.g. 2.0);
// t2r-death-screen-instant.txt = the old behaviour (cut at DU_DELAY_MS, sting as the black lands). Execution deaths stay instant (their own camera).
#define DU_LEAD_MS     2000
#define DU_LEAD_MAX_MS 3000
#define DU_SOFT_CUT_MS 700
#define DU_SOFT_UI_MS  400
#define DU_UI_MS       180      // tip / card / countdown fade in as the black lands
#define DU_SPEC_OUT_MS 300      // spectate: tip + card out ...
#define DU_SPEC_LIFT   350      // ... the black lifts from here (the camera had time to land on the teammate)
#define DU_SPEC_LIFT_MS 500
#define DU_BACK_MS     250      // back to the death screen: black in, then the tip + card
#define DU_FINAL_AT    1.0f     // remaining seconds: fade to black (the countdown shows 1)
#define DU_FINAL_MS    350
#define DU_RESPAWN_HOLD 150     // after the respawn our black stays this long (the respawn fade from black is up), then leaves
#define DU_RESPAWN_MS  350
#define DU_END_MS      300      // match end: the whole death screen out
#define DU_SPEC_MIN_S  1.6f     // no spectate offer in the last seconds

// ---- tips: SP death tips (post-death-tips.bin -> eng.common text, MP-fitting, no input-glyph tokens) and our Factions tips on an SP picture
// the death screen and the loading screen share one tip list (tips.h T2R_TIPS: text + this screen's SP picture)
#define DU_NTIPS T2R_NTIPS
static const char *du_tip_text(int i) { return T2R_TIPS[i].text; }

// ---- killed-by weapon: name + icon
static int du_row(uint8_t *row, uint64_t w, const char **name, const char **icon) {
    if (!row || IsBadReadPtr(row, 0x18)) return -1;
    const char *nm = *(const char **)row, *ic = *(const char **)(row + 8), *id = *(const char **)(row + 0x10);
    if (!id || IsBadReadPtr(id, 4) || !nm || IsBadReadPtr(nm, 2) || !ic || IsBadReadPtr(ic, 4)) return -1;
    if (id[0] < 'a' || id[0] > 'z' || fnv64(id) != w) return 0;
    *name = nm; *icon = ic;
    return 1;
}
static int du_weapon(uint64_t w, const char **name, const char **icon, const char **src) {
    static const struct { const char *id, *name, *icon; } X[] = {
        // unarmed / blades / explosives (2013 names)
        {"t2r-fall", "FALL", NULL},                // ours: a fall with no hit (death ui), no icon
        {"shiv", "SHIV", "hud/weapons/consumables/shiv.png"},
        {"molotov", "MOLOTOV", "hud/weapons/consumables/molotov.png"},
        {"pipe-bomb", "NAIL BOMB", "hud/weapons/consumables/pipe-bomb.png"},
        {"smoke-bomb", "SMOKE BOMB", "hud/weapons/consumables/smoke-bomb.png"},
        {"trap-mine", "TRAP MINE", "hud/weapons/consumables/trap-bomb.png"},
        // melee pickups (MELEE_DROPS / keep-melee ids), the game's pickup icons
        {"crowbar", "CROWBAR", "hud/weapons/melee/pickup/crowbar-one-hand.png"},
        {"lead-pipe", "PIPE", "hud/weapons/melee/pickup/lead-pipe.png"},
        {"short-pipe", "PIPE", "hud/weapons/melee/pickup/lead-pipe.png"},
        {"pipe-wrench", "PIPE WRENCH", "hud/weapons/melee/pickup/pipe-wrench.png"},
        {"hammer-modern", "HAMMER", "hud/weapons/melee/pickup/hammer-modern.png"},
        {"hammer-scar", "HAMMER", "hud/weapons/melee/pickup/hammer-scar.png"},
        {"club-1h-police", "BATON", "hud/weapons/melee/pickup/club-1h-police.png"},
        {"club-1h-scar", "CLUB", "hud/weapons/melee/pickup/club-1h-scar.png"},
        {"machete", "MACHETE", "hud/weapons/melee/pickup/machete-wood.png"},
        {"machete-scar", "MACHETE", "hud/weapons/melee/pickup/machete-scar.png"},
        {"tomahawk", "HATCHET", "hud/weapons/melee/pickup/tomahawk.png"},
        {"hatchet-modern", "HATCHET", "hud/weapons/melee/pickup/hatchet-modern.png"},
        {"hatchet", "HATCHET", "hud/weapons/melee/pickup/hatchet-modern.png"},     // (SP's weapon id; its weapon-art icon is this one)
        {"two-by-four", "2X4", "hud/weapons/melee/pickup/two-by-four.png"},
        {"baseball-bat", "BASEBALL BAT", "hud/weapons/melee/pickup/baseball-bat.png"},
        {"fireman-axe", "AXE", "hud/weapons/melee/pickup/fireman-axe.png"},
        // guns outside the GEAR UP tables (also the fallback before the tables are installed) - to1/death-banner's icons
        {"bow-ellie", "BOW", "hud/weapons/guns/bow-ellie/bow.png"},
        {"bow-explosive", "EXPLOSIVE BOW", "hud/weapons/consumables/arrow-explosive.png"},   // the 2013 Launcher (expbow2013.c): TLOU2's explosive arrow icon
        {"crossbow", "CROSSBOW", "hud/weapons/guns/crossbow/crossbow.png"},
        {"flamethrower", "FLAMETHROWER", "hud/weapons/guns/flamethrower/flamethrower.png"},
#if defined(T2R_COLT_BUILT) && T2R_COLT_BUILT
        {"pistol-beretta", "9MM PISTOL", "streaming/t2r/icons/colt.png"},
#else
        {"pistol-beretta", "9MM PISTOL", "hud/weapons/guns/pistol-beretta/beretta.png"},
#endif
        {"pistol-glock", "BURST PISTOL", "hud/weapons/guns/pistol-glock/glock.png"},
        {"pistol-revolver-taurus", "REVOLVER", "hud/weapons/guns/pistol-revolver-taurus/revolver-brl.png"},
        {"pistol-xcaliber", "HUNTING PISTOL", "hud/weapons/guns/pistol-xcaliber/xcaliber.png"},
        {"rifle-assault-firefly", "ASSAULT RIFLE", "hud/weapons/guns/rifle-assault-firefly/rifle-assault-firefly.png"},
        {"rifle-galil", "SPECTER", "hud/weapons/guns/rifle-galil/galil.png"},
        {"rifle-assault-firefly-ellie-player", "ASSAULT RIFLE", "hud/weapons/guns/rifle-assault-firefly/rifle-assault-firefly.png"},   // 2013 Assault Rifle = the game's No Return rifle
        {"rifle-mpx5", "FULL-AUTO RIFLE", "hud/weapons/guns/rifle-mpx5/mpx5.png"},
        {"rifle-remington-bolt", "HUNTING RIFLE", "hud/weapons/guns/rifle-remington-bolt/remington-bolt.png"},
        {"rifle-vepr", "VARIABLE RIFLE", "hud/weapons/guns/rifle-vepr/vepr-scp.png"},
        {"shotgun-baserri-over-under", "DOUBLE BARREL", "streaming/t2r/icons/double-barrel.png"},
        {"shotgun-remington-pump", "PUMP SHOTGUN", "hud/weapons/guns/shotgun-remington-pump/remington-pump.png"},
        {"shotgun-tactical", "TACTICAL SHOTGUN", "streaming/t2r/icons/tac-shotgun.png"},
        {"rifle-m14-semi", "SEMI-AUTO RIFLE", "streaming/t2r/icons/m14.png"},
        {"rifle-burst", "BURST RIFLE", "streaming/t2r/icons/burst-rifle.png"},
        {"rifle-vz58", "COMBAT RIFLE", "streaming/t2r/icons/vz58.png"},
        {"pistol-cz75-enforcer", "ENFORCER", "streaming/t2r/icons/cz75.png"},
        {"pistol-el-diablo", "EL DIABLO", "streaming/t2r/icons/el-diablo.png"}, {"pistol-snubby", "SNUBBY", "streaming/t2r/icons/snubby.png"},
        {"shotgun-shorty", "SHORTY", "streaming/t2r/icons/shorty.png"},
        {"rifle-frontier", "FRONTIER RIFLE", "streaming/t2r/icons/frontier.png"},
        {"rifle-milsniper", "MILITARY SNIPER", "streaming/t2r/icons/milsniper.png"},
        {"rifle-vintage", "VINTAGE RIFLE", "streaming/t2r/icons/vintage-rifle.png"},
        {"shotgun-dragon", "DRAGON'S BUCKSHOT", "streaming/t2r/icons/dragon-buckshot.png"},
        {"t2r-launcher", "LAUNCHER", "streaming/t2r/icons/launcher.png"},          // 2013 Launcher (launcher-weapon-1117)
    };
    static const char *const FISTS[] = {"abby-unarmed", "ellie-unarmed", "unarmed", "fists", "fist"};
    *name = NULL; *icon = NULL; *src = "-";
    if (w == SID_PIPE_BOMB_EXPLOSION) w = fnv64("pipe-bomb");
    for (size_t i = 0; i < sizeof FISTS / sizeof *FISTS; i++)
        if (w == fnv64(FISTS[i])) { *name = "FISTS"; *icon = "streaming/t2r/icons/fist.png"; *src = "fists"; return 1; }
    // the GEAR UP tables (install_weapon_tables: our large / purchasable tables, winmm's small one grown in place): exact id first
    // (a suppressed row is its own id), then the base gun
    for (int pass = 0; pass < 2; pass++) {
        uint64_t k = pass ? base_weapon(w) : w;
        if (pass && k == w) break;
        uint8_t *lt = g_large_tab ? g_large_tab : (uint8_t *)VMA(0x1800A0DB0), *pt = lo_purch_tab(), *st = small_tab();
        for (int r = 0; r < 16; r++) { int x = du_row(lt + r * 0x38, k, name, icon); if (x < 0) break; if (x > 0) { *src = "large table"; return 1; } }
        for (int r = 0; r < 16; r++) { int x = du_row(pt + r * 0x40, k, name, icon); if (x < 0) break; if (x > 0) { *src = "purchasable table"; return 1; } }
        for (int r = 0; r < 16; r++) { int x = du_row(st + r * 0x38, k, name, icon); if (x < 0) break; if (x > 0) { *src = "small table"; return 1; } }
    }
    uint64_t b = base_weapon(w);
    for (size_t i = 0; i < sizeof X / sizeof *X; i++)
        if (fnv64(X[i].id) == w || fnv64(X[i].id) == b) { *name = X[i].name; *icon = X[i].icon; *src = "list"; return 1; }
    return 0;
}
static int du_is_melee_weapon(uint64_t w) {
    static const char *const M[] = {"crowbar", "lead-pipe", "short-pipe", "hammer-modern", "hammer-scar", "club-1h-police", "club-1h-scar",
                                    "machete", "machete-scar", "tomahawk", "hatchet-modern", "hatchet", "two-by-four", "baseball-bat", "fireman-axe",
                                    "pipe-wrench"};
    for (size_t i = 0; i < sizeof M / sizeof *M; i++) if (fnv64(M[i]) == w) return 1;
    return 0;
}

// ---- alpha tracks: every change ramps from the value on screen (no pops), real ms
typedef struct { float from, to; uint64_t t0; int d0, d1; } du_tr_t;
static float du_val(const du_tr_t *t, uint64_t now) {
    return t->from + (t->to - t->from) * ramp_ms(now > t->t0 ? now - t->t0 : 0, t->d0, t->d1);
}
static void du_go(du_tr_t *t, float to, int delay, int ms, uint64_t now) {
    if (t->to == to) return;
    t->from = du_val(t, now); t->to = to; t->t0 = now; t->d0 = delay; t->d1 = delay + (ms > 0 ? ms : 1);
}
static void du_set(du_tr_t *t, float v, uint64_t now) { t->from = t->to = v; t->t0 = now; t->d0 = 0; t->d1 = 1; }
enum { DT_BLACK, DT_TIP, DT_CARD, DT_COUNT, DT_SPEC, DT_SPEC_A, DT_SPEC_B, DT_BAR, DT_SWITCH, DT_STORE, DT_N };
static const char *const DU_PATH[DT_N] = {"t2rDeath.dBlack", "t2rDeath.dTip", "t2rDeath.dCard", "t2rDeath.dCount", "t2rDeath.dSpec",
                                          "t2rDeath.dSpec.dSpecLbl", "t2rDeath.dSpec.dSpecLblB", "t2rDeath.dSpecBar", "t2rDeath.dSpecBar.dSwitch",
                                          "t2rDeath.dStore"};

static struct {
    int phase;                 // 0 idle, 1 dead (death screen), 2 respawned (black leaving), 3 match over (all leaving)
    uint64_t t0, ph_t0;        // death edge / phase start (GetTickCount64)
    int lead_fit, spec, final, sting, filled, logged_black, cnt, ui_in, seen_dead, black_wait;
    uint64_t edge_frame;
    uint64_t spec_t0, mate_lost_t0, final_t0;
    int auto_spec;             // out of reinforcements: the one automatic spectate offer of this death was made
    du_tr_t tr[DT_N];
    float wrote[DT_N];
    int killer;
    uint64_t weapon;
    const char *wsrc;
} g_du;
// immersion.c's downed / execution vignettes: gone the moment the death screen runs (phase 1) or this death's kill signal is fresh (the black has not
// started yet - DU_DELAY), back off again at respawn
static int du_dead_now(void) { return g_du.phase == 1 || (g_du_edge_ms && GetTickCount64() - g_du_edge_ms < 1500 && match_substate() == 6); }
static int g_du_tip;           // rotation index (per death)
static int g_du_delay = DU_DELAY_MS;   // this death: kill frame -> fade to black starts
static int g_du_cut = DU_CUT_MS;       // this death: the fade itself
static int g_du_ui = DU_UI_MS;         // this death: death screen widgets fade-in
static int g_du_lead_cfg = DU_LEAD_MS; // t2r-death-screen-delay.txt
static int g_du_soft;                  // this death: soft mode (stinger at the edge)

static uint64_t du_w(const char *rel) {
    static uint64_t cache[32]; static const char *key[32];
    for (int i = 0; i < 32; i++) if (key[i] == rel) return cache[i];
    uint64_t h = hudw(rel);
    if (h) for (int i = 0; i < 32; i++) if (!key[i]) { key[i] = rel; cache[i] = h; break; }
    return h;
}
static void du_text(const char *rel, const char *t) { uint64_t w = du_w(rel); if (w) ((fn_settext_t)VMA(0x180064450))(w, t); }
static void du_image(const char *rel, const char *img) { uint64_t w = du_w(rel); if (w) ((fn_settext_t)VMA(0x180068260))(w, img); }
static void du_tip_image(int i) {
    char b[96];
    snprintf(b, sizeof b, "streaming/large/death-tips/%s.png", T2R_TIPS[i].img);
    du_image("t2rDeath.dTip.dTipImg", b);
}

static int du_mate_alive(int *slot) {             // a teammate winmm's spectate would accept (alive, camera record usable)
    typedef uint8_t *(*fn_peer)(uint32_t);
    uint32_t me = *(uint32_t *)VMA(0x180138090);
    for (uint32_t s = 0; s < T2R_MAX_PEERS; s++) {
        if (s == me || !is_teammate(s)) continue;
        uint8_t *p = ((fn_peer)t2r_peer)(s);
        if (!p || !p[4] || p[5] || g_peer_downed[s]) continue;
        if (spectate_cam_ok(p) != 0) { if (slot) *slot = (int)s; return 1; }
    }
    return 0;
}
static int du_button(void) {                      // E / the interact command, edge
    static int held;
    uint64_t c = fnv64("interact");
    uint64_t r = dc_call(fnv64("joypad-command-active?"), 1, &c);
    int on = (r != ~0ULL && (r & 0xff)) || (game_focused() && (GetAsyncKeyState('E') & 0x8000));
    int e = on && !held;
    held = on;
    return e;
}
// ---- spectating bar: who we watch (winmm's target = lobby +0x2c4c while +0x2c44 is set) and LMB / RT = the next living teammate.
// winmm re-tests its target every 3 s (spectate_ok keeps a live one) and reads +0x2c4c every frame for the camera, so writing the slot is the switch.
static int du_mates(int *out, int max) {          // living teammates winmm's spectate accepts, ascending slot
    typedef uint8_t *(*fn_peer)(uint32_t);
    uint32_t me = *(uint32_t *)VMA(0x180138090);
    int n = 0;
    for (uint32_t s = 0; s < T2R_MAX_PEERS && n < max; s++) {
        if (s == me || !is_teammate(s)) continue;
        uint8_t *p = ((fn_peer)t2r_peer)(s);
        if (!p || !p[4] || p[5] || g_peer_downed[s]) continue;
        if (spectate_cam_ok(p) != 0) out[n++] = (int)s;
    }
    return n;
}
// returns +1 (next: LMB / F / RT / D / right arrow / RB), -1 (previous: RMB / LT / A / left arrow / LB) on the press edge, else 0;
// prime = just remember the state (no edge)
static int du_switch_button(int prime) {
    typedef DWORD (WINAPI *fn_xs)(DWORD, void *);
    static int held_n, held_p, xi_tried; static fn_xs xs;
    if (!xi_tried) { xi_tried = 1; HMODULE m = LoadLibraryA("xinput1_4.dll"); if (m) xs = (fn_xs)GetProcAddress(m, "XInputGetState"); }
    int fg = game_focused();
    int nx = fg && ((GetAsyncKeyState(VK_LBUTTON) & 0x8000) || (GetAsyncKeyState('F') & 0x8000) || (GetAsyncKeyState('D') & 0x8000) || (GetAsyncKeyState(VK_RIGHT) & 0x8000));
    int pv = fg && ((GetAsyncKeyState(VK_RBUTTON) & 0x8000) || (GetAsyncKeyState('A') & 0x8000) || (GetAsyncKeyState(VK_LEFT) & 0x8000));
    if (xs) {
        struct { DWORD pk; WORD b; BYTE lt, rt; SHORT lx, ly, rx, ry; } st;     // XINPUT_STATE
        for (DWORD u = 0; u < 4; u++) if (xs(u, &st) == 0) {
            if (st.rt > 160 || (st.b & 0x0200)) nx = 1;        // RT, RB
            if (st.lt > 160 || (st.b & 0x0100)) pv = 1;        // LT, LB
        }
    }
    if (!nx) { uint64_t c = fnv64("fire-press"); uint64_t r = dc_call(fnv64("joypad-command-active?"), 1, &c); nx = r != ~0ULL && (r & 0xff); }
    // R-U8CE (pad: "X TO SWITCH TEAMMATES" but X did nothing): the prompt's glyph is "gen:attack" = the MELEE button (screenshot-2: X on a pad; the
    // melee comment in dcounter.c / melee_qte.c says the same), yet only fire / RT / RB switched. The melee command (device aware, like the glyph) switches
    // too, so the label names a button that works on pad and keyboard. t2r-du-switch-melee-old.txt = old (fire only).
    if (!nx) {
        static int off_m = -1; static uint64_t chk_m;
        if (!ov_off("t2r-du-switch-melee-old.txt", &off_m, &chk_m)) {
            uint64_t c = fnv64("melee-attack"); uint64_t r = dc_call(fnv64("joypad-command-active?"), 1, &c); nx = fg && r != ~0ULL && (r & 0xff);
        }
    }
    int d = prime ? 0 : (nx && !held_n) ? 1 : (pv && !held_p) ? -1 : 0;
    held_n = nx; held_p = pv;
    return d;
}
static uint64_t g_du_death_id;   // t0 of the death screen running (log once per death)
static void du_winmm_banner_off(void) {           // winmm's to1/death-banner (KILLED BY / RESPAWNING IN) stays hidden under ours
    typedef char (*fn_shown)(uint64_t);
    typedef void (*fn_hide)(uint64_t, int);
    uint64_t page = *(uint64_t *)VMA(0x180189B98);
    if (page && ((fn_shown)VMA(0x18000DFD0))(page)) {
        ((fn_hide)VMA(0x18000DF60))(page, 0);
        static uint64_t logged_for; if (logged_for != g_du_death_id) { logged_for = g_du_death_id; xlog("death ui: winmm death banner hidden (ours is up; re-hidden every frame)"); }
    }
}
// the killer: an E execution on us (psync victim timeline) names the attacker and its weapon; else winmm's own kill credit -
// the downer (lobby +0x2c18 / +0x2c20), else the last hitter (+0x2c2c / +0x2c30) - read live, or from the last frames before
// winmm reset them at the death; else our own receive records
static struct {
    int down, hit; uint64_t down_w, hit_w, downed_ms, hit_ok_ms; int gx_slot, gx_melee, gx_shiv; uint64_t gx_w, gx_ms;
    uint64_t self_w, self_ms;          // suicide: our own explosive took our hp (no hit message, our throw within OWN_THROW_WINDOW)
    float prev_hp, ys[32]; uint64_t y_ms; int yn, yi;    // fall: our height every 100 ms over the last 3.2 s
} g_dk;
static void du_dk_reset(void) { memset(&g_dk, 0, sizeof g_dk); g_dk.down = g_dk.hit = g_dk.gx_slot = -1; g_dk.prev_hp = -1.0f; }
static void du_read_lobby(uint8_t *lc, uint64_t now) {     // winmm's credit fields, with its own staleness rule for the hitter
    if (!lc || IsBadReadPtr(lc + 0x2c18, 0x80)) return;
    int32_t d = *(int32_t *)(lc + 0x2c18), h = *(int32_t *)(lc + 0x2c2c);
    if (d >= 0 && d < T2R_MAX_PEERS) { g_dk.down = d; g_dk.down_w = *(uint64_t *)(lc + 0x2c20); }
    if (h >= 0 && h < T2R_MAX_PEERS) {
        g_dk.hit = h; g_dk.hit_w = *(uint64_t *)(lc + 0x2c30);
        float thr = *(float *)VMA(0x1800A1158);         // winmm: a hit counts for the kill while clock - hit time <= this
        if (*(float *)(lc + 0x2c90) - *(float *)(lc + 0x2c3c) <= (thr > 0.0f && thr < 120.0f ? thr : 10.0f)) g_dk.hit_ok_ms = now;
    }
    if (g_downed) g_dk.downed_ms = now;
}
static void du_track_self(uint64_t now) {
    // our own throw (send_hook, type 2) still live and an hp loss with no hit message from a peer: our own explosive did it (the
    // molotov's fire kill comes through ext_lethal_hit; this catches the pipe bomb / impact blast the engine applies locally)
    // an ENEMY molotov's fire burned us to death 1.5 s after our own throw, and every burn tick (no hit message) was taken
    // for our own explosive - the card said YOURSELF. Hp lost while enemy fire is on us (a tick in the last 1.5 s) is never ours.
    // R-5Z22: downed by gunfire 0.9 s after our own molotov throw, then bled out 4.3 s after it: the bleed-out takes the last hp with no
    // hit message, so the card said YOURSELF / MOLOTOV while the feed said the enemy finished us. Hp lost while downed or on the bleed-out
    // frame (downed_ms is refreshed every frame we lie downed) is never our own explosive: the card falls through to the downer.
    float hp = local_hp();
    int enemy_fire = g_fire_enemy_ms && now - g_fire_enemy_ms < 1500;
    int was_down = g_downed || (g_dk.downed_ms && now - g_dk.downed_ms < 1000);
    if (g_dk.prev_hp > 0.0f && hp < g_dk.prev_hp - 0.5f && g_frame - g_last_enemy_hit > 3 && !enemy_fire && !was_down &&
        g_own_throw_frame && g_t60 - g_own_throw_frame < OWN_THROW_WINDOW && g_own_throw_sid) {
        g_dk.self_w = g_own_throw_sid; g_dk.self_ms = now;
        xlog("death ui: self damage %.1f (hp %.1f -> %.1f) from our own %llx thrown %.1f s ago", g_dk.prev_hp - hp, g_dk.prev_hp,
             hp, (unsigned long long)g_own_throw_sid, (g_t60 - g_own_throw_frame) / 60.0f);
    }
    g_dk.prev_hp = hp;
    if (now - g_dk.y_ms >= 100) {
        float b[16]; const float *pl = player_locator(b);
        if (pl && __builtin_fabsf(pl[1]) < 100000.0f) {
            g_dk.y_ms = now; g_dk.ys[g_dk.yi] = pl[1]; g_dk.yi = (g_dk.yi + 1) % 32; if (g_dk.yn < 32) g_dk.yn++;
        }
    }
}
static float du_fall_height(void) {                // metres fallen in the last ~3 s (highest sample - where we are now)
    float b[16]; const float *pl = player_locator(b);
    if (!pl || !g_dk.yn) return 0.0f;
    float hi = pl[1];
    for (int i = 0; i < g_dk.yn; i++) if (g_dk.ys[i] > hi) hi = g_dk.ys[i];
    return hi - pl[1];
}
static void du_track_killer(uint64_t now) {
    du_read_lobby(lobby_obj(), now);
    du_track_self(now);
    if (gx_victim_active()) {
        typedef uint8_t *(*fn_peer)(uint32_t);
        g_dk.gx_slot = g_gx.slot; g_dk.gx_melee = g_gx.melee; g_dk.gx_shiv = g_gx.shiv; g_dk.gx_ms = now;
        uint8_t *p = g_gx.slot >= 0 && g_gx.slot < T2R_MAX_PEERS ? ((fn_peer)t2r_peer)((uint32_t)g_gx.slot) : NULL;
        g_dk.gx_w = g_gx.melee ? (p ? *(uint64_t *)(p + 0x91) : 0) : g_gx.weapon;
    }
}
// who killed us with what (the death card; the kill feed asks the same at our death and sends it to everyone: killfeed.c)
static void du_resolve(uint64_t now, int *pk, uint64_t *pw, const char **pwhy) {
    typedef uint8_t *(*fn_peer)(uint32_t);
    uint32_t me = *(uint32_t *)VMA(0x180138090);
    int k = -1; uint64_t w = 0; const char *why = "-";
    // gx_ms is the last frame the paired move was seen, so a downed victim SHOT to death within 5 s after a survived
    // finisher was credited "melee execution" with the bat (and the +50 Execution award). A hit received after the move ended wins.
    if (g_dk.gx_ms && now - g_dk.gx_ms < 5000 && g_dk.gx_slot >= 0 && !(g_last_enemy_hit_ms > g_dk.gx_ms + 150)) {
        k = g_dk.gx_slot;
        if (g_dk.gx_shiv) { w = fnv64("shiv"); why = "shiv kill"; }
        else if (g_dk.gx_melee) { w = du_is_melee_weapon(g_dk.gx_w) ? g_dk.gx_w : fnv64("fists"); why = "melee execution"; }
        else { w = g_dk.gx_w; why = "gun execution"; }
    } else if (g_dn_lethal.ms && now - g_dn_lethal.ms < 3000 && g_dn_lethal.w && g_dn_lethal.slot < T2R_MAX_PEERS) {
        // (downed by a bow, finished by a pistol shot - log 16525 'death card says <bow> (last hitter
        // (winmm credit))' while winmm's own kill weapon was the pistol): winmm's hitter record still held the downing hit's weapon, so the shot
        // that finished the downed body names the weapon
        k = (int)g_dn_lethal.slot; w = g_dn_lethal.w; why = "the shot that finished us while downed";
    } else if (g_ext_lethal.ms && now - g_ext_lethal.ms < 3000) {     // the ext's own lethal hit (molotov burn): killer -1 = our own fire
        k = g_ext_lethal.killer >= 0 && g_ext_lethal.killer < T2R_MAX_PEERS ? g_ext_lethal.killer : (int)me; w = g_ext_lethal.w;
        why = k == (int)me ? "our own fire (ext lethal hit)" : "ext lethal hit";
    } else if (g_dk.self_ms && now - g_dk.self_ms < 1500) { k = (int)me; w = g_dk.self_w; why = "our own explosive (self damage at the death)"; }
    else if (g_dk.down >= 0 && g_dk.downed_ms && now - g_dk.downed_ms < 4000) { k = g_dk.down; w = g_dk.down_w; why = "downer (winmm credit)"; }
    else if (g_dk.hit >= 0 && g_dk.hit_ok_ms && now - g_dk.hit_ok_ms < 1500) { k = g_dk.hit; w = g_dk.hit_w; why = "last hitter (winmm credit)"; }
    else if (g_down_hit.w && g_down_slot < T2R_MAX_PEERS && g_dk.downed_ms && now - g_dk.downed_ms < 4000) { k = (int)g_down_slot; w = g_down_hit.w; why = "our downing hit"; }
    else if (g_last_hit_slot < T2R_MAX_PEERS && g_last_enemy_hit_ms && now - g_last_enemy_hit_ms < 2000) {
        k = (int)g_last_hit_slot; why = "our last received hit (no weapon)";
        // (2 of 32 deaths showed FISTS for a gun kill): the card used to fall to fists with no weapon; the killer's held weapon (net state, peer+0x91) is the best guess
        uint8_t *kp = k != (int)me ? ((fn_peer)t2r_peer)((uint32_t)k) : NULL;
        uint64_t hw = kp && !IsBadReadPtr(kp + 0x91, 8) ? *(uint64_t *)(kp + 0x91) : 0;
        if (hw && hw != ~0ULL && base_weapon_is_gun(hw)) { w = hw; why = "our last received hit (killer's held gun)"; }
    }
    else if (du_fall_height() > 4.0f) { k = (int)me; w = fnv64("t2r-fall"); why = "fall (no hit, dropped this far)"; }
    *pk = k; *pw = w; *pwhy = why;
}
static void du_fill_card(uint64_t now) {
    typedef uint8_t *(*fn_peer)(uint32_t);
    uint32_t me = *(uint32_t *)VMA(0x180138090);
    int k = -1; uint64_t w = 0; const char *why = "-";
    du_resolve(now, &k, &w, &why);
    g_du.killer = k; g_du.weapon = w;
    const char *name = NULL, *icon = NULL, *src = "-";
    int found = w ? du_weapon(w, &name, &icon, &src) : 0;
    if (!found && k >= 0 && k != (int)me && (!w || !base_weapon_is_gun(w))) { found = du_weapon(fnv64("fists"), &name, &icon, &src); src = "unknown weapon -> fists"; }
    g_du.wsrc = src;
    char kn[48] = "";
    if (k >= 0 && k < T2R_MAX_PEERS && k != (int)me) {
        uint8_t *p = ((fn_peer)t2r_peer)((uint32_t)k);
        const char *s = p && !IsBadReadPtr(p + 6, 2) ? (const char *)(p + 6) : NULL;
        snprintf(kn, sizeof kn, "%.40s", s && s[0] ? s : "UNKNOWN");
    } else if (k == (int)me) snprintf(kn, sizeof kn, "YOURSELF");
    du_text("t2rDeath.dCard.dKilledBy", kn[0] ? "KILLED BY" : "YOU DIED");
    du_text("t2rDeath.dCard.dKiller", kn);
    w_visible(du_w("t2rDeath.dCard.dKiller"), kn[0] != 0);
    if (found) { du_text("t2rDeath.dCard.dWName", name); if (icon) du_image("t2rDeath.dCard.dWIcon", icon); }
    w_visible(du_w("t2rDeath.dCard.dWName"), found);
    w_visible(du_w("t2rDeath.dCard.dWIcon"), found && icon);
    xlog("death ui: killed by slot %d '%s' (%s), weapon %llx -> %s / %s (%s)", k, kn, why, (unsigned long long)w,
         found ? name : "none", found && icon ? icon : "-", src);
}
static void du_count(uint8_t *lc, int force) {    // RESPAWNING IN n (winmm's ceil of the remaining time), double-buffered
    int run = lc && lc[0x2bf8 + 8];
    float rem = lc ? *(float *)(lc + 0x2bf8 + 4) : 0.0f;
    int s = run ? (int)__builtin_ceilf(rem) : -1;
    // timer gone: out of reinforcements ONLY when the team really has none. With lives left the countdown has ended and the host's grant is
    // still on its way (request lost / spawn picker holding it back; it showed "no reinforcements" with many left) = "RESPAWNING".
    int lives = lc ? ((int (*)(void *))VMA(0x18004C120))(lc) : 1;
    int nolives = s < 0 && lives <= 0 && lives > -1000;
    static int s_lbl_nolives = -1;
    if (force) s_lbl_nolives = -1;
    if (s == g_du.cnt && !force && nolives == s_lbl_nolives) return;
    if ((s < 0) != (g_du.cnt < 0) || force || nolives != s_lbl_nolives) {
        du_text("t2rDeath.dCount.dCountLbl", s >= 0 ? "RESPAWNING IN" : nolives ? "NO REINFORCEMENTS" : "RESPAWNING");
        db_visible(du_w("t2rDeath.dCount.dCountNum"), du_w("t2rDeath.dCount.dCountNumB"), s >= 0);
    }
    s_lbl_nolives = nolives;
    g_du.cnt = s;
    if (s >= 0) {
        char b[16]; snprintf(b, sizeof b, "%d", s);
        db_text_w(du_w("t2rDeath.dCount.dCountNum"), du_w("t2rDeath.dCount.dCountNumB"), b);
        xlog("death ui: countdown %d (remaining %.2f s)", s, rem);
    } else if (nolives) xlog("death ui: no respawn timer running - no reinforcements left (team lives %d)", lives);
    else xlog("death ui: respawn timer ended, team lives %d - waiting for the host's grant (label RESPAWNING)", lives);
}
// ---- the MP HUD under the black (the score banner at the top and the weapon / health widget bottom left stayed
// visible over the death screen - hudRoot children are not drawn in depth order). As the title card does it (hud_fade_ordered):
// every canvas.hudRoot child except our t2r* overlays - here hudMenuStack too (winmm's score banner / currency HUD pages live in it)
// - gets alpha = its own alpha x (1 - black); a value the game sets meanwhile becomes the new base; the base goes back when the
// death screen is over (the black's own fade out = the HUD's fade in). Not while the intro HUD fade runs (feature_hud_fade owns it).
static struct { uint64_t path; float base, wrote; } g_dh[32];
static int g_dh_n = -1;           // -1 = not built for this death
static void du_hud_build(void) {
    uint8_t *exe = (uint8_t *)GetModuleHandleW(NULL);
    uint64_t c = 0;
    char b[800]; int bl = 0;
    g_dh_n = 0;
    ((void (*)(uint64_t *, uint64_t))(exe + RVA_GUI2_CHILD))(&c, fnv64("canvas.hudRoot"));
    for (int guard = 0; c && g_dh_n < 32 && guard < 64; guard++) {
        uint8_t *w = g2_find(c);
        const char *nm = w ? g2_name(w) : "-";
        if (w && strncmp(nm, "t2r", 3)) {
            g_dh[g_dh_n].path = c; g_dh[g_dh_n].base = *(float *)(w + 0x3bc); g_dh[g_dh_n].wrote = -1.0f; g_dh_n++;
            if (bl < (int)sizeof b - 40) bl += snprintf(b + bl, SNLEFT(b, bl), " %s(%.2f)", nm, *(float *)(w + 0x3bc));
        }
        uint64_t nx = 0;
        ((void (*)(uint64_t *, uint64_t))(exe + RVA_GUI2_SIBLING))(&nx, c);
        if (nx == c) break;
        c = nx;
    }
    // winmm's own HUD pages by their spawn handles (a handle is what g2_find takes - winmm's FUN_1800620d0 does the same): the score
    // banner (DAT_180189b90) and to1/currency-hud (DAT_180189ba0: parts counter, the 2013 team figures teamFigs figU / figE, armour
    // icons) - menu-stack pages need not inherit hudMenuStack's alpha, so they are faded themselves
    static const uint64_t PAGES[2] = {0x180189B90, 0x180189BA0};
    static const char *const PNAME[2] = {"score banner page", "currency-hud page (team figures)"};
    for (int k = 0; k < 2 && g_dh_n < 32; k++) {
        uint64_t page = *(uint64_t *)VMA(PAGES[k]);
        uint8_t *w = page ? g2_find(page) : NULL;
        int dup = 0;
        for (int i = 0; i < g_dh_n; i++) if (g_dh[i].path == page) dup = 1;
        if (!w || dup) { if (bl < (int)sizeof b - 60) bl += snprintf(b + bl, SNLEFT(b, bl), " [%s: %s]", PNAME[k], w ? "dup" : "none"); continue; }
        g_dh[g_dh_n].path = page; g_dh[g_dh_n].base = *(float *)(w + 0x3bc); g_dh[g_dh_n].wrote = -1.0f; g_dh_n++;
        if (bl < (int)sizeof b - 60) bl += snprintf(b + bl, SNLEFT(b, bl), " [%s %s(%.2f)]", PNAME[k], g2_name(w), *(float *)(w + 0x3bc));
    }
    xlog("death ui: HUD under the black - %d widgets faded with it:%s", g_dh_n, g_dh_n ? b : " -");
}
static void du_hud_apply(float f) {
    if (g_hud_fade_t0 || !g2_ok()) return;            // the intro's HUD fade is running: it owns these alphas
    if (g_dh_n < 0) { if (f >= 0.999f) return; du_hud_build(); }
    uint8_t *exe = (uint8_t *)GetModuleHandleW(NULL);
    for (int i = 0; i < g_dh_n; i++) {
        uint8_t *w = g2_find(g_dh[i].path);
        if (!w) continue;
        float cur = *(float *)(w + 0x3bc);
        if (g_dh[i].wrote >= 0.0f && __builtin_fabsf(cur - g_dh[i].wrote) > 1e-3f) g_dh[i].base = cur;   // the game set it
        float v = g_dh[i].base * f;
        if (g_dh[i].wrote >= 0.0f && __builtin_fabsf(v - g_dh[i].wrote) < 1e-4f) continue;
        ((void (*)(uint8_t *, float))(exe + RVA_WIDGET_ALPHA))(w, v);
        g_dh[i].wrote = v;
    }
}
static void du_hud_restore(void) {
    if (g_dh_n > 0 && g2_ok()) {
        uint8_t *exe = (uint8_t *)GetModuleHandleW(NULL);
        for (int i = 0; i < g_dh_n; i++) {
            uint8_t *w = g2_find(g_dh[i].path);
            if (!w) continue;
            float cur = *(float *)(w + 0x3bc);
            if (g_dh[i].wrote >= 0.0f && __builtin_fabsf(cur - g_dh[i].wrote) > 1e-3f) continue;      // the game owns it again
            ((void (*)(uint8_t *, float))(exe + RVA_WIDGET_ALPHA))(w, g_dh[i].base);
        }
        xlog("death ui: HUD alphas restored (%d children)", g_dh_n);
    }
    g_dh_n = -1;
}
// The Esc menu could be opened on the death screen but drew under it. The death screen is baked into canvas.hudRoot,
// the pause menu is a menu-stack page - the HUD canvas draws over it (black + tip + card). While to1/pause-menu is on the menu stack every
// widget of ours (and the HUD fade it drives) is scaled by g_du_pf, which eases to 0 (menu up) and back to 1 (menu closed): the menu is
// the only thing on screen, the death screen returns when it closes. g_du_pf is the one multiplier for black, widgets, text and HUD.
// ---- death-screen store: 2013's Store while waiting for the respawn - the prompt opens the backpack menu showing only the buy tab.
// "STORE" + the backpack glyph (gen:inventory) under the countdown (dStore). The backpack button (inventory-open command:
// TAB, View, touchpad) pushes the game's player menu on the store tab (menu2-push-player-menu(tab), as SP's keypads push it on the
// collectibles tab: ss-sea-arrival-keypad). Normally the menu comes with the bag-kneel of a living body; pushed while dead it is the
// page alone. While it is up the death screen steps aside like under the pause menu (the HUD canvas draws over menu pages). It
// closes itself (menu2-pop-page-and-all-above(hudMenuStack, menu2-get-player-menu-path), as ss-vendor-manager) before the countdown's
// fade to black and whenever the death screen ends. Buys while dead: t2r-ext.c "death-screen store". No offer in the last
// DU_STORE_MIN_S seconds or without reinforcements. t2r-no-dead-store.txt: off. t2r-dead-store-tab.txt: tab index (A/B; default 1).
#define DU_STORE_MIN_S 2.0f
static int g_du_store_open;                // our push of the player menu is up (declared in t2r-ext.c too, for the backpack-open reactions)
static uint64_t g_du_store_t0, g_du_store_gone;
static float g_du_pf;                      // (defined with du_pause_factor below: the store opens only on a fully shown death screen)
// Only the store tab: once the page is up, every other tab of the player menu's tabbed
// container is disabled (menu2-disable-tab(container, index), as ss-t2r-character-select does); they are enabled again whenever our
// store closes, by the player or by us (the menu keeps its page instance, so the next living backpack would keep them off).
#define DU_STORE_TABS 6
static uint64_t g_du_lock_path;            // the container the tabs were disabled on (0 = none)
static int g_du_lock_n;
static uint64_t du_menu_path(void);
static void du_store_unlock(const char *why) {
    if (!g_du_lock_path) return;
    for (int i = 0; i < DU_STORE_TABS; i++) {
        if (i == g_du_lock_n) continue;
        uint64_t a[2] = {g_du_lock_path, (uint64_t)i};
        dc_call(fnv64("menu2-enable-tab"), 2, a);
    }
    xlog("dead store: other tabs enabled again (%s)", why);
    g_du_lock_path = 0;
}
static void du_store_lock(int tab) {
    if (g_du_lock_path) return;
    uint64_t path = du_menu_path();
    if (!path || path == ~0ULL) return;
    int n = 0;
    for (int i = 0; i < DU_STORE_TABS; i++) {
        if (i == tab) continue;
        uint64_t q[2] = {path, (uint64_t)i};
        uint64_t w = dc_call(fnv64("menu2-get-tab-at-index"), 2, q);
        if (!w || w == ~0ULL) continue;                              // no tab at this index
        dc_call(fnv64("menu2-disable-tab"), 2, q);
        n++;
    }
    g_du_lock_path = path; g_du_lock_n = tab;
    uint64_t c = dc_call(fnv64("menu2-get-current-tab"), 1, &path);
    xlog("dead store: %d other tab(s) disabled on %llx, current tab %lld (store tab %d)", n, (unsigned long long)path, (long long)c, tab);
}
static int player_menu_active(void);
static int du_store_tab(void) {
    static int tab = 1; static uint64_t at;
    uint64_t n = GetTickCount64();
    if (!at || n - at > 2000) {
        at = n; int t = 1;
        FILE *f = exe_side_open("t2r-dead-store-tab.txt", "r");
        if (f) { if (fscanf(f, "%d", &t) != 1 || t < 0 || t > 9) t = 1; fclose(f); }
        if (t != tab) xlog("dead store: player menu tab %d (t2r-dead-store-tab.txt)", t);
        tab = t;
    }
    return tab;
}
static int g_du_store_btn;                  // the backpack button is down
static int du_store_button(void) {          // the backpack button: inventory-open command, TAB, pad View (XInput BACK); edge
    typedef DWORD (WINAPI *fn_xs)(DWORD, void *);
    static int held, xi_tried; static fn_xs xs;
    if (!xi_tried) { xi_tried = 1; HMODULE m = LoadLibraryA("xinput1_4.dll"); if (m) xs = (fn_xs)GetProcAddress(m, "XInputGetState"); }
    uint64_t c = fnv64("inventory-open");
    uint64_t r = dc_call(fnv64("joypad-command-active?"), 1, &c);
    int on = r != ~0ULL && (r & 0xff);
    if (!on && game_focused() && !g_kt_on && (GetAsyncKeyState(VK_TAB) & 0x8000)) on = 1;
    if (!on && xs) {
        struct { DWORD pk; WORD b; BYTE lt, rt; SHORT lx, ly, rx, ry; } st;     // XINPUT_STATE
        for (DWORD u = 0; u < 4; u++) if (xs(u, &st) == 0 && (st.b & 0x0020)) on = 1;   // BACK / View
    }
    int e = on && !held;
    held = g_du_store_btn = on;
    return e;
}
// menu2-push-player-menu and menu2-get-player-menu-path are typed natives (record +0x10 = the C++ function: exe+0xbbea50 void(int tab),
// exe+0xf7dc80 StringId64(hidden result)); dc_call only knows the script entry at +8 and answered ~0 for both, so nothing opened.
static void *du_native(const char *name) {
    uint8_t *rec = (uint8_t *)((fn_lookup)VMA(0x18000A190))(fnv64(name));
    if (!rec || IsBadReadPtr(rec + 0x10, 8)) return NULL;
    void *fn = *(void **)(rec + 0x10);
    return is_code(fn) ? fn : NULL;
}
static uint64_t du_menu_path(void) {
    typedef uint64_t *(*fn_path)(uint64_t *);
    static fn_path fn; static int tried;
    if (!tried) { tried = 1; fn = (fn_path)du_native("menu2-get-player-menu-path"); }
    uint64_t v = 0;
    if (fn) fn(&v);
    return v;
}
static void du_store_close(const char *why) {
    du_store_unlock(why);
    if (!g_du_store_open) return;
    g_du_store_open = 0;
    int act = player_menu_active();
    if (act != 1) { xlog("dead store: %s - menu already closed (active %d)", why, act); return; }
    uint64_t path = du_menu_path();
    uint64_t a[2] = {MENU_STACK, path}, r = ~0ULL;
    if (path && path != ~0ULL) r = dc_call(fnv64("menu2-pop-page-and-all-above"), 2, a);
    xlog("dead store: %s - closing the player menu (path %llx, pop -> %llx, active after %d)", why, (unsigned long long)path,
         (unsigned long long)r, player_menu_active());
}
// avail: the death screen offers the store now (ui in, no final fade, time left, reinforcements)
static void du_store_tick(uint64_t now, int avail) {
    static int off = -1; static uint64_t chk;
    if (ov_off("t2r-no-dead-store.txt", &off, &chk)) { du_store_close("t2r-no-dead-store.txt"); du_go(&g_du.tr[DT_STORE], 0.0f, 0, 150, now); return; }
    int press = du_store_button();
    if (g_du_store_open) {
        if (!avail) { du_store_close("respawn near / death screen leaving"); return; }
        int act = player_menu_active();
        if (act == 1) {
            g_du_store_gone = 0;
            // the page has no tab container that menu2-disable-tab takes here (0 tabs found), so the tab keys are off for the frame (frame-scoped, every frame)
            uint64_t c = fnv64("menu-prev-tab"); dc_call(fnv64("joypad-disable-commands"), 1, &c);
            c = fnv64("menu-next-tab"); dc_call(fnv64("joypad-disable-commands"), 1, &c);
            if (now - g_du_store_t0 > 150) du_store_lock(du_store_tab());
        }
        else if (now - g_du_store_t0 > 600) {                        // closed by the player (Esc / B / the backpack button) or never opened
            if (!g_du_store_gone) g_du_store_gone = now;
            else if (now - g_du_store_gone > 250) {
                g_du_store_open = 0;
                du_store_unlock("closed by the player");
                xlog("dead store: player menu closed (active %d) after %llu ms - death screen back", act, (unsigned long long)(now - g_du_store_t0));
            }
        }
        return;
    }
    static uint64_t labelled;                                     // the label through settext once per death screen (loc.c: SKLEP)
    if (avail && labelled != g_du.t0) { labelled = g_du.t0; du_text("t2rDeath.dStore.dStoreLbl", "STORE"); }
    du_go(&g_du.tr[DT_STORE], avail ? 1.0f : 0.0f, 0, avail ? 250 : 150, now);
    // The page is pushed once the button is up again: the menu takes the same press as its own "close" (it was up for a frame and went away).
    static uint64_t want, up_at;
    if (!avail || g_du_pf < 0.99f || now - g_du_store_t0 < 700) { want = 0; return; }
    if (press) { want = now; up_at = 0; }
    if (!want || now - want > 1500) { want = 0; return; }
    if (g_du_store_btn) { up_at = 0; return; }
    if (!up_at) up_at = now;
    if (now - up_at < 60) return;
    want = 0;
    int tab = du_store_tab();
    typedef void (*fn_push)(int);
    static fn_push push; static int tried;
    if (!tried) { tried = 1; push = (fn_push)du_native("menu2-push-player-menu"); }
    if (!push) { static int said; if (LOGCAP(said, 2)) xlog("dead store: the game's push-player-menu is not there"); return; }
    push(tab);
    g_du_store_open = 1; g_du_store_t0 = now; g_du_store_gone = 0;
    du_go(&g_du.tr[DT_STORE], 0.0f, 0, 100, now);
    xlog("dead store: opened - player menu pushed on tab %d (active %d, parts %d)", tab,
         player_menu_active(), ((int32_t (*)(void))VMA(0x180018E90))());
}
static float g_du_pf = 1.0f;
static uint64_t g_du_pf_t;
static void du_pause_factor(uint64_t now) {
    int paused = page_on_stack(0x27fd8e283ee18ea2ULL) || g_du_store_open;   // fnv64("to1/pause-menu"); the death-screen store's player menu
    float dt = g_du_pf_t ? (float)(now - g_du_pf_t) : 16.0f;
    g_du_pf_t = now;
    float step = dt / 120.0f;                                    // ~120 ms either way
    float pf = g_du_pf + (paused ? -step : step);
    if (pf < 0.0f) pf = 0.0f; if (pf > 1.0f) pf = 1.0f;
    static int lastp = -1;
    if (paused != lastp) { lastp = paused; xlog("death ui: pause menu %s - death screen %s (draw order: HUD canvas is over menu pages)", paused ? "on stack" : "closed", paused ? "hidden under it" : "back"); }
    g_du_pf = pf;
}
static void du_apply(uint64_t now, int force) {
    float pf0 = g_du_pf;
    du_pause_factor(now);
    if (g_du_pf != pf0) force = 1;
    for (int i = 0; i < DT_N; i++) {
        float v = du_val(&g_du.tr[i], now) * g_du_pf;
        if (!force && __builtin_fabsf(v - g_du.wrote[i]) < 0.002f) continue;
        w_alpha(du_w(DU_PATH[i]), v);
        g_du.wrote[i] = v;
    }
    float b = du_val(&g_du.tr[DT_BLACK], now) * g_du_pf;
    g_dui_text_alpha = (uint8_t)(255.0f * (1.0f - b) + 0.5f);
    g_dui_black = b;                                    // our own attachable widgets (buddy ring, world prompt) follow it
    du_hud_apply(1.0f - b);
}
static void du_reset(int hide) {
    // (no execmus_fade here: du_reset(0) runs at the death EDGE = the execution kill frame, which cut the music while it was still
    // rising - nothing was heard; it fades when the death screen shows / the match ends / at the cap)
    du_hud_restore();
    du_store_close("death screen reset");
    if (hide) w_visible(du_w("t2rDeath"), 0);
    memset(&g_du, 0, sizeof g_du);
    g_du_pf = 1.0f; g_du_pf_t = 0;
    for (int i = 0; i < DT_N; i++) g_du.wrote[i] = -1.0f;
    g_dui_text_alpha = 255;
    g_dui_black = 0.0f;
}
// ---- respawn watchdog (smoke 202: 3 of ~40 forced bleed-outs never respawned, stuck on RESPAWNING for the rest of the match)
// winmm starts the respawn countdown only on the rising edge of player-in-state?(Death) in its tick (net-replication.cpp: dead && !wasDead &&
// !respawnTimer.Running() -> ReportOwnDeath + StartRespawnCountdown; check at 0x18003482a = death_check_hook). Two deaths miss that edge:
//   a) a downed body that dropped off a ledge (downed fall recovery, in-place teleport) dies into the death controller's FadeToState
//      7fe3fd3439252800 = state 82371d43e16fa0b2, not Death: hp 0, engine-dead, but winmm never reads "in Death" (host and client);
//   b) a mutual down bled out through the kill-player fallback: state Death, but no countdown either (host).
// Then nothing ever asks the host for a respawn. The watchdog: our death screen has seen us dead (hp 0 / Death) for 1.5 s, the match runs,
// the team has lives, and winmm has not started its countdown for this death (wave_timer_start not called, lobby +0x2bf8 not running) ->
// the check answers "not dead" for one winmm tick, then "dead" until the countdown runs (max ~400 ticks). winmm then runs its own death edge:
// its death message (kill credit; a second one is dropped by the receivers, trade fix), the countdown (through wave_timer_start), the request
// to the host. Log 'respawn watchdog:'. t2r-no-respawn-watch.txt = off. Dev: t2r-test-no-death-edge.txt = winmm never sees our Death (case a).
static struct { uint64_t t0; int step, n; } g_rw;
static int g_rw_off = -1, g_rw_test;
static uint8_t du_respawn_watch(uint8_t real) {
    if (g_rw_test) real = 0;
    if (g_rw_off == 1 || g_du.phase != 1 || !g_du.seen_dead || g_du.final) { g_rw.step = 0; return real; }
    if (g_rw.t0 != g_du.t0) { g_rw.t0 = g_du.t0; g_rw.step = 0; g_rw.n = 0; }
    if (g_rw.step == 3) return real;
    uint64_t now = GetTickCount64();
    uint8_t *lc = lobby_obj();
    if (!lc || IsBadReadPtr(lc + 0x2bf8, 12) || IsBadReadPtr(lc + 0x2ca4, 1)) return real;
    if (lc[0x2bf8 + 8] || g_resp_timer_ms >= g_du.t0) {    // winmm's countdown runs / ran for this death: its edge happened
        if (g_rw.step) xlog("respawn watchdog: winmm's respawn countdown started after %d forced tick(s) - off for this death", g_rw.n);
        g_rw.step = 3; return real;
    }
    if (lc[0x2ca4] || local_hp() > 0.0f || now - g_du.t0 < 1500) return real;
    int lives = ((int (*)(void *))VMA(0x18004C120))(lc);
    if (lives <= 0 && lives > -1000) return real;          // no reinforcements: no countdown to start
    if (g_rw.step == 0) {
        uint8_t *me = vdf_player();
        g_rw.step = 1;
        xlog("respawn watchdog: dead %llu ms (winmm in Death %u, state %016llx, team lives %d) and winmm never started its respawn countdown - "
             "replaying its death edge (not dead 1 tick, then dead)", (unsigned long long)(now - g_du.t0), real,
             (unsigned long long)(me ? vdf_state(me) : 0), lives);
        return 0;
    }
    if (++g_rw.n > 400) { xlog("respawn watchdog: winmm still has no countdown after %d forced ticks - given up", g_rw.n); g_rw.step = 3; return real; }
    return 1;
}
static void feature_death_ui(void) {
    execmus_tick();
    dth_tick(g_du.phase, g_du.final);
    static int off = -1, probed, found, armed, tries, dead_was;
    static uint64_t sig_used;              // g_du_edge_ms of the signal already turned into a death screen
    static uint64_t chk;
    uint64_t now = GetTickCount64();
    {   static uint64_t rw_poll;
        if (!rw_poll || now - rw_poll > 2000) {
            rw_poll = now;
            FILE *f = exe_side_open("t2r-no-respawn-watch.txt", "r"); int off = f != NULL; if (f) fclose(f);
            if (off != g_rw_off) { xlog("respawn watchdog: %s", off ? "OFF (t2r-no-respawn-watch.txt)" : "on"); g_rw_off = off; }
            f = exe_side_open("t2r-test-no-death-edge.txt", "r"); int t = f != NULL; if (f) fclose(f);
            if (t != g_rw_test) { xlog("test: no-death-edge %s (winmm never sees our Death state)", t ? "ON" : "off"); g_rw_test = t; }
        }
    }
    if (match_substate() != 6) {
        if (g_du.phase) { xlog("death ui: match state left 6 - death screen off"); du_reset(found); }
        probed = found = armed = tries = dead_was = 0; g_dui_text_alpha = 255; g_dui_black = 0.0f;
        du_dk_reset();
        return;
    }
    if (!probed) {                                        // once per match: the baked widgets are there?
        uint64_t h = hudw("t2rDeath");
        uint8_t *o = g2_ok() && h ? g2_find(h) : NULL;
        if (!o && ++tries < 300) return;
        probed = 1; found = o != NULL;
        xlog("death ui: baked death screen %s (t2rDeath %p)", found ? "found in canvas.hudRoot" : "NOT FOUND (gui2-widgets.pak without it) - off, winmm's death banner stays", (void *)o);
        if (found) {
            du_reset(1);
            du_dk_reset();
            {   FILE *df = exe_side_open("t2r-death-delay.txt", "r"); int v;
                g_du_delay = DU_DELAY_MS;
                if (df) { if (fscanf(df, "%d", &v) == 1 && v >= 0 && v <= 3000) g_du_delay = v; fclose(df); }
                xlog("death ui: instant mode: black %d ms after the kill frame (fade %d ms)%s", g_du_delay, DU_CUT_MS, df ? " (t2r-death-delay.txt)" : "");
                FILE *sf = exe_side_open("t2r-death-screen-delay.txt", "r"); double sv;
                g_du_lead_cfg = 0;                // reverted to the instant death screen + stinger; soft mode only with t2r-death-screen-delay.txt (secs)
                if (sf) { if (fscanf(sf, "%lf", &sv) == 1 && sv >= 0.0 && sv <= 6.0) g_du_lead_cfg = (int)(sv * 1000.0 + 0.5); fclose(sf); }
                xlog("death ui: soft mode: stinger at the death edge, body death visible %d ms (clip length if longer, max %d), fade %d ms, widgets %d ms%s",
                     g_du_lead_cfg, DU_LEAD_MAX_MS, DU_SOFT_CUT_MS, DU_SOFT_UI_MS, sf ? " (t2r-death-screen-delay.txt)" : ""); }
            if (!g_du_tip) g_du_tip = (int)(GetTickCount64() / 1000 % DU_NTIPS) + 1;    // 1-based: 0 = not seeded
            du_tip_image((g_du_tip - 1) % DU_NTIPS);      // the next tip's picture streams in while we are alive (the group is hidden)
        }
    }
    if (!found) return;
    if (ov_off("t2r-no-death-ui.txt", &off, &chk)) { if (g_du.phase) { xlog("death ui: t2r-no-death-ui.txt - off"); du_reset(1); } return; }
    uint8_t *lc = lobby_obj();
    uint8_t *me = vdf_player();
    float hp = local_hp();
    int death_state = me && vdf_state(me) == VDF_DEATH_STATE;
    int dead = (hp > -0.5f && hp <= 0.0f) || death_state;
    int alive = hp > 0.0f && !death_state;
    // (log 13281 / 13306): an E execution on us showed the engine's Death state 25 frames BEFORE its kill frame (hp 1, the
    // victim half playing) - the black came before the gore. While our execution's kill is still pending (g_exec_until) only hp 0
    // or the kill frame's own signal (downed_death_noanim("execution") -> du_edge_note) start the death screen.
    int dead_edge = (hp > -0.5f && hp <= 0.0f) || (death_state && !g_exec_until);
    int ended = lc && !IsBadReadPtr(lc + 0x2ca4, 1) && lc[0x2ca4];
    if (alive) armed = 1;                    // alive once this match: a death edge counts
    if (alive && g_du.phase == 0) du_track_killer(now);
    // perf (death-edge stalls of 220-510 ms): the tip picture (streaming/large PNG) was only set at the match probe and at the edge itself, so every later death of a match
    // made the engine read a new large PNG synchronously on the tick. While alive, the picture of the NEXT death is set once per tip number into the hidden group: it streams in meanwhile.
    { static int pre_tip; if (alive && g_du.phase == 0 && g_du_tip && pre_tip != g_du_tip) { pre_tip = g_du_tip; du_tip_image((g_du_tip - 1) % DU_NTIPS); } }
    if (g_du.phase == 1 && now - g_du.t0 < (uint64_t)(DU_DELAY_MS + DU_CUT_MS + 100)) du_track_killer(now);   // the kill frame's own records (winmm resets them soon)

    // ---- the death edge = the frame the lethal hit was decided on our side: the earliest of the ext's own signal (du_edge_note: a
    // downed death - shot / melee while downed, bleed-out -, the execution kill frame, the molotov burn's lethal hit) and hp 0 / the
    // engine's Death state (a standing kill: the hit takes the hp in its own frame). A downed death can show in hp / state late.
    int sig = g_du_edge_ms && g_du_edge_ms != sig_used && now - g_du_edge_ms < 1500;
    if ((sig || (dead_edge && !dead_was)) && armed && !ended && (g_du.phase == 0 || g_du.phase == 2)) {
        du_reset(0);
        du_track_killer(now);                             // live values first (the death may land in the frame of the killing hit)
        uint64_t t0 = sig ? g_du_edge_ms : now;
        g_du.phase = 1; g_du.t0 = t0; g_du.ph_t0 = now; g_du.cnt = -2; g_du_death_id = now;
        g_du.edge_frame = sig ? g_du_edge_frame : g_frame; g_du.seen_dead = dead;
        if (sig) sig_used = g_du_edge_ms;
        {   static int off_inst = -1; static uint64_t chk_inst;
            int inst = ov_off("t2r-death-screen-instant.txt", &off_inst, &chk_inst);
            int exec = gx_victim_active() || (g_xcam_on && !g_mq_cam) || g_exec_until || (sig && g_du_edge_src && strstr(g_du_edge_src, "xecution"));
            g_du_soft = !inst && !exec && g_du_lead_cfg > 0;
            if (g_du_soft) {
                int lead = g_du_lead_cfg;
                if (g_dr.phase == 1 && g_dr.dur > 0.2f) { int cl = (int)(g_dr.dur * 1000.0f); if (cl > DU_LEAD_MAX_MS) cl = DU_LEAD_MAX_MS; if (cl > lead) lead = cl; }
                g_du_delay = lead; g_du_cut = DU_SOFT_CUT_MS; g_du_ui = DU_SOFT_UI_MS;
            } else { g_du_delay = DU_DELAY_MS; g_du_cut = DU_CUT_MS; g_du_ui = DU_UI_MS; }
            g_du.lead_fit = 0;
            int shiv44 = 0;      // ps44 T6: the shiv rule below set the delay (T6 keeps it)
            // The shock sting must not be cut short by the death screen: a SHIV victim's black waits for the
            // shock sting to play out + 0.5 s (at least 1 s after the kill frame, at most 2.5 s); the death sting / theme follow it. t2r-no-shiv-death-delay.txt = instant
            if (!inst && (g_gx.shiv || g_gx.gshiv) && g_gx.role == 2) {
                static int off_sd = -1; static uint64_t chk_sd;
                if (!ov_off("t2r-no-shiv-death-delay.txt", &off_sd, &chk_sd)) {
                    int d = shivsting_remaining_ms() + 500; if (d < 1000) d = 1000; if (d > 2500) d = 2500;
                    g_du_delay = d;
                    // the death screen for shivs must not come after the full anim ends (static victim), it cuts while there is still motion: the
                    // black is full at least 0.35 s before our victim half ends (log: fist-insta-shiv-stand-front, half over 12 frames before the black)
                    int left = psync_vic_left_ms();
                    if (left >= 0) { int cap = left - g_du_cut - 350; if (cap < 250) cap = 250; if (d > cap) d = cap; g_du_delay = d; }
                    shiv44 = 1;
                    xlog("death ui: shiv victim - the black waits %d ms (shock sting left %d ms + 0.5 s, victim half left %d ms)", d, shivsting_remaining_ms(), left);
                }
            }
            // ps44 T6 (B black at 23.63 s while A's execution runs to ~24.5; A black 76.03 while B's last bat strike lands 76.3-76.5; B 96.97; A 159.47 before any
            // fall): an execution / finisher victim's black came DU_DELAY_MS after the kill frame - the victim never saw the end of the move that killed it (SP death screens
            // show it). A death inside a paired move we play the VICTIM half of: the fade waits until that half
            // has ended or DU_PAIR_HOLD_MS after the kill frame, whichever is first. Only the picture: the respawn timer is not touched. t2r-death-pair-hold-old.txt = old.
#define DU_PAIR_HOLD_MS 1200      // [TUNING ps44] a chosen value, labelled
            // (the shiv rule holds here too: the black is FULL while the body still moves - the fade starts at most left - cut - 350 ms after the kill
            //  frame, never earlier than the old delay; a shiv victim's delay set above is kept as it is)
            // REVERTED to opt-in: the hold read as a regression in play - the death screen came up to a second after the killing blow / shot of
            // every special execution and finisher instead of a few frames after it. Default = DU_DELAY_MS after the kill frame again; the
            // ps44 / ps45 hold only with t2r-death-pair-hold.txt.
            static int off_ph = -1; static uint64_t chk_ph;
            if (!inst && !shiv44 && g_ps.role == 2 && g_ps.ent_vic == SID_PLAYER && ov_off("t2r-death-pair-hold.txt", &off_ph, &chk_ph)) {
                static int off44 = -1; static uint64_t chk44;
                int left = psync_vic_left_ms();
                if (left > 0) {
                    int old44 = ov_off("t2r-death-pair-hold-old.txt", &off44, &chk44);
                    int d = left < DU_PAIR_HOLD_MS ? left : DU_PAIR_HOLD_MS, cap44 = left - g_du_cut - 350;
                    // ps45 (A black card 39.20 s / 74.27 s, B 95.23 s = 0.34 s before the execution clip's end, both screens; log "our half has 904 ms
                    // left: the fade starts after 484 ms" + "black at 563 ms" = the -350 ms shiv margin above): an EXECUTION victim's black is full on the last
                    // frame of our victim half (the attacker's strikes run to the end; the static-victim shiv rule is about a still body, an execution
                    // victim is struck until the end). Finishers keep the margin (finisher deaths read right). t2r-death-exec-end-ps45-old.txt = ps44.
                    {   static int off45 = -1; static uint64_t chk45;
                        if (exec && !ov_off("t2r-death-exec-end-ps45-old.txt", &off45, &chk45)) {
                            cap44 = left - g_du_cut;
                            xlog("death ui: ps45 execution victim - the black is full on our half's last frame (cap %d ms after the kill frame, was %d; t2r-death-exec-end-ps45-old.txt = old)", cap44, cap44 - 350);
                        }
                    }
                    if (d > cap44) d = cap44;      // (below the old delay: the old delay stays - see the d > g_du_delay test)
                    xlog("death ui: died inside paired move u%08x (kind %d) as its victim - our half has %d ms left: the fade starts after %d ms, not %d (ps44 T6, hold max %d ms%s)",
                         g_ps.uid, g_ps.kind, left, old44 || d <= g_du_delay ? g_du_delay : d, g_du_delay, DU_PAIR_HOLD_MS, old44 ? "; OLD: t2r-death-pair-hold-old.txt" : "");
                    if (!old44 && d > g_du_delay) g_du_delay = d;
                }
            }
            xlog("death ui: %s mode (%s)", g_du_soft ? "soft" : "instant", inst ? "t2r-death-screen-instant.txt" : exec ? "execution death, its own camera" : g_du_lead_cfg > 0 ? "default" : "delay 0");
        }
        if (g_cw_deaths < 65535) g_cw_deaths++;                // match stats DEATHS (t2r-ext.c report label 22)
        xlog("death ui: death edge from %s at frame %llu (hp/state %s at frame %llu%s)", sig ? g_du_edge_src : "hp 0 / Death state",
             (unsigned long long)g_du.edge_frame, dead ? "dead" : "not dead yet", (unsigned long long)g_frame,
             sig ? ", the signal's own ms is the clock" : "");
        for (int i = 0; i < DT_N; i++) du_set(&g_du.tr[i], 0.0f, now);
        du_set(&g_du.tr[DT_SPEC_A], 1.0f, now);
        // a signalled death that the engine has not confirmed yet (hp 0 / Death state not seen): the black waits for it - a refused hit
        // must not black the screen of a living player. Confirmed within the delay = exactly the old timing; later = the black starts then
        // (the timeline shifts); never within 600 ms = the screen is dropped (see black_wait below)
        if (dead) du_go(&g_du.tr[DT_BLACK], 1.0f, g_du_delay, g_du_cut, now); else g_du.black_wait = 1;
        w_visible(du_w("t2rDeath.dSpec.dSpecLbl"), 1); w_visible(du_w("t2rDeath.dSpec.dSpecLblB"), 1);
        du_apply(now, 1);
        w_visible(du_w("t2rDeath"), 1);
        int ti = (g_du_tip - 1 + DU_NTIPS) % DU_NTIPS;
        du_tip_image(ti);
        du_text("t2rDeath.dTip.dTipText", du_tip_text(ti));
        g_du_tip = g_du_tip % DU_NTIPS + 1;
        {   // where we died (a player fell through collision and died right after a pipe finisher - the log had no position)
            float lb[16]; const float *l = player_locator(lb);
            xlog("death ui: died (hp %.1f, state %s, downed %d, execution victim %d, xcam %d) at %.2f %.2f %.2f - fade to black after %d ms over %d ms; tip #%d %s \"%.60s\"",
                 hp, death_state ? "Death" : "other", g_downed, gx_victim_active(), g_xcam_on, l ? l[0] : 0.0f, l ? l[1] : 0.0f, l ? l[2] : 0.0f,
                 g_du_delay, g_du_cut, ti, T2R_TIPS[ti].img, du_tip_text(ti));
        }
    }
    if (sig && g_du.phase == 1 && g_du_edge_ms != sig_used) sig_used = g_du_edge_ms;   // (a signal during a running death screen)
    dead_was = dead_edge;
    if (!g_du.phase) return;
    if (g_du.phase == 1 && !g_du.seen_dead && dead) {
        g_du.seen_dead = 1;
        xlog("death ui: hp/state dead seen at frame %llu - %llu frames / %llu ms after the death edge (frame %llu)", (unsigned long long)g_frame,
             (unsigned long long)(g_frame - g_du.edge_frame), (unsigned long long)(now - g_du.t0), (unsigned long long)g_du.edge_frame);
    }
    du_winmm_banner_off();
    uint64_t el = now - g_du.t0;
    if (g_du.black_wait) {
        if (dead) {
            g_du.black_wait = 0;
            if (el > (uint64_t)g_du_delay) { g_du.t0 = now - (uint64_t)g_du_delay; el = (uint64_t)g_du_delay; }
            du_go(&g_du.tr[DT_BLACK], 1.0f, (int)((uint64_t)g_du_delay - el), g_du_cut, now);
            xlog("death ui: death confirmed %llu ms after the edge - black follows", (unsigned long long)(now - g_du.t0));
        } else if (el > 600 || ended) {
            xlog("death ui: the signalled death (%s) was not confirmed in %llu ms (hit refused / undone) - no black, death screen dropped", g_du_edge_src, (unsigned long long)el);
            du_reset(1);
            return;
        } else { du_apply(now, 0); return; }
    }

    // ---- match end: the VICTORY / DEFEAT banner takes priority, the death screen leaves
    if (ended && g_du.phase != 3) {
        g_du.phase = 3; g_du.ph_t0 = now;
        for (int i = 0; i < DT_N; i++) du_go(&g_du.tr[i], 0.0f, 0, DU_END_MS, now);
        xlog("death ui: match ended %llu ms into the death screen - fading out for the end banner", (unsigned long long)el);
    }
    if (g_du.phase == 3) {
        du_apply(now, 0);
        if (now - g_du.ph_t0 > DU_END_MS + 50) { du_reset(1); xlog("death ui: off (match end)"); }
        return;
    }
    // ---- respawn: our black leaves under the respawn's own fade from black
    if (g_du.phase == 1 && !g_du.seen_dead && now - g_du.t0 > 4000)       // the signalled death never came (refused / undone): leave
        { xlog("death ui: the signalled death (%s) never showed in hp / state within 4 s - death screen off", g_du_edge_src); g_du.seen_dead = 1; }
    if (alive && g_du.phase == 1 && g_du.seen_dead) {
        g_du.phase = 2; g_du.ph_t0 = now;
        for (int i = DT_TIP; i < DT_N; i++) du_go(&g_du.tr[i], 0.0f, 0, 120, now);
        du_go(&g_du.tr[DT_BLACK], 0.0f, DU_RESPAWN_HOLD, DU_RESPAWN_MS, now);
        xlog("death ui: respawned %llu ms after the death (black %.2f) - black out over %d ms after %d ms", (unsigned long long)el,
             du_val(&g_du.tr[DT_BLACK], now), DU_RESPAWN_MS, DU_RESPAWN_HOLD);
    }
    if (g_du.phase == 2) {
        du_apply(now, 0);
        if (now - g_du.ph_t0 > DU_RESPAWN_HOLD + DU_RESPAWN_MS + 50) {
            du_reset(1);
            du_dk_reset();                                // a new life: no killer records from the last one
            du_tip_image((g_du_tip - 1) % DU_NTIPS);      // stream the next tip's picture
            execmus_fade("respawned");
            xlog("death ui: off (respawned)");
        }
        return;
    }
    // ---- phase 1: dead
    if (!g_du.logged_black && el >= (uint64_t)DU_LAND) { g_du.logged_black = 1; xlog("death ui: black at %llu ms", (unsigned long long)el); }
    // soft mode: the stinger (and with it the music cut) plays at the death edge; the world stays visible for the body's death
    if (g_du_soft && !g_du.black_wait && !g_du.lead_fit) {   // the clip may start a frame after the edge: its length extends the lead once; the countdown caps it
        if (g_dr.phase == 1 && g_dr.dur > 0.2f && el < 500) {
            g_du.lead_fit = 1;
            int cl = (int)(g_dr.dur * 1000.0f); if (cl > DU_LEAD_MAX_MS) cl = DU_LEAD_MAX_MS;
            if (cl > g_du_delay && el < (uint64_t)g_du_delay) {
                g_du_delay = cl;
                du_set(&g_du.tr[DT_BLACK], 0.0f, now);
                du_go(&g_du.tr[DT_BLACK], 1.0f, (int)(g_du_delay - el), g_du_cut, now);
                xlog("death ui: death clip %s plays %.2f s - fade to black starts at %d ms", g_dr.clip ? g_dr.clip : "?", g_dr.dur, g_du_delay);
            }
        } else if (el >= 500) g_du.lead_fit = 1;
    }
    if (g_du_soft && !g_du.final && !g_du.spec && lc && lc[0x2bf8 + 8] && el < (uint64_t)g_du_delay) {   // respawn timing never gets longer: the screen fits before the countdown's 1
        float rm = *(float *)(lc + 0x2bf8 + 4);
        int room = (int)((rm - DU_FINAL_AT) * 1000.0f) - g_du_cut - g_du_ui;     // ms of lead the countdown allows from now
        int want = (int)el + (room > 0 ? room : 0);
        if (want < g_du_delay) {
            g_du_delay = want;
            du_set(&g_du.tr[DT_BLACK], 0.0f, now);
            du_go(&g_du.tr[DT_BLACK], 1.0f, g_du_delay > (int)el ? g_du_delay - (int)el : 0, g_du_cut, now);
            static uint64_t nl_; if (now - nl_ > 1000) { nl_ = now; xlog("death ui: countdown has %.2f s left - body-death lead shortened to %d ms", rm, g_du_delay); }
        }
    }
    if (g_du_soft && !g_du.sting && !g_du.black_wait) {      // an unconfirmed signalled death waits for the engine's confirmation
        g_du.sting = 1;
        shivsting_cut(40, "death sting"); pullsting_cut(40, "death sting");      // (shiv_sting.c / pullout_sting.c) the shock / pull-out stings make way for the death sting
        int ok = pcm_play_stereo(ds_blob, ds_blob + DS_N, DS_N, 1.0f, DS_RATE);
        xlog("death ui: sting t2-death-stinger-shorter (%.2f s, PCM mixer 2D) %s at the death edge (%llu ms), music now %llx", DS_N / (float)DS_RATE,
             ok ? "playing" : "NOT played (mixer off / voices busy)", (unsigned long long)el, (unsigned long long)music_current());
        dth_arm(ok ? DS_N * 1000 / DS_RATE : 0, 0);     // death drone (death_theme.c): starts now under the sting (t2r-no-death-drone.txt = off)
    }
    if (!g_du.sting && el >= (uint64_t)DU_LAND) {
        g_du.sting = 1;
        shivsting_cut(40, "death sting"); pullsting_cut(40, "death sting");      // (shiv_sting.c / pullout_sting.c) the shock / pull-out stings make way for the death sting
        int xcue = exmus_live() || g_exmus_pend.at != 0;
        int ok = exmus_live() ? (xlog("death ui: no death sting - the execution music plays"), 0) : pcm_play_stereo(ds_blob, ds_blob + DS_N, DS_N, 1.0f, DS_RATE);   // special execution deaths have no sting
        xlog("death ui: sting t2-death-stinger-shorter (%.2f s, PCM mixer 2D) %s at %llu ms, music now %llx", DS_N / (float)DS_RATE,
             ok ? "playing" : "NOT played (mixer off / voices busy)", (unsigned long long)el, (unsigned long long)music_current());
        dth_arm(ok ? DS_N * 1000 / DS_RATE : 0, xcue);     // death drone (death_theme.c): starts now, under the sting / the execution victim cue
    }
    if (!g_du.filled && el + 100 >= (uint64_t)DU_LAND) { g_du.filled = 1; du_fill_card(now); du_count(lc, 1); }
    if (g_du.filled) du_count(lc, 0);
    if (el >= (uint64_t)DU_LAND && !g_du.ui_in && !g_du.final && !g_du.spec) {   // the death screen comes up over the black
        g_du.ui_in = 1;
        // (the execution music keeps playing over the death screen - its best moment is mid-cue; it ends at respawn)
        du_go(&g_du.tr[DT_TIP], 1.0f, 0, g_du_ui, now); du_go(&g_du.tr[DT_CARD], 1.0f, 0, g_du_ui, now);
        du_go(&g_du.tr[DT_COUNT], 1.0f, 0, g_du_ui, now);
        xlog("death ui: tip + KILLED BY + countdown fading in at %llu ms", (unsigned long long)el);
    }
    int run = lc && lc[0x2bf8 + 8];
    float rem = lc ? *(float *)(lc + 0x2bf8 + 4) : 0.0f;
    // ---- countdown at 1: fade to black (the respawn's own fade from black follows)
    // On the last respawn, if you died at the same time as someone else you got stuck on a black screen at 0. The
    // team's last reinforcement went to the teammate whose countdown ended first (winmm spends it at the respawn): ours then never
    // respawns, but this fade to black (a respawn's own fade follows) had already started and nothing ever lifted it. No countdown
    // fade once the team has no lives; and a fade that was started, with the timer gone and no respawn, is taken back (below).
    int lives = lc ? ((int (*)(void *))VMA(0x18004C120))(lc) : 1;
    int nolives = lives <= 0 && lives > -1000;
    if (!g_du.final && run && rem <= DU_FINAL_AT && el >= (uint64_t)DU_LAND && !nolives) {
        g_du.final = 1; g_du.final_t0 = now;
        du_go(&g_du.tr[DT_BLACK], 1.0f, 0, DU_FINAL_MS, now);
        for (int i = DT_TIP; i < DT_N; i++) if (i != DT_SPEC_A && i != DT_SPEC_B) du_go(&g_du.tr[i], 0.0f, 0, DU_FINAL_MS - 50, now);
        xlog("death ui: countdown at 1 (remaining %.2f s, %s) - fade to black over %d ms", rem, g_du.spec ? "spectating" : "death screen", DU_FINAL_MS);
    }
    if (g_du.final && !run && !alive && now - g_du.final_t0 > 3000) {   // the countdown ended and no respawn came (no lives, or the grant is late)
        g_du.final = 0; g_du.ui_in = 0;
        du_go(&g_du.tr[DT_BLACK], 1.0f, 0, 100, now);
        xlog("death ui: countdown ended with no respawn (team lives %d) - death screen back (%s), spectate offered", lives, nolives ? "NO REINFORCEMENTS" : "RESPAWNING");
    }
    // ---- spectate a teammate (button), and back
    int mate = -1;
    int avail = !g_du.final && el >= (uint64_t)(DU_LAND + g_du_ui) && du_mate_alive(&mate) && (!run || rem > DU_SPEC_MIN_S);
    if (!g_du.final) du_go(&g_du.tr[DT_SPEC], avail ? 1.0f : 0.0f, 0, 250, now);
    int press = du_button();
    if (avail && !g_du.spec && !g_du.auto_spec && !run && nolives) {   // 2013: out of reinforcements = you watch your team (no button needed)
        g_du.auto_spec = 1; press = 1;
        xlog("death ui: no reinforcements left - spectating teammate slot %d automatically", mate);
    }
    if (avail && press && now - g_du.spec_t0 > 400) {
        g_du.spec = !g_du.spec; g_du.spec_t0 = now;
        if (g_du.spec) {
            if (lc && !lc[0x2c44]) {          // winmm's spectate (as its out-of-lives path sets it), first pick on its next tick
                lc[0x2c44] = 1;
                *(float *)(lc + 0x2c48) = 2.9f;
                *(int32_t *)(lc + 0x2c4c) = -1;
                *(int32_t *)(lc + 0x2c50) = 0;
                lc[0x2c54] = 0;
                *(volatile uint8_t *)VMA(0x180162914) = 0;
            }
            du_go(&g_du.tr[DT_TIP], 0.0f, 0, DU_SPEC_OUT_MS, now); du_go(&g_du.tr[DT_CARD], 0.0f, 0, DU_SPEC_OUT_MS, now);
            du_go(&g_du.tr[DT_BLACK], 0.0f, DU_SPEC_LIFT, DU_SPEC_LIFT_MS, now);
            du_go(&g_du.tr[DT_SPEC_A], 0.0f, 0, 200, now); du_go(&g_du.tr[DT_SPEC_B], 1.0f, 150, 200, now);
            xlog("death ui: spectate ON at %llu ms (teammate slot %d alive; winmm spectate %d, target %d) - tip + card out, black lifts at +%d ms",
                 (unsigned long long)el, mate, lc ? lc[0x2c44] : -1, lc ? *(int32_t *)(lc + 0x2c4c) : -9, DU_SPEC_LIFT);
        } else {
            du_go(&g_du.tr[DT_BLACK], 1.0f, 0, DU_BACK_MS, now);
            du_go(&g_du.tr[DT_TIP], 1.0f, DU_BACK_MS, DU_UI_MS, now); du_go(&g_du.tr[DT_CARD], 1.0f, DU_BACK_MS, DU_UI_MS, now);
            du_go(&g_du.tr[DT_SPEC_A], 1.0f, 150, 200, now); du_go(&g_du.tr[DT_SPEC_B], 0.0f, 0, 200, now);
            xlog("death ui: spectate OFF at %llu ms - back to the death screen", (unsigned long long)el);
        }
    }
    if (g_du.spec && !g_du.final) {           // the teammate died / left while we watch: back to the death screen
        if (avail || (run && rem <= DU_SPEC_MIN_S)) g_du.mate_lost_t0 = 0;
        else if (!g_du.mate_lost_t0) g_du.mate_lost_t0 = now;
        else if (now - g_du.mate_lost_t0 > 600) {
            g_du.spec = 0; g_du.spec_t0 = now; g_du.mate_lost_t0 = 0;
            du_go(&g_du.tr[DT_BLACK], 1.0f, 0, DU_BACK_MS, now);
            du_go(&g_du.tr[DT_TIP], 1.0f, DU_BACK_MS, DU_UI_MS, now); du_go(&g_du.tr[DT_CARD], 1.0f, DU_BACK_MS, DU_UI_MS, now);
            du_go(&g_du.tr[DT_SPEC_A], 1.0f, 150, 200, now); du_go(&g_du.tr[DT_SPEC_B], 0.0f, 0, 200, now);
            g_du.auto_spec = 0;
            xlog("death ui: no teammate to watch any more - back to the death screen");
        }
    }
    // ---- death-screen store: the backpack's store tab while dead (2013)
    du_store_tick(now, g_du.ui_in && !g_du.final && el >= (uint64_t)(DU_LAND + g_du_ui) && !nolives && (!run || rem > DU_STORE_MIN_S));
    // ---- spectating bar: who we watch + the switch prompt; LMB / RT = next living teammate
    {
        static int shown_slot = -2;
        int cur = g_du.spec && lc && lc[0x2c44] && !IsBadReadPtr(lc + 0x2c4c, 4) ? *(int32_t *)(lc + 0x2c4c) : -1;
        int ml[T2R_MAX_PEERS], nm = g_du.spec ? du_mates(ml, T2R_MAX_PEERS) : 0, valid = 0;
        for (int i = 0; i < nm; i++) if (ml[i] == cur) valid = 1;
        if (!g_du.spec) { du_switch_button(1); shown_slot = -2; }
        else {
            int dir = du_switch_button(0);
            static uint64_t last_dbg; if (dir && now - last_dbg > 300) { last_dbg = now; xlog("death ui: switch press dir %d (cur %d, %d living teammates, since-on %llu ms, pf %.2f, final %d)", dir, cur, nm, (unsigned long long)(now - g_du.spec_t0), g_du_pf, g_du.final); }
            if (dir && now - g_du.spec_t0 > 500 && g_du_pf > 0.99f && nm > 0 && !g_du.final) {
                int nx = dir > 0 ? ml[0] : ml[nm - 1];
                if (dir > 0) { for (int i = 0; i < nm; i++) if (ml[i] > cur) { nx = ml[i]; break; } }       // the next slot up, wrapping
                else { for (int i = nm - 1; i >= 0; i--) if (ml[i] < cur) { nx = ml[i]; break; } }          // the next slot down, wrapping
                if (nx != cur && lc && lc[0x2c44]) {
                    // winmm drives the spectate camera (FUN_180039090) only while its timer +0x2c48 is >= the 3 s period (decomp_spec3.c:
                    // "if (timer < period) goto skip"); zeroing it (the old code) froze the camera on the old view for 3 s = "switch does
                    // nothing". Set it past the period: the next tick re-tests the new target (spectate_ok) and drives its camera.
                    *(int32_t *)(lc + 0x2c4c) = nx; *(float *)(lc + 0x2c48) = SPEC_PERIOD_MS / 1000.0f + 0.1f; *(volatile uint8_t *)VMA(0x180162914) = 0;
                    xlog("death ui: spectate switch %d -> %d (%d living teammates)", cur, nx, nm);
                    cur = nx; valid = 1;
                } else if (nx == cur) xlog("death ui: switch press ignored: only teammate %d is watchable", cur);
            }
        }
        if (valid) {
            typedef uint8_t *(*fn_peer)(uint32_t);
            uint8_t *p = ((fn_peer)t2r_peer)((uint32_t)cur);
            const char *nmx = p && !IsBadReadPtr(p + 6, 2) ? (const char *)(p + 6) : NULL;
            char b[48]; snprintf(b, sizeof b, "%.40s", nmx && nmx[0] ? nmx : "TEAMMATE");
            db_text_w(du_w("t2rDeath.dSpecBar.dSpecNm"), du_w("t2rDeath.dSpecBar.dSpecNmB"), b);
            if (cur != shown_slot) { shown_slot = cur; xlog("death ui: spectating slot %d '%s'", cur, b); }
        }
        if (!g_du.final) {
            du_go(&g_du.tr[DT_BAR], g_du.spec && valid ? 1.0f : 0.0f, 0, g_du.spec && valid ? 250 : 150, now);
            du_go(&g_du.tr[DT_SWITCH], g_du.spec && valid && nm >= 2 ? 1.0f : 0.0f, 0, 200, now);
        }
    }
    du_apply(now, 0);
}
// the victim / down camera holds until the black is full (xcam weights)
static int du_cam_hold(void) { return g_du.phase == 1 && !g_du.logged_black && !g_du.spec; }
