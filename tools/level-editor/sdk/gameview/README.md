# Game view

Draw mode "Game (real shaders)" of the level editor: the open map drawn with the game's own shaders,
textures, baked light, light points, reflection probes, sky and exposure, in real time.

- `gv_bake.py <map or geometry folder> <cache name>` reads the map's paks from your own game and writes a cache.
  The editor runs it by itself the first time a map is shown, and again when the paks change.
- `gameview.exe` (from `gameview.c`, `gameview.hlsl`) draws the cache, either inside the editor viewport
  (`-link`) or to one picture file (`-shot`).
- `dis.exe` (from `dis.c`) turns shaders into text so the bake can see which inputs they read.

Build (MinGW-w64):

    gcc -O2 -s -o gameview.exe gameview.c -ld3d12 -ldxgi -ldxguid -luser32
    gcc -O2 -s -municode -o dis.exe dis.c

Not in this repository, because they come from the game: `v.bin` and `g.bin` (a captured view block and
global block used as templates) and `settings-defaults.txt` (the engine's default render settings).

Paths: `T2R_REPO`, `T2R_GVCACHE`, `T2R_GAMEDIR`, `T2R_PREFABTOOLS` (see `gvpaths.py`).

Drawn from the map's own settings: auto exposure, colour table, bloom, vignette, sharpening, far blur, fog (with sun shadows), horizon blend.
Everything the editor places is drawn live as well (`live.h`, `overlay.hlsl`): objects and level prefabs with
the game's shaders (`export_map.py models` reads each model once into `gvcache/models`), markers, lines,
collision and edited level meshes as the editor draws them.
Imported models, objects with a Project material and pieces cut out of an object are lit like the rest (`lit.h`):
imports use the light points around them, Project materials keep the game's normals and baked light.
Not used from imports: normal maps, texture transforms and direct sun.

Not drawn yet: runtime lights, live sun shadows on surfaces, lens dirt, wind.
Left out on purpose: lens distortion and chromatic aberration, so that handles line up with the picture.
