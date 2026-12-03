using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Numerics;

namespace TLOUSceneEditor.Core;

/// <summary>Finds what is wrong with a workbench place: a gun in the table or in a wall, a bench in a wall or in the air, the camera inside something,
/// a lamp that cannot reach the gun, a gun under the page's list. Everything is measured on the real triangles.</summary>
public sealed class BenchCheck
{
	public sealed class Mesh
	{
		public Vector3[] V = Array.Empty<Vector3>();
		public int[] I = Array.Empty<int>();
		public (int A, int B)[] Edges = Array.Empty<(int, int)>();

		public static Mesh From(IEnumerable<MeshData> parts)
		{
			List<Vector3> v = new List<Vector3>();
			List<int> x = new List<int>();
			foreach (MeshData m in parts)
			{
				int at = v.Count;
				v.AddRange(m.Vertices);
				for (int i = 0; i + 2 < m.Indices.Count; i += 3)
				{
					int a = m.Indices[i], b = m.Indices[i + 1], c = m.Indices[i + 2];
					if (a != b && b != c && a != c && a < m.Vertices.Count && b < m.Vertices.Count && c < m.Vertices.Count)
					{
						x.Add(at + a);
						x.Add(at + b);
						x.Add(at + c);
					}
				}
			}
			HashSet<(int, int)> e = new HashSet<(int, int)>();
			for (int i = 0; i < x.Count; i += 3)
			{
				for (int k = 0; k < 3; k++)
				{
					int a = x[i + k], b = x[i + (k + 1) % 3];
					e.Add((Math.Min(a, b), Math.Max(a, b)));
				}
			}
			return new Mesh { V = v.ToArray(), I = x.ToArray(), Edges = e.ToArray() };
		}

		public Vector3[] Placed(Vector3 pos, Quaternion q) => V.Select(p => pos + Vector3.Transform(p, q)).ToArray();

		/// <summary>The vertices some triangle still uses.</summary>
		public IEnumerable<int> Used => I.Distinct();
	}

	public sealed record Finding(bool Bad, string Text);

	/// <summary>The picture the player gets: 3840 x 2160, the page's own numbers.</summary>
	public const float PageW = 3840f, PageH = 2160f, ListRight = 0.35f * PageW;

	public TriBvh? Level, Bench;
	public List<string> LevelNames = new List<string>();
	private readonly List<int> _near = new List<int>();

	private static string Cm(float m) => m < 0.0095f ? (m * 1000f).ToString("0", CultureInfo.InvariantCulture) + " mm" : (m * 100f).ToString("0.#", CultureInfo.InvariantCulture) + " cm";

	/// <summary>The bench's triangles where it stands.</summary>
	public static TriBvh Build(Mesh m, Vector3 pos, Quaternion q)
	{
		Vector3[] w = m.Placed(pos, q);
		return new TriBvh(m.I.Select(i => w[i]).ToList(), new List<int>(new int[m.I.Length / 3]));
	}

	/// <summary>Every lamp that throws shadows and has a part of the bench in its way to the gun moves the shortest way to a place from which it sees the gun.</summary>
	public static int ClearLamps(BenchPlaces.Place p, Mesh m, IReadOnlyList<BenchPlaces.Gun> guns)
	{
		TriBvh t = Build(m, p.ModelPos, p.ModelTurn);
		float[] us = guns.Select(p.U).Distinct().ToArray();
		bool Blocked(int i) => us.Any(u => !t.Free(p.LampFor(i, u).Item1, p.GunMid(u, 0.04f, 0f), 0.03f));
		List<Vector3> steps = new List<Vector3>();
		for (int z = -2; z <= 10; z++)
		{
			for (int y = -2; y <= 8; y++)
			{
				for (int x = -8; x <= 8; x++)
				{
					steps.Add(new Vector3(x, y, z) * 0.1f);
				}
			}
		}
		steps = steps.OrderBy(d => d.LengthSquared()).ToList();
		int moved = 0;
		for (int i = 0; i < p.Lamps.Length; i++)
		{
			if (p.Lamps[i].Intensity <= 0f || !p.Lamps[i].Shadow || !Blocked(i))
			{
				continue;
			}
			Vector3 at = p.Lamps[i].Pos;
			bool ok = false;
			foreach (Vector3 d in steps)
			{
				p.Lamps[i].Pos = at + d;
				if (!Blocked(i))
				{
					ok = true;
					moved++;
					break;
				}
			}
			if (!ok)
			{
				p.Lamps[i].Pos = at;
			}
		}
		return moved;
	}

	/// <summary>How deep a mesh's edges go through the triangles: the short end of every edge that crosses one. (deepest, where, what)</summary>
	private (float Depth, Vector3 At, int Tag) Through(Mesh m, Vector3[] w, TriBvh t, float lift, Func<Vector3, bool>? keep = null)
	{
		float worst = 0f;
		Vector3 at = default;
		int tag = -1;
		Vector3 up = new Vector3(0f, lift, 0f);
		foreach ((int ea, int eb) in m.Edges)
		{
			Vector3 a = w[ea] + up, b = w[eb] + up;
			t.Touching(Vector3.Min(a, b), Vector3.Max(a, b), _near);
			foreach (int i in _near)
			{
				(Vector3 p, Vector3 q, Vector3 r, int g) = t.At(i);
				Vector3 d = b - a;
				if (!TriBvh.Tri(a, d, p, q, r, out float h) || h > 1f)
				{
					continue;
				}
				Vector3 n = t.Normal(i);
				if (keep != null && !keep(n))
				{
					continue;
				}
				float depth = MathF.Min(MathF.Abs(Vector3.Dot(a - p, n)), MathF.Abs(Vector3.Dot(b - p, n)));
				if (depth > worst)
				{
					(worst, at, tag) = (depth, a + d * h, g);
				}
			}
		}
		return (worst, at, tag);
	}

	private string Name(int tag) => tag >= 0 && tag < LevelNames.Count && LevelNames[tag].Length > 0 ? LevelNames[tag] : "the level";

	/// <summary>The bench itself: walls, floor.</summary>
	public List<Finding> CheckBench(BenchPlaces.Place p, Mesh bench)
	{
		List<Finding> o = new List<Finding>();
		if (Level == null || Level.Count == 0)
		{
			return o;
		}
		if (p.Actor.Length == 0)
		{
			o.Add(new Finding(false, "No bench model: only the guns are put here (a table of the scene must be under them)."));
			return o;
		}
		Vector3[] w = bench.Placed(p.ModelPos, p.ModelTurn);
		(float d, Vector3 at, int tag) = Through(bench, w, Level, 0.03f, n => MathF.Abs(n.Y) < 0.6f);
		if (d > 0.02f)
		{
			Vector3 l = p.Local(at);
			o.Add(new Finding(true, $"The bench goes into {Name(tag)} ({(l.X < 0.6f ? "left" : l.X > 1.3f ? "right" : l.Z < -0.6f ? "back" : "middle")})."));
		}
		float lo = float.MaxValue, hi = float.MinValue;
		Vector3 bl = new Vector3(float.MaxValue), bh = new Vector3(float.MinValue);
		foreach (int i in bench.I)
		{
			Vector3 v = p.Local(w[i]);
			bl = Vector3.Min(bl, v);
			bh = Vector3.Max(bh, v);
		}
		float y0 = bl.Y + 0.6f, ix = MathF.Min(0.12f, (bh.X - bl.X) * 0.2f), iz = MathF.Min(0.12f, (bh.Z - bl.Z) * 0.2f);
		foreach (Vector3 c in new[] { new Vector3(bl.X + ix, y0, bh.Z - iz), new Vector3(bh.X - ix, y0, bh.Z - iz), new Vector3(bl.X + ix, y0, bl.Z + iz), new Vector3(bh.X - ix, y0, bl.Z + iz), new Vector3((bl.X + bh.X) / 2f, y0, (bl.Z + bh.Z) / 2f) })
		{
			(float t, Vector3 _, int _) = Level.Ray(p.World(c), -Vector3.UnitY, 60f);
			float gap = t < 0f ? 60f : t - 0.6f;
			lo = MathF.Min(lo, gap);
			hi = MathF.Max(hi, gap);
		}
		if (lo > 50f)
		{
			o.Add(new Finding(true, "There is no floor under the bench: it stands in empty space."));
		}
		else if (lo > 0.04f)
		{
			o.Add(new Finding(true, $"The bench hangs {Cm(lo)} over the floor."));
		}
		else if (hi > 0.12f)
		{
			o.Add(new Finding(true, $"A corner of the bench hangs {Cm(MathF.Min(hi, 60f))} over the floor (the floor is not level)."));
		}
		else if (lo < -0.05f)
		{
			o.Add(new Finding(true, $"The bench is {Cm(-lo)} deep in the floor."));
		}
		return o;
	}

	/// <summary>One gun on one side: table, walls, camera, lamps, page. pos of the picture: where the gun's box is on the 3840 x 2160 page.</summary>
	public List<Finding> CheckGun(BenchPlaces.Place p, BenchPlaces.Gun g, Mesh m, int flip, out (float X0, float Y0, float X1, float Y1) box)
	{
		List<Finding> o = new List<Finding>();
		string side = flip == 1 ? " (flipped)" : "";
		(Vector3 pos, Quaternion q) = p.GunPose(g, flip);
		Vector3[] w = m.Placed(pos, q);
		int[] used = m.Used.ToArray();
		if (Bench != null)
		{
			(float d, Vector3 at, int _) = Through(m, w, Bench, 0.004f);
			if (d > 0.004f)
			{
				Vector3 l = p.Local(at);
				o.Add(new Finding(true, $"{g}{side}: goes {Cm(d)} into the {(l.Z < -0.62f ? "back" : "table")} of the bench (at {l.X:0.00}, {l.Z:0.00})."));
			}
			float low = used.Length > 0 ? used.Min(i => w[i].Y) : 0f;
			float table = p.World(new Vector3(0f, p.Spot.Y + p.Long.Y * p.U(g), 0f)).Y;
			if (low < table - 0.012f)
			{
				o.Add(new Finding(true, $"{g}{side}: a part hangs {Cm(table - low)} below the table top."));
			}
			Vector3 mid = p.GunMid(p.U(g), 0.1f, 0f);
			float t = Bench.Ray(mid, -Vector3.UnitY, 3f).T;
			if (t < 0f)
			{
				o.Add(new Finding(true, $"{g}{side}: lies beside the bench."));
			}
			else if (t - 0.1f > 0.02f)
			{
				o.Add(new Finding(true, $"{g}{side}: floats {Cm(t - 0.1f)} over the table."));
			}
		}
		if (Level != null)
		{
			(float d, Vector3 _, int tag) = Through(m, w, Level, 0f);
			if (d > 0.004f)
			{
				o.Add(new Finding(true, $"{g}{side}: goes {Cm(d)} into {Name(tag)}."));
			}
		}
		// the picture
		(Vector3 eye, Vector3 fwd, float fov) = p.Camera(g, 0f);
		Vector3 right = Vector3.Normalize(new Vector3(-fwd.Z, 0f, fwd.X)), up = Vector3.Cross(right, fwd);
		float th = MathF.Tan(fov * 0.5f * BenchPlaces.Rad);
		box = (float.MaxValue, float.MaxValue, float.MinValue, float.MinValue);
		int hidden = 0, seen = 0, step = Math.Max(1, used.Length / 160);
		for (int k = 0; k < used.Length; k++)
		{
			Vector3 v = w[used[k]], r = v - eye;
			float z = Vector3.Dot(r, fwd);
			if (z <= 0.01f)
			{
				continue;
			}
			float x = (Vector3.Dot(r, right) / (z * th) * 0.5f + 0.5f) * PageW, y = (0.5f - Vector3.Dot(r, up) / (z * th * 9f / 16f) * 0.5f) * PageH;
			box = (MathF.Min(box.X0, x), MathF.Min(box.Y0, y), MathF.Max(box.X1, x), MathF.Max(box.Y1, y));
			if (k % step == 0)
			{
				seen++;
				if ((Level != null && !Level.Free(eye, v, 0.02f)) || (Bench != null && !Bench.Free(eye, v, 0.02f)))
				{
					hidden++;
				}
			}
		}
		if (box.X0 < ListRight - 8f)
		{
			o.Add(new Finding(true, $"{g}{side}: {(ListRight - box.X0) / PageW * 100f:0} % of the picture's width of it is under the list."));
		}
		if (box.X1 > PageW || box.Y0 < 0f || box.Y1 > PageH)
		{
			o.Add(new Finding(true, $"{g}{side}: goes out of the picture ({(box.X1 > PageW ? "right" : box.Y0 < 0f ? "top" : "bottom")})."));
		}
		if (seen > 0 && hidden * 100 > seen * 8)
		{
			o.Add(new Finding(true, $"{g}{side}: {hidden * 100 / seen} % of it is hidden behind something."));
		}
		// the camera
		TriBvh?[] all = { Level, Bench };
		float near = float.MaxValue;
		for (int a = 0; a < 26; a++)
		{
			float ph = MathF.Acos(1f - 2f * (a + 0.5f) / 26f), ta = a * 2.399963f;
			Vector3 d = new Vector3(MathF.Sin(ph) * MathF.Cos(ta), MathF.Cos(ph), MathF.Sin(ph) * MathF.Sin(ta));
			foreach (TriBvh? t in all)
			{
				float h = t?.Ray(eye, d, 0.25f).T ?? -1f;
				if (h >= 0f)
				{
					near = MathF.Min(near, h);
				}
			}
		}
		if (near < 0.12f)
		{
			o.Add(new Finding(true, $"{g}{side}: the camera is {Cm(near)} from something (it may be inside it)."));
		}
		// the lamps
		float u = p.U(g);
		Vector3 gm = p.GunMid(u, 0.04f, 0f);
		for (int i = 0; i < 3; i++)
		{
			if (p.Lamps[i].Intensity <= 0f)
			{
				continue;
			}
			(Vector3 lp, Vector3 la, float _) = p.LampFor(i, u);
			if (p.Lamps[i].Shadow && ((Level != null && !Level.Free(lp, gm, 0.03f)) || (Bench != null && !Bench.Free(lp, gm, 0.03f))))
			{
				o.Add(new Finding(true, $"Lamp {i + 1}: something stands between it and the {g} ({(Bench != null && !Bench.Free(lp, gm, 0.03f) ? "the bench" : "the level")}), so it gets its shadow."));
			}
			Vector3 ld = Vector3.Normalize(la - lp);
			int lit = 0;
			for (int k = 0; k < used.Length; k += step)
			{
				if (Vector3.Dot(Vector3.Normalize(w[used[k]] - lp), ld) > MathF.Cos(p.Lamps[i].Cone * 0.5f * BenchPlaces.Rad))
				{
					lit++;
				}
			}
			int n = (used.Length + step - 1) / step;
			if (n > 0 && lit * 100 < n * 35)
			{
				o.Add(new Finding(false, $"Lamp {i + 1}: only {lit * 100 / n} % of the {g} is in its light."));
			}
		}
		return o;
	}

	/// <summary>Share of the player's picture (0..1) that shows nothing at all (no level, no bench).</summary>
	public float Empty(BenchPlaces.Place p, BenchPlaces.Gun g)
	{
		(Vector3 eye, Vector3 fwd, float fov) = p.Camera(g, 0f);
		Vector3 right = Vector3.Normalize(new Vector3(-fwd.Z, 0f, fwd.X)), up = Vector3.Cross(right, fwd);
		float th = MathF.Tan(fov * 0.5f * BenchPlaces.Rad);
		int none = 0, all = 0;
		for (int y = 0; y < 18; y++)
		{
			for (int x = 0; x < 32; x++)
			{
				Vector3 d = Vector3.Normalize(fwd + right * (((x + 0.5f) / 16f - 1f) * th) + up * ((1f - (y + 0.5f) / 9f) * th * 9f / 16f));
				all++;
				if ((Level == null || Level.Ray(eye, d, 400f).T < 0f) && (Bench == null || Bench.Ray(eye, d, 10f).T < 0f))
				{
					none++;
				}
			}
		}
		return (float)none / all;
	}
}
