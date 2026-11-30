// harness of tools/ext/spawn_fallback.h (respawn pick when no spawner passes the hard rules); run by test_spawn_fallback.py.
// The cases are real 'spawn pick:   candidates' lines from host logs (Rn:enemy m/rating + S seen, P predicted, H seen in the last 12 s, x failed a
// hard rule); the old pick is noted next to each.
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include "../ext/spawn_fallback.h"
static int fails;
#define CHECK(c, ...) do { if (!(c)) { fails++; printf("FAIL line %d: ", __LINE__); printf(__VA_ARGS__); printf("\n"); } } while (0)

static spf_cand C[64];
static int R[64];
static int parse(const char *s) {
    int n = 0;
    while ((s = strchr(s, 'R')) != NULL) {
        int r, d, sc, used = 0;
        if (sscanf(s, "R%d:%d/%d%n", &r, &d, &sc, &used) != 3) { s++; continue; }
        s += used;
        memset(&C[n], 0, sizeof C[n]);
        C[n].den = (float)d; C[n].score = (float)sc; R[n] = r;
        while (*s && *s != ' ') { if (*s == 'S') C[n].seen = 1; if (*s == 'P' || *s == 'H') C[n].exposed = 1; s++; }
        n++;
    }
    return n;
}
static int pick(const char *s, float cap) { int n = parse(s); int i = spf_pick(C, n, cap); return i < 0 ? -1 : R[i]; }

int main(void) {
    // danyall host, old pick R7 (17 m, seen): R5 25 m unseen was free
    CHECK(pick("R1:13/28x R3:13/-15Hx R5:25/13x R7:17/-32SHx R12:15/-11SHx R19:14/-23SHx R37:15/-24SHx R38:17/-13SHx R45:13/31x", 41) == 5, "case R7");
    // old pick R48 (12 m, the teammate pull): R5 21 m
    CHECK(pick("R3:14/-9SHx R5:21/28x R6:16/-4SHx R12:20/-2SHx R17:15/-5SHx R23:15/-7SHx R27:16/2SHx R38:14/-19SHx R40:16/-6SHx R48:12/47x", 41) == 5, "case R48");
    // old pick R38 (19 m, seen, rating 183 from the teammate pull): R5 20 m unseen
    CHECK(pick("R5:20/63x R7:15/56x R19:13/19SHx R26:19/8SHx R27:20/12SHx R37:15/112SHx R38:19/183SHx R45:15/91x", 41) == 5, "case R38");
    // old pick R28 (16 m, seen, random draw): all seen, R9 28 m is farthest
    CHECK(pick("R8:25/-2SHx R9:28/41SHx R10:22/6SHx R28:16/11SHx R33:15/7SHx R35:20/-3SHx", 41) == 9, "case R28");
    // old pick R9 (31 m, seen): R5 23 m unseen beats the seen 31 and 35 m ones
    CHECK(pick("R5:23/79x R6:17/-3SHx R8:19/27SHx R9:31/149SHx R12:17/45Hx R17:20/32Hx R19:12/18x R30:16/129SHx R31:16/78SHx R32:25/65SHx R33:35/61SHx R36:15/96SHx R38:16/5SHx R48:17/48x", 41) == 5, "case R9");
    // the distance counts only up to the cap: far but seen (80 m) loses to unseen at the cap
    CHECK(pick("R1:80/10SHx R2:45/0x", 41) == 2, "cap");
    // within 1 m of safety the normal rating decides
    CHECK(pick("R1:22/10x R2:22/50x R3:21/90x", 41) == 3, "tie within 1 m -> rating");
    CHECK(pick("R1:22/10x R2:20/90x", 41) == 1, "2 m safer wins over rating");
    // a fresh death nearby costs 10 m
    parse("R1:24/0x R2:20/0x"); C[0].near_death = 1;
    CHECK(R[spf_pick(C, 2, 41)] == 2, "near death");
    CHECK(spf_pick(C, 0, 41) == -1, "no candidate");
    if (!fails) printf("ALL OK\n");
    return fails ? 1 : 0;
}
