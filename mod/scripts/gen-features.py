#!/usr/bin/env python3
"""Phase 0 of the Great Merge: generate mod/FEATURES.md.

The ext (tools/ext/t2r-ext.c) is a unity build; its include list is the de-facto
feature catalogue.  This script turns that list into a porting inventory:

  * one row per feature module (.c) with a curated domain, priority, dependency
    tags, its t2r-*.txt toggles and where the mod already overlaps;
  * the generated-data headers and which modules need them;
  * the logic / contract headers.

Run from anywhere:  python3 mod/scripts/gen-features.py [> mod/FEATURES.md]

The domain map and overlap map below are curated by hand; re-run after adding
ext modules.  Regenerate whenever the ext's include list changes.
"""
import os, re, sys, collections

HERE = os.path.dirname(os.path.abspath(__file__))
ROOT = os.path.abspath(os.path.join(HERE, "..", ".."))
EXT = os.path.join(ROOT, "tools", "ext")
MAIN = os.path.join(EXT, "t2r-ext.c")
MODSRC = os.path.join(ROOT, "mod", "src")
GENERATED_MD = os.path.join(EXT, "GENERATED.md")

# --- parse the unity-build include list (the feature catalogue) --------------
inc_re = re.compile(r'^[ \t]*#include[ \t]+"([A-Za-z0-9_]+\.(?:c|h))"[ \t]*(?://[ \t]*(.*))?$', re.M)
entries, seen, order = [], {}, []
for m in inc_re.finditer(open(MAIN, encoding="latin-1").read()):
    e = {"file": m.group(1), "comment": (m.group(2) or "").strip()}
    if e["file"] not in seen:
        seen[e["file"]] = e
        order.append(e["file"])
    elif not seen[e["file"]]["comment"] and e["comment"]:
        seen[e["file"]]["comment"] = e["comment"]

modules = [seen[f] for f in order if f.endswith(".c")]
headers = [seen[f] for f in order if f.endswith(".h")]

# --- generated data headers (GENERATED.md) -----------------------------------
gen_names = set()
if os.path.exists(GENERATED_MD):
    for line in open(GENERATED_MD, encoding="utf-8"):
        mm = re.match(r"\|\s*`([A-Za-z0-9_]+\.h)`\s*\|\s*(.*?)\s*\|", line)
        if mm:
            gen_names.add(mm.group(1))

# --- curated domain map (basename without .c) --------------------------------
D = {
    # Melee / close combat
    "ctxdown": "Melee / close combat", "dcounter": "Melee / close combat",
    "glass": "Melee / close combat", "meleeenv": "Melee / close combat",
    "meleefov": "Melee / close combat", "motion": "Melee / close combat",
    "shivkit": "Melee / close combat", "wpnbreak": "Melee / close combat",
    "mv3_anim": "Melee / close combat", "mv3_fx": "Melee / close combat",
    "mv3_glue": "Melee / close combat", "mv3_net": "Melee / close combat",
    "mv3_sim": "Melee / close combat", "mv3_stubs": "Melee / close combat",
    # Executions / paired moves
    "paired": "Executions / paired moves", "pairshift": "Executions / paired moves",
    # Audio (PCM)
    "alert_sting": "Audio (PCM)", "bomb_roll": "Audio (PCM)",
    "downed_music": "Audio (PCM)", "downed_vox": "Audio (PCM)",
    "footsteps": "Audio (PCM)", "pmsfx": "Audio (PCM)",
    "pullout_sting": "Audio (PCM)", "sp_parity": "Audio (PCM)",
    "death_theme": "Audio (PCM)", "exec_beg": "Audio (PCM)",
    "exec_music": "Audio (PCM)", "explus": "Audio (PCM)",
    "intfoley": "Audio (PCM)", "intvox": "Audio (PCM)",
    "execsp": "Audio (PCM)", "shiv_sting": "Audio (PCM)",
    # 2013 gameplay modes
    "backpack": "2013 gameplay modes", "clan13": "2013 gameplay modes",
    "clancard": "2013 gameplay modes", "clanend": "2013 gameplay modes",
    "clanperk": "2013 gameplay modes", "containers": "2013 gameplay modes",
    "expbow2013": "2013 gameplay modes", "explosives2013": "2013 gameplay modes",
    "flame2013": "2013 gameplay modes", "friends13": "2013 gameplay modes",
    "gearup13": "2013 gameplay modes", "gunlimit": "2013 gameplay modes",
    "interrogation": "2013 gameplay modes", "interrogation_hud": "2013 gameplay modes",
    "intwarp": "2013 gameplay modes", "itemspots": "2013 gameplay modes",
    "lms": "2013 gameplay modes", "medkits": "2013 gameplay modes",
    "modepick": "2013 gameplay modes", "nrbox": "2013 gameplay modes",
    "overtime": "2013 gameplay modes", "placedbomb2013": "2013 gameplay modes",
    "rankbadge": "2013 gameplay modes", "revive2013": "2013 gameplay modes",
    "skills": "2013 gameplay modes", "stockpickup": "2013 gameplay modes",
    "supplybox": "2013 gameplay modes", "flashlight": "2013 gameplay modes",
    "gift": "2013 gameplay modes", "helpcall": "2013 gameplay modes",
    "scopeglint": "2013 gameplay modes",
    # UI / HUD / menus
    "death_ui": "UI / HUD / menus", "denynote": "UI / HUD / menus",
    "escscore": "UI / HUD / menus", "kicknote": "UI / HUD / menus",
    "killfeed": "UI / HUD / menus", "launchnote": "UI / HUD / menus",
    "loadseq": "UI / HUD / menus", "notify": "UI / HUD / menus",
    "prompt_anim": "UI / HUD / menus", "radar_box": "UI / HUD / menus",
    "sbteam": "UI / HUD / menus", "titlebg": "UI / HUD / menus",
    # Netcode / sync
    "netsmooth": "Netcode / sync", "netdirect": "Netcode / sync",
    # Match lifecycle
    "afk": "Match lifecycle", "requeue": "Match lifecycle", "notice": "Match lifecycle",
    # Feel & cosmetics
    "bloodbuild": "Feel & cosmetics", "clipfx": "Feel & cosmetics",
    "deathreact": "Feel & cosmetics", "feel": "Feel & cosmetics",
    "immersion": "Feel & cosmetics", "joelmm": "Feel & cosmetics",
    "mpsnow": "Feel & cosmetics", "weather": "Feel & cosmetics",
    "downcam": "Feel & cosmetics",
    # Engine / platform
    "padinject": "Engine / platform",
    # Diagnostics / dev
    "dpadlog": "Diagnostics / dev", "edgeprobe": "Diagnostics / dev",
    "fallprobe": "Diagnostics / dev", "mem_probe": "Diagnostics / dev",
    "memmap": "Diagnostics / dev", "perf_cost": "Diagnostics / dev",
    "rsdiag": "Diagnostics / dev", "settings_probe": "Diagnostics / dev",
    "stall_diag": "Diagnostics / dev", "sub_diag": "Diagnostics / dev",
    "throwtest": "Diagnostics / dev", "bot": "Diagnostics / dev",
    "pairtest": "Diagnostics / dev", "holster_trace": "Diagnostics / dev",
    "visdiag": "Diagnostics / dev",
    # Misc
    "hwid": "Misc", "loadjson": "Misc", "rpcstate": "Misc", "loc": "Misc",
    # Anti-cheat
    "anticheat": "Anti-cheat",
}
# melee_* modules all fall in the melee domain
for m in modules:
    b = m["file"][:-2]
    if b.startswith("melee_"):
        D[b] = "Melee / close combat"

PRI = {
    "Engine / platform": "P1", "Netcode / sync": "P1", "UI / HUD / menus": "P1",
    "Match lifecycle": "P1", "Crash & stability": "P2", "Audio (PCM)": "P2",
    "Feel & cosmetics": "P2", "2013 gameplay modes": "P3", "Misc": "P3",
    "Executions / paired moves": "P4", "Melee / close combat": "P4",
    "Diagnostics / dev": "P5", "Anti-cheat": "P5", "Uncategorised": "P3",
}

OVERLAP = {
    "killfeed": "net/ui/kill-feed.cpp",
    "backpack": ("net/match/backpack-core.hpp, net/match/backpack-track-data.hpp, "
                 "net/match/backpack.{hpp,cpp}, net/protocol/net-protocol.hpp, "
                 "engine/backpack-prop.cpp, engine/armor-rig.cpp, "
                 "tests/backpack_core_test.cpp"),
    "death_ui": "net/ui/net-gui2.cpp", "rankbadge": "net/ui/net-gui2.cpp",
    "skills": "gameplay/perks/*, net/match/skill-sync-core.hpp, net/match/skill-sync.{hpp,cpp}, net/gift/gift-core.hpp, net/protocol/net-protocol.hpp, loader/boot.cpp, net/game/net-replication.cpp, tests/skill_sync_core_test.cpp",
    "supplybox": "net/match/net-player.cpp",
    "medkits": "net/match/net-player.cpp", "itemspots": "net/match/net-player.cpp",
    "containers": ("net/match/containers-core.hpp, net/match/containers.{hpp,cpp}, "
                   "net/protocol/net-protocol.hpp, net/game/net-replication.cpp, "
                   "loader/boot.cpp, tests/containers_core_test.cpp"),
    "stockpickup": "net/match/net-player.cpp",
    "dragon2013": ("net/match/dragon2013-core.hpp, net/match/dragon2013.{hpp,cpp}, "
                   "net/match/hit-rel.cpp, net/protocol/net-protocol.hpp, "
                   "net/game/net-replication.cpp, loader/boot.cpp, "
                   "tests/dragon2013_core_test.cpp"),
    "expbow2013": ("net/match/expbow2013-core.hpp, net/match/expbow2013.{hpp,cpp}, "
                   "net/match/explosives2013.{hpp,cpp}, net/protocol/net-protocol.hpp, "
                   "net/game/net-replication.cpp, loader/boot.cpp, "
                   "tests/expbow2013_core_test.cpp"),
    "explosives2013": ("net/match/explosives2013-core.hpp, net/match/explosives2013.{hpp,cpp}, "
                       "net/match/expbow2013.hpp, net/protocol/net-protocol.hpp, "
                       "net/game/net-replication.cpp, loader/boot.cpp, "
                       "tests/explosives2013_core_test.cpp"),
    "flame2013": ("net/match/flame2013-core.hpp, net/match/flame2013.{hpp,cpp}, "
                  "net/protocol/net-protocol.hpp, net/game/net-replication.cpp, "
                  "loader/boot.cpp, tests/flame2013_core_test.cpp"),
    "flashlight": ("net/match/flashlight-core.hpp, net/match/flashlight.{hpp,cpp}, "
                   "net/protocol/net-protocol.hpp, net/game/net-replication.cpp, "
                   "loader/boot.cpp, tests/flashlight_core_test.cpp"),
    "gearup13": "gameplay/loadout/*", "loadseq": "menu/net-menu.cpp",
    "titlebg": "menu/net-menu.cpp", "netsmooth": "net/anim/*, net/game/net-replication.cpp",
    "netdirect": "net/game/net-replication.cpp", "paired": "net/anim/*",
    "pairshift": "net/anim/*", "hwid": "loader/hwid.cpp", "loc": "net/base/net-common.hpp",
    "outage": "net/online/net-connect.cpp", "rpcstate": "loader/ (launcher IPC)",
    "clan13": ("net/social/clan-page-core.hpp, net/social/clan-page-data.{hpp,cpp}, "
               "net/online/clan-state.{hpp,cpp}, net/ui/net-gui2.cpp, "
               "net/ui/postmatch-screens.{hpp,cpp}, tests/clan_core_test.cpp"),
    "clancard": ("net/social/clancard-core.hpp, net/social/clancard.{hpp,cpp}, "
                 "net/online/clan-state.{hpp,cpp}, net/chat/chat.{hpp,cpp}, "
                 "net/match/match-liveness.hpp, loader/boot.cpp, "
                 "net/game/net-replication.cpp, tests/clancard_core_test.cpp"),
    "clanperk": ("net/social/clanperk-core.hpp, net/social/clanperk.{hpp,cpp}, "
                 "net/social/clancard.hpp, net/online/clan-state.{hpp,cpp}, "
                 "gameplay/loadout/purchase.{hpp,cpp}, net/match/net-player.cpp, "
                 "net/match/downed-bridge.cpp, net/ui/net-gui2.cpp, loader/boot.cpp, "
                 "net/game/net-replication.cpp, tests/clanperk_core_test.cpp"),
    "clanend": ("net/social/clanend-core.hpp, net/social/clanend.{hpp,cpp}, "
                "net/ui/choose.{hpp,cpp}, net/social/clan-page-data.{hpp,cpp}, "
                "net/online/clan-state.hpp, loader/boot.cpp, "
                "net/game/net-replication.cpp, tests/clanend_core_test.cpp"),
    "friends13": "net/ui/*", "modepick": "net/ui/net-gui2.cpp",
    "immersion": ("net/audio/immersion-core.hpp, net/audio/immersion-feel-core.hpp, "
                  "net/audio/immersion-pcm.hpp, net/audio/immersion.{hpp,cpp}, "
                  "net/audio/bomb-roll.cpp, loader/boot.cpp, net/game/net-replication.cpp, "
                  "tests/immersion_core_test.cpp, tests/immersion_feel_core_test.cpp"),
    "joelmm": ("net/match/joelmm-core.hpp, net/match/joelmm.{hpp,cpp}, "
               "loader/boot.cpp, net/game/net-replication.cpp, tests/joelmm_core_test.cpp"),
    "mpsnow": ("net/match/mp-snow-core.hpp, net/match/mp-snow.{hpp,cpp}, "
               "loader/boot.cpp, net/game/net-replication.cpp, tests/mp_snow_core_test.cpp"),
    "weather": ("net/match/weather-core.hpp, net/match/weather-data.hpp, "
                "net/match/weather.{hpp,cpp}, net/protocol/net-protocol.hpp, "
                "net/game/net-replication.cpp, loader/boot.cpp, "
                "tests/weather_core_test.cpp"),
    "shiv_sting": ("net/audio/shivsting-core.hpp, net/audio/shivsting-pcm.hpp, "
                    "net/audio/shivsting.{hpp,cpp}, net/audio/music-hold-bridge.{hpp,cpp}, "
                    "net/audio/music-hold.*, gameplay/stun-lock.*, net/audio/xcam-bridge.*, "
                    "net/ui/death-ui.cpp, loader/boot.cpp, net/game/net-replication.cpp, "
                    "tests/shivsting_core_test.cpp"),
    "sp_parity": ("net/audio/sp-parity-core.hpp, net/audio/sp-parity-data.hpp, "
                   "net/audio/sp-parity.{hpp,cpp}, engine/clipfx-core.hpp, "
                   "engine/clipfx.{hpp,cpp}, net/audio/footsteps.{hpp,cpp}, "
                   "loader/boot.cpp, net/game/net-replication.cpp, "
                   "tests/sp_parity_core_test.cpp"),
    "vintage": ("net/audio/vintage-core.hpp, net/audio/vintage-pcm.hpp, "
                 "net/audio/vintage-data.hpp, net/audio/vintage.{hpp,cpp}, "
                 "engine/pcm.{hpp,cpp}, loader/boot.cpp, net/game/net-replication.cpp, "
                 "tests/vintage_core_test.cpp"),
    "voxchar": ("net/audio/voxchar-core.hpp, net/audio/voxchar.{hpp,cpp}, "
                 "loader/boot.cpp, net/game/net-replication.cpp, "
                 "tests/voxchar_core_test.cpp"),
    "alert_sting": ("net/audio/alertsting-core.hpp, net/audio/alertsting-pcm.hpp, "
                    "net/audio/alertsting.{hpp,cpp}, engine/pcm.cpp"),
    "alert_sting_stun_tone": ("net/audio/stun-tone-core.hpp, net/audio/stun-tone-pcm.hpp, "
                              "net/audio/stun-tone.{hpp,cpp}, engine/pcm.cpp"),
    "alert_sting_crossbow_hud": ("net/audio/crossbow-hud-core.hpp, "
                                 "net/audio/crossbow-hud-pcm.hpp, "
                                 "net/audio/crossbow-hud.{hpp,cpp}, engine/pcm.cpp"),
    "alert_sting_stun_cough": ("net/audio/stun-cough-core.hpp, net/audio/stun-cough-pcm.hpp, "
                               "net/audio/stun-cough.{hpp,cpp}, engine/pcm.cpp"),
    "bomb_roll": ("net/audio/bomb-roll-core.hpp, net/audio/bomb-roll-pcm.hpp, "
                  "net/audio/bomb-roll.{hpp,cpp}, engine/pcm.cpp, loader/boot.cpp, "
                  "net/game/net-replication.cpp, tests/bomb_roll_core_test.cpp"),
    "death_theme": ("net/audio/death-theme-core.hpp, net/audio/death-theme-pcm.hpp, "
                    "net/audio/death-theme.{hpp,cpp}, net/ui/death-ui.{hpp,cpp}, engine/pcm.cpp, "
                    "loader/boot.cpp, net/game/net-replication.cpp, tests/death_theme_core_test.cpp"),
    "downed_music": ("net/audio/downed-music-core.hpp, net/audio/downed-music-pcm.hpp, "
                     "net/audio/downed-music.{hpp,cpp}, net/ui/death-sting.hpp, engine/pcm.cpp, "
                     "loader/boot.cpp, net/game/net-replication.cpp, tests/downed_music_core_test.cpp"),
    "downed_vox": ("net/audio/downed-vox-core.hpp, net/audio/downed-vox-data.hpp, "
                   "net/audio/downed-vox.{hpp,cpp}, loader/boot.cpp, net/game/net-hooks.cpp, "
                   "net/game/net-replication.cpp, tests/downed_vox_core_test.cpp"),
    "exec_beg": ("net/audio/exec-beg-core.hpp, net/audio/exec-beg-data.hpp, "
                 "net/audio/exec-beg.{hpp,cpp}, net/audio/exec-music.hpp, "
                 "net/audio/downed-vox.hpp, net/audio/xcam-bridge.cpp, loader/boot.cpp, "
                 "net/game/net-replication.cpp, tests/exec_beg_core_test.cpp"),
    "exec_music": ("net/audio/exec-music-core.hpp, net/audio/exec-music-pcm.hpp, "
                   "net/audio/exec-music.{hpp,cpp}, net/audio/music-hold.*, "
                   "net/audio/xcam-bridge.cpp, loader/boot.cpp, "
                   "net/game/net-replication.cpp, tests/exec_music_core_test.cpp"),
    "afk": "net/match/afk.cpp, engine/pad.cpp",
    "padinject": "engine/pad.cpp (activity only)",
    "bloodbuild": ("net/match/bloodbuild-core.hpp, net/match/bloodbuild.{hpp,cpp}, "
                   "engine/clipfx.cpp, engine/vfx.cpp, gameplay/ctxdown.cpp, "
                   "gameplay/melee2013.cpp, net/game/net-hooks.cpp, "
                   "net/game/net-replication.cpp, net/audio/intvox.cpp, loader/boot.cpp, "
                   "tests/bloodbuild_core_test.cpp"),
    "clipfx": ("engine/clipfx-core.hpp, engine/clipfx.{hpp,cpp}, "
               "net/game/net-replication.cpp, loader/boot.cpp, tests/clipfx_core_test.cpp"),
    "deathreact": ("net/match/death-react-core.hpp, net/match/death-react.{hpp,cpp}, "
                   "net/protocol/net-protocol.hpp, net/game/net-replication.cpp, "
                   "loader/boot.cpp, tests/death_react_core_test.cpp"),
    "downcam": ("engine/down-cam-core.hpp, engine/down-cam-tracks.hpp, "
                "engine/down-cam.{hpp,cpp}, engine/render-camera.hpp, loader/boot.cpp, "
                "net/game/net-replication.cpp, tests/downcam_core_test.cpp"),
    "feel": ("net/match/feel-core.hpp, net/match/feel.{hpp,cpp}, "
             "net/protocol/net-protocol.hpp, net/game/net-replication.cpp, "
             "loader/boot.cpp, tests/feel_core_test.cpp"),
    # Pinned so the heuristic's "sting" token does not match every audio module.
    "pullout_sting": ("net/audio/pullout-sting-core.hpp, net/audio/pullout-sting-pcm.hpp, "
                      "net/audio/pullout-sting.{hpp,cpp}, "
                      "net/match/melee-pullout-bridge.cpp, net/audio/music-hold.hpp, "
                      "net/audio/vox-effort-core.hpp, net/match/net-player.hpp, "
                      "engine/script.cpp, engine/pcm.cpp, tests/pullout_sting_core_test.cpp"),
    "intfoley": ("net/audio/intfoley-core.hpp, net/audio/intfoley.{hpp,cpp}, "
                 "net/audio/intvox.hpp, net/audio/explus-core.hpp, "
                 "net/audio/explus.cpp, net/anim/paired.hpp, loader/boot.cpp, "
                 "net/game/net-replication.cpp, tests/intfoley_core_test.cpp"),
    "intvox": ("net/audio/intvox-core.hpp, net/audio/intvox-data.hpp, "
               "net/audio/intvox.{hpp,cpp}, net/audio/intfoley.hpp, "
               "net/audio/vox-effort-core.hpp, net/match/net-player.hpp, "
               "net/ui/customize-compose.cpp, gameplay/melee2013.cpp, "
               "net/anim/paired.hpp, loader/boot.cpp, net/game/net-replication.cpp, "
               "tests/intvox_core_test.cpp, scripts/gen-intvox-data.py"),
    "pmsfx": ("net/audio/pmsfx-core.hpp, net/audio/pmsfx-data.hpp, "
              "net/audio/pmsfx.{hpp,cpp}, net/ui/postmatch-screens.cpp, "
              "net/game/net-replication.cpp, engine/pcm.cpp, tests/pmsfx_core_test.cpp"),
}

# Porting status, curated by hand: the per-feature workflow adds the module here once its
# behaviour is ported into mod/ (see mod/PHASE1.md). A ported module keeps its ext sidecar
# toggles until cutover, so the ext still runs it as the bridge.
STATUS = {
    "notice": "ported", "scopeglint": "ported", "notify": "ported",
    "denynote": "ported", "glass": "ported",
    # shiv_sting is native-owned: paired producer, pure core, DC music sink and the
    # death-edge Cut are wired; only private PCM stays behind TO1_SHIV_STING_PCM + shim.
    # alert_sting.c's four subfeatures are tracked separately: alert sting, stun tone,
    # crossbow HUD and stun cough each own a pure core plus a data-gated sink.
    "shiv_sting": "completed", "alert_sting": "completed",
    # sp_parity / vintage / voxchar are native sole owners with pure cores: mesh-config
    # swaps + Agility quiet / sound census, the Part I rifle shot with a guarded bolt
    # carrier, and the SetCharacter faction fallback. Private PCM / generated data,
    # clipfx's native FireEffect watch now covers the ext's event-record hook; private PCM /
    # generated data and live A/B remain honest gaps; see FEATURES.md.
    "sp_parity": "completed", "vintage": "completed", "voxchar": "completed",
    "alert_sting_stun_tone": "ported",
    "alert_sting_crossbow_hud": "ported",
    "alert_sting_stun_cough": "ported",
    # immersion.c's near-miss producer is fully native (shot-ray wire, atomic ring / pending /
    # hit-cancel state, two-ray LOS, pan / RNG / gain and the alert-sting handoff); its
    # private whizz waves stay behind TO1_BULLET_BY_PCM. FEATURES.md keeps it as a split row
    # because it is an Audio (PCM) producer, while the remaining breath / effort + SP-feel
    # scope is a Feel & cosmetics owner in the main row. Both are now native.
    "immersion_near_miss": "completed",
    # The four remaining stealth / audio modules now have native sole owners with
    # pure cores and guarded private-data sinks: bomb-roll (throw-projectile hook,
    # per-frame impact / roll tracker), death-theme (drone armed on the death-sting
    # edge, sidechained and cut on respawn), downed-music (four-stage bleed-out
    # crossfade with the death-sting duck) and downed-vox (downed cadences and
    # headshot gargles). groan / breath line selection stays inert until the
    # private faction / look / voice mapping is supplied; see FEATURES.md notes.
    "bomb_roll": "completed", "death_theme": "completed",
    "downed_music": "completed", "downed_vox": "completed",
    # exec_music is now a concrete native PCM owner (the xcam bridge picks the
    # cue and SetDuck exposes the duck seam to exec_beg). exec_beg owns the plea
    # state machine; the paired-melee feed is live on the engine effort-event
    # fallback with native female effort-SID overrides, while the gun / finisher
    # producers and the private VXG tables are still absent.
    "exec_beg": "completed", "exec_music": "completed",
    # execsp / explus / footsteps / intfoley / intvox / pmsfx / pullout_sting are
    # now native sole owners: each has a pure core and a live producer / owner.
    # Generated timelines / PCM blobs are still absent in this tree (the
    # TO1_*_DATA / TO1_*_PCM builds stay inert). Peer-skill (MSG_SK_SYNC 0x50),
    # slowdown, ground / vertical gait and female effort-SID feeds are native
    # producers for footsteps / explus / execsp / exec_beg; intvox feeds
    # intfoley's SetLine seam, pmsfx hooks the native post-match page, and the
    # native pull-out bridge drives pullout_sting with a verified puppet handle.
    # Pullout also owns g_xcam_fov_mul, replays the measured PS32 shake curve
    # beside the engine clip, and gates its riser / decay behind
    # TO1_PULLOUT_STING_PCM. FEATURES.md notes the private-data gaps; the core
    # rules and recipe / voice seams are complete.
    "execsp": "completed", "explus": "completed",
    "footsteps": "completed", "intfoley": "completed",
    "intvox": "completed", "pmsfx": "completed",
    "pullout_sting": "completed",
    # skills.c's MSG_SK_SYNC 0x50 producer is native (active-loadout rows,
    # effective Agility byte, ext validation and freshness), but the rest of the
    # 2013 survival-skill effects are still not ported, so the module stays in
    # progress.
    "skills": "in progress",
    # The AFK watchdog + the pad-activity dependency are ported (net/match/afk,
    # engine/pad); the JIP 0xE3 report path, g_srvTestFlags and the bot-injection
    # counters are still gated, so it is in progress, not ported.
    "afk": "in progress",
    # Refined scope: the MSG_BACKPACK phase wire, the BPT/BPTR track, the puppet prop
    # state machine, the own-side bag hand-off, the engine prop spawn (BpSpawnReal +
    # the bp_pick detour, so the animated TAB prop is reachable), the per-look TAB prop
    # table (BP_PROP_LOOKS / BpTables / BpLookProp / BpPlayerLook), the weapon reparent /
    # attach hooks (ext BpReparentHook / BpAttachHook; the mod hooks the two engine
    # FUNCTION BODIES where the ext hooked 12 call sites) and the ps57 put-away-refusal
    # recovery are all native owners. Build 199 adds the pure stance core: the 13-byte
    # phase message (legacy 12-byte senders decode as stand), sampling / follow, outro
    # thresholds, 12 stance-keyed track rows and puppet clip / loop switching. The
    # armour rig's per-frame DRIVER, g_flSpawnStr and per-look faction prop art stay
    # gated/dropped (the puppet body craft clip belongs to net/anim), and bp_track.h seeds
    # stay behind TO1_BP_TRACK_DATA / a private generated header; see FEATURES.md.
    "backpack": "completed",
    # clan13's data and No Return frame / page logic are complete in bridge mode: the pure
    # core owns the frame / geometry constants, ask order, retry / section-5 rules, awards,
    # sidecars, grid / row clipping and the PostWon / PostMapName / ScoreboardAdvance
    # producers; the native asker owns 0xB6 / 0xB7 with SetTab plus the PostAskDay() latch,
    # and BeginMatchOver() latches won / map. The to1/clan13x scoreboard is sequenced / filled
    # / driven by the mod (adopting an ext push, never duplicating it), while the five-tab
    # to1/clan13 widget push / render stays ext-owned (no mod/widgets or psarc here, so the
    # anim-group.mst2.* writes are inert until a private pak supplies page JSON).
    "clan13": "completed",
    # The three sibling 2013 clan modules are native owners with pure cores, standalone
    # tests and boot / reset wiring, yielding to t2r-ext and to a missing private GUI pak:
    # clancard's spawn-only perk pop + ESC CLAN NEWS rows (chat owns the slot when its
    # panel exists), clanperk's spawn help / report counters (PCM voice absent, stamina
    # and gear-up rows are producer seams), and clanend's side-stage takeover / roll call
    # / rank + stats pacing (private stroke tables and clanend.pcm absent, journal push
    # behind IS_PAGE_ON_STACK). None writes an ext sidecar or renumbers a wire opcode.
    "clancard": "completed", "clanperk": "completed", "clanend": "completed",
    # These five feel / cosmetics modules are now native sole owners with pure cores and
    # wired producers, hooks and pinned wire receives. Private generated data stays behind
    # guarded headers (T2R_DATA_CTX_FX, TO1_DATA_DOWN_CAM_TRACKS, deathreact burn assets),
    # so those branches are inert without it; no ext toggle is flipped, state resets with
    # the match and every entry yields while the ext is loaded. The paired-move engine
    # gates (net/match/paired-hooks.cpp), the exec-gore producer (net/match/exec-gore.cpp)
    # and the SfxProcess joint fallback (engine/clipfx.cpp) are native too; only the
    # private gunexec_aim.h producer and live-A/B gaps remain.
    "bloodbuild": "completed", "clipfx": "completed", "deathreact": "completed",
    "downcam": "completed", "feel": "completed",
    # The remaining Feel & cosmetics ext modules now have native sole owners with pure
    # cores, standalone tests, boot tick / session reset wiring and pinned wire receive:
    # immersion's breath voice + health / stun / end-duck layers, Joel MM, MP snow and
    # the host-timed blizzard (NEVT_WEATHER 0xAC). Generated / private data stays behind
    # guarded headers (TO1_SP_HUD_PCM, JOELMM_BUILT, T2R_MP_SNOW_BUILT,
    # weather-data.hpp), so those branches are inert in the baseline build. The blizzard's
    # doorway fog shift, wind pin and region-bed hooks are live, using the native render
    # camera, pinned safetyhook RVAs and producer / generated door and hold tables.
    # Sidecars stay read-only and every entry yields while the ext is loaded. See
    # FEATURES.md for the honest gaps.
    "immersion": "completed", "joelmm": "completed",
    "mpsnow": "completed", "weather": "completed",
    # The six 2013 gameplay modules are native sole owners with pure cores, standalone
    # tests, ext-exact wire pins and boot / reset wiring. Containers needs an explicit
    # RegisterMap because generated containers.h is absent (and is opt-in despite the
    # stale ext header comment); flashlight is opt-in via t2r-flashlight-on.txt despite
    # stale docs naming t2r-no-flashlight.txt. Dragon burn ticks enter through the native
    # hit-rel SendHit seam, and expbow's Launcher bursts feed explosives' separate ring.
    # Flashlight winmm / define / pool writes and flame's npc-fire hook fail closed on a
    # prologue / object mismatch; absent widget / carrier assets stay inert. No toggle is
    # written and every entry yields to t2r-ext.dll. Live A/B remains unavailable here.
    "containers": "completed", "dragon2013": "completed",
    "expbow2013": "completed", "explosives2013": "completed",
    "flame2013": "completed", "flashlight": "completed",
}

# Curated notes for the logic / contract headers (the header table has no status column;
# append a port note for the ones already folded into mod/).
HEADER_NOTE = {
    "blade_sfx.h": " -- ported into net/audio/bladesfx.* (data gated on T2R_DATA_T2BLADE)",
}

mod_files = []
for dp, _, fs in os.walk(MODSRC):
    for f in fs:
        mod_files.append(os.path.relpath(os.path.join(dp, f), MODSRC))

def overlap_of(base):
    if base in OVERLAP:
        return OVERLAP[base]
    toks = [t for t in re.split(r"[_\-]", base) if len(t) > 3]
    hits = []
    for mf in mod_files:
        low = mf.lower()
        stem = os.path.splitext(os.path.basename(mf))[0].lower()
        if base.lower() == stem or any(t in low for t in toks):
            hits.append(mf)
    return ", ".join(hits[:3]) if hits else ""

def toggles_for(base):
    togs = set()
    for ext in (".c", ".h"):
        p = os.path.join(EXT, base + ext)
        if os.path.exists(p):
            togs |= set(re.findall(r"t2r-[a-z0-9-]+\.txt", open(p, encoding="latin-1").read()))
    return sorted(togs)

MECH = [
    ("net", r"\bMSG_[A-Z0-9_]+|net_send|t2r_send|SqPush|g_sq\b"),
    ("audio", r"waveOut|\.pcm|\bPCM\b|Mixer|mixer"),
    ("widget", r"widget|SID\(\"canvas|hudRoot|MenuStack"),
    ("camera", r"\bcamera\b|\bcam\b"),
    ("pad", r"joypad|\bpad\b"),
    ("hook", r"VirtualProtect|\bhook|Hook|KfPatch"),
]

def deps_of(base):
    p = os.path.join(EXT, base + ".c")
    s = open(p, encoding="latin-1").read() if os.path.exists(p) else ""
    tags = [name for name, pat in MECH if re.search(pat, s)]
    data = sorted(set(re.findall(r'#include "([a-z0-9_]+\.h)"', s)) & gen_names)
    if data:
        tags.append("data")
    return tags, data

# data-header -> modules that include it (inverted index)
data_users = collections.defaultdict(list)
for m in modules:
    base = m["file"][:-2]
    p = os.path.join(EXT, base + ".c")
    if not os.path.exists(p):
        continue
    for h in set(re.findall(r'#include "([a-z0-9_]+\.h)"', open(p, encoding="latin-1").read())):
        data_users[h].append(base)

rows = []
for m in modules:
    base = m["file"][:-2]
    dom = D.get(base, "Uncategorised")
    tags, data = deps_of(base)
    rows.append({
        "module": m["file"], "base": base, "feature": m["comment"], "domain": dom,
        "pri": PRI.get(dom, "P3"), "deps": ", ".join(tags), "ndata": len(data),
        "toggles": toggles_for(base), "overlap": overlap_of(base),
        "status": STATUS.get(base, "not started"),
    })

# The unity build lists immersion.c once, but FEATURES.md tracks two separate scopes:
# the near-miss shot-ray producer (Audio / PCM) and the breath / effort + SP-feel owner
# (Feel & cosmetics). Both are ported; keep the split here so regeneration preserves
# both statuses and the near-miss row's pinned 0xAF wire notes.
for r in rows:
    if r["base"] == "immersion":
        rows.append({
            "module": "immersion.c (near miss)",
            "base": "immersion_near_miss",
            "feature": ("enemy shot passes within 2.5 m of our head without hitting: replicated "
                        "shot line (MSG_SHOTRAY 0xAF / NEVT_SHOTRAY), 120 ms hit-cancelled whizz "
                        "+ alert sting; whizz waves are private sp_bullet_by.h data"),
            "domain": "Audio (PCM)", "pri": PRI["Audio (PCM)"],
            "deps": "net, audio, camera, data",
            "ndata": r["ndata"],
            "toggles": ["t2r-no-shotray.txt", "t2r-no-near-miss.txt"],
            "overlap": ("net/audio/near-miss-core.hpp, net/audio/near-miss-pcm.hpp, "
                        "net/audio/near-miss.{hpp,cpp}, net/protocol/net-protocol.hpp, "
                        "net/game/net-replication.cpp, net/game/net-hooks.cpp, loader/boot.cpp, "
                        "tests/near_miss_core_test.cpp"),
            "status": STATUS.get("immersion_near_miss", "not started"),
        })
        r["status"] = STATUS.get("immersion", "not started")
        break

# alert_sting.c contains four independent audio subfeatures. FEATURES.md tracks them as
# separate rows so their cores, guarded data headers and wire feeds are auditable without
# marking the still-private PCM blobs as shipped.
for r in rows:
    if r["base"] == "alert_sting":
        r["feature"] = ("shot at us out of the quiet / back-shiv victim starts the delayed "
                        "alert sting; calm freshness + quiet window, 100 ms recheck and the 6 s "
                        "gap are owned natively; private stereo PCM stays behind "
                        "TO1_ALERT_STING_PCM")
        for key, module, feature, deps in (
            ("alert_sting_stun_tone", "alert_sting.c (stun tone)",
             "enemy stun-bomb burst within the 4.25 m (2013) radius starts the 3.45 s "
             "concussion bed before the stun is judged; local stun confirms it, otherwise "
             "an unconfirmed bed fades in 150 ms; private stun_tone / stun_ring PCM",
             "net, audio, hook, data"),
            ("alert_sting_crossbow_hud", "alert_sting.c (crossbow HUD)",
             "a crossbow bolt stuck in us replays the impact, pulses every XBP period and "
             "plays the pulled-out cue; fed by the local crossbow-damage hook and MSG_XBOLT "
             "0x6E; private xbow_hud PCM",
             "net, audio, hook, data"),
            ("alert_sting_stun_cough", "alert_sting.c (stun cough)",
             "our stun coughs are muffled 2-D; a stunned peer's puppet coughs in 3-D at "
             "1150 ms on its MSG_STUNNED 0x45 stamp, gender-picked without repeats; "
             "private stun_cough PCM",
             "net, audio, hook, data"),
        ):
            rows.append({
                "module": module,
                "base": key,
                "feature": feature,
                "domain": "Audio (PCM)", "pri": PRI["Audio (PCM)"],
                "deps": deps,
                "ndata": r["ndata"],
                "toggles": [],
                "overlap": OVERLAP[key],
                "status": STATUS.get(key, "not started"),
            })
        break

# The four remaining stealth / audio owners are hand-curated here as well, so a
# future regeneration keeps the native-owner descriptions instead of falling back
# to the short ext comment and the token-guess overlap.
AUDIO_DETAIL = {
    "bomb_roll": (
        "thrown bombs: native impact / bounce / roll waves from the per-frame position "
        "(DC throw-projectile hook, 12-row tracker, TO1_BOMB_ROLL_PCM)",
        "audio, hook, data",
    ),
    "death_theme": (
        "death screen drone: TLOU2 SP bed armed on the death-sting edge, crossfade-looped, "
        "sidechain ducked, cut on respawn (TO1_DEATH_DRONE_PCM)",
        "audio, data",
    ),
    "downed_music": (
        "downed music: four TLOU2 SP layers crossfaded by the bleed-out fraction, darker "
        "toward bleed-out, with a death tail and sting duck (TO1_DOWNED_MUSIC_PCM)",
        "net, audio, data",
    ),
    "downed_vox": (
        "downed players groan / struggle and headshot gargles from engine effort events, "
        "every client for every downed body (TO1_DOWNED_VOX_DATA)",
        "net, audio, data",
    ),
    "exec_beg": (
        "execution begging: the victim's adrenaline plea cut by the shot, bullet-hit "
        "grunts, silence on the death shot (engine effort events / gated VXG records)",
        "audio, data",
    ),
    "exec_music": (
        "execution victim music: five TLOU2 cues picked on the paired-move edge, "
        "phase-matched to the death screen, faded and held around the cue",
        "audio, data",
    ),
}
for r in rows:
    detail = AUDIO_DETAIL.get(r["base"])
    if detail:
        r["feature"], r["deps"] = detail
        r["overlap"] = OVERLAP[r["base"]]

# Keep the native-owner descriptions for the feel / cosmetics rows when the ext's short
# comments (downcam is just "—") are regenerated; pure cores and guarded data stay documented
# in FEATURES.md, not guessed from token matches.
FEEL_DETAIL = {
    "clipfx": (
        "TLOU2 clip part-effect events through the engine's event path (blood of the "
        "takedown clips, SP-exact), watched natively at FireEffect",
        "audio, pad, hook",
    ),
    "deathreact": (
        "directional TLOU2 death clips: a downed player shot dead / a standing player "
        "killed by the Military Sniper, with the pinned 0x72 peer announcement",
        "net, audio, hook, data",
    ),
    "downcam": (
        "authored SP down-cam: pick the downed body, hold it, spring the lens and blend "
        "the final render camera back (TO1_DATA_DOWN_CAM_TRACKS)",
        "camera, hook, data",
    ),
    "feel": (
        "TLOU2 SP feel: blood trail + pools, wounded gait, walk key and visual-only "
        "additive hit reactions (0x73)",
        "net, camera, pad",
    ),
    "immersion": (
        "SP breath / effort voice for our player (sprint recover, wounded, heal, stealth, "
        "throw) plus health screen, stun blur, heartbeat / tinnitus and end-duck mix",
        "net, audio, camera, hook, data",
    ),
    "joelmm": (
        "Joel locomotion for male looks: switches the pose-database sid in the resident "
        "motion-matching settings (inert until JOELMM_BUILT / the Joel paks ship)",
        "hook, data",
    ),
    "mpsnow": (
        "snow on the winter map characters (inert until T2R_MP_SNOW_BUILT / the re-pointed "
        "material tables ship; force / off sidecars stay read-only)",
        "camera, data",
    ),
    "weather": (
        "random winter blizzard: SP's three blizzard render layers, doorway fog "
        "shift, (1,0) wind pin and storm wind beds, host-timed "
        "(MSG_WEATHER 0xAC / NEVT_WEATHER 0xAC), eased over 20 s",
        "net, camera, hook, data",
    ),
}
for r in rows:
    detail = FEEL_DETAIL.get(r["base"])
    if detail:
        r["feature"], r["deps"] = detail
        r["overlap"] = OVERLAP[r["base"]]

def cell(s):
    return (s or "—").replace("|", "\\|")

out = []
w = out.append
w("# Feature inventory — the Great Merge (Phase 0)\n")
w("The client's feature set lives in the extension (`tools/ext/t2r-ext.c`, a unity build that")
w("`#include`s 135 sibling modules). The Great Merge ports each **feature** into `mod/` source —")
w("the C is the behavioural reference, not the code being moved. This file is the control surface:")
w("one row per module, its domain, its dependency footprint, its `t2r-*.txt` toggles and where the")
w("mod already overlaps.\n")
w("Generated by `mod/scripts/gen-features.py` from the ext's include list + `tools/ext/GENERATED.md`.")
w("Domain / overlap / status maps are curated by hand. Re-run after the ext's module list changes.\n")
w("**Legend** — `Pri`: P1 first … P5 last. `Deps`: mechanism tags the module uses "
  "(`net`, `audio`, `widget`, `camera`, `pad`, `hook`) plus `data` when it needs generated headers. "
  "`Toggles`: count of `t2r-*.txt` switches the module reads. `Mod overlap`: existing mod code the "
  "port should extend. `Status`: `not started` / `in progress` / `ported` / `completed` / `dropped`; "
  "`completed` is the final native-owner state (`ported` remains a legacy alias).\n")

w("## Summary\n")
by_dom = collections.Counter(r["domain"] for r in rows)
w("| Domain | Modules | Priority |")
w("|---|---|---|")
for dom, n in sorted(by_dom.items(), key=lambda kv: (PRI.get(kv[0], "P3"), kv[0])):
    w(f"| {dom} | {n} | {PRI.get(dom, 'P3')} |")
w(f"| **Total** | **{len(rows)}** | |")
w("")
w(f"- Generated data headers referenced: **{len(gen_names)}**; "
  f"logic/contract headers: **{len(headers) - len([h for h in headers if h['file'] in gen_names])}**.")
w(f"- Modules with mod overlap: **{sum(1 for r in rows if r['overlap'])}**; "
  f"modules with toggles: **{sum(1 for r in rows if r['toggles'])}**.")
w("")

w("## Feature modules\n")
w("| Module | Feature | Domain | Pri | Deps | Toggles | Mod overlap | Status |")
w("|---|---|---|---|---|---|---|---|")
for r in sorted(rows, key=lambda r: (PRI.get(r["domain"], "P3"), r["domain"], r["module"])):
    tog = f"{len(r['toggles'])}" + (f" e.g. `{r['toggles'][0]}`" if r["toggles"] else "")
    w(f"| `{r['module']}` | {cell(r['feature'])} | {r['domain']} | {r['pri']} | "
      f"{cell(r['deps'])} | {cell(tog)} | {cell(r['overlap'])} | {r['status']} |")
w("")

w("## Generated data headers\n")
w("Game-derived; not committed. Porting a data-driven feature means wiring its generator into the "
  "mod build too. `Used by` lists the feature modules that include it.\n")
w("| Header | Generator | Used by |")
w("|---|---|---|")
for h in sorted(h for h in gen_names):
    gen = ""
    if os.path.exists(GENERATED_MD):
        for line in open(GENERATED_MD, encoding="utf-8"):
            mm = re.match(r"\|\s*`" + re.escape(h) + r"`\s*\|\s*(.*?)\s*\|", line)
            if mm:
                gen = mm.group(1)
                break
    users = data_users.get(h, [])
    w(f"| `{h}` | {cell(gen)} | {cell(', '.join(f'`{u}`' for u in users))} |")
w("")

logic = [h for h in headers if h["file"] not in gen_names]
w("## Logic / contract headers\n")
w("Included directly by the unity build; carry code or a contract, not bulk data.\n")
w("| Header | Note |")
w("|---|---|")
for h in sorted(logic, key=lambda h: h["file"]):
    note = h["comment"] + HEADER_NOTE.get(h["file"], "")
    w(f"| `{h['file']}` | {cell(note)} |")
w("")

sys.stdout.write("\n".join(out) + "\n")
