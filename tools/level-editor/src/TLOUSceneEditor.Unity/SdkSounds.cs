using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using TLOUSceneEditor.Core;

namespace TLOUSceneEditor.Unity;

/// <summary>
/// SDK phase 1: the Asset Viewer's sound banks. Bank names come from the game's banks.txt; a bank's .bnk is found by scanning the
/// psarcs once (index cached in levelcache/sdk-banks.v2.txt; the PC files of 15 banks have other names, e.g. wpn-rifle-vepr is in
/// soundbank4/wpn-rifle-boar.bnk, so the bank's own name at file offset 64 is the key), read with GameArchive, and decoded to WAV by vgmstream-cli (ATRAC9 + PCM,
/// every subsong, wave names = the bank's stream names) into levelcache/sdk-audio/&lt;bank&gt;/. Read only: nothing is written next to the game.
/// The waves are what the bank holds, not the engine mix (no 3D, reverb, variation or event logic).
/// </summary>
public static class SdkSounds
{
	public sealed record Wave(string Name, string Path, double Seconds, int Channels, int Rate);

	private static readonly object Gate = new object();
	private static Dictionary<string, (string Arc, string File)>? _where;   // bank name (banks.txt = the bank's own name) -> psarc path, file in it
	private static string CacheDir => System.IO.Path.Combine(AppPaths.BaseDirectory, "levelcache");
	private static string IndexPath => System.IO.Path.Combine(CacheDir, "sdk-banks.v2.txt");

	public static string AudioDir => System.IO.Path.Combine(CacheDir, "sdk-audio");

	/// <summary>Bank names from banks.txt (empty when the game folder is not set).</summary>
	public static List<string> BankNames(string gameMain)
	{
		string p = System.IO.Path.Combine(gameMain ?? "", "banks.txt");
		if (!File.Exists(p))
		{
			return new List<string>();
		}
		return File.ReadAllLines(p).Select(l => l.Trim()).Where(l => l.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(l => l, StringComparer.OrdinalIgnoreCase).ToList();
	}

	/// <summary>vgmstream-cli.exe: env T2R_VGMSTREAM, &lt;exe dir&gt;/vgmstream, then tools/local/vgmstream two levels up (the dev tree).</summary>
	public static string? Decoder()
	{
		foreach (string? c in new[] { Environment.GetEnvironmentVariable("T2R_VGMSTREAM"), System.IO.Path.Combine(AppPaths.BaseDirectory, "vgmstream", "vgmstream-cli.exe"),
			System.IO.Path.GetFullPath(System.IO.Path.Combine(AppPaths.BaseDirectory, "..", "..", "vgmstream", "vgmstream-cli.exe")) })
		{
			if (!string.IsNullOrEmpty(c) && File.Exists(c))
			{
				return c;
			}
		}
		return null;
	}

	private static void EnsureIndex(string gameMain)
	{
		if (_where != null)
		{
			return;
		}
		_where = new Dictionary<string, (string, string)>(StringComparer.OrdinalIgnoreCase);
		try
		{
			if (File.Exists(IndexPath))
			{
				foreach (string l in File.ReadAllLines(IndexPath))
				{
					string[] c = l.Split('\t');
					if (c.Length == 3)
					{
						_where[c[0]] = (System.IO.Path.Combine(gameMain, c[1]), c[2]);
					}
				}
				if (_where.Count > 0)
				{
					return;
				}
			}
		}
		catch (Exception ex)
		{
			Log.Warn("sdk sounds: index unreadable, rebuilding: " + ex.Message);
			_where.Clear();
		}
		Stopwatch sw = Stopwatch.StartNew();
		List<string> lines = new List<string>();
		foreach (string arc in Directory.GetFiles(gameMain, "*.psarc"))
		{
			try
			{
				using GameArchive a = new GameArchive(arc);
				foreach (string f in a.Files.Keys)
				{
					if (f.EndsWith(".bnk", StringComparison.OrdinalIgnoreCase))
					{
						string bank = System.IO.Path.GetFileNameWithoutExtension(f);
						try
						{
							// the bank's own name (string at +64); the PC file name differs for some weapon banks
							byte[] h = a.ReadFile(f, 0, (int)Math.Min(128, a.Files[f].Size));
							int end = Array.IndexOf(h, (byte)0, 64);
							if (end > 64 && h[64] >= 'a' && h[64] <= 'z')
							{
								bank = System.Text.Encoding.ASCII.GetString(h, 64, end - 64);
							}
						}
						catch
						{
						}
						if (_where.TryAdd(bank, (arc, f)))
						{
							lines.Add(bank + "\t" + System.IO.Path.GetFileName(arc) + "\t" + f);
						}
					}
				}
			}
			catch (Exception ex)
			{
				Log.Warn($"sdk sounds: {System.IO.Path.GetFileName(arc)}: {ex.Message}");
			}
		}
		try
		{
			Directory.CreateDirectory(CacheDir);
			File.WriteAllLines(IndexPath, lines);
		}
		catch
		{
		}
		Log.Info($"sdk sounds: {_where.Count} banks indexed in {sw.ElapsedMilliseconds} ms");
	}

	/// <summary>The bank's raw .bnk bytes (null = not found).</summary>
	public static byte[]? ReadBank(string gameMain, string bank, out string where)
	{
		where = "";
		lock (Gate)
		{
			EnsureIndex(gameMain);
			if (!_where!.TryGetValue(bank, out var loc))
			{
				return null;
			}
			where = System.IO.Path.GetFileName(loc.Arc) + " " + loc.File;
			using GameArchive a = new GameArchive(loc.Arc);
			if (!a.Files.TryGetValue(loc.File, out var e))
			{
				return null;
			}
			return a.ReadFile(loc.File, 0, (int)e.Size);
		}
	}

	/// <summary>Decodes a bank to WAV files (cached: a second call only lists them). Blocking; call on a worker thread.</summary>
	public static List<Wave> Decode(string gameMain, string bank, out string status)
	{
		string dir = System.IO.Path.Combine(AudioDir, bank);
		string done = System.IO.Path.Combine(dir, ".done");
		if (!File.Exists(done))
		{
			string? exe = Decoder();
			if (exe == null)
			{
				status = "vgmstream-cli.exe not found (set T2R_VGMSTREAM or put vgmstream\\ next to the editor)";
				return new List<Wave>();
			}
			byte[]? data = ReadBank(gameMain, bank, out string where);
			if (data == null)
			{
				status = $"bank {bank} not found in the game archives";
				return new List<Wave>();
			}
			Directory.CreateDirectory(dir);
			string bnk = System.IO.Path.Combine(dir, bank + ".bnk");
			File.WriteAllBytes(bnk, data);
			ProcessStartInfo psi = new ProcessStartInfo(exe)
			{
				UseShellExecute = false,
				CreateNoWindow = true,
				RedirectStandardOutput = true,
				RedirectStandardError = true,
				WorkingDirectory = dir
			};
			psi.ArgumentList.Add("-i");
			psi.ArgumentList.Add("-S");
			psi.ArgumentList.Add("0");
			psi.ArgumentList.Add("-o");
			psi.ArgumentList.Add(System.IO.Path.Combine(dir, "?02s_?n.wav"));
			psi.ArgumentList.Add(bnk);
			using (Process p = Process.Start(psi)!)
			{
				p.StandardOutput.ReadToEndAsync();
				string err = p.StandardError.ReadToEnd();
				if (!p.WaitForExit(120000))
				{
					try
					{
						p.Kill();
					}
					catch
					{
					}
					status = "vgmstream timed out";
					return new List<Wave>();
				}
				if (p.ExitCode != 0 && !Directory.EnumerateFiles(dir, "*.wav").Any())
				{
					status = "vgmstream failed: " + err.Split('\n').FirstOrDefault(l => l.Trim().Length > 0);
					return new List<Wave>();
				}
			}
			try
			{
				File.Delete(bnk);
			}
			catch
			{
			}
			File.WriteAllText(done, where);
			Log.Info($"sdk sounds: {bank} ({where}, {data.Length / 1024} KB) decoded");
		}
		List<Wave> waves = Directory.EnumerateFiles(dir, "*.wav").OrderBy(f => f, StringComparer.OrdinalIgnoreCase).Select(ReadWave).Where(w => w != null).Select(w => w!).ToList();
		status = $"{waves.Count} wave(s), {waves.Sum(w => w.Seconds):0.0} s";
		return waves;
	}

	/// <summary>RIFF header -> duration / channels / rate (null = not a readable WAV).</summary>
	public static Wave? ReadWave(string path)
	{
		try
		{
			using FileStream f = File.OpenRead(path);
			using BinaryReader r = new BinaryReader(f);
			if (new string(r.ReadChars(4)) != "RIFF")
			{
				return null;
			}
			r.ReadInt32();
			if (new string(r.ReadChars(4)) != "WAVE")
			{
				return null;
			}
			int ch = 0, rate = 0, bits = 16;
			long dataLen = 0;
			while (f.Position + 8 <= f.Length)
			{
				string id = new string(r.ReadChars(4));
				int len = r.ReadInt32();
				long next = f.Position + len + (len & 1);
				if (id == "fmt ")
				{
					r.ReadInt16();
					ch = r.ReadInt16();
					rate = r.ReadInt32();
					r.ReadInt32();
					r.ReadInt16();
					bits = r.ReadInt16();
				}
				else if (id == "data")
				{
					dataLen = len;
					break;
				}
				f.Position = next;
			}
			double sec = ch > 0 && rate > 0 ? dataLen / (double)(ch * rate * Math.Max(1, bits / 8)) : 0;
			string name = System.IO.Path.GetFileNameWithoutExtension(path);
			if (name.EndsWith(".wav", StringComparison.OrdinalIgnoreCase))
			{
				name = name.Substring(0, name.Length - 4);   // vgmstream's ?n already ends in .wav for some banks
			}
			return new Wave(name, path, sec, ch, rate);
		}
		catch
		{
			return null;
		}
	}
}
