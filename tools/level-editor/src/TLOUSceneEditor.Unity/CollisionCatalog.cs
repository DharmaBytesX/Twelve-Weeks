using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using TLOUSceneEditor.Core;
using TLOUSceneEditor.Viewport;

namespace TLOUSceneEditor.Unity;

/// <summary>One actor of re/maps/house-actors-catalog.tsv: a spawnable art group whose pak carries its own collision.</summary>
public sealed class CollisionActor
{
	public string Name = "";
	public string Category = "";
	public float SizeX;
	public float SizeY;
	public float SizeZ;
	public string Collision = "";   // "F" foreground, "B" background, "BF" both
	public string Archive = "";

	public bool GlassOnly => Name.Contains("-glass-fg", StringComparison.OrdinalIgnoreCase) || Name.EndsWith("-glass", StringComparison.OrdinalIgnoreCase) || Name.Contains("-mirrors-fg", StringComparison.OrdinalIgnoreCase);

	public override string ToString() => Name;
}

/// <summary>How a piece of level geometry can be duplicated / moved so that it still works in game.</summary>
public enum LevelObjectPath
{
	/// <summary>A catalog actor with real collision matches: duplicate = a spawner prop with that art group (option B).</summary>
	ActorWithCollision,
	/// <summary>An art group of that name exists but has no catalogued collision: a copy would be visual only.</summary>
	ArtGroupVisualOnly,
	/// <summary>No spawnable art group: only an in-place level edit (move / yaw / remove via tools/maps/level_edit.py, option A).</summary>
	LevelEditOnly
}

public static class CollisionCatalog
{
	private static List<CollisionActor>? _actors;

	private static Dictionary<string, CollisionActor>? _byName;

	public static string? LoadedFrom { get; private set; }

	public static IReadOnlyList<CollisionActor> Actors
	{
		get
		{
			EnsureLoaded();
			return _actors!;
		}
	}

	private static void EnsureLoaded()
	{
		if (_actors != null)
		{
			return;
		}
		_actors = new List<CollisionActor>();
		_byName = new Dictionary<string, CollisionActor>(StringComparer.OrdinalIgnoreCase);
		string? path = FindCatalog();
		if (path == null)
		{
			Log.Warn("Collision catalog (house-actors-catalog.tsv) not found: level objects cannot be matched to collision actors.");
			return;
		}
		try
		{
			foreach (string line in File.ReadLines(path).Skip(1))
			{
				string[] c = line.Split('\t');
				if (c.Length < 6 || c[0].Length == 0)
				{
					continue;
				}
				CollisionActor a = new CollisionActor
				{
					Name = c[0].Trim(),
					Category = c[1].Trim(),
					SizeX = Parse(c[2]),
					SizeY = Parse(c[3]),
					SizeZ = Parse(c[4]),
					Collision = c[5].Trim(),
					Archive = c.Length > 7 ? c[7].Trim() : ""
				};
				_actors.Add(a);
				_byName.TryAdd(a.Name, a);
			}
			LoadedFrom = path;
			Log.Info($"Collision catalog: {_actors.Count} actors with collision ({path}).");
		}
		catch (Exception ex)
		{
			Log.Warn("Collision catalog could not be read: " + ex.Message);
		}
	}

	private static float Parse(string s)
	{
		float.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out float v);
		return v;
	}

	private static string? FindCatalog()
	{
		string local = Path.Combine(AppPaths.BaseDirectory, "resources", "house-actors-catalog.tsv");
		if (File.Exists(local))
		{
			return local;
		}
		DirectoryInfo? d = new DirectoryInfo(AppPaths.BaseDirectory);
		for (int i = 0; i < 8 && d != null; i++, d = d.Parent)
		{
			string p = Path.Combine(d.FullName, "re", "maps", "house-actors-catalog.tsv");
			if (File.Exists(p))
			{
				return p;
			}
		}
		return null;
	}

	public static CollisionActor? Find(string name)
	{
		EnsureLoaded();
		return _byName!.TryGetValue(name, out var a) ? a : null;
	}

	/// <summary>Best collision actor for a level asset name: exact, else the longest catalog name the asset starts with
	/// (truck-delivery-b-body -> truck-delivery-b), never a glass / mirror-only actor.</summary>
	public static CollisionActor? MatchLevelAsset(string asset)
	{
		EnsureLoaded();
		if (string.IsNullOrEmpty(asset))
		{
			return null;
		}
		string a = System.Text.RegularExpressions.Regex.Replace(asset, "-\\d+$", "");
		if (_byName!.TryGetValue(a, out var exact) && !exact.GlassOnly)
		{
			return exact;
		}
		CollisionActor? best = null;
		foreach (CollisionActor c in _actors!)
		{
			if (c.GlassOnly || c.Name.Length < 6)
			{
				continue;
			}
			if (a.StartsWith(c.Name + "-", StringComparison.OrdinalIgnoreCase) && (best == null || c.Name.Length > best.Name.Length))
			{
				best = c;
			}
		}
		return best;
	}

	private static HashSet<string>? _artGroups;

	public static bool IsKnownArtGroup(string name)
	{
		if (_artGroups == null)
		{
			try
			{
				_artGroups = new HashSet<string>(LookDictionaries.GetAllKnownArtGroups(), StringComparer.OrdinalIgnoreCase);
			}
			catch
			{
				_artGroups = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
			}
		}
		return _artGroups.Contains(name);
	}

	public static (LevelObjectPath Path, CollisionActor? Actor, string Explanation) Classify(MapItem item)
	{
		CollisionActor? actor = MatchLevelAsset(item.BaseName);
		if (actor != null)
		{
			return (LevelObjectPath.ActorWithCollision, actor, $"Spawnable actor '{actor.Name}' carries its own collision ({DescribeCollision(actor.Collision)}, {actor.SizeX:0.##} x {actor.SizeY:0.##} x {actor.SizeZ:0.##} m). Duplicate makes a prop with this art group: solid in game, and its vault / cover data comes from the actor.");
		}
		string bare = System.Text.RegularExpressions.Regex.Replace(item.BaseName, "-\\d+$", "");
		if (IsKnownArtGroup(bare))
		{
			return (LevelObjectPath.ArtGroupVisualOnly, null, $"Art group '{bare}' exists but has no catalogued collision: a copy would be VISUAL ONLY (players walk through it, no vault / cover).");
		}
		return (LevelObjectPath.LevelEditOnly, null, "Baked level geometry. Its collision is part of the level's -phys.pak triangle soup (no per-object body) and its climb / cover edges are in the level's FEATURE_DB. It cannot be spawned as a prop. It can be moved / yaw-rotated / removed in place only by tools/maps/level_edit.py (render matrix + the collision triangles inside its box, obb_of).");
	}

	private static string DescribeCollision(string c)
	{
		bool f = c.Contains('F');
		bool b = c.Contains('B');
		return f && b ? "foreground + background" : f ? "foreground" : b ? "background" : c;
	}
}
