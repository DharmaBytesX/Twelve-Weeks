"""Offline tests for the dedicated match server (tools/matchd). Fake winmm clients speak the client side of the session protocol
(Hello / Welcome / State with the reliable event block / AnimCmd) through the relay framing; a fake clock drives everything.
Run: python tools/tests/test_matchd.py   (plain python, no network)."""
import asyncio
import json
import os
import random
import struct
import sys

HERE = os.path.dirname(os.path.abspath(__file__))
TOOLS = os.path.dirname(HERE)
sys.path.insert(0, TOOLS)
from matchd import wire as W  # noqa: E402
from matchd.channel import EventChannel  # noqa: E402
from matchd.server import Server  # noqa: E402
from matchd import loot as L  # noqa: E402
from matchd import match as M  # noqa: E402

FAILS = []


def check(cond, what):
    print(("ok   " if cond else "FAIL ") + what)
    if not cond:
        FAILS.append(what)


class Clock:
    def __init__(self):
        self.t = 1000.0

    def __call__(self):
        return self.t


class FakeTransport:
    def __init__(self):
        self.sent = []

    def sendto(self, data, addr):
        self.sent.append((addr, bytes(data)))


def state_body(pos=(0.0, 0.0, 0.0), hp=100.0, events=b""):
    fixed = bytearray(W.STATE_FIXED)
    struct.pack_into("<3f", fixed, 0, *pos)
    struct.pack_into("<f", fixed, 61, hp)
    struct.pack_into("<H", fixed, W.STATE_EVBYTES_OFF, len(events))
    return bytes(fixed) + events


class Client:
    """The client half of winmm's session (role 2) over the relay."""

    def __init__(self, srv, sid, slot, name, team):
        self.srv, self.sid, self.slot, self.name, self.team = srv, sid, slot, name, team
        self.addr = ("10.0.0.%d" % slot, 40000 + slot)
        self.chan = EventChannel()
        self.welcomed = False
        self.roster = {}
        self.events = []          # (type, sender, target, data) from the server's State
        self.states = {}          # sender slot -> (pos, hp, evbytes)
        self.anims = []
        self.rejects = []
        self.seq = 0
        self.pos, self.hp = (0.0, 0.0, 0.0), 100.0

    def raw(self, ptype, body):
        self.seq += 1
        pkt = W.header(ptype, self.slot, self.seq) + body
        self.srv.datagram(b"\x02" + struct.pack("<I", self.sid) + bytes([self.slot, 0]) + pkt, self.addr)

    def join(self):
        self.srv.datagram(b"\x00" + struct.pack("<I", self.sid) + bytes([self.slot]), self.addr)
        self.raw(W.HELLO, self.name.encode().ljust(24, b"\0") + b"abby-look".ljust(40, b"\0"))

    def event(self, etype, data=b"", target=0xFF):
        self.chan.queue(etype, self.slot, target, data, self.srv.clock())

    def send_state(self):
        blk = self.chan.write_block(self.srv.clock())
        self.raw(W.STATE, state_body(self.pos, self.hp, blk))

    def recv(self, data):
        if data[:1] == b"\x01":
            return
        assert data[0] == 2 and data[5] == 0 and data[6] == self.slot, data[:7]
        pkt = data[7:]
        ver, ptype, sender, seq = W.parse_header(pkt)
        body = pkt[W.HDR_LEN:]
        if ptype in (W.WELCOME, W.ROSTER):
            your, ro = W.parse_roster(body)
            self.roster = ro
            if ptype == W.WELCOME:
                self.welcomed = True
                self.your = your
        elif ptype == W.REJECT:
            self.rejects.append(body[0])
        elif ptype == W.STATE:
            info = W.state_info(body)
            ev = W.state_events(body)
            self.states[sender] = (info[0], info[1], len(ev))
            if sender == 0 and ev:
                self.events += self.chan.read_block(ev)
        elif ptype == W.ANIMCMD:
            self.anims.append((sender, body))

    def got(self, etype):
        return [e for e in self.events if e[0] == etype]


class World:
    def __init__(self, n=2, mode="", lives=20, duration=900, spawns=8, seed=1):
        self.clock = Clock()
        self.log = []
        self.srv = Server("s3cret", clock=self.clock, rng=random.Random(seed), logf=lambda *a: self.log.append(" ".join(map(str, a))))
        self.tr = FakeTransport()
        self.srv.transport = self.tr
        self.sid = 0x1234ABCD
        roster = {s: {"name": f"P{s}", "team": s % 2} for s in range(1, n + 1)}
        rep = self.srv.control({"op": "create", "sid": self.sid, "roster": roster, "map": 19, "spawns": spawns, "mode": mode,
                                "lives": lives, "duration": duration})
        assert rep["ev"] == "created"
        self.m = self.srv.matches[self.sid]
        self.c = {s: Client(self.srv, self.sid, s, f"P{s}", s % 2) for s in roster}

    def pump(self):
        out, self.tr.sent = self.tr.sent, []
        for addr, data in out:
            for c in self.c.values():
                if c.addr == addr:
                    c.recv(data)

    def run(self, secs, step=1 / 60, states=True):
        end = self.clock.t + secs
        while self.clock.t < end:
            self.clock.t += step
            if states:
                for c in self.c.values():
                    if c.welcomed:
                        c.send_state()
            self.srv.tick()
            self.pump()


def results(w):
    return [json.loads(x) for x in w.srv.outbox]


# ---------------------------------------------------------------- units
def test_units():
    check(W.ROSTER_LEN == 538, "roster payload 538 bytes (8 slots)")
    check(len(W.server_state(b"")) == W.STATE_FIXED == 175, "slot 0 state fixed part 175 bytes")
    ref = 0xCBF29CE484222325
    for ch in b"player":
        ref = ((ref ^ ch) * 0x100000001B3) & (2 ** 64 - 1)
    check(W.fnv64("player") == ref, "fnv64 = FNV-1a 64")
    ch = EventChannel()
    ch.queue(7, 1, 0xFF, b"abc", 1.0)
    b1 = ch.write_block(1.0)
    check(b1 == bytes([0, 1]) + struct.pack("<IBBBB", 1, 7, 1, 0xFF, 3) + b"abc", "event block layout")
    check(ch.write_block(1.05) == bytes([0, 0]), "no resend inside 0.1 s")
    check(ch.write_block(1.11)[1] == 1, "resend after 0.1 s")
    check(ch.write_block(6.2)[1] == 0 and ch.expired == 1, "expired after 5 s")
    rx = EventChannel()
    evs = rx.read_block(b1)
    check(evs == [(7, 1, 0xFF, b"abc")] and rx.acks == [1], "read: event + ack queued")
    check(rx.read_block(b1) == [] and rx.acks == [1, 1], "duplicate id acked again, not delivered")
    tx2 = EventChannel(); tx2.queue(1, 0, 0xFF, b"", 1.0); tx2.write_block(1.0)
    tx2.read_block(bytes([1]) + struct.pack("<I", 1) + bytes([0]))
    check(tx2.pending == [], "ack removes the pending event")
    # loot hashes: pure functions as in the ext
    check(L.mix(0) == 0xE220A8397B1DCDAF, "splitmix64 finaliser (isp_mix / mk_mix)")
    check(all(L.MK_MIN_S <= L.mk_delay_s(k, n) < L.MK_MIN_S + L.MK_SPAN_S for k in range(8) for n in range(-1, 5)), "medkit delay in 180..240 s")
    fills = sum(L.isp_filled(0xDEADBEEF, si, n) for si in range(10) for n in range(100))
    check(600 <= fills <= 800, f"item spot fill rate ~70 % ({fills / 10:.0f} %)")
    here = os.path.join(TOOLS, "ext", "itemspots.h")
    tab = L.load_itemspots(here)
    import re as _re
    want = _re.search(r"map 19 \(capitol-shops\): (\d+) spots", open(here, encoding="utf-8").read())
    check(19 in tab and want and len(tab[19]) == int(want.group(1)) and abs(tab[19][0][0] + 67.562) < 1e-3,
          "itemspots.h parsed (capitol-shops: %s spots, the header says %s)" % (len(tab.get(19, ())), want and want.group(1)))


# ---------------------------------------------------------------- session
def test_join_and_relay():
    w = World(3)
    a, b, c = w.c[1], w.c[2], w.c[3]
    a.join(); b.join()
    w.pump()
    check(a.welcomed and a.your == 1 and b.welcomed and b.your == 2, "Welcome carries the relay slot")
    check(a.roster[0][0] == 0, "roster: slot 0 (server) inactive")
    check(a.roster[1][0] == 1 and a.roster[2][0] == 1 and a.roster[2][1] == 0, "roster: both players active, team from the daemon roster")
    check(a.roster[1][2] == "P1", "roster name from the daemon")
    a.pos = (5.0, 1.0, -3.0)
    w.run(0.2)
    st = b.states.get(1)
    check(st and abs(st[0][0] - 5.0) < 1e-6 and st[2] == 0, "A's State relayed to B (sender 1, no event bytes)")
    check(0 in b.states and b.states[0][0][1] < -1000, "slot 0's State reaches clients (event carrier, no body on the map)")
    a.event(0x50, b"hello", 0xFF)
    w.run(0.2)
    check(any(e[0] == 0x50 and e[1] == 1 and e[3] == b"hello" for e in b.events), "A's broadcast event delivered to B (sender kept)")
    check(sum(1 for e in b.events if e[0] == 0x50) == 1, "event delivered once despite resends")
    check(all(not q.chan.pending for q in w.m.peers.values()), "acks drain the server's pending events")
    a.event(0x51, b"x", 2)
    w.run(0.2)
    check(b.got(0x51) and not a.got(0x51), "targeted event to slot 2 only")
    a.raw(W.ANIMCMD, b"\x01" * 30)
    w.pump()
    check(b.anims and b.anims[-1][0] == 1, "AnimCmd forwarded with sender slot")
    # a late joiner
    c.join(); w.pump()
    check(c.welcomed and a.roster[3][0] == 1, "late joiner welcomed, roster broadcast to everyone")
    # reject paths
    x = Client(w.srv, w.sid, 5, "X", 1)
    x.join(); w.pump()
    check(not x.welcomed, "slot outside the roster gets no welcome")
    v = Client(w.srv, w.sid, 4, "V", 0)
    w.m.roster[4] = {"name": "V", "team": 0}
    w.srv.datagram(b"\x00" + struct.pack("<I", w.sid) + bytes([4]), v.addr)
    pkt = W.header(W.HELLO, 4, 1, version=41) + b"V".ljust(64, b"\0")
    w.srv.datagram(b"\x02" + struct.pack("<I", w.sid) + bytes([4, 0]) + pkt, v.addr)
    w.c[4] = v; w.pump()
    check(v.rejects == [W.REJECT_VERSION], "protocol 41 client rejected (version mismatch)")
    # hijack: another address claims slot 1 right away
    before = w.srv.counters["refused"]
    w.srv.datagram(b"\x02" + struct.pack("<I", w.sid) + bytes([1, 0]) + W.header(W.STATE, 1, 9) + state_body(), ("6.6.6.6", 1))
    check(w.srv.counters["refused"] == before + 1, "DATA for a live slot from another address refused")
    w.srv.datagram(b"\x02" + struct.pack("<I", w.sid) + bytes([1, 2]) + W.header(W.STATE, 1, 9) + state_body(), a.addr)
    check(w.srv.counters["refused"] == before + 2, "DATA to a slot other than 0 refused (star topology)")
    w.srv.datagram(b"\x03abcd", ("1.2.3.4", 5))
    check(w.tr.sent[-1] == (("1.2.3.4", 5), b"\x04abcd"), "region ping echoed")
    w.tr.sent.clear()
    # timeout
    del w.c[4]
    w.c[3].welcomed = False                     # c goes silent
    w.run(5.5)
    check(3 not in w.m.peers and a.roster[3][0] == 0, "silent peer dropped after 5 s, roster tells the others")


def test_timer_and_respawn():
    w = World(2)
    a, b = w.c[1], w.c[2]
    a.join(); b.join(); w.pump()
    w.run(2.05)
    syncs = a.got(W.EV_TIMER_SYNC)
    check(len(syncs) >= 2, f"timer sync about every second ({len(syncs)} in 2 s)")
    run, rem, dur, l0, l1 = W.TIMER_SYNC.unpack(syncs[-1][3])
    check(run == 1 and dur == 900.0 and 896 < rem < 899.5 and (l0, l1) == (20, 20), f"sync: running, 900 s, lives 20/20 ({rem:.1f})")
    # death + respawn of B (team 0)
    b.hp = 0.0
    b.event(W.EV_DEATH, W.DEATH.pack(0, 0, 2, 1))
    w.run(0.3)
    check(w.m.ss[2].dead, "victim's own death marks the slot dead")
    b.event(W.EV_RESPAWN_REQ)
    w.run(0.3)
    g = a.got(W.EV_RESPAWN_GRANT)
    check(len(g) == 1 and W.GRANT.unpack(g[0][3])[1:] == (2, 0), "grant broadcast: slot 2, team byte 0")
    sid = W.GRANT.unpack(g[0][3])[0]
    check(sid in {W.fnv64(f"to1-spawn-point-{i}") for i in range(1, 9)}, "grant names to1-spawn-point-1..8 (no table: uniform)")
    check(w.m.lives == [19, 20], "life charged to team 0")
    b.hp = 100.0
    b.event(W.EV_RESPAWN_REQ)
    w.run(0.3)
    check(len(a.got(W.EV_RESPAWN_GRANT)) == 1, "second request inside the 2.5 s cooldown ignored")
    w.run(2.5)
    b.event(W.EV_RESPAWN_REQ)
    w.run(0.3)
    check(len(a.got(W.EV_RESPAWN_GRANT)) == 2 and w.m.lives == [19, 20], "grant without a recorded death: no charge")
    # ping reply
    a.event(W.EV_PING, W.PING.pack(1234, 0xFFFF, 0))
    w.run(0.2)
    pr = [e for e in a.got(W.EV_PING) if W.PING.unpack(e[3])[2] == 1]
    check(pr and W.PING.unpack(pr[0][3])[0] == 1234, "ping answered by slot 0")


def test_elimination():
    w = World(2, lives=1)
    a, b = w.c[1], w.c[2]
    a.join(); b.join(); w.pump()
    w.run(0.5)
    b.hp = 0.0
    b.event(W.EV_DEATH, W.DEATH.pack(0, 0, 2, 1))
    w.run(0.3)
    b.event(W.EV_RESPAWN_REQ)
    w.run(0.3)
    check(w.m.lives == [0, 1], "last life of team 0 spent")
    w.run(0.2)
    check(w.m.over is None, "team 0 player alive again: no elimination")
    w.run(3.0)
    b.event(W.EV_DEATH, W.DEATH.pack(0, 0, 2, 1))
    w.run(0.3)
    b.event(W.EV_RESPAWN_REQ)
    w.run(0.2)
    check(len(a.got(W.EV_RESPAWN_GRANT)) == 1, "no lives: respawn denied")
    w.run(1.0)
    over = a.got(W.EV_MATCH_OVER)
    check(w.m.over == 1 and over and struct.unpack("b", over[0][3])[0] == 1, "team 0 eliminated -> team 1 wins, event 8 to clients")
    r = results(w)
    check(r and r[-1]["ev"] == "result" and r[-1]["winner"] == 1, "result queued for the daemon")
    w.run(21)
    check(w.sid not in w.srv.matches and results(w)[-1]["ev"] == "closed", "match closed 20 s after the end")


def test_time_up():
    w = World(2, duration=3)
    a, b = w.c[1], w.c[2]
    a.join(); b.join(); w.pump()
    w.run(1.0)
    a.hp = 0.0
    a.event(W.EV_DEATH, W.DEATH.pack(0, 0, 1, 2))
    w.run(2.5)
    check(w.m.over == 0, "time up, lives equal: team with fewer dead now wins (tie-break: slot 1 team 1 dead -> team 0)")
    w2 = World(2, duration=2)
    for c in w2.c.values():
        c.join()
    w2.pump(); w2.run(2.5)
    check(w2.m.over == 2, "time up, all equal -> draw (2)")


def test_spawn_picker():
    w = World(4)
    for c in w.c.values():
        c.join()
    w.pump()
    # spawner table from slot 1: 4 spawners on a line, 0 / 40 / 80 / 120 m
    rows = [(float(x), 0.0, 0.0, 0.0, 1.0) for x in (0, 40, 80, 120)]
    body = bytes([1, 19, 4, 1, 4]) + b"".join(struct.pack("<5f", *r) for r in rows)
    w.c[1].event(M.MSG_SRVSPN, body, 0)
    # team 0 = slots 2, 4; team 1 = slots 1, 3 standing at x = 0 and x = 5
    w.c[1].pos, w.c[3].pos = (0.0, 0.0, 0.0), (5.0, 0.0, 0.0)
    w.c[2].pos, w.c[4].pos = (60.0, 0.0, 0.0), (65.0, 0.0, 0.0)
    w.run(0.5)
    check(w.m.picker.n == 4, "spawner table taken from the report")
    # team 1 sees spawner 4 (x = 120)
    for s in (1, 3):
        rep = bytes([2, 4, 0, 1 << 3, 0, 0, 0])
        w.c[s].event(M.MSG_SRVSPN, rep, 0)
    w.run(0.3)
    w.c[2].hp = 0.0
    w.c[2].event(W.EV_DEATH, W.DEATH.pack(0, 0, 2, 1))
    w.run(0.3)
    w.c[2].event(W.EV_RESPAWN_REQ)
    w.run(1.5)
    g = w.c[1].got(W.EV_RESPAWN_GRANT)
    pick = {W.fnv64(f"to1-spawn-point-{i}"): i for i in range(1, 5)}.get(W.GRANT.unpack(g[-1][3])[0]) if g else None
    check(pick == 3, f"pick: far from the enemies and not the spawner they see (R{pick})")
    check(any("spawn pick: slot 2" in x for x in w.log), "pick logged")


def test_loot():
    w = World(3, seed=7)
    w.m.loot.spots = [(0.0, 0.0, 0.0), (100.0, 0.0, 0.0)]
    w.m.loot.isp = [dict(rolls=0, held=False, due=0.0, win_roll=-1, win_slot=-1) for _ in range(2)]
    a, b, c = w.c[1], w.c[2], w.c[3]
    a.join(); b.join(); w.pump()
    w.run(0.5)
    seeds = [e for e in a.got(L.MSG_ISPOT) if e[3][0] == 1]
    cl = [e for e in a.got(L.MSG_CLOOT) if e[3][0] == 1]
    check(seeds and cl and struct.unpack("<I", seeds[0][3][1:5])[0] == w.m.loot.isp_seed, "item spot + container seeds from slot 0")
    w.run(10)
    # who holds spot 0 roll 0? claim from A (standing at it) then from B
    w.m.loot.isp[0].update(rolls=1, held=True)
    a.event(L.MSG_ISPOT, bytes([2, 0, 0]), 0xFF)
    w.run(0.2)
    b.pos = (2.0, 0.0, 0.0)
    w.run(0.1)
    b.event(L.MSG_ISPOT, bytes([2, 0, 0]), 0xFF)
    w.run(1.2)
    grants = [e[3] for e in b.got(L.MSG_ISPOT) if e[3][0] == 3]
    check(grants and all(g == bytes([3, 0, 0, 1]) for g in grants), "first claimer (slot 1) wins; later claim hears the same grant")
    check(len(grants) >= 3, "grant sent 3 times + again for the late claim")
    a.pos = (500.0, 0.0, 0.0)
    w.run(0.1)
    a.event(L.MSG_ISPOT, bytes([2, 1, 0]), 0xFF)
    w.run(0.5)
    check(not any(e[3][:2] == bytes([3, 1]) for e in b.got(L.MSG_ISPOT)), "claim from far away dropped")
    # medkit taken by B, then C joins late and gets the tables
    b.event(L.MSG_MEDKIT, bytes([2, 1, 0xFF]), 0xFF)
    w.run(0.3)
    c.join(); w.pump()
    w.run(4.0)
    t_isp = [e[3] for e in c.got(L.MSG_ISPOT) if e[3][0] == 4]
    t_mk = [e[3] for e in c.got(L.MSG_MEDKIT) if e[3][0] == 4]
    print("     isp table", t_isp[:1], "medkit table", t_mk[:1])
    check(t_isp and t_isp[0][1] == 2 and t_isp[0][2:5] == bytes([1, 0, 2]) and 50 <= t_isp[0][5] <= 60,
          "newcomer gets the item spot roll table (spot 1: roll 0 granted, cooling ~55 s)")
    check(t_mk and t_mk[0][1] == 2 and t_mk[0][2:6][:3] == bytes([0, 0xFF, 3]) and t_mk[0][6:9] == bytes([0, 0xFF, 2]), "newcomer gets the medkit table (kit 2 cooling)")


def test_control_link():
    srv = Server("k", clock=Clock(), logf=lambda *a: None)

    async def go():
        server = await asyncio.start_server(srv.handle_link, "127.0.0.1", 0)
        port = server.sockets[0].getsockname()[1]
        r, wr = await asyncio.open_connection("127.0.0.1", port)
        wr.write(b'{"auth": "bad"}\n'); await wr.drain()
        bad = await r.readline()
        r, wr = await asyncio.open_connection("127.0.0.1", port)
        wr.write(b'{"auth": "k"}\n{"op": "ping", "t": 5}\n{"op": "create", "sid": 77, "roster": {"1": {"name": "A", "team": 1}}}\n')
        await wr.drain()
        l1 = json.loads(await r.readline()); l2 = json.loads(await r.readline())
        srv.matches[77].end(1, "test", 0.0)
        l3 = json.loads(await asyncio.wait_for(r.readline(), 2))
        wr.close(); server.close()
        return bad, l1, l2, l3
    bad, l1, l2, l3 = asyncio.run(go())
    check(bad == b"", "control: wrong secret closes the link")
    check(l1 == {"ev": "pong", "t": 5, "matches": 0}, "control: ping")
    check(l2["ev"] == "created" and 77 in srv.matches, "control: create")
    check(l3["ev"] == "result" and l3["winner"] == 1, "control: result pushed to the linked daemon")


def test_spawn_picker_many():
    """Train Station has 55 spawners (SPN_MAX 192): the table comes in chunks of 9, the masks are bitmaps."""
    w = World(2)
    for c in w.c.values():
        c.join()
    w.pump()
    n = 55
    rows = [(float(i * 3), 0.0, 0.0, 0.0, 1.0) for i in range(n)]
    for first in range(1, n + 1, 9):
        k = min(9, n - first + 1)
        w.c[1].event(M.MSG_SRVSPN, bytes([1, 12, n, first, k]) + b"".join(struct.pack("<5f", *r) for r in rows[first - 1:first - 1 + k]), 0)
    w.run(0.5)
    check(w.m.picker.n == n, "55-spawner table taken from 7 chunks (%d)" % w.m.picker.n)
    nb = (n + 7) // 8
    seen = (1 << 39).to_bytes(nb, "little")              # spawner 40
    w.c[1].event(M.MSG_SRVSPN, bytes([2, n, 1]) + seen + bytes(nb) + bytes(nb) + bytes(nb), 0)
    w.run(0.3)
    t1 = w.m.team_of(1)
    check(w.m.picker.seen_until[t1][40] > 0 and w.m.picker.seen_until[t1][39] == 0, "bitmap bit 39 = spawner 40 seen by slot 1's team")


def test_same_sid_new_match():
    """The sid is a hash of the lineup, so the same two players queuing again reuse it; a create with a new gen
    replaces the old match (fresh state), the same gen is an update."""
    w = World(2)
    for c in w.c.values():
        c.join()
    w.run(1.0)
    check(w.m.running, "first match live")
    old = w.m
    w.srv.control({"op": "create", "sid": w.sid, "gen": 0, "roster": {"1": {"name": "P1", "team": 1}, "2": {"name": "P2", "team": 0}}, "map": 19})
    check(w.srv.matches[w.sid] is old, "same gen: update in place")
    w.srv.outbox.clear()
    w.srv.control({"op": "create", "sid": w.sid, "gen": 7, "roster": {"1": {"name": "P1", "team": 1}, "2": {"name": "P2", "team": 0}}, "map": 6})
    m = w.srv.matches[w.sid]
    ev = results(w)
    check(m is not old and not m.running and m.map_idx == 6, "new gen: a new match object (not running, map 6)")
    check(any(e["ev"] == "closed" and e["gen"] == 0 for e in ev), "the old match's close carries its own gen (%s)" % ev)
    check(not any(k[0] == w.sid for k in w.srv.addr), "old relay addresses dropped (clients hello again)")


if __name__ == "__main__":
    for f in (test_units, test_join_and_relay, test_timer_and_respawn, test_elimination, test_time_up, test_spawn_picker, test_spawn_picker_many, test_loot,
              test_control_link, test_same_sid_new_match):
        print("--", f.__name__)
        f()
    print(f"\n{len(FAILS)} failed" if FAILS else "\nall passed")
    sys.exit(1 if FAILS else 0)
