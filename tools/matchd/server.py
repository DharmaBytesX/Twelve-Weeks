"""matchd: the dedicated match server process (one per region box).

  UDP  (T2R_MATCHD_UDP, default 7001): the gameplay relay framing the game already speaks to the daemon relay / Steam helper:
       [00][u32 sid][u8 slot] HELLO -> [01]; [02][u32 sid][u8 src][u8 dst][payload] DATA; [03][4 B nonce] PING -> [04][nonce].
       Every DATA must go to dst 0 (the server); the server answers with src 0.
  TCP  (T2R_MATCHD_CTL, default 7003): control link from the daemon, one JSON object per line. First line {"auth": secret}.
       daemon -> matchd: {"op": "create", "sid", "gen", "roster": {slot: {"name", "team"}}, "map", "spawns", "mode", "duration", "lives"}
                         {"op": "roster", "sid", "roster"} | {"op": "end", "sid", "winner"} | {"op": "close", "sid"}
                         {"op": "ping", "t"} | {"op": "status"}
       matchd -> daemon: {"ev": "result", "sid", "gen", "winner", "info"} | {"ev": "closed", "sid", "gen", "why"} | {"ev": "pong", "t", "matches"}
                         {"ev": "status", "matches": [...]}
       Results wait for a daemon link (kept until one is connected and has read them).

Run: python -m matchd.server  (from tools/), env T2R_MATCHD_SECRET required.
"""
import asyncio
import hmac
import json
import os
import random
import socket
import struct
import sys
import time

if __package__ in (None, ""):
    sys.path.insert(0, os.path.dirname(os.path.dirname(os.path.abspath(__file__))))
    __package__ = "matchd"

from .match import Match  # noqa: E402
from .loot import load_itemspots  # noqa: E402

TICK_HZ = 60
REBIND_S = 5.0
CLOSE_AFTER_OVER_S = 20.0
CLOSE_EMPTY_S = 240.0            # since the last create / update from the daemon (vote + countdown + level load can take > 90 s)
PING_PPS = 50                   # per source address


def log(*a):
    print(time.strftime("%H:%M:%S"), *a, flush=True)


class Server:
    def __init__(self, secret, itemspots=None, clock=time.monotonic, rng=None, logf=log):
        self.secret = secret
        self.clock = clock
        self.rng = rng or random.Random()
        self.log = logf
        self.itemspots = itemspots or {}
        self.matches = {}          # sid -> Match
        self.created = {}          # sid -> created at
        self.gen = {}              # sid -> the daemon's generation of the match (the sid alone repeats for the same lineup)
        self.addr = {}             # (sid, slot) -> addr
        self.addr_ts = {}
        self.transport = None
        self.links = set()         # control writers
        self.outbox = []           # events waiting for a daemon link
        self.ping_budget = {}
        self.counters = {"udp_in": 0, "udp_out": 0, "bad": 0, "refused": 0}

    # ---------------------------------------------------------------- UDP
    def datagram(self, data, addr):
        now = self.clock()
        self.counters["udp_in"] += 1
        if not data:
            return
        op = data[0]
        if op == 0x03 and len(data) >= 5:
            b = self.ping_budget.get(addr[0])
            if not b or now - b[0] >= 1.0:
                b = [now, 0]
                self.ping_budget[addr[0]] = b
            b[1] += 1
            if b[1] <= PING_PPS:
                self._sendto(b"\x04" + data[1:5], addr)
            return
        if op == 0x00 and len(data) >= 6:
            sid, slot = struct.unpack_from("<I", data, 1)[0], data[5]
            m = self.matches.get(sid)
            if not m or slot not in m.roster:
                self.counters["refused"] += 1
                return
            cur = self.addr.get((sid, slot))
            if cur != addr:
                self.log(f"[{sid:08x}] relay hello slot {slot} from {addr[0]}:{addr[1]}{' (rebind)' if cur else ''}")
            self.addr[(sid, slot)] = addr
            self.addr_ts[(sid, slot)] = now
            self._sendto(b"\x01", addr)
            return
        if op == 0x02 and len(data) >= 7:
            sid = struct.unpack_from("<I", data, 1)[0]
            src, dst = data[5], data[6]
            m = self.matches.get(sid)
            if not m or src not in m.roster or dst != 0:
                self.counters["refused"] += 1
                return
            cur = self.addr.get((sid, src))
            if cur != addr:
                if cur is not None and now - self.addr_ts.get((sid, src), 0) < REBIND_S:
                    self.counters["refused"] += 1
                    return
                self.addr[(sid, src)] = addr
            self.addr_ts[(sid, src)] = now
            m.on_packet(src, data[7:], now)
            return
        self.counters["bad"] += 1

    def _sendto(self, data, addr):
        if self.transport:
            self.counters["udp_out"] += 1
            self.transport.sendto(data, addr)

    def send_slot(self, sid, slot, payload):
        a = self.addr.get((sid, slot))
        if a:
            self._sendto(b"\x02" + struct.pack("<I", sid) + bytes([0, slot]) + payload, a)

    # ---------------------------------------------------------------- control
    def control(self, req):
        """One control request -> reply dict (or None)."""
        op = req.get("op")
        now = self.clock()
        if op == "create":
            sid = int(req["sid"]) & 0xFFFFFFFF
            roster = {int(k): v for k, v in req.get("roster", {}).items()}
            gen = int(req.get("gen", 0))
            if sid in self.matches and self.gen.get(sid, 0) != gen:     # same sid (a hash of the lineup), new match: drop the old one
                self.log(f"[{sid:08x}] new match generation {gen:08x} (was {self.gen.get(sid, 0):08x}) - the old match is dropped")
                self._close(sid, "replaced by a new match")
            if sid in self.matches:                     # the daemon re-syncs: vote winner map, mode at the start, JIP / team moves
                m = self.matches[sid]
                changed = m.roster != roster
                m.roster = {s: v for s, v in roster.items() if 1 <= s < 8}
                if "map" in req and int(req["map"]) != m.map_idx and not m.running:
                    m.map_idx = int(req["map"])
                    m.loot.spots = self.itemspots.get(m.map_idx, [])
                    m.loot.isp = [dict(rolls=0, held=False, due=0.0, win_roll=-1, win_slot=-1) for _ in m.loot.spots]
                m.spawn_count = int(req.get("spawns", m.spawn_count))
                m.mode = str(req.get("mode", m.mode)) or m.mode
                self.created[sid] = now                 # (the empty-match timer counts from the daemon's latest word)
                if changed:
                    m.broadcast_roster()
                self.log(f"[{sid:08x}] updated: map {m.map_idx}, mode '{m.mode}', roster " +
                         ", ".join(f"{s}:{v.get('name')}/t{v.get('team')}" for s, v in sorted(m.roster.items())))
                return {"ev": "created", "sid": sid, "again": True}
            m = Match(sid, roster, lambda slot, data, _sid=sid: self.send_slot(_sid, slot, data), log=self.log,
                      map_idx=int(req.get("map", 0)), spawns=int(req.get("spawns", 8)), mode=str(req.get("mode", "")),
                      duration=float(req.get("duration", os.environ.get("T2R_MATCHD_DURATION", "900"))), lives=int(req.get("lives", 20)), itemspots=self.itemspots,
                      rng=random.Random(self.rng.getrandbits(64)), on_result=lambda w, info, _sid=sid, _g=gen: self._result(_sid, w, info, _g))
            self.matches[sid] = m
            self.gen[sid] = gen
            self.created[sid] = now
            self.log(f"[{sid:08x}] created: map {m.map_idx}, mode '{m.mode}', roster " +
                     ", ".join(f"{s}:{v.get('name')}/t{v.get('team')}" for s, v in sorted(roster.items())))
            return {"ev": "created", "sid": sid}
        if op == "roster":
            m = self.matches.get(int(req["sid"]))
            if m:
                m.roster = {int(k): v for k, v in req.get("roster", {}).items() if 1 <= int(k) < 8}
                m.broadcast_roster()
            return {"ev": "roster", "sid": req["sid"], "ok": bool(m)}
        if op == "end":
            m = self.matches.get(int(req["sid"]))
            if m:
                m.end(int(req.get("winner", 2)), str(req.get("why", "daemon")), now)
            return {"ev": "ended", "sid": req["sid"], "ok": bool(m)}
        if op == "close":
            self._close(int(req["sid"]), "daemon")
            return None
        if op == "ping":
            return {"ev": "pong", "t": req.get("t"), "matches": len(self.matches)}
        if op == "status":
            return {"ev": "status", "matches": [m.status() for m in self.matches.values()], "counters": self.counters}
        return {"ev": "error", "why": f"unknown op {op!r}"}

    def _emit(self, ev):
        line = (json.dumps(ev) + "\n").encode()
        if not self.links:
            self.outbox.append(line)
            return
        for w in list(self.links):
            try:
                w.write(line)
            except Exception:
                self.links.discard(w)

    def _result(self, sid, winner, info, gen=0):
        self._emit({"ev": "result", "sid": sid, "gen": gen, "winner": winner, "info": info})

    def _close(self, sid, why):
        m = self.matches.pop(sid, None)
        self.created.pop(sid, None)
        gen = self.gen.pop(sid, 0)
        for k in [k for k in self.addr if k[0] == sid]:
            self.addr.pop(k, None)
            self.addr_ts.pop(k, None)
        if m:
            self.log(f"[{sid:08x}] closed ({why})")
            self._emit({"ev": "closed", "sid": sid, "gen": gen, "why": why})

    def tick(self):
        now = self.clock()
        for sid, m in list(self.matches.items()):
            m.tick(now)
            if m.over is not None and now - m.ended_at > CLOSE_AFTER_OVER_S:
                self._close(sid, "match over")
            elif not m.peers and now - max(self.created.get(sid, now), m.last_recv_any()) > CLOSE_EMPTY_S:
                self._close(sid, "nobody connected")

    async def handle_link(self, reader, writer):
        peer = writer.get_extra_info("peername")
        try:
            first = await asyncio.wait_for(reader.readline(), 10)
            try:
                ok = hmac.compare_digest(str(json.loads(first).get("auth", "")), self.secret)
            except Exception:
                ok = False
            if not ok or not self.secret:
                self.log("control: bad auth from", peer)
                return
            self.log("control: daemon linked from", peer)
            self.links.add(writer)
            for line in self.outbox:
                writer.write(line)
            self.outbox.clear()
            while True:
                line = await reader.readline()
                if not line:
                    break
                try:
                    rep = self.control(json.loads(line))
                except Exception as e:
                    rep = {"ev": "error", "why": repr(e)}
                if rep:
                    writer.write((json.dumps(rep) + "\n").encode())
                await writer.drain()
        except (asyncio.TimeoutError, ConnectionError):
            pass
        finally:
            self.links.discard(writer)
            writer.close()


class _Udp(asyncio.DatagramProtocol):
    def __init__(self, srv):
        self.srv = srv

    def connection_made(self, transport):
        self.srv.transport = transport

    def error_received(self, exc):
        self.srv.log("udp error_received:", repr(exc))

    def datagram_received(self, data, addr):
        try:
            self.srv.datagram(data, addr)
        except Exception as e:
            self.srv.log("udp error:", repr(e))


def _udp_connreset_off(sock):
    """Windows: a send to a port that closed (a game that quit) comes back as ICMP port unreachable = WSAECONNRESET
    on a later receive, and the asyncio datagram transport stopped receiving for good (every later client got "Could not
    connect" while the TCP control link still worked). SIO_UDP_CONNRESET off = such errors are not reported. (Python's
    socket.ioctl does not take this code, so WSAIoctl through ctypes.) The region boxes run Linux, where this does not apply."""
    import ctypes
    from ctypes import wintypes
    SIO_UDP_CONNRESET = 0x9800000C
    off = wintypes.BOOL(False)
    ret = wintypes.DWORD(0)
    rc = ctypes.windll.ws2_32.WSAIoctl(ctypes.c_size_t(sock.fileno()), wintypes.DWORD(SIO_UDP_CONNRESET), ctypes.byref(off),
                                       ctypes.sizeof(off), None, 0, ctypes.byref(ret), None, None)
    log("udp: SIO_UDP_CONNRESET off" if rc == 0 else f"udp: SIO_UDP_CONNRESET off failed ({ctypes.windll.ws2_32.WSAGetLastError()})")


async def main():
    secret = os.environ.get("T2R_MATCHD_SECRET", "")
    if not secret:
        raise SystemExit("T2R_MATCHD_SECRET is required")
    here = os.path.dirname(os.path.abspath(__file__))
    isp = os.environ.get("T2R_MATCHD_ITEMSPOTS", os.path.join(here, "..", "ext", "itemspots.h"))
    srv = Server(secret, itemspots=load_itemspots(isp))
    host = os.environ.get("T2R_MATCHD_BIND", "0.0.0.0")
    udp_port = int(os.environ.get("T2R_MATCHD_UDP", "7001"))
    ctl_port = int(os.environ.get("T2R_MATCHD_CTL", "7003"))
    loop = asyncio.get_running_loop()
    sock = socket.socket(socket.AF_INET, socket.SOCK_DGRAM)
    sock.setsockopt(socket.SOL_SOCKET, socket.SO_RCVBUF, 8 << 20)
    sock.setsockopt(socket.SOL_SOCKET, socket.SO_SNDBUF, 8 << 20)
    if sys.platform == "win32":
        _udp_connreset_off(sock)
    sock.bind((host, udp_port))
    await loop.create_datagram_endpoint(lambda: _Udp(srv), sock=sock)
    ctl = await asyncio.start_server(srv.handle_link, os.environ.get("T2R_MATCHD_CTL_BIND", host), ctl_port)
    log(f"matchd: udp {host}:{udp_port}, control {ctl_port}, item spot maps {sorted(srv.itemspots)}")
    period = 1.0 / TICK_HZ
    nxt = loop.time()
    async with ctl:
        while True:
            srv.tick()
            nxt += period
            await asyncio.sleep(max(0.0, nxt - loop.time()))
            if loop.time() - nxt > 1.0:
                nxt = loop.time()


if __name__ == "__main__":
    asyncio.run(main())
