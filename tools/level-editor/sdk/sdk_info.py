"""SDK phase 1 data for the editor's Asset Viewer .  Read only: never writes game or build data.

  python sdk_info.py weapons [--out <resources dir>]
      Reads the game's weapon-art.bin (re/gamebin/dc1, *weapon-art-defs-hash*: art def +0x0 / +0x38 model actor, +0x70 HUD icon,
      +0x140 -> audio sub +0x18 = audio set name) and writes resources/sdk-weapons.json:
        [{id, name, art, icon, audio, bank, mp}]   id = def +0x0 string (the weapon id for every stock gun), art = +0x38 actor name,
        bank = "wpn-<audio>" when banks.txt of the game lists it, mp = in the multiplayer death-ui table (display name from there).
      Rows whose actor is not in the editor's actor-dict.json are kept with "art_found": false.

Paths: T2R_ROOT (default: this file's repo root, 3 levels up), T2R_GAME_MAIN (the game's build/pc/main folder).
"""
import json
import os
import re
import sys

HERE = os.path.dirname(os.path.abspath(__file__))
ROOT = os.environ.get("T2R_ROOT") or os.path.normpath(os.path.join(HERE, "..", "..", "..", ".."))
GAME_MAIN = os.environ.get("T2R_GAME_MAIN", "")
sys.path.insert(0, os.path.join(ROOT, "tools", "features"))

from weapon_clone import DcFile, fnv, find_symbol, ART_AUDIO  # noqa: E402

# multiplayer weapon names (tools/ext/death_ui.c du_weapon, the guns shown in GEAR UP / the death banner)
MP_NAMES = {
    "pistol-beretta": "9MM PISTOL", "pistol-glock": "BURST PISTOL", "pistol-revolver-taurus": "REVOLVER",
    "pistol-xcaliber": "HUNTING PISTOL", "rifle-galil": "SPECTER", "rifle-assault-firefly-ellie-player": "ASSAULT RIFLE",
    "rifle-mpx5": "FULL-AUTO RIFLE", "rifle-remington-bolt": "HUNTING RIFLE", "rifle-vepr": "VARIABLE RIFLE",
    "shotgun-baserri-over-under": "DOUBLE BARREL", "shotgun-remington-pump": "PUMP SHOTGUN", "bow-ellie": "BOW",
    "crossbow": "CROSSBOW", "flamethrower": "FLAMETHROWER", "shiv": "SHIV", "molotov": "MOLOTOV", "pipe-bomb": "NAIL BOMB",
    "smoke-bomb": "SMOKE BOMB", "trap-mine": "TRAP MINE", "machete": "MACHETE", "crowbar": "CROWBAR", "lead-pipe": "PIPE",
    "pipe-wrench": "PIPE WRENCH", "hammer-modern": "HAMMER", "club-1h-police": "BATON", "tomahawk": "HATCHET",
    "two-by-four": "2X4", "baseball-bat": "BASEBALL BAT", "fireman-axe": "AXE",
}


def cstr(d, p):
    if not p:
        return None
    e = d.data.find(b"\0", p)
    return d.data[p:e].decode("latin1")


def weapons(out_dir):
    d = DcFile(open(os.path.join(ROOT, "re", "gamebin", "dc1", "weapon-art.bin"), "rb").read())
    mo = find_symbol(d, "*weapon-art-defs-hash*")
    actor_dict = os.path.join(out_dir, "actor-dict.json")
    known = set()
    if os.path.exists(actor_dict):
        for e in json.load(open(actor_dict)):
            known.update(n.lower() for n in e["InternalNames"])
    banks = set()
    bt = os.path.join(GAME_MAIN, "banks.txt")
    if os.path.exists(bt):
        banks = {l.strip() for l in open(bt) if l.strip()}
    n, kp, vp = d.q(mo), d.q(mo + 8), d.q(mo + 16)
    rows, seen = [], set()
    for i in range(n):
        if not d.q(kp + 8 * i) or not d.q(vp + 8 * i):
            continue
        v = d.q(vp + 8 * i)
        wid, art, icon = cstr(d, d.q(v)), cstr(d, d.q(v + 0x38)), cstr(d, d.q(v + 0x70))
        sub = d.q(v + ART_AUDIO[0])
        audio = cstr(d, d.q(sub + ART_AUDIO[1])) if sub else None
        if not wid or not art or art in ("invisible-cube", "NO_ART_GROUP") or wid in seen:
            continue
        seen.add(wid)
        bank = None
        for cand in (f"wpn-{audio}" if audio else None, f"wpn-{wid}"):
            if cand and cand in banks:
                bank = cand
                break
        rows.append({"id": wid, "name": MP_NAMES.get(wid, ""), "art": art, "art_found": art.lower() in known, "icon": icon or "",
                     "audio": audio or "", "bank": bank or "", "mp": wid in MP_NAMES})
    rows.sort(key=lambda r: (not r["mp"], not r["art_found"], r["id"]))
    path = os.path.join(out_dir, "sdk-weapons.json")
    with open(path, "w", newline="\n") as f:
        json.dump(rows, f, indent=1)
    print(f"{path}: {len(rows)} weapons, {sum(r['mp'] for r in rows)} MP, {sum(r['art_found'] for r in rows)} with a mesh, "
          f"{sum(bool(r['bank']) for r in rows)} with a bank")


if __name__ == "__main__":
    args = sys.argv[1:]
    out = os.path.join(HERE, "..", "resources")
    if "--out" in args:
        out = args[args.index("--out") + 1]
    if args[:1] == ["weapons"]:
        weapons(out)
    else:
        print(__doc__)
        sys.exit(2)
