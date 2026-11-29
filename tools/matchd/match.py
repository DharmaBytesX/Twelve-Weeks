"""One dedicated match: the winmm host (slot 0) without a game.

Session = winmm's host side (Hello/Welcome/Roster/Goodbye, timeouts, star relay of State, events and AnimCmd). Rules = winmm's
match authority + respawn grant (FUN_180034050, FUN_1800334d0, FUN_180061ea0: 900 s, 20 lives, sync every 1 s, elimination held
0.5 s, grant cooldown 2.5 s) + the ext's host additions (spawn picker, time-out tie-break, loot authority).

The match knows nothing about sockets: it gets (slot, packet bytes, now) and calls send(slot, packet bytes).
"""
import random
import struct

from . import wire as W
from .channel import EventChannel
from .loot import Loot
from .spawns import SpawnPicker

MATCH_SECONDS = 900.0
START_LIVES = 20
SYNC_S = 1.0
ELIM_CONFIRM_S = 0.5
GRANT_COOLDOWN_S = 2.5
RESPAWN_GRACE_S = 3.0
ALIVE_STALE_S = 3.0
PEER_TIMEOUT_S = 5.0          # kNetTimeoutSeconds
OWN_STATE_S = 1.0 / 30        # slot 0's State (the event carrier) at least this often per peer
RESYNC_AT = (0.7, 3.5)        # peerresync.h RS_DELAY_MS
INT_LIVES_FLOOR, INT_LIVES_ADD = 5, 10    # interrogation.c
MSG_SRVSPN = 0xA1             # ext -> slot 0 spawn reports (spawns.py)


class Peer:
    __slots__ = ("slot", "chan", "last_recv", "last_own", "name", "look", "fixed", "seq", "state_at", "pos", "hp", "resync")

    def __init__(self, slot, name, look, now):
        self.slot, self.name, self.look = slot, name, look
        self.chan = EventChannel()
        self.last_recv = now
        self.last_own = 0.0
        self.fixed = None
        self.seq = 0
        self.state_at = 0.0
        self.pos = None
        self.hp = 100.0
        self.resync = [now + d for d in RESYNC_AT]


class SlotState:
    __slots__ = ("dead", "grace", "cooldown")

    def __init__(self):
        self.dead, self.grace, self.cooldown = False, 0.0, 0.0


class Match:
    def __init__(self, sid, roster, send, log=print, map_idx=0, spawns=8, mode="", duration=MATCH_SECONDS, lives=START_LIVES,
                 itemspots=None, rng=None, on_result=None):
        """roster: {slot: {"name", "team"}} from the daemon (slots 1..7). send(slot, data). on_result(winner 0/1/2, info)."""
        self.sid, self.send_raw, self.log = sid, send, log
        self.roster = {int(s): dict(v) for s, v in roster.items() if 1 <= int(s) < W.MAX_SLOTS}
        self.map_idx, self.spawn_count, self.mode = map_idx, spawns, mode
        self.duration, self.start_lives = float(duration), int(lives)
        self.rng = rng or random.Random()
        self.on_result = on_result
        self.peers = {}
        self.ss = {s: SlotState() for s in range(W.MAX_SLOTS)}
        self.seq = 0
        self.running = self.expired = False
        self.remaining = self.duration
        self.lives = [self.start_lives, self.start_lives]
        self.sync_acc = 0.0
        self.elim = [0.0, 0.0]
        self.over = None             # winner once the match ended
        self.ended_at = None
        self.last_tick = None
        self.picker = SpawnPicker(log=self._log, rng=self.rng)
        self.loot = Loot(self.send_event, self.rng, (itemspots or {}).get(map_idx, []), log=self._log)
        self.stats = {"in": 0, "out": 0, "grants": 0, "deaths": 0, "relayed_events": 0}

    def _log(self, *a):
        self.log(f"[{self.sid:08x}]", *a)

    # ---------------------------------------------------------------- helpers
    def team_of(self, slot):
        r = self.roster.get(slot)
        return int(r["team"]) & 1 if r and r.get("team") is not None else slot & 1

    def _send(self, slot, data):
        self.stats["out"] += 1
        self.send_raw(slot, data)

    def _packet(self, ptype, sender, seq, body):
        return W.header(ptype, sender, seq) + body

    def _roster_players(self):
        return {s: (p.name, p.look, self.team_of(s)) for s, p in self.peers.items()}

    def broadcast_roster(self):
        for s in self.peers:
            self._send(s, self._packet(W.ROSTER, W.SERVER_SLOT, 0, W.build_roster(0xFF, self._roster_players())))

    def send_event(self, etype, data, target=W.BROADCAST, now=None):
        """An event from slot 0 (the host's SendEvent): queued on each matching peer's channel, carried by our next State."""
        now = self.last_tick if now is None else now
        for s, p in self.peers.items():
            if target == W.BROADCAST or target == s:
                p.chan.queue(etype, W.SERVER_SLOT, target, data, now or 0.0)

    def _flush(self, now, force=False):
        for s, p in self.peers.items():
            if force or p.chan.due(now) or now - p.last_own >= OWN_STATE_S:
                blk = p.chan.write_block(now)
                self.seq += 1
                p.last_own = now
                self._send(s, self._packet(W.STATE, W.SERVER_SLOT, self.seq, W.server_state(blk)))

    # ---------------------------------------------------------------- packets
    def on_packet(self, slot, data, now):
        """A datagram from relay slot `slot` (the relay checked the address binding)."""
        self.stats["in"] += 1
        h = W.parse_header(data)
        if not h:
            return
        ver, ptype, sender, seq = h
        body = memoryview(data)[W.HDR_LEN:]
        if ptype == W.HELLO:
            self._hello(slot, ver, bytes(body), now)
            return
        p = self.peers.get(slot)
        if not p or sender != slot:
            return
        p.last_recv = now
        if ptype == W.STATE:
            self._state(p, seq, bytes(body), now)
        elif ptype == W.ANIMCMD:
            for s in self.peers:
                if s != slot:
                    self._send(s, data)
        elif ptype == W.GOODBYE:
            self._drop(slot, "goodbye", now)

    def _hello(self, slot, ver, body, now):
        p = self.peers.get(slot)
        if p:
            p.last_recv = now
            self._send(slot, self._packet(W.WELCOME, W.SERVER_SLOT, 0, W.build_roster(slot, self._roster_players())))
            return
        if ver != W.PROTO_VERSION:
            self._send(slot, self._packet(W.REJECT, W.SERVER_SLOT, 0, struct.pack("<BH", W.REJECT_VERSION, W.PROTO_VERSION)))
            self._log(f"slot {slot} rejected: protocol {ver} != {W.PROTO_VERSION}")
            return
        if slot not in self.roster:
            self._send(slot, self._packet(W.REJECT, W.SERVER_SLOT, 0, struct.pack("<BH", W.REJECT_FULL, W.PROTO_VERSION)))
            self._log(f"slot {slot} rejected: not in the match roster")
            return
        name, look = W.parse_hello(body)
        p = Peer(slot, self.roster[slot].get("name") or name or f"Player {slot + 1}", look, now)
        self.peers[slot] = p
        self.ss[slot] = SlotState()
        self._log(f"slot {slot} '{p.name}' joined (team {self.team_of(slot)}, look '{look}'), {len(self.peers)} connected")
        self._send(slot, self._packet(W.WELCOME, W.SERVER_SLOT, 0, W.build_roster(slot, self._roster_players())))
        self.broadcast_roster()

    def _drop(self, slot, why, now):
        if self.peers.pop(slot, None):
            self._log(f"slot {slot} dropped ({why}), {len(self.peers)} connected")
            self.broadcast_roster()

    def _state(self, p, seq, body, now):
        info = W.state_info(body)
        if not info:
            return
        p.fixed = W.state_strip_events(body)
        p.seq, p.state_at = seq, now
        p.pos, p.hp = info[0], info[1]
        self.picker.note_position(p.slot, p.pos, now)
        out = self._packet(W.STATE, p.slot, seq, p.fixed)
        for s in self.peers:
            if s != p.slot:
                self._send(s, out)
        evb = W.state_events(body)
        if evb:
            for etype, sender, target, data in p.chan.read_block(evb):
                k = f"{etype:02x}>{target:02x}" + ("" if sender == p.slot else f" from {sender}")
                ev = self.stats.setdefault("ev", {})
                if k not in ev:
                    self._log(f"event seen: type 0x{etype:02x} sender {sender} target {target} ({len(data)} B) on slot {p.slot}'s link")
                ev[k] = ev.get(k, 0) + 1
                if sender != p.slot:
                    continue
                if target in (W.BROADCAST, W.SERVER_SLOT):
                    self.on_event(p, etype, target, data, now)
                if target == W.SERVER_SLOT:
                    continue
                for s, q in self.peers.items():
                    if s != p.slot and (target == W.BROADCAST or target == s):
                        q.chan.queue(etype, sender, target, data, now)
                        self.stats["relayed_events"] += 1
            self._flush(now)

    # ---------------------------------------------------------------- events for the host
    def on_event(self, p, etype, target, data, now):
        s = p.slot
        if etype == W.EV_RESPAWN_REQ:
            self.request_respawn(s, now)
        elif etype == W.EV_DEATH and len(data) >= W.DEATH.size:
            _w, _hs, victim, killer = W.DEATH.unpack_from(data)
            if victim == s:
                self.ss[s].dead = True
                self.stats["deaths"] += 1
                if p.pos:
                    self.picker.note_death(p.pos, self.team_of(s), now)
                self._log(f"death: slot {s} (killer {killer if killer != 0xFF else '-'}), lives {self.lives}")
        elif etype == W.EV_PING and len(data) >= W.PING.size:
            ms, host_ping, reply = W.PING.unpack_from(data)
            if not reply:
                self.send_event(W.EV_PING, W.PING.pack(ms, host_ping, 1), s, now)
        elif etype == MSG_SRVSPN:
            self._spawn_report(s, data, now)
        elif etype in (0x66, 0x67, 0x68):
            self.loot.on_event(etype, s, data, now, self._near)

    def _near(self, slot, at, maxxz, maxy):
        p = self.peers.get(slot)
        if not p or not p.pos:
            return True
        dx, dz = p.pos[0] - at[0], p.pos[2] - at[2]
        return dx * dx + dz * dz <= maxxz * maxxz and abs(p.pos[1] - at[1]) <= maxy

    def _spawn_report(self, slot, d, now):
        if len(d) >= 5 and d[0] == 1:
            _map, n, first, k = d[1], d[2], d[3], d[4]
            rows = [struct.unpack_from("<5f", d, 5 + 20 * i) for i in range(k) if 5 + 20 * (i + 1) <= len(d)]
            self.picker.table_chunk(slot, n, first, rows)
        elif len(d) >= 3 and d[0] == 2:
            n, strat = d[1], d[2]
            nb = (n + 7) // 8
            if not nb or len(d) < 3 + 4 * nb:
                return
            seen, pred, blocked, bad = (int.from_bytes(d[3 + i * nb:3 + (i + 1) * nb], "little") for i in range(4))
            p = self.peers.get(slot)
            self.picker.vis_report(slot, self.team_of(slot), p.pos if p else None, seen, pred, blocked, bad, strat, now)

    # ---------------------------------------------------------------- rules
    def alive(self, s):
        p = self.peers.get(s)
        if not p:
            return False
        st = self.ss[s]
        if not p.fixed or now_minus(self.last_tick, p.state_at) > ALIVE_STALE_S:
            return True
        if p.hp > 0.0:
            st.grace = 0.0
            return True
        return st.grace > 0.0

    def _living(self):
        return {s: (p.pos, self.team_of(s)) for s, p in self.peers.items() if p.pos and not self.ss[s].dead and p.hp > 0}

    def request_respawn(self, s, now, forced=False):
        st = self.ss.get(s)
        if s not in self.peers or st is None or self.over is not None:
            return
        if st.cooldown > 0.0:
            return
        team = self.team_of(s)
        charge = st.dead
        if charge and self.lives[team] <= 0:
            self._log(f"respawn: slot {s} denied (team {team} out of lives)")
            return
        if self.picker.n >= 2:
            pick, qual = self.picker.eval(s, self._living(), self.team_of, now, commit=False)
            if not qual and not forced:
                w = self.picker.wait.setdefault(s, now)
                if now - w < 1.0:
                    return                       # deferred: tick() forces it after 1 s (SPN_WAIT_MS)
            pick, _q = self.picker.eval(s, self._living(), self.team_of, now, commit=True)
        else:
            pick = 0
        self.picker.wait.pop(s, None)
        if not pick:
            pick = self.picker.fallback(s, self._living(), self.team_of, self.spawn_count)
        sid = W.fnv64(f"to1-spawn-point-{pick}")
        st.cooldown = GRANT_COOLDOWN_S
        self.send_event(W.EV_RESPAWN_GRANT, W.GRANT.pack(sid, s, 1 if team == 1 else 0), W.BROADCAST, now)
        if charge:
            st.dead = False
            self.lives[team] = max(0, self.lives[team] - 1)
        st.grace = RESPAWN_GRACE_S
        self.stats["grants"] += 1
        self._log(f"respawn: grant slot {s} -> R{pick}{'' if charge else ' (no recorded death: no charge)'}, lives {self.lives}")
        self._flush(now)

    def _side_eliminated(self, team):
        if not self.running or self.lives[team] > 0:
            return False
        on = [s for s in self.peers if self.team_of(s) == team]
        return bool(on) and not any(self.alive(s) for s in on)

    def _tiebreak(self):
        dead = [0, 0]
        for s in self.peers:
            st = self.ss[s]
            p = self.peers[s]
            if st.dead or (p.fixed and p.hp <= 0 and st.grace <= 0):
                dead[self.team_of(s)] += 1
        r = 2 if dead[0] == dead[1] else 0 if dead[0] < dead[1] else 1
        self._log(f"match end: reinforcements equal - dead right now team0 {dead[0]} team1 {dead[1]} -> {('team 0 wins', 'team 1 wins', 'DRAW')[r]}")
        return r

    def end(self, winner, why, now):
        if self.over is not None:
            return
        self.over, self.ended_at, self.running = winner, now, False
        self.send_event(W.EV_MATCH_OVER, struct.pack("<b", winner), W.BROADCAST, now)
        self._flush(now, force=True)
        self._log(f"MATCH OVER ({why}): winner {winner}, lives {self.lives}, {self.stats}")
        if self.on_result:
            self.on_result(winner, {"why": why, "lives": list(self.lives), "remaining": round(self.remaining, 1)})

    def tick(self, now):
        dt = 0.0 if self.last_tick is None else max(0.0, min(now - self.last_tick, 0.5))
        self.last_tick = now
        for s in list(self.peers):
            if now - self.peers[s].last_recv > PEER_TIMEOUT_S:
                self._drop(s, f"silent {PEER_TIMEOUT_S:.0f} s", now)
        for st in self.ss.values():
            st.grace = max(0.0, st.grace - dt)
            st.cooldown = max(0.0, st.cooldown - dt)
        if self.over is None and self.peers:
            if not self.running and not self.expired:
                self.running, self.remaining, self.sync_acc = True, self.duration, SYNC_S
                self.loot.start(now)
                self._log(f"match live: {self.duration:.0f} s, lives {self.lives}, map {self.map_idx}, mode '{self.mode}'")
            if self.running:
                self.remaining = max(0.0, self.remaining - dt)
                if self.remaining <= 0.0:
                    self.expired = True
            if self.mode == "interrogation" and min(self.lives) < INT_LIVES_FLOOR:
                self.lives = [v + INT_LIVES_ADD for v in self.lives]
                self._log(f"interrogation: team lives topped up -> {self.lives}")
            self.sync_acc += dt
            if self.sync_acc >= SYNC_S:
                self.sync_acc -= SYNC_S
                self.send_event(W.EV_TIMER_SYNC, W.TIMER_SYNC.pack(1 if self.running else 0, self.remaining, self.duration,
                                                                   min(self.lives[0], 255), min(self.lives[1], 255)), W.BROADCAST, now)
            for s in list(self.picker.wait):
                if now - self.picker.wait[s] >= 1.0:
                    self._log(f"spawn pick: slot {s} wait cap reached, forcing the respawn")
                    self.request_respawn(s, now, forced=True)
                    self.picker.wait.pop(s, None)
            for t in (0, 1):
                self.elim[t] = self.elim[t] + dt if self._side_eliminated(t) else 0.0
            e0, e1 = self.elim[0] >= ELIM_CONFIRM_S, self.elim[1] >= ELIM_CONFIRM_S
            if self.expired or e0 or e1:
                if e0 != e1:
                    w = 1 if e0 else 0
                elif self.lives[0] != self.lives[1]:
                    w = 0 if self.lives[0] > self.lives[1] else 1
                else:
                    w = self._tiebreak()
                self.end(w, "time up" if self.expired and not (e0 or e1) else "elimination", now)
        for s, p in self.peers.items():
            for i, at in enumerate(p.resync):
                if at and now >= at:
                    p.resync[i] = 0
                    if self.running:
                        self.loot.resync(s, now)
        self.loot.tick(now)
        self._flush(now)

    def last_recv_any(self):
        self._last_any = max([getattr(self, "_last_any", 0.0)] + [p.last_recv for p in self.peers.values()])
        return self._last_any

    def status(self):
        return {"sid": f"{self.sid:08x}", "players": {s: p.name for s, p in self.peers.items()}, "running": self.running,
                "remaining": round(self.remaining, 1), "lives": list(self.lives), "over": self.over, "stats": dict(self.stats)}


def now_minus(now, then):
    return (now or 0.0) - (then or 0.0)
