'use strict';
// node test/matchlog-test.js : match log upload (lib/matchlog.js) - finished-file detection, scrub, brotli, state, retry rules, and one
// real POST against a local HTTP server (the wire the update server's /matchlog reads).
const fs = require('fs'), path = require('path'), zlib = require('zlib'), http = require('http'), assert = require('assert');
const mkTmp = require('./tmp');
const ml = require('../lib/matchlog');

const CLOSED = '---- match log closed (post-match) ----\n';
const NOW = Date.now();
const HOME = 'C:\\Users\\Kestrel Q';
const WHO = { home: HOME, user: 'Kestrel Q' };

function logText(lines, closed = true) {
  let t = '---- match log: the load (last lines of the launch log) ----\n[100] boot\n---- match start ----\n';
  t += '[120] match log id: utc 1700000000000 slot 3 build Jan  1 2000 12:00:00 (release)\n';
  for (let i = 0; i < lines; i++) t += `[${200 + i}] mlsync: utc ${1700000000000 + i * 2000} slot 3 frame ${200 + i} pos 1.0 2.0 3.0 some words to pack\n`;
  return t + (closed ? CLOSED : '');
}
function put(dir, name, text, ageMs = 60000) {
  const p = path.join(dir, name);
  fs.writeFileSync(p, text);
  const t = (NOW - ageMs) / 1000;
  fs.utimesSync(p, t, t);
  return p;
}

(async () => {
  // ---- finished()
  assert.ok(ml.finished(Buffer.from(logText(3))));
  assert.ok(ml.finished(logText(3).replace(/\n/g, '\r\n') + '\r\n\r\n'), 'CRLF + trailing blank lines');
  assert.ok(!ml.finished(logText(3, false)), 'no closing line');
  assert.ok(!ml.finished(logText(3) + '[999] one more line\n'), 'lines after the close');
  assert.ok(!ml.finished(''));

  // ---- scrub(): profile path in every slash style, user name as a word, tokens
  const raw = [
    'path C:\\Users\\Kestrel Q\\AppData\\Local\\Temp\\x.dmp',
    'json "C:\\\\Users\\\\Kestrel Q\\\\Documents"',
    'fwd c:/users/kestrel q/Saved Games',
    'user Kestrel Q logged in; KestrelQuinn stays',
    'token ' + 'ab'.repeat(32),
  ].join('\n');
  const s = ml.scrub(raw, WHO);
  assert.ok(!/kestrel q/i.test(s), s);
  assert.strictEqual((s.match(/%USERPROFILE%/g) || []).length, 3, s);
  assert.ok(s.includes('user %USER% logged in'), s);
  assert.ok(s.includes('KestrelQuinn stays'), 'a longer word that contains the name is not cut: ' + s);
  assert.ok(!s.includes('ab'.repeat(32)), 'token removed');
  assert.strictEqual(ml.scrub('steam user here', { user: 'user' }), 'steam user here', 'generic names are not scrubbed');

  // ---- compress(): brotli round trip and real packing
  const big = Buffer.from(logText(5000));
  const packed = await ml.compress(big);
  assert.ok(zlib.brotliDecompressSync(packed).equals(big));
  assert.ok(packed.length * 10 < big.length, `packs ${big.length} -> ${packed.length}`);

  // ---- headers
  const h = ml.headersFor('t2r-match-x.log', 1234, { name: 'Ju no\n', steam: '76561190000000001', version: '203', launcher: '0.1.60' });
  assert.strictEqual(h['X-T2R-Name'], 'Ju%20no');
  assert.strictEqual(h['X-T2R-Steam'], '76561190000000001');
  assert.strictEqual(ml.headersFor('a', 1, { steam: '123' })['X-T2R-Steam'], '', 'bad steam id dropped');
  assert.strictEqual(h['X-T2R-Log-Size'], '1234');

  // ---- run(): which files go, state, retry rules
  const dir = mkTmp('matchlog');
  const logs = path.join(dir, 'logs'), statePath = path.join(dir, 'ud', 'matchlog-state.json');
  fs.mkdirSync(logs);
  put(logs, 't2r-match-20000101-000001-a.log', logText(10), 3 * 3600e3); // oldest
  put(logs, 't2r-match-20000101-000002-b.log', logText(10), 2 * 3600e3);
  put(logs, 't2r-match-20000101-000003-c.log', logText(10, false), 30000); // being written: skipped
  put(logs, 't2r-match-20000101-000004-d.log', logText(10, false), 20 * 60000); // crashed (stale, unclosed): sent
  put(logs, 't2r-match-20000101-000005-e.log', logText(10), 8 * 86400e3); // older than 7 days: never
  put(logs, 'other.log', logText(10));
  put(logs, 't2r-ext.log', logText(10));

  const calls = [];
  let mode = 'ok';
  const poster = async (url, body, headers) => {
    calls.push({ url, body, headers });
    if (mode === 'offline') throw Object.assign(new Error('connect ECONNREFUSED'), { code: 'ECONNREFUSED' });
    if (mode === '503') return { status: 503, json: null };
    if (mode === '413') return { status: 413, json: { ok: false } };
    return { status: 200, json: { ok: true, id: 'id' + calls.length } };
  };
  const base = { logDir: logs, statePath, host: 'http://files.test/', who: WHO, poster, now: NOW, ident: { name: 'Kestrel Q' } };

  // offline: the first file is tried, the pass stops, nothing is marked
  mode = 'offline';
  let r = await ml.run(base);
  assert.deepStrictEqual(r.sent, []);
  assert.strictEqual(calls.length, 1);
  assert.strictEqual(calls[0].url, 'http://files.test/matchlog');
  assert.strictEqual(r.kept, 4, 'a, b, c (open), d still waiting');
  let st = ml.readState(statePath);
  assert.strictEqual(st.files['t2r-match-20000101-000001-a.log'].tries, 1);

  // 503: same, one more try
  mode = '503';
  calls.length = 0;
  r = await ml.run(base);
  assert.strictEqual(calls.length, 1);
  assert.strictEqual(ml.readState(statePath).files['t2r-match-20000101-000001-a.log'].tries, 2);

  // online: a, b, d go (oldest first), c is skipped, e / other files never
  mode = 'ok';
  calls.length = 0;
  r = await ml.run({ ...base, max: 10 });
  assert.deepStrictEqual(r.sent, ['t2r-match-20000101-000001-a.log', 't2r-match-20000101-000002-b.log', 't2r-match-20000101-000004-d.log']);
  assert.strictEqual(r.skipped, 1);
  const body = zlib.brotliDecompressSync(calls[0].body).toString();
  assert.ok(body.includes('mlsync: utc') && body.endsWith(CLOSED), 'the whole log is sent');
  assert.strictEqual(calls[0].headers['X-T2R-Log-Name'], 't2r-match-20000101-000001-a.log');
  assert.strictEqual(calls[0].headers['X-T2R-Log-Size'], String(Buffer.byteLength(logText(10))));
  st = ml.readState(statePath);
  assert.strictEqual(st.files['t2r-match-20000101-000001-a.log'].st, 'done');
  assert.strictEqual(st.files['t2r-match-20000101-000001-a.log'].id, 'id1');

  // nothing new: no calls
  calls.length = 0;
  r = await ml.run(base);
  assert.strictEqual(calls.length, 0);

  // c gets closed -> goes next pass; a refused file (4xx) is given up, the pass goes on
  fs.appendFileSync(path.join(logs, 't2r-match-20000101-000003-c.log'), CLOSED);
  put(logs, 't2r-match-20000101-000006-f.log', logText(10), 1000);
  mode = '413';
  r = await ml.run(base);
  assert.deepStrictEqual(r.gaveUp.sort(), ['t2r-match-20000101-000003-c.log', 't2r-match-20000101-000006-f.log']);
  assert.strictEqual(ml.readState(statePath).files['t2r-match-20000101-000006-f.log'].why, 'HTTP 413');

  // max per pass, and MAX_TRIES retryable failures give a file up
  const dir2 = mkTmp('matchlog2'), logs2 = path.join(dir2, 'logs'), sp2 = path.join(dir2, 's.json');
  fs.mkdirSync(logs2);
  for (let i = 0; i < 5; i++) put(logs2, `t2r-match-20000101-00001${i}-m.log`, logText(4), 3600e3 - i * 1000);
  mode = 'ok';
  r = await ml.run({ ...base, logDir: logs2, statePath: sp2, max: 2 });
  assert.strictEqual(r.sent.length, 2);
  mode = '503';
  for (let i = 0; i < ml.MAX_TRIES; i++) r = await ml.run({ ...base, logDir: logs2, statePath: sp2 });
  assert.deepStrictEqual(r.gaveUp, ['t2r-match-20000101-000012-m.log']);
  assert.strictEqual(ml.readState(sp2).files['t2r-match-20000101-000012-m.log'].why, 'too many tries');

  assert.ok(ml.retryableStatus(404) && ml.retryableStatus(503) && !ml.retryableStatus(400) && !ml.retryableStatus(413), '404 = no receiver yet: retried');

  // broken state file: starts over, no crash
  fs.writeFileSync(sp2, '{nope');
  assert.deepStrictEqual(ml.readState(sp2), { files: {} });

  // ---- post(): the real wire against a local server
  const got = await new Promise((resolve) => {
    const srv = http.createServer((req, res) => {
      const ch = [];
      req.on('data', (c) => ch.push(c));
      req.on('end', () => {
        res.writeHead(200, { 'Content-Type': 'application/json' });
        res.end(JSON.stringify({ ok: true, id: 'srv1' }));
        srv.close();
        resolve({ method: req.method, url: req.url, headers: req.headers, body: Buffer.concat(ch) });
      });
    }).listen(0, '127.0.0.1', async () => {
      const b = await ml.compress(Buffer.from(logText(3)));
      const rr = await ml.post(`http://127.0.0.1:${srv.address().port}/matchlog`, b, ml.headersFor('t2r-match-z.log', 99, { name: 'x' }));
      assert.deepStrictEqual(rr, { status: 200, json: { ok: true, id: 'srv1' } });
    });
  });
  assert.strictEqual(got.method, 'POST');
  assert.strictEqual(got.url, '/matchlog');
  assert.strictEqual(got.headers['content-type'], 'application/octet-stream');
  assert.strictEqual(got.headers['x-t2r-log-name'], 't2r-match-z.log');
  assert.strictEqual(zlib.brotliDecompressSync(got.body).toString(), logText(3));

  console.log('matchlog-test: all passed');
})().catch((e) => {
  console.error(e);
  process.exit(1);
});
