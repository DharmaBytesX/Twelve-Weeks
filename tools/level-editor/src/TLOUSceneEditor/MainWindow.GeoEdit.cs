using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using TLOUSceneEditor.Core;
using TLOUSceneEditor.Editing;
using TLOUSceneEditor.Unity;
using TLOUSceneEditor.Viewport;

namespace TLOUSceneEditor;

/// <summary>Geometry edit mode : pick parts of the level geometry (triangle islands of a mesh), remove them reversibly, persist to
/// tools/maps/data/&lt;key&gt;-geoedits.json (applied by tools/maps/geoedit.py -> level_edit.py: render triangles degenerated / placement hidden, collision removed).</summary>
public partial class MainWindow
{
	private bool _geoMode;
	private Window? _geoWin;
	private TextBlock? _geoStatus;
	private StackPanel? _geoList;
	private ComboBox? _geoColl;
	private MapItem? _geoItem;
	private MeshData? _geoMesh;
	private HashSet<int> _geoSel = new HashSet<int>();
	private List<GeoEditEntry> _geoEdits = new List<GeoEditEntry>();
	private List<GeoEditEntry> _geoAuto = new List<GeoEditEntry>();         // snow_fill.py's <key>-geoedits-auto.json: applied after the user's file, read-only, never saved
	private bool _geoTrack;
	private Point _geoDown;
	private TextBox? _mvY, _mvDx, _mvDy, _mvDz;
	private ComboBox? _mvColl;
	private CheckBox? _mvBorder;
	private bool _geoPickY;
	private MapItem? _stA, _stB;                         // Snow Stitch: the two chosen snow meshes
	private MeshData? _stMeshA, _stMeshB;
	private readonly List<GeoEditEntry> _stitchPreview = new List<GeoEditEntry>();   // drawn, never saved
	private System.Windows.Controls.Slider? _stGapH, _stGapV, _stRing, _stMove;
	private CheckBox? _stPreviewChk;
	private TextBlock? _stInfo;
	private MapItem? _snowPreviewItem;
	private GeoEditEntry? _snowPreview;                  // live preview of the Snow mode: drawn, never saved
	private System.Windows.Controls.Slider? _snBankH, _snBankW, _snRough;
	private CheckBox? _snPreview;
	private TextBlock? _snInfo;
	private readonly Dictionary<GeoEditEntry, (string Key, SnowShape Shape)> _snowCache = new Dictionary<GeoEditEntry, (string, SnowShape)>();
	private TextBox? _dtX, _dtY, _dtZ, _dtRx, _dtRy, _dtRz;
	private TextBlock? _dtInfo;
	private bool _dtSync;
	private bool _dtHooked;
	private static readonly System.Globalization.CultureInfo Inv = System.Globalization.CultureInfo.InvariantCulture;

	private string? GeoSpecPath()
	{
		string? repo = FindApplyRepo();
		return repo == null || _sceneKey == null ? null : Path.Combine(repo, "tools", "maps", "data", _sceneKey + "-geoedits.json");
	}

	private static string LevelOf(MapItem it) => Path.GetFileNameWithoutExtension(it.Source);

	private void SetGeoMode(bool on)
	{
		if (on && _pxMode)
		{
			_pxWin?.Close();
		}
		_geoMode = on;
		Dispatcher.BeginInvoke((Action)UpdateModeButtons);
		if (on)
		{
			LxEndProxy();
			if (_geoWin == null || !_geoWin.IsLoaded)
			{
				BuildGeoWindow();
			}
			_geoWin!.Show();
			LoadGeoEdits();
			GeoLiveHook(true);
			NoticeKit("Geometry edit: click a triangle to select it (Ctrl or Shift + click adds / removes more faces, double-click = the whole connected surface, drag = box). W / E / R move, rotate, scale the selection live; releasing keeps it (Ctrl+Z undoes). To move a WHOLE object instead: Esc, select it, Inspector > Enable editing. Esc leaves.");
		}
		else
		{
			GeoClear();
			GeoLiveHook(false);
			Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Background, (Action)LxSync);
		}
	}

	private void LoadGeoEdits()
	{
		string? p = GeoSpecPath();
		_geoEdits = p != null && File.Exists(p) ? GeoEditStore.Load(p) : new List<GeoEditEntry>();
		_geoAuto = new List<GeoEditEntry>();
		string? ap = p?.Replace("-geoedits.json", "-geoedits-auto.json");
		if (ap != null && File.Exists(ap))
		{
			try
			{
				_geoAuto = GeoEditStore.Load(ap).Where(a => a.Kind == "morph").ToList();
			}
			catch (Exception ex)
			{
				Log.Warn("Geometry edit: reading the auto snow edits failed: " + ex.Message);
			}
		}
		// one entry per removed placement: the old editor added a NEW entry on every removal and Restore only flipped one of them, so a record had up to 4 copies (a restored one
		// kept the others alive in the json and the build, ).  Keep one per (level, record): the inactive one when any copy is restored (geoedit.py rule), else the first.
		int before = _geoEdits.Count;
		foreach (IGrouping<string, GeoEditEntry> grp in _geoEdits.Where(e => e.Kind == "instance").GroupBy(e => e.Id).Where(x => x.Count() > 1).ToList())
		{
			GeoEditEntry one = grp.FirstOrDefault(e => !e.Active) ?? grp.First();
			foreach (GeoEditEntry e in grp.Where(e => !ReferenceEquals(e, one)).ToList())
			{
				_geoEdits.Remove(e);
			}
		}
		if (_geoEdits.Count != before)
		{
			Log.Warn($"geoedits: merged {before - _geoEdits.Count} duplicate instance entries");
			SaveGeoEdits();
		}
		RefreshGeoList();
	}

	private void SaveGeoEdits()
	{
		string? p = GeoSpecPath();
		if (p == null)
		{
			NoticeKit("Geometry edits NOT saved: no repo with tools/maps found (marker-art.json 'repo') or no map is open.");
			return;
		}
		GeoEditStore.Save(p, _sceneKey!, _geoEdits);
	}

	/// <summary>After the geometry import: hide what the spec removes (so the viewport shows what the MP build ships).</summary>
	private void ApplyGeoEditsToViewport()
	{
		if (_viewport == null || _sceneKey == null)
		{
			return;
		}
		LoadGeoEdits();
		foreach (GeoEditEntry g in _geoEdits.Where(e => e.Active).Concat(_geoAuto.Where(e => e.Active)))
		{
			ApplyOne(g, true);
		}
	}

	private void ApplyOne(GeoEditEntry g, bool removed)
	{
		if (_viewport == null)
		{
			return;
		}
		if (g.Kind == "transform")
		{
			LxApplyEntry(g, removed);
			return;
		}
		if (g.Kind == "instance")
		{
			MapItem? it = _viewport.MapItems.FirstOrDefault(i => LevelOf(i) == g.Level && "0x" + i.RecordOffset.ToString("x") == g.Record);
			if (it != null)
			{
				_viewport.SetMapItemHidden(it, removed);
			}
			return;
		}
		foreach (MapItem it in _viewport.MapItems.Where(i => LevelOf(i) == g.Level && i.BaseName == g.Asset && i.Meshes.Any(m => m.Name == g.Mesh)).ToList())
		{
			RefreshGeoItem(it, removed ? null : g);
		}
	}

	/// <summary>Redraws one level item from every active edit of its asset (except `exclude`): removed triangles (tris, detach), moved vertices (morph, in list order),
	/// the detached pieces at their moved pose.</summary>
	private void RefreshGeoItem(MapItem it, GeoEditEntry? exclude)
	{
		if (_viewport == null)
		{
			return;
		}
		string level = LevelOf(it);
		Dictionary<MeshData, HashSet<int>> rm = new Dictionary<MeshData, HashSet<int>>();
		Dictionary<MeshData, Dictionary<int, System.Numerics.Vector3>> mv = new Dictionary<MeshData, Dictionary<int, System.Numerics.Vector3>>();
		bool inv = System.Numerics.Matrix4x4.Invert(it.Transform, out System.Numerics.Matrix4x4 invT);
		IEnumerable<GeoEditEntry> allEdits = _geoAuto.Count > 0 ? _geoEdits.Concat(_geoAuto) : _geoEdits;     // the build applies the auto file after the user's
		if (_snowPreview != null)
		{
			allEdits = allEdits.Append(_snowPreview);
		}
		if (_stitchPreview.Count > 0)
		{
			allEdits = allEdits.Concat(_stitchPreview);
		}
		foreach (GeoEditEntry o in allEdits.Where(e => e.Kind != "instance" && e.Kind != "transform" && e.Level == level && e.Asset == it.BaseName))
		{
			MeshData? m = it.Meshes.FirstOrDefault(x => x.Name == o.Mesh);
			if (m == null)
			{
				continue;
			}
			bool use = o.Active && !ReferenceEquals(o, exclude);
			if (o.Kind == "detach")
			{
				if (use)
				{
					_viewport.ShowDetachedStatic(o, it, m);
				}
				else
				{
					_viewport.HideDetachedStatic(o);
				}
			}
			if (!use)
			{
				continue;
			}
			if (o.Kind == "tris" || o.Kind == "detach")
			{
				if (!rm.TryGetValue(m, out HashSet<int>? hs))
				{
					rm[m] = hs = new HashSet<int>();
				}
				hs.UnionWith(o.Tris);
			}
			else if (o.Kind == "morph" && inv)
			{
				if (!mv.TryGetValue(m, out Dictionary<int, System.Numerics.Vector3>? d))
				{
					mv[m] = d = new Dictionary<int, System.Numerics.Vector3>();
				}
				SnowShape? snow = o.Op == "snow" ? SnowFor(o, it, m) : null;
				StitchField? field = o.Op == "displace" ? StitchField.Of(o) : null;
				foreach (int v in o.Verts)
				{
					if ((uint)v >= (uint)m.Vertices.Count)
					{
						continue;
					}
					System.Numerics.Vector3 cur = d.TryGetValue(v, out System.Numerics.Vector3 c0) ? c0 : m.Vertices[v];
					System.Numerics.Vector3 w = System.Numerics.Vector3.Transform(cur, it.Transform);
					if (field != null)
					{
						d[v] = System.Numerics.Vector3.Transform(w + field.Delta(w), invT);
						continue;
					}
					if (snow != null)
					{
						w = new System.Numerics.Vector3(w.X, snow.Apply(w.X, w.Y, w.Z), w.Z);
						d[v] = System.Numerics.Vector3.Transform(w, invT);
						continue;
					}
					w = o.Op == "flatten" ? new System.Numerics.Vector3(w.X, o.Y, w.Z) : w + new System.Numerics.Vector3(o.Delta[0], o.Delta[1], o.Delta[2]);
					d[v] = System.Numerics.Vector3.Transform(w, invT);
				}
			}
		}
		if (_geoLive != null && ReferenceEquals(_geoLiveItem, it) && _geoLiveMesh != null && it.Meshes.Contains(_geoLiveMesh))
		{
			if (!mv.TryGetValue(_geoLiveMesh, out Dictionary<int, System.Numerics.Vector3>? lv))
			{
				mv[_geoLiveMesh] = lv = new Dictionary<int, System.Numerics.Vector3>();
			}
			foreach (var kv in _geoLive)
			{
				lv[kv.Key] = kv.Value;
			}
		}
		_viewport.RebuildItemWithout(it, rm, mv);
	}

	private void GeoLiveClearPreview()
	{
		if (_geoLive != null)
		{
			MapItem? pi = _geoLiveItem;
			_geoLive = null;
			if (pi != null)
			{
				RefreshGeoItem(pi, null);
			}
		}
	}

	private void GeoClear()
	{
		if (_viewport?.DetachActive == true)
		{
			GeoDetachCancel();
		}
		if (_kit != null)
		{
			_kit.GeoTris = new List<float[]>();
		}
		_geoSel.Clear();
		GeoLiveClearPreview();
		if (_snowPreview != null)
		{
			GeoEditEntry oldPrev = _snowPreview;
			MapItem? prevItem = _geoItem;
			_snowPreview = null;
			_snowCache.Remove(oldPrev);
			if (prevItem != null)
			{
				RefreshGeoItem(prevItem, null);
			}
		}
		_geoItem = null;
		_geoMesh = null;
		_viewport?.ClearGeoHighlight();
		GeoLiveSync();
		GeoStatus();
	}

	private void GeoStatus()
	{
		if (_geoStatus == null)
		{
			return;
		}
		if (_geoItem == null || _geoMesh == null || _geoSel.Count == 0)
		{
			_geoStatus.Text = "Nothing selected. Click the geometry in the scene.";
			return;
		}
		float[] box = GeoEditStore.WorldBox(_geoMesh, _geoSel, _geoItem.Transform, 0.03f);
		GeoCollisionPreview(box);
		if (_snPreview?.IsChecked == true)
		{
			SnowPreviewUpdate();
		}
		int coll = 0;
		var ct = _viewport?.CollisionOf(LevelOf(_geoItem));
		if (ct.HasValue)
		{
			coll = GeoEditStore.CollisionInside(ct.Value.Tris, ct.Value.Count, box).Count;
		}
		var (bShared, bFree) = GeoTopo.DetachFit(_geoMesh, _geoSel);
		int shared = _viewport?.MapItems.Count(i => ReferenceEquals(i.Meshes, _geoItem.Meshes)) ?? 1;
		_geoStatus.Text = $"{_geoItem.Name} / {_geoMesh.Name}: {_geoSel.Count} of {_geoMesh.Indices.Count / 3} triangles selected. Collision triangles wholly inside the selection box: {(ct.HasValue ? coll.ToString() : "unknown (collision not loaded)")}."
			+ (shared > 1 ? $"  This mesh is shared by {shared} placements: only 'Remove whole instance' works." : "")
			+ (bShared == 0 ? "  Detach: closed piece (ok)." : bShared <= bFree ? $"  Detach: {bShared} vertices shared with the rest, {bFree} free slots (ok)." : $"  Detach: NOT possible as is: {bShared} vertices are shared with the rest of the mesh and only {bFree} free slots exist ('Select closed part' grows the selection to whole connected parts).");
	}

	// ---- box / lasso select (drag in Geometry edit mode)

	private bool _geoLasso;
	private readonly List<Point> _geoLassoPts = new List<Point>();
	private CheckBox? _geoLassoBox;

	private void GeoDragMove(Point p)
	{
		if (_overlay == null)
		{
			return;
		}
		if (_geoLasso)
		{
			if (_geoLassoPts.Count == 0 || (p - _geoLassoPts[^1]).Length > 3)
			{
				_geoLassoPts.Add(p);
			}
			if (_kit != null)
			{
				_kit.Lasso = new List<Point>(_geoLassoPts);
			}
		}
		else
		{
			_overlay.Surface.Marquee = new Rect(_geoDown, p);
		}
		_overlay.Surface.Invalidate();
	}

	private static bool InPoly(List<Point> poly, Point p)
	{
		bool inside = false;
		for (int i = 0, j = poly.Count - 1; i < poly.Count; j = i++)
		{
			if ((poly[i].Y > p.Y) != (poly[j].Y > p.Y) && p.X < (poly[j].X - poly[i].X) * (p.Y - poly[i].Y) / (poly[j].Y - poly[i].Y) + poly[i].X)
			{
				inside = !inside;
			}
		}
		return inside;
	}

	/// <summary>Releases a drag: every triangle of the active submesh (else the one under the drag start) whose centre projects into the rectangle / lasso.</summary>
	private void GeoDragEnd(Point up, bool shift, bool ctrl)
	{
		if (_overlay != null)
		{
			_overlay.Surface.Marquee = null;
		}
		List<Point> poly = new List<Point>(_geoLassoPts);
		_geoLassoPts.Clear();
		if (_kit != null)
		{
			_kit.Lasso = new List<Point>();
		}
		if (_viewport == null)
		{
			return;
		}
		if (_geoMesh == null || _geoItem == null)
		{
			var hit = _viewport.PickTriangle((int)_geoDown.X, (int)_geoDown.Y);
			if (hit == null)
			{
				NoticeKit("Start the drag on the geometry (or click a part first): the box / lasso selects inside the active submesh.");
				return;
			}
			_geoItem = hit.Value.Item;
			_geoMesh = hit.Value.Mesh;
			_geoSel.Clear();
		}
		Rect rect = new Rect(_geoDown, up);
		HashSet<int> inside = new HashSet<int>();
		MeshData m = _geoMesh!;
		for (int t = 0; t < m.Indices.Count / 3; t++)
		{
			int a = m.Indices[3 * t], b = m.Indices[3 * t + 1], c = m.Indices[3 * t + 2];
			if (a == b || (uint)a >= (uint)m.Vertices.Count || (uint)b >= (uint)m.Vertices.Count || (uint)c >= (uint)m.Vertices.Count)
			{
				continue;
			}
			System.Numerics.Vector3 ctr = System.Numerics.Vector3.Transform((m.Vertices[a] + m.Vertices[b] + m.Vertices[c]) / 3f, _geoItem!.Transform);
			if (_viewport.WorldToView(ctr, out Point sp) && (_geoLasso && poly.Count > 2 ? InPoly(poly, sp) : rect.Contains(sp)))
			{
				inside.Add(t);
			}
		}
		if (ctrl)
		{
			foreach (int t in inside)
			{
				if (!_geoSel.Remove(t))
				{
					_geoSel.Add(t);
				}
			}
		}
		else if (shift)
		{
			_geoSel.UnionWith(inside);
		}
		else
		{
			_geoSel = inside;
		}
		GeoShow();
		_overlay?.Surface.Invalidate();
	}

	/// <summary>The collision triangles that go with the selection (same tests as level_edit's _tri_sel), drawn on the overlay.</summary>
	private void GeoCollisionPreview(float[] box)
	{
		if (_kit == null || _geoItem == null)
		{
			return;
		}
		var ct = _viewport?.CollisionOf(LevelOf(_geoItem));
		List<float[]> hits = new List<float[]>();
		string mode = (string?)_geoColl?.SelectedItem ?? "inside";
		if (ct.HasValue && mode != "none")
		{
			float[] t = ct.Value.Tris;
			for (int i = 0; i < ct.Value.Count && hits.Count < 6000; i++)
			{
				int o = i * 9;
				int nin = 0;
				float cx = 0, cy = 0, cz = 0;
				for (int v = 0; v < 3; v++)
				{
					float x = t[o + 3 * v], y = t[o + 3 * v + 1], z = t[o + 3 * v + 2];
					cx += x / 3f; cy += y / 3f; cz += z / 3f;
					if (x >= box[0] && y >= box[1] && z >= box[2] && x <= box[3] && y <= box[4] && z <= box[5])
					{
						nin++;
					}
				}
				bool cin = cx >= box[0] && cy >= box[1] && cz >= box[2] && cx <= box[3] && cy <= box[4] && cz <= box[5];
				if (mode == "inside" ? nin == 3 : mode == "centroid" ? cin : nin > 0)
				{
					hits.Add(new[] { t[o], t[o + 1], t[o + 2], t[o + 3], t[o + 4], t[o + 5], t[o + 6], t[o + 7], t[o + 8] });
				}
			}
		}
		_kit.GeoTris = hits;
		_overlay?.Surface.Invalidate();
	}

	private void GeoPick(Point p, bool shift, bool ctrl, bool dbl = false)
	{
		if (_viewport == null)
		{
			return;
		}
		if (_geoPickY)
		{
			_geoPickY = false;
			var sp = _viewport.PickSurface((int)p.X, (int)p.Y);
			if (sp.HasValue && _mvY != null)
			{
				_mvY.Text = sp.Value.P.Y.ToString("0.###", Inv);
				NoticeKit($"Ground height {_mvY.Text} (picked on the {(sp.Value.Coll ? "collision" : "render geometry")}). 'Flatten selection to Y' applies it.");
			}
			else
			{
				NoticeKit("No surface under the click (collision not loaded / indexing still running): try again.");
			}
			return;
		}
		if (GeoStitchClick(p))
		{
			return;
		}
		var hit = _viewport.PickTriangle((int)p.X, (int)p.Y);
		if (hit == null)
		{
			if (!shift && !ctrl && !dbl)
			{
				GeoClear();
			}
			return;
		}
		var (item, mesh, tri) = hit.Value;
		if (!ReferenceEquals(item, _geoItem) || !ReferenceEquals(mesh, _geoMesh))
		{
			_geoSel.Clear();
			_geoItem = item;
			_geoMesh = mesh;
		}
		bool multi = shift || ctrl;
		if (dbl)
		{
			HashSet<int> f = GeoFlood(mesh, tri);
			if (multi)
			{
				_geoSel.UnionWith(f);
			}
			else
			{
				_geoSel = f;
			}
		}
		else if (multi)
		{
			if (!_geoSel.Remove(tri))
			{
				_geoSel.Add(tri);
			}
		}
		else
		{
			_geoSel = new HashSet<int> { tri };
		}
		GeoShow();
	}

	private void GeoShow()
	{
		if (_geoItem != null && _geoMesh != null)
		{
			_viewport?.ShowGeoHighlight(_geoItem, _geoMesh, _geoSel);
		}
		GeoLiveSync();
		GeoStatus();
	}

	private void GeoOp(string op)
	{
		if (_geoMesh == null)
		{
			return;
		}
		GeoTopo t = GeoTopo.Of(_geoMesh);
		switch (op)
		{
		case "grow":
			_geoSel = t.Grow(_geoMesh, _geoSel);
			break;
		case "shrink":
			_geoSel = t.Shrink(_geoMesh, _geoSel);
			break;
		case "coplanar":
			_geoSel = t.Coplanar(_geoMesh, _geoSel);
			break;
		case "closed":
			_geoSel = GeoTopo.IndexClosure(_geoMesh, _geoSel);
			break;
		case "island":
			_geoSel = _geoSel.SelectMany(x => t.IslandOf(x)).ToHashSet();
			break;
		case "all":
			_geoSel = Enumerable.Range(0, _geoMesh.Indices.Count / 3).Where(i => _geoMesh.Indices[3 * i] != _geoMesh.Indices[3 * i + 1]).ToHashSet();
			break;
		}
		GeoShow();
	}

	private static bool TryF(TextBox? t, out float v)
	{
		return float.TryParse((t?.Text ?? "").Trim().Replace(',', '.'), System.Globalization.NumberStyles.Float, Inv, out v);
	}

	/// <summary>Why the selection cannot be morphed / detached (null = fine).</summary>
	private string? GeoSelectionProblem()
	{
		if (_geoItem == null || _geoMesh == null || _geoSel.Count == 0 || _viewport == null || _sceneKey == null)
		{
			return "Select some geometry first (click a part, or drag a box / lasso).";
		}
		MapItem it = _geoItem;
		string level = LevelOf(it);
		if (_viewport.MapItems.Count(i => ReferenceEquals(i.Meshes, it.Meshes) || (LevelOf(i) == level && i.BaseName == it.BaseName && i.Meshes.Any(m => m.Name == _geoMesh.Name))) > 1)
		{
			return "This mesh is a prototype shared by several placements: the pipeline can only edit world-space (baked) meshes.";
		}
		if (it.Meshes.Count(m => m.Name == _geoMesh.Name) > 1)
		{
			return "Two submeshes of this item have the same name: the pipeline cannot tell them apart.";
		}
		return null;
	}

	private List<int> GeoSelVerts(bool includeBorder)
	{
		MeshData m = _geoMesh!;
		SortedSet<int> vs = new SortedSet<int>();
		foreach (int t in _geoSel)
		{
			if (m.Indices[3 * t] == m.Indices[3 * t + 1])
			{
				continue;
			}
			vs.Add(m.Indices[3 * t]); vs.Add(m.Indices[3 * t + 1]); vs.Add(m.Indices[3 * t + 2]);
		}
		if (!includeBorder)
		{
			GeoTopo topo = GeoTopo.Of(m);
			vs.RemoveWhere(v => topo.VertTris[topo.Weld[v]].Any(o => !_geoSel.Contains(o) && m.Indices[3 * o] != m.Indices[3 * o + 1]));
		}
		return vs.ToList();
	}

	private static float[] VertBox(MeshData m, IEnumerable<int> verts, System.Numerics.Matrix4x4 world, float margin)
	{
		System.Numerics.Vector3 lo = new System.Numerics.Vector3(float.MaxValue), hi = new System.Numerics.Vector3(float.MinValue);
		foreach (int v in verts)
		{
			System.Numerics.Vector3 p = System.Numerics.Vector3.Transform(m.Vertices[v], world);
			lo = System.Numerics.Vector3.Min(lo, p);
			hi = System.Numerics.Vector3.Max(hi, p);
		}
		return new[] { lo.X - margin, lo.Y - margin, lo.Z - margin, hi.X + margin, hi.Y + margin, hi.Z + margin };
	}

	/// <summary>Morph: the vertices of the selected triangles move (flatten to a height / translate). Render + shadow proxies + collision follow in the build (level_morph.py).</summary>
	/// <summary>Snow formula object of an entry (collision walls + selection boundary), cached until its parameters / selection change.</summary>
	private SnowShape? SnowFor(GeoEditEntry o, MapItem it, MeshData m)
	{
		string key = $"{o.Y:0.####}|{o.BankH:0.####}|{o.BankW:0.####}|{o.BankP:0.###}|{o.Rough:0.####}|{o.Seed}|{o.Verts.Count}|{(o.Verts.Count > 0 ? o.Verts[0] : 0)}|{o.Name}";
		if (_snowCache.TryGetValue(o, out var c) && c.Key == key)
		{
			return c.Shape;
		}
		SnowShape sh = new SnowShape(o.Y, o.BankH, o.BankW, o.BankP, o.Rough, o.Seed != 0 ? o.Seed : SnowShape.SeedOf(o.Name));
		var ct = _viewport?.CollisionOf(o.Level);
		if (ct.HasValue && o.Box.Length == 6)
		{
			sh.SetWalls(ct.Value.Tris, ct.Value.Count, o.Box);
		}
		sh.SetBoundary(m, o.Verts, it.Transform);
		_snowCache[o] = (key, sh);
		return sh;
	}

	private string SnowName(MapItem it) => $"{it.BaseName} snow {_geoEdits.Count(e => e.Kind == "morph" && e.Asset == it.BaseName) + 1}";

	/// <summary>Builds the Snow morph entry from the current selection + sliders (null + notice when something is missing).</summary>
	private GeoEditEntry? SnowEntry(bool notify)
	{
		string? prob = GeoSelectionProblem();
		if (prob != null)
		{
			if (notify)
			{
				NoticeKit(prob);
			}
			return null;
		}
		MapItem it = _geoItem!;
		MeshData mesh = _geoMesh!;
		if (!TryF(_mvY, out float y))
		{
			if (notify)
			{
				NoticeKit("Type the base height Y (or 'Pick ground' and click the ground): the snow level between the obstacles.");
			}
			return null;
		}
		GeoEditEntry g = new GeoEditEntry { Kind = "morph", Version = 1, Level = LevelOf(it), Asset = it.BaseName, Mesh = mesh.Name, Collision = (string?)_mvColl?.SelectedItem ?? "match", Op = "snow", Y = y };
		g.BankH = (float)(_snBankH?.Value ?? SnowShape.DefaultBankH);
		g.BankW = (float)(_snBankW?.Value ?? SnowShape.DefaultBankW);
		g.Rough = (float)(_snRough?.Value ?? SnowShape.DefaultRough);
		g.Verts = GeoSelVerts(_mvBorder?.IsChecked != false);
		if (g.Verts.Count == 0)
		{
			if (notify)
			{
				NoticeKit("No vertex left (the border vertices are excluded and the selection has no inner ones).");
			}
			return null;
		}
		g.Box = VertBox(mesh, g.Verts, it.Transform, 0.01f);
		g.Name = SnowName(it);
		g.Seed = SnowShape.SeedOf(g.Name);
		return g;
	}

	/// <summary>Redraws the live Snow preview (or removes it when the checkbox is off / nothing valid is selected).</summary>
	private void SnowPreviewUpdate()
	{
		if (_snInfo != null && _snBankH != null && _snBankW != null && _snRough != null)
		{
			_snInfo.Text = $"bank height {_snBankH.Value:0.00} m, width {_snBankW.Value:0.00} m, roughness {_snRough.Value:0.000} m (falloff p {SnowShape.DefaultBankP:0.#})";
		}
		MapItem? it = _geoItem;
		MapItem? oldItem = _snowPreviewItem;
		GeoEditEntry? old = _snowPreview;
		GeoEditEntry? g = _snPreview?.IsChecked == true ? SnowEntry(false) : null;
		_snowPreview = g;
		_snowPreviewItem = g != null ? it : null;
		if (old != null)
		{
			_snowCache.Remove(old);
		}
		if (oldItem != null && !ReferenceEquals(oldItem, it))
		{
			RefreshGeoItem(oldItem, null);
		}
		if (it != null && (g != null || old != null))
		{
			RefreshGeoItem(it, null);
		}
	}

	private void GeoSnow()
	{
		GeoEditEntry? g = SnowEntry(true);
		if (g == null)
		{
			return;
		}
		MapItem it = _geoItem!;
		MeshData mesh = _geoMesh!;
		GeoEditEntry? old = _snowPreview;
		_snowPreview = null;
		if (old != null)
		{
			_snowCache.Remove(old);
		}
		g.Check = GeoEditStore.CheckPoints(mesh, g.Verts, it.Transform);
		var ct = _viewport!.CollisionOf(g.Level);
		g.CollisionTriangles = ct.HasValue ? GeoEditStore.CollisionInside(ct.Value.Tris, ct.Value.Count, g.Box).Count : 0;
		GeoClear();
		GeoRemoveCommand cmd = new GeoRemoveCommand(this, g, fresh: true, active: true, $"Snow {g.Name}");
		cmd.Apply();
		_document.Undo.Record(cmd);
		NoticeKit($"Snow: {g.Name} ({g.Verts.Count} vertices, bank {g.BankH:0.00} m / {g.BankW:0.00} m, roughness {g.Rough:0.000} m). Saved; 'Save + apply' runs the pipeline (render + shadow proxies + collision). Ctrl+Z undoes it.");
	}

	// ---------------------------------------------------------------- Snow Stitch (connect two snow meshes across a gap; tools/maps/snow_stitch.py is the offline twin)

	/// <summary>World positions of every vertex of the mesh with all active morph entries applied (list order): what the viewport draws and what the build sees before a new entry.</summary>
	private System.Numerics.Vector3[] CurrentWorld(MapItem it, MeshData m)
	{
		Dictionary<int, System.Numerics.Vector3> d = new Dictionary<int, System.Numerics.Vector3>();
		bool inv = System.Numerics.Matrix4x4.Invert(it.Transform, out System.Numerics.Matrix4x4 invT);
		foreach (GeoEditEntry o in _geoEdits.Where(e => e.Active && e.Kind == "morph" && e.Level == LevelOf(it) && e.Asset == it.BaseName && e.Mesh == m.Name))
		{
			SnowShape? snow = o.Op == "snow" ? SnowFor(o, it, m) : null;
			StitchField? field = o.Op == "displace" ? StitchField.Of(o) : null;
			foreach (int v in o.Verts)
			{
				if ((uint)v >= (uint)m.Vertices.Count || !inv)
				{
					continue;
				}
				System.Numerics.Vector3 w = System.Numerics.Vector3.Transform(d.TryGetValue(v, out System.Numerics.Vector3 c0) ? c0 : m.Vertices[v], it.Transform);
				w = field != null ? w + field.Delta(w)
					: snow != null ? new System.Numerics.Vector3(w.X, snow.Apply(w.X, w.Y, w.Z), w.Z)
					: o.Op == "flatten" ? new System.Numerics.Vector3(w.X, o.Y, w.Z) : w + new System.Numerics.Vector3(o.Delta[0], o.Delta[1], o.Delta[2]);
				d[v] = System.Numerics.Vector3.Transform(w, invT);
			}
		}
		System.Numerics.Vector3[] r = new System.Numerics.Vector3[m.Vertices.Count];
		for (int i = 0; i < r.Length; i++)
		{
			r[i] = System.Numerics.Vector3.Transform(d.TryGetValue(i, out System.Numerics.Vector3 c1) ? c1 : m.Vertices[i], it.Transform);
		}
		return r;
	}

	private void StitchPick(bool a)
	{
		string? prob = GeoSelectionProblem();
		if (prob != null)
		{
			NoticeKit(prob);
			return;
		}
		if (a)
		{
			_stA = _geoItem; _stMeshA = _geoMesh;
		}
		else
		{
			_stB = _geoItem; _stMeshB = _geoMesh;
		}
		StitchPreviewUpdate();
	}

	private StitchParams StitchParamsNow() => new StitchParams
	{
		MaxGapH = (float)(_stGapH?.Value ?? 1.5), MaxGapV = (float)(_stGapV?.Value ?? 0.5), Ring = (float)(_stRing?.Value ?? 2.0), MaxMove = (float)(_stMove?.Value ?? 1.0)
	};

	/// <summary>Plans the stitch of mesh A and mesh B -> the two morph entries (either may be null) + the text for the window.</summary>
	private (GeoEditEntry? A, GeoEditEntry? B, string Report) StitchBuild()
	{
		if (_stA == null || _stMeshA == null || _stB == null || _stMeshB == null)
		{
			return (null, null, "Press 'Click A then B in the scene' and click the two snow meshes.");
		}
		if (ReferenceEquals(_stMeshA, _stMeshB))
		{
			return (null, null, "A and B are the same mesh: pick two different snow meshes.");
		}
		StitchParams prm = StitchParamsNow();
		System.Numerics.Vector3[] wa = CurrentWorld(_stA, _stMeshA), wb = CurrentWorld(_stB, _stMeshB);
		(System.Numerics.Vector3[] ua, int[] ma) = SnowStitch.WeldPositions(wa);
		(System.Numerics.Vector3[] ub, int[] mb) = SnowStitch.WeldPositions(wb);
		int[][] ta = SnowStitch.WeldTris(_stMeshA, ma), tb = SnowStitch.WeldTris(_stMeshB, mb);
		StitchSide sa = SnowStitch.PlanSide(ua, ta, ub, tb, prm), sb = SnowStitch.PlanSide(ub, tb, ua, ta, prm);
		int n = _geoEdits.Count(e => e.Kind == "morph" && e.Op == "displace" && e.Asset == _stA.BaseName) + 1;
		GeoEditEntry? ga = SnowStitch.MakeEntry($"{_stA.BaseName} stitch {n}", LevelOf(_stA), _stA.BaseName, _stMeshA.Name, wa, sa, prm);
		GeoEditEntry? gb = SnowStitch.MakeEntry($"{_stB.BaseName} stitch {n}", LevelOf(_stB), _stB.BaseName, _stMeshB.Name, wb, sb, prm);
		System.Text.StringBuilder t = new System.Text.StringBuilder();
		t.Append($"A {_stA.BaseName}: {sa.Moved.Length} edge vertices meet B (largest gap {sa.MaxGapSeen:0.00} m, longest move {sa.MaxMoveSeen:0.00} m).  B {_stB.BaseName}: {sb.Moved.Length} meet A (gap {sb.MaxGapSeen:0.00} m, move {sb.MaxMoveSeen:0.00} m).");
		if (sa.TooWide + sb.TooWide > 0)
		{
			t.Append($"  GAP TOO WIDE: {sa.TooWide + sb.TooWide} edge vertices would have to move more than {prm.MaxMove:0.0#} m - extend the snow with the snow tool first (nothing is stretched).");
		}
		if (ga == null && gb == null)
		{
			float c = Math.Min(sa.ClosestH, sb.ClosestH);
			t.Append(c < float.MaxValue ? $"  Nothing to stitch within {prm.MaxGapH:0.0#} m / {prm.MaxGapV:0.0#} m: the closest open edges are {c:0.00} m apart horizontally." : "  One of the meshes has no open edge.");
		}
		return (ga, gb, t.ToString());
	}

	/// <summary>Redraws the stitch preview (or clears it) and the report.</summary>
	private void StitchPreviewUpdate()
	{
		List<MapItem> touched = new List<MapItem>();
		if (_stA != null)
		{
			touched.Add(_stA);
		}
		if (_stB != null)
		{
			touched.Add(_stB);
		}
		_stitchPreview.Clear();
		(GeoEditEntry? a, GeoEditEntry? b, string rep) = StitchBuild();
		if (_stPreviewChk?.IsChecked == true)
		{
			if (a != null)
			{
				_stitchPreview.Add(a);
			}
			if (b != null)
			{
				_stitchPreview.Add(b);
			}
		}
		if (_stInfo != null)
		{
			_stInfo.Text = (_stA != null ? $"A: {_stA.BaseName}" : "A: -") + "   " + (_stB != null ? $"B: {_stB.BaseName}" : "B: -") + "\n" + rep;
		}
		foreach (MapItem it in touched.Distinct())
		{
			RefreshGeoItem(it, null);
		}
	}

	private void GeoStitch()
	{
		(GeoEditEntry? a, GeoEditEntry? b, string rep) = StitchBuild();
		if (a == null && b == null)
		{
			NoticeKit(rep);
			return;
		}
		List<MapItem> touched = new List<MapItem> { _stA!, _stB! };
		_stitchPreview.Clear();
		foreach (MapItem it in touched.Distinct())
		{
			RefreshGeoItem(it, null);
		}
		List<GeoRemoveCommand> cmds = new List<GeoRemoveCommand>();
		foreach ((GeoEditEntry? g, MapItem it, MeshData m) in new[] { (a, _stA!, _stMeshA!), (b, _stB!, _stMeshB!) })
		{
			if (g == null)
			{
				continue;
			}
			System.Numerics.Vector3[] w = CurrentWorld(it, m);
			int cn = Math.Min(6, g.Verts.Count);
			g.Check = Enumerable.Range(0, cn).Select(k => g.Verts[(int)((long)k * (g.Verts.Count - 1) / Math.Max(1, cn - 1))]).Select(v => new[] { w[v].X, w[v].Y, w[v].Z }).ToList();
			var ct = _viewport!.CollisionOf(g.Level);
			g.CollisionTriangles = ct.HasValue ? GeoEditStore.CollisionInside(ct.Value.Tris, ct.Value.Count, g.Box).Count : 0;
			cmds.Add(new GeoRemoveCommand(this, g, fresh: true, active: true, $"Stitch {g.Name}"));
		}
		GeoStitchCommand cmd = new GeoStitchCommand(cmds, $"Snow Stitch {(a ?? b)!.Name}");
		cmd.Apply();
		_document.Undo.Record(cmd);
		NoticeKit($"Snow Stitch saved ({cmds.Count} entries, listed below as '... stitch N': Restore / Delete there). 'Save + apply' runs the pipeline: render, shadow proxies and collision follow the same seam. Ctrl+Z undoes it. {rep}");
	}

	private sealed class GeoStitchCommand : IEditorCommand
	{
		private readonly List<GeoRemoveCommand> _c;
		public string Description { get; }

		public GeoStitchCommand(List<GeoRemoveCommand> c, string description)
		{
			_c = c; Description = description;
		}

		public void Apply()
		{
			foreach (GeoRemoveCommand c in _c)
			{
				c.Apply();
			}
		}

		public void Revert()
		{
			for (int i = _c.Count - 1; i >= 0; i--)
			{
				_c[i].Revert();
			}
		}
	}

	/// <summary>Undoable permanent delete of a list entry: it is gone from the json (Restore only deactivates it).</summary>
	private sealed class GeoDeleteCommand : IEditorCommand
	{
		private readonly MainWindow _w;
		private readonly GeoEditEntry _g;
		private int _idx = -1;
		public string Description { get; }

		public GeoDeleteCommand(MainWindow w, GeoEditEntry g)
		{
			_w = w; _g = g; Description = $"Delete {g.Name}";
		}

		public void Apply()
		{
			_idx = _w._geoEdits.IndexOf(_g);
			if (_idx < 0)
			{
				return;
			}
			_w.ApplyOne(_g, false);
			_w._geoEdits.RemoveAt(_idx);
			_w.SaveGeoEdits();
			_w.RefreshGeoList();
		}

		public void Revert()
		{
			if (_w._geoEdits.Contains(_g))
			{
				return;
			}
			_w._geoEdits.Insert(Math.Clamp(_idx, 0, _w._geoEdits.Count), _g);
			_w.ApplyOne(_g, _g.Active);
			_w.SaveGeoEdits();
			_w.RefreshGeoList();
		}
	}


	private void GeoMorph(bool flatten)
	{
		string? prob = GeoSelectionProblem();
		if (prob != null)
		{
			NoticeKit(prob);
			return;
		}
		MapItem it = _geoItem!;
		MeshData mesh = _geoMesh!;
		GeoEditEntry g = new GeoEditEntry { Kind = "morph", Version = 1, Level = LevelOf(it), Asset = it.BaseName, Mesh = mesh.Name, Collision = (string?)_mvColl?.SelectedItem ?? "match" };
		g.Verts = GeoSelVerts(_mvBorder?.IsChecked != false);
		if (g.Verts.Count == 0)
		{
			NoticeKit("No vertex left (the border vertices are excluded and the selection has no inner ones).");
			return;
		}
		if (flatten)
		{
			if (!TryF(_mvY, out float y))
			{
				NoticeKit("Type the height Y (or 'Pick ground' and click the ground).");
				return;
			}
			g.Op = "flatten";
			g.Y = y;
		}
		else
		{
			if (!TryF(_mvDx, out float dx) || !TryF(_mvDy, out float dy) || !TryF(_mvDz, out float dz))
			{
				NoticeKit("Type the three offsets dX dY dZ (metres).");
				return;
			}
			if (dx == 0 && dy == 0 && dz == 0)
			{
				NoticeKit("All three offsets are 0.");
				return;
			}
			g.Op = "translate";
			g.Delta = new[] { dx, dy, dz };
		}
		g.Box = VertBox(mesh, g.Verts, it.Transform, 0.01f);
		g.Check = GeoEditStore.CheckPoints(mesh, g.Verts, it.Transform);
		g.Name = $"{it.BaseName} {g.Op} {_geoEdits.Count(e => e.Kind == "morph" && e.Asset == it.BaseName) + 1}";
		var ct = _viewport!.CollisionOf(g.Level);
		g.CollisionTriangles = ct.HasValue ? GeoEditStore.CollisionInside(ct.Value.Tris, ct.Value.Count, g.Box).Count : 0;
		GeoClear();
		GeoRemoveCommand cmd = new GeoRemoveCommand(this, g, fresh: true, active: true, $"Morph {g.Name}");
		cmd.Apply();
		_document.Undo.Record(cmd);
		NoticeKit($"Morph: {g.Name} ({g.Verts.Count} vertices). Saved; 'Save + apply' in the Map check runs the pipeline (render + shadow proxies + collision). Ctrl+Z undoes it.");
	}

	/// <summary>Detach step 1: the selection becomes a separate piece with the translate / rotate gizmo (W / E); the original triangles are hidden while you place it.</summary>
	private void GeoDetachBegin()
	{
		string? prob = GeoSelectionProblem();
		if (prob != null)
		{
			NoticeKit(prob);
			return;
		}
		MapItem it = _geoItem!;
		MeshData mesh = _geoMesh!;
		var (shared, free) = GeoTopo.DetachFit(mesh, _geoSel);
		if (shared > free)
		{
			NoticeKit($"Detach is not possible for this selection: {shared} of its vertices are shared with the rest of the mesh and the mesh has only {free} free vertex slots (the level's vertex buffers cannot grow). Use 'Select closed part' to select whole connected parts, then try again.");
			return;
		}
		float[] bx = GeoEditStore.WorldBox(mesh, _geoSel, it.Transform, 0f);
		System.Numerics.Vector3 pivot = new System.Numerics.Vector3((bx[0] + bx[3]) / 2, (bx[1] + bx[4]) / 2, (bx[2] + bx[5]) / 2);
		GeoLiveEndProxy();
		if (!_dtHooked && _viewport != null)
		{
			_viewport.DetachChanged += OnDetachChanged;
			_dtHooked = true;
		}
		if (_viewport == null || !_viewport.BeginDetach(it, mesh, _geoSel, pivot))
		{
			NoticeKit("Could not build the piece preview.");
			return;
		}
		Dictionary<MeshData, HashSet<int>> rm = new Dictionary<MeshData, HashSet<int>> { [mesh] = new HashSet<int>(_geoSel) };
		_viewport.RebuildItemWithout(it, rm);
		_viewport.ClearGeoHighlight();
		OnDetachChanged();
		if (_dtInfo != null)
		{
			_dtInfo.Text = $"Piece of {_geoSel.Count} triangles ({(shared == 0 ? "closed" : shared + " shared vertices cloned into free slots")}). Move it with W (translate) / E (rotate) in the scene, or type values and press 'Apply typed values'. 'Commit detach' saves it, 'Cancel' puts it back.";
		}
	}

	private void OnDetachChanged()
	{
		var st = _viewport?.DetachState();
		if (!st.HasValue)
		{
			return;
		}
		_dtSync = true;
		try
		{
			System.Numerics.Vector3 e = EulerMath.QuaternionToEulerDegrees(st.Value.Rotation);
			void S(TextBox? t, float v)
			{
				if (t != null)
				{
					t.Text = v.ToString("0.###", Inv);
				}
			}
			S(_dtX, st.Value.Translation.X); S(_dtY, st.Value.Translation.Y); S(_dtZ, st.Value.Translation.Z);
			S(_dtRx, e.X); S(_dtRy, e.Y); S(_dtRz, e.Z);
		}
		finally
		{
			_dtSync = false;
		}
	}

	private void GeoDetachApplyTyped()
	{
		if (_viewport?.DetachActive != true)
		{
			return;
		}
		if (!TryF(_dtX, out float x) || !TryF(_dtY, out float y) || !TryF(_dtZ, out float z) || !TryF(_dtRx, out float rx) || !TryF(_dtRy, out float ry) || !TryF(_dtRz, out float rz))
		{
			NoticeKit("Detach: the six values must be numbers.");
			return;
		}
		_viewport.SetDetachState(new System.Numerics.Vector3(x, y, z), EulerMath.EulerDegreesToQuaternion(new System.Numerics.Vector3(rx, ry, rz)));
	}

	private void GeoDetachCancel()
	{
		if (_viewport?.DetachActive != true)
		{
			return;
		}
		_viewport.EndDetach();
		if (_geoItem != null)
		{
			RefreshGeoItem(_geoItem, null);
		}
		if (_dtInfo != null)
		{
			_dtInfo.Text = "Detach cancelled.";
		}
	}

	private void GeoDetachCommit()
	{
		var st = _viewport?.DetachState();
		if (!st.HasValue || _geoItem == null || _geoMesh == null)
		{
			NoticeKit("Detach: nothing to commit (press 'Detach selection' first).");
			return;
		}
		MapItem it = _geoItem;
		MeshData mesh = _geoMesh;
		float[] bx = GeoEditStore.WorldBox(mesh, _geoSel, it.Transform, 0f);
		System.Numerics.Vector3 pivot = new System.Numerics.Vector3((bx[0] + bx[3]) / 2, (bx[1] + bx[4]) / 2, (bx[2] + bx[5]) / 2);
		System.Numerics.Quaternion q = st.Value.Rotation;
		if (st.Value.Translation.LengthSquared() < 1E-8f && Math.Abs(Math.Abs(q.W) - 1f) < 1E-6f)
		{
			NoticeKit("The piece was not moved: nothing to save (Cancel puts it back).");
			return;
		}
		GeoEditEntry g = new GeoEditEntry
		{
			Kind = "detach", Version = 1, Level = LevelOf(it), Asset = it.BaseName, Mesh = mesh.Name, Tris = _geoSel.OrderBy(x => x).ToList(),
			Collision = (string?)_geoColl?.SelectedItem ?? "inside", Pivot = new[] { pivot.X, pivot.Y, pivot.Z }, Rotation = new[] { q.X, q.Y, q.Z, q.W },
			Translation = new[] { st.Value.Translation.X, st.Value.Translation.Y, st.Value.Translation.Z }
		};
		g.Box = GeoEditStore.WorldBox(mesh, _geoSel, it.Transform, 0.03f);
		g.Check = GeoEditStore.CheckPoints(mesh, GeoSelVerts(true), it.Transform);
		g.Name = $"{it.BaseName} detach {_geoEdits.Count(e => e.Kind == "detach" && e.Asset == it.BaseName) + 1}";
		var ct = _viewport!.CollisionOf(g.Level);
		g.CollisionTriangles = ct.HasValue ? GeoEditStore.CollisionInside(ct.Value.Tris, ct.Value.Count, g.Box).Count : 0;
		_viewport.EndDetach();
		GeoClear();
		GeoRemoveCommand cmd = new GeoRemoveCommand(this, g, fresh: true, active: true, $"Detach {g.Name}");
		cmd.Apply();
		_document.Undo.Record(cmd);
		NoticeKit($"Detach: {g.Name} saved (render + shadow proxy + collision follow in the build). Ctrl+Z undoes it.");
	}

	private void GeoRemove(bool instance)
	{
		if (_geoItem == null || _viewport == null || _sceneKey == null)
		{
			return;
		}
		MapItem it = _geoItem;
		GeoEditEntry g = new GeoEditEntry { Level = LevelOf(it), Asset = it.BaseName, Collision = (string?)_geoColl?.SelectedItem ?? "inside" };
		if (instance)
		{
			if (it.RecordOffset < 0)
			{
				NoticeKit("This object has no placement record: remove triangles instead.");
				return;
			}
			g.Kind = "instance";
			g.Record = "0x" + it.RecordOffset.ToString("x");
			g.Name = it.Name + " (instance)";
			g.Box = new[] { it.BoundsMin.X, it.BoundsMin.Y, it.BoundsMin.Z, it.BoundsMax.X, it.BoundsMax.Y, it.BoundsMax.Z };
		}
		else
		{
			if (_geoMesh == null || _geoSel.Count == 0)
			{
				return;
			}
			if (_viewport.MapItems.Count(i => ReferenceEquals(i.Meshes, it.Meshes) || (LevelOf(i) == g.Level && i.BaseName == it.BaseName && i.Meshes.Any(m => m.Name == _geoMesh.Name))) > 1)
			{
				NoticeKit("This mesh is a prototype shared by several placements: removing triangles would remove them from all. Use 'Remove whole instance'.");
				return;
			}
			bool repeated = it.Meshes.Count(m => m.Name == _geoMesh.Name) > 1;
			if (repeated && _geoMesh.FileOffset < 0)
			{
				NoticeKit("Two submeshes of this item have the same name and this package has no submesh offsets: use 'Remove whole instance'.");
				return;
			}
			g.Kind = "tris";
			g.Mesh = _geoMesh.Name;
			if (repeated)
			{
				g.SubOffset = "0x" + _geoMesh.FileOffset.ToString("x");      // the same name twice: the pipeline picks the submesh by its record offset
			}
			g.Tris = _geoSel.OrderBy(x => x).ToList();
			g.Box = GeoEditStore.WorldBox(_geoMesh, _geoSel, it.Transform, 0.03f);
			g.Name = $"{it.BaseName} part {_geoEdits.Count(e => e.Asset == it.BaseName) + 1}";
			var ct = _viewport.CollisionOf(g.Level);
			g.CollisionTriangles = ct.HasValue ? GeoEditStore.CollisionInside(ct.Value.Tris, ct.Value.Count, g.Box).Count : 0;
		}
		// removing the same thing again replaces its older entries (a restored copy would otherwise keep the record "restored" in the build)
		_geoEdits.RemoveAll(e => e.Kind == g.Kind && e.Level == g.Level && e.Id == g.Id);
		GeoClear();
		GeoRemoveCommand cmd = new GeoRemoveCommand(this, g, fresh: true, active: true, $"Remove {g.Name}");
		cmd.Apply();
		_document.Undo.Record(cmd);
		NoticeKit($"Removed: {g.Name}. Saved to {Path.GetFileName(GeoSpecPath() ?? "(not saved)")}; 'Save + apply' in the Map check runs the pipeline.");
	}

	/// <summary>Undoable geometry removal: fresh = the entry is added/removed from the list; otherwise the entry's Active flag is toggled (Restore / Remove again).</summary>
	private sealed class GeoRemoveCommand : IEditorCommand
	{
		private readonly MainWindow _w;
		private readonly GeoEditEntry _g;
		private readonly bool _fresh;
		private readonly bool _active;

		public string Description { get; }

		public GeoRemoveCommand(MainWindow w, GeoEditEntry g, bool fresh, bool active, string description)
		{
			_w = w; _g = g; _fresh = fresh; _active = active; Description = description;
		}

		public void Apply()
		{
			if (_fresh && !_w._geoEdits.Contains(_g))
			{
				_w._geoEdits.Add(_g);
			}
			_g.Active = _active;
			_w.ApplyOne(_g, _active);
			_w.SaveGeoEdits();
			_w.RefreshGeoList();
			_w.GeoLiveEditsChanged();
		}

		public void Revert()
		{
			if (_fresh)
			{
				_w.ApplyOne(_g, false);
				_w._geoEdits.Remove(_g);
			}
			else
			{
				_g.Active = !_active;
				_w.ApplyOne(_g, !_active);
			}
			_w.SaveGeoEdits();
			_w.RefreshGeoList();
			_w.GeoLiveEditsChanged();
		}
	}

	private void RefreshGeoList()
	{
		if (_geoList == null)
		{
			return;
		}
		_geoList.Children.Clear();
		if (_geoAuto.Count > 0)
		{
			_geoList.Children.Add(new TextBlock { Text = $"(auto) {_geoAuto.Count} snow edit(s) from snow_fill.py are shown in the viewport (read-only, applied after yours): " + string.Join(", ", _geoAuto.Select(a => a.Name)), TextWrapping = TextWrapping.Wrap, Foreground = new SolidColorBrush(Color.FromRgb(0x7F, 0xD8, 0x9A)), Margin = new Thickness(0, 0, 0, 6) });
		}
		foreach (GeoEditEntry g in _geoEdits.ToList())
		{
			DockPanel row = new DockPanel { Margin = new Thickness(0, 1, 0, 1) };
			Button b = new Button { Content = g.Active ? "Restore" : (g.Kind == "tris" || g.Kind == "instance" ? "Remove again" : "Apply again"), Padding = new Thickness(6, 0, 6, 0), Margin = new Thickness(6, 0, 0, 0) };
			GeoEditEntry gg = g;
			b.Click += (_, _) =>
			{
				GeoRemoveCommand cmd = new GeoRemoveCommand(this, gg, fresh: false, active: !gg.Active, gg.Active ? $"Restore {gg.Name}" : $"Remove again {gg.Name}");
				cmd.Apply();
				_document.Undo.Record(cmd);
			};
			DockPanel.SetDock(b, Dock.Right);
			row.Children.Add(b);
			Button del = new Button { Content = "Delete", ToolTip = "Remove this entry from the list and from the json for good (Ctrl+Z brings it back)", Padding = new Thickness(6, 0, 6, 0), Margin = new Thickness(6, 0, 0, 0) };
			del.Click += (_, _) =>
			{
				GeoDeleteCommand dc = new GeoDeleteCommand(this, gg);
				dc.Apply();
				_document.Undo.Record(dc);
			};
			DockPanel.SetDock(del, Dock.Right);
			row.Children.Add(del);
			row.Children.Add(new TextBlock { Text = $"{(g.Active ? "" : "[restored] ")}{g.Name}  ({g.Kind}{(g.Kind == "tris" || g.Kind == "detach" ? ", " + g.Tris.Count + " tris" : "")}{(g.Kind == "morph" ? ", " + g.Verts.Count + " verts, " + (g.Op == "flatten" ? "to Y " + g.Y.ToString("0.###", Inv) : g.Op == "displace" ? "stitch, " + (g.FieldT?.Length ?? 0) + " field tris, " + (g.SeamSegs?.Count ?? 0) + " seam segments" : g.Op == "snow" ? "snow Y " + g.Y.ToString("0.###", Inv) + " bank " + g.BankH.ToString("0.##", Inv) + "/" + g.BankW.ToString("0.##", Inv) + " rough " + g.Rough.ToString("0.###", Inv) : "move " + string.Join(" ", g.Delta.Select(d => d.ToString("0.###", Inv)))) : "")}{(g.Kind == "detach" ? ", move " + string.Join(" ", g.Translation.Select(d => d.ToString("0.###", Inv))) : "")}, collision {g.Collision}{(g.Kind == "tris" ? ", ~" + g.CollisionTriangles + " coll tris" : "")})", Foreground = new SolidColorBrush(Color.FromRgb(0xDD, 0xDD, 0xDD)), TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center });
			_geoList.Children.Add(row);
		}
		// the MP build's existing level edits of this map (tools/maps/sp_maps.json "edits": gates, barbed wire, barriers ...): already applied to the geometry Open Map loads
		try
		{
			string mf = _savePath == null ? "" : Path.Combine(Path.GetDirectoryName(_savePath) ?? "", "geometry", "_mp-edits.json");
			if (File.Exists(mf))
			{
				var rows = ((Newtonsoft.Json.Linq.JArray)Newtonsoft.Json.Linq.JObject.Parse(File.ReadAllText(mf))["edits"]!).Where(r => (string?)r["source"] != "geoedits (Scene Editor)").ToList();
				_geoList.Children.Add(new TextBlock { Text = $"Already removed / changed for MP and NOT drawn ({rows.Count}, applied by editor_geometry.py): the sources are listed; restore = remove them from the source", Foreground = new SolidColorBrush(Color.FromRgb(0xAA, 0xAA, 0xAA)), Margin = new Thickness(0, 8, 0, 2), TextWrapping = TextWrapping.Wrap });
				foreach (var r in rows)
				{
					_geoList.Children.Add(new TextBlock { Text = $"  [{(string?)r["action"]}] {(string?)r["name"]}  ({(string?)r["level"]}; {(string?)r["source"]})", Foreground = new SolidColorBrush(Color.FromRgb(0x90, 0x90, 0x90)), TextTrimming = TextTrimming.CharacterEllipsis });
				}
			}
			string? repo = FindApplyRepo();
			string sp = repo == null || File.Exists(mf) ? "" : Path.Combine(repo, "tools", "maps", "sp_maps.json");
			if (File.Exists(sp) && _sceneKey != null)
			{
				Newtonsoft.Json.Linq.JObject root = Newtonsoft.Json.Linq.JObject.Parse(File.ReadAllText(sp));
				Newtonsoft.Json.Linq.JToken? m = ((Newtonsoft.Json.Linq.JArray)root["maps"]!).FirstOrDefault(x => (string?)x["key"] == _sceneKey);
				var legacy = (m?["edits"] as Newtonsoft.Json.Linq.JArray)?.ToList() ?? new List<Newtonsoft.Json.Linq.JToken>();
				if (legacy.Count > 0)
				{
					_geoList.Children.Add(new TextBlock { Text = $"Already removed / changed for MP (sp_maps.json, {legacy.Count}; shown without them): edit that file to restore one", Foreground = new SolidColorBrush(Color.FromRgb(0xAA, 0xAA, 0xAA)), Margin = new Thickness(0, 8, 0, 2), TextWrapping = TextWrapping.Wrap });
					foreach (var e in legacy)
					{
						_geoList.Children.Add(new TextBlock { Text = $"  [{(string?)e["action"]}] {(string?)e["name"]}  ({(string?)e["level"]})", Foreground = new SolidColorBrush(Color.FromRgb(0x90, 0x90, 0x90)), TextTrimming = TextTrimming.CharacterEllipsis });
					}
				}
			}
		}
		catch (Exception ex)
		{
			Log.Warn("sp_maps.json edits: " + ex.Message);
		}
		AddSealPanelRows(_geoList);
		AddSpPanelRows(_geoList);
		if (_geoEdits.Count == 0)
		{
			_geoList.Children.Add(new TextBlock { Text = "(no geometry removals made in the editor for this map)", Foreground = new SolidColorBrush(Color.FromRgb(0x90, 0x90, 0x90)) });
		}
	}

	/// <summary>design-tools pass: the Geometry edit settings are a docked Tool Settings panel at the top right of the scene (was a free
	/// 540x820 window). Same controls and actions, short section titles (the explanations are tooltips), labelled X / Y / Z fields that scrub,
	/// sliders that show their value, "Collision follows mesh" with the old pickers under Advanced.</summary>
	private void BuildGeoWindow()
	{
		ToolPanel w = new ToolPanel(this, SceneView, "Geometry edit") { ForwardKey = e => Window_PreviewKeyDown(this, e) };
		w.Hint = "Click triangles (Shift adds, Ctrl toggles, double-click = connected, drag = box, L = lasso). W / E / R edit live. Right click = actions. Esc leaves.";
		w.Closed += (_, _) => { _geoMode = false; GeoClear(); GeoLiveHook(false); UpdateModeButtons(); };
		_geoStatus = ToolUi.Note();
		Button B(string t, string tip, Action a, bool primary = false) => ToolUi.Btn(t, tip, () => { a(); NoteModeAction(t, a); }, primary);
		// ---- select
		_geoLassoBox = new CheckBox { Content = "Lasso drag (L)", Margin = new Thickness(0, 2, 0, 6), ToolTip = "Drag in the scene: box (default) or lasso selects the triangles of the active submesh whose centre is inside; Shift adds, Ctrl toggles" };
		_geoLassoBox.Click += (_, _) => _geoLasso = _geoLassoBox.IsChecked == true;
		StackPanel selBody = new StackPanel();
		selBody.Children.Add(ToolUi.Flow(
			B("Grow", "Add the triangles that touch the selection (Ctrl +)", () => GeoOp("grow")),
			B("Shrink", "Drop the border triangles (Ctrl -)", () => GeoOp("shrink")),
			B("Same plane", "Grow over attached triangles with (nearly) the same normal (was: Coplanar)", () => GeoOp("coplanar")),
			B("Closed part", "Grow the selection to the whole connected part(s) (shared vertex indices): what Detach needs", () => GeoOp("closed")),
			B("Island", "Grow the selection to the whole triangle island(s) it touches", () => GeoOp("island")),
			B("Whole submesh", "Select every triangle of this submesh (= one material)", () => GeoOp("all")),
			B("Clear", "Clear the selection", GeoClear)));
		selBody.Children.Add(_geoLassoBox);
		// ---- collision that goes with the edits: one toggle, the old pickers under Advanced
		_geoColl = new ComboBox { ItemsSource = new[] { "inside", "centroid", "overlap", "none" }, SelectedIndex = 0, Width = 96, ToolTip = "Which collision goes with a removal / detach: triangles wholly inside the selection box / centroid inside / whole primitives touching it / none" };
		_geoColl.SelectionChanged += (_, _) => GeoStatus();
		_mvColl = new ComboBox { ItemsSource = new[] { "match", "box", "none" }, SelectedIndex = 0, Width = 96, ToolTip = "Collision when vertices move: match = the collision vertices on the same positions move too; box = every collision vertex inside the selection's box; none" };
		CheckBox follows = new CheckBox { Content = "Collision follows mesh", IsChecked = true, Margin = new Thickness(0, 0, 0, 4), ToolTip = "On: removed / moved / detached geometry takes its matching collision with it (inside + match). Off: render only (collision stays). Fine control under Advanced." };
		bool syncing = false;
		follows.Click += (_, _) =>
		{
			syncing = true;
			_geoColl.SelectedIndex = follows.IsChecked == true ? 0 : 3;
			_mvColl.SelectedIndex = follows.IsChecked == true ? 0 : 2;
			syncing = false;
			GeoStatus();
		};
		void Mixed()
		{
			if (!syncing)
			{
				follows.IsChecked = (_geoColl.SelectedIndex == 3 && _mvColl.SelectedIndex == 2) ? false : (_geoColl.SelectedIndex == 0 && _mvColl.SelectedIndex == 0) ? true : null;
			}
		}
		_geoColl.SelectionChanged += (_, _) => Mixed();
		_mvColl.SelectionChanged += (_, _) => Mixed();
		_mvBorder = new CheckBox { Content = "include border vertices", IsChecked = true, Margin = new Thickness(0, 0, 0, 4), ToolTip = "Off: only vertices no unselected triangle touches move" };
		_mvBorder.Click += (_, _) => GeoLiveSync();
		StackPanel adv = new StackPanel();
		adv.Children.Add(ToolUi.Row("removal", _geoColl, 70));
		adv.Children.Add(ToolUi.Row("vertex move", _mvColl, 70));
		adv.Children.Add(_mvBorder);
		StackPanel colBody = new StackPanel();
		colBody.Children.Add(follows);
		colBody.Children.Add(ToolUi.Section("Advanced", "inside / centroid / overlap / none for removals and detach; match / box / none for moved vertices", adv, false));
		// ---- remove
		StackPanel remBody = new StackPanel();
		remBody.Children.Add(ToolUi.Flow(
			B("Remove triangles", "Hide the selected triangles now; the pipeline degenerates them in the level pak and removes the matching collision (Del)", () => GeoRemove(false), true),
			B("Remove whole object", "Hide the placement (a whole prop) + its collision box", () => GeoRemove(true))));
		// ---- morph
		TextBox TB(string tip, string text = "") => new TextBox { Text = text, ToolTip = tip };
		_mvY = TB("World height the selected vertices are set to (the selection previews flat while you type)");
		_mvY.TextChanged += (_, _) => GeoFlattenPreview();
		_gxSoft = new System.Windows.Controls.Slider { Minimum = 0, Maximum = 5, Value = 0, ToolTip = "Soft selection: vertices this close to the selection follow the handle with a smooth falloff (0 = only the selection)" };
		_gxSoft.ValueChanged += (_, _) => GeoLiveSync();
		_mvDx = TB("move X (metres)", "0");
		_mvDy = TB("move Y (metres)", "0");
		_mvDz = TB("move Z (metres)", "0");
		foreach (TextBox t in new[] { _mvDx, _mvDy, _mvDz })
		{
			t.KeyDown += (_, ke) => { if (ke.Key == Key.Return) { GeoMorph(false); ke.Handled = true; } };
		}
		_mvY.KeyDown += (_, ke) => { if (ke.Key == Key.Return) { GeoMorph(true); ke.Handled = true; } };
		StackPanel mvBody = new StackPanel();
		mvBody.Children.Add(ToolUi.Note("Drag the handle in the scene (W move, E rotate, R scale): live, kept on release. Or type:"));
		mvBody.Children.Add(ToolUi.Flow(ToolUi.Field(_mvY, "Y"),
			B("Pick ground", "Then click the ground: its height goes into Y", () => { _geoPickY = true; NoticeKit("Click the ground (collision first, else render geometry) to take its height."); }),
			B("Flatten to Y", "Set the Y of every vertex of the selected triangles (Enter in Y); render, shadow proxies and collision follow in the build", () => GeoMorph(true), true)));
		mvBody.Children.Add(ToolUi.Flow(ToolUi.Axis(_mvDx, "X", ToolUi.AxisX), ToolUi.Axis(_mvDy, "Y", ToolUi.AxisY), ToolUi.Axis(_mvDz, "Z", ToolUi.AxisZ)));
		mvBody.Children.Add(ToolUi.Flow(B("Move vertices", "Translate every vertex of the selected triangles by X Y Z (world metres, Enter in a field)", () => GeoMorph(false))));
		mvBody.Children.Add(ToolUi.SliderRow("soft falloff", _gxSoft, "0.0", "m"));
		// ---- snow
		System.Windows.Controls.Slider SL(double min, double max, double val, string tip) => new System.Windows.Controls.Slider { Minimum = min, Maximum = max, Value = val, ToolTip = tip };
		_snBankH = SL(0, 0.6, SnowShape.DefaultBankH, "Height of the drift against a wall / prop / car (metres). Measured on the authored Jackson snow: about 0.22 m on average");
		_snBankW = SL(0.3, 4, SnowShape.DefaultBankW, "How far from the obstacle the drift reaches (metres). Measured: about 1.4 m, steepest at the wall");
		_snRough = SL(0, 0.3, SnowShape.DefaultRough, "Amplitude of the low-frequency unevenness between obstacles (metres, 2-4 m wavelength)");
		_snPreview = new CheckBox { Content = "live preview", IsChecked = true, Margin = new Thickness(0, 0, 8, 4), VerticalAlignment = VerticalAlignment.Center, ToolTip = "Draw the snow shape on the current selection while you move the sliders (nothing is saved until 'Snow selection')" };
		_snInfo = ToolUi.Note();
		_snBankH.ValueChanged += (_, _) => SnowPreviewUpdate();
		_snBankW.ValueChanged += (_, _) => SnowPreviewUpdate();
		_snRough.ValueChanged += (_, _) => SnowPreviewUpdate();
		_snPreview.Click += (_, _) => SnowPreviewUpdate();
		StackPanel snBody = new StackPanel();
		snBody.Children.Add(ToolUi.SliderRow("bank height", _snBankH, "0.00", "m"));
		snBody.Children.Add(ToolUi.SliderRow("bank width", _snBankW, "0.0", "m"));
		snBody.Children.Add(ToolUi.SliderRow("roughness", _snRough, "0.00", "m"));
		snBody.Children.Add(ToolUi.Flow(_snPreview, B("Snow selection", "Like Flatten to Y (Y above = the base level), but higher against walls / props / cars (from the level's collision), lower and gently uneven in between, blended into the untouched snow at the edge", GeoSnow, true)));
		snBody.Children.Add(_snInfo);
		SnowPreviewUpdate();
		// ---- snow stitch
		_stGapH = SL(0.2, 3, 1.5, "Largest horizontal gap (metres) between the two open edges that is still closed");
		_stGapV = SL(0.1, 1.5, 0.5, "Largest height difference (metres) between the two open edges that is still closed");
		_stRing = SL(0.5, 5, 2.0, "Distance (metres) over which the neighbouring vertices follow the moved edge (smooth falloff, no cliff)");
		_stMove = SL(0.2, 2, 1.0, "Largest move of one vertex (metres). A wider gap is refused instead of stretching triangles: extend the snow with the snow tool first");
		_stPreviewChk = new CheckBox { Content = "live preview", IsChecked = true, Margin = new Thickness(0, 0, 8, 4), VerticalAlignment = VerticalAlignment.Center, ToolTip = "Draw the stitched meshes (nothing is saved until 'Stitch')" };
		_stInfo = ToolUi.Note("A: -   B: -   Click 'Pick A then B' and click the two snow meshes.");
		_stGapH.ValueChanged += (_, _) => StitchPreviewUpdate();
		_stGapV.ValueChanged += (_, _) => StitchPreviewUpdate();
		_stRing.ValueChanged += (_, _) => StitchPreviewUpdate();
		_stMove.ValueChanged += (_, _) => StitchPreviewUpdate();
		_stPreviewChk.Click += (_, _) => StitchPreviewUpdate();
		StackPanel stBody = new StackPanel();
		stBody.Children.Add(_stInfo);
		stBody.Children.Add(ToolUi.Flow(
			B("Pick A then B", "Then click snow mesh A and snow mesh B in the viewport", () => { _stArmed = true; _stA = null; _stB = null; NoticeKit("Stitch: click snow mesh A, then snow mesh B."); }),
			B("Selection = A", "The mesh under the current selection becomes snow A", () => StitchPick(true)),
			B("Selection = B", "The mesh under the current selection becomes snow B", () => StitchPick(false))));
		stBody.Children.Add(ToolUi.SliderRow("max gap", _stGapH, "0.0", "m"));
		stBody.Children.Add(ToolUi.SliderRow("max height", _stGapV, "0.0", "m"));
		stBody.Children.Add(ToolUi.SliderRow("blend", _stRing, "0.0", "m"));
		stBody.Children.Add(ToolUi.SliderRow("max move", _stMove, "0.0", "m"));
		stBody.Children.Add(ToolUi.Flow(_stPreviewChk, B("Stitch", "Move the open edges of A and B to meet halfway (blended into the neighbouring vertices); render + shadow proxies + collision follow in the build. Two entries '... stitch N' (one per mesh), undoable", GeoStitch, true)));
		// ---- detach
		_dtX = TB("move X (metres)");
		_dtY = TB("move Y (metres)");
		_dtZ = TB("move Z (metres)");
		_dtRx = TB("rotation X (degrees)");
		_dtRy = TB("rotation Y (degrees)");
		_dtRz = TB("rotation Z (degrees)");
		foreach (TextBox t in new[] { _dtX, _dtY, _dtZ, _dtRx, _dtRy, _dtRz })
		{
			t.KeyDown += (_, ke) => { if (ke.Key == Key.Return && !_dtSync) { GeoDetachApplyTyped(); ke.Handled = true; } };
		}
		_dtInfo = ToolUi.Note("Select triangles (or Closed part), then Detach. The Collision setting picks the Havok triangles that move with it. Enter commits.");
		StackPanel dtBody = new StackPanel();
		dtBody.Children.Add(_dtInfo);
		dtBody.Children.Add(ToolUi.Flow(
			B("Detach", "Make the selection a movable piece (gizmo W / E)", GeoDetachBegin, true),
			B("Commit", "Save the piece at its new pose (Enter, undoable)", GeoDetachCommit),
			B("Cancel", "Put the geometry back (Esc)", GeoDetachCancel)));
		dtBody.Children.Add(ToolUi.Flow(ToolUi.Axis(_dtX, "X", ToolUi.AxisX), ToolUi.Axis(_dtY, "Y", ToolUi.AxisY), ToolUi.Axis(_dtZ, "Z", ToolUi.AxisZ)));
		dtBody.Children.Add(ToolUi.Flow(ToolUi.Axis(_dtRx, "X", ToolUi.AxisX, "°", 1), ToolUi.Axis(_dtRy, "Y", ToolUi.AxisY, "°", 1), ToolUi.Axis(_dtRz, "Z", ToolUi.AxisZ, "°", 1)));
		dtBody.Children.Add(ToolUi.Flow(B("Apply typed values", "Move the piece to the typed move / rotation (Enter in a field)", GeoDetachApplyTyped)));
		// ---- removed list
		_geoList = new StackPanel();
		StackPanel top = new StackPanel();
		top.Children.Add(_geoStatus);
		top.Children.Add(ToolUi.Section("Select", "Click a triangle; Shift + click adds, Ctrl + click toggles; double-click = the whole connected surface; drag = box (or lasso)", selBody));
		top.Children.Add(ToolUi.Section("Collision", "What happens to the level collision under the edited geometry", colBody));
		top.Children.Add(ToolUi.Section("Remove", "Removals are reversible: Restore in the list at the bottom", remBody));
		top.Children.Add(ToolUi.Section("Move vertices", "Morph: click triangles, then drag the handle in the scene (W move, E rotate, R scale): live, kept on release, Ctrl+Z undoes. Or type values (a door half buried in a snow pile: select the pile, Pick ground, Flatten)", mvBody));
		top.Children.Add(ToolUi.Section("Detach", "Separate the selection into a piece and move / rotate it", dtBody, false));
		top.Children.Add(ToolUi.Section("Snow", "Varied snow instead of a flat plane: select the snow, Pick ground in the open area, then Snow selection", snBody, false));
		top.Children.Add(ToolUi.Section("Snow stitch", "Connect two snow meshes across a gap", stBody, false));
		top.Children.Add(ToolUi.Section("Removed geometry", "Removed geometry of this map: Restore = back in the viewport and out of the spec", _geoList));
		w.Body = top;
		_geoWin = w;
		GeoStatus();
	}
}
