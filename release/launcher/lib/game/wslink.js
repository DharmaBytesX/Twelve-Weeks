'use strict';
// Game link over a Cloudflare WebSocket (report).
//
// Some networks (Russian DPI on DigitalOcean addresses) let a TCP connection to our host open and then drop every byte, while Cloudflare
// traffic passes. The game (winmm, the mod) and the Steam helper only speak plain TCP to one IP:port, so for such a player the launcher
// runs a relay on 127.0.0.1: every TCP connection the game opens to it becomes one WebSocket to wss://link.twelve-weeks.com/link, which
// the Cloudflare tunnel hands to tools/wslink.py on the server, which connects to the game server. Bytes are carried unchanged.
//
// Node 20 (Electron 33) has no WebSocket client in the main process, so the RFC 6455 client side is here (TLS from 'tls', frames masked).

const net = require('net');
const tls = require('tls');
const crypto = require('crypto');

const LINK_URL = 'wss://link.twelve-weeks.com/link';
const MAX_FRAME = 1 << 20;

/** Parse wss://host[:port]/path (ws:// only to 127.0.0.1, for tests). */
function parseUrl(u) {
  const m = /^(wss?):\/\/([^/:]+)(?::(\d+))?(\/.*)?$/.exec(u);
  if (!m) throw new Error(`not a wss:// address: ${u}`);
  const plain = m[1] === 'ws';
  if (plain && m[2] !== '127.0.0.1') throw new Error('ws:// is only for 127.0.0.1');
  return { host: m[2], port: m[3] ? Number(m[3]) : plain ? 80 : 443, path: m[4] || '/', plain };
}

/** One masked client frame. */
function frame(opcode, payload) {
  const n = payload.length;
  let head;
  if (n < 126) head = Buffer.from([0x80 | opcode, 0x80 | n]);
  else if (n < 65536) {
    head = Buffer.alloc(4);
    head[0] = 0x80 | opcode;
    head[1] = 0x80 | 126;
    head.writeUInt16BE(n, 2);
  } else {
    head = Buffer.alloc(10);
    head[0] = 0x80 | opcode;
    head[1] = 0x80 | 127;
    head.writeBigUInt64BE(BigInt(n), 2);
  }
  const mask = crypto.randomBytes(4);
  const body = Buffer.alloc(n);
  for (let i = 0; i < n; i++) body[i] = payload[i] ^ mask[i & 3];
  return Buffer.concat([head, mask, body]);
}

/**
 * Open a WebSocket. Resolves with { send(buf), close, on(event, fn) } once the server answered 101.
 * Events: 'data' (Buffer), 'close' (reason string).
 */
function wsOpen(url, { timeoutMs = 8000 } = {}) {
  const { host, port, path, plain } = parseUrl(url);
  return new Promise((resolve, reject) => {
    const key = crypto.randomBytes(16).toString('base64');
    const sock = plain ? net.connect({ host, port }) : tls.connect({ host, port, servername: host, ALPNProtocols: ['http/1.1'] });
    const handlers = { data: [], close: [] };
    let buf = Buffer.alloc(0);
    let open = false;
    let closed = false;
    const emit = (ev, v) => handlers[ev].forEach((f) => f(v));
    const end = (why) => {
      if (closed) return;
      closed = true;
      sock.destroy();
      if (open) emit('close', why);
      else reject(new Error(why));
    };
    const timer = setTimeout(() => end(`no answer from ${host} in ${timeoutMs / 1000} s`), timeoutMs);
    sock.on('error', (e) => end(e.message));
    sock.on('close', () => end('closed'));
    sock.once(plain ? 'connect' : 'secureConnect', () => {
      sock.write(
        `GET ${path} HTTP/1.1\r\nHost: ${host}\r\nUpgrade: websocket\r\nConnection: Upgrade\r\n` +
          `Sec-WebSocket-Key: ${key}\r\nSec-WebSocket-Version: 13\r\nUser-Agent: TwelveWeeks-Launcher\r\n\r\n`,
      );
    });
    const api = {
      send: (b) => {
        if (!closed) sock.write(frame(0x2, b));
      },
      close: () => {
        if (closed) return;
        try {
          sock.write(frame(0x8, Buffer.alloc(0)));
        } catch {}
        end('closed by us');
      },
      on: (ev, fn) => {
        handlers[ev].push(fn);
        return api;
      },
    };
    sock.on('data', (chunk) => {
      buf = Buffer.concat([buf, chunk]);
      if (!open) {
        const k = buf.indexOf('\r\n\r\n');
        if (k < 0) {
          if (buf.length > 8192) end('answer head over 8 KB');
          return;
        }
        const head = buf.subarray(0, k).toString('latin1');
        buf = buf.subarray(k + 4);
        const want = crypto
          .createHash('sha1')
          .update(key + '258EAFA5-E914-47DA-95CA-C5AB0DC85B11')
          .digest('base64');
        if (!/^HTTP\/1\.1 101/.test(head) || !head.toLowerCase().includes(want.toLowerCase())) {
          return end(`no WebSocket upgrade (${head.split('\r\n')[0].slice(0, 60)})`);
        }
        open = true;
        clearTimeout(timer);
        sock.setNoDelay(true);
        resolve(api);
      }
      // server frames are unmasked
      for (;;) {
        if (buf.length < 2) return;
        const op = buf[0] & 0x0f;
        let n = buf[1] & 0x7f;
        let off = 2;
        if (n === 126) {
          if (buf.length < 4) return;
          n = buf.readUInt16BE(2);
          off = 4;
        } else if (n === 127) {
          if (buf.length < 10) return;
          n = Number(buf.readBigUInt64BE(2));
          off = 10;
        }
        if (n > MAX_FRAME) return end(`frame of ${n} bytes`);
        if (buf.length < off + n) return;
        const payload = buf.subarray(off, off + n);
        buf = buf.subarray(off + n);
        if (op === 0x0 || op === 0x1 || op === 0x2) {
          if (payload.length) emit('data', Buffer.from(payload));
        } else if (op === 0x8) return end('closed by the server');
        else if (op === 0x9) sock.write(frame(0xa, payload));
      }
    });
  });
}

/**
 * Local relay: 127.0.0.1:<port> -> one WebSocket per accepted connection.
 * @returns {Promise<{port:number, close:Function, stats:object}>}
 */
function startRelay(url = LINK_URL, log = () => {}, opts = {}) {
  const stats = { conns: 0, failed: 0, up: 0, down: 0 };
  const live = new Set();
  const srv = net.createServer((c) => {
    stats.conns++;
    c.setNoDelay(true);
    const pending = [];
    let ws = null;
    let done = false;
    const finish = () => {
      if (done) return;
      done = true;
      live.delete(c);
      c.destroy();
      if (ws) ws.close();
    };
    live.add(c);
    c.on('data', (b) => {
      stats.up += b.length;
      if (ws) ws.send(b);
      else pending.push(b);
    });
    c.on('error', finish);
    c.on('close', finish);
    wsOpen(url, opts)
      .then((w) => {
        if (done) return w.close();
        ws = w;
        w.on('data', (b) => {
          stats.down += b.length;
          if (!done) c.write(b);
        });
        w.on('close', finish);
        for (const b of pending) w.send(b);
        pending.length = 0;
      })
      .catch((e) => {
        stats.failed++;
        if (stats.failed <= 5) log(`Cloudflare game link: a connection failed (${e.message}).`);
        finish();
      });
  });
  return new Promise((resolve, reject) => {
    srv.once('error', reject);
    srv.listen(0, '127.0.0.1', () => {
      resolve({
        port: srv.address().port,
        stats,
        close: () => {
          srv.close();
          for (const c of live) c.destroy();
        },
      });
    });
  });
}

module.exports = { LINK_URL, wsOpen, startRelay, frame, parseUrl };
