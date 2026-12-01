using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Text;

namespace TLOUSceneEditor.Core;

public static class PackageWriter
{
	public enum PakVariant
	{
		T2R,
		T1X
	}

	private struct LoginEntry
	{
		public string LoginString;

		public string LoginStringIdString;

		public long LoginStringSizePointer;

		public long LoginStringId;

		public long LoginSize;

		public long LoginStartOffset;
	}

	public static void BuildPackage(string packagePath, List<Spawner> spawnerList, PakVariant variant = PakVariant.T2R)
	{
		BuildPackage(packagePath, spawnerList, null, null, variant);
	}

	public static void BuildPackage(string packagePath, List<Spawner> spawnerList, List<NavMeshInfo>? navMeshes, PakVariant variant = PakVariant.T2R)
	{
		BuildPackage(packagePath, spawnerList, navMeshes, null, variant);
	}

	public static void BuildPackage(string packagePath, List<Spawner> spawnerList, List<NavMeshInfo>? navMeshes, RegionTreeInfo? regionTree, PakVariant variant = PakVariant.T2R)
	{
		BuildPackage(packagePath, spawnerList, navMeshes, regionTree, null, null, variant);
	}

	public static void BuildPackage(string packagePath, List<Spawner> spawnerList, List<NavMeshInfo>? navMeshes, RegionTreeInfo? regionTree, LevelInfo? levelInfo, PakVariant variant = PakVariant.T2R)
	{
		BuildPackage(packagePath, spawnerList, navMeshes, regionTree, levelInfo, null, variant);
	}

	public static void BuildPackage(string packagePath, List<Spawner> spawnerList, List<NavMeshInfo>? navMeshes, RegionTreeInfo? regionTree, LevelInfo? levelInfo, FeatureDbInfo? featureDb, PakVariant variant = PakVariant.T2R)
	{
		if (navMeshes != null && navMeshes.Count > 0 && variant != PakVariant.T2R)
		{
			throw new InvalidDataException("Nav mesh export is only supported for T2R packages.");
		}
		if (regionTree != null && variant != PakVariant.T2R)
		{
			throw new InvalidDataException("Region tree export is only supported for T2R packages.");
		}
		if (regionTree != null && regionTree.Regions.Count == 0)
		{
			regionTree = null;
		}
		if (regionTree != null && regionTree.GeometryDirty)
		{
			regionTree = regionTree.DeepClone();
			RegionTreeDerive.RegenerateBakedData(regionTree);
		}
		if (navMeshes != null)
		{
			navMeshes = navMeshes.Select(delegate(NavMeshInfo nav)
			{
				if (nav.GeometryDirty || NavMeshDerive.NeedsRecentering(nav))
				{
					NavMeshInfo navMeshInfo = nav.DeepClone();
					NavMeshDerive.RegenerateBakedData(navMeshInfo);
					return navMeshInfo;
				}
				return nav;
			}).ToList();
		}
		spawnerList = new List<Spawner>(spawnerList);
		string text = packagePath + ".tmp";
		try
		{
			WritePackageFile(text, spawnerList, navMeshes, regionTree, levelInfo, featureDb, variant);
			File.Move(text, packagePath, overwrite: true);
		}
		finally
		{
			if (File.Exists(text))
			{
				try
				{
					File.Delete(text);
				}
				catch (IOException)
				{
				}
			}
		}
	}

	private static void WritePackageFile(string packagePath, List<Spawner> spawnerList, List<NavMeshInfo>? navMeshes, RegionTreeInfo? regionTree, LevelInfo? levelInfo, FeatureDbInfo? featureDbModel, PakVariant variant)
	{
		List<NavMeshInfo> list = navMeshes ?? new List<NavMeshInfo>();
		bool t1x = variant == PakVariant.T1X;
		bool flag = variant == PakVariant.T2R;
		List<LoginEntry> loginEntries = new List<LoginEntry>();
		using FileStream fileStream = new FileStream(packagePath, FileMode.Create);
		using NdBinaryWriter ndBinaryWriter = new NdBinaryWriter(fileStream);
		uint num = ((list.Count <= 0) ? 1u : 2u);
		long pointer;
		long pointer2;
		long pointer3;
		long pointer4;
		if (t1x)
		{
			ndBinaryWriter.Write(2685u);
			pointer = ndBinaryWriter.WriteUInt32(0u);
			ndBinaryWriter.WriteUInt32(0u);
			pointer2 = ndBinaryWriter.WriteUInt32(0u);
			ndBinaryWriter.WriteUInt32(num);
			ndBinaryWriter.WriteUInt32(60u);
			ndBinaryWriter.WriteUInt32(8u);
			pointer3 = ndBinaryWriter.WriteUInt32(0u);
			ndBinaryWriter.WriteUInt32(0u);
			ndBinaryWriter.WriteUInt32(0u);
			pointer4 = ndBinaryWriter.WriteUInt32(0u);
		}
		else
		{
			ndBinaryWriter.Write(2681u);
			pointer = ndBinaryWriter.WriteUInt32(0u);
			ndBinaryWriter.WriteUInt32(0u);
			pointer2 = ndBinaryWriter.WriteUInt32(0u);
			ndBinaryWriter.WriteUInt32(num);
			ndBinaryWriter.WriteUInt32(44u);
			ndBinaryWriter.WriteUInt32(8u);
			pointer3 = ndBinaryWriter.WriteUInt32(0u);
			ndBinaryWriter.WriteUInt32(0u);
			ndBinaryWriter.WriteUInt32(0u);
			pointer4 = ndBinaryWriter.WriteUInt32(0u);
		}
		if (t1x)
		{
			ndBinaryWriter.Write(1u);
			ndBinaryWriter.Write(0u);
			ndBinaryWriter.Write(-1);
			ndBinaryWriter.Write(0u);
		}
		List<long> list2 = new List<long>();
		for (int i = 0; i < num; i++)
		{
			list2.Add(ndBinaryWriter.WriteUInt32(0u));
			ndBinaryWriter.WriteUInt32(500000u);
			ndBinaryWriter.WriteUInt32(0u);
		}
		ndBinaryWriter.UpdateUInt32(pointer3, (uint)ndBinaryWriter.BaseStream.Position);
		ndBinaryWriter.WriteUInt32(0u);
		long pointer5 = ndBinaryWriter.WriteUInt32(0u);
		long pointer6 = ndBinaryWriter.WriteUInt32(0u);
		ndBinaryWriter.Write(new byte[84]);
		while (ndBinaryWriter.BaseStream.Position % 16 != 0L)
		{
			ndBinaryWriter.Write((byte)0);
		}
		ulong num2 = (ulong)ndBinaryWriter.BaseStream.Position;
		byte[] array = null;
		byte[] array3;
		List<PointerReloc> relocTable;
		using (MemoryStream memoryStream = new MemoryStream())
		{
			NdBinaryWriter pageWriter = new NdBinaryWriter(memoryStream);
			try
			{
				pageWriter.Write(16045690984833335023uL);
				long position = pageWriter.BaseStream.Position;
				int num3 = 3 + list.Count + ((regionTree != null) ? 1 : 0) + 4;
				if (flag)
				{
					pageWriter.Write(0u);
					pageWriter.Write(0u);
					pageWriter.Write((ushort)0);
					pageWriter.Write((ushort)0);
					for (int j = 0; j < num3; j++)
					{
						pageWriter.Write(0uL);
						pageWriter.Write(0u);
						pageWriter.Write(0u);
					}
				}
				long num4 = -1L;
				List<long> list3 = new List<long>();
				List<long> list4 = new List<long>();
				if (t1x)
				{
					ndBinaryWriter.UpdateUInt32(pointer4, (uint)pageWriter.BaseStream.Position);
					RegisterLogin("", "VRAM_DESC_TABLE", 8u);
					pageWriter.Write(0uL);
					pageWriter.Write(0uL);
					ndBinaryWriter.UpdateUInt32(pointer2, (uint)pageWriter.BaseStream.Position);
					RegisterLogin("", "PAK_LOGIN_TABLE", 16u);
					pageWriter.Write(1u);
					pageWriter.Write(74565u);
					uint value = (uint)(pageWriter.BaseStream.Position + 8);
					pageWriter.Write(0u);
					pageWriter.Write(value);
				}
				spawnerList = spawnerList.OrderBy((Spawner s) => SidHash.Sid(s.SpawnerName)).ToList();
				LoginEntry loginEntry = RegisterLogin("SpawnerGroup", "SPAWNER_GROUP", 0u);
				pageWriter.Write(0uL);
				long offset = pageWriter.WriteUInt64(0uL);
				pageWriter.Write((ulong)spawnerList.Count);
				long offset2 = pageWriter.WriteUInt64(0uL);
				pageWriter.Write((ulong)spawnerList.Count);
				pageWriter.Write(new byte[256]);
				pageWriter.Write(16777216uL);
				pageWriter.Write(0uL);
				long offset3 = pageWriter.WriteUInt64(0uL);
				pageWriter.Write(1uL);
				List<long> list5 = new List<long>();
				foreach (Spawner spawner in spawnerList)
				{
					list5.Add(pageWriter.BaseStream.Position);
					pageWriter.Write(spawner.Position.X);
					pageWriter.Write(spawner.Position.Y);
					pageWriter.Write(spawner.Position.Z);
					pageWriter.Write(1f);
					Quaternion effectiveRotationQuaternion = spawner.EffectiveRotationQuaternion;
					pageWriter.Write(effectiveRotationQuaternion.X);
					pageWriter.Write(effectiveRotationQuaternion.Y);
					pageWriter.Write(effectiveRotationQuaternion.Z);
					pageWriter.Write(effectiveRotationQuaternion.W);
					pageWriter.Write(spawner.Scale.X);
					pageWriter.Write(spawner.Scale.Y);
					pageWriter.Write(spawner.Scale.Z);
					pageWriter.Write(0f);
					long offset4 = pageWriter.WriteUInt64(0uL);
					pageWriter.Write(SidHash.Sid(spawner.SpawnerName));
					long offset5 = pageWriter.WriteUInt64(0uL);
					pageWriter.Write(0uL);
					long offset6 = pageWriter.WriteUInt64(0uL);
					pageWriter.Write(SidHash.Sid(spawner.SpawnerName));
					pageWriter.Write(0uL);
					pageWriter.Write(0uL);
					pageWriter.Write((spawner.ProcessType == T2RProcessTypes.None) ? 0 : SidHash.Sid(spawner.ProcessType.ToString()));
					long offset7 = pageWriter.WriteUInt64(0uL);
					if (t1x)
					{
						pageWriter.Write((byte)((!spawner.AutoSpawn) ? 2u : 0u));
						pageWriter.Write((byte)0);
						pageWriter.Write((byte)(spawner.MultiSpawn ? 8u : 0u));
						pageWriter.Write((byte)0);
					}
					else
					{
						pageWriter.Write((byte)0);
						pageWriter.Write((byte)0);
						pageWriter.Write((byte)(spawner.MultiSpawn ? 8u : 0u));
						pageWriter.Write((byte)((!spawner.AutoSpawn) ? 64u : 0u));
					}
					pageWriter.Write(0u);
					pageWriter.WritePointer((ulong)loginEntry.LoginStartOffset, 0);
					pageWriter.WriteUInt64(0uL);
					long offset8 = pageWriter.WriteUInt64(0uL);
					pageWriter.Write(new byte[32]);
					long offset9 = pageWriter.WriteUInt64(0uL);
					pageWriter.Write(new byte[80]);
					pageWriter.UpdatePointer(offset8, (ulong)pageWriter.BaseStream.Position, 0);
					pageWriter.WritePointer((ulong)(pageWriter.BaseStream.Position + 16), 0);
					pageWriter.WriteUInt64((ulong)spawner.SpawnerProperties.Count);
					List<SpawnerProperty> list6 = spawner.SpawnerProperties.OrderBy((SpawnerProperty p) => SidHash.Sid(p.PropertyName)).ToList();
					List<long> list7 = new List<long>();
					foreach (SpawnerProperty item3 in list6)
					{
						pageWriter.Write(SidHash.Sid(item3.PropertyName));
						list7.Add(pageWriter.BaseStream.Position);
						pageWriter.Write(0uL);
					}
					for (int num5 = 0; num5 < list7.Count; num5++)
					{
						pageWriter.UpdatePointer(list7[num5], (ulong)pageWriter.BaseStream.Position, 0);
						SpawnerProperty spawnerProperty = list6[num5];
						int num6 = DataTypes.IdFor(spawnerProperty.DataType);
						pageWriter.Write((short)num6);
						switch (num6)
						{
						case 1:
							pageWriter.Write((short)4);
							pageWriter.Write(0u);
							pageWriter.WritePointer((ulong)(pageWriter.BaseStream.Position + 8), 0);
							pageWriter.Write((uint)int.Parse(spawnerProperty.DataValue));
							pageWriter.Write(0u);
							break;
						case 4:
							pageWriter.Write((short)4);
							pageWriter.Write(0u);
							pageWriter.WritePointer((ulong)(pageWriter.BaseStream.Position + 8), 0);
							pageWriter.Write(float.Parse(spawnerProperty.DataValue, CultureInfo.InvariantCulture));
							pageWriter.Write(0u);
							break;
						case 5:
							pageWriter.Write((short)Encoding.UTF8.GetByteCount(spawnerProperty.DataValue));
							pageWriter.Write(0u);
							pageWriter.WritePointer((ulong)(pageWriter.BaseStream.Position + 8), 0);
							pageWriter.WritePointer((ulong)(pageWriter.BaseStream.Position + 8), 0);
							pageWriter.WriteString(spawnerProperty.DataValue);
							break;
						case 6:
							pageWriter.Write((short)8);
							pageWriter.Write(0u);
							pageWriter.WritePointer((ulong)(pageWriter.BaseStream.Position + 8), 0);
							WriteArrayProperty(pageWriter, spawnerProperty);
							break;
						case 7:
						case 8:
						case 9:
						{
							if (TryParseVector3(spawnerProperty.DataValue, out var result))
							{
								pageWriter.Write((short)16);
								pageWriter.Write(0u);
								pageWriter.WritePointer((ulong)(pageWriter.BaseStream.Position + 8), 0);
								pageWriter.Write(result.X);
								pageWriter.Write(result.Y);
								pageWriter.Write(result.Z);
							}
							else
							{
								Log.Warn("Skipped Vector3 property '" + spawnerProperty.PropertyName + "' due to invalid formatting.");
							}
							break;
						}
						case 13:
							pageWriter.Write((short)4);
							pageWriter.Write(0u);
							pageWriter.WritePointer((ulong)(pageWriter.BaseStream.Position + 8), 0);
							pageWriter.Write(SidHash.Sid(spawnerProperty.DataValue));
							break;
						default:
							pageWriter.Write((short)0);
							pageWriter.Write(0u);
							pageWriter.Write(0uL);
							Log.Warn($"Unsupported data type '{num6}' on property '{spawnerProperty.PropertyName}'.");
							break;
						}
					}
					pageWriter.Write(0u);
					pageWriter.UpdatePointer(offset5, (ulong)pageWriter.BaseStream.Position, 0);
					pageWriter.UpdatePointer(offset9, (ulong)(pageWriter.BaseStream.Position + 2), 0);
					pageWriter.Write(0u);
					pageWriter.UpdatePointer(offset4, (ulong)pageWriter.BaseStream.Position, 0);
					pageWriter.WriteString(spawner.SpawnerName);
					pageWriter.UpdatePointer(offset6, (ulong)pageWriter.BaseStream.Position, 0);
					pageWriter.WriteString(spawner.SpawnerName);
					pageWriter.UpdatePointer(offset7, (ulong)pageWriter.BaseStream.Position, 0);
					pageWriter.WriteString(spawner.ArtGroup);
					pageWriter.Write(0u);
				}
				for (int num7 = 0; num7 < spawnerList.Count; num7++)
				{
					Spawner parent = spawnerList[num7].Parent;
					if (parent == null)
					{
						continue;
					}
					for (int num8 = 0; num8 < spawnerList.Count; num8++)
					{
						if (!(spawnerList[num8].SpawnerName != parent.SpawnerName))
						{
							pageWriter.UpdatePointer(list5[num7] + 144, (ulong)list5[num8], 0);
							break;
						}
					}
				}
				pageWriter.UpdatePointer(offset, (ulong)pageWriter.BaseStream.Position, 0);
				foreach (long item4 in list5)
				{
					pageWriter.WritePointer((ulong)item4, 0);
				}
				pageWriter.UpdatePointer(offset2, (ulong)pageWriter.BaseStream.Position, 0);
				for (int num9 = 0; num9 < spawnerList.Count; num9++)
				{
					pageWriter.Write(SidHash.Sid(spawnerList[num9].SpawnerName));
					pageWriter.WritePointer((ulong)list5[num9], 0);
				}
				pageWriter.UpdatePointer(offset3, (ulong)pageWriter.BaseStream.Position, 0);
				pageWriter.Write(0uL);
				pageWriter.WritePointer((ulong)(pageWriter.BaseStream.Position + 8), 0);
				pageWriter.WritePointer((ulong)(pageWriter.BaseStream.Position + 16), 0);
				pageWriter.Write((ulong)spawnerList.Count);
				for (int num10 = 0; num10 < spawnerList.Count; num10++)
				{
					pageWriter.Write(SidHash.Sid(spawnerList[num10].SpawnerName));
					pageWriter.WritePointer((ulong)list5[num10], 0);
				}
				pageWriter.UpdateUInt32(loginEntry.LoginSize, (uint)(pageWriter.BaseStream.Position - loginEntry.LoginStartOffset));
				if (flag && regionTree != null)
				{
					while (pageWriter.BaseStream.Position % 16 != 0L)
					{
						pageWriter.Write((byte)0);
					}
					uint num11 = (uint)pageWriter.BaseStream.Position;
					uint num12 = num11 + 48;
					RegionTreeFormat.RegionTreeBuildResult regionTreeBuildResult = RegionTreeFormat.Build(regionTree, num12);
					RegisterLogin("", "REGION_TREE", (uint)regionTreeBuildResult.Span.Length);
					if (pageWriter.BaseStream.Position != num12)
					{
						throw new InvalidDataException("region tree login header drift");
					}
					pageWriter.Write(regionTreeBuildResult.Span);
					foreach (int relocOffset in regionTreeBuildResult.RelocOffsets)
					{
						pageWriter.RelocTable.Add(new PointerReloc
						{
							OffsetPage = 0,
							PointerPage = 0,
							Offset = num12 + (uint)relocOffset
						});
					}
					num4 = num11;
				}
				List<long> list8 = new List<long>();
				if (flag && list.Count > 0)
				{
					for (int num13 = 0; num13 < list.Count; num13++)
					{
						NavMeshInfo navMeshInfo = list[num13];
						while (pageWriter.BaseStream.Position % 16 != 0L)
						{
							pageWriter.Write((byte)0);
						}
						uint num14 = (uint)pageWriter.BaseStream.Position;
						uint num15 = num14 + 48;
						NavBuildResult navBuildResult = NavMeshBuilder.Build(navMeshInfo, num15);
						RegisterLogin(navMeshInfo.LoginItemName, "NAV_MESH_1", (uint)navBuildResult.Blob.Length);
						if (pageWriter.BaseStream.Position != num15)
						{
							throw new InvalidDataException("nav login header drift");
						}
						pageWriter.Write(navBuildResult.Blob);
						foreach (int inBlobRelocOffset in navBuildResult.InBlobRelocOffsets)
						{
							pageWriter.RelocTable.Add(new PointerReloc
							{
								OffsetPage = 0,
								PointerPage = 0,
								Offset = num15 + (uint)inBlobRelocOffset
							});
						}
						list8.Add(num15 + navBuildResult.TexPointerFieldOffset);
						list3.Add(num14);
						while (pageWriter.BaseStream.Position % 8 != 0L)
						{
							pageWriter.Write((byte)0);
						}
						foreach (var proximityField in navBuildResult.ProximityFields)
						{
							int item = proximityField.FieldOffset;
							int item2 = proximityField.PolyIndex;
							ulong position2 = (ulong)pageWriter.BaseStream.Position;
							byte[] buffer = NavMeshBuilder.BuildProximityRecord(navMeshInfo.Polys[item2].Proximity);
							pageWriter.Write(buffer);
							pageWriter.UpdatePointer(num15 + item, position2, 0);
						}
					}
				}
				long num16 = -1L;
				long num17 = -1L;
				long num18 = -1L;
				long num19 = -1L;
				if (flag)
				{
					if (levelInfo != null)
					{
						string blockLevelName = levelInfo.BlockLevelName;
						if (blockLevelName != null && blockLevelName.Length > 0)
						{
							byte[] bytes = Encoding.UTF8.GetBytes(levelInfo.BlockLevelName);
							uint loginSize = (uint)(24 + 8 * levelInfo.Sids.Count + bytes.Length + 1);
							LoginEntry loginEntry2 = RegisterLogin("", "LEVEL_INFO_4", loginSize);
							num16 = loginEntry2.LoginStartOffset - 48;
							ulong loginStartOffset = (ulong)loginEntry2.LoginStartOffset;
							pageWriter.Write(0u);
							pageWriter.Write((uint)levelInfo.Sids.Count);
							if (levelInfo.Sids.Count > 0)
							{
								pageWriter.WritePointer(loginStartOffset + 24, 0);
							}
							else
							{
								pageWriter.Write(0uL);
							}
							pageWriter.WritePointer(loginStartOffset + 24 + (ulong)(8L * (long)levelInfo.Sids.Count), 0);
							foreach (ulong sid in levelInfo.Sids)
							{
								pageWriter.Write(sid);
							}
							pageWriter.Write(bytes);
							pageWriter.Write((byte)0);
							goto IL_151d;
						}
					}
					if (levelInfo != null)
					{
						List<ulong> sids = levelInfo.Sids;
						if (sids != null && sids.Count > 0)
						{
							Log.Warn($"Level info: {levelInfo.Sids.Count} level SID(s) dropped - LEVEL_INFO_4 requires a block level name; exporting the minimal LEVEL_INFO_3 form.");
						}
					}
					num16 = RegisterLogin("", "LEVEL_INFO_3", 16u).LoginStartOffset - 48;
					pageWriter.Write(0uL);
					pageWriter.Write(0uL);
					goto IL_151d;
				}
				goto IL_174d;
				IL_151d:
				if (featureDbModel != null && !featureDbModel.IsEmpty)
				{
					FeatureDbFormat.FdbBuildResult fdbBuildResult = FeatureDbFormat.Build(featureDbModel);
					long target = PlaceArray(fdbBuildResult.ArrayA);
					long target2 = PlaceArray(fdbBuildResult.ArrayB);
					long target3 = PlaceArray(fdbBuildResult.ArrayC);
					(long, List<uint>) tuple = PlaceTree(fdbBuildResult.TreeA);
					(long, List<uint>) tuple2 = PlaceTree(fdbBuildResult.TreeB);
					(long, List<uint>) tuple3 = PlaceTree(fdbBuildResult.TreeC);
					num17 = RegisterLogin("", "FEATURE_DB_2", 80u).LoginStartOffset - 48;
					HeaderPtr(target);
					pageWriter.Write((ulong)featureDbModel.Edges.Count);
					HeaderPtr(target2);
					pageWriter.Write((ulong)featureDbModel.Posts.Count);
					HeaderPtr(target3);
					pageWriter.Write((ulong)featureDbModel.Outlines.Count);
					pageWriter.Write(0uL);
					HeaderPtr(tuple.Item1);
					HeaderPtr(tuple2.Item1);
					HeaderPtr(tuple3.Item1);
					foreach (uint item5 in tuple.Item2.Concat(tuple3.Item2).Concat(tuple2.Item2))
					{
						pageWriter.RelocTable.Add(new PointerReloc
						{
							OffsetPage = 0,
							PointerPage = 0,
							Offset = item5
						});
					}
				}
				else
				{
					num17 = RegisterLogin("", "FEATURE_DB_2", 80u).LoginStartOffset - 48;
					pageWriter.Write(new byte[80]);
				}
				num18 = RegisterLogin("", "SPLINE_TABLE", 4u).LoginStartOffset - 48;
				pageWriter.Write(0u);
				num19 = RegisterLogin("coverActionPackCount", "TAG_INT", 4u).LoginStartOffset - 48;
				pageWriter.Write(0u);
				goto IL_174d;
				IL_174d:
				if (flag)
				{
					uint num20 = (uint)(1 + ((regionTree != null) ? 1 : 0) + 2 * list.Count + 4);
					ndBinaryWriter.UpdateUInt32(pointer2, (uint)(RegisterLogin("", "PAK_LOGIN_TABLE", num20 * 8 + 8).LoginStartOffset - 48));
					pageWriter.Write(num20);
					pageWriter.Write(74565u);
					if (regionTree != null)
					{
						pageWriter.Write(0u);
						pageWriter.Write((uint)num4);
					}
					pageWriter.Write(0u);
					pageWriter.Write((uint)(loginEntry.LoginStartOffset - 48));
					for (int num21 = 0; num21 < list.Count; num21++)
					{
						pageWriter.Write(0u);
						pageWriter.Write((uint)list3[num21]);
						pageWriter.Write(1u);
						list4.Add(pageWriter.BaseStream.Position);
						pageWriter.Write(0u);
					}
					pageWriter.Write(0u);
					pageWriter.Write((uint)num16);
					pageWriter.Write(0u);
					pageWriter.Write((uint)num17);
					pageWriter.Write(0u);
					pageWriter.Write((uint)num18);
					pageWriter.Write(0u);
					pageWriter.Write((uint)num19);
					ndBinaryWriter.UpdateUInt32(pointer4, (uint)(RegisterLogin("", "VRAM_DESC_TABLE", 8u).LoginStartOffset - 48));
					pageWriter.Write(0uL);
				}
				List<long> list9 = new List<long>();
				bool flag2 = false;
				foreach (LoginEntry item6 in loginEntries)
				{
					if (t1x)
					{
						pageWriter.UpdateUInt64(item6.LoginStringSizePointer, (ulong)(pageWriter.BaseStream.Position - item6.LoginStringSizePointer));
						pageWriter.WriteString(item6.LoginString);
						continue;
					}
					pageWriter.UpdateUInt64(item6.LoginStringId, (ulong)pageWriter.BaseStream.Position);
					pageWriter.WriteString(item6.LoginStringIdString);
					if (!flag2)
					{
						pageWriter.WriteString("RAW_DATA");
						pageWriter.WriteString("_chunk0.0");
						flag2 = true;
					}
					long position3 = pageWriter.BaseStream.Position;
					pageWriter.UpdateUInt64(item6.LoginStringSizePointer, (ulong)position3);
					pageWriter.WriteString(item6.LoginString);
					list9.Add(position3);
				}
				if (flag)
				{
					while (pageWriter.BaseStream.Position % 16 != 0L)
					{
						pageWriter.Write((byte)0);
					}
				}
				if (flag)
				{
					long position4 = pageWriter.BaseStream.Position;
					pageWriter.BaseStream.Position = position;
					pageWriter.Write(0u);
					pageWriter.Write((uint)memoryStream.Length);
					pageWriter.Write((ushort)0);
					pageWriter.Write((ushort)loginEntries.Count);
					for (int num22 = 0; num22 < loginEntries.Count; num22++)
					{
						pageWriter.Write((ulong)list9[num22]);
						pageWriter.Write((uint)(loginEntries[num22].LoginStartOffset - 48));
						pageWriter.Write(74565u);
					}
					pageWriter.BaseStream.Position = position4;
				}
				if (flag && list.Count > 0)
				{
					using MemoryStream memoryStream2 = new MemoryStream();
					using BinaryWriter binaryWriter = new BinaryWriter(memoryStream2);
					binaryWriter.Write(16045690984833335023uL);
					binaryWriter.Write(0u);
					long position5 = memoryStream2.Position;
					binaryWriter.Write(0u);
					binaryWriter.Write((ushort)5);
					binaryWriter.Write((ushort)list.Count);
					long position6 = memoryStream2.Position;
					for (int num23 = 0; num23 < list.Count; num23++)
					{
						binaryWriter.Write(0uL);
						binaryWriter.Write(0u);
						binaryWriter.Write(74565u);
					}
					uint[] array2 = new uint[list.Count];
					for (int num24 = 0; num24 < list.Count; num24++)
					{
						NavMeshInfo navMeshInfo2 = list[num24];
						while (memoryStream2.Position % 64 != 0L)
						{
							binaryWriter.Write((byte)0);
						}
						array2[num24] = (uint)memoryStream2.Position;
						binaryWriter.Write(0uL);
						binaryWriter.Write(0uL);
						binaryWriter.Write((uint)(16 + navMeshInfo2.Heightmap.Texels.Length));
						for (int num25 = 0; num25 < 7; num25++)
						{
							binaryWriter.Write(74565u);
						}
						byte[] buffer2 = NavMeshBuilder.BuildTexPayload(navMeshInfo2);
						binaryWriter.Write(buffer2);
						pageWriter.UpdatePointer(list8[num24], array2[num24] + 48 + 16, 1);
						pageWriter.UpdateUInt32(list4[num24], array2[num24]);
					}
					while (memoryStream2.Position % 4 != 0L)
					{
						binaryWriter.Write((byte)0);
					}
					ulong position7 = (ulong)memoryStream2.Position;
					binaryWriter.Write(Encoding.UTF8.GetBytes("NAV_MESH_HEIGHT_MAP_TEX_1"));
					binaryWriter.Write((byte)0);
					binaryWriter.Write(Encoding.UTF8.GetBytes("RAW_DATA"));
					binaryWriter.Write((byte)0);
					binaryWriter.Write(Encoding.UTF8.GetBytes("_chunk1.0"));
					binaryWriter.Write((byte)0);
					for (int num26 = 0; num26 < list.Count; num26++)
					{
						ulong position8 = (ulong)memoryStream2.Position;
						binaryWriter.Write(Encoding.UTF8.GetBytes(list[num26].LoginItemName + "-heightMapTex"));
						binaryWriter.Write((byte)0);
						long position9 = memoryStream2.Position;
						memoryStream2.Position = array2[num26];
						binaryWriter.Write(position8);
						binaryWriter.Write(position7);
						memoryStream2.Position = position6 + 16 * num26;
						binaryWriter.Write(position8);
						binaryWriter.Write(array2[num26]);
						memoryStream2.Position = position9;
					}
					while (memoryStream2.Position % 16 != 0L)
					{
						binaryWriter.Write((byte)0);
					}
					long position10 = memoryStream2.Position;
					memoryStream2.Position = position5;
					binaryWriter.Write((uint)position10);
					memoryStream2.Position = position10;
					array = memoryStream2.ToArray();
				}
				array3 = memoryStream.ToArray();
				relocTable = pageWriter.RelocTable;
			}
			finally
			{
				if (pageWriter != null)
				{
					((IDisposable)pageWriter).Dispose();
				}
			}
			void HeaderPtr(long num27)
			{
				if (num27 != 0L)
				{
					pageWriter.WritePointer((ulong)num27, 0);
				}
				else
				{
					pageWriter.Write(0uL);
				}
			}
			long PlaceArray(byte[] block)
			{
				if (block.Length != 0)
				{
					while (pageWriter.BaseStream.Position % 4 != 0L)
					{
						pageWriter.Write((byte)0);
					}
					long position12 = pageWriter.BaseStream.Position;
					pageWriter.Write(block);
					return position12;
				}
				return 0L;
			}
			(long Position, List<uint> RelocFields) PlaceTree(CarriedTree tree)
			{
				if (tree.Block.Length == 0)
				{
					return (Position: 0L, RelocFields: new List<uint>());
				}
				while (pageWriter.BaseStream.Position % 16 != 0L)
				{
					pageWriter.Write((byte)0);
				}
				long position12 = pageWriter.BaseStream.Position;
				byte[] array5 = (byte[])tree.Block.Clone();
				foreach (int relocOffset2 in tree.RelocOffsets)
				{
					BitConverter.GetBytes(BitConverter.ToUInt64(array5, relocOffset2) + (ulong)position12).CopyTo(array5, relocOffset2);
				}
				pageWriter.Write(array5);
				return (Position: position12, RelocFields: tree.RelocOffsets.Select((int off) => (uint)(position12 + off)).ToList());
			}
			LoginEntry RegisterLogin(string loginString, string loginStringId, uint value2)
			{
				LoginEntry loginEntry3;
				if (t1x)
				{
					long loginStringSizePointer = pageWriter.WriteUInt64(0uL);
					pageWriter.Write(74565u);
					pageWriter.Write(74565u);
					long loginSize2 = pageWriter.WriteUInt32(value2);
					pageWriter.Write(74565u);
					pageWriter.Write((loginString.Length > 0) ? SidHash.Sid(loginString) : 0);
					long loginStringId2 = pageWriter.WriteUInt64(SidHash.Sid(loginStringId));
					pageWriter.Write(74565u);
					pageWriter.Write(74565u);
					loginEntry3 = new LoginEntry
					{
						LoginString = loginString,
						LoginStringSizePointer = loginStringSizePointer,
						LoginStringId = loginStringId2,
						LoginSize = loginSize2,
						LoginStartOffset = pageWriter.BaseStream.Position
					};
				}
				else
				{
					while (pageWriter.BaseStream.Position % 16 != 0L)
					{
						pageWriter.Write((byte)0);
					}
					long loginStringSizePointer2 = pageWriter.WriteUInt64(0uL);
					long loginStringId3 = pageWriter.WriteUInt64(0uL);
					long loginSize3 = pageWriter.WriteUInt32(value2);
					for (int k = 0; k < 7; k++)
					{
						pageWriter.Write(74565u);
					}
					loginEntry3 = new LoginEntry
					{
						LoginString = loginString,
						LoginStringSizePointer = loginStringSizePointer2,
						LoginStringId = loginStringId3,
						LoginStringIdString = loginStringId,
						LoginSize = loginSize3,
						LoginStartOffset = pageWriter.BaseStream.Position
					};
				}
				loginEntries.Add(loginEntry3);
				return loginEntry3;
			}
		}
		byte[] array4;
		using (MemoryStream memoryStream3 = new MemoryStream())
		{
			using BinaryWriter binaryWriter2 = new BinaryWriter(memoryStream3);
			foreach (PointerReloc item7 in relocTable)
			{
				binaryWriter2.Write(item7.OffsetPage);
				binaryWriter2.Write(item7.PointerPage);
				binaryWriter2.Write(item7.Offset);
			}
			array4 = memoryStream3.ToArray();
			num2 += (ulong)array4.Length;
		}
		long position11 = ndBinaryWriter.BaseStream.Position;
		InsertDataAtOffset(fileStream, position11, array4);
		ndBinaryWriter.UpdateUInt32(pointer5, (uint)position11);
		ndBinaryWriter.UpdateUInt32(pointer6, (uint)relocTable.Count);
		ndBinaryWriter.UpdateUInt32(pointer, (uint)num2);
		fileStream.Position = fileStream.Length;
		if (flag)
		{
			while (fileStream.Length % 16 != 0L)
			{
				fileStream.WriteByte(0);
			}
		}
		long length = fileStream.Length;
		fileStream.Write(array3, 0, array3.Length);
		ndBinaryWriter.UpdateUInt32(list2[0], (uint)length);
		ndBinaryWriter.UpdateUInt32(list2[0] + 4, (uint)array3.Length);
		if (flag)
		{
			ndBinaryWriter.UpdateUInt32(length + 12, (uint)array3.Length);
		}
		if (array3.Length > 1048576)
		{
			Log.Warn($"Data page is {array3.Length / 1024} KB - larger than any original page; the game may not accept it.");
		}
		if (array != null)
		{
			fileStream.Position = fileStream.Length;
			while (fileStream.Length % 16 != 0L)
			{
				fileStream.WriteByte(0);
			}
			long length2 = fileStream.Length;
			fileStream.Write(array, 0, array.Length);
			ndBinaryWriter.UpdateUInt32(list2[1], (uint)length2);
			ndBinaryWriter.UpdateUInt32(list2[1] + 4, (uint)array.Length);
			ndBinaryWriter.UpdateUInt32(list2[1] + 8, 5u);
		}
		Log.Info($"Package compiled: {Path.GetFileName(packagePath)} ({spawnerList.Count} spawners).");
	}

	private static void WriteArrayProperty(NdBinaryWriter pageWriter, SpawnerProperty property)
	{
		string[] parsedValues = property.DataValue.Split(", ");
		switch (property.PropertyName)
		{
		case "NavMeshBlocker":
		{
			RequireCount(2);
			pageWriter.Write(SidHash.Sid(parsedValues[0]));
			pageWriter.Write(ParseUInt64At(1));
			for (int j = 2; j < parsedValues.Length; j++)
			{
				pageWriter.Write(ParseFloatAt(j));
			}
			break;
		}
		case "PerchPointsData":
		{
			RequireCount(3);
			pageWriter.Write(ParseUInt32At(0));
			pageWriter.Write(ParseUInt32At(1));
			pageWriter.Write(ParseUInt64At(2));
			for (int k = 3; k < parsedValues.Length; k++)
			{
				pageWriter.Write(ParseFloatAt(k));
			}
			break;
		}
		case "MoveModData":
		{
			RequireCount(2);
			pageWriter.Write(ParseUInt64At(0));
			pageWriter.Write(ParseUInt64At(1));
			for (int i = 2; i < parsedValues.Length; i++)
			{
				pageWriter.Write(ParseFloatAt(i));
			}
			break;
		}
		default:
			throw new InvalidDataException("Unknown array property type '" + property.PropertyName + "' - the pak cannot be written correctly.");
		}
		float ParseFloatAt(int index)
		{
			if (!float.TryParse(parsedValues[index], NumberStyles.Float, CultureInfo.InvariantCulture, out var result))
			{
				throw new InvalidDataException($"Array property '{property.PropertyName}' element {index + 1} ('{parsedValues[index]}') is not a number.");
			}
			return result;
		}
		uint ParseUInt32At(int index)
		{
			if (!uint.TryParse(parsedValues[index], NumberStyles.Integer, CultureInfo.InvariantCulture, out var result))
			{
				throw new InvalidDataException($"Array property '{property.PropertyName}' element {index + 1} ('{parsedValues[index]}') is not a whole number.");
			}
			return result;
		}
		ulong ParseUInt64At(int index)
		{
			if (!ulong.TryParse(parsedValues[index], NumberStyles.Integer, CultureInfo.InvariantCulture, out var result))
			{
				throw new InvalidDataException($"Array property '{property.PropertyName}' element {index + 1} ('{parsedValues[index]}') is not a whole number.");
			}
			return result;
		}
		void RequireCount(int minimum)
		{
			if (parsedValues.Length < minimum)
			{
				throw new InvalidDataException($"Array property '{property.PropertyName}' needs at least {minimum} comma-separated values but has {parsedValues.Length}.");
			}
		}
	}

	private static bool TryParseVector3(string input, out Vector3 result)
	{
		result = Vector3.Zero;
		string[] array = input.Split(',');
		if (array.Length == 3 && float.TryParse(array[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var result2) && float.TryParse(array[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var result3) && float.TryParse(array[2], NumberStyles.Float, CultureInfo.InvariantCulture, out var result4))
		{
			result = new Vector3(result2, result3, result4);
			return true;
		}
		return false;
	}

	private static void InsertDataAtOffset(FileStream fs, long offset, byte[] data)
	{
		fs.Seek(offset, SeekOrigin.Begin);
		byte[] array = new byte[fs.Length - offset];
		fs.ReadExactly(array);
		fs.Seek(offset, SeekOrigin.Begin);
		fs.Write(data, 0, data.Length);
		fs.Write(array, 0, array.Length);
	}
}
