//   launcher relay (lib/game/wslink.js) -> server bridge (tools/wslink.py) -> real daemon, the launcher's own version probe.
// Run: node test/wslink-e2e.js <daemon repo dir with daemon.py + wslink.py>
'use strict';
const { spawn } = require('child_process');
const net = require('net');
const os = require('os');
const fs = require('fs');
const path = require('path');
const { startRelay } = require('../lib/game/wslink');
const { probeServer } = require('../lib/game/server');
const repo = process.argv[2];
const free = () => new Promise((r) => { const s = net.createServer().listen(0, '127.0.0.1', () => { const p = s.address().port; s.close(() => r(p)); }); });
const waitPort = async (p) => { for (let i = 0; i < 100; i++) { const ok = await new Promise((r) => { const c = net.connect(p, '127.0.0.1', () => { c.destroy(); r(true); }); c.on('error', () => r(false)); }); if (ok) return true; await new Promise((r) => setTimeout(r, 200)); } return false; };
let fails = 0;
const check = (c, w) => { console.log((c ? 'ok   ' : 'FAIL ') + w); if (!c) fails++; };
(async () => {
  const dp = await free(), wp = await free();
  const tmp = fs.mkdtempSync(path.join(os.tmpdir(), 'wsl-'));
  const env = { ...process.env, T2R_HOST: '127.0.0.1', T2R_PORT: String(dp), T2R_ADMIN_PORT: '0', T2R_STATUS_FILE: '0', T2R_P2P: '0', T2R_DB: path.join(tmp, 't2r.db'), T2R_LOG_PATH: path.join(tmp, 'daemon.log') };
  const d = spawn('python', [path.join(repo, 'daemon.py')], { cwd: tmp, env, stdio: 'ignore' });
  const w = spawn('python', [path.join(repo, 'wslink.py'), '--listen', `127.0.0.1:${wp}`, '--daemon', `127.0.0.1:${dp}`], { stdio: 'ignore' });
  try {
    check((await waitPort(dp)) && (await waitPort(wp)), 'daemon and bridge listen');
    const relay = await startRelay(`ws://127.0.0.1:${wp}/link`, (m) => console.log('  log: ' + m));
    const p = await probeServer('127.0.0.1', relay.port, '', 'cz1117v', 8000);
    check(p.reachable && !p.older && p.versionOk === true, `probe through relay + bridge: reachable ${p.reachable}, older ${p.older}, versionOk ${p.versionOk}`);
    // several parallel connections
    const ps = await Promise.all([1, 2, 3, 4, 5].map(() => probeServer('127.0.0.1', relay.port, '', 'cz1117v', 8000)));
    check(ps.every((x) => x.versionOk === true), '5 parallel connections answered');
    check(relay.stats.conns === 6 && relay.stats.failed === 0, `relay stats ${JSON.stringify(relay.stats)}`);
    relay.close();
    // the case: our host accepts TCP and sends nothing back -> Play takes the Cloudflare link; a normal server -> direct
    const hole = net.createServer((c) => { c.on('data', () => {}); c.on('error', () => {}); }).listen(0, '127.0.0.1');
    await new Promise((r) => hole.once('listening', r));
    process.env.F2_LINK_WS = `ws://127.0.0.1:${wp}/link`;
    const play = require('../lib/game/play');
    const cdir = fs.mkdtempSync(path.join(os.tmpdir(), 'wslc-')); fs.writeFileSync(path.join(cdir, 'version.txt'), 'cz1117v');
    const logs = [];
    const args = (port) => ({ ip: '127.0.0.1', port, cfg: { server_target: 'live' }, clientDir: cdir, log: (m) => logs.push(m), progress: () => {}, opts: {} });
    const viaHole = await play._chooseGameLink(args(hole.address().port));
    check(viaHole.via === 'cloudflare' && viaHole.ip === '127.0.0.1' && viaHole.port !== hole.address().port, `black-hole server -> ${viaHole.via} ${viaHole.ip}:${viaHole.port}`);
    const ok = await play._chooseGameLink(args(dp));
    check(ok.via === 'direct' && ok.port === dp, `the real daemon directly -> ${ok.via}`);
    check(logs.some((m) => /sent nothing back/.test(m)) && logs.some((m) => /Playing through the Cloudflare game link/.test(m)), 'Play log says why and that the link is used');
    hole.close();
    // bridge down: the relay's connections fail and the probe says not answered
    w.kill();
    await new Promise((r) => setTimeout(r, 500));
    const relay2 = await startRelay(`ws://127.0.0.1:${wp}/link`, () => {});
    const p3 = await probeServer('127.0.0.1', relay2.port, '', 'cz1117v', 4000);
    check(p3.versionOk === null, `with the bridge down the probe gets no answer, so the link is not taken (versionOk ${p3.versionOk})`);
    relay2.close();
  } finally {
    d.kill(); w.kill();
  }
  console.log(fails ? `\n${fails} failed` : '\nall passed');
  process.exit(fails ? 1 : 0);
})();
