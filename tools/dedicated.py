"""Dedicated match servers (tools/matchd) seen from the daemon: region links, region pick, client capability + ping reports.

A dedicated match puts SERVER (hostmig.placeholder(0), a gone slot) at players[0]: the daemon's slot = list index rule stays,
every player gets a slot >= 1 (winmm role 2, a plain client) and the 0x04 record points the game at the chosen matchd.

Switch T2R_DEDICATED: 0 off (default: player hosts as before), 1 when every player's ext reported the capability (op 0xC4) and a
region is up, 2 test: every match that fits (<= 7 players) whenever a region is up.
Regions T2R_REGIONS="EU=203.0.113.10:7001:7003,USW=198.51.100.20:7001:7003" (name=ip:udp port:control port), secret
T2R_MATCHD_SECRET. Region pick: the region with the lowest worst-player RTT; a region
without a fresh health pong is not used; unknown pings do not veto; tie -> the first listed.

Ext op 0xC4 (client -> daemon): [64 B token][u8 flags: bit0 can play a dedicated match][u8 n][n x (u8 region index, u16 RTT ms,
0xFFFF = no answer)]. Reply 0xC5: [u8 n][n x ([u8 iplen][ip][u16 udp port])] (the regions to ping, in index order).
"""
import json
import os
import random
import socket
import struct
import threading
import time

import hostmig

SERVER = hostmig.placeholder(0)
MAX_PLAYERS = 7                      # slot 0 is the server, the engine has 8 slots
OP_CAPS, OP_CAPS_REPLY = 0xC4, 0xC5
CAP_DEDICATED = 1
CAPS_FRESH_S = 180.0
HEALTH_PING_S, HEALTH_DEAD_S = 2.0, 7.0
RESYNC_S = 30.0                      # an unchanged match is sent again this often


def parse_regions(spec):
    out = []
    for part in (spec or "").split(","):
        part = part.strip()
        if not part or "=" not in part:
            continue
        name, addr = part.split("=", 1)
        bits = addr.split(":")
        ip, udp = bits[0], int(bits[1]) if len(bits) > 1 else 7001
        ctl = int(bits[2]) if len(bits) > 2 else 7003
        out.append(Region(name.strip(), ip, udp, ctl))
    return out


class Region:
    def __init__(self, name, ip, udp, ctl):
        self.name, self.ip, self.udp, self.ctl = name, ip, udp, ctl
        self.sock = None
        self.lock = threading.Lock()
        self.last_pong = 0.0
        self.rtt_ms = None
        self.on_event = None
        self.log = print

    def healthy(self, now=None):
        return (now or time.time()) - self.last_pong < HEALTH_DEAD_S

    def send(self, obj):
        with self.lock:
            s = self.sock
            if not s:
                return False
            try:
                s.sendall((json.dumps(obj) + "\n").encode())
                return True
            except OSError:
                self.sock = None
                return False

    def run(self, secret, stop):
        """Link thread: connect, auth, read events, ping every 2 s; reconnect after a loss."""
        while not stop.is_set():
            try:
                s = socket.create_connection((self.ip, self.ctl), timeout=5)
                s.settimeout(1.0)
                s.sendall((json.dumps({"auth": secret}) + "\n").encode())
                with self.lock:
                    self.sock = s
                self.log("DEDICATED link up", self.name, f"{self.ip}:{self.ctl}")
                buf, last_ping = b"", 0.0
                while not stop.is_set():
                    now = time.time()
                    if now - last_ping >= HEALTH_PING_S:
                        last_ping = now
                        if not self.send({"op": "ping", "t": now}):
                            break
                    try:
                        chunk = s.recv(65536)
                    except socket.timeout:
                        continue
                    if not chunk:
                        break
                    buf += chunk
                    while b"\n" in buf:
                        line, buf = buf.split(b"\n", 1)
                        try:
                            ev = json.loads(line)
                        except ValueError:
                            continue
                        if ev.get("ev") == "pong":
                            self.last_pong = time.time()
                            try:
                                self.rtt_ms = (self.last_pong - float(ev.get("t"))) * 1000.0
                            except (TypeError, ValueError):
                                pass
                        elif self.on_event:
                            self.on_event(self, ev)
            except OSError as e:
                self.log("DEDICATED link", self.name, "down:", repr(e))
            with self.lock:
                if self.sock:
                    try:
                        self.sock.close()
                    except OSError:
                        pass
                self.sock = None
            stop.wait(3.0)


class Dedicated:
    def __init__(self, mode=None, regions=None, secret=None, log=print, clock=time.time):
        self.mode = int(os.environ.get("T2R_DEDICATED", "0") if mode is None else mode)
        self.regions = parse_regions(os.environ.get("T2R_REGIONS", "")) if regions is None else regions
        self.secret = os.environ.get("T2R_MATCHD_SECRET", "") if secret is None else secret
        self.log, self.clock = log, clock
        self.caps = {}          # token -> (flags, {region index: ms}, at)
        self.by_sid = {}        # sid -> region name
        self.sent = {}          # sid -> last create payload (json) sent
        self.gen = {}           # sid -> generation of the match formed under it (a new one per assign)
        self.ended = set()
        self.on_result = None   # (sid, winner, info)
        self.on_closed = None
        self.lock = threading.Lock()
        self.stop = threading.Event()
        for r in self.regions:
            r.log = log
            r.on_event = self._event

    @property
    def enabled(self):
        return self.mode in (1, 2) and bool(self.regions)

    def start_links(self):
        if not self.enabled:
            return
        if not self.secret:
            self.log("DEDICATED off: T2R_MATCHD_SECRET is not set")
            self.mode = 0
            return
        for r in self.regions:
            threading.Thread(target=r.run, args=(self.secret, self.stop), daemon=True, name="matchd-" + r.name).start()
        self.log("DEDICATED mode", self.mode, "regions", ", ".join(f"{r.name}={r.ip}:{r.udp}" for r in self.regions))

    # ---------------------------------------------------------------- client reports (op 0xC4)
    def caps_report(self, token, payload):
        """payload after the token. Returns the 0xC5 reply payload."""
        if len(payload) >= 2:
            flags, n = payload[0], payload[1]
            pings = {}
            for i in range(n):
                o = 2 + 3 * i
                if o + 3 > len(payload):
                    break
                ri, ms = payload[o], struct.unpack_from("<H", payload, o + 1)[0]
                if ri < len(self.regions) and ms != 0xFFFF:
                    pings[ri] = ms
            with self.lock:
                self.caps[token] = (flags, pings, self.clock())
        return self.region_list()

    def region_list(self):
        out = bytes([len(self.regions)])
        for r in self.regions:
            ip = r.ip.encode()
            out += bytes([len(ip)]) + ip + struct.pack("<H", r.udp)
        return out

    # ---------------------------------------------------------------- match formation
    def pick_region(self, players):
        """-> Region or None: lowest worst-player RTT among the healthy regions (unknown pings ignored)."""
        now = self.clock()
        best, best_cost = None, None
        with self.lock:
            caps = {t: self.caps.get(t) for t in players}
        for i, r in enumerate(self.regions):
            if not r.healthy():
                continue
            known = [c[1][i] for c in caps.values() if c and now - c[2] < CAPS_FRESH_S and i in c[1]]
            cost = max(known) if known else 0
            if best is None or cost < best_cost:
                best, best_cost = r, cost
        return best

    def wants(self, players):
        """-> Region for a dedicated match of these players, or None (player host as before)."""
        if not self.enabled or not players or len(players) > MAX_PLAYERS:
            return None
        if self.mode == 1:
            now = self.clock()
            with self.lock:
                if not all(t in self.caps and self.caps[t][0] & CAP_DEDICATED and now - self.caps[t][2] < CAPS_FRESH_S for t in players):
                    return None
        return self.pick_region(players)

    def assign(self, sid, region):
        # gen: the sid is a hash of the player list (daemon match_sid), so the same lineup queuing again gets the same sid;
        # a fresh gen per formed match tells matchd it is a new match, not an update of the old one still held there
        with self.lock:
            self.by_sid[sid] = region.name
            self.gen[sid] = random.getrandbits(32)
            self.sent.pop(sid, None)
            self.ended.discard(sid)

    def region_of(self, sid):
        with self.lock:
            name = self.by_sid.get(sid)
        return next((r for r in self.regions if r.name == name), None) if name else None

    def is_dedicated(self, players):
        return bool(players) and players[0] == SERVER

    # ---------------------------------------------------------------- matchd control
    def sync(self, sid, roster, map_idx, spawns, mode=""):
        """create / update the match on its matchd (idempotent; only changes are sent)."""
        r = self.region_of(sid)
        if not r:
            return False
        with self.lock:
            gen = self.gen.get(sid, 0)
        req = {"op": "create", "sid": sid, "gen": gen, "roster": {str(k): v for k, v in sorted(roster.items())}, "map": map_idx,
               "spawns": spawns, "mode": mode}
        key = json.dumps(req, sort_keys=True)
        now = self.clock()
        with self.lock:
            last = self.sent.get(sid)
            if last and last[0] == key and now - last[1] < RESYNC_S:
                return True
            quiet = bool(last and last[0] == key)        # an unchanged refresh (keeps the matchd's empty-match timer fresh): not logged
        ok = r.send(req)
        if ok:
            with self.lock:
                self.sent[sid] = (key, now)
            if not quiet:
                    self.log("DEDICATED sync", f"{sid:08x}", r.name, "map", map_idx, "mode", mode or "-", "roster",
                         {k: (v.get("name"), v.get("team")) for k, v in roster.items()})
        return ok

    def end(self, sid, winner, why):
        r = self.region_of(sid)
        with self.lock:
            if sid in self.ended:
                return
            self.ended.add(sid)
        if r:
            r.send({"op": "end", "sid": sid, "winner": winner, "why": why})

    def forget(self, sid):
        r = self.region_of(sid)
        if r:
            r.send({"op": "close", "sid": sid})
        with self.lock:
            self.by_sid.pop(sid, None)
            self.gen.pop(sid, None)
            self.sent.pop(sid, None)
            self.ended.discard(sid)

    def _event(self, region, ev):
        kind = ev.get("ev")
        if kind in ("result", "closed"):
            with self.lock:
                cur = self.gen.get(int(ev.get("sid", 0)))
            if cur is not None and "gen" in ev and int(ev["gen"]) != cur:
                self.log("DEDICATED", region.name, "ignored", kind, "of an older match under sid %08x" % int(ev["sid"]))
                return
        if kind == "result" and self.on_result:
            self.on_result(int(ev["sid"]), int(ev["winner"]), ev.get("info") or {})
        elif kind == "closed":
            with self.lock:
                self.sent.pop(int(ev["sid"]), None)          # a live match is created again by the next sync (daemon dedicated_loop)
            if self.on_closed:
                self.on_closed(int(ev["sid"]), ev.get("why"))
        elif kind == "error":
            self.log("DEDICATED", region.name, "error:", ev.get("why"))
