"""Load test: the daemon's in-process UDP relay (Python UdpRelay) against t2r-relay (Rust), same traffic.

Traffic per match (a P2P match on the server relay, host = slot 0): every player HELLOs, then the host sends DATA to each client
at HOST_HZ and every client sends DATA to the host at CLIENT_HZ, PAYLOAD bytes each ("T2RO" header), plus a 03 keepalive per
player per second. Generators run in G processes; each one counts what it got back.

usage: relay_load.py <python|rust> <tools_dir> <rust_exe> <matches_per_gen> <gens> <players> <host_hz> <client_hz> <secs>
prints one JSON line: server CPU (% of one core), packets in / out per second, delivery ratio.
"""
import json, os, socket, struct, subprocess, sys, tempfile, time

BELOW = 0x00004000 if os.name == "nt" else 0   # Linux: run the whole test under nice -n 19 (children inherit it)


def gen_main(port, sid0, mpg, players, host_hz, client_hz, secs, payload):
    socks = []
    for m in range(mpg):
        sid = sid0 + m
        row = []
        for slot in range(players):
            s = socket.socket(socket.AF_INET, socket.SOCK_DGRAM)
            s.bind(("127.0.0.1", 0))
            s.setsockopt(socket.SOL_SOCKET, socket.SO_RCVBUF, 1 << 20)
            s.setblocking(False)
            row.append(s)
        socks.append((sid, row))
    dst = ("127.0.0.1", port)
    for sid, row in socks:
        for slot, s in enumerate(row):
            s.sendto(b"\x00" + struct.pack("<I", sid) + bytes([slot]), dst)
    time.sleep(0.5)
    body = b"T2RO\x00\x00\x05" + b"x" * max(0, payload - 14)
    pk = {}
    for sid, row in socks:
        for slot in range(players):
            if slot == 0:
                pk[(sid, 0)] = [b"\x02" + struct.pack("<I", sid) + bytes([0, d]) + body for d in range(1, players)]
            else:
                pk[(sid, slot)] = [b"\x02" + struct.pack("<I", sid) + bytes([slot, 0]) + body]
    sent = got = 0
    t0 = time.perf_counter()
    nh = nc = nk = 0
    buf = bytearray(4096)
    while True:
        el = time.perf_counter() - t0
        if el >= secs:
            break
        while nh < el * host_hz:
            for sid, row in socks:
                for p in pk[(sid, 0)]:
                    row[0].sendto(p, dst); sent += 1
            nh += 1
        while nc < el * client_hz:
            for sid, row in socks:
                for slot in range(1, players):
                    row[slot].sendto(pk[(sid, slot)][0], dst); sent += 1
            nc += 1
        while nk < el:
            for sid, row in socks:
                for s in row:
                    s.sendto(b"\x03\x01\x00\x00\x00", dst)
            nk += 1
        for sid, row in socks:
            for s in row:
                try:
                    while True:
                        n = s.recv_into(buf)
                        if buf[0] == 0x02:
                            got += 1
                except (BlockingIOError, ConnectionResetError, OSError):
                    pass
        time.sleep(0.0005)
    time.sleep(0.3)
    for sid, row in socks:
        for s in row:
            try:
                while True:
                    s.recv_into(buf)
                    if buf[0] == 0x02:
                        got += 1
            except (BlockingIOError, ConnectionResetError, OSError):
                pass
    print(json.dumps({"sent_data": sent, "got_data": got}))


def cpu(pid):
    if os.name != "nt":                 # Linux: /proc/<pid>/stat utime (14) + stime (15) in clock ticks
        f = open("/proc/%d/stat" % pid).read().rsplit(")", 1)[1].split()
        tck = os.sysconf("SC_CLK_TCK")
        return int(f[12]) / tck, int(f[11]) / tck
    import ctypes
    from ctypes import wintypes
    h = ctypes.windll.kernel32.OpenProcess(0x1000, False, pid)
    a, b, k, u = (wintypes.FILETIME() for _ in range(4))
    ctypes.windll.kernel32.GetProcessTimes(h, ctypes.byref(a), ctypes.byref(b), ctypes.byref(k), ctypes.byref(u))
    ctypes.windll.kernel32.CloseHandle(h)
    f = lambda t: (t.dwHighDateTime << 32 | t.dwLowDateTime) / 1e7
    return f(k), f(u)


PY_SERVER = r"""
import os, sys, threading
sys.path.insert(0, sys.argv[1])
import daemon
threading.Thread(target=daemon._flusher, daemon=True).start()
daemon.udp_server()
"""


def main():
    kind, tools, rust_exe, mpg, gens, players, host_hz, client_hz, secs = sys.argv[1:10]
    mpg, gens, players, secs = int(mpg), int(gens), int(players), float(secs)
    host_hz, client_hz = float(host_hz), float(client_hz)
    s = socket.socket(socket.AF_INET, socket.SOCK_DGRAM); s.bind(("127.0.0.1", 0)); port = s.getsockname()[1]; s.close()
    tmp = tempfile.mkdtemp(prefix="relayload-")
    env = dict(os.environ, T2R_HOST="127.0.0.1", T2R_PORT=str(port), T2R_DB=os.path.join(tmp, "d.db"), T2R_LOG_PATH=os.path.join(tmp, "daemon.log"),
               T2R_RELAY_LOG=os.path.join(tmp, "relay.log"), T2R_UDP_PPS="100000", T2R_UDP_BPS=str(200 * 1024 * 1024))
    if kind == "python":
        script = os.path.join(tmp, "pyrelay.py")
        open(script, "w").write(PY_SERVER)
        cmd = [sys.executable, script, tools]
    else:
        cmd = [rust_exe]
    srv = subprocess.Popen(cmd, cwd=tmp, env=env, stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL, creationflags=BELOW)
    try:
        time.sleep(2.0)
        here = os.path.abspath(__file__)
        gp = [subprocess.Popen([sys.executable, "-I", here, "--gen", str(port), str(0x10000 + g * 1000), str(mpg), str(players), str(host_hz), str(client_hz),
                                str(secs + 2), "300"], stdout=subprocess.PIPE, text=True, creationflags=BELOW) for g in range(gens)]
        time.sleep(2.0)
        t0 = time.perf_counter(); k0, u0 = cpu(srv.pid)
        time.sleep(secs - 1.0)
        t1 = time.perf_counter(); k1, u1 = cpu(srv.pid)
        outs = [json.loads(p.communicate()[0].strip().splitlines()[-1]) for p in gp]
        sent = sum(o["sent_data"] for o in outs); got = sum(o["got_data"] for o in outs)
        in_pps = mpg * gens * ((players - 1) * host_hz + (players - 1) * client_hz + players)
        print(json.dumps({"server": kind, "matches": mpg * gens, "players": players, "host_hz": host_hz, "client_hz": client_hz,
                          "server_cpu_pct_of_one_core": round(100 * (k1 - k0 + u1 - u0) / (t1 - t0), 1),
                          "kernel_pct": round(100 * (k1 - k0) / (t1 - t0), 1), "user_pct": round(100 * (u1 - u0) / (t1 - t0), 1), "planned_in_pps": round(in_pps),
                          "data_sent": sent, "data_delivered": got, "delivery": round(got / sent, 4) if sent else None}))
    finally:
        srv.terminate()


if __name__ == "__main__":
    if len(sys.argv) > 1 and sys.argv[1] == "--gen":
        a = sys.argv[2:]
        gen_main(int(a[0]), int(a[1]), int(a[2]), int(a[3]), float(a[4]), float(a[5]), float(a[6]), int(a[7]))
    else:
        main()
