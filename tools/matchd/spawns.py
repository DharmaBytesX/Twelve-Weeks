"""Respawn spawner picker on the server: a port of the ext's host picker (tools/ext/t2r-ext.c spn_eval with the 2013 weights and
the exposure memory), with the world inputs reported by the clients instead of the host's own rays:

  ext -> slot 0, MSG_SRVSPN (see SRVSPN_* below)
    op 1  spawner table chunk: [1][map][n total][first][k][k x (f32 x, y, z, f32 fwd x, fwd z)]
    op 2  visibility from MY eye: [2][n][u8 Strategist level] + 4 bitmaps of (n + 7) / 8 bytes each (bit c - 1 = spawner c,
          little endian): seen now, seen from my place in 1.2/2.4 s, blocked (mine / lockbox within 10 m), bad (inside geometry)

Every number below is the ext's (same names where possible). Times are seconds (the ext uses ms ticks).
"""
import math
import random

SPN_MAX = 192           # the ext's SPN_MAX (pair-shoot: 192; maps with 55+ spawners)
SEEN_S = 2.5            # g_seen_until = now + 2500
PRED_S = 3.5
HIST_S = 12.0
VIS_OK_S = 6.0          # vis_ok: a finished test cycle within 6 s
DEATH_S = 15.0          # SPN_DEATH_MS
DEATH13_S = 40.0        # SPN13_DEATH_MS
RESV_S, RESV5_S = 3.0, 5.0
WAIT_S = 1.0            # SPN_WAIT_MS
MAGNET = 200.0          # g_spn_mag


def fall(d, mn, mx):
    t = (d - mn) / (mx - mn)
    return 1.0 - (0.0 if t < 0 else 1.0 if t > 1 else t)


def dist(a, b):
    dx, dz, dy = a[0] - b[0], a[2] - b[2], (a[1] - b[1]) * 0.5
    return math.sqrt(dx * dx + dy * dy + dz * dz)


class Track:
    """g_trk: smoothed xz velocity from the net samples (clamped to 8 m/s)."""
    __slots__ = ("p", "v", "t", "ok")

    def __init__(self):
        self.p, self.v, self.t, self.ok = (0.0, 0.0, 0.0), [0.0, 0.0], 0.0, False

    def update(self, w, now):
        if not self.ok:
            self.p, self.v, self.t, self.ok = w, [0.0, 0.0], now, True
            return
        dx, dz = w[0] - self.p[0], w[2] - self.p[2]
        if dx * dx + dz * dz < 0.0025:
            return
        dt = now - self.t
        if 0.02 < dt < 0.6:
            vx, vz = dx / dt, dz / dt
            sp = math.hypot(vx, vz)
            if sp > 8.0:
                vx, vz = vx * 8.0 / sp, vz * 8.0 / sp
            self.v = [0.5 * self.v[0] + 0.5 * vx, 0.5 * self.v[1] + 0.5 * vz]
        else:
            self.v = [0.0, 0.0]
        self.p, self.t = w, now


class SpawnPicker:
    def __init__(self, log=print, rng=None):
        self.log = log
        self.rng = rng or random.Random()
        self.spn = {}               # c (1..n) -> (x, y, z)
        self.fwd = {}               # c -> (fx, fz)
        self.n = 0
        self.spread = 0.0
        self.chunks = {}            # first -> list (while a table arrives)
        self.table_from = None
        self.seen_until = [[0.0] * (SPN_MAX + 1) for _ in range(2)]
        self.pred_until = [[0.0] * (SPN_MAX + 1) for _ in range(2)]
        self.hist_until = [[0.0] * (SPN_MAX + 1) for _ in range(2)]
        self.hist_d = [[0.0] * (SPN_MAX + 1) for _ in range(2)]
        self.vis_at = [0.0, 0.0]    # last report from a player of that team
        self.blocked = {}           # slot -> (mask, at)
        self.bad = 0
        self.strat = {}             # slot -> Strategist level
        self.deaths = []            # (pos, at, team), last 8
        self.used = [0.0] * (SPN_MAX + 1)
        self.resv = {}              # slot -> (pos, until, until5)
        self.wait = {}              # slot -> first deferral time
        self.force = set()
        self.trk = {}
        self.logged = 0

    # ---- reports from the clients
    def table_chunk(self, slot, n, first, rows):
        """rows: [(x, y, z, fx, fz)] for spawners first.. (1-based)."""
        if not 2 <= n <= SPN_MAX or first < 1:
            return
        if self.n and self.table_from is not None:
            same = all(c in self.spn and dist(self.spn[c], r[:3]) < 0.5 for c, r in zip(range(first, first + len(rows)), rows))
            if not same:
                self.log(f"spawn pick: slot {slot}'s spawner table differs from slot {self.table_from}'s - ignored")
            return
        for i, r in enumerate(rows):
            self.chunks[first + i] = r
        if all(c in self.chunks for c in range(1, n + 1)):
            for c in range(1, n + 1):
                x, y, z, fx, fz = self.chunks[c]
                self.spn[c] = (x, y, z)
                self.fwd[c] = (fx, fz)
            self.n, self.table_from = n, slot
            self.spread = max((math.hypot(self.spn[i][0] - self.spn[j][0], self.spn[i][2] - self.spn[j][2])
                               for i in range(1, n + 1) for j in range(i + 1, n + 1)), default=0.0)
            self.log(f"spawn pick: {n} spawners from slot {slot} (spread {self.spread:.0f} m)")

    def vis_report(self, slot, team, pos, seen, pred, blocked, bad, strat, now):
        if team not in (0, 1):
            return
        self.vis_at[team] = now
        for c in range(1, min(self.n, SPN_MAX) + 1):
            bit = 1 << (c - 1)
            d = dist(pos, self.spn[c]) if pos else 0.0
            if seen & bit:
                self.seen_until[team][c] = now + SEEN_S
                if self.hist_until[team][c] <= now or d < self.hist_d[team][c]:
                    self.hist_d[team][c] = d
                self.hist_until[team][c] = now + HIST_S
            if pred & bit:
                self.pred_until[team][c] = now + PRED_S
                self.hist_until[team][c] = now + HIST_S
                self.hist_d[team][c] = d
        self.blocked[slot] = (blocked, now)
        if bad and not self.bad:
            self.log(f"spawn check: slot {slot} reports bad spawners mask {bad:x}")
        self.bad |= bad
        self.strat[slot] = strat

    def note_position(self, slot, pos, now):
        self.trk.setdefault(slot, Track()).update(pos, now)

    def note_death(self, pos, team, now):
        self.deaths = (self.deaths + [(pos, now, team)])[-8:]

    # ---- the pick
    def _excluded(self, c, now):
        bit = 1 << (c - 1)
        nbad = bin(self.bad).count("1")
        if self.bad & bit and nbad * 2 <= self.n:        # ext: more than half 'bad' = rays distrusted, none excluded
            return True
        return any(m & bit for m, at in self.blocked.values() if now - at < 3.0)

    def eval(self, slot, players, team_of, now, commit):
        """players: {slot: (pos, team)} living players (fresh positions). Returns (spawner or 0, qualified)."""
        if self.n < 2:
            return 0, False
        pp, pt = [], []
        for s, (pos, t) in players.items():
            if s == slot:
                continue
            tr = self.trk.get(s)
            if tr and tr.ok:
                ahead = min(now - tr.t + 0.5, 1.4)
                pos = (pos[0] + tr.v[0] * ahead, pos[1], pos[2] + tr.v[1] * ahead)
            pp.append(pos)
            pt.append(t)
        myteam = team_of(slot)
        enemies = sum(1 for t in pt if t != myteam)
        et = myteam ^ 1
        vis_ok = now - self.vis_at[et] < VIS_OK_S if et in (0, 1) else False
        minen = max(0.3 * self.spread, 20.0)
        ecen = [0.0, 0.0, 0.0]
        for p, t in zip(pp, pt):
            if t != myteam:
                ecen = [ecen[k] + p[k] for k in range(3)]
        if enemies:
            ecen = [v / enemies for v in ecen]
        tsafe = []
        for i, p in enumerate(pp):
            de = min((dist(p, q) for q, t in zip(pp, pt) if t != myteam), default=1e9)
            tsafe.append(pt[i] == myteam and de >= 0.8 * minen)
        ally = -1
        if self.strat.get(slot, 0) >= 3:
            bd = -1.0
            for i, p in enumerate(pp):
                if pt[i] != myteam:
                    continue
                de = min((dist(p, q) for q, t in zip(pp, pt) if t != myteam), default=1e9)
                if de > bd:
                    bd, ally = de, i
        cands = []
        nq = nstrict = 0
        for c in range(1, self.n + 1):
            sp = self.spn[c]
            dall = den = 1e9
            dcen = 100.0
            mate_here, dmate_resv = False, 1e9
            for p, t in zip(pp, pt):
                d = dist(p, sp)
                if t != myteam:
                    dall, den = min(dall, d), min(den, d)
            for s, (rp, until, _u5) in self.resv.items():
                if s != slot and until > now:
                    d = dist(rp, sp)
                    if team_of(s) != myteam:
                        dall = min(dall, d)
                    else:
                        mate_here = mate_here or d < 1.5
                        dmate_resv = min(dmate_resv, d)
            if self._excluded(c, now) or dall < 12.0 or mate_here:
                continue
            if enemies:
                dcen = min(math.hypot(ecen[0] - sp[0], ecen[2] - sp[2]), 100.0)
            seen = enemies and vis_ok and self.seen_until[et][c] > now
            hot, deathpen, near_death = 60.0, 0.0, False
            for dp, at, dt_team in self.deaths:
                if now - at > 20.0:
                    continue
                d = dist(dp, sp)
                hot = min(hot, d)
                if d < 10.0 and now - at <= DEATH_S:
                    near_death = True
                if dt_team == myteam and now - at <= DEATH13_S:
                    deathpen += 15.0 * fall(d, 20.0, 60.0)
            faces = False
            fx, fz = self.fwd.get(c, (0.0, 0.0))
            if enemies and (fx or fz):
                for p, t in zip(pp, pt):
                    if t == myteam:
                        continue
                    dx, dz = p[0] - sp[0], p[2] - sp[2]
                    dl = math.hypot(dx, dz)
                    if 0.1 < dl < 40.0 and (dx * fx + dz * fz) / dl > 0.5:
                        faces = True
            sc = 2.0 * min(den, 90.0) + 0.5 * dcen + 0.5 * hot - (30.0 if seen else 0) - (6.0 if faces else 0) - deathpen - (20.0 if near_death else 0)
            if not enemies:
                sc = 150.0
            for i, p in enumerate(pp):
                if tsafe[i]:
                    sc += 7.0 * fall(dist(p, sp), 12.0, 60.0)
            for s, (rp, _until, until5) in self.resv.items():
                if s != slot and until5 > now and team_of(s) != myteam:
                    sc -= 15.0 * fall(dist(rp, sp), 10.0, 40.0)
            if ally >= 0:
                sc += 40.0 * fall(dist(pp[ally], sp), 12.0, 45.0)
            if dmate_resv < 1e8:
                sc += MAGNET * fall(dmate_resv, 4.0, 30.0)
            age = now - self.used[c]
            sc += 3.0 * (1.0 if age > 20.0 else age / 20.0)
            pred = enemies and vis_ok and self.pred_until[et][c] > now
            hist = enemies and vis_ok and self.hist_until[et][c] > now
            hd = self.hist_d[et][c] if hist else 1e9
            if hist:
                sc -= 25.0 * fall(hd, 15.0, 75.0)
            if pred:
                sc -= 12.0
            exposed = pred or (hist and hd < 55.0)
            ok = (not enemies) or (den >= minen and not seen and not near_death)
            cands.append((c, sc, den, int(ok) | (2 if ok and not exposed else 0), seen))
            nq += ok
            nstrict += ok and not exposed
        if not cands:
            return 0, nq > 0
        need = 2 if nstrict else 1 if nq else 0
        pool = [x for x in cands if not need or x[3] & need]
        best = max(x[1] for x in pool)
        pool = [x for x in pool if x[1] >= best - 4.0]
        pick = self.rng.choice(pool)
        if commit:
            c = pick[0]
            self.used[c] = now
            self.resv[slot] = (self.spn[c], now + RESV_S, now + RESV5_S)
            if self.logged < 300:
                self.logged += 1
                self.log(f"spawn pick: slot {slot} team {myteam} -> R{c} (rating {pick[1]:.0f}, nearest enemy {pick[2] if pick[2] < 1e8 else -1:.1f} m, "
                         f"LOS {'SEEN' if pick[4] else 'clear' if vis_ok else 'unknown'}, {nq} of {len(cands)} qualify, {nstrict} unexposed, enemies {enemies})")
        return pick[0], nq > 0

    def fallback(self, slot, players, team_of, count):
        """No usable table: winmm's own rule (repl PickRespawnPoint): random among the 3 spawners farthest from the nearest
        enemy; uniform 1..count without positions or enemies."""
        myteam = team_of(slot)
        enemies = [p for s, (p, t) in players.items() if s != slot and t != myteam]
        if self.n >= 2 and enemies:
            scored = sorted(((min(dist(e, self.spn[c]) for e in enemies), c) for c in range(1, self.n + 1)), reverse=True)
            return self.rng.choice(scored[:3])[1]
        n = self.n if self.n >= 2 else max(1, count)
        return self.rng.randint(1, n)
