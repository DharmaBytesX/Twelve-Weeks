"""The game's own text tables, read from the install (never copied into the repository).

  tables()      {engine code: {sid: bytes}} of every text2/<code>.common in core.psarc
  names()       {sid: id name} from text2/sid-lookup (e.g. HUD_CRAFTING_PAIN_KILLER)

Both are cached as pickles in tools/local/loc/ (outside git, like every other file taken from the game) and rebuilt when core.psarc
changes. Game folder: $T2_GAME (default C:/Games/The Last of Us Part II Remastered)."""
import os
import pickle
import struct
import sys

HERE = os.path.dirname(os.path.abspath(__file__))
TOOLS = os.path.dirname(HERE)
GAME = os.environ.get("T2_GAME", "C:/Games/The Last of Us Part II Remastered")


def _local():
    """tools/local/loc of this checkout, or of the main checkout when this is a git worktree without its own tools/local"""
    if os.environ.get("T2R_LOC_LOCAL"):
        return os.environ["T2R_LOC_LOCAL"]
    own = os.path.join(TOOLS, "local")
    if not os.path.isdir(own):
        import subprocess
        try:
            common = subprocess.run(["git", "rev-parse", "--path-format=absolute", "--git-common-dir"], cwd=HERE, capture_output=True,
                                    text=True).stdout.strip()
            main = os.path.join(os.path.dirname(common), "tools", "local")
            if common and os.path.isdir(main):
                own = main
        except OSError:
            pass
    return os.path.join(own, "loc")


LOCAL = _local()


def _core():
    return os.path.join(GAME, "build", "pc", "main", "core.psarc")


def _cached(name, build):
    os.makedirs(LOCAL, exist_ok=True)
    core = _core()
    st = os.stat(core)
    stamp = (st.st_size, int(st.st_mtime))
    p = os.path.join(LOCAL, name + ".pkl")
    if os.path.exists(p):
        try:
            d = pickle.load(open(p, "rb"))
            if d.get("stamp") == stamp:
                return d["data"]
        except Exception:
            pass
    data = build()
    pickle.dump({"stamp": stamp, "data": data}, open(p, "wb"))
    return data


def _archive():
    sys.path.insert(0, os.path.join(TOOLS, "part1"))
    import p1_archive
    return p1_archive.Psarc(_core())


def _parse_table(d):
    n = struct.unpack_from("<I", d, 0)[0]
    blob = d[4 + n * 16:]
    out = {}
    for i in range(n):
        sid, off = struct.unpack_from("<QQ", d, 4 + i * 16)
        out[sid] = blob[off:blob.index(b"\0", off)]
    return out


def tables():
    def build():
        a = _archive()
        return {n[6:-7]: _parse_table(a.get(n)) for n in a.names if n.startswith("text2/") and n.endswith(".common")}
    return _cached("common", build)


def names():
    def build():
        return {sid: t.decode("utf-8", "replace") for sid, t in _parse_table(_archive().get("text2/sid-lookup")).items()}
    return _cached("sidnames", build)


def text(tab, sid):
    t = tab.get(sid)
    return None if t is None else t.decode("utf-8", "replace")
