using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;
using Microsoft.Win32;
using Newtonsoft.Json.Linq;
using TLOUSceneEditor.Core;
using U = TLOUSceneEditor.Unity.UnityLook;
using Path = System.IO.Path;

namespace TLOUSceneEditor.Unity;

/// <summary>
/// The user's own part of the Project window (Core/ProjectStore, a real folder on disk): folder tree, create / rename / delete / duplicate / move /
/// import, right-click menus, drag and drop (inside the window, from Explorer, from the Hierarchy) and multi selection, like Unity's.
/// </summary>
public sealed partial class ProjectPanel
{
	/// <summary>Hierarchy drag payload: List&lt;Spawner&gt;.</summary>
	public const string HierarchyFormat = "T2RHierarchySpawners";

	private readonly List<AssetEntry> _multi = new List<AssetEntry>();
	private List<AssetEntry> _files = new List<AssetEntry>();
	private List<AssetEntry> _dirs = new List<AssetEntry>();
	private List<AssetEntry> _scenes = new List<AssetEntry>();
	private readonly List<AssetEntry> _builtInDirs = new List<AssetEntry>();
	private readonly HashSet<string> _collapsed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
	private bool _rebuilding;
	private string? _renameId;
	private Point _press;
	private AssetEntry? _pressEntry;
	private bool _pressCollapses;
	private DispatcherTimer? _reloadTimer;

	// ------------------------------------------------------------------ wired by the main window

	/// <summary>Open a file / scene (double-click).</summary>
	public event Action<AssetEntry>? OpenRequested;

	/// <summary>New prefab from the scene selection (null) or from dragged Hierarchy objects, into a project folder.</summary>
	public event Action<List<Spawner>?, string>? PrefabRequested;

	/// <summary>New empty scene file in a project folder.</summary>
	public event Action<string>? SceneRequested;

	/// <summary>Give a material to the scene selection.</summary>
	public event Action<AssetEntry>? AssignRequested;

	/// <summary>Select the scene objects that use an asset (Unity: Find References In Scene).</summary>
	public event Action<AssetEntry>? FindUsesRequested;

	/// <summary>Try the cut of a level prefab again.</summary>
	public event Action<AssetEntry>? ReimportRequested;

	/// <summary>The scene selection can become a prefab.</summary>
	public Func<bool>? CanCreatePrefab;

	/// <summary>How many scene objects use an asset (asked before a delete).</summary>
	public Func<AssetEntry, int>? CountUses;

	/// <summary>(key, detail) of the maps the Scenes folder lists.</summary>
	public Func<List<(string Key, string Detail)>>? MapList;

	// ------------------------------------------------------------------ paths

	/// <summary>Project folder of a tree key: "" = the root, null = a built-in folder / favourite.</summary>
	private static string? UserRel(string key)
	{
		if (key == DirAssets)
		{
			return "";
		}
		if (!key.StartsWith(DirAssets + "/", StringComparison.Ordinal))
		{
			return null;
		}
		string rel = key.Substring(DirAssets.Length + 1);
		string top = rel.Split('/')[0];
		return BuiltIn.Contains(top, StringComparer.OrdinalIgnoreCase) ? null : rel;
	}

	private static string KeyOf(string rel) => rel.Length == 0 ? DirAssets : DirAssets + "/" + rel;

	/// <summary>The user folder that is open, null in a built-in one.</summary>
	public string? CurrentFolderRel => UserRel(_folder);

	private IEnumerable<AssetEntry> FolderContent(string rel)
	{
		IEnumerable<AssetEntry> dirs = _dirs.Where(d => string.Equals(ProjectStore.Parent(d.File!), rel, StringComparison.OrdinalIgnoreCase));
		if (rel.Length == 0)
		{
			dirs = dirs.Concat(_builtInDirs);
		}
		return dirs.Concat(_files.Where(f => string.Equals(ProjectStore.Parent(f.File!), rel, StringComparison.OrdinalIgnoreCase)));
	}

	// ------------------------------------------------------------------ reading the folder

	/// <summary>The folder changed: read it again a moment later (many changes = one read).</summary>
	public void QueueReload()
	{
		Dispatcher.BeginInvoke(() =>
		{
			_reloadTimer ??= new DispatcherTimer(TimeSpan.FromMilliseconds(250), DispatcherPriority.Background, (_, _) =>
			{
				_reloadTimer!.Stop();
				if (_renameId == null)
				{
					ReloadProject();
				}
				else
				{
					_reloadTimer.Start();   // a name is being typed: wait
				}
			}, Dispatcher);
			_reloadTimer.Stop();
			_reloadTimer.Start();
		});
	}

	public void ReloadProject()
	{
		if (_builtInDirs.Count == 0)
		{
			foreach (string b in BuiltIn)
			{
				_builtInDirs.Add(new AssetEntry { Id = "key:" + DirAssets + "/" + b, Name = b, Kind = AssetKind.Folder, Folder = DirAssets, Detail = "built in" });
			}
		}
		if (MapList != null)
		{
			Dictionary<string, AssetEntry> oldScenes = _scenes.ToDictionary(x => x.Id);
			_scenes = MapList().Select(m => oldScenes.TryGetValue("scene:" + m.Key, out AssetEntry? o) ? o : new AssetEntry { Id = "scene:" + m.Key, Name = m.Key, Kind = AssetKind.Scene, Folder = DirScenes, Detail = m.Detail }).ToList();
		}
		if (!ProjectStore.Ready)
		{
			return;
		}
		Dictionary<string, AssetEntry> old = _files.Concat(_dirs).GroupBy(a => a.Id).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
		List<string> folders;
		List<AssetEntry> files = new List<AssetEntry>();
		try
		{
			folders = ProjectStore.Folders();
			foreach (string f in ProjectStore.Files())
			{
				files.Add(FileEntry(f, old));
			}
		}
		catch (Exception ex)
		{
			Log.Warn("Project folder: " + ex.Message);
			return;
		}
		_files = files;
		_dirs = folders.Select(f => old.TryGetValue("dir:" + f, out AssetEntry? o) && o.File == f ? o : new AssetEntry { Id = "dir:" + f, File = f, Name = Path.GetFileName(f), Kind = AssetKind.Folder, Folder = KeyOf(ProjectStore.Parent(f)) }).ToList();
		RebuildUserTree(folders);
		Refilter();
	}

	private static AssetEntry FileEntry(string rel, Dictionary<string, AssetEntry> old)
	{
		string full = ProjectStore.Full(rel);
		FileInfo fi = new FileInfo(full);
		long stamp = fi.Exists ? fi.LastWriteTimeUtc.Ticks : 0;
		ProjectFileKind k = ProjectStore.KindOf(rel);
		AssetEntry e = new AssetEntry
		{
			Id = "file:" + rel,
			File = rel,
			Stamp = stamp,
			Name = k is ProjectFileKind.Text or ProjectFileKind.Other or ProjectFileKind.Texture or ProjectFileKind.Mesh ? Path.GetFileName(rel) : Path.GetFileNameWithoutExtension(rel),
			Folder = KeyOf(ProjectStore.Parent(rel)),
			Kind = k switch
			{
				ProjectFileKind.LevelPrefab => AssetKind.LevelPrefab,
				ProjectFileKind.Prefab => AssetKind.GroupPrefab,
				ProjectFileKind.Material => AssetKind.Material,
				ProjectFileKind.Scene => AssetKind.Scene,
				ProjectFileKind.Texture => AssetKind.Texture,
				ProjectFileKind.Mesh => AssetKind.Mesh,
				ProjectFileKind.Text => AssetKind.Text,
				_ => AssetKind.File
			}
		};
		switch (e.Kind)
		{
		case AssetKind.LevelPrefab:
		{
			string name = (string?)ProjectStore.ReadJson(rel)?["name"] ?? "";
			e.FileArt = LevelPrefabs.ArtPrefix + name;
			e.Pending = !LevelPrefabs.IsReady(name);
			e.Detail = "prefab (baked object)" + (e.Pending ? "  not cut out yet" : "");
			break;
		}
		case AssetKind.GroupPrefab:
		{
			e.FileArt = "group:" + rel + "|" + stamp.ToString("x");
			int n = (ProjectStore.ReadJson(rel)?["SPAWNER_GROUP"] as JArray)?.Count ?? 0;
			e.Detail = $"prefab  {n} object{(n == 1 ? "" : "s")}";
			break;
		}
		case AssetKind.Material:
		{
			JObject? m = ProjectStore.ReadJson(rel);
			e.Swatch = ParseColor((string?)m?["color"]);
			e.Detail = "material" + ((string?)m?["texture"] is { Length: > 0 } t ? "  " + t : "");
			break;
		}
		case AssetKind.Scene:
			e.Detail = "scene";
			break;
		default:
			e.Detail = fi.Exists ? Size(fi.Length) : "";
			break;
		}
		if (old.TryGetValue(e.Id, out AssetEntry? o) && o.Stamp == e.Stamp && o.File == e.File && o.Pending == e.Pending && o.Kind == e.Kind)
		{
			return o;   // same file: keeps its thumbnail and its selection
		}
		return e;
	}

	private static string Size(long n) => n >= 1 << 20 ? $"{n / 1048576.0:0.#} MB" : n >= 1024 ? $"{n / 1024.0:0.#} KB" : n + " bytes";

	public static Color ParseColor(string? hex)
	{
		try
		{
			return hex is { Length: > 0 } ? (Color)ColorConverter.ConvertFromString(hex) : U.Rgb(0xC8, 0xC8, 0xC8);
		}
		catch
		{
			return U.Rgb(0xC8, 0xC8, 0xC8);
		}
	}

	private void RebuildUserTree(List<string> folders)
	{
		TreeViewItem root = _nodes[DirAssets];
		_rebuilding = true;
		try
		{
			foreach (string k in _nodes.Keys.Where(k => UserRel(k) is { Length: > 0 }).ToList())
			{
				TreeViewItem n = _nodes[k];
				if (!n.IsExpanded)
				{
					_collapsed.Add(k);
				}
				else
				{
					_collapsed.Remove(k);
				}
				_nodes.Remove(k);
				if (n.Parent is ItemsControl p)
				{
					p.Items.Remove(n);
				}
			}
			int at = 0;
			foreach (string f in folders)
			{
				string parent = ProjectStore.Parent(f);
				if (parent.Length == 0 && BuiltIn.Contains(f, StringComparer.OrdinalIgnoreCase))
				{
					continue;   // would hide a built-in folder of the same name
				}
				if (!_nodes.TryGetValue(KeyOf(parent), out TreeViewItem? p))
				{
					continue;
				}
				TreeViewItem n = Node(p, KeyOf(f), FolderIcon(), Path.GetFileName(f), f.Count(c => c == '/') + 1);
				n.IsExpanded = !_collapsed.Contains(KeyOf(f));
				if (parent.Length == 0)
				{
					p.Items.Remove(n);
					p.Items.Insert(at++, n);   // the user's folders first, then the built-in ones
				}
			}
			if (UserRel(_folder) is { Length: > 0 } cur && !folders.Contains(cur, StringComparer.OrdinalIgnoreCase))
			{
				string up = ProjectStore.Parent(cur);
				while (up.Length > 0 && !folders.Contains(up, StringComparer.OrdinalIgnoreCase))
				{
					up = ProjectStore.Parent(up);
				}
				_folder = KeyOf(up);   // the open folder is gone
			}
			if (_nodes.TryGetValue(_folder, out TreeViewItem? sel))
			{
				sel.IsSelected = true;
			}
		}
		finally
		{
			_rebuilding = false;
		}
		root.IsExpanded = true;
		UpdateCrumbs();
	}

	/// <summary>Opens the folder of a project file and selects it (after a save).</summary>
	public void Reveal(string rel, bool rename = false)
	{
		_search.Text = "";
		_typeFilter = "all";
		_reloadTimer?.Stop();
		ReloadProject();
		OpenFolder(KeyOf(ProjectStore.Parent(rel)));
		_folder = KeyOf(ProjectStore.Parent(rel));
		Refilter();
		AssetEntry? e = _list.FirstOrDefault(a => string.Equals(a.File, rel, StringComparison.OrdinalIgnoreCase));
		if (e == null)
		{
			return;
		}
		Select(e);
		if (rename)
		{
			BeginRename(e);
		}
		else if (e.Kind != AssetKind.Folder)
		{
			AssetSelected?.Invoke(e);
		}
	}

	// ------------------------------------------------------------------ operations

	private void Try(string what, Action act)
	{
		try
		{
			act();
		}
		catch (OperationCanceledException)
		{
		}
		catch (Exception ex)
		{
			Log.Warn($"Project: {what}: {ex.Message}");
			MessageBox.Show(Window.GetWindow(this)!, ex.Message, what, MessageBoxButton.OK, MessageBoxImage.Warning);
		}
	}

	public void NewFolder(string folder) => Try("New folder", () => Reveal(ProjectStore.CreateFolder(folder), rename: true));

	public void NewMaterial(string folder, string? texture = null) => Try("New material", () => Reveal(ProjectStore.CreateJson(folder, texture != null ? Path.GetFileNameWithoutExtension(texture) + ".mat" : "New Material.mat", new JObject
	{
		["type"] = "material",
		["id"] = Guid.NewGuid().ToString("N"),
		["color"] = texture != null ? "#FFFFFF" : "#C8C8C8",
		["texture"] = texture ?? ""
	}), rename: texture == null));

	private void NewText(string folder) => Try("New note", () => Reveal(ProjectStore.CreateText(folder, "New Note.txt", ""), rename: true));

	private void ImportDialog(string folder)
	{
		OpenFileDialog d = new OpenFileDialog { Title = "Import New Asset", Multiselect = true, Filter = "All files (*.*)|*.*|Textures|*.png;*.jpg;*.jpeg;*.bmp;*.tif|Meshes|*.glb;*.gltf;*.fbx;*.obj|Scenes and prefabs|*.pak;*.prefab;*.mat" };
		if (d.ShowDialog(Window.GetWindow(this)!) == true)
		{
			ImportFiles(d.FileNames, folder);
		}
	}

	private void ImportFiles(IEnumerable<string> paths, string folder)
	{
		string last = "";
		int n = 0;
		foreach (string p in paths)
		{
			Try("Import " + Path.GetFileName(p), () =>
			{
				last = ProjectStore.Import(p, folder);
				n++;
			});
		}
		if (n > 0)
		{
			Log.Info($"Project: imported {n} item(s) into {KeyOf(folder)}.");
			Reveal(last);
		}
	}

	/// <summary>The selected user files / folders (built-in entries cannot be changed).</summary>
	private List<AssetEntry> UserSelection() => _multi.Where(a => a.File != null).ToList();

	private void DeleteSelection(List<AssetEntry> sel)
	{
		if (sel.Count == 0)
		{
			return;
		}
		int uses = sel.Sum(a => CountUses?.Invoke(a) ?? 0);
		string what = sel.Count == 1 ? $"'{sel[0].Name}'" + (sel[0].Kind == AssetKind.Folder ? " and everything in it" : "") : $"{sel.Count} assets";
		string msg = $"Delete {what}?\n\nThe files go to the Recycle Bin, you can put them back from there."
			+ (uses > 0 ? $"\n\n{uses} object(s) in the open scene use it. They stay in the scene." : "");
		if (MessageBox.Show(Window.GetWindow(this)!, msg, "Delete", MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK)
		{
			return;
		}
		foreach (AssetEntry a in sel)
		{
			Try("Delete " + a.Name, () => ProjectStore.Delete(a.File!));
		}
		Select(null);
		ReloadProject();
	}

	private void DuplicateSelection(List<AssetEntry> sel)
	{
		string last = "";
		foreach (AssetEntry a in sel)
		{
			Try("Duplicate " + a.Name, () => last = ProjectStore.Duplicate(a.File!));
		}
		if (last.Length > 0)
		{
			Reveal(last);
		}
	}

	private void MoveInto(IEnumerable<string> rels, string folder)
	{
		string last = "";
		foreach (string r in rels)
		{
			Try("Move " + Path.GetFileName(r), () => last = ProjectStore.Move(r, folder));
		}
		if (last.Length > 0)
		{
			ReloadProject();
		}
	}

	public void BeginRename(AssetEntry a)
	{
		if (a.File == null)
		{
			return;
		}
		_renameId = a.Id;
		Relayout(true);
		int i = _list.IndexOf(a);
		if (i >= 0 && i / _cols < _rows.Count)
		{
			_grid.ScrollIntoView(_rows[i / _cols]);
		}
	}

	private TextBox RenameBox(AssetEntry a)
	{
		string name = Path.GetFileNameWithoutExtension(a.File!);
		if (a.Kind == AssetKind.Folder)
		{
			name = Path.GetFileName(a.File!);
		}
		TextBox tb = new TextBox { Text = name, FontSize = 11.5, Padding = new Thickness(1, 0, 1, 0), MinHeight = 0, MinWidth = 90, Background = U.B(U.Field), Foreground = Brushes.White, CaretBrush = Brushes.White, BorderBrush = U.B(U.Selection), BorderThickness = new Thickness(1) };
		bool done = false;
		void End(bool keep)
		{
			if (done)
			{
				return;
			}
			done = true;
			_renameId = null;
			string typed = tb.Text.Trim();
			if (!keep || typed.Length == 0 || typed == name)
			{
				Relayout(true);
				_grid.Focus();
				return;
			}
			bool ok = false;
			string to = "";
			Try("Rename", () =>
			{
				if (ProjectStore.Parent(a.File!).Length == 0 && a.Kind == AssetKind.Folder && BuiltIn.Contains(typed, StringComparer.OrdinalIgnoreCase))
				{
					throw new IOException($"'{typed}' is a built-in folder.");
				}
				to = ProjectStore.Rename(a.File!, typed);
				ok = true;
			});
			if (ok)
			{
				Reveal(to);
			}
			else
			{
				Relayout(true);
			}
			_grid.Focus();
		}
		tb.Loaded += (_, _) =>
		{
			tb.Focus();
			tb.SelectAll();
		};
		tb.PreviewKeyDown += (_, e) =>
		{
			if (e.Key == Key.Return || e.Key == Key.Escape)
			{
				End(e.Key == Key.Return);
				e.Handled = true;
			}
			e.Handled |= e.Key == Key.Tab;
		};
		tb.KeyDown += (_, e) => e.Handled = e.Key is Key.Delete or Key.Back or Key.Left or Key.Right or Key.Up or Key.Down or Key.F2;   // the grid's keys stay out of the name
		tb.LostKeyboardFocus += (_, _) => End(true);
		return tb;
	}

	public static void ShowInExplorer(string full)
	{
		try
		{
			ProcessStartInfo psi = new ProcessStartInfo("explorer.exe") { UseShellExecute = false };
			psi.Arguments = Directory.Exists(full) ? $"\"{full}\"" : $"/select,\"{full}\"";
			Process.Start(psi)?.Dispose();
		}
		catch (Exception ex)
		{
			Log.Warn("Explorer: " + ex.Message);
		}
	}

	// ------------------------------------------------------------------ menus

	private static MenuItem Add(ItemsControl m, string header, Action? act, string? keys = null, bool on = true)
	{
		MenuItem mi = new MenuItem { Header = header, IsEnabled = on && act != null };
		if (keys != null)
		{
			mi.InputGestureText = keys;
		}
		if (act != null)
		{
			mi.Click += (_, _) => act();
		}
		m.Items.Add(mi);
		return mi;
	}

	/// <summary>Unity's Create menu: new assets in a folder, then things that go straight into the scene.</summary>
	private void FillCreateMenu(ItemsControl m, string folder)
	{
		bool ready = ProjectStore.Ready;
		Add(m, "Folder", () => NewFolder(folder), on: ready);
		m.Items.Add(new Separator());
		Add(m, "Prefab from Selection", () => PrefabRequested?.Invoke(null, folder), on: ready && CanCreatePrefab?.Invoke() == true);
		Add(m, "Material", () => NewMaterial(folder), on: ready);
		Add(m, "Scene", () => SceneRequested?.Invoke(folder), on: ready);
		Add(m, "Text Note", () => NewText(folder), on: ready);
		m.Items.Add(new Separator());
		MenuItem go = new MenuItem { Header = "In Scene" };
		Add(go, "Empty (position marker)", () => PlaceRequested?.Invoke("preset:empty"));
		Add(go, "Simple Object (prop)", () => PlaceRequested?.Invoke("preset:simple"));
		Add(go, "Nav Blocker", () => PlaceRequested?.Invoke("preset:navblocker"));
		Add(go, "SS Process", () => PlaceRequested?.Invoke("preset:ssprocess"));
		m.Items.Add(go);
	}

	/// <summary>Right-click on an empty spot or on a folder of the tree.</summary>
	internal ContextMenu FolderMenu(string key)
	{
		string? rel = UserRel(key);
		ContextMenu m = new ContextMenu();
		MenuItem create = new MenuItem { Header = "Create" };
		FillCreateMenu(create, rel ?? "");
		m.Items.Add(create);
		m.Items.Add(new Separator());
		Add(m, "Show in Explorer", () => ShowInExplorer(ProjectStore.Full(rel!)), on: rel != null && ProjectStore.Ready);
		bool own = rel is { Length: > 0 };
		AssetEntry? dir = own ? _dirs.FirstOrDefault(d => string.Equals(d.File, rel, StringComparison.OrdinalIgnoreCase)) : null;
		Add(m, "Rename", dir == null ? null : () =>
		{
			Reveal(dir.File!);
			if (_selected != null)
			{
				BeginRename(_selected);
			}
		}, "F2");
		Add(m, "Duplicate", dir == null ? null : () => DuplicateSelection(new List<AssetEntry> { dir }), "Ctrl+D");
		Add(m, "Delete", dir == null ? null : () => DeleteSelection(new List<AssetEntry> { dir }), "Del");
		Add(m, "Copy Path", rel == null ? null : () => Copy(ProjectStore.Full(rel)));
		m.Items.Add(new Separator());
		Add(m, "Import New Asset...", () => ImportDialog(rel ?? ""), on: ProjectStore.Ready);
		Add(m, "Refresh", ReloadProject, "Ctrl+R");
		return m;
	}

	internal ContextMenu AssetMenu(AssetEntry a)
	{
		if (a.Id.StartsWith("key:", StringComparison.Ordinal))
		{
			ContextMenu k = new ContextMenu();
			Add(k, "Open", () => OpenFolder(a.Id.Substring(4)));
			return k;
		}
		ContextMenu m = new ContextMenu();
		bool file = a.File != null;
		List<AssetEntry> sel = UserSelection();
		string into = a.Kind == AssetKind.Folder ? a.File! : file ? ProjectStore.Parent(a.File!) : CurrentFolderRel ?? "";
		MenuItem create = new MenuItem { Header = "Create" };
		FillCreateMenu(create, into);
		m.Items.Add(create);
		m.Items.Add(new Separator());
		if (a.Kind == AssetKind.Folder)
		{
			Add(m, "Open", () => OpenFolder(KeyOf(a.File!)), "Enter");
		}
		else if (a.Kind is AssetKind.Scene or AssetKind.Texture or AssetKind.Mesh or AssetKind.Text or AssetKind.File)
		{
			Add(m, a.Kind == AssetKind.Scene ? "Open Scene" : "Open", () => OpenRequested?.Invoke(a), "Enter");
		}
		else if (a.Kind == AssetKind.Material)
		{
			Add(m, "Assign to Selected Objects", () => AssignRequested?.Invoke(a));
		}
		else
		{
			Add(m, "Place at View Centre", () => PlaceRequested?.Invoke(a.Id), "Enter", on: !a.Pending);
		}
		if (a.Kind is AssetKind.Prefab or AssetKind.Model && !file)
		{
			Add(m, "Apply to Selected Objects", ApplySelected);
			Add(m, "Create Prefab Asset", () => Try("Create prefab", () => Reveal(ProjectStore.CreateJson(ProjectStore.DefaultPrefabFolder, a.Name + ".prefab", ArtPrefab(a.Name)))), on: ProjectStore.Ready);
		}
		if (a.Kind == AssetKind.Texture)
		{
			Add(m, "Create Material from Texture", () => NewMaterial(ProjectStore.Parent(a.File!), a.File));
		}
		if (a.Kind == AssetKind.LevelPrefab)
		{
			Add(m, a.Pending ? "Cut Out Again" : "Reimport", () => ReimportRequested?.Invoke(a));
		}
		if (a.Kind is AssetKind.LevelPrefab or AssetKind.Material or AssetKind.Prefab or AssetKind.Model or AssetKind.GroupPrefab)
		{
			Add(m, "Find References In Scene", () => FindUsesRequested?.Invoke(a));
		}
		if (file)
		{
			m.Items.Add(new Separator());
			Add(m, "Show in Explorer", () => ShowInExplorer(ProjectStore.Full(a.File!)));
			Add(m, "Rename", () => BeginRename(a), "F2", on: sel.Count <= 1);
			Add(m, "Duplicate", () => DuplicateSelection(sel), "Ctrl+D");
			Add(m, "Delete", () => DeleteSelection(sel), "Del");
			Add(m, "Copy Path", () => Copy(ProjectStore.Full(a.File!)));
		}
		Add(m, "Copy Name", () => Copy(a.Name));
		if (_search.Text.Length > 0 && a.Folder.StartsWith(DirAssets, StringComparison.Ordinal))
		{
			Add(m, "Show in Folder", () =>
			{
				string f = a.Folder;
				_search.Text = "";
				OpenFolder(f);
				Select(a);
			});
		}
		m.Items.Add(new Separator());
		Add(m, "Import New Asset...", () => ImportDialog(into), on: ProjectStore.Ready);
		Add(m, "Refresh", ReloadProject, "Ctrl+R");
		return m;
	}

	private static JObject ArtPrefab(string art)
	{
		Spawner s = SpawnerPresets.SimpleObject(System.Numerics.Vector3.Zero, _ => art);
		s.ArtGroup = art;
		return GroupJson(new[] { s });
	}

	/// <summary>A group prefab file: the objects (positions relative to the prefab's pivot).</summary>
	public static JObject GroupJson(IEnumerable<Spawner> objects)
	{
		JObject o = new JObject { ["type"] = "group" };
		o["SPAWNER_GROUP"] = JObject.Parse(SpawnerJson.ToJson(objects))["SPAWNER_GROUP"];
		return o;
	}

	private static void Copy(string text)
	{
		try
		{
			Clipboard.SetText(text);
		}
		catch
		{
		}
	}

	// ------------------------------------------------------------------ input

	private void SetUpTreeInput()
	{
		_tree.AllowDrop = true;
		_tree.PreviewMouseRightButtonDown += (_, e) =>
		{
			if (TreeItemAt(e.OriginalSource as DependencyObject) is TreeViewItem t)
			{
				t.IsSelected = true;
				e.Handled = true;
			}
		};
		_tree.PreviewMouseRightButtonUp += (_, e) =>
		{
			string key = TreeItemAt(e.OriginalSource as DependencyObject)?.DataContext as string ?? DirAssets;
			if (key != "fav" && !key.StartsWith("fav:", StringComparison.Ordinal))
			{
				FolderMenu(key).IsOpen = true;
				e.Handled = true;
			}
		};
		Point press = default;
		string? pressRel = null;
		_tree.PreviewMouseLeftButtonDown += (_, e) =>
		{
			press = e.GetPosition(_tree);
			pressRel = TreeItemAt(e.OriginalSource as DependencyObject)?.DataContext is string k && UserRel(k) is { Length: > 0 } r ? r : null;
		};
		_tree.PreviewMouseMove += (_, e) =>
		{
			Point p = e.GetPosition(_tree);
			if (pressRel != null && e.LeftButton == MouseButtonState.Pressed && (Math.Abs(p.X - press.X) > 5 || Math.Abs(p.Y - press.Y) > 5))
			{
				string r = pressRel;
				pressRel = null;
				DragDrop.DoDragDrop(_tree, new DataObject(DragFormat, "dir:" + r), DragDropEffects.Move);
			}
		};
		_tree.PreviewKeyDown += (_, e) =>
		{
			string? rel = UserRel(_folder);
			AssetEntry? dir = rel is { Length: > 0 } ? _dirs.FirstOrDefault(d => string.Equals(d.File, rel, StringComparison.OrdinalIgnoreCase)) : null;
			if (dir != null && e.Key == Key.Delete)
			{
				DeleteSelection(new List<AssetEntry> { dir });
				e.Handled = true;
			}
			else if (dir != null && e.Key == Key.F2)
			{
				Reveal(dir.File!, rename: true);
				e.Handled = true;
			}
		};
		_tree.DragOver += (_, e) =>
		{
			e.Effects = DropEffect(e.Data, UserRel(TreeItemAt(e.OriginalSource as DependencyObject)?.DataContext as string ?? ""));
			e.Handled = true;
		};
		_tree.Drop += (_, e) =>
		{
			DropInto(e.Data, UserRel(TreeItemAt(e.OriginalSource as DependencyObject)?.DataContext as string ?? ""));
			e.Handled = true;
		};
	}

	private TreeViewItem? TreeItemAt(DependencyObject? d)
	{
		while (d != null && d != _tree)
		{
			if (d is TreeViewItem t)
			{
				return t;
			}
			d = d is Visual ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d);
		}
		return null;
	}

	private static DragDropEffects DropEffect(IDataObject data, string? folder)
	{
		if (folder == null || !ProjectStore.Ready)
		{
			return DragDropEffects.None;
		}
		if (data.GetDataPresent(DataFormats.FileDrop))
		{
			return DragDropEffects.Copy;
		}
		if (data.GetDataPresent(HierarchyFormat))
		{
			return DragDropEffects.Move;
		}
		return data.GetData(DragFormat) is string ids && Own(ids).Count > 0 ? DragDropEffects.Move : DragDropEffects.None;
	}

	private static List<string> Own(string ids) => ids.Split('\n').Where(i => i.StartsWith("file:", StringComparison.Ordinal) || i.StartsWith("dir:", StringComparison.Ordinal)).Select(i => i.Substring(i.IndexOf(':') + 1)).ToList();

	private void DropInto(IDataObject data, string? folder)
	{
		if (folder == null || !ProjectStore.Ready)
		{
			return;
		}
		if (data.GetData(DataFormats.FileDrop) is string[] files)
		{
			ImportFiles(files, folder);
		}
		else if (data.GetData(HierarchyFormat) is List<Spawner> sp && sp.Count > 0)
		{
			Dispatcher.BeginInvoke(() => PrefabRequested?.Invoke(sp, folder));   // after the drag ended: a dialog may open
		}
		else if (data.GetData(DragFormat) is string ids)
		{
			MoveInto(Own(ids), folder);
		}
	}

	/// <summary>The folder a drop at this place of the grid goes to: a folder tile, else the open folder.</summary>
	private string? DropFolderAt(DependencyObject? d)
	{
		AssetEntry? a = EntryAt(d);
		return a is { Kind: AssetKind.Folder } ? a.File : a == null || a.File != null ? CurrentFolderRel : null;
	}

	private void Activate(AssetEntry a)
	{
		if (a.Id.StartsWith("key:", StringComparison.Ordinal))
		{
			OpenFolder(a.Id.Substring(4));
		}
		else if (a.Kind == AssetKind.Folder)
		{
			OpenFolder(KeyOf(a.File!));
		}
		else if (a.Kind is AssetKind.Scene or AssetKind.Texture or AssetKind.Mesh or AssetKind.Text or AssetKind.File)
		{
			OpenRequested?.Invoke(a);
		}
		else if (a.Kind == AssetKind.Material)
		{
			AssetSelected?.Invoke(a);   // the Inspector edits it
		}
		else
		{
			PlaceRequested?.Invoke(a.Id);
		}
	}

	private void SetUpGridInput()
	{
		_grid.AllowDrop = true;
		_grid.PreviewMouseLeftButtonDown += (_, e) =>
		{
			if (IsInTextBox(e.OriginalSource as DependencyObject))
			{
				return;
			}
			_grid.Focus();   // also ends a rename
			_press = e.GetPosition(_grid);
			_pressCollapses = false;
			AssetEntry? a = _pressEntry = EntryAt(e.OriginalSource as DependencyObject);
			if (a == null)
			{
				Select(null);
				return;
			}
			if (Keyboard.Modifiers == ModifierKeys.Control)
			{
				if (_multi.Remove(a))
				{
					a.IsSelected = false;
					_selected = _multi.LastOrDefault();
				}
				else
				{
					_multi.Add(a);
					a.IsSelected = true;
					_selected = a;
				}
				UpdateStatus();
			}
			else if (Keyboard.Modifiers == ModifierKeys.Shift && _selected != null && _list.IndexOf(_selected) is int from && from >= 0)
			{
				AssetEntry anchor = _selected;
				int to = _list.IndexOf(a);
				foreach (AssetEntry o in _multi)
				{
					o.IsSelected = false;
				}
				_multi.Clear();
				for (int i = Math.Min(from, to); i <= Math.Max(from, to); i++)
				{
					_multi.Add(_list[i]);
					_list[i].IsSelected = true;
				}
				_selected = anchor;
				UpdateStatus();
			}
			else if (_multi.Count > 1 && _multi.Contains(a))
			{
				_pressCollapses = true;   // a click on a multi selection: one is picked on release, a drag takes all
			}
			else
			{
				Select(a);
				if (a.Kind != AssetKind.Folder)
				{
					AssetSelected?.Invoke(a);
				}
			}
			if (e.ClickCount == 2)
			{
				_pressEntry = null;
				Activate(a);
			}
			e.Handled = true;
		};
		_grid.PreviewMouseLeftButtonUp += (_, _) =>
		{
			if (_pressCollapses && _pressEntry != null)
			{
				Select(_pressEntry);
				AssetSelected?.Invoke(_pressEntry);
			}
			_pressCollapses = false;
			_pressEntry = null;
		};
		_grid.PreviewMouseMove += (_, e) =>
		{
			if (_pressEntry == null || e.LeftButton != MouseButtonState.Pressed)
			{
				return;
			}
			Point p = e.GetPosition(_grid);
			if (Math.Abs(p.X - _press.X) < 5 && Math.Abs(p.Y - _press.Y) < 5)
			{
				return;
			}
			AssetEntry a = _pressEntry;
			_pressEntry = null;
			_pressCollapses = false;
			List<AssetEntry> drag = _multi.Contains(a) ? _multi.ToList() : new List<AssetEntry> { a };
			DragDrop.DoDragDrop(_grid, new DataObject(DragFormat, string.Join("\n", drag.Select(x => x.Id))), DragDropEffects.Copy | DragDropEffects.Move);
		};
		_grid.DragOver += (_, e) =>
		{
			e.Effects = DropEffect(e.Data, DropFolderAt(e.OriginalSource as DependencyObject));
			e.Handled = true;
		};
		_grid.Drop += (_, e) =>
		{
			string? folder = DropFolderAt(e.OriginalSource as DependencyObject);
			if (e.Data.GetData(DragFormat) is string ids && Own(ids).Any(r => string.Equals(r, folder, StringComparison.OrdinalIgnoreCase)))
			{
				return;   // a folder dropped on itself
			}
			DropInto(e.Data, folder);
			e.Handled = true;
		};
		_grid.PreviewMouseRightButtonUp += (_, e) =>
		{
			if (IsInTextBox(e.OriginalSource as DependencyObject))
			{
				return;
			}
			AssetEntry? a = EntryAt(e.OriginalSource as DependencyObject);
			if (a == null)
			{
				Select(null);
				FolderMenu(_folder.StartsWith("fav:", StringComparison.Ordinal) ? DirAssets : _folder).IsOpen = true;
			}
			else
			{
				if (!_multi.Contains(a))
				{
					Select(a);
				}
				AssetMenu(a).IsOpen = true;
			}
			e.Handled = true;
		};
		_grid.PreviewKeyDown += Grid_PreviewKeyDown;
	}

	private bool IsInTextBox(DependencyObject? d)
	{
		while (d != null && d != _grid)
		{
			if (d is TextBox)
			{
				return true;
			}
			d = d is Visual ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d);
		}
		return false;
	}

	/// <summary>Keys the Project window keeps from the scene while it has the keyboard.</summary>
	public static bool OwnsKey(Key k, ModifierKeys m) => m switch
	{
		ModifierKeys.None => k is Key.Delete or Key.F2 or Key.Back or Key.Return or Key.Left or Key.Right or Key.Up or Key.Down,
		ModifierKeys.Control => k is Key.D or Key.R or Key.A or Key.F,
		ModifierKeys.Control | ModifierKeys.Shift => k is Key.N,
		_ => false
	};

	private void Grid_PreviewKeyDown(object sender, KeyEventArgs e)
	{
		if (_renameId != null || IsInTextBox(e.OriginalSource as DependencyObject))
		{
			return;
		}
		ModifierKeys mod = Keyboard.Modifiers;
		if (e.Key == Key.Back && mod == ModifierKeys.None)
		{
			int cut = _folder.LastIndexOf('/');
			if (cut > 0 && !_folder.StartsWith("fav:", StringComparison.Ordinal))
			{
				OpenFolder(_folder.Substring(0, cut));
			}
			e.Handled = true;
			return;
		}
		if (e.Key == Key.F && mod == ModifierKeys.Control)
		{
			_search.Focus();
			_search.SelectAll();
			e.Handled = true;
			return;
		}
		if (e.Key == Key.R && mod == ModifierKeys.Control)
		{
			ReloadProject();
			e.Handled = true;
			return;
		}
		if (e.Key == Key.A && mod == ModifierKeys.Control)
		{
			foreach (AssetEntry a in _list.Where(a => !_multi.Contains(a)))
			{
				a.IsSelected = true;
				_multi.Add(a);
			}
			_selected ??= _list.FirstOrDefault();
			UpdateStatus();
			e.Handled = true;
			return;
		}
		if (e.Key == Key.N && mod == (ModifierKeys.Control | ModifierKeys.Shift) && CurrentFolderRel is string cf)
		{
			NewFolder(cf);
			e.Handled = true;
			return;
		}
		if (_list.Count == 0)
		{
			return;
		}
		if (e.Key == Key.F2 && _selected?.File != null && mod == ModifierKeys.None)
		{
			BeginRename(_selected);
			e.Handled = true;
			return;
		}
		if (e.Key == Key.Delete)
		{
			DeleteSelection(UserSelection());
			e.Handled = true;   // never the scene's Delete while the Project has the keyboard
			return;
		}
		if (e.Key == Key.D && mod == ModifierKeys.Control)
		{
			DuplicateSelection(UserSelection());
			e.Handled = true;
			return;
		}
		int i = _selected != null ? _list.IndexOf(_selected) : -1;
		int step = mod != ModifierKeys.None ? 0 : e.Key switch { Key.Left => -1, Key.Right => 1, Key.Up => -_cols, Key.Down => _cols, _ => 0 };
		if (step != 0)
		{
			Select(_list[Math.Clamp(i < 0 ? 0 : i + step, 0, _list.Count - 1)]);
			if (_selected is { Kind: not AssetKind.Folder })
			{
				AssetSelected?.Invoke(_selected);
			}
			e.Handled = true;
		}
		else if (e.Key == Key.Return && _selected != null)
		{
			Activate(_selected);
			e.Handled = true;
		}
	}

	// ------------------------------------------------------------------ previews of user files

	internal static FrameworkElement MaterialBall(Color c, double size)
	{
		Color Mix(Color a, byte to, double k) => Color.FromRgb((byte)(a.R + (to - a.R) * k), (byte)(a.G + (to - a.G) * k), (byte)(a.B + (to - a.B) * k));
		RadialGradientBrush b = new RadialGradientBrush { GradientOrigin = new Point(0.35, 0.3), Center = new Point(0.45, 0.42), RadiusX = 0.62, RadiusY = 0.62 };
		b.GradientStops.Add(new GradientStop(Mix(c, 255, 0.55), 0));
		b.GradientStops.Add(new GradientStop(c, 0.45));
		b.GradientStops.Add(new GradientStop(Mix(c, 0, 0.62), 1));
		b.Freeze();
		return new Ellipse { Width = size * 0.86, Height = size * 0.86, Fill = b };
	}

	private static void AskFileThumb(AssetEntry a)
	{
		if (a.Thumb != null || a.ThumbAsked)
		{
			return;
		}
		a.ThumbAsked = true;
		string rel = a.File!;
		if (a.Kind == AssetKind.Material)
		{
			string? tex = (string?)ProjectStore.ReadJson(rel)?["texture"];
			if (string.IsNullOrEmpty(tex))
			{
				return;   // a plain colour: the ball icon says it all
			}
			Color col = a.Swatch ?? Colors.White;
			LoadImage(tex, 128, img =>
			{
				if (img != null)
				{
					a.Thumb = BallOf(img, col, 96);
				}
			});
			return;
		}
		LoadImage(rel, 128, img =>
		{
			if (img != null)
			{
				a.Thumb = img;
			}
		});
	}

	/// <summary>An image of the project, decoded small on a worker thread; done runs here.</summary>
	public static void LoadImage(string rel, int width, Action<BitmapSource?> done)
	{
		Dispatcher d = Dispatcher.CurrentDispatcher;
		Task.Run(() =>
		{
			BitmapSource? r = null;
			try
			{
				BitmapImage bi = new BitmapImage();
				using (MemoryStream ms = new MemoryStream(File.ReadAllBytes(ProjectStore.Full(rel))))
				{
					bi.BeginInit();
					bi.CacheOption = BitmapCacheOption.OnLoad;
					if (width > 0)
					{
						bi.DecodePixelWidth = width;
					}
					bi.StreamSource = ms;
					bi.EndInit();
				}
				bi.Freeze();
				r = bi;
			}
			catch (Exception ex)
			{
				Log.Warn($"Project image {rel}: {ex.Message}");
			}
			d.BeginInvoke(() => done(r));
		});
	}

	internal static ImageSource BallOf(BitmapSource img, Color tint, int size)
	{
		DrawingVisual v = new DrawingVisual();
		using (DrawingContext dc = v.RenderOpen())
		{
			Rect box = new Rect(2, 2, size - 4, size - 4);
			dc.PushClip(new EllipseGeometry(box));
			dc.DrawImage(img, box);
			if (tint != Colors.White)
			{
				dc.DrawRectangle(new SolidColorBrush(Color.FromArgb(0x70, tint.R, tint.G, tint.B)), null, box);
			}
			RadialGradientBrush shade = new RadialGradientBrush { GradientOrigin = new Point(0.35, 0.3), Center = new Point(0.45, 0.42), RadiusX = 0.62, RadiusY = 0.62 };
			shade.GradientStops.Add(new GradientStop(Color.FromArgb(0x70, 255, 255, 255), 0));
			shade.GradientStops.Add(new GradientStop(Color.FromArgb(0, 255, 255, 255), 0.45));
			shade.GradientStops.Add(new GradientStop(Color.FromArgb(0xB0, 0, 0, 0), 1));
			dc.DrawRectangle(shade, null, box);
			dc.Pop();
		}
		RenderTargetBitmap rt = new RenderTargetBitmap(size, size, 96, 96, PixelFormats.Pbgra32);
		rt.Render(v);
		rt.Freeze();
		return rt;
	}
}
