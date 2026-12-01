"""SDK Asset Viewer, Customization composer: the CUSTOMIZE item lists for the editor, and a bake of any outfit to a .skin.

  python sdk_compose.py export [--out resources]          -> <out>/sdk-outfits.json (every faction / sex list, wearable categories)
  python sdk_compose.py bake --fac wlf --sex m --pick hat=0,mask=0,torso=3,lower=0,backpack=0,face=4 --out <file.skin>
                                                          -> <file.skin> (T2RS, same as the stage looks) + <file.skin>.json (parts, misses)

The item table is tools/features/customize_items.py table (the game's own CUSTOMIZE lists: parts, cloth props, paks, hide lists).
The outfit = every picked item's parts minus every picked item's hide list (customize_core.h cz_select), plus the picked cloth props.
The mesh, skin weights and virtual joints come from tools/models/editor_pose_bake.py (build_look). Virtual joints are FROZEN to the
stage bake's _virtual.json: a helper that would need a new virtual joint takes the nearest one of the same kind, else its anchor joint,
so the baked clips (clips/<sex>/*.anim) play on any composed outfit with no new clip bake.

Read only. Pak sources (first found): the card paks (cz-scratch/cardpaks), the data build's mod paks (<tools root>/re/modfs_feat/actor97, then t2r-overlay),
the hat / half mask / KELLIE folders of customize_items, re/models/armor-ref, then the game's sp-common.psarc / world psarc (extracted
into <poses>/_paks/actor97 by p1_archive, as editor_pose_bake does).

Tools root (customize_items + editor_pose_bake): env T2R_SDK_TOOLS, else the first checkout below that has both files.
"""
import argparse
import json
import os
import sys
import time

TOOLS_CANDIDATES = [p for p in os.environ.get("T2R_SDK_TOOLS_CANDIDATES", "").split(os.pathsep) if p]
WEAR = ("hat", "mask", "torso", "lower", "backpack", "face")       # the categories with parts (melee / sex: no mesh)


def tools_root():
    for c in [os.environ.get("T2R_SDK_TOOLS")] + TOOLS_CANDIDATES:
        if c and os.path.exists(os.path.join(c, "tools", "models", "editor_pose_bake.py")) and \
                os.path.exists(os.path.join(c, "tools", "features", "customize_items.py")):
            return c
    raise SystemExit("no tools checkout with customize_items.py + editor_pose_bake.py (set T2R_SDK_TOOLS)")


ROOT = tools_root()
sys.path[:0] = [os.path.join(ROOT, "tools", "features"), os.path.join(ROOT, "tools", "models")]
import customize_items as ci  # noqa: E402

CARD_PAKS = os.environ.get("T2R_CZ_PAKS", "")
MOD_PAKS = os.environ.get("T2R_CZ_MODPAKS", "")
GASMASK_WORK = os.path.join(os.environ.get("T2R_CZ_WORK", ""), "gasmasks")


def find_pak(n, extract=True):
    """pak name -> file path, None when not found (customize_cards.pak_path order, then the game archives)"""
    for c in (n, n + "-crowd", n + "-low"):
        f = os.path.join(CARD_PAKS, c + ".pak")
        if os.path.exists(f):
            return f
    for d in (os.path.join(ROOT, "re", "modfs_feat", "actor97"), MOD_PAKS):     # the tools checkout's own data build first
        f = os.path.join(d, n + ".pak")
        if os.path.exists(f):
            return f
    if n.startswith("t2r-gm-"):
        f = os.path.join(GASMASK_WORK, n + ".pak")
        return f if os.path.exists(f) else None
    if n.startswith("t2r-hw-"):
        fit = ci.HATS_FIT["paks"] if ci.HATS_FIT else {}
        f = os.path.join(ci.HATS_FIT_DIR if n in fit else ci.HATS_DIR, n + ".pak")
        return f if os.path.exists(f) else None
    for pre, d in (("scar-t2r-hf", ci.HALFMASK_DIR), ("t2r-kl-", ci.KELLIE_DIR), ("t2r-hh-", ci.HATS_FIT_DIR),
                   ("t2r-fh-", ci.FACEFIT_DIR), ("t2r-hp-", ci.HAIRPARTS_DIR), ("scar-t2r-", ci.PORTS_DIR)):
        if d and n.startswith(pre):
            f = os.path.join(d, n + ".pak")
            if os.path.exists(f):
                return f
    if n.startswith("t2r-") or n.startswith("scar-t2r-") or n.startswith("militia-t2r-"):
        return None                     # a mod pak that is in none of the folders
    import editor_pose_bake as epb
    for b in epb.ARMOR_REF:
        f = os.path.join(b, n + ".pak")
        if os.path.exists(f):
            return f
    f = os.path.join(epb.OUT, "_paks", "actor97", n + ".pak")
    if os.path.exists(f) or not extract:
        return f if os.path.exists(f) else None
    arc = getattr(ci, "WORLD_STOCK", {}).get(n, "sp-common.psarc")
    import subprocess
    os.makedirs(os.path.dirname(f), exist_ok=True)
    subprocess.run([sys.executable, "-I", epb.MAIN + "/tools/part1/p1_archive.py", "extract", epb.GAME_MAIN + "/" + arc,
                    os.path.join(epb.OUT, "_paks"), "actor97/" + n + ".pak"], capture_output=True, text=True)
    return f if os.path.exists(f) else None


def skin_colours():
    """(fac, sex) -> {face row label: rgb}: the look palette colour the engine tints the skin with (the kit hands' material, the ported skin
    cards: g_tNdFetchInstanceTintMask01Map). Seraphites: the game's palette colour of the look the head comes from (wlf_face_tint.py SCAR,
    read off characters.bin; a head without one takes the default face's, as customize_looks does). WLF: the tone group colour
    (customize_items.wlf_tones) when the hand-tint copies are on, else none (the WLF stock records have no palette)."""
    import ast
    scar = {}
    try:
        src = open(os.path.join(ROOT, "tools", "models", "wlf_face_tint.py"), encoding="utf8").read()
        tree = ast.parse(src)
        for node in tree.body:
            if isinstance(node, ast.Assign) and any(getattr(t, "id", "") == "SCAR" for t in node.targets):
                scar = ast.literal_eval(node.value)
    except Exception as e:
        print("skin colours: %s" % e, file=sys.stderr)
    T = ci.table()
    out = {}
    for (fac, sex), L in T.items():
        faces = L.get("face", [])
        cols = {}
        if fac == "scar" and scar.get(sex):
            def num(it):
                hd = it["parts"][0] if it["parts"] else ""
                return hd.split("-head-")[1][:2] if "-head-" in hd else ""
            dflt = faces[ci.DEFAULTS.get((fac, sex), {}).get("face", 0)] if faces else None
            dcol = scar[sex].get(num(dflt)) if dflt else None
            for it in faces:
                c = scar[sex].get(num(it), dcol)
                if c:
                    cols[it["label"]] = [round(float(x), 3) for x in c]
        elif fac == "wlf" and ci.HANDTINT:
            of, rgb, _miss = ci.wlf_tones(sex)
            for i, it in enumerate(faces):
                cols[it["label"]] = rgb[of[i]]
        out[(fac, sex)] = cols
    return out


def lists():
    T = ci.table()
    out = {}
    for (fac, sex), L in T.items():
        out["%s-%s" % (fac, sex)] = {c: [dict(label=it["label"], parts=list(it["parts"]), props=list(it["props"]), paks=list(it["paks"]),
                                              hide=list(it.get("hide", ())), hid=int(it.get("hid", 0)), tier=it.get("tier", 1))
                                         for it in L.get(c, ())] for c in WEAR}
    return out


def do_export(out_dir):
    t0 = time.time()
    L = lists()
    miss = {}
    for key, cats in L.items():
        for c, rows in cats.items():
            for r in rows:
                r["missing"] = [p for p in r["paks"] if find_pak(p, extract=False) is None and not _stock(p)]
                for p in r["missing"]:
                    miss[p] = miss.get(p, 0) + 1
    skins = skin_colours()
    for key, cats in L.items():
        fac, sex = key.split("-")
        for r in cats.get("face", ()):
            r["skin"] = skins.get((fac, sex), {}).get(r["label"])
    defaults = {"%s-%s" % k: dict(v) for k, v in ci.DEFAULTS.items()}
    for key, d in defaults.items():         # (DEFAULTS has no mask: NONE = row 0)
        for c in WEAR:
            d.setdefault(c, 0)
    doc = dict(source=os.path.basename(ROOT), cats=list(WEAR), labels={c: ci.CAT_LABEL[c] for c in WEAR},
               factions={"wlf": ci.FAC_LABEL["wlf"], "scar": ci.FAC_LABEL["scar"]}, defaults=defaults, lists=L)
    os.makedirs(out_dir, exist_ok=True)
    p = os.path.join(out_dir, "sdk-outfits.json")
    with open(p, "w", encoding="utf8") as f:
        json.dump(doc, f, indent=0)
    n = sum(len(rows) for cats in L.values() for rows in cats.values())
    print("%s: %d rows, %d paks not found %s (%.1f s)" % (p, n, len(miss), sorted(miss)[:12], time.time() - t0))


def _stock(p):
    """a stock pak that is not extracted yet (find_pak extracts it on the first bake)"""
    return not (p.startswith("t2r-") or p.startswith("scar-t2r-") or p.startswith("militia-t2r-"))


NN_SLOW = "near = np.concatenate([np.argmin(((c[:, None, :] - bv[None]) ** 2).sum(2), 1) for c in np.array_split(V[k], max(1, len(V[k]) // 128))])"
NN_FAST = "near = __import__('scipy.spatial', fromlist=['cKDTree']).cKDTree(bv).query(V[k])[1]"


# editor_pose_bake.pak_parts names a submesh by its actor (look part); the stage looks never met these forms, CUSTOMIZE rows do:
# heads under head_mesh_grp (WLF kits, the hats cut out of heads), sleeves named ..._uparm_lShape_... (WLF kits 04 / 06 / 07)
PARTS_FIX = [('if "head_grp" in path_low:', 'if "head_grp" in path_low or "head_mesh_grp" in path_low:'),
             ('re.search(r"(uparm|loarm|upleg|loleg)_([lr])_", low + "_")', 're.search(r"(uparm|loarm|upleg|loleg)_([lr])(?:_|shape)", low + "_")')]


def patched(epb, name, fixes):
    """epb.<name> recompiled from its own source with the (old, new) replacements; the original (with a note) when one is not found"""
    import inspect
    import textwrap
    fn = getattr(epb, name)
    src = textwrap.dedent(inspect.getsource(fn))
    for old, new in fixes:
        if old not in src:
            print("sdk_compose: %s changed upstream (%r not found): unpatched" % (name, old[:40]), file=sys.stderr)
            return fn
        src = src.replace(old, new)
    ns = {}
    exec(compile(src, epb.__file__, "exec"), epb.__dict__, ns)
    return ns[name]


def fast_build_look(epb):
    """editor_pose_bake.build_look with the cloth's nearest body vertex found by a k-d tree (same result; the brute-force search took
    20 - 30 s for a long coat). Made from the checkout's own source, so it follows upstream; the original when the line is not there."""
    if getattr(epb, "_sdk_fast", None) is None:
        import inspect
        import textwrap
        src = textwrap.dedent(inspect.getsource(epb.build_look))
        if NN_SLOW in src:
            ns = {}
            exec(compile(src.replace(NN_SLOW, NN_FAST), epb.__file__, "exec"), epb.__dict__, ns)
            epb._sdk_fast = ns["build_look"]
        else:
            epb._sdk_fast = epb.build_look
    return epb._sdk_fast


class FrozenVirtuals:
    """editor_pose_bake.Virtuals limited to the stage bake's rows: the clips carry matrices for those joints only"""
    def __init__(self, rig, rows):
        self.rig = rig
        self.rows = [tuple(r) for r in rows]
        self.keys = {r: rig.nj + i for i, r in enumerate(self.rows)}
        self.near = 0
        self.anchor = 0

    def get(self, kind, A, t, B=None, Pn=None):
        key = (kind, A, round(t, 2), B, Pn)
        if key in self.keys:
            return self.keys[key]
        same = [(abs(r[2] - t), self.keys[r]) for r in self.rows if r[0] == kind and r[1] == A and r[3] == B and r[4] == Pn]
        if same:
            self.near += 1
            return min(same)[1]
        self.anchor += 1
        return self.rig.by_name[A]


COLOUR_PARAMS = ("g_baseColorOverlayTint01", "g_baseColorTint01", "g_baseColorTint02", "g_baseColorBrightness01", "g_baseColorBrightness03",
                 "g_baseColorSaturate01", "g_baseColorSaturate03", "g_baseColorLightness01", "g_finalBaseColorMultiplier", "g_baseColor01")


def colours(paths):
    """submesh leaf name -> the colour params the CUSTOMIZE card renderer uses (customize_card_render._colour: the garment / skin / hair
    colour is a tint on a grey albedo, linear albedo x 2 x g_baseColorOverlayTint01 weighed by the adjust mask)"""
    sys.path.insert(0, os.path.join(ROOT, "tools", "models", "portrait_cast"))
    try:
        import matdecode
    except Exception as e:
        print("colours: no matdecode: %s" % e, file=sys.stderr)
        return {}
    out = {}
    for f in paths:
        try:
            for r in matdecode.decode(f):
                par = {k: [round(x, 4) for x in v] for k, v in r.get("par", {}).items() if k in COLOUR_PARAMS}
                if par and r["name"] not in out:
                    out[r["name"]] = par
        except Exception as e:
            print("colours: %s: %s" % (os.path.basename(f), e), file=sys.stderr)
    return out


def do_bake(fac, sex, pick, out):
    import editor_pose_bake as epb
    t0 = time.time()
    T = ci.table()[(fac, sex)]
    items = {}
    for c in WEAR:
        i = pick.get(c, ci.DEFAULTS.get((fac, sex), {}).get(c, 0))      # (a category not picked: the game's default row)
        rows = T.get(c, ())
        if rows:
            items[c] = rows[max(0, min(i, len(rows) - 1))]
    hide = set(h for it in items.values() for h in it.get("hide", ()))
    want = [p for it in items.values() for p in it["parts"] if p not in hide]
    props = [p for it in items.values() for p in it["props"]]
    paks = []
    for it in items.values():
        for p in it["paks"]:
            if p not in paks:
                paks.append(p)
    wanted = set(want)
    got, missing_paks, unmatched, leaves = set(), [], [], []
    path_of = {}
    for p in paks:
        f = find_pak(p)
        if f is None:
            missing_paks.append(p)
        else:
            path_of[p] = f
    if getattr(epb, "_sdk_orig_pak_parts", None) is None:       # (a second bake in one process: not the wrapper)
        epb._sdk_orig_pak_parts = patched(epb, "pak_parts", PARTS_FIX)
    orig_parts = epb._sdk_orig_pak_parts

    def filtered(path, skip, rig):
        name = os.path.basename(path)[:-4]
        pk = next((k for k, v in path_of.items() if os.path.normcase(v) == os.path.normcase(path)), name)
        parts, bbox = orig_parts(path, skip, rig)
        empty = set(x[0] for x in parts if not len(x[4]))
        parts = [x for x in parts if len(x[4])]       # (a cut-out hat pak / a ported skin card keeps submeshes collapsed to no triangle)
        if pk in props:                         # a cloth prop: all of it
            got.add(pk)
            leaves.extend(x[1] for x in parts)
            return parts, bbox
        # a part whose pak carries another name (militia-male-hat-15 in militia-male-hat-15-detach, a -crowd card copy): the pak's own
        # actor name stands for the wanted part it starts with
        alias = {}
        for x in parts:
            if x[0] not in wanted:
                w = max((w for w in wanted if x[0].startswith(w + "-")), key=len, default=None)
                if w:
                    alias[x[0]] = w
        parts = [(alias.get(x[0], x[0]),) + tuple(x[1:]) for x in parts]
        keep = [x for x in parts if x[0] in wanted]
        got.update(alias.get(w, w) for w in empty if alias.get(w, w) in wanted)      # (there, with nothing to draw)
        got.update(x[0] for x in keep)
        leaves.extend(x[1] for x in keep)       # (build_look appends the parts in this order: leaves[i] = the game submesh of skin part i)
        if not keep and not all(x[0] in hide for x in parts):
            unmatched.append((pk, sorted(set(x[0] for x in parts))[:8]))
        return keep, bbox
    # a pak none of whose item's parts is drawn (HOOD DOWN's hood up pak, every part hidden by another pick) is not read at all
    drawn_paks = set(p for it in items.values() if any(x not in hide for x in it["parts"]) or it["props"] for p in it["paks"])
    specs = [(p, (), p in props) for p in paks if p in path_of and p in drawn_paks]
    if not specs:
        raise SystemExit("nothing to bake: no pak found " + ", ".join(missing_paks))
    look = "t2r-sdk-compose"
    epb.LOOKS[look] = ({"m": "m", "f": "f"}[sex], specs)
    epb.pak_path = lambda n: path_of[n]
    epb.pak_parts = filtered
    rig = epb.Rig(sex)
    virt = FrozenVirtuals(rig, epb.load_virtual()[sex])
    L = fast_build_look(epb)(look, rig, virt)
    os.makedirs(os.path.dirname(os.path.abspath(out)), exist_ok=True)
    epb.write_skin(out, L, rig.nj + len(virt.rows))
    meta = dict(fac=fac, sex=sex, items={c: it["label"] for c, it in items.items()}, parts=sorted(got), paks=paks,
                part_leaves=leaves if len(leaves) == len(L["parts"]) else [],
                colours=colours([path_of[p] for p, _, _ in specs]),
                skin=skin_colours().get((fac, sex), {}).get(items["face"]["label"]) if "face" in items else None,
                missing_paks=missing_paks, pak_files={k: os.path.abspath(v) for k, v in path_of.items()}, missing_parts=sorted(wanted - got), hidden=sorted(hide & set(p for it in items.values() for p in it["parts"])),
                unmatched_paks=unmatched, vertices=int(len(L["pos"])), triangles=int(L["tris"].size // 3), joints=int(rig.nj + len(virt.rows)),
                virtual_near=virt.near, virtual_anchor=virt.anchor, seconds=round(time.time() - t0, 1), source=os.path.basename(ROOT))
    with open(out + ".json", "w", encoding="utf8") as f:
        json.dump(meta, f, indent=1)
    print(json.dumps({k: meta[k] for k in ("items", "vertices", "triangles", "missing_paks", "missing_parts", "virtual_near", "virtual_anchor", "seconds")}))


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("cmd", choices=("export", "bake"))
    ap.add_argument("--out", default=None)
    ap.add_argument("--fac", default="wlf")
    ap.add_argument("--sex", default="m")
    ap.add_argument("--pick", default="")
    a = ap.parse_args()
    if a.cmd == "export":
        do_export(a.out or os.path.join(os.path.dirname(os.path.abspath(__file__)), "..", "resources"))
    else:
        pick = {k: int(v) for k, v in (x.split("=") for x in a.pick.split(",") if x)}
        do_bake(a.fac, a.sex, pick, a.out or os.path.join(os.environ.get("TEMP", "."), "sdk-compose.skin"))


if __name__ == "__main__":
    main()
