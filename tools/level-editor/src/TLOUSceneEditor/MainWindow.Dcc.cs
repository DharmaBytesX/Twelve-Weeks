using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;
using TLOUSceneEditor.Core;
using TLOUSceneEditor.UI;
using TLOUSceneEditor.Viewport;

namespace TLOUSceneEditor;

/// <summary>
/// DCC bridge (DCC-BRIDGE-PLAN.md): DCC menu. Export selection / area / whole level to glTF (.glb / .gltf) or FBX for Blender / 3ds Max /
/// Cinema 4D, import a DCC file back (preview layer + markers -> spawners + map spec fragment), and a live link that re-imports a watched file when
/// the DCC helper ("Send to Twelve Weeks", tools/dcc) overwrites it. One hook: AddDccMenu(menu) in MainWindow.Unity.cs.
/// </summary>
public partial class MainWindow
{
	private DccImportResult? _dccLast;
	private string? _dccLastPath;
	private FileSystemWatcher? _dccWatch;
	private DispatcherTimer? _dccDebounce;
	private string? _dccLivePath;
	private DateTime _dccLiveStamp;
	private long _dccLiveSize = -1;
	private bool _dccBusy;
	private MenuItem? _dccLiveItem;
	private MenuItem? _dccShowItem;
	/// <summary>Per imported file: marker node -> spawner it moved / made (seeded from that file's -dcc-spec.json), so re-imports never duplicate.</summary>
	private readonly Dictionary<string, Dictionary<string, string>> _dccBindings = new Dictionary<string, Dictionary<string, string>>(StringComparer.OrdinalIgnoreCase);
	/// <summary>Imports applied this session (UI self-test counter).</summary>
	private int _dccApplied;

	public static string DccDropFolder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "TwelveWeeks", "dcc");

	private void AddDccMenu(Menu menu)
	{
		MenuItem Item(string header, Action a, string tip = "")
		{
			MenuItem mi = new MenuItem { Header = header };
			if (tip.Length > 0) mi.ToolTip = tip;
			mi.Click += (_, _) =>
			{
				try { a(); }
				catch (Exception ex) { Log.Error("DCC: " + ex.Message); NoticeKit("DCC: " + ex.Message); }
			};
			return mi;
		}
		MenuItem dcc = new MenuItem { Header = "_DCC" };
		dcc.Items.Add(Item("Export to Blender / Max / C4D...", () => DccExportDialog(), "glTF (.glb / .gltf) or FBX: selection, an area or the whole level, in metres, with full-size textures, collision and markers"));
		dcc.Items.Add(Item("Import DCC file...", DccImportDialog, "glb / gltf / fbx: preview layer, markers move or add spawners, writes <file>-dcc-spec.json (props, collision boxes, cover / climb edges)"));
		dcc.Items.Add(new Separator());
		_dccLiveItem = Item("Live link: watch a file...", DccLiveToggle, "re-imports the file every time the DCC helper saves it (default: Documents\\TwelveWeeks\\dcc\\live.glb)");
		dcc.Items.Add(_dccLiveItem);
		dcc.Items.Add(Item("Re-import last file", () => { if (_dccLastPath != null) DccImport(_dccLastPath, live: false); else NoticeKit("DCC: nothing imported yet."); }));
		_dccShowItem = new MenuItem { Header = "Show DCC preview", IsCheckable = true, IsChecked = true };
		_dccShowItem.Click += (_, _) => _viewport?.SetDccPreviewVisible(_dccShowItem.IsChecked);
		dcc.Items.Add(_dccShowItem);
		dcc.Items.Add(Item("Clear DCC preview", () => { _viewport?.ClearDccPreview(); _dccLast = null; NoticeKit("DCC preview cleared."); }));
		dcc.Items.Add(new Separator());
		dcc.Items.Add(Item("Open drop folder", () =>
		{
			Directory.CreateDirectory(DccDropFolder);
			System.Diagnostics.Process.Start("explorer.exe", DccDropFolder);
		}, DccDropFolder));
		dcc.Items.Add(Item("Naming rules...", () => ThemedMessageBox.Show(this, DccRulesText, "DCC naming rules")));
		menu.Items.Add(dcc);
		DccMaybeUiTest();
	}

	private const string DccRulesText =
		"Units metres, +Y up (each app's glTF / FBX exporter converts its own axes; the Twelve Weeks helpers in tools/dcc set this up).\n\n" +
		"Mesh names:\n" +
		"  *_col, UCX_*, *_collision   collision only (box shapes -> level_edit 'add' boxes)\n" +
		"  *_cover                     cover: top outline -> cover edges\n" +
		"  *_climb                     climbable: top outline -> climb edges\n" +
		"  *_nocol                     render only\n" +
		"  art_<game art name>         existing game prop -> sp_maps.json props\n" +
		"  a group / null named *_col (or COLLISION) makes everything inside it collision\n\n" +
		"Marker empties:\n" +
		"  T2R_intro0 / T2R_intro1 / T2R_respawn / T2R_box / T2R_satchel / T2R_medkit / T2R_itemspot / T2R_lockbox0 / T2R_lockbox1\n" +
		"  T2R_<kind>_<spawner name> moves that spawner; a copy (.001) or a bare T2R_<kind> adds a new one.\n" +
		"  T2R_ORIGIN = the level's world origin in a re-centred file: do not move it.";

	// ------------------------------------------------------------------ export

	private sealed class DccExportChoice
	{
		public int Scope;          // 0 selection, 1 area, 2 whole level
		public float Radius = 30f;
		public int Format;         // 0 glb, 1 gltf, 2 fbx
		public int TexCap = 2048;  // 0 = none, -1 = full
		public bool Collision = true, Markers = true, Recentre = true, Grass;
	}

	private void DccExportDialog()
	{
		if (_viewport == null)
		{
			return;
		}
		bool hasSel = _viewport.SelectedMapItems.Count > 0 || _document.Selection.Count > 0;
		DccExportChoice c = new DccExportChoice { Scope = hasSel ? 0 : 1 };
		Window w = new Window
		{
			Title = "Export to Blender / 3ds Max / Cinema 4D",
			Owner = this,
			Width = 470,
			SizeToContent = SizeToContent.Height,
			WindowStartupLocation = WindowStartupLocation.CenterOwner,
			ResizeMode = ResizeMode.NoResize,
			Background = new SolidColorBrush(Color.FromRgb(0x2B, 0x2B, 0x2B)),
			ShowInTaskbar = false
		};
		StackPanel sp = new StackPanel { Margin = new Thickness(14) };
		Brush fg = new SolidColorBrush(Color.FromRgb(0xDD, 0xDD, 0xDD));
		TextBlock H(string t) => new TextBlock { Text = t, Foreground = fg, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 8, 0, 3) };
		RadioButton R(string t, string group, bool on) => new RadioButton { Content = t, GroupName = group, IsChecked = on, Foreground = fg, Margin = new Thickness(6, 2, 0, 2) };
		CheckBox C(string t, bool on) => new CheckBox { Content = t, IsChecked = on, Foreground = fg, Margin = new Thickness(6, 2, 0, 2) };

		sp.Children.Add(H("What"));
		int selItems = _viewport.SelectedMapItems.Count, selMarks = _document.Selection.Count;
		RadioButton rSel = R($"Selection ({selItems} level object(s), {selMarks} marker(s))", "scope", c.Scope == 0);
		rSel.IsEnabled = hasSel;
		RadioButton rArea = R("Area around the selection / camera target", "scope", c.Scope == 1);
		StackPanel radRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(28, 0, 0, 2) };
		radRow.Children.Add(new TextBlock { Text = "radius (m)", Foreground = fg, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0) });
		TextBox rad = new TextBox { Text = "30", Width = 60 };
		radRow.Children.Add(rad);
		RadioButton rAll = R($"Whole level ({_viewport.MapItems.Count(i => !i.Hidden)} objects)", "scope", false);
		sp.Children.Add(rSel); sp.Children.Add(rArea); sp.Children.Add(radRow); sp.Children.Add(rAll);

		sp.Children.Add(H("Format"));
		RadioButton fGlb = R("glTF binary .glb (recommended: Blender, Max 2023+, C4D R23+)", "fmt", true);
		RadioButton fGltf = R("glTF .gltf + .bin + PNG folder (textures as files)", "fmt", false);
		RadioButton fFbx = R("FBX (centimetres; a .glb with textures is written next to it)", "fmt", false);
		sp.Children.Add(fGlb); sp.Children.Add(fGltf); sp.Children.Add(fFbx);

		sp.Children.Add(H("Contents"));
		ComboBox tex = new ComboBox { Width = 230, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(6, 2, 0, 2) };
		foreach (string t in new[] { "Textures: none", "Textures: 512", "Textures: 1024", "Textures: 2048", "Textures: full size" }) tex.Items.Add(t);
		tex.SelectedIndex = 3;
		CheckBox cCol = C("Collision (own COLLISION node, *_col names; needs the collision overlay loaded)", true);
		CheckBox cMk = C("Markers as named empties (spawns, supply boxes, item spots, cover props)", true);
		CheckBox cRc = C("Re-centre (whole metres; T2R_ORIGIN empty keeps the world origin)", true);
		CheckBox cGr = C("Grass / leaf cards", false);
		sp.Children.Add(tex); sp.Children.Add(cCol); sp.Children.Add(cMk); sp.Children.Add(cRc); sp.Children.Add(cGr);

		StackPanel btns = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0) };
		Button ok = new Button { Content = "Export...", Width = 90, IsDefault = true, Margin = new Thickness(0, 0, 8, 0) };
		Button cancel = new Button { Content = "Cancel", Width = 80, IsCancel = true };
		ok.Click += (_, _) => w.DialogResult = true;
		btns.Children.Add(ok); btns.Children.Add(cancel);
		sp.Children.Add(btns);
		w.Content = sp;
		if (w.ShowDialog() != true)
		{
			return;
		}
		c.Scope = rSel.IsChecked == true ? 0 : rArea.IsChecked == true ? 1 : 2;
		c.Radius = float.TryParse(rad.Text, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float rr) && rr > 0 ? rr : 30f;
		c.Format = fGlb.IsChecked == true ? 0 : fGltf.IsChecked == true ? 1 : 2;
		c.TexCap = tex.SelectedIndex switch { 0 => 0, 1 => 512, 2 => 1024, 3 => 2048, _ => -1 };
		c.Collision = cCol.IsChecked == true;
		c.Markers = cMk.IsChecked == true;
		c.Recentre = cRc.IsChecked == true;
		c.Grass = cGr.IsChecked == true;

		string ext = c.Format switch { 0 => ".glb", 1 => ".gltf", _ => ".fbx" };
		string baseName = (_sceneKey ?? "level") + (c.Scope == 0 ? "-selection" : c.Scope == 1 ? "-area" : "");
		Directory.CreateDirectory(DccDropFolder);
		SaveFileDialog dlg = new SaveFileDialog
		{
			Title = "Export for Blender / 3ds Max / Cinema 4D",
			FileName = baseName + ext,
			InitialDirectory = DccDropFolder,
			Filter = c.Format switch { 0 => "glTF binary (*.glb)|*.glb", 1 => "glTF (*.gltf)|*.gltf", _ => "FBX (*.fbx)|*.fbx" }
		};
		if (dlg.ShowDialog(this) != true)
		{
			return;
		}
		DccRunExport(dlg.FileName, c);
	}

	private void DccRunExport(string path, DccExportChoice c)
	{
		if (_viewport == null || _dccBusy)
		{
			return;
		}
		List<MapItem> pick;
		(Vector3, Vector3)? area = null;
		List<Spawner> marks = _document.Spawners.ToList();
		if (c.Scope == 0)
		{
			pick = _viewport.SelectedMapItems.ToList();
			List<Spawner> selS = _document.Selection.ToList();
			if (selS.Count > 0)
			{
				// selected markers only (their item spot children come along)
				HashSet<Spawner> keep = new HashSet<Spawner>(selS.SelectMany(s => _document.CollectSubtree(s)));
				marks = marks.Where(keep.Contains).ToList();
			}
			else
			{
				marks = new List<Spawner>();
			}
			List<Vector3> pts = pick.SelectMany(i => new[] { i.BoundsMin, i.BoundsMax }).Concat(marks.Select(s => s.Position)).ToList();
			if (pts.Count > 0)
			{
				area = (pts.Aggregate(Vector3.Min) - new Vector3(0.5f), pts.Aggregate(Vector3.Max) + new Vector3(0.5f));
			}
		}
		else if (c.Scope == 1)
		{
			Vector3 ctr = _viewport.SelectedMapItems.Count > 0 ? _viewport.SelectedMapItems[0].Center : _document.Selection.Count > 0 ? _viewport.SelectionCenter().Center : _viewport.GetSpawnPosition();
			area = (ctr - new Vector3(c.Radius, 1000f, c.Radius), ctr + new Vector3(c.Radius, 1000f, c.Radius));
			pick = _viewport.MapItems.Where(i => !i.Hidden).ToList();
		}
		else
		{
			pick = _viewport.MapItems.Where(i => !i.Hidden).ToList();
		}
		if (!c.Grass)
		{
			pick = pick.Where(i => !i.VegCard).ToList();
		}
		List<DccExportItem> items = pick.Select(i => new DccExportItem { Name = i.Name, Level = Path.GetFileNameWithoutExtension(i.Source), Meshes = i.Meshes, World = i.Transform }).ToList();
		List<(string, float[], int, bool)> col = new List<(string, float[], int, bool)>();
		if (c.Collision)
		{
			HashSet<string> levels = new HashSet<string>(items.Select(i => i.Level), StringComparer.OrdinalIgnoreCase);
			foreach (string lv in _viewport.DccCollisionLevels)
			{
				if (c.Scope == 2 || area.HasValue || levels.Contains(lv))
				{
					if (_viewport.CollisionOf(lv) is var cc && cc.HasValue) col.Add((lv, cc.Value.Tris, cc.Value.Count, false));
					if (_viewport.OtherCollisionOf(lv) is var oc && oc.HasValue) col.Add((lv, oc.Value.Tris, oc.Value.Count, true));
				}
			}
		}
		DccExportOptions o = new DccExportOptions
		{
			Textures = c.TexCap != 0,
			TexCap = c.TexCap < 0 ? 0 : c.TexCap,
			Recentre = c.Recentre,
			Area = area,
			Collision = c.Collision,
			Markers = c.Markers,
			MapKey = _sceneKey ?? "",
			EditorBuild = Path.GetFileName(AppPaths.BaseDirectory),
			GameMainDir = _settings.GameDirectoryMain
		};
		_dccBusy = true;
		NoticeKit($"DCC export: {items.Count} object(s), writing {Path.GetFileName(path)}...");
		Task.Run(() => DccExport.ExportAny(path, items, col, marks, o)).ContinueWith(t =>
		{
			Dispatcher.BeginInvoke(() =>
			{
				_dccBusy = false;
				if (t.IsFaulted)
				{
					Log.Error("DCC export failed: " + t.Exception?.GetBaseException().Message);
					NoticeKit("DCC export failed: " + t.Exception?.GetBaseException().Message);
					return;
				}
				DccExportReport r = t.Result;
				Log.Info("DCC export " + path + ": " + r);
				foreach (string n in r.Notes) Log.Info("  " + n);
				if (c.Collision && col.Count == 0) Log.Info("  no collision exported: turn the collision overlay on first (it loads the level's -phys data)");
				NoticeKit($"DCC export done: {Path.GetFileName(path)} ({r.Items} objects, {r.Markers} markers, {r.Textures} textures, {r.Seconds:0.0} s)");
			});
		});
	}

	// ------------------------------------------------------------------ import

	private void DccImportDialog()
	{
		OpenFileDialog dlg = new OpenFileDialog
		{
			Title = "Import from Blender / 3ds Max / Cinema 4D",
			InitialDirectory = Directory.Exists(DccDropFolder) ? DccDropFolder : "",
			Filter = "DCC scene (*.glb;*.gltf;*.fbx)|*.glb;*.gltf;*.fbx|All files|*.*"
		};
		if (dlg.ShowDialog(this) == true)
		{
			DccImport(dlg.FileName, live: false);
		}
	}

	private void DccImport(string path, bool live)
	{
		if (_dccBusy)
		{
			return;
		}
		_dccBusy = true;
		Task.Run(() => DccImportRead(path)).ContinueWith(t =>
		{
			Dispatcher.BeginInvoke(() =>
			{
				_dccBusy = false;
				if (t.IsFaulted)
				{
					string msg = t.Exception?.GetBaseException().Message ?? "?";
					Log.Warn($"DCC import {Path.GetFileName(path)} failed: {msg}");
					NoticeKit("DCC import failed: " + msg);
					return;
				}
				DccApply(t.Result, live);
			});
		});
	}

	private static DccImportResult DccImportRead(string path)
	{
		// the DCC helper may still be writing: a few tries
		for (int i = 0; ; i++)
		{
			try
			{
				return Core.DccImport.ReadAny(path);
			}
			catch (IOException) when (i < 8)
			{
				System.Threading.Thread.Sleep(250);
			}
		}
	}

	private void DccApply(DccImportResult r, bool live)
	{
		_dccLast = r;
		_dccLastPath = r.Path;
		_viewport?.SetDccPreview(r);
		if (_dccShowItem != null && !_dccShowItem.IsChecked)
		{
			_dccShowItem.IsChecked = true;
			_viewport?.SetDccPreviewVisible(true);
		}
		string specPath = Path.Combine(Path.GetDirectoryName(r.Path) ?? ".", Path.GetFileNameWithoutExtension(r.Path) + "-dcc-spec.json");
		if (!_dccBindings.TryGetValue(r.Path, out Dictionary<string, string>? bound))
		{
			bound = Core.DccImport.LoadBindings(specPath);
			_dccBindings[r.Path] = bound;
		}
		Core.DccImport.MarkerPlan plan = Core.DccImport.PlanMarkers(r, _document.Spawners, bound);
		foreach (var kv in plan.Bindings) bound[kv.Key] = kv.Value;
		if (plan.Moves.Count > 0 || plan.Adds.Count > 0)
		{
			RunWithTicksSuspended(() =>
			{
				if (plan.Moves.Count > 0)
				{
					List<(Spawner, Spawner)> undo = plan.Moves.Select(m => (m.Target, m.Target.Clone())).ToList();
					foreach (var (s, pos, rot, sc) in plan.Moves)
					{
						s.Position = pos;
						s.SourceRotationQuaternion = rot;
						s.Scale = sc;
					}
					_document.RecordSnapshotEdits(undo, "DCC markers " + Path.GetFileName(r.Path));
					foreach (var m in plan.Moves) _document.NotifyChanged(m.Target);
				}
				if (plan.Adds.Count > 0)
				{
					_document.AddSpawners(plan.Adds);
				}
			});
		}
		foreach (string s in plan.Skipped) Log.Warn("DCC marker skipped: " + s);
		try
		{
			File.WriteAllText(specPath, Core.DccImport.BuildSpec(r, _sceneKey ?? r.MapKey, DccLevelAt, bound).ToString());
		}
		catch (Exception ex)
		{
			Log.Warn("DCC spec not written: " + ex.Message);
			specPath = "(not written)";
		}
		Log.Info($"DCC import {r.Path}: {r}; markers {plan}; spec {specPath}");
		foreach (string n in r.Notes) Log.Info("  " + n);
		_dccApplied++;
		NoticeKit($"DCC {(live ? "live link" : "import")} {DateTime.Now:HH:mm:ss}: {Path.GetFileName(r.Path)}, {r.Parts.Count} parts, markers {plan}");
	}

	/// <summary>Level of a point: the level item whose bounds hold it (smallest first), else the nearest item's level.</summary>
	private string DccLevelAt(Vector3 p)
	{
		if (_viewport == null || _viewport.MapItems.Count == 0)
		{
			return "";
		}
		MapItem? best = _viewport.MapItems.Where(i => p.X >= i.BoundsMin.X && p.X <= i.BoundsMax.X && p.Z >= i.BoundsMin.Z && p.Z <= i.BoundsMax.Z)
			.OrderBy(i => (i.BoundsMax - i.BoundsMin).LengthSquared()).FirstOrDefault()
			?? _viewport.MapItems.OrderBy(i => Vector3.DistanceSquared(i.Center, p)).First();
		return Path.GetFileNameWithoutExtension(best.Source);
	}

	// ------------------------------------------------------------------ live link

	private void DccLiveToggle()
	{
		if (_dccWatch != null)
		{
			DccLiveStop();
			NoticeKit("DCC live link stopped.");
			return;
		}
		Directory.CreateDirectory(DccDropFolder);
		OpenFileDialog dlg = new OpenFileDialog
		{
			Title = "Live link: file the DCC helper writes",
			InitialDirectory = DccDropFolder,
			FileName = "live.glb",
			CheckFileExists = false,
			Filter = "DCC scene (*.glb;*.gltf;*.fbx)|*.glb;*.gltf;*.fbx"
		};
		if (dlg.ShowDialog(this) != true)
		{
			return;
		}
		DccLiveStart(dlg.FileName);
	}

	private void DccLiveStart(string path)
	{
		DccLiveStop();
		_dccLivePath = Path.GetFullPath(path);
		string dir = Path.GetDirectoryName(_dccLivePath)!;
		Directory.CreateDirectory(dir);
		_dccDebounce = new DispatcherTimer(DispatcherPriority.Background, Dispatcher) { Interval = TimeSpan.FromMilliseconds(600) };
		_dccDebounce.Tick += (_, _) =>
		{
			_dccDebounce!.Stop();
			DccLiveCheck();
		};
		// the folder, not the file: exporters write a temp file and rename it over the target
		_dccWatch = new FileSystemWatcher(dir) { NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.FileName | NotifyFilters.Size, IncludeSubdirectories = false, EnableRaisingEvents = true };
		FileSystemEventHandler on = (_, e) =>
		{
			if (string.Equals(Path.GetFullPath(e.FullPath), _dccLivePath, StringComparison.OrdinalIgnoreCase))
			{
				Dispatcher.BeginInvoke(() => { _dccDebounce?.Stop(); _dccDebounce?.Start(); });
			}
		};
		_dccWatch.Changed += on;
		_dccWatch.Created += on;
		_dccWatch.Renamed += (s, e) => on(s, e);
		if (_dccLiveItem != null) _dccLiveItem.Header = "Live link: stop watching " + Path.GetFileName(_dccLivePath);
		Log.Info("DCC live link: watching " + _dccLivePath);
		NoticeKit("DCC live link on: " + Path.GetFileName(_dccLivePath));
		_dccLiveSize = -1;
		if (File.Exists(_dccLivePath))
		{
			DccLiveCheck();
		}
	}

	private void DccLiveCheck()
	{
		if (_dccLivePath == null || !File.Exists(_dccLivePath))
		{
			return;
		}
		FileInfo fi = new FileInfo(_dccLivePath);
		if (fi.LastWriteTimeUtc == _dccLiveStamp && fi.Length == _dccLiveSize)
		{
			return;
		}
		try
		{
			using (new FileStream(_dccLivePath, FileMode.Open, FileAccess.Read, FileShare.None)) { }
		}
		catch (IOException)
		{
			_dccDebounce?.Start();   // still being written
			return;
		}
		if (_dccBusy)
		{
			_dccDebounce?.Start();
			return;
		}
		_dccLiveStamp = fi.LastWriteTimeUtc;
		_dccLiveSize = fi.Length;
		DccImport(_dccLivePath, live: true);
	}

	private void DccLiveStop()
	{
		if (_dccWatch != null)
		{
			_dccWatch.EnableRaisingEvents = false;
			_dccWatch.Dispose();
			_dccWatch = null;
		}
		_dccDebounce?.Stop();
		_dccDebounce = null;
		if (_dccLiveItem != null) _dccLiveItem.Header = "Live link: watch a file...";
		_dccLivePath = null;
	}
}
