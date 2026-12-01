using System;
using System.Collections.Generic;
using System.IO;
using System.Numerics;
using System.Text;

namespace TLOUSceneEditor.Core;

public static class NavMeshFormat
{
	public const int HeaderSize = 208;

	public const int PolySize = 128;

	public const int EdgeSize = 64;

	public const int LinkSize = 32;

	public const uint PostsSizeCap = 8192u;

	public static NavMeshInfo Parse(List<byte[]> pages, Dictionary<(int Page, uint Offset), int> relocTargets, int page, uint dataOffset, uint size, string itemName)
	{
		uint num = (uint)pages[page].Length;
		if (dataOffset < 48 || dataOffset > num || size > num - dataOffset)
		{
			throw new InvalidDataException($"NAV_MESH_1 '{itemName}': blob out of bounds (offset 0x{dataOffset:X}, size 0x{size:X}, page 0x{num:X}).");
		}
		if (size < 304)
		{
			throw new InvalidDataException($"NAV_MESH_1 '{itemName}': blob too small (0x{size:X} bytes).");
		}
		byte[] blob = new byte[size];
		Array.Copy(pages[page], dataOffset, blob, 0L, size);
		using (MemoryStream memoryStream = new MemoryStream(blob))
		{
			using BinaryReader binaryReader = new BinaryReader(memoryStream);
			NavMeshInfo navMeshInfo = new NavMeshInfo
			{
				LoginItemName = itemName
			};
			uint num2 = binaryReader.ReadUInt32();
			if (num2 != 1315010125)
			{
				throw new InvalidDataException($"NAV_MESH_1 '{itemName}': bad magic 0x{num2:X8}.");
			}
			uint num3 = binaryReader.ReadUInt32();
			if (num3 != 17)
			{
				throw new InvalidDataException($"NAV_MESH_1 '{itemName}': unsupported version {num3} (expected 17).");
			}
			int num4 = binaryReader.ReadInt32();
			uint num5 = binaryReader.ReadUInt32();
			memoryStream.Position = 112L;
			navMeshInfo.GridScale = ReadVector3(binaryReader);
			memoryStream.Position = 200L;
			uint num6 = binaryReader.ReadUInt32();
			uint num7 = binaryReader.ReadUInt32();
			uint num8 = Target(48u);
			uint num9 = Target(56u);
			uint num10 = Target(128u);
			uint num11 = Target(160u);
			uint num12 = Target(168u);
			uint num13 = Target(176u);
			uint num14 = Target(184u);
			uint num15 = Target(192u);
			if (num4 < 0 || num9 > size || (ulong)((long)num4 * 128L) > (ulong)(size - num9))
			{
				throw new InvalidDataException($"NAV_MESH_1 '{itemName}': poly array out of bounds ({num4} polys).");
			}
			int num16 = Array.IndexOf(blob, (byte)0, (int)num8);
			navMeshInfo.Name = Encoding.UTF8.GetString(blob, (int)num8, num16 - (int)num8);
			memoryStream.Position = num15;
			navMeshInfo.WorldPosition = ReadVector3(binaryReader);
			memoryStream.Position = 280L;
			for (int i = 0; i < num5; i++)
			{
				ulong sid = binaryReader.ReadUInt64();
				binaryReader.ReadUInt64();
				binaryReader.ReadUInt64();
				ushort polyA = binaryReader.ReadUInt16();
				ushort polyB = binaryReader.ReadUInt16();
				binaryReader.ReadInt32();
				navMeshInfo.Links.Add(new NavLink
				{
					Sid = sid,
					PolyA = polyA,
					PolyB = polyB
				});
			}
			for (int j = 0; j < num4; j++)
			{
				memoryStream.Position = num9 + j * 128;
				NavPoly navPoly = new NavPoly();
				memoryStream.Position += 6L;
				navPoly.VertexCount = binaryReader.ReadByte();
				memoryStream.Position = num9 + j * 128 + 52;
				for (int k = 0; k < 4; k++)
				{
					navPoly.Verts[k] = ReadVector3(binaryReader);
				}
				navPoly.OptionsIdx = binaryReader.ReadInt16();
				navMeshInfo.Polys.Add(navPoly);
			}
			navMeshInfo.OriginalPolyCount = num4;
			for (int l = 0; l < num4; l++)
			{
				NavPoly navPoly2 = navMeshInfo.Polys[l];
				uint num17 = Target((uint)((int)num9 + l * 128 + 16));
				while (true)
				{
					long num18 = BitConverter.ToInt64(blob, (int)num17);
					num17 += 16;
					if (num18 == -1)
					{
						break;
					}
					navPoly2.RegisteredEdges.Add(num18);
				}
				uint num19 = (uint)((int)num9 + l * 128 + 24);
				if (!relocTargets.TryGetValue((page, dataOffset + num19), out var value))
				{
					continue;
				}
				long num20 = (long)BitConverter.ToUInt64(blob, (int)num19);
				byte[] value2 = pages[value];
				List<(ushort, ushort)> list = new List<(ushort, ushort)>();
				while (true)
				{
					ushort num21 = BitConverter.ToUInt16(value2, (int)num20);
					ushort num22 = BitConverter.ToUInt16(value2, (int)num20 + 2);
					num20 += 4;
					if (num21 == ushort.MaxValue && num22 == ushort.MaxValue)
					{
						break;
					}
					list.Add((num21, num22));
				}
				navPoly2.Proximity = list.ToArray();
			}
			for (int m = 0; m < num6; m++)
			{
				memoryStream.Position = num13 + m * 64;
				NavEdge navEdge = new NavEdge
				{
					A = ReadVector3(binaryReader)
				};
				binaryReader.ReadSingle();
				navEdge.B = ReadVector3(binaryReader);
				binaryReader.ReadSingle();
				navEdge.SidA = binaryReader.ReadUInt64();
				navEdge.SidB = binaryReader.ReadUInt64();
				navEdge.XzLength = binaryReader.ReadSingle();
				memoryStream.Position += 2L;
				navEdge.Flag = binaryReader.ReadByte();
				navMeshInfo.Edges.Add(navEdge);
			}
			uint num23 = num14;
			while (true)
			{
				ulong num24 = BitConverter.ToUInt64(blob, (int)num23);
				num23 += 8;
				if (num24 == 0L)
				{
					break;
				}
				navMeshInfo.Symbols.Add(num24);
			}
			int num25 = (num4 + 7) / 8;
			uint num26 = Math.Min((uint)((ulong)num4 * (ulong)num25), 8192u);
			int num27 = ((num25 > 0) ? Math.Min(num4, (int)(num26 / (uint)num25)) : 0);
			for (int n = 0; n < num27; n++)
			{
				HashSet<int> hashSet = new HashSet<int>();
				for (int num28 = 0; num28 < num4; num28++)
				{
					if ((blob[num10 + n * num25 + (num28 >> 3)] & (128 >> (num28 & 7))) != 0)
					{
						hashSet.Add(num28);
					}
				}
				navMeshInfo.PostsRows.Add(hashSet);
			}
			memoryStream.Position = num11;
			NavHeightmap heightmap = navMeshInfo.Heightmap;
			heightmap.OriginX = binaryReader.ReadSingle();
			heightmap.OriginY = binaryReader.ReadSingle();
			heightmap.OriginZ = binaryReader.ReadSingle();
			binaryReader.ReadSingle();
			heightmap.Width = binaryReader.ReadInt32();
			heightmap.Height = binaryReader.ReadInt32();
			heightmap.MaxValue = binaryReader.ReadUInt32();
			binaryReader.ReadUInt32();
			binaryReader.ReadUInt64();
			uint num29 = Target(num11 + 40);
			uint num30 = Target(num11 + 48);
			int num31 = (heightmap.Width + 63) / 64 * 8;
			heightmap.Texels = new byte[heightmap.Width * heightmap.Height];
			Array.Copy(blob, num11 + 64, heightmap.Texels, 0L, heightmap.Texels.Length);
			heightmap.CoverageMask = new byte[heightmap.Height * num31];
			Array.Copy(blob, num29, heightmap.CoverageMask, 0L, heightmap.CoverageMask.Length);
			heightmap.StanceMask = new byte[heightmap.Height * num31];
			Array.Copy(blob, num30, heightmap.StanceMask, 0L, heightmap.StanceMask.Length);
			for (int num32 = 0; num32 < num7; num32++)
			{
				uint num33 = SetTarget(num12 + (uint)(num32 * 8));
				ulong num34 = BitConverter.ToUInt64(blob, (int)(num33 + 8));
				List<NavOptionEntry> list2 = new List<NavOptionEntry>();
				for (ulong num35 = 0uL; num35 < num34; num35++)
				{
					uint num36 = num33 + 16 + (uint)((int)num35 * 16);
					NavOptionEntry navOptionEntry = new NavOptionEntry
					{
						Key = BitConverter.ToUInt64(blob, (int)num36)
					};
					uint num37 = SetTarget(num36 + 8);
					navOptionEntry.Type = BitConverter.ToUInt16(blob, (int)num37);
					switch (navOptionEntry.Type)
					{
					case 1:
					case 4:
						navOptionEntry.Raw = blob[(int)(num37 + 16)..(int)(num37 + 20)];
						break;
					case 13:
						navOptionEntry.Sid = BitConverter.ToUInt64(blob, (int)(num37 + 16));
						break;
					case 5:
					{
						uint num39 = SetTarget(SetTarget(num37 + 8));
						int num40 = Array.IndexOf(blob, (byte)0, (int)num39);
						navOptionEntry.Str = Encoding.UTF8.GetString(blob, (int)num39, num40 - (int)num39);
						break;
					}
					case 8:
					{
						int num38 = (int)(((dataOffset + num37 + 16 + 15) & 0xFFFFFFF0u) - dataOffset);
						navOptionEntry.Raw = blob[num38..(num38 + 16)];
						break;
					}
					default:
						throw new InvalidDataException($"NAV_MESH_1 '{itemName}': unknown option value type {navOptionEntry.Type}.");
					}
					list2.Add(navOptionEntry);
				}
				navMeshInfo.OptionSets.Add(list2);
			}
			return navMeshInfo;
		}
		uint SetTarget(uint fieldOffset)
		{
			return Target(fieldOffset);
		}
		uint Target(uint fieldOffset)
		{
			if (!relocTargets.TryGetValue((page, dataOffset + fieldOffset), out var value3) || value3 != page)
			{
				throw new InvalidDataException($"NAV_MESH_1 '{itemName}': pointer at 0x{fieldOffset:X} is null or cross-page.");
			}
			ulong num41 = BitConverter.ToUInt64(blob, (int)fieldOffset);
			if (num41 < dataOffset || num41 - dataOffset > size)
			{
				throw new InvalidDataException($"NAV_MESH_1 '{itemName}': pointer at 0x{fieldOffset:X} targets outside the blob.");
			}
			return (uint)(num41 - dataOffset);
		}
	}

	private static Vector3 ReadVector3(BinaryReader br)
	{
		return new Vector3(br.ReadSingle(), br.ReadSingle(), br.ReadSingle());
	}
}
