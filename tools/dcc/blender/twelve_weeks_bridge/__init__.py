"""Twelve Weeks bridge for Blender (3.6+ / 4.x).

Sends the scene or the selection to the Twelve Weeks level editor as glTF (.glb, metres, +Y up) into a drop folder the editor's
DCC > Live link watches, imports the editor's own exports, adds map marker empties, tags meshes with the naming rules
(*_col, *_cover, *_climb, *_nocol, art_<prop>) and builds the blockout kit from tools/dcc/blockout/kit.json (game metrics).
Contract: tools/local/SceneEditor/DCC-BRIDGE-PLAN.md and tools/dcc/README.md.
"""

bl_info = {
    "name": "Twelve Weeks Bridge",
    "author": "Twelve Weeks",
    "version": (1, 0, 0),
    "blender": (3, 6, 0),
    "location": "View3D > Sidebar > Twelve Weeks",
    "description": "Send blockouts and props to the Twelve Weeks level editor (glTF live link), markers, naming rules, blockout kit",
    "category": "Import-Export",
}

import json
import os
import time

import bpy
from bpy.props import BoolProperty, EnumProperty, FloatProperty, StringProperty

ROLE_SUFFIX = {"COLLISION": "_col", "COVER": "_cover", "CLIMB": "_climb", "NOCOL": "_nocol"}
ROLE_COLOR = {"COLLISION": (1.0, 0.15, 0.15, 0.5), "COVER": (0.24, 0.86, 0.35, 1.0), "CLIMB": (1.0, 0.6, 0.18, 1.0), "NOCOL": (0.6, 0.6, 0.6, 1.0)}
ALL_SUFFIXES = ("_col", "_collision", "_cover", "_climb", "_nocol")

# token, label, colour (matches the editor's marker colours)
MARKERS = [
    ("intro0", "Intro spawn, team 0", (0.25, 0.5, 1.0, 1.0)),
    ("intro1", "Intro spawn, team 1", (1.0, 0.55, 0.15, 1.0)),
    ("respawn", "Respawn", (0.3, 0.85, 0.35, 1.0)),
    ("box", "Supply box", (0.95, 0.78, 0.2, 1.0)),
    ("satchel", "Supply satchel", (0.8, 0.65, 0.45, 1.0)),
    ("medkit", "Health kit", (0.95, 0.25, 0.25, 1.0)),
    ("itemspot", "Item spawner", (0.65, 0.4, 0.95, 1.0)),
    ("lootspot", "Loot spot", (0.3, 0.8, 0.8, 1.0)),
    ("lockbox0", "Interrogation safe, team 0", (0.25, 0.5, 1.0, 1.0)),
    ("lockbox1", "Interrogation safe, team 1", (1.0, 0.55, 0.15, 1.0)),
]
MARKER_COLOR = {t: c for t, _, c in MARKERS}


def _default_drop():
    docs = os.path.join(os.path.expanduser("~"), "Documents")
    return os.path.join(docs, "TwelveWeeks", "dcc")


def _prefs(context):
    a = context.preferences.addons.get(__name__)
    return a.preferences if a else None


def _drop_folder(context):
    p = _prefs(context)
    d = os.environ.get("T2R_DCC_DROP") or (p.drop_folder if p and p.drop_folder else _default_drop())
    os.makedirs(d, exist_ok=True)
    return d


def _live_path(context):
    p = _prefs(context)
    name = p.live_name if p and p.live_name else "live.glb"
    if not name.lower().endswith((".glb", ".gltf")):
        name += ".glb"
    return os.path.join(_drop_folder(context), name)


def _clean(name):
    """Name without Blender's copy suffix (.001)."""
    n = name
    while len(n) > 4 and n[-4] == "." and n[-3:].isdigit():
        n = n[:-4]
    return n


def _strip_role(name):
    base = _clean(name)
    low = base.lower()
    for s in ALL_SUFFIXES:
        if low.endswith(s):
            return base[: -len(s)]
    return base


def _origin_object():
    for o in bpy.data.objects:
        if _clean(o.name).upper() == "T2R_ORIGIN":
            return o
    return None


def _units_warning(context):
    us = context.scene.unit_settings
    if us.system != "METRIC" or abs(us.scale_length - 1.0) > 1e-6:
        return "Scene units are not metric with unit scale 1: glTF writes Blender units as metres."
    return ""


# ---------------------------------------------------------------- kit

def _kit_path():
    here = os.path.dirname(os.path.abspath(__file__))
    for p in (os.path.join(here, "kit.json"), os.path.join(here, "..", "..", "blockout", "kit.json")):
        if os.path.exists(p):
            return os.path.normpath(p)
    return None


def _load_kit():
    p = _kit_path()
    if not p:
        return []
    with open(p, encoding="utf-8") as f:
        return json.load(f).get("pieces", [])


_KIT_CACHE = []


def _kit_items(self, context):
    global _KIT_CACHE
    if not _KIT_CACHE:
        _KIT_CACHE = [(k["id"], k["label"], k.get("note", "")) for k in _load_kit()] or [("none", "kit.json not found", "")]
    return _KIT_CACHE


def _box_mesh(name, size, offset=(0.0, 0.0, 0.0)):
    """Box mesh in GAME axes (x, y up, z) converted to Blender (x, -z, y); pivot at the bottom centre + offset."""
    sx, sy, sz = size
    ox, oy, oz = offset
    vs = []
    for x in (-sx / 2, sx / 2):
        for y in (0.0, sy):
            for z in (-sz / 2, sz / 2):
                gx, gy, gz = x + ox, y + oy, z + oz
                vs.append((gx, -gz, gy))
    # index = 4 a + 2 b + c
    faces = [(0, 1, 3, 2), (4, 6, 7, 5), (0, 4, 5, 1), (2, 3, 7, 6), (0, 2, 6, 4), (1, 5, 7, 3)]
    me = bpy.data.meshes.new(name)
    me.from_pydata(vs, [], faces)
    me.validate()
    me.update()
    # outward normals
    import bmesh
    bm = bmesh.new()
    bm.from_mesh(me)
    bmesh.ops.recalc_face_normals(bm, faces=bm.faces)
    bm.to_mesh(me)
    bm.free()
    return me


def _set_role(o, role):
    if role in ROLE_SUFFIX:
        o.name = _strip_role(o.name) + ROLE_SUFFIX[role]
        o["t2r_role"] = role.lower()
        o.color = ROLE_COLOR[role]
        if role == "COLLISION":
            o.display_type = "WIRE"
            o.show_in_front = True
        else:
            o.display_type = "SOLID"
    elif role == "RENDER":
        o.name = _strip_role(o.name)
        if "t2r_role" in o:
            del o["t2r_role"]
        o.display_type = "SOLID"


def _build_piece(context, piece, location):
    coll = context.collection
    parts = piece.get("parts") or [{"size": piece["size"], "offset": [0, 0, 0], "role": piece.get("role", "render"), "suffix": ""}]
    made = []
    root = None
    if len(parts) > 1:
        root = bpy.data.objects.new("kit_" + piece["id"], None)
        root.empty_display_type = "PLAIN_AXES"
        root.empty_display_size = 0.3
        root.location = location
        coll.objects.link(root)
        made.append(root)
    for i, part in enumerate(parts):
        nm = "kit_" + piece["id"] + (part.get("suffix") or ("" if len(parts) == 1 else "_%d" % i))
        me = _box_mesh(nm, part["size"], part.get("offset", (0, 0, 0)))
        o = bpy.data.objects.new(nm, me)
        coll.objects.link(o)
        if root:
            o.parent = root
        else:
            o.location = location
        role = (part.get("role") or "render").upper()
        if role != "RENDER":
            _set_role(o, role)
        if part.get("marker"):
            o.display_type = "WIRE"
        o["t2r_kit"] = piece["id"]
        made.append(o)
    return made


# ---------------------------------------------------------------- send / import

def _send(context, selection_only):
    path = _live_path(context)
    origin = _origin_object()
    prev_sel = [o for o in context.selected_objects]
    prev_active = context.view_layer.objects.active
    if selection_only and origin and not origin.select_get():
        origin.hide_select = False
        origin.select_set(True)
    tmp = path + ".part.glb"
    kw = dict(filepath=tmp, export_format="GLB", use_selection=selection_only, export_yup=True, export_apply=True,
              export_extras=True, export_cameras=False, export_lights=False, export_animations=False)
    # option names differ a little between Blender versions: drop the ones this version does not know
    props = bpy.ops.export_scene.gltf.get_rna_type().properties.keys()
    kw = {k: v for k, v in kw.items() if k in props}
    t0 = time.time()
    bpy.ops.export_scene.gltf(**kw)
    # one rename: the editor's live link never sees a half-written file
    os.replace(tmp, path)
    if origin:
        origin.hide_select = True
    for o in context.selected_objects:
        if o not in prev_sel:
            o.select_set(False)
    context.view_layer.objects.active = prev_active
    return path, time.time() - t0


def _after_import(objs):
    for o in objs:
        n = _clean(o.name)
        low = n.lower()
        if n.upper() == "T2R_ORIGIN":
            o.lock_location = (True, True, True)
            o.lock_rotation = (True, True, True)
            o.lock_scale = (True, True, True)
            o.hide_select = True
            o.empty_display_type = "SPHERE"
            o.empty_display_size = 0.5
            continue
        if o.type == "EMPTY" and n.upper().startswith("T2R_"):
            tok = n[4:].split("_", 1)[0].lower()
            if n.upper().startswith("MARKERS"):
                continue
            o.empty_display_type = "ARROWS"
            o.empty_display_size = 0.8
            o.color = MARKER_COLOR.get(tok, (1, 1, 1, 1))
            _facing_child(o)
            continue
        if o.type == "MESH" and (low.endswith("_col") or o.get("t2r_role") == "collision"):
            o.display_type = "WIRE"
            o.color = ROLE_COLOR["COLLISION"]


def _facing_child(o):
    """A small cone child pointing along the marker's game facing (Blender -Y), named facing_<marker> so the editor ignores it (no T2R_ prefix, no mesh)."""
    c = bpy.data.objects.new("facing_" + o.name, None)
    c.empty_display_type = "CONE"
    c.empty_display_size = 0.35
    c.parent = o
    c.location = (0.0, -0.6, 0.0)
    c.rotation_euler = (1.5707963, 0.0, 0.0)   # cone axis (+Y local) -> -Y
    c.hide_select = True
    c.color = o.color
    bpy.context.collection.objects.link(c)
    return c


class TWB_Preferences(bpy.types.AddonPreferences):
    bl_idname = __name__
    drop_folder: StringProperty(name="Drop folder", subtype="DIR_PATH", default=_default_drop(),
                                description="Folder the editor's DCC > Live link watches")
    live_name: StringProperty(name="Live file", default="live.glb")

    def draw(self, context):
        self.layout.prop(self, "drop_folder")
        self.layout.prop(self, "live_name")


class TWB_OT_send(bpy.types.Operator):
    """Write the scene (or the selection) as glTF to the editor's live-link file"""
    bl_idname = "twelve_weeks.send"
    bl_label = "Send to Twelve Weeks"
    selection_only: BoolProperty(name="Selection only", default=False)

    def execute(self, context):
        w = _units_warning(context)
        if w:
            self.report({"WARNING"}, w)
        if context.mode != "OBJECT":
            bpy.ops.object.mode_set(mode="OBJECT")
        path, dt = _send(context, self.selection_only)
        context.scene["t2r_last_send"] = time.strftime("%H:%M:%S")
        self.report({"INFO"}, "Sent to %s (%.1f s)" % (path, dt))
        return {"FINISHED"}


class TWB_OT_import(bpy.types.Operator):
    """Import an editor export (.glb / .gltf): markers become arrows, collision wireframe, T2R_ORIGIN locked"""
    bl_idname = "twelve_weeks.import_export"
    bl_label = "Import editor export"
    filepath: StringProperty(subtype="FILE_PATH")
    filter_glob: StringProperty(default="*.glb;*.gltf", options={"HIDDEN"})

    def invoke(self, context, event):
        self.filepath = _drop_folder(context) + os.sep
        context.window_manager.fileselect_add(self)
        return {"RUNNING_MODAL"}

    def execute(self, context):
        before = set(bpy.data.objects)
        bpy.ops.import_scene.gltf(filepath=self.filepath)
        new = [o for o in bpy.data.objects if o not in before]
        _after_import(new)
        self.report({"INFO"}, "Imported %d objects" % len(new))
        return {"FINISHED"}


class TWB_OT_role(bpy.types.Operator):
    """Tag the selected meshes with a naming rule"""
    bl_idname = "twelve_weeks.role"
    bl_label = "Mark as"
    role: EnumProperty(items=[("COLLISION", "Collision", "*_col: collision only, never drawn"),
                              ("COVER", "Cover", "*_cover: top outline gives cover edges"),
                              ("CLIMB", "Climb", "*_climb: top outline gives climb edges"),
                              ("NOCOL", "No collision", "*_nocol: render only"),
                              ("RENDER", "Plain (remove tag)", "")])

    def execute(self, context):
        n = 0
        for o in context.selected_objects:
            if o.type == "MESH":
                _set_role(o, self.role)
                n += 1
        self.report({"INFO"}, "%d mesh(es) marked %s" % (n, self.role.lower()))
        return {"FINISHED"}


class TWB_OT_art(bpy.types.Operator):
    """Mark the selected objects as an existing game prop (sp_maps.json props entry); the object origin is the prop's pivot"""
    bl_idname = "twelve_weeks.art"
    bl_label = "Mark as game prop"
    art: StringProperty(name="Game art name", default="jersey-barrier-concrete-b")

    def invoke(self, context, event):
        return context.window_manager.invoke_props_dialog(self)

    def execute(self, context):
        for i, o in enumerate(context.selected_objects):
            o.name = "art_" + self.art + ("" if i == 0 else "__%d" % i)
            o["t2r_art"] = self.art
        return {"FINISHED"}


class TWB_OT_marker(bpy.types.Operator):
    """Add a map marker empty at the 3D cursor (arrow = facing)"""
    bl_idname = "twelve_weeks.marker"
    bl_label = "Add marker"
    kind: EnumProperty(items=[(t, l, "") for t, l, _ in MARKERS])

    def execute(self, context):
        o = bpy.data.objects.new("T2R_" + self.kind, None)
        o.empty_display_type = "ARROWS"
        o.empty_display_size = 0.8
        o.color = MARKER_COLOR[self.kind]
        o.location = context.scene.cursor.location
        # unrotated = facing game +Z = Blender -Y (the glTF exporter maps the empty's local axes too); turn it about Z to aim it
        context.collection.objects.link(o)
        _facing_child(o)
        for s in context.selected_objects:
            s.select_set(False)
        o.select_set(True)
        context.view_layer.objects.active = o
        return {"FINISHED"}


class TWB_OT_kit(bpy.types.Operator):
    """Add a blockout kit piece at the 3D cursor (sizes from the game's own metrics, tools/dcc/blockout/METRICS.md)"""
    bl_idname = "twelve_weeks.kit"
    bl_label = "Add kit piece"
    piece: EnumProperty(items=_kit_items)

    def execute(self, context):
        kit = {k["id"]: k for k in _load_kit()}
        if self.piece not in kit:
            self.report({"ERROR"}, "kit.json not found next to the add-on or in tools/dcc/blockout")
            return {"CANCELLED"}
        _build_piece(context, kit[self.piece], context.scene.cursor.location.copy())
        return {"FINISHED"}


class TWB_OT_kit_all(bpy.types.Operator):
    """Lay out every kit piece in a row (a reference shelf)"""
    bl_idname = "twelve_weeks.kit_all"
    bl_label = "Add whole kit"

    def execute(self, context):
        x = 0.0
        c = context.scene.cursor.location.copy()
        for k in _load_kit():
            w = max(p["size"][0] + abs(p.get("offset", [0])[0]) * 2 for p in (k.get("parts") or [k]))
            x += w / 2
            _build_piece(context, k, (c.x + x, c.y, c.z))
            x += w / 2 + 1.0
        return {"FINISHED"}


# ---- live: send automatically after edits (debounced)

_live_state = {"dirty": False, "last_change": 0.0}


def _on_depsgraph(scene, depsgraph):
    if scene.get("t2r_live"):
        _live_state["dirty"] = True
        _live_state["last_change"] = time.time()


def _live_timer():
    sc = bpy.context.scene
    if not sc or not sc.get("t2r_live"):
        return 1.0
    if _live_state["dirty"] and time.time() - _live_state["last_change"] > float(sc.get("t2r_live_delay", 1.0)) and bpy.context.mode == "OBJECT":
        _live_state["dirty"] = False
        try:
            _send(bpy.context, False)
            sc["t2r_last_send"] = time.strftime("%H:%M:%S")
        except Exception as e:  # keep the timer alive
            print("Twelve Weeks live send failed:", e)
    return 0.5


class TWB_OT_live(bpy.types.Operator):
    """Send the scene automatically about a second after each edit (the editor's live link re-imports it)"""
    bl_idname = "twelve_weeks.live"
    bl_label = "Live send"

    def execute(self, context):
        sc = context.scene
        sc["t2r_live"] = not bool(sc.get("t2r_live"))
        _live_state["dirty"] = bool(sc["t2r_live"])
        _live_state["last_change"] = 0.0
        return {"FINISHED"}


class TWB_PT_panel(bpy.types.Panel):
    bl_label = "Twelve Weeks"
    bl_space_type = "VIEW_3D"
    bl_region_type = "UI"
    bl_category = "Twelve Weeks"

    def draw(self, context):
        l = self.layout
        sc = context.scene
        col = l.column(align=True)
        col.label(text="Editor link")
        r = col.row(align=True)
        r.operator("twelve_weeks.send", text="Send scene").selection_only = False
        r.operator("twelve_weeks.send", text="Send selected").selection_only = True
        col.operator("twelve_weeks.live", text="Live send: ON" if sc.get("t2r_live") else "Live send: off", depress=bool(sc.get("t2r_live")))
        col.label(text="-> " + _live_path(context), icon="FILE")
        if sc.get("t2r_last_send"):
            col.label(text="last sent " + sc["t2r_last_send"])
        col.operator("twelve_weeks.import_export", icon="IMPORT")
        w = _units_warning(context)
        if w:
            l.label(text=w, icon="ERROR")
        col = l.column(align=True)
        col.label(text="Mark selected as")
        g = col.grid_flow(columns=2, align=True)
        for role, txt in (("COLLISION", "Collision"), ("COVER", "Cover"), ("CLIMB", "Climb"), ("NOCOL", "No collision"), ("RENDER", "Plain")):
            g.operator("twelve_weeks.role", text=txt).role = role
        col.operator("twelve_weeks.art", text="Game prop (art_)...")
        col = l.column(align=True)
        col.label(text="Markers (at 3D cursor)")
        g = col.grid_flow(columns=2, align=True)
        for t, lab, _ in MARKERS:
            g.operator("twelve_weeks.marker", text=lab.replace("Interrogation safe", "Safe")).kind = t
        col = l.column(align=True)
        col.label(text="Blockout kit (game metrics)")
        col.operator_menu_enum("twelve_weeks.kit", "piece", text="Add kit piece")
        col.operator("twelve_weeks.kit_all")


CLASSES = (TWB_Preferences, TWB_OT_send, TWB_OT_import, TWB_OT_role, TWB_OT_art, TWB_OT_marker, TWB_OT_kit, TWB_OT_kit_all, TWB_OT_live, TWB_PT_panel)


def register():
    for c in CLASSES:
        bpy.utils.register_class(c)
    if _on_depsgraph not in bpy.app.handlers.depsgraph_update_post:
        bpy.app.handlers.depsgraph_update_post.append(_on_depsgraph)
    if not bpy.app.timers.is_registered(_live_timer):
        bpy.app.timers.register(_live_timer, first_interval=1.0, persistent=True)


def unregister():
    if bpy.app.timers.is_registered(_live_timer):
        bpy.app.timers.unregister(_live_timer)
    if _on_depsgraph in bpy.app.handlers.depsgraph_update_post:
        bpy.app.handlers.depsgraph_update_post.remove(_on_depsgraph)
    for c in reversed(CLASSES):
        bpy.utils.unregister_class(c)
