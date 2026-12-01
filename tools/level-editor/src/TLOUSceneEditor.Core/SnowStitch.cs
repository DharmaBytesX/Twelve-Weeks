using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Runtime.CompilerServices;

namespace TLOUSceneEditor.Core;

/// <summary>Snow Stitch (connect two snow meshes across a gap). Same algorithm as tools/maps/snow_stitch.py (the offline reference):
/// open boundary edges of both meshes, every boundary vertex pairs with the nearest point of the other mesh's open boundary within the gap limits and moves to the
/// midpoint (a move longer than MaxMove is refused: gap too wide, extend with the snow tool first), the vertices within Ring metres follow with a smoothstep falloff.
/// The result is a standard "morph" entry (op "displace"): the original surface triangles that touch a moving vertex + the per-vertex move (level_morph.displace_fn),
/// and the stitched seam curve from which the build derives the collision field.</summary>
public sealed class StitchParams
{
	public float MaxGapH = 1.5f, MaxGapV = 0.5f, Ring = 2.0f, MaxMove = 1.0f, Zone = 0.5f;
}

public sealed class StitchSide
{
	public Vector3[] U = Array.Empty<Vector3>();         // welded world positions
	public int[][] T = Array.Empty<int[]>();             // triangles over U
	public Vector3[] Delta = Array.Empty<Vector3>();     // per welded vertex move
	public int[] Moved = Array.Empty<int>();             // boundary vertices that found a partner
	public int TooWide, BoundaryVerts, Candidates;
	public float MaxMoveSeen, MaxGapSeen, ClosestH = float.MaxValue;   // ClosestH: smallest horizontal distance of any open-edge vertex to the other mesh's open edge
}

/// <summary>The displacement field of an "displace" entry (level_morph.displace_fn): a point under one of the stored triangles (horizontally) moves by the barycentric blend of its corners' moves.</summary>
public sealed class StitchField
{
	public const float YTol = 0.6f;
	private readonly float[][] _v;
	private readonly int[][] _t;

	public StitchField(float[][] v, int[][] t)
	{
		_v = v; _t = t;
	}

	private static readonly ConditionalWeakTable<GeoEditEntry, StitchField> Cache = new ConditionalWeakTable<GeoEditEntry, StitchField>();

	public static StitchField? Of(GeoEditEntry g)
	{
		if (g.FieldV == null || g.FieldT == null)
		{
			return null;
		}
		return Cache.GetValue(g, e => new StitchField(e.FieldV!, e.FieldT!));
	}

	public Vector3 Delta(Vector3 p)
	{
		float best = float.MaxValue;
		Vector3 d = Vector3.Zero;
		foreach (int[] t in _t)
		{
			float[] a = _v[t[0]], b = _v[t[1]], c = _v[t[2]];
			float e1x = b[0] - a[0], e1z = b[2] - a[2], e2x = c[0] - a[0], e2z = c[2] - a[2];
			float den = e1x * e2z - e2x * e1z;
			if (MathF.Abs(den) < 1e-12f)
			{
				continue;
			}
			float dx = p.X - a[0], dz = p.Z - a[2];
			float v = (dx * e2z - e2x * dz) / den, w = (e1x * dz - dx * e1z) / den, u = 1f - v - w;
			if (u < -1e-3f || v < -1e-3f || w < -1e-3f)
			{
				continue;
			}
			float dy = MathF.Abs(p.Y - (u * a[1] + v * b[1] + w * c[1]));
			if (dy > YTol || dy >= best)
			{
				continue;
			}
			best = dy;
			float uu = MathF.Max(u, 0), vv = MathF.Max(v, 0), ww = MathF.Max(w, 0), s = MathF.Max(uu + vv + ww, 1e-12f);
			d = new Vector3((uu * a[3] + vv * b[3] + ww * c[3]) / s, (uu * a[4] + vv * b[4] + ww * c[4]) / s, (uu * a[5] + vv * b[5] + ww * c[5]) / s);
		}
		return d;
	}
}

public static class SnowStitch
{
	public const float Weld = 0.002f;

	/// <summary>Welds positions (2 mm) -> (unique positions, welded id per input vertex).</summary>
	public static (Vector3[] U, int[] Map) WeldPositions(IReadOnlyList<Vector3> w)
	{
		Dictionary<(long, long, long), int> map = new Dictionary<(long, long, long), int>();
		List<Vector3> u = new List<Vector3>();
		int[] id = new int[w.Count];
		for (int i = 0; i < w.Count; i++)
		{
			(long, long, long) k = ((long)MathF.Round(w[i].X / Weld), (long)MathF.Round(w[i].Y / Weld), (long)MathF.Round(w[i].Z / Weld));
			if (!map.TryGetValue(k, out int n))
			{
				map[k] = n = u.Count;
				u.Add(w[i]);
			}
			id[i] = n;
		}
		return (u.ToArray(), id);
	}

	/// <summary>Live (non-degenerate) triangles of a mesh over welded ids.</summary>
	public static int[][] WeldTris(MeshData m, int[] map)
	{
		List<int[]> t = new List<int[]>();
		int n = m.Indices.Count / 3;
		for (int i = 0; i < n; i++)
		{
			int a = m.Indices[3 * i], b = m.Indices[3 * i + 1], c = m.Indices[3 * i + 2];
			if (a == b || (uint)a >= (uint)map.Length || (uint)b >= (uint)map.Length || (uint)c >= (uint)map.Length)
			{
				continue;
			}
			int x = map[a], y = map[b], z = map[c];
			if (x == y || y == z || x == z)
			{
				continue;
			}
			t.Add(new[] { x, y, z });
		}
		return t.ToArray();
	}

	/// <summary>Open edges (used by exactly one triangle) -> (their segments over welded ids, the vertices on them).</summary>
	public static (List<(int, int)> Seg, HashSet<int> Verts) Boundary(int[][] tris)
	{
		Dictionary<(int, int), int> cnt = new Dictionary<(int, int), int>();
		foreach (int[] t in tris)
		{
			for (int k = 0; k < 3; k++)
			{
				int a = t[k], b = t[(k + 1) % 3];
				(int, int) e = a < b ? (a, b) : (b, a);
				cnt[e] = cnt.TryGetValue(e, out int c) ? c + 1 : 1;
			}
		}
		List<(int, int)> seg = cnt.Where(kv => kv.Value == 1).Select(kv => kv.Key).ToList();
		HashSet<int> vs = new HashSet<int>();
		foreach ((int a, int b) in seg)
		{
			vs.Add(a); vs.Add(b);
		}
		return (seg, vs);
	}

	private static Vector3 NearestOnSegment(Vector3 p, Vector3 a, Vector3 b)
	{
		Vector3 ab = b - a;
		float l2 = Math.Max(Vector3.Dot(ab, ab), 1e-12f);
		float t = Math.Clamp(Vector3.Dot(p - a, ab) / l2, 0f, 1f);
		return a + t * ab;
	}

	private static float Smooth(float d, float r)
	{
		float s = Math.Clamp(1f - d / r, 0f, 1f);
		return s * s * (3f - 2f * s);
	}

	/// <summary>Moves of mesh (U, T) against the other mesh's open boundary.</summary>
	public static StitchSide PlanSide(Vector3[] U, int[][] T, Vector3[] Uo, int[][] To, StitchParams p)
	{
		StitchSide r = new StitchSide { U = U, T = T, Delta = new Vector3[U.Length] };
		(List<(int, int)> seg, HashSet<int> bv) = Boundary(T);
		(List<(int, int)> sego, HashSet<int> bvo) = Boundary(To);
		r.BoundaryVerts = bv.Count;
		if (bv.Count == 0 || bvo.Count == 0)
		{
			return r;
		}
		List<int> moved = new List<int>();
		foreach (int v in bv)
		{
			Vector3 a = U[v];
			Vector3 bestQ = default;
			float best = float.MaxValue;
			foreach ((int s0, int s1) in sego)
			{
				Vector3 q = NearestOnSegment(a, Uo[s0], Uo[s1]);
				float d = Vector3.DistanceSquared(a, q);
				if (d < best)
				{
					best = d; bestQ = q;
				}
			}
			Vector3 dq = bestQ - a;
			float dh = MathF.Sqrt(dq.X * dq.X + dq.Z * dq.Z), dv = MathF.Abs(dq.Y);
			r.ClosestH = Math.Min(r.ClosestH, dh);
			if (dh > p.MaxGapH || dv > p.MaxGapV)
			{
				continue;
			}
			r.Candidates++;
			r.MaxGapSeen = Math.Max(r.MaxGapSeen, dq.Length());
			Vector3 mv = dq * 0.5f;
			if (mv.Length() > p.MaxMove)
			{
				r.TooWide++;
				continue;
			}
			r.MaxMoveSeen = Math.Max(r.MaxMoveSeen, mv.Length());
			r.Delta[v] = mv;
			moved.Add(v);
		}
		r.Moved = moved.ToArray();
		if (moved.Count > 0)
		{
			HashSet<int> isMoved = new HashSet<int>(moved);
			for (int i = 0; i < U.Length; i++)
			{
				if (isMoved.Contains(i))
				{
					continue;
				}
				float bd = float.MaxValue;
				int bj = -1;
				foreach (int j in moved)
				{
					float dx = U[i].X - U[j].X, dz = U[i].Z - U[j].Z, d2 = dx * dx + dz * dz;
					if (d2 < bd)
					{
						bd = d2; bj = j;
					}
				}
				float d = MathF.Sqrt(bd);
				if (d <= p.Ring)
				{
					r.Delta[i] = r.Delta[bj] * Smooth(d, p.Ring);
				}
			}
		}
		return r;
	}

	/// <summary>The "displace" morph entry of one side (null when nothing moves). W = world positions of every vertex of the render submesh (current state).</summary>
	public static GeoEditEntry? MakeEntry(string name, string level, string asset, string mesh, Vector3[] W, StitchSide s, StitchParams p)
	{
		int n = s.U.Length;
		bool[] mv = new bool[n];
		bool any = false;
		for (int i = 0; i < n; i++)
		{
			mv[i] = Math.Abs(s.Delta[i].X) > 1e-5f || Math.Abs(s.Delta[i].Y) > 1e-5f || Math.Abs(s.Delta[i].Z) > 1e-5f;
			any |= mv[i];
		}
		if (!any)
		{
			return null;
		}
		List<int[]> ts = s.T.Where(t => mv[t[0]] || mv[t[1]] || mv[t[2]]).ToList();
		SortedSet<int> usedSet = new SortedSet<int>(ts.SelectMany(t => t));
		int[] used = usedSet.ToArray();
		Dictionary<int, int> re = new Dictionary<int, int>();
		for (int i = 0; i < used.Length; i++)
		{
			re[used[i]] = i;
		}
		GeoEditEntry g = new GeoEditEntry { Kind = "morph", Version = 1, Name = name, Level = level, Asset = asset, Mesh = mesh, Op = "displace", Collision = "match", Active = true };
		g.FieldV = used.Select(i => new[] { s.U[i].X, s.U[i].Y, s.U[i].Z, s.Delta[i].X, s.Delta[i].Y, s.Delta[i].Z }).ToArray();
		g.FieldT = ts.Select(t => new[] { re[t[0]], re[t[1]], re[t[2]] }).ToArray();
		// every render vertex sitting on a moving welded position
		HashSet<int> movingIds = new HashSet<int>(Enumerable.Range(0, n).Where(i => mv[i]));
		int[] map = WeldMap(s.U, W);
		g.Verts = Enumerable.Range(0, W.Length).Where(i => map[i] >= 0 && movingIds.Contains(map[i])).ToList();
		Vector3 lo = new Vector3(float.MaxValue), hi = new Vector3(float.MinValue);
		foreach (int i in used)
		{
			lo = Vector3.Min(lo, s.U[i]); hi = Vector3.Max(hi, s.U[i]);
		}
		g.Box = new[] { lo.X - p.Zone, lo.Y - 0.8f, lo.Z - p.Zone, hi.X + p.Zone, hi.Y + 0.8f, hi.Z + p.Zone };
		// the stitched seam curve: open-edge segments whose both ends moved with a partner, at their NEW positions
		HashSet<int> partner = new HashSet<int>(s.Moved);
		g.SeamSegs = Boundary(s.T).Seg.Where(e => partner.Contains(e.Item1) && partner.Contains(e.Item2))
			.Select(e => new[] { s.U[e.Item1] + s.Delta[e.Item1], s.U[e.Item2] + s.Delta[e.Item2] }.SelectMany(v => new[] { v.X, v.Y, v.Z }).ToArray()).ToList();
		return g;
	}

	/// <summary>welded id of each render vertex (-1: not on any welded position)</summary>
	private static int[] WeldMap(Vector3[] U, Vector3[] W)
	{
		Dictionary<(long, long, long), int> map = new Dictionary<(long, long, long), int>();
		for (int i = 0; i < U.Length; i++)
		{
			map[((long)MathF.Round(U[i].X / Weld), (long)MathF.Round(U[i].Y / Weld), (long)MathF.Round(U[i].Z / Weld))] = i;
		}
		int[] r = new int[W.Length];
		for (int i = 0; i < W.Length; i++)
		{
			r[i] = map.TryGetValue(((long)MathF.Round(W[i].X / Weld), (long)MathF.Round(W[i].Y / Weld), (long)MathF.Round(W[i].Z / Weld)), out int id) ? id : -1;
		}
		return r;
	}
}
