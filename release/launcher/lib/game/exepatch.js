/**
 * @file Byte patches that turn the shipped winmm.dll / t2r-ext.dll (made for tlou-ii.exe) into the pair for tlou-ii-l.exe.
 *
 * tlou-ii-l.exe is the same game built without AVX2 (Steam ships both and starts -l on a CPU without AVX2). Every function and global
 * sits at another address there, so the mod needs a second address set. The release makes it with tools/ext/exe_l_build.py (ext) and
 * tools/features/winmm_exe_l.py (winmm); both keep the file layout, so the -l file differs from the shipped one only in a few hundred
 * KB of address bytes. The client ships those bytes as t2r-exe-l/<file>.patch instead of a second 200 MB ext.
 *
 * Format T2RXP001 (little endian):
 *   [8] magic [u64] file size [u32] run count then per run: [u64] offset [u32] length [length] old bytes [length] new bytes
 * A run applies only where the file holds its old bytes (or already the new ones: applying twice is a no-op). Any other byte = the file
 * is not the one the patch was made from: nothing is written. The bytes outside the runs (the server address the launcher writes into
 * winmm.dll, for example) are never touched.
 */
'use strict';

const fs = require('fs');

const MAGIC = 'T2RXP001';

/**
 * Parse a patch file.
 * @param {Buffer} buf
 * @returns {{size: number, runs: Array<{off: number, old: Buffer, neu: Buffer}>}}
 */
function parsePatch(buf) {
  if (buf.length < 20 || buf.toString('latin1', 0, 8) !== MAGIC) throw new Error('not a T2RXP001 patch');
  const size = Number(buf.readBigUInt64LE(8));
  const n = buf.readUInt32LE(16);
  const runs = [];
  let p = 20;
  for (let i = 0; i < n; i++) {
    if (p + 12 > buf.length) throw new Error('patch is cut off');
    const off = Number(buf.readBigUInt64LE(p));
    const len = buf.readUInt32LE(p + 8);
    p += 12;
    if (p + 2 * len > buf.length || off + len > size) throw new Error('patch is cut off');
    runs.push({ off, old: buf.subarray(p, p + len), neu: buf.subarray(p + len, p + 2 * len) });
    p += 2 * len;
  }
  if (p !== buf.length) throw new Error('patch has trailing bytes');
  return { size, runs };
}

/**
 * Apply a patch to a file in place (written to file.tmp, then renamed over it).
 * @param {string} file
 * @param {string} patchFile
 * @returns {{state: 'patched'|'already'|'mismatch', why?: string}}
 */
function applyPatch(file, patchFile) {
  const { size, runs } = parsePatch(fs.readFileSync(patchFile));
  const data = fs.readFileSync(file);
  if (data.length !== size) return { state: 'mismatch', why: `size ${data.length}, the patch is for ${size}` };
  let todo = 0;
  for (const r of runs) {
    const cur = data.subarray(r.off, r.off + r.old.length);
    if (cur.equals(r.neu)) continue;
    if (!cur.equals(r.old)) return { state: 'mismatch', why: `other bytes at 0x${r.off.toString(16)}` };
    todo++;
  }
  if (!todo) return { state: 'already' };
  for (const r of runs) r.neu.copy(data, r.off);
  const tmp = file + '.tmp';
  fs.writeFileSync(tmp, data);
  fs.renameSync(tmp, file);
  return { state: 'patched' };
}

/**
 * Make a patch from two files of the same size (release pipeline and tests). Runs closer than `gap` bytes are merged.
 * @param {Buffer} a the shipped file
 * @param {Buffer} b the file for tlou-ii-l.exe
 * @param {number} [gap]
 * @returns {Buffer}
 */
function makePatch(a, b, gap = 16) {
  if (a.length !== b.length) throw new Error(`files differ in size (${a.length} / ${b.length}): ship the second file whole`);
  const runs = [];
  let s = -1,
    e = -1;
  for (let i = 0; i < a.length; i++) {
    if (a[i] === b[i]) continue;
    if (s >= 0 && i - e <= gap) e = i;
    else {
      if (s >= 0) runs.push([s, e + 1]);
      s = e = i;
    }
  }
  if (s >= 0) runs.push([s, e + 1]);
  const parts = [];
  const head = Buffer.alloc(20);
  head.write(MAGIC, 0, 'latin1');
  head.writeBigUInt64LE(BigInt(a.length), 8);
  head.writeUInt32LE(runs.length, 16);
  parts.push(head);
  for (const [x, y] of runs) {
    const h = Buffer.alloc(12);
    h.writeBigUInt64LE(BigInt(x), 0);
    h.writeUInt32LE(y - x, 8);
    parts.push(h, a.subarray(x, y), b.subarray(x, y));
  }
  return Buffer.concat(parts);
}

module.exports = { MAGIC, parsePatch, applyPatch, makePatch };
