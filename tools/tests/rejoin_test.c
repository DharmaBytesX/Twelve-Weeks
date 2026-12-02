// rejoin_test.c - the kept totals of rejoin.c and the stuck rules of stuck.c without the game (test_rejoin.py builds and runs it)
#include <stdint.h>
#include <stdio.h>
#include <string.h>
#include <stdlib.h>
#include <windows.h>
#define RJ_TOTALS_TEST
#define MIS_N 64
#define T2R_MAX_PEERS 8
#define T2R_ENGINE_PEERS 8
#define HM_MYSLOT 8
#define SID_PLAYER 1
static uint8_t ctx[0x4000];
static uint32_t g_me = 2;
static uintptr_t vma(uint64_t a) {
    if (a == 0x180135388) return (uintptr_t)ctx;
    return (uintptr_t)&g_me;
}
#define VMA(a) vma(a)
#define SB_STATS (ctx + 0x2b98)
#define SPENT (*(int32_t *)(ctx + 0x2c64))
#define xlog(...) ((void)0)
#define LOGCAP(a, b) ((a)++ < (b))
static const uint64_t KEEP_UTIL[5] = {1, 2, 3, 4, 5};
static uint32_t g_keep_util[5], g_keep_ing[6], g_sb_exec[24], g_sb_exec_sp[8], g_revives[8];
static int g_keep_valid, g_clan_parts, g_clan_bottles, g_effort_parts, g_effort_hit, g_mis_heal_ticks, g_cw_downs, g_cw_best, g_cw_deaths, g_cw_wn[12], g_mis_cnt[MIS_N];
static int g_rj_deaths_base, g_armor_buys, g_machete_owned, g_keep_miss, g_nupg, g_no_kit_carry = -1;
static int32_t g_carry_parts_live, g_keep_melee_hp, g_last_melee_hp;
static uint64_t g_keep_melee, g_last_melee, T = 1000000;
static float g_helm, g_vest;
static struct { uint64_t weapon; int level; } g_upg[8];
static struct {
    int valid, nupg, armor_buys, machete, bought, keep_miss;
    uint64_t at, keep_melee, last_melee;
    int32_t keep_melee_hp, last_melee_hp, parts;
    float helm, vest;
    uint8_t upg[sizeof g_upg];
    uint32_t util[5], ing[6];
} g_carry;
static volatile LONG g_jip_late_ans, g_jip_back_ans;
static int g_state = 6;
static int match_substate(void) { return g_state; }
static uint8_t *lobby_obj(void) { return ctx; }
static FILE *exe_side_open(const char *n, const char *m) { (void)n; (void)m; return NULL; }
#define GetTickCount64() T
#include "../ext/rejoin.c"
static int fails;
#define CHECK(c, w) do { int ok_ = (c); printf("%s %s\n", ok_ ? "ok  " : "FAIL", w); if (!ok_) fails++; } while (0)
static int32_t *row(void) { return (int32_t *)(SB_STATS + g_me * 12); }
static int32_t balance(void) { return row()[2] - SPENT; }
static void run(int ms) { for (int t = 0; t < ms; t += 16) { T += 16; rj_tick(); } }
static void fresh_match(void) {                            // what the game resets at every match entry
    g_state = 0; run(100);
    memset(SB_STATS, 0, 96); SPENT = 0; memset(g_sb_exec, 0, sizeof g_sb_exec); memset(g_sb_exec_sp, 0, sizeof g_sb_exec_sp); memset(g_revives, 0, sizeof g_revives);
    g_clan_parts = g_clan_bottles = g_effort_parts = g_effort_hit = g_cw_downs = g_cw_best = g_cw_deaths = 0; memset(g_mis_cnt, 0, sizeof g_mis_cnt); memset(g_cw_wn, 0, sizeof g_cw_wn);
    g_jip_late_ans = g_jip_back_ans = 0; g_state = 6; g_keep_valid = 0; g_nupg = 0;
}
static void play(void) {
    row()[0] = 5; row()[1] = 3; row()[2] = 2400; SPENT = 900; g_sb_exec[g_me * 3] = 4; g_sb_exec_sp[g_me] = 1; g_revives[g_me] = 2;
    g_clan_parts = 2300; g_clan_bottles = 1; g_cw_downs = 5; g_cw_best = 3; g_cw_deaths = 3; g_cw_wn[4] = 2; g_mis_cnt[2] = 4; g_mis_cnt[41] = 1; g_effort_parts = 2000;
    g_keep_valid = 1; g_carry_parts_live = 1500; g_helm = 50; g_vest = 25; g_nupg = 1; g_upg[0].weapon = 0x1122334455667788ULL; g_upg[0].level = 2; g_keep_util[1] = 2; g_keep_ing[3] = 4;
}
int main(void) {
    uint8_t req[400];
    fresh_match(); g_jip_late_ans = 1;
    run(50);
    CHECK(!rj_hold_own() && g_rj.st == 2 && !rj_wait(), "a normal match start waits for nothing");
    play(); run(700);
    memset(req, 0, sizeof req);
    int n = rj_req_tail(req, 1);
    CHECK(n > 82 && req[80] == 0xB5 && req[81] == n - 82 && n - 82 <= RJ_MAX, "the totals go out with the roster request");
    CHECK(rj_req_tail(req + 0, 4) == 82, "the query asks for them only");
    rj_req_tail(req, 1);
    uint8_t rep[400] = {0};
    rep[10] = 0xA7; rep[11] = 1; rep[14] = 0xA8; rep[15] = 9; memcpy(rep + 16, req + 80, (size_t)req[81] + 2);
    int rn = 16 + req[81] + 2;
    // the same process: a lost connection
    fresh_match(); run(200);
    CHECK(rj_hold_own() && rj_wait(), "our zeros are not told before the answer");
    rj_reply(rep, rn, 10);
    CHECK(g_rj_srv_n == req[81], "the block is found behind the team-swap and note blocks");
    g_jip_back_ans = 1; g_jip_late_ans = 2;
    run(1000); CHECK(rj_hold_own(), "waits for the game's own reset");
    run(2000);
    CHECK(row()[0] == 5 && row()[1] == 3 && row()[2] == 2400 && g_sb_exec[g_me * 3] == 4 && g_revives[g_me] == 2 && !rj_hold_own(), "same process: the row is back");
    CHECK(balance() == 0 && rj_row_back(), "its parts count as spent until the kit comes");
    CHECK(g_clan_parts == 0 && g_mis_cnt[2] == 0 && g_rj_deaths_base == 3, "same process: the clan counters stay with the first report");
    rj_free(1500); CHECK(balance() == 1500, "kit_carry_give: the old balance");
    row()[0]++; row()[2] += 100; run(600);
    // winmm resets the row late: restored once more
    fresh_match(); rj_reply(rep, rn, 10); g_jip_back_ans = 1; g_jip_late_ans = 2; g_rj.local_n = 0; run(1700);
    CHECK(row()[2] == 2400, "from the server's block");
    memset(SB_STATS, 0, 96); SPENT = 0; memset(g_sb_exec, 0, sizeof g_sb_exec); memset(g_revives, 0, sizeof g_revives); run(50);
    CHECK(row()[2] == 2400 && row()[0] == 5 && g_rj.applies == 2 && balance() == 0, "a late reset is repaired");
    rj_free(1500); memset(SB_STATS, 0, 96); SPENT = 0; run(50);
    CHECK(row()[2] == 2400 && balance() == 1500, "a reset after the kit came back keeps the balance");
    // a new process: the game closed
    g_rj.proc ^= 0x5555; g_rj.local_n = 0;
    fresh_match(); rj_reply(rep, rn, 10); g_jip_back_ans = 1; g_jip_late_ans = 2; run(2000);
    CHECK(row()[2] == 2400 && g_clan_parts == 2300 && g_clan_bottles == 1 && g_mis_cnt[2] == 4 && g_mis_cnt[41] == 1 && g_cw_deaths == 3 && g_cw_wn[4] == 2 && g_rj_deaths_base == 0, "new process: the clan counters come back");
    CHECK(g_carry.valid && g_carry.parts == 1500 && g_carry.helm == 50.0f && g_carry.nupg == 1 && g_carry.util[1] == 2 && g_carry.ing[3] == 4 && !memcmp(g_carry.upg, &g_upg[0], sizeof g_upg[0]), "new process: the kit comes back");
    // a new process, but the clan report of the first half is on the server
    rep[rn] = 1;
    g_rj.proc ^= 0x3333; g_rj.local_n = 0; g_carry.valid = 0;
    fresh_match(); rj_reply(rep, rn + 1, 10); g_jip_back_ans = 1; g_jip_late_ans = 2; run(2000);
    CHECK(row()[2] == 2400 && g_clan_parts == 0 && g_mis_cnt[2] == 0 && g_rj_deaths_base == 3 && g_carry.valid, "the clan report is there: row and kit only");
    rep[rn] = 0;
    // another match
    fresh_match(); rj_reply(rep, rn, 10); g_jip_late_ans = 1; run(2000);
    CHECK(row()[2] == 0 && g_rj.st == 2, "another match starts at zero");
    // no answer
    fresh_match(); run(11000); CHECK(rj_hold_own(), "no answer: held 12 s"); run(2000); CHECK(!rj_hold_own(), "then it goes on");
    play(); run(700); { uint8_t q[400] = {0}; CHECK(rj_req_tail(q, 1) == 80, "no answer: no totals over the kept ones"); g_jip_late_ans = 1; run(50); CHECK(rj_req_tail(q, 1) > 82, "a late no: they go out again"); }
    // broken blocks
    rj_head_t h;
    uint8_t bad[RJ_MAX]; memcpy(bad, req + 82, sizeof bad);
    CHECK(rj_parse(bad, req[81], &h) && !rj_parse(bad, req[81] - 1, &h), "a cut block is refused");
    bad[0] = 9; CHECK(!rj_parse(bad, req[81], &h), "an unknown version is refused");
    rj_srv_clear(); rj_reply(rep, rn - 3, 10); CHECK(g_rj_srv_n == 0, "a cut reply is refused");
    // a full block fits
    g_keep_valid = 1; g_nupg = 8; for (int i = 1; i < MIS_N; i++) g_mis_cnt[i] = 9;
    uint8_t big[RJ_MAX + 8]; n = rj_build(big, g_me);
    CHECK(n <= RJ_MAX && rj_parse(big, n, &h) && h.n_upg == 8, "the longest block fits");
    printf(fails ? "FAILED: %d\n" : "all ok\n", fails);
    return fails != 0;
}
