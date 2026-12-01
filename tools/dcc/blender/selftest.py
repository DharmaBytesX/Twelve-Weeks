"""Headless check of the Blender add-on (CPU only):
    blender -b --factory-startup --python tools/dcc/blender/selftest.py -- <editor export .gltf/.glb> <out dir>
Imports the editor export, builds the whole blockout kit, tags, adds markers, sends live.glb, writes FBX variants
(Y-up, Z-up, inch units) for the editor's FBX import check, renders a small Cycles CPU preview of the import."""
import os
import sys

import bpy

argv = sys.argv[sys.argv.index("--") + 1:] if "--" in sys.argv else []
src, out = argv[0], argv[1]
os.makedirs(out, exist_ok=True)
os.environ["T2R_DCC_DROP"] = out
sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import twelve_weeks_bridge as twb  # noqa: E402

twb.register()
res = []


def check(ok, what):
    res.append(("  ok   " if ok else "  FAIL ") + what)


bpy.ops.wm.read_factory_settings(use_empty=True)
twb.register() if not hasattr(bpy.types, "TWB_PT_panel") else None
sc = bpy.context.scene
before = set(bpy.data.objects)
bpy.ops.import_scene.gltf(filepath=src)
new = [o for o in bpy.data.objects if o not in before]
twb._after_import(new)
org = twb._origin_object()
check(org is not None and org.hide_select and all(org.lock_location), "T2R_ORIGIN found and locked")
marks = [o for o in new if o.type == "EMPTY" and o.name.startswith("T2R_") and o is not org and not o.name.startswith("facing_")]
check(len(marks) >= 1 and all(m.empty_display_type == "ARROWS" for m in marks), "markers shown with axes + facing cone (%d)" % len(marks))
meshes = [o for o in new if o.type == "MESH"]
check(len(meshes) > 0, "meshes imported (%d)" % len(meshes))
imgs = [i for i in bpy.data.images if i.size[0] > 0]
check(len(imgs) > 0, "textures loaded (%d, largest %s)" % (len(imgs), max((tuple(i.size) for i in imgs), default=None)))

# preview render of the import (Cycles CPU, tiny)
cam_data = bpy.data.cameras.new("cam")
cam = bpy.data.objects.new("cam", cam_data)
sc.collection.objects.link(cam)
sc.camera = cam
import mathutils  # noqa: E402
pts = [o.matrix_world @ mathutils.Vector(c) for o in meshes for c in o.bound_box]
if pts:
    mn = mathutils.Vector((min(p.x for p in pts), min(p.y for p in pts), min(p.z for p in pts)))
    mx = mathutils.Vector((max(p.x for p in pts), max(p.y for p in pts), max(p.z for p in pts)))
    ctr = (mn + mx) / 2
    r = (mx - mn).length / 2
    cam.location = ctr + mathutils.Vector((r * 0.9, -r * 1.2, r * 0.8))
    cam.rotation_euler = (ctr - cam.location).to_track_quat("-Z", "Y").to_euler()
sun = bpy.data.objects.new("sun", bpy.data.lights.new("sun", "SUN"))
sun.rotation_euler = (0.8, 0.2, 0.6)
sc.collection.objects.link(sun)
world = bpy.data.worlds.new("w")
world.color = (0.5, 0.55, 0.6)
sc.world = world
sc.render.engine = "CYCLES"
sc.cycles.device = "CPU"
sc.cycles.samples = 16
sc.render.resolution_x, sc.render.resolution_y = 640, 360
sc.render.filepath = os.path.join(out, "blender-import.png")
for o in new:
    if o.type == "MESH" and o.name.lower().endswith("_col"):
        o.hide_render = True
bpy.ops.render.render(write_still=True)
check(os.path.exists(sc.render.filepath), "preview render written")

# blockout: whole kit, tags, markers, game art
bpy.ops.wm.read_factory_settings(use_empty=True)
sc = bpy.context.scene
bpy.ops.object.empty_add(location=(0, 0, 0))
o = bpy.context.active_object
o.name = "T2R_ORIGIN"
o.location = (492.0, -461.0, 7.0)   # game origin (-492, -7, 461) re-centred: world 0 at -origin (game x, -z, y in Blender)
sc.cursor.location = (0, 0, 0)
bpy.ops.twelve_weeks.kit_all()
kit = [o for o in bpy.data.objects if o.get("t2r_kit")]
check(len({o["t2r_kit"] for o in kit}) == len(twb._load_kit()), "every kit piece built (%d pieces, %d objects)" % (len(twb._load_kit()), len(kit)))
check(any(o.name.endswith("_cover") for o in kit) and any(o.name.endswith("_climb") for o in kit) and any(o.name.endswith("_nocol") for o in kit), "kit roles named")
lc = [o for o in kit if o["t2r_kit"] == "cover_low"][0]
check(abs(lc.dimensions.z - twb._load_kit()[[k["id"] for k in twb._load_kit()].index("cover_low")]["parts"][0]["size"][1]) < 1e-4, "low cover height = metric (%.3f)" % lc.dimensions.z)
bpy.ops.mesh.primitive_cube_add(size=1, location=(10, -5, 1.5), rotation=(0, 0, 0.5235988))
c = bpy.context.active_object
c.scale = (4, 0.3, 3)
bpy.ops.object.transform_apply(scale=True)
c.name = "wall_A"
bpy.ops.twelve_weeks.role(role="COLLISION")
check(c.name == "wall_A_col" and c.display_type == "WIRE", "mark collision")
sc.cursor.location = (2, -2, 0)
bpy.ops.twelve_weeks.marker(kind="respawn")
bpy.ops.twelve_weeks.marker(kind="box")
bpy.context.active_object.rotation_euler = (0, 0, 1.5707963)   # aim the box: game facing -> Blender +X = game +X
bpy.ops.object.empty_add(location=(6, 3, 0))
bpy.context.active_object.select_set(True)
bpy.ops.twelve_weeks.art(art="jersey-barrier-concrete-b")
for ob in bpy.context.selected_objects:
    ob.select_set(False)
path, dt = twb._send(bpy.context, False)
check(os.path.exists(path) and os.path.getsize(path) > 1000, "send scene -> %s (%.2f s)" % (path, dt))
full_size = os.path.getsize(path)
c.select_set(True)
bpy.context.view_layer.objects.active = c
sel_path = os.path.join(out, "sel.glb")
os.environ["T2R_DCC_DROP"] = out
p2, _ = twb._send(bpy.context, True)
os.replace(p2, sel_path)
import json, struct  # noqa: E401,E402
_d = open(sel_path, "rb").read()
_names = [n.get("name") for n in json.loads(_d[20:20 + struct.unpack_from("<I", _d, 12)[0]])["nodes"]]
check(os.path.getsize(sel_path) < full_size and "T2R_ORIGIN" in _names and "wall_A_col" in _names, "send selected: smaller, has the selection + T2R_ORIGIN (%s)" % _names)
twb._send(bpy.context, False)
# FBX variants for the editor's FBX import (assimp) check
bpy.ops.export_scene.fbx(filepath=os.path.join(out, "blender-yup.fbx"), axis_up="Y", axis_forward="-Z", apply_unit_scale=True)
bpy.ops.export_scene.fbx(filepath=os.path.join(out, "blender-zup.fbx"), axis_up="Z", axis_forward="Y", apply_unit_scale=True)
sc.unit_settings.system = "IMPERIAL"
sc.unit_settings.scale_length = 0.0254
for ob in bpy.data.objects:     # same metres, expressed in inches: 1 Blender unit = 1 inch
    ob.location = ob.location / 0.0254
    ob.scale = ob.scale / 0.0254
bpy.ops.export_scene.fbx(filepath=os.path.join(out, "blender-inch.fbx"), axis_up="Y", axis_forward="-Z", apply_unit_scale=True)
res.insert(0, "PASS" if all(r.startswith("  ok") for r in res) else "FAIL")
open(os.path.join(out, "blender-selftest.txt"), "w").write("\n".join(res) + "\n")
print("\n".join(res))
