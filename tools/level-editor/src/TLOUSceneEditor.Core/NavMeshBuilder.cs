using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Text;

namespace TLOUSceneEditor.Core;

public static class NavMeshBuilder
{
	public const ulong StanceKey = 5856872259643944529uL;

	private static int Align16(int x)
	{
		return (x + 15) & -16;
	}

	public static NavBuildResult Build(NavMeshInfo nav, uint baseOffset)
	{
		NavBuildResult result = new NavBuildResult();
		List<NavPoly> polys = nav.Polys;
		int count = polys.Count;
		int count2 = nav.Links.Count;
		int count3 = nav.Edges.Count;
		NavHeightmap heightmap = nav.Heightmap;
		if (count == 0)
		{
			throw new InvalidDataException("Nav mesh '" + nav.Name + "' has no polys - a mesh cannot be exported empty.");
		}
		for (int i = 0; i < count; i++)
		{
			if (polys[i].OptionsIdx < 0 || polys[i].OptionsIdx >= nav.OptionSets.Count)
			{
				throw new InvalidDataException($"Nav mesh '{nav.Name}' poly {i}: options index {polys[i].OptionsIdx} is outside 0..{nav.OptionSets.Count - 1}.");
			}
			foreach (long registeredEdge in polys[i].RegisteredEdges)
			{
				if (registeredEdge < 0 || registeredEdge >= count3)
				{
					throw new InvalidDataException($"Nav mesh '{nav.Name}' poly {i}: registered edge {registeredEdge} is outside 0..{count3 - 1}.");
				}
			}
		}
		short[][] array = DeriveNeighbors(polys);
		(byte[] Flags, short[] LinkIdx) tuple = DeriveFlags(nav);
		byte[] item = tuple.Flags;
		short[] item2 = tuple.LinkIdx;
		(Vector3 Pos, Vector3 Neg, Vector3 Lo, Vector3 Hi) tuple2 = DeriveAabb(polys);
		Vector3 item3 = tuple2.Pos;
		Vector3 item4 = tuple2.Neg;
		Vector3 item5 = tuple2.Lo;
		Vector3 item6 = tuple2.Hi;
		int num = 288 + LinkSizeTotal(count2);
		int num2 = num + 16;
		int num3 = num2 + 128 * count;
		int num4 = num3 + 64 * count3;
		int num5 = num4 + 8 * (nav.Symbols.Count + 1);
		int[] array2 = new int[count];
		int num6 = num5;
		for (int j = 0; j < count; j++)
		{
			array2[j] = num6;
			num6 += 16 * (polys[j].RegisteredEdges.Count + 1);
		}
		int num7 = Align16(num6);
		int num8 = (count + 7) / 8;
		int num9 = (int)Math.Min((long)count * (long)num8, 8192L);
		int num10 = num7 + num9;
		int num11 = Align16(num10 + Encoding.UTF8.GetByteCount(nav.Name) + 1);
		double num12 = Math.Floor(((double)nav.WorldPosition.X + (double)Neg(item3).X - 1.0) * 2.0) / 2.0;
		double num13 = Math.Floor(((double)nav.WorldPosition.Z + (double)Neg(item3).Z - 1.0) * 2.0) / 2.0;
		int num14 = (int)Math.Ceiling(((double)nav.WorldPosition.X + (double)item3.X + 1.0 - num12) * 2.0 - 1E-09);
		int num15 = (int)Math.Ceiling(((double)nav.WorldPosition.Z + (double)item3.Z + 1.0 - num13) * 2.0 - 1E-09);
		if (heightmap.Texels.Length != num14 * num15)
		{
			throw new InvalidDataException($"Nav mesh '{nav.Name}': heightmap is stale ({heightmap.Width}x{heightmap.Height} vs derived {num14}x{num15}) - regenerate baked data before export.");
		}
		int num16 = (num14 + 63) / 64 * 64;
		int num17 = num16 / 8;
		int num18 = Align16(num11 + 64 + num14 * num15);
		int num19 = Align16(num18 + num15 * num17);
		int num20 = num19 + num15 * num17;
		MemoryStream ms = new MemoryStream();
		BinaryWriter bw;
		try
		{
			bw = new BinaryWriter(ms);
			try
			{
				bw.Write(1315010125u);
				bw.Write(17u);
				bw.Write(count);
				bw.Write((uint)count2);
				bw.Write(NavMeshInfo.Sid(nav.Name));
				bw.Write(0uL);
				bw.Write(0uL);
				bw.Write(0uL);
				PtrField(num10);
				PtrField(num2);
				WriteVector3(bw, item3);
				bw.Write(new byte[20]);
				WriteVector3(bw, item4);
				bw.Write((uint)num9);
				WriteVector3(bw, nav.GridScale);
				bw.Write((short)count);
				bw.Write((short)num8);
				PtrField(num7);
				bw.Write((uint)Math.Max(1.0, Math.Round((double)nav.GridScale.X * ((double)item6.X - (double)item5.X))));
				bw.Write(1u);
				bw.Write((uint)Math.Max(1.0, Math.Round((double)nav.GridScale.Z * ((double)item6.Z - (double)item5.Z))));
				bw.Write(new byte[12]);
				PtrField(num11);
				PtrField(num20);
				PtrField(num3);
				PtrField(num4);
				PtrField(num);
				bw.Write((uint)count3);
				bw.Write((uint)nav.OptionSets.Count);
				if (ms.Position != 208)
				{
					throw new InvalidDataException("nav header size drift");
				}
				bw.Write(new byte[72]);
				foreach (NavLink link in nav.Links)
				{
					bw.Write(link.Sid);
					bw.Write(0uL);
					bw.Write(0uL);
					bw.Write(link.PolyA);
					bw.Write(link.PolyB);
					bw.Write(-1);
				}
				bw.Write(0uL);
				WriteVector3(bw, nav.WorldPosition);
				bw.Write(1f);
				for (int k = 0; k < count; k++)
				{
					NavPoly navPoly = polys[k];
					bw.Write((short)k);
					bw.Write((short)0);
					bw.Write(item2[k]);
					bw.Write(navPoly.VertexCount);
					bw.Write(item[k]);
					bw.Write(0uL);
					PtrField(array2[k]);
					if (navPoly.Proximity == null)
					{
						bw.Write(0uL);
					}
					else
					{
						result.ProximityFields.Add(((int)ms.Position, k));
						bw.Write(0uL);
					}
					for (int l = 0; l < 4; l++)
					{
						bw.Write(array[k][l]);
					}
					bw.Write(0uL);
					bw.Write(1f);
					for (int m = 0; m < 4; m++)
					{
						WriteVector3(bw, (m < navPoly.VertexCount) ? navPoly.Verts[m] : navPoly.Verts[0]);
					}
					bw.Write(navPoly.OptionsIdx);
					bw.Write((short)0);
					bw.Write(0uL);
					bw.Write(0uL);
					bw.Write(0uL);
				}
				foreach (NavEdge edge in nav.Edges)
				{
					WriteVector3(bw, edge.A);
					bw.Write(0f);
					WriteVector3(bw, edge.B);
					bw.Write(0f);
					bw.Write(edge.SidA);
					bw.Write(edge.SidB);
					bw.Write(edge.XzLength);
					bw.Write((edge.SidA == 0) ? ((byte)1) : ((byte)0));
					bw.Write((edge.SidB == 0) ? ((byte)1) : ((byte)0));
					bw.Write(edge.Flag);
					bw.Write(new byte[9]);
				}
				foreach (ulong symbol in nav.Symbols)
				{
					bw.Write(symbol);
				}
				bw.Write(0uL);
				foreach (NavPoly item7 in polys)
				{
					foreach (long registeredEdge2 in item7.RegisteredEdges)
					{
						bw.Write(registeredEdge2);
						bw.Write(0L);
					}
					bw.Write(-1L);
					bw.Write(0L);
				}
				bw.Write(new byte[num7 - ms.Position]);
				byte[] array3 = new byte[num9];
				int num21 = ((num8 > 0) ? Math.Min(nav.PostsRows.Count, num9 / num8) : 0);
				for (int n = 0; n < num21; n++)
				{
					foreach (int item8 in nav.PostsRows[n])
					{
						if (item8 >= 0 && item8 < count)
						{
							array3[n * num8 + (item8 >> 3)] |= (byte)(128 >> (item8 & 7));
						}
					}
				}
				bw.Write(array3);
				bw.Write(Encoding.UTF8.GetBytes(nav.Name));
				bw.Write((byte)0);
				bw.Write(new byte[num11 - ms.Position]);
				bw.Write(heightmap.OriginX);
				bw.Write(heightmap.OriginY);
				bw.Write(heightmap.OriginZ);
				bw.Write(1f);
				bw.Write(num14);
				bw.Write(num15);
				bw.Write(heightmap.MaxValue);
				bw.Write(num14 * num15);
				bw.Write((ulong)num16);
				PtrField(num18);
				PtrField(num19);
				result.TexPointerFieldOffset = (int)ms.Position;
				bw.Write(0uL);
				bw.Write(heightmap.Texels);
				bw.Write(new byte[num18 - ms.Position]);
				bw.Write(heightmap.CoverageMask);
				bw.Write(new byte[num19 - ms.Position]);
				bw.Write(heightmap.StanceMask);
				if (ms.Position != num20)
				{
					throw new InvalidDataException("nav heightmap size drift");
				}
				WriteOptionSets(nav, bw, ms, baseOffset, result);
				result.Blob = ms.ToArray();
				return result;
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
		void PtrField(int targetBlobOffset)
		{
			result.InBlobRelocOffsets.Add((int)ms.Position);
			bw.Write((ulong)(baseOffset + targetBlobOffset));
		}
	}

	private static void WriteOptionSets(NavMeshInfo nav, BinaryWriter bw, MemoryStream ms, ulong baseOffset, NavBuildResult result)
	{
		long position = ms.Position;
		for (int i = 0; i < nav.OptionSets.Count; i++)
		{
			Reloc();
			bw.Write(0uL);
		}
		AlignTo(16);
		long[] array = new long[nav.OptionSets.Count];
		long position2 = ms.Position;
		for (int j = 0; j < nav.OptionSets.Count; j++)
		{
			AlignTo(16);
			array[j] = ms.Position;
			Reloc();
			bw.Write((ulong)((long)baseOffset + array[j] + 16));
			List<NavOptionEntry> list = nav.OptionSets[j];
			bw.Write((ulong)list.Count);
			long position3 = ms.Position;
			bw.Write(new byte[16 * list.Count]);
			long[] array2 = new long[list.Count];
			for (int k = 0; k < list.Count; k++)
			{
				NavOptionEntry navOptionEntry = list[k];
				long num = (array2[k] = ms.Position);
				switch (navOptionEntry.Type)
				{
				case 1:
				case 4:
					bw.Write(navOptionEntry.Type);
					bw.Write((ushort)4);
					bw.Write(0u);
					Reloc();
					bw.Write((ulong)((long)baseOffset + num + 16));
					bw.Write(navOptionEntry.Raw, 0, 4);
					position2 = ms.Position;
					AlignTo(8);
					break;
				case 13:
					bw.Write(navOptionEntry.Type);
					bw.Write((ushort)4);
					bw.Write(0u);
					Reloc();
					bw.Write((ulong)((long)baseOffset + num + 16));
					bw.Write(navOptionEntry.Sid);
					position2 = ms.Position;
					break;
				case 5:
				{
					byte[] bytes = Encoding.UTF8.GetBytes(navOptionEntry.Str);
					bw.Write(navOptionEntry.Type);
					bw.Write((ushort)bytes.Length);
					bw.Write(0u);
					Reloc();
					bw.Write((ulong)((long)baseOffset + num + 16));
					Reloc();
					bw.Write((ulong)((long)baseOffset + num + 24));
					bw.Write(bytes);
					bw.Write((byte)0);
					position2 = ms.Position;
					AlignTo(8);
					break;
				}
				case 8:
				{
					ulong value = (ulong)(((long)baseOffset + num + 16 + 15) & -16);
					bw.Write(navOptionEntry.Type);
					bw.Write((ushort)16);
					bw.Write(0u);
					Reloc();
					bw.Write(value);
					AlignTo(16);
					bw.Write(navOptionEntry.Raw, 0, 16);
					position2 = ms.Position;
					break;
				}
				default:
					throw new InvalidDataException($"Nav mesh '{nav.Name}': unknown option value type {navOptionEntry.Type}.");
				}
			}
			long position4 = ms.Position;
			for (int l = 0; l < list.Count; l++)
			{
				ms.Position = position3 + 16 * l;
				bw.Write(list[l].Key);
				Reloc();
				bw.Write(baseOffset + (ulong)array2[l]);
			}
			ms.Position = position4;
		}
		long position5 = ms.Position;
		for (int m = 0; m < nav.OptionSets.Count; m++)
		{
			ms.Position = position + 8 * m;
			bw.Write(baseOffset + (ulong)array[m]);
		}
		ms.Position = position5;
		ms.SetLength(position2);
		ms.Position = position2;
		void AlignTo(int boundary)
		{
			while ((ulong)((long)baseOffset + ms.Position) % (ulong)boundary != 0L)
			{
				bw.Write((byte)0);
			}
		}
		void Reloc()
		{
			result.InBlobRelocOffsets.Add((int)ms.Position);
		}
	}

	public static byte[] BuildProximityRecord((ushort Id, ushort Quant)[] pairs)
	{
		byte[] array = new byte[4 * (pairs.Length + 1)];
		for (int i = 0; i < pairs.Length; i++)
		{
			BitConverter.GetBytes(pairs[i].Id).CopyTo(array, 4 * i);
			BitConverter.GetBytes(pairs[i].Quant).CopyTo(array, 4 * i + 2);
		}
		int num = array.Length - 4;
		int num2 = array.Length - 3;
		int num3 = array.Length - 2;
		byte b;
		array[^1] = (b = byte.MaxValue);
		array[num] = (array[num2] = (array[num3] = b));
		return array;
	}

	public static byte[] BuildTexPayload(NavMeshInfo nav)
	{
		byte[] array = new byte[16 + nav.Heightmap.Texels.Length];
		nav.Heightmap.Texels.CopyTo(array, 16);
		return array;
	}

	private static int LinkSizeTotal(int numLinks)
	{
		return 32 * numLinks;
	}

	public static short[][] DeriveNeighbors(List<NavPoly> polys)
	{
		Dictionary<(Vector3, Vector3), List<int>> dictionary = new Dictionary<(Vector3, Vector3), List<int>>();
		for (int i = 0; i < polys.Count; i++)
		{
			NavPoly navPoly = polys[i];
			for (int j = 0; j < navPoly.VertexCount; j++)
			{
				(Vector3, Vector3) key = Key(navPoly.Verts[j], navPoly.Verts[(j + 1) % navPoly.VertexCount]);
				if (!dictionary.TryGetValue(key, out var value))
				{
					value = (dictionary[key] = new List<int>());
				}
				value.Add(i);
			}
		}
		short[][] array = new short[polys.Count][];
		for (int k = 0; k < polys.Count; k++)
		{
			NavPoly navPoly2 = polys[k];
			short[] array2 = new short[4] { -1, -1, -1, -1 };
			for (int l = 0; l < navPoly2.VertexCount; l++)
			{
				foreach (int item in dictionary[Key(navPoly2.Verts[l], navPoly2.Verts[(l + 1) % navPoly2.VertexCount])])
				{
					if (item != k)
					{
						array2[l] = (short)item;
						break;
					}
				}
			}
			array[k] = array2;
		}
		return array;
		static (Vector3, Vector3) Key(Vector3 ra, Vector3 rb)
		{
			Vector3 vector = Norm(ra);
			Vector3 vector2 = Norm(rb);
			if (!(vector.X > vector2.X) && (vector.X != vector2.X || (!(vector.Y > vector2.Y) && (vector.Y != vector2.Y || !(vector.Z > vector2.Z)))))
			{
				return (vector, vector2);
			}
			return (vector2, vector);
		}
		static Vector3 Norm(Vector3 v)
		{
			return new Vector3((v.X == 0f) ? 0f : v.X, (v.Y == 0f) ? 0f : v.Y, (v.Z == 0f) ? 0f : v.Z);
		}
	}

	private static (byte[] Flags, short[] LinkIdx) DeriveFlags(NavMeshInfo nav)
	{
		byte[] array = new byte[nav.Polys.Count];
		short[] array2 = new short[nav.Polys.Count];
		for (int i = 0; i < nav.Polys.Count; i++)
		{
			byte b = 1;
			short optionsIdx = nav.Polys[i].OptionsIdx;
			if (optionsIdx >= 0 && optionsIdx < nav.OptionSets.Count && nav.OptionSets[optionsIdx].Any((NavOptionEntry o) => o.Key == 5856872259643944529L))
			{
				b |= 2;
			}
			array[i] = b;
			array2[i] = -1;
		}
		for (int num = 0; num < nav.Links.Count; num++)
		{
			NavLink navLink = nav.Links[num];
			if (navLink.PolyA < array.Length)
			{
				array[navLink.PolyA] = 33;
				array2[navLink.PolyA] = (short)num;
			}
			if (navLink.PolyB < array.Length)
			{
				array[navLink.PolyB] = 65;
				array2[navLink.PolyB] = (short)num;
			}
		}
		return (Flags: array, LinkIdx: array2);
	}

	private static Vector3 Neg(Vector3 pos)
	{
		return new Vector3((pos.X == 0f) ? 0f : (0f - pos.X), (pos.Y == 0f) ? 0f : (0f - pos.Y), (pos.Z == 0f) ? 0f : (0f - pos.Z));
	}

	public static (Vector3 Pos, Vector3 Neg, Vector3 Lo, Vector3 Hi) DeriveAabb(List<NavPoly> polys)
	{
		Vector3 vector = new Vector3(float.MaxValue);
		Vector3 vector2 = new Vector3(float.MinValue);
		foreach (NavPoly poly in polys)
		{
			for (int i = 0; i < poly.VertexCount; i++)
			{
				vector = Vector3.Min(vector, poly.Verts[i]);
				vector2 = Vector3.Max(vector2, poly.Verts[i]);
			}
		}
		Vector3 vector3 = new Vector3((float)(((double)vector2.X - (double)vector.X) / 2.0), (float)(((double)vector2.Y - (double)vector.Y) / 2.0), (float)(((double)vector2.Z - (double)vector.Z) / 2.0));
		return (Pos: vector3, Neg: Neg(vector3), Lo: vector, Hi: vector2);
	}

	private static void WriteVector3(BinaryWriter bw, Vector3 v)
	{
		bw.Write(v.X);
		bw.Write(v.Y);
		bw.Write(v.Z);
	}
}
