using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Numerics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using TLOUSceneEditor.Core;
using TLOUSceneEditor.Editing;
using TLOUSceneEditor.UI;
using TLOUSceneEditor.Viewport;

namespace TLOUSceneEditor.Unity;

/// <summary>Collapsible component section (Unity inspector style).</summary>
public sealed class Foldout : StackPanel
{
	private readonly StackPanel _body = new StackPanel { Margin = new Thickness(10, 2, 0, 6) };
	private readonly TextBlock _arrow = new TextBlock { FontFamily = new FontFamily("Segoe MDL2 Assets"), FontSize = 9, Width = 14, VerticalAlignment = VerticalAlignment.Center, Foreground = HierarchyPanel.SecondaryBrush };
	private readonly DockPanel _header = new DockPanel { Background = new SolidColorBrush(Color.FromRgb(0x33, 0x33, 0x36)), Height = 22, Margin = new Thickness(-4, 6, -4, 0) };
	private bool _open = true;

	public StackPanel Body => _body;

	public DockPanel Header => _header;

	public Foldout(string title, string glyph)
	{
		_header.Children.Add(_arrow);
		TextBlock ic = new TextBlock { Text = glyph, FontFamily = new FontFamily("Segoe MDL2 Assets"), FontSize = 11, Margin = new Thickness(0, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center, Foreground = HierarchyPanel.AccentBrush };
		_header.Children.Add(ic);
		_header.Children.Add(new TextBlock { Text = title, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center, Foreground = HierarchyPanel.PrimaryBrush });
		_header.MouseLeftButtonDown += (_, e) =>
		{
			if (e.OriginalSource is FrameworkElement fe && fe is not TextBlock && fe != _header)
			{
				return;
			}
			_open = !_open;
			_body.Visibility = _open ? Visibility.Visible : Visibility.Collapsed;
			UpdateArrow();
		};
		UpdateArrow();
		Children.Add(_header);
		Children.Add(_body);
	}

	public void AddHeaderButton(UIElement b)
	{
		DockPanel.SetDock(b, Dock.Right);
		_header.Children.Insert(0, b);
	}

	private void UpdateArrow()
	{
		_arrow.Text = _open ? "" : "";
	}
}

/// <summary>Position / Rotation / Scale with Unity label scrubbing (drag the X / Y / Z label), mixed values for multi-selection,
/// reset / copy / paste. All edits are undoable (one step per scrub or typed value).</summary>
public sealed class TransformSection : StackPanel
{
	private readonly EditorDocument _doc;
	private readonly EditorSettings _settings;
	private readonly TextBox[,] _boxes = new TextBox[3, 3];
	private bool _updating;
	private static Vector3[]? _clipboard;   // pos, rot, scale

	// scrub state
	private int _scrubRow = -1;
	private int _scrubAxis = -1;
	private Point _scrubStart;
	private List<(Spawner Spawner, Vector3 OldPosition, Vector3 OldRotation, Vector3 OldScale, Quaternion? OldSourceQuat)>? _scrubBefore;

	public TransformSection(EditorDocument doc, EditorSettings settings)
	{
		_doc = doc;
		_settings = settings;
		string[] rows = { "Position", "Rotation", "Scale" };
		string[] axes = { "X", "Y", "Z" };
		Brush[] axisBrush = { new SolidColorBrush(Color.FromRgb(0xE0, 0x5A, 0x5A)), new SolidColorBrush(Color.FromRgb(0x84, 0xC9, 0x50)), new SolidColorBrush(Color.FromRgb(0x50, 0x96, 0xF0)) };
		for (int r = 0; r < 3; r++)
		{
			Grid g = new Grid { Margin = new Thickness(0, 2, 0, 2) };
			g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(62) });
			for (int a = 0; a < 3; a++)
			{
				g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(14) });
				g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
			}
			TextBlock name = new TextBlock { Text = rows[r], VerticalAlignment = VerticalAlignment.Center, Foreground = HierarchyPanel.SecondaryBrush, Cursor = Cursors.SizeWE, ToolTip = "Drag to scrub X (Unity); Shift = faster, Alt = slower, Ctrl = snap" };
			int rr = r;
			AttachScrub(name, rr, 0);
			g.Children.Add(name);
			for (int a = 0; a < 3; a++)
			{
				TextBlock lab = new TextBlock { Text = axes[a], Foreground = axisBrush[a], FontWeight = FontWeights.Bold, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center, Cursor = Cursors.SizeWE, Background = Brushes.Transparent, ToolTip = "Drag to scrub" };
				Grid.SetColumn(lab, 1 + a * 2);
				AttachScrub(lab, rr, a);
				g.Children.Add(lab);
				TextBox tb = new TextBox { Margin = new Thickness(0, 0, 3, 0), MinWidth = 30 };
				Grid.SetColumn(tb, 2 + a * 2);
				int aa = a;
				tb.KeyDown += (_, e) =>
				{
					if (e.Key == Key.Return)
					{
						Commit(rr, aa);
						e.Handled = true;
					}
					else if (e.Key == Key.Escape)
					{
						Refresh();
						e.Handled = true;
					}
				};
				tb.LostKeyboardFocus += (_, _) => Commit(rr, aa);
				_boxes[r, a] = tb;
				g.Children.Add(tb);
			}
			Children.Add(g);
		}
		doc.SelectionChanged += _ => Refresh();
		doc.SpawnerChanged += s =>
		{
			if (_scrubRow < 0 && doc.Selection.Contains(s))
			{
				Refresh();
			}
		};
	}

	public ContextMenu BuildMenu()
	{
		ContextMenu m = new ContextMenu();
		void Add(string h, Action a, bool enabled = true)
		{
			MenuItem mi = new MenuItem { Header = h, IsEnabled = enabled };
			mi.Click += (_, _) => a();
			m.Items.Add(mi);
		}
		Add("Reset", () => Apply("Reset transform", s => { s.RotationEuler = Vector3.Zero; s.Scale = Vector3.One; }));
		Add("Reset Position", () => Apply("Reset position", s => s.Position = Vector3.Zero));
		Add("Reset Rotation", () => Apply("Reset rotation", s => s.RotationEuler = Vector3.Zero));
		Add("Reset Scale", () => Apply("Reset scale", s => s.Scale = Vector3.One));
		m.Items.Add(new Separator());
		Add("Copy Component", () =>
		{
			Spawner? p = _doc.Selected;
			if (p != null)
			{
				_clipboard = new[] { p.Position, p.RotationEuler, p.Scale };
				try
				{
					Clipboard.SetText(string.Create(CultureInfo.InvariantCulture, $"Position {p.Position.X:0.####}, {p.Position.Y:0.####}, {p.Position.Z:0.####}  Rotation {p.RotationEuler.X:0.###}, {p.RotationEuler.Y:0.###}, {p.RotationEuler.Z:0.###}  Scale {p.Scale.X:0.###}, {p.Scale.Y:0.###}, {p.Scale.Z:0.###}"));
				}
				catch
				{
				}
			}
		});
		Add("Paste Component Values", () =>
		{
			if (_clipboard != null)
			{
				Vector3[] c = _clipboard;
				Apply("Paste transform", s => { s.Position = c[0]; s.RotationEuler = c[1]; s.Scale = c[2]; });
			}
		}, _clipboard != null);
		Add("Paste Position", () => { if (_clipboard != null) { Vector3 v = _clipboard[0]; Apply("Paste position", s => s.Position = v); } }, _clipboard != null);
		Add("Paste Rotation", () => { if (_clipboard != null) { Vector3 v = _clipboard[1]; Apply("Paste rotation", s => s.RotationEuler = v); } }, _clipboard != null);
		Add("Paste Scale", () => { if (_clipboard != null) { Vector3 v = _clipboard[2]; Apply("Paste scale", s => s.Scale = v); } }, _clipboard != null);
		return m;
	}

	private void Apply(string what, Action<Spawner> edit)
	{
		List<Spawner> sel = _doc.Selection.ToList();
		if (sel.Count == 0)
		{
			return;
		}
		var before = sel.Select(s => (s, s.Position, s.RotationEuler, s.Scale, s.SourceRotationQuaternion)).ToList();
		foreach (Spawner s in sel)
		{
			edit(s);
			_doc.NotifyChanged(s);
		}
		_doc.RecordTransformEdits(before);
		Log.Info($"{what} ({sel.Count} object(s)).");
		Refresh();
	}

	private static Vector3 Get(Spawner s, int row) => row == 0 ? s.Position : row == 1 ? s.RotationEuler : s.Scale;

	private static void Set(Spawner s, int row, Vector3 v)
	{
		if (row == 0)
		{
			s.Position = v;
		}
		else if (row == 1)
		{
			s.RotationEuler = v;
		}
		else
		{
			s.Scale = v;
		}
	}

	private static float Comp(Vector3 v, int a) => a == 0 ? v.X : a == 1 ? v.Y : v.Z;

	private static Vector3 WithComp(Vector3 v, int a, float x) => a == 0 ? new Vector3(x, v.Y, v.Z) : a == 1 ? new Vector3(v.X, x, v.Z) : new Vector3(v.X, v.Y, x);

	public void Refresh()
	{
		List<Spawner> sel = _doc.Selection.ToList();
		_updating = true;
		for (int r = 0; r < 3; r++)
		{
			for (int a = 0; a < 3; a++)
			{
				TextBox tb = _boxes[r, a];
				if (tb.IsKeyboardFocusWithin)
				{
					continue;
				}
				if (sel.Count == 0)
				{
					tb.Text = "";
					continue;
				}
				float v0 = Comp(Get(sel[0], r), a);
				bool same = sel.All(s => MathF.Abs(Comp(Get(s, r), a) - v0) < 1E-5f);
				tb.Text = same ? v0.ToString(r == 1 ? "0.###" : "0.####", CultureInfo.InvariantCulture) : "—";
			}
		}
		_updating = false;
	}

	/// <summary>self-test hook: types text into a Transform field and commits it like Enter does.</summary>
	internal void TestCommit(int row, int axis, string text)
	{
		_boxes[row, axis].Text = text;
		Commit(row, axis);
	}

	private void Commit(int row, int axis)
	{
		if (_updating)
		{
			return;
		}
		string t = _boxes[row, axis].Text.Trim();
		if (t == "—" || t.Length == 0)
		{
			return;
		}
		if (UnityExpression.IsPerObject(t))
		{
			// Unity: L(a,b) ramp, R(a,b) random, += -= *= /= evaluated per selected object
			List<Spawner> all = _doc.Selection.ToList();
			List<float> vals = new List<float>();
			for (int i = 0; i < all.Count; i++)
			{
				if (!UnityExpression.TryEvaluate(t, Comp(Get(all[i], row), axis), i, all.Count, out float pv))
				{
					Refresh();
					return;
				}
				vals.Add(pv);
			}
			if (all.Count == 0)
			{
				return;
			}
			var before0 = all.Select(s => (s, s.Position, s.RotationEuler, s.Scale, s.SourceRotationQuaternion)).ToList();
			for (int i = 0; i < all.Count; i++)
			{
				Set(all[i], row, WithComp(Get(all[i], row), axis, vals[i]));
				_doc.NotifyChanged(all[i]);
			}
			_doc.RecordTransformEdits(before0);
			Refresh();
			return;
		}
		if (!TryEval(t, out float v))
		{
			Refresh();
			return;
		}
		List<Spawner> sel = _doc.Selection.ToList();
		if (sel.Count == 0 || sel.All(s => MathF.Abs(Comp(Get(s, row), axis) - v) < 1E-6f))
		{
			return;
		}
		var before = sel.Select(s => (s, s.Position, s.RotationEuler, s.Scale, s.SourceRotationQuaternion)).ToList();
		foreach (Spawner s in sel)
		{
			Set(s, row, WithComp(Get(s, row), axis, v));
			_doc.NotifyChanged(s);
		}
		_doc.RecordTransformEdits(before);
		Refresh();
	}

	/// <summary>Number or simple expression (Unity accepts "1+2", "*2" is not needed here).</summary>
	private static bool TryEval(string t, out float v)
	{
		if (float.TryParse(t, NumberStyles.Float, CultureInfo.InvariantCulture, out v))
		{
			return true;
		}
		// Unity expression syntax (functions, pi, ^) instead of System.Data Compute
		return UnityExpression.TryEvaluate(t, 0f, 0, 1, out v);
	}

	private void AttachScrub(FrameworkElement el, int row, int axis)
	{
		el.MouseLeftButtonDown += (_, e) =>
		{
			if (_doc.Selection.Count == 0)
			{
				return;
			}
			_scrubRow = row;
			_scrubAxis = axis;
			_scrubStart = e.GetPosition(this);
			_scrubBefore = _doc.Selection.Select(s => (s, s.Position, s.RotationEuler, s.Scale, s.SourceRotationQuaternion)).ToList();
			el.CaptureMouse();
			e.Handled = true;
		};
		el.MouseMove += (_, e) =>
		{
			if (_scrubRow < 0 || _scrubBefore == null || !el.IsMouseCaptured)
			{
				return;
			}
			double dx = e.GetPosition(this).X - _scrubStart.X;
			float step = row == 0 ? 0.02f : row == 1 ? 0.5f : 0.01f;
			if (Keyboard.Modifiers.HasFlag(ModifierKeys.Shift))
			{
				step *= 4f;
			}
			if (Keyboard.Modifiers.HasFlag(ModifierKeys.Alt))
			{
				step *= 0.25f;
			}
			float delta = (float)dx * step;
			if (Keyboard.Modifiers.HasFlag(ModifierKeys.Control))
			{
				float snap = row == 0 ? _settings.TranslationSnap : row == 1 ? _settings.RotationSnapDegrees : _settings.ScalingSnap;
				if (snap > 0)
				{
					delta = MathF.Round(delta / snap) * snap;
				}
			}
			foreach (var b in _scrubBefore)
			{
				Vector3 start = row == 0 ? b.OldPosition : row == 1 ? b.OldRotation : b.OldScale;
				Set(b.Spawner, row, WithComp(start, _scrubAxis, Comp(start, _scrubAxis) + delta));
				_doc.NotifyChanged(b.Spawner);
			}
			Refresh();
		};
		el.MouseLeftButtonUp += (_, _) =>
		{
			if (_scrubRow >= 0 && _scrubBefore != null)
			{
				bool changed = _scrubBefore.Any(b => b.Spawner.Position != b.OldPosition || b.Spawner.RotationEuler != b.OldRotation || b.Spawner.Scale != b.OldScale);
				if (changed)
				{
					_doc.RecordTransformEdits(_scrubBefore);
				}
			}
			_scrubRow = -1;
			_scrubBefore = null;
			el.ReleaseMouseCapture();
			Refresh();
		};
	}
}

/// <summary>Reorganizes the classic properties panel into Unity component sections and adds the level-object inspector.</summary>
public sealed class InspectorUnity
{
	private readonly PropertiesPanel _panel;
	private readonly EditorDocument _doc;
	private readonly EditorSettings _settings;
	private readonly ViewportHost? _viewport;
	private readonly TextBlock _multiBanner = new TextBlock { TextWrapping = TextWrapping.Wrap, Foreground = HierarchyPanel.FolderBrush, Margin = new Thickness(0, 0, 0, 4) };
	private readonly TextBlock _artCollision = new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = 11, Margin = new Thickness(0, 3, 0, 0) };
	private readonly StackPanel _mapPanel = new StackPanel { Visibility = Visibility.Collapsed };
	private TransformSection? _transform;

	/// <summary>self-test access to the Transform section.</summary>
	internal TransformSection? TransformForTest => _transform;

	/// <summary>Map kit section (item spawner checklist, loot slot editor): filled by MainWindow.MapKit.cs.</summary>
	public readonly Foldout KitFoldout = new Foldout("Map kit", "");

	/// <summary>Main-window actions for level objects: ("convertprop" | "visualprop" | "levelspec-remove" | "levelspec-move", item).</summary>
	public event Action<string, MapItem>? MapAction;

	/// <summary>Art group picker requested (opens the picker for the selection).</summary>
	public event Action? PickArtGroup;

	public InspectorUnity(PropertiesPanel panel, EditorDocument doc, EditorSettings settings, ViewportHost? viewport)
	{
		_panel = panel;
		_doc = doc;
		_settings = settings;
		_viewport = viewport;
	}

	public void Install()
	{
		if (_viewport != null)
		{
			_viewport.PropCollisionLoaded += art =>
			{
				if (_doc.Selected != null && string.Equals(_doc.Selected.ArtGroup, art, StringComparison.OrdinalIgnoreCase))
				{
					RefreshArtCollision();
				}
			};
		}
		StackPanel cp = _panel.ContentPanel;
		List<UIElement> kids = cp.Children.Cast<UIElement>().ToList();
		cp.Children.Clear();
		UIElement? Find(Func<UIElement, bool> f) => kids.FirstOrDefault(f);
		Label? LabelOf(string content) => kids.OfType<Label>().FirstOrDefault(l => (l.Content as string) == content);
		TextBlock? TitleOf(string text) => kids.OfType<TextBlock>().FirstOrDefault(t => t.Text == text);

		cp.Children.Add(_multiBanner);
		// header: name + process type (Unity: object header)
		Grid head = new Grid { Margin = new Thickness(0, 0, 0, 2) };
		head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(22) });
		head.ColumnDefinitions.Add(new ColumnDefinition());
		head.Children.Add(new TextBlock { Text = "", FontFamily = new FontFamily("Segoe MDL2 Assets"), FontSize = 15, Foreground = HierarchyPanel.AccentBrush, VerticalAlignment = VerticalAlignment.Center });
		Detach(_panel.NameBox);
		Grid.SetColumn(_panel.NameBox, 1);
		_panel.NameBox.FontSize = 13;
		head.Children.Add(_panel.NameBox);
		cp.Children.Add(head);
		Grid pt = new Grid { Margin = new Thickness(0, 4, 0, 0) };
		pt.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(86) });
		pt.ColumnDefinitions.Add(new ColumnDefinition());
		pt.Children.Add(new TextBlock { Text = "Process Type", VerticalAlignment = VerticalAlignment.Center, Foreground = HierarchyPanel.SecondaryBrush });
		Detach(_panel.ProcessTypeCombo);
		Grid.SetColumn(_panel.ProcessTypeCombo, 1);
		pt.Children.Add(_panel.ProcessTypeCombo);
		cp.Children.Add(pt);
		KitFoldout.Visibility = Visibility.Collapsed;
		cp.Children.Add(KitFoldout);

		// Transform
		Foldout tf = new Foldout("Transform", "");
		_transform = new TransformSection(_doc, _settings);
		tf.Body.Children.Add(_transform);
		Button menu = new Button { Content = "", FontFamily = new FontFamily("Segoe MDL2 Assets"), Width = 22, Height = 18, Padding = new Thickness(0), Margin = new Thickness(0, 0, 4, 0), ToolTip = "Reset / Copy / Paste", Background = Brushes.Transparent, BorderThickness = new Thickness(0) };
		menu.Click += (_, _) =>
		{
			ContextMenu m = _transform.BuildMenu();
			m.PlacementTarget = menu;
			m.IsOpen = true;
		};
		tf.AddHeaderButton(menu);
		tf.Header.ContextMenuOpening += (_, e) =>
		{
			tf.Header.ContextMenu = _transform.BuildMenu();
		};
		tf.Header.ContextMenu = _transform.BuildMenu();
		cp.Children.Add(tf);

		// Art group
		Foldout art = new Foldout("Art Group", "");
		DockPanel artRow = new DockPanel();
		Button pick = new Button { Content = "", FontFamily = new FontFamily("Segoe MDL2 Assets"), Width = 26, Margin = new Thickness(3, 0, 0, 0), ToolTip = "Pick an art group (searchable)" };
		pick.Click += (_, _) => PickArtGroup?.Invoke();
		DockPanel.SetDock(pick, Dock.Right);
		artRow.Children.Add(pick);
		Detach(_panel.ArtGroupBox);
		artRow.Children.Add(_panel.ArtGroupBox);
		art.Body.Children.Add(artRow);
		art.Body.Children.Add(_artCollision);
		cp.Children.Add(art);

		// Spawner (parent, flags, properties)
		Foldout sp = new Foldout("Spawner", "");
		Grid par = new Grid { Margin = new Thickness(0, 0, 0, 4) };
		par.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(86) });
		par.ColumnDefinitions.Add(new ColumnDefinition());
		par.Children.Add(new TextBlock { Text = "Parent", VerticalAlignment = VerticalAlignment.Center, Foreground = HierarchyPanel.SecondaryBrush });
		Detach(_panel.ParentCombo);
		Grid.SetColumn(_panel.ParentCombo, 1);
		par.Children.Add(_panel.ParentCombo);
		sp.Body.Children.Add(par);
		Detach(_panel.AutoSpawnCheck);
		Detach(_panel.MultiSpawnCheck);
		StackPanel flags = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 4) };
		flags.Children.Add(_panel.AutoSpawnCheck);
		_panel.MultiSpawnCheck.Margin = new Thickness(12, _panel.MultiSpawnCheck.Margin.Top, 0, 0);
		flags.Children.Add(_panel.MultiSpawnCheck);
		sp.Body.Children.Add(flags);
		sp.Body.Children.Add(new TextBlock { Text = "Properties", Foreground = HierarchyPanel.SecondaryBrush, Margin = new Thickness(0, 4, 0, 2) });
		Detach(_panel.PropertyListPanel);
		sp.Body.Children.Add(_panel.PropertyListPanel);
		UIElement? addGrid = Find(k => k is Grid g && g.Children.OfType<ComboBox>().Any(c => c == _panel.AddPropertyCombo));
		if (addGrid != null)
		{
			sp.Body.Children.Add(addGrid);
		}
		cp.Children.Add(sp);

		Foldout notes = new Foldout("Notes", "");
		Detach(_panel.NotesBox);
		notes.Body.Children.Add(_panel.NotesBox);
		cp.Children.Add(notes);
		Detach(_panel.SidInfo);
		cp.Children.Add(_panel.SidInfo);

		// level-object inspector at the top of the root panel
		_panel.RootPanel.Children.Insert(0, _mapPanel);
		_doc.SelectionChanged += _ => Refresh();
		_doc.SpawnerChanged += s =>
		{
			if (s == _doc.Selected)
			{
				RefreshArtCollision();
			}
		};
		if (_viewport != null)
		{
			_viewport.MapSelectionChanged += _ => Refresh();
			_viewport.MapSelectionSetChanged += Refresh;
		}
		Refresh();
	}

	private static void Detach(FrameworkElement e)
	{
		if (e.Parent is Panel p)
		{
			p.Children.Remove(e);
		}
	}

	private void Refresh()
	{
		int n = _doc.Selection.Count;
		_multiBanner.Visibility = n > 1 ? Visibility.Visible : Visibility.Collapsed;
		_multiBanner.Text = n > 1 ? $"{n} objects selected. Transform edits apply to all of them (mixed values show —); the other fields edit '{_doc.Selected?.SpawnerName}'." : "";
		_transform?.Refresh();
		RefreshArtCollision();
		IReadOnlyList<MapItem> mapSel = n == 0 && _viewport != null ? _viewport.SelectedMapItems : Array.Empty<MapItem>();
		BuildMapPanel(mapSel);
		if (mapSel.Count > 0)
		{
			_panel.Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Background, (Action)(() =>
			{
				if (_mapPanel.Visibility == Visibility.Visible)
				{
					_panel.EmptyHint.Visibility = Visibility.Collapsed;
					_panel.LevelInfoPanel.Visibility = Visibility.Collapsed;
				}
			}));
		}
	}

	private void RefreshArtCollision()
	{
		Spawner? s = _doc.Selected;
		if (s == null || string.IsNullOrEmpty(s.ArtGroup))
		{
			_artCollision.Text = "";
			return;
		}
		int? measured = _viewport?.PropCollisionTriangles(s.ArtGroup);
		if (measured == null && _viewport != null)
		{
			_viewport.RequestPropCollision(s.ArtGroup);
		}
		if (measured > 0)
		{
			_artCollision.Foreground = HierarchyPanel.LevelBrush;
			_artCollision.Text = $"✔ Collision: {measured:N0} triangles from its actor (orange in the Collision overlay, yellow when selected).";
			return;
		}
		if (measured == 0)
		{
			_artCollision.Foreground = ConsolePanel.ErrorBrush;
			_artCollision.Text = "✖ No collision: this actor has no Havok shapes, players walk through it.";
			return;
		}
		CollisionActor? a = CollisionCatalog.Find(s.ArtGroup);
		if (a != null && !a.GlassOnly)
		{
			_artCollision.Foreground = HierarchyPanel.LevelBrush;
			_artCollision.Text = $"✔ Carries its own collision ({a.Collision}, {a.SizeX:0.##} x {a.SizeY:0.##} x {a.SizeZ:0.##} m). Needs its actor line in the pak68 sidecar (written on save).";
		}
		else if (a != null)
		{
			_artCollision.Foreground = ConsolePanel.WarnBrush;
			_artCollision.Text = "⚠ Glass / mirror collision only: players walk through the body.";
		}
		else
		{
			_artCollision.Foreground = HierarchyPanel.FaintBrush;
			_artCollision.Text = measured == null ? "Checking the actor's collision..." : "No catalogued collision for this art group (re/maps/house-actors-catalog.tsv): it may be visual only in game.";
		}
	}

	private static TextBlock Row(string k, string v)
	{
		TextBlock t = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 1, 0, 1), Foreground = HierarchyPanel.SecondaryBrush };
		t.Inlines.Add(new System.Windows.Documents.Run(k + "  ") { Foreground = HierarchyPanel.FaintBrush });
		t.Inlines.Add(new System.Windows.Documents.Run(v));
		return t;
	}

	// ------------------------------------------------------------------ "Enable editing" for level objects 

	/// <summary>Wired by MainWindow (MainWindow.LevelXf.cs).</summary>
	public Func<bool>? XfEnabled;

	public Action<bool>? XfSetEnabled;

	public Action<Matrix4x4>? XfApplyDelta;

	public Action<MapItem, Matrix4x4>? XfSetWorld;

	public Action? XfRevert;

	public Func<IEnumerable<MapItem>, int>? XfCollCount;

	public Func<MapItem, bool>? XfCollLoaded;

	public Func<IEnumerable<MapItem>, Vector3>? XfPivot;

	/// <summary>Rebuilds the level-object panel (selection or transform changed).</summary>
	public void RefreshMapPanel() => Refresh();

	private static TextBox NumBox(float v)
	{
		return new TextBox { Text = v.ToString("0.###", CultureInfo.InvariantCulture), Margin = new Thickness(0, 0, 3, 0) };
	}

	private static bool ReadFloats(TextBox[] t, out float[] v)
	{
		v = new float[t.Length];
		for (int i = 0; i < t.Length; i++)
		{
			if (!float.TryParse(t[i].Text.Trim().Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out v[i]))
			{
				return false;
			}
		}
		return true;
	}

	private Foldout BuildEditFoldout(IReadOnlyList<MapItem> sel, MapItem primary)
	{
		Foldout f = new Foldout("Edit level object", "");
		int editable = sel.Count(s => s.RecordOffset >= 0);
		bool on = XfEnabled?.Invoke() == true;
		CheckBox enable = new CheckBox
		{
			Content = sel.Count > 1 ? $"Enable editing ({editable} of {sel.Count} objects)" : "Enable editing",
			IsChecked = on,
			IsEnabled = editable > 0,
			FontWeight = FontWeights.SemiBold,
			Foreground = HierarchyPanel.PrimaryBrush,
			Margin = new Thickness(0, 2, 0, 4),
			ToolTip = "Turns the selected level objects into movable objects: the move / rotate / scale handle (W / E / R) appears and the object moves in the viewport while you drag. Its collision goes with it."
		};
		enable.Checked += (_, _) => XfSetEnabled?.Invoke(true);
		enable.Unchecked += (_, _) => XfSetEnabled?.Invoke(false);
		f.Body.Children.Add(enable);
		f.Body.Children.Add(new TextBlock
		{
			Text = editable == 0
				? "These objects have no placement record (baked in world space), so they cannot be moved as a whole. Use Geometry edit (Ctrl+Shift+G) to select triangles / vertices and move or cut them."
				: "Ctrl+click adds / removes more level objects. With editing on: W move, E rotate, R scale (X = global / local, snapping as for markers). The collision inside the object's box moves with it. Ctrl+Z undoes. Single triangles or vertices: Geometry edit (Ctrl+Shift+G).",
			TextWrapping = TextWrapping.Wrap,
			Foreground = HierarchyPanel.FaintBrush,
			FontSize = 11,
			Margin = new Thickness(0, 0, 0, 4)
		});
		if (editable == 0)
		{
			return f;
		}
		List<MapItem> ed = sel.Where(s => s.RecordOffset >= 0).ToList();
		if (sel.Count > 1)
		{
			StackPanel names = new StackPanel();
			foreach (MapItem s in sel.Take(8))
			{
				names.Children.Add(new TextBlock { Text = (s.RecordOffset < 0 ? "(no record) " : "") + s.Name, Foreground = HierarchyPanel.SecondaryBrush, TextTrimming = TextTrimming.CharacterEllipsis, FontSize = 11 });
			}
			if (sel.Count > 8)
			{
				names.Children.Add(new TextBlock { Text = $"... and {sel.Count - 8} more", Foreground = HierarchyPanel.FaintBrush, FontSize = 11 });
			}
			f.Body.Children.Add(names);
		}
		bool single = ed.Count == 1;
		Vector3 pos, eul, scl;
		bool decomposed;
		if (single)
		{
			decomposed = Matrix4x4.Decompose(primary.Transform, out Vector3 sc, out Quaternion q, out Vector3 tr) && sc.X > 0 && sc.Y > 0 && sc.Z > 0;
			pos = tr;
			scl = sc;
			eul = decomposed ? EulerMath.QuaternionToEulerDegrees(Quaternion.Normalize(q)) : Vector3.Zero;
		}
		else
		{
			pos = XfPivot?.Invoke(ed) ?? Vector3.Zero;      // group: the shared pivot; the rows below are RELATIVE
			eul = Vector3.Zero;
			scl = Vector3.One;
			decomposed = true;
		}
		Grid g = new Grid { Margin = new Thickness(0, 2, 0, 2) };
		g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(70) });
		for (int i = 0; i < 3; i++)
		{
			g.ColumnDefinitions.Add(new ColumnDefinition());
		}
		string[] rows = single ? new[] { "Position", "Rotation", "Scale" } : new[] { "Move by", "Rotate by", "Scale by" };
		Vector3[] vals = { single ? pos : Vector3.Zero, eul, scl };
		TextBox[][] boxes = new TextBox[3][];
		for (int r = 0; r < 3; r++)
		{
			g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
			TextBlock lab = new TextBlock { Text = rows[r], Foreground = HierarchyPanel.FaintBrush, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 1, 0, 1) };
			Grid.SetRow(lab, r);
			g.Children.Add(lab);
			boxes[r] = new TextBox[3];
			float[] v = { vals[r].X, vals[r].Y, vals[r].Z };
			for (int c = 0; c < 3; c++)
			{
				TextBox tb = NumBox(v[c]);
				tb.IsEnabled = on && decomposed;
				tb.Margin = new Thickness(c == 0 ? 0 : 2, 1, 0, 1);
				Grid.SetRow(tb, r);
				Grid.SetColumn(tb, c + 1);
				g.Children.Add(tb);
				boxes[r][c] = tb;
			}
		}
		f.Body.Children.Add(g);
		Action apply = () =>
		{
			if (!ReadFloats(boxes[0], out float[] p) || !ReadFloats(boxes[1], out float[] e) || !ReadFloats(boxes[2], out float[] s))
			{
				return;
			}
			Vector3 sv = new Vector3(MathF.Max(0.01f, MathF.Abs(s[0])), MathF.Max(0.01f, MathF.Abs(s[1])), MathF.Max(0.01f, MathF.Abs(s[2])));
			Quaternion qr = EulerMath.EulerDegreesToQuaternion(new Vector3(e[0], e[1], e[2]));
			if (single)
			{
				XfSetWorld?.Invoke(primary, Matrix4x4.CreateScale(sv) * Matrix4x4.CreateFromQuaternion(qr) * Matrix4x4.CreateTranslation(new Vector3(p[0], p[1], p[2])));
			}
			else
			{
				Vector3 pv = pos;
				XfApplyDelta?.Invoke(Matrix4x4.CreateTranslation(-pv) * Matrix4x4.CreateScale(sv) * Matrix4x4.CreateFromQuaternion(qr) * Matrix4x4.CreateTranslation(pv + new Vector3(p[0], p[1], p[2])));
			}
		};
		foreach (TextBox tb in boxes.SelectMany(b => b))
		{
			tb.KeyDown += (_, ke) =>
			{
				if (ke.Key == Key.Return)
				{
					apply();
				}
			};
		}
		WrapPanel btns = new WrapPanel { Margin = new Thickness(0, 4, 0, 0) };
		if (!single)
		{
			Button ap = new Button { Content = "Apply", Padding = new Thickness(8, 1, 8, 1), Margin = new Thickness(0, 0, 4, 2), IsEnabled = on, ToolTip = "Applies the move / rotate / scale about the shared pivot to all selected objects (one undo step)." };
			ap.Click += (_, _) => apply();
			btns.Children.Add(ap);
		}
		Button reset = new Button { Content = "Reset to original", Padding = new Thickness(8, 1, 8, 1), Margin = new Thickness(0, 0, 4, 2), IsEnabled = ed.Any(s => s.Moved), ToolTip = "Puts the selected objects (and their collision) back where the level has them." };
		reset.Click += (_, _) => XfRevert?.Invoke();
		btns.Children.Add(reset);
		f.Body.Children.Add(btns);
		int tris = XfCollCount?.Invoke(ed) ?? 0;
		bool loaded = ed.All(s => XfCollLoaded?.Invoke(s) == true);
		TextBlock st = new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = 11, Margin = new Thickness(0, 2, 0, 0) };
		if (!loaded)
		{
			st.Foreground = ConsolePanel.WarnBrush;
			st.Text = "Collision of this level is not loaded in the editor (View > Collision overlay): the pipeline still moves it, it just is not drawn here.";
		}
		else
		{
			st.Foreground = HierarchyPanel.LevelBrush;
			st.Text = $"Collision follows: {tris:N0} triangles inside the object's box (orange while dragging). The build moves whole collision primitives, so a few more can come along.";
		}
		f.Body.Children.Add(st);
		if (ed.Any(s => s.Size.X > 40f || s.Size.Z > 40f))
		{
			f.Body.Children.Add(new TextBlock { Text = "Large placement (a whole level section): moving it moves everything baked into it, ground and buildings together.", TextWrapping = TextWrapping.Wrap, Foreground = ConsolePanel.WarnBrush, FontSize = 11, Margin = new Thickness(0, 2, 0, 0) });
		}
		if (ed.Any(s => s.Moved))
		{
			f.Body.Children.Add(new TextBlock { Text = "Moved: saved in tools/maps/data/<map>-geoedits.json (kind transform). 'Save + apply' in the Map check rebuilds the paks. Baked lightmaps and probes stay where they were baked, so a moved object can look off in game.", TextWrapping = TextWrapping.Wrap, Foreground = HierarchyPanel.FaintBrush, FontSize = 11, Margin = new Thickness(0, 2, 0, 0) });
		}
		return f;
	}

	private void BuildMapPanel(IReadOnlyList<MapItem> sel)
	{
		if (sel.Count == 0)
		{
			_mapPanel.Visibility = Visibility.Collapsed;
			_mapPanel.Children.Clear();
			return;
		}
		MapItem it = _viewport?.SelectedMapItem ?? sel[sel.Count - 1];
		_mapPanel.Visibility = Visibility.Visible;
		_mapPanel.Children.Clear();
		Grid head = new Grid { Margin = new Thickness(0, 0, 0, 4) };
		head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(22) });
		head.ColumnDefinitions.Add(new ColumnDefinition());
		head.Children.Add(new TextBlock { Text = "", FontFamily = new FontFamily("Segoe MDL2 Assets"), FontSize = 15, Foreground = HierarchyPanel.MapBrush, VerticalAlignment = VerticalAlignment.Center });
		TextBox name = new TextBox { Text = sel.Count > 1 ? $"{sel.Count} level objects" : it.Name, IsReadOnly = true, FontSize = 13 };
		Grid.SetColumn(name, 1);
		head.Children.Add(name);
		_mapPanel.Children.Add(head);
		_mapPanel.Children.Add(new TextBlock { Text = sel.Count > 1 ? "Level geometry (baked into the level pak), multi-selection" : "Level geometry (baked into the level pak)", Foreground = HierarchyPanel.FaintBrush, FontSize = 11 });
		_mapPanel.Children.Add(BuildEditFoldout(sel, it));
		if (sel.Count > 1)
		{
			return;
		}

		Foldout tf = new Foldout("Transform (read only)", "");
		Matrix4x4 m = it.Transform;
		Vector3 pos = m.Translation;
		float yaw = MathF.Atan2(m.M31, m.M33) * 180f / MathF.PI;
		tf.Body.Children.Add(Row("Position", string.Create(CultureInfo.InvariantCulture, $"{pos.X:0.###}, {pos.Y:0.###}, {pos.Z:0.###}")));
		tf.Body.Children.Add(Row("Yaw", string.Create(CultureInfo.InvariantCulture, $"{yaw:0.#}°")));
		tf.Body.Children.Add(Row("Bounds", string.Create(CultureInfo.InvariantCulture, $"{it.Size.X:0.##} x {it.Size.Y:0.##} x {it.Size.Z:0.##} m")));
		_mapPanel.Children.Add(tf);

		Foldout info = new Foldout("Info", "");
		info.Body.Children.Add(Row("Package", it.Source));
		info.Body.Children.Add(Row("Mesh", it.BaseName));
		info.Body.Children.Add(Row("Triangles", it.Triangles.ToString("N0", CultureInfo.InvariantCulture)));
		info.Body.Children.Add(Row("Record", it.RecordOffset >= 0 ? "0x" + it.RecordOffset.ToString("x") + " (level_edit.py offset)" : "unknown (world-space mesh)"));
		_mapPanel.Children.Add(info);

		var cls = CollisionCatalog.Classify(it);
		Foldout col = new Foldout("Collision / Duplicate", "");
		Border badge = new Border { CornerRadius = new CornerRadius(3), Padding = new Thickness(6, 3, 6, 3), Margin = new Thickness(0, 2, 0, 4) };
		TextBlock bt = new TextBlock { TextWrapping = TextWrapping.Wrap, FontWeight = FontWeights.SemiBold };
		badge.Child = bt;
		switch (cls.Path)
		{
		case LevelObjectPath.ActorWithCollision:
			badge.Background = new SolidColorBrush(Color.FromRgb(0x24, 0x4A, 0x2E));
			bt.Foreground = HierarchyPanel.LevelBrush;
			bt.Text = "Duplicable with collision (prop actor)";
			break;
		case LevelObjectPath.ArtGroupVisualOnly:
			badge.Background = new SolidColorBrush(Color.FromRgb(0x4E, 0x40, 0x1C));
			bt.Foreground = ConsolePanel.WarnBrush;
			bt.Text = "⚠ A copy would be VISUAL ONLY: collision cannot follow";
			break;
		default:
			badge.Background = new SolidColorBrush(Color.FromRgb(0x50, 0x24, 0x24));
			bt.Foreground = ConsolePanel.ErrorBrush;
			bt.Text = "⚠ Cannot be duplicated: collision is baked into the level";
			break;
		}
		col.Body.Children.Add(badge);
		col.Body.Children.Add(new TextBlock { Text = cls.Explanation, TextWrapping = TextWrapping.Wrap, Foreground = HierarchyPanel.SecondaryBrush, FontSize = 11, Margin = new Thickness(0, 0, 0, 6) });
		if (cls.Path == LevelObjectPath.ActorWithCollision)
		{
			Button b = new Button { Content = $"Duplicate as Prop With Collision ({cls.Actor!.Name})", Margin = new Thickness(0, 2, 0, 2), ToolTip = "Ctrl+D. Adds a SimpleObject spawner with this art group at the same position / rotation, selected and ready to move. The baked original stays." };
			b.Click += (_, _) => MapAction?.Invoke("convertprop", it);
			col.Body.Children.Add(b);
			Button r = new Button { Content = "Replace With Movable Prop (prop + level_edit 'remove' spec)", Margin = new Thickness(0, 2, 0, 2), ToolTip = "Duplicates as a prop and copies a tools/maps/level_edit.py spec that removes the baked original (render + its collision, obb_of)." };
			r.Click += (_, _) => MapAction?.Invoke("replaceprop", it);
			r.IsEnabled = it.RecordOffset >= 0;
			col.Body.Children.Add(r);
		}
		else if (cls.Path == LevelObjectPath.ArtGroupVisualOnly)
		{
			Button b = new Button { Content = "Duplicate Anyway (visual only, no collision)", Margin = new Thickness(0, 2, 0, 2) };
			b.Click += (_, _) => MapAction?.Invoke("visualprop", it);
			col.Body.Children.Add(b);
		}
		var (parts, dressing) = _viewport != null ? BakedMove.Group(_viewport.MapItems, it) : (new List<MapItem> { it }, new List<MapItem>());
		List<MapItem> group = parts.Concat(dressing).ToList();
		Foldout bm = new Foldout("Move Baked Object (level edit)", "");
		bm.Body.Children.Add(new TextBlock { Text = "Moves / turns this object IN the level: its render placements and its collision triangles (re-quantised in place by tools/maps/level_edit.py, so vault / cover / bullets follow). Written as pending edits for the lead to apply; the editor shows the result as a preview.", TextWrapping = TextWrapping.Wrap, Foreground = HierarchyPanel.SecondaryBrush, FontSize = 11, Margin = new Thickness(0, 0, 0, 4) });
		string partNames = string.Join(", ", parts.Select(BakedMove.AssetName).Distinct().Take(8));
		bm.Body.Children.Add(new TextBlock { Text = $"Moves {parts.Count} part(s): {partNames}" + (dressing.Count > 0 ? $"  + {dressing.Count} attached (render only): {string.Join(", ", dressing.Select(BakedMove.AssetName).Distinct().Take(5))}" : ""), TextWrapping = TextWrapping.Wrap, Foreground = HierarchyPanel.FaintBrush, FontSize = 11, Margin = new Thickness(0, 0, 0, 4) });
		Grid mv = new Grid();
		for (int i = 0; i < 4; i++)
		{
			mv.ColumnDefinitions.Add(new ColumnDefinition());
		}
		string[] labs = { "dX (m)", "dY (m)", "dZ (m)", "Yaw°" };
		TextBox[] boxes = new TextBox[4];
		for (int i = 0; i < 4; i++)
		{
			StackPanel cell = new StackPanel { Margin = new Thickness(0, 0, 3, 0) };
			cell.Children.Add(new TextBlock { Text = labs[i], Foreground = HierarchyPanel.FaintBrush, FontSize = 10 });
			float init = i == 0 ? it.PendingMove.X : i == 1 ? it.PendingMove.Y : i == 2 ? it.PendingMove.Z : it.PendingYawDegrees;
			boxes[i] = new TextBox { Text = init.ToString("0.###", CultureInfo.InvariantCulture) };
			cell.Children.Add(boxes[i]);
			Grid.SetColumn(cell, i);
			mv.Children.Add(cell);
		}
		void ReadMove()
		{
			float[] v = new float[4];
			for (int i = 0; i < 4; i++)
			{
				float.TryParse(boxes[i].Text, NumberStyles.Float, CultureInfo.InvariantCulture, out v[i]);
			}
			it.PendingMove = new Vector3(v[0], v[1], v[2]);
			it.PendingYawDegrees = v[3];
			if (_viewport != null)
			{
				BakedMove.Preview(_viewport, group, BakedMove.Delta(it, it.PendingMove, it.PendingYawDegrees));
			}
		}
		foreach (TextBox tb in boxes)
		{
			tb.LostKeyboardFocus += (_, _) => ReadMove();
			tb.KeyDown += (_, e) =>
			{
				if (e.Key == Key.Return)
				{
					ReadMove();
				}
			};
		}
		bm.Body.Children.Add(mv);
		WrapPanel btns = new WrapPanel { Margin = new Thickness(0, 4, 0, 0) };
		Button write = new Button { Content = "Write Move", Padding = new Thickness(8, 1, 8, 1), Margin = new Thickness(0, 0, 4, 2), IsEnabled = it.RecordOffset >= 0, FontWeight = FontWeights.SemiBold, ToolTip = "Writes the move into tools/maps/<map>-editor-edits.json (0 / 0 / 0 / 0 reverts it) and moves the climb / cover edges of this object in the scene's FEATURE_DB." };
		write.Click += (_, _) =>
		{
			ReadMove();
			MapAction?.Invoke("bakedmove-write", it);
		};
		Button remove = new Button { Content = "Write Remove", Padding = new Thickness(8, 1, 8, 1), Margin = new Thickness(0, 0, 4, 2), IsEnabled = it.RecordOffset >= 0, ToolTip = "Pending edit that removes the object (render + its collision)." };
		remove.Click += (_, _) => MapAction?.Invoke("bakedremove-write", it);
		Button spec = new Button { Content = "Copy Spec", Padding = new Thickness(8, 1, 8, 1), Margin = new Thickness(0, 0, 4, 2), IsEnabled = it.RecordOffset >= 0, ToolTip = "Copies the same edits as {\"edits\": [...]} for level_edit.py apply-spec." };
		spec.Click += (_, _) =>
		{
			ReadMove();
			MapAction?.Invoke("levelspec-move", it);
		};
		Button prefab = new Button { Content = "Save as Prefab", Padding = new Thickness(8, 1, 8, 1), Margin = new Thickness(0, 0, 4, 2), IsEnabled = it.RecordOffset >= 0, ToolTip = "Saves this object (with its attached parts) as a prefab: an extra level holding only it, which maps place through sp_maps.json \"level_prefabs\" (tools/maps/prefab_level.py)." };
		prefab.Click += (_, _) => MapAction?.Invoke("prefab-save", it);
		Button reset = new Button { Content = "Reset Preview", Padding = new Thickness(8, 1, 8, 1), Margin = new Thickness(0, 0, 4, 2) };
		reset.Click += (_, _) =>
		{
			foreach (TextBox tb in boxes)
			{
				tb.Text = "0";
			}
			ReadMove();
		};
		btns.Children.Add(write);
		btns.Children.Add(remove);
		btns.Children.Add(spec);
		btns.Children.Add(prefab);
		btns.Children.Add(reset);
		bm.Body.Children.Add(btns);
		_mapPanel.Children.Add(col);
		_mapPanel.Children.Add(bm);
	}
}
