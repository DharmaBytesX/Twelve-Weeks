/**
 * @file winmm DLL target selection and verification.
 */
'use strict';

const fs = require('fs');

const XOR_KEY = 0x5a3c9e17;
// The binary winmm (built from the original client): the server address is two immediates per value at fixed file offsets.
const IP_OFFSETS = [0x56402, 0x58725];
const PORT_OFFSETS = [0x563f1, 0x58742];
// The source winmm (winmm net-matchmaking.cpp SrvAddrBlock): one 24-byte block, the 16-byte magic, then the encoded IPv4 (u32, XOR
// XOR_KEY) and the port (u16). The ext attest and the daemon zero those 6 bytes before hashing winmm.dll.
const SRV_MAGIC = Buffer.from('T2R-SRV-ADDR-v1\0', 'latin1');
const MAGIC_SCAN_MAX = 64 << 20; // the block sits in .rdata of a ~6 MB DLL; an old embedded-pack binary winmm (~850 MB) is not scanned whole
const SCAN_CHUNK = 4 << 20;

/**
 * Offset of the source winmm's address block magic: -1 none, -2 more than one (not a T2R build).
 * @param {(buf: Buffer, pos: number) => number} readAt fills buf from file position pos, returns the bytes read
 * @param {number} size
 * @returns {number}
 */
function findMagic(readAt, size) {
  const end = Math.min(size, MAGIC_SCAN_MAX);
  let found = -1;
  for (let pos = 0; pos < end; pos += SCAN_CHUNK) {
    const b = Buffer.alloc(Math.min(SCAN_CHUNK + SRV_MAGIC.length - 1, size - pos));
    const n = readAt(b, pos);
    const v = b.subarray(0, n);
    for (let i = v.indexOf(SRV_MAGIC); i >= 0; i = v.indexOf(SRV_MAGIC, i + 1)) {
      const at = pos + i;
      if (found >= 0 && found !== at) return -2;
      found = at;
    }
  }
  return found;
}

/**
 * Where this winmm keeps the server address.
 * @returns {{kind: string, ip: number[], port: number[]}}
 */
function addrSites(readAt, size) {
  const m = findMagic(readAt, size);
  if (m === -2) throw new Error('winmm.dll is not a T2R client build.');
  if (m >= 0) {
    if (m + SRV_MAGIC.length + 6 > size) throw new Error('winmm.dll is not a T2R client build.');
    return { kind: 'source', ip: [m + SRV_MAGIC.length], port: [m + SRV_MAGIC.length + 4] };
  }
  return { kind: 'binary', ip: IP_OFFSETS, port: PORT_OFFSETS };
}

/** Read the (decoded ip, port) pair at the sites; throws when the sites disagree (not a T2R build). */
function readTarget(rd, sites) {
  const ips = new Set(),
    ports = new Set();
  for (const o of sites.ip) {
    const b = Buffer.alloc(4);
    b.writeUInt32LE((rd(o, 4).readUInt32LE(0) ^ XOR_KEY) >>> 0);
    ips.add([...b].join('.'));
  }
  for (const o of sites.port) ports.add(rd(o, 2).readUInt16LE(0));
  if (ips.size !== 1 || ports.size !== 1) throw new Error('winmm.dll is not a T2R client build.');
  const port = [...ports][0];
  if (sites.kind === 'source' && !port) throw new Error('winmm.dll is not a T2R client build.');
  return [[...ips][0], port];
}

/** Reader helpers over an open file. */
function fileReaders(fd) {
  const readAt = (b, pos) => fs.readSync(fd, b, 0, b.length, pos);
  const rd = (o, len) => {
    const b = Buffer.alloc(len);
    if (fs.readSync(fd, b, 0, len, o) !== len) throw new Error('winmm.dll is not a T2R client build.');
    return b;
  };
  return { readAt, rd };
}

/**
 * Read the server target embedded in the mod DLL.
 * @param {Buffer} buf
 * @returns {[string, number]}
 */
function getDllTarget(buf) {
  const readAt = (b, pos) => buf.copy(b, 0, pos, Math.min(buf.length, pos + b.length));
  const rd = (o, len) => {
    if (o + len > buf.length) throw new Error('winmm.dll is not a T2R client build.');
    return buf.subarray(o, o + len);
  };
  return readTarget(rd, addrSites(readAt, buf.length));
}

/**
 * Patch the server target embedded in the mod DLL.
 * @param {string} dll
 * @param {string} ip
 * @param {number} port
 * @returns {boolean} true when the file was changed
 */
function setDllTarget(dll, ip, port) {
  // Read and write only the patch sites (an old embedded-pack DLL was ~850 MB: reading it whole on every Play cost ~1 s and ~850 MB of
  // memory, and a whole-file rewrite that is cut short leaves a broken DLL in the game folder).
  // Read-only first: the address almost never changes, and a DLL that something holds open (a game still closing, an antivirus scan) can be
  // read but not opened for writing (EBUSY).
  let sites;
  const rfd = fs.openSync(dll, 'r');
  try {
    const { readAt, rd } = fileReaders(rfd);
    sites = addrSites(readAt, fs.fstatSync(rfd).size);
    const [cip, cport] = readTarget(rd, sites);
    if (cip === ip && cport === port) return false;
  } finally {
    fs.closeSync(rfd);
  }
  const fd = fs.openSync(dll, 'r+');
  try {
    const v = (Buffer.from(ip.split('.').map(Number)).readUInt32LE(0) ^ XOR_KEY) >>> 0;
    const w32 = Buffer.alloc(4);
    w32.writeUInt32LE(v);
    const w16 = Buffer.alloc(2);
    w16.writeUInt16LE(port);
    for (const o of sites.ip) fs.writeSync(fd, w32, 0, 4, o);
    for (const o of sites.port) fs.writeSync(fd, w16, 0, 2, o);
    return true;
  } finally {
    fs.closeSync(fd);
  }
}

// A T2R winmm.dll has the server address at its known sites (binary: four fixed offsets; source: the magic block); a cut-off or foreign
// file does not. { ok, why }.
/**
 * Verify that a winmm.dll is the expected mod build.
 * @param {string} file
 * @param {number} [shippedSize]
 * @returns {{ok: boolean, why?: string}}
 */
function verifyWinmm(file, shippedSize) {
  try {
    const st = fs.statSync(file);
    if (shippedSize && st.size !== shippedSize)
      return { ok: false, why: `size ${st.size}, expected ${shippedSize}` };
    const fd = fs.openSync(file, 'r');
    try {
      const { readAt, rd } = fileReaders(fd);
      try {
        readTarget(rd, addrSites(readAt, st.size));
      } catch {
        return { ok: false, why: 'not a T2R client build' };
      }
    } finally {
      fs.closeSync(fd);
    }
    return { ok: true };
  } catch (e) {
    return { ok: false, why: String(e.message) };
  }
}

module.exports = {
  XOR_KEY,
  IP_OFFSETS,
  PORT_OFFSETS,
  SRV_MAGIC,
  getDllTarget,
  setDllTarget,
  verifyWinmm,
};
