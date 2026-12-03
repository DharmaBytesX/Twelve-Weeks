using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Numerics;
using Newtonsoft.Json.Linq;

namespace TLOUSceneEditor.Core;

/// <summary>
/// Level prefabs: a baked object (a house) that tools/maps/prefab_level.py cut into a small level of its own. In a scene a copy is an
/// object with the art group "t2r-pf-&lt;name&gt;": position = where the prefab's pivot (bottom centre) goes, rotation = yaw only.
/// The editor import turns these into sp_maps.json "level_prefabs".
/// </summary>
public static class LevelPrefabs
{
	public const string ArtPrefix = "t2r-pf-";

	/// <summary>re/maps/level-prefab-cache of the main checkout (set by the main window).</summary>
	public static string CacheRoot { get; set; } = "";

	public static bool IsArt(string? art) => art != null && art.StartsWith(ArtPrefix, StringComparison.OrdinalIgnoreCase);

	public static string NameOf(string art) => art.Substring(ArtPrefix.Length);

	public static string PakPath(string name) => Path.Combine(CacheRoot, name, ArtPrefix + name + ".pak");

	public static string JsonPath(string name) => Path.Combine(CacheRoot, name, "prefab.json");

	/// <summary>The level was cut out: it can be drawn and built.</summary>
	public static bool IsReady(string name) => CacheRoot.Length > 0 && File.Exists(JsonPath(name)) && File.Exists(PakPath(name));

	/// <summary>The Project asset (.prefab) of a level prefab.</summary>
	public static JObject Asset(string name, string sourceAsset, string fromMap) => new JObject
	{
		["type"] = "level",
		["name"] = name,
		["asset"] = sourceAsset,
		["from_map"] = fromMap
	};

	/// <summary>The prefab's meshes around its pivot (only the placements the cut kept; the rest of that level was moved away).</summary>
	public static List<MeshData> LoadMeshes(string name)
	{
		List<MeshData> result = new List<MeshData>();
		if (!IsReady(name))
		{
			return result;
		}
		JObject j = JObject.Parse(File.ReadAllText(JsonPath(name)));
		HashSet<long> kept = new HashSet<long>((j["kept"] as JArray ?? new JArray()).Select(t => Hex((string?)t)));
		kept.Add(Hex((string?)j["record"]));
		JArray p = (JArray)j["pivot"]!;
		Vector3 pivot = new Vector3((float)p[0], (float)p[1], (float)p[2]);
		(Vector3 Lo, Vector3 Hi)? box = j["box"] is JArray { Count: 6 } bx ? (new Vector3((float)bx[0], (float)bx[1], (float)bx[2]), new Vector3((float)bx[3], (float)bx[4], (float)bx[5])) : null;
		HashSet<long> hidden = new HashSet<long>((j["hidden_entries"] as JArray ?? new JArray()).Select(t => Hex((string?)t)));
		PackageContent? c = PackageReader.ParsePackage(File.ReadAllBytes(PakPath(name)));
		foreach (MeshGroupData g in c?.MeshGroups ?? new List<MeshGroupData>())
		{
			if (!kept.Contains(g.PlacementOffset) && !kept.Contains(g.RecordOffset))
			{
				continue;
			}
			if (hidden.Contains(g.RecordOffset))
			{
				continue;   // a part of a kept object that was not chosen
			}
			if (MapKit.IsProxyGeometry(g.Name, g.AssetPath))
			{
				continue;   // the level's shadow-only mesh: the game never draws it (the map view skips it too)
			}
			bool world = g.Transform.IsIdentity;   // a merged mesh of the whole level: only its part inside the prefab's box belongs to it
			foreach (MeshData m in g.Meshes)
			{
				MeshData? k = Placed(m, g.Transform, pivot, world ? box : null);
				if (k != null)
				{
					result.Add(k);
				}
			}
		}
		return result;
	}

	private static MeshData? Placed(MeshData m, Matrix4x4 t, Vector3 pivot, (Vector3 Lo, Vector3 Hi)? box)
	{
		List<Vector3> v = new List<Vector3>(m.Vertices.Count);
		foreach (Vector3 x in m.Vertices)
		{
			v.Add(Vector3.Transform(x, t) - pivot);
		}
		if (box == null)
		{
			return new MeshData { Name = m.Name, SourcePath = m.SourcePath, Vertices = v, Indices = Alive(m.Indices), UVs = m.UVs, Material = m.Material, MaterialId = m.MaterialId, Streams = m.Streams };
		}
		Vector3 lo = box.Value.Lo - pivot, hi = box.Value.Hi - pivot;
		Dictionary<int, int> map = new Dictionary<int, int>();
		List<int> src = new List<int>();
		MeshData r = new MeshData { Name = m.Name, SourcePath = m.SourcePath, UVs = m.UVs != null ? new List<Vector2>() : null, Material = m.Material, MaterialId = m.MaterialId };
		for (int i = 0; i + 2 < m.Indices.Count; i += 3)
		{
			int a = m.Indices[i], b = m.Indices[i + 1], c = m.Indices[i + 2];
			if ((uint)a >= v.Count || (uint)b >= v.Count || (uint)c >= v.Count)
			{
				continue;
			}
			if (a == b || b == c || a == c)
			{
				continue;   // cut away by the extract
			}
			Vector3 mid = (v[a] + v[b] + v[c]) / 3f;
			if (mid.X < lo.X || mid.Y < lo.Y || mid.Z < lo.Z || mid.X > hi.X || mid.Y > hi.Y || mid.Z > hi.Z)
			{
				continue;
			}
			foreach (int k in new[] { a, b, c })
			{
				if (!map.TryGetValue(k, out int n))
				{
					map[k] = n = r.Vertices.Count;
					r.Vertices.Add(v[k]);
					src.Add(k);
					r.UVs?.Add(k < m.UVs!.Count ? m.UVs[k] : Vector2.Zero);
				}
				r.Indices.Add(n);
			}
		}
		if (m.Streams != null)
		{
			r.Streams = new Dictionary<int, float[]>();
			foreach (KeyValuePair<int, float[]> st in m.Streams)
			{
				float[] d = new float[src.Count * 4];
				for (int i = 0; i < src.Count; i++)
				{
					for (int k = 0; k < 4 && src[i] * 4 + k < st.Value.Length; k++)
					{
						d[i * 4 + k] = st.Value[src[i] * 4 + k];
					}
				}
				r.Streams[st.Key] = d;
			}
		}
		return r.Indices.Count > 0 ? r : null;
	}

	/// <summary>Triangles that are still there (the extract turns cut ones into points).</summary>
	private static List<int> Alive(List<int> ix)
	{
		List<int> r = new List<int>(ix.Count);
		for (int i = 0; i + 2 < ix.Count; i += 3)
		{
			if (ix[i] != ix[i + 1] && ix[i + 1] != ix[i + 2] && ix[i] != ix[i + 2])
			{
				r.Add(ix[i]);
				r.Add(ix[i + 1]);
				r.Add(ix[i + 2]);
			}
		}
		return r.Count == ix.Count ? ix : r;
	}

	private static long Hex(string? s)
	{
		if (string.IsNullOrEmpty(s))
		{
			return -2;
		}
		return long.Parse(s.StartsWith("0x", StringComparison.OrdinalIgnoreCase) ? s.Substring(2) : s, NumberStyles.HexNumber, CultureInfo.InvariantCulture);
	}
}
