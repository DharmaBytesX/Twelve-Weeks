using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Win32;
using Newtonsoft.Json.Linq;
using TLOUSceneEditor.Core;
using TLOUSceneEditor.UI;
using TLOUSceneEditor.Unity;

namespace TLOUSceneEditor;

/// <summary>Open Map : one map = one scene file. Clears the scene, loads maps-edit/&lt;key&gt;/&lt;key&gt;.pak as THE scene file, imports its geometry and collision.
/// Guards against the "imported another map on top, Ctrl+S saved everything into the first map's file" mistake.</summary>
public partial class MainWindow
{
	private string? _sceneKey;                                   // map key of the scene file ("wilds-houses"), shown in the title / status
	private readonly HashSet<string> _mergedKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);   // other maps' marker paks merged into this scene
	private string _srcInfo = "";                                // "live-170 fbbf5677" - the source data of the open map pak (maps-edit/<key>/source.json)
	private bool _freshOpen;                                     // an Open Map is loading: mark the scene clean when the queue is done

	private static string MapsEditRoot
	{
		get
		{
			string? root = CollisionCache.RepoRoot;
			string p = root != null ? Path.Combine(root, "maps-edit") : "";
			if (p.Length > 0 && Directory.Exists(p))
			{
				return p;
			}
			// shared copy for level designers: a maps-edit folder next to the exe (or one level up) when there is no repo checkout
			foreach (string c in new[] { Path.Combine(AppPaths.BaseDirectory, "maps-edit"), Path.Combine(AppPaths.BaseDirectory, "..", "maps-edit") })
			{
				if (Directory.Exists(c))
				{
					return Path.GetFullPath(c);
				}
			}
			return Path.Combine(AppPaths.BaseDirectory, "maps-edit");
		}
	}

	/// <summary>maps-edit/&lt;key&gt;/&lt;key&gt;[.baseline].pak -> key, else null (a geometry pak, a level pak, anything else).</summary>
	private static string? MarkerKey(string path)
	{
		string stem = Path.GetFileNameWithoutExtension(path);
		if (stem.EndsWith(".baseline", StringComparison.OrdinalIgnoreCase))
		{
			stem = stem.Substring(0, stem.Length - ".baseline".Length);
		}
		string? dir = Path.GetFileName(Path.GetDirectoryName(path));
		return dir != null && string.Equals(dir, stem, StringComparison.OrdinalIgnoreCase) && path.Contains("maps-edit", StringComparison.OrdinalIgnoreCase) ? stem : null;
	}

	private void SetGroundGrid(bool on)
	{
		_settings.ShowGroundGrid = on;
		_settings.Save();
		_viewport?.SetGroundGridVisible(on);
		UpdateUnityToolbar();
	}

	private string SceneLabel => _savePath != null ? $"{Path.GetFileName(_savePath)}{(_sceneKey != null ? $"  [map {_sceneKey}]" : "")}" : "Untitled scene";

	private void OpenMap_Click()
	{
		string root = MapsEditRoot;
		List<(string Key, string Pak, int Geo)> maps = new List<(string, string, int)>();
		if (Directory.Exists(root))
		{
			foreach (string d in Directory.GetDirectories(root).OrderBy(x => x, StringComparer.OrdinalIgnoreCase))
			{
				string key = Path.GetFileName(d);
				string pak = Path.Combine(d, key + ".pak");
				if (File.Exists(pak))
				{
					string g = Path.Combine(d, "geometry");
					maps.Add((key, pak, Directory.Exists(g) ? Directory.GetFiles(g, "*.pak").Length : 0));
				}
			}
		}
		Window w = new Window { Owner = this, Title = "Open Map", Width = 460, Height = 440, WindowStartupLocation = WindowStartupLocation.CenterOwner };
		WindowStyling.Apply(w);
		ListBox lb = new ListBox { Margin = new Thickness(10), Background = new SolidColorBrush(Color.FromRgb(0x1E, 0x1E, 0x1E)), Foreground = new SolidColorBrush(Color.FromRgb(0xDD, 0xDD, 0xDD)) };
		foreach (var m in maps)
		{
			lb.Items.Add(new ListBoxItem { Content = $"{m.Key}   ({(m.Geo > 0 ? m.Geo + " geometry paks" : "geometry will be extracted")})", Tag = m.Pak });
		}
		string? chosen = null;
		void Go()
		{
			if (lb.SelectedItem is ListBoxItem li)
			{
				chosen = (string)li.Tag;
				w.DialogResult = true;
			}
		}
		lb.MouseDoubleClick += (_, _) => Go();
		Button open = new Button { Content = "Open", Padding = new Thickness(14, 4, 14, 4), Margin = new Thickness(0, 0, 8, 0), IsDefault = true };
		open.Click += (_, _) => Go();
		Button browse = new Button { Content = "Browse for a .pak...", Padding = new Thickness(10, 4, 10, 4), Margin = new Thickness(0, 0, 8, 0) };
		browse.Click += (_, _) =>
		{
			OpenFileDialog d = new OpenFileDialog { Title = "Open scene file", Filter = "Naughty Dog Package (*.pak)|*.pak", InitialDirectory = Directory.Exists(root) ? root : "" };
			if (d.ShowDialog(w) == true)
			{
				chosen = d.FileName;
				w.DialogResult = true;
			}
		};
		Button cancel = new Button { Content = "Cancel", Padding = new Thickness(10, 4, 10, 4), IsCancel = true };
		StackPanel bar = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(10, 0, 10, 10), HorizontalAlignment = HorizontalAlignment.Right };
		bar.Children.Add(open);
		bar.Children.Add(browse);
		bar.Children.Add(cancel);
		DockPanel dp = new DockPanel();
		DockPanel.SetDock(bar, Dock.Bottom);
		dp.Children.Add(bar);
		dp.Children.Add(new TextBlock { Text = "Opens the map as the scene (the current scene is cleared) and imports its geometry.", Margin = new Thickness(10, 10, 10, 0), Foreground = new SolidColorBrush(Color.FromRgb(0xAA, 0xAA, 0xAA)), TextWrapping = TextWrapping.Wrap });
		DockPanel.SetDock(dp.Children[1], Dock.Top);
		dp.Children.Add(lb);
		w.Content = dp;
		if (w.ShowDialog() == true && chosen != null)
		{
			if (!PrepareFromSource(chosen))
			{
				return;
			}
			OpenSceneFile(chosen);
		}
	}

	private (int Code, string Out) RunEditorScript(string script, params string[] args)
	{
		string tools = _settings.ToolsRepo;
		string py = Path.Combine(tools, "tools", "maps", script);
		if (!File.Exists(py))
		{
			return (-1, $"{py} not found (Settings: ToolsRepo)");
		}
		ProcessStartInfo psi = new ProcessStartInfo("python") { WorkingDirectory = tools, UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
		psi.ArgumentList.Add(py);
		foreach (string a in args)
		{
			psi.ArgumentList.Add(a);
		}
		try
		{
			using Process? p = Process.Start(psi);
			if (p == null)
			{
				return (-1, "python did not start");
			}
			Task<string> err = p.StandardError.ReadToEndAsync();
			string o = p.StandardOutput.ReadToEnd();
			p.WaitForExit(600000);
			return (p.ExitCode, o + err.Result);
		}
		catch (Exception ex)
		{
			return (-1, ex.Message);
		}
	}

	/// <summary>Open Map = the map EXACTLY as the current build ships it: the editor pak is (re)built from the source checkout's data (Settings: SourceRepo, default the live branch)
	/// whenever that data changed. Unapplied edits in the user's pak are never overwritten without asking; the old pak + baseline are always copied to maps-edit/&lt;key&gt;/backup-&lt;time&gt;/.</summary>
	private bool PrepareFromSource(string path)
	{
		string? key = MarkerKey(path);
		if (key == null || MenuStage.IsStageKey(key))
		{
			return true;   // menu-* stages are made by tools/maps/editor_menu_stage.py prepare, not from map data
		}
		if (!File.Exists(Path.Combine(_settings.ToolsRepo ?? "", "tools", "maps", "editor_open.py")))
		{
			return true;   // shared copy (no tools checkout): open the map folder's pak as it is, no build check
		}
		Cursor = System.Windows.Input.Cursors.Wait;
		try
		{
			string map = MapsEditRoot;
			var (code, json) = RunEditorScript("editor_open.py", "check", key, "--src", _settings.SourceRepo, "--dir", map);
			JObject? j = null;
			try { j = JObject.Parse(json.Substring(json.IndexOf('{'))); } catch { }
			if (code != 0 || j == null)
			{
				NoticeKit("Could not check the map data against the build (" + json.Trim().Split('\n').LastOrDefault() + "): opening the pak as it is.");
				return true;
			}
			string state = (string?)j["state"] ?? "fresh";
			List<string> pend = j["pending"]?.Select(x => (string)x!).ToList() ?? new List<string>();
			string src = $"{(string?)j["src"]?["branch"]} {(string?)j["src"]?["commit"]}";
			if (state == "fresh")
			{
				return true;
			}
			bool applyFirst = false;
			if (pend.Count > 0)
			{
				string? choice = AskUnapplied(key, pend, src);
				if (choice == null || choice == "cancel")
				{
					return false;
				}
				if (choice == "asis")
				{
					return true;
				}
				applyFirst = choice == "apply";
			}
			NoticeKit($"Building {key} from {src} ({_settings.SourceRepo})...");
			var args = new List<string> { "sync", key, "--src", _settings.SourceRepo, "--dir", map };
			if (applyFirst)
			{
				args.Add("--apply-first");
			}
			var (c2, o2) = RunEditorScript("editor_open.py", args.ToArray());
			Log.Info("editor_open sync: " + o2.Trim());
			if (c2 != 0)
			{
				ThemedMessageBox.Show(this, "Building the map from the source data failed - opening the existing pak.\n\n" + string.Join("\n", o2.Trim().Split('\n').TakeLast(6)), "Open Map");
				return true;
			}
			string tail = string.Join("\n", o2.Split('\n').Where(l => l.StartsWith("backup") || l.StartsWith("built") || l.StartsWith("WARNING") || l.StartsWith("wrote")).Take(10));
			NoticeKit($"{key} rebuilt from {src}. " + (pend.Count > 0 ? "Your previous pak is in its backup-* folder." : ""));
			if (tail.Length > 0)
			{
				ThemedMessageBox.Show(this, tail, "Open Map: map refreshed");
			}
			return true;
		}
		finally
		{
			Cursor = null;
		}
	}

	/// <summary>The user's pak has edits that are not in the data yet: apply positions first / discard (backup kept) / open it as it is / cancel.</summary>
	private string? AskUnapplied(string key, List<string> pend, string src)
	{
		string result = "cancel";
		Window w = new Window { Owner = this, Title = "Open Map: unapplied edits", Width = 640, Height = 480, WindowStartupLocation = WindowStartupLocation.CenterOwner };
		WindowStyling.Apply(w);
		TextBox list = new TextBox { IsReadOnly = true, Text = string.Join("\n", pend.Take(80)) + (pend.Count > 80 ? $"\n... +{pend.Count - 80} more" : ""), FontFamily = new FontFamily("Consolas"), VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Margin = new Thickness(10), Background = new SolidColorBrush(Color.FromRgb(0x1E, 0x1E, 0x1E)), Foreground = new SolidColorBrush(Color.FromRgb(0xC8, 0xE0, 0xC8)) };
		TextBlock head = new TextBlock { Text = $"Your saved pak of '{key}' has {pend.Count} edit(s) that are not in the data yet, and the map data of the build ({src}) is newer than the pak.\nRefreshing replaces the pak (a timestamped backup is kept).", TextWrapping = TextWrapping.Wrap, Margin = new Thickness(10, 10, 10, 0), Foreground = new SolidColorBrush(Color.FromRgb(0xDD, 0xDD, 0xDD)) };
		Button B(string text, string r, bool def = false)
		{
			Button b = new Button { Content = text, Padding = new Thickness(10, 4, 10, 4), Margin = new Thickness(0, 0, 8, 0), IsDefault = def };
			b.Click += (_, _) => { result = r; w.DialogResult = true; };
			return b;
		}
		StackPanel bar = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(10, 0, 10, 10), HorizontalAlignment = HorizontalAlignment.Right };
		bar.Children.Add(B("Apply positions first, then refresh", "apply", true));
		bar.Children.Add(B("Discard (backup kept) and refresh", "discard"));
		bar.Children.Add(B("Open my pak as it is", "asis"));
		bar.Children.Add(B("Cancel", "cancel"));
		DockPanel dp = new DockPanel();
		DockPanel.SetDock(bar, Dock.Bottom);
		DockPanel.SetDock(head, Dock.Top);
		dp.Children.Add(bar);
		dp.Children.Add(head);
		dp.Children.Add(list);
		w.Content = dp;
		w.ShowDialog();
		return result;
	}

	/// <summary>maps-edit/&lt;key&gt;/source.json (branch + commit the pak was built from) and lockbox-yaw.json (which safe yaws are derived).</summary>
	private void LoadMapSidecars(string path)
	{
		_srcInfo = "";
		MapKit.DerivedYaw.Clear();
		string? dir = Path.GetDirectoryName(path);
		if (dir == null || MarkerKey(path) == null)
		{
			return;
		}
		try
		{
			string sp = Path.Combine(dir, "source.json");
			if (File.Exists(sp))
			{
				JObject j = JObject.Parse(File.ReadAllText(sp));
				_srcInfo = $"{(string?)j["branch"]} {(string?)j["commit"]}{(((JArray?)j["dirty"])?.Count > 0 ? " +local changes" : "")}";
			}
			string yp = Path.Combine(dir, "lockbox-yaw.json");
			if (File.Exists(yp))
			{
				foreach (var kv in JObject.Parse(File.ReadAllText(yp)))
				{
					MapKit.DerivedYaw[kv.Key] = ((float)(kv.Value!["yaw_deg"] ?? 0), (string?)kv.Value["toward"] ?? "");
				}
			}
		}
		catch (Exception ex)
		{
			Log.Warn("map sidecars: " + ex.Message);
		}
	}

	/// <summary>Clear the scene (asking to save), make `path` THE scene file, import it + its geometry, start the collision load.</summary>
	private void OpenSceneFile(string path)
	{
		if (IsDirty)
		{
			MessageBoxResult r = MessageBox.Show(this, $"Save the changes to {SceneLabel} first?", "Open Map", MessageBoxButton.YesNoCancel, MessageBoxImage.Question);
			if (r == MessageBoxResult.Cancel)
			{
				return;
			}
			if (r == MessageBoxResult.Yes)
			{
				SaveScene(false);
				if (IsDirty)
				{
					return;
				}
			}
		}
		_importQueue.Clear();
		_importTotal = 0;
		_importDone = 0;
		RunWithTicksSuspended(delegate
		{
			_document.ResetScene();
			_navDoc.Clear();
			_regionDoc.Clear();
			_levelInfo = new LevelInfo();
			Properties.SetLevelInfo(_levelInfo);
			_featureDoc.Clear();
		});
		SetGroundGrid(false);               // a loaded map: the grid at y = 0 would clip into it
		_importedPaths.Clear();
		_collisionLoaded.Clear();
		_surfaceLoaded.Clear();
		_mergedKeys.Clear();
		_spRows.Clear();
		_spBy.Clear();
		_viewport?.ClearSeals();
		_seals.Clear();
		_collSource = "";
		_savePath = path;
		_sceneKey = MarkerKey(path) ?? Path.GetFileNameWithoutExtension(path);
		LoadMaterialUse();
		_unityHierarchy?.SetSceneKey(Path.GetFileName(path), Path.GetFileNameWithoutExtension(path));
		LoadMapSidecars(path);
		_freshOpen = true;
		UpdateTitle();
		Log.Info($"Open Map: {path} (map key {_sceneKey}).");
		List<string> files = new List<string> { path };
		string? dir = Path.GetDirectoryName(path);
		string geo = dir != null ? Path.Combine(dir, "geometry") : "";
		bool haveGeo = Directory.Exists(geo) && Directory.GetFiles(geo, "*.pak").Length > 0;
		if (haveGeo)
		{
			files.AddRange(Directory.GetFiles(geo, "*.pak").OrderBy(x => x, StringComparer.OrdinalIgnoreCase));
			string lod = geo + "-lod";   // Part I maps: the streets / midground / alley levels the game streams around the map (the near levels alone left the streets missing)
			if (Directory.Exists(lod))
			{
				files.AddRange(Directory.GetFiles(lod, "*.pak").OrderBy(x => x, StringComparer.OrdinalIgnoreCase));
			}
		}
		EnqueueImports(files);
		if (!haveGeo && MenuStage.IsStageKey(_sceneKey))
		{
			NoticeKit($"No geometry for {_sceneKey}: run  python tools/maps/editor_menu_stage.py prepare {_sceneKey!.Substring(5)}  (in the customize checkout), then Open Map again.");
		}
		else if (!haveGeo && MarkerKey(path) != null)
		{
			ExtractGeometry(_sceneKey!, geo);
		}
		OnStageSceneOpened();
	}

	/// <summary>No geometry folder yet: run tools/maps/editor_geometry.py &lt;key&gt; (reads the game archives, CPU only), then import what it wrote.</summary>
	private void ExtractGeometry(string key, string geoDir)
	{
		string? repo = new[] { _settings.ToolsRepo ?? "", MapKit.RepoOverride, CollisionCache.RepoRoot ?? "" }.FirstOrDefault(r => r.Length > 0 && File.Exists(Path.Combine(r, "tools", "maps", "editor_geometry.py")));
		if (repo == null)
		{
			NoticeKit($"No geometry for {key}. Run: python tools/maps/editor_geometry.py {key}   (in a repo checkout), then Open Map again.");
			return;
		}
		NoticeKit($"Extracting the geometry of {key} from the game archives (editor_geometry.py)... this can take a minute.");
		SetSceneStatus($"Extracting geometry for {key}...");
		Task.Run(() =>
		{
			try
			{
				ProcessStartInfo psi = new ProcessStartInfo("python") { WorkingDirectory = repo, UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
				psi.ArgumentList.Add(Path.Combine("tools", "maps", "editor_geometry.py"));
				psi.ArgumentList.Add(key);
				using Process? p = Process.Start(psi);
				p?.StandardOutput.ReadToEnd();
				p?.WaitForExit(600000);
			}
			catch (Exception ex)
			{
				Log.Warn("editor_geometry.py failed: " + ex.Message);
			}
		}).ContinueWith(_ => Dispatcher.BeginInvoke((Action)delegate
		{
			if (!string.Equals(_sceneKey, key, StringComparison.OrdinalIgnoreCase))
			{
				return;   // another scene was opened meanwhile
			}
			string[] dirs = { geoDir, Path.Combine(repo, "maps-edit", key, "geometry") };
			string[] found = dirs.Where(Directory.Exists).SelectMany(d => Directory.GetFiles(d, "*.pak")).GroupBy(Path.GetFileName).Select(g => g.First()).OrderBy(x => x, StringComparer.OrdinalIgnoreCase).ToArray();
			if (found.Length == 0)
			{
				NoticeKit($"Geometry extraction for {key} produced nothing (game folder / python?). Markers only.");
				SetSceneStatus("");
				return;
			}
			EnqueueImports(found);
			NoticeKit($"Importing {found.Length} geometry pak(s) of {key}.");
		}));
	}

	/// <summary>Import of a marker pak (maps-edit/&lt;key&gt;/&lt;key&gt;.pak): true = handled here (opened as a new scene, or cancelled), false = merge it.</summary>
	private bool GuardMarkerImport(string file)
	{
		string? key = MarkerKey(file);
		if (key == null)
		{
			return false;
		}
		bool empty = _document.Spawners.Count == 0 && (_viewport == null || !_viewport.MapItems.Any());
		if (empty && _savePath == null)
		{
			OpenSceneFile(file);
			return true;
		}
		MessageBoxResult r = MessageBox.Show(this,
			$"'{Path.GetFileName(file)}' is the marker pak of map '{key}'.\n\nThe open scene is {SceneLabel}; Ctrl+S saves into THAT file.\n\n" +
			"Yes = open it as a new scene (recommended; asks to save the current one)\nNo = merge it into the current scene (the markers will be saved into the current scene's file)\nCancel = do nothing",
			"Import marker pak", MessageBoxButton.YesNoCancel, MessageBoxImage.Warning);
		if (r == MessageBoxResult.Cancel)
		{
			return true;
		}
		if (r == MessageBoxResult.Yes)
		{
			OpenSceneFile(file);
			return true;
		}
		if (!string.Equals(key, _sceneKey, StringComparison.OrdinalIgnoreCase))
		{
			_mergedKeys.Add(key);
		}
		return false;
	}

	/// <summary>Before writing `path`: the scene must not hold another map's markers / geometry. False = cancelled.</summary>
	private bool ConfirmSaveTarget(string path)
	{
		string key = MarkerKey(path) ?? Path.GetFileNameWithoutExtension(path);
		List<string> problems = new List<string>();
		foreach (string k in _mergedKeys.Where(k => !string.Equals(k, key, StringComparison.OrdinalIgnoreCase)))
		{
			problems.Add($"markers merged from map '{k}'");
		}
		string? dir = Path.GetDirectoryName(path);
		string geo = dir != null ? Path.Combine(dir, "geometry") : "";
		if (_viewport != null && MarkerKey(path) != null && Directory.Exists(geo))
		{
			HashSet<string> own = new HashSet<string>(Directory.GetFiles(geo, "*.pak").Select(Path.GetFileName)!, StringComparer.OrdinalIgnoreCase);
			if (Directory.Exists(geo + "-lod"))
			{
				own.UnionWith(Directory.GetFiles(geo + "-lod", "*.pak").Select(Path.GetFileName)!);
			}
			List<string> foreign = _viewport.MapItems.Select(i => i.Source).Where(s => s.Length > 0 && !own.Contains(s)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
			if (foreign.Count > 0)
			{
				problems.Add($"geometry that is not in {key}\\geometry ({string.Join(", ", foreign.Take(4))}{(foreign.Count > 4 ? ", ..." : "")})");
			}
		}
		if (problems.Count == 0)
		{
			return true;
		}
		return MessageBox.Show(this, $"This scene is saved as {Path.GetFileName(path)} (map '{key}') but contains:\n\n  - {string.Join("\n  - ", problems)}\n\nThat usually means another map was imported on top. Save anyway?",
			"Save: wrong map?", MessageBoxButton.YesNo, MessageBoxImage.Warning) == MessageBoxResult.Yes;
	}
}
