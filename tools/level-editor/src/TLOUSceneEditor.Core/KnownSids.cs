using System;
using System.Collections.Generic;

namespace TLOUSceneEditor.Core;

public static class KnownSids
{
	private static readonly Dictionary<ulong, string> _map = Build();

	private static Dictionary<ulong, string> Build()
	{
		Dictionary<ulong, string> dictionary = new Dictionary<ulong, string>();
		T2RProcessTypes[] values = Enum.GetValues<T2RProcessTypes>();
		for (int i = 0; i < values.Length; i++)
		{
			T2RProcessTypes t2RProcessTypes = values[i];
			if (t2RProcessTypes != T2RProcessTypes.None)
			{
				dictionary[SidHash.Sid(t2RProcessTypes.ToString())] = t2RProcessTypes.ToString();
			}
		}
		string[] array = new string[3] { "NavMeshBlocker", "PerchPointsData", "MoveModData" };
		foreach (string text in array)
		{
			dictionary[SidHash.Sid(text)] = text;
		}
		return dictionary;
	}

	public static string Resolve(ulong sid)
	{
		if (sid == 0L)
		{
			return "";
		}
		string text = SidbaseManager.LookupSid(sid);
		if (!text.StartsWith('#'))
		{
			return text;
		}
		if (!_map.TryGetValue(sid, out string value))
		{
			return text;
		}
		return value;
	}
}
