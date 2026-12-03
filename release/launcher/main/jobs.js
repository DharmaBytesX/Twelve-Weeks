/**
 * @file Long-running job controller for update, Play, SP/MP and self-update.
 *
 * Each job kind is its own async function (runUpdate, runPlay, runPlaySp, switchMode,
 * selfUpdate); they all enter through `withJob(kind, fn)`, which owns the busy guard, the
 * AbortController and the busy/release events. New job kinds only need their own function.
 */
'use strict';

const fs = require('fs');
const os = require('os');
const path = require('path');
const { spawn } = require('child_process');
const { app, dialog, shell } = require('electron');
const game = require('../lib/game');
const upd = require('../lib/update');
const mapsLib = require('../lib/maps');
const mapsRemote = require('../lib/maps-remote');
const mapsConvert = require('../lib/maps-convert');
const linux = require('../lib/linux');
const installer = require('./install');
const uninst = require('../lib/uninstall');
const quarantine = require('../lib/game/quarantine');

/**
 * Create the controller for all long-running launcher jobs.
 * @param {{ runtime: object, config: object, paths: object, log: Function, send: Function, getWindow: Function, mode: object, locale: object }} options
 * @returns {object} Job API used by IPC and the renderer.
 */
function createJobs({ runtime, config, paths, log, send, getWindow, mode, locale, ban }) {
  const I18N = locale.I18N;
  let kind = null;
  let abort = null;
  let slimChild = null;
  let leaving = false; // the launcher closes for a self-update or an uninstall

  function guard(nextKind) {
    if (kind) throw new Error(`Busy (${kind}). Wait for it to finish.`);
    kind = nextKind;
    abort = new AbortController();
    send('busy', kind);
  }

  function release() {
    kind = null;
    abort = null;
    send('busy', null);
  }

  /**
   * Run one job kind under the shared busy guard.
   * @param {string} nextKind
   * @param {Function} fn
   * @returns {Promise<*>}
   */
  async function withJob(nextKind, fn) {
    guard(nextKind);
    try {
      return await fn();
    } finally {
      release();
    }
  }

  const confirmEndDialog = async (pids, then) =>
    (
      await dialog.showMessageBox(getWindow(), {
        type: 'question',
        buttons: [I18N.T('End it'), I18N.T('Leave it')],
        defaultId: 1,
        cancelId: 1,
        title: 'Twelve Weeks',
        message: I18N.T('A game process from an earlier start is still running without a window.'),
        detail:
          then === 'switch'
            ? I18N.T(
                'tlou-ii.exe (pid {pids}) has had no window for more than 90 seconds, so it is probably stuck. End it so the switch can go on?',
                { pids: pids.join(', ') },
              )
            : I18N.T(
                'tlou-ii.exe (pid {pids}) has had no window for more than 90 seconds, so it is probably stuck. End it and start the game?',
                { pids: pids.join(', ') },
              ),
      })
    ).response === 0;

  // the game runs without the mod (plain single-player menu): say what to do (lib/game/play.js watchModLoad)
  const modMissingDialog = async ({ steamStarted }) => {
    try {
      await dialog.showMessageBox(getWindow(), {
        type: 'warning',
        buttons: [I18N.T('OK')],
        title: 'Twelve Weeks',
        message: steamStarted
          ? I18N.T('Steam started the game again without the mod.')
          : I18N.T('The game started without the mod.'),
        detail: steamStarted
          ? I18N.T(
              'The game the launcher started closed right away and Steam started its own copy, which shows the single-player menu. Close the game, exit Steam completely (Steam menu > Exit), start Steam again and wait until it is signed in, then press PLAY here.',
            )
          : I18N.T(
              'The mod did not load within 90 seconds, so the game shows the single-player menu. Close the game, press Verify / Repair in Settings > Files, then press PLAY again.',
            ),
      });
    } catch {}
  };

  async function runUpdate({ full = false } = {}) {
    if (ban) ban.assertNotBanned();
    upd.resetDown();
    return withJob('update', async () => {
      try {
        const host = paths.fileHost();
        if (!host) throw new Error('No file host configured (Settings > Files).');
        await upd.refuseIfGameRunning(game.gameStatus, {
          confirmEnd: confirmEndDialog,
          procs: game.psGameProcs,
          ours: game.startedPids,
          kill: game.killProc,
          log,
        });
        const dir = paths.clientDir();
        fs.mkdirSync(dir, { recursive: true });
        send('progress', { phase: 'check', done: 0, total: 1 });
        const recovered = await upd.recoverStaged(dir);
        if (recovered.pending)
          log(
            `Earlier update was not finished: ${
              recovered.complete
                ? 'completed it'
                : `${recovered.missing.length} file(s) are still missing, downloading them`
            }.`,
          );
        let manifest;
        try {
          manifest = await paths.getManifest(host, 3);
        } catch (e) {
          throw upd.explainError(e);
        }
        const cache = path.join(runtime.userData, 'hashcache.json');
        let list;
        if (full) {
          send('progress', { phase: 'verify', done: 0, total: 1 });
          list = await upd.diffFiles(manifest, dir, cache, {
            full: true,
            onProgress: (p) => send('progress', p),
          });
        } else list = await upd.diffFiles(manifest, dir, cache);
        log(
          `${full ? 'Verify' : 'Update'}: ${list.length} file(s) to download (${list.reduce(
            (a, f) => a + f.size,
            0,
          )} bytes), manifest ${manifest.version}`,
        );
        if (list.length) {
          await upd.downloadAll(list, dir, {
            signal: abort.signal,
            stage: true,
            log,
            onProgress: (p) => send('progress', { phase: 'download', ...p }),
          });
          await upd.applyStaged(list, dir, manifest);
        }
        await upd.sweepStale(manifest, dir);
        await upd.clearJournal(dir);
        await upd.pruneOld(manifest, dir, path.join(dir, '.t2r-files.json'));
        try {
          fs.writeFileSync(cache, '{}');
        } catch {
          /* cache is optional */
        }
        log(`Client is up to date (${manifest.version}).`);
        return { ok: true, version: manifest.version, downloaded: list.length };
      } catch (e) {
        const explained = upd.explainError(e, e && e.path);
        if (explained !== e) log(`Update failed: ${e && e.message}`);
        throw explained;
      }
    });
  }

  /**
   * MAPS tab, TEMPORARY: download the prebuilt Part I map pack from the update server into <game dir>	2r-maps\.
   * @returns {Promise<object>}
   */
  async function refuseIfGameUp() {
    let s = null;
    try {
      s = await game.gameStatus();
    } catch {
      return;
    }
    if (s && (s.running || s.starting))
      throw new Error('The game is running. Close it first: it uses these map files.');
  }

  async function runMapsDownload(sids = []) {
    return withJob('maps', async () => {
      await refuseIfGameUp();
      const host = paths.fileHost();
      if (!host) throw new Error('No file host configured (Settings > Files).');
      if (!game.isGameDir(config.values.game_dir))
        throw new Error('Game folder not set. Open Settings > Game.');
      if (config.writesBlocked())
        throw new Error(
          'Test mode: map files are only written to a game folder inside the temp dir.',
        );
      send('progress', { phase: 'check', done: 0, total: 1 });
      try {
        const r = await mapsRemote.downloadRemotePack(host, config.values.game_dir, {
          signal: abort.signal,
          sids,
          onProgress: (p) =>
            send('progress', {
              phase: 'play-maps',
              label: 'Downloading Part I maps',
              unit: 'bytes',
              ...p,
            }),
        });
        log(
          `Part I maps: ${r.pack} ready (${r.downloaded} of ${r.files} files downloaded, ${r.bytes} bytes).`,
        );
        return { ...r };
      } catch (e) {
        const explained = upd.explainError(e, e && e.path);
        if (explained !== e) log(`Part I maps download failed: ${e && e.message}`);
        throw explained;
      }
    });
  }

  /**
   * MAPS tab: convert the Part I install with p1conv into <game dir>	2r-maps\part1\ (the permanent route).
   * @returns {Promise<object>}
   */
  async function runMapsConvert() {
    return withJob('maps', async () => {
      await refuseIfGameUp();
      if (!game.isGameDir(config.values.game_dir))
        throw new Error('Game folder not set. Open Settings > Game.');
      if (config.writesBlocked())
        throw new Error(
          'Test mode: map files are only written to a game folder inside the temp dir.',
        );
      send('progress', { phase: 'check', done: 0, total: 1 });
      // the converter + this build's recipe from the update server (F2_P1CONV + F2_P1RECIPE: a local converter / recipe, dev and tests)
      let exe = mapsConvert.converterPath(runtime.userData);
      let recipe = process.env.F2_P1RECIPE || '';
      let buildId = '';
      if (!(process.env.F2_P1CONV && recipe)) {
        const imp = await mapsConvert.fetchImporter(paths.fileHost());
        // the recipe must be for the game data this launcher plays: the client's winmm names the part1.dat build it maps
        const want = mapsLib.winmmPart1Id(path.join(paths.clientDir(), 'winmm.dll'));
        if (want && want.toString('hex') !== imp.buildId)
          throw new Error(
            'The Part I importer on the server is for another game version. Press UPDATE first.',
          );
        const got = await mapsConvert.ensureImporter(paths.fileHost(), runtime.userData, {
          signal: abort.signal,
          importer: imp,
          onProgress: (p) =>
            send('progress', {
              phase: 'play-maps',
              label: 'Downloading the Part I importer',
              unit: 'bytes',
              ...p,
            }),
        });
        exe = process.env.F2_P1CONV ? exe : got.exe;
        recipe = got.recipe;
        buildId = got.buildId;
        log(`Part I importer ready: build ${buildId}, converter ${path.basename(got.exe)}.`);
      }
      if (!exe) throw new Error('The Part I converter is not installed.');
      // Linux: p1conv.exe under Proton (Part I's archives need the game's Windows Oodle DLL), in the slim tool's prefix
      let wrap = {};
      if (process.platform === 'linux') {
        const proton = linux.findProton();
        if (!proton)
          throw new Error(
            'No Proton was found in your Steam folders: the Part I importer runs under Proton. Install Proton Experimental in Steam.',
          );
        const prefix = path.join(runtime.userData, 't2r-steam-prefix');
        fs.mkdirSync(prefix, { recursive: true });
        wrap = {
          command: path.join(proton, 'proton'),
          prefixArgs: ['run', exe],
          env: linux.protonEnv(proton, prefix),
          pathArg: linux.winPath,
        };
      }
      // the bar says what runs from the converter's start on: its first stages send no progress for minutes (R: "stuck at Checking for updates")
      // + elapsed time, ticking every 5 s: a level of the first map converts for minutes with the bar standing still
      const t0 = Date.now();
      let lastP = { done: 0, total: 0 };
      const sendConv = () =>
        send('progress', {
          phase: 'play-maps',
          label: 'Converting Part I maps',
          unit: 'pct',
          ...lastP,
          elapsed: Math.round((Date.now() - t0) / 1000),
        });
      sendConv();
      const tick = setInterval(sendConv, 5000);
      log(
        `Part I maps: starting the converter (${process.platform === 'linux' ? 'Proton' : 'Windows'}), recipe ${path.basename(recipe)}.`,
      );
      const r = await mapsConvert
        .convertFromInstall({
          exe,
          ...wrap,
          recipe,
          buildId,
          workDir: path.join(mapsConvert.importerDir(runtime.userData), 'work'),
          part1Dir: config.values.tlou1_dir,
          gameDir: config.values.game_dir,
          signal: abort.signal,
          log,
          onProgress: (p) => {
            lastP = p;
            sendConv();
          },
        })
        .finally(() => clearInterval(tick));
      log(`Part I maps: converted ${r.files} files (${r.bytes} bytes).`);
      return { ...r };
    });
  }

  async function runPlay(opts = {}) {
    if (ban) ban.assertNotBanned();
    if (process.env.F2_SHOT || process.env.F2_NO_GAME)
      throw new Error('Play is disabled in test / screenshot mode.');
    if (config.writesBlocked())
      throw new Error(
        'Test mode: Play only runs against a game folder inside the temp dir (never the real game).',
      );
    return withJob('play', async () => {
      if (mode.current())
        throw new Error(
          'The launcher is in single-player mode (the mod is switched off). Press SWITCH TO MP first.',
        );
      if (!game.isGameDir(config.values.game_dir))
        throw new Error('Game folder not set. Open Settings > Game.');
      config.adoptIdentity();
      const server = paths.serverAddress();
      if (!server)
        throw new Error(
          'No server address. Set it in Settings > Game (or ship server.txt in the client files).',
        );
      const result = await game.play({
        clientDir: paths.clientDir(),
        cfg: config.values,
        server,
        debugMode: !!config.values.debug_mode,
        skipCheck: !!opts.skipCheck,
        reinstall: !!opts.reinstall,
        log,
        userData: runtime.userData,
        healthFile: path.join(runtime.userData, 'play-health.json'),
        progress: (p) => send('progress', p),
        onChild: (child) => {
          slimChild = child;
          child.once('close', () => {
            if (slimChild === child) slimChild = null;
          });
        },
        onModMissing: modMissingDialog,
        confirmEnd: confirmEndDialog,
      });
      try {
        return { ok: true, ...result };
      } finally {
        slimChild = null;
      }
    });
  }

  async function runPlaySp() {
    // no ban gate: single player is the plain game without the mod, our server is never contacted, so a ban from Twelve Weeks
    // does not take The Last of Us Part II away (the ban screen offers SWITCH TO SP / PLAY SINGLEPLAYER)
    if (process.env.F2_SHOT || process.env.F2_NO_GAME)
      throw new Error('Play is disabled in test / screenshot mode.');
    if (config.writesBlocked())
      throw new Error(
        'Test mode: Play only runs against a game folder inside the temp dir (never the real game).',
      );
    return withJob('play', async () => {
      if (!mode.current())
        throw new Error('The launcher is in multiplayer mode. Press SWITCH TO SP first.');
      const result = await game.playSingleplayer({
        cfg: config.values,
        log,
        progress: (p) => send('progress', p),
        openUrl: async (url) => {
          if (runtime.isLinux) {
            const command = linux.steamLaunchCommand();
            spawn(command.cmd, command.args, { detached: true, stdio: 'ignore' }).unref();
          } else await shell.openExternal(url);
        },
      });
      return { ok: true, ...result };
    });
  }

  async function switchMode(to) {
    if (process.env.F2_SHOT || process.env.F2_NO_GAME)
      throw new Error('Switching is disabled in test / screenshot mode.');
    if (config.writesBlocked())
      throw new Error(
        'Test mode: switching only runs against a game folder inside the temp dir (never the real game).',
      );
    if (!game.isGameDir(config.values.game_dir))
      throw new Error('Game folder not set. Open Settings > Game.');
    if (ban && to === 'mp') ban.assertNotBanned(); // a banned player may leave multiplayer, not come back to it
    return withJob('sp', async () => {
      let result;
      //  : a tlou-ii.exe without a window made every SWITCH answer "the game is running" (14 times in one log) while
      // Play and Update offer to end it; the switch asks the same question. The switch's own check below still has the last word.
      try {
        await upd.refuseIfGameRunning(game.gameStatus, {
          confirmEnd: (pids) => confirmEndDialog(pids, 'switch'),
          procs: game.psGameProcs,
          ours: game.startedPids,
          kill: game.killProc,
          log,
          then: 'switch',
        });
      } catch {}
      if (to === 'sp') {
        result = await game.spDisable(config.values.game_dir);
        config.values.sp_mode = true;
        config.values.sp_auto = false;
        // VN45 : Play moves other mods' loaders and *.asi / psarc files to twelve-weeks-moved; single player gets them back
        try {
          const back = quarantine.restoreMoved(config.values.game_dir, log);
          if (back.length) result.restored = back.length;
        } catch (e) {
          log(`Other mods' files could not be put back for single player (${e.code || e.message}).`);
        }
      } else {
        result = await game.spEnable(config.values.game_dir);
        config.values.sp_mode = false;
        config.values.sp_auto = false;
      }
      config.save();
      log(
        `SWITCH TO ${to.toUpperCase()}: ${
          result.already
            ? 'already done'
            : `${result.moved} mod entries moved${
                to === 'sp'
                  ? ' to ' + game.spmode.disabledDir(config.values.game_dir)
                  : ' back into the game folder'
              }`
        }${result.needsRepair ? ' (winmm.dll damaged: repair needed)' : ''}`,
      );
      return {
        mode: to,
        ...result,
        folder: game.spmode.disabledDir(config.values.game_dir),
      };
    });
  }

  // UNINSTALL (Settings > Files, lib/uninstall.js): the mod leaves the game folder through the SP switch and is deleted, then the client files;
  // with launcher: true a detached script deletes the launcher after it quits. The next PLAY (if the launcher stays) downloads and installs again.
  async function uninstall(opts = {}) {
    if (process.env.F2_SHOT || process.env.F2_NO_GAME)
      throw new Error('Disabled in test / screenshot mode.');
    if (config.writesBlocked())
      throw new Error(
        'Test mode: uninstall only runs against a game folder inside the temp dir (never the real game).',
      );
    return withJob('uninstall', async () => {
      const gameDir = config.values.game_dir;
      // the player's own mods never go with the mod: parked loader files first (the disabled folder is deleted), set-aside files after
      if (game.isGameDir(gameDir)) await game.spGiveBack(gameDir);
      const mod = game.isGameDir(gameDir)
        ? await uninst.removeMod(gameDir, { disable: game.spDisable })
        : null;
      if (mod) quarantine.restoreMoved(gameDir, log);
      const dir = paths.clientDir();
      const same = (a, b) => path.resolve(a).toLowerCase() === path.resolve(b).toLowerCase();
      const ours =
        same(dir, path.join(runtime.userData, 'client')) ||
        same(dir, path.join(paths.portableDir(), 'client'));
      const client = uninst.removeClient(dir, { ours });
      config.values.sp_mode = false;
      config.values.sp_auto = false;
      config.save();
      log(
        `UNINSTALL: ${
          mod ? `${mod.moved} mod entries left ${gameDir}, ${mod.folder} ${mod.deleted ? 'deleted' : 'not there'}` : 'no game folder set'
        }; client ${dir} ${
          client.deletedDir ? 'deleted' : `${client.removed} entries deleted, kept: ${client.kept.join(', ') || '-'}`
        }`,
      );
      let launcher = false;
      if (opts.launcher && app.isPackaged) {
        const t = uninst.launcherTargets({
          installRoot: runtime.installRoot,
          userData: runtime.userData,
          portableExe: process.env.PORTABLE_EXECUTABLE_FILE,
          appImage: process.env.APPIMAGE,
          shortcutDirs: runtime.isLinux ? [] : installer.shortcutDirs(),
          rootName: installer.ROOT_NAME,
          display: installer.DISPLAY,
        });
        log(`UNINSTALL: launcher removal after quit: ${[...t.files, ...t.dirs].join(' | ') || 'nothing found'}`);
        const c = uninst.cleanupCommand({ pid: process.pid, ...t, platform: process.platform });
        spawn(c.cmd, c.args, { detached: true, stdio: 'ignore', windowsHide: true }).unref();
        launcher = true;
        leaving = true;
        setTimeout(() => app.quit(), 6000); // the renderer shows the result first
      }
      return { mod, client, launcher, clientDir: dir };
    });
  }

  async function selfUpdate() {
    upd.resetDown();
    const host = paths.fileHost();
    const manifest = await paths.getManifest(host);
    const launcher = runtime.isLinux ? manifest.launcher_linux : manifest.launcher;
    if (!launcher || !launcher.url) throw new Error('The server lists no launcher build.');
    if (
      runtime.isLinux
        ? !process.env.APPIMAGE
        : !process.env.PORTABLE_EXECUTABLE_FILE && !runtime.installRoot
    )
      throw new Error(
        runtime.isLinux
          ? 'Self-update only works from the AppImage.'
          : 'Self-update only works from the packaged portable exe.',
      );
    return withJob('update', async () => {
      if (!runtime.isLinux && !runtime.installRoot)
        upd.assertWritableNextTo(process.env.PORTABLE_EXECUTABLE_FILE);
      send('progress', {
        phase: 'launcher-swap',
        label: 'Updating the launcher',
        unit: 'none',
        done: 0,
        total: 0,
      });
      const tmp = path.join(os.tmpdir(), 'factions2-launcher-update');
      fs.mkdirSync(tmp, { recursive: true });
      const downloaded = await upd.downloadLauncher(
        launcher,
        host,
        tmp,
        (p) => send('progress', { phase: 'launcher', ...p }),
        abort.signal,
      );
      if (runtime.isLinux) {
        const target = process.env.APPIMAGE;
        fs.chmodSync(downloaded, 0o755);
        try {
          fs.renameSync(downloaded, target);
        } catch {
          fs.copyFileSync(downloaded, target + '.new');
          fs.chmodSync(target + '.new', 0o755);
          fs.renameSync(target + '.new', target);
        }
        spawn(target, [], { detached: true, stdio: 'ignore' }).unref();
        leaving = true;
        setTimeout(() => app.quit(), 300);
        return { ok: true };
      }
      if (runtime.installRoot) {
        // fixed-root layout: nothing of ours is replaced. The downloaded build (a portable exe) installs itself as
        // app-<version> next to the others and starts the SAME exe path again, so shortcuts and the taskbar pin keep working.
        const staged = path.join(tmp, 'TwelveWeeks-Launcher-update.exe');
        fs.renameSync(downloaded, staged);
        spawn(staged, [], {
          detached: true,
          stdio: 'ignore',
          env: installer.cleanEnv(),
          cwd: tmp,
        }).unref();
        log(
          `Launcher self-update: handing over to ${manifest.launcher.version || '?'} (fixed root)`,
        );
        leaving = true;
        setTimeout(() => app.quit(), 600);
        return { ok: true };
      }
      const target = process.env.PORTABLE_EXECUTABLE_FILE;
      const bat = path.join(tmp, 'swap.bat');
      fs.writeFileSync(
        bat,
        `@echo off\r\nchcp 65001 >nul\r\nset n=0\r\n:w\r\nset /a n+=1\r\ncopy /y "${downloaded}" "${target}.new" >nul 2>nul && move /y "${target}.new" "${target}" >nul 2>nul && goto ok\r\nif %n% GEQ 30 goto fail\r\nping -n 2 127.0.0.1 >nul\r\ngoto w\r\n:ok\r\nstart "" "${target}"\r\ndel "${downloaded}" >nul 2>nul\r\nexit /b 0\r\n:fail\r\nstart "" "${downloaded}"\r\n`,
      );
      spawn('cmd.exe', ['/c', bat], {
        detached: true,
        stdio: 'ignore',
        windowsHide: true,
      }).unref();
      log(`Launcher self-update: restarting into ${manifest.launcher.version || '?'}`);
      leaving = true;
      setTimeout(() => app.quit(), 600);
      return { ok: true };
    });
  }

  function cancel() {
    if (abort) abort.abort();
    return { ok: true };
  }

  function shouldConfirmClose() {
    return !!kind && !(kind === 'update' && !abort) && !runtime.isScreenshot;
  }

  function shutdown() {
    if (slimChild && !slimChild.killed) {
      try {
        slimChild.kill();
      } catch {
        /* already gone */
      }
    }
  }

  return {
    get leaving() {
      return leaving;
    },
    get isBusy() {
      return kind !== null;
    },
    get kind() {
      return kind;
    },
    runUpdate,
    runMapsDownload,
    runMapsConvert,
    runPlay,
    runPlaySp,
    switchMode,
    uninstall,
    selfUpdate,
    cancel,
    shouldConfirmClose,
    shutdown,
  };
}

module.exports = { createJobs };
