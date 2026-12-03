using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using AvalonDock.Layout;
using AvalonDock.Layout.Serialization;
using Egodystonic.TinyFFR;
using TLOUSceneEditor.Core;
using TLOUSceneEditor.Unity;
using TLOUSceneEditor.Viewport;
using U = TLOUSceneEditor.Unity.UnityLook;

namespace TLOUSceneEditor;

/// <summary>
/// Unity manual pass (UNITY-MANUAL-GAPS-1201.md): rebindable shortcut registry (Shortcuts Manager), Scene view keys
/// (H / Shift+H isolation / L, \ snap, Ctrl+[ ] grid size, Ctrl+\ push to grid, Shift+F lock view, Alt+Shift+F align view to selected,
/// Shift+Space maximize, ` overlay menu), GameObject menu (empty child / parent, Move To View, Align With View, Paste as Child),
/// Selection menu (save / load 1..9), Search window (Ctrl+K), Undo History (Ctrl+U), Camera Settings, Scene view right-click
/// context menu and Ctrl+right-click selection piercing menu, named layouts.
/// Entry: SetUpUnityMan (called once the scene overlay is up), UnityManKeyDown (first in Window_PreviewKeyDown).
/// </summary>
public partial class MainWindow
{
	private ShortcutRegistry? _shortcuts;
	private (List<Spawner> Sp, List<MapItem> It)? _isolation;
	private SceneOverlayPanel? _isolationBar;
	private readonly Dictionary<int, (List<Spawner> Sp, List<MapItem> It)> _savedSelections = new Dictionary<int, (List<Spawner>, List<MapItem>)>();
	private List<LayoutAnchorable>? _maximizedHidden;
	private string? _layoutBeforeMaximize;
	private SearchWindow? _searchWin;
	private UndoHistoryWindow? _undoWin;
	private ShortcutsManagerWindow? _shortcutsWin;
	private CameraSettingsWindow? _camWin;
	private readonly List<(MenuItem Item, string Id)> _manMenuGestures = new List<(MenuItem, string)>();
	private DispatcherTimer? _rmbTimer;
	private bool _rmbWasDown;
	private Point _rmbDownAt;
	private DateTime _rmbDownTime;
	private ModifierKeys _rmbDownMods;
	private bool _rmbMoved;
	private bool _unityManReady;

	private void SetUpUnityMan()
	{
		if (_unityManReady || _viewport == null)
		{
			return;
		}
		_unityManReady = true;
		try
		{
			BuildShortcutRegistry();
			AddUnityManMenus();
			_rmbTimer = new DispatcherTimer(TimeSpan.FromMilliseconds(15), DispatcherPriority.Input, (_, _) => PollSceneRightClick(), Dispatcher);
			_rmbTimer.Start();
			_viewport.CameraController.FollowReleased += () => _overlay?.Surface.ShowNotice("Lock View to Selected: off");
			_document.SceneReset += () =>
			{
				_isolation = null;
				CloseIsolationBar();
				_savedSelections.Clear();
			};
			if (_settings.SceneCameraCustom)
			{
				_viewport.CameraController.ManageClipping();
			}
			Closing += (_, e) =>
			{
				// the layout was saved (UnityClosing) before this runs: while the scene is maximized write the layout from before maximizing
				if (!e.Cancel && _layoutBeforeMaximize != null)
				{
					try
					{
						File.WriteAllText(LayoutPath, _layoutBeforeMaximize);
					}
					catch
					{
					}
				}
			};
			Log.Info($"Unity manual pass: {_shortcuts!.Commands.Count} rebindable commands (Edit > Shortcuts...), Ctrl+K Search, Ctrl+U Undo History.");
		}
		catch (Exception ex)
		{
			Log.Error("Unity manual pass set-up failed: " + ex);
		}
	}

	// ------------------------------------------------------------------ shortcut registry

	private void BuildShortcutRegistry()
	{
		ShortcutRegistry r = new ShortcutRegistry();
		Func<bool> noArmed = () => _armed == null;
		// Tools (Unity defaults)
		r.Add("tools.hand", "Tools", "View tool (hand)", "Q", () => SetUnityTool(0), noArmed);
		r.Add("tools.move", "Tools", "Move tool", "W", () => SetUnityTool(1), noArmed);
		r.Add("tools.rotate", "Tools", "Rotate tool", "E", () => SetUnityTool(2), noArmed);
		r.Add("tools.scale", "Tools", "Scale tool", "R", () => SetUnityTool(3), noArmed);
		r.Add("tools.orientation", "Tools", "Toggle Global / Local handle", "X", ToggleOrientation);
		r.Add("tools.pivot", "Tools", "Toggle Pivot / Center handle", "Z", TogglePivotMode);
		// Scene view
		r.Add("scene.frame", "Scene View", "Frame Selected", "F", () => Frame_Click(this, null!));
		r.Add("scene.lockview", "Scene View", "Lock View to Selected", "Shift+F", ToggleLockView);
		r.Add("scene.alignviewsel", "Scene View", "Align View to Selected", "Alt+Shift+F", AlignViewToSelected);
		r.Add("scene.hide", "Scene View", "Toggle Visibility (selection + children)", "H", ToggleSelectionHidden);
		r.Add("scene.isolate", "Scene View", "Isolate Selection (isolation view)", "Shift+H", ToggleIsolation);
		r.Add("scene.pick", "Scene View", "Toggle Pickability (selection + children)", "L", ToggleSelectionPickable);
		r.Add("scene.maximize", "Scene View", "Maximize Scene View", "Shift+Space", ToggleMaximizeScene);
		r.Add("scene.overlays", "Scene View", "Overlay Menu", "`", ShowOverlayMenu);
		r.Add("scene.camera", "Scene View", "Camera Settings...", "", ShowCameraSettings);
		// Grid and snap
		r.Add("grid.snap", "Grid and Snap", "Toggle Grid Snapping", "\\", () =>
		{
			ToggleSnapping();
			UpdateUnityToolbar();
			_overlay?.Surface.ShowNotice(_settings.SnappingEnabled ? "Grid snapping on" : "Grid snapping off");
		});
		r.Add("grid.inc", "Grid and Snap", "Increase Grid Size", "Ctrl+]", () => ScaleGridSize(2f));
		r.Add("grid.dec", "Grid and Snap", "Decrease Grid Size", "Ctrl+[", () => ScaleGridSize(0.5f));
		r.Add("grid.push", "Grid and Snap", "Push to Grid (align selection, all axes)", "Ctrl+\\", PushSelectionToGrid);
		// GameObject
		r.Add("go.empty", "GameObject", "Create Empty", "Ctrl+Shift+N", () => { CreateFromHierarchy("empty"); RenameNew(); });
		r.Add("go.emptychild", "GameObject", "Create Empty Child", "Alt+Shift+N", () => { CreateEmptyChild(); RenameNew(); });
		r.Add("go.emptyparent", "GameObject", "Create Empty Parent", "Ctrl+Alt+G", () => { CreateEmptyParent(); RenameNew(); });
		r.Add("go.movetoview", "GameObject", "Move To View", "Ctrl+Alt+F", () => MoveToView_Click(this, null!));
		r.Add("go.alignwithview", "GameObject", "Align With View", "Ctrl+Shift+F", AlignWithView, () => _stage == null);
		r.Add("go.pastechild", "GameObject", "Paste as Child", "Ctrl+Shift+V", PasteAsChild);
		r.Add("go.cut", "GameObject", "Cut", "Ctrl+X", () =>
		{
			if (_document.Selection.Count > 0)
			{
				CopySelection_Click(this, null!);
				Delete_Click(this, null!);
			}
		});
		r.Add("go.selectchildren", "GameObject", "Select Children", "", SelectChildren);
		r.Add("go.bakelight", "GameObject", "Bake Light (level prefabs)", "", () => _ = BakeLight(), () => _stage == null);
		r.Add("go.surface", "GameObject", "Snap to Surface (drop to floor)", "", () => DropToGround_Click(this, null!));
		// Edit / windows
		r.Add("edit.search", "Edit", "Search...", "Ctrl+K", ShowSearch, () => _settings.CtrlKOpensSearch);
		r.Add("edit.mapcheck", "Edit", "Map Check", "Ctrl+Shift+K", OpenMapCheck);
		r.Add("edit.undohistory", "Edit", "Undo History", "Ctrl+U", ShowUndoHistory);
		r.Add("edit.shortcuts", "Edit", "Shortcuts...", "", ShowShortcutsManager);
		r.Add("edit.preferences", "Edit", "Preferences...", "", OpenPreferences);
		// Selection
		for (int i = 1; i <= 9; i++)
		{
			int n = i;
			r.Add("sel.save" + n, "Selection", $"Save Selection {n}", $"Ctrl+Alt+{n}", () => SaveSelectionSlot(n));
			r.Add("sel.load" + n, "Selection", $"Load Selection {n}", $"Ctrl+Shift+{n}", () => LoadSelectionSlot(n));
		}
		r.Load();
		r.Changed += RefreshManMenuGestures;
		_shortcuts = r;
	}

	/// <summary>First in Window_PreviewKeyDown (after the text-box check). True = handled.</summary>
	private bool UnityManKeyDown(KeyEventArgs e)
	{
		if (_shortcuts == null || _edgeMode || _colMode || _stagePreview || _viewport == null || _viewport.IsDragging)
		{
			return false;
		}
		return _shortcuts.TryRun(KeyChord.FromEvent(e));
	}

	private string Chord(string id) => _shortcuts?.ChordText(id) ?? "";

	// ------------------------------------------------------------------ menus

	private void AddUnityManMenus()
	{
		if (!(Content is Grid root) || FindVisualOrLogical<Menu>(root) is not Menu menu)
		{
			return;
		}
		MenuItem? FindTop(string header) => menu.Items.OfType<MenuItem>().FirstOrDefault(m => ((m.Header as string) ?? "").Replace("_", "").Equals(header, StringComparison.OrdinalIgnoreCase));
		MenuItem Cmd(string id)
		{
			ShortcutCommand c = _shortcuts!.Find(id)!;
			MenuItem mi = new MenuItem { Header = c.Name, InputGestureText = c.Binding.ToString() };
			mi.Click += (_, _) =>
			{
				if (c.CanRun == null || c.CanRun())
				{
					c.Run();
				}
			};
			_manMenuGestures.Add((mi, id));
			return mi;
		}
		MenuItem? edit = FindTop("Edit");
		if (edit != null)
		{
			edit.Items.Add(new Separator());
			edit.Items.Add(Cmd("go.cut"));
			edit.Items.Add(Cmd("go.pastechild"));
			edit.Items.Add(Cmd("go.selectchildren"));
			edit.Items.Add(new Separator());
			edit.Items.Add(Cmd("edit.undohistory"));
			edit.Items.Add(Cmd("edit.search"));
			edit.Items.Add(Cmd("edit.shortcuts"));
			MenuItem grid = new MenuItem { Header = "Grid and Snap" };
			grid.Items.Add(Cmd("grid.snap"));
			grid.Items.Add(Cmd("grid.inc"));
			grid.Items.Add(Cmd("grid.dec"));
			grid.Items.Add(Cmd("grid.push"));
			edit.Items.Add(grid);
		}
		MenuItem go = new MenuItem { Header = "_GameObject" };
		go.Items.Add(Cmd("go.empty"));
		go.Items.Add(Cmd("go.emptychild"));
		go.Items.Add(Cmd("go.emptyparent"));
		go.Items.Add(new Separator());
		go.Items.Add(Cmd("go.movetoview"));
		go.Items.Add(Cmd("go.alignwithview"));
		go.Items.Add(Cmd("scene.alignviewsel"));
		go.Items.Add(Cmd("scene.lockview"));
		go.Items.Add(new Separator());
		go.Items.Add(Cmd("scene.hide"));
		go.Items.Add(Cmd("scene.isolate"));
		go.Items.Add(Cmd("scene.pick"));
		go.Items.Add(new Separator());
		go.Items.Add(Cmd("go.surface"));
		go.Items.Add(Cmd("grid.push"));
		MenuItem sel = new MenuItem { Header = "_Selection" };
		MenuItem save = new MenuItem { Header = "Save Selection" };
		MenuItem load = new MenuItem { Header = "Load Selection" };
		for (int i = 1; i <= 9; i++)
		{
			save.Items.Add(Cmd("sel.save" + i));
			load.Items.Add(Cmd("sel.load" + i));
		}
		sel.Items.Add(load);
		sel.Items.Add(save);
		sel.Items.Add(new Separator());
		sel.Items.Add(Cmd("go.selectchildren"));
		int at = edit != null ? menu.Items.IndexOf(edit) + 1 : Math.Min(2, menu.Items.Count);
		menu.Items.Insert(at, go);
		menu.Items.Insert(at + 1, sel);
		StyleNewTopItems(menu, go, sel);
		MenuItem? window = FindTop("Window");
		if (window != null)
		{
			MenuItem? layouts = window.Items.OfType<MenuItem>().FirstOrDefault(m => (m.Header as string) == "Layouts");
			if (layouts != null)
			{
				MenuItem saveAs = new MenuItem { Header = "Save Layout..." };
				saveAs.Click += (_, _) => SaveNamedLayout();
				MenuItem named = new MenuItem { Header = "Saved Layouts" };
				named.Items.Add(new MenuItem { Header = "(none)", IsEnabled = false });
				named.SubmenuOpened += (_, _) => FillNamedLayouts(named);
				layouts.Items.Add(new Separator());
				layouts.Items.Add(saveAs);
				layouts.Items.Add(named);
			}
			window.Items.Add(new Separator());
			window.Items.Add(Cmd("scene.maximize"));
			window.Items.Add(Cmd("scene.overlays"));
			window.Items.Add(Cmd("scene.camera"));
			window.Items.Add(Cmd("edit.search"));
			window.Items.Add(Cmd("edit.undohistory"));
		}
		MenuItem? help = FindTop("Help");
		if (help != null)
		{
			help.Items.Insert(0, Cmd("edit.shortcuts"));
		}
	}

	/// <summary>New top-level items get the same look as the existing ones (StyleMenuBar ran before they existed).</summary>
	private static void StyleNewTopItems(Menu menu, params MenuItem[] items)
	{
		MenuItem? model = menu.Items.OfType<MenuItem>().FirstOrDefault(m => !items.Contains(m));
		if (model == null)
		{
			return;
		}
		foreach (MenuItem mi in items)
		{
			if (model.Template != null)
			{
				mi.Template = model.Template;
			}
			mi.Foreground = model.Foreground;
			mi.Padding = model.Padding;
			mi.FontSize = model.FontSize;
			if (model.Style != null)
			{
				mi.Style = model.Style;
			}
		}
	}

	private void RefreshManMenuGestures()
	{
		foreach (var (item, id) in _manMenuGestures)
		{
			item.InputGestureText = Chord(id);
		}
	}

	// ------------------------------------------------------------------ selection helpers

	private List<Spawner> SelectionWithChildren()
	{
		HashSet<Spawner> set = new HashSet<Spawner>();
		foreach (Spawner s in _document.Selection)
		{
			foreach (Spawner c in _document.CollectSubtree(s))
			{
				set.Add(c);
			}
		}
		return set.ToList();
	}

	private void ToggleSelectionHidden()
	{
		if (_viewport == null)
		{
			return;
		}
		List<Spawner> sp = SelectionWithChildren();
		List<MapItem> it = _viewport.SelectedMapItems.ToList();
		if (sp.Count == 0 && it.Count == 0)
		{
			return;
		}
		bool hide = !(sp.All(_viewport.IsSpawnerHidden) && it.All(i => i.Hidden));
		void Change()
		{
			foreach (Spawner s in sp)
			{
				_viewport!.SetSpawnerHidden(s, hide);
			}
			foreach (MapItem i in it)
			{
				_viewport!.SetMapItemHidden(i, hide);
			}
		}
		string what = (hide ? "Hide " : "Show ") + (sp.Count + it.Count) + " object(s)";
		if (_unityHierarchy != null)
		{
			_unityHierarchy.RunFlagChange(what, Change);
			_unityHierarchy.RebuildNow();
		}
		else
		{
			Change();
		}
		_overlay?.Surface.ShowNotice(what);
	}

	private void ToggleSelectionPickable()
	{
		if (_viewport == null)
		{
			return;
		}
		List<Spawner> sp = SelectionWithChildren();
		List<MapItem> it = _viewport.SelectedMapItems.ToList();
		if (sp.Count == 0 && it.Count == 0)
		{
			return;
		}
		bool lockIt = !(sp.All(_viewport.IsSpawnerLocked) && it.All(i => i.Locked));
		void Change()
		{
			foreach (Spawner s in sp)
			{
				_viewport!.SetSpawnerLocked(s, lockIt);
			}
			foreach (MapItem i in it)
			{
				i.Locked = lockIt;
			}
		}
		string what = (lockIt ? "Not pickable: " : "Pickable: ") + (sp.Count + it.Count) + " object(s)";
		if (_unityHierarchy != null)
		{
			_unityHierarchy.RunFlagChange(what, Change);
			_unityHierarchy.RebuildNow();
		}
		else
		{
			Change();
		}
		_overlay?.Surface.ShowNotice(what);
	}

	/// <summary>Unity isolation view (Shift+H): every other spawner and level object is hidden until Shift+H again or Exit. Not an undo step, not saved.</summary>
	private void ToggleIsolation()
	{
		if (_viewport == null)
		{
			return;
		}
		if (_isolation != null)
		{
			var (hs, hi) = _isolation.Value;
			_isolation = null;
			HashSet<Spawner> alive = new HashSet<Spawner>(_document.Spawners);
			RunWithTicksSuspended(() =>
			{
				foreach (Spawner s in hs.Where(alive.Contains))
				{
					_viewport.SetSpawnerHidden(s, false);
				}
				foreach (MapItem i in hi)
				{
					_viewport.SetMapItemHidden(i, false);
				}
			});
			CloseIsolationBar();
			_unityHierarchy?.RebuildNow();
			_overlay?.Surface.ShowNotice("Isolation view off");
			return;
		}
		HashSet<Spawner> keep = new HashSet<Spawner>(SelectionWithChildren());
		HashSet<MapItem> keepItems = new HashSet<MapItem>(_viewport.SelectedMapItems);
		if (keep.Count == 0 && keepItems.Count == 0)
		{
			_overlay?.Surface.ShowNotice("Select something to isolate");
			return;
		}
		List<Spawner> hidS = _document.Spawners.Where(s => !keep.Contains(s) && !_viewport.IsSpawnerHidden(s)).ToList();
		List<MapItem> hidI = _viewport.MapItems.Where(i => !keepItems.Contains(i) && !i.Hidden).ToList();
		RunWithTicksSuspended(() =>
		{
			foreach (Spawner s in hidS)
			{
				_viewport.SetSpawnerHidden(s, true);
			}
			foreach (MapItem i in hidI)
			{
				_viewport.SetMapItemHidden(i, true);
			}
		});
		_isolation = (hidS, hidI);
		ShowIsolationBar(keep.Count + keepItems.Count);
		_unityHierarchy?.RebuildNow();
	}

	private void ShowIsolationBar(int count)
	{
		CloseIsolationBar();
		try
		{
			StackPanel p = new StackPanel { Orientation = System.Windows.Controls.Orientation.Horizontal };
			p.Children.Add(new TextBlock { Text = $"Isolation View  ·  {count} object(s)", Foreground = U.B(U.Text), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 10, 0) });
			p.Children.Add(U.Btn(U.OverlayButton, null, "Exit", "Leave the isolation view (" + Chord("scene.isolate") + ")", ToggleIsolation));
			Border b = new Border { Background = U.B(Color.FromRgb(0x2A, 0x2A, 0x2A)), BorderBrush = U.B(U.Focus), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(4), Padding = new Thickness(4), Child = p };
			_isolationBar = new SceneOverlayPanel(this, SceneView, b, size => new Point(Math.Max(8, size.Width / 2 - 130), 8));
			_isolationBar.Start();
		}
		catch (Exception ex)
		{
			Log.Warn("Isolation bar: " + ex.Message);
		}
	}

	private void CloseIsolationBar()
	{
		try
		{
			_isolationBar?.Close();
		}
		catch
		{
		}
		_isolationBar = null;
	}

	private void SelectChildren()
	{
		List<Spawner> all = SelectionWithChildren();
		if (all.Count > 0)
		{
			_document.SelectMany(all, _document.Selected);
		}
	}

	private void SaveSelectionSlot(int n)
	{
		_savedSelections[n] = (_document.Selection.ToList(), _viewport?.SelectedMapItems.ToList() ?? new List<MapItem>());
		_overlay?.Surface.ShowNotice($"Selection {n} saved ({_savedSelections[n].Sp.Count + _savedSelections[n].It.Count} object(s))");
	}

	private void LoadSelectionSlot(int n)
	{
		if (!_savedSelections.TryGetValue(n, out var slot))
		{
			_overlay?.Surface.ShowNotice($"Selection {n} is empty ({Chord("sel.save" + n)} saves it)");
			return;
		}
		HashSet<Spawner> alive = new HashSet<Spawner>(_document.Spawners);
		List<Spawner> sp = slot.Sp.Where(alive.Contains).ToList();
		if (sp.Count > 0 || slot.It.Count == 0)
		{
			_document.SelectMany(sp);
		}
		else
		{
			_document.Select(null);
		}
		if (slot.It.Count > 0)
		{
			_viewport?.SetMapItems(slot.It);
		}
		_overlay?.Surface.ShowNotice($"Selection {n} loaded ({sp.Count + slot.It.Count} object(s))");
	}

	// ------------------------------------------------------------------ camera / view

	private void ToggleLockView()
	{
		if (_viewport == null)
		{
			return;
		}
		OrbitCameraController cam = _viewport.CameraController;
		if (cam.FollowTarget != null)
		{
			cam.FollowTarget = null;
			_overlay?.Surface.ShowNotice("Lock View to Selected: off");
			return;
		}
		if (SelectionPivot() == null)
		{
			_overlay?.Surface.ShowNotice("Select something to lock the view to");
			return;
		}
		cam.FollowTarget = () => _viewport.IsDragging ? null : SelectionPivot();
		_overlay?.Surface.ShowNotice("Lock View to Selected: on (" + Chord("scene.lockview") + " or pan / fly to release)");
	}

	/// <summary>Centre of the selected spawners, else of the selected level objects.</summary>
	private Vector3? SelectionPivot()
	{
		if (_viewport == null)
		{
			return null;
		}
		var (c, n) = _viewport.SelectionCenter();
		if (n > 0)
		{
			return c;
		}
		IReadOnlyList<MapItem> items = _viewport.SelectedMapItems;
		if (items.Count > 0)
		{
			Vector3 sum = Vector3.Zero;
			foreach (MapItem i in items)
			{
				sum += (i.BoundsMin + i.BoundsMax) * 0.5f;
			}
			return sum / items.Count;
		}
		return null;
	}

	/// <summary>Unity GameObject > Align View to Selected: the scene camera takes the active object's position and facing (+Z).</summary>
	private void AlignViewToSelected()
	{
		if (_viewport == null)
		{
			return;
		}
		Spawner? s = _document.Selected;
		if (s != null)
		{
			Vector3 f = Vector3.Transform(Vector3.UnitZ, s.EffectiveRotationQuaternion);
			if (MathF.Abs(f.Y) > 0.999f)
			{
				f = new Vector3(0.001f, f.Y, 0.001f);
			}
			_viewport.CameraController.PlaceAt(new Location(s.Position.X, s.Position.Y, s.Position.Z), f);
			return;
		}
		if (SelectionPivot() is Vector3 p)
		{
			_viewport.CameraController.LookAtPoint(new Location(p.X, p.Y, p.Z));
		}
	}

	/// <summary>Unity "Rename New Objects": the new object starts in Hierarchy rename mode (Preferences RenameNewObjects).</summary>
	private void RenameNew()
	{
		if (!_settings.RenameNewObjects || _unityHierarchy == null || _document.Selected == null)
		{
			return;
		}
		Dispatcher.BeginInvoke(DispatcherPriority.Background, (Action)(() =>
		{
			ShowPanel("hierarchy");
			_unityHierarchy?.BeginRenameSelection();
		}));
	}

	/// <summary>Unity GameObject > Align With View (Ctrl+Shift+F): the selection takes the scene camera's position and facing (+Z = view direction).</summary>
	private void AlignWithView()
	{
		if (_viewport == null || _document.Selection.Count == 0)
		{
			return;
		}
		var (pos, fwd) = _viewport.CameraController.ViewPose();
		Quaternion q = LookRotation(fwd);
		List<Spawner> sel = _document.Selection.ToList();
		var before = sel.Select(s => (s, s.Position, s.RotationEuler, s.Scale, s.SourceRotationQuaternion)).ToList();
		foreach (Spawner s in sel)
		{
			s.Position = pos;
			s.RotationEuler = EulerMath.QuaternionToEulerDegrees(q);
			s.SourceRotationQuaternion = q;
			_document.NotifyChanged(s);
		}
		_document.RecordTransformEdits(before);
		Log.Info($"Aligned {sel.Count} object(s) with the view.");
	}

	private static Quaternion LookRotation(Vector3 forward)
	{
		Vector3 f = Vector3.Normalize(forward);
		Vector3 up = MathF.Abs(f.Y) > 0.999f ? Vector3.UnitZ : Vector3.UnitY;
		Vector3 r = Vector3.Normalize(Vector3.Cross(up, f));
		Vector3 u = Vector3.Cross(f, r);
		Matrix4x4 m = new Matrix4x4(r.X, r.Y, r.Z, 0, u.X, u.Y, u.Z, 0, f.X, f.Y, f.Z, 0, 0, 0, 0, 1);
		return Quaternion.Normalize(Quaternion.CreateFromRotationMatrix(m));
	}

	private void ShowCameraSettings()
	{
		if (_viewport == null)
		{
			return;
		}
		if (_camWin != null && _camWin.IsLoaded)
		{
			_camWin.Activate();
			return;
		}
		_camWin = new CameraSettingsWindow(this, _settings, _viewport.CameraController);
		_camWin.Closed += (_, _) => _camWin = null;
		_camWin.Show();
	}

	// ------------------------------------------------------------------ grid and snap

	private void ScaleGridSize(float k)
	{
		float v = Math.Clamp(_settings.TranslationSnap * k, 0.001f, 100f);
		_settings.TranslationSnap = MathF.Round(v, 4);
		_settings.Save();
		_viewport?.ApplySnapping();
		UpdateUnityToolbar();
		_overlay?.Surface.ShowNotice($"Grid size {_settings.TranslationSnap:0.###} m");
	}

	/// <summary>Unity Ctrl+\ Push to Grid: every selected object to the nearest grid point (move increment, world grid, all axes). One undo step.</summary>
	private void PushSelectionToGrid()
	{
		List<Spawner> sel = _document.Selection.ToList();
		float g = MathF.Max(_settings.TranslationSnap, 0.001f);
		if (sel.Count == 0)
		{
			return;
		}
		var before = sel.Select(s => (s, s.Position, s.RotationEuler, s.Scale, s.SourceRotationQuaternion)).ToList();
		int moved = 0;
		foreach (Spawner s in sel)
		{
			Vector3 p = s.Position;
			Vector3 n = new Vector3(MathF.Round(p.X / g) * g, MathF.Round(p.Y / g) * g, MathF.Round(p.Z / g) * g);
			if ((n - p).LengthSquared() > 1E-10f)
			{
				s.Position = n;
				_document.NotifyChanged(s);
				moved++;
			}
		}
		if (moved > 0)
		{
			_document.RecordTransformEdits(before);
		}
		_overlay?.Surface.ShowNotice($"Pushed {moved} object(s) to the {g:0.###} m grid");
	}

	// ------------------------------------------------------------------ create / parent

	private Spawner NewEmpty(Vector3 at)
	{
		Spawner s = SpawnerPresets.PositionMarker(at, name => _document.GenerateSpawnerName(name));
		s.Position = at;
		return s;
	}

	private void CreateEmptyChild()
	{
		Spawner? parent = _document.Selected;
		if (parent == null)
		{
			CreateFromHierarchy("empty");
			return;
		}
		Spawner c = NewEmpty(parent.Position);
		c.Parent = parent;
		RunWithTicksSuspended(() =>
		{
			_document.AddSpawner(c);
			_document.Select(c);
		});
		_unityHierarchy?.RebuildNow();
		Log.Info($"Created '{c.SpawnerName}' under '{parent.SpawnerName}'.");
	}

	private void CreateEmptyParent()
	{
		List<Spawner> sel = _document.Selection.ToList();
		if (sel.Count == 0)
		{
			CreateFromHierarchy("empty");
			return;
		}
		Vector3 c = sel.Aggregate(Vector3.Zero, (a, s) => a + s.Position) / sel.Count;
		Spawner? common = sel.All(s => s.Parent == sel[0].Parent) ? sel[0].Parent : null;
		int mark = _document.Undo.UndoCount;
		Spawner p = NewEmpty(c);
		p.Parent = common;
		RunWithTicksSuspended(() =>
		{
			_document.AddSpawner(p);
			List<(Spawner, Spawner)> undo = new List<(Spawner, Spawner)>();
			foreach (Spawner s in sel)
			{
				if (_document.WouldCreateParentCycle(s, p))
				{
					continue;
				}
				Spawner before = s.Clone();
				s.Parent = p;
				undo.Add((s, before));
			}
			if (undo.Count > 0)
			{
				_document.RecordSnapshotEdits(undo, "Parent to new empty");
				foreach (var (s, _) in undo)
				{
					_document.NotifyChanged(s);
				}
			}
			_document.Undo.MergeSince(mark, "Create Empty Parent");
			_document.Select(p);
		});
		_unityHierarchy?.RebuildNow();
		Log.Info($"Created parent '{p.SpawnerName}' for {sel.Count} object(s) (world positions kept).");
	}

	private void PasteAsChild()
	{
		Spawner? target = _document.Selected;
		if (target == null)
		{
			PasteSpawners_Click(this, null!);
			return;
		}
		int mark = _document.Undo.UndoCount;
		HashSet<Spawner> had = new HashSet<Spawner>(_document.Spawners);
		PasteSpawners_Click(this, null!);
		List<Spawner> pasted = _document.Spawners.Where(s => !had.Contains(s)).ToList();
		if (pasted.Count == 0)
		{
			return;
		}
		HashSet<Spawner> ps = new HashSet<Spawner>(pasted);
		List<(Spawner, Spawner)> undo = new List<(Spawner, Spawner)>();
		foreach (Spawner s in pasted.Where(s => s.Parent == null || !ps.Contains(s.Parent)))
		{
			Spawner before = s.Clone();
			s.Parent = target;
			undo.Add((s, before));
		}
		if (undo.Count > 0)
		{
			_document.RecordSnapshotEdits(undo, "Paste as child");
			foreach (var (s, _) in undo)
			{
				_document.NotifyChanged(s);
			}
		}
		_document.Undo.MergeSince(mark, $"Paste {pasted.Count} as child of '{target.SpawnerName}'");
		_unityHierarchy?.RebuildNow();
	}

	// ------------------------------------------------------------------ maximize, overlays, layouts

	private void ToggleMaximizeScene()
	{
		if (_dock?.Layout == null)
		{
			return;
		}
		if (_maximizedHidden != null)
		{
			foreach (LayoutAnchorable a in _maximizedHidden)
			{
				if (a.IsHidden)
				{
					a.Show();
				}
			}
			_maximizedHidden = null;
			_layoutBeforeMaximize = null;
			return;
		}
		try
		{
			StringWriter sw = new StringWriter();
			new XmlLayoutSerializer(_dock).Serialize(sw);
			_layoutBeforeMaximize = sw.ToString();
		}
		catch
		{
			_layoutBeforeMaximize = null;
		}
		_maximizedHidden = _dock.Layout.Descendents().OfType<LayoutAnchorable>().Where(a => !a.IsHidden && !a.IsFloating && !a.IsAutoHidden && a.CanHide).ToList();
		foreach (LayoutAnchorable a in _maximizedHidden)
		{
			a.Hide();
		}
		_overlay?.Surface.ShowNotice("Scene maximized (" + Chord("scene.maximize") + " restores)");
	}

	public bool SceneMaximized => _maximizedHidden != null;

	private void ShowOverlayMenu()
	{
		ContextMenu m = new ContextMenu { PlacementTarget = SceneView, Placement = PlacementMode.MousePoint };
		m.Items.Add(new MenuItem { Header = "Overlays", IsEnabled = false, FontWeight = FontWeights.Bold });
		void Toggle(string header, bool on, Action flip)
		{
			MenuItem mi = new MenuItem { Header = header, IsCheckable = true, IsChecked = on };
			mi.Click += (_, _) => flip();
			m.Items.Add(mi);
		}
		if (_toolsOverlay != null)
		{
			Toggle("Tools", _toolsOverlay.Wanted, () => _toolsOverlay.Wanted = !_toolsOverlay.Wanted);
		}
		if (_placeOverlay != null)
		{
			Toggle("Place", _placeOverlay.Wanted, () => _placeOverlay.Wanted = !_placeOverlay.Wanted);
		}
		void ButtonToggle(string header, Button? b, bool on)
		{
			if (b != null)
			{
				Toggle(header, on, () => b.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent)));
			}
		}
		ButtonToggle("Name Labels", _labelsBtn, _settings.ShowNameLabels);
		ButtonToggle("Collision", _collisionBtn, _settings.ShowCollisionOverlay);
		ButtonToggle("Ground Grid", _gridBtn, _settings.ShowGroundGrid);
		m.Items.Add(new Separator());
		MenuItem all = new MenuItem { Header = "Hide All Overlays" };
		all.Click += (_, _) =>
		{
			bool show = !(_toolsOverlay?.Wanted ?? true);
			if (_toolsOverlay != null) _toolsOverlay.Wanted = show;
			if (_placeOverlay != null) _placeOverlay.Wanted = show;
		};
		if (!(_toolsOverlay?.Wanted ?? true))
		{
			all.Header = "Show All Overlays";
		}
		m.Items.Add(all);
		m.IsOpen = true;
	}

	private string LayoutsDir => Path.Combine(AppPaths.BaseDirectory, "layouts");

	private void SaveNamedLayout()
	{
		string? name = PromptText("Save Layout", "Layout name:", "My Layout");
		if (string.IsNullOrWhiteSpace(name) || _dock == null)
		{
			return;
		}
		string safe = string.Concat(name.Trim().Select(ch => Path.GetInvalidFileNameChars().Contains(ch) ? '_' : ch));
		try
		{
			Directory.CreateDirectory(LayoutsDir);
			new XmlLayoutSerializer(_dock).Serialize(Path.Combine(LayoutsDir, safe + ".xml"));
			Log.Info($"Layout '{safe}' saved (Window > Layouts > Saved Layouts).");
		}
		catch (Exception ex)
		{
			Log.Warn("Layout could not be saved: " + ex.Message);
		}
	}

	private void FillNamedLayouts(MenuItem named)
	{
		named.Items.Clear();
		string[] files = Directory.Exists(LayoutsDir) ? Directory.GetFiles(LayoutsDir, "*.xml") : Array.Empty<string>();
		if (files.Length == 0)
		{
			named.Items.Add(new MenuItem { Header = "(none)", IsEnabled = false });
			return;
		}
		foreach (string f in files.OrderBy(x => x))
		{
			string path = f;
			MenuItem mi = new MenuItem { Header = Path.GetFileNameWithoutExtension(f) };
			mi.Click += (_, _) => LoadNamedLayout(path);
			named.Items.Add(mi);
		}
	}

	private void LoadNamedLayout(string path)
	{
		if (_dock == null)
		{
			return;
		}
		if (_maximizedHidden != null)
		{
			_maximizedHidden = null;
			_layoutBeforeMaximize = null;
		}
		string backup = Path.Combine(AppPaths.BaseDirectory, "layout-unityman-before-load.xml");
		try
		{
			new XmlLayoutSerializer(_dock).Serialize(backup);
		}
		catch
		{
		}
		DetachDockContents();
		bool ok = false;
		try
		{
			XmlLayoutSerializer ser = new XmlLayoutSerializer(_dock);
			HashSet<string> seen = new HashSet<string>();
			ser.LayoutSerializationCallback += (_, e) =>
			{
				string? id = e.Model.ContentId;
				if (id != null && _dockContents.TryGetValue(id, out FrameworkElement? c) && seen.Add(id))
				{
					e.Content = c;
					if (e.Model is LayoutAnchorable a)
					{
						a.CanClose = false;
					}
					if (e.Model is LayoutDocument d)
					{
						d.CanClose = false;
						d.CanFloat = false;
					}
				}
				else
				{
					e.Cancel = true;
				}
			};
			ser.Deserialize(path);
			ok = _dock.Layout.Descendents().OfType<LayoutDocument>().Any(d => d.ContentId == "scene" && !d.IsFloating && d.Content != null);
		}
		catch (Exception ex)
		{
			Log.Warn("Layout could not be loaded: " + ex.Message);
		}
		if (!ok)
		{
			Log.Warn("Saved layout is incomplete - default layout used.");
			ApplyDefaultLayout();
		}
		else
		{
			Log.Info("Layout '" + Path.GetFileNameWithoutExtension(path) + "' loaded.");
		}
	}

	private string? PromptText(string title, string label, string initial)
	{
		Window w = new Window { SizeToContent = SizeToContent.WidthAndHeight, ResizeMode = ResizeMode.NoResize };
		UnityManUiAccess.Prepare(w, this, title);
		StackPanel sp = new StackPanel { Margin = new Thickness(12), MinWidth = 300 };
		sp.Children.Add(new TextBlock { Text = label, Foreground = U.B(U.Text), Margin = new Thickness(0, 0, 0, 4) });
		TextBox tb = new TextBox { Text = initial };
		sp.Children.Add(tb);
		StackPanel btns = new StackPanel { Orientation = System.Windows.Controls.Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 10, 0, 0) };
		Button ok = new Button { Content = "Save", Width = 80, IsDefault = true, Margin = new Thickness(0, 0, 6, 0) };
		Button cancel = new Button { Content = "Cancel", Width = 80, IsCancel = true };
		ok.Click += (_, _) => w.DialogResult = true;
		btns.Children.Add(ok);
		btns.Children.Add(cancel);
		sp.Children.Add(btns);
		w.Content = sp;
		w.Loaded += (_, _) =>
		{
			tb.SelectAll();
			tb.Focus();
		};
		return w.ShowDialog() == true ? tb.Text : null;
	}

	// ------------------------------------------------------------------ windows: search, undo history, shortcuts

	private void ShowSearch()
	{
		if (_searchWin != null && _searchWin.IsLoaded)
		{
			_searchWin.Activate();
			return;
		}
		_searchWin = new SearchWindow(this, RunSearch);
		_searchWin.Closed += (_, _) => _searchWin = null;
		_searchWin.Show();
	}

	private void ShowUndoHistory()
	{
		if (_undoWin != null && _undoWin.IsLoaded)
		{
			_undoWin.Activate();
			return;
		}
		_undoWin = new UndoHistoryWindow(this, _document.Undo, () => Undo_Click(this, null!), () => Redo_Click(this, null!));
		_undoWin.Closed += (_, _) => _undoWin = null;
		_undoWin.Show();
	}

	private void ShowShortcutsManager()
	{
		if (_shortcuts == null)
		{
			return;
		}
		if (_shortcutsWin != null && _shortcutsWin.IsLoaded)
		{
			_shortcutsWin.Activate();
			return;
		}
		_shortcutsWin = new ShortcutsManagerWindow(this, _shortcuts);
		_shortcutsWin.Closed += (_, _) => _shortcutsWin = null;
		_shortcutsWin.Show();
	}

	/// <summary>Search window query: "h:" hierarchy, "p:" project, "m:" menus / commands; the other tokens are ANDed substrings.</summary>
	private List<SearchHit> RunSearch(string query)
	{
		string? prov = null;
		List<string> terms = new List<string>();
		foreach (string tok in (query ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries))
		{
			string t = tok;
			if (t.Length >= 2 && t[1] == ':' && "hpm".IndexOf(char.ToLowerInvariant(t[0])) >= 0)
			{
				prov = char.ToLowerInvariant(t[0]).ToString();
				t = t.Substring(2);
			}
			if (t.Length > 0)
			{
				terms.Add(t);
			}
		}
		bool Match(params string?[] fields) => terms.All(t => fields.Any(f => f != null && f.Contains(t, StringComparison.OrdinalIgnoreCase)));
		List<SearchHit> hits = new List<SearchHit>();
		bool empty = terms.Count == 0;
		if (prov is null or "h")
		{
			int n = 0;
			foreach (Spawner s in _document.Spawners)
			{
				if (n >= (empty ? 40 : 150))
				{
					break;
				}
				if (Match(s.SpawnerName, s.ProcessType.ToString(), s.ArtGroup))
				{
					Spawner ss = s;
					hits.Add(new SearchHit
					{
						Provider = "Hierarchy",
						Title = s.SpawnerName,
						Detail = s.ProcessType + (string.IsNullOrEmpty(s.ArtGroup) ? "" : " · " + s.ArtGroup),
						Run = () =>
						{
							_document.Select(ss);
							_viewport?.FrameSelected();
						}
					});
					n++;
				}
			}
			if (!empty && _viewport != null)
			{
				int k = 0;
				foreach (MapItem it in _viewport.MapItems)
				{
					if (k >= 80)
					{
						break;
					}
					if (Match(it.Name, Path.GetFileNameWithoutExtension(it.Source)))
					{
						MapItem ii = it;
						hits.Add(new SearchHit
						{
							Provider = "Level",
							Title = it.Name,
							Detail = Path.GetFileNameWithoutExtension(it.Source),
							Run = () =>
							{
								_document.Select(null);
								_viewport.SelectMapItem(ii, frame: true);
							}
						});
						k++;
					}
				}
			}
		}
		if ((prov is null or "p") && _project != null && (!empty || prov == "p"))
		{
			int n = 0;
			foreach (AssetEntry a in _project.AllAssets)
			{
				if (n >= 100)
				{
					break;
				}
				if (Match(a.Name, a.Category, a.Id, a.Folder))
				{
					string id = a.Id;
					hits.Add(new SearchHit
					{
						Provider = "Project",
						Title = a.Name,
						Detail = a.Folder,
						Run = () => PlaceAsset(id, null),
						AltRun = id.StartsWith("art:", StringComparison.Ordinal) ? () => ApplyArtGroupToSelection(id.Substring(4)) : null
					});
					n++;
				}
			}
		}
		hits.AddRange(DesignSearchHits(prov, terms));   // design-tools fork (MainWindow.DesignTools.cs): mode actions + design tools first
		if (prov is null or "m")
		{
			HashSet<string> seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
			if (_shortcuts != null)
			{
				foreach (ShortcutCommand c in _shortcuts.Commands)
				{
					if (Match(c.Name, c.Category) && seen.Add(c.Name))
					{
						ShortcutCommand cc = c;
						hits.Add(new SearchHit
						{
							Provider = "Command",
							Title = c.Category + " / " + c.Name,
							Detail = c.Binding.ToString(),
							Run = () =>
							{
								if (cc.CanRun == null || cc.CanRun())
								{
									cc.Run();
								}
							}
						});
					}
				}
			}
			if (Content is Grid root && FindVisualOrLogical<Menu>(root) is Menu menu)
			{
				foreach (var (path, mi) in MenuLeaves(menu.Items, ""))
				{
					string title = path;
					string leaf = path.Substring(path.LastIndexOf('/') + 1);
					if (hits.Count > 400 || !Match(path, mi.InputGestureText) || !seen.Add(leaf))
					{
						continue;
					}
					MenuItem m = mi;
					hits.Add(new SearchHit
					{
						Provider = "Menu",
						Title = title,
						Detail = mi.InputGestureText ?? "",
						Run = () =>
						{
							if (m.Command != null && m.Command.CanExecute(m.CommandParameter))
							{
								m.Command.Execute(m.CommandParameter);
							}
							else
							{
								m.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
							}
						}
					});
				}
			}
		}
		return hits;
	}

	private static IEnumerable<(string Path, MenuItem Item)> MenuLeaves(ItemCollection items, string prefix)
	{
		foreach (object o in items)
		{
			if (o is not MenuItem mi || !mi.IsEnabled)
			{
				continue;
			}
			string h = (mi.Header switch
			{
				string s => s,
				TextBlock tb => tb.Text,
				_ => ""
			}).Replace("_", "");
			string path = prefix.Length == 0 ? h : prefix + "/" + h;
			if (mi.Items.Count > 0 && mi.Items.OfType<MenuItem>().Any())
			{
				foreach (var leaf in MenuLeaves(mi.Items, path))
				{
					yield return leaf;
				}
			}
			else if (h.Length > 0 && !h.StartsWith("(", StringComparison.Ordinal))
			{
				yield return (path, mi);
			}
		}
	}

	// ------------------------------------------------------------------ scene right click: context menu + selection piercing menu

	/// <summary>Polled (15 ms): a right click without drag over the scene opens the Scene view context menu (Unity); Ctrl+right click opens the
	/// selection piercing menu (every object under the cursor), Ctrl+Shift+right click adds the picked one to the selection.
	/// Polling instead of mouse events: the scene is a native render window.</summary>
	private void PollSceneRightClick()
	{
		if (_viewport == null || !IsActive)
		{
			_rmbWasDown = false;
			return;
		}
		bool down = Mouse.RightButton == MouseButtonState.Pressed;
		Point p = Mouse.GetPosition(SceneView);
		bool over = p.X >= 0 && p.Y >= 0 && p.X < SceneView.ActualWidth && p.Y < SceneView.ActualHeight;
		if (down && !_rmbWasDown)
		{
			_rmbWasDown = true;
			_rmbMoved = !over || Keyboard.Modifiers.HasFlag(ModifierKeys.Alt);   // Alt+RMB = zoom
			_rmbDownAt = p;
			_rmbDownTime = DateTime.UtcNow;
			_rmbDownMods = Keyboard.Modifiers;
			return;
		}
		if (down)
		{
			if ((p - _rmbDownAt).Length > 4 || Keyboard.IsKeyDown(Key.W) || Keyboard.IsKeyDown(Key.A) || Keyboard.IsKeyDown(Key.S) || Keyboard.IsKeyDown(Key.D) || Keyboard.IsKeyDown(Key.Q) || Keyboard.IsKeyDown(Key.E))
			{
				_rmbMoved = true;
			}
			return;
		}
		if (!_rmbWasDown)
		{
			return;
		}
		_rmbWasDown = false;
		if (!_rmbMoved && over && (DateTime.UtcNow - _rmbDownTime).TotalMilliseconds <= 450 && (_colMode || _geoMode || _pxMode) && !_stagePreview)
		{
			ShowModeContextMenu(_rmbDownAt);   // design tools: the mode's actions (MainWindow.DesignTools.cs)
			return;
		}
		if (_rmbMoved || !over || (DateTime.UtcNow - _rmbDownTime).TotalMilliseconds > 450 || _colMode || _geoMode || _edgeMode || _pxMode || _stagePreview || _armed != null)
		{
			return;
		}
		if (_rmbDownMods.HasFlag(ModifierKeys.Control))
		{
			ShowPiercingMenu(_rmbDownAt, _rmbDownMods.HasFlag(ModifierKeys.Shift));
		}
		else
		{
			ShowSceneContextMenu(_rmbDownAt);
		}
	}

	private static string NameOf(object o) => o switch
	{
		Spawner s => s.SpawnerName,
		MapItem m => m.Name,
		_ => o.ToString() ?? "?"
	};

	private void ShowPiercingMenu(Point at, bool add)
	{
		if (_viewport == null)
		{
			return;
		}
		List<object> stack = _viewport.RaycastAll((int)at.X, (int)at.Y);
		ContextMenu m = new ContextMenu { PlacementTarget = SceneView, Placement = PlacementMode.MousePoint };
		if (stack.Count == 0)
		{
			m.Items.Add(new MenuItem { Header = "Nothing under the cursor", IsEnabled = false });
		}
		foreach (object o in stack.Take(40))
		{
			object oo = o;
			MenuItem mi = new MenuItem { Header = (o is MapItem ? "▣ " : "● ") + NameOf(o), InputGestureText = o is MapItem mi2 ? Path.GetFileNameWithoutExtension(mi2.Source) : ((Spawner)o).ProcessType.ToString() };
			mi.Click += (_, _) => PickObject(oo, add);
			m.Items.Add(mi);
		}
		m.IsOpen = true;
	}

	private void PickObject(object o, bool add)
	{
		if (o is Spawner s)
		{
			if (add)
			{
				List<Spawner> l = _document.Selection.ToList();
				if (!l.Contains(s))
				{
					l.Add(s);
				}
				_document.SelectMany(l, s);
			}
			else
			{
				_document.Select(s);
			}
		}
		else if (o is MapItem it && _viewport != null)
		{
			if (add)
			{
				_viewport.ToggleMapItem(it);
			}
			else
			{
				_document.Select(null);
				_viewport.SelectMapItem(it);
			}
		}
	}

	private void ShowSceneContextMenu(Point at)
	{
		if (_viewport == null)
		{
			return;
		}
		// right click on an object while nothing is selected selects it first (so the menu acts on it)
		if (_document.Selection.Count == 0 && _viewport.SelectedMapItems.Count == 0)
		{
			List<object> stack = _viewport.RaycastAll((int)at.X, (int)at.Y);
			if (stack.Count > 0)
			{
				PickObject(stack[0], false);
			}
		}
		bool hasSel = _document.Selection.Count > 0;
		bool anySel = hasSel || _viewport.SelectedMapItems.Count > 0;
		ContextMenu m = new ContextMenu { PlacementTarget = SceneView, Placement = PlacementMode.MousePoint };
		void Add(string header, string gesture, Action a, bool enabled = true)
		{
			MenuItem mi = new MenuItem { Header = header, InputGestureText = gesture, IsEnabled = enabled };
			mi.Click += (_, _) => a();
			m.Items.Add(mi);
		}
		void AddCmd(string id, bool enabled = true)
		{
			ShortcutCommand? c = _shortcuts?.Find(id);
			if (c != null)
			{
				Add(c.Name, c.Binding.ToString(), () =>
				{
					if (c.CanRun == null || c.CanRun())
					{
						c.Run();
					}
				}, enabled && (c.CanRun == null || c.CanRun()));
			}
		}
		string title = hasSel ? (_document.Selection.Count == 1 ? _document.Selection[0].SpawnerName : $"{_document.Selection.Count} objects") : _viewport.SelectedMapItem?.Name ?? "Scene";
		m.Items.Add(new MenuItem { Header = title, IsEnabled = false, FontWeight = FontWeights.Bold });
		AddCmd("go.cut", hasSel);
		Add("Copy", "Ctrl+C", () => CopySelection_Click(this, null!), hasSel);
		Add("Paste", "Ctrl+V", () => PasteSpawners_Click(this, null!));
		AddCmd("go.pastechild", hasSel);
		Add("Duplicate", "Ctrl+D", () =>
		{
			if (!hasSel && _viewport.SelectedMapItem != null)
			{
				OnMapAction("convertprop", _viewport.SelectedMapItem);
			}
			else
			{
				Duplicate_Click(this, null!);
			}
		}, anySel);
		Add("Delete", "Delete", () => Delete_Click(this, null!), hasSel);
		m.Items.Add(new Separator());
		(int X, int Y) px = ((int)at.X, (int)at.Y);
		Add("Create Empty Here", "", () =>
		{
			Vector3 pos = _viewport.GetPlacementPosition(px);
			Spawner s = NewEmpty(pos);
			RunWithTicksSuspended(() =>
			{
				_document.AddSpawner(s);
				_document.Select(s);
			});
			RenameNew();
		});
		AddCmd("go.emptychild", hasSel);
		AddCmd("go.emptyparent", hasSel);
		m.Items.Add(new Separator());
		AddCmd("scene.frame", anySel);
		AddCmd("scene.lockview", anySel);
		AddCmd("go.movetoview", hasSel);
		AddCmd("go.alignwithview", hasSel);
		AddCmd("scene.alignviewsel", anySel);
		AddCmd("go.surface", hasSel);
		AddCmd("grid.push", hasSel);
		m.Items.Add(new Separator());
		ShortcutCommand? iso = _shortcuts?.Find("scene.isolate");
		Add(_isolation != null ? "Exit Isolation View" : "Isolate Selection", iso?.Binding.ToString() ?? "", ToggleIsolation, anySel || _isolation != null);
		AddCmd("scene.hide", anySel);
		AddCmd("scene.pick", anySel);
		AddCmd("go.selectchildren", hasSel);
		m.Items.Add(new Separator());
		Add("Select Objects Under Cursor...", "Ctrl+Right click", () => ShowPiercingMenu(at, false));
		m.IsOpen = true;
	}
}

/// <summary>Small access shim so MainWindow can use the window preparation of the Unity windows.</summary>
internal static class UnityManUiAccess
{
	public static void Prepare(Window w, Window owner, string title)
	{
		w.Owner = owner;
		w.Title = title;
		w.WindowStartupLocation = WindowStartupLocation.CenterOwner;
		w.ShowInTaskbar = false;
		w.Background = U.B(U.Panel);
		w.Foreground = U.B(U.Text);
	}
}
