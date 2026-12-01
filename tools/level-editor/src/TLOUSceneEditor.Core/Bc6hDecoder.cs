using System;
using System.Collections.Generic;

namespace TLOUSceneEditor.Core;

/// <summary>BC6H (DXGI 95 UF16 / 96 SF16) top-mip decode to linear float RGB, for the lightmap atlases (basis1_lightColor /
/// basis1_baseColor). Bit layouts per the D3D11 BC6H spec, one descriptor string per mode ("rw0-9" = bits 0..9 of endpoint w red,
/// "rw11-10" = bit 11 then bit 10). Checked against imagecodecs (selftest tex).</summary>
public static class Bc6hDecoder
{
	private sealed class Mode
	{
		public int Id, ModeBits, Epb, Dr, Dg, Db, Regions;
		public bool Transformed;
		public (int Field, int Bit)[] Layout = Array.Empty<(int, int)>();
	}

	// field: 0..11 = w,x,y,z x r,g,b (endpoint * 3 + channel), 12 = shape (d)
	private static readonly Dictionary<int, Mode> Modes = Build();

	private static Mode M(int id, int modeBits, int epb, int dr, int dg, int db, bool tr, int regions, string layout)
	{
		List<(int, int)> l = new List<(int, int)>();
		foreach (string tok in layout.Split(' ', StringSplitOptions.RemoveEmptyEntries))
		{
			int field;
			string rest;
			if (tok[0] == 'd')
			{
				field = 12;
				rest = tok.Substring(1);
			}
			else
			{
				int ch = "rgb".IndexOf(tok[0]);
				int ep = "wxyz".IndexOf(tok[1]);
				if (ch < 0 || ep < 0) throw new ArgumentException(tok);
				field = ep * 3 + ch;
				rest = tok.Substring(2);
			}
			string[] r = rest.Split('-');
			int a = int.Parse(r[0]);
			int b = r.Length > 1 ? int.Parse(r[1]) : a;
			int step = b >= a ? 1 : -1;
			for (int k = a; ; k += step)
			{
				l.Add((field, k));
				if (k == b) break;
			}
		}
		int total = l.Count + modeBits;
		if (total != (regions == 2 ? 82 : 65)) throw new InvalidOperationException($"BC6H mode {id:X} layout has {total} bits");
		return new Mode { Id = id, ModeBits = modeBits, Epb = epb, Dr = dr, Dg = dg, Db = db, Transformed = tr, Regions = regions, Layout = l.ToArray() };
	}

	private static Dictionary<int, Mode> Build()
	{
		Mode[] all =
		{
			M(0x00, 2, 10, 5, 5, 5, true, 2, "gy4 by4 bz4 rw0-9 gw0-9 bw0-9 rx0-4 gz4 gy0-3 gx0-4 bz0 gz0-3 bx0-4 bz1 by0-3 ry0-4 bz2 rz0-4 bz3 d0-4"),
			M(0x01, 2, 7, 6, 6, 6, true, 2, "gy5 gz4 gz5 rw0-6 bz0 bz1 by4 gw0-6 by5 bz2 gy4 bw0-6 bz3 bz5 bz4 rx0-5 gy0-3 gx0-5 gz0-3 bx0-5 by0-3 ry0-5 rz0-5 d0-4"),
			M(0x02, 5, 11, 5, 4, 4, true, 2, "rw0-9 gw0-9 bw0-9 rx0-4 rw10 gy0-3 gx0-3 gw10 bz0 gz0-3 bx0-3 bw10 bz1 by0-3 ry0-4 bz2 rz0-4 bz3 d0-4"),
			M(0x06, 5, 11, 4, 5, 4, true, 2, "rw0-9 gw0-9 bw0-9 rx0-3 rw10 gz4 gy0-3 gx0-4 gw10 gz0-3 bx0-3 bw10 bz1 by0-3 ry0-3 bz0 bz2 rz0-3 gy4 bz3 d0-4"),
			M(0x0A, 5, 11, 4, 4, 5, true, 2, "rw0-9 gw0-9 bw0-9 rx0-3 rw10 by4 gy0-3 gx0-3 gw10 bz0 gz0-3 bx0-4 bw10 by0-3 ry0-3 bz1 bz2 rz0-3 bz4 bz3 d0-4"),
			M(0x0E, 5, 9, 5, 5, 5, true, 2, "rw0-8 by4 gw0-8 gy4 bw0-8 bz4 rx0-4 gz4 gy0-3 gx0-4 bz0 gz0-3 bx0-4 bz1 by0-3 ry0-4 bz2 rz0-4 bz3 d0-4"),
			M(0x12, 5, 8, 6, 5, 5, true, 2, "rw0-7 gz4 by4 gw0-7 bz2 gy4 bw0-7 bz3 bz4 rx0-5 gy0-3 gx0-4 bz0 gz0-3 bx0-4 bz1 by0-3 ry0-5 rz0-5 d0-4"),
			M(0x16, 5, 8, 5, 6, 5, true, 2, "rw0-7 bz0 by4 gw0-7 gy5 gy4 bw0-7 gz5 bz4 rx0-4 gz4 gy0-3 gx0-5 gz0-3 bx0-4 bz1 by0-3 ry0-4 bz2 rz0-4 bz3 d0-4"),
			M(0x1A, 5, 8, 5, 5, 6, true, 2, "rw0-7 bz1 by4 gw0-7 by5 gy4 bw0-7 bz5 bz4 rx0-4 gz4 gy0-3 gx0-4 bz0 gz0-3 bx0-5 by0-3 ry0-4 bz2 rz0-4 bz3 d0-4"),
			M(0x1E, 5, 6, 6, 6, 6, false, 2, "rw0-5 gz4 bz0 bz1 by4 gw0-5 gy5 by5 bz2 gy4 bw0-5 gz5 bz3 bz5 bz4 rx0-5 gy0-3 gx0-5 gz0-3 bx0-5 by0-3 ry0-5 rz0-5 d0-4"),
			M(0x03, 5, 10, 10, 10, 10, false, 1, "rw0-9 gw0-9 bw0-9 rx0-9 gx0-9 bx0-9"),
			M(0x07, 5, 11, 9, 9, 9, true, 1, "rw0-9 gw0-9 bw0-9 rx0-8 rw10 gx0-8 gw10 bx0-8 bw10"),
			M(0x0B, 5, 12, 8, 8, 8, true, 1, "rw0-9 gw0-9 bw0-9 rx0-7 rw11-10 gx0-7 gw11-10 bx0-7 bw11-10"),
			M(0x0F, 5, 16, 4, 4, 4, true, 1, "rw0-9 gw0-9 bw0-9 rx0-3 rw15-10 gx0-3 gw15-10 bx0-3 bw15-10"),
		};
		Dictionary<int, Mode> d = new Dictionary<int, Mode>();
		foreach (Mode m in all) d[m.Id] = m;
		return d;
	}

	private static readonly int[] W3 = { 0, 9, 18, 27, 37, 46, 55, 64 };
	private static readonly int[] W4 = { 0, 4, 9, 13, 17, 21, 26, 30, 34, 38, 43, 47, 51, 55, 60, 64 };

	private static int Bit(ulong lo, ulong hi, int p) => (int)((p < 64 ? lo >> p : hi >> (p - 64)) & 1);

	private static int Read(ulong lo, ulong hi, ref int p, int n)
	{
		int v = 0;
		for (int i = 0; i < n; i++) v |= Bit(lo, hi, p++) << i;
		return v;
	}

	private static int SignExtend(int v, int bits) => (v << (32 - bits)) >> (32 - bits);

	private static int Unquantize(int q, int epb, bool signed)
	{
		if (!signed)
		{
			if (epb >= 15) return q;
			if (q == 0) return 0;
			if (q == (1 << epb) - 1) return 0xFFFF;
			return ((q << 16) + 0x8000) >> epb;
		}
		if (epb >= 16) return q;
		bool neg = q < 0;
		if (neg) q = -q;
		int u;
		if (q == 0) u = 0;
		else if (q >= (1 << (epb - 1)) - 1) u = 0x7FFF;
		else u = ((q << 15) + 0x4000) >> (epb - 1);
		return neg ? -u : u;
	}

	private static float HalfToFloat(int h) => (float)BitConverter.UInt16BitsToHalf((ushort)h);

	/// <summary>(h, w) rows of linear RGB floats, w * h * 3. Top mip, 256-byte row pitch like the other dict / VRAM payloads.</summary>
	public static float[]? DecodeTopMip(int fmt, int w, int h, byte[] data, int pitchAlign = 256)
	{
		bool signed = fmt == 96;
		int bw = (w + 3) / 4, bh = (h + 3) / 4;
		int pitch = (bw * 16 + pitchAlign - 1) / pitchAlign * pitchAlign;
		if ((long)pitch * (bh - 1) + bw * 16 > data.Length)
		{
			return null;
		}
		float[] o = new float[w * h * 3];
		Span<int> ep = stackalloc int[12];
		Span<int> rgb = stackalloc int[16 * 3];
		Span<int> db = stackalloc int[3];
		for (int by = 0; by < bh; by++)
		{
			for (int bx = 0; bx < bw; bx++)
			{
				int off = by * pitch + bx * 16;
				ulong lo = BitConverter.ToUInt64(data, off), hi = BitConverter.ToUInt64(data, off + 8);
				int mode = (int)(lo & 3);
				if (mode > 1) mode = (int)(lo & 31);
				rgb.Clear();
				if (Modes.TryGetValue(mode, out Mode? m))
				{
					ep.Clear();
					int shape = 0;
					int p = m.ModeBits;
					foreach ((int field, int bit) in m.Layout)
					{
						int v = Bit(lo, hi, p++);
						if (field == 12) shape |= v << bit;
						else ep[field] |= v << bit;
					}
					int ne = m.Regions * 2;
					int mask = (1 << m.Epb) - 1;
					db[0] = m.Dr; db[1] = m.Dg; db[2] = m.Db;
					if (signed)
					{
						for (int c = 0; c < 3; c++) ep[c] = SignExtend(ep[c], m.Epb);
					}
					for (int e = 1; e < ne; e++)
					{
						for (int c = 0; c < 3; c++)
						{
							int v = ep[e * 3 + c];
							if (m.Transformed)
							{
								v = SignExtend(v, db[c]);
								v = (ep[c] + v) & mask;
								if (signed) v = SignExtend(v, m.Epb);
							}
							else if (signed)
							{
								v = SignExtend(v, m.Epb);
							}
							ep[e * 3 + c] = v;
						}
					}
					for (int i = 0; i < 12; i++) ep[i] = Unquantize(ep[i], m.Epb, signed);
					int ib = m.Regions == 2 ? 3 : 4;
					int anchor2 = m.Regions == 2 ? BcDecoder.Anchor2Of(shape) : -1;
					for (int i = 0; i < 16; i++)
					{
						int bits = (i == 0 || i == anchor2) ? ib - 1 : ib;
						int idx = Read(lo, hi, ref p, bits);
						int region = m.Regions == 2 ? BcDecoder.Partition2Of(shape, i) : 0;
						int wgt = ib == 3 ? W3[idx] : W4[idx];
						for (int c = 0; c < 3; c++)
						{
							int a = ep[region * 6 + c], b = ep[region * 6 + 3 + c];
							int v = (a * (64 - wgt) + b * wgt + 32) >> 6;
							if (!signed) v = (v * 31) >> 6;
							else v = v < 0 ? -(((-v) * 31) >> 5) : (v * 31) >> 5;
							if (signed && v < 0) v = (-v) | 0x8000;
							rgb[i * 3 + c] = v;
						}
					}
				}
				for (int y = 0; y < 4; y++)
				{
					int yy = by * 4 + y;
					if (yy >= h) break;
					for (int x = 0; x < 4; x++)
					{
						int xx = bx * 4 + x;
						if (xx >= w) break;
						int d = (yy * w + xx) * 3, s = (y * 4 + x) * 3;
						o[d] = HalfToFloat(rgb[s]);
						o[d + 1] = HalfToFloat(rgb[s + 1]);
						o[d + 2] = HalfToFloat(rgb[s + 2]);
					}
				}
			}
		}
		return o;
	}
}
