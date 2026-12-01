using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Threading.Tasks;
using TLOUSceneEditor.Core;
using TLOUSceneEditor.Unity;

namespace TLOUSceneEditor;

/// <summary>One source of truth for "what the collision is": the level's collision before the build's colledit stage, plus the user's colledits, plus the build's auto edits
/// (resolved file). The regular Collision view, the snap surface and the Collision edit mode all start from this, so they never disagree.</summary>
public partial class MainWindow
{
	/// <summary>The active user colledits followed by the resolved auto edits (read-only), in the order the build applies them.</summary>
	private List<ColEditEntry> ColAllEntries()
	{
		List<ColEditEntry> r = new List<ColEditEntry>();
		string? p = ColSpecPath();
		if (p == null)
		{
			return r;
		}
		try
		{
			if (File.Exists(p))
			{
				r.AddRange(ColEditStore.Load(p).Where(e => e.Active));
			}
			string a = p.Replace("-colledits.json", "-colledits-auto.resolved.json");
			if (File.Exists(a))
			{
				r.AddRange(ColEditStore.Load(a).Where(e => e.Active));
			}
		}
		catch (Exception ex)
		{
			Log.Warn("Collision view: reading the colledits failed: " + ex.Message);
		}
		return r;
	}

	/// <summary>The edited collision of a level (see the class note). Falls back to the pipeline output when no base pak is found.</summary>
	private Task<(string Phys, float[] Tris, int Count)?> ColLoadEditedAsync(string stem, string? full)
	{
		List<ColEditEntry> entries = ColAllEntries().Where(e => string.Equals(e.Level, stem, StringComparison.OrdinalIgnoreCase)).ToList();
		return CollisionCache.LoadBaseAsync(stem, full).ContinueWith(t =>
		{
			var r = t.IsCompletedSuccessfully ? t.Result : null;
			if (!r.HasValue)
			{
				return CollisionCache.LoadAsync(stem, full).Result;
			}
			if (entries.Count == 0)
			{
				return r;
			}
			try
			{
				var (tris, n) = ColApplyToTris(stem, r.Value.Tris, r.Value.Count, entries);
				return ((string, float[], int)?)(r.Value.Phys, tris, n);
			}
			catch (Exception ex)
			{
				Log.Warn("Collision view: applying the colledits to " + stem + " failed: " + ex.Message);
				return r;
			}
		});
	}

	private (float[] Tris, int Count) ColApplyToTris(string level, float[] tris, int count, List<ColEditEntry> entries)
	{
		ColLevel L = BuildColLevel(level, tris, count);
		List<float[]> extra = new List<float[]>();
		foreach (ColEditEntry e in entries)
		{
			switch (e.Kind)
			{
			case "verts":
				for (int i = 0; i < e.From.Count; i++)
				{
					if (L.Weld.TryGetValue(WeldKey(new Vector3(e.From[i][0], e.From[i][1], e.From[i][2])), out int v))
					{
						L.Moved[v] = new Vector3(e.To[i][0], e.To[i][1], e.To[i][2]);
					}
				}
				break;
			case "delete":
			case "clear":
				foreach (float[] t in e.Tris)
				{
					int ti = ColFindTri(L, t);
					if (ti >= 0)
					{
						L.Deleted.Add(ti);
					}
				}
				break;
			case "ground":
				extra.AddRange(e.Tris);
				break;
			case "box":
				extra.AddRange(ColBoxTris(e));
				break;
			case "quad":
				if (e.Points.Count == 4)
				{
					float[] a = e.Points[0], b = e.Points[1], c = e.Points[2], d = e.Points[3];
					extra.Add(new[] { a[0], a[1], a[2], b[0], b[1], b[2], c[0], c[1], c[2] });
					extra.Add(new[] { a[0], a[1], a[2], c[0], c[1], c[2], d[0], d[1], d[2] });
					extra.Add(new[] { a[0], a[1], a[2], c[0], c[1], c[2], b[0], b[1], b[2] });
					extra.Add(new[] { a[0], a[1], a[2], d[0], d[1], d[2], c[0], c[1], c[2] });
				}
				break;
			}
		}
		List<float> outT = new List<float>(count * 9 + extra.Count * 9);
		for (int t = 0; t < L.Tri.Length / 3; t++)
		{
			if (L.Deleted.Contains(t))
			{
				continue;
			}
			for (int k = 0; k < 3; k++)
			{
				Vector3 p = L.Cur(L.Tri[3 * t + k]);
				outT.Add(p.X); outT.Add(p.Y); outT.Add(p.Z);
			}
		}
		foreach (float[] t in extra)
		{
			outT.AddRange(t);
		}
		return (outT.ToArray(), outT.Count / 9);
	}

	private static IEnumerable<float[]> ColBoxTris(ColEditEntry s)
	{
		float c = MathF.Cos(s.Yaw * MathF.PI / 180f), sn = MathF.Sin(s.Yaw * MathF.PI / 180f);
		Vector3[] P = new Vector3[8];
		for (int i = 0; i < 8; i++)
		{
			float x = ((i & 4) != 0 ? 0.5f : -0.5f) * s.Size[0], y = ((i & 2) != 0 ? 0.5f : -0.5f) * s.Size[1], z = ((i & 1) != 0 ? 0.5f : -0.5f) * s.Size[2];
			P[i] = new Vector3(x * c + z * sn + s.Center[0], y + s.Center[1], -x * sn + z * c + s.Center[2]);
		}
		int[][] faces = { new[] { 0, 1, 3, 2 }, new[] { 4, 6, 7, 5 }, new[] { 0, 2, 6, 4 }, new[] { 1, 5, 7, 3 }, new[] { 0, 4, 5, 1 }, new[] { 2, 3, 7, 6 } };
		foreach (int[] f in faces)
		{
			yield return new[] { P[f[0]].X, P[f[0]].Y, P[f[0]].Z, P[f[1]].X, P[f[1]].Y, P[f[1]].Z, P[f[2]].X, P[f[2]].Y, P[f[2]].Z };
			yield return new[] { P[f[0]].X, P[f[0]].Y, P[f[0]].Z, P[f[2]].X, P[f[2]].Y, P[f[2]].Z, P[f[3]].X, P[f[3]].Y, P[f[3]].Z };
		}
	}

	/// <summary>After the Collision edit mode (or any colledit change): the regular view and the snap surfaces are reloaded from the same source.</summary>
	private void ColRefreshRegularView()
	{
		if (_viewport == null)
		{
			return;
		}
		foreach (string stem in _collisionLoaded.ToList())
		{
			_viewport.RemoveCollisionLevel(stem);
		}
		foreach (string stem in _surfaceLoaded.ToList())
		{
			_viewport.RemoveCollisionLevel(stem);
		}
		_collisionLoaded.Clear();
		_surfaceLoaded.Clear();
		if (_viewport.CollisionOverlayVisible)
		{
			LoadCollisionForImportedLevels();
		}
	}
}
