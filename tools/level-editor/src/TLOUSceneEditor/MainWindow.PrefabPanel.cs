using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Newtonsoft.Json.Linq;
using TLOUSceneEditor.Core;
using TLOUSceneEditor.UI;
using TLOUSceneEditor.Unity;
using TLOUSceneEditor.Viewport;
using U = TLOUSceneEditor.Unity.UnityLook;
using NVec = System.Numerics.Vector3;
using NMat = System.Numerics.Matrix4x4;

namespace TLOUSceneEditor;

/// <summary>
/// The panel of the Prefab editor (MainWindow.PrefabEdit.cs): 1 choose objects, 2 cut away what does not belong, 3 name and save.
/// Saving writes tools/maps/data/level-prefabs/&lt;name&gt;.json ("items": objects, the submeshes seen here, the faces cut off) and starts the extract.
/// </summary>
public partial class MainWindow
{
	private ToolPanel? _pxWin;
	private bool _pxSyncing, _pxSaving;
	private string _pxLoaded = "";          // the saved prefab that is open (saving over it needs no question)
	private string? _pxNameOf;              // object the name was made from
	private readonly Dictionary<PrefabElement, Button> _pxElBtn = new Dictionary<PrefabElement, Button>();
	private readonly Dictionary<PxTool, Button> _pxToolBtn = new Dictionary<PxTool, Button>();
	private readonly Button?[] _pxHowBtn = new Button?[3];
	private Button? _pxObjBtn, _pxXrayBtn, _pxIsoBtn, _pxPivotBtn, _pxSaveBtn;
	private ListBox? _pxList;
	private List<MapItem> _pxListed = new List<MapItem>();
	private TextBox? _pxName;
	private ComboBox? _pxFolder, _pxPivotBox, _pxColl, _pxSaved;
	private Slider? _pxSlider;
	private TextBlock? _pxPicked, _pxStats, _pxState;

	private void PxBuildPanel()
	{
		if (_pxWin?.IsLoaded == true)
		{
			_pxWin.Show();
			PxFillSaved();
			return;
		}
		ToolPanel w = new ToolPanel(this, SceneView, "Prefab editor") { ForwardKey = e => Window_PreviewKeyDown(this, e) };
		w.Closed += (_, _) =>
		{
			_pxWin = null;
			PxClose();
		};
		Button B(string t, string tip, Action a, bool primary = false) => ToolUi.Btn(t, tip, () =>
		{
			try
			{
				a();
			}
			catch (Exception ex)
			{
				Log.Warn($"Prefab editor '{t}': {ex}");
				NoticeKit($"'{t}' failed: {ex.Message}");
			}
		}, primary);

		// ---- 1 objects
		StackPanel obj = new StackPanel();
		_pxList = new ListBox { MaxHeight = 110, MinHeight = 36, Margin = new Thickness(0, 0, 0, 4), Background = U.B(Color.FromRgb(0x26, 0x26, 0x26)), Foreground = U.B(U.Text), BorderBrush = U.B(Color.FromRgb(0x46, 0x46, 0x46)), SelectionMode = SelectionMode.Extended, FontSize = 11 };
		_pxList.PreviewKeyDown += (_, e) =>
		{
			if (e.Key == Key.Delete)
			{
				PxDropListed();
				e.Handled = true;
			}
		};
		obj.Children.Add(_pxList);
		obj.Children.Add(ToolUi.Flow(
			_pxIsoBtn = B("Only the prefab", "Hide the rest of the level ( / )", () => PxIsolate(!_pxIsolate)),
			B("Look at it", "Move the camera to the prefab (F)", PxFrame),
			B("Take out", "Take the objects marked in the list out of the prefab (Delete)", PxDropListed),
			B("Add loose parts", "Some levels keep trim, foundations and rubble in one big shared mesh. This adds the faces of those meshes that lie inside the prefab's box.", () => PxAddMerged(true)),
			B("Clear", "Start over with no objects (Alt+A)", () => { PxSetEdit(false); PxSelectAll(0); })));

		// ---- 2 trim
		StackPanel trim = new StackPanel();
		_pxElBtn.Clear();
		_pxToolBtn.Clear();
		Button El(string t, string tip, PrefabElement el)
		{
			Button b = B(t, tip, () => PxSetElement(el));
			_pxElBtn[el] = b;
			return b;
		}
		trim.Children.Add(ToolUi.Flow(
			_pxObjBtn = B("Objects", "Choose whole objects (Tab)", () => PxSetEdit(false)),
			El("Points", "Pick corner points (1)", PrefabElement.Vertex),
			El("Edges", "Pick edges (2)", PrefabElement.Edge),
			El("Faces", "Pick triangles (3)", PrefabElement.Face)));
		Button Tool(string t, string tip, PxTool tool)
		{
			Button b = B(t, tip, () => PxSetTool(tool));
			_pxToolBtn[tool] = b;
			return b;
		}
		trim.Children.Add(ToolUi.Row("Drag", ToolUi.Flow(
			Tool("Box", "Drag a box (B)", PxTool.Box),
			Tool("Lasso", "Draw around it (W switches)", PxTool.Lasso),
			Tool("Brush", "Paint over it (C, size [ ])", PxTool.Circle)), 50));
		Button How(string t, string tip, int how)
		{
			Button b = B(t, tip, () => { _pxHow = how; PxPanelSync(); });
			_pxHowBtn[how] = b;
			return b;
		}
		trim.Children.Add(ToolUi.Row("Makes", ToolUi.Flow(
			How("New pick", "A drag starts a new pick", 0),
			How("Add", "A drag adds (hold Shift)", 1),
			How("Take away", "A drag takes away (hold Ctrl)", 2)), 50));
		_pxSlider = new Slider { Minimum = 4, Maximum = 300, Value = _pxRadius };
		_pxSlider.ValueChanged += (_, _) =>
		{
			if (!_pxSyncing)
			{
				_pxRadius = _pxSlider.Value;
				_overlay?.Surface.Invalidate();
			}
		};
		trim.Children.Add(ToolUi.SliderRow("Brush size", _pxSlider, "0", "px", 70));
		trim.Children.Add(ToolUi.Flow(
			_pxXrayBtn = B("X-ray", "Also pick what is behind (Alt+Z)", () => { _pxXray = !_pxXray; PxChanged(); }),
			B("All", "A", () => PxSelectAll(1)),
			B("None", "Alt+A", () => PxSelectAll(0)),
			B("Invert", "Ctrl+I", () => PxSelectAll(2))));
		trim.Children.Add(ToolUi.Flow(
			B("Attached", "Everything joined to the pick (Ctrl+L; L or double-click = the part under the cursor)", () => PxOp(s => s.Linked())),
			B("Bigger", "Ctrl +", () => PxOp(s => s.Grow())),
			B("Smaller", "Ctrl -", () => PxOp(s => s.Shrink())),
			B("Similar ▾", "Same material, same object, flat area, facing the same way (Shift+G)", PxSimilarMenu)));
		_pxPicked = ToolUi.Note();
		trim.Children.Add(_pxPicked);
		trim.Children.Add(ToolUi.Flow(
			B("Keep only picked", "Cut off everything that is not picked (K)", () => PxCut(false), true),
			B("Cut off picked", "X or Delete", () => PxCut(true), true),
			B("Put back", "Bring every cut face back", PxPutBack)));
		trim.Children.Add(ToolUi.Flow(
			B("Hide picked", "Out of the way while you work, still in the prefab (H)", () => PxHide(1)),
			B("Show hidden", "Alt+H", () => PxHide(0)),
			B("Undo", "Ctrl+Z", () => PxUndoRedo(true)),
			B("Redo", "Ctrl+Shift+Z", () => PxUndoRedo(false))));

		// ---- 3 save
		StackPanel save = new StackPanel();
		_pxName = new TextBox { VerticalContentAlignment = VerticalAlignment.Center, MinHeight = 22 };
		save.Children.Add(ToolUi.Row("Name", _pxName, 70));
		_pxFolder = new ComboBox { MaxDropDownHeight = 320 };
		save.Children.Add(ToolUi.Row("Folder", _pxFolder, 70));
		DockPanel pv = new DockPanel();
		_pxPivotBtn = B("Pick", "Click a point in the scene", () =>
		{
			_pxPickPivot = !_pxPickPivot;
			_pxPivotBox!.SelectedIndex = 2;
			PxPanelSync();
			_overlay?.Surface.Invalidate();
		});
		DockPanel.SetDock(_pxPivotBtn, Dock.Right);
		_pxPivotBtn.Margin = new Thickness(6, 0, 0, 0);
		pv.Children.Add(_pxPivotBtn);
		_pxPivotBox = new ComboBox { ItemsSource = new[] { "Bottom middle", "Middle", "Picked point" }, SelectedIndex = 0, ToolTip = "The point you hold when you place the prefab (the three coloured lines)" };
		_pxPivotBox.SelectionChanged += (_, _) => _overlay?.Surface.Invalidate();
		pv.Children.Add(_pxPivotBox);
		save.Children.Add(ToolUi.Row("Hangs on", pv, 70));
		_pxColl = new ComboBox { ItemsSource = new[] { "Exact shape", "Everything in its box", "None" }, SelectedIndex = 0, ToolTip = "Collision of the prefab. Exact shape = only the collision that lies on the faces you keep." };
		save.Children.Add(ToolUi.Row("Collision", _pxColl, 70));
		_pxStats = ToolUi.Note();
		save.Children.Add(_pxStats);
		_pxSaveBtn = B("Save prefab", "Enter", PxSave, true);
		_pxSaveBtn.MinHeight = 28;
		_pxSaveBtn.FontWeight = FontWeights.SemiBold;
		_pxSaveBtn.Margin = new Thickness(0, 2, 0, 4);
		save.Children.Add(_pxSaveBtn);
		_pxState = ToolUi.Note();
		save.Children.Add(_pxState);

		// ---- saved ones
		DockPanel op = new DockPanel();
		Button open = B("Open", "Show the saved prefab's objects and cuts again, change them, save", PxOpenSaved);
		DockPanel.SetDock(open, Dock.Right);
		open.Margin = new Thickness(6, 0, 0, 0);
		op.Children.Add(open);
		_pxSaved = new ComboBox { MaxDropDownHeight = 320 };
		op.Children.Add(_pxSaved);

		StackPanel body = new StackPanel { Margin = new Thickness(8, 2, 8, 6) };
		body.Children.Add(ToolUi.Section("1  Choose objects", "Click an object in the scene. Shift + click adds one or takes it out. Drag a box or lasso around several.", obj));
		body.Children.Add(ToolUi.Section("2  Cut away (if you want)", "Pick faces, edges or points and cut off what does not belong. What you see is what is saved.", trim));
		body.Children.Add(ToolUi.Section("3  Save", "", save));
		body.Children.Add(ToolUi.Section("Saved prefabs of this map", "", op, false));
		w.Body = body;
		_pxWin = w;
		PxFillFolders();
		PxFillSaved();
		if (Environment.GetEnvironmentVariable("T2R_EDITOR_QUIET") == "1")
		{
			w.ShowActivated = false;
		}
		w.Show();
	}

	private void PxDropListed()
	{
		List<MapItem> l = _pxList?.SelectedItems.OfType<ListBoxItem>().Select(i => i.Tag).OfType<List<MapItem>>().SelectMany(l => l).ToList() ?? new List<MapItem>();
		if (l.Count == 0)
		{
			NoticeKit("Mark objects in the list first.");
			return;
		}
		PxPush();
		PxSetItems(l, 2);
	}

	private void PxFillFolders()
	{
		if (_pxFolder == null || !ProjectStore.Ready)
		{
			return;
		}
		Directory.CreateDirectory(ProjectStore.Full(ProjectStore.DefaultPrefabFolder));
		foreach (string f in new[] { "" }.Concat(ProjectStore.Folders()))
		{
			_pxFolder.Items.Add(new ComboBoxItem { Content = f.Length == 0 ? "Project" : "Project/" + f, Tag = f, IsSelected = string.Equals(f, ProjectStore.DefaultPrefabFolder, StringComparison.OrdinalIgnoreCase) });
		}
	}

	private string PxDir => Path.Combine(_settings.ToolsRepo ?? "", "tools", "maps", "data", "level-prefabs");

	private void PxFillSaved()
	{
		if (_pxSaved == null)
		{
			return;
		}
		List<string> names = new List<string>();
		HashSet<string> levels = _viewport?.MapItems.Select(PxLevel).ToHashSet(StringComparer.OrdinalIgnoreCase) ?? new HashSet<string>();
		if (Directory.Exists(PxDir))
		{
			foreach (string f in Directory.GetFiles(PxDir, "*.json"))
			{
				try
				{
					if ((string?)JObject.Parse(File.ReadAllText(f))["level"] is string lv && levels.Contains(lv))
					{
						names.Add(Path.GetFileNameWithoutExtension(f));
					}
				}
				catch
				{
				}
			}
		}
		_pxSaved.ItemsSource = names;
		_pxSaved.SelectedIndex = names.Count > 0 ? 0 : -1;
	}

	/// <summary>Buttons, list and numbers follow the state.</summary>
	private void PxPanelSync()
	{
		if (_pxWin == null || _pxList == null)
		{
			return;
		}
		_pxSyncing = true;
		try
		{
			SetActive(_pxObjBtn, !_pxEdit);
			foreach (KeyValuePair<PrefabElement, Button> kv in _pxElBtn)
			{
				SetActive(kv.Value, _pxEdit && _px?.Mode == kv.Key);
			}
			foreach (KeyValuePair<PxTool, Button> kv in _pxToolBtn)
			{
				SetActive(kv.Value, _pxTool == kv.Key);
			}
			for (int i = 0; i < 3; i++)
			{
				SetActive(_pxHowBtn[i], _pxHow == i);
			}
			SetActive(_pxXrayBtn, _pxXray);
			SetActive(_pxIsoBtn, _pxIsolate);
			SetActive(_pxPivotBtn, _pxPickPivot);
			if (_pxSlider != null && Math.Abs(_pxSlider.Value - _pxRadius) > 0.01)
			{
				_pxSlider.Value = _pxRadius;
			}
			if (!_pxListed.SequenceEqual(_pxItems) || (_pxItems.Count == 0 && _pxList.Items.Count == 0))
			{
				_pxList.Items.Clear();
				_pxListed = _pxItems.ToList();
				foreach (IGrouping<string, MapItem> g in _pxItems.GroupBy(BakedMove.AssetName).OrderByDescending(g => g.Sum(i => i.Triangles)))
				{
					_pxList.Items.Add(new ListBoxItem { Content = g.Key + (g.Count() > 1 ? $"  x {g.Count()}" : ""), Tag = g.ToList(), Padding = new Thickness(4, 1, 4, 1), ToolTip = $"{g.Sum(i => i.Triangles):N0} faces" });
				}
				if (_pxItems.Count == 0)
				{
					_pxList.Items.Add(new ListBoxItem { Content = "Nothing yet: click an object in the scene", IsEnabled = false, Foreground = U.B(U.TextDim), Padding = new Thickness(4, 1, 4, 1) });
				}
			}
			string? first = _pxItems.Count > 0 ? BakedMove.AssetName(_pxItems.OrderByDescending(i => i.Triangles).First()) : null;
			if (_pxName != null && first != null && first != _pxNameOf && _pxLoaded.Length == 0 && (_pxName.Text.Length == 0 || _pxName.Text == PrefabSlug(_pxNameOf ?? "")))
			{
				_pxName.Text = PrefabSlug(first);
				_pxNameOf = first;
			}
			bool live = _px != null && _px.M.Items.SequenceEqual(_pxItems);
			int kept = live ? _px!.KeptFaces : 0, all = live ? _px!.M.Dead.Count(d => !d) : 0;
			if (_pxPicked != null)
			{
				_pxPicked.Text = !_pxEdit ? "Tab: pick faces of the chosen objects" : _px!.Mode == PrefabElement.Face ? $"{_px.SelectedFaces:N0} of {Enumerable.Range(0, _px.M.Faces).Count(_px.Live):N0} faces picked"
					: _px.Mode == PrefabElement.Vertex ? $"{_px.VSel.Count(v => v):N0} points picked, {_px.SelectedFaces:N0} whole faces" : $"{_px.ESel.Count(v => v):N0} edges picked, {_px.SelectedFaces:N0} whole faces";
			}
			if (_pxStats != null)
			{
				(NVec Lo, NVec Hi)? b = PxBounds();
				_pxStats.Text = b == null ? "Nothing chosen yet" :
					$"{_pxItems.Count} object{(_pxItems.Count == 1 ? "" : "s")}, " + (live && kept < all ? $"{kept:N0} faces ({all - kept:N0} cut off)" : $"{(live ? kept : _pxItems.Sum(i => (long)i.Triangles)):N0} faces")
					+ $", {b.Value.Hi.X - b.Value.Lo.X:0.0} x {b.Value.Hi.Z - b.Value.Lo.Z:0.0} m, {b.Value.Hi.Y - b.Value.Lo.Y:0.0} m high";
			}
			if (_pxSaveBtn != null)
			{
				_pxSaveBtn.IsEnabled = _pxItems.Count > 0 && !_pxSaving;
			}
			_pxWin.Hint = _pxItems.Count == 0 ? "Click what you want in the prefab. Then save, or press Tab and cut parts off."
				: !_pxEdit ? "Shift + click adds or takes out. Tab = cut parts off. Enter = save." : "Pick with click or drag, then Keep only picked or Cut off picked.";
		}
		finally
		{
			_pxSyncing = false;
		}
	}

	// ------------------------------------------------------------------ loose parts (meshes that hold a whole level in one piece)

	private static readonly string[] PxMergedSkip = { "terrain", "-veg", "ivy", "grass", "foliage" };      // as tools/maps/prefab_level.py

	private static bool PxIsMerged(MapItem it) => it.BaseTransform.IsIdentity;

	/// <summary>Adds the faces of the level's world-space meshes that lie inside the box of the chosen objects (the rest of them is cut off).</summary>
	private int PxAddMerged(bool say)
	{
		if (_viewport == null || _pxItems.Count == 0)
		{
			return 0;
		}
		List<MapItem> solid = _pxItems.Where(i => !PxIsMerged(i)).ToList();
		if (solid.Count == 0)
		{
			return 0;
		}
		var (lo, hi) = BakedMove.Bounds(solid);
		lo -= new NVec(0.3f);
		hi += new NVec(0.3f);
		Dictionary<MapItem, Dictionary<MeshData, bool[]>> inside = new Dictionary<MapItem, Dictionary<MeshData, bool[]>>();
		foreach (MapItem it in _viewport.MapItems)
		{
			if (!PxIsMerged(it) || it.VegCard || it.Hidden && !_pxHiddenByIsolate.Contains(it) || _pxItems.Contains(it) || PxLevel(it) != PxLevel(solid[0]) || MapKit.IsProxyGeometry(it.Name, it.BaseName)
				|| PxMergedSkip.Any(k => it.Name.Contains(k, StringComparison.OrdinalIgnoreCase))
				|| it.BoundsMin.X > hi.X || it.BoundsMin.Y > hi.Y || it.BoundsMin.Z > hi.Z || it.BoundsMax.X < lo.X || it.BoundsMax.Y < lo.Y || it.BoundsMax.Z < lo.Z)
			{
				continue;
			}
			Dictionary<MeshData, bool[]> d = new Dictionary<MeshData, bool[]>();
			int n = 0;
			foreach (MeshData m in it.Meshes.Where(PrefabModel.Usable))
			{
				NVec[] v = PxVerts(it, m);
				int[] ix = PxIndices(m);
				bool[] f = new bool[ix.Length / 3];
				for (int t = 0; t < f.Length; t++)
				{
					int a = ix[3 * t], b = ix[3 * t + 1], c = ix[3 * t + 2];
					if ((uint)a >= v.Length || (uint)b >= v.Length || (uint)c >= v.Length)
					{
						continue;
					}
					NVec mn = NVec.Min(v[a], NVec.Min(v[b], v[c])), mx = NVec.Max(v[a], NVec.Max(v[b], v[c]));      // all of it, else the floor around comes along
					f[t] = mn.X >= lo.X && mn.Y >= lo.Y && mn.Z >= lo.Z && mx.X <= hi.X && mx.Y <= hi.Y && mx.Z <= hi.Z;
					n += f[t] ? 1 : 0;
				}
				d[m] = f;
			}
			if (n > 0)
			{
				inside[it] = d;
			}
		}
		if (inside.Count == 0)
		{
			if (say)
			{
				NoticeKit("There are no loose parts inside the prefab's box.");
			}
			return 0;
		}
		if (_pxItems.Sum(i => (long)i.Triangles) + inside.Keys.Sum(i => (long)i.Triangles) > 4_000_000)
		{
			if (say)
			{
				NoticeKit("The loose parts of this level are too big to edit together with the objects.");
			}
			return 0;
		}
		if (say)
		{
			PxPush();
		}
		_pxItems = _pxItems.Concat(inside.Keys).ToList();
		PrefabState s = PxState();
		int got = 0;
		foreach (PrefabModel.Range r in s.M.Ranges)
		{
			if (inside.TryGetValue(r.Item, out var d) && d.TryGetValue(r.Mesh, out bool[]? f))
			{
				for (int t = 0; t < r.Count; t++)
				{
					s.Cut[r.First + t] = t >= f.Length || !f[t];
					got += t < f.Length && f[t] ? 1 : 0;
				}
			}
		}
		s.Flush();
		PxRedraw3D();
		PxChanged();
		if (say)
		{
			NoticeKit($"{got:N0} faces of {inside.Count} shared mesh(es) added.");
		}
		return got;
	}

	/// <summary>A house brings the pieces of the shared meshes that lie in its box (a prop does not).</summary>
	private void PxAutoMerged()
	{
		(NVec Lo, NVec Hi)? b = PxBounds();
		if (b != null && Math.Max(b.Value.Hi.X - b.Value.Lo.X, b.Value.Hi.Z - b.Value.Lo.Z) >= 6f && !_pxItems.Any(PxIsMerged))
		{
			PxAddMerged(false);
		}
	}

	// ------------------------------------------------------------------ pivot

	/// <summary>The point the prefab hangs on, where the scene shows it.</summary>
	private NVec? PxPivot()
	{
		if (_pxPivotBox?.SelectedIndex == 2 && _pxPivotAt != null)
		{
			return _pxPivotAt;
		}
		(NVec Lo, NVec Hi)? b = PxBounds();
		if (b == null)
		{
			return null;
		}
		NVec mid = (b.Value.Lo + b.Value.Hi) * 0.5f;
		return _pxPivotBox?.SelectedIndex == 1 ? mid : new NVec(mid.X, b.Value.Lo.Y, mid.Z);
	}

	/// <summary>From where the scene shows an object to where the level file has it (moved objects).</summary>
	private static NVec PxToFile(MapItem it, NVec p) => it.Moved && NMat.Invert(it.Transform, out NMat inv) ? NVec.Transform(NVec.Transform(p, inv), it.BaseTransform) : p;

	private static NVec PxFromFile(MapItem it, NVec p) => it.Moved && NMat.Invert(it.BaseTransform, out NMat inv) ? NVec.Transform(NVec.Transform(p, inv), it.Transform) : p;

	// ------------------------------------------------------------------ save

	/// <summary>The spec of what is chosen (null + why when it cannot be saved).</summary>
	private JObject? PxSpec(string name, out string why)
	{
		why = "";
		if (_pxItems.Count == 0)
		{
			why = "Choose an object first: click it.";
			return null;
		}
		PrefabState? s = _px != null && _px.M.Items.SequenceEqual(_pxItems) ? _px : null;
		Dictionary<(MapItem, MeshData), PrefabModel.Range> ranges = new Dictionary<(MapItem, MeshData), PrefabModel.Range>();
		if (s != null)
		{
			foreach (PrefabModel.Range r in s.M.Ranges)
			{
				ranges[(r.Item, r.Mesh)] = r;
			}
		}
		JArray items = new JArray();
		MapItem? main = null;
		long mainFaces = -1;
		foreach (MapItem it in _pxItems)
		{
			JArray shown = new JArray();
			JObject cut = new JObject();
			long kept = 0;
			foreach (MeshData m in it.Meshes.Where(PrefabModel.Usable))
			{
				if (m.FileOffset < 0)
				{
					why = $"{BakedMove.AssetName(it)} is not part of the level file, it cannot go into a prefab.";
					return null;
				}
				string key = "0x" + m.FileOffset.ToString("x");
				shown.Add(key);
				int n = m.Indices.Count / 3;
				if (ranges.TryGetValue((it, m), out PrefabModel.Range? r))
				{
					JArray runs = new JArray();
					for (int t = 0; t < r.Count; t++)
					{
						if (!s!.Cut[r.First + t])
						{
							continue;
						}
						int a = t;
						while (t < r.Count && s.Cut[r.First + t])
						{
							t++;
						}
						runs.Add(new JArray(a, t));
						n -= t - a;
					}
					if (runs.Count > 0)
					{
						cut[key] = runs;
					}
				}
				kept += n;
			}
			if (kept == 0 || shown.Count == 0)
			{
				continue;      // everything of it was cut off
			}
			JObject o = new JObject { ["record"] = it.RecordOffset >= 0 ? "0x" + it.RecordOffset.ToString("x") : null, ["shown"] = shown };
			if (cut.Count > 0)
			{
				o["cut"] = cut;
			}
			o["asset"] = BakedMove.AssetName(it);
			items.Add(o);
			if (!PxIsMerged(it) && kept > mainFaces || main == null)
			{
				main = it;
				mainFaces = PxIsMerged(it) ? -1 : kept;
			}
		}
		if (main == null)
		{
			why = "Every face is cut off.";
			return null;
		}
		static double R(float v) => Math.Round(v, 3);
		NVec p = PxToFile(main, PxPivot() ?? main.Center);
		JObject spec = new JObject { ["name"] = name, ["level"] = LevelStem(main) };
		if (main.RecordOffset >= 0)
		{
			spec["record"] = "0x" + main.RecordOffset.ToString("x");
		}
		spec["margin"] = 0.3;
		spec["pivot"] = new JArray(R(p.X), R(p.Y), R(p.Z));
		spec["collision"] = _pxColl?.SelectedIndex switch { 1 => "box", 2 => "none", _ => "shape" };
		spec["asset"] = BakedMove.AssetName(main);
		spec["from_map"] = _sceneKey ?? "";
		spec["items"] = items;
		return spec;
	}

	private void PxSave() => PxSave(null);

	private void PxSave(Action<int, string[]>? onDone)
	{
		void Say(string t)
		{
			if (_pxState != null)
			{
				_pxState.Text = t;
			}
			NoticeKit(t);
		}
		if (_pxSaving)
		{
			Say("The last prefab is still being cut out.");
			return;
		}
		if (!File.Exists(Path.Combine(_settings.ToolsRepo ?? "", "tools", "maps", "prefab_level.py")))
		{
			Say("The map tools were not found (Settings: ToolsRepo).");
			return;
		}
		string typed = (_pxName?.Text ?? "").Trim(), name = PrefabSlug(typed);
		if (name.Length == 0)
		{
			Say("Type a name first.");
			_pxName?.Focus();
			return;
		}
		JObject? spec = PxSpec(name, out string why);
		if (spec == null)
		{
			Say(why);
			return;
		}
		string file = Path.Combine(PxDir, name + ".json");
		bool test = onDone != null;
		if (!test && File.Exists(file) && _pxLoaded != name && !ThemedMessageBox.Confirm(this, $"A prefab named '{name}' exists already. Replace it? Copies of it that are placed in maps change too.", "Save prefab", "Replace", "Cancel"))
		{
			return;
		}
		try
		{
			Directory.CreateDirectory(PxDir);
			File.WriteAllText(file, spec.ToString() + Environment.NewLine);
			if (!test && ProjectStore.Ready)
			{
				string folder = (_pxFolder?.SelectedItem as ComboBoxItem)?.Tag as string ?? ProjectStore.DefaultPrefabFolder;
				string rel = ProjectStore.Files().FirstOrDefault(f => string.Equals(Path.GetFileName(f), typed + ".prefab", StringComparison.OrdinalIgnoreCase)) ?? ProjectStore.Join(folder, typed + ".prefab");
				ProjectStore.WriteJson(rel, LevelPrefabs.Asset(name, (string?)spec["asset"] ?? "", _sceneKey ?? ""));
				ProjectStore.MarkSynced(name);
				_project?.Reveal(rel);
			}
		}
		catch (Exception ex)
		{
			Say("It could not be saved: " + ex.Message);
			return;
		}
		_pxLoaded = name;
		_pxSaving = true;
		int seconds = 0;
		Say("Saved. It is being cut out of the level now (about 2 minutes).");
		System.Windows.Threading.DispatcherTimer tick = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
		tick.Tick += (_, _) =>
		{
			seconds++;
			if (_pxState != null)
			{
				_pxState.Text = $"Cutting '{name}' out of the level... {seconds} s (about 2 minutes). You can keep working.";
			}
		};
		tick.Start();
		PxPanelSync();
		Log.Info($"Prefab '{name}': {((JArray)spec["items"]!).Count} objects -> {file}. Cutting it out...");
		ExtractLevelPrefab(name, (code, lines) =>
		{
			tick.Stop();
			_pxSaving = false;
			if (_pxState != null)
			{
				_pxState.Text = code == 0 ? $"'{name}' is ready: drag it from the Project into the scene." : $"'{name}' could not be cut out: {lines.LastOrDefault() ?? "see the Console"}";
			}
			PxPanelSync();
			onDone?.Invoke(code, lines);
		});
	}

	// ------------------------------------------------------------------ open a saved one

	private void PxOpenSaved()
	{
		if (_pxSaved?.SelectedItem is not string name || _viewport == null)
		{
			NoticeKit("There is no saved prefab of this map.");
			return;
		}
		PxLoadSpec(JObject.Parse(File.ReadAllText(Path.Combine(PxDir, name + ".json"))), name);
	}

	private void PxLoadSpec(JObject spec, string name)
	{
		static long Off(JToken? t) => (string?)t is string s && s.Length > 2 ? long.Parse(s.Substring(2), NumberStyles.HexNumber, CultureInfo.InvariantCulture) : -1;
		string level = (string?)spec["level"] ?? "";
		List<MapItem> all = _viewport!.MapItems.Where(i => string.Equals(PxLevel(i), level, StringComparison.OrdinalIgnoreCase)).ToList();
		PxPush();
		PxIsolate(false);
		PxSetEdit(false);
		PxSetItems(new List<MapItem>(), 0);
		_px = null;
		int missing = 0;
		if (spec["items"] is JArray items)
		{
			Dictionary<MapItem, JObject> cuts = new Dictionary<MapItem, JObject>();
			foreach (JObject x in items.OfType<JObject>())
			{
				long rec = Off(x["record"]);
				HashSet<long> shown = (x["shown"] as JArray ?? new JArray()).Select(Off).ToHashSet();
				MapItem? it = all.FirstOrDefault(i => i.RecordOffset == rec && i.Meshes.Any(m => shown.Contains(m.FileOffset)));
				if (it == null)
				{
					missing++;
					continue;
				}
				cuts[it] = x["cut"] as JObject ?? new JObject();
			}
			_pxItems = cuts.Keys.ToList();
			if (cuts.Values.Any(c => c.Count > 0))
			{
				PrefabState s = PxState();
				foreach (PrefabModel.Range r in s.M.Ranges)
				{
					foreach (JToken run in cuts[r.Item]["0x" + r.Mesh.FileOffset.ToString("x")] as JArray ?? new JArray())
					{
						for (int t = (int)run[0]!; t < (int)run[1]! && t < r.Count; t++)
						{
							s.Cut[r.First + t] = true;
						}
					}
				}
				s.Flush();
			}
		}
		else
		{
			long rec = Off(spec["record"]);
			MapItem? it = all.FirstOrDefault(i => i.RecordOffset == rec || i.PlacementOffset == rec);
			if (it != null)
			{
				_pxItems = PxGroup(it);
				PxAddMerged(false);
			}
			else
			{
				missing++;
			}
		}
		_pxLoaded = name;
		if (_pxName != null)
		{
			_pxName.Text = name;
		}
		if (_pxColl != null)
		{
			_pxColl.SelectedIndex = (string?)spec["collision"] switch { "box" => 1, "none" => 2, _ => 0 };
		}
		if (spec["pivot"] is JArray { Count: 3 } pv && _pxItems.Count > 0 && _pxPivotBox != null)
		{
			NVec p = PxFromFile(_pxItems.OrderByDescending(i => i.Triangles).First(), new NVec((float)pv[0], (float)pv[1], (float)pv[2]));
			_pxPivotAt = p;
			_pxPivotBox.SelectedIndex = 0;
			if (NVec.Distance(PxPivot() ?? p, p) > 0.01f)
			{
				_pxPivotBox.SelectedIndex = 1;
				_pxPivotBox.SelectedIndex = NVec.Distance(PxPivot() ?? p, p) > 0.01f ? 2 : 1;
			}
		}
		PxRedraw3D();
		PxChanged();
		PxFrame();
		if (missing > 0)
		{
			NoticeKit($"{missing} object(s) of '{name}' are not in this scene.");
		}
	}
}
