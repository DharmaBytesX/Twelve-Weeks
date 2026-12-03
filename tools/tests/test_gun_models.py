"""gun_models.h (the picked gun models): the file lines and the message survive a round trip and ignore nonsense; every model's actor is
shipped or a game actor the level loads; every card has its picture; the game code's weapon ids exist once."""
import ctypes
import os
import re
import subprocess
import sys
import tempfile

HERE = os.path.dirname(os.path.abspath(__file__))
TOOLS = os.path.dirname(HERE)
ROOT = os.path.dirname(TOOLS)
MAIN = os.environ.get("T2R_MAIN_ROOT", ".")
sys.path.insert(0, os.path.join(TOOLS, "features"))
GCC = next((p for p in (os.path.join(b, "tools", "win", "ext", "msys64", "ucrt64", "bin", "gcc.exe") for b in (ROOT, MAIN)) if os.path.exists(p)), None)

WRAP = r'''
#define CZ_API __declspec(dllexport)
#include "gun_models.h"
__declspec(dllexport) int gt_ngun(void) { return GM_NGUN; }
__declspec(dllexport) int gt_n(int g) { return GM_GUN[g].n; }
__declspec(dllexport) const char *gt_weapon(int g) { return GM_GUN[g].weapon; }
__declspec(dllexport) const char *gt_key(int g, int m) { return GM_GUN[g].m[m].key; }
__declspec(dllexport) const char *gt_actor(int g, int m) { return GM_GUN[g].m[m].actor; }
__declspec(dllexport) const char *gt_mag(int g, int m) { return GM_GUN[g].m[m].mag; }
__declspec(dllexport) int gt_msglen(void) { return GM_MSG_LEN; }
'''


def lib():
    d = tempfile.mkdtemp(prefix="gmtest")
    c, o = os.path.join(d, "w.c"), os.path.join(d, "gm.dll")
    open(c, "w").write(WRAP)
    env = dict(os.environ, PATH=os.path.dirname(GCC) + os.pathsep + os.environ.get("PATH", ""))
    subprocess.check_call([GCC, "-std=gnu2x", "-O2", "-Wall", "-Wno-unused-function", "-shared", "-static", "-I", os.path.join(TOOLS, "ext"), "-o", o, c], env=env)
    L = ctypes.CDLL(o)
    for f in ("gt_weapon", "gt_key", "gt_actor", "gt_mag"):
        getattr(L, f).restype = ctypes.c_char_p
    L.gm_table_id.restype = ctypes.c_uint16
    return L


def models(L):
    return [(L.gt_weapon(g).decode(), [(L.gt_key(g, m).decode(), L.gt_actor(g, m).decode(), L.gt_mag(g, m)) for m in range(L.gt_n(g))])
            for g in range(L.gt_ngun())]


def test_core():
    L = lib()
    n, ln = L.gt_ngun(), L.gt_msglen()
    pick = (ctypes.c_uint8 * n)()
    for g in range(n):
        pick[g] = L.gt_n(g) - 1
    buf = ctypes.create_string_buffer(4096)
    L.gm_format(pick, buf, 4096)
    back = (ctypes.c_uint8 * n)()
    for line in buf.value.decode().splitlines():
        assert L.gm_parse_line(line.encode(), back) == 1, line
    assert list(back) == list(pick)
    std = (ctypes.c_uint8 * n)()
    assert L.gm_format(std, buf, 4096) == 0, "STANDARD writes no line"
    for bad in (b"gun", b"gun nothing beretta", b"gun pistol-beretta nothing", b"gun pistol-beretta"):
        assert L.gm_parse_line(bad, back) == 0 and list(back) == list(pick)
    msg = ctypes.create_string_buffer(ln)
    assert L.gm_msg(pick, ctypes.c_uint8(7), msg) == ln
    got = (ctypes.c_uint8 * n)()
    assert L.gm_recv(msg, ln, got) and list(got) == list(pick)
    assert not L.gm_recv(msg, ln - 1, got), "a short message is ignored"
    other = ctypes.create_string_buffer(msg.raw[:1] + bytes([msg.raw[1] ^ 1]) + msg.raw[2:], ln)
    assert not L.gm_recv(other, ln, got), "another list is ignored"
    high = ctypes.create_string_buffer(msg.raw[:4] + b"\xff" * n, ln)
    L.gm_recv(high, ln, got)
    assert all(got[g] < L.gt_n(g) for g in range(n)), "a model number past the list is STANDARD"


def test_data():
    import gun_models as G
    guns = models(lib())
    assert len({w for w, _ in guns}) == len(guns)
    for w, ms in guns:
        assert ms[0][0] == "standard" and len({k for k, _, _ in ms}) == len(ms)
        for k, a, mag in ms[1:]:
            assert a in G.PAKS or (a == ms[0][1] and k == "short"), "%s %s: %s is not loaded" % (w, k, a)
            assert mag is None or mag.decode() in G.MAGS
    used = {a for _, ms in guns for _, a, _ in ms}
    assert set(G.PAKS) <= used, "loaded but on no card: %s" % sorted(set(G.PAKS) - used)
    for a, s in G.PAKS.items():
        if s.get("old"):
            assert len(a) == len(s["old"]), "%s: a renamed pak needs a name of the same length" % a


def test_cards():
    py = os.path.join(TOOLS, "models", "gun_cards.py")
    if not os.path.exists(py):
        return
    src = open(py, encoding="utf-8").read()
    have = set(re.findall(r'^    \("([^"]+)", "([^"]+)"\): ', src, re.M))
    want = {(w, k) for w, ms in models(lib()) for k, _, _ in ms}
    assert have == want, sorted(have ^ want)
    d = os.path.join(ROOT, "re", "icons", "customize", "cards")
    if [f for f in os.listdir(d) if f.startswith("czw-")] if os.path.isdir(d) else 0:
        assert not [x for x in want if not os.path.exists(os.path.join(d, "czw-%s-%s.png" % x))]


if __name__ == "__main__":
    test_core()
    test_data()
    test_cards()
    print("gun models: OK")
