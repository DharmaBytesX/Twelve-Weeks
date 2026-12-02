/**
 * @file Locate the game, Steam libraries, executable metadata and build stamps.
 */
'use strict';

const fs = require('fs');
const path = require('path');
const linux = require('../linux');
const { run, exists } = require('./util');

const STEAM_APP_ID = '2531310';
const EXE_TIMESTAMP = 0x687df976;
const EXE_IMAGE_SIZE = 0x9a68000;
// tlou-ii-l.exe: the same game version built without AVX2 / BMI2 (AVX1 only), shipped by Steam next to tlou-ii.exe; Steam starts it on a CPU
// without AVX2. The mod has a second address set for it (tools/ext/exe_l): winmm.dll / t2r-ext.dll patched by t2r-exe-l/*.patch.
const EXE_L = 'tlou-ii-l.exe';
const EXE_L_TIMESTAMP = 0x687dfaa4;
const EXE_L_IMAGE_SIZE = 0x9aa0000;
// Epic Games: the same compile as Steam's (same timestamps), only the store code differs, so SizeOfImage tells the stores apart (both
// files checked). One winmm.dll runs on all four exes (exe-build.cpp); the ext needs its own byte patches per exe (t2r-exe-<variant>).
const EXE_EPIC_IMAGE_SIZE = 0x9a6a000;
const EXE_EPIC_L_IMAGE_SIZE = 0x9aa1000;
/** The exe builds the mod has addresses for. variant = the t2r-exe-<variant> patch set ('steam' = none, the files as shipped). */
const EXE_BUILDS = [
  { variant: 'steam', store: 'steam', name: 'tlou-ii.exe', ts: EXE_TIMESTAMP, size: EXE_IMAGE_SIZE },
  { variant: 'l', store: 'steam', name: EXE_L, ts: EXE_L_TIMESTAMP, size: EXE_L_IMAGE_SIZE },
  { variant: 'epic', store: 'epic', name: 'tlou-ii.exe', ts: EXE_TIMESTAMP, size: EXE_EPIC_IMAGE_SIZE },
  { variant: 'epicl', store: 'epic', name: EXE_L, ts: EXE_L_TIMESTAMP, size: EXE_EPIC_L_IMAGE_SIZE },
];

/**
 * Return the platform Steam root used by the launcher.
 * @returns {string}
 */
async function steamPath() {
  if (process.platform === 'linux') return linux.steamRoots()[0] || null;
  const r = await run('reg', ['query', 'HKCU\\Software\\Valve\\Steam', '/v', 'SteamPath']);
  const m = /SteamPath\s+REG_SZ\s+(.+)/.exec(r.stdout);
  return m ? m[1].trim().replace(/\//g, '\\') : null;
}

/**
 * Parse Steam's libraryfolders.vdf into library paths.
 * @param {string} text
 * @returns {string[]}
 */
function parseLibraryFolders(text) {
  const out = [];
  const re = /"path"\s+"([^"]+)"/g;
  let m;
  while ((m = re.exec(text))) out.push(m[1].replace(/\\\\/g, '\\'));
  return out;
}

/**
 * Find candidate The Last of Us Part II install directories.
 * @returns {string[]}
 */
async function findGameDirs() {
  if (process.platform === 'linux') return linux.findGameDirs();
  const found = [];
  const add = (d) => {
    if (d && exists(path.join(d, 'tlou-ii.exe')) && !found.includes(d)) found.push(d);
  };
  const roots = [];
  const sp = await steamPath();
  if (sp) {
    const vdf = path.join(sp, 'steamapps', 'libraryfolders.vdf');
    if (exists(vdf)) {
      let text = '';
      try {
        text = fs.readFileSync(vdf, 'utf8');
      } catch {}
      // prefer the library that lists app 2531310 (its appmanifest names the install dir)
      for (const lib of parseLibraryFolders(text)) {
        const common = path.join(lib, 'steamapps', 'common');
        roots.push(common);
        const acf = path.join(lib, 'steamapps', `appmanifest_${STEAM_APP_ID}.acf`);
        if (exists(acf)) {
          try {
            const m = /"installdir"\s+"([^"]+)"/.exec(fs.readFileSync(acf, 'utf8'));
            if (m) add(path.join(common, m[1]));
          } catch {}
        }
      }
    }
  }
  for (const e of epicInstalls()) add(e.dir); // Epic Games Store installs (any drive, any folder name)
  const drives = [];
  for (let c = 67; c <= 90; c++) {
    const d = String.fromCharCode(c) + ':\\';
    if (exists(d)) drives.push(d);
  }
  for (const d of drives) {
    for (const sub of [
      'Games',
      'Program Files\\Epic Games',
      'Program Files (x86)\\Steam\\steamapps\\common',
      'SteamLibrary\\steamapps\\common',
      'Program Files\\Steam\\steamapps\\common',
    ])
      roots.push(path.join(d, sub));
  }
  for (const r of [...new Set(roots)]) {
    let ents = [];
    try {
      ents = fs.readdirSync(r, { withFileTypes: true });
    } catch {
      continue;
    }
    for (const e of ents) if (e.isDirectory()) add(path.join(r, e.name));
  }
  return found;
}

// ---- Epic Games Store. The Epic launcher keeps one JSON manifest per install in
// %ProgramData%\Epic\EpicGamesLauncher\Data\Manifests\*.item ({DisplayName, InstallLocation, AppName, LaunchExecutable, ...}) and writes a
// .egstore folder into every game folder it installs. Steam is still needed for the Steam helper (match traffic, the player's name).
/**
 * Return the Epic launcher's manifest folder.
 * @param {object} [env]
 * @returns {string}
 */
const epicManifestDir = (env = process.env) =>
  path.join(env.ProgramData || env.PROGRAMDATA || 'C:\ProgramData', 'Epic', 'EpicGamesLauncher', 'Data', 'Manifests');
/**
 * Read the Epic installs of the game (manifests whose LaunchExecutable is tlou-ii.exe, or whose folder has it).
 * @param {string} [dir] manifest folder
 * @returns {{dir: string, appName: string, version: string}[]}
 */
function epicInstalls(dir = epicManifestDir()) {
  const out = [];
  let names = [];
  try {
    names = fs.readdirSync(dir).filter((n) => /\.item$/i.test(n));
  } catch {
    return out;
  }
  for (const n of names) {
    try {
      const m = JSON.parse(fs.readFileSync(path.join(dir, n), 'utf8'));
      const loc = m && m.InstallLocation ? path.normalize(String(m.InstallLocation)) : '';
      if (!loc) continue;
      const exe = /(^|[\/])tlou-ii\.exe$/i.test(String(m.LaunchExecutable || ''));
      if (exe || exists(path.join(loc, 'tlou-ii.exe')))
        out.push({ dir: loc, appName: String(m.AppName || ''), version: String(m.AppVersionString || '') });
    } catch {
      /* a half-written or foreign manifest */
    }
  }
  return out;
}
/**
 * Tell which store a game folder comes from.
 * @param {string} gameDir
 * @param {string} [manifestDir]
 * @returns {'epic'|'steam'|'unknown'}
 */
function gameStore(gameDir, manifestDir) {
  if (!gameDir) return 'unknown';
  if (exists(path.join(gameDir, '.egstore'))) return 'epic';
  const me = path.resolve(gameDir).toLowerCase();
  if (epicInstalls(manifestDir).some((e) => path.resolve(e.dir).toLowerCase() === me)) return 'epic';
  if (/[\/]steamapps[\/]common[\/]/i.test(path.resolve(gameDir) + path.sep) || exists(path.join(gameDir, 'steam_api64.dll')))
    return 'steam';
  return 'unknown';
}

/**
 * Check whether a directory contains the expected game executable.
 * @param {string} d
 * @returns {boolean}
 */
const isGameDir = (d) => !!d && exists(path.join(d, 'tlou-ii.exe'));

// Every hard-coded address of winmm.dll / t2r-ext.dll is for tlou-ii.exe 1.6.10721 (PE timestamp + image size, same constants as
// tools/ext/t2r_shared.h). Older t2r-ext.c builds had no guard of their own: on another build (a Steam update) they patched the wrong bytes and
// the game crashed or misbehaved with no message (the ext checks the stamp and stays off). name: tlou-ii.exe or tlou-ii-l.exe. known: true / false, or null when the exe is not a readable PE (a test stub): never blocks then.
/**
 * Read the executable build stamp. variant / store: which of EXE_BUILDS it is, by the file itself and not by its folder (a player can have
 * Steam's exe in an Epic folder).
 * @param {string} gameDir
 * @returns {{known: boolean|null, ts?: number, size?: number, variant?: string, store?: string}}
 */
function exeBuild(gameDir, name = 'tlou-ii.exe') {
  try {
    const fd = fs.openSync(path.join(gameDir, name), 'r');
    try {
      const b = Buffer.alloc(4096);
      fs.readSync(fd, b, 0, 4096, 0);
      if (b.readUInt16LE(0) !== 0x5a4d) return { known: null };
      const nt = b.readUInt32LE(0x3c);
      if (nt + 24 + 60 > 4096 || b.readUInt32LE(nt) !== 0x4550) return { known: null };
      const ts = b.readUInt32LE(nt + 8),
        size = b.readUInt32LE(nt + 24 + 56);
      const hit = EXE_BUILDS.find((x) => x.name === name && x.ts === ts && x.size === size);
      return hit ? { known: true, ts, size, variant: hit.variant, store: hit.store } : { known: false, ts, size };
    } finally {
      fs.closeSync(fd);
    }
  } catch {
    return { known: null };
  }
}

// Does the CPU have AVX2? tlou-ii.exe needs it (BMI2 / FMA / AVX2 code); without it the game stops at once with an illegal instruction.
// Windows: IsProcessorFeaturePresent(PF_AVX2_INSTRUCTIONS_AVAILABLE = 40). A Windows 10 older than 20H1 does not know feature 40 and says no
// for every CPU: the launcher then picks tlou-ii-l.exe, which runs on AVX2 CPUs too (only the AVX1 subset). Linux: the cpu flags.
// true / false; null = could not be read (the launcher keeps tlou-ii.exe then, as before). Read once per launcher run.
let avx2Cache;
async function cpuHasAvx2(plat = process.platform) {
  if (avx2Cache !== undefined) return avx2Cache;
  let v = null;
  try {
    if (plat === 'linux') {
      const t = fs.readFileSync('/proc/cpuinfo', 'utf8');
      const m = /^flags\s*:(.*)$/m.exec(t);
      if (m) v = m[1].split(/\s+/).includes('avx2');
    } else {
      const ps =
        "Add-Type -Namespace T2R -Name Cpu -MemberDefinition '[DllImport(\"kernel32.dll\")] public static extern bool IsProcessorFeaturePresent(uint f);';" +
        "'{0} {1}' -f [int][T2R.Cpu]::IsProcessorFeaturePresent(40), [int][T2R.Cpu]::IsProcessorFeaturePresent(39)";
      const r = await run('powershell.exe', ['-NoProfile', '-NonInteractive', '-Command', ps], { low: true });
      const m = /([01]) ([01])/.exec(r.stdout || '');
      if (m) v = m[1] === '1';
    }
  } catch {}
  avx2Cache = v;
  return v;
}

/**
 * Which game exe this PC starts: tlou-ii-l.exe when the CPU has no AVX2 (or the player picked it), else tlou-ii.exe.
 * cfg.game_exe: 'auto' (default) | 'tlou-ii.exe' | 'tlou-ii-l.exe'.
 * @param {string} gameDir
 * @param {object} cfg
 * @param {{avx2?: boolean|null, plat?: string}} [o]
 * @returns {Promise<{name: string, variant: 'steam'|'l'|'epic'|'epicl', why: string}>}
 */
async function chooseGameExe(gameDir, cfg = {}, o = {}) {
  const pick = String(cfg.game_exe || 'auto').toLowerCase();
  const hasL = exists(path.join(gameDir, EXE_L));
  // the variant comes from the file: Steam's and Epic's exe have the same name. A file that is none of EXE_BUILDS = the Steam pair, as before
  const of = (name, why) => ({ name, variant: exeBuild(gameDir, name).variant || (name === EXE_L ? 'l' : 'steam'), why });
  if (pick === EXE_L) return of(EXE_L, 'picked in the settings');
  if (pick === 'tlou-ii.exe') return of('tlou-ii.exe', 'picked in the settings');
  const avx2 = 'avx2' in o ? o.avx2 : await cpuHasAvx2(o.plat);
  if (avx2 === false && hasL) return of(EXE_L, 'this CPU has no AVX2');
  if (avx2 === false) return of('tlou-ii.exe', `this CPU has no AVX2, but ${EXE_L} is not in the game folder`);
  return of('tlou-ii.exe', avx2 ? 'this CPU has AVX2' : 'the CPU features could not be read');
}

module.exports = {
  STEAM_APP_ID,
  EXE_TIMESTAMP,
  EXE_IMAGE_SIZE,
  EXE_L,
  EXE_L_TIMESTAMP,
  EXE_L_IMAGE_SIZE,
  EXE_EPIC_IMAGE_SIZE,
  EXE_EPIC_L_IMAGE_SIZE,
  EXE_BUILDS,
  cpuHasAvx2,
  chooseGameExe,
  steamPath,
  parseLibraryFolders,
  findGameDirs,
  isGameDir,
  exeBuild,
  epicManifestDir,
  epicInstalls,
  gameStore,
};
