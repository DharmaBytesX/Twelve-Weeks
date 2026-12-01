# DCC bridge: Blender / 3ds Max / Cinema 4D <-> Twelve Weeks level editor

Block out and dress maps in your own 3D app and see the result in the Twelve Weeks level editor, live.
Full design: `tools/local/SceneEditor/DCC-BRIDGE-PLAN.md`. Game metrics for blockouts: `blockout/METRICS.md`.

| App | Helper | Exchange | Tested |
|---|---|---|---|
| Blender 3.6+ | `blender/twelve_weeks_bridge/` add-on | glb | yes (Blender 4.4, `blender/selftest.py`) |
| 3ds Max 2022+ | `3dsmax/twelve_weeks_bridge.py` (pymxs + Qt dock) | FBX | **no** (Max not installed here) |
| Cinema 4D R23+ | `cinema4d/twelve_weeks_bridge.pyp` (command plugin) | FBX | **no** (C4D not installed here) |

## Install

- **Blender**: zip the folder `blender/twelve_weeks_bridge` (the folder itself, not its contents), then Edit > Preferences >
  Add-ons > Install... > the zip, tick "Twelve Weeks Bridge". The panel is in the 3D view sidebar (N), tab "Twelve Weeks".
- **3ds Max**: Scripting > Run Script... > `3dsmax/twelve_weeks_bridge.py`. A "Twelve Weeks" panel docks on the right. Keep
  `blockout/kit.json` next to the script folder layout of the repo (or copy `kit.json` beside the script).
- **Cinema 4D**: copy the `cinema4d` folder into the C4D plugins folder (Preferences > Open Preferences Folder... > plugins) and
  copy `blockout/kit.json` into it. Restart. Extensions > Twelve Weeks Bridge.

## Use

1. In the editor: open the level, **DCC > Export to Blender / Max / C4D...**. Pick selection, an area or the whole level; glb for
   Blender, FBX for Max / C4D; textures (full size or capped). It writes into the drop folder
   `Documents\TwelveWeeks\dcc` (env `T2R_DCC_DROP` changes it, in the editor and in the helpers).
2. In your app: **Import editor export**. You get the level meshes, red collision (`COLLISION/*_col`), the markers
   (`MARKERS/T2R_*`) and `T2R_ORIGIN` (locked: never move or delete it, it carries the level's position).
3. In the editor: **DCC > Live link**. In your app: **Send scene** or **Send selected** (or the Blender "Live" toggle). Every send
   writes `live.glb` / `live.fbx`; the editor re-imports it within a second: preview layer + markers moved to their spawners.
4. The editor writes `<file>-dcc-spec.json` next to the file: game props, collision boxes (level_edit "add"), cover / climb edges,
   marker bindings. Merging it into `tools/maps/sp_maps.json` is by hand for now (`dcc_merge_spec.py` not written yet).

## Naming rules (same in every app; case does not matter; `.001` and ` (2)` copies are fine)

| Name | Meaning |
|---|---|
| `*_col`, `UCX_*`, `*_collision`, or under a parent named `*_col` / `COLLISION` | collision only; box-like parts become collision boxes |
| `*_cover` | cover: its top outline gives cover edges |
| `*_climb` | climbable: its top outline gives climb edges |
| `*_nocol` | drawn, no collision (reference volumes) |
| `art_<game art name>` | an existing game prop, e.g. `art_jersey-barrier-concrete-b` (the only kind that reaches the game today) |
| `T2R_<kind>` empty / null / Point | marker: `intro0`, `intro1`, `respawn`, `box`, `satchel`, `medkit`, `itemspot`, `lootspot`, `lockbox0`, `lockbox1` |
| anything else | blockout mesh: editor preview only |

The helpers' "Mark selected as" buttons apply these names for you.

## Facing check (Max / C4D, once)

An unrotated marker faces game +Z. Blender shows it with a cone (`facing_<marker>`, local -Y). For Max and C4D the FBX axis
handling is not verified yet: add a `T2R_respawn`, rotate it 90 degrees about the up axis, send, and check the spawner arrow in the
editor. If it points the wrong way, report it with the app version: the fix is one rotation in the helper.

## Known limits

- Max / C4D helpers untested; FBX unit handling in the editor was tested with Blender cm / m / inch files only.
- Custom meshes are editor preview only. In game today: `art_` props, collision boxes and markers. Custom props need the actor-pak
  route (v2); baked level geometry waits on the prefab-as-extra-level route.
- Non-box collision meshes are not written to the game yet (they need a triangle "add" mode in level_edit).
- FBX drops custom properties; markers from FBX are matched by name and by the bindings in the spec.

## Tests

- Editor headless: `T2R_EDITOR_SELFTEST=dcc T2R_EDITOR_TEXPAK=<level pak>` (export, round trip, naming rules, FBX, bindings).
- Editor windowed: `T2R_EDITOR_SELFTEST=dccui T2R_DCC_FILE=<glb>` (live link, preview, spawner moves).
- Blender: `blender -b --factory-startup --python tools/dcc/blender/selftest.py -- <editor export.glb> <out dir>`.
- Kit: `python tools/dcc/blockout/make_kit.py` rebuilds `kit.json` (and the Blender add-on copy) from `metrics.json`.
