'use strict';
// node test/uninstall-test.js : UNINSTALL (lib/uninstall.js) on fake game / client / launcher folders only.
const assert = require('assert');
const fs = require('fs'), path = require('path'), crypto = require('crypto');
const mkTmp = require('./tmp');
const game = require('../lib/game');
const spmode = require('../lib/spmode');
const un = require('../lib/uninstall');

let passed = 0;
const T = async (name, fn) => { try { await fn(); passed++; console.log('  ok  ' + name); } catch (e) { console.log('FAIL  ' + name + '\n' + (e && e.stack || e)); process.exitCode = 1; } };

const winmm = (extra = 0) => { const b = Buffer.alloc(0x60000 + extra); for (const o of [0x56402, 0x58725]) b.writeUInt32LE((Buffer.from([127, 0, 0, 1]).readUInt32LE(0) ^ 0x5A3C9E17) >>> 0, o); for (const o of [0x563F1, 0x58742]) b.writeUInt16LE(7001, o); return b; };
const put = (d, rel, data) => { const f = path.join(d, rel); fs.mkdirSync(path.dirname(f), { recursive: true }); fs.writeFileSync(f, data); };
function snap(dir, base = dir, out = {}) {
  for (const e of fs.readdirSync(dir, { withFileTypes: true })) {
    const p = path.join(dir, e.name);
    if (e.isDirectory()) snap(p, base, out); else out[path.relative(base, p).replace(/\\/g, '/')] = crypto.createHash('sha1').update(fs.readFileSync(p)).digest('hex');
  }
  return out;
}
function mkGame({ foreign = null, base = false } = {}) {
  const gd = mkTmp('un-g-');
  put(gd, 'tlou-ii.exe', 'stub'); put(gd, 'steam_appid.txt', '2531310'); put(gd, 'build/pc/main/core.psarc', 'psarc'); put(gd, 'savedata/slot1.sav', 'SAVE'); put(gd, 'readme.txt', 'stock');
  const stock = snap(gd);
  if (foreign) put(gd, 'winmm.dll', foreign);
  const clean = snap(gd); // the folder before the mod was installed
  if (foreign) { fs.renameSync(path.join(gd, 'winmm.dll'), path.join(gd, 'winmm.dll.t2r-original')); }
  put(gd, 'winmm.dll', winmm(7)); put(gd, 't2r-ext.dll', 'ext'); put(gd, 'tlou-ii-mp.json', '{"token":"x"}'); put(gd, 't2r-version.txt', 'v1\n');
  put(gd, 'tlou-ii-mp/sidbase.bin', crypto.randomBytes(300)); put(gd, 't2r-name.txt', 'Ellie\r\n'); put(gd, 't2r-steam/t2r-steam.exe', 'helper'); put(gd, 't2r-ext.log', 'log');
  if (base) { put(gd, 'modloader.asi', 'asi'); put(gd, 'mods/tlou-ii-mp.psarc.ini', 'ini'); put(gd, 'tlou-ii-mp.psarc', 'psarc'); }
  return { gd, stock, clean };
}
game.testHooks.procs = async () => []; game.testHooks.helper = async () => false;
spmode.hooks.sleep = () => {};

(async () => {
  await T('removeMod leaves exactly the stock game folder (saves, build\\, exe untouched) and deletes Factions2-disabled', async () => {
    const { gd, clean } = mkGame({ base: true });
    const r = await un.removeMod(gd, { disable: game.spDisable });
    assert.ok(r.moved > 0 && r.deleted, JSON.stringify(r));
    assert.deepStrictEqual(snap(gd), clean);
    assert.ok(!fs.existsSync(spmode.disabledDir(gd)));
  });
  await T('removeMod puts a foreign winmm.dll (set aside at install) back as winmm.dll', async () => {
    const foreign = crypto.randomBytes(700);
    const { gd, clean } = mkGame({ foreign });
    await un.removeMod(gd, { disable: game.spDisable });
    assert.deepStrictEqual(snap(gd), clean);
  });
  await T('removeMod from SP mode (mod already parked) deletes the parked files', async () => {
    const { gd, clean } = mkGame({ base: true });
    await game.spDisable(gd);
    assert.ok(fs.existsSync(spmode.disabledDir(gd)));
    const r = await un.removeMod(gd, { disable: game.spDisable });
    assert.ok(r.deleted);
    assert.deepStrictEqual(snap(gd), clean);
  });
  await T('removeMod refuses while the game runs and changes nothing', async () => {
    const { gd } = mkGame();
    const before = snap(gd);
    game.testHooks.procs = async () => [{ id: 1, window: true }];
    try {
      await assert.rejects(un.removeMod(gd, { disable: game.spDisable }), /running/);
    } finally { game.testHooks.procs = async () => []; }
    assert.deepStrictEqual(snap(gd), before);
  });
  await T('removeClient deletes the default client folder whole', async () => {
    const d = path.join(mkTmp('un-c-'), 'client');
    put(d, 'winmm.dll', 'x'); put(d, 'slim/a.bin', 'x'); put(d, 'anything.else', 'x');
    const r = un.removeClient(d, { ours: true });
    assert.ok(r.deletedDir && !fs.existsSync(d));
  });
  await T('removeClient in a folder the player picked deletes only client entries and keeps the folder when other files are there', async () => {
    const d = mkTmp('un-c2-');
    put(d, 'winmm.dll', 'x'); put(d, 't2r-ext.dll', 'x'); put(d, 'tlou-ii-mp/x.bin', 'x'); put(d, 'slim/a', 'x'); put(d, 'steam/t2r-steam.exe', 'x'); put(d, 'version.txt', '1'); put(d, 'Play.bat', 'x'); put(d, '.t2r-update/p', 'x');
    put(d, 'my-notes.txt', 'keep'); put(d, 'Photos/a.jpg', 'keep');
    const r = un.removeClient(d, { ours: false });
    assert.deepStrictEqual(fs.readdirSync(d).sort(), ['Photos', 'my-notes.txt']);
    assert.deepStrictEqual(r.kept.sort(), ['Photos', 'my-notes.txt']);
    assert.ok(!r.deletedDir);
  });
  await T('removeClient in a picked folder with only client entries removes the folder too', async () => {
    const d = mkTmp('un-c3-');
    put(d, 'winmm.dll', 'x'); put(d, 't2r-maps/a', 'x');
    const r = un.removeClient(d, { ours: false });
    assert.ok(r.deletedDir && !fs.existsSync(d));
  });
  await T('launcherTargets keeps only launcher-named folders, the exe and our shortcuts', async () => {
    const root = mkTmp('un-l-');
    const inst = path.join(root, 'Factions II Launcher'), ud = path.join(root, 'roam', 'Factions II Launcher'), other = path.join(root, 'Games');
    const sc = path.join(root, 'Desktop'), exe = path.join(root, 'dl', 'Twelve Weeks Launcher 0.1.54.exe');
    for (const d of [inst, ud, other, sc]) fs.mkdirSync(d, { recursive: true });
    put(root, 'dl/Twelve Weeks Launcher 0.1.54.exe', 'x'); put(sc, 'Twelve Weeks Launcher.lnk', 'x'); put(sc, 'Factions II Launcher.lnk', 'x'); put(sc, 'Steam.lnk', 'x');
    const t = un.launcherTargets({ installRoot: inst, userData: ud, portableExe: exe, shortcutDirs: [sc], rootName: 'Factions II Launcher', display: 'Twelve Weeks Launcher' });
    assert.deepStrictEqual(t.dirs, [inst, ud]);
    assert.deepStrictEqual(t.files.map((f) => path.basename(f)).sort(), ['Factions II Launcher.lnk', 'Twelve Weeks Launcher 0.1.54.exe', 'Twelve Weeks Launcher.lnk']);
    // a settings folder with another name (F2_USERDATA, a test profile) or a non-exe "portable file" is never listed
    const t2 = un.launcherTargets({ installRoot: other, userData: other, portableExe: path.join(other, 'x.txt'), rootName: 'Factions II Launcher', display: 'Twelve Weeks Launcher' });
    assert.deepStrictEqual(t2, { dirs: [], files: [] });
    // an exe inside the install folder goes with the folder
    put(inst, 'Factions II Launcher.exe', 'x');
    const t3 = un.launcherTargets({ installRoot: inst, portableExe: path.join(inst, 'Factions II Launcher.exe'), rootName: 'Factions II Launcher', display: 'Twelve Weeks Launcher' });
    assert.deepStrictEqual(t3.files, []);
  });
  await T('cleanupCommand quotes every path (a quote in a name cannot break out) and waits for the launcher pid', async () => {
    const w = un.cleanupCommand({ pid: 4242, dirs: ["C:\\Users\\O'Brien\\AppData\\Local\\Factions II Launcher"], files: [], platform: 'win32' });
    assert.strictEqual(w.cmd, 'powershell.exe');
    const ps = w.args[w.args.length - 1];
    assert.ok(ps.includes('Wait-Process -Id 4242'));
    assert.ok(ps.includes("'C:\\Users\\O''Brien\\AppData\\Local\\Factions II Launcher'"));
    const l = un.cleanupCommand({ pid: 7, dirs: ["/home/a'b/.config/Factions II Launcher"], files: ['/home/x/T.AppImage'], platform: 'linux' });
    assert.ok(l.args[1].includes("kill -0 7"));
    assert.ok(l.args[1].includes("'/home/a'\\''b/.config/Factions II Launcher'"));
  });
  console.log(`uninstall-test: ${passed} passed`);
})();
