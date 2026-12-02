/**
 * @file Steam gate, helper lifecycle, player name and start-failure reporting.
 */
'use strict';

const fs = require('fs');
const path = require('path');
const os = require('os');
const { spawn } = require('child_process');
const health = require('../health');
const { run, exists } = require('./util');
const { cleanName } = require('./identity');
const { testHooks } = require('./state');
const { killSteamHelpers } = require('./processes');

// ---------------------------------------------------------------- Steam helper (Start-SteamHelper)
const BLOCKED_TRIES = 3;
const BLOCKED_WAIT_MS = 3000;

/**
 * Error for a Steam helper that cannot run at all. Play stops on it (err.helperBlocked): matches need the helper, and a game started
 * without it only tells the player to use the launcher.
 * @param {string} clientDir
 * @param {boolean} missing
 * @returns {Error}
 */
function helperBlockedError(clientDir, missing) {
  const e = missing
    ? new Error(
        `The Steam helper (t2r-steam.exe) is missing: an antivirus probably removed it. Matches do not work without it. Open the protection history of your antivirus (Windows Security > Virus & threat protection > Protection history), restore t2r-steam.exe and add this folder to the exclusions: ${clientDir}. Then press Verify / Repair in Settings > Files and Play again.`,
      )
    : new Error(
        `Windows refused to start the Steam helper (t2r-steam.exe): an antivirus or Smart App Control probably blocked it. Matches do not work without it. Open the protection history of your antivirus (Windows Security > Virus & threat protection > Protection history), allow t2r-steam.exe and add this folder to the exclusions: ${clientDir}. Then restart the PC and press Play again.`,
      );
  e.helperBlocked = true;
  return e;
}

// Node reports every Windows error it does not know as UNKNOWN. This asks Windows for the real number (225 = virus found, 1260 / 4551 = blocked
// by a policy), the installed antivirus names and the Smart App Control state (0 off, 1 on, 2 evaluation). Log only. The helper without
// arguments exits at once.
const BLOCK_REASON_PS = [
  "$c = '?';",
  'try {',
  '  $i = New-Object Diagnostics.ProcessStartInfo $env:T2R_HELPER_EXE;',
  '  $i.UseShellExecute = $false; $i.CreateNoWindow = $true;',
  '  $i.WorkingDirectory = Split-Path -Parent $env:T2R_HELPER_EXE;',
  '  $p = [Diagnostics.Process]::Start($i);',
  "  $c = 'none, it started this time'; if (-not $p.WaitForExit(3000)) { $p.Kill() }",
  '} catch { $x = $_.Exception; while ($x.InnerException) { $x = $x.InnerException }; $c = $x.NativeErrorCode }',
  "$av = (Get-CimInstance -Namespace root/SecurityCenter2 -ClassName AntiVirusProduct -ErrorAction SilentlyContinue | ForEach-Object { $_.displayName }) -join ', ';",
  "$s = (Get-ItemProperty 'HKLM:\\SYSTEM\\CurrentControlSet\\Control\\CI\\Policy' -ErrorAction SilentlyContinue).VerifiedAndReputablePolicyState;",
  "'Windows error ' + $c + ', antivirus: ' + $av + ', Smart App Control: ' + $s",
].join(' ');
/**
 * Ask Windows why the helper cannot start.
 * @param {string} exe
 * @returns {Promise<string>}
 */
async function blockReason(exe) {
  const r = await run('powershell.exe', ['-NoProfile', '-NonInteractive', '-Command', BLOCK_REASON_PS], {
    env: { ...process.env, T2R_HELPER_EXE: exe },
  });
  return r.stdout.trim() || 'no answer from Windows';
}

/**
 * Start the Steam helper in its own prefix.
 * @param {string} clientDir
 * @param {object} cfg
 * @param {object} server
 * @param {Function} log
 * @returns {Promise<object>}
 */
async function startSteamHelper(clientDir, cfg, server, log, deps = {}) {
  const exe = path.join(clientDir, 'steam', 't2r-steam.exe');
  // a client without the steam folder (a dev setup) has no helper at all; the folder without the exe = something removed it
  if (!exists(exe)) {
    if (!exists(path.dirname(exe))) return null;
    log('Steam helper: t2r-steam.exe is missing from the client files - not starting the game.');
    throw helperBlockedError(clientDir, true);
  }
  const sleep = deps.sleep || ((ms) => new Promise((r) => setTimeout(r, ms)));
  const probe = deps.steamRunning || steamRunning;
  const spawnHelper = deps.spawn || spawn;
  const killHelpers = deps.kill || killSteamHelpers;
  const askWindows = deps.blockReason || blockReason;
  let blocked = 0;
  const out = path.join(os.tmpdir(), 't2r-steam-name.txt');
  const tok = path.join(cfg.game_dir, 'tlou-ii-mp.json');
  const logf = path.join(os.tmpdir(), 't2r-steam.log');
  // Steam that was started after the launcher (or only just now) is a running process long before it is logged in: the helper's Steam
  // init fails and it exits at once. That failure is never remembered: it is retried while Steam is up (a few times, ~25 s), so the helper
  // comes up as soon as Steam is ready, without restarting the launcher.
  // A start that Windows refuses (antivirus, Smart App Control) is counted apart: an antivirus scan may pass on a later try.
  for (let attempt = 1; attempt <= 4; attempt++) {
    await killHelpers();
    try {
      fs.unlinkSync(out);
    } catch {}
    try {
      fs.renameSync(logf, path.join(os.tmpdir(), 't2r-steam.prev.log'));
    } catch {} // keep the previous run's helper log (the helper opens its log with "w"): a report after a relaunch still has the match
    let exited = false;
    let code = null;
    let refused = null;
    try {
      const child = spawnHelper(
        exe,
        [out, deps.gameExe || 'tlou-ii.exe', '--server', server, '--token', tok, '--port', '7777', '--log', logf],
        {
          cwd: path.dirname(exe),
          windowsHide: true,
          detached: true,
          stdio: 'ignore',
        },
      );
      child.on('exit', (c) => {
        exited = true;
        code = c;
      });
      child.on('error', (e) => {
        exited = true;
        refused = e;
      });
      child.unref();
    } catch (e) {
      exited = true;
      refused = e; // Node throws most refused starts at once (spawn UNKNOWN)
    }
    for (let i = 0; i < 40 && !exists(out) && !exited; i++) await sleep(250);
    if (refused) {
      blocked++;
      const missing = !exists(exe);
      log(`Steam helper could not start (${refused.message}), try ${blocked} of ${BLOCKED_TRIES}${missing ? ': the file is gone' : ''}.`);
      if (blocked < BLOCKED_TRIES && !missing) {
        attempt--;
        await sleep(BLOCKED_WAIT_MS);
        continue;
      }
      if (!missing) log(`Steam helper blocked: ${await askWindows(exe)} - not starting the game.`);
      throw helperBlockedError(clientDir, missing);
    }
    await sleep(200);
    if (exists(out)) {
      const n = cleanName(fs.readFileSync(out, 'utf8').split(/\r?\n/)[0]);
      return n || null;
    }
    if (!exited) return null; // still waiting for Steam (the helper keeps going)
    // 0.1.51: the exit code says why (a one-line helper log and nothing else): 2 = SteamAPI_Init failed, 3 = steam_api64.dll missing / not loadable
    const why = code === 2 ? 'Steam init failed' : code === 3 ? 'steam_api64.dll could not be loaded' : 'exit code ' + code;
    if (attempt === 4 || !(await probe())) {
      log(`Steam helper exited at once (${why}; details in t2r-steam.log) - giving up.`);
      return null; // Steam is gone, or four tries failed
    }
    log(`Steam helper exited at once (${why}; details in t2r-steam.log) - trying again (${attempt}/3).`);
    await sleep(4000);
  }
  return null;
}

// The game ended before a window ever showed: counted; the third one in an hour gets the "send a report" text instead of "try again".
/**
 * Classify a failed game start for user-facing diagnostics.
 * @param {string} healthFile
 * @param {boolean} plain
 * @returns {object}
 */
function startFailure(healthFile, plain) {
  const h = health.recordStartFailure(healthFile);
  return h.loop ? health.loopMessage(h.count) : plain;
}

// tests only: testHooks.steam = async => ({ stdout, err }) replaces the Steam process probe
const STEAM_MSG = 'Start Steam first - Twelve Weeks needs Steam running';
/**
 * Check whether Steam is currently running.
 * @returns {boolean}
 */
async function steamRunning() {
  const r = testHooks.steam
    ? await testHooks.steam()
    : await run(
        'powershell.exe',
        [
          '-NoProfile',
          '-NonInteractive',
          '-Command',
          "if (Get-Process steam -ErrorAction SilentlyContinue) { 'yes' }",
        ],
        { low: true },
      );
  return /yes/.test(r.stdout) || !!r.err; // a failed probe is not "Steam is down"
}

//   (Cr1tz0nly): steam.exe was up but nobody was logged in (helper: SteamAPI_Init failed, ActiveUser 0). The game started anyway under
// the Windows user name with no Steam id = a brand-new identity with no clan ("afraid the clan is lost"). Steam writes the logged-in account id to
// HKCU\Software\Valve\Steam\ActiveProcess ActiveUser (0 = no account). true / false, null = unknown (no key, failed query: never blocks).
// tests only: testHooks.activeUser = async => ({ stdout, err }) replaces the registry query
const STEAM_LOGIN_MSG =
  'Steam is open but no account is logged in. Log in to Steam (or wait until it has finished starting), then press Play again - without Steam the game would start you as a new player with no clan.';
async function steamLoggedIn() {
  const r = testHooks.activeUser
    ? await testHooks.activeUser()
    : await run('reg', ['query', 'HKCU\\Software\\Valve\\Steam\\ActiveProcess', '/v', 'ActiveUser'], { low: true });
  const m = /ActiveUser\s+REG_DWORD\s+0x([0-9a-f]+)/i.exec((r && r.stdout) || '');
  if (!m) return null;
  return parseInt(m[1], 16) !== 0;
}

// Windows: Play needs Steam running (matchmaking). Linux: Play starts the game through Steam itself (it launches Steam), nothing to gate.
// A failed probe counts as running (steamRunning), so it never blocks.
/**
 * Decide whether Play must be blocked until Steam starts.
 * @param {string} [plat]
 * @returns {object}
 */
async function steamGate(plat = process.platform) {
  if (plat === 'linux') return { required: false, running: true };
  return { required: true, running: await steamRunning() };
}

/**
 * Resolve the player name from config, the game or Steam.
 * @param {object} cfg
 * @param {object} steam
 * @param {string} [plat]
 * @returns {Promise<{ok: boolean, name?: string, source?: string}>}
 */
function playerName(cfg, steam, plat = process.platform) {
  // in-game name file > launcher-set name > Steam name > system user
  const nf = path.join(cfg.game_dir, 't2r-name.txt');
  if (exists(nf)) {
    const ln = cleanName(fs.readFileSync(nf, 'utf8').split(/\r?\n/)[0] || '');
    if (ln) return { name: ln, source: 'custom' };
  }
  if (cfg.custom_name) {
    const c = cleanName(cfg.custom_name);
    if (c) return { name: c, source: 'custom' };
  }
  if (steam) return { name: steam, source: 'steam' };
  return {
    name: cleanName(os.userInfo().username) || 'Player',
    source: plat === 'linux' ? 'system' : 'windows',
  };
}

module.exports = {
  startSteamHelper,
  blockReason,
  startFailure,
  STEAM_MSG,
  STEAM_LOGIN_MSG,
  steamRunning,
  steamLoggedIn,
  steamGate,
  playerName,
};
