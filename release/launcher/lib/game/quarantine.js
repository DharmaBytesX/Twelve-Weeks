/**
 * @file Play-time check of the game folder: moves files that are not part of a clean install + Twelve Weeks out of the way.
 *
 * Why : the mod's winmm.dll checks every archive the game mounts from build/pc/main. An archive it does not
 * know, or a known one of another size, marks the install as modified; winmm then logs in with a substitute token and the
 * server refuses every search ("never finds a match"). Other mods' loaders (dxgi.dll, dinput8.dll, *.asi ...) also load
 * into the game next to the mod.
 *
 * On every Play (game closed):
 * - build/pc/main: every .psarc that is not a known game archive moves to <game>/twelve-weeks-moved/build/pc/main/...
 * - game folder: every *.asi, and every .dll with a DLL-proxy name (the names other loaders use), moves to
 *   <game>/twelve-weeks-moved/... (never winmm.dll, t2r-*.dll, a .dll of the clean install, or OptiScaler: 
 *   the upscaler stays under any of its proxy names).
 * - A known archive of another size cannot be fixed by moving: Play stops and asks for a Steam file check.
 * - ReShade: a .dll right in the game folder whose version text names
 *   ReShade and its author (crosire) moves too, under ANY name (also next to OptiScaler, which can load ReShade64.dll).
 *   The ext's scan (private) and the server refuse a ReShade that is injected from elsewhere.
 * The files go back by themselves when the launcher closes (main/ownmods.js) or with SWITCH TO SP, so single player keeps its mods.
 * The files go back by themselves when the launcher closes (main/ownmods.js) or with SWITCH TO SP, so single player keeps its mods.
 * Nothing is deleted. Files keep their relative path below the moved folder, so the player can put them back.
 */
'use strict';

const fs = require('fs');
const path = require('path');
const crypto = require('crypto');
const { ARCHIVES, EPIC_ARCHIVES, ROOT_DLLS } = require('./clean-list');
const { loaderOwner } = require('../spmode');

const MOVED_DIR = 'twelve-weeks-moved';
const DATA_DIR = path.join('build', 'pc', 'main');
// Names Windows loads from the program folder before System32: what ASI loaders, ReShade, OptiScaler, DXVK and similar use.
// winmm.dll is ours (handled by the install); version.dll can be the SP sandbox's own DLL (checked below).
const PROXY_DLLS = new Set([
  'd3d9.dll',
  'd3d10.dll',
  'd3d11.dll',
  'd3d12.dll',
  'dxgi.dll',
  'ddraw.dll',
  'dinput.dll',
  'dinput8.dll',
  'dsound.dll',
  'version.dll',
  'winhttp.dll',
  'wininet.dll',
  'xinput1_3.dll',
  'xinput1_4.dll',
  'xinput9_1_0.dll',
  'xinput1_2.dll',
  'xinput1_1.dll',
  'opengl32.dll',
  'dbghelp.dll',
  'msimg32.dll',
  'iphlpapi.dll',
  'hid.dll',
  'bcrypt.dll',
  'nvngx.dll',
  'vulkan-1.dll',
  'msacm32.dll',
  'avrt.dll',
  'uxtheme.dll',
  'userenv.dll',
  'wtsapi32.dll',
  'setupapi.dll',
  'mswsock.dll',
  'dwmapi.dll',
  'powrprof.dll',
]);

const MASK = (1n << 64n) - 1n;

/**
 * FNV-1a 64 of a path, as the mod's winmm keys its archive list.
 * @param {string} rel lowercase, forward slashes, relative to build/pc/main
 * @returns {string} 16 hex digits
 */
function pathHash(rel) {
  let h = 0xcbf29ce484222325n;
  for (const b of Buffer.from(rel, 'utf8')) h = ((h ^ BigInt(b)) * 0x100000001b3n) & MASK;
  return h.toString(16).padStart(16, '0');
}

/**
 * SHA-256 of a small file ('' = unreadable or over 1 MB).
 * @param {string} file
 * @returns {string}
 */
function sha256(file) {
  try {
    if (fs.statSync(file).size > 1 << 20) return '';
    return crypto.createHash('sha256').update(fs.readFileSync(file)).digest('hex');
  } catch {
    return '';
  }
}

/**
 * List the files below a folder (relative paths with forward slashes). Unreadable folders are skipped.
 * @param {string} dir
 * @param {string} [rel]
 * @param {string[]} [out]
 * @returns {string[]}
 */
function walk(dir, rel = '', out = []) {
  let ents;
  try {
    ents = fs.readdirSync(path.join(dir, rel), { withFileTypes: true });
  } catch {
    return out;
  }
  for (const e of ents) {
    const r = rel ? `${rel}/${e.name}` : e.name;
    if (e.isDirectory()) walk(dir, r, out);
    else if (e.isFile()) out.push(r);
  }
  return out;
}

/**
 * True when a version.dll is the SP sandbox's own DLL (spmode parks it; it is ours).
 * @param {string} file
 * @returns {boolean}
 */
function isSandboxDll(file) {
  try {
    const b = fs.readFileSync(file);
    return b.includes('t2r-sp.txt') && b.includes('t2r-sp.prev.log');
  } catch {
    return false;
  }
}

/**
 * True when a DLL / ASI is OptiScaler (kept: graphics only). Its binary names itself ("OptiScaler working as dxgi.dll").
 * @param {string} file
 * @returns {boolean}
 */
function isOptiScaler(file) {
  try {
    return fs.readFileSync(file).includes('OptiScaler');
  } catch {
    return false;
  }
}

const U16 = (t) => Buffer.from(t, 'utf16le');
const RESHADE_U16 = U16('ReShade');
const CROSIRE_U16 = U16('crosire');
/**
 * True when a DLL is ReShade: its version resource (UTF-16) names the product and the author. OptiScaler mentions ReShade in its
 * own text but never as crosire's product, so it is not caught by this.
 * @param {string} file
 * @returns {boolean}
 */
function isReShade(file) {
  try {
    const st = fs.statSync(file);
    if (st.size > 64 << 20) return false;
    const b = fs.readFileSync(file);
    return b.includes(RESHADE_U16) && b.includes(CROSIRE_U16);
  } catch {
    return false;
  }
}

/**
 * Find what does not belong in the game folder.
 * @param {string} gameDir
 * @param {{epicClient?: boolean}} [o] epicClient: the client has files for the Epic exes, so its winmm.dll knows Epic's own archive
 * @returns {{move: string[], badSize: {rel: string, size: number, want: number}[], reshade: string[]}} paths relative to gameDir, forward slashes
 */
function scan(gameDir, o = {}) {
  const move = [];
  const reshade = [];
  const badSize = [];
  const data = path.join(gameDir, DATA_DIR);
  for (const rel of walk(data)) {
    if (!/\.psarc$/i.test(rel)) continue;
    const want = ARCHIVES.get(pathHash(rel.toLowerCase()));
    const full = `build/pc/main/${rel}`;
    if (want === undefined) {
      const sha = o.epicClient && EPIC_ARCHIVES.get(pathHash(rel.toLowerCase()));
      if (!sha || sha256(path.join(data, rel)) !== sha) move.push(full);
      continue;
    }
    let size = -1;
    try {
      size = fs.statSync(path.join(data, rel)).size;
    } catch {}
    if (size !== want) badSize.push({ rel: full, size, want });
  }
  let names = [];
  try {
    names = fs.readdirSync(gameDir, { withFileTypes: true });
  } catch {}
  for (const e of names) {
    if (!e.isFile()) continue;
    const n = e.name.toLowerCase();
    const full = path.join(gameDir, e.name);
    if (n.endsWith('.dll') && !ROOT_DLLS.includes(n) && n !== 'winmm.dll' && !n.startsWith('t2r-') && isReShade(full)) {
      move.push(e.name);
      reshade.push(e.name);
      continue;
    }
    const loader = n.endsWith('.asi') || (n.endsWith('.dll') && PROXY_DLLS.has(n) && !ROOT_DLLS.includes(n));
    if (!loader) continue;
    if (n === 'version.dll' && isSandboxDll(full)) continue;
    if (isOptiScaler(full)) continue;
    move.push(e.name);
  }
  return { move, badSize, reshade };
}

/**
 * A free destination below the moved folder (an older moved copy of the same name is kept: name.1, name.2 ...).
 * @param {string} gameDir
 * @param {string} rel
 * @returns {string}
 */
function destFor(gameDir, rel) {
  const base = path.join(gameDir, MOVED_DIR, ...rel.split('/'));
  if (!fs.existsSync(base)) return base;
  for (let i = 1; ; i++) if (!fs.existsSync(`${base}.${i}`)) return `${base}.${i}`;
}

/**
 * Move the foreign files out of the game folder. Throws when Play cannot work (a file could not be moved, or a game
 * archive has another size), unless opts.skipCheck.
 * @param {string} gameDir
 * @param {Function} log
 * @param {object} [opts] { skipCheck, epicClient }
 * @returns {{moved: string[], badSize: object[]}}
 */
function quarantineForeignFiles(gameDir, log, opts = {}) {
  const { move, badSize, reshade } = scan(gameDir, opts);
  const moved = [];
  const failed = [];
  for (const rel of move) {
    const from = path.join(gameDir, ...rel.split('/'));
    const to = destFor(gameDir, rel);
    try {
      fs.mkdirSync(path.dirname(to), { recursive: true });
      fs.renameSync(from, to); // same folder tree = same drive: a rename, never a copy; never deletes
      moved.push(rel);
      log(`Moved ${rel} to ${path.relative(gameDir, to)} (not part of the game or Twelve Weeks).`);
    } catch (e) {
      failed.push(rel);
      log(`Could not move ${rel} (${e.code || e.message}).`);
    }
  }
  const reshadeMoved = reshade.filter((r) => moved.includes(r));
  if (reshadeMoved.length)
    log(`ReShade (${reshadeMoved.join(', ')}) moved to ${MOVED_DIR}: ReShade is not allowed in Twelve Weeks. For single player you can put it back by hand.`);
  if (moved.length)
    log(
      `${moved.length} file(s) from other mods moved to ${path.join(gameDir, MOVED_DIR)} for multiplayer. They go back when the launcher closes (or with SWITCH TO SP).`,
    );
  for (const b of badSize)
    log(
      `Game file ${b.rel} differs from a clean install (${b.size < 0 ? 'unreadable' : b.size + ' B'}, clean ${b.want} B).`,
    );
  if (opts.skipCheck) return { moved, badSize, reshade: reshadeMoved };
  if (failed.length)
    throw new Error(
      `Could not move ${failed.join(', ')} out of the game folder (in use or no permission). Close other programs that use the game folder, then press Play again. Twelve Weeks cannot find matches while files from other mods are in the game folder.`,
    );
  if (badSize.length)
    throw new Error(
      `These game files differ from a clean install: ${shortList(badSize.map((b) => b.rel))}. With changed game files the server refuses every match search. In Steam: right-click The Last of Us Part II > Properties > Installed Files > Verify integrity of game files, then press Play again.`,
    );
  return { moved, badSize, reshade: reshadeMoved };
}

/**
 * Single player: put back what Play moved to twelve-weeks-moved (other mods' loaders, *.asi, psarc files, ReShade), each file to the
 * path it came from. Never overwrites: a name that exists again stays where it is, and the numbered copies (name.1, name.2) stay in
 * the moved folder. Empty folders under it are removed. Play moves them out again on its next run, so MP is unaffected.
 *  : "Twelve Weeks permanently disables any winmm loader file ... forcing a reinstall/reinsert".
 * @param {string} gameDir
 * @param {Function} [log]
 * @returns {string[]} the relative paths put back
 */
function restoreMoved(gameDir, log = () => {}) {
  const root = path.join(gameDir, MOVED_DIR);
  const back = [];
  const walk = (dir, rel) => {
    let names = [];
    try {
      names = fs.readdirSync(dir, { withFileTypes: true });
    } catch {
      return;
    }
    for (const e of names) {
      const r = rel ? rel + '/' + e.name : e.name;
      const from = path.join(dir, e.name);
      if (e.isDirectory()) {
        walk(from, r);
        try {
          fs.rmdirSync(from); // only when empty
        } catch {}
        continue;
      }
      if (/\.\d+$/.test(e.name)) continue; // an older copy of the same name
      const to = path.join(gameDir, ...r.split('/'));
      if (fs.existsSync(to)) continue;
      try {
        fs.mkdirSync(path.dirname(to), { recursive: true });
        fs.renameSync(from, to);
        back.push(r);
      } catch (err) {
        log(`Could not put ${r} back (${err.code || err.message}).`);
      }
    }
  };
  if (!fs.existsSync(root)) return back;
  walk(root, '');
  try {
    fs.rmdirSync(root);
  } catch {}
  if (back.length)
    log(`${back.length} file(s) of other mods put back from ${MOVED_DIR} for single player (${shortList(back)}).`);
  return back;
}

/**
 * True when the player has mods of their own that Twelve Weeks set aside: files in twelve-weeks-moved, or another mod loader's winmm.dll
 * (winmm.dll.t2r-original; not when it is the base MP mod's own loader).
 * @param {string} gameDir
 * @returns {boolean}
 */
function hasOwnMods(gameDir) {
  if (walk(path.join(gameDir, MOVED_DIR)).some((f) => !/\.\d+$/.test(f))) return true;
  let names = [];
  try {
    names = fs.readdirSync(gameDir);
  } catch {}
  return names.includes('winmm.dll.t2r-original') && !loaderOwner(gameDir, names).loader;
}

/**
 * File list for the error text: up to 3 names as they are, more = one entry per folder with its count ("build/pc/main/tts1/ (36)").
 * A player who emptied the language files got all 40 names in one message; the full list stays in the log.
 * @param {string[]} rels
 * @returns {string}
 */
function shortList(rels) {
  if (rels.length <= 3) return rels.join(', ');
  const dirs = new Map();
  for (const r of rels) {
    const d = r.includes('/') ? r.slice(0, r.lastIndexOf('/') + 1) : './';
    dirs.set(d, (dirs.get(d) || 0) + 1);
  }
  return [...dirs].map(([d, n]) => `${d} (${n})`).join(', ');
}

module.exports = { quarantineForeignFiles, restoreMoved, hasOwnMods, scan, pathHash, shortList, isReShade, MOVED_DIR, PROXY_DLLS };
