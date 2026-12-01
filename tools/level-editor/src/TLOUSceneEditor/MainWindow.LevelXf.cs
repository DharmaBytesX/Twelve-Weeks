using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Windows.Threading;
using TLOUSceneEditor.Core;
using TLOUSceneEditor.Editing;
using TLOUSceneEditor.Viewport;

namespace TLOUSceneEditor;

/// <summary>Level objects as editable objects : select any level item (click, Ctrl+click / Ctrl+hierarchy click for more), inspector > "Enable editing", then the same
/// move handle the spawners use (W / E / R, local / global, snapping) drives the selected items' world matrices LIVE: the rendered instance moves every frame of the drag and the
/// collision triangles that belong to it (its oriented box, level_edit.py obb_of) move with it (orange overlay while dragging, then in place in the cyan collision overlay).
/// Releasing keeps the move as ONE undo step and persists a geoedits entry kind "transform" (record + 4x4 world delta) that tools/maps/geoedit.py -> level_edit.py "matrix"
/// applies to the placement record AND its phys collision.</summary>
public partial class MainWindow
{
	private bool _lxOn, _lxHooked, _lxProxy, _lxDragging;
	private List<MapItem> _lxItems = new List<MapItem>();
	private Vector3 _lxPivot;
	private readonly Dictionary<MapItem, Matrix4x4> _lxStart = new Dictionary<MapItem, Matrix4x4>();
	private Matrix4x4 _lxLiveDelta = Matrix4x4.Identity;
	private bool _lxMovedInDrag;
	// collision bookkeeping: which triangles of a level belong to which item, and which total delta the loaded collision currently reflects
	private readonly Dictionary<string, float[]> _lxColArr = new Dictionary<string, float[]>(StringComparer.OrdinalIgnoreCase);
	private readonly Dictionary<string, HashSet<int>> _lxClaimed = new Dictionary<string, HashSet<int>>(StringComparer.OrdinalIgnoreCase);
	private readonly Dictionary<MapItem, int[]> _lxColIdx = new Dictionary<MapItem, int[]>();
	private readonly Dictionary<MapItem, Matrix4x4> _lxColState = new Dictionary<MapItem, Matrix4x4>();

	private const float LxCollMargin = 0.1f;

	public bool LxEnabled => _lxOn;

	private static bool LxEditable(MapItem it) => it.RecordOffset >= 0;

	/// <summary>World delta of an item relative to the pak: Transform = BaseTransform * delta.</summary>
	private static Matrix4x4 LxTotal(MapItem it)
	{
		if (!it.Moved || !Matrix4x4.Invert(it.BaseTransform, out Matrix4x4 inv))
		{
			return Matrix4x4.Identity;
		}
		return inv * it.Transform;
	}

	private static bool LxIsIdentity(Matrix4x4 m)
	{
		Matrix4x4 d = m - Matrix4x4.Identity;
		return MathF.Abs(d.M11) + MathF.Abs(d.M12) + MathF.Abs(d.M13) + MathF.Abs(d.M14) + MathF.Abs(d.M21) + MathF.Abs(d.M22) + MathF.Abs(d.M23) + MathF.Abs(d.M24)
			+ MathF.Abs(d.M31) + MathF.Abs(d.M32) + MathF.Abs(d.M33) + MathF.Abs(d.M34) + MathF.Abs(d.M41) + MathF.Abs(d.M42) + MathF.Abs(d.M43) + MathF.Abs(d.M44) < 1E-5f;
	}

	// ------------------------------------------------------------------ switch on / off + handle

	private void LxHook()
	{
		if (_lxHooked || _viewport == null)
		{
			return;
		}
		_viewport.ProxyChanged += OnLxProxyChanged;
		_viewport.ProxyDragStarted += OnLxProxyDragStart;
		_viewport.ProxyDragEnded += OnLxProxyDragEnd;
		_viewport.MapSelectionSetChanged += () => Dispatcher.BeginInvoke(DispatcherPriority.Background, (Action)LxSync);
		_lxHooked = true;
	}

	/// <summary>Inspector "Enable editing".</summary>
	public void LxSetEnabled(bool on)
	{
		if (_viewport == null)
		{
			return;
		}
		if (on && (_geoMode || _colMode))
		{
			NoticeKit("Leave Geometry edit / Collision edit first (Esc): they use the same move handle.");
			on = false;
		}
		_lxOn = on;
		if (on)
		{
			LxHook();
			NoticeKit("Editing level objects: drag the handle (W move, E rotate, R scale; Ctrl+click adds more objects). The collision inside the object's box moves with it (orange = where it will be). Ctrl+Z undoes.");
		}
		LxSync();
	}

	private void LxEndProxy()
	{
		if (_lxProxy && _viewport != null)
		{
			_viewport.EndProxy();
			_viewport.EndCollisionFollow();
			_viewport.ProxyKeep = false;
		}
		_lxProxy = false;
		_lxDragging = false;
	}

	/// <summary>Selection / mode changed: parks the move handle on the selected editable items (or removes it).</summary>
	private void LxSync()
	{
		if (_viewport == null || _lxDragging)
		{
			return;
		}
		bool can = _lxOn && !_geoMode && !_colMode && !_viewport.DetachActive;
		List<MapItem> items = can ? _viewport.SelectedMapItems.Where(LxEditable).ToList() : new List<MapItem>();
		if (items.Count == 0)
		{
			LxEndProxy();
			_lxItems = items;
			_inspectorUnity?.RefreshMapPanel();
			return;
		}
		_lxItems = items;
		Vector3 lo = new Vector3(float.MaxValue), hi = new Vector3(float.MinValue);
		foreach (MapItem it in items)
		{
			lo = Vector3.Min(lo, it.BoundsMin);
			hi = Vector3.Max(hi, it.BoundsMax);
		}
		_lxPivot = (lo + hi) * 0.5f;
		_viewport.EndCollisionFollow();                      // orange = the collision triangles that will move with the selection (shown as soon as editing is on)
		foreach (IGrouping<string, MapItem> grp in items.GroupBy(LevelOf))
		{
			List<int> idx = new List<int>();
			foreach (MapItem it in grp)
			{
				int[]? ci = LxCollIdx(it);
				if (ci != null)
				{
					idx.AddRange(ci);
				}
			}
			if (idx.Count > 0 && idx.Count <= 120000)
			{
				_viewport.AddCollisionFollow(grp.Key, idx);
			}
		}
		if (_viewport.BeginProxy(_lxPivot))
		{
			_lxProxy = true;
			_viewport.ProxyKeep = true;
			if (_unityTool == 0)
			{
				SetUnityTool(1);
			}
		}
		_inspectorUnity?.RefreshMapPanel();
	}

	private Matrix4x4 LxProxyDelta()
	{
		_viewport!.ProxyXform(out Vector3 pos, out Quaternion rot, out Vector3 scl);
		scl = new Vector3(MathF.Abs(scl.X) < 0.01f ? 0.01f : scl.X, MathF.Abs(scl.Y) < 0.01f ? 0.01f : scl.Y, MathF.Abs(scl.Z) < 0.01f ? 0.01f : scl.Z);
		return Matrix4x4.CreateTranslation(-_lxPivot) * Matrix4x4.CreateScale(scl) * Matrix4x4.CreateFromQuaternion(Quaternion.Normalize(rot)) * Matrix4x4.CreateTranslation(pos);
	}

	private void OnLxProxyDragStart()
	{
		if (!_lxProxy || _geoMode || _colMode || _viewport == null)
		{
			return;
		}
		_lxDragging = true;
		_lxMovedInDrag = false;
		_lxStart.Clear();
		foreach (MapItem it in _lxItems)
		{
			_lxStart[it] = it.Transform;
		}
		// the collision that goes with the items is already shown (orange, LxSync): it moves with the same matrix every frame
	}

	private void OnLxProxyChanged()
	{
		if (!_lxProxy || !_lxDragging || _geoMode || _colMode || _viewport == null)
		{
			return;
		}
		Matrix4x4 d = LxProxyDelta();
		_lxLiveDelta = d;
		_lxMovedInDrag = true;
		foreach (MapItem it in _lxItems)
		{
			if (_lxStart.TryGetValue(it, out Matrix4x4 s))
			{
				_viewport.SetMapItemWorld(it, s * d);        // the mesh moves in the viewport every frame
			}
		}
		_viewport.SetCollisionFollow(d);
	}

	private void OnLxProxyDragEnd()
	{
		if (!_lxProxy || !_lxDragging)
		{
			return;
		}
		// runs from inside the gizmo's update: commit afterwards (the commit re-parks the handle)
		Dispatcher.BeginInvoke(DispatcherPriority.Background, (Action)delegate
		{
			try
			{
				LxCommitDrag();
			}
			catch (Exception ex)
			{
				Log.Warn("Level object edit: committing the drag failed: " + ex);
				_lxDragging = false;
				LxSync();
			}
		});
	}

	private void LxCommitDrag()
	{
		_lxDragging = false;
		_viewport?.EndCollisionFollow();
		if (!_lxMovedInDrag || _viewport == null)
		{
			LxSync();
			return;
		}
		_lxMovedInDrag = false;
		List<(MapItem It, Matrix4x4 Before, Matrix4x4 After)> ch = new List<(MapItem, Matrix4x4, Matrix4x4)>();
		foreach (MapItem it in _lxItems)
		{
			if (!_lxStart.TryGetValue(it, out Matrix4x4 s))
			{
				continue;
			}
			Matrix4x4.Invert(it.BaseTransform, out Matrix4x4 inv);
			ch.Add((it, inv * s, inv * it.Transform));
		}
		LxRecord(ch, ch.Count == 1 ? $"Move {ch[0].It.Name}" : $"Move {ch.Count} level objects");
	}

	/// <summary>Records `changes` (total world delta per item, before / after) as one undo step, applies them and saves the geoedits entries.</summary>
	private void LxRecord(List<(MapItem It, Matrix4x4 Before, Matrix4x4 After)> changes, string description)
	{
		changes = changes.Where(c => c.Before != c.After).ToList();
		if (changes.Count == 0)
		{
			LxSync();
			return;
		}
		LxCommand cmd = new LxCommand(this, changes, description);
		cmd.Apply();
		_document.Undo.Record(cmd);
		int coll = changes.Sum(c => LxCollIdx(c.It)?.Length ?? 0);
		NoticeKit($"{description}: {changes.Count} object(s), {coll:N0} collision triangles move with it. Saved to {System.IO.Path.GetFileName(GeoSpecPath() ?? "(not saved)")}; 'Save + apply' runs the pipeline. Ctrl+Z undoes.");
	}

	private sealed class LxCommand : IEditorCommand
	{
		private readonly MainWindow _w;
		private readonly List<(MapItem It, Matrix4x4 Before, Matrix4x4 After)> _c;

		public string Description { get; }

		public LxCommand(MainWindow w, List<(MapItem, Matrix4x4, Matrix4x4)> c, string description)
		{
			_w = w; _c = c; Description = description;
		}

		public void Apply() => Put(true);

		public void Revert() => Put(false);

		private void Put(bool after)
		{
			foreach (var (it, b, a) in _c)
			{
				Matrix4x4 m = after ? a : b;
				_w.LxSetState(it, m);
				_w.LxStoreEntry(it, m);
			}
			_w.SaveGeoEdits();
			_w.RefreshGeoList();
			_w.LxSync();
		}
	}

	// ------------------------------------------------------------------ item state + collision

	/// <summary>Puts the item (render + loaded collision) at BaseTransform * total.</summary>
	private void LxSetState(MapItem it, Matrix4x4 total)
	{
		_viewport?.SetMapItemWorld(it, it.BaseTransform * total);
		LxSyncCollision(it, total);
	}

	/// <summary>The collision triangles of the item (by its box at the pak's pose; computed once per loaded collision array). null = collision not loaded yet.</summary>
	private int[]? LxCollIdx(MapItem it)
	{
		var ct = _viewport?.CollisionOf(LevelOf(it));
		if (_viewport == null || !ct.HasValue)
		{
			return null;
		}
		string lv = LevelOf(it);
		if (!_lxColArr.TryGetValue(lv, out float[]? arr) || !ReferenceEquals(arr, ct.Value.Tris))
		{
			_lxColArr[lv] = ct.Value.Tris;                 // a freshly loaded array is the pak's original again
			_lxClaimed[lv] = new HashSet<int>();
			foreach (MapItem o in _lxColIdx.Keys.Where(k => LevelOf(k) == lv).ToList())
			{
				_lxColIdx.Remove(o);
				_lxColState.Remove(o);
			}
		}
		if (!_lxColIdx.TryGetValue(it, out int[]? idx))
		{
			Matrix4x4 cs = _lxColState.TryGetValue(it, out Matrix4x4 c0) ? c0 : Matrix4x4.Identity;
			idx = _viewport.CollisionInsideItem(lv, it, it.BaseTransform * cs, LxCollMargin, _lxClaimed[lv]).ToArray();
			foreach (int i in idx)
			{
				_lxClaimed[lv].Add(i);
			}
			_lxColIdx[it] = idx;
		}
		return idx;
	}

	private void LxSyncCollision(MapItem it, Matrix4x4 total)
	{
		int[]? idx = LxCollIdx(it);
		if (idx == null || _viewport == null)
		{
			return;
		}
		Matrix4x4 cs = _lxColState.TryGetValue(it, out Matrix4x4 c0) ? c0 : Matrix4x4.Identity;
		if (cs == total)
		{
			return;
		}
		if (idx.Length > 0 && Matrix4x4.Invert(cs, out Matrix4x4 inv))
		{
			_viewport.TransformCollisionTris(LevelOf(it), idx, inv * total);
		}
		_lxColState[it] = total;
	}

	/// <summary>The collision of `level` just arrived: moved items' collision follows now.</summary>
	private void LxCollisionLoaded(string level)
	{
		if (_viewport == null)
		{
			return;
		}
		foreach (MapItem it in _viewport.MapItems.Where(i => i.Moved && string.Equals(LevelOf(i), level, StringComparison.OrdinalIgnoreCase)).ToList())
		{
			LxSyncCollision(it, LxTotal(it));
		}
	}

	/// <summary>Writes / updates / removes the geoedits "transform" entry of the item.</summary>
	private void LxStoreEntry(MapItem it, Matrix4x4 total)
	{
		string level = LevelOf(it);
		string rec = "0x" + it.RecordOffset.ToString("x");
		GeoEditEntry? g = _geoEdits.FirstOrDefault(e => e.Kind == "transform" && e.Level == level && e.Record == rec);
		if (LxIsIdentity(total))
		{
			if (g != null)
			{
				_geoEdits.Remove(g);
			}
			return;
		}
		if (g == null)
		{
			var (lo, hi) = _viewport!.MapItemLocalBounds(it);
			Vector3 wlo = new Vector3(float.MaxValue), whi = new Vector3(float.MinValue);
			for (int c = 0; c < 8; c++)
			{
				Vector3 w = Vector3.Transform(new Vector3((c & 1) == 0 ? lo.X : hi.X, (c & 2) == 0 ? lo.Y : hi.Y, (c & 4) == 0 ? lo.Z : hi.Z), it.BaseTransform);
				wlo = Vector3.Min(wlo, w);
				whi = Vector3.Max(whi, w);
			}
			g = new GeoEditEntry
			{
				Kind = "transform", Level = level, Record = rec, Asset = it.BaseName, Name = it.Name + " (transform)", Collision = "follow",
				Box = new[] { wlo.X, wlo.Y, wlo.Z, whi.X, whi.Y, whi.Z }
			};
			_geoEdits.Add(g);
		}
		g.DeltaMatrix = total;
		g.CollisionTriangles = LxCollIdx(it)?.Length ?? 0;
		g.Active = true;
	}

	/// <summary>Called by ApplyOne: a saved "transform" entry is applied to (apply = true) or taken off (false) the viewport item.</summary>
	private void LxApplyEntry(GeoEditEntry g, bool apply)
	{
		if (_viewport == null)
		{
			return;
		}
		MapItem? it = _viewport.MapItems.FirstOrDefault(i => LevelOf(i) == g.Level && "0x" + i.RecordOffset.ToString("x") == g.Record);
		if (it == null)
		{
			return;
		}
		LxSetState(it, apply ? g.DeltaMatrix : Matrix4x4.Identity);
	}

	// ------------------------------------------------------------------ inspector hooks

	/// <summary>Typed values: puts the primary item at `world` (single selection) as one undo step.</summary>
	public void LxSetWorld(MapItem it, Matrix4x4 world)
	{
		if (!LxEditable(it) || !Matrix4x4.Invert(it.BaseTransform, out Matrix4x4 inv))
		{
			return;
		}
		LxRecord(new List<(MapItem, Matrix4x4, Matrix4x4)> { (it, LxTotal(it), inv * world) }, $"Edit {it.Name}");
	}

	/// <summary>Typed values / buttons: a world delta about the shared pivot for every selected editable item, one undo step.</summary>
	public void LxApplyDelta(Matrix4x4 delta)
	{
		List<(MapItem, Matrix4x4, Matrix4x4)> ch = new List<(MapItem, Matrix4x4, Matrix4x4)>();
		foreach (MapItem it in (_viewport?.SelectedMapItems ?? new List<MapItem>()).Where(LxEditable))
		{
			Matrix4x4.Invert(it.BaseTransform, out Matrix4x4 inv);
			ch.Add((it, LxTotal(it), inv * it.Transform * delta));
		}
		LxRecord(ch, ch.Count == 1 ? $"Edit {ch[0].Item1.Name}" : $"Edit {ch.Count} level objects");
	}

	public void LxRevert()
	{
		List<(MapItem, Matrix4x4, Matrix4x4)> ch = (_viewport?.SelectedMapItems ?? new List<MapItem>()).Where(i => LxEditable(i) && i.Moved).Select(i => (i, LxTotal(i), Matrix4x4.Identity)).ToList();
		LxRecord(ch, "Reset level object transform");
	}

	public Vector3 LxPivotOf(IEnumerable<MapItem> items)
	{
		Vector3 lo = new Vector3(float.MaxValue), hi = new Vector3(float.MinValue);
		foreach (MapItem it in items)
		{
			lo = Vector3.Min(lo, it.BoundsMin);
			hi = Vector3.Max(hi, it.BoundsMax);
		}
		return (lo + hi) * 0.5f;
	}

	public int LxCollisionCount(IEnumerable<MapItem> items) => items.Where(LxEditable).Sum(i => LxCollIdx(i)?.Length ?? 0);

	public bool LxCollisionLoadedFor(MapItem it) => _viewport?.CollisionOf(LevelOf(it)).HasValue == true;
}
