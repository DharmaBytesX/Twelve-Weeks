using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using Newtonsoft.Json.Linq;
using TLOUSceneEditor.Core;
using TLOUSceneEditor.Editing;
using TLOUSceneEditor.Unity;

namespace TLOUSceneEditor;

/// <summary>
/// DCC bridge check, no window, no GPU: T2R_EDITOR_SELFTEST=dcc T2R_EDITOR_TEXPAK=&lt;level geometry pak&gt; [T2R_DCC_TEXCAP=2048] [T2R_DCC_NOCOL=1].
/// 1. reads the level like a map import, exports it whole to logs\dcctest\level.glb (full-size textures from the game dicts, collision, 4 markers)
/// and an area around its centre to logs\dcctest\area.gltf (+ .bin + PNG folder), then reads both back and compares counts, positions and the origin;
/// 2. writes a hand-made blockout (logs\dcctest\blockout.glb: rotated _col box, _cover crate, _climb ledge, game art, marker empties, a DCC copy suffix,
/// a group named *_col) and imports it: roles, box fit, edges, marker plan and the map spec fragment (blockout-spec.json).
/// Result: logs\dcctest\summary.txt, first line PASS / FAIL.
/// </summary>
public static class DccSelfTest
{
	public static int Run(string pak)
	{
		string dir = Path.Combine(AppPaths.LogDirectory, "dcctest");
		List<string> rep = new List<string>();
		List<string> fails = new List<string>();
		void Check(bool ok, string what)
		{
			rep.Add((ok ? "  ok   " : "  FAIL ") + what);
			if (!ok) fails.Add(what);
		}
		try
		{
			Directory.CreateDirectory(dir);
			string stem = Path.GetFileNameWithoutExtension(pak);
			rep.Add("pak " + pak);
			PackageContent? pc = PackageReader.ParsePackage(File.ReadAllBytes(pak));
			List<DccExportItem> items = (pc?.MeshGroups ?? new List<MeshGroupData>())
				.Where(g => !MapKit.IsProxyGeometry(g.Name, g.AssetPath))
				.Select(g => new DccExportItem { Name = g.Name, Level = stem, Meshes = g.Meshes, World = g.Transform })
				.ToList();
			rep.Add($"level items {items.Count}, triangles {items.Sum(i => i.Meshes.Sum(m => (long)m.Indices.Count / 3)):N0}");

			List<(string, float[], int, bool)> col = new List<(string, float[], int, bool)>();
			if (Environment.GetEnvironmentVariable("T2R_DCC_NOCOL") != "1")
			{
				try
				{
					var t = CollisionCache.LoadAsync(stem, pak);
					if (t.Wait(TimeSpan.FromMinutes(4)) && t.Result.HasValue)
					{
						col.Add((stem, t.Result.Value.Tris, t.Result.Value.Count, false));
						if (CollisionCache.OtherOf(stem) is var oth && oth.HasValue)
						{
							col.Add((stem, oth.Value.Tris, oth.Value.Count, true));
						}
					}
				}
				catch (Exception ex)
				{
					rep.Add("collision load: " + ex.Message);
				}
			}
			rep.Add($"collision sets {col.Count}, triangles {col.Sum(c => (long)c.Item3):N0}");

			// level centre + 4 markers on it (a box, a respawn, an intro of each team)
			var bounds = items.Select(DccExport.WorldBounds).Where(b => b.Min.X <= b.Max.X).ToList();
			Vector3 mn = bounds.Select(b => b.Min).Aggregate(Vector3.Min), mx = bounds.Select(b => b.Max).Aggregate(Vector3.Max);
			Vector3 ctr = (mn + mx) * 0.5f;
			List<Spawner> sp = new List<Spawner>();
			foreach (var (pi, off) in new[] { (MapKit.PaletteItem.SupplyBox, new Vector3(0, 0, 0)), (MapKit.PaletteItem.Respawn, new Vector3(3, 0, 0)), (MapKit.PaletteItem.IntroTeam0, new Vector3(0, 0, 3)), (MapKit.PaletteItem.IntroTeam1, new Vector3(-3, 0, 0)) })
			{
				sp.AddRange(MapKit.Create(pi, sp, ctr + off, 0.5f));
			}

			int cap = int.TryParse(Environment.GetEnvironmentVariable("T2R_DCC_TEXCAP"), out int c0) ? c0 : 2048;
			string gameMain = EditorSettings.Load().GameDirectoryMain;
			DccExportOptions o = new DccExportOptions { TexCap = cap, MapKey = "selftest", GameMainDir = gameMain, EditorBuild = Path.GetFileName(AppPaths.BaseDirectory) };
			string glb = Path.Combine(dir, "level.glb");
			DccExportReport er = DccExport.Export(glb, items, col, sp, o);
			rep.Add("export level.glb: " + er + $", {new FileInfo(glb).Length >> 20} MB");
			rep.AddRange(er.Notes.Select(n => "  note: " + n));
			Check(er.Items > 0 && er.Triangles > 0, "level export has items and triangles");
			Check(er.Markers == sp.Count, $"markers exported {er.Markers}/{sp.Count}");
			Check(er.Textures > 0, $"textures written ({er.Textures}, {er.FullTextures} full-size)");
			Check(col.Count == 0 || er.CollisionTris > 0, "collision exported when loaded");

			DccImportResult back = DccImport.Read(glb);
			rep.Add("read back level.glb: " + back);
			Check(Vector3.Distance(back.Origin, er.Origin) < 0.001f && back.OriginFrom == "T2R_ORIGIN", $"origin recovered from T2R_ORIGIN ({back.Origin} vs {er.Origin})");
			Check(back.Of(DccNames.Role.Render).Count() == er.Items, $"render parts {back.Of(DccNames.Role.Render).Count()} == items {er.Items}");
			Check(back.Markers.Count == sp.Count, "markers read back");
			Check(back.Parts.Count(p => p.Role == DccNames.Role.Collision) > 0 == (er.CollisionTris > 0), "collision nodes read back as collision");
			// positions: the first item's first vertex, world space, both ways
			DccExportItem it0 = items.First(i => i.Meshes.Any(m => m.Vertices.Count > 0 && m.Indices.Count >= 3));
			DccImportResult.Part? p0 = back.Parts.FirstOrDefault(p => p.Name == it0.Name);
			if (p0 != null)
			{
				Vector3 a = Vector3.Transform(it0.Meshes.First(m => m.Vertices.Count > 0 && m.Indices.Count >= 3).Vertices[0], it0.World);
				float dmin = p0.Verts.Min(v => Vector3.Distance(v, a));
				Check(dmin < 0.002f, $"item '{it0.Name}' vertex back in world space (closest {dmin * 1000:0.###} mm)");
			}
			else
			{
				Check(false, "first item found by name in the read-back file");
			}
			foreach (DccImportResult.Marker m in back.Markers)
			{
				Spawner? s = sp.FirstOrDefault(x => x.SpawnerName == m.SpawnerName);
				Check(s != null && Vector3.Distance(s.Position, m.Pos) < 0.001f && MathF.Abs(Quaternion.Dot(s.EffectiveRotationQuaternion, m.Rot)) > 0.99999f, $"marker {m.NodeName} pose");
			}
			DccImport.MarkerPlan same = DccImport.PlanMarkers(back, sp);
			Check(same.Moves.Count == 0 && same.Adds.Count == 0, "unchanged markers plan nothing: " + same);

			// area export as .gltf + PNG files
			string gltf = Path.Combine(dir, "area.gltf");
			DccExportOptions oa = new DccExportOptions { TexCap = 512, MapKey = "selftest", GameMainDir = gameMain, Area = (ctr - new Vector3(15, 30, 15), ctr + new Vector3(15, 30, 15)) };
			DccExportReport ea = DccExport.Export(gltf, items, col, sp, oa);
			rep.Add("export area.gltf (30 m box, tex 512): " + ea);
			Check(ea.Items > 0 && ea.Items < er.Items, $"area export keeps part of the level ({ea.Items} of {er.Items})");
			DccImportResult ba = DccImport.Read(gltf);
			Check(ba.Of(DccNames.Role.Render).Count() == ea.Items, "area .gltf reads back (external .bin + PNG uris)");
			Check(Directory.Exists(Path.Combine(dir, "area_textures")) && Directory.GetFiles(Path.Combine(dir, "area_textures"), "*.png").Length == ea.Textures, "area PNG files written");

			// blockout made like a DCC app would write it
			string bo = Path.Combine(dir, "blockout.glb");
			MakeBlockout(bo, er.Origin, sp[0].SpawnerName);
			DccImportResult bi = DccImport.Read(bo);
			rep.Add("import blockout.glb: " + bi);
			DccImportResult.Part? wall = bi.Parts.FirstOrDefault(p => p.Name == "wall_A_col");
			Check(wall?.Box != null && MathF.Abs(wall.Box.Value.YawDeg - 30f) < 0.1f && Vector3.Distance(wall.Box.Value.Size, new Vector3(4f, 3f, 0.3f)) < 0.01f, $"rotated _col box fitted: {wall?.Box}");
			Check(bi.Parts.Any(p => p.Name == "pillar" && p.Role == DccNames.Role.Collision), "mesh inside a group named *_col is collision");
			Check(bi.Parts.Any(p => p.Name == "ramp_col" && p.Role == DccNames.Role.Collision && p.Box == null), "non-box _col mesh is not a box");
			Check(bi.Edges.Count(e => e.Kind == "cover") == 1 && bi.Edges.First(e => e.Kind == "cover").Pts.Count == 4 && MathF.Abs(bi.Edges.First(e => e.Kind == "cover").Height - 0.9f) < 0.01f, "cover crate gives one 4-point outline, height 0.9");
			Check(bi.Edges.Count(e => e.Kind == "climb") == 1, "climb ledge gives one outline");
			Check(bi.Parts.Any(p => p.Role == DccNames.Role.Art && p.Art == "jersey-barrier-concrete-b"), "art_ node -> game art (copy suffix removed)");
			DccImport.MarkerPlan mp = DccImport.PlanMarkers(bi, sp);
			rep.Add("  marker plan: " + mp + (mp.Skipped.Count > 0 ? " [" + string.Join("; ", mp.Skipped) + "]" : ""));
			Check(mp.Moves.Count == 1 && mp.Adds.Count == 2, "markers: moved box, copy of the box + new respawn added");
			Check(mp.Adds.Any(a => MapKit.Classify(a) == SpotKind.Respawn) && mp.Adds.Any(a => MapKit.Classify(a) == SpotKind.Box), "new spawners have the right kinds");
			// live link re-import: apply the plan, import again with its bindings -> nothing new, nothing moved
			List<Spawner> after = sp.Select(x => x.Clone()).ToList();
			foreach (var mv in mp.Moves)
			{
				Spawner t = after.First(x => x.SpawnerName == mv.Target.SpawnerName);
				t.Position = mv.Pos; t.SourceRotationQuaternion = mv.Rot; t.Scale = mv.Scale;
			}
			after.AddRange(mp.Adds);
			DccImport.MarkerPlan again = DccImport.PlanMarkers(bi, after, mp.Bindings);
			Check(again.Moves.Count == 0 && again.Adds.Count == 0, "re-import with bindings changes nothing: " + again);
			DccImport.MarkerPlan noBind = DccImport.PlanMarkers(bi, after);
			rep.Add("  (re-import without bindings would be: " + noBind + ")");
			// FBX both ways (bundled assimp)
			string fbx = Path.Combine(dir, "blockout.fbx");
			DccFbx.GlbToFbx(bo, fbx);
			Check(MathF.Abs((DccFbx.UnitScaleFactor(fbx) ?? -1f) - 1f) < 1e-4f, "FBX UnitScaleFactor 1 (cm)");
			DccImportResult bf = DccImport.ReadAny(fbx);
			rep.Add("import blockout.fbx: " + bf + " " + string.Join(" ", bf.Notes));
			DccImportResult.Part? wf = bf.Parts.FirstOrDefault(p => DccNames.Clean(p.Name) == "wall_A_col");
			Check(wf?.Box != null && MathF.Abs(wf.Box.Value.YawDeg - 30f) < 0.1f && Vector3.Distance(wf.Box.Value.Size, new Vector3(4f, 3f, 0.3f)) < 0.01f && Vector3.Distance(wf.Box.Value.Center, wall!.Box!.Value.Center) < 0.01f, $"FBX round trip keeps the wall box ({wf?.Box})");
			Check(bf.Markers.Count == 3 && bf.Edges.Count == 2, "FBX round trip keeps markers and edges");
			string lvfbx = Path.Combine(dir, "area.fbx");
			DccExportReport ef = DccExport.ExportAny(lvfbx, items, col, sp, oa);
			rep.Add("export area.fbx: " + ef + $", {new FileInfo(lvfbx).Length >> 10} KB");
			Check(File.Exists(lvfbx) && new FileInfo(lvfbx).Length > 10000, "area FBX written");
			JObject spec = DccImport.BuildSpec(bi, "selftest", _ => stem);
			File.WriteAllText(Path.Combine(dir, "blockout-spec.json"), spec.ToString());
			Check(((JArray)spec["edits"]!).Count == 1 && ((JArray)spec["edits"]![0]!["boxes"]!).Count == 2, "spec: one 'add' edit with the 2 box colliders (wall, pillar)");
			Check(((JArray)spec["props"]!).Count == 1, "spec: one game art prop");
			Vector3 wantWall = new Vector3(10, 1.5f, 5) + er.Origin;
			Check(wall?.Box != null && Vector3.Distance(wall.Box.Value.Center, wantWall) < 0.01f, $"origin added back to imported geometry ({wall?.Box?.Center} vs {wantWall})");
		}
		catch (Exception ex)
		{
			fails.Add("exception");
			rep.Add("exception: " + ex);
		}
		rep.Insert(0, fails.Count == 0 ? "PASS" : $"FAIL ({fails.Count}): " + string.Join(" | ", fails));
		File.WriteAllLines(Path.Combine(dir, "summary.txt"), rep);
		return fails.Count == 0 ? 0 : 1;
	}

	/// <summary>T2R_EDITOR_SELFTEST=dccimport T2R_DCC_FILE=a.glb;b.fbx: imports each file (no window) and lists roles, boxes, edges, markers, origin
	/// into logs\dccimport\summary.txt (DCC app output check: Blender / Max / C4D files).</summary>
	public static int RunImport(string files)
	{
		string dir = Path.Combine(AppPaths.LogDirectory, "dccimport");
		Directory.CreateDirectory(dir);
		List<string> rep = new List<string>();
		int bad = 0;
		foreach (string f in files.Split(';', StringSplitOptions.RemoveEmptyEntries))
		{
			try
			{
				DccImportResult r = DccImport.ReadAny(f);
				rep.Add($"{f}: {r}");
				rep.AddRange(r.Notes.Select(n => "  note " + n));
				foreach (DccImportResult.Part p in r.Parts.Where(p => p.Role != DccNames.Role.Render || p.Box.HasValue).Take(40))
				{
					rep.Add($"  {p.Role,-9} {p.Name,-32} min {p.Min.X:0.###} {p.Min.Y:0.###} {p.Min.Z:0.###} max {p.Max.X:0.###} {p.Max.Y:0.###} {p.Max.Z:0.###}" + (p.Box.HasValue ? $" BOX c {p.Box.Value.Center.X:0.###} {p.Box.Value.Center.Y:0.###} {p.Box.Value.Center.Z:0.###} s {p.Box.Value.Size.X:0.###} {p.Box.Value.Size.Y:0.###} {p.Box.Value.Size.Z:0.###} yaw {p.Box.Value.YawDeg}" : "") + (p.Art.Length > 0 ? " art " + p.Art : ""));
				}
				foreach (DccImportResult.Marker m in r.Markers)
				{
					Vector3 fwd = Vector3.Transform(Vector3.UnitZ, m.Rot);
					rep.Add($"  marker {m.NodeName} kind {m.Token} pos {m.Pos.X:0.###} {m.Pos.Y:0.###} {m.Pos.Z:0.###} facing {fwd.X:0.##} {fwd.Y:0.##} {fwd.Z:0.##}");
				}
				rep.Add($"  edges {r.Edges.Count}: " + string.Join(", ", r.Edges.Take(8).Select(e => $"{e.Kind} {e.Pts.Count}pt h{e.Height:0.##}")));
			}
			catch (Exception ex)
			{
				bad++;
				rep.Add($"{f}: FAIL {ex.Message}");
			}
		}
		rep.Insert(0, bad == 0 ? "DONE" : $"FAIL {bad}");
		File.WriteAllLines(Path.Combine(dir, "summary.txt"), rep);
		return bad == 0 ? 0 : 1;
	}

	private static GltfDoc.Prim BoxPrim(Vector3 size, Vector3 center = default)
	{
		Vector3 h = size / 2;
		List<float> p = new List<float>();
		List<int> idx = new List<int>();
		// 6 faces, 4 own vertices each (split normals, as DCC exports write them)
		(Vector3 N, Vector3 U, Vector3 V)[] faces =
		{
			(Vector3.UnitX, Vector3.UnitY, Vector3.UnitZ), (-Vector3.UnitX, Vector3.UnitZ, Vector3.UnitY),
			(Vector3.UnitY, Vector3.UnitZ, Vector3.UnitX), (-Vector3.UnitY, Vector3.UnitX, Vector3.UnitZ),
			(Vector3.UnitZ, Vector3.UnitX, Vector3.UnitY), (-Vector3.UnitZ, Vector3.UnitY, Vector3.UnitX),
		};
		foreach (var (n, u, v) in faces)
		{
			int b = p.Count / 3;
			foreach (var (su, sv) in new[] { (-1, -1), (1, -1), (1, 1), (-1, 1) })
			{
				Vector3 q = center + (n + u * su + v * sv) * h;
				p.Add(q.X); p.Add(q.Y); p.Add(q.Z);
			}
			idx.AddRange(new[] { b, b + 1, b + 2, b, b + 2, b + 3 });
		}
		return new GltfDoc.Prim { Pos = p.ToArray(), Idx = idx.ToArray() };
	}

	private static void MakeBlockout(string path, Vector3 origin, string boxSpawner)
	{
		GltfDoc d = new GltfDoc { Generator = "DccSelfTest blockout" };
		int Mesh(string name, GltfDoc.Prim p)
		{
			d.Meshes.Add(new GltfDoc.Mesh { Name = name, Prims = { p } });
			return d.Meshes.Count - 1;
		}
		d.AddNode(new GltfDoc.Node { Name = DccNames.OriginNode, T = -origin });
		d.AddNode(new GltfDoc.Node { Name = "wall_A_col", T = new Vector3(10, 1.5f, 5), R = Quaternion.CreateFromAxisAngle(Vector3.UnitY, 30f * MathF.PI / 180f), Mesh = Mesh("wall", BoxPrim(new Vector3(4, 3, 0.3f))) });
		int grp = d.AddNode(new GltfDoc.Node { Name = "pillars_col" });
		d.AddNode(new GltfDoc.Node { Name = "pillar", T = new Vector3(-4, 1.25f, 2), Mesh = Mesh("pillar", BoxPrim(new Vector3(0.5f, 2.5f, 0.5f))) }, grp);
		GltfDoc.Prim ramp = new GltfDoc.Prim { Pos = new float[] { 0, 0, 0, 2, 0, 0, 2, 1, 3, 0, 1, 3 }, Idx = new[] { 0, 1, 2, 0, 2, 3 } };
		d.AddNode(new GltfDoc.Node { Name = "ramp_col", T = new Vector3(0, 0, -6), Mesh = Mesh("ramp", ramp) });
		d.AddNode(new GltfDoc.Node { Name = "crate_cover", T = new Vector3(3, 0.45f, 0), Mesh = Mesh("crate", BoxPrim(new Vector3(1.2f, 0.9f, 1.2f))) });
		d.AddNode(new GltfDoc.Node { Name = "ledge_climb", T = new Vector3(-8, 1.0f, 0), Mesh = Mesh("ledge", BoxPrim(new Vector3(3f, 2.0f, 1f))) });
		d.AddNode(new GltfDoc.Node { Name = "art_jersey-barrier-concrete-b.001", T = new Vector3(6, 0, -3), R = Quaternion.CreateFromAxisAngle(Vector3.UnitY, 1f) });
		d.AddNode(new GltfDoc.Node { Name = "blockout_floor", T = new Vector3(0, -0.05f, 0), Mesh = Mesh("floor", BoxPrim(new Vector3(30, 0.1f, 30))) });
		int mk = d.AddNode(new GltfDoc.Node { Name = DccNames.MarkersRoot });
		d.AddNode(new GltfDoc.Node { Name = "T2R_box_" + boxSpawner, T = new Vector3(1, 0, 1) }, mk);
		d.AddNode(new GltfDoc.Node { Name = "T2R_box_" + boxSpawner + ".001", T = new Vector3(2, 0, 1), Extras = new JObject { ["t2r_spawner"] = new JObject { ["name"] = boxSpawner } } }, mk);
		d.AddNode(new GltfDoc.Node { Name = "T2R_respawn_7", T = new Vector3(-2, 0, 4), R = Quaternion.CreateFromAxisAngle(Vector3.UnitY, 2f) }, mk);
		d.Save(path);
	}
}
