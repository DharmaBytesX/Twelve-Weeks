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
}
