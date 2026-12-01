using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Newtonsoft.Json.Linq;
using TLOUSceneEditor.Core;
using TLOUSceneEditor.Unity;

namespace TLOUSceneEditor;

/// <summary>MP-added collision : every "add" box of the map's sp_maps.json edits (window seals, garage bands, ladder foot blocks ...) drawn as red rim boxes with a label, always on
/// (Map > Show > MP collision added). "Remove this seal" in the Removed geometry panel writes tools/maps/data/&lt;key&gt;-sealremove.json, which level_edit.spec_edits applies on top of sp_maps.json.</summary>
public partial class MainWindow
{
	private sealed class SealRow
	{
		public string Id = "", Label = "", Edit = "", Box = "";
		public Vector3 Center, Size;
		public bool Removed;
	}

	private readonly List<SealRow> _seals = new List<SealRow>();
	private string _collSource = "";

	private string? SealRemovePath() => FindApplyRepo() is string r && _sceneKey != null ? Path.Combine(r, "tools", "maps", "data", _sceneKey + "-sealremove.json") : null;

	private void LoadSeals()
	{
		_viewport?.ClearSeals();
		_seals.Clear();
		string? repo = FindApplyRepo();
		if (repo == null || _sceneKey == null || _viewport == null)
		{
			return;
		}
		try
		{
			HashSet<string> gone = new HashSet<string>();
			string? rp = SealRemovePath();
			if (rp != null && File.Exists(rp))
			{
				foreach (JToken t in (JArray)(JObject.Parse(File.ReadAllText(rp))["remove"] ?? new JArray()))
				{
					gone.Add((string)t!);
				}
			}
			JObject root = JObject.Parse(File.ReadAllText(Path.Combine(repo, "tools", "maps", "sp_maps.json")));
			JToken? m = ((JArray)root["maps"]!).FirstOrDefault(x => (string?)x["key"] == _sceneKey);
			foreach (JToken e in (m?["edits"] as JArray) ?? new JArray())
			{
				if ((string?)e["action"] != "add" || e["boxes"] is not JArray boxes)
				{
					continue;
				}
				foreach (JToken b in boxes)
				{
					string bn = (string?)b["name"] ?? "box";
					SealRow row = new SealRow
					{
						Edit = (string?)e["name"] ?? "", Box = bn, Label = bn,
						Id = bn,
						Center = new Vector3((float)b["center"]![0]!, (float)b["center"]![1]!, (float)b["center"]![2]!),
						Size = new Vector3((float)b["size"]![0]!, (float)b["size"]![1]!, (float)b["size"]![2]!)
					};
					float yaw = (float?)b["yaw"] ?? 0f;
					row.Removed = gone.Contains(bn);
					_seals.Add(row);
					SealTris(row, yaw, out float[] tris, out int n);
					_viewport.AddSeal(row.Id + "#" + _seals.Count, tris, n);
					row.Id = row.Id + "#" + _seals.Count;
					if (row.Removed)
					{
						_viewport.SetSealHidden(row.Id, true);
					}
				}
			}
			SyncSealOverlay();
			Log.Info($"MP collision added: {_seals.Count} box(es) from sp_maps.json drawn in red ({_seals.Count(s => s.Removed)} removed in the editor).");
		}
		catch (Exception ex)
		{
			Log.Warn("MP seals: " + ex.Message);
		}
	}

	private void SyncSealOverlay()
	{
		if (_kit != null)
		{
			_kit.Seals = _seals.Select(s => (s.Label, s.Center, s.Removed)).ToList();
		}
		_overlay?.Surface.Invalidate();
	}

	/// <summary>12 triangles of an oriented box (level_edit.box_tris: yaw about +Y, x' = x c + z s, z' = -x s + z c).</summary>
	private static void SealTris(SealRow r, float yawDeg, out float[] tris, out int n)
	{
		float c = MathF.Cos(yawDeg * MathF.PI / 180f), s = MathF.Sin(yawDeg * MathF.PI / 180f);
		Vector3 h = r.Size / 2f;
		Vector3[] P = new Vector3[8];
		for (int i = 0; i < 8; i++)
		{
			float x = ((i & 4) == 0 ? -1 : 1) * h.X, y = ((i & 2) == 0 ? -1 : 1) * h.Y, z = ((i & 1) == 0 ? -1 : 1) * h.Z;
			P[i] = r.Center + new Vector3(x * c + z * s, y, -x * s + z * c);
		}
		int[][] quads = { new[] { 0, 1, 3, 2 }, new[] { 4, 6, 7, 5 }, new[] { 0, 4, 5, 1 }, new[] { 2, 3, 7, 6 }, new[] { 0, 2, 6, 4 }, new[] { 1, 5, 7, 3 } };
		List<float> f = new List<float>();
		foreach (int[] q in quads)
		{
			foreach (int[] t in new[] { new[] { q[0], q[1], q[2] }, new[] { q[0], q[2], q[3] } })
			{
				foreach (int v in t)
				{
					f.Add(P[v].X);
					f.Add(P[v].Y);
					f.Add(P[v].Z);
				}
			}
		}
		tris = f.ToArray();
		n = 12;
	}

	private void SaveSealRemovals()
	{
		string? p = SealRemovePath();
		if (p == null)
		{
			return;
		}
		List<string> names = _seals.Where(s => s.Removed).Select(s => s.Box).Distinct().ToList();
		if (names.Count == 0 && !File.Exists(p))
		{
			return;
		}
		Directory.CreateDirectory(Path.GetDirectoryName(p)!);
		File.WriteAllText(p, new JObject { ["_comment"] = "Added collision boxes of sp_maps.json that the Scene Editor removed ('Remove this seal'); level_edit.spec_edits drops them at build time.", ["key"] = _sceneKey, ["remove"] = new JArray(names) }.ToString(Newtonsoft.Json.Formatting.Indented));
	}

	private void AddSealPanelRows(StackPanel list)
	{
		if (_seals.Count == 0)
		{
			return;
		}
		Brush fg = new SolidColorBrush(Color.FromRgb(0xDD, 0xDD, 0xDD));
		list.Children.Add(new TextBlock { Text = $"MP collision added in sp_maps.json ({_seals.Count}, drawn red; Map > Show > MP collision added)", Foreground = fg, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 10, 0, 2) });
		foreach (SealRow s in _seals)
		{
			SealRow ss = s;
			DockPanel row = new DockPanel { Margin = new Thickness(0, 1, 0, 1) };
			Button rm = new Button { Content = ss.Removed ? "Restore" : "Remove this seal", Padding = new Thickness(6, 0, 6, 0), Margin = new Thickness(6, 0, 0, 0) };
			rm.Click += (_, _) =>
			{
				ss.Removed = !ss.Removed;
				_viewport?.SetSealHidden(ss.Id, ss.Removed);
				SaveSealRemovals();
				SyncSealOverlay();
				RefreshGeoList();
			};
			Button fr = new Button { Content = "Frame", Padding = new Thickness(6, 0, 6, 0), Margin = new Thickness(6, 0, 0, 0) };
			fr.Click += (_, _) => _viewport?.CameraController.Frame(new Egodystonic.TinyFFR.Location(ss.Center.X, ss.Center.Y, ss.Center.Z), 6f);
			DockPanel.SetDock(rm, Dock.Right);
			DockPanel.SetDock(fr, Dock.Right);
			row.Children.Add(rm);
			row.Children.Add(fr);
			row.Children.Add(new TextBlock { Text = $"{(ss.Removed ? "[removed] " : "")}{ss.Label}   ({ss.Size.X:0.0} x {ss.Size.Y:0.0} x {ss.Size.Z:0.0} m; edit: {ss.Edit})", Foreground = fg, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center });
			list.Children.Add(row);
		}
	}

	/// <summary>Status bar: which collision the overlay / snapping use (the pipeline's MP-edited -phys when it exists, else the raw SP one).</summary>
	private void NoteCollSource(string stem, string phys)
	{
		bool mp = phys.Replace('/', '\\').Contains("level-edit-cache\\out", StringComparison.OrdinalIgnoreCase);
		LxCollisionLoaded(stem);
		_collSource = $"collision: {(mp ? "MP-edited" : "raw SP")} ({stem})";
		SetSceneStatus("");
		Log.Info($"Collision {stem}: {(mp ? "MP-edited" : "raw SP")} -phys {phys}");
	}
}
