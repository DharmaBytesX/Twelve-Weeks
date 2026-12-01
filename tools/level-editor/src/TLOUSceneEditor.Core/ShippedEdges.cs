using System;
using System.Collections.Generic;
using System.IO;
using System.Numerics;
using Newtonsoft.Json.Linq;

namespace TLOUSceneEditor.Core;

/// <summary>
/// The climb edges the GAME gets for a map, not just the stock level pak's FEATURE_DB: tools/maps/data/&lt;key&gt;-pak.json "featuredb" (the merge the build writes into
/// the in-game level pak: stock + rails / windows + box pile + ventilation ledges ...). Every edge is tagged with its source (CoverEdge.Src) by index range:
/// below `_rail_vault_base` (default 1188) = stock, then the rail / window pieces, then the p1-*-pile-edges.json records, then the p1-*-ledge-edges.json records
/// (the counts come from those two files). Edges the user draws in the editor live in &lt;key&gt;-user-edges.json (same record layout as the ledge file, prev / next
/// relative to the file) and are appended with Src = 4 unless the build already merged an identical edge.
/// </summary>
public static class ShippedEdges
{
	public const int DefaultBase = 1188;

	public static string DataDir(string repo) => Path.Combine(repo, "tools", "maps", "data");

	public static string UserFile(string repo, string key) => Path.Combine(DataDir(repo), key + "-user-edges.json");

	public static string PakJson(string repo, string key) => Path.Combine(DataDir(repo), key + "-pak.json");

	private static Vector3 V(JToken? t) => t is JArray a && a.Count >= 3 ? new Vector3((float)a[0], (float)a[1], (float)a[2]) : Vector3.Zero;

	private static ushort U(JToken? t) => t == null ? ushort.MaxValue : (ushort)(int)t;

	public static CoverEdge ReadEdge(JToken j, int shift, byte src)
	{
		JArray f = j["f"] as JArray ?? new JArray(0, 0, 0, 0);
		ushort prev = U(j["prev"]), next = U(j["next"]);
		return new CoverEdge
		{
			P0 = V(j["p0"]), P1 = V(j["p1"]), NUp = V(j["nup"]), NFace = V(j["nf"]),
			Flags0 = (byte)(int)f[0], Flags1 = (byte)(int)f[1], Flags2 = (byte)(int)f[2], Flags3 = (byte)(int)f[3],
			PrevIndex = prev == ushort.MaxValue ? prev : (ushort)(prev + shift),
			NextIndex = next == ushort.MaxValue ? next : (ushort)(next + shift),
			Src = src
		};
	}

	public static JObject WriteEdge(CoverEdge e, int shift, string? name)
	{
		JObject o = new JObject
		{
			["p0"] = new JArray(Math.Round(e.P0.X, 3), Math.Round(e.P0.Y, 3), Math.Round(e.P0.Z, 3)),
			["p1"] = new JArray(Math.Round(e.P1.X, 3), Math.Round(e.P1.Y, 3), Math.Round(e.P1.Z, 3)),
			["nup"] = new JArray(Math.Round(e.NUp.X, 3), Math.Round(e.NUp.Y, 3), Math.Round(e.NUp.Z, 3)),
			["nf"] = new JArray(Math.Round(e.NFace.X, 4), Math.Round(e.NFace.Y, 4), Math.Round(e.NFace.Z, 4)),
			["f"] = new JArray((int)e.Flags0, (int)e.Flags1, (int)e.Flags2, (int)e.Flags3),
			["prev"] = e.PrevIndex == ushort.MaxValue ? 65535 : e.PrevIndex - shift,
			["next"] = e.NextIndex == ushort.MaxValue ? 65535 : e.NextIndex - shift
		};
		if (name != null)
		{
			o["name"] = name;
		}
		return o;
	}

	private static int CountIn(string path)
	{
		try
		{
			return File.Exists(path) && JObject.Parse(File.ReadAllText(path))["edges"] is JArray a ? a.Count : 0;
		}
		catch
		{
			return 0;
		}
	}

	/// <summary>Loads the merged build set + the user's file. Null when the map has no featuredb json (keep whatever the level paks gave).</summary>
	public static FeatureDbInfo? Load(string repo, string userRepo, string key, out string note)
	{
		note = "";
		string pj = PakJson(repo, key);
		FeatureDbInfo db = new FeatureDbInfo();
		bool have = false;
		if (File.Exists(pj))
		{
			JObject d = JObject.Parse(File.ReadAllText(pj));
			if (d["featuredb"] is JObject fd)
			{
				have = true;
				JArray edges = fd["edges"] as JArray ?? new JArray();
				int total = edges.Count;
				// p1_rail_vault.py appends the user file last and records its count: those load from the user file below (green, editable)
				int merged = d["_user_edges"] != null ? (int)d["_user_edges"]! : 0;
				total = Math.Max(0, total - merged);
				int ledge = CountIn(Path.Combine(DataDir(repo), key + "-ledge-edges.json"));
				int pile = CountIn(Path.Combine(DataDir(repo), key + "-pile-edges.json"));
				int bas = d["_rail_vault_base"] != null ? (int)d["_rail_vault_base"]! : DefaultBase;
				bas = Math.Min(bas, total);
				int pileStart = Math.Max(bas, total - ledge - pile), ledgeStart = Math.Max(pileStart, total - ledge);
				for (int i = 0; i < total; i++)
				{
					byte src = (byte)(i < bas ? 0 : i < pileStart ? 1 : i < ledgeStart ? 2 : 3);
					db.Edges.Add(ReadEdge(edges[i], 0, src));
				}
				foreach (JToken p in fd["posts"] as JArray ?? new JArray())
				{
					db.Posts.Add(new CoverPost { P0 = V(p["p0"]), P1 = V(p["p1"]), N0 = V(p["n0"]), N1 = V(p["n1"]), Flags = (ushort)(int)(p["f"] ?? 0) });
				}
				foreach (JToken o in fd["outlines"] as JArray ?? new JArray())
				{
					db.Outlines.Add(new CoverOutline { P0 = V(o["p0"]), P1 = V(o["p1"]), N = V(o["n"]), Type = (ushort)(int)(o["t"] ?? 9) });
				}
				note = $"{total} edges from {Path.GetFileName(pj)} (stock {bas}, rails/windows {pileStart - bas}, pile {ledgeStart - pileStart}, ledges {total - ledgeStart})";
			}
		}
		string uf = UserFile(userRepo, key);
		if (File.Exists(uf))
		{
			have = true;
			int added = 0, dup = 0;
			JArray ue = JObject.Parse(File.ReadAllText(uf))["edges"] as JArray ?? new JArray();
			int first = db.Edges.Count;
			// the whole file is skipped when the build already merged every one of its edges (identical endpoints)
			for (int i = 0; i < ue.Count; i++)
			{
				CoverEdge e = ReadEdge(ue[i], first, 4);
				bool exists = false;
				foreach (CoverEdge o in db.Edges)
				{
					if (o.Src != 4 && (o.P0 - e.P0).LengthSquared() < 1e-6f && (o.P1 - e.P1).LengthSquared() < 1e-6f)
					{
						exists = true;
						break;
					}
				}
				if (exists)
				{
					dup++;
				}
				db.Edges.Add(e);
				added++;
			}
			if (dup > 0 && dup == ue.Count)
			{
				db.Edges.RemoveRange(first, db.Edges.Count - first);   // the whole file is already inside the merged set
				added = 0;
			}
			note += $"{(note.Length > 0 ? "; " : "")}{added} user edge(s) from {Path.GetFileName(uf)}{(dup > 0 ? $" ({dup} already merged by the build)" : "")}";
		}
		return have ? db : null;
	}

	/// <summary>Writes the user's (Src = 4) edges; no file is created when there are none (an existing one is emptied).</summary>
	public static string? SaveUser(string repo, string key, FeatureDbInfo? db)
	{
		string uf = UserFile(repo, key);
		List<CoverEdge> mine = new List<CoverEdge>();
		List<int> map = new List<int>();
		if (db != null)
		{
			for (int i = 0; i < db.Edges.Count; i++)
			{
				if (db.Edges[i].Src == 4)
				{
					map.Add(i);
					mine.Add(db.Edges[i]);
				}
			}
		}
		if (mine.Count == 0 && !File.Exists(uf))
		{
			return null;
		}
		// links to indices outside the user edges (should not exist) are cut; inside ones are made relative to the file
		JArray arr = new JArray();
		for (int k = 0; k < mine.Count; k++)
		{
			CoverEdge e = mine[k];
			CoverEdge c = e.Clone();
			c.PrevIndex = map.IndexOf(e.PrevIndex) is int p && p >= 0 ? (ushort)p : ushort.MaxValue;
			c.NextIndex = map.IndexOf(e.NextIndex) is int n && n >= 0 ? (ushort)n : ushort.MaxValue;
			arr.Add(WriteEdge(c, 0, "user"));
		}
		JObject root = new JObject
		{
			["_note"] = "TLOUSceneEditor climb edge tool (Alt+click): edges drawn by the user; same record layout as p1-*-ledge-edges.json (prev / next relative to this file; p1_rail_vault.py-style merge appends them after the ledge edges).",
			["edges"] = arr
		};
		Directory.CreateDirectory(Path.GetDirectoryName(uf)!);
		File.WriteAllText(uf, root.ToString(Newtonsoft.Json.Formatting.Indented));
		return uf;
	}
}
