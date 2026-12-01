using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;

namespace TLOUSceneEditor.Core;

public static class RegionTreeDerive
{
	public static void RegenerateBakedData(RegionTreeInfo tree)
	{
		foreach (RegionInfo region in tree.Regions)
		{
			if (!region.IsPoint && region.Volumes.Count == 0 && region.Corners.Count >= 3)
			{
				RegenerateVolumes(region, 2.5f);
			}
		}
		RegenerateGrid(tree);
		tree.GeometryDirty = false;
		tree.Dirty = true;
	}

	public static float MeasureHeight(RegionInfo region)
	{
		if (region.IsPoint || region.Volumes.Count == 0)
		{
			return 2.5f;
		}
		(Vector3 Min, Vector3 Max) tuple = RegionTreeFormat.RegionWorldAabb(region);
		Vector3 item = tuple.Min;
		Vector3 item2 = tuple.Max;
		float num = 0f;
		if (region.Corners.Count > 0)
		{
			float num2 = float.MaxValue;
			float num3 = float.MinValue;
			foreach (Vector3 corner in region.Corners)
			{
				num2 = MathF.Min(num2, corner.Y);
				num3 = MathF.Max(num3, corner.Y);
			}
			num = num3 - num2;
		}
		return MathF.Max(item2.Y - item.Y - num, 0.1f);
	}

	public static void RegenerateVolumes(RegionInfo region, float height)
	{
		if (region.IsPoint)
		{
			return;
		}
		if (region.Corners.Count < 3)
		{
			throw new InvalidDataException("Region '" + region.Name + "' needs at least 3 corners.");
		}
		List<Vector3> corners = EnsureClockwiseXz(region.Corners);
		region.Corners.Clear();
		region.Corners.AddRange(corners);
		region.Volumes.Clear();
		if (corners.All((Vector3 c) => MathF.Abs(c.Y - corners[0].Y) < 0.0001f) && IsConvexXz(corners))
		{
			for (int num = 1; num + 1 < corners.Count; num += 2)
			{
				Vector3 vector = corners[0];
				Vector3 vector2 = corners[num];
				Vector3 vector3 = corners[num + 1];
				Vector3 vector4 = ((num + 2 < corners.Count) ? corners[num + 2] : vector3);
				region.Volumes.Add(BuildPrism(new Vector3[4] { vector, vector2, vector3, vector4 }, height));
			}
			return;
		}
		foreach (var (vector5, vector6, vector7) in EarClipXz(corners))
		{
			region.Volumes.Add(BuildPrism(new Vector3[4] { vector5, vector6, vector7, vector7 }, height));
		}
	}

	private static List<Vector3> EnsureClockwiseXz(List<Vector3> corners)
	{
		double num = 0.0;
		for (int i = 0; i < corners.Count; i++)
		{
			Vector3 vector = corners[i];
			Vector3 vector2 = corners[(i + 1) % corners.Count];
			num += (double)vector.X * (double)vector2.Z - (double)vector2.X * (double)vector.Z;
		}
		List<Vector3> list = new List<Vector3>(corners);
		if (num > 0.0)
		{
			list.Reverse();
		}
		return list;
	}

	private static float TurnXz(Vector3 prev, Vector3 cur, Vector3 next)
	{
		return (cur.X - prev.X) * (next.Z - cur.Z) - (next.X - cur.X) * (cur.Z - prev.Z);
	}

	private static bool IsConvexXz(List<Vector3> corners)
	{
		for (int i = 0; i < corners.Count; i++)
		{
			if (TurnXz(corners[(i + corners.Count - 1) % corners.Count], next: corners[(i + 1) % corners.Count], cur: corners[i]) > 1E-06f)
			{
				return false;
			}
		}
		return true;
	}

	private static bool PointInTriangleXz(Vector3 p, Vector3 a, Vector3 b, Vector3 c)
	{
		if (Edge(a, b) < -1E-09f && Edge(b, c) < -1E-09f)
		{
			return Edge(c, a) < -1E-09f;
		}
		return false;
		float Edge(Vector3 u, Vector3 v)
		{
			return (v.X - u.X) * (p.Z - u.Z) - (p.X - u.X) * (v.Z - u.Z);
		}
	}

	private static List<(Vector3 A, Vector3 B, Vector3 C)> EarClipXz(List<Vector3> polygon)
	{
		List<Vector3> list = new List<Vector3>(polygon);
		List<(Vector3, Vector3, Vector3)> list2 = new List<(Vector3, Vector3, Vector3)>();
		while (list.Count > 3)
		{
			bool flag = false;
			for (int i = 0; i < list.Count; i++)
			{
				int count = list.Count;
				Vector3 vector = list[(i + count - 1) % count];
				Vector3 vector2 = list[i];
				Vector3 vector3 = list[(i + 1) % count];
				if (TurnXz(vector, vector2, vector3) > 1E-09f)
				{
					continue;
				}
				bool flag2 = true;
				for (int j = 0; j < count; j++)
				{
					if (j != i && j != (i + count - 1) % count && j != (i + 1) % count && PointInTriangleXz(list[j], vector, vector2, vector3))
					{
						flag2 = false;
						break;
					}
				}
				if (flag2)
				{
					list2.Add((vector, vector2, vector3));
					list.RemoveAt(i);
					flag = true;
					break;
				}
			}
			if (!flag)
			{
				Log.Warn("Region boundary polygon appears to self-intersect; its volumes may not match the outline exactly.");
				for (int k = 1; k + 1 < list.Count; k++)
				{
					list2.Add((list[0], list[k], list[k + 1]));
				}
				return list2;
			}
		}
		list2.Add((list[0], list[1], list[2]));
		return list2;
	}

	private static List<RegionFace> BuildPrism(Vector3[] bottom, float height)
	{
		Vector3 up = new Vector3(0f, height, 0f);
		Vector3[] array = bottom.Select((Vector3 v) => v + up).ToArray();
		Vector3 volumeCentroid = (bottom[0] + bottom[1] + bottom[2] + bottom[3]) * 0.25f + up * 0.5f;
		RegionFace[] array2 = new RegionFace[4];
		for (int num = 0; num < 4; num++)
		{
			Vector3 vector = bottom[num];
			Vector3 vector2 = bottom[(num + 1) % 4];
			if (!((vector2 - vector).LengthSquared() < 1E-10f))
			{
				array2[num] = MakeFace(new Vector3[4]
				{
					vector,
					vector2,
					vector2 + up,
					vector + up
				}, volumeCentroid);
			}
		}
		for (int num2 = 0; num2 < 4; num2++)
		{
			if (array2[num2] == null)
			{
				Vector3 vector3 = bottom[num2];
				Vector3 vector4 = bottom[(num2 + 1) % 4];
				RegionFace regionFace = null;
				int num3 = 3;
				while (num3 >= 1 && regionFace == null)
				{
					regionFace = array2[(num2 + num3) % 4];
					num3--;
				}
				array2[num2] = ((regionFace != null) ? FaceInFrame(regionFace, new Vector3[4]
				{
					vector3,
					vector4,
					vector4 + up,
					vector3 + up
				}) : MakeFace(new Vector3[4]
				{
					vector3,
					vector4,
					vector4 + up,
					vector3 + up
				}, volumeCentroid));
			}
		}
		List<RegionFace> list = new List<RegionFace>();
		for (int num4 = 0; num4 < 4; num4++)
		{
			list.Add(array2[num4]);
		}
		list.Add(MakeFace(new Vector3[4]
		{
			array[3],
			array[2],
			array[1],
			array[0]
		}, volumeCentroid));
		list.Add(MakeFace(new Vector3[4]
		{
			bottom[0],
			bottom[1],
			bottom[2],
			bottom[3]
		}, volumeCentroid));
		return list;
	}

	private static RegionFace MakeFace(Vector3[] worldCorners, Vector3 volumeCentroid)
	{
		Vector3 vector = (worldCorners[0] + worldCorners[1] + worldCorners[2] + worldCorners[3]) * 0.25f;
		Vector3 vector2 = worldCorners[1] - worldCorners[0];
		Vector3 vector3 = worldCorners[3] - worldCorners[0];
		Vector3 value = Vector3.Cross(vector2, vector3);
		if (value.LengthSquared() < 1E-12f)
		{
			value = Vector3.Cross(worldCorners[2] - worldCorners[0], worldCorners[3] - worldCorners[1]);
		}
		if (value.LengthSquared() < 1E-12f)
		{
			value = Vector3.Cross((vector2.LengthSquared() > 1E-12f) ? vector2 : Vector3.UnitX, Vector3.UnitY);
			if (value.LengthSquared() < 1E-12f)
			{
				value = Vector3.UnitZ;
			}
		}
		value = Vector3.Normalize(value);
		if (Vector3.Dot(value, vector - volumeCentroid) < 0f)
		{
			value = -value;
		}
		Vector3 vector4 = ((vector2.LengthSquared() > 1E-12f) ? Vector3.Normalize(vector2 - value * Vector3.Dot(vector2, value)) : OrthoAxis(value));
		if (vector4.LengthSquared() < 1E-06f)
		{
			vector4 = OrthoAxis(value);
		}
		Vector3 v = Vector3.Cross(value, vector4);
		return BuildFace(worldCorners, vector, vector4, v, value);
	}

	private static RegionFace FaceInFrame(RegionFace frame, Vector3[] worldCorners)
	{
		Vector3 u = new Vector3(frame.Rot[0], frame.Rot[3], frame.Rot[6]);
		Vector3 v = new Vector3(frame.Rot[1], frame.Rot[4], frame.Rot[7]);
		Vector3 normal = new Vector3(frame.Rot[2], frame.Rot[5], frame.Rot[8]);
		Vector3 center = (worldCorners[0] + worldCorners[1] + worldCorners[2] + worldCorners[3]) * 0.25f;
		return BuildFace(worldCorners, center, u, v, normal);
	}

	private static RegionFace BuildFace(Vector3[] worldCorners, Vector3 center, Vector3 u, Vector3 v, Vector3 normal)
	{
		RegionFace regionFace = new RegionFace();
		regionFace.Rot[0] = u.X;
		regionFace.Rot[1] = v.X;
		regionFace.Rot[2] = normal.X;
		regionFace.Rot[3] = u.Y;
		regionFace.Rot[4] = v.Y;
		regionFace.Rot[5] = normal.Y;
		regionFace.Rot[6] = u.Z;
		regionFace.Rot[7] = v.Z;
		regionFace.Rot[8] = normal.Z;
		regionFace.Trans = new Vector3(0f - Vector3.Dot(center, u), 0f - Vector3.Dot(center, v), 0f - Vector3.Dot(center, normal));
		for (int i = 0; i < 4; i++)
		{
			regionFace.Quad[2 * i] = Vector3.Dot(worldCorners[i], u) + regionFace.Trans.X;
			regionFace.Quad[2 * i + 1] = Vector3.Dot(worldCorners[i], v) + regionFace.Trans.Y;
		}
		return regionFace;
	}

	private static Vector3 OrthoAxis(Vector3 normal)
	{
		Vector3 value = Vector3.Cross((MathF.Abs(normal.Y) < 0.9f) ? Vector3.UnitY : Vector3.UnitX, normal);
		if (!(value.LengthSquared() > 1E-12f))
		{
			return Vector3.UnitX;
		}
		return Vector3.Normalize(value);
	}

	public static void RegenerateGrid(RegionTreeInfo tree)
	{
		Vector3 vector = new Vector3(float.MaxValue);
		Vector3 vector2 = new Vector3(float.MinValue);
		foreach (RegionInfo region in tree.Regions)
		{
			if (region.IsPoint)
			{
				Vector3 vector3 = new Vector3(region.PointRadius * MathF.Sqrt(2f));
				vector = Vector3.Min(vector, region.PointPos - vector3);
				vector2 = Vector3.Max(vector2, region.PointPos + vector3);
			}
			else if (region.Volumes.Count > 0)
			{
				(Vector3 Min, Vector3 Max) tuple = RegionTreeFormat.RegionWorldAabb(region);
				Vector3 item = tuple.Min;
				Vector3 item2 = tuple.Max;
				vector = Vector3.Min(vector, item);
				vector2 = Vector3.Max(vector2, item2);
			}
		}
		if (vector.X > vector2.X)
		{
			vector = Vector3.Zero;
			vector2 = Vector3.One;
		}
		tree.GridOrigin = vector - new Vector3(5f);
		tree.GridSize = vector2 - vector + new Vector3(10f);
		tree.GridDimX = Dim(tree.GridSize.X);
		tree.GridDimY = Math.Clamp((int)MathF.Round(tree.GridSize.Y / 20f), 1, 4);
		tree.GridDimZ = Dim(tree.GridSize.Z);
		static int Dim(float size)
		{
			return Math.Clamp((int)MathF.Round(size / 12f), 1, 24);
		}
	}
}
