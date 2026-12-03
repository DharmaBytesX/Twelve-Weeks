using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;

namespace TLOUSceneEditor.Core;

/// <summary>DCC bridge name contract (DCC-BRIDGE-PLAN.md): what a node name means, and the marker empty names of the map spawners.</summary>
public static class DccNames
{
	public enum Role { Render, Collision, Cover, Climb, NoCol, Art, Marker, Origin, Group }

	public const string OriginNode = "T2R_ORIGIN";
	public const string MarkersRoot = "MARKERS";
	public const string CollisionRoot = "COLLISION";
	public const string GeometryRoot = "GEOMETRY";

	/// <summary>Name without the copy suffix a DCC app adds ("crate_col.001" -> "crate_col", "Box (2)" -> "Box").</summary>
	public static string Clean(string name)
	{
		string n = (name ?? "").Trim();
		for (int i = 0; i < 3; i++)
		{
			string m = Regex.Replace(n, @"(\.\d{1,4}|\s*\(\d+\))$", "");
			if (m == n) break;
			n = m;
		}
		return n;
	}

	/// <summary>Marker kinds: glTF name token, the spot kind it maps to, and the palette entry that makes a new one.</summary>
	public static readonly (string Token, SpotKind Kind, MapKit.PaletteItem? Palette)[] Markers =
	{
		("intro0", SpotKind.Intro0, MapKit.PaletteItem.IntroTeam0),
		("intro1", SpotKind.Intro1, MapKit.PaletteItem.IntroTeam1),
		("respawn", SpotKind.Respawn, MapKit.PaletteItem.Respawn),
		("box", SpotKind.Box, MapKit.PaletteItem.SupplyBox),
		("satchel", SpotKind.Satchel, MapKit.PaletteItem.Satchel),
		("medkit", SpotKind.Medkit, MapKit.PaletteItem.Medkit),
		("itemspot", SpotKind.ItemSpot, MapKit.PaletteItem.ItemSpawner),
		("lootspot", SpotKind.LootSpot, MapKit.PaletteItem.LootSpot),
		("lockbox0", SpotKind.Lockbox0, MapKit.PaletteItem.LockboxTeam0),
		("lockbox1", SpotKind.Lockbox1, MapKit.PaletteItem.LockboxTeam1),
		("vehicle", SpotKind.Vehicle, null),
		("cover", SpotKind.Prop, null),
		("player", SpotKind.Player, null),
		("spotitem", SpotKind.SpotItem, null),
		("spawner", SpotKind.Other, null),
	};

	public static string MarkerToken(SpotKind k) => Markers.FirstOrDefault(m => m.Kind == k).Token ?? "spawner";

	/// <summary>Node name of a spawner's marker empty: T2R_&lt;kind&gt;_&lt;spawner name&gt;.</summary>
	public static string MarkerName(Spawner s) => "T2R_" + MarkerToken(MapKit.Classify(s)) + "_" + s.SpawnerName;

	/// <summary>Parses a marker name: kind token + the spawner name part ("" = a new marker of that kind).</summary>
	public static bool TryMarker(string rawName, out string token, out string spawnerName)
	{
		string n = Clean(rawName);
		token = "";
		spawnerName = "";
		if (!n.StartsWith("T2R_", StringComparison.OrdinalIgnoreCase) || n.Equals(OriginNode, StringComparison.OrdinalIgnoreCase))
		{
			return false;
		}
		string rest = n.Substring(4);
		foreach (var m in Markers.OrderByDescending(m => m.Token.Length))
		{
			if (rest.Equals(m.Token, StringComparison.OrdinalIgnoreCase))
			{
				token = m.Token;
				return true;
			}
			if (rest.StartsWith(m.Token + "_", StringComparison.OrdinalIgnoreCase))
			{
				token = m.Token;
				spawnerName = rest.Substring(m.Token.Length + 1);
				// "T2R_respawn_3" (a designer's own numbering) is not a spawner name
				if (Regex.IsMatch(spawnerName, @"^\d+$"))
				{
					spawnerName = "";
				}
				return true;
			}
		}
		return false;
	}

	public static Role RoleOf(string rawName, bool hasMesh, JObject? extras)
	{
		string n = Clean(rawName);
		string l = n.ToLowerInvariant();
		string? role = (string?)extras?["t2r_role"];
		if (!string.IsNullOrEmpty(role))
		{
			switch (role.ToLowerInvariant())
			{
			case "collision": return Role.Collision;
			case "cover": return Role.Cover;
			case "climb": return Role.Climb;
			case "nocol": return Role.NoCol;
			case "art": return Role.Art;
			}
		}
		if (n.Equals(OriginNode, StringComparison.OrdinalIgnoreCase))
		{
			return Role.Origin;
		}
		if (!hasMesh && TryMarker(n, out _, out _))
		{
			return Role.Marker;
		}
		if (!string.IsNullOrEmpty((string?)extras?["t2r_art"]) || l.StartsWith("art_"))
		{
			return Role.Art;
		}
		if (!hasMesh)
		{
			return Role.Group;
		}
		if (l.EndsWith("_col") || l.EndsWith("_collision") || l.StartsWith("ucx_") || l.Contains("_col_"))
		{
			return Role.Collision;
		}
		if (l.EndsWith("_cover") || l.Contains("_cover_"))
		{
			return Role.Cover;
		}
		if (l.EndsWith("_climb") || l.Contains("_climb_"))
		{
			return Role.Climb;
		}
		if (l.EndsWith("_nocol"))
		{
			return Role.NoCol;
		}
		return Role.Render;
	}

	/// <summary>Game art name of an Art node: extras t2r_art, else the name after "art_" (copy suffixes and a trailing "__n" removed).</summary>
	public static string ArtOf(string rawName, JObject? extras)
	{
		string? a = (string?)extras?["t2r_art"];
		if (!string.IsNullOrEmpty(a))
		{
			return a;
		}
		string n = Clean(rawName);
		if (n.StartsWith("art_", StringComparison.OrdinalIgnoreCase))
		{
			n = n.Substring(4);
		}
		return Regex.Replace(n, @"__\d+$", "");
	}
}

// ====================================================================== export

public sealed class DccExportItem
{
	public string Name = "";
	public string Level = "";
	public List<MeshData> Meshes = new List<MeshData>();
	public Matrix4x4 World = Matrix4x4.Identity;
}

public sealed class DccExportOptions
{
	public bool Textures = true;
	/// <summary>Largest texture side written (power of two); 0 = full size.</summary>
	public int TexCap = 2048;
	public bool Recentre = true;
	/// <summary>Re-centre point (default: centre of what is exported, floor = lowest point).</summary>
	public Vector3? Origin;
	/// <summary>World AABB to keep (items whose bounds touch it, collision triangles with a vertex inside); null = everything given.</summary>
	public (Vector3 Min, Vector3 Max)? Area;
	public bool Collision = true;
	public bool Markers = true;
	public string MapKey = "";
	public string EditorBuild = "";
	/// <summary>Game texture dicts folder (build\pc\main) for full-size textures; null / missing = the level's 64x64 stubs.</summary>
	public string? GameMainDir;
}

public sealed class DccExportReport
{
	public string Path = "";
	public int Items, Meshes, Prims, Materials, Textures, FullTextures, Markers, CollisionTris;
	public long Triangles, TextureBytes;
	public Vector3 Origin;
	public double Seconds;
	public List<string> Notes = new List<string>();

	public override string ToString() => $"{Items} items ({Meshes} meshes, {Triangles:N0} tris), {Materials} materials, {Textures} textures ({FullTextures} full-size, {TextureBytes >> 20} MB PNG), {CollisionTris:N0} collision tris, {Markers} markers, origin {Origin.X:0.##} {Origin.Y:0.##} {Origin.Z:0.##}, {Seconds:0.0} s";
}

public static class DccExport
{
	public static (Vector3 Min, Vector3 Max) WorldBounds(DccExportItem it)
	{
		Vector3 mn = new Vector3(float.MaxValue), mx = new Vector3(float.MinValue);
		foreach (MeshData m in it.Meshes)
		{
			foreach (Vector3 v in m.Vertices)
			{
				if (!float.IsFinite(v.X) || !float.IsFinite(v.Y) || !float.IsFinite(v.Z)) continue;
				Vector3 w = Vector3.Transform(v, it.World);
				mn = Vector3.Min(mn, w);
				mx = Vector3.Max(mx, w);
			}
		}
		return (mn, mx);
	}

	private static bool Touch((Vector3 Min, Vector3 Max) a, (Vector3 Min, Vector3 Max) b) =>
		a.Min.X <= b.Max.X && a.Max.X >= b.Min.X && a.Min.Y <= b.Max.Y && a.Max.Y >= b.Min.Y && a.Min.Z <= b.Max.Z && a.Max.Z >= b.Min.Z;

	private static bool Inside(Vector3 p, (Vector3 Min, Vector3 Max) a) =>
		p.X >= a.Min.X && p.X <= a.Max.X && p.Y >= a.Min.Y && p.Y <= a.Max.Y && p.Z >= a.Min.Z && p.Z <= a.Max.Z;

	public static DccExportReport Export(string path, IReadOnlyList<DccExportItem> items, IReadOnlyList<(string Level, float[] Tris, int Count, bool Other)> collision,
		IReadOnlyList<Spawner> spawners, DccExportOptions o)
	{
		Stopwatch sw = Stopwatch.StartNew();
		DccExportReport rep = new DccExportReport { Path = path };
		List<(DccExportItem It, (Vector3 Min, Vector3 Max) B)> keep = new List<(DccExportItem, (Vector3, Vector3))>();
		foreach (DccExportItem it in items)
		{
			var b = WorldBounds(it);
			if (b.Min.X > b.Max.X)
			{
				continue;
			}
			if (o.Area.HasValue && !Touch(b, o.Area.Value))
			{
				continue;
			}
			keep.Add((it, b));
		}
		List<Spawner> marks = !o.Markers ? new List<Spawner>() : spawners.Where(s => MapKit.Classify(s) != SpotKind.BoxSlot && (!o.Area.HasValue || Inside(s.Position, o.Area.Value))).ToList();

		Vector3 origin = Vector3.Zero;
		if (o.Recentre)
		{
			if (o.Origin.HasValue)
			{
				origin = o.Origin.Value;
			}
			else if (o.Area.HasValue)
			{
				origin = (o.Area.Value.Min + o.Area.Value.Max) * 0.5f;
				origin.Y = keep.Count > 0 ? keep.Min(k => k.B.Min.Y) : o.Area.Value.Min.Y;
			}
			else if (keep.Count > 0)
			{
				Vector3 mn = keep.Select(k => k.B.Min).Aggregate(Vector3.Min), mx = keep.Select(k => k.B.Max).Aggregate(Vector3.Max);
				origin = (mn + mx) * 0.5f;
				origin.Y = mn.Y;
			}
			else if (marks.Count > 0)
			{
				origin = marks.Aggregate(Vector3.Zero, (a, s) => a + s.Position) / marks.Count;
			}
			origin = new Vector3(MathF.Round(origin.X), MathF.Round(origin.Y), MathF.Round(origin.Z));   // whole metres: easy to read back in a DCC app
		}
		rep.Origin = origin;
		Matrix4x4 shift = Matrix4x4.CreateTranslation(-origin);

		GltfDoc d = new GltfDoc();
		d.SceneExtras = new JObject
		{
			["t2r"] = new JObject
			{
				["map"] = o.MapKey,
				["levels"] = new JArray(keep.Select(k => k.It.Level).Where(l => l.Length > 0).Distinct()),
				["origin"] = new JArray(origin.X, origin.Y, origin.Z),
				["units"] = "m",
				["up"] = "+Y",
				["editor"] = o.EditorBuild,
				["exported"] = DateTime.UtcNow.ToString("u")
			}
		};
		// world (0,0,0) in the re-centred file: import finds it again even after a DCC round trip that drops the scene extras
		d.AddNode(new GltfDoc.Node { Name = DccNames.OriginNode, T = -origin, Extras = new JObject { ["t2r_origin"] = new JArray(origin.X, origin.Y, origin.Z), ["note"] = "world origin of the game level: do not move" } });

		// ---- materials + textures
		Dictionary<MapMaterial, int> matIdx = new Dictionary<MapMaterial, int>();
		List<MapMaterial> mats = keep.SelectMany(k => k.It.Meshes).Select(m => m.Material).Where(m => m != null).Distinct().ToList()!;
		bool dict = false;
		if (o.Textures && !string.IsNullOrEmpty(o.GameMainDir) && Directory.Exists(o.GameMainDir))
		{
			try
			{
				TextureDictionary.GameMainDir = o.GameMainDir;
				dict = TextureDictionary.EnsureIndex();
			}
			catch (Exception ex)
			{
				rep.Notes.Add("texture dicts: " + ex.Message);
			}
		}
		if (o.Textures && !dict)
		{
			rep.Notes.Add("game texture dicts not available: textures are the level's 64x64 previews");
		}
		ConcurrentDictionary<MapMaterial, (byte[] Png, bool Full)?> pngs = new ConcurrentDictionary<MapMaterial, (byte[], bool)?>();
		if (o.Textures)
		{
			Parallel.ForEach(mats, new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, Environment.ProcessorCount / 2) }, m =>
			{
				try
				{
					pngs[m] = MaterialPng(m, dict, o.TexCap);
				}
				catch
				{
					pngs[m] = null;
				}
			});
		}
		foreach (MapMaterial m in mats)
		{
			GltfDoc.Mat gm = new GltfDoc.Mat
			{
				Name = m.Name.Length > 0 ? m.Name : "mat" + d.Materials.Count,
				BaseColor = new Vector4(SrgbToLinear(m.BaseColor.X), SrgbToLinear(m.BaseColor.Y), SrgbToLinear(m.BaseColor.Z), 1f),
				AlphaMode = m.AlphaTested ? "MASK" : "OPAQUE",
				DoubleSided = m.AlphaTested
			};
			if (pngs.TryGetValue(m, out var png) && png.HasValue)
			{
				d.Images.Add(new GltfDoc.Image { Name = gm.Name, Png = png.Value.Png });
				gm.Image = d.Images.Count - 1;
				gm.BaseColor = Vector4.One;
				rep.TextureBytes += png.Value.Png.Length;
				if (png.Value.Full) rep.FullTextures++;
			}
			d.Materials.Add(gm);
			matIdx[m] = d.Materials.Count - 1;
		}
		rep.Materials = d.Materials.Count;
		rep.Textures = d.Images.Count;
		int defMat = -1;

		// ---- geometry: one glTF mesh per shared MeshData list (instances)
		int geoRoot = d.AddNode(new GltfDoc.Node { Name = DccNames.GeometryRoot });
		Dictionary<List<MeshData>, int> meshOf = new Dictionary<List<MeshData>, int>(ReferenceEqualityComparer.Instance);
		Dictionary<string, int> levelNode = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
		foreach (var (it, _) in keep)
		{
			if (!meshOf.TryGetValue(it.Meshes, out int mi))
			{
				GltfDoc.Mesh gm = new GltfDoc.Mesh { Name = Regex.Replace(it.Name, @"-\d+$", "") };
				foreach (MeshData m in it.Meshes)
				{
					GltfDoc.Prim? p = PrimOf(m);
					if (p == null) continue;
					if (m.Material != null && matIdx.TryGetValue(m.Material, out int k))
					{
						p.Material = k;
					}
					else
					{
						if (defMat < 0)
						{
							d.Materials.Add(new GltfDoc.Mat { Name = "t2r_default", BaseColor = new Vector4(0.35f, 0.35f, 0.35f, 1f) });
							defMat = d.Materials.Count - 1;
						}
						p.Material = defMat;
					}
					gm.Prims.Add(p);
					rep.Prims++;
				}
				if (gm.Prims.Count == 0)
				{
					meshOf[it.Meshes] = -1;
					continue;
				}
				d.Meshes.Add(gm);
				mi = d.Meshes.Count - 1;
				meshOf[it.Meshes] = mi;
			}
			if (mi < 0) continue;
			string lv = it.Level.Length > 0 ? it.Level : "level";
			if (!levelNode.TryGetValue(lv, out int parent))
			{
				parent = d.AddNode(new GltfDoc.Node { Name = lv, Extras = new JObject { ["t2r_level"] = lv } }, geoRoot);
				levelNode[lv] = parent;
			}
			d.AddNode(new GltfDoc.Node { Name = it.Name, Matrix = it.World * shift, Mesh = mi, Extras = new JObject { ["t2r_item"] = it.Name, ["t2r_level"] = it.Level } }, parent);
			rep.Items++;
			rep.Triangles += it.Meshes.Sum(m => (long)m.Indices.Count / 3);
		}
		rep.Meshes = d.Meshes.Count;

		// ---- collision: own tree, own material, names end in _col
		if (o.Collision && collision.Count > 0)
		{
			int colRoot = d.AddNode(new GltfDoc.Node { Name = DccNames.CollisionRoot });
			d.Materials.Add(new GltfDoc.Mat { Name = "t2r_collision", BaseColor = new Vector4(1f, 0.1f, 0.1f, 0.4f), AlphaMode = "BLEND", DoubleSided = true });
			int colMat = d.Materials.Count - 1;
			d.Materials.Add(new GltfDoc.Mat { Name = "t2r_collision_other", BaseColor = new Vector4(0.1f, 0.6f, 1f, 0.3f), AlphaMode = "BLEND", DoubleSided = true });
			int othMat = d.Materials.Count - 1;
			foreach (var c in collision)
			{
				List<float> pos = new List<float>();
				for (int t = 0; t < c.Count; t++)
				{
					int b = t * 9;
					if (b + 9 > c.Tris.Length) break;
					if (o.Area.HasValue)
					{
						bool any = false;
						for (int v = 0; v < 3 && !any; v++)
						{
							any = Inside(new Vector3(c.Tris[b + v * 3], c.Tris[b + v * 3 + 1], c.Tris[b + v * 3 + 2]), o.Area.Value);
						}
						if (!any) continue;
					}
					for (int v = 0; v < 3; v++)
					{
						pos.Add(c.Tris[b + v * 3] - origin.X);
						pos.Add(c.Tris[b + v * 3 + 1] - origin.Y);
						pos.Add(c.Tris[b + v * 3 + 2] - origin.Z);
					}
				}
				if (pos.Count < 9) continue;
				// 64k vertex chunks keep 16-bit indices and stay friendly to every importer
				const int chunk = 65535 / 3 * 3;
				int nverts = pos.Count / 3;
				int part = 0;
				for (int s = 0; s < nverts; s += chunk, part++)
				{
					int n = Math.Min(chunk, nverts - s);
					GltfDoc.Prim p = new GltfDoc.Prim { Pos = pos.GetRange(s * 3, n * 3).ToArray(), Idx = Enumerable.Range(0, n).ToArray(), Material = c.Other ? othMat : colMat };
					string nm = $"{c.Level}{(c.Other ? "_other" : "")}{(nverts > chunk ? "_" + part : "")}_col";
					d.Meshes.Add(new GltfDoc.Mesh { Name = nm, Prims = { p } });
					d.AddNode(new GltfDoc.Node { Name = nm, Mesh = d.Meshes.Count - 1, Extras = new JObject { ["t2r_role"] = "collision", ["t2r_level"] = c.Level, ["t2r_layer"] = c.Other ? "other" : "player" } }, colRoot);
					rep.CollisionTris += n / 3;
				}
			}
		}

		// ---- markers: named empties with the full spawner in extras
		if (marks.Count > 0)
		{
			int mr = d.AddNode(new GltfDoc.Node { Name = DccNames.MarkersRoot });
			Dictionary<SpotKind, int> kindNode = new Dictionary<SpotKind, int>();
			foreach (Spawner s in marks)
			{
				SpotKind k = MapKit.Classify(s);
				if (!kindNode.TryGetValue(k, out int kn))
				{
					kn = d.AddNode(new GltfDoc.Node { Name = "MARKERS_" + DccNames.MarkerToken(k) }, mr);
					kindNode[k] = kn;
				}
				d.AddNode(new GltfDoc.Node
				{
					Name = DccNames.MarkerName(s),
					T = s.Position - origin,
					R = s.EffectiveRotationQuaternion,
					S = s.Scale,
					Extras = new JObject { ["t2r_spawner"] = SpawnerJson(s), ["t2r_kind"] = DccNames.MarkerToken(k) }
				}, kn);
				rep.Markers++;
			}
		}
		d.Save(path);
		rep.Seconds = sw.Elapsed.TotalSeconds;
		return rep;
	}

	/// <summary>Export to .fbx: the glb is written next to it first (kept: it holds the textures and extras FBX loses), then converted by assimp.</summary>
	public static DccExportReport ExportAny(string path, IReadOnlyList<DccExportItem> items, IReadOnlyList<(string Level, float[] Tris, int Count, bool Other)> collision,
		IReadOnlyList<Spawner> spawners, DccExportOptions o)
	{
		if (!DccFbx.IsFbx(path))
		{
			return Export(path, items, collision, spawners, o);
		}
		string glb = System.IO.Path.ChangeExtension(path, ".glb");
		DccExportReport r = Export(glb, items, collision, spawners, o);
		Stopwatch sw = Stopwatch.StartNew();
		DccFbx.GlbToFbx(glb, path);
		r.Path = path;
		r.Seconds += sw.Elapsed.TotalSeconds;
		r.Notes.Add("FBX written through assimp (centimetres, Y-up); textures and extras are in the .glb next to it");
		return r;
	}

	public static JObject SpawnerJson(Spawner s) => new JObject
	{
		["name"] = s.SpawnerName,
		["art"] = s.ArtGroup,
		["process"] = s.ProcessType.ToString(),
		["auto"] = s.AutoSpawn,
		["multi"] = s.MultiSpawn,
		["parent"] = s.Parent?.SpawnerName ?? "",
		["notes"] = s.SpawnerNotes
	};

	private static float SrgbToLinear(float c) => c <= 0.04045f ? c / 12.92f : MathF.Pow((c + 0.055f) / 1.055f, 2.4f);

	private static GltfDoc.Prim? PrimOf(MeshData m)
	{
		int n = m.Vertices.Count;
		if (n < 3 || m.Indices.Count < 3) return null;
		List<int> idx = new List<int>(m.Indices.Count);
		for (int i = 0; i + 2 < m.Indices.Count; i += 3)
		{
			int a = m.Indices[i], b = m.Indices[i + 1], c = m.Indices[i + 2];
			if ((uint)a >= n || (uint)b >= n || (uint)c >= n || a == b || b == c || a == c) continue;
			if (!Ok(m.Vertices[a]) || !Ok(m.Vertices[b]) || !Ok(m.Vertices[c])) continue;
			idx.Add(a); idx.Add(b); idx.Add(c);
		}
		if (idx.Count < 3) return null;
		float[] pos = new float[n * 3];
		for (int i = 0; i < n; i++)
		{
			Vector3 v = Ok(m.Vertices[i]) ? m.Vertices[i] : Vector3.Zero;
			pos[i * 3] = v.X; pos[i * 3 + 1] = v.Y; pos[i * 3 + 2] = v.Z;
		}
		float[]? uv = null;
		if (m.UVs != null && m.UVs.Count == n)
		{
			uv = new float[n * 2];
			for (int i = 0; i < n; i++)
			{
				uv[i * 2] = float.IsFinite(m.UVs[i].X) ? m.UVs[i].X : 0;
				uv[i * 2 + 1] = float.IsFinite(m.UVs[i].Y) ? m.UVs[i].Y : 0;
			}
		}
		return new GltfDoc.Prim { Pos = pos, Uv = uv, Idx = idx.ToArray() };
	}

	private static bool Ok(Vector3 v) => float.IsFinite(v.X) && float.IsFinite(v.Y) && float.IsFinite(v.Z) && MathF.Abs(v.X) < 1e6f && MathF.Abs(v.Y) < 1e6f && MathF.Abs(v.Z) < 1e6f;

	// ---- textures: full-size albedo from the game dicts (else the level stub), opacity map red -> alpha

	private static (byte[] Rgba, int W, int H, bool Full)? Decode(ulong hash, MapTexture? stub, bool dict, int cap)
	{
		if (dict)
		{
			TextureDictionary.Entry? e = TextureDictionary.Lookup(hash);
			if (e != null && (stub == null || e.Width > stub.Width))
			{
				byte[]? raw = TextureDictionary.Read(e);
				byte[]? rgba = raw == null ? null : BcDecoder.DecodeTopMip((int)e.Format, e.Width, e.Height, raw);
				if (rgba != null)
				{
					var (r, w, h) = Shrink(rgba, e.Width, e.Height, cap);
					return (r, w, h, true);
				}
			}
		}
		byte[]? s = stub?.Rgba();
		return s == null ? null : (s, stub!.Width, stub.Height, false);
	}

	private static ulong? SlotHash(MapMaterial m, Func<string, bool> want, string? first)
	{
		if (m.Slots == null) return null;
		if (first != null && m.Slots.TryGetValue(first, out ulong h0)) return h0;
		foreach (var kv in m.Slots)
		{
			if (want(kv.Key)) return kv.Value;
		}
		return null;
	}

	private static (byte[] Png, bool Full)? MaterialPng(MapMaterial m, bool dict, int cap)
	{
		ulong? ah = m.Albedo?.Hash ?? SlotHash(m, s => s.Contains("BaseColor") && s.EndsWith("Map"), "g_tNdFetchBaseColor01Map");
		if (ah == null) return null;
		var a = Decode(ah.Value, m.Albedo, dict, cap);
		if (a == null) return null;
		byte[] rgba = (byte[])a.Value.Rgba.Clone();
		int w = a.Value.W, h = a.Value.H;
		bool alpha = false;
		if (m.AlphaTested)
		{
			ulong? oh = m.Opacity?.Hash ?? SlotHash(m, s => s.Contains("Transparency") || s.Contains("Opacity") || s.Contains("Alpha"), null);
			var op = oh == null ? null : Decode(oh.Value, m.Opacity, dict, cap);
			if (op != null)
			{
				byte[] orgba = op.Value.W == w && op.Value.H == h ? op.Value.Rgba : Resample(op.Value.Rgba, op.Value.W, op.Value.H, w, h);
				for (int i = 0; i < w * h; i++) rgba[i * 4 + 3] = orgba[i * 4];
				alpha = true;
			}
			else
			{
				alpha = true;   // the albedo's own alpha
			}
		}
		if (!alpha)
		{
			for (int i = 0; i < w * h; i++) rgba[i * 4 + 3] = 255;
		}
		return (PngWriter.Encode(rgba, w, h, alpha), a.Value.Full);
	}

	private static (byte[], int, int) Shrink(byte[] rgba, int w, int h, int cap)
	{
		while (cap > 0 && (w > cap || h > cap) && w >= 2 && h >= 2)
		{
			int nw = w / 2, nh = h / 2;
			byte[] d = new byte[nw * nh * 4];
			for (int y = 0; y < nh; y++)
				for (int x = 0; x < nw; x++)
					for (int c = 0; c < 4; c++)
					{
						int s = rgba[((2 * y) * w + 2 * x) * 4 + c] + rgba[((2 * y) * w + 2 * x + 1) * 4 + c] + rgba[((2 * y + 1) * w + 2 * x) * 4 + c] + rgba[((2 * y + 1) * w + 2 * x + 1) * 4 + c];
						d[(y * nw + x) * 4 + c] = (byte)((s + 2) / 4);
					}
			rgba = d; w = nw; h = nh;
		}
		return (rgba, w, h);
	}

	private static byte[] Resample(byte[] src, int sw, int sh, int dw, int dh)
	{
		byte[] d = new byte[dw * dh * 4];
		for (int y = 0; y < dh; y++)
		{
			int sy = Math.Min(sh - 1, y * sh / dh);
			for (int x = 0; x < dw; x++)
			{
				int sx = Math.Min(sw - 1, x * sw / dw);
				Buffer.BlockCopy(src, (sy * sw + sx) * 4, d, (y * dw + x) * 4, 4);
			}
		}
		return d;
	}
}

// ====================================================================== import

public sealed class DccImportResult
{
	public sealed class Sub
	{
		public int Start, Count;
		public Vector4 Color = Vector4.One;
		public DccTexture? Tex, Normal, MetalRough, Glow, Occlusion;
		public GltfDoc.Mat? Mat;
		public float Rough = 0.9f, Metal;
		public bool Cut;
	}

	public sealed class Part
	{
		public string Name = "";
		public DccNames.Role Role;
		public string Art = "";
		/// <summary>World-space (game) triangles: vertices + indices, origin added back.</summary>
		public List<Vector3> Verts = new List<Vector3>();
		public List<int> Idx = new List<int>();
		public Vector4 Color = new Vector4(0.6f, 0.6f, 0.6f, 1f);
		/// <summary>Texture coordinate of every vertex; the runs of Idx with one material.</summary>
		public List<Vector2> Uvs = new List<Vector2>(), Uvs1 = new List<Vector2>();
		/// <summary>World-space normals; zero = the file has none for that vertex.</summary>
		public List<Vector3> Normals = new List<Vector3>();
		public List<Sub> Subs = new List<Sub>();
		public Matrix4x4 World = Matrix4x4.Identity;
		public JObject? Extras;
		public Vector3 Min, Max;
		/// <summary>Collision: an oriented box (yaw only) fits the mesh within 2 cm.</summary>
		public (Vector3 Center, Vector3 Size, float YawDeg)? Box;
	}

	public sealed class Marker
	{
		public string NodeName = "";
		public string Token = "";
		public string SpawnerName = "";
		public Vector3 Pos;
		public Quaternion Rot = Quaternion.Identity;
		public Vector3 Scale = Vector3.One;
		public JObject? Spawner;
	}

	public sealed class Edge
	{
		public string Kind = "cover";   // cover | climb
		public string Source = "";
		public List<Vector3> Pts = new List<Vector3>();
		public bool Closed;
		/// <summary>Height of the shape's top over its bottom.</summary>
		public float Height;
	}

	public string Path = "";
	public Vector3 Origin;
	public string OriginFrom = "none";
	public string MapKey = "";
	public string Generator = "";
	public readonly List<Part> Parts = new List<Part>();
	public readonly List<Marker> Markers = new List<Marker>();
	public readonly List<Edge> Edges = new List<Edge>();
	public readonly List<string> Notes = new List<string>();
	public double Seconds;

	public IEnumerable<Part> Of(DccNames.Role r) => Parts.Where(p => p.Role == r);

	public override string ToString()
	{
		int Count(DccNames.Role r) => Parts.Count(p => p.Role == r);
		return $"{Count(DccNames.Role.Render)} render, {Count(DccNames.Role.Collision)} collision ({Parts.Count(p => p.Box.HasValue)} boxes), {Count(DccNames.Role.Cover)} cover, {Count(DccNames.Role.Climb)} climb, {Count(DccNames.Role.Art)} game art, {Markers.Count} markers, {Edges.Count} edges, {Parts.Sum(p => p.Idx.Count / 3):N0} tris, origin {Origin.X:0.##} {Origin.Y:0.##} {Origin.Z:0.##} ({OriginFrom}), {Seconds:0.00} s";
	}
}

public static class DccImport
{
	/// <summary>.glb / .gltf, or .fbx through the bundled assimp (DccFbx: converted to a temporary glb in metres first).</summary>
	public static DccImportResult ReadAny(string path)
	{
		if (!DccFbx.IsFbx(path))
		{
			return Read(path);
		}
		string tmp = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "t2r-dcc-" + Guid.NewGuid().ToString("N") + ".glb");
		try
		{
			Stopwatch sw = Stopwatch.StartNew();
			float s = DccFbx.FbxToGlb(path, tmp);
			DccImportResult r = Read(tmp, System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(path)));
			r.Path = path;
			r.Notes.Add($"FBX read through assimp, unit scale {s:0.####} (file units -> metres)");
			r.Seconds = sw.Elapsed.TotalSeconds;
			return r;
		}
		finally
		{
			try { File.Delete(tmp); } catch { }
		}
	}

	/// <summary>Parent-role inheritance: a mesh under a node named like "walls_col" is collision too (DCC groups / nulls / layers).</summary>
	public static DccImportResult Read(string path, string? searchDir = null)
	{
		Stopwatch sw = Stopwatch.StartNew();
		GltfDoc d = GltfDoc.Load(path, searchDir);
		DccTexture[] tex = d.Images.Select(i => new DccTexture(i.Name, i.Png, d.Images.Count)).ToArray();
		DccImportResult r = new DccImportResult { Path = path, Generator = d.Generator };
		r.MapKey = (string?)d.SceneExtras?["t2r"]?["map"] ?? "";
		Matrix4x4[] world = d.WorldMatrices();
		int[] parent = d.Parents();

		// origin: the T2R_ORIGIN empty (survives every DCC round trip), else the scene extras of an unmodified editor export
		int oi = Enumerable.Range(0, d.Nodes.Count).FirstOrDefault(i => DccNames.Clean(d.Nodes[i].Name).Equals(DccNames.OriginNode, StringComparison.OrdinalIgnoreCase), -1);
		if (oi >= 0)
		{
			r.Origin = -world[oi].Translation;
			r.OriginFrom = "T2R_ORIGIN";
		}
		else if (d.SceneExtras?["t2r"]?["origin"] is JArray oa && oa.Count == 3)
		{
			r.Origin = new Vector3((float)oa[0], (float)oa[1], (float)oa[2]);
			r.OriginFrom = "scene extras";
		}
		Matrix4x4 back = Matrix4x4.CreateTranslation(r.Origin);

		DccNames.Role Inherited(int i)
		{
			for (int p = parent[i]; p >= 0; p = parent[p])
			{
				DccNames.Role pr = DccNames.RoleOf(d.Nodes[p].Name, true, d.Nodes[p].Extras);
				if (pr is DccNames.Role.Collision or DccNames.Role.Cover or DccNames.Role.Climb or DccNames.Role.NoCol)
				{
					string pl = DccNames.Clean(d.Nodes[p].Name);
					if (pl.Equals(DccNames.CollisionRoot, StringComparison.OrdinalIgnoreCase)) return DccNames.Role.Collision;
					return pr;
				}
				if (DccNames.Clean(d.Nodes[p].Name).Equals(DccNames.CollisionRoot, StringComparison.OrdinalIgnoreCase)) return DccNames.Role.Collision;
			}
			return DccNames.Role.Render;
		}

		for (int i = 0; i < d.Nodes.Count; i++)
		{
			GltfDoc.Node n = d.Nodes[i];
			bool hasMesh = n.Mesh >= 0 && n.Mesh < d.Meshes.Count;
			DccNames.Role role = DccNames.RoleOf(n.Name, hasMesh, n.Extras);
			Matrix4x4 w = world[i] * back;
			if (role == DccNames.Role.Origin)
			{
				continue;
			}
			if (role == DccNames.Role.Marker)
			{
				DccNames.TryMarker(n.Name, out string tok, out string sname);
				JObject? sj = n.Extras?["t2r_spawner"] as JObject;
				Matrix4x4.Decompose(w, out Vector3 sc, out Quaternion q, out Vector3 t);
				r.Markers.Add(new DccImportResult.Marker { NodeName = n.Name, Token = tok, SpawnerName = sname, Pos = t, Rot = Quaternion.Normalize(q), Scale = sc, Spawner = sj });
				continue;
			}
			if (role == DccNames.Role.Art && !hasMesh)
			{
				// an empty named art_<prop>: the prop's pivot
				r.Parts.Add(new DccImportResult.Part { Name = n.Name, Role = role, Art = DccNames.ArtOf(n.Name, n.Extras), World = w, Extras = n.Extras, Min = w.Translation, Max = w.Translation });
				continue;
			}
			if (!hasMesh)
			{
				continue;
			}
			if (role == DccNames.Role.Render)
			{
				role = Inherited(i);
			}
			GltfDoc.Mesh gm = d.Meshes[n.Mesh];
			DccImportResult.Part part = new DccImportResult.Part { Name = n.Name, Role = role, World = w, Extras = n.Extras };
			if (role == DccNames.Role.Art)
			{
				part.Art = DccNames.ArtOf(n.Name, n.Extras);
			}
			Matrix4x4 turn = Matrix4x4.Invert(w, out Matrix4x4 winv) ? Matrix4x4.Transpose(winv) : Matrix4x4.Identity;
			foreach (GltfDoc.Prim p in gm.Prims)
			{
				int b = part.Verts.Count;
				for (int v = 0; v + 2 < p.Pos.Length; v += 3)
				{
					part.Verts.Add(Vector3.Transform(new Vector3(p.Pos[v], p.Pos[v + 1], p.Pos[v + 2]), w));
					int t = v / 3 * 2;
					part.Uvs.Add(p.Uv != null && t + 1 < p.Uv.Length ? new Vector2(p.Uv[t], p.Uv[t + 1]) : Vector2.Zero);
					part.Uvs1.Add(p.Uv1 != null && t + 1 < p.Uv1.Length ? new Vector2(p.Uv1[t], p.Uv1[t + 1]) : Vector2.Zero);
					Vector3 nv = p.Normal != null && v + 2 < p.Normal.Length ? Vector3.TransformNormal(new Vector3(p.Normal[v], p.Normal[v + 1], p.Normal[v + 2]), turn) : Vector3.Zero;
					part.Normals.Add(nv.LengthSquared() > 1e-12f ? Vector3.Normalize(nv) : Vector3.Zero);
				}
				// a mirrored node (negative determinant) flips the winding
				bool flip = w.GetDeterminant() < 0;
				DccImportResult.Sub sub = new DccImportResult.Sub { Start = part.Idx.Count };
				for (int k = 0; k + 2 < p.Idx.Length; k += 3)
				{
					part.Idx.Add(b + p.Idx[k]);
					part.Idx.Add(b + (flip ? p.Idx[k + 2] : p.Idx[k + 1]));
					part.Idx.Add(b + (flip ? p.Idx[k + 1] : p.Idx[k + 2]));
				}
				if (p.Material >= 0 && p.Material < d.Materials.Count)
				{
					GltfDoc.Mat gmat = d.Materials[p.Material];
					part.Color = sub.Color = gmat.BaseColor;
					sub.Rough = gmat.Rough;
					sub.Metal = gmat.Metal;
					sub.Cut = gmat.AlphaMode != "OPAQUE";
					DccTexture? Pic(GltfDoc.TexRef? t) => t != null && t.Image >= 0 && t.Image < tex.Length && tex[t.Image].HasData && (t.Uv == 1 ? p.Uv1 : p.Uv) != null ? tex[t.Image] : null;
					sub.Mat = gmat;
					sub.Tex = Pic(gmat.Base);
					sub.Normal = Pic(gmat.NormalTex);
					sub.MetalRough = Pic(gmat.MetalRough);
					sub.Glow = Pic(gmat.Glow);
					sub.Occlusion = Pic(gmat.OcclusionTex);
				}
				sub.Count = part.Idx.Count - sub.Start;
				part.Subs.Add(sub);
			}
			if (part.Verts.Count == 0)
			{
				continue;
			}
			part.Min = part.Verts.Aggregate(Vector3.Min);
			part.Max = part.Verts.Aggregate(Vector3.Max);
			if (role == DccNames.Role.Collision)
			{
				part.Box = FitBox(part.Verts);
			}
			if (role is DccNames.Role.Cover or DccNames.Role.Climb)
			{
				foreach (DccImportResult.Edge e in TopOutline(part))
				{
					e.Kind = role == DccNames.Role.Cover ? "cover" : "climb";
					r.Edges.Add(e);
				}
			}
			r.Parts.Add(part);
		}
		r.Seconds = sw.Elapsed.TotalSeconds;
		return r;
	}

	/// <summary>Oriented box (rotation about +Y only) that holds every vertex, if every vertex lies on its surface (2 cm) and its 8 corners are used: a box shape.</summary>
	public static (Vector3 Center, Vector3 Size, float YawDeg)? FitBox(List<Vector3> v)
	{
		if (v.Count < 8) return null;
		// candidate yaws: directions of the horizontal edges between vertex pairs on the bottom face (the lowest 2 cm)
		float minY = v.Min(p => p.Y);
		List<Vector3> bottom = v.Where(p => p.Y < minY + 0.02f).Distinct().Take(64).ToList();
		List<float> yaws = new List<float> { 0f };
		for (int i = 0; i < bottom.Count; i++)
			for (int j = i + 1; j < bottom.Count; j++)
			{
				Vector3 dlt = bottom[j] - bottom[i];
				if (dlt.X * dlt.X + dlt.Z * dlt.Z > 0.01f)
				{
					float a = MathF.Atan2(-dlt.Z, dlt.X);
					a = ((a % (MathF.PI / 2)) + MathF.PI / 2) % (MathF.PI / 2);
					yaws.Add(a);
				}
			}
		(Vector3 C, Vector3 S, float Y, float Area)? best = null;
		foreach (float yaw in yaws.Distinct())
		{
			float c = MathF.Cos(yaw), s = MathF.Sin(yaw);
			// local x axis (c, 0, -s), local z axis (s, 0, c) (level_edit.box_tris convention)
			float lx0 = float.MaxValue, lx1 = float.MinValue, lz0 = float.MaxValue, lz1 = float.MinValue, y0 = float.MaxValue, y1 = float.MinValue;
			foreach (Vector3 p in v)
			{
				float lx = p.X * c - p.Z * s, lz = p.X * s + p.Z * c;
				lx0 = MathF.Min(lx0, lx); lx1 = MathF.Max(lx1, lx);
				lz0 = MathF.Min(lz0, lz); lz1 = MathF.Max(lz1, lz);
				y0 = MathF.Min(y0, p.Y); y1 = MathF.Max(y1, p.Y);
			}
			float area = (lx1 - lx0) * (lz1 - lz0);
			if (best == null || area < best.Value.Area - 1e-5f)
			{
				float cx = (lx0 + lx1) / 2, cz = (lz0 + lz1) / 2;
				Vector3 center = new Vector3(cx * c + cz * s, (y0 + y1) / 2, -cx * s + cz * c);
				best = (center, new Vector3(lx1 - lx0, y1 - y0, lz1 - lz0), yaw, area);
			}
		}
		if (best == null) return null;
		var (bc, bs, by, _) = best.Value;
		float cc = MathF.Cos(by), ss = MathF.Sin(by);
		const float tol = 0.02f;
		bool[] corner = new bool[8];
		foreach (Vector3 p in v)
		{
			Vector3 q = p - bc;
			float lx = q.X * cc - q.Z * ss, ly = q.Y, lz = q.X * ss + q.Z * cc;
			float dx = bs.X / 2 - MathF.Abs(lx), dy = bs.Y / 2 - MathF.Abs(ly), dz = bs.Z / 2 - MathF.Abs(lz);
			if (MathF.Min(dx, MathF.Min(dy, dz)) > tol) return null;   // inside the box, not on its surface
			if (dx <= tol && dy <= tol && dz <= tol)
			{
				corner[(lx > 0 ? 4 : 0) + (ly > 0 ? 2 : 0) + (lz > 0 ? 1 : 0)] = true;
			}
		}
		if (corner.Any(x => !x) || bs.X < 0.01f || bs.Y < 0.01f || bs.Z < 0.01f) return null;
		float deg = by * 180f / MathF.PI;
		return (bc, bs, MathF.Round(deg * 100f) / 100f);
	}

	/// <summary>Cover / climb edges: the boundary of the up-facing triangles at the top of the shape (within 3 cm of its highest point), as closed loops.</summary>
	public static List<DccImportResult.Edge> TopOutline(DccImportResult.Part p)
	{
		List<DccImportResult.Edge> res = new List<DccImportResult.Edge>();
		float top = p.Max.Y;
		// weld positions (1 mm) so DCC exports with split vertices (UV seams) still share edges
		Dictionary<(long, long, long), int> weld = new Dictionary<(long, long, long), int>();
		List<Vector3> pts = new List<Vector3>();
		int W(Vector3 v)
		{
			var k = ((long)MathF.Round(v.X * 1000), (long)MathF.Round(v.Y * 1000), (long)MathF.Round(v.Z * 1000));
			if (!weld.TryGetValue(k, out int i)) { i = pts.Count; pts.Add(v); weld[k] = i; }
			return i;
		}
		Dictionary<(int, int), int> edgeUse = new Dictionary<(int, int), int>();
		for (int t = 0; t + 2 < p.Idx.Count; t += 3)
		{
			Vector3 a = p.Verts[p.Idx[t]], b = p.Verts[p.Idx[t + 1]], c = p.Verts[p.Idx[t + 2]];
			Vector3 n = Vector3.Cross(b - a, c - a);
			float len = n.Length();
			if (len < 1e-8f || n.Y / len < 0.9f) continue;
			if (a.Y < top - 0.03f || b.Y < top - 0.03f || c.Y < top - 0.03f) continue;
			int ia = W(a), ib = W(b), ic = W(c);
			foreach (var (u, w) in new[] { (ia, ib), (ib, ic), (ic, ia) })
			{
				edgeUse[(u, w)] = edgeUse.TryGetValue((u, w), out int x) ? x + 1 : 1;
			}
		}
		// boundary = directed edge whose reverse is not used (counter-clockwise seen from above for up-facing triangles)
		Dictionary<int, int> next = new Dictionary<int, int>();
		foreach (var e in edgeUse.Keys)
		{
			if (!edgeUse.ContainsKey((e.Item2, e.Item1)))
			{
				next[e.Item1] = e.Item2;
			}
		}
		HashSet<int> used = new HashSet<int>();
		foreach (int start in next.Keys.ToList())
		{
			if (used.Contains(start)) continue;
			DccImportResult.Edge e = new DccImportResult.Edge { Source = p.Name, Height = p.Max.Y - p.Min.Y };
			int cur = start;
			while (!used.Contains(cur) && next.TryGetValue(cur, out int nx))
			{
				used.Add(cur);
				e.Pts.Add(pts[cur]);
				cur = nx;
			}
			e.Closed = cur == start;
			if (!e.Closed && next.ContainsKey(cur) == false) e.Pts.Add(pts[cur]);
			// drop collinear points (a quad top split in triangles gives no extra points, a subdivided one does)
			for (int i = e.Pts.Count - 1; i >= 0 && e.Pts.Count > 3; i--)
			{
				Vector3 pa = e.Pts[(i - 1 + e.Pts.Count) % e.Pts.Count], pb = e.Pts[i], pc = e.Pts[(i + 1) % e.Pts.Count];
				if (Vector3.Cross(pb - pa, pc - pb).Length() < 1e-4f * Math.Max(1f, (pc - pa).Length())) e.Pts.RemoveAt(i);
			}
			if (e.Pts.Count >= 2) res.Add(e);
		}
		return res;
	}

	// ---- markers -> spawners

	public sealed class MarkerPlan
	{
		public readonly List<(Spawner Target, Vector3 Pos, Quaternion Rot, Vector3 Scale)> Moves = new List<(Spawner, Vector3, Quaternion, Vector3)>();
		public readonly List<Spawner> Adds = new List<Spawner>();
		public readonly List<string> Skipped = new List<string>();
		/// <summary>Marker node name -> spawner name, for every marker that has one after this import (moved, unchanged or new).</summary>
		public readonly Dictionary<string, string> Bindings = new Dictionary<string, string>(StringComparer.Ordinal);
		public override string ToString() => $"{Moves.Count} moved, {Adds.Count} new, {Skipped.Count} skipped";
	}

	/// <summary>Matches marker empties to spawners: first the node's binding from an earlier import of the same file (so a DCC copy "T2R_box_x.001"
	/// or a bare "T2R_respawn" keeps the spawner it made last time), then the spawner name in the node name / extras (first node wins); anything
	/// else becomes a new spawner of that kind. Position changes under 1 mm and rotation changes under ~0.05 degree are not moves.</summary>
	public static MarkerPlan PlanMarkers(DccImportResult r, IReadOnlyList<Spawner> existing, IReadOnlyDictionary<string, string>? bound = null)
	{
		MarkerPlan plan = new MarkerPlan();
		Dictionary<string, Spawner> byName = new Dictionary<string, Spawner>(StringComparer.Ordinal);
		foreach (Spawner s in existing)
		{
			byName.TryAdd(s.SpawnerName, s);
		}
		HashSet<string> claimed = new HashSet<string>(StringComparer.Ordinal);
		// bindings first: a bound node keeps its spawner even when an unbound node earlier in the file carries the same name
		Dictionary<DccImportResult.Marker, Spawner> pre = new Dictionary<DccImportResult.Marker, Spawner>();
		if (bound != null)
		{
			foreach (DccImportResult.Marker m in r.Markers)
			{
				if (bound.TryGetValue(m.NodeName, out string? bn) && !claimed.Contains(bn) && byName.TryGetValue(bn, out Spawner? bs))
				{
					claimed.Add(bn);
					pre[m] = bs;
				}
			}
		}
		List<Spawner> all = existing.ToList();
		foreach (DccImportResult.Marker m in r.Markers)
		{
			if (!pre.TryGetValue(m, out Spawner? s))
			{
				string name = m.SpawnerName.Length > 0 ? m.SpawnerName : (string?)m.Spawner?["name"] ?? "";
				if (name.Length > 0 && !claimed.Contains(name) && byName.TryGetValue(name, out s))
				{
					claimed.Add(name);
				}
				else
				{
					s = null;
				}
			}
			if (s != null)
			{
				plan.Bindings[m.NodeName] = s.SpawnerName;
				float dq = MathF.Abs(Quaternion.Dot(Quaternion.Normalize(s.EffectiveRotationQuaternion), m.Rot));
				if (Vector3.Distance(s.Position, m.Pos) > 0.001f || dq < 0.9999999f || Vector3.Distance(s.Scale, m.Scale) > 0.001f)
				{
					plan.Moves.Add((s, m.Pos, m.Rot, m.Scale));
				}
				continue;
			}
			var kind = DccNames.Markers.FirstOrDefault(k => k.Token == m.Token);
			Spawner? fresh = null;
			if (kind.Palette.HasValue)
			{
				fresh = MapKit.Create(kind.Palette.Value, all, m.Pos, 0f).FirstOrDefault();
			}
			else if (m.Spawner != null && byName.TryGetValue((string?)m.Spawner["name"] ?? "", out Spawner? tmpl))
			{
				// a copy of a marker kind the palette cannot make (cover prop, vehicle, other): clone the source spawner with a new name
				fresh = tmpl.Clone();
				fresh.Parent = null;
				string bn = Regex.Replace(tmpl.SpawnerName, @"-\d+$", "");
				int k = 1;
				while (all.Any(x => x.SpawnerName == bn + "-" + k)) k++;
				fresh.SpawnerName = bn + "-" + k;
			}
			if (fresh == null)
			{
				plan.Skipped.Add(m.NodeName + " (no spawner to copy and no palette entry for '" + m.Token + "')");
				continue;
			}
			fresh.Position = m.Pos;
			fresh.SourceRotationQuaternion = m.Rot;
			fresh.Scale = m.Scale;
			plan.Adds.Add(fresh);
			plan.Bindings[m.NodeName] = fresh.SpawnerName;
			all.Add(fresh);
		}
		return plan;
	}

	/// <summary>Node -> spawner bindings stored in an earlier spec fragment of the same file ("markers": [{"node", "spawner"}]).</summary>
	public static Dictionary<string, string> LoadBindings(string specPath)
	{
		Dictionary<string, string> b = new Dictionary<string, string>(StringComparer.Ordinal);
		try
		{
			if (File.Exists(specPath) && JObject.Parse(File.ReadAllText(specPath))["markers"] is JArray a)
			{
				foreach (JToken m in a)
				{
					string? n = (string?)m["node"], s = (string?)m["spawner"];
					if (!string.IsNullOrEmpty(n) && !string.IsNullOrEmpty(s)) b[n] = s;
				}
			}
		}
		catch
		{
		}
		return b;
	}

	// ---- map spec fragment (tools/dcc/dcc_merge_spec.py merges it into sp_maps.json / <key>-user-edges.json)

	public static JObject BuildSpec(DccImportResult r, string mapKey, Func<Vector3, string>? levelAt = null, IReadOnlyDictionary<string, string>? bindings = null)
	{
		string src = "dcc:" + System.IO.Path.GetFileName(r.Path);
		double R(float x) => Math.Round(x, 4);
		JArray props = new JArray();
		foreach (DccImportResult.Part p in r.Of(DccNames.Role.Art))
		{
			Matrix4x4.Decompose(p.World, out _, out Quaternion q, out Vector3 t);
			if (p.Verts.Count > 0)
			{
				// a mesh standing in for the prop: its pivot is the node origin
				t = p.World.Translation;
			}
			q = Quaternion.Normalize(q);
			props.Add(new JObject { ["art"] = p.Art, ["pos"] = new JArray(R(t.X), R(t.Y), R(t.Z)), ["quat"] = new JArray(R(q.X), R(q.Y), R(q.Z), R(q.W)), ["src"] = src + "/" + DccNames.Clean(p.Name) });
		}
		JArray edits = new JArray();
		foreach (IGrouping<string, DccImportResult.Part> g in r.Of(DccNames.Role.Collision).Where(p => p.Box.HasValue).GroupBy(p => levelAt?.Invoke(p.Box!.Value.Center) ?? ""))
		{
			Vector3 mn = g.Select(p => p.Min).Aggregate(Vector3.Min) - new Vector3(2f), mx = g.Select(p => p.Max).Aggregate(Vector3.Max) + new Vector3(2f);
			JArray boxes = new JArray();
			foreach (DccImportResult.Part p in g)
			{
				var b = p.Box!.Value;
				boxes.Add(new JObject { ["name"] = DccNames.Clean(p.Name), ["center"] = new JArray(R(b.Center.X), R(b.Center.Y), R(b.Center.Z)), ["size"] = new JArray(R(b.Size.X), R(b.Size.Y), R(b.Size.Z)), ["yaw"] = b.YawDeg });
			}
			edits.Add(new JObject
			{
				["name"] = $"{src} collision boxes",
				["level"] = g.Key,
				["action"] = "add",
				["box"] = new JArray(R(mn.X), R(mn.Y), R(mn.Z), R(mx.X), R(mx.Y), R(mx.Z)),
				["render"] = false,
				["collision"] = new JObject(),
				["boxes"] = boxes,
				["src"] = src
			});
		}
		JArray edges = new JArray();
		foreach (DccImportResult.Edge e in r.Edges)
		{
			edges.Add(new JObject { ["kind"] = e.Kind, ["height"] = R(e.Height), ["closed"] = e.Closed, ["pts"] = new JArray(e.Pts.Select(p => new JArray(R(p.X), R(p.Y), R(p.Z)))), ["src"] = src + "/" + DccNames.Clean(e.Source) });
		}
		JArray custom = new JArray();
		foreach (DccImportResult.Part p in r.Parts.Where(p => p.Role is DccNames.Role.Render or DccNames.Role.NoCol || p.Role == DccNames.Role.Collision && !p.Box.HasValue))
		{
			custom.Add(new JObject
			{
				["name"] = DccNames.Clean(p.Name),
				["role"] = p.Role.ToString().ToLowerInvariant(),
				["tris"] = p.Idx.Count / 3,
				["min"] = new JArray(R(p.Min.X), R(p.Min.Y), R(p.Min.Z)),
				["max"] = new JArray(R(p.Max.X), R(p.Max.Y), R(p.Max.Z)),
				["route"] = p.Role == DccNames.Role.Collision ? "non-box collision: waits for a triangle 'add' mode in level_edit.py" : "custom mesh: editor preview only (game route: donor actor pak + rename_pak + mesh_replace, or the prefab-as-extra-level route)"
			});
		}
		JArray markers = new JArray(r.Markers.Select(m => new JObject { ["node"] = m.NodeName, ["kind"] = m.Token, ["spawner"] = bindings != null && bindings.TryGetValue(m.NodeName, out string? bs) ? bs : m.SpawnerName, ["pos"] = new JArray(R(m.Pos.X), R(m.Pos.Y), R(m.Pos.Z)) }));
		return new JObject
		{
			["_doc"] = "DCC bridge map spec fragment (tools/local/SceneEditor/DCC-BRIDGE-PLAN.md). Merge with tools/dcc/dcc_merge_spec.py; entries carry src so a re-import replaces them.",
			["map"] = mapKey,
			["src"] = src,
			["origin"] = new JArray(R(r.Origin.X), R(r.Origin.Y), R(r.Origin.Z)),
			["props"] = props,
			["edits"] = edits,
			["edges"] = edges,
			["markers"] = markers,
			["custom"] = custom
		};
	}
}
