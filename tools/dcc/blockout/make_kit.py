"""Builds the blockout kit (kit.json) from the measured game metrics (metrics.json, METRICS.md).

    python tools/dcc/blockout/make_kit.py

One table, every app: the Blender add-on, the 3ds Max and the Cinema 4D helpers all build their kit pieces from kit.json, so a
changed metric changes every app's kit. A piece is one or more boxes in GAME axes (metres, x = width, y = up, z = depth), pivot at
the bottom centre; "offset" moves a box from that pivot; "role" is the naming rule the box gets (render / collision / cover / climb /
nocol); "marker" boxes are reference volumes (drawn as wireframe, exported as *_nocol so they never become collision).
Writes kit.json here and a copy into the Blender add-on folder (so an installed add-on has it).
"""
import json
import os

HERE = os.path.dirname(os.path.abspath(__file__))
M = {k: v["value"] for k, v in json.load(open(os.path.join(HERE, "metrics.json"), encoding="utf-8")).items()}

WALL_T = 0.2          # wall thickness: blockout choice, not a game metric
WALL_H = 3.0          # storey wall: door height 2.4 + 0.6 lintel (house walls in the stock levels are about 2.8-3.2)


def box(size, offset=(0.0, 0.0, 0.0), role="render", suffix="", marker=False):
    return {"size": [round(x, 4) for x in size], "offset": [round(x, 4) for x in offset], "role": role, "suffix": suffix, "marker": marker}


def piece(pid, label, parts, note, keys):
    return {"id": pid, "label": label, "parts": parts, "note": note, "metrics": keys}


def wall(width):
    return [box((width, WALL_H, WALL_T))]


def wall_opening(width, ow, oy0, oy1, sx=""):
    """wall with an opening ow wide from height oy0 to oy1, centred"""
    side = (width - ow) / 2
    parts = [box((side, WALL_H, WALL_T), (-(ow + side) / 2, 0, 0), suffix="_l" + sx),
             box((side, WALL_H, WALL_T), ((ow + side) / 2, 0, 0), suffix="_r" + sx),
             box((ow, WALL_H - oy1, WALL_T), (0, oy1, 0), suffix="_top" + sx)]
    if oy0 > 0:
        parts.append(box((ow, oy0, WALL_T), (0, 0, 0), suffix="_sill" + sx))
    return parts


def stairs(width, rise, run, height):
    n = max(1, round(height / rise))
    r = height / n
    return [box((width, r * (i + 1), run), (0, 0, -run * n / 2 + run * (i + 0.5)), suffix="_s%02d" % i) for i in range(n)]


def gap_pair(gap, size=2.0, h=1.0):
    return [box((size, h, size), (0, 0, -(gap + size) / 2), role="climb", suffix="_a"),
            box((size, h, size), (0, 0, (gap + size) / 2), role="climb", suffix="_b")]


P = []
P.append(piece("wall_3m", "Wall 3 m", wall(3.0), "3.0 x 3.0 x 0.2 m storey wall", []))
P.append(piece("wall_4m", "Wall 4 m", wall(4.0), "4.0 x 3.0 x 0.2 m storey wall", []))
P.append(piece("wall_door", "Wall with door", wall_opening(3.0, M["door_width"], 0.0, M["door_height"]),
               "door %.2f x %.2f m (stock house doors)" % (M["door_width"], M["door_height"]), ["door_width", "door_height"]))
P.append(piece("wall_double_door", "Wall with double door", wall_opening(4.0, M["door_double_width"], 0.0, M["door_height"]),
               "double door %.2f x %.2f m" % (M["door_double_width"], M["door_height"]), ["door_double_width", "door_height"]))
P.append(piece("wall_window", "Wall with window (vault-through)", wall_opening(3.0, M["window_width"], M["window_sill"], M["window_sill"] + M["window_opening_height"]),
               "sill %.2f m, opening %.2f m high, %.2f m wide" % (M["window_sill"], M["window_opening_height"], M["window_width"]),
               ["window_sill", "window_opening_height", "window_width"]))
P.append(piece("cover_low", "Low cover (waist)", [box((2.0, M["cover_low_recommended"], 0.6), role="cover")],
               "%.2f m: median of 47,751 stock low-cover posts (range %.2f-%.2f)" % (M["cover_low_recommended"], M["cover_low_min"], M["cover_low_max"]),
               ["cover_low_recommended", "cover_low_min", "cover_low_max"]))
P.append(piece("cover_low_min", "Low cover, lowest", [box((2.0, M["cover_low_min"], 0.6), role="cover")],
               "%.2f m: lowest low cover in the stock data" % M["cover_low_min"], ["cover_low_min"]))
P.append(piece("cover_high", "High cover (standing)", [box((2.0, M["cover_high_recommended"], 0.6), role="cover")],
               "%.2f m (high cover starts at %.2f; avoid %.2f-%.2f: no cover class there)" % (M["cover_high_recommended"], M["cover_high_min"], M["cover_dead_zone_min"], M["cover_dead_zone_max"]),
               ["cover_high_recommended", "cover_high_min", "cover_dead_zone_min", "cover_dead_zone_max"]))
P.append(piece("vault_block", "Vault block (thin)", [box((2.0, M["vault_recommended"], 0.4), role="climb")],
               "%.2f m high, under %.2f m deep: vault over (vault max %.2f)" % (M["vault_recommended"], M["vault_thin_max"], M["vault_max"]),
               ["vault_recommended", "vault_thin_max", "vault_max"]))
P.append(piece("clamber_block", "Clamber block", [box((2.0, M["clamber_max"], 1.5), role="climb")],
               "%.2f m: top of the clamber band (%.2f-%.2f)" % (M["clamber_max"], M["clamber_min"], M["clamber_max"]), ["clamber_min", "clamber_max"]))
for k, lab in (("climb_band_1", "Climb block %.2f m"), ("climb_band_2", "Climb block %.2f m"), ("climb_max", "Climb block %.2f m (max)")):
    P.append(piece(k.replace("climb_band_", "climb_").replace("climb_max", "climb_max"), lab % M[k], [box((2.0, M[k], 1.5), role="climb")],
                   "climb animation set boundary %.2f m (player-traversal-settings)" % M[k], [k]))
P.append(piece("jump_gap_safe", "Jump gap (safe)", gap_pair(M["jump_gap_safe"]), "two 1 m platforms %.2f m apart (estimate)" % M["jump_gap_safe"], ["jump_gap_safe"]))
P.append(piece("jump_gap_max", "Jump gap (max)", gap_pair(M["jump_gap_max"]), "two 1 m platforms %.2f m apart (estimate)" % M["jump_gap_max"], ["jump_gap_max"]))
P.append(piece("stairs_storey", "Stairs (one storey)", stairs(1.5, M["stair_rise"], M["stair_run"], 2.4 + 0.2 + 0.2),
               "rise %.2f, run %.2f m (stock stairs)" % (M["stair_rise"], M["stair_run"]), ["stair_rise", "stair_run"]))
P.append(piece("drop_soft", "Drop (soft landing)", [box((2.0, M["drop_soft_max"], 2.0), role="climb")],
               "%.2f m: highest soft landing; keep play-space drops at or under this" % M["drop_soft_max"], ["drop_soft_max"]))
P.append(piece("corridor", "Corridor walls", [box((WALL_T, WALL_H, 4.0), (-(M["corridor_width"] + WALL_T) / 2, 0, 0), suffix="_l"),
                                              box((WALL_T, WALL_H, 4.0), ((M["corridor_width"] + WALL_T) / 2, 0, 0), suffix="_r")],
               "%.2f m clear (min walkable gap %.2f, estimate)" % (M["corridor_width"], M["gap_min_walkable"]), ["corridor_width", "gap_min_walkable"]))
r = M["player_radius"]
P.append(piece("player_stand", "Player (standing)", [box((2 * r, M["player_height_stand"], 2 * r), role="nocol", marker=True),
                                                    box((0.1, 0.1, 0.1), (0, M["player_eye_stand"] - 0.05, -r), role="nocol", suffix="_eye", marker=True)],
               "%.2f m tall (measured), radius %.2f (estimate), eye %.2f" % (M["player_height_stand"], r, M["player_eye_stand"]),
               ["player_height_stand", "player_radius", "player_eye_stand"]))
P.append(piece("player_crouch", "Player (crouched)", [box((2 * r, M["player_height_crouch"], 2 * r), role="nocol", marker=True)],
               "%.2f m (estimate)" % M["player_height_crouch"], ["player_height_crouch"]))
P.append(piece("player_prone", "Player (prone)", [box((2 * r, M["player_height_prone"], 1.8), role="nocol", marker=True)],
               "%.2f m (estimate)" % M["player_height_prone"], ["player_height_prone"]))
P.append(piece("supply_box", "Supply box (reference)", [box((M["supplybox_width"], M["supplybox_height"], M["supplybox_depth"]), role="nocol", marker=True)],
               "the game puts the real crate at a T2R_box marker: use the marker, this is only its size", ["supplybox_width", "supplybox_height", "supplybox_depth"]))
for pid, lab, w, h, d, art in (("car_wagon", "Station wagon (reference)", "car_wagon_width", "car_wagon_height", "car_wagon_length", "station-wagon-a"),
                               ("car_sedan", "Sedan (reference)", "car_sedan_width", "car_sedan_height", "car_sedan_length", ""),
                               ("pickup", "Pickup (reference)", "pickup_width", "pickup_height", "pickup_length", ""),
                               ("jersey_barrier", "Jersey barrier (reference)", "jersey_barrier_length", "jersey_barrier_height", "jersey_barrier_depth", "jersey-barrier-concrete-b"),
                               ("crate", "Crate 1x1 (reference)", "crate_1x1_width", "crate_1x1_height", "crate_1x1_depth", "san-wood-crate-1x1-blocker-stacked-a"),
                               ("dumpster", "Dumpster (reference)", "dumpster_width", "dumpster_height", "dumpster_depth", "")):
    note = "real prop size" + (" (for the game prop name it art_%s)" % art if art else "")
    P.append(piece(pid, lab, [box((M[w], M[h], M[d]), role="nocol", marker=True)], note, [w, h, d]))

kit = {"_doc": __doc__.strip().splitlines()[0], "metrics": "tools/dcc/blockout/metrics.json", "axes": "game: metres, x width, y up, z depth, pivot bottom centre", "pieces": P}
out = os.path.join(HERE, "kit.json")
json.dump(kit, open(out, "w", encoding="utf-8"), indent=1)
addon = os.path.join(HERE, "..", "blender", "twelve_weeks_bridge", "kit.json")
if os.path.isdir(os.path.dirname(addon)):
    json.dump(kit, open(addon, "w", encoding="utf-8"), indent=1)
print("%d pieces -> %s" % (len(P), out))
