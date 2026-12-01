# Level editor -> modding SDK: feasibility plan and roadmap

Status: Phase 1 built (editor Window > Asset Viewer: Weapons, Characters with the Customization composer, Sounds; windowless
self-test passes). The composer bakes any CUSTOMIZE combination on demand (a few seconds, cached) and plays every baked clip on it;
colours follow the CUSTOMIZE card renderer, the kit hands take the face's skin colour (look palette) and hair cards are drawn soft.
Still open in Phase 1: event names per wave; the skin tint is a plain multiply not yet checked against the game. Everything after
Phase 1 is plan only.

Question: can the level editor become a full SDK for weapons, sounds, animation previews, customization
previews and creating new items (weapons, purchasables, outfits) that export into our data build?

Short answer: **yes for preview, partly for creation.** Almost every reader we need already exists, either in the editor
(C#) or in our Python tools. Preview features are mostly UI and glue work. Creating new items is limited by four formats we
cannot write yet (new submesh records, new skeleton bones, ATRAC9 audio, compressed animation clips) and by our C ext,
which hard-codes every weapon in many tables. The cheapest high-value first phase is a read-only **Asset Viewer** for
weapons and Customization looks inside the editor, built on code the editor already runs today.

---

## 1. What the editor is today

Source: kept outside this repository for now (see R8). Map data edits are written into a checkout of this repository (tools/maps).

- C# .NET 9 WPF app, AvalonDock panels, renderer = TinyFFR 0.9 (Filament on Vulkan). TinyFFR limits: RGBA32 texture upload
  only (BCn decoded on the CPU), one UV set, no vertex colours, no custom shaders, no GPU skinning.
- Readers already in the editor:
  - `Core/PackageReader.cs`: GEOMETRY_1 submeshes (0x39 TLOU2 and 0x37 Part I), positions, indices, UV0 (quantised and
    float), material records (texture slots, base colour), VRAM_DESC texture stubs (64x64 in level paks).
  - `Core/GameArchive.cs`: ranged reads from the game's DSAR/PSARC archives (port of `texdict.py`), so full-size textures
    come straight from `texturedict3` dicts without extracting 1-2 GB files. `Core/Bc6hDecoder.cs` + BC1/3/7 decode.
  - `Core/LookDictionaries.cs`: look name -> mesh parts (look2 map), plus editor-only looks.
  - `Core/StagePoses.cs` + `MainWindow.Stage.cs`: **the CUSTOMIZE stage already shows posed, animated characters**. CPU
    linear-blend skinning of baked looks (`.skin`, top-4 weights) with baked clips (`.anim`, 3x4 skinning matrix per joint per
    frame). Data from an offline bake script (`editor_pose_bake.py`, model tools): 4 looks (WLF / Seraphite x male / female, ~31.7k verts, 931 joints incl. virtual
    twist joints), 142 clips (71 per sex, retargeted), 1.6 GB, ~1 min per 300-frame clip to bake.
  - `Unity/AssetPreview.cs`, `Unity/SpinPreview.cs`, `Unity/AssetInspector.cs`: CPU rasterised previews of any art group
    (z-buffer, lambert, albedo from the texture dicts, ~30 fps spin). No GPU memory used.
  - `Core/Gltf.cs` (glTF 2.0 read/write: nodes, POSITION + TEXCOORD_0, one base-colour PNG per material) and `Core/DccFbx.cs`
    (FBX through the bundled assimp). No skins, no animation in either yet.
  - `Core/PackageWriter.cs`, `Pak68Generator.cs`, `GeoEdit.cs`: level pak writing for map edits.
- Other editor plans (not in this repository yet): `DCC-BRIDGE-PLAN.md` (glTF exchange for level design),
  `DESIGN-TOOLS-PLAN.md`, `PREFAB-LEVEL-PLAN.md`, shading research, Unity manual gaps.

## 2. What our offline tooling already does (building blocks)

Paths are relative to the tool trees; `tools/models` and parts of `re/` are not in this public repository yet.

| Capability | Read / decode | Write / encode | Maturity | Gap |
|---|---|---|---|---|
| Mesh, materials | `tools/models/ndpak.py`, `portrait_cast/matdecode.py`, `uc4mesh.py`, editor PackageReader | `tools/models/mesh_replace.py` (any vertex/index count, appended pages), `pak_graft.py` (import a whole material from another pak), `rename_pak.py`, `geodrop.py`, `fix_hairslot_matidx.py` | shipped | no new submesh records; mesh_replace skins 1 influence per vertex unless source weights are kept |
| Skeleton | `tools/features/skw.py`, `re/uc4ps4/tools/t2skel.py` | rename / remap by name (`crew_retarget.py`, `scar_garment_port.py`) | shipped | no new bones |
| Textures | `texdict.py`, `bcdec.py`, `ps4tex.py`, `portrait_cast/texavail.py` (index of every texture), editor GameArchive | the pak editor CLI `inject-texture` (BC1/4/5 encode, BC7 from pre-encoded DDS), `mp_snow_pak.py` BC7 mode 6, `texfix.py` | shipped | no BC6H / BC3 encode, no good BC7, cannot add slots or new texturedict entries |
| Animation | `re/uc4ps4/tools/emu.py` (runs the game's own OrbisAnim decoders), `t2clip.py`, `ctxcam_poses.py`, `re/revive-1118/clip_decode_world.py`, `t1raw.py`, `editor_pose_bake.py` | `re/uc4ps4/tools/uc4enc.py` raw flavour only; delivery by `carrier_patch.py` (overwrite, size-limited) or `revive_nr_pak.py` (new data page); `vz58_strap.py` joint edits | shipped (revive, executions, Part I guns) | no compressed encoder; new clips must replace "carrier" clip names |
| Sound | vgmstream (ATRAC9 -> WAV, works first try), event -> wave map from the sound-def table | `tools/features/sndbank.py` replace_waves (ATRAC9 from other banks), replace_pcm / mix_pcm (same length), retarget_cue; ext mixer `.pcm` route | shipped (Tac, suppressed guns, vz58) | **no ATRAC9 encoder**; no new banks, only existing ones (`NEW_SOUND_BANKS`) |
| Item / def tables | `tools/features/dcfile.py`, `dc_check.py` | `weapon_clone.py clone_weapon` (gameplay / art / damages / upgrades), `add_ammo_users`, `set_art_model`, `set_art_sfx`, `dc_data_patches.py` (inventory, ammo-to-weapon, MP_LEVEL_ADDS), `customize_items.py`, `customize_looks.py` | shipped | ext C tables hard-code each weapon (`VZ58_ID` appears 19 times in t2r-ext.c, plus death_ui.c, supplybox.c, GUN_STATS, FACTIONS_DMG) |
| Build export | — | `release/build_release.py` -> `build_dll.py` stage_* steps -> modules.bin -> level caps + `geo_count.py` gates -> `t2r_pack.py` -> winmm / part1.dat | shipped | every new item = hand-written stage block + env switch |
| Look composition / fit checks | `portrait_cast/auto_cast.py`, `customize_card_render.py`, depth-picture clip checks (`clipview.py`, `clipall.py`, scratch tools) | — | shipped (cards), scratch (clip checks) | composition rules live in C (`customize_compose.c`), not in a shared data form |

## 3. Features: what works, what is missing, effort, risks

Effort: **S** = up to ~2 working days, **M** = ~1-2 weeks, **L** = more than 2 weeks or blocked on reverse engineering.

### F1. Weapon viewer (model, textures, LODs, joints)

- Works today: AssetInspector / SpinPreview render any art group textured on the CPU; PackageReader reads weapon paks
  (submeshes, UV0, materials); GameArchive pulls full-size textures; Python reads the weapon skeleton (`rifle-base`, 107 joints).
- Missing: a weapon list (art group per weapon id from weapon-art defs, `weapon_clone.py` already walks them); LOD switch;
  per-submesh toggle (scope / mag / shells); joint overlay (C# skeleton reader = port of
  `skw.py`, ~200 lines); normal / roughness channels view; a "compare two weapons" view.
- Effort: **S** (list + viewer reuse) / **M** with joints and attachments.
- Risks: weapon paks for NPC variants carry only stub textures and full res sits in per-world dicts (`sp-common-dict*`);
  pick the dict by archive, as `texdict.py` does. Showing the CPU preview in a large panel costs CPU, not VRAM: keep it CPU
  (the editor has crashed GPU drivers before; Filament aborted on VRAM exhaustion).

### F2. Sound browser / player

- Works today: vgmstream decodes every ATRAC9 bank to WAV; the sound-def table gives event -> wave groups; bank list per
  weapon is in the aud-sfx DC modules and `set_art_sfx`.
- Missing: editor panel listing banks and events, play button (NAudio or `winmm PlaySound` on a decoded temp WAV; bundle
  `vgmstream-cli` beside the editor or call `libvgmstream`), "sounds of this weapon" link from F1, waveform + peak/RMS readout.
- Effort: **S** for list + play; **M** for the event tree (grain table layouts differ between banks: `p1_sound.event_waves()`
  returned nothing for `wpn-rifle-bolt`, so the def-order fallback has to be ported).
- Risks: playback is a preview of waves, not the engine mix (no 3D, reverb, randomisation). Licence of vgmstream (ISC-like,
  fine to bundle) to confirm.

### F3. Animation preview (characters, weapon in hand, root motion)

- Works today: the stage skins characters with 142 baked clips; `editor_pose_bake.py` decodes any clip through the emulated
  game decoder and retargets to the other sex; root motion conventions are known (walk
  clips use R(conj q), rolls use R(q); pick by foot slide).
- Missing:
  1. On-demand bake: the editor asks for a clip by name, a background Python worker bakes it into the cache (today the
     142-clip set is fixed and baking is ~0.2 s per frame, so a 300-frame clip takes ~1 min). Clip index of every anim pack
     (names + frame counts) so the user can search all of them, not 142.
  2. Weapon in hand: player gun clips come in pairs (`ellie-*` body clip + `*-gun` clip for the `rifle-base` skeleton, in
     `anim-player-gun-ellie.pak`). Needs the gun's skin bake (same `.skin` format), its clip bake, and the attach transform
     (the gun root follows the hand prop joint of the body clip). This is the new RE item: confirm which joint and offset the
     engine uses (weapon-art def hold data); first guess = the body's right-hand prop joint.
  3. Root motion toggle (in place / travel), frame scrubber, speed, loop (UI partly exists in the stage panel).
  4. Player look instead of stage looks: our MP player kits (base-male / base-female skeletons) are already the bake input.
- Effort: **M** (on-demand bake + clip index + root motion), **M** more for weapon-in-hand.
- Risks: the bake is offline and slow, and the cache is large (13 MB per clip as float 3x4; switch to quantised or local
  TRS + editor-side FK to cut ~10x). Twist / roll helper joints are approximated by virtual joints (23-54 % of skin weight),
  so elbows and knees can look a little off compared with the game. Procedural parts (IK, look-at, cloth, hair physics) are
  not in clips and will not show.

### F4. Customization preview (outfits, hats, hair, faces "as in game")

- Works today: stage looks are lists of mesh parts; `customize_items.py` / `customize_looks.py` hold every row and its
  parts; card renders and `auto_cast.py` compose kit + face + hair + hat offline; depth-picture clip check scripts exist.
- Missing:
  1. A composer that reads the same rows as the build (item lists, KELLIE rows, per-hat hair parts, hide lists) and gives the
     part list for any (faction, sex, face, hat, mask, top, legs) pick. Today the real rule set lives in C
     (`customize_compose.c` cz_select / hide lists). Best route: generate a JSON rule table during the data build from the
     same Python data that writes the C tables, so the editor and the game cannot drift.
  2. Bake any part list to `.skin` on demand (extend `editor_pose_bake.py looks` to take a part list).
  3. Skin tint: palettes per (body, face) keyed by the look2 mesh record key.
     Without it hands and faces show untinted.
  4. Clip check button: run `clipall.py`-style depth check on the shown combination and list failures (a fit is never shown without the check).
  5. Material sanity: flag submeshes whose +0x50 material index / +0xA8 flags do not match their slot; offline renders cannot see that bug otherwise.
- Effort: **M** (composer table + on-demand look bake + tint); **S** extra for the clip check button.
- Risks: "as in game" is only approximate offline: lighting is guessed (Textured + Lighting is hidden until a frame
  capture), cloth / hair sim does not run, tint and material index bugs only show in game. Every outfit change still needs
  an in-game zoomed shot before it goes to players. Option for exact preview: the game's own CUSTOMIZE stage
  (`customize_stage.c` already reads editor layout lines) or the SP model-viewer level; both need a game launch (L, later).

### F5. Create new weapons and purchasables

- Works today, by hand: the vz58 path  and the M4 own-ammo path  are complete
  recipes: donor pak + `mesh_replace` / Blender edits + `rename_pak` + `inject-texture` / `pak_graft`; `clone_weapon`;
  stats; own ammo item (copy an unused one, El Diablo method); sound bank swap; icon PNG; `MP_LEVEL_ADDS`; build stage;
  ext rows.
- Missing:
  1. **Weapon manifest** (one JSON per new weapon): id, donor id, display name, model source (donor art + mesh overrides +
     texture overrides), stats (damage, ROF, reload, ammo, price, loadout points), ammo pool (shared / own + donor item),
     sounds (event -> bank, wave replacements), icon, purchasable row. The build reads every manifest in one generic stage
     instead of a hand-written block per gun.
  2. **Data-driven ext weapon table**: the ext must read rows from a generated header or a data file instead of 19
     hand-placed `VZ58_ID` uses. This is the precondition for "add a weapon without touching C". Owner: the ext / weapon
     maintainers; affects live code, so it needs A/B like any client change.
  3. Editor UI: "New weapon from ..." wizard writing the manifest, with F1 / F2 previews of the result before any build.
- Effort: manifest + generic stage **M**; data-driven ext table **M-L** (wide C refactor, regression risk); wizard UI **S-M**.
- Risks: new geometry must fit donor submesh slots (no new submesh records); a gun with a different joint layout cannot be
  made (no new bones; `vz58_strap.py` shows joint moves work, new joints do not); new shot sounds must reuse ATRAC9 waves
  from other banks or same-length PCM (no encoder); actor cap (level at ~480 of 512 actors, gate limit 500) and 5000
  geometry slots (gate 4600, 3826 used at last count) limit how many new weapon paks fit; winmm SizeOfImage gate
  (0x75C00000) limits added texture data. Prefer in-place pak changes under the donor's own name where the donor is not
  needed (0 actors, 0 slots).

### F6. Create new outfits (tops, legs, hats, hair, masks)

- Works today, by hand: `scar_garment_port.py` (fit a garment onto the MP body, keeps weights), `hood_fit.py`,
  `hat_skin_fit.py`, `armour_push.py`, per-hat hair grooming , `customize_items` rows, cards.
- Missing: an **outfit manifest** (part paks + row data + card + hide rules), a generic stage, and editor UI around F4's
  composer to place, fit and check before export. Glue from Blender: the DCC bridge's glTF route plus skin weights (glTF
  skins are not in `Gltf.cs` yet).
- Effort: recolour / texture variant of an existing part **S-M** (texture inject + row); new mesh part fitted from another
  character **M** per family; brand-new mesh authored in Blender **L** (skinning + submesh slots + multi-influence).
- Risks: superset caps (`CZ_SUP_MAX` 512, `CZ_HIDE_MAX` 256; WLF records hit 315 parts once), palette cap 128 entries
  (156 ended the game), every kit copy costs 24 geometry slots, module / symbol cap 512 (gate 490), image path 224 chars,
  hair in body slots draws as shards unless +0x50 / +0xA8 are copied, `mesh_replace` influence buffer length trap (exploded
  mesh in game only; `skin_pak_check.py`). All of these crash or break silently in game, so the export step must run every
  gate before it writes anything.

### F7. Export into the data build

- Works today: `build_release.py` / `build_dll.py` stage steps with content-hash cache; gates `check_level_caps` and
  `geo_count.py`; customization combos test reads superset caps.
- Missing:
  1. A `stage_manifests` step that reads `data/sdk/weapons/*.json` and `data/sdk/outfits/*.json` (location to decide) and
     calls the existing tools (clone_weapon, mesh_replace, inject-texture, sndbank, customize_items).
  2. A **budget panel** in the editor: actors, symbols, geometry slots, superset parts, palette entries, winmm image size,
     computed by the same Python gate code (`geo_count.py`, `check_level_caps`) run headless, so the user sees "this outfit
     costs 24 slots, 3 left under the gate" before a build.
  3. Editor never runs a data build itself; it writes manifests into ToolsRepo and the usual build owner builds (builds and A/B tests stay with the release owner). A "dry stage" command (stage only, no pack) gives fast feedback.
- Effort: **M** (stage step + headless gate CLI + panel).
- Risks: worktree build inputs (missing untracked inputs have killed builds before); the manifest
  stage must fail early with the list of missing inputs.

### F8. General asset work

- Asset browser over all psarcs (actors, textures, banks, anim packs) with search and "used by" links: **M** (GameArchive
  + `texavail.py` index already exist).
- Export to glTF for Blender (meshes + textures now; skins + clips after F3): **S** for static, **M** with skins.
- Texture export / import (PNG <-> pak slot through `inject-texture`): **S** for BC1/4/5, blocked for BC6H and good BC7
  (needs an encoder: port bc7enc / use DirectXTex texconv, licence check).
- DC def browser (read-only view of weapon / inventory / look2 records through `dcfile.py`): **M**.

## 4. Cross-cutting risks

- R1 Engine caps (crash at boot / load, no crash report): 512 modules / actors per level, 5000 geometry slots, 128 palette
  entries, 256 / 512 superset caps, 224-char image paths, winmm SizeOfImage. The SDK must show and enforce them; it must
  never be possible to export past a gate.
- R2 Formats we cannot write yet: new submesh records, new bones, ATRAC9, compressed anim clips, BC6H / HQ BC7, new texture
  dict entries. Each is its own RE project (L). Until then creation means "variant of an existing asset".
- R3 Offline preview is not the game: tint, material index, skin buffer, cloth, lighting. Every created item still needs an
  in-game A/B with a zoomed shot before release.
- R4 Editor stability: TinyFFR / Filament aborts on VRAM exhaustion and the editor has crashed GPU drivers. Keep previews
  CPU-rendered, test launches quiet (`T2R_EDITOR_QUIET=1`), capture only the editor window.
- R5 Two code worlds: the readers are split between C# (editor) and Python (build). Rule for the SDK: the build-side truth
  stays in Python; the editor calls Python CLIs headless (JSON in / out) for bake, gate and stage work, and only re-implements
  readers needed for interactive speed (mesh, texture, skin playback).
- R6 Hard-coded ext weapon tables block "no-code" weapons (F5 item 2).
- R7 Game assets: an SDK given to others must read the user's own install and never bundle game data, baked looks or
  decoded clips/waves.
- R8 Licence: the editor code base is not in a repository yet and its licence must be settled before it grows into a
  shared SDK. Same check for the third-party pak editor and the Noesis plugin if we ship them.

## 5. Proposed order

### Phase 0. Housekeeping (S)

- Put the editor source into a git repository so SDK work has history and review.
- Settle R8 (licence / provenance) before any public SDK talk.
- Headless Python CLI entry points with JSON output: `sdk_info.py weapons|looks|banks|clips`, `sdk_bake.py look|clip`,
  `sdk_gates.py` (wrappers over existing code, no new formats).

### Phase 1. Asset Viewer: weapons + Customization looks (M, cheapest high value)

Built only from what the editor already loads.
1. New "Assets" dock with tabs Weapons / Characters / Sounds.
2. Weapons tab: list from weapon-art defs, textured CPU preview (SpinPreview grown to panel size, orbit + zoom), LOD and
   submesh toggles, texture channel thumbnails. (F1 S)
3. Characters tab: stage looks + the 142 baked clips in a free preview (not tied to a menu stage map), play / scrub / loop.
   Then any part list from the Customization rows baked on demand (F4 items 1-2), tint later in the phase if time allows.
4. Sounds tab: bank list, events, play via vgmstream-decoded temp WAVs. (F2 S)
- Done = a modder can pick any purchasable gun or any CUSTOMIZE combination and see it textured, and hear a weapon's shot.
- Result: weapons, sounds and the composer are built. The composer exports the CUSTOMIZE lists and bakes an outfit with its virtual
  joints frozen to the stage bake, so no clip bake is needed. Every row of the lists bakes with no missing pak; five naming forms the
  stage bake never met are handled (heads under head_mesh_grp, sleeves named ..._uparm_lShape, -detach / -crowd paks, submeshes
  collapsed to no triangle). The face's palette colour tints the materials that take it in game (the ones with an instance tint
  mask slot: the kit hands); hair, beard, brow and lash cards use a screen-door cut (opacity against an ordered dither).
- Not in this phase: weapon in hand, creation, export.

### Phase 2. Animation (M-L)

- On-demand clip bake + full clip index, root motion toggle, smaller cache format. (F3 1, 3)
- Weapon in hand with paired body + gun clips; RE the hold attach. (F3 2)
- Clip check button and material sanity flags on character previews. (F4 4-5)

### Phase 3. Variants and export (M-L)

- Weapon manifest + generic build stage; first target = re-express the vz58 and M4 ammo work as manifests and prove the
  build output is byte-identical to the hand-written stage.
- Data-driven ext weapon table (with the weapon maintainers; client change, needs A/B).
- Outfit manifest for texture / recolour variants of existing parts.
- Budget panel with the real gates; dry stage command.
- Editor wizard "New weapon / outfit variant from ...".

### Phase 4. New content (L, each item is RE)

- glTF skins + clips in and out (Blender round trip of weapons and garments, building on the DCC bridge).
- New submesh records in `mesh_replace.py`; multi-influence skin writer.
- Audio: ATRAC9 encoder research, or ship new sounds through the ext PCM mixer path.
- Compressed clip encoder or more carrier slots; texture encoders (BC6H / BC7).

### Phase 5. Shareable SDK (later, after R7 / R8)

- Install-path setup, no bundled game data, docs, versioned manifests, public repo split.

## 6. Open decisions

1. Go for Phase 1 as scoped (read-only Asset Viewer inside the editor)?
2. Should the ext weapon tables become data-driven (Phase 3)? It touches live client code across many files.
3. Is the SDK for the team only, or meant to go public later (decides how soon R7 / R8 must be settled)?
4. Exact in-game preview through the game's CUSTOMIZE stage / model viewer (needs game launches) wanted at all, or offline
   preview + A/B shots enough?
