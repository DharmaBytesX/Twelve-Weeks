/**
 * @file Match log upload: every finished per-match game log goes to the update server, brotli-packed, for the match replay review.
 */
'use strict';

// The game (ext) writes <game>/logs/t2r-match-<stamp>-<map>.log for every match and keeps the newest 8. A file is finished when its last
// line is "---- match log closed (<why>) ----". Each finished file not older than MAX_AGE is scrubbed (64-hex tokens, the Windows profile
// path and user name), packed with brotli (quality 11, 16 MB window, text mode) and sent as POST /matchlog (API.md). The server keeps it
// next to the match recording on the admin site (7 days). State (name -> done / given up / tries) lives in the launcher's userData.
// Runs in the background: compression is zlib's async (thread pool), a few files per pass, never during a send of another pass.

const fs = require('fs');
const os = require('os');
const path = require('path');
const zlib = require('zlib');
const http = require('http');
const https = require('https');
const hosts = require('./update/hosts');
const { scrub: scrubTokens } = require('./report/scrub');

const NAME_RE = /^t2r-match-[A-Za-z0-9_.-]+\.log$/;
const CLOSED_RE = /^---- match log closed \(.*\) ----$/;
const MAX_AGE = 7 * 86400000; // the server keeps match logs 7 days: older ones are not sent
const MAX_BODY = 8 * 1024 * 1024; // the server's cap on one packed log
const MAX_RAW = 80 * 1024 * 1024; // the game caps a match log at 64 MB (128 in debug mode): beyond this it is not read
const MAX_TRIES = 12; // retryable failures before a file is given up
const PER_PASS = 3;
const STATE_KEEP = 21 * 86400000; // state entries of files gone from disk are forgotten after this
const STALE = 15 * 60000; // an unclosed file not written for this long was cut by a crash (in a match the game writes every 2 s): sent as it is

/**
 * True when the text ends with the game's "match log closed" line.
 * @param {Buffer|string} buf
 * @returns {boolean}
 */
function finished(buf) {
  const s = Buffer.isBuffer(buf)
    ? buf.subarray(Math.max(0, buf.length - 512)).toString('latin1')
    : String(buf).slice(-512);
  const lines = s.split(/\r?\n/).filter((l) => l.trim() !== '');
  return lines.length > 0 && CLOSED_RE.test(lines[lines.length - 1].trim());
}

const reEsc = (s) => s.replace(/[.*+?^${}()|[\]\\]/g, '\\$&');

/**
 * Remove the 64-hex name token, the Windows profile path and the Windows user name.
 * @param {string} text
 * @param {{home?: string, user?: string}} [who]
 * @returns {string}
 */
function scrub(text, who = {}) {
  let t = scrubTokens(text);
  const home = String(who.home || '').replace(/[\\/]+$/, '');
  if (home.length >= 4) {
    // C:\Users\Name, C:/Users/Name, c:\\users\\name (escaped in a log line): any slash style, any case
    const parts = home.split(/[\\/]+/).map(reEsc);
    t = t.replace(new RegExp(parts.join('[\\\\/]+'), 'gi'), '%USERPROFILE%');
  }
  const user = String(who.user || '');
  if (user.length >= 3 && !/^(user|admin|steam|game|player|public)$/i.test(user))
    t = t.replace(new RegExp(`(^|[^A-Za-z0-9])${reEsc(user)}(?=$|[^A-Za-z0-9])`, 'gi'), '$1%USER%');
  return t;
}

/**
 * Brotli, as hard as zlib packs text.
 * @param {Buffer} raw
 * @returns {Promise<Buffer>}
 */
function compress(raw) {
  const C = zlib.constants;
  return new Promise((resolve, reject) =>
    zlib.brotliCompress(
      raw,
      {
        params: {
          [C.BROTLI_PARAM_QUALITY]: 11,
          [C.BROTLI_PARAM_LGWIN]: 24,
          [C.BROTLI_PARAM_MODE]: C.BROTLI_MODE_TEXT,
          [C.BROTLI_PARAM_SIZE_HINT]: raw.length,
        },
      },
      (e, out) => (e ? reject(e) : resolve(out)),
    ),
  );
}

function readState(p) {
  try {
    const j = JSON.parse(fs.readFileSync(p, 'utf8'));
    if (j && typeof j.files === 'object' && j.files) return j;
  } catch {
    /* none yet / broken: start over */
  }
  return { files: {} };
}

function writeState(p, st) {
  try {
    fs.mkdirSync(path.dirname(p), { recursive: true });
    const tmp = p + '.tmp';
    fs.writeFileSync(tmp, JSON.stringify(st));
    fs.renameSync(tmp, p);
  } catch {
    /* read-only profile: files are tried again next time */
  }
}

/**
 * The match logs that still need sending, oldest first.
 * @param {string} logDir  <game>/logs
 * @param {object} st  state
 * @param {number} now
 * @returns {{name: string, path: string, size: number, mtime: number}[]}
 */
function pending(logDir, st, now = Date.now()) {
  let names;
  try {
    names = fs.readdirSync(logDir);
  } catch {
    return [];
  }
  const out = [];
  for (const name of names) {
    if (!NAME_RE.test(name)) continue;
    const e = st.files[name];
    if (e && (e.st === 'done' || e.st === 'gave_up')) continue;
    let s;
    try {
      s = fs.statSync(path.join(logDir, name));
    } catch {
      continue;
    }
    if (!s.isFile() || now - s.mtimeMs > MAX_AGE || s.size === 0) continue;
    out.push({ name, path: path.join(logDir, name), size: s.size, mtime: s.mtimeMs });
  }
  return out.sort((a, b) => a.mtime - b.mtime);
}

function tailFinished(p, size) {
  try {
    const fd = fs.openSync(p, 'r');
    try {
      const n = Math.min(512, size),
        b = Buffer.alloc(n);
      fs.readSync(fd, b, 0, n, size - n);
      return finished(b);
    } finally {
      fs.closeSync(fd);
    }
  } catch {
    return false;
  }
}

/**
 * Network trouble or a busy server: try again later.
 * @param {unknown} e
 * @returns {boolean}
 */
const retryable = (e) =>
  !e ||
  /timeout|ECONN|ENOTFOUND|EHOSTUNREACH|ENETUNREACH|EAI_AGAIN|EPIPE|connection lost|socket hang up|ETIMEDOUT|redirected/i.test(
    String(e.code || e.message || e),
  );
// 404 / 405: a server without /matchlog yet (the launcher may ship first): kept for later, not given up
const retryableStatus = (st) =>
  st === 0 || st === 404 || st === 405 || st === 408 || st === 429 || st >= 500;

function postOnce(url, body, headers, timeout) {
  return new Promise((resolve, reject) => {
    const u = new URL(url),
      lib = u.protocol === 'https:' ? https : http;
    const req = lib.request(
      u,
      {
        method: 'POST',
        headers: {
          'Content-Type': 'application/octet-stream',
          'Content-Length': body.length,
          'User-Agent': 'Factions2-Launcher',
          ...headers,
        },
        timeout,
      },
      (res) => {
        if (hosts.blockedRedirect(res, url)) {
          res.resume();
          return reject(new Error(`redirected (blocked?) by ${u.host} (HTTP ${res.statusCode})`));
        }
        const ch = [];
        res.on('data', (c) => ch.push(c));
        res.on('error', reject);
        res.on('aborted', () => reject(new Error('connection lost')));
        res.on('end', () => {
          let j = null;
          try {
            j = JSON.parse(Buffer.concat(ch).toString('utf8'));
          } catch {
            /* not json */
          }
          resolve({ status: res.statusCode, json: j });
        });
      },
    );
    req.on('timeout', () => req.destroy(new Error('timeout')));
    req.on('error', reject);
    req.end(body);
  });
}

/**
 * POST one packed log (tried on the update server's other address when this one is blocked).
 * @param {string} url
 * @param {Buffer} body
 * @param {object} headers
 * @returns {Promise<{status: number, json: object|null}>}
 */
function post(url, body, headers) {
  return hosts.withFallback(url, (u) => postOnce(u, body, headers, 120000));
}

/**
 * Upload headers: the log's name and size and who sent it (no token: like a bug report, the server does not need one).
 * @param {string} name
 * @param {number} rawSize
 * @param {{name?: string, steam?: string, version?: string, launcher?: string}} ident
 * @returns {object}
 */
function headersFor(name, rawSize, ident = {}) {
  const clean = (v, n) =>
    String(v || '')
      .replace(/[\r\n]/g, ' ')
      .trim()
      .slice(0, n);
  return {
    'X-T2R-Log-Name': name,
    'X-T2R-Log-Size': String(rawSize),
    'X-T2R-Name': encodeURIComponent(clean(ident.name, 64)),
    'X-T2R-Steam': /^\d{17}$/.test(String(ident.steam || '')) ? String(ident.steam) : '',
    'X-T2R-Version': clean(ident.version, 64).replace(/[^\x20-\x7e]/g, '?'),
    'X-T2R-Launcher': clean(ident.launcher, 32).replace(/[^\x20-\x7e]/g, '?'),
  };
}

/**
 * One pass: send up to `max` finished match logs. Stops at the first retryable failure (the server is down: the rest would fail too).
 * @param {object} o
 * @param {string} o.logDir  <game>/logs
 * @param {string} o.statePath  userData json
 * @param {string} o.host  update server base URL
 * @param {object} [o.ident]  {name, steam, version, launcher}
 * @param {{home?: string, user?: string}} [o.who]  scrub targets (default: this PC's)
 * @param {Function} [o.poster]  (url, body, headers) -> {status, json} (tests)
 * @param {number} [o.now]
 * @param {number} [o.max]
 * @returns {Promise<{sent: string[], gaveUp: string[], kept: number, skipped: number}>}
 */
async function run(o) {
  const now = o.now || Date.now(),
    max = o.max || PER_PASS,
    poster = o.poster || post;
  const w0 = o.who || { home: os.homedir(), user: safeUser() };
  const asBytes = (v) => Buffer.from(String(v || ''), 'utf8').toString('latin1'); // the log is scrubbed as raw bytes (latin1 keeps every byte)
  const who = { home: asBytes(w0.home), user: asBytes(w0.user) };
  const out = { sent: [], gaveUp: [], kept: 0, skipped: 0 };
  const st = readState(o.statePath);
  const url = `${String(o.host).replace(/\/+$/, '')}/matchlog`;
  const todo = pending(o.logDir, st, now);
  let done = 0;
  for (const f of todo) {
    if (done >= max) break;
    if (!tailFinished(f.path, f.size) && now - f.mtime < STALE) {
      out.skipped++; // still being written
      continue;
    }
    const e = st.files[f.name] || { st: 'pending', tries: 0 };
    st.files[f.name] = e;
    e.at = now;
    if (f.size > MAX_RAW) {
      e.st = 'gave_up';
      e.why = 'too big';
      out.gaveUp.push(f.name);
      continue;
    }
    let body, raw;
    try {
      raw = Buffer.from(scrub(fs.readFileSync(f.path).toString('latin1'), who), 'latin1');
      body = await compress(raw);
    } catch (err) {
      e.st = 'gave_up';
      e.why = `read: ${err.message}`;
      out.gaveUp.push(f.name);
      continue;
    }
    if (body.length > MAX_BODY) {
      e.st = 'gave_up';
      e.why = 'packed over 8 MB';
      out.gaveUp.push(f.name);
      continue;
    }
    done++;
    let r;
    try {
      r = await poster(url, body, headersFor(f.name, raw.length, o.ident));
    } catch (err) {
      r = retryable(err) ? null : { status: 400, json: null };
    }
    if (r && r.status === 200 && r.json && r.json.ok) {
      e.st = 'done';
      e.id = String(r.json.id || '');
      delete e.why;
      out.sent.push(f.name);
      continue;
    }
    if (!r || retryableStatus(r.status)) {
      e.tries = (e.tries || 0) + 1;
      if (e.tries >= MAX_TRIES) {
        e.st = 'gave_up';
        e.why = 'too many tries';
        out.gaveUp.push(f.name);
      }
      out.kept = todo.length - todo.indexOf(f);
      break;
    }
    e.st = 'gave_up';
    e.why = `HTTP ${r.status}`;
    out.gaveUp.push(f.name);
  }
  for (const [n, e] of Object.entries(st.files))
    if (now - (e.at || 0) > STATE_KEEP) delete st.files[n];
  writeState(o.statePath, st);
  return out;
}

function safeUser() {
  try {
    return os.userInfo().username;
  } catch {
    return process.env.USERNAME || process.env.USER || '';
  }
}

module.exports = {
  finished,
  scrub,
  compress,
  pending,
  headersFor,
  run,
  post,
  retryable,
  retryableStatus,
  readState,
  MAX_AGE,
  MAX_BODY,
  MAX_TRIES,
  STALE,
};
