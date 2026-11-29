# t2r-slim (slim mod data)

The client no longer ships `t2r-maps/main/t2r-data.bin` (about 2.2 GB, most of it the game's own files with a few changes). It ships
`t2r-maps/main/t2r-data.slim` instead, and the launcher rebuilds the exact `t2r-data.bin` in the game folder from the player's own game files.

`t2r-data.slim` (format `T2SLIM03`) holds:

- a zstd patch against the game's original for every packed file that exists at the same path in the game (identical files: no patch at all),
- the packed files the game does not have, as a run of independent xz streams, one per group of files (`make.rs` `pack_groups`: a group
  ends after a file whose path hash hits a cut once it holds 1 MiB, or at 8 MiB). Unchanged groups compress to the same bytes in the
  next build, so a content-defined patch between two slim files (`tools/update_server/make_patch.py file`, made by
  `publish_github.py --patch-base`) carries only the changed groups: a small data change is a small update. One stream for the whole
  pack (the earlier format) made every byte after the first change differ: 30 KB added 10 % into a 208 MB slice of real pack files gave a 94.8 MB patch as one stream, 0.12 MB grouped. Cost: about 137 MB more than one stream on a first download (build 198: 819 MB instead of 682 MB).
- the few bytes of `t2r-data.bin` that are not file data (header, archive directory, table of contents, `_t2r*` files),
- the chunk table: how every rebuilt file is cut, lz4-HC compressed and encrypted, exactly as the build did.

The rebuild checks every file's hash, the payload FNV and the FNV of the whole file before the result replaces anything.
Files whose data lives in the Part I side file (`part1.dat`) are not touched.

Build 197, measured: 681.8 MB instead of 2173.2 MB (patches 261.9 MB for 220 game files, xz 416.0 MB for 5395 files, 1.6 MB kept bytes);
`make` 2 minutes, rebuild 43 seconds, byte-identical.

## Rebuild speed

The rebuild runs on one pool of worker threads (all logical CPUs, at most 64; `T2R_SLIM_THREADS=N` sets the number). A worker either
loads one item (a game file with its patch, or one xz group of the pack, found by walking the stream footers from the end of the pack)
or lz4-compresses one chunk of an item that is already loaded. At most 512 MB of loaded data waits for compression at a time. A pack
that is one xz stream (the earlier format), or whose streams cannot be walked, is unpacked on one thread as before.

When the output file already exists (an update), a file whose chunks in the earlier `t2r-data.bin` have the sizes the new build
expects and unpack to the new build's hash is copied from there instead of being unpacked and compressed again. Everything else is
rebuilt as usual, the checks above run on the whole result, and a result that fails them is rebuilt once more without the earlier file.

Build 203 on 16 cores / 32 threads, files in the disk cache, every result byte-identical to the one-thread-per-file tool's:

| | before | now |
|---|---|---|
| first install, 32 threads | 47 s | 12 s |
| first install, 8 threads | 64 s | 30 s |
| first install, 4 threads | 73 s | 59 s |
| update from build 197, 32 threads | 47 s | 5 s |
| update from build 197, 8 threads | 64 s | 5 s |
| update from build 197, 4 threads | 73 s | 8 s |

## Commands

```
t2r-slim make  <t2r-data.bin> <stage folder> <game folder> <out t2r-data.slim> [--cache <dir>] [--jobs N] [--xz-threads N]
t2r-slim check <t2r-data.bin> <t2r-data.slim> <game folder>
t2r-slim       <t2r-data.slim> <game folder> <out t2r-data.bin>
```

`release/build_release.py` runs `make` and `check` and puts `slim/t2r-slim.exe` into the client (`T2R_SLIM_DATA=0` ships the full file).
The launcher runs the third form (Proton on Linux). Exit codes: 0 ok, 1 file / usage error, 2 the game files differ from the pinned version, 3 internal.

## Build

```
cargo build --release
```

lz4 is pinned to 1.9.4 (`lz4-sys = "=1.9.4"`): the rebuilt chunks must be byte-identical to the ones the build's Python lz4 (liblz4 1.9.4) wrote.
The Windows build links the C runtime statically (`.cargo/config.toml`). `cargo test` runs the unit tests; the tool also builds and passes them on Linux.
