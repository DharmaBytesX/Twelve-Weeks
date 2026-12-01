using System;
using System.Collections.Generic;
using System.Numerics;
using System.Runtime.InteropServices;

namespace TLOUSceneEditor.Core;

public static class SpawnerPresets
{
	public static Spawner SimpleObject(Vector3 position, Func<string, string> generateName)
	{
		Spawner obj = new Spawner
		{
			SpawnerName = generateName("simple-object-1"),
			ProcessType = T2RProcessTypes.SimpleObject,
			ArtGroup = "barrel-wood-hvk",
			AutoSpawn = true,
			Position = position
		};
		int num = 1;
		List<SpawnerProperty> list = new List<SpawnerProperty>(num);
		CollectionsMarshal.SetCount(list, num);
		CollectionsMarshal.AsSpan(list)[0] = new SpawnerProperty
		{
			PropertyName = "NavBlockerType",
			DataType = "Int32",
			DataValue = "1"
		};
		obj.SpawnerProperties = list;
		return obj;
	}

	public static Spawner ProcessNavBlocker(Vector3 position, Func<string, string> generateName)
	{
		Spawner obj = new Spawner
		{
			SpawnerName = generateName("nav-blocker-1"),
			ProcessType = T2RProcessTypes.ProcessNavBlocker,
			ArtGroup = "",
			AutoSpawn = true,
			Position = position
		};
		int num = 3;
		List<SpawnerProperty> list = new List<SpawnerProperty>(num);
		CollectionsMarshal.SetCount(list, num);
		Span<SpawnerProperty> span = CollectionsMarshal.AsSpan(list);
		span[0] = new SpawnerProperty
		{
			PropertyName = "size-z",
			DataType = "Float",
			DataValue = "1"
		};
		span[1] = new SpawnerProperty
		{
			PropertyName = "size-x",
			DataType = "Float",
			DataValue = "1"
		};
		span[2] = new SpawnerProperty
		{
			PropertyName = "NavBlockerType",
			DataType = "Int32",
			DataValue = "3"
		};
		obj.SpawnerProperties = list;
		return obj;
	}

	public static Spawner SsProcess(Vector3 position, Func<string, string> generateName)
	{
		Spawner obj = new Spawner
		{
			SpawnerName = generateName("ss-process-1"),
			ProcessType = T2RProcessTypes.SsProcess,
			ArtGroup = "script-icon",
			AutoSpawn = true,
			Position = position
		};
		int num = 2;
		List<SpawnerProperty> list = new List<SpawnerProperty>(num);
		CollectionsMarshal.SetCount(list, num);
		Span<SpawnerProperty> span = CollectionsMarshal.AsSpan(list);
		span[0] = new SpawnerProperty
		{
			PropertyName = "NavBlockerType",
			DataType = "Int32",
			DataValue = "1"
		};
		span[1] = new SpawnerProperty
		{
			PropertyName = "state-script",
			DataType = "String",
			DataValue = "ss-tool-dialogue-reviewer"
		};
		obj.SpawnerProperties = list;
		return obj;
	}

	public static Spawner PositionMarker(Vector3 position, Func<string, string> generateName)
	{
		Spawner obj = new Spawner
		{
			SpawnerName = generateName("pos-1"),
			ProcessType = T2RProcessTypes.None,
			ArtGroup = "",
			AutoSpawn = true,
			Position = position
		};
		int num = 1;
		List<SpawnerProperty> list = new List<SpawnerProperty>(num);
		CollectionsMarshal.SetCount(list, num);
		CollectionsMarshal.AsSpan(list)[0] = new SpawnerProperty
		{
			PropertyName = "NavBlockerType",
			DataType = "Int32",
			DataValue = "1"
		};
		obj.SpawnerProperties = list;
		return obj;
	}
}
