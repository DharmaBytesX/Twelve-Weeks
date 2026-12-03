using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Windows.Threading;
using Egodystonic.TinyFFR;
using TLOUSceneEditor.Core;
using TLOUSceneEditor.Editing;
using TLOUSceneEditor.Viewport;

namespace TLOUSceneEditor;

/// <summary>
/// Test hook: T2R_EDITOR_SELFTEST=stagegame with T2R_EDITOR_QUIET=1 and T2R_EDITOR_OPENMAP = a CUSTOMIZE stage scene.
/// The two stage characters must be drawn in the Game view with the game's materials, in their pose, and move with their clip.
/// </summary>
public partial class MainWindow
{
	private bool MaybeRunStageGameTest()
	{
		if (Environment.GetEnvironmentVariable("T2R_EDITOR_SELFTEST") != "stagegame" || _viewport == null)
		{
			return false;
		}
		List<string> rep = new List<string>();
		int fails = 0, step = 0, wait = 0, settle = 0;
		void Check(bool ok, string what)
		{
			rep.Add((ok ? "ok   " : "FAIL ") + what);
			fails += ok ? 0 : 1;
		}
		void End()
		{
			rep.Insert(0, fails == 0 ? "PASS" : $"FAIL {fails}");
			File.WriteAllLines(Path.Combine(AppPaths.LogDirectory, "selftest-stagegame.txt"), rep);
			Log.Info("stagegame test: done " + rep[0]);
			Environment.Exit(fails == 0 ? 0 : 1);
		}
		DispatcherTimer t = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
		t.Tick += (_, _) =>
		{
			try
			{
				GameView? g = _viewport!.GameViewInstance;
				Spawner? a = StageModel(0), b = StageModel(1);
				if (a != null && b != null)
				{
					Vector3 eye = a.Position + new Vector3(1.4f, 1.5f, -2.6f);   // nearer than the stage camera's own marker
					_viewport.CameraController.PlaceAt(new Location(eye.X, eye.Y, eye.Z), a.Position + new Vector3(-0.3f, 0.95f, 0f) - eye);
				}
				switch (step)
				{
				case 0:
					if (_stage == null && ++wait < 80)
					{
						break;
					}
					wait = 0;
					if (settle == 0)
					{
						Check(_stage != null && a != null && b != null, "the stage is open with two characters");
					}
					if (a == null || b == null)
					{
						End();
						return;
					}
					if (++settle < 4)
					{
						break;   // the scene frames itself once it is loaded
					}
					ToggleGameView();
					step++;
					break;
				case 1:
					if (g == null || g.Failed || ++wait > 80)
					{
						Check(false, $"ready: {g?.Status}, posed {g?.LivePosed}, models waiting {GameView.ModelsWaiting}, {GameView.ModelState(a!.ArtGroup ?? "")}");
						End();
					}
					else if (g.Ready && g.LivePosed == 2)
					{
						Check(true, $"both characters have their real model after {3 * wait} s");
						step++;
					}
					break;
				case 2:
					Check(_viewport.IsPosed(a!) && _viewport.IsPosed(b!), "both are posed");
					rep.Add($"     {g!.FrameMs:F1} ms per frame, {g.LiveSyncMs:F2} ms to collect, {g.LiveModels} models; frames {_stage!.Models[0].Frame:F0} / {_stage.Models[1].Frame:F0}");
					Log.Info("stagegame test: shot one");
					step++;
					break;
				case 3:
					rep.Add($"     {g!.FrameMs:F1} ms per frame, {g.LiveSyncMs:F2} ms to collect; frames {_stage!.Models[0].Frame:F0} / {_stage.Models[1].Frame:F0}");
					Log.Info("stagegame test: shot two");
					step++;
					break;
				case 4:
					_stage!.Models[0].Playing = _stage.Models[1].Playing = false;
					_stage.Models[0].Clip = "";
					step++;
					break;
				case 5:
					Check(g!.LivePosed == 2, "a character without a clip stays (at rest)");
					rep.Add($"     standing still: {g.FrameMs:F1} ms per frame, {g.LiveSyncMs:F2} ms to collect");
					Log.Info("stagegame test: shot rest");
					step++;
					break;
				case 6:
					ToggleGameView();
					step++;
					break;
				default:
					Check(!_viewport.GameViewOn && _viewport.IsPosed(a!), "back in the editor view with the grey bodies");
					End();
					break;
				}
			}
			catch (Exception ex)
			{
				Check(false, ex.ToString());
				End();
			}
		};
		t.Start();
		return true;
	}
}
