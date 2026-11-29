"""Fake-player load for matchd: N matches x P players, State at HZ (+ AnimCmd at ANIM_HZ), for SECS seconds.

usage: loadgen.py <ctl_port> <udp_port> <secret> <first_sid> <matches> <players> <hz> <anim_hz> <secs>
Prints one JSON line: sent / received datagram counts.
"""
import json, socket, struct, sys, time, random

ctl_port, udp_port, secret, first_sid, nmatch, nplay, hz, anim_hz, secs = sys.argv[1:10]
ctl_port, udp_port, first_sid, nmatch, nplay = int(ctl_port), int(udp_port), int(first_sid), int(nmatch), int(nplay)
hz, anim_hz, secs = float(hz), float(anim_hz), float(secs)
MAGIC, VER = 0x4F523254, 42
HOST = "127.0.0.1"

c = socket.create_connection((HOST, ctl_port))
f = c.makefile("rwb")
f.write((json.dumps({"auth": secret}) + "\n").encode()); f.flush()
for m in range(nmatch):
    sid = first_sid + m
    roster = {str(s): {"name": f"bot{sid}-{s}", "team": s & 1} for s in range(1, nplay + 1)}
    f.write((json.dumps({"op": "create", "sid": sid, "gen": 1, "roster": roster, "map": 0, "spawns": 8, "mode": "", "duration": 3600}) + "\n").encode())
    f.flush()
    f.readline()


def hdr(t, slot, seq):
    return struct.pack("<IHBBI", MAGIC, VER, t, slot, seq & 0xFFFFFFFF)


clients = []
for m in range(nmatch):
    sid = first_sid + m
    for s in range(1, nplay + 1):
        k = socket.socket(socket.AF_INET, socket.SOCK_DGRAM)
        k.setsockopt(socket.SOL_SOCKET, socket.SO_RCVBUF, 1 << 20)
        k.bind((HOST, 0))
        k.setblocking(False)
        pre = b"\x02" + struct.pack("<I", sid) + bytes([s, 0])
        k.sendto(b"\x00" + struct.pack("<I", sid) + bytes([s]), (HOST, udp_port))
        k.sendto(pre + hdr(1, s, 0) + f"bot{s}".encode().ljust(24, b"\0") + b"".ljust(40, b"\0"), (HOST, udp_port))
        clients.append([k, pre, s, 0, random.random() / hz, random.random() / max(anim_hz, 1)])

state = bytearray(175)
struct.pack_into("<3f", state, 0, 10.0, 0.0, 10.0)
struct.pack_into("<f", state, 61, 100.0)
state = bytes(state)
anim = bytes(60)
sent = recv = 0
t0 = time.perf_counter()
end = t0 + secs
per, aper = 1.0 / hz, (1.0 / anim_hz if anim_hz > 0 else 1e9)
nxt = [t0 + c[4] for c in clients]
anx = [t0 + c[5] for c in clients]
while True:
    now = time.perf_counter()
    if now >= end:
        break
    for i, cl in enumerate(clients):
        k, pre, s = cl[0], cl[1], cl[2]
        if now >= nxt[i]:
            cl[3] += 1
            k.sendto(pre + hdr(5, s, cl[3]) + state, (HOST, udp_port)); sent += 1
            nxt[i] += per
            if now - nxt[i] > 0.5: nxt[i] = now + per
        if now >= anx[i]:
            k.sendto(pre + hdr(7, s, cl[3]) + anim, (HOST, udp_port)); sent += 1
            anx[i] += aper
            if now - anx[i] > 0.5: anx[i] = now + aper
        while True:
            try:
                k.recv(2048); recv += 1
            except (BlockingIOError, OSError):
                break
    time.sleep(0.0005)
lag = time.perf_counter() - end
print(json.dumps({"matches": nmatch, "players": nplay, "sent": sent, "recv": recv, "secs": secs,
                  "sent_pps": round(sent / secs), "recv_pps": round(recv / secs), "want_sent_pps": round(len(clients) * (hz + (anim_hz if anim_hz > 0 else 0)))}))
for m in range(nmatch):
    f.write((json.dumps({"op": "close", "sid": first_sid + m}) + "\n").encode())
f.flush()
