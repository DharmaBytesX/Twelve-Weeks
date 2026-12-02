// voice.c - in-game voice chat (VOIP,). Included by t2r-ext.c after netdirect.c (uses g_nd, recv_hook, xlog, dc_call).
// Design + engine decode: re/voip-spike-1123.md (runs 2-7), re/voip-spike-1123/feature-design.md.
//
// Capture: the default Windows recording device through waveIn (system winmm), 16 kHz mono, 20 ms frames, on a capture thread.
//   Push to talk (default key V, t2r-voice.txt key=) or open mic (energy gate with 400 ms hang). A test source (t2r-voice.txt
//   test=<16 kHz mono wav> or test=tone) replaces the microphone for A/B runs: 2 s talk, 2 s silence, sent with no key.
// Codec: IMA ADPCM, every 20 ms frame self-contained ([i16 predictor][u8 step index][nibbles]). 16 kHz (163 B / frame) on the
//   direct Steam path, 8 kHz (83 B / frame) on the winmm event path (the reliable queue: smaller and fewer messages).
// Transport: packet [u8 0x10 | codec][u16 seq of the first frame][u8 frames][u8 flags][frames], 2 frames (40 ms) per packet.
//   Steam helper match: netdirect kind 4 straight to the peer (helper op 05, unreliable, no helper change needed). Otherwise winmm
//   ext message MSG_VOICE 0xD0 to the slot. Sent to teammates; to enemies too when proximity chat is on (t2r-voice.txt prox=1)
//   and they are within VC_PROX_SEND m.
// Playback: through the game's audio engine (the spike's route): an external-tone grain (type 0x38) on a patched never-played
//   single-tone sound per talker slot, started with play-sound-at-joint on the talker's head. The engine's callback asks for 20 ms
//   buffers (vc_cb), filled from the talker's jitter ring (48 kHz). Our spawn wrapper gives the sound a private sfx-info copied from
//   a real vox line (3D, full level to 2 m, fading to 100 m, the vox line's flag bits 0x1000200), level 0 dB; an enemy (proximity)
//   full level to 10 m, silent at 40 m. The record
//   group byte is 2 = the Dialogue slider (and General), so OPTIONS > AUDIO > DIALOGUE turns voice up and down.
// Mute: t2r-voice-mute.txt, one player name per line (vc_mute_toggle writes it). A muted talker is not played; vc_talking() still says
//   it talks (the icon shows it muted).
// Logs "voice: ...". Off: t2r-voice.txt with the line off (or on=0), or t2r-no-voice.txt.
#define MSG_VOICE 0xD0
static void vc_rows_tick(void);
#define VC_RATE_IN 16000
#define VC_F16 320                     // samples per 20 ms frame at 16 kHz
#define VC_F8 160
#define VC_FB16 (3 + VC_F16 / 2)       // encoded frame bytes
#define VC_FB8 (3 + VC_F8 / 2)
#define VC_PER_PKT 2
#define VC_CODEC16 1
#define VC_CODEC8 2
#define VC_RING 48000                  // per talker, 1 s at 48 kHz
#define VC_OUT 960                     // engine buffer: 20 ms at 48 kHz
#define VC_PREBUF (g_ded ? VC_OUT * 6 : VC_OUT * 4)   // (old fixed start, now VC_ENGQ + margin) 80 ms buffered before the engine voice starts; 120 ms in a dedicated match (the
                                                    // match server path delivers in bursts: lag and crackling)
#define VC_MAXBUF (VC_OUT * 15)        // (old fixed latency cap, see vc_max_need)
// Jitter buffer. The engine asks for its three queued buffers at once when a voice starts (60 ms), so the old start buffer of 80 ms left only
// 20 ms of real margin (A/B logs: underruns on up to a quarter of the frames with 0 packets lost, each one a rebuffer gap = a choppy lag).
// Now: start = the engine queue + a per-talker margin. Every underrun mid-spurt adds 40 ms of margin (up to 300 ms); 15 s of clean playback
// takes 20 ms back down to the start value. The margin lives for the match (a talker's link keeps its character).
#define VC_ENGQ (VC_OUT * 3)
#define VC_MARGIN0 (g_ded ? VC_OUT * 4 : VC_OUT * 3)                     // 80 ms dedicated (one more hop), 60 ms otherwise
#define VC_MARGIN_MAX (VC_OUT * 15)                                       // 300 ms
#define VC_MARGIN_UP (VC_OUT * 2)
#define VC_MARGIN_CLEAN_MS 15000
#define VC_HANG_MS 400                 // a talker with no packet for this long has stopped (the engine voice ends when the ring is empty)
#define VC_PROX_SEND 60.0f
#define VC_ENEMY_RANGE VC_PROX_SEND   // enemies get the team falloff; past this nothing is sent / played
// proximity chat with enemies ON by default (t2r-voice.txt prox=0 turns it off in dev builds)
#define VC_NCAP 12                     // capture buffers queued with waveIn (240 ms)
#define VC_TXQ 64

// ---------------------------------------------------------------- IMA ADPCM
static const int16_t VC_STEP[89] = {7, 8, 9, 10, 11, 12, 13, 14, 16, 17, 19, 21, 23, 25, 28, 31, 34, 37, 41, 45, 50, 55, 60, 66, 73, 80, 88, 97,
    107, 118, 130, 143, 157, 173, 190, 209, 230, 253, 279, 307, 337, 371, 408, 449, 494, 544, 598, 658, 724, 796, 876, 963, 1060, 1166, 1282,
    1411, 1552, 1707, 1878, 2066, 2272, 2499, 2749, 3024, 3327, 3660, 4026, 4428, 4871, 5358, 5894, 6484, 7132, 7845, 8630, 9493, 10442, 11487,
    12635, 13899, 15289, 16818, 18500, 20350, 22385, 24623, 27086, 29794, 32767};
static const int8_t VC_IDX[16] = {-1, -1, -1, -1, 2, 4, 6, 8, -1, -1, -1, -1, 2, 4, 6, 8};
typedef struct { int pred, idx; } vc_adpcm;
static int vc_adpcm_step(vc_adpcm *s, int code) {
    int st = VC_STEP[s->idx], diff = st >> 3;
    if (code & 4) diff += st;
    if (code & 2) diff += st >> 1;
    if (code & 1) diff += st >> 2;
    s->pred += code & 8 ? -diff : diff;
    if (s->pred > 32767) s->pred = 32767; else if (s->pred < -32768) s->pred = -32768;
    s->idx += VC_IDX[code]; if (s->idx < 0) s->idx = 0; else if (s->idx > 88) s->idx = 88;
    return s->pred;
}
// encode n samples (n even) into out: [i16 pred][u8 idx][n / 2 bytes]; returns bytes. s carries across frames.
static int vc_enc(vc_adpcm *s, const int16_t *in, int n, uint8_t *out) {
    int16_t p = (int16_t)s->pred; memcpy(out, &p, 2); out[2] = (uint8_t)s->idx;
    for (int i = 0; i < n; i++) {
        int st = VC_STEP[s->idx], d = in[i] - s->pred, code = 0;
        if (d < 0) { code = 8; d = -d; }
        if (d >= st) { code |= 4; d -= st; }
        if (d >= st >> 1) { code |= 2; d -= st >> 1; }
        if (d >= st >> 2) code |= 1;
        vc_adpcm_step(s, code);
        if (i & 1) out[3 + i / 2] |= (uint8_t)(code << 4); else out[3 + i / 2] = (uint8_t)code;
    }
    return 3 + n / 2;
}
static void vc_dec(const uint8_t *in, int n, int16_t *out) {
    vc_adpcm s; int16_t p; memcpy(&p, in, 2); s.pred = p; s.idx = in[2] > 88 ? 88 : in[2];
    for (int i = 0; i < n; i++) out[i] = (int16_t)vc_adpcm_step(&s, (in[3 + i / 2] >> (i & 1 ? 4 : 0)) & 15);
}

// ---------------------------------------------------------------- state
typedef struct {                       // one encoded 20 ms frame, capture thread -> game thread
    uint16_t seq; uint8_t end;         // end = the spurt stopped (no audio in this entry)
    uint8_t a16[VC_FB16], a8[VC_FB8];
} vc_txf;
typedef struct {
    int16_t ring[VC_RING]; uint32_t r, w;              // 48 kHz samples, r / w free running (mod VC_RING)
    int16_t out[3][VC_OUT];                            // the engine's three queued buffers
    uint64_t handle;                                   // engine voice (callback handle), 0 = none
    int playing, pend_fail;
    uint64_t last_rx, first_rx, start_ms, retry_ms;
    uint16_t next_seq; int have_seq;
    int16_t h16[16]; uint32_t hi;                      // last 16 kHz samples (the 3x FIR upsampler's history)
    uint32_t margin; uint64_t clean_ms;                // jitter margin in 48 kHz samples (0 = VC_MARGIN0), last underrun / step down
    uint32_t frames, lost, late, dropped, spurts, starts, under;
    float level;                                       // 0..1, decays (icon animation)
    int path;                                          // 1 direct, 2 winmm
    int rebuf;                                         // ran dry mid-spurt: silent until VC_PREBUF is buffered again (crackle fix)
    int16_t lastout;                                   // last sample handed to the engine (the fade into a gap starts there)
    uint64_t last_cb;                                  // last engine callback for this talker's voice (stuck-voice watchdog)
    uint32_t stuck;                                    // engine voices freed by the watchdog (they vanished with no end callback)
} vc_talker;
static uint32_t vc_margin(const vc_talker *t) { return t->margin ? t->margin : (uint32_t)VC_MARGIN0; }
static uint32_t vc_start_need(const vc_talker *t) { return VC_ENGQ + vc_margin(t); }          // before the engine voice starts
static uint32_t vc_max_need(const vc_talker *t) { return vc_start_need(t) + VC_OUT * 8; }   // more queued: the oldest is dropped (latency cap)
static void vc_underrun(vc_talker *t) {                                                      // ran dry mid-spurt (lock held)
    uint32_t m = vc_margin(t) + VC_MARGIN_UP;
    t->margin = m > VC_MARGIN_MAX ? VC_MARGIN_MAX : m; t->clean_ms = GetTickCount64(); t->under++;
}
static void vc_margin_decay(vc_talker *t, uint64_t now) {                                    // game thread, lock held
    if (!t->margin || t->margin <= (uint32_t)VC_MARGIN0) return;
    if (!t->clean_ms) { t->clean_ms = now; return; }
    if (now - t->clean_ms < VC_MARGIN_CLEAN_MS) return;
    t->margin -= VC_OUT; t->clean_ms = now;
}
static struct {
    int inited, on, mode_open, prox, vk, pad, test_tone, lob_open, lob_port; float vad, gain; char test[MAX_PATH];
    uint64_t next_cfg; FILETIME cfg_mt, mute_mt;
    char mute[16][24]; int nmute;
    // capture
    HANDLE th, ev; volatile LONG run, tx_want, txing; HWAVEIN wi; WAVEHDR hdr[VC_NCAP]; int16_t cbuf[VC_NCAP][VC_F16];
    int16_t *test_pcm; int test_n;
    vc_txf txq[VC_TXQ]; volatile LONG txw, txr;
    uint16_t seq; vc_adpcm e16, e8;
    volatile LONG level_me;                            // own mic level * 1000 while sending (own icon)
    // playback
    CRITICAL_SECTION cs; int cs_ok;
    vc_talker t[T2R_MAX_PEERS];
    volatile LONG pend; uint64_t pend_ms; int spawn_slot, spawn_seen, spawn_late;              // talker slot whose engine voice was just started (first unknown callback handle = it)
    int cb_ok, hook_ok, npool;
    uint64_t pool_sid[T2R_MAX_PEERS]; const char *pool_name[T2R_MAX_PEERS];
    uint64_t next_patch;
    uint8_t info_team[0x100], info_enemy[0x100]; uint8_t *info_src;
    uint8_t vox_info[0x100]; volatile LONG vox_ok, info_gen;    // a real vox line's sfx-info (first spawn with flags 0x1000200), copied for the voice
    uint32_t tx_pkts, tx_direct, tx_winmm, tx_skip, rx_pkts, rx_flood, cb_n, cb_stray; uint64_t tx_bytes;
    uint64_t next_stat;
    // winmm / waveIn
    MMRESULT (WINAPI *wi_open)(LPHWAVEIN, UINT, LPCWAVEFORMATEX, DWORD_PTR, DWORD_PTR, DWORD);
    MMRESULT (WINAPI *wi_prep)(HWAVEIN, LPWAVEHDR, UINT);
    MMRESULT (WINAPI *wi_unprep)(HWAVEIN, LPWAVEHDR, UINT);
    MMRESULT (WINAPI *wi_add)(HWAVEIN, LPWAVEHDR, UINT);
    MMRESULT (WINAPI *wi_start)(HWAVEIN);
    MMRESULT (WINAPI *wi_reset)(HWAVEIN);
    MMRESULT (WINAPI *wi_close)(HWAVEIN);
} g_vc;
// lobby voice (2D, menus / FIND MATCH, re/voip-spike-1123/lobby-voice-design.md): the server tells our Steam helper who is in our voice room
// (party, else the last match's group, at most 8; never the whole queue); the helper sends the packets to them over Steam and gives us
// [09] the member list and [08][room index][packet]. Playback = our own waveOut mixer (vc_lob_mix, called by mix_thread) x Dialogue x General.
// Push to talk in the lobby even with OPEN MIC chosen, unless t2r-voice.txt has lobby=open. Our own loopback socket to the
// helper (port 7777 = every launcher's, t2r-voice.txt helper=<port>); closed in a match (netdirect.c's socket takes over there).
#define VC_LOB 8
static struct {
    int dead, tries, ok, n; uintptr_t s; nd_fn_send send; nd_fn_recv recv; nd_fn_close close;
    uint64_t next_open, next_hello, hello_ms;
    uint8_t idx[VC_LOB]; char name[VC_LOB][25];        // the other members: room index + name (helper [09])
    vc_talker t[VC_LOB];                               // by room index
    int play[VC_LOB];                                  // mixer: talker is playing (prebuffered)
    volatile LONG on;                                  // in a room with someone: capture runs, the mixer pulls
    volatile float gain;                               // Dialogue (squared, the game's taper) x General
    uint32_t tx, rx, rx_flood, bad, lists; uint64_t tx_bytes, next_stat;
} g_lob;
// sounds the voice plays through: single-tone, always loaded in MP (gbl-hud.bnk), never played by MP or by the mod (re/voip-spike-1123.md)
static const char *const VC_POOL[] = {
    "sfx-tutorial-new-recipe", "sfx-tutorial-new-weapon", "sfx-tutorial-map-update", "sfx-tutorial-holster-unlocked",
    "sfx-tutorial-new-upgrade-manual", "sfx-tutorial-map-location-complete", "sfx-tutorial-collectible-found", "sfx-ui-sp-give-gift-ammo",
    "sfx-ui-sp-give-gift-health", "sfx-ui-sp-speedrun-new-record", "sfx-tutorial-world-space-3d", "sfx-hud-abby-momentum-ability-used",
};
static double vc_qms(void) { static LARGE_INTEGER f; LARGE_INTEGER q; if (!f.QuadPart) QueryPerformanceFrequency(&f); QueryPerformanceCounter(&q); return (double)q.QuadPart * 1000.0 / (double)f.QuadPart; }
static uint32_t vc_buffered(const vc_talker *t) { return t->w - t->r; }

// ---------------------------------------------------------------- config / mute
static int vc_file_mtime(const char *name, FILETIME *mt) {
    char p[MAX_PATH]; GetModuleFileNameA(NULL, p, MAX_PATH); char *s = strrchr(p, '\\'); if (!s) return 0;
    snprintf(s + 1, (size_t)(p + MAX_PATH - s - 1), "%s", name);
    WIN32_FILE_ATTRIBUTE_DATA a; if (!GetFileAttributesExA(p, GetFileExInfoStandard, &a)) { memset(mt, 0, sizeof *mt); return 0; }
    *mt = a.ftLastWriteTime; return 1;
}
// a file the poll cache (fa_poll) remembers as absent stays "absent" for up to ~2 s after it is created, so a reload right after
// its mtime changed read nothing and the new mtime was kept: the mute list (or settings) never loaded (run 9: Bravo muted, still heard).
// Drop the cache entry before such a reload.
static void vc_side_forget(const char *name) {
    char p[MAX_PATH]; GetModuleFileNameA(NULL, p, MAX_PATH); char *s = strrchr(p, 92); if (!s) return;
    snprintf(s + 1, (size_t)(p + MAX_PATH - s - 1), "%s", name);
    fa_forget(p);
}
static void vc_load_mute(void) {
    g_vc.nmute = 0;
    FILE *f = exe_side_open("t2r-voice-mute.txt", "r");
    if (!f) return;
    char ln[64];
    while (g_vc.nmute < 16 && fgets(ln, sizeof ln, f)) { ln[strcspn(ln, "\r\n")] = 0; if (ln[0]) snprintf(g_vc.mute[g_vc.nmute++], 24, "%.23s", ln); }
    fclose(f);
}
// pan test (t2r-voice.txt pantest=1; A/B: neither side was directional): in a match, every 2.5 s one 1 s 600 Hz burst at a fixed
// point 4 m right / left of the camera: phases 0/1 = our voice sound (talker slot VPT_SLOT, fed here), 2/3 = the stock knife hit (positional
// control). A process-loopback capture compares the left / right level of each burst ("voice pantest:" lines carry the QPC). The spawn
// wrapper logs the spawn flags and the sfx-info of both sounds (a 2D switch would differ between them).
#define VPT_SLOT (T2R_MAX_PEERS - 1)
// Run 2 (pan-1124b, after run 1 proved the voice spawn 2D: descriptor [si+0x188] flags 0x100000001 vs the knife's 0x280000, fixed pan):
// 7 phases: 0/1 voice with bit 0 cleared, 2/3 voice with the knife's descriptor flags, 4/5 knife, 6 a real vox line on our body (winmm
// VMA 0x18004B800) with every spawn in the next 800 ms logged - the flags a vox line gets are what the voice should copy.
static struct { int on, ph, logs, wlogs; uint64_t next, knife, flags_orig, want, vox_until; } g_vpt;
static float g_vct_lead = 1.0f;          // nametag icon lead in draw frames (t2r-voice.txt taglead=, 0 = off)
#define VC_AGC_TARGET 5000.0f           // speech RMS the automatic gain aims for (about -16 dBFS)
#define VC_AGC_FLOOR 150.0f             // frames under this RMS (after MICROPHONE VOLUME) are not speech: no gain change
// teammate falloff (t2r-voice.txt teamfull= / teamexp= / teamrange=, live). sweep (camera distance, dB vs no falloff): past +0x44 the
// loss is about -12 x exponent x ln(1 + (d - full) / 2 m), so exponent 3 is a cliff; a vox line peaks -4 dB at 15 m, -2.5 at 30 m, -14 at 55 m.
// 10 m / 0.6: about -9 dB at 15 m, -16 at 30 m, -22 at 55 m - a shout (+10 dB over normal talk, the slow gain keeps it) carries like a vox
// line, normal talk is quieter, a whisper (-25 dB) is gone past ~25 m.
static float g_vc_tfull = 10.0f, g_vc_texp = 0.6f, g_vc_trange = 100.0f;
static struct { int on, say, vk, n, slot, ph, logs, prev, nb, bi, si, restore, tnb, tbi; uint64_t burst_at, win_until, next_poll, t0, tt0; float sv[3]; char peer[MAX_PATH]; } g_vdl;     // distance logger (t2r-voice.txt distlog=1 distkey= distpeer=<talker folder> on the listener, distsay=1 on the talker)
#define VDL_GAP 2200                        // ms from one reference burst to the next (1 s noise, then the voice ends: VC_HANG_MS + ring drain)
static float g_vds[8][3]; static int g_vds_n;   // listener: t2r-voice.txt distsweep=full:exp:range,... one reference burst per entry, each with its own team falloff
static volatile LONG g_vdl_burst;          // talker: noise frames still to send in place of the mic
static void vdl_noise(int i, int16_t *out);
static uint64_t g_vc_vflags;                // t2r-voice.txt vflags=<hex>: the voice's exact spawn descriptor flags (0 = bit 0 cleared + 0x1000200)
static float g_vox_full = -1.0f, g_vox_exp = -1.0f, g_vox_range = -1.0f;   // voxfull= / voxexp= / voxrange=: vox line falloff override (-1 = the line's own)
static uint8_t g_vox_mine[0x100]; static uint8_t *g_vox_mine_src; static LONG g_vox_mine_gen = -1;
static int64_t g_vc_recfl = -1, g_vc_rec11 = -1;    // t2r-voice.txt recflags= / rec11=: the voice sound record's flags (+4) / byte +0x11 (-1 = as loaded)
static int g_vc_nostuck;                                      // t2r-voice.txt nostuck=1: no stuck-voice watchdog (old behaviour)
#define VC_STUCK_MS 1500                                      // a playing talker with no engine callback for this long has lost its voice
static int g_vc_testlive;                                     // t2r-voice.txt testlive=1: the test source plays nonstop through the real gate (mic spam check, bans, cut)
static int g_vc_recdump; static char g_vc_recdump2[512];      // t2r-voice.txt recdump=1, recdump2=<names,...>
static int g_vc_agc_on = 1; static volatile float g_vc_agc_g = 1.0f; static double g_vc_agc_sum; static int g_vc_agc_n;
// mic spam detector state (the check itself: vs_push below)
#define VS_N 1000                                 // 20 s of 20 ms frames
static struct { uint8_t db[VS_N], sent[VS_N]; int i, n, act, run; float duty_min, dips_max; uint64_t next; volatile LONG hit; uint64_t cut_until; } g_vs = {.act = 1, .duty_min = 0.90f, .dips_max = 0.10f};
static void vc_load_cfg(void) {
    g_vpt.on = 0; g_vc_recfl = g_vc_rec11 = -1; g_vc_recdump = 0; g_vc_recdump2[0] = 0; g_vc_testlive = 0; g_vc_vflags = 0; g_vox_full = g_vox_exp = g_vox_range = -1.0f; g_vdl.on = 0; g_vdl.say = 0; g_vdl.peer[0] = 0; g_vds_n = 0; g_vdl.vk = VK_F7; g_vct_lead = 1.0f; g_vc_agc_on = 1; g_vc_tfull = 10.0f; g_vc_texp = 0.6f; g_vc_trange = 100.0f;
    g_vc.on = !g_voice_off; g_vc.mode_open = g_voice_mode != 0; g_vc.prox = 1; g_vc.lob_open = 0; g_vc.lob_port = 7777; g_vc.vk = g_ptt_vk ? g_ptt_vk : VC_KEYS[g_voice_key >= 0 && g_voice_key < 6 ? g_voice_key : 0]; g_vc.vad = 700.0f; g_vc.gain = 1.0f; g_vc.pad = 0; g_vc.test[0] = 0; g_vc.test_tone = 0;
    FILE *f = exe_side_open("t2r-no-voice.txt", "r");
    if (f) { fclose(f); g_vc.on = 0; return; }
    f = exe_side_open("t2r-voice.txt", "r");
    if (f) {
        char ln[MAX_PATH + 16];
        while (fgets(ln, sizeof ln, f)) {
            ln[strcspn(ln, "\r\n")] = 0;
            char *v = strchr(ln, '='); if (v) *v++ = 0;
            if (!strcmp(ln, "off") || (!strcmp(ln, "on") && v && atoi(v) == 0)) g_vc.on = 0;
            else if (!strcmp(ln, "mode") && v) g_vc.mode_open = !strcmp(v, "open");
            else if (!strcmp(ln, "key") && v) { int k = (int)strtol(v, NULL, 0); if (!k && v[0]) k = toupper((unsigned char)v[0]); if (k > 0 && k < 256) g_vc.vk = k; }
            else if (!strcmp(ln, "vad") && v) g_vc.vad = (float)atof(v);
            else if (!strcmp(ln, "pad") && v) g_vc.pad = (int)strtol(v, NULL, 0) & 0xffff;      // XInput button mask held = push to talk on a pad (0 = none)
            else if (!strcmp(ln, "gain") && v) g_vc.gain = (float)atof(v);
            else if (!strcmp(ln, "prox") && v) g_vc.prox = atoi(v) != 0;
            else if (!strcmp(ln, "pantest") && v) g_vpt.on = atoi(v) != 0;
            else if (!strcmp(ln, "distlog") && v) g_vdl.on = atoi(v) != 0;
            else if (!strcmp(ln, "recflags") && v) g_vc_recfl = (int64_t)strtoll(v, NULL, 0);
            else if (!strcmp(ln, "rec11") && v) g_vc_rec11 = (int64_t)strtoll(v, NULL, 0);
            else if (!strcmp(ln, "recdump") && v) g_vc_recdump = atoi(v) != 0;
            else if (!strcmp(ln, "testlive") && v) g_vc_testlive = atoi(v) != 0;
            else if (!strcmp(ln, "nostuck") && v) g_vc_nostuck = atoi(v) != 0;
            else if (!strcmp(ln, "recdump2") && v) snprintf(g_vc_recdump2, sizeof g_vc_recdump2, "%s", v);
            else if (!strcmp(ln, "vflags") && v) g_vc_vflags = strtoull(v, NULL, 0);
            else if (!strcmp(ln, "voxfull") && v) { float x = (float)atof(v); if (x >= 0.1f && x <= 200.0f) g_vox_full = x; }
            else if (!strcmp(ln, "voxexp") && v) { float x = (float)atof(v); if (x >= 0.1f && x <= 8.0f) g_vox_exp = x; }
            else if (!strcmp(ln, "voxrange") && v) { float x = (float)atof(v); if (x >= 2.0f && x <= 3000.0f) g_vox_range = x; }
            else if (!strcmp(ln, "distsay") && v) g_vdl.say = atoi(v) != 0;
            else if (!strcmp(ln, "distsweep") && v) {
                g_vds_n = 0;
                for (const char *p = v; *p && g_vds_n < 8; ) {
                    float a, b, c; int used = 0;
                    if (sscanf(p, "%f:%f:%f%n", &a, &b, &c, &used) != 3 || used <= 0) break;
                    if (a >= 0.1f && a <= 3000.0f && b >= 0.05f && b <= 16.0f && c >= 1.0f && c <= 5000.0f) { g_vds[g_vds_n][0] = a; g_vds[g_vds_n][1] = b; g_vds[g_vds_n][2] = c; g_vds_n++; }
                    p += used; while (*p == ',' || *p == ' ') p++;
                }
            }
            else if (!strcmp(ln, "distpeer") && v) snprintf(g_vdl.peer, sizeof g_vdl.peer, "%s", v);
            else if (!strcmp(ln, "distkey") && v) { int k = (int)strtol(v, NULL, 0); if (k > 0 && k < 256) g_vdl.vk = k; }
            else if (!strcmp(ln, "agc") && v) g_vc_agc_on = atoi(v) != 0;
            else if (!strcmp(ln, "spamact") && v) g_vs.act = atoi(v) != 0;
            else if (!strcmp(ln, "spamduty") && v) { float x = (float)atof(v); if (x > 0.1f && x <= 1.0f) g_vs.duty_min = x; }
            else if (!strcmp(ln, "spamdips") && v) { float x = (float)atof(v); if (x >= 0.0f && x < 0.5f) g_vs.dips_max = x; }
            else if (!strcmp(ln, "teamfull") && v) { float x = (float)atof(v); if (x >= 0.5f && x <= 200.0f) g_vc_tfull = x; }
            else if (!strcmp(ln, "teamexp") && v) { float x = (float)atof(v); if (x >= 0.1f && x <= 4.0f) g_vc_texp = x; }
            else if (!strcmp(ln, "teamrange") && v) { float x = (float)atof(v); if (x >= 5.0f && x <= 3000.0f) g_vc_trange = x; }
            else if (!strcmp(ln, "taglead") && v) { float l = (float)atof(v); g_vct_lead = l < 0.0f ? 0.0f : l > 3.0f ? 3.0f : l; }
            else if (!strcmp(ln, "lobby") && v) g_vc.lob_open = !strcmp(v, "open");
            else if (!strcmp(ln, "helper") && v) { int pt = atoi(v); if (pt > 0 && pt < 65536) g_vc.lob_port = pt; }
            else if (!strcmp(ln, "test") && v) { if (!strcmp(v, "tone")) g_vc.test_tone = 1; else snprintf(g_vc.test, sizeof g_vc.test, "%s", v); }
        }
        fclose(f);
    }
}
// VOICE BANS: chat.c's S_MUTE poll (every 60 s, at once on a new match) hands
// the server's answer here (social.py voicebans.txt + automatic mic spam bans). left: 0 / -1 = for good / seconds left at g_vb.ms - while banned
// our mic is never sent and push to talk shows VOICE BANNED in the chat box. names: the voice-banned players of our match - their voice is
// dropped here like a mute, so a modded sender that ignores its own ban is still not heard.
static struct { int left; uint64_t ms, note_at; char why[96], nm[12][24]; int n; } g_vb;
static void vc_vban_set(int left, const char *why, char (*names)[24], int n) {
    if ((left != 0) != (g_vb.left != 0)) xlog("voice: %s by the server%s%s", left ? "VOICE BANNED" : "voice ban over", left && why && why[0] ? ": " : "", left && why ? why : "");
    g_vb.left = left; g_vb.ms = GetTickCount64();
    snprintf(g_vb.why, sizeof g_vb.why, "%s", left && why ? why : "");
    int ch = n != g_vb.n;
    for (int i = 0; i < n && i < 12 && !ch; i++) ch = strcmp(g_vb.nm[i], names[i]) != 0;
    g_vb.n = n < 12 ? n : 12;
    for (int i = 0; i < g_vb.n; i++) snprintf(g_vb.nm[i], sizeof g_vb.nm[0], "%s", names[i]);
    if (ch) { char b[320]; int o = 0; for (int i = 0; i < g_vb.n; i++) o += snprintf(b + o, SNLEFT(b, o), "%s%s", i ? ", " : "", g_vb.nm[i]); xlog("voice: voice-banned in this match: %s", g_vb.n ? b : "nobody"); }
}
static int vc_vban_left(void) {
    if (g_vb.left <= 0) return g_vb.left;
    int64_t left = (int64_t)g_vb.left - (int64_t)((GetTickCount64() - g_vb.ms) / 1000);
    return left > 0 ? (int)left : 0;
}
static void vc_vban_note(void) {                     // push to talk while banned: once per 20 s in the chat box
    uint64_t now = GetTickCount64();
    if (now < g_vb.note_at) return;
    g_vb.note_at = now + 20000;
    int left = vc_vban_left();
    char t[200], tl[48];
    if (left < 0) snprintf(tl, sizeof tl, "%s", nt_pl() ? "NA ZAWSZE" : "FOR GOOD");
    else if (left >= 3600) snprintf(tl, sizeof tl, nt_pl() ? "JESZCZE %dH %02dMIN" : "%dH %02dM LEFT", left / 3600, left % 3600 / 60);
    else snprintf(tl, sizeof tl, nt_pl() ? "JESZCZE %d MIN" : "%d MIN LEFT", left / 60 + 1);
    snprintf(t, sizeof t, "%s - %s%s%s", nt_pl() ? "CZAT GŁOSOWY ZABLOKOWANY" : "VOICE CHAT BANNED", tl, g_vb.why[0] ? ": " : "", g_vb.why);
    ch_add(0, "", "#E04848", t);
    ui_sfx("sfx-menu-error");
}
static int vc_muted(uint32_t slot) {
    if (!g_vc.nmute && !g_vb.n) return 0;
    char nm[32]; if (!imm_roster_name(slot, nm, sizeof nm)) return 0;
    for (int i = 0; i < g_vc.nmute; i++) if (!_stricmp(g_vc.mute[i], nm)) return 1;
    for (int i = 0; i < g_vb.n; i++) if (!_stricmp(g_vb.nm[i], nm)) return 1;   // voice-banned by the server
    return 0;
}
// UI entry (mute button on a row): toggles the player's name in t2r-voice-mute.txt. Returns the new state (1 muted).
static int vc_mute_toggle_name(const char *nm) {
    if (!nm || !nm[0]) return 0;
    int found = -1;
    for (int i = 0; i < g_vc.nmute; i++) if (!_stricmp(g_vc.mute[i], nm)) found = i;
    if (found >= 0) { memmove(g_vc.mute[found], g_vc.mute[found + 1], (size_t)(g_vc.nmute - found - 1) * sizeof g_vc.mute[0]); g_vc.nmute--; }
    else if (g_vc.nmute < 16) snprintf(g_vc.mute[g_vc.nmute++], 24, "%.23s", nm);
    else { memmove(g_vc.mute[0], g_vc.mute[1], 15 * sizeof g_vc.mute[0]); snprintf(g_vc.mute[15], 24, "%.23s", nm); }
    FILE *f = exe_side_open("t2r-voice-mute.txt", "w");
    if (f) { for (int i = 0; i < g_vc.nmute; i++) fprintf(f, "%s\n", g_vc.mute[i]); fclose(f); vc_file_mtime("t2r-voice-mute.txt", &g_vc.mute_mt); }
    xlog("voice: %s %s", nm, found >= 0 ? "unmuted" : "muted");
    return found < 0;
}
static int vc_mute_toggle(uint32_t slot) { char nm[32]; return imm_roster_name(slot, nm, sizeof nm) ? vc_mute_toggle_name(nm) : 0; }
// icon state for a slot: 0 silent, 1..3 talking (level), 4 muted and talking, 5 muted silent; own slot = our own transmit
static int vc_icon(uint32_t slot) {
    if (!g_vc.on || slot >= T2R_MAX_PEERS) return 0;
    uint32_t me = *(uint32_t *)VMA(0x180138090);
    if (slot == me) { if (!g_vc.txing) return 0; LONG l = g_vc.level_me; return l > 300 ? 3 : l > 120 ? 2 : 1; }
    vc_talker *t = &g_vc.t[slot];
    int talk = t->last_rx && GetTickCount64() - t->last_rx < 300;
    if (vc_muted(slot)) return talk ? 4 : 5;
    if (!talk) return 0;
    return t->level > 0.30f ? 3 : t->level > 0.12f ? 2 : 1;
}

// ---------------------------------------------------------------- OPTIONS voice rows (t2r-ext.c settings fields 21-23)
// MICROPHONE lists the waveIn devices by their Windows names; the item labels are runtime sids answered by the text lookup hook
// (t2r-ext.c acc_txt_thunk -> vc_dyn_text): TO1_DYN_MIC_<n> (0 = DEFAULT, n = device n - 1) and TO1_DYN_PCT_<step> ("0%" .. "200%").
#define VC_MICS 8
static HMODULE vc_sys_winmm(void) {
    static HMODULE m;
    if (!m) { char dir[MAX_PATH]; if (!GetSystemDirectoryA(dir, MAX_PATH)) return NULL; strcat(dir, "\\winmm.dll"); m = LoadLibraryA(dir); }
    return m;
}
static struct { volatile LONG n; char name[VC_MICS][96]; uint64_t at; } g_mics;
static void vc_mic_scan(void) {
    uint64_t now = GetTickCount64();
    if (g_mics.at && now - g_mics.at < 3000) return;
    g_mics.at = now;
    HMODULE m = vc_sys_winmm(); if (!m) return;
    UINT (WINAPI *num)(void) = (UINT (WINAPI *)(void))GetProcAddress(m, "waveInGetNumDevs");
    MMRESULT (WINAPI *caps)(UINT_PTR, LPWAVEINCAPSW, UINT) = (MMRESULT (WINAPI *)(UINT_PTR, LPWAVEINCAPSW, UINT))GetProcAddress(m, "waveInGetDevCapsW");
    if (!num || !caps) return;
    UINT n = num(); if (n > VC_MICS) n = VC_MICS;
    for (UINT i = 0; i < n; i++) {
        WAVEINCAPSW c; char *o = g_mics.name[i];
        if (caps(i, &c, sizeof c) != MMSYSERR_NOERROR || !WideCharToMultiByte(CP_UTF8, 0, c.szPname, -1, o, sizeof g_mics.name[i], NULL, NULL)) snprintf(o, sizeof g_mics.name[i], "MICROPHONE %u", i + 1);
        for (char *q = o; *q; q++) if (*q >= 'a' && *q <= 'z') *q = (char)(*q - 32);      // (menu rows are upper case; non-ASCII left as it is)
    }
    if ((LONG)n != g_mics.n) xlog("voice: %u microphone(s)%s%s", n, n ? ", first " : "", n ? g_mics.name[0] : "");
    InterlockedExchange(&g_mics.n, (LONG)n);
}
static int vc_mic_count(void) { vc_mic_scan(); return (int)g_mics.n; }
static uint64_t g_dyn_pct[11], g_dyn_mic[VC_MICS + 1];
static void vc_dyn_init(void) {
    if (g_dyn_pct[0]) return;
    char b[32];
    for (int i = 0; i < 11; i++) { snprintf(b, sizeof b, "TO1_DYN_PCT_%d", i); g_dyn_pct[i] = fnv64_rt(b); }
    for (int i = 0; i <= VC_MICS; i++) { snprintf(b, sizeof b, "TO1_DYN_MIC_%d", i); g_dyn_mic[i] = fnv64_rt(b); }
}
static uint64_t vc_dyn_sid(int kind, int index) {
    vc_dyn_init();
    if (kind == 0) return g_dyn_pct[index >= 0 && index <= 10 ? index : 5];
    return g_dyn_mic[index >= 0 && index <= VC_MICS ? index : 0];
}
static const char *vc_dyn_text(uint64_t sid) {          // (every text lookup comes here first: 20 compares, no work otherwise)
    if (!g_dyn_pct[0]) return NULL;
    static char pct[11][8];
    for (int i = 0; i < 11; i++) if (g_dyn_pct[i] == sid) { if (!pct[i][0]) snprintf(pct[i], sizeof pct[i], "%d%%", i * 20); return pct[i]; }
    for (int i = 0; i <= VC_MICS; i++) if (g_dyn_mic[i] == sid) {
        static int nl; if (nl++ < 3) xlog("voice: MICROPHONE row label %d looked up", i);
        if (!i) return loc_tr("DEFAULT");
        return i <= g_mics.n ? g_mics.name[i - 1] : "-";
    }
    return NULL;
}

// ---------------------------------------------------------------- mic spam detector
// every 20 ms mic frame is pushed here (capture thread): sent or not, and
// its level in dB. Every 10 s the last 20 s are scored: duty = sent frames / all frames, dips = sent frames 12 dB or more under the loudest
// sent frame of the second around them (the gaps between syllables and words). Talk has pauses and dips; music or noise held on the mic is
// sent almost without a break and stays level. Logged as "voice: mic spam check". A hit = duty >= 0.90 and dips <= 0.10; two hits in a row
// (30 s of it) act: 60 s mic cut + S_VSPAM "self" = a server strike. Calibrated offline by replaying this exact check on real audio
// (tools/ext/vspam_replay.py): 20 min of live panel talk, also with noise up to ~1 dB SNR and as push to talk held all the time, never went
// under dips 0.13 (clean talk 0.17+); held music (lobby / tension / launcher tracks) mostly scored 0.00 - 0.10. Drum-heavy music scores like
// talk and is not caught (listener reports + voicebans.txt cover it). t2r-voice.txt spamact=0 = log only, spamduty= / spamdips= move the limits.
static void vs_push(int sent, float rms) {
    float d = rms > 1.0f ? 20.0f * log10f(rms) : 0.0f;
    g_vs.db[g_vs.i] = (uint8_t)(d < 0 ? 0 : d > 96 ? 96 : d); g_vs.sent[g_vs.i] = (uint8_t)(sent != 0);
    g_vs.i = (g_vs.i + 1) % VS_N; if (g_vs.n < VS_N) g_vs.n++;
    uint64_t now = GetTickCount64();
    if (now < g_vs.next) return;
    g_vs.next = now + 10000;
    if (g_vs.n < VS_N) return;
    int ns = 0, dips = 0;
    for (int k = 0; k < VS_N; k++) {
        int a = (g_vs.i + k) % VS_N;
        if (!g_vs.sent[a]) continue;
        ns++;
        int mx = 0;
        for (int o = -25; o <= 25; o++) { int b = (a + o + VS_N) % VS_N; if (g_vs.sent[b] && g_vs.db[b] > mx) mx = g_vs.db[b]; }
        if (g_vs.db[a] + 12 <= mx) dips++;
    }
    if (!ns) { g_vs.run = 0; return; }
    float duty = ns / (float)VS_N, dipf = dips / (float)ns;
    int hit = duty >= g_vs.duty_min && dipf <= g_vs.dips_max;
    g_vs.run = hit ? g_vs.run + 1 : 0;
    if (duty >= 0.25f || hit) xlog("voice: mic spam check (last 20 s): duty %.2f, dips %.3f -> %s%s", (double)duty, (double)dipf, hit ? g_vs.run >= 2 ? "SPAM" : "SPAM? (1st, needs 2 in a row)" : "talk",
                                   hit && g_vs.run >= 2 && !g_vs.act ? " (spamact off: only logged)" : "");
    if (hit && g_vs.run >= 2 && g_vs.act) { g_vs.run = 0; InterlockedExchange(&g_vs.hit, 1); }
}

// ---------------------------------------------------------------- capture thread
static float vc_rms(const int16_t *s, int n) { double a = 0; for (int i = 0; i < n; i++) a += (double)s[i] * s[i]; return (float)sqrt(a / n); }
// one 20 ms 16 kHz frame from the mic or the test source: gate, encode, queue
static void vc_fast_frame(const vc_txf *f);              // (send section: the capture thread's own send)
static void vc_frame_in(int16_t *pcm, int forced) {      // forced: 1 = send, -1 = do not send, 0 = push to talk / open mic gate
    static int was; static double hang_until;
    const float gn = g_vc.gain * (float)g_mic_vol * 0.2f;                     // t2r-voice.txt gain x MICROPHONE VOLUME
    if (gn != 1.0f) for (int i = 0; i < VC_F16; i++) { float v = pcm[i] * gn; pcm[i] = (int16_t)(v > 32767 ? 32767 : v < -32768 ? -32768 : v); }
    float rms = vc_rms(pcm, VC_F16);
    int want = forced > 0;
    if (!forced) {
        if (g_vc.mode_open && (!g_lob.on || g_vc.lob_open)) {
            double now = vc_qms();
            if (rms >= g_vc.vad) hang_until = now + VC_HANG_MS;
            want = g_vc.tx_want && now < hang_until;           // tx_want = allowed (in a match, not typing, not self-muted)
        } else want = g_vc.tx_want;
    }
    if (!forced) vs_push(want, rms);                       // (the mic spam check: real mic frames only, not the test source or the distance bursts)
    LONG w = g_vc.txw;
    static vc_txf fx;                                      // the capture thread's own copy (the queue slot may be full: the game thread stalls)
    int qfull = w - g_vc.txr >= VC_TXQ;                    // (then the winmm path drops the frame; the socket paths still send it)
    vc_txf *f = qfull ? &fx : &g_vc.txq[w % VC_TXQ];
    if (!want) {
        if (was) { f->seq = g_vc.seq; f->end = 1; vc_fast_frame(f); if (!qfull) { MemoryBarrier(); InterlockedExchange(&g_vc.txw, w + 1); } }
        was = 0; InterlockedExchange(&g_vc.txing, 0); InterlockedExchange(&g_vc.level_me, 0);
        return;
    }
    if (!was) { g_vc.e16.pred = 0; g_vc.e16.idx = 0; g_vc.e8.pred = 0; g_vc.e8.idx = 0; }
    // level (listen test at 5 m beside vox lines): a vox line is
    // mastered loud, a desk mic gives speech far below full scale. Automatic gain on what is sent, then a soft limiter. t2r-voice.txt agc=0 = off.
    // the gain follows the talker's
    // LONG-TERM speech level, not each syllable (the old per-frame gain lifted a whisper 8x within 0.5 s): a dB average over speech frames
    // (RMS over VC_AGC_FLOOR) that rises in ~5 s and falls in ~12 s, so it sits on normal talk; that level is brought to VC_AGC_TARGET RMS
    // (0.5x .. 8x). A whisper stays 20-30 dB under normal talk and a shout above it, and the falloff does the rest. The first 1.5 s of speech
    // after a start sets the level fast.
    if (g_vc_agc_on) {
        static float ag = 1.0f, ldb = -1000.0f; static int nsp;
        if (rms > VC_AGC_FLOOR) {
            float fdb = 20.0f * log10f(rms);
            if (ldb < -500.0f) ldb = fdb;
            else ldb += (fdb - ldb) * (nsp < 75 ? 0.08f : fdb > ldb ? 0.004f : 0.0017f);
            nsp++;
            float want_g = VC_AGC_TARGET / powf(10.0f, ldb / 20.0f); want_g = want_g < 0.5f ? 0.5f : want_g > 8.0f ? 8.0f : want_g;
            ag += (want_g - ag) * 0.05f;
            g_vc_agc_sum += rms; g_vc_agc_n++;
        }
        g_vc_agc_g = ag;
        for (int i = 0; i < VC_F16; i++) {
            float v = pcm[i] * ag, av = v < 0 ? -v : v;
            if (av > 24000.0f) { float o = 24000.0f + (av - 24000.0f) / (1.0f + (av - 24000.0f) / 8767.0f); v = v < 0 ? -o : o; }      // knee at 24000, tends to 32767
            pcm[i] = (int16_t)(v > 32767 ? 32767 : v < -32768 ? -32768 : v);
        }
    }
    was = 1; InterlockedExchange(&g_vc.txing, 1); InterlockedExchange(&g_vc.level_me, (LONG)(rms * 1000.0f / 6000.0f));
    int16_t d8[VC_F8];
    for (int i = 0; i < VC_F8; i++) d8[i] = (int16_t)((pcm[2 * i] + pcm[2 * i + 1]) / 2);
    f->seq = g_vc.seq++; f->end = 0;
    vc_enc(&g_vc.e16, pcm, VC_F16, f->a16);
    vc_enc(&g_vc.e8, d8, VC_F8, f->a8);
    vc_fast_frame(f);
    if (!qfull) { MemoryBarrier(); InterlockedExchange(&g_vc.txw, w + 1); }
}
static int vc_load_test(void) {
    if (g_vc.test_pcm) return 1;
    if (g_vc.test_tone || !g_vc.test[0]) {                 // 2 s of a voice-like buzz (glottal pulse train at 140 Hz through two formants)
        g_vc.test_n = VC_RATE_IN * 2; g_vc.test_pcm = calloc((size_t)g_vc.test_n, 2);
        if (!g_vc.test_pcm) return 0;
        float y1 = 0, y2 = 0, z1 = 0, z2 = 0;
        for (int i = 0; i < g_vc.test_n; i++) {
            float t = (float)i / VC_RATE_IN, f0 = 120.0f + 40.0f * sinf(6.2831853f * 1.5f * t);
            static float ph; ph += f0 / VC_RATE_IN; float x = 0; if (ph >= 1.0f) { ph -= 1.0f; x = 1.0f; }
            float a = 2 * 0.97f * cosf(6.2831853f * 700.0f / VC_RATE_IN), y = x + a * y1 - 0.9409f * y2; y2 = y1; y1 = y;
            float b = 2 * 0.96f * cosf(6.2831853f * 1200.0f / VC_RATE_IN), z = y + b * z1 - 0.9216f * z2; z2 = z1; z1 = z;
            float env = 0.5f + 0.5f * sinf(6.2831853f * 3.0f * t);
            float v = z * 900.0f * env; g_vc.test_pcm[i] = (int16_t)(v > 30000 ? 30000 : v < -30000 ? -30000 : v);
        }
        return 1;
    }
    FILE *f = fopen(g_vc.test, "rb");
    if (!f) { xlog("voice: test source %s not found", g_vc.test); return 0; }
    fseek(f, 0, SEEK_END); long n = ftell(f); fseek(f, 0, SEEK_SET);
    uint8_t *b = n > 44 && n < 20000000 ? malloc((size_t)n) : NULL;
    if (!b || fread(b, 1, (size_t)n, f) != (size_t)n) { fclose(f); free(b); return 0; }
    fclose(f);
    long off = 12; int ok = 0, ch = 1, rate = 0, bits = 0;
    while (off + 8 <= n) {                                  // RIFF chunks: fmt (16-bit PCM, mono or stereo, 16 kHz), data
        uint32_t id, sz; memcpy(&id, b + off, 4); memcpy(&sz, b + off + 4, 4);
        if (id == 0x20746d66 && sz >= 16) { ch = *(uint16_t *)(b + off + 10); rate = (int)*(uint32_t *)(b + off + 12); bits = *(uint16_t *)(b + off + 22); }
        if (id == 0x61746164 && bits == 16 && rate == VC_RATE_IN && ch >= 1) {
            long m = (long)(sz < (uint32_t)(n - off - 8) ? sz : (uint32_t)(n - off - 8)) / (2 * ch);
            g_vc.test_pcm = malloc((size_t)m * 2); g_vc.test_n = (int)m;
            if (g_vc.test_pcm) for (long i = 0; i < m; i++) g_vc.test_pcm[i] = ((int16_t *)(b + off + 8))[i * ch];
            ok = g_vc.test_pcm != NULL; break;
        }
        off += 8 + sz + (sz & 1);
    }
    free(b);
    xlog("voice: test source %s: %s (%d samples)", g_vc.test, ok ? "loaded" : "not 16-bit 16 kHz PCM", g_vc.test_n);
    return ok;
}
static DWORD WINAPI vc_thread(LPVOID p) {
    (void)p;
    int test = g_vc.test_tone || g_vc.test[0];
    if (test) {
        if (!vc_load_test()) { InterlockedExchange(&g_vc.run, 0); return 0; }
        double t0 = vc_qms(); uint64_t k = 0; int pos = 0;
        while (g_vc.run) {
            double due = t0 + (double)k * 20.0, now = vc_qms();
            if (now < due) { Sleep((DWORD)(due - now) > 1 ? (DWORD)(due - now) - 1 : 0); continue; }
            if (now - due > 200.0) { t0 = now; k = 0; }        // a long stall: no catch-up burst
            int16_t fr[VC_F16];
            int phase = (int)((k / 100) & 1);                  // 2 s talk / 2 s silence
            for (int i = 0; i < VC_F16; i++) { fr[i] = g_vc.test_pcm[pos]; if (++pos >= g_vc.test_n) pos = 0; }
            if (g_vc_testlive) vc_frame_in(fr, 0);             // as a mic held open: the normal gate, the spam check, bans and the cut apply
            else if (!phase) vc_frame_in(fr, g_vc.tx_want ? 1 : -1);
            else { memset(fr, 0, sizeof fr); vc_frame_in(fr, -1); }
            k++;
        }
        return 0;
    }
    WAVEFORMATEX wf = { WAVE_FORMAT_PCM, 1, VC_RATE_IN, VC_RATE_IN * 2, 2, 16, 0 };
    vc_mic_scan();
    const int pick = g_mic_dev;
    UINT dev = pick > 0 && pick <= g_mics.n ? (UINT)(pick - 1) : WAVE_MAPPER;
    MMRESULT r = g_vc.wi_open(&g_vc.wi, dev, &wf, (DWORD_PTR)g_vc.ev, 0, CALLBACK_EVENT);
    if (r && dev != WAVE_MAPPER) { xlog("voice: microphone %d (%s) did not open (waveInOpen %u) - the Windows default instead", pick, g_mics.name[pick - 1], (unsigned)r); dev = WAVE_MAPPER; r = g_vc.wi_open(&g_vc.wi, dev, &wf, (DWORD_PTR)g_vc.ev, 0, CALLBACK_EVENT); }
    if (!r) xlog("voice: microphone open: %s", dev == WAVE_MAPPER ? "the Windows default" : g_mics.name[dev]);
    if (r) { xlog("voice: no microphone (waveInOpen %u) - voice out off, voice in still plays", (unsigned)r); InterlockedExchange(&g_vc.run, 0); return 0; }
    for (int i = 0; i < VC_NCAP; i++) {
        memset(&g_vc.hdr[i], 0, sizeof g_vc.hdr[i]);
        g_vc.hdr[i].lpData = (LPSTR)g_vc.cbuf[i]; g_vc.hdr[i].dwBufferLength = VC_F16 * 2;
        g_vc.wi_prep(g_vc.wi, &g_vc.hdr[i], sizeof g_vc.hdr[i]); g_vc.wi_add(g_vc.wi, &g_vc.hdr[i], sizeof g_vc.hdr[i]);
    }
    g_vc.wi_start(g_vc.wi);
    xlog("voice: microphone open (16 kHz mono, %s)", g_vc.mode_open ? "open mic" : "push to talk");
    int next = 0;
    while (g_vc.run) {
        WaitForSingleObject(g_vc.ev, 100);
        for (int k = 0; k < VC_NCAP && (g_vc.hdr[next].dwFlags & WHDR_DONE); k++) {
            WAVEHDR *h = &g_vc.hdr[next];
            if (h->dwBytesRecorded >= VC_F16 * 2) {
                if (!g_vdl.say) vc_frame_in(g_vc.cbuf[next], 0);
                else if (g_vdl_burst > 0) { LONG k2 = InterlockedDecrement(&g_vdl_burst); int16_t nf[VC_F16]; vdl_noise(49 - (k2 < 0 ? 0 : k2 > 49 ? 49 : k2), nf); vc_frame_in(nf, 1); }
                else vc_frame_in(g_vc.cbuf[next], -1);              // distance logger talker: the mic stays shut between bursts
            }
            h->dwFlags &= ~WHDR_DONE; h->dwBytesRecorded = 0;
            if (g_vc.run) g_vc.wi_add(g_vc.wi, h, sizeof *h);
            next = (next + 1) % VC_NCAP;
        }
    }
    g_vc.wi_reset(g_vc.wi);
    for (int i = 0; i < VC_NCAP; i++) g_vc.wi_unprep(g_vc.wi, &g_vc.hdr[i], sizeof g_vc.hdr[i]);
    g_vc.wi_close(g_vc.wi); g_vc.wi = NULL;
    xlog("voice: microphone closed");
    return 0;
}
static void vc_cap_start(void) {
    if (g_vc.th) return;
    if (!g_vc.wi_open) {
        char dir[MAX_PATH]; if (!GetSystemDirectoryA(dir, MAX_PATH)) return; strcat(dir, "\\winmm.dll");
        HMODULE m = LoadLibraryA(dir); if (!m) return;
        g_vc.wi_open = (void *)GetProcAddress(m, "waveInOpen"); g_vc.wi_prep = (void *)GetProcAddress(m, "waveInPrepareHeader");
        g_vc.wi_unprep = (void *)GetProcAddress(m, "waveInUnprepareHeader"); g_vc.wi_add = (void *)GetProcAddress(m, "waveInAddBuffer");
        g_vc.wi_start = (void *)GetProcAddress(m, "waveInStart"); g_vc.wi_reset = (void *)GetProcAddress(m, "waveInReset");
        g_vc.wi_close = (void *)GetProcAddress(m, "waveInClose");
        if (!g_vc.wi_open || !g_vc.wi_prep || !g_vc.wi_unprep || !g_vc.wi_add || !g_vc.wi_start || !g_vc.wi_reset || !g_vc.wi_close) { g_vc.wi_open = NULL; xlog("voice: waveIn not found"); return; }
    }
    if (!g_vc.ev) g_vc.ev = CreateEventA(NULL, FALSE, FALSE, NULL);
    g_vc.txw = g_vc.txr = 0;
    InterlockedExchange(&g_vc.run, 1);
    g_vc.th = CreateThread(NULL, 0, vc_thread, NULL, 0, NULL);
    if (g_vc.th) SetThreadPriority(g_vc.th, THREAD_PRIORITY_ABOVE_NORMAL);
}
static void vc_cap_stop(void) {
    if (!g_vc.th) return;
    InterlockedExchange(&g_vc.run, 0); if (g_vc.ev) SetEvent(g_vc.ev);
    WaitForSingleObject(g_vc.th, 2000); CloseHandle(g_vc.th); g_vc.th = NULL;
    InterlockedExchange(&g_vc.txing, 0);
}

// ---------------------------------------------------------------- engine playback
typedef struct { const int16_t *ptr; uint32_t size, f0c, f10, f14; uint64_t loop; uint32_t last, fmt; float rate; uint32_t f2c; uint64_t f30; } vc_desc;
static void vc_lock(void) { if (g_vc.cs_ok) EnterCriticalSection(&g_vc.cs); }
static void vc_unlock(void) { if (g_vc.cs_ok) LeaveCriticalSection(&g_vc.cs); }
static int vc_cb(uint64_t h, uint64_t user, vc_desc *d, uint32_t id0, uint32_t id1, uint8_t buf, int mode) {
    (void)user; (void)id0; (void)id1;
    int r = 0;
    vc_lock();
    g_vc.cb_n++;
    vc_talker *t = NULL;
    for (int s = 0; s < T2R_MAX_PEERS; s++) if (g_vc.t[s].handle == h) { t = &g_vc.t[s]; break; }
    if (!t && mode != 3 && mode != 2) {
        LONG p = g_vc.pend;
        if (p >= 0 && p < T2R_MAX_PEERS) { t = &g_vc.t[p]; t->handle = h; t->playing = 1; InterlockedExchange(&g_vc.pend, -1); }
    }
    if (!t) { if (mode == 1) { g_vc.cb_stray++; r = 2; } vc_unlock(); return r; }
    t->last_cb = GetTickCount64();
    if (mode == 1 && d) {
        if (buf > 2) r = 2;
        else {
            uint32_t have = vc_buffered(t), n;
            int live = t->last_rx && GetTickCount64() - t->last_rx < VC_HANG_MS;
            // (dedicated test: crackling, lag): a talker that ran dry mid-spurt no longer plays each scrap that
            // trickles in between 20 ms of zeros (a crackle). It stays silent until its margin is buffered again, and every gap fades out.
            // (the margin grows with every underrun, so a jittery link stops gapping after the first one or two)
            if (t->rebuf && live && have < vc_margin(t)) n = 0;
            else { t->rebuf = 0; n = have < VC_OUT ? have : VC_OUT; }
            if (!have && !live) r = 2;                         // the spurt is over and played out: end the voice
            else {
                int16_t *o = t->out[buf];
                const float og = (float)g_voice_vol * 0.2f;                         // VOICE CHAT VOLUME (on top of the Dialogue + General sliders)
                if (og == 1.0f) for (uint32_t i = 0; i < n; i++) o[i] = t->ring[(t->r + i) % VC_RING];
                else for (uint32_t i = 0; i < n; i++) { float v = t->ring[(t->r + i) % VC_RING] * og; o[i] = (int16_t)(v > 32767 ? 32767 : v < -32768 ? -32768 : v); }
                if (n < VC_OUT) {
                    const int16_t from = n ? o[n - 1] : t->lastout;
                    for (uint32_t i = n; i < VC_OUT; i++) { int k = (int)(i - n); o[i] = k < 96 ? (int16_t)(from * (96 - k - 1) / 96) : 0; }
                    if (live && !t->rebuf) { vc_underrun(t); t->rebuf = 1; }
                }
                t->lastout = o[VC_OUT - 1];
                t->r += n;
                memset(d, 0, sizeof *d);
                d->ptr = o; d->size = VC_OUT * 2; d->rate = 48000.0f;
            }
        }
    } else if (mode == 3) { t->handle = 0; t->playing = 0; }
    vc_unlock();
    return r;
}
// every loaded copy of a pool sound (the spike's vsp_patch_all): grain type 1 -> 0x38, record group -> 2. Returns copies patched or already ours.
static int vc_patch(const char *name) {
    uint8_t *exe = (uint8_t *)GetModuleHandleW(NULL);
    typedef uint32_t (*fn_look)(uint8_t *, const char *, uint64_t);
    typedef uint8_t *(*fn_sfx)(uint8_t *, uint32_t);
    typedef uint64_t (*fn_hash)(const char *, uint64_t);
    uint64_t hs = ((fn_hash)(exe + 0x2674fd0))(name, 0xcbf29ce484222325ULL);
    int found = 0;
    for (int li = 0; li < 2; li++) {
        uint8_t *bank = *(uint8_t **)(exe + (li ? 0x9626dc8 : 0x9626de0));
        for (int guard = 0; bank && guard < 2000; guard++) {
            if (IsBadReadPtr(bank, 0x1f0)) break;
            uint8_t *next = *(uint8_t **)(bank + 0x1e8);
            if (*(uint32_t *)bank == 0x6b6c4253 && *(uint16_t *)(bank + 0x1d8)) {
                uint32_t i = ((fn_look)(exe + 0x2645cb0))(bank, name, hs);
                if (i < 0x80000000u) {
                    uint8_t *sfx = ((fn_sfx)(exe + 0x2654870))(bank, i);
                    if (sfx && !IsBadReadPtr(sfx, 0x28) && *(int16_t *)(sfx + 0x12) == 1) {
                        uint32_t fl = *(uint32_t *)(sfx + 4);
                        uint64_t tb = *(uint64_t *)(bank + (fl & 0x40 ? 0x168 : (fl >> 9) & 1 ? 0x178 : 0x148));
                        uint8_t *g = bank + tb + *(uint64_t *)(sfx + 0x20);
                        if (!IsBadWritePtr(g, 16) && !IsBadWritePtr(sfx + 0xf, 1)) {
                            uint8_t ty = g[3] & 0x7f;
                            if (ty == 1) { g[3] = (uint8_t)((g[3] & 0x80) | 0x38); xlog("voice: %s patched in bank %p (flags %x, group %u -> 2)", name, (void *)bank, fl, sfx[0xf]); }
                            if ((g[3] & 0x7f) == 0x38) {
                                sfx[0xf] = 2; found++;
                                // (record dump) the tutorial records differ from world foley (sfx-switchblade-hit-face-skin) only in flags +4 (0x128 vs 0x100)
                                // and byte +0x11 (1 vs 0) besides the group: the suspects for the voice's steep near falloff. recflags= / rec11= set them live.
                                if (g_vc_recfl >= 0 && *(uint32_t *)(sfx + 4) != (uint32_t)g_vc_recfl && !IsBadWritePtr(sfx + 4, 4)) { xlog("voice: %s record flags %x -> %x", name, *(uint32_t *)(sfx + 4), (uint32_t)g_vc_recfl); *(uint32_t *)(sfx + 4) = (uint32_t)g_vc_recfl; }
                                if (g_vc_rec11 >= 0 && sfx[0x11] != (uint8_t)g_vc_rec11 && !IsBadWritePtr(sfx + 0x11, 1)) { xlog("voice: %s record +0x11 %u -> %u", name, sfx[0x11], (unsigned)g_vc_rec11); sfx[0x11] = (uint8_t)g_vc_rec11; }
                                // (pan test run 2, A) the tone's +0x0c is a fixed pan in degrees: 341 on the tutorial sounds (19 deg left, the
                                // ~3.5 dB lean measured once the voice was 3D), 0 on world foley. The voice is placed by its position only.
                                uint8_t *td = bank + *(uint64_t *)(bank + 0x170) + *(uint64_t *)(g + 8);
                                if (!IsBadWritePtr(td + 0x0c, 4) && *(uint32_t *)(td + 0x0c)) { xlog("voice: %s tone pan %u deg -> 0", name, *(uint32_t *)(td + 0x0c)); *(uint32_t *)(td + 0x0c) = 0; }
                            }
                        }
                    }
                }
            }
            bank = next;
        }
    }
    return found;
}
// (distance log the voice lost 26 dB from 0.4 to 3.8 m with the vox line's own sfx-info and flags; the line lost 2 dB) record dump:
// the bank's sfx record (0x60), its first grain (0x20) and the grain's tone / data header (0x40) of a sound, logged once per bank copy.
// t2r-voice.txt recdump=1. Compared: our tutorial sound, a world foley sound and the names in recdump2= (comma list).
static void vc_hex(char *o, const uint8_t *p, int n) { o[0] = 0; for (int i = 0; i < n; i++) snprintf(o + i * 3, 4, "%02x ", p[i]); }
static void vc_recdump_one(const char *name) {
    uint8_t *exe = (uint8_t *)GetModuleHandleW(NULL);
    typedef uint32_t (*fn_look)(uint8_t *, const char *, uint64_t);
    typedef uint8_t *(*fn_sfx)(uint8_t *, uint32_t);
    typedef uint64_t (*fn_hash)(const char *, uint64_t);
    uint64_t hs = ((fn_hash)(exe + 0x2674fd0))(name, 0xcbf29ce484222325ULL);
    int hits = 0;
    for (int li = 0; li < 2; li++) {
        uint8_t *bank = *(uint8_t **)(exe + (li ? 0x9626dc8 : 0x9626de0));
        for (int guard = 0; bank && guard < 2000 && hits < 2; guard++) {
            if (IsBadReadPtr(bank, 0x1f0)) break;
            uint8_t *next = *(uint8_t **)(bank + 0x1e8);
            if (*(uint32_t *)bank == 0x6b6c4253 && *(uint16_t *)(bank + 0x1d8)) {
                uint32_t i = ((fn_look)(exe + 0x2645cb0))(bank, name, hs);
                if (i < 0x80000000u) {
                    uint8_t *sfx = ((fn_sfx)(exe + 0x2654870))(bank, i);
                    if (sfx && !IsBadReadPtr(sfx, 0x60)) {
                        char h1[0x60 * 3 + 1], h2[0x20 * 3 + 1] = "-", h3[0x40 * 3 + 1] = "-";
                        vc_hex(h1, sfx, 0x60);
                        uint32_t fl = *(uint32_t *)(sfx + 4);
                        uint64_t tb = *(uint64_t *)(bank + (fl & 0x40 ? 0x168 : (fl >> 9) & 1 ? 0x178 : 0x148));
                        uint8_t *g = bank + tb + *(uint64_t *)(sfx + 0x20);
                        if (!IsBadReadPtr(g, 0x20)) {
                            vc_hex(h2, g, 0x20);
                            uint8_t *td = bank + *(uint64_t *)(bank + 0x170) + *(uint64_t *)(g + 8);
                            if (!IsBadReadPtr(td, 0x40)) vc_hex(h3, td, 0x40);
                        }
                        xlog("voice recdump: %s bank %p idx %u grains %d | sfx: %s| grain0: %s| data: %s", name, (void *)bank, i, *(int16_t *)(sfx + 0x12), h1, h2, h3);
                        hits++;
                    }
                }
            }
            bank = next;
        }
    }
    if (!hits) xlog("voice recdump: %s not in a loaded bank", name);
}
static void vc_recdump(void) {
    static const char *const W[] = {"sfx-tutorial-new-recipe", "sfx-switchblade-hit-face-skin", "sfx-tutorial-new-weapon"};
    for (unsigned i = 0; i < sizeof W / sizeof *W; i++) vc_recdump_one(W[i]);
    char l[512]; snprintf(l, sizeof l, "%s", g_vc_recdump2);
    for (char *t = strtok(l, ","); t; t = strtok(NULL, ",")) { while (*t == ' ') t++; if (*t) vc_recdump_one(t); }
}
static void vc_patch_pool(void) {
    int n = 0;
    for (size_t k = 0; k < sizeof VC_POOL / sizeof *VC_POOL && n < T2R_MAX_PEERS; k++)
        if (vc_patch(VC_POOL[k])) { g_vc.pool_sid[n] = fnv64_rt(VC_POOL[k]); g_vc.pool_name[n] = VC_POOL[k]; n++; }
    if (n != g_vc.npool) xlog("voice: %d talker sounds ready (%s ... %s)", n, n ? g_vc.pool_name[0] : "-", n ? g_vc.pool_name[n - 1] : "-");
    g_vc.npool = n;
    { static int done; if (g_vc_recdump && n && !done) { done = 1; vc_recdump(); } }
}
// spawn wrapper (exe+0x1ddbc10, decode re/voip-spike-1123.md "Spawn cull"): a pool sound gets the private sfx-info of its talker kind
typedef char (*vc_fn_spawnok)(uint8_t *);
static vc_fn_spawnok g_vc_spawn_tramp;
static void vpt_spawn_log(uint8_t *si, uint64_t sid) {
    if (!g_vpt.on || IsBadReadPtr(si, 0x300)) return;
    int pool = 0; for (int i = 0; i < g_vc.npool; i++) if (g_vc.pool_sid[i] == sid) pool = 1;
    uint8_t *p188 = *(uint8_t **)(si + 0x188), *inf = *(uint8_t **)(si + 0x190);
    uint64_t f188 = p188 && !IsBadReadPtr(p188, 8) ? *(uint64_t *)p188 : 0;
    if (pool && p188 && !IsBadWritePtr(p188, 8)) {                       // the voice's descriptor flags for this phase (vc_spawnok clears bit 0 otherwise)
        if (!g_vpt.flags_orig) g_vpt.flags_orig = f188;
        uint64_t w = g_vpt.want ? g_vpt.want : f188;
        if (w != f188) { *(uint64_t *)p188 = w; xlog("voice pantest: voice descriptor flags %llx -> %llx", (unsigned long long)f188, (unsigned long long)w); }
    }
    if (!pool && sid != g_vpt.knife && GetTickCount64() < g_vpt.vox_until && g_vpt.wlogs < 60) {
        g_vpt.wlogs++;
        xlog("voice pantest: vox window spawn sid %llx: [+0x188] %llx, +0x290 %llx, +0x2c0 %x, +0x2f0 %x, +0x2a0 %.2f %.2f %.2f, info %p +0x40 %.1f +0x44 %.1f +0x4c %.1f",
             (unsigned long long)sid, (unsigned long long)f188, (unsigned long long)*(uint64_t *)(si + 0x290), *(uint32_t *)(si + 0x2c0), *(uint32_t *)(si + 0x2f0),
             (double)*(float *)(si + 0x2a0), (double)*(float *)(si + 0x2a4), (double)*(float *)(si + 0x2a8), (void *)inf,
             inf && !IsBadReadPtr(inf, 0x50) ? (double)*(float *)(inf + 0x40) : -1.0, inf && !IsBadReadPtr(inf, 0x50) ? (double)*(float *)(inf + 0x44) : -1.0,
             inf && !IsBadReadPtr(inf, 0x50) ? (double)*(float *)(inf + 0x4c) : -1.0);
        return;
    }
    if ((!pool && sid != g_vpt.knife) || g_vpt.logs >= 16) return;
    g_vpt.logs++;
    char hx[0x80 * 3 + 1] = {0};
    if (inf && !IsBadReadPtr(inf, 0x80)) for (int i = 0; i < 0x80; i++) snprintf(hx + i * 3, 4, "%02x ", inf[i]);
    xlog("voice pantest: spawn %s sid %llx: [+0x188] %llx, +0x290 %llx, +0x2c0 %x, +0x2f0 %x, +0x2a0 %.2f %.2f %.2f, info %p: %s", pool ? "VOICE" : "KNIFE",
         (unsigned long long)sid, (unsigned long long)f188, (unsigned long long)*(uint64_t *)(si + 0x290), *(uint32_t *)(si + 0x2c0), *(uint32_t *)(si + 0x2f0),
         (double)*(float *)(si + 0x2a0), (double)*(float *)(si + 0x2a4), (double)*(float *)(si + 0x2a8), (void *)inf, hx);
}
static char vc_spawnok(uint8_t *si) {
    uint64_t sid = si && !IsBadReadPtr(si + 0x178, 8) ? *(uint64_t *)(si + 0x178) : 0;
    if (sid && g_vpt.on) vpt_spawn_log(si, sid);
    if (sid && g_vdl.on && g_vdl.logs < 400 && GetTickCount64() < g_vdl.win_until && !IsBadReadPtr(si + 0x188, 16)) {      // distance logger: what each spawn carries
        uint64_t *vp = *(uint64_t **)(si + 0x188); uint8_t *vi = *(uint8_t **)(si + 0x190);
        char hx[0x60 * 3 + 1] = {0};
        if (vi && !IsBadReadPtr(vi, 0x60)) for (int i = 0; i < 0x60; i++) snprintf(hx + i * 3, 4, "%02x ", vi[i]);
        g_vdl.logs++;
        xlog("voice distlog: press %d spawn sid %llx flags %llx info +0x00 %.3f +0x40 %.1f +0x44 %.1f +0x4c %.1f +0x50 %.1f +0x54 %.2f: %s", g_vdl.n, (unsigned long long)sid,
             vp && !IsBadReadPtr(vp, 8) ? (unsigned long long)*vp : 0ULL, vi && *hx ? (double)*(float *)vi : -1.0, vi && *hx ? (double)*(float *)(vi + 0x40) : -1.0,
             vi && *hx ? (double)*(float *)(vi + 0x44) : -1.0, vi && *hx ? (double)*(float *)(vi + 0x4c) : -1.0, vi && *hx ? (double)*(float *)(vi + 0x50) : -1.0,
             vi && *hx ? (double)*(float *)(vi + 0x54) : -1.0, hx);
    }
    int k = -1;
    if (sid) for (int i = 0; i < g_vc.npool; i++) if (g_vc.pool_sid[i] == sid) { k = i; break; }     // (k: a pool sound; the talker is g_vc.spawn_slot, set around the start call)
    if (k < 0 && !g_vc.vox_ok && sid && !IsBadReadPtr(si + 0x188, 16)) {
        // a real character vox line (pan test run 2: descriptor flags 0x1000200, sfx-info +0x40 40, +0x44 2 m, +0x4c 100 m): its whole
        // sfx-info becomes the voice's template (voice = a vox line in the world: distance, reverb, occlusion muffle)
        uint64_t *vp = *(uint64_t **)(si + 0x188); uint8_t *vi = *(uint8_t **)(si + 0x190);
        if (vp && !IsBadReadPtr(vp, 8) && *vp == 0x1000200ULL && vi && !IsBadReadPtr(vi, 0x100)) {
            memcpy(g_vc.vox_info, vi, 0x100); MemoryBarrier(); InterlockedExchange(&g_vc.vox_ok, 1); InterlockedIncrement(&g_vc.info_gen);
            char hx[0x60 * 3 + 1] = {0};
            for (int i = 0; i < 0x60; i++) snprintf(hx + i * 3, 4, "%02x ", vi[i]);
            xlog("voice: vox line sid %llx sfx-info copied for the voice (+0x00 %.3f +0x40 %.1f +0x44 %.1f +0x4c %.1f +0x50 %.1f +0x54 %.2f): %s", (unsigned long long)sid,
                 (double)*(float *)vi, (double)*(float *)(vi + 0x40), (double)*(float *)(vi + 0x44), (double)*(float *)(vi + 0x4c), (double)*(float *)(vi + 0x50), (double)*(float *)(vi + 0x54), hx);
        }
    }
    if (k < 0 && (g_vox_full > 0 || g_vox_exp > 0 || g_vox_range > 0) && sid && !IsBadReadPtr(si + 0x188, 16)) {
        // a vox line spawn
        // (flags 0x1000200) gets a private copy of its sfx-info with t2r-voice.txt voxfull= / voxexp= / voxrange=; the shared data stays as it is.
        uint64_t *vp = *(uint64_t **)(si + 0x188); uint8_t *vi = *(uint8_t **)(si + 0x190);
        if (vp && !IsBadReadPtr(vp, 8) && *vp == 0x1000200ULL && vi && vi != g_vox_mine && !IsBadReadPtr(vi, 0x100)) {
            if (vi != g_vox_mine_src || g_vox_mine_gen != g_vc.info_gen) {
                g_vox_mine_gen = g_vc.info_gen;
                memcpy(g_vox_mine, vi, 0x100);
                if (g_vox_full > 0) *(float *)(g_vox_mine + 0x44) = g_vox_full;
                if (g_vox_exp > 0) *(float *)(g_vox_mine + 0x54) = g_vox_exp;
                if (g_vox_range > 0) *(float *)(g_vox_mine + 0x4c) = g_vox_range;
                MemoryBarrier(); g_vox_mine_src = vi;
                xlog("voice: vox line falloff override: full %.1f m, exponent %.2f, range %.0f m (the line's own %.1f / %.2f / %.0f)", (double)*(float *)(g_vox_mine + 0x44),
                     (double)*(float *)(g_vox_mine + 0x54), (double)*(float *)(g_vox_mine + 0x4c), (double)*(float *)(vi + 0x44), (double)*(float *)(vi + 0x54), (double)*(float *)(vi + 0x4c));
            }
            *(uint8_t **)(si + 0x190) = g_vox_mine;
        }
    }
    if (k >= 0 && !IsBadReadPtr(si + 0x188, 16)) {
        // the spawn descriptor's flags ([si+0x188], refilled every spawn) have bit 0 set on the tutorial sounds (0x100000001; world foley
        // 0x280000, a vox line 0x1000200): bit 0 = 2D. Cleared, the voice pans with its position like the knife (+-10 dB at 4 m).
        // (listen test) the vox line's flag bits 0x1000200 are added too: the voice spawns like one.
        uint64_t *fp = *(uint64_t **)(si + 0x188);
        // (distance log same sfx-info as the vox line, yet -28 dB at 8 m where the line lost 2.5 dB; the one flag left that differs is the
        // tutorial sound's bit 32) t2r-voice.txt vflags=<hex> sets the descriptor flags exactly, e.g. 0x1000200 = a vox line's.
        uint64_t want_f = 0; if (fp && !IsBadReadPtr(fp, 8)) want_f = g_vc_vflags ? g_vc_vflags : ((*fp & ~1ULL) | 0x1000200ULL);
        if (fp && !IsBadWritePtr(fp, 8) && *fp != want_f) {
            static int nl; static uint64_t lastw; uint64_t nf = want_f;
            if (lastw != nf) { lastw = nf; nl = 0; }
            if (nl++ < 2) xlog("voice: spawn descriptor flags %llx -> %llx (3D, vox line bits)", (unsigned long long)*fp, (unsigned long long)nf);
            *fp = nf;
        }
        uint8_t *inf = *(uint8_t **)(si + 0x190);
        if (inf && inf != g_vc.info_team && inf != g_vc.info_enemy && !IsBadReadPtr(inf, 0x100)) {
            static LONG gen = -1;
            if (inf != g_vc.info_src || gen != g_vc.info_gen) {
                // (listen test) the tutorial sound's sfx-info has
                // +0x00 0.251 (-12 dB; the knife 0.501 = -6 dB) and the old team copy had full level to 2000 m. Now: a vox line's sfx-info
                // when one has played (else the tutorial one with the vox line's measured +0x40 / +0x44 / +0x4c), level +0x00 = 1.0 (0 dB).
                gen = g_vc.info_gen;
                const uint8_t *src = g_vc.vox_ok ? g_vc.vox_info : inf;
                memcpy(g_vc.info_team, src, 0x100); memcpy(g_vc.info_enemy, src, 0x100);
                if (!g_vc.vox_ok) *(float *)(g_vc.info_team + 0x40) = 40.0f;
                // (listen test) the vox line's own falloff (+0x44 2 m,
                // +0x54 3.0 = a cliff past 2 m) suits a loud mastered line, not a mic: teammates g_vc_tfull / g_vc_texp / g_vc_trange (10 m, 0.6, 100 m).
                *(float *)(g_vc.info_team + 0x44) = g_vc_tfull; *(float *)(g_vc.info_team + 0x4c) = g_vc_trange; *(float *)(g_vc.info_team + 0x54) = g_vc_texp;
                *(float *)(g_vc.info_team + 0x00) = 1.0f; *(float *)(g_vc.info_enemy + 0x00) = 1.0f;
                *(float *)(g_vc.info_enemy + 0x44) = g_vc_tfull; *(float *)(g_vc.info_enemy + 0x4c) = g_vc_trange; *(float *)(g_vc.info_enemy + 0x54) = g_vc_texp;   // was 10 m + the vox line's exponent 3 (a cliff at ~13 m)
                MemoryBarrier(); g_vc.info_src = inf;
                { static LONG lg = -2; if (lg != gen) { lg = gen; xlog("voice: sfx-info for the voice from %s: level 1.0, team full %.1f m, exponent %.2f, range %.0f m, enemies the same, heard to %.0f m", g_vc.vox_ok ? "a vox line" : "the tutorial sound (no vox line yet)",
                     (double)*(float *)(g_vc.info_team + 0x44), (double)*(float *)(g_vc.info_team + 0x54), (double)*(float *)(g_vc.info_team + 0x4c), (double)VC_ENEMY_RANGE); } }
            }
            int sl = g_vc.spawn_slot;
            if (sl < 0) g_vc.spawn_late++; else g_vc.spawn_seen++;
            *(uint8_t **)(si + 0x190) = sl < 0 || is_teammate((uint32_t)sl) || !g_vc.prox ? g_vc.info_team : g_vc.info_enemy;
        }
    }
    return g_vc_spawn_tramp(si);
}
static int vc_spawn_hook(void) {
    static int done;
    if (done) return done > 0;
    uint8_t *exe = (uint8_t *)GetModuleHandleW(NULL), *f = exe + 0x1ddbc10;
    static const uint8_t pro[12] = {0x40, 0x56, 0x57, 0x41, 0x57, 0x48, 0x81, 0xec, 0xf0, 0x00, 0x00, 0x00};
    if (memcmp(f, pro, sizeof pro)) { done = -1; xlog("voice: spawn check exe+0x1ddbc10 differs (%02x %02x %02x) - voice beyond the sound's own range is culled", f[0], f[1], f[2]); return 0; }
    uint8_t *t = alloc_near(f, 0x100);
    DWORD old;
    if (!t || !VirtualProtect(t, 0x100, PAGE_EXECUTE_READWRITE, &old)) { done = -1; return 0; }
    memcpy(t, pro, sizeof pro);
    int64_t d = (f + 12) - (t + 12 + 5), d2 = (t + 0x40) - (f + 5);
    if (d != (int32_t)d || d2 != (int32_t)d2) { done = -1; return 0; }
    t[12] = 0xE9; *(int32_t *)(t + 13) = (int32_t)d;
    uint8_t *j = t + 0x40;
    j[0] = 0x48; j[1] = 0xB8; *(uint64_t *)(j + 2) = (uint64_t)vc_spawnok; j[10] = 0xFF; j[11] = 0xE0;
    FlushInstructionCache(GetCurrentProcess(), t, 0x100);
    g_vc_spawn_tramp = (vc_fn_spawnok)t;
    VirtualProtect(f, 5, PAGE_EXECUTE_READWRITE, &old);
    f[0] = 0xE9; *(int32_t *)(f + 1) = (int32_t)d2;
    VirtualProtect(f, 5, old, &old);
    FlushInstructionCache(GetCurrentProcess(), f, 5);
    done = 1;
    xlog("voice: spawn check wrapped (teammates as a vox line, enemies the same falloff, heard to %.0f m)", (double)VC_ENEMY_RANGE);
    return 1;
}
static int vc_engine_ready(void) {
    uint8_t *exe = (uint8_t *)GetModuleHandleW(NULL);
    void **slot = (void **)(exe + 0x9625ba0);
    if (!g_vc.cb_ok) {
        if (!*slot) { *slot = (void *)vc_cb; g_vc.cb_ok = 1; xlog("voice: engine waveform callback installed"); }
        else if (*slot == (void *)vc_cb) g_vc.cb_ok = 1;
        else { static int w; if (!w++) xlog("voice: exe+0x9625ba0 holds %p (not ours) - no voice playback", *slot); return 0; }
    }
    if (!g_vc.hook_ok) g_vc.hook_ok = vc_spawn_hook() ? 1 : -1;
    uint64_t now = GetTickCount64();
    if (now >= g_vc.next_patch) { g_vc.next_patch = now + (g_vc.npool ? 5000 : 1000); vc_patch_pool(); }
    return g_vc.npool > 0;
}
static int vc_head(uint64_t body, float *xyz) {
    typedef char (*fn_lpos)(void *, float *);
    uint64_t ja[2] = {body, fnv64("headb")}; float t[4];
    uint64_t loc = dc_call(0x6b8812bd30c5cd5dULL /* get-joint-locator */, 2, ja);
    if (!loc || loc == ~0ULL || IsBadReadPtr((void *)loc, 16) || !((fn_lpos)VMA(0x1800171E0))((void *)loc, t)) return 0;
    for (int i = 0; i < 3; i++) { if (!__builtin_isfinite(t[i])) return 0; xyz[i] = t[i]; }
    return 1;
}
static float vc_dist(uint64_t a, uint64_t b) {
    float p[3], q[3];
    if (!vc_head(a, p) || !vc_head(b, q)) return -1.0f;
    return sqrtf((p[0] - q[0]) * (p[0] - q[0]) + (p[1] - q[1]) * (p[1] - q[1]) + (p[2] - q[2]) * (p[2] - q[2]));
}
// start the engine voice of one talker (game thread, at most one start in flight: the first unknown callback handle is it)
static void vc_start(int s) {
    vc_talker *t = &g_vc.t[s];
    if (!g_vc.npool) return;
    uint64_t sid = g_vc.pool_sid[s % g_vc.npool]; const char *snd = g_vc.pool_name[s % g_vc.npool];
    uint64_t ent = finpos_handle(s);
    int team = is_teammate((uint32_t)s);
    if (!team) {
        if (!g_vc.prox || !ent) return;
        float d = vc_dist(SID_PLAYER, ent);
        if (d < 0 || d > VC_ENEMY_RANGE) { t->r = t->w; return; }            // out of earshot: drop what came
    }
    // always in the world: on the talker's head, else (no body: dead /
    // not streamed, or the joint spawn refused) at the last place their head was seen; never on our own body. Nowhere known = dropped.
    static float lastp[T2R_MAX_PEERS][4]; static int haspos[T2R_MAX_PEERS];
    if (ent && vc_head(ent, lastp[s])) haspos[s] = 1;
    InterlockedExchange(&g_vc.pend, s); g_vc.pend_ms = GetTickCount64();
    g_vc.spawn_slot = s;
    uint64_t r = 0; const char *where = "their head";
    if (ent) {
        uint64_t a[5] = {sid, ent, fnv64("headb"), 0, 0};
        r = dc_call(fnv64("play-sound-at-joint"), 5, a);
        if (!r || r == ~0ULL) { uint64_t b[5] = {sid, ent, fnv64("spined"), 0, 0}; r = dc_call(fnv64("play-sound-at-joint"), 5, b); where = "their chest"; }
    }
    if ((!r || r == ~0ULL) && haspos[s]) {
        uint64_t c[4] = {sid, (uint64_t)(uintptr_t)lastp[s], 0, 0};
        r = dc_call(0xd23641eaf7e6b787ULL /* play-sound-at-position */, 4, c); where = "their last position";
    }
    g_vc.spawn_slot = -1;
    t->starts++; t->start_ms = g_vc.pend_ms;
    if (!r || r == ~0ULL) {
        InterlockedExchange(&g_vc.pend, -1); t->pend_fail++; t->retry_ms = g_vc.pend_ms + 1000;
        if (!ent && !haspos[s]) { vc_lock(); t->r = t->w; vc_unlock(); where = "nowhere known (dropped)"; }
    }
    if (t->starts <= 3 || !r || r == ~0ULL) xlog("voice: slot %d voice start (%s, %s on %s) -> %llx", s, team ? "teammate" : "enemy", snd, where, (unsigned long long)r);
}

// ---------------------------------------------------------------- death cut
// a dead player is silent in the match.
// Downed is alive (the victim can still plead during an execution); the moment the character dies (killed, executed, bled out, the UC4 dying
// clip) the own mic stops sending and every listener drops that talker's voice, also what is still buffered or arrives late. Respawn = voice back.
// A dead listener still hears the living. The lobby voice is not touched. Filled on the game thread (vc_dead_tick, it calls engine functions);
// the receive threads only read the flags.
static volatile uint8_t g_vcd_dead[T2R_MAX_PEERS];
static volatile int g_vcd_me;
static uint32_t g_vcd_drop;                      // packets dropped from dead talkers (30 s stat)
static int vc_slot_dead(uint32_t s, uint32_t me) {
    if (s >= T2R_MAX_PEERS) return 0;
    if (s == me) return fig_slot_dead(s, me);    // character-is-dead?, or hp 0 after our death (the execution victim's flag stays false) and not downed
    typedef uint8_t *(*fn_peer)(uint32_t);
    uint8_t *p = ((fn_peer)t2r_peer)(s);
    if (!p) return 0;                            // no net record: unknown, never cut
    if (trade_phantom(s, p)) return 0;           // died only here (phantom corpse), alive on their own screen
    return g_peer_downed[s] == 2 || trade_peer_dead(s, p);     // their net dead flag, a fresh death message, or the puppet dead here
}
static void vc_dead_tick(void) {
    uint32_t me = *(uint32_t *)VMA(0x180138090);
    for (uint32_t s = 0; s < T2R_MAX_PEERS; s++) {
        int d = vc_slot_dead(s, me);
        if (s == me) {
            if (d != g_vcd_me) { g_vcd_me = d; xlog("voice: we %s - own mic %s", d ? "died" : "are alive again", d ? "cut" : "back"); }
            continue;
        }
        if (d == g_vcd_dead[s]) continue;
        g_vcd_dead[s] = (uint8_t)d;
        if (d) { vc_talker *t = &g_vc.t[s]; vc_lock(); t->r = t->w; t->level = 0; t->last_rx = 0; vc_unlock(); }    // buffer dropped, spurt over: the engine voice ends on its next callback
        xlog("voice: slot %u %s - their voice %s", s, d ? "died" : "is alive again", d ? "cut" : "back");
    }
}
static void vc_dead_reset(void) { memset((void *)g_vcd_dead, 0, sizeof g_vcd_dead); g_vcd_me = 0; }

// ---------------------------------------------------------------- receive
// 16 kHz -> 48 kHz into the ring. The old linear 3x interpolation left the 8-16 kHz mirror images of the
// speech in, a harsh fizz on top of every voice. Now a 48-tap windowed-sinc low pass (Blackman, cut 7.4 kHz) as a 3-phase polyphase filter,
// each phase normalised to unity DC gain. Delay 8 input samples (0.5 ms).
#define VC_UP_TAPS 16
static float g_vc_up[3][VC_UP_TAPS]; static int g_vc_up_ok;
static void vc_up_init(void) {
    if (g_vc_up_ok) return;
    const int N = 3 * VC_UP_TAPS; const double M = (N - 1) / 2.0, fc = 7400.0 / 48000.0, PI = 3.14159265358979323846;
    double h[3 * VC_UP_TAPS];
    for (int n = 0; n < N; n++) {
        double x = n - M, sinc = 2.0 * fc * (x == 0 ? 1.0 : sin(2.0 * PI * fc * x) / (2.0 * PI * fc * x));
        double w = 0.42 - 0.5 * cos(2.0 * PI * n / (N - 1)) + 0.08 * cos(4.0 * PI * n / (N - 1));
        h[n] = sinc * w;
    }
    for (int p = 0; p < 3; p++) {
        double sum = 0; for (int k = 0; k < VC_UP_TAPS; k++) sum += h[3 * k + p];
        for (int k = 0; k < VC_UP_TAPS; k++) g_vc_up[p][k] = (float)(h[3 * k + p] / (sum != 0 ? sum : 1));
    }
    g_vc_up_ok = 1;
}
static void vc_push48(vc_talker *t, const int16_t *x16, int n) {
    vc_up_init();
    for (int i = 0; i < n; i++) {
        t->h16[t->hi++ % VC_UP_TAPS] = x16[i];
        if (vc_buffered(t) + 3 > VC_RING) { t->r += 3; t->dropped++; }
        for (int p = 0; p < 3; p++) {
            float y = 0;
            for (int k = 0; k < VC_UP_TAPS; k++) y += g_vc_up[p][k] * t->h16[(t->hi - 1 - k) % VC_UP_TAPS];
            t->ring[t->w++ % VC_RING] = (int16_t)(y > 32767.0f ? 32767 : y < -32768.0f ? -32768 : (int)lrintf(y));
        }
    }
}
static int vc_pkt_ok(const uint8_t *b, int n) {             // header + size check of a voice packet
    if (n < 5 || (b[0] & 0xf0) != 0x10) return 0;
    int codec = b[0] & 15, nf = b[3], fb = codec == VC_CODEC16 ? VC_FB16 : codec == VC_CODEC8 ? VC_FB8 : 0;
    return fb && nf <= 4 && n >= 5 + nf * fb;
}
static void vc_rx_into(vc_talker *t, const uint8_t *b, int muted, int path);
static void vc_rx(uint32_t src, const uint8_t *b, int n, int path) {
    if (!g_vc.on || src >= T2R_MAX_PEERS || !vc_pkt_ok(b, n)) return;
    uint64_t now = GetTickCount64();
    {   // flood cap (any path; the winmm one also has peertrust's): an honest talker sends 50 frames/s (2 per packet direct, 1 per message on the
        // local server path), more than 80 frames in a second are dropped (counted in frames: the packet cap of 40 dropped 16 % of the 1-frame path)
        static uint64_t win[T2R_MAX_PEERS]; static uint32_t cnt[T2R_MAX_PEERS];
        if (now - win[src] >= 1000) { win[src] = now; cnt[src] = 0; }
        cnt[src] += b[3] ? b[3] : 1;
        if (cnt[src] > 80) { if (!(g_vc.rx_flood++ & 255)) xlog("voice: slot %u sends more than 80 frames/s - dropped (%u so far)", src, g_vc.rx_flood); return; }
    }
    g_vc.rx_pkts++;
    if (g_vcd_dead[src]) { g_vcd_drop++; return; }      // dead talker (see death cut)
    vc_rx_into(&g_vc.t[src], b, vc_muted(src), path);
}
static void vc_rx_into(vc_talker *t, const uint8_t *b, int muted, int path) {      // (packet checked by vc_pkt_ok)
    int codec = b[0] & 15, nf = b[3], fb = codec == VC_CODEC16 ? VC_FB16 : VC_FB8;
    uint16_t seq; memcpy(&seq, b + 1, 2);
    uint64_t now = GetTickCount64();
    vc_lock();
    t->path = path;
    if (!nf) { if (b[4] & 1) t->last_rx = now > VC_HANG_MS ? now - VC_HANG_MS : 0; vc_unlock(); return; }   // end of spurt: stop waiting for more
    if (!t->last_rx || now - t->last_rx > 1000 || !t->have_seq) { t->have_seq = 0; t->spurts++; t->first_rx = now; }
    for (int k = 0; k < nf; k++) {
        uint16_t sq = (uint16_t)(seq + k);
        if (t->have_seq) {
            int16_t dd = (int16_t)(sq - t->next_seq);
            if (dd < 0) { t->late++; continue; }
            if (dd > 0 && dd <= 5 && !muted) {                       // lost frames: silence keeps the timing
                static const int16_t z[VC_F16];
                for (int g = 0; g < dd; g++) vc_push48(t, z, VC_F16);
                t->lost += (uint32_t)dd;
            } else if (dd > 5) t->lost += (uint32_t)dd;
        }
        t->next_seq = (uint16_t)(sq + 1); t->have_seq = 1;
        int16_t pcm[VC_F16];
        const uint8_t *fr = b + 5 + k * fb;
        if (codec == VC_CODEC16) vc_dec(fr, VC_F16, pcm);
        else { int16_t p8[VC_F8]; vc_dec(fr, VC_F8, p8); for (int i = 0; i < VC_F8; i++) { int nx = i + 1 < VC_F8 ? p8[i + 1] : p8[i]; pcm[2 * i] = p8[i]; pcm[2 * i + 1] = (int16_t)((p8[i] + nx) / 2); } }
        float lv = vc_rms(pcm, VC_F16) / 6000.0f; t->level = lv > t->level ? lv : t->level * 0.8f + lv * 0.2f;
        t->frames++;
        if (!muted) vc_push48(t, pcm, VC_F16);
    }
    if (vc_buffered(t) > vc_max_need(t)) { uint32_t cut = vc_buffered(t) - vc_start_need(t); t->r += cut; t->dropped += cut / VC_OUT; }
    t->last_rx = now;
    vc_unlock();
}
// winmm ext message path (recv_hook_body)
static void vc_recv_msg(uint32_t slot, const uint8_t *buf, uint64_t len) { if (buf && len < 1024) vc_rx(slot, buf, (int)len, 2); }

// ---------------------------------------------------------------- send
static int vc_helper_port(void) { return g_vc.lob_port > 0 ? g_vc.lob_port : 7777; }   // netdirect.c (dedicated matches: voice through the helper)
static void vc_direct_send(int dst, const uint8_t *pl, int plen) {
    uint8_t m[600];
    if (!g_nd.s || plen > (int)sizeof m - 3) return;
    m[0] = 0x05; m[1] = (uint8_t)dst; m[2] = 4; memcpy(m + 3, pl, (size_t)plen);
    g_nd.send(g_nd.s, (const char *)m, 3 + plen, 0);
}
// the winmm event path only where the gameplay relay is on this PC (the Steam helper, or the A/B test daemon): voice never goes through the
// server relay (the live server) - Steam P2P preferred over the server relay for voice
static int vc_relay_local(void) { return !strncmp((const char *)VMA(0x180135388), "127.0.0.1", 10); }
static int vc_direct_ok(int s) { return g_nd.up && g_nd.s && g_nd.pong_ms[s] && GetTickCount64() - g_nd.pong_ms[s] < 3000; }
// ---------------------------------------------------------------- dedicated match voice socket
// Our own UDP socket to the region's match server: [05][u32 sid][u8 src][u8 dst][voice packet], unreliable, forwarded by matchd straight to
// dst's voice socket (matchd server.rs VOICE 0x05). Not the winmm event queue (reliable, resent, inside the States: it delayed the game
// events) and not the direct Steam link (dropped every frame while its pong was late). Bind [05][sid][me][FF] every second; matchd answers
// [06]. No answer for 3 s = the old path.
static struct {
    uintptr_t s; nd_fn_send send; nd_fn_recv recv; nd_fn_close close;
    uint32_t sid; uint8_t me; char ip[16]; uint16_t port;
    uint64_t next_bind, ack_ms, opened_ms; int logged;
    uint32_t tx, rx, bad;
} g_vsock;
static void vc_vs_close(void) {
    if (g_vsock.s) { AcquireSRWLockExclusive(&g_nd_lk); g_vsock.close(g_vsock.s); g_vsock.s = 0; ReleaseSRWLockExclusive(&g_nd_lk); xlog("voice: match server voice socket closed (sent %u, got %u, refused %u)", g_vsock.tx, g_vsock.rx, g_vsock.bad); }
    AcquireSRWLockExclusive(&g_nd_lk); memset(&g_vsock, 0, sizeof g_vsock); ReleaseSRWLockExclusive(&g_nd_lk);
}
static int vc_vs_ok(void) { return g_vsock.s && g_vsock.ack_ms && GetTickCount64() - g_vsock.ack_ms < 3000; }
static void vc_vs_open(void) {
    HMODULE ws = LoadLibraryA("ws2_32.dll");
    if (!ws) return;
    nd_fn_socket sk = (nd_fn_socket)GetProcAddress(ws, "socket");
    nd_fn_connect cn = (nd_fn_connect)GetProcAddress(ws, "connect");
    nd_fn_ioctl io = (nd_fn_ioctl)GetProcAddress(ws, "ioctlsocket");
    g_vsock.send = (nd_fn_send)GetProcAddress(ws, "send"); g_vsock.recv = (nd_fn_recv)GetProcAddress(ws, "recv"); g_vsock.close = (nd_fn_close)GetProcAddress(ws, "closesocket");
    if (!sk || !cn || !io || !g_vsock.send || !g_vsock.recv || !g_vsock.close) return;
    unsigned b0, b1, b2, b3;
    if (sscanf(g_vsock.ip, "%u.%u.%u.%u", &b0, &b1, &b2, &b3) != 4) return;
    uintptr_t s = sk(2, 2, 17);
    if (s == (uintptr_t)~0ULL || !s) return;
    t2r_sin a = { 2, 0, 0, {0} };
    a.port = (uint16_t)((g_vsock.port >> 8) | (g_vsock.port << 8)); a.addr = b0 | b1 << 8 | b2 << 16 | b3 << 24;
    unsigned long nb = 1;
    if (cn(s, &a, sizeof a) || io(s, (long)0x8004667E, &nb)) { g_vsock.close(s); return; }
    g_vsock.s = s; g_vsock.opened_ms = GetTickCount64();
    xlog("voice: match server voice socket to %s:%u (session %08x, slot %u)", g_vsock.ip, g_vsock.port, g_vsock.sid, g_vsock.me);
}
static void vc_vs_send(int dst, const uint8_t *pl, int plen) {
    uint8_t m[620];
    if (!g_vsock.s || plen < 0 || plen > (int)sizeof m - 7) return;
    m[0] = 0x05; memcpy(m + 1, &g_vsock.sid, 4); m[5] = g_vsock.me; m[6] = (uint8_t)dst;
    if (plen) memcpy(m + 7, pl, (size_t)plen);
    g_vsock.send(g_vsock.s, (const char *)m, 7 + plen, 0);
    if (dst != 0xFF) g_vsock.tx++;
}
static void vc_rx(uint32_t src, const uint8_t *b, int n, int path);
static void vc_vs_tick(uint64_t now) {
    // only in a dedicated match, while winmm is a client of the match server: the session's address, id and our slot
    uint32_t sid = 0; uint8_t me = 0xFF; char ip[16] = {0}; uint16_t port = 0;
    if (g_ded && DED_ROLE == 2) {
        memcpy(ip, (const void *)VMA(DED_MI_IP), 15); ip[15] = 0;
        port = *(const volatile uint16_t *)VMA(DED_MI_PORT);
        sid = *(const volatile uint32_t *)VMA(DED_MI_SID);
        me = (uint8_t)*(uint32_t *)VMA(0x180138090);
    }
    if (!sid || me >= T2R_MAX_PEERS) { if (g_vsock.s) vc_vs_close(); return; }
    if (g_vsock.s && (g_vsock.sid != sid || g_vsock.me != me || g_vsock.port != port || strcmp(g_vsock.ip, ip))) vc_vs_close();
    if (!g_vsock.s) {
        if (now < g_vsock.next_bind) return;                       // (a failed open retries after the bind interval)
        memset(&g_vsock, 0, sizeof g_vsock);
        g_vsock.sid = sid; g_vsock.me = me; g_vsock.port = port; memcpy(g_vsock.ip, ip, sizeof ip);
        vc_vs_open();
        if (!g_vsock.s) { g_vsock.next_bind = now + 5000; return; }
    }
    if (now >= g_vsock.next_bind) { g_vsock.next_bind = now + 1000; vc_vs_send(0xFF, NULL, 0); }
    for (int k = 0; k < 128; k++) {
        uint8_t b[700];
        int n = g_vsock.recv(g_vsock.s, (char *)b, sizeof b, 0);
        if (n <= 0) break;
        if (b[0] == 0x06) {
            if (!g_vsock.ack_ms && !g_vsock.logged) { g_vsock.logged = 1; xlog("voice: match server voice socket up after %llu ms - dedicated match voice goes through it", (unsigned long long)(now - g_vsock.opened_ms)); }
            g_vsock.ack_ms = now; continue;
        }
        uint32_t ps; if (n >= 7) memcpy(&ps, b + 1, 4);
        if (b[0] != 0x05 || n < 12 || ps != g_vsock.sid || b[6] != g_vsock.me || b[5] >= T2R_MAX_PEERS) { g_vsock.bad++; continue; }
        g_vsock.rx++;
        vc_rx(b[5], b + 7, n - 7, 3);
    }
    if (g_vsock.opened_ms && !g_vsock.ack_ms && !g_vsock.logged && now - g_vsock.opened_ms > 5000) {
        g_vsock.logged = 1; xlog("voice: the match server does not answer the voice socket (an older matchd) - the direct Steam path stays");
    }
}
// ---------------------------------------------------------------- lobby voice (see g_lob)
static int vc_name_muted(const char *nm);
static void vc_lob_close(void) {
    if (g_lob.s) { AcquireSRWLockExclusive(&g_nd_lk); g_lob.close(g_lob.s); g_lob.s = 0; ReleaseSRWLockExclusive(&g_nd_lk); }
    InterlockedExchange(&g_lob.on, 0);
    g_lob.ok = 0; g_lob.n = 0;
}
static void vc_lob_open(void) {
    HMODULE ws = LoadLibraryA("ws2_32.dll");
    if (!ws) return;
    nd_fn_socket sk = (nd_fn_socket)GetProcAddress(ws, "socket");
    nd_fn_connect cn = (nd_fn_connect)GetProcAddress(ws, "connect");
    nd_fn_ioctl io = (nd_fn_ioctl)GetProcAddress(ws, "ioctlsocket");
    g_lob.send = (nd_fn_send)GetProcAddress(ws, "send"); g_lob.recv = (nd_fn_recv)GetProcAddress(ws, "recv"); g_lob.close = (nd_fn_close)GetProcAddress(ws, "closesocket");
    if (!sk || !cn || !io || !g_lob.send || !g_lob.recv || !g_lob.close) return;
    uintptr_t s = sk(2, 2, 17);
    if (s == (uintptr_t)~0ULL || !s) return;
    t2r_sin a = { 2, 0, 0, {0} };
    uint16_t port = (uint16_t)g_vc.lob_port;
    a.port = (uint16_t)((port >> 8) | (port << 8)); a.addr = 0x0100007F;
    unsigned long nb = 1;
    if (cn(s, &a, sizeof a) || io(s, (long)0x8004667E, &nb)) { g_lob.close(s); return; }
    g_lob.s = s; g_lob.ok = 0; g_lob.next_hello = 0;
}
static void vc_lob_send(const uint8_t *pkt, int plen) {
    uint8_t m[600];
    if (!g_lob.s || plen > (int)sizeof m - 1) return;
    m[0] = 0x08; memcpy(m + 1, pkt, (size_t)plen);
    g_lob.send(g_lob.s, (const char *)m, 1 + plen, 0);
    g_lob.tx++; g_lob.tx_bytes += (uint64_t)plen * (uint64_t)(g_lob.n > 0 ? g_lob.n : 1);
}
static int vc_lob_member(const char *nm) {                     // room index of a member by name, -1 = not in our room
    if (!g_lob.on || !nm || !nm[0]) return -1;
    // (A/B the searching rows read "Bravo (party)" / "Bravo (party lead)" / " [T1]" - the rank badge key drops those suffixes and markup)
    const uint32_t h = rkb_hash(nm);
    for (int i = 0; i < g_lob.n; i++) if (!_stricmp(g_lob.name[i], nm) || (h && rkb_hash(g_lob.name[i]) == h)) return g_lob.idx[i];
    return -1;
}
static const char *vc_lob_name(int idx) { for (int i = 0; i < g_lob.n; i++) if (g_lob.idx[i] == idx) return g_lob.name[i]; return NULL; }
static void vc_lob_rx(int idx, const uint8_t *b, int n) {
    if (!g_vc.on || !g_lob.on || idx < 0 || idx >= VC_LOB || !vc_pkt_ok(b, n)) { g_lob.bad++; return; }
    const char *nm = vc_lob_name(idx);
    if (!nm) { g_lob.bad++; return; }
    uint64_t now = GetTickCount64();
    static uint64_t win[VC_LOB]; static uint32_t cnt[VC_LOB];
    if (now - win[idx] >= 1000) { win[idx] = now; cnt[idx] = 0; }
    if (++cnt[idx] > 40) { if (!(g_lob.rx_flood++ & 255)) xlog("voice: lobby member %s sends more than 40 packets/s - dropped (%u so far)", nm, g_lob.rx_flood); return; }
    g_lob.rx++;
    vc_rx_into(&g_lob.t[idx], b, vc_name_muted(nm), 3);
}
// mixer thread (t2r-ext.c mix_thread), every 20 ms block: the lobby talkers' 48 kHz rings into the block (both channels, 2D)
static void vc_lob_mix(float *acc, int frames) {
    if (!g_lob.on || !g_vc.cs_ok) return;
    float g = g_lob.gain;
    uint64_t now = GetTickCount64();
    vc_lock();
    for (int i = 0; i < VC_LOB; i++) {
        vc_talker *t = &g_lob.t[i];
        uint32_t b = vc_buffered(t);
        if (!g_lob.play[i]) {
            if (!(b >= vc_margin(t) || (b && t->last_rx && now - t->last_rx >= 120))) continue;   // enough buffered, or a short spurt that ended
            g_lob.play[i] = 1; t->starts++;
        }
        int m = b < (uint32_t)frames ? (int)b : frames;
        if (m < frames) { g_lob.play[i] = 0; if (t->last_rx && now - t->last_rx < 120) vc_underrun(t); else vc_margin_decay(t, now); }
        for (int f = 0; f < m; f++) { float x = (float)t->ring[t->r++ % VC_RING] * g; acc[2 * f] += x; acc[2 * f + 1] += x; }
    }
    vc_unlock();
}
static void vc_lob_reset(void) {
    vc_lock();
    memset(g_lob.t, 0, sizeof g_lob.t); memset(g_lob.play, 0, sizeof g_lob.play);
    vc_unlock();
}
// the game thread, out of a match: socket, hello, the helper's list + packets; on = a room with someone (capture + mixer)
static void vc_lob_tick(uint64_t now) {
    if (!g_winmm || g_lob.dead) return;
    if (!g_lob.s) { if (now < g_lob.next_open) return; g_lob.next_open = now + 5000; vc_lob_open(); if (!g_lob.s) return; }
    if (now >= g_lob.next_hello) {
        uint8_t h = 0x06; g_lob.send(g_lob.s, (const char *)&h, 1, 0);
        g_lob.next_hello = now + 5000;
        if (!g_lob.ok) { g_lob.hello_ms = now; g_lob.tries++; }
    }
    if (!g_lob.ok && g_lob.tries >= 3 && now - g_lob.hello_ms > 2000) {          // no [09] after 3 hellos: no helper, or one without lobby voice
        g_lob.dead = 1; vc_lob_close();
        xlog("voice: lobby voice off - the Steam helper on 127.0.0.1:%d did not answer with a member list (none running, or an older helper)", g_vc.lob_port);
        return;
    }
    for (int k = 0; k < 64; k++) {
        uint8_t b[700];
        int n = g_lob.recv(g_lob.s, (char *)b, sizeof b, 0);
        if (n <= 0) break;
        if (b[0] == 0x09 && n >= 2) {
            int cnt = b[1], o = 2, m = 0;
            uint8_t idx[VC_LOB]; char name[VC_LOB][25];
            memset(name, 0, sizeof name);
            for (int i = 0; i < cnt && m < VC_LOB && o + 2 <= n; i++) {
                int ix = b[o], nl = b[o + 1];
                if (o + 2 + nl > n || ix >= VC_LOB) break;
                idx[m] = (uint8_t)ix; snprintf(name[m], 25, "%.*s", nl > 24 ? 24 : nl, (const char *)b + o + 2);
                o += 2 + nl; m++;
            }
            int changed = !g_lob.ok || m != g_lob.n || memcmp(idx, g_lob.idx, (size_t)m) || memcmp(name, g_lob.name, sizeof(name[0]) * (size_t)m);
            if (!g_lob.ok) xlog("voice: lobby voice ready (the Steam helper speaks it)");
            g_lob.ok = 1; g_lob.lists++;
            memset(g_lob.name, 0, sizeof g_lob.name);
            memcpy(g_lob.idx, idx, (size_t)m); memcpy(g_lob.name, name, sizeof(name[0]) * (size_t)m); g_lob.n = m;
            if (changed) {
                char lb[300]; int lo = 0;
                for (int i = 0; i < m; i++) lo += snprintf(lb + lo, SNLEFT(lb, lo), "%s%s", i ? ", " : "", name[i]);
                xlog("voice: lobby voice room: %d other player(s)%s%s", m, m ? ": " : "", lb);
                vc_lob_reset();
            }
            continue;
        }
        if (b[0] == 0x08 && n >= 7) { vc_lob_rx(b[1], b + 2, n - 2); continue; }
    }
    InterlockedExchange(&g_lob.on, g_vc.on && g_lob.ok && g_lob.n > 0 ? 1 : 0);
}
// The packets were built and sent on the game thread (vc_drain_tx in the tick), so every frame-time spike on
// the talker's PC (load hitches, the 100+ ms spikes in the fleet samples) held their voice back and the listeners ran dry. Now the capture
// thread sends what goes over a socket (match server voice socket, direct Steam link, lobby room) the moment two frames are encoded, by a
// route table the game thread fills every tick (vc_route_tick: who gets it and how - it needs engine calls). Only the winmm event path (A/B
// test daemon) stays on the game thread. g_nd_lk (netdirect.c) keeps a socket from being closed under a send.
static volatile uint8_t g_vcr[T2R_MAX_PEERS];          // per slot: 0 nothing, 1 match server voice socket, 2 direct Steam link, 3 winmm event path
static volatile LONG g_vcr_lob, g_vcr_on;              // lobby room through the helper / table valid (in a match or the lobby, voice on)
static void vc_route_tick(int lobby, int match) {      // game thread
    if (!match) { for (int s = 0; s < T2R_MAX_PEERS; s++) g_vcr[s] = 0; }
    InterlockedExchange(&g_vcr_lob, lobby && g_lob.on ? 1 : 0);
    if (match) {
        uint32_t me = *(uint32_t *)VMA(0x180138090);
        uint64_t self = SID_PLAYER;
        for (int s = 0; s < T2R_MAX_PEERS; s++) {
            uint8_t r = 0;
            uint8_t *pe = (uint32_t)s == me ? NULL : ((uint8_t *(*)(uint32_t))t2r_peer)((uint32_t)s);
            if (pe && pe[4] && !pe[5]) {
                int ok = 1;
                if (!is_teammate((uint32_t)s)) {
                    uint64_t ent = finpos_handle(s);
                    float d = ent ? vc_dist(self, ent) : -1.0f;
                    ok = g_vc.prox && d >= 0 && d <= VC_PROX_SEND;
                }
                if (ok) r = vc_vs_ok() ? 1 : vc_direct_ok(s) ? 2 : g_send_tramp && vc_relay_local() ? 3 : 0;
            }
            g_vcr[s] = r;
        }
    }
    InterlockedExchange(&g_vcr_on, lobby || match);
}
static int vc_pkt16(const vc_txf *fr, int nf, int end, uint8_t *p16) {
    uint16_t seq = nf ? fr[0].seq : 0;
    p16[0] = 0x10 | VC_CODEC16; memcpy(p16 + 1, &seq, 2); p16[3] = (uint8_t)nf; p16[4] = (uint8_t)(end ? 1 : 0);
    for (int k = 0; k < nf; k++) memcpy(p16 + 5 + k * VC_FB16, fr[k].a16, VC_FB16);
    return 5 + nf * VC_FB16;
}
static void vc_fast_send(const vc_txf *fr, int nf, int end) {          // capture thread
    if (!g_vcr_on) return;
    uint8_t p16[5 + VC_PER_PKT * VC_FB16]; int len = vc_pkt16(fr, nf, end, p16);
    AcquireSRWLockShared(&g_nd_lk);
    if (g_vcr_lob) vc_lob_send(p16, len);
    else for (int s = 0; s < T2R_MAX_PEERS; s++) {
        uint8_t r = g_vcr[s];
        if (r == 1) { vc_vs_send(s, p16, len); g_vc.tx_direct++; g_vc.tx_bytes += len + 7; }
        else if (r == 2 && g_nd.s) { vc_direct_send(s, p16, len); g_vc.tx_direct++; g_vc.tx_bytes += len + 3; }
    }
    ReleaseSRWLockShared(&g_nd_lk);
}
static void vc_fast_frame(const vc_txf *f) {                           // capture thread: every encoded frame and every spurt end
    static vc_txf pend[VC_PER_PKT]; static int np;
    if (f->end) { vc_fast_send(pend, np, 1); np = 0; return; }
    pend[np++] = *f;
    if (np == VC_PER_PKT) { vc_fast_send(pend, np, 0); np = 0; }
}
static void vc_send_pkt(const vc_txf *fr, int nf, int end) {
    uint32_t me = *(uint32_t *)VMA(0x180138090);
    uint8_t p16[5 + VC_PER_PKT * VC_FB16], p8[5 + VC_PER_PKT * VC_FB8];
    uint16_t seq = nf ? fr[0].seq : 0;
    p16[0] = 0x10 | VC_CODEC16; p8[0] = 0x10 | VC_CODEC8;
    memcpy(p16 + 1, &seq, 2); memcpy(p8 + 1, &seq, 2); p16[3] = p8[3] = (uint8_t)nf; p16[4] = p8[4] = (uint8_t)(end ? 1 : 0);
    for (int k = 0; k < nf; k++) { memcpy(p16 + 5 + k * VC_FB16, fr[k].a16, VC_FB16); memcpy(p8 + 5 + k * VC_FB8, fr[k].a8, VC_FB8); }
    if (g_lob.on) { g_vc.tx_pkts++; return; }          // lobby: sent by the capture thread (vc_fast_send)
    uint64_t self = SID_PLAYER;
    for (int s = 0; s < T2R_MAX_PEERS; s++) {
        if ((uint32_t)s == me) continue;
        uint64_t ent = finpos_handle(s);
        // only slots that hold a player (the match server log had every frame sent to the empty slots too: 7 copies per frame on the
        // reliable event queue, which backed up into lag)
        { uint8_t *pe = ((uint8_t *(*)(uint32_t))t2r_peer)((uint32_t)s); if (!pe || !pe[4] || pe[5]) continue; }
        if (!is_teammate((uint32_t)s)) {
            if (!g_vc.prox) continue;
            float d = ent ? vc_dist(self, ent) : -1.0f;
            if (d < 0 || d > VC_PROX_SEND) continue;
        }
        // NOT through the match server's reliable event queue (tried: voice crowded the game events out, melee endlag and desync).
        // A dedicated match's voice gets its own unreliable socket (matchd VOICE 0x05) - until then the direct Steam link as before.
        if (vc_vs_ok() || vc_direct_ok(s)) continue;     // socket paths: sent by the capture thread (vc_fast_send)
        else if (g_send_tramp && vc_relay_local()) {
            // (A/B: too low quality) the local server path sends 16 kHz like the direct path, one frame per message
            // (an ext message holds at most 255 bytes: 5 + 163). The 8 kHz copy stays as the decoder's fallback only.
            if (!nf) { g_send_tramp(MSG_VOICE, p16, 5, (uint8_t)s); g_vc.tx_winmm++; g_vc.tx_bytes += 5; }
            for (int k = 0; k < nf; k++) {
                uint8_t q[5 + VC_FB16]; q[0] = 0x10 | VC_CODEC16; memcpy(q + 1, &fr[k].seq, 2); q[3] = 1; q[4] = (uint8_t)(end && k == nf - 1 ? 1 : 0);
                memcpy(q + 5, fr[k].a16, VC_FB16);
                g_send_tramp(MSG_VOICE, q, sizeof q, (uint8_t)s); g_vc.tx_winmm++; g_vc.tx_bytes += sizeof q;
            }
        }
        else g_vc.tx_skip++;
    }
    g_vc.tx_pkts++;
}
static void vc_drain_tx(void) {
    static vc_txf pend[VC_PER_PKT]; static int np;
    while (g_vc.txr != g_vc.txw) {
        vc_txf *f = &g_vc.txq[g_vc.txr % VC_TXQ];
        MemoryBarrier();
        if (f->end) { if (np) vc_send_pkt(pend, np, 1); else vc_send_pkt(NULL, 0, 1); np = 0; }
        else { pend[np++] = *f; if (np == VC_PER_PKT) { vc_send_pkt(pend, np, 0); np = 0; } }
        InterlockedIncrement(&g_vc.txr);
    }
}

// ---------------------------------------------------------------- tick
static void vc_reset_talkers(void) {
    vc_lock();
    for (int s = 0; s < T2R_MAX_PEERS; s++) memset(&g_vc.t[s], 0, sizeof g_vc.t[s]);     // (a voice still alive gets no talker: its next callback ends it)
    InterlockedExchange(&g_vc.pend, -1);
    vc_unlock();
}
static void vc_pantest(uint64_t now) {
    if (now < g_vpt.next || g_vc.pend >= 0 || !g_vc.npool) return;
    if (!g_vpt.knife) g_vpt.knife = fnv64_rt("sfx-switchblade-hit-face-skin");
    float cp[3], cd[3];
    g_vpt.next = now + 500;
    if (!cam_pos_dir(cp, cd)) return;
    float rx = -cd[2], rz = cd[0], l = sqrtf(rx * rx + rz * rz);          // horizontal perpendicular of the view (y up); which side it is shows in the capture
    if (l < 1e-3f) return;
    rx /= l; rz /= l;
    const int ph = g_vpt.ph % 7; const float side = ph & 1 ? -1.0f : 1.0f;
    if (ph == 6) {                                                         // a real vox line on our body: log every spawn of the next 800 ms
        const char *const *scr = (const char *const *)VMA(0x1800A7660);
        g_vpt.vox_until = now + 800; g_vpt.wlogs = 0;
        LARGE_INTEGER q6; QueryPerformanceCounter(&q6);
        ((void (*)(uint64_t, uint32_t, uint64_t))VMA(0x18004B800))(0, *(uint32_t *)VMA(0x180138090), fnv64(scr[(g_vpt.ph / 7) % 7]));
        xlog("voice pantest: phase 6 VOX line '%s' on our body qpc %lld", scr[(g_vpt.ph / 7) % 7], (long long)q6.QuadPart);
        g_vpt.ph++; g_vpt.next = now + 2500;
        return;
    }
    float pos[4] = {cp[0] + side * 4.0f * rx, cp[1], cp[2] + side * 4.0f * rz, 0.0f};
    const int voice = ph < 4;
    uint64_t sid = voice ? g_vc.pool_sid[0] : g_vpt.knife;
    g_vpt.want = !voice || !g_vpt.flags_orig ? 0 : ph < 2 ? (g_vpt.flags_orig & ~1ULL) : 0x280000ULL;
    if (voice) {                                                          // 1 s of 600 Hz into the test talker's ring
        vc_talker *t = &g_vc.t[VPT_SLOT];
        if (t->playing) { g_vpt.next = now + 200; return; }
        static int16_t tone[VC_F16]; static int made;
        if (!made) { made = 1; for (int i = 0; i < VC_F16; i++) tone[i] = (int16_t)(8000.0 * sin(2.0 * 3.14159265 * 600.0 * i / VC_RATE_IN)); }
        vc_lock();
        t->r = t->w = 0; t->handle = 0;
        for (int k = 0; k < 50; k++) vc_push48(t, tone, VC_F16);
        t->last_rx = now;
        vc_unlock();
        InterlockedExchange(&g_vc.pend, VPT_SLOT); g_vc.pend_ms = now;
        g_vc.spawn_slot = VPT_SLOT;
    }
    LARGE_INTEGER q; QueryPerformanceCounter(&q);
    uint64_t a[4] = {sid, (uint64_t)(uintptr_t)pos, 0, 0};
    uint64_t r = dc_call(0xd23641eaf7e6b787ULL /* play-sound-at-position */, 4, a);
    g_vc.spawn_slot = -1;
    if (voice && (!r || r == ~0ULL)) InterlockedExchange(&g_vc.pend, -1);
    xlog("voice pantest: phase %d %s flags %llx %s qpc %lld -> %llx (camera %.2f %.2f %.2f dir %.2f %.2f %.2f, at %.2f %.2f %.2f)", ph, voice ? "VOICE" : "KNIFE", (unsigned long long)g_vpt.want,
         side > 0 ? "+side" : "-side", (long long)q.QuadPart, (unsigned long long)r, (double)cp[0], (double)cp[1], (double)cp[2], (double)cd[0], (double)cd[1], (double)cd[2],
         (double)pos[0], (double)pos[1], (double)pos[2]);
    g_vpt.ph++;
    g_vpt.next = now + 2500;
}
// distance logger: plays a voice line on a key (the same way vox is called when throwing a pipe bomb) to compare the voice distance with the voice lines.
// Listener (t2r-voice.txt distlog=1, distpeer=<the talker's game folder>, same PC): each press of distkey (F7) writes t2r-distlog-go.txt into the talker's
// folder and logs both distances (head to head, camera to their head) + qpc, again 2.5 s later, and every sound spawn of the next 1.5 s (flags + sfx-info).
// Talker (distsay=1): on that file it sends the pipe bomb throw line exactly as a throw does (winmm sender FUN_18004b800, kind 0 = team: own body + the
// net to teammates; the wording cycles through the pool, no recency rule), then 2.5 s later 1 s of RMS VC_AGC_TARGET voice-band noise in place of the
// mic through the real voice chat path. Between bursts its mic is not sent.
static void vdl_noise(int i, int16_t *out) {          // frame i (0..49) of 1 s low-passed noise scaled to RMS VC_AGC_TARGET
    static int16_t nz[50][VC_F16]; static volatile LONG made;
    if (!made) {
        static float tmp[50 * VC_F16]; uint32_t r = 12345; float lp = 0; double acc = 0;
        for (int k = 0; k < 50 * VC_F16; k++) { r = r * 1664525u + 1013904223u; float x = (float)((int32_t)r >> 8) / 8388608.0f; lp += 0.35f * (x - lp); tmp[k] = lp; acc += (double)lp * lp; }
        float sc = VC_AGC_TARGET / (float)sqrt(acc / (50 * VC_F16));
        for (int k = 0; k < 50 * VC_F16; k++) nz[k / VC_F16][k % VC_F16] = (int16_t)(tmp[k] * sc);
        InterlockedExchange(&made, 1);
    }
    memcpy(out, nz[i < 0 ? 0 : i > 49 ? 49 : i], sizeof nz[0]);
}
static void vdl_dists(int bs, float *dh, float *dc) {
    float cp[3], cd[3], hb[3];
    *dh = vc_dist(SID_PLAYER, finpos_handle(bs)); *dc = -1.0f;
    if (cam_pos_dir(cp, cd) && vc_head(finpos_handle(bs), hb)) *dc = sqrtf((cp[0] - hb[0]) * (cp[0] - hb[0]) + (cp[1] - hb[1]) * (cp[1] - hb[1]) + (cp[2] - hb[2]) * (cp[2] - hb[2]));
}
static void vc_distlog(uint64_t now) {
    uint32_t me = *(uint32_t *)VMA(0x180138090);
    if (g_vdl.say && now >= g_vdl.next_poll) {                         // talker side
        g_vdl.next_poll = now + 100;
        static char gp[MAX_PATH];                                      // direct check (the fa_poll cache answers "absent" for up to 2 s)
        if (!gp[0]) { GetModuleFileNameA(NULL, gp, sizeof gp); char *s = strrchr(gp, 92); if (s) snprintf(s + 1, sizeof gp - (size_t)(s + 1 - gp), "t2r-distlog-go.txt"); }
        FILE *f = GetFileAttributesA(gp) != INVALID_FILE_ATTRIBUTES ? fopen(gp, "r") : NULL;
        if (f) {
            int pn = 0, nb = 1; if (fscanf(f, "%d %d", &pn, &nb) < 1) pn = 0; fclose(f);
            if (nb < 1 || nb > 8) nb = 1;
            DeleteFileA(gp);
            int fac = vx_own_fac(), kind = VX_THROWBOMB;
            if ((fac == 0 || fac == 1) && me < T2R_MAX_PEERS) {
                int fem = own_female() && vx_nlines(1, fac, kind) > 0, nl = vx_nlines(fem, fac, kind), v = vx_own_voice();
                int j = vx_first(fem, fac, kind) + (nl > 0 ? (pn > 0 ? pn - 1 : 0) % nl : 0);
                int64_t line = vx_sid(fem, j, v);
                LARGE_INTEGER q; QueryPerformanceCounter(&q);
                g_vx_own = 1;
                ((void (*)(uint64_t, uint32_t, uint64_t))VMA(0x18004B800))(0, me, (uint64_t)line);
                g_vx_own = 0;
                xlog("voice distlog: talker press %d: throw-bomb line %d/%d voice %c%s %llx sent (winmm sender, team), qpc %lld", pn, j - vx_first(fem, fac, kind) + 1, nl, 'a' + v, fem ? " female" : "",
                     (unsigned long long)line, (long long)q.QuadPart);
            } else xlog("voice distlog: talker press %d: faction %d / slot %u - no line", pn, fac, me);
            g_vdl.tt0 = now + 2500; g_vdl.tnb = nb; g_vdl.tbi = 0;
        }
        if (g_vdl.tt0 && now >= g_vdl.tt0 + (uint64_t)g_vdl.tbi * VDL_GAP) {
            g_vdl.tbi++;
            if (g_vdl.tbi >= g_vdl.tnb) g_vdl.tt0 = 0;
            LARGE_INTEGER q; QueryPerformanceCounter(&q);
            InterlockedExchange(&g_vdl_burst, 50);
            xlog("voice distlog: talker reference burst %d/%d (1 s, RMS %.0f) sent in place of the mic, qpc %lld%s", g_vdl.tbi, g_vdl.tnb, (double)VC_AGC_TARGET, (long long)q.QuadPart, g_vc.th ? "" : " - NO CAPTURE THREAD (no mic open)");
        }
    }
    if (!g_vdl.on) return;                                             // listener side
    int k = game_focused() && (GetAsyncKeyState(g_vdl.vk) & 0x8000);
    int press = k && !g_vdl.prev; g_vdl.prev = k;
    if (press) {
        int bs = -1;
        for (int s = 0; s < T2R_MAX_PEERS; s++) if ((uint32_t)s != me && is_teammate((uint32_t)s) && finpos_handle(s)) { bs = s; break; }
        if (bs < 0) { xlog("voice distlog: F7 - no teammate body"); return; }
        if (!g_vdl.peer[0]) { xlog("voice distlog: F7 - no distpeer= folder in t2r-voice.txt"); return; }
        g_vdl.n++; g_vdl.slot = bs; g_vdl.logs = 0; g_vdl.win_until = now + 1500;
        char fp[MAX_PATH]; snprintf(fp, sizeof fp, "%s\\t2r-distlog-go.txt", g_vdl.peer);
        if (g_vdl.t0 && g_vdl.restore) { g_vc_tfull = g_vdl.sv[0]; g_vc_texp = g_vdl.sv[1]; g_vc_trange = g_vdl.sv[2]; InterlockedIncrement(&g_vc.info_gen); }   // a press mid-sweep
        g_vdl.nb = g_vds_n > 0 ? g_vds_n : 1; g_vdl.bi = 0; g_vdl.si = 0; g_vdl.restore = 0; g_vdl.t0 = now + 2500;
        FILE *f = fopen(fp, "w"); if (f) { fprintf(f, "%d %d\n", g_vdl.n, g_vdl.nb); fclose(f); }
        float dh, dc; vdl_dists(bs, &dh, &dc);
        LARGE_INTEGER q; QueryPerformanceCounter(&q);
        xlog("voice distlog: press %d (%s) slot %d: head-head %.2f m, camera-head %.2f m, qpc %lld", g_vdl.n, f ? "talker told" : "COULD NOT WRITE the talker's go file", bs, (double)dh, (double)dc, (long long)q.QuadPart);
    }
    if (g_vdl.t0) {
        // sweep: each burst's falloff goes in 0.5 s before it is due (the previous voice has ended by then; the next spawn rebuilds the sfx-info)
        if (g_vds_n && g_vdl.si < g_vdl.nb && now >= g_vdl.t0 + (uint64_t)g_vdl.si * VDL_GAP + 300) {   // (press 4: the talker's burst came 1.2-1.7 s after 'due'; set at -500 ms the NEXT setting raced the spawn) set 300 ms after due: after the last burst's spawn, before this one's
            if (!g_vdl.restore) { g_vdl.sv[0] = g_vc_tfull; g_vdl.sv[1] = g_vc_texp; g_vdl.sv[2] = g_vc_trange; g_vdl.restore = 1; }
            g_vc_tfull = g_vds[g_vdl.si][0]; g_vc_texp = g_vds[g_vdl.si][1]; g_vc_trange = g_vds[g_vdl.si][2];
            InterlockedIncrement(&g_vc.info_gen);
            g_vdl.si++;
            xlog("voice distlog: press %d sweep %d/%d: team full %.1f m, exponent %.2f, range %.0f m", g_vdl.n, g_vdl.si, g_vdl.nb, (double)g_vc_tfull, (double)g_vc_texp, (double)g_vc_trange);
        }
        if (g_vdl.bi < g_vdl.nb && now >= g_vdl.t0 + (uint64_t)g_vdl.bi * VDL_GAP) {
            g_vdl.bi++; g_vdl.logs = 0; g_vdl.win_until = now + 1500;
            float dh, dc; vdl_dists(g_vdl.slot, &dh, &dc);
            LARGE_INTEGER q; QueryPerformanceCounter(&q);
            xlog("voice distlog: press %d reference due (burst %d/%d): head-head %.2f m, camera-head %.2f m, qpc %lld", g_vdl.n, g_vdl.bi, g_vdl.nb, (double)dh, (double)dc, (long long)q.QuadPart);
        }
        if (g_vdl.bi >= g_vdl.nb && now >= g_vdl.t0 + (uint64_t)(g_vdl.nb - 1) * VDL_GAP + 3200) {
            if (g_vdl.restore) {
                g_vc_tfull = g_vdl.sv[0]; g_vc_texp = g_vdl.sv[1]; g_vc_trange = g_vdl.sv[2]; g_vdl.restore = 0; InterlockedIncrement(&g_vc.info_gen);
                xlog("voice distlog: press %d sweep done, team falloff back to full %.1f m, exponent %.2f, range %.0f m", g_vdl.n, (double)g_vc_tfull, (double)g_vc_texp, (double)g_vc_trange);
            }
            g_vdl.t0 = 0;
        }
    }
}
static void vc_tick(void) {
    uint64_t now = GetTickCount64();
    if (!g_vc.inited) {
        g_vc.inited = 1; InitializeCriticalSection(&g_vc.cs); g_vc.cs_ok = 1; g_vc.pend = -1; g_vc.spawn_slot = -1;
        vc_load_cfg(); vc_load_mute(); vc_file_mtime("t2r-voice.txt", &g_vc.cfg_mt); vc_file_mtime("t2r-voice-mute.txt", &g_vc.mute_mt);
        xlog("voice: %s, %s (key 0x%02x), proximity %s%s%s (marker voice-1124n)", g_vc.on ? "on" : "OFF", g_vc.mode_open ? "open mic" : "push to talk", g_vc.vk,
             g_vc.prox ? "on" : "off", g_vc.test[0] || g_vc.test_tone ? ", TEST SOURCE " : "", g_vc.test[0] ? g_vc.test : g_vc.test_tone ? "tone" : "");
    }
    if (now >= g_vc.next_cfg) {
        g_vc.next_cfg = now + 2000;
        FILETIME a, m; vc_file_mtime("t2r-voice.txt", &a); vc_file_mtime("t2r-voice-mute.txt", &m);
        static int32_t so = -1, sm = -1, sk = -1, sp = -1;         // the OPTIONS rows (settings fields 16-19; 19 = the rebind cell, keybind.c)
        int opt = so != g_voice_off || sm != g_voice_mode || sk != g_voice_key || sp != g_ptt_vk;
        so = g_voice_off; sm = g_voice_mode; sk = g_voice_key; sp = g_ptt_vk;
        if (CompareFileTime(&a, &g_vc.cfg_mt) || opt) {
            int was_test = g_vc.test[0] || g_vc.test_tone; g_vc.cfg_mt = a; vc_side_forget("t2r-voice.txt"); vc_load_cfg(); InterlockedIncrement(&g_vc.info_gen);
            if ((g_vc.test[0] || g_vc.test_tone) != was_test) vc_cap_stop();
            xlog("voice: settings changed: %s, %s, key 0x%02x, proximity %s", g_vc.on ? "on" : "OFF", g_vc.mode_open ? "open mic" : "push to talk", g_vc.vk, g_vc.prox ? "on" : "off");
        }
        if (CompareFileTime(&m, &g_vc.mute_mt)) { g_vc.mute_mt = m; vc_side_forget("t2r-voice-mute.txt"); vc_load_mute(); xlog("voice: mute list reloaded: %d name(s)", g_vc.nmute); }
    }
    vc_vs_tick(now);                                        // dedicated match voice socket
    vc_rows_tick();                                                // scoreboard / lobby speaker icons + click to mute
    { static int32_t lm = -1; if (lm != g_mic_dev) { if (lm >= 0 && g_vc.th) { vc_cap_stop(); xlog("voice: MICROPHONE changed to %d - capture reopened", g_mic_dev); } lm = g_mic_dev; } }
    int in_match = g_vc.on && match_substate() == 6;
    static int was_m;
    // transmit gate: push to talk held (window focused, not typing in chat) or open mic allowed (the lobby: push to talk unless lobby=open)
    int test = g_vc.test[0] || g_vc.test_tone, real = !test || g_vc_testlive;   // real: bans and the spam cut apply (a mic, or testlive=1)
    if (!in_match) {
        if (was_m) { was_m = 0; vc_route_tick(0, 0); vc_reset_talkers(); vc_dead_reset(); if (g_vc.th) vc_cap_stop(); }
        // Lobby voice only on the MP menu world
        // (substate 1/2), never on the boot / title screen or in single player; leaving the menu world closes the link (re-opened on return)
        if (g_vc.on && ms_on_menu()) vc_lob_tick(now); else if (g_lob.s) { vc_lob_close(); vc_lob_reset(); g_lob.tries = 0; }
        if (g_lob.on) {
            float sx = 1.0f, mu = 1.0f, dl = 1.0f;
            if (sfx_option_raw(&sx, &mu, &dl)) { float d = dl > 1.5f ? dl / 100.0f : dl; d = d > 1.0f ? 1.0f : d < 0.0f ? 0.0f : d; g_lob.gain = d * d * general_volume(); }
            else g_lob.gain = general_volume();
            g_lob.gain *= (float)g_voice_vol * 0.2f;                       // VOICE CHAT VOLUME
            mix_ensure();
            if (!g_vc.th) vc_cap_start();
            int key = test || (g_vc.mode_open && g_vc.lob_open) || (game_focused() && (GetAsyncKeyState(g_vc.vk) & 0x8000));
            if (!key && g_vc.pad && game_focused()) { WORD pb = 0; BYTE l = 0, r = 0; SHORT lx, ly; if (pad_state(&pb, &l, &r, &lx, &ly) && (pb & g_vc.pad) == g_vc.pad) key = 1; }
            if (key && real && vc_vban_left()) key = 0;                                           // voice-banned: the lobby voice is off too
            InterlockedExchange(&g_vc.tx_want, key && !g_ch_where);
            vc_route_tick(1, 0);
            vc_drain_tx();
            for (int i = 0; i < VC_LOB; i++) { vc_talker *t = &g_lob.t[i]; if (!t->last_rx || now - t->last_rx > 300) t->level *= 0.9f; }
        } else { vc_route_tick(0, 0); if (g_vc.th) vc_cap_stop(); }
        if (now >= g_lob.next_stat) {
            if (g_lob.next_stat && (g_lob.tx || g_lob.rx || g_lob.bad)) {
                char b[500]; int o = 0;
                for (int i = 0; i < VC_LOB; i++) { vc_talker *t = &g_lob.t[i]; if (t->frames) o += snprintf(b + o, SNLEFT(b, o), " [%s: %u frames, lost %u, late %u, dropped %u, plays %u, underruns %u]", vc_lob_name(i) ? vc_lob_name(i) : "?", t->frames, t->lost, t->late, t->dropped, t->starts, t->under); }
                xlog("voice: lobby 30 s: sent %u packets (%.1f KB/s upload to %d player(s)), got %u (flood-dropped %u, refused %u), gain %.2f%s", g_lob.tx, g_lob.tx_bytes / 30.0 / 1024.0, g_lob.n, g_lob.rx, g_lob.rx_flood, g_lob.bad, (double)g_lob.gain, b);
            }
            g_lob.next_stat = now + 30000; g_lob.tx = g_lob.rx = g_lob.bad = 0; g_lob.tx_bytes = 0;
        }
        return;
    }
    if (g_lob.s) { vc_lob_close(); vc_lob_reset(); g_lob.tries = 0; }
    if (!was_m) { was_m = 1; vc_reset_talkers(); vc_dead_reset(); if (g_vc.th) vc_cap_stop(); }
    vc_dead_tick();
    if (!g_vc.th) vc_cap_start();
    int key = test || g_vc.mode_open || (game_focused() && (GetAsyncKeyState(g_vc.vk) & 0x8000));
    if (!key && g_vc.pad && game_focused()) { WORD pb = 0; BYTE l = 0, r = 0; SHORT lx, ly; if (pad_state(&pb, &l, &r, &lx, &ly) && (pb & g_vc.pad) == g_vc.pad) key = 1; }
    if (key && real && vc_vban_left()) { if (!g_vc.mode_open) vc_vban_note(); key = 0; }      // voice-banned: nothing is sent
    if (InterlockedExchange(&g_vs.hit, 0)) {               // the mic spam check fired (spamact=1): 60 s mic cut + a server strike
        g_vs.cut_until = GetTickCount64() + 60000; g_vs.n = 0;
        ch_q(CH_S_VSPAM, "self");
        ch_add(0, "", "#E04848", nt_pl() ? "MIKROFON WY\u0141\u0104CZONY NA 60 S - MUZYKA / CI\u0104G\u0141Y D\u0179WI\u0118K" : "MIC CUT FOR 60 S - MUSIC / NONSTOP SOUND");
        xlog("voice: mic spam - mic cut for 60 s, strike sent to the server");
    }
    if (key && real && GetTickCount64() < g_vs.cut_until) key = 0;
    if (g_vcd_me) key = 0;                                   // dead: silent until the respawn (death cut; also the test sound)
    InterlockedExchange(&g_vc.tx_want, key && !g_ch_where);
    vc_route_tick(0, 1);
    vc_drain_tx();
    if (!vc_engine_ready()) return;
    // engine voices: one start in flight at a time; a start nobody answered in 600 ms is given up
    if (g_vc.pend >= 0 && now - g_vc.pend_ms > 600) {
        LONG p = InterlockedExchange(&g_vc.pend, -1);
        if (p >= 0 && p < T2R_MAX_PEERS) { g_vc.t[p].pend_fail++; g_vc.t[p].retry_ms = now + 1000; xlog("voice: slot %ld voice start got no callback in 600 ms (%u so far)", p, g_vc.t[p].pend_fail); }
    }
    if (g_vpt.on) vc_pantest(now);
    if (g_vdl.on || g_vdl.say) vc_distlog(now);
    for (int s = 0; s < T2R_MAX_PEERS && g_vc.pend < 0; s++) {
        vc_talker *t = &g_vc.t[s];
        if (g_vpt.on && s == VPT_SLOT) continue;
        // The engine can drop a talker's voice without the end callback (mode 3), e.g. when the body the talker sound sat on is
        // removed. playing then stayed 1 for good: no new start came, every later spurt was dropped and the talker showed as speaking
        // with no sound. A playing talker with no callback for VC_STUCK_MS is freed so its next spurt starts a voice.
        if (t->playing && !g_vc_nostuck && now - (t->last_cb > t->start_ms ? t->last_cb : t->start_ms) > VC_STUCK_MS) {
            uint64_t h; vc_lock(); h = t->handle; t->playing = 0; t->handle = 0; t->stuck++; vc_unlock();
            xlog("voice: slot %d engine voice %llx gave no callback for %u ms - freed, the next spurt starts a new one (%u so far)", s, (unsigned long long)h, VC_STUCK_MS, t->stuck);
        }
        if (t->playing || now < t->retry_ms) continue;
        if (g_vcd_dead[s]) { vc_lock(); t->r = t->w; vc_unlock(); continue; }     // dead talker: nothing starts
        uint32_t b = vc_buffered(t);
        if (b >= vc_start_need(t) || (b && t->last_rx && now - t->last_rx >= 120)) vc_start(s);   // enough buffered, or a short spurt that already ended
    }
    for (int s = 0; s < T2R_MAX_PEERS; s++) { vc_talker *t = &g_vc.t[s]; if (!t->last_rx || now - t->last_rx > 300) t->level *= 0.9f; }
    vc_lock(); for (int s = 0; s < T2R_MAX_PEERS; s++) vc_margin_decay(&g_vc.t[s], now); vc_unlock();
    if (now >= g_vc.next_stat) {
        if (g_vc.next_stat && (g_vc.tx_pkts || g_vc.rx_pkts)) {
            char b[600]; int o = 0;
            for (int s = 0; s < T2R_MAX_PEERS; s++) { vc_talker *t = &g_vc.t[s]; if (t->frames) o += snprintf(b + o, SNLEFT(b, o), " [slot %d %s: %u frames, lost %u, late %u, dropped %u, spurts %u, starts %u, fails %u, underruns %u, margin %u ms, stuck %u]", s, t->path == 1 ? "direct" : "winmm", t->frames, t->lost, t->late, t->dropped, t->spurts, t->starts, t->pend_fail, t->under, vc_margin(t) / 48, t->stuck); }
            xlog("voice: 30 s: sent %u packets (%u direct, %u winmm, %u not sent: server relay; %.1f KB/s upload payload over 30 s), got %u (flood-dropped %u, dead talkers %u total), callbacks %u (stray %u), spawns %u in the start call / %u outside%s", g_vc.tx_pkts, g_vc.tx_direct, g_vc.tx_winmm, g_vc.tx_skip, g_vc.tx_bytes / 30.0 / 1024.0, g_vc.rx_pkts, g_vc.rx_flood, g_vcd_drop, g_vc.cb_n, g_vc.cb_stray, g_vc.spawn_seen, g_vc.spawn_late, b);
            if (g_vc_agc_n) { xlog("voice: 30 s mic: speech RMS %.0f before the automatic gain (%d frames), gain now %.2f (target %.0f)", g_vc_agc_sum / g_vc_agc_n, g_vc_agc_n, (double)g_vc_agc_g, (double)VC_AGC_TARGET); g_vc_agc_sum = 0; g_vc_agc_n = 0; }
        }
        g_vc.next_stat = now + 30000; g_vc.tx_bytes = 0;
    }
}

// ---------------------------------------------------------------- nametag icon (hud-root t2rVc<s>, tools/features/voice_widgets.py)
// Called by feature_nametags_draw for every tag it draws: left = the name's left edge, ty = its top, lh = its line height (1280 x 720 box px).
#define VC_TAG_W 108.0f
#define VC_TAG_H 96.0f
static uint64_t g_vct_h[T2R_MAX_PEERS], g_vct_page; static int g_vct_miss, g_vct_vis[T2R_MAX_PEERS], g_vct_drawn[T2R_MAX_PEERS], g_vct_img[T2R_MAX_PEERS];
// per slot the stacked frame layers t2rVc<s> (voice-1) / L2 / L3 / LM (voice_widgets TAG_LAYERS):
// one layer shown at a time, no image swap (a swap blanked the icon for 1-4 frames). g_vct_l[s][0] = g_vct_h[s]; no L2 in the data = the old swap path.
static uint64_t g_vct_l[T2R_MAX_PEERS][4]; static int g_vct_layered;
static int vct_load(void) {
    uint64_t page = *(uint64_t *)VMA(0x180189BA0);
    if (page != g_vct_page) { g_vct_page = page; g_vct_miss = 0; memset(g_vct_h, 0, sizeof g_vct_h); memset(g_vct_vis, 0, sizeof g_vct_vis); memset(g_vct_img, 0, sizeof g_vct_img); memset(g_vct_l, 0, sizeof g_vct_l); g_vct_layered = 0; }
    if (g_vct_miss) return 0;
    if (g_vct_h[0]) return 1;
    for (int s = 0; s < T2R_MAX_PEERS; s++) {
        char n[16]; snprintf(n, sizeof n, "t2rVc%d", s);
        g_vct_h[s] = hudw(n);
        if (!g_vct_h[s]) { g_vct_miss = 1; memset(g_vct_h, 0, sizeof g_vct_h); xlog("voice: widget %s not in hud-root (old gui2-widgets.pak) - no nametag icons", n); return 0; }
        g_vct_l[s][0] = g_vct_h[s];
        static const char *const SUF[3] = {"L2", "L3", "LM"};
        for (int k = 0; k < 3; k++) { snprintf(n, sizeof n, "t2rVc%d%s", s, SUF[k]); g_vct_l[s][k + 1] = hudw(n); }
    }
    g_vct_layered = 1;
    for (int s = 0; s < T2R_MAX_PEERS; s++) for (int k = 1; k < 4; k++) if (!g_vct_l[s][k]) g_vct_layered = 0;
    xlog("voice: nametag icons %s", g_vct_layered ? "layered (one widget per frame)" : "single widget (image swap: data built before the layers)");
    return 1;
}
static void vc_tag_icon(uint32_t slot, float left, float ty, float lh, uint32_t alpha) {
    if (slot >= T2R_MAX_PEERS || !g_vc.on) return;
    int st = vc_icon(slot);
    if (!st || !vct_load()) return;
    static const char *const IMG[6] = {NULL, "streaming/t2r/icons/voice-1-tag.png", "streaming/t2r/icons/voice-2-tag.png", "streaming/t2r/icons/voice-3-tag.png",
                                       "streaming/t2r/icons/voice-muted-tag.png", "streaming/t2r/icons/voice-muted-tag.png"};
    uint64_t w = g_vct_h[slot];
    float sc = 1.25f * lh * 3.0f / VC_TAG_H;                                  // icon a bit taller than the name's line
    float right = (left - 640.0f) * 3.0f - 10.0f * sc, top = ty * 3.0f + 0.5f * (lh * 3.0f - VC_TAG_H * sc);
    float a = (float)(alpha > 255 ? 255 : alpha) / 255.0f;
    // (listen test) the name is text drawn this
    // frame; the icon is a hud-root widget whose pivot the engine shows a frame later. So the icon is placed where the name will be: its
    // screen motion over the last draw frame, carried g_vct_lead frames ahead. A jump (new body, teleport, > 120 px) or a gap restarts it.
    static float pr[T2R_MAX_PEERS], pt[T2R_MAX_PEERS]; static uint64_t pf[T2R_MAX_PEERS];
    float dx = right - pr[slot], dy = top - pt[slot];
    int fresh = pf[slot] + 1 == g_draw_frame && dx * dx + dy * dy < 120.0f * 120.0f * 9.0f;
    pr[slot] = right; pt[slot] = top; pf[slot] = g_draw_frame;
    if (fresh && g_vct_lead > 0.0f) { right += dx * g_vct_lead; top += dy * g_vct_lead; }
    if (g_vct_layered) {                                                      // g_vct_vis = bit per layer
        const int li = st >= 4 ? 3 : st - 1;
        for (int k = 0; k < 4; k++) {
            uint64_t lw = g_vct_l[slot][k];
            if (k == li) {
                w_pivot(lw, right - VC_TAG_W * sc, top); w_scale(lw, sc, sc); w_alpha(lw, st >= 4 ? a * 0.8f : a);
                if (!(g_vct_vis[slot] & 1 << k)) { w_visible(lw, 1); g_vct_vis[slot] |= 1 << k; }
            } else if (g_vct_vis[slot] & 1 << k) { w_visible(lw, 0); g_vct_vis[slot] &= ~(1 << k); }
        }
        g_vct_drawn[slot] = 1;
        return;
    }
    if (g_vct_img[slot] != st) { g_vct_img[slot] = st; ((void (*)(uint64_t, const char *))VMA(0x180068260))(w, IMG[st]); }
    w_pivot(w, right - VC_TAG_W * sc, top); w_scale(w, sc, sc); w_alpha(w, st >= 4 ? a * 0.8f : a);
    if (!g_vct_vis[slot]) { w_visible(w, 1); g_vct_vis[slot] = 1; }
    g_vct_drawn[slot] = 1;
}
static void vc_tag_sweep(void) {
    if (!g_vct_h[0]) return;
    int pause = hud_menu_up();
    for (int s = 0; s < T2R_MAX_PEERS; s++) {
        if ((!g_vct_drawn[s] || pause) && g_vct_vis[s]) {
            if (g_vct_layered) { for (int k = 0; k < 4; k++) if (g_vct_vis[s] & 1 << k) w_visible(g_vct_l[s][k], 0); }
            else w_visible(g_vct_h[s], 0);
            g_vct_vis[s] = 0;
        }
        g_vct_drawn[s] = 0;
    }
}

// ---------------------------------------------------------------- scoreboard + lobby rows (team<t>_row<r>_vcIcon / Player<r>.vcIcon, voice_widgets.add_voice_rows)
// Every other player's row shows a speaker: dim when silent, 1-3 arcs while talking, the crossed speaker when muted. Clicking it toggles the mute
// (t2r-voice-mute.txt, by name, kept across matches). Own row: the speaker only while we transmit.
static int vc_slot_by_name(const char *nm) {
    if (!nm || !nm[0]) return -1;
    for (int s = 0; s < T2R_MAX_PEERS; s++) { char b[32]; if (finpos_handle(s) || ((uint8_t *(*)(uint32_t))t2r_peer)((uint32_t)s)) { imm_roster_name((uint32_t)s, b, sizeof b); if (!_stricmp(b, nm)) return s; } }
    return -1;
}
static int vc_name_muted(const char *nm) {
    const uint32_t h = rkb_hash(nm);
    for (int i = 0; i < g_vc.nmute; i++) if (!_stricmp(g_vc.mute[i], nm) || (h && rkb_hash(g_vc.mute[i]) == h)) return 1;
    return 0;
}
// the lobby row's speaker sits left of the right-aligned PARTY LEAD / READY tag (teamtab_widgets TAG_W 210 at TAG_RX -30 of the 1080 row): the data build put it at the row's
// right inset, on top of the tag (A/B). x = 1080 - 30 - 210 - 16 - 54 (SB_W), row centre 50.
#define VC_LOB_ICON_X 770.0f
// the speaker follows the shown name: the name starts at x 178 of the row (rank badge 40 + reserved, measured on A/B
//) and is ~42.7 units per em (A/B: "Bravo" / "Alpha" = 3.12 em = 131-136 units -> feed_text_w at scale 1.24); 18 units gap; never past the tag.
#define VC_LOB_NAME_X 178.0f
static float vc_lob_icon_x(const char *shown) {
    char b[64]; int n = 0;
    for (const char *p = shown; *p && n < 63; p++) {
        if (p[0] == ' ' && p[1] == '[' && p[2] == 'T' && p[3] && p[4] == ']') { p += 4; continue; }     // the searching rows' " [T1]" marks are not drawn
        b[n++] = *p;
    }
    b[n] = 0;
    float x = VC_LOB_NAME_X + feed_text_w(b, 1.24f) + 18.0f;
    return x < VC_LOB_ICON_X ? x : VC_LOB_ICON_X;
}
static void vc_row_icon(const char *path, const char *nm, int me, int *lb_prev) {
    static const char *const IMG[6] = {"streaming/t2r/icons/voice-0.png", "streaming/t2r/icons/voice-1.png", "streaming/t2r/icons/voice-2.png", "streaming/t2r/icons/voice-3.png",
                                       "streaming/t2r/icons/voice-muted.png", "streaming/t2r/icons/voice-muted.png"};
    if (!g_vc.on || !nm || !nm[0] || !strncmp(nm, "PLAYER ", 7) || !strcmp(nm, "-")) { ui_visible(path, 0); return; }
    int st;
    float lob_x = VC_LOB_ICON_X;
    if (me) { st = g_vc.txing ? (g_vc.level_me > 300 ? 3 : g_vc.level_me > 120 ? 2 : 1) : -1; if (match_substate() != 6 && !g_lob.on) st = -1; lob_x = vc_lob_icon_x(nm); }
    else if (match_substate() != 6) {                             // lobby rows: only the players in our voice room get a speaker
        int ix = vc_lob_member(nm);
        if (ix < 0) { ui_visible(path, 0); return; }
        lob_x = vc_lob_icon_x(nm);
        { const char *rn = vc_lob_name(ix); if (rn) nm = rn; }     // (the room's own name: a click mutes "Bravo", never "Bravo (party)")
        vc_talker *t = &g_lob.t[ix];
        int talk = t->last_rx && GetTickCount64() - t->last_rx < 300;
        st = !talk ? 0 : t->level > 0.30f ? 3 : t->level > 0.12f ? 2 : 1;
        if (vc_name_muted(nm)) st = talk ? 4 : 5;
    } else {
        int s = vc_slot_by_name(nm);
        st = s >= 0 ? vc_icon((uint32_t)s) : 0;
        if (vc_name_muted(nm)) st = st == 0 || st >= 4 ? 5 : 4;
    }
    // (A/B 60 fps recording: every picture swap blanked the icon for 1-4 frames, and the talking frames swapped several times a second = the
    // flicker) the frames are stacked layers <path> (voice-0) / L1 / L2 / L3 / LM
    // (voice_widgets ROW_LAYERS): the state's layer is shown, the others hidden - no image swap. Data without the layers: the old swap.
    static const char *const VC_RL[5] = {"", "L1", "L2", "L3", "LM"};
    char lp[5][112];
    for (int k = 0; k < 5; k++) snprintf(lp[k], sizeof lp[k], "%s%s", path, VC_RL[k]);
    const int layered = ui_w(lp[1]) != 0, li = st < 0 ? -1 : st >= 4 ? 4 : st;
    if (st < 0) { for (int k = 0; k < (layered ? 5 : 1); k++) ui_visible(lp[k], 0); return; }
    const char *ap = layered ? lp[li] : path;                     // the shown widget (hover + click)
    int over = !me && ui_mouse_over(ap, 0);
    if (!layered) ui_image(path, IMG[st]);
    uint64_t w = ui_w(ap);
    if (strstr(path, ".lobbyList.")) w_pivot(w, lob_x, 50.0f);
    w_alpha(w, st == 0 ? (over ? 0.85f : 0.40f) : st >= 4 ? (over ? 1.0f : 0.75f) : 1.0f);
    ui_visible(ap, 1);
    if (layered) for (int k = 0; k < 5; k++) if (k != li) ui_visible(lp[k], 0);
    int lb = game_focused() && (GetAsyncKeyState(VK_LBUTTON) & 0x8000) != 0;
    if (over && lb && !*lb_prev && !g_rp_up) vc_mute_toggle_name(nm);     // (not through the REPORT PLAYER box, report.c)
    *lb_prev = lb;
}
static void vc_rows_tick(void) {
    static int lb_sb[8], lb_lo[8];
    static uint64_t last;
    uint64_t now = GetTickCount64();
    if (match_substate() == 6) {
        if (!hud_menu_up()) { uint8_t *lc_ = lobby_obj(); if (!(lc_ && !IsBadReadPtr(lc_ + 0x2ca4, 1) && lc_[0x2ca4])) return; }   // ESC page or the end page only
        for (int t = 0; t < 2; t++) for (int r = 0; r < 4; r++) {
            if (!g_rkb_sbw[t * 4 + r]) continue;
            char p[96]; snprintf(p, sizeof p, "anim-group.scoreboard.team%d_row%d_vcIcon", t, r);
            const char *nm = g_rkb_sbn[t * 4 + r];
            vc_row_icon(p, nm, nm[0] && mfnr_is_me(nm), &lb_sb[t * 4 + r]);
        }
        return;
    }
    if (now - last < 50) return;                                   // menus: 20 Hz is plenty for the queue rows
    last = now;
    static uint64_t miss_until; static unsigned gen = ~0u;          // (perf: a failing path walk costs ms - an old pak / a page without the rows is probed every 5 s only)
    if (gen != g_ui_gen) { gen = g_ui_gen; miss_until = 0; }
    if (now < miss_until) return;
    if (!ui_w("anim-group.lobbyPanel.lobbyList.Player0.vcIcon")) { miss_until = now + 5000; return; }
    char nm[8][48] = {{0}}; int me[8] = {0};
    int used = fr_row_names(nm, me);
    for (int r = 0; r < 8; r++) {
        char p[96]; snprintf(p, sizeof p, "anim-group.lobbyPanel.lobbyList.Player%d.vcIcon", r);
        if (!ui_w(p)) continue;
        vc_row_icon(p, r < used ? nm[r] : "", me[r], &lb_lo[r]);
    }
}
