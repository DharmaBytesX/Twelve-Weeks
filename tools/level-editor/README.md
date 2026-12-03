# Twelve Weeks Level Editor

Unity-style level editor for Twelve Weeks maps: move spawns, supply boxes and loot spots, place game props,
remove level geometry and collision, draw climb / cover edges, and exchange blockouts with Blender, 3ds Max
and Cinema 4D (`tools/dcc`). Based on TLOUSceneEditor by Spec (see NOTICE.md).

Designer guide (how to use it): ask the team for the link.

## Layout

| Path | What |
|---|---|
| `src/` | C# / WPF source (.NET 9, x64). `TLOUSceneEditor.csproj` compiles `TLOUSceneEditor*/**/*.cs` |
| `sdk/` | Offline Python helpers: `material_index.py` (material id -> pak index), `layer_blend.py` (layered material rules from the game's shaders), `sdk_info.py` / `sdk_compose.py` (Asset Viewer data), `sp_campaign.py` (campaign chapters and parts + MP map list for Open Map), `map_previews.py` (Open Map pictures) |
| `phys_dump.py`, `prop_col_dump.py` | Collision caches the editor reads (`levelcache/collision/*.t2col`) |

Related tools elsewhere in the repo: `tools/maps/editor_open.py`, `editor_positions.py`, `editor_apply.py`
(map files in and out of the editor), `tools/maps/prefab_level.py` (Save as Prefab), `tools/dcc` (DCC bridge).

## Build

1. Copy `unpacked/` (TinyFFR.dll, TinyFFR.Wpf.dll, TinyFFR.Integrations.Common.dll, Newtonsoft.Json.dll)
   from an editor release folder next to `src/`.
2. From `src/`: `dotnet build -c Release -o ../build-new`
3. Copy the native and data files from the previous release folder into the new one: `TinyFFR.Native.dll`,
   `SDL2.dll`, `assimp-vc143-mt.dll`, `ndarc.dll`, `resources/`, `sid1/`, `phys_dump.py`, `prop_col_dump.py`.
   Do not copy `logs/` or `editor-settings.json`.

Generated data in `resources/` (material indexes, catalogs) is made from the game files by the `sdk/`
scripts and is not stored in git.

## Self-tests

Set `T2R_EDITOR_QUIET=1` and one of `T2R_EDITOR_SELFTEST=ui|design|dcc|dccui|sdk|project` (see `App.cs`), plus
`T2R_EDITOR_OPENMAP=<map pak>` where the test needs a map. Results go to `logs/`.

## Open Map

Two tabs. **MP** lists the multiplayer maps. **SP** lists the campaign: pick a chapter, then a part, and the
editor loads the same levels the game loads for that part, read from your own game files. Every part has its
own edit folder, so campaign edits never touch an MP map. The tabs need `sp-campaign.json`, `mp-maps.json` and
`map-previews/` in `resources/` (made by `sdk/sp_campaign.py` and `sdk/map_previews.py`; set `T2R_TOOLS`,
`T2R_GAME_MAIN` and `T2R_PAKS_INDEX` first).
