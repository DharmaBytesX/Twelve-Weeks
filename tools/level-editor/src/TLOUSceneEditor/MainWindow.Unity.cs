using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using AvalonDock;
using AvalonDock.Layout;
using AvalonDock.Layout.Serialization;
using Egodystonic.TinyFFR.World;
using Microsoft.Win32;
using Newtonsoft.Json;
using TLOUSceneEditor.Core;
using TLOUSceneEditor.Editing;
using TLOUSceneEditor.UI;
using TLOUSceneEditor.Unity;
using TLOUSceneEditor.Viewport;

namespace TLOUSceneEditor;

/// <summary>Unity-style shell: docking layout, unified hierarchy, inspector sections, project / console panels, scene toolbar + overlay,
/// save / autosave / dirty marker, extra shortcuts.</summary>
public partial class MainWindow
{
	private const string LayoutFileName = "layout-unity-v1.xml";

	private DockingManager? _dock;
	private HierarchyPanel? _unityHierarchy;
	private ConsolePanel? _console;
	private ProjectPanel? _project;
	private InspectorUnity? _inspectorUnity;
	private SceneOverlayWindow? _overlay;
	private DockPanel? _scenePanel;
	private FrameworkElement? _sceneHostElement;
	private Border? _warnBar;
	private TextBlock? _warnText;
	private TextBlock? _sceneStatus;
	private Button? _handBtn;
	private Button? _moveBtn;
	private Button? _rotBtn;
	private Button? _scaleBtn;
	private Button? _orientBtn;
	private Button? _snapBtn;
	private Button? _labelsBtn;
	private Button? _collisionBtn;
	private Button? _otherCollBtn;
	private Button? _gridBtn;
	private Button? _orthoBtn;

	private Button? _drawBtn;
	private Button? _speedBtn;
	private readonly Dictionary<string, FrameworkElement> _dockContents = new Dictionary<string, FrameworkElement>();
	private readonly Dictionary<string, string> _dockTitles = new Dictionary<string, string>();
	private readonly Dictionary<string, string> _importedPaths = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
	private string? _savePath;
	private object? _savedTop;
	private bool _dirtyFlag;
	private string _baseTitle = "Twelve Weeks Level Editor";
	private DispatcherTimer? _autosaveTimer;
	private DispatcherTimer? _unityTick;
	private readonly Queue<string> _importQueue = new Queue<string>();
	private bool _importRunning;
	private int _importTotal;
	private int _importDone;

	// ------------------------------------------------------------------ layout

	private void BuildUnityLayout()
	{
		try
		{
			_baseTitle = Title;
			if (!(Content is Grid root))
			{
				Log.Warn("Unity layout: unexpected window content - classic layout kept.");
				return;
			}
			Grid? content = root.Children.OfType<Grid>().FirstOrDefault(g => Grid.GetRow(g) == 2 && g.ColumnDefinitions.Count >= 5);
			if (content == null)
			{
				Log.Warn("Unity layout: content grid not found - classic layout kept.");
				return;
			}
			FrameworkElement sceneHost = (FrameworkElement)SceneView.Parent;
			_sceneHostElement = sceneHost;
			FrameworkElement sceneBorder = (sceneHost.Parent as FrameworkElement) ?? sceneHost;
			GroupBox? propsBox = Properties.Parent as GroupBox;
			GroupBox? outlinerBox = FindAncestor<GroupBox>(OutlinerList);
			content.Children.Clear();
			content.ColumnDefinitions.Clear();
			Detach(NavPanel);
			Detach(RegionPanel);
			if (outlinerBox != null)
			{
				Detach(outlinerBox);
			}
			if (propsBox != null)
			{
				propsBox.Content = null;
			}
			foreach (FrameworkElement fe in new FrameworkElement[] { NavPanel, RegionPanel })
			{
				Grid.SetRow(fe, 0);
				fe.Height = double.NaN;
				fe.MaxHeight = double.PositiveInfinity;
				fe.VerticalAlignment = VerticalAlignment.Stretch;
				fe.Margin = new Thickness(2);
			}
			NavMeshList.MaxHeight = double.PositiveInfinity;
			RegionList.MaxHeight = double.PositiveInfinity;
			ControlsPanel.Visibility = Visibility.Collapsed;
			Properties.Margin = new Thickness(4);

			// scene document: Unity scene toolbar + warning bar + the viewport
			Detach(sceneBorder);
			_scenePanel = new DockPanel { LastChildFill = true };
			Border tb = BuildUnitySceneToolbar();   // Unity 6 scene toolbar; tools + Place are floating overlays (MainWindow.UnityLook.cs)
			DockPanel.SetDock(tb, Dock.Top);
			_scenePanel.Children.Add(tb);
			_placePanel = BuildPlaceOverlay();
			_warnBar = BuildWarnBar();
			DockPanel.SetDock(_warnBar, Dock.Top);
			_scenePanel.Children.Add(_warnBar);
			_scenePanel.Children.Add(sceneBorder);

			_unityHierarchy = new HierarchyPanel();
			_unityHierarchy.FilterTextChanged += OnSceneFilterText;
			_console = new ConsolePanel();
			_project = new ProjectPanel();

			Register("hierarchy", "Hierarchy", _unityHierarchy);
			Register("scene", "Scene", _scenePanel);
			// Unity: a Project asset shows in the Inspector (with its preview); a scene selection brings the object Inspector back
			_assetInspector = new AssetInspector { Visibility = Visibility.Collapsed };
			_inspectorHost = new Grid();
			_inspectorHost.Children.Add(Properties);
			_inspectorHost.Children.Add(_assetInspector);
			Register("inspector", "Inspector", _inspectorHost);
			Register("project", "Project", _project);
			Register("console", "Console", _console);
			Register("navmeshes", "Nav Meshes", NavPanel);
			Register("regions", "Regions", RegionPanel);
			if (outlinerBox != null)
			{
				outlinerBox.Margin = new Thickness(2);
				Register("spawnerlist", "Spawner List (classic)", outlinerBox);
			}

			_dock = new DockingManager
			{
				Theme = new AvalonDock.Themes.Vs2013DarkTheme(),
				AllowMixedOrientation = true
			};
			ApplyDockLook();
			Grid.SetColumnSpan(_dock, 1);
			content.Children.Add(_dock);
			if (!TryLoadLayout())
			{
				ApplyDefaultLayout();
			}
			AddUnityMenus(root);
			ApplyUnityChrome(root);
			Log.Info("Unity layout ready (Window > Layouts > Default resets it).");
		}
		catch (Exception ex)
		{
			Log.Error("Unity layout failed, classic layout kept: " + ex);
		}
	}

	private static T? FindAncestor<T>(DependencyObject d) where T : DependencyObject
	{
		for (DependencyObject? p = LogicalTreeHelper.GetParent(d); p != null; p = LogicalTreeHelper.GetParent(p))
		{
			if (p is T t)
			{
				return t;
			}
		}
		return null;
	}

	private static void Detach(FrameworkElement e)
	{
		switch (e.Parent)
		{
		case Panel p:
			p.Children.Remove(e);
			break;
		case Decorator d:
			d.Child = null;
			break;
		case ContentControl c:
			c.Content = null;
			break;
		}
	}

	private AssetInspector? _assetInspector;
	private Grid? _inspectorHost;

	private void ShowAssetInInspector(AssetEntry a)
	{
		if (_assetInspector == null)
		{
			return;
		}
		_assetInspector.Show(a, ProjectPanel.IconFor(a, 36));
		_assetInspector.Visibility = Visibility.Visible;
		Properties.Visibility = Visibility.Collapsed;
	}

	private void ShowObjectInspector()
	{
		if (_assetInspector != null && _assetInspector.Visibility == Visibility.Visible)
		{
			_assetInspector.Visibility = Visibility.Collapsed;
			Properties.Visibility = Visibility.Visible;
		}
	}

	private void Register(string id, string title, FrameworkElement content)
	{
		_dockContents[id] = content;
		_dockTitles[id] = title;
	}

	private string LayoutPath => Path.Combine(AppPaths.BaseDirectory, LayoutFileName);

	private LayoutAnchorable Anchorable(string id)
	{
		return new LayoutAnchorable
		{
			ContentId = id,
			Title = _dockTitles[id],
			Content = _dockContents[id],
			CanClose = false,
			CanHide = true,
			AutoHideWidth = 300,
			AutoHideHeight = 240
		};
	}

	private void DetachDockContents()
	{
		if (_dock?.Layout == null)
		{
			return;
		}
		foreach (LayoutContent c in _dock.Layout.Descendents().OfType<LayoutContent>().ToList())
		{
			c.Content = null;
		}
		foreach (LayoutAnchorable h in _dock.Layout.Hidden.ToList())
		{
			h.Content = null;
		}
	}

	/// <summary>Unity's default layout: Hierarchy left, Scene centre, Project + Console under them, Inspector right.</summary>
	private void ApplyDefaultLayout()
	{
		if (_dock == null)
		{
			return;
		}
		DetachDockContents();
		LayoutAnchorablePane left = new LayoutAnchorablePane { DockWidth = new GridLength(290) };
		left.Children.Add(Anchorable("hierarchy"));
		left.Children.Add(Anchorable("navmeshes"));
		left.Children.Add(Anchorable("regions"));
		LayoutAnchorable? classic = _dockContents.ContainsKey("spawnerlist") ? Anchorable("spawnerlist") : null;
		if (classic != null)
		{
			left.Children.Add(classic);
		}
		left.SelectedContentIndex = 0;
		LayoutDocument scene = new LayoutDocument { ContentId = "scene", Title = "Scene", Content = _dockContents["scene"], CanClose = false, CanFloat = false, CanMove = false };
		LayoutDocumentPane docs = new LayoutDocumentPane(scene);
		LayoutPanel top = new LayoutPanel { Orientation = Orientation.Horizontal };
		top.Children.Add(left);
		top.Children.Add(docs);
		LayoutAnchorablePane bottom = new LayoutAnchorablePane { DockHeight = new GridLength(230) };
		bottom.Children.Add(Anchorable("project"));
		bottom.Children.Add(Anchorable("console"));
		bottom.SelectedContentIndex = 0;
		LayoutPanel leftCol = new LayoutPanel { Orientation = Orientation.Vertical };
		leftCol.Children.Add(top);
		leftCol.Children.Add(bottom);
		LayoutAnchorablePane right = new LayoutAnchorablePane { DockWidth = new GridLength(360) };
		right.Children.Add(Anchorable("inspector"));
		LayoutPanel rootPanel = new LayoutPanel { Orientation = Orientation.Horizontal };
		rootPanel.Children.Add(leftCol);
		rootPanel.Children.Add(right);
		_dock.Layout = new LayoutRoot { RootPanel = rootPanel };
		classic?.Hide();
	}

	private bool TryLoadLayout()
	{
		if (_dock == null || !File.Exists(LayoutPath))
		{
			return false;
		}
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
			ser.Deserialize(LayoutPath);
			// every panel must exist and the scene must be a docked document
			bool ok = _dockContents.Keys.All(id => _dock.Layout.Descendents().OfType<LayoutContent>().Any(c => c.ContentId == id && c.Content != null) || _dock.Layout.Hidden.Any(h => h.ContentId == id && h.Content != null));
			LayoutDocument? sceneDoc = _dock.Layout.Descendents().OfType<LayoutDocument>().FirstOrDefault(d => d.ContentId == "scene");
			if (!ok || sceneDoc == null || sceneDoc.IsFloating)
			{
				Log.Warn("Saved layout is incomplete - default layout used.");
				return false;
			}
			Log.Info("Layout restored from " + LayoutFileName + ".");
			return true;
		}
		catch (Exception ex)
		{
			Log.Warn("Saved layout could not be restored (" + ex.Message + ") - default layout used.");
			return false;
		}
	}

	private void SaveLayout()
	{
		if (_dock == null)
		{
			return;
		}
		try
		{
			new XmlLayoutSerializer(_dock).Serialize(LayoutPath);
		}
		catch (Exception ex)
		{
			Log.Warn("Layout could not be saved: " + ex.Message);
		}
	}

	private LayoutAnchorable? FindAnchorable(string id)
	{
		if (_dock?.Layout == null)
		{
			return null;
		}
		return _dock.Layout.Descendents().OfType<LayoutAnchorable>().FirstOrDefault(a => a.ContentId == id) ?? _dock.Layout.Hidden.FirstOrDefault(a => a.ContentId == id);
	}

	private void ShowPanel(string id)
	{
		LayoutAnchorable? a = FindAnchorable(id);
		if (a == null)
		{
			return;
		}
		if (a.IsHidden)
		{
			a.Show();
		}
		a.IsSelected = true;
		a.IsActive = true;
	}

	// ------------------------------------------------------------------ menus

	private void AddUnityMenus(Grid root)
	{
		Menu? menu = FindVisualOrLogical<Menu>(root);
		if (menu == null)
		{
			return;
		}
		MenuItem? FindTop(string header) => menu.Items.OfType<MenuItem>().FirstOrDefault(m => ((m.Header as string) ?? "").Replace("_", "").Equals(header, StringComparison.OrdinalIgnoreCase));
		MenuItem Item(string header, string gesture, Action a)
		{
			MenuItem mi = new MenuItem { Header = header, InputGestureText = gesture };
			mi.Click += (_, _) => a();
			return mi;
		}
		MenuItem? file = FindTop("File");
		if (file != null)
		{
			file.Items.Insert(0, Item("Save Scene", "Ctrl+S", () => SaveScene(saveAs: false)));
			file.Items.Insert(1, Item("Save Scene As...", "Ctrl+Shift+S", () => SaveScene(saveAs: true)));
			file.Items.Insert(2, new Separator());
			file.Items.Insert(0, Item("Open Map...", "Ctrl+O", OpenMap_Click));
			file.Items.Insert(1, new Separator());
		}
		MenuItem? edit = FindTop("Edit");
		if (edit != null)
		{
			edit.Items.Add(new Separator());
			edit.Items.Add(Item("Rename", "F2", () => _unityHierarchy?.BeginRenameSelection()));
			edit.Items.Add(Item("Create Empty", "Ctrl+Shift+N", () => CreateFromHierarchy("empty")));
			edit.Items.Add(Item("Preferences...", "", OpenPreferences));
		}
		MenuItem window = new MenuItem { Header = "_Window" };
		MenuItem layouts = new MenuItem { Header = "Layouts" };
		layouts.Items.Add(Item("Default", "", () =>
		{
			ApplyDefaultLayout();
			Log.Info("Layout reset to Default.");
		}));
		layouts.Items.Add(Item("Save Current Layout", "", () =>
		{
			SaveLayout();
			Log.Info("Layout saved.");
		}));
		layouts.Items.Add(Item("Revert to Saved Layout", "", () =>
		{
			DetachDockContents();
			if (!TryLoadLayout())
			{
				ApplyDefaultLayout();
			}
		}));
		window.Items.Add(layouts);
		window.Items.Add(new Separator());
		foreach (var (id, gesture) in new[] { ("scene", "Ctrl+1"), ("hierarchy", "Ctrl+4"), ("inspector", "Ctrl+3"), ("project", "Ctrl+5"), ("console", "Ctrl+Shift+C"), ("navmeshes", ""), ("regions", ""), ("spawnerlist", "") })
		{
			if (!_dockTitles.ContainsKey(id))
			{
				continue;
			}
			string cid = id;
			window.Items.Add(Item(_dockTitles[id], gesture, () =>
			{
				if (cid == "scene")
				{
					SceneView.Focus();
				}
				else
				{
					ShowPanel(cid);
				}
			}));
		}
		window.Items.Add(new Separator());
		window.Items.Add(Item("Asset Viewer", "", OpenAssetViewer));   // SDK phase 1 (MainWindow.Sdk.cs, Unity/SdkAssetViewer.cs)
		MenuItem help = new MenuItem { Header = "_Help" };
		help.Items.Add(Item("Keyboard Shortcuts", "", () => new ShortcutsWindow(this).Show()));
		help.Items.Add(Item("Open Log Folder", "", () =>
		{
			try
			{
				System.Diagnostics.Process.Start("explorer.exe", AppPaths.LogDirectory);
			}
			catch
			{
			}
		}));
		AddMapMenu(menu);
		AddStageMenu(menu);
		AddDccMenu(menu);   // DCC bridge (MainWindow.Dcc.cs)
		menu.Items.Add(window);
		menu.Items.Add(help);
	}

	private static T? FindVisualOrLogical<T>(DependencyObject root) where T : DependencyObject
	{
		foreach (object o in LogicalTreeHelper.GetChildren(root))
		{
			if (o is T t)
			{
				return t;
			}
			if (o is DependencyObject d)
			{
				T? r = FindVisualOrLogical<T>(d);
				if (r != null)
				{
					return r;
				}
			}
		}
		return null;
	}

	// ------------------------------------------------------------------ scene toolbar / warning bar

	private Button ToolBtn(string glyph, string text, string tip, Action click)
	{
		StackPanel sp = new StackPanel { Orientation = Orientation.Horizontal };
		if (glyph.Length > 0)
		{
			sp.Children.Add(new TextBlock { Text = glyph, FontFamily = new FontFamily("Segoe MDL2 Assets"), FontSize = 12, VerticalAlignment = VerticalAlignment.Center });
		}
		if (text.Length > 0)
		{
			sp.Children.Add(new TextBlock { Text = text, Margin = new Thickness(glyph.Length > 0 ? 5 : 0, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center });
		}
		Button b = new Button { Content = sp, ToolTip = tip, Margin = new Thickness(1, 0, 1, 0), Padding = new Thickness(6, 2, 6, 2), MinWidth = 26 };
		if (TryFindResource("ToolButton") is Style st)
		{
			b.Style = st;
		}
		b.Click += (_, _) => click();
		return b;
	}

	private static UIElement Sep() => new Border { Width = 1, Background = new SolidColorBrush(Color.FromRgb(0x44, 0x44, 0x44)), Margin = new Thickness(5, 3, 5, 3) };

	private Border BuildSceneToolbar()
	{
		DockPanel dp = new DockPanel { LastChildFill = true };
		StackPanel left = new StackPanel { Orientation = Orientation.Horizontal };
		_handBtn = ToolBtn("", "", "Hand tool (Q): left drag pans", () => SetUnityTool(0));
		_moveBtn = ToolBtn("", "", "Move tool (W)", () => SetUnityTool(1));
		_rotBtn = ToolBtn("", "", "Rotate tool (E)", () => SetUnityTool(2));
		_scaleBtn = ToolBtn("", "", "Scale tool (R)", () => SetUnityTool(3));
		left.Children.Add(ToolBtn("", "Open Map", "Open a map as the scene (Ctrl+O): clears the scene, loads its markers + geometry", OpenMap_Click));
		left.Children.Add(Sep());
		left.Children.Add(_handBtn);
		left.Children.Add(_moveBtn);
		left.Children.Add(_rotBtn);
		left.Children.Add(_scaleBtn);
		left.Children.Add(Sep());
		_orientBtn = ToolBtn("", "Global", "Handle orientation Local / Global (X)", ToggleOrientation);
		left.Children.Add(_orientBtn);
		_snapBtn = ToolBtn("", "Snap", "Snapping (G); hold Ctrl while dragging to snap one drag. Right-click: increments", ToggleSnapping);
		_snapBtn.MouseRightButtonUp += (_, e) =>
		{
			OpenPreferences();
			e.Handled = true;
		};
		left.Children.Add(_snapBtn);
		DockPanel.SetDock(left, Dock.Left);
		dp.Children.Add(left);
		StackPanel right = new StackPanel { Orientation = Orientation.Horizontal };
		_labelsBtn = ToolBtn("", "Labels", "Name labels", () =>
		{
			_settings.ShowNameLabels = !_settings.ShowNameLabels;
			_settings.Save();
			_overlay?.Surface.Invalidate();
			UpdateUnityToolbar();
		});
		_gridBtn = ToolBtn("", "Grid", "Ground grid (256 m quad + axis bars at y = 0; off while a map is loaded)", () => SetGroundGrid(!_settings.ShowGroundGrid));
		_collisionBtn = ToolBtn("", "Collision", "Level collision wireframe (-phys.pak; pipeline output first, so placed collision boxes / seals show)", () => SetCollisionOverlay(!_settings.ShowCollisionOverlay));
		_otherCollBtn = ToolBtn("", "Other", "Collision overlay: also draw the NON-player collision (foliage / micro clutter, water) in orange. Placement, snapping and Collision edit only ever use the player-blocking collision (layers are inferred from the material records: see phys_dump.py)", () =>
		{
			_settings.ShowOtherCollision = !_settings.ShowOtherCollision;
			_settings.Save();
			_viewport?.SetOtherCollisionVisible(_settings.ShowOtherCollision);
			UpdateUnityToolbar();
		});
		_orthoBtn = ToolBtn("", "Persp", "Perspective / Isometric (click the axis gizmo centre)", ToggleOrtho);
		_speedBtn = ToolBtn("", "x1.0", "Fly speed (mouse wheel while flying with the right mouse button). Click to reset", () =>
		{
			_settings.FlySpeedMultiplier = 1f;
			UpdateUnityToolbar();
		});
		right.Children.Add(ToolBtn("", "Hidden", "List everything hidden or removed (view hides, geometry removals) with Show / Restore (Ctrl+H). Ctrl+Z undoes hides too", ShowHiddenWindow));
		right.Children.Add(_labelsBtn);
		right.Children.Add(_collisionBtn);
		right.Children.Add(_otherCollBtn);
		right.Children.Add(_gridBtn);
		right.Children.Add(Sep());
		right.Children.Add(_orthoBtn);
		right.Children.Add(_speedBtn);
		DockPanel.SetDock(right, Dock.Right);
		dp.Children.Add(right);
		_sceneStatus = new TextBlock { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 10, 0), Foreground = HierarchyPanel.FaintBrush, TextTrimming = TextTrimming.CharacterEllipsis };
		dp.Children.Add(_sceneStatus);
		return new Border
		{
			Child = dp,
			Background = (TryFindResource("Brush.SurfaceRaised") as Brush) ?? new SolidColorBrush(Color.FromRgb(0x2D, 0x2D, 0x30)),
			BorderBrush = new SolidColorBrush(Color.FromRgb(0x3F, 0x3F, 0x46)),
			BorderThickness = new Thickness(0, 0, 0, 1),
			Padding = new Thickness(3, 2, 3, 2)
		};
	}

	private Border BuildWarnBar()
	{
		DockPanel dp = new DockPanel();
		Button load = new Button { Content = "Load the rest", Padding = new Thickness(10, 1, 10, 1), Margin = new Thickness(6, 0, 0, 0) };
		load.Click += (_, _) =>
		{
			_viewport?.LoadSkippedMapGroups();
			UpdateWarnBar();
		};
		Button prefs = new Button { Content = "Preferences...", Padding = new Thickness(8, 1, 8, 1), Margin = new Thickness(6, 0, 0, 0) };
		prefs.Click += (_, _) => OpenPreferences();
		DockPanel.SetDock(prefs, Dock.Right);
		DockPanel.SetDock(load, Dock.Right);
		dp.Children.Add(prefs);
		dp.Children.Add(load);
		_warnText = new TextBlock { Foreground = new SolidColorBrush(Color.FromRgb(0x20, 0x18, 0x00)), FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap };
		dp.Children.Add(_warnText);
		return new Border { Child = dp, Background = new SolidColorBrush(Color.FromRgb(0xE8, 0xB8, 0x3A)), Padding = new Thickness(8, 3, 6, 3), Visibility = Visibility.Collapsed };
	}

	private void UpdateWarnBar()
	{
		if (_warnBar == null || _warnText == null || _viewport == null)
		{
			return;
		}
		int n = _viewport.SkippedMapGroupCount;
		_warnBar.Visibility = n > 0 ? Visibility.Visible : Visibility.Collapsed;
		if (n > 0)
		{
			_warnText.Text = $"⚠ {n:N0} level group(s) ({_viewport.SkippedMapTriangles:N0} triangles) were not loaded: triangle cap {_viewport.MapTriangleCap:N0} reached (VRAM {VramInfo.DedicatedBytes / (1024 * 1024):N0} MB). Walls / shelves may be missing.";
		}
	}

	private int _unityTool = 1;

	private void SetUnityTool(int tool)
	{
		_unityTool = tool;
		if (_viewport != null)
		{
			_viewport.CameraController.HandToolActive = tool == 0;
			if (tool > 0)
			{
				SetMode(tool == 1 ? GizmoMode.Translation : tool == 2 ? GizmoMode.Rotation : GizmoMode.Scaling);
			}
		}
		UpdateUnityToolbar();
	}

	private void ToggleOrientation()
	{
		if (_viewport == null)
		{
			return;
		}
		_viewport.Orientation = _viewport.Orientation == GizmoOrientation.Local ? GizmoOrientation.World : GizmoOrientation.Local;
		_overlay?.Surface.ShowNotice(_viewport.Orientation == GizmoOrientation.Local ? "Local" : "Global");
		_viewport.RefreshGroupHandle();
		UpdateUnityToolbar();
	}

	/// <summary>Z: Unity's Center / Pivot handle position (Center = a multi-selection moves / turns / scales as one group around its centre).</summary>
	private void TogglePivotMode()
	{
		if (_viewport == null)
		{
			return;
		}
		_viewport.HandleAtCenter = !_viewport.HandleAtCenter;
		_settings.Save();
		_overlay?.Surface.ShowNotice(_viewport.HandleAtCenter ? "Center" : "Pivot");
		UpdateUnityToolbar();
	}

	private void ToggleOrtho()
	{
		if (_viewport == null)
		{
			return;
		}
		bool o = !_viewport.CameraController.IsOrthographic;
		_viewport.CameraController.SetOrthographic(o);
		_overlay?.Surface.Invalidate();
		UpdateUnityToolbar();
	}

	private static void SetActive(Button? b, bool on)
	{
		if (b != null)
		{
			b.Tag = on ? "Active" : null;
		}
	}

	private static void SetText(Button? b, string text)
	{
		if (b?.Content is StackPanel sp0 && sp0.Children.OfType<TextBlock>().FirstOrDefault(x => (x.Tag as string) == "txt") is TextBlock tt)
		{
			tt.Text = text;
			return;
		}
		if (b?.Content is StackPanel sp && sp.Children.OfType<TextBlock>().LastOrDefault() is TextBlock t && sp.Children.Count > 1)
		{
			t.Text = text;
		}
	}

	private void UpdateUnityToolbar()
	{
		GizmoMode mode = _viewport?.Mode ?? GizmoMode.Translation;
		bool hand = _unityTool == 0;
		SetActive(_handBtn, hand);
		SetActive(_moveBtn, !hand && mode == GizmoMode.Translation);
		SetActive(_rotBtn, !hand && mode == GizmoMode.Rotation);
		SetActive(_scaleBtn, !hand && mode == GizmoMode.Scaling);
		SetText(_orientBtn, _viewport?.Orientation == GizmoOrientation.Local ? "Local" : "Global");
		SetActive(_snapBtn, _settings.SnappingEnabled);
		SetText(_snapBtn, _settings.SnappingEnabled ? $"Snap {_settings.TranslationSnap:0.###}m" : "Snap");
		SetActive(_labelsBtn, _settings.ShowNameLabels);
		SetActive(_collisionBtn, _settings.ShowCollisionOverlay);
		SetActive(_otherCollBtn, _settings.ShowOtherCollision);
		SetActive(_gridBtn, _settings.ShowGroundGrid);
		SetText(_orthoBtn, _viewport?.CameraController.IsOrthographic == true ? "Iso" : "Persp");
		SetText(_speedBtn, "x" + (_settings.FlySpeedMultiplier <= 0 ? 1f : _settings.FlySpeedMultiplier).ToString("0.0#", CultureInfo.InvariantCulture));
		UpdateUnityLookState();
	}

	// ------------------------------------------------------------------ set-up after the viewport exists

	private void SetUpUnity()
	{
		if (_dock == null)
		{
			SetUpLevelHierarchy(); // Unity layout could not be built: classic level hierarchy as before
			return;
		}
		try
		{
			MapKit.LoadConfig(Path.Combine(AppPaths.ResourcesDirectory, "marker-art.json"));
			_unityHierarchy?.Attach(_document, _viewport);
			_unityHierarchy!.CreateRequested += CreateFromHierarchy;
			_unityHierarchy.CommandRequested += HierarchyCommand;
			_inspectorUnity = new InspectorUnity(Properties, _document, _settings, _viewport);
			_inspectorUnity.Install();
			AttachKitPanel();
			AttachStage();
			_inspectorUnity.MapAction += OnMapAction;
			MaybeRunPrefabSelfTest();   // T2R_EDITOR_PREFABTEST (MainWindow.LevelPrefab.cs)
			_inspectorUnity.XfEnabled = () => _lxOn;
			_inspectorUnity.XfSetEnabled = LxSetEnabled;
			_inspectorUnity.XfApplyDelta = LxApplyDelta;
			_inspectorUnity.XfSetWorld = LxSetWorld;
			_inspectorUnity.XfRevert = LxRevert;
			_inspectorUnity.XfCollCount = LxCollisionCount;
			_inspectorUnity.XfCollLoaded = LxCollisionLoadedFor;
			_inspectorUnity.XfPivot = LxPivotOf;
			_inspectorUnity.PickArtGroup += PickArtGroupForSelection;
			SetUpProject();
			_project?.Populate();
			if (_project != null)
			{
				_project.PlaceRequested += id => PlaceAsset(id, null);
				_project.ApplyRequested += ApplyArtGroupToSelection;
				_project.AssetSelected += ShowAssetInInspector;
			}
			AssetPreview.MeshLoader = LoadPreviewMeshes;
			if (_assetInspector != null)
			{
				_assetInspector.PlaceRequested += id => PlaceAsset(id, null);
				_assetInspector.ApplyRequested += ApplyArtGroupToSelection;
			}
			_document.SelectionChanged += _ => ShowObjectInspector();
			_document.Undo.Changed += UpdateTitle;
			UpdateTitle();
			if (_viewport != null)
			{
				ViewportHost.PropCollisionLoader = art => PropCollision.LoadAsync(art, _settings.GameDirectoryMain);
				_document.SelectionChanged += _ => _viewport?.RefreshPropCollisionColors();
				_viewport.MapGeometryCompleted += ApplyPendingBakedEdits;
				// removals came back on every open - ApplyGeoEditsToViewport ran when the import queue ended, but the
				// level geometry is still streaming in (incremental upload) then; items registered later were never hidden
				_viewport.MapGeometryCompleted += ApplyGeoEditsToViewport;
				_viewport.MapGeometryCompleted += () => LoadCollisionSurfaces(false);
				_viewport.SkippedMapGroupsChanged += UpdateWarnBar;
				_viewport.ArtGroupLoadProgress += (n, name) => SetSceneStatus(n > 0 ? $"Loading art groups: {n} left ({name})" : "");
				// scene draw mode (Shaded / Wireframe / Textured): level meshes are rebuilt a slice per frame
				_viewport.DrawModeProgress += (d, t) =>
				{
					SetSceneStatus(d < t ? $"{DrawModeLabel(_viewport.DrawMode)}: rebuilding level meshes {d * 100 / Math.Max(1, t)} %" : "");
					UpdateUnityToolbar();
				};
				_viewport.DrawModeApplied += ApplyGeoEditsToViewport;
				_viewport.GameViewStatus += s =>
				{
					SetSceneStatus(s);
					UpdateUnityToolbar();
				};
				if (Enum.TryParse(_settings.SceneDrawMode, out SceneDrawMode dm0) && dm0 != SceneDrawMode.TexturedLit)
				{
					_viewport.SetDrawMode(dm0);
				}
				_viewport.CameraController.FlySpeedChanged += m =>
				{
					_overlay?.Surface.ShowNotice($"Fly speed x{m:0.0#}");
					UpdateUnityToolbar();
				};
				SetUpSceneInput();
				Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, (Action)StartOverlay);
				if (_settings.ShowCollisionOverlay)
				{
					_viewport.SetCollisionOverlayVisible(true);
				}
			}
			_autosaveTimer = new DispatcherTimer(TimeSpan.FromMinutes(Math.Max(1, _settings.AutosaveMinutes)), DispatcherPriority.Background, (_, _) => Autosave(), Dispatcher);
			_autosaveTimer.Start();
			_unityTick = new DispatcherTimer(TimeSpan.FromMilliseconds(30), DispatcherPriority.Input, (_, _) => UnityTick(), Dispatcher);
			_unityTick.Start();
			UpdateUnityToolbar();
			_unityReady = true;
		}
		catch (Exception ex)
		{
			Log.Error("Unity panels set-up failed: " + ex);
		}
	}

	private void StartOverlay()
	{
		if (_viewport == null || _overlay != null)
		{
			return;
		}
		try
		{
			_overlay = new SceneOverlayWindow(this, SceneView, _viewport, _document, _settings);
			_overlay.Start();
			StartSceneOverlays();
			AttachMapKit();
			MaybeRunGroupSelfTest();
			if (Environment.GetEnvironmentVariable("T2R_EDITOR_QUIET") != "1")
			{
				Activate();
			}
		}
		catch (Exception ex)
		{
			Log.Warn("Scene overlay window could not be created (labels / gizmo off): " + ex.Message);
		}
	}

	private void SetSceneStatus(string text)
	{
		if (_sceneStatus == null)
		{
			return;
		}
		string imp = _importRunning ? $"Importing {_importDone + 1}/{_importTotal}" : "";
		_sceneStatus.Text = string.Join("   ·   ", new[] { SceneLabel, _collSource, imp, text }.Where(s => s.Length > 0));
	}

	// ------------------------------------------------------------------ periodic: Ctrl-snap while dragging, toolbar sync

	private bool _ctrlSnapActive;
	private bool _ctrlSnapPrev;

	private void UnityTick()
	{
		if (_viewport == null)
		{
			return;
		}
		StageTick();
		if (_viewport.IsDragging && _viewport.CollisionOverlayVisible)
		{
			foreach (Spawner s in _document.Selection)
			{
				_viewport.UpdatePropCollision(s);
			}
		}
		bool want = _viewport.IsDragging && Keyboard.Modifiers.HasFlag(ModifierKeys.Control);
		if (want && !_ctrlSnapActive)
		{
			_ctrlSnapActive = true;
			_ctrlSnapPrev = _settings.SnappingEnabled;
			if (!_settings.SnappingEnabled)
			{
				_settings.SnappingEnabled = true;
				_viewport.ApplySnapping();
			}
		}
		else if (!_viewport.IsDragging && _ctrlSnapActive)
		{
			_ctrlSnapActive = false;
			if (_settings.SnappingEnabled != _ctrlSnapPrev)
			{
				_settings.SnappingEnabled = _ctrlSnapPrev;
				_viewport.ApplySnapping();
			}
		}
	}

	// ------------------------------------------------------------------ scene input: axis gizmo, marquee, click cycling, drops

	private Point _lmbDown;
	private bool _lmbTracking;
	private bool _editPressSwallowed;       // collision / geometry edit: the press was kept from the scene view (no handle up), so its release is too
	private bool _marquee;
	private bool _gizmoWasDragging;
	private Point _lastClickPoint = new Point(-100, -100);
	private int _cycleIndex;

	private void SetUpSceneInput()
	{
		UIElement host = _sceneHostElement as UIElement ?? SceneView;
		host.PreviewMouseLeftButtonDown += Scene_PreviewMouseLeftButtonDown;
		host.PreviewMouseMove += Scene_PreviewMouseMove;
		host.PreviewMouseLeftButtonUp += Scene_PreviewMouseLeftButtonUp;
		SceneView.AllowDrop = true;
		SceneView.DragOver += (_, e) =>
		{
			e.Effects = e.Data.GetDataPresent(ProjectPanel.DragFormat) ? DragDropEffects.Copy : DragDropEffects.None;
			e.Handled = true;
		};
		SceneView.Drop += (_, e) =>
		{
			if (e.Data.GetData(ProjectPanel.DragFormat) is string id)
			{
				Point p = e.GetPosition(SceneView);
				Dispatcher.BeginInvoke(() => PlaceAsset(id, ((int)p.X, (int)p.Y)));   // after the drag ended: opening a scene can ask to save
				e.Handled = true;
			}
		};
	}

	private DispatcherTimer? _filterTimer;

	/// <summary>Search box edited: after a short pause the match set is computed once and the scene view greyed (base colours only, no rebuilds).</summary>
	private void OnSceneFilterText(string text)
	{
		_filterTimer ??= new DispatcherTimer(TimeSpan.FromMilliseconds(180), DispatcherPriority.Background, (_, _) => { _filterTimer!.Stop(); ApplySceneFilter(); }, Dispatcher);
		_filterTimer.Stop();
		_filterTimer.Start();
	}

	private void ApplySceneFilter()
	{
		if (_viewport == null || _unityHierarchy == null)
		{
			return;
		}
		SceneFilter? f = SceneFilter.Parse(_unityHierarchy.SearchText);
		_viewport.SetSceneFilter(f);
		if (_overlay != null)
		{
			_overlay.Surface.FilterBanner = f == null ? null : $"Filter: {f.Text} ({_viewport.SceneFilterMatches:N0} matches) - Esc / clear to exit";
			_overlay.Surface.Invalidate();
		}
	}

	private void Scene_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
	{
		if (_viewport == null)
		{
			return;
		}
		Point p = e.GetPosition(SceneView);
		if (DesignMouseDown(p, e))   // design-tools fork: measure tool points (MainWindow.Overlays.cs)
		{
			return;
		}
		if (PxMouseDown(p, e))
		{
			return;
		}
		if (_geoMode && !Keyboard.Modifiers.HasFlag(ModifierKeys.Alt) && !_viewport.DetachActive)
		{
			_geoTrack = true;
			_geoDown = p;
			_gxPressHadDrag = false;
			_editPressSwallowed = !_viewport.ProxyActive;
			if (_editPressSwallowed)
			{
				e.Handled = true;
			}
			return;       // with the handle up the press stays unhandled so the gizmo can take it
		}
		if (_colMode && !Keyboard.Modifiers.HasFlag(ModifierKeys.Alt))
		{
			_colTrack = true;
			_colDown = p;
			_colPressHadDrag = false;
			_editPressSwallowed = !_viewport.ProxyActive;
			Log.Info($"Collision edit: press - {_colSel.Count} vertices selected, handle {(_viewport.ProxyActive ? "up" : "missing")}, gizmo on handle {_viewport.ProxySelected}, gizmo dragging {_viewport.IsDragging}, mouse captured by {Mouse.Captured?.GetType().Name ?? "nothing"}");
			if (_editPressSwallowed)
			{
				e.Handled = true;
			}
			return;       // with the handle up the press stays unhandled so the gizmo can take it
		}
		if (_edgeMode && Keyboard.Modifiers.HasFlag(ModifierKeys.Alt))
		{
			_edgeTrack = true;       // Alt+click (no drag) = a climb edge point; Alt+drag stays orbit
			_edgeDown = p;
			e.Handled = true;
			return;
		}
		if (!Keyboard.Modifiers.HasFlag(ModifierKeys.Alt) && TryBeginYawDrag(p))
		{
			e.Handled = true;
			return;
		}
		if (_armed != null && !Keyboard.Modifiers.HasFlag(ModifierKeys.Alt) && TryPlaceArmed(p))
		{
			e.Handled = true;
			return;
		}
		if (Keyboard.Modifiers.HasFlag(ModifierKeys.Alt) && _armed == null && _document.Selection.Count > 0 && _viewport.CameraController.IsOrthographic == false)
		{
			_altTele = true;   // Alt+click (no drag) = teleport the selection onto the clicked surface; Alt+drag stays orbit
			_altTeleDown = p;
			e.Handled = true;
			return;
		}
		object? hit = _overlay?.Surface.HitTestGizmo(p);
		if (hit is Vector3 dir)
		{
			_viewport.CameraController.LookAlong(dir);
			e.Handled = true;
			return;
		}
		if (hit is string s && s == "toggle-ortho")
		{
			ToggleOrtho();
			e.Handled = true;
			return;
		}
		bool alt = Keyboard.Modifiers.HasFlag(ModifierKeys.Alt);
		if (e.ClickCount == 2 && !alt)
		{
			// double-click: frame what the click selected (runs after the viewport's own pick)
			Dispatcher.BeginInvoke(DispatcherPriority.Background, (Action)delegate
			{
				if (_document.Selected != null || _viewport.SelectedMapItem != null)
				{
					_viewport.FrameSelected();
				}
			});
		}
		_lmbTracking = !alt && _unityTool != 0;
		_marquee = false;
		_gizmoWasDragging = false;
		_lmbDown = p;
	}

	private void Scene_PreviewMouseMove(object sender, MouseEventArgs e)
	{
		if (_pxMode && _viewport != null && PxMouseMove(e.GetPosition(SceneView), e))
		{
			return;
		}
		if (_yawDrag != null)
		{
			if (e.LeftButton == MouseButtonState.Pressed)
			{
				YawDragMove(e.GetPosition(SceneView));
				return;
			}
			YawDragEnd();
		}
		if (_armed != null && e.LeftButton == MouseButtonState.Released && e.RightButton == MouseButtonState.Released && e.MiddleButton == MouseButtonState.Released)
		{
			UpdateGhost(e.GetPosition(SceneView));
		}
		if (_edgeMode && e.LeftButton == MouseButtonState.Released && e.RightButton == MouseButtonState.Released && e.MiddleButton == MouseButtonState.Released)
		{
			EdgeHoverMove(e.GetPosition(SceneView));
		}
		if (_colMode && !_colTrack && _viewport != null && e.LeftButton == MouseButtonState.Released && e.RightButton == MouseButtonState.Released && e.MiddleButton == MouseButtonState.Released)
		{
			ColHoverAt(e.GetPosition(SceneView));
		}
		if (_colTrack && e.LeftButton == MouseButtonState.Pressed)
		{
			Point cp = e.GetPosition(SceneView);
			if (_colPressHadDrag || (_viewport != null && _viewport.IsDragging))
			{
				return;
			}
			if ((cp - _colDown).Length > 6)
			{
				ColDragMove(cp);
			}
			return;
		}
		if (_geoMode && !_geoTrack && _viewport != null && e.LeftButton == MouseButtonState.Released && e.RightButton == MouseButtonState.Released && e.MiddleButton == MouseButtonState.Released)
		{
			GeoHoverAt(e.GetPosition(SceneView));
		}
		if (_geoTrack && e.LeftButton == MouseButtonState.Pressed)
		{
			Point gp = e.GetPosition(SceneView);
			if (_gxPressHadDrag || (_viewport != null && _viewport.IsDragging))
			{
				return;
			}
			if ((gp - _geoDown).Length > 6)
			{
				GeoDragMove(gp);
			}
			return;
		}
		if (!_lmbTracking || _viewport == null || e.LeftButton != MouseButtonState.Pressed)
		{
			return;
		}
		if (_viewport.IsDragging)
		{
			_gizmoWasDragging = true;
		}
		if (_gizmoWasDragging)
		{
			if (_marquee)
			{
				_marquee = false;
				if (_overlay != null)
				{
					_overlay.Surface.Marquee = null;
					_overlay.Surface.Invalidate();
				}
			}
			return;
		}
		Point p = e.GetPosition(SceneView);
		if (!_marquee && (Math.Abs(p.X - _lmbDown.X) > 6 || Math.Abs(p.Y - _lmbDown.Y) > 6))
		{
			_marquee = true;
		}
		if (_marquee && _overlay != null)
		{
			_overlay.Surface.Marquee = new Rect(_lmbDown, p);
			_overlay.Surface.Invalidate();
		}
	}

	private void Scene_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
	{
		if (_yawDrag != null)
		{
			YawDragMove(e.GetPosition(SceneView));
			YawDragEnd();
			e.Handled = true;
			return;
		}
		if (_pxMode && PxMouseUp(e.GetPosition(SceneView), e))
		{
			return;
		}
		if (_colTrack)
		{
			_colTrack = false;
			Point cu = e.GetPosition(SceneView);
			bool cshift = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift), cctrl = Keyboard.Modifiers.HasFlag(ModifierKeys.Control);
			bool gizmoPress = _colPressHadDrag || (_viewport != null && _viewport.IsDragging);
			if (gizmoPress)
			{
				if (_overlay != null)
				{
					_overlay.Surface.Marquee = null;
				}
				return;       // that press moved the handle: no pick
			}
			if ((cu - _colDown).Length < 5)
			{
				ColPickAt(cu, cshift, cctrl, e.ClickCount >= 2);
			}
			else
			{
				ColDragEnd(cu, cshift, cctrl);
			}
			// The release must mirror the press: when the press went through to the scene view (handle up), the scene view captured the mouse and fed
			// the button-down to the renderer's input; swallowing the release left the capture held and the renderer believing the button was still down,
			// so every later press was no new click (the gizmo never started another drag) and the collision panel got no clicks (, editor.log
			// 'mouse captured by TinyFfrSceneView' from the second press on).
			e.Handled = _editPressSwallowed;
			return;
		}
		if (_geoTrack)
		{
			_geoTrack = false;
			Point gp = e.GetPosition(SceneView);
			if (_gxPressHadDrag || (_viewport != null && _viewport.IsDragging))
			{
				return;       // that press moved the handle: no pick
			}
			if ((gp - _geoDown).Length < 5)
			{
				GeoPick(gp, Keyboard.Modifiers.HasFlag(ModifierKeys.Shift), Keyboard.Modifiers.HasFlag(ModifierKeys.Control), e.ClickCount >= 2);
			}
			else
			{
				GeoDragEnd(gp, Keyboard.Modifiers.HasFlag(ModifierKeys.Shift), Keyboard.Modifiers.HasFlag(ModifierKeys.Control));
			}
			e.Handled = _editPressSwallowed;       // mirror the press (see the collision branch above)
			return;
		}
		if (_edgeTrack)
		{
			_edgeTrack = false;
			Point eu = e.GetPosition(SceneView);
			if ((eu - _edgeDown).Length < 5)
			{
				EdgePlace(eu);
			}
			e.Handled = true;
			return;
		}
		if (_altTele)
		{
			_altTele = false;
			Point up = e.GetPosition(SceneView);
			if ((up - _altTeleDown).Length < 5)
			{
				TeleportSelection(up, Keyboard.Modifiers.HasFlag(ModifierKeys.Shift));
			}
			e.Handled = true;
			return;
		}
		if (!_lmbTracking || _viewport == null)
		{
			return;
		}
		_lmbTracking = false;
		Point p = e.GetPosition(SceneView);
		if (_marquee)
		{
			_marquee = false;
			Rect r = new Rect(_lmbDown, p);
			if (_overlay != null)
			{
				_overlay.Surface.Marquee = null;
				_overlay.Surface.Invalidate();
			}
			List<Spawner> inside = _document.Spawners.Where(s => !_viewport.IsSpawnerHidden(s) && !_viewport.IsSpawnerLocked(s) && _viewport.WorldToView(s.Position, out Point sp) && r.Contains(sp)).ToList();
			// the gizmo picked something on mouse-down; the marquee result replaces it after that pick ran
			Dispatcher.BeginInvoke(DispatcherPriority.Input, (Action)delegate
			{
				if (Keyboard.Modifiers.HasFlag(ModifierKeys.Control))
				{
					_document.SelectMany(_document.Selection.Union(inside).ToList());
				}
				else
				{
					_document.SelectMany(inside);
				}
				Log.Info($"Marquee selected {inside.Count} object(s).");
			});
			return;
		}
		if (_gizmoWasDragging || Keyboard.Modifiers != ModifierKeys.None)
		{
			_lastClickPoint = new Point(-100, -100);
			return;
		}
		// click on the same spot again: cycle through the objects stacked under the cursor (Unity)
		bool same = (p - _lastClickPoint).Length < 4;
		_lastClickPoint = p;
		if (!same)
		{
			_cycleIndex = 0;
			return;
		}
		List<object> stack = _viewport.RaycastAll((int)p.X, (int)p.Y);
		if (stack.Count < 2)
		{
			return;
		}
		_cycleIndex = (_cycleIndex + 1) % stack.Count;
		object next = stack[_cycleIndex];
		Dispatcher.BeginInvoke(DispatcherPriority.Input, (Action)delegate
		{
			if (next is Spawner sp)
			{
				_document.Select(sp);
			}
			else if (next is MapItem mi)
			{
				_viewport.SelectMapItem(mi);
			}
		});
	}

	// ------------------------------------------------------------------ keys

	/// <summary>Unity shortcuts on top of the classic ones. True = handled.</summary>
	private bool UnityPreviewKeyDown(KeyEventArgs e)
	{
		ModifierKeys mods = Keyboard.Modifiers;
		bool ctrl = mods.HasFlag(ModifierKeys.Control);
		bool shift = mods.HasFlag(ModifierKeys.Shift);
		Key key = e.Key == Key.System ? e.SystemKey : e.Key;
		if (_edgeMode && EdgeKeyDown(key, ctrl, shift))
		{
			return true;
		}
		switch (key)
		{
		case Key.P when !ctrl && !shift && _stage != null:
			ToggleStagePreview();
			return true;
		case Key.Escape when _stagePreview:
			SetStagePreview(false);
			return true;
		case Key.Escape when _benchPicture:
			SetBenchPicture(false);
			return true;
		case Key.F when ctrl && shift && _stage != null:
			AlignStageCameraWithView();
			return true;
		case Key.E when ctrl && shift:
			SetEdgeMode(!_edgeMode);
			return true;
		case Key.W when _colMode && !ctrl && !shift:
			ColBeginMove();
			return true;
		case Key.Return when _colMode && _colMoving:
			ColCommitMove();
			return true;
		case Key.Escape when _colMode:
			ColEscape();
			return true;
		case Key.Delete when _colMode:
			ColDeleteTris();
			return true;
		case Key.A when _colMode && ctrl && !shift:
			ColSelectAllVisible();
			return true;
		case Key.L when ctrl && shift:
			SetColMode(!_colMode);
			return true;
		case Key.Q when !ctrl && _armed != null:
		case Key.E when !ctrl && _armed != null:
		case Key.R when !ctrl && _armed != null:
			return TryTurnArmed(key);
		case Key.Q when !ctrl:
			SetUnityTool(0);
			return true;
		case Key.W when shift && !ctrl:
			ConnectBoxesToWall();
			return true;
		case Key.W when !ctrl:
			SetUnityTool(1);
			return true;
		case Key.E when !ctrl:
			SetUnityTool(2);
			return true;
		case Key.R when !ctrl:
			SetUnityTool(3);
			return true;
		case Key.X when !ctrl:
			ToggleOrientation();
			return true;
		case Key.Z when !ctrl && !shift:
			TogglePivotMode();
			return true;
		case Key.Escape when _armed != null:
		case Key.Return when _armed != null:
			Disarm();
			return true;
		case Key.Escape when _geoMode:
			_geoWin?.Close();
			return true;
		case Key.Escape when _viewport != null && _viewport.SceneFilterActive:
			_unityHierarchy?.ClearSearch();
			return true;
		case Key.G when ctrl && shift:
			SetGeoMode(!_geoMode);
			return true;
		case Key.Escape when _editMaster != null || _crateBox != null:
			LeaveSubMode(true);
			return true;
		case Key.K when ctrl && !shift:
			OpenMapCheck();
			return true;
		case Key.O when ctrl && !shift:
			OpenMap_Click();
			return true;
		case Key.F2:
			ShowPanel("hierarchy");
			_unityHierarchy?.BeginRenameSelection();
			return true;
		case Key.H when ctrl && !shift:
			ShowHiddenWindow();
			return true;
		case Key.S when ctrl:
			SaveScene(saveAs: shift);
			return true;
		case Key.N when ctrl && shift:
			CreateFromHierarchy("empty");
			return true;
		case Key.Z when ctrl && shift:
			Redo_Click(this, null);
			return true;
		case Key.F when ctrl:
			ShowPanel("hierarchy");
			_unityHierarchy?.FocusSearch();
			return true;
		case Key.D when ctrl:
			if (_document.Selection.Count == 0 && _viewport?.SelectedMapItem != null)
			{
				OnMapAction("convertprop", _viewport.SelectedMapItem);
				return true;
			}
			return false;
		case Key.D1 when ctrl:
			SceneView.Focus();
			return true;
		case Key.D3 when ctrl:
			ShowPanel("inspector");
			return true;
		case Key.D4 when ctrl:
			ShowPanel("hierarchy");
			return true;
		case Key.D5 when ctrl:
			ShowPanel("project");
			return true;
		case Key.C when ctrl && shift:
			ShowPanel("console");
			return true;
		}
		return false;
	}

	// ------------------------------------------------------------------ create / place / art groups

	private void CreateFromHierarchy(string kind)
	{
		switch (kind)
		{
		case "empty":
			RunWithTicksSuspended(() => AddPreset(SpawnerPresets.PositionMarker));
			break;
		case "simple":
			RunWithTicksSuspended(() => AddPreset(SpawnerPresets.SimpleObject));
			break;
		case "navblocker":
			RunWithTicksSuspended(() => AddPreset(SpawnerPresets.ProcessNavBlocker));
			break;
		case "ssprocess":
			RunWithTicksSuspended(() => AddPreset(SpawnerPresets.SsProcess));
			break;
		}
	}

	private void HierarchyCommand(string cmd)
	{
		switch (cmd)
		{
		case "duplicate":
			Duplicate_Click(this, null);
			break;
		case "delete":
			Delete_Click(this, null);
			break;
		case "copy":
			CopySelection_Click(this, null);
			break;
		case "paste":
			PasteSpawners_Click(this, null);
			break;
		case "frame":
			Frame_Click(this, null);
			break;
		case "unparent":
		{
			List<(Spawner, Spawner)> undo = new List<(Spawner, Spawner)>();
			foreach (Spawner s in _document.Selection.Where(s => s.Parent != null).ToList())
			{
				Spawner before = s.Clone();
				s.Parent = null;
				undo.Add((s, before));
			}
			_document.RecordSnapshotEdits(undo, "Unparent");
			foreach (var (s, _) in undo)
			{
				_document.NotifyChanged(s);
			}
			break;
		}
		case "convertprop":
			if (_viewport?.SelectedMapItem != null)
			{
				OnMapAction("convertprop", _viewport.SelectedMapItem);
			}
			break;
		case "levelspec-remove":
			if (_viewport?.SelectedMapItem != null)
			{
				OnMapAction("levelspec-remove", _viewport.SelectedMapItem);
			}
			break;
		case "prefab-group":
			CreateGroupPrefab(null, null);
			break;
		case "prefab-save":
			if (_viewport?.SelectedMapItem != null)
			{
				OnMapAction("prefab-save", _viewport.SelectedMapItem);
			}
			break;
		}
	}

	/// <summary>Places a Project entry: at the surface under the cursor (drop) or under the view centre (double-click).</summary>
	private void PlaceAsset(string id, (int X, int Y)? surfacePixel)
	{
		if (_viewport == null)
		{
			return;
		}
		if (id.Contains('\n'))
		{
			foreach (string one in id.Split('\n'))
			{
				PlaceAsset(one, surfacePixel);
			}
			return;
		}
		if (PlaceProjectAsset(id, surfacePixel))
		{
			return;
		}
		Vector3 at = _viewport.GetPlacementPosition(surfacePixel);
		Spawner? s = null;
		if (id.StartsWith("preset:", StringComparison.Ordinal))
		{
			Func<Vector3, Func<string, string>, Spawner> f = id switch
			{
				"preset:empty" => SpawnerPresets.PositionMarker,
				"preset:navblocker" => SpawnerPresets.ProcessNavBlocker,
				"preset:ssprocess" => SpawnerPresets.SsProcess,
				_ => SpawnerPresets.SimpleObject
			};
			s = f(at, n => _document.GenerateSpawnerName(n));
		}
		else if (id.StartsWith("art:", StringComparison.Ordinal))
		{
			string art = id.Substring(4);
			s = SpawnerPresets.SimpleObject(at, _ => _document.GenerateSpawnerName(Prefix() + "prop-1"));
			s.ArtGroup = art;
		}
		if (s == null)
		{
			return;
		}
		s.Position = at;
		Spawner placed = s;
		RunWithTicksSuspended(delegate
		{
			_document.AddSpawner(placed);
			_document.Select(placed);
		});
		Log.Info($"Placed '{placed.SpawnerName}' ({(placed.ArtGroup.Length > 0 ? placed.ArtGroup : placed.ProcessType.ToString())}) at {at.X:0.##}, {at.Y:0.##}, {at.Z:0.##}.");
	}

	/// <summary>Name prefix of the scene's props (e.g. "to1-" from to1-prop-12) so new props follow the scene's naming.</summary>
	private string Prefix()
	{
		Spawner? p = _document.Spawners.FirstOrDefault(s => System.Text.RegularExpressions.Regex.IsMatch(s.SpawnerName, "^[a-z0-9]+-prop-\\d+$"));
		return p != null ? p.SpawnerName.Substring(0, p.SpawnerName.IndexOf("-prop-", StringComparison.Ordinal) + 1) : "";
	}

	private void PickArtGroupForSelection()
	{
		Spawner? primary = _document.Selected;
		if (primary == null)
		{
			return;
		}
		ArtGroupPickerWindow w = new ArtGroupPickerWindow(this, primary.ArtGroup);
		if (w.ShowDialog() == true && w.Result != null)
		{
			ApplyArtGroupToSelection(w.Result);
		}
	}

	private void ApplyArtGroupToSelection(string art)
	{
		List<Spawner> sel = _document.Selection.ToList();
		if (sel.Count == 0)
		{
			Log.Warn("Select the object(s) to apply the art group to.");
			return;
		}
		List<(Spawner, Spawner)> undo = sel.Select(s => (s, s.Clone())).ToList();
		foreach (Spawner s in sel)
		{
			s.ArtGroup = art;
		}
		_document.RecordSnapshotEdits(undo, "Set art group " + art);
		foreach (Spawner s in sel)
		{
			_document.NotifyChanged(s);
		}
		Properties.Rebuild();
		Log.Info($"Art group '{art}' applied to {sel.Count} object(s).");
	}

	// ------------------------------------------------------------------ level objects (map items)

	private static string LevelStem(MapItem it) => Path.GetFileNameWithoutExtension(it.Source);

	private void OnMapAction(string action, MapItem it)
	{
		switch (action)
		{
		case "convertprop":
		case "replaceprop":
		case "visualprop":
		{
			var cls = CollisionCatalog.Classify(it);
			string? art = cls.Actor?.Name;
			if (action == "visualprop")
			{
				art = System.Text.RegularExpressions.Regex.Replace(it.BaseName, "-\\d+$", "");
				if (!ThemedMessageBox.Confirm(this, $"'{art}' has no catalogued collision. The copy will be VISUAL ONLY in game: players walk through it, no vault / cover.\n\nCreate it anyway?", "Visual-only copy", "Create", "Cancel"))
				{
					return;
				}
			}
			if (art == null)
			{
				ThemedMessageBox.Show(this, cls.Explanation, "Cannot duplicate with collision");
				return;
			}
			Matrix4x4 m = it.Transform;
			Matrix4x4.Decompose(m, out Vector3 scale, out Quaternion rot, out Vector3 pos);
			Spawner s = SpawnerPresets.SimpleObject(pos, _ => _document.GenerateSpawnerName(Prefix() + "prop-1"));
			s.ArtGroup = art;
			s.Position = pos;
			Quaternion q = Quaternion.Normalize(rot);
			s.RotationEuler = EulerMath.QuaternionToEulerDegrees(q); // inspector values; the setter clears the quaternion
			s.SourceRotationQuaternion = q; // exact source rotation is written to the pak
			s.Scale = (MathF.Abs(scale.X - 1f) < 0.01f && MathF.Abs(scale.Y - 1f) < 0.01f && MathF.Abs(scale.Z - 1f) < 0.01f) ? Vector3.One : scale;
			if (action == "visualprop")
			{
				s.SpawnerNotes = "VISUAL ONLY - no collision (copied from level geometry " + it.Name + ")";
			}
			else
			{
				s.SpawnerNotes = $"Copied from level geometry {it.Name} ({it.Source}); collision from actor {art}.";
			}
			RunWithTicksSuspended(delegate
			{
				_document.AddSpawner(s);
				_document.Select(s);
			});
			Log.Info($"'{it.Name}' duplicated as prop '{s.SpawnerName}' (art group {art}) at the same position / rotation. Drag it to move; the baked original stays.");
			if (action == "replaceprop")
			{
				CopyLevelSpec(it, remove: true);
				Log.Info("The level_edit spec that removes the baked original is on the clipboard (apply with tools/maps/level_edit.py apply-spec).");
			}
			break;
		}
		case "levelspec-remove":
			CopyLevelSpec(it, remove: true);
			break;
		case "levelspec-move":
			CopyLevelSpec(it, remove: false);
			break;
		case "bakedmove-write":
			WriteBakedEdit(it, remove: false);
			break;
		case "bakedremove-write":
			WriteBakedEdit(it, remove: true);
			break;
		case "prefab-save":
			PxOpen(it);   // MainWindow.PrefabEdit.cs
			break;
		}
	}

	private string? IngameStem => _savePath != null ? Path.GetFileNameWithoutExtension(_savePath) : null;

	/// <summary>Writes the move / yaw (or remove) of a baked object's group into tools/maps/&lt;map&gt;-editor-edits.json and moves
	/// the scene's climb / cover edges (FEATURE_DB of the -ingame pak) that sit on it.</summary>
	private void WriteBakedEdit(MapItem it, bool remove)
	{
		if (_viewport == null || it.RecordOffset < 0)
		{
			Log.Warn("This object has no placement record (world-space mesh): it cannot be moved, only cut.");
			return;
		}
		string level = LevelStem(it);
		string? key = BakedMove.MapKeyFor(level, IngameStem);
		if (key == null)
		{
			ThemedMessageBox.Show(this, $"No map in tools/maps/sp_maps.json loads '{level}' (or the repo was not found above the editor). Use Copy Spec instead.", "Move Baked Object");
			return;
		}
		var (parts, dressing) = BakedMove.Group(_viewport.MapItems, it);
		bool revert = !remove && it.PendingMove.LengthSquared() < 1E-8f && MathF.Abs(it.PendingYawDegrees) < 1E-3f;
		List<Newtonsoft.Json.Linq.JObject> edits = revert ? new List<Newtonsoft.Json.Linq.JObject>() : BakedMove.BuildEdits(it, parts, dressing, it.PendingMove, it.PendingYawDegrees, remove);
		string? path;
		try
		{
			path = BakedMove.WritePending(key, it, edits);
		}
		catch (Exception ex)
		{
			ThemedMessageBox.Show(this, "Pending edits could not be written:\n" + ex.Message, "Move Baked Object");
			return;
		}
		if (path == null)
		{
			return;
		}
		// climb / cover edges on the object follow (from the last written state to the new one)
		Matrix4x4 oldD = remove ? Matrix4x4.Identity : BakedMove.Delta(it, it.AppliedMove, it.AppliedYaw);
		Matrix4x4 newD = remove ? Matrix4x4.Identity : BakedMove.Delta(it, it.PendingMove, it.PendingYawDegrees);
		int moved = remove ? 0 : MoveFeaturesWithGroup(parts, oldD, newD);
		it.AppliedMove = remove ? Vector3.Zero : it.PendingMove;
		it.AppliedYaw = remove ? 0f : it.PendingYawDegrees;
		foreach (MapItem m in parts.Concat(dressing))
		{
			_viewport.SetMapItemHidden(m, remove);
		}
		string what = revert ? "reverted (entry removed)" : remove ? "remove" : string.Create(CultureInfo.InvariantCulture, $"move ({it.PendingMove.X:0.###}, {it.PendingMove.Y:0.###}, {it.PendingMove.Z:0.###}), yaw {it.PendingYawDegrees:0.#}°");
		Log.Info($"Baked {BakedMove.AssetName(it)} ({parts.Count} parts + {dressing.Count} attached): {what} -> {Path.GetFileName(path)}. Climb / cover edges moved: {moved}.");
		Log.Info($"Apply: python tools/maps/level_edit.py apply {key} --editor   then: python tools/maps/level_edit.py verify {key} --editor");
		_overlay?.Surface.ShowNotice(revert ? "Baked move reverted" : "Pending level edit written");
	}

	/// <summary>Transforms FEATURE_DB edges / posts / outlines whose both ends lie on the moved group (its box, grown 0.4 m,
	/// at its last written position) by inverse(oldDelta) * newDelta. One undo step. Returns the count moved.</summary>
	private int MoveFeaturesWithGroup(List<MapItem> parts, Matrix4x4 oldD, Matrix4x4 newD)
	{
		FeatureDbInfo? f = _featureDoc.Features;
		if (f == null || f.IsEmpty || !Matrix4x4.Invert(oldD, out Matrix4x4 inv))
		{
			return 0;
		}
		Matrix4x4 step = inv * newD;
		if (step.Equals(Matrix4x4.Identity))
		{
			return 0;
		}
		var (lo0, hi0) = BakedMove.Bounds(parts);
		Vector3 lo = new Vector3(float.MaxValue), hi = new Vector3(float.MinValue);
		for (int i = 0; i < 8; i++)
		{
			Vector3 c = new Vector3((i & 1) == 0 ? lo0.X : hi0.X, (i & 2) == 0 ? lo0.Y : hi0.Y, (i & 4) == 0 ? lo0.Z : hi0.Z);
			Vector3 w = Vector3.Transform(c, oldD);
			lo = Vector3.Min(lo, w);
			hi = Vector3.Max(hi, w);
		}
		lo -= new Vector3(0.4f);
		hi += new Vector3(0.4f);
		bool In(Vector3 p) => p.X >= lo.X && p.Y >= lo.Y && p.Z >= lo.Z && p.X <= hi.X && p.Y <= hi.Y && p.Z <= hi.Z;
		Vector3 P(Vector3 p) => Vector3.Transform(p, step);
		Vector3 N(Vector3 n) => n.LengthSquared() > 0 ? Vector3.Normalize(Vector3.TransformNormal(n, step)) : n;
		FeatureDbInfo before = _featureDoc.Snapshot();
		int moved = 0;
		foreach (CoverEdge e in f.Edges)
		{
			if (In(e.P0) && In(e.P1))
			{
				e.P0 = P(e.P0);
				e.P1 = P(e.P1);
				e.NUp = N(e.NUp);
				e.NFace = N(e.NFace);
				moved++;
			}
		}
		foreach (CoverPost e in f.Posts)
		{
			if (In(e.P0) && In(e.P1))
			{
				e.P0 = P(e.P0);
				e.P1 = P(e.P1);
				e.N0 = N(e.N0);
				e.N1 = N(e.N1);
				moved++;
			}
		}
		foreach (CoverOutline e in f.Outlines)
		{
			if (In(e.P0) && In(e.P1))
			{
				e.P0 = P(e.P0);
				e.P1 = P(e.P1);
				e.N = N(e.N);
				moved++;
			}
		}
		if (moved > 0)
		{
			_featureDoc.CommitEdit(before, "Move climb edges with baked object");
		}
		return moved;
	}

	/// <summary>After level geometry loads: show the pending baked edits of the loaded levels (moved = preview, removed = hidden).</summary>
	private void ApplyPendingBakedEdits()
	{
		if (_viewport == null)
		{
			return;
		}
		HashSet<string> keys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
		foreach (string lv in _viewport.MapItems.Select(LevelStem).Distinct(StringComparer.OrdinalIgnoreCase))
		{
			string? k = BakedMove.MapKeyFor(lv, IngameStem);
			if (k != null)
			{
				keys.Add(k);
			}
		}
		int shown = 0;
		foreach (string k in keys)
		{
			foreach (var e in BakedMove.PendingEntries(k))
			{
				MapItem? anchor = _viewport.MapItems.FirstOrDefault(m => m.RecordOffset == e.Anchor && string.Equals(LevelStem(m), e.Level, StringComparison.OrdinalIgnoreCase));
				if (anchor == null)
				{
					continue;
				}
				var (parts, dressing) = BakedMove.Group(_viewport.MapItems, anchor);
				if (e.Remove)
				{
					foreach (MapItem m in parts.Concat(dressing))
					{
						_viewport.SetMapItemHidden(m, true);
					}
				}
				else
				{
					anchor.PendingMove = anchor.AppliedMove = e.Move;
					anchor.PendingYawDegrees = anchor.AppliedYaw = e.Yaw;
					BakedMove.Preview(_viewport, parts.Concat(dressing), BakedMove.Delta(anchor, e.Move, e.Yaw));
				}
				shown++;
			}
		}
		if (shown > 0)
		{
			Log.Info($"Pending baked level edits shown: {shown} (tools/maps/<map>-editor-edits.json; not in the game until applied with level_edit.py --editor).");
		}
	}

	private void CopyLevelSpec(MapItem it, bool remove)
	{
		if (it.RecordOffset < 0 || _viewport == null)
		{
			Log.Warn("This object has no placement record (world-space mesh): only a 'world' cut is possible, see re/maps/level-edit.md.");
			return;
		}
		if (!remove && it.PendingMove.LengthSquared() < 1E-8f && MathF.Abs(it.PendingYawDegrees) < 1E-3f)
		{
			Log.Warn("Enter a move (dX / dY / dZ) or a yaw first.");
			return;
		}
		var (parts, dressing) = BakedMove.Group(_viewport.MapItems, it);
		var edits = BakedMove.BuildEdits(it, parts, dressing, it.PendingMove, it.PendingYawDegrees, remove);
		string json = new Newtonsoft.Json.Linq.JObject { ["edits"] = new Newtonsoft.Json.Linq.JArray(edits) }.ToString(Formatting.Indented);
		try
		{
			Clipboard.SetText(json);
			Log.Info($"level_edit spec copied ({edits.Count} edits, {(remove ? "remove" : "move / yaw")} of {BakedMove.AssetName(it)}: {parts.Count} parts + {dressing.Count} attached). Save it as a .json and run: python tools/maps/level_edit.py apply-spec <file>");
		}
		catch (Exception ex)
		{
			Log.Warn("Clipboard: " + ex.Message);
		}
	}

	// ------------------------------------------------------------------ collision overlay

	private readonly HashSet<string> _collisionLoaded = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

	private void SetCollisionOverlay(bool on)
	{
		_settings.ShowCollisionOverlay = on;
		_settings.Save();
		_viewport?.SetCollisionOverlayVisible(on);
		UpdateUnityToolbar();
		if (on)
		{
			LoadCollisionForImportedLevels();
		}
	}

	/// <summary>Every level whose collision belongs to the open map: the levels with imported render geometry PLUS the whole level set of the map (maps-edit/&lt;key&gt;/geometry/_levels.json and the geometry
	/// paks). collision used to be looked up only for levels that had imported render meshes, so levels carrying the floor / terrain collision but no (or empty) render geometry of their own
	/// (Shipyard's t2r-shipyard-assault-base-phys: 178k triangles, Seraphite Camp's t2r-sle-scar-island-logging-camp-phys: 186k) were never loaded and Alt+click / snap-to-ground fell through.</summary>
	private List<(string Stem, string? Full)> CollisionLevelStems()
	{
		List<(string Stem, string? Full)> r = new List<(string, string?)>();
		HashSet<string> seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
		if (_viewport != null)
		{
			foreach (string src in _viewport.MapItems.Select(i => i.Source).Where(s => s.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase))
			{
				string stem = Path.GetFileNameWithoutExtension(src);
				if (seen.Add(stem))
				{
					_importedPaths.TryGetValue(src, out string? full);
					r.Add((stem, full));
				}
			}
		}
		foreach (string key in new[] { _sceneKey ?? "" }.Concat(_mergedKeys).Where(k => k.Length > 0))
		{
			try
			{
				string geo = Path.Combine(MapsEditRoot, key, "geometry");
				string lv = Path.Combine(geo, "_levels.json");
				if (File.Exists(lv))
				{
					foreach (Newtonsoft.Json.Linq.JToken l in (Newtonsoft.Json.Linq.JArray?)Newtonsoft.Json.Linq.JObject.Parse(File.ReadAllText(lv))["levels"] ?? new Newtonsoft.Json.Linq.JArray())
					{
						string? name = (string?)l["level"];
						if (!string.IsNullOrEmpty(name) && !name.Contains("-audio", StringComparison.OrdinalIgnoreCase) && seen.Add(name))
						{
							r.Add((name, null));
						}
					}
				}
				if (Directory.Exists(geo))
				{
					foreach (string f in Directory.GetFiles(geo, "*.pak"))
					{
						string stem = Path.GetFileNameWithoutExtension(f);
						if (seen.Add(stem))
						{
							r.Add((stem, f));
						}
					}
				}
			}
			catch (Exception ex)
			{
				Log.Warn("Collision: reading the level set of " + key + " failed: " + ex.Message);
			}
		}
		return r;
	}

	private void LoadCollisionForImportedLevels()
	{
		if (_viewport == null)
		{
			return;
		}
		foreach (var (stem, full) in CollisionLevelStems())
		{
			if (!_collisionLoaded.Add(stem))
			{
				continue;
			}
			SetSceneStatus("Loading collision: " + stem);
			ColLoadEditedAsync(stem, full).ContinueWith(t =>
			{
				Dispatcher.BeginInvoke((Action)delegate
				{
					var r = t.IsCompletedSuccessfully ? t.Result : null;
					if (r.HasValue && _viewport != null)
					{
						try
						{
							_viewport.AddCollisionLevel(stem, r.Value.Tris, r.Value.Count);
							if (CollisionCache.OtherOf(stem) is var oth && oth.HasValue)
							{
								_viewport.SetOtherCollision(stem, oth.Value.Tris, oth.Value.Count);
								_viewport.SetOtherCollisionVisible(_settings.ShowOtherCollision);
							}
							NoteCollSource(stem, r.Value.Phys);
						}
						catch (Exception ex)
						{
							Log.Warn("Collision overlay upload failed: " + ex.Message);
						}
					}
					else
					{
						_collisionLoaded.Remove(stem);
					}
					SetSceneStatus("");
				});
			});
		}
	}

	// ------------------------------------------------------------------ async import (never blocks the UI thread while parsing)

	private void EnqueueImports(IEnumerable<string> files)
	{
		foreach (string f in files)
		{
			_importQueue.Enqueue(f);
			_importTotal++;
		}
		if (!_importRunning)
		{
			RunNextImport();
		}
	}

	private void RunNextImport()
	{
		if (_importQueue.Count == 0)
		{
			_importRunning = false;
			_importTotal = 0;
			_importDone = 0;
			SetSceneStatus("");
			if (_settings.ShowCollisionOverlay)
			{
				LoadCollisionForImportedLevels();
			}
			LoadCollisionSurfaces(false);
			_viewport?.PrepareSurfaceIndex();          // big maps: build the render surface index on the worker now, not on the first click
			ApplyGeoEditsToViewport();
			if (_freshOpen)
			{
				if (IsSpScene)
				{
					ApplySpContent();        // campaign part: its own edges / nav, no MP seals
				}
				else
				{
					LoadShippedEdges();
					LoadSeals();
				}
				LoadSpReference();
				_freshOpen = false;
				_savedTop = _document.Undo.Top;
				_dirtyFlag = false;
				UpdateTitle();
			}
			return;
		}
		_importRunning = true;
		string file = _importQueue.Dequeue();
		SetSceneStatus("Reading " + Path.GetFileName(file));
		Log.Info("Importing " + Path.GetFileName(file) + "...");
		Task.Run(() => PackageReader.ParsePackage(File.ReadAllBytes(file))).ContinueWith(t =>
		{
			Dispatcher.BeginInvoke((Action)delegate
			{
				try
				{
					if (t.IsFaulted)
					{
						Exception ex = t.Exception!.GetBaseException();
						Log.Error("Failed to import '" + Path.GetFileName(file) + "': " + ex.Message);
						ThemedMessageBox.Show(this, "Failed to import package:\n" + ex.Message, "Import Error");
					}
					else
					{
						PackageContent? content = t.Result;
						RunWithTicksSuspended(() => LoadPackageFileCore(file, content, parsed: true));
					}
				}
				finally
				{
					_importDone++;
					RunNextImport();
				}
			});
		});
	}

	/// <summary>Bookkeeping after a package was applied: full path (collision lookup), save target for an -ingame pak, hierarchy scene key.</summary>
	private void AfterPackageApplied(string fileName, PackageContent content)
	{
		_importedPaths[Path.GetFileName(fileName)] = fileName;
		if (content.Spawners != null && _savePath == null && Path.GetFileNameWithoutExtension(fileName).EndsWith("-ingame", StringComparison.OrdinalIgnoreCase))
		{
			_savePath = fileName;
			_savedTop = _document.Undo.Top;
			_dirtyFlag = false;
			_unityHierarchy?.SetSceneKey(Path.GetFileName(fileName), Path.GetFileNameWithoutExtension(fileName));
			UpdateTitle();
		}
	}

	// ------------------------------------------------------------------ save / autosave / dirty

	private bool IsDirty => _dirtyFlag || !ReferenceEquals(_document.Undo.Top, _savedTop);

	private void UpdateTitle()
	{
		string scene = _savePath != null ? Path.GetFileName(_savePath) : "Untitled";
		Title = $"{scene}{(IsDirty ? "*" : "")}{(_sceneKey != null ? $"  [map: {_sceneKey}]" : "")}{(_sceneKey != null && _srcInfo.Length > 0 ? $"  [data: {_srcInfo}]" : "")} - {_baseTitle}";
	}

	private bool ValidateForSave()
	{
		CommitPendingEdits();
		int unnamed = _document.Spawners.Count(s => string.IsNullOrWhiteSpace(s.SpawnerName));
		if (unnamed > 0)
		{
			ThemedMessageBox.Show(this, $"Cannot save: {unnamed} object(s) have no name.", "Save");
			return false;
		}
		List<string> dups = (from s in _document.Spawners group s by s.SpawnerName into g where g.Count() > 1 select $"{g.Key}  (x{g.Count()})").ToList();
		if (dups.Count > 0)
		{
			ThemedMessageBox.Show(this, "Cannot save: some objects share a name (names become game SIDs):\n\n" + string.Join("\n", dups.Take(12)), "Save");
			return false;
		}
		return true;
	}

	private void WritePackage(string path)
	{
		string tmp = path + ".saving";
		List<Spawner> saved = _document.Spawners.Where(s => !s.SpawnerName.StartsWith("__slot-", StringComparison.Ordinal) && !IsBenchMarker(s) && !IsSpName(s.SpawnerName)).ToList();   // temporary loot-slot editors are never saved
		PackageWriter.BuildPackage(tmp, saved, _navDoc.HasMeshes ? _navDoc.Meshes : null, _regionDoc.HasRegions ? _regionDoc.Tree : null, _levelInfo.IsEmpty ? null : _levelInfo, _featureDoc.HasFeatures ? _featureDoc.Features : null);
		File.Move(tmp, path, overwrite: true);
		Pak68Generator.Generate(path, saved);
	}

	private void SaveScene(bool saveAs)
	{
		if (!ValidateForSave())
		{
			return;
		}
		string? path = _savePath;
		if (saveAs || path == null)
		{
			SaveFileDialog d = new SaveFileDialog
			{
				Title = "Save Scene (-ingame package)",
				Filter = "Naughty Dog Package (*.pak)|*.pak",
				FileName = path != null ? Path.GetFileName(path) : "custom-package-ingame.pak",
				InitialDirectory = path != null ? Path.GetDirectoryName(path) : ""
			};
			if (d.ShowDialog(this) != true)
			{
				return;
			}
			path = d.FileName;
		}
		if (!ConfirmSaveTarget(path))
		{
			return;
		}
		try
		{
			if (File.Exists(path))
			{
				string dir = Path.Combine(AppPaths.BaseDirectory, "backups");
				Directory.CreateDirectory(dir);
				string bak = Path.Combine(dir, $"{Path.GetFileNameWithoutExtension(path)}.{DateTime.Now:yyyyMMdd-HHmmss}.pak");
				File.Copy(path, bak, overwrite: true);
				foreach (FileInfo old in new DirectoryInfo(dir).GetFiles(Path.GetFileNameWithoutExtension(path) + ".*.pak").OrderByDescending(f => f.LastWriteTimeUtc).Skip(30))
				{
					old.Delete();
				}
			}
			WritePackage(path);
			bool keyChanged = !string.Equals(_savePath, path, StringComparison.OrdinalIgnoreCase);
			_savePath = path;
			_sceneKey = MarkerKey(path) ?? Path.GetFileNameWithoutExtension(path);
			SaveSpEdits();
			SaveUserEdges();
			SaveStageSidecar();
			SaveMaterialUse();
			_savedTop = _document.Undo.Top;
			_dirtyFlag = false;
			if (keyChanged)
			{
				_unityHierarchy?.SetSceneKey(Path.GetFileName(path), Path.GetFileNameWithoutExtension(path));
			}
			_unityHierarchy?.SaveFolders();
			UpdateTitle();
			_overlay?.Surface.ShowNotice("Saved " + Path.GetFileName(path));
			Log.Info($"Saved {Path.GetFileName(path)} ({_document.Spawners.Count} objects). Backup of the previous file in backups\\.");
			UpdateNavPanelSummary();
			UpdateRegionPanelSummary();
		}
		catch (Exception ex)
		{
			Log.Error("Save failed: " + ex.Message);
			ThemedMessageBox.Show(this, "Save failed:\n" + ex.Message, "Save");
		}
	}

	private void Autosave()
	{
		if (!_settings.AutosaveEnabled || !IsDirty || _document.Spawners.Count == 0)
		{
			return;
		}
		if (_document.Spawners.Any(s => string.IsNullOrWhiteSpace(s.SpawnerName)) || _document.Spawners.GroupBy(s => s.SpawnerName).Any(g => g.Count() > 1))
		{
			return;
		}
		try
		{
			string dir = Path.Combine(AppPaths.BaseDirectory, "autosave");
			Directory.CreateDirectory(dir);
			string name = _savePath != null ? Path.GetFileNameWithoutExtension(_savePath) : "untitled-ingame";
			string path = Path.Combine(dir, name + ".pak");
			string tmp = path + ".saving";
			PackageWriter.BuildPackage(tmp, _document.Spawners, _navDoc.HasMeshes ? _navDoc.Meshes : null, _regionDoc.HasRegions ? _regionDoc.Tree : null, _levelInfo.IsEmpty ? null : _levelInfo, _featureDoc.HasFeatures ? _featureDoc.Features : null);
			File.Move(tmp, path, overwrite: true);
			Log.Info("Autosaved to autosave\\" + Path.GetFileName(path) + " (your scene file is unchanged until Ctrl+S).");
		}
		catch (Exception ex)
		{
			Log.Warn("Autosave failed: " + ex.Message);
		}
	}

	private void OpenPreferences()
	{
		PreferencesWindow w = new PreferencesWindow(this, _settings, VramInfo.DedicatedBytes, _viewport?.MapTrianglesLoaded ?? 0, _viewport?.MapTriangleCap ?? 0);
		if (w.ShowDialog() == true)
		{
			_viewport?.ApplySnapping();
			if (_autosaveTimer != null)
			{
				_autosaveTimer.Interval = TimeSpan.FromMinutes(Math.Max(1, _settings.AutosaveMinutes));
			}
			UpdateWarnBar();
			UpdateUnityToolbar();
		}
	}

	private bool _closingConfirmed;
	private bool _unityReady;

	/// <summary>Runs before the Closing handlers (classic Window_Closing disposes the viewport), so Cancel keeps the editor intact.</summary>
	protected override void OnClosing(CancelEventArgs e)
	{
		if (_unityReady)
		{
			UnityClosing(e);
			if (e.Cancel)
			{
				return;
			}
		}
		base.OnClosing(e);
	}

	private void UnityClosing(CancelEventArgs e)
	{
		if (!_closingConfirmed && IsDirty && _document.Spawners.Count > 0)
		{
			MessageBoxResult r = MessageBox.Show(this, $"Save changes to {(_savePath != null ? Path.GetFileName(_savePath) : "the scene")} before closing?", "Unsaved changes", MessageBoxButton.YesNoCancel, MessageBoxImage.Question);
			if (r == MessageBoxResult.Cancel)
			{
				e.Cancel = true;
				return;
			}
			if (r == MessageBoxResult.Yes)
			{
				SaveScene(saveAs: false);
				if (IsDirty)
				{
					e.Cancel = true;
					return;
				}
			}
		}
		_closingConfirmed = true;
		SaveLayout();
		_unityHierarchy?.SaveFolders();
		_overlay?.Close();
	}
}
