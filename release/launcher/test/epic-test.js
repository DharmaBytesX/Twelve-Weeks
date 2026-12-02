'use strict';
// node test/epic-test.js : Epic Games Store installs (lib/game/discovery.js epicInstalls / gameStore), on fake folders only.
const assert = require('assert');
const fs = require('fs'), path = require('path');
const mkTmp = require('./tmp');
const d = require('../lib/game/discovery');

const put = (dir, rel, data) => { const f = path.join(dir, rel); fs.mkdirSync(path.dirname(f), { recursive: true }); fs.writeFileSync(f, data); };
let passed = 0;
const T = (name, fn) => { try { fn(); passed++; console.log('  ok  ' + name); } catch (e) { console.log('FAIL  ' + name + '\n' + (e && e.stack || e)); process.exitCode = 1; } };

const root = mkTmp('epic-');
const man = path.join(root, 'Manifests');
const epicGame = path.join(root, 'Epic Games', 'TheLastOfUsPartIIRemastered');
put(epicGame, 'tlou-ii.exe', 'stub'); put(epicGame, '.egstore/x.manifest', 'm');
put(man, 'A1.item', JSON.stringify({ DisplayName: 'The Last of Us Part II Remastered', InstallLocation: epicGame, AppName: 'tlouii', AppVersionString: '1.6.10721', LaunchExecutable: 'tlou-ii.exe' }));
put(man, 'B2.item', JSON.stringify({ DisplayName: 'Fortnite', InstallLocation: path.join(root, 'Fortnite'), LaunchExecutable: 'FortniteGame/Binaries/Win64/FortniteLauncher.exe' }));
put(man, 'C3.item', '{ half written');
const steamGame = path.join(root, 'SteamLibrary', 'steamapps', 'common', 'The Last of Us Part II Remastered');
put(steamGame, 'tlou-ii.exe', 'stub'); put(steamGame, 'steam_api64.dll', 'x');

T('epicInstalls lists the game from the Epic manifests and skips other games and broken manifests', () => {
  const e = d.epicInstalls(man);
  assert.strictEqual(e.length, 1);
  assert.strictEqual(path.resolve(e[0].dir), path.resolve(epicGame));
  assert.strictEqual(e[0].appName, 'tlouii');
});
T('epicInstalls of a missing manifest folder is empty', () => assert.deepStrictEqual(d.epicInstalls(path.join(root, 'nope')), []));
T('gameStore: .egstore = epic, steamapps\\common = steam, a bare copy = unknown', () => {
  assert.strictEqual(d.gameStore(epicGame, man), 'epic');
  assert.strictEqual(d.gameStore(steamGame, man), 'steam');
  const bare = path.join(root, 'copy'); put(bare, 'tlou-ii.exe', 'stub');
  assert.strictEqual(d.gameStore(bare, man), 'unknown');
});
T('gameStore: an Epic install without .egstore is still epic through its manifest', () => {
  fs.rmSync(path.join(epicGame, '.egstore'), { recursive: true, force: true });
  assert.strictEqual(d.gameStore(epicGame, man), 'epic');
});
// ---- the Epic exes themselves
const inst = require('../lib/game/install');
const xp = require('../lib/game/exepatch');
const pe = (ts, size) => { const b = Buffer.alloc(4096); b.writeUInt16LE(0x5a4d, 0); b.writeUInt32LE(0x80, 0x3c); b.writeUInt32LE(0x4550, 0x80); b.writeUInt32LE(ts, 0x88); b.writeUInt32LE(size, 0x80 + 24 + 56); return b; };
T('exeBuild tells the four exes apart by timestamp and image size', () => {
  for (const x of d.EXE_BUILDS) {
    const g = mkTmp('epic-exe-');
    put(g, x.name, pe(x.ts, x.size));
    const e = d.exeBuild(g, x.name);
    assert.strictEqual(e.known, true); assert.strictEqual(e.variant, x.variant); assert.strictEqual(e.store, x.store);
  }
  assert.strictEqual(new Set(d.EXE_BUILDS.map((x) => x.ts + ':' + x.size)).size, 4);
  const g = mkTmp('epic-exe-'); put(g, 'tlou-ii.exe', pe(d.EXE_TIMESTAMP, 0x9a6b000));
  assert.strictEqual(d.exeBuild(g).known, false);
  put(g, 'tlou-ii.exe', pe(d.EXE_L_TIMESTAMP, d.EXE_EPIC_L_IMAGE_SIZE)); // the -l build under the other name
  assert.strictEqual(d.exeBuild(g).known, false);
});
T('the variant follows the file: Steam exe inside an Epic folder = the Steam pair', () => {
  const g = mkTmp('epic-swap-'); put(g, '.egstore/x', 'm'); put(g, 'tlou-ii.exe', pe(d.EXE_TIMESTAMP, d.EXE_IMAGE_SIZE));
  assert.strictEqual(d.exeBuild(g).variant, 'steam');
});
const rest = (async () => {
  const g = mkTmp('epic-ch-');
  put(g, 'tlou-ii.exe', pe(d.EXE_TIMESTAMP, d.EXE_EPIC_IMAGE_SIZE)); put(g, 'tlou-ii-l.exe', pe(d.EXE_L_TIMESTAMP, d.EXE_EPIC_L_IMAGE_SIZE));
  assert.strictEqual((await d.chooseGameExe(g, {}, { avx2: true })).variant, 'epic');
  const l = await d.chooseGameExe(g, {}, { avx2: false });
  assert.strictEqual(l.variant, 'epicl'); assert.strictEqual(l.name, 'tlou-ii-l.exe');
  passed++;
  const client = mkTmp('epic-cl-'), w = Buffer.alloc(3000, 5), e = Buffer.alloc(5000, 6), wn = Buffer.from(w), en = Buffer.from(e); wn[9] = 1; en[4000] = 2;
  put(g, 'winmm.dll', w); put(g, 't2r-ext.dll', e);
  await assert.rejects(inst.applyExeVariant({ clientDir: client, game: g, variant: 'epic' }), /Epic Games version of the game, and this mod version has no files/);
  put(client, 't2r-exe-l/winmm.dll.patch', 'x'); put(client, 't2r-exe-l/t2r-ext.dll.patch', 'x');
  assert.strictEqual(inst.clientHasVariant(client, 'epicl'), false); // the Steam -l patches are no help to Epic
  assert.strictEqual(inst.clientHasVariant(client, 'steam'), true);
  put(client, 't2r-exe-epic/winmm.dll.patch', xp.makePatch(w, wn)); put(client, 't2r-exe-epic/t2r-ext.dll.patch', xp.makePatch(e, en));
  await inst.applyExeVariant({ clientDir: client, game: g, variant: 'epic' });
  assert.ok(fs.readFileSync(path.join(g, 'winmm.dll')).equals(wn) && fs.readFileSync(path.join(g, 't2r-ext.dll')).equals(en));
  assert.strictEqual(inst.installedVariant(g), 'epic');
  passed++;
})();
rest.then(() => console.log(`epic-test: ${passed} passed`)).catch((e) => { console.error('FAIL', e); process.exit(1); });
