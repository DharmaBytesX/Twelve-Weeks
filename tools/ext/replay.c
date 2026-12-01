// replay.c - match replay viewer. Included by t2r-ext.c right before feature_freecam, which it drives.
//
// A reviewer plays a recorded dedicated match (matchd-replay, tools/matchd-rs) into this client: the replay hub is this client's match
// server, so every recorded player is a normal puppet and the world events arrive as they did live. This file only adds the viewer:
//   - t2r-replay.txt next to the exe turns it on: "host=<hub address>" (default 127.0.0.1) and "port=<command port>" (default 7004);
//   - the free camera starts by itself in the match (feature_freecam: own body hidden, own input off, HUD off; nametags stay);
//   - keys: K pause / play, J / L back / forward 5 s (Shift 30 s), [ / ] speed half / double, Home restart, Tab next player to follow,
//     V view: free / third person / first person (the followed player's own camera = what they saw), 1-8 follow that slot;
//   - the hub's status line (4 times a second over UDP) gives the timeline drawn at the top of the screen.
// Nothing is sent to the live servers; without t2r-replay.txt nothing here runs.

static volatile int g_rpl_on;                 // t2r-replay.txt present
static int g_rpl_autostart;                   // feature_freecam: start the free camera once in this match
static int g_rpl_view;                        // 0 free, 1 third person, 2 first person
static int g_rpl_target = -1;                 // followed slot
static float g_rpl_dist = 3.2f;               // third person orbit distance
static struct {
    double t, dur, speed;
    int paused, slot, map, have;
    int n, slots[8], teams[8];
    char names[8][24], mode[24];
    uint64_t at;                             // GetTickCount64 of the last status
} g_rpl_st;
static char g_rpl_host[64] = "127.0.0.1";
static uint16_t g_rpl_port = 7004;

typedef struct { uint16_t family, port; uint32_t addr; char zero[8]; } rpl_sin;
static struct {
    HMODULE ws;
    uintptr_t s;
    uintptr_t (WINAPI *socket)(int, int, int);
    int (WINAPI *sendto)(uintptr_t, const char *, int, int, const void *, int);
    int (WINAPI *recvfrom)(uintptr_t, char *, int, int, void *, int *);
    int (WINAPI *ioctlsocket)(uintptr_t, long, unsigned long *);
    unsigned long (WINAPI *inet_addr)(const char *);
} g_rpln;

static int rpl_net(void) {
    if (g_rpln.s) return 1;
    static char wsa[512];
    if (!g_rpln.ws) {
        g_rpln.ws = LoadLibraryA("ws2_32.dll");
        if (!g_rpln.ws) return 0;
        ((int (WINAPI *)(WORD, void *))GetProcAddress(g_rpln.ws, "WSAStartup"))(0x0202, wsa);
        g_rpln.socket = (void *)GetProcAddress(g_rpln.ws, "socket");
        g_rpln.sendto = (void *)GetProcAddress(g_rpln.ws, "sendto");
        g_rpln.recvfrom = (void *)GetProcAddress(g_rpln.ws, "recvfrom");
        g_rpln.ioctlsocket = (void *)GetProcAddress(g_rpln.ws, "ioctlsocket");
        g_rpln.inet_addr = (void *)GetProcAddress(g_rpln.ws, "inet_addr");
    }
    if (!g_rpln.socket || !g_rpln.sendto || !g_rpln.recvfrom || !g_rpln.ioctlsocket || !g_rpln.inet_addr) return 0;
    uintptr_t s = g_rpln.socket(2 /* AF_INET */, 2 /* SOCK_DGRAM */, 17 /* UDP */);
    if (s == (uintptr_t)~0ULL) return 0;
    unsigned long nb = 1;
    g_rpln.ioctlsocket(s, (long)0x8004667E /* FIONBIO */, &nb);
    g_rpln.s = s;
    return 1;
}

static void rpl_send(const char *cmd) {
    if (!rpl_net()) return;
    rpl_sin a = {2, (uint16_t)((g_rpl_port >> 8) | (g_rpl_port << 8)), (uint32_t)g_rpln.inet_addr(g_rpl_host), {0}};
    g_rpln.sendto(g_rpln.s, cmd, (int)strlen(cmd), 0, &a, sizeof a);
    if (strcmp(cmd, "status")) xlog("replay: command '%s'", cmd);
}

// "T2RR t=12.34 dur=900.00 paused=0 speed=1 slot=3 map=19 mode=- players=0:0:Name,1:1:Name"
static void rpl_parse(const char *b) {
    if (strncmp(b, "T2RR ", 5)) return;
    double t = 0, dur = 0, sp = 1; int pa = 0, sl = -1, mp = 0;
    const char *p;
    if ((p = strstr(b, " t="))) t = atof(p + 3);
    if ((p = strstr(b, " dur="))) dur = atof(p + 5);
    if ((p = strstr(b, " speed="))) sp = atof(p + 7);
    if ((p = strstr(b, " paused="))) pa = atoi(p + 8);
    if ((p = strstr(b, " slot="))) sl = atoi(p + 6);
    if ((p = strstr(b, " map="))) mp = atoi(p + 5);
    g_rpl_st.mode[0] = 0;
    if ((p = strstr(b, " mode="))) { int i = 0; p += 6; while (*p && *p != ' ' && i < 23) g_rpl_st.mode[i++] = *p++; g_rpl_st.mode[i] = 0; }
    g_rpl_st.n = 0;
    if ((p = strstr(b, " players="))) {
        p += 9;
        while (*p && *p != ' ' && g_rpl_st.n < 8) {
            int s = atoi(p), tm = 0;
            const char *c = strchr(p, ':'); if (!c) break;
            tm = atoi(c + 1);
            c = strchr(c + 1, ':'); if (!c) break;
            c++;
            int i = 0; char *nm = g_rpl_st.names[g_rpl_st.n];
            while (*c && *c != ',' && *c != ' ' && i < 23) { nm[i++] = *c == '_' ? ' ' : *c; c++; }
            nm[i] = 0;
            g_rpl_st.slots[g_rpl_st.n] = s; g_rpl_st.teams[g_rpl_st.n] = tm; g_rpl_st.n++;
            p = c; if (*p == ',') p++;
        }
    }
    g_rpl_st.t = t; g_rpl_st.dur = dur; g_rpl_st.speed = sp; g_rpl_st.paused = pa; g_rpl_st.slot = sl; g_rpl_st.map = mp; g_rpl_st.have = 1;
    g_rpl_st.at = GetTickCount64();
}

// a replay hub answered within 3 s: only then does anything here act (a live match server never sends a T2RR status)
static int rpl_live(void) {
    return g_rpl_on && g_rpl_st.have && GetTickCount64() - g_rpl_st.at < 3000;
}

static int rpl_has_slot(int s) {
    for (int i = 0; i < g_rpl_st.n; i++) if (g_rpl_st.slots[i] == s) return 1;
    return 0;
}

static const char *rpl_name(int s) {
    for (int i = 0; i < g_rpl_st.n; i++) if (g_rpl_st.slots[i] == s) return g_rpl_st.names[i];
    return "?";
}

// the followed puppet's feet (locator, as icam_centroid reads it); 0 = none
static int rpl_body_pos(int slot, float *o) {
    typedef void *(*fn_proc)(uint64_t);
    typedef const float *(*fn_loc)(void *, float *);
    uint8_t *peer = slot >= 0 && slot < T2R_MAX_PEERS ? t2r_peer((uint32_t)slot) : NULL;
    if (!peer || IsBadReadPtr(peer, 0x68)) return 0;
    uint64_t h = *(uint64_t *)(peer + 0x60);
    if (!h || !peer[4]) return 0;
    uint8_t *proc = ((fn_proc)VMA(0x18000A200))(h);
    if (!proc) return 0;
    float b[16];
    const float *l = ((fn_loc)((uint8_t *)GetModuleHandleW(NULL) + 0x133db30))(proc + 0x100, b);
    if (!l) return 0;
    for (int i = 0; i < 3; i++) if (!(__builtin_fabsf(l[i]) < 100000.0f)) return 0;
    memcpy(o, l, 12);
    return 1;
}

// the followed player's own camera (winmm camera record +0xa9 position, +0xb5 rotation); 0 = none usable
static int rpl_peer_cam(int slot, float *pos, float *q) {
    uint8_t *peer = slot >= 0 && slot < T2R_MAX_PEERS ? t2r_peer((uint32_t)slot) : NULL;
    if (!peer || IsBadReadPtr(peer + 0xa9, 28)) return 0;
    memcpy(pos, peer + 0xa9, 12);
    memcpy(q, peer + 0xb5, 16);
    if (pos[0] == 0.0f && pos[1] == 0.0f && pos[2] == 0.0f) return 0;
    for (int i = 0; i < 3; i++) if (!(__builtin_fabsf(pos[i]) < 100000.0f)) return 0;
    float qn = q[0] * q[0] + q[1] * q[1] + q[2] * q[2] + q[3] * q[3];
    return qn > 0.8f && qn < 1.2f;
}

// feature_freecam asks: camera position (and in first person the look) for this frame. fw = the free camera's own look (mouse).
// Returns 0 = free flight, 1 = position set (look stays the mouse's), 2 = position and look set.
static int rpl_cam_override(float *p, float *look, const float *fw) {
    if (!rpl_live() || g_rpl_view == 0 || g_rpl_target < 0) return 0;
    if (g_rpl_view == 2) {
        float cp[3], q[4];
        if (!rpl_peer_cam(g_rpl_target, cp, q)) return 0;
        static const float Z[3] = {0, 0, 1};
        float fz[3];
        q_rot(q, Z, fz);
        float sg = g_fcam_sign ? (float)g_fcam_sign : 1.0f;     // the render camera's look axis sign (fcam_filter), same convention
        for (int i = 0; i < 3; i++) { p[i] = cp[i]; look[i] = fz[i] * sg; }
        return 2;
    }
    float b[3];
    if (!rpl_body_pos(g_rpl_target, b)) {
        float cp[3], q[4];
        if (!rpl_peer_cam(g_rpl_target, cp, q)) return 0;
        memcpy(b, cp, 12);
        b[1] -= 1.5f;
    }
    float tgt[3] = {b[0], b[1] + 1.55f, b[2]};
    for (int i = 0; i < 3; i++) p[i] = tgt[i] - fw[i] * g_rpl_dist;
    return 1;
}

static void rpl_follow_next(int dir) {
    if (!g_rpl_st.n) return;
    int cur = -1;
    for (int i = 0; i < g_rpl_st.n; i++) if (g_rpl_st.slots[i] == g_rpl_target) cur = i;
    int i = cur < 0 ? 0 : (cur + dir + g_rpl_st.n) % g_rpl_st.n;
    g_rpl_target = g_rpl_st.slots[i];
    if (!g_rpl_view) g_rpl_view = 1;
    xlog("replay: following slot %d '%s' (%s)", g_rpl_target, rpl_name(g_rpl_target), g_rpl_view == 2 ? "first person" : "third person");
}

static void feature_replay(void) {
    static int chk_at_frame = -1;
    static uint64_t chk;
    static uint64_t poll_at;
    static int was_in;
    if (chk_at_frame < 0 || g_frame >= chk) {
        chk = g_frame + 120; chk_at_frame = 0;
        FILE *f = exe_side_open("t2r-replay.txt", "r");
        int on = f != NULL;
        if (f) {
            char line[128];
            while (fgets(line, sizeof line, f)) {
                char *e = line + strlen(line);
                while (e > line && (e[-1] == '\n' || e[-1] == '\r' || e[-1] == ' ')) *--e = 0;
                if (!strncmp(line, "host=", 5) && line[5]) snprintf(g_rpl_host, sizeof g_rpl_host, "%s", line + 5);
                else if (!strncmp(line, "port=", 5)) { int p = atoi(line + 5); if (p > 0 && p < 65536) g_rpl_port = (uint16_t)p; }
            }
            fclose(f);
        }
        if (on != g_rpl_on) {
            g_rpl_on = on;
            xlog("replay: %s (hub commands %s:%u; K pause, J/L -5/+5 s (Shift 30 s), [ ] speed, Home restart, Tab follow next, V view, 1-8 follow slot)", on ? "ON" : "off", g_rpl_host, g_rpl_port);
        }
    }
    if (!g_rpl_on) return;
    int in = match_substate() == 6;
    if (in && !was_in) { g_rpl_autostart = 1; g_rpl_view = 0; g_rpl_target = -1; }
    was_in = in;
    uint64_t now = GetTickCount64();
    if (rpl_net()) {
        char b[1024];
        for (int k = 0; k < 8; k++) {
            rpl_sin from; int fl = sizeof from;
            int n = g_rpln.recvfrom(g_rpln.s, b, sizeof b - 1, 0, &from, &fl);
            if (n <= 0) break;
            b[n] = 0;
            rpl_parse(b);
        }
        if (now >= poll_at) { poll_at = now + 250; rpl_send("status"); }
    }
    if (!in || !rpl_live()) return;
    int sh = fc_key(VK_SHIFT) != 0;
    char cmd[48];
    if (fc_edge('K')) rpl_send("toggle");
    if (fc_edge('J')) { snprintf(cmd, sizeof cmd, "skip %d", sh ? -30 : -5); rpl_send(cmd); }
    if (fc_edge('L')) { snprintf(cmd, sizeof cmd, "skip %d", sh ? 30 : 5); rpl_send(cmd); }
    if (fc_edge(VK_OEM_4)) { snprintf(cmd, sizeof cmd, "speed %g", (g_rpl_st.speed > 0 ? g_rpl_st.speed : 1.0) / 2.0); rpl_send(cmd); }
    if (fc_edge(VK_OEM_6)) { snprintf(cmd, sizeof cmd, "speed %g", (g_rpl_st.speed > 0 ? g_rpl_st.speed : 1.0) * 2.0); rpl_send(cmd); }
    if (fc_edge(VK_HOME)) rpl_send("seek 0");
    if (fc_edge(VK_TAB)) rpl_follow_next(sh ? -1 : 1);
    if (fc_edge('V')) {
        g_rpl_view = (g_rpl_view + 1) % 3;
        if (g_rpl_view && g_rpl_target < 0) rpl_follow_next(1);
        xlog("replay: view %s", (const char *[]){"free", "third person", "first person"}[g_rpl_view]);
    }
    for (int s = 0; s < 8; s++) {
        if (fc_edge('1' + s) && rpl_has_slot(s)) {
            g_rpl_target = s;
            if (!g_rpl_view) g_rpl_view = 1;
            xlog("replay: following slot %d '%s'", s, rpl_name(s));
        }
    }
    if (g_rpl_target >= 0 && g_rpl_st.have && !rpl_has_slot(g_rpl_target) && now - g_rpl_st.at < 1000) {
        xlog("replay: slot %d left the recording - free camera", g_rpl_target);
        g_rpl_target = -1; g_rpl_view = 0;
    }
}

static void rpl_mmss(double t, char *o, size_t n) {
    int s = (int)(t < 0 ? 0 : t);
    snprintf(o, n, "%d:%02d", s / 60, s % 60);
}

// top-centre timeline (marker_draw_hook; 1280 x 720 HUD space, the afk_draw text calls)
static void replay_draw(void) {
    typedef void (*fn_txt)(...);
    typedef uint64_t (*fn_meas)(const char *, float);
    if (!g_rpl_on || match_substate() != 6) return;
    char a[32], d[32], l1[160], l2[160], bar[80];
    if (!g_rpl_st.have || GetTickCount64() - g_rpl_st.at > 3000) {
        snprintf(l1, sizeof l1, "REPLAY - NO ANSWER FROM THE REPLAY HUB (%s:%u)", g_rpl_host, g_rpl_port);
        l2[0] = 0; bar[0] = 0;
    } else {
        rpl_mmss(g_rpl_st.t, a, sizeof a); rpl_mmss(g_rpl_st.dur, d, sizeof d);
        snprintf(l1, sizeof l1, "REPLAY  %s / %s  x%g%s", a, d, g_rpl_st.speed, g_rpl_st.paused ? "  PAUSED" : "");
        int w = 48, k = g_rpl_st.dur > 0 ? (int)(g_rpl_st.t / g_rpl_st.dur * w + 0.5) : 0;
        if (k > w) k = w;
        bar[0] = '[';
        for (int i = 0; i < w; i++) bar[1 + i] = i < k ? '=' : i == k ? '|' : '-';
        bar[w + 1] = ']'; bar[w + 2] = 0;
        if (g_rpl_view && g_rpl_target >= 0)
            snprintf(l2, sizeof l2, "%s: %s (slot %d)   K pause  J/L -5/+5 s  [ ] speed  Tab next  V view", g_rpl_view == 2 ? "FIRST PERSON" : "FOLLOWING", rpl_name(g_rpl_target), g_rpl_target);
        else
            snprintf(l2, sizeof l2, "FREE CAMERA   K pause  J/L -5/+5 s  [ ] speed  Tab follow  V view  WASD / mouse fly");
    }
    const char *L[3] = {l1, bar, l2};
    const float S[3] = {0.9f, 0.7f, 0.6f}, Y[3] = {14.0f, 36.0f, 54.0f};
    const uint32_t C[3] = {0xFFE1B23Cu, 0xFFDCE6EAu, 0xFFB0B8BCu};
    for (int i = 0; i < 3; i++) {
        if (!L[i][0]) continue;
        uint64_t wh = ((fn_meas)VMA(0x1800051B0))(L[i], S[i]);
        float w; uint32_t lw = (uint32_t)wh; memcpy(&w, &lw, 4);
        if (!(w > 0.0f && w < 1280.0f)) continue;
        ((fn_txt)VMA(0x1800039D0))(fbits(640.0f - w * 0.5f), fbits(Y[i]), fbits(S[i]), (uint64_t)C[i], "%s", L[i]);
    }
}
