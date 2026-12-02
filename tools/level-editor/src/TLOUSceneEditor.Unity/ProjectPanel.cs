using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Shapes;
using TLOUSceneEditor.Core;
using U = TLOUSceneEditor.Unity.UnityLook;

namespace TLOUSceneEditor.Unity;

public enum AssetKind { Empty, Prop, NavBlocker, Script, Prefab, Model, Folder, LevelPrefab, GroupPrefab, Material, Scene, Texture, Mesh, Text, File }

public sealed class AssetEntry : INotifyPropertyChanged
{
	/// <summary>"preset:simple" / "art:&lt;art group&gt;" / "file:&lt;project path&gt;" / "dir:&lt;project folder&gt;" / "key:&lt;built-in folder&gt;" / "scene:&lt;map key&gt;".</summary>
	public string Id = "";
	public string Name { get; set; } = "";
	/// <summary>Project path of a user file / folder, else null.</summary>
	public string? File;
	/// <summary>File time, so a changed file gets a new preview.</summary>
	public long Stamp;
	/// <summary>What AssetPreview draws for a user file (an art group, or "group:&lt;path&gt;|&lt;time&gt;").</summary>
	public string? FileArt;
	/// <summary>Colour of a material asset.</summary>
	public Color? Swatch;
	/// <summary>A level prefab whose level is not cut out yet.</summary>
	public bool Pending;
	public string Detail { get; set; } = "";
	public string Glyph { get; set; } = "";
	public Brush GlyphBrush { get; set; } = HierarchyPanel.SpawnerBrush;
	public AssetKind Kind { get; set; } = AssetKind.Prefab;
	/// <summary>Unity style path of the folder it lives in ("Assets/Collision Props/boat").</summary>
	public string Folder { get; set; } = "Assets";
	public string Category { get; set; } = "";

	private ImageSource? _thumb;
	/// <summary>Rendered preview (AssetPreview), null until it is ready.</summary>
	public ImageSource? Thumb
	{
		get => _thumb;
		set
		{
			_thumb = value;
			PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Thumb)));
		}
	}
	public bool ThumbAsked;

	/// <summary>The art group a preview is drawn from (null = presets without art).</summary>
	public string? PreviewArt => File != null ? FileArt : Id.StartsWith("art:", StringComparison.Ordinal) ? Id.Substring(4) : Id == "preset:simple" ? "barrel-wood-hvk" : null;

	private bool _sel;
	public bool IsSelected
	{
		get => _sel;
		set
		{
			if (_sel != value)
			{
				_sel = value;
				PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsSelected)));
			}
		}
	}

	public event PropertyChangedEventHandler? PropertyChanged;
}

/// <summary>One virtualized row of the icon grid.</summary>
public sealed class AssetRow
{
	public List<AssetEntry> Items { get; } = new List<AssetEntry>();
}

/// <summary>
/// Unity 6 Project window (two-column layout): toolbar ("+" create menu on the left; search, type filter and Apply on the right), folder tree on the left
/// (Favorites: search shortcuts; Assets: Presets / Collision Props by category / Art Groups), breadcrumb path over an icon grid on the right, and the
/// bottom bar with the selected asset's path and the icon size slider (slider at the far left = one-line list). Drag an entry into the Scene view to
/// place it under the cursor, double-click / Enter places it at the view centre. No previews from GPU readback: icons by kind (prefab cube = art group
/// with collision, model cube = art group only).
/// </summary>
public sealed partial class ProjectPanel : DockPanel
{
	public const string DragFormat = "T2RAsset";

	private const string FavCollision = "fav:collision";
	private const string FavArt = "fav:art";
	private const string FavPresets = "fav:presets";
	private const string DirAssets = "Project";
	private const string DirPresets = "Project/Presets";
	private const string DirScenes = "Project/Scenes";
	private const string DirCollision = "Project/Collision Props";
	private const string DirArt = "Project/Art Groups";

	/// <summary>Names at the top of the tree that the user cannot take.</summary>
	private static readonly string[] BuiltIn = { "Scenes", "Presets", "Collision Props", "Art Groups" };

	private readonly TreeView _tree = new TreeView();
	private readonly ListBox _grid = new ListBox();
	private readonly TextBox _search = new TextBox();
	private readonly TextBlock _searchHint = new TextBlock();
	private readonly StackPanel _crumbs = new StackPanel { Orientation = Orientation.Horizontal };
	private readonly TextBlock _status = new TextBlock();
	private readonly ContentControl _statusIcon = new ContentControl();
	private readonly Slider _size = new Slider();
	private readonly BulkCollection<AssetRow> _rows = new BulkCollection<AssetRow>();
	private readonly Dictionary<string, TreeViewItem> _nodes = new Dictionary<string, TreeViewItem>();
	private TreeViewItem? _collisionNode;
	private List<AssetEntry> _presets = new List<AssetEntry>();
	private List<AssetEntry> _collision = new List<AssetEntry>();
	private List<AssetEntry> _allArt = new List<AssetEntry>();
	private List<AssetEntry> _list = new List<AssetEntry>();

	/// <summary>Search window (p:): every asset once (presets, collision props, art groups).</summary>
	public IEnumerable<AssetEntry> AllAssets => _files.Concat(_presets).Concat(_collision).Concat(_allArt).GroupBy(a => a.Id).Select(g => g.First());
	private string _folder = DirAssets;
	private string _typeFilter = "all";
	private int _cols = 1;
	private AssetEntry? _selected;

	/// <summary>Place an asset at the view centre (double-click / Enter).</summary>
	public event Action<string>? PlaceRequested;

	/// <summary>Apply an art group to the selected objects.</summary>
	public event Action<string>? ApplyRequested;

	/// <summary>An asset was clicked (Unity: the Inspector shows it with its preview).</summary>
	public event Action<AssetEntry>? AssetSelected;

	public ProjectPanel()
	{
		Background = U.B(U.Panel);
		TextElement.SetForeground(this, U.B(U.Text));
		LastChildFill = true;

		Border bar = BuildToolbar();
		DockPanel.SetDock(bar, Dock.Top);
		Children.Add(bar);

		Grid body = new Grid();
		body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(200), MinWidth = 110 });
		body.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
		body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MinWidth = 120 });
		BuildTree();
		Grid.SetColumn(_tree, 0);
		body.Children.Add(_tree);
		GridSplitter split = new GridSplitter { Width = 2, Background = U.B(U.Line), HorizontalAlignment = HorizontalAlignment.Stretch, ResizeBehavior = GridResizeBehavior.PreviousAndNext, Focusable = false };
		Grid.SetColumn(split, 1);
		body.Children.Add(split);
		DockPanel right = new DockPanel();
		Border crumbBar = new Border { Height = 22, Background = U.B(U.Panel), BorderBrush = U.B(U.Rgb(0x2A, 0x2A, 0x2A)), BorderThickness = new Thickness(0, 0, 0, 1), Padding = new Thickness(6, 0, 6, 0), Child = _crumbs };
		DockPanel.SetDock(crumbBar, Dock.Top);
		right.Children.Add(crumbBar);
		Border bottom = BuildBottomBar();
		DockPanel.SetDock(bottom, Dock.Bottom);
		right.Children.Add(bottom);
		BuildGrid();
		right.Children.Add(_grid);
		Grid.SetColumn(right, 2);
		body.Children.Add(right);
		Children.Add(body);
		UpdateCrumbs();
	}

	// ------------------------------------------------------------------ toolbar

	private Border BuildToolbar()
	{
		DockPanel d = new DockPanel { LastChildFill = false, Height = 24 };
		Button plus = U.Btn(U.SceneButton, U.Glyph("", 11), "", "Create: folder, prefab, material, scene, note, or a preset in the scene", () => { }, dropDown: true);
		plus.Margin = new Thickness(4, 0, 0, 0);
		plus.Click += (_, _) =>
		{
			ContextMenu m = new ContextMenu { PlacementTarget = plus, Placement = PlacementMode.Bottom };
			FillCreateMenu(m, CurrentFolderRel ?? "");
			m.IsOpen = true;
		};
		DockPanel.SetDock(plus, Dock.Left);
		d.Children.Add(plus);

		Button apply = U.Btn(U.FlatButton, U.Glyph("", 13), "", "Apply: set the selected objects' Art Group to the selected art group", ApplySelected);
		apply.Margin = new Thickness(2, 0, 4, 0);
		DockPanel.SetDock(apply, Dock.Right);
		d.Children.Add(apply);
		Button filter = U.Btn(U.FlatButton, U.Glyph("", 12), "", "Search by Type", () => { });
		filter.Click += (_, _) => U.DropMenu(filter,
			("All types", () => SetTypeFilter("all"), _typeFilter == "all"),
			("Presets", () => SetTypeFilter("preset"), _typeFilter == "preset"),
			("Saved prefabs", () => SetTypeFilter("saved"), _typeFilter == "saved"),
			("Materials", () => SetTypeFilter("material"), _typeFilter == "material"),
			("Scenes", () => SetTypeFilter("scene"), _typeFilter == "scene"),
			("Textures", () => SetTypeFilter("texture"), _typeFilter == "texture"),
			("Meshes", () => SetTypeFilter("mesh"), _typeFilter == "mesh"),
			("Prefab (art group with collision)", () => SetTypeFilter("prefab"), _typeFilter == "prefab"),
			("Model (art group only)", () => SetTypeFilter("model"), _typeFilter == "model"));
		DockPanel.SetDock(filter, Dock.Right);
		d.Children.Add(filter);

		// Unity search field: rounded, magnifier on the left, hint text while empty
		Grid sg = new Grid { Width = 230, Height = 19, Margin = new Thickness(0, 0, 4, 0), VerticalAlignment = VerticalAlignment.Center };
		Border sb = new Border { Background = U.B(U.Field), BorderBrush = U.B(U.Rgb(0x21, 0x21, 0x21)), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(3) };
		sg.Children.Add(sb);
		TextBlock mag = U.Glyph("", 10.5, U.TextDim);
		mag.Margin = new Thickness(6, 0, 0, 0);
		mag.HorizontalAlignment = HorizontalAlignment.Left;
		sg.Children.Add(mag);
		_searchHint.Text = "Search";
		_searchHint.Foreground = U.B(U.Rgb(0x7A, 0x7A, 0x7A));
		_searchHint.FontSize = 12;
		_searchHint.Margin = new Thickness(22, 0, 0, 0);
		_searchHint.VerticalAlignment = VerticalAlignment.Center;
		_searchHint.IsHitTestVisible = false;
		sg.Children.Add(_searchHint);
		_search.Background = Brushes.Transparent;
		_search.BorderThickness = new Thickness(0);
		_search.Padding = new Thickness(20, 0, 4, 0);
		_search.MinHeight = 0;
		_search.Height = 19;
		_search.FontSize = 12;
		_search.VerticalContentAlignment = VerticalAlignment.Center;
		_search.Foreground = U.B(U.Text);
		_search.CaretBrush = U.B(U.Text);
		_search.Template = (ControlTemplate)XamlReader.Parse("<ControlTemplate xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' TargetType='TextBox'><ScrollViewer x:Name='PART_ContentHost' xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml' Margin='{TemplateBinding Padding}' VerticalAlignment='Center' Focusable='False' HorizontalScrollBarVisibility='Hidden' VerticalScrollBarVisibility='Hidden'/></ControlTemplate>");
		_search.TextChanged += (_, _) =>
		{
			_searchHint.Visibility = _search.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
			Refilter();
		};
		_search.KeyDown += (_, e) =>
		{
			if (e.Key == Key.Escape)
			{
				_search.Text = "";
				e.Handled = true;
			}
		};
		sg.Children.Add(_search);
		DockPanel.SetDock(sg, Dock.Right);
		d.Children.Add(sg);
		return new Border { Background = U.B(U.PanelBar), BorderBrush = U.B(U.Line), BorderThickness = new Thickness(0, 0, 0, 1), Child = d };
	}

	private void SetTypeFilter(string f)
	{
		_typeFilter = f;
		Refilter();
	}

	private void ApplySelected()
	{
		if (_selected != null && _selected.Id.StartsWith("art:", StringComparison.Ordinal))
		{
			ApplyRequested?.Invoke(_selected.Id.Substring(4));
		}
	}

	// ------------------------------------------------------------------ folder tree

	private static Style? _treeItemStyle;

	private static Style TreeItemStyle()
	{
		return _treeItemStyle ??= (Style)XamlReader.Parse(@"<Style TargetType='TreeViewItem' xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml'>
  <Setter Property='Foreground' Value='#D2D2D2'/>
  <Setter Property='FocusVisualStyle' Value='{x:Null}'/>
  <Setter Property='Template'>
    <Setter.Value>
      <ControlTemplate TargetType='TreeViewItem'>
        <StackPanel>
          <Border x:Name='Row' Height='20' Background='Transparent' SnapsToDevicePixels='True'>
            <DockPanel Margin='{Binding Tag, RelativeSource={RelativeSource TemplatedParent}}'>
              <ToggleButton x:Name='Exp' Width='14' Focusable='False' IsChecked='{Binding IsExpanded, RelativeSource={RelativeSource TemplatedParent}}' ClickMode='Press'>
                <ToggleButton.Template>
                  <ControlTemplate TargetType='ToggleButton'>
                    <Border Background='Transparent'><Path x:Name='A' Data='M0,0 L4,3.5 L0,7 Z' Fill='#A8A8A8' HorizontalAlignment='Center' VerticalAlignment='Center'/></Border>
                    <ControlTemplate.Triggers>
                      <Trigger Property='IsChecked' Value='True'><Setter TargetName='A' Property='Data' Value='M0,0 L7,0 L3.5,4 Z'/></Trigger>
                    </ControlTemplate.Triggers>
                  </ControlTemplate>
                </ToggleButton.Template>
              </ToggleButton>
              <ContentPresenter ContentSource='Header' VerticalAlignment='Center'/>
            </DockPanel>
          </Border>
          <ItemsPresenter x:Name='Kids'/>
        </StackPanel>
        <ControlTemplate.Triggers>
          <Trigger Property='HasItems' Value='False'><Setter TargetName='Exp' Property='Visibility' Value='Hidden'/></Trigger>
          <Trigger Property='IsExpanded' Value='False'><Setter TargetName='Kids' Property='Visibility' Value='Collapsed'/></Trigger>
          <Trigger SourceName='Row' Property='IsMouseOver' Value='True'><Setter TargetName='Row' Property='Background' Value='#404040'/></Trigger>
          <MultiTrigger>
            <MultiTrigger.Conditions><Condition Property='IsSelected' Value='True'/><Condition Property='Selector.IsSelectionActive' Value='False'/></MultiTrigger.Conditions>
            <Setter TargetName='Row' Property='Background' Value='#4D4D4D'/>
          </MultiTrigger>
          <MultiTrigger>
            <MultiTrigger.Conditions><Condition Property='IsSelected' Value='True'/><Condition Property='Selector.IsSelectionActive' Value='True'/></MultiTrigger.Conditions>
            <Setter TargetName='Row' Property='Background' Value='#2C5D87'/>
          </MultiTrigger>
        </ControlTemplate.Triggers>
      </ControlTemplate>
    </Setter.Value>
  </Setter>
</Style>");
	}

	private TreeViewItem Node(ItemsControl parent, string key, FrameworkElement icon, string text, int depth, bool bold = false)
	{
		StackPanel h = new StackPanel { Orientation = Orientation.Horizontal };
		icon.Margin = new Thickness(0, 0, 5, 0);
		h.Children.Add(icon);
		h.Children.Add(new TextBlock { Text = text, FontSize = 12, FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal, VerticalAlignment = VerticalAlignment.Center });
		TreeViewItem n = new TreeViewItem { Header = h, Style = TreeItemStyle(), Tag = new Thickness(4 + depth * 14, 0, 0, 0), IsExpanded = true, DataContext = key };
		parent.Items.Add(n);
		_nodes[key] = n;
		return n;
	}

	private static FrameworkElement FolderIcon() => U.Glyph("", 13, U.Rgb(0xC2, 0xC2, 0xC2));

	private static FrameworkElement SearchIcon() => U.Glyph("", 11, U.Rgb(0xB0, 0xB0, 0xB0));

	private void BuildTree()
	{
		_tree.Background = U.B(U.Panel);
		_tree.BorderThickness = new Thickness(0);
		_tree.Padding = new Thickness(0, 4, 0, 4);
		_tree.FocusVisualStyle = null;
		ScrollViewer.SetHorizontalScrollBarVisibility(_tree, ScrollBarVisibility.Disabled);
		TreeViewItem fav = Node(_tree, "fav", U.Glyph("", 12, U.Rgb(0xC8, 0xC8, 0xC8)), "Favorites", 0, bold: true);
		Node(fav, FavPresets, SearchIcon(), "All Presets", 1);
		Node(fav, FavCollision, SearchIcon(), "All Collision Props", 1);
		Node(fav, FavArt, SearchIcon(), "All Art Groups", 1);
		TreeViewItem assets = Node(_tree, DirAssets, FolderIcon(), "Project", 0, bold: true);
		assets.Margin = new Thickness(0, 6, 0, 0);
		Node(assets, DirScenes, FolderIcon(), "Scenes", 1);
		Node(assets, DirPresets, FolderIcon(), "Presets", 1);
		_collisionNode = Node(assets, DirCollision, FolderIcon(), "Collision Props", 1);
		_collisionNode.IsExpanded = false;
		Node(assets, DirArt, FolderIcon(), "Art Groups", 1);
		_nodes[DirAssets].IsSelected = true;
		SetUpTreeInput();
		_tree.SelectedItemChanged += (_, _) =>
		{
			if (!_rebuilding && _tree.SelectedItem is TreeViewItem t && t.DataContext is string key && key != "fav")
			{
				_folder = key;
				if (_search.Text.Length > 0)
				{
					_search.Text = "";   // picking a folder ends the search, like Unity
				}
				UpdateCrumbs();
				Refilter();
			}
		};
	}

	private void OpenFolder(string key)
	{
		if (_nodes.TryGetValue(key, out TreeViewItem? n))
		{
			for (ItemsControl? p = ItemsControl.ItemsControlFromItemContainer(n); p is TreeViewItem pt; p = ItemsControl.ItemsControlFromItemContainer(pt))
			{
				pt.IsExpanded = true;
			}
			n.IsSelected = true;
			n.BringIntoView();
		}
	}

	/// <summary>Test hook (T2R_EDITOR_PROJECT=folder): open a folder and click its first asset.</summary>
	public void ShowFolderAndPickFirst(string key)
	{
		Log.Info($"project test: folder {key} known={_nodes.ContainsKey(key)} nodes={_nodes.Count}");
		OpenFolder(key);
		Log.Info($"project test: now {_folder}, {_list.Count} items");
		if (_list.Count > 0)
		{
			Select(_list[0]);
			AssetSelected?.Invoke(_list[0]);
		}
	}

	private void UpdateCrumbs()
	{
		_crumbs.Children.Clear();
		void Seg(string text, string? key, bool last)
		{
			TextBlock t = new TextBlock { Text = text, FontSize = 12, VerticalAlignment = VerticalAlignment.Center, Foreground = U.B(last ? U.Rgb(0xE6, 0xE6, 0xE6) : U.Text), FontWeight = last ? FontWeights.SemiBold : FontWeights.Normal };
			if (key != null && !last)
			{
				t.Cursor = Cursors.Hand;
				t.MouseLeftButtonUp += (_, e) => { OpenFolder(key); e.Handled = true; };
			}
			_crumbs.Children.Add(t);
			if (!last)
			{
				_crumbs.Children.Add(new TextBlock { Text = "›", FontSize = 13, Margin = new Thickness(6, -1, 6, 0), VerticalAlignment = VerticalAlignment.Center, Foreground = U.B(U.TextDim) });
			}
		}
		if (_search.Text.Trim().Length > 0)
		{
			Seg("Search:", null, false);
			Seg("All", null, true);
			return;
		}
		if (_folder.StartsWith("fav:", StringComparison.Ordinal))
		{
			Seg("Favorites", null, false);
			Seg(_folder == FavPresets ? "All Presets" : _folder == FavCollision ? "All Collision Props" : "All Art Groups", null, true);
			return;
		}
		string[] parts = _folder.Split('/');
		for (int i = 0; i < parts.Length; i++)
		{
			Seg(parts[i], string.Join("/", parts.Take(i + 1)), i == parts.Length - 1);
		}
	}

	// ------------------------------------------------------------------ icon grid

	/// <summary>Three-face cube (Unity prefab = blue, model = grey-blue, GameObject = outline).</summary>
	private static FrameworkElement CubeIcon(double size, Color top, Color left, Color right, bool outline = false)
	{
		Canvas c = new Canvas { Width = 16, Height = 16 };
		Path F(string d, Color col)
		{
			Path p = new Path { Data = Geometry.Parse(d), SnapsToDevicePixels = true };
			if (outline)
			{
				p.Stroke = U.B(col);
				p.StrokeThickness = 0.9;
				p.StrokeLineJoin = PenLineJoin.Round;
			}
			else
			{
				p.Fill = U.B(col);
			}
			return p;
		}
		c.Children.Add(F("M8,1.5 L14.5,4.75 L8,8 L1.5,4.75 Z", top));
		c.Children.Add(F("M1.5,4.75 L8,8 L8,14.75 L1.5,11.5 Z", left));
		c.Children.Add(F("M14.5,4.75 L8,8 L8,14.75 L14.5,11.5 Z", right));
		return new Viewbox { Width = size, Height = size, Child = c, Stretch = Stretch.Uniform };
	}

	internal static FrameworkElement KindIcon(AssetKind k, double size)
	{
		switch (k)
		{
			case AssetKind.Prefab:
				return CubeIcon(size, U.Rgb(0x8C, 0xC4, 0xF5), U.Rgb(0x4A, 0x9B, 0xE8), U.Rgb(0x2F, 0x78, 0xC4));
			case AssetKind.Model:
				return CubeIcon(size, U.Rgb(0xC9, 0xD3, 0xDD), U.Rgb(0x93, 0xA3, 0xB3), U.Rgb(0x6F, 0x80, 0x92));
			case AssetKind.Empty:
				return CubeIcon(size, U.Rgb(0xC8, 0xC8, 0xC8), U.Rgb(0xC8, 0xC8, 0xC8), U.Rgb(0xC8, 0xC8, 0xC8), outline: true);
			case AssetKind.Prop:
				return CubeIcon(size, U.Rgb(0xE0, 0xE0, 0xE0), U.Rgb(0xB4, 0xB4, 0xB4), U.Rgb(0x8E, 0x8E, 0x8E));
			case AssetKind.Folder:
				return U.Glyph("\uE8B7", size * 0.82, U.Rgb(0xC2, 0xC2, 0xC2));
			case AssetKind.LevelPrefab:
			case AssetKind.GroupPrefab:
				return CubeIcon(size, U.Rgb(0x8C, 0xC4, 0xF5), U.Rgb(0x4A, 0x9B, 0xE8), U.Rgb(0x2F, 0x78, 0xC4));
			case AssetKind.Material:
				return MaterialBall(U.Rgb(0xB0, 0xB0, 0xB0), size);
			case AssetKind.Scene:
				return U.Glyph("\uE81E", size * 0.82, U.Rgb(0xD8, 0xD8, 0xD8));
			case AssetKind.Texture:
				return U.Glyph("\uEB9F", size * 0.82, U.Rgb(0xB8, 0xD0, 0xE8));
			case AssetKind.Mesh:
				return CubeIcon(size, U.Rgb(0xC9, 0xD3, 0xDD), U.Rgb(0x93, 0xA3, 0xB3), U.Rgb(0x6F, 0x80, 0x92));
			case AssetKind.Text:
			case AssetKind.File:
				return U.Glyph("\uE8A5", size * 0.82, U.Rgb(0xC8, 0xC8, 0xC8));
			case AssetKind.NavBlocker:
				return U.Glyph("", size * 0.82, U.Rgb(0xE8, 0xA0, 0x40));
			default:
				return U.Glyph("", size * 0.82, U.Rgb(0x8F, 0xC8, 0x8F));
		}
	}

	private bool ListMode => _size.Value <= _size.Minimum + 0.001;

	private double TileIcon => 32 + (_size.Value - _size.Minimum) / (_size.Maximum - _size.Minimum) * 64;   // 32 .. 96 px

	private double TileWidth => Math.Max(64, TileIcon + 22);

	private void BuildGrid()
	{
		_grid.ItemsSource = _rows;
		_grid.Background = U.B(U.Panel);
		_grid.BorderThickness = new Thickness(0);
		_grid.Padding = new Thickness(6, 4, 0, 4);
		_grid.Focusable = true;
		_grid.FocusVisualStyle = null;
		_grid.HorizontalContentAlignment = HorizontalAlignment.Stretch;
		VirtualizingPanel.SetIsVirtualizing(_grid, true);
		VirtualizingPanel.SetVirtualizationMode(_grid, VirtualizationMode.Recycling);
		VirtualizingPanel.SetScrollUnit(_grid, ScrollUnit.Pixel);
		ScrollViewer.SetHorizontalScrollBarVisibility(_grid, ScrollBarVisibility.Disabled);
		// rows are plain containers: the tiles show selection themselves
		_grid.ItemContainerStyle = (Style)XamlReader.Parse(@"<Style TargetType='ListBoxItem' xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml'>
  <Setter Property='Focusable' Value='False'/>
  <Setter Property='FocusVisualStyle' Value='{x:Null}'/>
  <Setter Property='Template'><Setter.Value><ControlTemplate TargetType='ListBoxItem'><ContentPresenter/></ControlTemplate></Setter.Value></Setter>
</Style>");
		_grid.ItemTemplate = new DataTemplate(typeof(AssetRow)) { VisualTree = new FrameworkElementFactory(typeof(AssetRowView)) };
		AssetRowView.Owner = this;
		_grid.SizeChanged += (_, _) => Relayout(false);
		SetUpGridInput();
		_grid.PreviewMouseWheel += (_, e) =>
		{
			if (Keyboard.Modifiers == ModifierKeys.Control)
			{
				_size.Value = Math.Clamp(_size.Value + (e.Delta > 0 ? 0.1 : -0.1), _size.Minimum, _size.Maximum);   // Unity: Ctrl + wheel sizes the icons
				e.Handled = true;
			}
		};
	}

	private AssetEntry? EntryAt(DependencyObject? d)
	{
		while (d != null && d != _grid)
		{
			if (d is FrameworkElement fe && fe.Tag is AssetEntry a)
			{
				return a;
			}
			d = d is Visual ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d);
		}
		return null;
	}

	private void Select(AssetEntry? a)
	{
		foreach (AssetEntry o in _multi)
		{
			o.IsSelected = false;
		}
		_multi.Clear();
		_selected = a;
		if (a != null)
		{
			_multi.Add(a);
			a.IsSelected = true;
			int i = _list.IndexOf(a);
			if (i >= 0 && _cols > 0 && i / _cols < _rows.Count)
			{
				_grid.ScrollIntoView(_rows[i / _cols]);
			}
		}
		UpdateStatus();
	}

	private void UpdateStatus()
	{
		AssetEntry? a = _selected;
		_statusIcon.Content = a != null && _multi.Count == 1 ? IconFor(a, 14) : null;
		_status.Text = a == null ? $"{_list.Count} item{(_list.Count == 1 ? "" : "s")}"
			: _multi.Count > 1 ? $"{_multi.Count} selected"
			: $"{a.Folder}/{a.Name}" + (a.Detail.Length > 0 ? "    " + a.Detail : "");
	}

	/// <summary>Builds one tile (grid mode) or one line (list mode) for an entry.</summary>
	internal FrameworkElement MakeTile(AssetEntry a)
	{
		Border nameBg = new Border { CornerRadius = new CornerRadius(3), Padding = new Thickness(3, 0, 3, 1), SnapsToDevicePixels = true };
		TextBlock name = new TextBlock { Text = a.Name, FontSize = 11.5, Foreground = U.B(U.Text), TextTrimming = TextTrimming.CharacterEllipsis };
		bool renaming = _renameId == a.Id;
		if (renaming)
		{
			nameBg.Child = RenameBox(a);
		}
		else
		{
			nameBg.Child = name;
		}
		FrameworkElement root;
		Border iconBg;
		if (ListMode)
		{
			iconBg = new Border { Child = IconFor(a, 15), Margin = new Thickness(2, 0, 5, 0), VerticalAlignment = VerticalAlignment.Center };
			DockPanel row = new DockPanel { Height = 20, Background = Brushes.Transparent };
			DockPanel.SetDock(iconBg, Dock.Left);
			row.Children.Add(iconBg);
			TextBlock det = new TextBlock { Text = a.Detail, FontSize = 10.5, Foreground = U.B(U.Rgb(0x80, 0x80, 0x80)), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 8, 0) };
			DockPanel.SetDock(det, Dock.Right);
			row.Children.Add(det);
			nameBg.HorizontalAlignment = HorizontalAlignment.Left;
			nameBg.VerticalAlignment = VerticalAlignment.Center;
			row.Children.Add(nameBg);
			root = row;
		}
		else
		{
			double s = TileIcon;
			iconBg = new Border { Child = IconFor(a, s * 0.86), Width = s, Height = s, CornerRadius = new CornerRadius(3), HorizontalAlignment = HorizontalAlignment.Center };
			name.TextAlignment = TextAlignment.Center;
			name.TextWrapping = TextWrapping.Wrap;
			name.MaxHeight = 30;
			if (renaming)
			{
				nameBg.MinWidth = TileWidth - 6;
			}
			nameBg.HorizontalAlignment = HorizontalAlignment.Center;
			nameBg.Margin = new Thickness(0, 3, 0, 0);
			StackPanel tile = new StackPanel { Width = TileWidth, Margin = new Thickness(0, 2, 6, 8), Background = Brushes.Transparent };
			tile.Children.Add(iconBg);
			tile.Children.Add(nameBg);
			root = tile;
		}
		root.Tag = a;
		root.ToolTip = a.Name + (a.Detail.Length > 0 ? "\n" + a.Detail : "");
		void Paint()
		{
			nameBg.Background = a.IsSelected ? U.B(U.Selection) : Brushes.Transparent;
			name.Foreground = U.B(a.IsSelected ? Colors.White : U.Text);
			iconBg.Background = a.IsSelected && !ListMode ? U.B(Color.FromArgb(0x60, 0x2C, 0x5D, 0x87)) : Brushes.Transparent;
			iconBg.Opacity = a.Pending ? 0.45 : 1;
		}
		Paint();
		double iconSize = ListMode ? 15 : TileIcon * 0.86;
		PropertyChangedEventHandler h = (_, e) =>
		{
			if (e.PropertyName == nameof(AssetEntry.Thumb))
			{
				iconBg.Child = IconFor(a, iconSize);
			}
			Paint();
		};
		root.Loaded += (_, _) =>
		{
			a.PropertyChanged -= h;
			a.PropertyChanged += h;
			Paint();
			AskThumb(a);
		};
		root.Unloaded += (_, _) => a.PropertyChanged -= h;
		return root;
	}

	/// <summary>The rendered preview when there is one, else the kind icon.</summary>
	internal static FrameworkElement IconFor(AssetEntry a, double size)
	{
		if (a.Thumb != null)
		{
			return new Image { Source = a.Thumb, Width = size, Height = size, Stretch = Stretch.Uniform, SnapsToDevicePixels = true };
		}
		if (a.Kind == AssetKind.Material && a.Swatch is Color sw)
		{
			return MaterialBall(sw, size);
		}
		return KindIcon(a.Kind, size);
	}

	private static void AskThumb(AssetEntry a)
	{
		if (a.File != null && a.Kind is AssetKind.Texture or AssetKind.Material)
		{
			AskFileThumb(a);
			return;
		}
		if (a.Pending)
		{
			return;
		}
		string? art = a.PreviewArt;
		if (art == null || a.Thumb != null || a.ThumbAsked)
		{
			return;
		}
		a.ThumbAsked = true;
		ImageSource? now = AssetPreview.Request(art, img =>
		{
			if (img != null)
			{
				a.Thumb = img;
			}
		});
		if (now != null)
		{
			a.Thumb = now;
		}
	}

	private void Relayout(bool force)
	{
		double w = _grid.ActualWidth - 30;
		int cols = ListMode ? 1 : Math.Max(1, (int)(w / (TileWidth + 6)));
		if (!force && cols == _cols && _rows.Count > 0)
		{
			return;
		}
		_cols = cols;
		List<AssetRow> rows = new List<AssetRow>((_list.Count + cols - 1) / cols);
		for (int i = 0; i < _list.Count; i += cols)
		{
			AssetRow r = new AssetRow();
			r.Items.AddRange(_list.Skip(i).Take(cols));
			rows.Add(r);
		}
		_rows.ReplaceAll(rows);
	}

	// ------------------------------------------------------------------ bottom bar

	private Border BuildBottomBar()
	{
		DockPanel d = new DockPanel { Height = 20, LastChildFill = true };
		_size.Minimum = 0;
		_size.Maximum = 1;
		_size.Value = 0.5;
		// Unity's small size slider: thin dark track, light round thumb
		_size.Template = (ControlTemplate)XamlReader.Parse(@"<ControlTemplate TargetType='Slider' xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml'>
  <Grid Background='Transparent'>
    <Border Height='3' CornerRadius='1.5' Background='#232323' VerticalAlignment='Center' Margin='5,0'/>
    <Track x:Name='PART_Track'>
      <Track.DecreaseRepeatButton><RepeatButton Command='Slider.DecreaseLarge' Opacity='0' Focusable='False'/></Track.DecreaseRepeatButton>
      <Track.IncreaseRepeatButton><RepeatButton Command='Slider.IncreaseLarge' Opacity='0' Focusable='False'/></Track.IncreaseRepeatButton>
      <Track.Thumb>
        <Thumb Width='10' Height='10'>
          <Thumb.Template><ControlTemplate TargetType='Thumb'><Ellipse x:Name='E' Fill='#9A9A9A'/><ControlTemplate.Triggers><Trigger Property='IsMouseOver' Value='True'><Setter TargetName='E' Property='Fill' Value='#C8C8C8'/></Trigger></ControlTemplate.Triggers></ControlTemplate></Thumb.Template>
        </Thumb>
      </Track.Thumb>
    </Track>
  </Grid>
</ControlTemplate>");
		_size.Width = 72;
		_size.Margin = new Thickness(6, 0, 8, 0);
		_size.VerticalAlignment = VerticalAlignment.Center;
		_size.Focusable = false;
		_size.ToolTip = "Icon size (far left = list)";
		_size.ValueChanged += (_, _) => Relayout(true);
		DockPanel.SetDock(_size, Dock.Right);
		d.Children.Add(_size);
		_statusIcon.Margin = new Thickness(6, 0, 5, 0);
		_statusIcon.VerticalAlignment = VerticalAlignment.Center;
		DockPanel.SetDock(_statusIcon, Dock.Left);
		d.Children.Add(_statusIcon);
		_status.FontSize = 11.5;
		_status.Foreground = U.B(U.TextDim);
		_status.VerticalAlignment = VerticalAlignment.Center;
		_status.TextTrimming = TextTrimming.CharacterEllipsis;
		d.Children.Add(_status);
		return new Border { Background = U.B(U.PanelBar), BorderBrush = U.B(U.Line), BorderThickness = new Thickness(0, 1, 0, 0), Child = d };
	}

	// ------------------------------------------------------------------ data

	/// <summary>Builds the lists in the background (the art group list has thousands of entries).</summary>
	public void Populate()
	{
		ReloadProject();
		_presets = new List<AssetEntry>
		{
			new AssetEntry { Id = "preset:empty", Name = "Empty (position marker)", Detail = "no art, ProcessType None", Kind = AssetKind.Empty, Folder = DirPresets },
			new AssetEntry { Id = "preset:simple", Name = "Simple Object (prop)", Detail = "SimpleObject, barrel-wood-hvk", Kind = AssetKind.Prop, Folder = DirPresets },
			new AssetEntry { Id = "preset:navblocker", Name = "Nav Blocker", Detail = "ProcessNavBlocker", Kind = AssetKind.NavBlocker, Folder = DirPresets },
			new AssetEntry { Id = "preset:ssprocess", Name = "SS Process", Detail = "script process", Kind = AssetKind.Script, Folder = DirPresets }
		};
		Task.Run(() =>
		{
			List<AssetEntry> coll = CollisionCatalog.Actors.Where(a => !a.GlassOnly).OrderBy(a => a.Category).ThenBy(a => a.Name).Select(a => new AssetEntry
			{
				Id = "art:" + a.Name,
				Name = a.Name,
				Category = a.Category,
				Folder = DirCollision + "/" + a.Category,
				Detail = $"{a.Category}  {a.SizeX:0.#}x{a.SizeY:0.#}x{a.SizeZ:0.#} m  collision {a.Collision}",
				Kind = AssetKind.Prefab
			}).ToList();
			List<string> cats = coll.Select(c => c.Category).Distinct().OrderBy(c => c).ToList();
			List<AssetEntry> all;
			try
			{
				HashSet<string> withCol = new HashSet<string>(coll.Select(c => c.Name), StringComparer.OrdinalIgnoreCase);
				all = LookDictionaries.GetAllKnownArtGroups().Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(n => n, StringComparer.OrdinalIgnoreCase).Select(n => new AssetEntry
				{
					Id = "art:" + n,
					Name = n,
					Folder = DirArt,
					Detail = withCol.Contains(n) ? "collision" : "",
					Kind = withCol.Contains(n) ? AssetKind.Prefab : AssetKind.Model
				}).ToList();
			}
			catch (Exception ex)
			{
				Log.Warn("Project panel: art group list unavailable: " + ex.Message);
				all = new List<AssetEntry>();
			}
			Dispatcher.BeginInvoke((Action)delegate
			{
				_collision = coll;
				_allArt = all;
				if (_collisionNode != null)
				{
					foreach (string c in cats)
					{
						Node(_collisionNode, DirCollision + "/" + c, FolderIcon(), c, 2);
					}
				}
				Refilter();
			});
		});
		Refilter();
	}

	private void Refilter()
	{
		IEnumerable<AssetEntry> src = _folder switch
		{
			DirAssets => FolderContent(""),
			DirScenes => _scenes,
			DirPresets or FavPresets => _presets,
			DirCollision or FavCollision => _collision,
			DirArt or FavArt => _allArt,
			_ when _folder.StartsWith(DirCollision + "/", StringComparison.Ordinal) => _collision.Where(c => c.Folder == _folder),
			_ => FolderContent(UserRel(_folder) ?? "")
		};
		string q = _search.Text.Trim();
		if (q.Length > 0)
		{
			// Unity searches the whole project
			src = _dirs.Concat(_files).Concat(_scenes).Concat(_presets).Concat(_collision).Concat(_allArt.Where(a => a.Kind == AssetKind.Model)).Where(a => a.Name.Contains(q, StringComparison.OrdinalIgnoreCase));
		}
		src = _typeFilter switch
		{
			"preset" => src.Where(a => a.Id.StartsWith("preset:", StringComparison.Ordinal)),
			"saved" => src.Where(a => a.Kind is AssetKind.LevelPrefab or AssetKind.GroupPrefab),
			"material" => src.Where(a => a.Kind == AssetKind.Material),
			"scene" => src.Where(a => a.Kind == AssetKind.Scene),
			"texture" => src.Where(a => a.Kind == AssetKind.Texture),
			"mesh" => src.Where(a => a.Kind == AssetKind.Mesh),
			"prefab" => src.Where(a => a.Kind == AssetKind.Prefab),
			"model" => src.Where(a => a.Kind == AssetKind.Model),
			_ => src
		};
		List<AssetEntry> list = src.ToList();
		_list = list;
		AssetPreview.CancelPending();
		foreach (AssetEntry e in list.Where(e => e.Thumb == null))
		{
			e.ThumbAsked = false;   // a cancelled request is asked again when its tile shows
		}
		UpdateCrumbs();
		Relayout(true);
		List<AssetEntry> keep = _multi.Where(list.Contains).ToList();
		if (keep.Count != _multi.Count || _selected == null)
		{
			Select(keep.Count > 0 ? keep[0] : null);
		}
		else
		{
			UpdateStatus();
		}
	}
}

/// <summary>Row of the virtualized icon grid: one tile per entry (ProjectPanel.MakeTile).</summary>
public sealed class AssetRowView : StackPanel
{
	internal static ProjectPanel? Owner;

	public AssetRowView()
	{
		Orientation = Orientation.Horizontal;
		DataContextChanged += (_, _) => Fill();
	}

	private void Fill()
	{
		Children.Clear();
		if (DataContext is AssetRow r && Owner != null)
		{
			foreach (AssetEntry a in r.Items)
			{
				Children.Add(Owner.MakeTile(a));
			}
		}
	}
}
