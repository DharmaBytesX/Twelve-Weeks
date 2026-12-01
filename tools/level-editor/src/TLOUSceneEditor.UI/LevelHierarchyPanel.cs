using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using TLOUSceneEditor.Core;
using TLOUSceneEditor.Editing;
using TLOUSceneEditor.Viewport;

namespace TLOUSceneEditor.UI;

/// <summary>
/// Unity-style hierarchy of everything an imported package brought in: one node per level (package), children per object kind
/// (geometry instances grouped by mesh, spawners, nav meshes, regions, climbable edges). Built in code and nodes are created
/// lazily on expand so a 3000-prop level stays responsive. Clicking a node selects the object in the viewport / documents
/// (double click frames it); picking geometry in the viewport selects its node here. A small inspector shows transform + source.
/// </summary>
public sealed class LevelHierarchyPanel : GroupBox
{
	private sealed class LevelData
	{
		public string Source = "";

		public HashSet<string> Files = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

		public List<Spawner> Spawners = new List<Spawner>();

		public List<NavMeshInfo> NavMeshes = new List<NavMeshInfo>();

		public List<TLOUSceneEditor.Core.RegionInfo> Regions = new List<TLOUSceneEditor.Core.RegionInfo>();

		public int ClimbEdges;

		public TreeViewItem? Node;

		public TreeViewItem? GeometryNode;

		public Dictionary<string, TreeViewItem> GroupNodes = new Dictionary<string, TreeViewItem>();

		public Dictionary<MapItem, TreeViewItem> ItemNodes = new Dictionary<MapItem, TreeViewItem>();
	}

	private sealed class PlaceholderTag
	{
	}

	private readonly TreeView _tree = new TreeView();

	private readonly TextBlock _inspector = new TextBlock();

	private readonly TextBlock _summary = new TextBlock();

	private readonly TextBox _search = new TextBox();

	private readonly Dictionary<string, LevelData> _levels = new Dictionary<string, LevelData>(StringComparer.OrdinalIgnoreCase);

	private ViewportHost? _viewport;

	private EditorDocument? _document;

	private NavMeshDocument? _navDoc;

	private RegionDocument? _regionDoc;

	private FeatureDocument? _featureDoc;

	private bool _syncing;

	public LevelHierarchyPanel()
	{
		Header = "LEVEL HIERARCHY";
		Margin = new Thickness(0, 6, 0, 0);
		Brush text = (TryFindResource("Brush.TextSecondary") as Brush) ?? Brushes.Gainsboro;
		StackPanel root = new StackPanel();
		_summary.Foreground = text;
		_summary.FontSize = 10.5;
		_summary.Margin = new Thickness(0, 0, 0, 4);
		_summary.Text = "Import a package to populate the hierarchy.";
		_search.ToolTip = "Filter geometry by name";
		_search.Margin = new Thickness(0, 0, 0, 4);
		_search.TextChanged += (_, _) => RebuildAllGeometry();
		_tree.Background = Brushes.Transparent;
		_tree.BorderThickness = new Thickness(0);
		_tree.Foreground = text;
		_tree.MaxHeight = 280;
		_tree.MinHeight = 80;
		ScrollViewer.SetVerticalScrollBarVisibility(_tree, ScrollBarVisibility.Auto);
		VirtualizingStackPanel.SetIsVirtualizing(_tree, true);
		_tree.SelectedItemChanged += Tree_SelectedItemChanged;
		_tree.MouseDoubleClick += Tree_MouseDoubleClick;
		_inspector.Foreground = text;
		_inspector.FontFamily = new FontFamily("Consolas");
		_inspector.FontSize = 10.5;
		_inspector.TextWrapping = TextWrapping.Wrap;
		_inspector.Margin = new Thickness(0, 6, 0, 0);
		root.Children.Add(_summary);
		root.Children.Add(_search);
		root.Children.Add(_tree);
		root.Children.Add(_inspector);
		Content = root;
	}

	public void Attach(ViewportHost? viewport, EditorDocument document, NavMeshDocument navDoc, RegionDocument regionDoc, FeatureDocument featureDoc)
	{
		_viewport = viewport;
		_document = document;
		_navDoc = navDoc;
		_regionDoc = regionDoc;
		_featureDoc = featureDoc;
		if (viewport != null)
		{
			viewport.MapSelectionChanged += OnViewportMapSelection;
			viewport.MapItemsCleared += Clear;
			viewport.MapGeometryCompleted += RebuildAllGeometry;
		}
		document.SelectionChanged += OnDocumentSelection;
	}

	/// <summary>Registers (or extends) a level node for a package that was just imported. Counts only; children appear when expanded.</summary>
	public void AddImportedLevel(string source, IEnumerable<Spawner>? spawners, IEnumerable<NavMeshInfo>? navMeshes, IEnumerable<TLOUSceneEditor.Core.RegionInfo>? regions, int climbEdges)
	{
		LevelData level = GetOrCreateLevel(LevelKey(source));
		level.Files.Add(System.IO.Path.GetFileName(source));
		if (spawners != null)
		{
			level.Spawners.AddRange(spawners);
		}
		if (navMeshes != null)
		{
			level.NavMeshes = navMeshes.ToList();
		}
		if (regions != null)
		{
			level.Regions = regions.ToList();
		}
		if (climbEdges > 0)
		{
			level.ClimbEdges = climbEdges;
		}
		RefreshLevel(level);
	}

	public void Clear()
	{
		_levels.Clear();
		_tree.Items.Clear();
		_inspector.Text = "";
		UpdateSummary();
	}

	/// <summary>Groups paired packages (pat-jackson-suburbs.pak, to1-pvp-jackson-suburbs-ingame.pak) under one level node.</summary>
	public static string LevelKey(string source)
	{
		string name = System.IO.Path.GetFileNameWithoutExtension(source);
		name = System.Text.RegularExpressions.Regex.Replace(name, "^(to1-pvp-|to1-|pat-|pvp-)", "", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
		name = System.Text.RegularExpressions.Regex.Replace(name, "-(ingame|mid|low|high)$", "", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
		return name.Length > 0 ? name : source;
	}

	private LevelData GetOrCreateLevel(string source)
	{
		if (!_levels.TryGetValue(source, out LevelData? level))
		{
			level = new LevelData { Source = source };
			_levels[source] = level;
			level.Node = new TreeViewItem { Tag = level, IsExpanded = true };
			_tree.Items.Add(level.Node);
		}
		return level;
	}

	private void UpdateSummary()
	{
		int geo = _viewport?.MapItems.Count ?? 0;
		int spawners = _levels.Values.Sum((LevelData l) => l.Spawners.Count);
		_summary.Text = _levels.Count == 0 ? "Import a package to populate the hierarchy." : $"{_levels.Count} level(s)  ·  {geo} geometry  ·  {spawners} spawners  ·  click = select, double click = focus";
	}

	private IEnumerable<MapItem> GeometryOf(LevelData level)
	{
		string filter = _search.Text.Trim();
		IEnumerable<MapItem> items = (_viewport?.MapItems ?? Array.Empty<MapItem>()).Where((MapItem m) => string.Equals(LevelKey(m.Source), level.Source, StringComparison.OrdinalIgnoreCase));
		if (filter.Length > 0)
		{
			items = items.Where((MapItem m) => m.Name.Contains(filter, StringComparison.OrdinalIgnoreCase));
		}
		return items;
	}

	private static TreeViewItem Lazy(string header, object? tag)
	{
		TreeViewItem item = new TreeViewItem { Header = header, Tag = tag };
		item.Items.Add(new TreeViewItem { Tag = new PlaceholderTag(), Header = "…" });
		return item;
	}

	private void RebuildAllGeometry()
	{
		foreach (LevelData level in _levels.Values)
		{
			RefreshLevel(level);
		}
		UpdateSummary();
	}

	/// <summary>(Re)builds the category nodes of a level; geometry / spawner children are filled lazily on expand.</summary>
	private void RefreshLevel(LevelData level)
	{
		if (level.Node == null)
		{
			return;
		}
		bool wasExpanded = level.Node.IsExpanded;
		level.Node.Items.Clear();
		level.GroupNodes.Clear();
		level.ItemNodes.Clear();
		List<MapItem> geometry = GeometryOf(level).ToList();
		level.Node.Header = $"{level.Source}   [{string.Join(", ", level.Files)}]";
		level.GeometryNode = null;
		if (geometry.Count > 0)
		{
			level.GeometryNode = Lazy($"Geometry ({geometry.Count})", new KeyValuePair<LevelData, string>(level, "geometry"));
			level.GeometryNode.Expanded += Node_Expanded;
			level.Node.Items.Add(level.GeometryNode);
		}
		AddCategory(level, "spawners", $"Spawners ({level.Spawners.Count})", level.Spawners.Count);
		AddCategory(level, "nav", $"Nav meshes ({level.NavMeshes.Count})", level.NavMeshes.Count);
		AddCategory(level, "regions", $"Regions ({level.Regions.Count})", level.Regions.Count);
		AddCategory(level, "climb", $"Climbable edges ({level.ClimbEdges})", level.ClimbEdges);
		level.Node.IsExpanded = wasExpanded || level.Node.Items.Count > 0;
		UpdateSummary();
	}

	private void AddCategory(LevelData level, string kind, string header, int count)
	{
		if (count == 0)
		{
			return;
		}
		TreeViewItem node = Lazy(header, new KeyValuePair<LevelData, string>(level, kind));
		node.Expanded += Node_Expanded;
		level.Node!.Items.Add(node);
	}

	private void Node_Expanded(object sender, RoutedEventArgs e)
	{
		if (sender is not TreeViewItem node || e.Source != node)
		{
			return;
		}
		if (node.Items.Count == 1 && node.Items[0] is TreeViewItem { Tag: PlaceholderTag })
		{
			PopulateNode(node);
		}
	}

	private void PopulateNode(TreeViewItem node)
	{
		node.Items.Clear();
		if (node.Tag is KeyValuePair<LevelData, string> category)
		{
			LevelData level = category.Key;
			switch (category.Value)
			{
			case "geometry":
				foreach (IGrouping<string, MapItem> group in GeometryOf(level).GroupBy((MapItem m) => m.BaseName).OrderBy((IGrouping<string, MapItem> g) => g.Key, StringComparer.OrdinalIgnoreCase))
				{
					List<MapItem> members = group.ToList();
					if (members.Count == 1)
					{
						node.Items.Add(MakeMapNode(level, members[0], members[0].Name));
					}
					else
					{
						TreeViewItem groupNode = Lazy($"{group.Key} ({members.Count})", members);
						groupNode.Expanded += Node_Expanded;
						level.GroupNodes[group.Key] = groupNode;
						node.Items.Add(groupNode);
					}
				}
				break;
			case "spawners":
				foreach (Spawner spawner in level.Spawners.Where((Spawner s) => _document?.Spawners.Contains(s) ?? true))
				{
					node.Items.Add(new TreeViewItem { Header = spawner.SpawnerName, Tag = spawner });
				}
				break;
			case "nav":
				foreach (NavMeshInfo nav in level.NavMeshes)
				{
					node.Items.Add(new TreeViewItem { Header = nav.Name, Tag = nav });
				}
				break;
			case "regions":
				foreach (TLOUSceneEditor.Core.RegionInfo region in level.Regions)
				{
					node.Items.Add(new TreeViewItem { Header = region.Name, Tag = region });
				}
				break;
			case "climb":
				for (int i = 0; i < level.ClimbEdges; i++)
				{
					node.Items.Add(new TreeViewItem { Header = "edge " + i, Tag = i });
				}
				break;
			}
		}
		else if (node.Tag is List<MapItem> members2)
		{
			LevelData? level2 = _levels.Values.FirstOrDefault((LevelData l) => members2.Count > 0 && string.Equals(l.Source, LevelKey(members2[0].Source), StringComparison.OrdinalIgnoreCase));
			foreach (MapItem item in members2)
			{
				node.Items.Add(MakeMapNode(level2, item, item.Name));
			}
		}
	}

	private TreeViewItem MakeMapNode(LevelData? level, MapItem item, string header)
	{
		TreeViewItem node = new TreeViewItem { Header = header, Tag = item };
		if (level != null)
		{
			level.ItemNodes[item] = node;
		}
		return node;
	}

	private void Tree_SelectedItemChanged(object sender, RoutedPropertyChangedEventArgs<object> e)
	{
		if (_syncing || e.NewValue is not TreeViewItem item)
		{
			return;
		}
		_syncing = true;
		try
		{
			object? tag = item.Tag;
			Log.Phase("hierarchy: select " + (item.Header?.ToString() ?? "?"));
			switch (tag)
			{
			case MapItem map:
				_viewport?.SelectMapItem(map);
				ShowMapInspector(map);
				break;
			case Spawner spawner:
				_viewport?.SelectMapItem(null);
				_document?.Select(spawner);
				_inspector.Text = $"{spawner.SpawnerName}\n{spawner.ProcessType}\npos {Fmt(spawner.Position)}\n(edit in the PROPERTIES panel)";
				break;
			case NavMeshInfo nav:
				_viewport?.SelectMapItem(null);
				_navDoc?.Select(nav);
				_inspector.Text = $"{nav.Name}\nnav mesh, {nav.Polys.Count} polys\nat {Fmt(nav.WorldPosition)}";
				break;
			case TLOUSceneEditor.Core.RegionInfo region:
				_viewport?.SelectMapItem(null);
				_regionDoc?.Select(region);
				_inspector.Text = $"{region.Name}\nregion, {region.Tags.Count} tag(s)";
				break;
			case int edge:
				_viewport?.SelectMapItem(null);
				_featureDoc?.Select(edge);
				_inspector.Text = "climbable edge " + edge;
				break;
			case LevelData level:
				_inspector.Text = $"{level.Source}\nspawners {level.Spawners.Count}, nav {level.NavMeshes.Count}, regions {level.Regions.Count}, climb edges {level.ClimbEdges}\ngeometry {GeometryOf(level).Count()}";
				break;
			}
		}
		finally
		{
			_syncing = false;
		}
	}

	private void Tree_MouseDoubleClick(object sender, MouseButtonEventArgs e)
	{
		if (_tree.SelectedItem is not TreeViewItem { Tag: var tag })
		{
			return;
		}
		switch (tag)
		{
		case MapItem map:
			_viewport?.FrameMapItem(map);
			break;
		case Spawner:
			_viewport?.FrameSelected();
			break;
		case NavMeshInfo nav:
			_viewport?.FrameNavMesh(nav);
			break;
		case TLOUSceneEditor.Core.RegionInfo region:
			_viewport?.FrameRegion(region);
			break;
		}
		e.Handled = true;
	}

	private void OnDocumentSelection(Spawner? primary)
	{
		if (_syncing || primary == null)
		{
			return;
		}
		// a spawner was picked elsewhere: drop a stale geometry highlight in the tree
		if (_tree.SelectedItem is TreeViewItem { Tag: MapItem } selected)
		{
			_syncing = true;
			try
			{
				selected.IsSelected = false;
			}
			finally
			{
				_syncing = false;
			}
		}
	}

	private void OnViewportMapSelection(MapItem? item)
	{
		if (_syncing)
		{
			return;
		}
		_syncing = true;
		try
		{
			if (item == null)
			{
				if (_tree.SelectedItem is TreeViewItem selected)
				{
					selected.IsSelected = false;
				}
				_inspector.Text = "";
				return;
			}
			ShowMapInspector(item);
			LevelData? level = _levels.Values.FirstOrDefault((LevelData l) => string.Equals(l.Source, LevelKey(item.Source), StringComparison.OrdinalIgnoreCase));
			if (level?.GeometryNode == null || level.Node == null)
			{
				return;
			}
			level.Node.IsExpanded = true;
			level.GeometryNode.IsExpanded = true;
			if (level.GeometryNode.Items.Count == 1 && level.GeometryNode.Items[0] is TreeViewItem { Tag: PlaceholderTag })
			{
				PopulateNode(level.GeometryNode);
			}
			if (!level.ItemNodes.TryGetValue(item, out TreeViewItem? node) && level.GroupNodes.TryGetValue(item.BaseName, out TreeViewItem? groupNode))
			{
				groupNode.IsExpanded = true;
				if (groupNode.Items.Count == 1 && groupNode.Items[0] is TreeViewItem { Tag: PlaceholderTag })
				{
					PopulateNode(groupNode);
				}
				level.ItemNodes.TryGetValue(item, out node);
			}
			if (node != null)
			{
				node.IsSelected = true;
				node.BringIntoView();
			}
		}
		finally
		{
			_syncing = false;
		}
	}

	private void ShowMapInspector(MapItem item)
	{
		Matrix4x4 m = item.Transform;
		Vector3 scale = new Vector3(new Vector3(m.M11, m.M12, m.M13).Length(), new Vector3(m.M21, m.M22, m.M23).Length(), new Vector3(m.M31, m.M32, m.M33).Length());
		Vector3 euler = Vector3.Zero;
		if (Matrix4x4.Decompose(m, out _, out Quaternion q, out _))
		{
			euler = ToEulerDegrees(q);
		}
		StringBuilder sb = new StringBuilder();
		sb.AppendLine(item.Name);
		sb.AppendLine("source   " + item.Source);
		sb.AppendLine("position " + Fmt(item.Position));
		sb.AppendLine("rotation " + Fmt(euler) + " deg");
		sb.AppendLine("scale    " + Fmt(scale));
		sb.AppendLine("bounds   " + Fmt(item.Size));
		sb.AppendLine($"tris {item.Triangles}  verts {item.Vertices}  parts {item.Meshes.Count}");
		sb.Append("(imported level geometry: display / pick only)");
		_inspector.Text = sb.ToString();
	}

	private static Vector3 ToEulerDegrees(Quaternion q)
	{
		float sinr = 2f * (q.W * q.X + q.Y * q.Z);
		float cosr = 1f - 2f * (q.X * q.X + q.Y * q.Y);
		float x = MathF.Atan2(sinr, cosr);
		float sinp = 2f * (q.W * q.Y - q.Z * q.X);
		float y = MathF.Abs(sinp) >= 1f ? MathF.CopySign(MathF.PI / 2f, sinp) : MathF.Asin(sinp);
		float siny = 2f * (q.W * q.Z + q.X * q.Y);
		float cosy = 1f - 2f * (q.Y * q.Y + q.Z * q.Z);
		float z = MathF.Atan2(siny, cosy);
		const float k = 180f / MathF.PI;
		return new Vector3(x * k, y * k, z * k);
	}

	private static string Fmt(Vector3 v)
	{
		return $"{v.X:F2}, {v.Y:F2}, {v.Z:F2}";
	}
}
