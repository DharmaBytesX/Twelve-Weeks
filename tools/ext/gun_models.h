// gun_models.h - the gun models a player can pick on CUSTOMIZE (its weapon categories): the list, the saved lines and the wire message (pure code, no
// game calls: tests/test_gun_models.py compiles it). Used by customize_core.h (profile file), gun_models.c (matches) and
// customize_weapons.c (the page). The paks: tools/features/gun_models.py (the test compares the actors).
//
// Profile line:  gun <weapon id> <model key>      (a gun without a line, an unknown key = STANDARD)
// Wire (MSG_GUN_MODELS, GM_MSG_LEN bytes): [0] GM_VER  [1..2] u16 table id (the lists must match, else ignored)  [3] counter
//   [4..] one byte per gun of GM_GUN: the model's number
// icon = the gun bar's picture (the game's HUD picture of the gun). A model card shows a 3D render: icons/czw-<weapon id>-<model key>.png
// (tools/models/gun_cards.py).
// Models are append-only inside a gun (the number goes over the wire); another list = another table id.
#pragma once
#include <stdint.h>
#include <stdio.h>
#include <string.h>

#define GM_VER 1
#define GM_NMODEL 5                     // most models of one gun
#ifndef CZ_API
#define CZ_API static
#endif
#define GMF_SHORT 1                     // the standard actor without its free long barrel part (the revolver)
#define GMF_BOW 2                       // lies with its limbs along the bench; len = its height
// a model's own frame: z forward (muzzle), y up, x thin. yc / zc = its middle, len = its length, half / half2 = how far it reaches to
// +x / -x (it lies on the +x side, flipped on the other), hy = half its height, for a bow half its depth z (LOD 0 meshes without the parts the
// gun hides). my / mz = metres its muzzle is above / before the standard model's. mag = the magazine prop in the hand
// while reloading when it is not the standard model's. lamp = the bench lamps' strength for a light coloured model (0 = 1): the lamps are made for
// dark guns, and pale wood or paint burns out under them (measured: mean brightness of the non-metal base colour, standard long guns 0.02 to 0.08)
typedef struct { const char *key, *label, *actor; float yc, zc, len, half, half2, hy, my, mz; const char *mag; uint8_t flags; float lamp; } gm_model_t;
typedef struct { const char *weapon, *name, *icon; int n; gm_model_t m[GM_NMODEL]; } gm_gun_t;

#define GM_IC "streaming/t2r/icons/"
#define GM_HUD "hud/weapons/guns/"
static const gm_gun_t GM_GUN[] = {
    {"pistol-beretta", "9MM PISTOL", GM_IC "colt.png", 3, {
        {"standard", "STANDARD", "pistol-beretta", 0.016f, 0.060f, 0.216f, 0.019f, 0.019f, 0.081f, 0, 0, NULL, 0},
        {"beretta", "BERETTA", "t2r-wm-beretta", 0.020f, 0.076f, 0.215f, 0.018f, 0.018f, 0.070f, 0.001f, 0.018f, NULL, 0},
        {"cz75", "CZ75", "pistol-cz75-dina", 0.012f, 0.054f, 0.203f, 0.016f, 0.016f, 0.069f, -0.008f, -0.009f, NULL, 0}}},
    {"pistol-revolver-taurus", "REVOLVER", GM_HUD "pistol-revolver-taurus/revolver-brl.png", 3, {
        {"standard", "STANDARD", "pistol-revolver-taurus", 0.030f, 0.088f, 0.253f, 0.019f, 0.019f, 0.076f, 0, 0, NULL, 0},
        {"short", "SHORT BARREL", "pistol-revolver-taurus", 0.030f, 0.065f, 0.207f, 0.019f, 0.019f, 0.076f, 0, 0, NULL, GMF_SHORT},
        {"scar", "SERAPHITE", "pistol-revolver-scar", 0.026f, 0.094f, 0.249f, 0.020f, 0.020f, 0.079f, 0.005f, 0.045f, NULL, 0}}},
    {"pistol-cz75-enforcer", "ENFORCER", GM_IC "cz75.png", 3, {
        {"standard", "STANDARD", "pistol-deagle-mp", 0.018f, 0.085f, 0.297f, 0.023f, 0.023f, 0.085f, 0, 0, NULL, 0},
        {"1911-silver", "1911 SILVER", "pistol-colt-1911-silver", 0.019f, 0.076f, 0.232f, 0.017f, 0.015f, 0.074f, 0.001f, -0.036f, NULL, 0},
        {"1911-dark", "1911 DARK", "pistol-colt-1911-dark", 0.019f, 0.076f, 0.232f, 0.017f, 0.015f, 0.074f, 0.001f, -0.036f, NULL, 0}}},
    {"rifle-m14-semi", "SEMI-AUTO RIFLE", GM_IC "m14.png", 4, {
        {"standard", "STANDARD", "rifle-m14-dark", 0.021f, 0.233f, 1.051f, 0.026f, 0.028f, 0.100f, 0, 0, NULL, 0},
        {"model-81", "MODEL 81", "rifle-remington-81", 0.006f, 0.199f, 0.964f, 0.025f, 0.028f, 0.091f, 0.004f, -0.078f, "rifle-remington-81-mag", 0},
        {"mini-14", "MINI-14", "rifle-mini-14-wood", 0.025f, 0.207f, 1.004f, 0.027f, 0.028f, 0.102f, 0.030f, -0.051f, "rifle-mini-14-mag", 0, 0.55f},
        {"marksman", "MARKSMAN", "t2r-m14-no-scope", 0.021f, 0.233f, 1.051f, 0.030f, 0.030f, 0.100f, 0, 0, NULL, 0}}},
    {"rifle-mpx5", "FULL-AUTO RIFLE", GM_HUD "rifle-mpx5/mpx5.png", 1, {
        {"standard", "STANDARD", "rifle-mpx5", -0.002f, 0.197f, 0.632f, 0.034f, 0.035f, 0.151f, 0, 0, NULL, 0}}},
    {"rifle-burst", "BURST RIFLE", GM_IC "burst-rifle.png", 1, {
        {"standard", "STANDARD", "rifle-brst", 0.043f, 0.146f, 0.820f, 0.027f, 0.033f, 0.114f, 0, 0, NULL, 0}}},
    {"rifle-remington-bolt", "HUNTING RIFLE", GM_HUD "rifle-remington-bolt/remington-bolt.png", 1, {
        {"standard", "STANDARD", "rifle-remington-bolt", 0.047f, 0.243f, 1.092f, 0.049f, 0.031f, 0.129f, 0, 0, NULL, 0}}},
    {"rifle-frontier", "FRONTIER RIFLE", GM_IC "frontier.png", 2, {
        {"standard", "STANDARD", "rifle-marlin-lever", 0.000f, 0.217f, 1.036f, 0.026f, 0.023f, 0.103f, 0, 0, NULL, 0},
        {"long", "LONG BARREL", "rifle-winchester-lever", 0.002f, 0.319f, 1.201f, 0.026f, 0.023f, 0.101f, 0.011f, 0.185f, NULL, 0, 0.65f}}},
    {"rifle-vintage", "VINTAGE RIFLE", GM_IC "vintage-rifle.png", 2, {
        {"standard", "STANDARD", "rifle-bolt-scar", 0.031f, 0.229f, 1.030f, 0.025f, 0.020f, 0.117f, 0, 0, NULL, 0},
        {"m24", "M24", "rifle-bolt-m24", 0.030f, 0.249f, 1.082f, 0.026f, 0.026f, 0.111f, 0.003f, 0.047f, NULL, 0, 0.5f}}},
    {"shotgun-tactical", "TACTICAL SHOTGUN", GM_IC "tac-shotgun.png", 2, {
        {"standard", "STANDARD", "shotgun-pump-stock-black", 0.029f, 0.229f, 0.907f, 0.024f, 0.023f, 0.103f, 0, 0, NULL, 0},
        {"old", "FULL STOCK", "t2r-shotgun-tactical-old", 0.003f, 0.198f, 0.967f, 0.028f, 0.023f, 0.082f, 0, 0, NULL, 0}}},
    {"shotgun-remington-pump", "PUMP SHOTGUN", GM_HUD "shotgun-remington-pump/remington-pump.png", 3, {
        {"standard", "STANDARD", "shotgun-remington-pump", -0.003f, 0.168f, 0.930f, 0.027f, 0.022f, 0.095f, 0, 0, NULL, 0},
        {"sawed-off", "SAWED-OFF", "shotgun-remington-pump-sawedoff", -0.006f, 0.102f, 0.772f, 0.027f, 0.022f, 0.089f, 0, -0.145f, NULL, 0},
        {"stock", "FULL STOCK", "shotgun-pump-stock", 0.003f, 0.198f, 0.967f, 0.028f, 0.023f, 0.082f, 0, 0.020f, NULL, 0}}},
    {"shotgun-baserri-over-under", "DOUBLE BARREL", GM_IC "double-barrel.png", 3, {
        {"standard", "STANDARD", "shotgun-dbl-barrel-abby", 0.001f, 0.125f, 0.826f, 0.030f, 0.030f, 0.088f, 0, 0, NULL, 0},
        {"scar", "SERAPHITE", "shotgun-dbl-barrel-scar", 0.001f, 0.226f, 1.028f, 0.030f, 0.030f, 0.088f, 0, 0.201f, NULL, 0},
        {"over-under", "OVER-UNDER", "shotgun-baserri-over-under", 0.005f, 0.223f, 0.968f, 0.028f, 0.025f, 0.085f, -0.007f, 0.168f, NULL, 0}}},
    {"bow-ellie", "BOW", GM_HUD "bow-ellie/bow.png", 2, {
        {"standard", "STANDARD", "bow-ellie", 0.039f, -0.022f, 1.152f, 0.030f, 0.033f, 0.090f, 0, 0, NULL, GMF_BOW, 0.85f},
        {"lev", "SERAPHITE", "bow-lev", 0.035f, -0.027f, 1.087f, 0.022f, 0.017f, 0.056f, 0, 0, NULL, GMF_BOW, 0.7f}}},
};
#define GM_NGUN ((int)(sizeof GM_GUN / sizeof *GM_GUN))
#define GM_NGUN_C 13                    // = GM_NGUN (array sizes; _Static_assert below)
_Static_assert(sizeof GM_GUN / sizeof *GM_GUN == GM_NGUN_C, "GM_NGUN_C is not the number of guns");
#define GM_MSG_LEN (4 + GM_NGUN_C)

CZ_API int gm_gun_of(const char *weapon) { for (int i = 0; i < GM_NGUN; i++) if (!strcmp(GM_GUN[i].weapon, weapon)) return i; return -1; }
CZ_API int gm_model_of(int g, const char *key) {
    if (g < 0 || g >= GM_NGUN) return -1;
    for (int i = 0; i < GM_GUN[g].n; i++) if (!strcmp(GM_GUN[g].m[i].key, key)) return i;
    return -1;
}
// FNV-1a over every weapon, key and actor: both sides hold the same lists
CZ_API uint16_t gm_table_id(void) {
    uint32_t h = 2166136261u;
    for (int g = 0; g < GM_NGUN; g++) {
        for (const char *c = GM_GUN[g].weapon; *c; c++) h = (h ^ (uint8_t)*c) * 16777619u;
        for (int i = 0; i < GM_GUN[g].n; i++) {
            for (const char *c = GM_GUN[g].m[i].key; *c; c++) h = (h ^ (uint8_t)*c) * 16777619u;
            for (const char *c = GM_GUN[g].m[i].actor; *c; c++) h = (h ^ (uint8_t)*c) * 16777619u;
        }
        h = (h ^ 0xffu) * 16777619u;
    }
    return (uint16_t)(h ^ h >> 16);
}
// "gun <weapon> <key>": 1 = taken
CZ_API int gm_parse_line(const char *line, uint8_t *pick) {
    char w[40], k[24];
    if (sscanf(line, "gun %39s %23s", w, k) != 2) return 0;
    int g = gm_gun_of(w), m = gm_model_of(g, k);
    if (m < 0) return 0;
    pick[g] = (uint8_t)m;
    return 1;
}
// the file's lines (STANDARD writes none); returns the length written (as snprintf: may be over cap)
CZ_API int gm_format(const uint8_t *pick, char *out, int cap) {
    int n = 0;
    for (int g = 0; g < GM_NGUN; g++)
        if (pick[g] && pick[g] < GM_GUN[g].n) n += snprintf(n < cap ? out + n : NULL, n < cap ? (size_t)(cap - n) : 0, "gun %s %s\n", GM_GUN[g].weapon, GM_GUN[g].m[pick[g]].key);
    return n;
}
CZ_API int gm_msg(const uint8_t *pick, uint8_t counter, uint8_t *b) {
    uint16_t id = gm_table_id();
    b[0] = GM_VER; b[1] = (uint8_t)id; b[2] = (uint8_t)(id >> 8); b[3] = counter;
    for (int g = 0; g < GM_NGUN; g++) b[4 + g] = pick[g] < GM_GUN[g].n ? pick[g] : 0;
    return GM_MSG_LEN;
}
// 0 = rejected (length, version, list, a number out of range): the caller keeps what it had
CZ_API int gm_recv(const uint8_t *b, int len, uint8_t *pick) {
    if (len < GM_MSG_LEN || b[0] != GM_VER || (uint16_t)(b[1] | b[2] << 8) != gm_table_id()) return 0;
    for (int g = 0; g < GM_NGUN; g++) if (b[4 + g] >= GM_GUN[g].n) return 0;
    memcpy(pick, b + 4, GM_NGUN_C);
    return 1;
}
