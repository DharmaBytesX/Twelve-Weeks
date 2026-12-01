using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Runtime.CompilerServices;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace TLOUSceneEditor.Core;

public static class SpawnerJson
{
	private class JsonSpawnerDto
	{
		public string SpawnerName = "";

		public T2RProcessTypes ProcessType;

		public string ArtGroup = "";

		public string Position = "0,0,0";

		public string Rotation = "0,0,0";

		public string Scale = "1,1,1";

		public bool AutoSpawn;

		public bool MultiSpawn;

		public List<SpawnerProperty> SpawnerProperties = new List<SpawnerProperty>();

		public string SpawnerNotes = "";

		/// <summary>Exact rotation (x,y,z,w) - optional, older files only have the euler Rotation.</summary>
		[JsonProperty(NullValueHandling = NullValueHandling.Ignore)]
		public string? RotationQuat;

		/// <summary>Parent spawner name - optional.</summary>
		[JsonProperty(NullValueHandling = NullValueHandling.Ignore)]
		public string? Parent;
	}

	/// <summary>Parent names read by the last FromJson whose parent was not in the same clipboard set.</summary>
	public static Dictionary<Spawner, string> LastParentNames { get; } = new Dictionary<Spawner, string>();

	private class RootDto
	{
		public List<JsonSpawnerDto> SPAWNER_GROUP = new List<JsonSpawnerDto>();
	}

	public static string ToJson(IEnumerable<Spawner> spawners)
	{
		return JsonConvert.SerializeObject(new RootDto
		{
			SPAWNER_GROUP = spawners.Select((Spawner s) => new JsonSpawnerDto
			{
				SpawnerName = s.SpawnerName,
				ProcessType = s.ProcessType,
				ArtGroup = s.ArtGroup,
				Position = FormatVector(s.Position),
				Rotation = FormatVector(s.RotationEuler),
				Scale = FormatVector(s.Scale),
				AutoSpawn = s.AutoSpawn,
				MultiSpawn = s.MultiSpawn,
				SpawnerProperties = s.SpawnerProperties.Select((SpawnerProperty p) => p.Clone()).ToList(),
				SpawnerNotes = s.SpawnerNotes,
				RotationQuat = s.SourceRotationQuaternion.HasValue ? FormatQuat(s.SourceRotationQuaternion.Value) : null,
				Parent = s.Parent?.SpawnerName
			}).ToList()
		}, Formatting.Indented);
	}

	public static void ExportToFile(string filePath, IEnumerable<Spawner> spawners)
	{
		File.WriteAllText(filePath, ToJson(spawners));
	}

	public static List<Spawner> ImportFromFile(string filePath)
	{
		return FromJson(File.ReadAllText(filePath));
	}

	public static List<Spawner> FromJson(string jsonText)
	{
		JObject jObject = JObject.Parse(jsonText);
		List<Spawner> list = new List<Spawner>();
		Dictionary<Spawner, string> parents = new Dictionary<Spawner, string>();
		if (!(jObject["SPAWNER_GROUP"] is JArray jArray))
		{
			return list;
		}
		foreach (JToken item in jArray)
		{
			Spawner spawner = new Spawner
			{
				SpawnerName = (item.Value<string>("SpawnerName") ?? ""),
				ProcessType = ParseProcessType(item["ProcessType"]),
				ArtGroup = (item.Value<string>("ArtGroup") ?? ""),
				Position = ParseVector(item["Position"], Vector3.Zero),
				RotationEuler = ParseVector(item["Rotation"], Vector3.Zero),
				Scale = ParseVector(item["Scale"], Vector3.One),
				AutoSpawn = (item.Value<bool?>("AutoSpawn") ?? true),
				MultiSpawn = (item.Value<bool?>("MultiSpawn") == true),
				SpawnerNotes = (item.Value<string>("SpawnerNotes") ?? "")
			};
			if (item["SpawnerProperties"] is JArray jArray2)
			{
				foreach (JToken item2 in jArray2)
				{
					spawner.SpawnerProperties.Add(new SpawnerProperty
					{
						PropertyName = (item2.Value<string>("PropertyName") ?? ""),
						DataType = (item2.Value<string>("DataType") ?? ""),
						DataValue = (item2.Value<string>("DataValue") ?? "")
					});
				}
			}
			string? q = item.Value<string>("RotationQuat");
			if (!string.IsNullOrEmpty(q))
			{
				string[] a = q.Split(',');
				if (a.Length == 4 && float.TryParse(a[0], NumberStyles.Float, CultureInfo.InvariantCulture, out float qx) && float.TryParse(a[1], NumberStyles.Float, CultureInfo.InvariantCulture, out float qy) && float.TryParse(a[2], NumberStyles.Float, CultureInfo.InvariantCulture, out float qz) && float.TryParse(a[3], NumberStyles.Float, CultureInfo.InvariantCulture, out float qw))
				{
					// RotationEuler's setter clears the quaternion: set the quaternion last
					spawner.SourceRotationQuaternion = new Quaternion(qx, qy, qz, qw);
				}
			}
			string? parent = item.Value<string>("Parent");
			if (!string.IsNullOrEmpty(parent))
			{
				parents[spawner] = parent;
			}
			list.Add(spawner);
		}
		LastParentNames.Clear();
		foreach (var kv in parents)
		{
			Spawner? inSet = list.FirstOrDefault((Spawner x) => x.SpawnerName == kv.Value);
			if (inSet != null)
			{
				kv.Key.Parent = inSet;
			}
			else
			{
				LastParentNames[kv.Key] = kv.Value;
			}
		}
		return list;
	}

	private static string FormatQuat(Quaternion q)
	{
		return string.Create(CultureInfo.InvariantCulture, $"{q.X:R},{q.Y:R},{q.Z:R},{q.W:R}");
	}

	private static string FormatVector(Vector3 v)
	{
		IFormatProvider invariantCulture = CultureInfo.InvariantCulture;
		DefaultInterpolatedStringHandler handler = new DefaultInterpolatedStringHandler(2, 3, invariantCulture);
		handler.AppendFormatted(v.X);
		handler.AppendLiteral(",");
		handler.AppendFormatted(v.Y);
		handler.AppendLiteral(",");
		handler.AppendFormatted(v.Z);
		return string.Create(invariantCulture, ref handler);
	}

	private static T2RProcessTypes ParseProcessType(JToken? token)
	{
		if (token == null)
		{
			return T2RProcessTypes.None;
		}
		if (token.Type == JTokenType.Integer)
		{
			return (T2RProcessTypes)token.Value<int>();
		}
		if (!Enum.TryParse<T2RProcessTypes>(token.Value<string>(), out var result))
		{
			return T2RProcessTypes.None;
		}
		return result;
	}

	private static Vector3 ParseVector(JToken? token, Vector3 fallback)
	{
		if (token == null)
		{
			return fallback;
		}
		if (token.Type == JTokenType.String)
		{
			string[] array = (token.Value<string>() ?? "").Split(',');
			if (array.Length == 3 && float.TryParse(array[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var result) && float.TryParse(array[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var result2) && float.TryParse(array[2], NumberStyles.Float, CultureInfo.InvariantCulture, out var result3))
			{
				return new Vector3(result, result2, result3);
			}
			return fallback;
		}
		if (token.Type == JTokenType.Object)
		{
			return new Vector3(token.Value<float?>("X") ?? fallback.X, token.Value<float?>("Y") ?? fallback.Y, token.Value<float?>("Z") ?? fallback.Z);
		}
		return fallback;
	}
}
