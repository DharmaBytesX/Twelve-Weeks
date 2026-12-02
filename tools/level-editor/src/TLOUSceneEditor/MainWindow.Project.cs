using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Newtonsoft.Json.Linq;
using TLOUSceneEditor.Core;
using TLOUSceneEditor.UI;
using TLOUSceneEditor.Unity;
using TLOUSceneEditor.Viewport;
using U = TLOUSceneEditor.Unity.UnityLook;

namespace TLOUSceneEditor;

/// <summary>
/// The scene side of the Project window (ProjectPanel.Files.cs, Core/ProjectStore): saving and placing prefabs, opening scenes and files,
/// material assets (editor preview only), and the Save Prefab dialog.
/// </summary>
public partial class MainWindow
{
	/// <summary>Maps whose build cannot take level prefabs (they have no sp_maps.json entry).</summary>
	private static readonly string[] NoLevelPrefabMaps = { "forest", "gas-station", "school", "shipyard", "resort", "seraphite-camp", "houses" };

	private readonly Dictionary<string, ViewportHost.ProjectMaterial> _materials = new Dictionary<string, ViewportHost.ProjectMaterial>();
	private Dictionary<string, string> _matPending = new Dictionary<string, string>();   // this scene's saved assignments that have no object yet (still loading)
	private bool _projectWired;

	private string LevelPrefabSpecDir => Path.Combine(_settings.ToolsRepo ?? "", "tools", "maps", "data", "level-prefabs");

	private void SetUpProject()
	{
		if (_project == null || _projectWired)
		{
			return;
		}
		_projectWired = true;
		LevelPrefabs.CacheRoot = CollisionCache.RepoRoot is string rr ? Path.Combine(rr, "re", "maps", "level-prefab-cache") : "";
		try
		{
			string root = Environment.GetEnvironmentVariable("T2R_EDITOR_PROJECTDIR") is { Length: > 0 } dir ? dir : Path.Combine(MapsEditRoot, "Project");
			ProjectStore.Init(root);
			int n = ProjectStore.SyncLevelPrefabs(LevelPrefabSpecDir);
			if (n > 0)
			{
				Log.Info($"Project: {n} saved prefab(s) added to {ProjectStore.DefaultPrefabFolder}.");
			}
		}
		catch (Exception ex)
		{
			Log.Warn("Project folder not available: " + ex.Message);
		}
		ProjectStore.Changed += () => _project?.QueueReload();
		_project.MapList = ListMaps;
		_project.CanCreatePrefab = () => _document.Selection.Count > 0 || (_viewport?.SelectedMapItem?.RecordOffset ?? -1) >= 0;
		_project.PrefabRequested += (objs, folder) => CreateGroupPrefab(objs, objs != null ? folder : null);
		_project.SceneRequested += NewSceneAsset;
		_project.OpenRequested += OpenProjectAsset;
		_project.AssignRequested += a => AssignMaterialToSelection(a.File!);
		_project.FindUsesRequested += SelectUses;
		_project.CountUses = a => UsesOf(a).Spawners.Count + UsesOf(a).Items.Count;
		_project.ReimportRequested += a =>
		{
			if ((string?)ProjectStore.ReadJson(a.File!)?["name"] is { Length: > 0 } name)
			{
				ExtractLevelPrefab(name, null);
			}
		};
		if (_assetInspector != null)
		{
			_assetInspector.ExtraFor = InspectorExtra;
			_assetInspector.OpenRequested += OpenProjectAsset;
			_assetInspector.AssignRequested += a => AssignMaterialToSelection(a.File!);
		}
		if (_viewport != null)
		{
			_viewport.MapGeometryCompleted += ResolveMaterialUse;
			_viewport.DrawModeApplied += () => _viewport.ReapplyProjectMaterials();
			_viewport.DrawModeProgress += (d, t) =>
			{
				if (d >= t)
				{
					_viewport.ReapplyProjectMaterials();
				}
			};
		}
	}

	private static List<(string Key, string Detail)> ListMaps()
	{
		List<(string, string)> r = new List<(string, string)>();
		try
		{
			foreach (string d in Directory.GetDirectories(MapsEditRoot).OrderBy(x => x, StringComparer.OrdinalIgnoreCase))
			{
				string key = Path.GetFileName(d);
				if (File.Exists(Path.Combine(d, key + ".pak")))
				{
					r.Add((key, "map scene"));
				}
			}
		}
		catch (Exception ex)
		{
			Log.Warn("map list: " + ex.Message);
		}
		return r;
	}

	// ------------------------------------------------------------------ open

	private void OpenProjectAsset(AssetEntry a)
	{
		if (a.Id.StartsWith("scene:", StringComparison.Ordinal))
		{
			string key = a.Id.Substring(6);
			string pak = Path.Combine(MapsEditRoot, key, key + ".pak");
			if (PrepareFromSource(pak))
			{
				OpenSceneFile(pak);
			}
			return;
		}
		if (a.File == null)
		{
			return;
		}
		string full = ProjectStore.Full(a.File);
		switch (a.Kind)
		{
		case AssetKind.Scene:
			OpenSceneFile(full);
			break;
		case AssetKind.Mesh:
			DccImport(full, live: false);
			break;
		case AssetKind.Texture:
		case AssetKind.Text:
			try
			{
				Process.Start(new ProcessStartInfo(full) { UseShellExecute = true })?.Dispose();
			}
			catch (Exception ex)
			{
				Log.Warn($"{a.Name} could not be opened: {ex.Message}");
			}
			break;
		default:
			ProjectPanel.ShowInExplorer(full);   // an unknown file type is never run from here
			break;
		}
	}

	/// <summary>Create > Scene: an empty scene file (no level geometry), opened by double-click.</summary>
	private void NewSceneAsset(string folder)
	{
		try
		{
			string rel = ProjectStore.Unique(folder, "New Scene.pak");
			PackageWriter.BuildPackage(ProjectStore.Full(rel), new List<Spawner>(), null, null, null, null);
			_project?.Reveal(rel, rename: true);
			NoticeKit("New empty scene. Double-click it to open it. It has no level around it.");
		}
		catch (Exception ex)
		{
			ThemedMessageBox.Show(this, "The scene could not be created:\n" + ex.Message, "New Scene");
		}
	}

	// ------------------------------------------------------------------ place

	/// <summary>True = the id was a Project entry and is done (or there is nothing to place).</summary>
	private bool PlaceProjectAsset(string id, (int X, int Y)? pixel)
	{
		if (_viewport == null || id.StartsWith("dir:", StringComparison.Ordinal) || id.StartsWith("key:", StringComparison.Ordinal))
		{
			return true;
		}
		if (id.StartsWith("scene:", StringComparison.Ordinal))
		{
			NoticeKit("Double-click a scene in the Project to open it.");
			return true;
		}
		if (!id.StartsWith("file:", StringComparison.Ordinal))
		{
			return false;
		}
		string rel = id.Substring(5);
		switch (ProjectStore.KindOf(rel))
		{
		case ProjectFileKind.LevelPrefab:
			PlaceLevelPrefab(rel, _viewport.GetPlacementPosition(pixel));
			break;
		case ProjectFileKind.Prefab:
			PlaceGroupPrefab(rel, _viewport.GetPlacementPosition(pixel));
			break;
		case ProjectFileKind.Material:
			if (pixel.HasValue)
			{
				DropMaterial(rel, pixel.Value);
			}
			else
			{
				AssignMaterialToSelection(rel);
			}
			break;
		case ProjectFileKind.Texture:
			if (pixel.HasValue)
			{
				// Unity: a texture dropped on an object makes a material of it
				JObject m = new JObject { ["type"] = "material", ["id"] = Guid.NewGuid().ToString("N"), ["color"] = "#FFFFFF", ["texture"] = rel };
				DropMaterial(ProjectStore.CreateJson(ProjectStore.Parent(rel), Path.GetFileNameWithoutExtension(rel) + ".mat", m), pixel.Value);
			}
			break;
		case ProjectFileKind.Mesh:
			DccImport(ProjectStore.Full(rel), live: false);
			break;
		default:
			NoticeKit("This kind of file cannot be placed in the scene.");
			break;
		}
		return true;
	}

	private void PlaceLevelPrefab(string rel, Vector3 at)
	{
		string name = (string?)ProjectStore.ReadJson(rel)?["name"] ?? "";
		if (name.Length == 0)
		{
			NoticeKit("This prefab file is damaged.");
			return;
		}
		if (!LevelPrefabs.IsReady(name))
		{
			NoticeKit("This prefab is not cut out of its level yet. Wait for it, or right-click it: Cut Out Again.");
			return;
		}
		Spawner s = SpawnerPresets.SimpleObject(at, _ => _document.GenerateSpawnerName("prefab-" + name + "-1"));
		s.ArtGroup = LevelPrefabs.ArtPrefix + name;
		s.SpawnerProperties.Clear();
		s.SpawnerNotes = "Level prefab. Move it and turn it around the vertical axis; scale and tilt are not built.";
		RunWithTicksSuspended(delegate
		{
			_document.AddSpawner(s);
			_document.Select(s);
		});
		Log.Info($"Placed prefab '{name}' as '{s.SpawnerName}' at {at.X:0.##}, {at.Y:0.##}, {at.Z:0.##}.");
		if (_sceneKey != null && NoLevelPrefabMaps.Contains(_sceneKey, StringComparer.OrdinalIgnoreCase))
		{
			NoticeKit($"Shown in the editor only: the map '{_sceneKey}' cannot be built with this kind of prefab yet.");
		}
	}

	private void PlaceGroupPrefab(string rel, Vector3 at)
	{
		List<Spawner> objs;
		try
		{
			objs = SpawnerJson.FromJson(File.ReadAllText(ProjectStore.Full(rel)));
		}
		catch (Exception ex)
		{
			NoticeKit("This prefab file is damaged: " + ex.Message);
			return;
		}
		if (objs.Count == 0)
		{
			NoticeKit("This prefab is empty.");
			return;
		}
		HashSet<string> taken = new HashSet<string>(_document.Spawners.Select(s => s.SpawnerName));
		foreach (Spawner s in objs)
		{
			s.Position += at;
			if (taken.Contains(s.SpawnerName))
			{
				s.SpawnerName = _document.GenerateSpawnerName(s.SpawnerName, taken);
			}
			taken.Add(s.SpawnerName);
		}
		RunWithTicksSuspended(delegate
		{
			_document.AddSpawners(objs);
			_document.SelectMany(objs);
		});
		Log.Info($"Placed prefab '{Path.GetFileNameWithoutExtension(rel)}': {objs.Count} object(s).");
	}

	/// <summary>Meshes for the previews: an art group, a level prefab, or a whole group prefab ("group:path|time").</summary>
	private List<MeshData> LoadPreviewMeshes(string art)
	{
		if (!art.StartsWith("group:", StringComparison.Ordinal))
		{
			return ViewportHost.LoadArtMeshes(art, _settings.GameDirectoryMain);
		}
		List<MeshData> all = new List<MeshData>();
		string rel = art.Substring(6).Split('|')[0];
		if (ProjectStore.ReadJson(rel)?["SPAWNER_GROUP"] is not JArray list)
		{
			return all;
		}
		Dictionary<string, List<MeshData>> cache = new Dictionary<string, List<MeshData>>(StringComparer.OrdinalIgnoreCase);
		foreach (JToken t in list.Take(60))
		{
			string a = (string?)t["ArtGroup"] ?? "";
			if (a.Length == 0)
			{
				continue;
			}
			if (!cache.TryGetValue(a, out List<MeshData>? meshes))
			{
				cache[a] = meshes = ViewportHost.LoadArtMeshes(a, _settings.GameDirectoryMain);
			}
			float[] p = Floats((string?)t["Position"], 3, 0f), e = Floats((string?)t["Rotation"], 3, 0f), sc = Floats((string?)t["Scale"], 3, 1f);
			Quaternion q = (string?)t["RotationQuat"] is { Length: > 0 } qs && Floats(qs, 4, 0f) is float[] qf ? new Quaternion(qf[0], qf[1], qf[2], qf[3]) : EulerMath.EulerDegreesToQuaternion(new Vector3(e[0], e[1], e[2]));
			Vector3 pos = new Vector3(p[0], p[1], p[2]), scale = new Vector3(sc[0], sc[1], sc[2]);
			foreach (MeshData m in meshes)
			{
				all.Add(new MeshData { Name = m.Name, Indices = m.Indices, UVs = m.UVs, Material = m.Material, MaterialId = m.MaterialId, Streams = m.Streams, Vertices = m.Vertices.Select(v => Vector3.Transform(v * scale, q) + pos).ToList() });
			}
		}
		return all;
	}

	private static float[] Floats(string? s, int n, float def)
	{
		float[] r = Enumerable.Repeat(def, n).ToArray();
		string[] parts = (s ?? "").Split(',');
		for (int i = 0; i < n && i < parts.Length; i++)
		{
			if (float.TryParse(parts[i], NumberStyles.Float, CultureInfo.InvariantCulture, out float f))
			{
				r[i] = f;
			}
		}
		return r;
	}

	// ------------------------------------------------------------------ save as prefab

	/// <summary>A prefab of scene objects (with their children). objects null = the selection; a selected level object becomes a level prefab.</summary>
	private void CreateGroupPrefab(List<Spawner>? objects, string? folder)
	{
		List<Spawner> roots = objects ?? _document.Selection.ToList();
		if (roots.Count == 0)
		{
			if (objects == null && _viewport?.SelectedMapItem is MapItem it)
			{
				SaveLevelPrefab(it);
				return;
			}
			NoticeKit("Select the object(s) for the prefab first.");
			return;
		}
		HashSet<Spawner> set = new HashSet<Spawner>(roots);
		bool grew = true;
		while (grew)
		{
			grew = false;
			foreach (Spawner s in _document.Spawners)
			{
				if (s.Parent != null && set.Contains(s.Parent) && set.Add(s))
				{
					grew = true;
				}
			}
		}
		List<Spawner> objs = _document.Spawners.Where(set.Contains).ToList();
		string first = objs[0].ArtGroup.Length > 0 ? objs[0].ArtGroup : objs[0].SpawnerName;
		(string Folder, string Name)? r = AskPrefabTarget(objs.Count == 1 ? $"1 object ({first})" : $"{objs.Count} objects", objs.Count == 1 ? first : "New Prefab", folder ?? ProjectStore.DefaultPrefabFolder, ".prefab");
		if (r == null)
		{
			return;
		}
		try
		{
			SaveGroupPrefabFile(objs, r.Value.Folder, r.Value.Name);
		}
		catch (Exception ex)
		{
			ThemedMessageBox.Show(this, "The prefab could not be saved:\n" + ex.Message, "Save Prefab");
		}
	}

	/// <summary>Writes the prefab (positions around its bottom centre) and shows it in the Project.</summary>
	private string SaveGroupPrefabFile(List<Spawner> objs, string folder, string name)
	{
		Vector3 lo = objs.Aggregate(new Vector3(float.MaxValue), (v, s) => Vector3.Min(v, s.Position));
		Vector3 hi = objs.Aggregate(new Vector3(float.MinValue), (v, s) => Vector3.Max(v, s.Position));
		Vector3 pivot = objs.Count == 1 ? objs[0].Position : new Vector3((lo.X + hi.X) * 0.5f, lo.Y, (lo.Z + hi.Z) * 0.5f);
		List<Spawner> copies = objs.Select(s => s.Clone()).ToList();
		Dictionary<Spawner, Spawner> map = objs.Zip(copies).ToDictionary(p => p.First, p => p.Second);
		for (int i = 0; i < copies.Count; i++)
		{
			copies[i].Position -= pivot;
			copies[i].Parent = objs[i].Parent != null && map.TryGetValue(objs[i].Parent!, out Spawner? np) ? np : null;
		}
		string rel = ProjectStore.Join(folder, name + ".prefab");
		ProjectStore.WriteJson(rel, ProjectPanel.GroupJson(copies));
		_project?.Reveal(rel);
		Log.Info($"Prefab saved: Project/{rel} ({objs.Count} object(s)).");
		NoticeKit($"Prefab saved in Project/{folder}. Drag it into the scene to place it.");
		return rel;
	}

	/// <summary>Unity's "where to put it": a name and a project folder. null = cancelled.</summary>
	private (string Folder, string Name)? AskPrefabTarget(string what, string name, string folder, string ext)
	{
		Window w = new Window { Width = 440, SizeToContent = SizeToContent.Height, ResizeMode = ResizeMode.NoResize };
		UnityManUiAccess.Prepare(w, this, "Save Prefab");
		StackPanel sp = new StackPanel { Margin = new Thickness(14) };
		TextBlock Label(string t, double top = 10) => new TextBlock { Text = t, Foreground = U.B(U.TextDim), Margin = new Thickness(0, top, 0, 3) };
		sp.Children.Add(new TextBlock { Text = what, Foreground = U.B(U.Text), TextTrimming = TextTrimming.CharacterEllipsis });
		sp.Children.Add(Label("Name"));
		TextBox tb = new TextBox { Text = name };
		sp.Children.Add(tb);
		sp.Children.Add(Label("Folder"));
		DockPanel row = new DockPanel();
		Button nf = new Button { Content = "New Folder...", Padding = new Thickness(8, 1, 8, 1), Margin = new Thickness(6, 0, 0, 0) };
		DockPanel.SetDock(nf, Dock.Right);
		row.Children.Add(nf);
		ComboBox cb = new ComboBox { MaxDropDownHeight = 320 };
		row.Children.Add(cb);
		sp.Children.Add(row);
		void Fill(string pick)
		{
			cb.Items.Clear();
			foreach (string f in new[] { "" }.Concat(ProjectStore.Folders()))
			{
				cb.Items.Add(new ComboBoxItem { Content = f.Length == 0 ? "Project" : "Project/" + f, Tag = f, IsSelected = string.Equals(f, pick, StringComparison.OrdinalIgnoreCase) });
			}
			if (cb.SelectedIndex < 0)
			{
				cb.SelectedIndex = 0;
			}
		}
		string Picked() => (string)((ComboBoxItem)cb.SelectedItem).Tag;
		Directory.CreateDirectory(ProjectStore.Full(ProjectStore.DefaultPrefabFolder));
		Fill(folder);
		TextBlock err = new TextBlock { Foreground = new SolidColorBrush(Color.FromRgb(0xF0, 0x80, 0x70)), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 0), Visibility = Visibility.Collapsed };
		sp.Children.Add(err);
		nf.Click += (_, _) =>
		{
			string? n = PromptText("New Folder", "Folder name:", "New Folder");
			if (n == null)
			{
				return;
			}
			if (ProjectStore.BadName(n) is string bad)
			{
				err.Text = bad;
				err.Visibility = Visibility.Visible;
				return;
			}
			try
			{
				Fill(ProjectStore.CreateFolder(Picked(), n.Trim()));
			}
			catch (Exception ex)
			{
				err.Text = ex.Message;
				err.Visibility = Visibility.Visible;
			}
		};
		StackPanel btns = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 14, 0, 0) };
		Button ok = new Button { Content = "Save", Width = 84, IsDefault = true, Margin = new Thickness(0, 0, 6, 0) };
		Button cancel = new Button { Content = "Cancel", Width = 84, IsCancel = true };
		(string, string)? result = null;
		ok.Click += (_, _) =>
		{
			string n = tb.Text.Trim();
			if (n.EndsWith(ext, StringComparison.OrdinalIgnoreCase))
			{
				n = n.Substring(0, n.Length - ext.Length);
			}
			if (ProjectStore.BadName(n) is string bad)
			{
				err.Text = bad;
				err.Visibility = Visibility.Visible;
				return;
			}
			if (File.Exists(ProjectStore.Full(ProjectStore.Join(Picked(), n + ext))) && !ThemedMessageBox.Confirm(w, $"'{n}' already exists in that folder. Replace it?", "Save Prefab", "Replace", "Cancel"))
			{
				return;
			}
			result = (Picked(), n);
			w.DialogResult = true;
		};
		btns.Children.Add(ok);
		btns.Children.Add(cancel);
		sp.Children.Add(btns);
		w.Content = sp;
		w.Loaded += (_, _) =>
		{
			tb.Focus();
			tb.SelectAll();
		};
		return w.ShowDialog() == true ? result : null;
	}

	// ------------------------------------------------------------------ uses

	private (List<Spawner> Spawners, List<MapItem> Items) UsesOf(AssetEntry a)
	{
		List<Spawner> s = new List<Spawner>();
		List<MapItem> items = new List<MapItem>();
		string? art = a.Kind == AssetKind.LevelPrefab ? a.FileArt : a.Id.StartsWith("art:", StringComparison.Ordinal) ? a.Id.Substring(4) : null;
		if (art != null)
		{
			s = _document.Spawners.Where(x => string.Equals(x.ArtGroup, art, StringComparison.OrdinalIgnoreCase)).ToList();
		}
		else if (a.Kind == AssetKind.Material && a.File != null && _viewport != null && (string?)ProjectStore.ReadJson(a.File)?["id"] is { Length: > 0 } id)
		{
			s = _viewport.SpawnerMaterials.Where(kv => kv.Value.Id == id && _document.Spawners.Contains(kv.Key)).Select(kv => kv.Key).ToList();
			items = _viewport.ItemMaterials.Where(kv => kv.Value.Id == id).Select(kv => kv.Key).ToList();
		}
		return (s, items);
	}

	private void SelectUses(AssetEntry a)
	{
		if (a.Kind == AssetKind.GroupPrefab)
		{
			NoticeKit("Objects placed from this prefab are normal objects, the scene does not remember where they came from.");
			return;
		}
		var (s, items) = UsesOf(a);
		if (s.Count > 0)
		{
			_document.SelectMany(s);
		}
		else if (items.Count > 0)
		{
			_document.Select(null);
			_viewport?.SelectMapItem(items[0], frame: true);
		}
		NoticeKit(s.Count + items.Count == 0 ? $"Nothing in this scene uses '{a.Name}'." : $"'{a.Name}' is used by {s.Count + items.Count} object(s) in this scene.");
	}

	// ------------------------------------------------------------------ materials (preview only)

	/// <summary>The viewport material of a .mat file, shared by every object that uses it.</summary>
	private ViewportHost.ProjectMaterial? LoadMaterial(string rel, bool reload = false)
	{
		JObject? j = ProjectStore.ReadJson(rel);
		if (j == null)
		{
			return null;
		}
		string id = (string?)j["id"] ?? "";
		if (id.Length == 0)
		{
			j["id"] = id = Guid.NewGuid().ToString("N");
			ProjectStore.WriteJson(rel, j);
		}
		if (_materials.TryGetValue(id, out ViewportHost.ProjectMaterial? m) && !reload)
		{
			return m;
		}
		ViewportHost.ProjectMaterial n = new ViewportHost.ProjectMaterial { Id = id };
		Color c = ProjectPanel.ParseColor((string?)j["color"]);
		n.Rgb = n.FlatRgb = (c.R << 16) | (c.G << 8) | c.B;
		if ((string?)j["texture"] is { Length: > 0 } tex)
		{
			try
			{
				ReadPixels(tex, c, n);
			}
			catch (Exception ex)
			{
				Log.Warn($"Material {rel}: texture {tex}: {ex.Message}");
			}
		}
		_materials[id] = n;
		return n;
	}

	private static void ReadPixels(string rel, Color tint, ViewportHost.ProjectMaterial m)
	{
		BitmapImage bi = new BitmapImage();
		using (MemoryStream ms = new MemoryStream(File.ReadAllBytes(ProjectStore.Full(rel))))
		{
			bi.BeginInit();
			bi.CacheOption = BitmapCacheOption.OnLoad;
			bi.StreamSource = ms;
			bi.EndInit();
		}
		BitmapSource src = bi;
		double k = 1024.0 / Math.Max(bi.PixelWidth, bi.PixelHeight);
		if (k < 1)
		{
			src = new TransformedBitmap(bi, new ScaleTransform(k, k));
		}
		src = new FormatConvertedBitmap(src, PixelFormats.Bgra32, null, 0);
		int w = src.PixelWidth, h = src.PixelHeight;
		byte[] px = new byte[w * h * 4];
		src.CopyPixels(px, w * 4, 0);
		long sr = 0, sg = 0, sb = 0;
		for (int i = 0; i < px.Length; i += 4)
		{
			byte r = (byte)(px[i + 2] * tint.R / 255), g = (byte)(px[i + 1] * tint.G / 255), b = (byte)(px[i] * tint.B / 255);
			px[i] = r;
			px[i + 1] = g;
			px[i + 2] = b;
			px[i + 3] = 255;
			sr += r;
			sg += g;
			sb += b;
		}
		long n = Math.Max(1, w * (long)h);
		m.Pixels = px;
		m.Width = w;
		m.Height = h;
		m.FlatRgb = ((int)(sr / n) << 16) | ((int)(sg / n) << 8) | (int)(sb / n);
	}

	private bool _matNoticeShown;

	private void MaterialNotice(string done)
	{
		NoticeKit(_matNoticeShown ? done : done + " Materials show in the editor only: the game keeps its own.");
		_matNoticeShown = true;
	}

	private void DropMaterial(string rel, (int X, int Y) pixel)
	{
		if (_viewport == null || LoadMaterial(rel) is not ViewportHost.ProjectMaterial m)
		{
			return;
		}
		var (s, it) = _viewport.PickForDrop(pixel.X, pixel.Y);
		if (s != null)
		{
			_viewport.SetProjectMaterial(s, m);
			MaterialNotice($"Material on '{s.SpawnerName}'.");
		}
		else if (it != null)
		{
			_viewport.SetProjectMaterial(it, m);
			MaterialNotice($"Material on '{it.Name}'.");
		}
		else
		{
			NoticeKit("Drop the material on an object.");
			return;
		}
		SaveMaterialUse();
	}

	private void AssignMaterialToSelection(string? rel)
	{
		if (_viewport == null)
		{
			return;
		}
		ViewportHost.ProjectMaterial? m = rel != null ? LoadMaterial(rel) : null;
		if (rel != null && m == null)
		{
			return;
		}
		int n = 0;
		foreach (Spawner s in _document.Selection)
		{
			_viewport.SetProjectMaterial(s, m);
			n++;
		}
		foreach (MapItem it in _viewport.SelectedMapItems.ToList())
		{
			_viewport.SetProjectMaterial(it, m);
			n++;
		}
		if (n == 0)
		{
			NoticeKit("Select the object(s) first.");
			return;
		}
		SaveMaterialUse();
		if (m != null)
		{
			MaterialNotice($"Material on {n} object(s).");
		}
	}

	private static string ItemKey(MapItem it) => "i:" + LevelStem(it) + "@" + it.RecordOffset.ToString("x") + "/" + it.Name;

	/// <summary>Which object has which material, per scene, in the Project's state file (the pak itself cannot hold it).</summary>
	private void SaveMaterialUse()
	{
		if (!ProjectStore.Ready || _viewport == null || string.IsNullOrEmpty(_sceneKey))
		{
			return;
		}
		JObject use = new JObject();
		foreach (KeyValuePair<string, string> kv in _matPending)
		{
			use[kv.Key] = kv.Value;
		}
		foreach (KeyValuePair<Spawner, ViewportHost.ProjectMaterial> kv in _viewport.SpawnerMaterials.Where(kv => _document.Spawners.Contains(kv.Key)))
		{
			use["s:" + kv.Key.SpawnerName] = kv.Value.Id;
		}
		foreach (KeyValuePair<MapItem, ViewportHost.ProjectMaterial> kv in _viewport.ItemMaterials)
		{
			use[ItemKey(kv.Key)] = kv.Value.Id;
		}
		JObject st = ProjectStore.State();
		JObject all = st["materials"] as JObject ?? new JObject();
		if (use.Count == 0 && all[_sceneKey] == null)
		{
			return;
		}
		if (use.Count == 0)
		{
			all.Remove(_sceneKey);
		}
		else
		{
			all[_sceneKey] = use;
		}
		st["materials"] = all;
		ProjectStore.SaveState(st);
	}

	/// <summary>A scene is being opened: its saved materials wait for their objects.</summary>
	private void LoadMaterialUse()
	{
		_viewport?.ClearProjectMaterials();
		_matPending = new Dictionary<string, string>();
		if (ProjectStore.Ready && !string.IsNullOrEmpty(_sceneKey) && ProjectStore.State()["materials"]?[_sceneKey] is JObject use)
		{
			foreach (KeyValuePair<string, JToken?> kv in use)
			{
				_matPending[kv.Key] = (string?)kv.Value ?? "";
			}
		}
	}

	private void ResolveMaterialUse()
	{
		if (_matPending.Count == 0 || _viewport == null)
		{
			_viewport?.ReapplyProjectMaterials();
			return;
		}
		Dictionary<string, string> files = new Dictionary<string, string>();
		foreach (string f in ProjectStore.Files().Where(f => f.EndsWith(".mat", StringComparison.OrdinalIgnoreCase)))
		{
			if ((string?)ProjectStore.ReadJson(f)?["id"] is { Length: > 0 } id)
			{
				files[id] = f;
			}
		}
		Dictionary<string, Spawner> sp = _document.Spawners.GroupBy(s => "s:" + s.SpawnerName).ToDictionary(g => g.Key, g => g.First());
		Dictionary<string, MapItem> items = _viewport.MapItems.GroupBy(ItemKey).ToDictionary(g => g.Key, g => g.First());
		foreach (KeyValuePair<string, string> kv in _matPending.ToList())
		{
			if (!files.TryGetValue(kv.Value, out string? rel) || LoadMaterial(rel) is not ViewportHost.ProjectMaterial m)
			{
				continue;   // the material was deleted: the entry waits, it may come back from the Recycle Bin
			}
			if (sp.TryGetValue(kv.Key, out Spawner? s))
			{
				_viewport.SetProjectMaterial(s, m);
			}
			else if (items.TryGetValue(kv.Key, out MapItem? it))
			{
				_viewport.SetProjectMaterial(it, m);
			}
			else
			{
				continue;
			}
			_matPending.Remove(kv.Key);
		}
	}

	/// <summary>A .mat was edited: every object that has it shows the new look.</summary>
	private void MaterialEdited(string rel)
	{
		if (_viewport == null || LoadMaterial(rel, reload: true) is not ViewportHost.ProjectMaterial m)
		{
			return;
		}
		foreach (Spawner s in _viewport.SpawnerMaterials.Where(kv => kv.Value.Id == m.Id).Select(kv => kv.Key).ToList())
		{
			_viewport.SetProjectMaterial(s, m);
		}
		foreach (MapItem it in _viewport.ItemMaterials.Where(kv => kv.Value.Id == m.Id).Select(kv => kv.Key).ToList())
		{
			_viewport.SetProjectMaterial(it, m);
		}
	}

	/// <summary>Inspector controls of a Project file (the material editor, a texture's image).</summary>
	private UIElement? InspectorExtra(AssetEntry a)
	{
		if (a.File == null)
		{
			return null;
		}
		if (a.Kind == AssetKind.Texture)
		{
			Image img = new Image { MaxHeight = 220, Stretch = Stretch.Uniform, Margin = new Thickness(0, 6, 0, 0) };
			ProjectPanel.LoadImage(a.File, 512, b => img.Source = b);
			return img;
		}
		return a.Kind == AssetKind.Material ? MaterialEditor(a) : null;
	}

	private UIElement MaterialEditor(AssetEntry a)
	{
		string rel = a.File!;
		JObject j = ProjectStore.ReadJson(rel) ?? new JObject();
		StackPanel sp = new StackPanel { Margin = new Thickness(0, 8, 0, 0) };
		Color col = ProjectPanel.ParseColor((string?)j["color"]);
		bool filling = false;
		DispatcherTimer save = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(180) };
		save.Tick += (_, _) =>
		{
			save.Stop();
			try
			{
				JObject now = ProjectStore.ReadJson(rel) ?? new JObject();
				now["color"] = j["color"];
				now["texture"] = j["texture"];
				ProjectStore.WriteJson(rel, now);
				MaterialEdited(rel);
			}
			catch (Exception ex)
			{
				Log.Warn("Material not saved: " + ex.Message);
			}
		};
		DockPanel Line(string label, UIElement value)
		{
			DockPanel d = new DockPanel { Margin = new Thickness(0, 2, 0, 2) };
			TextBlock t = new TextBlock { Text = label, Width = 110, Foreground = U.B(U.TextDim), VerticalAlignment = VerticalAlignment.Center };
			DockPanel.SetDock(t, Dock.Left);
			d.Children.Add(t);
			d.Children.Add(value);
			return d;
		}
		Border swatch = new Border { Width = 46, Height = 18, BorderBrush = U.B(U.Line), BorderThickness = new Thickness(1), Margin = new Thickness(0, 0, 6, 0) };
		TextBox hex = new TextBox { Width = 90 };
		StackPanel ch = new StackPanel { Orientation = Orientation.Horizontal };
		ch.Children.Add(swatch);
		ch.Children.Add(hex);
		sp.Children.Add(Line("Colour", ch));
		Slider[] sl = new Slider[3];
		void Show()
		{
			filling = true;
			swatch.Background = new SolidColorBrush(col);
			hex.Text = $"#{col.R:X2}{col.G:X2}{col.B:X2}";
			sl[0].Value = col.R;
			sl[1].Value = col.G;
			sl[2].Value = col.B;
			filling = false;
		}
		void Set(Color c)
		{
			col = c;
			j["color"] = $"#{c.R:X2}{c.G:X2}{c.B:X2}";
			Show();
			save.Stop();
			save.Start();
		}
		for (int i = 0; i < 3; i++)
		{
			sl[i] = new Slider { Minimum = 0, Maximum = 255, SmallChange = 1, LargeChange = 16, VerticalAlignment = VerticalAlignment.Center };
			sl[i].ValueChanged += (_, _) =>
			{
				if (!filling)
				{
					Set(Color.FromRgb((byte)sl[0].Value, (byte)sl[1].Value, (byte)sl[2].Value));
				}
			};
			sp.Children.Add(Line(i == 0 ? "Red" : i == 1 ? "Green" : "Blue", sl[i]));
		}
		hex.LostFocus += (_, _) =>
		{
			try
			{
				Color c = (Color)ColorConverter.ConvertFromString(hex.Text.Trim().StartsWith('#') ? hex.Text.Trim() : "#" + hex.Text.Trim());
				Set(Color.FromRgb(c.R, c.G, c.B));
			}
			catch
			{
				Show();
			}
		};
		hex.KeyDown += (_, e) =>
		{
			if (e.Key == System.Windows.Input.Key.Return)
			{
				System.Windows.Input.Keyboard.ClearFocus();
			}
		};
		ComboBox tex = new ComboBox { MaxDropDownHeight = 300 };
		string cur = (string?)j["texture"] ?? "";
		tex.Items.Add(new ComboBoxItem { Content = "None", Tag = "", IsSelected = cur.Length == 0 });
		foreach (string f in ProjectStore.Files().Where(f => ProjectStore.KindOf(f) == ProjectFileKind.Texture))
		{
			tex.Items.Add(new ComboBoxItem { Content = f, Tag = f, IsSelected = string.Equals(f, cur, StringComparison.OrdinalIgnoreCase) });
		}
		if (tex.SelectedIndex < 0)
		{
			tex.Items.Add(new ComboBoxItem { Content = cur + " (missing)", Tag = cur, IsSelected = true });
		}
		tex.SelectionChanged += (_, _) =>
		{
			if (tex.SelectedItem is ComboBoxItem { Tag: string t })
			{
				j["texture"] = t;
				save.Stop();
				save.Start();
			}
		};
		sp.Children.Add(Line("Texture", tex));
		StackPanel btns = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 8, 0, 0) };
		Button on = new Button { Content = "Assign to Selection", Padding = new Thickness(8, 2, 8, 2), Margin = new Thickness(0, 0, 6, 0) };
		on.Click += (_, _) => AssignMaterialToSelection(rel);
		Button off = new Button { Content = "Remove from Selection", Padding = new Thickness(8, 2, 8, 2) };
		off.Click += (_, _) => AssignMaterialToSelection(null);
		btns.Children.Add(on);
		btns.Children.Add(off);
		sp.Children.Add(btns);
		sp.Children.Add(new TextBlock { Text = "Shows in the editor only. The game draws its own materials.", Foreground = U.B(U.TextDim), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 0) });
		Show();
		return sp;
	}
}
