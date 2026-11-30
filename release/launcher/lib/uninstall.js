/**
 * @file UNINSTALL (Settings > Files): removes Twelve Weeks from the PC.
 *
 * 1. The mod's files leave the game folder through the SP switch (lib/spmode.js disable: journaled renames, a foreign winmm.dll set aside at
 *    install goes back), then <game>\Factions2-disabled is deleted. The game folder is then exactly a stock Steam install. Game files
 *    (tlou-ii.exe, build\), save games and Steam files are never touched.
 * 2. The client files folder is deleted. A folder the player picked by hand (Settings > Files > CLIENT FILES FOLDER) can hold other things,
 *    so only the client's own entries are deleted there, and the folder only when it is empty afterwards.
 * 3. Optional: the launcher itself. A running exe cannot delete itself, so a small detached script waits for the launcher process to end and
 *    then deletes its install folder, its settings folder, the portable exe and the Start menu / Desktop shortcuts. Every path it gets is
 *    checked here first (launcherTargets): only folders named after the launcher, the launcher exe, and our own shortcut names.
 * Everything takes its folders and hooks as arguments so the tests run in a temp folder.
 */
'use strict';

const fs = require('fs');
const path = require('path');
const spmode = require('./spmode');

// Top-level entries the client update writes into the client files folder (the manifest's files, the update's staging, the Linux files).
const CLIENT_ENTRY =
  /^(t2r-.*|tlou-ii-mp.*|winmm\.dll(\..+)?|slim|steam|version\.txt|server\.txt|sp-maps\.txt|play\.bat|t2r-play\.ps1|linux\.txt|\.t2r-.*|.*\.tmp)$/i;

const exists = (p) => {
  try {
    fs.lstatSync(p);
    return true;
  } catch {
    return false;
  }
};
const rm = (p) => fs.rmSync(p, { recursive: true, force: true, maxRetries: 3, retryDelay: 200 });
const same = (a, b) => !!a && !!b && path.resolve(a).toLowerCase() === path.resolve(b).toLowerCase();

/**
 * Take the mod out of the game folder and delete it.
 * @param {string} game game folder (holds tlou-ii.exe)
 * @param {{ disable: Function }} deps disable(game) = the SP switch (refuses while the game runs)
 * @returns {Promise<{moved: number, folder: string, deleted: boolean}>}
 */
async function removeMod(game, deps) {
  const r = await deps.disable(game);
  const folder = spmode.disabledDir(game);
  let deleted = false;
  if (exists(folder)) {
    rm(folder);
    deleted = true;
  }
  return { moved: r.moved || 0, folder, deleted };
}

/**
 * Delete the client files.
 * @param {string} dir client files folder
 * @param {{ ours: boolean }} opts ours = the launcher's default folder (deleted whole); else only the client's own entries go
 * @returns {{dir: string, removed: number, kept: string[], deletedDir: boolean}}
 */
function removeClient(dir, { ours }) {
  const out = { dir, removed: 0, kept: [], deletedDir: false };
  if (!dir || !exists(dir)) return out;
  if (ours) {
    rm(dir);
    out.deletedDir = true;
    return out;
  }
  for (const n of fs.readdirSync(dir)) {
    if (CLIENT_ENTRY.test(n)) {
      rm(path.join(dir, n));
      out.removed++;
    } else out.kept.push(n);
  }
  if (!out.kept.length) {
    try {
      fs.rmdirSync(dir);
      out.deletedDir = true;
    } catch {
      /* in use or not empty: left */
    }
  }
  return out;
}

/**
 * Pick the launcher paths the cleanup script may delete. Anything that does not look like ours is dropped.
 * @param {{ installRoot?: string|null, userData?: string, portableExe?: string, appImage?: string, shortcutDirs?: string[],
 *   rootName: string, display: string }} o
 * @returns {{dirs: string[], files: string[]}}
 */
function launcherTargets(o) {
  const dirs = [];
  const files = [];
  const named = (p) => !!p && path.basename(path.resolve(p)).toLowerCase() === o.rootName.toLowerCase();
  if (named(o.installRoot) && exists(o.installRoot)) dirs.push(path.resolve(o.installRoot));
  if (named(o.userData) && exists(o.userData) && !dirs.some((d) => same(d, o.userData)))
    dirs.push(path.resolve(o.userData));
  for (const f of [o.portableExe, o.appImage])
    if (f && /\.(exe|appimage)$/i.test(f) && exists(f) && !dirs.some((d) => path.resolve(f).toLowerCase().startsWith(d.toLowerCase() + path.sep)))
      files.push(path.resolve(f));
  for (const d of o.shortcutDirs || [])
    for (const n of [o.display + '.lnk', o.rootName + '.lnk']) {
      const f = path.join(d, n);
      if (exists(f)) files.push(f);
    }
  return { dirs, files };
}

const psq = (s) => "'" + String(s).replace(/'/g, "''") + "'";
const shq = (s) => "'" + String(s).replace(/'/g, "'\\''") + "'";

/**
 * Build the script that deletes the launcher once its process has ended.
 * @param {{ pid: number, dirs: string[], files: string[], platform: string }} o
 * @returns {{cmd: string, args: string[]}}
 */
function cleanupCommand({ pid, dirs, files, platform }) {
  const all = [...files, ...dirs];
  if (platform === 'win32') {
    const list = all.map(psq).join(',');
    const ps =
      `$ErrorActionPreference='SilentlyContinue'; Wait-Process -Id ${Number(pid)} -Timeout 120; Start-Sleep -Seconds 2; ` +
      `foreach($p in @(${list})){ for($i=0;$i -lt 10 -and (Test-Path -LiteralPath $p);$i++){ Remove-Item -LiteralPath $p -Recurse -Force; if(Test-Path -LiteralPath $p){Start-Sleep -Milliseconds 500} } }`;
    return { cmd: 'powershell.exe', args: ['-NoProfile', '-NonInteractive', '-WindowStyle', 'Hidden', '-Command', ps] };
  }
  const sh =
    `i=0; while kill -0 ${Number(pid)} 2>/dev/null && [ $i -lt 120 ]; do sleep 1; i=$((i+1)); done; sleep 2; ` +
    `rm -rf -- ${all.map(shq).join(' ')}`;
  return { cmd: '/bin/sh', args: ['-c', sh] };
}

module.exports = { CLIENT_ENTRY, removeMod, removeClient, launcherTargets, cleanupCommand };
