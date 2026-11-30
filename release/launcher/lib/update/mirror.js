/**
 * @file Last-resort fallback for the big GitHub-hosted client files (slim game data, slim exe), launcher 0.1.55.
 *
 *  : some networks cannot reach github.com (certificate failure, timeout) while our own addresses answer. The update
 * manifest may carry an optional `mirror` URL per file (same scheme as every blob: /files/mirror/<sha256> on the update server, resolved like
 * `url`). The mirror is used ONLY when all of this holds:
 *  - the file has a `mirror` URL in the manifest (our own manifest also gives the sha256 and size the copy is verified against);
 *  - its normal `url` is on github.com and every GitHub attempt failed (the retries inside fetchResumable);
 *  - the failure is a network / TLS / timeout / HTTP 5xx / HTTP 403 (rate limit) error: not a cancel, not a full disk or a locked file, not a
 *    404 or a checksum mismatch;
 *  - it is not switched off (env T2R_NO_MIRROR=1, or tunables.mirror = false).
 * The server caps it too (t2r-files: daily byte budget, slots per address, 503 + Retry-After): then the player is told the mirror is busy.
 */
'use strict';

const { SPACE_CODES, LOCK_CODES, tunables } = require('./util');

const isGithubUrl = (u) => {
  try {
    return (tunables.githubHostRe || /(^|\.)github(usercontent)?\.com$/i).test(new URL(u).hostname); // githubHostRe: tests only
  } catch {
    return false;
  }
};

/**
 * Is the mirror switched on?
 * @returns {boolean}
 */
function enabled() {
  return tunables.mirror !== false && !/^(1|true|yes|on)$/i.test(String(process.env.T2R_NO_MIRROR || ''));
}

/**
 * Short reason when `err` is a failure that justifies the mirror, otherwise null.
 * @param {unknown} err the error that ended the GitHub download (it may be the explainGithub text; the raw error is on .cause)
 * @returns {string|null}
 */
function githubFailureReason(err) {
  if (!err) return null;
  const raw = err.cause && typeof err.cause === 'object' ? err.cause : err;
  const code = String(raw.code || err.code || '');
  const msg = String(raw.message || raw);
  const all = code + ' ' + msg + ' ' + String(err.message || '');
  if (/^cancelled$/i.test(msg) || /cancelled/i.test(String(err.message))) return null;
  if (SPACE_CODES.has(code) || LOCK_CODES.has(code) || code === 'EROFS' || /ENOSPC|no space left|not enough (free )?disk space/i.test(all)) return null;
  if (/UNABLE_TO_VERIFY|CERT_|SELF_SIGNED|DEPTH_ZERO|UNABLE_TO_GET_ISSUER|certificate/i.test(code + ' ' + msg)) return 'certificate error';
  const http = /HTTP (\d{3})/.exec(msg);
  if (http) {
    const n = Number(http[1]);
    if (n >= 500) return `HTTP ${n}`;
    if (n === 403) return 'HTTP 403 rate limit';
    return null; // 404 / 416 / other 4xx: a missing or changed file, not a network problem
  }
  if (/timeout|ETIMEDOUT|ECONN|ENOTFOUND|EHOSTUNREACH|ENETUNREACH|EAI_AGAIN|EPIPE|socket hang up|connection lost|stalled|aborted/i.test(code + ' ' + msg))
    return /timeout|ETIMEDOUT/i.test(code + ' ' + msg) ? 'timeout' : code || msg.slice(0, 60);
  return null;
}

/**
 * The reason to use the mirror for this file now, or null (no fallback).
 * @param {{url?: string, mirror?: string, sha256?: string, size?: number}} f manifest entry
 * @param {unknown} err failure of the GitHub download
 * @param {AbortSignal} [signal]
 * @returns {string|null}
 */
function fallbackReason(f, err, signal) {
  if (!enabled() || !f || !f.mirror || !f.url || !isGithubUrl(f.url) || isGithubUrl(f.mirror)) return null;
  if (!/^[0-9a-f]{64}$/.test(f.sha256 || '') || !Number.isFinite(f.size) || f.size <= 0) return null;
  if (signal && signal.aborted) return null;
  return githubFailureReason(err);
}

/**
 * Error for a 503 from the mirror (its caps).
 * @param {number} [retryAfter] seconds the server asked to wait (kept on the error)
 * @returns {Error}
 */
function busyError(retryAfter) {
  const e = new Error(
    'GitHub is unreachable from this network and the Twelve Weeks mirror is busy right now. Try again later; the download continues where it stopped.',
  );
  e.t2rExplained = true;
  e.t2rMirrorBusy = true;
  e.retryAfter = retryAfter > 0 ? retryAfter : 0;
  return e;
}

module.exports = { enabled, githubFailureReason, fallbackReason, busyError, isGithubUrl };
