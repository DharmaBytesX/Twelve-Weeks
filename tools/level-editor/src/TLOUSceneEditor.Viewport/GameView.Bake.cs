using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Text;
using Newtonsoft.Json.Linq;
using TLOUSceneEditor.Core;

namespace TLOUSceneEditor.Viewport;

/// <summary>Baked light of objects cut out of another map (sdk/lightbake/lb_bake.py).  A copy's light belongs to one exact place: the folder
/// name holds the place, so a copy that moves falls back to its old light until it is baked again.</summary>
public sealed partial class GameView
{
	private readonly Dictionary<(string Art, Matrix4x4 World), string?> _baked = new Dictionary<(string, Matrix4x4), string?>();

	/// <summary>The light pictures of the level around the baked copies are used (only when every copy stands where it was baked).</summary>
	internal bool UseBakedSurroundings { get; set; }

	private Process? _baker;
	private volatile bool _stopBake;

	/// <summary>Stops a running bake; the light that was there before stays.</summary>
	internal void StopBake()
	{
		_stopBake = true;
		try
		{
			_baker?.Kill(true);
		}
		catch
		{
		}
	}

	private string BakeRoot => Path.Combine(Cache, _name, "bake");

	internal static string BakeScript => Folder.Length > 0 ? Path.GetFullPath(Path.Combine(Folder, "..", "lightbake", "lb_bake.py")) : "";

	/// <summary>Folder name of a copy's light: the prefab and its place to the centimetre.</summary>
	internal static string BakeId(string art, Matrix4x4 w)
	{
		StringBuilder s = new StringBuilder(art.ToLowerInvariant());
		foreach (float f in new[] { w.M11, w.M12, w.M13, w.M21, w.M22, w.M23, w.M31, w.M32, w.M33, w.M41, w.M42, w.M43 })
		{
			s.Append('|').Append((long)Math.Round(f * 100.0));
		}
		ulong h = 14695981039346656037UL;
		foreach (char c in s.ToString())
		{
			h = (h ^ c) * 1099511628211UL;
		}
		return $"{LevelPrefabs.NameOf(art).ToLowerInvariant()}-{h:x16}";
	}

	private string? BakedFolder(string art, Matrix4x4 world)
	{
		if (!LevelPrefabs.IsArt(art))
		{
			return null;
		}
		if (_baked.Count > 4096)
		{
			_baked.Clear();   // a copy dragged around
		}
		if (!_baked.TryGetValue((art, world), out string? d))
		{
			string f = Path.Combine(BakeRoot, BakeId(art, world));
			_baked[(art, world)] = d = File.Exists(Path.Combine(f, "ok")) ? f : null;
		}
		return d;
	}

	/// <summary>Names of the copies the last bake of this map was made for.</summary>
	private HashSet<string> BakedIds()
	{
		try
		{
			string f = Path.Combine(BakeRoot, "job.json");
			return File.Exists(f) ? JObject.Parse(File.ReadAllText(f))["add"]!.Select(a => (string)a["id"]!).ToHashSet() : new HashSet<string>();
		}
		catch
		{
			return new HashSet<string>();
		}
	}

	/// <summary>0 = every copy has the light of its place, else how many copies do not (a removed copy counts too).</summary>
	internal int BakeOutOfDate(IReadOnlyCollection<(string Art, Matrix4x4 World)> copies)
	{
		HashSet<string> was = BakedIds(), now = copies.Select(c => BakeId(c.Art, c.World)).ToHashSet();
		return Math.Max(now.Count(i => !was.Contains(i)), was.Count(i => !now.Contains(i)));
	}

	/// <summary>Writes the bake job and runs the light baker; every progress line goes to say.  Runs on a worker thread.  "" = done, else what went wrong.</summary>
	internal string Bake(IReadOnlyCollection<(string Art, Matrix4x4 World)> copies, Action<int, string> say)
	{
		string script = BakeScript;
		if (!File.Exists(script))
		{
			return "the light baker is not here: " + script;
		}
		JArray add = new JArray();
		foreach ((string art, Matrix4x4 w) in copies)
		{
			JArray p = (JArray)JObject.Parse(File.ReadAllText(LevelPrefabs.JsonPath(LevelPrefabs.NameOf(art))))["pivot"]!;
			Matrix4x4 m = Matrix4x4.CreateTranslation(-(float)p[0], -(float)p[1], -(float)p[2]) * w;
			add.Add(new JObject { ["id"] = BakeId(art, w), ["pack"] = art.ToLowerInvariant(), ["m"] = new JArray(m.M11, m.M21, m.M31, m.M41, m.M12, m.M22, m.M32, m.M42, m.M13, m.M23, m.M33, m.M43) });
		}
		JArray hide = new JArray(_moved.Where(e => e.Value == null).Select(e => (object)e.Key).ToArray());
		Directory.CreateDirectory(BakeRoot);
		string job = Path.Combine(BakeRoot, "next.json");
		File.WriteAllText(job, new JObject { ["add"] = add, ["hide"] = hide, ["around"] = true }.ToString());
		ProcessStartInfo psi = new ProcessStartInfo("python") { WorkingDirectory = Path.GetDirectoryName(script)!, UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
		foreach (string a in new[] { "-u", script, _name, job })
		{
			psi.ArgumentList.Add(a);
		}
		psi.Environment["T2R_GVCACHE"] = Cache.Replace('\\', '/');
		psi.Environment["PYTHONIOENCODING"] = "utf-8";
		StringBuilder err = new StringBuilder();
		_stopBake = false;
		using Process p2 = Process.Start(psi) ?? throw new InvalidOperationException("python could not be started");
		try
		{
			p2.PriorityClass = ProcessPriorityClass.BelowNormal;
		}
		catch
		{
		}
		_baker = p2;
		p2.ErrorDataReceived += (_, e) =>
		{
			if (e.Data != null)
			{
				err.AppendLine(e.Data);
			}
		};
		p2.BeginErrorReadLine();
		string? line;
		while ((line = p2.StandardOutput.ReadLine()) != null)
		{
			string[] q = line.Split(' ', 3);
			if (q.Length == 3 && q[0] == "P" && int.TryParse(q[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out int pct))
			{
				say(pct, q[2]);
			}
		}
		p2.WaitForExit();
		_baker = null;
		if (_stopBake)
		{
			return "stopped";
		}
		if (p2.ExitCode == 0)
		{
			return "";
		}
		Log.Warn("Bake light: " + err);
		return err.ToString().Split('\n', StringSplitOptions.RemoveEmptyEntries).LastOrDefault()?.Trim() ?? "exit " + p2.ExitCode;
	}
}
