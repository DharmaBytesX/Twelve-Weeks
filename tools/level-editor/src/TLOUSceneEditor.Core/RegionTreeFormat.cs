using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Text;

namespace TLOUSceneEditor.Core;

public static class RegionTreeFormat
{
	public class RegionTreeBuildResult
	{
		public byte[] Span = Array.Empty<byte>();

		public List<int> RelocOffsets = new List<int>();
	}

	private sealed class RecordLayout
	{
		public uint Start;

		public uint Body;

		public uint Dict;

		public uint Entries;

		public uint Strings;

		public uint Corners;

		public uint End;

		public uint? Aux;

		public List<uint> Boxes = new List<uint>();
	}

	public class CellEntry
	{
		public ulong ClassSid;

		public List<int> RegionIndices = new List<int>();
	}

	private const ulong KindInt = 262145uL;

	private const ulong KindSid = 262157uL;

	private const uint F32One = 1065353216u;

	public static RegionTreeInfo Parse(List<byte[]> pages, Dictionary<(int Page, uint Offset), int> relocTargets, int page, uint dataOffset, uint size, string itemName)
	{
		byte[] buffer = pages[page];
		if (dataOffset > buffer.Length || size > buffer.Length - dataOffset)
		{
			throw new InvalidDataException("REGION_TREE '" + itemName + "': span out of bounds.");
		}
		Dictionary<uint, uint> pointers = new Dictionary<uint, uint>();
		foreach (KeyValuePair<(int, uint), int> relocTarget in relocTargets)
		{
			relocTarget.Deconstruct(out var key, out var value);
			(int, uint) tuple = key;
			int item = tuple.Item1;
			uint item2 = tuple.Item2;
			int num = value;
			if (item == page && item2 >= dataOffset && item2 < dataOffset + size)
			{
				if (num != page)
				{
					throw new InvalidDataException($"REGION_TREE: cross-page pointer at +0x{item2 - dataOffset:X}.");
				}
				ulong num2 = BitConverter.ToUInt64(buffer, (int)item2);
				if (num2 < dataOffset || num2 - dataOffset > size)
				{
					throw new InvalidDataException($"REGION_TREE: pointer target outside span at +0x{item2 - dataOffset:X}.");
				}
				pointers[item2 - dataOffset] = (uint)(num2 - dataOffset);
			}
		}
		Req(pointers.TryGetValue(0u, out var value2), "no root pointer");
		List<uint> list = new List<uint>();
		uint num3;
		uint value3;
		for (num3 = 8u; pointers.TryGetValue(num3, out value3); num3 += 8)
		{
			list.Add(value3);
		}
		Req(list.Count > 0 && U(num3) == 0, "bad directory");
		RegionTreeInfo regionTreeInfo = new RegionTreeInfo();
		List<uint> list2 = list.Append(value2).ToList();
		for (int i = 0; i < list.Count; i++)
		{
			regionTreeInfo.Regions.Add(ParseRecord(list[i], list2[i + 1]));
		}
		regionTreeInfo.GridOrigin = new Vector3(F(value2), F(value2 + 4), F(value2 + 8));
		Req(U32(value2 + 12) == 1065353216, "grid origin w");
		regionTreeInfo.GridSize = new Vector3(F(value2 + 16), F(value2 + 20), F(value2 + 24));
		Req(U32(value2 + 28) == 1065353216, "grid size w");
		regionTreeInfo.GridDimX = (int)U32(value2 + 32);
		regionTreeInfo.GridDimY = (int)U32(value2 + 36);
		regionTreeInfo.GridDimZ = (int)U32(value2 + 40);
		return regionTreeInfo;
		string CStr(uint off)
		{
			int num4 = Array.IndexOf(buffer, (byte)0, (int)(dataOffset + off));
			return Encoding.UTF8.GetString(buffer, (int)(dataOffset + off), num4 - (int)(dataOffset + off));
		}
		float F(uint off)
		{
			return BitConverter.ToSingle(buffer, (int)(dataOffset + off));
		}
		int I(uint off)
		{
			return BitConverter.ToInt32(buffer, (int)(dataOffset + off));
		}
		RegionFace ParseFace(uint fo)
		{
			RegionFace regionFace = new RegionFace();
			for (int j = 0; j < 3; j++)
			{
				for (int k = 0; k < 3; k++)
				{
					regionFace.Rot[j * 3 + k] = F(fo + (uint)(16 * j + 4 * k));
				}
			}
			regionFace.Trans = new Vector3(F(fo + 48), F(fo + 52), F(fo + 56));
			for (int l = 0; l < 8; l++)
			{
				regionFace.Quad[l] = F(fo + 80 + (uint)(4 * l));
			}
			return regionFace;
		}
		RegionInfo ParseRecord(uint R, uint end)
		{
			Req(pointers.TryGetValue(R, out var value4), $"record +0x{R:X}: no name ptr");
			RegionInfo regionInfo = new RegionInfo
			{
				Name = CStr(value4)
			};
			Req(U(R + 8) == NavMeshInfo.Sid(regionInfo.Name), "'" + regionInfo.Name + "': sid != FNV(name)");
			uint num4 = U32(R + 104);
			uint num5 = U32(R + 108);
			bool condition = num4 - 1 <= 1;
			Req(condition, $"'{regionInfo.Name}': shape type {num4}");
			Req(pointers.TryGetValue(R + 48, out var value5) && value5 == R + 128, "'" + regionInfo.Name + "': body ptr");
			uint num6 = R + 128;
			if (num4 == 1)
			{
				uint num7 = value5;
				while (true)
				{
					uint value6;
					bool flag = pointers.TryGetValue(num7, out value6);
					ulong num8 = U(num7 + 16);
					int num9 = (int)((num8 >> 16) & 0xFFFF);
					Req((num8 & 0xFFFF) == 1, "'" + regionInfo.Name + "': chunk header");
					List<RegionFace> list3 = new List<RegionFace>();
					for (int j = 0; j < num9; j++)
					{
						list3.Add(ParseFace(num7 + 32 + (uint)(j * 112)));
					}
					regionInfo.Volumes.Add(list3);
					num6 = num7 + 32 + (uint)(112 * num9);
					if (!flag)
					{
						break;
					}
					num7 = value6;
				}
			}
			else
			{
				regionInfo.IsPoint = true;
				regionInfo.PointPos = new Vector3(F(value5 + 32), F(value5 + 36), F(value5 + 40));
				regionInfo.PointQuat = new Quaternion(F(value5 + 48), F(value5 + 52), F(value5 + 56), F(value5 + 60));
				regionInfo.PointRadius = F(value5 + 64);
				num6 = value5 + 72;
			}
			if (pointers.TryGetValue(R + 64, out var value7))
			{
				num6 = value7 + 40;
			}
			Req(pointers.TryGetValue(R + 80, out var value8) && value8 == num6, "'" + regionInfo.Name + "': dict placement");
			Req(pointers.TryGetValue(value8, out var value9) && value9 == value8 + 16, "'" + regionInfo.Name + "': dict entries");
			int num10 = (int)U(value8 + 8);
			for (int k = 0; k < num10; k++)
			{
				ulong key2 = U(value9 + (uint)(16 * k));
				Req(pointers.TryGetValue(value9 + (uint)(16 * k + 8), out var value10), $"'{regionInfo.Name}': tag box {k}");
				ulong num11 = U(value10);
				Req(pointers.TryGetValue(value10 + 8, out var value11) && value11 == value10 + 16, $"'{regionInfo.Name}': tag payload {k}");
				switch (num11)
				{
				case 262157uL:
					regionInfo.Tags.Add(new RegionTag
					{
						Key = key2,
						IsSid = true,
						Sid = U(value11)
					});
					break;
				case 262145uL:
					regionInfo.Tags.Add(new RegionTag
					{
						Key = key2,
						IsSid = false,
						Int = I(value11)
					});
					break;
				default:
					throw new InvalidDataException($"REGION_TREE '{itemName}': tag typecode 0x{num11:X}");
				}
			}
			Req(pointers.TryGetValue(R + 88, out var value12) && value12 == end - 16 * num5, "'" + regionInfo.Name + "': corner array");
			for (int l = 0; l < num5; l++)
			{
				regionInfo.Corners.Add(new Vector3(F(value12 + (uint)(16 * l)), F(value12 + (uint)(16 * l + 4)), F(value12 + (uint)(16 * l + 8))));
			}
			return regionInfo;
		}
		void Req(bool condition, string message)
		{
			if (!condition)
			{
				throw new InvalidDataException("REGION_TREE '" + itemName + "': " + message);
			}
		}
		ulong U(uint off)
		{
			return BitConverter.ToUInt64(buffer, (int)(dataOffset + off));
		}
		uint U32(uint off)
		{
			return BitConverter.ToUInt32(buffer, (int)(dataOffset + off));
		}
	}

	private static uint Align(uint baseOffset, uint pos, uint n)
	{
		return ((baseOffset + pos + n - 1) & ~(n - 1)) - baseOffset;
	}

	private static List<RegionTag> SortedTags(RegionInfo region)
	{
		return region.Tags.OrderBy((RegionTag t) => t.Key).ToList();
	}

	private static RecordLayout PlanRecord(RegionInfo region, uint start, uint baseOffset)
	{
		RecordLayout recordLayout = new RecordLayout
		{
			Start = start
		};
		uint num = start + 128;
		recordLayout.Body = start + 128;
		if (!region.IsPoint)
		{
			foreach (List<RegionFace> volume in region.Volumes)
			{
				num += (uint)(32 + 112 * volume.Count);
			}
		}
		else
		{
			num += 72;
		}
		List<RegionTag> list = SortedTags(region);
		if (list.Any((RegionTag t) => t.Key == 14848776067067198830uL))
		{
			recordLayout.Aux = num;
			num += 40;
		}
		recordLayout.Dict = num;
		num = (recordLayout.Entries = num + 16) + (uint)(16 * list.Count);
		foreach (RegionTag item in list)
		{
			num = Align(baseOffset, num, 8u);
			recordLayout.Boxes.Add(num);
			num += (uint)(16 + (item.IsSid ? 8 : 4));
		}
		recordLayout.Strings = num;
		uint byteCount = (uint)Encoding.UTF8.GetByteCount(region.Name);
		num += 2 * (byteCount + 1) + 1;
		recordLayout.Corners = Align(baseOffset, num, 16u);
		recordLayout.End = recordLayout.Corners + (uint)(16 * region.Corners.Count);
		return recordLayout;
	}

	public static RegionTreeBuildResult Build(RegionTreeInfo tree, uint baseOffset)
	{
		if (tree.Regions.Count == 0)
		{
			throw new InvalidDataException("REGION_TREE cannot be built with zero regions.");
		}
		List<RegionInfo> regions = tree.Regions;
		uint num = Align(baseOffset, (uint)(8 + 8 * (regions.Count + 1)), 16u);
		List<RecordLayout> list = new List<RecordLayout>();
		foreach (RegionInfo item in regions)
		{
			if (!item.IsPoint && item.Volumes.Count == 0)
			{
				throw new InvalidDataException("REGION_TREE: region '" + item.Name + "' has no volumes (it needs 3+ boundary corners for volumes to derive).");
			}
			RecordLayout recordLayout = PlanRecord(item, num, baseOffset);
			list.Add(recordLayout);
			num = recordLayout.End;
		}
		uint num2 = num;
		int num3 = tree.GridDimX * tree.GridDimY * tree.GridDimZ;
		List<List<CellEntry>> list2 = DeriveCells(tree);
		List<uint> list3 = new List<uint>();
		uint num4 = num2 + 48 + (uint)(8 * (num3 + 1));
		foreach (List<CellEntry> item2 in list2)
		{
			list3.Add(num4);
			num4 += (uint)(16 + 16 * item2.Count + item2.Sum((CellEntry entry) => 16 + 8 * entry.RegionIndices.Count));
		}
		uint num5 = num4 + 8;
		RegionTreeBuildResult result = new RegionTreeBuildResult();
		MemoryStream ms = new MemoryStream((int)num5);
		BinaryWriter bw;
		try
		{
			bw = new BinaryWriter(ms);
			try
			{
				Ptr(num2);
				foreach (RecordLayout item3 in list)
				{
					Ptr(item3.Start);
				}
				bw.Write(0uL);
				PadTo(list[0].Start);
				for (int num6 = 0; num6 < regions.Count; num6++)
				{
					EmitRecord(regions[num6], list[num6]);
				}
				if (ms.Position != num2)
				{
					throw new InvalidDataException("REGION_TREE grid position drift.");
				}
				bw.Write(tree.GridOrigin.X);
				bw.Write(tree.GridOrigin.Y);
				bw.Write(tree.GridOrigin.Z);
				bw.Write(1f);
				bw.Write(tree.GridSize.X);
				bw.Write(tree.GridSize.Y);
				bw.Write(tree.GridSize.Z);
				bw.Write(1f);
				bw.Write(tree.GridDimX);
				bw.Write(tree.GridDimY);
				bw.Write(tree.GridDimZ);
				bw.Write(0);
				foreach (uint item4 in list3)
				{
					Ptr(item4);
				}
				for (int num7 = 0; num7 < list2.Count; num7++)
				{
					List<CellEntry> list4 = list2[num7];
					uint num8 = list3[num7];
					if (ms.Position != num8)
					{
						throw new InvalidDataException("REGION_TREE cell position drift.");
					}
					Ptr(num8 + 16);
					bw.Write((ulong)list4.Count);
					uint num9 = num8 + 16 + (uint)(16 * list4.Count);
					List<uint> list5 = new List<uint>();
					foreach (CellEntry item5 in list4)
					{
						bw.Write(item5.ClassSid);
						Ptr(num9);
						list5.Add(num9);
						num9 += (uint)(16 + 8 * item5.RegionIndices.Count);
					}
					for (int num10 = 0; num10 < list4.Count; num10++)
					{
						Ptr(list5[num10] + 16);
						bw.Write((ulong)list4[num10].RegionIndices.Count);
						foreach (int regionIndex in list4[num10].RegionIndices)
						{
							Ptr(list[regionIndex].Start);
						}
					}
				}
				PadTo(num5);
				result.Span = ms.ToArray();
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
		void EmitRecord(RegionInfo region, RecordLayout lay)
		{
			if (ms.Position != lay.Start)
			{
				throw new InvalidDataException("REGION_TREE record position drift.");
			}
			byte[] bytes = Encoding.UTF8.GetBytes(region.Name);
			ulong value = NavMeshInfo.Sid(region.Name);
			List<RegionTag> list6 = SortedTags(region);
			Ptr(lay.Strings);
			bw.Write(value);
			Ptr((uint)((int)lay.Strings + bytes.Length + 1));
			bw.Write(0uL);
			Ptr((uint)((int)lay.Strings + bytes.Length + 2));
			bw.Write(value);
			Ptr(lay.Body);
			bw.Write(0uL);
			Ptr(lay.Aux);
			bw.Write(0uL);
			Ptr(lay.Dict);
			Ptr(lay.Corners);
			bw.Write(0uL);
			bw.Write((!region.IsPoint) ? 1u : 2u);
			bw.Write((uint)region.Corners.Count);
			bw.Write(0uL);
			bw.Write(0uL);
			if (!region.IsPoint)
			{
				uint num11 = lay.Body;
				for (int i = 0; i < region.Volumes.Count; i++)
				{
					List<RegionFace> list7 = region.Volumes[i];
					uint num12 = (uint)(32 + 112 * list7.Count);
					Ptr((i + 1 < region.Volumes.Count) ? new uint?(num11 + num12) : ((uint?)null));
					bw.Write(0uL);
					bw.Write((ulong)(((long)list7.Count << 16) | 1));
					bw.Write(0uL);
					foreach (RegionFace item6 in list7)
					{
						for (int j = 0; j < 3; j++)
						{
							bw.Write(item6.Rot[j * 3]);
							bw.Write(item6.Rot[j * 3 + 1]);
							bw.Write(item6.Rot[j * 3 + 2]);
							bw.Write(0f);
						}
						bw.Write(item6.Trans.X);
						bw.Write(item6.Trans.Y);
						bw.Write(item6.Trans.Z);
						bw.Write(1f);
						bw.Write(item6.Rot[2]);
						bw.Write(item6.Rot[5]);
						bw.Write(item6.Rot[8]);
						bw.Write(0f);
						float[] quad = item6.Quad;
						foreach (float value2 in quad)
						{
							bw.Write(value2);
						}
					}
					num11 += num12;
				}
			}
			else
			{
				for (int l = 0; l < 4; l++)
				{
					bw.Write(0uL);
				}
				bw.Write(region.PointPos.X);
				bw.Write(region.PointPos.Y);
				bw.Write(region.PointPos.Z);
				bw.Write(1f);
				bw.Write(region.PointQuat.X);
				bw.Write(region.PointQuat.Y);
				bw.Write(region.PointQuat.Z);
				bw.Write(region.PointQuat.W);
				bw.Write(region.PointRadius);
				bw.Write(0u);
			}
			if (lay.Aux.HasValue)
			{
				ulong sid = list6.First((RegionTag t) => t.Key == 14848776067067198830uL).Sid;
				bw.Write(12397685846976306776uL);
				bw.Write(sid);
				bw.Write(1uL);
				bw.Write(0uL);
				bw.Write(0uL);
			}
			Ptr(lay.Entries);
			bw.Write((ulong)list6.Count);
			for (int num13 = 0; num13 < list6.Count; num13++)
			{
				bw.Write(list6[num13].Key);
				Ptr(lay.Boxes[num13]);
			}
			for (int num14 = 0; num14 < list6.Count; num14++)
			{
				PadTo(lay.Boxes[num14]);
				bw.Write((ulong)(list6[num14].IsSid ? 262157 : 262145));
				Ptr(lay.Boxes[num14] + 16);
				if (list6[num14].IsSid)
				{
					bw.Write(list6[num14].Sid);
				}
				else
				{
					bw.Write(list6[num14].Int);
				}
			}
			if (ms.Position != lay.Strings)
			{
				throw new InvalidDataException("REGION_TREE string position drift.");
			}
			bw.Write(bytes);
			bw.Write((byte)0);
			bw.Write((byte)0);
			bw.Write(bytes);
			bw.Write((byte)0);
			PadTo(lay.Corners);
			foreach (Vector3 corner in region.Corners)
			{
				bw.Write(corner.X);
				bw.Write(corner.Y);
				bw.Write(corner.Z);
				bw.Write(1f);
			}
		}
		void PadTo(uint target)
		{
			if (ms.Position > target)
			{
				throw new InvalidDataException($"REGION_TREE emit overrun at 0x{ms.Position:X} (expected 0x{target:X}).");
			}
			while (ms.Position < target)
			{
				bw.Write((byte)0);
			}
		}
		void Ptr(uint? target)
		{
			if (!target.HasValue)
			{
				bw.Write(0uL);
			}
			else
			{
				result.RelocOffsets.Add((int)ms.Position);
				bw.Write((ulong)baseOffset + (ulong)target.Value);
			}
		}
	}

	public static (Vector3 Min, Vector3 Max) RegionWorldAabb(RegionInfo region)
	{
		Vector3 vector = new Vector3(float.MaxValue);
		Vector3 vector2 = new Vector3(float.MinValue);
		foreach (List<RegionFace> volume in region.Volumes)
		{
			foreach (RegionFace item in volume)
			{
				for (int i = 0; i < 4; i++)
				{
					double num = (double)item.Quad[2 * i] - (double)item.Trans.X;
					double num2 = (double)item.Quad[2 * i + 1] - (double)item.Trans.Y;
					double num3 = 0.0 - (double)item.Trans.Z;
					Vector3 value = new Vector3((float)(num * (double)item.Rot[0] + num2 * (double)item.Rot[1] + num3 * (double)item.Rot[2]), (float)(num * (double)item.Rot[3] + num2 * (double)item.Rot[4] + num3 * (double)item.Rot[5]), (float)(num * (double)item.Rot[6] + num2 * (double)item.Rot[7] + num3 * (double)item.Rot[8]));
					vector = Vector3.Min(vector, value);
					vector2 = Vector3.Max(vector2, value);
				}
			}
		}
		return (Min: vector, Max: vector2);
	}

	private static List<List<CellEntry>> DeriveCells(RegionTreeInfo tree)
	{
		int gridDimX = tree.GridDimX;
		int gridDimY = tree.GridDimY;
		int gridDimZ = tree.GridDimZ;
		int num = gridDimX * gridDimY * gridDimZ;
		List<int>[] array = new List<int>[num + 1];
		for (int i = 0; i < array.Length; i++)
		{
			array[i] = new List<int>();
		}
		double[] array2 = new double[3]
		{
			(double)tree.GridSize.X / (double)gridDimX,
			(double)tree.GridSize.Y / (double)gridDimY,
			(double)tree.GridSize.Z / (double)gridDimZ
		};
		double[] array3 = new double[3]
		{
			tree.GridOrigin.X,
			tree.GridOrigin.Y,
			tree.GridOrigin.Z
		};
		for (int j = 0; j < tree.Regions.Count; j++)
		{
			RegionInfo regionInfo = tree.Regions[j];
			Vector3 vector;
			Vector3 vector2;
			if (!regionInfo.IsPoint)
			{
				(vector, vector2) = RegionWorldAabb(regionInfo);
			}
			else
			{
				float value = regionInfo.PointRadius * MathF.Sqrt(2f);
				vector = regionInfo.PointPos - new Vector3(value);
				vector2 = regionInfo.PointPos + new Vector3(value);
				array[num].Add(j);
			}
			for (int k = 0; k < gridDimX; k++)
			{
				for (int l = 0; l < gridDimY; l++)
				{
					for (int m = 0; m < gridDimZ; m++)
					{
						double[] array4 = new double[3]
						{
							array3[0] + (double)k * array2[0],
							array3[1] + (double)l * array2[1],
							array3[2] + (double)m * array2[2]
						};
						if ((double)vector2.X >= array4[0] && (double)vector.X <= array4[0] + array2[0] && (double)vector2.Y >= array4[1] && (double)vector.Y <= array4[1] + array2[1] && (double)vector2.Z >= array4[2] && (double)vector.Z <= array4[2] + array2[2])
						{
							array[(k * gridDimY + l) * gridDimZ + m].Add(j);
						}
					}
				}
			}
		}
		List<List<CellEntry>> list = new List<List<CellEntry>>();
		List<int>[] array5 = array;
		foreach (List<int> obj in array5)
		{
			Dictionary<ulong, CellEntry> dictionary = new Dictionary<ulong, CellEntry>();
			foreach (int item in obj)
			{
				ulong observedBy = tree.Regions[item].ObservedBy;
				if (!dictionary.TryGetValue(observedBy, out var value2))
				{
					CellEntry obj2 = new CellEntry
					{
						ClassSid = observedBy
					};
					value2 = obj2;
					dictionary[observedBy] = obj2;
				}
				value2.RegionIndices.Add(item);
			}
			list.Add(dictionary.Values.OrderBy((CellEntry e) => e.ClassSid).ToList());
		}
		return list;
	}
}
