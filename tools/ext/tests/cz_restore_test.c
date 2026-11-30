// gcc -O1 -Wall -Wextra -o cz_restore_test tests/cz_restore_test.c && ./cz_restore_test   (from tools/ext)
// The unlock progress restore (cz_restore.h): parsing, map names, the per-faction sum rule, and that nothing is ever lowered.
#include <stdint.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include "../customize_items.h"
#include "../customize_core.h"
#include "../cz_restore.h"

static int fails;
#define CHECK(c) do { if (!(c)) { printf("FAIL line %d: %s\n", __LINE__, #c); fails++; } } while (0)

static int lbl(const char *key) { for (int i = 1; i < CZ_NLBL; i++) if (CZ_LBL_KEY[i] && !strcmp(CZ_LBL_KEY[i], key)) return i; return -1; }
static int umap(const char *key) { for (int m = 0; m < CZ_NUMAP; m++) if (!strcmp(CZ_UMAP_KEY[m], key)) return m; return -1; }

static const char *REPLY =
    "v=1\n"
    "matches\t39\n"
    "wins\t22\n"
    "flawless\t3\n"
    "streak\t11\n"
    "count\t1\t328\n"
    "count\t2\t274\n"
    "count\t21\t314\n"              // label 21 has no file key: ignored
    "count\t99\t5\n"                // out of range: ignored
    "best\t1\t13\n"
    "best\t4\t6\n"
    "mapwin\tCAPITOL HILL SHOPS\t4\n"
    "mapwin\tSUPERMARKET\t2\n"
    "mapwin\tHILLSIDE\t1\n"
    "mapwin\tBOOKSTORE (PART I)\t9\n"   // not a customize map: ignored
    "mapwin\t\t3\n"                 // empty: ignored
    "future\tthing\t1\n"            // unknown kind: ignored
    "matches\tnotanumber\n";        // parses as 0 -> would overwrite to 0, so it must stay LAST to test it does not lower anything below

int main(void) {
    cz_srv_t s;
    // 1. parse
    CHECK(cz_srv_parse(&s, REPLY) == 1);
    CHECK(s.matches == 0);                       // the bad last line set 0 (and merge must never lower because of it)
    CHECK(s.wins == 22 && s.flawless == 3 && s.streak == 11);
    CHECK(s.cnt[1] == 328 && s.cnt[2] == 274);
    CHECK(s.cnt[21] == 0);
    CHECK(s.best[1] == 13 && s.best[4] == 6);
    CHECK(s.mw[umap("capitol-shops")] == 4);
    CHECK(s.mw[umap("jackson-market")] == 2);    // SUPERMARKET
    CHECK(s.mw[umap("wilds-houses")] == 1);      // HILLSIDE
    int sum = 0; for (int m = 0; m < CZ_NUMAP; m++) sum += (int)s.mw[m];
    CHECK(sum == 7);
    CHECK(cz_srv_parse(&s, "matches\t5\n") == 0); // no v=1: not ok
    CHECK(cz_srv_parse(&s, "") == 0);
    CHECK(cz_srv_parse(&s, "v=1\r\nwins\t4\r\n") == 1 && s.wins == 4);   // CRLF

    // 2. a player who lost everything: both factions empty -> the side they play gets it all, the other side nothing
    cz_profile_t p;
    memset(&p, 0, sizeof p);
    cz_srv_parse(&s, REPLY);
    s.matches = 39;
    char log[400];
    int n = cz_srv_merge(&p, 0, &s, log, sizeof log);
    CHECK(n > 0);
    CHECK(p.fs[0].st[CZK_MATCHES] == 39 && p.fs[0].st[CZK_WINS] == 22 && p.fs[0].st[CZK_FLAWLESS] == 3 && p.fs[0].st[CZK_STREAK] == 11);
    CHECK(p.fs[0].cnt[lbl("downs")] == 328 && p.fs[0].best[lbl("downs")] == 13);
    CHECK(p.fs[0].mw[umap("capitol-shops")] == 4);
    CHECK(p.fs[1].st[CZK_MATCHES] == 0 && p.fs[1].cnt[1] == 0 && p.fs[1].mw[umap("capitol-shops")] == 0);
    printf("lost-all merge: %d raised:%s\n", n, log);

    // 3. a player who never lost anything: local wlf + scar = server -> nothing new
    memset(&p, 0, sizeof p);
    p.fs[0].st[CZK_MATCHES] = 30; p.fs[1].st[CZK_MATCHES] = 9;
    p.fs[0].st[CZK_WINS] = 15; p.fs[1].st[CZK_WINS] = 7;
    p.fs[0].st[CZK_FLAWLESS] = 2; p.fs[1].st[CZK_FLAWLESS] = 1;
    p.fs[0].st[CZK_STREAK] = 11;
    p.fs[0].cnt[1] = 300; p.fs[1].cnt[1] = 28; p.fs[0].cnt[2] = 200; p.fs[1].cnt[2] = 74;
    p.fs[0].best[1] = 13; p.fs[0].best[4] = 6;
    p.fs[0].mw[umap("capitol-shops")] = 3; p.fs[1].mw[umap("capitol-shops")] = 1;
    p.fs[0].mw[umap("jackson-market")] = 2; p.fs[1].mw[umap("wilds-houses")] = 1;
    cz_profile_t before = p;
    n = cz_srv_merge(&p, 0, &s, log, sizeof log);
    CHECK(n == 0);
    CHECK(!memcmp(&before, &p, sizeof p));
    n = cz_srv_merge(&p, 1, &s, log, sizeof log);
    CHECK(n == 0);                               // maxima the WLF side already holds stay on the WLF side
    printf("never-lost merge on scar: %d raised:%s\n", n, log);

    // 4. never lowered: local far above the server
    memset(&p, 0, sizeof p);
    p.fs[1].st[CZK_MATCHES] = 500; p.fs[1].cnt[1] = 9000; p.fs[1].best[1] = 40; p.fs[1].mw[0] = 77;
    before = p;
    cz_srv_merge(&p, 1, &s, log, sizeof log);
    CHECK(p.fs[1].st[CZK_MATCHES] == 500 && p.fs[1].cnt[1] == 9000 && p.fs[1].best[1] == 40 && p.fs[1].mw[0] == 77);

    // 5. half lost: wlf kept, scar (the side they play) dropped -> scar gets server - wlf
    memset(&p, 0, sizeof p);
    p.fs[0].st[CZK_MATCHES] = 10; p.fs[0].cnt[1] = 100;
    cz_srv_merge(&p, 1, &s, log, sizeof log);
    CHECK(p.fs[1].st[CZK_MATCHES] == 29 && p.fs[1].cnt[1] == 228 && p.fs[0].st[CZK_MATCHES] == 10);

    // 6. bad input
    CHECK(cz_srv_merge(&p, 2, &s, log, sizeof log) == 0);
    CHECK(cz_srv_merge(&p, -1, &s, log, sizeof log) == 0);
    cz_srv_t bad; memset(&bad, 0, sizeof bad);
    CHECK(cz_srv_merge(&p, 0, &bad, log, sizeof log) == 0);
    CHECK(cz_srv_parse(&s, "v=1\ncount\t1\t99999999999\n") && s.cnt[1] == 1000000);   // capped like cz_parse

    printf(fails ? "cz_restore_test: %d FAILED\n" : "cz_restore_test: all ok\n", fails);
    return fails ? 1 : 0;
}
