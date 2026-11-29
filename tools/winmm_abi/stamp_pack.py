"""Stamp a source-built winmm.dll with the values of its data build (winmm/src/engine/pack-file.hpp, section .t2rps).

  python tools/winmm_abi/stamp_pack.py <winmm.dll> --data <t2r-data.bin> [--part1 <part1.dat> | --size2 N] [--out <dll>]
  python tools/winmm_abi/stamp_pack.py <winmm.dll> --from-winmm <winmm.dll with a .t2rps cave> [--out <dll>]
  python tools/winmm_abi/stamp_pack.py <winmm.dll> --show

The source winmm maps t2r-maps/main/t2r-data.bin (+ t2r-maps/part1/part1.dat) at boot and accepts only the files of
its own build: payload size, payload FNV, sampled FNV, payload delta, build id and Part I size live in the
descriptor's config block (+0x60 .. +0xBF), and +0xC0 'T2PS' v1 marks the block as written. The byte-patched build
baked the same values into its cave (tools/features/pack_file.py build_section); --from-winmm copies them from such
a DLL, so a source winmm can run on an existing data build unchanged.

--data reads the t2r-data.bin header (pack_file.data_header) and computes the sampled FNV from the file
(pack_file.sampled_fnv); the full FNV in the header is checked by winmm at boot. --part1 takes the Part I size
from part1.dat (size - 16) and checks its build-id trailer.
"""
import argparse
import os
import struct
import sys

MAGIC, VERSION = 0x44533150, 2            # 'P1SD' v2
STAMP_MAGIC, STAMP_VERSION = 0x53503254, 1  # 'T2PS'
DATA_MAGIC, HDR = 0x44523254, 0x10000
OFF_CFG_SIZE2, OFF_CFG_ID, OFF_CFG_SIZE1, OFF_STAMP = 0x60, 0x68, 0xA0, 0xC0
SAMPLE, SAMPLE_STEP = 4096, 0x4000000
M64 = (1 << 64) - 1


def section(dll, name=b".t2rps"):
    """-> (file offset, raw size) of section `name`"""
    pe = struct.unpack_from("<I", dll, 0x3C)[0]
    if dll[pe:pe + 4] != b"PE\0\0":
        raise SystemExit("not a PE image")
    nsec = struct.unpack_from("<H", dll, pe + 6)[0]
    optsz = struct.unpack_from("<H", dll, pe + 20)[0]
    tab = pe + 24 + optsz
    for i in range(nsec):
        b = tab + 40 * i
        if bytes(dll[b:b + 8]).rstrip(b"\0") == name:
            vs, va, rs, rp = struct.unpack_from("<IIII", dll, b + 8)
            return rp, rs
    raise SystemExit(f"no {name.decode()} section")


def read_cfg(dll):
    off, rs = section(dll)
    magic, ver = struct.unpack_from("<II", dll, off)
    if (magic, ver) != (MAGIC, VERSION):
        raise SystemExit(f".t2rps descriptor {magic:#x} v{ver}, expected 'P1SD' v2")
    size2 = struct.unpack_from("<Q", dll, off + OFF_CFG_SIZE2)[0]
    bid = bytes(dll[off + OFF_CFG_ID:off + OFF_CFG_ID + 16])
    size1, fnv, delta, sfnv = struct.unpack_from("<QQQQ", dll, off + OFF_CFG_SIZE1)
    stamped = rs >= OFF_STAMP + 8 and struct.unpack_from("<II", dll, off + OFF_STAMP) == (STAMP_MAGIC, STAMP_VERSION)
    return {"size1": size1, "fnv": fnv, "delta": delta, "sfnv": sfnv, "size2": size2, "build_id": bid, "stamped": stamped}


def fnv_qwords(h, buf):
    for (v,) in struct.iter_unpack("<Q", buf):
        h = ((h ^ v) * 0x100000001B3) & M64
    return h


def sampled_fnv_file(f, payload_off, size1):
    """pack_file.sampled_fnv over the payload as it sits in the file (reads 4 KiB per 64 MiB only)"""
    h = 0xCBF29CE484222325
    for o in list(range(0, size1 - SAMPLE + 1, SAMPLE_STEP)) + [size1 - SAMPLE]:
        f.seek(payload_off + o)
        h = fnv_qwords(h, f.read(SAMPLE))
    return h


def cfg_from_data(path, part1=None, size2=None):
    with open(path, "rb") as f:
        head = f.read(0x38)
        magic, ver, size1, fnv = struct.unpack_from("<IIQQ", head, 0)
        if (magic, ver) != (DATA_MAGIC, 1):
            raise SystemExit(f"{path}: not a t2r-data.bin v1 ({magic:#x} v{ver})")
        bid = head[0x18:0x28]
        hdr, delta = struct.unpack_from("<QQ", head, 0x28)
        if hdr != HDR:
            raise SystemExit(f"{path}: header size {hdr:#x}")
        n = os.path.getsize(path)
        if n != HDR + delta + size1 + 16:
            raise SystemExit(f"{path}: size {n} != header + delta + payload + 16")
        f.seek(n - 16)
        if f.read(16) != bid:
            raise SystemExit(f"{path}: build-id trailer differs from the header")
        sfnv = sampled_fnv_file(f, HDR + delta, size1)
    if part1:
        n2 = os.path.getsize(part1)
        with open(part1, "rb") as f:
            f.seek(n2 - 16)
            if f.read(16) != bid:
                raise SystemExit(f"{part1}: build-id trailer is not {bid.hex()} (another data build)")
        size2 = n2 - 16
    return {"size1": size1, "fnv": fnv, "delta": delta, "sfnv": sfnv, "size2": size2 or 0, "build_id": bid}


def stamp(dll, cfg):
    d = bytearray(dll)
    off, rs = section(d)
    if rs < OFF_STAMP + 8:
        raise SystemExit(".t2rps too small for the stamp (a byte-patched winmm? stamp only source builds)")
    read_cfg(d)                                    # descriptor magic / version
    if (cfg["delta"] + cfg["size1"]) % 0x10000 and cfg["size2"]:
        raise SystemExit("Part I view would not start on a 64 KiB boundary (delta + size1)")
    struct.pack_into("<Q", d, off + OFF_CFG_SIZE2, cfg["size2"])
    d[off + OFF_CFG_ID:off + OFF_CFG_ID + 16] = cfg["build_id"]
    struct.pack_into("<QQQQ", d, off + OFF_CFG_SIZE1, cfg["size1"], cfg["fnv"], cfg["delta"], cfg["sfnv"])
    struct.pack_into("<II", d, off + OFF_STAMP, STAMP_MAGIC, STAMP_VERSION)
    return bytes(d)


def show(cfg):
    return (f"payload {cfg['size1']} bytes, fnv {cfg['fnv']:#018x}, sampled {cfg['sfnv']:#018x}, delta {cfg['delta']}, "
            f"Part I {cfg['size2']} bytes, build id {cfg['build_id'].hex()}")


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("dll")
    g = ap.add_mutually_exclusive_group(required=True)
    g.add_argument("--data")
    g.add_argument("--from-winmm")
    g.add_argument("--show", action="store_true")
    ap.add_argument("--part1")
    ap.add_argument("--size2", type=int)
    ap.add_argument("--out")
    a = ap.parse_args()
    dll = open(a.dll, "rb").read()
    if a.show:
        c = read_cfg(dll)
        print(("stamped: " if c["stamped"] else "NOT stamped: ") + show(c))
        return 0
    cfg = cfg_from_data(a.data, a.part1, a.size2) if a.data else read_cfg(open(a.from_winmm, "rb").read())
    out = stamp(dll, cfg)
    with open(a.out or a.dll, "wb") as f:
        f.write(out)
    print(f"{a.out or a.dll}: stamped {show(cfg)}")
    return 0


if __name__ == "__main__":
    sys.exit(main())
