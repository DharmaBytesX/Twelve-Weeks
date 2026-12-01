using System;
using System.Collections.Generic;
using System.Numerics;
using System.Threading.Tasks;

namespace TLOUSceneEditor.Core;

/// <summary>Textured + Lighting: the renderer has one UV set and no custom shaders, so albedo x baked light is combined on the CPU into
/// one RGBA8 texture in the lightmap atlas space (drawn unlit on UV2). Per atlas texel: albedo sampled through the UV0 of the triangle that
/// covers it, light = the game's PS term baseColor + lightColor * |N . lightDir| (N = bent normal) plus a sun on the baked sun mask
/// (lightDir.a; direction fitted from the mask: mean bent normal of the masked texels), then exposure, ACES-fit tonemap, sRGB.
/// The level's runtime lights (LIGHT_TABLE_1, RuntimeLight) are added per texel after the exposure is fixed (world position interpolated
/// from the placement's vertices; no shadowing).</summary>
public static class LightmapBaker
{
	public readonly record struct Item(Matrix4x4 World, MeshData Mesh, Vector2[] Uv2);

	/// <summary>Exposure, sun level and sun direction fixed by the map's main lightmap and reused for its other paks, so all layers of one
	/// map share one exposure (a per-pak auto exposure made the bright background pak 15x darker than the houses).</summary>
	public readonly record struct Shared(float Exposure, float SunScale, Vector3 SunDirection, float Floor);

	private const float ToneGain = 1.8f;

	/// <summary>Brightest light the shade layer holds (x the albedo); more clips.</summary>
	public const float ShadeMax = 3f;

	public sealed class Result
	{
		public byte[] Rgba = Array.Empty<byte>();

		/// <summary>Light only, for the viewport's two-pass draw (full-res albedo x light like the game's shader): RGBA (0,0,0,a),
		/// a = 255 * (1 - min(1, light / ShadeMax)); the albedo pass is drawn ShadeMax x brighter and this black layer is alpha-blended
		/// over it, which multiplies in the linear HDR buffer before the renderer's tonemap.</summary>
		public byte[] Shade = Array.Empty<byte>();
		public int Width, Height;
		public Vector3 SunDirection;   // toward the sun
		public int Texels, Items;
		public float Exposure, SunScale;
		public int LightsUsed;
		public Shared Shared;
		public string Summary = "";
	}

	/// <summary>T2R_EDITOR_LMLIGHT="exposure scale,sun ratio,indirect scale,runtime light scale" overrides the defaults (0.6, 1.6, 1, 0.25).</summary>
	public static float[] Params()
	{
		float[] v = { 0.6f, 1.6f, 1f, 0.25f };
		string? env = Environment.GetEnvironmentVariable("T2R_EDITOR_LMLIGHT");
		if (!string.IsNullOrEmpty(env))
		{
			string[] p = env.Split(',');
			for (int i = 0; i < p.Length && i < v.Length; i++)
			{
				if (float.TryParse(p[i], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float f)) v[i] = f;
			}
		}
		return v;
	}

	private static float SrgbToLinear(byte c)
	{
		float s = c / 255f;
		return s <= 0.04045f ? s / 12.92f : MathF.Pow((s + 0.055f) / 1.055f, 2.4f);
	}

	private static readonly float[] S2L = BuildS2L();

	private static float[] BuildS2L()
	{
		float[] t = new float[256];
		for (int i = 0; i < 256; i++) t[i] = SrgbToLinear((byte)i);
		return t;
	}

	private static byte LinearToSrgb(float l)
	{
		l = Math.Clamp(l, 0f, 1f);
		float s = l <= 0.0031308f ? l * 12.92f : 1.055f * MathF.Pow(l, 1f / 2.4f) - 0.055f;
		return (byte)Math.Clamp((int)(s * 255f + 0.5f), 0, 255);
	}

	private static float Aces(float x)
	{
		const float a = 2.51f, b = 0.03f, c = 2.43f, d = 0.59f, e = 0.14f;
		return Math.Clamp(x * (a * x + b) / (x * (c * x + d) + e), 0f, 1f);
	}

	public static Result? Bake(LevelLightmap lm, IReadOnlyList<Item> items, IReadOnlyList<RuntimeLight>? lights = null, Shared? shared = null)
	{
		if (!lm.Ready || lm.Width <= 0 || lm.Height <= 0)
		{
			return null;
		}
		int W = lm.Width, H = lm.Height;
		float[] p = Params();
		// 1) albedo (linear) per texel from the covering triangles
		float[] alb = new float[W * H * 3];
		bool[] cov = new bool[W * H];
		bool wantPos = lights != null && lights.Count > 0;
		float[]? wpos = wantPos ? new float[W * H * 3] : null;
		float[]? wnrm = wantPos && lm.BentNormal == null ? new float[W * H * 3] : null;
		int texels = 0;
		foreach (Item it in items)
		{
			MeshData m = it.Mesh;
			Vector2[] uv2 = it.Uv2;
			List<Vector2>? uv0 = m.UVs;
			byte[]? tex = null;
			int tw = 0, th = 0;
			MapMaterial? mat = m.Material;
			if (mat?.Albedo != null && !(mat.Albedo.Path?.Contains("default-missing", StringComparison.OrdinalIgnoreCase) ?? false))
			{
				tex = mat.Albedo.Rgba();
				tw = mat.Albedo.Width;
				th = mat.Albedo.Height;
			}
			Vector3 flat = mat != null ? new Vector3(MathF.Pow(Math.Clamp(mat.BaseColor.X, 0, 1), 2.2f), MathF.Pow(Math.Clamp(mat.BaseColor.Y, 0, 1), 2.2f), MathF.Pow(Math.Clamp(mat.BaseColor.Z, 0, 1), 2.2f)) : new Vector3(0.22f);
			if (tex == null && mat == null) flat = new Vector3(0.22f);
			List<int> idx = m.Indices;
			int vc = Math.Min(uv2.Length, m.Vertices.Count);
			for (int t = 0; t + 2 < idx.Count; t += 3)
			{
				int i0 = idx[t], i1 = idx[t + 1], i2 = idx[t + 2];
				if ((uint)i0 >= vc || (uint)i1 >= vc || (uint)i2 >= vc) continue;
				Vector2 a = uv2[i0] * new Vector2(W, H), b = uv2[i1] * new Vector2(W, H), c = uv2[i2] * new Vector2(W, H);
				float det = (b.X - a.X) * (c.Y - a.Y) - (b.Y - a.Y) * (c.X - a.X);
				if (MathF.Abs(det) < 1e-9f || !float.IsFinite(det)) continue;
				int x0 = Math.Max(0, (int)MathF.Floor(MathF.Min(a.X, MathF.Min(b.X, c.X)) - 0.5f) + 1);
				int x1 = Math.Min(W - 1, (int)MathF.Floor(MathF.Max(a.X, MathF.Max(b.X, c.X)) - 0.5f));
				int y0 = Math.Max(0, (int)MathF.Floor(MathF.Min(a.Y, MathF.Min(b.Y, c.Y)) - 0.5f) + 1);
				int y1 = Math.Min(H - 1, (int)MathF.Floor(MathF.Max(a.Y, MathF.Max(b.Y, c.Y)) - 0.5f));
				if (x1 < x0 || y1 < y0 || (long)(x1 - x0 + 1) * (y1 - y0 + 1) > 1 << 22) continue;
				Vector3 w0 = Vector3.Zero, w1 = Vector3.Zero, w2 = Vector3.Zero, fn = Vector3.UnitY;
				if (wpos != null)
				{
					w0 = Vector3.Transform(m.Vertices[i0], it.World); w1 = Vector3.Transform(m.Vertices[i1], it.World); w2 = Vector3.Transform(m.Vertices[i2], it.World);
					Vector3 cr = Vector3.Cross(w1 - w0, w2 - w0);
					fn = cr.LengthSquared() > 1e-12f ? Vector3.Normalize(cr) : Vector3.UnitY;
				}
				Vector2 t0 = Vector2.Zero, t1 = Vector2.Zero, t2 = Vector2.Zero;
				bool hasUv = tex != null && uv0 != null && uv0.Count > Math.Max(i0, Math.Max(i1, i2));
				if (hasUv)
				{
					t0 = uv0![i0]; t1 = uv0[i1]; t2 = uv0[i2];
				}
				int wrote = 0;
				for (int y = y0; y <= y1; y++)
				{
					float py = y + 0.5f;
					for (int x = x0; x <= x1; x++)
					{
						float px = x + 0.5f;
						float l1 = ((px - a.X) * (c.Y - a.Y) - (py - a.Y) * (c.X - a.X)) / det;
						float l2 = ((b.X - a.X) * (py - a.Y) - (b.Y - a.Y) * (px - a.X)) / det;
						if (l1 < -1e-4f || l2 < -1e-4f || l1 + l2 > 1.0001f) continue;
						int o = y * W + x;
						if (cov[o]) continue;
						Vector3 col = flat;
						if (hasUv)
						{
							Vector2 u = t0 + (t1 - t0) * l1 + (t2 - t0) * l2;
							float fu = u.X - MathF.Floor(u.X), fv = u.Y - MathF.Floor(u.Y);
							int sx = Math.Clamp((int)(fu * tw), 0, tw - 1), sy = Math.Clamp((int)(fv * th), 0, th - 1);
							int so = (sy * tw + sx) * 4;
							col = new Vector3(S2L[tex![so]], S2L[tex[so + 1]], S2L[tex[so + 2]]);
						}
						alb[o * 3] = col.X; alb[o * 3 + 1] = col.Y; alb[o * 3 + 2] = col.Z;
						if (wpos != null)
						{
							Vector3 wp = w0 + (w1 - w0) * l1 + (w2 - w0) * l2;
							wpos[o * 3] = wp.X; wpos[o * 3 + 1] = wp.Y; wpos[o * 3 + 2] = wp.Z;
							if (wnrm != null)
							{
								wnrm[o * 3] = fn.X; wnrm[o * 3 + 1] = fn.Y; wnrm[o * 3 + 2] = fn.Z;
							}
						}
						cov[o] = true;
						texels++;
						wrote++;
					}
				}
				if (wrote == 0)
				{
					// triangle smaller than a texel (far / background charts): write the texel under its centroid so it is not left black
					Vector2 ce = (a + b + c) / 3f;
					int cx = Math.Clamp((int)ce.X, 0, W - 1), cy = Math.Clamp((int)ce.Y, 0, H - 1);
					int o = cy * W + cx;
					if (!cov[o])
					{
						Vector3 col = flat;
						if (hasUv)
						{
							Vector2 u = (t0 + t1 + t2) / 3f;
							float fu = u.X - MathF.Floor(u.X), fv = u.Y - MathF.Floor(u.Y);
							int so = (Math.Clamp((int)(fv * th), 0, th - 1) * tw + Math.Clamp((int)(fu * tw), 0, tw - 1)) * 4;
							col = new Vector3(S2L[tex![so]], S2L[tex[so + 1]], S2L[tex[so + 2]]);
						}
						alb[o * 3] = col.X; alb[o * 3 + 1] = col.Y; alb[o * 3 + 2] = col.Z;
						if (wpos != null)
						{
							Vector3 wp = (w0 + w1 + w2) / 3f;
							wpos[o * 3] = wp.X; wpos[o * 3 + 1] = wp.Y; wpos[o * 3 + 2] = wp.Z;
							if (wnrm != null)
							{
								wnrm[o * 3] = fn.X; wnrm[o * 3 + 1] = fn.Y; wnrm[o * 3 + 2] = fn.Z;
							}
						}
						cov[o] = true;
						texels++;
					}
				}
			}
		}
		if (texels == 0)
		{
			return new Result { Width = W, Height = H, Summary = "no charted texels" };
		}
		float[] lc = lm.LightColor!, bc = lm.BaseColor!;
		byte[] ld = lm.LightDir!;
		byte[]? bn = lm.BentNormal;
		Vector3 Dir(byte[] a, int o)
		{
			Vector3 v = new Vector3(a[o] / 255f * 2f - 1f, a[o + 1] / 255f * 2f - 1f, a[o + 2] / 255f * 2f - 1f);
			float len = v.Length();
			return len > 1e-6f ? v / len : Vector3.UnitY;
		}
		// 2) sun direction from the baked sun mask
		Vector3 sunSum = Vector3.Zero;
		double indSum = 0;
		int masked = 0;
		for (int o = 0; o < W * H; o++)
		{
			if (!cov[o]) continue;
			float mask = Math.Clamp(ld[o * 4 + 3] / 255f * 1.2f - 0.0125f, 0f, 1f);
			Vector3 n = bn != null ? Dir(bn, o * 4) : Vector3.UnitY;
			if (mask > 0.5f)
			{
				sunSum += n;
				masked++;
			}
			Vector3 d = Dir(ld, o * 4);
			float nd = MathF.Abs(Vector3.Dot(n, d));
			Vector3 ind = new Vector3(bc[o * 3] + lc[o * 3] * nd, bc[o * 3 + 1] + lc[o * 3 + 1] * nd, bc[o * 3 + 2] + lc[o * 3 + 2] * nd);
			indSum += (ind.X + ind.Y + ind.Z) / 3f;
		}
		Vector3 L = masked > 32 && sunSum.LengthSquared() > 1e-6f ? Vector3.Normalize(sunSum) : Vector3.Normalize(new Vector3(0.35f, 1f, 0.55f));
		float indMean = (float)(indSum / texels);
		float sunScale = p[1] * Math.Max(indMean, 1e-4f) * 2f;   // sun on a surface facing it = 2 x ratio x mean indirect
		if (shared != null)
		{
			L = shared.Value.SunDirection;
			sunScale = shared.Value.SunScale;
		}
		Vector3 sunCol = new Vector3(1.0f, 0.95f, 0.85f) * sunScale;
		// 3) combine + auto exposure (mean pre-tonemap value of a mid-grey surface ~ 0.45)
		float[] lit = new float[W * H * 3];
		double litSum = 0;
		for (int o = 0; o < W * H; o++)
		{
			if (!cov[o]) continue;
			float mask = Math.Clamp(ld[o * 4 + 3] / 255f * 1.2f - 0.0125f, 0f, 1f);
			Vector3 n = bn != null ? Dir(bn, o * 4) : Vector3.UnitY;
			Vector3 d = Dir(ld, o * 4);
			float nd = MathF.Abs(Vector3.Dot(n, d));
			float nl = Math.Clamp(Vector3.Dot(n, L), 0f, 1f) * mask;
			for (int c = 0; c < 3; c++)
			{
				float ind = (bc[o * 3 + c] + lc[o * 3 + c] * nd) * p[2];
				float sun = (c == 0 ? sunCol.X : c == 1 ? sunCol.Y : sunCol.Z) * nl;
				lit[o * 3 + c] = ind + sun;
			}
			litSum += (lit[o * 3] + lit[o * 3 + 1] + lit[o * 3 + 2]) / 3f;
		}
		// exposure from the bright end (90th percentile = sunlit / sky-facing surfaces, a white surface there lands just below white):
		// the mean let sunlit roofs and rails clip to white while half the atlas (house interiors) is near 0
		float p90;
		{
			List<float> s = new List<float>();
			for (int o = 0; o < W * H; o += 13) if (cov[o]) s.Add((lit[o * 3] + lit[o * 3 + 1] + lit[o * 3 + 2]) / 3f);
			s.Sort();
			p90 = s.Count > 10 ? s[s.Count * 9 / 10] : (float)(litSum / texels);
		}
		float exposure = shared?.Exposure ?? p[0] * 1.1f / (Math.Max(p90, 1e-4f) * ToneGain);
		// small ambient floor (the game also lights interiors with probes / runtime lights the atlas does not hold)
		float floor = (shared?.Floor ?? p90 * 0.012f);
		for (int o = 0; o < W * H; o++)
		{
			if (!cov[o]) continue;
			lit[o * 3] += floor; lit[o * 3 + 1] += floor; lit[o * 3 + 2] += floor;
		}
		string pct = "";
		{
			// alignment probe: share of covered texels whose baked light is ~0 when the light layers are read as is / V-flipped / U-flipped / shifted
			int[] zero = new int[5]; int n = 0;
			for (int y = 0; y < H; y += 3)
			{
				for (int x = 0; x < W; x += 3)
				{
					int o = y * W + x;
					if (!cov[o]) continue;
					n++;
					int[] q = { o, (H - 1 - y) * W + x, y * W + (W - 1 - x), y * W + Math.Min(W - 1, x + 1), Math.Min(H - 1, y + 1) * W + x };
					for (int k = 0; k < 5; k++)
					{
						int t = q[k];
						if (bc[t * 3] + bc[t * 3 + 1] + bc[t * 3 + 2] + lc[t * 3] + lc[t * 3 + 1] + lc[t * 3 + 2] < 1e-4f) zero[k]++;
					}
				}
			}
			if (n > 0) pct += $", zero-light share as-is {zero[0] * 100 / n}% flipV {zero[1] * 100 / n}% flipU {zero[2] * 100 / n}% x+1 {zero[3] * 100 / n}% y+1 {zero[4] * 100 / n}%";
			int allZero = 0;
			for (int o = 0; o < W * H; o += 7) if (bc[o * 3] + bc[o * 3 + 1] + bc[o * 3 + 2] + lc[o * 3] + lc[o * 3 + 1] + lc[o * 3 + 2] < 1e-4f) allZero++;
			pct += $", atlas zero share {allZero * 700L / (W * H)}%";
		}
		{
			List<float> s = new List<float>();
			for (int o = 0; o < W * H; o += 17) if (cov[o]) s.Add((lit[o * 3] + lit[o * 3 + 1] + lit[o * 3 + 2]) / 3f);
			s.Sort();
			if (s.Count > 10) pct += $", lit p5 {s[s.Count / 20]:0.000} p25 {s[s.Count / 4]:0.000} p50 {s[s.Count / 2]:0.000} p75 {s[s.Count * 3 / 4]:0.000} p95 {s[s.Count * 19 / 20]:0.000}";
		}
		// 3b) runtime lights (after the exposure, so a bright light does not darken the rest of the level)
		int lightsUsed = 0;
		if (wpos != null && lights != null && p[3] > 0f)
		{
			Vector3 bmin = new Vector3(float.MaxValue), bmax = new Vector3(float.MinValue);
			for (int o = 0; o < W * H; o++)
			{
				if (!cov[o]) continue;
				Vector3 wp = new Vector3(wpos[o * 3], wpos[o * 3 + 1], wpos[o * 3 + 2]);
				bmin = Vector3.Min(bmin, wp); bmax = Vector3.Max(bmax, wp);
			}
			List<RuntimeLight> near = new List<RuntimeLight>();
			foreach (RuntimeLight l in lights)
			{
				Vector3 q = Vector3.Clamp(l.Position, bmin, bmax);
				if (Vector3.DistanceSquared(q, l.Position) < l.Range * l.Range) near.Add(l);
			}
			lightsUsed = near.Count;
			float scale = p[3];
			if (near.Count > 0)
			{
				Parallel.For(0, H, y =>
				{
					for (int x = 0; x < W; x++)
					{
						int o = y * W + x;
						if (!cov[o]) continue;
						Vector3 wp = new Vector3(wpos[o * 3], wpos[o * 3 + 1], wpos[o * 3 + 2]);
						Vector3 n = bn != null ? Dir(bn, o * 4) : new Vector3(wnrm![o * 3], wnrm[o * 3 + 1], wnrm[o * 3 + 2]);
						Vector3 add = Vector3.Zero;
						foreach (RuntimeLight l in near) add += l.Irradiance(wp + n * 0.02f, n);
						lit[o * 3] += add.X * scale; lit[o * 3 + 1] += add.Y * scale; lit[o * 3 + 2] += add.Z * scale;
					}
				});
			}
		}
		byte[] rgba = new byte[W * H * 4];
		byte[] shade = new byte[W * H * 4];
		byte shadeDefault = (byte)Math.Clamp((int)(255f * (1f - 1f / ShadeMax)), 0, 255);
		Parallel.For(0, H, y =>
		{
			for (int x = 0; x < W; x++)
			{
				int o = y * W + x;
				if (!cov[o]) continue;
				for (int c = 0; c < 3; c++)
				{
					rgba[o * 4 + c] = LinearToSrgb(Aces(alb[o * 3 + c] * lit[o * 3 + c] * exposure * ToneGain));
				}
				rgba[o * 4 + 3] = 255;
				float lum = (lit[o * 3] * 0.2126f + lit[o * 3 + 1] * 0.7152f + lit[o * 3 + 2] * 0.0722f) * exposure * ToneGain;
				shade[o * 4 + 3] = (byte)Math.Clamp((int)(255f * (1f - Math.Min(1f, lum / ShadeMax)) + 0.5f), 0, 255);
			}
		});
		// 4) dilate 8 texels so bilinear / mip sampling at chart edges does not pull in black; every texel ends opaque
		bool[] done = (bool[])cov.Clone();
		for (int pass = 0; pass < 8; pass++)
		{
			bool[] next = (bool[])done.Clone();
			for (int y = 0; y < H; y++)
			{
				for (int x = 0; x < W; x++)
				{
					int o = y * W + x;
					if (done[o]) continue;
					int r = 0, g = 0, b = 0, k = 0, sa = 0;
					for (int dy = -1; dy <= 1; dy++)
					{
						int yy = y + dy;
						if (yy < 0 || yy >= H) continue;
						for (int dx = -1; dx <= 1; dx++)
						{
							int xx = x + dx;
							if (xx < 0 || xx >= W) continue;
							int q = yy * W + xx;
							if (!done[q]) continue;
							r += rgba[q * 4]; g += rgba[q * 4 + 1]; b += rgba[q * 4 + 2]; sa += shade[q * 4 + 3]; k++;
						}
					}
					if (k == 0) continue;
					rgba[o * 4] = (byte)(r / k); rgba[o * 4 + 1] = (byte)(g / k); rgba[o * 4 + 2] = (byte)(b / k); rgba[o * 4 + 3] = 255;
					shade[o * 4 + 3] = (byte)(sa / k);
					next[o] = true;
				}
			}
			done = next;
		}
		for (int o = 0; o < W * H; o++)
		{
			rgba[o * 4 + 3] = 255;
			if (!done[o]) shade[o * 4 + 3] = shadeDefault;
		}
		return new Result
		{
			Shared = new Shared(exposure, sunScale, L, floor),
			Rgba = rgba,
			Shade = shade,
			Width = W,
			Height = H,
			SunDirection = L,
			Texels = texels,
			Items = items.Count,
			Exposure = exposure,
			SunScale = sunScale,
			LightsUsed = lightsUsed,
			Summary = $"{items.Count} charted draw item(s), {texels} texel(s) of {W}x{H}, sun mask {masked}, sun dir ({L.X:0.00},{L.Y:0.00},{L.Z:0.00}), mean indirect {indMean:0.0000}, exposure {exposure:0.00}, runtime lights {lightsUsed}/{lights?.Count ?? 0}{pct}"
		};
	}
}
