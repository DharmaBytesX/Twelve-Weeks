using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Text.RegularExpressions;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using TLOUSceneEditor.Core;
using TLOUSceneEditor.Viewport;

namespace TLOUSceneEditor.Unity;

/// <summary>Moving / removing baked level objects: the prop group (a car = body + interior + undercarriage + wheels, plus
/// what hangs on it), and the level_edit.py edits that move its render records AND its collision triangles in place.
/// Edits go to tools/maps/&lt;map&gt;-editor-edits.json ("pending edits"); the lead applies them with
/// python tools/maps/level_edit.py apply &lt;map&gt; --editor   (then verify &lt;map&gt; --editor).</summary>
public static class BakedMove
{
	/// <summary>Asset name of a level object without path, extension and "-N" instance suffix.</summary>
	public static string AssetName(MapItem it)
	{
		string n = it.BaseName.Length > 0 ? it.BaseName : it.Name;
		n = n.Split('/', '\\', '|').Last();
		n = Regex.Replace(n, "\\.ma$", "", RegexOptions.IgnoreCase);
		return Regex.Replace(n, "-\\d+$", "");
	}

	/// <summary>"military-truck-modern-cab" -> "military-truck" (the parts of one prop share it).</summary>
	public static string Family(MapItem it)
	{
		string[] w = AssetName(it).Split('-');
		return w.Length >= 2 ? w[0] + "-" + w[1] : w[0];
	}

	private static readonly Regex NeverPart = new Regex("ivy|weed|grass|foliage|leaves|vine|moss|decal|tfrag|merge", RegexOptions.IgnoreCase);

	private static readonly Regex Wheel = new Regex("wheel|tire|tyre", RegexOptions.IgnoreCase);

	private static bool Movable(MapItem it, MapItem anchor)
	{
		Vector3 sz = it.Size;
		return it.RecordOffset >= 0 && string.Equals(it.Source, anchor.Source, StringComparison.OrdinalIgnoreCase) && sz.X <= 15f && sz.Y <= 15f && sz.Z <= 15f;
	}

	/// <summary>Parts (same family, touching the group's box, plus wheels inside it) and dressing (anything else lying completely
	/// inside the group's box: ivy, a case on the truck bed). Parts select the collision; both move as render. Same as
	/// tools/maps/level_edit.py prop_group / prop_dressing.</summary>
	public static (List<MapItem> Parts, List<MapItem> Dressing) Group(IReadOnlyList<MapItem> items, MapItem anchor)
	{
		List<MapItem> parts = new List<MapItem> { anchor };
		if (anchor.RecordOffset < 0)
		{
			return (parts, new List<MapItem>());
		}
		string fam = Family(anchor);
		Vector3 lo = anchor.BoundsMin;
		Vector3 hi = anchor.BoundsMax;
		const float grow = 0.3f;
		bool changed = true;
		while (changed)
		{
			changed = false;
			foreach (MapItem it in items)
			{
				if (parts.Contains(it) || !Movable(it, anchor) || NeverPart.IsMatch(it.Name))
				{
					continue;
				}
				bool touch = it.BoundsMax.X >= lo.X - grow && it.BoundsMax.Y >= lo.Y - grow && it.BoundsMax.Z >= lo.Z - grow
					&& it.BoundsMin.X <= hi.X + grow && it.BoundsMin.Y <= hi.Y + grow && it.BoundsMin.Z <= hi.Z + grow;
				bool inside = it.BoundsMin.X >= lo.X - grow && it.BoundsMin.Y >= lo.Y - grow && it.BoundsMin.Z >= lo.Z - grow
					&& it.BoundsMax.X <= hi.X + grow && it.BoundsMax.Y <= hi.Y + grow && it.BoundsMax.Z <= hi.Z + grow;
				if ((touch && string.Equals(Family(it), fam, StringComparison.OrdinalIgnoreCase)) || (inside && Wheel.IsMatch(it.Name)))
				{
					parts.Add(it);
					lo = Vector3.Min(lo, it.BoundsMin);
					hi = Vector3.Max(hi, it.BoundsMax);
					changed = true;
				}
			}
		}
		const float g2 = 0.15f;
		List<MapItem> dressing = items.Where(it => !parts.Contains(it) && Movable(it, anchor)
			&& it.BoundsMin.X >= lo.X - g2 && it.BoundsMin.Y >= lo.Y - g2 && it.BoundsMin.Z >= lo.Z - g2
			&& it.BoundsMax.X <= hi.X + g2 && it.BoundsMax.Y <= hi.Y + g2 && it.BoundsMax.Z <= hi.Z + g2).ToList();
		return (parts, dressing);
	}

	public static (Vector3 Min, Vector3 Max) Bounds(IEnumerable<MapItem> items)
	{
		Vector3 lo = new Vector3(float.MaxValue);
		Vector3 hi = new Vector3(float.MinValue);
		foreach (MapItem it in items)
		{
			lo = Vector3.Min(lo, it.BoundsMin);
			hi = Vector3.Max(hi, it.BoundsMax);
		}
		return (lo, hi);
	}

	/// <summary>World matrix change of a pending move: rotate by yaw about the anchor's position, then move (row vectors;
	/// level_edit.py "transform": x' = x c + z s, z' = -x s + z c, then + delta).</summary>
	public static Matrix4x4 Delta(MapItem anchor, Vector3 move, float yawDeg)
	{
		Vector3 pivot = anchor.Transform.Translation;
		return Matrix4x4.CreateTranslation(-pivot) * Matrix4x4.CreateRotationY(yawDeg * MathF.PI / 180f) * Matrix4x4.CreateTranslation(pivot + move);
	}

	public static void Preview(ViewportHost vp, IEnumerable<MapItem> group, Matrix4x4 delta)
	{
		foreach (MapItem it in group)
		{
			vp.PreviewMapItemTransform(it, it.Transform * delta);
		}
	}

	private static float[] Arr(Vector3 v) => new[] { MathF.Round(v.X, 4), MathF.Round(v.Y, 4), MathF.Round(v.Z, 4) };

	private static string Off(MapItem it) => "0x" + it.RecordOffset.ToString("x");

	/// <summary>level_edit.py entries for a move / yaw (or a remove) of the group. Every entry carries "editor" metadata
	/// (anchor record, move, yaw) so the editor can find and replace it, and show it again after a restart.</summary>
	public static List<JObject> BuildEdits(MapItem anchor, List<MapItem> parts, List<MapItem> dressing, Vector3 move, float yawDeg, bool remove)
	{
		string level = Path.GetFileNameWithoutExtension(anchor.Source);
		var (lo, hi) = Bounds(parts.Concat(dressing));
		JObject meta = new JObject
		{
			["anchor"] = Off(anchor),
			["asset"] = AssetName(anchor),
			["move"] = new JArray(Arr(move)),
			["yaw"] = MathF.Round(yawDeg, 3),
			["remove"] = remove
		};
		JArray render = new JArray(parts.Concat(dressing).Select(Off));
		JArray obb = new JArray(parts.Select(Off));
		List<JObject> list = new List<JObject>();
		JObject main = new JObject
		{
			["name"] = $"editor {(remove ? "remove" : "move")} {AssetName(anchor)} {Off(anchor)}",
			["level"] = level,
			["box"] = new JArray(Arr(lo - new Vector3(3f)).Concat(Arr(hi + new Vector3(3f)))),
			["action"] = remove ? "remove" : "transform",
			["render"] = new JObject { ["offsets"] = render },
			["collision"] = new JObject { ["obb_of"] = obb, ["margin"] = 0.1 },
			["editor"] = meta
		};
		if (!remove)
		{
			Vector3 p = anchor.Transform.Translation;
			main["angle"] = MathF.Round(yawDeg, 3);
			main["pivot"] = new JArray(Arr(p));
			main["delta"] = new JArray(Arr(move));
		}
		list.Add(main);
		// the level's merged shadow-caster mesh holds a copy of the prop: cut it where the prop stood (else its shadow stays behind)
		list.Add(new JObject
		{
			["name"] = $"editor shadow proxy of {AssetName(anchor)} {Off(anchor)}",
			["level"] = level,
			["box"] = new JArray(Arr(lo - new Vector3(0.05f)).Concat(Arr(hi + new Vector3(0.05f)))),
			["action"] = "remove",
			["render"] = new JObject { ["world"] = true, ["cut_name"] = "tfrag-merge-shadows" },
			["collision"] = false,
			["editor"] = (JObject)meta.DeepClone()
		});
		return list;
	}

	// ------------------------------------------------------------------ pending edits file

	public static string? MapKeyFor(string levelStem, string? ingameStem)
	{
		string? root = CollisionCache.RepoRoot;
		if (root == null)
		{
			return null;
		}
		string spec = Path.Combine(root, "tools", "maps", "sp_maps.json");
		if (!File.Exists(spec))
		{
			return null;
		}
		try
		{
			JArray maps = (JArray)JObject.Parse(File.ReadAllText(spec))["maps"]!;
			string? pak = ingameStem != null ? Regex.Replace(ingameStem, "-ingame$", "", RegexOptions.IgnoreCase) : null;
			JToken? hit = pak != null ? maps.FirstOrDefault(m => string.Equals((string?)m["pak"], pak, StringComparison.OrdinalIgnoreCase)) : null;
			hit ??= maps.FirstOrDefault(m => m["levels"] is JArray lv && lv.Any(x => string.Equals((string?)x, levelStem, StringComparison.OrdinalIgnoreCase))
				&& (pak == null || ((JArray)m["levels"]!).Any(x => string.Equals((string?)x, pak, StringComparison.OrdinalIgnoreCase))));
			hit ??= maps.FirstOrDefault(m => m["levels"] is JArray lv && lv.Any(x => string.Equals((string?)x, levelStem, StringComparison.OrdinalIgnoreCase)));
			return (string?)hit?["key"];
		}
		catch (Exception ex)
		{
			Log.Warn("sp_maps.json could not be read: " + ex.Message);
			return null;
		}
	}

	public static string? PendingPath(string key)
	{
		string? root = CollisionCache.RepoRoot;
		return root == null ? null : Path.Combine(root, "tools", "maps", key + "-editor-edits.json");
	}

	public static JObject LoadPending(string key)
	{
		string? p = PendingPath(key);
		if (p != null && File.Exists(p))
		{
			try
			{
				return JObject.Parse(File.ReadAllText(p));
			}
			catch (Exception ex)
			{
				Log.Warn($"{Path.GetFileName(p)} could not be read ({ex.Message}); it is left alone.");
				throw;
			}
		}
		return new JObject
		{
			["_doc"] = "Baked level-object edits written by the Scene Editor (move / yaw / remove of render records + collision triangles in place). "
				+ "Apply: python tools/maps/level_edit.py apply " + key + " --editor   then: verify " + key + " --editor. "
				+ "Merged with the map's sp_maps.json edits; copy entries into sp_maps.json to ship them.",
			["map"] = key,
			["edits"] = new JArray()
		};
	}

	/// <summary>Replaces the entries of this anchor (level + record) with `edits` (none = revert). Returns the file path.</summary>
	public static string? WritePending(string key, MapItem anchor, List<JObject> edits)
	{
		string? path = PendingPath(key);
		if (path == null)
		{
			return null;
		}
		JObject doc = LoadPending(key);
		JArray arr = (JArray?)doc["edits"] ?? new JArray();
		string level = Path.GetFileNameWithoutExtension(anchor.Source);
		string off = Off(anchor);
		foreach (JToken t in arr.Where(t => string.Equals((string?)t["level"], level, StringComparison.OrdinalIgnoreCase) && (string?)t["editor"]?["anchor"] == off).ToList())
		{
			t.Remove();
		}
		foreach (JObject e in edits)
		{
			arr.Add(e);
		}
		doc["edits"] = arr;
		string tmp = path + ".tmp";
		File.WriteAllText(tmp, doc.ToString(Formatting.Indented));
		File.Move(tmp, path, overwrite: true);
		return path;
	}

	/// <summary>(level stem, anchor record offset, move, yaw, remove) of every pending entry of a map.</summary>
	public static List<(string Level, long Anchor, Vector3 Move, float Yaw, bool Remove)> PendingEntries(string key)
	{
		List<(string, long, Vector3, float, bool)> list = new List<(string, long, Vector3, float, bool)>();
		JObject doc;
		try
		{
			doc = LoadPending(key);
		}
		catch
		{
			return list;
		}
		foreach (JToken t in (JArray?)doc["edits"] ?? new JArray())
		{
			JToken? m = t["editor"];
			if (m == null || ((string?)t["name"] ?? "").StartsWith("editor shadow", StringComparison.Ordinal))
			{
				continue;
			}
			string a = (string?)m["anchor"] ?? "";
			if (!a.StartsWith("0x") || !long.TryParse(a.Substring(2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out long off))
			{
				continue;
			}
			JArray? mv = m["move"] as JArray;
			Vector3 move = mv != null && mv.Count == 3 ? new Vector3((float)mv[0], (float)mv[1], (float)mv[2]) : Vector3.Zero;
			list.Add(((string?)t["level"] ?? "", off, move, (float?)m["yaw"] ?? 0f, (bool?)m["remove"] ?? false));
		}
		return list;
	}
}
