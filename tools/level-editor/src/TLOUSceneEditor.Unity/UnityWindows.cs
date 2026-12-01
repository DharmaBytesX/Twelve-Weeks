using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using TLOUSceneEditor.Core;
using TLOUSceneEditor.Editing;

namespace TLOUSceneEditor.Unity;

internal static class WindowStyling
{
	public static void Apply(Window w)
	{
		w.Background = (Application.Current.TryFindResource("Brush.Background") as Brush) ?? new SolidColorBrush(Color.FromRgb(0x1E, 0x1E, 0x1E));
		w.Foreground = (Application.Current.TryFindResource("Brush.TextPrimary") as Brush) ?? Brushes.Gainsboro;
		w.WindowStartupLocation = WindowStartupLocation.CenterOwner;
		w.ShowInTaskbar = false;
	}
}

/// <summary>Searchable art group picker (Unity object picker). Collision-carrying actors are marked.</summary>
public sealed class ArtGroupPickerWindow : Window
{
	private readonly TextBox _search = new TextBox();
	private readonly ListBox _list = new ListBox();
	private readonly CheckBox _onlyCollision = new CheckBox { Content = "Only art groups with collision", Margin = new Thickness(0, 4, 0, 4) };
	private readonly List<string> _all;
	private readonly HashSet<string> _collision;

	public string? Result { get; private set; }

	public ArtGroupPickerWindow(Window owner, string current)
	{
		Owner = owner;
		Title = "Select Art Group";
		Width = 460;
		Height = 560;
		WindowStyling.Apply(this);
		_collision = new HashSet<string>(CollisionCatalog.Actors.Where(a => !a.GlassOnly).Select(a => a.Name), StringComparer.OrdinalIgnoreCase);
		try
		{
			_all = LookDictionaries.GetAllKnownArtGroups().Concat(_collision).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(n => n, StringComparer.OrdinalIgnoreCase).ToList();
		}
		catch
		{
			_all = _collision.OrderBy(n => n).ToList();
		}
		DockPanel root = new DockPanel { Margin = new Thickness(8) };
		_search.Text = current;
		_search.TextChanged += (_, _) => Refilter();
		_search.PreviewKeyDown += (_, e) =>
		{
			if (e.Key == Key.Down && _list.Items.Count > 0)
			{
				_list.SelectedIndex = Math.Min(_list.SelectedIndex + 1, _list.Items.Count - 1);
				_list.ScrollIntoView(_list.SelectedItem);
				e.Handled = true;
			}
			else if (e.Key == Key.Up && _list.Items.Count > 0)
			{
				_list.SelectedIndex = Math.Max(_list.SelectedIndex - 1, 0);
				_list.ScrollIntoView(_list.SelectedItem);
				e.Handled = true;
			}
			else if (e.Key == Key.Return)
			{
				Accept();
				e.Handled = true;
			}
		};
		DockPanel.SetDock(_search, Dock.Top);
		root.Children.Add(_search);
		_onlyCollision.Foreground = HierarchyPanel.SecondaryBrush;
		_onlyCollision.Checked += (_, _) => Refilter();
		_onlyCollision.Unchecked += (_, _) => Refilter();
		DockPanel.SetDock(_onlyCollision, Dock.Top);
		root.Children.Add(_onlyCollision);
		StackPanel btns = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 6, 0, 0) };
		Button none = new Button { Content = "None", Width = 70, Margin = new Thickness(0, 0, 6, 0) };
		none.Click += (_, _) =>
		{
			Result = "";
			DialogResult = true;
		};
		Button ok = new Button { Content = "Select", Width = 80, IsDefault = true, Margin = new Thickness(0, 0, 6, 0) };
		ok.Click += (_, _) => Accept();
		Button cancel = new Button { Content = "Cancel", Width = 80, IsCancel = true };
		btns.Children.Add(none);
		btns.Children.Add(ok);
		btns.Children.Add(cancel);
		DockPanel.SetDock(btns, Dock.Bottom);
		root.Children.Add(btns);
		_list.Background = Brushes.Transparent;
		_list.Foreground = HierarchyPanel.PrimaryBrush;
		VirtualizingPanel.SetIsVirtualizing(_list, true);
		VirtualizingPanel.SetVirtualizationMode(_list, VirtualizationMode.Recycling);
		_list.MouseDoubleClick += (_, _) => Accept();
		root.Children.Add(_list);
		Content = root;
		Loaded += (_, _) =>
		{
			Refilter();
			_search.Focus();
			_search.SelectAll();
		};
	}

	private void Refilter()
	{
		string q = _search.Text.Trim();
		bool only = _onlyCollision.IsChecked == true;
		List<string> items = _all.Where(n => (!only || _collision.Contains(n)) && (q.Length == 0 || n.Contains(q, StringComparison.OrdinalIgnoreCase))).Take(20000).Select(n => _collision.Contains(n) ? n + "   [collision]" : n).ToList();
		_list.ItemsSource = items;
		int exact = items.FindIndex(i => i.Split(' ')[0].Equals(q, StringComparison.OrdinalIgnoreCase));
		_list.SelectedIndex = exact >= 0 ? exact : (items.Count > 0 ? 0 : -1);
		if (_list.SelectedItem != null)
		{
			_list.ScrollIntoView(_list.SelectedItem);
		}
	}

	private void Accept()
	{
		if (_list.SelectedItem is string s)
		{
			Result = s.Split(' ')[0];
			DialogResult = true;
		}
	}
}

/// <summary>Help > Keyboard Shortcuts (Unity defaults where they exist).</summary>
public sealed class ShortcutsWindow : Window
{
	public static readonly (string Group, string Keys, string What)[] Shortcuts =
	{
		("Tools", "Q", "Hand tool (left drag pans the view)"),
		("Tools", "W / E / R", "Move / Rotate / Scale tool"),
		("Tools", "X", "Toggle Local / Global handle orientation"),
		("Tools", "Z", "Toggle Pivot / Center handle position"),
		("Tools", "G or Ctrl (held while dragging)", "Toggle snapping / snap this drag (increments: Edit > Snap Settings)"),
		("Scene view", "Right mouse + W A S D Q E", "Fly; Shift = 4x faster; mouse wheel while flying = fly speed"),
		("Scene view", "Alt + left drag", "Orbit around the pivot"),
		("Scene view", "Middle drag (or Q + left drag)", "Pan"),
		("Scene view", "Alt + right drag / wheel", "Zoom"),
		("Scene view", "F, or double-click in the Hierarchy", "Frame selected"),
		("Scene view", "Left click / Ctrl+click", "Select / add to selection; click again on the same spot cycles through stacked objects"),
		("Scene view", "Left drag on empty space", "Marquee select (Ctrl adds)"),
		("Scene view", "Axis gizmo (top right)", "Click an axis = view along it; click the centre = Persp / Iso"),
		("Scene view", "End", "Drop selection to the floor"),
		("Scene view", "Home", "Move selection to the view pivot"),
		("Scene view", "Drag from Project", "Place an asset under the cursor"),
		("Edit", "Ctrl+Z / Ctrl+Y (Ctrl+Shift+Z)", "Undo / Redo"),
		("Climb edge tool", "Ctrl+Shift+E (Map menu)", "Switch the climb / vault / ledge edge tool on / off"),
		("Climb edge tool", "Alt + left click", "Place a point on the surface under the cursor: 1st = start, 2nd = end of an edge, every further click extends the chain (polyline); Alt+drag still orbits"),
		("Climb edge tool", "Enter", "Finish the current chain and start the next one"),
		("Climb edge tool", "Enter twice (Enter with no new point since the last Enter) or Esc", "Complete: the chains become edge pieces (<= 1 m, Part I flags), one undo step"),
		("Climb edge tool", "Ctrl+Z / Ctrl+Y", "Undo / redo the last point (and its segment), across chains; shared with the other editor edits"),
		("Climb edge tool", "F", "Flip the facing of the current chain (arrow = the side the player climbs from; default = the camera side)"),
		("Climb edge tool", "Status bar", "Edge tool: Alt+click point, Enter new edge, Enter twice finish, Ctrl+Z undo point"),
		("Edit", "Ctrl+D", "Duplicate in place (level objects: duplicate as prop with collision)"),
		("Edit", "Ctrl+C / Ctrl+V", "Copy / Paste (same position, rotation, scale, parent)"),
		("Edit", "Delete", "Delete"),
		("Edit", "F2", "Rename"),
		("Edit", "Ctrl+A", "Select all"),
		("Edit", "Esc", "Deselect"),
		("Edit", "Ctrl+Shift+N", "Create empty (position marker) at the view centre"),
		("Edit", "Ctrl+F", "Search the Hierarchy"),
		("File", "Ctrl+S", "Save the scene (-ingame pak; backup kept)"),
		("File", "Ctrl+Shift+S", "Save As / export"),
		("File", "Ctrl+I", "Import package(s) (added to the scene)"),
		("Window", "Window > Layouts > Default", "Reset the panel layout"),
	};

	public ShortcutsWindow(Window owner)
	{
		Owner = owner;
		Title = "Keyboard Shortcuts";
		Width = 640;
		Height = 640;
		WindowStyling.Apply(this);
		ScrollViewer sv = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Margin = new Thickness(10) };
		StackPanel sp = new StackPanel();
		foreach (var g in Shortcuts.GroupBy(s => s.Group))
		{
			sp.Children.Add(new TextBlock { Text = g.Key, FontWeight = FontWeights.Bold, FontSize = 13, Margin = new Thickness(0, 10, 0, 4), Foreground = HierarchyPanel.AccentBrush });
			foreach (var s in g)
			{
				Grid row = new Grid { Margin = new Thickness(0, 1, 0, 1) };
				row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(230) });
				row.ColumnDefinitions.Add(new ColumnDefinition());
				row.Children.Add(new TextBlock { Text = s.Keys, FontFamily = new FontFamily("Consolas"), Foreground = HierarchyPanel.PrimaryBrush, TextWrapping = TextWrapping.Wrap });
				TextBlock w = new TextBlock { Text = s.What, Foreground = HierarchyPanel.SecondaryBrush, TextWrapping = TextWrapping.Wrap };
				Grid.SetColumn(w, 1);
				row.Children.Add(w);
				sp.Children.Add(row);
			}
		}
		sv.Content = sp;
		Content = sv;
	}
}

/// <summary>Edit > Preferences: scene-view / level geometry / autosave settings of the Unity build (merged into editor-settings.json).</summary>
public sealed class PreferencesWindow : Window
{
	public PreferencesWindow(Window owner, EditorSettings s, long vramBytes, long loadedTris, long cap)
	{
		Owner = owner;
		Title = "Preferences";
		Width = 520;
		SizeToContent = SizeToContent.Height;
		WindowStyling.Apply(this);
		StackPanel sp = new StackPanel { Margin = new Thickness(12) };
		TextBox Field(string label, string value, string hint)
		{
			Grid g = new Grid { Margin = new Thickness(0, 3, 0, 3) };
			g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(200) });
			g.ColumnDefinitions.Add(new ColumnDefinition());
			g.Children.Add(new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center, Foreground = HierarchyPanel.SecondaryBrush, ToolTip = hint });
			TextBox tb = new TextBox { Text = value, ToolTip = hint };
			Grid.SetColumn(tb, 1);
			g.Children.Add(tb);
			sp.Children.Add(g);
			return tb;
		}
		CheckBox Check(string label, bool value)
		{
			CheckBox c = new CheckBox { Content = label, IsChecked = value, Margin = new Thickness(0, 4, 0, 4), Foreground = HierarchyPanel.SecondaryBrush };
			sp.Children.Add(c);
			return c;
		}
		void Head(string t) => sp.Children.Add(new TextBlock { Text = t, FontWeight = FontWeights.Bold, Foreground = HierarchyPanel.AccentBrush, Margin = new Thickness(0, 10, 0, 2) });
		Head("Level geometry");
		sp.Children.Add(new TextBlock { Text = $"VRAM {vramBytes / (1024 * 1024):N0} MB. Loaded {loadedTris:N0} triangles, current cap {cap:N0}.", Foreground = HierarchyPanel.FaintBrush, TextWrapping = TextWrapping.Wrap });
		TextBox tri = Field("Triangle cap (0 = automatic)", s.MaxMapTriangles.ToString(CultureInfo.InvariantCulture), "Instanced level triangles. 0 = 4 million per GB of VRAM (16 GB = 64M). Skipped groups can always be loaded with 'Load the rest'.");
		Head("Snapping");
		TextBox ts = Field("Move increment (m)", s.TranslationSnap.ToString(CultureInfo.InvariantCulture), "");
		TextBox rs = Field("Rotate increment (deg)", s.RotationSnapDegrees.ToString(CultureInfo.InvariantCulture), "");
		TextBox ss = Field("Scale increment", s.ScalingSnap.ToString(CultureInfo.InvariantCulture), "");
		Head("Scene camera");
		TextBox fly = Field("Fly speed multiplier", s.FlySpeedMultiplier.ToString(CultureInfo.InvariantCulture), "Base 8 m/s x this. Also: mouse wheel while flying.");
		Head("Search");
		CheckBox ctrlK = Check("Ctrl+K opens Search (Unity). Map check is then Ctrl+Shift+K", s.CtrlKOpensSearch);
		CheckBox renameNew = Check("Rename new objects (a new empty starts in Hierarchy rename mode)", s.RenameNewObjects);
		Head("Saving");
		CheckBox auto = Check("Autosave (to autosave\\ next to the editor; never overwrites your pak)", s.AutosaveEnabled);
		TextBox mins = Field("Autosave every (minutes)", s.AutosaveMinutes.ToString(CultureInfo.InvariantCulture), "");
		StackPanel btns = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0) };
		Button ok = new Button { Content = "OK", Width = 80, IsDefault = true, Margin = new Thickness(0, 0, 6, 0) };
		Button cancel = new Button { Content = "Cancel", Width = 80, IsCancel = true };
		ok.Click += (_, _) =>
		{
			static float F(TextBox t, float d) => float.TryParse(t.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out float v) && float.IsFinite(v) ? v : d;
			if (int.TryParse(tri.Text, out int cap2) && cap2 >= 0)
			{
				s.MaxMapTriangles = cap2;
			}
			s.TranslationSnap = MathF.Max(0.001f, F(ts, s.TranslationSnap));
			s.RotationSnapDegrees = MathF.Max(0.1f, F(rs, s.RotationSnapDegrees));
			s.ScalingSnap = MathF.Max(0.001f, F(ss, s.ScalingSnap));
			s.FlySpeedMultiplier = Math.Clamp(F(fly, s.FlySpeedMultiplier), 0.05f, 50f);
			s.AutosaveEnabled = auto.IsChecked == true;
			s.CtrlKOpensSearch = ctrlK.IsChecked == true;
			s.RenameNewObjects = renameNew.IsChecked == true;
			if (int.TryParse(mins.Text, out int m) && m >= 1)
			{
				s.AutosaveMinutes = m;
			}
			s.Save();
			DialogResult = true;
		};
		btns.Children.Add(ok);
		btns.Children.Add(cancel);
		sp.Children.Add(btns);
		Content = sp;
	}
}
