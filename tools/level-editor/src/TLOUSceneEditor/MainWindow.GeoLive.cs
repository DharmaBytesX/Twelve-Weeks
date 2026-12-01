using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using TLOUSceneEditor.Core;
using TLOUSceneEditor.Editing;
using TLOUSceneEditor.Viewport;
using NVec = System.Numerics.Vector3;
using NQuat = System.Numerics.Quaternion;

namespace TLOUSceneEditor;

/// <summary>Geometry edit, (same model as Collision edit): click selects a triangle (Ctrl or Shift + click toggles more faces, double-click = the connected surface), the move handle sits on the
/// selection and W / E / R move / rotate / scale it with a live viewport preview (optional soft falloff), releasing the handle saves ONE morph entry (one undo step).
/// A pure move without falloff is a "translate" entry, everything else a "displace" entry (the same format Snow Stitch writes).</summary>
public partial class MainWindow
{
	private bool _gxHooked, _gxMoving, _gxDragging, _gxXfOn, _gxDirty, _gxStale;
	private NVec _gxPivot, _gxPos, _gxScl = NVec.One;
	private NQuat _gxRot = NQuat.Identity;
	private int[] _gxVerts = Array.Empty<int>();            // affected vertices of the selected mesh (weight > 0)
	private float[] _gxW = Array.Empty<float>();
	private NVec[] _gxBase = Array.Empty<NVec>();           // their world positions before this gesture
	private int _gxSelCount;                                // how many of them are fully selected (weight 1)
	private Dictionary<int, NVec>? _geoLive;                // LOCAL positions of the moving vertices (drawn by RefreshGeoItem)
	private MapItem? _geoLiveItem;
	private MeshData? _geoLiveMesh;
	private System.Windows.Controls.Slider? _gxSoft;
	private DispatcherTimer? _gxTimer;
	private bool _gxPressHadDrag;
	private long _gxHoverTick;
	private (MapItem I, MeshData M, int T)? _gxHover;
	private bool _stArmed;                                  // Snow Stitch: the next two clicks on a mesh choose A and B

	private void GeoLiveHook(bool on)
	{
		if (_viewport == null)
		{
			return;
		}
		if (on && !_gxHooked)
		{
			_viewport.ProxyChanged += OnGeoProxyChanged;
			_viewport.ProxyDragStarted += OnGeoProxyDragStart;
			_viewport.ProxyDragEnded += OnGeoProxyDragEnd;
			_viewport.ProxyModal = true;
			_gxTimer ??= new DispatcherTimer(TimeSpan.FromMilliseconds(70), DispatcherPriority.Background, (_, _) => GeoLiveTick(), Dispatcher);
			_gxTimer.Start();
			_gxHooked = true;
		}
		else if (!on && _gxHooked)
		{
			_viewport.ProxyChanged -= OnGeoProxyChanged;
			_viewport.ProxyDragStarted -= OnGeoProxyDragStart;
			_viewport.ProxyDragEnded -= OnGeoProxyDragEnd;
			_viewport.ProxyModal = false;
			_gxTimer?.Stop();
			_gxHooked = false;
			GeoLiveEndProxy();
			_viewport.ClearGeoHover();
			_gxHover = null;
		}
	}

	private void GeoLiveEndProxy()
	{
		if (_gxMoving && !_colMode)
		{
			_viewport?.EndProxy();
		}
		_gxMoving = false;
		_gxXfOn = false;
		_gxDragging = false;
		_geoLive = null;
	}

	private NVec GeoXform(NVec p) => _gxPos + NVec.Transform(_gxScl * (p - _gxPivot), _gxRot);

	/// <summary>Selection changed (or the edits under it did): recomputes the affected vertices + weights and parks the handle on the selection.</summary>
	private void GeoLiveSync()
	{
		if (!_geoMode || _viewport == null || !_gxHooked || _gxDragging || _colMode)
		{
			return;
		}
		GeoLiveClearPreview();
		_gxXfOn = false;
		if (_geoItem == null || _geoMesh == null || _geoSel.Count == 0 || _viewport.DetachActive || GeoSelectionProblem() != null)
		{
			GeoLiveEndProxy();
			return;
		}
		MapItem it = _geoItem;
		MeshData m = _geoMesh;
		NVec[] W = CurrentWorld(it, m);
		List<int> sel = GeoSelVerts(_mvBorder?.IsChecked != false);
		if (sel.Count == 0)
		{
			GeoLiveEndProxy();
			return;
		}
		float R = (float)(_gxSoft?.Value ?? 0);
		List<int> verts = new List<int>(sel);
		List<float> wts = new List<float>(sel.Select(_ => 1f));
		if (R > 0.01f)
		{
			Dictionary<(int, int, int), List<int>> grid = new Dictionary<(int, int, int), List<int>>();
			foreach (int v in sel)
			{
				var key = ((int)MathF.Floor(W[v].X / R), (int)MathF.Floor(W[v].Y / R), (int)MathF.Floor(W[v].Z / R));
				if (!grid.TryGetValue(key, out List<int>? l))
				{
					grid[key] = l = new List<int>();
				}
				l.Add(v);
			}
			HashSet<int> selSet = new HashSet<int>(sel);
			for (int v = 0; v < W.Length; v++)
			{
				if (selSet.Contains(v))
				{
					continue;
				}
				int cx = (int)MathF.Floor(W[v].X / R), cy = (int)MathF.Floor(W[v].Y / R), cz = (int)MathF.Floor(W[v].Z / R);
				float best = float.MaxValue;
				for (int dx = -1; dx <= 1; dx++)
				{
					for (int dy = -1; dy <= 1; dy++)
					{
						for (int dz = -1; dz <= 1; dz++)
						{
							if (grid.TryGetValue((cx + dx, cy + dy, cz + dz), out List<int>? l))
							{
								foreach (int s in l)
								{
									best = MathF.Min(best, NVec.DistanceSquared(W[s], W[v]));
								}
							}
						}
					}
				}
				if (best < R * R)
				{
					float t = 1f - MathF.Sqrt(best) / R;
					verts.Add(v);
					wts.Add(t * t * (3f - 2f * t));
				}
			}
		}
		_gxVerts = verts.ToArray();
		_gxW = wts.ToArray();
		_gxSelCount = sel.Count;
		_gxBase = _gxVerts.Select(v => W[v]).ToArray();
		NVec c = NVec.Zero;
		for (int i = 0; i < _gxSelCount; i++)
		{
			c += _gxBase[i];
		}
		c /= _gxSelCount;
		_gxPivot = c;
		_gxPos = c;
		_gxRot = NQuat.Identity;
		_gxScl = NVec.One;
		if (_gxMoving && _viewport.ProxyActive)
		{
			_viewport.ResetProxy(c);
		}
		else if (_viewport.BeginProxy(c))
		{
			_gxMoving = true;
			if (_unityTool == 0)
			{
				SetUnityTool(1);
			}
		}
	}

	private void OnGeoProxyDragStart()
	{
		if (!_geoMode || !_gxMoving)
		{
			return;
		}
		_gxPressHadDrag = true;
		_gxDragging = true;
		_gxXfOn = false;
	}

	private void OnGeoProxyChanged()
	{
		if (!_geoMode || !_gxMoving || !_gxDragging || _viewport == null || _geoItem == null || _geoMesh == null)
		{
			return;
		}
		_viewport.ProxyXform(out NVec pos, out NQuat rot, out NVec scl);
		_gxPos = pos;
		_gxRot = rot;
		_gxScl = scl;
		_gxXfOn = true;
		if (!System.Numerics.Matrix4x4.Invert(_geoItem.Transform, out System.Numerics.Matrix4x4 invT))
		{
			return;
		}
		Dictionary<int, NVec> live = new Dictionary<int, NVec>(_gxVerts.Length);
		for (int i = 0; i < _gxVerts.Length; i++)
		{
			NVec b = _gxBase[i];
			NVec nw = b + (GeoXform(b) - b) * _gxW[i];
			live[_gxVerts[i]] = NVec.Transform(nw, invT);
		}
		_geoLive = live;
		_geoLiveItem = _geoItem;
		_geoLiveMesh = _geoMesh;
		_gxDirty = true;
		_viewport.ShowGeoHighlight(_geoItem, _geoMesh, _geoSel, live);      // every frame: the selection itself follows the handle
	}

	/// <summary>Throttled redraw of the real (merged) mesh with the live positions, so the falloff and the neighbours show too.</summary>
	private void GeoLiveTick()
	{
		if (_gxDirty && _geoLive != null && _geoLiveItem != null)
		{
			_gxDirty = false;
			RefreshGeoItem(_geoLiveItem, null);
		}
	}

	private void OnGeoProxyDragEnd()
	{
		if (!_geoMode || !_gxMoving)
		{
			return;
		}
		_gxDragging = false;
		// runs after the gizmo's own drag-end bookkeeping (this callback fires from inside Gizmo.Update); the commit re-parks the handle
		Dispatcher.BeginInvoke(DispatcherPriority.Background, (Action)delegate
		{
			try
			{
				GeoLiveCommit();
			}
			catch (Exception ex)
			{
				_gxXfOn = false;
				_geoLive = null;
				Log.Warn("Geometry edit: committing the drag failed: " + ex);
				GeoLiveAfter();
			}
		});
	}

	/// <summary>Keeps what the handle did as one morph entry + one undo step.</summary>
	private void GeoLiveCommit()
	{
		if (!_gxXfOn || _geoItem == null || _geoMesh == null || _viewport == null)
		{
			_gxXfOn = false;
			_geoLive = null;
			GeoLiveAfter();
			return;
		}
		MapItem it = _geoItem;
		MeshData mesh = _geoMesh;
		_gxXfOn = false;
		NVec[] nw = new NVec[_gxVerts.Length];
		float maxMove = 0;
		for (int i = 0; i < nw.Length; i++)
		{
			nw[i] = _gxBase[i] + (GeoXform(_gxBase[i]) - _gxBase[i]) * _gxW[i];
			maxMove = MathF.Max(maxMove, (nw[i] - _gxBase[i]).Length());
		}
		_geoLive = null;
		if (maxMove < 1e-4f)
		{
			RefreshGeoItem(it, null);
			GeoLiveAfter();
			return;
		}
		bool pureMove = _gxSelCount == _gxVerts.Length && MathF.Abs(MathF.Abs(_gxRot.W) - 1f) < 1e-5f && (_gxScl - NVec.One).Length() < 1e-4f;
		GeoEditEntry g = new GeoEditEntry { Kind = "morph", Version = 1, Level = LevelOf(it), Asset = it.BaseName, Mesh = mesh.Name, Collision = (string?)_mvColl?.SelectedItem ?? "match" };
		if (pureMove)
		{
			NVec d = _gxPos - _gxPivot;
			g.Op = "translate";
			g.Delta = new[] { d.X, d.Y, d.Z };
			g.Verts = _gxVerts.Take(_gxSelCount).OrderBy(v => v).ToList();
			g.Box = VertBox(mesh, g.Verts, it.Transform, 0.01f);
		}
		else
		{
			// "displace": welded corners of the triangles around the moved vertices with their per-vertex move (level_morph.displace_fn)
			NVec[] W = CurrentWorld(it, mesh);
			(NVec[] U, int[] map) = SnowStitch.WeldPositions(W);
			NVec[] delta = new NVec[U.Length];
			for (int i = 0; i < _gxVerts.Length; i++)
			{
				delta[map[_gxVerts[i]]] = nw[i] - _gxBase[i];
			}
			StitchSide side = new StitchSide { U = U, T = SnowStitch.WeldTris(mesh, map), Delta = delta };
			GeoEditEntry? e = SnowStitch.MakeEntry("tmp", LevelOf(it), it.BaseName, mesh.Name, W, side, new StitchParams());
			if (e == null)
			{
				RefreshGeoItem(it, null);
				GeoLiveAfter();
				return;
			}
			e.Collision = g.Collision;
			g = e;
			g.Op = "displace";
		}
		g.Check = GeoEditStore.CheckPoints(mesh, g.Verts, it.Transform);
		g.Name = $"{it.BaseName} {(pureMove ? "translate" : "displace")} {_geoEdits.Count(x => x.Kind == "morph" && x.Asset == it.BaseName) + 1}";
		var ct = _viewport.CollisionOf(g.Level);
		g.CollisionTriangles = ct.HasValue ? GeoEditStore.CollisionInside(ct.Value.Tris, ct.Value.Count, g.Box).Count : 0;
		GeoRemoveCommand cmd = new GeoRemoveCommand(this, g, fresh: true, active: true, $"Morph {g.Name}");
		cmd.Apply();
		_document.Undo.Record(cmd);
		NoticeKit($"{g.Name}: {g.Verts.Count} vertices{(pureMove ? "" : " (displace)")}. Saved; Ctrl+Z undoes it. 'Save + apply' in the Map check runs the pipeline.");
		GeoLiveAfter();
	}

	private void GeoLiveAfter()
	{
		_gxStale = true;
		GeoShow();       // redraws the highlight at the (new) positions and re-parks the handle
		_gxStale = false;
	}

	/// <summary>Called by undo / redo of a geometry command: the base positions under the selection changed.</summary>
	private void GeoLiveEditsChanged()
	{
		if (_geoMode && _gxHooked && _geoItem != null && _geoSel.Count > 0 && !_gxDragging)
		{
			GeoShow();
		}
	}

	// ------------------------------------------------------------------ flood fill + hover

	/// <summary>Triangles connected to t0 over shared (welded) edges, each step within 12 degrees of the neighbour and 30 degrees of the start.</summary>
	private HashSet<int> GeoFlood(MeshData m, int t0)
	{
		GeoTopo topo = GeoTopo.Of(m);
		float cosStep = MathF.Cos(12f * MathF.PI / 180f), cosSeed = MathF.Cos(30f * MathF.PI / 180f);
		HashSet<int> seen = new HashSet<int> { t0 };
		Queue<int> q = new Queue<int>();
		q.Enqueue(t0);
		NVec n0 = topo.Normal[t0];
		while (q.Count > 0 && seen.Count < 60000)
		{
			int t = q.Dequeue();
			int[] w = { topo.Weld[m.Indices[3 * t]], topo.Weld[m.Indices[3 * t + 1]], topo.Weld[m.Indices[3 * t + 2]] };
			foreach (int wv in w)
			{
				foreach (int u in topo.VertTris[wv])
				{
					if (seen.Contains(u) || m.Indices[3 * u] == m.Indices[3 * u + 1])
					{
						continue;
					}
					int shared = 0;
					for (int k = 0; k < 3; k++)
					{
						int wu = topo.Weld[m.Indices[3 * u + k]];
						if (wu == w[0] || wu == w[1] || wu == w[2])
						{
							shared++;
						}
					}
					if (shared < 2)
					{
						continue;
					}
					if (MathF.Abs(NVec.Dot(topo.Normal[u], topo.Normal[t])) < cosStep || MathF.Abs(NVec.Dot(topo.Normal[u], n0)) < cosSeed)
					{
						continue;
					}
					seen.Add(u);
					q.Enqueue(u);
				}
			}
		}
		return seen;
	}

	private void GeoHoverAt(Point p)
	{
		if (_viewport == null || !_geoMode || _viewport.IsDragging || _viewport.DetachActive)
		{
			return;
		}
		long now = Environment.TickCount64;
		if (now - _gxHoverTick < 70)
		{
			return;
		}
		_gxHoverTick = now;
		var hit = _viewport.PickTriangle((int)p.X, (int)p.Y);
		if (hit.HasValue == _gxHover.HasValue && (!hit.HasValue || (ReferenceEquals(hit.Value.Mesh, _gxHover!.Value.M) && hit.Value.Tri == _gxHover.Value.T)))
		{
			return;
		}
		_gxHover = hit.HasValue ? (hit.Value.Item, hit.Value.Mesh, hit.Value.Tri) : null;
		if (hit.HasValue)
		{
			_viewport.ShowGeoHover(hit.Value.Item, hit.Value.Mesh, hit.Value.Tri);
		}
		else
		{
			_viewport.ClearGeoHover();
		}
	}

	// ------------------------------------------------------------------ flatten preview + stitch click-pick

	/// <summary>Live Flatten: while Y is typed (or picked) the selection is drawn flat; 'Flatten selection to Y' keeps it.</summary>
	private void GeoFlattenPreview()
	{
		if (_geoItem == null || _geoMesh == null || _geoSel.Count == 0 || _gxDragging)
		{
			return;
		}
		if (!TryF(_mvY, out float y) || GeoSelectionProblem() != null || !System.Numerics.Matrix4x4.Invert(_geoItem.Transform, out System.Numerics.Matrix4x4 invT))
		{
			return;
		}
		NVec[] W = CurrentWorld(_geoItem, _geoMesh);
		Dictionary<int, NVec> live = new Dictionary<int, NVec>();
		foreach (int v in GeoSelVerts(_mvBorder?.IsChecked != false))
		{
			live[v] = NVec.Transform(new NVec(W[v].X, y, W[v].Z), invT);
		}
		_geoLive = live;
		_geoLiveItem = _geoItem;
		_geoLiveMesh = _geoMesh;
		_gxDirty = true;
	}

	/// <summary>Stitch armed: a click on a mesh chooses A, the next one B (replaces 'Use selection as A / B').</summary>
	private bool GeoStitchClick(Point p)
	{
		if (!_stArmed || _viewport == null)
		{
			return false;
		}
		var hit = _viewport.PickTriangle((int)p.X, (int)p.Y);
		if (hit == null)
		{
			return true;
		}
		_geoItem = hit.Value.Item;
		_geoMesh = hit.Value.Mesh;
		_geoSel = GeoTopo.Of(_geoMesh).IslandOf(hit.Value.Tri);
		string? prob = GeoSelectionProblem();
		if (prob != null)
		{
			NoticeKit(prob);
			return true;
		}
		bool a = _stA == null || (_stA != null && _stB != null);
		if (a)
		{
			_stA = _geoItem; _stMeshA = _geoMesh; _stB = null; _stMeshB = null;
			NoticeKit($"Stitch A = {_stA.BaseName}. Click mesh B.");
		}
		else
		{
			_stB = _geoItem; _stMeshB = _geoMesh;
			_stArmed = false;
			NoticeKit($"Stitch B = {_stB.BaseName}. Adjust the sliders (live preview), then press Stitch.");
		}
		GeoClear();
		StitchPreviewUpdate();
		return true;
	}
}
