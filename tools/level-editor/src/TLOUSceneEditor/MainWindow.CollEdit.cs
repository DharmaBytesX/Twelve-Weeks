using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using TLOUSceneEditor.Core;
using TLOUSceneEditor.Editing;
using TLOUSceneEditor.UI;
using TLOUSceneEditor.Unity;
using TLOUSceneEditor.Viewport;
using Point = System.Windows.Point;

namespace TLOUSceneEditor;

/// <summary>Collision edit mode : the level's Havok collision as selectable vertices / triangles near the camera. Select (click, box, Shift adds,
/// Ctrl toggles; Ctrl / Shift + click adds or removes a face, double-click = connected surface), move with the W gizmo (snap + axis handles) or typed offsets, flatten to a height / best-fit plane, delete triangles, add a box / quad.
/// Everything is undoable and saved to tools/maps/data/&lt;key&gt;-colledits.json (tools/maps/coll_edit.py applies it to the -phys.pak; 'Save + apply' in the Map check
/// runs the pipeline). Vertices are identified by WORLD POSITION (welded at 1 mm), never by index.</summary>
public partial class MainWindow
{
	private sealed class ColLevel
	{
		public int Idx;
		public string Level = "";
		public Vector3[] Pos = Array.Empty<Vector3>();                    // welded vertices (original positions)
		public int[] Tri = Array.Empty<int>();                            // 3 vertex ids per triangle
		public Dictionary<(int, int), List<int>> Cells = new Dictionary<(int, int), List<int>>();
		public Dictionary<(int, int, int), int> Weld = new Dictionary<(int, int, int), int>();
		public Dictionary<int, Vector3> Moved = new Dictionary<int, Vector3>();
		public HashSet<int> Deleted = new HashSet<int>();
		public HashSet<int> GpuDel = new HashSet<int>();                  // what the GPU chunks currently reflect
		public Dictionary<int, Vector3> GpuMoved = new Dictionary<int, Vector3>();
		public int[]? VtStart, VtTris;                                    // vertex -> triangles (CSR), built on first need
		public void EnsureAdj()
		{
			if (VtStart != null)
			{
				return;
			}
			int[] st = new int[Pos.Length + 1];
			for (int i = 0; i < Tri.Length; i++)
			{
				st[Tri[i] + 1]++;
			}
			for (int i = 0; i < Pos.Length; i++)
			{
				st[i + 1] += st[i];
			}
			int[] fill = (int[])st.Clone();
			int[] tt = new int[Tri.Length];
			for (int i = 0; i < Tri.Length; i++)
			{
				tt[fill[Tri[i]]++] = i / 3;
			}
			VtTris = tt;
			VtStart = st;
		}
		public Vector3 Cur(int v) => Moved.TryGetValue(v, out Vector3 p) ? p : Pos[v];
	}

	private const float ColCell = 16f;
	private const int ColMaxTris = 22000;
	private bool _colMode;
	private Window? _colWin;
	private TextBlock? _colStatus;
	private StackPanel? _colList;
	private ComboBox? _colPick;
	private TextBox? _colRadiusBox, _colDx, _colDy, _colDz, _colSetY, _colBw, _colBh, _colBd, _colByaw;
	private readonly List<ColLevel> _colLevels = new List<ColLevel>();
	private readonly List<ColEditEntry> _colShapes = new List<ColEditEntry>();      // delete / box / quad entries of the loaded levels
	private readonly List<ColEditEntry> _colForeign = new List<ColEditEntry>();     // entries of levels that are not in this scene (kept as they are)
	private readonly HashSet<long> _colSel = new HashSet<long>();
	private readonly List<(ColLevel L, int T)> _colVis = new List<(ColLevel, int)>();
	private readonly Dictionary<long, Point> _colProj = new Dictionary<long, Point>();
	private readonly List<(ColLevel L, int V, Point P)> _colProjList = new List<(ColLevel, int, Point)>();
	private Vector3 _colVisCam = new Vector3(float.NaN);
	private float _colVisRadius;
	private bool _colVisDirty = true;
	private int _colLoading;
	private bool _colTrack;
	private Point _colDown;
	private bool _colMoving;                        // the move / rotate / scale handle exists
	private bool _colXfOn, _colDragging, _colPressHadDrag;
	private Vector3 _colPivot, _colXPos, _colXScl = Vector3.One;
	private Quaternion _colXRot = Quaternion.Identity;
	private int _colXfVer;
	private (ColLevel L, int T)? _colHover;
	private long _colHoverTick;

	/// <summary>The live gizmo transform applied to a selected vertex (position + rotation * scale about the selection pivot).</summary>
	private Vector3 ColXform(Vector3 p) => _colXPos + Vector3.Transform(_colXScl * (p - _colPivot), _colXRot);

	private static long ColKey(ColLevel l, int v) => ((long)l.Idx << 32) | (uint)v;

	private string? ColSpecPath()
	{
		string? repo = FindApplyRepo();
		return repo == null || _sceneKey == null ? null : Path.Combine(repo, "tools", "maps", "data", _sceneKey + "-colledits.json");
	}

	private float ColRadius()
	{
		return float.TryParse(_colRadiusBox?.Text, System.Globalization.NumberStyles.Float, Inv, out float r) ? Math.Clamp(r, 3f, 150f) : 30f;
	}

	private static (int, int, int) WeldKey(Vector3 p) => ((int)MathF.Round(p.X * 1000f), (int)MathF.Round(p.Y * 1000f), (int)MathF.Round(p.Z * 1000f));

	// ------------------------------------------------------------------ mode on / off + loading

	private void SetColMode(bool on)
	{
		if (on == _colMode)
		{
			return;
		}
		if (on && _pxMode)
		{
			_pxWin?.Close();
		}
		Dispatcher.BeginInvoke((Action)UpdateModeButtons);
		if (on)
		{
			if (_viewport == null)
			{
				return;
			}
			if (_geoMode)
			{
				_geoWin?.Close();
			}
			_colMode = true;
			LxEndProxy();
			_viewport.SetColEditActive(true);
			if (_colGpuTimer == null)
			{
				_colGpuTimer = new System.Windows.Threading.DispatcherTimer(TimeSpan.FromMilliseconds(30), System.Windows.Threading.DispatcherPriority.Background, (_, _) => ColGpuPump(), Dispatcher);
			}
			_colGpuTimer.Start();
			if (_colWin == null || !_colWin.IsLoaded)
			{
				BuildColWindow();
			}
			_colWin!.Show();
			AttachMapKit();
			if (_kit != null)
			{
				_kit.Extra = ColDraw;
			}
			_viewport.ProxyChanged += OnColProxyChanged;
			_viewport.ProxyDragStarted += OnColProxyDragStart;
			_viewport.ProxyDragEnded += OnColProxyDragEnd;
			ColLoadLevels();
			NoticeKit("Collision edit: click a triangle to select it (Ctrl or Shift + click adds / removes more faces, double-click = the whole connected surface, drag = box). W / E / R move, rotate, scale it live; Ctrl+Z undoes; Del deletes; Esc = back.");
		}
		else
		{
			_colMode = false;
			Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Background, (Action)LxSync);
			_colGpuTimer?.Stop();
			_colGpuQueue.Clear();
			_colGpuSet.Clear();
			_colEditedBuilt.Clear();
			_colSelSig = 0;
			_viewport?.SetColEditActive(false);
			ColCancelMove();
			if (_viewport != null)
			{
				_viewport.ProxyChanged -= OnColProxyChanged;
				_viewport.ProxyDragStarted -= OnColProxyDragStart;
				_viewport.ProxyDragEnded -= OnColProxyDragEnd;
				_viewport.EndProxy();
			}
			_colMoving = false;
			_colHover = null;
			if (_kit != null)
			{
				_kit.Extra = null;
			}
			_colSel.Clear();
			_colVis.Clear();
			_colLevels.Clear();       // the next entry reloads (the pipeline output may have changed in between)
			_colShapes.Clear();
			_colForeign.Clear();
			_overlay?.Surface.Invalidate();
			ColRefreshRegularView();        // the regular Collision view shows what was just edited
		}
	}

	private void ColLoadLevels()
	{
		if (_viewport == null)
		{
			return;
		}
		_colLevels.Clear();
		_colShapes.Clear();
		_colForeign.Clear();
		_colSel.Clear();
		List<(string Stem, string? Full)> srcs = CollisionLevelStems();
		if (srcs.Count == 0)
		{
			ColStatus("No level geometry is loaded: open a map first.");
			return;
		}
		_colLoading = srcs.Count;
		ColStatus("Loading the level collision (once per level it is converted by phys_dump.py)...");
		foreach (var (stem, full) in srcs)
		{
			CollisionCache.LoadBaseAsync(stem, full).ContinueWith(t =>
			{
				ColLevel? built = null;
				if (t.IsCompletedSuccessfully && t.Result.HasValue)
				{
					try
					{
						built = BuildColLevel(stem, t.Result.Value.Tris, t.Result.Value.Count);
					}
					catch (Exception ex)
					{
						Log.Warn("Collision edit: indexing " + stem + " failed: " + ex.Message);
					}
				}
				Dispatcher.BeginInvoke((Action)delegate
				{
					if (!_colMode)
					{
						return;
					}
					if (built != null)
					{
						built.Idx = _colLevels.Count;
						_colLevels.Add(built);
					}
					if (--_colLoading == 0)
					{
						ColLoadSpec();
						ColLoadAuto();
						ColGpuInitAll();
						_colVisDirty = true;
						ColStatus();
						RefreshColList();
						_overlay?.Surface.Invalidate();
					}
				});
			});
		}
	}

	private static ColLevel BuildColLevel(string level, float[] tris, int count)
	{
		ColLevel L = new ColLevel { Level = level };
		List<Vector3> pos = new List<Vector3>(count * 2);
		int[] tv = new int[count * 3];
		for (int i = 0; i < count; i++)
		{
			for (int k = 0; k < 3; k++)
			{
				Vector3 p = new Vector3(tris[9 * i + 3 * k], tris[9 * i + 3 * k + 1], tris[9 * i + 3 * k + 2]);
				var key = WeldKey(p);
				if (!L.Weld.TryGetValue(key, out int id))
				{
					id = pos.Count;
					pos.Add(p);
					L.Weld[key] = id;
				}
				tv[3 * i + k] = id;
			}
		}
		L.Pos = pos.ToArray();
		L.Tri = tv;
		for (int i = 0; i < count; i++)
		{
			int a = tv[3 * i], b = tv[3 * i + 1], c = tv[3 * i + 2];
			if (a == b || b == c || a == c)
			{
				continue;
			}
			Vector3 ctr = (L.Pos[a] + L.Pos[b] + L.Pos[c]) / 3f;
			var cell = ((int)MathF.Floor(ctr.X / ColCell), (int)MathF.Floor(ctr.Z / ColCell));
			if (!L.Cells.TryGetValue(cell, out List<int>? list))
			{
				L.Cells[cell] = list = new List<int>();
			}
			list.Add(i);
		}
		return L;
	}

	private int ColFindTri(ColLevel L, float[] t9)
	{
		int[] id = new int[3];
		Vector3 ctr = Vector3.Zero;
		for (int k = 0; k < 3; k++)
		{
			Vector3 p = new Vector3(t9[3 * k], t9[3 * k + 1], t9[3 * k + 2]);
			if (!L.Weld.TryGetValue(WeldKey(p), out id[k]))
			{
				return -1;
			}
			ctr += p / 3f;
		}
		int cx = (int)MathF.Floor(ctr.X / ColCell), cz = (int)MathF.Floor(ctr.Z / ColCell);
		for (int dx = -1; dx <= 1; dx++)
		{
			for (int dz = -1; dz <= 1; dz++)
			{
				if (L.Cells.TryGetValue((cx + dx, cz + dz), out List<int>? list))
				{
					foreach (int t in list)
					{
						int a = L.Tri[3 * t], b = L.Tri[3 * t + 1], c = L.Tri[3 * t + 2];
						if ((a == id[0] || a == id[1] || a == id[2]) && (b == id[0] || b == id[1] || b == id[2]) && (c == id[0] || c == id[1] || c == id[2]))
						{
							return t;
						}
					}
				}
			}
		}
		return -1;
	}

	private readonly List<ColEditEntry> _colAutoGround = new List<ColEditEntry>();
	private string _colAutoNote = "";

	/// <summary>The build also applies data/&lt;key&gt;-colledits-auto.json (tools/maps/hall_floor.py) after the user's edits: kind 'clear' deletes triangles, 'ground' adds a
	/// triangle soup. Shown here READ-ONLY (never saved, never selectable) so the view matches the game; the ground tris are tinted differently.</summary>
	private void ColLoadAuto()
	{
		_colAutoGround.Clear();
		_colAutoNote = "";
		string? sp = ColSpecPath();
		if (sp == null)
		{
			return;
		}
		string p = sp.Replace("-colledits.json", "-colledits-auto.resolved.json");
		if (!File.Exists(p))
		{
			return;
		}
		int cleared = 0, ground = 0;
		try
		{
			foreach (ColEditEntry e in ColEditStore.Load(p))
			{
				if (e.Kind == "clear")
				{
					ColLevel? L = _colLevels.FirstOrDefault(l => string.Equals(l.Level, e.Level, StringComparison.OrdinalIgnoreCase));
					if (L == null)
					{
						continue;
					}
					foreach (float[] t in e.Tris)
					{
						int ti = ColFindTri(L, t);
						if (ti >= 0 && L.Deleted.Add(ti))
						{
							cleared++;
						}
					}
				}
				else if (e.Kind == "ground")
				{
					_colAutoGround.Add(e);
					ground += e.Tris.Count;
				}
			}
		}
		catch (Exception ex)
		{
			Log.Warn("Collision edit: reading the auto edits failed: " + ex.Message);
			return;
		}
		_colAutoNote = $" (auto) {Path.GetFileName(p)}: {cleared} triangles cleared, {ground} ground triangles added (read-only, green).";
		NoticeKit("Collision view includes the build's auto edits." + _colAutoNote);
	}

	private void ColGpuBuildAuto()
	{
		if (_viewport == null)
		{
			return;
		}
		float[] buf = new float[9 * 256];
		int n = 0;
		foreach (ColEditEntry e in _colAutoGround)
		{
			foreach (float[] t in e.Tris)
			{
				if ((n + 1) * 9 > buf.Length)
				{
					Array.Resize(ref buf, buf.Length * 2);
				}
				Array.Copy(t, 0, buf, 9 * n, 9);
				n++;
			}
		}
		_viewport.ColEditSetChunk("auto", buf, n, 0x6FE08A, 0.02f);
	}

	/// <summary>Reads data/&lt;key&gt;-colledits.json into the loaded levels.</summary>
	private void ColLoadSpec()
	{
		string? p = ColSpecPath();
		if (p == null || !File.Exists(p))
		{
			return;
		}
		int lost = 0;
		foreach (ColEditEntry e in ColEditStore.Load(p))
		{
			ColLevel? L = _colLevels.FirstOrDefault(l => string.Equals(l.Level, e.Level, StringComparison.OrdinalIgnoreCase));
			if (L == null)
			{
				_colForeign.Add(e);
				continue;
			}
			if (e.Kind == "verts")
			{
				for (int i = 0; i < e.From.Count; i++)
				{
					if (L.Weld.TryGetValue(WeldKey(new Vector3(e.From[i][0], e.From[i][1], e.From[i][2])), out int v))
					{
						L.Moved[v] = new Vector3(e.To[i][0], e.To[i][1], e.To[i][2]);
					}
					else
					{
						lost++;
					}
				}
			}
			else
			{
				if (e.Kind == "delete")
				{
					foreach (float[] t in e.Tris)
					{
						int ti = ColFindTri(L, t);
						if (ti >= 0)
						{
							L.Deleted.Add(ti);
						}
						else
						{
							lost++;
						}
					}
				}
				_colShapes.Add(e);
			}
		}
		if (lost > 0)
		{
			NoticeKit($"{lost} saved collision edit position(s) were not found in the level collision any more (the geometry edits changed it?): they stay in the file but show nowhere.");
		}
	}

	private void ColSave()
	{
		string? p = ColSpecPath();
		if (p == null || _sceneKey == null)
		{
			NoticeKit("Collision edits NOT saved: no repo with tools/maps found (marker-art.json 'repo') or no map is open.");
			return;
		}
		List<ColEditEntry> all = new List<ColEditEntry>();
		foreach (ColLevel L in _colLevels)
		{
			if (L.Moved.Count == 0)
			{
				continue;
			}
			ColEditEntry e = new ColEditEntry { Name = $"{L.Level}: {L.Moved.Count} moved collision vertices", Level = L.Level, Kind = "verts" };
			foreach (var kv in L.Moved.OrderBy(k => k.Key))
			{
				Vector3 o = L.Pos[kv.Key];
				e.From.Add(new[] { o.X, o.Y, o.Z });
				e.To.Add(new[] { kv.Value.X, kv.Value.Y, kv.Value.Z });
			}
			all.Add(e);
		}
		all.AddRange(_colShapes);
		all.AddRange(_colForeign);
		if (all.Count == 0 && !File.Exists(p))
		{
			return;
		}
		ColEditStore.Save(p, _sceneKey, all);
	}

	// ------------------------------------------------------------------ what is near the camera, projected

	private Vector3 ColPos(ColLevel L, int v)
	{
		Vector3 p = L.Cur(v);
		return _colXfOn && _colSel.Contains(ColKey(L, v)) ? ColXform(p) : p;
	}

	private void ColRefreshVis()
	{
		if (_viewport == null)
		{
			return;
		}
		var c = _viewport.Camera.Position;
		Vector3 cam = new Vector3(c.X, c.Y, c.Z);
		float r = ColRadius();
		if (!_colVisDirty && r == _colVisRadius && !float.IsNaN(_colVisCam.X) && (cam - _colVisCam).Length() < 1.5f)
		{
			return;
		}
		_colVisDirty = false;
		_colVisCam = cam;
		_colVisRadius = r;
		_colVis.Clear();
		List<(float D, ColLevel L, int T)> cand = new List<(float, ColLevel, int)>();
		int cr = (int)MathF.Ceiling(r / ColCell) + 1;
		int cx = (int)MathF.Floor(cam.X / ColCell), cz = (int)MathF.Floor(cam.Z / ColCell);
		foreach (ColLevel L in _colLevels)
		{
			for (int dx = -cr; dx <= cr; dx++)
			{
				for (int dz = -cr; dz <= cr; dz++)
				{
					if (!L.Cells.TryGetValue((cx + dx, cz + dz), out List<int>? list))
					{
						continue;
					}
					foreach (int t in list)
					{
						if (L.Deleted.Contains(t))
						{
							continue;
						}
						Vector3 ctr = (L.Pos[L.Tri[3 * t]] + L.Pos[L.Tri[3 * t + 1]] + L.Pos[L.Tri[3 * t + 2]]) / 3f;
						float d = (ctr - cam).Length();
						if (d <= r)
						{
							cand.Add((d, L, t));
						}
					}
				}
			}
		}
		if (cand.Count > ColMaxTris)
		{
			float[] keys = new float[cand.Count];
			(float D, ColLevel L, int T)[] arr = cand.ToArray();
			for (int i = 0; i < arr.Length; i++)
			{
				keys[i] = arr[i].D;
			}
			Array.Sort(keys, arr);
			for (int i = 0; i < ColMaxTris; i++)
			{
				_colVis.Add((arr[i].L, arr[i].T));
			}
		}
		else
		{
			foreach (var x in cand)
			{
				_colVis.Add((x.L, x.T));
			}
		}
	}

	// ------------------------------------------------------------------ GPU chunks (same band meshes + colour as the regular Collision toggle)

	private const int ColChunkCells = 4;                                  // 4 x 4 cells (64 m) per chunk
	private const int ColNormalRgb = 0x36C8E0, ColEditedRgb = 0xFF40E0, ColSelRgb = 0xFFE23A;
	private System.Windows.Threading.DispatcherTimer? _colGpuTimer;
	private readonly Queue<(int Lvl, int Cx, int Cz)> _colGpuQueue = new Queue<(int, int, int)>();
	private readonly HashSet<(int, int, int)> _colGpuSet = new HashSet<(int, int, int)>();
	private readonly HashSet<int> _colEditedBuilt = new HashSet<int>();
	private long _colSelSig;
	private int _colSelMeshVer = -1;
	private readonly List<(ColLevel L, int T)> _colSelTris = new List<(ColLevel, int)>();
	private readonly HashSet<(int, int)> _colSelTriSet = new HashSet<(int, int)>();

	private static string ColChunkKey(int lvl, int cx, int cz) => "c" + lvl + "/" + cx + "/" + cz;

	private void ColGpuEnqueue(int lvl, int cx, int cz)
	{
		if (_colGpuSet.Add((lvl, cx, cz)))
		{
			_colGpuQueue.Enqueue((lvl, cx, cz));
		}
	}

	private (int, int) ColChunkOf(ColLevel L, int t)
	{
		Vector3 ctr = (L.Pos[L.Tri[3 * t]] + L.Pos[L.Tri[3 * t + 1]] + L.Pos[L.Tri[3 * t + 2]]) / 3f;
		return (((int)MathF.Floor(ctr.X / ColCell)) >> 2, ((int)MathF.Floor(ctr.Z / ColCell)) >> 2);
	}

	private void ColGpuInitAll()
	{
		_colGpuQueue.Clear();
		_colGpuSet.Clear();
		_colEditedBuilt.Clear();
		_colSelSig = -1;
		ColGpuBuildAuto();
		foreach (ColLevel L in _colLevels)
		{
			L.GpuDel = new HashSet<int>();
			L.GpuMoved = new Dictionary<int, Vector3>();
			foreach ((int cx, int cz) in L.Cells.Keys.Select(k => (k.Item1 >> 2, k.Item2 >> 2)).Distinct())
			{
				ColGpuEnqueue(L.Idx, cx, cz);
			}
		}
		ColGpuSync();
	}

	private bool ColTriEdited(ColLevel L, int t) => L.Moved.Count > 0 && (L.Moved.ContainsKey(L.Tri[3 * t]) || L.Moved.ContainsKey(L.Tri[3 * t + 1]) || L.Moved.ContainsKey(L.Tri[3 * t + 2]));

	private void ColAddTri(ColLevel L, int t, ref float[] buf, ref int n, Vector3 delta, bool useSelDelta)
	{
		if ((n + 1) * 9 > buf.Length)
		{
			Array.Resize(ref buf, Math.Max(buf.Length * 2, 9 * 256));
		}
		for (int k = 0; k < 3; k++)
		{
			int v = L.Tri[3 * t + k];
			Vector3 p = L.Cur(v);
			if (useSelDelta && _colXfOn && _colSel.Contains(ColKey(L, v)))
			{
				p = ColXform(p);
			}
			buf[9 * n + 3 * k] = p.X;
			buf[9 * n + 3 * k + 1] = p.Y;
			buf[9 * n + 3 * k + 2] = p.Z;
		}
		n++;
	}

	private void ColGpuBuildChunk(int lvl, int cx, int cz)
	{
		if (_viewport == null || lvl >= _colLevels.Count)
		{
			return;
		}
		ColLevel L = _colLevels[lvl];
		float[] buf = new float[9 * 1024];
		int n = 0;
		for (int ix = 0; ix < ColChunkCells; ix++)
		{
			for (int iz = 0; iz < ColChunkCells; iz++)
			{
				if (!L.Cells.TryGetValue((cx * ColChunkCells + ix, cz * ColChunkCells + iz), out List<int>? list))
				{
					continue;
				}
				foreach (int t in list)
				{
					if (!L.Deleted.Contains(t) && !ColTriEdited(L, t) && !(_colSelTriSet.Count > 0 && _colSelTriSet.Contains((lvl, t))))
					{
						ColAddTri(L, t, ref buf, ref n, Vector3.Zero, false);
					}
				}
			}
		}
		_viewport.ColEditSetChunk(ColChunkKey(lvl, cx, cz), buf, n, ColNormalRgb);
	}

	/// <summary>Builds queued chunks for ~12 ms per tick (the initial build of a big level spreads over many ticks).</summary>
	private void ColGpuPump()
	{
		if (!_colMode || _viewport == null)
		{
			return;
		}
		System.Diagnostics.Stopwatch sw = System.Diagnostics.Stopwatch.StartNew();
		while (_colGpuQueue.Count > 0 && sw.ElapsedMilliseconds < 12)
		{
			var c = _colGpuQueue.Dequeue();
			_colGpuSet.Remove(c);
			try
			{
				ColGpuBuildChunk(c.Lvl, c.Cx, c.Cz);
			}
			catch (Exception ex)
			{
				Log.Warn("Collision edit: chunk build failed: " + ex.Message);
			}
		}
	}

	/// <summary>After any edit: finds what changed since the GPU meshes were built (deleted triangles, moved vertices) and requeues only those chunks.</summary>
	private void ColGpuSync()
	{
		if (!_colMode || _viewport == null)
		{
			return;
		}
		foreach (ColLevel L in _colLevels)
		{
			List<int> dirtyTris = new List<int>();
			foreach (int t in L.Deleted)
			{
				if (!L.GpuDel.Contains(t))
				{
					dirtyTris.Add(t);
				}
			}
			foreach (int t in L.GpuDel)
			{
				if (!L.Deleted.Contains(t))
				{
					dirtyTris.Add(t);
				}
			}
			List<int> vs = new List<int>();
			foreach (var kv in L.Moved)
			{
				if (!L.GpuMoved.TryGetValue(kv.Key, out Vector3 old) || old != kv.Value)
				{
					vs.Add(kv.Key);
				}
			}
			foreach (int v in L.GpuMoved.Keys)
			{
				if (!L.Moved.ContainsKey(v))
				{
					vs.Add(v);
				}
			}
			bool rebuildEdited = vs.Count > 0 || dirtyTris.Count > 0 || (L.Moved.Count > 0 && !_colEditedBuilt.Contains(L.Idx));
			if (vs.Count > 0)
			{
				L.EnsureAdj();
				foreach (int v in vs)
				{
					for (int i = L.VtStart![v]; i < L.VtStart[v + 1]; i++)
					{
						dirtyTris.Add(L.VtTris![i]);
					}
				}
			}
			if (dirtyTris.Count > 0)
			{
				foreach (int t in dirtyTris)
				{
					var (cx, cz) = ColChunkOf(L, t);
					ColGpuEnqueue(L.Idx, cx, cz);
				}
				L.GpuDel = new HashSet<int>(L.Deleted);
				L.GpuMoved = new Dictionary<int, Vector3>(L.Moved);
			}
			if (rebuildEdited)
			{
				ColGpuBuildEdited(L);
			}
		}
		_colSelSig = -1;       // the selection mesh follows the edit too
	}

	private void ColGpuBuildEdited(ColLevel L)
	{
		float[] buf = new float[9 * 256];
		int n = 0;
		if (L.Moved.Count > 0)
		{
			L.EnsureAdj();
			HashSet<int> seen = new HashSet<int>();
			foreach (int v in L.Moved.Keys)
			{
				for (int i = L.VtStart![v]; i < L.VtStart[v + 1]; i++)
				{
					int t = L.VtTris![i];
					if (!L.Deleted.Contains(t) && seen.Add(t) && !(_colSelTriSet.Count > 0 && _colSelTriSet.Contains((L.Idx, t))))
					{
						ColAddTri(L, t, ref buf, ref n, Vector3.Zero, false);
					}
				}
			}
		}
		_viewport?.ColEditSetChunk("e" + L.Idx, buf, n, ColEditedRgb, 0.02f);
		_colEditedBuilt.Add(L.Idx);
	}

	/// <summary>Selected (all three vertices) triangles as one small highlight mesh. The set is recomputed when the selection changes (and the chunks under it
	/// requeued, so the original cyan lines vanish under the highlight); while the gizmo drags only the mesh is rebuilt with the live transform.</summary>
	private void ColGpuSyncSelection()
	{
		if (_viewport == null)
		{
			return;
		}
		long sig = _colSel.Count;
		foreach (long k in _colSel)
		{
			sig = sig * 31 + k;
		}
		bool setChanged = sig != _colSelSig;
		if (setChanged)
		{
			_colSelSig = sig;
			HashSet<(int, int)> old = new HashSet<(int, int)>(_colSelTriSet);
			_colSelTris.Clear();
			_colSelTriSet.Clear();
			if (_colSel.Count > 0 && _colSel.Count < 300000)
			{
				foreach (long k in _colSel)
				{
					int li = (int)(k >> 32), v = (int)(k & 0xFFFFFFFF);
					if (li >= _colLevels.Count)
					{
						continue;
					}
					ColLevel L = _colLevels[li];
					L.EnsureAdj();
					for (int i = L.VtStart![v]; i < L.VtStart[v + 1]; i++)
					{
						int t = L.VtTris![i];
						if (L.Deleted.Contains(t) || _colSelTriSet.Contains((li, t)))
						{
							continue;
						}
						if (_colSel.Contains(ColKey(L, L.Tri[3 * t])) && _colSel.Contains(ColKey(L, L.Tri[3 * t + 1])) && _colSel.Contains(ColKey(L, L.Tri[3 * t + 2])))
						{
							_colSelTriSet.Add((li, t));
							_colSelTris.Add((L, t));
						}
					}
				}
			}
			foreach (var x in old)
			{
				if (!_colSelTriSet.Contains(x) && x.Item1 < _colLevels.Count)
				{
					var (cx, cz) = ColChunkOf(_colLevels[x.Item1], x.Item2);
					ColGpuEnqueue(x.Item1, cx, cz);
				}
			}
			foreach (var x in _colSelTriSet)
			{
				if (!old.Contains(x))
				{
					var (cx, cz) = ColChunkOf(_colLevels[x.Item1], x.Item2);
					ColGpuEnqueue(x.Item1, cx, cz);
				}
			}
			foreach (ColLevel L in _colLevels)
			{
				if (L.Moved.Count > 0)
				{
					ColGpuBuildEdited(L);
				}
			}
			if (!_colDragging)
			{
				ColSyncProxy();
			}
		}
		if (setChanged || _colSelMeshVer != _colXfVer)
		{
			_colSelMeshVer = _colXfVer;
			float[] buf = new float[Math.Max(9 * 256, _colSelTris.Count * 9)];
			int n = 0;
			foreach (var (L, t) in _colSelTris)
			{
				ColAddTri(L, t, ref buf, ref n, Vector3.Zero, true);
			}
			_viewport.ColEditSetChunk("sel", buf, n, ColSelRgb, 0.03f);
		}
	}

	/// <summary>Keeps the gizmo handle on the selection centre (created when something is selected, removed when nothing is).</summary>
	private void ColSyncProxy()
	{
		if (_viewport == null || !_colMode)
		{
			return;
		}
		if (_colSel.Count == 0)
		{
			if (_colMoving)
			{
				_viewport.EndProxy();
				_colMoving = false;
			}
			_colXfOn = false;
			return;
		}
		Vector3 c = Vector3.Zero;
		int n = 0;
		foreach (long k in _colSel)
		{
			int li = (int)(k >> 32), v = (int)(k & 0xFFFFFFFF);
			if (li < _colLevels.Count)
			{
				c += _colLevels[li].Cur(v);
				n++;
			}
		}
		if (n == 0)
		{
			return;
		}
		c /= n;
		_colPivot = c;
		_colXPos = c;
		_colXRot = Quaternion.Identity;
		_colXScl = Vector3.One;
		_colXfOn = false;
		_colXfVer++;
		if (_colMoving && _viewport.ProxyActive)
		{
			_viewport.ResetProxy(c);
		}
		else if (_viewport.BeginProxy(c))
		{
			_colMoving = true;
			if (_unityTool == 0)
			{
				SetUnityTool(1);
			}
		}
	}

	private readonly List<(ColLevel L, int T, Point A, Point B, Point C)> _colDraw = new List<(ColLevel, int, Point, Point, Point)>();

	/// <summary>Projects the visible triangles with one camera basis (no per-vertex setup). Triangles fully outside the view or behind the camera are dropped
	/// (all = false) so the overlay only draws and hit-tests what is on screen.</summary>
	private void ColProject(bool all = false)
	{
		ColRefreshVis();
		_colProj.Clear();
		_colProjList.Clear();
		_colDraw.Clear();
		if (_viewport == null)
		{
			return;
		}
		ViewportHost.FastProjector? fp = _viewport.GetFastProjector();
		if (fp == null)
		{
			return;
		}
		double W = fp.W, H = fp.H;
		const double M = 40;
		Point[] pt = new Point[3];
		foreach (var (L, t) in _colVis)
		{
			bool ok = true;
			int offL = 0, offR = 0, offT = 0, offB = 0;
			for (int k = 0; k < 3; k++)
			{
				if (!fp.Project(ColPos(L, L.Tri[3 * t + k]), out double x, out double y))
				{
					ok = false;
					break;
				}
				pt[k] = new Point(x, y);
				if (x < -M) offL++;
				if (x > W + M) offR++;
				if (y < -M) offT++;
				if (y > H + M) offB++;
			}
			if (!ok)
			{
				continue;
			}
			bool off = offL == 3 || offR == 3 || offT == 3 || offB == 3;
			if (off && !all)
			{
				continue;
			}
			for (int k = 0; k < 3; k++)
			{
				int v = L.Tri[3 * t + k];
				long key = ColKey(L, v);
				if (_colProj.TryAdd(key, pt[k]))
				{
					_colProjList.Add((L, v, pt[k]));
				}
			}
			if (!off)
			{
				_colDraw.Add((L, t, pt[0], pt[1], pt[2]));
			}
		}
	}

	// ------------------------------------------------------------------ drawing (overlay)

	private static readonly Pen ColNormalPen = ColFz(new Pen(new SolidColorBrush(Color.FromArgb(0xA0, 0x5A, 0xD0, 0xE8)), 1));
	private static readonly Pen ColEditedPen = ColFz(new Pen(new SolidColorBrush(Color.FromRgb(0xFF, 0x40, 0xE0)), 1.8));
	private static readonly Pen ColSelPen = ColFz(new Pen(new SolidColorBrush(Color.FromRgb(0xFF, 0xE2, 0x3A)), 1.8));
	private static readonly Pen ColGhostPen = ColFz(new Pen(new SolidColorBrush(Color.FromArgb(0xC0, 0xB0, 0xB0, 0xB0)), 1) { DashStyle = DashStyles.Dot });
	private static readonly Pen ColShapePen = ColFz(new Pen(new SolidColorBrush(Color.FromRgb(0x50, 0xE0, 0x60)), 2));
	private static readonly Brush ColSelFill = ColFzB(new SolidColorBrush(Color.FromArgb(0x38, 0xFF, 0xE2, 0x3A)));
	private static readonly Brush ColDotBrush = ColFzB(new SolidColorBrush(Color.FromArgb(0xC0, 0xC8, 0xD8, 0xE0)));
	private static readonly Brush ColSelBrush = ColFzB(new SolidColorBrush(Color.FromRgb(0xFF, 0xE2, 0x3A)));
	private static readonly Brush ColMovedBrush = ColFzB(new SolidColorBrush(Color.FromRgb(0xFF, 0x40, 0xE0)));
	private static readonly Brush ColTextBrush = ColFzB(new SolidColorBrush(Color.FromRgb(0xF2, 0xF2, 0xF2)));
	private static readonly Brush ColBannerBack = ColFzB(new SolidColorBrush(Color.FromArgb(0xD0, 0x30, 0x30, 0x60)));

	private static Pen ColFz(Pen p)
	{
		p.Freeze();
		return p;
	}

	private static Brush ColFzB(Brush b)
	{
		b.Freeze();
		return b;
	}

	private readonly HashSet<long> _colEdgeSeen = new HashSet<long>();

	private bool ColEdgeNew(int lvl, int a, int b)
	{
		if (a > b)
		{
			(a, b) = (b, a);
		}
		return _colEdgeSeen.Add(((long)(lvl & 0x3FF) << 48) | ((long)(a & 0xFFFFFF) << 24) | (long)(b & 0xFFFFFF));
	}

	private bool _colDrawFailed;
	private bool _colPickY;

	private void ColDraw(DrawingContext dc, double w, double h, OverlaySurface o)
	{
		try
		{
			ColDrawCore(dc, w, h, o);
		}
		catch (Exception ex)
		{
			// never let an exception escape the render pass: it would leave the whole UI half dead
			if (!_colDrawFailed)
			{
				_colDrawFailed = true;
				Log.Warn("Collision edit draw failed: " + ex);
			}
		}
	}

	private void ColDrawCore(DrawingContext dc, double w, double h, OverlaySurface o)
	{
		if (!_colMode || _viewport == null || _colLevels.Count == 0)
		{
			return;
		}
		ColGpuSyncSelection();
		ViewportHost.FastProjector? fp = _viewport.GetFastProjector();
		if (fp != null)
		{
			bool Pr(Vector3 w3, out Point q)
			{
				bool ok = fp.Project(w3, out double qx, out double qy);
				q = new Point(qx, qy);
				return ok;
			}
			foreach (long key in _colSel)
			{
				int li = (int)(key >> 32), v = (int)(key & 0xFFFFFFFF);
				if (li < _colLevels.Count && Pr(ColPos(_colLevels[li], v), out Point sp))
				{
					dc.DrawRectangle(ColSelBrush, null, new Rect(sp.X - 3.5, sp.Y - 3.5, 7, 7));
				}
			}
			foreach (ColLevel L in _colLevels)
			{
				foreach (var kv in L.Moved)
				{
					if (!Pr(ColPos(L, kv.Key), out Point sp))
					{
						continue;
					}
					if (Pr(L.Pos[kv.Key], out Point op) && (op - sp).Length > 2)
					{
						dc.DrawLine(ColGhostPen, op, sp);
					}
					if (!_colSel.Contains(ColKey(L, kv.Key)))
					{
						dc.DrawRectangle(ColMovedBrush, null, new Rect(sp.X - 2.5, sp.Y - 2.5, 5, 5));
					}
				}
			}
			if ((string?)_colPick?.SelectedItem != "Triangle")
			{
				ColProject();
				if (_colProjList.Count <= 4000)
				{
					foreach (var (L, v, sp) in _colProjList)
					{
						if (!L.Moved.ContainsKey(v) && !_colSel.Contains(ColKey(L, v)))
						{
							dc.DrawRectangle(ColDotBrush, null, new Rect(sp.X - 1.5, sp.Y - 1.5, 3, 3));
						}
					}
				}
			}
		}
		foreach (ColEditEntry s in _colShapes)
		{
			if (s.Kind == "box")
			{
				ColDrawBox(dc, s);
			}
			else if (s.Kind == "quad" && s.Points.Count == 4)
			{
				Vector3[] q = s.Points.Select(a => new Vector3(a[0], a[1], a[2])).ToArray();
				for (int i = 0; i < 4; i++)
				{
					if (_viewport.WorldToView(q[i], out Point a) && _viewport.WorldToView(q[(i + 1) % 4], out Point b))
					{
						dc.DrawLine(ColShapePen, a, b);
					}
				}
			}
		}
		string text = $"Collision edit: {_colSelTris.Count:N0} triangles / {_colSel.Count:N0} vertices selected{(_colXfOn ? "   transforming: release to keep it (Ctrl+Z undoes, Esc cancels)" : "")}   |   {_colLevels.Sum(l => l.Tri.Length / 3 - l.Deleted.Count):N0} collision triangles";
		FormattedText ft = o.Txt(text, 12, ColTextBrush);
		Rect br = new Rect(w / 2 - ft.Width / 2 - 10, 8, ft.Width + 20, ft.Height + 8);
		dc.DrawRoundedRectangle(ColBannerBack, null, br, 5, 5);
		dc.DrawText(ft, new Point(br.X + 10, br.Y + 4));
	}

	private void ColDrawBox(DrawingContext dc, ColEditEntry s)
	{
		float c = MathF.Cos(s.Yaw * MathF.PI / 180f), sn = MathF.Sin(s.Yaw * MathF.PI / 180f);
		Vector3[] P = new Vector3[8];
		for (int i = 0; i < 8; i++)
		{
			float x = ((i & 4) != 0 ? 0.5f : -0.5f) * s.Size[0], y = ((i & 2) != 0 ? 0.5f : -0.5f) * s.Size[1], z = ((i & 1) != 0 ? 0.5f : -0.5f) * s.Size[2];
			P[i] = new Vector3(x * c + z * sn + s.Center[0], y + s.Center[1], -x * sn + z * c + s.Center[2]);
		}
		int[][] edges = { new[] { 0, 1 }, new[] { 2, 3 }, new[] { 4, 5 }, new[] { 6, 7 }, new[] { 0, 2 }, new[] { 1, 3 }, new[] { 4, 6 }, new[] { 5, 7 }, new[] { 0, 4 }, new[] { 1, 5 }, new[] { 2, 6 }, new[] { 3, 7 } };
		foreach (int[] e in edges)
		{
			if (_viewport!.WorldToView(P[e[0]], out Point a) && _viewport.WorldToView(P[e[1]], out Point b))
			{
				dc.DrawLine(ColShapePen, a, b);
			}
		}
	}

	// ------------------------------------------------------------------ selection

	private void ColSelect(IEnumerable<long> keys, bool shift, bool ctrl)
	{
		List<long> ks = keys.ToList();
		if (ctrl)
		{
			foreach (long k in ks)
			{
				if (!_colSel.Remove(k))
				{
					_colSel.Add(k);
				}
			}
		}
		else
		{
			if (!shift)
			{
				_colSel.Clear();
			}
			foreach (long k in ks)
			{
				_colSel.Add(k);
			}
		}
		ColStatus();
		_overlay?.Surface.Invalidate();
	}

	private void ColPickAt(Point p, bool shift, bool ctrl, bool dbl = false)
	{
		if (_colPickY)
		{
			// same flow as the mesh editor's 'Pick ground': the next click on a surface (collision first, else render geometry) puts its height into Y
			_colPickY = false;
			var sp = _viewport?.PickSurface((int)p.X, (int)p.Y);
			if (sp.HasValue && _colSetY != null)
			{
				_colSetY.Text = sp.Value.P.Y.ToString("0.###", Inv);
				NoticeKit($"Ground height {_colSetY.Text} (picked on the {(sp.Value.Coll ? "collision" : "render geometry")}). 'Set Y' applies it to the selection.");
			}
			else
			{
				NoticeKit("No surface under the click (collision not loaded / indexing still running): try again.");
			}
			return;
		}
		bool multi = shift || ctrl;
		bool tri = (string?)_colPick?.SelectedItem == "Triangle";
		if (tri)
		{
			var best = ColRayPick(p);
			if (best == null)
			{
				if (!multi && !dbl)
				{
					ColSelect(Array.Empty<long>(), false, false);
				}
				return;
			}
			var (bl, bt) = best.Value;
			List<long> keys = new List<long>();
			if (dbl)
			{
				foreach (int t in ColFlood(bl, bt))
				{
					for (int k = 0; k < 3; k++)
					{
						keys.Add(ColKey(bl, bl.Tri[3 * t + k]));
					}
				}
			}
			else
			{
				for (int k = 0; k < 3; k++)
				{
					keys.Add(ColKey(bl, bl.Tri[3 * bt + k]));
				}
			}
			if (multi && !dbl)
			{
				// Ctrl or Shift: toggle the triangle (all three vertices selected = take it out)
				bool all = keys.All(_colSel.Contains);
				foreach (long k in keys)
				{
					if (all)
					{
						_colSel.Remove(k);
					}
					else
					{
						_colSel.Add(k);
					}
				}
				ColStatus();
				_overlay?.Surface.Invalidate();
			}
			else
			{
				ColSelect(keys, multi, false);
			}
			return;
		}
		ColProject();
		(ColLevel L, int V, Point P)? hit = null;
		double hd = 12 * 12;
		foreach (var e in _colProjList)
		{
			double d = (e.P.X - p.X) * (e.P.X - p.X) + (e.P.Y - p.Y) * (e.P.Y - p.Y);
			if (d < hd)
			{
				hd = d;
				hit = e;
			}
		}
		if (hit == null)
		{
			if (!shift && !ctrl)
			{
				ColSelect(Array.Empty<long>(), false, false);
			}
			return;
		}
		ColSelect(new[] { ColKey(hit.Value.L, hit.Value.V) }, shift, ctrl);
	}

	private static bool InTri(Point p, Point a, Point b, Point c)
	{
		double d1 = (p.X - b.X) * (a.Y - b.Y) - (a.X - b.X) * (p.Y - b.Y);
		double d2 = (p.X - c.X) * (b.Y - c.Y) - (b.X - c.X) * (p.Y - c.Y);
		double d3 = (p.X - a.X) * (c.Y - a.Y) - (c.X - a.X) * (p.Y - a.Y);
		bool neg = d1 < 0 || d2 < 0 || d3 < 0, pos = d1 > 0 || d2 > 0 || d3 > 0;
		return !(neg && pos);
	}

	private void ColDragMove(Point p)
	{
		if (_overlay == null)
		{
			return;
		}
		_overlay.Surface.Marquee = new Rect(_colDown, p);
		_overlay.Surface.Invalidate();
	}

	private void ColDragEnd(Point up, bool shift, bool ctrl)
	{
		if (_overlay != null)
		{
			_overlay.Surface.Marquee = null;
		}
		ColProject();
		Rect r = new Rect(_colDown, up);
		ColSelect(_colProjList.Where(e => r.Contains(e.P)).Select(e => ColKey(e.L, e.V)), shift, ctrl);
	}

	private void ColSelectAllVisible()
	{
		ColProject(true);
		ColSelect(_colProjList.Select(e => ColKey(e.L, e.V)), false, false);
	}

	private void ColGrow()
	{
		ColRefreshVis();
		List<long> add = new List<long>();
		foreach (var (L, t) in _colVis)
		{
			bool any = false;
			for (int k = 0; k < 3 && !any; k++)
			{
				any = _colSel.Contains(ColKey(L, L.Tri[3 * t + k]));
			}
			if (any)
			{
				for (int k = 0; k < 3; k++)
				{
					add.Add(ColKey(L, L.Tri[3 * t + k]));
				}
			}
		}
		ColSelect(add, true, false);
	}

	private IEnumerable<(ColLevel L, int V)> ColSelected()
	{
		foreach (long k in _colSel)
		{
			int li = (int)(k >> 32);
			if (li >= 0 && li < _colLevels.Count)
			{
				yield return (_colLevels[li], (int)(uint)k);
			}
		}
	}

	// ------------------------------------------------------------------ moving (undoable)

	private sealed class ColCommand : IEditorCommand
	{
		private readonly Action _do, _undo;
		public string Description { get; }

		public ColCommand(string d, Action a, Action r)
		{
			Description = d; _do = a; _undo = r;
		}

		public void Apply() => _do();

		public void Revert() => _undo();
	}

	private void ColChange()
	{
		_colVisDirty = true;
		try
		{
			ColGpuSync();
			ColSave();
			ColStatus();
			RefreshColList();
		}
		catch (Exception ex)
		{
			Log.Warn("Collision edit: update after a change failed: " + ex);
		}
		finally
		{
			_overlay?.Surface.Invalidate();
		}
	}

	/// <summary>Sets the current position of vertices (an undo step). Back at the original position = no longer an edit.</summary>
	private void ColSetPositions(string desc, List<(ColLevel L, int V, Vector3 To)> changes)
	{
		if (changes.Count == 0)
		{
			return;
		}
		List<(ColLevel L, int V, bool Had, Vector3 Old, Vector3 To)> list = changes.Select(c => (c.L, c.V, c.L.Moved.ContainsKey(c.V), c.L.Cur(c.V), c.To)).ToList();
		void Set(bool forward)
		{
			foreach (var e in list)
			{
				if (forward)
				{
					if ((e.To - e.L.Pos[e.V]).LengthSquared() < 1e-10f)
					{
						e.L.Moved.Remove(e.V);
					}
					else
					{
						e.L.Moved[e.V] = e.To;
					}
				}
				else if (e.Had)
				{
					e.L.Moved[e.V] = e.Old;
				}
				else
				{
					e.L.Moved.Remove(e.V);
				}
			}
			ColChange();
		}
		ColCommand cmd = new ColCommand(desc, () => Set(true), () => Set(false));
		cmd.Apply();
		_document.Undo.Record(cmd);
	}

	// ------------------------------------------------------------------ ray pick, hover, connected surface

	private (ColLevel L, int T)? ColRayPick(Point p)
	{
		if (_viewport == null || _colLevels.Count == 0)
		{
			return null;
		}
		var (o, d) = _viewport.RayFromSurface((int)p.X, (int)p.Y);
		const float MaxT = 300f;
		HashSet<(int, int)> doneCells = new HashSet<(int, int)>();
		float bestT = float.MaxValue;
		(ColLevel, int)? best = null;
		for (float s = 0; s <= MaxT; s += ColCell * 0.5f)
		{
			Vector3 q = o + d * s;
			int cx = (int)MathF.Floor(q.X / ColCell), cz = (int)MathF.Floor(q.Z / ColCell);
			for (int dx = -1; dx <= 1; dx++)
			{
				for (int dz = -1; dz <= 1; dz++)
				{
					if (!doneCells.Add((cx + dx, cz + dz)))
					{
						continue;
					}
					foreach (ColLevel L in _colLevels)
					{
						if (!L.Cells.TryGetValue((cx + dx, cz + dz), out List<int>? list))
						{
							continue;
						}
						foreach (int t in list)
						{
							if (L.Deleted.Contains(t))
							{
								continue;
							}
							Vector3 a = L.Cur(L.Tri[3 * t]), b = L.Cur(L.Tri[3 * t + 1]), c = L.Cur(L.Tri[3 * t + 2]);
							Vector3 e1 = b - a, e2 = c - a, h = Vector3.Cross(d, e2);
							float det = Vector3.Dot(e1, h);
							if (MathF.Abs(det) < 1e-9f)
							{
								continue;
							}
							float inv = 1f / det;
							Vector3 sv = o - a;
							float u = Vector3.Dot(sv, h) * inv;
							if (u < 0f || u > 1f)
							{
								continue;
							}
							Vector3 qv = Vector3.Cross(sv, e1);
							float v = Vector3.Dot(d, qv) * inv;
							if (v < 0f || u + v > 1f)
							{
								continue;
							}
							float tt = Vector3.Dot(e2, qv) * inv;
							if (tt > 0.01f && tt < bestT)
							{
								bestT = tt;
								best = (L, t);
							}
						}
					}
				}
			}
			if (best != null && bestT < s - ColCell)
			{
				break;
			}
		}
		return best;
	}

	/// <summary>Triangles connected to t over shared edges whose normals stay within 12 degrees of the neighbour and 30 degrees of the start.</summary>
	private List<int> ColFlood(ColLevel L, int t0)
	{
		L.EnsureAdj();
		Vector3 Nrm(int t)
		{
			Vector3 a = L.Pos[L.Tri[3 * t]], b = L.Pos[L.Tri[3 * t + 1]], c = L.Pos[L.Tri[3 * t + 2]];
			Vector3 n = Vector3.Cross(b - a, c - a);
			float len = n.Length();
			return len > 1e-12f ? n / len : Vector3.UnitY;
		}
		Vector3 n0 = Nrm(t0);
		float cosStep = MathF.Cos(12f * MathF.PI / 180f), cosSeed = MathF.Cos(30f * MathF.PI / 180f);
		List<int> res = new List<int> { t0 };
		HashSet<int> seen = new HashSet<int> { t0 };
		Queue<int> q = new Queue<int>();
		q.Enqueue(t0);
		while (q.Count > 0 && res.Count < 30000)
		{
			int t = q.Dequeue();
			Vector3 nt = Nrm(t);
			int[] vs = { L.Tri[3 * t], L.Tri[3 * t + 1], L.Tri[3 * t + 2] };
			foreach (int v in vs)
			{
				for (int i = L.VtStart![v]; i < L.VtStart[v + 1]; i++)
				{
					int u = L.VtTris![i];
					if (seen.Contains(u) || L.Deleted.Contains(u))
					{
						continue;
					}
					int shared = 0;
					for (int k = 0; k < 3; k++)
					{
						int w = L.Tri[3 * u + k];
						if (w == vs[0] || w == vs[1] || w == vs[2])
						{
							shared++;
						}
					}
					if (shared < 2)
					{
						continue;
					}
					Vector3 nu = Nrm(u);
					if (MathF.Abs(Vector3.Dot(nu, nt)) < cosStep || MathF.Abs(Vector3.Dot(nu, n0)) < cosSeed)
					{
						continue;
					}
					seen.Add(u);
					res.Add(u);
					q.Enqueue(u);
				}
			}
		}
		return res;
	}

	/// <summary>Subtle highlight of the triangle a click would pick (throttled, ray test only).</summary>
	private void ColHoverAt(Point p)
	{
		if (_viewport == null || !_colMode || _colLevels.Count == 0 || _viewport.IsDragging || (string?)_colPick?.SelectedItem != "Triangle")
		{
			return;
		}
		long now = Environment.TickCount64;
		if (now - _colHoverTick < 45)
		{
			return;
		}
		_colHoverTick = now;
		var h = ColRayPick(p);
		if (h?.L == _colHover?.L && h?.T == _colHover?.T)
		{
			return;
		}
		_colHover = h;
		if (h == null)
		{
			_viewport.ColEditRemove("hov");
			return;
		}
		float[] buf = new float[9];
		int n = 0;
		ColAddTri(h.Value.L, h.Value.T, ref buf, ref n, Vector3.Zero, false);
		_viewport.ColEditSetChunk("hov", buf, n, 0xBFF6FF, 0.024f);
	}

	// ------------------------------------------------------------------ live gizmo: the collision follows the handle, release keeps it

	private void ColBeginMove()
	{
		if (_viewport == null || !_colMode)
		{
			return;
		}
		if (_colSel.Count == 0)
		{
			NoticeKit("Select collision first (click a triangle).");
			return;
		}
		_colSelSig = -1;
		ColSyncProxy();
		SetUnityTool(1);
		_overlay?.Surface.Invalidate();
	}

	private void OnColProxyDragStart()
	{
		if (!_colMode || _viewport == null)
		{
			return;
		}
		_colPressHadDrag = true;
		_colDragging = true;
		_colXfOn = false;
		_colDragChanges = 0;
		Log.Info($"Collision edit: handle drag started ({_colSel.Count} vertices selected, handle {(_colMoving ? "up" : "missing")})");
	}

	private int _colDragChanges;

	private void OnColProxyChanged()
	{
		if (!_colMoving || !_colDragging || _viewport == null)
		{
			if (_colMode && _colDragChanges++ == 0)
			{
				Log.Info($"Collision edit: handle moved but ignored (handle {(_colMoving ? "up" : "missing")}, dragging {_colDragging})");
			}
			return;
		}
		_colDragChanges++;
		_viewport.ProxyXform(out Vector3 pos, out Quaternion rot, out Vector3 scl);
		_colXPos = pos;
		_colXRot = rot;
		_colXScl = scl;
		_colXfOn = true;
		_colXfVer++;
		_overlay?.Surface.Invalidate();
	}

	private void OnColProxyDragEnd()
	{
		if (!_colMode)
		{
			return;
		}
		_colDragging = false;
		Log.Info($"Collision edit: handle drag ended ({_colDragChanges} updates, live transform {(_colXfOn ? "on" : "off")}); committing after the gizmo finishes");
		// Runs AFTER the gizmo's own drag-end bookkeeping: this callback fires from inside Gizmo.Update, and the commit re-parks / re-selects the
		// handle (ResetProxy). Done re-entrantly, ResetProxy saw the gizmo still dragging and skipped, leaving the handle with the old drag state.
		Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Background, (Action)delegate
		{
			try
			{
				ColCommitMove();
			}
			catch (Exception ex)
			{
				_colXfOn = false;
				_colSelSig = -1;
				Log.Warn("Collision edit: committing the drag failed: " + ex);
			}
			finally
			{
				_colSelSig = -1;          // re-park the handle on the (moved) selection now that the gizmo is idle
				ColGpuSyncSelection();
				Log.Info($"Collision edit: after commit - handle {(_viewport?.ProxyActive == true ? "up" : "missing")}, gizmo on handle {_viewport?.ProxySelected}, gizmo dragging {_viewport?.IsDragging}, mouse captured by {System.Windows.Input.Mouse.Captured?.GetType().Name ?? "nothing"}");
			}
		});
	}

	/// <summary>Keeps what the gizmo did as one undoable step.</summary>
	private void ColCommitMove()
	{
		if (!_colXfOn)
		{
			return;
		}
		List<(ColLevel L, int V, Vector3 To)> ch = ColSelected().Select(e => (e.L, e.V, ColXform(e.L.Cur(e.V)))).ToList();
		_colXfOn = false;
		_colXfVer++;
		_colSelSig = -1;
		ch = ch.Where(c => (c.To - c.L.Cur(c.V)).LengthSquared() > 1e-10f).ToList();
		if (ch.Count > 0)
		{
			ColSetPositions($"Transform {ch.Count} collision vertices", ch);
		}
		_overlay?.Surface.Invalidate();
	}

	private void ColCancelMove()
	{
		if (_colXfOn || _colDragging)
		{
			_colXfOn = false;
			_colDragging = false;
			_colXfVer++;
			_colSelSig = -1;
			_overlay?.Surface.Invalidate();
		}
	}

	private void ColMoveBy(Vector3 d, string desc)
	{
		List<(ColLevel L, int V, Vector3 To)> ch = ColSelected().Select(e => (e.L, e.V, e.L.Cur(e.V) + d)).ToList();
		if (ch.Count == 0)
		{
			NoticeKit("Select collision vertices first.");
			return;
		}
		ColSetPositions($"{desc} ({ch.Count})", ch);
		NoticeKit($"{ch.Count} collision vertices moved by {d.X:0.###}, {d.Y:0.###}, {d.Z:0.###}. Saved to {Path.GetFileName(ColSpecPath() ?? "(not saved)")}.");
	}

	private void ColMoveTyped()
	{
		if (ColNum(_colDx, out float x) && ColNum(_colDy, out float y) && ColNum(_colDz, out float z))
		{
			ColMoveBy(new Vector3(x, y, z), "Move collision vertices (typed)");
		}
	}

	private static bool ColNum(TextBox? t, out float v)
	{
		v = 0;
		return t != null && float.TryParse(t.Text.Replace(',', '.'), System.Globalization.NumberStyles.Float, Inv, out v);
	}

	// ------------------------------------------------------------------ flatten

	private void ColFlatten(string mode)
	{
		List<(ColLevel L, int V)> sel = ColSelected().ToList();
		if (sel.Count < (mode == "plane" ? 3 : 1))
		{
			NoticeKit(mode == "plane" ? "Best-fit plane needs at least 3 selected vertices." : "Select collision vertices first.");
			return;
		}
		List<Vector3> pts = sel.Select(e => e.L.Cur(e.V)).ToList();
		List<(ColLevel L, int V, Vector3 To)> ch = new List<(ColLevel, int, Vector3)>();
		if (mode == "plane")
		{
			Vector3 c = Vector3.Zero;
			foreach (Vector3 p in pts)
			{
				c += p;
			}
			c /= pts.Count;
			Vector3 n = PlaneNormal(pts, c);
			for (int i = 0; i < sel.Count; i++)
			{
				ch.Add((sel[i].L, sel[i].V, pts[i] - n * Vector3.Dot(pts[i] - c, n)));
			}
		}
		else
		{
			float y;
			if (mode == "y")
			{
				if (!ColNum(_colSetY, out y))
				{
					NoticeKit("Type the height Y first.");
					return;
				}
			}
			else
			{
				y = pts.Average(p => p.Y);
			}
			for (int i = 0; i < sel.Count; i++)
			{
				ch.Add((sel[i].L, sel[i].V, new Vector3(pts[i].X, y, pts[i].Z)));
			}
		}
		ColSetPositions(mode == "plane" ? $"Flatten collision to best-fit plane ({ch.Count})" : $"Flatten collision to height ({ch.Count})", ch);
		NoticeKit($"{ch.Count} collision vertices flattened ({(mode == "plane" ? "best-fit plane" : mode == "y" ? "typed Y" : "average Y")}).");
	}

	/// <summary>Normal of the least-squares plane through the points (smallest eigenvector of the covariance, Jacobi rotations).</summary>
	private static Vector3 PlaneNormal(List<Vector3> pts, Vector3 c)
	{
		double[,] a = new double[3, 3];
		foreach (Vector3 p in pts)
		{
			double[] d = { p.X - c.X, p.Y - c.Y, p.Z - c.Z };
			for (int i = 0; i < 3; i++)
			{
				for (int j = 0; j < 3; j++)
				{
					a[i, j] += d[i] * d[j];
				}
			}
		}
		double[,] v = { { 1, 0, 0 }, { 0, 1, 0 }, { 0, 0, 1 } };
		for (int sweep = 0; sweep < 30; sweep++)
		{
			double off = Math.Abs(a[0, 1]) + Math.Abs(a[0, 2]) + Math.Abs(a[1, 2]);
			if (off < 1e-14)
			{
				break;
			}
			for (int p = 0; p < 2; p++)
			{
				for (int q = p + 1; q < 3; q++)
				{
					if (Math.Abs(a[p, q]) < 1e-18)
					{
						continue;
					}
					double th = (a[q, q] - a[p, p]) / (2 * a[p, q]);
					double t = Math.Sign(th == 0 ? 1 : th) / (Math.Abs(th) + Math.Sqrt(th * th + 1));
					double cs = 1 / Math.Sqrt(t * t + 1), sn = t * cs;
					for (int k = 0; k < 3; k++)
					{
						double akp = a[k, p], akq = a[k, q];
						a[k, p] = cs * akp - sn * akq;
						a[k, q] = sn * akp + cs * akq;
					}
					for (int k = 0; k < 3; k++)
					{
						double apk = a[p, k], aqk = a[q, k];
						a[p, k] = cs * apk - sn * aqk;
						a[q, k] = sn * apk + cs * aqk;
					}
					for (int k = 0; k < 3; k++)
					{
						double vkp = v[k, p], vkq = v[k, q];
						v[k, p] = cs * vkp - sn * vkq;
						v[k, q] = sn * vkp + cs * vkq;
					}
				}
			}
		}
		int m = 0;
		for (int i = 1; i < 3; i++)
		{
			if (a[i, i] < a[m, m])
			{
				m = i;
			}
		}
		Vector3 n = new Vector3((float)v[0, m], (float)v[1, m], (float)v[2, m]);
		return n.LengthSquared() < 1e-12f ? Vector3.UnitY : Vector3.Normalize(n);
	}

	// ------------------------------------------------------------------ delete / reset / add shapes

	private void ColAddShape(ColEditEntry e, Action? extraDo, Action? extraUndo, string desc)
	{
		void Do()
		{
			_colShapes.Add(e);
			extraDo?.Invoke();
			ColChange();
		}
		void Undo()
		{
			_colShapes.Remove(e);
			extraUndo?.Invoke();
			ColChange();
		}
		ColCommand cmd = new ColCommand(desc, Do, Undo);
		cmd.Apply();
		_document.Undo.Record(cmd);
	}

	private void ColDeleteTris()
	{
		if (!_colMode)
		{
			return;
		}
		ColRefreshVis();
		Dictionary<ColLevel, List<int>> per = new Dictionary<ColLevel, List<int>>();
		foreach (var (L, t) in _colVis)
		{
			if (_colSel.Contains(ColKey(L, L.Tri[3 * t])) && _colSel.Contains(ColKey(L, L.Tri[3 * t + 1])) && _colSel.Contains(ColKey(L, L.Tri[3 * t + 2])))
			{
				if (!per.TryGetValue(L, out List<int>? l))
				{
					per[L] = l = new List<int>();
				}
				l.Add(t);
			}
		}
		if (per.Count == 0)
		{
			NoticeKit("No triangle has all three vertices selected (pick mode 'Triangle' selects a whole triangle with one click).");
			return;
		}
		foreach (var kv in per)
		{
			ColLevel L = kv.Key;
			List<int> tris = kv.Value;
			ColEditEntry e = new ColEditEntry { Name = $"{L.Level}: {tris.Count} deleted collision triangles", Level = L.Level, Kind = "delete" };
			foreach (int t in tris)
			{
				float[] f = new float[9];
				for (int k = 0; k < 3; k++)
				{
					Vector3 p = L.Pos[L.Tri[3 * t + k]];
					f[3 * k] = p.X; f[3 * k + 1] = p.Y; f[3 * k + 2] = p.Z;
				}
				e.Tris.Add(f);
			}
			ColAddShape(e, () => { foreach (int t in tris) { L.Deleted.Add(t); } }, () => { foreach (int t in tris) { L.Deleted.Remove(t); } }, $"Delete {tris.Count} collision triangles");
		}
		_colSel.Clear();
		ColStatus();
		NoticeKit($"{per.Values.Sum(l => l.Count)} collision triangles deleted (saved; the pipeline removes them from the -phys.pak).");
	}

	private void ColResetSelected()
	{
		List<(ColLevel L, int V, Vector3 To)> ch = ColSelected().Where(e => e.L.Moved.ContainsKey(e.V)).Select(e => (e.L, e.V, e.L.Pos[e.V])).ToList();
		if (ch.Count == 0)
		{
			NoticeKit("None of the selected vertices is moved.");
			return;
		}
		ColSetPositions($"Reset {ch.Count} collision vertices", ch);
	}

	private void ColResetAll()
	{
		List<(ColLevel L, int V, Vector3 To)> ch = _colLevels.SelectMany(L => L.Moved.Keys.Select(v => (L, v, L.Pos[v]))).ToList();
		if (ch.Count == 0)
		{
			return;
		}
		if (!ThemedMessageBox.Confirm(this, $"Put all {ch.Count} moved collision vertices back where they were?", "Reset", "Reset", "Cancel"))
		{
			return;
		}
		ColSetPositions($"Reset all {ch.Count} collision vertices", ch);
	}

	private ColLevel? ColNearestLevel(Vector3 at)
	{
		ColLevel? best = null;
		float bd = float.MaxValue;
		foreach (ColLevel L in _colLevels)
		{
			if (best == null)
			{
				best = L;
			}
			int cx = (int)MathF.Floor(at.X / ColCell), cz = (int)MathF.Floor(at.Z / ColCell);
			for (int dx = -1; dx <= 1; dx++)
			{
				for (int dz = -1; dz <= 1; dz++)
				{
					if (!L.Cells.TryGetValue((cx + dx, cz + dz), out List<int>? list))
					{
						continue;
					}
					foreach (int t in list)
					{
						float d = (L.Pos[L.Tri[3 * t]] - at).LengthSquared();
						if (d < bd)
						{
							bd = d;
							best = L;
						}
					}
				}
			}
		}
		return best;
	}

	private void ColAddBox()
	{
		if (_viewport == null || _colLevels.Count == 0)
		{
			return;
		}
		if (!ColNum(_colBw, out float w) || !ColNum(_colBh, out float h) || !ColNum(_colBd, out float d) || !ColNum(_colByaw, out float yaw) || w <= 0.05f || h <= 0.05f || d <= 0.05f)
		{
			NoticeKit("Box size: type width, height, depth (> 5 cm) and yaw.");
			return;
		}
		Vector3 at = _viewport.GetPlacementPosition(null);
		ColLevel? L = ColNearestLevel(at);
		if (L == null)
		{
			return;
		}
		ColEditEntry e = new ColEditEntry
		{
			Name = $"{L.Level}: box {w:0.##}x{h:0.##}x{d:0.##}",
			Level = L.Level,
			Kind = "box",
			Center = new[] { at.X, at.Y + h / 2f, at.Z },
			Size = new[] { w, h, d },
			Yaw = yaw,
			Like = new[] { at.X, at.Y, at.Z }
		};
		ColAddShape(e, null, null, "Add collision box");
		NoticeKit($"Collision box added at the view centre ({at.X:0.#}, {at.Y:0.#}, {at.Z:0.#}), standing on the surface. It joins the level's collision (needs a collision item with room: the build says if not; then use the invis-collision prop).");
	}

	private void ColAddQuad()
	{
		List<(ColLevel L, int V)> sel = ColSelected().ToList();
		if (sel.Count != 4 || sel.Select(s => s.L).Distinct().Count() != 1)
		{
			NoticeKit("Select exactly 4 collision vertices (the corners of the quad), then 'Add quad'.");
			return;
		}
		Vector3[] p = sel.Select(s => s.L.Cur(s.V)).ToArray();
		Vector3 c = (p[0] + p[1] + p[2] + p[3]) / 4f;
		Vector3 n = PlaneNormal(p.ToList(), c);
		Vector3 ax = Vector3.Normalize(Vector3.Cross(Math.Abs(n.Y) < 0.9f ? Vector3.UnitY : Vector3.UnitX, n));
		Vector3 ay = Vector3.Cross(n, ax);
		Vector3[] ord = p.OrderBy(q => Math.Atan2(Vector3.Dot(q - c, ay), Vector3.Dot(q - c, ax))).ToArray();
		ColLevel L = sel[0].L;
		ColEditEntry e = new ColEditEntry
		{
			Name = $"{L.Level}: quad",
			Level = L.Level,
			Kind = "quad",
			Points = ord.Select(q => new[] { q.X, q.Y, q.Z }).ToList(),
			Like = new[] { c.X, c.Y, c.Z }
		};
		ColAddShape(e, null, null, "Add collision quad");
		NoticeKit("Collision quad (a 4 cm slab over the 4 selected vertices) added.");
	}

	private void ColAddBoxProp()
	{
		PlaceAsset("art:invis-collision", null);
		NoticeKit("Placed an invis-collision prop (3 x 3 x 0.1 m plate): move / rotate / scale it with W / E / R. It is saved with the map like any prop.");
	}

	private void ColRemoveShape(ColEditEntry e)
	{
		int idx = _colShapes.IndexOf(e);
		if (idx < 0)
		{
			return;
		}
		ColLevel? L = _colLevels.FirstOrDefault(l => l.Level == e.Level);
		List<int> tris = new List<int>();
		if (e.Kind == "delete" && L != null)
		{
			foreach (float[] t in e.Tris)
			{
				int ti = ColFindTri(L, t);
				if (ti >= 0)
				{
					tris.Add(ti);
				}
			}
		}
		void Do()
		{
			_colShapes.Remove(e);
			if (L != null)
			{
				foreach (int t in tris) { L.Deleted.Remove(t); }
			}
			ColChange();
		}
		void Undo()
		{
			_colShapes.Insert(Math.Min(idx, _colShapes.Count), e);
			if (L != null)
			{
				foreach (int t in tris) { L.Deleted.Add(t); }
			}
			ColChange();
		}
		ColCommand cmd = new ColCommand("Remove collision edit", Do, Undo);
		cmd.Apply();
		_document.Undo.Record(cmd);
	}

	// ------------------------------------------------------------------ keys

	private void ColEscape()
	{
		if (_colXfOn)
		{
			ColCancelMove();
			NoticeKit("Transform cancelled.");
		}
		else if (_colSel.Count > 0)
		{
			ColSelect(Array.Empty<long>(), false, false);
		}
		else
		{
			_colWin?.Close();
		}
	}

	// ------------------------------------------------------------------ panel

	private void ColStatus(string? msg = null)
	{
		if (_colStatus == null)
		{
			return;
		}
		if (msg != null)
		{
			_colStatus.Text = msg;
			return;
		}
		int moved = _colLevels.Sum(l => l.Moved.Count);
		int del = _colLevels.Sum(l => l.Deleted.Count);
		int tris = _colLevels.Sum(l => l.Tri.Length / 3);
		_colStatus.Text = _colLevels.Count == 0 ? (_colLoading > 0 ? "Loading the level collision..." : "No collision loaded (python / phys_dump.py, or no -phys.pak for this level).")
			: $"{_colSel.Count} vertices selected  |  {tris:N0} triangles in {_colLevels.Count} level(s)  |  edits: {moved} moved, {del} deleted, {_colShapes.Count(s => s.Kind != "delete")} added" + _colAutoNote;   // design pass: one line, the level names are in the tooltip
		_colStatus.ToolTip = _colLevels.Count == 0 ? null : string.Join(", ", _colLevels.Select(l => l.Level));
	}

	private void RefreshColList()
	{
		if (_colList == null)
		{
			return;
		}
		_colList.Children.Clear();
		Brush fg = new SolidColorBrush(Color.FromRgb(0xDD, 0xDD, 0xDD));
		int moved = _colLevels.Sum(l => l.Moved.Count);
		if (moved > 0)
		{
			DockPanel row = new DockPanel { Margin = new Thickness(0, 0, 0, 3) };
			Button b = new Button { Content = "Reset all", Padding = new Thickness(6, 1, 6, 1), Margin = new Thickness(6, 0, 0, 0) };
			b.Click += (_, _) => ColResetAll();
			DockPanel.SetDock(b, Dock.Right);
			row.Children.Add(b);
			row.Children.Add(new TextBlock { Text = $"{moved} moved vertices (magenta)", Foreground = fg, VerticalAlignment = VerticalAlignment.Center });
			_colList.Children.Add(row);
		}
		foreach (ColEditEntry e in _colShapes.ToList())
		{
			DockPanel row = new DockPanel { Margin = new Thickness(0, 0, 0, 3) };
			Button b = new Button { Content = "Remove", Padding = new Thickness(6, 1, 6, 1), Margin = new Thickness(6, 0, 0, 0) };
			ColEditEntry ee = e;
			b.Click += (_, _) => ColRemoveShape(ee);
			DockPanel.SetDock(b, Dock.Right);
			row.Children.Add(b);
			row.Children.Add(new TextBlock { Text = e.Name, Foreground = fg, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center });
			_colList.Children.Add(row);
		}
		if (_colList.Children.Count == 0)
		{
			_colList.Children.Add(new TextBlock { Text = "(no collision edits for this map yet)", Foreground = new SolidColorBrush(Color.FromRgb(0x90, 0x90, 0x90)) });
		}
	}

	/// <summary>design-tools pass: Collision edit settings in the docked Tool Settings panel (was a free 520x780 window). Same controls
	/// and actions; labelled fields that scrub, short section titles, explanations in tooltips.</summary>
	private void BuildColWindow()
	{
		ToolPanel w = new ToolPanel(this, SceneView, "Collision edit") { ForwardKey = e => Window_PreviewKeyDown(this, e) };
		w.Hint = "Click a triangle (Shift adds, Ctrl toggles, double-click = connected, drag = box, X-ray). W / E / R edit live. Del deletes. Right click = actions. Esc leaves.";
		w.Closed += (_, _) => { SetColMode(false); UpdateModeButtons(); };
		_colStatus = ToolUi.Note();
		Button B(string t, string tip, Action a, bool primary = false)
		{
			Button b = ToolUi.Btn(t, tip, () => { }, primary);
			b.Click += (_, _) =>
			{
				try
				{
					a();
					NoteModeAction(t, a);
				}
				catch (Exception ex)
				{
					Log.Warn("Collision edit '" + t + "' failed: " + ex);
					NoticeKit("Collision edit: '" + t + "' failed (" + ex.Message + "), see the log.");
				}
				finally
				{
					b.IsEnabled = true;
					Mouse.Capture(null);
					_overlay?.Surface.Invalidate();
				}
			};
			return b;
		}
		TextBox TB(string tip, string text = "") => new TextBox { Text = text, ToolTip = tip };
		// ---- select
		_colPick = new ComboBox { ItemsSource = new[] { "Vertex", "Triangle" }, SelectedIndex = 1, Width = 96, ToolTip = "Click picks the triangle under the cursor (its 3 vertices) / the nearest vertex" };
		_colRadiusBox = TB("Only collision within this many metres of the camera is shown and selectable", "30");
		_colRadiusBox.LostFocus += (_, _) => { _colVisDirty = true; _overlay?.Surface.Invalidate(); };
		_colRadiusBox.KeyDown += (_, ke) => { if (ke.Key == Key.Return) { _colVisDirty = true; _overlay?.Surface.Invalidate(); } };
		StackPanel selBody = new StackPanel();
		selBody.Children.Add(ToolUi.Flow(ToolUi.Label("pick"), _colPick, ToolUi.Field(_colRadiusBox, "r", "m", 1)));
		selBody.Children.Add(ToolUi.Flow(
			B("All in view", "Select every vertex within the radius that is on screen (Ctrl+A)", ColSelectAllVisible),
			B("Grow", "Add the vertices of every triangle that touches the selection (Ctrl +)", ColGrow),
			B("Clear", "Clear the selection (Esc)", () => ColSelect(Array.Empty<long>(), false, false))));
		// ---- move
		_colDx = TB("move X (metres)", "0");
		_colDy = TB("move Y (metres)", "0");
		_colDz = TB("move Z (metres)", "0");
		foreach (TextBox t in new[] { _colDx, _colDy, _colDz })
		{
			t.KeyDown += (_, ke) => { if (ke.Key == Key.Return) { ColMoveTyped(); ke.Handled = true; } };
		}
		StackPanel mvBody = new StackPanel();
		mvBody.Children.Add(ToolUi.Flow(B("Move handle (W)", "The handle sits on the selection: W move, E rotate, R scale. The collision follows live; releasing keeps it (Ctrl+Z undoes)", ColBeginMove, true)));
		mvBody.Children.Add(ToolUi.Flow(ToolUi.Axis(_colDx, "X", ToolUi.AxisX), ToolUi.Axis(_colDy, "Y", ToolUi.AxisY), ToolUi.Axis(_colDz, "Z", ToolUi.AxisZ)));
		mvBody.Children.Add(ToolUi.Flow(B("Move by", "Move the selected vertices by X Y Z metres (Enter in a field)", ColMoveTyped)));
		// ---- flatten
		_colSetY = TB("World height");
		_colSetY.KeyDown += (_, ke) => { if (ke.Key == Key.Return) { ColFlatten("y"); ke.Handled = true; } };
		StackPanel flBody = new StackPanel();
		flBody.Children.Add(ToolUi.Flow(
			B("Average Y", "Set every selected vertex to the average height of the selection", () => ColFlatten("avg")),
			B("Best-fit plane", "Project the selected vertices onto their least-squares plane (3+ vertices)", () => ColFlatten("plane"))));
		flBody.Children.Add(ToolUi.Flow(ToolUi.Field(_colSetY, "Y"),
			B("Pick Y", "Then click a surface in the scene (collision first, else render geometry): its height goes into Y", () => { _colPickY = true; NoticeKit("Click a surface in the scene to take its height."); }),
			B("Set Y", "Set every selected vertex to this height (Enter in Y)", () => ColFlatten("y"))));
		// ---- delete / reset
		StackPanel delBody = new StackPanel();
		delBody.Children.Add(ToolUi.Flow(
			B("Delete triangles", "Delete every triangle whose three vertices are selected (Del)", ColDeleteTris),
			B("Reset selected", "Put the selected vertices back where they were", ColResetSelected)));
		// ---- add
		_colBw = TB("width (metres)", "2");
		_colBh = TB("height (metres)", "2");
		_colBd = TB("depth (metres)", "0.3");
		_colByaw = TB("yaw (degrees)", "0");
		StackPanel addBody = new StackPanel();
		addBody.Children.Add(ToolUi.Flow(ToolUi.Field(_colBw, "W"), ToolUi.Field(_colBh, "H"), ToolUi.Field(_colBd, "D")));
		addBody.Children.Add(ToolUi.Flow(ToolUi.Field(_colByaw, "yaw", "°", 1)));
		addBody.Children.Add(ToolUi.Flow(
			B("Box at view centre", "A solid box in the level collision, standing on the surface under the view centre", ColAddBox, true),
			B("Quad from 4 vertices", "A 4 cm thick slab over the 4 selected vertices (order does not matter)", ColAddQuad),
			B("Box collider prop", "Places an invis-collision prop (3 x 3 x 0.1 m plate, scalable) instead: no collision-item room needed", ColAddBoxProp)));
		_colList = new StackPanel();
		StackPanel top = new StackPanel();
		top.Children.Add(_colStatus);
		top.Children.Add(ToolUi.Section("Select", "Click a triangle; Shift + click adds, Ctrl + click toggles; double-click = the whole connected surface; drag = box (box select is X-ray: it also takes vertices behind walls)", selBody));
		top.Children.Add(ToolUi.Section("Move", "Drag the handle (live, kept on release), or type an offset (magenta = moved, dotted line = where it was)", mvBody));
		top.Children.Add(ToolUi.Section("Flatten", "Flatten the selected vertices", flBody));
		top.Children.Add(ToolUi.Section("Triangles", "Delete or reset", delBody));
		top.Children.Add(ToolUi.Section("Add collision", "New collision shows green", addBody, false));
		top.Children.Add(ToolUi.Section("Edits of this map", "Saved to data/<map>-colledits.json; Undo / Redo cover all of it", _colList));
		w.Body = top;
		// Diagnostics : every press that reaches this panel is logged with its target and
		// the panel's state, so a press that never arrives (captured elsewhere) or lands on a disabled element is visible in logs\editor.log.
		w.PreviewMouseDown += (_, e) => Log.Info($"Collision panel: press on {(e.OriginalSource as FrameworkElement)?.GetType().Name ?? e.OriginalSource?.GetType().Name} (window enabled {w.IsEnabled}, panel enabled {top.IsEnabled}, hit-test {top.IsHitTestVisible}, captured by {Mouse.Captured?.GetType().Name ?? "nothing"})");
		w.Activated += (_, _) => Log.Info("Collision panel: activated");
		_colWin = w;
		ColStatus();
		RefreshColList();
	}
}
