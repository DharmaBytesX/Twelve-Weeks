using System;
using System.Collections.Generic;
using System.IO;
using System.Numerics;
using System.Text;

namespace TLOUSceneEditor.Core;

/// <summary>a level pak's baked lightmap ("nova mesh atlas", re/part1/lightbake/LIGHTBAKE.md, tools/maps/lightmap_atlas.py):
/// four atlas layers (basis1_lightDir BC7, basis1_lightColor BC6H, basis1_baseColor BC6H, bentNormal BC7) whose full-size mips live in the
/// game's texture dict (the pak holds 64x64 / 128x64 stubs), and per PLACEMENT the atlas UV of each draw item:
/// record o + 0x98 -> draw items (stride 0x70, count o + 0xD4); item e + 0x48 = global submesh index, e + 0x50 -> light block b with two 64-byte
/// stream descriptors (b, b + 0x40); type &amp; 63 == 5 = UV2 (5 = raw half2, 69 = bit-quantised raw * scale + off), already in atlas [0,1].
/// It is indirect light only: PS indirect(N) = baseColor + lightColor * saturate(dot(N, faceforward(lightDir))); lightDir.a = baked sun mask.</summary>
public sealed class LevelLightmap
{
	private readonly byte[] _d;
	private readonly List<(uint Start, uint Size)> _pages = new List<(uint, uint)>();
	private readonly Dictionary<long, int> _fix = new Dictionary<long, int>();
	private readonly Dictionary<long, int> _submeshIndexByOffset = new Dictionary<long, int>();
	private readonly List<long> _submeshOffsets = new List<long>();
	private readonly List<int> _submeshVcount = new List<int>();

	public string PakPath { get; }
	public int Width, Height;

	/// <summary>Linear RGB, Width * Height * 3.</summary>
	public float[]? LightColor, BaseColor;

	/// <summary>RGBA8 (rgb = direction * 0.5 + 0.5, a = sun mask), Width * Height * 4.</summary>
	public byte[]? LightDir;

	/// <summary>RGBA8 bent normal (rgb = unit world normal * 0.5 + 0.5, a = cone / occlusion), Width * Height * 4; null when missing.</summary>
	public byte[]? BentNormal;

	public readonly Dictionary<string, ulong> LayerHashes = new Dictionary<string, ulong>();

	/// <summary>Runtime lights of the pak's LIGHT_TABLE_1 (also read when the pak has no lightmap).</summary>
	public readonly List<RuntimeLight> Lights = new List<RuntimeLight>();
	public string Status = "";

	private static readonly string[] Layers = { "basis1_lightColor", "basis1_baseColor", "basis1_lightDir", "bentNormal" };

	private LevelLightmap(string path, byte[] d)
	{
		PakPath = path;
		_d = d;
	}

	private uint U32(long o) => BitConverter.ToUInt32(_d, (int)o);
	private ulong Q(long o) => BitConverter.ToUInt64(_d, (int)o);

	private long Ptr(long a)
	{
		if (!_fix.TryGetValue(a, out int dp) || dp >= _pages.Count)
		{
			return 0;
		}
		return (long)Q(a) + _pages[dp].Start;
	}

	private string CStr(long o)
	{
		int e = Array.IndexOf(_d, (byte)0, (int)o);
		return Encoding.Latin1.GetString(_d, (int)o, Math.Max(0, e - (int)o));
	}

	/// <summary>Parses the pak and loads the four atlas layers from the texture dict. Null when the pak has neither a lightmap nor runtime
	/// lights; a pak with lights only comes back not Ready (Status says why).</summary>
	public static LevelLightmap? Load(string pakPath)
	{
		byte[] d = File.ReadAllBytes(pakPath);
		LevelLightmap lm = new LevelLightmap(pakPath, d);
		if (!lm.Parse())
		{
			return lm.Lights.Count > 0 ? lm : null;
		}
		lm.LoadAtlas();
		return lm;
	}

	private bool Parse()
	{
		int n = (int)U32(16);
		long pt = U32(20), ft = U32(28);
		for (int i = 0; i < n; i++)
		{
			_pages.Add((U32(pt + 12 * i), U32(pt + 12 * i + 4)));
		}
		long fd = U32(ft + 4), fc = U32(ft + 8);
		for (long i = 0; i < fc; i++)
		{
			int sp = BitConverter.ToUInt16(_d, (int)(fd + 8 * i));
			int dp = BitConverter.ToUInt16(_d, (int)(fd + 8 * i + 2));
			uint so = U32(fd + 8 * i + 4);
			if (sp < n)
			{
				_fix[_pages[sp].Start + so] = dp;
			}
		}
		long raw = 0;
		foreach (var p in _pages) raw = Math.Max(raw, (long)p.Start + p.Size);
		for (int pi = 0; pi < _pages.Count; pi++)
		{
			long start = _pages[pi].Start;
			int cnt = BitConverter.ToUInt16(_d, (int)(start + 18));
			for (int k = 0; k < cnt; k++)
			{
				long io = start + U32(start + 20 + 16 * k + 8);
				string typ = CStr(start + (long)Q(io + 8));
				if (typ == "VRAM_DESC")
				{
					long desc = io + 16;
					string path = CStr(desc + 112);
					if (!path.Contains("/lightmap0/"))
					{
						continue;
					}
					foreach (string l in Layers)
					{
						if (path.Contains("/" + l + "."))
						{
							LayerHashes[l] = Q(desc + 56);
						}
					}
				}
				else if (typ == "LIGHT_TABLE_1" && io + 0x98 <= _d.Length && U32(io + 0x30) == 0xb)
				{
					uint lc = U32(io + 0x48);
					long rec = Ptr(io + 0x68);
					for (int li = 0; li < lc && li < 4096 && rec > 0; li++)
					{
						RuntimeLight? l = RuntimeLight.Read(_d, rec + (long)RuntimeLight.RecordSize * li);
						if (l != null)
						{
							Lights.Add(l.Value);
						}
					}
				}
				else if (typ == "GEOMETRY_1")
				{
					long b = io + 48;
					uint ver = U32(b);
					int scount = (int)U32(b + 8);
					long arr = Ptr(b + 40);
					int rs = ver >= 0x39 ? 192 : 176;
					int c0 = ver >= 0x39 ? 0x88 : 0x80;
					for (int i = 0; i < scount && arr > 0; i++)
					{
						long o = arr + (long)rs * i;
						_submeshIndexByOffset[o] = i;
						_submeshOffsets.Add(o);
						_submeshVcount.Add((int)U32(o + c0));
					}
				}
			}
		}
		if (LayerHashes.Count < 3)
		{
			Status = "no lightmap layers in the pak";
			return false;
		}
		return true;
	}

	private void LoadAtlas()
	{
		TextureDictionary.Entry? Find(string l) => LayerHashes.TryGetValue(l, out ulong h) ? TextureDictionary.Lookup(h) : null;
		TextureDictionary.Entry? ec = Find("basis1_lightColor"), eb = Find("basis1_baseColor"), ed = Find("basis1_lightDir");
		if (ec == null || eb == null || ed == null)
		{
			Status = "lightmap layers not in the game's texture dicts";
			return;
		}
		Width = ec.Width;
		Height = ec.Height;
		byte[]? bc = TextureDictionary.Read(ec), bb = TextureDictionary.Read(eb), bd = TextureDictionary.Read(ed);
		if (bc == null || bb == null || bd == null)
		{
			Status = "lightmap read failed";
			return;
		}
		LightColor = Bc6hDecoder.DecodeTopMip((int)ec.Format, ec.Width, ec.Height, bc);
		BaseColor = eb.Width == Width && eb.Height == Height ? Bc6hDecoder.DecodeTopMip((int)eb.Format, eb.Width, eb.Height, bb) : null;
		LightDir = ed.Width == Width && ed.Height == Height ? BcDecoder.DecodeTopMip((int)ed.Format, ed.Width, ed.Height, bd) : null;
		TextureDictionary.Entry? en = Find("bentNormal");
		byte[]? bn = en != null && en.Width == Width && en.Height == Height ? TextureDictionary.Read(en) : null;
		BentNormal = bn != null ? BcDecoder.DecodeTopMip((int)en!.Format, en.Width, en.Height, bn) : null;
		Status = LightColor != null && BaseColor != null && LightDir != null ? $"atlas {Width}x{Height}" : "lightmap decode failed";
	}

	public bool Ready => LightColor != null && BaseColor != null && LightDir != null;

	/// <summary>Raw layer bytes (self-test comparison with a reference decoder).</summary>
	public static byte[]? RawLayer(ulong hash, out TextureDictionary.Entry? e)
	{
		e = TextureDictionary.Lookup(hash);
		return e == null ? null : TextureDictionary.Read(e);
	}

	/// <summary>Atlas UVs of one placement: submesh record file offset -> per-vertex UV2. Empty when the record has no charted draw items.</summary>
	public Dictionary<long, Vector2[]> PlacementUv2(long recordOffset)
	{
		Dictionary<long, Vector2[]> r = new Dictionary<long, Vector2[]>();
		if (recordOffset <= 0 || recordOffset + 0xD8 > _d.Length)
		{
			return r;
		}
		long arr = Ptr(recordOffset + 0x98);
		uint n = U32(recordOffset + 0xD4);
		if (arr <= 0 || n == 0 || n > 4096)
		{
			return r;
		}
		for (int k = 0; k < n; k++)
		{
			long e = arr + 0x70L * k;
			int idx = (int)U32(e + 0x48);
			long b = Ptr(e + 0x50);
			if (idx < 0 || idx >= _submeshOffsets.Count || b <= 0)
			{
				continue;
			}
			int vc = _submeshVcount[idx];
			Vector2[]? uv = DecodeUv2(b, vc);
			if (uv != null)
			{
				r[_submeshOffsets[idx]] = uv;
			}
		}
		return r;
	}

	private Vector2[]? DecodeUv2(long b, int vcount)
	{
		for (long so = b; so <= b + 0x40; so += 0x40)
		{
			uint n = U32(so + 8);
			int type = _d[so + 20];
			if (n != vcount || (type & 63) != 5)
			{
				continue;
			}
			long buf = Ptr(so);
			if (buf <= 0)
			{
				continue;
			}
			int b0 = _d[so + 24], b1 = _d[so + 25], b2 = _d[so + 26], b3 = _d[so + 27];
			int stride = b0 + b1 + b2 + b3;
			float sx = BitConverter.ToSingle(_d, (int)so + 32), sy = BitConverter.ToSingle(_d, (int)so + 36);
			float ox = BitConverter.ToSingle(_d, (int)so + 48), oy = BitConverter.ToSingle(_d, (int)so + 52);
			Vector2[] uv = new Vector2[vcount];
			if (type < 64 && stride == 32)
			{
				for (int v = 0; v < vcount; v++)
				{
					long o = buf + 4L * v;
					uv[v] = new Vector2((float)BitConverter.ToHalf(_d, (int)o), (float)BitConverter.ToHalf(_d, (int)o + 2));
				}
				return uv;
			}
			if (stride == 0 || b0 == 0 || b1 == 0)
			{
				return null;
			}
			for (int v = 0; v < vcount; v++)
			{
				long bo = (long)v * stride;
				ulong rx = Bits(buf, bo, b0);
				ulong ry = Bits(buf, bo + b0, b1);
				uv[v] = new Vector2(rx * sx + ox, ry * sy + oy);
			}
			return uv;
		}
		return null;
	}

	private ulong Bits(long buf, long bitOff, int bits)
	{
		long byteOff = buf + (bitOff >> 3);
		int sh = (int)(bitOff & 7);
		ulong w = 0;
		for (int k = 0; k < 8 && byteOff + k < _d.Length; k++)
		{
			w |= (ulong)_d[byteOff + k] << (8 * k);
		}
		return (w >> sh) & ((1UL << bits) - 1);
	}
}
