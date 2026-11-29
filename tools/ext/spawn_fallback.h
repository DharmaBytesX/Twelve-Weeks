// Respawn fallback (spn_eval in t2r-ext.c): when no spawner passes the hard rules (enemy distance, not seen, no fresh death), the respawn
// is deferred for SPN_WAIT_MS and then one spawner must be taken anyway. That pick used the normal rating (teammate pull up to +200,
// Strategist III +150, wave-mate magnet) and the random draw among the best 30 rating points, so a point 12-17 m from an enemy, or one an
// enemy saw, was often taken while a farther unseen one was free (reports 23 of 45 logged fallback picks). Here safety alone decides:
// enemy distance (capped at the safe distance) minus penalties for being seen now, exposed (seen in the last 12 s or from where an enemy
// will be) and a fresh death nearby. The rating only breaks ties within 1 m. Pure C, no engine calls: tools/tests/spawn_fallback_harness.c.
#ifndef SPAWN_FALLBACK_H
#define SPAWN_FALLBACK_H

#define SPF_SEEN_M 10.0f       // seen by a living enemy right now
#define SPF_EXPOSED_M 5.0f     // seen in the last 12 s, or from an enemy's predicted place
#define SPF_DEATH_M 10.0f      // a player died within 10 m in the last 15 s
#define SPF_TIE_M 1.0f

typedef struct {
    float den;        // nearest enemy (living or fresh enemy spawn), m
    float score;      // the normal rating (tie-break only)
    int seen;
    int exposed;
    int near_death;
} spf_cand;

static float spf_safety(const spf_cand *c, float cap) {
    float d = c->den > cap ? cap : c->den;
    return d - (c->seen ? SPF_SEEN_M : 0.0f) - (c->exposed ? SPF_EXPOSED_M : 0.0f) - (c->near_death ? SPF_DEATH_M : 0.0f);
}

// index of the safest candidate (-1 when n < 1)
static int spf_pick(const spf_cand *c, int n, float cap) {
    if (n < 1) return -1;
    float top = spf_safety(&c[0], cap);
    for (int i = 1; i < n; i++) { float s = spf_safety(&c[i], cap); if (s > top) top = s; }
    int bi = -1;
    for (int i = 0; i < n; i++)
        if (spf_safety(&c[i], cap) >= top - SPF_TIE_M && (bi < 0 || c[i].score > c[bi].score)) bi = i;
    return bi;
}

#endif
