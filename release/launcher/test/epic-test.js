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
console.log(`epic-test: ${passed} passed`);
