"""Offline replay of voice.c mic spam check (vs_push) on real audio.
Decodes to 16 kHz mono s16 via ffmpeg, 20 ms frames, same gate as vc_frame_in
(open mic: rms >= vad starts a 400 ms hang; ptt: every frame sent while key held),
same scoring every 10 s over the last 20 s (duty, dips >= 12 dB under +-25 frame max).
usage: vsharness.py file [start_s dur_s] [--scale X] [--noise RMS] [--mode open|ptt]
prints one line per check: t duty dips"""
import subprocess, sys, numpy as np

VS_N = 1000


def load(path, ss=None, dur=None):
    cmd = ['ffmpeg', '-v', 'error']
    if ss is not None:
        cmd += ['-ss', str(ss)]
    if dur is not None:
        cmd += ['-t', str(dur)]
    cmd += ['-i', path, '-vn', '-ac', '1', '-ar', '16000', '-f', 's16le', '-']
    raw = subprocess.run(cmd, capture_output=True, check=True).stdout
    return np.frombuffer(raw, dtype='<i2').astype(np.float32)


def frames(pcm, scale=1.0, noise=0.0, seed=1):
    n = len(pcm) // 320
    x = pcm[:n * 320].reshape(n, 320) * scale
    if noise > 0:
        x = x + np.random.default_rng(seed).normal(0, noise, x.shape).astype(np.float32)
    x = np.clip(x, -32768, 32767).astype(np.int16).astype(np.float64)   # the int16 mic frame
    return np.sqrt((x * x).mean(axis=1))


def gate(rms, mode='open', vad=700.0):
    if mode == 'ptt':
        return np.ones(len(rms), dtype=bool)
    sent = np.zeros(len(rms), dtype=bool)
    hang = -1
    for i, r in enumerate(rms):            # 20 ms per frame, hang 400 ms = 20 frames
        if r >= vad:
            hang = i + 20
        sent[i] = i < hang
    return sent


def score(rms, sent):
    db = np.where(rms > 1.0, 20 * np.log10(np.maximum(rms, 1e-9)), 0.0)
    db = np.clip(db, 0, 96).astype(np.uint8).astype(int)
    out = []
    for end in range(VS_N, len(rms) + 1, 500):      # check every 10 s once 20 s are in
        d = db[end - VS_N:end]; s = sent[end - VS_N:end]
        ns = int(s.sum())
        if not ns:
            out.append((end * 0.02, 0.0, 0.0)); continue
        m = np.where(s, d, 0)
        # ring buffer wraps in C (window = circular over the 20 s); emulate with wrap padding
        mp = np.concatenate([m[-25:], m, m[:25]])
        from numpy.lib.stride_tricks import sliding_window_view
        mx = sliding_window_view(mp, 51).max(axis=1)
        dips = int(((d + 12 <= mx) & s).sum())
        out.append((end * 0.02, ns / VS_N, dips / ns))
    return out


if __name__ == '__main__':
    a = sys.argv[1:]
    opt = {'--scale': 1.0, '--noise': 0.0, '--mode': 'open', '--vad': 700.0}
    pos = []
    i = 0
    while i < len(a):
        if a[i] in opt:
            opt[a[i]] = type(opt[a[i]])(a[i + 1]); i += 2
        else:
            pos.append(a[i]); i += 1
    ss = float(pos[1]) if len(pos) > 1 else None
    du = float(pos[2]) if len(pos) > 2 else None
    pcm = load(pos[0], ss, du)
    r = frames(pcm, opt['--scale'], opt['--noise'])
    s = gate(r, opt['--mode'], opt['--vad'])
    print('# %s  frames %d  median rms %.0f  sent %.2f' % (pos[0], len(r), float(np.median(r)), s.mean()))
    for t, du_, dp in score(r, s):
        print('%7.0f  duty %.2f  dips %.3f' % (t, du_, dp))
