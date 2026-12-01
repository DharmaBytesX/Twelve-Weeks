using System.Collections.Generic;
using System.IO;

namespace TLOUSceneEditor.Core;

public static class PropertyCatalog
{
	private static bool _warnedMissing;

	public static List<SpawnerProperty> GetPropertiesFor(T2RProcessTypes processType)
	{
		List<SpawnerProperty> list = new List<SpawnerProperty>();
		string text = Path.Combine(AppPaths.ResourcesDirectory, "properties", "t2r");
		if (!Directory.Exists(text))
		{
			if (!_warnedMissing)
			{
				_warnedMissing = true;
				Log.Warn("Property catalogs not found at " + text + " - the add-property list will be empty.");
			}
			return list;
		}
		string path = Path.Combine(text, processType.ToString() + ".txt");
		if (!File.Exists(path))
		{
			path = Path.Combine(text, "None.txt");
			if (!File.Exists(path))
			{
				return list;
			}
		}
		HashSet<string> hashSet = new HashSet<string>();
		string[] array = File.ReadAllLines(path);
		for (int i = 0; i < array.Length; i++)
		{
			string[] array2 = array[i].Split(':', 3);
			if (array2.Length >= 3)
			{
				string text2 = array2[0].Trim();
				if (text2.Length != 0 && hashSet.Add(text2))
				{
					list.Add(new SpawnerProperty
					{
						PropertyName = text2,
						DataType = array2[1].Trim(),
						DataValue = array2[2].Trim()
					});
				}
			}
		}
		return list;
	}
}
