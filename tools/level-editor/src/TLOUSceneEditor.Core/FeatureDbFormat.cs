using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;

namespace TLOUSceneEditor.Core;

public static class FeatureDbFormat
{
	public class FdbBuildResult
	{
		public byte[] ArrayA = Array.Empty<byte>();

		public byte[] ArrayB = Array.Empty<byte>();

		public byte[] ArrayC = Array.Empty<byte>();

		public CarriedTree TreeA = new CarriedTree();

		public CarriedTree TreeB = new CarriedTree();

		public CarriedTree TreeC = new CarriedTree();
	}

	public static FeatureDbInfo? Parse(List<byte[]> pages, Dictionary<(int Page, uint Offset), int> relocTargets, int page, uint dataOffset, uint size, string itemName)
	{
		if (size < 80)
		{
			throw new InvalidDataException("FEATURE_DB_2: blob too small.");
		}
		byte[] header = pages[page];
		(int, ulong)? tuple = Ptr(0u);
		(int, ulong)? tuple2 = Ptr(16u);
		(int, ulong)? tuple3 = Ptr(32u);
		(int, ulong)? tuple4 = Ptr(56u);
		(int, ulong)? tuple5 = Ptr(64u);
		(int, ulong)? tuple6 = Ptr(72u);
		int num = (int)Count(8u);
		int num2 = (int)Count(24u);
		int num3 = (int)Count(40u);
		if (num == 0 && num2 == 0 && num3 == 0)
		{
			return null;
		}
		if ((num > 0 && !tuple.HasValue) || (num2 > 0 && !tuple2.HasValue) || (num3 > 0 && !tuple3.HasValue))
		{
			throw new InvalidDataException("FEATURE_DB_2: record count present but its array pointer is missing.");
		}
		FeatureDbInfo featureDbInfo = new FeatureDbInfo();
		if (tuple.HasValue)
		{
			byte[] array = pages[tuple.Value.Item1];
			for (int i = 0; i < num; i++)
			{
				int num4 = (int)tuple.Value.Item2 + i * 64;
				featureDbInfo.Edges.Add(new CoverEdge
				{
					P0 = ReadVec3(array, num4),
					P1 = ReadVec3(array, num4 + 12),
					NUp = ReadVec3(array, num4 + 24),
					NFace = ReadVec3(array, num4 + 36),
					Flags0 = array[num4 + 48],
					Flags1 = array[num4 + 49],
					Flags2 = array[num4 + 50],
					Flags3 = array[num4 + 51],
					PrevIndex = BitConverter.ToUInt16(array, num4 + 56),
					NextIndex = BitConverter.ToUInt16(array, num4 + 58)
				});
			}
		}
		if (tuple2.HasValue)
		{
			byte[] array2 = pages[tuple2.Value.Item1];
			for (int j = 0; j < num2; j++)
			{
				int num5 = (int)tuple2.Value.Item2 + j * 56;
				featureDbInfo.Posts.Add(new CoverPost
				{
					P0 = ReadVec3(array2, num5),
					P1 = ReadVec3(array2, num5 + 12),
					N0 = ReadVec3(array2, num5 + 24),
					N1 = ReadVec3(array2, num5 + 36),
					Flags = (ushort)(BitConverter.ToUInt32(array2, num5 + 48) & 0xFFFF)
				});
			}
		}
		if (tuple3.HasValue)
		{
			byte[] array3 = pages[tuple3.Value.Item1];
			for (int k = 0; k < num3; k++)
			{
				int num6 = (int)tuple3.Value.Item2 + k * 40;
				featureDbInfo.Outlines.Add(new CoverOutline
				{
					P0 = ReadVec3(array3, num6),
					P1 = ReadVec3(array3, num6 + 12),
					N = ReadVec3(array3, num6 + 24),
					Type = (ushort)(BitConverter.ToUInt32(array3, num6 + 36) & 0xFFFF)
				});
			}
		}
		featureDbInfo.TreeA = ((tuple4.HasValue && num > 0) ? CaptureTree(pages, relocTargets, tuple4.Value) : null);
		featureDbInfo.TreeB = ((tuple5.HasValue && num2 > 0) ? CaptureTree(pages, relocTargets, tuple5.Value) : null);
		featureDbInfo.TreeC = ((tuple6.HasValue && num3 > 0) ? CaptureTree(pages, relocTargets, tuple6.Value) : null);
		return featureDbInfo;
		ulong Count(uint fieldOff)
		{
			return BitConverter.ToUInt64(header, (int)(dataOffset + fieldOff));
		}
		(int Page, ulong Offset)? Ptr(uint fieldOff)
		{
			if (!relocTargets.TryGetValue((page, dataOffset + fieldOff), out var value))
			{
				return null;
			}
			return (value, BitConverter.ToUInt64(header, (int)(dataOffset + fieldOff)));
		}
	}

	private static Vector3 ReadVec3(byte[] buffer, int offset)
	{
		return new Vector3(BitConverter.ToSingle(buffer, offset), BitConverter.ToSingle(buffer, offset + 4), BitConverter.ToSingle(buffer, offset + 8));
	}

	private static CarriedTree CaptureTree(List<byte[]> pages, Dictionary<(int Page, uint Offset), int> relocTargets, (int Page, ulong Offset) root)
	{
		byte[] buffer = pages[root.Page];
		long end;
		long num = (end = (long)root.Offset);
		List<long> relocs = new List<long>();
		HashSet<long> visited = new HashSet<long>();
		Walk(num, 0);
		end = (end + 15) & -16;
		byte[] array = new byte[end - num];
		Array.Copy(buffer, num, array, 0L, array.Length);
		CarriedTree carriedTree = new CarriedTree
		{
			Block = array
		};
		foreach (long item in relocs)
		{
			int num2 = (int)(item - num);
			carriedTree.RelocOffsets.Add(num2);
			BitConverter.GetBytes(BitConverter.ToUInt64(array, num2) - (ulong)num).CopyTo(array, num2);
		}
		carriedTree.RelocOffsets.Sort();
		return carriedTree;
		void Walk(long node, int depth)
		{
			if (node < 0 || node + 32 > buffer.Length || node + 16 > uint.MaxValue)
			{
				throw new InvalidDataException("FEATURE_DB_2 tree: node offset out of range.");
			}
			if (depth > 64 || !visited.Add(node))
			{
				throw new InvalidDataException("FEATURE_DB_2 tree: cyclic or over-deep node graph.");
			}
			if (!relocTargets.ContainsKey((root.Page, (uint)(node + 16))))
			{
				end = Math.Max(end, node + 32);
			}
			else
			{
				relocs.Add(node + 16);
				int num3 = (int)BitConverter.ToUInt64(buffer, (int)node + 24);
				if ((num3 < 2 || num3 > 8) ? true : false)
				{
					throw new InvalidDataException($"FEATURE_DB_2 tree: node fanout {num3} (shipped trees use 2..8).");
				}
				long num4 = (long)BitConverter.ToUInt64(buffer, (int)node + 16);
				end = Math.Max(end, num4 + 8 * num3);
				for (int i = 0; i < num3; i++)
				{
					relocs.Add(num4 + 8 * i);
					Walk((long)BitConverter.ToUInt64(buffer, (int)(num4 + 8 * i)), depth + 1);
				}
			}
		}
	}

	public static FdbBuildResult Build(FeatureDbInfo fdb)
	{
		if (fdb.Edges.Count > 65535 || fdb.Posts.Count > 65535 || fdb.Outlines.Count > 65535)
		{
			throw new InvalidDataException($"FEATURE_DB_2 arrays are limited to 65,535 records ({fdb.Edges.Count}/{fdb.Posts.Count}/{fdb.Outlines.Count}); the format's index fields are 16-bit.");
		}
		FdbBuildResult fdbBuildResult = new FdbBuildResult();
		using (MemoryStream memoryStream = new MemoryStream())
		{
			using BinaryWriter binaryWriter = new BinaryWriter(memoryStream);
			for (int i = 0; i < fdb.Edges.Count; i++)
			{
				CoverEdge coverEdge = fdb.Edges[i];
				WriteVec3(binaryWriter, coverEdge.P0);
				WriteVec3(binaryWriter, coverEdge.P1);
				WriteVec3(binaryWriter, coverEdge.NUp);
				WriteVec3(binaryWriter, coverEdge.NFace);
				binaryWriter.Write(coverEdge.Flags0);
				binaryWriter.Write(coverEdge.Flags1);
				binaryWriter.Write(coverEdge.Flags2);
				binaryWriter.Write(coverEdge.Flags3);
				binaryWriter.Write(0u);
				binaryWriter.Write(coverEdge.PrevIndex);
				binaryWriter.Write(coverEdge.NextIndex);
				binaryWriter.Write((ushort)(coverEdge.Flags0 | (coverEdge.Flags1 << 8)));
				binaryWriter.Write((ushort)i);
			}
			fdbBuildResult.ArrayA = memoryStream.ToArray();
		}
		using (MemoryStream memoryStream2 = new MemoryStream())
		{
			using BinaryWriter binaryWriter2 = new BinaryWriter(memoryStream2);
			for (int j = 0; j < fdb.Posts.Count; j++)
			{
				CoverPost coverPost = fdb.Posts[j];
				WriteVec3(binaryWriter2, coverPost.P0);
				WriteVec3(binaryWriter2, coverPost.P1);
				WriteVec3(binaryWriter2, coverPost.N0);
				WriteVec3(binaryWriter2, coverPost.N1);
				binaryWriter2.Write((uint)(coverPost.Flags | (j << 16)));
				binaryWriter2.Write(0u);
			}
			fdbBuildResult.ArrayB = memoryStream2.ToArray();
		}
		using (MemoryStream memoryStream3 = new MemoryStream())
		{
			using BinaryWriter binaryWriter3 = new BinaryWriter(memoryStream3);
			for (int k = 0; k < fdb.Outlines.Count; k++)
			{
				CoverOutline coverOutline = fdb.Outlines[k];
				WriteVec3(binaryWriter3, coverOutline.P0);
				WriteVec3(binaryWriter3, coverOutline.P1);
				WriteVec3(binaryWriter3, coverOutline.N);
				binaryWriter3.Write((uint)(coverOutline.Type | (k << 16)));
			}
			fdbBuildResult.ArrayC = memoryStream3.ToArray();
		}
		CarriedTree treeA2;
		if (!fdb.Dirty)
		{
			CarriedTree treeA = fdb.TreeA;
			if (treeA != null)
			{
				byte[] block = treeA.Block;
				if (block != null && block.Length > 0)
				{
					treeA2 = fdb.TreeA;
					goto IL_0378;
				}
			}
		}
		treeA2 = FeatureDbDerive.BuildTree(fdb.Edges.Select((CoverEdge e) => (P0: e.P0, P1: e.P1)).ToList());
		goto IL_0378;
		IL_0378:
		fdbBuildResult.TreeA = treeA2;
		CarriedTree treeB;
		if (!fdb.Dirty)
		{
			CarriedTree treeA = fdb.TreeB;
			if (treeA != null)
			{
				byte[] block = treeA.Block;
				if (block != null && block.Length > 0)
				{
					treeB = fdb.TreeB;
					goto IL_03e2;
				}
			}
		}
		treeB = FeatureDbDerive.BuildTree(fdb.Posts.Select((CoverPost p) => (P0: p.P0, P1: p.P1)).ToList());
		goto IL_03e2;
		IL_03e2:
		fdbBuildResult.TreeB = treeB;
		CarriedTree treeC;
		if (!fdb.Dirty)
		{
			CarriedTree treeA = fdb.TreeC;
			if (treeA != null)
			{
				byte[] block = treeA.Block;
				if (block != null && block.Length > 0)
				{
					treeC = fdb.TreeC;
					goto IL_044c;
				}
			}
		}
		treeC = FeatureDbDerive.BuildTree(fdb.Outlines.Select((CoverOutline o) => (P0: o.P0, P1: o.P1)).ToList());
		goto IL_044c;
		IL_044c:
		fdbBuildResult.TreeC = treeC;
		return fdbBuildResult;
	}

	private static void WriteVec3(BinaryWriter bw, Vector3 v)
	{
		bw.Write(v.X);
		bw.Write(v.Y);
		bw.Write(v.Z);
	}
}
