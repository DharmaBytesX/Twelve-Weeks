using System;
using System.Collections.Generic;
using System.Numerics;

namespace TLOUSceneEditor.Core;

/// <summary>
/// one texture of a level pak (VRAM_DESC item). Level paks carry a small stub of every texture (64x64, all mips, rows padded to 256 B, mips 512 B
/// aligned); the full-resolution copies live in the world's texture dictionaries. The scene's Textured draw mode uses the stub's top mip.
/// </summary>
public sealed class MapTexture
{
	public ulong Hash;
	public string Path = "";
	public int Format;
	public int Width;
	public int Height;
	public int Mips;
	/// <summary>Payload bytes (top mip first).</summary>
	public byte[] Data = Array.Empty<byte>();

	private byte[]? _rgba;
	private bool _tried;

	/// <summary>Full-resolution copy from the game's texture dicts (TextureDictionary), box-downsampled to at most FullCap; null = not found.</summary>
	public byte[]? Full;
	public int FullW, FullH;
	private bool _fullTried;

	/// <summary>Loads Full once (thread-safe). Needs TextureDictionary.EnsureIndex first.</summary>
	public bool LoadFull(int cap)
	{
		lock (this)
		{
			if (_fullTried)
			{
				return Full != null;
			}
			_fullTried = true;
			try
			{
				var (rgba, w, h) = DecodeFull(cap);
				if (rgba == null)
				{
					return false;
				}
				Full = rgba; FullW = w; FullH = h;
				return true;
			}
			catch
			{
				Full = null;
				return false;
			}
		}
	}

	/// <summary>The best copy for a small preview (largest side `cap`): decoded from the game dicts and NOT kept, else the pak's stub.</summary>
	public (byte[]? Rgba, int W, int H) Preview(int cap)
	{
		byte[]? full = Full;
		if (full != null)
		{
			return (full, FullW, FullH);
		}
		try
		{
			var d = DecodeFull(cap);
			if (d.Rgba != null)
			{
				return d;
			}
		}
		catch
		{
		}
		byte[]? s = Rgba();
		return s != null ? (s, Width, Height) : (null, 0, 0);
	}

	/// <summary>The game dicts' copy box-downsampled to at most `cap`; null when they have none bigger than the stub.</summary>
	private (byte[]? Rgba, int W, int H) DecodeFull(int cap)
	{
				TextureDictionary.Entry? e = TextureDictionary.Lookup(Hash);
				if (e == null || e.Width <= Width)
				{
					return (null, 0, 0);
				}
				byte[]? raw = TextureDictionary.Read(e);
				byte[]? rgba = raw == null ? null : BcDecoder.DecodeTopMip((int)e.Format, e.Width, e.Height, raw);
				if (rgba == null)
				{
					return (null, 0, 0);
				}
				int w = e.Width, h = e.Height;
				while ((w > cap || h > cap) && w >= 2 && h >= 2)
				{
					int nw = w / 2, nh = h / 2;
					byte[] d = new byte[nw * nh * 4];
					for (int y = 0; y < nh; y++)
					{
						for (int x = 0; x < nw; x++)
						{
							for (int c = 0; c < 4; c++)
							{
								int s = rgba[((2 * y) * w + 2 * x) * 4 + c] + rgba[((2 * y) * w + 2 * x + 1) * 4 + c] + rgba[((2 * y + 1) * w + 2 * x) * 4 + c] + rgba[((2 * y + 1) * w + 2 * x + 1) * 4 + c];
								d[(y * nw + x) * 4 + c] = (byte)((s + 2) / 4);
							}
						}
					}
					rgba = d; w = nw; h = nh;
				}
				return (rgba, w, h);
	}

	/// <summary>Top mip decoded to RGBA8 (null = format not supported / bad payload). Cached.</summary>
	public byte[]? Rgba()
	{
		lock (this)
		{
			if (!_tried)
			{
				_tried = true;
				try
				{
					_rgba = BcDecoder.DecodeTopMip(Format, Width, Height, Data);
				}
				catch
				{
					_rgba = null;
				}
			}
			return _rgba;
		}
	}
}

/// <summary>a submesh material, as far as the editor previews it: name + albedo texture (or the g_baseColor01 constant).</summary>
public sealed class MapMaterial
{
	public string Name = "";
	public MapTexture? Albedo;
	/// <summary>Transparency / opacity map (foliage cards, fences): its red channel is the alpha of the Textured preview.</summary>
	public MapTexture? Opacity;
	/// <summary>sRGB 0..1 base colour when there is no albedo texture (g_baseColor01 x g_finalBaseColorMultiplier, else mid grey).</summary>
	public Vector3 BaseColor = new Vector3(0.5f);
	/// <summary>Has a transparency / opacity slot (foliage cards, fences): drawn alpha-masked.</summary>
	public bool AlphaTested;
	/// <summary>every texture slot of the material (slot name -> texture hash): albedo lookup in the game dicts when the level pak has no stub.</summary>
	public Dictionary<string, ulong>? Slots;
	/// <summary>SDK composer: g_tNdFetchBaseColorAdjustMask01Map (red = where the overlay tint applies), null when the pak has none.</summary>
	public MapTexture? AdjustMask;

	/// <summary>StringId64 of "path:default" (the name before the first comma): what a submesh's +0xB0 field names.</summary>
	public ulong Id;

	/// <summary>layered materials: the layer colour textures by slot ("g_tNdFetchBaseColor04Map"), null when the material has none.</summary>
	public Dictionary<string, MapTexture>? LayerTextures;

	/// <summary>a layer of a layered material (LayerBlend): the material it belongs to, else null.</summary>
	public MapMaterial? LayerOf;

	/// <summary>sRGB multiplier of a layer drawn under a "-tint" colour swatch layer (LayerBlend), null = none.</summary>
	public Vector3? Tint;

	/// <summary>Its colour texture is the engine's "missing" rainbow, never seen in game: draw it plain grey.</summary>
	public bool ShowsMissing => Albedo?.Path != null && Albedo.Path.Contains("default-missing", System.StringComparison.OrdinalIgnoreCase);

	/// <summary>True for the engine's "MATERIAL MISSING" placeholder that a pak stores for submeshes whose material lives in another pak.</summary>
	public bool IsPlaceholder => Name.StartsWith("shared/utilities/rainbow", System.StringComparison.OrdinalIgnoreCase);

	/// <summary>every real material read so far, by Id (all paks of the open map, plus earlier maps). The game resolves a placeholder
	/// submesh's material by id across every loaded pak, so the editor does the same once a map has finished loading.</summary>
	public static readonly System.Collections.Concurrent.ConcurrentDictionary<ulong, MapMaterial> ById = new System.Collections.Concurrent.ConcurrentDictionary<ulong, MapMaterial>();

	public static ulong IdOf(string name)
	{
		int c = name.IndexOf(',');
		return SidHash.Sid(c >= 0 ? name.Substring(0, c) : name);
	}

	public override string ToString() => Name;
}

/// <summary>CPU BCn decoder (BC1/2/3/4/5/7 + raw RGBA8 / R8 / RG8) for the texture stubs. BC7 partition / anchor tables were generated from a reference decoder.</summary>
public static class BcDecoder
{
	public static int BlockBytes(int fmt) => fmt switch
	{
		70 or 71 or 72 or 79 or 80 or 81 => 8,
		73 or 74 or 75 or 76 or 77 or 78 or 82 or 83 or 84 or 94 or 95 or 96 or 97 or 98 or 99 => 16,
		_ => 0
	};

	public static int RawBytes(int fmt) => fmt switch
	{
		27 or 28 or 29 or 87 or 88 or 91 or 93 => 4,
		48 or 49 or 50 or 51 or 52 => 2,
		60 or 61 or 62 or 63 or 64 or 65 => 1,
		_ => 0
	};

	private static int Align(int v, int a) => (v + a - 1) / a * a;

	/// <summary>RGBA8 of mip 0 (w x h), or null.</summary>
	public static byte[]? DecodeTopMip(int fmt, int w, int h, byte[] data)
	{
		if (w <= 0 || h <= 0 || w > 8192 || h > 8192)
		{
			return null;
		}
		byte[] o = new byte[w * h * 4];
		int bb = BlockBytes(fmt);
		if (bb > 0)
		{
			int bw = (w + 3) / 4, bh = (h + 3) / 4;
			int pitch = Align(bw * bb, 256);
			if ((long)pitch * (bh - 1) + bw * bb > data.Length)
			{
				return null;
			}
			Span<byte> px = stackalloc byte[64];
			for (int by = 0; by < bh; by++)
			{
				for (int bx = 0; bx < bw; bx++)
				{
					ReadOnlySpan<byte> blk = data.AsSpan(by * pitch + bx * bb, bb);
					px.Clear();
					switch (fmt)
					{
						case 70: case 71: case 72: Bc1(blk, px, true); break;
						case 73: case 74: case 75: Bc2(blk, px); break;
						case 76: case 77: case 78: Bc3(blk, px); break;
						case 79: case 80: case 81: Bc4(blk, px, 0); for (int i = 0; i < 16; i++) { px[i * 4 + 1] = px[i * 4 + 2] = px[i * 4]; px[i * 4 + 3] = 255; } break;
						case 82: case 83: case 84: Bc4(blk, px, 0); Bc4(blk.Slice(8), px, 1); for (int i = 0; i < 16; i++) { px[i * 4 + 2] = 255; px[i * 4 + 3] = 255; } break;
						case 97: case 98: case 99: Bc7(blk, px); break;
						default: return null;
					}
					for (int y = 0; y < 4; y++)
					{
						int yy = by * 4 + y;
						if (yy >= h) break;
						for (int x = 0; x < 4; x++)
						{
							int xx = bx * 4 + x;
							if (xx >= w) break;
							int d = (yy * w + xx) * 4, s = (y * 4 + x) * 4;
							o[d] = px[s]; o[d + 1] = px[s + 1]; o[d + 2] = px[s + 2]; o[d + 3] = px[s + 3];
						}
					}
				}
			}
			return o;
		}
		int rb = RawBytes(fmt);
		if (rb == 0)
		{
			return null;
		}
		int rp = Align(w * rb, 256);
		if ((long)rp * (h - 1) + w * rb > data.Length)
		{
			return null;
		}
		for (int y = 0; y < h; y++)
		{
			for (int x = 0; x < w; x++)
			{
				int s = y * rp + x * rb, d = (y * w + x) * 4;
				if (rb == 4) { o[d] = data[s]; o[d + 1] = data[s + 1]; o[d + 2] = data[s + 2]; o[d + 3] = data[s + 3]; }
				else if (rb == 2) { o[d] = data[s]; o[d + 1] = data[s + 1]; o[d + 2] = 255; o[d + 3] = 255; }
				else { o[d] = o[d + 1] = o[d + 2] = data[s]; o[d + 3] = 255; }
			}
		}
		return o;
	}

	// ------------------------------------------------------------------ BC1-5

	private static void Rgb565(int c, out int r, out int g, out int b)
	{
		r = (c >> 11) & 31; g = (c >> 5) & 63; b = c & 31;
		r = (r << 3) | (r >> 2); g = (g << 2) | (g >> 4); b = (b << 3) | (b >> 2);
	}

	private static void Bc1(ReadOnlySpan<byte> b, Span<byte> px, bool allowPunch)
	{
		int c0 = b[0] | (b[1] << 8), c1 = b[2] | (b[3] << 8);
		Rgb565(c0, out int r0, out int g0, out int b0);
		Rgb565(c1, out int r1, out int g1, out int b1);
		Span<int> pal = stackalloc int[16];
		pal[0] = r0; pal[1] = g0; pal[2] = b0; pal[3] = 255;
		pal[4] = r1; pal[5] = g1; pal[6] = b1; pal[7] = 255;
		if (c0 > c1 || !allowPunch)
		{
			pal[8] = (2 * r0 + r1) / 3; pal[9] = (2 * g0 + g1) / 3; pal[10] = (2 * b0 + b1) / 3; pal[11] = 255;
			pal[12] = (r0 + 2 * r1) / 3; pal[13] = (g0 + 2 * g1) / 3; pal[14] = (b0 + 2 * b1) / 3; pal[15] = 255;
		}
		else
		{
			pal[8] = (r0 + r1) / 2; pal[9] = (g0 + g1) / 2; pal[10] = (b0 + b1) / 2; pal[11] = 255;
			pal[12] = 0; pal[13] = 0; pal[14] = 0; pal[15] = 0;
		}
		uint idx = (uint)(b[4] | (b[5] << 8) | (b[6] << 16) | (b[7] << 24));
		for (int i = 0; i < 16; i++)
		{
			int k = (int)((idx >> (2 * i)) & 3) * 4;
			px[i * 4] = (byte)pal[k]; px[i * 4 + 1] = (byte)pal[k + 1]; px[i * 4 + 2] = (byte)pal[k + 2]; px[i * 4 + 3] = (byte)pal[k + 3];
		}
	}

	private static void Bc2(ReadOnlySpan<byte> b, Span<byte> px)
	{
		Bc1(b.Slice(8), px, false);
		for (int i = 0; i < 16; i++)
		{
			int a = (b[i / 2] >> ((i & 1) * 4)) & 15;
			px[i * 4 + 3] = (byte)(a * 17);
		}
	}

	private static void Bc3(ReadOnlySpan<byte> b, Span<byte> px)
	{
		Bc1(b.Slice(8), px, false);
		Bc4(b, px, 3);
	}

	/// <summary>One BC4 channel (8 bytes) into channel `ch` of px.</summary>
	private static void Bc4(ReadOnlySpan<byte> b, Span<byte> px, int ch)
	{
		int a0 = b[0], a1 = b[1];
		Span<int> pal = stackalloc int[8];
		pal[0] = a0; pal[1] = a1;
		if (a0 > a1)
		{
			for (int i = 1; i < 7; i++) pal[i + 1] = ((7 - i) * a0 + i * a1) / 7;
		}
		else
		{
			for (int i = 1; i < 5; i++) pal[i + 1] = ((5 - i) * a0 + i * a1) / 5;
			pal[6] = 0; pal[7] = 255;
		}
		ulong bits = 0;
		for (int i = 0; i < 6; i++) bits |= (ulong)b[2 + i] << (8 * i);
		for (int i = 0; i < 16; i++)
		{
			px[i * 4 + ch] = (byte)pal[(int)((bits >> (3 * i)) & 7)];
		}
	}

	// ------------------------------------------------------------------ BC7

	private static readonly byte[] NS = { 3, 2, 3, 2, 1, 1, 1, 2 };
	private static readonly byte[] PB = { 4, 6, 6, 6, 0, 0, 0, 6 };
	private static readonly byte[] RB = { 0, 0, 0, 0, 2, 2, 0, 0 };
	private static readonly byte[] ISB = { 0, 0, 0, 0, 1, 0, 0, 0 };
	private static readonly byte[] CB = { 4, 6, 5, 7, 5, 7, 7, 5 };
	private static readonly byte[] AB = { 0, 0, 0, 0, 6, 8, 7, 5 };
	private static readonly byte[] EPB = { 1, 0, 0, 1, 0, 0, 1, 1 };
	private static readonly byte[] SPB = { 0, 1, 0, 0, 0, 0, 0, 0 };
	private static readonly byte[] IB = { 3, 3, 2, 2, 2, 2, 4, 2 };
	private static readonly byte[] IB2 = { 0, 0, 0, 0, 3, 2, 0, 0 };
	private static readonly int[] W2 = { 0, 21, 43, 64 };
	private static readonly int[] W3 = { 0, 9, 18, 27, 37, 46, 55, 64 };
	private static readonly int[] W4 = { 0, 4, 9, 13, 17, 21, 26, 30, 34, 38, 43, 47, 51, 55, 60, 64 };

	private ref struct Bits128
	{
		private ulong _lo, _hi;
		private int _pos;

		public Bits128(ReadOnlySpan<byte> b)
		{
			_lo = BitConverter.ToUInt64(b);
			_hi = BitConverter.ToUInt64(b.Slice(8));
			_pos = 0;
		}

		public int Read(int n)
		{
			if (n == 0) return 0;
			ulong v;
			if (_pos >= 64) v = _hi >> (_pos - 64);
			else if (_pos + n <= 64) v = _lo >> _pos;
			else v = (_lo >> _pos) | (_hi << (64 - _pos));
			_pos += n;
			return (int)(v & ((1UL << n) - 1));
		}
	}

	private static int Interp(int e0, int e1, int idx, int bits)
	{
		int w = bits == 2 ? W2[idx] : bits == 3 ? W3[idx] : W4[idx];
		return ((64 - w) * e0 + w * e1 + 32) >> 6;
	}

	private static void Bc7(ReadOnlySpan<byte> blk, Span<byte> px)
	{
		int mode = 0;
		while (mode < 8 && (blk[0] & (1 << mode)) == 0) mode++;
		if (mode >= 8)
		{
			px.Clear();
			return;
		}
		Bits128 r = new Bits128(blk);
		r.Read(mode + 1);
		int ns = NS[mode];
		int part = r.Read(PB[mode]);
		int rot = r.Read(RB[mode]);
		int isel = r.Read(ISB[mode]);
		int ne = ns * 2;
		Span<int> ep = stackalloc int[6 * 4];
		for (int c = 0; c < 3; c++)
			for (int e = 0; e < ne; e++)
				ep[e * 4 + c] = r.Read(CB[mode]);
		int ab = AB[mode];
		if (ab > 0)
			for (int e = 0; e < ne; e++)
				ep[e * 4 + 3] = r.Read(ab);
		int cbits = CB[mode], abits = ab;
		if (EPB[mode] != 0)
		{
			for (int e = 0; e < ne; e++)
			{
				int p = r.Read(1);
				for (int c = 0; c < 4; c++) ep[e * 4 + c] = (ep[e * 4 + c] << 1) | p;
			}
			cbits++;
			if (abits > 0) abits++;
		}
		else if (SPB[mode] != 0)
		{
			for (int s = 0; s < ns; s++)
			{
				int p = r.Read(1);
				for (int e = s * 2; e < s * 2 + 2; e++)
					for (int c = 0; c < 4; c++) ep[e * 4 + c] = (ep[e * 4 + c] << 1) | p;
			}
			cbits++;
			if (abits > 0) abits++;
		}
		for (int e = 0; e < ne; e++)
		{
			for (int c = 0; c < 3; c++)
			{
				int v = ep[e * 4 + c] << (8 - cbits);
				ep[e * 4 + c] = v | (v >> cbits);
			}
			if (abits > 0)
			{
				int v = ep[e * 4 + 3] << (8 - abits);
				ep[e * 4 + 3] = v | (v >> abits);
			}
			else
			{
				ep[e * 4 + 3] = 255;
			}
		}
		Span<int> i1 = stackalloc int[16];
		Span<int> i2 = stackalloc int[16];
		int ib = IB[mode], ib2 = IB2[mode];
		for (int i = 0; i < 16; i++)
		{
			bool anchor = i == 0 || (ns == 2 && i == Anchor2[part]) || (ns == 3 && (i == Anchor3a[part] || i == Anchor3b[part]));
			i1[i] = r.Read(anchor ? ib - 1 : ib);
		}
		if (ib2 > 0)
			for (int i = 0; i < 16; i++)
				i2[i] = r.Read(i == 0 ? ib2 - 1 : ib2);
		for (int i = 0; i < 16; i++)
		{
			int s = ns == 1 ? 0 : ns == 2 ? Partition2[part * 16 + i] : Partition3[part * 16 + i];
			int e0 = s * 2 * 4, e1 = (s * 2 + 1) * 4;
			int cr, cg, cb, ca;
			if (ib2 > 0)
			{
				int ci = isel == 0 ? i1[i] : i2[i], cbn = isel == 0 ? ib : ib2;
				int ai = isel == 0 ? i2[i] : i1[i], abn = isel == 0 ? ib2 : ib;
				cr = Interp(ep[e0], ep[e1], ci, cbn); cg = Interp(ep[e0 + 1], ep[e1 + 1], ci, cbn); cb = Interp(ep[e0 + 2], ep[e1 + 2], ci, cbn);
				ca = Interp(ep[e0 + 3], ep[e1 + 3], ai, abn);
			}
			else
			{
				cr = Interp(ep[e0], ep[e1], i1[i], ib); cg = Interp(ep[e0 + 1], ep[e1 + 1], i1[i], ib); cb = Interp(ep[e0 + 2], ep[e1 + 2], i1[i], ib);
				ca = Interp(ep[e0 + 3], ep[e1 + 3], i1[i], ib);
			}
			switch (rot)
			{
				case 1: (cr, ca) = (ca, cr); break;
				case 2: (cg, ca) = (ca, cg); break;
				case 3: (cb, ca) = (ca, cb); break;
			}
			px[i * 4] = (byte)cr; px[i * 4 + 1] = (byte)cg; px[i * 4 + 2] = (byte)cb; px[i * 4 + 3] = (byte)ca;
		}
	}

	/// <summary>shared with Bc6hDecoder: BC6H two-region shapes = the first 32 BC7 two-subset partitions.</summary>
	internal static int Partition2Of(int shape, int i) => Partition2[shape * 16 + i];

	internal static int Anchor2Of(int shape) => Anchor2[shape];

	private static readonly byte[] Partition2 =
	{
		0, 0, 1, 1, 0, 0, 1, 1, 0, 0, 1, 1, 0, 0, 1, 1,
		0, 0, 0, 1, 0, 0, 0, 1, 0, 0, 0, 1, 0, 0, 0, 1,
		0, 1, 1, 1, 0, 1, 1, 1, 0, 1, 1, 1, 0, 1, 1, 1,
		0, 0, 0, 1, 0, 0, 1, 1, 0, 0, 1, 1, 0, 1, 1, 1,
		0, 0, 0, 0, 0, 0, 0, 1, 0, 0, 0, 1, 0, 0, 1, 1,
		0, 0, 1, 1, 0, 1, 1, 1, 0, 1, 1, 1, 1, 1, 1, 1,
		0, 0, 0, 1, 0, 0, 1, 1, 0, 1, 1, 1, 1, 1, 1, 1,
		0, 0, 0, 0, 0, 0, 0, 1, 0, 0, 1, 1, 0, 1, 1, 1,
		0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 1, 0, 0, 1, 1,
		0, 0, 1, 1, 0, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1,
		0, 0, 0, 0, 0, 0, 0, 1, 0, 1, 1, 1, 1, 1, 1, 1,
		0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 1, 0, 1, 1, 1,
		0, 0, 0, 1, 0, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1,
		0, 0, 0, 0, 0, 0, 0, 0, 1, 1, 1, 1, 1, 1, 1, 1,
		0, 0, 0, 0, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1,
		0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 1, 1, 1, 1,
		0, 0, 0, 0, 1, 0, 0, 0, 1, 1, 1, 0, 1, 1, 1, 1,
		0, 1, 1, 1, 0, 0, 0, 1, 0, 0, 0, 0, 0, 0, 0, 0,
		0, 0, 0, 0, 0, 0, 0, 0, 1, 0, 0, 0, 1, 1, 1, 0,
		0, 1, 1, 1, 0, 0, 1, 1, 0, 0, 0, 1, 0, 0, 0, 0,
		0, 0, 1, 1, 0, 0, 0, 1, 0, 0, 0, 0, 0, 0, 0, 0,
		0, 0, 0, 0, 1, 0, 0, 0, 1, 1, 0, 0, 1, 1, 1, 0,
		0, 0, 0, 0, 0, 0, 0, 0, 1, 0, 0, 0, 1, 1, 0, 0,
		0, 1, 1, 1, 0, 0, 1, 1, 0, 0, 1, 1, 0, 0, 0, 1,
		0, 0, 1, 1, 0, 0, 0, 1, 0, 0, 0, 1, 0, 0, 0, 0,
		0, 0, 0, 0, 1, 0, 0, 0, 1, 0, 0, 0, 1, 1, 0, 0,
		0, 1, 1, 0, 0, 1, 1, 0, 0, 1, 1, 0, 0, 1, 1, 0,
		0, 0, 1, 1, 0, 1, 1, 0, 0, 1, 1, 0, 1, 1, 0, 0,
		0, 0, 0, 1, 0, 1, 1, 1, 1, 1, 1, 0, 1, 0, 0, 0,
		0, 0, 0, 0, 1, 1, 1, 1, 1, 1, 1, 1, 0, 0, 0, 0,
		0, 1, 1, 1, 0, 0, 0, 1, 1, 0, 0, 0, 1, 1, 1, 0,
		0, 0, 1, 1, 1, 0, 0, 1, 1, 0, 0, 1, 1, 1, 0, 0,
		0, 1, 0, 1, 0, 1, 0, 1, 0, 1, 0, 1, 0, 1, 0, 1,
		0, 0, 0, 0, 1, 1, 1, 1, 0, 0, 0, 0, 1, 1, 1, 1,
		0, 1, 0, 1, 1, 0, 1, 0, 0, 1, 0, 1, 1, 0, 1, 0,
		0, 0, 1, 1, 0, 0, 1, 1, 1, 1, 0, 0, 1, 1, 0, 0,
		0, 0, 1, 1, 1, 1, 0, 0, 0, 0, 1, 1, 1, 1, 0, 0,
		0, 1, 0, 1, 0, 1, 0, 1, 1, 0, 1, 0, 1, 0, 1, 0,
		0, 1, 1, 0, 1, 0, 0, 1, 0, 1, 1, 0, 1, 0, 0, 1,
		0, 1, 0, 1, 1, 0, 1, 0, 1, 0, 1, 0, 0, 1, 0, 1,
		0, 1, 1, 1, 0, 0, 1, 1, 1, 1, 0, 0, 1, 1, 1, 0,
		0, 0, 0, 1, 0, 0, 1, 1, 1, 1, 0, 0, 1, 0, 0, 0,
		0, 0, 1, 1, 0, 0, 1, 0, 0, 1, 0, 0, 1, 1, 0, 0,
		0, 0, 1, 1, 1, 0, 1, 1, 1, 1, 0, 1, 1, 1, 0, 0,
		0, 1, 1, 0, 1, 0, 0, 1, 1, 0, 0, 1, 0, 1, 1, 0,
		0, 0, 1, 1, 1, 1, 0, 0, 1, 1, 0, 0, 0, 0, 1, 1,
		0, 1, 1, 0, 0, 1, 1, 0, 1, 0, 0, 1, 1, 0, 0, 1,
		0, 0, 0, 0, 0, 1, 1, 0, 0, 1, 1, 0, 0, 0, 0, 0,
		0, 1, 0, 0, 1, 1, 1, 0, 0, 1, 0, 0, 0, 0, 0, 0,
		0, 0, 1, 0, 0, 1, 1, 1, 0, 0, 1, 0, 0, 0, 0, 0,
		0, 0, 0, 0, 0, 0, 1, 0, 0, 1, 1, 1, 0, 0, 1, 0,
		0, 0, 0, 0, 0, 1, 0, 0, 1, 1, 1, 0, 0, 1, 0, 0,
		0, 1, 1, 0, 1, 1, 0, 0, 1, 0, 0, 1, 0, 0, 1, 1,
		0, 0, 1, 1, 0, 1, 1, 0, 1, 1, 0, 0, 1, 0, 0, 1,
		0, 1, 1, 0, 0, 0, 1, 1, 1, 0, 0, 1, 1, 1, 0, 0,
		0, 0, 1, 1, 1, 0, 0, 1, 1, 1, 0, 0, 0, 1, 1, 0,
		0, 1, 1, 0, 1, 1, 0, 0, 1, 1, 0, 0, 1, 0, 0, 1,
		0, 1, 1, 0, 0, 0, 1, 1, 0, 0, 1, 1, 1, 0, 0, 1,
		0, 1, 1, 1, 1, 1, 1, 0, 1, 0, 0, 0, 0, 0, 0, 1,
		0, 0, 0, 1, 1, 0, 0, 0, 1, 1, 1, 0, 0, 1, 1, 1,
		0, 0, 0, 0, 1, 1, 1, 1, 0, 0, 1, 1, 0, 0, 1, 1,
		0, 0, 1, 1, 0, 0, 1, 1, 1, 1, 1, 1, 0, 0, 0, 0,
		0, 0, 1, 0, 0, 0, 1, 0, 1, 1, 1, 0, 1, 1, 1, 0,
		0, 1, 0, 0, 0, 1, 0, 0, 0, 1, 1, 1, 0, 1, 1, 1,
	};
	private static readonly byte[] Partition3 =
	{
		0, 0, 1, 1, 0, 0, 1, 1, 0, 2, 2, 1, 2, 2, 2, 2,
		0, 0, 0, 1, 0, 0, 1, 1, 2, 2, 1, 1, 2, 2, 2, 1,
		0, 0, 0, 0, 2, 0, 0, 1, 2, 2, 1, 1, 2, 2, 1, 1,
		0, 2, 2, 2, 0, 0, 2, 2, 0, 0, 1, 1, 0, 1, 1, 1,
		0, 0, 0, 0, 0, 0, 0, 0, 1, 1, 2, 2, 1, 1, 2, 2,
		0, 0, 1, 1, 0, 0, 1, 1, 0, 0, 2, 2, 0, 0, 2, 2,
		0, 0, 2, 2, 0, 0, 2, 2, 1, 1, 1, 1, 1, 1, 1, 1,
		0, 0, 1, 1, 0, 0, 1, 1, 2, 2, 1, 1, 2, 2, 1, 1,
		0, 0, 0, 0, 0, 0, 0, 0, 1, 1, 1, 1, 2, 2, 2, 2,
		0, 0, 0, 0, 1, 1, 1, 1, 1, 1, 1, 1, 2, 2, 2, 2,
		0, 0, 0, 0, 1, 1, 1, 1, 2, 2, 2, 2, 2, 2, 2, 2,
		0, 0, 1, 2, 0, 0, 1, 2, 0, 0, 1, 2, 0, 0, 1, 2,
		0, 1, 1, 2, 0, 1, 1, 2, 0, 1, 1, 2, 0, 1, 1, 2,
		0, 1, 2, 2, 0, 1, 2, 2, 0, 1, 2, 2, 0, 1, 2, 2,
		0, 0, 1, 1, 0, 1, 1, 2, 1, 1, 2, 2, 1, 2, 2, 2,
		0, 0, 1, 1, 2, 0, 0, 1, 2, 2, 0, 0, 2, 2, 2, 0,
		0, 0, 0, 1, 0, 0, 1, 1, 0, 1, 1, 2, 1, 1, 2, 2,
		0, 1, 1, 1, 0, 0, 1, 1, 2, 0, 0, 1, 2, 2, 0, 0,
		0, 0, 0, 0, 1, 1, 2, 2, 1, 1, 2, 2, 1, 1, 2, 2,
		0, 0, 2, 2, 0, 0, 2, 2, 0, 0, 2, 2, 1, 1, 1, 1,
		0, 1, 1, 1, 0, 1, 1, 1, 0, 2, 2, 2, 0, 2, 2, 2,
		0, 0, 0, 1, 0, 0, 0, 1, 2, 2, 2, 1, 2, 2, 2, 1,
		0, 0, 0, 0, 0, 0, 1, 1, 0, 1, 2, 2, 0, 1, 2, 2,
		0, 0, 0, 0, 1, 1, 0, 0, 2, 2, 1, 0, 2, 2, 1, 0,
		0, 1, 2, 2, 0, 1, 2, 2, 0, 0, 1, 1, 0, 0, 0, 0,
		0, 0, 1, 2, 0, 0, 1, 2, 1, 1, 2, 2, 2, 2, 2, 2,
		0, 1, 1, 0, 1, 2, 2, 1, 1, 2, 2, 1, 0, 1, 1, 0,
		0, 0, 0, 0, 0, 1, 1, 0, 1, 2, 2, 1, 1, 2, 2, 1,
		0, 0, 2, 2, 1, 1, 0, 2, 1, 1, 0, 2, 0, 0, 2, 2,
		0, 1, 1, 0, 0, 1, 1, 0, 2, 0, 0, 2, 2, 2, 2, 2,
		0, 0, 1, 1, 0, 1, 2, 2, 0, 1, 2, 2, 0, 0, 1, 1,
		0, 0, 0, 0, 2, 0, 0, 0, 2, 2, 1, 1, 2, 2, 2, 1,
		0, 0, 0, 0, 0, 0, 0, 2, 1, 1, 2, 2, 1, 2, 2, 2,
		0, 2, 2, 2, 0, 0, 2, 2, 0, 0, 1, 2, 0, 0, 1, 1,
		0, 0, 1, 1, 0, 0, 1, 2, 0, 0, 2, 2, 0, 2, 2, 2,
		0, 1, 2, 0, 0, 1, 2, 0, 0, 1, 2, 0, 0, 1, 2, 0,
		0, 0, 0, 0, 1, 1, 1, 1, 2, 2, 2, 2, 0, 0, 0, 0,
		0, 1, 2, 0, 1, 2, 0, 1, 2, 0, 1, 2, 0, 1, 2, 0,
		0, 1, 2, 0, 2, 0, 1, 2, 1, 2, 0, 1, 0, 1, 2, 0,
		0, 0, 1, 1, 2, 2, 0, 0, 1, 1, 2, 2, 0, 0, 1, 1,
		0, 0, 1, 1, 1, 1, 2, 2, 2, 2, 0, 0, 0, 0, 1, 1,
		0, 1, 0, 1, 0, 1, 0, 1, 2, 2, 2, 2, 2, 2, 2, 2,
		0, 0, 0, 0, 0, 0, 0, 0, 2, 1, 2, 1, 2, 1, 2, 1,
		0, 0, 2, 2, 1, 1, 2, 2, 0, 0, 2, 2, 1, 1, 2, 2,
		0, 0, 2, 2, 0, 0, 1, 1, 0, 0, 2, 2, 0, 0, 1, 1,
		0, 2, 2, 0, 1, 2, 2, 1, 0, 2, 2, 0, 1, 2, 2, 1,
		0, 1, 0, 1, 2, 2, 2, 2, 2, 2, 2, 2, 0, 1, 0, 1,
		0, 0, 0, 0, 2, 1, 2, 1, 2, 1, 2, 1, 2, 1, 2, 1,
		0, 1, 0, 1, 0, 1, 0, 1, 0, 1, 0, 1, 2, 2, 2, 2,
		0, 2, 2, 2, 0, 1, 1, 1, 0, 2, 2, 2, 0, 1, 1, 1,
		0, 0, 0, 2, 1, 1, 1, 2, 0, 0, 0, 2, 1, 1, 1, 2,
		0, 0, 0, 0, 2, 1, 1, 2, 2, 1, 1, 2, 2, 1, 1, 2,
		0, 2, 2, 2, 0, 1, 1, 1, 0, 1, 1, 1, 0, 2, 2, 2,
		0, 0, 0, 2, 1, 1, 1, 2, 1, 1, 1, 2, 0, 0, 0, 2,
		0, 1, 1, 0, 0, 1, 1, 0, 0, 1, 1, 0, 2, 2, 2, 2,
		0, 0, 0, 0, 0, 0, 0, 0, 2, 1, 1, 2, 2, 1, 1, 2,
		0, 1, 1, 0, 0, 1, 1, 0, 2, 2, 2, 2, 2, 2, 2, 2,
		0, 0, 2, 2, 0, 0, 1, 1, 0, 0, 1, 1, 0, 0, 2, 2,
		0, 0, 2, 2, 1, 1, 2, 2, 1, 1, 2, 2, 0, 0, 2, 2,
		0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 2, 1, 1, 2,
		0, 0, 0, 2, 0, 0, 0, 1, 0, 0, 0, 2, 0, 0, 0, 1,
		0, 2, 2, 2, 1, 2, 2, 2, 0, 2, 2, 2, 1, 2, 2, 2,
		0, 1, 0, 1, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2,
		0, 1, 1, 1, 2, 0, 1, 1, 2, 2, 0, 1, 2, 2, 2, 0,
	};
	private static readonly byte[] Anchor2 =
	{
		15, 15, 15, 15, 15, 15, 15, 15, 15, 15, 15, 15, 15, 15, 15, 15,
		15, 2, 8, 2, 2, 8, 8, 15, 2, 8, 2, 2, 8, 8, 2, 2,
		15, 15, 6, 8, 2, 8, 15, 15, 2, 8, 2, 2, 2, 15, 15, 6,
		6, 2, 6, 8, 15, 15, 2, 2, 15, 15, 15, 15, 15, 2, 2, 15,
	};
	private static readonly byte[] Anchor3a =
	{
		3, 3, 15, 15, 8, 3, 15, 15, 8, 8, 6, 6, 6, 5, 3, 3,
		3, 3, 8, 15, 3, 3, 6, 10, 5, 8, 8, 6, 8, 5, 15, 15,
		8, 15, 3, 5, 6, 10, 8, 15, 15, 3, 15, 5, 15, 15, 15, 15,
		3, 15, 5, 5, 5, 8, 5, 10, 5, 10, 8, 13, 15, 12, 3, 3,
	};
	private static readonly byte[] Anchor3b =
	{
		15, 8, 8, 3, 15, 15, 3, 8, 15, 15, 15, 15, 15, 15, 15, 8,
		15, 8, 15, 3, 15, 8, 15, 8, 3, 15, 6, 10, 15, 15, 10, 8,
		15, 3, 15, 10, 10, 8, 9, 10, 6, 15, 8, 15, 3, 6, 6, 8,
		15, 3, 15, 15, 15, 15, 15, 15, 15, 15, 15, 15, 3, 15, 15, 8,
	};
}
