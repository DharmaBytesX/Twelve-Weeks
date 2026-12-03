using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Text.RegularExpressions;

namespace TLOUSceneEditor.Core;

public class PackageReader
{
	private class PackageLogin
	{
		public string ItemName = "";

		public string LoginName = "";

		public uint LoginSize;

		public ulong LoginDataStartOffset;
	}

	private enum MeshBufferType : byte
	{
		T2_PositionsF = 0,
		T2_Positions_40b = 0x40,
		T2_Uv0 = 65,
		/// <summary>UV0 as plain float32 pairs (grass-field-b blades): these meshes drew without UVs, sampled a transparent corner and vanished.</summary>
		T2_Uv0F = 1
	}

	/// <summary>Sanity caps for counts read from the file (a corrupt count must not allocate gigabytes).</summary>
	private const uint MaxGeometryEntries = 200000u;
	private const uint MaxSubmeshVertices = 2000000u;
	private const uint MaxSubmeshIndices = 6000000u;


	private readonly List<PointerReloc> _pointerRelocs = new List<PointerReloc>();

	private readonly List<byte[]> _pageList = new List<byte[]>();

	/// <summary>File offset of every page (placement record offsets for tools/maps/level_edit.py specs).</summary>
	private readonly List<uint> _pageFileOffsets = new List<uint>();

	// grass / weed / plant placements are loaded again ; the old skip list dropped them because their many
	// overlapping LOD copies and shadow proxies drew as grey slabs. DrawnSubmeshes now keeps only the LOD 0 parts of every prop.

	public static PackageContent? ParsePackage(byte[]? packageData, bool metaDataOnly = false)
	{
		if (packageData == null || packageData.Length == 0)
		{
			return null;
		}
		return new PackageReader().Parse(packageData, metaDataOnly);
	}

	private PackageContent? Parse(byte[] packageData, bool metaDataOnly)
	{
		using MemoryStream input = new MemoryStream(packageData);
		using BinaryReader binaryReader = new BinaryReader(input);
		uint num = binaryReader.ReadUInt32();
		if (num != 2685 && num != 2681)
		{
			Log.Error("Selected file is not a t1x/t2r package file.");
			return null;
		}
		binaryReader.ReadUInt32();
		uint pageIndex = binaryReader.ReadUInt32();
		uint num2 = binaryReader.ReadUInt32();
		uint num3 = binaryReader.ReadUInt32();
		uint num4 = binaryReader.ReadUInt32();
		uint num5 = binaryReader.ReadUInt32();
		binaryReader.ReadUInt32();
		binaryReader.ReadUInt32();
		binaryReader.BaseStream.Position = num4;
		long length = binaryReader.BaseStream.Length;
		List<uint> list = new List<uint>();
		for (int i = 0; i < num3; i++)
		{
			uint num6 = binaryReader.ReadUInt32();
			uint num7 = binaryReader.ReadUInt32();
			list.Add(binaryReader.ReadUInt32());
			if (num6 > length || num7 > length - num6)
			{
				throw new InvalidDataException($"Package page {i} is out of bounds (offset {num6}, size {num7}, file {length} bytes).");
			}
			long position = binaryReader.BaseStream.Position;
			binaryReader.BaseStream.Position = num6;
			_pageList.Add(binaryReader.ReadBytes((int)num7));
			_pageFileOffsets.Add(num6);
			binaryReader.BaseStream.Position = position;
		}
		uint num8 = 0u;
		List<uint[]> list2 = new List<uint[]>();
		for (int j = 0; j < num5; j++)
		{
			uint num9 = binaryReader.ReadUInt32();
			uint num10 = binaryReader.ReadUInt32();
			uint num11 = binaryReader.ReadUInt32();
			list2.Add(new uint[3] { num9, num10, num11 });
			num8 += num11;
		}
		if (list2.Count == 0 || list2[0][1] > length)
		{
			throw new InvalidDataException("Package relocation table is missing or out of bounds.");
		}
		binaryReader.BaseStream.Position = list2[0][1];
		for (int k = 0; k < num8; k++)
		{
			_pointerRelocs.Add(new PointerReloc
			{
				OffsetPage = binaryReader.ReadUInt16(),
				PointerPage = binaryReader.ReadUInt16(),
				Offset = binaryReader.ReadUInt32()
			});
		}
		using NdBinaryReader ndBinaryReader = new NdBinaryReader(_pageList, _pointerRelocs);
		ndBinaryReader.Seek((int)pageIndex, num2);
		ReadPackageLogin(ndBinaryReader);
		uint num12 = ndBinaryReader.ReadUInt32();
		ndBinaryReader.ReadUInt32();
		List<uint[]> list3 = new List<uint[]>();
		for (int l = 0; l < num12; l++)
		{
			uint num13 = ndBinaryReader.ReadUInt32();
			uint num14 = ndBinaryReader.ReadUInt32();
			list3.Add(new uint[2] { num13, num14 });
		}
		List<Spawner> list4 = null;
		List<NavMeshInfo> list5 = null;
		RegionTreeInfo regionTreeInfo = null;
		LevelInfo levelInfo = null;
		FeatureDbInfo featureDbInfo = null;
		Dictionary<(int, uint), int> dictionary = null;
		bool flag = false;
		foreach (uint[] item in list3)
		{
			ndBinaryReader.Seek((int)item[0], item[1]);
			PackageLogin packageLogin = ReadPackageLogin(ndBinaryReader);
			if (packageLogin.LoginName == "SPAWNER_GROUP" && list4 == null)
			{
				list4 = ParseSpawnerGroup(ndBinaryReader);
				continue;
			}
			if (packageLogin.LoginName == "GEOMETRY_1")
			{
				if (metaDataOnly)
				{
					return new PackageContent
					{
						MeshGroupNames = ParseGeometryMetadata(ndBinaryReader)
					};
				}
				// textures (VRAM_DESC stubs) + materials for the Textured draw mode
				long geoPos = ndBinaryReader.Position;
				int geoPage = ndBinaryReader.CurrentPage;
				try
				{
					_readTextures = LoadTextures(ndBinaryReader, list3, packageData);
				}
				catch (Exception exT)
				{
					_readTextures = new Dictionary<ulong, MapTexture>();
					Log.Warn("Texture stubs could not be read: " + exT.Message);
				}
				_readMaterials = new Dictionary<(int, long), MapMaterial?>();
				ndBinaryReader.Seek(geoPage, geoPos);
				var (meshGroups, geometryIsActor) = ParseGeometry(ndBinaryReader);
				_readTextures = null;
				_readMaterials = null;
				return new PackageContent
				{
					MeshGroups = meshGroups,
					GeometryIsActor = geometryIsActor
				};
			}
			if (packageLogin.LoginName == "NAV_MESH_1")
			{
				if (num != 2681)
				{
					if (!flag)
					{
						Log.Warn("This is a T1X package; its nav meshes cannot be edited or preserved on export.");
					}
					flag = true;
					continue;
				}
				if (dictionary == null)
				{
					dictionary = BuildRelocTargetLookup();
				}
				try
				{
					if (list5 == null)
					{
						list5 = new List<NavMeshInfo>();
					}
					list5.Add(NavMeshFormat.Parse(_pageList, dictionary, (int)item[0], (uint)packageLogin.LoginDataStartOffset, packageLogin.LoginSize, packageLogin.ItemName));
				}
				catch (Exception ex)
				{
					Log.Warn("Failed to parse nav mesh '" + packageLogin.ItemName + "': " + ex.Message);
				}
			}
			else if (packageLogin.LoginName == "LEVEL_INFO_4" && levelInfo == null && num == 2681)
			{
				try
				{
					ndBinaryReader.ReadUInt32();
					uint num15 = ndBinaryReader.ReadUInt32();
					PakPointer ptr = ndBinaryReader.ReadPointer();
					PakPointer ptr2 = ndBinaryReader.ReadPointer();
					levelInfo = new LevelInfo();
					if (num15 != 0 && ndBinaryReader.SeekPointer(ptr))
					{
						for (int m = 0; m < num15; m++)
						{
							levelInfo.Sids.Add(ndBinaryReader.ReadUInt64());
						}
					}
					if (ndBinaryReader.SeekPointer(ptr2))
					{
						levelInfo.BlockLevelName = ndBinaryReader.ReadString();
					}
				}
				catch (Exception ex2)
				{
					Log.Warn("Failed to parse level info: " + ex2.Message);
					levelInfo = null;
				}
			}
			else if (packageLogin.LoginName == "FEATURE_DB_2" && featureDbInfo == null && num == 2681)
			{
				if (dictionary == null)
				{
					dictionary = BuildRelocTargetLookup();
				}
				try
				{
					featureDbInfo = FeatureDbFormat.Parse(_pageList, dictionary, (int)item[0], (uint)packageLogin.LoginDataStartOffset, packageLogin.LoginSize, packageLogin.ItemName);
				}
				catch (Exception ex3)
				{
					Log.Warn("Failed to parse cover features: " + ex3.Message);
				}
			}
			else
			{
				if (!(packageLogin.LoginName == "REGION_TREE") || regionTreeInfo != null)
				{
					continue;
				}
				if (num != 2681)
				{
					Log.Warn("This is a T1X package; its region tree cannot be edited or preserved on export.");
					continue;
				}
				if (dictionary == null)
				{
					dictionary = BuildRelocTargetLookup();
				}
				try
				{
					regionTreeInfo = RegionTreeFormat.Parse(_pageList, dictionary, (int)item[0], (uint)packageLogin.LoginDataStartOffset, packageLogin.LoginSize, packageLogin.ItemName);
				}
				catch (Exception ex4)
				{
					Log.Warn("Failed to parse region tree: " + ex4.Message);
				}
			}
		}
		if (list4 == null && list5 == null && regionTreeInfo == null)
		{
			return null;
		}
		return new PackageContent
		{
			Spawners = list4,
			NavMeshes = list5,
			RegionTree = regionTreeInfo,
			LevelInfo = levelInfo,
			FeatureDb = featureDbInfo
		};
	}

	private Dictionary<(int, uint), int> BuildRelocTargetLookup()
	{
		Dictionary<(int, uint), int> dictionary = new Dictionary<(int, uint), int>();
		foreach (PointerReloc pointerReloc in _pointerRelocs)
		{
			dictionary[(pointerReloc.OffsetPage, pointerReloc.Offset)] = pointerReloc.PointerPage;
		}
		return dictionary;
	}

	private static PackageLogin ReadPackageLogin(NdBinaryReader reader)
	{
		string itemName = reader.ReadStringPointerNoIndex();
		string loginName = reader.ReadStringPointerNoIndex();
		uint loginSize = reader.ReadUInt32();
		reader.ReadUInt32();
		reader.ReadUInt64();
		reader.ReadUInt64();
		reader.ReadUInt64();
		return new PackageLogin
		{
			ItemName = itemName,
			LoginName = loginName,
			LoginSize = loginSize,
			LoginDataStartOffset = (ulong)reader.Position
		};
	}

	private static List<Spawner> ParseSpawnerGroup(NdBinaryReader reader)
	{
		List<Spawner> list = new List<Spawner>();
		reader.ReadUInt64();
		PakPointer ptr = reader.ReadPointer();
		ulong num = reader.ReadUInt64();
		reader.ReadPointer();
		reader.ReadUInt64();
		if (num == 0L)
		{
			return list;
		}
		reader.SeekPointer(ptr);
		List<PakPointer> list2 = new List<PakPointer>();
		for (int i = 0; i < (int)num; i++)
		{
			list2.Add(reader.ReadPointer());
		}
		foreach (PakPointer item in list2)
		{
			reader.SeekPointer(item);
			list.Add(ReadSpawner(reader));
		}
		list = list.OrderBy((Spawner s) => Regex.Replace(s.SpawnerName, "\\d+", "")).ThenBy(delegate(Spawner s)
		{
			Match match = Regex.Match(s.SpawnerName, "\\d+");
			return (!match.Success) ? int.MaxValue : int.Parse(match.Value);
		}).ToList();
		foreach (Spawner spawner in list)
		{
			if (spawner.Parent == null)
			{
				continue;
			}
			string parentName = spawner.Parent.SpawnerName;
			List<Spawner> list3 = list.Where((Spawner candidate) => candidate.SpawnerName == parentName).ToList();
			Spawner spawner2 = list3.FirstOrDefault((Spawner candidate) => candidate != spawner);
			if (spawner2 != null)
			{
				if (list3.Count > 2 || (list3.Count == 2 && !list3.Contains(spawner)))
				{
					Log.Warn($"Parent '{parentName}' of '{spawner.SpawnerName}' is ambiguous ({list3.Count} matches); using the first.");
				}
				spawner.Parent = spawner2;
			}
			else if (list3.Count > 0)
			{
				Log.Warn("Spawner '" + spawner.SpawnerName + "' was parented to itself; the link was removed.");
				spawner.Parent = null;
			}
		}
		return list;
	}

	private static Spawner ReadSpawner(NdBinaryReader reader, int parentDepth = 0)
	{
		float x = reader.ReadSingle();
		float y = reader.ReadSingle();
		float z = reader.ReadSingle();
		reader.ReadSingle();
		float x2 = reader.ReadSingle();
		float y2 = reader.ReadSingle();
		float z2 = reader.ReadSingle();
		float w = reader.ReadSingle();
		float x3 = reader.ReadSingle();
		float y3 = reader.ReadSingle();
		float z3 = reader.ReadSingle();
		reader.ReadSingle();
		reader.ReadPointer();
		reader.ReadUInt64();
		reader.ReadBytes(16);
		PakPointer ptr = reader.ReadPointer();
		reader.ReadBytes(24);
		ulong sid = reader.ReadUInt64();
		PakPointer ptr2 = reader.ReadPointer();
		reader.ReadByte();
		reader.ReadByte();
		byte b = reader.ReadByte();
		byte b2 = reader.ReadByte();
		reader.ReadUInt32();
		reader.ReadPointer();
		PakPointer ptr3 = reader.ReadPointer();
		PakPointer ptr4 = reader.ReadPointer();
		reader.ReadUInt32();
		reader.ReadUInt32();
		reader.ReadUInt64();
		reader.ReadUInt64();
		reader.ReadUInt64();
		reader.SeekPointer(ptr);
		string text = reader.ReadString();
		string value = KnownSids.Resolve(sid);
		reader.SeekPointer(ptr2);
		string artGroup = reader.ReadString();
		reader.SeekPointer(ptr4);
		PakPointer ptr5 = reader.ReadPointer();
		ulong num = reader.ReadUInt64();
		reader.SeekPointer(ptr5);
		List<string> list = new List<string>();
		List<PakPointer> list2 = new List<PakPointer>();
		for (int i = 0; i < (int)num; i++)
		{
			list.Add(KnownSids.Resolve(reader.ReadUInt64()));
			list2.Add(reader.ReadPointer());
		}
		List<SpawnerProperty> list3 = new List<SpawnerProperty>();
		for (int j = 0; j < list2.Count; j++)
		{
			reader.SeekPointer(list2[j]);
			ushort num2 = reader.ReadUInt16();
			ushort dataSize = reader.ReadUInt16();
			reader.ReadUInt32();
			PakPointer dataPtr = reader.ReadPointer();
			string text2 = ReadPropertyValue(reader, num2, list[j], text, dataPtr, dataSize);
			if (text2.Length > 0)
			{
				list3.Add(new SpawnerProperty
				{
					PropertyName = list[j],
					DataType = (DataTypes.Table.GetValueOrDefault(num2) ?? ""),
					DataValue = text2
				});
			}
		}
		list3 = list3.OrderBy<SpawnerProperty, string>((SpawnerProperty p) => p.PropertyName, StringComparer.Ordinal).ToList();
		if (!Enum.TryParse<T2RProcessTypes>(value, out var result) && !string.IsNullOrEmpty(value))
		{
			Log.Warn($"Unknown process type '{value}' on spawner '{text}' - treating as None.");
		}
		Spawner spawner = new Spawner
		{
			SpawnerName = text,
			ProcessType = result,
			ArtGroup = artGroup,
			AutoSpawn = (b2 == 0),
			MultiSpawn = (b == 8),
			Position = new Vector3(x, y, z),
			RotationEuler = EulerMath.QuaternionToEulerDegrees(new Quaternion(x2, y2, z2, w)),
			SourceRotationQuaternion = new Quaternion(x2, y2, z2, w),
			Scale = new Vector3(x3, y3, z3),
			SpawnerProperties = list3
		};
		if (reader.SeekPointer(ptr3))
		{
			if (parentDepth < 64)
			{
				spawner.Parent = ReadSpawner(reader, parentDepth + 1);
			}
			else
			{
				Log.Warn("Parent chain of '" + text + "' exceeds 64 levels - possible cycle, ignoring further parents.");
			}
		}
		return spawner;
	}

	private static string ReadPropertyValue(NdBinaryReader reader, ushort dataType, string propertyName, string spawnerName, PakPointer dataPtr, ushort dataSize)
	{
		CultureInfo invariantCulture = CultureInfo.InvariantCulture;
		switch (dataType)
		{
		case 1:
			return reader.ReadInt32().ToString(invariantCulture);
		case 4:
			return reader.ReadSingle().ToString(invariantCulture);
		case 5:
		{
			PakPointer ptr = reader.ReadPointer();
			reader.SeekPointer(ptr);
			return reader.ReadString();
		}
		case 6:
			return ReadArrayPropertyValue(reader, propertyName, spawnerName);
		case 7:
		case 8:
		case 9:
			return string.Format(invariantCulture, "{0}, {1}, {2}", reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle());
		case 13:
			return SidbaseManager.LookupSid(reader.ReadUInt64());
		default:
			Log.Warn($"Unsupported data type for property '{propertyName}': 0x{dataPtr.Pointer:X}, 0x{dataType:X}, 0x{dataSize:X}");
			return "";
		}
	}

	private static string ReadArrayPropertyValue(NdBinaryReader reader, string propertyName, string spawnerName)
	{
		CultureInfo invariantCulture = CultureInfo.InvariantCulture;
		List<string> list = new List<string>();
		switch (propertyName)
		{
		case "NavMeshBlocker":
		{
			list.Add(SidbaseManager.LookupSid(reader.ReadUInt64()));
			ulong num6 = reader.ReadUInt64();
			list.Add(num6.ToString(invariantCulture));
			for (int m = 0; m < (int)num6; m++)
			{
				for (int n = 0; n < 4; n++)
				{
					list.Add(reader.ReadSingle().ToString(invariantCulture));
				}
			}
			return string.Join(", ", list);
		}
		case "PerchPointsData":
		{
			uint num3 = reader.ReadUInt32();
			uint num4 = reader.ReadUInt32();
			ulong num5 = reader.ReadUInt64();
			list.Add(num3.ToString(invariantCulture));
			list.Add(num4.ToString(invariantCulture));
			list.Add(num5.ToString(invariantCulture));
			for (int k = 0; k < (int)num4; k++)
			{
				for (int l = 0; l < 8; l++)
				{
					list.Add(reader.ReadSingle().ToString(invariantCulture));
				}
			}
			return string.Join(", ", list);
		}
		case "MoveModData":
		{
			ulong num = reader.ReadUInt64();
			ulong num2 = reader.ReadUInt64();
			list.Add(num.ToString(invariantCulture));
			list.Add(num2.ToString(invariantCulture));
			for (int i = 0; i < (int)num; i++)
			{
				for (int j = 0; j < 16; j++)
				{
					list.Add(reader.ReadSingle().ToString(invariantCulture));
				}
			}
			return string.Join(", ", list);
		}
		default:
			Log.Warn($"Unknown array data type '{propertyName}' in spawner '{spawnerName}'.");
			return "";
		}
	}

	private (List<MeshGroupData> Groups, bool IsActor) ParseGeometry(NdBinaryReader reader)
	{
		List<MeshGroupData> list = new List<MeshGroupData>();
		uint version = reader.ReadUInt32();
		reader.ReadUInt32();
		reader.ReadUInt32();
		uint num = reader.ReadUInt32();
		uint num2 = reader.ReadUInt32();
		reader.ReadUInt32();
		reader.ReadUInt32();
		reader.ReadUInt32();
		reader.ReadUInt32();
		reader.ReadUInt32();
		reader.ReadPointer();
		PakPointer ptr = reader.ReadPointer();
		PakPointer ptr2 = reader.ReadPointer();
		reader.ReadPointer();
		reader.ReadPointer();
		reader.ReadPointer();
		reader.ReadPointer();
		reader.ReadPointer();
		if (reader.SeekPointer(ptr2))
		{
			List<PakPointer> list2 = new List<PakPointer>();
			if (num2 > MaxGeometryEntries) { Log.Warn($"Geometry instance count {num2} is implausible - clamped to {MaxGeometryEntries}."); num2 = MaxGeometryEntries; }
			for (int i = 0; i < num2; i++)
			{
				list2.Add(reader.ReadPointer());
			}
			Dictionary<int, List<long>> tableStarts = new Dictionary<int, List<long>>();
			if (version < 57)
			{
				// a prop's own submeshes are the table entries from its first one up to the next prop's first one (the 'count' field is a fixed window: too short for the level-section
				// meshes - ground, curbs, stair steps - and too long for small props whose LOD copies the AABB rule below trims)
				foreach (PakPointer pre in list2)
				{
					if (!reader.SeekPointer(pre)) { continue; }
					reader.Position += 128L;
					PakPointer d3 = reader.ReadPointer();
					if (!reader.SeekPointer(d3)) { continue; }
					reader.Position += 48 + 8 + 8;
					PakPointer tp = reader.ReadPointer();
					if (!reader.SeekPointer(tp)) { continue; }
					if (!tableStarts.TryGetValue(reader.CurrentPage, out List<long>? tl)) { tableStarts[reader.CurrentPage] = tl = new List<long>(); }
					tl.Add(reader.Position);
				}
				foreach (List<long> tl in tableStarts.Values) { tl.Sort(); }
			}
			foreach (PakPointer item in list2)
			{
				if (!reader.SeekPointer(item))
				{
					continue;
				}
				// placement record file offset (stride 0x110): +0x98 -> lightmap draw items, +0xD4 count (LevelLightmap.PlacementUv2)
				int ppg = reader.CurrentPage;
				long placementOffset = (ppg >= 0 && ppg < _pageFileOffsets.Count) ? _pageFileOffsets[ppg] + reader.Position : -1;
				Matrix4x4 matrix4x = ReadMatrix(reader);
				ReadMatrix(reader);
				PakPointer ptr3 = reader.ReadPointer();
				reader.ReadUInt64();
				PakPointer ptr4 = reader.ReadPointer();
				reader.ReadPointer();
				reader.ReadPointer();
				reader.Position += 32L;
				uint num3 = Math.Min(reader.ReadUInt32(), MaxGeometryEntries);
				List<Matrix4x4> list3 = new List<Matrix4x4>();
				List<(Vector3 Min, Vector3 Max)> instBoxes = new List<(Vector3, Vector3)>();
				List<long> recordOffsets = new List<long>();
				if (reader.SeekPointer(ptr4))
				{
					long position = reader.Position;
					int pg = reader.CurrentPage;
					long pageStart = (pg >= 0 && pg < _pageFileOffsets.Count) ? _pageFileOffsets[pg] : -1;
					for (int j = 0; j < num3; j++)
					{
						reader.Position = position + j * 128;
						recordOffsets.Add(pageStart >= 0 ? pageStart + position + j * 128 : -1);
						list3.Add(ReadMatrix(reader));
						instBoxes.Add((new Vector3(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle()), default));
						reader.ReadSingle();
						instBoxes[instBoxes.Count - 1] = (instBoxes[instBoxes.Count - 1].Min, new Vector3(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle()));
					}
				}
				if (!reader.SeekPointer(ptr3))
				{
					continue;
				}
				for (int k = 0; k < 12; k++)
				{
					reader.ReadSingle();
				}
				string fileNameWithoutExtension = Path.GetFileNameWithoutExtension(reader.ReadStringPointer());
				reader.ReadUInt64();
				PakPointer submeshTablePtr = reader.ReadPointer();
				// group record layout. Format 0x39 (TLOU2, 0xb0 bytes): submesh list count at +0x84. Formats below 0x38 (Part I 0x37, 0x98 bytes): count at +0x7c
				// (the engine's 0x37 -> 0x38 upgrade, exe+1418990xx, copies old +0x7c to new +0x84; old +0x84 is another field, 7 / 8 / 10). Reading +0x84 on Part I
				// gave 13 of the 54 merged submeshes of hun-financial-libertyave-plaza-ext and dropped plaza benches / concrete pieces.
				reader.Position += (version < 56) ? 52L : 60L;
				uint submeshCount = Math.Min(reader.ReadUInt32(), MaxGeometryEntries);
				if (version < 57 && version >= 56 && reader.SeekPointer(submeshTablePtr) && tableStarts.TryGetValue(reader.CurrentPage, out List<long>? starts))
				{
					long me = reader.Position;
					int ix = starts.BinarySearch(me);
					while (ix > 0 && starts[ix - 1] == me) { ix--; }
					long next = ix >= 0 ? starts.FirstOrDefault(v => v > me) : 0;
					if (next > 0 && (next - me) / 16 > submeshCount)
					{
						submeshCount = (uint)Math.Min((next - me) / 16, 4096);
					}
					else if (next > 0 && (next - me) / 16 > 0 && (next - me) / 16 < submeshCount)
					{
						submeshCount = (uint)((next - me) / 16);
					}
				}
				_readPageOffsets = _pageFileOffsets;
				List<MeshData> meshes = DrawnSubmeshes(ReadSubmeshes(reader, submeshTablePtr, submeshCount, version, mapBranch: true));
				int num4 = 0;
				Dictionary<int, List<MeshData>> ownCache = new Dictionary<int, List<MeshData>>();
				foreach (Matrix4x4 item2 in list3)
				{
					string name = ((list3.Count > 1) ? $"{((fileNameWithoutExtension.Length > 1) ? fileNameWithoutExtension : Random.Shared.Next().ToString())}-{num4}" : fileNameWithoutExtension);
					num4++;
					list.Add(new MeshGroupData
					{
						Name = name,
						Meshes = (version < 57 && num4 - 1 < instBoxes.Count) ? OwnSubmeshes(meshes, instBoxes[num4 - 1].Min, instBoxes[num4 - 1].Max, ownCache) : meshes,
						Transform = item2 * matrix4x,
						RecordOffset = (num4 - 1 < recordOffsets.Count) ? recordOffsets[num4 - 1] : -1,
						PlacementOffset = placementOffset,
						AssetPath = fileNameWithoutExtension
					});
				}
			}
			return (Groups: list, IsActor: false);
		}
		if (reader.SeekPointer(ptr))
		{
			List<PakPointer> list4 = new List<PakPointer>();
			if (num > MaxGeometryEntries) { Log.Warn($"Geometry group count {num} is implausible - clamped to {MaxGeometryEntries}."); num = MaxGeometryEntries; }
			for (int l = 0; l < num; l++)
			{
				list4.Add(reader.ReadPointer());
			}
			foreach (PakPointer item3 in list4)
			{
				if (reader.SeekPointer(item3))
				{
					for (int m = 0; m < 12; m++)
					{
						reader.ReadSingle();
					}
					string text = reader.ReadStringPointer();
					reader.ReadUInt64();
					PakPointer submeshTablePtr2 = reader.ReadPointer();
					reader.Position += (version < 56) ? 52L : 60L;          // count at +0x7c below format 0x38 (see the map branch)
					uint submeshCount2 = Math.Min(reader.ReadUInt32(), MaxGeometryEntries);
					_readPageOffsets = _pageFileOffsets;
					List<MeshData> meshes2 = ReadSubmeshes(reader, submeshTablePtr2, submeshCount2, version, mapBranch: false);
					list.Add(new MeshGroupData
					{
						Name = ((text.Length > 0) ? text : ("group_" + Random.Shared.Next())),
						Meshes = meshes2
					});
				}
			}
			return (Groups: list, IsActor: true);
		}
		return (Groups: list, IsActor: false);
	}

	/// <summary>the submeshes the game draws up close: a prop's group holds every LOD level ("|LOD_1|", "|LoD_2|", "bush_LOD3|") and its shadow
	/// proxy ("shadowProxy", "_collision_shadow", "_col_shadows") side by side; drawing them all stacked 3-5 copies of every bush / grass clump and the
	/// proxies as solid blobs. Keeps the list as it is when the filter would leave nothing (Part I levels have no submesh names).</summary>
	internal static List<MeshData> DrawnSubmeshes(List<MeshData> all)
	{
		if (all.Count < 2)
		{
			return all;
		}
		List<MeshData> keep = all.Where(m => !IsLodCopyOrProxy(m.SourcePath)).ToList();
		return keep.Count > 0 && keep.Count < all.Count ? keep : all;
	}

	internal static bool IsLodCopyOrProxy(string path)
	{
		if (string.IsNullOrEmpty(path))
		{
			return false;
		}
		int ma = path.IndexOf(".ma|", StringComparison.OrdinalIgnoreCase);
		string[] tok = (ma >= 0 ? path.Substring(ma + 4) : path).Split('|');
		foreach (string t0 in tok)
		{
			string t = t0.ToLowerInvariant();
			// also "trunk1_shadow_proxy" and the "_shadow_" group ("_shadow_|_shadow_canopy|..."): drew as grey slabs under the canopies
			if (t.Contains("shadowproxy") || t.Contains("shadow_proxy") || t.Contains("_collision_shadow") || t.Contains("_col_shadow") || t.StartsWith("_shadow_", StringComparison.Ordinal))
			{
				return true;
			}
			// "lod_1" / "lod1" / "lod_group_1|lod_2" level tokens, "bush_lod1" / "polysurface1_lod2" part names; "lod_group_3" and "lod0" stay
			int at = t.LastIndexOf("lod", StringComparison.Ordinal);
			if (at >= 0 && !t.StartsWith("lod_group", StringComparison.Ordinal) && !t.StartsWith("lodgroup", StringComparison.Ordinal) && !t.StartsWith("autolodgroup", StringComparison.Ordinal))
			{
				string rest = t.Substring(at + 3).TrimStart('_');
				if (rest.Length > 0 && rest.All(char.IsDigit) && rest != "0" && (at == 0 || t[at - 1] == '_'))
				{
					return true;
				}
			}
		}
		return false;
	}

	/// <summary>Part I levels (GEOMETRY_1 format 0x37 / 0x35): the group record's submesh list is a window into the level's whole submesh table, not the
	/// prop's own meshes (a floodlight drew its box plus the chair and stairs of the next props). The prop's own meshes are the table's first k entries whose
	/// header AABBs union to the placement record's local AABB (the 64 bytes after its matrix); LOD copies share a part's box and come after it. No prefix
	/// matches (about 10 %): the entries inside the record's box, else the first one.</summary>
	private static List<MeshData> OwnSubmeshes(List<MeshData> table, Vector3 bmin, Vector3 bmax, Dictionary<int, List<MeshData>> cache)
	{
		const float tol = 0.03f;
		Vector3 mn = new Vector3(float.MaxValue), mx = new Vector3(float.MinValue);
		int found = -1;
		for (int k = 0; k < table.Count; k++)
		{
			mn = Vector3.Min(mn, table[k].HdrMin);
			mx = Vector3.Max(mx, table[k].HdrMax);
			if ((mn - bmin).Length() < tol && (mx - bmax).Length() < tol)
			{
				found = k + 1;
				break;
			}
		}
		if (found < 0)
		{
			List<MeshData> inside = table.Where(m => m.Vertices.Count > 0 && m.HdrMin.X >= bmin.X - tol && m.HdrMin.Y >= bmin.Y - tol && m.HdrMin.Z >= bmin.Z - tol && m.HdrMax.X <= bmax.X + tol && m.HdrMax.Y <= bmax.Y + tol && m.HdrMax.Z <= bmax.Z + tol).ToList();
			found = inside.Count > 0 ? -2 - inside.Count : 1;
			if (found <= -3)
			{
				int key = -1000 - inside.Count * 7919 - (int)(bmin.X * 100);
				if (!cache.TryGetValue(key, out List<MeshData>? lst))
				{
					cache[key] = lst = inside;
				}
				return lst;
			}
		}
		if (found >= table.Count)
		{
			return table;
		}
		if (!cache.TryGetValue(found, out List<MeshData>? own))
		{
			own = table.Take(found).ToList();
			// level-section props (ground, curbs, stair steps of a whole map section): the placement box is complete after the first parts, the rest are further
			// parts with boxes of their own, not LOD copies (a LOD copy repeats the box of a part before it)
			const float boxTol = 0.05f;
			for (int k = found; k < table.Count; k++)
			{
				MeshData m = table[k];
				if (m.Vertices.Count == 0) { continue; }
				bool dup = false;
				foreach (MeshData e in own)
				{
					if ((m.HdrMin - e.HdrMin).Length() < boxTol && (m.HdrMax - e.HdrMax).Length() < boxTol) { dup = true; break; }
				}
				if (!dup) { own.Add(m); }
			}
			cache[found] = own;
		}
		return own;
	}

	private static Matrix4x4 ReadMatrix(NdBinaryReader reader)
	{
		return new Matrix4x4(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle());
	}

	[ThreadStatic] private static List<uint>? _readPageOffsets;

	[ThreadStatic] private static Dictionary<ulong, MapTexture>? _readTextures;

	[ThreadStatic] private static Dictionary<(int, long), MapMaterial?>? _readMaterials;

	/// <summary>every VRAM_DESC item of the pak: hash -> texture stub. Items are listed per page (u16 count at page +18, 16-byte entries at +20, item
	/// header offset at entry +8; tools/models/ndpak.py); data offset +8 after the 48-byte item header counts from the end of the pages (the texture trailer).</summary>
	private Dictionary<ulong, MapTexture> LoadTextures(NdBinaryReader reader, List<uint[]> items, byte[] packageData)
	{
		Dictionary<ulong, MapTexture> map = new Dictionary<ulong, MapTexture>();
		long raw = 0;
		for (int i = 0; i < _pageList.Count; i++)
		{
			raw = Math.Max(raw, (long)_pageFileOffsets[i] + _pageList[i].Length);
		}
		string CStr(byte[] pg, long o)
		{
			if (o < 0 || o >= pg.Length)
			{
				return "";
			}
			int e = (int)o;
			while (e < pg.Length && pg[e] != 0 && e - o < 512)
			{
				e++;
			}
			return System.Text.Encoding.UTF8.GetString(pg, (int)o, e - (int)o);
		}
		for (int pi = 0; pi < _pageList.Count; pi++)
		{
			byte[] pg = _pageList[pi];
			if (pg.Length < 20)
			{
				continue;
			}
			int cnt = BitConverter.ToUInt16(pg, 18);
			for (int k = 0; k < cnt; k++)
			{
				try
				{
					int eo = 20 + 16 * k + 8;
					if (eo + 4 > pg.Length)
					{
						break;
					}
					long io = BitConverter.ToUInt32(pg, eo);
					if (io + 136 > pg.Length || CStr(pg, (long)BitConverter.ToUInt64(pg, (int)io + 8)) != "VRAM_DESC")
					{
						continue;
					}
					int d = (int)io + 48;
					uint off = BitConverter.ToUInt32(pg, d + 8);
					uint size = BitConverter.ToUInt32(pg, d + 16);
					ulong hash = BitConverter.ToUInt64(pg, d + 24);
					int fmt = (int)BitConverter.ToUInt32(pg, d + 40);
					int mips = (int)BitConverter.ToUInt32(pg, d + 48);
					int w = (int)BitConverter.ToUInt32(pg, d + 52);
					int h = (int)BitConverter.ToUInt32(pg, d + 56);
					string path = CStr(pg, d + 80);
					long at = raw + off;
					if (size == 0 || at + size > packageData.Length || w <= 0 || h <= 0 || w > 8192 || h > 8192)
					{
						continue;
					}
					byte[] data = new byte[size];
					Buffer.BlockCopy(packageData, (int)at, data, 0, (int)size);
					map.TryAdd(hash, new MapTexture { Hash = hash, Path = path, Format = fmt, Width = w, Height = h, Mips = mips, Data = data });
				}
				catch (Exception ex) when (ex is ArgumentException || ex is IndexOutOfRangeException || ex is OverflowException)
				{
				}
			}
		}
		DebugTextures = map.Count;
		return map;
	}

	/// <summary>counters of the last geometry parse (texture self-test).</summary>
	public static int DebugTextures, DebugSlots, DebugSlotHits, DebugSlotMisses;
	public static string DebugFirstMiss = "";

	private static readonly string[] LightmapSlots = { "g_tLmLightDir", "g_tLmLightColor", "g_tLmBaseColor", "g_tLmBentNormal" };

	/// <summary>material record (tools/part1/lightbake/materials.py): +0 name, +0x18 constants {name, value ptr, u32 count} x 24 B, +0x20 texture slots x 0x30 B
	/// {name, ..., +0x18 -> entry whose +8 = VRAM hash}; the slot array runs on into the next material, so stop at the second g_tLmLightDir.</summary>
	private static MapMaterial? ResolveMaterial(NdBinaryReader reader, PakPointer matPtr)
	{
		if (_readMaterials == null || !reader.SeekPointer(matPtr))
		{
			return null;
		}
		(int, long) key = (reader.CurrentPage, reader.Position);
		if (_readMaterials.TryGetValue(key, out MapMaterial? known))
		{
			return known;
		}
		MapMaterial? mat = null;
		try
		{
			int pg = reader.CurrentPage;
			long m = reader.Position;
			mat = new MapMaterial { Name = reader.ReadStringPointer() };
			reader.Seek(pg, m + 0x18);
			PakPointer cp = reader.ReadPointer();
			PakPointer sp = reader.ReadPointer();
			Dictionary<string, float[]> consts = new Dictionary<string, float[]>();
			if (reader.SeekPointer(cp))
			{
				int apg = reader.CurrentPage;
				long a = reader.Position;
				for (int j = 0; j < 32; j++)
				{
					reader.Seek(apg, a + 24 * j);
					string nm = reader.ReadStringPointer();
					if (!nm.StartsWith("g_"))
					{
						break;
					}
					PakPointer vp = reader.ReadPointer();
					uint c = reader.ReadUInt32();
					if (c >= 1 && c <= 4 && !consts.ContainsKey(nm) && reader.SeekPointer(vp))
					{
						float[] f = new float[c];
						for (int k = 0; k < c; k++)
						{
							f[k] = reader.ReadSingle();
						}
						consts[nm] = f;
					}
				}
			}
			Dictionary<string, ulong> slots = new Dictionary<string, ulong>();
			if (reader.SeekPointer(sp))
			{
				int bpg = reader.CurrentPage;
				long b = reader.Position;
				int seenLm = 0;
				for (int k = 0; k < 48; k++)
				{
					reader.Seek(bpg, b + 0x30 * k);
					string nm = reader.ReadStringPointer();
					if (!nm.StartsWith("g_t"))
					{
						break;
					}
					if (nm == LightmapSlots[0] && ++seenLm > 1)
					{
						break;
					}
					if (Array.IndexOf(LightmapSlots, nm) >= 0 || slots.ContainsKey(nm))
					{
						continue;
					}
					reader.Seek(bpg, b + 0x30 * k + 0x18);
					PakPointer ep = reader.ReadPointer();
					if (reader.SeekPointer(ep))
					{
						reader.Position += 8;
						ulong hh = reader.ReadUInt64();
						slots[nm] = hh;
						DebugSlots++;
						if (_readTextures != null && _readTextures.ContainsKey(hh)) { DebugSlotHits++; }
						else { DebugSlotMisses++; if (DebugFirstMiss.Length == 0) { DebugFirstMiss = nm + " " + hh.ToString("x16"); } }
					}
				}
			}
			mat.Slots = slots;
			MapTexture? Tex(string slot) => slots.TryGetValue(slot, out ulong h) && _readTextures != null && _readTextures.TryGetValue(h, out MapTexture? t) ? t : null;
			mat.Albedo = Tex("g_tNdFetchBaseColor01Map") ?? Tex("g_tNdFetchTripleBaseColor02Map");
			mat.AdjustMask = Tex("g_tNdFetchBaseColorAdjustMask01Map");   // SDK composer tint weight
			foreach (string s in slots.Keys)
			{
				// layered materials (LayerBlend): every layer colour texture
				if (s.Length == 24 && s.StartsWith("g_tNdFetchBaseColor", StringComparison.Ordinal) && s.EndsWith("Map", StringComparison.Ordinal) && Tex(s) is MapTexture lt)
				{
					(mat.LayerTextures ??= new Dictionary<string, MapTexture>())[s] = lt;
				}
			}
			if (mat.Albedo == null)
			{
				foreach (string s in slots.Keys)
				{
					if (s.Contains("BaseColor") && s.EndsWith("Map") && Tex(s) is MapTexture t2)
					{
						mat.Albedo = t2;
						break;
					}
				}
			}
			float mul = consts.TryGetValue("g_finalBaseColorMultiplier", out float[]? mm) ? mm[0] : 1f;
			if (consts.TryGetValue("g_baseColor01", out float[]? bc) && bc.Length >= 3)
			{
				// constants are linear: back to sRGB for display
				mat.BaseColor = new Vector3(ToSrgb(bc[0] * mul), ToSrgb(bc[1] * mul), ToSrgb(bc[2] * mul));
			}
			foreach (string s in slots.Keys)
			{
				if (s.Contains("Transparency") || s.Contains("Opacity") || s.Contains("Alpha"))
				{
					mat.AlphaTested = true;
					mat.Opacity ??= Tex(s);
				}
			}
		}
		catch (Exception ex) when (ex is EndOfStreamException || ex is ArgumentException || ex is IndexOutOfRangeException || ex is OverflowException)
		{
		}
		if (mat != null && mat.Name.Length > 0)
		{
			mat.Id = MapMaterial.IdOf(mat.Name);
			if (!mat.IsPlaceholder)
			{
				MapMaterial.ById[mat.Id] = mat;
			}
		}
		_readMaterials[key] = mat;
		return mat;
	}

	private static float ToSrgb(float l)
	{
		l = Math.Clamp(l, 0f, 1f);
		return l <= 0.0031308f ? l * 12.92f : 1.055f * MathF.Pow(l, 1f / 2.4f) - 0.055f;
	}

	private static List<MeshData> ReadSubmeshes(NdBinaryReader reader, PakPointer submeshTablePtr, uint submeshCount, uint version, bool mapBranch)
	{
		List<MeshData> list = new List<MeshData>();
		if (!reader.SeekPointer(submeshTablePtr))
		{
			return list;
		}
		List<PakPointer> list2 = new List<PakPointer>();
		for (int i = 0; i < submeshCount; i++)
		{
			list2.Add(reader.ReadPointer());
			reader.ReadUInt64();
		}
		foreach (PakPointer item in list2)
		{
			if (!reader.SeekPointer(item))
			{
				continue;
			}
			try
			{
			long recFile = (_readPageOffsets != null && reader.CurrentPage >= 0 && reader.CurrentPage < _readPageOffsets.Count) ? _readPageOffsets[reader.CurrentPage] + reader.Position : -1;
			float[] hdr = new float[8];
			for (int j = 0; j < 8; j++)
			{
				hdr[j] = reader.ReadSingle();
			}
			string srcPath = reader.ReadStringPointer();
			string name = srcPath.Split('|').Last();
			reader.ReadPointer();
			PakPointer ptr = reader.ReadPointer();
			reader.ReadPointer();
			PakPointer ptr2 = reader.ReadPointer();
			PakPointer matPtr = reader.ReadPointer();   // submesh +0x48 = material record
			reader.ReadUInt64();
			reader.ReadPointer();
			reader.ReadPointer();
			reader.ReadPointer();
			reader.ReadPointer();
			reader.ReadStringPointer();
			bool flag;
			if (mapBranch)
			{
				flag = version == 53 || version == 55;   // Part I converted levels are GEOMETRY_1 format 0x37 (55): 176-byte submesh records, stream counts 8 bytes earlier (same layout as 53) - read at the 0x39 offsets they gave 0 vertices
			}
			else
			{
				bool flag2 = ((version == 53 || version == 55) ? true : false);
				flag = flag2;
			}
			uint num;
			uint num2;
			if (flag)
			{
				reader.ReadUInt32();
				num = reader.ReadUInt32();
				num2 = reader.ReadUInt32();
				reader.ReadUInt32();
				reader.ReadUInt32();
				reader.ReadUInt32();
			}
			else
			{
				reader.ReadUInt32();
				reader.ReadUInt32();
				reader.ReadUInt32();
				num = reader.ReadUInt32();
				num2 = reader.ReadUInt32();
				reader.ReadUInt32();
			}
			for (int k = 0; k < 6; k++)
			{
				reader.ReadUInt32();
			}
			ulong matId = reader.ReadUInt64();   // +0xB0 (format 0x39): StringId64 of the real material (MeshData.MaterialId)
			reader.ReadUInt64();
			MeshData meshData = new MeshData
			{
				Name = name,
				SourcePath = srcPath,
				FileOffset = recFile,
				MaterialId = flag ? 0 : matId,
				HdrMin = new Vector3(hdr[0], hdr[1], hdr[2]),
				HdrMax = new Vector3(hdr[4], hdr[5], hdr[6])
			};
			if (num > MaxSubmeshIndices || num2 > MaxSubmeshVertices)
			{
				Log.Warn($"Submesh '{name}': implausible size ({num} indices, {num2} vertex streams) - skipped.");
				reader.CountBadGeometry();
				continue;
			}
			if (reader.SeekPointer(ptr2))
			{
				for (int l = 0; l < num / 3; l++)
				{
					meshData.Indices.Add(reader.ReadUInt16());
					meshData.Indices.Add(reader.ReadUInt16());
					meshData.Indices.Add(reader.ReadUInt16());
				}
			}
			if (reader.SeekPointer(ptr))
			{
				for (int m = 0; m < num2; m++)
				{
					reader.SeekPointer(ptr);
					reader.Position += m * 64;
					PakPointer ptr3 = reader.ReadPointer();
					uint num3 = reader.ReadUInt32();
					if (num3 > MaxSubmeshVertices) { reader.CountBadGeometry(); continue; }
					reader.ReadUInt32();
					reader.ReadUInt32();
					byte b = reader.ReadByte();
					reader.ReadByte();
					reader.ReadByte();
					reader.ReadByte();
					byte b2 = reader.ReadByte();
					byte b3 = reader.ReadByte();
					byte b4 = reader.ReadByte();
					byte b5 = reader.ReadByte();
					byte strideBits = reader.ReadByte();
					reader.ReadByte();
					reader.ReadUInt16();
					Vector3 vector = new Vector3(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle());
					reader.ReadSingle();
					Vector3 vector2 = new Vector3(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle());
					reader.ReadSingle();
					if (!reader.SeekPointer(ptr3))
					{
						continue;
					}
					int sem = b & 0x3F;
					int slot = LayerBlend.SlotOfSemantic(sem);
					if (slot >= 0 && _readMaterials != null && num3 > 0 && LayerBlend.Wants(meshData.MaterialId))
					{
						// layered materials: vertex colour sets / extra UV sets (LayerBlend), 4 floats per vertex
						float[]? attr = ReadAttributeStream(reader, num3, (b & 0x40) != 0, sem == 4 || sem == 6 ? 4 : 2, b2, b3, b4, b5, strideBits, vector, vector2);
						if (attr != null)
						{
							(meshData.Streams ??= new Dictionary<int, float[]>())[slot] = attr;
						}
						continue;
					}
					switch ((MeshBufferType)b)
					{
					case MeshBufferType.T2_PositionsF:
					{
						if (b2 == 16 && b3 == 16 && b4 == 16)   // four (or three) half floats a vertex: thin cables and the like
						{
							int step = b5 == 16 ? 8 : 6;
							byte[] half = reader.ReadBytes((int)num3 * step);
							for (int at = 0; at + step <= half.Length; at += step)
							{
								meshData.Vertices.Add(new Vector3((float)BitConverter.ToHalf(half, at), (float)BitConverter.ToHalf(half, at + 2), (float)BitConverter.ToHalf(half, at + 4)));
							}
							break;
						}
						for (int num7 = 0; num7 < num3; num7++)
						{
							meshData.Vertices.Add(new Vector3(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle()));
						}
						break;
					}
						case MeshBufferType.T2_Uv0:
						{
							if (_readMaterials == null || meshData.UVs != null || b2 == 0 || b2 > 32 || b3 > 32)
							{
								break;
							}
							int uvBytes = (int)(num3 * (b2 + b3) / 8 + 1024);
							BitReader uvReader = new BitReader(reader.ReadBytes(uvBytes));
							List<Vector2> uvs = new List<Vector2>((int)num3);
							for (int n = 0; n < num3; n++)
							{
								uint u = uvReader.ReadBits(b2);
								uint v = uvReader.ReadBits(b3);
								uvs.Add(new Vector2(u * vector.X + vector2.X, v * vector.Y + vector2.Y));
							}
							meshData.UVs = uvs;
							break;
						}
						case MeshBufferType.T2_Uv0F:
						{
							if (_readMaterials == null || meshData.UVs != null || b2 != b3 || (b2 != 32 && b2 != 16))
							{
								break;
							}
							List<Vector2> uvf = new List<Vector2>((int)num3);
							for (int n = 0; n < num3; n++)
							{
								uvf.Add(b2 == 32 ? new Vector2(reader.ReadSingle(), reader.ReadSingle()) : new Vector2((float)BitConverter.UInt16BitsToHalf(reader.ReadUInt16()), (float)BitConverter.UInt16BitsToHalf(reader.ReadUInt16())));
							}
							meshData.UVs = uvf;
							break;
						}
						case MeshBufferType.T2_Positions_40b:
						{
						int byteCount = (int)(num3 * (b2 + b3 + b4) / 8 + 1024);
						BitReader bitReader = new BitReader(reader.ReadBytes(byteCount));
						for (int n = 0; n < num3; n++)
						{
							uint num4 = bitReader.ReadBits(b2);
							uint num5 = bitReader.ReadBits(b3);
							uint num6 = bitReader.ReadBits(b4);
							meshData.Vertices.Add(new Vector3(num4, num5, num6) * vector + vector2);
						}
						break;
					}
					}
				}
			}
				if (_readMaterials != null)
				{
					if (meshData.UVs != null && meshData.UVs.Count != meshData.Vertices.Count)
					{
						meshData.UVs = null;
					}
					meshData.Material = ResolveMaterial(reader, matPtr);
				}
				list.Add(meshData);
				}
				catch (Exception ex) when (ex is EndOfStreamException || ex is ArgumentException || ex is IndexOutOfRangeException || ex is OverflowException)
			{
				reader.CountBadGeometry();
			}
		}
		return list;
	}

	/// <summary>one vertex attribute stream as 4 floats per vertex. Quantized (type bit 0x40): the components are bit-packed one after
	/// the other (widths b2..b5, LSB first), value = bits * scale + offset; a width of 0 gives the offset. Plain: components of 16 bits are
	/// halves, 32 bits floats, 8 bits unorm, every vertex strideBits apart (descriptor +0x1c).</summary>
	private static float[]? ReadAttributeStream(NdBinaryReader reader, uint count, bool quantized, int comps, byte w0, byte w1, byte w2, byte w3, byte strideBits, Vector3 scale, Vector3 offset)
	{
		byte[] widths = { w0, w1, w2, w3 };
		float[] sc = { scale.X, scale.Y, scale.Z, 1f }, of = { offset.X, offset.Y, offset.Z, 0f };
		float[] o = new float[count * 4];
		if (quantized)
		{
			int bits = 0;
			for (int c = 0; c < 4; c++)
			{
				if (widths[c] > 32)
				{
					return null;
				}
				bits += widths[c];
			}
			BitReader br = new BitReader(reader.ReadBytes((int)(count * bits / 8 + 16)));
			for (int i = 0; i < count; i++)
			{
				for (int c = 0; c < 4; c++)
				{
					uint v = br.ReadBits(widths[c]);
					o[i * 4 + c] = c < 3 && c < comps ? v * sc[c] + of[c] : 0f;
				}
			}
			return o;
		}
		int stride = strideBits / 8;
		int w = widths[0];
		if (stride <= 0 || (w != 8 && w != 16 && w != 32) || stride > 64)
		{
			return null;
		}
		byte[] raw = reader.ReadBytes((int)(count * stride));
		if (raw.Length < count * stride)
		{
			return null;
		}
		int n = Math.Min(comps, stride * 8 / w);
		for (int i = 0; i < count; i++)
		{
			for (int c = 0; c < n; c++)
			{
				int at = i * stride + c * w / 8;
				o[i * 4 + c] = w == 16 ? (float)BitConverter.ToHalf(raw, at) : w == 32 ? BitConverter.ToSingle(raw, at) : raw[at] / 255f;
			}
		}
		return o;
	}

	private List<string> ParseGeometryMetadata(NdBinaryReader reader)
	{
		List<string> list = new List<string>();
		reader.ReadUInt32();
		reader.ReadUInt32();
		reader.ReadUInt32();
		uint num = reader.ReadUInt32();
		for (int i = 0; i < 6; i++)
		{
			reader.ReadUInt32();
		}
		reader.ReadPointer();
		PakPointer ptr = reader.ReadPointer();
		for (int j = 0; j < 6; j++)
		{
			reader.ReadPointer();
		}
		if (reader.SeekPointer(ptr))
		{
			List<PakPointer> list2 = new List<PakPointer>();
			for (int k = 0; k < num; k++)
			{
				list2.Add(reader.ReadPointer());
			}
			foreach (PakPointer item in list2)
			{
				if (reader.SeekPointer(item))
				{
					for (int l = 0; l < 12; l++)
					{
						reader.ReadSingle();
					}
					list.Add(reader.ReadStringPointer());
				}
			}
		}
		return list;
	}
}
