"""Puts everything you changed into one zip to send back.  pack_work.py --reset marks the current files as the starting point."""
import ctypes
import datetime
import glob
import hashlib
import json
import os
import subprocess
import sys
import zipfile

KIT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
START = os.path.join(KIT, "tools", "start-files.json")


def files():
    """The files that can hold a designer's work (never the level geometry copied out of the game)."""
    out = []
    for d in glob.glob(os.path.join(KIT, "maps-edit", "*")):
        m = os.path.basename(d)
        out += [p for p in (os.path.join(d, m + ".pak"), os.path.join(d, m + ".baseline.pak")) if os.path.isfile(p)]
        for sub in ("dcc", "edits"):
            out += [p for p in glob.glob(os.path.join(d, sub, "**", "*"), recursive=True) if os.path.isfile(p)]
        out += glob.glob(os.path.join(d, "*dcc-spec*.json"))
    out += glob.glob(os.path.join(KIT, "tools", "maps", "data", "*.json"))
    out += glob.glob(os.path.join(KIT, "tools", "maps", "data", "level-prefabs", "*.json"))
    for e in (".prefab", ".mat", ".scene", ".txt", ".json", ".meta"):
        out += glob.glob(os.path.join(KIT, "maps-edit", "Project", "**", "*" + e), recursive=True)
    return sorted(set(os.path.relpath(p, KIT).replace(os.sep, "/") for p in out))


def digest(rel):
    return hashlib.sha1(open(os.path.join(KIT, rel), "rb").read()).hexdigest()


def main():
    now = {f: digest(f) for f in files()}
    if "--reset" in sys.argv:
        json.dump(now, open(START, "w", encoding="utf-8"), indent=0)
        print(len(now), "files marked as the starting point")
        return 0
    old = json.load(open(START, encoding="utf-8")) if os.path.exists(START) else {}
    changed = [f for f, h in now.items() if old.get(f) != h]
    # a map's pak is compared with its baseline on our side: both go together
    for f in list(changed):
        if f.endswith(".pak") and not f.endswith(".baseline.pak"):
            b = f[:-4] + ".baseline.pak"
            if b in now and b not in changed:
                changed.append(b)
    quiet = "--quiet" in sys.argv
    if not changed:
        text = "Nothing has changed since you got the editor.\n\nDid you press Ctrl+S in the editor?"
        print(text)
        if not quiet:
            ctypes.windll.user32.MessageBoxW(None, text, "Pack My Work", 0x40)
        return 0
    out = os.path.join(KIT, "My Work")
    os.makedirs(out, exist_ok=True)
    path = os.path.join(out, "my-work-" + datetime.datetime.now().strftime("%Y-%m-%d-%H%M%S") + ".zip")
    with zipfile.ZipFile(path, "w", zipfile.ZIP_DEFLATED) as z:
        for f in sorted(changed):
            z.write(os.path.join(KIT, f), f)
    print(path)
    for f in sorted(changed):
        print("  ", f)
    if not quiet:
        ctypes.windll.user32.MessageBoxW(None, "Ready: " + os.path.basename(path) + "\n\n" + str(len(changed)) + " files. Send this zip in #level-design.", "Pack My Work", 0x40)
        subprocess.Popen(["explorer", "/select,", path])
    return 0


if __name__ == "__main__":
    sys.exit(main())
