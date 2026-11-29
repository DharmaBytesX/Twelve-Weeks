use std::collections::{HashMap, VecDeque};
use std::fs::{self, File, OpenOptions};
use std::io::{self, BufRead, BufReader, Read, Seek, SeekFrom, Write};
use std::path::{Path, PathBuf};
use std::sync::atomic::{AtomicUsize, Ordering};
use std::sync::{Arc, Condvar, Mutex};

use crate::archive::{game_archive, valid_archive_name, Dsar, Psarc, TocEntry};
use crate::format::*;
use crate::moddata::ModData;
use crate::util::*;

const GROUP: usize = 64;
const THREADS_MAX: usize = 64;
const BUDGET: u64 = 512 << 20;
const STREAM_MAX: u64 = 256 << 20;
const INDEX_MAX: u64 = 16 << 20;
const XZ_HEAD: [u8; 6] = [0xFD, b'7', b'z', b'X', b'Z', 0];
const GAME_VERSION: &str = "Your game version differs from the one this update was made for (The Last of Us Part II Remastered v1.6.10721, Steam). Verify the game files in Steam and try again.";

pub struct Progress {
    total: u64,
    done: u64,
    last: i64,
}

impl Progress {
    pub fn new() -> Progress {
        Progress { total: 0, done: 0, last: -1 }
    }

    fn add(&mut self, n: u64) {
        self.done += n;
        if self.total == 0 {
            return;
        }
        let d = self.done.min(self.total);
        let pct = (d * 100 / self.total) as i64;
        if pct != self.last {
            self.last = pct;
            println!("t2r-slim: progress {} {}", d, self.total);
            let _ = io::stdout().flush();
        }
    }
}

struct TmpGuard(Option<PathBuf>);

impl Drop for TmpGuard {
    fn drop(&mut self) {
        if let Some(p) = self.0.take() {
            let _ = fs::remove_file(p);
        }
    }
}

pub struct Slim {
    pub f: File,
    pub size: u64,
    pub head: Head,
    pub recs: Vec<Rec>,
    pub chunks: Vec<Chunk>,
    pub lits: Vec<Lit>,
}

fn table(f: &File, at: &mut u64, n: usize, each: usize, file_size: u64, what: &str) -> Res<Vec<u8>> {
    let len = (n as u64).checked_mul(each as u64).filter(|l| at.checked_add(*l).map_or(false, |e| e <= file_size));
    let len = match len {
        Some(l) => l as usize,
        None => return fail(EXIT_IO, format!("the slim data file is truncated ({})", what)),
    };
    let mut b = vec![0u8; len];
    read_at(f, *at, &mut b)?;
    *at += len as u64;
    Ok(b)
}

impl Slim {
    pub fn open(path: &Path) -> Res<Slim> {
        let f = io_ctx(File::open(path), || format!("cannot open {}", path.display()))?;
        let size = f.metadata()?.len();
        let mut hb = vec![0u8; HEAD_SIZE];
        if size < HEAD_SIZE as u64 {
            return fail(EXIT_IO, format!("{} is not a slim data file", path.display()));
        }
        read_at(&f, 0, &mut hb)?;
        let head = Head::from_bytes(&hb)?;
        if head.nrec > 1 << 24 || head.nchunks > 1 << 26 || head.nlit > 1 << 24 {
            return fail(EXIT_IO, "the slim data file is damaged (table sizes)");
        }
        let mut at = HEAD_SIZE as u64;
        let rb = table(&f, &mut at, head.nrec as usize, REC_SIZE, size, "records")?;
        let cb = table(&f, &mut at, head.nchunks as usize, CHUNK_SIZE, size, "chunks")?;
        let lb = table(&f, &mut at, head.nlit as usize, LIT_SIZE, size, "literals")?;
        let s = Slim {
            recs: rb.chunks_exact(REC_SIZE).map(Rec::from_bytes).collect(),
            chunks: cb.chunks_exact(CHUNK_SIZE).map(Chunk::from_bytes).collect(),
            lits: lb.chunks_exact(LIT_SIZE).map(Lit::from_bytes).collect(),
            f,
            size,
            head,
        };
        s.validate()?;
        Ok(s)
    }

    fn validate(&self) -> Res<()> {
        let h = &self.head;
        let bad = |m: String| fail::<()>(EXIT_IO, format!("the slim data file is damaged: {}", m));
        if h.blob_off % 8 != 0 || h.blob_off > h.out_size || h.blob_size > h.out_size - h.blob_off {
            return bad("archive placement".into());
        }
        let in_file = |off: u64, len: u64| off.checked_add(len).map_or(false, |e| e <= self.size);
        if h.pack_len > 0 && !in_file(h.pack_off, h.pack_len) {
            return bad("pack stream outside the file".into());
        }
        for (i, c) in self.chunks.iter().enumerate() {
            if c.usz as usize > DSAR_CHUNK || c.payload_off.checked_add(c.csz as u64).map_or(true, |e| e > h.blob_size) {
                return bad(format!("chunk {}", i));
            }
        }
        for (i, l) in self.lits.iter().enumerate() {
            if l.out_off.checked_add(l.len).map_or(true, |e| e > h.out_size) || !in_file(l.dat_off, l.len) {
                return bad(format!("literal range {}", i));
            }
        }
        let mut pack_pos = 0u64;
        for (i, r) in self.recs.iter().enumerate() {
            if r.chunk0 as u64 + r.nchunks as u64 > self.chunks.len() as u64 {
                return bad(format!("record {} chunk range", i));
            }
            let usz: u64 = self.chunks[r.chunk0 as usize..(r.chunk0 + r.nchunks) as usize].iter().map(|c| c.usz as u64).sum();
            if usz != r.usz {
                return bad(format!("record {} size", i));
            }
            match r.kind {
                KIND_GAME => {
                    if !valid_archive_name(&r.arch) || (r.delta_len > 0 && !in_file(r.delta_off, r.delta_len)) {
                        return bad(format!("record {}", i));
                    }
                }
                KIND_PACK => {
                    if r.pack_pos != pack_pos {
                        return bad(format!("record {} pack order", i));
                    }
                    pack_pos += r.usz;
                }
                _ => return bad(format!("record {} kind", i)),
            }
        }
        if pack_pos != h.pack_usz || (h.pack_len == 0) != (pack_pos == 0) {
            return bad("pack stream size".into());
        }
        Ok(())
    }
}

fn threads() -> usize {
    let n = std::env::var("T2R_SLIM_THREADS").ok().and_then(|v| v.parse().ok()).unwrap_or_else(|| std::thread::available_parallelism().map(|n| n.get()).unwrap_or(4));
    n.clamp(1, THREADS_MAX)
}

pub fn write_chunks(out: &File, head: &Head, rec: &Rec, chunks: &[Chunk], res: &[u8]) -> Res<()> {
    let cks = &chunks[rec.chunk0 as usize..(rec.chunk0 + rec.nchunks) as usize];
    let ks_end = head.blob_size & !7;
    let nt = threads();
    for (g, group) in cks.chunks(GROUP).enumerate() {
        let base = g * GROUP;
        let next = AtomicUsize::new(0);
        let done: Vec<(usize, Option<Vec<u8>>)> = std::thread::scope(|s| {
            let hs: Vec<_> = (0..nt.min(group.len()))
                .map(|_| {
                    s.spawn(|| {
                        let mut mine = Vec::new();
                        loop {
                            let i = next.fetch_add(1, Ordering::Relaxed);
                            if i >= group.len() {
                                break mine;
                            }
                            let a = (base + i) * DSAR_CHUNK;
                            let b = a + group[i].usz as usize;
                            mine.push((i, if b <= res.len() { lz4_compress_chunk(&res[a..b]) } else { None }));
                        }
                    })
                })
                .collect();
            hs.into_iter().flat_map(|h| h.join().unwrap_or_default()).collect()
        });
        let mut outs: Vec<Option<Vec<u8>>> = vec![None; group.len()];
        for (i, r) in done {
            outs[i] = r;
        }
        for (i, o) in outs.into_iter().enumerate() {
            let c = group[i];
            let mut buf = match o {
                Some(b) => b,
                None => return fail(EXIT_INTERNAL, format!("{}: chunk {} could not be compressed", rec.path, base + i)),
            };
            if buf.len() != c.csz as usize {
                return fail(EXIT_INTERNAL, format!("{}: compressed size of chunk {} is {}, expected {} (lz4 differs from the build's)", rec.path, base + i, buf.len(), c.csz));
            }
            xor_keystream(&mut buf, c.payload_off, ks_end);
            io_ctx(write_at(out, head.blob_off + c.payload_off, &buf), || "writing the output failed (disk full?)".into())?;
        }
    }
    Ok(())
}

fn zstd_patch_apply(base: &[u8], delta: &[u8], usz: usize) -> Option<Vec<u8>> {
    let mut d = zstd_safe::DCtx::create();
    d.set_parameter(zstd_safe::DParameter::WindowLogMax(31)).ok()?;
    d.ref_prefix(base).ok()?;
    let mut out: Vec<u8> = Vec::with_capacity(usz);
    match d.decompress(&mut out, delta) {
        Ok(n) if n == usz && out.len() == usz => Some(out),
        _ => None,
    }
}

struct XzStream {
    off: u64,
    len: u64,
    usz: u64,
}

fn crc32(b: &[u8]) -> u32 {
    let mut c = flate2::Crc::new();
    c.update(b);
    c.sum()
}

fn vli(b: &[u8], at: &mut usize) -> Option<u64> {
    let mut v = 0u64;
    for i in 0..9 {
        let x = *b.get(*at)?;
        *at += 1;
        v |= ((x & 0x7F) as u64) << (7 * i);
        if x & 0x80 == 0 {
            return if x == 0 && i > 0 { None } else { Some(v) };
        }
    }
    None
}

fn xz_streams(f: &File, start: u64, len: u64) -> Option<Vec<XzStream>> {
    let mut out = Vec::new();
    let mut end = start.checked_add(len)?;
    while end > start {
        let room = end - start;
        if room < 32 {
            return None;
        }
        let mut foot = [0u8; 12];
        read_at(f, end - 12, &mut foot).ok()?;
        if &foot[10..] != b"YZ" || le32(&foot, 0) != crc32(&foot[4..10]) {
            return None;
        }
        let isz = (le32(&foot, 4) as u64 + 1) * 4;
        if isz > INDEX_MAX || isz > room - 24 {
            return None;
        }
        let mut idx = vec![0u8; isz as usize];
        read_at(f, end - 12 - isz, &mut idx).ok()?;
        let body = idx.len() - 4;
        if idx[0] != 0 || le32(&idx, body) != crc32(&idx[..body]) {
            return None;
        }
        let mut at = 1usize;
        let n = vli(&idx[..body], &mut at)?;
        let (mut blocks, mut usz) = (0u64, 0u64);
        for _ in 0..n {
            let unpadded = vli(&idx[..body], &mut at)?;
            let plain = vli(&idx[..body], &mut at)?;
            blocks = blocks.checked_add(unpadded.checked_add(3)? & !3)?;
            usz = usz.checked_add(plain)?;
        }
        if body - at > 3 || idx[at..body].iter().any(|&x| x != 0) {
            return None;
        }
        let total = blocks.checked_add(isz + 24)?;
        if total > room {
            return None;
        }
        let off = end - total;
        let mut head = [0u8; 12];
        read_at(f, off, &mut head).ok()?;
        if head[..6] != XZ_HEAD || head[6..8] != foot[8..10] || le32(&head, 8) != crc32(&head[6..8]) {
            return None;
        }
        out.push(XzStream { off, len: total, usz });
        end = off;
    }
    out.reverse();
    Some(out)
}

enum Item {
    Game(usize),
    Pack { off: u64, len: u64, usz: u64, recs: Vec<usize> },
}

fn pack_items(s: &Slim) -> Option<Vec<Item>> {
    let streams = xz_streams(&s.f, s.head.pack_off, s.head.pack_len)?;
    let pack: Vec<usize> = (0..s.recs.len()).filter(|&i| s.recs[i].kind == KIND_PACK).collect();
    let mut items = Vec::with_capacity(streams.len());
    let mut k = 0usize;
    for x in &streams {
        if x.usz > STREAM_MAX {
            return None;
        }
        let (a, mut acc) = (k, 0u64);
        while k < pack.len() && acc < x.usz {
            acc += s.recs[pack[k]].usz;
            k += 1;
        }
        if acc != x.usz {
            return None;
        }
        items.push(Item::Pack { off: x.off, len: x.len, usz: x.usz, recs: pack[a..k].to_vec() });
    }
    if let Some(Item::Pack { recs, .. }) = items.last_mut() {
        while k < pack.len() && s.recs[pack[k]].usz == 0 {
            recs.push(pack[k]);
            k += 1;
        }
    }
    if k == pack.len() {
        Some(items)
    } else {
        None
    }
}

struct Old {
    md: ModData,
    toc: HashMap<[u8; 16], TocEntry>,
}

impl Old {
    fn open(path: &Path) -> Option<Old> {
        let md = ModData::open(path).ok()?;
        let toc = Psarc::open(ModData::open(path).ok()?, "t2r-data.bin").ok()?.toc;
        Some(Old { md, toc })
    }

    fn chunks(&self, s: &Slim, r: &Rec) -> Option<usize> {
        let e = self.toc.get(&r.md5)?;
        let n = r.nchunks as usize;
        if e.size != r.usz || n == 0 {
            return None;
        }
        let c0 = self.md.ustart.partition_point(|&u| u < e.off);
        if c0.checked_add(n)? > self.md.ent.len() || self.md.ustart[c0] != e.off {
            return None;
        }
        for k in 0..n {
            let (o, c) = (self.md.ent[c0 + k], s.chunks[r.chunk0 as usize + k]);
            if o.usz != c.usz || o.csz != c.csz || o.csz == o.usz || !self.md.inside(c0 + k) || (k + 1 < n && o.usz as usize != DSAR_CHUNK) {
                return None;
            }
        }
        Some(c0)
    }
}

struct Raw {
    data: Vec<u8>,
    left: AtomicUsize,
}

struct Task {
    raw: Arc<Raw>,
    rec: usize,
    chunk: usize,
    at: usize,
}

struct State {
    tasks: VecDeque<Task>,
    next: usize,
    loading: usize,
    inflight: u64,
    err: Option<Fail>,
}

struct Pool<'a> {
    s: &'a Slim,
    out: &'a File,
    game: &'a Path,
    items: &'a [Item],
    old: Option<&'a Old>,
    st: Mutex<State>,
    cv: Condvar,
    prog: Mutex<Progress>,
}

impl Pool<'_> {
    fn cost(&self, it: &Item) -> u64 {
        match it {
            Item::Game(i) => {
                let r = &self.s.recs[*i];
                if r.delta_len > 0 {
                    r.usz.saturating_add(r.base_size).saturating_add(r.delta_len)
                } else {
                    r.usz
                }
            }
            Item::Pack { len, usz, .. } => usz.saturating_add(*len),
        }
    }

    fn game_file(&self, r: &Rec, open: &mut Option<(String, Psarc<Dsar>)>) -> Res<Vec<u8>> {
        let s = self.s;
        if open.as_ref().map(|o| o.0 != r.arch).unwrap_or(true) {
            let ap = game_archive(self.game, &r.arch);
            let p = match Dsar::open(&ap).and_then(|d| Psarc::open(d, &r.arch)) {
                Ok(p) => p,
                Err(e) => return fail(EXIT_GAME, format!("cannot read the game archive {} (needed for {}): {}. {}", ap.display(), r.path, e, GAME_VERSION)),
            };
            *open = Some((r.arch.clone(), p));
        }
        let p = &mut open.as_mut().unwrap().1;
        let base = match p.file(&r.md5, &r.arch) {
            Ok(Some(b)) => b,
            Ok(None) => return fail(EXIT_GAME, format!("{}: not found in {}. {}", r.path, r.arch, GAME_VERSION)),
            Err(e) => return fail(EXIT_GAME, format!("{}: {}. {}", r.path, e, GAME_VERSION)),
        };
        if base.len() as u64 != r.base_size {
            return fail(EXIT_GAME, format!("{}: the game's file has {} bytes, expected {}. {}", r.path, base.len(), r.base_size, GAME_VERSION));
        }
        let res = if r.delta_len > 0 {
            let mut delta = vec![0u8; r.delta_len as usize];
            read_at(&s.f, r.delta_off, &mut delta)?;
            match zstd_patch_apply(&base, &delta, r.usz as usize) {
                Some(v) => v,
                None => return fail(EXIT_GAME, format!("{}: the patch does not fit the game's file. {}", r.path, GAME_VERSION)),
            }
        } else {
            base
        };
        if res.len() as u64 != r.usz || fnv(FNV_INIT, &res) != r.raw_fnv {
            return fail(EXIT_GAME, format!("{}: result hash mismatch. {}", r.path, GAME_VERSION));
        }
        Ok(res)
    }

    fn pack_group(&self, off: u64, len: u64, usz: u64, recs: &[usize]) -> Res<Vec<u8>> {
        let s = self.s;
        let what = recs.first().map_or("the pack", |&i| s.recs[i].path.as_str());
        let mut comp = vec![0u8; len as usize];
        read_at(&s.f, off, &mut comp)?;
        let mut data = vec![0u8; usz as usize];
        let mut dec = liblzma::bufread::XzDecoder::new(&comp[..]);
        if dec.read_exact(&mut data).is_err() {
            return fail(EXIT_IO, format!("{}: the pack stream is damaged or ends early (damaged download?)", what));
        }
        let mut one = [0u8; 1];
        match dec.read(&mut one) {
            Ok(0) if dec.total_in() == len => {}
            Ok(_) => return fail(EXIT_INTERNAL, "the pack stream holds more data than expected"),
            Err(_) => return fail(EXIT_IO, "the pack stream end is damaged (damaged download?)"),
        }
        let mut at = 0usize;
        for &i in recs {
            let r = &s.recs[i];
            let n = r.usz as usize;
            if fnv(FNV_INIT, &data[at..at + n]) != r.raw_fnv {
                return fail(EXIT_INTERNAL, format!("{}: unpacked data does not match its checksum (damaged download?)", r.path));
            }
            at += n;
        }
        Ok(data)
    }

    fn put(&self, c: Chunk, buf: &mut [u8]) -> Res<()> {
        let h = &self.s.head;
        xor_keystream(buf, c.payload_off, h.blob_size & !7);
        io_ctx(write_at(self.out, h.blob_off + c.payload_off, buf), || "writing the output failed (disk full?)".into())?;
        self.prog.lock().unwrap().add(c.usz as u64);
        Ok(())
    }

    fn reuse(&self, i: usize) -> Res<bool> {
        let s = self.s;
        let r = &s.recs[i];
        let (old, c0) = match self.old.and_then(|o| o.chunks(s, r).map(|c| (o, c))) {
            Some(x) => x,
            None => return Ok(false),
        };
        let mut h = FNV_INIT;
        let mut bufs = Vec::with_capacity(r.nchunks as usize);
        for k in 0..r.nchunks as usize {
            let e = old.md.ent[c0 + k];
            let buf = match old.md.dec(e.off, e.csz as usize) {
                Ok(b) => b,
                Err(_) => return Ok(false),
            };
            match lz4_decompress(&buf, e.usz as usize) {
                Some(plain) => h = fnv(h, &plain),
                None => return Ok(false),
            }
            bufs.push(buf);
        }
        if h != r.raw_fnv {
            return Ok(false);
        }
        for (k, mut buf) in bufs.into_iter().enumerate() {
            self.put(s.chunks[r.chunk0 as usize + k], &mut buf)?;
        }
        Ok(true)
    }

    fn load(&self, it: &Item, open: &mut Option<(String, Psarc<Dsar>)>) -> Res<(Vec<Task>, u64)> {
        let s = self.s;
        let one;
        let recs: &[usize] = match it {
            Item::Game(i) => {
                one = [*i];
                &one
            }
            Item::Pack { recs, .. } => recs,
        };
        let mut todo = Vec::with_capacity(recs.len());
        for &i in recs {
            todo.push(!self.reuse(i)?);
        }
        if !todo.contains(&true) {
            return Ok((Vec::new(), 0));
        }
        let data = match it {
            Item::Game(i) => self.game_file(&s.recs[*i], open)?,
            Item::Pack { off, len, usz, recs } => self.pack_group(*off, *len, *usz, recs)?,
        };
        let kept = data.len() as u64;
        let n: usize = recs.iter().zip(&todo).filter(|x| *x.1).map(|x| s.recs[*x.0].nchunks as usize).sum();
        let raw = Arc::new(Raw { data, left: AtomicUsize::new(n) });
        let mut tasks = Vec::with_capacity(n);
        let mut at = 0usize;
        for (&i, &work) in recs.iter().zip(&todo) {
            let r = &s.recs[i];
            if work {
                for chunk in 0..r.nchunks as usize {
                    tasks.push(Task { raw: raw.clone(), rec: i, chunk, at });
                }
            }
            at += r.usz as usize;
        }
        Ok((tasks, kept))
    }

    fn chunk(&self, t: &Task) -> Res<()> {
        let r = &self.s.recs[t.rec];
        let c = self.s.chunks[r.chunk0 as usize + t.chunk];
        let a = t.at + t.chunk * DSAR_CHUNK;
        let b = a + c.usz as usize;
        let packed = if b <= t.at + r.usz as usize { lz4_compress_chunk(&t.raw.data[a..b]) } else { None };
        let mut buf = match packed {
            Some(b) => b,
            None => return fail(EXIT_INTERNAL, format!("{}: chunk {} could not be compressed", r.path, t.chunk)),
        };
        if buf.len() != c.csz as usize {
            return fail(EXIT_INTERNAL, format!("{}: compressed size of chunk {} is {}, expected {} (lz4 differs from the build's)", r.path, t.chunk, buf.len(), c.csz));
        }
        self.put(c, &mut buf)
    }

    fn worker(&self) {
        let mut open: Option<(String, Psarc<Dsar>)> = None;
        let mut st = self.st.lock().unwrap();
        loop {
            if st.err.is_some() {
                break;
            }
            if let Some(t) = st.tasks.pop_front() {
                drop(st);
                let r = self.chunk(&t);
                let freed = if t.raw.left.fetch_sub(1, Ordering::AcqRel) == 1 { t.raw.data.len() as u64 } else { 0 };
                drop(t);
                st = self.st.lock().unwrap();
                st.inflight -= freed;
                if let Err(e) = r {
                    st.err.get_or_insert(e);
                }
                self.cv.notify_all();
                continue;
            }
            if st.next < self.items.len() {
                let it = &self.items[st.next];
                let cost = self.cost(it);
                if st.inflight == 0 || st.inflight.saturating_add(cost) <= BUDGET {
                    st.next += 1;
                    st.loading += 1;
                    st.inflight += cost;
                    drop(st);
                    let r = self.load(it, &mut open);
                    st = self.st.lock().unwrap();
                    st.loading -= 1;
                    match r {
                        Ok((tasks, kept)) => {
                            st.inflight -= if tasks.is_empty() { cost } else { cost - kept };
                            st.tasks.extend(tasks);
                        }
                        Err(e) => {
                            st.inflight -= cost;
                            st.err.get_or_insert(e);
                        }
                    }
                    self.cv.notify_all();
                    continue;
                }
            } else if st.loading == 0 {
                break;
            }
            st = self.cv.wait(st).unwrap();
        }
        drop(st);
        self.cv.notify_all();
    }
}

fn pack_serial(s: &Slim, out: &File, prog: &mut Progress) -> Res<u32> {
    let h = &s.head;
    let mut src = s.f.try_clone()?;
    src.seek(SeekFrom::Start(h.pack_off))?;
    let mut dec = liblzma::bufread::XzDecoder::new_multi_decoder(BufReader::with_capacity(1 << 20, src.take(h.pack_len)));   // one xz stream per pack group (make.rs pack_groups); an old single-stream pack decodes the same
    let mut n_files = 0u32;
    for r in s.recs.iter().filter(|r| r.kind == KIND_PACK) {
        let mut res = vec![0u8; r.usz as usize];
        if dec.read_exact(&mut res).is_err() {
            return fail(EXIT_IO, format!("{}: the pack stream is damaged or ends early (damaged download?)", r.path));
        }
        if fnv(FNV_INIT, &res) != r.raw_fnv {
            return fail(EXIT_INTERNAL, format!("{}: unpacked data does not match its checksum (damaged download?)", r.path));
        }
        write_chunks(out, h, r, &s.chunks, &res)?;
        prog.add(r.usz);
        n_files += 1;
    }
    let mut one = [0u8; 1];
    match dec.read(&mut one) {
        Ok(0) => {}
        Ok(_) => return fail(EXIT_INTERNAL, "the pack stream holds more data than expected"),
        Err(_) => return fail(EXIT_IO, "the pack stream end is damaged (damaged download?)"),
    }
    let rest = dec.get_mut();
    if !rest.fill_buf()?.is_empty() {
        return fail(EXIT_INTERNAL, "trailing bytes after the pack stream");
    }
    Ok(n_files)
}

pub fn rebuild(slim_path: &Path, game: &Path, out_path: &Path) -> Res<()> {
    let s = Slim::open(slim_path)?;
    let old = Old::open(out_path);
    let reused = old.is_some();
    match build(&s, game, out_path, old) {
        Err(e) if reused && e.code == EXIT_INTERNAL => {
            eprintln!("t2r-slim: rebuilding without the earlier {} ({})", out_path.display(), e.msg);
            build(&s, game, out_path, None)
        }
        r => r,
    }
}

fn build(s: &Slim, game: &Path, out_path: &Path, old: Option<Old>) -> Res<()> {
    let h = &s.head;
    let mut tmp_os = out_path.as_os_str().to_owned();
    tmp_os.push(".tmp");
    let tmp = PathBuf::from(tmp_os);
    let mut guard = TmpGuard(Some(tmp.clone()));
    let out = io_ctx(OpenOptions::new().read(true).write(true).create(true).truncate(true).open(&tmp), || format!("cannot create {} (is the game folder writable?)", tmp.display()))?;
    io_ctx(out.set_len(h.out_size), || format!("cannot create {} (disk full?)", tmp.display()))?;
    let mut prog = Progress::new();
    prog.total = s.lits.iter().map(|l| l.len).sum::<u64>() + s.recs.iter().map(|r| r.usz).sum::<u64>() + h.out_size;
    prog.add(0);

    let mut buf = vec![0u8; 1 << 20];
    for l in &s.lits {
        let mut done = 0u64;
        while done < l.len {
            let n = (l.len - done).min(buf.len() as u64) as usize;
            read_at(&s.f, l.dat_off + done, &mut buf[..n])?;
            io_ctx(write_at(&out, l.out_off + done, &buf[..n]), || "writing the output failed (disk full?)".into())?;
            done += n as u64;
            prog.add(n as u64);
        }
    }

    let mut order: Vec<usize> = (0..s.recs.len()).filter(|&i| s.recs[i].kind == KIND_GAME).collect();
    order.sort_by(|&a, &b| s.recs[a].arch.cmp(&s.recs[b].arch));
    let mut items: Vec<Item> = order.into_iter().map(Item::Game).collect();
    let grouped = if h.pack_len > 0 { pack_items(s) } else { None };
    let unpacked = grouped.as_ref().map(|g| g.iter().map(|it| if let Item::Pack { recs, .. } = it { recs.len() as u32 } else { 0 }).sum::<u32>());
    items.extend(grouped.unwrap_or_default());
    let pool = Pool {
        s,
        out: &out,
        game,
        items: &items,
        old: old.as_ref(),
        st: Mutex::new(State { tasks: VecDeque::new(), next: 0, loading: 0, inflight: 0, err: None }),
        cv: Condvar::new(),
        prog: Mutex::new(prog),
    };
    std::thread::scope(|sc| {
        for _ in 0..threads() {
            sc.spawn(|| pool.worker());
        }
    });
    let Pool { st, prog, .. } = pool;
    if let Some(e) = st.into_inner().unwrap().err {
        return Err(e);
    }
    let mut prog = prog.into_inner().unwrap();

    if h.pack_len > 0 {
        let n_files = match unpacked {
            Some(n) => n,
            None => pack_serial(s, &out, &mut prog)?,
        };
        println!("t2r-slim: unpacked {} files", n_files);
    }

    let mut hf = FNV_INIT;
    let mut hp = FNV_INIT;
    let (pa, pb) = (h.blob_off, h.blob_off + h.blob_size);
    let mut rb = vec![0u8; 1 << 22];
    let mut pos = 0u64;
    while pos < h.out_size {
        let n = (h.out_size - pos).min(rb.len() as u64) as usize;
        read_at(&out, pos, &mut rb[..n])?;
        hf = fnv(hf, &rb[..n]);
        let (a, b) = (pos.max(pa), (pos + n as u64).min(pb));
        if a < b {
            hp = fnv(hp, &rb[(a - pos) as usize..(b - pos) as usize]);
        }
        pos += n as u64;
        prog.add(n as u64);
    }
    if hp != h.blob_fnv {
        return fail(EXIT_INTERNAL, format!("the rebuilt mod archive does not match its checksum ({:016x} != {:016x})", hp, h.blob_fnv));
    }
    if hf != h.out_fnv {
        return fail(EXIT_INTERNAL, format!("the rebuilt file does not match its checksum ({:016x} != {:016x})", hf, h.out_fnv));
    }
    io_ctx(out.sync_all(), || "writing the output failed (disk full?)".into())?;
    drop(out);
    drop(old);
    io_ctx(fs::rename(&tmp, out_path), || format!("cannot replace {}. Is the game running?", out_path.display()))?;
    guard.0 = None;
    println!("t2r-slim: {} written ({} bytes), checksum ok", out_path.display(), h.out_size);
    Ok(())
}

#[cfg(test)]
mod tests {
    use super::*;

    fn xz(data: &[u8]) -> Vec<u8> {
        let mut e = liblzma::write::XzEncoder::new(Vec::new(), 1);
        e.write_all(data).unwrap();
        e.finish().unwrap()
    }

    fn scan(name: &str, bytes: &[u8], start: u64, len: u64) -> Option<Vec<(u64, u64, u64)>> {
        let p = std::env::temp_dir().join(format!("t2r-slim-test-{}-{}", std::process::id(), name));
        fs::write(&p, bytes).unwrap();
        let r = xz_streams(&File::open(&p).unwrap(), start, len);
        let _ = fs::remove_file(&p);
        r.map(|v| v.iter().map(|x| (x.off, x.len, x.usz)).collect())
    }

    #[test]
    fn xz_streams_finds_every_stream() {
        let parts: Vec<Vec<u8>> = vec![xz(&[7u8; 100_000]), xz(b""), xz(&(0..=255u8).cycle().take(3_000_001).collect::<Vec<u8>>())];
        let sizes = [100_000u64, 0, 3_000_001];
        let mut file = vec![0xAAu8; 37];
        let mut want = Vec::new();
        for (part, usz) in parts.iter().zip(sizes) {
            want.push((file.len() as u64, part.len() as u64, usz));
            file.extend_from_slice(part);
        }
        let len = file.len() as u64 - 37;
        file.extend_from_slice(&[0xBB; 5]);
        assert_eq!(scan("ok", &file, 37, len), Some(want));
        assert_eq!(scan("empty", &file, 37, 0), Some(Vec::new()));
        assert_eq!(scan("shifted", &file, 36, len), None);
        assert_eq!(scan("short", &file, 37, len - 4), None);
        let mut bad = file.clone();
        let foot = 37 + len as usize - 8;
        bad[foot] ^= 1;
        assert_eq!(scan("bad-footer", &bad, 37, len), None);
        let mut bad = file.clone();
        bad[37 + 3] ^= 1;
        assert_eq!(scan("bad-header", &bad, 37, len), None);
    }

    #[test]
    fn vli_reads_xz_integers() {
        let mut at = 0;
        assert_eq!(vli(&[0x7F], &mut at), Some(127));
        at = 0;
        assert_eq!(vli(&[0x80, 0x01], &mut at), Some(128));
        assert_eq!(at, 2);
        at = 0;
        assert_eq!(vli(&[0x80, 0x00], &mut at), None);
        at = 0;
        assert_eq!(vli(&[0x80], &mut at), None);
        at = 0;
        assert_eq!(vli(&[0xFF; 9], &mut at), None);
    }
}
