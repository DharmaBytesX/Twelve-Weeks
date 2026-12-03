using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.MemoryMappedFiles;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using TLOUSceneEditor.Core;

namespace TLOUSceneEditor.Viewport;

/// <summary>Draw mode "Game": the open map drawn live with the game's own shaders and light formulas by a separate program
/// (sdk/gameview/gameview.exe, Direct3D 12). It sits as a click-through child window over the normal scene picture, so the
/// camera, picking, selection and handles work as before. First use of a map: the map is read once (gv_bake.py) and kept in gvcache.
/// The program is separate on purpose: a graphics driver error in it cannot take the editor down.</summary>
public sealed partial class GameView : IDisposable
{
	private const int Size = 256 + 4096 * 52;
	private const int MaxMoves = 4096;

	private readonly NativeViewportHost _host;
	private readonly string _geometry;
	private readonly string _name;
	private MemoryMappedFile? _map;
	private MemoryMappedViewAccessor? _v;
	private Process? _exe;
	private Process? _bake;
	private volatile bool _closed;
	private uint _moveSeq;
	private Dictionary<(string Level, uint Offset), List<int>>? _draws;
	private Matrix4x4[]? _base;
	private (int Verts, int Indices)[]? _counts;
	private readonly Dictionary<MapItem, (Matrix4x4 M, bool Hidden)> _sent = new Dictionary<MapItem, (Matrix4x4, bool)>();
	private readonly Dictionary<int, Matrix4x4?> _moved = new Dictionary<int, Matrix4x4?>();
	private int _tick;

	/// <summary>One line for the scene status bar; "" = nothing to say.</summary>
	public string Status { get; private set; } = "";

	public bool Ready { get; private set; }

	public bool Failed { get; private set; }

	public float FrameMs => _v?.ReadSingle(72) ?? 0f;

	public int Drawn => (int)(_v?.ReadUInt32(76) ?? 0);

	/// <summary>Drawn pieces that were moved or hidden with an editor object so far.</summary>
	public int Matched { get; private set; }

	private GameView(NativeViewportHost host, string geometry, string name)
	{
		_host = host;
		_geometry = geometry;
		_name = name;
	}

	internal static string Folder
	{
		get
		{
			foreach (string c in new[] { Path.Combine(AppPaths.BaseDirectory, "gameview"), Path.Combine(AppPaths.BaseDirectory, "sdk", "gameview"), Path.Combine(AppPaths.BaseDirectory, "..", "sdk", "gameview") })
			{
				if (File.Exists(Path.Combine(c, "gameview.exe")))
				{
					return Path.GetFullPath(c);
				}
			}
			return "";
		}
	}

	internal static string Cache => Environment.GetEnvironmentVariable("T2R_GVCACHE") ?? Path.GetFullPath(Path.Combine(Folder, "..", "..", "gvcache"));

	internal static GameView? Start(NativeViewportHost host, string geometryDir, string mapName, string? gameMain)
	{
		string f = Folder;
		if (f.Length == 0)
		{
			Log.Warn("Game view: sdk/gameview/gameview.exe not found.");
			return null;
		}
		GameView g = new GameView(host, geometryDir, mapName);
		Task.Run(() => g.Run(f, gameMain));
		return g;
	}

	private void Say(string s, bool failed = false)
	{
		Status = s;
		if (failed)
		{
			Failed = true;
			Log.Warn(s);
		}
	}

	private void Run(string folder, string? gameMain)
	{
		try
		{
			string cache = Path.Combine(Cache, _name);
			Say("Game view: reading the map...");
			ProcessStartInfo psi = new ProcessStartInfo("python") { WorkingDirectory = folder, UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
			foreach (string a in new[] { "-u", Path.Combine(folder, "gv_bake.py"), _geometry, cache })
			{
				psi.ArgumentList.Add(a);
			}
			psi.Environment["T2R_GVCACHE"] = Cache;
			if (!string.IsNullOrEmpty(gameMain))
			{
				psi.Environment["T2R_GAMEDIR"] = Path.GetFullPath(Path.Combine(gameMain, "..", "..", ".."));
			}
			StringBuilder err = new StringBuilder();
			_bake = Process.Start(psi);
			if (_bake == null)
			{
				Say("Game view: python could not be started.", true);
				return;
			}
			_bake.ErrorDataReceived += (_, e) =>
			{
				if (e.Data != null)
				{
					err.AppendLine(e.Data);
				}
			};
			_bake.BeginErrorReadLine();
			string? line;
			while ((line = _bake.StandardOutput.ReadLine()) != null)
			{
				string[] p = line.Split(' ', 3);
				if (p.Length == 3 && p[0] == "P" && int.TryParse(p[1], out int pct))
				{
					Say(pct < 0 ? "Game view: " + p[2] : $"Game view: reading the map {pct * 6 / 10} % ({p[2]})");
				}
			}
			_bake.WaitForExit();
			if (_closed)
			{
				return;
			}
			if (_bake.ExitCode != 0)
			{
				Log.Warn("Game view map reader: " + err);
				Say("Game view: the map could not be read (see the log).", true);
				return;
			}
			if (!string.IsNullOrEmpty(gameMain))
			{
				TextureDictionary.GameMainDir = gameMain;
			}
			Textures(Path.Combine(cache, "map", "hashes.txt"), Path.Combine(Cache, "wb", "tex"), s => Say("Game view: " + s), () => _closed);
			LoadPlacements(Path.Combine(cache, "map"));
			if (!_closed)
			{
				Launch(folder, cache);
			}
		}
		catch (Exception ex)
		{
			Say("Game view: " + ex.Message, true);
		}
	}

	/// <summary>The map's textures in full size, straight from the game's texture archives (kept, shared by every map).</summary>
	internal static void Textures(string list, string dir, Action<string> say, Func<bool> stop)
	{
		Directory.CreateDirectory(dir);
		List<ulong> need = new List<ulong>();
		foreach (string l in File.ReadLines(list))
		{
			if (l.Length >= 16 && ulong.TryParse(l.AsSpan(0, 16), System.Globalization.NumberStyles.HexNumber, null, out ulong h) && h != 0 && !File.Exists(Path.Combine(dir, $"{h:x16}.bin")))
			{
				need.Add(h);
			}
		}
		if (need.Count == 0)
		{
			return;
		}
		say("textures...");
		TextureDictionary.EnsureIndex();
		int n = 0, miss = 0;
		foreach (ulong h in need)
		{
			if (stop())
			{
				return;
			}
			var e = TextureDictionary.Lookup(h);
			byte[]? b = e != null ? TextureDictionary.Read(e) : null;
			if (b == null)
			{
				miss++;
				continue;
			}
			string f = Path.Combine(dir, $"{h:x16}.bin");
			using (BinaryWriter w = new BinaryWriter(File.Create(f + ".tmp")))
			{
				w.Write((int)e!.Format);
				w.Write((int)e.Mips);
				w.Write((int)e.Width);
				w.Write((int)e.Height);
				w.Write(b);
			}
			File.Move(f + ".tmp", f, true);
			if ((++n & 15) == 0)
			{
				say($"textures {n} / {need.Count}");
			}
		}
		Log.Info($"Game view: {n} texture(s) read, {miss} not found.");
	}

	/// <summary>Which drawn pieces belong to which placement record of which level pak (for moved / hidden objects).</summary>
	private void LoadPlacements(string dir)
	{
		byte[] d = File.ReadAllBytes(Path.Combine(dir, "draws.bin"));
		byte[] p = File.ReadAllBytes(Path.Combine(dir, "place.bin"));
		string[] lv = File.ReadAllLines(Path.Combine(dir, "levels.txt"));
		int n = BitConverter.ToInt32(d, 0);
		_base = new Matrix4x4[n];
		_counts = new (int, int)[n];
		Dictionary<(string, uint), List<int>> q = new Dictionary<(string, uint), List<int>>();
		for (int i = 0; i < n; i++)
		{
			ReadOnlySpan<float> m = MemoryMarshal.Cast<byte, float>(d.AsSpan(8 + 1164 * i + 972, 64));
			_base[i] = new Matrix4x4(m[0], m[4], m[8], 0, m[1], m[5], m[9], 0, m[2], m[6], m[10], 0, m[3], m[7], m[11], 1);
			_counts[i] = (BitConverter.ToInt32(d, 8 + 1164 * i + 12 + 12) & 0x7fffff, BitConverter.ToInt32(d, 8 + 1164 * i + 4));
			int l = BitConverter.ToInt32(p, 12 * i);
			(string, uint) key = (l >= 0 && l < lv.Length ? lv[l] : "", BitConverter.ToUInt32(p, 12 * i + 4));
			if (!q.TryGetValue(key, out List<int>? list))
			{
				q[key] = list = new List<int>();
			}
			list.Add(i);
		}
		_draws = q;
	}

	private void Launch(string folder, string cache)
	{
		string name = $"T2RGameView-{Environment.ProcessId}-{Environment.TickCount64}";
		_map = MemoryMappedFile.CreateNew(name, Size);
		MemoryMappedViewAccessor v = _map.CreateViewAccessor();
		v.Write(0, 0x57495647u);
		v.Write(48, (long)_host.HostHwnd);
		v.Write(56, (uint)Environment.ProcessId);
		_v = v;
		OpenLive(name);
		ProcessStartInfo psi = new ProcessStartInfo(Path.Combine(folder, "gameview.exe")) { WorkingDirectory = folder, UseShellExecute = false, CreateNoWindow = true };
		foreach (string a in new[] { cache, Path.Combine(Cache, "wb", "tex"), "-link", name })
		{
			psi.ArgumentList.Add(a);
		}
		if (UseBakedSurroundings && File.Exists(Path.Combine(BakeRoot, "job.json")))
		{
			psi.Environment["GV_TEX2"] = Path.Combine(BakeRoot, "host").Replace('\\', '/');
		}
		_exe = Process.Start(psi);
		Say("Game view: starting");
		Stopwatch sw = Stopwatch.StartNew();
		while (!_closed && _exe != null && !_exe.HasExited && sw.Elapsed.TotalMinutes < 5)
		{
			uint st = v.ReadUInt32(64);
			if (st == 2)
			{
				Ready = true;
				Say("");
				Log.Info($"Game view: ready after {sw.Elapsed.TotalSeconds:F1} s.");
				return;
			}
			if (st == 9)
			{
				break;
			}
			Say($"Game view: {Message()} {60 + v.ReadUInt32(68) * 4 / 10} %");
			Thread.Sleep(60);
		}
		if (!_closed)
		{
			Say("Game view could not start: " + Message(), true);
		}
	}

	private string Message()
	{
		if (_v == null)
		{
			return "";
		}
		byte[] b = new byte[160];
		_v.ReadArray(88, b, 0, 160);
		int n = Array.IndexOf(b, (byte)0);
		return Encoding.ASCII.GetString(b, 0, n < 0 ? 160 : n);
	}

	/// <summary>Plants and trees move in the wind (set from the settings).</summary>
	public static bool Wind { get; set; } = true;

	/// <summary>Every editor tick (UI thread): camera, visibility, moved and hidden objects.</summary>
	public void Tick(Vector3 eye, Vector3 fwd, float fovDegrees, bool visible, IReadOnlyList<MapItem> items, IReadOnlyList<MapItem> selected)
	{
		MemoryMappedViewAccessor? v = _v;
		if (v == null || _closed)
		{
			return;
		}
		_tick++;
		if (Ready && _exe != null && (_tick & 31) == 0 && _exe.HasExited && !Failed)
		{
			Ready = false;
			_host.Overlay = IntPtr.Zero;
			Say("Game view stopped: " + Message(), true);
			return;
		}
		v.Write(16, eye.X);
		v.Write(20, eye.Y);
		v.Write(24, eye.Z);
		v.Write(28, fwd.X);
		v.Write(32, fwd.Y);
		v.Write(36, fwd.Z);
		v.Write(40, fovDegrees);
		v.Write(48, (long)_host.HostHwnd);
		v.Write(12, visible ? 1u : 0u);
		v.Write(60, Wind ? 2u : 0u);
		if (_host.Overlay == IntPtr.Zero && Ready && v.ReadUInt32(84) != 0)
		{
			_host.Overlay = (IntPtr)v.ReadUInt32(84);
		}
		if (_draws == null || !Ready)
		{
			return;
		}
		bool any = false;
		IReadOnlyList<MapItem> look = _tick % 8 == 0 ? items : selected;
		for (int i = 0; i < look.Count; i++)
		{
			any |= Check(look[i]);
		}
		if (!any)
		{
			return;
		}
		int k = 0;
		float[] m = new float[12];
		foreach (KeyValuePair<int, Matrix4x4?> e in _moved)
		{
			if (k >= MaxMoves)
			{
				Log.Warn("Game view: more than 4096 moved pieces, the rest keeps its old place.");
				break;
			}
			Matrix4x4 t = e.Value ?? default;
			m[0] = t.M11; m[1] = t.M21; m[2] = t.M31; m[3] = t.M41;
			m[4] = t.M12; m[5] = t.M22; m[6] = t.M32; m[7] = t.M42;
			m[8] = t.M13; m[9] = t.M23; m[10] = t.M33; m[11] = t.M43;
			v.Write(256 + 52 * k, (uint)e.Key);
			v.WriteArray(256 + 52 * k + 4, m, 0, 12);
			k++;
		}
		v.Write(248, (uint)k);
		v.Write(252, ++_moveSeq);
	}

	private bool Check(MapItem it)
	{
		bool known = _sent.TryGetValue(it, out (Matrix4x4 M, bool Hidden) was);
		if (known ? was.M == it.Transform && was.Hidden == it.Hidden : it.Transform == it.BaseTransform && !it.Hidden)
		{
			return false;
		}
		_sent[it] = (it.Transform, it.Hidden);
		if (it.PlacementOffset <= 0 || !_draws!.TryGetValue((Path.GetFileNameWithoutExtension(it.Source), (uint)it.PlacementOffset), out List<int>? list))
		{
			return false;
		}
		bool any = false;
		foreach (int i in list)
		{
			// a placement record can hold many copies: the ones that stand where this object came from
			if (Vector3.DistanceSquared(_base![i].Translation, it.BaseTransform.Translation) > 1e-4f || MathF.Abs(_base[i].M11 - it.BaseTransform.M11) + MathF.Abs(_base[i].M33 - it.BaseTransform.M33) > 1e-2f)
			{
				continue;
			}
			_moved[i] = it.Hidden ? null : it.Transform;
			any = true;
			Matched++;
		}
		return any;
	}

	public void Dispose()
	{
		_closed = true;
		_host.Overlay = IntPtr.Zero;
		CloseLive();
		MemoryMappedViewAccessor? v = _v;
		MemoryMappedFile? map = _map;
		_v = null;
		try
		{
			v?.Write(8, 1u);
		}
		catch
		{
		}
		Process? b = _bake, x = _exe;
		Task.Run(() =>
		{
			try
			{
				if (b != null && !b.HasExited)
				{
					b.Kill(true);
				}
				if (x != null && !x.WaitForExit(3000))
				{
					x.Kill();
				}
			}
			catch
			{
			}
			v?.Dispose();
			map?.Dispose();
		});
	}
}
