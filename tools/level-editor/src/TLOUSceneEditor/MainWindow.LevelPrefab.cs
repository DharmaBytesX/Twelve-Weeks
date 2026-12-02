using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using TLOUSceneEditor.Core;
using TLOUSceneEditor.UI;
using TLOUSceneEditor.Unity;
using TLOUSceneEditor.Viewport;

namespace TLOUSceneEditor;

/// <summary>
/// Save as Prefab for baked level objects (a house): the object becomes an extra LEVEL that holds only it
/// (tools/local/SceneEditor/PREFAB-LEVEL-PLAN.md, tools/maps/prefab_level.py). This writes the prefab spec
/// tools/maps/data/level-prefabs/&lt;name&gt;.json in the ToolsRepo (source level, placement record, margin, pivot = bottom centre)
/// and runs "prefab_level.py extract &lt;name&gt;" in the background: the level pak + -phys pak with everything else hidden, in
/// re/maps/level-prefab-cache/&lt;name&gt; of the main checkout. A map places copies through sp_maps.json "level_prefabs":
/// [{"name", "pos", "yaw"}] (sp_maps_build stages one renamed level per copy).
/// </summary>
public partial class MainWindow
{
	private static readonly Regex PrefabNameBad = new Regex("[^a-z0-9-]+");

	private static string PrefabSlug(string s)
	{
		string x = PrefabNameBad.Replace((s ?? "").Trim().ToLowerInvariant().Replace('_', '-').Replace(' ', '-'), "");
		x = Regex.Replace(x, "-{2,}", "-").Trim('-');
		if (x.StartsWith("res-", StringComparison.Ordinal))
		{
			x = x.Substring(4);   // res-neighborhood-house-f -> neighborhood-house-f
		}
		return x.Length > 40 ? x.Substring(0, 40).TrimEnd('-') : x;
	}

	/// <summary>Test hook (with T2R_EDITOR_QUIET=1 and T2R_EDITOR_OPENMAP): T2R_EDITOR_PREFABTEST=&lt;text&gt; saves the first baked object whose
	/// name holds the text as prefab "selftest-&lt;text&gt;" once the map is drawn (no prompt), waits for the extract, writes
	/// logs\selftest-prefab.txt and exits (0 = extract passed).</summary>
	private void MaybeRunPrefabSelfTest()
	{
		string? want = Environment.GetEnvironmentVariable("T2R_EDITOR_PREFABTEST");
		if (string.IsNullOrEmpty(want) || _viewport == null)
		{
			return;
		}
		bool done = false;
		_viewport.MapGeometryCompleted += () =>
		{
			if (done)
			{
				return;
			}
			done = true;
			MapItem? it = _viewport.MapItems.Where(i => i.RecordOffset >= 0 && i.Name.Contains(want, StringComparison.OrdinalIgnoreCase)).OrderByDescending(i => i.Triangles).FirstOrDefault();
			if (it == null)
			{
				File.WriteAllText(Path.Combine(AppPaths.LogDirectory, "selftest-prefab.txt"), "FAIL no baked object named " + want);
				Environment.Exit(1);
			}
			SaveLevelPrefab(it!, "selftest-" + PrefabSlug(want), (code, lines) =>
			{
				File.WriteAllLines(Path.Combine(AppPaths.LogDirectory, "selftest-prefab.txt"), new[] { code == 0 ? "PASS" : "FAIL exit " + code, $"item {it!.Name} record 0x{it.RecordOffset:x} level {LevelStem(it)}" }.Concat(lines));
				Environment.Exit(code == 0 ? 0 : 1);
			});
		};
	}

	/// <summary>Writes the prefab spec of a baked object and starts the extract.</summary>
	private void SaveLevelPrefab(MapItem it) => SaveLevelPrefab(it, null, null);

	private void SaveLevelPrefab(MapItem it, string? fixedName, Action<int, string[]>? onDone)
	{
		if (it.RecordOffset < 0)
		{
			Log.Warn("Save as Prefab: this object has no placement record (world-space mesh), it cannot become a prefab.");
			return;
		}
		string tools = _settings.ToolsRepo ?? "";
		string script = Path.Combine(tools, "tools", "maps", "prefab_level.py");
		if (!File.Exists(script))
		{
			ThemedMessageBox.Show(this, $"{script} not found (Settings: ToolsRepo).", "Save as Prefab");
			return;
		}
		string folder = ProjectStore.DefaultPrefabFolder;
		string? typed = fixedName;
		if (typed == null)
		{
			if (!ProjectStore.Ready)
			{
				ThemedMessageBox.Show(this, "The Project folder is not available (see the Console).", "Save as Prefab");
				return;
			}
			(string Folder, string Name)? target = AskPrefabTarget($"Level object: {BakedMove.AssetName(it)}", PrefabSlug(BakedMove.AssetName(it)), folder, ".prefab");
			if (target == null)
			{
				return;
			}
			folder = target.Value.Folder;
			typed = target.Value.Name;
		}
		string name = PrefabSlug(typed);
		if (name.Length == 0)
		{
			ThemedMessageBox.Show(this, "The name needs at least one letter or digit.", "Save as Prefab");
			return;
		}
		string dir = Path.Combine(tools, "tools", "maps", "data", "level-prefabs");
		string file = Path.Combine(dir, name + ".json");
		if (fixedName == null && File.Exists(file) && !ThemedMessageBox.Confirm(this, $"A level prefab named '{name}' exists already. Replace it? Copies of it that are placed in maps change too.", "Save as Prefab", "Replace", "Cancel"))
		{
			return;
		}
		var (parts, dressing) = BakedMove.Group(_viewport?.MapItems ?? Array.Empty<MapItem>(), it);
		var (lo, hi) = BakedMove.Bounds(parts);   // not the dressing: things beside it pulled the pivot out of the object
		static double R(float v) => Math.Round(v, 3);
		JObject spec = new JObject
		{
			["name"] = name,
			["level"] = LevelStem(it),
			["record"] = "0x" + it.RecordOffset.ToString("x"),
			["margin"] = 0.3,
			["pivot"] = new JArray(R((lo.X + hi.X) * 0.5f), R(lo.Y), R((lo.Z + hi.Z) * 0.5f)),
			["asset"] = BakedMove.AssetName(it),
			["from_map"] = _sceneKey ?? ""
		};
		try
		{
			Directory.CreateDirectory(dir);
			File.WriteAllText(file, spec.ToString() + Environment.NewLine);
		}
		catch (Exception ex)
		{
			ThemedMessageBox.Show(this, "The prefab spec could not be written:\n" + ex.Message, "Save as Prefab");
			return;
		}
		if (fixedName == null)
		{
			try
			{
				string rel = ProjectStore.Join(folder, typed + ".prefab");
				ProjectStore.WriteJson(rel, LevelPrefabs.Asset(name, BakedMove.AssetName(it), _sceneKey ?? ""));
				ProjectStore.MarkSynced(name);
				_project?.Reveal(rel);
			}
			catch (Exception ex)
			{
				Log.Warn($"Prefab '{name}': no Project asset written: {ex.Message}");
			}
		}
		Log.Info($"Prefab '{name}': {BakedMove.AssetName(it)} ({LevelStem(it)} record 0x{it.RecordOffset:x}) -> {file}. Extracting the prefab level (about 2 minutes)...");
		NoticeKit($"Prefab saved in Project/{folder}. It is being cut out of the level (about 2 minutes), then you can place it.");
		ExtractLevelPrefab(name, onDone);
	}

	/// <summary>Cuts the prefab's level out in the background; the Project asset and placed copies refresh when it is done.</summary>
	private void ExtractLevelPrefab(string name, Action<int, string[]>? onDone)
	{
		SetSceneStatus($"Cutting out prefab '{name}'...");
		Task.Run(() => RunEditorScript("prefab_level.py", "extract", name)).ContinueWith(t =>
		{
			var (code, output) = t.Result;
			string[] lines = output.Split('\n').Select(l => l.TrimEnd('\r')).Where(l => l.Length > 0 && !l.StartsWith("  item ", StringComparison.Ordinal) && !l.StartsWith("  render ", StringComparison.Ordinal) && !l.StartsWith("  collision item ", StringComparison.Ordinal)).ToArray();
			Dispatcher.BeginInvoke(() =>
			{
				SetSceneStatus("");
				onDone?.Invoke(code, lines);
				AssetPreview.Forget(LevelPrefabs.ArtPrefix + name);
				_viewport?.ReloadArt(LevelPrefabs.ArtPrefix + name);
				_project?.QueueReload();
				if (code == 0)
				{
					Log.Info($"Prefab '{name}' ready: " + string.Join(" | ", lines.Where(l => l.StartsWith("prefab ", StringComparison.Ordinal) || l.Contains("collision:") || l.Contains("climb / cover"))));
					NoticeKit($"Prefab '{name}' is ready: drag it from the Project into the scene.");
				}
				else
				{
					NoticeKit($"Prefab '{name}' could not be cut out; the Console says why.");
					Log.Warn($"Prefab '{name}': extract failed (exit {code}): " + string.Join(" | ", lines.TakeLast(6)));
				}
			});
		});
	}
}
