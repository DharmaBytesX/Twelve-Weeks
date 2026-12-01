using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text;
using Egodystonic.TinyFFR.Assets.Meshes;
using TLOUSceneEditor.Core;
using TLOUSceneEditor.Editing;
using TLOUSceneEditor.Viewport;

namespace TLOUSceneEditor;

/// <summary>
/// Headless import check: <c>TLOUSceneEditor.exe --selftest-import a.pak [b.pak ...]</c>.
/// Parses each package and runs the device-free half of the mesh build (validation, merge, chunking) exactly as the viewport
/// does, without creating any window, GPU device or renderer. Reports counts, the largest single GPU upload and peak memory.
/// The report is printed to the console (when attached) and always written to logs\selftest-import.txt next to the exe.
/// </summary>
public static class ImportSelfTest
{
	public static int Run(string[] paks)
	{
		StringBuilder report = new StringBuilder();
		void Say(string line)
		{
			report.AppendLine(line);
			try { Console.WriteLine(line); } catch { }
		}

		int warnLines = 0;
		int errorLines = 0;
		Action<string, bool> counter = (string _, bool isError) => { if (isError) errorLines++; else warnLines++; };
		Log.StatusChanged += counter;
		int exit = 0;
		EditorSettings settings = new EditorSettings();
		if (paks.Length == 0)
		{
			Say("usage: TLOUSceneEditor.exe --selftest-import <a.pak> [b.pak ...]");
			exit = 2;
		}
		foreach (string pak in paks)
		{
			try
			{
				if (!File.Exists(pak))
				{
					Say($"[{pak}] MISSING");
					exit = 1;
					continue;
				}
				warnLines = 0;
				errorLines = 0;
				GC.Collect();
				long baseManaged = GC.GetTotalMemory(forceFullCollection: true);
				Stopwatch sw = Stopwatch.StartNew();
				byte[] data = File.ReadAllBytes(pak);
				PackageContent? content = PackageReader.ParsePackage(data);
				long parseMs = sw.ElapsedMilliseconds;
				Say($"=== {Path.GetFileName(pak)} ({data.Length / 1024} KiB) parsed in {parseMs} ms");
				if (content == null)
				{
					Say("  NOT A SUPPORTED PACKAGE");
					exit = 1;
					continue;
				}
				Say($"  spawners={content.Spawners?.Count ?? 0} navMeshes={content.NavMeshes?.Count ?? 0} regions={content.RegionTree?.Regions.Count ?? 0} climbEdges={content.FeatureDb?.Edges.Count ?? 0} levelInfo={(content.LevelInfo != null)}");
				if (content.MeshGroups != null)
				{
					List<MeshGroupData> groups = content.MeshGroups;
					HashSet<List<MeshData>> uniqueLists = new HashSet<List<MeshData>>(ReferenceEqualityComparer.Instance);
					long instTris = 0;
					foreach (MeshGroupData g in groups)
					{
						uniqueLists.Add(g.Meshes);
						foreach (MeshData m in g.Meshes) instTris += m.Indices.Count / 3;
					}
					Say($"  geometry: {groups.Count} group instance(s), {uniqueLists.Count} unique mesh list(s), {instTris} instanced triangles (cap {VramInfo.AdaptiveTriangleCap(settings.MaxMapTriangles)}), actor={content.GeometryIsActor}");
					long chunks = 0, verts = 0, tris = 0, maxUploadBytes = 0;
					MeshBuilding.ValidationReport vr = default(MeshBuilding.ValidationReport);
					int vertexSize = Unsafe.SizeOf<MeshVertex>();
					int triSize = Unsafe.SizeOf<VertexTriangle>();
					foreach (List<MeshData> list in uniqueLists)
					{
						MeshBuilding.BuildMergedMeshChunks(null, list, "selftest", settings.MaxMeshChunkVertices, (MeshVertex[] v, VertexTriangle[] t) =>
						{
							chunks++;
							verts += v.Length;
							tris += t.Length;
							long bytes = (long)v.Length * vertexSize + (long)t.Length * triSize;
							if (bytes > maxUploadBytes) maxUploadBytes = bytes;
						});
					}
					Say($"  mesh build (headless): {chunks} chunk(s), {verts} vertices, {tris} triangles, largest single upload {maxUploadBytes / 1024} KiB (safe-mode transfer limit {32 * 1024} KiB)");
					if (maxUploadBytes > 32L * 1024 * 1024)
					{
						Say("  FAIL: a single upload exceeds the 32 MiB transfer limit");
						exit = 1;
					}
				}
				else
				{
					Say("  geometry: none in this package (ingame level paks carry spawners / nav / regions / climb edges; level geometry comes from the matching geometry pak)");
				}
				long managed = GC.GetTotalMemory(forceFullCollection: false);
				Process proc = Process.GetCurrentProcess();
				Say($"  memory: managed now {managed / (1024 * 1024)} MiB (delta {(managed - baseManaged) / (1024 * 1024)} MiB), peak working set {proc.PeakWorkingSet64 / (1024 * 1024)} MiB, peak private {proc.PeakPagedMemorySize64 / (1024 * 1024)} MiB, total {sw.ElapsedMilliseconds} ms");
				Say($"  log lines during import: {warnLines} info/warning line(s), {errorLines} error(s)");
				if (errorLines > 0) exit = 1;
				if (proc.PeakWorkingSet64 > 3L * 1024 * 1024 * 1024)
				{
					Say("  FAIL: peak working set above 3 GiB");
					exit = 1;
				}
			}
			catch (Exception ex)
			{
				Say($"[{pak}] EXCEPTION {ex.GetType().Name}: {ex.Message}");
				exit = 1;
			}
		}
		Log.StatusChanged -= counter;
		Say(exit == 0 ? "SELFTEST-IMPORT PASS" : "SELFTEST-IMPORT FAIL");
		try
		{
			string dir = Path.Combine(AppContext.BaseDirectory, "logs");
			Directory.CreateDirectory(dir);
			File.WriteAllText(Path.Combine(dir, "selftest-import.txt"), report.ToString());
		}
		catch
		{
		}
		return exit;
	}
}
