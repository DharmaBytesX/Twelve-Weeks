'use strict';
// node test/quarantine-test.js : Play moves other mods' files out of the game folder (winmm's game-data check -> every search refused).
const assert = require('assert');
const fs = require('fs'),
  path = require('path');
const mkTmp = require('./tmp');
const q = require('../lib/game/quarantine');
const { ARCHIVES } = require('../lib/game/clean-list');

let passed = 0;
const T = (name, fn) => {
  try {
    fn();
    passed++;
    console.log('  ok  ' + name);
  } catch (e) {
    console.log('FAIL  ' + name + '\n' + ((e && e.stack) || e));
    process.exitCode = 1;
  }
};
const put = (gd, rel, data = 'x') => {
  const p = path.join(gd, ...rel.split('/'));
  fs.mkdirSync(path.dirname(p), { recursive: true });
  fs.writeFileSync(p, data);
};
// a sparse file of the clean size (no real bytes written)
const putSized = (gd, rel, size) => {
  const p = path.join(gd, ...rel.split('/'));
  fs.mkdirSync(path.dirname(p), { recursive: true });
  const fd = fs.openSync(p, 'w');
  fs.ftruncateSync(fd, size);
  fs.closeSync(fd);
};
const has = (gd, rel) => fs.existsSync(path.join(gd, ...rel.split('/')));
const SHD = ARCHIVES.get(q.pathHash('shaders.psarc'));
const TTS_HR = ARCHIVES.get(q.pathHash('tts1/croatian-gameplay.psarc'));
const clean = () => {
  const gd = mkTmp('q-g-');
  put(gd, 'tlou-ii.exe');
  put(gd, 'winmm.dll');
  put(gd, 't2r-ext.dll');
  put(gd, 't2r-ext.fix2.dll');
  put(gd, 'steam_api64.dll');
  put(gd, 'sl.interposer.dll');
  put(gd, 'd3d12/D3D12Core.dll');
  put(gd, 'OptiScaler.ini');
  put(gd, 'build/pc/main/paks.txt');
  putSized(gd, 'build/pc/main/shaders.psarc', SHD);
  putSized(gd, 'build/pc/main/tts1/croatian-gameplay.psarc', TTS_HR);
  return gd;
};
const logs = [];
const log = (m) => logs.push(m);

// Epic's archive: the real file is not in the repository, so the test puts its own content's hash into the list
T('epic.psarc stays only with a client that has Epic files, and only unchanged', () => {
  const { EPIC_ARCHIVES } = require('../lib/game/clean-list');
  const key = q.pathHash('epic.psarc');
  const real = EPIC_ARCHIVES.get(key);
  assert.ok(/^[0-9a-f]{64}$/.test(real) && EPIC_ARCHIVES.size === 1);
  EPIC_ARCHIVES.set(key, require('crypto').createHash('sha256').update('epic').digest('hex'));
  try {
    const E = 'build/pc/main/epic.psarc';
    const run = (data, o, rel = E) => {
      const gd = clean();
      put(gd, rel, data);
      const r = q.quarantineForeignFiles(gd, log, o);
      return [r.moved, has(gd, rel), has(gd, 'twelve-weeks-moved/' + rel)];
    };
    assert.deepStrictEqual(run('epic', { epicClient: true }), [[], true, false]);
    assert.deepStrictEqual(run('epic', {}), [[E], false, true]); // an older client: its winmm.dll does not know the file
    assert.deepStrictEqual(run('epiC', { epicClient: true }), [[E], false, true]);
    assert.deepStrictEqual(run('epic+', { epicClient: true }), [[E], false, true]);
    assert.deepStrictEqual(run('', { epicClient: true }), [[E], false, true]);
    const X = 'build/pc/main/tts1/epic.psarc'; // the right content in another place
    assert.deepStrictEqual(run('epic', { epicClient: true }, X), [[X], false, true]);
    const M = 'build/pc/main/mod.psarc';
    assert.deepStrictEqual(run('epic', { epicClient: true }, M), [[M], false, true]);
  } finally {
    EPIC_ARCHIVES.set(key, real);
  }
});

T('hash key matches the winmm manifest (known archives found by name)', () => {
  assert.strictEqual(q.pathHash('bin.psarc'), '90ad66a5fb67b1a7');
  assert.ok(SHD > 0 && TTS_HR > 0);
  assert.strictEqual(ARCHIVES.size, 101);
});

T('clean install + Twelve Weeks files: nothing moves, no error', () => {
  const gd = clean();
  const r = q.quarantineForeignFiles(gd, log);
  assert.deepStrictEqual(r.moved, []);
  assert.deepStrictEqual(r.badSize, []);
  assert.ok(!has(gd, q.MOVED_DIR));
});

T('dropped-in archive, ASI loader and proxy DLLs move; their relative path is kept; nothing is deleted', () => {
  const gd = clean();
  put(gd, 'build/pc/main/mymod.psarc', 'mod');
  put(gd, 'build/pc/main/sub/other.PSARC', 'mod2');
  put(gd, 'build/pc/main/notes.txt', 'n'); // not an archive: winmm never checks it, stays
  put(gd, 'modloader.asi', 'asi');
  put(gd, 'dxgi.dll', 'reshade');
  put(gd, 'dinput8.dll', 'loader');
  put(gd, 'LmxxfNrRuntime.dll', 'helper'); // not a proxy name: inert without its loader, stays
  const r = q.quarantineForeignFiles(gd, log);
  assert.deepStrictEqual(r.moved.sort(), ['build/pc/main/mymod.psarc', 'build/pc/main/sub/other.PSARC', 'dinput8.dll', 'dxgi.dll', 'modloader.asi'].sort());
  for (const m of r.moved) {
    assert.ok(!has(gd, m), m + ' still in place');
    assert.ok(has(gd, q.MOVED_DIR + '/' + m), m + ' not in the moved folder');
  }
  assert.strictEqual(fs.readFileSync(path.join(gd, q.MOVED_DIR, 'dxgi.dll'), 'utf8'), 'reshade');
  for (const k of ['build/pc/main/notes.txt', 'LmxxfNrRuntime.dll', 'winmm.dll', 't2r-ext.dll', 't2r-ext.fix2.dll', 'steam_api64.dll', 'sl.interposer.dll', 'd3d12/D3D12Core.dll', 'build/pc/main/shaders.psarc', 'build/pc/main/tts1/croatian-gameplay.psarc'])
    assert.ok(has(gd, k), k + ' must stay');
  assert.ok(logs.some((l) => /moved to .*twelve-weeks-moved/.test(l)));
});

T('a second move of the same name keeps the older moved copy', () => {
  const gd = clean();
  put(gd, 'dxgi.dll', 'one');
  q.quarantineForeignFiles(gd, log);
  put(gd, 'dxgi.dll', 'two');
  q.quarantineForeignFiles(gd, log);
  assert.strictEqual(fs.readFileSync(path.join(gd, q.MOVED_DIR, 'dxgi.dll'), 'utf8'), 'one');
  assert.strictEqual(fs.readFileSync(path.join(gd, q.MOVED_DIR, 'dxgi.dll.1'), 'utf8'), 'two');
});

T('the SP sandbox version.dll stays; a foreign version.dll moves', () => {
  const gd = clean();
  put(gd, 'version.dll', 'xx t2r-sp.txt yy t2r-sp.prev.log');
  assert.deepStrictEqual(q.quarantineForeignFiles(gd, log).moved, []);
  put(gd, 'version.dll', 'asi loader');
  assert.deepStrictEqual(q.quarantineForeignFiles(gd, log).moved, ['version.dll']);
});

T('a game archive of another size stops Play with the Steam file check; skipCheck only logs it', () => {
  const gd = clean();
  putSized(gd, 'build/pc/main/shaders.psarc', SHD + 16);
  assert.throws(() => q.quarantineForeignFiles(gd, log), /build\/pc\/main\/shaders\.psarc.*Verify integrity of game files/s);
  const r = q.quarantineForeignFiles(gd, log, { skipCheck: true });
  assert.strictEqual(r.badSize.length, 1);
  assert.ok(has(gd, 'build/pc/main/shaders.psarc'), 'a game archive is never moved');
});

T('OptiScaler stays under its proxy names; other loaders next to it still move', () => {
  const gd = clean();
  put(gd, 'dxgi.dll', 'xx OptiScaler working as dxgi.dll yy');
  put(gd, 'winhttp.dll', 'zz OptiScaler zz');
  put(gd, 'OptiScaler.asi', 'OptiScaler');
  put(gd, 'modloader.asi', 'asi');
  put(gd, 'dinput8.dll', 'loader');
  assert.deepStrictEqual(q.quarantineForeignFiles(gd, log).moved.sort(), ['dinput8.dll', 'modloader.asi']);
  for (const k of ['dxgi.dll', 'winhttp.dll', 'OptiScaler.asi', 'OptiScaler.ini']) assert.ok(has(gd, k), k + ' must stay');
});

T('a game folder without build/pc/main does not fail', () => {
  const gd = mkTmp('q-e-');
  put(gd, 'tlou-ii.exe');
  assert.deepStrictEqual(q.quarantineForeignFiles(gd, log).moved, []);
});

T('changed-file list: up to 3 names, more grouped by folder', () => {
  assert.strictEqual(q.shortList(['a/x.psarc', 'b/y.psarc']), 'a/x.psarc, b/y.psarc');
  const many = [];
  for (let i = 0; i < 36; i++) many.push(`build/pc/main/tts1/l${i}-menu.psarc`);
  for (let i = 0; i < 4; i++) many.push(`build/pc/main/speech1/s${i}.psarc`);
  assert.strictEqual(q.shortList(many), 'build/pc/main/tts1/ (36), build/pc/main/speech1/ (4)');
});

// ReShade is not allowed. Its DLL (version text "ReShade" + "crosire", UTF-16) moves under ANY name, also next to OptiScaler.
const reshadeBin = () => Buffer.concat([Buffer.from('MZ junk '), Buffer.from('ReShade', 'utf16le'), Buffer.from(' .. '), Buffer.from('crosire', 'utf16le')]);
T('ReShade moves under a proxy name and under any other name; OptiScaler stays', () => {
  const gd = clean();
  fs.writeFileSync(path.join(gd, 'dxgi.dll'), reshadeBin());
  fs.writeFileSync(path.join(gd, 'ReShade64.dll'), reshadeBin());
  put(gd, 'nvngx.dll', 'xx OptiScaler working as nvngx.dll, LoadReShade=false yy');
  const r = q.quarantineForeignFiles(gd, log);
  assert.deepStrictEqual(r.reshade.sort(), ['ReShade64.dll', 'dxgi.dll']);
  assert.ok(!has(gd, 'dxgi.dll') && !has(gd, 'ReShade64.dll'));
  assert.ok(has(gd, q.MOVED_DIR + '/ReShade64.dll') && has(gd, q.MOVED_DIR + '/dxgi.dll'));
  assert.ok(has(gd, 'nvngx.dll'), 'OptiScaler (mentions ReShade, not crosire) stays');
  assert.ok(logs.some((m) => m.includes('ReShade is not allowed')));
});
T('isReShade: the product name alone (OptiScaler text) is not ReShade; winmm / t2r files are never read as ReShade', () => {
  const gd = clean();
  put(gd, 'other.dll', Buffer.from('ReShade', 'utf16le'));
  assert.strictEqual(q.isReShade(path.join(gd, 'other.dll')), false);
  fs.writeFileSync(path.join(gd, 'winmm.dll'), reshadeBin());
  const r = q.scan(gd);
  assert.ok(!r.move.includes('winmm.dll') && !r.reshade.includes('winmm.dll'));
});

//  : single player gets back what Play moved out (other mods' loaders), without overwriting anything
T('restoreMoved: files go back to their own paths for single player; an existing name and numbered older copies stay; empty folders go', () => {
  const gd = clean();
  put(gd, 'dinput8.dll', 'loader');
  put(gd, 'modloader.asi', 'asi');
  put(gd, 'build/pc/main/skin.psarc', 'psarc');
  q.quarantineForeignFiles(gd, log, { skipCheck: true });
  assert.ok(!has(gd, 'dinput8.dll') && !has(gd, 'modloader.asi'));
  put(gd, 'modloader.asi', 'a newer one');   // a file of the same name came back by hand: never overwritten
  const back = q.restoreMoved(gd, log);
  assert.ok(back.includes('dinput8.dll') && back.includes('build/pc/main/skin.psarc'));
  assert.ok(!back.includes('modloader.asi'));
  assert.strictEqual(fs.readFileSync(path.join(gd, 'dinput8.dll'), 'utf8'), 'loader');
  assert.strictEqual(fs.readFileSync(path.join(gd, 'modloader.asi'), 'utf8'), 'a newer one');
  assert.ok(has(gd, 'build/pc/main/skin.psarc'));
  assert.ok(has(gd, q.MOVED_DIR + '/modloader.asi'), 'the one that could not go back stays in the moved folder');
  assert.ok(!has(gd, q.MOVED_DIR + '/build'), 'emptied folders are removed');
  // nothing moved at all: a no-op
  assert.deepStrictEqual(q.restoreMoved(clean(), log), []);
  // Play moves them out again
  q.quarantineForeignFiles(gd, log, { skipCheck: true });
  assert.ok(!has(gd, 'dinput8.dll'));
});

console.log(`quarantine-test: ${passed} passed`);
