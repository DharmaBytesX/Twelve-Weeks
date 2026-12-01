using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Text;
using TLOUSceneEditor.Editing;

namespace TLOUSceneEditor.Core;

public static class SelfTest
{
	private sealed class RawPak
	{
		public sealed class RawLogin
		{
			public string Item = "";

			public string Name = "";

			public int Page;

			public uint DataOffset;

			public uint Size;
		}

		public readonly List<byte[]> Pages = new List<byte[]>();

		public readonly Dictionary<(int Page, uint Offset), int> RelocTargets = new Dictionary<(int, uint), int>();

		public readonly List<RawLogin> Logins = new List<RawLogin>();

		private readonly List<(ushort OffsetPage, uint Offset)> _relocFields = new List<(ushort, uint)>();

		public RawPak(byte[] data)
		{
			uint num = BitConverter.ToUInt32(data, 0);
			if (num != 2681)
			{
				throw new InvalidDataException($"not a T2R pak (magic {num})");
			}
			uint index = BitConverter.ToUInt32(data, 8);
			uint num2 = BitConverter.ToUInt32(data, 12);
			uint num3 = BitConverter.ToUInt32(data, 16);
			uint num4 = BitConverter.ToUInt32(data, 20);
			uint num5 = BitConverter.ToUInt32(data, 24);
			int num6 = (int)num4;
			for (int i = 0; i < num3; i++)
			{
				uint num7 = BitConverter.ToUInt32(data, num6);
				uint num8 = BitConverter.ToUInt32(data, num6 + 4);
				num6 += 12;
				byte[] array = new byte[num8];
				Array.Copy(data, num7, array, 0L, num8);
				Pages.Add(array);
			}
			uint num9 = 0u;
			uint num10 = 0u;
			for (int j = 0; j < num5; j++)
			{
				if (j == 0)
				{
					num10 = BitConverter.ToUInt32(data, num6 + 4);
				}
				num9 += BitConverter.ToUInt32(data, num6 + 8);
				num6 += 12;
			}
			num6 = (int)num10;
			for (int k = 0; k < num9; k++)
			{
				ushort item = BitConverter.ToUInt16(data, num6);
				ushort value = BitConverter.ToUInt16(data, num6 + 2);
				uint item2 = BitConverter.ToUInt32(data, num6 + 4);
				num6 += 8;
				RelocTargets[(item, item2)] = value;
				_relocFields.Add((item, item2));
			}
			byte[] value2 = Pages[(int)index];
			uint num11 = num2 + 48;
			uint num12 = BitConverter.ToUInt32(value2, (int)num11);
			num11 += 8;
			for (int l = 0; l < num12; l++)
			{
				uint num13 = BitConverter.ToUInt32(value2, (int)num11);
				uint num14 = BitConverter.ToUInt32(value2, (int)(num11 + 4));
				num11 += 8;
				byte[] value3 = Pages[(int)num13];
				RawLogin item3 = new RawLogin
				{
					Item = PageString((int)num13, BitConverter.ToUInt64(value3, (int)num14)),
					Name = PageString((int)num13, BitConverter.ToUInt64(value3, (int)(num14 + 8))),
					Page = (int)num13,
					DataOffset = num14 + 48,
					Size = BitConverter.ToUInt32(value3, (int)(num14 + 16))
				};
				Logins.Add(item3);
				string PageString(int page, ulong offset)
				{
					byte[] array2 = Pages[page];
					int num15 = Array.IndexOf(array2, (byte)0, (int)offset);
					return Encoding.UTF8.GetString(array2, (int)offset, num15 - (int)offset);
				}
			}
		}

		public HashSet<uint> RelocOffsetsWithin(int page, uint start, uint size)
		{
			HashSet<uint> hashSet = new HashSet<uint>();
			foreach (var (num, num2) in _relocFields)
			{
				if (num == page && num2 >= start && num2 < start + size)
				{
					hashSet.Add(num2 - start);
				}
			}
			return hashSet;
		}
	}

	public static int Run()
	{
		List<string> failures = new List<string>();
		Spawner obj = new Spawner
		{
			SpawnerName = "parent-spawner-1",
			ProcessType = T2RProcessTypes.SimpleObject,
			ArtGroup = "barrel-wood-hvk",
			Position = new Vector3(1.5f, 2.25f, -3.75f),
			RotationEuler = new Vector3(30f, 45f, 60f),
			Scale = new Vector3(1f, 2f, 0.5f),
			AutoSpawn = true,
			MultiSpawn = false
		};
		int num = 3;
		List<SpawnerProperty> list = new List<SpawnerProperty>(num);
		CollectionsMarshal.SetCount(list, num);
		Span<SpawnerProperty> span = CollectionsMarshal.AsSpan(list);
		span[0] = new SpawnerProperty
		{
			PropertyName = "NavBlockerType",
			DataType = "Int32",
			DataValue = "3"
		};
		span[1] = new SpawnerProperty
		{
			PropertyName = "size-x",
			DataType = "Float",
			DataValue = "2.5"
		};
		span[2] = new SpawnerProperty
		{
			PropertyName = "state-script",
			DataType = "String",
			DataValue = "ss-test-script"
		};
		obj.SpawnerProperties = list;
		Spawner spawner = obj;
		Spawner obj2 = new Spawner
		{
			SpawnerName = "child-spawner-1",
			ProcessType = T2RProcessTypes.ProcessNavBlocker,
			ArtGroup = "",
			Parent = spawner,
			Position = new Vector3(-10f, 0f, 42.5f),
			RotationEuler = Vector3.Zero,
			Scale = Vector3.One,
			AutoSpawn = false,
			MultiSpawn = true
		};
		num = 3;
		List<SpawnerProperty> list2 = new List<SpawnerProperty>(num);
		CollectionsMarshal.SetCount(list2, num);
		Span<SpawnerProperty> span2 = CollectionsMarshal.AsSpan(list2);
		span2[0] = new SpawnerProperty
		{
			PropertyName = "spawn-offset",
			DataType = "Vector3_7",
			DataValue = "1, 2.5, -3"
		};
		span2[1] = new SpawnerProperty
		{
			PropertyName = "some-id",
			DataType = "StringId64",
			DataValue = "#00ABCDEF12345678"
		};
		span2[2] = new SpawnerProperty
		{
			PropertyName = "NavMeshBlocker",
			DataType = "Array",
			DataValue = "#1122334455667788, 2, 1, 2, 3, 4, 5, 6, 7, 8"
		};
		obj2.SpawnerProperties = list2;
		Spawner item = obj2;
		Spawner item2 = new Spawner
		{
			SpawnerName = "pos-1",
			ProcessType = T2RProcessTypes.None,
			ArtGroup = "",
			Position = Vector3.Zero,
			AutoSpawn = true
		};
		string text = Path.Combine(Path.GetTempPath(), "tlou-selftest.pak");
		List<Spawner> list3 = new List<Spawner> { spawner, item, item2 };
		PackageWriter.BuildPackage(text, list3);
		PackageContent? packageContent = PackageReader.ParsePackage(File.ReadAllBytes(text));
		Check(packageContent?.Spawners != null, "parse returned spawners");
		List<Spawner> list4 = packageContent?.Spawners ?? new List<Spawner>();
		Check(list4.Count == 3, $"spawner count (got {list4.Count})");
		foreach (Spawner original in list3)
		{
			Spawner spawner2 = list4.FirstOrDefault((Spawner s) => s.SpawnerName == original.SpawnerName);
			if (spawner2 == null)
			{
				failures.Add("spawner '" + original.SpawnerName + "' missing after round trip");
				continue;
			}
			string spawnerName = original.SpawnerName;
			Check(spawner2.ProcessType == original.ProcessType, spawnerName + ": process type");
			Check(spawner2.ArtGroup == original.ArtGroup, spawnerName + ": art group");
			Check(spawner2.AutoSpawn == original.AutoSpawn, spawnerName + ": auto spawn");
			Check(spawner2.MultiSpawn == original.MultiSpawn, spawnerName + ": multi spawn");
			Check((spawner2.Position - original.Position).Length() < 1E-05f, $"{spawnerName}: position ({spawner2.Position} vs {original.Position})");
			Check((spawner2.Scale - original.Scale).Length() < 1E-05f, spawnerName + ": scale");
			Quaternion quaternion = EulerMath.EulerDegreesToQuaternion(original.RotationEuler);
			Quaternion quaternion2 = EulerMath.EulerDegreesToQuaternion(spawner2.RotationEuler);
			float num2 = MathF.Abs(Quaternion.Dot(quaternion, quaternion2));
			Check(num2 > 0.99999f, $"{spawnerName}: rotation (quat dot {num2})");
			Check(spawner2.SpawnerProperties.Count == original.SpawnerProperties.Count, $"{spawnerName}: property count ({spawner2.SpawnerProperties.Count} vs {original.SpawnerProperties.Count})");
			foreach (SpawnerProperty property in original.SpawnerProperties)
			{
				SpawnerProperty spawnerProperty = spawner2.FindProperty(property.PropertyName) ?? spawner2.SpawnerProperties.FirstOrDefault((SpawnerProperty p) => SidHash.Sid(p.PropertyName) == SidHash.Sid(property.PropertyName));
				if (spawnerProperty == null)
				{
					failures.Add(spawnerName + ": property '" + property.PropertyName + "' missing");
					continue;
				}
				Check(spawnerProperty.DataType == property.DataType, $"{spawnerName}.{property.PropertyName}: data type ('{spawnerProperty.DataType}' vs '{property.DataType}')");
				Check(spawnerProperty.DataValue == property.DataValue, $"{spawnerName}.{property.PropertyName}: value ('{spawnerProperty.DataValue}' vs '{property.DataValue}')");
			}
		}
		Check(list4.FirstOrDefault((Spawner s) => s.SpawnerName == "child-spawner-1")?.Parent?.SpawnerName == "parent-spawner-1", "child: parent relationship");
		string text2 = Path.Combine(Path.GetTempPath(), "tlou-selftest-2.pak");
		PackageWriter.BuildPackage(text2, list4);
		byte[] array = File.ReadAllBytes(text);
		byte[] array2 = File.ReadAllBytes(text2);
		if (!((ReadOnlySpan<byte>)array).SequenceEqual((ReadOnlySpan<byte>)array2))
		{
			int num3 = -1;
			for (int num4 = 0; num4 < Math.Min(array.Length, array2.Length); num4++)
			{
				if (array[num4] != array2[num4])
				{
					num3 = num4;
					break;
				}
			}
			string value = ((num3 >= 0) ? Convert.ToHexString(array.AsSpan(Math.Max(0, num3 - 8), 24)) : "");
			string value2 = ((num3 >= 0) ? Convert.ToHexString(array2.AsSpan(Math.Max(0, num3 - 8), 24)) : "");
			Check(condition: false, $"write->read->write byte determinism ({array.Length} vs {array2.Length} bytes; first diff at 0x{num3:X}: {value} vs {value2})");
		}
		File.Delete(text);
		File.Delete(text2);
		RunNavMeshTests(failures);
		RunRegionTreeTests(failures);
		RunLevelInfoTests(failures);
		RunFeatureDbTests(failures);
		if (failures.Count == 0)
		{
			Console.WriteLine("SELFTEST PASS: pak round trip is consistent.");
			return 0;
		}
		Console.WriteLine($"SELFTEST FAIL ({failures.Count}):");
		foreach (string item3 in failures)
		{
			Console.WriteLine("  - " + item3);
		}
		return 1;
		void Check(bool condition, string what)
		{
			if (!condition)
			{
				failures.Add(what);
			}
		}
	}

	private static void RunNavMeshTests(List<string> failures)
	{
		List<string> list = (from p in new string[4] { "shipyard-ingame.pak", "hospital-ingame.pak", "camp-ingame.pak", "house-ingame.pak" }.Select(FindSamplePak)
			where p != null
			select (p)).ToList();
		if (list.Count == 0)
		{
			Console.WriteLine("selftest: no sample paks found, skipping nav mesh tests.");
			return;
		}
		int num = 0;
		int num2 = 0;
		int num3 = 0;
		int num4 = 0;
		int num5 = 0;
		int num6 = 0;
		foreach (string item5 in list)
		{
			string fileName = Path.GetFileName(item5);
			RawPak rawPak;
			try
			{
				rawPak = new RawPak(File.ReadAllBytes(item5));
			}
			catch (Exception ex)
			{
				failures.Add("navmesh: raw parse " + fileName + ": " + ex.Message);
				continue;
			}
			foreach (RawPak.RawLogin login in rawPak.Logins)
			{
				if (login.Name != "NAV_MESH_1")
				{
					continue;
				}
				num2++;
				NavMeshInfo navMeshInfo;
				try
				{
					navMeshInfo = NavMeshFormat.Parse(rawPak.Pages, rawPak.RelocTargets, login.Page, login.DataOffset, login.Size, login.Item);
				}
				catch (Exception ex2)
				{
					failures.Add($"navmesh: parse {fileName}/{login.Item}: {ex2.Message}");
					continue;
				}
				NavBuildResult navBuildResult = NavMeshBuilder.Build(navMeshInfo, login.DataOffset);
				byte[] array = new byte[login.Size];
				Array.Copy(rawPak.Pages[login.Page], login.DataOffset, array, 0L, login.Size);
				foreach (var proximityField in navBuildResult.ProximityFields)
				{
					int item = proximityField.FieldOffset;
					Array.Copy(array, item, navBuildResult.Blob, item, 8);
				}
				Array.Copy(array, navBuildResult.TexPointerFieldOffset, navBuildResult.Blob, navBuildResult.TexPointerFieldOffset, 8);
				if (navBuildResult.Blob.AsSpan().SequenceEqual(array))
				{
					num++;
				}
				else
				{
					int num7 = 0;
					for (int num8 = Math.Min(navBuildResult.Blob.Length, array.Length); num7 < num8 && navBuildResult.Blob[num7] == array[num7]; num7++)
					{
					}
					failures.Add($"navmesh: {fileName}/{login.Item} blob differs (len {navBuildResult.Blob.Length} vs {array.Length}, first diff 0x{num7:X})");
				}
				HashSet<uint> hashSet = rawPak.RelocOffsetsWithin(login.Page, login.DataOffset, login.Size);
				HashSet<uint> hashSet2 = (from o in navBuildResult.InBlobRelocOffsets.Concat(navBuildResult.ProximityFields.Select(((int FieldOffset, int PolyIndex) f) => f.FieldOffset)).Append(navBuildResult.TexPointerFieldOffset)
					select (uint)o).ToHashSet();
				Check(hashSet.SetEquals(hashSet2), $"{fileName}/{login.Item}: reloc field set differs ({hashSet.Count} vs {hashSet2.Count})");
				foreach (var proximityField2 in navBuildResult.ProximityFields)
				{
					int item2 = proximityField2.FieldOffset;
					int item3 = proximityField2.PolyIndex;
					num4++;
					int index = rawPak.RelocTargets[(login.Page, login.DataOffset + (uint)item2)];
					ulong sourceIndex = BitConverter.ToUInt64(array, item2);
					byte[] array2 = NavMeshBuilder.BuildProximityRecord(navMeshInfo.Polys[item3].Proximity);
					byte[] array3 = new byte[array2.Length];
					Array.Copy(rawPak.Pages[index], (long)sourceIndex, array3, 0L, array2.Length);
					if (array2.AsSpan().SequenceEqual(array3))
					{
						num3++;
						continue;
					}
					failures.Add($"navmesh: {fileName}/{login.Item} poly {item3} proximity record differs");
				}
				RawPak.RawLogin rawLogin = rawPak.Logins.FirstOrDefault((RawPak.RawLogin l) => l.Name == "NAV_MESH_HEIGHT_MAP_TEX_1" && l.Item == login.Item + "-heightMapTex");
				if (rawLogin != null)
				{
					num6++;
					byte[] array4 = NavMeshBuilder.BuildTexPayload(navMeshInfo);
					byte[] array5 = new byte[rawLogin.Size];
					Array.Copy(rawPak.Pages[rawLogin.Page], rawLogin.DataOffset, array5, 0L, rawLogin.Size);
					if (array4.AsSpan().SequenceEqual(array5))
					{
						num5++;
						continue;
					}
					failures.Add($"navmesh: {fileName}/{login.Item} tex payload differs");
				}
				else
				{
					failures.Add($"navmesh: {fileName}/{login.Item} has no heightMapTex login");
				}
			}
		}
		Console.WriteLine($"selftest: nav identity {num}/{num2} blobs, {num3}/{num4} proximity records, {num5}/{num6} tex payloads across {list.Count} pak(s).");
		PackageContent packageContent = PackageReader.ParsePackage(File.ReadAllBytes(list[0]));
		if (packageContent?.Spawners != null)
		{
			List<NavMeshInfo> navMeshes = packageContent.NavMeshes;
			if (navMeshes != null && navMeshes.Count > 0)
			{
				string text = Path.Combine(Path.GetTempPath(), "tlou-selftest-nav1.pak");
				string text2 = Path.Combine(Path.GetTempPath(), "tlou-selftest-nav2.pak");
				try
				{
					PackageWriter.BuildPackage(text, packageContent.Spawners, packageContent.NavMeshes);
					PackageContent packageContent2 = PackageReader.ParsePackage(File.ReadAllBytes(text));
					Check(packageContent2?.Spawners?.Count == packageContent.Spawners.Count, "spawner count after export");
					Check(packageContent2?.NavMeshes?.Count == packageContent.NavMeshes.Count, $"mesh count after export ({packageContent2?.NavMeshes?.Count} vs {packageContent.NavMeshes.Count})");
					if (packageContent2?.NavMeshes != null)
					{
						for (int num9 = 0; num9 < Math.Min(packageContent2.NavMeshes.Count, packageContent.NavMeshes.Count); num9++)
						{
							byte[] blob = NavMeshBuilder.Build(packageContent.NavMeshes[num9], 0u).Blob;
							if (!MemoryExtensions.SequenceEqual(other: NavMeshBuilder.Build(packageContent2.NavMeshes[num9], 0u).Blob, span: blob.AsSpan()))
							{
								Check(condition: false, "mesh '" + packageContent.NavMeshes[num9].Name + "' model changed across the export cycle");
								break;
							}
						}
						PackageWriter.BuildPackage(text2, packageContent2.Spawners, packageContent2.NavMeshes);
						Check(File.ReadAllBytes(text).AsSpan().SequenceEqual(File.ReadAllBytes(text2)), "second-generation export not byte-identical");
					}
					CheckContainerInvariants(text, failures, "multi-mesh", expectRegionTreeFirst: false);
					PackageContent packageContent3 = PackageReader.ParsePackage(File.ReadAllBytes(list[0]));
					NavMeshInfo mesh = packageContent3.NavMeshes.First((NavMeshInfo m) => m.Polys.Count > 4);
					NavMeshDocument navMeshDocument = new NavMeshDocument();
					Vector3 vector = mesh.Polys[0].Verts[0] + new Vector3(0.35f, 0.15f, -0.4f);
					navMeshDocument.MoveVertexWelded(mesh, mesh.Polys[0].Verts[0], vector);
					mesh.Dirty = (mesh.GeometryDirty = true);
					PackageWriter.BuildPackage(text, packageContent3.Spawners, packageContent3.NavMeshes);
					NavMeshInfo navMeshInfo2 = PackageReader.ParsePackage(File.ReadAllBytes(text))?.NavMeshes?.FirstOrDefault((NavMeshInfo m) => m.LoginItemName == mesh.LoginItemName);
					Check(navMeshInfo2 != null, "edited mesh missing after export");
					if (navMeshInfo2 != null)
					{
						Vector3 vector2 = mesh.WorldPosition + vector;
						Check((navMeshInfo2.WorldPosition + navMeshInfo2.Polys[0].Verts[0] - vector2).Length() < 0.0001f, "edited vert did not survive (world position)");
						Check(LocalBboxCenter(navMeshInfo2).Length() < 0.001f, "exported mesh is not re-centered on its vert bbox");
						Check(navMeshInfo2.Polys.All((NavPoly p) => p.Proximity != null), "regenerated proximity records missing");
						Check(navMeshInfo2.Heightmap.Texels.Length == navMeshInfo2.Heightmap.Width * navMeshInfo2.Heightmap.Height, "regenerated heightmap inconsistent");
						Check(!navMeshInfo2.GeometryDirty, "GeometryDirty should reset after regeneration");
					}
					Check(mesh.GeometryDirty, "export mutated the live document's GeometryDirty flag");
					PackageContent packageContent4 = PackageReader.ParsePackage(File.ReadAllBytes(list[0]));
					NavMeshInfo edgeMesh = packageContent4.NavMeshes.First((NavMeshInfo m) => m.Polys.Count > 4);
					int count = edgeMesh.Edges.Count;
					NavEdge navEdge = new NavEdge
					{
						A = edgeMesh.Polys[0].Verts[0],
						B = edgeMesh.Polys[0].Verts[1],
						SidA = NavMeshInfo.Sid("selftest-edge"),
						Flag = 1
					};
					navEdge.XzLength = (float)Math.Sqrt(((double)navEdge.B.X - (double)navEdge.A.X) * ((double)navEdge.B.X - (double)navEdge.A.X) + ((double)navEdge.B.Z - (double)navEdge.A.Z) * ((double)navEdge.B.Z - (double)navEdge.A.Z));
					edgeMesh.Edges.Add(navEdge);
					edgeMesh.Polys[0].RegisteredEdges.Add(count);
					if (!edgeMesh.Symbols.Contains(navEdge.SidA))
					{
						edgeMesh.Symbols.Add(navEdge.SidA);
					}
					edgeMesh.Dirty = (edgeMesh.GeometryDirty = true);
					PackageWriter.BuildPackage(text, packageContent4.Spawners, packageContent4.NavMeshes);
					NavMeshInfo navMeshInfo3 = PackageReader.ParsePackage(File.ReadAllBytes(text))?.NavMeshes?.FirstOrDefault((NavMeshInfo m) => m.LoginItemName == edgeMesh.LoginItemName);
					Check(navMeshInfo3 != null && navMeshInfo3.Edges.Count == count + 1, "added edge did not survive export");
					if (navMeshInfo3 != null && navMeshInfo3.Edges.Count == count + 1)
					{
						List<NavEdge> edges = navMeshInfo3.Edges;
						NavEdge navEdge2 = edges[edges.Count - 1];
						Check(navEdge2.SidA == navEdge.SidA && (navEdge2.A - navEdge.A).Length() < 1E-06f, "edge fields did not survive export");
						Check(navMeshInfo3.Symbols.Contains(navEdge.SidA), "edge sid missing from symbols after export");
						Check(navMeshInfo3.Polys.SelectMany((NavPoly p) => p.RegisteredEdges).Contains(count), "added edge not registered to any poly");
					}
					NavMeshDocument navMeshDocument2 = new NavMeshDocument();
					NavMeshInfo navMeshInfo4 = navMeshDocument2.CreateMesh("nav-selftest", new Vector3(10f, 1f, -5f));
					navMeshDocument2.AddPoly(navMeshInfo4, new Vector3(2f, 0f, 0f));
					Spawner item4 = new Spawner
					{
						SpawnerName = "scratch-spawner-1",
						ProcessType = T2RProcessTypes.SimpleObject,
						Position = new Vector3(10f, 1f, -5f),
						AutoSpawn = true
					};
					PackageWriter.BuildPackage(text, new List<Spawner> { item4 }, navMeshDocument2.Meshes);
					PackageContent? packageContent5 = PackageReader.ParsePackage(File.ReadAllBytes(text));
					NavMeshInfo navMeshInfo5 = packageContent5?.NavMeshes?.FirstOrDefault();
					Check(packageContent5 != null && packageContent5.NavMeshes?.Count == 1, "created-from-scratch mesh count after export");
					if (navMeshInfo5 != null)
					{
						Check(navMeshInfo5.Name == "nav-selftest", "created mesh name ('" + navMeshInfo5.Name + "')");
						Check(navMeshInfo5.Polys.Count == 2, $"created mesh poly count ({navMeshInfo5.Polys.Count})");
						Check(navMeshInfo5.OptionSets.Count == 2, "created mesh option sets");
						Check(navMeshInfo5.Polys.All((NavPoly p) => p.OptionsIdx == 1), "created mesh poly options index");
						Check(navMeshInfo5.Polys.All((NavPoly p) => p.Proximity != null), "created mesh proximity records");
						Check(navMeshInfo5.Heightmap.Texels.Length == navMeshInfo5.Heightmap.Width * navMeshInfo5.Heightmap.Height, "created mesh heightmap");
						Check(LocalBboxCenter(navMeshInfo5).Length() < 0.001f, "created mesh not re-centered");
						Vector3 vector3 = new Vector3(10f, 1f, -5f) + LocalBboxCenter(navMeshInfo4);
						Check((navMeshInfo5.WorldPosition + LocalBboxCenter(navMeshInfo5) - navMeshInfo5.WorldPosition).Length() < 0.001f && (navMeshInfo5.WorldPosition - vector3).Length() < 0.001f, $"created mesh world position ({navMeshInfo5.WorldPosition} vs {vector3})");
						Check(navMeshInfo5.PostsRows.Count == 2 && navMeshInfo5.PostsRows[0].Contains(0) && navMeshInfo5.PostsRows[1].Contains(1), "created mesh posts rows missing self bits");
					}
					CheckContainerInvariants(text, failures, "scratch", expectRegionTreeFirst: false);
					return;
				}
				finally
				{
					if (File.Exists(text))
					{
						File.Delete(text);
					}
					if (File.Exists(text2))
					{
						File.Delete(text2);
					}
				}
			}
		}
		failures.Add("navmesh: sample pak did not parse into spawners + nav meshes");
		void Check(bool condition, string what)
		{
			if (!condition)
			{
				failures.Add("navmesh: " + what);
			}
		}
	}

	private static void CheckContainerInvariants(string pakPath, List<string> failures, string label, bool expectRegionTreeFirst)
	{
		RawPak rawPak = new RawPak(File.ReadAllBytes(pakPath));
		byte[] value = File.ReadAllBytes(pakPath);
		List<string> list = rawPak.Logins.Select((RawPak.RawLogin l) => l.Name).ToList();
		string[] array = new string[3] { "FEATURE_DB_2", "SPLINE_TABLE", "TAG_INT" };
		foreach (string text in array)
		{
			Check(list.Contains(text), "export missing companion login " + text);
		}
		Check(list.Contains("LEVEL_INFO_3") || list.Contains("LEVEL_INFO_4"), "export missing LEVEL_INFO login");
		int condition;
		if (list.Count >= 3)
		{
			if (list[list.Count - 1] == "TAG_INT")
			{
				if (list[list.Count - 2] == "SPLINE_TABLE")
				{
					condition = ((list[list.Count - 3] == "FEATURE_DB_2") ? 1 : 0);
					goto IL_0127;
				}
			}
		}
		condition = 0;
		goto IL_0127;
		IL_0127:
		Check((byte)condition != 0, "companion logins not last three in the login table");
		if (expectRegionTreeFirst)
		{
			Check(list.Count > 0 && list[0] == "REGION_TREE", "REGION_TREE not first in the login table");
		}
		uint num2 = BitConverter.ToUInt32(value, 16);
		Check(num2 == 2, $"nav-bearing export should have 2 pages (got {num2})");
		uint num3 = BitConverter.ToUInt32(value, 20);
		for (int num4 = 0; num4 < num2; num4++)
		{
			uint num5 = BitConverter.ToUInt32(value, (int)num3 + 12 * num4 + 4);
			Check(num5 % 16 == 0, $"page {num4} size 0x{num5:X} not 16-aligned");
			Check(BitConverter.ToUInt16(rawPak.Pages[num4], 18) >= 1, $"page {num4} has a 0-login in-page header");
		}
		uint num6 = BitConverter.ToUInt32(value, 28);
		uint num7 = BitConverter.ToUInt32(value, (int)(num6 + 4));
		Check(num7 % 16 == 0 && num7 == ((num6 + 96 + 15) & 0xFFFFFFF0u), $"reloc record block at 0x{num7:X} not at align16 after the 0x60 fixup table");
		foreach (RawPak.RawLogin login in rawPak.Logins)
		{
			Check((login.DataOffset - 48) % 8 == 0, $"login header {login.Name}/{login.Item} not 8-aligned");
		}
		Check(rawPak.RelocTargets.Values.All((int pg) => pg == 0 || pg == 1), "reloc targets reference unexpected pages");
		void Check(bool flag, string what)
		{
			if (!flag)
			{
				failures.Add("container[" + label + "]: " + what);
			}
		}
	}

	private static Vector3 LocalBboxCenter(NavMeshInfo nav)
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
		if (!(vector.X > vector2.X))
		{
			return (vector + vector2) * 0.5f;
		}
		return Vector3.Zero;
	}

	private static void RunRegionTreeTests(List<string> failures)
	{
		List<string> list = (from p in new string[4] { "shipyard-ingame.pak", "hospital-ingame.pak", "camp-ingame.pak", "house-ingame.pak" }.Select(FindSamplePak)
			where p != null
			select (p)).ToList();
		if (list.Count == 0)
		{
			Console.WriteLine("selftest: no sample paks found, skipping region tree tests.");
			return;
		}
		int num = 0;
		int num2 = 0;
		foreach (string item in list)
		{
			string fileName = Path.GetFileName(item);
			RawPak rawPak;
			try
			{
				rawPak = new RawPak(File.ReadAllBytes(item));
			}
			catch (Exception ex)
			{
				failures.Add("regiontree: raw parse " + fileName + ": " + ex.Message);
				continue;
			}
			foreach (RawPak.RawLogin login in rawPak.Logins)
			{
				if (login.Name != "REGION_TREE")
				{
					continue;
				}
				num2++;
				RegionTreeInfo tree;
				try
				{
					tree = RegionTreeFormat.Parse(rawPak.Pages, rawPak.RelocTargets, login.Page, login.DataOffset, login.Size, login.Item);
				}
				catch (Exception ex2)
				{
					failures.Add("regiontree: parse " + fileName + ": " + ex2.Message);
					continue;
				}
				RegionTreeFormat.RegionTreeBuildResult regionTreeBuildResult = RegionTreeFormat.Build(tree, login.DataOffset);
				byte[] array = new byte[login.Size];
				Array.Copy(rawPak.Pages[login.Page], login.DataOffset, array, 0L, login.Size);
				if (regionTreeBuildResult.Span.AsSpan().SequenceEqual(array))
				{
					num++;
				}
				else
				{
					int num3 = 0;
					for (int num4 = Math.Min(regionTreeBuildResult.Span.Length, array.Length); num3 < num4 && regionTreeBuildResult.Span[num3] == array[num3]; num3++)
					{
					}
					failures.Add($"regiontree: {fileName} span differs (len {regionTreeBuildResult.Span.Length} vs {array.Length}, first diff 0x{num3:X})");
				}
				HashSet<uint> hashSet = rawPak.RelocOffsetsWithin(login.Page, login.DataOffset, login.Size);
				HashSet<uint> hashSet2 = regionTreeBuildResult.RelocOffsets.Select((int o) => (uint)o).ToHashSet();
				Check(hashSet.SetEquals(hashSet2), $"{fileName}: reloc field set differs ({hashSet.Count} vs {hashSet2.Count})");
			}
		}
		Console.WriteLine($"selftest: region tree identity {num}/{num2} spans across {list.Count} pak(s).");
		PackageContent packageContent = PackageReader.ParsePackage(File.ReadAllBytes(list[0]));
		if (packageContent?.Spawners == null || packageContent.RegionTree == null)
		{
			failures.Add("regiontree: sample pak did not parse into spawners + region tree");
			return;
		}
		string text = Path.Combine(Path.GetTempPath(), "tlou-selftest-rt1.pak");
		string text2 = Path.Combine(Path.GetTempPath(), "tlou-selftest-rt2.pak");
		try
		{
			PackageWriter.BuildPackage(text, packageContent.Spawners, packageContent.NavMeshes, packageContent.RegionTree);
			PackageContent packageContent2 = PackageReader.ParsePackage(File.ReadAllBytes(text));
			Check(packageContent2?.RegionTree != null, "region tree missing after export");
			if (packageContent2?.RegionTree != null)
			{
				Check(packageContent2.RegionTree.Regions.Count == packageContent.RegionTree.Regions.Count, $"region count after export ({packageContent2.RegionTree.Regions.Count} vs {packageContent.RegionTree.Regions.Count})");
				byte[] span = RegionTreeFormat.Build(packageContent.RegionTree, 0u).Span;
				Check(MemoryExtensions.SequenceEqual(other: RegionTreeFormat.Build(packageContent2.RegionTree, 0u).Span, span: span.AsSpan()), "region tree model changed across the export cycle");
				PackageWriter.BuildPackage(text2, packageContent2.Spawners, packageContent2.NavMeshes, packageContent2.RegionTree);
				Check(File.ReadAllBytes(text).AsSpan().SequenceEqual(File.ReadAllBytes(text2)), "second-generation export not byte-identical");
			}
			CheckContainerInvariants(text, failures, "region-tree", expectRegionTreeFirst: true);
			PackageContent packageContent3 = PackageReader.ParsePackage(File.ReadAllBytes(list[0]));
			RegionInfo regionInfo = new RegionInfo
			{
				Name = "selftest-region-1"
			};
			regionInfo.Corners.AddRange(new Vector3[5]
			{
				new Vector3(100f, 5f, 100f),
				new Vector3(108f, 5f, 100f),
				new Vector3(108f, 5f, 106f),
				new Vector3(100f, 5.5f, 106f),
				new Vector3(98f, 5f, 103f)
			});
			regionInfo.Tags.Add(new RegionTag
			{
				Key = 960346203759766679uL,
				IsSid = true,
				Sid = 5008278420455340480uL
			});
			regionInfo.Tags.Add(new RegionTag
			{
				Key = 11789600199441636386uL,
				IsSid = false,
				Int = 1
			});
			regionInfo.Tags.Add(new RegionTag
			{
				Key = 8415387489477942148uL,
				IsSid = false,
				Int = 0
			});
			packageContent3.RegionTree.Regions.Add(regionInfo);
			packageContent3.RegionTree.Dirty = (packageContent3.RegionTree.GeometryDirty = true);
			PackageWriter.BuildPackage(text, packageContent3.Spawners, packageContent3.NavMeshes, packageContent3.RegionTree);
			Check(packageContent3.RegionTree.GeometryDirty, "export mutated the live tree's GeometryDirty flag");
			Check(regionInfo.Volumes.Count == 0, "export synthesized volumes into the live region");
			PackageContent packageContent4 = PackageReader.ParsePackage(File.ReadAllBytes(text));
			RegionInfo regionInfo2 = packageContent4?.RegionTree?.Regions.FirstOrDefault((RegionInfo r) => r.Name == "selftest-region-1");
			Check(regionInfo2 != null, "created region missing after export");
			if (regionInfo2 != null)
			{
				Check(regionInfo2.Corners.Count == 5, $"created region corner count ({regionInfo2.Corners.Count})");
				Check(regionInfo2.Volumes.Count == 3 && regionInfo2.Volumes.All((List<RegionFace> v) => v.Count == 6), $"created region volumes ({regionInfo2.Volumes.Count} prisms)");
				Check(regionInfo2.Tags.Count == 3, $"created region tag count ({regionInfo2.Tags.Count})");
				Check(regionInfo2.ObservedBy == 5008278420455340480L, "created region observed-by class");
				var (value, value2) = RegionTreeFormat.RegionWorldAabb(regionInfo2);
				Check(value.X > 90f && value2.X < 115f && value2.Y - value.Y > 2f, $"created region volume AABB ({value} .. {value2})");
				Check(value.X < 98.5f && value2.X > 107.5f && value.Z < 100.5f && value2.Z > 105.5f, "created region volumes do not span the corners");
			}
			if (packageContent4?.RegionTree != null)
			{
				RegionTreeInfo regionTree = packageContent4.RegionTree;
				Check(regionTree.GridOrigin.X <= 93f && regionTree.GridOrigin.X + regionTree.GridSize.X >= 113f, "regenerated grid does not cover the new region");
			}
			if (regionInfo2 != null)
			{
				CheckVolumeInvariants(regionInfo2, "5-corner region");
			}
			RegionInfo concave = new RegionInfo
			{
				Name = "selftest-concave-1"
			};
			concave.Corners.AddRange(new Vector3[5]
			{
				new Vector3(0f, 0f, 0f),
				new Vector3(10f, 0f, 0f),
				new Vector3(10f, 0f, 10f),
				new Vector3(5f, 0f, 2f),
				new Vector3(0f, 0f, 10f)
			});
			RegionTreeDerive.RegenerateVolumes(concave, 2f);
			CheckVolumeInvariants(concave, "concave region");
			Vector3[] array2 = new Vector3[5]
			{
				new Vector3(9.5f, 1f, 1f),
				new Vector3(1f, 1f, 1f),
				new Vector3(5f, 1f, 1f),
				new Vector3(9.7f, 1f, 9f),
				new Vector3(0.5f, 1f, 9f)
			};
			for (int num5 = 0; num5 < array2.Length; num5++)
			{
				Vector3 point = array2[num5];
				Check(InAnyPrism(point), $"concave region: interior point {point.X},{point.Z} not covered by any prism");
			}
			Check(!InAnyPrism(new Vector3(5f, 1f, 5f)), "concave region: notch point wrongly inside a prism");
			bool InAnyPrism(Vector3 point2)
			{
				return concave.Volumes.Any((List<RegionFace> volume) => volume.All((RegionFace face) => PlaneSide(face, point2) < 0.001f));
			}
		}
		finally
		{
			if (File.Exists(text))
			{
				File.Delete(text);
			}
			if (File.Exists(text2))
			{
				File.Delete(text2);
			}
		}
		void Check(bool condition, string what)
		{
			if (!condition)
			{
				failures.Add("regiontree: " + what);
			}
		}
		void CheckVolumeInvariants(RegionInfo region, string what)
		{
			foreach (List<RegionFace> volume in region.Volumes)
			{
				List<Vector3> source = volume.SelectMany(FaceWorldCorners).ToList();
				foreach (RegionFace face in volume)
				{
					Check(source.All((Vector3 v) => PlaneSide(face, v) < 0.001f), what + ": prism vertex outside a face plane (non-convex volume)");
				}
			}
		}
		static List<Vector3> FaceWorldCorners(RegionFace face)
		{
			List<Vector3> list2 = new List<Vector3>();
			for (int i = 0; i < 4; i++)
			{
				float num6 = face.Quad[2 * i] - face.Trans.X;
				float num7 = face.Quad[2 * i + 1] - face.Trans.Y;
				float num8 = 0f - face.Trans.Z;
				list2.Add(new Vector3(num6 * face.Rot[0] + num7 * face.Rot[1] + num8 * face.Rot[2], num6 * face.Rot[3] + num7 * face.Rot[4] + num8 * face.Rot[5], num6 * face.Rot[6] + num7 * face.Rot[7] + num8 * face.Rot[8]));
			}
			return list2;
		}
		static float PlaneSide(RegionFace face, Vector3 vector)
		{
			return vector.X * face.Rot[2] + vector.Y * face.Rot[5] + vector.Z * face.Rot[8] + face.Trans.Z;
		}
	}

	private static void RunFeatureDbTests(List<string> failures)
	{
		List<string> list = (from p in new string[4] { "shipyard-ingame.pak", "hospital-ingame.pak", "camp-ingame.pak", "house-ingame.pak" }.Select(FindSamplePak)
			where p != null
			select (p)).ToList();
		if (list.Count == 0)
		{
			Console.WriteLine("selftest: no sample paks found, skipping feature db tests.");
			return;
		}
		int arraysOk = 0;
		int arraysTotal = 0;
		int treesOk = 0;
		int treesTotal = 0;
		int derivedOk = 0;
		long derivedDiff = 0L;
		long derivedBytes = 0L;
		RawPak raw;
		RawPak.RawLogin login;
		byte[] header;
		foreach (string item3 in list)
		{
			string pakName = Path.GetFileName(item3);
			raw = new RawPak(File.ReadAllBytes(item3));
			login = raw.Logins.FirstOrDefault((RawPak.RawLogin l) => l.Name == "FEATURE_DB_2");
			if (login == null)
			{
				failures.Add("featuredb: " + pakName + " has no FEATURE_DB_2 login");
				continue;
			}
			FeatureDbInfo featureDbInfo;
			try
			{
				featureDbInfo = FeatureDbFormat.Parse(raw.Pages, raw.RelocTargets, login.Page, login.DataOffset, login.Size, login.Item);
			}
			catch (Exception ex)
			{
				failures.Add("featuredb: parse " + pakName + ": " + ex.Message);
				continue;
			}
			if (featureDbInfo == null)
			{
				failures.Add("featuredb: " + pakName + " parsed empty");
				continue;
			}
			FeatureDbFormat.FdbBuildResult fdbBuildResult = FeatureDbFormat.Build(featureDbInfo);
			header = raw.Pages[login.Page];
			CheckArray(0u, fdbBuildResult.ArrayA, "A");
			CheckArray(16u, fdbBuildResult.ArrayB, "B");
			CheckArray(32u, fdbBuildResult.ArrayC, "C");
			CheckTree(56u, featureDbInfo.TreeA, featureDbInfo.Edges.Select((CoverEdge e) => (P0: e.P0, P1: e.P1)).ToList(), "D");
			CheckTree(64u, featureDbInfo.TreeB, featureDbInfo.Posts.Select((CoverPost p) => (P0: p.P0, P1: p.P1)).ToList(), "E");
			CheckTree(72u, featureDbInfo.TreeC, featureDbInfo.Outlines.Select((CoverOutline o) => (P0: o.P0, P1: o.P1)).ToList(), "F");
			void CheckArray(uint ptrOff, byte[] rebuilt, string what)
			{
				arraysTotal++;
				(int, ulong)? tuple = HeaderPtr(ptrOff);
				if (!tuple.HasValue)
				{
					failures.Add($"featuredb: {pakName} {what} array pointer missing");
				}
				else if (raw.Pages[tuple.Value.Item1].AsSpan((int)tuple.Value.Item2, rebuilt.Length).SequenceEqual(rebuilt))
				{
					arraysOk++;
				}
				else
				{
					failures.Add($"featuredb: {pakName} {what} array differs");
				}
			}
			void CheckTree(uint ptrOff, CarriedTree carried, List<(Vector3, Vector3)> records, string what)
			{
				treesTotal++;
				(int, ulong)? tuple = HeaderPtr(ptrOff);
				if (!tuple.HasValue || carried.Block.Length == 0)
				{
					failures.Add($"featuredb: {pakName} tree {what} missing");
				}
				else
				{
					long item2 = (long)tuple.Value.Item2;
					byte[] array = (byte[])carried.Block.Clone();
					foreach (int relocOffset in carried.RelocOffsets)
					{
						BitConverter.GetBytes(BitConverter.ToUInt64(array, relocOffset) + (ulong)item2).CopyTo(array, relocOffset);
					}
					Span<byte> span = raw.Pages[tuple.Value.Item1].AsSpan((int)item2, array.Length);
					bool flag = raw.RelocOffsetsWithin(tuple.Value.Item1, (uint)item2, (uint)array.Length).SetEquals(carried.RelocOffsets.Select((int o) => (uint)o));
					if (span.SequenceEqual(array) && flag)
					{
						treesOk++;
					}
					else
					{
						failures.Add($"featuredb: {pakName} carried tree {what} differs (relocs {flag})");
					}
					CarriedTree carriedTree = FeatureDbDerive.BuildTree(records);
					derivedBytes += array.Length;
					if (carriedTree.Block.Length != array.Length || !carriedTree.RelocOffsets.Select((int o) => (uint)o).ToHashSet().SetEquals(carried.RelocOffsets.Select((int o) => (uint)o)))
					{
						failures.Add($"featuredb: {pakName} derived tree {what} size/reloc mismatch ({carriedTree.Block.Length} vs {array.Length})");
					}
					else
					{
						int num2 = 0;
						byte[] array2 = (byte[])carriedTree.Block.Clone();
						foreach (int relocOffset2 in carriedTree.RelocOffsets)
						{
							BitConverter.GetBytes(BitConverter.ToUInt64(array2, relocOffset2) + (ulong)item2).CopyTo(array2, relocOffset2);
						}
						for (int num3 = 0; num3 < array.Length; num3++)
						{
							if (array2[num3] != array[num3])
							{
								num2++;
							}
						}
						derivedDiff += num2;
						if (num2 <= array.Length / 100)
						{
							derivedOk++;
						}
						else
						{
							failures.Add($"featuredb: {pakName} derived tree {what}: {num2}/{array.Length} bytes differ (> 1%)");
						}
					}
				}
			}
		}
		Console.WriteLine($"selftest: feature db identity {arraysOk}/{arraysTotal} arrays, {treesOk}/{treesTotal} carried trees, {derivedOk}/{treesTotal} derived trees within 1% ({derivedBytes - derivedDiff}/{derivedBytes} bytes) across {list.Count} pak(s).");
		string text = Path.Combine(Path.GetTempPath(), "tlou-selftest-fdb1.pak");
		string text2 = Path.Combine(Path.GetTempPath(), "tlou-selftest-fdb2.pak");
		try
		{
			PackageContent packageContent = PackageReader.ParsePackage(File.ReadAllBytes(list[0]));
			Check(packageContent.FeatureDb != null, "sample pak did not parse cover features");
			PackageWriter.BuildPackage(text, packageContent.Spawners, packageContent.NavMeshes, packageContent.RegionTree, packageContent.LevelInfo, packageContent.FeatureDb);
			PackageContent packageContent2 = PackageReader.ParsePackage(File.ReadAllBytes(text));
			Check(packageContent2?.FeatureDb != null, "cover features missing after export");
			FeatureDbInfo featureDbInfo2 = packageContent2?.FeatureDb;
			if (featureDbInfo2 != null)
			{
				FeatureDbInfo featureDb = packageContent.FeatureDb;
				if (featureDb != null)
				{
					Check(featureDbInfo2.Edges.Count == featureDb.Edges.Count && featureDbInfo2.Posts.Count == featureDb.Posts.Count && featureDbInfo2.Outlines.Count == featureDb.Outlines.Count, "record counts changed across export");
					PackageWriter.BuildPackage(text2, packageContent2.Spawners, packageContent2.NavMeshes, packageContent2.RegionTree, packageContent2.LevelInfo, packageContent2.FeatureDb);
					Check(File.ReadAllBytes(text).AsSpan().SequenceEqual(File.ReadAllBytes(text2)), "second-generation fdb export not byte-identical");
				}
			}
			CheckContainerInvariants(text, failures, "fdb-bearing", expectRegionTreeFirst: true);
			NavMeshDocument navMeshDocument = new NavMeshDocument();
			NavMeshInfo mesh = navMeshDocument.CreateMesh("nav-9002", new Vector3(5f, 0.5f, 5f));
			navMeshDocument.AddPoly(mesh, new Vector3(2f, 0f, 0f));
			FeatureDbInfo featureDbInfo3 = FeatureDbDerive.BakeFromNavMeshes(navMeshDocument.Meshes);
			Check(featureDbInfo3.Edges.Count >= 6, $"baked cover edge count ({featureDbInfo3.Edges.Count})");
			for (int num = 0; num < featureDbInfo3.Edges.Count; num++)
			{
				CoverEdge coverEdge = featureDbInfo3.Edges[num];
				if (coverEdge.NextIndex != ushort.MaxValue)
				{
					Check(featureDbInfo3.Edges[coverEdge.NextIndex].PrevIndex == num, $"baked chain reciprocity at {num}");
					Check((featureDbInfo3.Edges[coverEdge.NextIndex].P0 - coverEdge.P1).Length() < 1E-05f, $"baked chain continuity at {num}");
				}
			}
			Spawner item = new Spawner
			{
				SpawnerName = "fdb-test-1",
				ProcessType = T2RProcessTypes.SimpleObject,
				Position = new Vector3(5f, 0.5f, 5f),
				AutoSpawn = true
			};
			PackageWriter.BuildPackage(text, new List<Spawner> { item }, navMeshDocument.Meshes, null, null, featureDbInfo3);
			Check(PackageReader.ParsePackage(File.ReadAllBytes(text))?.FeatureDb?.Edges.Count == featureDbInfo3.Edges.Count, "baked cover did not survive export");
		}
		finally
		{
			if (File.Exists(text))
			{
				File.Delete(text);
			}
			if (File.Exists(text2))
			{
				File.Delete(text2);
			}
		}
		void Check(bool condition, string what)
		{
			if (!condition)
			{
				failures.Add("featuredb: " + what);
			}
		}
		(int Page, ulong Offset)? HeaderPtr(uint fieldOff)
		{
			if (!raw.RelocTargets.TryGetValue((login.Page, login.DataOffset + fieldOff), out var value))
			{
				return null;
			}
			return (value, BitConverter.ToUInt64(header, (int)(login.DataOffset + fieldOff)));
		}
	}

	private static void RunLevelInfoTests(List<string> failures)
	{
		string text = FindSamplePak("hospital-ingame.pak");
		string text2 = FindSamplePak("shipyard-ingame.pak");
		if (text == null || text2 == null)
		{
			Console.WriteLine("selftest: sample paks missing, skipping level info tests.");
			return;
		}
		Check(PackageReader.ParsePackage(File.ReadAllBytes(text2))?.LevelInfo == null, "LEVEL_INFO_3 should parse to no model");
		PackageContent packageContent = PackageReader.ParsePackage(File.ReadAllBytes(text));
		Check(packageContent?.LevelInfo != null, "hospital LEVEL_INFO_4 missing");
		LevelInfo levelInfo = packageContent?.LevelInfo;
		if (levelInfo == null)
		{
			return;
		}
		Check(levelInfo.BlockLevelName == "rlc-find-nora-test", "block level name ('" + levelInfo.BlockLevelName + "')");
		Check(levelInfo.Sids.Count == 0, $"hospital sid count ({levelInfo.Sids.Count})");
		string text3 = Path.Combine(Path.GetTempPath(), "tlou-selftest-li.pak");
		try
		{
			levelInfo.Sids.Add(SidHash.Sid("custom-level-test"));
			PackageWriter.BuildPackage(text3, packageContent.Spawners, packageContent.NavMeshes, packageContent.RegionTree, levelInfo);
			PackageContent packageContent2 = PackageReader.ParsePackage(File.ReadAllBytes(text3));
			Check(packageContent2?.LevelInfo != null, "level info missing after export");
			Check(packageContent2?.LevelInfo?.BlockLevelName == "rlc-find-nora-test", "name did not survive export");
			Check(packageContent2 != null && packageContent2.LevelInfo?.Sids.Count == 1 && packageContent2.LevelInfo.Sids[0] == SidHash.Sid("custom-level-test"), "sid list did not survive export");
			RawPak rawPak = new RawPak(File.ReadAllBytes(text3));
			RawPak.RawLogin rawLogin = rawPak.Logins.First((RawPak.RawLogin l) => l.Name == "LEVEL_INFO_4");
			byte[] bytes = Encoding.UTF8.GetBytes("rlc-find-nora-test");
			Check(rawLogin.Size == 32 + bytes.Length + 1, $"LEVEL_INFO_4 size (0x{rawLogin.Size:X})");
			Span<byte> span = rawPak.Pages[rawLogin.Page].AsSpan((int)rawLogin.DataOffset, (int)rawLogin.Size);
			Check(BitConverter.ToUInt32(span) == 0 && BitConverter.ToUInt32(span.Slice(4)) == 1, "header dwords");
			Check(BitConverter.ToUInt64(span.Slice(24)) == SidHash.Sid("custom-level-test"), "sid payload");
			Check(span.Slice(32).SequenceEqual(((IEnumerable<byte>)bytes).Append((byte)0).ToArray()), "name payload");
			Check(rawPak.RelocTargets.ContainsKey((rawLogin.Page, rawLogin.DataOffset + 8)) && rawPak.RelocTargets.ContainsKey((rawLogin.Page, rawLogin.DataOffset + 16)), "LEVEL_INFO_4 relocs");
		}
		finally
		{
			if (File.Exists(text3))
			{
				File.Delete(text3);
			}
		}
		void Check(bool condition, string what)
		{
			if (!condition)
			{
				failures.Add("levelinfo: " + what);
			}
		}
	}

	private static string? FindSamplePak(string fileName)
	{
		string[] array = new string[2]
		{
			AppContext.BaseDirectory,
			Environment.CurrentDirectory
		};
		for (int i = 0; i < array.Length; i++)
		{
			DirectoryInfo directoryInfo = new DirectoryInfo(array[i]);
			int num = 0;
			while (num < 7 && directoryInfo != null)
			{
				string text = Path.Combine(directoryInfo.FullName, fileName);
				if (File.Exists(text))
				{
					return text;
				}
				num++;
				directoryInfo = directoryInfo.Parent;
			}
		}
		return null;
	}
}
