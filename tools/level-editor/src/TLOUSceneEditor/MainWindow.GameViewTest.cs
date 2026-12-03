using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Windows.Threading;
using Egodystonic.TinyFFR;
using TLOUSceneEditor.Core;
using TLOUSceneEditor.Viewport;

namespace TLOUSceneEditor;

/// <summary>
/// Test hook: T2R_EDITOR_SELFTEST=gameview with T2R_EDITOR_QUIET=1 and T2R_EDITOR_OPENMAP; T2R_EDITOR_GVCAM = "ex,ey,ez,lx,ly,lz".
/// Turns the Game draw mode on, moves and hides one object, turns it off. "gameview test: shot NAME" log lines mark the moments to capture.
/// </summary>
public partial class MainWindow
{
	private bool MaybeRunGameViewTest()
	{
		if (Environment.GetEnvironmentVariable("T2R_EDITOR_SELFTEST") != "gameview" || _viewport == null)
		{
			return false;
		}
		float[] c = (Environment.GetEnvironmentVariable("T2R_EDITOR_GVCAM") ?? "0,5,0,1,5,1").Split(',').Select(s => float.Parse(s, CultureInfo.InvariantCulture)).ToArray();
		Vector3 eye = new Vector3(c[0], c[1], c[2]), look = new Vector3(c[3], c[4], c[5]);
		List<string> rep = new List<string>();
		int fails = 0, step = 0, wait = 0;
		bool started = false;
		MapItem? item = null;
		Matrix4x4 was = default;
		(int, int, int) before = default;
		List<Spawner> placed = new List<Spawner>();
		void Check(bool ok, string what)
		{
			rep.Add((ok ? "ok   " : "FAIL ") + what);
			fails += ok ? 0 : 1;
		}
		void End()
		{
			rep.Insert(0, fails == 0 ? "PASS" : $"FAIL {fails}");
			File.WriteAllLines(Path.Combine(AppPaths.LogDirectory, "selftest-gameview.txt"), rep);
			Log.Info("gameview test: done " + rep[0]);
			Environment.Exit(fails == 0 ? 0 : 1);
		}
		DispatcherTimer t = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
		t.Tick += (_, _) =>
		{
			try
			{
				GameView? g = _viewport!.GameViewInstance;
					_viewport.CameraController.PlaceAt(new Location(eye.X, eye.Y, eye.Z), look - eye);
				switch (step)
				{
				case 0:
					Log.Info("gameview test: shot normal");
					step++;
					break;
				case 1:
					ToggleGameView();
					Check(_viewport.GameViewOn, "the game view starts");
					step++;
					break;
				case 2:
					if (g == null || g.Failed || ++wait > 60)
					{
						Check(false, "ready: " + g?.Status);
						End();
					}
					else if (g.Ready)
					{
						step++;
					}
					break;
				case 3:
					Check(g!.Drawn > 100, $"pieces drawn: {g.Drawn}, {g.FrameMs:F1} ms per frame");
					Log.Info("gameview test: shot game");
					item = _viewport.MapItems.Where(i => i.PlacementOffset > 0 && Vector3.Dot(Vector3.Normalize(i.Center - eye), Vector3.Normalize(look - eye)) > 0.93f && (i.Center - eye).Length() is > 4f and < 25f && i.Size.Y > 0.6f && i.Size.Length() is > 1f and < 5f && !i.Name.Contains("sound")).OrderBy(i => (i.Center - eye).Length()).FirstOrDefault();
					Check(item != null, "an object in view: " + item?.Name);
					step = item == null ? 7 : 4;
					break;
				case 4:
					was = item!.Transform;
					_viewport.SetMapItems(new[] { item }, item);
					_viewport.SetMapItemWorld(item, was * Matrix4x4.CreateTranslation(0f, 1.5f, 0f));
					step++;
					break;
				case 5:
					Check(g!.Matched > 0, $"moved pieces found in the game picture: {g.Matched}");
					Log.Info("gameview test: shot moved");
					step++;
					break;
				case 6:
					_viewport.SetMapItemWorld(item!, was);
					_viewport.SetMapItemHidden(item!, true);
						_viewport.SetMapItems(Array.Empty<MapItem>(), null);
						if (_document.Spawners.OrderBy(x => (x.Position - (eye + Vector3.Normalize(look - eye) * 8f)).Length()).FirstOrDefault() is { } near)
						{
							_document.SelectMany(new[] { near }, near);
						}
					Log.Info("gameview test: shot hidden");
					step++;
					break;
				case 7:
					if (item != null)
					{
						_viewport.SetMapItemHidden(item, false);
						Check(_viewport.GameViewHandle(out _, out _, out _, out _, out _), "the handle of a marker shows");
					}
					before = (g!.LiveModels, g.LiveMeshes, g.LiveLines);
					rep.Add($"     before: {before}");
					placed = PlaceOneOfEach(eye, Vector3.Normalize(look - eye));
					Check(placed.Count > 12, $"placed: {placed.Count}");
					Log.Info("gameview test: shot live0");
					wait = 0;
					step++;
					break;
				case 8:
					if (GameView.ModelsWaiting == 0 || ++wait > 24)
					{
						Check(GameView.ModelsWaiting == 0, "models read");
						step++;
					}
					break;
				case 9:
					before.Item1 = g!.LiveModels;
					Check(g.LiveModels >= 12, $"objects drawn with the game's shaders: {g.LiveModels}");
					before.Item2 = g.LiveMeshes;
					Check(g.LiveMeshes >= 10, $"markers and the rest: {g.LiveMeshes} meshes, {g.LiveLines} lines");
					foreach (Spawner q in placed)
					{
						rep.Add($"     {q.SpawnerName} = {MapKit.PreviewArt(q)}: {GameView.ModelState(MapKit.PreviewArt(q))}");
					}
					rep.Add($"     {g.FrameMs:F1} ms per frame, {g.LiveSyncMs:F2} ms to collect");
					Log.Info("gameview test: shot live1");
					step++;
					break;
				case 10:
					foreach (Spawner q in placed)
					{
						q.Position += new Vector3(0f, 1.2f, 0f);
						_document.NotifyChanged(q);
					}
					SetCollisionOverlay(true);
					step++;
					break;
				case 11:
					Check(g!.LiveMeshes > before.Item2, "the collision shows");
					rep.Add($"     moved + collision: {g!.LiveModels} / {g.LiveMeshes} / {g.LiveLines}");
					Log.Info("gameview test: shot live2");
					step++;
					break;
				case 12:
					SetCollisionOverlay(false);
					RunWithTicksSuspended(() => _document.RemoveSpawners(placed));
					if (item != null && item.Meshes.Count > 0)
					{
						_viewport.RebuildItemWithout(item, new Dictionary<MeshData, HashSet<int>>(), item.Meshes.ToDictionary(m => m, m => Enumerable.Range(0, m.Vertices.Count).ToDictionary(i => i, i => m.Vertices[i] + new Vector3(0f, 0.6f, 0f))));
					}
					step++;
					break;
				case 13:
					Check(g!.LiveModels <= before.Item1 - 12 && g.LiveMeshes <= before.Item2 - 3, $"removed objects are gone: {g.LiveModels}");
					rep.Add($"     after: {g.LiveModels} / {g.LiveMeshes} / {g.LiveLines}, edited pieces {g.Edited}");
					Log.Info("gameview test: shot live3");
					step++;
					break;
				case 14:
					PlaceImports(eye, Vector3.Normalize(look - eye), Check);
					wait = 0;
					step++;
					break;
				case 15:
					if (GameView.ModelsWaiting == 0 || ++wait > 12)
					{
						step++;
					}
					break;
				case 16:
					Check(g!.LiveLit >= 5, $"imported and re-coloured surfaces: {g.LiveLit}");
					Check(g.LivePieces == 1, $"cut-out pieces: {g.LivePieces}");
					rep.Add($"     {g.FrameMs:F1} ms per frame, {g.LiveSyncMs:F2} ms to collect");
					Log.Info("gameview test: shot lit1");
					step++;
					break;
				case 17:
					_viewport.SetDccPreview(null);
					_viewport.EndDetach();
					_viewport.ClearProjectMaterials();
					step++;
					break;
				case 18:
					Check(g!.LiveLit == 0 && g.LivePieces == 0, $"all gone again: {g.LiveLit}, {g.LivePieces}");
					Log.Info("gameview test: shot lit2");
					step++;
					break;
				case 19:
					ToggleGameView();
					Check(!_viewport.GameViewOn, "the game view stops");
					Log.Info("gameview test: shot off");
					step++;
					break;
				default:
					t.Stop();
					Check(System.Diagnostics.Process.GetProcessesByName("gameview").Length == 0, "no gameview program left running");
					End();
					break;
				}
			}
			catch (Exception ex)
			{
				t.Stop();
				rep.Add(ex.ToString());
				fails++;
				End();
			}
		};
		_viewport.MapGeometryCompleted += () =>
		{
			if (!started)
			{
				started = true;
				t.Start();
			}
		};
		return true;
	}

	/// <summary>An imported file (textured box, plain ball, a game model by name), Project materials on a level object and on a barrel, a piece cut out of a level mesh.</summary>
	private void PlaceImports(Vector3 eye, Vector3 dir, Action<bool, string> check)
	{
		Vector3 f = Vector3.Normalize(new Vector3(dir.X, 0f, dir.Z)), r = Vector3.Normalize(Vector3.Cross(f, Vector3.UnitY));
		float floor = eye.Y + float.Parse(Environment.GetEnvironmentVariable("T2R_EDITOR_GVFLOOR") ?? "-1.6", CultureInfo.InvariantCulture);
		Vector3 At(float ahead, float side) => new Vector3(eye.X, floor, eye.Z) + f * ahead + r * side;
		byte[] px = new byte[64 * 64 * 4];
		for (int i = 0; i < 64 * 64; i++)
		{
			bool on = ((i % 64) / 8 + i / 64 / 8) % 2 == 0;
			px[4 * i] = (byte)(on ? 190 : 70);
			px[4 * i + 1] = (byte)(i / 64 * 2 + 40);
			px[4 * i + 2] = (byte)(on ? 60 : 120);
			px[4 * i + 3] = 255;
		}
		GltfDoc d = new GltfDoc();
		d.Images.Add(new GltfDoc.Image { Name = "checks", Png = PngWriter.Encode(px, 64, 64) });
		d.Materials.Add(new GltfDoc.Mat { Name = "checks", Image = 0 });
		d.Materials.Add(new GltfDoc.Mat { Name = "red", BaseColor = new Vector4(0.5f, 0.03f, 0.03f, 1f) });
		GltfDoc.Prim Box(int mat)
		{
			List<float> p = new List<float>(), uv = new List<float>();
			List<int> x = new List<int>();
			for (int a = 0; a < 3; a++)
			{
				foreach (float s in new[] { -0.5f, 0.5f })
				{
					int o = p.Count / 3;
					for (int k = 0; k < 4; k++)
					{
						float[] q = new float[3];
						q[a] = s;
						q[(a + 1) % 3] = (k & 1) - 0.5f;
						q[(a + 2) % 3] = (k >> 1) - 0.5f;
						p.AddRange(new[] { q[0], q[1] + 0.5f, q[2] });
						uv.AddRange(new[] { (float)(k & 1), 1f - (k >> 1) });
					}
					x.AddRange(s > 0 ? new[] { o, o + 1, o + 2, o + 1, o + 3, o + 2 } : new[] { o, o + 2, o + 1, o + 1, o + 2, o + 3 });
				}
			}
			return new GltfDoc.Prim { Pos = p.ToArray(), Uv = uv.ToArray(), Idx = x.ToArray(), Material = mat };
		}
		foreach (int mat in new[] { 0, 1, -1 })
		{
			GltfDoc.Mesh m = new GltfDoc.Mesh { Name = "box" + mat };
			m.Prims.Add(Box(mat));
			d.Meshes.Add(m);
			d.AddNode(new GltfDoc.Node { Name = "box" + mat, Mesh = d.Meshes.Count - 1, T = At(4.5f, mat == 0 ? -1.4f : mat == 1 ? 0f : 1.4f) });
		}
		d.AddNode(new GltfDoc.Node { Name = "art_barrel-wood-hvk", T = At(4.5f, 2.6f) });
		string glb = Path.Combine(ProjectStore.Root, "gv-import.glb");
		d.Save(glb);
		DccImportResult res = Core.DccImport.Read(glb);
		check(res.Parts.Count(q => q.Subs.Any(s => s.Tex != null)) == 1, "the imported file keeps its picture: " + res);
		_viewport!.SetDccPreview(res);
		// a Project material (with a picture) on a placed barrel and on a level object in view
		ViewportHost.ProjectMaterial pm = new ViewportHost.ProjectMaterial { Id = "gvtest", Pixels = px, Width = 64, Height = 64, FlatRgb = 0x805050 };
		Spawner b = SpawnerPresets.SimpleObject(At(3.2f, 2.2f), _ => _document.GenerateSpawnerName("gv-test-1"));
		b.ArtGroup = "barrel-wood-hvk";
		RunWithTicksSuspended(() => _document.AddSpawners(new[] { b }));
		_viewport.SetProjectMaterial(b, pm);
		List<MapItem> near = _viewport.MapItems.Where(i => i.PlacementOffset > 0 && !i.Hidden && i.Meshes.Any(m => m.UVs != null) && Vector3.Dot(Vector3.Normalize(i.Center - eye), dir) > 0.8f && (i.Center - eye).Length() < 40f && i.Size.Length() is > 2f and < 16f).OrderBy(i => (i.Center - eye).Length()).ToList();
		check(near.Count > 1, "level objects for the test: " + string.Join(", ", near.Take(4).Select(i => i.Name)));
		if (near.Count > 1)
		{
			_viewport.SetProjectMaterial(near[0], pm);
			MapItem cut = near[1];
			MeshData cm = cut.Meshes.OrderByDescending(m => m.Indices.Count).First();
			check(_viewport.BeginDetach(cut, cm, Enumerable.Range(0, cm.Indices.Count / 3).ToArray(), cut.Center), "a piece is cut out of " + cut.Name);
			_viewport.SetDetachState(new Vector3(0f, 2f, 0f), Quaternion.CreateFromYawPitchRoll(0.5f, 0f, 0f));
		}
	}

	/// <summary>One of everything that can be placed, in rows in front of the camera.</summary>
	private List<Spawner> PlaceOneOfEach(Vector3 eye, Vector3 dir)
	{
		Vector3 f = Vector3.Normalize(new Vector3(dir.X, 0f, dir.Z)), r = Vector3.Normalize(Vector3.Cross(f, Vector3.UnitY));
		float floor = eye.Y + float.Parse(Environment.GetEnvironmentVariable("T2R_EDITOR_GVFLOOR") ?? "-1.6", CultureInfo.InvariantCulture);
		float yaw = MathF.Atan2(-f.X, -f.Z) * 180f / MathF.PI;
		List<Spawner> all = new List<Spawner>();
		int k = 0;
		Vector3 Next()
		{
			int n = k++;
			if (n == 8 || n == 14)   // the vehicle, the prefab
			{
				return new Vector3(eye.X, floor, eye.Z) + f * (n == 8 ? 12f : 8f) + r * (n == 8 ? -3.5f : 3.5f);
			}
			return new Vector3(eye.X, floor, eye.Z) + f * (3f + n / 5 * 1.6f) + r * ((n % 5 - 2) * 1.1f);
		}
		foreach (MapKit.PaletteItem i in Enum.GetValues<MapKit.PaletteItem>())
		{
			all.AddRange(MapKit.Create(i, _document.Spawners.Concat(all).ToList(), Next(), yaw, null, i == MapKit.PaletteItem.Vehicle ? new[] { MapKit.Vehicles[0].Id } : null));
		}
		foreach (string art in new[] { "barrel-wood-hvk", LevelPrefabs.ArtPrefix + "gas-station-workbench-a" })
		{
			Spawner s = SpawnerPresets.SimpleObject(Next(), _ => _document.GenerateSpawnerName("gv-test-1"));
			s.ArtGroup = art;
			s.SpawnerProperties.Clear();
			all.Add(s);
		}
		RunWithTicksSuspended(() => _document.AddSpawners(all));
		return all;
	}
}
