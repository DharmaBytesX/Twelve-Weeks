"""Twelve Weeks bridge for 3ds Max (2022+ with Python 3 / pymxs; PySide2 or PySide6).

Run: Scripting > Run Script... > this file (or drop it in the viewport). A "Twelve Weeks" panel docks on the right.
- Send scene / Send selected: FBX (Y-up, the scene's own system unit; the editor reads UnitScaleFactor, so cm, m or inch all
  come in as metres) to <drop folder>\\live.fbx, written to a temp name and renamed, so the editor's DCC > Live link never reads
  half a file. T2R_ORIGIN always goes along (it carries the level's world origin of a re-centred editor export).
- Import editor export: the .fbx the editor writes next to its .glb (DCC > Export..., format FBX).
- Mark as collision / cover / climb / no collision / game prop: the naming rules (tools/local/SceneEditor/DCC-BRIDGE-PLAN.md).
- Markers: Point helpers named T2R_<kind> at the scene origin of the active grid (move / rotate them).
- Blockout kit: boxes from tools/dcc/blockout/kit.json (measured game metrics, METRICS.md).

NOT TESTED in 3ds Max yet (no Max on the build machine). The editor side of FBX (assimp, units, Y-up / Z-up files) is tested with
Blender FBX files. Check once on the first real send: rotate a marker and compare its arrow in the editor (tools/dcc/README.md,
"Facing check").
"""
import json
import os
import time

import pymxs
from pymxs import runtime as rt

try:
    from PySide6 import QtCore, QtWidgets
except ImportError:  # Max 2024 and older
    from PySide2 import QtCore, QtWidgets

HERE = os.path.dirname(os.path.abspath(__file__))
ROLE_SUFFIX = {"collision": "_col", "cover": "_cover", "climb": "_climb", "nocol": "_nocol"}
ROLE_COLOR = {"collision": (255, 40, 40), "cover": (60, 220, 90), "climb": (255, 155, 45), "nocol": (150, 150, 150)}
ALL_SUFFIXES = ("_col", "_collision", "_cover", "_climb", "_nocol")
MARKERS = [("intro0", "Intro team 0", (64, 128, 255)), ("intro1", "Intro team 1", (255, 140, 40)), ("respawn", "Respawn", (75, 215, 90)),
           ("box", "Supply box", (240, 200, 50)), ("satchel", "Satchel", (205, 165, 115)), ("medkit", "Health kit", (240, 64, 64)),
           ("itemspot", "Item spawner", (165, 100, 240)), ("lootspot", "Loot spot", (75, 205, 205)),
           ("lockbox0", "Safe team 0", (64, 128, 255)), ("lockbox1", "Safe team 1", (255, 140, 40))]


def drop_folder():
    d = os.environ.get("T2R_DCC_DROP") or os.path.join(os.path.expanduser("~"), "Documents", "TwelveWeeks", "dcc")
    os.makedirs(d, exist_ok=True)
    return d


def live_path():
    return os.path.join(drop_folder(), "live.fbx")


def m2u():
    """system units per metre"""
    return float(rt.units.decodeValue("1m"))


def strip_role(name):
    low = name.lower()
    for s in ALL_SUFFIXES:
        if low.endswith(s):
            return name[: -len(s)]
    return name


def origin_node():
    for n in rt.objects:
        if str(n.name).upper() == "T2R_ORIGIN":
            return n
    return None


def set_fbx_export():
    rt.FBXExporterSetParam("ResetExport")
    for k, v in (("Animation", False), ("Cameras", False), ("Lights", False), ("EmbedTextures", False), ("ASCII", False),
                 ("SmoothingGroups", True), ("Triangulate", False), ("UpAxis", "Y"), ("ScaleFactor", 1.0), ("ShowWarnings", False)):
        try:
            rt.FBXExporterSetParam(k, v)
        except Exception:
            pass


def send(selection_only):
    path = live_path()
    tmp = path[:-4] + ".part.fbx"
    prev = list(rt.selection)
    org = origin_node()
    if selection_only and org is not None:
        rt.selectMore(org)
    set_fbx_export()
    t0 = time.time()
    ok = rt.exportFile(tmp, rt.name("noPrompt"), selectedOnly=bool(selection_only), using=rt.FBXEXP)
    rt.select(prev) if prev else rt.clearSelection()
    if not ok or not os.path.exists(tmp):
        raise RuntimeError("FBX export failed")
    os.replace(tmp, path)
    return path, time.time() - t0


def import_export(path):
    rt.FBXImporterSetParam("ResetImport")
    for k, v in (("Mode", rt.name("create")), ("UpAxis", "Z"), ("ConvertUnit", "m"), ("Cameras", False), ("Lights", False)):
        try:
            rt.FBXImporterSetParam(k, v)
        except Exception:
            pass
    before = set(rt.objects)
    rt.importFile(path, rt.name("noPrompt"), using=rt.FBXIMP)
    new = [o for o in rt.objects if o not in before]
    for o in new:
        n = str(o.name)
        if n.upper() == "T2R_ORIGIN":
            rt.setTransformLockFlags(o, rt.name("all"))
            o.isFrozen = True
        elif n.lower().endswith("_col"):
            o.wirecolor = rt.color(*ROLE_COLOR["collision"])
            o.xray = True
    return len(new)


def mark(role):
    n = 0
    for o in rt.selection:
        if not rt.isKindOf(o, rt.GeometryClass):
            continue
        base = strip_role(str(o.name))
        o.name = base + ROLE_SUFFIX.get(role, "")
        rt.setUserProp(o, "t2r_role", role)
        if role in ROLE_COLOR:
            o.wirecolor = rt.color(*ROLE_COLOR[role])
        o.xray = role == "collision"
        n += 1
    return n


def mark_art(art):
    for i, o in enumerate(rt.selection):
        o.name = "art_" + art + ("" if i == 0 else "__%d" % i)
        rt.setUserProp(o, "t2r_art", art)


def add_marker(kind, color):
    p = rt.Point(name="T2R_" + kind, size=0.8 * m2u(), axistripod=True, cross=False, box=True, wirecolor=rt.color(*color))
    rt.select(p)
    return p


def kit():
    for p in (os.path.join(HERE, "kit.json"), os.path.join(HERE, "..", "blockout", "kit.json")):
        if os.path.exists(p):
            with open(p, encoding="utf-8") as f:
                return json.load(f)["pieces"]
    return []


def build_piece(piece, at_x=0.0):
    """game axes (x, y up, z) -> Max (x, -z, y); pivot bottom centre; sizes in metres -> system units"""
    u = m2u()
    root = None
    parts = piece["parts"]
    if len(parts) > 1:
        root = rt.Point(name="kit_" + piece["id"], size=0.3 * u)
        root.pos = rt.point3(at_x * u, 0, 0)
    made = []
    for i, part in enumerate(parts):
        sx, sy, sz = part["size"]
        ox, oy, oz = part.get("offset", (0, 0, 0))
        nm = "kit_" + piece["id"] + (part.get("suffix") or ("" if len(parts) == 1 else "_%d" % i))
        b = rt.Box(name=nm, width=sx * u, length=sz * u, height=sy * u)   # Box pivot = bottom centre, like the kit
        b.pos = rt.point3((ox + at_x) * u, -oz * u, oy * u)
        if root:
            b.parent = root
        role = part.get("role", "render")
        if role != "render":
            b.name = nm + ROLE_SUFFIX[role]
            b.wirecolor = rt.color(*ROLE_COLOR[role])
            b.xray = role == "collision" or part.get("marker", False)
        made.append(b)
    return made


def build_all():
    x = 0.0
    for p in kit():
        w = max(q["size"][0] + 2 * abs(q.get("offset", [0])[0]) for q in p["parts"])
        x += w / 2
        build_piece(p, x)
        x += w / 2 + 1.0


class Panel(QtWidgets.QDockWidget):
    def __init__(self, parent=None):
        super().__init__("Twelve Weeks", parent)
        self.setObjectName("TwelveWeeksBridge")
        w = QtWidgets.QWidget()
        lay = QtWidgets.QVBoxLayout(w)

        def btn(text, fn, row=None):
            b = QtWidgets.QPushButton(text)
            b.clicked.connect(lambda: self.run(fn))
            (row or lay).addWidget(b)
            return b

        lay.addWidget(QtWidgets.QLabel("Editor link -> " + live_path()))
        r = QtWidgets.QHBoxLayout()
        lay.addLayout(r)
        btn("Send scene", lambda: self.say("sent %s (%.1f s)" % send(False)), r)
        btn("Send selected", lambda: self.say("sent %s (%.1f s)" % send(True)), r)
        btn("Import editor export (.fbx)...", self.do_import)
        lay.addWidget(QtWidgets.QLabel("Mark selected as"))
        g = QtWidgets.QGridLayout()
        lay.addLayout(g)
        for i, (role, txt) in enumerate((("collision", "Collision"), ("cover", "Cover"), ("climb", "Climb"), ("nocol", "No collision"), ("render", "Plain"))):
            b = QtWidgets.QPushButton(txt)
            b.clicked.connect(lambda _=False, r_=role: self.run(lambda: self.say("%d marked" % mark(r_))))
            g.addWidget(b, i // 2, i % 2)
        btn("Game prop (art_)...", self.do_art)
        lay.addWidget(QtWidgets.QLabel("Markers"))
        g2 = QtWidgets.QGridLayout()
        lay.addLayout(g2)
        for i, (k, lab, col) in enumerate(MARKERS):
            b = QtWidgets.QPushButton(lab)
            b.clicked.connect(lambda _=False, k_=k, c_=col: self.run(lambda: add_marker(k_, c_)))
            g2.addWidget(b, i // 2, i % 2)
        lay.addWidget(QtWidgets.QLabel("Blockout kit (game metrics)"))
        self.kit = QtWidgets.QComboBox()
        for p in kit():
            self.kit.addItem(p["label"], p["id"])
        lay.addWidget(self.kit)
        r2 = QtWidgets.QHBoxLayout()
        lay.addLayout(r2)
        btn("Add piece", self.do_piece, r2)
        btn("Add whole kit", build_all, r2)
        self.status = QtWidgets.QLabel("")
        lay.addWidget(self.status)
        lay.addStretch(1)
        self.setWidget(w)

    def say(self, t):
        self.status.setText(t)

    def run(self, fn):
        try:
            with pymxs.undo(True, "Twelve Weeks"):
                fn()
            rt.redrawViews()
        except Exception as e:
            self.say("error: %s" % e)

    def do_import(self):
        p, _ = QtWidgets.QFileDialog.getOpenFileName(self, "Editor export", drop_folder(), "FBX (*.fbx)")
        if p:
            self.run(lambda: self.say("imported %d objects" % import_export(p)))

    def do_art(self):
        a, ok = QtWidgets.QInputDialog.getText(self, "Game prop", "Game art name:", text="jersey-barrier-concrete-b")
        if ok and a:
            self.run(lambda: mark_art(a))

    def do_piece(self):
        pid = self.kit.currentData()
        p = next((q for q in kit() if q["id"] == pid), None)
        if p:
            self.run(lambda: build_piece(p))


def show():
    try:
        main = QtWidgets.QWidget.find(rt.windows.getMAXHWND())
    except Exception:
        main = None
    for w in (main.findChildren(QtWidgets.QDockWidget, "TwelveWeeksBridge") if main else []):
        w.close()
        w.deleteLater()
    d = Panel(main)
    if main is not None and hasattr(main, "addDockWidget"):
        main.addDockWidget(QtCore.Qt.RightDockWidgetArea, d)
    d.setFloating(main is None or not hasattr(main, "addDockWidget"))
    d.show()
    return d


if __name__ == "__main__":
    _panel = show()
