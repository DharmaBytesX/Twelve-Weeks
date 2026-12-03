/**
 * @file Full Play orchestration: preflight, install, launch and window watching.
 */
'use strict';

const fs = require('fs');
const path = require('path');
const { spawn } = require('child_process');
const linux = require('../linux');
const PS = require('../../src/playstate');
const upd = require('../update');
const spmode = require('../spmode');
const health = require('../health');
const { run, exists, readTrim, noProgress } = require('./util');
const { ctx, testHooks, startedPids } = require('./state');
const { cleanName, nameToken } = require('./identity');
const { isGameDir, exeBuild, gameStore, chooseGameExe, STEAM_APP_ID, EXE_BUILDS } = require('./discovery');
const { setDllTarget, verifyWinmm } = require('./dll');
const { resolveServer, probeServer } = require('./server');
const { startRelay, LINK_URL } = require('./wslink');
const { installMod, clientHasVariant, syncFeatureFlags, modCurrent, missingModFiles, writeToken, listFiles } = require('./install');
const { psGameProcs, gameProcDetails, killProc, killSteamHelpers, spTopUp } = require('./processes');
const { quarantineForeignFiles } = require('./quarantine');
const {
  steamGate,
  STEAM_MSG,
  STEAM_LOGIN_MSG,
  steamRunning,
  steamLoggedIn,
  startSteamHelper,
  playerName,
  startFailure,
} = require('./steam');
const presence = require('../rpc/presence'); // Discord Rich Presence (lib/rpc, OmegaMan)

// PLAY SINGLEPLAYER: the plain game with no mod, no Steam helper, no daemon, no server probe. Windows starts the same tlou-ii.exe MP starts
// (spawnGameExe; not through steam://); Linux keeps steam://rungameid/<appid> (Proton needs Steam to start it).
// opts: { cfg: {game_dir}, openUrl(url) -> Promise (Linux), platform, linuxDeps, log, progress, noWait }. Never installs or writes anything into the game folder.
/**
 * Launch the plain single-player executable without the mod or helper.
 * @param {object} opts
 * @returns {Promise<object>}
 */
async function playSingleplayer(opts) {
  const { cfg, log } = opts;
  const plat = opts.platform || process.platform;
  ctx.plat = plat;
  ctx.deps = opts.linuxDeps || {};
  if (!(await steamGate(plat)).running) throw new Error(STEAM_MSG);
  if (!cfg.game_dir) throw new Error('The game folder is not set. Pick it in Settings > Game.');
  if (!isGameDir(cfg.game_dir))
    throw new Error(
      `tlou-ii.exe was not found in ${cfg.game_dir} (moved, renamed, or removed by an antivirus). Pick the game folder again in Settings > Game, or verify the game files in Steam.`,
    );
  if ((await psGameProcs()).length) throw new Error('The game is already running. Close it first.');
  // the same exe MP starts: tlou-ii-l.exe on a CPU without AVX2 (Steam's own launcher does the same)
  ctx.exe = plat === 'win32' ? await chooseGameExe(cfg.game_dir, cfg, { plat }) : null;
  const progress = opts.progress || noProgress;
  // base-mod leftovers of an install that is already in SP mode are parked first (no game process runs here: checked just above)
  try {
    const t = await spTopUp(cfg.game_dir, true);
    if (t.moved && log)
      log(
        `SWITCH TO SP: ${t.moved} leftover mod entries moved to ${spmode.disabledDir(cfg.game_dir)} (${t.files.join(', ')})`,
      );
  } catch (e) {
    if (log) log('SP top-up: ' + e.message);
  }
  if (spmode.modInGame(cfg.game_dir, (f) => verifyWinmm(f, 0)))
    throw new Error(
      'The mod files are in the game folder again, so the game would start with the mod. Press SWITCH TO MP, then SWITCH TO SP again.',
    );
  progress({
    phase: 'play-window',
    label: 'Starting the game (the first start after an update can take a minute)',
    unit: 'time',
    done: 0,
    total: 0,
  });
  // Vanilla game: the launcher hands presence over completely and shows nothing itself, so only the game can publish an activity.
  presence.started(cfg.game_dir);
  await presence.vanilla();
  let url = null,
    w;
  try {
    if (plat === 'win32') {
      const exe = path.join(cfg.game_dir, ctx.exe.name);
      if (!testHooks.spawn)
        await run('reg', [
          'add',
          'HKCU\\Software\\Naughty Dog\\The Last of Us Part II',
          '/v',
          'ShowLauncher',
          '/t',
          'REG_DWORD',
          '/d',
          '0',
          '/f',
        ]); // same as MP
      opts.log(`Starting the plain game (single player): ${exe} (${ctx.exe.why})`);
      const spawnedAt = Date.now();
      await spawnGameExe(cfg);
      w = await awaitGameStart(opts, progress, opts.log, null, spawnedAt);
    } else {
      url = spmode.steamUrl(STEAM_APP_ID);
      opts.log(`Starting the plain game (single player) through Steam: ${url}`);
      await opts.openUrl(url);
      w = opts.noWait
        ? { windowUp: false, exited: false, waitedMs: 0 }
        : await waitForGameWindow({
            progress,
            requireSeen: true,
            timeoutMs: opts.windowTimeoutMs || 240000,
            pollMs: (opts.linuxDeps || {}).pollMs || 1500,
          });
    }
    if (w.windowUp) opts.log(`Game window up after ${Math.round(w.waitedMs / 1000)} s.`);
    else if (w.exited)
      throw new Error(health.NEXT_STEPS.replace('press Play again', 'press PLAY SINGLEPLAYER again'));
    else
      opts.log(
        `No game window after ${Math.round(w.waitedMs / 1000)} s - still waiting in the background (is Steam asking for a login or an update?).`,
      );
    return { windowUp: w.windowUp, url };
  } catch (e) {
    await presence.ended();
    throw e;
  }
}

const START_LABEL = 'Starting the game (the first start after an update can take a minute)';
const STEAM_STARTING_LABEL =
  'Steam is starting the game - if a Steam window or dialog is open (install step, cloud sync), finish it';
const STEAM_STARTING_LOG =
  'The game process is alive but shows no window yet. Steam is probably running a first-start step (install script, cloud sync, EULA): if a Steam window or dialog is open, finish it - the launcher keeps waiting.';
// The mod's ext (t2r-ext.dll) opens t2r-ext.log in the game folder at its first game tick: a write after `sinceMs` = "mod loaded and the
// game runs". t2r-ext-boot.txt does not count: it is written from DllMain, before the game has done anything .
//  : after the first MP session a player's game started as plain single player five times in a row (window up, no t2r-ext-boot.txt line, no
// ext log) and the launcher said nothing. A game window does not prove the mod loaded: watch the boot trail / ext log for a while after the start and,
// when nothing was written, log WHICH mod files the game folder holds (so a report shows the cause) and say so. Never ends or restarts anything.
function modFilesSnapshot(gameDir) {
  const out = [];
  const one = (n) => {
    try {
      const st = fs.statSync(path.join(gameDir, n));
      out.push(`${n} ${st.isDirectory() ? 'dir' : st.size + ' B'}`);
    } catch {
      out.push(`${n} MISSING`);
    }
  };
  for (const n of ['winmm.dll', 't2r-ext.dll', 't2r-version.txt', 'modloader.asi', 'mods', 'tlou-ii-mp.psarc', 'winmm.dll.t2r-original', 'version.dll', 'Factions2-disabled'])
    one(n);
  return out.join(', ');
}
function modBootedSince(gameDir, sinceMs) {
  for (const n of ['t2r-ext-boot.txt', 't2r-ext.log']) {
    try {
      if (fs.statSync(path.join(gameDir, n)).mtimeMs >= sinceMs) return true;
    } catch {}
  }
  return false;
}
// Reports : the game this launcher started closed right away, Steam started the game again by itself,
// and that copy showed the plain single-player menu with every mod file in place - until the player fully restarted Steam. All three had
// used ADD TO STEAM (which restarts Steam) before. The warning now also logs which process runs (exe, command line, parent, the winmm.dll it
// loaded) and, through onMissing, tells the player what to do: a game Steam started by itself -> exit Steam completely and start it again.
/**
 * Describe the running game processes in one log line each.
 * @param {Array<object>} list from gameProcDetails
 * @returns {string[]}
 */
function describeGameProcs(list) {
  return list.map(
    (p) =>
      `game process: pid ${p.pid} (${startedPids.has(p.pid) ? 'started by this launcher' : 'NOT started by this launcher'}) exe ${p.exe || '?'} | command line ${p.cmd || '?'} | parent ${p.parent || '?'} (pid ${p.ppid}${p.parentExe ? ', ' + p.parentExe : ''}) | winmm.dll ${p.winmm === '?' ? 'not readable' : p.winmm || 'NOT LOADED'}`,
  );
}
function watchModLoad({ gameDir, spawnedAt, log, relaunched = false, onMissing = null, waitMs = 90000, pollMs = 3000 }) {
  const t0 = Date.now();
  const tick = async () => {
    try {
      if (modBootedSince(gameDir, spawnedAt - 2000)) return;
      if (Date.now() - t0 < waitMs) return void setTimeout(tick, pollMs).unref();
      log(
        `WARNING: the game is running but the mod did not load (no t2r-ext-boot.txt / t2r-ext.log write ${Math.round(waitMs / 1000)} s after the start) - it is probably showing the plain single-player menu. Game folder: ${modFilesSnapshot(gameDir)}. Press Verify / Repair in Settings > Files, then Play again.`,
      );
      const procs = await gameProcDetails();
      for (const l of describeGameProcs(procs)) log(l);
      const steamStarted = relaunched || procs.some((p) => !startedPids.has(p.pid));
      if (steamStarted)
        log(
          "The game that runs was started by Steam, not by this launcher (the launcher's own start closed right away). Fix that worked for players: close the game, exit Steam completely (Steam menu > Exit), start Steam, wait until it is signed in, then press Play.",
        );
      if (onMissing) await onMissing({ steamStarted });
    } catch {}
  };
  setTimeout(tick, pollMs).unref();
}

/**
 * Check whether the mod logged activity after a timestamp.
 * @param {string} gameDir
 * @param {number} sinceMs
 * @returns {boolean}
 */
function modLoadedSince(gameDir, sinceMs) {
  try {
    const st = fs.statSync(path.join(gameDir, 't2r-ext.log'));
    return st.mtimeMs >= sinceMs && st.size > 0;
  } catch {
    return false;
  }
}

// After the game exe was spawned: wait for its window or for the mod to load. A Steam-licensed exe started directly exits and Steam starts it again
// (DeSyncc). A restarted process that stays alive without a window is NOT a startup crash (first-launch step after a Steam verify):
// it is waited for up to opts.steamWaitMs (5 min) with a clear status. Only a process that exits without the mod ever loading is a failure.
// -> { windowUp, exited, waitedMs, modLoaded? }
/**
 * Wait for a launched game to reach a usable state.
 * @param {object} opts
 * @param {Function} progress
 * @param {Function} log
 * @param {string} gameDir
 * @param {number} spawnedAt
 * @returns {Promise<object>}
 */
async function awaitGameStart(opts, progress, log, gameDir, spawnedAt) {
  const modLoaded = gameDir ? () => modLoadedSince(gameDir, spawnedAt - 2000) : null;
  const poll = (opts.linuxDeps || {}).pollMs || 1500,
    clk = opts.clock || {}; // clk: tests only ({ now, sleep })
  const w = opts.noWait
    ? { windowUp: false, exited: false, waitedMs: 0 }
    : await waitForGameWindow({
        ...clk,
        progress,
        modLoaded,
        pollMs: poll,
        timeoutMs: opts.windowTimeoutMs || 180000,
      });
  if (!w.exited) return w;
  // Epic's exe asks the Epic launcher to start it again when it was started directly; a closed Epic launcher opens first, so it gets longer
  const epic = !!(ctx.exe && /^epic/.test(ctx.exe.variant || ''));
  const graceMs = opts.restartGraceMs ?? (epic ? 180000 : 60000);
  log(
    `The game process ended right after the start - waiting up to ${graceMs / 1000} s for ${epic ? 'Epic Games' : 'Steam'} to start it again ...`,
  );
  const w2 = await waitForGameWindow({
    ...clk,
    progress,
    modLoaded,
    pollMs: poll,
    timeoutMs: graceMs,
    goneAfter: Infinity,
  });
  if (w2.windowUp) return { ...w2, waitedMs: w.waitedMs + w2.waitedMs, relaunched: true };
  if (!w2.alive) return w; // Steam never restarted it: a real startup failure
  log(STEAM_STARTING_LOG);
  const w3 = await waitForGameWindow({
    ...clk,
    progress,
    modLoaded,
    pollMs: poll,
    label: STEAM_STARTING_LABEL,
    timeoutMs: opts.steamWaitMs ?? 300000,
  });
  const waitedMs = w.waitedMs + w2.waitedMs + w3.waitedMs;
  if (w3.windowUp) return { ...w3, waitedMs, relaunched: true };
  if (w3.exited) return { windowUp: false, exited: true, waitedMs, afterRestart: true }; // alive for a while, then gone without the mod
  return { windowUp: false, exited: false, waitedMs }; // still alive after the wait: not a crash, the caller keeps waiting in the background
}

/**
 * Check whether the mod reported activity since the launch.
 * @param {Function|null} modLoaded
 * @returns {boolean}
 */
function modStarted(modLoaded) {
  try {
    return !!(modLoaded && modLoaded());
  } catch {
    return false; // best effort
  }
}

/**
 * Classify one window poll; returns a final result or the next seen/gone state.
 * @param {object} state
 * @returns {{result?: object, seen?: boolean, gone?: number}}
 */
function classifyWindowPoll({
  list,
  modLoaded,
  seen,
  gone,
  requireSeen,
  goneAfter,
  waited,
  timeoutMs,
}) {
  const waitedMs = waited;
  if (list.some((p) => p.window)) return { result: { windowUp: true, exited: false, waitedMs } };
  // the mod's ext wrote to its log since the start = the game runs with the mod, window or not (a Steam first-launch dialog can cover the window)
  if (modStarted(modLoaded))
    return { result: { windowUp: true, modLoaded: true, exited: false, waitedMs } };
  const nextSeen = seen || list.length > 0;
  const nextGone = list.length || (requireSeen && !nextSeen) ? 0 : gone + 1;
  if (nextGone >= goneAfter && waited > 10000)
    return { result: { windowUp: false, exited: true, alive: false, waitedMs } };
  if (waited >= timeoutMs)
    return {
      result: { windowUp: false, exited: false, alive: list.length > 0, waitedMs: waited },
    };
  return { seen: nextSeen, gone: nextGone };
}

// Wait for the window of the game this launcher just started. procs -> [{id, window}] (injectable for tests). Never ends a process.
// Resolves { windowUp, exited, waitedMs }. exited: no tlou-ii process at all for `goneAfter` polls in a row after the first 10 s.
/**
 * Poll processes until the game window appears, exits or times out.
 * @param {object} [options]
 * @returns {Promise<{windowUp: boolean, exited: boolean, waitedMs: number}>}
 */
async function waitForGameWindow({
  procs = psGameProcs,
  timeoutMs = 180000,
  pollMs = 1500,
  goneAfter = 6,
  requireSeen = false,
  progress = noProgress,
  modLoaded = null,
  label = START_LABEL,
  now = Date.now,
  sleep = (ms) => new Promise((r) => setTimeout(r, ms)),
} = {}) {
  const t0 = now();
  let gone = 0,
    seen = false;
  for (;;) {
    const waited = now() - t0;
    progress({
      phase: 'play-window',
      label,
      unit: 'time',
      done: Math.round(waited / 1000),
      total: 0,
    });
    let list = [];
    try {
      list = await procs();
    } catch {
      /* a failed poll is just a miss */
    }
    const next = classifyWindowPoll({
      list,
      modLoaded,
      seen,
      gone,
      requireSeen,
      goneAfter,
      waited,
      timeoutMs,
    });
    if (next.result) return next.result;
    seen = next.seen;
    gone = next.gone;
    await sleep(pollMs);
  }
}

/**
 * Resolve a leftover game process before starting a new one.
 * @param {object} opts
 * @param {Function} log
 * @param {Function} progress
 * @returns {Promise<void>}
 */
async function handleLeftoverProcesses(opts, log, progress) {
  // Leftover tlou-ii processes: only those that already existed when PLAY was pressed (recorded now) and still have no window after a
  // generous time, and only after the user agreed. A process this launcher starts below is never touched (a cold boot
  // without a window for 12 s was ended by the old 8 s rule).
  progress({
    phase: 'play-check',
    label: 'Checking for a running game',
    unit: 'none',
    done: 0,
    total: 0,
  });
  const before = (await psGameProcs()).map((p) => p.id);
  if (!before.length) return;
  const t0 = Date.now();
  for (;;) {
    const d = PS.leftover({
      before,
      ours: [...startedPids],
      now: await psGameProcs(),
      waitedMs: Date.now() - t0,
    });
    if (d.action === 'none') break;
    if (d.action === 'running')
      throw new Error(
        'The game is already running. Close it and start it only from this launcher.',
      );
    if (d.action === 'ask') {
      const yes = opts.confirmEnd ? await opts.confirmEnd(d.pids) : false;
      if (!yes)
        throw new Error(
          'A tlou-ii.exe process without a window is still running (it was started before). Close it in Task Manager, then press Play again.',
        );
      for (const id of d.pids) {
        log(
          `Ending a leftover game process (pid ${id}, no window for ${Math.round((Date.now() - t0) / 1000)} s, confirmed).`,
        );
        await killProc(id);
      }
      break;
    }
    progress({
      phase: 'play-check',
      label: 'Waiting for a game process that is still starting',
      unit: 'time',
      done: Math.round((Date.now() - t0) / 1000),
      total: 0,
    });
    await new Promise((r) => setTimeout(r, 1000));
  }
}

/**
 * Recover a cut-off client update and install missing mod files.
 * @param {object} options
 * @returns {Promise<void>}
 */
async function prepareClientFiles({ clientDir, cfg, log, progress, opts, extra }) {
  if (upd.hasPendingUpdate(clientDir)) {
    // an update was cut off while swapping files in: the client folder is half old, half new
    const rec = await upd
      .recoverStaged(clientDir)
      .catch(() => ({ pending: true, complete: false }));
    if (rec.pending && !rec.complete)
      throw new Error(
        'The last update did not finish (the client files are half old, half new). Press Update client (or Verify / Repair), then play again.',
      );
  }
  if (opts.reinstall || !modCurrent(clientDir, cfg, extra && extra.exeVariant)) {
    log('Installing mod files into the game folder ...');
    await installMod(clientDir, cfg, log, progress, opts.onChild, extra);
    log('Mod files updated.');
  } else await syncFeatureFlags(clientDir, cfg.game_dir);
}

/**
 * Ensure the Linux Proton prefix loads the mod's winmm.dll.
 * @param {string} gameDir
 * @param {object} ldeps
 * @param {Function} log
 * @returns {void}
 */
function prepareLinuxPrefix(gameDir, ldeps, log) {
  // Linux: the game's Proton prefix must load the mod's winmm.dll (native override) - done while the game is closed, before anything starts
  const pr = linux.prepareGamePrefix(gameDir, {
    procDir: ldeps.procDir,
    home: ldeps.home,
  });
  if (!pr.ok) {
    if (pr.looked) log('Proton prefix not found; looked for: ' + pr.looked.join(', '));
    throw new Error(pr.reason);
  }
  if (pr.reg && pr.reg !== linux.userRegFor(gameDir))
    log('Proton prefix found in another Steam library: ' + pr.reg);
  if (pr.changed)
    log(
      "The game's Proton prefix now loads the mod (winmm override set; no Steam launch option needed).",
    );
}

/**
 * Start the platform Steam helper and resolve the Steam player name when available.
 * @param {object} options
 * @returns {Promise<{helper: object|null, steamName: string|null}>}
 */
async function startPlayHelper({
  lx,
  plat,
  ldeps,
  clientDir,
  cfg,
  userData,
  ip,
  port,
  log,
  progress,
}) {
  // the Steam helper reads the token file (the player's name), so the file exists before it starts; rewritten below once the Steam name is known
  let steamName = null;
  let helper = null;
  if (lx) writeToken(cfg, playerName(cfg, null, plat).name);
  try {
    if (lx) {
      progress({
        phase: 'play-helper',
        label: 'Starting the Steam helper (the first start creates its Proton prefix)',
        unit: 'none',
        done: 0,
        total: 0,
      });
      helper = await linux.startHelper({
        clientDir,
        gameDir: cfg.game_dir,
        dataDir: userData,
        server: `${ip}:${port}`,
        log,
        deps: ldeps,
      });
      if (helper.pid) {
        steamName = helper.name ? cleanName(helper.name) || null : null;
        log(
          helper.reached
            ? 'Steam helper: reached Steam (Steam shows you as "Playing Spacewar" - that is it).'
            : 'Steam helper: still starting - continuing; it keeps waiting for the game (up to 30 min).',
        );
        // fallback copy for the game's own start of the helper (only used when no external helper runs)
        try {
          const sd = path.join(clientDir, 'steam');
          for (const f of listFiles(sd)) {
            const d = path.join(cfg.game_dir, 't2r-steam', path.relative(sd, f));
            fs.mkdirSync(path.dirname(d), { recursive: true });
            fs.copyFileSync(f, d);
          }
        } catch {}
      } else
        log(
          `Steam helper could not start: ${helper.reason} - matches with other players will use the server relay (slower).`,
        );
    } else {
      progress({
        phase: 'play-helper',
        label: 'Starting the Steam helper',
        unit: 'none',
        done: 0,
        total: 0,
      });
      steamName = await startSteamHelper(clientDir, cfg, `${ip}:${port}`, log, { gameExe: ctx.exe && ctx.exe.name });
      if (!steamName && !(await steamRunning()))
        log(
          'Steam does not seem to be running. Start Steam first (the game needs it for matchmaking with friends); continuing without the Steam helper.',
        );
    }
  } catch (e) {
    if (e.helperBlocked) throw e; // matches need the helper: the player reads the reason here, not a wrong text in the game
    log(`Steam helper could not start (${e.message}) - playing without it.`);
  }
  return { helper, steamName };
}

/**
 * Write the player name and runtime flags before launching.
 * @param {object} options
 * @returns {{pn: object, version: string}}
 */
function preparePlayerState({
  cfg,
  plat,
  steamName,
  progress,
  log,
  opts,
  server,
  ip,
  port,
  dll,
  clientDir,
}) {
  const pn = playerName(cfg, steamName, plat);
  progress({
    phase: 'play-check',
    label: 'Writing your player name',
    unit: 'none',
    done: 0,
    total: 0,
  });
  writeToken(cfg, pn.name);
  // DEBUG MODE: t2r-debug-mode.txt in the game folder turns the ext's log
  // limits off and its per-frame black box on (t2r-ext.c g_debug_mode); removed when the mode is off, so a normal start is never slowed
  try {
    const dbg = path.join(cfg.game_dir, 't2r-debug-mode.txt');
    if (opts.debugMode) {
      fs.writeFileSync(dbg, 'on\n');
      log('DEBUG MODE: full logs + black box on (bigger t2r-ext.log, slightly lower fps).');
    } else if (exists(dbg)) fs.unlinkSync(dbg);
  } catch (e) {
    log(`Debug mode flag could not be written: ${e.message}`);
  }
  if (pn.source === 'steam')
    log(`Steam is running: playing as '${pn.name}' (Steam shows Spacewar).`);
  if (health.state(opts.healthFile).loop)
    log(
      `Note: the game already closed on startup ${health.state(opts.healthFile).count} times in a row.`,
    );
  if (setDllTarget(dll, ip, port)) log(`Server address updated: ${server} -> ${ip}:${port}`);
  const version = readTrim(path.join(clientDir, 'version.txt'));
  return { pn, version };
}

/**
 * Probe the server for reachability and version compatibility.
 * @param {object} options
 * @returns {Promise<object|null>}
 */
async function verifyPlayServer({
  opts,
  cfg,
  ip,
  port,
  pn,
  version,
  server,
  lx,
  plat,
  extra,
  log,
  progress,
}) {
  if (opts.skipCheck) return null;
  progress({
    phase: 'play-check',
    label: 'Checking the server',
    unit: 'none',
    done: 0,
    total: 0,
  });
  const probe = await probeServer(ip, port, nameToken(pn.name, cfg.token_id), version, 6000, lx);
  if (!probe.reachable) {
    await killSteamHelpers(plat, extra);
    throw new Error(
      `Cannot reach the server at ${server}. Is the host's server running? Is the address right (it changes if the host re-created the tunnel)?`,
    );
  }
  if (probe.versionOk === false) {
    await killSteamHelpers(plat, extra);
    throw new Error(
      `VERSION MISMATCH: your game build is '${version}' but the server runs '${probe.serverVersion || '?'}'. Press UPDATE CLIENT, then play again.`,
    );
  }
  log(
    probe.older
      ? '(The server did not answer the version check - older server. Continuing.)'
      : `Server reachable, same build (${version}).`,
  );
  return probe;
}

// Cloudflare game link : a network that opens TCP to our host and then drops every byte (DPI) never gets an
// answer to the version probe. The launcher then tries the same probe through a local relay over Cloudflare (lib/game/wslink.js);
// when that answers, the game, the mod and the Steam helper are pointed at the relay (127.0.0.1:<relay port>) for this session.
// The relay lives in the launcher: closing the launcher during a match ends the link. Official server only.
let gameRelay = null;
async function chooseGameLink({ ip, port, cfg, clientDir, log, progress, opts }) {
  if (gameRelay) {
    gameRelay.close();
    gameRelay = null;
  }
  const direct = { ip, port, via: 'direct' };
  if (opts.skipCheck || cfg.server_target === 'test' || (process.env.F2_SERVER && !process.env.F2_LINK_WS) || process.env.F2_NO_LINK_WS) return direct;
  const version = readTrim(path.join(clientDir, 'version.txt'));
  const p = await probeServer(ip, port, '', version, 6000);
  if (p.versionOk !== null) return direct; // the server answered the probe directly (right build or not: verifyPlayServer says which)
  log(
    p.reachable
      ? 'The game server accepted the connection but sent nothing back (your network may block it) - trying the Cloudflare game link.'
      : 'The game server could not be reached directly - trying the Cloudflare game link.',
  );
  progress({ phase: 'play-check', label: 'Trying the Cloudflare game link', unit: 'none', done: 0, total: 0 });
  let relay;
  try {
    relay = await startRelay(process.env.F2_LINK_WS || LINK_URL, log);
  } catch (e) {
    log(`The Cloudflare game link could not start (${e.message}).`);
    return direct;
  }
  const q = await probeServer('127.0.0.1', relay.port, '', version, 10000);
  if (q.versionOk !== null) {
    gameRelay = relay;
    log('Playing through the Cloudflare game link (keep the launcher open while you play).');
    return { ip: '127.0.0.1', port: relay.port, via: 'cloudflare' };
  }
  relay.close();
  log('The Cloudflare game link did not answer either.');
  return direct;
}

/**
 * Re-check the mod files and reinstall once when they disappeared.
 * @param {object} options
 * @returns {Promise<void>}
 */
async function ensurePlayModFiles({
  clientDir,
  cfg,
  progress,
  log,
  opts,
  extra,
  lx,
  plat,
  dll,
  ip,
  port,
}) {
  // the mod files must still be there (an antivirus may have removed them since the copy): one reinstall, then a clear message
  progress({
    phase: 'play-check',
    label: 'Checking the mod files',
    unit: 'none',
    done: 0,
    total: 0,
  });
  await new Promise((r) => setTimeout(r, lx ? 200 : 1500));
  let miss = missingModFiles(clientDir, cfg.game_dir);
  if (!miss.length) return;
  log(`Mod files missing before the start: ${miss.join(', ')} - installing once more`);
  await installMod(clientDir, cfg, log, progress, opts.onChild, extra);
  setDllTarget(dll, ip, port);
  await new Promise((r) => setTimeout(r, lx ? 200 : 3000));
  miss = missingModFiles(clientDir, cfg.game_dir);
  if (miss.length) {
    await killSteamHelpers(plat, extra);
    throw new Error(
      lx
        ? `The mod files (${miss.join(', ')}) disappeared from the game folder right after they were copied (read-only folder or a cleanup tool?): ${cfg.game_dir}`
        : `Your antivirus removed the mod files (${miss.join(', ')}) from the game folder right after they were copied. Without them the game starts without the mod. Open Windows Security > Virus & threat protection > Protection history, restore the item, add the game folder and the launcher's client folder to the exclusions, then press Play again.`,
    );
  }
}

/**
 * Launch the game through Steam on Linux and wait for its process.
 * @param {object} options
 * @returns {Promise<object>}
 */
async function launchLinuxPlay({
  opts,
  cfg,
  ldeps,
  helper,
  pn,
  ip,
  port,
  server,
  plat,
  extra,
  log,
  progress,
}) {
  // t2r-linux.txt = the ext's Linux mode: no Steam-helper gate, server= for its own helper start, helper=external = ours already runs
  fs.writeFileSync(
    path.join(cfg.game_dir, 't2r-linux.txt'),
    `server=${ip}:${port}\n${helper && helper.pid ? 'helper=external\n' : ''}`,
  );
  const lo = linux.launchOptions(ldeps.home);
  if (lo.length)
    log(`(Steam launch option set for the game: ${lo[0]} - fine, the launcher does not need one.)`);
  log(`Starting TLOU2 Twelve Weeks as '${pn.name}' on ${server} through Steam ...`);
  const sc = linux.steamLaunchCommand(ldeps.home);
  await new Promise((resolve, reject) => {
    const launch = ldeps.launch || spawn;
    const c = launch(sc.cmd, sc.args, { detached: true, stdio: 'ignore' });
    c.once('error', (e) =>
      reject(
        new Error(
          `Could not start Steam (${sc.cmd}: ${e.message}). Start Steam yourself, then start The Last of Us Part II from it.`,
        ),
      ),
    );
    c.once('spawn', () => {
      if (c.unref) c.unref();
      resolve();
    });
  });
  // Steam (a cold start can take a minute) then Proton start the game: wait for its process in /proc. requireSeen: "exited" only
  // counts after the process was seen once (Steam itself may need a long time to get going).
  const w = opts.noWait
    ? { windowUp: false, exited: false, waitedMs: 0 }
    : await waitForGameWindow({
        progress,
        requireSeen: true,
        pollMs: ldeps.pollMs || 1500,
        timeoutMs: opts.windowTimeoutMs || 300000,
      });
  if (w.windowUp) {
    health.recordStartOk(opts.healthFile);
    log(`Game process up after ${Math.round(w.waitedMs / 1000)} s.`);
  } else if (w.exited) {
    await killSteamHelpers(plat, extra);
    throw new Error(startFailure(opts.healthFile, health.NEXT_STEPS));
  } else
    log(
      `No game process after ${Math.round(w.waitedMs / 1000)} s - still waiting in the background (is Steam asking for a login or an update?).`,
    );
  return { name: pn.name, source: pn.source, windowUp: w.windowUp };
}

/**
 * Launch the game directly on Windows and wait for its window.
 * @param {object} options
 * @returns {Promise<object>}
 */
async function launchWindowsPlay({ opts, cfg, pn, server, log, progress }) {
  // skip the game's own Play launcher
  progress({
    phase: 'play-check',
    label: 'Starting the game',
    unit: 'none',
    done: 0,
    total: 0,
  });
  await run('reg', [
    'add',
    'HKCU\\Software\\Naughty Dog\\The Last of Us Part II',
    '/v',
    'ShowLauncher',
    '/t',
    'REG_DWORD',
    '/d',
    '0',
    '/f',
  ]);
  log(`Starting TLOU2 Twelve Weeks as '${pn.name}' on ${server} ...`);
  progress({
    phase: 'play-window',
    label: 'Starting the game (the first start after an update can take a minute)',
    unit: 'time',
    done: 0,
    total: 0,
  });
  const spawnedAt = Date.now();
  await spawnGameExe(cfg);
  // a cold start shows no window for a minute or more: wait for it (up to 3 min), with live progress; never end the process
  const w = await awaitGameStart(opts, progress, log, cfg.game_dir, spawnedAt);
  if (w.windowUp && !testHooks.spawn)
    watchModLoad({
      gameDir: cfg.game_dir,
      spawnedAt,
      log,
      relaunched: !!w.relaunched,
      onMissing: opts.onModMissing || null,
    });
  if (w.windowUp) {
    health.recordStartOk(opts.healthFile);
    log(
      w.modLoaded
        ? `The mod loaded after ${Math.round(w.waitedMs / 1000)} s (no game window seen yet).`
        : `Game window up after ${Math.round(w.waitedMs / 1000)} s.`,
    );
  } else if (w.exited) {
    await killSteamHelpers();
    throw new Error(startFailure(opts.healthFile, health.NEXT_STEPS));
  } else
    log(
      `No game window after ${Math.round(w.waitedMs / 1000)} s - still waiting in the background.`,
    );
  return { name: pn.name, source: pn.source, windowUp: w.windowUp };
}

// ---------------------------------------------------------------- the whole Play flow
// opts: { clientDir, cfg: {game_dir, token_id, custom_name}, server, skipCheck, reinstall, log(msg), userData (Linux: where the helper's prefix / log live),
//         platform (tests), linuxDeps (tests: { home, procDir, spawn, launch, pollMs }) }
/**
 * Run the full multiplayer Play flow.
 * @param {object} opts
 * @returns {Promise<object>}
 */
async function play(opts) {
  const { clientDir, cfg, server, log } = opts;
  const plat = opts.platform || process.platform;
  const lx = plat === 'linux';
  const ldeps = opts.linuxDeps || {};
  const extra = {
    platform: plat,
    userData: opts.userData,
    linuxDeps: opts.linuxDeps,
  };
  ctx.plat = plat;
  ctx.deps = ldeps;
  ctx.extra = extra;
  const progress = opts.progress || noProgress;
  if (!(await steamGate(plat)).running) throw new Error(STEAM_MSG); // defence in depth: the launcher UI blocks Play too
  if (!cfg.game_dir) throw new Error('The game folder is not set. Pick it in Settings > Game.');
  if (!exists(cfg.game_dir))
    throw new Error(
      `The game folder ${cfg.game_dir} does not exist any more (moved, renamed or uninstalled, or its drive is not connected). Pick the folder again in Settings > Game.`,
    );
  if (!isGameDir(cfg.game_dir))
    throw new Error(
      `tlou-ii.exe was not found in ${cfg.game_dir} (moved, renamed, or removed by an antivirus). Pick the game folder again in Settings > Game, or verify the game files in Steam.`,
    );
  if (lx && !opts.userData)
    throw new Error('Internal error: no data folder for the Linux Steam helper.');
  // which exe: tlou-ii-l.exe on a CPU without AVX2, else tlou-ii.exe. Linux starts the game
  // through Steam, which picks the exe itself. A CPU without AVX2 (/proc/cpuinfo) can only run tlou-ii-l.exe there (tlou-ii.exe stops with an
  // illegal instruction), so the same choice decides which files are installed.
  ctx.exe = await chooseGameExe(cfg.game_dir, cfg, { plat });
  if (lx) ctx.exe.why += ', Linux (Steam starts the game)';
  extra.exeVariant = ctx.exe.variant;
  log(`game exe: ${ctx.exe.name} (${ctx.exe.why})`);
  const exeName = ctx.exe.name;
  const eb = exeBuild(cfg.game_dir, exeName);
  const want = EXE_BUILDS.filter((x) => x.name === exeName).map((x) => `${x.ts.toString(16)} ${x.size.toString(16)}`);
  const store = lx ? 'steam' : gameStore(cfg.game_dir);
  // the store and the exe build go into every Play log (and so into bug reports): an Epic player's first report gives the Epic build stamp
  log(
    `game store: ${store}, ${exeName} ${eb.ts ? `timestamp ${eb.ts.toString(16)} size ${eb.size.toString(16)}` : 'not a readable PE'}${eb.known ? ` (the supported ${eb.variant} build)` : ''}`,
  );
  if (eb.known === false) {
    log(
      `${exeName} build differs: timestamp ${eb.ts.toString(16)} size ${eb.size.toString(16)} (expected ${want.join(' or ')})`,
    );
    // Epic: its tlou-ii.exe is another build of the game (every address the mod patches is for the Steam exe). Steam's advice (verify in Steam)
    // does not apply there, so the player is asked for one bug report instead: it carries the build stamp above.
    if (store === 'epic' && !opts.skipCheck)
      throw new Error(
        'Twelve Weeks does not run on this Epic Games version of the game yet: its tlou-ii.exe is a different build from the Steam one the mod is made for. Please press REPORT A BUG once and send it: it tells us your Epic build so we can add it.',
      );
    if (!opts.skipCheck)
      throw new Error(
        `Your ${exeName} is not the version this mod is built for (1.6.10721, the current Steam build). In Steam: right-click the game > Properties > Installed Files > Verify integrity of game files, do not use a modified ${exeName}, then try again. (Tick "skip server check" to start anyway; the game will probably crash.)`,
      );
  }
  await handleLeftoverProcesses(opts, log, progress);
  // other mods' archives / loaders make winmm log in with a substitute token: the server then refuses every search 
  progress({
    phase: 'play-check',
    label: 'Checking the game files',
    unit: 'none',
    done: 0,
    total: 0,
  });
  const qr = quarantineForeignFiles(cfg.game_dir, log, { skipCheck: opts.skipCheck, epicClient: clientHasVariant(clientDir, 'epic') });
  if (qr && qr.moved && qr.moved.length) {
    // the label stays up long enough to be read: this only happens when something was moved
    progress({
      phase: 'play-check',
      label: 'Your other mods are off while you play. They come back when you close the launcher.',
      unit: 'none',
      done: 0,
      total: 0,
    });
    await new Promise((r) => setTimeout(r, opts.noticeMs == null ? 3000 : opts.noticeMs));
  }
  if (qr && qr.reshade && qr.reshade.length)
    progress({
      phase: 'play-check',
      label: 'ReShade moved out of the game folder: it is not allowed in Twelve Weeks',
      unit: 'none',
      done: 0,
      total: 0,
    });

  const dll = path.join(cfg.game_dir, 'winmm.dll');
  await prepareClientFiles({ clientDir, cfg, log, progress, opts, extra });
  progress({
    phase: 'play-check',
    label: 'Checking the server',
    unit: 'none',
    done: 0,
    total: 0,
  });
  const resolved = await resolveServer(server);
  if (resolved.viaKnownIp) log(`server: ${server} - ${resolved.lookupError}; using the server's own IP ${resolved.ip}`);
  const { ip, port } = await chooseGameLink({ ...resolved, cfg, clientDir, log, progress, opts });
  if (lx) prepareLinuxPrefix(cfg.game_dir, ldeps, log);
  const { helper, steamName } = await startPlayHelper({
    lx,
    plat,
    ldeps,
    clientDir,
    cfg,
    userData: opts.userData,
    ip,
    port,
    log,
    progress,
  });
  //  no Steam name and Steam has no account logged in = the game would start as a new identity (Windows user name, no Steam id, no clan)
  if (!lx && !steamName && (await steamLoggedIn()) === false && (await steamRunning())) {
    log('Steam is running but no account is logged in (ActiveUser 0) - not starting the game.');
    throw new Error(STEAM_LOGIN_MSG);
  }
  const { pn, version } = preparePlayerState({
    cfg,
    plat,
    steamName,
    progress,
    log,
    opts,
    server,
    ip,
    port,
    dll,
    clientDir,
  });
  await verifyPlayServer({
    opts,
    cfg,
    ip,
    port,
    pn,
    version,
    server,
    lx,
    plat,
    extra,
    log,
    progress,
  });
  await ensurePlayModFiles({
    clientDir,
    cfg,
    progress,
    log,
    opts,
    extra,
    lx,
    plat,
    dll,
    ip,
    port,
  });
  // The launcher owns presence from here: it shows an in-game status until the
  // mod claims the owner file, and clears immediately if the mod already did.
  presence.started(cfg.game_dir);
  let result;
  try {
    if (lx)
      result = await launchLinuxPlay({
        opts,
        cfg,
        ldeps,
        helper,
        pn,
        ip,
        port,
        server,
        plat,
        extra,
        log,
        progress,
      });
    else result = await launchWindowsPlay({ opts, cfg, pn, server, log, progress });
    if (result.windowUp) {
      // the server's address is never shown: only which of the two servers
      await presence.game({
        details: 'Playing Twelve Weeks',
        state: `${pn.name} on the ${cfg.server_target === 'test' ? 'testing' : 'live'} server`,
        timestamps: { start: Math.floor(Date.now() / 1000) },
      });
    }
    return result;
  } catch (e) {
    await presence.ended();
    throw e;
  }
}

// Start tlou-ii.exe from the game folder directly - the same exe and the same way for MP and PLAY SINGLEPLAYER (SP must not go
// through steam://, it opens what MP opens, only without the mod files). Records the pid as ours. Resolves once the process is spawned.
/**
 * Spawn the game executable for the configured client.
 * @param {object} cfg
 * @returns {import('child_process').ChildProcess}
 */
//  (davidblackmoon + one more player: "Steam SDK failed to initialize ... relaunch from the Steam Library" after starting the launcher
// through our "Add to Steam" shortcut, and from then on also from the launcher itself): Steam starts a non-Steam shortcut with its own SteamAppId /
// SteamGameId (the shortcut's id) and overlay variables in the environment. The launcher keeps that environment and every tlou-ii.exe it starts
// inherited it, so the game's SteamAPI_Init asked for the shortcut's app id instead of TLOU2's. The game gets the environment of a plain start.
const STEAM_ENV = /^(SteamAppId|SteamGameId|SteamOverlayGameId|SteamClientLaunch|SteamEnv|SteamNoOverlayUIDrawing|SteamStreamingSession|SteamTenfoot|SteamCompatAppId|STEAM_COMPAT_.*|EnableConfiguratorSupport|SDL_GAMECONTROLLER_IGNORE_DEVICES|SDL_GAMECONTROLLER_ALLOW_STEAM_VIRTUAL_GAMEPAD)$/i;
function gameEnv(env) {
  const out = {};
  for (const k of Object.keys(env || {})) if (!STEAM_ENV.test(k)) out[k] = env[k];
  return out;
}

function spawnGameExe(cfg, name = (ctx.exe && ctx.exe.name) || 'tlou-ii.exe') {
  const exe = path.join(cfg.game_dir, name);
  if (testHooks.spawn) return testHooks.spawn(exe, cfg.game_dir); // tests only
  return new Promise((resolve, reject) => {
    const c = spawn(exe, [], {
      cwd: cfg.game_dir,
      detached: true,
      stdio: 'ignore',
      env: gameEnv(process.env),
    });
    if (c.pid) startedPids.add(c.pid);
    c.once('error', (e) =>
      reject(
        new Error(
          e.code === 'ENOENT'
            ? `${name} disappeared from ${cfg.game_dir} just before it was started (moved, or removed by an antivirus). Pick the game folder again in Settings > Game.`
            : e.code === 'UNKNOWN' || /1223|EACCES|EPERM/.test(String(e.code || e.message))
              ? `Windows stopped ${name} from starting (an administrator / security prompt was closed). Untick "Run this program as an administrator" in ${name} > Properties > Compatibility.`
              : e.message,
        ),
      ),
    );
    c.once('spawn', () => {
      c.unref();
      resolve();
    });
  });
}

module.exports = {
  _chooseGameLink: chooseGameLink,
  playSingleplayer,
  modLoadedSince,
  modFilesSnapshot,
  watchModLoad,
  awaitGameStart,
  waitForGameWindow,
  play,
  spawnGameExe,
  gameEnv,
};
