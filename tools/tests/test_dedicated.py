"""Offline tests for dedicated matches seen from the daemon (tools/dedicated.py + daemon integration):
region list parsing, op 0xC4 capability / ping reports and the 0xC5 reply, region pick (lowest worst-player RTT, unhealthy skipped),
the 7-player cap, match formation with the matchd placeholder in slot 0, the 0x04 match record (relay = region, no slot-0 roster
entry, every player a client), roster sync to a real matchd on loopback, JIP never taking slot 0, and a matchd result booked like
the host's op 0x12.
Run: python tools/tests/test_dedicated.py   (one matchd on scratch loopback ports, temp DB)."""
import asyncio, os, socket, struct, sys, tempfile, threading, time
import sys as _t2s, os as _t2o; _t2s.path.append(_t2o.path.normpath(_t2o.path.join(_t2o.path.dirname(_t2o.path.abspath(__file__)), ".."))); import t2rtmp  # noqa: E402,F401  (temp hygiene: tools/t2rtmp.py)

HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, os.path.dirname(HERE))
FAILS = []
def check(cond, what):
    print(("ok   " if cond else "FAIL ") + what)
    if not cond: FAILS.append(what)

def free_port(kind):
    s = socket.socket(socket.AF_INET, kind)
    s.bind(("127.0.0.1", 0))
    p = s.getsockname()[1]
    s.close()
    return p

UDP, CTL = free_port(socket.SOCK_DGRAM), free_port(socket.SOCK_STREAM)
SECRET = "test-secret"

def tok(name):
    return (name.encode().hex() + "0123456789abcdef" * 8)[:64]
NAMES = ["Alice", "Bob", "Carol", "Dave", "Eve", "Frank", "Gina", "Hal", "Ivy"]
T = [tok(n) for n in NAMES]
os.environ.update(T2R_HOST="127.0.0.1", T2R_PORT="0", T2R_MATCH_SIZE="8", T2R_ENGINE_SLOTS="8", T2R_MIN_PLAYERS="2",
                  T2R_QUEUE_SETTLE="0", T2R_FILL_WAIT="0", T2R_JIP="1", T2R_MAP_VOTE="0", T2R_P2P="0",
                  T2R_DB=os.path.join(tempfile.mkdtemp(), "t2r.db"),
                  T2R_DEDICATED="2", T2R_REGIONS="EU=127.0.0.1:%d:%d,USW=127.0.0.2:%d:%d" % (UDP, CTL, UDP, CTL + 1),
                  T2R_MATCHD_SECRET=SECRET)

import dedicated  # noqa: E402

# ---- unit: region list, caps report, region pick
regs = dedicated.parse_regions("EU=203.0.113.10:7001:7003, USW=198.51.100.20")
check([(r.name, r.ip, r.udp, r.ctl) for r in regs] == [("EU", "203.0.113.10", 7001, 7003), ("USW", "198.51.100.20", 7001, 7003)],
      "parse_regions: name=ip:udp:ctl, ports default to 7001 / 7003")
clk = [1000.0]
D = dedicated.Dedicated(mode=1, regions=regs, secret="x", log=lambda *a: None, clock=lambda: clk[0])
for r in regs: r.last_pong = time.time()
rep = D.caps_report(T[0], bytes([1, 2, 0]) + struct.pack("<H", 30) + bytes([1]) + struct.pack("<H", 150))
check(rep[0] == 2 and rep[1] == len(b"203.0.113.10") and rep[2:2 + rep[1]] == b"203.0.113.10"
      and struct.unpack_from("<H", rep, 2 + rep[1])[0] == 7001, "0xC5 reply lists the regions to ping (ip, udp port)")
D.caps_report(T[1], bytes([1, 2, 0]) + struct.pack("<H", 120) + bytes([1]) + struct.pack("<H", 90))
p = D.pick_region([T[0], T[1]])
check(p.name == "EU", "region pick: lowest worst-player RTT (EU worst 120 ms, USW worst 150 ms) -> EU")
D.caps_report(T[0], bytes([1, 2, 0]) + struct.pack("<H", 300) + bytes([1]) + struct.pack("<H", 150))
check(D.pick_region([T[0], T[1]]).name == "USW", "region pick follows new pings (EU worst 300 ms) -> USW")
regs[1].last_pong = time.time() - 60
check(D.pick_region([T[0], T[1]]).name == "EU", "a region without a fresh health pong is not used")
D.caps_report(T[2], bytes([0, 0]))
check(D.wants([T[0], T[1], T[2]]) is None, "mode 1: a player whose ext lacks the capability -> player host")
check(D.wants([T[0], T[1]]) is not None, "mode 1: every player capable -> dedicated")
clk[0] += dedicated.CAPS_FRESH_S + 1
check(D.wants([T[0], T[1]]) is None, "mode 1: stale capability reports -> player host")
D2 = dedicated.Dedicated(mode=2, regions=regs, secret="x", log=lambda *a: None)
check(D2.wants(T[:7]) is not None and D2.wants(T[:8]) is None, "7 players fit a dedicated match, 8 keep a player host (slot 0 is the server)")
check(dedicated.Dedicated(mode=0, regions=regs, secret="x").wants(T[:2]) is None, "T2R_DEDICATED=0: never dedicated")

# ---- a real matchd on loopback
from matchd.server import Server, _Udp  # noqa: E402
SRV_LOG = []
srv = Server(SECRET, itemspots={}, logf=lambda *a: SRV_LOG.append(" ".join(map(str, a))))
srv_ready = threading.Event()
def run_srv():
    async def main():
        loop = asyncio.get_running_loop()
        await loop.create_datagram_endpoint(lambda: _Udp(srv), local_addr=("127.0.0.1", UDP))
        ctl = await asyncio.start_server(srv.handle_link, "127.0.0.1", CTL)
        srv_ready.set()
        async with ctl:
            while True:
                srv.tick()
                await asyncio.sleep(1 / 60)
    asyncio.run(main())
threading.Thread(target=run_srv, daemon=True).start()
srv_ready.wait(5)

import daemon  # noqa: E402
daemon.get_name = lambda t: NAMES[T.index(t)] if t in T else None
MM, DED = daemon.MM, daemon.DED
for t in T: daemon.PRES.touch(t, "x")
DED.start_links()
deadline = time.time() + 8
while time.time() < deadline and not DED.regions[0].healthy():
    time.sleep(0.05)
check(DED.regions[0].healthy() and not DED.regions[1].healthy(), "daemon link to the EU matchd up (health pong), USW (nothing listening) down")

def search(t):
    now = time.time()
    MM.queue[t] = now; MM.seen[t] = now; MM.settle[t] = 0

for t in T[:3]: search(t)
mid, players = MM.try_form()
check(mid is not None and players[0] == dedicated.SERVER and sorted(players[1:]) == sorted(T[:3]), "3 searchers: dedicated match, slot 0 = matchd placeholder")
check(dedicated.SERVER in MM.departed.get(mid, ()), "the placeholder is listed as departed (no presence, no load wait)")
check(DED.region_of(daemon.match_sid(players)).name == "EU", "the match is assigned to the healthy region")
check(all(t not in MM.queue for t in T[:3]) and dedicated.SERVER not in MM.queue, "players left the queue; the placeholder never queues")
check(MM.players_of(daemon.lookup_token(players)) == players and MM.players_of(players[0]) is None,
      "countdown lookup token finds the match (the placeholder itself is departed and finds none)")

frame = daemon.match_start_frame(players[1], players)
rec = frame[3:]
ip = rec[0:15].split(b"\0")[0].decode()
port = struct.unpack_from("<H", rec, 0x10)[0]
sid = struct.unpack_from("<I", rec, 0x12)[0]
n = rec[0x18]
slots = [rec[0x1b + i * 0x32] for i in range(n)]
check((ip, port) == ("127.0.0.1", UDP), "0x04 record: relay = the region's matchd (%s:%d)" % (ip, port))
check(sid == daemon.match_sid(players) and rec[0x17] == 1, "0x04 record: session id kept, local slot 1 (a plain client)")
check(n == 3 and 0 not in slots and sorted(slots) == [1, 2, 3], "0x04 record: roster of the 3 players, no slot-0 entry (%s)" % slots)

deadline = time.time() + 3
while time.time() < deadline and sid not in srv.matches:
    time.sleep(0.05)
m = srv.matches.get(sid)
check(m is not None and sorted(m.roster) == [1, 2, 3] and m.roster[1]["team"] == 1 and m.roster[2]["team"] == 0,
      "matchd got the match: roster slots 1..3, team = slot % 2")
check(m is not None and m.spawn_count == daemon.RESPAWNS.get(daemon.MAPS[daemon.map_index(players)][2], 8), "matchd got the map's spawn count")

# all loaded without the placeholder
for t in players[1:]: daemon.LOADED.add(t)
check(MM.all_loaded(players[1]), "all_loaded ignores the departed placeholder")
check(not MM.loading(players[1]), "loading() ignores the departed placeholder")

# GAME-START: no host migration record, mode synced
MM.launched.add(mid)
hm_calls = []
_hm_start = daemon.HM.start
daemon.HM.start = lambda *a, **k: hm_calls.append(a)
check(daemon.maybe_game_start(players[1]), "GAME-START goes out")
daemon.HM.start = _hm_start
check(not hm_calls, "no host-migration record for a dedicated match")
deadline = time.time() + 3
while time.time() < deadline and not m.mode:
    time.sleep(0.05)
check(bool(m.mode), "matchd got the game mode at GAME-START (%r)" % m.mode)

# JIP never takes slot 0, the matchd host is never 'gone'
MM.clock[mid] = (600.0, 900.0, False, time.time())
MM.started_t[mid] = time.time() - 120
search(T[3])
why = []
r = MM.jip_join(T[3], why)
check(r is not None and r[1] == 4 and MM.matches[mid][0] == dedicated.SERVER, "a joiner gets a new slot (4), slot 0 stays the matchd (%s %s)" % (r and r[1], why))
pl_now = list(MM.matches[mid])
check(daemon.match_sid(pl_now) == sid, "session id kept after the join")
daemon.dedicated_sync(pl_now)
deadline = time.time() + 3
while time.time() < deadline and 4 not in m.roster:
    time.sleep(0.05)
check(sorted(m.roster) == [1, 2, 3, 4], "roster sync: the joiner reached matchd")

# a matchd result books like the host's 0x12
booked = []
_rr = daemon.record_result
daemon.record_result = lambda pl, w, skip=(), **k: booked.append((list(pl), w, set(skip)))
m.end(1, "test", time.monotonic())
deadline = time.time() + 3
while time.time() < deadline and not booked:
    time.sleep(0.05)
deadline = time.time() + 3
while time.time() < deadline and mid not in MM.ended:     # (the rest of the booking runs after record_result)
    time.sleep(0.05)
daemon.record_result = _rr
check(booked and booked[0][1] == 1 and dedicated.SERVER in booked[0][2], "matchd result booked (winner team 1, the placeholder skipped)")
check(mid in MM.ended and mid in daemon.RESULT_BOOKED, "the match is marked ended / booked")
daemon.dedicated_result(sid, 0, {})
check(len(booked) == 1, "a repeated result is not booked twice")
daemon.dedicated_result(0xDEADBEEF, 0, {})
check(len(booked) == 1, "a result for an unknown session id is ignored")

# 0xC4 through the op handler
rep = daemon.dedicated_caps_op(T[0].encode() + bytes([1, 1, 0]) + struct.pack("<H", 40))
check(rep[2] == dedicated.OP_CAPS_REPLY and rep[3] == 2, "op 0xC4 -> 0xC5 with 2 regions")
check(DED.caps[T[0]][0] == 1 and DED.caps[T[0]][1] == {0: 40}, "op 0xC4 stores the capability flag and pings")
check(daemon.dedicated_caps_op(b"zz" * 32 + b"\x01\x00") is None, "op 0xC4 with a bad token is refused")

# abort requeue skips the placeholder
for t in T[5:7]: search(t)
mid2, pl2 = MM.try_form()
check(mid2 is not None and pl2[0] == dedicated.SERVER, "second dedicated match")
MM.cancel(pl2[1])
check(dedicated.SERVER not in MM.queue and pl2[2] in MM.queue, "a back-out requeues the other player, never the placeholder")

# same lineup again = same sid (match_sid hashes the player list): a new gen per formed match; stale events of the old one ignored
G = dedicated.Dedicated(mode=2, regions=regs, secret="x", log=lambda *a: None)
G.assign(0x55, regs[0]); g1 = G.gen[0x55]
G.assign(0x55, regs[0]); g2 = G.gen[0x55]
check(g1 != g2, "a new assign under the same sid gets a new gen")
got = []
G.on_result = lambda sid, w, info: got.append(("result", sid)); G.on_closed = lambda sid, why: got.append(("closed", sid))
G._event(regs[0], {"ev": "result", "sid": 0x55, "gen": g1, "winner": 1})
G._event(regs[0], {"ev": "closed", "sid": 0x55, "gen": g1, "why": "replaced"})
check(got == [], "result / close of the older match under the same sid are ignored")
G._event(regs[0], {"ev": "result", "sid": 0x55, "gen": g2, "winner": 1})
check(got == [("result", 0x55)], "the current match's result is taken")

DED.stop.set()
print("\n%d FAIL(s)" % len(FAILS) if FAILS else "\nall passed")
sys.exit(1 if FAILS else 0)
