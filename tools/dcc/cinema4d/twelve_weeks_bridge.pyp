"""Twelve Weeks bridge for Cinema 4D (R23+ / 2023+ / 2024+, Python 3).

Install: copy this folder (cinema4d/) into the C4D plugins folder (Preferences > Open Preferences Folder... > plugins), restart.
Extensions > Twelve Weeks Bridge opens a small dialog:
- Send scene / Send selected: FBX to <drop folder>\\live.fbx (temp name + rename, so the editor's DCC > Live link never reads half a
  file). The FBX carries the document unit (cm by default) in UnitScaleFactor; the editor converts to metres. C4D is Y-up
  left-handed; the FBX exporter writes right-handed Y-up. T2R_ORIGIN always goes along with a selection.
- Import editor export: the .fbx the editor writes next to its .glb (DCC > Export..., format FBX).
- Mark selected as collision / cover / climb / no collision / game prop (naming rules, DCC-BRIDGE-PLAN.md).
- Markers: nulls named T2R_<kind>; blockout kit from tools/dcc/blockout/kit.json (measured game metrics).

NOT TESTED in Cinema 4D yet (no C4D on the build machine). Plugin IDs 1064901..1064903 are placeholders: register real IDs on
developers.maxon.net before sharing the plugin outside the team.
"""
import json
import os
import time

import c4d
from c4d import gui, plugins

PLUGIN_ID = 1064901
HERE = os.path.dirname(os.path.abspath(__file__))
ROLE_SUFFIX = {"collision": "_col", "cover": "_cover", "climb": "_climb", "nocol": "_nocol"}
ROLE_COLOR = {"collision": c4d.Vector(1, 0.15, 0.15), "cover": c4d.Vector(0.24, 0.86, 0.35), "climb": c4d.Vector(1, 0.6, 0.18), "nocol": c4d.Vector(0.6, 0.6, 0.6)}
ALL_SUFFIXES = ("_col", "_collision", "_cover", "_climb", "_nocol")
MARKERS = [("intro0", "Intro team 0"), ("intro1", "Intro team 1"), ("respawn", "Respawn"), ("box", "Supply box"), ("satchel", "Satchel"),
           ("medkit", "Health kit"), ("itemspot", "Item spawner"), ("lootspot", "Loot spot"), ("lockbox0", "Safe team 0"), ("lockbox1", "Safe team 1")]
UNIT_M = {c4d.DOCUMENT_UNIT_KM: 1000.0, c4d.DOCUMENT_UNIT_M: 1.0, c4d.DOCUMENT_UNIT_CM: 0.01, c4d.DOCUMENT_UNIT_MM: 0.001,
          c4d.DOCUMENT_UNIT_UM: 1e-6, c4d.DOCUMENT_UNIT_NM: 1e-9, c4d.DOCUMENT_UNIT_MILE: 1609.344, c4d.DOCUMENT_UNIT_YARD: 0.9144,
          c4d.DOCUMENT_UNIT_FOOT: 0.3048, c4d.DOCUMENT_UNIT_INCH: 0.0254}


def drop_folder():
    d = os.environ.get("T2R_DCC_DROP") or os.path.join(os.path.expanduser("~"), "Documents", "TwelveWeeks", "dcc")
    os.makedirs(d, exist_ok=True)
    return d


def live_path():
    return os.path.join(drop_folder(), "live.fbx")


def m2u(doc):
    """document units per metre"""
    try:
        scale, unit = doc[c4d.DOCUMENT_DOCUNIT].GetUnitScale()
        return 1.0 / (scale * UNIT_M.get(unit, 0.01))
    except Exception:
        return 100.0


def walk(op):
    while op:
        yield op
        for c in walk(op.GetDown()):
            yield c
        op = op.GetNext()


def origin_obj(doc):
    for o in walk(doc.GetFirstObject()):
        if o.GetName().upper() == "T2R_ORIGIN":
            return o
    return None


def strip_role(name):
    low = name.lower()
    for s in ALL_SUFFIXES:
        if low.endswith(s):
            return name[: -len(s)]
    return name


def fbx_settings():
    plug = plugins.FindPlugin(c4d.FORMAT_FBX_EXPORT, c4d.PLUGINTYPE_SCENESAVER)
    if plug is None:
        return
    data = {}
    if not plug.Message(c4d.MSG_RETRIEVEPRIVATEDATA, data):
        return
    ex = data.get("imexporter")
    if ex is None:
        return
    for k, v in (("FBXEXPORT_CAMERAS", False), ("FBXEXPORT_LIGHTS", False), ("FBXEXPORT_TRACKS", False), ("FBXEXPORT_PLA", False),
                 ("FBXEXPORT_TEXTURES", False), ("FBXEXPORT_EMBED_TEXTURES", False), ("FBXEXPORT_ASCII", False), ("FBXEXPORT_SELECTION_ONLY", False)):
        if hasattr(c4d, k):
            try:
                ex[getattr(c4d, k)] = v
            except Exception:
                pass


def send(doc, selection_only):
    path = live_path()
    tmp = path[:-4] + ".part.fbx"
    fbx_settings()
    t0 = time.time()
    if selection_only:
        objs = list(doc.GetActiveObjects(c4d.GETACTIVEOBJECTFLAGS_TOPLEVEL))
        org = origin_obj(doc)
        if org is not None and org not in objs:
            objs.append(org)
        src = c4d.documents.IsolateObjects(doc, objs)
        src[c4d.DOCUMENT_DOCUNIT] = doc[c4d.DOCUMENT_DOCUNIT]
    else:
        src = doc
    if not c4d.documents.SaveDocument(src, tmp, c4d.SAVEDOCUMENTFLAGS_DONTADDTORECENTLIST, c4d.FORMAT_FBX_EXPORT):
        raise RuntimeError("FBX export failed")
    os.replace(tmp, path)
    return path, time.time() - t0


def import_export(doc, path):
    before = set(o.GetGUID() for o in walk(doc.GetFirstObject()))
    c4d.documents.MergeDocument(doc, path, c4d.SCENEFILTER_OBJECTS | c4d.SCENEFILTER_MATERIALS, None)
    n = 0
    for o in walk(doc.GetFirstObject()):
        if o.GetGUID() in before:
            continue
        n += 1
        nm = o.GetName()
        if nm.upper() == "T2R_ORIGIN":
            protect(doc, o)
        elif nm.lower().endswith("_col"):
            color(o, "collision")
    c4d.EventAdd()
    return n


def protect(doc, o):
    """T2R_ORIGIN must not move: it carries the level origin of a re-centred export. Add a Protection tag."""
    if o.GetTag(c4d.Tprotection) is None:
        o.MakeTag(c4d.Tprotection)


def color(o, role):
    o[c4d.ID_BASEOBJECT_USECOLOR] = c4d.ID_BASEOBJECT_USECOLOR_ALWAYS
    o[c4d.ID_BASEOBJECT_COLOR] = ROLE_COLOR[role]


def mark(doc, role):
    doc.StartUndo()
    n = 0
    for o in doc.GetActiveObjects(c4d.GETACTIVEOBJECTFLAGS_CHILDREN):
        if o.GetType() == c4d.Onull:
            continue
        doc.AddUndo(c4d.UNDOTYPE_CHANGE_SMALL, o)
        o.SetName(strip_role(o.GetName()) + ROLE_SUFFIX.get(role, ""))
        if role in ROLE_COLOR:
            color(o, role)
        n += 1
    doc.EndUndo()
    c4d.EventAdd()
    return n


def add_marker(doc, kind):
    n = c4d.BaseObject(c4d.Onull)
    n.SetName("T2R_" + kind)
    n[c4d.NULLOBJECT_DISPLAY] = c4d.NULLOBJECT_DISPLAY_PYRAMID if hasattr(c4d, "NULLOBJECT_DISPLAY_PYRAMID") else c4d.NULLOBJECT_DISPLAY_AXIS
    n[c4d.NULLOBJECT_RADIUS] = 0.4 * m2u(doc)
    doc.StartUndo()
    doc.InsertObject(n)
    doc.AddUndo(c4d.UNDOTYPE_NEW, n)
    doc.EndUndo()
    doc.SetActiveObject(n)
    c4d.EventAdd()


def kit():
    for p in (os.path.join(HERE, "kit.json"), os.path.join(HERE, "..", "blockout", "kit.json")):
        if os.path.exists(p):
            with open(p, encoding="utf-8") as f:
                return json.load(f)["pieces"]
    return []


def build_piece(doc, piece, at_x=0.0):
    """game axes (x, y up, z right-handed) -> C4D (x, y, -z left-handed); cube pivot is its centre"""
    u = m2u(doc)
    parts = piece["parts"]
    root = c4d.BaseObject(c4d.Onull)
    root.SetName("kit_" + piece["id"])
    root.SetAbsPos(c4d.Vector(at_x * u, 0, 0))
    doc.InsertObject(root)
    doc.AddUndo(c4d.UNDOTYPE_NEW, root)
    for i, part in enumerate(parts):
        sx, sy, sz = part["size"]
        ox, oy, oz = part.get("offset", (0, 0, 0))
        c = c4d.BaseObject(c4d.Ocube)
        nm = "kit_" + piece["id"] + (part.get("suffix") or ("" if len(parts) == 1 else "_%d" % i))
        role = part.get("role", "render")
        c.SetName(nm + (ROLE_SUFFIX[role] if role != "render" else ""))
        c[c4d.PRIM_CUBE_LEN] = c4d.Vector(sx * u, sy * u, sz * u)
        c.SetRelPos(c4d.Vector(ox * u, (oy + sy / 2) * u, -oz * u))
        if role != "render":
            color(c, role)
        c.InsertUnderLast(root)
        doc.AddUndo(c4d.UNDOTYPE_NEW, c)
    return root


class Dlg(gui.GeDialog):
    B_SEND, B_SENDSEL, B_IMPORT, B_ART, B_KIT, B_KITALL, C_KIT, T_STATUS = 1000, 1001, 1002, 1003, 1004, 1005, 1006, 1007
    B_ROLE = 1100
    B_MARK = 1200
    ROLES = [("collision", "Collision"), ("cover", "Cover"), ("climb", "Climb"), ("nocol", "No collision"), ("render", "Plain")]

    def CreateLayout(self):
        self.SetTitle("Twelve Weeks Bridge")
        self.GroupBegin(0, c4d.BFH_SCALEFIT, 1, 0)
        self.AddStaticText(0, c4d.BFH_SCALEFIT, name="-> " + live_path())
        self.GroupBegin(0, c4d.BFH_SCALEFIT, 2, 0)
        self.AddButton(self.B_SEND, c4d.BFH_SCALEFIT, name="Send scene")
        self.AddButton(self.B_SENDSEL, c4d.BFH_SCALEFIT, name="Send selected")
        self.GroupEnd()
        self.AddButton(self.B_IMPORT, c4d.BFH_SCALEFIT, name="Import editor export (.fbx)...")
        self.AddStaticText(0, c4d.BFH_SCALEFIT, name="Mark selected as")
        self.GroupBegin(0, c4d.BFH_SCALEFIT, 3, 0)
        for i, (_, t) in enumerate(self.ROLES):
            self.AddButton(self.B_ROLE + i, c4d.BFH_SCALEFIT, name=t)
        self.AddButton(self.B_ART, c4d.BFH_SCALEFIT, name="Game prop...")
        self.GroupEnd()
        self.AddStaticText(0, c4d.BFH_SCALEFIT, name="Markers")
        self.GroupBegin(0, c4d.BFH_SCALEFIT, 2, 0)
        for i, (_, t) in enumerate(MARKERS):
            self.AddButton(self.B_MARK + i, c4d.BFH_SCALEFIT, name=t)
        self.GroupEnd()
        self.AddStaticText(0, c4d.BFH_SCALEFIT, name="Blockout kit (game metrics)")
        self.AddComboBox(self.C_KIT, c4d.BFH_SCALEFIT)
        for i, p in enumerate(kit()):
            self.AddChild(self.C_KIT, i, p["label"])
        self.GroupBegin(0, c4d.BFH_SCALEFIT, 2, 0)
        self.AddButton(self.B_KIT, c4d.BFH_SCALEFIT, name="Add piece")
        self.AddButton(self.B_KITALL, c4d.BFH_SCALEFIT, name="Add whole kit")
        self.GroupEnd()
        self.AddStaticText(self.T_STATUS, c4d.BFH_SCALEFIT, name="")
        self.GroupEnd()
        return True

    def say(self, t):
        self.SetString(self.T_STATUS, t)

    def Command(self, cid, msg):
        doc = c4d.documents.GetActiveDocument()
        try:
            if cid in (self.B_SEND, self.B_SENDSEL):
                self.say("sent %s (%.1f s)" % send(doc, cid == self.B_SENDSEL))
            elif cid == self.B_IMPORT:
                p = c4d.storage.LoadDialog(c4d.FILESELECTTYPE_SCENES, "Editor export (.fbx)", def_path=drop_folder())
                if p:
                    self.say("imported %d objects" % import_export(doc, p))
            elif self.B_ROLE <= cid < self.B_ROLE + len(self.ROLES):
                self.say("%d marked" % mark(doc, self.ROLES[cid - self.B_ROLE][0]))
            elif cid == self.B_ART:
                a = gui.InputDialog("Game art name", "jersey-barrier-concrete-b")
                if a:
                    for i, o in enumerate(doc.GetActiveObjects(c4d.GETACTIVEOBJECTFLAGS_TOPLEVEL)):
                        o.SetName("art_" + a + ("" if i == 0 else "__%d" % i))
                    c4d.EventAdd()
            elif self.B_MARK <= cid < self.B_MARK + len(MARKERS):
                add_marker(doc, MARKERS[cid - self.B_MARK][0])
            elif cid == self.B_KIT:
                pieces = kit()
                i = self.GetInt32(self.C_KIT)
                if 0 <= i < len(pieces):
                    doc.StartUndo()
                    build_piece(doc, pieces[i])
                    doc.EndUndo()
                    c4d.EventAdd()
            elif cid == self.B_KITALL:
                doc.StartUndo()
                x = 0.0
                for p in kit():
                    w = max(q["size"][0] + 2 * abs(q.get("offset", [0])[0]) for q in p["parts"])
                    x += w / 2
                    build_piece(doc, p, x)
                    x += w / 2 + 1.0
                doc.EndUndo()
                c4d.EventAdd()
        except Exception as e:
            self.say("error: %s" % e)
        return True


class Cmd(plugins.CommandData):
    dlg = None

    def Execute(self, doc):
        if self.dlg is None:
            self.dlg = Dlg()
        return self.dlg.Open(c4d.DLG_TYPE_ASYNC, pluginid=PLUGIN_ID, defaultw=320, defaulth=480)

    def RestoreLayout(self, sec_ref):
        if self.dlg is None:
            self.dlg = Dlg()
        return self.dlg.Restore(pluginid=PLUGIN_ID, secret=sec_ref)


if __name__ == "__main__":
    plugins.RegisterCommandPlugin(PLUGIN_ID, "Twelve Weeks Bridge", 0, None, "Send blockouts to the Twelve Weeks level editor", Cmd())
