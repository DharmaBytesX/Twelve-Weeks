using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Windows;
using System.Windows.Threading;
using TLOUSceneEditor.Core;
using TLOUSceneEditor.Viewport;

namespace TLOUSceneEditor;

/// <summary>
/// T2R_EDITOR_SELFTEST=group (use with T2R_EDITOR_QUIET=1): adds 3 markers to the empty scene, selects them, runs ViewportHost.SelfTestGroup
/// (Center / Pivot, Global / Local, rotate / scale / move, undo), writes logs\selftest-group.txt and closes. Exit code 0 = all passed.
/// </summary>
public partial class MainWindow
{
	private void MaybeRunGroupSelfTest()
	{
		SetUpUnityMan();          // Unity manual pass (MainWindow.UnityMan.cs): runs once the scene overlay is up
		if (MaybeRunUiTest())   // T2R_EDITOR_SELFTEST=ui
		{
			return;
		}
		if (MaybeRunUnityManSelfTest())
		{
			return;
		}
		string? pf = Environment.GetEnvironmentVariable("T2R_EDITOR_PROJECT");
		if (!string.IsNullOrEmpty(pf))
		{
			// test hook: open a Project folder and click its first asset after the catalog loaded
			DispatcherTimer pt = new DispatcherTimer { Interval = TimeSpan.FromSeconds(4) };
			pt.Tick += (_, _) =>
			{
				pt.Stop();
				_project?.ShowFolderAndPickFirst(pf);
				// menu row colours, read without opening the menu (opening one takes the keyboard)
				if (FindAll<System.Windows.Controls.Menu>(this).FirstOrDefault() is System.Windows.Controls.Menu m && m.Items.Count > 0 && m.Items[0] is System.Windows.Controls.MenuItem mi)
				{
					foreach (System.Windows.Controls.MenuItem row in mi.Items.OfType<System.Windows.Controls.MenuItem>().Take(3))
					{
						Log.Info($"menu test: '{row.Header}' enabled={row.IsEnabled} fg={row.Foreground}");
					}
				}
			};
			pt.Start();
		}
		string? om = Environment.GetEnvironmentVariable("T2R_EDITOR_OPENMAP");
		if (!string.IsNullOrEmpty(om) && File.Exists(om))
		{
			// test hook: open a map, then (T2R_EDITOR_DRAWTEST=1) step the draw modes Shaded -> Wireframe -> Textured with log markers for window captures.
			// The draw mode setting is not saved.
			DispatcherTimer ot = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
			ot.Tick += (_, _) =>
			{
				ot.Stop();
				if (Environment.GetEnvironmentVariable("T2R_EDITOR_DRAWTEST") == "1" && _viewport != null)
				{
					SceneDrawMode[] seq = (Environment.GetEnvironmentVariable("T2R_EDITOR_DRAWSEQ") ?? "Wireframe,Textured").Split(',').Select(x => Enum.Parse<SceneDrawMode>(x.Trim())).ToArray();
					int at = -1;
					DispatcherTimer hold = new DispatcherTimer { Interval = TimeSpan.FromSeconds(10) };
					hold.Tick += (_, _) =>
					{
						hold.Stop();
						if (++at < seq.Length)
						{
							_viewport.SetDrawMode(seq[at]);
						}
						else
						{
							Log.Info("drawtest: done");
						}
					};
					_viewport.MapGeometryCompleted += () =>
					{
						if (at < 0)
						{
							string? want = Environment.GetEnvironmentVariable("T2R_EDITOR_DRAWFRAME");   // frame the first item whose name has this text
							MapItem? fit = !string.IsNullOrEmpty(want) ? _viewport.MapItems.FirstOrDefault(i => i.Name.Contains(want, StringComparison.OrdinalIgnoreCase)) : null;
							fit ??= _viewport.MapItems.Where(i => i.Size.Length() > 12f && i.Size.Length() < 45f).OrderByDescending(i => i.Triangles).FirstOrDefault();
							Log.Info($"drawtest: {_viewport.MapItems.Count(i => i.VegCard)} vegetation card item(s), {_viewport.MapItems.Count(i => i.Name.Contains("grass", StringComparison.OrdinalIgnoreCase))} grass");
							if (fit != null)
							{
								_viewport.FrameMapItem(fit);
								// "dx,dy,dz": eye at the item's base + this offset, looking at its centre (ground-level shots of trunks)
								string[] eye = (Environment.GetEnvironmentVariable("T2R_EDITOR_DRAWEYE") ?? "").Split(',');
								if (eye.Length == 3 && float.TryParse(eye[0], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float ex)
									&& float.TryParse(eye[1], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float ey)
									&& float.TryParse(eye[2], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float ez))
								{
									System.Numerics.Vector3 c0 = fit.Center, b0 = new System.Numerics.Vector3(c0.X, fit.BoundsMin.Y, c0.Z), p0 = b0 + new System.Numerics.Vector3(ex, ey, ez);
									_viewport.CameraController.PlaceAt(new Egodystonic.TinyFFR.Location(p0.X, p0.Y, p0.Z), c0 - p0);
								}
							}
							Log.Info("drawtest: Shaded ready" + (fit != null ? " (framed " + fit.Name + ")" : ""));
							hold.Start();
						}
					};
					_viewport.DrawModeApplied += () =>
					{
						if (at >= 0 && at < seq.Length)
						{
							Log.Info($"drawtest: {seq[at]} ready");
							hold.Start();
						}
					};
				}
				OpenSceneFile(om);   // as is: no source sync / unapplied-edits dialog in a test
			};
			ot.Start();
		}
		if (MaybeRunProjectTest())   // T2R_EDITOR_SELFTEST=project (MainWindow.ProjectTest.cs)
		{
			return;
		}
		if (MaybeRunGameViewTest() || MaybeRunStageGameTest())   // T2R_EDITOR_SELFTEST=gameview (MainWindow.GameViewTest.cs)
		{
			return;
		}
		if (MaybeRunBenchTest())   // T2R_EDITOR_SELFTEST=bench (MainWindow.BenchTest.cs)
		{
			return;
		}
		if (MaybeRunPrefabEditTest())   // T2R_EDITOR_SELFTEST=prefabedit (MainWindow.PrefabEditTest.cs)
		{
			return;
		}
		if (MaybeRunBakeLightTest())   // T2R_EDITOR_SELFTEST=bakelight (MainWindow.BakeLightTest.cs)
		{
			return;
		}
		if (MaybeRunOpenMapTest())   // T2R_EDITOR_SELFTEST=openmap (MainWindow.OpenMapTest.cs)
		{
			return;
		}
		if (MaybeRunDesignTest())   // T2R_EDITOR_SELFTEST=design (MainWindow.DesignTest.cs), after the OPENMAP hook so the map loads
		{
			return;
		}
		if (Environment.GetEnvironmentVariable("T2R_EDITOR_SELFTEST") != "group")
		{
			return;
		}
		DispatcherTimer t = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
		List<Spawner> sp = new List<Spawner>();
		int step = 0;
		t.Tick += (_, _) =>
		{
			List<string> rep = new List<string>();
			try
			{
				if (step++ == 0)
				{
					Vector3[] at = { new Vector3(0, 0, 0), new Vector3(4, 0, 0), new Vector3(0, 0, 4) };
					for (int i = 0; i < at.Length; i++)
					{
						Spawner s = new Spawner { SpawnerName = "selftest-group-" + (i + 1), Position = at[i] };
						_document.AddSpawner(s);
						sp.Add(s);
					}
					_document.SelectMany(sp, sp[^1]);
					t.Interval = TimeSpan.FromSeconds(1.5);
					return;
				}
				t.Stop();
				rep.AddRange(_viewport!.SelfTestGroup(sp));
			}
			catch (Exception ex)
			{
				t.Stop();
				rep.Add("FAIL exception: " + ex);
			}
			bool pass = rep.Count > 0 && rep[0] == "ALL PASSED";
			try
			{
				File.WriteAllLines(Path.Combine(AppPaths.LogDirectory, "selftest-group.txt"), rep);
			}
			catch
			{
			}
			Log.Info("selftest-group: " + (rep.Count > 0 ? rep[0] : "no result"));
			Environment.Exit(pass ? 0 : 1);
		};
		t.Start();
	}
}
