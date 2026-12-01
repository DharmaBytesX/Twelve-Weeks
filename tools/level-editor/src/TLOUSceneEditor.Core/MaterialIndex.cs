using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;

namespace TLOUSceneEditor.Core;

/// <summary>where a material lives when the open map's paks do not define it. A level pak can store the "MATERIAL MISSING"
/// placeholder for a submesh and keep the real material's id at submesh +0xB0 (MeshData.MaterialId); the material itself is in another
/// level's pak. resources/material-paks.tsv (sdk/material_index.py) maps id -> up to 4 level paks that name it (smallest first, plus the
/// game archive and path inside it). LoadPaksFor reads candidate paks (repo level cache first, else the game archive) until every id is in
/// MapMaterial.ById or its candidates run out. A pak only registers materials its own submeshes use, so a name can sit in a pak without
/// the material being readable there: hence several candidates.</summary>
public static class MaterialIndex
{
	public sealed class Entry
	{
		public string[] Paks = Array.Empty<string>();
		public string Name = "";
		public string[] Psarcs = Array.Empty<string>();
		public string[] Paths = Array.Empty<string>();
	}

	private static Dictionary<ulong, Entry>? _index;
	private static readonly HashSet<string> _readPaks = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
	private static readonly object _lock = new object();

	public static Dictionary<ulong, Entry> Index
	{
		get
		{
			lock (_lock)
			{
				if (_index != null)
				{
					return _index;
				}
				_index = new Dictionary<ulong, Entry>();
				string f = Path.Combine(AppPaths.ResourcesDirectory, "material-paks.tsv");
				if (!File.Exists(f))
				{
					Log.Info("Material index: resources/material-paks.tsv not found, placeholder materials resolve only inside the open map.");
					return _index;
				}
				foreach (string line in File.ReadLines(f))
				{
					string[] c = line.Split('\t');
					if (c.Length >= 3 && ulong.TryParse(c[0], System.Globalization.NumberStyles.HexNumber, null, out ulong id))
					{
						_index[id] = new Entry
						{
							Paks = c[1].Split(','),
							Name = c[2],
							Psarcs = c.Length > 3 ? c[3].Split(',') : Array.Empty<string>(),
							Paths = c.Length > 4 ? c[4].Split(',') : Array.Empty<string>()
						};
					}
				}
				return _index;
			}
		}
	}

	private static string? RepoLevelCache()
	{
		if (Environment.GetEnvironmentVariable("T2R_EDITOR_MATIDX_ARCHIVES") == "1")
		{
			return null;   // test: read the paks from the game archives, as a designer without the repo cache would
		}
		DirectoryInfo? d = new DirectoryInfo(AppPaths.BaseDirectory);
		for (int i = 0; i < 10 && d != null; i++, d = d.Parent)
		{
			string src = Path.Combine(d.FullName, "re", "maps", "level-edit-cache", "src");
			if (Directory.Exists(src))
			{
				return src;
			}
		}
		return null;
	}

	/// <summary>Reads candidate paks for the given material ids (each pak at most once per session). Worker thread. Returns how many paks were read.</summary>
	public static int LoadPaksFor(IEnumerable<ulong> ids, string gameDirectoryMain)
	{
		Dictionary<ulong, Entry> idx = Index;
		List<ulong> want = ids.Distinct().Where(i => idx.ContainsKey(i)).ToList();
		string? cache = RepoLevelCache();
		int read = 0;
		for (int round = 0; round < 4; round++)
		{
			// this round: the round-th candidate of every id still missing (smallest paks come first in each list)
			Dictionary<string, (string Psarc, string Path)> paks = new Dictionary<string, (string, string)>(StringComparer.OrdinalIgnoreCase);
			foreach (ulong id in want.Where(i => !MapMaterial.ById.ContainsKey(i)))
			{
				Entry e = idx[id];
				if (round < e.Paks.Length && e.Paks[round].Length > 0)
				{
					paks.TryAdd(e.Paks[round], (round < e.Psarcs.Length ? e.Psarcs[round] : "", round < e.Paths.Length ? e.Paths[round] : ""));
				}
			}
			foreach (KeyValuePair<string, (string Psarc, string Path)> kv in paks)
			{
				lock (_lock)
				{
					if (!_readPaks.Add(kv.Key))
					{
						continue;
					}
				}
				if (ReadPak(kv.Key, kv.Value.Psarc, kv.Value.Path, cache, gameDirectoryMain))
				{
					read++;
				}
			}
		}
		return read;
	}

	private static bool ReadPak(string pak, string psarc, string pathInPsarc, string? cache, string gameDirectoryMain)
	{
		Stopwatch sw = Stopwatch.StartNew();
		try
		{
			byte[]? data = null;
			string from = "";
			if (cache != null && File.Exists(Path.Combine(cache, pak)))
			{
				from = Path.Combine(cache, pak);
				data = File.ReadAllBytes(from);
			}
			else
			{
				string arc = psarc.Length > 0 && gameDirectoryMain.Length > 0 ? Path.Combine(gameDirectoryMain, psarc) : "";
				if (arc.Length > 0 && File.Exists(arc) && Ndarc.IsAvailable)
				{
					from = psarc + ":" + pathInPsarc;
					data = Ndarc.ExtractFileBytes(arc, pathInPsarc);
				}
			}
			if (data == null || data.Length == 0)
			{
				Log.Info($"Material index: {pak} not found (no repo level cache, no game archive entry).");
				return false;
			}
			int before = MapMaterial.ById.Count;
			PackageReader.ParsePackage(data);
			Log.Info($"Material index: read {pak} ({data.Length / 1048576.0:F0} MB, {MapMaterial.ById.Count - before} new material(s), {sw.ElapsedMilliseconds} ms) from {from}");
			return true;
		}
		catch (Exception ex)
		{
			Log.Warn($"Material index: {pak} could not be read: {ex.Message}");
			return false;
		}
	}
}
