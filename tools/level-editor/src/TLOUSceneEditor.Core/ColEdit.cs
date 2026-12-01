using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;

namespace TLOUSceneEditor.Core;

/// <summary>One collision edit of a map (tools/maps/data/&lt;key&gt;-colledits.json, read by tools/maps/coll_edit.py): kind "verts" = vertices moved
/// (original position -> new position, identified by WORLD POSITION), "delete" = triangles removed (3 original vertex positions each),
/// "box" = a solid box added to the level collision, "quad" = a thin slab over 4 points.</summary>
public sealed class ColEditEntry
{
	public string Name = "";
	public string Level = "";
	public string Kind = "verts";
	public bool Active = true;
	public List<float[]> From = new List<float[]>();     // verts: original positions (3 floats)
	public List<float[]> To = new List<float[]>();       // verts: new positions
	public List<float[]> Tris = new List<float[]>();     // delete: 9 floats per triangle (original positions)
	public float[] Center = new float[3];                // box
	public float[] Size = new float[] { 1, 1, 1 };       // box (w, h, d of its own frame)
	public float Yaw;                                    // box, degrees about +Y
	public List<float[]> Points = new List<float[]>();   // quad: 4 corners in order
	public float Thickness = 0.04f;                      // quad
	public float[]? Like;                                // box / quad: the collision material is copied from the nearest wall to this point
}

public static class ColEditStore
{
	private static float[] F(JToken? t, int n, float fill = 0)
	{
		float[] r = new float[n];
		for (int i = 0; i < n; i++)
		{
			r[i] = t is JArray a && i < a.Count ? (float)a[i] : fill;
		}
		return r;
	}

	public static List<ColEditEntry> Load(string path)
	{
		List<ColEditEntry> r = new List<ColEditEntry>();
		if (!File.Exists(path))
		{
			return r;
		}
		JObject o = JObject.Parse(File.ReadAllText(path));
		foreach (JToken e in (JArray)(o["edits"] ?? new JArray()))
		{
			ColEditEntry c = new ColEditEntry
			{
				Name = (string?)e["name"] ?? "",
				Level = (string?)e["level"] ?? "",
				Kind = (string?)e["kind"] ?? "verts",
				Active = (bool?)e["active"] ?? true,
				Yaw = (float?)e["yaw"] ?? 0f,
				Thickness = (float?)e["thickness"] ?? 0.04f
			};
			if (e["moves"] is JArray ma)
			{
				foreach (JToken m in ma)
				{
					c.From.Add(F(m["from"], 3));
					c.To.Add(F(m["to"], 3));
				}
			}
			if (e["tris"] is JArray ta)
			{
				c.Tris = ta.Select(t => F(t, 9)).ToList();
			}
			if (e["center"] != null)
			{
				c.Center = F(e["center"], 3);
			}
			if (e["size"] != null)
			{
				c.Size = F(e["size"], 3, 1);
			}
			if (e["points"] is JArray pa)
			{
				c.Points = pa.Select(t => F(t, 3)).ToList();
			}
			if (e["like"] is JArray)
			{
				c.Like = F(e["like"], 3);
			}
			r.Add(c);
		}
		return r;
	}

	private static JArray A(IEnumerable<float> v, int digits = 4) => new JArray(v.Select(x => Math.Round(x, digits)).ToArray());

	public static void Save(string path, string key, IEnumerable<ColEditEntry> entries)
	{
		JArray ea = new JArray();
		foreach (ColEditEntry c in entries)
		{
			JObject e = new JObject { ["name"] = c.Name, ["level"] = c.Level, ["kind"] = c.Kind, ["active"] = c.Active };
			if (c.Kind == "verts")
			{
				e["moves"] = new JArray(c.From.Select((f, i) => new JObject { ["from"] = A(f, 5), ["to"] = A(c.To[i], 5) }).ToArray());
			}
			else if (c.Kind == "delete")
			{
				e["tris"] = new JArray(c.Tris.Select(t => (JToken)A(t, 5)).ToArray());
			}
			else if (c.Kind == "box")
			{
				e["center"] = A(c.Center);
				e["size"] = A(c.Size);
				e["yaw"] = Math.Round(c.Yaw, 3);
			}
			else if (c.Kind == "quad")
			{
				e["points"] = new JArray(c.Points.Select(t => (JToken)A(t)).ToArray());
				e["thickness"] = Math.Round(c.Thickness, 4);
			}
			if (c.Like != null && (c.Kind == "box" || c.Kind == "quad"))
			{
				e["like"] = A(c.Like);
			}
			ea.Add(e);
		}
		JObject o = new JObject
		{
			["_comment"] = "Collision edits made in TLOUSceneEditor (Collision edit mode): verts = collision vertices moved (by WORLD POSITION, from -> to), delete = triangles removed, box / quad = solid shapes added. Applied by tools/maps/coll_edit.py (level_edit.py apply) to the level's -phys.pak after the geometry edits. Do not hand-edit.",
			["key"] = key,
			["version"] = 1,
			["edits"] = ea
		};
		Directory.CreateDirectory(Path.GetDirectoryName(path)!);
		File.WriteAllText(path, o.ToString(Newtonsoft.Json.Formatting.Indented));
	}
}
