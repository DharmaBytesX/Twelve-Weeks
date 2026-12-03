using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using TLOUSceneEditor.Core;

namespace TLOUSceneEditor.Viewport;

/// <summary>Pictures of models for lists, drawn by the Game view's program with the game's own surfaces in even studio light (its debug view 14). Every model is
/// turned so that its front shows and fitted into its frame; eight are drawn at once.</summary>
public static class ModelPhotos
{
	public const int W = 480, H = 360;
	private const int Cols = 4, Rows = 2;
	private static readonly SemaphoreSlim One = new SemaphoreSlim(1, 1);

	public sealed class Shot
	{
		public string Art = "", File = "";
		/// <summary>Degrees: the model's front then faces +z.</summary>
		public float Turn;
		public Vector3 Min, Max;
	}

	/// <summary>A picture is there and not older than the model.</summary>
	public static bool Fresh(string art, string file) => File.Exists(file) && GameViewModels.Source(art).All(s => File.GetLastWriteTimeUtc(s) <= File.GetLastWriteTimeUtc(file));

	/// <summary>Takes the pictures; one(file) for each that is ready (any thread). False: no Game view here, or no map was read for it yet.</summary>
	public static async Task<bool> Take(List<Shot> shots, string gameMain, Action<string> one)
	{
		string folder = GameView.Folder;
		if (folder.Length == 0 || shots.Count == 0)
		{
			return false;
		}
		string cache = GameView.Cache;
		string? map = !Directory.Exists(cache) ? null : Directory.GetDirectories(cache).Where(d => File.Exists(Path.Combine(d, "all.key")) && File.Exists(Path.Combine(d, "map", "draws.bin")))
			.OrderBy(d => new FileInfo(Path.Combine(d, "map", "draws.bin")).Length).FirstOrDefault();
		if (map == null)
		{
			return false;
		}
		GameViewModels.Setup(folder, cache, gameMain);
		await One.WaitAsync();
		try
		{
			return await Task.Run(() =>
			{
				bool all = true;
				foreach (Shot[] part in shots.Chunk(Cols * Rows))
				{
					all &= Batch(part, folder, cache, map, one);
				}
				return all;
			});
		}
		catch (Exception ex)
		{
			Log.Warn("model pictures: " + ex.Message);
			return false;
		}
		finally
		{
			One.Release();
		}
	}

	private static bool Batch(Shot[] part, string folder, string cache, string map, Action<string> one)
	{
		foreach (Shot s in part)
		{
			GameViewModels.Ask(s.Art);
		}
		DateTime end = DateTime.UtcNow.AddMinutes(10);
		while (part.Any(s => GameViewModels.Ask(s.Art) == GameViewModels.State.Reading) && DateTime.UtcNow < end)
		{
			Thread.Sleep(200);
		}
		const float Far = 100f, Up = 2000f, CW = 4f, CH = 3f;
		List<string> lines = new List<string>();
		List<(Shot S, int X, int Y)> cells = new List<(Shot, int, int)>();
		foreach (Shot s in part)
		{
			if (GameViewModels.Ask(s.Art) != GameViewModels.State.Ready)
			{
				continue;
			}
			int cx = cells.Count % Cols, cy = cells.Count / Cols;
			Matrix4x4 turn = Matrix4x4.CreateTranslation(-(s.Min + s.Max) * 0.5f) * Matrix4x4.CreateRotationY((s.Turn + 32f) * MathF.PI / 180f) * Matrix4x4.CreateRotationX(20f * MathF.PI / 180f);
			Vector3 lo = new Vector3(float.MaxValue), hi = new Vector3(float.MinValue);
			for (int k = 0; k < 8; k++)
			{
				Vector3 p = Vector3.Transform(new Vector3((k & 1) != 0 ? s.Max.X : s.Min.X, (k & 2) != 0 ? s.Max.Y : s.Min.Y, (k & 4) != 0 ? s.Max.Z : s.Min.Z), turn);
				lo = Vector3.Min(lo, p);
				hi = Vector3.Max(hi, p);
			}
			float f = 0.93f * MathF.Min(CW / MathF.Max(hi.X - lo.X, 0.01f), CH / MathF.Max(hi.Y - lo.Y, 0.01f));
			Matrix4x4 m = Pivot(s.Art) * turn * Matrix4x4.CreateTranslation(-(lo + hi) * 0.5f) * Matrix4x4.CreateScale(f)
				* Matrix4x4.CreateTranslation((cx - (Cols - 1) * 0.5f) * CW, Up - (cy - (Rows - 1) * 0.5f) * CH, 0f);
			lines.Add(GameViewModels.Dir(s.Art).Replace('\\', '/') + "|" + string.Join(" ", new[] { m.M11, m.M21, m.M31, m.M41, m.M12, m.M22, m.M32, m.M42, m.M13, m.M23, m.M33, m.M43 }.Select(v => v.ToString("R", CultureInfo.InvariantCulture))));
			cells.Add((s, cx, cy));
		}
		if (cells.Count == 0)
		{
			return false;
		}
		string work = Path.Combine(cache, "models", $"photo-{Environment.ProcessId}"), list = work + ".txt", raw = work + ".raw";
		File.WriteAllLines(list, lines);
		int w = W * Cols, h = H * Rows;
		float fov = 2f * MathF.Atan(Rows * CH * 0.5f / Far) * 180f / MathF.PI;
		ProcessStartInfo psi = new ProcessStartInfo(Path.Combine(folder, "gameview.exe")) { WorkingDirectory = folder, UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true };
		foreach (string a in new[] { map, Path.Combine(cache, "wb", "tex"), "-shot", raw, w.ToString(), h.ToString(), "0", $"{Up:0}", $"{Far:0}", "0", $"{Up:0}", "0", fov.ToString("0.0000", CultureInfo.InvariantCulture), "0.6" })
		{
			psi.ArgumentList.Add(a);
		}
		psi.Environment["GV_COPIES"] = list;
		psi.Environment["GVDBG"] = "14";
		int code;
		using (Process p = Process.Start(psi) ?? throw new InvalidOperationException("gameview.exe could not be started"))
		{
			try
			{
				p.PriorityClass = ProcessPriorityClass.BelowNormal;
			}
			catch
			{
			}
			Task<string> o = p.StandardOutput.ReadToEndAsync();
			if (!p.WaitForExit(300000))
			{
				p.Kill();
			}
			p.WaitForExit();
			code = p.ExitCode;
		}
		File.Delete(list);
		if (code != 0 || !File.Exists(raw))
		{
			Log.Warn($"model pictures: the Game view ended with {code}");
			return false;
		}
		byte[] b = File.ReadAllBytes(raw);
		File.Delete(raw);
		if (b.Length != w * h * 4)
		{
			return false;
		}
		foreach ((Shot s, int cx, int cy) in cells)
		{
			byte[] px = new byte[W * H * 4];
			for (int y = 0; y < H; y++)
			{
				for (int x = 0; x < W; x++)
				{
					int i = ((cy * H + y) * w + cx * W + x) * 4, j = (y * W + x) * 4;
					px[j] = b[i + 2];
					px[j + 1] = b[i + 1];
					px[j + 2] = b[i];
					px[j + 3] = 255;
				}
			}
			BitmapSource bmp = BitmapSource.Create(W, H, 96, 96, PixelFormats.Bgr32, null, px, W * 4);
			Directory.CreateDirectory(Path.GetDirectoryName(s.File)!);
			using (FileStream fs = File.Create(s.File + ".tmp"))
			{
				PngBitmapEncoder enc = new PngBitmapEncoder();
				enc.Frames.Add(BitmapFrame.Create(bmp));
				enc.Save(fs);
			}
			File.Move(s.File + ".tmp", s.File, true);
			one(s.File);
		}
		return cells.Count == part.Length;
	}

	private static Matrix4x4 Pivot(string art)
	{
		if (!LevelPrefabs.IsArt(art))
		{
			return Matrix4x4.Identity;
		}
		Newtonsoft.Json.Linq.JArray p = (Newtonsoft.Json.Linq.JArray)Newtonsoft.Json.Linq.JObject.Parse(File.ReadAllText(LevelPrefabs.JsonPath(LevelPrefabs.NameOf(art))))["pivot"]!;
		return Matrix4x4.CreateTranslation(-(float)p[0], -(float)p[1], -(float)p[2]);
	}
}
