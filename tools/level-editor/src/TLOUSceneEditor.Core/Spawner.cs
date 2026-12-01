using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Newtonsoft.Json;

namespace TLOUSceneEditor.Core;

public class Spawner
{
	private Vector3 _rotationEuler;

	public string SpawnerName { get; set; } = "";

	public T2RProcessTypes ProcessType { get; set; }

	public string ArtGroup { get; set; } = "";

	[JsonIgnore]
	public Spawner? Parent { get; set; }

	public Vector3 Position { get; set; }

	public Vector3 RotationEuler
	{
		get
		{
			return _rotationEuler;
		}
		set
		{
			_rotationEuler = value;
			SourceRotationQuaternion = null;
		}
	}

	[JsonIgnore]
	public Quaternion? SourceRotationQuaternion { get; set; }

	[JsonIgnore]
	public Quaternion EffectiveRotationQuaternion => SourceRotationQuaternion ?? EulerMath.EulerDegreesToQuaternion(_rotationEuler);

	public Vector3 Scale { get; set; } = Vector3.One;

	public bool AutoSpawn { get; set; } = true;

	public bool MultiSpawn { get; set; }

	public List<SpawnerProperty> SpawnerProperties { get; set; } = new List<SpawnerProperty>();

	public string SpawnerNotes { get; set; } = "";

	public Spawner Clone()
	{
		Spawner spawner = new Spawner
		{
			SpawnerName = SpawnerName,
			ProcessType = ProcessType,
			ArtGroup = ArtGroup,
			Parent = Parent,
			Position = Position,
			RotationEuler = RotationEuler,
			SourceRotationQuaternion = SourceRotationQuaternion,
			Scale = Scale,
			AutoSpawn = AutoSpawn,
			MultiSpawn = MultiSpawn,
			SpawnerNotes = SpawnerNotes
		};
		foreach (SpawnerProperty spawnerProperty in SpawnerProperties)
		{
			spawner.SpawnerProperties.Add(spawnerProperty.Clone());
		}
		return spawner;
	}

	public SpawnerProperty? FindProperty(string name)
	{
		return SpawnerProperties.FirstOrDefault((SpawnerProperty p) => p.PropertyName == name);
	}

	public override string ToString()
	{
		if (!string.IsNullOrEmpty(SpawnerName))
		{
			return SpawnerName;
		}
		return "null-spawner";
	}
}
