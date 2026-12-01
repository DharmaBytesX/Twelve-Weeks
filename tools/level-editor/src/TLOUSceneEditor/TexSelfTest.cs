using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using TLOUSceneEditor.Core;

namespace TLOUSceneEditor;

/// <summary>
/// T2R_EDITOR_SELFTEST=tex T2R_EDITOR_TEXPAK=&lt;level geometry pak&gt;: no window. Reads the pak like a map import (UV0, materials, texture stubs),
/// writes logs\textest\summary.txt and, per texture format, a few decoded top mips (&lt;hash&gt;_&lt;fmt&gt;_&lt;w&gt;x&lt;h&gt;.rgba + .bin payload) for comparison with a reference decoder.
/// </summary>
public static class TexSelfTest
{
	public static int Run(string pak)
	{
		string dir = Path.Combine(AppPaths.LogDirectory, "textest");
		List<string> rep = new List<string>();
		try
		{
			Directory.CreateDirectory(dir);
			PackageContent? pc = PackageReader.ParsePackage(File.ReadAllBytes(pak));
			List<MeshData> meshes = pc?.MeshGroups?.SelectMany(g => g.Meshes).Distinct().ToList() ?? new List<MeshData>();
			int withUv = meshes.Count(m => m.UVs != null);
			List<MapMaterial> mats = meshes.Where(m => m.Material != null).Select(m => m.Material!).Distinct().ToList();
			List<MapTexture> texs = mats.Where(m => m.Albedo != null).Select(m => m.Albedo!).Distinct().ToList();
			rep.Add($"pak {pak}");
			rep.Add($"reader: textures {PackageReader.DebugTextures}, slots {PackageReader.DebugSlots}, hits {PackageReader.DebugSlotHits}, misses {PackageReader.DebugSlotMisses} first miss {PackageReader.DebugFirstMiss}");
			rep.Add($"groups {pc?.MeshGroups?.Count ?? 0}, submeshes {meshes.Count}, with UV0 {withUv}, with material {meshes.Count(m => m.Material != null)}");
			rep.Add($"materials {mats.Count}, with albedo texture {mats.Count(m => m.Albedo != null)}, alpha-tested {mats.Count(m => m.AlphaTested)}, albedo textures {texs.Count}");
			foreach (IGrouping<int, MapTexture> g in texs.GroupBy(t => t.Format).OrderBy(g => g.Key))
			{
				int ok = g.Count(t => t.Rgba() != null);
				rep.Add($"  fmt {g.Key}: {g.Count()} texture(s), decoded {ok}, sizes {string.Join(" ", g.Select(t => $"{t.Width}x{t.Height}").Distinct().Take(4))}");
				foreach (MapTexture t in g.Where(t => t.Rgba() != null).Take(3))
				{
					string b = Path.Combine(dir, $"{t.Hash:x16}_{t.Format}_{t.Width}x{t.Height}");
					File.WriteAllBytes(b + ".rgba", t.Rgba()!);
					File.WriteAllBytes(b + ".bin", t.Data);
				}
			}
			foreach (MapMaterial m in mats.Take(12))
			{
				rep.Add($"  mat '{m.Name}' albedo {(m.Albedo != null ? m.Albedo.Path + " fmt " + m.Albedo.Format : "-")} base {m.BaseColor.X:0.00},{m.BaseColor.Y:0.00},{m.BaseColor.Z:0.00}");
			}
			MeshData? uvm = meshes.FirstOrDefault(m => m.UVs != null && m.UVs.Count > 3);
			if (uvm != null)
			{
				rep.Add($"  uv sample '{uvm.Name}': " + string.Join(" ", uvm.UVs!.Take(4).Select(v => $"({v.X:0.###},{v.Y:0.###})")));
			}
			rep.Insert(0, texs.Count > 0 && withUv > 0 ? "PASS" : "FAIL (no textures or UVs)");
		}
		catch (Exception ex)
		{
			rep.Insert(0, "FAIL exception: " + ex);
		}
		File.WriteAllLines(Path.Combine(dir, "summary.txt"), rep);
		return rep[0] == "PASS" ? 0 : 1;
	}
}
