using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Runtime.CompilerServices;
using Newtonsoft.Json.Linq;

namespace TLOUSceneEditor.Core;

/// <summary>Triangle topology of one submesh (vertices welded by position, 1 mm): islands, neighbours, normals. Cached per MeshData.</summary>
public sealed class GeoTopo
{
	public int[] Weld = Array.Empty<int>();          // vertex index -> welded id
	public int[] Island = Array.Empty<int>();        // triangle -> island id
	public Vector3[] Normal = Array.Empty<Vector3>();
	public List<int>[] VertTris = Array.Empty<List<int>>();   // welded id -> triangles
	public int Tris;

	private static readonly ConditionalWeakTable<MeshData, GeoTopo> Cache = new ConditionalWeakTable<MeshData, GeoTopo>();

	public static GeoTopo Of(MeshData m) => Cache.GetValue(m, Build);

	private static GeoTopo Build(MeshData m)
	{
		GeoTopo t = new GeoTopo();
		int vc = m.Vertices.Count;
		t.Weld = new int[vc];
		Dictionary<(long, long, long), int> map = new Dictionary<(long, long, long), int>();
		for (int i = 0; i < vc; i++)
		{
			Vector3 v = m.Vertices[i];
			(long, long, long) k = ((long)MathF.Round(v.X * 1000f), (long)MathF.Round(v.Y * 1000f), (long)MathF.Round(v.Z * 1000f));
			if (!map.TryGetValue(k, out int id))
			{
				map[k] = id = map.Count;
			}
			t.Weld[i] = id;
		}
		int n = m.Indices.Count / 3;
		t.Tris = n;
		t.Normal = new Vector3[n];
		t.VertTris = new List<int>[map.Count];
		int[] up = Enumerable.Range(0, map.Count).ToArray();
		int Find(int a)
		{
			while (up[a] != a)
			{
				up[a] = up[up[a]];
				a = up[a];
			}
			return a;
		}
		for (int i = 0; i < n; i++)
		{
			int a = m.Indices[3 * i], b = m.Indices[3 * i + 1], c = m.Indices[3 * i + 2];
			if ((uint)a >= (uint)vc || (uint)b >= (uint)vc || (uint)c >= (uint)vc)
			{
				continue;
			}
			Vector3 nrm = Vector3.Cross(m.Vertices[b] - m.Vertices[a], m.Vertices[c] - m.Vertices[a]);
			float len = nrm.Length();
			t.Normal[i] = len > 1E-12f ? nrm / len : Vector3.Zero;
			int wa = t.Weld[a], wb = t.Weld[b], wc = t.Weld[c];
			foreach (int w in new[] { wa, wb, wc })
			{
				(t.VertTris[w] ??= new List<int>(4)).Add(i);
			}
			up[Find(wa)] = Find(wb);
			up[Find(wa)] = Find(wc);
		}
		t.Island = new int[n];
		for (int i = 0; i < n; i++)
		{
			int a = m.Indices[3 * i];
			t.Island[i] = (uint)a < (uint)vc ? Find(t.Weld[a]) : -1;
		}
		return t;
	}

	/// <summary>Flood fill over shared vertex INDICES (not positions) of the live triangles: the connected parts of the submesh that touch the selection.
	/// A selection that is such a closed part can be moved by Detach without any free vertex slot.</summary>
	public static HashSet<int> IndexClosure(MeshData m, HashSet<int> sel)
	{
		Dictionary<int, List<int>> byV = new Dictionary<int, List<int>>();
		int n = m.Indices.Count / 3;
		for (int t = 0; t < n; t++)
		{
			if (m.Indices[3 * t] == m.Indices[3 * t + 1])
			{
				continue;
			}
			for (int k = 0; k < 3; k++)
			{
				int v = m.Indices[3 * t + k];
				if (!byV.TryGetValue(v, out List<int>? l))
				{
					byV[v] = l = new List<int>(4);
				}
				l.Add(t);
			}
		}
		HashSet<int> r = new HashSet<int>(sel);
		Queue<int> q = new Queue<int>(sel);
		while (q.Count > 0)
		{
			int t = q.Dequeue();
			for (int k = 0; k < 3; k++)
			{
				foreach (int o in byV[m.Indices[3 * t + k]])
				{
					if (r.Add(o))
					{
						q.Enqueue(o);
					}
				}
			}
		}
		return r;
	}

	/// <summary>(vertices of the selection that live triangles outside it also use, vertex slots no live triangle uses): the render vertex buffer cannot grow, so
	/// Detach needs shared &lt;= free (level_morph.py detach_in_submesh).</summary>
	public static (int Shared, int Free) DetachFit(MeshData m, HashSet<int> sel)
	{
		HashSet<int> inSel = new HashSet<int>(), other = new HashSet<int>();
		for (int t = 0; t < m.Indices.Count / 3; t++)
		{
			if (m.Indices[3 * t] == m.Indices[3 * t + 1])
			{
				continue;
			}
			HashSet<int> dst = sel.Contains(t) ? inSel : other;
			dst.Add(m.Indices[3 * t]); dst.Add(m.Indices[3 * t + 1]); dst.Add(m.Indices[3 * t + 2]);
		}
		int shared = inSel.Count(v => other.Contains(v));
		return (shared, m.Vertices.Count - inSel.Count - other.Count + inSel.Count(v => other.Contains(v)));
	}

	public IEnumerable<int> Neighbours(MeshData m, int tri)
	{
		for (int k = 0; k < 3; k++)
		{
			int v = m.Indices[3 * tri + k];
			if ((uint)v >= (uint)Weld.Length)
			{
				continue;
			}
			List<int>? l = VertTris[Weld[v]];
			if (l == null)
			{
				continue;
			}
			foreach (int o in l)
			{
				if (o != tri)
				{
					yield return o;
				}
			}
		}
	}

	/// <summary>All triangles of the connected component (shared vertex positions) of `tri`.</summary>
	public HashSet<int> IslandOf(int tri)
	{
		int id = Island[tri];
		HashSet<int> r = new HashSet<int>();
		for (int i = 0; i < Tris; i++)
		{
			if (Island[i] == id && id >= 0)
			{
				r.Add(i);
			}
		}
		return r;
	}

	public HashSet<int> Grow(MeshData m, HashSet<int> sel)
	{
		HashSet<int> r = new HashSet<int>(sel);
		foreach (int t in sel)
		{
			foreach (int o in Neighbours(m, t))
			{
				r.Add(o);
			}
		}
		return r;
	}

	/// <summary>Drops the selected triangles that touch an unselected one.</summary>
	public HashSet<int> Shrink(MeshData m, HashSet<int> sel)
	{
		HashSet<int> r = new HashSet<int>();
		foreach (int t in sel)
		{
			if (Neighbours(m, t).All(sel.Contains))
			{
				r.Add(t);
			}
		}
		return r;
	}

	/// <summary>Flood fill from the selection through shared vertices over triangles whose normal is within `degrees` of the neighbour's.</summary>
	public HashSet<int> Coplanar(MeshData m, HashSet<int> sel, float degrees = 5f)
	{
		float cos = MathF.Cos(degrees * MathF.PI / 180f);
		HashSet<int> r = new HashSet<int>(sel);
		Queue<int> q = new Queue<int>(sel);
		while (q.Count > 0)
		{
			int t = q.Dequeue();
			foreach (int o in Neighbours(m, t))
			{
				if (!r.Contains(o) && Vector3.Dot(Normal[t], Normal[o]) >= cos && Normal[o] != Vector3.Zero)
				{
					r.Add(o);
					q.Enqueue(o);
				}
			}
		}
		return r;
	}
}

/// <summary>One geometry removal of a map (tools/maps/data/&lt;key&gt;-geoedits.json, read by tools/maps/geoedit.py -> level_edit.py).</summary>
public sealed class GeoEditEntry
{
	public string Name = "";
	public string Level = "";            // level pak stem (san-resort-fence)
	public string Kind = "tris";         // "tris" (triangles of one submesh) | "instance" (one placement record)
	public string Asset = "";            // prototype / asset name of the item (level_edit render.cut_name)
	public string Mesh = "";             // submesh name (kind tris)
	public string SubOffset = "";        // kind tris: file offset ("0x..") of the submesh record in the level pak - set when submesh names repeat (the pipeline cuts that exact submesh, level_edit cut_off)
	public List<int> Tris = new List<int>();
	public string Record = "";           // "0x553020" (kind instance; also the collision obb for it)
	public float[] Box = new float[6];   // world AABB of what is removed (+ margin)
	public string Collision = "inside";  // tris/instance/detach: inside | centroid | overlap | none;  morph: match | box | none
	public int CollisionTriangles;       // editor note: how many loaded collision triangles the box catches
	public bool Active = true;

	// ---- "morph" (move vertices: flatten to a height / translate) and "detach" (separate triangles into a rigid piece): tools/maps/level_morph.py, format version 1
	public int Version = 1;
	public List<int> Verts = new List<int>();               // morph: vertex indices of the submesh
	public string Op = "flatten";                           // morph: flatten | translate | snow | displace
	public float Y;                                         // morph flatten / snow: world height (snow: the base level)
	public float BankH = SnowShape.DefaultBankH, BankW = SnowShape.DefaultBankW, BankP = SnowShape.DefaultBankP, Rough = SnowShape.DefaultRough;   // morph snow
	public uint Seed;                                       // morph snow: noise seed (0 = FNV-1a of the name)
	public float[] Delta = new float[3];                    // morph translate (world metres)
	public List<float[]> Check = new List<float[]>();       // up to 6 world positions of selected vertices: the build refuses to run when the level geometry no longer has them
	public float[] Pivot = new float[3];                    // detach: p' = R (p - pivot) + pivot + translation
	public float[] Rotation = new float[] { 0, 0, 0, 1 };   // detach: quaternion x y z w
	public float[] Translation = new float[3];
	// ---- morph op "displace" (Snow Stitch, tools/maps/snow_stitch.py): original surface triangles that touch a moving vertex ([x y z dx dy dz] corners + triangles), the stitched seam curve
	public float[][]? FieldV;
	public int[][]? FieldT;
	public List<float[]>? SeamSegs;                         // [x0 y0 z0 x1 y1 z1] per segment
	public Newtonsoft.Json.Linq.JObject? Extra;             // keys this editor does not know (kept, so saving never drops a newer pipeline field)

	/// <summary>kind "transform": the placement's WORLD delta, 16 floats, row-vector convention (new world = old world * Matrix; System.Numerics layout M11..M44). Record = the draw entry / placement record, Box = its original world AABB.</summary>
	public float[] Matrix = new float[] { 1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1 };

	public System.Numerics.Matrix4x4 DeltaMatrix
	{
		get => new System.Numerics.Matrix4x4(Matrix[0], Matrix[1], Matrix[2], Matrix[3], Matrix[4], Matrix[5], Matrix[6], Matrix[7], Matrix[8], Matrix[9], Matrix[10], Matrix[11], Matrix[12], Matrix[13], Matrix[14], Matrix[15]);
		set => Matrix = new[] { value.M11, value.M12, value.M13, value.M14, value.M21, value.M22, value.M23, value.M24, value.M31, value.M32, value.M33, value.M34, value.M41, value.M42, value.M43, value.M44 };
	}

	public string Id => Kind == "transform" ? $"{Level}:{Record}:xf" : Kind == "instance" ? $"{Level}:{Record}" : SubOffset.Length > 0 && Kind == "tris" ? $"{Level}:{SubOffset}:{Tris.Count}:{(Tris.Count > 0 ? Tris.Min() : 0)}" : Kind == "morph" ? $"{Level}:{Mesh}:morph:{Verts.Count}:{(Verts.Count > 0 ? Verts.Min() : 0)}" : $"{Level}:{Mesh}:{Tris.Count}:{(Tris.Count > 0 ? Tris.Min() : 0)}";
}

public static class GeoEditStore
{
	private static readonly HashSet<string> KnownKeys = new HashSet<string> { "name", "level", "kind", "asset", "mesh", "sm_offset", "record", "collision", "collision_triangles", "active", "tris", "version", "verts", "op", "y", "bank_h", "bank_w", "bank_p", "rough", "seed", "delta", "check", "transform", "box", "field", "seam_segs", "matrix" };

	public static List<GeoEditEntry> Load(string path)
	{
		List<GeoEditEntry> r = new List<GeoEditEntry>();
		if (!File.Exists(path))
		{
			return r;
		}
		JObject o = JObject.Parse(File.ReadAllText(path));
		foreach (JToken e in (JArray)(o["edits"] ?? new JArray()))
		{
			GeoEditEntry g = new GeoEditEntry
			{
				Name = (string?)e["name"] ?? "",
				Level = (string?)e["level"] ?? "",
				Kind = (string?)e["kind"] ?? "tris",
				Asset = (string?)e["asset"] ?? "",
				Mesh = (string?)e["mesh"] ?? "",
				SubOffset = (string?)e["sm_offset"] ?? "",
				Record = (string?)e["record"] ?? "",
				Collision = (string?)e["collision"] ?? "inside",
				CollisionTriangles = (int?)e["collision_triangles"] ?? 0,
				Active = (bool?)e["active"] ?? true
			};
			if (e["tris"] is JArray ta)
			{
				g.Tris = ta.Select(x => (int)x).ToList();
			}
			g.Version = (int?)e["version"] ?? 1;
			if (e["verts"] is JArray va)
			{
				g.Verts = va.Select(x => (int)x).ToList();
			}
			g.Op = (string?)e["op"] ?? "flatten";
			g.Y = (float?)e["y"] ?? 0f;
			g.BankH = (float?)e["bank_h"] ?? SnowShape.DefaultBankH;
			g.BankW = (float?)e["bank_w"] ?? SnowShape.DefaultBankW;
			g.BankP = (float?)e["bank_p"] ?? SnowShape.DefaultBankP;
			g.Rough = (float?)e["rough"] ?? SnowShape.DefaultRough;
			g.Seed = (uint?)e["seed"] ?? 0u;
			if (e["delta"] is JArray da && da.Count == 3)
			{
				g.Delta = da.Select(x => (float)x).ToArray();
			}
			if (e["check"] is JArray ca)
			{
				g.Check = ca.Select(x => ((JArray)x).Select(c => (float)c).ToArray()).ToList();
			}
			if (e["transform"] is JObject tr)
			{
				g.Pivot = tr["pivot"] is JArray pa && pa.Count == 3 ? pa.Select(x => (float)x).ToArray() : g.Pivot;
				g.Rotation = tr["rotation"] is JArray ra && ra.Count == 4 ? ra.Select(x => (float)x).ToArray() : g.Rotation;
				g.Translation = tr["translation"] is JArray ta2 && ta2.Count == 3 ? ta2.Select(x => (float)x).ToArray() : g.Translation;
			}
			if (e["matrix"] is JArray ma && ma.Count == 16)
			{
				g.Matrix = ma.Select(x => (float)x).ToArray();
			}
			if (e["box"] is JArray ba && ba.Count == 6)
			{
				g.Box = ba.Select(x => (float)x).ToArray();
			}
			if (e["field"] is JObject fo && fo["v"] is JArray fv && fo["t"] is JArray ft)
			{
				g.FieldV = fv.Select(x => ((JArray)x).Select(c => (float)c).ToArray()).ToArray();
				g.FieldT = ft.Select(x => ((JArray)x).Select(c => (int)c).ToArray()).ToArray();
			}
			if (e["seam_segs"] is JArray sa)
			{
				g.SeamSegs = sa.Select(x => ((JArray)x).SelectMany(p => p is JArray pa ? pa.Select(c => (float)c) : new[] { (float)p }).ToArray()).ToList();
			}
			foreach (JProperty prop in ((JObject)e).Properties())
			{
				if (!KnownKeys.Contains(prop.Name))
				{
					(g.Extra ??= new JObject())[prop.Name] = prop.Value.DeepClone();
				}
			}
			r.Add(g);
		}
		return r;
	}

	public static void Save(string path, string key, IEnumerable<GeoEditEntry> edits)
	{
		JArray ea = new JArray();
		foreach (GeoEditEntry g in edits)
		{
			JObject e = new JObject
			{
				["name"] = g.Name, ["level"] = g.Level, ["kind"] = g.Kind, ["asset"] = g.Asset,
				["box"] = new JArray(g.Box.Select(v => Math.Round(v, 3)).ToArray()), ["collision"] = g.Collision,
				["collision_triangles"] = g.CollisionTriangles, ["active"] = g.Active
			};
			if (g.Kind == "instance")
			{
				e["record"] = g.Record;
			}
			else if (g.Kind == "transform")
			{
				e["record"] = g.Record;
				e["matrix"] = new JArray(g.Matrix.Select(v => Math.Round(v, 6)).ToArray());
			}
			else if (g.Kind == "morph")
			{
				e["version"] = g.Version;
				e["mesh"] = g.Mesh;
				e["verts"] = new JArray(g.Verts.OrderBy(x => x).ToArray());
				e["check"] = new JArray(g.Check.Select(c => new JArray(c.Select(v => Math.Round(v, 4)).ToArray())).ToArray());
				e["op"] = g.Op;
				if (g.Op == "flatten")
				{
					e["y"] = Math.Round(g.Y, 4);
				}
				else if (g.Op == "snow")
				{
					e["y"] = Math.Round(g.Y, 4);
					e["bank_h"] = Math.Round(g.BankH, 4);
					e["bank_w"] = Math.Round(g.BankW, 4);
					e["bank_p"] = Math.Round(g.BankP, 3);
					e["rough"] = Math.Round(g.Rough, 4);
					e["seed"] = g.Seed != 0 ? g.Seed : SnowShape.SeedOf(g.Name);
				}
				else if (g.Op == "displace")
				{
					e["field"] = new JObject
					{
						["v"] = new JArray((g.FieldV ?? Array.Empty<float[]>()).Select(c => new JArray(c.Select(v => Math.Round(v, 4)).ToArray())).ToArray()),
						["t"] = new JArray((g.FieldT ?? Array.Empty<int[]>()).Select(c => new JArray(c.ToArray())).ToArray())
					};
					e["seam_segs"] = new JArray((g.SeamSegs ?? new List<float[]>()).Select(c => new JArray(new JArray(Math.Round(c[0], 4), Math.Round(c[1], 4), Math.Round(c[2], 4)), new JArray(Math.Round(c[3], 4), Math.Round(c[4], 4), Math.Round(c[5], 4)))).ToArray());
				}
				else
				{
					e["delta"] = new JArray(g.Delta.Select(v => Math.Round(v, 4)).ToArray());
				}
			}
			else if (g.Kind == "detach")
			{
				e["version"] = g.Version;
				e["mesh"] = g.Mesh;
				e["tris"] = new JArray(g.Tris.OrderBy(x => x).ToArray());
				e["check"] = new JArray(g.Check.Select(c => new JArray(c.Select(v => Math.Round(v, 4)).ToArray())).ToArray());
				e["transform"] = new JObject
				{
					["pivot"] = new JArray(g.Pivot.Select(v => Math.Round(v, 4)).ToArray()),
					["rotation"] = new JArray(g.Rotation.Select(v => Math.Round(v, 6)).ToArray()),
					["translation"] = new JArray(g.Translation.Select(v => Math.Round(v, 4)).ToArray())
				};
			}
			else
			{
				e["mesh"] = g.Mesh;
				if (g.SubOffset.Length > 0)
				{
					e["sm_offset"] = g.SubOffset;
				}
				e["tris"] = new JArray(g.Tris.OrderBy(x => x).ToArray());
			}
			if (g.Extra != null)
			{
				foreach (JProperty xp in g.Extra.Properties())
				{
					if (e[xp.Name] == null)
					{
						e[xp.Name] = xp.Value.DeepClone();
					}
				}
			}
			ea.Add(e);
		}
		JObject o = new JObject
		{
			["_comment"] = "Geometry edits made in TLOUSceneEditor (Geometry edit mode): kind tris / instance = removals, transform = a placement moved / rotated / scaled (matrix = world delta), morph = vertices moved (flatten / translate), detach = triangles separated into a moved piece. Applied on top of the ORIGINAL SP level paks by tools/maps/geoedit.py -> level_edit.py / level_morph.py. Do not hand-edit tris / verts.",
			["key"] = key,
			["edits"] = ea
		};
		Directory.CreateDirectory(Path.GetDirectoryName(path)!);
		File.WriteAllText(path, o.ToString(Newtonsoft.Json.Formatting.Indented));
	}

	/// <summary>World positions of up to `max` evenly spread vertices out of `verts` (the "check" list level_morph.py compares with the pak).</summary>
	public static List<float[]> CheckPoints(MeshData m, IList<int> verts, Matrix4x4 world, int max = 6)
	{
		List<float[]> r = new List<float[]>();
		if (verts.Count == 0)
		{
			return r;
		}
		for (int k = 0; k < Math.Min(max, verts.Count); k++)
		{
			Vector3 p = Vector3.Transform(m.Vertices[verts[(int)((long)k * (verts.Count - 1) / Math.Max(1, Math.Min(max, verts.Count) - 1))]], world);
			r.Add(new[] { p.X, p.Y, p.Z });
		}
		return r;
	}

	/// <summary>World AABB of triangles (local vertices through `world`).</summary>
	public static float[] WorldBox(MeshData m, IEnumerable<int> tris, Matrix4x4 world, float margin)
	{
		Vector3 lo = new Vector3(float.MaxValue), hi = new Vector3(float.MinValue);
		foreach (int t in tris)
		{
			for (int k = 0; k < 3; k++)
			{
				Vector3 v = Vector3.Transform(m.Vertices[m.Indices[3 * t + k]], world);
				lo = Vector3.Min(lo, v);
				hi = Vector3.Max(hi, v);
			}
		}
		return new[] { lo.X - margin, lo.Y - margin, lo.Z - margin, hi.X + margin, hi.Y + margin, hi.Z + margin };
	}

	/// <summary>Collision triangles (x y z * 3 floats each) wholly inside the box ("inside"), the same test as level_edit's _tri_sel.</summary>
	public static List<int> CollisionInside(float[] tris, int count, float[] box)
	{
		List<int> r = new List<int>();
		for (int i = 0; i < count; i++)
		{
			int o = i * 9;
			bool ok = true;
			for (int v = 0; v < 3 && ok; v++)
			{
				ok = tris[o + 3 * v] >= box[0] && tris[o + 3 * v + 1] >= box[1] && tris[o + 3 * v + 2] >= box[2] && tris[o + 3 * v] <= box[3] && tris[o + 3 * v + 1] <= box[4] && tris[o + 3 * v + 2] <= box[5];
			}
			if (ok)
			{
				r.Add(i);
			}
		}
		return r;
	}
}
