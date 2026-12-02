'use strict';
// node test/exel-test.js : tlou-ii-l.exe support (CPUs without AVX2): exe choice, build stamps, the T2RXP001 byte patches and the
// installed-pair marker (lib/game/discovery.js chooseGameExe / exeBuild, lib/game/exepatch.js, lib/game/install.js). Fake folders only.
const assert = require('assert');
const fs = require('fs'), path = require('path');
const mkTmp = require('./tmp');
const d = require('../lib/game/discovery');
const xp = require('../lib/game/exepatch');
const inst = require('../lib/game/install');

let passed = 0;
const tests = [];
const T = (name, fn) => tests.push([name, fn]);
const put = (dir, rel, data) => { const f = path.join(dir, rel); fs.mkdirSync(path.dirname(f), { recursive: true }); fs.writeFileSync(f, data); return f; };
// a PE header with the given stamp / SizeOfImage (enough for exeBuild)
const pe = (ts, size) => { const b = Buffer.alloc(4096); b.writeUInt16LE(0x5a4d, 0); b.writeUInt32LE(0x80, 0x3c); b.writeUInt32LE(0x4550, 0x80); b.writeUInt32LE(ts, 0x88); b.writeUInt32LE(size, 0x80 + 24 + 56); return b; };

const game = mkTmp('exel-game-');
put(game, 'tlou-ii.exe', pe(d.EXE_TIMESTAMP, d.EXE_IMAGE_SIZE));
put(game, 'tlou-ii-l.exe', pe(d.EXE_L_TIMESTAMP, d.EXE_L_IMAGE_SIZE));
const noL = mkTmp('exel-nol-');
put(noL, 'tlou-ii.exe', pe(d.EXE_TIMESTAMP, d.EXE_IMAGE_SIZE));

T('exeBuild knows both Steam exes by their own stamp, and not one for the other', () => {
  assert.strictEqual(d.exeBuild(game).known, true);
  assert.strictEqual(d.exeBuild(game, 'tlou-ii-l.exe').known, true);
  put(noL, 'swap/tlou-ii-l.exe', pe(d.EXE_TIMESTAMP, d.EXE_IMAGE_SIZE));
  assert.strictEqual(d.exeBuild(path.join(noL, 'swap'), 'tlou-ii-l.exe').known, false);
});
T('chooseGameExe: no AVX2 = tlou-ii-l.exe; AVX2 or unreadable = tlou-ii.exe; no -l exe = tlou-ii.exe with the reason', async () => {
  assert.deepStrictEqual((await d.chooseGameExe(game, {}, { avx2: false })).name, 'tlou-ii-l.exe');
  assert.strictEqual((await d.chooseGameExe(game, {}, { avx2: false })).variant, 'l');
  assert.strictEqual((await d.chooseGameExe(game, {}, { avx2: true })).name, 'tlou-ii.exe');
  assert.strictEqual((await d.chooseGameExe(game, {}, { avx2: null })).name, 'tlou-ii.exe');
  const n = await d.chooseGameExe(noL, {}, { avx2: false });
  assert.strictEqual(n.name, 'tlou-ii.exe');
  assert.ok(/not in the game folder/.test(n.why));
});
T('chooseGameExe: cfg.game_exe picks the exe whatever the CPU says', async () => {
  assert.strictEqual((await d.chooseGameExe(game, { game_exe: 'tlou-ii-l.exe' }, { avx2: true })).variant, 'l');
  assert.strictEqual((await d.chooseGameExe(game, { game_exe: 'tlou-ii.exe' }, { avx2: false })).variant, 'steam');
});
T('cpuHasAvx2 answers true / false / null and is cached', async () => {
  const a = await d.cpuHasAvx2();
  assert.ok(a === true || a === false || a === null);
  assert.strictEqual(await d.cpuHasAvx2(), a);
});

const mk = (n, seed) => { const b = Buffer.alloc(n); for (let i = 0; i < n; i++) b[i] = (i * 31 + seed) & 0xff; return b; };
T('makePatch / applyPatch: the result equals the target; twice = no-op; bytes outside the runs (server address) are kept', () => {
  const dir = mkTmp('exel-xp-');
  const a = mk(100000, 1), b = Buffer.from(a);
  for (const o of [10, 11, 12, 5000, 99990]) b[o] ^= 0x5a;
  const patch = put(dir, 'f.patch', xp.makePatch(a, b));
  assert.strictEqual(xp.parsePatch(fs.readFileSync(patch)).runs.length, 3);
  const f = put(dir, 'f.dll', a);
  assert.strictEqual(xp.applyPatch(f, patch).state, 'patched');
  assert.ok(fs.readFileSync(f).equals(b));
  assert.strictEqual(xp.applyPatch(f, patch).state, 'already');
  const c = Buffer.from(a); c[60000] = 0x77; const g = put(dir, 'g.dll', c);
  assert.strictEqual(xp.applyPatch(g, patch).state, 'patched');
  const want = Buffer.from(b); want[60000] = 0x77;
  assert.ok(fs.readFileSync(g).equals(want));
  assert.ok(!fs.existsSync(g + '.tmp'));
});
T('applyPatch on another file (other size or other bytes in a run) writes nothing', () => {
  const dir = mkTmp('exel-xp2-');
  const a = mk(5000, 3), b = Buffer.from(a); b[100] ^= 1;
  const patch = put(dir, 'f.patch', xp.makePatch(a, b));
  const small = put(dir, 's.dll', mk(4000, 3));
  assert.strictEqual(xp.applyPatch(small, patch).state, 'mismatch');
  const other = Buffer.from(a); other[100] ^= 2; const o = put(dir, 'o.dll', other);
  assert.strictEqual(xp.applyPatch(o, patch).state, 'mismatch');
  assert.ok(fs.readFileSync(o).equals(other));
  assert.throws(() => xp.makePatch(a, mk(5001, 3)), /differ in size/);
  assert.throws(() => xp.parsePatch(Buffer.from('nope')), /T2RXP001/);
});
T('applyExeVariant: -l patches winmm.dll + t2r-ext.dll and writes the marker; steam only writes the marker; no patches = clear error', async () => {
  const client = mkTmp('exel-client-'), g = mkTmp('exel-g-');
  const w = mk(3000, 5), wl = Buffer.from(w); wl[7] ^= 9;
  const e = mk(9000, 6), el = Buffer.from(e); el[8000] ^= 9;
  put(g, 'winmm.dll', w); put(g, 't2r-ext.dll', e);
  await assert.rejects(inst.applyExeVariant({ clientDir: client, game: g, variant: 'l' }), /tlou-ii-l\.exe/);
  put(client, 't2r-exe-l/winmm.dll.patch', xp.makePatch(w, wl));
  put(client, 't2r-exe-l/t2r-ext.dll.patch', xp.makePatch(e, el));
  assert.ok(inst.clientHasExeL(client));
  const lines = [];
  await inst.applyExeVariant({ clientDir: client, game: g, variant: 'l', log: (s) => lines.push(s) });
  assert.ok(fs.readFileSync(path.join(g, 'winmm.dll')).equals(wl));
  assert.ok(fs.readFileSync(path.join(g, 't2r-ext.dll')).equals(el));
  assert.strictEqual(inst.installedVariant(g), 'l');
  assert.strictEqual(lines.length, 2);
  await inst.applyExeVariant({ clientDir: client, game: g, variant: 'steam' });
  assert.strictEqual(inst.installedVariant(g), 'steam');
  fs.writeFileSync(path.join(g, 'winmm.dll'), mk(3000, 99));
  await assert.rejects(inst.applyExeVariant({ clientDir: client, game: g, variant: 'l' }), /Could not prepare winmm\.dll for tlou-ii-l\.exe/);
});
T('modCurrent: the other exe\'s pair installed = not current; no marker = the tlou-ii.exe pair (older installs)', () => {
  const client = mkTmp('exel-mc-'), g = mkTmp('exel-mcg-');
  put(client, 'winmm.dll', 'w'); put(client, 'version.txt', '9');
  put(g, 'winmm.dll', 'w'); put(g, 't2r-version.txt', '9');
  const cfg = { game_dir: g };
  inst.writeInstallStamp(client, g);   // (0.1.57: the install stamp of the copied winmm / ext)
  assert.strictEqual(inst.modCurrent(client, cfg), true);
  assert.strictEqual(inst.modCurrent(client, cfg, 'steam'), true);
  assert.strictEqual(inst.modCurrent(client, cfg, 'l'), false);
  fs.writeFileSync(path.join(g, inst.VARIANT_FILE), 'l\n');
  assert.strictEqual(inst.modCurrent(client, cfg, 'l'), true);
  assert.strictEqual(inst.modCurrent(client, cfg, 'steam'), false);
});
T('Play starts the chosen exe and hands its name to the Steam helper (source check)', () => {
  const play = fs.readFileSync(path.join(__dirname, '..', 'lib', 'game', 'play.js'), 'utf8');
  const steam = fs.readFileSync(path.join(__dirname, '..', 'lib', 'game', 'steam.js'), 'utf8');
  const procs = fs.readFileSync(path.join(__dirname, '..', 'lib', 'game', 'processes.js'), 'utf8');
  assert.ok(/function spawnGameExe\(cfg, name = \(ctx\.exe && ctx\.exe\.name\)/.test(play));
  assert.ok(/ctx\.exe = await chooseGameExe\(cfg\.game_dir, cfg, \{ plat \}\)/.test(play) && !/ctx\.exe = lx/.test(play), 'Linux picks by CPU too');
  assert.ok(/extra\.exeVariant = ctx\.exe\.variant/.test(play));
  assert.ok(/modCurrent\(clientDir, cfg, extra && extra\.exeVariant\)/.test(play));
  assert.ok(/gameExe: ctx\.exe && ctx\.exe\.name/.test(play));
  assert.ok(/deps\.gameExe \|\| 'tlou-ii\.exe'/.test(steam));
  assert.ok(/Get-Process tlou-ii, tlou-ii-l /.test(procs));
});

(async () => {
  for (const [name, fn] of tests) {
    try {
      await fn();
      passed++;
      console.log('  ok  ' + name);
    } catch (e) {
      console.log('FAIL  ' + name + '\n' + ((e && e.stack) || e));
      process.exitCode = 1;
    }
  }
  console.log(`exel-test: ${passed} of ${tests.length} passed`);
})();
