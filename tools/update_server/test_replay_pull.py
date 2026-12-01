"""replay_pull: fake box (a local folder + a fake matchd control port), fake matchd-replay and copy/delete commands.
With T2R_TEST_MATCHD_REPLAY (the real matchd-replay binary) and T2R_TEST_REC (a folder of real .t2rr files) the real tool is used too."""
import json
import os
import shutil
import socket
import subprocess
import sys
import tempfile
import threading
import time
import unittest

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import replay_pull  # noqa: E402

HAVE_XZ = shutil.which("xz") is not None
HAVE_BROTLI = shutil.which("brotli") is not None

FAKE_REPLAY = """import sys
a = sys.argv[1:]
txt = open(a[1], "rb").read().decode("utf-8")
first, _, rest = txt.partition("\\n")
if not first.startswith("{"):
    sys.exit(2)
sys.stdout.write(first + "\\n" if a[0] == "info" else rest)
"""
FAKE_CP = "import shutil, sys\nshutil.copyfile(sys.argv[1], sys.argv[2])\n"
FAKE_RM = "import os, sys\nos.remove(sys.argv[1])\n"


class ControlServer(threading.Thread):
    """Answers the auth line + {"op":"rec_list"} like matchd's control port."""

    def __init__(self, secret, files):
        super().__init__(daemon=True)
        self.secret, self.files = secret, files
        self.srv = socket.socket()
        self.srv.bind(("127.0.0.1", 0))
        self.srv.listen(4)
        self.port = self.srv.getsockname()[1]
        self.seen_auth = []

    def run(self):
        while True:
            try:
                c, _ = self.srv.accept()
            except OSError:
                return
            f = c.makefile("rwb")
            auth = json.loads(f.readline())
            self.seen_auth.append(auth.get("auth"))
            if auth.get("auth") == self.secret:
                req = json.loads(f.readline())
                if req.get("op") == "rec_list":
                    ents = [{"file": p, "bytes": os.path.getsize(p)} for p in self.files()]
                    f.write((json.dumps({"ev": "rec_list", "on": True, "files": ents}) + "\n").encode())
                    f.flush()
            c.close()


def info_json(sid, gen, start, dur, roster):
    return json.dumps({"sid": sid, "gen": gen, "map": 19, "mode": "", "seed": "00", "dur_s": dur, "start_unix": start, "slots": 8,
                       "ended": "daemon", "roster": {str(k): {"name": n, "team": k % 2} for k, n in roster.items()},
                       "marks": [[6.0, 1, 1, 2]], "log_lines": 2, "kinds": {}})


@unittest.skipUnless(HAVE_XZ, "xz not installed")
class Pull(unittest.TestCase):
    def setUp(self):
        self.t = tempfile.mkdtemp(prefix="t2r-replay-pull-")
        j = lambda *p: os.path.join(self.t, *p).replace("\\", "/")  # noqa: E731
        self.j = j
        for d in ("box/keep", "data", "dlog"):
            os.makedirs(j(d))
        for n, src in (("replay.py", FAKE_REPLAY), ("cp.py", FAKE_CP), ("rm.py", FAKE_RM)):
            with open(j(n), "w") as f:
                f.write(src)
        with open(j("secret"), "w") as f:
            f.write("s3cret\n")
        self.now = time.time()
        self.start = int(self.now - 1800)
        self.rec = lambda sid, gen, d, keep=False: self._rec(sid, gen, d, keep)
        self.srv = ControlServer("s3cret", self._box_files)
        self.srv.start()
        with open(j("dlog/daemon.log"), "w") as f:
            f.write("[01:00:00] DEDICATED join 0000abcd by ('10.1.2.3', 5000) slot 3 Bob\n[01:00:01] PING ('10.1.2.3', 5000) 40 ms\n"
                    "[01:00:02] unrelated 1111eeee\n[01:00:03] DEDICATED end 0000abcd\n")
        self.cfg = {
            "data_dir": j("data"), "daemon_log_dir": j("dlog"), "xz": "xz", "brotli": "brotli",
            "matchd_replay": [sys.executable, j("replay.py")],
            "boxes": [{"name": "testbox", "host": "box.invalid", "control_host": "127.0.0.1", "port": self.srv.port,
                       "secret_file": j("secret"), "rec_dir": j("box"),
                       "fetch": [sys.executable, j("cp.py"), "{path}", "{dest}"],
                       "remove": [sys.executable, j("rm.py"), "{path}"]}],
        }
        self.cfgfile = j("cfg.json")
        with open(self.cfgfile, "w") as f:
            json.dump(self.cfg, f)

    def tearDown(self):
        self.srv.srv.close()
        shutil.rmtree(self.t, ignore_errors=True)

    def _box_files(self):
        out = []
        for d in (self.j("box"), self.j("box/keep")):
            out += [d + "/" + n for n in sorted(os.listdir(d)) if n.endswith(".t2rr") or n.endswith(".t2rr.part")]
        return out

    def _rec(self, sid, gen, roster, keep=False, dur=600, name=None):
        d = self.j("box/keep") if keep else self.j("box")
        p = "%s/%s-%s-%d.t2rr" % (d, sid, gen, self.start) if name is None else d + "/" + name
        with open(p, "w") as f:
            f.write(info_json(sid, gen, self.start, dur, roster) + "\n00:00.0 created\n00:01.0 slot 3 joined\n")
        return p

    def run_job(self, *extra):
        out = subprocess.run([sys.executable, os.path.join(os.path.dirname(os.path.abspath(__file__)), "replay_pull.py"), self.cfgfile, *extra],
                             stdout=subprocess.PIPE, stderr=subprocess.PIPE, text=True)
        self.assertEqual(out.returncode, 0, out.stderr)
        return out.stdout

    def day(self):
        return replay_pull.utc_day(self.start)

    def test_pull_store_and_delete(self):
        box = self.rec("0000abcd", "00000001", {0: "Alice", 3: "Bob"})
        self._rec("0000abcd", "00000002", {0: "A"}, name="0000abcd-00000002-5.t2rr.part")
        kept = self.rec("00000005", "00000001", {0: "Kay"}, keep=True)
        out = self.run_job()
        self.assertEqual(self.srv.seen_auth[0], "s3cret")
        d = self.j("data/replays/" + self.day())
        for suffix in (".t2rr.xz", ".json", ".daemon.txt.xz", ".matchd.txt.xz"):
            self.assertTrue(os.path.exists(d + "/0000abcd-00000001" + suffix), suffix + "\n" + out)
        self.assertEqual(subprocess.run(["xz", "-t", d + "/0000abcd-00000001.t2rr.xz"]).returncode, 0)
        meta = json.load(open(d + "/0000abcd-00000001.json"))
        self.assertEqual((meta["box"], meta["kept"], meta["logs"], meta["sid"]), ("testbox", False, [], "0000abcd"))
        self.assertEqual(meta["size_xz"], os.path.getsize(d + "/0000abcd-00000001.t2rr.xz"))
        self.assertGreater(meta["size_raw"], 100)
        dl = subprocess.run(["xz", "-dc", d + "/0000abcd-00000001.daemon.txt.xz"], stdout=subprocess.PIPE, text=True).stdout
        self.assertIn("by ('IP', 5000) slot 3 Bob", dl.replace("IP", "IP"))
        self.assertNotIn("10.1.2.3", dl)
        self.assertNotIn("1111eeee", dl)
        self.assertNotIn("PING", dl)
        ml = subprocess.run(["xz", "-dc", d + "/0000abcd-00000001.matchd.txt.xz"], stdout=subprocess.PIPE, text=True).stdout
        self.assertIn("created", ml)
        self.assertFalse(os.path.exists(box), "box copy deleted")
        self.assertTrue(os.path.exists(self.j("box/0000abcd-00000002-5.t2rr.part")), "live file untouched")
        self.assertFalse(os.path.exists(kept))
        kd = self.j("data/replays/keep")
        self.assertTrue(os.path.exists(kd + "/00000005-00000001.t2rr.xz"))
        self.assertTrue(json.load(open(kd + "/00000005-00000001.json"))["kept"])
        self.assertFalse(os.path.exists(self.j("data/replays/.tmp/" + os.path.basename(box))))
        # second run: nothing left to do
        self.assertIn("box testbox: 0 finished", self.run_job())

    def test_dry_run_changes_nothing(self):
        box = self.rec("0000abcd", "00000001", {0: "Alice"})
        out = self.run_job("--dry-run")
        self.assertIn("would pull", out)
        self.assertTrue(os.path.exists(box))
        self.assertFalse(os.path.exists(self.j("data/replays/" + self.day())))

    def test_failed_fetch_and_bad_size_keep_box_copy(self):
        box = self.rec("0000abcd", "00000001", {0: "Alice"})
        self.cfg["boxes"][0]["fetch"] = [sys.executable, "-c", "import sys; sys.exit(1)", "{path}", "{dest}"]
        json.dump(self.cfg, open(self.cfgfile, "w"))
        self.assertIn("fetch failed", self.run_job())
        self.assertTrue(os.path.exists(box))
        self.cfg["boxes"][0]["fetch"] = [sys.executable, "-c", "import sys; open(sys.argv[2], 'wb').write(b'short')", "{path}", "{dest}"]
        json.dump(self.cfg, open(self.cfgfile, "w"))
        self.assertIn("retry later", self.run_job())
        self.assertTrue(os.path.exists(box))
        self.assertFalse(os.path.exists(self.j("data/replays/" + self.day() + "/0000abcd-00000001.json")))

    def test_unreadable_recording_stays_on_box(self):
        p = self.j("box/0000abcd-00000001-7.t2rr")
        with open(p, "w") as f:
            f.write("garbage")
        self.assertIn("info failed", self.run_job())
        self.assertTrue(os.path.exists(p))

    def test_stored_then_kept_moves_into_keep(self):
        box = self.rec("0000abcd", "00000001", {0: "Alice"})
        self.run_job()
        self.assertTrue(os.path.exists(self.j("data/replays/%s/0000abcd-00000001.json" % self.day())))
        shutil.copy(self.j("data/replays/%s/0000abcd-00000001.t2rr.xz" % self.day()), self.j("x.xz"))
        # the box still holds a (kept) copy, e.g. a restart between store and delete
        self.rec("0000abcd", "00000001", {0: "Alice"}, keep=True)
        out = self.run_job()
        self.assertIn("box copy deleted", out)
        kd = self.j("data/replays/keep")
        self.assertTrue(json.load(open(kd + "/0000abcd-00000001.json"))["kept"])
        self.assertFalse(os.path.exists(self.j("data/replays/%s/0000abcd-00000001.json" % self.day())))
        self.assertFalse(os.path.exists(box))

    def test_sweep(self):
        now = time.time()
        old = replay_pull.utc_day(now - 9 * 86400)
        new = replay_pull.utc_day(now - 2 * 86400)
        for r in ("replays", "matchlogs"):
            for d in (old, new):
                os.makedirs(self.j("data/%s/%s" % (r, d)))
                open(self.j("data/%s/%s/a.json" % (r, d)), "w").write("{}")
        os.makedirs(self.j("data/replays/keep"), exist_ok=True)
        for n, age in (("k-old.json", 61), ("k-new.json", 30)):
            p = self.j("data/replays/keep/" + n)
            open(p, "w").write("{}")
            os.utime(p, (now - age * 86400,) * 2)
        # a log of a kept match outlives the 7 days
        open(self.j("data/replays/keep/00000005-00000001.json"), "w").write("{}")
        open(self.j("data/matchlogs/%s/b.json" % old), "w").write(json.dumps({"sid": "00000005", "gen": "00000001"}))
        open(self.j("data/matchlogs/%s/b.log.br" % old), "w").write("x")
        self.run_job()
        self.assertFalse(os.path.exists(self.j("data/replays/" + old)))
        self.assertTrue(os.path.exists(self.j("data/replays/" + new + "/a.json")))
        self.assertFalse(os.path.exists(self.j("data/matchlogs/%s/a.json" % old)))
        self.assertTrue(os.path.exists(self.j("data/matchlogs/%s/b.log.br" % old)))
        self.assertTrue(os.path.exists(self.j("data/matchlogs/%s/a.json" % new)))
        self.assertFalse(os.path.exists(self.j("data/replays/keep/k-old.json")))
        self.assertTrue(os.path.exists(self.j("data/replays/keep/k-new.json")))

    @unittest.skipUnless(HAVE_BROTLI, "brotli not installed")
    def test_link_logs(self):
        self.rec("0000abcd", "00000001", {0: "Alice", 3: "Bob"})
        self.run_job()
        t0 = self.start + 30

        def upload(name, steam, slot, id_, lines_utc, base=t0):
            txt = ("[10] old pre-roll\n[11] mlsync: utc %d slot 0 frame 1\n---- match start ----\n[12] match log id: utc %d slot %d build Dec  1 2026 12:00:00 (release)\n"
                   % (self.start - 99999000, base * 1000, slot))
            for k, u in enumerate(lines_utc):
                txt += "[%d] mlsync: utc %d slot %d frame %d\n" % (20 + k, u * 1000, slot, 100 * k)
            txt += "---- match log closed (end) ----\n"
            day = replay_pull.utc_day(time.time())
            d = self.j("data/matchlogs/" + day)
            os.makedirs(d, exist_ok=True)
            br = subprocess.run(["brotli", "-c", "-q", "5"], input=txt.encode(), stdout=subprocess.PIPE).stdout
            open("%s/%s.log.br" % (d, id_), "wb").write(br)
            json.dump({"id": id_, "name": name, "steam": steam, "utc_start": None, "utc_end": None, "slot": None, "build": None, "sid": None, "gen": None},
                      open("%s/%s.json" % (d, id_), "w"))
            return d

        d = upload("bob", "76561190000000001", 3, "100000-aa", [t0 + 2, t0 + 4, t0 + 60])
        upload("Mallory", "", 5, "100001-bb", [t0 + 2, t0 + 4])                 # not in the roster
        upload("Alice", "", 0, "100002-cc", [t0 + 100000, t0 + 100002], base=t0 + 100000)         # after the match
        out = self.run_job()
        lg = json.load(open(d + "/100000-aa.json"))
        self.assertEqual((lg["sid"], lg["gen"], lg["slot"]), ("0000abcd", "00000001", 3))
        self.assertEqual(lg["build"], "Dec  1 2026 12:00:00 (release)")
        self.assertEqual((lg["utc_start"], lg["utc_end"]), (t0, t0 + 60))
        self.assertIsNone(json.load(open(d + "/100001-bb.json"))["sid"])
        self.assertIsNone(json.load(open(d + "/100002-cc.json"))["sid"])
        rj = json.load(open(self.j("data/replays/%s/0000abcd-00000001.json" % self.day())))
        self.assertEqual(len(rj["logs"]), 1)
        self.assertEqual(rj["logs"][0]["slot"], 3)
        self.assertTrue(rj["logs"][0]["file"].endswith("/100000-aa.log.br"))
        self.run_job()  # idempotent
        rj = json.load(open(self.j("data/replays/%s/0000abcd-00000001.json" % self.day())))
        self.assertEqual(len(rj["logs"]), 1, out)


class Units(unittest.TestCase):
    def test_parse_match_log(self):
        txt = "x\nmlsync: utc 1000 slot 1 frame 1\n---- match start ----\nmlsync: utc 5000 slot 2 frame 9\n[1] match log id: utc 4000 slot 2 build a  b (c)\nmlsync: utc 9000 slot 2 frame 99\n"
        r = replay_pull.parse_match_log(txt)
        self.assertEqual((r["utc_start"], r["utc_end"], r["slot"], r["build"]), (4.0, 9.0, 2, "a  b (c)"))
        self.assertIsNone(replay_pull.parse_match_log("no start here\n"))
        self.assertIsNone(replay_pull.parse_match_log("---- match start ----\nnothing\n"))

    def test_rec_list_shapes(self):
        a = replay_pull.parse_rec_list({"ev": "rec_list", "files": [{"file": "/r/x.t2rr", "bytes": 5}, {"file": "/r/y.t2rr.part", "bytes": 1},
                                                                   {"file": "/r/keep/z.t2rr", "bytes": 7}]})
        self.assertEqual([(e["file"], e["keep"]) for e in a], [("/r/x.t2rr", False), ("/r/keep/z.t2rr", True)])
        b = replay_pull.parse_rec_list({"live": [], "done": [{"file": "/r/x.t2rr", "size": 5}], "keep": [{"file": "/r/k/z.t2rr", "size": 7}]})
        self.assertEqual([(e["size"], e["keep"]) for e in b], [(5, False), (7, True)])


REAL = os.environ.get("T2R_TEST_MATCHD_REPLAY")
REC = os.environ.get("T2R_TEST_REC")


class DaemonLines(unittest.TestCase):
    def test_lines_of_this_match_only(self):
        """The same lineup's matches share the sid: the "MATCH dedicated <mid> ... sid <sid>" line nearest the start picks the match."""
        t = tempfile.mkdtemp(prefix="rp-dl-")
        try:
            start = int(time.time()) - 3000

            def ts(off):
                s = (start + off) % 86400
                return "[%02d:%02d:%02d]" % (s // 3600, s // 60 % 60, s % 60)

            sid = "f099c005"
            lines = [
                ts(-900) + " MATCH formed aaaa1111 ['B', 'A'] supply-raid",
                ts(-900) + " MATCH dedicated aaaa1111 region loc sid " + sid,
                ts(-899) + " DEDICATED sync " + sid + " loc map 5 mode - roster {}",
                ts(-860) + " DEDICATED matchd closed " + sid + " (daemon)",
                ts(-850) + " CLAN day B mid aaaa1111 parts 0",
                ts(0) + " MATCH formed bbbb2222 ['B', 'A'] supply-raid",
                ts(0) + " MATCH dedicated bbbb2222 region loc sid " + sid,
                ts(7) + " DEDICATED sync " + sid + " loc map 3 mode supply-raid roster {}",
                ts(30) + " EVT game-start bbbb2222 map to1-shipyard from 10.1.2.3:5000",
                ts(330) + " MATCH-END (dedicated) bbbb2222 winner team 2 why time up",
                ts(333) + " DEDICATED matchd closed " + sid + " (daemon)",
                ts(338) + " CLAN day A mid bbbb2222 parts 0",
                ts(400) + " MATCH dedicated cccc3333 region loc sid " + sid,
                ts(401) + " DEDICATED sync " + sid + " loc map 9 mode - roster {}",
            ]
            with open(os.path.join(t, "daemon.log"), "w") as f:
                f.write("\n".join(lines) + "\n")
            got = "".join(replay_pull.sid_lines({"daemon_log_dir": t}, sid, start))
            for want in ("MATCH formed bbbb2222", "map 3 mode supply-raid", "game-start bbbb2222", "MATCH-END (dedicated) bbbb2222", "CLAN day A mid bbbb2222"):
                self.assertIn(want, got)
            self.assertEqual(got.count("matchd closed"), 1, got)
            for gone in ("aaaa1111", "cccc3333", "map 5", "map 9", "10.1.2.3"):
                self.assertNotIn(gone, got)
            # no "MATCH dedicated" line near the start (an older daemon): every sid line, as before
            got_old = "".join(replay_pull.sid_lines({"daemon_log_dir": t}, sid, start - 20000))
            self.assertIn("map 5", got_old)
            self.assertIn("map 9", got_old)
        finally:
            shutil.rmtree(t, ignore_errors=True)


@unittest.skipUnless(HAVE_XZ and REAL and REC, "set T2R_TEST_MATCHD_REPLAY and T2R_TEST_REC for the real-recording test")
class Real(unittest.TestCase):
    def test_real_recordings(self):
        t = tempfile.mkdtemp(prefix="t2r-replay-real-")
        try:
            box = os.path.join(t, "box").replace("\\", "/")
            os.makedirs(box)
            files = sorted(f for f in os.listdir(REC) if f.endswith(".t2rr"))[:1]
            for f in files:
                shutil.copy(os.path.join(REC, f), "%s/00c0ffee-00000005-%d.t2rr" % (box, int(time.time())))
            srv = ControlServer("k", lambda: ["%s/%s" % (box, n) for n in os.listdir(box)])
            srv.start()
            open(os.path.join(t, "secret"), "w").write("k")
            cp = os.path.join(t, "cp.py")
            open(cp, "w").write(FAKE_CP)
            rm = os.path.join(t, "rm.py")
            open(rm, "w").write(FAKE_RM)
            cfg = {"data_dir": os.path.join(t, "data"), "matchd_replay": REAL,
                   "boxes": [{"name": "b", "host": "h", "control_host": "127.0.0.1", "port": srv.port, "secret_file": os.path.join(t, "secret"),
                              "rec_dir": box, "fetch": [sys.executable, cp, "{path}", "{dest}"], "remove": [sys.executable, rm, "{path}"]}]}
            c = os.path.join(t, "c.json")
            json.dump(cfg, open(c, "w"))
            out = subprocess.run([sys.executable, os.path.join(os.path.dirname(os.path.abspath(__file__)), "replay_pull.py"), c],
                                 stdout=subprocess.PIPE, text=True).stdout
            self.assertIn("box copy deleted", out)
            self.assertEqual(os.listdir(box), [])
            found = [os.path.join(r, f) for r, _, fs in os.walk(os.path.join(t, "data")) for f in fs if f.endswith(".json")]
            self.assertEqual(len(found), 1)
            meta = json.load(open(found[0]))
            self.assertEqual(meta["sid"], "00c0ffee")
            self.assertTrue(meta["roster"])
            srv.srv.close()
        finally:
            shutil.rmtree(t, ignore_errors=True)


if __name__ == "__main__":
    unittest.main()
