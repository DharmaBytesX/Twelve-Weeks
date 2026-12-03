using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;

namespace TLOUSceneEditor.Core;

/// <summary>Finds free places for the workbench around a point of the scene: on a level floor, its back to a wall, nothing in the way of the gun, the lamps
/// or the player's camera. Everything is measured on the level's triangles.</summary>
public static class BenchSpots
{
	public sealed record Spot(Vector3 Pos, float Yaw, bool Wall, bool Seen, float Far);

	/// <summary>The gap between the bench's middle and the floor under it; -1: no floor within max.</summary>
	public static float Gap(TriBvh level, BenchPlaces.Place p, Vector3 middle, float max)
	{
		float t = level.Ray(p.World(middle + new Vector3(0f, 0.7f, 0f)), -Vector3.UnitY, max + 0.7f).T;
		return t < 0f ? -1f : MathF.Max(0f, t - 0.7f);
	}

	/// <summary>"around": the feet of the scene's characters. The nearest places first, places with a wall behind them before free ones.</summary>
	public static List<Spot> Find(BenchCheck check, BenchPlaces.Place place, BenchCheck.Mesh bench, IReadOnlyList<(BenchPlaces.Gun G, BenchCheck.Mesh M)> guns, IReadOnlyList<Vector3> around, int want, Func<bool> stop)
	{
		List<Spot> ok = new List<Spot>();
		TriBvh? level = check.Level;
		if (level == null || level.Count == 0 || around.Count == 0)
		{
			return ok;
		}
		// the bench in its own layout
		Vector3 lo = new Vector3(float.MaxValue), hi = new Vector3(float.MinValue);
		Vector3[] w = bench.Placed(place.ModelPos, place.ModelTurn);
		foreach (int i in bench.I)
		{
			Vector3 v = place.Local(w[i]);
			lo = Vector3.Min(lo, v);
			hi = Vector3.Max(hi, v);
		}
		if (bench.I.Length == 0)
		{
			(lo, hi) = (BenchPlaces.BenchMin, BenchPlaces.BenchMax);
		}
		float half = (hi.X - lo.X) * 0.5f, deep = hi.Z - lo.Z, mx = (lo.X + hi.X) * 0.5f;
		Vector3 feet = around[0];
		List<Spot> all = new List<Spot>();
		for (float dz = -14f; dz <= 14f; dz += 0.5f)
		{
			for (float dx = -14f; dx <= 14f; dx += 0.5f)
			{
				if (stop())
				{
					return ok;
				}
				Vector3 o = feet + new Vector3(dx, 1.4f, dz);
				(float t, Vector3 n, int _) = level.Ray(o, -Vector3.UnitY, 2.2f);
				if (t < 0f || MathF.Abs(n.Y) < 0.95f)
				{
					continue;
				}
				Vector3 floor = o - new Vector3(0f, t, 0f);
				if (level.Ray(floor + new Vector3(0f, 0.05f, 0f), Vector3.UnitY, 2.7f).T >= 0f)
				{
					continue;
				}
				List<(Vector3 Back, Vector3 Dir, bool Wall)> at = new List<(Vector3, Vector3, bool)>();
				for (int a = 0; a < 16; a++)
				{
					float r = a * MathF.PI / 8f;
					Vector3 d = new Vector3(MathF.Sin(r), 0f, MathF.Cos(r));
					(float h, Vector3 wn, int _) = level.Ray(floor + new Vector3(0f, 0.9f, 0f), d, 2.2f);
					if (h < 0f || MathF.Abs(wn.Y) > 0.25f)
					{
						continue;
					}
					Vector3 f = Vector3.Normalize(new Vector3(wn.X, 0f, wn.Z));   // out of the wall
					if (Vector3.Dot(f, d) > 0f)
					{
						f = -f;
					}
					if (Vector3.Dot(f, d) > -0.9f)
					{
						continue;
					}
					Vector3 side = new Vector3(f.Z, 0f, -f.X);
					float near = h, far = h;
					bool flat = true;
					foreach (float y in new[] { 0.4f, 0.9f })
					{
						foreach (float x in new[] { -0.9f, 0f, 0.9f })
						{
							float k = level.Ray(floor + side * (x * half) + new Vector3(0f, y, 0f), -f, 3.0f).T;
							flat &= k >= 0f;
							near = MathF.Min(near, k);
							far = MathF.Max(far, k);
						}
					}
					if (flat && far - near < 0.6f)
					{
						at.Add((floor - f * (near - 0.04f), f, true));
					}
				}
				for (int a = 0; a < 4; a++)
				{
					float r = a * MathF.PI / 2f;
					Vector3 f = new Vector3(MathF.Sin(r), 0f, MathF.Cos(r));
					at.Add((floor - f * (deep * 0.5f), f, false));
				}
				foreach (var (back, f, wall) in at)
				{
					Vector3 mid = back + f * (deep * 0.5f);
					if (around.Any(c => new Vector2(c.X - mid.X, c.Z - mid.Z).Length() < 1.6f) || (feet - mid).Length() > 15f)
					{
						continue;
					}
					float yaw = MathF.Atan2(f.X, f.Z) / BenchPlaces.Rad;
					BenchPlaces.Place p = place.Copy();
					p.Yaw = MathF.Round(yaw, 2);
					p.Pos = default;
					Vector3 pos = back - p.World(new Vector3(mx, lo.Y, lo.Z));
					bool seen = level.Free(feet + new Vector3(0f, 1.6f, 0f), mid + f * (deep * 0.5f + 0.3f) + new Vector3(0f, 1.3f, 0f), 0.05f);
					all.Add(new Spot(pos, p.Yaw, wall, seen, (feet - mid).Length()));
				}
			}
		}
		int tried = 0;
		foreach (Spot s in all.OrderByDescending(s => s.Seen).ThenByDescending(s => s.Wall).ThenBy(s => s.Far))
		{
			if (ok.Count >= want || stop() || tried > 1500)
			{
				break;
			}
			if (ok.Any(q => (q.Pos - s.Pos).Length() < 2f))
			{
				continue;
			}
			tried++;
			BenchPlaces.Place p = place.Copy();
			p.Yaw = s.Yaw;
			p.Pos = s.Pos;
			// the middle of five floor heights; they must be nearly the same
			List<float> y = new List<float>();
			foreach (Vector2 c in new[] { new Vector2(0.1f, 0.1f), new Vector2(0.9f, 0.1f), new Vector2(0.1f, 0.9f), new Vector2(0.9f, 0.9f), new Vector2(0.5f, 0.5f) })
			{
				Vector3 q = p.World(new Vector3(lo.X + (hi.X - lo.X) * c.X, lo.Y + 0.6f, lo.Z + deep * c.Y));
				float t = level.Ray(q, -Vector3.UnitY, 1.4f).T;
				if (t >= 0f)
				{
					y.Add(q.Y - t);
				}
			}
			if (y.Count < 5 || y.Max() - y.Min() > 0.1f)
			{
				continue;
			}
			y.Sort();
			p.Pos.Y = MathF.Round(y[2] - lo.Y, 3);
			p.Pos = new Vector3(MathF.Round(p.Pos.X, 3), p.Pos.Y, MathF.Round(p.Pos.Z, 3));
			BenchCheck k = new BenchCheck { Level = level, LevelNames = check.LevelNames, Bench = bench.I.Length > 0 ? BenchCheck.Build(bench, p.ModelPos, p.ModelTurn) : null };
			if (k.CheckBench(p, bench).Any(x => x.Bad) || guns.Any(g => k.Empty(p, g.G) > 0.02f || Level(k, p, g.G, g.M)))
			{
				continue;
			}
			ok.Add(s with { Pos = p.Pos });
		}
		return ok;
	}

	/// <summary>Something of the level is in the way of the gun, its camera or its lamps.</summary>
	private static bool Level(BenchCheck k, BenchPlaces.Place p, BenchPlaces.Gun g, BenchCheck.Mesh m)
	{
		TriBvh level = k.Level!;
		BenchCheck only = new BenchCheck { Level = level, LevelNames = k.LevelNames };   // (what the bench itself does is the same everywhere)
		(Vector3 eye, Vector3 _, float _) = p.Camera(g, 0f);
		float u = p.U(g);
		Vector3 mid = p.GunMid(u, 0.04f, 0f);
		if (!level.Free(eye, mid, 0.03f))
		{
			return true;
		}
		for (int i = 0; i < p.Lamps.Length; i++)
		{
			if (p.Lamps[i].Intensity > 0f && !level.Free(p.LampFor(i, u).Item1, mid, 0.03f))
			{
				return true;
			}
		}
		return only.CheckGun(p, g, m, 0, out _).Any(f => f.Bad && (f.Text.Contains("hidden", StringComparison.Ordinal) || f.Text.Contains("camera is", StringComparison.Ordinal) || f.Text.Contains("goes ", StringComparison.Ordinal) && !f.Text.Contains("goes out", StringComparison.Ordinal)));
	}
}
