// Last-resort mirror (lib/update/mirror.js through files.downloadFile): used only after GitHub failed with a network / 5xx / 403 error, never on
// cancel / full disk / 404 / without a manifest "mirror" field, resumes with Range, verifies the sha256. A local server plays both hosts; the
// "github" test host is the primary port (tunables.githubHostRe).
'use strict';
const assert = require('assert');
const crypto = require('crypto');
const fs = require('fs');
const http = require('http');
const os = require('os');
const path = require('path');
const files = require('../lib/update/files');
const mirror = require('../lib/update/mirror');
const net = require('../lib/update/net');
const { tunables } = require('../lib/update/util');

tunables.netBackoffMs = 2;
tunables.maxStall = 2;
tunables.githubHostRe = /^127\.0\.0\.1$/;
const hex = (b) => crypto.createHash('sha256').update(b).digest('hex');
const body = crypto.randomBytes(3 * 1024 * 1024 + 77);

let primaryMode = 'ok'; // ok | 503 | 404 | 403 | reset
let mirrorMode = 'ok'; // ok | 503 | wrong
const hits = { primary: 0, mirror: 0 };
const mirrorRanges = [];
const serve = (which) => (req, res) => {
  hits[which]++;
  const mode = which === 'primary' ? primaryMode : mirrorMode;
  if (mode === '503') {
    res.writeHead(503, { 'Retry-After': '120' });
    return res.end('busy');
  }
  if (mode === '404' || mode === '403') {
    res.writeHead(Number(mode));
    return res.end('x');
  }
  if (mode === 'reset') return req.socket.destroy();
  const data = mode === 'wrong' ? crypto.randomBytes(body.length) : body;
  const m = /bytes=(\d+)-/.exec(req.headers.range || '');
  if (which === 'mirror') mirrorRanges.push(m ? Number(m[1]) : 0);
  const a = m ? Number(m[1]) : 0;
  res.writeHead(m ? 206 : 200, { 'Content-Length': data.length - a });
  res.end(data.subarray(a));
};
const pSrv = http.createServer(serve('primary'));
const mSrv = http.createServer(serve('mirror'));

let n = 0;
async function run(name, fn) {
  try {
    await fn();
    console.log('  ok  ' + name);
  } catch (e) {
    console.log('FAIL  ' + name);
    console.log(e);
    process.exitCode = 1;
  }
}

(async () => {
  await new Promise((r) => pSrv.listen(0, '127.0.0.1', r));
  await new Promise((r) => mSrv.listen(0, '127.0.0.2', r));
  const pUrl = `http://127.0.0.1:${pSrv.address().port}/dl/x`;
  const mUrl = `http://127.0.0.2:${mSrv.address().port}/files/mirror/${hex(body)}`;
  // the primary (127.0.0.1) plays github.com, the mirror is on another loopback address
  const entry2 = (extra = {}) =>
    net.validateManifest({ files: [{ path: 'a/b.slim', size: body.length, sha256: hex(body), url: pUrl, mirror: mUrl, ...extra }] }, 'http://127.0.0.1:1').files[0];
  const dl = async (f, opts = {}) => {
    const dir = fs.mkdtempSync(path.join(os.tmpdir(), 't2r-mirror-'));
    const dest = path.join(dir, 'f' + n++);
    const logs = [];
    hits.primary = hits.mirror = 0;
    mirrorRanges.length = 0;
    try {
      await files.downloadFile(f, dest, { log: (l) => logs.push(l), ...opts });
      return { dest, logs, dir };
    } catch (e) {
      e.logs = logs;
      e.dir = dir;
      e.dest = dest;
      throw e;
    }
  };
  await run('github fails with HTTP 503: mirror used, one clear log line, file verified', async () => {
    primaryMode = '503';
    mirrorMode = 'ok';
    const r = await dl(entry2());
    assert.ok(fs.readFileSync(r.dest).equals(body));
    assert.ok(hits.mirror >= 1);
    assert.ok(r.logs.includes('slim fallback: github failed (HTTP 503), using twelve-weeks mirror'), r.logs.join('|'));
    assert.strictEqual(r.logs.filter((l) => /slim fallback/.test(l)).length, 1);
  });

  await run('github fails with a reset: mirror used', async () => {
    primaryMode = 'reset';
    const r = await dl(entry2());
    assert.ok(fs.readFileSync(r.dest).equals(body));
    assert.ok(r.logs.some((l) => /slim fallback: github failed \(.*\), using twelve-weeks mirror/.test(l)));
  });

  await run('github 403 (rate limit): mirror used', async () => {
    primaryMode = '403';
    const r = await dl(entry2());
    assert.ok(fs.readFileSync(r.dest).equals(body));
    assert.ok(r.logs.some((l) => /HTTP 403 rate limit/.test(l)));
  });

  await run('github works: the mirror is never asked', async () => {
    primaryMode = 'ok';
    const r = await dl(entry2());
    assert.ok(fs.readFileSync(r.dest).equals(body));
    assert.strictEqual(hits.mirror, 0);
    assert.ok(!r.logs.some((l) => /slim fallback/.test(l)));
  });

  await run('github 404: no fallback (a missing file is not a network problem)', async () => {
    primaryMode = '404';
    await assert.rejects(dl(entry2()), /HTTP 404/);
    assert.strictEqual(hits.mirror, 0);
  });

  await run('no "mirror" field in the manifest: no fallback', async () => {
    primaryMode = '503';
    const f = entry2();
    delete f.mirror;
    await assert.rejects(dl(f), /HTTP 503/);
    assert.strictEqual(hits.mirror, 0);
  });

  await run('a mirror field that points at github itself is dropped by the manifest check', async () => {
    const f = net.validateManifest({ files: [{ path: 'a', size: 1, sha256: 'a'.repeat(64), url: pUrl, mirror: 'http://127.0.0.1:9/x' }] }, 'http://127.0.0.1:1').files[0];
    assert.strictEqual(f.mirror, undefined);
    const g = net.validateManifest({ files: [{ path: 'a', size: 1, sha256: 'a'.repeat(64), url: pUrl, mirror: 'ftp://x/y' }] }, 'http://127.0.0.1:1').files[0];
    assert.strictEqual(g.mirror, undefined);
  });

  await run('user cancel: no fallback', async () => {
    primaryMode = '503';
    const ac = new AbortController();
    ac.abort();
    await assert.rejects(dl(entry2(), { signal: ac.signal }), /cancelled/);
    assert.strictEqual(hits.mirror, 0);
  });

  await run('switched off (T2R_NO_MIRROR=1 and tunables.mirror=false): no fallback', async () => {
    primaryMode = '503';
    process.env.T2R_NO_MIRROR = '1';
    await assert.rejects(dl(entry2()), /HTTP 503/);
    delete process.env.T2R_NO_MIRROR;
    tunables.mirror = false;
    await assert.rejects(dl(entry2()), /HTTP 503/);
    tunables.mirror = true;
    assert.strictEqual(hits.mirror, 0);
  });

  await run('full disk / locked file / read-only: no fallback', () => {
    const f = entry2();
    for (const code of ['ENOSPC', 'EDQUOT', 'EACCES', 'EBUSY', 'EROFS']) {
      const e = Object.assign(new Error('x ' + code), { code });
      assert.strictEqual(mirror.fallbackReason(f, e), null, code);
      const wrapped = Object.assign(new Error('There is not enough free disk space for the update.'), { cause: e, code, t2rExplained: true });
      assert.strictEqual(mirror.fallbackReason(f, wrapped), null, 'wrapped ' + code);
    }
    assert.strictEqual(mirror.fallbackReason(f, new Error('Checksum mismatch for x')), null);
    assert.strictEqual(mirror.fallbackReason(f, new Error('cancelled')), null);
    assert.strictEqual(mirror.fallbackReason(f, Object.assign(new Error('x'), { code: 'ECONNRESET' })), 'ECONNRESET');
    assert.strictEqual(mirror.fallbackReason(f, Object.assign(new Error('unable to verify'), { code: 'UNABLE_TO_VERIFY_LEAF_SIGNATURE' })), 'certificate error');
    assert.strictEqual(mirror.fallbackReason(f, new Error('timeout')), 'timeout');
    // the explainGithub text keeps the raw error on .cause
    assert.strictEqual(mirror.fallbackReason(f, Object.assign(new Error('github.com does not answer'), { cause: new Error('timeout') })), 'timeout');
  });

  await run('resume: bytes of an interrupted GitHub download are kept, the mirror gets a Range request', async () => {
    primaryMode = '503';
    mirrorMode = 'ok';
    const f = entry2();
    const dir = fs.mkdtempSync(path.join(os.tmpdir(), 't2r-mirror-'));
    const dest = path.join(dir, 'r');
    fs.writeFileSync(dest + '.part', body.subarray(0, 1000000));
    hits.primary = hits.mirror = 0;
    mirrorRanges.length = 0;
    const logs = [];
    await files.downloadFile(f, dest, { log: (l) => logs.push(l) });
    assert.ok(fs.readFileSync(dest).equals(body));
    assert.deepStrictEqual(mirrorRanges, [1000000]);
  });

  await run('mirror busy (503): one request, a clear message, nothing is retried', async () => {
    primaryMode = '503';
    mirrorMode = '503';
    await assert.rejects(dl(entry2()), (e) => /mirror is busy/.test(e.message) && e.t2rMirrorBusy);
    assert.strictEqual(hits.mirror, 1);
  });

  await run('a mirror copy that does not verify is thrown away after one pass', async () => {
    primaryMode = '503';
    mirrorMode = 'wrong';
    let e;
    try {
      await dl(entry2());
    } catch (x) {
      e = x;
    }
    assert.ok(e && /did not verify/.test(e.message), String(e && e.message));
    assert.strictEqual(hits.mirror, 1);
    assert.ok(!fs.existsSync(e.dest) && !fs.existsSync(e.dest + '.part'));
  });

  pSrv.close();
  mSrv.close();
  console.log(process.exitCode ? 'mirror-test FAILED' : 'mirror-test ok');
})();
