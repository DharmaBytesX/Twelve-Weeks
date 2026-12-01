#!/usr/bin/env python3
"""Replay pull job (run from cron every few minutes on the update host).

1. For each region box in the config: ask matchd's control port for its recordings (rec_list), copy every finished one that is not
   stored yet, index it (matchd-replay info --json / log), xz it, add the daemon.log lines of its match, and delete the box copy only
   after the stored copy verified (size + xz -t).
2. Link uploaded player match logs (matchlogs/<day>/<id>.log.br, written by files-rs POST /matchlog) to the recordings: the log's
   own `match log id:` / `mlsync:` lines give its UTC window and slot, the player name has to be in the recording's roster.
3. Sweep: dated folders older than 7 days, keep/ older than 60 days.

Layout under <data_dir> (the update host's data folder):
  replays/<YYYYMMDD>/<sid>-<gen>.t2rr.xz | .json | .daemon.txt.xz | .matchd.txt.xz     (date = UTC day the match started)
  replays/keep/<same names>                                                            (kept / reported matches)
  matchlogs/<YYYYMMDD>/<id>.log.br | <id>.json

Config (JSON file, path on the command line; no secrets in the file, the control secret is read from its own file):
  {"data_dir": "...", "daemon_log_dir": "...", "matchd_replay": "/path/to/matchd-replay" (or a list: command + leading args), "xz": "xz", "brotli": "brotli",
   "boxes": [{"name": "region", "host": "box address", "port": 7000, "secret_file": "/path/secret", "rec_dir": "/path/on/box",
              "fetch":  ["scp", "-q", "{host}:{path}", "{dest}"],
              "remove": ["ssh", "{host}", "rm", "-f", "{qpath}"]}]}
  {host} {path} {qpath} (shell quoted path) {dest} are replaced inside each argument; the commands are run without a shell.
  "control_host" (optional, default host) is the address of the matchd control port.
"""
import argparse
import datetime
import glob
import json
import os
import re
import shlex
import shutil
import socket
import subprocess
import sys
import time

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import daemon_lines  # noqa: E402

KEEP_DAYS_SHORT = 7
KEEP_DAYS_KEPT = 60
REC_NAME = re.compile(r"^([0-9a-f]{8})-([0-9a-f]{8})-(\d+)\.t2rr$")
DAY = re.compile(r"^\d{8}$")
MATCH_START = "---- match start ----"
ID_LINE = re.compile(r"match log id: utc (\d+) slot (\d+) build (.*)$")
SYNC_LINE = re.compile(r"mlsync: utc (\d+) slot (\d+) frame (\d+)")
SID_MAX_LINES = 200000


def log(msg):
    sys.stdout.write("%s %s\n" % (time.strftime("%H:%M:%S", time.gmtime()), msg))
    sys.stdout.flush()


def run(cmd, **kw):
    return subprocess.run(cmd, stdout=subprocess.PIPE, stderr=subprocess.PIPE, **kw)


def fill(template, **vals):
    out = []
    for a in template:
        for k, v in vals.items():
            a = a.replace("{" + k + "}", v)
        out.append(a)
    return out


def write_json(path, obj):
    tmp = path + ".tmp"
    with open(tmp, "w", encoding="utf-8") as f:
        json.dump(obj, f, ensure_ascii=False)
    os.replace(tmp, path)


def read_json(path):
    try:
        with open(path, encoding="utf-8") as f:
            return json.load(f)
    except (OSError, ValueError):
        return None


def utc_day(t):
    return time.strftime("%Y%m%d", time.gmtime(t))


# ---- box control port -------------------------------------------------------------------------------------------------------

def rec_list(box, timeout=15.0):
    """Ask matchd for its recordings. Returns a list of {"file", "size", "keep"} for FINISHED files (the ones written as .t2rr)."""
    with open(box["secret_file"], encoding="utf-8") as f:
        secret = f.read().strip()
    host = box.get("control_host") or box["host"]
    s = socket.create_connection((host, int(box["port"])), timeout=timeout)
    try:
        s.settimeout(timeout)
        s.sendall((json.dumps({"auth": secret, "ro": True}) + "\n" + json.dumps({"op": "rec_list"}) + "\n").encode())
        buf = b""
        end = time.time() + timeout
        while time.time() < end:
            while b"\n" in buf:
                line, buf = buf.split(b"\n", 1)
                try:
                    j = json.loads(line)
                except ValueError:
                    continue
                if isinstance(j, dict) and j.get("ev") == "rec_list":
                    return parse_rec_list(j)
            try:
                chunk = s.recv(65536)
            except socket.timeout:
                break
            if not chunk:
                break
            buf += chunk
        raise IOError("no rec_list reply from %s" % box.get("name"))
    finally:
        s.close()


def parse_rec_list(j):
    """matchd answers {"ev":"rec_list","on":bool,"files":[{"file","bytes"}]}: keep/ files sit in a keep folder, .part files are live.
    The older design shape {"live":[],"done":[{"file","size"}],"keep":[...]} is understood too."""
    out = []
    if "files" in j:
        for e in j.get("files") or []:
            p = str(e.get("file", ""))
            if p.endswith(".part"):
                continue
            out.append({"file": p, "size": int(e.get("bytes", e.get("size", 0)) or 0), "keep": "/keep/" in p.replace("\\", "/")})
    else:
        for k in ("done", "keep"):
            for e in j.get(k) or []:
                p = str(e.get("file", ""))
                if p.endswith(".part"):
                    continue
                out.append({"file": p, "size": int(e.get("size", e.get("bytes", 0)) or 0), "keep": k == "keep" or "/keep/" in p.replace("\\", "/")})
    return out


# ---- one recording ----------------------------------------------------------------------------------------------------------

def stored(data_dir, key):
    """Where the recording <sid>-<gen> is stored: ('keep'|day, dir) or None."""
    kd = os.path.join(data_dir, "replays", "keep")
    if os.path.exists(os.path.join(kd, key + ".json")):
        return "keep", kd
    for d in glob.glob(os.path.join(data_dir, "replays", "[0-9]" * 8)):
        if os.path.exists(os.path.join(d, key + ".json")):
            return os.path.basename(d), d
    return None


def xz_test(cfg, path):
    r = run([cfg.get("xz", "xz"), "-t", path])
    return r.returncode == 0


DED_LINE = re.compile(r"^\[(\d\d):(\d\d):(\d\d)\] MATCH dedicated ([0-9a-f]{8}) region \S+ sid ([0-9a-f]{8})")


def _match_lines(ld, since):
    for p in daemon_lines._sources(ld, since):
        for line in daemon_lines._lines(p):
            if not daemon_lines.SKIP.match(line):
                yield line


def _word(h):
    return re.compile(r"(?<![0-9a-f])" + re.escape(h) + r"(?![0-9a-f])")


def sid_lines(cfg, sid, start_unix, now=None):
    """daemon.log lines of this match (daemon_lines style: no dumps/pings, IPv4 addresses masked).

    The sid is a hash of the lineup, so the same players' earlier and later matches share it. The daemon names the match by its own
    match id ("MATCH dedicated <mid> region <r> sid <sid>", logged when matchd creates the recording): the line of that kind nearest
    the recording's start (within 2 minutes, by its UTC time of day) gives the mid. Kept: every line with that mid (formation,
    GAME-START, MATCH-END, results, clan day), and the sid's lines from that line until "matchd closed <sid>". Without such a line
    (an older daemon) every sid line is kept, as before."""
    ld = cfg.get("daemon_log_dir")
    if not ld or not os.path.isdir(ld):
        return []
    since = (start_unix or time.time()) - 600
    sid_pat = _word(sid)
    want = int(start_unix or 0) % 86400
    best = None  # (distance s, index, mid)
    close_at = {}  # index of a "MATCH dedicated" line -> index of the next "matchd closed <sid>"
    open_idx = []
    for i, line in enumerate(_match_lines(ld, since)):
        if not sid_pat.search(line):
            continue
        m = DED_LINE.match(line)
        if m and m.group(5) == sid and start_unix:
            t = int(m.group(1)) * 3600 + int(m.group(2)) * 60 + int(m.group(3))
            dist = min((t - want) % 86400, (want - t) % 86400)
            if dist <= 120 and (best is None or dist < best[0]):
                best = (dist, i, m.group(4))
            open_idx.append(i)
        elif "matchd closed " + sid in line:
            for j in open_idx:
                close_at.setdefault(j, i)
            open_idx = []
    mid_pat = _word(best[2]) if best else None
    lo = best[1] if best else -1
    hi = close_at.get(lo, float("inf")) if best else float("inf")
    out, size = [], 0
    for i, line in enumerate(_match_lines(ld, since)):
        keep = (mid_pat is not None and mid_pat.search(line)) or (sid_pat.search(line) and lo <= i <= hi)
        if not keep:
            continue
        line = daemon_lines.IPV4.sub("IP", line)
        size += len(line)
        if size > daemon_lines.MAX_OUT:
            out.append("# ... cut\n")
            return out
        out.append(line)
    return out


def xz_write(cfg, data, dest):
    """Compress `data` (bytes) to dest with xz -9e via a .part file."""
    tmp = dest + ".part"
    r = run([cfg.get("xz", "xz"), "-9e", "-c"], input=data)
    if r.returncode != 0:
        raise IOError("xz failed: %s" % r.stderr.decode("utf-8", "replace")[:200])
    with open(tmp, "wb") as f:
        f.write(r.stdout)
    os.replace(tmp, dest)


def pull_one(cfg, box, ent, dry, now):
    """Fetch, index, compress and verify one finished recording; delete the box copy last. Returns a short status string."""
    path = ent["file"]
    m = REC_NAME.match(os.path.basename(path.replace("\\", "/")))
    rec_dir = box["rec_dir"].rstrip("/")
    if not m or not path.startswith(rec_dir + "/"):
        return "skip (unexpected file name)"
    sid, gen, unix = m.group(1), m.group(2), int(m.group(3))
    key = "%s-%s" % (sid, gen)
    data_dir = cfg["data_dir"]
    have = stored(data_dir, key)
    rm = lambda: run(fill(box["remove"], host=box["host"], path=path, qpath=shlex.quote(path)))  # noqa: E731
    if have:
        # already stored (an earlier run, or a restart between store and delete): a kept copy moves into keep/, then the box copy goes
        where, d = have
        base = os.path.join(d, key)
        if not xz_test(cfg, base + ".t2rr.xz"):
            return "stored copy fails xz -t, box copy kept"
        if ent["keep"] and where != "keep":
            if dry:
                return "would move stored copy into keep/ and delete the box copy"
            kd = os.path.join(data_dir, "replays", "keep")
            os.makedirs(kd, exist_ok=True)
            for f in glob.glob(base + ".*"):
                os.replace(f, os.path.join(kd, os.path.basename(f)))
            j = read_json(os.path.join(kd, key + ".json")) or {}
            j["kept"] = True
            write_json(os.path.join(kd, key + ".json"), j)
        if dry:
            return "would delete the box copy (already stored)"
        r = rm()
        return "already stored, box copy deleted" if r.returncode == 0 else "box delete failed: %s" % r.stderr.decode("utf-8", "replace")[:120]
    if dry:
        return "would pull %d bytes" % ent["size"]
    tmp_dir = os.path.join(data_dir, "replays", ".tmp")
    os.makedirs(tmp_dir, exist_ok=True)
    raw = os.path.join(tmp_dir, os.path.basename(path))
    try:
        r = run(fill(box["fetch"], host=box["host"], path=path, dest=raw))
        if r.returncode != 0 or not os.path.exists(raw):
            return "fetch failed: %s" % r.stderr.decode("utf-8", "replace")[:120]
        size_raw = os.path.getsize(raw)
        if ent["size"] and size_raw != ent["size"]:
            return "fetched size %d != box size %d (still being written?), retry later" % (size_raw, ent["size"])
        mr = cfg["matchd_replay"]
        mr = list(mr) if isinstance(mr, (list, tuple)) else [mr]
        r = run(mr + ["info", raw, "--json"])
        info = None
        if r.returncode == 0:
            for line in r.stdout.decode("utf-8", "replace").splitlines():
                line = line.strip()
                if line.startswith("{"):
                    try:
                        info = json.loads(line)
                    except ValueError:
                        pass
        if not info:
            return "matchd-replay info failed: %s" % r.stderr.decode("utf-8", "replace")[:120]
        start = info.get("start_unix") or unix
        day = "keep" if ent["keep"] else utc_day(start)
        d = os.path.join(data_dir, "replays", day)
        os.makedirs(d, exist_ok=True)
        base = os.path.join(d, key)
        with open(raw, "rb") as f:
            blob = f.read()
        xz_write(cfg, blob, base + ".t2rr.xz")
        size_xz = os.path.getsize(base + ".t2rr.xz")
        lr = run(mr + ["log", raw])
        if lr.returncode == 0 and lr.stdout:
            xz_write(cfg, lr.stdout, base + ".matchd.txt.xz")
        dl = sid_lines(cfg, sid, start, now)
        if dl:
            xz_write(cfg, "".join(dl).encode("utf-8", "replace"), base + ".daemon.txt.xz")
        meta = dict(info)
        meta.update({"box": box["name"], "size_raw": size_raw, "size_xz": size_xz, "logs": [], "kept": bool(ent["keep"])})
        write_json(base + ".json", meta)
        # verify before the box copy goes
        if not xz_test(cfg, base + ".t2rr.xz"):
            return "xz -t failed, box copy kept"
        back = run([cfg.get("xz", "xz"), "-dc", base + ".t2rr.xz"])
        if back.returncode != 0 or len(back.stdout) != size_raw:
            return "stored size mismatch, box copy kept"
        r = rm()
        if r.returncode != 0:
            return "stored, box delete failed: %s" % r.stderr.decode("utf-8", "replace")[:120]
        return "stored %s (%d -> %d bytes), box copy deleted" % (key, size_raw, size_xz)
    finally:
        try:
            os.remove(raw)
        except OSError:
            pass


def pull_boxes(cfg, dry, now):
    for box in cfg.get("boxes", []):
        try:
            files = rec_list(box)
        except (OSError, ValueError) as e:
            log("box %s: rec_list failed: %s" % (box.get("name"), e))
            continue
        log("box %s: %d finished recording(s)" % (box.get("name"), len(files)))
        for ent in sorted(files, key=lambda e: e["file"]):
            try:
                log("  %s: %s" % (os.path.basename(ent["file"]), pull_one(cfg, box, ent, dry, now)))
            except Exception as e:  # noqa: BLE001 - one bad file must not stop the others
                log("  %s: error %r" % (os.path.basename(ent["file"]), e))


# ---- player match logs -----------------------------------------------------------------------------------------------------

def parse_match_log(text):
    """Returns {"utc_start","utc_end" (seconds), "slot", "build"} from the lines after '---- match start ----', or None."""
    i = text.find(MATCH_START)
    if i < 0:
        return None
    body = text[i:]
    first = last = slot = build = None
    for line in body.splitlines():
        m = ID_LINE.search(line)
        if m:
            t = int(m.group(1)) / 1000.0
            first = t if first is None else min(first, t)
            slot, build = int(m.group(2)), m.group(3).strip()
            continue
        m = SYNC_LINE.search(line)
        if m:
            t = int(m.group(1)) / 1000.0
            first = t if first is None else min(first, t)
            last = t if last is None else max(last, t)
            if slot is None:
                slot = int(m.group(2))
    if first is None:
        return None
    return {"utc_start": first, "utc_end": last if last is not None else first, "slot": slot, "build": build or ""}


def load_replays(data_dir):
    out = []
    for d in sorted(glob.glob(os.path.join(data_dir, "replays", "[0-9]" * 8))) + [os.path.join(data_dir, "replays", "keep")]:
        for p in glob.glob(os.path.join(d, "*.json")):
            j = read_json(p)
            if isinstance(j, dict) and j.get("sid") and j.get("start_unix") is not None:
                out.append((p, j))
    return out


def norm(s):
    return re.sub(r"\s+", " ", str(s or "")).strip().casefold()


def best_replay(lg, replays):
    """The recording whose window overlaps the log's and whose roster holds the player (the slot's name counts most)."""
    s, e = lg["utc_start"], lg["utc_end"]
    name = norm(lg.get("name"))
    if not name:
        return None
    best = None
    for p, j in replays:
        a = j["start_unix"] - 5
        b = j["start_unix"] + (j.get("dur_s") or 0) + 5
        ov = min(e, b) - max(s, a)
        if ov < 0:
            continue
        roster = j.get("roster") or {}
        slots = [k for k, v in roster.items() if norm(v.get("name")) == name]
        if not slots:
            continue
        score = (1 if lg.get("slot") is not None and str(lg["slot"]) in slots else 0, ov)
        if best is None or score > best[0]:
            best = (score, p, j, slots)
    return best


def link_logs(cfg, dry):
    data_dir = cfg["data_dir"]
    br = cfg.get("brotli", "brotli")
    replays = None
    todo = []
    for jp in sorted(glob.glob(os.path.join(data_dir, "matchlogs", "[0-9]" * 8, "*.json"))):
        lg = read_json(jp)
        if not isinstance(lg, dict) or lg.get("sid") or lg.get("parse_failed"):
            continue
        todo.append((jp, lg))
    if not todo:
        return
    have_br = shutil.which(br) is not None
    if not have_br and any(lg.get("utc_start") is None for _, lg in todo):
        log("match logs: %r not found, logs without a parsed window are not linked" % br)
    for jp, lg in todo:
        if lg.get("utc_start") is None:
            if not have_br:
                continue
            lp = jp[:-5] + ".log.br"
            r = run([br, "-d", "-c", lp])
            if r.returncode != 0:
                log("match log %s: brotli failed, not linked" % os.path.basename(jp))
                if not dry:
                    lg["parse_failed"] = True
                    write_json(jp, lg)
                continue
            info = parse_match_log(r.stdout.decode("utf-8", "replace"))
            if not info:
                log("match log %s: no match start / id line, not linked" % os.path.basename(jp))
                if not dry:
                    lg["parse_failed"] = True
                    write_json(jp, lg)
                continue
            lg.update(info)
            if not dry:
                write_json(jp, lg)
        if replays is None:
            replays = load_replays(data_dir)
        hit = best_replay(lg, replays)
        if not hit:
            continue
        _, rp, rj, slots = hit
        day = os.path.basename(os.path.dirname(jp))
        entry = {"slot": int(slots[0]) if lg.get("slot") is None or str(lg["slot"]) not in slots else lg["slot"], "name": lg.get("name", ""),
                 "file": "matchlogs/%s/%s" % (day, os.path.basename(jp)[:-5] + ".log.br")}
        log("match log %s -> %s-%s (slot %s)" % (os.path.basename(jp), rj["sid"], rj["gen"], entry["slot"]))
        if dry:
            continue
        lg["sid"], lg["gen"] = rj["sid"], rj["gen"]
        write_json(jp, lg)
        rj.setdefault("logs", [])
        if not any(x.get("file") == entry["file"] for x in rj["logs"]):
            rj["logs"].append(entry)
        write_json(rp, rj)


# ---- sweep ------------------------------------------------------------------------------------------------------------------

def sweep(cfg, dry, now):
    data_dir = cfg["data_dir"]
    today = datetime.datetime.utcfromtimestamp(now).date()

    def age_days(name):
        try:
            return (today - datetime.datetime.strptime(name, "%Y%m%d").date()).days
        except ValueError:
            return -1

    kept_keys = set()
    kd = os.path.join(data_dir, "replays", "keep")
    for p in glob.glob(os.path.join(kd, "*.json")):
        kept_keys.add(os.path.basename(p)[:-5])
    for d in glob.glob(os.path.join(data_dir, "replays", "[0-9]" * 8)):
        if age_days(os.path.basename(d)) > KEEP_DAYS_SHORT:
            log("sweep: replays/%s" % os.path.basename(d))
            if not dry:
                shutil.rmtree(d, ignore_errors=True)
    for d in glob.glob(os.path.join(data_dir, "matchlogs", "[0-9]" * 8)):
        age = age_days(os.path.basename(d))
        if age <= KEEP_DAYS_SHORT:
            continue
        for jp in glob.glob(os.path.join(d, "*.json")):
            lg = read_json(jp) or {}
            if age <= KEEP_DAYS_KEPT and lg.get("sid") and "%s-%s" % (lg["sid"], lg.get("gen")) in kept_keys:
                continue  # a log of a kept match stays as long as the match does
            log("sweep: %s" % os.path.relpath(jp, data_dir))
            if not dry:
                for f in (jp, jp[:-5] + ".log.br"):
                    try:
                        os.remove(f)
                    except OSError:
                        pass
        if not dry:
            try:
                os.rmdir(d)
            except OSError:
                pass
    for p in glob.glob(os.path.join(kd, "*")):
        try:
            if now - os.path.getmtime(p) > KEEP_DAYS_KEPT * 86400:
                log("sweep: replays/keep/%s" % os.path.basename(p))
                if not dry:
                    os.remove(p)
        except OSError:
            pass


def try_lock(path):
    """An exclusive lock for this run (so a slow run and the next cron start never overlap); None if held. No-op without fcntl."""
    f = open(path, "a")
    try:
        import fcntl
        fcntl.flock(f, fcntl.LOCK_EX | fcntl.LOCK_NB)
    except ImportError:
        pass
    except OSError:
        f.close()
        return None
    return f


def main(argv=None):
    ap = argparse.ArgumentParser(description=__doc__.split("\n")[0])
    ap.add_argument("config", help="JSON config file")
    ap.add_argument("--dry-run", action="store_true", help="list what would happen, change nothing (no copy, no delete, no write)")
    a = ap.parse_args(argv)
    with open(a.config, encoding="utf-8") as f:
        cfg = json.load(f)
    os.makedirs(os.path.join(cfg["data_dir"], "replays"), exist_ok=True)
    lock = try_lock(os.path.join(cfg["data_dir"], "replays", ".pull.lock"))
    if lock is None:
        log("another run is active, exiting")
        return 0
    now = time.time()
    pull_boxes(cfg, a.dry_run, now)
    link_logs(cfg, a.dry_run)
    sweep(cfg, a.dry_run, now)
    return 0


if __name__ == "__main__":
    sys.exit(main())
