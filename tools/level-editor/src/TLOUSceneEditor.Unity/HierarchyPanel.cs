using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Threading;
using Newtonsoft.Json;
using TLOUSceneEditor.Core;
using TLOUSceneEditor.Editing;
using TLOUSceneEditor.Viewport;

namespace TLOUSceneEditor.Unity;

public enum HierKind
{
	SceneRoot,
	Folder,
	Spawner,
	LevelRoot,
	MapGroup,
	MapItem
}

public sealed class HierRow : INotifyPropertyChanged
{
	public HierKind Kind;
	public int Depth;
	public Spawner? Spawner;
	public MapItem? Item;
	/// <summary>Folder path / level source / group key.</summary>
	public string Key = "";
	public bool HasChildren;
	public bool Expanded;
	public int ChildCount;

	private string _name = "";
	private bool _selected;
	private bool _hidden;
	private bool _locked;

	public string Name
	{
		get => _name;
		set { _name = value; Raise(nameof(Name)); }
	}

	public bool Selected
	{
		get => _selected;
		set { if (_selected != value) { _selected = value; Raise(nameof(RowBrush)); } }
	}

	public bool Hidden
	{
		get => _hidden;
		set { _hidden = value; Raise(nameof(EyeGlyph)); Raise(nameof(NameBrush)); Raise(nameof(EyeOpacity)); }
	}

	public bool Locked
	{
		get => _locked;
		set { _locked = value; Raise(nameof(LockGlyph)); Raise(nameof(LockOpacity)); }
	}

	public Thickness Indent => new Thickness(Depth * 14, 0, 0, 0);

	public string ExpandGlyph => HasChildren ? (Expanded ? "" : "") : "";

	// Segoe MDL2 Assets
	public string EyeGlyph => Hidden ? "" : "";

	public double EyeOpacity => Hidden ? 1.0 : 0.45;

	public string LockGlyph => Locked ? "" : "";

	public double LockOpacity => Locked ? 1.0 : 0.18;

	public string Icon => Kind switch
	{
		HierKind.SceneRoot => "",
		HierKind.Folder => "",
		HierKind.Spawner => (Spawner != null && !string.IsNullOrEmpty(Spawner.ArtGroup)) ? "" : "",
		HierKind.LevelRoot => "",
		HierKind.MapGroup => "",
		_ => ""
	};

	public Brush IconBrush => Kind switch
	{
		HierKind.SceneRoot => HierarchyPanel.AccentBrush,
		HierKind.Folder => HierarchyPanel.FolderBrush,
		HierKind.LevelRoot => HierarchyPanel.LevelBrush,
		HierKind.MapGroup or HierKind.MapItem => HierarchyPanel.MapBrush,
		_ => HierarchyPanel.SpawnerBrush
	};

	public Brush NameBrush => Hidden ? HierarchyPanel.FaintBrush : (Kind == HierKind.SceneRoot || Kind == HierKind.LevelRoot) ? HierarchyPanel.PrimaryBrush : HierarchyPanel.SecondaryBrush;

	public FontWeight NameWeight => (Kind == HierKind.SceneRoot || Kind == HierKind.LevelRoot) ? FontWeights.SemiBold : FontWeights.Normal;

	public string Suffix => Kind switch
	{
		HierKind.MapGroup => $"x{ChildCount}",
		HierKind.LevelRoot => $"{ChildCount} objects",
		HierKind.SceneRoot => $"{ChildCount}",
		HierKind.Folder => ChildCount > 0 ? $"{ChildCount}" : "",
		_ => ""
	};

	public Brush RowBrush => _selected ? HierarchyPanel.SelectionBrush : Brushes.Transparent;

	public event PropertyChangedEventHandler? PropertyChanged;

	private void Raise(string n) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(n));

	public void RaiseAll() => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(string.Empty));
}

/// <summary>ObservableCollection that can swap all items with one Reset notification.</summary>
public sealed class BulkCollection<T> : ObservableCollection<T>
{
	public void ReplaceAll(IEnumerable<T> items)
	{
		Items.Clear();
		foreach (T i in items)
		{
			Items.Add(i);
		}
		OnPropertyChanged(new PropertyChangedEventArgs("Count"));
		OnPropertyChanged(new PropertyChangedEventArgs("Item[]"));
		OnCollectionChanged(new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Reset));
	}
}

/// <summary>
/// Unity-style Hierarchy: one virtualized list for the scene's spawners (parent / child, editor-only folders) and all imported level content
/// (per package, props grouped by mesh). Search, eye / lock toggles, F2 rename, drag to reparent or into folders, multi-select, context menu.
/// </summary>
public sealed class HierarchyPanel : DockPanel
{
	public static Brush AccentBrush = new SolidColorBrush(Color.FromRgb(0x5A, 0xA9, 0xE6));
	public static Brush FolderBrush = new SolidColorBrush(Color.FromRgb(0xD8, 0xB2, 0x5A));
	public static Brush LevelBrush = new SolidColorBrush(Color.FromRgb(0x8C, 0xC8, 0x8C));
	public static Brush MapBrush = new SolidColorBrush(Color.FromRgb(0x9A, 0x9A, 0x9A));
	public static Brush SpawnerBrush = new SolidColorBrush(Color.FromRgb(0xC8, 0xC8, 0xC8));
	public static Brush PrimaryBrush = new SolidColorBrush(Color.FromRgb(0xE6, 0xE6, 0xE6));
	public static Brush SecondaryBrush = new SolidColorBrush(Color.FromRgb(0xC8, 0xC8, 0xC8));
	public static Brush FaintBrush = new SolidColorBrush(Color.FromRgb(0x70, 0x70, 0x70));
	public static Brush SelectionBrush = new SolidColorBrush(Color.FromRgb(0x2C, 0x5D, 0x87));

	private readonly ListBox _list = new ListBox();
	private readonly TextBox _search = new TextBox();
	private readonly BulkCollection<HierRow> _rows = new BulkCollection<HierRow>();
	private readonly Canvas _overlay = new Canvas();
	private readonly TextBox _renameBox = new TextBox();
	private HierRow? _renameRow;

	private EditorDocument? _document;
	private ViewportHost? _viewport;

	// level content: source -> base name -> items
	private readonly Dictionary<string, Dictionary<string, List<MapItem>>> _levels = new Dictionary<string, Dictionary<string, List<MapItem>>>(StringComparer.OrdinalIgnoreCase);
	private readonly List<string> _levelOrder = new List<string>();
	private readonly HashSet<string> _expanded = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "scene" };
	private readonly HashSet<string> _hiddenKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
	private readonly HashSet<string> _lockedKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

	// editor-only folders (sidecar json, never written to the pak)
	private FolderState _folders = new FolderState();
	private string _sceneKey = "untitled";

	private HierRow? _anchor;
	private bool _rebuildQueued;
	private Point _pressPoint;
	private HierRow? _pressRow;
	private bool _syncing;

	public string SceneTitle { get; set; } = "Untitled";

	/// <summary>Create menu entries ("empty", "folder", "simple", "navblocker", "ssprocess") handled by the main window.</summary>
	public event Action<string>? CreateRequested;

	/// <summary>Context-menu commands handled by the main window ("duplicate", "delete", "copy", "paste", "frame", "convertprop").</summary>
	public event Action<string>? CommandRequested;

	public sealed class FolderState
	{
		public List<string> Folders = new List<string>();
		public Dictionary<string, string> Assign = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
	}

	public HierarchyPanel()
	{
		Background = (Application.Current.TryFindResource("Brush.Surface") as Brush) ?? new SolidColorBrush(Color.FromRgb(0x25, 0x25, 0x26));
		DockPanel top = new DockPanel { Margin = new Thickness(4, 4, 4, 4) };
		Button create = new Button { Content = "+ ▾", Width = 34, Margin = new Thickness(0, 0, 4, 0), ToolTip = "Create (empty object, folder, presets)", Padding = new Thickness(0) };
		create.Click += (_, _) => ShowCreateMenu(create);
		DockPanel.SetDock(create, Dock.Left);
		top.Children.Add(create);
		_search.ToolTip = "Search / filter the scene (Ctrl+F). Name contains (case-insensitive, * wildcards); t:prop t:box t:loot t:baked ... by kind; n:name; several terms = AND. 't: x' also matches names when x is no kind. The scene view greys out everything else.";
		_search.TextChanged += (_, _) =>
		{
			QueueRebuild();
			FilterTextChanged?.Invoke(_search.Text);
		};
		_search.KeyDown += (_, e) =>
		{
			if (e.Key == Key.Escape)
			{
				_search.Text = "";
				_list.Focus();
			}
			else if (e.Key == Key.Down)
			{
				_list.Focus();
			}
		};
		top.Children.Add(_search);
		DockPanel.SetDock(top, Dock.Top);
		Children.Add(top);

		Grid host = new Grid();
		_list.ItemsSource = _rows;
		_list.Background = Brushes.Transparent;
		_list.BorderThickness = new Thickness(0);
		_list.HorizontalContentAlignment = HorizontalAlignment.Stretch;
		_list.SelectionMode = SelectionMode.Single;
		_list.AllowDrop = true;
		_list.Focusable = true;
		VirtualizingPanel.SetIsVirtualizing(_list, true);
		VirtualizingPanel.SetVirtualizationMode(_list, VirtualizationMode.Recycling);
		ScrollViewer.SetCanContentScroll(_list, true);
		ScrollViewer.SetHorizontalScrollBarVisibility(_list, ScrollBarVisibility.Disabled);
		_list.ItemTemplate = (DataTemplate)XamlReader.Parse(RowTemplate);
		_list.ItemContainerStyle = (Style)XamlReader.Parse(ItemStyle);
		_list.PreviewMouseLeftButtonDown += List_PreviewMouseLeftButtonDown;
		_list.PreviewMouseLeftButtonUp += List_PreviewMouseLeftButtonUp;
		_list.PreviewMouseMove += List_PreviewMouseMove;
		_list.PreviewMouseRightButtonDown += List_PreviewMouseRightButtonDown;
		_list.MouseDoubleClick += List_MouseDoubleClick;
		_list.PreviewKeyDown += List_PreviewKeyDown;
		_list.DragOver += List_DragOver;
		_list.Drop += List_Drop;
		host.Children.Add(_list);
		_overlay.IsHitTestVisible = true;
		_overlay.Background = null;
		_renameBox.Visibility = Visibility.Collapsed;
		_renameBox.KeyDown += RenameBox_KeyDown;
		_renameBox.LostKeyboardFocus += (_, _) => CommitRename(true);
		_overlay.Children.Add(_renameBox);
		host.Children.Add(_overlay);
		Children.Add(host);
	}

	private const string RowTemplate = @"<DataTemplate xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation'>
  <Grid Height='20' Background='{Binding RowBrush}'>
    <Grid.ColumnDefinitions>
      <ColumnDefinition Width='18'/>
      <ColumnDefinition Width='16'/>
      <ColumnDefinition Width='*'/>
    </Grid.ColumnDefinitions>
    <TextBlock Grid.Column='0' Tag='eye' Text='{Binding EyeGlyph}' Opacity='{Binding EyeOpacity}' FontFamily='Segoe MDL2 Assets' FontSize='11' Foreground='#D0D0D0' VerticalAlignment='Center' HorizontalAlignment='Center' ToolTip='Show / hide in the scene view (editor only)' Background='Transparent' Width='18' TextAlignment='Center'/>
    <TextBlock Grid.Column='1' Tag='lock' Text='{Binding LockGlyph}' Opacity='{Binding LockOpacity}' FontFamily='Segoe MDL2 Assets' FontSize='10' Foreground='#D0D0D0' VerticalAlignment='Center' HorizontalAlignment='Center' ToolTip='Lock: not pickable in the scene view' Background='Transparent' Width='16' TextAlignment='Center'/>
    <StackPanel Grid.Column='2' Orientation='Horizontal' Margin='{Binding Indent}' VerticalAlignment='Center'>
      <TextBlock Tag='expand' Text='{Binding ExpandGlyph}' FontFamily='Segoe MDL2 Assets' FontSize='8' Width='14' Foreground='#B0B0B0' VerticalAlignment='Center' Background='Transparent' TextAlignment='Center'/>
      <TextBlock Text='{Binding Icon}' FontFamily='Segoe MDL2 Assets' FontSize='11' Foreground='{Binding IconBrush}' Margin='1,0,5,0' VerticalAlignment='Center'/>
      <TextBlock Text='{Binding Name}' Foreground='{Binding NameBrush}' FontWeight='{Binding NameWeight}' VerticalAlignment='Center' TextTrimming='CharacterEllipsis'/>
      <TextBlock Text='{Binding Suffix}' Foreground='#7A7A7A' Margin='6,0,0,0' FontSize='10.5' VerticalAlignment='Center'/>
    </StackPanel>
  </Grid>
</DataTemplate>";

	private const string ItemStyle = @"<Style xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' TargetType='ListBoxItem'>
  <Setter Property='Padding' Value='0'/>
  <Setter Property='Margin' Value='0'/>
  <Setter Property='BorderThickness' Value='0'/>
  <Setter Property='HorizontalContentAlignment' Value='Stretch'/>
  <Setter Property='Template'>
    <Setter.Value>
      <ControlTemplate TargetType='ListBoxItem'>
        <ContentPresenter/>
      </ControlTemplate>
    </Setter.Value>
  </Setter>
</Style>";

	public void Attach(EditorDocument document, ViewportHost? viewport)
	{
		_document = document;
		_viewport = viewport;
		document.SpawnerAdded += _ => QueueRebuild();
		document.SpawnerRemoved += _ => QueueRebuild();
		document.SpawnerChanged += OnSpawnerChanged;
		document.SelectionChanged += _ => SyncSelectionFromDocument();
		document.SceneReset += () => QueueRebuild();
		if (viewport != null)
		{
			viewport.MapItemAdded += OnMapItemAdded;
			viewport.MapItemsCleared += () =>
			{
				_levels.Clear();
				_levelOrder.Clear();
				QueueRebuild();
			};
			viewport.MapSelectionChanged += OnMapSelectionChanged;
			viewport.MapSelectionSetChanged += () =>
			{
				foreach (HierRow r in _rows)
				{
					if (r.Kind == HierKind.MapItem && r.Item != null)
					{
						r.Selected = viewport.IsMapItemSelected(r.Item);
					}
				}
			};
		}
		QueueRebuild();
	}

	// ------------------------------------------------------------------ folder persistence

	private static string FolderFile => Path.Combine(AppPaths.BaseDirectory, "hierarchy-folders.json");

	/// <summary>Switches the folder set to a scene (the -ingame pak name); folders are editor-only data.</summary>
	public void SetSceneKey(string key, string title)
	{
		SaveFolders();
		_sceneKey = string.IsNullOrEmpty(key) ? "untitled" : key;
		SceneTitle = title;
		_folders = new FolderState();
		try
		{
			if (File.Exists(FolderFile))
			{
				var all = JsonConvert.DeserializeObject<Dictionary<string, FolderState>>(File.ReadAllText(FolderFile));
				if (all != null && all.TryGetValue(_sceneKey, out var st) && st != null)
				{
					_folders = st;
					_folders.Assign = new Dictionary<string, string>(_folders.Assign ?? new Dictionary<string, string>(), StringComparer.OrdinalIgnoreCase);
				}
			}
		}
		catch (Exception ex)
		{
			Log.Warn("Hierarchy folders could not be read: " + ex.Message);
		}
		QueueRebuild();
	}

	public void SaveFolders()
	{
		try
		{
			Dictionary<string, FolderState> all = new Dictionary<string, FolderState>(StringComparer.OrdinalIgnoreCase);
			if (File.Exists(FolderFile))
			{
				all = JsonConvert.DeserializeObject<Dictionary<string, FolderState>>(File.ReadAllText(FolderFile)) ?? all;
			}
			if (_folders.Folders.Count == 0 && _folders.Assign.Count == 0)
			{
				all.Remove(_sceneKey);
			}
			else
			{
				all[_sceneKey] = _folders;
			}
			File.WriteAllText(FolderFile, JsonConvert.SerializeObject(all, Formatting.Indented));
		}
		catch (Exception ex)
		{
			Log.Warn("Hierarchy folders could not be saved: " + ex.Message);
		}
	}

	// ------------------------------------------------------------------ model events

	private void OnSpawnerChanged(Spawner s)
	{
		foreach (HierRow r in _rows)
		{
			if (r.Spawner == s)
			{
				if (r.Name != s.SpawnerName)
				{
					r.Name = s.SpawnerName;
				}
				break;
			}
		}
		// parent changes restructure the tree
		QueueRebuild();
	}

	private void OnMapItemAdded(MapItem item)
	{
		string src = item.Source.Length > 0 ? item.Source : "(level)";
		if (!_levels.TryGetValue(src, out var groups))
		{
			groups = new Dictionary<string, List<MapItem>>(StringComparer.OrdinalIgnoreCase);
			_levels[src] = groups;
			_levelOrder.Add(src);
		}
		if (!groups.TryGetValue(item.BaseName, out var list))
		{
			list = new List<MapItem>();
			groups[item.BaseName] = list;
		}
		list.Add(item);
		if (_hiddenKeys.Contains("level:" + src) || _hiddenKeys.Contains("group:" + src + "|" + item.BaseName))
		{
			_viewport?.SetMapItemHidden(item, true);
		}
		if (_lockedKeys.Contains("level:" + src) || _lockedKeys.Contains("group:" + src + "|" + item.BaseName))
		{
			item.Locked = true;
		}
		QueueRebuild();
	}

	private void OnMapSelectionChanged(MapItem? item)
	{
		if (_syncing)
		{
			return;
		}
		if (item != null)
		{
			string src = item.Source.Length > 0 ? item.Source : "(level)";
			bool changed = _expanded.Add("level:" + src);
			if (_levels.TryGetValue(src, out var g) && g.TryGetValue(item.BaseName, out var l) && l.Count > 1)
			{
				changed |= _expanded.Add("group:" + src + "|" + item.BaseName);
			}
			if (changed)
			{
				RebuildNow();
			}
		}
		foreach (HierRow r in _rows)
		{
			r.Selected = (r.Kind == HierKind.MapItem && r.Item != null && _viewport?.IsMapItemSelected(r.Item) == true) || (r.Spawner != null && _document != null && _document.Selection.Contains(r.Spawner));
		}
		HierRow? row = _rows.FirstOrDefault(r => r.Item == item && r.Kind == HierKind.MapItem);
		if (row != null)
		{
			_list.ScrollIntoView(row);
		}
	}

	private void SyncSelectionFromDocument()
	{
		if (_document == null)
		{
			return;
		}
		HashSet<Spawner> sel = new HashSet<Spawner>(_document.Selection);
		// reveal: expand the parents / folders of the primary
		Spawner? primary = _document.Selected;
		bool changed = false;
		if (primary != null)
		{
			changed |= _expanded.Add("scene");
			for (Spawner? p = primary.Parent; p != null; p = p.Parent)
			{
				changed |= _expanded.Add("sp:" + p.SpawnerName);
			}
			Spawner root = primary;
			while (root.Parent != null)
			{
				root = root.Parent;
			}
			if (_folders.Assign.TryGetValue(root.SpawnerName, out string? folder))
			{
				string acc = "";
				foreach (string part in folder.Split('/'))
				{
					acc = acc.Length == 0 ? part : acc + "/" + part;
					changed |= _expanded.Add("folder:" + acc);
				}
			}
		}
		if (changed)
		{
			RebuildNow();
		}
		MapItem? mapSel = _viewport?.SelectedMapItem;
		foreach (HierRow r in _rows)
		{
			r.Selected = (r.Spawner != null && r.Kind == HierKind.Spawner && sel.Contains(r.Spawner)) || (r.Kind == HierKind.MapItem && r.Item != null && _viewport?.IsMapItemSelected(r.Item) == true);
		}
		if (primary != null)
		{
			HierRow? row = _rows.FirstOrDefault(r => r.Spawner == primary && r.Kind == HierKind.Spawner);
			if (row != null)
			{
				_list.ScrollIntoView(row);
			}
		}
	}

	// ------------------------------------------------------------------ tree building

	/// <summary>Raised on every edit of the search box (the main window drives the scene-view grey filter from it).</summary>
	public event Action<string>? FilterTextChanged;

	public string SearchText => _search.Text;

	public void ClearSearch()
	{
		_search.Text = "";
	}

	public void QueueRebuild()
	{
		if (_rebuildQueued)
		{
			return;
		}
		_rebuildQueued = true;
		Dispatcher.BeginInvoke(DispatcherPriority.Background, (Action)RebuildNow);
	}

	public void RebuildNow()
	{
		_rebuildQueued = false;
		if (_document == null)
		{
			return;
		}
		ScrollViewer? sv = FindScrollViewer(_list);
		double offset = sv?.VerticalOffset ?? 0;
		List<HierRow> rows = new List<HierRow>();
		string q = _search.Text.Trim();
		HashSet<Spawner> sel = new HashSet<Spawner>(_document.Selection);
		MapItem? mapSel = _viewport?.SelectedMapItem;
		if (q.Length > 0)
		{
			BuildSearch(rows, q, sel, mapSel);
		}
		else
		{
			BuildScene(rows, sel);
			BuildLevels(rows, mapSel);
		}
		_rows.ReplaceAll(rows);
		if (sv != null)
		{
			Dispatcher.BeginInvoke(DispatcherPriority.Loaded, (Action)(() => sv.ScrollToVerticalOffset(offset)));
		}
	}

	private void BuildSearch(List<HierRow> rows, string q, HashSet<Spawner> sel, MapItem? mapSel)
	{
		SceneFilter? flt = SceneFilter.Parse(q);
		if (flt == null)
		{
			return;
		}
		HashSet<string> known = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
		foreach (Spawner s in _document!.Spawners)
		{
			known.UnionWith(SceneFilter.KindsOf(s));
		}
		foreach (string src in _levelOrder)
		{
			foreach (var kv in _levels[src])
			{
				foreach (MapItem it in kv.Value)
				{
					known.UnionWith(SceneFilter.KindsOf(it));
				}
			}
		}
		flt.Bind(known);
		foreach (Spawner s in _document!.Spawners)
		{
			if (flt.Match(s.SpawnerName + " " + s.ArtGroup, SceneFilter.KindsOf(s)))
			{
				rows.Add(SpawnerRow(s, 0, sel));
			}
		}
		int n = 0;
		foreach (string src in _levelOrder)
		{
			foreach (var kv in _levels[src])
			{
				foreach (MapItem it in kv.Value)
				{
					if (flt.Match(it.Name, SceneFilter.KindsOf(it)))
					{
						rows.Add(new HierRow { Kind = HierKind.MapItem, Depth = 0, Item = it, Name = it.Name + "   · " + src, Hidden = it.Hidden, Locked = it.Locked, Selected = _viewport?.IsMapItemSelected(it) == true });
						if (++n >= 3000)
						{
							rows.Add(new HierRow { Kind = HierKind.Folder, Name = "(more results: refine the search)", Key = "" });
							return;
						}
					}
				}
			}
		}
	}

	private HierRow SpawnerRow(Spawner s, int depth, HashSet<Spawner> sel)
	{
		return new HierRow
		{
			Kind = HierKind.Spawner,
			Depth = depth,
			Spawner = s,
			Name = s.SpawnerName,
			Key = "sp:" + s.SpawnerName,
			Selected = sel.Contains(s),
			Hidden = _viewport?.IsSpawnerHidden(s) ?? false,
			Locked = _viewport?.IsSpawnerLocked(s) ?? false
		};
	}

	private void BuildScene(List<HierRow> rows, HashSet<Spawner> sel)
	{
		Dictionary<Spawner, List<Spawner>> children = new Dictionary<Spawner, List<Spawner>>();
		HashSet<Spawner> all = new HashSet<Spawner>(_document!.Spawners);
		List<Spawner> roots = new List<Spawner>();
		foreach (Spawner s in _document.Spawners)
		{
			if (s.Parent != null && all.Contains(s.Parent))
			{
				if (!children.TryGetValue(s.Parent, out var l))
				{
					children[s.Parent] = l = new List<Spawner>();
				}
				l.Add(s);
			}
			else
			{
				roots.Add(s);
			}
		}
		HierRow scene = new HierRow { Kind = HierKind.SceneRoot, Depth = 0, Name = SceneTitle, Key = "scene", HasChildren = true, Expanded = _expanded.Contains("scene"), ChildCount = _document.Spawners.Count };
		rows.Add(scene);
		if (!scene.Expanded)
		{
			return;
		}
		// folders (editor-only): root spawners assigned to a folder go under it
		Dictionary<string, List<Spawner>> inFolder = new Dictionary<string, List<Spawner>>(StringComparer.OrdinalIgnoreCase);
		List<Spawner> loose = new List<Spawner>();
		foreach (Spawner r in roots)
		{
			if (_folders.Assign.TryGetValue(r.SpawnerName, out string? f) && _folders.Folders.Contains(f, StringComparer.OrdinalIgnoreCase))
			{
				if (!inFolder.TryGetValue(f, out var l))
				{
					inFolder[f] = l = new List<Spawner>();
				}
				l.Add(r);
			}
			else
			{
				loose.Add(r);
			}
		}
		foreach (string folder in _folders.Folders.Where(f => !f.Contains('/')).OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
		{
			AddFolder(rows, folder, 1, inFolder, children, sel);
		}
		foreach (Spawner r in loose)
		{
			AddSpawnerTree(rows, r, 1, children, sel);
		}
	}

	private void AddFolder(List<HierRow> rows, string path, int depth, Dictionary<string, List<Spawner>> inFolder, Dictionary<Spawner, List<Spawner>> children, HashSet<Spawner> sel)
	{
		List<string> sub = _folders.Folders.Where(f => f.StartsWith(path + "/", StringComparison.OrdinalIgnoreCase) && !f.Substring(path.Length + 1).Contains('/')).OrderBy(f => f, StringComparer.OrdinalIgnoreCase).ToList();
		inFolder.TryGetValue(path, out var members);
		int count = (members?.Count ?? 0) + sub.Count;
		string key = "folder:" + path;
		HierRow row = new HierRow { Kind = HierKind.Folder, Depth = depth, Name = path.Split('/').Last(), Key = path, HasChildren = count > 0, Expanded = _expanded.Contains(key), ChildCount = members?.Count ?? 0, Hidden = _hiddenKeys.Contains(key), Locked = _lockedKeys.Contains(key) };
		rows.Add(row);
		if (!row.Expanded)
		{
			return;
		}
		foreach (string s in sub)
		{
			AddFolder(rows, s, depth + 1, inFolder, children, sel);
		}
		if (members != null)
		{
			foreach (Spawner m in members)
			{
				AddSpawnerTree(rows, m, depth + 1, children, sel);
			}
		}
	}

	private void AddSpawnerTree(List<HierRow> rows, Spawner s, int depth, Dictionary<Spawner, List<Spawner>> children, HashSet<Spawner> sel)
	{
		HierRow row = SpawnerRow(s, depth, sel);
		children.TryGetValue(s, out var kids);
		row.HasChildren = kids != null && kids.Count > 0;
		row.Expanded = row.HasChildren && _expanded.Contains(row.Key);
		rows.Add(row);
		if (row.Expanded && depth < 64)
		{
			foreach (Spawner k in kids!)
			{
				AddSpawnerTree(rows, k, depth + 1, children, sel);
			}
		}
	}

	private void BuildLevels(List<HierRow> rows, MapItem? mapSel)
	{
		foreach (string src in _levelOrder)
		{
			var groups = _levels[src];
			int total = groups.Values.Sum(l => l.Count);
			string key = "level:" + src;
			HierRow lv = new HierRow { Kind = HierKind.LevelRoot, Depth = 0, Name = src, Key = src, HasChildren = true, Expanded = _expanded.Contains(key), ChildCount = total, Hidden = _hiddenKeys.Contains(key), Locked = _lockedKeys.Contains(key) };
			rows.Add(lv);
			if (!lv.Expanded)
			{
				continue;
			}
			foreach (var kv in groups.OrderBy(k => k.Key, StringComparer.OrdinalIgnoreCase))
			{
				if (kv.Value.Count == 1)
				{
					MapItem it = kv.Value[0];
					rows.Add(new HierRow { Kind = HierKind.MapItem, Depth = 1, Item = it, Name = it.Name, Key = src, Hidden = it.Hidden, Locked = it.Locked, Selected = _viewport?.IsMapItemSelected(it) == true });
					continue;
				}
				string gk = "group:" + src + "|" + kv.Key;
				HierRow g = new HierRow { Kind = HierKind.MapGroup, Depth = 1, Name = kv.Key, Key = src + "|" + kv.Key, HasChildren = true, Expanded = _expanded.Contains(gk), ChildCount = kv.Value.Count, Hidden = kv.Value.All(i => i.Hidden), Locked = kv.Value.All(i => i.Locked) };
				rows.Add(g);
				if (g.Expanded)
				{
					foreach (MapItem it in kv.Value)
					{
						rows.Add(new HierRow { Kind = HierKind.MapItem, Depth = 2, Item = it, Name = it.Name, Key = src, Hidden = it.Hidden, Locked = it.Locked, Selected = _viewport?.IsMapItemSelected(it) == true });
					}
				}
			}
		}
	}

	private static string ExpandKey(HierRow r) => r.Kind switch
	{
		HierKind.SceneRoot => "scene",
		HierKind.Folder => "folder:" + r.Key,
		HierKind.Spawner => r.Key,
		HierKind.LevelRoot => "level:" + r.Key,
		HierKind.MapGroup => "group:" + r.Key,
		_ => ""
	};

	// ------------------------------------------------------------------ input

	private HierRow? RowAt(DependencyObject? d, out string? tag)
	{
		tag = null;
		while (d != null && d != _list)
		{
			if (tag == null && d is FrameworkElement fe && fe.Tag is string t)
			{
				tag = t;
			}
			if (d is ListBoxItem lbi)
			{
				return lbi.DataContext as HierRow;
			}
			d = d is Visual || d is System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d);
		}
		return null;
	}

	private void List_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
	{
		HierRow? row = RowAt(e.OriginalSource as DependencyObject, out string? tag);
		_list.Focus();
		e.Handled = true;
		if (row == null)
		{
			if (Keyboard.Modifiers == ModifierKeys.None)
			{
				_document?.Select(null);
				_viewport?.SelectMapItem(null);
			}
			return;
		}
		if (e.ClickCount == 2)
		{
			Activate(row, frame: true);
			return;
		}
		switch (tag)
		{
		case "expand":
			ToggleExpand(row);
			return;
		case "eye":
			if (Keyboard.Modifiers.HasFlag(ModifierKeys.Alt) && ToggleSingle(row, isHide: true))
			{
				return;
			}
			ToggleHidden(row);
			return;
		case "lock":
			if (Keyboard.Modifiers.HasFlag(ModifierKeys.Alt) && ToggleSingle(row, isHide: false))
			{
				return;
			}
			ToggleLocked(row);
			return;
		}
		_pressRow = row;
		_pressPoint = e.GetPosition(_list);
		ClickSelect(row);
	}

	private void List_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
	{
		_pressRow = null;
	}

	private void List_MouseDoubleClick(object sender, MouseButtonEventArgs e)
	{
	}

	private void ClickSelect(HierRow row)
	{
		if (_document == null)
		{
			return;
		}
		bool ctrl = Keyboard.Modifiers.HasFlag(ModifierKeys.Control);
		bool shift = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift);
		if (row.Kind == HierKind.Spawner && row.Spawner != null)
		{
			_syncing = true;
			try
			{
				if (shift && _anchor != null && _anchor.Kind == HierKind.Spawner)
				{
					int a = _rows.IndexOf(_anchor);
					int b = _rows.IndexOf(row);
					if (a >= 0 && b >= 0)
					{
						List<Spawner> range = _rows.Skip(Math.Min(a, b)).Take(Math.Abs(a - b) + 1).Where(r => r.Kind == HierKind.Spawner && r.Spawner != null).Select(r => r.Spawner!).ToList();
						if (ctrl)
						{
							range = _document.Selection.Union(range).ToList();
						}
						_document.SelectMany(range, row.Spawner);
					}
				}
				else if (ctrl)
				{
					_document.ToggleSelect(row.Spawner);
					_anchor = row;
				}
				else
				{
					_document.Select(row.Spawner);
					_anchor = row;
				}
			}
			finally
			{
				_syncing = false;
			}
			SyncSelectionFromDocument();
			return;
		}
		if (row.Kind == HierKind.MapItem && row.Item != null)
		{
			if (_viewport != null && shift && _anchor != null && _anchor.Kind == HierKind.MapItem && _anchor.Item != null)
			{
				int a = _rows.IndexOf(_anchor);
				int b = _rows.IndexOf(row);
				if (a >= 0 && b >= 0)
				{
					List<MapItem> range = _rows.Skip(Math.Min(a, b)).Take(Math.Abs(a - b) + 1).Where(r => r.Kind == HierKind.MapItem && r.Item != null).Select(r => r.Item!).ToList();
					if (ctrl)
					{
						range = _viewport.SelectedMapItems.Union(range).ToList();
					}
					_viewport.SetMapItems(range, row.Item);
				}
				return;
			}
			if (_viewport != null && ctrl)
			{
				_viewport.ToggleMapItem(row.Item);      // Ctrl+click: add / remove this level object
			}
			else
			{
				_viewport?.SelectMapItem(row.Item);
			}
			_anchor = row;
			return;
		}
		if (row.Kind == HierKind.Folder && !ctrl)
		{
			// Unity: clicking a folder object selects it; here: select its members
			List<Spawner> members = FolderMembers(row.Key).ToList();
			if (members.Count > 0)
			{
				_document.SelectMany(members);
			}
			else
			{
				_document.Select(null);
			}
			foreach (HierRow r in _rows)
			{
				r.Selected = r == row || (r.Spawner != null && members.Contains(r.Spawner));
			}
			_anchor = row;
			return;
		}
		foreach (HierRow r in _rows)
		{
			r.Selected = r == row;
		}
		_anchor = row;
	}

	private IEnumerable<Spawner> FolderMembers(string path)
	{
		if (_document == null)
		{
			yield break;
		}
		foreach (Spawner s in _document.Spawners)
		{
			Spawner root = s;
			while (root.Parent != null)
			{
				root = root.Parent;
			}
			if (_folders.Assign.TryGetValue(root.SpawnerName, out string? f) && (string.Equals(f, path, StringComparison.OrdinalIgnoreCase) || f.StartsWith(path + "/", StringComparison.OrdinalIgnoreCase)))
			{
				yield return s;
			}
		}
	}

	private void Activate(HierRow row, bool frame)
	{
		switch (row.Kind)
		{
		case HierKind.Spawner:
			if (row.Spawner != null)
			{
				_document?.Select(row.Spawner);
				if (frame)
				{
					_viewport?.FrameSelected();
				}
			}
			break;
		case HierKind.MapItem:
			if (row.Item != null)
			{
				_viewport?.SelectMapItem(row.Item, frame);
			}
			break;
		case HierKind.Folder:
		{
			List<Spawner> members = FolderMembers(row.Key).ToList();
			if (members.Count > 0)
			{
				_document?.SelectMany(members);
				_viewport?.FrameSelected();
			}
			break;
		}
		case HierKind.LevelRoot:
		case HierKind.MapGroup:
		{
			List<MapItem> items = ItemsOf(row).ToList();
			if (items.Count > 0)
			{
				Vector3 lo = new Vector3(float.MaxValue);
				Vector3 hi = new Vector3(float.MinValue);
				foreach (MapItem i in items)
				{
					lo = Vector3.Min(lo, i.BoundsMin);
					hi = Vector3.Max(hi, i.BoundsMax);
				}
				_viewport?.FrameBox(lo, hi);
			}
			break;
		}
		default:
			ToggleExpand(row);
			break;
		}
	}

	private IEnumerable<MapItem> ItemsOf(HierRow row)
	{
		if (row.Kind == HierKind.MapItem && row.Item != null)
		{
			yield return row.Item;
		}
		else if (row.Kind == HierKind.LevelRoot && _levels.TryGetValue(row.Key, out var g))
		{
			foreach (var l in g.Values)
			{
				foreach (MapItem i in l)
				{
					yield return i;
				}
			}
		}
		else if (row.Kind == HierKind.MapGroup)
		{
			int bar = row.Key.IndexOf('|');
			if (bar > 0 && _levels.TryGetValue(row.Key.Substring(0, bar), out var g2) && g2.TryGetValue(row.Key.Substring(bar + 1), out var l2))
			{
				foreach (MapItem i in l2)
				{
					yield return i;
				}
			}
		}
	}

	private void ToggleExpand(HierRow row)
	{
		if (!row.HasChildren)
		{
			return;
		}
		string k = ExpandKey(row);
		bool all = Keyboard.Modifiers.HasFlag(ModifierKeys.Alt);
		if (!_expanded.Remove(k))
		{
			_expanded.Add(k);
			if (all && row.Kind == HierKind.LevelRoot && _levels.TryGetValue(row.Key, out var g))
			{
				foreach (string b in g.Keys)
				{
					_expanded.Add("group:" + row.Key + "|" + b);
				}
			}
		}
		RebuildNow();
	}

	private IEnumerable<Spawner> SubtreeOf(Spawner s)
	{
		return _document?.CollectSubtree(s) ?? new List<Spawner> { s };
	}

	private void ToggleHidden(HierRow row)
	{
		bool hide = !row.Hidden;
		RunFlagChange((hide ? "Hide " : "Show ") + row.Name, () => ApplyFlag(row, hide, isHide: true));
		RebuildNow();
	}

	/// <summary>Unity: Alt-click on the eye / lock icon = this object only (its children keep their state). False = not a spawner row.</summary>
	private bool ToggleSingle(HierRow row, bool isHide)
	{
		if (row.Kind != HierKind.Spawner || row.Spawner == null || _viewport == null)
		{
			return false;
		}
		Spawner s = row.Spawner;
		bool on = isHide ? !_viewport.IsSpawnerHidden(s) : !_viewport.IsSpawnerLocked(s);
		string what = (isHide ? (on ? "Hide " : "Show ") : (on ? "Lock " : "Unlock ")) + s.SpawnerName + " (object only)";
		RunFlagChange(what, () =>
		{
			if (isHide)
			{
				_viewport.SetSpawnerHidden(s, on);
			}
			else
			{
				_viewport.SetSpawnerLocked(s, on);
			}
		});
		RebuildNow();
		return true;
	}

	private void ToggleLocked(HierRow row)
	{
		bool locked = !row.Locked;
		RunFlagChange((locked ? "Lock " : "Unlock ") + row.Name, () => ApplyFlag(row, locked, isHide: false));
		RebuildNow();
	}

	// ------------------------------------------------------------------ undo / redo of Hide / Show / Lock 

	private sealed class FlagSnap
	{
		public readonly Dictionary<Spawner, (bool H, bool L)> Sp = new Dictionary<Spawner, (bool, bool)>();
		public readonly Dictionary<MapItem, (bool H, bool L)> It = new Dictionary<MapItem, (bool, bool)>();
		public HashSet<string> Hk = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
		public HashSet<string> Lk = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
	}

	private FlagSnap CaptureFlags()
	{
		FlagSnap f = new FlagSnap { Hk = new HashSet<string>(_hiddenKeys, StringComparer.OrdinalIgnoreCase), Lk = new HashSet<string>(_lockedKeys, StringComparer.OrdinalIgnoreCase) };
		if (_viewport != null && _document != null)
		{
			foreach (Spawner s in _document.Spawners)
			{
				f.Sp[s] = (_viewport.IsSpawnerHidden(s), _viewport.IsSpawnerLocked(s));
			}
			foreach (MapItem i in _viewport.MapItems)
			{
				f.It[i] = (i.Hidden, i.Locked);
			}
		}
		return f;
	}

	private void SetFlags(FlagSnap target)
	{
		if (_viewport == null)
		{
			return;
		}
		foreach (var (s, v) in target.Sp)
		{
			if (_viewport.IsSpawnerHidden(s) != v.H)
			{
				_viewport.SetSpawnerHidden(s, v.H);
			}
			if (_viewport.IsSpawnerLocked(s) != v.L)
			{
				_viewport.SetSpawnerLocked(s, v.L);
			}
		}
		foreach (var (i, v) in target.It)
		{
			_viewport.SetMapItemHidden(i, v.H);
			i.Locked = v.L;
		}
		_hiddenKeys.Clear();
		_hiddenKeys.UnionWith(target.Hk);
		_lockedKeys.Clear();
		_lockedKeys.UnionWith(target.Lk);
		RebuildNow();
	}

	/// <summary>Undoable Hide / Show / Lock: runs change, and records the difference (spawners, level items, folder / level / group keys) on the editor's undo stack, so Ctrl+Z / Ctrl+Y
	/// order it correctly with transform edits.</summary>
	public void RunFlagChange(string description, Action change)
	{
		FlagSnap before = CaptureFlags();
		change();
		FlagSnap after = CaptureFlags();
		FlagSnap b = new FlagSnap { Hk = before.Hk, Lk = before.Lk };
		FlagSnap a = new FlagSnap { Hk = after.Hk, Lk = after.Lk };
		foreach (var (s, v) in after.Sp)
		{
			if (before.Sp.TryGetValue(s, out var o) && o != v)
			{
				b.Sp[s] = o;
				a.Sp[s] = v;
			}
		}
		foreach (var (i, v) in after.It)
		{
			if (before.It.TryGetValue(i, out var o) && o != v)
			{
				b.It[i] = o;
				a.It[i] = v;
			}
		}
		if (_document != null && (a.Sp.Count > 0 || a.It.Count > 0 || !before.Hk.SetEquals(after.Hk) || !before.Lk.SetEquals(after.Lk)))
		{
			_document.Undo.Record(new FlagCommand(this, b, a, description));
		}
	}

	private sealed class FlagCommand : IEditorCommand
	{
		private readonly HierarchyPanel _p;
		private readonly FlagSnap _before, _after;

		public string Description { get; }

		public FlagCommand(HierarchyPanel p, FlagSnap before, FlagSnap after, string description)
		{
			_p = p; _before = before; _after = after; Description = description;
		}

		public void Apply() => _p.SetFlags(_after);

		public void Revert() => _p.SetFlags(_before);
	}

	/// <summary>Everything the view hides right now: spawners, level items (counted per source), and the folder / level / group hide keys.</summary>
	public IReadOnlyCollection<string> HiddenKeys => _hiddenKeys;

	/// <summary>Show every view-hidden thing (undoable as one step).</summary>
	public void ShowAllHidden()
	{
		RunFlagChange("Show all hidden", () =>
		{
			if (_viewport != null && _document != null)
			{
				foreach (Spawner s in _document.Spawners.Where(_viewport.IsSpawnerHidden).ToList())
				{
					_viewport.SetSpawnerHidden(s, false);
				}
				foreach (MapItem i in _viewport.MapItems.Where(x => x.Hidden).ToList())
				{
					_viewport.SetMapItemHidden(i, false);
				}
			}
			_hiddenKeys.Clear();
		});
		RebuildNow();
	}

	private void ApplyFlag(HierRow row, bool on, bool isHide)
	{
		if (_viewport == null)
		{
			return;
		}
		HashSet<string> keys = isHide ? _hiddenKeys : _lockedKeys;
		switch (row.Kind)
		{
		case HierKind.Spawner:
			foreach (Spawner s in SubtreeOf(row.Spawner!))
			{
				if (isHide)
				{
					_viewport.SetSpawnerHidden(s, on);
				}
				else
				{
					_viewport.SetSpawnerLocked(s, on);
				}
			}
			break;
		case HierKind.Folder:
		case HierKind.SceneRoot:
		{
			IEnumerable<Spawner> members = row.Kind == HierKind.Folder ? FolderMembers(row.Key).ToList() : _document!.Spawners.ToList();
			string k = row.Kind == HierKind.Folder ? "folder:" + row.Key : "scene";
			if (on)
			{
				keys.Add(k);
			}
			else
			{
				keys.Remove(k);
			}
			foreach (Spawner s in members)
			{
				if (isHide)
				{
					_viewport.SetSpawnerHidden(s, on);
				}
				else
				{
					_viewport.SetSpawnerLocked(s, on);
				}
			}
			break;
		}
		default:
		{
			string k = row.Kind == HierKind.LevelRoot ? "level:" + row.Key : row.Kind == HierKind.MapGroup ? "group:" + row.Key : "";
			if (k.Length > 0)
			{
				if (on)
				{
					keys.Add(k);
				}
				else
				{
					keys.Remove(k);
				}
			}
			foreach (MapItem i in ItemsOf(row))
			{
				if (isHide)
				{
					_viewport.SetMapItemHidden(i, on);
				}
				else
				{
					i.Locked = on;
				}
			}
			break;
		}
		}
	}

	private void List_PreviewMouseMove(object sender, MouseEventArgs e)
	{
		if (_pressRow == null || e.LeftButton != MouseButtonState.Pressed || _document == null)
		{
			return;
		}
		Point p = e.GetPosition(_list);
		if (Math.Abs(p.X - _pressPoint.X) < 5 && Math.Abs(p.Y - _pressPoint.Y) < 5)
		{
			return;
		}
		HierRow row = _pressRow;
		_pressRow = null;
		List<Spawner> drag = row.Kind == HierKind.Spawner && row.Spawner != null
			? (_document.Selection.Contains(row.Spawner) ? _document.Selection.ToList() : new List<Spawner> { row.Spawner })
			: new List<Spawner>();
		if (drag.Count == 0)
		{
			return;
		}
		DataObject data = new DataObject("T2RHierarchySpawners", drag);
		DragDrop.DoDragDrop(_list, data, DragDropEffects.Move);
	}

	private void List_DragOver(object sender, DragEventArgs e)
	{
		e.Effects = e.Data.GetDataPresent("T2RHierarchySpawners") ? DragDropEffects.Move : DragDropEffects.None;
		e.Handled = true;
	}

	private void List_Drop(object sender, DragEventArgs e)
	{
		if (_document == null || !(e.Data.GetData("T2RHierarchySpawners") is List<Spawner> drag) || drag.Count == 0)
		{
			return;
		}
		HierRow? target = RowAt(e.OriginalSource as DependencyObject, out _);
		List<(Spawner, Spawner)> undo = new List<(Spawner, Spawner)>();
		string what;
		if (target?.Kind == HierKind.Spawner && target.Spawner != null)
		{
			Spawner parent = target.Spawner;
			foreach (Spawner s in drag)
			{
				if (s == parent || _document.WouldCreateParentCycle(s, parent))
				{
					Log.Warn($"Cannot parent '{s.SpawnerName}' under '{parent.SpawnerName}' (it would create a cycle).");
					continue;
				}
				Spawner before = s.Clone();
				s.Parent = parent;
				undo.Add((s, before));
			}
			_expanded.Add("sp:" + parent.SpawnerName);
			what = $"Parent {undo.Count} object(s) to '{parent.SpawnerName}'";
		}
		else if (target?.Kind == HierKind.Folder)
		{
			foreach (Spawner s in drag)
			{
				if (s.Parent != null)
				{
					Spawner before = s.Clone();
					s.Parent = null;
					undo.Add((s, before));
				}
				_folders.Assign[s.SpawnerName] = target.Key;
			}
			_expanded.Add("folder:" + target.Key);
			SaveFolders();
			what = $"Move {drag.Count} object(s) into folder '{target.Key}'";
		}
		else
		{
			foreach (Spawner s in drag)
			{
				_folders.Assign.Remove(s.SpawnerName);
				if (s.Parent != null)
				{
					Spawner before = s.Clone();
					s.Parent = null;
					undo.Add((s, before));
				}
			}
			SaveFolders();
			what = $"Unparent {drag.Count} object(s)";
		}
		if (undo.Count > 0)
		{
			_document.RecordSnapshotEdits(undo, what);
			foreach (var (s, _) in undo)
			{
				_document.NotifyChanged(s);
			}
		}
		Log.Info(what + " (world position kept).");
		RebuildNow();
		e.Handled = true;
	}

	private void List_PreviewKeyDown(object sender, KeyEventArgs e)
	{
		if (_renameRow != null)
		{
			return;
		}
		HierRow? cur = _anchor != null && _rows.Contains(_anchor) ? _anchor : _rows.FirstOrDefault(r => r.Selected);
		switch (e.Key)
		{
		case Key.F2:
			if (cur != null)
			{
				BeginRename(cur);
			}
			e.Handled = true;
			break;
		case Key.Up:
		case Key.Down:
		{
			int i = cur == null ? -1 : _rows.IndexOf(cur);
			int j = Math.Clamp(i + (e.Key == Key.Up ? -1 : 1), 0, _rows.Count - 1);
			if (j >= 0 && j < _rows.Count)
			{
				ClickSelect(_rows[j]);
				_list.ScrollIntoView(_rows[j]);
			}
			e.Handled = true;
			break;
		}
		case Key.Right:
			if (cur != null && cur.HasChildren && !cur.Expanded)
			{
				ToggleExpand(cur);
			}
			e.Handled = true;
			break;
		case Key.Left:
			if (cur != null && cur.HasChildren && cur.Expanded)
			{
				ToggleExpand(cur);
			}
			e.Handled = true;
			break;
		case Key.Return:
			if (cur != null)
			{
				Activate(cur, frame: false);
			}
			e.Handled = true;
			break;
		case Key.F:
			if (Keyboard.Modifiers.HasFlag(ModifierKeys.Control))
			{
				_search.Focus();
				_search.SelectAll();
				e.Handled = true;
			}
			break;
		}
	}

	public void FocusSearch()
	{
		_search.Focus();
		_search.SelectAll();
	}

	// ------------------------------------------------------------------ rename (F2)

	public void BeginRenameSelection()
	{
		HierRow? cur = _rows.FirstOrDefault(r => r.Selected && (r.Kind == HierKind.Spawner || r.Kind == HierKind.Folder));
		if (cur == null && _document?.Selected != null)
		{
			SyncSelectionFromDocument();
			cur = _rows.FirstOrDefault(r => r.Spawner == _document.Selected);
		}
		if (cur != null)
		{
			BeginRename(cur);
		}
	}

	private void BeginRename(HierRow row)
	{
		if (row.Kind != HierKind.Spawner && row.Kind != HierKind.Folder)
		{
			return;
		}
		_list.ScrollIntoView(row);
		_list.UpdateLayout();
		if (!(_list.ItemContainerGenerator.ContainerFromItem(row) is ListBoxItem lbi))
		{
			return;
		}
		Point p = lbi.TranslatePoint(new Point(0, 0), _overlay);
		_renameRow = row;
		_renameBox.Text = row.Kind == HierKind.Folder ? row.Name : row.Spawner!.SpawnerName;
		Canvas.SetLeft(_renameBox, p.X + 34 + row.Depth * 14 + 30);
		Canvas.SetTop(_renameBox, p.Y);
		_renameBox.Width = Math.Max(80, _overlay.ActualWidth - (p.X + 34 + row.Depth * 14 + 34));
		_renameBox.Height = 20;
		_renameBox.Visibility = Visibility.Visible;
		_renameBox.Focus();
		_renameBox.SelectAll();
	}

	private void RenameBox_KeyDown(object sender, KeyEventArgs e)
	{
		if (e.Key == Key.Return)
		{
			CommitRename(true);
			e.Handled = true;
		}
		else if (e.Key == Key.Escape)
		{
			CommitRename(false);
			e.Handled = true;
		}
	}

	private void CommitRename(bool apply)
	{
		HierRow? row = _renameRow;
		if (row == null)
		{
			return;
		}
		_renameRow = null;
		_renameBox.Visibility = Visibility.Collapsed;
		string name = _renameBox.Text.Trim();
		_list.Focus();
		if (!apply || name.Length == 0 || _document == null)
		{
			return;
		}
		if (row.Kind == HierKind.Spawner && row.Spawner != null && name != row.Spawner.SpawnerName)
		{
			if (_document.Spawners.Any(s => s != row.Spawner && s.SpawnerName == name))
			{
				Log.Warn($"Another object is already named '{name}' (names become game SIDs and must be unique).");
				return;
			}
			Spawner s = row.Spawner;
			Spawner before = s.Clone();
			string old = s.SpawnerName;
			s.SpawnerName = name;
			_document.RecordSnapshotEdit(s, before, "Rename " + old);
			_document.NotifyChanged(s);
			if (_folders.Assign.Remove(old, out string? f))
			{
				_folders.Assign[name] = f;
				SaveFolders();
			}
			Log.Info($"Renamed '{old}' to '{name}'.");
		}
		else if (row.Kind == HierKind.Folder && name != row.Name && !name.Contains('/'))
		{
			string oldPath = row.Key;
			int slash = oldPath.LastIndexOf('/');
			string newPath = slash >= 0 ? oldPath.Substring(0, slash + 1) + name : name;
			for (int i = 0; i < _folders.Folders.Count; i++)
			{
				string f = _folders.Folders[i];
				if (string.Equals(f, oldPath, StringComparison.OrdinalIgnoreCase))
				{
					_folders.Folders[i] = newPath;
				}
				else if (f.StartsWith(oldPath + "/", StringComparison.OrdinalIgnoreCase))
				{
					_folders.Folders[i] = newPath + f.Substring(oldPath.Length);
				}
			}
			foreach (string k in _folders.Assign.Keys.ToList())
			{
				string f = _folders.Assign[k];
				if (string.Equals(f, oldPath, StringComparison.OrdinalIgnoreCase))
				{
					_folders.Assign[k] = newPath;
				}
				else if (f.StartsWith(oldPath + "/", StringComparison.OrdinalIgnoreCase))
				{
					_folders.Assign[k] = newPath + f.Substring(oldPath.Length);
				}
			}
			SaveFolders();
			RebuildNow();
		}
	}

	// ------------------------------------------------------------------ folders + menus

	public void CreateFolder(string? parentPath = null, IEnumerable<Spawner>? members = null)
	{
		string baseName = "New Folder";
		string Make(int n) => (parentPath != null ? parentPath + "/" : "") + (n == 0 ? baseName : $"{baseName} ({n})");
		int i = 0;
		while (_folders.Folders.Contains(Make(i), StringComparer.OrdinalIgnoreCase))
		{
			i++;
		}
		string path = Make(i);
		_folders.Folders.Add(path);
		if (parentPath != null)
		{
			_expanded.Add("folder:" + parentPath);
		}
		_expanded.Add("folder:" + path);
		if (members != null)
		{
			foreach (Spawner s in members)
			{
				Spawner root = s;
				while (root.Parent != null)
				{
					root = root.Parent;
				}
				_folders.Assign[root.SpawnerName] = path;
			}
		}
		SaveFolders();
		RebuildNow();
		HierRow? row = _rows.FirstOrDefault(r => r.Kind == HierKind.Folder && r.Key == path);
		if (row != null)
		{
			BeginRename(row);
		}
	}

	private void DeleteFolder(string path)
	{
		_folders.Folders.RemoveAll(f => string.Equals(f, path, StringComparison.OrdinalIgnoreCase) || f.StartsWith(path + "/", StringComparison.OrdinalIgnoreCase));
		foreach (string k in _folders.Assign.Where(kv => string.Equals(kv.Value, path, StringComparison.OrdinalIgnoreCase) || kv.Value.StartsWith(path + "/", StringComparison.OrdinalIgnoreCase)).Select(kv => kv.Key).ToList())
		{
			_folders.Assign.Remove(k);
		}
		SaveFolders();
		RebuildNow();
		Log.Info($"Folder '{path}' removed (its objects stay in the scene).");
	}

	private void ShowCreateMenu(FrameworkElement anchor)
	{
		ContextMenu m = new ContextMenu();
		AddItem(m, "Create Empty (position marker)", "Ctrl+Shift+N", () => CreateRequested?.Invoke("empty"));
		AddItem(m, "Create Folder", "", () => CreateFolder());
		m.Items.Add(new Separator());
		AddItem(m, "Simple Object (prop)", "", () => CreateRequested?.Invoke("simple"));
		AddItem(m, "Nav Blocker", "", () => CreateRequested?.Invoke("navblocker"));
		AddItem(m, "SS Process", "", () => CreateRequested?.Invoke("ssprocess"));
		m.PlacementTarget = anchor;
		m.Placement = PlacementMode.Bottom;
		m.IsOpen = true;
	}

	private static MenuItem AddItem(ItemsControl m, string header, string gesture, Action action, bool enabled = true)
	{
		MenuItem mi = new MenuItem { Header = header, InputGestureText = gesture, IsEnabled = enabled };
		mi.Click += (_, _) => action();
		m.Items.Add(mi);
		return mi;
	}

	private void List_PreviewMouseRightButtonDown(object sender, MouseButtonEventArgs e)
	{
		HierRow? row = RowAt(e.OriginalSource as DependencyObject, out _);
		e.Handled = true;
		if (row != null && !row.Selected)
		{
			ClickSelect(row);
		}
		ContextMenu m = new ContextMenu();
		bool hasSpawnerSel = _document != null && _document.Selection.Count > 0;
		if (row == null || row.Kind == HierKind.SceneRoot || row.Kind == HierKind.Spawner || row.Kind == HierKind.Folder)
		{
			if (row?.Kind == HierKind.Spawner || (row?.Kind == HierKind.Folder && hasSpawnerSel))
			{
				AddItem(m, "Copy", "Ctrl+C", () => CommandRequested?.Invoke("copy"));
			}
			AddItem(m, "Paste", "Ctrl+V", () => CommandRequested?.Invoke("paste"));
			if (row?.Kind == HierKind.Spawner)
			{
				m.Items.Add(new Separator());
				AddItem(m, "Rename", "F2", () => BeginRename(row));
				AddItem(m, "Duplicate", "Ctrl+D", () => CommandRequested?.Invoke("duplicate"));
				AddItem(m, "Delete", "Del", () => CommandRequested?.Invoke("delete"));
				m.Items.Add(new Separator());
				AddItem(m, "Frame Selected", "F", () => CommandRequested?.Invoke("frame"));
				AddItem(m, "Select Children", "", () =>
				{
					if (_document != null && row.Spawner != null)
					{
						_document.SelectMany(_document.CollectSubtree(row.Spawner), row.Spawner);
					}
				});
				AddItem(m, "Unparent", "", () => CommandRequested?.Invoke("unparent"), row.Spawner?.Parent != null);
				AddItem(m, "Group Into New Folder", "", () => CreateFolder(null, _document?.Selection.ToList()));
			}
			if (row?.Kind == HierKind.Folder)
			{
				m.Items.Add(new Separator());
				AddItem(m, "Rename", "F2", () => BeginRename(row));
				AddItem(m, "Create Sub-Folder", "", () => CreateFolder(row.Key));
				AddItem(m, "Delete Folder (keep objects)", "", () => DeleteFolder(row.Key));
			}
			m.Items.Add(new Separator());
			AddItem(m, "Create Empty", "Ctrl+Shift+N", () => CreateRequested?.Invoke("empty"));
			AddItem(m, "Create Folder", "", () => CreateFolder(row?.Kind == HierKind.Folder ? row.Key : null));
			AddItem(m, "Simple Object (prop)", "", () => CreateRequested?.Invoke("simple"));
		}
		else
		{
			if (row.Kind == HierKind.MapItem && row.Item != null)
			{
				MapItem it = row.Item;
				var cls = CollisionCatalog.Classify(it);
				AddItem(m, "Frame", "F", () => _viewport?.SelectMapItem(it, true));
				AddItem(m, cls.Path == LevelObjectPath.ActorWithCollision ? $"Duplicate as Prop With Collision ({cls.Actor!.Name})" : "Duplicate (no collision actor: see Inspector)", "Ctrl+D", () => CommandRequested?.Invoke("convertprop"), cls.Path == LevelObjectPath.ActorWithCollision);
				AddItem(m, "Copy Name", "", () => TrySetClipboard(it.Name));
				AddItem(m, "Copy level_edit Spec (remove)", "", () => CommandRequested?.Invoke("levelspec-remove"), it.RecordOffset >= 0);
				AddItem(m, "Save as Prefab...", "", () => CommandRequested?.Invoke("prefab-save"), it.RecordOffset >= 0);
				m.Items.Add(new Separator());
			}
			if (row.Kind == HierKind.Spawner)
			{
				AddItem(m, "Create Prefab...", "", () => CommandRequested?.Invoke("prefab-group"));
			}
			AddItem(m, row.Hidden ? "Show" : "Hide", "", () => ToggleHidden(row));
			AddItem(m, row.Locked ? "Unlock (pickable)" : "Lock (not pickable)", "", () => ToggleLocked(row));
			if (row.Kind == HierKind.LevelRoot)
			{
				AddItem(m, "Expand All Groups", "Alt+click", () =>
				{
					_expanded.Add("level:" + row.Key);
					if (_levels.TryGetValue(row.Key, out var g))
					{
						foreach (string b in g.Keys)
						{
							_expanded.Add("group:" + row.Key + "|" + b);
						}
					}
					RebuildNow();
				});
				AddItem(m, "Collapse", "", () =>
				{
					_expanded.RemoveWhere(k => k == "level:" + row.Key || k.StartsWith("group:" + row.Key + "|", StringComparison.OrdinalIgnoreCase));
					RebuildNow();
				});
			}
		}
		m.PlacementTarget = _list;
		m.IsOpen = true;
	}

	private static void TrySetClipboard(string text)
	{
		try
		{
			Clipboard.SetText(text);
		}
		catch
		{
		}
	}

	private static ScrollViewer? FindScrollViewer(DependencyObject d)
	{
		if (d is ScrollViewer sv)
		{
			return sv;
		}
		int n = VisualTreeHelper.GetChildrenCount(d);
		for (int i = 0; i < n; i++)
		{
			ScrollViewer? r = FindScrollViewer(VisualTreeHelper.GetChild(d, i));
			if (r != null)
			{
				return r;
			}
		}
		return null;
	}

	/// <summary>After a spawner is renamed / duplicated elsewhere: keep folder membership (duplicates join the original's folder).</summary>
	public void CopyFolderMembership(Spawner from, Spawner to)
	{
		if (_folders.Assign.TryGetValue(from.SpawnerName, out string? f))
		{
			_folders.Assign[to.SpawnerName] = f;
			SaveFolders();
		}
	}
}
