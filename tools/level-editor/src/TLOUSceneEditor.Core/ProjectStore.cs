using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Microsoft.VisualBasic.FileIO;
using Newtonsoft.Json.Linq;

namespace TLOUSceneEditor.Core;

public enum ProjectFileKind { Prefab, LevelPrefab, Material, Scene, Texture, Mesh, Text, Other }

/// <summary>
/// The Project window's own files (Unity: the Assets folder): a real folder, maps-edit/Project, that the user fills with folders, prefabs,
/// materials, scenes, textures, meshes and notes. Paths are relative to it with '/' ("Exported Prefabs/house.prefab"), "" = the root.
/// Nothing in here is read by the game build except through placed objects; deleting goes to the Recycle Bin.
/// </summary>
public static class ProjectStore
{
	public const string DefaultPrefabFolder = "Exported Prefabs";

	private const string StateFile = ".project.json";

	public static string Root { get; private set; } = "";

	public static bool Ready => Root.Length > 0;

	private static FileSystemWatcher? _watch;

	/// <summary>Something in the folder changed (from here or from Explorer). Raised on a worker thread.</summary>
	public static event Action? Changed;

	public static void Init(string root)
	{
		Root = root;
		Directory.CreateDirectory(Path.Combine(root, DefaultPrefabFolder));
		_watch?.Dispose();
		try
		{
			_watch = new FileSystemWatcher(root) { IncludeSubdirectories = true, NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite };
			FileSystemEventHandler h = (_, e) => Notify(e.Name);
			_watch.Created += h;
			_watch.Deleted += h;
			_watch.Changed += h;
			_watch.Renamed += (_, e) => Notify(e.Name);
			_watch.EnableRaisingEvents = true;
		}
		catch (Exception ex)
		{
			Log.Warn("Project folder: changes made in Explorer are not noticed (" + ex.Message + "); use Refresh.");
		}
	}

	private static void Notify(string? name)
	{
		if (name == null || !Path.GetFileName(name).StartsWith(".", StringComparison.Ordinal))
		{
			Changed?.Invoke();
		}
	}

	/// <summary>Absolute path of a project path; throws when it would leave the project folder.</summary>
	public static string Full(string rel)
	{
		string full = Path.GetFullPath(Path.Combine(Root, rel.Replace('/', Path.DirectorySeparatorChar)));
		string root = Path.GetFullPath(Root);
		if (!string.Equals(full, root, StringComparison.OrdinalIgnoreCase) && !full.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
		{
			throw new IOException("Not inside the Project folder: " + rel);
		}
		return full;
	}

	public static string Rel(string full) => Path.GetRelativePath(Root, full).Replace('\\', '/') is string r && r != "." ? r : "";

	public static string Parent(string rel)
	{
		int i = rel.LastIndexOf('/');
		return i < 0 ? "" : rel.Substring(0, i);
	}

	public static string Join(string folder, string name) => folder.Length == 0 ? name : folder + "/" + name;

	private static bool Hidden(string full) => Path.GetFileName(full).StartsWith(".", StringComparison.Ordinal);

	/// <summary>Every folder (relative), parents before children, sorted by name.</summary>
	public static List<string> Folders()
	{
		List<string> r = new List<string>();
		void Walk(string full)
		{
			foreach (string d in Directory.GetDirectories(full).Where(x => !Hidden(x)).OrderBy(x => x, StringComparer.OrdinalIgnoreCase))
			{
				r.Add(Rel(d));
				Walk(d);
			}
		}
		if (Ready && Directory.Exists(Root))
		{
			Walk(Root);
		}
		return r;
	}

	/// <summary>Every file (relative), sorted by name.</summary>
	public static List<string> Files()
	{
		if (!Ready || !Directory.Exists(Root))
		{
			return new List<string>();
		}
		return Directory.GetFiles(Root, "*", System.IO.SearchOption.AllDirectories).Where(f => !Hidden(f) && !f.EndsWith(".saving", StringComparison.OrdinalIgnoreCase))
			.Select(Rel).Where(r => !r.Split('/').Any(p => p.StartsWith(".", StringComparison.Ordinal)))
			.OrderBy(r => Path.GetFileName(r), StringComparer.OrdinalIgnoreCase).ToList();
	}

	public static ProjectFileKind KindOf(string rel)
	{
		switch (Path.GetExtension(rel).ToLowerInvariant())
		{
		case ".prefab":
			return IsLevelPrefab(rel) ? ProjectFileKind.LevelPrefab : ProjectFileKind.Prefab;
		case ".mat":
			return ProjectFileKind.Material;
		case ".pak":
			return ProjectFileKind.Scene;
		case ".png" or ".jpg" or ".jpeg" or ".bmp" or ".gif" or ".tif" or ".tiff":
			return ProjectFileKind.Texture;
		case ".glb" or ".gltf" or ".fbx" or ".obj":
			return ProjectFileKind.Mesh;
		case ".txt" or ".md" or ".json" or ".csv":
			return ProjectFileKind.Text;
		default:
			return ProjectFileKind.Other;
		}
	}

	public static bool IsLevelPrefab(string rel)
	{
		try
		{
			// level prefabs are tiny files with the type in the first line or two; a group prefab can be long, so only its head is read
			using StreamReader sr = new StreamReader(Full(rel));
			char[] head = new char[160];
			int n = sr.ReadBlock(head, 0, head.Length);
			return new string(head, 0, n).Contains("\"level\"", StringComparison.Ordinal);
		}
		catch
		{
			return false;
		}
	}

	public static JObject? ReadJson(string rel)
	{
		try
		{
			return JObject.Parse(File.ReadAllText(Full(rel)));
		}
		catch (Exception ex)
		{
			Log.Warn($"Project: {rel} could not be read: {ex.Message}");
			return null;
		}
	}

	public static void WriteJson(string rel, JObject o)
	{
		string f = Full(rel);
		Directory.CreateDirectory(Path.GetDirectoryName(f)!);
		string tmp = Path.Combine(Path.GetDirectoryName(f)!, "." + Path.GetFileName(f) + ".tmp");
		File.WriteAllText(tmp, o.ToString() + Environment.NewLine);
		File.Move(tmp, f, overwrite: true);
	}

	// ------------------------------------------------------------------ names

	/// <summary>null = fine, else why a file / folder cannot have this name.</summary>
	public static string? BadName(string name)
	{
		string n = name.Trim();
		if (n.Length == 0)
		{
			return "Type a name.";
		}
		if (n.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
		{
			return "A name cannot have any of these: \\ / : * ? \" < > |";
		}
		if (n.StartsWith(".", StringComparison.Ordinal) || n.EndsWith(".", StringComparison.Ordinal))
		{
			return "A name cannot start or end with a dot.";
		}
		string stem = n.Split('.')[0].ToUpperInvariant();
		if (stem is "CON" or "PRN" or "AUX" or "NUL" || (stem.Length == 4 && (stem.StartsWith("COM") || stem.StartsWith("LPT")) && char.IsDigit(stem[3])))
		{
			return "Windows does not allow the name " + n + ".";
		}
		return n.Length > 100 ? "The name is too long." : null;
	}

	/// <summary>"New Material.mat" -> "New Material 1.mat" when it exists (Unity's numbering).</summary>
	public static string Unique(string folder, string name)
	{
		string stem = Path.GetFileNameWithoutExtension(name), ext = Path.GetExtension(name);
		string dir = Full(folder);
		string n = name;
		for (int i = 1; File.Exists(Path.Combine(dir, n)) || Directory.Exists(Path.Combine(dir, n)); i++)
		{
			n = $"{stem} {i}{ext}";
		}
		return Join(folder, n);
	}

	// ------------------------------------------------------------------ operations (all return the new relative path)

	public static string CreateFolder(string folder, string name = "New Folder")
	{
		string rel = Unique(folder, name);
		Directory.CreateDirectory(Full(rel));
		Changed?.Invoke();
		return rel;
	}

	public static string CreateText(string folder, string name, string text)
	{
		string rel = Unique(folder, name);
		File.WriteAllText(Full(rel), text);
		Changed?.Invoke();
		return rel;
	}

	public static string CreateJson(string folder, string name, JObject o)
	{
		Directory.CreateDirectory(Full(folder));
		string rel = Unique(folder, name);
		WriteJson(rel, o);
		Changed?.Invoke();
		return rel;
	}

	/// <summary>Renames a file (the extension stays) or a folder.</summary>
	public static string Rename(string rel, string newName)
	{
		string full = Full(rel);
		bool dir = Directory.Exists(full);
		string name = newName.Trim();
		if (!dir && !name.EndsWith(Path.GetExtension(rel), StringComparison.OrdinalIgnoreCase))
		{
			name += Path.GetExtension(rel);
		}
		if (BadName(name) is string bad)
		{
			throw new IOException(bad);
		}
		string to = Join(Parent(rel), name);
		return MoveTo(rel, to);
	}

	/// <summary>Moves a file / folder into another folder.</summary>
	public static string Move(string rel, string folder)
	{
		string to = Join(folder, Path.GetFileName(rel));
		return string.Equals(to, rel, StringComparison.OrdinalIgnoreCase) ? rel : MoveTo(rel, to);
	}

	private static string MoveTo(string rel, string to)
	{
		if (rel.Length == 0)
		{
			throw new IOException("The Project folder itself cannot be moved or renamed.");
		}
		if (string.Equals(rel, to, StringComparison.Ordinal))
		{
			return rel;
		}
		string a = Full(rel), b = Full(to);
		bool caseOnly = string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
		if (!caseOnly && (File.Exists(b) || Directory.Exists(b)))
		{
			throw new IOException($"'{Path.GetFileName(to)}' already exists there.");
		}
		if (Directory.Exists(a))
		{
			if (!caseOnly && (to + "/").StartsWith(rel + "/", StringComparison.OrdinalIgnoreCase))
			{
				throw new IOException("A folder cannot go into itself.");
			}
			if (caseOnly)
			{
				string mid = a + ".~ren";
				Directory.Move(a, mid);
				a = mid;
			}
			Directory.Move(a, b);
		}
		else
		{
			File.Move(a, b);
		}
		Changed?.Invoke();
		return to;
	}

	public static string Duplicate(string rel)
	{
		string full = Full(rel);
		string to;
		if (Directory.Exists(full))
		{
			to = Unique(Parent(rel), Path.GetFileName(rel));
			FileSystem.CopyDirectory(full, Full(to));
			foreach (string f in Directory.GetFiles(Full(to), "*.mat", System.IO.SearchOption.AllDirectories))
			{
				NewId(Rel(f));
			}
		}
		else
		{
			to = Unique(Parent(rel), Path.GetFileName(rel));
			File.Copy(full, Full(to));
			NewId(to);
		}
		Changed?.Invoke();
		return to;
	}

	/// <summary>A copied material is a material of its own: objects keep the original.</summary>
	private static void NewId(string rel)
	{
		if (rel.EndsWith(".mat", StringComparison.OrdinalIgnoreCase) && ReadJson(rel) is JObject o)
		{
			o["id"] = Guid.NewGuid().ToString("N");
			WriteJson(rel, o);
		}
	}

	/// <summary>To the Windows Recycle Bin.</summary>
	public static void Delete(string rel)
	{
		if (rel.Length == 0)
		{
			throw new IOException("The Project folder itself cannot be deleted.");
		}
		string full = Full(rel);
		if (Directory.Exists(full))
		{
			FileSystem.DeleteDirectory(full, UIOption.OnlyErrorDialogs, RecycleOption.SendToRecycleBin);
		}
		else if (File.Exists(full))
		{
			FileSystem.DeleteFile(full, UIOption.OnlyErrorDialogs, RecycleOption.SendToRecycleBin);
		}
		if (string.Equals(rel, DefaultPrefabFolder, StringComparison.OrdinalIgnoreCase))
		{
			Directory.CreateDirectory(full);   // the default target of Save as Prefab always exists
		}
		Changed?.Invoke();
	}

	/// <summary>Copies a file or folder from anywhere into a project folder.</summary>
	public static string Import(string path, string folder)
	{
		string to = Unique(folder, Path.GetFileName(path.TrimEnd('\\', '/')));
		if (Directory.Exists(path))
		{
			string self = Full(to);
			if ((self + "\\").StartsWith(Path.GetFullPath(path).TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase))
			{
				throw new IOException("A folder cannot be imported into itself.");
			}
			FileSystem.CopyDirectory(path, self);
		}
		else
		{
			File.Copy(path, Full(to));
		}
		Changed?.Invoke();
		return to;
	}

	// ------------------------------------------------------------------ state (.project.json)

	private static string StatePath => Path.Combine(Root, StateFile);

	public static JObject State()
	{
		try
		{
			return File.Exists(StatePath) ? JObject.Parse(File.ReadAllText(StatePath)) : new JObject();
		}
		catch (Exception ex)
		{
			Log.Warn("Project state file unreadable: " + ex.Message);
			return new JObject();
		}
	}

	public static void SaveState(JObject o)
	{
		try
		{
			string tmp = StatePath + ".tmp";
			File.WriteAllText(tmp, o.ToString());
			File.Move(tmp, StatePath, overwrite: true);
		}
		catch (Exception ex)
		{
			Log.Warn("Project state file not saved: " + ex.Message);
		}
	}

	/// <summary>Every saved level prefab (tools/maps/data/level-prefabs) that never had a Project asset gets one in Exported Prefabs, once:
	/// an asset the user deleted or moved away does not come back.</summary>
	public static int SyncLevelPrefabs(string specDir)
	{
		if (!Ready || !Directory.Exists(specDir))
		{
			return 0;
		}
		JObject st = State();
		HashSet<string> known = new HashSet<string>((st["synced"] as JArray ?? new JArray()).Select(t => (string)t!), StringComparer.OrdinalIgnoreCase);
		HashSet<string> have = new HashSet<string>(Files().Where(f => f.EndsWith(".prefab", StringComparison.OrdinalIgnoreCase) && IsLevelPrefab(f)).Select(f => (string?)ReadJson(f)?["name"] ?? ""), StringComparer.OrdinalIgnoreCase);
		int added = 0;
		foreach (string f in Directory.GetFiles(specDir, "*.json").OrderBy(x => x, StringComparer.OrdinalIgnoreCase))
		{
			string name = Path.GetFileNameWithoutExtension(f);
			if (name.StartsWith("selftest-", StringComparison.OrdinalIgnoreCase) || !known.Add(name))
			{
				continue;
			}
			if (have.Contains(name))
			{
				continue;
			}
			try
			{
				JObject spec = JObject.Parse(File.ReadAllText(f));
				CreateJson(DefaultPrefabFolder, name + ".prefab", LevelPrefabs.Asset(name, (string?)spec["asset"] ?? "", (string?)spec["from_map"] ?? ""));
				added++;
			}
			catch (Exception ex)
			{
				Log.Warn($"Project: prefab {name}: {ex.Message}");
			}
		}
		st["synced"] = new JArray(known.OrderBy(x => x, StringComparer.OrdinalIgnoreCase).ToArray<object>());
		SaveState(st);
		return added;
	}

	public static void MarkSynced(string name)
	{
		JObject st = State();
		JArray a = st["synced"] as JArray ?? new JArray();
		if (!a.Any(t => string.Equals((string?)t, name, StringComparison.OrdinalIgnoreCase)))
		{
			a.Add(name);
			st["synced"] = a;
			SaveState(st);
		}
	}
}
