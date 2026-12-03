using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using TLOUSceneEditor.Core;

namespace TLOUSceneEditor.Viewport;

/// <summary>Models for the Game view: every object model / level prefab is read once from the game (export_map.py) into gvcache/models/&lt;name&gt; and kept for every map.</summary>
internal static class GameViewModels
{
	internal enum State
	{
		Reading,
		Ready,
		Failed
	}

	private const string Version = "m3";   // MVER in export_map.py
	private static readonly ConcurrentDictionary<string, State> States = new ConcurrentDictionary<string, State>(StringComparer.OrdinalIgnoreCase);
	private static readonly BlockingCollection<string> Queue = new BlockingCollection<string>();
	private static int _started;
	private static string _folder = "", _cache = "", _game = "";

	internal static int Waiting => States.Count(s => s.Value == State.Reading);

	internal static string Known(string art) => States.TryGetValue(art, out State s) ? s.ToString() : "not asked";

	internal static string Dir(string art) => Path.Combine(_cache, "models", art.ToLowerInvariant());

	internal static void Setup(string folder, string cache, string? gameMain)
	{
		_folder = folder;
		_cache = cache;
		_game = gameMain ?? "";
		if (Interlocked.Exchange(ref _started, 1) == 0)
		{
			new Thread(Work) { IsBackground = true, Priority = ThreadPriority.BelowNormal, Name = "game view models" }.Start();
		}
	}

	/// <summary>A prefab was made again: read it anew the next time it is asked for.</summary>
	internal static void Forget(string art) => States.TryRemove(art, out _);

	internal static State Ask(string art)
	{
		if (States.TryGetValue(art, out State s))
		{
			return s;
		}
		States[art] = State.Reading;
		Queue.Add(art);
		return State.Reading;
	}

	private static void Work()
	{
		foreach (string first in Queue.GetConsumingEnumerable())
		{
			List<string> batch = new List<string> { first };
			while (batch.Count < 24 && Queue.TryTake(out string? more, 60))
			{
				batch.Add(more);
			}
			try
			{
				Read(batch);
			}
			catch (Exception ex)
			{
				Log.Warn("Game view models: " + ex.Message);
			}
			foreach (string a in batch)
			{
				States[a] = Fresh(a) ? State.Ready : State.Failed;
			}
		}
	}

	private static bool Fresh(string art)
	{
		string ok = Path.Combine(Dir(art), "ok");
		return File.Exists(ok) && File.ReadAllText(ok) == Version && Source(art).All(f => File.GetLastWriteTimeUtc(f) <= File.GetLastWriteTimeUtc(ok));
	}

	/// <summary>The files on disk a model is made of (models in the game archives never change).</summary>
	internal static IEnumerable<string> Source(string art)
	{
		if (LevelPrefabs.IsArt(art))
		{
			string n = LevelPrefabs.NameOf(art);
			return new[] { LevelPrefabs.PakPath(n), LevelPrefabs.JsonPath(n) }.Where(File.Exists);
		}
		return Parts(art).Select(p => p.Pak).Where(p => Path.IsPathRooted(p));
	}

	private static List<(string Pak, string Art)> Parts(string art)
	{
		List<(string, string)> r = new List<(string, string)>();
		foreach (string part in LookDictionaries.GetLookParts(art) ?? new List<string> { art })
		{
			string extra = Path.Combine(AppPaths.ResourcesDirectory, "art-extra", part + ".pak");
			if (LookDictionaries.LocalArt.TryGetValue(part, out (string Pak, string Inner) local))
			{
				r.Add((local.Pak, local.Inner));
			}
			else if (LookDictionaries.FindPackageByArtGroup(part) is string pkg)
			{
				r.Add((pkg, part));
			}
			else if (File.Exists(extra))
			{
				r.Add((Path.GetFullPath(extra), part));
			}
		}
		return r;
	}

	private static void Read(List<string> arts)
	{
		List<string> need = arts.Where(a => !Fresh(a)).ToList();
		JArray list = new JArray();
		foreach (string a in need.Where(a => !LevelPrefabs.IsArt(a)))
		{
			List<(string Pak, string Art)> parts = Parts(a);
			if (parts.Count > 0)
			{
				list.Add(new JObject { ["name"] = a, ["parts"] = new JArray(parts.Select(p => new JObject { ["pak"] = p.Pak, ["art"] = p.Art })) });
			}
		}
		Directory.CreateDirectory(Path.Combine(_cache, "models"));
		if (list.Count > 0)
		{
			string f = Path.Combine(_cache, "models", $"list-{Environment.ProcessId}.json");
			File.WriteAllText(f, list.ToString());
			Python(new[] { "models", f, Path.Combine(_cache, "models") }, Path.Combine(_cache, "none"), "", "");
			File.Delete(f);
		}
		foreach (string a in need.Where(LevelPrefabs.IsArt))
		{
			string n = LevelPrefabs.NameOf(a);
			if (LevelPrefabs.IsReady(n))
			{
				Directory.CreateDirectory(Dir(a));
				Python(new[] { "9999", LevelPrefabs.ArtPrefix + n }, Path.GetDirectoryName(LevelPrefabs.PakPath(n))!, Dir(a), LevelPrefabs.JsonPath(n));
			}
		}
		if (_game.Length > 0)
		{
			TextureDictionary.GameMainDir ??= _game;
		}
		foreach (string a in arts)
		{
			string h = Path.Combine(Dir(a), "hashes.txt");
			if (File.Exists(h))
			{
				GameView.Textures(h, Path.Combine(_cache, "wb", "tex"), _ => { }, () => false);
			}
		}
	}

	private static void Python(string[] args, string geo, string outDir, string prefab)
	{
		ProcessStartInfo psi = new ProcessStartInfo("python") { WorkingDirectory = _folder, UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
		psi.ArgumentList.Add("-u");
		psi.ArgumentList.Add(Path.Combine(_folder, "export_map.py"));
		foreach (string a in args)
		{
			psi.ArgumentList.Add(a);
		}
		psi.Environment["T2R_GVCACHE"] = _cache;
		psi.Environment["GEO"] = geo.Replace('\\', '/').TrimEnd('/') + "/";
		psi.Environment["LM"] = psi.Environment["REAL"] = psi.Environment["NOCULL"] = "1";
		psi.Environment["PYTHONIOENCODING"] = "utf-8";
		if (outDir.Length > 0)
		{
			psi.Environment["MAPDIR"] = outDir;
		}
		if (prefab.Length > 0)
		{
			psi.Environment["PREFAB"] = prefab;
		}
		if (_game.Length > 0)
		{
			psi.Environment["T2R_GAMEDIR"] = Path.GetFullPath(Path.Combine(_game, "..", "..", ".."));
		}
		using Process p = Process.Start(psi) ?? throw new InvalidOperationException("python could not be started");
		try
		{
			p.PriorityClass = ProcessPriorityClass.BelowNormal;
		}
		catch
		{
		}
		Task<string> err = p.StandardError.ReadToEndAsync();
		string text = p.StandardOutput.ReadToEnd();
		p.WaitForExit();
		foreach (string l in text.Split('\n').Where(l => l.StartsWith("! ", StringComparison.Ordinal)))
		{
			Log.Warn("Game view models: " + l.Trim());
		}
		if (p.ExitCode != 0)
		{
			Log.Warn("Game view models: " + err.Result);
		}
	}
}
