using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;

namespace TLOUSceneEditor.Core;

public static class FeatureDbDerive
{
	private struct Item
	{
		public float X;

		public float Y;

		public float Z;

		public float R;

		public int Index;

		public readonly float Center(int axis)
		{
			return axis switch
			{
				1 => Y, 
				0 => X, 
				_ => Z, 
			};
		}
	}

	private static readonly Dictionary<int, int> DepthCache = new Dictionary<int, int>();

	public static (float X, float Y, float Z, float R) LeafSphere(Vector3 p0, Vector3 p1)
	{
		float item = (p0.X + p1.X) * 0.5f;
		float item2 = (p0.Y + p1.Y) * 0.5f;
		float item3 = (p0.Z + p1.Z) * 0.5f;
		float num = p1.X - p0.X;
		float num2 = p1.Y - p0.Y;
		float num3 = p1.Z - p0.Z;
		float item4 = MathF.Sqrt(num * num + num2 * num2 + num3 * num3) * 0.5f;
		return (X: item, Y: item2, Z: item3, R: item4);
	}

	public static int[] DerivePermutation(List<(float X, float Y, float Z, float R)> spheres)
	{
		Item[] items = new Item[spheres.Count];
		for (int i = 0; i < spheres.Count; i++)
		{
			items[i] = new Item
			{
				X = spheres[i].X,
				Y = spheres[i].Y,
				Z = spheres[i].Z,
				R = spheres[i].R,
				Index = i
			};
		}
		Recurse(0, items.Length);
		return items.Select((Item item) => item.Index).ToArray();
		int ChooseAxis(int lo, int hi)
		{
			int result = 0;
			float num = 0f;
			bool flag = true;
			for (int j = 0; j < 3; j++)
			{
				float num2 = items[lo].Center(j) - items[lo].R;
				float num3 = items[lo].Center(j) + items[lo].R;
				for (int k = lo + 1; k < hi; k++)
				{
					float num4 = items[k].Center(j) - items[k].R;
					float num5 = items[k].Center(j) + items[k].R;
					if (num4 < num2)
					{
						num2 = num4;
					}
					if (num5 > num3)
					{
						num3 = num5;
					}
				}
				float num6 = num3 - num2;
				if (flag || num6 >= num)
				{
					num = num6;
					result = j;
					flag = false;
				}
			}
			return result;
		}
		void Recurse(int lo, int hi)
		{
			int num = hi - lo;
			if (num > 1)
			{
				int axis = ChooseAxis(lo, hi);
				MsvcSort.Sort(items, lo, hi, (Item a, Item b) => a.Center(axis) < b.Center(axis));
				Recurse(lo, lo + num / 2);
				Recurse(lo + num / 2, hi);
			}
		}
	}

	private static int Depth(int n)
	{
		if (n <= 9)
		{
			return 0;
		}
		if (n <= 18)
		{
			return 1;
		}
		if (n <= 36)
		{
			return 2;
		}
		if (n <= 73)
		{
			return 3;
		}
		if (DepthCache.TryGetValue(n, out var value))
		{
			return value;
		}
		int num = 1 + Depth((n + 1) / 2);
		DepthCache[n] = num;
		return num;
	}

	private static int H9(int m)
	{
		if (m > 9)
		{
			return 1 + H9((m + 1) / 2);
		}
		return 0;
	}

	private static List<int> ChildrenSpec(int n)
	{
		List<int> result = new List<int>();
		if (n <= 8)
		{
			for (int i = 0; i < n; i++)
			{
				result.Add(1);
			}
			return result;
		}
		if (n == 9)
		{
			result.AddRange(new int[5] { 1, 1, 1, 1, 5 });
			return result;
		}
		int num = Depth(n);
		int num2 = (num - 1) % 3 + 1;
		int num3 = num - num2;
		if (num3 == 0)
		{
			Expand(n / 2, num2 - 1);
			Expand(n - n / 2, num2 - 1);
		}
		else
		{
			List<int> list = new List<int> { n };
			for (int j = 0; j < num2; j++)
			{
				List<int> list2 = new List<int>();
				foreach (int item in list)
				{
					if (Depth(item) > num3)
					{
						list2.Add(item / 2);
						list2.Add(item - item / 2);
					}
					else
					{
						list2.Add(item);
					}
				}
				list = list2;
			}
			result.AddRange(list);
		}
		return result;
		void Expand(int m, int budget)
		{
			if (m <= 9)
			{
				result.Add(m);
			}
			else if (H9(m) <= budget)
			{
				Expand(m / 2, budget - 1);
				Expand(m - m / 2, budget - 1);
			}
			else
			{
				result.Add(m);
			}
		}
	}

	private static (float X, float Y, float Z, float R) Merge((float X, float Y, float Z, float R) s1, (float X, float Y, float Z, float R) s2)
	{
		float num = s2.X - s1.X;
		float num2 = s2.Y - s1.Y;
		float num3 = s2.Z - s1.Z;
		float num4 = MathF.Sqrt(num * num + num2 * num2 + num3 * num3);
		if (num4 + s2.R <= s1.R)
		{
			return s1;
		}
		if (num4 + s1.R <= s2.R)
		{
			return s2;
		}
		float num5 = (num4 + s1.R + s2.R) * 0.5f;
		float num6 = (num5 - s1.R) / num4;
		return (X: s1.X + num * num6, Y: s1.Y + num2 * num6, Z: s1.Z + num3 * num6, R: num5);
	}

	public static CarriedTree BuildTree(List<(Vector3 P0, Vector3 P1)> records)
	{
		if (records.Count == 0)
		{
			return new CarriedTree();
		}
		List<(float X, float Y, float Z, float R)> spheres = records.Select(((Vector3 P0, Vector3 P1) r) => LeafSphere(r.P0, r.P1)).ToList();
		int[] perm = DerivePermutation(spheres);
		(float X, float Y, float Z, float R)[] dfsSpheres = perm.Select((int i) => spheres[i]).ToArray();
		MemoryStream ms = new MemoryStream();
		BinaryWriter bw;
		List<int> relocs;
		try
		{
			bw = new BinaryWriter(ms);
			try
			{
				relocs = new List<int>();
				Emit(0, records.Count);
				return new CarriedTree
				{
					Block = ms.ToArray(),
					RelocOffsets = relocs
				};
			}
			finally
			{
				if (bw != null)
				{
					((IDisposable)bw).Dispose();
				}
			}
		}
		finally
		{
			if (ms != null)
			{
				((IDisposable)ms).Dispose();
			}
		}
		long Emit(int lo, int hi)
		{
			long position = ms.Position;
			if (position % 16 != 0L)
			{
				throw new InvalidDataException("FEATURE_DB_2 tree emission misaligned.");
			}
			int num = hi - lo;
			if (num == 1)
			{
				(float, float, float, float) tuple = dfsSpheres[lo];
				bw.Write(tuple.Item1);
				bw.Write(tuple.Item2);
				bw.Write(tuple.Item3);
				bw.Write(tuple.Item4);
				bw.Write(0uL);
				bw.Write((ulong)((long)perm[lo] << 16));
				return position;
			}
			List<int> list = ChildrenSpec(num);
			(float, float, float, float) tuple2 = RangeSphere(lo, hi);
			bw.Write(tuple2.Item1);
			bw.Write(tuple2.Item2);
			bw.Write(tuple2.Item3);
			bw.Write(tuple2.Item4);
			relocs.Add((int)ms.Position);
			bw.Write((ulong)(position + 32));
			bw.Write((ulong)list.Count);
			long position2 = ms.Position;
			for (int i = 0; i < list.Count; i++)
			{
				relocs.Add((int)ms.Position);
				bw.Write(0uL);
			}
			if ((32 + 8 * list.Count) % 16 != 0)
			{
				bw.Write(0uL);
			}
			long[] array = new long[list.Count];
			int num2 = lo;
			for (int j = 0; j < list.Count; j++)
			{
				array[j] = Emit(num2, num2 + list[j]);
				num2 += list[j];
			}
			if (num2 != hi)
			{
				throw new InvalidDataException("FEATURE_DB_2 tree topology drift.");
			}
			long position3 = ms.Position;
			ms.Position = position2;
			long[] array2 = array;
			foreach (long value in array2)
			{
				bw.Write((ulong)value);
			}
			ms.Position = position3;
			return position;
		}
		(float X, float Y, float Z, float R) RangeSphere(int lo, int hi)
		{
			(float, float, float, float) tuple = dfsSpheres[lo];
			for (int i = lo + 1; i < hi; i++)
			{
				tuple = Merge(tuple, dfsSpheres[i]);
			}
			return tuple;
		}
	}

	public static FeatureDbInfo BakeFromNavMeshes(IEnumerable<NavMeshInfo> meshes)
	{
		FeatureDbInfo featureDbInfo = new FeatureDbInfo
		{
			Dirty = true
		};
		foreach (NavMeshInfo mesh in meshes)
		{
			Vector3 worldPosition = mesh.WorldPosition;
			short[][] array = NavMeshBuilder.DeriveNeighbors(mesh.Polys);
			List<(Vector3 From, Vector3 To)> rawSegments = new List<(Vector3, Vector3)>();
			for (int i = 0; i < mesh.Polys.Count; i++)
			{
				NavPoly navPoly = mesh.Polys[i];
				for (int j = 0; j < navPoly.VertexCount; j++)
				{
					if (array[i][j] < 0)
					{
						Vector3 vector = navPoly.Verts[j];
						Vector3 vector2 = navPoly.Verts[(j + 1) % navPoly.VertexCount];
						if (!((vector2 - vector).LengthSquared() < 1E-10f))
						{
							rawSegments.Add((vector2, vector));
						}
					}
				}
			}
			Dictionary<Vector3, Stack<Vector3>> dictionary = new Dictionary<Vector3, Stack<Vector3>>();
			foreach (var item in rawSegments)
			{
				if (!SeamCovered(item))
				{
					if (!dictionary.TryGetValue(item.From, out var value))
					{
						value = (dictionary[item.From] = new Stack<Vector3>());
					}
					value.Push(item.To);
				}
			}
			HashSet<Vector3> chainEnds = new HashSet<Vector3>(dictionary.Values.SelectMany((Stack<Vector3> s) => s));
			foreach (Vector3 item2 in dictionary.Keys.Where((Vector3 k) => !chainEnds.Contains(k)).Concat(dictionary.Keys).ToList())
			{
				List<(Vector3, Vector3)> list = new List<(Vector3, Vector3)>();
				Vector3 vector3 = item2;
				Stack<Vector3> value2;
				while (dictionary.TryGetValue(vector3, out value2) && value2.Count > 0)
				{
					Vector3 vector4 = value2.Pop();
					if (value2.Count == 0)
					{
						dictionary.Remove(vector3);
					}
					list.Add((vector3, vector4));
					vector3 = vector4;
				}
				if (list.Count == 0)
				{
					continue;
				}
				bool flag = list[list.Count - 1].Item2 == list[0].Item1;
				int count = featureDbInfo.Edges.Count;
				for (int num = 0; num < list.Count; num++)
				{
					Vector3 p = worldPosition + list[num].Item1;
					Vector3 p2 = worldPosition + list[num].Item2;
					Vector3 value3 = new Vector3(p2.X - p.X, 0f, p2.Z - p.Z);
					if (value3.LengthSquared() < 1E-10f)
					{
						value3 = Vector3.UnitX;
					}
					Vector3 vector5 = Vector3.Normalize(Vector3.Cross(Vector3.Normalize(value3), Vector3.UnitY));
					featureDbInfo.Edges.Add(new CoverEdge
					{
						P0 = p,
						P1 = p2,
						NUp = Vector3.UnitY,
						NFace = new Vector3(vector5.X, 0f, vector5.Z),
						Flags0 = 2,
						Flags1 = (byte)((!flag) ? 1u : 65u),
						Flags2 = 1,
						Flags3 = 1,
						PrevIndex = (ushort)((num > 0) ? ((uint)(count + num - 1)) : (flag ? ((uint)(count + list.Count - 1)) : 65535u)),
						NextIndex = (ushort)((num < list.Count - 1) ? ((uint)(count + num + 1)) : (flag ? ((uint)count) : 65535u))
					});
				}
			}
			bool SeamCovered((Vector3 From, Vector3 To) seg)
			{
				Vector3 dir = seg.To - seg.From;
				float num2 = dir.Length();
				if (num2 < 1E-05f)
				{
					return true;
				}
				dir /= num2;
				foreach (var item3 in rawSegments)
				{
					Vector3 vector6 = item3.To - item3.From;
					float num3 = vector6.Length();
					if (!(num3 < 1E-05f) && !(Vector3.Dot(dir, vector6 / num3) > -0.999f) && !(DistToLine(item3.From) > 0.001f) && !(DistToLine(item3.To) > 0.001f))
					{
						float x = Vector3.Dot(item3.From - seg.From, dir);
						float y = Vector3.Dot(item3.To - seg.From, dir);
						if (MathF.Min(x, y) < num2 - 0.0001f && MathF.Max(x, y) > 0.0001f)
						{
							return true;
						}
					}
				}
				return false;
				float DistToLine(Vector3 point)
				{
					return Vector3.Cross(point - seg.From, dir).Length();
				}
			}
		}
		if (featureDbInfo.Edges.Count > 65535)
		{
			throw new InvalidDataException($"Cover bake produced {featureDbInfo.Edges.Count} edges - the format's 16-bit index fields allow at most 65,535. Bake fewer/smaller meshes.");
		}
		return featureDbInfo;
	}
}
