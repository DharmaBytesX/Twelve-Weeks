"""Open Map support of the SceneEditor: the editor pak of a map is built from the SAME data the current release build ships.

  python tools/maps/editor_open.py check <key> [--src REPO] [--dir MAPS_EDIT]    # JSON: state fresh | stale | missing, why, unapplied edits of the pak, source branch + commit
  python tools/maps/editor_open.py sync  <key> [--src REPO] [--dir MAPS_EDIT] [--apply-first]
                                                    # (re)build maps-edit/<key>/<key>.pak + .baseline.pak from REPO's data; the old pair is first copied to
                                                    # maps-edit/<key>/backup-<timestamp>/ (never deleted); --apply-first runs editor_positions.py --apply on THIS repo before
  REPO default $T2R_EDITOR_SRC, else this checkout (use the checkout the release build is made from). Source = tools/maps/data/*, sp_maps.json, tools/interrogation_lockboxes.json,
  tools/features/levels/to1-pvp-<key>-ingame.pak (the committed level pak; the prepared pak is compared with it and every difference is reported).
The prepared pak is built in a mirror (maps-edit/_src) = REPO's tools/maps + level paks + generated headers with THIS repo's editor_*.py on top (the editor scripts
are newer than the live branch), so nothing in REPO is written. maps-edit/<key>/source.json records signature, branch, commit and time.
"""
import hashlib
import json
import math
import os
import shutil
import subprocess
import sys
import time

HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, HERE)
sys.path.insert(0, os.path.dirname(HERE))
import t2rtmp  # noqa: E402,F401
import editor_import as EI  # noqa: E402

TOOLS_REPO = os.path.dirname(os.path.dirname(HERE))
DEFAULT_SRC = os.environ.get("T2R_EDITOR_SRC") or TOOLS_REPO   # the checkout the release build is made from
DEFAULT_DIR = os.environ.get("T2R_MAPS_EDIT") or os.path.join(TOOLS_REPO, "maps-edit")
SCRIPTS = ("editor_prepare.py", "editor_import.py", "editor_stock.py", "editor_positions.py", "editor_open.py", "editor_apply.py")


def git(src, *a):
    try:
        return subprocess.run(["git", "-C", src, *a], capture_output=True, text=True, timeout=60).stdout.strip()
    except Exception:
        return ""


def src_info(src):
    dirty = git(src, "status", "--porcelain", "--", "tools/maps", "tools/interrogation_lockboxes.json", "tools/features/levels", "tools/ext/lockboxes.h", "tools/ext/itemspots.h")
    br = git(src, "rev-parse", "--abbrev-ref", "HEAD")
    if br == "HEAD":                    # detached: the branch that points at it, else the nearest name
        names = [x.strip(" *") for x in git(src, "branch", "--points-at", "HEAD", "--format=%(refname:short)").splitlines() if x.strip() and "detached" not in x]
        br = names[0] if names else git(src, "name-rev", "--name-only", "HEAD") or "detached"
    return {"repo": src, "branch": br, "commit": git(src, "rev-parse", "--short=8", "HEAD"),
            "dirty": [l.strip() for l in dirty.splitlines()][:12]}


def level_pak_name(src, key):
    try:
        import editor_stock
        if key in editor_stock.STOCK:
            return f"to1-pvp-{editor_stock.STOCK[key]['pak']}-ingame.pak"
    except Exception:
        pass
    spec = json.load(open(os.path.join(src, "tools", "maps", "sp_maps.json"), encoding="utf-8"))
    m = next((x for x in spec["maps"] if x["key"] == key), None)
    return (m["pak"] + "-ingame.pak") if m else None


def signature(src, key):
    dk = EI.DATA_KEY.get(key, key)
    files = []
    data = os.path.join(src, "tools", "maps", "data")
    if os.path.isdir(data):
        files += [os.path.join(data, f) for f in sorted(os.listdir(data)) if f.startswith((key + "-", dk + "-"))]
    files += [os.path.join(src, "tools", "maps", "sp_maps.json"), os.path.join(src, "tools", "interrogation_lockboxes.json")]
    lp = level_pak_name(src, key)
    if lp:
        files.append(os.path.join(src, "tools", "features", "levels", lp))
    files += [os.path.join(HERE, s) for s in ("editor_prepare.py", "editor_import.py", "editor_stock.py")]
    h = hashlib.sha1()
    for f in files:
        h.update(os.path.basename(f).encode())
        if os.path.exists(f):
            h.update(open(f, "rb").read())
    return h.hexdigest()


def pending(pak, base):
    """unapplied edits of the saved pak vs its baseline: list of strings"""
    if not (os.path.exists(pak) and os.path.exists(base)):
        return []
    a = {s["name"]: s for s in EI.read_pak(pak)}
    b = {s["name"]: s for s in EI.read_pak(base)}
    out = []
    for n in sorted(a):
        if n not in b:
            out.append(f"+ added {n}")
        elif math.dist(a[n]["pos"], b[n]["pos"]) > 0.01:
            out.append(f"~ {n} moved {math.dist(a[n]['pos'], b[n]['pos']):.2f} m")
        elif EI.ang(a[n]["quat"], b[n]["quat"]) > 0.5:
            out.append(f"~ {n} turned {EI.ang(a[n]['quat'], b[n]['quat']):.1f} deg")
    out += [f"- removed {n}" for n in sorted(b) if n not in a]
    return out


def check(key, src, d):
    pak = os.path.join(d, key, key + ".pak")
    base = os.path.join(d, key, key + ".baseline.pak")
    stamp_p = os.path.join(d, key, "source.json")
    stamp = json.load(open(stamp_p)) if os.path.exists(stamp_p) else None
    sig = signature(src, key)
    res = {"key": key, "src": src_info(src), "stamp": stamp, "reasons": [], "pending": pending(pak, base)}
    if not os.path.exists(pak):
        res["state"] = "missing"
        res["reasons"].append("no editor pak yet")
    elif stamp is None or stamp.get("sig") != sig:
        res["state"] = "stale"
        res["reasons"].append("the editor pak was not built from the current source data" if stamp else "the editor pak has no source record (built by an older editor_open.py)")
    else:
        res["state"] = "fresh"
    return res


def mirror(src, d):
    m = os.path.join(d, "_src")
    ign = shutil.ignore_patterns("__pycache__", "*.pyc")
    for sub in (("tools", "maps"), ("tools", "features", "levels")):
        s = os.path.join(src, *sub)
        if os.path.isdir(s):
            shutil.copytree(s, os.path.join(m, *sub), dirs_exist_ok=True, ignore=ign)
    os.makedirs(os.path.join(m, "tools", "ext"), exist_ok=True)
    for f in ("interrogation_lockboxes.py", "interrogation_lockboxes.json", "t2rtmp.py"):
        if os.path.exists(os.path.join(src, "tools", f)):
            shutil.copy(os.path.join(src, "tools", f), os.path.join(m, "tools", f))
    for f in ("lockboxes.h", "itemspots.h", "medkits.h"):
        if os.path.exists(os.path.join(src, "tools", "ext", f)):
            shutil.copy(os.path.join(src, "tools", "ext", f), os.path.join(m, "tools", "ext", f))
    for s in SCRIPTS:
        if os.path.exists(os.path.join(HERE, s)):
            shutil.copy(os.path.join(HERE, s), os.path.join(m, "tools", "maps", s))
    return m


def compare_level(src, key, prepared):
    """the prepared pak's player / intro / respawn / box poses vs the committed level pak of the source: differences (the editor must show what the build ships)"""
    lp = level_pak_name(src, key)
    path = os.path.join(src, "tools", "features", "levels", lp) if lp else None
    if not path or not os.path.exists(path):
        return [f"no committed level pak {lp}"]
    a = EI.classify(EI.read_pak(prepared))
    b = EI.classify(EI.read_pak(path))
    out = []

    def cmp(label, x, y):
        if x is None or y is None:
            if x is not y:
                out.append(f"{label}: only in {'the editor pak' if y is None else 'the committed pak'}")
        elif math.dist(x["pos"], y["pos"]) > 0.01:
            out.append(f"{label}: editor {x['pos']} vs committed {y['pos']}")
    cmp("player", a["player"], b["player"])
    for t in (0, 1):
        for n in sorted(set(a["intro"][t]) | set(b["intro"][t])):
            cmp(f"intro T{t} #{n}", a["intro"][t].get(n), b["intro"][t].get(n))
    for kind, lab in (("resp", "respawn"), ("box", "supply box")):
        for n in sorted(set(a[kind]) | set(b[kind])):
            cmp(f"{lab} #{n}", a[kind].get(n), b[kind].get(n))
    return out


def refresh_p1_geometry(key, m, d):
    """Part I maps (p1-bookstore): maps-edit/<key>/geometry holds the converted level paks the build stages ($T2R_P1_CONV, else the newest complete re/part1/x/conv*);
    when the folder it was made from is not that one any more, editor_geometry.py re-links the current conversion (hard links, seconds). Real maps-edit only."""
    if os.path.normcase(os.path.abspath(d)) != os.path.normcase(DEFAULT_DIR):
        return
    q = subprocess.run([sys.executable, "-c", "import p1_src,sys;print(p1_src.conv_dir(sys.argv[1]) or '');print(len(p1_src.levels_of(sys.argv[1])))", key],
                       capture_output=True, text=True, cwd=os.path.join(m, "tools", "maps"))
    lines = q.stdout.splitlines()
    if q.returncode != 0 or len(lines) < 2 or lines[1].strip() in ("", "0") or not lines[0].strip():
        return
    conv = lines[0].strip()
    lp = os.path.join(d, key, "geometry", "_levels.json")
    cur = json.load(open(lp)).get("source", "") if os.path.exists(lp) else ""
    if os.path.normcase(conv) in os.path.normcase(cur):
        return
    print(f"Part I geometry was made from another conversion ({cur[-60:] or 'none'}): re-linking {conv}")
    p = subprocess.run([sys.executable, os.path.join(m, "tools", "maps", "editor_geometry.py"), key], capture_output=True, text=True, cwd=m)
    print((p.stdout + p.stderr)[-800:])


def sync(key, src, d, apply_first=False):
    kd = os.path.join(d, key)
    pak, base = os.path.join(kd, key + ".pak"), os.path.join(kd, key + ".baseline.pak")
    if apply_first:
        p = subprocess.run([sys.executable, os.path.join(HERE, "editor_positions.py"), key, "--dir", d, "--apply"], capture_output=True, text=True, cwd=TOOLS_REPO)
        print(p.stdout + p.stderr)
    if os.path.exists(pak):
        bk = os.path.join(kd, "backup-" + time.strftime("%Y%m%d-%H%M%S"))
        os.makedirs(bk)
        for f in (pak, base):
            if os.path.exists(f):
                shutil.copy2(f, bk)
        print(f"backup of the old pak + baseline: {bk}")
    m = mirror(src, d)
    p = subprocess.run([sys.executable, os.path.join(m, "tools", "maps", "editor_prepare.py"), key, "--out", d], capture_output=True, text=True, cwd=m)
    print(p.stdout + p.stderr)
    if p.returncode != 0 or not os.path.exists(pak):
        raise SystemExit(f"editor_prepare failed for {key}")
    refresh_p1_geometry(key, m, d)
    diffs = compare_level(src, key, pak)
    info = src_info(src)
    json.dump({"sig": signature(src, key), "time": time.strftime("%Y-%m-%d %H:%M:%S"), "level_pak_mismatch": diffs[:30], **info}, open(os.path.join(kd, "source.json"), "w"), indent=1)
    print(f"built from {info['repo']} {info['branch']} {info['commit']}" + (" (working tree has uncommitted changes in the map data)" if info["dirty"] else ""))
    for x in diffs[:30]:
        print("WARNING committed level pak differs: " + x)


def main(a):
    if len(a) < 2 or a[0] not in ("check", "sync"):
        print(__doc__)
        return 1
    key = a[1]
    src = a[a.index("--src") + 1] if "--src" in a else DEFAULT_SRC
    d = a[a.index("--dir") + 1] if "--dir" in a else DEFAULT_DIR
    if a[0] == "check":
        print(json.dumps(check(key, src, d)))
    else:
        sync(key, src, d, "--apply-first" in a)
    return 0


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
