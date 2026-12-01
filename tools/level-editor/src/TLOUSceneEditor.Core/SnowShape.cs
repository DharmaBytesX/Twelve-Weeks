using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;

namespace TLOUSceneEditor.Core;

/// <summary>Snow morph ("snow" op of tools/maps/level_morph.py), the same formula for the live preview:
/// y = base + bank(d) + rough(x, z), blended with the vertex's own height over EdgeFade metres inside the selection boundary.
/// d = horizontal distance to the nearest near-vertical collision triangle (|normal.y| &lt; 0.5) that touches the snow level; bank = h * (1 - d/w)^p;
/// rough = low-frequency noise in [0, rough] (three plane waves, xorshift32 seed, wavelength 2..4 m).
/// Approximation vs. the build: the editor samples the projected triangle edges every 0.1 m per edge (the build uses power-of-two sample counts per
/// length class), so d differs by well under 0.05 m; the build reads the level's collision pak, the editor the loaded collision overlay (same triangles).</summary>
public sealed class SnowShape
{
	public const float EdgeFade = 0.75f;
	public const float Steep = 0.5f;
	public const float DefaultBankH = 0.22f, DefaultBankW = 1.4f, DefaultBankP = 3.0f, DefaultRough = 0.08f;

	public float Base, BankH, BankW, BankP, Rough;
	public uint Seed;
	private readonly (float kx, float kz, float ph)[] _waves = new (float, float, float)[3];
	private readonly Dictionary<long, List<Vector2>> _grid = new Dictionary<long, List<Vector2>>();
	private float _cell = 1f;
	private readonly Dictionary<long, List<Vector2>> _bgrid = new Dictionary<long, List<Vector2>>();

	public static uint SeedOf(string name)
	{
		uint h = 2166136261;
		foreach (byte b in System.Text.Encoding.UTF8.GetBytes(name))
		{
			h = unchecked((h ^ b) * 16777619u);
		}
		return h;
	}

	public SnowShape(float baseY, float bankH, float bankW, float bankP, float rough, uint seed)
	{
		Base = baseY; BankH = bankH; BankW = Math.Max(bankW, 1e-3f); BankP = bankP; Rough = rough; Seed = seed;
		uint x = seed != 0 ? seed : 0x9E3779B9u;
		double Next()
		{
			x ^= x << 13;
			x ^= x >> 17;
			x ^= x << 5;
			return x / 4294967296.0;
		}
		for (int i = 0; i < 3; i++)
		{
			double ang = Next() * 2 * Math.PI, lam = 2.0 + 2.0 * Next(), ph = Next() * 2 * Math.PI;
			_waves[i] = ((float)(Math.Cos(ang) / lam * 2 * Math.PI), (float)(Math.Sin(ang) / lam * 2 * Math.PI), (float)ph);
		}
		_cell = Math.Max(BankW, 0.25f);
	}

	private long Key(float x, float z) => ((long)(int)Math.Floor(x / _cell) << 32) ^ (uint)(int)Math.Floor(z / _cell);

	/// <summary>Wall sample points (xz) from the collision triangles (9 floats each).</summary>
	public void SetWalls(float[] tris, int count, float[] box)
	{
		_grid.Clear();
		float m = BankW + 1f;
		for (int i = 0; i < count; i++)
		{
			int o = i * 9;
			Vector3 a = new Vector3(tris[o], tris[o + 1], tris[o + 2]), b = new Vector3(tris[o + 3], tris[o + 4], tris[o + 5]), c = new Vector3(tris[o + 6], tris[o + 7], tris[o + 8]);
			float x0 = Math.Min(a.X, Math.Min(b.X, c.X)), x1 = Math.Max(a.X, Math.Max(b.X, c.X));
			float z0 = Math.Min(a.Z, Math.Min(b.Z, c.Z)), z1 = Math.Max(a.Z, Math.Max(b.Z, c.Z));
			if (x1 < box[0] - m || x0 > box[3] + m || z1 < box[2] - m || z0 > box[5] + m)
			{
				continue;
			}
			float y0 = Math.Min(a.Y, Math.Min(b.Y, c.Y)), y1 = Math.Max(a.Y, Math.Max(b.Y, c.Y));
			if (y1 < Base - 0.1f || y0 > Base + 0.8f)
			{
				continue;
			}
			Vector3 n = Vector3.Cross(b - a, c - a);
			float ln = n.Length();
			if (ln < 1e-12f || Math.Abs(n.Y) >= Steep * ln)
			{
				continue;
			}
			Vector3[] v = { a, b, c };
			for (int e = 0; e < 3; e++)
			{
				Vector3 p = v[e], q = v[(e + 1) % 3];
				float len = new Vector2(q.X - p.X, q.Z - p.Z).Length();
				int k = (int)Math.Min(Math.Max(Math.Ceiling(len / 0.1f), 1), 2000);
				for (int s = 0; s <= k; s++)
				{
					float t = (float)s / k;
					float px = p.X + (q.X - p.X) * t, pz = p.Z + (q.Z - p.Z) * t;
					long key = Key(px, pz);
					if (!_grid.TryGetValue(key, out List<Vector2>? l))
					{
						_grid[key] = l = new List<Vector2>();
					}
					l.Add(new Vector2(px, pz));
				}
			}
		}
	}

	public int WallSampleCount => _grid.Values.Sum(l => l.Count);

	private static float Nearest(Dictionary<long, List<Vector2>> grid, float cell, float x, float z, float reach, Func<float, float, long> key)
	{
		int r = (int)Math.Ceiling(reach / cell);
		int cx = (int)Math.Floor(x / cell), cz = (int)Math.Floor(z / cell);
		float best = float.MaxValue;
		for (int i = -r; i <= r; i++)
		{
			for (int j = -r; j <= r; j++)
			{
				if (grid.TryGetValue(((long)(cx + i) << 32) ^ (uint)(cz + j), out List<Vector2>? l))
				{
					foreach (Vector2 s in l)
					{
						float d = (float)Math.Sqrt((s.X - x) * (s.X - x) + (s.Y - z) * (s.Y - z));
						if (d < best)
						{
							best = d;
						}
					}
				}
			}
		}
		return best;
	}

	/// <summary>The selection's boundary vertices (selected vertices sharing a live triangle with an unselected one), xz.</summary>
	public void SetBoundary(MeshData m, IEnumerable<int> selVerts, Matrix4x4 world)
	{
		_bgrid.Clear();
		HashSet<int> sel = new HashSet<int>(selVerts);
		HashSet<int> b = new HashSet<int>();
		for (int t = 0; t + 2 < m.Indices.Count; t += 3)
		{
			int i0 = m.Indices[t], i1 = m.Indices[t + 1], i2 = m.Indices[t + 2];
			if (i0 == i1)
			{
				continue;
			}
			int n = (sel.Contains(i0) ? 1 : 0) + (sel.Contains(i1) ? 1 : 0) + (sel.Contains(i2) ? 1 : 0);
			if (n == 0 || n == 3)
			{
				continue;
			}
			foreach (int i in new[] { i0, i1, i2 })
			{
				if (sel.Contains(i))
				{
					b.Add(i);
				}
			}
		}
		foreach (int i in b)
		{
			Vector3 w = Vector3.Transform(m.Vertices[i], world);
			long key = ((long)(int)Math.Floor(w.X / EdgeFade) << 32) ^ (uint)(int)Math.Floor(w.Z / EdgeFade);
			if (!_bgrid.TryGetValue(key, out List<Vector2>? l))
			{
				_bgrid[key] = l = new List<Vector2>();
			}
			l.Add(new Vector2(w.X, w.Z));
		}
	}

	public float RoughAt(float x, float z)
	{
		double t = 0;
		foreach (var (kx, kz, ph) in _waves)
		{
			t += Math.Sin(kx * x + kz * z + ph);
		}
		return 0.5f + 0.5f * (float)Math.Clamp(t / 2.0, -1.0, 1.0);
	}

	public float BankAt(float d)
	{
		float u = Math.Clamp(1f - d / BankW, 0f, 1f);
		return BankH * (float)Math.Pow(u, BankP);
	}

	/// <summary>New world y of a point (x, yOld, z).</summary>
	public float Apply(float x, float yOld, float z)
	{
		float d = _grid.Count > 0 ? Nearest(_grid, _cell, x, z, BankW, null!) : float.MaxValue;
		float tgt = Base + (d < BankW ? BankAt(d) : 0f) + Rough * RoughAt(x, z);
		float w = 1f;
		if (_bgrid.Count > 0)
		{
			float db = Nearest(_bgrid, EdgeFade, x, z, EdgeFade, null!);
			float t = Math.Clamp(db / EdgeFade, 0f, 1f);
			w = t * t * (3 - 2 * t);
		}
		return yOld + (tgt - yOld) * w;
	}
}
