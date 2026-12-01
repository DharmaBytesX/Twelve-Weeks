using System;
using System.CodeDom.Compiler;
using System.Collections;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Numerics;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
using TLOUSceneEditor.Core;
using TLOUSceneEditor.Editing;
using TLOUSceneEditor.Viewport;

namespace TLOUSceneEditor.UI;

public class PropertiesPanel : UserControl, IComponentConnector
{
	private EditorDocument _document;

	private NavMeshDocument? _navDoc;

	private RegionDocument? _regionDoc;

	private int _regionCornerIndex;

	private Spawner? _current;

	private bool _updating;

	public Action<Action>? RunGuarded;

	private LevelInfo? _levelInfo;

	private FeatureDocument? _featureDoc;

	private static readonly (string Label, RegionDocument.RegionFamily Family)[] RegionFamilyItems = new(string, RegionDocument.RegionFamily)[6]
	{
		("Prone Hiding Space", RegionDocument.RegionFamily.Prone),
		("Chained Infected Zone", RegionDocument.RegionFamily.ChainedInfected),
		("Perception Darkness", RegionDocument.RegionFamily.Darkness),
		("Pursue Region", RegionDocument.RegionFamily.Pursue),
		("Safe Spawn Zone", RegionDocument.RegionFamily.SafeSpawn),
		("Generic Region", RegionDocument.RegionFamily.Other)
	};

	public Func<Vector3>? GetSpawnFocus;

	internal StackPanel RootPanel;

	internal TextBlock EmptyHint;

	internal StackPanel LevelInfoPanel;

	internal TextBox LevelInfoNameBox;

	internal TextBox LevelInfoSidsBox;

	internal StackPanel ContentPanel;

	internal TextBox NameBox;

	internal ComboBox ProcessTypeCombo;

	internal TextBox ArtGroupBox;

	internal ComboBox ParentCombo;

	internal Vector3Editor PositionEditor;

	internal Vector3Editor RotationEditor;

	internal Vector3Editor ScaleEditor;

	internal CheckBox AutoSpawnCheck;

	internal CheckBox MultiSpawnCheck;

	internal StackPanel PropertyListPanel;

	internal ComboBox AddPropertyCombo;

	internal TextBox NotesBox;

	internal TextBlock SidInfo;

	internal StackPanel NavContentPanel;

	internal TextBox NavNameBox;

	internal TextBlock NavMeshStats;

	internal TextBox NavWorldPosBox;

	internal DockPanel NavEdgeBrowseRow;

	internal TextBlock NavEdgeBrowseText;

	internal DockPanel NavLinkBrowseRow;

	internal TextBlock NavLinkBrowseText;

	internal TextBlock NavPolyHint;

	internal StackPanel NavPolyPanel;

	internal TextBlock NavPolyInfo;

	internal ComboBox NavVertexCountCombo;

	internal TextBox NavOptionsBox;

	internal TextBox NavNeighborsBox;

	internal TextBox NavVertBox0;

	internal TextBox NavVertBox1;

	internal TextBox NavVertBox2;

	internal TextBox NavVertBox3;

	internal TextBlock NavOptionSetInfo;

	internal StackPanel NavOptionListPanel;

	internal StackPanel NavEdgePanel;

	internal TextBlock NavEdgeInfo;

	internal TextBox NavEdgeABox;

	internal TextBox NavEdgeBBox;

	internal TextBox NavEdgeSidABox;

	internal TextBox NavEdgeSidBBox;

	internal CheckBox NavEdgeFlagCheck;

	internal StackPanel NavLinkPanel;

	internal TextBlock NavLinkInfo;

	internal Button NavLinkPartnerButton;

	internal TextBlock NavEditNote;

	internal StackPanel RegionContentPanel;

	internal TextBox RegionNameBox;

	internal TextBlock RegionStats;

	internal ComboBox RegionFamilyCombo;

	internal ComboBox RegionObservedCombo;

	internal StackPanel RegionShapePanel;

	internal TextBox RegionCenterBox;

	internal TextBox RegionHeightBox;

	internal TextBlock RegionCornerBrowseText;

	internal TextBox RegionCornerBox;

	internal StackPanel RegionPointPanel;

	internal TextBox RegionPointPosBox;

	internal TextBox RegionPointRadiusBox;

	internal StackPanel ClimbContentPanel;

	internal TextBlock ClimbInfo;

	internal TextBlock ClimbChainText;

	internal TextBox ClimbP0Box;

	internal TextBox ClimbP1Box;

	internal TextBox ClimbFlagsBox;

	private bool _contentLoaded;

	public void SetLevelInfo(LevelInfo? info)
	{
		_levelInfo = info;
		Rebuild();
	}

	public PropertiesPanel()
	{
		InitializeComponent();
	}

	public void Attach(EditorDocument document)
	{
		_document = document;
		_document.SelectionChanged += delegate
		{
			Rebuild();
		};
		_document.SpawnerChanged += OnSpawnerChanged;
		_document.SceneReset += delegate
		{
			Rebuild();
		};
		RefreshProcessTypeItems();
	}

	public void AttachNav(NavMeshDocument navDoc)
	{
		_navDoc = navDoc;
		navDoc.MeshesReset += Rebuild;
		navDoc.SelectionChanged += Rebuild;
		navDoc.StructureChanged += delegate
		{
			Rebuild();
		};
		navDoc.PolyDataChanged += delegate
		{
			RefreshNavPolyFields();
		};
	}

	public void AttachRegions(RegionDocument regionDoc)
	{
		_regionDoc = regionDoc;
		regionDoc.RegionsReset += Rebuild;
		regionDoc.SelectionChanged += delegate
		{
			_regionCornerIndex = 0;
			Rebuild();
		};
		regionDoc.RegionDataChanged += delegate
		{
			Rebuild();
		};
	}

	public void AttachFeatures(FeatureDocument featureDoc)
	{
		_featureDoc = featureDoc;
		featureDoc.FeaturesReset += Rebuild;
		featureDoc.SelectionChanged += Rebuild;
		featureDoc.DataChanged += delegate
		{
			FeatureDocument featureDoc2 = _featureDoc;
			if (featureDoc2 != null && !featureDoc2.IsDraggingEdge)
			{
				Rebuild();
			}
			else
			{
				RefreshClimbFields();
			}
		};
	}

	public void RefreshProcessTypeItems()
	{
		T2RProcessTypes? t2RProcessTypes = _current?.ProcessType;
		ProcessTypeCombo.Items.Clear();
		T2RProcessTypes[] values = Enum.GetValues<T2RProcessTypes>();
		foreach (T2RProcessTypes num in values)
		{
			ComboBoxItem comboBoxItem = MakeProcessTypeItem(num);
			ProcessTypeCombo.Items.Add(comboBoxItem);
			if (t2RProcessTypes == num)
			{
				ProcessTypeCombo.SelectedItem = comboBoxItem;
			}
		}
	}

	private static ComboBoxItem MakeProcessTypeItem(T2RProcessTypes value)
	{
		Border element = new Border
		{
			Width = 14.0,
			Height = 10.0,
			CornerRadius = new CornerRadius(2.0),
			Background = new SolidColorBrush(ProcessTypeColors.ToWpfColor(value)),
			Margin = new Thickness(0.0, 0.0, 7.0, 0.0),
			VerticalAlignment = VerticalAlignment.Center
		};
		StackPanel stackPanel = new StackPanel
		{
			Orientation = Orientation.Horizontal
		};
		stackPanel.Children.Add(element);
		stackPanel.Children.Add(new TextBlock
		{
			Text = value.ToString(),
			VerticalAlignment = VerticalAlignment.Center
		});
		return new ComboBoxItem
		{
			Content = stackPanel,
			Tag = value
		};
	}

	private void OnSpawnerChanged(Spawner spawner)
	{
		if (spawner == _current && !_updating)
		{
			_updating = true;
			PositionEditor.Value = spawner.Position;
			RotationEditor.Value = spawner.RotationEuler;
			ScaleEditor.Value = spawner.Scale;
			if (!NameBox.IsKeyboardFocusWithin && NameBox.Text != spawner.SpawnerName)
			{
				NameBox.Text = spawner.SpawnerName;
			}
			if (!ArtGroupBox.IsKeyboardFocusWithin && ArtGroupBox.Text != spawner.ArtGroup)
			{
				ArtGroupBox.Text = spawner.ArtGroup;
			}
			if (!NotesBox.IsKeyboardFocusWithin && NotesBox.Text != spawner.SpawnerNotes)
			{
				NotesBox.Text = spawner.SpawnerNotes;
			}
			_updating = false;
		}
	}

	public void Rebuild()
	{
		_current = _document.Selected;
		_updating = true;
		if (_current == null)
		{
			ContentPanel.Visibility = Visibility.Collapsed;
			if (_navDoc?.SelectedMesh != null)
			{
				EmptyHint.Visibility = Visibility.Collapsed;
				NavContentPanel.Visibility = Visibility.Visible;
				RegionContentPanel.Visibility = Visibility.Collapsed;
				ClimbContentPanel.Visibility = Visibility.Collapsed;
				RebuildNavSection();
			}
			else if (_regionDoc?.SelectedRegion != null)
			{
				EmptyHint.Visibility = Visibility.Collapsed;
				NavContentPanel.Visibility = Visibility.Collapsed;
				RegionContentPanel.Visibility = Visibility.Visible;
				ClimbContentPanel.Visibility = Visibility.Collapsed;
				RebuildRegionSection();
			}
			else
			{
				if (_featureDoc?.SelectedEdge == null)
				{
					EmptyHint.Visibility = Visibility.Visible;
					NavContentPanel.Visibility = Visibility.Collapsed;
					RegionContentPanel.Visibility = Visibility.Collapsed;
					ClimbContentPanel.Visibility = Visibility.Collapsed;
					RefreshLevelInfoSection();
					_updating = false;
					return;
				}
				EmptyHint.Visibility = Visibility.Collapsed;
				NavContentPanel.Visibility = Visibility.Collapsed;
				RegionContentPanel.Visibility = Visibility.Collapsed;
				ClimbContentPanel.Visibility = Visibility.Visible;
				RefreshClimbFields();
			}
			LevelInfoPanel.Visibility = Visibility.Collapsed;
			_updating = false;
			return;
		}
		EmptyHint.Visibility = Visibility.Collapsed;
		NavContentPanel.Visibility = Visibility.Collapsed;
		RegionContentPanel.Visibility = Visibility.Collapsed;
		ClimbContentPanel.Visibility = Visibility.Collapsed;
		LevelInfoPanel.Visibility = Visibility.Collapsed;
		ContentPanel.Visibility = Visibility.Visible;
		Spawner current = _current;
		NameBox.Text = current.SpawnerName;
		ArtGroupBox.Text = current.ArtGroup;
		NotesBox.Text = current.SpawnerNotes;
		AutoSpawnCheck.IsChecked = current.AutoSpawn;
		MultiSpawnCheck.IsChecked = current.MultiSpawn;
		PositionEditor.Value = current.Position;
		RotationEditor.Value = current.RotationEuler;
		ScaleEditor.Value = current.Scale;
		foreach (ComboBoxItem item in (IEnumerable)ProcessTypeCombo.Items)
		{
			if ((T2RProcessTypes)item.Tag == current.ProcessType)
			{
				ProcessTypeCombo.SelectedItem = item;
				break;
			}
		}
		ParentCombo.Items.Clear();
		ParentCombo.Items.Add(new ComboBoxItem
		{
			Content = "<none>",
			Tag = null
		});
		ParentCombo.SelectedIndex = 0;
		foreach (Spawner spawner in _document.Spawners)
		{
			if (spawner != current && !_document.WouldCreateParentCycle(current, spawner))
			{
				ComboBoxItem comboBoxItem2 = new ComboBoxItem
				{
					Content = spawner.SpawnerName,
					Tag = spawner
				};
				ParentCombo.Items.Add(comboBoxItem2);
				if (spawner == current.Parent)
				{
					ParentCombo.SelectedItem = comboBoxItem2;
				}
			}
		}
		RebuildPropertyList();
		RebuildAddPropertyCombo();
		SidInfo.Text = $"SID: #{SidHash.Sid(current.SpawnerName):X16}";
		_updating = false;
	}

	private void RebuildPropertyList()
	{
		PropertyListPanel.Children.Clear();
		if (_current == null)
		{
			return;
		}
		foreach (SpawnerProperty spawnerProperty in _current.SpawnerProperties)
		{
			Grid grid = new Grid
			{
				Margin = new Thickness(0.0, 3.0, 0.0, 3.0)
			};
			grid.ColumnDefinitions.Add(new ColumnDefinition
			{
				Width = new GridLength(1.2, GridUnitType.Star)
			});
			grid.ColumnDefinitions.Add(new ColumnDefinition
			{
				Width = new GridLength(0.7, GridUnitType.Star)
			});
			grid.ColumnDefinitions.Add(new ColumnDefinition
			{
				Width = new GridLength(1.0, GridUnitType.Star)
			});
			grid.ColumnDefinitions.Add(new ColumnDefinition
			{
				Width = GridLength.Auto
			});
			TextBlock element = new TextBlock
			{
				Text = spawnerProperty.PropertyName,
				VerticalAlignment = VerticalAlignment.Center,
				TextTrimming = TextTrimming.CharacterEllipsis,
				ToolTip = spawnerProperty.PropertyName
			};
			TextBlock element2 = new TextBlock
			{
				Text = spawnerProperty.DataType,
				VerticalAlignment = VerticalAlignment.Center,
				Foreground = (Brush)FindResource("Brush.TextSecondary"),
				Margin = new Thickness(6.0, 0.0, 6.0, 0.0)
			};
			TextBox valueBox = new TextBox
			{
				Text = spawnerProperty.DataValue
			};
			SpawnerProperty capturedProperty = spawnerProperty;
			valueBox.KeyDown += delegate(object _, KeyEventArgs e)
			{
				if (e.Key == Key.Return)
				{
					Keyboard.ClearFocus();
				}
			};
			valueBox.LostFocus += delegate
			{
				CommitPropertyValue(capturedProperty, valueBox);
			};
			Button button = new Button
			{
				Content = "✕",
				Margin = new Thickness(5.0, 0.0, 0.0, 0.0),
				Padding = new Thickness(7.0, 2.0, 7.0, 2.0)
			};
			button.Click += delegate
			{
				DeleteProperty(capturedProperty);
			};
			Grid.SetColumn(element, 0);
			Grid.SetColumn(element2, 1);
			Grid.SetColumn(valueBox, 2);
			Grid.SetColumn(button, 3);
			grid.Children.Add(element);
			grid.Children.Add(element2);
			grid.Children.Add(valueBox);
			grid.Children.Add(button);
			PropertyListPanel.Children.Add(grid);
		}
	}

	private void RebuildAddPropertyCombo()
	{
		AddPropertyCombo.Items.Clear();
		if (_current == null)
		{
			return;
		}
		foreach (SpawnerProperty item in PropertyCatalog.GetPropertiesFor(_current.ProcessType))
		{
			AddPropertyCombo.Items.Add(new ComboBoxItem
			{
				Content = item.PropertyName + " (" + item.DataType + ")",
				Tag = item
			});
		}
		if (AddPropertyCombo.Items.Count > 0)
		{
			AddPropertyCombo.SelectedIndex = 0;
		}
	}

	private void Edit(string description, Action<Spawner> edit, bool rebuild = true)
	{
		if (!_updating && _current != null)
		{
			Spawner current = _current;
			Spawner spawner = current.Clone();
			spawner.Parent = current.Parent;
			edit(current);
			_document.RecordSnapshotEdit(current, spawner, description);
			_document.NotifyChanged(current);
			if (rebuild)
			{
				Rebuild();
			}
		}
	}

	private void CommitOnEnter(object sender, KeyEventArgs e)
	{
		if (e.Key == Key.Return)
		{
			base.Focusable = true;
			Keyboard.Focus(this);
			e.Handled = true;
		}
	}

	private void NameBox_Commit(object sender, RoutedEventArgs e)
	{
		if (_updating || _current == null || NameBox.Text == _current.SpawnerName)
		{
			return;
		}
		string newName = NameBox.Text.Trim();
		if (newName.Length == 0)
		{
			NameBox.Text = _current.SpawnerName;
		}
		else if (_document.Spawners.Any((Spawner s) => s != _current && s.SpawnerName == newName))
		{
			ThemedMessageBox.Show(Window.GetWindow(this), "A spawner named '" + newName + "' already exists.", "Rename");
			NameBox.Text = _current.SpawnerName;
		}
		else
		{
			Edit("Rename spawner", delegate(Spawner s)
			{
				s.SpawnerName = newName;
			});
		}
	}

	private void ArtGroupBox_Commit(object sender, RoutedEventArgs e)
	{
		if (!_updating && _current != null && !(ArtGroupBox.Text == _current.ArtGroup))
		{
			Edit("Edit art group", delegate(Spawner s)
			{
				s.ArtGroup = ArtGroupBox.Text.Trim();
			});
		}
	}

	private void NotesBox_Commit(object sender, RoutedEventArgs e)
	{
		if (!_updating && _current != null && !(NotesBox.Text == _current.SpawnerNotes))
		{
			Edit("Edit notes", delegate(Spawner s)
			{
				s.SpawnerNotes = NotesBox.Text;
			}, rebuild: false);
		}
	}

	private void ProcessTypeCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
	{
		if (_updating || _current == null || !(ProcessTypeCombo.SelectedItem is ComboBoxItem comboBoxItem))
		{
			return;
		}
		T2RProcessTypes newType = (T2RProcessTypes)comboBoxItem.Tag;
		if (newType != _current.ProcessType)
		{
			Edit("Change process type", delegate(Spawner s)
			{
				s.ProcessType = newType;
			});
		}
	}

	private void ParentCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
	{
		if (_updating || _current == null || !(ParentCombo.SelectedItem is ComboBoxItem comboBoxItem))
		{
			return;
		}
		Spawner newParent = comboBoxItem.Tag as Spawner;
		if (newParent == _current.Parent)
		{
			return;
		}
		Edit("Change parent", delegate(Spawner s)
		{
			s.Parent = newParent;
			if (newParent != null)
			{
				s.Position = Vector3.Zero;
			}
		});
	}

	private void Flag_Click(object sender, RoutedEventArgs e)
	{
		if (_updating || _current == null)
		{
			return;
		}
		bool autoSpawn = AutoSpawnCheck.IsChecked == true;
		bool multiSpawn = MultiSpawnCheck.IsChecked == true;
		if (autoSpawn != _current.AutoSpawn || multiSpawn != _current.MultiSpawn)
		{
			Edit("Toggle spawn flags", delegate(Spawner s)
			{
				s.AutoSpawn = autoSpawn;
				s.MultiSpawn = multiSpawn;
			}, rebuild: false);
		}
	}

	private void CommitPropertyValue(SpawnerProperty property, TextBox valueBox)
	{
		if (_current == null || valueBox.Text == property.DataValue)
		{
			return;
		}
		string newValue = valueBox.Text;
		if (!ValidatePropertyValue(property.DataType, newValue, out string error))
		{
			ThemedMessageBox.Show(Window.GetWindow(this), error, "Invalid Value");
			valueBox.Text = property.DataValue;
		}
		else
		{
			Edit("Edit " + property.PropertyName, delegate
			{
				property.DataValue = newValue;
			}, rebuild: false);
		}
	}

	private static bool ValidatePropertyValue(string dataType, string value, out string error)
	{
		error = "";
		switch (dataType)
		{
		case "Int32":
		{
			if (!int.TryParse(value, out var _))
			{
				error = "Value must be an integer.";
				return false;
			}
			return true;
		}
		case "Float":
		{
			if (!float.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var _))
			{
				error = "Value must be a number (use '.' as the decimal separator).";
				return false;
			}
			return true;
		}
		case "Vector3_7":
		case "Vector3_8":
		case "Vector3_9":
		{
			string[] array = value.Split(',');
			if (array.Length != 3 || !array.All((string p) => float.TryParse(p, NumberStyles.Float, CultureInfo.InvariantCulture, out var _)))
			{
				error = "Value must be three numbers: x, y, z";
				return false;
			}
			return true;
		}
		default:
			return true;
		}
	}

	private void AddProperty_Click(object sender, RoutedEventArgs e)
	{
		if (_current == null || !(AddPropertyCombo.SelectedItem is ComboBoxItem { Tag: var tag }))
		{
			return;
		}
		SpawnerProperty template = tag as SpawnerProperty;
		if (template == null)
		{
			return;
		}
		if (_current.SpawnerProperties.Any((SpawnerProperty p) => p.PropertyName == template.PropertyName))
		{
			ThemedMessageBox.Show(Window.GetWindow(this), "Property '" + template.PropertyName + "' already exists on this spawner.", "Add Property");
			return;
		}
		Edit("Add " + template.PropertyName, delegate(Spawner s)
		{
			s.SpawnerProperties.Add(template.Clone());
		});
	}

	private void DeleteProperty(SpawnerProperty property)
	{
		if (_current != null)
		{
			Edit("Delete " + property.PropertyName, delegate(Spawner s)
			{
				s.SpawnerProperties.Remove(property);
			});
		}
	}

	public void AttachTransformEditors()
	{
		PositionEditor.ValueCommitted += delegate(Vector3 v)
		{
			Edit("Edit position", delegate(Spawner s)
			{
				s.Position = v;
			}, rebuild: false);
		};
		RotationEditor.ValueCommitted += delegate(Vector3 v)
		{
			Edit("Edit rotation", delegate(Spawner s)
			{
				s.RotationEuler = v;
			}, rebuild: false);
		};
		ScaleEditor.ValueCommitted += delegate(Vector3 v)
		{
			Edit("Edit scale", delegate(Spawner s)
			{
				s.Scale = v;
			}, rebuild: false);
		};
	}

	private void RebuildNavSection()
	{
		NavMeshInfo navMeshInfo = _navDoc?.SelectedMesh;
		if (navMeshInfo != null)
		{
			if (!NavNameBox.IsKeyboardFocusWithin)
			{
				NavNameBox.Text = ((navMeshInfo.Name.Length > 0) ? navMeshInfo.Name : navMeshInfo.LoginItemName);
			}
			string value = ((navMeshInfo.Dirty || navMeshInfo.GeometryDirty) ? "  ·  edited (rebuilt on export)" : "");
			NavMeshStats.Text = $"{navMeshInfo.Polys.Count} polys  ·  {navMeshInfo.Edges.Count} edges  ·  {navMeshInfo.OptionSets.Count} option sets  ·  {navMeshInfo.Links.Count} links{value}";
			if (!NavWorldPosBox.IsKeyboardFocusWithin)
			{
				NavWorldPosBox.Text = string.Format(CultureInfo.InvariantCulture, "{0:F4}, {1:F4}, {2:F4}", navMeshInfo.WorldPosition.X, navMeshInfo.WorldPosition.Y, navMeshInfo.WorldPosition.Z);
			}
			NavEdgeBrowseRow.Visibility = ((navMeshInfo.Edges.Count <= 0) ? Visibility.Collapsed : Visibility.Visible);
			NavEdgeBrowseText.Text = ((_navDoc.SelectedEdgeIndex >= 0) ? $"Obstacle edge {_navDoc.SelectedEdgeIndex + 1} of {navMeshInfo.Edges.Count}" : $"{navMeshInfo.Edges.Count} obstacle edges - browse:");
			NavLinkBrowseRow.Visibility = ((navMeshInfo.Links.Count <= 0) ? Visibility.Collapsed : Visibility.Visible);
			NavLinkBrowseText.Text = ((_navDoc.SelectedLinkIndex >= 0) ? $"Traversal link {_navDoc.SelectedLinkIndex + 1} of {navMeshInfo.Links.Count}" : $"{navMeshInfo.Links.Count} traversal link(s) - browse:");
			NavPoly navPoly = _navDoc?.SelectedPoly;
			NavEdge navEdge = _navDoc?.SelectedEdge;
			NavLink navLink = _navDoc?.SelectedLink;
			NavPolyHint.Visibility = ((navPoly != null || navEdge != null || navLink != null) ? Visibility.Collapsed : Visibility.Visible);
			NavPolyPanel.Visibility = ((navPoly == null) ? Visibility.Collapsed : Visibility.Visible);
			NavEdgePanel.Visibility = ((navEdge == null || navPoly != null) ? Visibility.Collapsed : Visibility.Visible);
			NavLinkPanel.Visibility = ((navLink == null || navPoly != null || navEdge != null) ? Visibility.Collapsed : Visibility.Visible);
			if (navPoly != null)
			{
				RefreshNavPolyFields();
			}
			else if (navEdge != null)
			{
				RefreshNavEdgeFields();
			}
			else if (navLink != null)
			{
				RefreshNavLinkFields();
			}
		}
	}

	private void RefreshNavLinkFields()
	{
		NavMeshDocument navDoc = _navDoc;
		if (navDoc == null)
		{
			return;
		}
		NavMeshInfo selectedMesh = navDoc.SelectedMesh;
		if (selectedMesh != null)
		{
			NavLink selectedLink = _navDoc.SelectedLink;
			if (selectedLink != null)
			{
				NavMeshInfo navMeshInfo = _navDoc.FindLinkPartner(selectedMesh, selectedLink.Sid);
				string value = ((navMeshInfo != null) ? ("partner mesh: " + navMeshInfo.Name) : "partner mesh not in this package (it lives in a neighbouring level pak)");
				NavLinkInfo.Text = $"Link {_navDoc.SelectedLinkIndex + 1} of {selectedMesh.Links.Count}  ·  sid #{selectedLink.Sid:X16}\nPortal polys {selectedLink.PolyA} and {selectedLink.PolyB} (magenta outlines; both quads sit at the same world spot as the partner's pair)\n{value}";
				NavLinkPartnerButton.IsEnabled = navMeshInfo != null;
			}
		}
	}

	private void NavLinkNext_Click(object sender, RoutedEventArgs e)
	{
		BrowseLink(1);
	}

	private void NavLinkPrev_Click(object sender, RoutedEventArgs e)
	{
		BrowseLink(-1);
	}

	private void BrowseLink(int step)
	{
		NavMeshDocument navDoc = _navDoc;
		if (navDoc != null)
		{
			NavMeshInfo selectedMesh = navDoc.SelectedMesh;
			if (selectedMesh != null && selectedMesh.Links.Count != 0)
			{
				int count = selectedMesh.Links.Count;
				int selectedLinkIndex = _navDoc.SelectedLinkIndex;
				int linkIndex = ((selectedLinkIndex >= 0) ? (((selectedLinkIndex + step) % count + count) % count) : ((step <= 0) ? (count - 1) : 0));
				_navDoc.RequestFrameOnSelect();
				_navDoc.Select(selectedMesh, -1, -1, linkIndex);
			}
		}
	}

	private void NavLinkSelectPoly_Click(object sender, RoutedEventArgs e)
	{
		NavMeshDocument navDoc = _navDoc;
		if (navDoc == null)
		{
			return;
		}
		NavMeshInfo selectedMesh = navDoc.SelectedMesh;
		if (selectedMesh != null)
		{
			NavLink selectedLink = _navDoc.SelectedLink;
			if (selectedLink != null && selectedLink.PolyA < selectedMesh.Polys.Count)
			{
				_navDoc.Select(selectedMesh, selectedLink.PolyA);
			}
		}
	}

	private void NavLinkPartner_Click(object sender, RoutedEventArgs e)
	{
		NavMeshDocument navDoc = _navDoc;
		if (navDoc == null)
		{
			return;
		}
		NavMeshInfo selectedMesh = navDoc.SelectedMesh;
		if (selectedMesh == null)
		{
			return;
		}
		NavLink link = _navDoc.SelectedLink;
		if (link == null)
		{
			return;
		}
		NavMeshInfo navMeshInfo = _navDoc.FindLinkPartner(selectedMesh, link.Sid);
		if (navMeshInfo != null)
		{
			int linkIndex = navMeshInfo.Links.FindIndex((NavLink l) => l.Sid == link.Sid);
			_navDoc.RequestFrameOnSelect();
			_navDoc.Select(navMeshInfo, -1, -1, linkIndex);
		}
	}

	private void NavLinkDelete_Click(object sender, RoutedEventArgs e)
	{
		NavMeshDocument navDoc = _navDoc;
		if (navDoc != null)
		{
			NavMeshInfo selectedMesh = navDoc.SelectedMesh;
			if (selectedMesh != null && _navDoc.SelectedLinkIndex >= 0)
			{
				_navDoc.DeleteLink(selectedMesh, _navDoc.SelectedLinkIndex);
			}
		}
	}

	private void NavNameBox_Commit(object sender, RoutedEventArgs e)
	{
		if (_updating)
		{
			return;
		}
		NavMeshDocument navDoc = _navDoc;
		if (navDoc == null)
		{
			return;
		}
		NavMeshInfo mesh = navDoc.SelectedMesh;
		if (mesh == null)
		{
			return;
		}
		string newName = NavNameBox.Text.Trim();
		if (newName.Length == 0 || newName == mesh.Name)
		{
			NavNameBox.Text = mesh.Name;
			return;
		}
		if (!Regex.IsMatch(newName, "^nav-\\d+$"))
		{
			ThemedMessageBox.Show(Window.GetWindow(this), "Nav mesh names must look like 'nav-1234' (every mesh the game ships uses that form).", "Rename");
			NavNameBox.Text = mesh.Name;
			return;
		}
		if (_navDoc.Meshes.Any((NavMeshInfo m) => m != mesh && m.Name == newName))
		{
			ThemedMessageBox.Show(Window.GetWindow(this), "A nav mesh named '" + newName + "' already exists.", "Rename");
			NavNameBox.Text = mesh.Name;
			return;
		}
		NavMeshDocument.MeshSnapshot meshSnapshot = _navDoc.Snapshot(mesh);
		mesh.Name = newName;
		mesh.LoginItemName = newName;
		foreach (List<NavOptionEntry> optionSet in mesh.OptionSets)
		{
			foreach (NavOptionEntry item in optionSet)
			{
				if (item.Key == 8945010631718130840L && item.Sid == NavMeshInfo.Sid(meshSnapshot.Name))
				{
					item.Sid = NavMeshInfo.Sid(newName);
				}
			}
		}
		_navDoc.CommitMeshEdit(mesh, meshSnapshot, "Rename nav mesh");
	}

	private void NavWorldPosBox_Commit(object sender, RoutedEventArgs e)
	{
		if (_updating)
		{
			return;
		}
		NavMeshDocument navDoc = _navDoc;
		if (navDoc == null)
		{
			return;
		}
		NavMeshInfo selectedMesh = navDoc.SelectedMesh;
		if (selectedMesh != null)
		{
			if (!TryParseVector3(NavWorldPosBox.Text, out var value))
			{
				RebuildNavSection();
			}
			else if (!((value - selectedMesh.WorldPosition).LengthSquared() < 1E-12f))
			{
				NavMeshDocument.MeshSnapshot before = _navDoc.Snapshot(selectedMesh);
				selectedMesh.WorldPosition = value;
				selectedMesh.GeometryDirty = true;
				_navDoc.CommitMeshEdit(selectedMesh, before, "Move nav mesh");
			}
		}
	}

	private static bool TryParseVector3(string text, out Vector3 value)
	{
		value = default(Vector3);
		string[] array = text.Split(',');
		if (array.Length != 3 || !float.TryParse(array[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var result) || !float.TryParse(array[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var result2) || !float.TryParse(array[2], NumberStyles.Float, CultureInfo.InvariantCulture, out var result3))
		{
			return false;
		}
		value = new Vector3(result, result2, result3);
		return true;
	}

	private void RefreshNavEdgeFields()
	{
		NavEdge navEdge = _navDoc?.SelectedEdge;
		if (navEdge != null && NavContentPanel.Visibility == Visibility.Visible)
		{
			bool updating = _updating;
			_updating = true;
			NavEdgeInfo.Text = $"Edge {_navDoc.SelectedEdgeIndex} of {_navDoc.SelectedMesh.Edges.Count}  ·  length {navEdge.XzLength:F2}m (XZ)";
			if (!NavEdgeABox.IsKeyboardFocusWithin)
			{
				NavEdgeABox.Text = FormatVector3(navEdge.A);
			}
			if (!NavEdgeBBox.IsKeyboardFocusWithin)
			{
				NavEdgeBBox.Text = FormatVector3(navEdge.B);
			}
			if (!NavEdgeSidABox.IsKeyboardFocusWithin)
			{
				NavEdgeSidABox.Text = ((navEdge.SidA == 0L) ? "" : SidbaseManager.LookupSid(navEdge.SidA));
			}
			if (!NavEdgeSidBBox.IsKeyboardFocusWithin)
			{
				NavEdgeSidBBox.Text = ((navEdge.SidB == 0L) ? "" : SidbaseManager.LookupSid(navEdge.SidB));
			}
			NavEdgeFlagCheck.IsChecked = navEdge.Flag != 0;
			_updating = updating;
		}
	}

	private static string FormatVector3(Vector3 v)
	{
		return string.Format(CultureInfo.InvariantCulture, "{0:F4}, {1:F4}, {2:F4}", v.X, v.Y, v.Z);
	}

	private void NavEdgeBox_Commit(object sender, RoutedEventArgs e)
	{
		if (_updating || !(sender is TextBox textBox))
		{
			return;
		}
		NavMeshDocument navDoc = _navDoc;
		if (navDoc == null)
		{
			return;
		}
		NavMeshInfo selectedMesh = navDoc.SelectedMesh;
		if (selectedMesh == null)
		{
			return;
		}
		NavEdge selectedEdge = _navDoc.SelectedEdge;
		if (selectedEdge == null)
		{
			return;
		}
		if (!TryParseVector3(textBox.Text, out var value))
		{
			RefreshNavEdgeFields();
			return;
		}
		bool flag = (string)textBox.Tag == "A";
		if (!((value - (flag ? selectedEdge.A : selectedEdge.B)).LengthSquared() < 1E-12f))
		{
			NavMeshDocument.MeshSnapshot before = _navDoc.Snapshot(selectedMesh);
			if (flag)
			{
				selectedEdge.A = value;
			}
			else
			{
				selectedEdge.B = value;
			}
			_navDoc.CommitEdgeEdit(selectedMesh, _navDoc.SelectedEdgeIndex, before, "Edit nav edge");
		}
	}

	private void NavEdgeSid_Commit(object sender, RoutedEventArgs e)
	{
		if (_updating || !(sender is TextBox textBox))
		{
			return;
		}
		NavMeshDocument navDoc = _navDoc;
		if (navDoc == null)
		{
			return;
		}
		NavMeshInfo selectedMesh = navDoc.SelectedMesh;
		if (selectedMesh == null)
		{
			return;
		}
		NavEdge selectedEdge = _navDoc.SelectedEdge;
		if (selectedEdge == null)
		{
			return;
		}
		string text = textBox.Text.Trim();
		ulong num = ((text.Length == 0) ? 0 : SidHash.Sid(text));
		bool flag = (string)textBox.Tag == "A";
		if (num != (flag ? selectedEdge.SidA : selectedEdge.SidB))
		{
			NavMeshDocument.MeshSnapshot before = _navDoc.Snapshot(selectedMesh);
			if (flag)
			{
				selectedEdge.SidA = num;
			}
			else
			{
				selectedEdge.SidB = num;
			}
			_navDoc.CommitEdgeEdit(selectedMesh, _navDoc.SelectedEdgeIndex, before, "Edit nav edge");
		}
	}

	private void NavEdgeFlag_Click(object sender, RoutedEventArgs e)
	{
		if (_updating)
		{
			return;
		}
		NavMeshDocument navDoc = _navDoc;
		if (navDoc == null)
		{
			return;
		}
		NavMeshInfo selectedMesh = navDoc.SelectedMesh;
		if (selectedMesh == null)
		{
			return;
		}
		NavEdge selectedEdge = _navDoc.SelectedEdge;
		if (selectedEdge != null)
		{
			byte b = ((NavEdgeFlagCheck.IsChecked == true) ? ((byte)1) : ((byte)0));
			if (b != selectedEdge.Flag)
			{
				NavMeshDocument.MeshSnapshot before = _navDoc.Snapshot(selectedMesh);
				selectedEdge.Flag = b;
				_navDoc.CommitEdgeEdit(selectedMesh, _navDoc.SelectedEdgeIndex, before, "Edit nav edge");
			}
		}
	}

	private void NavEdgeDelete_Click(object sender, RoutedEventArgs e)
	{
		NavMeshDocument navDoc = _navDoc;
		if (navDoc != null)
		{
			NavMeshInfo selectedMesh = navDoc.SelectedMesh;
			if (selectedMesh != null && _navDoc.SelectedEdgeIndex >= 0)
			{
				_navDoc.DeleteEdge(selectedMesh, _navDoc.SelectedEdgeIndex);
			}
		}
	}

	private void NavEdgeNext_Click(object sender, RoutedEventArgs e)
	{
		BrowseEdge(1);
	}

	private void NavEdgePrev_Click(object sender, RoutedEventArgs e)
	{
		BrowseEdge(-1);
	}

	private void BrowseEdge(int step)
	{
		NavMeshDocument navDoc = _navDoc;
		if (navDoc != null)
		{
			NavMeshInfo selectedMesh = navDoc.SelectedMesh;
			if (selectedMesh != null && selectedMesh.Edges.Count != 0)
			{
				int count = selectedMesh.Edges.Count;
				int selectedEdgeIndex = _navDoc.SelectedEdgeIndex;
				int edgeIndex = ((selectedEdgeIndex >= 0) ? (((selectedEdgeIndex + step) % count + count) % count) : ((step <= 0) ? (count - 1) : 0));
				_navDoc.RequestFrameOnSelect();
				_navDoc.Select(selectedMesh, -1, edgeIndex);
			}
		}
	}

	private void RebuildNavOptionList()
	{
		NavOptionListPanel.Children.Clear();
		NavMeshDocument navDoc = _navDoc;
		if (navDoc == null)
		{
			return;
		}
		NavMeshInfo mesh = navDoc.SelectedMesh;
		if (mesh == null)
		{
			return;
		}
		NavPoly selectedPoly = _navDoc.SelectedPoly;
		if (selectedPoly == null)
		{
			return;
		}
		if (selectedPoly.OptionsIdx < 0 || selectedPoly.OptionsIdx >= mesh.OptionSets.Count)
		{
			NavOptionSetInfo.Text = "Options index is out of range.";
			return;
		}
		List<NavOptionEntry> list = mesh.OptionSets[selectedPoly.OptionsIdx];
		NavOptionSetInfo.Text = $"Option set {selectedPoly.OptionsIdx} ({list.Count} entries; shared by every poly using this index)";
		foreach (NavOptionEntry item in list)
		{
			Grid grid = new Grid
			{
				Margin = new Thickness(0.0, 2.0, 0.0, 2.0)
			};
			grid.ColumnDefinitions.Add(new ColumnDefinition
			{
				Width = new GridLength(1.1, GridUnitType.Star)
			});
			grid.ColumnDefinitions.Add(new ColumnDefinition
			{
				Width = new GridLength(1.0, GridUnitType.Star)
			});
			TextBlock element = new TextBlock
			{
				Text = OptionKeyLabel(item.Key),
				VerticalAlignment = VerticalAlignment.Center,
				TextTrimming = TextTrimming.CharacterEllipsis,
				FontSize = 11.0,
				ToolTip = $"key #{item.Key:X16}  ·  type {OptionTypeLabel(item.Type)}"
			};
			TextBox valueBox = new TextBox
			{
				Text = OptionValueText(item),
				FontSize = 11.5
			};
			NavOptionEntry captured = item;
			valueBox.KeyDown += delegate(object _, KeyEventArgs keyArgs)
			{
				if (keyArgs.Key == Key.Return)
				{
					base.Focusable = true;
					Keyboard.Focus(this);
					keyArgs.Handled = true;
				}
			};
			valueBox.LostFocus += delegate
			{
				CommitOptionValue(mesh, captured, valueBox);
			};
			Grid.SetColumn(element, 0);
			Grid.SetColumn(valueBox, 1);
			grid.Children.Add(element);
			grid.Children.Add(valueBox);
			NavOptionListPanel.Children.Add(grid);
		}
	}

	private static string OptionKeyLabel(ulong key)
	{
		return key switch
		{
			5856872259643944529uL => "stealth-vegetation-height", 
			8945010631718130840uL => "source-shape", 
			736161129801885556uL => "collision-level", 
			5404866736223899915uL => "extra-collision-level", 
			6947764429981964269uL => "extra-feature-level", 
			11731625618126233523uL => "post-stride", 
			15120075615943898801uL => "max-occupancy", 
			3394090402298670252uL => "no-posts", 
			4758672632365666201uL => "disable-auto-stealth-polys", 
			5222219174048697472uL => "no-leap-aps", 
			5775488542230067694uL => "asg-min-hole-size", 
			13524783821560752356uL => "asg-tolerance", 
			14304012469233655931uL => "stealth-vegetation", 
			16358460940517661806uL => "charter-color", 
			18440705425908148495uL => "no-cover-aps", 
			_ => $"#{key:X12}", 
		};
	}

	private static string OptionTypeLabel(ushort type)
	{
		return type switch
		{
			1 => "int32", 
			4 => "float", 
			5 => "string", 
			8 => "vec4", 
			13 => "sid", 
			_ => type.ToString(), 
		};
	}

	private static string OptionValueText(NavOptionEntry entry)
	{
		CultureInfo invariantCulture = CultureInfo.InvariantCulture;
		switch (entry.Type)
		{
		case 1:
			return BitConverter.ToInt32(entry.Raw).ToString(invariantCulture);
		case 4:
			return BitConverter.ToSingle(entry.Raw).ToString(invariantCulture);
		case 5:
			return entry.Str;
		case 13:
			return SidbaseManager.LookupSid(entry.Sid);
		case 8:
		{
			float[] array = new float[4];
			for (int i = 0; i < 4; i++)
			{
				array[i] = BitConverter.ToSingle(entry.Raw, i * 4);
			}
			return string.Format(invariantCulture, "{0}, {1}, {2}, {3}", (object)array[0], (object)array[1], (object)array[2], (object)array[3]);
		}
		default:
			return "";
		}
	}

	private void CommitOptionValue(NavMeshInfo mesh, NavOptionEntry entry, TextBox box)
	{
		if (_navDoc == null || box.Text == OptionValueText(entry))
		{
			return;
		}
		CultureInfo inv = CultureInfo.InvariantCulture;
		NavMeshDocument.MeshSnapshot before = _navDoc.Snapshot(mesh);
		switch (entry.Type)
		{
		case 1:
		{
			if (!int.TryParse(box.Text, NumberStyles.Integer, inv, out var result))
			{
				box.Text = OptionValueText(entry);
				return;
			}
			entry.Raw = BitConverter.GetBytes(result);
			break;
		}
		case 4:
		{
			if (!float.TryParse(box.Text, NumberStyles.Float, inv, out var result2))
			{
				box.Text = OptionValueText(entry);
				return;
			}
			entry.Raw = BitConverter.GetBytes(result2);
			break;
		}
		case 5:
			entry.Str = box.Text;
			break;
		case 13:
			entry.Sid = SidHash.Sid(box.Text.Trim());
			break;
		case 8:
		{
			string[] array = box.Text.Split(',');
			float[] v = new float[4];
			if (array.Length != 4 || !array.Select((string p, int i) => float.TryParse(p, NumberStyles.Float, inv, out v[i])).All((bool ok) => ok))
			{
				box.Text = OptionValueText(entry);
				return;
			}
			entry.Raw = new byte[16];
			for (int num = 0; num < 4; num++)
			{
				BitConverter.GetBytes(v[num]).CopyTo(entry.Raw, num * 4);
			}
			break;
		}
		default:
			return;
		}
		_navDoc.CommitMeshEdit(mesh, before, "Edit traversal options");
	}

	private void RefreshNavPolyFields()
	{
		NavMeshDocument? navDoc = _navDoc;
		if (navDoc != null && navDoc.IsDraggingPoly)
		{
			return;
		}
		NavMeshInfo navMeshInfo = _navDoc?.SelectedMesh;
		NavPoly navPoly = _navDoc?.SelectedPoly;
		if (navMeshInfo == null || navPoly == null || NavContentPanel.Visibility != Visibility.Visible)
		{
			return;
		}
		bool updating = _updating;
		_updating = true;
		NavPolyInfo.Text = $"Poly {_navDoc.SelectedPolyIndex} of {navMeshInfo.Polys.Count}";
		NavVertexCountCombo.SelectedIndex = ((navPoly.VertexCount != 3) ? 1 : 0);
		if (!NavOptionsBox.IsKeyboardFocusWithin)
		{
			NavOptionsBox.Text = navPoly.OptionsIdx.ToString();
		}
		short[] values = NavMeshBuilder.DeriveNeighbors(navMeshInfo.Polys)[_navDoc.SelectedPolyIndex];
		NavNeighborsBox.Text = string.Join(", ", values);
		ReadOnlySpan<TextBox> readOnlySpan = new TextBox[] { NavVertBox0, NavVertBox1, NavVertBox2, NavVertBox3 };
		for (int i = 0; i < readOnlySpan.Length; i++)
		{
			TextBox textBox = readOnlySpan[i];
			textBox.Visibility = ((i >= navPoly.VertexCount) ? Visibility.Collapsed : Visibility.Visible);
			if (i < navPoly.VertexCount && !textBox.IsKeyboardFocusWithin)
			{
				textBox.Text = string.Format(CultureInfo.InvariantCulture, "{0:F4}, {1:F4}, {2:F4}", navPoly.Verts[i].X, navPoly.Verts[i].Y, navPoly.Verts[i].Z);
			}
		}
		RebuildNavOptionList();
		_updating = updating;
	}

	private void NavVertexCountCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
	{
		if (_updating)
		{
			return;
		}
		NavMeshDocument navDoc = _navDoc;
		if (navDoc == null)
		{
			return;
		}
		NavMeshInfo selectedMesh = navDoc.SelectedMesh;
		if (selectedMesh == null)
		{
			return;
		}
		NavPoly selectedPoly = _navDoc.SelectedPoly;
		if (selectedPoly == null)
		{
			return;
		}
		byte b = (byte)((NavVertexCountCombo.SelectedIndex == 0) ? 3u : 4u);
		if (b != selectedPoly.VertexCount)
		{
			NavMeshDocument.MeshSnapshot before = _navDoc.Snapshot(selectedMesh);
			selectedPoly.VertexCount = b;
			if (b == 3)
			{
				selectedPoly.Verts[3] = selectedPoly.Verts[0];
			}
			_navDoc.CommitPolyEdit(selectedMesh, before, "Edit nav poly");
			RefreshNavPolyFields();
		}
	}

	private void NavOptionsBox_Commit(object sender, RoutedEventArgs e)
	{
		if (_updating)
		{
			return;
		}
		NavMeshDocument navDoc = _navDoc;
		if (navDoc == null)
		{
			return;
		}
		NavMeshInfo selectedMesh = navDoc.SelectedMesh;
		if (selectedMesh == null)
		{
			return;
		}
		NavPoly selectedPoly = _navDoc.SelectedPoly;
		if (selectedPoly != null)
		{
			if (!short.TryParse(NavOptionsBox.Text, out var result))
			{
				NavOptionsBox.Text = selectedPoly.OptionsIdx.ToString();
			}
			else if (result < 0 || result >= selectedMesh.OptionSets.Count)
			{
				ThemedMessageBox.Show(Window.GetWindow(this), $"This mesh has {selectedMesh.OptionSets.Count} option sets, so the index must be between 0 and {selectedMesh.OptionSets.Count - 1}.", "Options Index");
				NavOptionsBox.Text = selectedPoly.OptionsIdx.ToString();
			}
			else if (result != selectedPoly.OptionsIdx)
			{
				NavMeshDocument.MeshSnapshot before = _navDoc.Snapshot(selectedMesh);
				selectedPoly.OptionsIdx = result;
				_navDoc.CommitPolyEdit(selectedMesh, before, "Edit nav poly");
			}
		}
	}

	private void NavSubdivide_Click(object sender, RoutedEventArgs e)
	{
		NavMeshDocument navDoc = _navDoc;
		if (navDoc == null)
		{
			return;
		}
		NavMeshInfo mesh = navDoc.SelectedMesh;
		if (mesh == null || _navDoc.SelectedPolyIndex < 0)
		{
			return;
		}
		int polyIndex = _navDoc.SelectedPolyIndex;
		int count = 0;
		Action<Action> runGuarded = RunGuarded;
		if (runGuarded != null)
		{
			runGuarded(delegate
			{
				count = _navDoc.SubdividePoly(mesh, polyIndex);
			});
		}
		else
		{
			count = _navDoc.SubdividePoly(mesh, polyIndex);
		}
		if (count == 0)
		{
			ThemedMessageBox.Show(Window.GetWindow(this), "This poly is already small enough (triangles are never oversized in practice).", "Subdivide");
			return;
		}
		Log.Info($"Subdivided poly {polyIndex} of '{mesh.Name}' into {count} connected polys.");
	}

	private void NavNeighborsBox_Commit(object sender, RoutedEventArgs e)
	{
		RefreshNavPolyFields();
	}

	private void NavVertBox_Commit(object sender, RoutedEventArgs e)
	{
		if (_updating || !(sender is TextBox textBox))
		{
			return;
		}
		NavMeshDocument navDoc = _navDoc;
		if (navDoc == null)
		{
			return;
		}
		NavMeshInfo selectedMesh = navDoc.SelectedMesh;
		if (selectedMesh == null)
		{
			return;
		}
		NavPoly selectedPoly = _navDoc.SelectedPoly;
		if (selectedPoly == null)
		{
			return;
		}
		int num = int.Parse((string)textBox.Tag);
		if (num >= selectedPoly.VertexCount)
		{
			return;
		}
		string[] array = textBox.Text.Split(',');
		if (array.Length != 3 || !float.TryParse(array[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var result) || !float.TryParse(array[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var result2) || !float.TryParse(array[2], NumberStyles.Float, CultureInfo.InvariantCulture, out var result3))
		{
			RefreshNavPolyFields();
			return;
		}
		Vector3 vector = new Vector3(result, result2, result3);
		if (!((vector - selectedPoly.Verts[num]).LengthSquared() < 1E-12f))
		{
			NavMeshDocument.MeshSnapshot before = _navDoc.Snapshot(selectedMesh);
			_navDoc.MoveVertexWelded(selectedMesh, selectedPoly.Verts[num], vector);
			_navDoc.CommitPolyEdit(selectedMesh, before, "Edit nav poly");
		}
	}

	private void RebuildRegionSection()
	{
		TLOUSceneEditor.Core.RegionInfo regionInfo = _regionDoc?.SelectedRegion;
		if (regionInfo == null)
		{
			return;
		}
		bool updating = _updating;
		_updating = true;
		try
		{
			RebuildRegionSectionCore(regionInfo);
		}
		finally
		{
			_updating = updating;
		}
	}

	private void RebuildRegionSectionCore(TLOUSceneEditor.Core.RegionInfo region)
	{
		if (!RegionNameBox.IsKeyboardFocusWithin)
		{
			RegionNameBox.Text = region.Name;
		}
		string value = (region.IsPoint ? "point region" : $"{region.Corners.Count} corners  ·  {region.Volumes.Count} volumes");
		RegionStats.Text = $"{value}  ·  SID #{NavMeshInfo.Sid(region.Name):X16}";
		if (RegionFamilyCombo.Items.Count == 0)
		{
			(string, RegionDocument.RegionFamily)[] regionFamilyItems = RegionFamilyItems;
			for (int i = 0; i < regionFamilyItems.Length; i++)
			{
				var (content, regionFamily) = regionFamilyItems[i];
				RegionFamilyCombo.Items.Add(new ComboBoxItem
				{
					Content = content,
					Tag = regionFamily
				});
			}
		}
		RegionDocument.RegionFamily regionFamily2 = RegionDocument.FamilyOf(region);
		foreach (ComboBoxItem item in (IEnumerable)RegionFamilyCombo.Items)
		{
			if ((RegionDocument.RegionFamily)item.Tag == regionFamily2)
			{
				RegionFamilyCombo.SelectedItem = item;
				break;
			}
		}
		RegionObservedCombo.SelectedIndex = ((region.ObservedBy == 2375878709367000176L) ? 1 : 0);
		RegionShapePanel.Visibility = (region.IsPoint ? Visibility.Collapsed : Visibility.Visible);
		RegionPointPanel.Visibility = ((!region.IsPoint) ? Visibility.Collapsed : Visibility.Visible);
		if (region.IsPoint)
		{
			if (!RegionPointPosBox.IsKeyboardFocusWithin)
			{
				RegionPointPosBox.Text = FormatVector3(region.PointPos);
			}
			if (!RegionPointRadiusBox.IsKeyboardFocusWithin)
			{
				RegionPointRadiusBox.Text = region.PointRadius.ToString("F2", CultureInfo.InvariantCulture);
			}
			return;
		}
		if (!RegionCenterBox.IsKeyboardFocusWithin)
		{
			RegionCenterBox.Text = FormatVector3(RegionDocument.RegionCenter(region));
		}
		if (!RegionHeightBox.IsKeyboardFocusWithin)
		{
			RegionHeightBox.Text = RegionTreeDerive.MeasureHeight(region).ToString("F2", CultureInfo.InvariantCulture);
		}
		if (region.Corners.Count > 0)
		{
			_regionCornerIndex = Math.Clamp(_regionCornerIndex, 0, region.Corners.Count - 1);
			RegionCornerBrowseText.Text = $"Corner {_regionCornerIndex + 1} of {region.Corners.Count}";
			if (!RegionCornerBox.IsKeyboardFocusWithin)
			{
				RegionCornerBox.Text = FormatVector3(region.Corners[_regionCornerIndex]);
			}
		}
	}

	private void RegionNameBox_Commit(object sender, RoutedEventArgs e)
	{
		if (_updating)
		{
			return;
		}
		RegionDocument regionDoc = _regionDoc;
		if (regionDoc == null)
		{
			return;
		}
		TLOUSceneEditor.Core.RegionInfo region = regionDoc.SelectedRegion;
		if (region != null)
		{
			string newName = RegionNameBox.Text.Trim();
			if (newName.Length == 0 || newName == region.Name)
			{
				RegionNameBox.Text = region.Name;
			}
			else if (_regionDoc.Regions.Any((TLOUSceneEditor.Core.RegionInfo r) => r != region && r.Name == newName))
			{
				ThemedMessageBox.Show(Window.GetWindow(this), "A region named '" + newName + "' already exists.", "Rename");
				RegionNameBox.Text = region.Name;
			}
			else
			{
				TLOUSceneEditor.Core.RegionInfo before = _regionDoc.Snapshot(region);
				region.Name = newName;
				_regionDoc.CommitRegionEdit(region, before, "Rename region", geometryChanged: false);
			}
		}
	}

	private void RegionFamilyCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
	{
		if (_updating)
		{
			return;
		}
		RegionDocument regionDoc = _regionDoc;
		if (regionDoc == null)
		{
			return;
		}
		TLOUSceneEditor.Core.RegionInfo selectedRegion = regionDoc.SelectedRegion;
		if (selectedRegion != null && RegionFamilyCombo.SelectedItem is ComboBoxItem comboBoxItem)
		{
			RegionDocument.RegionFamily regionFamily = (RegionDocument.RegionFamily)comboBoxItem.Tag;
			if (regionFamily != RegionDocument.FamilyOf(selectedRegion))
			{
				TLOUSceneEditor.Core.RegionInfo before = _regionDoc.Snapshot(selectedRegion);
				RegionDocument.ApplyFamilyTags(selectedRegion, regionFamily);
				_regionDoc.CommitRegionEdit(selectedRegion, before, "Change region family", geometryChanged: false);
			}
		}
	}

	private void RegionObservedCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
	{
		if (_updating)
		{
			return;
		}
		RegionDocument regionDoc = _regionDoc;
		if (regionDoc == null)
		{
			return;
		}
		TLOUSceneEditor.Core.RegionInfo selectedRegion = regionDoc.SelectedRegion;
		if (selectedRegion != null)
		{
			ulong num = ((RegionObservedCombo.SelectedIndex == 1) ? 2375878709367000176uL : 5008278420455340480uL);
			if (num != selectedRegion.ObservedBy)
			{
				TLOUSceneEditor.Core.RegionInfo before = _regionDoc.Snapshot(selectedRegion);
				RegionDocument.SetObservedBy(selectedRegion, num);
				_regionDoc.CommitRegionEdit(selectedRegion, before, "Change region observer", geometryChanged: false);
			}
		}
	}

	private void RegionCenterBox_Commit(object sender, RoutedEventArgs e)
	{
		if (_updating)
		{
			return;
		}
		RegionDocument regionDoc = _regionDoc;
		if (regionDoc == null)
		{
			return;
		}
		TLOUSceneEditor.Core.RegionInfo selectedRegion = regionDoc.SelectedRegion;
		if (selectedRegion == null || selectedRegion.IsPoint)
		{
			return;
		}
		if (!TryParseVector3(RegionCenterBox.Text, out var value))
		{
			RebuildRegionSection();
			return;
		}
		Vector3 delta = value - RegionDocument.RegionCenter(selectedRegion);
		if (!(delta.LengthSquared() < 1E-12f))
		{
			TLOUSceneEditor.Core.RegionInfo before = _regionDoc.Snapshot(selectedRegion);
			_regionDoc.TranslateRegion(selectedRegion, delta);
			_regionDoc.CommitRegionEdit(selectedRegion, before, "Move region", geometryChanged: true);
		}
	}

	private void RegionHeightBox_Commit(object sender, RoutedEventArgs e)
	{
		if (_updating)
		{
			return;
		}
		RegionDocument regionDoc = _regionDoc;
		if (regionDoc == null)
		{
			return;
		}
		TLOUSceneEditor.Core.RegionInfo selectedRegion = regionDoc.SelectedRegion;
		if (selectedRegion != null && !selectedRegion.IsPoint)
		{
			if (!float.TryParse(RegionHeightBox.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out var result) || result <= 0f)
			{
				RebuildRegionSection();
			}
			else if (!(MathF.Abs(result - RegionTreeDerive.MeasureHeight(selectedRegion)) < 0.0001f))
			{
				TLOUSceneEditor.Core.RegionInfo before = _regionDoc.Snapshot(selectedRegion);
				_regionDoc.CommitRegionEdit(selectedRegion, before, "Resize region height", geometryChanged: true, result);
			}
		}
	}

	private void RegionCornerNext_Click(object sender, RoutedEventArgs e)
	{
		BrowseRegionCorner(1);
	}

	private void RegionCornerPrev_Click(object sender, RoutedEventArgs e)
	{
		BrowseRegionCorner(-1);
	}

	private void BrowseRegionCorner(int step)
	{
		RegionDocument regionDoc = _regionDoc;
		if (regionDoc != null)
		{
			TLOUSceneEditor.Core.RegionInfo selectedRegion = regionDoc.SelectedRegion;
			if (selectedRegion != null && !selectedRegion.IsPoint && selectedRegion.Corners.Count != 0)
			{
				int count = selectedRegion.Corners.Count;
				_regionCornerIndex = ((_regionCornerIndex + step) % count + count) % count;
				RebuildRegionSection();
			}
		}
	}

	private void RegionCornerBox_Commit(object sender, RoutedEventArgs e)
	{
		if (_updating)
		{
			return;
		}
		RegionDocument regionDoc = _regionDoc;
		if (regionDoc == null)
		{
			return;
		}
		TLOUSceneEditor.Core.RegionInfo selectedRegion = regionDoc.SelectedRegion;
		if (selectedRegion != null && !selectedRegion.IsPoint && _regionCornerIndex >= 0 && _regionCornerIndex < selectedRegion.Corners.Count)
		{
			if (!TryParseVector3(RegionCornerBox.Text, out var value))
			{
				RebuildRegionSection();
			}
			else if (!((value - selectedRegion.Corners[_regionCornerIndex]).LengthSquared() < 1E-12f))
			{
				TLOUSceneEditor.Core.RegionInfo before = _regionDoc.Snapshot(selectedRegion);
				selectedRegion.Corners[_regionCornerIndex] = value;
				_regionDoc.CommitRegionEdit(selectedRegion, before, "Edit region corner", geometryChanged: true);
			}
		}
	}

	private void RegionCornerAdd_Click(object sender, RoutedEventArgs e)
	{
		RegionDocument regionDoc = _regionDoc;
		if (regionDoc != null)
		{
			TLOUSceneEditor.Core.RegionInfo selectedRegion = regionDoc.SelectedRegion;
			if (selectedRegion != null && !selectedRegion.IsPoint && selectedRegion.Corners.Count >= 2)
			{
				TLOUSceneEditor.Core.RegionInfo before = _regionDoc.Snapshot(selectedRegion);
				int index = (_regionCornerIndex + 1) % selectedRegion.Corners.Count;
				Vector3 item = (selectedRegion.Corners[_regionCornerIndex] + selectedRegion.Corners[index]) * 0.5f;
				selectedRegion.Corners.Insert(_regionCornerIndex + 1, item);
				_regionCornerIndex++;
				_regionDoc.CommitRegionEdit(selectedRegion, before, "Add region corner", geometryChanged: true);
			}
		}
	}

	private void RegionCornerDelete_Click(object sender, RoutedEventArgs e)
	{
		RegionDocument regionDoc = _regionDoc;
		if (regionDoc == null)
		{
			return;
		}
		TLOUSceneEditor.Core.RegionInfo selectedRegion = regionDoc.SelectedRegion;
		if (selectedRegion == null || selectedRegion.IsPoint)
		{
			return;
		}
		if (selectedRegion.Corners.Count <= 3)
		{
			ThemedMessageBox.Show(Window.GetWindow(this), "A boundary polygon needs at least 3 corners.", "Delete Corner");
			return;
		}
		TLOUSceneEditor.Core.RegionInfo before = _regionDoc.Snapshot(selectedRegion);
		selectedRegion.Corners.RemoveAt(_regionCornerIndex);
		if (_regionCornerIndex >= selectedRegion.Corners.Count)
		{
			_regionCornerIndex = 0;
		}
		_regionDoc.CommitRegionEdit(selectedRegion, before, "Delete region corner", geometryChanged: true);
	}

	private void RegionPointPosBox_Commit(object sender, RoutedEventArgs e)
	{
		if (_updating)
		{
			return;
		}
		RegionDocument regionDoc = _regionDoc;
		if (regionDoc == null)
		{
			return;
		}
		TLOUSceneEditor.Core.RegionInfo selectedRegion = regionDoc.SelectedRegion;
		if (selectedRegion != null && selectedRegion.IsPoint)
		{
			if (!TryParseVector3(RegionPointPosBox.Text, out var value))
			{
				RebuildRegionSection();
			}
			else if (!((value - selectedRegion.PointPos).LengthSquared() < 1E-12f))
			{
				TLOUSceneEditor.Core.RegionInfo before = _regionDoc.Snapshot(selectedRegion);
				selectedRegion.PointPos = value;
				_regionDoc.CommitRegionEdit(selectedRegion, before, "Move region", geometryChanged: true);
			}
		}
	}

	private void RegionPointRadiusBox_Commit(object sender, RoutedEventArgs e)
	{
		if (_updating)
		{
			return;
		}
		RegionDocument regionDoc = _regionDoc;
		if (regionDoc == null)
		{
			return;
		}
		TLOUSceneEditor.Core.RegionInfo selectedRegion = regionDoc.SelectedRegion;
		if (selectedRegion != null && selectedRegion.IsPoint)
		{
			if (!float.TryParse(RegionPointRadiusBox.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out var result) || result <= 0f)
			{
				RebuildRegionSection();
			}
			else if (!(MathF.Abs(result - selectedRegion.PointRadius) < 0.0001f))
			{
				TLOUSceneEditor.Core.RegionInfo before = _regionDoc.Snapshot(selectedRegion);
				selectedRegion.PointRadius = result;
				_regionDoc.CommitRegionEdit(selectedRegion, before, "Resize region radius", geometryChanged: true);
			}
		}
	}

	private void RefreshClimbFields()
	{
		FeatureDocument featureDoc = _featureDoc;
		if (featureDoc == null)
		{
			return;
		}
		CoverEdge selectedEdge = featureDoc.SelectedEdge;
		if (selectedEdge != null && ClimbContentPanel.Visibility == Visibility.Visible)
		{
			bool updating = _updating;
			_updating = true;
			FeatureDbInfo features = _featureDoc.Features;
			int selectedEdgeIndex = _featureDoc.SelectedEdgeIndex;
			float value = (selectedEdge.P1 - selectedEdge.P0).Length();
			bool flag = (selectedEdge.Flags1 & 0x40) != 0;
			ClimbInfo.Text = $"Edge {selectedEdgeIndex} of {features.Edges.Count}  ·  {value:F2}m{(flag ? "  ·  closed loop" : "")}\nSource: {CoverEdge.SourceName(selectedEdge.Src)}{(selectedEdge.IsGenerated ? "  ·  read-only here" : "")}\nflags {selectedEdge.Flags0} {selectedEdge.Flags1} {selectedEdge.Flags2} {selectedEdge.Flags3}  ·  nf ({selectedEdge.NFace.X:0.###}, {selectedEdge.NFace.Z:0.###})";
			ClimbChainText.Text = ((selectedEdge.PrevIndex == ushort.MaxValue && selectedEdge.NextIndex == ushort.MaxValue) ? "Standalone (no chain)" : ("Chain: prev " + ((selectedEdge.PrevIndex == ushort.MaxValue) ? "-" : selectedEdge.PrevIndex.ToString()) + "  ·  next " + ((selectedEdge.NextIndex == ushort.MaxValue) ? "-" : selectedEdge.NextIndex.ToString())));
			if (!ClimbP0Box.IsKeyboardFocusWithin)
			{
				ClimbP0Box.Text = FormatVector3(selectedEdge.P0);
			}
			if (!ClimbP1Box.IsKeyboardFocusWithin)
			{
				ClimbP1Box.Text = FormatVector3(selectedEdge.P1);
			}
			if (!ClimbFlagsBox.IsKeyboardFocusWithin)
			{
				ClimbFlagsBox.Text = $"{selectedEdge.Flags0} {selectedEdge.Flags1} {selectedEdge.Flags2} {selectedEdge.Flags3}";
			}
			_updating = updating;
		}
	}

	private void ClimbNext_Click(object sender, RoutedEventArgs e)
	{
		BrowseClimbChain(forward: true);
	}

	private void ClimbPrev_Click(object sender, RoutedEventArgs e)
	{
		BrowseClimbChain(forward: false);
	}

	private void BrowseClimbChain(bool forward)
	{
		FeatureDocument featureDoc = _featureDoc;
		if (featureDoc == null)
		{
			return;
		}
		CoverEdge selectedEdge = featureDoc.SelectedEdge;
		if (selectedEdge != null)
		{
			ushort num = (forward ? selectedEdge.NextIndex : selectedEdge.PrevIndex);
			if (num != ushort.MaxValue)
			{
				_featureDoc.Select(num);
			}
		}
	}

	private void ClimbEndpoint_Commit(object sender, RoutedEventArgs e)
	{
		if (_updating || !(sender is TextBox textBox))
		{
			return;
		}
		FeatureDocument featureDoc = _featureDoc;
		if (featureDoc == null)
		{
			return;
		}
		CoverEdge selectedEdge = featureDoc.SelectedEdge;
		if (selectedEdge == null)
		{
			return;
		}
		if (!TryParseVector3(textBox.Text, out var value))
		{
			RefreshClimbFields();
			return;
		}
		bool flag = (string)textBox.Tag == "1";
		if (selectedEdge.IsGenerated)
		{
			RefreshClimbFields();
			return;
		}
		if (!((value - (flag ? selectedEdge.P1 : selectedEdge.P0)).LengthSquared() < 1E-12f))
		{
			FeatureDbInfo before = _featureDoc.Snapshot();
			_featureDoc.MoveEndpointWelded(_featureDoc.SelectedEdgeIndex, flag, value, notify: false);
			_featureDoc.CommitEdit(before, "Edit climb edge");
		}
	}

	private void ClimbFlags_Commit(object sender, RoutedEventArgs e)
	{
		if (_updating)
		{
			return;
		}
		FeatureDocument featureDoc = _featureDoc;
		if (featureDoc == null)
		{
			return;
		}
		CoverEdge selectedEdge = featureDoc.SelectedEdge;
		if (selectedEdge != null && selectedEdge.IsGenerated)
		{
			RefreshClimbFields();
			return;
		}
		if (selectedEdge != null)
		{
			string[] array = ClimbFlagsBox.Text.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
			if (array.Length != 4 || !byte.TryParse(array[0], out var result) || !byte.TryParse(array[1], out var result2) || !byte.TryParse(array[2], out var result3) || !byte.TryParse(array[3], out var result4))
			{
				RefreshClimbFields();
			}
			else if (result != selectedEdge.Flags0 || result2 != selectedEdge.Flags1 || result3 != selectedEdge.Flags2 || result4 != selectedEdge.Flags3)
			{
				FeatureDbInfo before = _featureDoc.Snapshot();
				selectedEdge.Flags0 = result;
				selectedEdge.Flags1 = result2;
				selectedEdge.Flags2 = result3;
				selectedEdge.Flags3 = result4;
				_featureDoc.CommitEdit(before, "Edit climb edge flags");
			}
		}
	}

	private void ClimbAdd_Click(object sender, RoutedEventArgs e)
	{
		if (_featureDoc == null)
		{
			return;
		}
		Vector3 focus = GetSpawnFocus?.Invoke() ?? Vector3.Zero;
		Action<Action> runGuarded = RunGuarded;
		if (runGuarded != null)
		{
			runGuarded(delegate
			{
				_featureDoc.AddEdge(focus);
			});
		}
		else
		{
			_featureDoc.AddEdge(focus);
		}
	}

	private void ClimbDelete_Click(object sender, RoutedEventArgs e)
	{
		FeatureDocument doc = _featureDoc;
		if (doc == null || doc.SelectedEdgeIndex < 0)
		{
			return;
		}
		int index = doc.SelectedEdgeIndex;
		Action<Action> runGuarded = RunGuarded;
		if (runGuarded != null)
		{
			runGuarded(delegate
			{
				doc.DeleteEdge(index);
			});
		}
		else
		{
			doc.DeleteEdge(index);
		}
	}

	private void RefreshLevelInfoSection()
	{
		if (_levelInfo == null)
		{
			LevelInfoPanel.Visibility = Visibility.Collapsed;
			return;
		}
		LevelInfoPanel.Visibility = Visibility.Visible;
		if (!LevelInfoNameBox.IsKeyboardFocusWithin)
		{
			LevelInfoNameBox.Text = _levelInfo.BlockLevelName;
		}
		if (!LevelInfoSidsBox.IsKeyboardFocusWithin)
		{
			LevelInfoSidsBox.Text = string.Join(", ", _levelInfo.Sids.Select(SidbaseManager.LookupSid));
		}
	}

	private void LevelInfoName_Commit(object sender, RoutedEventArgs e)
	{
		if (!_updating && _levelInfo != null)
		{
			string text = LevelInfoNameBox.Text.Trim();
			if (!(text == _levelInfo.BlockLevelName))
			{
				_levelInfo.BlockLevelName = text;
				_levelInfo.Dirty = true;
				Log.Info((text.Length > 0) ? ("Level info: block level name set to '" + text + "' (exports LEVEL_INFO_4).") : "Level info cleared (exports the minimal LEVEL_INFO_3 form).");
			}
		}
	}

	private void LevelInfoSids_Commit(object sender, RoutedEventArgs e)
	{
		if (_updating || _levelInfo == null)
		{
			return;
		}
		List<ulong> list = LevelInfoSidsBox.Text.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(SidHash.Sid).ToList();
		if (!list.SequenceEqual(_levelInfo.Sids))
		{
			_levelInfo.Sids.Clear();
			_levelInfo.Sids.AddRange(list);
			_levelInfo.Dirty = true;
			if (list.Count > 0 && _levelInfo.BlockLevelName.Length == 0)
			{
				Log.Warn("Level SIDs only export with a block level name set (they live in LEVEL_INFO_4).");
			}
			RefreshLevelInfoSection();
		}
	}

	private void RegionDeleteButton_Click(object sender, RoutedEventArgs e)
	{
		RegionDocument regionDoc = _regionDoc;
		if (regionDoc == null)
		{
			return;
		}
		TLOUSceneEditor.Core.RegionInfo region = regionDoc.SelectedRegion;
		if (region == null || !ThemedMessageBox.Confirm(Window.GetWindow(this), "Delete region '" + region.Name + "'? Ctrl+Z restores it.", "Delete Region", "Delete", "Cancel"))
		{
			return;
		}
		Action<Action> runGuarded = RunGuarded;
		if (runGuarded != null)
		{
			runGuarded(delegate
			{
				_regionDoc.DeleteRegion(region);
			});
		}
		else
		{
			_regionDoc.DeleteRegion(region);
		}
	}

	[DebuggerNonUserCode]
	[GeneratedCode("PresentationBuildTasks", "10.0.10.0")]
	public void InitializeComponent()
	{
		if (!_contentLoaded)
		{
			_contentLoaded = true;
			Uri resourceLocator = new Uri("/TLOUSceneEditor;component/ui/propertiespanel.xaml", UriKind.Relative);
			Application.LoadComponent(this, resourceLocator);
		}
	}

	[DebuggerNonUserCode]
	[GeneratedCode("PresentationBuildTasks", "10.0.10.0")]
	[EditorBrowsable(EditorBrowsableState.Never)]
	void IComponentConnector.Connect(int connectionId, object target)
	{
		switch (connectionId)
		{
		case 1:
			RootPanel = (StackPanel)target;
			break;
		case 2:
			EmptyHint = (TextBlock)target;
			break;
		case 3:
			LevelInfoPanel = (StackPanel)target;
			break;
		case 4:
			LevelInfoNameBox = (TextBox)target;
			LevelInfoNameBox.KeyDown += CommitOnEnter;
			LevelInfoNameBox.LostFocus += LevelInfoName_Commit;
			break;
		case 5:
			LevelInfoSidsBox = (TextBox)target;
			LevelInfoSidsBox.KeyDown += CommitOnEnter;
			LevelInfoSidsBox.LostFocus += LevelInfoSids_Commit;
			break;
		case 6:
			ContentPanel = (StackPanel)target;
			break;
		case 7:
			NameBox = (TextBox)target;
			NameBox.KeyDown += CommitOnEnter;
			NameBox.LostFocus += NameBox_Commit;
			break;
		case 8:
			ProcessTypeCombo = (ComboBox)target;
			ProcessTypeCombo.SelectionChanged += ProcessTypeCombo_SelectionChanged;
			break;
		case 9:
			ArtGroupBox = (TextBox)target;
			ArtGroupBox.KeyDown += CommitOnEnter;
			ArtGroupBox.LostFocus += ArtGroupBox_Commit;
			break;
		case 10:
			ParentCombo = (ComboBox)target;
			ParentCombo.SelectionChanged += ParentCombo_SelectionChanged;
			break;
		case 11:
			PositionEditor = (Vector3Editor)target;
			break;
		case 12:
			RotationEditor = (Vector3Editor)target;
			break;
		case 13:
			ScaleEditor = (Vector3Editor)target;
			break;
		case 14:
			AutoSpawnCheck = (CheckBox)target;
			AutoSpawnCheck.Click += Flag_Click;
			break;
		case 15:
			MultiSpawnCheck = (CheckBox)target;
			MultiSpawnCheck.Click += Flag_Click;
			break;
		case 16:
			PropertyListPanel = (StackPanel)target;
			break;
		case 17:
			AddPropertyCombo = (ComboBox)target;
			break;
		case 18:
			((Button)target).Click += AddProperty_Click;
			break;
		case 19:
			NotesBox = (TextBox)target;
			NotesBox.LostFocus += NotesBox_Commit;
			break;
		case 20:
			SidInfo = (TextBlock)target;
			break;
		case 21:
			NavContentPanel = (StackPanel)target;
			break;
		case 22:
			NavNameBox = (TextBox)target;
			NavNameBox.KeyDown += CommitOnEnter;
			NavNameBox.LostFocus += NavNameBox_Commit;
			break;
		case 23:
			NavMeshStats = (TextBlock)target;
			break;
		case 24:
			NavWorldPosBox = (TextBox)target;
			NavWorldPosBox.KeyDown += CommitOnEnter;
			NavWorldPosBox.LostFocus += NavWorldPosBox_Commit;
			break;
		case 25:
			NavEdgeBrowseRow = (DockPanel)target;
			break;
		case 26:
			((Button)target).Click += NavEdgeNext_Click;
			break;
		case 27:
			((Button)target).Click += NavEdgePrev_Click;
			break;
		case 28:
			NavEdgeBrowseText = (TextBlock)target;
			break;
		case 29:
			NavLinkBrowseRow = (DockPanel)target;
			break;
		case 30:
			((Button)target).Click += NavLinkNext_Click;
			break;
		case 31:
			((Button)target).Click += NavLinkPrev_Click;
			break;
		case 32:
			NavLinkBrowseText = (TextBlock)target;
			break;
		case 33:
			NavPolyHint = (TextBlock)target;
			break;
		case 34:
			NavPolyPanel = (StackPanel)target;
			break;
		case 35:
			NavPolyInfo = (TextBlock)target;
			break;
		case 36:
			NavVertexCountCombo = (ComboBox)target;
			NavVertexCountCombo.SelectionChanged += NavVertexCountCombo_SelectionChanged;
			break;
		case 37:
			NavOptionsBox = (TextBox)target;
			NavOptionsBox.KeyDown += CommitOnEnter;
			NavOptionsBox.LostFocus += NavOptionsBox_Commit;
			break;
		case 38:
			NavNeighborsBox = (TextBox)target;
			NavNeighborsBox.LostFocus += NavNeighborsBox_Commit;
			break;
		case 39:
			NavVertBox0 = (TextBox)target;
			NavVertBox0.KeyDown += CommitOnEnter;
			NavVertBox0.LostFocus += NavVertBox_Commit;
			break;
		case 40:
			NavVertBox1 = (TextBox)target;
			NavVertBox1.KeyDown += CommitOnEnter;
			NavVertBox1.LostFocus += NavVertBox_Commit;
			break;
		case 41:
			NavVertBox2 = (TextBox)target;
			NavVertBox2.KeyDown += CommitOnEnter;
			NavVertBox2.LostFocus += NavVertBox_Commit;
			break;
		case 42:
			NavVertBox3 = (TextBox)target;
			NavVertBox3.KeyDown += CommitOnEnter;
			NavVertBox3.LostFocus += NavVertBox_Commit;
			break;
		case 43:
			((Button)target).Click += NavSubdivide_Click;
			break;
		case 44:
			NavOptionSetInfo = (TextBlock)target;
			break;
		case 45:
			NavOptionListPanel = (StackPanel)target;
			break;
		case 46:
			NavEdgePanel = (StackPanel)target;
			break;
		case 47:
			NavEdgeInfo = (TextBlock)target;
			break;
		case 48:
			NavEdgeABox = (TextBox)target;
			NavEdgeABox.KeyDown += CommitOnEnter;
			NavEdgeABox.LostFocus += NavEdgeBox_Commit;
			break;
		case 49:
			NavEdgeBBox = (TextBox)target;
			NavEdgeBBox.KeyDown += CommitOnEnter;
			NavEdgeBBox.LostFocus += NavEdgeBox_Commit;
			break;
		case 50:
			NavEdgeSidABox = (TextBox)target;
			NavEdgeSidABox.KeyDown += CommitOnEnter;
			NavEdgeSidABox.LostFocus += NavEdgeSid_Commit;
			break;
		case 51:
			NavEdgeSidBBox = (TextBox)target;
			NavEdgeSidBBox.KeyDown += CommitOnEnter;
			NavEdgeSidBBox.LostFocus += NavEdgeSid_Commit;
			break;
		case 52:
			NavEdgeFlagCheck = (CheckBox)target;
			NavEdgeFlagCheck.Click += NavEdgeFlag_Click;
			break;
		case 53:
			((Button)target).Click += NavEdgeDelete_Click;
			break;
		case 54:
			NavLinkPanel = (StackPanel)target;
			break;
		case 55:
			NavLinkInfo = (TextBlock)target;
			break;
		case 56:
			((Button)target).Click += NavLinkSelectPoly_Click;
			break;
		case 57:
			NavLinkPartnerButton = (Button)target;
			NavLinkPartnerButton.Click += NavLinkPartner_Click;
			break;
		case 58:
			((Button)target).Click += NavLinkDelete_Click;
			break;
		case 59:
			NavEditNote = (TextBlock)target;
			break;
		case 60:
			RegionContentPanel = (StackPanel)target;
			break;
		case 61:
			RegionNameBox = (TextBox)target;
			RegionNameBox.KeyDown += CommitOnEnter;
			RegionNameBox.LostFocus += RegionNameBox_Commit;
			break;
		case 62:
			RegionStats = (TextBlock)target;
			break;
		case 63:
			RegionFamilyCombo = (ComboBox)target;
			RegionFamilyCombo.SelectionChanged += RegionFamilyCombo_SelectionChanged;
			break;
		case 64:
			RegionObservedCombo = (ComboBox)target;
			RegionObservedCombo.SelectionChanged += RegionObservedCombo_SelectionChanged;
			break;
		case 65:
			RegionShapePanel = (StackPanel)target;
			break;
		case 66:
			RegionCenterBox = (TextBox)target;
			RegionCenterBox.KeyDown += CommitOnEnter;
			RegionCenterBox.LostFocus += RegionCenterBox_Commit;
			break;
		case 67:
			RegionHeightBox = (TextBox)target;
			RegionHeightBox.KeyDown += CommitOnEnter;
			RegionHeightBox.LostFocus += RegionHeightBox_Commit;
			break;
		case 68:
			((Button)target).Click += RegionCornerNext_Click;
			break;
		case 69:
			((Button)target).Click += RegionCornerPrev_Click;
			break;
		case 70:
			RegionCornerBrowseText = (TextBlock)target;
			break;
		case 71:
			RegionCornerBox = (TextBox)target;
			RegionCornerBox.KeyDown += CommitOnEnter;
			RegionCornerBox.LostFocus += RegionCornerBox_Commit;
			break;
		case 72:
			((Button)target).Click += RegionCornerAdd_Click;
			break;
		case 73:
			((Button)target).Click += RegionCornerDelete_Click;
			break;
		case 74:
			RegionPointPanel = (StackPanel)target;
			break;
		case 75:
			RegionPointPosBox = (TextBox)target;
			RegionPointPosBox.KeyDown += CommitOnEnter;
			RegionPointPosBox.LostFocus += RegionPointPosBox_Commit;
			break;
		case 76:
			RegionPointRadiusBox = (TextBox)target;
			RegionPointRadiusBox.KeyDown += CommitOnEnter;
			RegionPointRadiusBox.LostFocus += RegionPointRadiusBox_Commit;
			break;
		case 77:
			((Button)target).Click += RegionDeleteButton_Click;
			break;
		case 78:
			ClimbContentPanel = (StackPanel)target;
			break;
		case 79:
			ClimbInfo = (TextBlock)target;
			break;
		case 80:
			((Button)target).Click += ClimbNext_Click;
			break;
		case 81:
			((Button)target).Click += ClimbPrev_Click;
			break;
		case 82:
			ClimbChainText = (TextBlock)target;
			break;
		case 83:
			ClimbP0Box = (TextBox)target;
			ClimbP0Box.KeyDown += CommitOnEnter;
			ClimbP0Box.LostFocus += ClimbEndpoint_Commit;
			break;
		case 84:
			ClimbP1Box = (TextBox)target;
			ClimbP1Box.KeyDown += CommitOnEnter;
			ClimbP1Box.LostFocus += ClimbEndpoint_Commit;
			break;
		case 85:
			ClimbFlagsBox = (TextBox)target;
			ClimbFlagsBox.KeyDown += CommitOnEnter;
			ClimbFlagsBox.LostFocus += ClimbFlags_Commit;
			break;
		case 86:
			((Button)target).Click += ClimbAdd_Click;
			break;
		case 87:
			((Button)target).Click += ClimbDelete_Click;
			break;
		default:
			_contentLoaded = true;
			break;
		}
	}
}
