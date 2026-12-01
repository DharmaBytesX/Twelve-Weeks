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
using TLOUSceneEditor.UI;
using TLOUSceneEditor.Viewport;
using U = TLOUSceneEditor.Unity.UnityLook;

namespace TLOUSceneEditor.Unity;

/// <summary>one Search window result.</summary>
public sealed class SearchHit
{
	public string Provider = "";
	public string Title = "";
	public string Detail = "";
	public Action Run = () => { };
	public Action? AltRun;
	public override string ToString() => Title;
}

internal static class UnityManUi
{
	/// <summary>Test launches (T2R_EDITOR_QUIET=1) never activate a window.</summary>
	public static bool Quiet => Environment.GetEnvironmentVariable("T2R_EDITOR_QUIET") == "1";

	public static void Prepare(Window w, Window owner, string title, double width, double height)
	{
		w.Owner = owner;
		w.Title = title;
		w.Width = width;
		w.Height = height;
		WindowStyling.Apply(w);
		w.Background = U.B(U.Panel);
		w.Foreground = U.B(U.Text);
		if (Quiet)
		{
			w.ShowActivated = false;
			w.WindowStartupLocation = WindowStartupLocation.Manual;
			w.Left = 40;
			w.Top = 40;
		}
	}

	public static TextBlock Label(string text, double size = 12, bool dim = false) => new TextBlock { Text = text, FontSize = size, Foreground = U.B(dim ? U.TextDim : U.Text), VerticalAlignment = VerticalAlignment.Center };

	public static TextBox Field(string text = "") => new TextBox { Text = text, Background = U.B(U.Field), Foreground = U.B(U.Text), BorderBrush = U.B(U.Line), Padding = new Thickness(4, 2, 4, 2), CaretBrush = U.B(U.Text) };
}

/// <summary>
/// Unity Search window (Ctrl+K): one query over the Hierarchy (h:), Project assets (p:) and menu / editor commands (m:).
/// Terms are ANDed, case-insensitive substrings. Enter = default action (select + frame / place asset / run command),
/// Alt+Enter = secondary action (asset: apply to the selection). Up / Down move in the results, Esc closes.
/// </summary>
public sealed class SearchWindow : Window
{
	private readonly Func<string, List<SearchHit>> _query;
	private readonly TextBox _box = UnityManUi.Field();
	private readonly ListBox _list = new ListBox();
	private readonly TextBlock _status = UnityManUi.Label("", 11, true);
	private readonly System.Windows.Threading.DispatcherTimer _debounce;

	public SearchWindow(Window owner, Func<string, List<SearchHit>> query, string initial = "")
	{
		_query = query;
		UnityManUi.Prepare(this, owner, "Search", 680, 520);
		DockPanel root = new DockPanel { Margin = new Thickness(8) };
		Grid top = new Grid();
		top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
		top.ColumnDefinitions.Add(new ColumnDefinition());
		TextBlock glass = U.Glyph("", 14);
		glass.Margin = new Thickness(2, 0, 6, 0);
		top.Children.Add(glass);
		_box.FontSize = 14;
		_box.ToolTip = "h: hierarchy   p: project   m: menus / commands   (terms are ANDed)";
		Grid.SetColumn(_box, 1);
		top.Children.Add(_box);
		DockPanel.SetDock(top, Dock.Top);
		root.Children.Add(top);
		StackPanel help = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 6, 0, 0) };
		foreach (string p in new[] { "h:", "p:", "m:" })
		{
			string pp = p;
			Button b = U.Btn(U.FlatButton, null, p, p == "h:" ? "Hierarchy objects" : p == "p:" ? "Project assets" : "Menus and commands", () =>
			{
				string rest = string.Join(" ", _box.Text.Split(' ', StringSplitOptions.RemoveEmptyEntries).Where(t => !(t.Length == 2 && t[1] == ':')));
				_box.Text = pp + " " + rest;
				_box.CaretIndex = _box.Text.Length;
				_box.Focus();
			});
			help.Children.Add(b);
		}
		help.Children.Add(_status);
		DockPanel.SetDock(help, Dock.Bottom);
		root.Children.Add(help);
		_list.Margin = new Thickness(0, 6, 0, 0);
		_list.Background = U.B(U.Field);
		_list.BorderBrush = U.B(U.Line);
		_list.Foreground = U.B(U.Text);
		_list.ItemTemplate = HitTemplate();
		_list.MouseDoubleClick += (_, _) => RunSelected(false);
		root.Children.Add(_list);
		Content = root;
		_debounce = new System.Windows.Threading.DispatcherTimer(TimeSpan.FromMilliseconds(120), System.Windows.Threading.DispatcherPriority.Background, (_, _) => { _debounce!.Stop(); Refresh(); }, Dispatcher);
		_box.TextChanged += (_, _) => { _debounce.Stop(); _debounce.Start(); };
		PreviewKeyDown += OnKey;
		_box.Text = initial;
		Loaded += (_, _) =>
		{
			Refresh();
			if (!UnityManUi.Quiet)
			{
				_box.Focus();
			}
		};
	}

	private static DataTemplate HitTemplate()
	{
		FrameworkElementFactory row = new FrameworkElementFactory(typeof(DockPanel));
		FrameworkElementFactory prov = new FrameworkElementFactory(typeof(TextBlock));
		prov.SetBinding(TextBlock.TextProperty, new System.Windows.Data.Binding(nameof(SearchHitView.Provider)));
		prov.SetValue(TextBlock.WidthProperty, 74.0);
		prov.SetValue(TextBlock.ForegroundProperty, U.B(U.TextDim));
		prov.SetValue(TextBlock.FontSizeProperty, 11.0);
		prov.SetValue(TextBlock.VerticalAlignmentProperty, VerticalAlignment.Center);
		row.AppendChild(prov);
		FrameworkElementFactory det = new FrameworkElementFactory(typeof(TextBlock));
		det.SetBinding(TextBlock.TextProperty, new System.Windows.Data.Binding(nameof(SearchHitView.Detail)));
		det.SetValue(DockPanel.DockProperty, Dock.Right);
		det.SetValue(TextBlock.ForegroundProperty, U.B(U.TextDim));
		det.SetValue(TextBlock.FontSizeProperty, 11.0);
		det.SetValue(TextBlock.MarginProperty, new Thickness(8, 0, 0, 0));
		row.AppendChild(det);
		FrameworkElementFactory title = new FrameworkElementFactory(typeof(TextBlock));
		title.SetBinding(TextBlock.TextProperty, new System.Windows.Data.Binding(nameof(SearchHitView.Title)));
		title.SetValue(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis);
		row.AppendChild(title);
		return new DataTemplate { VisualTree = row };
	}

	public sealed class SearchHitView
	{
		public SearchHit Hit { get; init; } = new SearchHit();
		public string Provider => Hit.Provider;
		public string Title => Hit.Title;
		public string Detail => Hit.Detail;
	}

	/// <summary>Runs the query now (also used by the self-test). Returns the hit count.</summary>
	public int Refresh()
	{
		List<SearchHit> hits;
		try
		{
			hits = _query(_box.Text ?? "");
		}
		catch (Exception ex)
		{
			hits = new List<SearchHit>();
			_status.Text = "  query failed: " + ex.Message;
		}
		_list.ItemsSource = hits.Select(h => new SearchHitView { Hit = h }).ToList();
		if (hits.Count > 0)
		{
			_list.SelectedIndex = 0;
		}
		_status.Text = $"   {hits.Count} result(s) · Enter = open · Alt+Enter = secondary · Esc = close";
		return hits.Count;
	}

	public string Query
	{
		get => _box.Text;
		set => _box.Text = value;
	}

	public IReadOnlyList<SearchHit> Hits => (_list.ItemsSource as IEnumerable<SearchHitView>)?.Select(v => v.Hit).ToList() ?? new List<SearchHit>();

	private void OnKey(object sender, KeyEventArgs e)
	{
		Key k = e.Key == Key.System ? e.SystemKey : e.Key;
		switch (k)
		{
		case Key.Escape:
			Close();
			e.Handled = true;
			break;
		case Key.Down:
			if (_list.Items.Count > 0)
			{
				_list.SelectedIndex = Math.Min(_list.Items.Count - 1, _list.SelectedIndex + 1);
				_list.ScrollIntoView(_list.SelectedItem);
			}
			e.Handled = true;
			break;
		case Key.Up:
			if (_list.Items.Count > 0)
			{
				_list.SelectedIndex = Math.Max(0, _list.SelectedIndex - 1);
				_list.ScrollIntoView(_list.SelectedItem);
			}
			e.Handled = true;
			break;
		case Key.Return:
			RunSelected(Keyboard.Modifiers.HasFlag(ModifierKeys.Alt));
			e.Handled = true;
			break;
		}
	}

	private void RunSelected(bool alt)
	{
		if (_list.SelectedItem is not SearchHitView v)
		{
			return;
		}
		Close();
		try
		{
			if (alt && v.Hit.AltRun != null)
			{
				v.Hit.AltRun();
			}
			else
			{
				v.Hit.Run();
			}
		}
		catch (Exception ex)
		{
			Log.Error("Search action failed: " + ex.Message);
		}
	}
}

/// <summary>
/// Unity Shortcuts Manager (Edit > Shortcuts...): categories, searchable command table (Command / Shortcut / Default), a key map that shows
/// which keys are taken for the chosen modifiers, rebinding (double-click a row, press the keys; Backspace = remove, Esc = cancel),
/// conflicts (Reassign or keep both), right-click Reset to default / Remove shortcut, Reset All. Fixed (mode) keys are listed read-only.
/// </summary>
public sealed class ShortcutsManagerWindow : Window
{
	private readonly ShortcutRegistry _reg;
	private readonly TextBox _search = UnityManUi.Field();
	private readonly ListBox _cats = new ListBox();
	private readonly ListView _table = new ListView();
	private readonly WrapPanel _keymap = new WrapPanel();
	private readonly ComboBox _mods = new ComboBox();
	private readonly TextBlock _hint = UnityManUi.Label("Double-click a command, then press the new keys (Backspace = no shortcut, Esc = cancel).", 11, true);
	private ShortcutCommand? _capturing;

	private sealed class Row
	{
		public ShortcutCommand? Cmd;
		public string Category { get; init; } = "";
		public string Command { get; init; } = "";
		public string Shortcut { get; set; } = "";
		public string Default { get; init; } = "";
		public string State { get; set; } = "";
	}

	public ShortcutsManagerWindow(Window owner, ShortcutRegistry reg)
	{
		_reg = reg;
		UnityManUi.Prepare(this, owner, "Shortcuts", 920, 640);
		DockPanel root = new DockPanel { Margin = new Thickness(8) };
		// key map
		StackPanel mapHead = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 4) };
		mapHead.Children.Add(UnityManUi.Label("Key map for  "));
		foreach (string m in new[] { "No modifier", "Ctrl", "Shift", "Alt", "Ctrl+Shift", "Ctrl+Alt", "Alt+Shift" })
		{
			_mods.Items.Add(m);
		}
		_mods.SelectedIndex = 0;
		_mods.Width = 130;
		_mods.SelectionChanged += (_, _) => BuildKeyMap();
		mapHead.Children.Add(_mods);
		mapHead.Children.Add(UnityManUi.Label("   blue = rebindable command, grey = fixed editor key, red = conflict", 11, true));
		DockPanel.SetDock(mapHead, Dock.Top);
		root.Children.Add(mapHead);
		_keymap.Margin = new Thickness(0, 0, 0, 8);
		DockPanel.SetDock(_keymap, Dock.Top);
		root.Children.Add(_keymap);
		// search + reset
		DockPanel bar = new DockPanel { Margin = new Thickness(0, 0, 0, 6) };
		Button resetAll = U.Btn(U.FlatButton, null, "Reset All", "Every command back to its default shortcut", () =>
		{
			if (!ThemedMessageBox.Confirm(this, "Reset every shortcut to its default?", "Shortcuts"))
			{
				return;
			}
			foreach (ShortcutCommand c in _reg.Commands)
			{
				c.Binding = c.Default;
			}
			_reg.Save();
			Rebuild();
		});
		DockPanel.SetDock(resetAll, Dock.Right);
		bar.Children.Add(resetAll);
		bar.Children.Add(UnityManUi.Label("Search  "));
		_search.TextChanged += (_, _) => FillTable();
		bar.Children.Add(_search);
		DockPanel.SetDock(bar, Dock.Top);
		root.Children.Add(bar);
		DockPanel.SetDock(_hint, Dock.Bottom);
		root.Children.Add(_hint);
		_cats.Width = 190;
		_cats.Background = U.B(U.Field);
		_cats.Foreground = U.B(U.Text);
		_cats.BorderBrush = U.B(U.Line);
		_cats.SelectionChanged += (_, _) => FillTable();
		DockPanel.SetDock(_cats, Dock.Left);
		root.Children.Add(_cats);
		GridView gv = new GridView();
		gv.Columns.Add(new GridViewColumn { Header = "Command", Width = 300, DisplayMemberBinding = new System.Windows.Data.Binding(nameof(Row.Command)) });
		gv.Columns.Add(new GridViewColumn { Header = "Shortcut", Width = 150, DisplayMemberBinding = new System.Windows.Data.Binding(nameof(Row.Shortcut)) });
		gv.Columns.Add(new GridViewColumn { Header = "Default", Width = 130, DisplayMemberBinding = new System.Windows.Data.Binding(nameof(Row.Default)) });
		gv.Columns.Add(new GridViewColumn { Header = "", Width = 110, DisplayMemberBinding = new System.Windows.Data.Binding(nameof(Row.State)) });
		Style hs = new Style(typeof(GridViewColumnHeader));
		hs.Setters.Add(new Setter(Control.TemplateProperty, System.Windows.Markup.XamlReader.Parse(
			"<ControlTemplate xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' TargetType='GridViewColumnHeader'>" +
			"<Border Background='#3C3C3C' BorderBrush='#232323' BorderThickness='0,0,1,1' Padding='6,3,6,3'>" +
			"<ContentPresenter HorizontalAlignment='Left' TextElement.Foreground='#9A9A9A'/></Border></ControlTemplate>")));
		gv.ColumnHeaderContainerStyle = hs;
		_table.View = gv;
		_table.Margin = new Thickness(6, 0, 0, 0);
		_table.Background = U.B(U.Field);
		_table.Foreground = U.B(U.Text);
		_table.BorderBrush = U.B(U.Line);
		_table.MouseDoubleClick += (_, _) => BeginCapture();
		ContextMenu cm = new ContextMenu();
		MenuItem reset = new MenuItem { Header = "Reset to default" };
		reset.Click += (_, _) => { if (_table.SelectedItem is Row { Cmd: { } c }) { _reg.Rebind(c, c.Default); Rebuild(); } };
		MenuItem remove = new MenuItem { Header = "Remove shortcut" };
		remove.Click += (_, _) => { if (_table.SelectedItem is Row { Cmd: { } c }) { _reg.Rebind(c, KeyChord.None); Rebuild(); } };
		MenuItem rebind = new MenuItem { Header = "Rebind..." };
		rebind.Click += (_, _) => BeginCapture();
		cm.Items.Add(rebind);
		cm.Items.Add(reset);
		cm.Items.Add(remove);
		_table.ContextMenu = cm;
		root.Children.Add(_table);
		Content = root;
		PreviewKeyDown += OnCaptureKey;
		Rebuild();
	}

	private IEnumerable<Row> AllRows()
	{
		foreach (ShortcutCommand c in _reg.Commands)
		{
			List<ShortcutCommand> conf = _reg.ConflictsOf(c);
			yield return new Row
			{
				Cmd = c,
				Category = c.Category,
				Command = c.Name,
				Shortcut = c.Binding.ToString(),
				Default = c.Default.ToString(),
				State = conf.Count > 0 ? "conflict: " + conf[0].Name : c.IsRebound ? "changed" : ""
			};
		}
		foreach (var f in ShortcutsWindow.Shortcuts)
		{
			yield return new Row { Category = "Fixed: " + f.Group, Command = f.What, Shortcut = f.Keys, Default = f.Keys, State = "fixed" };
		}
	}

	private void Rebuild()
	{
		object? sel = _cats.SelectedItem;
		List<string> cats = new List<string> { "All Commands", "Binding Conflicts" };
		cats.AddRange(_reg.Commands.Select(c => c.Category).Distinct());
		cats.AddRange(ShortcutsWindow.Shortcuts.Select(s => "Fixed: " + s.Group).Distinct());
		_cats.ItemsSource = cats;
		_cats.SelectedItem = sel != null && cats.Contains(sel) ? sel : cats[0];
		FillTable();
		BuildKeyMap();
	}

	private void FillTable()
	{
		string cat = _cats.SelectedItem as string ?? "All Commands";
		string[] terms = (_search.Text ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries);
		IEnumerable<Row> rows = AllRows();
		if (cat == "Binding Conflicts")
		{
			rows = rows.Where(r => r.State.StartsWith("conflict"));
		}
		else if (cat != "All Commands")
		{
			rows = rows.Where(r => r.Category == cat);
		}
		rows = rows.Where(r => terms.All(t => r.Command.Contains(t, StringComparison.OrdinalIgnoreCase) || r.Shortcut.Contains(t, StringComparison.OrdinalIgnoreCase) || r.Category.Contains(t, StringComparison.OrdinalIgnoreCase)));
		_table.ItemsSource = rows.ToList();
	}

	private static readonly string[][] KeyRows =
	{
		new[] { "Esc", "F1", "F2", "F3", "F4", "F5", "F6", "F7", "F8", "F9", "F10", "F11", "F12" },
		new[] { "`", "1", "2", "3", "4", "5", "6", "7", "8", "9", "0", "-", "=", "Backspace" },
		new[] { "Tab", "Q", "W", "E", "R", "T", "Y", "U", "I", "O", "P", "[", "]", "\\" },
		new[] { "A", "S", "D", "F", "G", "H", "J", "K", "L", ";", "'", "Enter" },
		new[] { "Z", "X", "C", "V", "B", "N", "M", ",", ".", "/" },
		new[] { "Space", "Delete", "Home", "End", "PageUp", "PageDown", "Left", "Up", "Down", "Right" },
	};

	private ModifierKeys SelectedMods() => (_mods.SelectedItem as string) switch
	{
		"Ctrl" => ModifierKeys.Control,
		"Shift" => ModifierKeys.Shift,
		"Alt" => ModifierKeys.Alt,
		"Ctrl+Shift" => ModifierKeys.Control | ModifierKeys.Shift,
		"Ctrl+Alt" => ModifierKeys.Control | ModifierKeys.Alt,
		"Alt+Shift" => ModifierKeys.Alt | ModifierKeys.Shift,
		_ => ModifierKeys.None
	};

	private void BuildKeyMap()
	{
		_keymap.Children.Clear();
		ModifierKeys mods = SelectedMods();
		HashSet<string> fixedKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
		foreach (var f in ShortcutsWindow.Shortcuts)
		{
			foreach (string part in f.Keys.Split(new[] { " / ", " or ", ", " }, StringSplitOptions.RemoveEmptyEntries))
			{
				KeyChord c = KeyChord.Parse(part.Trim());
				if (!c.IsNone && c.Mods == mods)
				{
					fixedKeys.Add(KeyChord.KeyName(c.Key));
				}
			}
		}
		StackPanel rowsPanel = new StackPanel();
		foreach (string[] row in KeyRows)
		{
			StackPanel r = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 1, 0, 1) };
			foreach (string k in row)
			{
				KeyChord chord = KeyChord.Parse((mods == ModifierKeys.None ? "" : new KeyChord(System.Windows.Input.Key.A, mods).ToString().Replace("+A", "+")) + k);
				List<ShortcutCommand> cmds = chord.IsNone ? new List<ShortcutCommand>() : _reg.Commands.Where(c => c.Binding == chord).ToList();
				Color bg = cmds.Count > 1 ? Color.FromRgb(0x8A, 0x33, 0x33) : cmds.Count == 1 ? U.Active : fixedKeys.Contains(k) ? Color.FromRgb(0x55, 0x55, 0x55) : U.Field;
				Border b = new Border
				{
					Background = U.B(bg),
					BorderBrush = U.B(U.Line),
					BorderThickness = new Thickness(1),
					CornerRadius = new CornerRadius(3),
					Margin = new Thickness(1),
					Padding = new Thickness(4, 2, 4, 2),
					MinWidth = k.Length > 2 ? 52 : 30,
					Child = new TextBlock { Text = k, FontSize = 11, Foreground = U.B(U.Text), HorizontalAlignment = HorizontalAlignment.Center },
					ToolTip = cmds.Count > 0 ? string.Join("\n", cmds.Select(c => c.Name)) : fixedKeys.Contains(k) ? "fixed editor key" : "free"
				};
				r.Children.Add(b);
			}
			rowsPanel.Children.Add(r);
		}
		_keymap.Children.Add(rowsPanel);
	}

	private void BeginCapture()
	{
		if (_table.SelectedItem is not Row { Cmd: { } c })
		{
			_hint.Text = "Fixed editor keys cannot be changed here.";
			return;
		}
		_capturing = c;
		_hint.Text = $"Press the new shortcut for '{c.Name}' (Backspace = no shortcut, Esc = cancel)...";
		_hint.Foreground = U.B(U.Focus);
	}

	private void OnCaptureKey(object sender, KeyEventArgs e)
	{
		if (_capturing == null)
		{
			return;
		}
		KeyChord chord = KeyChord.FromEvent(e);
		if (KeyChord.IsModifierKey(chord.Key))
		{
			return;
		}
		e.Handled = true;
		ShortcutCommand cmd = _capturing;
		_capturing = null;
		_hint.Foreground = U.B(U.TextDim);
		if (chord.Key == System.Windows.Input.Key.Escape && chord.Mods == ModifierKeys.None)
		{
			_hint.Text = "Cancelled.";
			return;
		}
		if (chord.Key == System.Windows.Input.Key.Back && chord.Mods == ModifierKeys.None)
		{
			_reg.Rebind(cmd, KeyChord.None);
			_hint.Text = $"'{cmd.Name}' has no shortcut now.";
			Rebuild();
			return;
		}
		List<ShortcutCommand> others = _reg.Commands.Where(c => c != cmd && c.Binding == chord).ToList();
		if (others.Count > 0)
		{
			bool reassign = ThemedMessageBox.Confirm(this, $"{chord} is already used by '{others[0].Name}'.\n\nReassign = '{cmd.Name}' gets it and '{others[0].Name}' loses it.\nCreate Conflict = both keep it (the first one in the list runs).", "Binding Conflict", "Reassign", "Create Conflict");
			if (reassign)
			{
				foreach (ShortcutCommand o in others)
				{
					o.Binding = KeyChord.None;
				}
			}
		}
		_reg.Rebind(cmd, chord);
		_hint.Text = $"'{cmd.Name}' = {chord}.";
		Rebuild();
	}
}

/// <summary>Unity Undo History (Edit > Undo History, Ctrl+U): every recorded step, the current one marked; click a row to undo / redo to it.</summary>
public sealed class UndoHistoryWindow : Window
{
	private readonly UndoStack _stack;
	private readonly Action _undo;
	private readonly Action _redo;
	private readonly ListBox _list = new ListBox();
	private bool _filling;

	private sealed class Entry
	{
		public int State;           // number of applied commands after this row
		public string Text { get; init; } = "";
		public bool Future { get; init; }
		public bool Current { get; init; }
		public override string ToString() => Text;
	}

	public UndoHistoryWindow(Window owner, UndoStack stack, Action undo, Action redo)
	{
		_stack = stack;
		_undo = undo;
		_redo = redo;
		UnityManUi.Prepare(this, owner, "Undo History", 380, 520);
		_list.Background = U.B(U.Field);
		_list.Foreground = U.B(U.Text);
		_list.BorderBrush = U.B(U.Line);
		_list.Margin = new Thickness(6);
		_list.SelectionChanged += (_, _) => Jump();
		Content = _list;
		_stack.Changed += Fill;
		Closed += (_, _) => _stack.Changed -= Fill;
		Fill();
	}

	private void Fill()
	{
		_filling = true;
		IReadOnlyList<string> undo = _stack.UndoDescriptions;
		IReadOnlyList<string> redo = _stack.RedoDescriptions;
		List<Entry> rows = new List<Entry> { new Entry { State = 0, Text = "• Scene opened", Current = undo.Count == 0 } };
		for (int i = 0; i < undo.Count; i++)
		{
			rows.Add(new Entry { State = i + 1, Text = (i == undo.Count - 1 ? "▶ " : "   ") + undo[i], Current = i == undo.Count - 1 });
		}
		for (int i = 0; i < redo.Count; i++)
		{
			rows.Add(new Entry { State = undo.Count + i + 1, Text = "   (redo) " + redo[i], Future = true });
		}
		_list.ItemsSource = rows;
		_list.SelectedItem = rows.FirstOrDefault(r => r.Current);
		if (_list.SelectedItem != null)
		{
			_list.ScrollIntoView(_list.SelectedItem);
		}
		_filling = false;
	}

	private void Jump()
	{
		if (_filling || _list.SelectedItem is not Entry e)
		{
			return;
		}
		int cur = _stack.UndoCount;
		int guard = 500;
		while (_stack.UndoCount > e.State && _stack.CanUndo && guard-- > 0)
		{
			_undo();
		}
		while (_stack.UndoCount < e.State && _stack.CanRedo && guard-- > 0)
		{
			_redo();
		}
		if (cur != _stack.UndoCount)
		{
			Log.Info($"Undo History: moved to step {_stack.UndoCount}.");
		}
	}
}

/// <summary>Unity Scene view Camera Settings: Field of View, Dynamic Clipping / Near / Far, Easing, Acceleration, Camera Speed with Min / Max, Reset.</summary>
public sealed class CameraSettingsWindow : Window
{
	public CameraSettingsWindow(Window owner, EditorSettings s, OrbitCameraController cam)
	{
		UnityManUi.Prepare(this, owner, "Scene Camera", 380, 420);
		SizeToContent = SizeToContent.Height;
		StackPanel sp = new StackPanel { Margin = new Thickness(12) };
		bool loading = true;
		void Apply()
		{
			if (loading)
			{
				return;
			}
			s.SceneCameraCustom = true;
			cam.ManageClipping();
			s.Save();
		}
		Grid Row(string label, UIElement editor, string tip = "")
		{
			Grid g = new Grid { Margin = new Thickness(0, 3, 0, 3), ToolTip = string.IsNullOrEmpty(tip) ? null : tip };
			g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(130) });
			g.ColumnDefinitions.Add(new ColumnDefinition());
			g.Children.Add(UnityManUi.Label(label));
			Grid.SetColumn(editor, 1);
			g.Children.Add(editor);
			sp.Children.Add(g);
			return g;
		}
		TextBox Num(float v, Action<float> set, float lo, float hi)
		{
			TextBox t = UnityManUi.Field(v.ToString("0.###", CultureInfo.InvariantCulture));
			void Commit()
			{
				if (UnityExpression.TryEvaluate(t.Text, v, 0, 1, out float nv))
				{
					nv = Math.Clamp(nv, lo, hi);
					set(nv);
					v = nv;
					Apply();
				}
				t.Text = v.ToString("0.###", CultureInfo.InvariantCulture);
			}
			t.LostKeyboardFocus += (_, _) => Commit();
			t.KeyDown += (_, e) => { if (e.Key == Key.Return) Commit(); };
			return t;
		}
		CheckBox Check(bool v, Action<bool> set)
		{
			CheckBox c = new CheckBox { IsChecked = v, VerticalAlignment = VerticalAlignment.Center };
			c.Checked += (_, _) => { set(true); Apply(); };
			c.Unchecked += (_, _) => { set(false); Apply(); };
			return c;
		}
		sp.Children.Add(new TextBlock { Text = "Scene Camera", FontWeight = FontWeights.Bold, Foreground = U.B(U.Text), Margin = new Thickness(0, 0, 0, 6) });
		float fov0 = s.SceneCameraFov > 0 ? s.SceneCameraFov : cam.DefaultFovDegrees;
		Slider fov = new Slider { Minimum = 4, Maximum = 120, Value = fov0, VerticalAlignment = VerticalAlignment.Center };
		TextBlock fovText = UnityManUi.Label(fov0.ToString("0", CultureInfo.InvariantCulture) + "°", 11, true);
		DockPanel fovRow = new DockPanel();
		DockPanel.SetDock(fovText, Dock.Right);
		fovText.Width = 36;
		fovText.Margin = new Thickness(6, 0, 0, 0);
		fovRow.Children.Add(fovText);
		fovRow.Children.Add(fov);
		fov.ValueChanged += (_, _) =>
		{
			s.SceneCameraFov = (float)Math.Round(fov.Value);
			fovText.Text = s.SceneCameraFov.ToString("0", CultureInfo.InvariantCulture) + "°";
			Apply();
		};
		Row("Field of View", fovRow, "Vertical field of view of the scene camera");
		TextBox near = Num(s.SceneCameraNear, v => s.SceneCameraNear = v, 0.001f, 100f);
		TextBox far = Num(s.SceneCameraFar, v => s.SceneCameraFar = v, 1f, 100000f);
		CheckBox dyn = Check(s.SceneCameraDynamicClipping, v =>
		{
			s.SceneCameraDynamicClipping = v;
			near.IsEnabled = far.IsEnabled = !v;
		});
		Row("Dynamic Clipping", dyn, "Near / far follow the view distance (Unity default). Off = the values below.");
		Row("Clipping Near", near);
		Row("Clipping Far", far);
		near.IsEnabled = far.IsEnabled = !s.SceneCameraDynamicClipping;
		sp.Children.Add(new TextBlock { Text = "Navigation", FontWeight = FontWeights.Bold, Foreground = U.B(U.Text), Margin = new Thickness(0, 10, 0, 6) });
		Row("Camera Easing", Check(s.SceneCameraEasing, v => s.SceneCameraEasing = v), "Fly motion eases in and out");
		Row("Camera Acceleration", Check(s.SceneCameraAcceleration, v => s.SceneCameraAcceleration = v), "Fly speed keeps growing while a move key is held");
		Row("Camera Speed", Num(s.FlySpeedMultiplier, v => s.FlySpeedMultiplier = v, 0.01f, 99f), "Fly speed multiplier (base 8 m/s). Mouse wheel while flying changes it.");
		Row("Speed Min", Num(s.SceneCameraSpeedMin, v => s.SceneCameraSpeedMin = v, 0.01f, 98f));
		Row("Speed Max", Num(s.SceneCameraSpeedMax, v => s.SceneCameraSpeedMax = v, 0.02f, 99f));
		Button reset = U.Btn(U.FlatButton, U.Glyph("", 12), "Reset", "Unity cog > Reset: every camera setting back to default", () =>
		{
			EditorSettings d = new EditorSettings();
			s.SceneCameraFov = 0;
			s.SceneCameraDynamicClipping = d.SceneCameraDynamicClipping;
			s.SceneCameraNear = d.SceneCameraNear;
			s.SceneCameraFar = d.SceneCameraFar;
			s.SceneCameraEasing = d.SceneCameraEasing;
			s.SceneCameraAcceleration = d.SceneCameraAcceleration;
			s.SceneCameraSpeedMin = d.SceneCameraSpeedMin;
			s.SceneCameraSpeedMax = d.SceneCameraSpeedMax;
			s.FlySpeedMultiplier = 1f;
			s.SceneCameraCustom = false;
			cam.ApplyCameraSettings();
			s.Save();
			Close();
		});
		reset.HorizontalAlignment = HorizontalAlignment.Right;
		reset.Margin = new Thickness(0, 10, 0, 0);
		sp.Children.Add(reset);
		Content = sp;
		loading = false;
	}
}
