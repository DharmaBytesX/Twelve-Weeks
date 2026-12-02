'use strict';
// node test/steam-helper-test.js : the Steam helper start retries while Steam is up but not ready (Steam started after the launcher); a failure is never remembered.
const fs = require('fs'),
  os = require('os'),
  path = require('path'),
  assert = require('assert'),
  { EventEmitter } = require('events');
const { startSteamHelper } = require('../lib/game/steam');

(async () => {
  const dir = fs.mkdtempSync(path.join(os.tmpdir(), 'f2-helper-'));
  fs.mkdirSync(path.join(dir, 'steam'));
  fs.writeFileSync(path.join(dir, 'steam', 't2r-steam.exe'), 'x');
  const out = path.join(os.tmpdir(), 't2r-steam-name.txt');
  const mk = (failures, steamUp = true) => {
    let n = 0,
      kills = 0;
    const deps = {
      sleep: () => new Promise((r) => setImmediate(r)),
      steamRunning: async () => steamUp,
      kill: async () => kills++,
      spawn: () => {
        const c = new EventEmitter();
        c.unref = () => {};
        n++;
        if (n <= failures) setImmediate(() => c.emit('exit', 1)); // Steam not ready: the helper dies at once
        else fs.writeFileSync(out, 'Kellie\n');
        return c;
      },
    };
    return { deps, count: () => [n, kills] };
  };
  const cfg = { game_dir: dir };
  const log = () => {};
  // ready at once
  let t = mk(0);
  assert.strictEqual(await startSteamHelper(dir, cfg, 's:1', log, t.deps), 'Kellie');
  assert.deepStrictEqual(t.count(), [1, 1]);
  // Steam only comes up during the 3rd start: still works without a restart of anything
  t = mk(2);
  assert.strictEqual(await startSteamHelper(dir, cfg, 's:1', log, t.deps), 'Kellie');
  assert.deepStrictEqual(t.count(), [3, 3]);
  // Steam gone: no retry loop
  t = mk(9, false);
  assert.strictEqual(await startSteamHelper(dir, cfg, 's:1', log, t.deps), null);
  assert.strictEqual(t.count()[0], 1);
  // never ready: gives up after 4 starts
  t = mk(9);
  assert.strictEqual(await startSteamHelper(dir, cfg, 's:1', log, t.deps), null);
  assert.strictEqual(t.count()[0], 4);
  // Windows refuses the start (antivirus): three tries, then Play stops with a message that names the folder
  const refuse = (times, how) => {
    let n = 0;
    const lines = [];
    const deps = {
      sleep: () => new Promise((r) => setImmediate(r)),
      steamRunning: async () => true,
      kill: async () => {},
      blockReason: async () => 'Windows error 225',
      spawn: () => {
        n++;
        const c = new EventEmitter();
        c.unref = () => {};
        if (n > times) fs.writeFileSync(out, 'Kellie\n');
        else if (how === 'throw') throw Object.assign(new Error('spawn UNKNOWN'), { code: 'UNKNOWN' });
        else setImmediate(() => c.emit('error', Object.assign(new Error('spawn EACCES'), { code: 'EACCES' })));
        return c;
      },
    };
    return { deps, lines, log: (l) => lines.push(l), count: () => n };
  };
  for (const how of ['throw', 'event']) {
    let r = refuse(9, how);
    await assert.rejects(
      startSteamHelper(dir, cfg, 's:1', r.log, r.deps),
      (e) => e.helperBlocked === true && e.message.startsWith('Windows refused to start the Steam helper') && e.message.includes(dir),
    );
    assert.strictEqual(r.count(), 3);
    assert.ok(r.lines.some((l) => l.includes('Windows error 225')));
    // the block clears on the third try: Play goes on
    r = refuse(2, how);
    assert.strictEqual(await startSteamHelper(dir, cfg, 's:1', r.log, r.deps), 'Kellie');
    assert.strictEqual(r.count(), 3);
  }
  // the exe was removed: say so; a client with no steam folder at all (dev) still plays
  const gone = fs.mkdtempSync(path.join(os.tmpdir(), 'f2-helper-'));
  assert.strictEqual(await startSteamHelper(gone, cfg, 's:1', log, {}), null);
  fs.mkdirSync(path.join(gone, 'steam'));
  await assert.rejects(startSteamHelper(gone, cfg, 's:1', log, {}), (e) => e.helperBlocked === true && /is missing/.test(e.message));
  // both messages are translated
  for (const l of ['en', 'es', 'pl']) {
    const t = JSON.parse(fs.readFileSync(path.join(__dirname, '..', 'src', 'i18n', l + '.json'), 'utf8'));
    for (const start of ['Windows refused to start the Steam helper', 'The Steam helper (t2r-steam.exe) is missing'])
      assert.ok(Object.keys(t).some((k) => k.startsWith(start) && k.includes('{dir}') && t[k].includes('{dir}')), l + ': ' + start);
  }
  try {
    fs.unlinkSync(out);
  } catch {}
  console.log('steam-helper-test OK');
})().catch((e) => {
  console.error(e);
  process.exit(1);
});
