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
