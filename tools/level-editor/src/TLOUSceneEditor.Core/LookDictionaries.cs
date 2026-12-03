using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Newtonsoft.Json;

namespace TLOUSceneEditor.Core;

public static class LookDictionaries
{
	private static Dictionary<string, Dictionary<string, List<string>>>? _look2Map;

	private static List<ActorPackageInfo>? _actorPackages;

	public static bool Look2MapAvailable => _look2Map != null;

	public static bool ActorDictAvailable => _actorPackages != null;

	public static bool InitLook2Map(string mapPath)
	{
		try
		{
			if (!File.Exists(mapPath))
			{
				Log.Warn("Look2 map not found - spawners will use placeholder markers.");
				return false;
			}
			_look2Map = JsonConvert.DeserializeObject<Dictionary<string, Dictionary<string, List<string>>>>(File.ReadAllText(mapPath));
			Log.Info($"Look2 map loaded: {_look2Map?.Count ?? 0} looks.");
			return _look2Map != null;
		}
		catch (Exception ex)
		{
			Log.Error("Error loading look2 map: " + ex.Message);
			_look2Map = null;
			return false;
		}
	}

	public static bool InitActorDict(string dictPath)
	{
		try
		{
			if (!File.Exists(dictPath))
			{
				Log.Warn("Actor dictionary not found - art group meshes cannot be resolved.");
				return false;
			}
			_actorPackages = System.Text.Json.JsonSerializer.Deserialize<List<ActorPackageInfo>>(File.ReadAllText(dictPath));
			Log.Info($"Actor dictionary loaded: {_actorPackages?.Count ?? 0} packages.");
			return _actorPackages != null;
		}
		catch (Exception ex)
		{
			Log.Error("Error loading actor dictionary: " + ex.Message);
			_actorPackages = null;
			return false;
		}
	}

	/// <summary>Models that are not in the game archives: art name -> (pak on disk, the mesh group in it).</summary>
	public static readonly System.Collections.Concurrent.ConcurrentDictionary<string, (string Pak, string Inner)> LocalArt = new(StringComparer.OrdinalIgnoreCase);

	public static string? FindPackageByArtGroup(string targetInternalName)
	{
		if (_actorPackages == null || string.IsNullOrEmpty(targetInternalName))
		{
			return null;
		}
		return _actorPackages.FirstOrDefault((ActorPackageInfo p) => p.InternalNames.Any((string name) => string.Equals(name, targetInternalName, StringComparison.OrdinalIgnoreCase)))?.PackagePath;
	}

	public static ActorPackageInfo? FindPackageInfoByPath(string packagePath)
	{
		if (_actorPackages == null || string.IsNullOrEmpty(packagePath))
		{
			return null;
		}
		return _actorPackages.FirstOrDefault((ActorPackageInfo p) => string.Equals(Path.GetFileName(p.PackagePath), packagePath, StringComparison.OrdinalIgnoreCase) || string.Equals(p.PackagePath, packagePath, StringComparison.OrdinalIgnoreCase));
	}

	public static List<string> GetInternalNamesFromPackage(string packagePath)
	{
		if (_actorPackages == null)
		{
			return new List<string>();
		}
		return _actorPackages.FirstOrDefault((ActorPackageInfo p) => string.Equals(p.PackagePath, packagePath, StringComparison.OrdinalIgnoreCase))?.InternalNames ?? new List<string>();
	}

	/// <summary>Editor-only looks (CUSTOMIZE stage: t2r-stage-wlf-male / -ser-male, Core/MenuStage.cs): name -> mesh parts. Survive a look2 map reload.</summary>
	private static readonly Dictionary<string, List<string>> _extraLooks = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);

	public static void RegisterLook(string lookName, IEnumerable<string> parts)
	{
		_extraLooks[lookName] = new List<string>(parts);
	}

	public static List<string>? GetLookParts(string lookName)
	{
		if (_extraLooks.TryGetValue(lookName, out List<string>? extra))
		{
			return new List<string>(extra);
		}
		if (_look2Map == null)
		{
			return null;
		}
		if (lookName.StartsWith('=') && lookName.EndsWith('='))
		{
			if (_look2Map.TryGetValue(lookName, out Dictionary<string, List<string>> value) && value.TryGetValue("Meshes", out var value2) && value2.Count > 0)
			{
				string key = value2[Random.Shared.Next(value2.Count)];
				if (_look2Map.TryGetValue(key, out Dictionary<string, List<string>> value3) && value3.TryGetValue("Meshes", out var value4))
				{
					return new List<string>(value4);
				}
			}
			return null;
		}
		if (_look2Map.TryGetValue(lookName, out Dictionary<string, List<string>> value5) && value5.TryGetValue("Meshes", out var value6))
		{
			return new List<string>(value6);
		}
		return null;
	}

	public static List<string>? GetLookKits(string lookName)
	{
		if (_look2Map == null)
		{
			return null;
		}
		if (_look2Map.TryGetValue(lookName, out Dictionary<string, List<string>> value) && value.TryGetValue("Kits", out var value2))
		{
			return new List<string>(value2);
		}
		return null;
	}

	public static List<string>? GetLookDependents(string lookName)
	{
		if (_look2Map == null)
		{
			return null;
		}
		if (_look2Map.TryGetValue(lookName, out Dictionary<string, List<string>> value) && value.TryGetValue("Dependents", out var value2))
		{
			return new List<string>(value2);
		}
		return null;
	}

	public static List<string> GetAllKnownArtGroups()
	{
		SortedSet<string> sortedSet = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
		if (_look2Map != null)
		{
			foreach (string key in _look2Map.Keys)
			{
				sortedSet.Add(key);
			}
		}
		if (_actorPackages != null)
		{
			foreach (ActorPackageInfo actorPackage in _actorPackages)
			{
				foreach (string internalName in actorPackage.InternalNames)
				{
					sortedSet.Add(internalName);
				}
			}
		}
		return sortedSet.ToList();
	}

	public static List<string>? SearchLookMap(string lookName)
	{
		if (_look2Map == null)
		{
			return null;
		}
		if (_look2Map.TryGetValue(lookName, out Dictionary<string, List<string>> value) && value.TryGetValue("Meshes", out var value2))
		{
			return new List<string>(value2);
		}
		return null;
	}
}
