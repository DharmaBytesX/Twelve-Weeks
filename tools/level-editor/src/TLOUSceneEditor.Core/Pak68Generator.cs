using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace TLOUSceneEditor.Core;

public static class Pak68Generator
{
	public static void Generate(string packagePath, List<Spawner> spawnerList)
	{
		string fileNameWithoutExtension = Path.GetFileNameWithoutExtension(packagePath);
		string text;
		if (!fileNameWithoutExtension.EndsWith("-ingame", StringComparison.OrdinalIgnoreCase))
		{
			text = fileNameWithoutExtension;
		}
		else
		{
			string text2 = fileNameWithoutExtension;
			int length = "-ingame".Length;
			text = text2.Substring(0, text2.Length - length);
		}
		string text3 = text;
		List<string> source = new List<string>
		{
			"level-name " + text3,
			"level-id " + text3,
			"package " + fileNameWithoutExtension
		};
		List<string> list = new List<string>();
		List<string> list2 = new List<string>();
		foreach (Spawner spawner in spawnerList)
		{
			if (string.IsNullOrEmpty(spawner.ArtGroup) || LevelPrefabs.IsArt(spawner.ArtGroup))
			{
				continue;
			}
			if (spawner.ArtGroup.StartsWith('=') && spawner.ArtGroup.EndsWith('='))
			{
				list2.Add("symbol " + spawner.ArtGroup);
				List<string> list3 = LookDictionaries.SearchLookMap(spawner.ArtGroup);
				if (list3 != null)
				{
					foreach (string item in list3)
					{
						AddLookDependencies(item, list, list2);
					}
				}
			}
			else
			{
				AddLookDependencies(spawner.ArtGroup, list, list2);
			}
			foreach (SpawnerProperty spawnerProperty in spawner.SpawnerProperties)
			{
				if (spawnerProperty.PropertyName == "state-script" && spawnerProperty.DataValue.Length > 0)
				{
					list2.Add("symbol " + spawnerProperty.DataValue);
				}
			}
		}
		source = (from line in source.Distinct()
			orderby line
			select line).ToList();
		list2 = (from line in list2.Distinct()
			orderby line
			select line).ToList();
		list = (from line in list.Distinct()
			orderby line
			select line).ToList();
		List<string> contents = source.Concat(list).Concat(list2).ToList();
		string path = Path.Combine(Path.GetDirectoryName(packagePath) ?? ".", fileNameWithoutExtension + ".txt");
		File.WriteAllLines(path, contents);
		Log.Info("Companion file written: " + Path.GetFileName(path));
	}

	private static void AddLookDependencies(string look, List<string> actors, List<string> symbols)
	{
		List<string> lookParts = LookDictionaries.GetLookParts(look);
		List<string> lookKits = LookDictionaries.GetLookKits(look);
		List<string> lookDependents = LookDictionaries.GetLookDependents(look);
		if (lookParts != null)
		{
			foreach (string item in lookParts)
			{
				if (!string.IsNullOrEmpty(item))
				{
					AddActorOrOwningKit(item, lookKits, actors);
				}
			}
			symbols.Add("symbol " + look);
		}
		else
		{
			actors.Add("actor " + look);
		}
		if (lookKits != null)
		{
			foreach (string item2 in lookKits)
			{
				if (!string.IsNullOrEmpty(item2))
				{
					actors.Add("actor " + item2);
				}
			}
		}
		if (lookDependents == null)
		{
			return;
		}
		foreach (string item3 in lookDependents)
		{
			if (!string.IsNullOrEmpty(item3))
			{
				AddActorOrOwningKit(item3, lookKits, actors);
			}
		}
	}

	private static void AddActorOrOwningKit(string actorName, List<string>? kits, List<string> actors)
	{
		if (kits != null)
		{
			foreach (string kit in kits)
			{
				if (LookDictionaries.GetInternalNamesFromPackage(kit).Contains(actorName))
				{
					actors.Add("actor " + kit);
					return;
				}
			}
		}
		actors.Add("actor " + actorName);
	}
}
