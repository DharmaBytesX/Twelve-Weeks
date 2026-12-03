using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Threading.Tasks;
using System.Windows.Threading;
using Egodystonic.TinyFFR;
using TLOUSceneEditor.Core;
using TLOUSceneEditor.Viewport;

namespace TLOUSceneEditor;

/// <summary>
/// Test hook: T2R_EDITOR_SELFTEST=bakelight with T2R_EDITOR_QUIET=1 and T2R_EDITOR_OPENMAP; T2R_EDITOR_BAKEOBJ = "name,x,y,z,yaw", T2R_EDITOR_GVCAM as in the
/// Game view test. Places the level prefab, shows it, bakes its light, shows it again. Nothing is saved. logs\selftest-bakelight.txt.
/// </summary>
public partial class MainWindow
{
	private bool MaybeRunBakeLightTest()
	{
		if (Environment.GetEnvironmentVariable("T2R_EDITOR_SELFTEST") != "bakelight" || _viewport == null)
		{
			return false;
		}
		float[] c = (Environment.GetEnvironmentVariable("T2R_EDITOR_GVCAM") ?? "").Split(',').Select(v => float.Parse(v, CultureInfo.InvariantCulture)).ToArray();
		string[] o = (Environment.GetEnvironmentVariable("T2R_EDITOR_BAKEOBJ") ?? "").Split(',');
		float[] at = o.Skip(1).Select(v => float.Parse(v, CultureInfo.InvariantCulture)).ToArray();
		Vector3 eye = new Vector3(c[0], c[1], c[2]), look = new Vector3(c[3], c[4], c[5]);
		List<string> rep = new List<string>();
		int fails = 0;
		bool started = false;
		void Check(bool ok, string what)
		{
			rep.Add((ok ? "ok   " : "FAIL ") + what);
			fails += ok ? 0 : 1;
		}
		async Task Wait(Func<bool> done, int seconds)
		{
			for (int i = 0; i < seconds * 4 && !done(); i++)
			{
				_viewport!.CameraController.PlaceAt(new Location(eye.X, eye.Y, eye.Z), look - eye);
				await Task.Delay(250);
			}
		}
		async Task Run()
		{
			try
			{
				Spawner s = SpawnerPresets.SimpleObject(new Vector3(at[0], at[1], at[2]), _ => _document.GenerateSpawnerName("prefab-" + o[0] + "-1"));
				s.ArtGroup = LevelPrefabs.ArtPrefix + o[0];
				s.SpawnerProperties.Clear();
				s.RotationEuler = new Vector3(0f, at[3], 0f);
				RunWithTicksSuspended(() => _document.AddSpawner(s));
				ToggleGameView();
				await Wait(() => _viewport!.GameViewInstance is { Ready: true } && GameView.ModelsWaiting == 0, 400);
				await Wait(() => _viewport!.GameViewInstance?.LiveModels > 0, 30);
				Check(_viewport!.GameViewInstance?.LiveModels > 0, $"the prefab shows in the game view ({_viewport.GameViewInstance?.LiveModels})");
				await Wait(() => false, 6);
				Log.Info("bakelight test: shot before");
				await Wait(() => false, 8);
				string end = await BakeLight();
				Check(end.Length == 0, "bake: " + end);
				await Wait(() => _viewport!.GameViewInstance is { Ready: true }, 200);
				await Wait(() => _viewport!.GameViewInstance?.LiveModels > 0, 60);
				Check(_viewport!.GameViewInstance?.LiveModels > 0, "the prefab shows with its new light");
				Check(_viewport.BakeOutOfDate == 0, $"every copy has the light of its place ({_viewport.BakeOutOfDate} without)");
				Check(_viewport.GameViewInstance?.UseBakedSurroundings == true, "the level around it has the new light");
				await Wait(() => false, 8);
				Log.Info("bakelight test: shot after");
				await Wait(() => false, 8);
				s.Position += new Vector3(3f, 0f, 0f);
				_document.NotifyChanged(s);
				await Wait(() => false, 4);
				Check(_viewport!.BakeOutOfDate > 0, "a moved copy counts as not baked");
			}
			catch (Exception ex)
			{
				Check(false, ex.ToString());
			}
			rep.Insert(0, fails == 0 ? "PASS" : $"FAIL {fails}");
			File.WriteAllLines(Path.Combine(AppPaths.LogDirectory, "selftest-bakelight.txt"), rep);
			Log.Info("bakelight test: done " + rep[0]);
			Environment.Exit(fails == 0 ? 0 : 1);
		}
		_viewport.MapGeometryCompleted += () =>
		{
			if (!started)
			{
				started = true;
				Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, (Action)(() => _ = Run()));
			}
		};
		return true;
	}
}
