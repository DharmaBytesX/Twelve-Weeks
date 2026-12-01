using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading.Tasks;
using TLOUSceneEditor.Core;
using TLOUSceneEditor.Viewport;

namespace TLOUSceneEditor.Unity;

/// <summary>Collision of spawned props for the overlay: the art group's actor pak (extracted from the game like its mesh) is
/// converted once with prop_col_dump.py (CPU only: every Havok body / compound / convex hull of COLLISION_DATA_FOREGROUND,
/// root compressed meshes) into actor-space triangles, cached in levelcache/propcol.</summary>
public static class PropCollision
{
	/// <summary>Boxes used when the dump finds nothing for ND's invisible collision actors (tools/maps/collision_walls.py ACTORS, measured hulls).</summary>
	private static readonly Dictionary<string, (float[] Lo, float[] Hi)> KnownBoxes = new Dictionary<string, (float[], float[])>(StringComparer.OrdinalIgnoreCase)
	{
		["invisible-block-050x300x200"] = (new[] { 0f, 0f, 0f }, new[] { 0.5f, 3f, 2f }),
		["invis-collision"] = (new[] { -1.5f, -1.5f, -0.05f }, new[] { 1.5f, 1.5f, 0.05f })
	};

	public static Task<(float[] Tris, int Count)?> LoadAsync(string art, string gameMain)
	{
		return Task.Run(() => Load(art, gameMain));
	}

	private static (float[] Tris, int Count)? Load(string art, string gameMain)
	{
		List<string> parts = LookDictionaries.GetLookParts(art) ?? new List<string> { art };
		List<float> all = new List<float>();
		bool anyRead = false;
		foreach (string part in parts.Distinct(StringComparer.OrdinalIgnoreCase))
		{
			string? pkg = LookDictionaries.FindPackageByArtGroup(part);
			if (pkg == null)
			{
				continue;
			}
			float[]? t = LoadPart(part, pkg, gameMain);
			if (t != null)
			{
				anyRead = true;
				all.AddRange(t);
			}
		}
		if (all.Count == 0 && KnownBoxes.TryGetValue(art, out var box))
		{
			all.AddRange(BoxTris(box.Lo, box.Hi));
			anyRead = true;
			Log.Info($"Prop collision: '{art}' drawn from its measured box (tools/maps/collision_walls.py).");
		}
		if (!anyRead)
		{
			return null;
		}
		return (all.ToArray(), all.Count / 9);
	}

	private static float[]? LoadPart(string part, string pkg, string gameMain)
	{
		byte[]? bytes;
		lock (ViewportHost.ArtGroupIoLock)
		{
			bytes = Ndarc.FindAndExtractActor(pkg, gameMain);
		}
		if (bytes == null || bytes.Length == 0)
		{
			Log.Warn($"Prop collision: actor pak of '{part}' could not be extracted.");
			return null;
		}
		string dir = Path.Combine(AppPaths.BaseDirectory, "levelcache", "propcol");
		Directory.CreateDirectory(dir);
		string hash = Convert.ToHexString(SHA1.HashData(bytes)).Substring(0, 10).ToLowerInvariant();
		string safe = string.Concat(part.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c));
		string cache = Path.Combine(dir, $"{safe}-{hash}.t2col");
		if (!File.Exists(cache))
		{
			string? dumper = CollisionCache.FindScript("prop_col_dump.py");
			if (dumper == null)
			{
				Log.Warn("Prop collision: prop_col_dump.py not found next to the editor.");
				return null;
			}
			string tmp = Path.Combine(dir, $"tmp-{safe}-{hash}.pak");
			try
			{
				File.WriteAllBytes(tmp, bytes);
				ProcessStartInfo psi = new ProcessStartInfo("python")
				{
					UseShellExecute = false,
					CreateNoWindow = true,
					RedirectStandardOutput = true,
					RedirectStandardError = true
				};
				psi.ArgumentList.Add(dumper);
				psi.ArgumentList.Add(tmp);
				psi.ArgumentList.Add(cache);
				using Process? p = Process.Start(psi);
				if (p == null)
				{
					return null;
				}
				Task<string> so = p.StandardOutput.ReadToEndAsync();
				string err = p.StandardError.ReadToEnd();
				if (!p.WaitForExit(120000) || p.ExitCode != 0 || !File.Exists(cache))
				{
					Log.Warn($"Prop collision: prop_col_dump.py failed for '{part}': {(err.Trim().Split('\n').LastOrDefault() ?? "").Trim()}");
					return null;
				}
				Log.Info("Prop collision: " + so.Result.Trim());
			}
			catch (Exception ex)
			{
				Log.Warn($"Prop collision: python failed for '{part}': {ex.Message}");
				return null;
			}
			finally
			{
				try
				{
					File.Delete(tmp);
				}
				catch
				{
				}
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
			int count = BitConverter.ToInt32(b, 12);
			float[] tris = new float[count * 9];
			for (int i = 0; i < count; i++)
			{
				Buffer.BlockCopy(b, 16 + i * 40, tris, i * 36, 36);
			}
			return tris;
		}
		catch (Exception ex)
		{
			Log.Warn("Prop collision: cache read failed: " + ex.Message);
			return null;
		}
	}

	private static IEnumerable<float> BoxTris(float[] lo, float[] hi)
	{
		float[][] c = new float[8][];
		for (int i = 0; i < 8; i++)
		{
			c[i] = new[] { (i & 4) != 0 ? hi[0] : lo[0], (i & 2) != 0 ? hi[1] : lo[1], (i & 1) != 0 ? hi[2] : lo[2] };
		}
		int[] f = { 0, 1, 3, 0, 3, 2, 4, 6, 7, 4, 7, 5, 0, 4, 5, 0, 5, 1, 2, 3, 7, 2, 7, 6, 0, 2, 6, 0, 6, 4, 1, 5, 7, 1, 7, 3 };
		foreach (int k in f)
		{
			foreach (float v in c[k])
			{
				yield return v;
			}
		}
	}
}
