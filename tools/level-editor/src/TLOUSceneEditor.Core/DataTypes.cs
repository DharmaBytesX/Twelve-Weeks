using System.Collections.Generic;
using System.Linq;

namespace TLOUSceneEditor.Core;

public static class DataTypes
{
	public static readonly Dictionary<int, string> Table = new Dictionary<int, string>
	{
		{ 1, "Int32" },
		{ 4, "Float" },
		{ 5, "String" },
		{ 6, "Array" },
		{ 7, "Vector3_7" },
		{ 8, "Vector3_8" },
		{ 9, "Vector3_9" },
		{ 13, "StringId64" }
	};

	public static int IdFor(string dataTypeName)
	{
		return Table.FirstOrDefault<KeyValuePair<int, string>>((KeyValuePair<int, string> x) => x.Value == dataTypeName).Key;
	}
}
