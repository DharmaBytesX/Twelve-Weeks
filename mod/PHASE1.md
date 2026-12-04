# Phase 1 — Enabling infrastructure

Phase 0 ([FEATURES.md](FEATURES.md)) listed the feature modules and tagged each with the
mechanisms it sits on: 135 at this branch point, **156 after build 201** on `main` (19 new direct
modules in build 191 plus 2 in build 199, and 3 nested `customize_*.c`). Phase 1 ports those
**mechanisms** — once each, in `mod/`
idiom — before any feature is ported. A feature port is then "use an existing mechanism + write
the behaviour", not "re-invent native invocation / widget spawn / PCM playback every time".

Rule of this phase (from the Great Merge reframe): the ext module is the **behavioural reference**,
never code to move. We reimplement the mechanism natively; where a mechanism already exists in the
mod, the deliverable is *verification + extension*, not a rewrite.

**Branch state (2026-11-21).** These notes describe the port committed on `desloppify/code-health`
(`5c47def` adds the table-driven localisation support; the earlier `UNTESTED:` commits port the rest).
The branch is deliberately **not merged** into `main`: `main` has advanced with the `Port build 191: …`
commits. Both docs now **inventory** that build-191 ext work (19 new direct modules, 3 nested
`customize_*.c`, 12 new headers, six new private generated headers, 186 new `t2r-*.txt` strings,
regenerated Polish tables; see §12 and FEATURES.md), but none of it is ported here. The ext and mod
codebases differ massively in casing (`snake_case` vs `PascalCase` / `g_camelCase`), so a text merge
is not tractable — build 191 stays a separate behavioural reference and its behaviours are ported
one at a time, as below. No ext cutover or `t2r-*.txt` gate was flipped for the work on this branch.

`main` then advanced through **build 199/200/201** (`66db11f`, `3e0b498`, `66fdfc6`, `5f8a9da`,
`abffae7`, `59902b9`, `256a5ac`): two more direct modules (`chat.c`, `loadheap.c`), two pure C
cores (`chat.h`, `padact.h`), two offline tests, seven more private generated rows and new
`t2r-*.txt` strings (1,743 distinct names in main's ext vs 1,638 here). They are inventoried in
FEATURES.md and §14 below; none is ported here, no
ext gate was flipped and no wire opcode was renumbered.

## Mechanism status

| # | Mechanism | Ext reference | `mod/` today | Gap |
|---|---|---|---|---|
| 1 | Native invocation (DC lookup → call) | `DcCall` / `*(rec+0x10)` | **exists** — `DC::Call`, `DC::Call_V2` | cached-native helper; convention doc |
| 2 | Net event channel | `SendEvent` (winmm `0x18005DC60`, opcodes `0x41..0xAF`) | **exists** — `NetEventType` + `net::session::SendEvent` | slot reservation + exact-byte compatibility |
| 3 | Widgets / HUD | `GUI2_FIND/CHILD`, `gui2-rxfm-*`; build 191 adds the `nrui.c` tab frame + `customize` / `achieve_ui` / `mfnr` / `lbnr` / `pmunlock` / `namerim` / `fac13ui` pages; build 201 adds `chat_widgets.py` (`canvas.hudRoot.t2rChat.chatBox`, depth 40 above death / end / intro screens) | **partial** — `GUI2::SPAWN_WIDGET`, `MENU2::*`; native core+owner scaffolds for `achieve`, `choose`, `customize` and `customize_challenges` use generated `anim-group.*` paths | widget-tree nav, transform, draw helper, `mod/widgets/` source; full GUI-pak parity for the build-191 pages and the build-201 chat panels unported |
| 4 | PCM audio mixer | `waveOut*` in `loadseq.c`, `t2r-ext.c`; build 191 adds `vintage` / `voxchar` / `sendoff` and the `ach_chime` / `choose_vox` / `choose_music` / `revive_nr` cues | **partial** — `engine/pcm.*` (stream + voices + gain model); stings in `net/audio/*` | 3D voices, loop / crossfade, data wiring; the new build-191 `sendoff` / private cue tables are unported (`vintage` / `voxchar` now have native owners) |
| 5 | Camera control | render-cam switch + `*_tracks.h` | **partial** — `CAMERA::SET_CAMERA_POSITION/OVERRIDE_FOV`; read-only `engine/render-camera.*` observer (ext icam capture) | camera write path + track evaluator |
| 6 | Pad injection | `padinject.c` (writes `Pad` before `Joypad::Update`) | **ported** — `engine/pad.*` (virtual presses / sticks via mid-hooks at rel32-scanned call sites; command-bit learning; activity stamp; dev-bot consumers still unported) | call-site scan needs live-exe verification |
| 7 | Generated data pipeline | 91 headers (`tools/ext/GENERATED.md`; +6 private in build 191, +7 in build 199/200, + `vintage_bolt_built.h` via `__has_include`) | **partial** — `mod/cmake/*.py`, `mod/scripts/make-xvag.py` | wire ext generators / stub strategy / build-time header guard; `lb_sting.h` / `clanend_*` / `loadseq.h` / `melee_pose0.h` / `vox_pick.h` are new private rows |
| 8 | Config, toggles, logging | 1,638 `t2r-*.txt` + `xlog` in this branch's ext (older notes said 1,636); build 191 adds 186 strings, main's ext has 1,743 distinct names | `TO1_LOG` + compile-time `config.hpp` | toggle policy + runtime config, then reclassify the new build-191 and build-199/200/201 toggles |
| 9 | Engine RVA call / hook | `*(exe + rva)(…)` + hand-built RWX trampolines (`bp_pick`, `padinject.c`) | **partial** — `engine/transform.*`, `engine/pcm.*`, `engine/backpack-prop.*` call pinned RVAs; `net-patches.cpp` / `loader/boot.cpp` / `engine/pad.cpp` hook via safetyhook | pattern resolution + a shared exe-call helper + version guard |
| 10 | Localisation | `loc.c` / `loc_pl.h` (lookup + language detection every 2 s) | **ported** — `engine/locale.*` (language registry + table-driven lookup, exact / `%d`-`%s` templates / `{1}` captures / `{N|…}` plurals / rich-text split / diacritic fold), `engine/loc_table_pl.hpp` (ported Polish table), `net/social/friends-state.*` (`Tr` uses the active table) | engine text-lookup probe for `auto` detection is not wired in mod/ yet (auto resolves to English); only the Polish table ships, other languages resolve to English until their generated table is added |
| 11 | Tabbed page frame / composed outfits (build 191) | `nrui.c` (`nr_style.py`), `customize_compose.c` (`MSG_CUSTOM_LOOK`, `cz_body_*`) | **partial** — the CUSTOMIZE owners drive the nrui frame/prompts on generated `anim-group.*` paths and reserve `NEVT_CUSTOM_LOOK` 0x59 with its fixed 18-byte body; no composed `look2` consumer | needs §3 widgets, the composer/mannequin seam and `mod/widgets/`; no cutover |
| 12 | Built-header guard (build 191) | `build_ext.py check_built_headers()`, `__has_include("vintage_bolt_built.h")`, `T2R_EXT_NO_BUILT_H=1` | **partial** — `T2R_DATA_*` compile gates and stub strategy exist | wire a mod build-time presence check for generated headers |
| 13 | Remote-puppet playout (netsmooth) | `netsmooth.c`: msg 5/7 pairing, jitter buffer, adaptive delay + playout clock, lerp/slerp + extrapolation, error correction, 10 s `net stats:`; winmm apply/alpha/compose hooks + pinned VAs | **ported (live apply)** — `net/game/net-smooth.*` pure core + `net-smooth-bridge.*` native clock/stats; feeds in `net-session.cpp`, locator cutover in `net-replication.cpp` with an unprimed fallback; build 202 `NsSendGate` in `SendPhase()` and `NsClockSrc` in `UpdatePlayClock()` replace the reference's shared send cap and anim-clock patches | relay dedup / host-bw / root-vec4 and the dev netsim have no native equivalent; no live game A/B yet |
| 14 | Chat / friend messages (build 199–201) | `chat.c` + pure `chat.h` (`MSG_CHAT 0xC7`, typed-key catcher), `friends13.c` MESSAGES tab (`0xD8` sub `14` `S_CHAT`, subs `15..19` for chat, `S_PSAY` / `S_PCHAT`), `padact.h` activity for AFK | **ported** — `net/chat/chat-core.hpp` (UTF-8 clean, slur filter, 0xC7 v1/v2 packet build / parse, party reply reader) + `tests/chat_core_test.cpp`; `net/chat/chat.cpp` (four stores, editor, 0/150/450 ms peer resend, 420-byte 0xD8 chat subs 14..19, HUD / ESC / MP panels via `engine::widget`); `engine/text-input.hpp/.cpp` is the one shared sampler + typing gate (native keyboard hook / raw-input pair when ext is absent, friends13 shares it); `engine/pad-act.hpp` feeds the existing `net/match/afk.cpp` Tick; the LOBBY tab reads requeue's persistent-lobby latch (`TicketHeld()`, the 0xBD `rqb` / `rqp` counters) and own-name colour reads the 0xE1 clan `ro` (`OwnRole()`), others the 0xBF table | chat widget definitions are not in this repo, so panel writes stay inert until a GUI pak carries `chat_widgets.py`; no live A/B; no second AFK path, no chat-specific settext / keyboard hook (the shared native pair installs only without ext) and no ext toggle / wire change |

---

## 1. Native invocation — exists, verify and harden

**Ext mechanism.** `rec = FUN_18000a190(sid)` (the DC manager lookup); the native lives at
`*(rec + 0x10)`; call `native(&ret, a0..a7)` with 64-bit DC values. This is the ext's hot path —
it caches the record and calls raw.

**Mod today** (`src/engine/script.hpp`): the same idea, already typed.
- `DcManager::Lookup(SID)` → `DcValue*`; `SCRIPT_FUNC_INDEX == 1` → `val[1]` **is** `rec+0x10`.
- `DC::Call<"name">(args...)` packs up to 64 slots and calls `val[1]` — equivalent to the ext's path.
- `DC::Call_V2<"name">(args...)` calls `val[2]` with the `DcValue* ret, u64 x8` signature — the exact
  `native(&ret, a0..a7)` shape the ext uses for its second-style natives.
- `DcManager::LookupInModule`, `LookupObject`, `MEMORY::*`, `LOCATOR::*`, `ENTITY::*`, `CAMERA::*`,
  `AUDIO::*`, `GUI2::*`, `MENU2::*` already wrap the common natives.

**Gap.** Only a cached-native accessor for hot loops (the ext looks a record up once and calls it
every frame; `DC::Call` re-looks-up each call). Nothing is missing structurally.

**Deliverable.** A small `DC::Native<"name">` (lookup once → hold `val[1]`/`val[2]` fn pointer →
`operator()`) plus a short section in `PORTING.md` documenting the mapping
`ext DcCall(sid, n, ...)` ⇄ `DC::Call` / `DC::Call_V2`. Verify against a known feature call.
A third ext route exists: the **typed binding** at `rec+0x10` (ext `skills.c` / `afk.c` — "its
rec+8 is a descriptor"), called with arguments in RCX/RDX/R8/R9 and the result in RAX; that is
`DC::CallTyped<"name">` (added with the AFK port, `menu2-player-menu-active?`). Document all three.

**Gate.** Port one native-heavy call path (e.g. the `notice` 0xBA poll) using only mod wrappers; no
new lookup code.

---

## 2. Net event channel — exists, reserve slots

**Ext mechanism.** The ext sends peer messages through the client's own event channel: it hooks
winmm's `SendEvent` (`FUN_18005dc60` — contract entry `kCode5DC60`, type/payload/size/dst) and calls
the trampoline with its own opcodes: `MSG_FINISHER_END 0x41` … `MSG_FLASH 0xAB` … `MSG_SHOTRAY 0xAF`
(≈60 opcodes). Types `0xB`/`0xC` are the base respawn request/grant.

**Mod today** (`src/net/protocol/net-protocol.hpp`, `src/net/online/net-session.hpp`,
`src/net/game/net-replication.cpp`): `NetEventType` (0..18) + `SendEventRaw(uint8_t type, …)` +
`SendEvent<T>` + a dispatch `switch` at `net-replication.cpp:~1568`. **This is the same channel** —
the source build calls `SendEvent` directly, so no send hook is needed.

**Gap.** Two things:
1. The ext's opcodes live *outside* `NetEventType`'s numbering. A port must add named `NEVT_*`
   entries with the **exact byte values** the ext uses (`NEVT_* = 0x90`, …), or a ported client and
   an un-ported (ext) client cannot talk during the coexistence window.
2. A registry so two features never claim the same opcode (the ext's `hookreg.h` does this for hooks;
   the event channel needs the equivalent).

**Deliverable.**
- Extend `NetEventType` with the ext opcodes, explicit values, one comment per slot citing its ext
  `MSG_*`. Keep the existing 0..18 low range untouched.
- A `NEVT_*` payload struct + `static_assert(sizeof==)` + a `case` in the dispatch switch, per ported
  feature (added *with the feature*, not all up front — but the slot numbers are reserved now).
- A table in `PORTING.md`: ext `MSG_*` ⇄ `NEVT_*` ⇄ owning feature module. Treat it as a fixed wire
  contract while both builds ship.
- `net-protocol.hpp` is the SINGLE registry for every byte on the wire: peer `NetEventType` values
  plus `NetDirectOp` (direct-melee helper), `NetDaemonOp` (notice / requeue / rank / friends / JIP
  / AFK tail) and `NetBackpackPayload` (phase / recorded-track chunk). Feature modules alias these
  enums instead of pinning a second copy of an ext opcode. Values are never renumbered.

**Gate.** Port one single-message net feature (`scopeglint` `MSG_GLINT 0x91` or `glass` `MSG_GLASS
0x7A`) and A/B a ported client against an ext client: the message is produced and consumed on both.

---

## 3. Widgets / HUD — partial, needs the tree + transform layer

**Ext mechanism.** Spawns into `canvas.hudRoot` / page widgets and *walks and transforms* them:
`GUI2_SYSTEM 0x1270A80`, `GUI2_FIND 0x1E8F190` (path → widget), `GUI2_CHILD 0x1E8F5E0`, plus DC
natives `gui2-get-widget-transform` (`0xe2883ec3b0795b47`), `gui2-rxfm-set-pivot-as`
(`0xe85e01d3bbca99b9`), `gui2-rxfm-set-scale-ps` (`0xf5835b65cca9a9ce`). Widget definitions come
from `tools/features/*_widgets.py` (denynote, killfeed, clan13, gearup13, …).

**Mod today** (`src/engine/script.hpp` `GUI2`/`MENU2`; `src/net/ui/net-gui2.*`): `SPAWN_WIDGET`,
`SET_WIDGET_TEXT`, `SET_WIDGET_IMAGE`, `SET_WIDGET_VISIBLE`, `WIDGET_EXISTS`; `MENU2::PUSH_PAGE`,
`GET_PATH`, `GET_TOP_PAGE_IN_STACK`, `GET_PATH_IN_CURRENT_PAGE`, `IS_PAGE_ON_STACK`. The pak is built
by the gui2 CLI from `widgets/*.widget.json` (`CMakeLists.txt:157-171`).

**Build 191 adds (scaffolded, not cut over).** `nrui.c` is a shared No Return page frame (breadcrumb, Q/E tab strip
+ extension tabs, week block, boxed prompts, `nr_style.py`) that hosts the redesigned `mfnr.c`
(map vote), `lbnr.c` (leaderboard), `clan13.c` (No Return frame), `customize.c` +
`customize_challenges.c`, `achieve_ui.c` (6th CLAN tab from `achieve_widgets.py`), `pmunlock.c`
(post-match unlocks) and `fac13ui.c` (2013 Factions header). Native owners now exist for
`achieve_ui.c` (core + 0xA9/0xAA/0xAB client-half owner), `choose.c`, `customize.c`, and
`customize_challenges.c` (pure cores + generated `anim-group.*` widget paths, ExtLoaded yield,
atomic `t2r-customize.txt` save, `NEVT_CUSTOM_LOOK` send and native sfx; camera/mixer/mannequin/
composer/GUI-asset seams remain inert; no live A/B). `choose.c` is the redesigned CHOOSE
YOUR SIDE (key art + truck camera, back fix), `sendoff.c` the menu send-off, `namerim.c` the name
outline over the rank-badge rows, and `privlobby.c` the private-match lobby + settings. All need the
tree/transform layer above plus widget defs translated from `nr_style.py` / `*_widgets.py`; none is
ported and no ext page is cut over. The `rankbadge.c` role field and `nrim_tick` rename are new work
on top of the existing `rank-badge.*` port.

**Gap.**
- No widget-tree navigation (`FIND`/`CHILD`/sibling) and no transform setters (pivot/scale/position)
  — needed by every "put this element at that anchor" HUD feature (`radar_box`, `killfeed`,
  `clanperk`, `rankbadge`, `interrogation_hud`, …).
- No reusable per-frame draw helper.
- **`mod/widgets/` and `mod/psarc/` do not exist in this tree**, yet `CMakeLists.txt` `FATAL_ERROR`s
  when they are empty — the widget/asset side of the build is currently unsatisfiable here. Porting
  any widget feature needs those sources.

**Deliverable.**
- Extend the `GUI2` namespace: `FIND(path)`, `CHILD(path)`, `GET_TRANSFORM`, `SET_PIVOT`, `SET_SCALE`
  (+ position/alpha as the ext uses them), and a `hudRoot` spawn helper.
- A widget-draw helper (one place that spawns-or-finds, sets text/image/visibility, transforms).
- Bring the widget definitions the port needs into `mod/widgets/` (translated from the ext's
  `*_widgets.py` generators), so the gui2 pak builds.

**Gate.** Port one pure-widget feature end-to-end (`notify` or `denynote`) using only mod widget APIs
and a committed `mod/widgets/*.widget.json`.

---

## 4. PCM audio mixer — partial (`engine/pcm.*`)

**Ext mechanism.** A `waveOut`-based raw-PCM player (`loadseq.c`, `t2r-ext.c`) with per-cue gain,
fade, loop and (for some) positional playback. ~16 features depend on it (`alert_sting`, `bomb_roll`,
`death_theme`, `downed_music`, `downed_vox`, `exec_beg`, `exec_music`, `explus`, `footsteps`,
`intfoley`, `pmsfx`, `pullout_sting`, `shiv_sting`, `armor_audio`, `match_horn`, `sp_parity`).

**Mod today.** Only engine sounds keyed by SID: `AUDIO::PLAY_SOUND`, `PLAY_SOUND_AT_POSITION`,
`PLAY_VOICE_LINE`, `AUDIO_GAMEPLAY_EVENT`, `PLAY_MUSIC_PLAYLIST`, `STOP_MUSIC_PLAYLIST`. There is
**no** raw-PCM path.

**Ported.** `src/engine/pcm.hpp/.cpp` reproduces the ext's mixer *behaviour*: one persistent
`waveOut` stream for the process lifetime (real winmm loaded from System32 by full path — this
module is itself the winmm proxy), a software mixer thread resampling voices to 48 kHz stereo into
6 x 20 ms event-callback buffers, 32 voices, a 2 ms fade in / out per voice, the soft limiter (knee
0.8, tanh to 1.0) and reopen-after-repeated-write-failure. Voices are typed handles (`Voice { slot,
src }`), so a slot reused by another sound makes `Live()` false and `Cut()` a no-op. The gain model
(`SfxUserVolume` / `MusicUserVolume`, ext `SfxOptionRaw` / `GeneralVolume` / `exmus_user_volume`)
reads the game's own sliders times the general volume, degrading to 1.0 when the (still INFERRED)
engine offsets cannot be read. The first two features sit on it: `net/audio/shivsting.*` and
`net/audio/alertsting.*`. The blade SFX (`net/audio/bladesfx.*`) sits on the 3D voice path.

**Dropped on purpose.** The ext's page-fault / prefetch / warm-worker, lock-timing instrumentation,
mix-dump file and MMCSS workarounds (dev-only perf, not behaviour).

**3D voices (ported).** The ext's dynamic voice fields (`dyn` / `ent` / `wp` / `rnear` / `rfar` + the
per-frame gain ramp) are ported: a dynamic voice follows its body (`ent`, or a world point) and is
panned / attenuated against the listener every frame by `engine::pcm::VoicesUpdate()` (called from
`boot::FrameTick`). The listener now prefers the final render camera captured by the new
`engine/render-camera.*` read-only observer (the ext's icam filter hook), with the
camera-through-reticle locator + `camera-get-dir-through-reticle` native as fallback -- the real pair
ext's `CamPosDir()` uses for music-sight (ext's own SfxSpatial native tier was dead) -- and the
own-body-at-head-height fallback; `t2r-no-render-camera.txt` makes the reticle pair primary. First consumer: the blade SFX (`net/audio/bladesfx.*`), played 3D on the blade's body.

**Combat music tier state + floors (ported).** `net/audio/music-tier.*` ports the *state* other
features gate on: `MusicEvent` (heat + the event / contact / awareness clocks), the heat decay, the
local producers we can observe (fire / melee / paired-move rising edges, health drops, the relayed
hit), the No Return fight clock + minimum dwell (0.9 s / 6.5 s), the old 3-step heat ladder behind
`t2r-music-nr-rules-old.txt`, and `g_msDead` from local HP. The **tier floors** are now native too:
enemy-aware heat with a 6 s hold, marked / seen near / far / close, close quarters, down /
execution-pending, low health in a fight, the final-30 s and final-10 s floors, lives tiers 4 / 5
and the "lives came back" exit. They read only mod-observable peer positions / team / mark / death
flags, team lives and the match clock. `alertsting` refreshes its calm clock on tier 0 and gates on
dead / downed, so the "shot at out of the quiet" path can arm; the damage event calls `Combat()`
before `NoteEvent("we took a hit")`, matching the ext's hook order. The *music playback* (risers,
loops, beds, themes / sets / v5 rotation, grid-quantised cut timing, stinger layer) is deliberately
not ported: it needs the private PCM blobs and the generated `music_families.h` / `music_pools.h`
tables. The camera-frustum / LOS "seen" test and the 5–8 m forward cone now have a native producer
in `net/audio/music-sight.*`: the final render camera from `engine/render-camera.*` (the ext's
primary) gives the ext's `cp`/`cd`, with the reticle locator + direction native as fallback --
matching the ext's `CamPosDir()` pair, including its direction normalization;
the peer's exact puppet locator + 1.1 m gives the chest (the same `exe+0x133DB30(proc+0x100)` read
ext makes through `EntityFromHandle`), and extinction is decided by a local port of the ext's tag
body-visibility job (`g_tagHidden`, 12 weighted static-world rays, read back next frame) plus the
ext's `TagScreen` on-screen box (signature-checked engine attachable projection with the
`world-space-to-screen-space` native as fallback; stance from the wire's `isCrouched` / `isProne`
flags = ext's peer+0x85 / +0x86). It feeds the tier's `SetSightSampler` / `SetConeSampler` seams. It
is **enabled by default** with `t2r-no-music-sight.txt` as an opt-out. The render camera observer is
read-only (the write path / track evaluator in §5 stays unported), so live A/B is still advised.
`t2r-no-render-camera.txt` makes the reticle camera primary; `t2r-no-tag-attach-proj.txt` forces the
native projection. Opting out of music-sight clears the two
samplers, in which case the inputs answer "not seen" and the tier keeps its conservative mark /
close-quarters floor.
The ext's enemy-aware *event* values are pure helpers in the same module (`ShotHeat`, `NearFireHeat`,
`CloseHeat`, `DownHeat`, `ReviveHeat`, `StunHeat`, `WeStunnedHeat`). Every event input is now wired:
`we hit an enemy` from `ReportLocalHitOnPuppet`, `spotted by an enemy (spot call)` from an enemy's
received mark line in `net::vox::HandleLine`, `enemy shot heard` / `enemy fire continues` from the
peer shot-count radar, `we are stunned` from `gameplay/stun-lock.*`, and down / revive from the world
scan. `enemy stunned` is fed by two producers: the `NEVT_STUNNED` (ext `MSG_STUNNED` 0x45) receiver
and a per-frame `npc-is-stunned?` poll of the peer puppet in the world scan (the ext uses only the
replicated message, so the poll is a documented divergence that makes the input live without a
local stun broadcaster). Both stamp a 3.5 s deadline; the rising edge is at `d < 40.0f`, as in ext.

**`recv_hit_hook` + immersion near miss (ported).** The damage event now stamps a per-slot hit
time before the alert-sting / music block (`g_hitByMs[g_lastHitSlot]` in ext `RecvHitHook`), keeping
the ext's order: `AlertstingCombat("shot / hit out of the quiet")` then `MusicEvent("we took a hit")`.
`net/audio/near-miss.*` ports the live ext producer: the shooter replicates the line its shot flew
(`NEVT_SHOTRAY` 0xAF, 17 bytes, pinned to the ext's wire), and the receiver computes the segment's
closest approach to its head (t >= 1 m from the muzzle, lateral <= 2.5 m — the live ext value, not
the stale header's ~1.5 m), with a 120 ms delay, a 150 ms whizz cooldown, a 400 ms freshness gate,
an async LOS gate and a 250 ms hit-cancel from that slot. It calls
`AlertstingCombat("near miss out of the quiet")` even when the PCM voice fails (ext behaviour).
Sender is `t2r-no-shotray.txt`, playback `t2r-no-near-miss.txt`, independent as in ext. The whizz
wave table is private (`sp_bullet_by.h` / `sp_bullet_by.pcm`), so playback stays behind
`T2R_DATA_BULLET_BY` while the alert-sting and geometry paths are always live. The geometry and wire
helpers are pure and covered by the standalone `near_miss_core_test`.

**Shiv-victim chain + exec music (ported cores, gated producers).** `gameplay/stun-lock.*` carries
the ext's `g_stun_until`: 3.5 s lock, 0.35 s blend-out, 1.2 s cough cadence, the 1.2 s post-end
grace and the exact front / back shiv victim check (front requires a stunned victim; back accepts
`dd <= 3.5 m` with `ang >= 105` or `ang <= -125`, or a stun). `net/audio/music-hold.*` owns the
ext's `g_msHoldUntil` / `g_msResumeAt` / `g_msNowatchUntil` / `g_msDead` plus `MusicPlay`'s
`FNV64("*name*")` sid. `net/audio/exec-music.*` ports the pending cue timing: the hit seconds
2.44 / 2.35 / 2.31 / 2.35 / 2.39 s land on the death screen (kill + 83 ms delay + 70 ms cut), a
12.5 s cap, a 300 ms fade and a 1.5 s resume. `net/audio/xcam.*` ports the victim-side
`xcam_start` routing: role 2 only, upgraded pipe-mod one-shots suppress exec music, shivs except
`shiv-ground-execution-*` route to the sting / drum cut, `ctxdown` routes to neither, and any other
victim-side move starts the exec cue. `shivsting`/`alertsting` now read the stun core for the
back-shiv alert gate, and `shivsting` cuts / holds combat music through `music-hold` on a shiv
victim start. The DC sink is now native (`music-hold-bridge.*`), the paired-move victim edge
dispatches the cue, and `death-ui.cpp` ducks the shiv pair with `Cut(40, "death sting")`; the pure
rules live in `shivsting-core.hpp` and `shivsting_core_test.cpp`. Private PCM and a stun-network
producer remain absent, so those inputs stay silent locally. The new final render-camera observer
(`engine/render-camera.*`) is read-only and does not drive any cue here; the camera-writing path /
track evaluator in §5 is still unported. The standalone `audio_core_test` harness covers the four
cores without game headers.

**Build 191 addenda.** `vintage.c` and `voxchar.c` now have native sole owners: `vintage` reads
`p1-vintage.pcm` at runtime (or falls back to the stock hunting-rifle `play-sound-at-joint` event)
and gates the re-timed bolt copies behind `TO1_VINTAGE_BUILT` + `TO1_VINTAGE_BOLT_DATA` and
`__has_include("vintage_bolt_built.h")`; `voxchar` repairs headless / KELLIE bodies through a
safetyhook on `VoxController::SetCharacter`. Their pure cores have standalone tests, and both reset
with the match and yield to the still-loaded ext. `sendoff.c` (birds / crows after the war horn),
plus the new private `ach_chime.h`, `choose_vox.h`, `choose_music.h`, `revive_nr.h` and
`sendoff_pcm.h` cue tables, remain unported. The private wave / generated bolt data and live
audible A/B cannot be checked locally; `loc.c` / `padinject.c` / `glass.c` / `afk.c` /
`requeue.c` had no build-191 behaviour change.

**Gap.** Loop points and the crossfade used by `downed_music`, and the data wiring (item 7): the PCM
blobs are private generators, so `net/audio/*` compiles with the `TO1_*_PCM` / `T2R_DATA_*` gates
off and `Start()` / `Play()` are no-ops until the headers exist. The *routing* for the shiv / exec
cues is ported in `xcam.*` and fed by the paired-move victim edge; there is still no native final
render-camera `xcam_start` hook, and the stun producer is absent. The shiv DC `MusicPlay` sink and
death-edge cut are now native, so unlike the remaining PCM-gated cues those seams are live. The
remaining blade *triggers* (the melee-label hooks) are also unported.

**Deliverable.** `src/engine/pcm.hpp/.cpp` — done. Source the buffers from generated PCM headers
(item 7). `mod/scripts/make-xvag.py` already exists and is the model for the generator wiring.

**Gate.** Port one PCM feature (`shiv_sting` or `alert_sting`) and confirm the cue plays, fades and
loops identically to the ext's.

---

## 5. Camera control — partial

**Ext mechanism.** Switches the **final render camera** (not just a DC overlay), plays per-frame
camera *tracks* generated from SP clips (`dcam_tracks.h`, `xcam_tracks*.h`, `pullout_cam_tracks.h`,
`pinesc_cam_tracks.h`), and keeps continuity (no one-frame cuts — `melee_camcont`). ~15 modules touch
the camera.

**Mod today** (`src/engine/script.hpp` `CAMERA`): `GET_CAMERA_LOCATOR`, `SET_OVERLAY`,
`OVERRIDE_FOV`, `SET_CAMERA_POSITION`; used in `net-replication.cpp` (spectate) and `net-gui2.cpp`.
`engine/render-camera.*` is a **read-only** capture of the final render camera: a safetyhook
mid-hook at `FUN_141477750 + 15` (past the ext's 15-byte prologue detour) snapshots the final
position + quaternion forward into a seqlock that `engine::pcm` and `net::audio::music_sight`
consume; opt out with `t2r-no-render-camera.txt`. `engine/down-cam.*` now adds the **write** path:
a prologue-checked safetyhook filter at `FUN_141477750` (`exe+0x1477750`, before the observer's
`+15` site) writes the final camera from the pure `CameraTrack` evaluator, including the hold,
springs / lens and smoothstep hand-back. The observer keeps sampling the native result. The
authored table lives in the guarded `down-cam-tracks.hpp` behind `TO1_DATA_DOWN_CAM_TRACKS`; with
no private table the owner installs / ticks but holds no camera, so the default shake / torso-dip
chain is unchanged. `t2r-sp-down-cam.txt` opts in, `t2r-no-down-cam.txt` disables; every entry
yields while the ext is loaded.

**Gap.** Authored track data and replay parity for the other camera features (`xcam`, `meleefov`,
pull-out, pinesc); FOV continuity and one-frame cut avoidance outside downcam. The read-only
observer does not close those gaps by itself.

**Deliverable.** `CAMERA` plus `engine/render-camera.*` / `engine/down-cam.*` now cover the
write-capable filter and a `CameraTrack` evaluator for downcam. Keep the DC wrappers as-is; supply
the private tracks when available.

**Gate.** `downcam` is ported but inert without its private tracks; `meleefov` and the remaining
generated track owners are still open.

---

## 6. Pad injection — ported (call sites resolved by rel32 scan)

**Ext mechanism** (`padinject.c`). The engine's gameplay input is the `Pad`→`Joypad` pipeline, not
XInput. The ext re-points the 5 `Joypad::Update` call sites (+2 reader sites) to thunks that OR an
injected button mask into `Pad+0x528` and set the injected stick floats, then call the real
`Joypad::Update` — giving a genuine press edge with timestamps. Gated by
`t2r-no-pad-inject.txt`. Needed by `bot`, `melee_dodge`, QTE, and the test harnesses.

**Mod today.** `engine/pad.*` ports the **whole** virtual pad. `Joypad::Update` and the command
reader are resolved by prologue pattern (`Patterns::Joypad_Update` / `Joypad_CommandReader`), with
the ext's pinned RVAs (`0x1593350` / `0x158EB70`) preferred when their prologue still matches.
Because the ext's call-site *byte* patterns and `re/pad-inject-1026.md` are not in the repo, the
call sites are found dynamically: every executable image page is scanned for `E8` / `E9` rel32
references targeting each function, and a **safetyhook mid-hook** is installed at each site (plus
a return-probe hook after reader calls to read the return value in RAX). This replaces the ext's
hardcoded site RVAs and near-image RWX thunks with the mod's hooking mechanism. The hook keeps the
ext's exact delivery semantics: a press is applied for at least 2 `Joypad::Update` calls, min
20 ms, hard expiry +600 ms, and a bit already held is cleared on the first frame to force a fresh
edge. It learns each command's input bit from the engine's command table (press kind 8, alternate
0x20, held 2/4; lowest set bit of the first match), exposes `Press` / `BotPress` / `Stick` /
`SetBlock` / `MeleeEdge` / dodge / raw-stick helpers, and tracks `Applied()` / `StickApplied()`
counters for AFK. Activity stamping still samples the real Pad **before** injection. The one
version-guarded datum is the debug "Enable Joypad w/o Focus" byte (`RVA 0x8E03F65`), which cannot
be pattern-matched; on a mismatch the unfocused-window input helper is simply disabled.
`t2r-no-pad-inject.txt` turns the whole module off; `t2r-dodge-pad-ps53-old.txt` selects the old
dodge-input rule.

**AFK watchdog (ported).** `net/match/afk.*` mirrors every gate in ext `afk.c`:
live match / match over, downed / dead (`player-status` reads the native downed core), the
15-frame `character-is-dead?` poll, and the three in-play menus — backpack, GEAR UP page
(`gui2::GearUpOpen()` checks the `to1/gearup13` top page, now driven natively by
`net/ui/gearup13.*` when the ext is absent) and the player menu. `Tick()` / `Draw()` are wired in the frame and HUD paths and
`Reset()` runs on session reset. The 0xE3 trailer writer (`ReqTail`) reaches the daemon
through the JIP report below, and the test-server no-AFK flag (`g_srvTestFlags & 0x40`)
arrives through `net::daemon::TestFlags()`. The virtual pad's injection counters
(`engine::pad::Applied` / `StickApplied`) now count a playing dev bot as active.

**JIP 0xE3 clock report + 0xE5 reply cores (ported, engine writes gated).**
`net/online/jip-report.{hpp,cpp}` reimplements the ext's `FeatureJoinInProgress` request
side: 2 s host / 3 s client cadence, clock-valid / match-over flags, viewer-relative team
and lives, the AFK trailer, one bounded TCP request per cadence via `net::daemon::Rpc`,
the generation check that drops stale replies, "enabled = 0" stop, the 3-miss / 20 s
backoff, and the 0xE5 reply's test-server / wave-server settings. It runs immediately
after `net::afk::Tick()` and resets with the session; `t2r-no-jip.txt` turns it off.
The reply side now ports three ext cores against a **native roster shadow** seeded from the
read-only `engine/lobby.*` view:
- **0xE5 roster merge** — prune slots the server no longer lists, replace known slots, append
  new ones, preserve our own entry and never let the daemon's `PLAYER n` fallback overwrite a
  real name; a team change for a matching name logs the "JOINED YOUR TEAM"/"MOVED TO THE ENEMY
  TEAM" banner. The listed slot mask + arrival stamp feed the reaper.
- **0xA7 in-match swap** — parse the trailing `[0xA7][k][k x (slot, team)]` block and apply only
  our own slot to the three places winmm keeps it (ctx+0x1c, roster +0x31, record +0x48), with
  the "YOU WERE MOVED TO THE OTHER TEAM" banner; ignored once the match is over.
- **Ghost peer reaping** — every in-match tick, a listed-but-silent, non-host peer with no fresh
  accepted-anim publish for `GHOST_SILENT_MS` (15 s) is a drop candidate; a listed mask older
  than 10 s is ignored, `t2r-ghost-peer-old.txt` opts out, and reaped slots are not re-flagged
  until they reappear.

All three are observation / decision only. Engine lobby writes, the winmm peer drop (through
`net::session::DropPeerForReaper`) and the 0x10 "send the swap block" flag are behind the
`kWriteLobby` / `kApplyGhostPeers` / `kRequestTeamSwap` constants (all false), so the ext stays
the behaviour owner and no toggle is flipped. The flag-0x04 late-join query is ported: four
tries 1.5 s apart in substates 4/5/6, the neutral `JipAsk(4, ...)` fields and the wave-byte
bit 1 / bit 2 answers (`net::jip::LateAnswer()` / `BackAnswer()` / `KitCarryDecision()`); the
kit-carry take / give half (upgrades, armour, purchasable, utilities, parts) stays in the ext.
Requeue (`0x20`) is ported (`net/online/requeue.*`), so the report sends that flag
while `t2r-no-requeue.txt` is absent.

**Requeue and the direct melee path (ported with honest gates).** `net/online/requeue.*` owns
the 0xBC / 0xBD ticket poll, the post-match arm and settle, the `to1/find-match-menu` push and
the WAITING FOR PLAYERS... label. `net/game/net-direct.*` owns the helper loopback socket and
the direct message / ping / pong wire, with the 800 ms dedupe ring hooked into the existing
event channel at `SendEventRaw` and `HandleState`. Both use the same `t2r-*.txt` sidecars as
the ext. Requeue's post-match screen gate is native now: `net/ui/postmatch-screens.*` samples
the menu stack for the clan13x scoreboard, clan-postmatch counter, clan-event screen, GEAR UP
navigation and the `g_mmBack` refused-search latch, and requeue's `PostMatchScreensDone()` is a
single call into it. The ext's `g_pm.pending` / `g_ev.pending` decisions and pre-push latches are
native via `net/online/clan-state.*` (the 0xE0/0xE1/0xE2/0xE4 RPC, `EventWanted` / `PmReady` and
the report retry); the 2013 CLAN page data (0xB6 ask / 0xB7 reply) is native via
`net/social/clan-page-*`; GEAR UP's `g_loState` transitions are native via `postmatch::NoteLoadout*`
and `NoteCountdownChoose`, and the `to1/gearup13` page itself is now owned by
`net/ui/gearup13.*` (single page, list + edit views); and both `g_mmBack` producers (party gate and Steam helper not
connected) are native via `net-gui2.cpp` / `net/online/steam-status.*`; requeue's own Steam-only
settle gate (ext `g_steamOnly && !SteamConnected()`) is native too. The mod now owns the
`to1/clan13x` scoreboard and the `to1/clan-postmatch` / `to1/clan-event` page lifecycle (push /
populate / input / pop) in `postmatch-screens.*`, behind `IS_PAGE_ON_STACK` guards so the ext's
earlier push is adopted rather than duplicated; only the five-tab `to1/clan13` page itself stays
ext-owned (observed through its stack edges). The scoreboard follows the ext's `g_pm.sb`
ordering (scoreboard first, supply counter after), with a 600 s watchdog and a native
`won` / `map` latch taken at match end. The 0xE2 wire report stays ext-owned too:
`net::clan::ArmPost()` arms the native page latch locally at match end, with no duplicate send. Net-direct's `Eligible` now mirrors the ext's
`NdTypeOk` exactly: the reserved melee opcodes (`0x6C`, `0x97..0x9A`, `0x9C`, plus PSYNC `0x4B`
and MV3 `0x9E` minus their PING / PONG) take the direct path too, so a ported client and an ext
client stay interoperable. This is a transport decision, independent of the now-live melee bridge.
Requeue's kick signal is now native (see below).

**Native kick timestamp / g_kickMs (ported).** `net/match/kick-state.*` owns the ext's
`g_kickMs`, `MsgIsKick` and `MsgIsMove`: the English / Polish kick prefixes and the team-move
prefix, and the tick stamp. The ext stamps it in `MsgHook` on the daemon's op 0x11 note; the
mod has no winmm message hook, so `notice::Apply` stamps it from the same kick text on the
kind-'p' notice line (daemon `kick_token` sends both). The stamp feeds the 120 s duplicate
check in `notice.c` (via `notice::Hooks::kickShownAt`, installed next to the friends13 hooks)
and `requeue::KickedSinceArm()` (the ext's `g_kickMs > g_rq.armed`). A removed AFK player needs
no separate path: `net/match/afk.*` already reports idle on the 0xE3 report and the daemon
returns the removal as this same kick text. Honest gates: the ext's winmm op 0x11 producer and the team-move rejoin (`g_moveMs` /
`move_rejoin_tick`) still stay in the ext; without the winmm hook the notice line is the only
producer the mod can see. The kicknote box itself is now native (`net/ui/kick-note.*` installs
`notice::Hooks::kickSet` and owns `to1/kick-notice`), so the kick text is consumed twice only at
that one seam: dedupe stamp plus page push. No
dedicated sidecar (the ext has none) -- the consumers keep `t2r-no-notice.txt` /
`t2r-no-requeue.txt`.

**Shared match-end latch (ported).** `net/match/match-liveness.*` is the native home of the
ext's `g_wasLive`: one once-per-frame read latched as `Live()` / `WasLive()` / `MatchOver()` /
`MatchEndHold()`. `engine/lobby.*` now supplies the exact ext signals — substate 6 at
`kNetCtx+0x2b80` and the `LobbyObj()+0x2ca4` end banner — readable through `engine::ptr`; the
mod's own match phase (in match / expired / scoreboard) is only the fallback when the engine
data is not up yet. The reads are observation-only (no lobby writes), so the ext still owns
the state. `player_status::MatchLive()` now reads this latch (instead of re-deriving the gate)
and AFK inherits the exact end banner. The tick runs first in `boot::FrameTick`, before
requeue (which arms on `MatchEndHold()`) and friends13 (which hides its panel / toasts during
the end sequence), so a single value is shared by all consumers.

**Post-match screen latches (ported).** `net/ui/postmatch-screens.*` is the native home of the
five ext bools that hold requeue's settle after a match, and now owns the push / populate /
input / pop lifecycle of three of their pages:

- **clan13x** — the post-match scoreboard page (`to1/clan13x`; ext `Cl13PostActive` / `g_c13x.post`).
  Native end to end: `BeginMatchOver()` latches `won` / `map` (`PostWon()` uses the native
  winner byte first, then our-POV lives; the map name is uppercased with a `MATCH` fallback),
  the section-5 asker supplies the player rows, and the pure `ScoreboardAdvance()` owns the
  ext's `g_pm.sb` phases (due → up → done) with a 600 s watchdog. The mod fills the header,
  section totals and player rows and reads CONTINUE / F / Esc / menu-back; an ext push is
  adopted behind `IS_PAGE_ON_STACK` rather than duplicated. The generated widget JSON / GUI pak
  is not in this checkout, so `anim-group.mst2.*` writes are inert until a private pak supplies
  the page.
- **clan-postmatch** — the supply-counter page (`to1/clan-postmatch`; ext `g_pm.pending`). Native
  end to end: the decision / latch via `net/online/clan-state.*` (`PmReady` + the 0xE2 retry),
  the local arm via `ArmPost()` at match end, and the page lifecycle in `postmatch-screens.*`.
  The 0xE2 send itself stays ext-owned while the ext is the bridge, to avoid a duplicate report.
- **clan event** — the announcement / result screen (`to1/clan-event`; ext `g_ev.pending`). Native
  end to end too: `EventWanted` on the 0xE1 state decides the offer (a played result first, then
  the announcement), `net/online/clan-state.*` latches it and `postmatch-screens.*` pushes and
  drives the page.
- **GEAR UP nav** — any loadout / picker page (`gearup13`, `loadout-menu`, `picker-skill` /
  `-primary` / `-secondary` / `-purchase`), the observable equivalent of ext `g_loState != LO_NONE`.
  `NoteLoadoutOpen` / `-Edit` / `-Applied` / `-Close` and `NoteCountdownChoose` now drive the
  native `g_loState` (phase 2 / countdown 100..130, back to LO_NONE on countdown end or Esc).
  With the ext absent, `net/ui/gearup13.*` replaces the stock loadout / picker flow with the
  single 2013 page (list + edit), owns the name box via `engine::text_input::Owner::GearUp`,
  saves the ext's loadout / name / skill sidecars, and restores the current loadout on a
  mid-match pick until the next spawn; `net-gui2` stands down for those pages.
- **g_mmBack** — a refused FIND MATCH holds the settle for three frames (ext `MmreqHook`), then
  the latch clears. Both producers are native: `net-gui2.cpp`'s party-gate branch and the Steam
  helper-not-connected branch (`net/online/steam-status.*`'s 1 s-cached
  `%TEMP%\t2r-steam-status.txt` gate). A styled `net::notify` toast replaces the daemon panel the
  ext relies on.

Each page latch is sampled once per frame from `MENU2::IS_PAGE_ON_STACK`; `ScreensDone()` is the
single aggregate requeue consumes in `PostMatchScreensDone()`, replacing the old `return true`
stub. The mod pushes / populates / reads input / pops `to1/clan13x`, `to1/clan-postmatch` and
`to1/clan-event` itself when it owns the latch, but always behind `IS_PAGE_ON_STACK` so an ext
push is adopted rather than duplicated; `to1/clan13` is natively owned by `net::clan::pageui`. `kPopOnMmBack == false`
because net-gui2 already pops the page it refuses (the mod shows the refusal as a toast and pops
immediately instead of queueing a player the helper cannot host). The native `g_pm.pending` /
`g_ev.pending` latches are closed by those same page
enter/exit edges (with a bounded watchdog if a page never appears), so a stuck latch cannot hold
requeue's settle after a clan match. The 2013 CLAN page data and frame decisions are native too:
`net/social/clan-page-core.hpp` is the pure port of `tools/ext/clan13.h` plus the frame / grid
constants, per-tab ask order, section-5 verification, backoff rules, awards, seen-sidecar fold and
row clipping; `net/social/clan-page-data.*` owns the 0xB6 ask / 0xB7 reply (bounded 64 KB, section
versions, `SetTab()`, snapshot getters and the read / write seen journal); `clan-state.hpp` supplies
the clamped `PostAskDay()` latch. `tests/clan_core_test.cpp` covers those pure rules and the
authoritative const / tab-switch checks pass. `BeginMatchOver()` is the native producer of the
scoreboard's `won` / `map` inputs. The five-tab `to1/clan13` widget push/render and pick-locked UI are native (`net::clan::pageui`);
JSON/widget layout is deferred (no `mod/widgets` / `mod/psarc` here, every widget write inert); the `to1/clan13x` glue is native but its widget
writes are inert without the private generated page.

**Clan card / perks / end screens (native owners, ported with honest gates).** The three sibling
2013 clan modules now have native owners beside the CLAN page data, each with a pure core
header and a standalone C++17 test, all yielding while `boot::ExtLoaded()` and writing no
toggle sidecar:

- `net/social/clancard.*` owns the corner card (ext `clancard.c`): pure core holds the `sc=`
  status tail, the spawn-moment gate, perk-pop wording and the 550 ms slide / 250 ms fade-in /
  3500 ms hold / 450 ms fade-out schedule. `Show()` keeps the ext return contract (`1` queued,
  `0` no widgets / toast fallback, `2` not a spawn moment); the owner resolves
  `perkPop.perkPopRow.*` from the loaded GUI pak and fails closed to the caller's toast when
  absent, and dedupes / caps the four-deep queue. The ESC `pauseStatus.pst0..3` rows re-assert
  every 3 s or on content change and hide when `chat::PauseOwns()` (the chat panel owns that
  slot when its widgets exist). Portraits are opt-in via `t2r-clan-portraits.txt`.
- `net/social/clanperk.*` owns clan-supply perks (ext `clanperk.c`): pure core holds the `pk=`
  tail parse, caps `{2,3,2,1,2}`, the 90 s grant gap, struggle reasons, item order
  medkit / clip / parts and the `31` / `32` report labels. Spawn grants fire at the end of
  `GiveLocalLoadout()` using `gameplay::purchase::ReserveCap()`; a native `TeamGap()` reads the
  lobby's pinned reinforcement counts. Own downs clear the streak / re-arm help, uses go
  through `net::clan::NotePerkUse()` so `Report()` appends labels exactly like ext, and
  bleed-out gets the 1.25x multiplier through the downed sink. Pops use `clancard::Show()`
  with toast / stinger fallback. `perkvoice.pcm` is absent (voice gate logs an honest skip);
  `NoteExhausted()` / `GearUpLine()` are public seams without an in-tree stamina / gear-up
  producer.
- `net/social/clanend.*` owns the end screens (ext `clanend.c`, side stage 10): pure core holds
  the section-7 roll parse (`E kind n more remembered won played` / `R name pid`), the entry
  gate, `CE_ART/CE_WAIT/CE_GO/CE_RANK/CE_DONE` phases, the 1.9 s / 2.6 s roll clock, rank / stat
  timings, stat wording and the ext `1` / `2` / `0` tick return. `net/ui/choose.*` hands the side
  stage over only when the finished clan matches and `anim-group.end` is in the loaded pak;
  `clanend` then owns the menu / mouse edges (choose returns before consuming them), asks
  section 7 through the shared 0xB6 slot and fills faces, strike reveals, subtitle, rank / tally
  text and the four stat rows. START A NEW CLAN crossfades back to the faction pick, BACK pops
  the page and READ THE JOURNAL pushes `to1/clan13` on its `T_JR` tab behind
  `IS_PAGE_ON_STACK`; a pushed journal keeps the finished phase. Animations are not skippable.
  The private stroke / dust tables and `clanend.pcm` are absent, so chalk pieces, dust and the
  music / bed voices are inert seams and the camera uses a documented depth spread — no fake
  assets are shipped.

All three owners are wired into `boot::FrameTick()` / `tick::Session()` and
`net::replication::ResetRuntime()`; their tick ordering keeps native authoritative last-writer
semantics without renumbering any wire opcode. Tests: `tests/clancard_core_test.cpp`,
`tests/clanperk_core_test.cpp` and `tests/clanend_core_test.cpp` all pass.

**Death screen (native-owned).** `net/ui/death-ui.*` is the native victim-POV death screen;
`tests/death_ui_core_test.cpp` exercises the pure core with no game headers. The core ports the
ext's exact timeline and tables: 83 ms delay + 70 ms cut, 33 SP tips (+ `MF_TIPS` fallbacks),
`KILLED BY` weapon/credit resolver (exact SID, `-supp` base fallback, static table), nine
smoothstep alpha tracks, ~120 ms pause factor, and death / respawn / final-black / match-over /
spectate-lift phases. `ResolveTiming` applies soft/instant sidecar modes, shiv-victim sting hold,
and paired-victim hold from native producers. Native glue writes baked `t2rDeath.*` widgets,
drives HUD-under-black via `engine/gui2-low.*`, reads tuning/opt-out sidecars through
`engine::flag`/`engine::exe_side`, plays sting through `net/ui/death-sting.hpp`
(`TO1_DEATH_STING_PCM`-guarded, no-op by default), and owns spectate presentation plus lobby
fields `+0x2c44..+0x2c54` through `engine::lobby::*`. Producers: `NoteDeath`/`NoteRespawn`/
`NoteSpectate`/`NoteEdge`/`NoteSpectateOptions` from `net-replication.cpp`, paired timing from
`net::anim::paired` + `gameplay::melee2013`, shiv sting timing from `net::audio::shivsting`.
`to1/death-banner` is hidden via `net-gui2::SetDeathBannerSuppressed()` (separate latch). Ext is
still loaded/ticked first with no toggle/wire change; native is authoritative last writer.
Remaining gates: private PCM sting data not compiled in by default; the death resolver's static
weapon table omits dynamic GEAR UP runtime rows (exact IDs, `-supp`, missing rows are covered).
GEAR UP's own page now reads those rows natively through VirtualQuery-checked live-table reads
with a static fallback (`net/ui/gearup13.*`).

**In-game FRIENDS / PARTY panel (ported with honest gates).** `net/social/friends-state.*` is the
pure JSON/state core (ext `friends13.h`): bounded 0xD9 reply parser, rows, badge, presence and
actions, now including the `recent` / `unread` / `chat` message tail, the message censor pass and
unread-aware badge (`tests/friends_state_core_test.cpp`). `net/social/friends13.*` is the feature:
0xD8/0xD9 async RPC + poll/action state machine, panel page / rows / text entry, friend-request +
party-invite cards (plain toasts when the widget defs or `t2r-no-friend-toast.txt` opt out),
P / pad button, lobby decorations, notice-c toast hooks, and the party ready / follow rule +
search gate. Private messages are native too: sub 13 `S_MSG` and sub 14 `S_CHAT` follow the ext's
reply -> action -> send -> thread -> pending/fetch/poll order with a 60 KB reply cap, a 200 ms
fetch delay, no dead-server latch, a bounded MESSAGES column (recent conversations first), a
12-line role-coloured thread, quick replies, key / pad prompts and a held-message unread count.
The message editor shares the one `engine::text_input::Begin(Owner::Friends)` gate with the
ADD-name field; chat installs no keyboard or settext hook of its own (the shared native pair only exists without ext). `OpenFromPause()` has the ext's
800 ms dedupe and opens straight to MESSAGES when unread exists. The gate is wired into
`net-gui2.cpp` just before `FindMatch` (a member's press toggles ready instead of searching) and
into requeue (`IsMember()` / `NoteAutoPush()`). The 2013 rank badge is now native for these rows:
`friends-state.*` holds the pure 0xBF table (name key / reply parser / lookup / rank13 helpers),
`rank-badge.*` owns the async 0xBF poll and `RankUi` widget drawing (2.5 s after a miss, 12 s
otherwise, only while a screen drew a badge in the last 15 s, 20 s retry after two unanswered
tries) and `SetRow` reserves the 120-unit badge width; MATCH FOUND team tabs / names use
`engine::lobby::RosterSorted` / `RosterName`. Build 191's role half is native too: the `:role`
column / role-clamped table, `rkb_role_of` / role-tinted icon + `<font color=...>` weeks text, a
scoped `nrim_tick` (`net/social/name-rim.*`) for the lead-dev pink lobby-row rim, and the own-badge
clan 0xE1 role through `DrawBadgeRole`. Click-to-nav is native as well: the ext's `FrScan` canvas
boxes hit-test the rows, MESSAGES tiles, chips and footer prompts through the native cursor canvas;
a row click only moves the focus (the engine's mouse-sourced menu-select is dropped for 8 frames,
as in the ext), and the hovered row gets the `Fill`/`SetRow` highlight. The exact `menu-*` pad
bindings and the card's per-widget keyframes (`frToast` leaves, 260/220 ms slide + fade, root
pivot) are native. Honest gates: the ext's pinned settext / keyboard hooks stay authoritative while it is loaded;
without it `net/ui/settext-hook.*` rewrites winmm's raw menu writes with the SEARCHING observer
first (`g_srchTab` / `g_srchName` / `g_srchLob` from `net/social/search-rows.*`) and
`engine::text_input` owns the one keyboard hook / raw-input gate. The full friends13 lobby
rows / tabs / names / rank badges / open seats / header / party marks are native (pure mappings
in `net/social/lobby-rows-core.hpp`), while lobby object writes remain in `engine::lobby`. MESSAGES
visuals depend on the generated `friends13_widgets.py` defs: absent in this pak, every
`anim-group.msg.*` write stays inert. No live A/B of the new panel or toasts is available locally.

**Shared settext / keyboard owners (ported hooks).** `net/ui/settext-hook.*` installs the ext's
two settext twins only when ext is absent: exact 12-/13-byte prologue and executable-region checks
at RVAs `0x64450` / `0xDE90`, SafetyHookInline detours with recursion guards, SEARCHING observer
first, then `0 LP` / requeue / lobby-header swaps and the locale pass. The HUD hook honours
`t2r-no-hud-settext-twin.txt`; the ext's hidden-twin banner swap stays with the scoreboard owner.
`engine/text-input.*` installs the gearup13 pair (dedicated-thread `WH_KEYBOARD_LL` with
`ToUnicodeEx`, bounded pending ring, eaten-key up tracking, 500 ms watchdog / 1500 ms stop and a
`GetRawInputData` IAT gate), falling back to the polled sampler when neither can be installed;
the native GEAR UP name box takes the single keyboard owner as `Owner::GearUp` and consumes its
paste / key ring while editing.
Both installs run after `NetTick()` settles `boot::ExtLoaded()` in `boot::FrameTick()`, and reset
with the session owners. Pure rules live in `net/ui/settext-core.hpp`,
`net/social/search-rows-core.hpp` and `net/social/lobby-rows-core.hpp` with standalone tests
(`settext_core_test`, `search_rows_core_test`, `lobby_rows_core_test`); hook ABI and pixels remain
unverified without a game build.

**Gap.** No binary / RE notes are available locally to verify the call-site scan or the pinned
RVA prologues against the actual `tlou-ii.exe`; this needs a live build to confirm. The dev-bot
and melee-pace / QTE consumers that *use* the virtual pad (`bot`, `melee_dodge`, the test
harnesses) are not ported — the pad API they would call is present and ready. JIP's roster /
team-swap / ghost-reap **cores** are native now but their engine writes / peer drops are gated
off; the late-join query's wire answers (`0x04`) are native now (kit-carry restoration is still
in the ext). The pinned lobby / peer-record RVA calls need a live exe to verify.

**Deliverable (done).** `src/engine/pad.hpp/.cpp` exposes the full virtual pad; call sites are
resolved by rel32 scan and hooked with safetyhook mid-hooks, not the ext's hardcoded RVAs / thunks.

**Gate (open).** A dev-injected press starts a real melee swing (the ext's acceptance test:
"engine reads 27") — needs the bot / melee-pace consumer, which remains unported.

---

## 7. Generated-data pipeline — partial

**Ext mechanism.** `tools/ext/GENERATED.md`: 84 game-derived headers after build 191 (was 78;
81 are referenced anywhere in the ext, 78 at this branch point) — audio PCM, animation carriers,
camera tracks, move tables, voice ids. Most generators are **private**; a handful are public
(`vox_lines.py`, `gen_vox_words.py`, `scar_draw_gen.py`, `achievements.py --ext-header`).
Build 191 adds six private rows (`ach_chime.h`, `choose_intro.h`, `choose_music.h`, `choose_vox.h`,
`revive_nr.h`, `sendoff_pcm.h`) plus `vintage_bolt_built.h` behind `__has_include`, and
`build_ext.py` now validates built headers with `check_built_headers()` (escape
`T2R_EXT_NO_BUILT_H=1`) and passes `T2R_SLOTS` as `-DT2R_MAX_PEERS`. The ext cannot build without
its generated headers; the mod must not gain that hard dependency.

**Mod today.** A working codegen convention already exists: `mod/cmake/gen-psarc-manifest.py`,
`gen-winmm-forwarders.py` wired via `add_custom_command` (`CMakeLists.txt:148-194`), plus
`mod/scripts/` (`make-xvag.py`, `add-text2-ciphers.py`, `ida-dump-func.py`, `patch-menu-music.py`).

**Gap.** The ext's generators are not wired into the mod build; and private generators block some
features outright.

**Deliverable.**
- A `mod/cmake/gen-*.py` convention + `add_custom_command` template for a data header, emitting into
  `${CMAKE_BINARY_DIR}/generated` (already on the include path).
- A **stub/guard strategy**: each data-driven port compiles without its data (`#ifdef T2R_DATA_<x>`),
  so features can land in order and the data follows when its generator is available.
- A row in `FEATURES.md`'s data table → "generator available (path)" / "private → blocked", so Phase 4
  ordering avoids blocked features.

**Gate.** One generated header (e.g. a PCM one via `make-xvag.py`) is produced by the build and
consumed by the Phase-1 PCM port.

---

## 8. Config, toggles, logging — cross-cutting

- **Toggles.** 1,636 distinct `t2r-*.txt` strings across 124 modules at this branch point; build
  191 adds ~186 new strings (`t2r-no-achievements.txt`, `t2r-no-bodyshield.txt`,
  `t2r-no-customize.txt`, `t2r-no-customize-look.txt`, `t2r-no-customize-stage.txt`,
  `t2r-no-private.txt`, `t2r-no-namerim.txt`, `t2r-no-netdiag.txt`, `t2r-no-level-cull.txt`,
  `t2r-no-sendoff.txt`, `t2r-no-dodge-tail.txt`, `t2r-no-pin-byst-windup.txt`,
  `t2r-pin-victim-keeps-weapon.txt`, `t2r-revive-2013.txt`, `t2r-dragon.txt`, `t2r-vintage-p1.txt`,
  …). Policy for Phase 1: classify each as (a) *release behaviour* → reproduced unconditionally,
  (b) *dev/debug* → dropped, (c) *tuning* → a mod config value. Do **not** port the file-probe
  mechanism or flip any ext gate for the build-191 ports. Mod already has compile-time
  `src/loader/config.hpp`; add a small runtime config surface only if a tuning knob needs to survive
  to release.
- **Logging.** Unify on `TO1_LOG` (`src/log.hpp`, compiled out in `TO1_RELEASE`). Each ported feature
  drops its ext `xlog` / `t2r-ext-boot.txt` trail and uses `TO1_LOG` with the same prefix (so the A/B
  grep still works).
- **Language selection.** `engine::locale` resolves the active language from `T2R_LANG` or a one-line
  `t2r-lang.txt` next to the exe (`en` / `pl` / `auto` / any registered code), re-read every 2 s.
  There is no toggle to port here: the existing sidecar names are kept for compatibility, and the
  0/1 Polish flag sent to the daemon (`friends13`, `notice`) still uses `IsPolish()`.
- **Hooks.** All new hooks go through safetyhook; the ext's `hookreg.h` overlap detection becomes the
  build-time/CI check (`tools/ext/tests/test_hook_overlap.py` is the reference).

**Deliverable.** A short "porting conventions" section in `PORTING.md` covering the toggle policy,
the `TO1_LOG` prefix convention, and the safetyhook rule.

---

## 9. Engine RVA calls and hooks — partial

**Ext mechanism.** Beyond the DC natives, the ext calls the shipped exe directly at pinned RVAs
(`*(exe + rva)(…)`) and, where it must change an engine decision, overwrites a code site with a
hand-built RWX trampoline (`bp_pick` over the 30-byte prop-pick prologue; `padinject.c` over the
`Joypad::Update` call sites). Everything is pinned to `tlou-ii.exe 1.6.10721`.

**Mod today.** `engine/transform.cpp` (`ProcessWorld`, RVA `0x133DB30`), `engine/pcm.cpp` (winmm
from System32 + the engine volume readers), `engine/backpack-prop.cpp` (the
`PlayerBackpackAnimCtrl` vtable / Enter-Leave RVAs), `engine/clipfx.cpp` (the `part-effect` anim
event fire path, RVA `0x1b04824`) and `engine/vfx.cpp` (particle spawn + compute-entry / retry)
already call pinned RVAs; the hook sites use
**safetyhook** (`net-patches.cpp`, `loader/boot.cpp`, `engine/pad.cpp`), each with a prologue check
that disables the hook when the bytes differ — i.e. on a game update.

**Ported with the backpack prop spawn.** The ext's `BpSpawnReal` runs the engine's own
`PlayerBackpackAnimCtrl::SpawnProp` (RVA `0xafd7f0`) on a *copy* of our controller (so `+0x118` is a
real `Player` and the vfuncs / parent link stay valid) with the puppet's locator; the ext answered
the art pick by trampolining the site at `0xafd9f6`. The mod keeps the RVA call but replaces the
trampoline with a **safetyhook mid-hook at the site's `cmp`** (RVA `0xafda06`, `kRvaPickCmp`): the
callback rewrites the `[rsp+0x198]` art slot, then the original `cmp` / `je` run unchanged
(0 → skip the spawn, non-zero → spawn). The 30-byte site prologue is verified before the hook is
installed. `BpSendMsg2` (`0x15734d0`) and the set-parent builder (`0x14cfc60`) are called by RVA,
both behind `engine::ptr::Readable` staleness guards.

**Ported with the weapon reparent / attach.** The ext reparents the slung weapons onto the bag at
the bag-off hand-off by hooking **12 call sites** (`bp_reparent_hook`, `fn_bp_reparent` at RVA
`0xafc740`) and **8 attach sites** (`bp_attach_hook`, `fn_bp_attach` at RVA `0x1cd2140`) with
hand-built trampolines. The mod instead safetyhook-inlines the **two engine function bodies**
themselves (the sites all call into them), so one hook covers every caller — a documented deviation.
A `g_attachBlend` gate selects the bag-off path; a `g_inAttach` re-entry guard passes the blend
path's own internal call to the instant attach through silently. `t2r-bp-weapons-body.txt` keeps the
weapons on the body (no reparent).

**Ported with the armour rig.** `engine/armor-rig.*` ports the skinned-armour tables + the typed
`look2` resolver (RVA `0x13578a0`, 15-byte prologue + the `look2` type sid) + the per-body apply
(`GvisSet` / `GvisRead` over the draw-control mesh instances). Its per-frame **driver**
(`feature_armor_visual`, the helmet / vest mask from the armour points) is not ported — no armour
feature exists in the mod — so the own-side rig stays unprobed and `backpack-prop`'s rig branch is
inert. The **ps57** put-away-refusal recovery (`CurrentWeapon` + the refusal-frame registry) is
ported too; its producer (`g_bp57RefuseF`, the unported holster fix) is honestly gated, so the
recovery is faithful but inert until that lands.

**Ported with the own-side poll.** The SP backpack stop is native: while our menu is open in a
live match, up, and the bag is active (or still inside the 1.2 s stow / intro window, or
`t2r-bp-hold-old.txt` is present), `player-disable-move-stick` / `-jump` / `-roll` run every
frame; closing the menu hands the stick straight back. `t2r-bp-menu-move.txt` restores the old
MP behaviour. The ext's speed log is replaced by the menu state (the mod has no momentum reader)
and the downed gate reads the native downed core like every other consumer.

**Gap.** No pattern resolution (the RVAs are pinned); no shared helper for "call an exe RVA" (every
caller does its own `GetModuleHandleW` + cast). A game update silently disables the prologue-checked
hooks and mis-calls the unchecked RVA calls.

**Deliverable.** A small `engine/exe.hpp` (raw-call helper, distinct from `engine/exe_side.hpp`,
which is sidecar-file only): `exe::Base()`, `exe::Call<Ret>(rva, args…)` and a prologue-checked
`exe::HookMid(rva, bytes, fn)`. Migrate the raw call sites onto it.

**Gate.** The backpack prop spawn works on a ported client (the animated TAB prop appears) and the
ext's `bp_pick` trampoline can be dropped.

---

## 10. Melee reliability / state-machine cores (ported, gated)

Beyond the enabling mechanisms above, this batch ports the **logic cores** of the melee
reliability / state-machine features. Each is a pure module behind a `Sink` / callback bridge, so
it is inert until a caller supplies the engine / transport producers. That is deliberate: the ext
stays the bridge and no cutover toggle is flipped. The exact ext wire IDs are reserved in
`net-protocol.hpp` so a ported client can coexist on the wire (`NEVT_HIT_REL 0x6C`,
`NEVT_DODGE_* 0x97..0x99`, `NEVT_HITREACT2 0x9A`, `NEVT_MEX 0x9C`, `NEVT_MV3 0x9E`,
`NEVT_PSYNC 0x4B`, `NEVT_ARMOR_HIT 0x4A`).

- **Reliable one-shot hits** — `net/match/hit-rel.*` (ext `t2r-ext.c` hitrel section). Per-destination
  sequence, capability latch, `{0,60,150,300,450,600}` ms retransmits, ACKs, a 64-entry aged dedupe
  ring, slot cleanup and stats. Wire `[u8 op][u16 seq][u8 victim][payload]`, ops 0 hello / 1 hit /
  2 armour / 3 molotov / 4 ACK. Gate: transport send/recv and the type-3 / armour-hit producers stay
  in the ext until the relay bridge is ported.
- **Melee dodge** — `gameplay/melee-dodge.*`. Streak windows `480/260/180/130` ms, `380` ms reaction,
  `1000` ms hard cap, `260` ms i-frames, two charges with `2500/1500` ms cooldowns, swing tracking
  and press / dodged verdicts. Also the ported window narrowing: melee-tell `WinMs/ReactMs`, the
  `MexWindowEnd` / `MduWindowEnd` overrides, the pure `GeometryOk` (3.6 m / ~40 deg, loose
  4.4 m / 0.5, 1.3 m height, 450 ms turn grace) and the late-press hold (`g_mdh`, grace
  `round(oneway + playout)` clamped **40..90 ms** -- the ext's current code, not its older 60..180
  comment) with held-blow replay. Gate: pad injection is available (`engine/pad.*`) but the swing /
  contact / animation / prompt producers, the peer pose feed and the relay wire are not wired to it
  yet; the bridge supplies the exchange / duel window callbacks, not the geometry callback.
- **Melee tell** — `gameplay/melee-tell.*`. Pure timing core: contact at the tell (320 ms default,
  `200..500` range), x1.0..x1.25 windup speed-up, the 0.5 EMA contact estimate per weapon class and
  `WinMs = tell + 120` / `ReactMs = tell` (0 when opted out or melee v2). The audio / clip cue half
  stays gated; the host supplies the ext's file-toggle state through the setters.
- **Melee duel fair window** — `gameplay/melee-duel.*`. Pure duel window (`MduWindowEnd`: contact
  cap, 400 ms swing-match tolerance) and next-press fairness floor (`VicExitMs` 650 ms / rate 1.12,
  `VicLead` 54 - 2*oneway + 2*oneway + 10, +40 slack, capped at base + 60 ms / 900). The duel clip
  / -hit pair / psync / wire producers are not ported, so the core stays inactive until fed.
- **Hit reactions** — `gameplay/melee-hit-react.*`. `MHR_CUT_MS {360,440,520}` strength rule, the
  `MSG_HITREACT2` decode / flags / validation `[150,600]`, victim graze / replace / cut, attacker
  lock cap `480` ms + `900` ms confirm, and the 50 ms predicted puppet reaction. Gate: the SP clip
  table (`melee_hitreact_rm.h`, private), body pin / animation, pain VO, punch / blade FX and the
  busy / duel / downed gates stay behind `HitReactSink.PickClip` / effects.
- **Melee exchange** — `gameplay/melee-exchange.*`. Tune `{440,520,60}`, Lat / Vis / Tc math,
  `MSG_MEX` START / ACK / RES / END decode + build, role / beat state machine, shared-clock windows,
  verdicts, contact hold, combo / cooldown bookkeeping. Gate: press injection, the engine swing,
  contact replay, dcounter, seq / qte and the camera stay behind `MexSink`.
- **Melee v3** — `gameplay/mv3/`. The shared contract (`types.hpp`), the generated move table +
  deterministic integer sim (`sim.cpp`), and the engine-free bubble / rollback / wire core
  (`net-core.hpp`, header-only via `Mv3nIo`). Ported verbatim with the ext's pinned names because
  they are the shared spec / generated-data contract; only the namespace changed. Gate: pads,
  animation / root motion, FX, camera and the engine `Mv3nIo` bridge are not supplied, so the sim
  and netcore compile but never run in the mod yet. Asset / move-table parity cannot be verified
  without the game binary.

**Integration seams (landed, live).** `net/match/melee-bridge.*` is the single place that
installs one sink per core and fans out the frame tick (`boot::FrameTick`), the reserved `NEVT_*`
receive cases (`net-replication::HandleNetEvent`) and the session reset
(`net-replication::ResetRuntime`). With `melee_bridge::kEnabled == true` the sinks use the real
clock / slots / per-peer `PingMs()` and send the exact reserved opcodes over
`net::session::SendEventRaw`: hitrel's reliable `0x6C` (with the plain `NEVT_TAKE_DAMAGE` /
`NEVT_ARMOR_HIT` fallbacks), the dodge `0x97` / `0x98` / `0x99` messages, hitreact's `0x9A` and
the exchange's `0x9C`. Reliable hits re-enter `HandleNetEvent(NEVT_TAKE_DAMAGE)` so the normal
damage bookkeeping / stings / music inputs / lethal claim / `FireAttack` all run once. Local
producers are wired into the existing hooks: `ReportLocalHitOnPuppet` routes through hitrel and
arms `OnBlowDealt`, `hk_TryAttack` announces `0x97`, `NEVT_PLAYER_MELEE_ATTACK` feeds
`melee_dodge::NoteSwing`, `NEVT_TAKE_DAMAGE` feeds `OnBlowTaken`, and the bridge's `Tick()` feeds
the local dodge press edge from the raw dodge pad bit. Reaction clips / pain VO on the receive
side animate / say on the sender's puppet by sid. Still gated (no native producer): the private
hit-react clip table (`PickClip`), punch-at-joint / blade FX confirmation, the QTE system, the
exchange's engine-held contact replay, MV3's `Mv3nIo` + glue, and PSYNC's wire core — those sinks
return conservative defaults. The ext copy still owns those effects; no ext cutover and no
`t2r-*.txt` toggle was flipped.

---

## 11. Downed state core (ported, native)

`net/match/downed-state.{hpp,cpp}` ports the core 2013 downed behaviour from `t2r-ext.c`
(`feature_downed`, the `DownedSet` / `RevivedRecv` / `RvSet` / `RvProg` helpers and the
`MSG_DOWNED` / `MSG_REVIVE` peer handlers). It owns only what can be reasoned about without
the engine:

- **State and wire** — down / dying / up, the send epoch (`++` on every transition), the downer
  slot (0xFE = revived, not a death), and the exact ext wire layouts: `MSG_DOWNED` 6 bytes
  `[state][downer][knockDir+1][supine/dieDir+1][bleed+0.5][epoch]` and `MSG_REVIVE` 1 byte
  `[target]` (the revived slot, sent by the reviver), reserved as `NEVT_DOWNED 0x43` /
  `NEVT_REVIVE 0x44`, plus `NEVT_REACH 0x47`
  `[downed][on][secs x10][pair]`.
- **Pool and hit rules** — 50 hp downed pool (Fortitude II bonus via `DownHpMul`), 1 s down
  protection that ignores ordinary damage but never the 1e6 execution marker, and hits while
  downed shortening the remaining bleed-out by `damage / pool x base seconds` (floored at
  0.1 s and never landing sooner than 1 s after the hit).
- **Bleed-out clock** — real milliseconds (not frames), mode base 15 s / 7 s, the 2013
  per-revive cut (`1 - min(revives x .25, .5)`) or the legacy per-down table, multiplier from
  Fortitude / Heavy Hands, pause accumulation while a teammate revives, 1 s resends, and the
  3 x 300 ms repeats of the single-shot "up" message. `BleedFraction()` is the same clock the
  ext's HUD bar and downed music read.
- **Revive aggregation** — every attached `[target][reviver]` hold contributes
  `elapsed x rate / time`; rates 1 / 0.6 / 0.4 (configurable for `t2r-revive-corate.txt`),
  0.4 for the fourth and later, first-attached rank books the completion, lost "stop" expires
  after `2 x (secs + 4) s`, and a local reviver times out at `secs + 3 s`.
- **Peer tracking** — epoch-based reorder guard (10 s window), resend suppression, stale
  "downed" after our own `MSG_REVIVE`, and per-slot bleed / fall direction / supine / death
  direction for the (gated) visual consumers.

**Integration seam (landed, native).** `net/match/downed-bridge.*` is the owner when t2r-ext.dll
is absent: it installs real wire / damage-decision / health-pool / kill-feed sinks and fans out
the frame tick (`boot::FrameTick`), the reserved `NEVT_DOWNED` / `NEVT_REVIVE` / `NEVT_REACH`
receive cases (`net-replication::HandleNetEvent`) and the session reset
(`net-replication::ResetRuntime`). Local damage is routed through `DamageDecision()` /
`NoteLocalDamage()` into the down pool, the down row is mirrored to the kill feed, the reviver
produces `NEVT_REACH` from the shared E / interact edge, and death-UI keeps its own `NoteEdge()`
authority. Every producer, send and engine effect no-ops while the ext is loaded, so the ext
keeps its own state / wire and no ext cutover is flipped. `downed_bridge::kEnabled` is **true**.
The remaining unported consumers: fall / get-up animations, supine detection, camera, HUD bar,
puppet handling, gore / hitbox, skills and awards. The PCM audio modules
`downed_music.c` / `downed_vox.c` are separate inventory rows and stay unported.
`player_status::LocalDowned` / `PuppetDowned` now read this core instead of hard-false stubs,
so every existing consumer follows the live down state.

**Dying distinction (ported, producer gated).** The ext's other down-state latches are carried
in the same core: `g_downDying` (a lethal hit / bleed-out while down, set before the wire goes
to state 0) and `g_uc4DyingUntil` (the UC4 death-clip frame window). `SetLocalDying()` /
`SetDyingUntilFrame()` feed them, a fresh down clears them and a revive ends them, and
`LocalState()` / `PuppetDownState()` answer the exact `bloodbuild.c` distinction: 0 up, 1 down
(crawling), 2 dying. `bloodbuild.cpp` now reads those accessors instead of hard-coding `1` for
a downed body. `death-react` now owns the standing lethal-hit / directional death-clip path
(`0x72`) and only hands death back to the engine when its clip fails or is released; it does not
set `SetLocalDying()`. The paired gates that withhold the engine Death anim, the two clear-alls,
a puppet's lethal HP and its dead query are now native (`net/match/paired-hooks.{hpp,cpp}`, five
`create_inline` hooks at the pinned base functions), so the local latch stays clear and the answer
is 1 while down — the wire already carries 2 for a peer whenever the downed bridge feeds
`NEVT_DOWNED`.

---

## 12. Build 191 — new ext work and rework of ported features

`main` gained 19 direct ext modules (+3 nested in `customize.c`) after this branch point. FEATURES.md
has one row per file; the mechanism-level split is:

- **UI / pages (§3):** `nrui` (shared tab frame), `mfnr`, `lbnr`, `customize` +
  `customize_challenges` / `customize_compose` / `customize_stage`, `achieve_ui`, `pmunlock`,
  `fac13ui`, `choose`, `namerim`, `sendoff` — most wait on the widget tree/transform layer and
  `mod/widgets/` defs. Native core+owner implementations are now wired for `achieve_ui`, `choose`,
  `customize`, and `customize_challenges` (ExtLoaded yield, generated `anim-group.*` paths,
  atomic `t2r-customize.txt` save, `NEVT_CUSTOM_LOOK` send and native sfx; camera/mixer/mannequin/
  compose/GUI-asset seams remain inert; no live A/B). `customize_compose` additionally needs the
  composed `look2` / `cz_body_*` consumer — the opcode 0x59 body is already reserved and sent by
  the two owners. `namerim` and the new rank `role` / `nrim_tick` belong to the already-ported
  `rank-badge.*` seam.
- **Audio (§4):** `vintage` (with `vintage_bolt_built.h`), `voxchar`, plus the new private cue tables
  `ach_chime` / `choose_vox` / `choose_music` / `revive_nr` / `sendoff_pcm`.
- **Gameplay / net:** `achieve` (daemon 0xA9 report / 0xAA table, `ach_live.h`), `privlobby`
  (0xF8/0xF9, `pm_*` rules), `dragon2013` (`MSG_DRAGON 0xB7`, now native via `net/match/dragon2013.*` with burn ticks entering through `hit-rel.cpp`), `bodyshield` (pure rules in
  `bodyshield.h`, escape QTE / mash meter on the pad API), `levelcull` / `ldcwatch` / `netdiag`
  (diagnostics).
- **Deleted dead layer:** `t2r-engine.c/.h/-symbols.def` — no publisher existed, main uses
  `VMA()` / `dc_call(fnv64(...))` / `hookreg.h`. Nothing to port or preserve.

**Rework of features already ported here** (their FEATURES.md rows carry `build 191:` notes):
`friends13` (No Return redesign + toast kinds), `rankbadge` (roles), `backpack` (only the
`bp_look_prop` → `cz_bag_look_sid` hook in `t2r-ext.c`, not the module body — the hook **is** ported
as the inert `engine::backpack_prop` composed-bag seam; its `customize_compose` producer is not),
`ctxdown`
(pin-victim weapon hiding, knife / female counters), `paired` (bodyshield / `revive_nr` /
duel-tail hooks), `revive2013` (kneel help-up), `clan13` (No Return frame), `gearup13`
(scroll / classes, Flamethrower off sale), `modepick` (private row), `sbteam` (stat columns),
`clancard` (pause layout), `clanend` (choose music), `melee_duel` (LOS gate),
`melee_duel_pin` (bystander windup), `melee_duel_sptl` (dodge tail), `melee_dodge` (ps56 counter
window / `ach_dodge`), `melee_pullout` (fail-kill / downed / abort toggles). `loc_pl.h` was
regenerated (`12-customize` / `13-achievements`, restored unsourced lines, Spanish melee skills):
`engine/loc_table_pl.hpp` must be regenerated from main's table to stay in sync. `afk`, `requeue`,
`notice`, `netdirect`, `loc`, `padinject` and `glass` have **no** substantive build-191 change —
their raw-diff rows are comment/casing reversions only.

Honest gate: none of the above is a cutover. No ext toggle was flipped, no ext wire ID was
renumbered, and every new producer stays with the ext until its native counterpart lands.

---

## 13. Remote-puppet playout — netsmooth ported, live cutover

**Ext behaviour (build 191 reference).** `tools/ext/netsmooth.c` wraps winmm's remote-puppet
placement with a per-slot jitter buffer. Each msg-5 state (pos `peer+0x68`, quat `+0x74`) is
stamped with the sender time carried by the msg-7 AnimCmd list of the same sequence. A 4 s
least-delay offset (`oref`) and a jitter peak (`jpk`) drive a playout clock
`R = now + oref - delay`; the puppet is lerped/slerped between samples bracketing `R`, with
capped extrapolation, smooth error correction, a 100 ms handover from winmm's own placement,
and a 10 s `net stats:` line.

**Native port.** `net/game/net-smooth.hpp/.cpp` is an engine-free, single-threaded port of that
core: 8 slots (`0..7`, slot 0 = host, matching ext `T2R_MAX_PEERS`), a 64-sample ring, the
32-entry msg-7 pairing ring, sender-clock rebase + 15.625 ms dequantisation (least squares
through 24 pairs), jitter/loss EWMAs, the adaptive delay + stable `dcur`, the `R` clock,
bracketing interpolation, `NsVel` extrapolation with capped angular rate, the E/hold-Q error
correction and stutter metrics. It uses the caller's double-ms timeline; no engine headers,
no wire changes, no ext toggle read.

`net/game/net-smooth-bridge.hpp/.cpp` supplies `engine::frame::NowMs()` as that timeline,
`NetPlayer::PingMs()/2` as the ext `PsyncOneway` prediction lead, the 10 s `[NETSMOOTH]` log
(ext's line 2104), and the live apply. Feeds are in `net-session.cpp`: `OnState` right after
`PushState()` in `HandleState`, `OnAnim` after the `sendMs` decode in `HandleAnimCmd` (native
State and AnimCmd share `g_myStateSeq`, so the ext's msg-5/msg-7 pairing is preserved).
`net-replication.cpp::ApplyRemote()` now writes the smoothed transform to
`LOCATOR::SET_OBJECT_LOCATOR`; the previous native extrapolation is retained only as the
fallback while the ring is unprimed / a sender clock changes. `replication::Tick()` rolls the
stats window and `ResetRuntime()` clears all slots.

**Native seams (build 202, `5c1f540`).** The reference's winmm hook sites are unnecessary
here because this tree owns both ends of the path. `net-session.cpp::SendPhase()` calls
`NsSendGate()` once per frame and skips the State + AnimCmd pair when it returns 0 (default
every frame; `t2r-net-sendcap.txt` is re-read every 5 s), and
`anim-rx.cpp::UpdatePlayClock()` calls `NsClockSrc()` so a primed slot uses the netsmooth
replay target instead of the local 25 ms target. The msg-5 apply / msg-7 recv hooks and fixed
VAs (`+0x68/+0x74/+0xc5`, time ring `+0x2820/38/3c`, reset bit `+0x77e4`, anim clock
`+0x74c8`) have no native equivalent because there is no winmm layout to patch.

**Out of scope (no native equivalent, need a live exe):** relay dedup / host-bw LOD, the five
root-vec4 interpolation (not present in `PlayerNetState`) and the dev netsim.

**Verification.** `mod/tests/netsmooth_core_test.cpp` is a standalone C++17 harness (feeds +
sampling, pairing, teleport detection, dequantisation, sender-clock rebase, msg-7 loss,
handover blend, unprimed fallback) that passes here; the bridge compiles syntax-only. There is no game build here, so the live A/B against the ext and the
`[NETSMOOTH]` vs `net stats:` comparison are still outstanding; the fallback is not an enable
gate, and no ext toggle or wire ID was touched.

---

## 14. Build 199 / 200 / 201 — new ext work and rework of ported features

`main` gained 2 direct ext modules after §12. FEATURES.md has the per-file rows; the
mechanism-level split is:

- **UI / typing (§3, §6, §8):** `chat.c` owns four line stores (MATCH / TEAM / PARTY in the HUD
  and ESC menu, PARTY on the MP / FIND MATCH menus, plus the build-201 LOBBY tab while searching),
  a typing line that eats every key while open and answers held keys as up afterwards, and
  `tools/features/chat_widgets.py` (`T2R_CHAT` HUD group at depth 40 above the death, end and
  intro screens — a native port must not hide behind the death UI's black). `friends13.c` gains a
  MESSAGES list / thread / quick replies / typing editor and moves its strip above the LOBBY box.
  The LOBBY tab's gate is requeue's persistent-lobby latch (`net::requeue::TicketHeld()`, the
  0xBD `rqb` / `rqp` counters); own-name
  role colour reads the build-201 0xE1 clan `ro` (`net::clan::OwnRole()`), others the 0xBF table
  — shared native seams, no second lobby / role state.
- **Pure cores (§1, §6):** `chat.h` (UTF-8 clean, slur filter, packet build / parse, party reply
  reader) and `padact.h` (`padact_note` / `padact_answer` — any joypad, not just the command-reader's
  learned pad, plus Steam Input answer flips). `afk.c` consumes `padact.h`; that behaviour is now
  ported into `engine/pad-act.hpp` / `engine/pad.cpp` and consumed by the existing
  `net/match/afk.cpp` Tick — no second AFK detection path. The chat pure core is ported into
  `net/chat/chat-core.hpp` (with `net/chat/chat.cpp` for the panels and wire paths). Offline tests:
  `tests/chat_test.c`, `tests/padact_test.c` (native equivalents: `mod/tests/chat_core_test.cpp`,
  `mod/tests/padact_core_test.cpp` — both pass). The build-201 requeue parser /
  countdown is the pure `net/online/requeue-core.hpp` with `mod/tests/requeue_core_test.cpp`.
- **Net / daemon (§2, §7):** `MSG_CHAT 0xC7` (version / channel / seq / byte length / UTF-8, three
  sends at 0 / 150 / 450 ms, seq dedupe), `0xD8` subs `15..19` plus sub `14` `S_CHAT`, `S_PSAY` /
  `S_PCHAT`, the `0xBC` sub `0` / `0xBD` reply fields `rq` / `rqw` / `rqs` / `rqb` / `rqp` and
  `0xBC` sub `3` window-close notice, `MSG_BACKPACK`'s trailing stance byte (now sent / read
  natively by `net/match/backpack.*` with a 12-byte legacy fallback), `MSG_EXPBOW_BURST`
  byte 12 (Launcher), the `0xCA` msg-7 loss trailer and `0xA1` to `0xA3` install check. The requeue
  reply fields and sub-3 notice are now read / sent natively by `net/online/requeue.*`; the rest
  are ext wire facts to document, not slots to renumber here.
- **Gameplay / diagnostics:** `loadheap.c` (level + PSO heap pages, peaks, render-buffer sizes),
  stance-aware `backpack.c` (now native via `net/match/backpack-core.hpp` + `backpack.*`, with
  stance-keyed track rows and gated `bp_track.h` seeds), instant Scavenger II+ satchel booking in
  `itemspots.c`, Launcher
  blast / stun handling in `expbow2013.c` / `explosives2013.c` (now native with separate
   Launcher / Bow rings and the byte-exact 0x7B / 0x93 wires), lockbox stage toasts + PCM stingers
  in `interrogation.c` (`lb_sting.h`) and the marker ring rule in `interrogation_hud.c`,
  `netdiag.c`'s internet-check redirect, packet-loss text in `kicknote.c`, the `CZ_SUP_MAX` 512 /
  sender-name outfit cache in `customize_compose.c`, and `requeue.c`'s persistent lobby plus
  `WH_CALLWNDPROC` close-watch (both now native in `net/online/requeue.*`: `rqb` / `rqp` counters,
  local `rqs` countdown and one thread-local close hook). `t2r-ext.c` adds typed-key isolation, respawn defer, NPC-die hold,
  downer drop / satchel toggles and Launcher / Vintage integration.
- **Generated data / log:** seven new private rows (`clanend_data.h`, `clanend_pcm.h`,
  `clanend_seg.h`, `lb_sting.h`, `loadseq.h`, `melee_pose0.h`, `vox_pick.h`); regenerated
  `loc_pl.h`. Eleven new toggles (`t2r-no-chat.txt`, `t2r-int-ring-active-only.txt`,
  `t2r-music-no-lockbox.txt`, `t2r-no-lb-stings.txt`, `t2r-no-inet-redirect.txt`,
  `t2r-scav-satchel-old.txt`, `t2r-dev-end-soon.txt`, `t2r-no-downer-drop.txt`,
  `t2r-no-downer-satchel.txt`, `t2r-no-npcdie-hold.txt`, `t2r-no-respawn-defer.txt`) are read by
  the ext; none is flipped in this branch.

**Four more ext modules are now fully native** (no ext-owned residual on these surfaces):

- **Kick notice (`kicknote.c`)** — `net/ui/kick-note.cpp/.hpp` owns the `to1/kick-notice` MP-menu
  page: admin / AFK / ping / build-201 packet-loss text from the existing notice 0xBB producer is
  parsed by the pure `net/ui/kick-note-core.hpp` (EN + PL, 4 new `loc_table_pl.hpp` rows), with
  the ext's 800/250/1500 ms, 3-push and 120 s dedupe gates. `notice::Hooks::kickSet` is installed
  by `kick_note::InstallNoticeHooks()` in `boot.cpp`, so the server toast yields to the box.
- **Icon kill feed (`killfeed.c`)** — `net/ui/kill-feed-icons.cpp/.hpp` owns five hud-root icon
  rows; `net/ui/kill-feed-core.hpp` is the pure queue / row / timing core. `net-replication.cpp`
  produces kill / down / revive rows and dispatches the reserved `NEVT_KFWEAPON 0x94` peer weapon
  answer (payload validated in `OnPeerWeapon`); the mod's own debug-draw text feed is simply not
  emitted while icons are live — no winmm hook, no VA detour. `t2r-old-killfeed.txt` keeps the
  older text feed. `net-protocol.hpp` stays the single wire registry; `NEVT_CHAT 0xC7` and the
  daemon 0xD8 subs 14..19 are unchanged.
- **Launch notice (`launchnote.c`)** — `net/ui/launch-notice.cpp/.hpp` owns the once-per-run
  `to1/launch-notice` page under the TWELVE WEEKS title; the v1 `t2r-notice.txt` latch, 10 s read
  clock, 4 s hand-off hold and 3-push gate are in `net/ui/launch-notice-core.hpp` with a standalone
  `mod/tests/launch_notice_core_test.cpp`.
- **Entry sequence (`loadseq.c`)** — `menu/loadseq.cpp/.hpp` owns the black / title / thin bar /
  outro connecting-page sequence with the build-201 timings; `menu/loadseq-core.hpp` holds the
  pure smootherstep / monotonic-fill / mute-ramp math, `menu/loadseq-sting.hpp` is the
  `TO1_LOADSEQ_STING_PCM`-guarded sink (silent without the private data header), and
  `engine/pcm.cpp/.hpp` gained `PlayRaw()` / `SetSessionVolume()` for it. The port-201 extra
  pick-reload sequence is intentionally not included.

All four share one hook-free `engine::menu_input::BeginFrame()` sampler (no second keyboard hook,
no new AFK path, no second settext hook), yield while the legacy `t2r-ext.dll` is actually loaded
(`boot::ExtLoaded()`), are ticked from `boot.cpp` after `NetTick()` and reset from
`net-replication.cpp::ResetRuntime()`. Native death UI / escscore authority and the existing
netsmooth exclusions are untouched. Widget definitions live in `tools/features/*_widgets.py`
outside this repo, so page / icon writes stay inert until a GUI pak carries them; there is no
local game build or newer daemon for a live A/B. Standalone C++17 tests pass for all four pure
cores (`kick_note_core_test`, `launch_notice_core_test`, `kill_feed_core_test`,
`loadseq_core_test`), alongside the earlier requeue / chat / clan / padact harnesses.

**Three more ext modules are now native** (same gates, no ext-owned residual on these surfaces):

- **SP key prompt animation (`prompt_anim.c`)** — `net/ui/prompt-anim.cpp/.hpp` owns the two self-drawn prompt slots through `net/ui/prompt-anim-core.hpp`: 0.12 s key grow, grey-to-white letter, 0.1 s fade-out, 1.5x contracting wait ring, 0.18 s mash flash, clockwise hold fill and the ext's two-frame slot lifetime. Drawing uses the mod's own `DebugDrawCommon` text path; the E/Y letter and mash edge come from the already-shared `engine::window` / `engine::pad` samplers, so there is no winmm hook, VA detour or second keyboard hook. `prompt_anim::Show()` is now fed by `net/ui/prompt-producer.cpp/.hpp`, which reads only native state: slot 0 follows the live melee-dodge window (`gameplay::melee_dodge::Window` / `WindowEnd`, anchored on the peer puppet via `prompt_anim::Project()`) with the ext's capped elapsed-share fill — the native core has no separate lead-in, so the ring contracts onto the key as the dodge deadline arrives; slot 1 follows the nearest openable supply box inside the 1.5 m interact reach and stays behind the existing `t2r-wp-selfdraw.txt` opt-in because the engine's own interactable prompt is still the default. The four dedicated label writers are now ported in `net/ui/prompt-label-core.hpp`: pullout's `...wait` / `ESCAPE!` / `Too early` / `Too late` (600 ms lead, 400 ms window, 1200 ms linger), duel-pin's ring / `ESCAPE!` / 150 ms `Too late` (fed by the live melee-exchange defender window through the same dodge window), gift's `Give gift` / `Can't carry more` with the ext's 1.5 x 1.2 m reach and cached LOS (unknown / stale peer stock is an optimistic `Give gift`; only a fresh full mask is grey), and revive's idle / 0..1 hold from the ported `RvProg`. `prompt_anim::PressEdge()` reuses the one shared pad / key edge for early-press burn; the regular slot falls back to slot 0 when `t2r-wp-selfdraw.txt` is absent because there is no engine-widget writer here. Pullout facts now arrive from the native family-5 bridge (`NotePullout`), gift / stock-room facts from the native gift bridge (`NoteGiftCarried` / `SetGiftPeerRoom`), and revive from the native downed bridge's `RvProg`; each feed still yields while t2r-ext.dll is loaded, so no state is guessed. No new hook, detour, wire opcode or toggle. `t2r-prompt-anim-old.txt` keeps old texts; both sidecar files are read-only.
- **Radar supply boxes (`radar_box.c`)** — `net/ui/radar-box.cpp/.hpp` + `net/ui/radar-box-core.hpp` drive 12 pooled `t2rRbx*` crates, optional `t2rRbxU/D` floor arrows and 60 `t2rRbxA/G` rim arcs from the mod's own `DrawRadar()` centres (`kill-feed.cpp` still feeds `FeedBlip()` and now draws its own glyph disc / box dot alongside the crates). The ext's 3x pivot, 60-unit clamp, page-with-hud-root fallback (including its 300-frame race window) and fade rule are preserved; no blip detour or winmm disc VA patch is used. Box floor state is now native: a port of `tools/ext/nrbox.c`'s `NrboxFloorUpdate` (2.0 m to enter another floor, 1.85 m to leave, from box Y minus our feet Y), keyed by box SID so the distance-sorted box list cannot mix states. `t2rRbxU/D` show the grey above/below crate and pinned boxes choose the white (`t2rRbxA`) or grey (`t2rRbxG`) rim-arc bank from that floor; the read-only `t2r-old-radar-box.txt`, `t2r-radar-box-race-old.txt` and `t2r-no-box-floor.txt` opt-outs are honoured and no toggle is flipped.
- **Scoreboard team bands (`sbteam.c`)** — `net/ui/sbteam.cpp/.hpp` + `net/ui/sbteam-core.hpp` show `sbBlue` / `sbRed` in place of the two stock bands on both the ESC and end-of-match scoreboards. The ext's 474-unit physical block swap is now applied natively: `net-gui2.cpp::RefreshScoreboard()` fills by roster team (Seraphites 0 / WLF 1) and `SbtMove` reads back each block member's pivot before writing the absolute place on a change, new page instance, or 2 s cadence, so our team still ends on top and the place-coloured bands stay fixed. No sbteam-specific settext hook (the shared setter dispatcher serves search-rows' observer), and `t2r-no-sbteam.txt` is only read. An old GUI pak without the bands keeps the stock band colours; the pivot swap still applies.

Like the previous four, all three yield while the legacy `t2r-ext.dll` is loaded, are ticked from `boot.cpp` / the HUD draw block, and reset from `net-replication.cpp::ResetRuntime()`. Widget JSON for the colour bands still lives in `tools/features/*_widgets.py` outside the repo, so those writes remain inert until a GUI pak carries them; the pivot sweep uses the stock team-block widgets. There is no local game build or newer daemon for a live A/B. Standalone C++17 tests pass for all five pure cores (`prompt_anim_core_test`, `prompt_producer_core_test`, `prompt_label_core_test`, `radar_box_core_test`, `sbteam_core_test`).

**2013 gameplay modules.** `containers.c`, `dragon2013.c`, `expbow2013.c`, `explosives2013.c`, `flame2013.c` and `flashlight.c` now have native sole owners in `net/match/` with pure `*-core.hpp` rules, standalone C++17 tests, ext-exact peer pins (`0x66` / `0xB7` / `0x7B` / `0x93` / `0x90` / `0xAB`), dispatch in `net-replication.cpp`, Session ticks in `boot::FrameTick()` and reset in `ResetRuntime()`. All six yield while `t2r-ext.dll` is loaded and write no ext sidecar. Container loot is opt-in via `t2r-container-loot.txt` and stays inert until `RegisterMap()` supplies the generated `containers.h` geometry; flashlight is off unless `t2r-flashlight-on.txt` exists (the stale `t2r-no-flashlight.txt` note is not authoritative). Dragon burn ticks enter through the native `hit-rel.cpp::SendHit` seam instead of ext-internal `hr_send_hit`; expbow's Launcher bursts call `explosives2013::QueueLauncher()` so the Bow and Launcher rings never mix. Flame's npc-fire guard resolves the function through `DcManager::Lookup(SID("npc-fire-weapon"))->val[SCRIPT_FUNC_INDEX]`, checks a committed executable region and a short canonical x64 prologue, then uses only `safetyhook::create_inline` to swallow the engine replay for matched flamethrower / Launcher puppets unless the read-only crash-test sidecar is present (capped logs, throttled lookup retries, `EngineFireSeen()` observation cleared on reset); flashlight's winmm / define / pool seams use the guarded patch helper. All fail closed on any object or byte mismatch. Missing carrier assets, puppet containers and generated data stay inert rather than guessed. Pure rules pass all six standalone tests; hook ABI, pixels, audio and live damage parity remain unverified without a game build.

**Already-ported rows with new work** (FEATURES.md per-row notes): `afk`, `padinject`, `backpack`,
`friends13`, `kicknote`, `customize_compose`, `interrogation`, `interrogation_hud`, `itemspots`,
`netdiag`, `requeue`, `expbow2013`, `explosives2013`, plus smaller changes in `death_ui`, `notify`,
`netsmooth` and others. The native death UI and escscore ports stay authoritative on their own
surfaces; the ext changes do not move their gates or wire bytes.

Honest gate (same as §12): no cutover, no `t2r-*.txt` toggle flipped in-repo, no ext wire opcode
renumbered. The four module surfaces above are now native but untested in-game; the remaining
ext work (team-move rejoin, netsmooth's relay dedup / host-bw, GUI pak widgets) stays ext-owned.

**Native-owner bridges (2026-11-25 batch `gunlimit` / `helpcall` / `interrogation` /
`interrogation_hud` / `intwarp`).** Four new `net/` owners, each with a pure `*-core.hpp` and a
standalone C++17 test, all yielding to `t2r-ext.dll` (`boot::ExtLoaded()`), all untested in-game:
`net/gunlimit/gunlimit.*` (`gunlimit-core.hpp`; daemon `kGunlimitReq 0xDE`/`kGunlimitRep 0xDF`
`[u16 len][op][64B token][u16 mask]`; `net::ui::gearup13` seams `LoadoutLimitMask` /
`IntendedLimitMask` / `FirstAllowedLoadout` / `ApplyGunlimitSwitch` / `LoadoutName`;
`net::gunlimit::PickRefused`; `gunlimit::Tick` in `tick::Session` before `net::requeue::Tick`;
reset in `ResetRuntime`; `t2r-no-gunlimit.txt`); `net/helpcall/helpcall.*` (`helpcall-core.hpp`;
`NEVT_HELPCALL 0x9D` `[u8 kind][u8 downed slot]`; dispatch `case NEVT_HELPCALL`; `helpcall::Tick`;
reset; `t2r-no-help-call.txt`; `BP_VER=1`); `net/interrogation/interrogation.*`
(`interrogation-core.hpp` + `lockbox-data.hpp` `LOCKBOXES[25][2]`; daemon `kInterrogatReq 0xDC` /
`kInterrogatRep 0xDD` `[64B token][u8 sub][u16 seq][u8 arg]` len 68; `NEVT_INTERROGATE 0x60`
`[u8 victim][u8 state 1–5][u8 killer/team]`; dispatch `case NEVT_INTERROGATE`; `interrogation::Tick`;
reset; `kDenyParts 50`/`kUnlockParts 30`/`kLbParts 250`; `kInterrogate`/`kIntShiv` via
`net::anim::paired::Get`+`gameplay::melee2013::ByMove`; `t2r-no-interrogation.txt`);
`net/interrogation_hud/*` (`interrogation-hud-core.hpp`, pure, test; widget bridge guarded + text
fallback, `t2rIntHud`/`t2rIntMk0`/`t2rIntMk1`/`t2rIntPr`, `t2rIntRn` optional; `kSegs 5`/`kPips 3`/
`kRn 24`/`kRp 24`/`kRing 72`); `net/intwarp/*` (`intwarp-core.hpp`, exact transliteration,
`ExtraTotal=1632.256809 ms`, test; bridge off without a real animation-slowed signal; `intvox.cpp`
`in.warped` wiring point). Daemon pins preserved (`NEVT_INTERROGATE=0x60`, `NEVT_HELPCALL=0x9D`,
`kInterrogatReq=0xDC`, `kInterrogatRep=0xDD`, `kGunlimitReq=0xDE`, `kGunlimitRep=0xDF`); no ext
wire opcode renumbered. Five standalone tests print `*_CORE_TEST_OK`. Honest gaps (no native
seam): lockbox props / safe-dial pose / SP clips, `world_prompt`, lockbox spin + stage-sting PCM,
`NTF_LB*` stage icons (use `NTF_WARN`+`Banner`), scoreBanner mode label, lobby lives/clock writes,
winmm match-end `0x180062B00`, `ach_note`, `cz_career_safe`, helpcall mark-button latch
`0x18013A7D0` + `Mark()` consumer + voice lines, intwarp animation-speed signal + `iw_tick` clock
pull, gunlimit spawn-kit hook; `Mark()` exposed no consumer; `Mark()`/world-marker inert.

---

## 15. Build 202 — net-smooth / chat / death UI / net-direct (ported)

`main` build-202 (`5c1f540`, `16585c8`) reworks four already-ported modules. They are now
native owners with no address indirection and no reference-winmm patch layer:

- **`netsmooth.c`** — the shared msg-5/msg-7 send cap and the animation replay clock are
  ordinary native code: `net-session.cpp::SendPhase()` calls `NsSendGate()` (one decision per
  frame, 0 skips State + AnimCmd) and `anim-rx.cpp::UpdatePlayClock()` calls `NsClockSrc()`.
  `t2r-net-sendcap.txt` is re-read every 5 s; the native default is every frame (no pose-ring
  advertisement), the reference's 30 Hz default keyed off `.t2r8`.
- **`chat.c`** — admin purple lines (S_ACHAT 22), per-line team tags and MATCH copies, repeat
  note refresh, scrolled-back rows, server mute (S_MUTE 20), lobby chat during the countdown,
  REPORT PLAYER stand-down and per-match/per-peer dedupe resets. The native stores / editor
  remain in `net/chat/chat.cpp`; widget JSON stays out of tree and fails closed.
- **`death_ui.c`** — `rifle-vz58` melee-attack next (`t2r-du-switch-melee-old.txt`), the
  `WasDown` guard and the respawn watchdog (`t2r-no-respawn-watch.txt`,
  `t2r-test-no-death-edge.txt`). Producers are `net::match::downed`, lobby `+0x2bf8/+0x2ca4`
  and `engine::local_player::Health`; `vz58.png` fails closed when absent.
- **`netdirect.c`** — dedicated voice-only helper path, `t2r-voice.txt helper=<port>`
  (default 7777), kind-4 voice in/out, a ping loop from slot 0 and the 700-byte helper buffer.
  `DED_OP_CAPS_REPLY` is removed; `Dedicated()` is `net::match::dedicated::IsDedicated()`;
  `net::direct::SendVoice` emits kind-4 out, the kind-4 sink is `net::voice::Receive`; no wire change.

`chat_core_test`, `death_ui_core_test` and `netsmooth_core_test` pass standalone; there is no
local game build, so the live A/B remains outstanding. The native owners yield to a loaded
`t2r-ext.dll` and do not flip any ext toggle.

### Dedicated match server + voice (build-202 `dedicated.c` / `voice.c`, ported)

- **`dedicated.c`** -> `net/match/dedicated-core.hpp` + `dedicated.{hpp,cpp}`
  (`net::match::dedicated::`). Pure core (standalone `dedicated_core_test`): IPv4/region lookup,
  `MSG_SRVSPN` 0xA1 op1/op2 spawn frames, `kDedicatedCaps` 0xC4 / `kDedicatedCapsReply` 0xC5 +
  `NEVT_SRVSPN` 0xA1 pins, matchd carrier-State marker `(0,-10000,0)` + repeated-sequence drop,
  ping median. Owner: per-session latch once role leaves `None` using `MatchInfo.relayIp/port`
  against the daemon region list (`g_ded`/`g_ded_latched` kept for netdirect), slot-0 `JoinGameRelay`
  (`net::session::JoinGameRelay`, no code patched), carrier skip + event read in
  `net::session::HandleState`, `note_accepted` per slot. Menu region report every 15 s (5 min with
  no region) on a worker: `net::daemon::{Addr,Rpc,MarkAlive,AliveWithin}`, token `net::account::Token()`,
  `t2r-no-dedicated.txt`, `t2r-dedicated.txt pref=0..3`, no region pings when off, stop after 3
  old-daemon failures, 3-ping UDP to matchd. Tick `net::match::dedicated::Tick()` first thing in
  `NetTick`; reset `net::replication::ResetRuntime`. **Residual:** `MSG_SRVSPN` op1/op2 not sent —
  no native world spawner enumeration (wire ported; `SetSpawnerTable` seam; fails closed).
- **`voice.c`** -> `net/audio/voice-core.hpp` + `voice.{hpp,cpp}` (`net::voice::`). Pure core
  (standalone `voice_core_test`): IMA ADPCM 16 kHz 163 B / 8 kHz 83 B 20 ms self-contained frames,
  `MSG_VOICE` 0xD0 + `NEVT_VOICE` 0xD0 pin, packet `[0x10|codec][u16 seq][u8 nf][u8 flags]`, 2-frame
  packets, jitter ring 48 kHz + 16k→48k linear + 3x + gap silence + late drop + end-of-spurt,
  80-frame/s flood cap, mic spam detector (20 s window, duty≥0.90 dips≤0.10, two hits → 60 s cut +
  server strike seam), AGC, knee, team/prox falloff. Owner: waveIn (system winmm, 16 kHz mono, 20 ms,
  `kNCap`, `WAVE_MAPPER`, mic `t2r-voice.txt`), push-to-talk / open-mic + VAD, `t2r-no-voice.txt` /
  `t2r-voice.txt` / `t2r-voice-mute.txt`, voice bans (`VbanSet` from S_MUTE in chat), transport order
  matchd voice socket `[05][sid][src][dst][pkt]`+`[06]` (dedicated) → netdirect kind 4 → reliable
  `NEVT_VOICE`; playback `engine::pcm`. tick `net::voice::Tick()`; reset `ResetRuntime`. **Residuals:**
  seamless streaming playback (ext external-tone grain 0x38 + patched `VC_POOL` sfx-info + spawn wrapper
  + callback) has no native callback → chunked `engine::pcm::PlayRaw`; matchd lobby-helper voice;
  push-to-talk pad / test source / pan-distance debug; death-cut uses native dead; no voice pool PCM.
  Server voice-banned name list (`vban`/`vbn`) not yet parsed by chat-core.

---

## Sequencing

Ordered by dependency, cheapest-unblock-first:

1. **1 + 2 + 8** — native invocation (verify), net slot registry, config/logging policy. Unblocks
   every net/UI/logic feature; almost no new code.
2. **3 + 7** — widget tree/transform + data pipeline + `mod/widgets/`. Unblocks the UI domain.
3. **4** — PCM mixer (+ its generated PCM). Unblocks the audio domain.
4. **5 + 6** — camera render path + pad injection. Only needed by melee/exec (P4), so they can land
   later without blocking P1–P3.

## Definition of done for Phase 1

The mod can host a port of any single feature, demonstrated by three **seam-proving ports** — one per
newly-touched mechanism, chosen to be small and self-contained:

| Proving feature | Exercises |
|---|---|
| `notify` (or `denynote`) | widget spawn + transform + a `mod/widgets/` def |
| `scopeglint` (or `glass`) | net slot reservation + exact-byte interop |
| `alert_sting` (or `shiv_sting`) | PCM mixer + generated PCM |

Each is ported, A/B'd against the ext build, then **disabled in the ext** via its existing toggle —
which is the Phase-2 cutover pattern in miniature.

## Deliverables (files)

| File | Change |
|---|---|
| `mod/src/engine/script.hpp` | `DC::Native` cached helper; extend `GUI2` (find/child/transform); camera track hook |
| `mod/src/engine/pcm.hpp` + `.cpp` | **new** — PCM mixer |
| `mod/src/engine/pad.hpp` + `.cpp` | **new** — pad injection (safetyhook) |
| `mod/src/net/protocol/net-protocol.hpp` | ext `NEVT_*` slot values + payload structs + central `NetDirectOp` / `NetDaemonOp` / `NetBackpackPayload` opcodes (all ported wire bytes, exact ext values); added `NEVT_DEATHREACT 0x72` / `NEVT_HITREACT 0x73` without renumbering any slot |
| `mod/src/net/game/net-replication.cpp` | dispatch `case`s for ported slots; **netsmooth live cutover** — `ApplyRemote` writes the smoothed transform to `LOCATOR::SET_OBJECT_LOCATOR` (native interpolation retained as unprimed fallback), `Tick()` rolls the 10 s stats window, `ResetRuntime()` clears slots |
| `mod/src/net/game/net-smooth.hpp` + `.cpp` | **new** — pure remote-puppet playout core (ext `netsmooth.c`): 8-slot 64-sample ring, msg 5/7 pairing, rebase + 15.625 ms dequant, jitter/loss/delay, playout clock, lerp/slerp + extrapolation, error correction, stats; engine-free, single-threaded |
| `mod/src/net/game/net-smooth-bridge.hpp` + `.cpp` | **new** — native bridge: `frame::NowMs()` clock, `PingMs()/2` lead, 10 s `[NETSMOOTH]` log, live apply; state/anim feeds wired in `net-session.cpp` |
| `mod/tests/netsmooth_core_test.cpp` | **new** — standalone C++17 pure-core harness (no engine headers, not in CMake); run command in the file header |
| `mod/widgets/*.widget.json` | **new** — widget defs translated from `tools/features/*_widgets.py` |
| `mod/cmake/gen-*.py` + `mod/CMakeLists.txt` | data-header codegen template + wiring |
| `mod/src/loader/config.hpp` (+ runtime config if needed) | toggle policy surface |
| `mod/src/engine/ptr.hpp` | `Readable` / `Writable` guarded pointer reads (ext `IsBadReadPtr` / raw deref) |
| `mod/src/engine/lobby.hpp` + `.cpp` | **new** — read-only engine net lobby (ext `MatchSubstate` / `LobbyObj` / roster + peer-record + `TeamOf`): substate 6, `+0x2ca4` end banner, clock, roster helpers; `RosterSorted` (ext `LobbyRowsSorted`: our team blue first, enemy red) + `RosterName` for MATCH FOUND friends rows; no writes |
| `mod/src/engine/frame.hpp` + `.cpp` | QPC ms clock (`NowMs`, ext `BpMs`) alongside the 60 Hz frame counter |
| `mod/src/engine/object.hpp` + `.cpp` | **new** — entity / joint locators, draw-control mesh hide/show, set-locator (ext `XbxLoc` / `GvisDc` / `BpDc` / `PsyncBfFromLoc`) |
| `mod/src/engine/anim-prims.hpp` + `.cpp` | **new** — `AnimateFrom` / `AnimLen` (ext `animate_` recipe + `get-animation-duration`) |
| `mod/src/engine/backpack-prop.hpp` + `.cpp` | **new** — own-side backpack hand-off (ext `feature_backpack_prop`); build-191 `bp_look_prop` → `cz_bag_look_sid` composed-bag hook ported as an inert producer seam (`SetComposedBagLook` / `ComposedBagLook`, 16 slots; no composer registered) |
| `mod/src/engine/armor-rig.hpp` + `.cpp` | **new** — skinned-armour tables + `look2` resolver + per-body apply (ext `ARMOR_RIG_*` / `ArmorRigApply`); the armour-visual driver is unported |
| `mod/src/net/match/backpack-core.hpp` | **new** — pure build-199 stance core: 13-byte phase wire with 12-byte legacy decode, stance / clip / timing tables, sampling / follow, outro thresholds, 12 `BPT_C` rows, chunk / sample validators and clip choice; standalone harness in `mod/tests/backpack_core_test.cpp` |
| `mod/src/net/match/backpack-track-data.hpp` | **new** — guarded bridge for private generated `bp_track.h` seeds (`TO1_BP_TRACK_DATA` + private `bp_track_generated.hpp`); inert with an honest log when absent, never committed with the data |
| `mod/src/net/match/backpack.hpp` + `.cpp` | **new** — TAB backpack wire + prop state machine + engine prop spawn (ext `backpack.c` + `bp_pick`): stance-aware owner / puppet phases, per-stance track replay and BPT2 / BPR2 saves with legacy reads |
| `mod/src/engine/clipfx-core.hpp` | **new** — pure 24-byte `part-effect` entry validation and role-aware `bm-*` mask filter (ext `clipfx.c`); standalone C++17 harness in `mod/tests/clipfx_core_test.cpp` |
| `mod/src/engine/clipfx.hpp` + `.cpp` | **modified** — engine `part-effect` anim-event fire path (ext `clipfx.c`) plus a native `FireEffect` watch (`safetyhook::create_inline` at `exe+0x38a260`, prologue-checked) for paired-move engine/ours verdicts and an `SfxProcess` joint fallback (`safetyhook::create_mid` at `exe+0x1ddc747`, pinned bytes + sidecar gate); `FireFilter` / `FireSeen` feed `sp_parity` without a raw vtable write |
| `mod/tests/clipfx_core_test.cpp` | **new** — standalone C++17 harness for the clip-effect entry / mask rules (`CLIPFX_CORE_TEST_OK`) |
| `mod/src/engine/vfx.hpp` + `.cpp` | **new** — particle spawn + compute-entry / retry (ext `CfxSpawnRaw` / `ArmorFxSpawn` / `CfxRetryTick`) |
| `mod/src/gameplay/melee2013.hpp` + `.cpp` | **new** — 2013 melee move table (ext `MELEE2013` / `MxMove` / `MxByMove`) |
| `mod/src/gameplay/ctxdown.hpp` + `.cpp` + `ctxdown-rows/*.h` | **new** — contextual-down pair table (ext `ctxdown.c` `CD_PAIRS` + `mduel_*` / `pullout_rows.h`) |
| `mod/src/net/anim/paired.hpp` + `.cpp` | **new** — psync paired-move surface + abort hook (ext `paired.c` `g_ps` subset), `BeginPulloutAttacker` / `BeginPulloutVictim` for the pull-out ctxdown pair, and `BeginGunExec*` / `SetShotSchedule` / `NextShot` for the gun-exec shot bridge |
| `mod/src/net/match/bloodbuild-core.hpp` | **new** — pure per-life blood / dirt escalation, wound / melee-kind and effect-budget rules (ext `bloodbuild.c`); standalone C++17 harness in `mod/tests/bloodbuild_core_test.cpp` |
| `mod/src/net/match/bloodbuild.hpp` + `.cpp` | **modified** — per-life blood / dirt build-up (ext `bloodbuild.c`): melee wounds from `NEVT_TAKE_DAMAGE` and the attacker's puppet-hit hook, interrogation slam blood from `intvox::IgSlam`, gun-exec wound / pool from `net/match/exec-gore.cpp`, all effects behind `clipfx` / `vfx` / `ctxdown` / `paired`; private generated tables remain gated |
| `mod/src/net/match/exec-gore.hpp` + `.cpp` | **new** — guarded native exec-gore producer: shot timing from the paired schedule, weapon class from `weapon+0x840`, pure gore rules feeding `bloodbuild::GunWound` / `GunPool`; inert until a `gunexec_aim.h` producer stamps the schedule |
| `mod/src/net/match/paired-hold-core.hpp` + `paired-hooks.{hpp,cpp}` | **new** — pure paired death / hp gates plus five native `create_inline` hooks at the pinned base functions (own death anim, two clear-alls, held lethal hp, peer dead); vtable slots are checked, never written |
| `mod/tests/bloodbuild_core_test.cpp` | **new** — standalone C++17 harness for the bloodbuild pure rules (`BLOODBUILD_CORE_TEST_OK`) |
| `mod/src/net/match/death-react-core.hpp` | **new** — pure directional death gates, 5-byte `0x72` shape, direction / weapon class, reapply and clear timing (ext `deathreact.c`); standalone C++17 harness in `mod/tests/death_react_core_test.cpp` |
| `mod/src/net/match/death-react.hpp` + `.cpp` | **new** — native death-reaction owner: `Health::ApplyDamage` safetyhook, own / peer directional clips, pinned `NEVT_DEATHREACT 0x72` receive with hit-ledger fallback and the engine-death failsafe; burn assets stay behind private headers |
| `mod/src/net/match/feel-core.hpp` | **new** — pure blood trail / pool, wounded-gait hysteresis, walk-key and 19-clip hit-reaction rules (ext `feel.c`); standalone C++17 harness in `mod/tests/feel_core_test.cpp` |
| `mod/src/net/match/feel.hpp` + `.cpp` | **new** — native feel owner: victim-damage feed from `NEVT_TAKE_DAMAGE`, pinned `MSG_HITREACT 0x73` broadcast / receive, locators / stance / particles / sidecars through existing seams; no new hook |
| `mod/tests/death_react_core_test.cpp` / `mod/tests/feel_core_test.cpp` / `mod/tests/paired_hold_core_test.cpp` | **new** — standalone C++17 harnesses for the death-react, feel and paired-hold pure rules (`DEATH_REACT_CORE_TEST_OK` / `FEEL_CORE_TEST_OK`) |
| `mod/src/net/audio/bladesfx.hpp` + `.cpp` | **new** — TLOU2 blade cues (ext `blade_sfx.h`) |
| `mod/src/net/audio/music-tier.hpp` + `.cpp` | extend — combat music tier STATE + floors + `g_msDead` (ext `MusicEvent` / `FeatureCombatMusic`), injectable sight / forward-cone samplers, all enemy-aware event inputs (hit / spot / shot / fire / down / revive / stun) and event-value helpers; playback stays in the ext |
| `mod/src/net/audio/music-sight.hpp` + `.cpp` | **new** — native `MusicSlotSeen` / `MusicSlotCos` producer (final render camera + reticle fallback = ext's `CamPosDir()`; exact puppet locator chest, ext's tag body-visibility `g_tagHidden` + `TagScreen` on-screen box); enabled by default, `t2r-no-music-sight.txt` opt-out |
| `mod/tests/music_sight_core_test.cpp` | **new** — standalone C++17 harness for the ext frustum / body-visibility / on-screen pure helpers (`MUSIC_SIGHT_CORE_TEST_OK`) |
| `mod/src/net/audio/near-miss.hpp` + `.cpp` | **new** — immersion near-miss producer: pure closest-approach / wire quantisation helpers, `NEVT_SHOTRAY` sender + receiver ring, 120 ms hit-cancelled whizz with alert sting, LOS gate and private-data PCM path; `t2r-no-shotray.txt` / `t2r-no-near-miss.txt` |
| `mod/tests/near_miss_core_test.cpp` | **new** — standalone C++17 harness for the near-miss geometry / wire helpers (`NEAR_MISS_CORE_TEST_OK`) |
| `mod/src/net/audio/music-hold.hpp` + `.cpp` | **new** — pure ext `g_msHoldUntil` / `g_msResumeAt` / `g_msNowatchUntil` / `g_msDead` state + `MusicPlay` sid (`FNV64("*name*")`), behind an inert DC sink |
| `mod/src/net/audio/exec-music.hpp` + `.cpp` | **new** — pure exec victim cue timing (ext `exec_music.c`: `EXMUS_HIT[]` / `EXMUS_CAP_MS` / `EXMUS_FADE_MS` / `EXMUS_RESUME_MS`), gated PCM sink |
| `mod/src/net/audio/xcam.hpp` + `.cpp` | **new** — pure `xcam_start` role-2 routing (upgraded / shiv / `ctxdown` / exec), inert dispatch seam |
| `mod/src/gameplay/stun-lock.hpp` + `.cpp` | **new** — pure stun lock + end grace + front / back shiv victim check (ext `g_stun_until` / `g_stunEndedT60`), network producer gated |
| `mod/tests/audio_core_test.cpp` | **new** — standalone C++17 harness for the stun / music-hold / exec-music / xcam cores and the tier / sight pure helpers (`AUDIO_CORE_TEST_OK`); no game headers |
| `mod/src/net/match/match-liveness.hpp` + `.cpp` | **new** — shared once-per-frame match-end latch (ext `g_wasLive`): engine substate 6 / end banner via `engine/lobby.*` with a mod-phase fallback; `Live()` / `WasLive()` / `MatchOver()` / `MatchEndHold()` consumed by requeue, friends13, `player_status` + AFK |
| `mod/src/net/match/kick-state.hpp` + `.cpp` | **new** — shared kick timestamp / text tests (ext `g_kickMs` / `MsgIsKick` / `MsgIsMove`), fed by the notice kind-'p' line, consumed by requeue + notice |
| `mod/src/net/ui/postmatch-screens.hpp` + `.cpp` | **new** — post-match / menu latches (ext clan13x `Cl13PostActive`, `g_pm.pending`, `g_ev.pending`, GEAR UP `g_loState`, `g_mmBack`) plus the mod-owned `to1/clan13x` / `to1/clan-postmatch` / `to1/clan-event` page lifecycle (push behind `IS_PAGE_ON_STACK`, populate / fades / counters / survivor dots, `menu-select` / `menu-back` edges, fade-out + pop): sampled once/frame from the menu stack; `ScreensDone()` is requeue's single gate; the `g_pm.sb` scoreboard-first phases and 600 s watchdog come from the pure `ScoreboardAdvance()` core; native `g_loState` via `NoteLoadout*` / `NoteCountdownChoose`, `g_mmBack` pop seam gated (`kPopOnMmBack == false`); `to1/clan13` is natively owned by `net::clan::pageui`, and the `clan13x` widget writes are inert without a private GUI pak |
| `mod/src/net/ui/net-gui2.cpp` + `mod/src/engine/pad.hpp/.cpp` | **modified** — native escscore (ext `escscore.c`): Esc / pad Start edge toggles end-scoreboard anim-group visibility/alpha during `EndSeq::Scoreboard`; `t2r-no-end-peek.txt` opt-out; end clock keeps running. Pad edge uses XInput Start/Back fallback + `engine::pad::Held` command probing/Watch (no ext t2rBanner card widget). |
| `mod/src/net/ui/death-ui.hpp` + `.cpp` | **new** — native-owned victim-POV death screen (ext `death_ui.c`): pure timeline/tables core (9 tracks, 33 SP tips + MF_TIPS, weapon/credit + `-supp` resolver, ResolveTiming, edge kinds, spectate edges) + native glue for t2rDeath widgets, HUD-under-black (`engine/gui2-low.*`), spectate lobby fields (`engine/lobby.*`), sidecars, `TO1_DEATH_STING_PCM`-guarded sting sink, and native producers from `net-replication.cpp` / paired / shiv timing; ext still loaded/ticked first but native is authoritative last writer |
| `mod/src/net/ui/death-sting.hpp` | **new** — ifdef-guarded native PCM death-sting sink (`TO1_DEATH_STING_PCM` + private `death_sting_data.hpp`), no-op by default |
| `mod/src/engine/gui2-low.hpp` + `.cpp` | **new** — native GUI2 low-level RVA surface (prologue-checked child/sibling/find/name/alpha/legacy handle) for HUD-under-black walk |
| `mod/tests/death_ui_core_test.cpp` | **new** — standalone C++17 harness for the death-screen pure core (`DEATH_UI_CORE_TEST_OK`); covers ramp/tables/lifecycle/pause/spectate/soft/BaseWeaponId/ResolveTiming/edge kinds/spectate edges |
| `mod/src/net/online/clan-state.hpp` + `.cpp` | **new** — native 2013 clan state + post-match decisions (ext `ClanT` / `ClanParse` / `PmReport` / `PmReady` / `EvWanted` / `EvOffer`): exact 0xE0/0xE1 state read, 0xE2 report (with retry) and 0xE4 side choice via `net::daemon::Rpc`, `g_pm.pending` / `g_ev.pending` pre-push latches; pure parse / decision core in the header; `ArmPost()` arms the page latch locally (no 0xE2) while the ext owns the wire report; `NotePostResult()` latches the native `g_end_won` / `g_end_map` inputs from `BeginMatchOver()` |
| `mod/src/net/social/clan-page-core.hpp` | **new** — pure core of the in-game CLAN page (ext `tools/ext/clan13.h` and the data-side helpers of `clan13.c`): bounded 0xB7 row parse for sections 1..6, cards / thread / week / day / match-stat views and text clip / wrap, plus frame / geometry constants, per-tab ask order, section-5 verification, backoff rules, awards, seen-sidecar parse / fold, grid / row clipping and the post-match `PostWon()` / `PostMapName()` / `ScoreboardAdvance()` producers; header-only for the standalone test |
| `mod/src/net/social/clan-page-data.hpp` + `.cpp` | **new** — native CLAN page data producer: 0xB6 asker (token / language / section / seen id / day / cap), bounded 64 KB 0xB7 reply, section versions / snapshot getters, `SetTab()` / per-tab ask order, section-5 day check and retry, sidecar flags, the read / write `t2r-clan13-seen.txt` journal and the `PostAskDay()` latch; `StatsDone()` / `NoteScoreboardClosed()` are the scoreboard's settle and page-exit seams; build-202 mission seams `MissionRunningCount()` (`cl13_fill_ms` R-3UQE), `MissionPickDue()` / `MissionPickLocked()` (`cl13_pick_due` / `cl13_pick_locked` R-5S9F) and `MissionHaveMeta()`; the per-match counters / 0xE9 snapshot / pick latch live in `net/social/mission.*` (fed by `net::clan::NoteAward` and the 0xA9/0xAB reports); `to1/clan13` widget push/render and pick-locked UI are native (`net::clan::pageui`); JSON/widget layout deferred, writes inert |
| `mod/src/net/social/clancard-core.hpp`, `mod/src/net/social/clancard.hpp` + `.cpp` | **new** — native corner card (ext `clancard.c`): pure core (`sc=` status tail, spawn gate, perk-pop wording, slide/fade/hold schedule) + owner resolving `perkPop.perkPopRow.*` from the loaded pak with a toast fallback, four-deep queue, ESC `pauseStatus.pst0..3` rows that hide for `chat::PauseOwns()`, opt-in portraits and read-only sidecars; `Show()` returns `1` queued / `0` toast / `2` not-a-spawn |
| `mod/src/net/social/clanperk-core.hpp`, `mod/src/net/social/clanperk.hpp` + `.cpp` | **new** — native clan-supply perks (ext `clanperk.c`): pure core (`pk=` tail, caps, 90 s gap, struggle reasons, item order, `31`/`32` labels) + spawn grants at `GiveLocalLoadout()` via `purchase::ReserveCap()`, native `TeamGap()` from lobby counts, down/streak tracking, bleed-out multiplier through the downed sink, `NotePerkUse()` reports and `clancard::Show()` pops; voice / stamina / gear-up rows are documented seams |
| `mod/src/net/social/clan-page-ui.hpp` + `.cpp` | **new** — native to1/clan13 CLAN page C++ half (build-202 clan13.c): page push/adopt/leave (`MENU2::PUSH_PAGE`, `menu2-pop-page`, `IS_PAGE_ON_STACK`, page id 0 fails closed; `boot::ExtLoaded()` + `t2r-no-clan13.txt` yield; only pops what it pushed), `Tick(now)` from `boot::Session` after `net::clan::page::Tick`, session `Reset`, tab switching + input (`menu-select`/`menu-back`, Q/E, `menu-prev-tab`/`menu-next-tab`, repeat + click + wheel, `nrui::SetClanGo`/`Go`), `nrui::DrawTabs`/`Prompts`/`Header`/`Week`, MISSIONS-tab rendering via `engine::widget` + `net::clan::page::{BuildGrid,GridStep,ClipRows}` + `mission::*`, pick-locked UI (force `T_MS`, refill rows, `net::denynote::Show` + `sfx-menu-error`, suppress BACK/Esc), op `0xEF` `kMissionPick` send + `sent` + 6 s/2-try retry + `sfx-select` + `mission::NotePickSent`, 0xE8 meta poll -> `mission::NoteMeta`; pure rules reused from `clan-page-core`/`mission-core`; JSON/widget layout deferred, writes inert |
| `mod/src/net/social/clanend-core.hpp`, `mod/src/net/social/clanend.hpp` + `.cpp` | **new** — native clan end screens (ext `clanend.c`, side stage 10): pure core (section-7 roll parse, entry gate, phases, roll clock, stat timings / wording, `1`/`2`/`0` tick return) + owner that takes over `choose`'s side stage only for a finished clan with `anim-group.end` present, owns input, fills faces / strike reveals / rank / stats, pushes `to1/clan13` on `T_JR` behind `IS_PAGE_ON_STACK` (adopted by `net::clan::pageui`), and hands START / BACK back to `choose`; private strokes / dust / PCM are inert seams |
| `mod/src/net/ui/choose.hpp` + `.cpp` | **modified** — end-stage hand-off to `net::clan::end`: `TakeOver()` gate before the old end card, early return on `kEndScreen` so the end owner consumes menu edges once, journal pushes keep the finished phase, and public `StartAfterEnd()` / `CloseEnd()` / `SidePageUp()` for START / BACK / stack checks |
| `mod/tests/clancard_core_test.cpp`, `mod/tests/clanperk_core_test.cpp`, `mod/tests/clanend_core_test.cpp` | **new** — standalone C++17 harnesses for the three pure cores (status/queue/spawn + report labels + end roll/phases/timings); no game headers, all pass |
| `mod/src/net/online/steam-status.hpp` + `.cpp` | **new** — ext-equivalent Steam-only gate: 1 s-cached `%TEMP%\t2r-steam-status.txt` (`<1|0> <unix time>`, 70 s freshness), `SteamOnly()` / `Connected()` / `RefuseFindMatch()`, wired into net-gui2's FIND MATCH refusal |
| `mod/tests/clan_core_test.cpp` | **new** — standalone C++17 harness for the clan state / decision and CLAN page pure cores (`CLAN_CORE_TEST_OK`): parse / layout, ask order / tab switching, section-5 retry / day checks, awards, sidecar fold, post-day clamp and grids / row clipping; no game headers |
| `mod/src/net/match/melee-bridge.hpp` + `.cpp` | **new** — live integration seams: wire / hit / dodge / anim / sound sinks + boot tick / net-event dispatch / session reset fan-out; master gate `kEnabled == true`, local producers wired from the melee hooks |
| `mod/src/net/match/downed-state.hpp` + `.cpp` | **new** — pure 2013 downed core (ext `feature_downed` / `DownedSet` / `RvProg` / `MSG_DOWNED` / `MSG_REVIVE`): state + epoch, the dying latches (`g_downDying` / `g_uc4DyingUntil`) + 0/1/2 `LocalState()` / `PuppetDownState()`, pool / protection / bleed-out clock, multi-reviver aggregate, peer reorder guard, exact wire layouts, behind `DownedSink` |
| `mod/src/net/online/jip-report.hpp` + `.cpp` | extend — 0xE5 roster-shadow merge + 0xA7 own-team swap parse + ghost-peer reaper cores (observation-only; engine writes / peer drops / 0x10 gated false) |
| `mod/src/net/game/player-status.hpp` + `.cpp` | extend — `MatchLive()` reads the shared engine liveness latch; `LocalDownState()` / `PuppetDownState()` expose the 0/1/2 dying distinction to `bloodbuild.cpp` |
| `mod/src/net/match/downed-bridge.hpp` + `.cpp` | **new** — native owner of the downed core when the ext is absent: wire / damage / health-pool / kill-feed sinks + `NEVT_REACH` revive producer + boot tick / net-event dispatch / session reset fan-out; master gate `kEnabled == true`, every producer / send / effect yields while `boot::ExtLoaded()` |
| `mod/src/gameplay/melee-pullout-core.hpp` | **new** — pure pull-out rules (ext `melee_pullout.c`): family-5 INTRO/RES/END/CAM bytes, 600/400/30 ms counter window, burnt-press / fail verdict, 2.5 m / 55 deg behind cone, cooldowns and fail damage; plus the table-free procedural SP camera (`SpCamera` / `PcpAt` / `Smooth01`, ext inline PCP_* tables) and the deterministic `PulloutPairPose`; header-only for the standalone test |
| `mod/src/net/match/melee-pullout-bridge.hpp` + `.cpp` | **new** — native family-5 pull-out owner: wire sends, shared F / melee latch and prompt `PressEdge`, counter verdict, fail blow, prompt feed; `NEVT_MEX` fan-out in `melee-bridge.cpp`; CAM byte 1 starts the native SP camera on both screens, the drag / outcome pair is placed deterministically from the victim root + yaw via `paired::BeginPullout*`, and a successful counter plays the ext's exact supine: direct `GoProne(mode 3, 1, 0, -1, 0)`, two signature-guarded VA detours (`SetSupine` 0xa68270 / `GoProne` 0xcdcf90) for the 1500 ms supine hold / 4000 ms watch, one 400 ms supine retry, and the 650 / 900 ms camera aim-point / override seam; a build mismatch falls back to script-only; `PostNetTick()` writes camera / placement after replication. Authored cam-track headers and psync apReference channels are absent (procedural / deterministic stand-ins). Yields while the ext is loaded |
| `mod/src/net/ui/prompt-label-core.hpp` | **new** — pure label state machines for pullout / duel-pin / gift / revive (ext `prompt_anim.c` writers); `Gift()` takes the ext's `gift_peer_has_room` result so an unknown / stale mask stays an optimistic `Give gift` and only a fresh full mask is grey; header-only for the standalone test |
| `mod/src/net/ui/prompt-producer-core.hpp` + `prompt-producer.hpp`/`.cpp` | **new** — native `prompt_anim::Show()` producers: dodge / exchange windows, pullout / pin / gift / revive labels and supply-box interact, fed by the native bridges; no new hook or sampler |
| `mod/src/net/gift/gift-core.hpp` | **new** — pure gift rules (ext `gift.c`): Fortitude-aware 3/3/3/4 caps, room mask and staleness, optimistic peer-room decision, bounded carried+queued gift count, giver / receiver reach, pending and rate timing, plus `CraftCounter` (every 3rd craft-menu quantity edge earns a gift, one skip for a received box, `ResetProgress()` below effective Crafter II); header-only for the standalone test |
| `mod/src/net/gift/gift.hpp` + `.cpp` | **new** — native gift owner: exact 0x53/0x56/0x57 wire (ACK sent for every receive including refusals), Fortitude-aware stock broadcast, give / ACK with real inventory calls, count sync and LOS / reach gates, flat +100 parts, prompt feeds; `PollCraft()` uses `skill_sync::LocalEffectiveLevel(kCrafter)` (four native rows expanded through the Jack / Lone Wolf core, launcher JSON only as stale fallback): below II progress is discarded, III = every 2nd, II = every 3rd, `t2r-no-crafter-gift.txt` clears the box, and a rising gift-item edge names the contents. Receipt trusts an unknown / stale peer but requires a known peer to have effective Crafter II+, and both giver and prompt treat unknown room optimistically; no zero-delta craft detection; yields while the ext is loaded |
| `mod/tests/melee_pullout_core_test.cpp` | **new** — standalone C++17 harness for the pull-out wire / window / press / geometry / damage / SP camera / pair-pose rules; no game headers |
| `mod/tests/prompt_label_core_test.cpp` + `prompt_producer_core_test.cpp` | **new** — standalone C++17 harnesses for the prompt label / producer cores; no game headers |
| `mod/tests/gift_core_test.cpp` | **new** — standalone C++17 harness for the gift Fortitude caps / mask / staleness / optimistic peer room / bounded count / reach / craft-counter and reset rules; no game headers |
| `mod/src/net/match/hit-rel.hpp` + `.cpp` | **new** — reliable one-shot hit core (ext hitrel section): seq / retransmits / ACK / dedupe ring, behind `HitRelSink` |
| `mod/src/gameplay/melee-dodge.hpp` + `.cpp` | extend — pure dodge timing / state core (ext `melee_dodge.c`) + tell narrowing, exchange / duel window overrides, `GeometryOk` and late-press hold (`g_mdh`), behind `DodgeSink` |
| `mod/src/gameplay/melee-tell.hpp` + `.cpp` | **new** — pure windup-tell contact / window core (ext `melee_tell.c`: `MtellWinMs` / `MtellReactMs`, `MtellTc` / `MtellSpeed` / `MtellNoteContact`); cue audio / clips gated |
| `mod/src/gameplay/melee-duel.hpp` + `.cpp` | **new** — pure duel fair-window core (ext `melee_duel.c`: `MduWindowEnd`, `MduVicExitMs`, ps45 `Md45VicLead` / next-press gate), behind explicit host state; duel engine / wire gated |
| `mod/tests/melee_timing_core_test.cpp` | **new** — standalone C++17 harness for the tell / duel / dodge window and hold cores (`MELEE_TIMING_CORE_TEST_OK`); no game headers |
| `mod/src/gameplay/melee-hit-react.hpp` + `.cpp` | **new** — pure hit-reaction / attacker-lock / prediction core (ext `melee_hitreact.c`), behind `HitReactSink`; clip table gated |
| `mod/src/gameplay/melee-exchange.hpp` + `.cpp` | **new** — pure exchange state machine / wire core (ext `melee_exchange.c`), behind `MexSink` |
| `mod/src/gameplay/mv3/{types.hpp,sim.cpp,net-core.hpp,net-core.cpp}` | **new** — melee-v3 contract + generated table + deterministic sim + engine-free rollback / wire core (ext `mv3.h` / `mv3_moves.h` / `mv3_sim.c` / `mv3_net_core.h`); names pinned to the shared contract |
| `mod/src/net/social/friends-state.hpp` + `.cpp` | **new** — pure 0xD9 JSON state / rows / actions core (ext `friends13.h`) + rank-table core (ext `rankbadge.c` / `rank13.h`: name key, bounded 0xBF reply parse, lookup / placeholder, symbol / weeks / icon path) |
| `mod/src/net/social/rank-badge.hpp` + `.cpp` | **new** — async 0xBF rank-table poll + `RankUi` widget drawing (ext `rankbadge.c`), consumed by friends13 rows; no ext cutover |
| `mod/src/net/social/friends13.hpp` + `.cpp` | **new** — in-game FRIENDS / PARTY panel, toasts, buttons, party gate + search gate (ext `friends13.c`), rank badge row reservation + full native lobby rows / tabs / names / open seats / header / party marks |
| `mod/src/net/social/search-rows.hpp` + `.cpp`, `search-rows-core.hpp` | **new** — ordered hook-time SEARCHING rewrite (`[T1]` / `[T2]` / `not searching`, lobby suffixes, blank seats) and read-only row mirror |
| `mod/src/net/social/lobby-rows-core.hpp` | **new** — pure lobby tab / ready / status mappings shared with the native friends13 writer |
| `mod/src/net/ui/settext-hook.hpp` + `.cpp`, `settext-core.hpp` | **new** — native menu / HUD setter twins (exact prologue gate, ext-ordered observers, `0 LP` / requeue / lobby-header swaps, locale pass; HUD honours `t2r-no-hud-settext-twin.txt`) |
| `mod/src/engine/ktdedupe-core.hpp` | **new** — pure build-202 `ktdedupe.h` R-LFYG `KtDedupe::Drop(src,vk,now)`, `kKtWinMs=250`, `Reset`, standalone C++17 `ktdedupe_core_test`; wired in `engine::text_input::PushHook(src)` across hook+raw producers with `t2r-kt-dedupe-old.txt` |
| `mod/src/net/ui/gearup13-core.hpp` | **new** — pure ext `gearup13.c` rules: 7 slots / 9 option rows / 13 LP, list index and created-slot positions, option build / equality / suppression variants, skill encode / spend, deny mapping, UTF-8 name clean / editor, ease / fit / fade caps, plus 0.6-scale text fit / ellipsis, description scale, the reduced 2013 stat table, ammo-icon selection, bounded in-place JSON doc, exact launcher body/file builder, active / weapon / skill picks, rev / supersession / import-gate / stamp rules; standalone C++17 harness in `mod/tests/gearup13_core_test.cpp` |
| `mod/src/net/ui/gearup13.hpp` + `.cpp` | **new** — native 2013 GEAR UP owner: one tick-driven `to1/gearup13` page (adopt / push, list + edit views, hover / click / wheel / keyboard input, prompts, fills / fades / detail panels), 12 custom loadouts + 8 classes with `T2RLO8` / `MORE` (saved header fields preserved on rewrite), `t2r-loadout-names.txt` and `T2RSK1` sidecars, 32-skill data table, guarded live-weapon-table reads with static fallback, guarded lobby writes at `+0x2c58` / `+0x2c70` / `+0x2c78..+0x2c88`, mid-match pending restore, `Owner::GearUp` name box, fourth-skill storage exposed through `LocalSkillRows()` / `LocalSkillLevel()`, native `lj_user_edit` applied-rev guard on equips / skills / reset / create / rename / picks, full `LjImport` / `LjExport` launcher file owner with a persistent applied `launcher_rev` (16 KB / 640-node / depth-8 reader, exact file shape, `.tmp` + `MoveFileExA` replace, duplicate-body suppression, newer-rev gate, whole-loadout rollback, and pending mid-match picks) that keeps running with `t2r-ext.dll` absent even when `t2r-no-gearup13.txt` disables the page, `CHOOSE` / `CHANGE LOADOUT` equip-only stages, ext-faithful list preview tween, grey non-focused rows, dynamic option chip width, LP-denial left-values and the full detail panel; yields while the ext is loaded, page disabled only by the opt-out |
| `mod/src/loader/boot.cpp`, `mod/src/net/game/net-replication.cpp`, `mod/src/net/ui/net-gui2.cpp`, `mod/src/net/ui/net-gui2.hpp`, `mod/src/engine/text-input.hpp` | **modified** — GEAR UP tick before `nrui::Tick()` / requeue, session reset, stock loadout / picker handlers stand down while the native owner is enabled, `GearUpOpen()` comment now names the native page, menu-back / F1 rename producers, and `Owner::GearUp = 3` for the shared keyboard seam |
| `mod/src/net/match/skill-sync-core.hpp`, `skill-sync.hpp` + `.cpp`, `mod/src/net/gift/gift.cpp`, `mod/src/net/ui/prompt-producer.cpp` | **modified** — consume the native GEAR UP owner's four skill rows (including the fourth row saved outside winmm's lobby object) for MSG_SK_SYNC 0x50; publish effective local levels through the shared expansion core and peer trust through `PeerKnown()` / `KnownSkillLevel()` so gift cadence, Fortitude cap, receipt gate and the shareable prompt all use the same rules, with launcher JSON only as a stale fallback; both keep the ext-yield gate |
| `mod/src/net/ui/gearup13-core.hpp`, `mod/src/net/ui/gearup13.cpp`, `mod/tests/gearup13_core_test.cpp` | **modified** — port the full `loadjson.c` file owner: lazy applied-rev load reads `launcher_rev` from `t2r-loadout.json` (spaced and cut-file tolerant), native GEAR UP edits read `rev` from `t2r-loadout-launcher.json` and advance the applied rev, and `LjTick()` imports a newer launcher file only with the page closed and no pending/snapshot, rolls back invalid/over-13-LP rows (names stay applied, unknown ids keep current values), applies the active pick through the normal match pending/spawn path, then forces a duplicate-suppressed export with a persistent `launcher_rev` and `.tmp` + `MoveFileExA` replace. The owner runs whenever the ext is absent even if `t2r-no-gearup13.txt` disables the page; it fails closed without usable files and has no ext team-gun-limit refusal |
| `mod/src/engine/locale.hpp` + `.cpp` | **new** — table-driven localisation (ext `loc.c`): language registry keyed by code, English -> per-language lookup with exact / template / plural / capture / rich-text rules, diacritic-folded raw draws, `T2R_LANG` / `t2r-lang.txt` selection re-read every 2 s, `SetOverride` / `Reset` test seams; call sites use `Tr(en[, pl])` / `Translate` / `TranslateDraw` |
| `mod/src/engine/loc_table_pl.hpp` | **new** — generated Polish translation table + probe ids (ext `loc_pl.h`), one row in the registry; adding another language is a new generated header + registry row, no call-site changes |
| `mod/src/engine/widget.hpp` + `.cpp` | extend — mouse navigation (ext `UiRectSs` / `UiMouseOver` / `UiOverViewport`): transform-rect "escape bounds" hover fallback, prologue-checked pinned RVA, `t2r-no-mouse-nav.txt` opt-out |
| `mod/src/engine/window.hpp` + `.cpp` | extend — `KeyDown` / `CursorCanvas` helpers (ext `GetAsyncKeyState` / `UiCursorCanvas`) |
| `mod/src/engine/exe.hpp` | **new** — raw exe-RVA call + prologue-checked safetyhook mid-hook helper (ext pinned-RVA calls / RWX trampolines) |
| `mod/src/engine/render-camera.hpp` + `.cpp` | **new** — read-only final render camera observer (ext icam capture): safetyhook mid-hook at `FUN_141477750 + 15` snapshots position + quaternion forward into a seqlock for `pcm` / `music-sight`; pure `ForwardFromQuaternion` / `QuaternionOk` / `Fresh` core; `t2r-no-render-camera.txt` opt-out; the write path now lives in `engine/down-cam` |
| `mod/src/engine/down-cam-core.hpp` | **new** — pure down-cam candidate / hold / spring / lens / smoothstep hand-back rules (ext `downcam.c`); standalone C++17 harness in `mod/tests/downcam_core_test.cpp` |
| `mod/src/engine/down-cam-tracks.hpp` | **new** — guarded authored track table surface (`TO1_DATA_DOWN_CAM_TRACKS`); no private data in this tree, so the camera hold stays inert by default |
| `mod/src/engine/down-cam.hpp` + `.cpp` | **new** — native authored down-cam owner with a write-capable camera filter (`safetyhook` at `FUN_141477750` / `exe+0x1477750`); the read-only `+15` observer keeps sampling its result; `t2r-sp-down-cam.txt` opts in, `t2r-no-down-cam.txt` disables |
| `mod/tests/render_camera_core_test.cpp` / `mod/tests/downcam_core_test.cpp` | **new** — standalone C++17 harnesses for the render-camera observer helpers and the down-cam track / blend rules (`RENDER_CAMERA_CORE_TEST_OK` / `DOWNCAM_CORE_TEST_OK`); no game headers |
| `mod/PORTING.md` | mechanisms section: DC mapping, `MSG_*`⇄`NEVT_*` table, toggle/log/hook conventions |
| `mod/FEATURES.md` | data-table column: generator availability; build-191 inventory — 154 direct modules (+3 nested `customize_*`), 12 new headers / 6 private generated rows, deleted `t2r-engine.*`, and `build 191:` flags on every ported row with new work; build-199/200/201 inventory — 156 direct modules, `chat.c` / `loadheap.c`, `chat.h` / `padact.h` + 2 tests, 7 more private generated rows, 11 new toggles and the new wire items, with per-row notes on reworked features |
| `mod/src/engine/loc_table_pl.hpp` | regenerate from `main:tools/ext/loc_pl.h` (build 191: `12-customize`, `13-achievements`, restored lines, Spanish melee skills); keep the registry API unchanged |

## Risks

- **No local build here.** Every gate above needs the user's Windows toolchain (clang-cl + LLVM +
  game install); this environment can write/refactor source and scripts but cannot run the A/B.
- **Netsmooth cutover is unverified in-game.** The pure core has an offline behavioural harness,
  but there is no winmm/exe here to A/B remote-puppet motion against the ext. The retained native
  path only covers an unprimed buffer; watch the `[NETSMOOTH]` 10 s line against the ext's
  `net stats:` (delay, extrap %, snaps, stutter) on a live build and revert the four call sites in
  `net-session.cpp` / `net-replication.cpp` if remote puppets stutter.
- **`main` has diverged (Port build 191 and 199/200/201).** The new ext modules / headers are now
  inventoried in FEATURES.md and §§12/14, but none is ported and the branch is intentionally *not*
  merged (ext/mod casing differs too widely for a text merge). Several already-ported features
  gained new work on `main` (§§12/14), so "ported" statuses must be read with their `build 191:`
  / build-199/200/201 notes; do not treat the wire slots, generated tables or Polish strings here
  as current with `main`. A chat port must keep its HUD box above the native death / end screens
  without reviving the ext's fades, and a pad-activity port must extend the existing AFK core
  rather than add a second detection path.
- **Wire compatibility.** Ported and ext clients share a lobby during coexistence; net opcodes must
  keep their exact byte values, and no port may reuse an ext opcode.
- **Private generators.** Features whose data generator is private cannot be fully ported until the
  generator is available; the stub strategy keeps them compiling, and `FEATURES.md` marks them blocked
  so Phase 4 ordering avoids them.
- **Pad injection is version-sensitive.** The ext's RVAs are pinned to `tlou-ii.exe 1.6.10721`; the
  source build must resolve the call sites by pattern, and re-verify on a game update.
- **Audio device contention.** A `waveOut` mixer inside winmm coexists with the engine's own audio; if
  it causes device conflicts, fall back to the engine's voice API.
- **`mod/widgets/` / `mod/psarc/` are absent here.** The widget/asset half of the mod build cannot
  currently run in this tree; Phase 1 must establish those sources before any UI feature can be built.
