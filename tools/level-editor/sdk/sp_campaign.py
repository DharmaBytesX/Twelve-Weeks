"""Campaign list of the editor's Open Map > SP tab: areas > chapters > parts in play order, each part with the level paks the game loads for it.

  python sdk/sp_campaign.py <out folder>     # -> sp-campaign.json, mp-maps.json

Read from the game's own data: chapters.bin (chapter order, start part), tasks.bin (parts in play order + the level set each one loads),
the level-set dumps, text2/eng.common (chapter names) and the archive listings. Offline, read only.
"""
import json
import os
import re
import struct
import sys

TOOLS = os.environ.get("T2R_TOOLS", "")
sys.path[:0] = [TOOLS, os.path.join(TOOLS, "maps"), os.path.join(TOOLS, "features")]
from dcfile import DcFile, fnv                        # noqa: E402
from dsar_list import open_files, extract             # noqa: E402
import sp_levels as S                                 # noqa: E402

MAIN = os.environ.get("T2R_GAME_MAIN", r"C:\Games\The Last of Us Part II Remastered\build\pc\main")
DC = os.path.join(S.GAMEBIN, "dc1")
IDX = os.environ.get("T2R_PAKS_INDEX", "")

# nodes in story order (a chapter starts inside a node; a node without a chapter of its own belongs to the chapter before it)
NODES = ["game-start", "ellie-flashback-guitar", "patrol-jackson", "tracking", "patrol", "tracking-horde", "patrol-chalet", "patrol-departure",
         "seattle-arrival", "jordan-escape", "watchtower", "theater", "ellie-flashback-museum", "rescue-jesse", "ellie-flashback-patrol", "find-nora",
         "ellie-flashback-ultimatum", "flooded-city", "find-aquarium", "theater-ambush", "abby-flashback-dad", "forward-base", "saving-kids", "medicine",
         "amputation", "save-lev", "abby-fights-militia", "abby-ellie-fight", "farm", "santa-barbara", "epilogue"]
AREAS = {"area-jackson": "Jackson", "area-ellie-seattle-1": "Seattle Day 1 (Ellie)", "area-ellie-seattle-2": "Seattle Day 2 (Ellie)", "area-ellie-seattle-3": "Seattle Day 3 (Ellie)",
         "area-abby-seattle-1": "Seattle Day 1 (Abby)", "area-abby-seattle-2": "Seattle Day 2 (Abby)", "area-abby-seattle-3": "Seattle Day 3 (Abby)"}
LOST = [("t2r-jackson-party", "Lost Level: Jackson Party"), ("t2r-sewers", "Lost Level: Seattle Sewers"), ("t2r-boar-hunt", "Lost Level: The Hunt")]


def cs(f, o):
    if not 0 < o < len(f.data):
        return ""
    e = f.data.index(b"\0", o)
    return f.data[o:e].decode("latin1")


def texts():
    m = open_files(os.path.join(MAIN, "core.psarc"))
    b = extract(*m, "text2/eng.common")
    n = struct.unpack_from("<I", b, 0)[0]
    base = 4 + 16 * n
    at = {struct.unpack_from("<Q", b, 4 + 16 * i)[0]: struct.unpack_from("<I", b, 12 + 16 * i)[0] for i in range(n)}

    def t(h):
        o = at.get(h)
        if o is None:
            return None
        return b[base + o:b.index(b"\0", base + o)].decode("utf8")
    return t


def nice(name, node_prefix):
    w = name
    if node_prefix and w.startswith(node_prefix):
        w = w[len(node_prefix):]
    w = re.sub(r"\bigc\b", "cutscene", w.replace("-", " ")).strip()
    return (w[:1].upper() + w[1:]) if w else name


def prefix(names):
    """the 3-letter code all parts of a node start with (sea-, pat- ...)"""
    heads = [n.split("-")[0] + "-" for n in names]
    best = max(set(heads), key=heads.count)
    return best if heads.count(best) > len(heads) // 2 else ""


def tasks():
    f = DcFile(open(os.path.join(DC, "tasks.bin"), "rb").read())
    nodes = {}
    START, END = 0xd7de839d75e553c, fnv("%end")
    # a node = [name ptr, fnv(name)] with the sub-part map at +0x20 and the order at +0x28
    for o in range(0, len(f.data) - 0x38, 8):
        nm = cs(f, f.q(o)) if f.is_ptr(o) else ""
        if not nm or f.q(o + 8) != fnv(nm) or not (f.is_ptr(o + 0x20) and f.is_ptr(o + 0x28)):
            continue
        mp, ad = f.q(o + 0x20), f.q(o + 0x28)
        k = struct.unpack_from("<I", f.data, mp)[0]
        if not (0 < k < 400) or not f.is_ptr(mp + 0x10):
            continue
        vals = [f.q(f.q(mp + 0x10) + 8 * i) for i in range(k)]
        k2 = struct.unpack_from("<I", f.data, ad)[0]
        d = f.q(ad + 8)
        nxt = {f.q(d + 16 * i): f.q(d + 16 * i + 8) for i in range(k2)}
        by = {}
        for v in vals:
            if not 0 < v < len(f.data) - 0xC0:
                continue
            by[fnv(cs(f, f.q(v)))] = v
        order, cur, seen = [], nxt.get(START), set()
        while cur in by and cur not in seen:
            seen.add(cur)
            order.append(by[cur])
            cur = nxt.get(cur)
        order += [v for h, v in by.items() if h not in seen]
        nodes[nm] = [(cs(f, f.q(v)), f.q(v + 0x28), f.q(f.q(v + 0xB8)) if f.is_ptr(v + 0xB8) else 0) for v in order]
    return nodes


def main(out):
    T = texts()
    idx = json.load(open(IDX))
    sets = S.load()
    bysid = {fnv(k): k for k in sets}
    nodes = tasks()
    c = DcFile(open(os.path.join(DC, "chapters.bin"), "rb").read())
    areas = {fnv(k): v for k, v in AREAS.items()}
    start = {}
    chapters = []
    for i in range(0x2f):
        e = 0x268 + 0x68 * i
        t = T(c.q(e + 8)) or ""
        if t in ("", "COMPLETE"):
            continue
        ch = {"n": i + 1, "title": t, "area": c.q(e + 0x30), "parts": []}
        chapters.append(ch)
        start[c.q(e + 0x18)] = ch
    # area names: the known ids, else the farm / Santa Barbara / epilogue groups by their chapter
    for ch in chapters:
        ch["area"] = areas.get(ch["area"]) or {"The Farm": "The Farm", "Epilogue": "Epilogue", "Tracking Lesson": "Seattle Day 1 (Abby)"}.get(ch["title"]) or "Santa Barbara"
    used = set()

    def add(ch, node, part, pre):
        name, _tid, lsid = part
        ls = bysid.get(lsid)
        if not ls:
            return
        lv = [x for x in S.leaves(sets, [ls])[0] if x in idx or x + "-ingame" in idx]
        if not any(idx.get(x, [0, 0, 0])[2] > 4096 and not x.startswith(("part-", "sky-")) for x in lv):
            return
        used.add(ls)
        if ch["parts"] and ch["parts"][-1]["set"] == ls:
            ch["parts"][-1]["steps"].append(name)
            return
        ch["parts"].append({"title": nice(name, pre), "set": ls, "steps": [name]})
    cur = None
    for nd in NODES:
        pre = prefix([p[0] for p in nodes[nd]])
        for part in nodes[nd]:
            cur = start.get(part[1], cur) or chapters[0]
            add(cur, nd, part, pre)
    out_areas = []
    for ch in chapters:
        if not ch["parts"]:
            print("chapter without parts:", ch["title"])
            continue
        if not out_areas or out_areas[-1]["title"] != ch["area"]:
            out_areas.append({"title": ch["area"], "chapters": []})
        out_areas[-1]["chapters"].append({"n": ch["n"], "title": ch["title"], "parts": ch["parts"]})
    lost = {"title": "Lost Levels", "chapters": []}
    for nd, t in LOST:
        if nd not in nodes:
            continue
        ch = {"n": 0, "title": t.split(": ")[1], "parts": []}
        pre = prefix([p[0] for p in nodes[nd]])
        for part in nodes[nd]:
            add(ch, nd, part, pre)
        if ch["parts"]:
            lost["chapters"].append(ch)
    if lost["chapters"]:
        out_areas.append(lost)
    paks, setlv = {}, {}
    for s in sorted(used):
        lv = [x for x in S.leaves(sets, [s])[0] if x in idx or x + "-ingame" in idx]
        setlv[s] = lv
        for x in lv:
            for n in (x, x + "-ingame", x + "-phys"):
                if n in idx:
                    paks[n] = [idx[n][0], idx[n][2]]
    os.makedirs(out, exist_ok=True)
    json.dump({"source": "chapters.bin + tasks.bin + level sets of the game", "areas": out_areas, "sets": setlv, "paks": paks},
              open(os.path.join(out, "sp-campaign.json"), "w", encoding="utf8"), separators=(",", ":"))
    n = sum(len(c["parts"]) for a in out_areas for c in a["chapters"])
    print(f"{len(out_areas)} areas, {sum(len(a['chapters']) for a in out_areas)} chapters, {n} parts, {len(setlv)} level sets, {len(paks)} paks, "
          f"{sum(v[1] for k, v in paks.items() if not k.startswith(('part-', 'sky-'))) / 1e9:.1f} GB")
    for a in out_areas:
        print(a["title"])
        for ch in a["chapters"]:
            print("   ", ch["n"], ch["title"], len(ch["parts"]), [p["title"] for p in ch["parts"]][:3])
    # MP: the Factions II maps, our maps, and the ones that were in the rotation earlier
    spec = json.load(open(os.path.join(TOOLS, "maps", "sp_maps.json"), encoding="utf8"))["maps"]
    rows = [{"key": k, "name": n2, "group": "Factions II maps"} for k, n2 in (("forest", "Forest"), ("gas-station", "Gas Station"), ("school", "School"),
            ("shipyard", "Shipyard"), ("resort", "Resort"), ("seraphite-camp", "Seraphite Camp"), ("houses", "Houses"), ("hospital-ellie", "Hospital"))]
    for m in spec:
        if m["key"] in [r["key"] for r in rows]:
            continue
        if m.get("build"):
            rows.append({"key": m["key"], "name": m["name"].replace(" (Part I)", ""), "group": "Part I maps" if m["key"].startswith("p1-") else "Our maps from the campaign"})
        elif m.get("index"):
            rows.append({"key": m["key"], "name": m["name"], "group": "Used earlier (dropped)"})
    order = ["Factions II maps", "Our maps from the campaign", "Part I maps", "Used earlier (dropped)"]
    rows.sort(key=lambda r: (order.index(r["group"]), 0 if r["group"] == order[0] else 1, "" if r["group"] == order[0] else r["name"]))
    json.dump({"maps": rows}, open(os.path.join(out, "mp-maps.json"), "w", encoding="utf8"), indent=1)
    print(len(rows), "MP maps")


if __name__ == "__main__":
    main(sys.argv[1])
