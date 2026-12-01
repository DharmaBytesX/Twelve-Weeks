using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using TLOUSceneEditor.Core;
using TLOUSceneEditor.Editing;

namespace TLOUSceneEditor;

/// <summary>
/// T2R_EDITOR_SELFTEST=lm T2R_EDITOR_TEXPAK=&lt;level geometry pak&gt;: no window. Texture dict index, the pak's lightmap atlas (decoded from the
/// game dict), per-placement UV2, a CPU bake. Writes logs\lmtest\summary.txt, bake.png, raw layers (.bin) + decoded (.f32 / .rgba) for a reference compare.
/// </summary>
public static class LmSelfTest
{
	public static int Run(string pak)
	{
		string dir = Path.Combine(AppPaths.LogDirectory, "lmtest");
		List<string> rep = new List<string>();
		bool pass = false;
		try
		{
			Directory.CreateDirectory(dir);
			Stopwatch sw = Stopwatch.StartNew();
			TextureDictionary.GameMainDir = EditorSettings.Load().GameDirectoryMain;
			bool ok = TextureDictionary.EnsureIndex();
			rep.Add($"dict index: {TextureDictionary.Count} textures, {sw.Elapsed.TotalSeconds:0.0} s, ok {ok}");
			sw.Restart();
			LevelLightmap? lm = LevelLightmap.Load(pak);
			rep.Add($"lightmap: {(lm == null ? "none" : lm.Status)}, {sw.Elapsed.TotalSeconds:0.0} s, layers {string.Join(" ", lm?.LayerHashes.Select(k => $"{k.Key}={k.Value:X16}") ?? Array.Empty<string>())}");
			if (lm == null || !lm.Ready)
			{
				throw new Exception("lightmap not ready");
			}
			foreach (string layer in new[] { "basis1_lightColor", "basis1_lightDir" })
			{
				byte[]? raw = LevelLightmap.RawLayer(lm.LayerHashes[layer], out TextureDictionary.Entry? e);
				if (raw != null && e != null)
				{
					File.WriteAllBytes(Path.Combine(dir, $"{layer}_{e.Format}_{e.Width}x{e.Height}.bin"), raw);
				}
			}
			byte[] f32 = new byte[lm.LightColor!.Length * 4];
			Buffer.BlockCopy(lm.LightColor, 0, f32, 0, f32.Length);
			File.WriteAllBytes(Path.Combine(dir, "lightColor.f32"), f32);
			File.WriteAllBytes(Path.Combine(dir, "lightDir.rgba"), lm.LightDir!);
			sw.Restart();
			PackageContent? pc = PackageReader.ParsePackage(File.ReadAllBytes(pak));
			List<LightmapBaker.Item> items = new List<LightmapBaker.Item>();
			int groups = 0, withRec = 0, charted = 0, meshMiss = 0;
			foreach (MeshGroupData g in pc?.MeshGroups ?? new List<MeshGroupData>())
			{
				groups++;
				if (g.PlacementOffset <= 0) continue;
				withRec++;
				Dictionary<long, System.Numerics.Vector2[]> uv = lm.PlacementUv2(g.PlacementOffset);
				if (uv.Count == 0) continue;
				charted++;
				foreach (KeyValuePair<long, System.Numerics.Vector2[]> kv in uv)
				{
					MeshData? m = g.Meshes.FirstOrDefault(x => x.FileOffset == kv.Key);
					if (m == null || m.Vertices.Count != kv.Value.Length)
					{
						meshMiss++;
						continue;
					}
					items.Add(new LightmapBaker.Item(g.Transform, m, kv.Value));
				}
			}
			rep.Add($"placements: {groups} group(s), {withRec} with a record, {charted} charted, draw items baked {items.Count}, unmatched {meshMiss}, {sw.Elapsed.TotalSeconds:0.0} s");
			sw.Restart();
			LightmapBaker.Result? r = LightmapBaker.Bake(lm, items);
			rep.Add($"bake: {r?.Summary}, {sw.Elapsed.TotalSeconds:0.0} s");
			if (r != null && r.Rgba.Length > 0)
			{
				byte[] bgra = new byte[r.Rgba.Length];
				for (int i = 0; i < bgra.Length; i += 4)
				{
					bgra[i] = r.Rgba[i + 2]; bgra[i + 1] = r.Rgba[i + 1]; bgra[i + 2] = r.Rgba[i]; bgra[i + 3] = 255;
				}
				BitmapSource bs = BitmapSource.Create(r.Width, r.Height, 96, 96, PixelFormats.Bgra32, null, bgra, r.Width * 4);
				using FileStream fs = File.Create(Path.Combine(dir, "bake.png"));
				PngBitmapEncoder enc = new PngBitmapEncoder();
				enc.Frames.Add(BitmapFrame.Create(bs));
				enc.Save(fs);
				pass = r.Texels > 0;
			}
		}
		catch (Exception ex)
		{
			rep.Add("exception: " + ex);
		}
		rep.Insert(0, pass ? "PASS" : "FAIL");
		File.WriteAllLines(Path.Combine(dir, "summary.txt"), rep);
		return pass ? 0 : 1;
	}
}
