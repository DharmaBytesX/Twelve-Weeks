using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Newtonsoft.Json;

namespace TLOUSceneEditor.Core;

public static class DictionaryGenerators
{
	private struct Look2
	{
		public string Name;

		public List<string> Meshes;

		public List<string> Kits;

		public List<string> Dependents;
	}

	private static readonly string[] Look2Files = new string[9] { "dc1/look2/animals.bin", "dc1/look2/bumpables.bin", "dc1/look2/characters.bin", "dc1/look2/collections.bin", "dc1/look2/detach.bin", "dc1/look2/palettes.bin", "dc1/look2/props.bin", "dc1/look2/vehicles.bin", "dc1/look2/weapons.bin" };

	private const ulong Look2CollectionTypeSid = 4219523753249996331uL;

	private const ulong Look2TypeSid = 13773381735341268428uL;

	public static int BuildActorPackageIndex(string gameDirectoryMain, string outputJsonPath, Action<string>? progress = null)
	{
		List<ActorPackageInfo> list = new List<ActorPackageInfo>();
		string[] files = Directory.GetFiles(gameDirectoryMain, "*.psarc", SearchOption.TopDirectoryOnly);
		int num = 0;
		string[] array = files;
		foreach (string text in array)
		{
			try
			{
				progress?.Invoke("Processing " + Path.GetFileName(text) + "...");
				foreach (PsarcFileInfo item in (from f in Ndarc.ListFiles(text)
					where f.FileName.Contains("actor97/") && f.FileName.EndsWith(".pak", StringComparison.OrdinalIgnoreCase)
					select f).ToList())
				{
					try
					{
						PackageContent packageContent = PackageReader.ParsePackage(Ndarc.ExtractFileBytes(text, item.FileName), metaDataOnly: true);
						if (packageContent?.MeshGroupNames == null)
						{
							continue;
						}
						List<string> list2 = (from name in packageContent.MeshGroupNames
							select name.Replace("pmCollection0.", "") into name
							where !string.IsNullOrWhiteSpace(name)
							select name).ToList();
						if (list2.Count != 0)
						{
							list.Add(new ActorPackageInfo
							{
								PsarcFile = Path.GetFileName(text),
								PackagePath = item.FileName,
								InternalNames = list2
							});
							num++;
							if (num % 100 == 0)
							{
								progress?.Invoke($"Processed {num} packages...");
							}
						}
					}
					catch (Exception ex)
					{
						Log.Warn("Error parsing " + Path.GetFileName(item.FileName) + ": " + ex.Message);
					}
				}
			}
			catch (Exception ex2)
			{
				Log.Warn("Error reading psarc " + text + ": " + ex2.Message);
			}
		}
		string contents = System.Text.Json.JsonSerializer.Serialize(list, new JsonSerializerOptions
		{
			WriteIndented = true
		});
		Directory.CreateDirectory(Path.GetDirectoryName(outputJsonPath) ?? ".");
		File.WriteAllText(outputJsonPath, contents);
		Log.Info($"Actor index complete: {list.Count} packages, {list.Sum((ActorPackageInfo p) => p.InternalNames.Count)} names.");
		return list.Count;
	}

	public static int BuildLook2Map(string gameDirectoryMain, string outputJsonPath, Action<string>? progress = null)
	{
		Dictionary<string, Dictionary<string, List<string>>> dictionary = new Dictionary<string, Dictionary<string, List<string>>>();
		string[] look2Files = Look2Files;
		foreach (string text in look2Files)
		{
			progress?.Invoke("Parsing " + Path.GetFileName(text) + "...");
			byte[] array = Ndarc.FindAndExtractActor(text, gameDirectoryMain);
			if (array == null)
			{
				array = FindFileInPsarcs(text, gameDirectoryMain);
			}
			if (array == null)
			{
				Log.Warn("Could not locate '" + text + "' in game data.");
				continue;
			}
			foreach (Look2 item in ParseLook2(array))
			{
				dictionary[item.Name] = new Dictionary<string, List<string>>
				{
					["Meshes"] = item.Meshes ?? new List<string>(),
					["Kits"] = item.Kits ?? new List<string>(),
					["Dependents"] = item.Dependents ?? new List<string>()
				};
			}
		}
		Directory.CreateDirectory(Path.GetDirectoryName(outputJsonPath) ?? ".");
		File.WriteAllText(outputJsonPath, JsonConvert.SerializeObject(dictionary, Formatting.Indented));
		Log.Info($"Look2 map complete: {dictionary.Count} looks.");
		return dictionary.Count;
	}

	private static byte[]? FindFileInPsarcs(string targetFilePath, string gameDirectoryMain)
	{
		string[] files = Directory.GetFiles(gameDirectoryMain, "*.psarc", SearchOption.TopDirectoryOnly);
		foreach (string text in files)
		{
			try
			{
				PsarcFileInfo psarcFileInfo = Ndarc.ListFiles(text).FirstOrDefault((PsarcFileInfo f) => string.Equals(f.FileName, targetFilePath, StringComparison.OrdinalIgnoreCase));
				if (!string.IsNullOrEmpty(psarcFileInfo.FileName))
				{
					return Ndarc.ExtractFileBytes(text, psarcFileInfo.FileName);
				}
			}
			catch (Exception ex)
			{
				Log.Warn("Error reading " + text + ": " + ex.Message);
			}
		}
		return null;
	}

	private static List<Look2> ParseLook2(byte[] data)
	{
		List<Look2> list = new List<Look2>();
		using MemoryStream input = new MemoryStream(data);
		using DcBinaryReader dcBinaryReader = new DcBinaryReader(input);
		dcBinaryReader.ReadUInt32();
		dcBinaryReader.ReadUInt32();
		uint num = dcBinaryReader.ReadUInt32();
		dcBinaryReader.ReadUInt32();
		dcBinaryReader.ReadUInt32();
		uint num2 = dcBinaryReader.ReadUInt32();
		dcBinaryReader.ReadUInt64();
		dcBinaryReader.ReadUInt64();
		List<(ulong, ulong, ulong)> list2 = new List<(ulong, ulong, ulong)>();
		for (uint num3 = 0u; num3 < num2; num3++)
		{
			list2.Add((dcBinaryReader.ReadUInt64(), dcBinaryReader.ReadUInt64(), dcBinaryReader.ReadUInt64()));
		}
		dcBinaryReader.BaseStream.Position = num;
		int count = dcBinaryReader.ReadInt32();
		dcBinaryReader.SetBitmask(dcBinaryReader.ReadBytes(count));
		foreach (var item4 in list2)
		{
			if (item4.Item2 == 4219523753249996331L)
			{
				Look2 item = new Look2
				{
					Meshes = new List<string>()
				};
				dcBinaryReader.BaseStream.Position = (long)item4.Item3;
				item.Name = SidbaseManager.LookupSid(dcBinaryReader.ReadUInt64());
				DcBinaryReader.DcPointer ptr = dcBinaryReader.ReadDcPointer();
				uint num4 = dcBinaryReader.ReadUInt32();
				if (dcBinaryReader.SeekPointer(ptr))
				{
					List<DcBinaryReader.DcPointer> list3 = new List<DcBinaryReader.DcPointer>();
					for (int i = 0; i < num4; i++)
					{
						list3.Add(dcBinaryReader.ReadDcPointer());
					}
					for (int j = 0; j < num4; j++)
					{
						if (dcBinaryReader.SeekPointer(list3[j]))
						{
							item.Meshes.Add(SidbaseManager.LookupSid(dcBinaryReader.ReadUInt64()));
						}
					}
				}
				list.Add(item);
			}
			else
			{
				if (item4.Item2 != 13773381735341268428uL)
				{
					continue;
				}
				Look2 item2 = new Look2
				{
					Meshes = new List<string>(),
					Kits = new List<string>(),
					Dependents = new List<string>()
				};
				dcBinaryReader.BaseStream.Position = (long)item4.Item3;
				dcBinaryReader.ReadUInt64();
				string name = dcBinaryReader.ReadRawStringPointer();
				string item3 = dcBinaryReader.ReadRawStringPointer();
				dcBinaryReader.ReadUInt64();
				dcBinaryReader.ReadRawStringPointer();
				dcBinaryReader.ReadUInt64();
				dcBinaryReader.ReadRawStringPointer();
				dcBinaryReader.ReadUInt64();
				dcBinaryReader.ReadRawStringPointer();
				dcBinaryReader.ReadUInt64();
				dcBinaryReader.ReadBytes(80);
				item2.Name = name;
				item2.Dependents.Add(item3);
				List<DcBinaryReader.DcPointer> list4 = new List<DcBinaryReader.DcPointer>();
				List<uint> list5 = new List<uint>();
				for (int k = 0; k < 6; k++)
				{
					list4.Add(dcBinaryReader.ReadDcPointer());
					list5.Add(dcBinaryReader.ReadUInt32());
					dcBinaryReader.ReadUInt32();
				}
				dcBinaryReader.BaseStream.Position += 144L;
				long num5 = dcBinaryReader.ReadInt64();
				DcBinaryReader.DcPointer ptr2 = dcBinaryReader.ReadDcPointer();
				if (num5 > 0 && dcBinaryReader.SeekPointer(ptr2))
				{
					for (int l = 0; l < num5; l++)
					{
						item2.Kits.Add(dcBinaryReader.ReadRawStringPointer());
						dcBinaryReader.ReadUInt64();
					}
				}
				for (int m = 0; m < list4.Count; m++)
				{
					if (!dcBinaryReader.SeekPointer(list4[m]))
					{
						continue;
					}
					List<DcBinaryReader.DcPointer> list6 = new List<DcBinaryReader.DcPointer>();
					for (int n = 0; n < list5[m]; n++)
					{
						list6.Add(dcBinaryReader.ReadDcPointer());
					}
					foreach (DcBinaryReader.DcPointer item5 in list6)
					{
						if (dcBinaryReader.SeekPointer(item5, readStructName: true))
						{
							string text = SidbaseManager.LookupSid(dcBinaryReader.ReadUInt64());
							switch (text)
							{
							case "look2-mesh":
							case "look2-prop":
								dcBinaryReader.ReadUInt64();
								dcBinaryReader.ReadUInt32();
								dcBinaryReader.ReadUInt32();
								item2.Meshes.Add(dcBinaryReader.ReadRawStringPointer());
								break;
							case "look2-dependent":
								dcBinaryReader.ReadUInt64();
								dcBinaryReader.ReadUInt32();
								dcBinaryReader.ReadUInt32();
								item2.Dependents.Add(dcBinaryReader.ReadRawStringPointer());
								break;
							default:
								Log.Warn("Unmapped look2 struct type: " + text);
								break;
							case "look2-asset-ref":
								break;
							}
						}
					}
				}
				list.Add(item2);
			}
		}
		return list;
	}
}
