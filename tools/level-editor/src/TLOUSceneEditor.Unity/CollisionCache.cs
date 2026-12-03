using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using TLOUSceneEditor.Core;

namespace TLOUSceneEditor.Unity;

/// <summary>Level collision for the overlay: finds a level's -phys.pak (pipeline output first, so placed collision boxes and seals show),
/// converts it once with phys_dump.py (CPU only) into a flat triangle cache, and reads that cache.</summary>
public static class CollisionCache
{
	private static string? _repoRoot;

	/// <summary>One line of the load summary: what a level's collision load did.</summary>
	public sealed record LoadInfo(string Level, string Status, string Phys, int Items, int Tris, string Detail);

	private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, LoadInfo> _info = new(StringComparer.OrdinalIgnoreCase);
	private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, byte> _noPhys = new(StringComparer.OrdinalIgnoreCase);
	private static int _pending;

	/// <summary>Non-player collision (layer 1 foliage / micro clutter, layer 2 water) per level: never part of the placement / snap / edit collision, only drawn when the "Other" overlay is on.</summary>
	private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, (float[] Tris, int Count)> _other = new(StringComparer.OrdinalIgnoreCase);
	private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, int[]> _layerCounts = new(StringComparer.OrdinalIgnoreCase);

	public static (float[] Tris, int Count)? OtherOf(string level) => _other.TryGetValue(level, out var o) && o.Count > 0 ? o : null;

	/// <summary>FNV-1a: string.GetHashCode is randomized per process, which gave every session new cache file names and re-ran python for every level on every launch.</summary>
	private static uint StableHash(string s)
	{
		uint h = 2166136261;
		foreach (char c in s)
		{
			h = (h ^ c) * 16777619;
		}
		return h;
	}

	private static void Done(LoadInfo i)
	{
		_info[i.Level] = i;
		if (System.Threading.Interlocked.Decrement(ref _pending) <= 0)
		{
			LogSummary();
		}
	}

	/// <summary>Per-level result of every collision load of this session (levels, shapes, triangles, failures by cause).</summary>
	public static void LogSummary()
	{
		var all = _info.Values.OrderBy(v => v.Level, StringComparer.OrdinalIgnoreCase).ToList();
		if (all.Count == 0)
		{
			return;
		}
		int loaded = all.Count(v => v.Status == "loaded");
		Log.Info($"Collision load summary: {all.Count} level(s), {loaded} with collision, {all.Where(v => v.Status == "loaded").Sum(v => v.Items)} shape item(s), {all.Sum(v => (long)v.Tris):N0} triangles; {all.Count(v => v.Status == "empty")} empty, {all.Count(v => v.Status == "no-phys")} without a -phys pak, {all.Count(v => v.Status == "failed")} failed.");
		long lp = 0, lf = 0, lw = 0;
		foreach (int[] lc in _layerCounts.Values)
		{
			lp += lc[0]; lf += lc[1]; lw += lc[2];
		}
		Log.Info($"Collision layers (inferred from the material records, see phys_dump.py): player-blocking {lp:N0}, foliage / micro clutter {lf:N0} (hidden by default, never used for placement), water {lw:N0}.");
		foreach (LoadInfo v in all)
		{
			Log.Info($"  collision {v.Status,-8} {v.Level}: {v.Items} item(s), {v.Tris:N0} player tris{(_layerCounts.TryGetValue(v.Level, out int[]? lc2) && lc2[1] + lc2[2] > 0 ? $" (+{lc2[1]:N0} foliage/clutter, {lc2[2]:N0} water hidden)" : "")}{(v.Phys.Length > 0 ? " <- " + v.Phys : "")}{(v.Detail.Length > 0 ? "  " + v.Detail : "")}");
		}
	}

	public static string? RepoRoot
	{
		get
		{
			if (_repoRoot != null)
			{
				return _repoRoot.Length > 0 ? _repoRoot : null;
			}
			_repoRoot = "";
			DirectoryInfo? d = new DirectoryInfo(AppPaths.BaseDirectory);
			for (int i = 0; i < 10 && d != null; i++, d = d.Parent)
			{
				if (Directory.Exists(Path.Combine(d.FullName, "re", "maps")) && Directory.Exists(Path.Combine(d.FullName, "tools", "maps")))
				{
					_repoRoot = d.FullName;
					break;
				}
			}
			return _repoRoot.Length > 0 ? _repoRoot : null;
		}
	}

	/// <summary>The -phys.pak used for a level: newest pipeline output (re/maps/level-edit-cache/out/*), then next to the imported pak, then the extracted source cache.</summary>
	public static string? FindPhysPak(string levelStem, string? importedPakPath, bool baseOnly = false)
	{
		string name = levelStem + "-phys.pak";
		// a campaign part (maps-edit/sp-x/geometry): the game's own collision from sp-x/phys, never the MP-edited one
		if (!string.IsNullOrEmpty(importedPakPath) && Path.GetDirectoryName(Path.GetDirectoryName(importedPakPath)) is string partDir && Path.GetFileName(partDir).StartsWith("sp-", StringComparison.OrdinalIgnoreCase))
		{
			string raw = Path.Combine(partDir, "phys", name);
			if (File.Exists(raw))
			{
				return raw;
			}
		}
		List<string> candidates = new List<string>();
		string? root = RepoRoot;
		// the MP (edited) level collision: pipeline output of the main checkout and of the repo the editor applies into (marker-art.json "repo"), newest first
		foreach (string r in new[] { root ?? "", MapKit.RepoOverride })
		{
			string outDir = r.Length > 0 ? Path.Combine(r, "re", "maps", "level-edit-cache", "out") : "";
			if (outDir.Length > 0 && Directory.Exists(outDir))
			{
				try
				{
					// baseOnly (Collision edit mode): without the colledit stage's output, so positions mean the level as it is BEFORE the collision edits
					candidates.AddRange(Directory.GetFiles(outDir, name, SearchOption.AllDirectories).Where(f => !baseOnly || f.Replace('/', Path.DirectorySeparatorChar).IndexOf(Path.DirectorySeparatorChar + "colledit" + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) < 0).OrderByDescending(File.GetLastWriteTimeUtc));
				}
				catch
				{
				}
			}
		}
		candidates = candidates.OrderByDescending(File.GetLastWriteTimeUtc).ToList();
		if (!string.IsNullOrEmpty(importedPakPath))
		{
			candidates.Add(Path.Combine(Path.GetDirectoryName(importedPakPath) ?? "", name));
		}
		foreach (string r in new[] { root ?? "", MapKit.RepoOverride })
		{
			if (r.Length > 0)
			{
				candidates.Add(Path.Combine(r, "re", "maps", "level-edit-cache", "src", name));
			}
		}
		return candidates.FirstOrDefault(File.Exists);
	}

	/// <summary>A stock level (the new stock maps: Resort ...) has no -phys.pak next to the geometry: copy it out of the game's world archives with level_edit.py extract (CPU, read only), then use it.</summary>
	private static string? TryExtractFromGame(string levelStem)
	{
		foreach (string r in new[] { MapKit.RepoOverride, RepoRoot ?? "" })
		{
			if (r.Length == 0 || !File.Exists(Path.Combine(r, "tools", "maps", "level_edit.py")))
			{
				continue;
			}
			try
			{
				string src = Path.Combine(r, "re", "maps", "level-edit-cache", "src");
				Directory.CreateDirectory(src);
				Log.Info($"Collision: {levelStem}-phys.pak not found, extracting it from the game archives ({r}).");
				ProcessStartInfo psi = new ProcessStartInfo("python") { WorkingDirectory = r, UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
				psi.ArgumentList.Add(Path.Combine("tools", "maps", "level_edit.py"));
				psi.ArgumentList.Add("extract");
				psi.ArgumentList.Add(levelStem);
				psi.ArgumentList.Add("--out");
				psi.ArgumentList.Add(src);
				using Process? p = Process.Start(psi);
				p?.StandardOutput.ReadToEnd();
				p?.WaitForExit(180000);
				string f = Path.Combine(src, levelStem + "-phys.pak");
				if (File.Exists(f))
				{
					return f;
				}
			}
			catch (Exception ex)
			{
				Log.Warn("Collision extract failed: " + ex.Message);
			}
		}
		return null;
	}

	private static string? FindDumper() => FindScript("phys_dump.py");

	/// <summary>A helper script next to the exe, in its parent folder (the SceneEditor folder), or in the repo's tools/local/SceneEditor.</summary>
	public static string? FindScript(string file)
	{
		string here = Path.Combine(AppPaths.BaseDirectory, file);
		if (File.Exists(here))
		{
			return here;
		}
		string? parent = Path.GetDirectoryName(AppPaths.BaseDirectory);
		if (parent != null && File.Exists(Path.Combine(parent, file)))
		{
			return Path.Combine(parent, file);
		}
		string? root = RepoRoot;
		if (root != null)
		{
			string p = Path.Combine(root, "tools", "local", "SceneEditor", file);
			if (File.Exists(p))
			{
				return p;
			}
		}
		return null;
	}

	/// <summary>Loads (converting first when needed) a level's collision triangles on a worker thread.
	/// Result: (phys pak used, xyz floats 9 per triangle, triangle count) or null with the reason logged.</summary>
	public static Task<(string Phys, float[] Tris, int Count)?> LoadAsync(string levelStem, string? importedPakPath)
	{
		System.Threading.Interlocked.Increment(ref _pending);
		return Task.Run(() => LoadCounted(levelStem, importedPakPath, false));
	}

	/// <summary>Collision edit mode: the level's collision as the pipeline builds it before the collision edits (no out/colledit output).</summary>
	public static Task<(string Phys, float[] Tris, int Count)?> LoadBaseAsync(string levelStem, string? importedPakPath)
	{
		System.Threading.Interlocked.Increment(ref _pending);
		return Task.Run(() => LoadCounted(levelStem, importedPakPath, true));
	}

	private static (string Phys, float[] Tris, int Count)? LoadCounted(string levelStem, string? importedPakPath, bool baseOnly)
	{
		(string Phys, float[] Tris, int Count)? r = null;
		string detail = "";
		try
		{
			r = Load(levelStem, importedPakPath, baseOnly);
		}
		catch (Exception ex)
		{
			detail = ex.Message;
			Log.Warn($"Collision {levelStem}: load failed: {ex.Message}");
		}
		Done(r.HasValue ? new LoadInfo(levelStem, r.Value.Count > 0 ? "loaded" : "empty", Path.GetFileName(r.Value.Phys), _lastItems.Value, r.Value.Count, _lastNote.Value ?? "")
			: new LoadInfo(levelStem, _lastStatus.Value ?? "failed", "", 0, 0, detail.Length > 0 ? detail : _lastNote.Value ?? ""));
		return r;
	}

	private static readonly System.Threading.ThreadLocal<string?> _lastStatus = new();
	private static readonly System.Threading.ThreadLocal<string?> _lastNote = new();
	private static readonly System.Threading.ThreadLocal<int> _lastItems = new();

	private static (string Phys, float[] Tris, int Count)? Load(string levelStem, string? importedPakPath, bool baseOnly = false)
	{
		_lastStatus.Value = "failed";
		_lastNote.Value = "";
		_lastItems.Value = 0;
		string? phys = FindPhysPak(levelStem, importedPakPath, baseOnly);
		if (phys == null && !_noPhys.ContainsKey(levelStem))
		{
			phys = TryExtractFromGame(levelStem);
		}
		if (phys == null)
		{
			if (_noPhys.TryAdd(levelStem, 1))
			{
				Log.Info($"Collision overlay: no {levelStem}-phys.pak exists (pipeline out, next to the pak, level-edit-cache/src or the game archives): this level has no collision of its own.");
			}
			_lastStatus.Value = "no-phys";
			return null;
		}
		FileInfo fi = new FileInfo(phys);
		string cacheDir = Path.Combine(AppPaths.BaseDirectory, "levelcache", "collision");
		Directory.CreateDirectory(cacheDir);
		string key = $"{levelStem}-{StableHash("layers1|" + phys.ToLowerInvariant() + "|" + fi.Length + "|" + fi.LastWriteTimeUtc.Ticks):x8}.t2col";
		string cache = Path.Combine(cacheDir, key);
		if (!File.Exists(cache))
		{
			string? dumper = FindDumper();
			if (dumper == null)
			{
				Log.Warn("Collision overlay: phys_dump.py not found next to the editor.");
				return null;
			}
			ProcessStartInfo psi = new ProcessStartInfo("python")
			{
				UseShellExecute = false,
				CreateNoWindow = true,
				RedirectStandardOutput = true,
				RedirectStandardError = true
			};
			psi.ArgumentList.Add(dumper);
			psi.ArgumentList.Add(phys);
			psi.ArgumentList.Add(cache);
			try
			{
				using Process? p = Process.Start(psi);
				if (p == null)
				{
					Log.Warn("Collision overlay: python could not be started.");
					return null;
				}
				string stdout = p.StandardOutput.ReadToEnd();
				string stderr = p.StandardError.ReadToEnd();
				if (!p.WaitForExit(180000))
				{
					Log.Warn("Collision overlay: phys_dump.py timed out for " + Path.GetFileName(phys));
					return null;
				}
				if (p.ExitCode != 0 || !File.Exists(cache))
				{
					string tail = (stderr.Trim().Split('\n').LastOrDefault() ?? "").Trim();
					Log.Warn($"Collision overlay: phys_dump.py failed for {Path.GetFileName(phys)} (exit {p.ExitCode}): {tail}");
					_lastNote.Value = $"phys_dump.py exit {p.ExitCode}: {tail}";
					return null;
				}
				Log.Info("Collision overlay: " + stdout.Trim());
				if (stdout.Contains("FAILED", StringComparison.Ordinal))
				{
					Log.Warn("Collision overlay: some shape items of " + Path.GetFileName(phys) + " could not be decoded: " + stdout.Trim());
					_lastNote.Value = "decode failures: " + stdout.Trim().Split((char)10).Last().Trim();
				}
			}
			catch (Exception ex)
			{
				Log.Warn("Collision overlay: python (needed once per level to convert the -phys.pak) failed: " + ex.Message);
				return null;
			}
		}
		try
		{
			byte[] b = File.ReadAllBytes(cache);
			if (b.Length < 16 || System.Text.Encoding.ASCII.GetString(b, 0, 7) != "T2RCOL1")
			{
				File.Delete(cache);
				return null;
			}
			int total = BitConverter.ToInt32(b, 12);
			_lastItems.Value = BitConverter.ToInt32(b, 8);
			int[] perLayer = new int[3];
			for (int i = 0; i < total; i++)
			{
				perLayer[Math.Min(2, (int)BitConverter.ToUInt32(b, 16 + i * 40 + 36))]++;
			}
			int count = perLayer[0];
			float[] tris = new float[count * 9];
			float[] other = new float[(total - count) * 9];
			int pi = 0, oi = 0;
			for (int i = 0; i < total; i++)
			{
				if (BitConverter.ToUInt32(b, 16 + i * 40 + 36) == 0)
				{
					Buffer.BlockCopy(b, 16 + i * 40, tris, pi++ * 36, 36);
				}
				else
				{
					Buffer.BlockCopy(b, 16 + i * 40, other, oi++ * 36, 36);
				}
			}
			_other[levelStem] = (other, total - count);
			_layerCounts[levelStem] = perLayer;
			string where = phys.Contains(Path.Combine("level-edit-cache", "out"), StringComparison.OrdinalIgnoreCase) ? " (pipeline output: includes placed collision boxes / seals)" : "";
			Log.Info($"Collision overlay: {Path.GetFileName(phys)} from {Path.GetDirectoryName(phys)}{where}.");
			return (phys, tris, count);
		}
		catch (Exception ex)
		{
			Log.Warn("Collision overlay: cache read failed: " + ex.Message);
			return null;
		}
	}
}
