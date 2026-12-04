// rejoin.c - back into a running match: the kept totals (scoreboard row, clan counters, kit) and the server side of the RECONNECT? page (reconnect.c).
// Included after requeue.c. Server: daemon-rs src/d/rejoin.rs. Logs 'rejoin: ...'.
//
// 1. KEPT TOTALS. winmm zeroes our scoreboard row at every match entry and the own-totals message (0xAE) then told everybody else those zeros. Now:
//    - while we play, the totals go to the server with the 3 s roster request (op 0xE3, block [0xB5][n][blob] at its end; the server only keeps it)
//    - at the match entry our own totals are not sent until the server has said whether this is the match we left (rj_hold_own; at most 12 s)
//    - back in it: downs, deaths, parts, executions and revives are added to our row again. Parts already spent stay spent (winmm: balance = row -
//      spent, so the row's old parts are added to both; kit_carry_give then frees the parts we still had).
//    - the same process (a lost connection): the copy in memory is used, and the clan counters stay 0: the first half's clan report went out when we
//      left, the server adds the two halves. Our deaths of the first half are taken out of the second report (rj_deaths_base).
//    - a new process (the game closed or crashed): the kit (kit_carry) is filled from the block. The clan counters come back too, unless the server
//      says that the clan report of these totals is there already (the byte after the block).
//    t2r-no-rejoin-stats.txt = off.
// 2. RECONNECT. Asked (op 0x9A) once after the game start on the MP menu and after a running match was left without a press on LEAVE MATCH. The server
//    answers with the held match (rc_offer) or with nothing. RECONNECT: the ticket goes back, the search page is pushed and the server puts that search
//    into our own slot. LEAVE MATCH / the time ran out: told to the server. t2r-no-reconnect.txt = off.
#pragma pack(push, 1)
typedef struct {
    uint8_t ver; uint32_t proc, match;                     // proc: this process, match: one entry into a match (kept over a rejoin)
    int32_t downs, deaths, parts; uint32_t exec; uint16_t exec_sp, rev;
    int32_t clan_parts; uint16_t bottles; int32_t effort; uint8_t effort_hit, heal_ticks; uint16_t cw_downs, cw_best, cw_deaths, dbase; uint8_t cw_wn[12];
    int32_t bal; float helm, vest; uint8_t kit, armor_buys, machete, bought; uint16_t util[5], ing[6];
    uint64_t keep_melee, last_melee; int16_t keep_hp, last_hp; uint8_t keep_miss, n_upg, n_mis;
} rj_head_t;
#pragma pack(pop)
#define RJ_VER 2
#define RJ_MAX 230                                          // = rejoin.rs KEEP_MAX
_Static_assert(sizeof(rj_head_t) + 8 * 9 + 8 * 3 <= RJ_MAX, "rejoin block too long");
_Static_assert(sizeof KEEP_UTIL / sizeof *KEEP_UTIL == 5, "rejoin block: KEEP_UTIL");
static struct {
    int st, off, applies, unk;                             // st: 0 not in a match, 1 waiting for the server's answer, 2 settled; unk: the server never answered
    int32_t freed;                                         // parts given back by kit_carry_give
    uint64_t t0, applied_at, snap_at, local_at;
    uint32_t proc, match;
    int local_n;
    uint8_t local[RJ_MAX], used[RJ_MAX];
} g_rj = {.off = -1};
static uint8_t g_rj_srv[RJ_MAX];                            // the server's block (written by jip_worker before it publishes the answer)
static volatile LONG g_rj_srv_n, g_rj_srv_told;            // told: the clan report of these totals is on the server
static int rj_off(void) {
    if (g_rj.off < 0) { FILE *f = exe_side_open("t2r-no-rejoin-stats.txt", "r"); g_rj.off = f != NULL; if (f) fclose(f); if (g_rj.off) xlog("rejoin: kept totals off (t2r-no-rejoin-stats.txt)"); }
    return g_rj.off;
}
static uint32_t rj_rand(void) {
    LARGE_INTEGER q; QueryPerformanceCounter(&q);
    uint32_t v = (uint32_t)q.QuadPart ^ (uint32_t)(q.QuadPart >> 32) ^ GetCurrentProcessId() * 2654435761u ^ (uint32_t)GetTickCount64() * 40503u;
    return v ? v : 1;
}
// our own totals are not told to the others before the row is back
static int rj_hold_own(void) { return !rj_off() && match_substate() == 6 && g_rj.st != 2; }
// the kit waits for the same answer
static int rj_wait(void) { return !rj_off() && g_rj.st == 1; }
static int rj_row_back(void) { return g_rj.applies > 0; }
#define RJ_SPENT (*(int32_t *)(VMA(0x180135388) + 0x2c64))  // the spent counter: balance = row parts - spent
static void rj_free(int32_t parts) { if (parts > 0) { RJ_SPENT -= parts; g_rj.freed += parts; } }      // kit_carry_give: these are not spent
static int rj_deaths(void) { return g_rj_deaths_base; }
static int rj_u16(int v) { return v < 0 ? 0 : v > 65535 ? 65535 : v; }
static int rj_build(uint8_t *out, uint32_t me) {
    rj_head_t h;
    memset(&h, 0, sizeof h);
    h.ver = RJ_VER; h.proc = g_rj.proc; h.match = g_rj.match;
    const int32_t *row = (const int32_t *)(SB_STATS + me * 12);
    h.downs = row[0]; h.deaths = row[1]; h.parts = row[2];
    if (g_cw_deaths + g_rj_deaths_base > h.deaths) h.deaths = g_cw_deaths + g_rj_deaths_base;
    h.exec = g_sb_exec[me * 3]; h.exec_sp = (uint16_t)rj_u16((int)g_sb_exec_sp[me]); h.rev = (uint16_t)rj_u16((int)g_revives[me]);
    h.clan_parts = g_clan_parts; h.bottles = (uint16_t)rj_u16(g_clan_bottles); h.effort = g_effort_parts; h.effort_hit = g_effort_hit != 0;
    h.heal_ticks = (uint8_t)(g_mis_heal_ticks & 0xff);
    h.cw_downs = (uint16_t)rj_u16(g_cw_downs); h.cw_best = (uint16_t)rj_u16(g_cw_best); h.cw_deaths = (uint16_t)rj_u16(g_cw_deaths);
    h.dbase = (uint16_t)rj_u16(g_rj_deaths_base);
    for (int i = 0; i < 12; i++) h.cw_wn[i] = (uint8_t)(g_cw_wn[i] > 255 ? 255 : g_cw_wn[i]);
    if (g_keep_valid) {
        h.kit = 1; h.bal = g_carry_parts_live; h.helm = g_helm; h.vest = g_vest; h.armor_buys = (uint8_t)g_armor_buys; h.machete = g_machete_owned != 0;
        if (*(volatile uint8_t *)(VMA(0x180135388) + 0x2c68)) { int t = pac_total(); h.bought = (uint8_t)(1 + (t < 0 ? 0 : t > 254 ? 254 : t)); }   // 0 = none, else 1 + its rounds
        for (int i = 0; i < 5; i++) h.util[i] = (uint16_t)rj_u16((int)g_keep_util[i]);
        for (int i = 0; i < 6; i++) h.ing[i] = (uint16_t)rj_u16((int)g_keep_ing[i]);
        h.keep_melee = g_keep_melee; h.last_melee = g_last_melee; h.keep_hp = (int16_t)g_keep_melee_hp; h.last_hp = (int16_t)g_last_melee_hp;
        h.keep_miss = (uint8_t)g_keep_miss;
    }
    int n = (int)sizeof h;
    for (int i = 0; i < g_nupg && i < 8 && h.kit; i++) { memcpy(out + n, &g_upg[i].weapon, 8); out[n + 8] = (uint8_t)g_upg[i].level; n += 9; h.n_upg++; }
    for (int id = 1; id < MIS_N && n + 3 <= RJ_MAX; id++)
        if (g_mis_cnt[id] > 0) { uint16_t c = (uint16_t)rj_u16(g_mis_cnt[id]); out[n] = (uint8_t)id; memcpy(out + n + 1, &c, 2); n += 3; h.n_mis++; }
    memcpy(out, &h, sizeof h);
    return n;
}
static int rj_parse(const uint8_t *b, int n, rj_head_t *h) {
    if (n < (int)sizeof *h) return 0;
    memcpy(h, b, sizeof *h);
    if (h->ver != RJ_VER || h->n_upg > 8 || h->n_mis >= MIS_N || (int)sizeof *h + h->n_upg * 9 + h->n_mis * 3 != n) return 0;
    if (h->downs < 0 || h->downs > 500 || h->deaths < 0 || h->deaths > 500 || h->parts < 0 || h->parts > 200000 || h->exec > 500 || h->bal > h->parts + 50000 || h->bal < 0) return 0;
    return h->helm >= 0.0f && h->helm < 1000.0f && h->vest >= 0.0f && h->vest < 1000.0f && h->clan_parts >= 0 && h->clan_parts < 200000;
}
static void rj_row_add(const rj_head_t *h, uint32_t me) {
    int32_t *row = (int32_t *)(SB_STATS + me * 12);
    row[0] += h->downs; row[1] += h->deaths; row[2] += h->parts;
    if (RJ_SPENT < h->parts - g_rj.freed) RJ_SPENT += h->parts - g_rj.freed;       // the balance stays what this life has (kit_carry_give frees the rest)
    g_sb_exec[me * 3] += h->exec; g_sb_exec_sp[me] += h->exec_sp; g_revives[me] += h->rev;
}
static void rj_apply(const uint8_t *b, int n, uint32_t me, uint64_t now) {
    rj_head_t h;
    if (!rj_parse(b, n, &h)) { xlog("rejoin: the kept totals do not parse (%d bytes) - not used", n); return; }
    int same = h.proc == g_rj.proc, told = same || g_rj_srv_told;
    memcpy(g_rj.used, b, (size_t)n);
    rj_row_add(&h, me);
    g_rj.applies = 1; g_rj.applied_at = now; g_rj.match = h.match;
    g_rj_deaths_base = told ? h.deaths : h.dbase;
    if (!told) {
        g_clan_parts += h.clan_parts; g_clan_bottles += h.bottles; g_effort_parts += h.effort; if (h.effort_hit) g_effort_hit = 1;
        g_mis_heal_ticks = h.heal_ticks; g_cw_downs += h.cw_downs; g_cw_deaths += h.cw_deaths; if (h.cw_best > g_cw_best) g_cw_best = h.cw_best;
        for (int i = 0; i < 12; i++) g_cw_wn[i] += h.cw_wn[i];
        const uint8_t *p = b + sizeof h + h.n_upg * 9;
        for (int i = 0; i < h.n_mis; i++, p += 3) { uint16_t c; memcpy(&c, p + 1, 2); if (p[0] && p[0] < MIS_N) g_mis_cnt[p[0]] += c; }
    }
    if (!same) {
        if (h.kit && g_no_kit_carry <= 0 && GetFileAttributesA("t2r-no-kit-carry.txt") == INVALID_FILE_ATTRIBUTES) {
            memset(&g_carry, 0, sizeof g_carry);
            g_carry.valid = 1; g_carry.at = now; g_carry.parts = h.bal; g_carry.helm = h.helm; g_carry.vest = h.vest;
            g_carry.armor_buys = h.armor_buys; g_carry.machete = h.machete; g_carry.bought = h.bought != 0; g_carry.pac = h.bought - 1;
            for (int i = 0; i < 5; i++) g_carry.util[i] = h.util[i];
            for (int i = 0; i < 6; i++) g_carry.ing[i] = h.ing[i];
            g_carry.keep_melee = h.keep_melee; g_carry.last_melee = h.last_melee; g_carry.keep_melee_hp = h.keep_hp; g_carry.last_melee_hp = h.last_hp; g_carry.keep_miss = h.keep_miss;
            const uint8_t *p = b + sizeof h;
            for (int i = 0; i < h.n_upg; i++, p += 9) {
                typeof(g_upg[0]) u = {0};
                memcpy(&u.weapon, p, 8); u.level = p[8] > 3 ? 3 : p[8];
                memcpy(g_carry.upg + i * sizeof u, &u, sizeof u);
            }
            g_carry.nupg = h.n_upg;
        }
    }
    xlog("rejoin: back in the match we left (%s) - row restored: %d downs, %d deaths, %d parts, %u executions, %u revives%s", same ? "same game start" : "new game start",
         h.downs, h.deaths, h.parts, h.exec, h.rev, same ? "" : told ? ", kit from the server (the clan counters are reported already)" : ", clan counters and kit from the server");
}
static void rj_tick(void) {
    uint64_t now = GetTickCount64();
    if (match_substate() != 6) { g_rj.st = 0; return; }
    uint32_t me = *(uint32_t *)VMA(0x180138090);
    if (rj_off() || me >= (uint32_t)T2R_ENGINE_PEERS || me >= T2R_MAX_PEERS) return;
    if (!g_rj.proc) g_rj.proc = rj_rand();
    if (g_rj.st == 0) { g_rj.st = 1; g_rj.t0 = now; g_rj.applies = g_rj.unk = 0; g_rj.freed = 0; g_rj_deaths_base = 0; g_rj.match = rj_rand(); }
    if (g_rj.st == 1) {
        LONG late = g_jip_late_ans;
        if (!late && now - g_rj.t0 < 12000) return;
        if (late == 2 && g_jip_back_ans) {
            if (now - g_rj.t0 < 1500) return;              // (winmm's own reset of the rows and the spent counter comes first)
            int sn = (int)g_rj_srv_n, loc = g_rj.local_n > 0 && now - g_rj.local_at < 300000;
            if (sn > 0 && loc) { rj_head_t a, b; loc = rj_parse(g_rj.local, g_rj.local_n, &a) && rj_parse(g_rj_srv, sn, &b) && a.match == b.match; }    // (the copy in memory is newer, when it is the same match)
            if (loc) rj_apply(g_rj.local, g_rj.local_n, me, now);
            else if (sn > 0) rj_apply(g_rj_srv, sn, me, now);
            else xlog("rejoin: back in the match we left, but no totals are kept");
        }
        g_rj.local_n = 0; g_rj.snap_at = now;
        g_rj.unk = !late;                                  // no answer: the server keeps what it has
        if (g_rj.unk) xlog("rejoin: no answer from the server in 12 s - nothing restored, no totals are sent");
        g_rj.st = 2;
        return;
    }
    if (g_rj.unk && g_jip_late_ans && !g_jip_back_ans) g_rj.unk = 0;       // (late: another match after all)
    if (g_rj.applies && g_rj.applies < 3 && now - g_rj.applied_at < 6000) {
        rj_head_t h; memcpy(&h, g_rj.used, sizeof h);
        const int32_t *row = (const int32_t *)(SB_STATS + me * 12);
        if (row[2] < h.parts && row[0] <= h.downs && h.parts > 0) { g_rj.applies++; rj_row_add(&h, me); xlog("rejoin: the row was reset after us (%d parts < %d) - restored again", row[2] - h.parts, h.parts); }
    }
    uint8_t *lc = lobby_obj();
    if (now - g_rj.snap_at >= 500 && lc && !IsBadReadPtr(lc + 0x2ca4, 1) && !lc[0x2ca4]) { g_rj.snap_at = now; g_rj.local_n = rj_build(g_rj.local, me); g_rj.local_at = now; }
}
// jip_ask: the block at the end of the 0xE3 request (80 = its length without it); returns the request's length
static int rj_req_tail(uint8_t *req, int flags) {
    if (rj_off()) return 80;
    req[80] = 0xB5; req[81] = 0;
    if (flags & 4) return 82;                              // the query only reads the reply's block
    if (g_rj.st != 2 || g_rj.unk || g_rj.local_n <= 0) return 80;
    req[81] = (uint8_t)g_rj.local_n;
    memcpy(req + 82, g_rj.local, (size_t)g_rj.local_n);
    return 82 + g_rj.local_n;
}
// jip_worker (its thread), the query's reply: the block after the wave byte, the team-swap block and the note tag
static void rj_reply(const uint8_t *p, int n, int at) {
    if (n >= at + 2 && p[at] == 0xA7) at += 2 + p[at + 1] * 2;
    if (n >= at + 2 && p[at] == 0xA8) at += 2;
    if (n < at + 2 || p[at] != 0xB5 || !p[at + 1] || p[at + 1] > RJ_MAX || n < at + 2 + p[at + 1]) return;
    memcpy(g_rj_srv, p + at + 2, p[at + 1]);
    InterlockedExchange(&g_rj_srv_told, n > at + 2 + p[at + 1] && p[at + 2 + p[at + 1]] == 1);
    InterlockedExchange(&g_rj_srv_n, p[at + 1]);
}
static void rj_srv_clear(void) { InterlockedExchange(&g_rj_srv_n, 0); InterlockedExchange(&g_rj_srv_told, 0); }

#ifndef RJ_TOTALS_TEST                                      // tests/rejoin_test.c builds the part above
// ---------------------------------------------------------------- RECONNECT: the server's side
#define RF_POLL_MS 2000
static struct {
    int st, off, flag, sub, none, want_fm, tries, joined;      // st: 0 nothing, 1 asking (flag 1 / 2), 2 the page is up, 3 its answer goes out, 4 reconnecting
    uint64_t t0, next, sent_at, menu_at;
    uint32_t nonce;
    int first_done;
} g_rf = {.off = -1};
static volatile LONG g_rf_busy, g_rf_have;                  // 1 answer, 2 none
static uint8_t g_rf_req[70], g_rf_rep[32];
static int g_rf_rep_n;
static uint64_t g_rj_quit_ms;                               // LEAVE MATCH was confirmed (leave box)
static void rj_quit_note(void) { g_rj_quit_ms = GetTickCount64(); }
static int rf_off(void) {
    if (g_rf.off < 0) { FILE *f = exe_side_open("t2r-no-reconnect.txt", "r"); g_rf.off = f != NULL; if (f) fclose(f); if (g_rf.off) xlog("rejoin: reconnect off (t2r-no-reconnect.txt)"); }
    return g_rf.off;
}
static DWORD WINAPI rf_worker(LPVOID arg) {
    (void)arg;
    HMODULE ws = LoadLibraryA("ws2_32.dll");
    t2r_sin a;
    t2r_net net;
    LONG res = 2;
    if (ws && hm_server(&a) && t2r_net_load(&net, ws)) {
        uint8_t frame[3 + sizeof g_rf_req];
        frame[0] = (uint8_t)(sizeof g_rf_req + 1); frame[1] = 0; frame[2] = 0x9A;
        memcpy(frame + 3, g_rf_req, sizeof g_rf_req);
        char rep[sizeof g_rf_rep + 3];
        int got = t2r_rpc(&net, &a, frame, (int)sizeof frame, rep, (int)sizeof rep, 2500, 2500, 2500, NULL);
        int ln = got >= 3 ? (rep[0] & 0xff) + ((rep[1] & 0xff) << 8) : 0;
        if (ln >= 2 && got >= ln + 2 && (uint8_t)rep[2] == 0x9B && ln - 1 <= (int)sizeof g_rf_rep) { memcpy(g_rf_rep, rep + 3, (size_t)ln - 1); g_rf_rep_n = ln - 1; res = 1; }
    }
    InterlockedExchange(&g_rf_have, res);
    InterlockedExchange(&g_rf_busy, 0);
    return 0;
}
static int rf_send(int sub, int flags) {
    static char tok[65];
    if (!tok[0] && !clan_token(tok)) { tok[0] = 0; return 0; }
    if (g_rf_have || InterlockedCompareExchange(&g_rf_busy, 1, 0)) return 0;
    memcpy(g_rf_req, tok, 64);
    g_rf_req[64] = (uint8_t)sub; g_rf_req[65] = (uint8_t)flags;
    memcpy(g_rf_req + 66, &g_rf.nonce, 4);
    g_rf.sub = sub; g_rf.sent_at = GetTickCount64();
    HANDLE h = CreateThread(NULL, 0, rf_worker, NULL, 0, NULL);
    if (!h) { InterlockedExchange(&g_rf_busy, 0); return 0; }
    CloseHandle(h);
    return 1;
}
// the clan pages wait: the question may come, is up, or the way back runs
static int rf_hold(void) {
    if (g_rf.st == 1) return g_rf.menu_at && GetTickCount64() - g_rf.menu_at < 4000;
    return g_rf.st >= 2;
}
static int rf_match(const uint8_t *p, int n, rc_match_t *m, int *left, int *hold) {   // the offer (rejoin.rs rejoin_offer)
    if (n < 21 || p[0] != 1) return 0;
    uint16_t l, h, c;
    memcpy(&g_rf.nonce, p + 1, 4); memcpy(&l, p + 5, 2); memcpy(&h, p + 7, 2); memcpy(&c, p + 11, 2);
    memset(m, 0, sizeof *m);
    int need = p[19] ? p[19] : 1;
    m->map = p[9]; m->interrogation = p[10];
    for (int t = 0; t < 2; t++) {
        m->lives[t] = p[13 + t] == 255 ? 20 : p[13 + t];
        int s = (int)p[15 + t] * 5 / need;
        m->seg[t] = s > 5 ? 5 : s;
        m->pip[t] = p[17 + t] > 3 ? 3 : p[17 + t];
    }
    m->clock_end = c == 0xFFFF ? 0 : GetTickCount64() + (uint64_t)c * 1000;
    *left = (int)l * 100; *hold = (int)h * 100;
    return 1;
}
static void rf_end(const char *why) { if (g_rf.st) xlog("rejoin: reconnect done (%s)", why); g_rf.st = 0; g_rf.none = 0; }
static void rf_tick(void) {
    static uint64_t P_MM, P_FM; static int was_in; static uint64_t in_t0;
    if (!P_MM) { P_MM = page_id("main-menu"); P_FM = page_id("find-match-menu"); }
    if (rf_off()) return;
    uint64_t now = GetTickCount64(), top = top_page();
    int sub = match_substate(), ses = *(volatile int *)VMA(0x180167968);
    if (sub == 6) {
        uint8_t *lc = lobby_obj();
        if (!was_in) { was_in = 1; in_t0 = now; }
        if (lc && !IsBadReadPtr(lc + 0x2ca4, 1) && lc[0x2ca4]) was_in = 2;     // the match ended: nothing to come back to
        g_rf.first_done = 1;
        if (g_rf.st) rf_end("in a match");
        return;
    }
    if (was_in) {
        int lost = was_in == 1 && now - in_t0 > 10000;
        was_in = 0;
        const char *by = g_rj_quit_ms && now - g_rj_quit_ms < 20000 ? "LEAVE MATCH" : g_kick_ms && now - g_kick_ms < 60000 ? "removed by the server" : g_move_ms ? "a team move" : NULL;
        if (lost && by) xlog("rejoin: the match was left (%s) - no reconnect", by);
        else if (lost) {
            xlog("rejoin: out of a running match without a leave - asking the server for our spot");
            g_rf.st = 1; g_rf.flag = 1; g_rf.t0 = now; g_rf.next = 0; g_rf.menu_at = 0; g_rf.none = 0;
        }
    }
    if (!g_rf.first_done && top == P_MM && ses == 2 && !g_lds_hold) {
        g_rf.first_done = 1;
        if (!g_rf.st) { g_rf.st = 1; g_rf.flag = 2; g_rf.t0 = now; g_rf.next = 0; g_rf.menu_at = 0; g_rf.none = 0; }
    }
    if (top == P_MM && !g_rf.menu_at) g_rf.menu_at = now;
    rc_match_t m; int left = 0, hold = 0;
    if (g_rf_have) {
        LONG ok = g_rf_have;
        uint8_t rep[sizeof g_rf_rep]; int n = g_rf_rep_n;
        memcpy(rep, g_rf_rep, sizeof rep);
        InterlockedExchange(&g_rf_have, 0);
        if (ok == 1 && g_rf.st == 1) {
            if (rf_match(rep, n, &m, &left, &hold)) {
                if (rc_offer(&m, left)) { rc_total(hold); g_rf.st = 2; g_rf.next = now + RF_POLL_MS; }
                else rf_end("no page in this build");
            } else if (g_rf.flag == 2 || ++g_rf.none >= 2) rf_end("no spot is held for us");        // (a lost connection: the server may hear of the leave a moment later)
        } else if (ok == 1 && g_rf.st == 2) {
            if (rf_match(rep, n, &m, &left, &hold)) { rc_update(&m); rc_left(left); }
            else if (rep[0] == 0 && n >= 1) { xlog("rejoin: the spot is gone"); rc_cancel(); rf_end("the spot is gone"); }
        } else if (ok == 1 && g_rf.st == 3 && g_rf.sub) {          // (sub 0: the page's last poll, still on its way)
            if (g_rf.sub == 2) rf_end("the match was left");
            else if (n >= 2 && rep[0] == 2 && rep[1] == 1) { g_rf.st = 4; g_rf.want_fm = 1; g_rf.joined = g_rf.none = 0; g_rf.t0 = now; g_rf.next = now + RF_POLL_MS; xlog("rejoin: RECONNECT taken by the server"); }
            else { rf_end("the server refused"); kn_note("RECONNECT", "This match can no longer be joined."); }
        } else if (ok == 1 && g_rf.st == 4 && n >= 1) {
            if (rep[0] == 3) g_rf.joined = 1;              // the server put us into the match: its start is on the way
            g_rf.none = rep[0] == 0 ? g_rf.none + 1 : 0;
        } else if (ok == 2 && g_rf.st == 3 && g_rf.sub && ++g_rf.tries < 4) g_rf.next = now + 1000;
    }
    if (g_rf.st == 1) {
        if (now - g_rf.t0 > 95000) { rf_end("no answer from the server"); return; }
        if (sub >= 3 || top == P_FM) { rf_end("another match is on its way"); return; }       // (a late question would take us out of it)
        if (now >= g_rf.next && !g_rf_busy && !g_rf_have && rf_send(0, g_rf.flag)) g_rf.next = now + RF_POLL_MS;
        return;
    }
    if (g_rf.st == 2) {
        int a = rc_answer();
        if (a) { g_rf.st = 3; g_rf.flag = a; g_rf.tries = 0; g_rf.sub = 0; g_rf.t0 = now; g_rf.next = 0; xlog("rejoin: answer %d", a); }
        else if (!rc_busy()) rf_end("the page closed without an answer");
        else if (now >= g_rf.next && !g_rf_busy && !g_rf_have && rf_send(0, 4)) g_rf.next = now + RF_POLL_MS;
    }
    if (g_rf.st == 3) {
        if (g_rf.tries >= 4 || now - g_rf.t0 > 15000) { rf_end("no answer from the server"); if (g_rf.flag == 1) kn_note("RECONNECT", "This match can no longer be joined."); }
        else if (g_rf.next != ~0ULL && now >= g_rf.next && !g_rf_busy && !g_rf_have && rf_send(g_rf.flag == 1 ? 1 : 2, g_rf.flag == 3)) g_rf.next = ~0ULL;
    }
    if (g_rf.st == 4) {
        if (now - g_rf.t0 > 120000) { rf_end("not back in the match within 120 s"); return; }
        if (g_rf.want_fm && top == P_MM && ses == 2 && !rc_busy() && !g_rf.none && !(g_steam_only && !steam_connected())) {
            g_rf.want_fm = 0;
            g_pq_auto = now;
            push_page_now("to1/find-match-menu");
            xlog("rejoin: search page pushed (the server puts this search into our match)");
            return;
        }
        if (sub >= 3) return;
        if (g_rf.none >= 2 && !g_rf.joined) {              // the match is over or the spot is gone: never left searching for a match that is not coming
            rf_end("the match can not be joined any more");
            if (top == P_FM) g_mm_back = 1;
            kn_note("RECONNECT", "This match can no longer be joined.");
            return;
        }
        if (!g_rf.want_fm && top != P_FM && now - g_rf.t0 > 8000 && top == P_MM && ses == 2) { rf_end("the search page was left"); return; }
        if (now >= g_rf.next && !g_rf_busy && !g_rf_have && rf_send(0, 4)) g_rf.next = now + RF_POLL_MS;
    }
}
#endif
