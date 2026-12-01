using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;

namespace TLOUSceneEditor.Core;

public static class NavMeshDerive
{
	private const double ProximityBaseRadius = 10.0;

	private const int ProximityBudget = 163840;

	private const double QuantScale = 6553.5;

	private const double HeightStep = 0.08;

	private const float CellSize = 0.5f;

	public static void RegenerateBakedData(NavMeshInfo nav)
	{
		if (nav.Polys.Count == 0)
		{
			throw new InvalidDataException("Nav mesh '" + nav.Name + "' has no polys left - it cannot be exported. Re-import the original package or add a poly.");
		}
		RecenterMesh(nav);
		ValidateTopology(nav);
		DerivePostsIfEmpty(nav);
		WarnOnOversizedPolys(nav);
		RegenerateProximity(nav);
		RegenerateEdgeRegistration(nav);
		RegenerateSymbols(nav);
		RegenerateGridScale(nav);
		RegenerateHeightmap(nav);
		nav.GeometryDirty = false;
		nav.Dirty = true;
	}

	public static bool NeedsRecentering(NavMeshInfo nav)
	{
		Vector3 vector = new Vector3(float.MaxValue);
		Vector3 vector2 = new Vector3(float.MinValue);
		foreach (NavPoly poly in nav.Polys)
		{
			for (int i = 0; i < poly.VertexCount; i++)
			{
				vector = Vector3.Min(vector, poly.Verts[i]);
				vector2 = Vector3.Max(vector2, poly.Verts[i]);
			}
		}
		if (vector.X > vector2.X)
		{
			return false;
		}
		return ((vector + vector2) * 0.5f).Length() > 0.01f;
	}

	private static void RecenterMesh(NavMeshInfo nav)
	{
		Vector3 vector = new Vector3(float.MaxValue);
		Vector3 vector2 = new Vector3(float.MinValue);
		foreach (NavPoly poly in nav.Polys)
		{
			for (int i = 0; i < poly.VertexCount; i++)
			{
				vector = Vector3.Min(vector, poly.Verts[i]);
				vector2 = Vector3.Max(vector2, poly.Verts[i]);
			}
		}
		if (vector.X > vector2.X)
		{
			return;
		}
		Vector3 vector3 = (vector + vector2) * 0.5f;
		if (vector3.LengthSquared() < 1E-08f)
		{
			return;
		}
		foreach (NavPoly poly2 in nav.Polys)
		{
			for (int j = 0; j < 4; j++)
			{
				poly2.Verts[j] -= vector3;
			}
		}
		foreach (NavEdge edge in nav.Edges)
		{
			edge.A -= vector3;
			edge.B -= vector3;
		}
		nav.WorldPosition += vector3;
	}

	private static void ValidateTopology(NavMeshInfo nav)
	{
		if (nav.Polys.Count <= 1)
		{
			return;
		}
		short[][] array = NavMeshBuilder.DeriveNeighbors(nav.Polys);
		bool[] reached = new bool[nav.Polys.Count];
		Stack<int> stack = new Stack<int>();
		stack.Push(0);
		reached[0] = true;
		while (stack.Count > 0)
		{
			int num = stack.Pop();
			short[] array2 = array[num];
			foreach (short num2 in array2)
			{
				if (num2 >= 0 && num2 < reached.Length && !reached[num2])
				{
					reached[num2] = true;
					stack.Push(num2);
				}
			}
		}
		List<int> list = (from num11 in Enumerable.Range(0, nav.Polys.Count)
			where !reached[num11]
			select num11).ToList();
		if (list.Count > 0)
		{
			throw new InvalidDataException($"Nav mesh '{nav.Name}' is not one connected surface: poly {list[0]}{((list.Count > 1) ? $" (and {list.Count - 1} more)" : "")} shares no edge with the rest. " + "Every mesh the game ships is fully connected - snap the polys together (shared corners must match exactly; use ADD POLY, which extends an existing edge) or delete the loose ones.");
		}
		Vector2[][] array3 = new Vector2[nav.Polys.Count][];
		(float, float, float, float)[] array4 = new(float, float, float, float)[nav.Polys.Count];
		for (int num3 = 0; num3 < nav.Polys.Count; num3++)
		{
			NavPoly navPoly = nav.Polys[num3];
			array3[num3] = new Vector2[navPoly.VertexCount];
			float num4 = float.MaxValue;
			float num5 = float.MaxValue;
			float num6 = float.MinValue;
			float num7 = float.MinValue;
			for (int num8 = 0; num8 < navPoly.VertexCount; num8++)
			{
				array3[num3][num8] = new Vector2(navPoly.Verts[num8].X, navPoly.Verts[num8].Z);
				num4 = MathF.Min(num4, navPoly.Verts[num8].X);
				num6 = MathF.Max(num6, navPoly.Verts[num8].X);
				num5 = MathF.Min(num5, navPoly.Verts[num8].Z);
				num7 = MathF.Max(num7, navPoly.Verts[num8].Z);
			}
			array4[num3] = (num4, num5, num6, num7);
		}
		for (int num9 = 0; num9 < nav.Polys.Count; num9++)
		{
			for (int num10 = num9 + 1; num10 < nav.Polys.Count; num10++)
			{
				if (!(array4[num9].Item3 <= array4[num10].Item1) && !(array4[num10].Item3 <= array4[num9].Item1) && !(array4[num9].Item4 <= array4[num10].Item2) && !(array4[num10].Item4 <= array4[num9].Item2) && ConvexOverlapAreaXz(array3[num9], array3[num10]) > 0.01)
				{
					throw new InvalidDataException($"Nav mesh '{nav.Name}': polys {num9} and {num10} overlap in the XZ plane. A mesh stores one walkable surface per spot " + "(no shipped mesh has stacked or overlapping polys) - move one aside, or put a second storey into its own nav mesh.");
				}
			}
		}
	}

	private static double ConvexOverlapAreaXz(Vector2[] subject, Vector2[] clip)
	{
		List<Vector2> list = clip.ToList();
		if (Signed(list) < 0.0)
		{
			list.Reverse();
		}
		List<Vector2> list2 = subject.ToList();
		for (int i = 0; i < list.Count; i++)
		{
			if (list2.Count <= 0)
			{
				break;
			}
			Vector2 a = list[i];
			Vector2 b = list[(i + 1) % list.Count];
			List<Vector2> list3 = list2;
			list2 = new List<Vector2>();
			for (int j = 0; j < list3.Count; j++)
			{
				Vector2 vector = list3[j];
				Vector2 vector2 = list3[(j + list3.Count - 1) % list3.Count];
				double num = Side(vector);
				double num2 = Side(vector2);
				if (num >= 0.0)
				{
					if (num2 < 0.0)
					{
						list2.Add(Intersect(vector2, vector, a, b));
					}
					list2.Add(vector);
				}
				else if (num2 >= 0.0)
				{
					list2.Add(Intersect(vector2, vector, a, b));
				}
			}
			double Side(Vector2 point)
			{
				return ((double)b.X - (double)a.X) * (double)(point.Y - a.Y) - ((double)b.Y - (double)a.Y) * (double)(point.X - a.X);
			}
		}
		if (list2.Count >= 3)
		{
			return Math.Abs(Signed(list2));
		}
		return 0.0;
		static Vector2 Intersect(Vector2 p, Vector2 q, Vector2 vector3, Vector2 vector4)
		{
			double num3 = p.X;
			double num4 = p.Y;
			double num5 = q.X;
			double num6 = q.Y;
			double num7 = vector3.X;
			double num8 = vector3.Y;
			double num9 = vector4.X;
			double num10 = vector4.Y;
			double num11 = (num3 - num5) * (num8 - num10) - (num4 - num6) * (num7 - num9);
			if (Math.Abs(num11) < 1E-12)
			{
				return q;
			}
			double num12 = ((num3 - num7) * (num8 - num10) - (num4 - num8) * (num7 - num9)) / num11;
			return new Vector2((float)(num3 + num12 * (num5 - num3)), (float)(num4 + num12 * (num6 - num4)));
		}
		static double Signed(IReadOnlyList<Vector2> poly)
		{
			double num3 = 0.0;
			for (int k = 0; k < poly.Count; k++)
			{
				Vector2 vector3 = poly[k];
				Vector2 vector4 = poly[(k + 1) % poly.Count];
				num3 += (double)vector3.X * (double)vector4.Y - (double)vector4.X * (double)vector3.Y;
			}
			return num3 / 2.0;
		}
	}

	private static void WarnOnOversizedPolys(NavMeshInfo nav)
	{
		for (int i = 0; i < nav.Polys.Count; i++)
		{
			NavPoly navPoly = nav.Polys[i];
			double num = 0.0;
			double num2 = 0.0;
			for (int j = 0; j < navPoly.VertexCount; j++)
			{
				Vector3 vector = navPoly.Verts[j];
				Vector3 vector2 = navPoly.Verts[(j + 1) % navPoly.VertexCount];
				num += (double)vector.X * (double)vector2.Z - (double)vector2.X * (double)vector.Z;
				num2 = Math.Max(num2, Math.Sqrt(((double)vector2.X - (double)vector.X) * (double)(vector2.X - vector.X) + ((double)vector2.Z - (double)vector.Z) * (double)(vector2.Z - vector.Z)));
			}
			double num3 = Math.Abs(num) / 2.0;
			if (num3 > 420.0 || num2 > 57.0)
			{
				throw new InvalidDataException($"Nav mesh '{nav.Name}' poly {i} is {num3:F0} m2 with a {num2:F0}m edge - bigger than any poly the game ships (max 413 m2 / 56m) and proven to crash it. " + "Select the poly and use SUBDIVIDE to split it into a grid of small connected polys.");
			}
			if (num3 > 165.0 || num2 > 24.0)
			{
				Log.Warn($"Nav mesh '{nav.Name}' poly {i} is {num3:F0} m2 (edge up to {num2:F0}m) - in the top 0.1% of shipped poly sizes. Consider SUBDIVIDE for safety.");
			}
		}
	}

	private static void DerivePostsIfEmpty(NavMeshInfo nav)
	{
		if (nav.PostsRows.Count == 0 || nav.PostsRows.Any((HashSet<int> r) => r.Count > 0))
		{
			return;
		}
		while (nav.PostsRows.Count < nav.Polys.Count)
		{
			nav.PostsRows.Add(new HashSet<int>());
		}
		short[][] array = NavMeshBuilder.DeriveNeighbors(nav.Polys);
		for (int num = 0; num < nav.Polys.Count && num < nav.PostsRows.Count; num++)
		{
			nav.PostsRows[num].Add(num);
			short[] array2 = array[num];
			foreach (short num3 in array2)
			{
				if (num3 >= 0)
				{
					nav.PostsRows[num].Add(num3);
				}
			}
		}
	}

	private static void RegenerateProximity(NavMeshInfo nav)
	{
		int count = nav.Polys.Count;
		if (count == 1)
		{
			nav.Polys[0].Proximity = null;
			return;
		}
		Vector2[][] array = new Vector2[count][];
		(float, float, float, float)[] array2 = new(float, float, float, float)[count];
		for (int i = 0; i < count; i++)
		{
			NavPoly navPoly = nav.Polys[i];
			array[i] = new Vector2[navPoly.VertexCount];
			float num = float.MaxValue;
			float num2 = float.MaxValue;
			float num3 = float.MinValue;
			float num4 = float.MinValue;
			for (int j = 0; j < navPoly.VertexCount; j++)
			{
				array[i][j] = new Vector2(navPoly.Verts[j].X, navPoly.Verts[j].Z);
				num = MathF.Min(num, navPoly.Verts[j].X);
				num3 = MathF.Max(num3, navPoly.Verts[j].X);
				num2 = MathF.Min(num2, navPoly.Verts[j].Z);
				num4 = MathF.Max(num4, navPoly.Verts[j].Z);
			}
			array2[i] = (num, num2, num3, num4);
		}
		List<(int, double)>[] array3 = new List<(int, double)>[count];
		for (int k = 0; k < count; k++)
		{
			array3[k] = new List<(int, double)>();
		}
		for (int l = 0; l < count; l++)
		{
			for (int m = l + 1; m < count; m++)
			{
				float num5 = Math.Max(Math.Max(array2[l].Item1 - array2[m].Item3, array2[m].Item1 - array2[l].Item3), 0f);
				float num6 = Math.Max(Math.Max(array2[l].Item2 - array2[m].Item4, array2[m].Item2 - array2[l].Item4), 0f);
				if (!((double)num5 * (double)num5 + (double)num6 * (double)num6 >= 100.0))
				{
					double num7 = PolyDistanceXz(array[l], array[m]);
					if (!(num7 >= 10.0))
					{
						array3[l].Add((m, num7));
						array3[m].Add((l, num7));
					}
				}
			}
		}
		double radius = 10.0;
		for (int n = 0; n < 64; n++)
		{
			radius = 10.0 * Math.Pow(0.9, n);
			int num8 = 0;
			for (int num9 = 0; num9 < count; num9++)
			{
				num8 += array3[num9].Count(((int B, double Dist) e) => e.Dist < radius);
			}
			if (num8 <= 163840)
			{
				break;
			}
		}
		for (int num10 = 0; num10 < count; num10++)
		{
			(ushort, ushort)[] array4 = (from e in array3[num10].Select(((int B, double Dist) t) => t)
				where e.Dist < radius
				orderby e.B
				select ((ushort)Math.Floor(e.Dist * 6553.5), (ushort)e.B)).ToArray();
			MsvcSort.Sort(array4);
			nav.Polys[num10].Proximity = array4.Select(((ushort, ushort) e) => (e.Item2, e.Item1)).ToArray();
		}
	}

	private static double PolyDistanceXz(Vector2[] a, Vector2[] b)
	{
		if (PointInPoly(a[0], b) || PointInPoly(b[0], a))
		{
			return 0.0;
		}
		double num = double.MaxValue;
		for (int i = 0; i < a.Length; i++)
		{
			for (int j = 0; j < b.Length; j++)
			{
				double num2 = SegmentDistance(a[i], a[(i + 1) % a.Length], b[j], b[(j + 1) % b.Length]);
				if (num2 < num)
				{
					num = num2;
				}
				if (num == 0.0)
				{
					return 0.0;
				}
			}
		}
		return num;
	}

	private static bool PointInPoly(Vector2 pt, Vector2[] poly)
	{
		bool flag = false;
		int num = 0;
		int num2 = poly.Length - 1;
		while (num < poly.Length)
		{
			if (poly[num].Y > pt.Y != poly[num2].Y > pt.Y && pt.X < (poly[num2].X - poly[num].X) * (pt.Y - poly[num].Y) / (poly[num2].Y - poly[num].Y) + poly[num].X)
			{
				flag = !flag;
			}
			num2 = num++;
		}
		return flag;
	}

	private static double Cross(Vector2 a, Vector2 b, Vector2 c)
	{
		return ((double)c.Y - (double)a.Y) * ((double)b.X - (double)a.X) - ((double)b.Y - (double)a.Y) * ((double)c.X - (double)a.X);
	}

	private static double PointSegmentDistance(Vector2 p, Vector2 a, Vector2 b)
	{
		double num = (double)b.X - (double)a.X;
		double num2 = (double)b.Y - (double)a.Y;
		double num3 = num * num + num2 * num2;
		if (num3 == 0.0)
		{
			return Math.Sqrt(((double)p.X - (double)a.X) * (double)(p.X - a.X) + ((double)p.Y - (double)a.Y) * (double)(p.Y - a.Y));
		}
		double num4 = Math.Clamp((((double)p.X - (double)a.X) * num + ((double)p.Y - (double)a.Y) * num2) / num3, 0.0, 1.0);
		double num5 = (double)a.X + num4 * num;
		double num6 = (double)a.Y + num4 * num2;
		return Math.Sqrt(((double)p.X - num5) * ((double)p.X - num5) + ((double)p.Y - num6) * ((double)p.Y - num6));
	}

	private static double SegmentDistance(Vector2 p1, Vector2 p2, Vector2 p3, Vector2 p4)
	{
		double num = Cross(p3, p4, p1);
		double num2 = Cross(p3, p4, p2);
		double num3 = Cross(p1, p2, p3);
		double num4 = Cross(p1, p2, p4);
		if (((num > 0.0 && num2 < 0.0) || (num < 0.0 && num2 > 0.0)) && ((num3 > 0.0 && num4 < 0.0) || (num3 < 0.0 && num4 > 0.0)))
		{
			return 0.0;
		}
		return Math.Min(Math.Min(PointSegmentDistance(p1, p3, p4), PointSegmentDistance(p2, p3, p4)), Math.Min(PointSegmentDistance(p3, p1, p2), PointSegmentDistance(p4, p1, p2)));
	}

	private static void RegenerateEdgeRegistration(NavMeshInfo nav)
	{
		foreach (NavPoly poly in nav.Polys)
		{
			poly.RegisteredEdges.Clear();
		}
		Vector2[][] hulls = nav.Polys.Select(delegate(NavPoly navPoly)
		{
			Vector2[] array = new Vector2[navPoly.VertexCount];
			for (int i = 0; i < navPoly.VertexCount; i++)
			{
				array[i] = new Vector2(navPoly.Verts[i].X, navPoly.Verts[i].Z);
			}
			return array;
		}).ToArray();
		for (int num = 0; num < nav.Edges.Count; num++)
		{
			NavEdge navEdge = nav.Edges[num];
			Vector2 a = new Vector2(navEdge.A.X, navEdge.A.Z);
			Vector2 b = new Vector2(navEdge.B.X, navEdge.B.Z);
			bool flag = false;
			for (int num2 = 0; num2 < nav.Polys.Count; num2++)
			{
				if (SegmentTouchesPoly(a, b, hulls[num2]))
				{
					nav.Polys[num2].RegisteredEdges.Add(num);
					flag = true;
				}
			}
			if (flag)
			{
				continue;
			}
			int index = 0;
			double num3 = double.MaxValue;
			int p;
			for (p = 0; p < nav.Polys.Count; p++)
			{
				double num4 = hulls[p].Select((Vector2 v, int i) => SegmentDistance(a, b, v, hulls[p][(i + 1) % hulls[p].Length])).Min();
				if (num4 < num3)
				{
					num3 = num4;
					index = p;
				}
			}
			nav.Polys[index].RegisteredEdges.Add(num);
		}
	}

	private static bool SegmentTouchesPoly(Vector2 a, Vector2 b, Vector2[] hull)
	{
		if (PointInPoly(a, hull) || PointInPoly(b, hull))
		{
			return true;
		}
		for (int i = 0; i < hull.Length; i++)
		{
			if (SegmentDistance(a, b, hull[i], hull[(i + 1) % hull.Length]) <= 0.0001)
			{
				return true;
			}
		}
		return false;
	}

	public static void RefreshSymbols(NavMeshInfo nav)
	{
		RegenerateSymbols(nav);
	}

	public static void RemoveEdgeRegistration(NavMeshInfo nav, int edgeIndex)
	{
		foreach (NavPoly poly in nav.Polys)
		{
			poly.RegisteredEdges.Remove(edgeIndex);
			for (int i = 0; i < poly.RegisteredEdges.Count; i++)
			{
				if (poly.RegisteredEdges[i] > edgeIndex)
				{
					poly.RegisteredEdges[i]--;
				}
			}
		}
	}

	public static void ReregisterEdge(NavMeshInfo nav, int edgeIndex)
	{
		foreach (NavPoly poly in nav.Polys)
		{
			poly.RegisteredEdges.Remove(edgeIndex);
		}
		if (nav.Polys.Count == 0)
		{
			return;
		}
		NavEdge navEdge = nav.Edges[edgeIndex];
		Vector2 a = new Vector2(navEdge.A.X, navEdge.A.Z);
		Vector2 b = new Vector2(navEdge.B.X, navEdge.B.Z);
		bool flag = false;
		Vector2[][] hulls = nav.Polys.Select(delegate(NavPoly navPoly)
		{
			Vector2[] array = new Vector2[navPoly.VertexCount];
			for (int i = 0; i < navPoly.VertexCount; i++)
			{
				array[i] = new Vector2(navPoly.Verts[i].X, navPoly.Verts[i].Z);
			}
			return array;
		}).ToArray();
		for (int num = 0; num < nav.Polys.Count; num++)
		{
			if (SegmentTouchesPoly(a, b, hulls[num]))
			{
				InsertAscending(nav.Polys[num].RegisteredEdges, edgeIndex);
				flag = true;
			}
		}
		if (flag)
		{
			return;
		}
		int index = 0;
		double num2 = double.MaxValue;
		int p;
		for (p = 0; p < nav.Polys.Count; p++)
		{
			double num3 = hulls[p].Select((Vector2 v, int i) => SegmentDistance(a, b, v, hulls[p][(i + 1) % hulls[p].Length])).Min();
			if (num3 < num2)
			{
				num2 = num3;
				index = p;
			}
		}
		InsertAscending(nav.Polys[index].RegisteredEdges, edgeIndex);
	}

	private static void InsertAscending(List<long> list, long value)
	{
		int num = list.BinarySearch(value);
		if (num < 0)
		{
			list.Insert(~num, value);
		}
	}

	private static void RegenerateSymbols(NavMeshInfo nav)
	{
		List<ulong> list = new List<ulong>();
		foreach (NavEdge edge in nav.Edges)
		{
			if (edge.SidA != 0L && !list.Contains(edge.SidA))
			{
				list.Add(edge.SidA);
			}
			if (edge.SidB != 0L && !list.Contains(edge.SidB))
			{
				list.Add(edge.SidB);
			}
		}
		foreach (ulong symbol in nav.Symbols)
		{
			if (!list.Contains(symbol))
			{
				list.Add(symbol);
			}
		}
		nav.Symbols = list;
	}

	private static void RegenerateGridScale(NavMeshInfo nav)
	{
		(Vector3 Pos, Vector3 Neg, Vector3 Lo, Vector3 Hi) tuple = NavMeshBuilder.DeriveAabb(nav.Polys);
		Vector3 item = tuple.Lo;
		Vector3 item2 = tuple.Hi;
		nav.GridScale = new Vector3(Scale((double)item2.X - (double)item.X), (float)Math.Min(1.0 / Math.Max((double)item2.Y - (double)item.Y, 1E-06), 10.0), Scale((double)item2.Z - (double)item.Z));
		static float Scale(double extent)
		{
			if (extent <= 0.0)
			{
				return 10f;
			}
			return (float)Math.Min((double)Math.Max(1, (int)Math.Round(extent / 8.0)) / extent, 10.0);
		}
	}

	private static void RegenerateHeightmap(NavMeshInfo nav)
	{
		(Vector3 Pos, Vector3 Neg, Vector3 Lo, Vector3 Hi) tuple = NavMeshBuilder.DeriveAabb(nav.Polys);
		Vector3 item = tuple.Pos;
		Vector3 item2 = tuple.Neg;
		Vector3 item3 = tuple.Lo;
		Vector3 item4 = tuple.Hi;
		Vector3 worldPosition = nav.WorldPosition;
		double num = Math.Floor(((double)worldPosition.X + (double)item2.X - 1.0) * 2.0) / 2.0;
		double num2 = Math.Floor(((double)worldPosition.Z + (double)item2.Z - 1.0) * 2.0) / 2.0;
		int num3 = (int)Math.Ceiling(((double)worldPosition.X + (double)item.X + 1.0 - num) * 2.0 - 1E-09);
		int num4 = (int)Math.Ceiling(((double)worldPosition.Z + (double)item.Z + 1.0 - num2) * 2.0 - 1E-09);
		if (num3 > 2048 || num4 > 2048)
		{
			throw new InvalidDataException($"Nav mesh '{nav.Name}' spans {(double)num3 / 2.0:F0}x{(double)num4 / 2.0:F0} metres - too large for its heightmap. A poly was probably moved far away from the rest; move it back or delete it.");
		}
		if ((double)(item4.Y - item3.Y) > 19.32)
		{
			Log.Warn($"Nav mesh '{nav.Name}' spans {item4.Y - item3.Y:F1}m vertically - beyond the heightmap format's ~19m range; heights above the limit will clamp.");
		}
		NavHeightmap heightmap = nav.Heightmap;
		heightmap.OriginX = (float)(num - (double)worldPosition.X);
		heightmap.OriginY = item3.Y - 1f;
		heightmap.OriginZ = (float)(num2 - (double)worldPosition.Z);
		heightmap.Width = num3;
		heightmap.Height = num4;
		heightmap.Texels = new byte[num3 * num4];
		int num5 = (num3 + 63) / 64 * 8;
		heightmap.CoverageMask = new byte[num4 * num5];
		heightmap.StanceMask = new byte[num4 * num5];
		bool[] array = nav.Polys.Select((NavPoly p) => p.OptionsIdx >= 0 && p.OptionsIdx < nav.OptionSets.Count && nav.OptionSets[p.OptionsIdx].Any((NavOptionEntry o) => o.Key == 5856872259643944529L)).ToArray();
		Vector2[][] hulls = nav.Polys.Select(delegate(NavPoly p)
		{
			Vector2[] array2 = new Vector2[p.VertexCount];
			for (int i = 0; i < p.VertexCount; i++)
			{
				array2[i] = new Vector2(p.Verts[i].X, p.Verts[i].Z);
			}
			return array2;
		}).ToArray();
		for (int num6 = 0; num6 < num4; num6++)
		{
			for (int num7 = 0; num7 < num3; num7++)
			{
				float x = (float)((double)heightmap.OriginX + ((double)num7 + 0.5) * 0.5);
				float y = (float)((double)heightmap.OriginZ + ((double)num6 + 0.5) * 0.5);
				if (CoveredBySome(new Vector2(x, y), out var polyIndex, out var y2))
				{
					int value = (int)Math.Round((double)(y2 - heightmap.OriginY) / 0.08);
					heightmap.Texels[num6 * num3 + num7] = (byte)Math.Clamp(value, 1, 255);
					if (array[polyIndex])
					{
						heightmap.StanceMask[num6 * num5 + (num7 >> 3)] |= (byte)(1 << (num7 & 7));
					}
				}
				bool flag = true;
				for (int num8 = 0; num8 < 4 && flag; num8++)
				{
					Vector2 cornerPt = new Vector2(heightmap.OriginX + (float)(num7 + (num8 & 1)) * 0.5f, heightmap.OriginZ + (float)(num6 + (num8 >> 1)) * 0.5f);
					flag = hulls.Any((Vector2[] h) => PointInPoly(cornerPt, h) || OnHullBoundary(cornerPt, h));
				}
				if (flag)
				{
					heightmap.CoverageMask[num6 * num5 + (num7 >> 3)] |= (byte)(1 << (num7 & 7));
				}
			}
		}
		uint val = (uint)Math.Ceiling(((double)item4.Y + 2.7 - (double)heightmap.OriginY) / 0.08);
		byte val2 = (byte)((heightmap.Texels.Length != 0) ? heightmap.Texels.Max() : 0);
		heightmap.MaxValue = Math.Clamp(Math.Max(val, val2), 39u, 255u);
		bool CoveredBySome(Vector2 pt, out int reference, out float reference2)
		{
			for (int i = 0; i < hulls.Length; i++)
			{
				if (PointInPoly(pt, hulls[i]) || OnHullBoundary(pt, hulls[i]))
				{
					reference = i;
					reference2 = SurfaceY(nav.Polys[i], pt);
					return true;
				}
			}
			reference = -1;
			reference2 = 0f;
			return false;
		}
	}

	private static bool OnHullBoundary(Vector2 pt, Vector2[] hull)
	{
		for (int i = 0; i < hull.Length; i++)
		{
			if (PointSegmentDistance(pt, hull[i], hull[(i + 1) % hull.Length]) <= 0.0001)
			{
				return true;
			}
		}
		return false;
	}

	private static float SurfaceY(NavPoly poly, Vector2 pt)
	{
		int num = Math.Clamp((int)poly.VertexCount, 3, 4);
		double num2 = poly.Verts[0].Y;
		for (int i = 1; i + 1 < num; i++)
		{
			Vector3 vector = poly.Verts[0];
			Vector3 vector2 = poly.Verts[i];
			Vector3 vector3 = poly.Verts[i + 1];
			double num3 = ((double)vector2.Z - (double)vector3.Z) * (double)(vector.X - vector3.X) + ((double)vector3.X - (double)vector2.X) * (double)(vector.Z - vector3.Z);
			if (!(Math.Abs(num3) < 1E-12))
			{
				double num4 = (((double)vector2.Z - (double)vector3.Z) * (double)(pt.X - vector3.X) + ((double)vector3.X - (double)vector2.X) * (double)(pt.Y - vector3.Z)) / num3;
				double num5 = (((double)vector3.Z - (double)vector.Z) * (double)(pt.X - vector3.X) + ((double)vector.X - (double)vector3.X) * (double)(pt.Y - vector3.Z)) / num3;
				double num6 = 1.0 - num4 - num5;
				num2 = num4 * (double)vector.Y + num5 * (double)vector2.Y + num6 * (double)vector3.Y;
				if (num4 >= -0.05 && num5 >= -0.05 && num6 >= -0.05)
				{
					break;
				}
			}
		}
		return (float)num2;
	}
}
