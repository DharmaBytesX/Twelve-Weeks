using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;

namespace TLOUSceneEditor.Core;

/// <summary>ranged reads out of the game's DSAR-wrapped PSARC archives (build/pc/main/*.psarc) without extracting whole files
/// (a texture dict is 1-2 GB; ndarc.dll can only extract a file completely). Port of tools/dsar_list.py + tools/models/texdict.py:
/// outer DSAR = LZ4 block chunks, inner PSARC = zlib blocks of bsize (65536) listed in the TOC block-size table.</summary>
public sealed class GameArchive : IDisposable
{
	private readonly FileStream _f;
	private readonly long[] _cOff;
	private readonly int[] _uSize;
	private readonly int[] _cSize;
	private readonly long[] _uStart;
	private readonly Dictionary<int, byte[]> _cache = new Dictionary<int, byte[]>();
	private readonly ushort[] _bsizes;
	private readonly int _bsize;

	/// <summary>path -> (first block index, uncompressed size, PSARC offset).</summary>
	public readonly Dictionary<string, (int Block, long Size, long Offset)> Files = new Dictionary<string, (int, long, long)>(StringComparer.OrdinalIgnoreCase);

	public string Path { get; }

	public GameArchive(string path)
	{
		Path = path;
		_f = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 1 << 16);
		byte[] h = new byte[0x28];
		_f.ReadExactly(h);
		if (Encoding.ASCII.GetString(h, 0, 4) != "DSAR")
		{
			throw new InvalidDataException("not a DSAR archive: " + path);
		}
		int n = BitConverter.ToInt32(h, 8);
		byte[] e = new byte[n * 0x20];
		_f.Position = 0x28;
		_f.ReadExactly(e);
		_cOff = new long[n];
		_uSize = new int[n];
		_cSize = new int[n];
		_uStart = new long[n];
		long u = 0;
		for (int i = 0; i < n; i++)
		{
			_cOff[i] = BitConverter.ToInt64(e, i * 0x20);
			_uSize[i] = BitConverter.ToInt32(e, i * 0x20 + 8);
			_cSize[i] = BitConverter.ToInt32(e, i * 0x20 + 12);
			_uStart[i] = u;
			u += _uSize[i];
		}
		byte[] ph = Read(0, 32);
		if (Encoding.ASCII.GetString(ph, 0, 4) != "PSAR")
		{
			throw new InvalidDataException("not a PSARC inside: " + path);
		}
		int tocLen = BinaryPrimitives.ReadInt32BigEndian(ph.AsSpan(12));
		int count = BinaryPrimitives.ReadInt32BigEndian(ph.AsSpan(20));
		_bsize = BinaryPrimitives.ReadInt32BigEndian(ph.AsSpan(24));
		byte[] toc = Read(0, tocLen);
		int bt = 32 + count * 30;
		_bsizes = new ushort[(tocLen - bt) / 2];
		for (int i = 0; i < _bsizes.Length; i++)
		{
			_bsizes[i] = BinaryPrimitives.ReadUInt16BigEndian(toc.AsSpan(bt + 2 * i));
		}
		(int, long, long) Ent(int i)
		{
			int o = 32 + i * 30;
			int bi = BinaryPrimitives.ReadInt32BigEndian(toc.AsSpan(o + 16));
			long usz = ((long)toc[o + 20] << 32) | BinaryPrimitives.ReadUInt32BigEndian(toc.AsSpan(o + 21));
			long off = ((long)toc[o + 25] << 32) | BinaryPrimitives.ReadUInt32BigEndian(toc.AsSpan(o + 26));
			return (bi, usz, off);
		}
		var man = Ent(0);
		byte[] manifest = ReadEntry(man.Item1, man.Item2, man.Item3, 0, (int)man.Item2);
		Dictionary<string, string> byMd5 = new Dictionary<string, string>();
		foreach (string p in Encoding.UTF8.GetString(manifest).Split('\0', '\n'))
		{
			if (p.Length > 0)
			{
				byMd5[Convert.ToHexString(MD5.HashData(Encoding.UTF8.GetBytes(p)))] = p;
			}
		}
		for (int i = 1; i < count; i++)
		{
			string md5 = Convert.ToHexString(toc, 32 + i * 30, 16);
			if (byMd5.TryGetValue(md5, out string? p))
			{
				Files[p] = Ent(i);
			}
		}
	}

	private byte[] Chunk(int i)
	{
		if (_cache.TryGetValue(i, out byte[]? c))
		{
			return c;
		}
		if (_cache.Count > 48)
		{
			_cache.Clear();
		}
		byte[] u = new byte[_uSize[i]];
		if (_cSize[i] != 0)
		{
			byte[] blk = new byte[_cSize[i]];
			_f.Position = _cOff[i];
			_f.ReadExactly(blk);
			if (_cSize[i] == _uSize[i])
			{
				u = blk;
			}
			else
			{
				Lz4Block(blk, u);
			}
		}
		_cache[i] = u;
		return u;
	}

	/// <summary>Bytes of the PSARC stream (DSAR uncompressed space).</summary>
	private byte[] Read(long pos, int n)
	{
		byte[] outb = new byte[n];
		int i = Array.BinarySearch(_uStart, pos);
		if (i < 0)
		{
			i = ~i - 1;
		}
		int got = 0;
		while (got < n && i < _uStart.Length)
		{
			byte[] c = Chunk(i);
			int a = (int)(pos + got - _uStart[i]);
			int k = Math.Min(c.Length - a, n - got);
			Buffer.BlockCopy(c, a, outb, got, k);
			got += k;
			i++;
		}
		return outb;
	}

	private byte[] ReadEntry(int bi0, long usz, long off, long pos, int n)
	{
		long k = pos / _bsize;
		long coff = off;
		for (long j = 0; j < k; j++)
		{
			int s = _bsizes[bi0 + j];
			coff += s == 0 ? _bsize : s;
		}
		MemoryStream ms = new MemoryStream(n + _bsize);
		long bi = k;
		long need = pos - k * _bsize + n;
		while (ms.Length < need)
		{
			int s = _bsizes[bi0 + bi];
			int cs = s == 0 ? _bsize : s;
			byte[] blk = Read(coff, cs);
			long want = Math.Min(_bsize, usz - bi * _bsize);
			if (cs == want)
			{
				ms.Write(blk, 0, cs);
			}
			else
			{
				using ZLibStream z = new ZLibStream(new MemoryStream(blk), CompressionMode.Decompress);
				z.CopyTo(ms);
			}
			coff += cs;
			bi++;
		}
		byte[] all = ms.GetBuffer();
		byte[] r = new byte[n];
		Buffer.BlockCopy(all, (int)(pos - k * _bsize), r, 0, n);
		return r;
	}

	/// <summary>n bytes at pos of one file inside the archive.</summary>
	public byte[] ReadFile(string path, long pos, int n)
	{
		var e = Files[path];
		return ReadEntry(e.Block, e.Size, e.Offset, pos, n);
	}

	private static void Lz4Block(byte[] src, byte[] dst)
	{
		int si = 0, di = 0;
		while (si < src.Length)
		{
			int token = src[si++];
			int lit = token >> 4;
			if (lit == 15)
			{
				int b;
				do { b = src[si++]; lit += b; } while (b == 255);
			}
			Buffer.BlockCopy(src, si, dst, di, lit);
			si += lit;
			di += lit;
			if (si >= src.Length)
			{
				break;
			}
			int offset = src[si] | (src[si + 1] << 8);
			si += 2;
			int ml = token & 15;
			if (ml == 15)
			{
				int b;
				do { b = src[si++]; ml += b; } while (b == 255);
			}
			ml += 4;
			int from = di - offset;
			for (int k = 0; k < ml; k++)
			{
				dst[di + k] = dst[from + k];
			}
			di += ml;
		}
	}

	public void Dispose()
	{
		_f.Dispose();
	}
}

/// <summary>the game's texture dictionaries (texturedict3/*.pak in every build/pc/main/*.psarc): a level pak's VRAM_DESC holds only a
/// 64x64 / 128x64 stub, the real texture lives in a dict under the same 64-bit hash. Index = every dict's descriptor region (headers only,
/// ~0.6 MB per dict), cached next to the exe in levelcache/texdict-index.v1.bin.</summary>
public static class TextureDictionary
{
	public sealed record Entry(string Archive, string Dict, uint Format, int Mips, int Width, int Height, long Offset, int Size);

	private static Dictionary<ulong, Entry>? _index;
	private static readonly object _lock = new object();
	private static readonly Dictionary<string, GameArchive> _open = new Dictionary<string, GameArchive>(StringComparer.OrdinalIgnoreCase);

	public static string? GameMainDir;

	public static int Count => _index?.Count ?? 0;

	private static string CachePath => System.IO.Path.Combine(AppContext.BaseDirectory, "levelcache", "texdict-index.v1.bin");

	/// <summary>Builds (or loads) the index. Slow the first time (lists every psarc TOC + reads ~60 dict headers), then a cache file.</summary>
	public static bool EnsureIndex()
	{
		lock (_lock)
		{
			if (_index != null)
			{
				return _index.Count > 0;
			}
			_index = new Dictionary<ulong, Entry>();
			if (string.IsNullOrEmpty(GameMainDir) || !Directory.Exists(GameMainDir))
			{
				Log.Warn("texture dict: game directory not set / missing - full-res textures and lightmaps unavailable");
				return false;
			}
			try
			{
				if (File.Exists(CachePath) && LoadCache())
				{
					Log.Info($"texture dict: {_index.Count} textures (cached index)");
					return true;
				}
			}
			catch (Exception ex)
			{
				Log.Warn("texture dict: cache unreadable, rebuilding: " + ex.Message);
				_index.Clear();
			}
			DateTime t0 = DateTime.Now;
			foreach (string arc in Directory.GetFiles(GameMainDir, "*.psarc"))
			{
				try
				{
					GameArchive a = Open(arc);
					foreach (string f in a.Files.Keys)
					{
						if (f.StartsWith("texturedict3/", StringComparison.OrdinalIgnoreCase))
						{
							IndexDict(a, f);
						}
					}
				}
				catch (Exception ex)
				{
					Log.Warn($"texture dict: {System.IO.Path.GetFileName(arc)}: {ex.Message}");
				}
			}
			Log.Info($"texture dict: indexed {_index.Count} textures in {(DateTime.Now - t0).TotalSeconds:0.0} s");
			try
			{
				SaveCache();
			}
			catch (Exception ex)
			{
				Log.Warn("texture dict: cache not written: " + ex.Message);
			}
			return _index.Count > 0;
		}
	}

	private static GameArchive Open(string arc)
	{
		if (!_open.TryGetValue(arc, out GameArchive? a))
		{
			_open[arc] = a = new GameArchive(arc);
		}
		return a;
	}

	private static void IndexDict(GameArchive a, string dict)
	{
		byte[] h = a.ReadFile(dict, 0, 24);
		int n = BitConverter.ToInt32(h, 16);
		int pt = BitConverter.ToInt32(h, 20);
		h = a.ReadFile(dict, 0, pt + 12 * n);
		long reg = 0;
		for (int i = 0; i < n; i++)
		{
			reg = Math.Max(reg, (long)BitConverter.ToUInt32(h, pt + 12 * i) + BitConverter.ToUInt32(h, pt + 12 * i + 4));
		}
		h = a.ReadFile(dict, 0, (int)reg);
		string arcName = System.IO.Path.GetFileName(a.Path);
		for (int o = 16; o < reg - 36; o += 8)
		{
			uint fmt = BitConverter.ToUInt32(h, o + 16);
			int mips = BitConverter.ToInt32(h, o + 24), w = BitConverter.ToInt32(h, o + 28), hh = BitConverter.ToInt32(h, o + 32);
			if (mips < 1 || mips > 15 || w < 4 || w > 16384 || hh < 4 || hh > 16384 || (w & (w - 1)) != 0 || fmt >= 200)
			{
				continue;
			}
			ulong c = BitConverter.ToUInt64(h, o);
			uint ps = BitConverter.ToUInt32(h, o - 16), sz = BitConverter.ToUInt32(h, o - 8);
			if (sz == 0 || reg + ps + sz > a.Files[dict].Size)
			{
				continue;
			}
			_index![c] = new Entry(arcName, dict, fmt, mips, w, hh, reg + ps, (int)sz);
		}
	}

	private static void SaveCache()
	{
		Directory.CreateDirectory(System.IO.Path.GetDirectoryName(CachePath)!);
		using BinaryWriter w = new BinaryWriter(File.Create(CachePath));
		w.Write(0x31445854);
		w.Write(_index!.Count);
		foreach (var kv in _index)
		{
			w.Write(kv.Key);
			w.Write(kv.Value.Archive);
			w.Write(kv.Value.Dict);
			w.Write(kv.Value.Format);
			w.Write(kv.Value.Mips);
			w.Write(kv.Value.Width);
			w.Write(kv.Value.Height);
			w.Write(kv.Value.Offset);
			w.Write(kv.Value.Size);
		}
	}

	private static bool LoadCache()
	{
		using BinaryReader r = new BinaryReader(File.OpenRead(CachePath));
		if (r.ReadInt32() != 0x31445854)
		{
			return false;
		}
		int n = r.ReadInt32();
		for (int i = 0; i < n; i++)
		{
			ulong k = r.ReadUInt64();
			_index![k] = new Entry(r.ReadString(), r.ReadString(), r.ReadUInt32(), r.ReadInt32(), r.ReadInt32(), r.ReadInt32(), r.ReadInt64(), r.ReadInt32());
		}
		return n > 0;
	}

	public static Entry? Lookup(ulong hash)
	{
		if (!EnsureIndex())
		{
			return null;
		}
		return _index!.TryGetValue(hash, out Entry? e) ? e : null;
	}

	/// <summary>Mip chain bytes of a dict texture (top mip first), or null.</summary>
	public static byte[]? Read(Entry e)
	{
		lock (_lock)
		{
			try
			{
				GameArchive a = Open(System.IO.Path.Combine(GameMainDir!, e.Archive));
				return a.ReadFile(e.Dict, e.Offset, e.Size);
			}
			catch (Exception ex)
			{
				Log.Warn($"texture dict: read {e.Dict}: {ex.Message}");
				return null;
			}
		}
	}
}
