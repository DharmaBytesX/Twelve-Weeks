using System;
using System.CodeDom.Compiler;
using System.Collections;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Threading;
using Egodystonic.TinyFFR;
using Egodystonic.TinyFFR.Rendering;
using Egodystonic.TinyFFR.World;
using Egodystonic.TinyFFR.Wpf;
using Microsoft.Win32;
using TLOUSceneEditor.Core;
using TLOUSceneEditor.Editing;
using TLOUSceneEditor.UI;
using TLOUSceneEditor.Viewport;

namespace TLOUSceneEditor;

public partial class MainWindow : Window, IComponentConnector, IStyleConnector
{
	private readonly EditorDocument _document = new EditorDocument();

	private readonly EditorSettings _settings = EditorSettings.Load();

	private readonly NavMeshDocument _navDoc = new NavMeshDocument();

	private readonly ObservableCollection<NavMeshRow> _navRows = new ObservableCollection<NavMeshRow>();

	private readonly Dictionary<NavMeshInfo, NavMeshRow> _navRowsByMesh = new Dictionary<NavMeshInfo, NavMeshRow>();

	private bool _syncingNavSelection;

	private readonly RegionDocument _regionDoc = new RegionDocument();

	private readonly FeatureDocument _featureDoc = new FeatureDocument();

	private LevelInfo _levelInfo = new LevelInfo();

	private readonly ObservableCollection<RegionRow> _regionRows = new ObservableCollection<RegionRow>();

	private readonly Dictionary<RegionInfo, RegionRow> _regionRowsByRegion = new Dictionary<RegionInfo, RegionRow>();

	private bool _syncingRegionSelection;

	private ViewportHost? _viewport;

	private ArtGroupBrowserWindow? _artGroupBrowser;

	private readonly ObservableCollection<OutlinerRow> _rows = new ObservableCollection<OutlinerRow>();

	private readonly Dictionary<Spawner, OutlinerRow> _rowsBySpawner = new Dictionary<Spawner, OutlinerRow>();

	private ICollectionView? _rowsView;

	private bool _syncingOutlinerSelection;

	private OutlinerRow? _dragPressRow;

	private Point _dragPressPosition;

	private bool _generationRunning;

	internal MenuItem RecentMenu;

	internal MenuItem UndoMenuItem;

	internal MenuItem RedoMenuItem;

	internal Button MoveButton;

	internal Button RotateButton;

	internal Button ScaleButton;

	internal Button SnapButton;

	internal Button LabelsButton;

	internal Button NavMeshButton;

	internal Button RegionsButton;

	internal Button CoverButton;

	internal TextBox SearchBox;

	internal TextBlock OutlinerEmptyHint;

	internal ListBox OutlinerList;

	internal GroupBox NavPanel;

	internal TextBlock NavPanelSummary;

	internal ListBox NavMeshList;

	internal GroupBox RegionPanel;

	internal TextBlock RegionPanelSummary;

	internal ListBox RegionList;

	internal TinyFfrSceneView SceneView;

	internal Border ControlsPanel;

	internal Grid ControlsGrid;

	internal PropertiesPanel Properties;

	internal Grid GenerationOverlay;

	internal TextBlock GenerationDetail;

	internal TextBlock GenerationStep;

	internal TextBlock StatusText;

	internal TextBlock CountText;

	internal TextBlock CameraText;

	private bool _contentLoaded;

	public MainWindow()
	{
		Log.InitFileLog(AppPaths.LogDirectory);
		Log.Phase("startup: MainWindow constructor (InitializeComponent next)");
		InitializeComponent();
		Log.Phase("startup: InitializeComponent done");
		Log.StatusChanged += delegate(string message, bool isError)
		{
			base.Dispatcher.BeginInvoke((Action)delegate
			{
				StatusText.Text = message;
				StatusText.Foreground = (isError ? Brushes.IndianRed : ((Brush)FindResource("Brush.TextSecondary")));
			});
		};
	}

	private void Window_Loaded(object sender, RoutedEventArgs e)
	{
		ProcessTypeColors.SetOverrides(_settings.ProcessTypeColors);
		SidbaseManager.Init(AppPaths.SidbasePath);
		LookDictionaries.InitLook2Map(AppPaths.Look2MapPath);
		LookDictionaries.InitActorDict(AppPaths.ActorDictPath);
		EnsureDictionariesAsync();
		BuildUnityLayout();
		InitializeViewport();
		Properties.Attach(_document);
		Properties.AttachTransformEditors();
		Properties.AttachNav(_navDoc);
		_navDoc.AttachUndo(_document.Undo);
		_navDoc.MeshesReset += OnNavMeshesReset;
		_navDoc.SelectionChanged += OnNavSelectionChangedUi;
		_navDoc.StructureChanged += OnNavMeshEdited;
		_navDoc.PolyDataChanged += OnNavMeshEdited;
		NavMeshList.ItemsSource = _navRows;
		Properties.AttachRegions(_regionDoc);
		Properties.AttachFeatures(_featureDoc);
		Properties.RunGuarded = RunWithTicksSuspended;
		SetUpUnity();
		Properties.GetSpawnFocus = () => _viewport?.GetSpawnPosition() ?? Vector3.Zero;
		Properties.SetLevelInfo(_levelInfo);
		_featureDoc.AttachUndo(_document.Undo);
		_featureDoc.SelectionChanged += UpdateCounts;
		_regionDoc.AttachUndo(_document.Undo);
		_regionDoc.RegionsReset += OnRegionsReset;
		_regionDoc.SelectionChanged += OnRegionSelectionChangedUi;
		_regionDoc.RegionDataChanged += OnRegionEdited;
		RegionList.ItemsSource = _regionRows;
		_document.SpawnerAdded += OnSpawnerAddedToTree;
		_document.SpawnerRemoved += OnSpawnerRemovedFromTree;
		_document.SpawnerChanged += OnSpawnerChangedInTree;
		_document.SelectionChanged += OnDocumentSelectionChanged;
		_document.SceneReset += OnSceneResetTree;
		_document.Undo.Changed += UpdateEditMenu;
		base.PreviewKeyDown += Window_PreviewKeyDown;
		_rowsView = CollectionViewSource.GetDefaultView(_rows);
		_rowsView.Filter = RowMatchesSearch;
		OutlinerList.ItemsSource = _rowsView;
		UpdateRecentMenu();
		UpdateToolButtons();
		UpdateEditMenu();
		UpdateCounts();
		Log.Info("Ready.");
		foreach (string startupPackage in App.StartupPackages)
		{
			LoadPackageFile(startupPackage);
		}
		base.Dispatcher.BeginInvoke(DispatcherPriority.Background, (Func<double>)(() => base.Opacity = 1.0));
	}

	private void RunWithTicksSuspended(Action action)
	{
		if (_viewport == null)
		{
			action();
			return;
		}
		_viewport.SuspendTicking();
		try
		{
			action();
		}
		finally
		{
			App.RepaintAllVisuals();
			base.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, (Action)delegate
			{
				_viewport.ResumeTicking();
			});
		}
	}

	protected override void OnSourceInitialized(EventArgs e)
	{
		base.OnSourceInitialized(e);
		if (!(PresentationSource.FromVisual(this) is HwndSource hwndSource))
		{
			return;
		}
		hwndSource.AddHook(delegate(nint hwnd, int msg, nint wParam, nint lParam, ref bool handled)
		{
			switch (msg)
			{
			case 561:
				_viewport?.SuspendTicking();
				break;
			case 562:
				if (_viewport != null)
				{
					base.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, (Action)delegate
					{
						_viewport.ResumeTicking();
					});
				}
				break;
			}
			return IntPtr.Zero;
		});
	}

	/// <summary>Resolves the configured backend to "OpenGl", "Vulkan", "Auto" (TinyFFR recommended) or "Disabled".</summary>
	private static string ResolveBackend(EditorSettings settings)
	{
		string text = (settings.RendererApi ?? "Auto").Trim();
		if (string.Equals(text, "Disabled", StringComparison.OrdinalIgnoreCase))
		{
			return "Disabled";
		}
		if (string.Equals(text, "Vulkan", StringComparison.OrdinalIgnoreCase))
		{
			return "Vulkan";
		}
		if (string.Equals(text, "OpenGl", StringComparison.OrdinalIgnoreCase) || string.Equals(text, "OpenGL", StringComparison.OrdinalIgnoreCase) || string.Equals(text, "GL", StringComparison.OrdinalIgnoreCase))
		{
			return "OpenGl";
		}
		// "Auto": safe mode picks OpenGL (the Vulkan path is the one that took the driver down), otherwise TinyFFR's recommendation.
		if (!settings.SafeMode)
		{
			return "Auto";
		}
		return "OpenGl";
	}

	private void InitializeViewport()
	{
		string path = Path.Combine(AppPaths.BaseDirectory, "viewport-init.attempt");
		Log.Phase("startup: InitializeViewport entered");
		if (string.Equals(_settings.RendererApi, "Disabled", StringComparison.OrdinalIgnoreCase))
		{
			Log.Warn("3D viewport is disabled (Settings > Renderer, or editor-settings.json RendererApi).");
			return;
		}
		if (File.Exists(path))
		{
			// The previous startup never reached "renderer stable" (hard crash, driver reset or killed in renderer init).
			string text = "";
			try
			{
				text = File.ReadAllText(path).Trim();
			}
			catch (IOException)
			{
			}
			try
			{
				File.Delete(path);
			}
			catch (IOException)
			{
			}
			_settings.RendererCrashCount++;
			string text2 = (text.Split('|').FirstOrDefault() ?? "").Trim();
			Log.Error($"Renderer did not complete the previous startup (backend '{text2}', crash count {_settings.RendererCrashCount}). Last phase: see logs\\last-phase.prev.txt / logs\\editor.prev.log.");
			_settings.SafeMode = true;
			if (_settings.RendererCrashCount >= 2)
			{
				_settings.RendererApi = "Disabled";
				_settings.Save();
				ThemedMessageBox.Show(this, "The 3D renderer failed on two startups in a row (OpenGL and Vulkan), so the 3D viewport is now disabled. Everything else still works.\n\nPlease send logs\\editor.prev.log and logs\\last-phase.prev.txt (next to the editor) so the failing step can be identified.\n\nTo retry later set RendererApi back to \"Auto\" in editor-settings.json (or Tools > Settings > Renderer).", "3D Viewport Disabled");
				return;
			}
			_settings.RendererApi = (string.Equals(text2, "OpenGl", StringComparison.OrdinalIgnoreCase) ? "Vulkan" : "OpenGl");
			_settings.Save();
			Log.Warn("Trying the other backend this time: " + _settings.RendererApi + " (safe mode forced on).");
		}
		string backend = ResolveBackend(_settings);
		Log.Phase($"startup: backend resolved to {backend}");
		List<GpuDiagnostics.AdapterInfo> adapters = GpuDiagnostics.LogEnvironment(_settings, backend);
		if (backend == "Vulkan" || backend == "Auto")
		{
			if (!NativeLibrary.TryLoad("vulkan-1.dll", out var handle))
			{
				if (backend == "Vulkan")
				{
					Log.Error("No Vulkan runtime (vulkan-1.dll) found - the installed graphics driver does not provide Vulkan.");
					_settings.RendererApi = "OpenGl";
					_settings.Save();
					backend = "OpenGl";
					Log.Warn("Falling back to the OpenGL backend.");
				}
			}
			else
			{
				NativeLibrary.Free(handle);
			}
		}
		if (_settings.PreferRealGpu)
		{
			GpuDiagnostics.PreferRealGpu(adapters, backend);
		}
		if (backend == "Vulkan" || backend == "Auto")
		{
			Environment.SetEnvironmentVariable("VK_LOADER_LAYERS_DISABLE", "~implicit~");
		}
		RenderingBackendApi renderingApi = backend switch
		{
			"Vulkan" => RenderingBackendApi.Vulkan,
			"OpenGl" => RenderingBackendApi.OpenGl,
			_ => RenderingBackendApi.SystemRecommended,
		};
		try
		{
			File.WriteAllText(path, backend + "|" + DateTime.Now.ToString("HH:mm:ss"));
		}
		catch (Exception ex2)
		{
			Log.Warn("Could not write the renderer attempt marker: " + ex2.Message);
		}
		try
		{
			Log.Phase($"startup: initialising 3D viewport ({backend}, safe mode {(_settings.SafeMode ? "ON" : "off")})");
			_viewport = new ViewportHost(_document, _settings);
			_viewport.RendererStable += delegate
			{
				// the first frames rendered without a hang/crash: the init marker is no longer needed
				try
				{
					File.Delete(path);
				}
				catch (IOException)
				{
				}
				if (_settings.RendererCrashCount != 0)
				{
					_settings.RendererCrashCount = 0;
					_settings.Save();
				}
			};
			_viewport.MapGeometryCompleted += delegate
			{
				_viewport?.FrameAll();
				UpdateCounts();
			};
			_viewport.Initialize(SceneView, renderingApi);
			Log.Phase("startup: viewport Initialize returned; attaching nav/regions/features");
			_viewport.AttachNavMeshes(_navDoc);
			_viewport.AttachRegions(_regionDoc);
			_viewport.AttachFeatures(_featureDoc);
			_viewport.CameraMoved += UpdateCameraStatus;
			if (_settings.ShowNameLabels)
			{
				_viewport.ApplyLabelSettings();
			}
			Log.Phase("startup: 3D viewport ready (waiting for first frames)");
		}
		catch (Exception ex3)
		{
			Log.Error("Failed to initialise the 3D viewport: " + ex3);
			try
			{
				_viewport?.Dispose();
			}
			catch
			{
			}
			_viewport = null;
			try
			{
				File.Delete(path);
			}
			catch (IOException)
			{
			}
			ThemedMessageBox.Show(this, "The 3D viewport failed to initialise:\n\n" + ex3.Message + "\n\nIf this mentions a missing DLL, install the Microsoft Visual C++ x64 redistributable and update your GPU drivers.", "Viewport Error");
		}
	}

	private void Window_Closing(object sender, CancelEventArgs e)
	{
		try
		{
			File.Delete(Path.Combine(AppPaths.BaseDirectory, "viewport-init.attempt"));
		}
		catch (IOException)
		{
		}
		Log.Info("Window closing (clean exit).");
		_settings.Save();
		ArtGroupBrowserWindow artGroupBrowser = _artGroupBrowser;
		if (artGroupBrowser != null && artGroupBrowser.IsLoaded)
		{
			_artGroupBrowser.Close();
		}
		SceneView.Compositor = null;
		_viewport?.Dispose();
	}

	private Task EnsureDictionariesAsync()
	{
		bool flag = !File.Exists(AppPaths.ActorDictPath);
		bool flag2 = !File.Exists(AppPaths.Look2MapPath);
		if (!flag && !flag2)
		{
			return Task.CompletedTask;
		}
		return RunDictionaryGenerationAsync(flag, flag2, interactive: false);
	}

	private async Task RunDictionaryGenerationAsync(bool generateActorDict, bool generateLook2, bool interactive)
	{
		if (_generationRunning)
		{
			return;
		}
		if (!Ndarc.IsAvailable)
		{
			if (interactive)
			{
				ThemedMessageBox.Show(this, "ndarc.dll could not be loaded (it ships inside the exe or next to it).", "Dictionaries");
			}
			else
			{
				Log.Warn("Art-group dictionaries are missing and ndarc.dll could not be loaded, so they cannot be generated.");
			}
			return;
		}
		if (!_settings.GameDirectoryIsValid)
		{
			if (interactive)
			{
				ThemedMessageBox.Show(this, "The game directory is not set or does not exist:\n" + ((_settings.GameDirectory.Length > 0) ? _settings.GameDirectory : "(not set)") + "\n\nSet it via Tools > Set Game Directory first.", "Dictionaries");
				return;
			}
			if (!ThemedMessageBox.Confirm(this, "The editor needs your The Last of Us Part II install folder to generate the art-group dictionaries (a one-time step).\n\nSelect it now?", "Game Directory", "Select Folder...", "Later") || !PromptForGameDirectory() || !_settings.GameDirectoryIsValid)
			{
				Log.Warn("Art-group dictionaries are missing. Set the game directory (Tools menu) to generate them.");
				return;
			}
		}
		_generationRunning = true;
		GenerationOverlay.Visibility = Visibility.Visible;
		try
		{
			if (generateActorDict)
			{
				GenerationDetail.Text = "Building the actor dictionary from the game's psarc archives. This runs once and can take several minutes.";
				int value = await Task.Run(() => DictionaryGenerators.BuildActorPackageIndex(_settings.GameDirectoryMain, AppPaths.ActorDictPath, Progress));
				LookDictionaries.InitActorDict(AppPaths.ActorDictPath);
				Log.Info($"Actor dictionary generated ({value} packages).");
			}
			if (generateLook2)
			{
				GenerationDetail.Text = "Building the look2 dictionary from the game's DC binaries.";
				int value2 = await Task.Run(() => DictionaryGenerators.BuildLook2Map(_settings.GameDirectoryMain, AppPaths.Look2MapPath, Progress));
				LookDictionaries.InitLook2Map(AppPaths.Look2MapPath);
				Log.Info($"Look2 dictionary generated ({value2} looks).");
			}
			Log.Info("Art-group dictionaries ready.");
			_viewport?.ClearArtGroupMeshCache();
			if (interactive)
			{
				ThemedMessageBox.Show(this, "Dictionary generation finished.", "Dictionaries");
			}
		}
		catch (Exception ex)
		{
			Log.Error("Dictionary generation failed: " + ex.Message);
			ThemedMessageBox.Show(this, "Dictionary generation failed:\n\n" + ex.Message, "Dictionaries");
		}
		finally
		{
			GenerationOverlay.Visibility = Visibility.Collapsed;
			_generationRunning = false;
		}
		void Progress(string message)
		{
			base.Dispatcher.BeginInvoke((Func<string>)(() => GenerationStep.Text = message));
		}
	}

	private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
	{
		if (_viewport?.CameraController?.IsFlying == true)
		{
			// RMB fly mode owns W/A/S/D/Q/E/Shift: do not trigger tool hotkeys
			e.Handled = true;
			return;
		}
		IInputElement focusedElement = Keyboard.FocusedElement;
		if ((focusedElement is TextBox || focusedElement is ComboBox || focusedElement is ComboBoxItem || focusedElement is MenuItem) ? true : false)
		{
			return;
		}
		if (DesignKeyDown(e))   // design tools: Geometry / Collision mode keys first (MainWindow.DesignTools.cs)
		{
			e.Handled = true;
			return;
		}
		if (UnityManKeyDown(e))   // Unity manual pass: rebindable shortcut registry first (MainWindow.UnityMan.cs)
		{
			e.Handled = true;
			return;
		}
		if (UnityPreviewKeyDown(e))
		{
			e.Handled = true;
			return;
		}
		ViewportHost? viewport = _viewport;
		if (viewport != null && viewport.IsDragging)
		{
			return;
		}
		bool flag = Keyboard.Modifiers.HasFlag(ModifierKeys.Control);
		switch (e.Key)
		{
		case Key.W:
			if (!flag)
			{
				SetMode(GizmoMode.Translation);
				e.Handled = true;
			}
			break;
		case Key.E:
			if (!flag)
			{
				SetMode(GizmoMode.Rotation);
				e.Handled = true;
			}
			else if (flag)
			{
				ExportPackage_Click(this, null);
				e.Handled = true;
			}
			break;
		case Key.R:
			if (!flag)
			{
				SetMode(GizmoMode.Scaling);
				e.Handled = true;
			}
			break;
		case Key.G:
			if (!flag)
			{
				ToggleSnapping();
				e.Handled = true;
			}
			break;
		case Key.Escape:
			_document.Select(null);
			_navDoc.Select(null);
			_regionDoc.Select(null);
			_featureDoc.Select(-1);
			e.Handled = true;
			break;
		case Key.F:
			if (!flag)
			{
				Frame_Click(this, null);
				e.Handled = true;
			}
			break;
		case Key.Delete:
			Delete_Click(this, null);
			e.Handled = true;
			break;
		case Key.D:
			if (flag)
			{
				Duplicate_Click(this, null);
				e.Handled = true;
			}
			break;
		case Key.I:
			if (flag)
			{
				ImportPackage_Click(this, null);
				e.Handled = true;
			}
			break;
		case Key.Z:
			if (flag)
			{
				Undo_Click(this, null);
				e.Handled = true;
			}
			break;
		case Key.Y:
			if (flag)
			{
				Redo_Click(this, null);
				e.Handled = true;
			}
			break;
		case Key.A:
			if (flag)
			{
				_document.SelectMany((from r in _rows.Where(RowMatchesSearch)
					select r.Spawner).ToList());
				e.Handled = true;
			}
			break;
		case Key.C:
			if (flag)
			{
				CopySelection_Click(this, null);
				e.Handled = true;
			}
			break;
		case Key.V:
			if (flag)
			{
				PasteSpawners_Click(this, null);
				e.Handled = true;
			}
			break;
		case Key.End:
			DropToGround_Click(this, null);
			e.Handled = true;
			break;
		case Key.Home:
			MoveToView_Click(this, null);
			e.Handled = true;
			break;
		}
	}

	private void SetMode(GizmoMode mode)
	{
		if (_viewport != null)
		{
			_viewport.Mode = mode;
		}
		UpdateToolButtons();
	}

	private void ToggleSnapping()
	{
		_settings.SnappingEnabled = !_settings.SnappingEnabled;
		_viewport?.ApplySnapping();
		UpdateToolButtons();
		Log.Info("Snapping " + (_settings.SnappingEnabled ? "enabled" : "disabled"));
	}

	private void UpdateToolButtons()
	{
		GizmoMode gizmoMode = _viewport?.Mode ?? GizmoMode.Translation;
		MoveButton.Tag = ((gizmoMode == GizmoMode.Translation) ? "Active" : null);
		RotateButton.Tag = ((gizmoMode == GizmoMode.Rotation) ? "Active" : null);
		ScaleButton.Tag = ((gizmoMode == GizmoMode.Scaling) ? "Active" : null);
		SnapButton.Tag = (_settings.SnappingEnabled ? "Active" : null);
		LabelsButton.Tag = (_settings.ShowNameLabels ? "Active" : null);
		NavMeshButton.Tag = (_settings.ShowNavMeshes ? "Active" : null);
		RegionsButton.Tag = (_settings.ShowRegions ? "Active" : null);
		CoverButton.Tag = (_settings.ShowCover ? "Active" : null);
		UpdateUnityToolbar();
	}

	private void MoveMode_Click(object sender, RoutedEventArgs e)
	{
		SetMode(GizmoMode.Translation);
	}

	private void RotateMode_Click(object sender, RoutedEventArgs e)
	{
		SetMode(GizmoMode.Rotation);
	}

	private void ScaleMode_Click(object sender, RoutedEventArgs e)
	{
		SetMode(GizmoMode.Scaling);
	}

	private void Snap_Click(object sender, RoutedEventArgs e)
	{
		ToggleSnapping();
	}

	private LevelHierarchyPanel? _hierarchy;

	/// <summary>Adds the code-built LEVEL HIERARCHY panel to the sidebar (below the nav mesh / region panels), or a floating tool window if the sidebar layout is not a stack/grid/dock panel.</summary>
	private void SetUpLevelHierarchy()
	{
		try
		{
			_hierarchy = new LevelHierarchyPanel();
			_hierarchy.Attach(_viewport, _document, _navDoc, _regionDoc, _featureDoc);
			DependencyObject parent = RegionPanel.Parent;
			if (parent is StackPanel stack)
			{
				stack.Children.Add(_hierarchy);
			}
			else if (parent is DockPanel dock)
			{
				DockPanel.SetDock(_hierarchy, Dock.Bottom);
				dock.Children.Insert(0, _hierarchy);
			}
			else if (parent is Grid grid && grid.RowDefinitions.Count > 0)
			{
				grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
				Grid.SetRow(_hierarchy, grid.RowDefinitions.Count - 1);
				Grid.SetColumn(_hierarchy, Grid.GetColumn(RegionPanel));
				grid.Children.Add(_hierarchy);
			}
			else
			{
				Window floating = new Window
				{
					Title = "Level Hierarchy",
					Owner = this,
					Width = 360,
					Height = 560,
					Content = new ScrollViewer { Content = _hierarchy, VerticalScrollBarVisibility = ScrollBarVisibility.Auto },
					ShowInTaskbar = false,
					WindowStartupLocation = WindowStartupLocation.Manual,
					Left = Left + 20,
					Top = Top + 120
				};
				floating.Resources.MergedDictionaries.Add(Resources);
				floating.Show();
				Log.Info("Level hierarchy opened as a floating window (sidebar parent is " + (parent?.GetType().Name ?? "null") + ").");
			}
			Log.Info("Level hierarchy panel ready (sidebar parent: " + (parent?.GetType().Name ?? "null") + ").");
		}
		catch (Exception ex)
		{
			Log.Error("Could not create the level hierarchy panel: " + ex.Message);
		}
	}

	private void FocusSelection_Click(object sender, RoutedEventArgs e)
	{
		_viewport?.FrameSelected();
	}

	private void Frame_Click(object sender, RoutedEventArgs e)
	{
		if (_document.Selected != null || _viewport?.SelectedMapItem != null)
		{
			_viewport?.FrameSelected();
		}
		else
		{
			_viewport?.FrameAll();
		}
	}

	private void OnSpawnerAddedToTree(Spawner spawner)
	{
		Log.Phase("add: outliner row");
		OutlinerRow row = new OutlinerRow(spawner);
		_rowsBySpawner[spawner] = row;
		WithSelectionGuard(delegate
		{
			_rows.Add(row);
		});
		UpdateOutlinerHint();
		UpdateCounts();
	}

	private void OnSpawnerRemovedFromTree(Spawner spawner)
	{
		if (_rowsBySpawner.Remove(spawner, out OutlinerRow row))
		{
			WithSelectionGuard(delegate
			{
				_rows.Remove(row);
			});
			if (_dragPressRow == row)
			{
				_dragPressRow = null;
			}
		}
		UpdateOutlinerHint();
		UpdateCounts();
	}

	private void WithSelectionGuard(Action action)
	{
		bool syncingOutlinerSelection = _syncingOutlinerSelection;
		_syncingOutlinerSelection = true;
		try
		{
			action();
		}
		finally
		{
			_syncingOutlinerSelection = syncingOutlinerSelection;
		}
	}

	private void SyncListSelectionFromDocument()
	{
		WithSelectionGuard(delegate
		{
			OutlinerList.SelectedItems.Clear();
			foreach (Spawner item in _document.Selection)
			{
				if (_rowsBySpawner.TryGetValue(item, out OutlinerRow value) && RowMatchesSearch(value))
				{
					OutlinerList.SelectedItems.Add(value);
				}
			}
		});
	}

	private void OnSpawnerChangedInTree(Spawner spawner)
	{
		if (_rowsBySpawner.TryGetValue(spawner, out OutlinerRow value))
		{
			value.Refresh();
		}
	}

	private void OnSceneResetTree()
	{
		WithSelectionGuard(delegate
		{
			_rows.Clear();
		});
		_rowsBySpawner.Clear();
		_dragPressRow = null;
		Properties.Rebuild();
		UpdateOutlinerHint();
		UpdateCounts();
	}

	private void OutlinerList_SelectionChanged(object sender, SelectionChangedEventArgs e)
	{
		if (_syncingOutlinerSelection)
		{
			return;
		}
		_syncingOutlinerSelection = true;
		try
		{
			List<Spawner> source = (from r in OutlinerList.SelectedItems.OfType<OutlinerRow>()
				select r.Spawner).ToList();
			OutlinerRow value;
			List<Spawner> hiddenSelected = _document.Selection.Where((Spawner s) => !_rowsBySpawner.TryGetValue(s, out value) || !RowMatchesSearch(value)).ToList();
			List<Spawner> list = hiddenSelected.Concat(source.Where((Spawner s) => !hiddenSelected.Contains(s))).ToList();
			if (list.Count == 0)
			{
				_document.Select(null);
				return;
			}
			Spawner spawner = ((Keyboard.FocusedElement as ListBoxItem)?.DataContext as OutlinerRow)?.Spawner ?? e.AddedItems.OfType<OutlinerRow>().LastOrDefault()?.Spawner;
			if (spawner == null || !list.Contains(spawner))
			{
				Spawner? spawner2;
				if (_document.Selected == null || !list.Contains(_document.Selected))
				{
					spawner2 = list[list.Count - 1];
				}
				else
				{
					spawner2 = _document.Selected;
				}
				spawner = spawner2;
			}
			_document.SelectMany(list, spawner);
		}
		finally
		{
			_syncingOutlinerSelection = false;
		}
	}

	private void OnDocumentSelectionChanged(Spawner? primary)
	{
		if (_document.Selection.Count > 0)
		{
			_navDoc.Select(null);
			_regionDoc.Select(null);
		}
		if (!_syncingOutlinerSelection)
		{
			SyncListSelectionFromDocument();
			if (primary != null && _rowsBySpawner.TryGetValue(primary, out OutlinerRow value) && RowMatchesSearch(value))
			{
				OutlinerList.ScrollIntoView(value);
			}
		}
		UpdateCounts();
	}

	private void OutlinerItem_PreviewMouseRightButtonDown(object sender, MouseButtonEventArgs e)
	{
		if (sender is ListBoxItem { DataContext: OutlinerRow dataContext } listBoxItem)
		{
			listBoxItem.Focus();
			Spawner spawner = dataContext.Spawner;
			if (!_document.Selection.Contains(spawner))
			{
				_document.Select(spawner);
			}
			else if (_document.Selected != spawner)
			{
				_document.SelectMany(_document.Selection.ToList(), spawner);
			}
		}
	}

	private void OutlinerItem_MouseDoubleClick(object sender, MouseButtonEventArgs e)
	{
		if (Keyboard.Modifiers == ModifierKeys.None && sender is ListBoxItem { DataContext: OutlinerRow dataContext })
		{
			if (!_document.Selection.Contains(dataContext.Spawner))
			{
				_document.Select(dataContext.Spawner);
			}
			_viewport?.FrameSelected();
			e.Handled = true;
		}
	}

	private void OutlinerItem_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
	{
		if (sender is ListBoxItem { DataContext: OutlinerRow dataContext })
		{
			_dragPressRow = dataContext;
			_dragPressPosition = e.GetPosition(OutlinerList);
		}
	}

	private void OutlinerItem_PreviewMouseMove(object sender, MouseEventArgs e)
	{
		if (_dragPressRow != null && e.LeftButton == MouseButtonState.Pressed)
		{
			Point position = e.GetPosition(OutlinerList);
			if (!(Math.Abs(position.X - _dragPressPosition.X) < SystemParameters.MinimumHorizontalDragDistance) || !(Math.Abs(position.Y - _dragPressPosition.Y) < SystemParameters.MinimumVerticalDragDistance))
			{
				OutlinerRow dragPressRow = _dragPressRow;
				_dragPressRow = null;
				DragDrop.DoDragDrop(OutlinerList, dragPressRow, DragDropEffects.Move);
			}
		}
	}

	private void Outliner_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
	{
		_dragPressRow = null;
	}

	private void Outliner_MouseLeave(object sender, MouseEventArgs e)
	{
		if (e.LeftButton != MouseButtonState.Pressed)
		{
			_dragPressRow = null;
		}
	}

	private void OutlinerItem_DragOver(object sender, DragEventArgs e)
	{
		e.Effects = (e.Data.GetDataPresent(typeof(OutlinerRow)) ? DragDropEffects.Move : DragDropEffects.None);
		e.Handled = true;
	}

	private void OutlinerItem_Drop(object sender, DragEventArgs e)
	{
		object data = e.Data.GetData(typeof(OutlinerRow));
		OutlinerRow dragged = data as OutlinerRow;
		if (dragged == null || !(sender is ListBoxItem { DataContext: var dataContext } listBoxItem))
		{
			return;
		}
		OutlinerRow target = dataContext as OutlinerRow;
		if (target == null || dragged == target)
		{
			return;
		}
		bool insertAfter = e.GetPosition(listBoxItem).Y > listBoxItem.ActualHeight / 2.0;
		int from = _rows.IndexOf(dragged);
		int to = _rows.IndexOf(target);
		if (from >= 0 && to >= 0)
		{
			WithSelectionGuard(delegate
			{
				_rows.RemoveAt(from);
				to = _rows.IndexOf(target);
				_rows.Insert(insertAfter ? (to + 1) : to, dragged);
			});
			SyncListSelectionFromDocument();
			e.Handled = true;
		}
	}

	private void OnNavMeshesReset()
	{
		_syncingNavSelection = true;
		try
		{
			_navRows.Clear();
			_navRowsByMesh.Clear();
			for (int i = 0; i < _navDoc.Meshes.Count; i++)
			{
				ColorVect colorVect = ViewportHost.NavColor(i);
				Color color = Color.FromRgb((byte)Math.Clamp(colorVect.Red * 255f, 0f, 255f), (byte)Math.Clamp(colorVect.Green * 255f, 0f, 255f), (byte)Math.Clamp(colorVect.Blue * 255f, 0f, 255f));
				NavMeshRow navMeshRow = new NavMeshRow(_navDoc, _navDoc.Meshes[i], color);
				_navRows.Add(navMeshRow);
				_navRowsByMesh[_navDoc.Meshes[i]] = navMeshRow;
			}
			NavMeshList.SelectedItem = ((_navDoc.SelectedMesh != null && _navRowsByMesh.TryGetValue(_navDoc.SelectedMesh, out NavMeshRow value)) ? value : null);
		}
		finally
		{
			_syncingNavSelection = false;
		}
		UpdateNavPanelSummary();
		UpdateCounts();
	}

	private void OnNavMeshEdited(NavMeshInfo mesh)
	{
		if (!_navDoc.IsDraggingPoly)
		{
			if (_navRowsByMesh.TryGetValue(mesh, out NavMeshRow value))
			{
				value.Refresh();
			}
			UpdateNavPanelSummary();
		}
	}

	private void OnNavSelectionChangedUi()
	{
		if (!_syncingNavSelection)
		{
			_syncingNavSelection = true;
			try
			{
				NavMeshList.SelectedItem = ((_navDoc.SelectedMesh != null && _navRowsByMesh.TryGetValue(_navDoc.SelectedMesh, out NavMeshRow value)) ? value : null);
			}
			finally
			{
				_syncingNavSelection = false;
			}
		}
		UpdateCounts();
	}

	private void NavMeshList_SelectionChanged(object sender, SelectionChangedEventArgs e)
	{
		if (_syncingNavSelection)
		{
			return;
		}
		_syncingNavSelection = true;
		try
		{
			NavMeshRow navMeshRow = (Keyboard.FocusedElement as ListBoxItem)?.DataContext as NavMeshRow;
			if (navMeshRow == null || !NavMeshList.SelectedItems.Contains(navMeshRow))
			{
				object obj;
				if (NavMeshList.SelectedItems.Count <= 0)
				{
					obj = null;
				}
				else
				{
					IList selectedItems = NavMeshList.SelectedItems;
					obj = selectedItems[selectedItems.Count - 1] as NavMeshRow;
				}
				navMeshRow = (NavMeshRow)obj;
			}
			NavMeshInfo navMeshInfo = navMeshRow?.Mesh;
			_navDoc.Select(navMeshInfo);
			if (navMeshInfo != null)
			{
				_document.Select(null);
				_regionDoc.Select(null);
				_featureDoc.Select(-1);
			}
		}
		finally
		{
			_syncingNavSelection = false;
		}
	}

	private void NavMeshItem_MouseDoubleClick(object sender, MouseButtonEventArgs e)
	{
		if ((sender as ListBoxItem)?.DataContext is NavMeshRow navMeshRow)
		{
			_viewport?.FrameNavMesh(navMeshRow.Mesh);
		}
	}

	private void NavFocus_Click(object sender, RoutedEventArgs e)
	{
		if (NavMeshList.SelectedItem is NavMeshRow navMeshRow)
		{
			_viewport?.FrameNavMesh(navMeshRow.Mesh);
		}
	}

	private void NavIsolate_Click(object sender, RoutedEventArgs e)
	{
		if (!(NavMeshList.SelectedItem is NavMeshRow navMeshRow))
		{
			return;
		}
		foreach (NavMeshRow navRow in _navRows)
		{
			_navDoc.SetVisibility(navRow.Mesh, navRow.Mesh == navMeshRow.Mesh);
		}
		foreach (NavMeshRow navRow2 in _navRows)
		{
			navRow2.Refresh();
		}
	}

	private void NavShowAll_Click(object sender, RoutedEventArgs e)
	{
		foreach (NavMeshRow navRow in _navRows)
		{
			_navDoc.SetVisibility(navRow.Mesh, visible: true);
		}
		foreach (NavMeshRow navRow2 in _navRows)
		{
			navRow2.Refresh();
		}
	}

	private void NavHideAll_Click(object sender, RoutedEventArgs e)
	{
		foreach (NavMeshRow navRow in _navRows)
		{
			_navDoc.SetVisibility(navRow.Mesh, visible: false);
		}
		foreach (NavMeshRow navRow2 in _navRows)
		{
			navRow2.Refresh();
		}
	}

	private void NavAddPoly_Click(object sender, RoutedEventArgs e)
	{
		NavMeshInfo navMeshInfo = _navDoc.SelectedMesh ?? (NavMeshList.SelectedItem as NavMeshRow)?.Mesh;
		if (navMeshInfo == null)
		{
			ThemedMessageBox.Show(this, "Select a nav mesh first (in the list or by clicking one in the viewport).", "Add Poly");
			return;
		}
		if (!_settings.ShowNavMeshes)
		{
			_settings.ShowNavMeshes = true;
			_settings.Save();
			_viewport?.ApplyNavMasterVisibility();
			UpdateToolButtons();
		}
		if (!navMeshInfo.VisibleInViewport)
		{
			_navDoc.SetVisibility(navMeshInfo, visible: true);
			if (_navRowsByMesh.TryGetValue(navMeshInfo, out NavMeshRow value))
			{
				value.Refresh();
			}
		}
		Vector3 localCenter = (_viewport?.GetSpawnPosition() ?? Vector3.Zero) - new Vector3(navMeshInfo.WorldPosition.X, navMeshInfo.WorldPosition.Y, navMeshInfo.WorldPosition.Z);
		_navDoc.AddPoly(navMeshInfo, localCenter);
		Log.Info($"Added a poly to '{navMeshInfo.Name}' ({navMeshInfo.Polys.Count} polys). It will be repacked on export.");
	}

	private void NavNewMesh_Click(object sender, RoutedEventArgs e)
	{
		int index = 9001;
		while (_navDoc.Meshes.Any((NavMeshInfo m) => m.Name == $"nav-{index}"))
		{
			index++;
		}
		string name = $"nav-{index}";
		Vector3 focus = _viewport?.GetSpawnPosition() ?? Vector3.Zero;
		RunWithTicksSuspended(delegate
		{
			_navDoc.CreateMesh(name, focus);
		});
		Log.Info("Created nav mesh '" + name + "' at the camera focus. Rename it in the properties panel; add polys with ADD POLY.");
	}

	private void NavDeleteMesh_Click(object sender, RoutedEventArgs e)
	{
		List<NavMeshInfo> meshes = (from NavMeshRow r in NavMeshList.SelectedItems
			select r.Mesh).ToList();
		if (meshes.Count == 0)
		{
			NavMeshInfo selectedMesh = _navDoc.SelectedMesh;
			if (selectedMesh != null)
			{
				meshes.Add(selectedMesh);
			}
		}
		if (meshes.Count == 0)
		{
			return;
		}
		string text = ((meshes.Count == 1) ? $"nav mesh '{meshes[0].Name}' ({meshes[0].Polys.Count} polys)" : $"{meshes.Count} nav meshes");
		if (!ThemedMessageBox.Confirm(this, "Delete " + text + "? Traversal links are removed from partner meshes too. Ctrl+Z restores them.", "Delete Nav Mesh", "Delete", "Cancel"))
		{
			return;
		}
		RunWithTicksSuspended(delegate
		{
			foreach (NavMeshInfo item in meshes)
			{
				_navDoc.DeleteMesh(item);
			}
		});
		Log.Info("Deleted " + text + ".");
	}

	private void NavAddEdge_Click(object sender, RoutedEventArgs e)
	{
		NavMeshInfo navMeshInfo = _navDoc.SelectedMesh ?? (NavMeshList.SelectedItem as NavMeshRow)?.Mesh;
		if (navMeshInfo == null)
		{
			ThemedMessageBox.Show(this, "Select a nav mesh first (in the list or by clicking one in the viewport).", "Add Edge");
			return;
		}
		Vector3 localCenter = (_viewport?.GetSpawnPosition() ?? Vector3.Zero) - navMeshInfo.WorldPosition;
		_navDoc.AddEdge(navMeshInfo, localCenter);
		Log.Info($"Added an obstacle edge to '{navMeshInfo.Name}' ({navMeshInfo.Edges.Count} edges).");
	}

	private void NavDeletePoly_Click(object sender, RoutedEventArgs e)
	{
		NavMeshInfo selectedMesh = _navDoc.SelectedMesh;
		if (selectedMesh == null)
		{
			ThemedMessageBox.Show(this, "Click a nav mesh surface in the viewport to select a poly or edge to delete.", "Delete");
		}
		else if (_navDoc.SelectedEdgeIndex >= 0)
		{
			int selectedEdgeIndex = _navDoc.SelectedEdgeIndex;
			_navDoc.DeleteEdge(selectedMesh, selectedEdgeIndex);
			Log.Info($"Deleted obstacle edge {selectedEdgeIndex} from '{selectedMesh.Name}' ({selectedMesh.Edges.Count} edges left).");
		}
		else if (_navDoc.SelectedPoly == null)
		{
			ThemedMessageBox.Show(this, "Click a nav mesh surface in the viewport to select a poly or edge to delete.", "Delete");
		}
		else if (selectedMesh.Polys.Count == 1)
		{
			ThemedMessageBox.Show(this, "A nav mesh needs at least one poly. Hide the mesh instead if it should not be used.", "Delete Poly");
		}
		else
		{
			int selectedPolyIndex = _navDoc.SelectedPolyIndex;
			_navDoc.DeletePoly(selectedMesh, selectedPolyIndex);
			Log.Info($"Deleted poly {selectedPolyIndex} from '{selectedMesh.Name}' ({selectedMesh.Polys.Count} polys left). Derived data regenerates on export.");
		}
	}

	private void ToggleNavMeshes_Click(object sender, RoutedEventArgs e)
	{
		_settings.ShowNavMeshes = !_settings.ShowNavMeshes;
		_settings.Save();
		_viewport?.ApplyNavMasterVisibility();
		UpdateToolButtons();
	}

	private void UpdateNavPanelSummary()
	{
		int num = _navDoc.Meshes.Count((NavMeshInfo m) => m.Dirty || m.GeometryDirty);
		NavPanelSummary.Text = ((num > 0) ? $"{_navDoc.Meshes.Count} meshes  ·  {num} edited" : $"{_navDoc.Meshes.Count} meshes");
	}

	private void OnRegionsReset()
	{
		_syncingRegionSelection = true;
		try
		{
			_regionRows.Clear();
			_regionRowsByRegion.Clear();
			foreach (RegionInfo region in _regionDoc.Regions)
			{
				RegionRow regionRow = new RegionRow(_regionDoc, region);
				_regionRows.Add(regionRow);
				_regionRowsByRegion[region] = regionRow;
			}
			RegionList.SelectedItem = ((_regionDoc.SelectedRegion != null && _regionRowsByRegion.TryGetValue(_regionDoc.SelectedRegion, out RegionRow value)) ? value : null);
		}
		finally
		{
			_syncingRegionSelection = false;
		}
		UpdateRegionPanelSummary();
		UpdateCounts();
	}

	private void OnRegionEdited(RegionInfo region)
	{
		if (_regionRowsByRegion.TryGetValue(region, out RegionRow value))
		{
			value.Refresh();
		}
		UpdateRegionPanelSummary();
	}

	private void OnRegionSelectionChangedUi()
	{
		if (!_syncingRegionSelection)
		{
			_syncingRegionSelection = true;
			try
			{
				RegionList.SelectedItem = ((_regionDoc.SelectedRegion != null && _regionRowsByRegion.TryGetValue(_regionDoc.SelectedRegion, out RegionRow value)) ? value : null);
			}
			finally
			{
				_syncingRegionSelection = false;
			}
		}
		UpdateCounts();
	}

	private void RegionList_SelectionChanged(object sender, SelectionChangedEventArgs e)
	{
		if (_syncingRegionSelection)
		{
			return;
		}
		_syncingRegionSelection = true;
		try
		{
			RegionRow regionRow = (Keyboard.FocusedElement as ListBoxItem)?.DataContext as RegionRow;
			if (regionRow == null || !RegionList.SelectedItems.Contains(regionRow))
			{
				object obj;
				if (RegionList.SelectedItems.Count <= 0)
				{
					obj = null;
				}
				else
				{
					IList selectedItems = RegionList.SelectedItems;
					obj = selectedItems[selectedItems.Count - 1] as RegionRow;
				}
				regionRow = (RegionRow)obj;
			}
			RegionInfo regionInfo = regionRow?.Region;
			_regionDoc.Select(regionInfo);
			if (regionInfo != null)
			{
				_document.Select(null);
				_navDoc.Select(null);
				_featureDoc.Select(-1);
			}
		}
		finally
		{
			_syncingRegionSelection = false;
		}
	}

	private void RegionItem_MouseDoubleClick(object sender, MouseButtonEventArgs e)
	{
		if ((sender as ListBoxItem)?.DataContext is RegionRow regionRow)
		{
			_viewport?.FrameRegion(regionRow.Region);
		}
	}

	private void RegionFocus_Click(object sender, RoutedEventArgs e)
	{
		if (RegionList.SelectedItem is RegionRow regionRow)
		{
			_viewport?.FrameRegion(regionRow.Region);
		}
	}

	private void RegionIsolate_Click(object sender, RoutedEventArgs e)
	{
		if (!(RegionList.SelectedItem is RegionRow regionRow))
		{
			return;
		}
		foreach (RegionRow regionRow2 in _regionRows)
		{
			_regionDoc.SetVisibility(regionRow2.Region, regionRow2.Region == regionRow.Region);
		}
		foreach (RegionRow regionRow3 in _regionRows)
		{
			regionRow3.Refresh();
		}
	}

	private void RegionShowAll_Click(object sender, RoutedEventArgs e)
	{
		foreach (RegionRow regionRow in _regionRows)
		{
			_regionDoc.SetVisibility(regionRow.Region, visible: true);
		}
		foreach (RegionRow regionRow2 in _regionRows)
		{
			regionRow2.Refresh();
		}
	}

	private void RegionHideAll_Click(object sender, RoutedEventArgs e)
	{
		foreach (RegionRow regionRow in _regionRows)
		{
			_regionDoc.SetVisibility(regionRow.Region, visible: false);
		}
		foreach (RegionRow regionRow2 in _regionRows)
		{
			regionRow2.Refresh();
		}
	}

	private void RegionNew_Click(object sender, RoutedEventArgs e)
	{
		ContextMenu menu = new ContextMenu();
		AddItem("Prone Hiding Space", RegionDocument.RegionFamily.Prone);
		AddItem("Chained Infected Zone", RegionDocument.RegionFamily.ChainedInfected);
		AddItem("Perception Darkness", RegionDocument.RegionFamily.Darkness);
		AddItem("Pursue Region", RegionDocument.RegionFamily.Pursue);
		AddItem("Safe Spawn Zone", RegionDocument.RegionFamily.SafeSpawn);
		AddItem("Generic Region", RegionDocument.RegionFamily.Other);
		menu.PlacementTarget = sender as UIElement;
		menu.IsOpen = true;
		void AddItem(string header, RegionDocument.RegionFamily family)
		{
			MenuItem menuItem = new MenuItem
			{
				Header = header
			};
			menuItem.Click += delegate
			{
				CreateRegionOfFamily(family);
			};
			menu.Items.Add(menuItem);
		}
	}

	private void CreateRegionOfFamily(RegionDocument.RegionFamily family)
	{
		if (!_settings.ShowRegions)
		{
			_settings.ShowRegions = true;
			_settings.Save();
			_viewport?.ApplyRegionMasterVisibility();
			UpdateToolButtons();
		}
		string prefix = family switch
		{
			RegionDocument.RegionFamily.Prone => "prone-region", 
			RegionDocument.RegionFamily.ChainedInfected => "chained-inf-region", 
			RegionDocument.RegionFamily.Darkness => "darkness-region", 
			RegionDocument.RegionFamily.Pursue => "pursue-region", 
			RegionDocument.RegionFamily.SafeSpawn => "safe-spawn-region", 
			_ => "custom-region", 
		};
		int index = 1;
		while (_regionDoc.Regions.Any((RegionInfo r) => r.Name == $"{prefix}-{index}"))
		{
			index++;
		}
		string name = $"{prefix}-{index}";
		Vector3 focus = _viewport?.GetSpawnPosition() ?? Vector3.Zero;
		RunWithTicksSuspended(delegate
		{
			_document.Select(null);
			_navDoc.Select(null);
			_featureDoc.Select(-1);
			_regionDoc.CreateRegion(name, focus, family);
		});
		Log.Info("Created region '" + name + "' (6x6m, height 2.5m) at the camera focus. Adjust it in the properties panel.");
	}

	private void RegionDelete_Click(object sender, RoutedEventArgs e)
	{
		List<RegionInfo> regions = (from RegionRow r in RegionList.SelectedItems
			select r.Region).ToList();
		if (regions.Count == 0)
		{
			RegionInfo selectedRegion = _regionDoc.SelectedRegion;
			if (selectedRegion != null)
			{
				regions.Add(selectedRegion);
			}
		}
		if (regions.Count == 0)
		{
			return;
		}
		string text = ((regions.Count == 1) ? ("region '" + regions[0].Name + "'") : $"{regions.Count} regions");
		if (!ThemedMessageBox.Confirm(this, "Delete " + text + "? Ctrl+Z restores them.", "Delete Region", "Delete", "Cancel"))
		{
			return;
		}
		RunWithTicksSuspended(delegate
		{
			foreach (RegionInfo item in regions)
			{
				_regionDoc.DeleteRegion(item);
			}
		});
		Log.Info("Deleted " + text + ".");
	}

	private void ToggleRegions_Click(object sender, RoutedEventArgs e)
	{
		_settings.ShowRegions = !_settings.ShowRegions;
		_settings.Save();
		_viewport?.ApplyRegionMasterVisibility();
		UpdateToolButtons();
	}

	private void ToggleCover_Click(object sender, RoutedEventArgs e)
	{
		_settings.ShowCover = !_settings.ShowCover;
		_settings.Save();
		if (!_settings.ShowCover)
		{
			_featureDoc.Select(-1);
		}
		_viewport?.RebuildFeatureOverlay();
		UpdateToolButtons();
	}

	private void AddClimbEdge_Click(object sender, RoutedEventArgs e)
	{
		if (!_settings.ShowCover)
		{
			_settings.ShowCover = true;
			_settings.Save();
			UpdateToolButtons();
		}
		Vector3 focus = _viewport?.GetSpawnPosition() ?? Vector3.Zero;
		RunWithTicksSuspended(delegate
		{
			_document.Select(null);
			_navDoc.Select(null);
			_regionDoc.Select(null);
			_featureDoc.AddEdge(focus);
		});
		Log.Info("Added a climbable edge at the camera focus. Drag its endpoints; edit fields in the properties panel.");
	}

	private void BakeCover_Click(object sender, RoutedEventArgs e)
	{
		if (!_navDoc.HasMeshes)
		{
			ThemedMessageBox.Show(this, "Load or create nav meshes first - climbable edges bake along their boundary edges.", "Bake Climbable Edges");
			return;
		}
		FeatureDbInfo features = _featureDoc.Features;
		if (features == null || features.IsEmpty || ThemedMessageBox.Confirm(this, $"Replace the current climbable edges ({features.Edges.Count} edges, {features.Posts.Count} posts, {features.Outlines.Count} outlines) with edges baked from the nav mesh boundaries? Ctrl+Z restores them.", "Bake Climbable Edges", "Replace", "Cancel"))
		{
			FeatureDbInfo baked = FeatureDbDerive.BakeFromNavMeshes(_navDoc.Meshes);
			RunWithTicksSuspended(delegate
			{
				_featureDoc.ReplaceAll(baked, "Bake climb edges");
			});
			Log.Info($"Baked {baked.Edges.Count} climbable edges along the nav mesh boundaries.");
		}
	}

	private void ClearCover_Click(object sender, RoutedEventArgs e)
	{
		FeatureDbInfo features = _featureDoc.Features;
		if (features != null && !features.IsEmpty && ThemedMessageBox.Confirm(this, $"Clear the current climbable edges ({features.Edges.Count} edges, {features.Posts.Count} posts, {features.Outlines.Count} outlines)? Ctrl+Z restores them.", "Clear Climbable Edges", "Clear", "Cancel"))
		{
			RunWithTicksSuspended(delegate
			{
				_featureDoc.ReplaceAll(null, "Clear climb edges");
			});
			Log.Info("Climbable edges cleared (exports the empty FEATURE_DB_2 form, proven in game).");
		}
	}

	private void UpdateRegionPanelSummary()
	{
		int count = _regionDoc.Regions.Count;
		RegionPanelSummary.Text = (_regionDoc.AnyEdits ? $"{count} regions  ·  edited" : $"{count} regions");
	}

	private void SearchBox_TextChanged(object sender, TextChangedEventArgs e)
	{
		WithSelectionGuard(delegate
		{
			_rowsView?.Refresh();
		});
		SyncListSelectionFromDocument();
		UpdateOutlinerHint();
	}

	private bool RowMatchesSearch(object candidate)
	{
		if (!(candidate is OutlinerRow outlinerRow))
		{
			return false;
		}
		string text = SearchBox.Text.Trim();
		if (text.Length == 0)
		{
			return true;
		}
		if (!outlinerRow.Spawner.SpawnerName.Contains(text, StringComparison.OrdinalIgnoreCase) && !outlinerRow.Spawner.ProcessType.ToString().Contains(text, StringComparison.OrdinalIgnoreCase))
		{
			return outlinerRow.Spawner.ArtGroup.Contains(text, StringComparison.OrdinalIgnoreCase);
		}
		return true;
	}

	private void UpdateOutlinerHint()
	{
		bool flag = _rows.Any(RowMatchesSearch);
		OutlinerEmptyHint.Text = ((_rows.Count == 0) ? "No spawners. Import a package or add one from the Presets menu." : "No spawners match the search.");
		OutlinerEmptyHint.Visibility = (flag ? Visibility.Collapsed : Visibility.Visible);
	}

	private void UpdateCounts()
	{
		string text = ((_document.Selection.Count > 1) ? $"  ·  {_document.Selection.Count} selected" : ((_document.Selected != null) ? ("  ·  " + _document.Selected.SpawnerName) : ""));
		if (text.Length == 0)
		{
			NavMeshInfo selectedMesh = _navDoc.SelectedMesh;
			if (selectedMesh != null)
			{
				text = ((_navDoc.SelectedPolyIndex >= 0) ? $"  ·  {selectedMesh.Name} poly {_navDoc.SelectedPolyIndex}" : ("  ·  " + selectedMesh.Name));
			}
		}
		if (text.Length == 0)
		{
			RegionInfo selectedRegion = _regionDoc.SelectedRegion;
			if (selectedRegion != null)
			{
				text = "  ·  " + selectedRegion.Name;
			}
		}
		if (text.Length == 0 && _featureDoc.SelectedEdgeIndex >= 0)
		{
			text = $"  ·  climb edge {_featureDoc.SelectedEdgeIndex}";
		}
		string value = (_navDoc.HasMeshes ? $"  ·  {_navDoc.Meshes.Count} nav meshes" : "");
		string value2 = (_regionDoc.HasRegions ? $"  ·  {_regionDoc.Regions.Count} regions" : "");
		CountText.Text = $"{_document.Spawners.Count} spawners{value}{value2}{text}";
	}

	private void UpdateCameraStatus()
	{
		if (_viewport != null)
		{
			Location cameraPosition = _viewport.CameraPosition;
			CameraText.Text = $"Camera  X {cameraPosition.X:F1}  Y {cameraPosition.Y:F1}  Z {cameraPosition.Z:F1}";
		}
	}

	private void UpdateEditMenu()
	{
		MenuItem undoMenuItem = UndoMenuItem;
		string nextUndoDescription = _document.Undo.NextUndoDescription;
		undoMenuItem.Header = ((nextUndoDescription != null) ? ("Undo " + nextUndoDescription) : "Undo");
		UndoMenuItem.IsEnabled = _document.Undo.CanUndo;
		MenuItem redoMenuItem = RedoMenuItem;
		string nextRedoDescription = _document.Undo.NextRedoDescription;
		redoMenuItem.Header = ((nextRedoDescription != null) ? ("Redo " + nextRedoDescription) : "Redo");
		RedoMenuItem.IsEnabled = _document.Undo.CanRedo;
	}

	private void Undo_Executed()
	{
		Properties.Rebuild();
	}

	private void NewScene_Click(object sender, RoutedEventArgs e)
	{
		RunWithTicksSuspended(delegate
		{
			_document.ResetScene();
			_navDoc.Clear();
			_regionDoc.Clear();
			_levelInfo = new LevelInfo();
			Properties.SetLevelInfo(_levelInfo);
			_featureDoc.Clear();
		});
		Log.Info("New scene created.");
	}

	private void ImportPackage_Click(object sender, RoutedEventArgs e)
	{
		OpenFileDialog openFileDialog = new OpenFileDialog
		{
			Title = "Import Package File(s)",
			Filter = "Naughty Dog Package (*.pak)|*.pak|All files (*.*)|*.*",
			Multiselect = true
		};
		if (openFileDialog.ShowDialog() == true)
		{
			string[] fileNames = openFileDialog.FileNames;
			foreach (string fileName in fileNames)
			{
				LoadPackageFile(fileName);
			}
		}
	}

	private void LoadPackageFile(string fileName)
	{
		// a marker pak of a map: open as a new scene or merge (asks), never silently pile maps into one scene file (MainWindow.OpenMap.cs)
		if (GuardMarkerImport(fileName))
		{
			return;
		}
		// parsing runs on a worker thread; the result is applied on the UI thread (queue keeps the order)
		EnqueueImports(new[] { fileName });
	}

	private void LoadPackageFileCore(string fileName, PackageContent? parsedContent = null, bool parsed = false)
	{
		try
		{
			PackageContent packageContent = parsed ? parsedContent : PackageReader.ParsePackage(File.ReadAllBytes(fileName));
			if (packageContent == null)
			{
				Log.Error("'" + Path.GetFileName(fileName) + "' is not a supported package.");
				return;
			}
			List<NavMeshInfo> navMeshes = packageContent.NavMeshes;
			bool flag = navMeshes != null && navMeshes.Count > 0;
			if (packageContent.Spawners != null)
			{
				if (packageContent.Spawners.Count == 0 && !flag && packageContent.RegionTree == null)
				{
					ThemedMessageBox.Show(this, "This package does not contain any spawners.", "Import");
					return;
				}
				_document.LoadSpawners(packageContent.Spawners);
				Log.Info($"Imported {packageContent.Spawners.Count} spawners from {Path.GetFileName(fileName)}.");
			}
			else if (packageContent.MeshGroups != null && !packageContent.GeometryIsActor)
			{
				_viewport?.LoadMapGeometry(packageContent.MeshGroups, Path.GetFileName(fileName), fileName);
			}
			if (flag)
			{
				if (_navDoc.HasMeshes)
				{
					int added = _navDoc.Append(packageContent.NavMeshes, Path.GetFileName(fileName));
					Log.Info($"Added {added} nav meshes from {Path.GetFileName(fileName)} to the open ones.");
				}
				else
				{
					_navDoc.Load(packageContent.NavMeshes, Path.GetFileName(fileName));
					Log.Info($"Imported {packageContent.NavMeshes.Count} nav meshes from {Path.GetFileName(fileName)}.");
				}
			}
			if (packageContent.RegionTree != null)
			{
				if (_regionDoc.HasRegions)
				{
					_regionDoc.Merge(packageContent.RegionTree);
					Log.Info($"Merged {packageContent.RegionTree.Regions.Count} regions from {Path.GetFileName(fileName)} into the open region tree.");
				}
				else
				{
					_regionDoc.Load(packageContent.RegionTree);
					Log.Info($"Imported {packageContent.RegionTree.Regions.Count} regions from {Path.GetFileName(fileName)}.");
				}
			}
			if (packageContent.LevelInfo != null)
			{
				_levelInfo = packageContent.LevelInfo;
				Properties.SetLevelInfo(_levelInfo);
			}
			if (packageContent.FeatureDb != null)
			{
				if (_featureDoc.HasFeatures)
				{
					Log.Warn("Climbable edges replaced by " + Path.GetFileName(fileName) + ".");
				}
				_featureDoc.Load(packageContent.FeatureDb);
				Log.Info($"Imported climbable edges: {packageContent.FeatureDb.Edges.Count} edges, {packageContent.FeatureDb.Posts.Count} posts, {packageContent.FeatureDb.Outlines.Count} outlines.");
			}
			else
			{
				FeatureDbInfo features = _featureDoc.Features;
				if (features != null && !features.IsEmpty)
				{
					Log.Info($"Kept the current climbable edges ({features.Edges.Count}) - {Path.GetFileName(fileName)} carries none.");
				}
			}
			_hierarchy?.AddImportedLevel(fileName, packageContent.Spawners, packageContent.NavMeshes, packageContent.RegionTree?.Regions, packageContent.FeatureDb?.Edges.Count ?? 0);
			Log.Phase("import: hierarchy updated for " + Path.GetFileName(fileName));
			AfterPackageApplied(fileName, packageContent);
			_settings.AddRecentPackage(fileName);
			_settings.Save();
			UpdateRecentMenu();
			_viewport?.FrameAll();
			UpdateCounts();
		}
		catch (Exception ex)
		{
			Log.Error("Failed to import '" + Path.GetFileName(fileName) + "': " + ex.Message);
			ThemedMessageBox.Show(this, "Failed to import package:\n" + ex.Message, "Import Error");
		}
	}

	private void ExportPackage_Click(object sender, RoutedEventArgs e)
	{
		CommitPendingEdits();
		if (_document.Spawners.Count == 0 && !_navDoc.HasMeshes && !_regionDoc.HasRegions)
		{
			ThemedMessageBox.Show(this, "There are no spawners to export.", "Export");
			return;
		}
		int num = _document.Spawners.Count((Spawner s) => string.IsNullOrWhiteSpace(s.SpawnerName));
		if (num > 0)
		{
			ThemedMessageBox.Show(this, $"The package cannot be exported because {num} spawner(s) have no name.", "Export Error");
			return;
		}
		List<string> list = (from s in _document.Spawners
			group s by s.SpawnerName into @group
			where @group.Count() > 1
			select $"{@group.Key}  (x{@group.Count()})").ToList();
		if (list.Count > 0)
		{
			string text = string.Join("\n", list.Take(12)) + ((list.Count > 12) ? $"\n...and {list.Count - 12} more" : "");
			ThemedMessageBox.Show(this, "The package cannot be exported because some spawners share the same name:\n\n" + text + "\n\nGive every spawner a unique name and try again.", "Export Error");
			return;
		}
		SaveFileDialog saveFileDialog = new SaveFileDialog
		{
			Title = "Export Package",
			Filter = "Naughty Dog Package (*.pak)|*.pak",
			FileName = "custom-package-ingame.pak"
		};
		if (saveFileDialog.ShowDialog() != true)
		{
			return;
		}
		try
		{
			PackageWriter.BuildPackage(saveFileDialog.FileName, _document.Spawners, _navDoc.HasMeshes ? _navDoc.Meshes : null, _regionDoc.HasRegions ? _regionDoc.Tree : null, _levelInfo.IsEmpty ? null : _levelInfo, _featureDoc.HasFeatures ? _featureDoc.Features : null);
			Pak68Generator.Generate(saveFileDialog.FileName, _document.Spawners);
			List<string> list2 = new List<string>();
			if (_navDoc.HasMeshes)
			{
				list2.Add($"{_navDoc.Meshes.Count} nav meshes");
			}
			if (_regionDoc.HasRegions)
			{
				list2.Add($"{_regionDoc.Regions.Count} regions");
			}
			string value = ((list2.Count > 0) ? (" (" + string.Join(", ", list2) + " included)") : "");
			ThemedMessageBox.Show(this, $"Package compiled and saved as '{Path.GetFileName(saveFileDialog.FileName)}'{value}.", "Export");
			UpdateNavPanelSummary();
			UpdateRegionPanelSummary();
		}
		catch (Exception ex)
		{
			Log.Error("Failed to export package: " + ex.Message);
			ThemedMessageBox.Show(this, "Failed to export package:\n" + ex.Message, "Export Error");
		}
	}

	private void ImportSpawner_Click(object sender, RoutedEventArgs e)
	{
		OpenFileDialog openFileDialog = new OpenFileDialog
		{
			Filter = "Spawner File|*.spawner"
		};
		if (openFileDialog.ShowDialog() != true)
		{
			return;
		}
		try
		{
			List<Spawner> imported = SpawnerJson.ImportFromFile(openFileDialog.FileName);
			RunWithTicksSuspended(delegate
			{
				AddImportedSpawners(imported);
			});
			Log.Info($"Imported {imported.Count} spawner(s).");
		}
		catch (Exception ex)
		{
			ThemedMessageBox.Show(this, "Failed to import spawner:\n" + ex.Message, "Import Error");
		}
	}

	private void AddImportedSpawners(List<Spawner> imported)
	{
		Vector3 vector = _viewport?.GetPlacementPosition() ?? Vector3.Zero;
		if (imported.Count == 1)
		{
			imported[0].Position = vector;
		}
		else if (imported.Count > 1)
		{
			Vector3 zero = Vector3.Zero;
			foreach (Spawner item in imported)
			{
				zero += item.Position;
			}
			zero /= (float)imported.Count;
			foreach (Spawner item2 in imported)
			{
				item2.Position += vector - zero;
			}
		}
		_document.AddSpawners(imported);
		_document.SelectMany(imported);
	}

	private void ExportSpawner_Click(object sender, RoutedEventArgs e)
	{
		List<Spawner> list = _document.Selection.ToList();
		if (list.Count == 0)
		{
			ThemedMessageBox.Show(this, "Select a spawner to export.", "Export");
			return;
		}
		string text = ((list.Count == 1) ? list[0].SpawnerName : $"{list.Count}-spawners");
		string text2 = string.Join("_", text.Split(Path.GetInvalidFileNameChars()));
		SaveFileDialog saveFileDialog = new SaveFileDialog
		{
			Filter = "Spawner File|*.spawner",
			FileName = text2 + ".spawner"
		};
		if (saveFileDialog.ShowDialog() != true)
		{
			return;
		}
		try
		{
			SpawnerJson.ExportToFile(saveFileDialog.FileName, list);
			Log.Info((list.Count == 1) ? ("Exported '" + list[0].SpawnerName + "'.") : $"Exported {list.Count} spawners.");
		}
		catch (Exception ex)
		{
			ThemedMessageBox.Show(this, "Failed to export spawner:\n" + ex.Message, "Export Error");
		}
	}

	private void UpdateRecentMenu()
	{
		RecentMenu.Items.Clear();
		if (_settings.RecentPackages.Count == 0)
		{
			RecentMenu.Items.Add(new MenuItem
			{
				Header = "(empty)",
				IsEnabled = false
			});
			return;
		}
		foreach (string recentPackage in _settings.RecentPackages)
		{
			MenuItem menuItem = new MenuItem
			{
				Header = Path.GetFileName(recentPackage),
				ToolTip = recentPackage
			};
			string captured = recentPackage;
			menuItem.Click += delegate
			{
				if (File.Exists(captured))
				{
					LoadPackageFile(captured);
				}
				else
				{
					Log.Warn("Recent file no longer exists: " + captured);
				}
			};
			RecentMenu.Items.Add(menuItem);
		}
	}

	private void Exit_Click(object sender, RoutedEventArgs e)
	{
		Close();
	}

	private void Undo_Click(object sender, RoutedEventArgs e)
	{
		CommitPendingEdits();
		RunWithTicksSuspended(delegate
		{
			_document.Undo.Undo();
		});
		Undo_Executed();
	}

	private void Redo_Click(object sender, RoutedEventArgs e)
	{
		CommitPendingEdits();
		RunWithTicksSuspended(delegate
		{
			_document.Undo.Redo();
		});
		Undo_Executed();
	}

	private void Duplicate_Click(object sender, RoutedEventArgs e)
	{
		CommitPendingEdits();
		List<Spawner> list = _document.Selection.ToList();
		if (list.Count == 0)
		{
			return;
		}
		HashSet<string> hashSet = new HashSet<string>(_document.Spawners.Select((Spawner s) => s.SpawnerName));
		List<Spawner> copies = new List<Spawner>();
		Dictionary<Spawner, Spawner> dictionary = new Dictionary<Spawner, Spawner>();
		foreach (Spawner item in list)
		{
			Spawner spawner = item.Clone();
			spawner.SpawnerName = _document.GenerateSpawnerName(item.SpawnerName, hashSet);
			hashSet.Add(spawner.SpawnerName);
			copies.Add(spawner);
			dictionary[item] = spawner;
		}
		foreach (Spawner item2 in copies)
		{
			if (item2.Parent != null && dictionary.TryGetValue(item2.Parent, out var value))
			{
				item2.Parent = value;
			}
		}
		RunWithTicksSuspended(delegate
		{
			_document.AddSpawners(copies);
			_document.SelectMany(copies);
		});
		if (copies.Count == 1)
		{
			Vector3 p0 = list[0].Position;
			Log.Info($"Duplicated '{list[0].SpawnerName}' as '{copies[0].SpawnerName}' in place at {p0.X:0.###}, {p0.Y:0.###}, {p0.Z:0.###} (drag the gizmo to move the copy).");
		}
		else
		{
			Log.Info($"Duplicated {copies.Count} spawners in place.");
		}
	}

	private void Delete_Click(object sender, RoutedEventArgs e)
	{
		CommitPendingEdits();
		List<Spawner> selection = _document.Selection.ToList();
		if (selection.Count == 0)
		{
			if (_navDoc.SelectedMesh != null && (_navDoc.SelectedPolyIndex >= 0 || _navDoc.SelectedEdgeIndex >= 0))
			{
				NavDeletePoly_Click(sender, e);
			}
			else if (_regionDoc.SelectedRegion != null)
			{
				RegionDelete_Click(sender, e);
			}
			else if (_featureDoc.SelectedEdgeIndex >= 0)
			{
				int index = _featureDoc.SelectedEdgeIndex;
				RunWithTicksSuspended(delegate
				{
					_featureDoc.DeleteEdge(index);
				});
				Log.Info($"Deleted climbable edge {index}. Ctrl+Z restores it.");
			}
		}
		else
		{
			RunWithTicksSuspended(delegate
			{
				_document.RemoveSpawners(selection);
			});
			Log.Info((selection.Count == 1) ? ("Deleted '" + selection[0].SpawnerName + "'.") : $"Deleted {selection.Count} spawners.");
		}
	}

	private void CopySelection_Click(object sender, RoutedEventArgs e)
	{
		CommitPendingEdits();
		List<Spawner> list = _document.Selection.ToList();
		if (list.Count != 0 && TrySetClipboardText(SpawnerJson.ToJson(list)))
		{
			Log.Info($"Copied {list.Count} spawner(s) to clipboard.");
		}
	}

	private void PasteSpawners_Click(object sender, RoutedEventArgs e)
	{
		string text;
		try
		{
			text = Clipboard.GetText();
		}
		catch (Exception)
		{
			return;
		}
		if (string.IsNullOrWhiteSpace(text))
		{
			return;
		}
		List<Spawner> pasted;
		try
		{
			pasted = SpawnerJson.FromJson(text);
		}
		catch (Exception)
		{
			Log.Warn("The clipboard does not contain spawner data.");
			return;
		}
		if (pasted.Count == 0)
		{
			return;
		}
		// Unity: paste keeps the copied transform (was: moved to the orbit pivot = "copy appears near 0,0,0").
		// Parents: a pasted child whose parent was copied too is re-linked by SpawnerJson; else it keeps the scene object of that name.
		foreach (Spawner item in pasted)
		{
			if (item.Parent == null && SpawnerJson.LastParentNames.TryGetValue(item, out string? parentName))
			{
				item.Parent = _document.Spawners.FirstOrDefault((Spawner s) => s.SpawnerName == parentName);
			}
		}
		HashSet<string> hashSet = new HashSet<string>(_document.Spawners.Select((Spawner s) => s.SpawnerName));
		foreach (Spawner item3 in pasted)
		{
			if (hashSet.Contains(item3.SpawnerName))
			{
				item3.SpawnerName = _document.GenerateSpawnerName(item3.SpawnerName, hashSet);
			}
			hashSet.Add(item3.SpawnerName);
		}
		RunWithTicksSuspended(delegate
		{
			_document.AddSpawners(pasted);
			_document.SelectMany(pasted);
		});
		Log.Info($"Pasted {pasted.Count} spawner(s).");
	}

	private void DropToGround_Click(object sender, RoutedEventArgs e)
	{
		int num = _viewport?.DropSelectedToGround() ?? 0;
		if (num > 0)
		{
			Log.Info($"Dropped {num} spawner(s) to the ground.");
		}
	}

	private void ToggleControlsPanel_Click(object sender, RoutedEventArgs e)
	{
		bool flag = ControlsGrid.Visibility == Visibility.Visible;
		ControlsGrid.Visibility = (flag ? Visibility.Collapsed : Visibility.Visible);
		if (sender is Button button)
		{
			button.Content = (flag ? "SHOW" : "HIDE");
		}
	}

	private bool RequireSelection(int minimum, string action)
	{
		if (_document.Selection.Count >= minimum)
		{
			return true;
		}
		ThemedMessageBox.Show(this, $"Select at least {minimum} spawner{((minimum == 1) ? "" : "s")} to {action}.", "Layout");
		return false;
	}

	private void ArrayDuplicate_Click(object sender, RoutedEventArgs e)
	{
		if (!RequireSelection(1, "create an array"))
		{
			return;
		}
		List<Spawner> selection = _document.Selection.ToList();
		ArrayToolWindow arrayToolWindow = new ArrayToolWindow(this, selection.Count);
		if (arrayToolWindow.ShowDialog() != true)
		{
			return;
		}
		LayoutTools.ArrayOptions options = arrayToolWindow.Options;
		if ((object)options == null)
		{
			return;
		}
		int num = selection.Count * (options.Count - 1);
		if (num > 2000)
		{
			ThemedMessageBox.Show(this, $"That would create {num} spawners ({selection.Count} selected x {options.Count - 1} copies), above the limit of {2000}.\n\nReduce the count or the selection.", "Array Duplicate");
			return;
		}
		List<Spawner> copies = LayoutTools.BuildArray(_document, selection, options);
		if (copies.Count != 0)
		{
			RunWithTicksSuspended(delegate
			{
				_document.AddSpawners(copies);
				_document.SelectMany(selection.Concat(copies).ToList());
			});
			Log.Info($"Array created: {copies.Count} new spawner(s).");
		}
	}

	private void AlignX_Click(object sender, RoutedEventArgs e)
	{
		RunAlign(LayoutAxis.X);
	}

	private void AlignY_Click(object sender, RoutedEventArgs e)
	{
		RunAlign(LayoutAxis.Y);
	}

	private void AlignZ_Click(object sender, RoutedEventArgs e)
	{
		RunAlign(LayoutAxis.Z);
	}

	private void RunAlign(LayoutAxis axis)
	{
		if (RequireSelection(2, "align"))
		{
			int value = LayoutTools.Align(_document, _document.Selection.ToList(), axis);
			Log.Info($"Aligned {value} spawner(s) on {axis}.");
		}
	}

	private void MoveToView_Click(object sender, RoutedEventArgs e)
	{
		if (_viewport == null)
		{
			return;
		}
		List<Spawner> list = _document.Selection.ToList();
		if (list.Count == 0)
		{
			return;
		}
		Vector3 spawnPosition = _viewport.GetSpawnPosition();
		Vector3 zero = Vector3.Zero;
		foreach (Spawner item in list)
		{
			zero += item.Position;
		}
		zero /= (float)list.Count;
		Vector3 vector = spawnPosition - zero;
		if (vector.LengthSquared() < 1E-08f)
		{
			return;
		}
		List<(Spawner, Vector3, Vector3, Vector3, Quaternion?)> list2 = new List<(Spawner, Vector3, Vector3, Vector3, Quaternion?)>();
		foreach (Spawner item2 in list)
		{
			list2.Add((item2, item2.Position, item2.RotationEuler, item2.Scale, item2.SourceRotationQuaternion));
			item2.Position += vector;
			_document.NotifyChanged(item2);
		}
		_document.RecordTransformEdits(list2);
		Log.Info($"Moved {list.Count} spawner(s) to the camera focus.");
	}

	private void MatchRotation_Click(object sender, RoutedEventArgs e)
	{
		if (RequireSelection(2, "match rotation"))
		{
			Spawner selected = _document.Selected;
			if (selected != null)
			{
				int value = LayoutTools.MatchRotation(_document, _document.Selection.ToList(), selected);
				Log.Info($"Matched rotation on {value} spawner(s) to '{selected.SpawnerName}'.");
			}
		}
	}

	private void FaceTarget_Click(object sender, RoutedEventArgs e)
	{
		if (RequireSelection(2, "face a target"))
		{
			Spawner selected = _document.Selected;
			if (selected != null)
			{
				int value = LayoutTools.FaceTarget(_document, _document.Selection.ToList(), selected);
				Log.Info($"Turned {value} spawner(s) to face '{selected.SpawnerName}'.");
			}
		}
	}

	private void ToggleLabels_Click(object sender, RoutedEventArgs e)
	{
		_settings.ShowNameLabels = !_settings.ShowNameLabels;
		_settings.Save();
		_viewport?.ApplyLabelSettings();
		UpdateToolButtons();
	}

	private void Settings_Click(object sender, RoutedEventArgs e)
	{
		if (new SettingsWindow(this, _settings).ShowDialog() != true)
		{
			return;
		}
		_settings.Save();
		ProcessTypeColors.SetOverrides(_settings.ProcessTypeColors);
		_viewport?.ClearArtGroupMeshCache();
		_viewport?.ApplySnapping();
		_viewport?.ApplyLabelSettings();
		_viewport?.RefreshAllMarkerColors();
		foreach (OutlinerRow row in _rows)
		{
			row.Refresh();
		}
		Properties.RefreshProcessTypeItems();
		Properties.Rebuild();
		UpdateToolButtons();
	}

	private void CommitPendingEdits()
	{
		if (Keyboard.FocusedElement is TextBox)
		{
			base.Focusable = true;
			Keyboard.Focus(this);
		}
	}

	private static bool TrySetClipboardText(string text)
	{
		try
		{
			Clipboard.SetText(text);
			return true;
		}
		catch (Exception ex)
		{
			Log.Warn("Could not write to the clipboard: " + ex.Message);
			return false;
		}
	}

	private void CopyName_Click(object sender, RoutedEventArgs e)
	{
		Spawner selected = _document.Selected;
		if (selected != null)
		{
			TrySetClipboardText(selected.SpawnerName);
		}
	}

	private void CopyAllNames_Click(object sender, RoutedEventArgs e)
	{
		if (_document.Spawners.Count != 0 && TrySetClipboardText(string.Join(Environment.NewLine, _document.Spawners.Select((Spawner s) => s.SpawnerName))))
		{
			Log.Info($"Copied {_document.Spawners.Count} spawner names to clipboard.");
		}
	}

	private void AddPreset(Func<Vector3, Func<string, string>, Spawner> factory)
	{
		Log.Phase("add preset: build spawner");
		Vector3 at = _viewport?.GetPlacementPosition() ?? Vector3.Zero;
		Spawner spawner = factory(at, (string name) => _document.GenerateSpawnerName(name));
		spawner.Position = at;
		Log.Info($"Created '{spawner.SpawnerName}' at {at.X:0.##}, {at.Y:0.##}, {at.Z:0.##} (surface under the view centre).");
		Log.Phase($"add preset: AddSpawner '{spawner.SpawnerName}'");
		_document.AddSpawner(spawner);
		Log.Phase("add preset: Select");
		_document.Select(spawner);
		Log.Phase("add preset: done");
	}

	private void PresetSimpleObject_Click(object sender, RoutedEventArgs e)
	{
		AddPreset(SpawnerPresets.SimpleObject);
	}

	private void PresetPositionMarker_Click(object sender, RoutedEventArgs e)
	{
		AddPreset(SpawnerPresets.PositionMarker);
	}

	private void ArtGroupBrowser_Click(object sender, RoutedEventArgs e)
	{
		if (_viewport == null)
		{
			return;
		}
		if (!LookDictionaries.Look2MapAvailable && !LookDictionaries.ActorDictAvailable)
		{
			ThemedMessageBox.Show(this, "The art group dictionaries are not loaded yet. Generate them from the Tools menu first.", "Art Group Browser");
			return;
		}
		ArtGroupBrowserWindow artGroupBrowser = _artGroupBrowser;
		if (artGroupBrowser != null && artGroupBrowser.IsLoaded)
		{
			_artGroupBrowser.Activate();
			return;
		}
		_artGroupBrowser = new ArtGroupBrowserWindow(this, _viewport, _document);
		_artGroupBrowser.Show();
	}

	private void GenerateActorDict_Click(object sender, RoutedEventArgs e)
	{
		RunDictionaryGenerationAsync(generateActorDict: true, generateLook2: false, interactive: true);
	}

	private void GenerateLook2_Click(object sender, RoutedEventArgs e)
	{
		RunDictionaryGenerationAsync(generateActorDict: false, generateLook2: true, interactive: true);
	}

	private void SetGameDirectory_Click(object sender, RoutedEventArgs e)
	{
		PromptForGameDirectory();
	}

	private bool PromptForGameDirectory()
	{
		OpenFolderDialog openFolderDialog = new OpenFolderDialog
		{
			Title = "Select The Last of Us Part II install directory",
			InitialDirectory = _settings.GameDirectory
		};
		if (openFolderDialog.ShowDialog() != true)
		{
			return false;
		}
		_settings.GameDirectory = openFolderDialog.FolderName;
		_settings.Save();
		_viewport?.ClearArtGroupMeshCache();
		Log.Info("Game directory set to " + openFolderDialog.FolderName);
		if (!_settings.GameDirectoryIsValid)
		{
			ThemedMessageBox.Show(this, "That folder does not contain build\\pc\\main, so it does not look like a The Last of Us Part II install.\n\nDictionary generation and art-group meshes will not work until a valid folder is set.", "Game Directory");
		}
		return true;
	}

	[DebuggerNonUserCode]
	[GeneratedCode("PresentationBuildTasks", "10.0.10.0")]
	public void InitializeComponent()
	{
		if (!_contentLoaded)
		{
			_contentLoaded = true;
			Uri resourceLocator = new Uri("/TLOUSceneEditor;component/mainwindow.xaml", UriKind.Relative);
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
			((MainWindow)target).Loaded += Window_Loaded;
			((MainWindow)target).Closing += Window_Closing;
			break;
		case 2:
			((MenuItem)target).Click += NewScene_Click;
			break;
		case 3:
			((MenuItem)target).Click += ImportPackage_Click;
			break;
		case 4:
			((MenuItem)target).Click += ExportPackage_Click;
			break;
		case 5:
			RecentMenu = (MenuItem)target;
			break;
		case 6:
			((MenuItem)target).Click += ImportSpawner_Click;
			break;
		case 7:
			((MenuItem)target).Click += ExportSpawner_Click;
			break;
		case 8:
			((MenuItem)target).Click += Exit_Click;
			break;
		case 9:
			UndoMenuItem = (MenuItem)target;
			UndoMenuItem.Click += Undo_Click;
			break;
		case 10:
			RedoMenuItem = (MenuItem)target;
			RedoMenuItem.Click += Redo_Click;
			break;
		case 11:
			((MenuItem)target).Click += CopySelection_Click;
			break;
		case 12:
			((MenuItem)target).Click += PasteSpawners_Click;
			break;
		case 13:
			((MenuItem)target).Click += Duplicate_Click;
			break;
		case 14:
			((MenuItem)target).Click += Delete_Click;
			break;
		case 15:
			((MenuItem)target).Click += DropToGround_Click;
			break;
		case 16:
			((MenuItem)target).Click += CopyAllNames_Click;
			break;
		case 17:
			((MenuItem)target).Click += ArrayDuplicate_Click;
			break;
		case 18:
			((MenuItem)target).Click += AlignX_Click;
			break;
		case 19:
			((MenuItem)target).Click += AlignY_Click;
			break;
		case 20:
			((MenuItem)target).Click += AlignZ_Click;
			break;
		case 21:
			((MenuItem)target).Click += MatchRotation_Click;
			break;
		case 22:
			((MenuItem)target).Click += FaceTarget_Click;
			break;
		case 23:
			((MenuItem)target).Click += MoveToView_Click;
			break;
		case 24:
			((MenuItem)target).Click += PresetSimpleObject_Click;
			break;
		case 25:
			((MenuItem)target).Click += PresetPositionMarker_Click;
			break;
		case 26:
			((MenuItem)target).Click += Settings_Click;
			break;
		case 27:
			((MenuItem)target).Click += AddClimbEdge_Click;
			break;
		case 28:
			((MenuItem)target).Click += BakeCover_Click;
			break;
		case 29:
			((MenuItem)target).Click += ClearCover_Click;
			break;
		case 30:
			((MenuItem)target).Click += GenerateActorDict_Click;
			break;
		case 31:
			((MenuItem)target).Click += GenerateLook2_Click;
			break;
		case 32:
			((MenuItem)target).Click += SetGameDirectory_Click;
			break;
		case 33:
			((Button)target).Click += ImportPackage_Click;
			break;
		case 34:
			((Button)target).Click += ExportPackage_Click;
			break;
		case 35:
			MoveButton = (Button)target;
			MoveButton.Click += MoveMode_Click;
			break;
		case 36:
			RotateButton = (Button)target;
			RotateButton.Click += RotateMode_Click;
			break;
		case 37:
			ScaleButton = (Button)target;
			ScaleButton.Click += ScaleMode_Click;
			break;
		case 38:
			SnapButton = (Button)target;
			SnapButton.Click += Snap_Click;
			break;
		case 39:
			LabelsButton = (Button)target;
			LabelsButton.Click += ToggleLabels_Click;
			break;
		case 40:
			NavMeshButton = (Button)target;
			NavMeshButton.Click += ToggleNavMeshes_Click;
			break;
		case 41:
			RegionsButton = (Button)target;
			RegionsButton.Click += ToggleRegions_Click;
			break;
		case 42:
			CoverButton = (Button)target;
			CoverButton.Click += ToggleCover_Click;
			break;
		case 43:
			((Button)target).Click += Frame_Click;
			break;
		case 44:
			((Button)target).Click += ArtGroupBrowser_Click;
			break;
		case 45:
			SearchBox = (TextBox)target;
			SearchBox.TextChanged += SearchBox_TextChanged;
			break;
		case 46:
			OutlinerEmptyHint = (TextBlock)target;
			break;
		case 47:
			OutlinerList = (ListBox)target;
			OutlinerList.SelectionChanged += OutlinerList_SelectionChanged;
			OutlinerList.PreviewMouseLeftButtonUp += Outliner_PreviewMouseLeftButtonUp;
			OutlinerList.MouseLeave += Outliner_MouseLeave;
			break;
		case 49:
			((MenuItem)target).Click += FocusSelection_Click;
			break;
		case 50:
			((MenuItem)target).Click += Duplicate_Click;
			break;
		case 51:
			((MenuItem)target).Click += ExportSpawner_Click;
			break;
		case 52:
			((MenuItem)target).Click += CopyName_Click;
			break;
		case 53:
			((MenuItem)target).Click += Delete_Click;
			break;
		case 54:
			NavPanel = (GroupBox)target;
			break;
		case 55:
			((Button)target).Click += NavNewMesh_Click;
			break;
		case 56:
			((Button)target).Click += NavShowAll_Click;
			break;
		case 57:
			((Button)target).Click += NavHideAll_Click;
			break;
		case 58:
			NavPanelSummary = (TextBlock)target;
			break;
		case 59:
			((Button)target).Click += NavAddPoly_Click;
			break;
		case 60:
			((Button)target).Click += NavAddEdge_Click;
			break;
		case 61:
			((Button)target).Click += NavDeletePoly_Click;
			break;
		case 62:
			NavMeshList = (ListBox)target;
			NavMeshList.SelectionChanged += NavMeshList_SelectionChanged;
			break;
		case 64:
			((MenuItem)target).Click += NavFocus_Click;
			break;
		case 65:
			((MenuItem)target).Click += NavIsolate_Click;
			break;
		case 66:
			((MenuItem)target).Click += NavShowAll_Click;
			break;
		case 67:
			((MenuItem)target).Click += NavDeleteMesh_Click;
			break;
		case 68:
			RegionPanel = (GroupBox)target;
			break;
		case 69:
			((Button)target).Click += RegionNew_Click;
			break;
		case 70:
			((Button)target).Click += RegionShowAll_Click;
			break;
		case 71:
			((Button)target).Click += RegionHideAll_Click;
			break;
		case 72:
			RegionPanelSummary = (TextBlock)target;
			break;
		case 73:
			RegionList = (ListBox)target;
			RegionList.SelectionChanged += RegionList_SelectionChanged;
			break;
		case 75:
			((MenuItem)target).Click += RegionFocus_Click;
			break;
		case 76:
			((MenuItem)target).Click += RegionIsolate_Click;
			break;
		case 77:
			((MenuItem)target).Click += RegionShowAll_Click;
			break;
		case 78:
			((MenuItem)target).Click += RegionDelete_Click;
			break;
		case 79:
			SceneView = (TinyFfrSceneView)target;
			break;
		case 80:
			ControlsPanel = (Border)target;
			break;
		case 81:
			((Button)target).Click += ToggleControlsPanel_Click;
			break;
		case 82:
			ControlsGrid = (Grid)target;
			break;
		case 83:
			Properties = (PropertiesPanel)target;
			break;
		case 84:
			GenerationOverlay = (Grid)target;
			break;
		case 85:
			GenerationDetail = (TextBlock)target;
			break;
		case 86:
			GenerationStep = (TextBlock)target;
			break;
		case 87:
			StatusText = (TextBlock)target;
			break;
		case 88:
			CountText = (TextBlock)target;
			break;
		case 89:
			CameraText = (TextBlock)target;
			break;
		default:
			_contentLoaded = true;
			break;
		}
	}

	[DebuggerNonUserCode]
	[GeneratedCode("PresentationBuildTasks", "10.0.10.0")]
	[EditorBrowsable(EditorBrowsableState.Never)]
	void IStyleConnector.Connect(int connectionId, object target)
	{
		switch (connectionId)
		{
		case 48:
		{
			EventSetter eventSetter = new EventSetter();
			eventSetter.Event = UIElement.PreviewMouseLeftButtonDownEvent;
			eventSetter.Handler = new MouseButtonEventHandler(OutlinerItem_PreviewMouseLeftButtonDown);
			((Style)target).Setters.Add(eventSetter);
			eventSetter = new EventSetter();
			eventSetter.Event = UIElement.PreviewMouseRightButtonDownEvent;
			eventSetter.Handler = new MouseButtonEventHandler(OutlinerItem_PreviewMouseRightButtonDown);
			((Style)target).Setters.Add(eventSetter);
			eventSetter = new EventSetter();
			eventSetter.Event = UIElement.PreviewMouseMoveEvent;
			eventSetter.Handler = new MouseEventHandler(OutlinerItem_PreviewMouseMove);
			((Style)target).Setters.Add(eventSetter);
			eventSetter = new EventSetter();
			eventSetter.Event = Control.MouseDoubleClickEvent;
			eventSetter.Handler = new MouseButtonEventHandler(OutlinerItem_MouseDoubleClick);
			((Style)target).Setters.Add(eventSetter);
			eventSetter = new EventSetter();
			eventSetter.Event = UIElement.DragOverEvent;
			eventSetter.Handler = new DragEventHandler(OutlinerItem_DragOver);
			((Style)target).Setters.Add(eventSetter);
			eventSetter = new EventSetter();
			eventSetter.Event = UIElement.DropEvent;
			eventSetter.Handler = new DragEventHandler(OutlinerItem_Drop);
			((Style)target).Setters.Add(eventSetter);
			break;
		}
		case 63:
		{
			EventSetter eventSetter = new EventSetter();
			eventSetter.Event = Control.MouseDoubleClickEvent;
			eventSetter.Handler = new MouseButtonEventHandler(NavMeshItem_MouseDoubleClick);
			((Style)target).Setters.Add(eventSetter);
			break;
		}
		case 74:
		{
			EventSetter eventSetter = new EventSetter();
			eventSetter.Event = Control.MouseDoubleClickEvent;
			eventSetter.Handler = new MouseButtonEventHandler(RegionItem_MouseDoubleClick);
			((Style)target).Setters.Add(eventSetter);
			break;
		}
		}
	}
}
