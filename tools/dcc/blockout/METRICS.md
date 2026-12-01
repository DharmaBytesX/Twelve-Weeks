# Game metrics for blockout (Twelve Weeks / TLOU2 engine)

All values in metres, Y up, floor = 0. Machine-readable copy: `metrics.json` (same keys; `a / b` rows are two keys, props are
`<prop>_width / _height / _depth`, plus `player_clearance_radius` 0.45 and `jump_gap_safe` 2.0).
Confidence: **measured** = read from game data (DC tables, level FEATURE_DB, collision, actor bounds);
**derived** = computed from measured data with an interpretation step (field names not decoded, or a heuristic);
**estimate** = no game number found, a design assumption.

## 1. Player

| key | value | confidence | source |
|---|---|---|---|
| player_height_stand | 1.83 | measured | MP look meshes top out at 1.82-1.84 (head tops), `re/female-characters.md:104-106` |
| player_eye_stand | 1.70 | derived | MP rig `headb` joint 1.646 (bind pose, same file) + head mesh top 1.84; repo LOS scripts use 1.6 (`re/spawn-system.md:95`) |
| player_pelvis_stand | 1.03 | measured | MP rig pelvis joint, `re/female-characters.md:104` |
| player_radius | 0.35 | estimate | no capsule value in DC or notes; nav meshes are not eroded (boundary-to-wall p50 0.11 m), so radius cannot be read from them. Keep 0.45 as clearance (`tools/maps/reach_check.py:20`) |
| player_height_crouch | 1.25 | estimate | not decoded; low cover (median 0.97) is authored to hide a crouched player |
| player_eye_crouch | 1.10 | estimate | repo uses 1.0 (`re/spawn-system.md:95`) and 1.3 (`re/maps/overpass.md:70`) |
| player_height_prone | 0.50 | estimate | prone exists (`*prone-climb-height-settings*`, player-settings.bin); body height not decoded |

## 2. Cover (low-cover posts of the level FEATURE_DB: post bottom on the floor, top = cover top)

| key | value | confidence | source |
|---|---|---|---|
| cover_low_min | 0.70 | measured | low-cover posts (flag bits 0x20/0x40), p5 0.71 m, n = 47 751 posts in 229 stock level paks |
| cover_low_max | 1.30 | measured | same, p95 1.28 m; nothing low-flagged above 1.31 |
| cover_low_recommended | 1.00 | measured | same, median 0.97 m (p25 0.88, p75 1.11) |
| cover_low_very_low | 0.80 | measured | separate post class (bit 0x200), 0.67-0.90 m, median 0.81 |
| cover_high_min | 1.55 | measured | high-cover posts (bit 0x100) p5 1.56 m; post height is clamped at 1.95 in the data |
| cover_high_recommended | 2.00 | derived | above the 1.95 clamp and the 1.84 head top: hides a standing player |
| cover_dead_zone_min / max | 1.30 / 1.55 | derived | neither class uses this band: avoid it (reads as low cover, does not hide) |

Check: on Capitol Hill collision, post bottoms are on the floor (median 0.00 m) and low post tops match the collision top (median difference 0.00).

## 3. Traversal

| key | value | confidence | source |
|---|---|---|---|
| step_max | 0.25 | derived | lowest climb band starts at 0.25 (`*climb-height-settings*`, `re/gamebin/dc1/player-settings.bin`): anything lower is walked |
| stair_rise | 0.20 | measured | stacked collision risers, n = 539 pairs: mode 0.19-0.20 |
| stair_run | 0.33 | measured | same pairs: mode 0.32-0.33 |
| clamber_min / max | 0.25 / 0.75 | measured | climb bands `05-meter-clamber`, `05-meter-vault` 0.25-0.75 |
| vault_max | 1.25 | derived | band `10-meter` 0.75-1.25; evade vault 0.70-1.30 (`*evade-vault-height-settings*`); stock vault-over edges (floor level both sides) p75 1.05, few above 1.25 |
| vault_recommended | 0.95 | measured | stock vault-over edges peak 0.80-1.00 (n = 1219, 3 maps) |
| vault_thin_max | 0.60 | derived | `*vault-width-settings*`: obstacle depth < 0.60 uses the `05-meter` vault set, deeper uses `075-meter` |
| climb_max | 2.40 | measured | climb bands `15-meter` 1.25-1.70, `20-meter` 1.70-2.40 (also prone-20 to 2.40) |
| climb_band_1 / climb_band_2 | 1.25 / 1.70 | measured | band edges: the climb animation changes at these heights |
| jump_gap_max | 2.50 | estimate | `*player-jump-settings*` fields are unnamed; nearby game numbers: pipe-to-pipe 2.30, dyno jump 2.05-3.55 (`player-traversal-settings.bin`). Design: <= 2.0 always makes it, >= 3.5 never |
| drop_soft_max | 2.40 | derived | ground landing tiers (`*player-ground-landing-settings*`): extra-soft <= 0.80, soft <= 2.40 |
| drop_medium_max | 3.95 | derived | medium landing tier upper bound |
| drop_hard_max | 4.95 | derived | hard tier upper bound; above it = extra-hard landing. Fall damage itself not decoded: keep play-space drops <= 2.4 |
| ledge_catch_fall | 2.00 | measured | `evade-off-edge-grab-height` 2.0 (`player-traversal-settings.bin`) |

## 4. Doors, openings, corridors

| key | value | confidence | source |
|---|---|---|---|
| door_width | 1.20 | measured | doorway probe on collision (3 stock maps): single-door openings 1.18-1.25; door actors 1.26 wide (n = 177, `re/maps/house-actors-catalog.tsv`) |
| door_height | 2.40 | measured | door actors 2.40 (median, n = 177); probed headers 2.30-2.40 |
| door_double_width | 2.50 | measured | double-door actors 2.52 (n = 26), probe peak 2.40-2.50 |
| gap_min_walkable | 0.80 | estimate | 2 x radius + margin; smallest stock doorway measured 1.18 |
| corridor_width | 2.50 | derived | indoor passage widths across nav edges: peaks 1.2 (doors), 2.0-2.2, 2.6, 3.0 |
| window_sill | 0.95 | measured | vault edges with a header above (n = 135): sill median 0.94 (p25 0.86, p75 1.02); Jackson supermarket SP window 0.97 |
| window_opening_height | 1.65 | measured | same: opening median 1.66 (peak 1.6-1.7); header ~2.6 over the floor |
| window_width | 1.20 | derived | same, jamb to jamb median 1.2-1.5 (noisy); `*vault-portal-width-settings*`: openings < 1.5 use the `window` vault set |
| ladder_width | 0.50 | measured | `ladder-5m-solid-back` 0.49 x 5.0; fire escape ladder 0.94 x 5.12 (catalog) |

## 5. Props (actor bounds, W x H x D)

| key | W | H | D | source |
|---|---|---|---|---|
| supply box `rl-cache-crate-military` | 1.31 | 0.49 | 0.51 | `MapKit.cs:92` (CrateHalfX 0.657, CrateHalfZ 0.254, CrateHeight 0.491) |
| interrogation safe `systemic-safe` | 0.85 | 1.00 | 0.94 | `MapKit.cs:41-44` |
| car `station-wagon-a` | 2.16 | 1.61 | 5.31 | `tools/maps/data/prop_bounds.json` (render bounds, mirrors included) |
| car `compact-sedan-a-no-door` | 2.15 | 1.54 | 4.88 | same |
| pickup `wlf-pickup-truck-a` | 2.49 | 1.86 | 5.60 | same |
| jersey barrier `jersey-barrier-concrete-b` | 2.70 | 0.97 | 0.54 | same (catalog 2.7 x 1.0 x 0.5) |
| crate `san-wood-crate-1x1-blocker-a` | 1.01 | 0.90 | 1.00 | same |
| crate stack `san-wood-crate-1x1-blocker-stacked-a` | 1.06 | 1.81 | 1.10 | same |
| crate `crate-shrinkwrap-1o5x1o5-a-blocker` | 1.75 | 2.01 | 1.78 | same |
| dumpster `drag-dumpster-*-blocker` | 2.20 | 1.78 | 1.47 | same |
| ND blockout `layout-cover-WxHxD` | | | | name = cm, e.g. `200x300x200` = 2.0 x 3.0 x 2.0 (prop_bounds), `100x100x100`, `200x400x100`, `025x300x200` exist |

## Method (offline measuring scripts, not included; CPU only, read only)

- `fdb.py`: FEATURE_DB_2 (edges 64 B, posts 56 B, outlines 40 B; layout from `FeatureDbFormat.cs`) of every pak under `re/maps/paks` -> `fdb.json`.
- `measure.py` + `col.py`: post heights by flag bit; edges vs floor (Scene Editor collision caches `levelcache/collision/*.t2col`, layer 0) on
  Capitol Hill (7 levels), Into the City (4), Overpass (3): approach floor 0.5 m in front of the edge, top / far floor behind it; nav boundary-to-wall distance;
  doorway probe (nav poly centres under a 1.9-3.2 m ceiling, wall-to-wall width, open 1 m both ways, higher ceiling beyond).
- `measure2.py`: stair risers (vertical faces 0.10-0.26 m, stacked pairs), passage widths across nav edges, door actor sizes from the catalog.
- `windows.py`: vault edges with floor on both sides and a header <= 2.2 m above.
- DC tables: `dconstruct.exe` (tools/win/ext/dconstruct) on `re/gamebin/dc1/player-settings.bin`, `player-traversal-settings.bin`, `player-jump-settings.bin`.

Edge flags seen in stock data (for the editor's climb tool): `(2,1,1,1)` / `(2,1,129,1)` sit at 0.1-1.3 m; `(6,...)` edges are the higher climbs (1.3-2.4+);
`(4,0,0,0)` edges have a lower floor behind (drop / hang).
