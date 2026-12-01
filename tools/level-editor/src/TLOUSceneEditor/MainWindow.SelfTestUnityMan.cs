using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using Egodystonic.TinyFFR;
using TLOUSceneEditor.Core;
using TLOUSceneEditor.Unity;

namespace TLOUSceneEditor;

/// <summary>
/// T2R_EDITOR_SELFTEST=unityman (with T2R_EDITOR_QUIET=1): drives the Unity manual pass features on 3 markers in the empty scene
/// (expressions, H / L / isolation + undo, push to grid, grid size, empty child / parent + undo, align with view, lock view, arrow walk,
/// selection slots, search, shortcut registry + rebind, maximize, undo history model), writes logs\selftest-unityman.txt, exit 0 = all passed.
/// T2R_EDITOR_SELFTEST=unityman-show: opens the new windows without activating them (Search, Undo History, Camera Settings, Shortcuts) and an
/// isolation view, then stays open for a window-only capture. No menus or popups are opened (they take the keyboard).
/// Never touches the clipboard (Paste as Child is not driven here).
/// </summary>
public partial class MainWindow
{
	private bool MaybeRunUnityManSelfTest()
	{
		string? mode = Environment.GetEnvironmentVariable("T2R_EDITOR_SELFTEST");
		if (mode != "unityman" && mode != "unityman-show")
		{
			return false;
		}
		List<string> rep = new List<string>();
		int fails = 0;
		void Check(string name, bool ok, string detail = "")
		{
			rep.Add((ok ? "PASS " : "FAIL ") + name + (detail.Length > 0 ? "  (" + detail + ")" : ""));
			if (!ok)
			{
				fails++;
			}
		}
		List<Spawner> sp = new List<Spawner>();
		int step = 0;
		Vector3 lockStart = Vector3.Zero;
		DispatcherTimer t = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
		t.Tick += (_, _) =>
		{
			try
			{
				switch (step++)
				{
				case 0:
				{
					Vector3[] at = { new Vector3(0, 0, 0), new Vector3(4, 0, 0), new Vector3(0, 0, 4) };
					for (int i = 0; i < at.Length; i++)
					{
						Spawner s = new Spawner { SpawnerName = "selftest-um-" + (i + 1), Position = at[i] };
						_document.AddSpawner(s);
						sp.Add(s);
					}
					_document.SelectMany(sp, sp[^1]);
					t.Interval = TimeSpan.FromSeconds(1);
					if (mode == "unityman-show")
					{
						ShowWindowsForCapture(sp);
						t.Stop();
					}
					return;
				}
				case 1:
					RunSyncChecks(sp, Check);
					// lock view: start following sp[1]
					_document.Select(sp[1]);
					lockStart = sp[1].Position;
					ToggleLockView();
					Check("lock view armed", _viewport!.CameraController.FollowTarget != null);
					return;
				case 2:
				{
					Location c = _viewport!.CameraController.OrbitCenter;
					Vector3 oc = new Vector3(c.X, c.Y, c.Z);
					Check("lock view follows selection", Vector3.Distance(oc, lockStart) < 0.01f, $"pivot {oc} target {lockStart}");
					// move the target: the pivot follows on the next ticks
					var before = new List<(Spawner, Vector3, Vector3, Vector3, Quaternion?)> { (sp[1], sp[1].Position, sp[1].RotationEuler, sp[1].Scale, sp[1].SourceRotationQuaternion) };
					sp[1].Position = new Vector3(10, 2, -3);
					_document.NotifyChanged(sp[1]);
					_document.RecordTransformEdits(before);
					return;
				}
				case 3:
				{
					Location c = _viewport!.CameraController.OrbitCenter;
					Vector3 oc = new Vector3(c.X, c.Y, c.Z);
					Check("lock view follows a moved object", Vector3.Distance(oc, new Vector3(10, 2, -3)) < 0.01f, $"pivot {oc}");
					ToggleLockView();
					Check("lock view released", _viewport.CameraController.FollowTarget == null);
					// arrow walk (WalkBy is what the arrow keys call each tick)
					_viewport.CameraController.WalkBy(1f, 0f, 0.5f);
					Location c2 = _viewport.CameraController.OrbitCenter;
					Check("arrow walk moves the pivot on the ground plane", Vector3.Distance(new Vector3(c2.X, c2.Y, c2.Z), oc) > 0.5f && MathF.Abs(c2.Y - oc.Y) < 1E-3f, $"{oc} -> {c2.X:0.##},{c2.Y:0.##},{c2.Z:0.##}");
					// maximize
					ToggleMaximizeScene();
					bool hidden = FindAnchorable("hierarchy")?.IsHidden == true && FindAnchorable("inspector")?.IsHidden == true;
					Check("Shift+Space maximize hides the panels", hidden && SceneMaximized);
					return;
				}
				case 4:
				{
					ToggleMaximizeScene();
					bool shown = FindAnchorable("hierarchy")?.IsHidden == false && FindAnchorable("inspector")?.IsHidden == false;
					Check("Shift+Space again restores the panels", shown && !SceneMaximized);
					t.Stop();
					Finish();
					return;
				}
				}
			}
			catch (Exception ex)
			{
				t.Stop();
				Check("exception", false, ex.ToString());
				Finish();
			}
		};
		t.Start();
		return true;

		void Finish()
		{
			rep.Insert(0, fails == 0 ? "ALL PASSED" : $"{fails} FAILED");
			try
			{
				File.WriteAllLines(Path.Combine(AppPaths.LogDirectory, "selftest-unityman.txt"), rep);
			}
			catch
			{
			}
			Log.Info("selftest-unityman: " + rep[0]);
			Environment.Exit(fails == 0 ? 0 : 1);
		}
	}

	private void RunSyncChecks(List<Spawner> sp, Action<string, bool, string> check)
	{
		void Check(string n, bool ok, string d = "") => check(n, ok, d);
		static bool Near(float a, float b) => MathF.Abs(a - b) < 1E-4f;
		bool rename0 = _settings.RenameNewObjects;
		_settings.RenameNewObjects = false;   // no rename text box during the test
		// ---- registry: create through the real key path (Alt+Shift+N runs CreateEmptyChild + RenameNew)
		_document.Select(sp[2]);
		int nk = _document.Spawners.Count;
		bool ranKey = _shortcuts!.TryRun(KeyChord.Parse("Alt+Shift+N"));
		Check("Alt+Shift+N through the registry", ranKey && _document.Spawners.Count == nk + 1 && _document.Selected?.Parent == sp[2]);
		Undo_Click(this, null!);
		_settings.RenameNewObjects = rename0;
		// ---- Inspector field expressions through the real Transform section (3 selected, in selection order)
		TransformSection? ts = _inspectorUnity?.TransformForTest;
		if (ts != null)
		{
			_document.SelectMany(new List<Spawner> { sp[0], sp[1], sp[2] }, sp[2]);
			ts.Refresh();
			Vector3[] p0s = sp.Select(s => s.Position).ToArray();
			ts.TestCommit(0, 1, "L(0,10)");
			Check("Inspector L(0,10) ramps Position Y over 3 objects", Near(sp[0].Position.Y, 0) && Near(sp[1].Position.Y, 5) && Near(sp[2].Position.Y, 10), string.Join(" ", sp.Select(s => s.Position.Y)));
			Undo_Click(this, null!);
			Check("Inspector ramp is one undo step", sp.Select(s => s.Position).SequenceEqual(p0s));
			ts.Refresh();
			ts.TestCommit(0, 0, "+=2");
			Check("Inspector += adds per object", Near(sp[0].Position.X, p0s[0].X + 2) && Near(sp[1].Position.X, p0s[1].X + 2) && Near(sp[2].Position.X, p0s[2].X + 2));
			Undo_Click(this, null!);
			ts.Refresh();
			ts.TestCommit(2, 0, "2*1.5");
			Check("Inspector plain expression sets all", sp.All(s => Near(s.Scale.X, 3)));
			Undo_Click(this, null!);
		}
		else
		{
			Check("Inspector transform section found", false);
		}
		// ---- expressions
		Check("expr 2+3*2", UnityExpression.TryEvaluate("2+3*2", 0, 0, 1, out float e1) && Near(e1, 8));
		Check("expr sin(pi/2)", UnityExpression.TryEvaluate("sin(pi/2)", 0, 0, 1, out float e2) && Near(e2, 1));
		Check("expr L(0,10) middle of 3", UnityExpression.TryEvaluate("L(0,10)", 0, 1, 3, out float e3) && Near(e3, 5));
		Check("expr L(0,10) last of 3", UnityExpression.TryEvaluate("L(0,10)", 0, 2, 3, out float e3b) && Near(e3b, 10));
		Check("expr +=2", UnityExpression.TryEvaluate("+=2", 3, 0, 1, out float e4) && Near(e4, 5));
		Check("expr *=2", UnityExpression.TryEvaluate("*=2", 3, 0, 1, out float e5) && Near(e5, 6));
		Check("expr /=4", UnityExpression.TryEvaluate("/=4", 3, 0, 1, out float e5b) && Near(e5b, 0.75f));
		Check("expr R(1,2) in range", UnityExpression.TryEvaluate("R(1,2)", 0, 0, 1, out float e6) && e6 >= 1 && e6 <= 2);
		Check("expr floor(2.7)", UnityExpression.TryEvaluate("floor(2.7)", 0, 0, 1, out float e7) && Near(e7, 2));
		Check("expr decimal comma 1,5*2", UnityExpression.TryEvaluate("1,5*2", 0, 0, 1, out float e8) && Near(e8, 3));
		Check("expr per-object detection", UnityExpression.IsPerObject("L(0,5)") && UnityExpression.IsPerObject("-=1") && !UnityExpression.IsPerObject("floor(1)") && !UnityExpression.IsPerObject("2*3"));
		Check("expr rejects junk", !UnityExpression.TryEvaluate("2+*", 0, 0, 1, out _) && !UnityExpression.TryEvaluate("foo(1)", 0, 0, 1, out _));
		// ---- H visibility + undo
		_document.Select(sp[0]);
		ToggleSelectionHidden();
		Check("H hides the selection", _viewport!.IsSpawnerHidden(sp[0]));
		Undo_Click(this, null!);
		Check("Ctrl+Z shows it again", !_viewport.IsSpawnerHidden(sp[0]));
		Redo_Click(this, null!);
		Check("Ctrl+Y hides it again", _viewport.IsSpawnerHidden(sp[0]));
		ToggleSelectionHidden();
		Check("H again shows it", !_viewport.IsSpawnerHidden(sp[0]));
		// ---- L pickability
		ToggleSelectionPickable();
		Check("L makes it not pickable", _viewport.IsSpawnerLocked(sp[0]));
		ToggleSelectionPickable();
		Check("L again makes it pickable", !_viewport.IsSpawnerLocked(sp[0]));
		// ---- isolation
		ToggleIsolation();
		Check("Shift+H isolates the selection", !_viewport.IsSpawnerHidden(sp[0]) && _viewport.IsSpawnerHidden(sp[1]) && _viewport.IsSpawnerHidden(sp[2]) && _isolationBar != null);
		ToggleIsolation();
		Check("Shift+H again leaves isolation", sp.All(s => !_viewport.IsSpawnerHidden(s)) && _isolationBar == null);
		// ---- push to grid
		float snap0 = _settings.TranslationSnap;
		_settings.TranslationSnap = 0.25f;
		_document.Select(sp[1]);
		var b1 = new List<(Spawner, Vector3, Vector3, Vector3, Quaternion?)> { (sp[1], sp[1].Position, sp[1].RotationEuler, sp[1].Scale, sp[1].SourceRotationQuaternion) };
		sp[1].Position = new Vector3(4.13f, 0.07f, -0.2f);
		_document.RecordTransformEdits(b1);
		PushSelectionToGrid();
		Check("Ctrl+\\ pushes to the 0.25 grid", Vector3.Distance(sp[1].Position, new Vector3(4.25f, 0f, -0.25f)) < 1E-4f, sp[1].Position.ToString());
		Undo_Click(this, null!);
		Check("push to grid undoes", Vector3.Distance(sp[1].Position, new Vector3(4.13f, 0.07f, -0.2f)) < 1E-4f);
		// ---- grid size (through the registry = the real key path)
		ShortcutCommand inc = _shortcuts!.Find("grid.inc")!;
		bool ran = _shortcuts.TryRun(KeyChord.Parse("Ctrl+]"));
		Check("Ctrl+] doubles the grid size", ran && Near(_settings.TranslationSnap, 0.5f), _settings.TranslationSnap.ToString());
		_shortcuts.TryRun(KeyChord.Parse("Ctrl+["));
		Check("Ctrl+[ halves it", Near(_settings.TranslationSnap, 0.25f));
		// ---- registry rebind (in memory, file restored after)
		string? fileBefore = File.Exists(ShortcutRegistry.FilePath) ? File.ReadAllText(ShortcutRegistry.FilePath) : null;
		inc.Binding = KeyChord.Parse("Ctrl+Alt+P");
		bool oldKey = _shortcuts.TryRun(KeyChord.Parse("Ctrl+]"));
		Check("rebound: old key does nothing", oldKey && Near(_settings.TranslationSnap, 0.25f));
		_shortcuts.TryRun(KeyChord.Parse("Ctrl+Alt+P"));
		Check("rebound: new key runs it", Near(_settings.TranslationSnap, 0.5f));
		inc.Binding = inc.Default;
		_settings.TranslationSnap = 0.25f;
		Check("chord text round trip", KeyChord.Parse("Ctrl+Shift+V").ToString() == "Ctrl+Shift+V" && KeyChord.Parse("\\").Key == Key.Oem5 && KeyChord.Parse("Shift+Space").ToString() == "Shift+Space" && KeyChord.Parse("Alt+Shift+F").Mods == (ModifierKeys.Alt | ModifierKeys.Shift));
		Check("no default conflicts", _shortcuts.Commands.All(c => _shortcuts.ConflictsOf(c).Count == 0), string.Join(", ", _shortcuts.Commands.Where(c => _shortcuts.ConflictsOf(c).Count > 0).Select(c => c.Id)));
		if (fileBefore != null)
		{
			File.WriteAllText(ShortcutRegistry.FilePath, fileBefore);
		}
		_settings.TranslationSnap = snap0;
		// ---- create empty child / parent
		int n0 = _document.Spawners.Count;
		_document.Select(sp[0]);
		CreateEmptyChild();
		Spawner? child = _document.Selected;
		Check("Alt+Shift+N creates a child", child != null && child != sp[0] && child.Parent == sp[0] && _document.Spawners.Count == n0 + 1 && Vector3.Distance(child.Position, sp[0].Position) < 1E-4f);
		Undo_Click(this, null!);
		Check("empty child undoes", _document.Spawners.Count == n0);
		_document.SelectMany(new List<Spawner> { sp[1], sp[2] }, sp[2]);
		CreateEmptyParent();
		Spawner? par = _document.Selected;
		Check("Create Empty Parent parents the selection", par != null && sp[1].Parent == par && sp[2].Parent == par && _document.Spawners.Count == n0 + 1, par?.SpawnerName ?? "");
		Vector3 mid = (sp[1].Position + sp[2].Position) * 0.5f;
		Check("empty parent sits at the selection centre", par != null && Vector3.Distance(par.Position, mid) < 1E-3f);
		Undo_Click(this, null!);
		Check("empty parent is ONE undo step", sp[1].Parent == null && sp[2].Parent == null && _document.Spawners.Count == n0);
		// ---- select children
		Redo_Click(this, null!);
		Spawner? par2 = _document.Spawners.FirstOrDefault(s => sp[1].Parent != null && s == sp[1].Parent);
		if (par2 != null)
		{
			_document.Select(par2);
			SelectChildren();
			Check("Select Children", _document.Selection.Count == 3 && _document.Selection.Contains(sp[1]) && _document.Selection.Contains(sp[2]));
		}
		Undo_Click(this, null!);
		// ---- align with view
		_document.Select(sp[0]);
		Vector3 p0 = sp[0].Position;
		AlignWithView();
		var (cp, cf) = _viewport.CameraController.ViewPose();
		Vector3 f = Vector3.Transform(Vector3.UnitZ, sp[0].EffectiveRotationQuaternion);
		Check("Align With View takes the camera position", Vector3.Distance(sp[0].Position, cp) < 1E-3f);
		Check("Align With View faces the view direction (+Z)", Vector3.Dot(Vector3.Normalize(f), Vector3.Normalize(cf)) > 0.999f, $"{f} vs {cf}");
		Undo_Click(this, null!);
		Check("align with view undoes", Vector3.Distance(sp[0].Position, p0) < 1E-4f);
		// ---- selection slots
		_document.SelectMany(new List<Spawner> { sp[0], sp[2] });
		SaveSelectionSlot(3);
		_document.Select(null);
		LoadSelectionSlot(3);
		Check("Ctrl+Alt+3 / Ctrl+Shift+3 save + load selection", _document.Selection.Count == 2 && _document.Selection.Contains(sp[0]) && _document.Selection.Contains(sp[2]));
		// ---- search
		List<SearchHit> h1 = RunSearch("selftest-um");
		Check("search finds hierarchy objects", h1.Count(h => h.Provider == "Hierarchy") == 3, h1.Count.ToString());
		List<SearchHit> h2 = RunSearch("h: selftest-um-2");
		Check("search h: filter", h2.Count == 1 && h2[0].Title == "selftest-um-2");
		List<SearchHit> h3 = RunSearch("m: undo history");
		Check("search m: finds commands", h3.Any(h => h.Provider == "Command" && h.Title.Contains("Undo History")));
		List<SearchHit> h4 = RunSearch("m: save scene");
		Check("search m: finds menu items", h4.Any(h => h.Title.Contains("Save Scene")), string.Join(" | ", h4.Take(5).Select(h => h.Title)));
		h2[0].Run();
		Check("search Enter selects the object", _document.Selected == sp[1]);
		// ---- undo history model
		Check("undo history lists steps", _document.Undo.UndoDescriptions.Count > 0 && _document.Undo.RedoDescriptions.Count >= 0, _document.Undo.UndoDescriptions.Count + " steps");
		UndoHistoryWindow uw = new UndoHistoryWindow(this, _document.Undo, () => Undo_Click(this, null!), () => Redo_Click(this, null!));
		uw.Close();
		Check("undo history window builds", true);
		// ---- camera settings
		float fov0 = _settings.SceneCameraFov;
		bool custom0 = _settings.SceneCameraCustom;
		_settings.SceneCameraFov = 45f;
		_viewport.CameraController.ApplyCameraSettings();
		Check("camera settings FOV applies", MathF.Abs(_viewport.Camera.VerticalFieldOfView.Degrees - 45f) < 0.01f, _viewport.Camera.VerticalFieldOfView.Degrees.ToString());
		_settings.SceneCameraFov = fov0;
		_settings.SceneCameraCustom = custom0;
		_viewport.CameraController.ApplyCameraSettings();
	}

	private void ShowWindowsForCapture(List<Spawner> sp)
	{
		// isolation bar on the scene + every new window, none activated (T2R_EDITOR_QUIET makes them ShowActivated = false)
		_document.Select(sp[0]);
		ToggleIsolation();
		ToggleIsolation();
		_document.SelectMany(new List<Spawner> { sp[0], sp[1] });
		ToggleIsolation();
		string which = Environment.GetEnvironmentVariable("T2R_EDITOR_SHOW") ?? "search";
		switch (which)
		{
		case "search":
		{
			SearchWindow w = new SearchWindow(this, RunSearch, "selftest");
			w.Left = 380;
			w.Top = 160;
			w.Show();
			break;
		}
		case "shortcuts":
		{
			ShortcutsManagerWindow w = new ShortcutsManagerWindow(this, _shortcuts!);
			w.Left = 300;
			w.Top = 120;
			w.Show();
			break;
		}
		case "history":
		{
			UndoHistoryWindow w = new UndoHistoryWindow(this, _document.Undo, () => Undo_Click(this, null!), () => Redo_Click(this, null!));
			w.Left = 380;
			w.Top = 160;
			w.Show();
			CameraSettingsWindow c = new CameraSettingsWindow(this, _settings, _viewport!.CameraController);
			c.Left = 820;
			c.Top = 160;
			c.Show();
			break;
		}
		}
	}
}
