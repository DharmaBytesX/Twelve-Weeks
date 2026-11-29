"""Start matchd (Python) below-normal, run loadgen in G processes, read matchd CPU time and its counters.

usage: run.py <tools_dir> <matches_per_gen> <gens> <players> <hz> <anim_hz> <secs> [server_cmd...]
"""
import json, os, socket, subprocess, sys, time

tools, mpg, gens, players, hz, anim_hz, secs = sys.argv[1:8]
mpg, gens, secs = int(mpg), int(gens), float(secs)
here = os.path.dirname(os.path.abspath(__file__))
ctl, udp, secret = 7193, 7191, "loadtest"
env = dict(os.environ, T2R_MATCHD_SECRET=secret, T2R_MATCHD_UDP=str(udp), T2R_MATCHD_CTL=str(ctl), T2R_MATCHD_BIND="127.0.0.1")
BELOW = 0x00004000 if os.name == "nt" else 0   # Linux: run under nice -n 19
cmd = sys.argv[8:] or [sys.executable, "-m", "matchd.server"]
srv = subprocess.Popen(cmd, cwd=tools, env=env, stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL, creationflags=BELOW)
try:
    for _ in range(100):
        try:
            socket.create_connection(("127.0.0.1", ctl), 0.2).close(); break
        except OSError:
            time.sleep(0.1)


    def cpu(pid):
        if os.name != "nt":
            f = open("/proc/%d/stat" % pid).read().rsplit(")", 1)[1].split()
            return (int(f[11]) + int(f[12])) / os.sysconf("SC_CLK_TCK")
        import ctypes
        from ctypes import wintypes
        h = ctypes.windll.kernel32.OpenProcess(0x1000, False, pid)
        a, b, k, u = (wintypes.FILETIME() for _ in range(4))
        ctypes.windll.kernel32.GetProcessTimes(h, ctypes.byref(a), ctypes.byref(b), ctypes.byref(k), ctypes.byref(u))
        ctypes.windll.kernel32.CloseHandle(h)
        f = lambda t: (t.dwHighDateTime << 32 | t.dwLowDateTime) / 1e7
        return f(k) + f(u)


    def status():
        c = socket.create_connection(("127.0.0.1", ctl))
        f = c.makefile("rwb")
        f.write((json.dumps({"auth": secret}) + "\n").encode() + b'{"op": "status"}\n'); f.flush()
        r = json.loads(f.readline()); c.close()
        return r["counters"], len(r["matches"])

    gp = [subprocess.Popen([sys.executable, "-I", os.path.join(here, "loadgen.py"), str(ctl), str(udp), secret, str(0x1000 + g * 1000),
                            str(mpg), players, hz, anim_hz, str(secs + 4)], stdout=subprocess.PIPE, text=True, creationflags=BELOW)
          for g in range(gens)]
    time.sleep(3)                       # warm up: matches created, hellos done
    c0, n0 = status(); t0 = time.perf_counter(); u0 = cpu(srv.pid)
    time.sleep(secs - 1)
    c1, n1 = status(); t1 = time.perf_counter(); u1 = cpu(srv.pid)
    outs = [json.loads(p.communicate()[0].strip().splitlines()[-1]) for p in gp]
    dt = t1 - t0
    print(json.dumps({"matches": n1, "players_per_match": int(players), "hz": float(hz), "anim_hz": float(anim_hz),
                      "server_cpu_pct_of_one_core": round(100 * (u1 - u0) / dt, 1),
                      "server_in_pps": round((c1["udp_in"] - c0["udp_in"]) / dt), "server_out_pps": round((c1["udp_out"] - c0["udp_out"]) / dt),
                      "gen": outs}))
finally:
    srv.terminate()
