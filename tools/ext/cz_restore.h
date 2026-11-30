// Unlock progress restore from the server (re/restore-1126/SPEC.md).
// A rename changed the seal key of t2r-customize.txt, so the seal check dropped all unlock progress. 84 renames in two days
// lost theirs. The daemon keeps the account's career counters: achievement
// counters, matches / wins, and the match history. At every game start the ext asks for them (op CZR_OP) and raises the
// faction the player plays as.
// Sums (matches, wins, flawless, counts, map wins): target = server total - what the OTHER faction already holds. A player who
// never lost anything gets about nothing new: server = wlf + scar. A player who lost both gets everything back on the side
// they play. Per-faction progress stays per faction .
// Maxima (best per match, streak): target = the server value, unless the other faction already holds it.
// A value is only ever raised, never lowered.
// Pure code: no Windows, no globals (tests/cz_restore_test.c).
#ifndef CZ_RESTORE_H
#define CZ_RESTORE_H

#define CZR_OP 0xAC             // request [64B token][u8 ver = 1] (daemon-rs picks the final pair)
#define CZR_REPLY 0xAD          // reply: UTF-8 text, "v=1" then TAB-separated lines

typedef struct {
    int ok;                     // the "v=1" line was seen
    int lines;                  // data lines understood
    uint32_t matches, wins, flawless, streak;
    uint32_t cnt[CZ_NLBL];
    uint32_t best[CZ_NLBL];
    uint32_t mw[CZ_NUMAP];
} cz_srv_t;

static uint32_t czr_num(const char *s) {
    uint64_t v = 0;
    int any = 0;
    while (*s >= '0' && *s <= '9') { v = v * 10 + (uint64_t)(*s++ - '0'); any = 1; if (v > 1000000) v = 1000000; }   // = cz_parse's cap
    return any ? (uint32_t)v : 0;
}
static int czr_map(const char *name, size_t n) {    // the server's map name (upper case) -> CZ_UMAP index, -1 unknown
    for (int m = 0; m < CZ_NUMAP; m++)
        if (strlen(CZ_UMAP_NAME[m]) == n && !memcmp(CZ_UMAP_NAME[m], name, n)) return m;
    return -1;
}
// t = the reply text (NUL-terminated). Unknown lines are skipped. Returns s->ok.
static int cz_srv_parse(cz_srv_t *s, const char *t) {
    memset(s, 0, sizeof *s);
    while (t && *t) {
        const char *e = strchr(t, '\n');
        size_t len = e ? (size_t)(e - t) : strlen(t);
        char ln[160];
        if (len < sizeof ln) {
            memcpy(ln, t, len);
            ln[len] = 0;
            if (len && ln[len - 1] == '\r') ln[--len] = 0;
            char *f1 = strchr(ln, '\t'), *f2 = f1 ? strchr(f1 + 1, '\t') : NULL;
            if (f1) *f1++ = 0;
            if (f2) *f2++ = 0;
            if (!strcmp(ln, "v=1")) s->ok = 1;
            else if (f1 && !f2) {
                uint32_t v = czr_num(f1);
                if (!strcmp(ln, "matches")) { s->matches = v; s->lines++; }
                else if (!strcmp(ln, "wins")) { s->wins = v; s->lines++; }
                else if (!strcmp(ln, "flawless")) { s->flawless = v; s->lines++; }
                else if (!strcmp(ln, "streak")) { s->streak = v; s->lines++; }
            } else if (f1 && f2) {
                uint32_t v = czr_num(f2);
                if (!strcmp(ln, "count") || !strcmp(ln, "best")) {
                    uint32_t lab = czr_num(f1);
                    if (lab > 0 && lab < CZ_NLBL && CZ_LBL_KEY[lab]) { (ln[0] == 'c' ? s->cnt : s->best)[lab] = v; s->lines++; }
                } else if (!strcmp(ln, "mapwin")) {
                    int m = czr_map(f1, strlen(f1));
                    if (m >= 0) { s->mw[m] = v; s->lines++; }
                }
            }
        }
        t = e ? e + 1 : NULL;
    }
    return s->ok;
}
static int czr_raise(uint32_t *cur, uint32_t other, uint32_t srv, int sum) {
    // a maximum the other faction already reached was earned there: it stays there (per-faction progress)
    uint32_t target = sum ? (srv > other ? srv - other : 0) : (other >= srv ? 0 : srv);
    if (target <= *cur) return 0;
    *cur = target;
    return 1;
}
// Raise faction `fac` of p from s. Returns the number of counters raised. A summary goes to log (may be NULL).
static int cz_srv_merge(cz_profile_t *p, int fac, const cz_srv_t *s, char *log, int cap) {
    if (!s->ok || fac < 0 || fac >= CZ_NFAC) return 0;
    cz_fstat_t *q = &p->fs[fac];
    const cz_fstat_t *o = &p->fs[fac ^ 1];
    int n = 0, ln = 0;
    if (log && cap > 0) log[0] = 0;
#define CZR_ST(kind, val, sum, name) \
    do { uint32_t was = q->st[kind]; if (czr_raise(&q->st[kind], o->st[kind], (val), (sum))) { n++; \
         if (log && ln < cap - 40) ln += snprintf(log + ln, (size_t)(cap - ln), " %s %u->%u", name, (unsigned)was, (unsigned)q->st[kind]); } } while (0)
    CZR_ST(CZK_MATCHES, s->matches, 1, "matches");
    CZR_ST(CZK_WINS, s->wins, 1, "wins");
    CZR_ST(CZK_FLAWLESS, s->flawless, 1, "flawless");
    CZR_ST(CZK_STREAK, s->streak, 0, "streak");
#undef CZR_ST
    int nc = 0, nb = 0, nm = 0;
    for (int i = 1; i < CZ_NLBL; i++) {
        if (!CZ_LBL_KEY[i]) continue;
        nc += czr_raise(&q->cnt[i], o->cnt[i], s->cnt[i], 1);
        nb += czr_raise(&q->best[i], o->best[i], s->best[i], 0);
    }
    for (int m = 0; m < CZ_NUMAP; m++) nm += czr_raise(&q->mw[m], o->mw[m], s->mw[m], 1);
    n += nc + nb + nm;
    if (log && ln < cap) snprintf(log + ln, (size_t)(cap - ln), " counts %d, bests %d, map wins %d", nc, nb, nm);
    return n;
}
#endif
