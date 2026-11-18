// dedicated.c - client side of dedicated match servers (tools/dedicated.py, tools/matchd).
// Included from t2r-ext.c after interrogation.c (it uses the spawn picker's tables, rays, mines and lockboxes).
//
// A dedicated match: the daemon's 0x04 record has our slot >= 1 and NO roster entry for slot 0 (slot 0 = the region's matchd, which plays
// winmm's host role: Welcome / Roster / State with the event block, timer, respawn grants, loot seeds). Latched once per session when winmm's
// role turns 2 (client), before any join-in-progress roster merge can touch the table.
//   1. slot 0 is not a player: winmm's client State handler marks BySlot(0) active and applies its state (puppet, radar, scoreboard row,
//      CountActivePerTeam). netsmooth's ns_apply_hook (the redirected apply call at 0x18005BD97) asks ded_skip_state first: slot 0's
//      state is dropped and its 'active' byte cleared. The event block is read after that call (0x18005BD9C), so events still arrive.
//   2. spawn reports, MSG_SRVSPN 0xA1 to slot 0 (tools/matchd/spawns.py):
//        op 1 [1][map][n][first][k][k x (f32 x, y, z, fwd x, fwd z)]   the spawner table, once per match (and again if it changes)
//        op 2 [2][n][u8 Strategist] + 4 bitmaps of (n + 7) / 8 bytes (bit c - 1 = spawner c): seen, pred, blocked (mine / lockbox),
//             bad - rays from OUR eye only (2 heights, + 1.2 / 2.4 s ahead when moving), after every finished cycle, at most 4 per second,
//             only while we are alive. n <= DED_SPN_WIRE (192, the pair-shoot SPN_MAX: Train Station has 55 spawners).
//   3. region pings (menu only, every 15 s): op 0xC4 [token][flags bit0 = can play dedicated][n][n x (u8 region, u16 RTT ms)] to the
//      daemon, reply 0xC5 [n][n x ([iplen][ip][u16 udp])]; each region gets 3 UDP pings [03][nonce] -> [04][nonce] (matchd answers them),
//      the median goes into the next report. An older daemon never answers: given up after 3 tries while the daemon is known up.
// t2r-no-dedicated.txt next to the exe = no capability flag (the daemon then never puts us in a dedicated match) and none of the above.
#define MSG_SRVSPN 0xA1
#define DED_OP_CAPS 0xC4
#define DED_OP_CAPS_REPLY 0xC5
#define DED_MAX_REGIONS 8
#define DED_SPN_WIRE 192
#define DED_NB ((DED_SPN_WIRE + 7) / 8)
static inline void ded_bit(uint8_t *m, int c) { m[(c - 1) >> 3] |= (uint8_t)(1u << ((c - 1) & 7)); }
#define DED_ROLE (*(volatile uint8_t *)VMA(0x180177F40))   // 0 none, 1 host, 2 client

static int g_ded_off = -1;          // t2r-no-dedicated.txt
static int g_ded;                   // this session is a dedicated match
static int g_ded_latched;           // decided for the current session
static uint8_t *g_ded_p0;           // BySlot(0) of this session
static int g_ded_skips;             // slot 0 States dropped this session

static int ded_is_off(void) {
    if (g_ded_off < 0) {
        FILE *f = exe_side_open("t2r-no-dedicated.txt", "r");
        g_ded_off = f != NULL;
        if (f) { fclose(f); xlog("dedicated: off (t2r-no-dedicated.txt)"); }
    }
    return g_ded_off;
}

// ns_apply_hook (netsmooth.c): 1 = drop this State (slot 0 of a dedicated match)
static int ded_skip_state(uint8_t *peer) {
    if (!g_ded || !peer || peer != g_ded_p0) return 0;
    if (!IsBadWritePtr(peer + 4, 1) && peer[4] && !peer[5]) peer[4] = 0;     // the handler just marked it active: undo (no puppet / row / team count)
    if (g_ded_skips++ == 0) xlog("dedicated: slot 0 State ignored (the match server is not a player)");
    return 1;
}

static void ded_latch(void) {
    typedef uint8_t *(*fn_obj)(void);
    uint8_t role = DED_ROLE;
    if (role != 2) {
        if (g_ded_latched && role == 0) {
            if (g_ded) xlog("dedicated: session over (%d slot 0 States dropped)", g_ded_skips);
            g_ded_skips = 0;
            g_ded = 0; g_ded_latched = 0; g_ded_p0 = NULL;
        }
        return;
    }
    if (g_ded_latched) return;
    static uint64_t first;
    uint64_t now = GetTickCount64();
    if (!first) first = now;
    if (ded_is_off()) { g_ded_latched = 1; g_ded = 0; first = 0; return; }
    uint8_t *o = ((fn_obj)VMA(0x18004BF70))();
    uint32_t me = *(uint32_t *)VMA(0x180138090);
    int n = o && !IsBadReadPtr(o, 0x1d + 8 * 0x32) ? (o[0x1a] > 8 ? 8 : o[0x1a]) : 0;
    // winmm sets our slot word a little after the role (a client is never slot 0): wait for it (and the roster), at most 15 s
    if ((me == 0 || me >= T2R_ENGINE_PEERS || n < 1) && now - first < 15000) return;
    g_ded_latched = 1; g_ded = 0; first = 0;
    int zero = 0;
    for (int i = 0; i < n; i++) if (o[0x1d + i * 0x32] == 0) zero = 1;
    if (me == 0 || me >= T2R_ENGINE_PEERS || n < 1 || zero) {
        xlog("dedicated: player-hosted session (our slot %u, %d roster entries%s)", me, n, zero ? ", slot 0 listed" : "");
        return;
    }
    g_ded = 1;
    g_ded_p0 = t2r_peer(0);
    xlog("dedicated: match server session (our slot %u, %d roster entries, no slot 0)", me, n);
}

// ---------------------------------------------------------------- spawn reports
static void ded_send0(const uint8_t *b, uint64_t len) { if (g_send_tramp) g_send_tramp(MSG_SRVSPN, (uint8_t *)b, len, 0); }

static void ded_spawn_tick(void) {
    static int sent_n, sent_map = -1, nq, items, item, np;
    static uint64_t sent_t, last_rep, last_pos_t;
    static float pp[3][3], last_pos[3], vel[3];
    static uint8_t seen[DED_NB], pred[DED_NB];
    static struct { int c, pred; uint64_t job; } q[8];
    if (!g_ded || match_substate() != 6 || DED_ROLE != 2) {
        if (sent_n || nq || items) { sent_n = 0; sent_map = -1; nq = 0; items = 0; memset(seen, 0, DED_NB); memset(pred, 0, DED_NB); last_pos_t = 0; }
        return;
    }
    uint64_t now = GetTickCount64();
    spawners_refresh();
    spawn_check_tick();                          // (the host-only spawn_vis_tick does not run it on a client)
    int n = g_spn_n > SPN_MAX ? SPN_MAX : g_spn_n;
    if (n > DED_SPN_WIRE) n = DED_SPN_WIRE;
    if (n < 2) return;
    int map = ((const uint8_t *)VMA(0x180135388))[0x18];
    if (n != sent_n || map != sent_map || now - sent_t > 30000) {      // the table (again every 30 s: a matchd restarted mid-match learns it)
        for (int first = 1; first <= n; first += 9) {
            uint8_t b[5 + 9 * 20];
            int k = n - first + 1 > 9 ? 9 : n - first + 1;
            b[0] = 1; b[1] = (uint8_t)map; b[2] = (uint8_t)n; b[3] = (uint8_t)first; b[4] = (uint8_t)k;
            for (int i = 0; i < k; i++) {
                float r[5] = {g_spn[first + i][0], g_spn[first + i][1], g_spn[first + i][2], g_spn_fwd[first + i][0], g_spn_fwd[first + i][1]};
                memcpy(b + 5 + 20 * i, r, 20);
            }
            ded_send0(b, 5 + 20 * k);
        }
        if (n != sent_n) xlog("dedicated: spawner table sent (%d spawners, map %d)", n, map);
        sent_n = n; sent_map = map; sent_t = now;
    }
    // own-eye rays: read last frame's, then kick up to 8 more
    for (int i = 0; i < nq; i++) {
        float t = ray_t(q[i].job);
        if (t >= 0.95f || (!q[i].pred && t == -1.0f)) {          // clear (an unanswered instant ray counts as seen, as on the host)
            ded_bit(q[i].pred ? pred : seen, q[i].c);
        }
    }
    nq = 0;
    float w[8];
    if (spn_slot(*(uint32_t *)VMA(0x180138090), w) != 1) { items = 0; memset(seen, 0, DED_NB); memset(pred, 0, DED_NB); last_pos_t = 0; return; }   // dead: no reports
    if (last_pos_t && now > last_pos_t) {
        float dt = (float)(now - last_pos_t) * 0.001f;
        if (dt > 0.05f) {
            for (int k = 0; k < 3; k++) vel[k] = vel[k] * 0.6f + (w[k] - last_pos[k]) / dt * 0.4f;
            memcpy(last_pos, w, 12); last_pos_t = now;
        }
    } else { memcpy(last_pos, w, 12); last_pos_t = now; vel[0] = vel[1] = vel[2] = 0; }
    if (items && item >= items) {               // cycle done: report
        if (now - last_rep >= 250) {
            uint8_t blocked[DED_NB] = {0}, bad[DED_NB] = {0};
            int nb = (n + 7) / 8;
            for (int c = 1; c <= n; c++) {
                if (int_near_lockbox(g_spn[c], 10.0f, -1) || pb_mine_near(g_spn[c], 10.0f)) ded_bit(blocked, c);
                if (g_spn_bad[c]) ded_bit(bad, c);
            }
            uint8_t b[3 + 4 * DED_NB];
            b[0] = 2; b[1] = (uint8_t)n; b[2] = (uint8_t)skl(SK_STRAT);
            memcpy(b + 3, seen, nb); memcpy(b + 3 + nb, pred, nb); memcpy(b + 3 + 2 * nb, blocked, nb); memcpy(b + 3 + 3 * nb, bad, nb);
            ded_send0(b, 3 + 4 * nb);
            last_rep = now;
            static int nl;
            if (nl++ < 3) {
                int ns = 0, np2 = 0;
                for (int c = 1; c <= n; c++) { ns += seen[(c - 1) >> 3] >> ((c - 1) & 7) & 1; np2 += pred[(c - 1) >> 3] >> ((c - 1) & 7) & 1; }
                xlog("dedicated: visibility report: %d of %d spawners seen, %d predicted", ns, n, np2);
            }
            items = 0;
        } else return;
    }
    if (!items) {                               // new cycle: our eye now + where we will be (moving)
        np = 0;
        memcpy(pp[np++], w, 12);
        if (vel[0] * vel[0] + vel[2] * vel[2] >= 1.0f)
            for (int k = 1; k <= 2; k++) { memcpy(pp[np], w, 12); pp[np][0] += vel[0] * 1.2f * k; pp[np][2] += vel[2] * 1.2f * k; np++; }
        item = 0; items = np * n * 2;
        memset(seen, 0, DED_NB); memset(pred, 0, DED_NB);
    }
    while (nq < 8 && item < items) {
        int h = item & 1, c = 1 + (item >> 1) % n, p = (item >> 1) / n;
        item++;
        if (spn_d(pp[p], g_spn[c]) > 70.0f) continue;
        float b[3] = {g_spn[c][0], g_spn[c][1] + (h ? 1.0f : 1.6f), g_spn[c][2]};
        float a[3] = {pp[p][0], pp[p][1] + 1.6f, pp[p][2]};
        float dx = b[0] - a[0], dz = b[2] - a[2], dl = __builtin_sqrtf(dx * dx + dz * dz);
        if (dl > 1.0f) { a[0] += dx / dl * 0.45f; a[2] += dz / dl * 0.45f; }
        uint64_t j = world_ray_kick(a, b);
        if (!j) continue;
        q[nq].c = c; q[nq].pred = p > 0; q[nq].job = j; nq++;
    }
}

// ---------------------------------------------------------------- region pings (menu)
static volatile LONG g_ded_busy;
static int g_ded_fail;
static struct { uint32_t ip; uint16_t port; uint16_t ms; } g_ded_reg[DED_MAX_REGIONS];   // ms 0xFFFF = no answer
static volatile LONG g_ded_nreg;

static int ded_caps_rpc(const t2r_net *net, const t2r_sin *a, const char *tok) {
    uint8_t frame[3 + 64 + 2 + 3 * DED_MAX_REGIONS];
    int nr = (int)g_ded_nreg, pl = 64 + 2 + 3 * nr;
    frame[0] = (uint8_t)(pl + 1); frame[1] = 0; frame[2] = DED_OP_CAPS;
    memcpy(frame + 3, tok, 64);
    frame[3 + 64] = 1;                          // bit0: this ext can play a dedicated match
    frame[3 + 65] = (uint8_t)nr;
    for (int i = 0; i < nr; i++) { frame[3 + 66 + 3 * i] = (uint8_t)i; memcpy(frame + 3 + 67 + 3 * i, &g_ded_reg[i].ms, 2); }
    char rep[3 + 1 + DED_MAX_REGIONS * 19];
    int sent = 0, got = t2r_rpc(net, a, frame, pl + 3, rep, sizeof rep, 2500, 2500, 2500, &sent);
    int ln = got >= 3 ? (rep[0] & 0xff) + ((rep[1] & 0xff) << 8) : 0;
    if (ln < 2 || got < ln + 2 || (uint8_t)rep[2] != DED_OP_CAPS_REPLY) return sent ? -1 : -2;
    srv_mark_alive();
    int k = (uint8_t)rep[3], at = 4, n = 0;
    for (int i = 0; i < k && n < DED_MAX_REGIONS; i++) {
        if (at >= ln + 2) break;
        int il = (uint8_t)rep[at];
        if (il < 7 || il > 15 || at + 1 + il + 2 > ln + 2) break;
        char ip[16]; memcpy(ip, rep + at + 1, il); ip[il] = 0;
        uint16_t port; memcpy(&port, rep + at + 1 + il, 2);
        at += 1 + il + 2;
        unsigned b0, b1, b2, b3;
        if (sscanf(ip, "%u.%u.%u.%u", &b0, &b1, &b2, &b3) != 4 || b0 > 255 || b1 > 255 || b2 > 255 || b3 > 255) continue;
        uint32_t addr = b0 | b1 << 8 | b2 << 16 | b3 << 24;
        if (g_ded_reg[n].ip != addr || g_ded_reg[n].port != port) g_ded_reg[n].ms = 0xFFFF;
        g_ded_reg[n].ip = addr; g_ded_reg[n].port = port;
        n++;
    }
    InterlockedExchange(&g_ded_nreg, n);
    return n;
}

static void ded_ping_regions(HMODULE ws) {
    typedef int (WINAPI *fn_sendto)(uintptr_t, const char *, int, int, const void *, int);
    typedef int (WINAPI *fn_recvfrom)(uintptr_t, char *, int, int, void *, int *);
    typedef uintptr_t (WINAPI *fn_socket)(int, int, int);
    typedef int (WINAPI *fn_close)(uintptr_t);
    typedef int (WINAPI *fn_sopt)(uintptr_t, int, int, const char *, int);
    fn_sendto st = (fn_sendto)GetProcAddress(ws, "sendto");
    fn_recvfrom rf = (fn_recvfrom)GetProcAddress(ws, "recvfrom");
    fn_socket so = (fn_socket)GetProcAddress(ws, "socket");
    fn_close cl = (fn_close)GetProcAddress(ws, "closesocket");
    fn_sopt sopt = (fn_sopt)GetProcAddress(ws, "setsockopt");
    if (!st || !rf || !so || !cl || !sopt) return;
    uintptr_t s = so(2, 2, 17);                 // AF_INET, SOCK_DGRAM, IPPROTO_UDP
    if (s == (uintptr_t)~0ULL) return;
    DWORD tmo = 700;
    sopt(s, 0xffff, 0x1006 /* SO_RCVTIMEO */, (const char *)&tmo, sizeof tmo);
    int nr = (int)g_ded_nreg;
    for (int r = 0; r < nr; r++) {
        int ms[3], k = 0;
        for (int i = 0; i < 3; i++) {
            t2r_sin a = {2, (uint16_t)((g_ded_reg[r].port >> 8) | (g_ded_reg[r].port << 8)), g_ded_reg[r].ip, {0}};
            uint32_t nonce = (uint32_t)GetTickCount64() ^ (uint32_t)(r << 24) ^ (uint32_t)(i << 16);
            char out[5] = {3}; memcpy(out + 1, &nonce, 4);
            uint64_t t0 = GetTickCount64();
            if (st(s, out, 5, 0, &a, sizeof a) != 5) continue;
            for (;;) {
                char in[16]; t2r_sin from; int fl = sizeof from;
                int got = rf(s, in, sizeof in, 0, &from, &fl);
                if (got < 0) break;                 // timeout
                if (got >= 5 && in[0] == 4 && !memcmp(in + 1, &nonce, 4)) { ms[k++] = (int)(GetTickCount64() - t0); break; }
                if (GetTickCount64() - t0 > tmo) break;
            }
        }
        if (k == 0) { g_ded_reg[r].ms = 0xFFFF; continue; }
        for (int i = 0; i < k; i++) for (int j = i + 1; j < k; j++) if (ms[j] < ms[i]) { int t = ms[i]; ms[i] = ms[j]; ms[j] = t; }
        g_ded_reg[r].ms = (uint16_t)(ms[k / 2] > 0xFFFE ? 0xFFFE : ms[k / 2]);
    }
    cl(s);
}

static DWORD WINAPI ded_worker(LPVOID arg) {
    const char *tok = (const char *)arg;
    HMODULE ws = LoadLibraryA("ws2_32.dll");
    t2r_sin a;
    t2r_net net;
    if (ws && hm_server(&a) && t2r_net_load(&net, ws)) {
        int r = ded_caps_rpc(&net, &a, tok);
        if (r == -1 && srv_alive_within(30000)) {
            if (++g_ded_fail == 3) xlog("dedicated: the server does not answer op 0xC4 (older daemon) - not asking again this session");
        } else if (r >= 0) {
            static int logged = -1;
            g_ded_fail = 0;
            if (r > 0) {
                ded_ping_regions(ws);
                ded_caps_rpc(&net, &a, tok);       // the fresh pings right away (the matchmaker reads them)
            }
            if (logged != r) {
                logged = r;
                char b[160] = "";
                for (int i = 0; i < r; i++) snprintf(b + strlen(b), sizeof b - strlen(b), " %u.%u.%u.%u:%u=%ums", g_ded_reg[i].ip & 255, g_ded_reg[i].ip >> 8 & 255,
                                                     g_ded_reg[i].ip >> 16 & 255, g_ded_reg[i].ip >> 24, g_ded_reg[i].port, g_ded_reg[i].ms);
                xlog("dedicated: %d match server region(s)%s", r, b);
            }
        }
    }
    InterlockedExchange(&g_ded_busy, 0);
    return 0;
}

static void ded_region_tick(void) {
    static char tok[65];
    static uint64_t next;
    if (ded_is_off() || g_ded_fail >= 3 || DED_ROLE != 0 || match_substate() == 6) return;
    uint64_t now = GetTickCount64();
    if (now < next) return;
    next = now + 15000;
    if (!tok[0] && !clan_token(tok)) { tok[0] = 0; return; }
    if (InterlockedCompareExchange(&g_ded_busy, 1, 0)) return;
    HANDLE h = CreateThread(NULL, 0, ded_worker, tok, 0, NULL);
    if (!h) { InterlockedExchange(&g_ded_busy, 0); return; }
    CloseHandle(h);
}

static void ded_tick(void) {
    ded_latch();
    ded_spawn_tick();
    ded_region_tick();
}
