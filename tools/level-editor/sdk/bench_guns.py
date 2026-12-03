"""Models for the editor's workbench placer: every gun model of tools/ext/gun_models.h (GM_GUN) and the bench, as local paks without the parts the
gun hides. Reads only; writes <editor>/bench-guns/ (local, made from the game's files, never published).

  python bench_guns.py <repo checkout with gun_models.h and tools/models/gun_cards.py> <folder of the mod-built paks (stage actor97)> <out folder>"""
import hashlib
import json
import os
import re
import sys

REPO, STAGE, OUT = (a.replace("\\", "/").rstrip("/") for a in sys.argv[1:4])
for d in (REPO + "/tools/models/portrait_cast", os.path.abspath(os.path.dirname(os.path.abspath(__file__)) + "/../../../models/portrait_cast"), REPO + "/tools/models", REPO + "/tools/features", REPO + "/tools"):
    sys.path.append(d)
import gun_cards as gc  # noqa: E402
import mazur  # noqa: E402
import ndpak  # noqa: E402
import numpy as np  # noqa: E402


def table():
    """[(weapon, name, [(key, label, actor, yc, zc, len, half, half2, hy, flags)])] of GM_GUN"""
    out, num = [], r"(-?[0-9.]+)f?"
    for line in open(REPO + "/tools/ext/gun_models.h", encoding="utf-8"):
        m = re.match(r'    \{"([^"]+)", "([^"]+)", ', line)
        if m:
            out.append((m.group(1), m.group(2), []))
            continue
        m = re.match(r'        \{"([^"]+)", "([^"]+)", "([^"]+)", ' + ", ".join([num] * 8) + r', (?:NULL|"[^"]*"), ([^}]*)\}', line)
        if m and out:
            f = m.group(12)
            out[-1][2].append((m.group(1), m.group(2), m.group(3)) + tuple(float(x) for x in m.group(4, 5, 6, 7, 8, 9)) + (("GMF_SHORT" in f) * 1 + ("GMF_BOW" in f) * 2,))
    return out


def groups(p):
    """art names in the pak: the mesh group's name is the last part of the submesh path's root"""
    return sorted({n for n in re.findall(rb"pmCollection0\.([A-Za-z0-9_\-]+)", bytes(p.d))} - {b"art"})


def write(name, f, hide, drop, zmax):
    p = ndpak.Pak(f)
    d = bytearray(p.d)
    cut = 0
    for sm in p.submeshes:
        s = sm["name"].lower()
        idx = np.asarray(p.indices(sm), np.int64).reshape(-1, 3)
        if not len(idx):
            continue
        out = np.zeros(len(idx), bool)
        if drop and re.search(drop, s.split("|")[-1]):
            out[:] = True
        elif hide or zmax < 9:
            pos = p.positions(sm)
            if pos is not None:
                pos = np.asarray(pos, np.float32).reshape(-1, 3)
                if hide:
                    out |= np.isin(mazur.joints_of(p, sm)[idx], list(hide)).any(1)
                out |= (pos[idx][:, :, 2] >= zmax).any(1)
        if out.any():
            a = idx.copy()
            a[out] = a[out][:, :1]
            d[sm["index"]:sm["index"] + 2 * a.size] = a.astype("<u2").tobytes()
            cut += int(out.sum())
    open(OUT + "/" + name + ".pak", "wb").write(d)
    return cut


def main():
    os.makedirs(OUT, exist_ok=True)
    doc = {"guns": [], "bench": "wb-bench"}
    f = STAGE + "/t2r-hub-workbench.pak"
    write("wb-bench", f, set(), "", 9)
    g = groups(ndpak.Pak(f))
    doc["benchArt"] = g[0].decode() if g else ""
    for weapon, title, models in table():
        e = {"weapon": weapon, "name": title, "models": []}
        for key, label, actor, yc, zc, ln, half, half2, hy, flags in models:
            src, hide, drop, zmax = gc.SRC[(weapon, key)]
            f = gc.pak_file(src, STAGE)
            name = "wb-%s-%s" % (weapon, key)
            if not f:
                print("! no pak", name, src)
                continue
            cut = write(name, f, set(hide), drop, zmax)
            g = [x.decode() for x in groups(ndpak.Pak(f))]
            base = src[len(gc.S):] if src.startswith(gc.S) else src
            art = base if base in g else (g[0] if g else base)
            card = "%s/re/icons/customize/cards/czw-%s-%s.png" % (REPO, weapon, key)
            e["models"].append(dict(key=key, label=label, actor=actor, yc=yc, zc=zc, len=ln, half=half, half2=half2, hy=hy, flags=flags, art=name, inner=art, card=card if os.path.exists(card) else ""))
            print(name, "<-", f.split("/")[-1], art, "groups", len(g), "cut", cut, flush=True)
        doc["guns"].append(e)
    src = open(REPO + "/tools/ext/gun_models.h", "rb").read()
    doc["table"] = hashlib.md5(src).hexdigest()
    json.dump(doc, open(OUT + "/guns.json", "w", encoding="utf-8", newline="\n"), indent=1)


main()
