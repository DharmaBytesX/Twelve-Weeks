using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;

namespace TLOUSceneEditor.Core;

/// <summary>
/// design-tools pass (DESIGN-TOOLS-PLAN.md step 3): validation rows the Map check window shows next to MapKit.Check.
/// - balance per side: every pickup / spawn group is split by the line between the two intro spawn centres (nearer centre = that team's half);
/// counts per half and each team's nearest supply box,
/// - safes per team (1-3, equal),
/// - spawn headroom: geometry within standing height above an intro / respawn marker (stuck at spawn),
/// - spawn sightlines: an open line between the two teams' intro spawns at eye height (seen at round start),
/// - out-of-bounds holes: columns near the play area with no surface under them (fall out of the map).
/// Passing checks add an "OK:" note so the list reads red / amber / green. Pure logic: down / ray come from the viewport.
/// </summary>
public static class MapBalance
{
	private const float Eye = 1.6f;
	private const float Stand = 1.75f;

	private static Vector3 Centre(IEnumerable<Spawner> s)
	{
		List<Spawner> l = s.ToList();
		return l.Count == 0 ? Vector3.Zero : l.Aggregate(Vector3.Zero, (a, x) => a + x.Position) / l.Count;
	}

	private static float Flat(Vector3 a, Vector3 b) => MathF.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Z - b.Z) * (a.Z - b.Z));

	private static MapKit.Issue Ok(string text) => new MapKit.Issue { Level = MapKit.Severity.Info, Text = "OK: " + text };

	/// <param name="down">(x, y, z, up, down) = surface y or null (MapKit.Check's probe).</param>
	/// <param name="ray">(origin, unit direction, max distance) = hit or null (MapKit.WallRay).</param>
	public static List<MapKit.Issue> Check(IReadOnlyList<Spawner> all, Func<float, float, float, float, float, float?>? down, Func<Vector3, Vector3, float, (float T, Vector3 N)?>? ray)
	{
		List<MapKit.Issue> res = new List<MapKit.Issue>();
		Dictionary<Spawner, SpotKind> kind = all.ToDictionary(s => s, MapKit.Classify);
		List<Spawner> Of(params SpotKind[] k) => all.Where(s => k.Contains(kind[s])).ToList();
		List<Spawner> intro0 = Of(SpotKind.Intro0), intro1 = Of(SpotKind.Intro1);
		// ---- balance per half
		if (intro0.Count == 0 || intro1.Count == 0)
		{
			res.Add(new MapKit.Issue { Level = MapKit.Severity.Warn, Text = $"balance not checked: team 0 has {intro0.Count} intro spawn(s), team 1 has {intro1.Count} (both teams need intro spawns)" });
		}
		else
		{
			Vector3 c0 = Centre(intro0), c1 = Centre(intro1);
			int Side(Spawner s) => Flat(s.Position, c0) <= Flat(s.Position, c1) ? 0 : 1;
			res.Add(new MapKit.Issue { Level = MapKit.Severity.Info, Text = $"halves: intro centres {Flat(c0, c1):0} m apart; a marker belongs to the team whose intro centre is nearer" });
			foreach (var (label, kinds) in new (string, SpotKind[])[]
			{
				("supply boxes", new[] { SpotKind.Box }),
				("health kits", new[] { SpotKind.Medkit }),
				("satchels", new[] { SpotKind.Satchel }),
				("item / loot spots", new[] { SpotKind.ItemSpot, SpotKind.LootSpot }),
				("respawns", new[] { SpotKind.Respawn })
			})
			{
				List<Spawner> l = Of(kinds);
				if (l.Count == 0)
				{
					continue;
				}
				int n0 = l.Count(s => Side(s) == 0), n1 = l.Count - n0;
				int allowed = Math.Max(1, (int)MathF.Round(l.Count * 0.2f));
				if (Math.Abs(n0 - n1) > allowed)
				{
					Spawner extra = l.Where(s => Side(s) == (n0 > n1 ? 0 : 1)).OrderBy(s => Flat(s.Position, (c0 + c1) / 2)).First();
					res.Add(new MapKit.Issue { Level = MapKit.Severity.Warn, Spawner = extra, Text = $"{label} uneven: team 0 half {n0}, team 1 half {n1} (allowed difference {allowed}); the selected one is the closest to the middle" });
				}
				else
				{
					res.Add(Ok($"{label}: team 0 half {n0}, team 1 half {n1}"));
				}
			}
			List<Spawner> boxes = Of(SpotKind.Box);
			if (boxes.Count > 0)
			{
				float d0 = boxes.Min(b => Flat(b.Position, c0)), d1 = boxes.Min(b => Flat(b.Position, c1));
				float lo = MathF.Min(d0, d1), hi = MathF.Max(d0, d1);
				if (hi - lo > 8f && hi > lo * 1.4f)
				{
					res.Add(new MapKit.Issue { Level = MapKit.Severity.Warn, Spawner = boxes.OrderBy(b => Flat(b.Position, d0 > d1 ? c0 : c1)).First(), Text = $"nearest supply box: {d0:0} m from team 0's intro, {d1:0} m from team 1's (one team loots first)" });
				}
				else
				{
					res.Add(Ok($"nearest supply box: {d0:0} m from team 0's intro, {d1:0} m from team 1's"));
				}
			}
		}
		// ---- safes per team
		int s0 = Of(SpotKind.Lockbox0).Count, s1 = Of(SpotKind.Lockbox1).Count;
		if (s0 + s1 > 0)
		{
			if (s0 != s1 || s0 < 1 || s0 > 3 || s1 < 1 || s1 > 3)
			{
				res.Add(new MapKit.Issue { Level = MapKit.Severity.Warn, Text = $"safes: team 0 has {s0}, team 1 has {s1} (1-3 each, equal)" });
			}
			else
			{
				res.Add(Ok($"safes: {s0} per team"));
			}
		}
		// ---- spawn headroom
		List<Spawner> spawns = Of(SpotKind.Intro0, SpotKind.Intro1, SpotKind.Respawn);
		if (down != null && spawns.Count > 0)
		{
			int bad = 0;
			foreach (Spawner s in spawns)
			{
				Vector3 p = s.Position;
				float? hit = down(p.X, p.Y + Stand, p.Z, 0f, Stand - 0.25f);
				if (hit is float y && y > p.Y + 0.25f)
				{
					bad++;
					res.Add(new MapKit.Issue { Level = MapKit.Severity.Error, Spawner = s, Text = $"no headroom: geometry {y - p.Y:0.00} m above the spawn (a player is {Stand} m tall): stuck at spawn" });
				}
			}
			if (bad == 0)
			{
				res.Add(Ok($"headroom: {spawns.Count} spawn(s) have {Stand} m free above them"));
			}
		}
		// ---- intro sightlines
		if (ray != null && intro0.Count > 0 && intro1.Count > 0)
		{
			int open = 0;
			foreach (Spawner a in intro0)
			{
				foreach (Spawner b in intro1)
				{
					Vector3 o = a.Position + new Vector3(0, Eye, 0), t = b.Position + new Vector3(0, Eye, 0);
					float dist = Vector3.Distance(o, t);
					if (dist < 1f || dist > 150f)
					{
						continue;
					}
					Vector3 dir = (t - o) / dist;
					if (ray(o, dir, dist - 0.3f) == null)
					{
						if (open++ < 6)
						{
							res.Add(new MapKit.Issue { Level = MapKit.Severity.Error, Spawner = a, Text = $"enemy intro spawn {b.SpawnerName} in plain sight ({dist:0} m, eye height): both teams see each other at round start" });
						}
					}
				}
			}
			if (open > 6)
			{
				res.Add(new MapKit.Issue { Level = MapKit.Severity.Error, Text = $"{open} open lines between the intro spawns in all (first 6 listed)" });
			}
			else if (open == 0)
			{
				res.Add(Ok($"sightlines: no team 0 intro spawn sees a team 1 intro spawn ({intro0.Count * intro1.Count} pairs, eye height)"));
			}
		}
		// ---- out-of-bounds holes
		List<Spawner> play = Of(SpotKind.Intro0, SpotKind.Intro1, SpotKind.Respawn, SpotKind.Box, SpotKind.Medkit, SpotKind.Satchel, SpotKind.ItemSpot, SpotKind.LootSpot);
		if (down != null && play.Count >= 4)
		{
			const float Step = 3f, Reach = 12f;
			float minX = play.Min(s => s.Position.X) - Reach, maxX = play.Max(s => s.Position.X) + Reach;
			float minZ = play.Min(s => s.Position.Z) - Reach, maxZ = play.Max(s => s.Position.Z) + Reach;
			float top = play.Max(s => s.Position.Y) + 20f, depth = top - play.Min(s => s.Position.Y) + 40f;
			int nx = Math.Min(400, (int)((maxX - minX) / Step) + 1), nz = Math.Min(400, (int)((maxZ - minZ) / Step) + 1);
			bool[,] hole = new bool[nx, nz];
			bool[,] probed = new bool[nx, nz];
			int probes = 0;
			for (int i = 0; i < nx; i++)
			{
				for (int j = 0; j < nz; j++)
				{
					float x = minX + i * Step, z = minZ + j * Step;
					Vector3 c = new Vector3(x, 0, z);
					if (!play.Any(s => Flat(s.Position, c) <= Reach))
					{
						continue;
					}
					probes++;
					probed[i, j] = true;
					hole[i, j] = down(x, top, z, 0f, depth) == null;
				}
			}
			// group neighbouring hole cells
			bool[,] seen = new bool[nx, nz];
			List<(int Cells, float X, float Z, bool Edge)> groups = new List<(int, float, float, bool)>();
			for (int i = 0; i < nx; i++)
			{
				for (int j = 0; j < nz; j++)
				{
					if (!hole[i, j] || seen[i, j])
					{
						continue;
					}
					int cells = 0;
					float sx = 0, sz = 0;
					bool edge = false;
					Stack<(int, int)> st = new Stack<(int, int)>();
					st.Push((i, j));
					seen[i, j] = true;
					while (st.Count > 0)
					{
						var (a, b) = st.Pop();
						cells++;
						sx += minX + a * Step;
						sz += minZ + b * Step;
						foreach (var (da, db) in new[] { (1, 0), (-1, 0), (0, 1), (0, -1) })
						{
							int u = a + da, v = b + db;
							if (u < 0 || v < 0 || u >= nx || v >= nz || !probed[u, v])
							{
								edge = true;   // the gap runs out of the area near the markers: most likely outside the playable space
								continue;
							}
							if (u >= 0 && v >= 0 && u < nx && v < nz && hole[u, v] && !seen[u, v])
							{
								seen[u, v] = true;
								st.Push((u, v));
							}
						}
					}
					groups.Add((cells, sx / cells, sz / cells, edge));
				}
			}
			// enclosed holes (surface all around) first: those are inside the play area; gaps at the outer edge are listed as notes
			foreach (var g in groups.OrderBy(g => g.Edge).ThenByDescending(g => g.Cells).Take(8))
			{
				Spawner near = play.OrderBy(s => Flat(s.Position, new Vector3(g.X, 0, g.Z))).First();
				float area = g.Cells * Step * Step;
				string where = $"at x {g.X:0.#}, z {g.Z:0.#} ({Flat(near.Position, new Vector3(g.X, 0, g.Z)):0} m from the selected marker)";
				res.Add(g.Edge
					? new MapKit.Issue { Level = MapKit.Severity.Info, Spawner = near, Text = $"edge gap: about {area:0} m² with no surface {where}; it opens to the outside of the marker area, so it is likely beyond the map's walls (check that it is not reachable)" }
					: new MapKit.Issue { Level = area >= 18f ? MapKit.Severity.Error : MapKit.Severity.Warn, Spawner = near, Text = $"hole: about {area:0} m² with no surface {where}, surrounded by floor: a player can fall out of the map here" });
			}
			if (groups.Count(g => !g.Edge) == 0)
			{
				res.Add(Ok($"no holes inside the play area ({probes} columns within {Reach:0} m of the markers)"));
			}
		}
		return res;
	}
}
