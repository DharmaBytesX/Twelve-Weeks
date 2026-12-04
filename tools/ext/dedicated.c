// dedicated.c - client side of dedicated match servers (tools/dedicated.py, tools/matchd).
// Included from t2r-ext.c after interrogation.c (it uses the spawn picker's tables, rays, mines and lockboxes).
//
// A dedicated match (dedns,): the region's matchd is a hub that is NOT a player. Every slot 0..N-1 is a player (8 on the stock 8-slot
// winmm), every client is winmm role 2, and matchd plays winmm's host towards each client: Welcome / Roster, the forwarded States of the other
// players, and its own events (sender 0: timer, respawn grants, loot seeds...) inside the event block of those forwarded States.
// Detection: the 0x04 record's relay ip:port (MatchInfo 0x180135388 / +0x10) is one of the match server regions the daemon told us to ping
// (op 0xC5). The daemon never uses a region endpoint for a player-hosted match (it refuses a region that collides with its own relay).
// Latched once per session, first thing in t2r_tick, as soon as winmm's role leaves 0.
//   0. slot 0: winmm turns a 0x04 record slot of 0 into HostGameRelay (TickRelayHandoff 0x18004c2f0). In a dedicated match the latch then
//      calls winmm's own JoinGameRelay (0x18005b170) with slot 0 at once: we register with matchd as slot 0 and join like any other client
//      (the same client-in-slot-0 shape as the ex-host after a planned handover, hm_migrate). No code bytes are patched.
//   1. carrier States: a lone player has no other player's State to carry matchd's events. matchd then sends a State from a free slot whose
//      body is the server marker (position 0, -10000, 0): ded_skip_state drops it before winmm applies it (no puppet / row / team count; the
//      'active' byte the handler just set is cleared). When every slot is taken matchd re-sends another player's last State with the same
//      sequence: ded_skip_state drops that duplicate silently too (winmm would reject it anyway). netsmooth's ns_apply_hook (the redirected
//      apply call at 0x18005BD97) asks first; the event block is read after that call (0x18005BD9C), so the events arrive either way.
//   2. spawn reports, MSG_SRVSPN 0xA1 to slot 0 (tools/matchd/spawns.py):
//        op 1 [1][map][n][first][k][k x (f32 x, y, z, fwd x, fwd z)]   the spawner table, once per match (and again if it changes)
//        op 2 [2][n][u8 Strategist] + 4 bitmaps of (n + 7) / 8 bytes (bit c - 1 = spawner c): seen, pred, blocked (mine / lockbox),
//             bad - rays from OUR eye only (2 heights, + 1.2 / 2.4 s ahead when moving), after every finished cycle, at most 4 per second,
//             only while we are alive. n <= DED_SPN_WIRE (192, the pair-shoot SPN_MAX: Train Station has 55 spawners).
//        op 3 [3][flags: bit 0/1 = team 0/1 located the enemy lockbox, bit 2/3 = place of lockbox 0/1 known][2 x 3 f32]   Interrogation, every
//             10 s and when a lockbox gets located: the match server's spawn rules (half of the map per team, lockbox phases) need it.
//   3. region pings (menu only, every 15 s): op 0xC4 [token][flags bit0 = can play dedicated][n][n x (u8 region, u16 RTT ms)][u8 pref] to the
//      daemon, reply 0xC5 [n][n x ([iplen][ip][u16 udp])]; each region gets 3 UDP pings [03][nonce] -> [04][nonce] (matchd answers them),
//      the median goes into the next report. An older daemon never answers: given up after 3 tries while the daemon is known up.
// pref = the REGION PREFERENCE row (0 ANY, 1 NORTH AMERICA, 2 EUROPE; t2r-ext g_region_pref2,). The report goes out even with 0
//      regions listed, and at once when the row changes (not after the next 15 s).
// t2r-no-dedicated.txt next to the exe = no capability flag (the daemon then never puts us in a dedicated match) and none of the above
// (no pings, no region list sent), but the report still carries the region preference.
#define MSG_SRVSPN 0xA1
#define DED_OP_CAPS 0xC4
#define DED_OP_CAPS_REPLY 0xC5
#define DED_MAX_REGIONS 8
#define DED_SPN_WIRE 192
#define DED_NB ((DED_SPN_WIRE + 7) / 8)
static inline void ded_bit(uint8_t *m, int c) { m[(c - 1) >> 3] |= (uint8_t)(1u << ((c - 1) & 7)); }
#define DED_ROLE (*(volatile uint8_t *)VMA(0x180177F40))   // 0 none, 1 host, 2 client

#define DED_MI_IP 0x180135388ULL    // MatchInfo: relay ip string (0x04 record +0x00), char[16]
#define DED_MI_PORT 0x180135398ULL  // u16 relay port (+0x10)
#define DED_MI_SID 0x18013539CULL   // u32 relay session id (+0x12 -> +0x14)
#define DED_MI_SLOT 0x1801353A1ULL  // u8 our slot (+0x17 -> +0x19): 0 = winmm hosts
#define DED_JOIN_RELAY 0x18005B170ULL   // net::session::JoinGameRelay(const char *ip, u16 port, u32 sid, u8 slot) (TickRelayHandoff's client call)
#define DED_MARK_Y (-10000.0f)      // matchd's carrier State: position (0, -10000, 0) (matchd wire server_state)

static int g_ded_off = -1;          // t2r-no-dedicated.txt
static int g_ded;                   // this session is a dedicated match
static int g_ded_latched;           // decided for the current session
static int g_ded_skips, g_ded_dups; // carrier States dropped this session (marker / repeated sequence)
static uint32_t g_ded_seq[T2R_MAX_PEERS];   // last sequence winmm accepted per slot (dedicated: repeated carriers)
static uint8_t g_ded_seq_ok[T2R_MAX_PEERS];
static struct { uint32_t ip; uint16_t port; uint16_t ms; } g_ded_reg[DED_MAX_REGIONS];   // the daemon's region list (0xC5); ms 0xFFFF = no answer
static volatile LONG g_ded_nreg;

static int ded_is_off(void) {
    if (g_ded_off < 0) {
        FILE *f = exe_side_open("t2r-no-dedicated.txt", "r");
        g_ded_off = f != NULL;
        if (f) { fclose(f); xlog("dedicated: off (t2r-no-dedicated.txt)"); }
    }
    return g_ded_off;
}

// ns_apply_hook (netsmooth.c): 1 = drop this State before winmm applies it (a matchd carrier: marker body, or a repeated sequence)
static int ded_skip_state(uint8_t *peer, const void *data, uint32_t seq) {
    if (!g_ded || !peer || !data || IsBadReadPtr(data, 12) || IsBadReadPtr(peer, 8)) return 0;
    uint32_t slot = *(const uint32_t *)peer;
    const float *f = (const float *)data;
    if (f[1] == DED_MARK_Y && f[0] == 0.0f && f[2] == 0.0f) {
        if (!IsBadWritePtr(peer + 4, 1) && peer[4] && !peer[5]) peer[4] = 0;     // the handler just marked a free slot active: undo (no puppet / row / team count)
        if (g_ded_skips++ == 0) xlog("dedicated: match server carrier State (slot %u, marker) dropped - its events are read", slot);
        return 1;
    }
    if (slot < T2R_MAX_PEERS && g_ded_seq_ok[slot] && seq == g_ded_seq[slot]) {   // the same State again: only its event block is new
        if (g_ded_dups++ == 0) xlog("dedicated: match server carrier State (slot %u, repeated sequence %u) - its events are read", slot, seq);
        return 1;
    }
    return 0;
}
// ns_apply_body: winmm accepted a State of `slot` with this sequence
static void ded_note_seq(uint32_t slot, uint32_t seq) {
    if (slot < T2R_MAX_PEERS) { g_ded_seq[slot] = seq; g_ded_seq_ok[slot] = 1; }
}

static int ded_region_of(const char *ip, uint16_t port) {
    unsigned b0, b1, b2, b3;
    if (sscanf(ip, "%u.%u.%u.%u", &b0, &b1, &b2, &b3) != 4 || b0 > 255 || b1 > 255 || b2 > 255 || b3 > 255) return -1;
    if (b0 == 127) return -1;                           // a local Steam helper: always player-hosted
    uint32_t a = b0 | b1 << 8 | b2 << 16 | b3 << 24;
    int nr = (int)g_ded_nreg;
    for (int i = 0; i < nr && i < DED_MAX_REGIONS; i++)
        if (g_ded_reg[i].ip == a && g_ded_reg[i].port == port) return i;
    return -1;
}

static void ded_latch(void) {
    uint8_t role = DED_ROLE;
    if (role == 0) {
        if (g_ded_latched) {
            if (g_ded) xlog("dedicated: session over (%d marker / %d repeated carrier States dropped)", g_ded_skips, g_ded_dups);
            g_ded_skips = g_ded_dups = 0;
            g_ded = 0; g_ded_latched = 0;
            memset(g_ded_seq_ok, 0, sizeof g_ded_seq_ok);
        }
        return;
    }
    if (g_ded_latched) return;
    g_ded_latched = 1; g_ded = 0;
    memset(g_ded_seq_ok, 0, sizeof g_ded_seq_ok);
    if (ded_is_off()) return;
    char ip[16];
    memcpy(ip, (const void *)VMA(DED_MI_IP), 15); ip[15] = 0;
    uint16_t port = *(const volatile uint16_t *)VMA(DED_MI_PORT);
    uint32_t sid = *(const volatile uint32_t *)VMA(DED_MI_SID);
    uint8_t ys = *(const volatile uint8_t *)VMA(DED_MI_SLOT);
    int r = ded_region_of(ip, port);
    if (r < 0) { xlog("dedicated: player-hosted session (relay %.15s:%u, %d region(s) known)", ip, port, (int)g_ded_nreg); return; }
    g_ded = 1;
    if (role == 1) {
        // winmm hosts because the 0x04 record gave us slot 0: join the match server as slot 0 instead (JoinGameRelay = LeaveInternal + relay
        // register + Hello, exactly the call TickRelayHandoff makes for slot >= 1). Our own copy of the ip: JoinGameRelay resets the session first.
        xlog("dedicated: match server session, region %d (%.15s:%u), record slot %u: winmm made us host - joining the match server as slot 0", r, ip, port, ys);
        ((void (*)(const char *, uint32_t, uint32_t, uint32_t))VMA(DED_JOIN_RELAY))(ip, port, sid, 0);
        if (DED_ROLE != 2) xlog("dedicated: JoinGameRelay left role %u (relay unreachable?)", DED_ROLE);
        return;
    }
    xlog("dedicated: match server session, region %d (%.15s:%u), record slot %u", r, ip, port, ys);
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
    static uint64_t int_t;                        // Interrogation: where the two lockboxes are and what our team located (matchd's spawn rules)
    static int int_rev;
    if (!g_no_int && g_int.ok && g_int.on) {
        float lb[2][3] = {{0}};
        int f = (g_int.rev[0] ? 1 : 0) | (g_int.rev[1] ? 2 : 0);
        if (now - int_t > 10000 || f != int_rev) {
            uint8_t b[26];
            int k = f | (int_lockbox(0, lb[0]) ? 4 : 0) | (int_lockbox(1, lb[1]) ? 8 : 0);
            b[0] = 3; b[1] = (uint8_t)k;
            memcpy(b + 2, lb, 24);
            ded_send0(b, sizeof b);
            if (f != int_rev) xlog("dedicated: lockbox report (flags %d)", k);
            int_t = now; int_rev = f;
        }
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
        if (spn_d(pp[p], g_spn[c]) > 120.0f) continue;      // (a sniper sees further than 70 m)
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
static volatile LONG g_ded_noreg;     // the last 0xC5 listed no region (dedicated servers off): report every 5 min, not 15 s (daemon load)

static int ded_caps_rpc(const t2r_net *net, const t2r_sin *a, const char *tok) {
    uint8_t frame[3 + 64 + 2 + 3 * DED_MAX_REGIONS + 1];
    int nr = ded_is_off() ? 0 : (int)g_ded_nreg, pl = 64 + 2 + 3 * nr + 1;
    frame[0] = (uint8_t)(pl + 1); frame[1] = 0; frame[2] = DED_OP_CAPS;
    memcpy(frame + 3, tok, 64);
    frame[3 + 64] = ded_is_off() ? 0 : 1;       // bit0: this ext can play a dedicated match
    frame[3 + 65] = (uint8_t)nr;
    for (int i = 0; i < nr; i++) { frame[3 + 66 + 3 * i] = (uint8_t)i; memcpy(frame + 3 + 67 + 3 * i, &g_ded_reg[i].ms, 2); }
    int pref = (int)g_region_pref2;
    frame[3 + 66 + 3 * nr] = (uint8_t)(pref >= 0 && pref <= 3 ? pref : 0);   // REGION PREFERENCE: 0 ANY, 1 NORTH AMERICA, 2 EUROPE, 3 ASIA-PACIFIC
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
            InterlockedExchange(&g_ded_noreg, r == 0 || ded_is_off());
            if (r > 0 && !ded_is_off()) {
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
    static int seen_pref = -1;
    if (g_ded_fail >= 3 || DED_ROLE != 0 || match_substate() == 6) return;      // (t2r-no-dedicated.txt still sends the preference)
    if (!g_settings_ok) return;                     // (smoke) not before t2r-settings.txt is read: the first report said ANY for a moment
    uint64_t now = GetTickCount64();
    int pref = (int)g_region_pref2;
    if (seen_pref < 0) seen_pref = pref;
    else if (pref != seen_pref) { seen_pref = pref; next = 0; }                 // the row changed: report now, not in up to 15 s
    if (now < next) return;
    next = now + (g_ded_noreg ? 300000 : 15000);   // (no region: the report only carries the preference, which the daemon keeps)
    if (!tok[0] && !clan_token(tok)) { tok[0] = 0; return; }
    if (InterlockedCompareExchange(&g_ded_busy, 1, 0)) { next = now + 500; return; }     // (a report is in flight: the next one soon, a changed row must not wait 15 s)
    HANDLE h = CreateThread(NULL, 0, ded_worker, tok, 0, NULL);
    if (!h) { InterlockedExchange(&g_ded_busy, 0); return; }
    CloseHandle(h);
}

#define DED_HOST_DC_S 10.0f
#define DED_WINMM_TIMEOUT_S 5.0f
#define DED_HOLD_FROM_S 3.0f
#define DED_HOLD_LOG_AT 4.0f
static int g_ded_hold_off = -1;
static void ded_host_hold(void) {
    static float true_last, wrote, maxsil;
    static int on, held, gave_up, nlog;
    if (g_ded_hold_off < 0) {
        FILE *f = exe_side_open("t2r-no-ded-hold.txt", "r");
        g_ded_hold_off = f != NULL;
        if (f) { fclose(f); xlog("dedicated: host hold off (t2r-no-ded-hold.txt)"); }
    }
    if (g_ded_hold_off || !g_ded || DED_ROLE != 2 || !*(volatile uint8_t *)VMA(HM_WELCOMED) || match_substate() != 6) { on = 0; return; }
    volatile float *stamp = (volatile float *)(HM_PEERS_P + 0x14);
    float tnow = hm_now();
    float cur = *stamp;
    if (!on) { on = 1; true_last = cur; wrote = cur; held = gave_up = 0; maxsil = 0.0f; }
    else if (cur != wrote) true_last = cur;
    float sil = tnow - true_last;
    if (sil < DED_HOLD_LOG_AT) {
        if (held && LOGCAP(nlog, 40)) xlog("dedicated: match server heard again after %.1f s of silence - the match goes on", maxsil);
        held = gave_up = 0; maxsil = 0.0f;
    } else {
        if (sil > maxsil) maxsil = sil;
        if (!held && !gave_up) {
            held = 1;
            if (LOGCAP(nlog, 40)) xlog("dedicated: match server quiet %.1f s - winmm's %.0f s host timeout held until %.0f s of silence", sil, (double)DED_WINMM_TIMEOUT_S, (double)DED_HOST_DC_S);
        }
    }
    if (sil >= DED_HOST_DC_S) {
        if (held && !gave_up) { gave_up = 1; held = 0; if (LOGCAP(nlog, 40)) xlog("dedicated: match server quiet %.1f s - winmm's host timeout is let through", sil); }
        wrote = cur;
        return;
    }
    if (sil < DED_HOLD_FROM_S) { wrote = cur; return; }
    float target = true_last + (DED_HOST_DC_S - DED_WINMM_TIMEOUT_S);
    if (target > tnow) target = tnow;
    if (target > cur) *stamp = target;
    wrote = *stamp;
}

static void ded_tick(void) {
    ded_latch();
    ded_host_hold();
    ded_spawn_tick();
    ded_region_tick();
}
