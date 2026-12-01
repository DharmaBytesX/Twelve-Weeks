"""Positions-only import of a SceneEditor-saved map pak: moves the markers you dragged and NOTHING else.

  python tools/maps/editor_positions.py <key|all>              # DRY RUN: one line per moved marker, old -> new position (default pak maps-edit/<key>/<key>.pak)
  python tools/maps/editor_positions.py <key|all> --apply      # write exactly those position (and, for rotated markers, yaw) values
  python tools/maps/editor_positions.py <key> <saved.pak> ...  # another file than the default
  python tools/maps/editor_positions.py <key|all> --fill       # ADD the marker groups an older editor pak lacks (interrogation safes, satchels, item spots); never moves/removes anything
  --vs-data   compare the pak with the data files instead of <key>.baseline.pak (default when a baseline exists: the baseline = what the markers were when the pak was prepared, so
              a pak older than the data, deleted / renumbered markers and re-placed data can never shift a position onto the wrong entry)
  --no-rebuild  do not rebuild the level pak after an SP-map move (tests)
  --dir DIR   maps-edit folder (default $T2R_MAPS_EDIT, else <repo>/maps-edit)

What is read (by marker NAME and number only; added / deleted / renamed / re-arted markers and every prop are ignored and reported):
  player, to1-t0/t1-intro-spawn-point-N, to1-spawn-point-N, to1-supplybox-N   -> data/<key>-spawns.json  (respawns past the list -> data/<key>-respawns-gen.json)
                                                                                 stock maps: the same markers in tools/features/levels/to1-pvp-<pak>-ingame.pak
  to1-lockbox-tT-N   -> data/<key>-lockboxes.json teams[T][N-1] (pos + yaw_deg); stock maps: tools/interrogation_lockboxes.json row
                        then tools/interrogation_lockboxes.json + tools/ext/lockboxes.h are rewritten (no --replan, nothing recomputed)
  random-spot-N / loot-spot-N (+ item markers)  -> data/<key>-itemspots.json spots[N-1] (pos, quat, item offsets) + tools/ext/itemspots.h
  random-satchel-N   -> data/<key>-satchels.json spots[N-1]
Every other field of every file stays byte-identical (the json is re-serialised in the file's own format, which is checked to reproduce the untouched file
exactly; a file that would not round-trip is refused). After a spawn/box/intro move the level pak is rebuilt with the existing writer (sp_maps.py pak <key>).
Health kits, props and vehicles are NOT touched here (editor_apply.py handles those).
"""
import json
import math
import os
import re
import shutil
import subprocess
import sys
import tempfile

HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, HERE)
sys.path.insert(0, os.path.dirname(HERE))
import t2rtmp  # noqa: E402,F401
import editor_import as EI  # noqa: E402
import editor_prepare as EP  # noqa: E402

ROOT = os.path.dirname(os.path.dirname(HERE))
DATA = EI.DATA
YAW_TOL = 0.5          # degrees (lockbox yaw_deg is kept to 0.1)
RX_SATCHEL = re.compile(r"^random-satchel-(\d+)$")
RX_ITEMPOS = re.compile(r"^to1-supplybox-(\d+)-itempos-(\d+)$")


# ------------------------------------------------------------------ format-preserving json
class JFile:
    """a json file re-written in its own format; the format is verified against the untouched file"""
    cache = {}

    def __init__(self, path):
        self.path = path
        self.raw = open(path, "rb").read().decode("utf-8")
        self.obj = json.loads(self.raw)
        self.fmt = None
        for ind in (1, 2, None):
            for nl in ("", "\n"):
                for crlf in (False, True):
                    for ea in (True, False):
                        if self._dump(self.obj, ind, nl, crlf, ea) == self.raw and self.fmt is None:
                            self.fmt = (ind, nl, crlf, ea)
        if self.fmt is None:
            raise SystemExit(f"{path}: json does not round-trip byte-identically with json.dump (indent 1/2/none) - refusing to rewrite it")

    @staticmethod
    def _dump(obj, ind, nl, crlf, ea):
        s = json.dumps(obj, indent=ind, ensure_ascii=ea) + nl
        return s.replace("\n", "\r\n") if crlf else s

    def text(self):
        return self._dump(self.obj, *self.fmt)

    def save(self):
        t = self.text()
        if t != self.raw:
            with open(self.path, "wb") as f:
                f.write(t.encode("utf-8"))
            self.raw = t
            return True
        return False

    @classmethod
    def get(cls, path):
        if path not in cls.cache:
            cls.cache[path] = cls(path)
        return cls.cache[path]


def jget(path):
    return JFile.get(path) if os.path.exists(path) else None


# ------------------------------------------------------------------ moves
class Move:
    def __init__(self, cat, label, old, new, apply, old_yaw=None, new_yaw=None, note=""):
        self.cat, self.label, self.old, self.new, self.apply = cat, label, old, new, apply
        self.old_yaw, self.new_yaw, self.note = old_yaw, new_yaw, note

    def line(self):
        d = math.dist(self.old, self.new)
        bits = []
        if d > EI.POS_TOL:
            bits.append(f"moved {d:.2f} m")
        if self.note.startswith("(turned"):
            bits.append(self.note.strip("()"))
            self.note = ""
        if self.new_yaw is not None and self.old_yaw is not None:
            dy = abs(((self.old_yaw - self.new_yaw + 180.0) % 360.0) - 180.0)
            if dy > YAW_TOL:
                bits.append(f"yaw {self.old_yaw:.1f} -> {self.new_yaw:.1f}")
        f = "({:.3f} {:.3f} {:.3f})"
        return f"{self.label}: {f.format(*self.old)} -> {f.format(*self.new)}  [{', '.join(bits)}]" + (f"  {self.note}" if self.note else "")


def yaw_deg(q):
    return round(math.degrees(2 * math.atan2(q[1], q[3])) % 360.0, 1)


def pose_changed(old, new):
    """old / new: {pos, quat?}: (position moved, rotation changed)"""
    d = math.dist(old["pos"], new["pos"])
    a = EI.ang(old["quat"], new["quat"]) if "quat" in old and "quat" in new else 0.0
    return d > EI.POS_TOL, a > EI.ANG_TOL


CONFLICTS = []        # human-readable skipped markers (data moved on since the pak was prepared / numbering not trustworthy)


def trusted(cat, entries, markers, ref):
    """name -> entry mapping is only trusted when the pak was prepared from the data that is there now (baseline marker == data entry) or, without a
    baseline, when the marker numbers are exactly 1..len(entries)"""
    if ref is not None:
        return True
    if sorted(markers) == list(range(1, len(entries) + 1)):
        return True
    CONFLICTS.append(f"{cat}: the pak has marker numbers {sorted(markers)[:14]}{'...' if len(markers) > 14 else ''} for {len(entries)} data entries - numbering differs, nothing imported for this group "
                     f"(run --fill/editor_prepare.py for a fresh pak, or pass the baseline)")
    return False


def slot_moves(cat, label, entries, markers, jf, ref=None):
    """entries: list of {pos, quat?} in the json (item i = marker number i+1); markers: {number: spawner}; ref: {number: spawner} of the baseline pak or None"""
    out = []
    if not trusted(cat, entries, markers, ref):
        return out
    for n, s in sorted(markers.items()):
        if n < 1 or n > len(entries):
            continue
        o = entries[n - 1]
        base = o
        if ref is not None:
            base = ref.get(n)
            if base is None:
                continue                                   # a marker added in the editor: not imported here
            if math.dist(o["pos"], base["pos"]) > 0.05:
                if not any(pose_changed(o, s)) and "quat" not in o or (math.dist(o["pos"], s["pos"]) <= EI.POS_TOL and ("quat" not in o or not pose_changed(o, s)[1])):
                    continue                               # already imported earlier
                if pose_changed(base, s)[0] or pose_changed(base, s)[1]:
                    CONFLICTS.append(f"{label}{n}: moved in the pak, but its data entry is not where the pak was prepared ({o['pos']} vs {EI.r3(base['pos'])}) - data changed since, skipped")
                continue
        pm, rm = pose_changed(base, s)
        if not (pm or rm):
            continue

        def ap(o=o, s=s, pm=pm, rm=rm, jf=jf):
            if pm:
                o["pos"] = EI.r3(s["pos"])
            if rm and "quat" in o:
                o["quat"] = EI.r6(s["quat"])
            jf.dirty = True
        out.append(Move(cat, f"{label}{n}", o["pos"], s["pos"], ap, note=("(turned %.1f deg)" % EI.ang(base["quat"], s["quat"])) if rm and "quat" in o else ""))
    return out


def lockbox_moves(key, cl, rc):
    out = []
    marks, rmarks = {}, {}
    for src, dst in ((cl, marks), (rc, rmarks)):
        for s in (src["lockbox"] if src else []):
            m = EI.RX_LOCKBOX.match(s["name"])
            dst[(int(m.group(1)), int(m.group(2)))] = s
    if not marks:
        return out
    YAWS = EP.lockbox_yaws(key)
    if key in EP.STOCK:
        import editor_stock
        idx = editor_stock.STOCK[key]["index"]
        jf = jget(os.path.join(ROOT, "tools", "interrogation_lockboxes.json"))
        teams = next(e for e in jf.obj if e["map"] == idx)["teams"]
    else:
        jf = jget(os.path.join(DATA, f"{key}-lockboxes.json"))
        if jf is None:
            return out
        teams = jf.obj["teams"]
    for (t, k), s in sorted(marks.items()):
        if t >= len(teams) or k < 1 or k > len(teams[t]):
            continue
        o = teams[t][k - 1]
        base = {"pos": o["pos"], "yaw": YAWS.get((t, k), (o.get("yaw_deg", 0.0), None))[0]}
        if rc is not None:
            r = rmarks.get((t, k))
            if r is None:
                continue
            base = {"pos": r["pos"], "yaw": yaw_deg(r["quat"])}
            if math.dist(o["pos"], r["pos"]) > 0.05 and math.dist(o["pos"], s["pos"]) <= EI.POS_TOL and abs(((o.get("yaw_deg", 0.0) - yaw_deg(s["quat"]) + 180.0) % 360.0) - 180.0) <= YAW_TOL:
                continue                                   # already imported earlier
            if math.dist(o["pos"], r["pos"]) > 0.05 and math.dist(r["pos"], s["pos"]) > EI.POS_TOL:
                CONFLICTS.append(f"Lockbox T{t} #{k}: moved in the pak, but its data entry is not where the pak was prepared - data changed since, skipped")
                continue
        d = math.dist(base["pos"], s["pos"])
        ny = yaw_deg(s["quat"])
        dy = abs(((base["yaw"] - ny + 180.0) % 360.0) - 180.0)
        if d <= EI.POS_TOL and dy <= YAW_TOL:
            continue                  # an entry without yaw_deg (stock maps) has an unset yaw: only a deliberate rotation writes one

        def ap(o=o, s=s, d=d, dy=dy, ny=ny, jf=jf):
            if d > EI.POS_TOL:
                o["pos"] = EI.r3(s["pos"])
            if dy > YAW_TOL:
                o["yaw_deg"] = ny
            jf.dirty = True
        out.append(Move("lockboxes", f"Lockbox T{t} #{k}", o["pos"], s["pos"], ap, base["yaw"], ny))
    return out


def spot_moves(key, dk, cl, rc):
    """item spots: the master (pos, quat) and the item marker offsets relative to it"""
    import itemspots as IS
    out = []
    jf = jget(os.path.join(DATA, f"{dk}-itemspots.json"))
    if jf is None or not cl["spot_m"]:
        return out
    spots = jf.obj["spots"]
    if not trusted("item spots", spots, cl["spot_m"], rc["spot_m"] if rc else None):
        return out
    new = {sp["names"][0]: sp for sp in EI.spots_from_pak(cl) if not sp.get("legacy")}
    refspots = {sp["names"][0]: sp for sp in EI.spots_from_pak(rc) if not sp.get("legacy")} if rc else {}
    for num, m in sorted(cl["spot_m"].items()):
        if num < 1 or num > len(spots):
            continue
        o = spots[num - 1]
        base, nbase = o, None
        if rc is not None:
            r = rc["spot_m"].get(num)
            if r is None:
                continue
            base, nbase = r, refspots.get(r["name"])
            if math.dist(o["pos"], r["pos"]) > 0.05 and math.dist(o["pos"], m["pos"]) <= EI.POS_TOL:
                continue                                   # already imported earlier
            if math.dist(o["pos"], r["pos"]) > 0.05 and pose_changed(r, m)[0]:
                CONFLICTS.append(f"Item spot #{num}: moved in the pak, but its data entry is not where the pak was prepared - data changed since, skipped")
                continue
        n = new.get(m["name"])
        pm, rm = pose_changed(base, m)
        changed_items = []
        if n is not None and "items" in o:
            for raw in o["items"]:
                ni = next((x for x in n["items"] if x["item"] == raw.get("item")), None)
                oi = next((x for x in nbase["items"] if x["item"] == raw.get("item")), None) if nbase else IS.norm_item(raw)
                if ni is not None and oi is not None and math.dist(ni["offset"], oi["offset"]) > EI.POS_TOL:
                    changed_items.append((raw, ni))
        if not (pm or rm or changed_items):
            continue

        def ap(o=o, m=m, pm=pm, rm=rm, ch=changed_items, jf=jf):
            if pm:
                o["pos"] = EI.r3(m["pos"])
            if rm:
                o["quat"] = EI.r6(m["quat"])
            for raw, ni in ch:
                if any(abs(v) > 1e-6 for v in ni["offset"]):
                    raw["offset"] = [round(float(v), 3) for v in ni["offset"]]
                else:
                    raw.pop("offset", None)
            jf.dirty = True
        note = f"(+{len(changed_items)} item offset(s))" if changed_items else ("(turned)" if rm and not pm else "")
        out.append(Move("itemspots", f"Item spot #{num}", o["pos"], m["pos"], ap, note=note))
    return out


def _satchels(cl):
    marks = {}
    for s in cl["random"]:
        m = RX_SATCHEL.match(s["name"])
        if m:
            marks[int(m.group(1))] = s
    return marks


def satchel_moves(dk, cl, rc):
    jf = jget(os.path.join(DATA, f"{dk}-satchels.json"))
    if jf is None:
        return []
    return slot_moves("satchels", "Satchel #", jf.obj["spots"], _satchels(cl), jf, _satchels(rc) if rc else None)


# ------------------------------------------------------------------ SP maps (data/<key>-spawns.json) and stock maps (level pak)
def sp_moves(key, cl, rc):
    jf = jget(os.path.join(DATA, f"{key}-spawns.json"))
    sp = jf.obj
    out = []
    if sp.get("player") and cl["player"] is not None:
        ref = {1: rc["player"]} if rc and rc["player"] else (None if not rc else {})
        out += [Move(m.cat, "Player start", m.old, m.new, m.apply, note=m.note) for m in slot_moves("player", "Player start ", [sp["player"]], {1: cl["player"]}, jf, ref)]
    for t in (0, 1):
        out += slot_moves(f"intro{t}", f"Intro T{t} #", sp.get(f"intro{t}", []), cl["intro"][t], jf, rc["intro"][t] if rc else None)
    n_user = len(sp.get("respawns", []))
    gf = jget(os.path.join(DATA, f"{key}-respawns-gen.json"))
    out += slot_moves("respawns", "Respawn #", sp.get("respawns", []), {n: s for n, s in cl["resp"].items() if n <= n_user}, jf,
                      {n: s for n, s in rc["resp"].items() if n <= n_user} if rc else None)
    if gf is not None and gf.obj.get("respawns"):
        gen = gf.obj["respawns"]
        for n, s in sorted(cl["resp"].items()):
            k = n - n_user - 1
            if 0 <= k < len(gen):
                r = {1: rc["resp"][n]} if rc and n in rc["resp"] else (None if not rc else {})
                out += slot_moves("respawns", f"Respawn #{n} (generated) ", [gen[k]], {1: s}, gf, r)
    out += slot_moves("boxes", "Supply box #", sp.get("boxes", []), cl["box"], jf, rc["box"] if rc else None)
    return out


def stock_moves(key, cl, rc):
    """markers of the stock level pak by name; apply() queues pak ops (STOCK_OPS[key]). The reference is the baseline pak when given, else the level pak itself."""
    import editor_stock
    orig = EI.classify(EI.read_pak(editor_stock.level_pak(key)))
    ref = rc or orig
    ops = STOCK_OPS.setdefault(key, {"move": [], "place": []})
    items = {}
    for s in orig["items"]:
        m = RX_ITEMPOS.match(s["name"])
        items.setdefault(int(m.group(1)), []).append(s)
    out = []

    def one(cat, label, o, r, s, name, is_box=None):
        pm, rm = pose_changed(r, s)
        if not (pm or rm):
            return
        if math.dist(o["pos"], r["pos"]) > 0.05 and math.dist(o["pos"], s["pos"]) <= EI.POS_TOL:
            return                                         # already imported earlier
        if math.dist(o["pos"], r["pos"]) > 0.05:
            CONFLICTS.append(f"{label}: moved in the pak, but the level pak marker is not where the pak was prepared - level pak changed since, skipped")
            return

        def ap():
            if rm:
                ops["place"].append({"name": name, "pos": list(s["pos"]), "quat": list(s["quat"])})
            else:
                ops["move"].append({"name": name, "pos": list(s["pos"])})
            if is_box is not None:                      # the 12 item positions follow the box (same transform editor_stock.pak_ops applies)
                dq = EI.qmul(tuple(s["quat"]), EI.qinv(tuple(o["quat"])))
                for it in items.get(is_box, []):
                    rel = [it["pos"][k] - o["pos"][k] for k in range(3)]
                    rr = EI.qrot(dq, rel)
                    ops["place"].append({"name": it["name"], "pos": [s["pos"][k] + rr[k] for k in range(3)], "quat": list(EI.qmul(dq, tuple(it["quat"])))})
        out.append(Move(cat, label, o["pos"], s["pos"], ap, note=("(turned %.1f deg)" % EI.ang(r["quat"], s["quat"])) if rm else ""))
    if orig["player"] and cl["player"] and ref["player"]:
        one("player", "Player start", orig["player"], ref["player"], cl["player"], "player")
    for t in (0, 1):
        for n, s in sorted(cl["intro"][t].items()):
            if n in orig["intro"][t] and n in ref["intro"][t]:
                one(f"intro{t}", f"Intro T{t} #{n}", orig["intro"][t][n], ref["intro"][t][n], s, f"to1-t{t}-intro-spawn-point-{n}")
    for n, s in sorted(cl["resp"].items()):
        if n in orig["resp"] and n in ref["resp"]:
            one("respawns", f"Respawn #{n}", orig["resp"][n], ref["resp"][n], s, f"to1-spawn-point-{n}")
    for n, s in sorted(cl["box"].items()):
        if n in orig["box"] and n in ref["box"]:
            one("boxes", f"Supply box #{n}", orig["box"][n], ref["box"][n], s, f"to1-supplybox-{n}", is_box=n)
    return out


STOCK_OPS = {}


def collect(key, pak, baseline=None):
    """-> (moves, notes, cl). baseline: the <key>.baseline.pak editor_prepare wrote next to the pak (what the markers were when you started)"""
    dk = EI.DATA_KEY.get(key, key)
    cl = EI.classify(EI.read_pak(pak))
    rc = EI.classify(EI.read_pak(baseline)) if baseline else None
    notes = []
    moves = stock_moves(key, cl, rc) if key in EP.STOCK else sp_moves(key, cl, rc)
    moves += lockbox_moves(key, cl, rc)
    moves += spot_moves(key, dk, cl, rc)
    moves += satchel_moves(dk, cl, rc)
    if not cl["lockbox"]:
        notes.append("pak has no interrogation safe markers (older editor pak): run with --fill to add them (lockbox data untouched until then)")
    if cl["kits"] or cl["props"]:
        notes.append(f"{len(cl['kits'])} health kit marker(s) and {len(cl['props'])} prop(s) ignored (positions-only; use editor_apply.py for those)")
    return moves, notes, cl


def regen_lockboxes():
    """rewrite tools/ext/lockboxes.h from tools/interrogation_lockboxes.json after syncing the SP rows from data/<key>-lockboxes.json (first MAX_CAND candidates) -
    the same table build() makes, but nothing is recomputed from spawner dumps / navmeshes"""
    sys.path.insert(0, os.path.join(ROOT, "tools"))
    import interrogation_lockboxes as IL
    jt = jget(os.path.join(ROOT, "tools", "interrogation_lockboxes.json"))
    for e in jt.obj:
        key = IL.SP_ROWS.get(e["map"])
        if key and os.path.exists(os.path.join(DATA, f"{key}-lockboxes.json")):
            e["teams"] = [t[:IL.MAX_CAND] for t in JFile.get(os.path.join(DATA, f"{key}-lockboxes.json")).obj["teams"]]
    jt.dirty = True
    jt.save()
    IL.write_header(jt.obj, os.path.join(ROOT, "tools", "ext", "lockboxes.h"))


def apply_key(key, moves, rebuild=True):
    cats = {m.cat for m in moves}
    for m in moves:
        m.apply()
    touched = [jf.path for jf in JFile.cache.values() if jf.save()]
    for p in touched:
        print("wrote " + os.path.relpath(p, ROOT))
    if "lockboxes" in cats:
        regen_lockboxes()
        print("wrote tools/ext/lockboxes.h")
    if cats & {"itemspots", "satchels"}:
        import itemspots as IS
        IS.write_header()
        print("wrote tools/ext/itemspots.h")
    if cats & {"player", "intro0", "intro1", "respawns", "boxes"}:
        if key in EP.STOCK:
            import editor_stock
            ops = STOCK_OPS.get(key, {"move": [], "place": []})
            dst = editor_stock.level_pak(key)
            tmp = dst + ".new"
            editor_stock.ps_edit(dst, tmp, ops)
            os.replace(tmp, dst)
            print(f"wrote {os.path.relpath(dst, ROOT)}: moved {len(ops['move'])}, placed {len(ops['place'])}")
        elif rebuild and "--no-rebuild" not in sys.argv:
            import sp_maps
            sp_maps.pak(key)


# ------------------------------------------------------------------ --fill: add the marker groups an older editor pak lacks
def fill(key, pak):
    dk = EI.DATA_KEY.get(key, key)
    cl = EI.classify(EI.read_pak(pak))
    ops, _ns, _nr, _nk = EP.ops_for(key)
    want = []
    if not cl["lockbox"]:
        want += [r for r in ops["add_random"] if r["name"].startswith("to1-lockbox-")]
    if not any(RX_SATCHEL.match(s["name"]) for s in cl["random"]):
        want += [r for r in ops["add_random"] if r["name"].startswith("random-satchel-")]
    if not cl["spot_m"] and not [s for s in cl["random"] if not RX_SATCHEL.match(s["name"])]:
        want += [r for r in ops["add_random"] if r["name"].startswith(("random-spot-", "loot-spot-"))]
    if not want:
        print(f"{key}: nothing to add")
        return 0
    with tempfile.TemporaryDirectory() as td:
        o = os.path.join(td, "ops.json")
        json.dump({"add_random": want}, open(o, "w"))
        out = os.path.join(td, "out.pak")
        subprocess.run(["pwsh", "-NoProfile", "-File", EI.EDIT, "-In", os.path.abspath(pak), "-Out", out, "-Ops", o], check=True, stdout=subprocess.DEVNULL)
        bak = pak + ".pre-fill.bak"
        if not os.path.exists(bak):
            shutil.copyfile(pak, bak)
        shutil.copyfile(out, pak)
    kinds = {}
    for r in want:
        k = "lockbox" if r["name"].startswith("to1-lockbox") else "satchel" if "satchel" in r["name"] else "item-spot marker"
        kinds[k] = kinds.get(k, 0) + 1
    print(f"{key}: added {', '.join(f'{v} {k}(s)' for k, v in kinds.items())} to {pak} (backup {os.path.basename(bak)})")
    return len(want)


def main(a):
    if not a or a[0].startswith("--"):
        print(__doc__)
        return 1
    d = a[a.index("--dir") + 1] if "--dir" in a else EP.OUT
    rest = [x for i, x in enumerate(a) if not x.startswith("--") and not (i and a[i - 1] == "--dir")]
    keys = EP.ALL if rest[0] == "all" else [rest[0]]
    total = 0
    for k in keys:
        pak = rest[1] if len(rest) > 1 else os.path.join(d, k, k + ".pak")
        if not os.path.exists(pak):
            print(f"== {k}: {pak} missing, skipped")
            continue
        if "--fill" in a:
            fill(k, pak)
            continue
        base = pak[:-4] + ".baseline.pak" if "--vs-data" not in a and pak.endswith(".pak") and os.path.exists(pak[:-4] + ".baseline.pak") else None
        del CONFLICTS[:]
        moves, notes, _ = collect(k, pak, base)
        if base:
            notes.append("compared with " + os.path.basename(base) + " (what the markers were when the pak was prepared); --vs-data compares with the data files instead")
        print(f"== {k}: {len(moves)} moved marker(s)")
        for m in moves:
            print("   " + m.line())
        for n in notes:
            print("   note: " + n)
        for c in CONFLICTS:
            print("   SKIPPED: " + c)
        if "--apply" in a and moves:
            apply_key(k, moves)
        total += len(moves)
    print(f"{total} marker(s) {'applied' if '--apply' in a else 'would change (dry run, --apply writes)'}")
    return 0


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
