using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using TLOUSceneEditor.Core;

namespace TLOUSceneEditor.Editing;

public static class LayoutTools
{
	public record ArrayOptions(ArrayPattern Pattern, int Count, float Spacing, LayoutAxis Axis, int GridColumns, bool AlignToCircle);

	public const int MaxArraySpawners = 2000;

	public static List<Spawner> BuildArray(EditorDocument document, IReadOnlyList<Spawner> selection, ArrayOptions options)
	{
		List<Spawner> list = new List<Spawner>();
		if (selection.Count == 0 || options.Count < 2)
		{
			return list;
		}
		HashSet<string> hashSet = new HashSet<string>(document.Spawners.Select((Spawner s) => s.SpawnerName));
		Vector3 vector = Centroid(selection);
		Dictionary<Spawner, Spawner> dictionary = new Dictionary<Spawner, Spawner>();
		for (int num = 1; num < options.Count; num++)
		{
			dictionary.Clear();
			var (vector2, num2) = StepTransform(options, num, vector);
			foreach (Spawner item in selection)
			{
				Spawner spawner = item.Clone();
				spawner.SpawnerName = document.GenerateSpawnerName(item.SpawnerName, hashSet);
				hashSet.Add(spawner.SpawnerName);
				dictionary[item] = spawner;
				if (options.Pattern == ArrayPattern.Circle)
				{
					Vector3 vector3 = RotateAroundY(item.Position - vector, num2);
					spawner.Position = vector + vector3 + vector2;
					if (options.AlignToCircle)
					{
						Quaternion quaternion = Quaternion.CreateFromAxisAngle(Vector3.UnitY, num2);
						spawner.RotationEuler = EulerMath.QuaternionToEulerDegrees(Quaternion.Normalize(quaternion * item.EffectiveRotationQuaternion));
					}
				}
				else
				{
					spawner.Position = item.Position + vector2;
				}
				list.Add(spawner);
			}
			foreach (Spawner item2 in selection)
			{
				Spawner spawner2 = dictionary[item2];
				if (spawner2.Parent != null && dictionary.TryGetValue(spawner2.Parent, out var value))
				{
					spawner2.Parent = value;
				}
			}
		}
		return list;
	}

	private static (Vector3 Offset, float Yaw) StepTransform(ArrayOptions options, int step, Vector3 origin)
	{
		switch (options.Pattern)
		{
		case ArrayPattern.Circle:
		{
			float num2 = (float)Math.PI * 2f * (float)step / (float)options.Count;
			float spacing = options.Spacing;
			return (Offset: new Vector3(MathF.Sin(num2) * spacing, 0f, (MathF.Cos(num2) - 1f) * spacing), Yaw: num2);
		}
		case ArrayPattern.Grid:
		{
			int num3 = Math.Max(1, options.GridColumns);
			int num4 = step % num3;
			return (Offset: new Vector3(z: (float)(step / num3) * options.Spacing, x: (float)num4 * options.Spacing, y: 0f), Yaw: 0f);
		}
		default:
		{
			float num = (float)step * options.Spacing;
			return (Offset: options.Axis switch
			{
				LayoutAxis.X => new Vector3(num, 0f, 0f), 
				LayoutAxis.Y => new Vector3(0f, num, 0f), 
				_ => new Vector3(0f, 0f, num), 
			}, Yaw: 0f);
		}
		}
	}

	private static Vector3 RotateAroundY(Vector3 v, float radians)
	{
		var (num, num2) = MathF.SinCos(radians);
		return new Vector3(v.X * num2 + v.Z * num, v.Y, (0f - v.X) * num + v.Z * num2);
	}

	public static Vector3 Centroid(IReadOnlyList<Spawner> spawners)
	{
		Vector3 zero = Vector3.Zero;
		foreach (Spawner spawner in spawners)
		{
			zero += spawner.Position;
		}
		if (spawners.Count <= 0)
		{
			return Vector3.Zero;
		}
		return zero / spawners.Count;
	}

	private static float Component(Vector3 v, LayoutAxis axis)
	{
		return axis switch
		{
			LayoutAxis.X => v.X, 
			LayoutAxis.Y => v.Y, 
			_ => v.Z, 
		};
	}

	private static Vector3 WithComponent(Vector3 v, LayoutAxis axis, float value)
	{
		return axis switch
		{
			LayoutAxis.X => new Vector3(value, v.Y, v.Z), 
			LayoutAxis.Y => new Vector3(v.X, value, v.Z), 
			_ => new Vector3(v.X, v.Y, value), 
		};
	}

	public static int Align(EditorDocument document, IReadOnlyList<Spawner> selection, LayoutAxis axis)
	{
		if (selection.Count < 2)
		{
			return 0;
		}
		float target = Component(Centroid(selection), axis);
		return ApplyPositions(document, selection, (Spawner spawner) => WithComponent(spawner.Position, axis, target), "Align");
	}

	public static int MatchRotation(EditorDocument document, IReadOnlyList<Spawner> selection, Spawner primary)
	{
		if (selection.Count < 2)
		{
			return 0;
		}
		List<(Spawner, Vector3, Vector3, Vector3, Quaternion?)> list = new List<(Spawner, Vector3, Vector3, Vector3, Quaternion?)>();
		foreach (Spawner item in selection)
		{
			if (item != primary && (!(item.RotationEuler == primary.RotationEuler) || !(item.SourceRotationQuaternion == primary.SourceRotationQuaternion)))
			{
				list.Add((item, item.Position, item.RotationEuler, item.Scale, item.SourceRotationQuaternion));
				item.RotationEuler = primary.RotationEuler;
				item.SourceRotationQuaternion = primary.SourceRotationQuaternion;
				document.NotifyChanged(item);
			}
		}
		if (list.Count > 0)
		{
			document.RecordTransformEdits(list);
		}
		return list.Count;
	}

	public static int FaceTarget(EditorDocument document, IReadOnlyList<Spawner> selection, Spawner target)
	{
		if (selection.Count < 2)
		{
			return 0;
		}
		List<(Spawner, Vector3, Vector3, Vector3, Quaternion?)> list = new List<(Spawner, Vector3, Vector3, Vector3, Quaternion?)>();
		foreach (Spawner item in selection)
		{
			if (item == target)
			{
				continue;
			}
			Vector3 vector = target.Position - item.Position;
			if (!(new Vector2(vector.X, vector.Z).LengthSquared() < 1E-08f))
			{
				float y = MathF.Atan2(vector.X, vector.Z) * (180f / (float)Math.PI);
				Vector3 vector2 = new Vector3(0f, y, 0f);
				if (!(item.RotationEuler == vector2))
				{
					list.Add((item, item.Position, item.RotationEuler, item.Scale, item.SourceRotationQuaternion));
					item.RotationEuler = vector2;
					document.NotifyChanged(item);
				}
			}
		}
		if (list.Count > 0)
		{
			document.RecordTransformEdits(list);
		}
		return list.Count;
	}

	private static int ApplyPositions(EditorDocument document, IReadOnlyList<Spawner> selection, Func<Spawner, Vector3> newPosition, string description)
	{
		List<(Spawner, Vector3, Vector3, Vector3, Quaternion?)> list = new List<(Spawner, Vector3, Vector3, Vector3, Quaternion?)>();
		foreach (Spawner item in selection)
		{
			Vector3 vector = newPosition(item);
			if (!(vector == item.Position))
			{
				list.Add((item, item.Position, item.RotationEuler, item.Scale, item.SourceRotationQuaternion));
				item.Position = vector;
				document.NotifyChanged(item);
			}
		}
		if (list.Count > 0)
		{
			document.RecordTransformEdits(list);
		}
		return list.Count;
	}
}
