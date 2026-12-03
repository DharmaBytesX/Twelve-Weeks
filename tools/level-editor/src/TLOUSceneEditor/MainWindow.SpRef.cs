using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Newtonsoft.Json.Linq;
using TLOUSceneEditor.Core;
using TLOUSceneEditor.Unity;

namespace TLOUSceneEditor;

/// <summary>SP reference layer : the spawners the SP levels of the open map place themselves (pickups, chests, traversal / cover points, doors ...), as EDITABLE markers
/// named "sp:&lt;n&gt;:&lt;name&gt;" that are never saved into the marker pak. Moving / deleting one is saved as tools/maps/data/&lt;key&gt;-spedits.json, which the MP build applies to the
/// SP -ingame paks (collectibles.build_key: parked / rewritten records). Spawners our build already strips are not drawn (listed in the panel).</summary>
public partial class MainWindow
{
	private sealed class SpRow
	{
		public string Level = "", Name = "", Type = "", Art = "", Cat = "", Removed = "";
		public Vector3 Pos;
		public Quaternion Q;
		public Spawner? Sp;
		public bool SpecRemoved;
	}

	private readonly List<SpRow> _spRows = new List<SpRow>();
	private readonly Dictionary<Spawner, SpRow> _spBy = new Dictionary<Spawner, SpRow>();
	private readonly HashSet<string> _spShown = new HashSet<string> { "pickup", "chest" };
	private static readonly string[] SpCats = { "pickup", "chest", "traversal", "cover", "door", "collectible", "object", "character", "other" };

	private static bool IsSpName(string n) => n.StartsWith("sp:", StringComparison.Ordinal);

	private string? SpSpecPath() => FindApplyRepo() is string r && _sceneKey != null ? Path.Combine(r, "tools", "maps", "data", _sceneKey + "-spedits.json") : null;

	/// <summary>After an Open Map: load maps-edit/&lt;key&gt;/sp-reference.json (made by tools/maps/sp_reference.py, run in the background when missing).</summary>
	private void LoadSpReference()
	{
		if (_savePath == null || _sceneKey == null || _viewport == null)
		{
			return;
		}
		string file = Path.Combine(Path.GetDirectoryName(_savePath) ?? "", "sp-reference.json");
		if (!File.Exists(file))
		{
			string? repo = FindApplyRepo();
			if (repo == null || !File.Exists(Path.Combine(repo, "tools", "maps", "sp_reference.py")))
			{
				NoticeKit("No SP reference data (run python tools/maps/sp_reference.py " + _sceneKey + ").");
				return;
			}
			string key = _sceneKey;
			SetSceneStatus("Reading the SP spawners of " + key + "...");
			Task.Run(() =>
			{
				try
				{
					ProcessStartInfo psi = new ProcessStartInfo("python") { WorkingDirectory = repo, UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
					psi.ArgumentList.Add("tools/maps/sp_reference.py");
					psi.ArgumentList.Add(key);
					psi.EnvironmentVariables["T2R_MAPS_EDIT"] = Path.GetDirectoryName(Path.GetDirectoryName(_savePath)) ?? "";
					using Process? p = Process.Start(psi);
					p?.StandardOutput.ReadToEnd();
					p?.WaitForExit(300000);
				}
				catch (Exception ex)
				{
					Log.Warn("sp_reference.py failed: " + ex.Message);
				}
			}).ContinueWith(_ => Dispatcher.BeginInvoke((Action)(() =>
			{
				if (File.Exists(file) && string.Equals(_sceneKey, key, StringComparison.OrdinalIgnoreCase))
				{
					LoadSpReferenceFile(file);
				}
			})));
			return;
		}
		LoadSpReferenceFile(file);
	}

	private void LoadSpReferenceFile(string file)
	{
		try
		{
			foreach (Spawner s in _spBy.Keys.ToList())
			{
				_document.RemoveSpawner(s, recordUndo: false);
			}
			_spBy.Clear();
			_spRows.Clear();
			JObject o = JObject.Parse(File.ReadAllText(file));
			string? sp = SpSpecPath();
			Dictionary<(string, string), JToken> spec = new Dictionary<(string, string), JToken>();
			if (sp != null && File.Exists(sp))
			{
				foreach (JToken e in (JArray)(JObject.Parse(File.ReadAllText(sp))["edits"] ?? new JArray()))
				{
					if ((bool?)e["active"] ?? true)
					{
						spec[((string)e["level"]!, (string)e["name"]!)] = e;
					}
				}
			}
			int idx = 0;
			List<Spawner> add = new List<Spawner>();
			foreach (JToken r in (JArray)o["spawners"]!)
			{
				SpRow row = new SpRow
				{
					Level = (string)r["level"]!, Name = (string)r["name"]!, Type = (string?)r["type"] ?? "", Art = (string?)r["art"] ?? "", Cat = (string?)r["cat"] ?? "other",
					Removed = (string?)r["removed"] ?? "",
					Pos = new Vector3((float)r["pos"]![0]!, (float)r["pos"]![1]!, (float)r["pos"]![2]!),
					Q = new Quaternion((float)r["quat"]![0]!, (float)r["quat"]![1]!, (float)r["quat"]![2]!, (float)r["quat"]![3]!)
				};
				if (!float.IsFinite(row.Pos.X + row.Pos.Y + row.Pos.Z) || MathF.Abs(row.Pos.X) > 2500f || MathF.Abs(row.Pos.Y) > 2500f || MathF.Abs(row.Pos.Z) > 2500f || !float.IsFinite(row.Q.X + row.Q.Y + row.Q.Z + row.Q.W))
				{
					row.Cat = "emitter";      // a far-away / invalid pose (capitol-shops far-8 at 3000 m): never created, it would stretch the scene bounds and the camera framing
				}
				_spRows.Add(row);
				idx++;
				if (row.Cat == "emitter" || row.Removed.Length > 0 || !_spShown.Contains(row.Cat))
				{
					continue;       // emitters are not drawn; what the MP build strips is not drawn; hidden categories are created when switched on (800 markers froze the UI and the viewport)
				}
				Vector3 pos = row.Pos;
				Quaternion q = row.Q;
				if (spec.TryGetValue((row.Level, row.Name), out JToken? ed))
				{
					if ((string?)ed["action"] == "remove")
					{
						row.SpecRemoved = true;
						continue;
					}
					pos = new Vector3((float)ed["pos"]![0]!, (float)ed["pos"]![1]!, (float)ed["pos"]![2]!);
					q = new Quaternion((float)ed["quat"]![0]!, (float)ed["quat"]![1]!, (float)ed["quat"]![2]!, (float)ed["quat"]![3]!);
				}
				bool art = row.Cat is "pickup" or "chest" or "door" or "object" or "character";
				Spawner s = new Spawner { SpawnerName = $"sp:{idx}:{row.Name}", ProcessType = T2RProcessTypes.None, ArtGroup = art ? row.Art : "", Position = pos, AutoSpawn = true };
				s.SourceRotationQuaternion = q;
				s.SpawnerNotes = $"SP level {row.Level}: {row.Type} {row.Name} ({row.Cat}) - editable, saved as spedits";
				row.Sp = s;
				_spBy[s] = row;
				add.Add(s);
			}
			RunWithTicksSuspended(delegate
			{
				foreach (Spawner s in add)
				{
					_document.AddSpawner(s, recordUndo: false);
				}
			});
			foreach (Spawner s in add)
			{
				_viewport?.SetSpawnerHidden(s, !_spShown.Contains(_spBy[s].Cat));
			}
			var cnt = _spRows.GroupBy(r => r.Cat).OrderBy(g => g.Key).Select(g => $"{g.Key} {g.Count()}");
			Log.Info($"SP reference: {_spRows.Count} SP spawners ({string.Join(", ", cnt)}); {add.Count} drawn (editable), {_spRows.Count(r => r.Removed.Length > 0)} stripped by the MP build, {_spRows.Count(r => r.SpecRemoved)} removed by spedits.");
			NoticeKit($"SP reference: {add.Count} SP spawners loaded (pickups + chests shown; others in Map > Show > SP reference).");
			RefreshGeoList();
			// safe mode: if the 3D window is not drawing a few seconds after the load, drop the SP layer and carry on without it
			DispatcherTimer chk = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
			chk.Tick += (_, _) =>
			{
				chk.Stop();
				if (_viewport != null && !_viewport.WindowAttached && _spBy.Count > 0)
				{
					Log.Error($"SAFE MODE: the 3D viewport is not drawing (native window not attached) 5 s after loading the SP reference layer: removing its {_spBy.Count} markers and continuing without it.");
					RemoveSpLayer();
				}
			};
			chk.Start();
		}
		catch (Exception ex)
		{
			Log.Error("SP reference failed (layer dropped): " + ex);
			RemoveSpLayer();
		}
	}

	private bool _spOff;

	private void RemoveSpLayer()
	{
		_spOff = true;
		try
		{
			foreach (Spawner s in _spBy.Keys.ToList())
			{
				_document.RemoveSpawner(s, recordUndo: false);
			}
		}
		catch (Exception ex)
		{
			Log.Error("SP layer removal failed: " + ex);
		}
		_spBy.Clear();
		_spRows.Clear();
		NoticeKit("SP reference layer switched off (see the log).");
	}

	private void SetSpCategory(string cat, bool on)
	{
		Log.Info($"SP reference category {cat} {(on ? "on" : "off")} ({_spRows.Count(r => r.Cat == cat)} rows, {_spBy.Count(k => k.Value.Cat == cat)} markers)");
		if (_spOff)
		{
			NoticeKit("The SP reference layer is switched off (safe mode, see the log).");
			return;
		}
		if (on)
		{
			_spShown.Add(cat);
		}
		else
		{
			_spShown.Remove(cat);
		}
		if (on)
		{
			CreateSpMarkers(cat);
		}
		foreach (var kv in _spBy.Where(k => k.Value.Cat == cat))
		{
			_viewport?.SetSpawnerHidden(kv.Key, !on);
		}
	}

	/// <summary>Creates the markers of a category that was not loaded yet (spec moves applied, spec removals skipped).</summary>
	private void CreateSpMarkers(string cat)
	{
		string? sp = SpSpecPath();
		Dictionary<(string, string), JToken> spec = new Dictionary<(string, string), JToken>();
		if (sp != null && File.Exists(sp))
		{
			foreach (JToken e in (JArray)(JObject.Parse(File.ReadAllText(sp))["edits"] ?? new JArray()))
			{
				if ((bool?)e["active"] ?? true)
				{
					spec[((string)e["level"]!, (string)e["name"]!)] = e;
				}
			}
		}
		List<Spawner> add = new List<Spawner>();
		for (int i = 0; i < _spRows.Count; i++)
		{
			SpRow row = _spRows[i];
			if (row.Cat != cat || row.Sp != null || row.Removed.Length > 0 || row.SpecRemoved)
			{
				continue;
			}
			Vector3 pos = row.Pos;
			Quaternion q = row.Q;
			if (spec.TryGetValue((row.Level, row.Name), out JToken? ed))
			{
				if ((string?)ed["action"] == "remove")
				{
					row.SpecRemoved = true;
					continue;
				}
				pos = new Vector3((float)ed["pos"]![0]!, (float)ed["pos"]![1]!, (float)ed["pos"]![2]!);
				q = new Quaternion((float)ed["quat"]![0]!, (float)ed["quat"]![1]!, (float)ed["quat"]![2]!, (float)ed["quat"]![3]!);
			}
			bool art = row.Cat is "pickup" or "chest" or "door" or "object" or "character";
			Spawner s = new Spawner { SpawnerName = $"sp:{i + 1}:{row.Name}", ProcessType = T2RProcessTypes.None, ArtGroup = art ? row.Art : "", Position = pos, AutoSpawn = true };
			s.SourceRotationQuaternion = q;
			s.SpawnerNotes = $"SP level {row.Level}: {row.Type} {row.Name} ({row.Cat}) - editable, saved as spedits";
			row.Sp = s;
			_spBy[s] = row;
			add.Add(s);
		}
		RunWithTicksSuspended(delegate
		{
			foreach (Spawner s in add)
			{
				_document.AddSpawner(s, recordUndo: false);
			}
		});
		if (add.Count > 0)
		{
			NoticeKit($"{add.Count} SP '{cat}' marker(s) created.");
		}
	}

	/// <summary>Writes the SP spawner edits (moved / deleted) of this map to tools/maps/data/&lt;key&gt;-spedits.json. Called after every save.</summary>
	private void SaveSpEdits()
	{
		string? path = SpSpecPath();
		if (path == null || _spRows.Count == 0)
		{
			return;
		}
		JArray edits = new JArray();
		HashSet<Spawner> live = new HashSet<Spawner>(_document.Spawners);
		foreach (SpRow r in _spRows)
		{
			if (r.Removed.Length > 0 || r.Cat == "emitter")
			{
				continue;
			}
			JObject? e = null;
			if (r.SpecRemoved || (r.Sp != null && !live.Contains(r.Sp)))
			{
				e = new JObject { ["action"] = "remove", ["pos"] = new JArray(r.Pos.X, r.Pos.Y, r.Pos.Z), ["quat"] = new JArray(r.Q.X, r.Q.Y, r.Q.Z, r.Q.W) };
			}
			else if (r.Sp != null)
			{
				Quaternion q = r.Sp.EffectiveRotationQuaternion;
				if ((r.Sp.Position - r.Pos).LengthSquared() > 1E-6f || MathF.Abs(Quaternion.Dot(q, r.Q)) < 0.9999999f)
				{
					e = new JObject { ["action"] = "move", ["pos"] = new JArray(r.Sp.Position.X, r.Sp.Position.Y, r.Sp.Position.Z), ["quat"] = new JArray(q.X, q.Y, q.Z, q.W) };
				}
			}
			if (e != null)
			{
				e["level"] = r.Level;
				e["name"] = r.Name;
				e["orig_pos"] = new JArray(r.Pos.X, r.Pos.Y, r.Pos.Z);
				e["orig_quat"] = new JArray(r.Q.X, r.Q.Y, r.Q.Z, r.Q.W);
				e["active"] = true;
				edits.Add(e);
			}
		}
		if (edits.Count == 0 && !File.Exists(path))
		{
			return;
		}
		Directory.CreateDirectory(Path.GetDirectoryName(path)!);
		File.WriteAllText(path, new JObject { ["_comment"] = "Edits of the SP levels' own spawners made in TLOUSceneEditor (Open Map > SP reference markers). Applied by tools/maps/collectibles.py build_key (parked / pose rewritten in the -ingame pak).", ["key"] = _sceneKey, ["edits"] = edits }.ToString(Newtonsoft.Json.Formatting.Indented));
		Log.Info($"SP spawner edits saved: {edits.Count(e => (string?)e["action"] == "remove")} removed, {edits.Count(e => (string?)e["action"] == "move")} moved -> {Path.GetFileName(path)}");
	}

	/// <summary>Lines for the Removed geometry panel: what the MP build already strips, and the editable SP spawners that were moved / deleted (Restore).</summary>
	private void AddSpPanelRows(StackPanel list)
	{
		if (_spRows.Count == 0)
		{
			return;
		}
		Brush dim = new SolidColorBrush(Color.FromRgb(0x90, 0x90, 0x90)), fg = new SolidColorBrush(Color.FromRgb(0xDD, 0xDD, 0xDD));
		HashSet<Spawner> live = new HashSet<Spawner>(_document.Spawners);
		List<SpRow> changed = _spRows.Where(r => r.Removed.Length == 0 && r.Cat != "emitter" && (r.SpecRemoved || (r.Sp != null && (!live.Contains(r.Sp) || (r.Sp.Position - r.Pos).LengthSquared() > 1E-6f || MathF.Abs(Quaternion.Dot(r.Sp.EffectiveRotationQuaternion, r.Q)) < 0.9999999f)))).ToList();
		list.Children.Add(new TextBlock { Text = $"SP level spawners edited here ({changed.Count}; saved with the scene as {_sceneKey}-spedits.json)", Foreground = fg, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 10, 0, 2) });
		foreach (SpRow r in changed.Take(60))
		{
			SpRow rr = r;
			DockPanel row = new DockPanel { Margin = new Thickness(0, 1, 0, 1) };
			Button b = new Button { Content = "Restore", Padding = new Thickness(6, 0, 6, 0), Margin = new Thickness(6, 0, 0, 0) };
			b.Click += (_, _) =>
			{
				if (rr.Sp == null || !live.Contains(rr.Sp))
				{
					Spawner s = rr.Sp ?? new Spawner { SpawnerName = $"sp:r:{rr.Name}", ProcessType = T2RProcessTypes.None, ArtGroup = rr.Cat is "pickup" or "chest" or "door" ? rr.Art : "", AutoSpawn = true };
					s.Position = rr.Pos;
					s.SourceRotationQuaternion = rr.Q;
					rr.Sp = s;
					rr.SpecRemoved = false;
					_spBy[s] = rr;
					RunWithTicksSuspended(() => _document.AddSpawner(s, recordUndo: false));
					_viewport?.SetSpawnerHidden(s, !_spShown.Contains(rr.Cat));
				}
				else
				{
					rr.Sp.Position = rr.Pos;
					rr.Sp.RotationEuler = EulerMath.QuaternionToEulerDegrees(rr.Q);
					rr.Sp.SourceRotationQuaternion = rr.Q;
					_document.NotifyChanged(rr.Sp);
				}
				SaveSpEdits();
				RefreshGeoList();
			};
			DockPanel.SetDock(b, Dock.Right);
			row.Children.Add(b);
			row.Children.Add(new TextBlock { Text = $"[{(rr.SpecRemoved || rr.Sp == null || !live.Contains(rr.Sp) ? "removed" : "moved")}] {rr.Name}  ({rr.Level}, {rr.Cat})", Foreground = fg, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center });
			list.Children.Add(row);
		}
		List<SpRow> stripped = _spRows.Where(r => r.Removed.Length > 0).ToList();
		if (stripped.Count > 0)
		{
			list.Children.Add(new TextBlock { Text = $"SP spawners the MP build strips, not drawn ({stripped.Count}):", Foreground = dim, Margin = new Thickness(0, 8, 0, 2) });
			foreach (SpRow r in stripped.Take(40))
			{
				list.Children.Add(new TextBlock { Text = $"  {r.Name}  ({r.Level}; {r.Removed})", Foreground = dim, TextTrimming = TextTrimming.CharacterEllipsis });
			}
		}
	}

	// ------------------------------------------------------------------ Convert to our marker

	private static string? OurItemFor(string spName)
	{
		string n = spName.ToLowerInvariant();
		(string, string)[] map =
		{
			("health-kit", "health-kit"), ("medkit", "health-kit"), ("health-small", "health-small"), ("snack", "health-small"), ("molotov", "molotov"), ("pipe-bomb", "pipe-bomb"),
			("smoke", "smoke-bomb"), ("shiv", "shiv"), ("alcohol", "alcohol"), ("rag", "rag"), ("canister", "canister"), ("explosive", "explosive"), ("binding", "binding"), ("blade", "blade"),
			("crossbow", "ammo-crossbow"), ("arrow", "ammo-arrow"), ("revolver", "ammo-revolver"), ("shotgun", "ammo-shotgun"), ("rifle", "ammo-rifle"), ("pistol", "ammo-pistol"), ("ammo", "ammo-pistol")
		};
		foreach (var (k, v) in map)
		{
			if (n.Contains(k))
			{
				return v;
			}
		}
		return null;
	}

	/// <summary>Map > Convert selected SP pickup / chest to our marker: a supply box, a health kit or an item spawner (that item ticked) at the exact pose. The SP marker stays.</summary>
	private void ConvertSpSelection()
	{
		List<Spawner> made = new List<Spawner>();
		List<string> notes = new List<string>();
		foreach (Spawner s in _document.Selection.ToList())
		{
			if (!_spBy.TryGetValue(s, out SpRow? r) || r.Cat is not ("pickup" or "chest"))
			{
				continue;
			}
			float yaw = MapKit.YawOf(s.EffectiveRotationQuaternion);
			string? item = OurItemFor(r.Name + " " + r.Art);
			List<Spawner> all = _document.Spawners.Concat(made).ToList();
			if (r.Cat == "chest")
			{
				made.AddRange(MapKit.Create(MapKit.PaletteItem.SupplyBox, all, s.Position, yaw));
			}
			else if (item == "health-kit")
			{
				made.AddRange(MapKit.Create(MapKit.PaletteItem.Medkit, all, s.Position, yaw));
			}
			else
			{
				List<Spawner> m = MapKit.Create(MapKit.PaletteItem.ItemSpawner, all, s.Position, yaw);
				MapKit.ItemDef? def = item == null ? null : MapKit.Catalog.FirstOrDefault(d => d.Id == item);
				if (def != null)
				{
					m.Add(NewSpotItem(m[0], def));
				}
				else
				{
					notes.Add($"{r.Name}: no matching item (spawner made empty)");
				}
				made.AddRange(m);
			}
			made[^1].SourceRotationQuaternion = s.EffectiveRotationQuaternion;
		}
		if (made.Count == 0)
		{
			NoticeKit("Select SP pickup / chest markers (sp:...) first.");
			return;
		}
		RunWithTicksSuspended(() => _document.AddSpawners(made));
		NoticeKit($"Converted to {made.Count} marker(s) of ours." + (notes.Count > 0 ? " " + string.Join("; ", notes.Take(3)) : ""));
	}
}
