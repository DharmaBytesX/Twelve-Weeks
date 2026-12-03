using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using TLOUSceneEditor.Core;
using TLOUSceneEditor.Unity;
using TLOUSceneEditor.Viewport;
using NVec = System.Numerics.Vector3;
using NMat = System.Numerics.Matrix4x4;

namespace TLOUSceneEditor;

/// <summary>
/// Prefab editor: choose the objects of a prefab (Object mode), then pick faces, edges or vertices like in Blender's Edit mode (box, lasso,
/// brush; 1 2 3, A, L, Ctrl +/-, X ...), cut off what does not belong, save. What is on the screen is what is saved: the spec lists the objects
/// and the faces taken out (tools/maps/prefab_level.py "items"); the far copies, shadows and collision follow in the extract.
/// The panel and saving are in MainWindow.PrefabPanel.cs.
/// </summary>
public partial class MainWindow
{
	private enum PxTool
	{
		Box,
		Lasso,
		Circle
	}

	private sealed class PxSnap
	{
		public List<MapItem> Items = new List<MapItem>();
		public PrefabState? State;
		public bool Edit;
	}

	private bool _pxMode, _pxEdit, _pxXray, _pxIsolate, _pxTrack, _pxPickPivot;
	private PxTool _pxTool = PxTool.Box;
	private int _pxHow;                                        // what a drag does: 0 new, 1 add, 2 take away (Shift / Ctrl override)
	private double _pxRadius = 30;
	private int _pxLastFace = -1;
	private List<MapItem> _pxItems = new List<MapItem>();      // the objects of the prefab
	private PrefabState? _px;                                  // their faces
	private readonly List<PxSnap> _pxUndo = new List<PxSnap>(), _pxRedo = new List<PxSnap>();
	private readonly HashSet<MapItem> _pxTouched = new HashSet<MapItem>();   // redrawn without their cut / hidden faces
	private readonly Dictionary<MapItem, int> _pxDrawn = new Dictionary<MapItem, int>();
	private readonly List<MapItem> _pxHiddenByIsolate = new List<MapItem>();
	private Point _pxDown, _pxMouse;
	private readonly List<Point> _pxLasso = new List<Point>();
	private Point? _pxCircleLast;
	private NVec? _pxPivotAt;

	// picture of the faces under the overlay
	private readonly PrefabRaster _pxR = new PrefabRaster();
	private double _pxScale;
	private bool _pxNeedRaster = true, _pxNeedCompose = true;
	private (NVec, NVec, double, double, float) _pxSig;
	private DateTime _pxMovedAt = DateTime.MinValue;
	private WriteableBitmap? _pxBmp;
	private int[] _pxPix = Array.Empty<int>();
	private DispatcherTimer? _pxSettle;
	private readonly ConditionalWeakTable<MapItem, PxWorld> _pxWorlds = new ConditionalWeakTable<MapItem, PxWorld>();
	private readonly ConditionalWeakTable<MeshData, int[]> _pxIdx = new ConditionalWeakTable<MeshData, int[]>();

	private sealed class PxWorld
	{
		public NMat At;
		public Dictionary<MeshData, NVec[]> V = new Dictionary<MeshData, NVec[]>();
	}

	// ------------------------------------------------------------------ open / close

	/// <summary>Opens the Prefab editor; `start` (a level object) brings its parts along, null keeps what was there.</summary>
	private void PxOpen(MapItem? start)
	{
		if (_viewport == null)
		{
			return;
		}
		if (_viewport.MapItems.Count == 0)
		{
			NoticeKit("Prefab editor: open a map first.");
			return;
		}
		if (_geoMode)
		{
			_geoWin?.Close();
		}
		if (_colMode)
		{
			SetColMode(false);
		}
		if (_edgeMode)
		{
			SetEdgeMode(false);
		}
		AttachMapKit();
		if (!_pxMode)
		{
			_pxMode = true;
			LxEndProxy();
			_viewport.MapItemsCleared -= PxMapGone;
			_viewport.MapItemsCleared += PxMapGone;
			if (_kit != null)
			{
				_kit.Extra = PxDraw;
			}
		}
		_document.SelectMany(new List<Spawner>());
		if (start != null)
		{
			PxPush();
			PxIsolate(false);
			_px = null;
			_pxLoaded = "";
			_pxEdit = false;
			_pxPivotAt = null;
			PxSetItems(PxGroup(start), 0);
			PxAutoMerged();
		}
		_viewport.SetMapItems(new List<MapItem>());
		PxBuildPanel();
		PxChanged();
		Dispatcher.BeginInvoke((Action)UpdateModeButtons);
	}

	private void PxMapGone()
	{
		_pxTouched.Clear();
		_pxDrawn.Clear();
		_pxHiddenByIsolate.Clear();
		_pxItems = new List<MapItem>();
		_px = null;
		_pxEdit = false;
		_pxIsolate = false;
		_pxUndo.Clear();
		_pxRedo.Clear();
		Dispatcher.BeginInvoke((Action)(() => _pxWin?.Close()));
	}

	private void PxClose()
	{
		if (!_pxMode)
		{
			return;
		}
		_pxMode = false;
		_pxPickPivot = false;
		_pxSettle?.Stop();
		if (_pxTrack)
		{
			PxEndDrag();
		}
		PxIsolate(false);
		foreach (MapItem it in _pxTouched.ToList())
		{
			RefreshGeoItem(it, null);      // the level as the map's own edits show it
		}
		_pxTouched.Clear();
		_pxDrawn.Clear();
		if (_kit != null)
		{
			_kit.Extra = null;
			_kit.Lasso = new List<Point>();
		}
		if (_overlay != null)
		{
			_overlay.Surface.Marquee = null;
			_overlay.Surface.Invalidate();
		}
		Dispatcher.BeginInvoke(DispatcherPriority.Background, (Action)LxSync);
		Dispatcher.BeginInvoke((Action)UpdateModeButtons);
	}

	// ------------------------------------------------------------------ state

	/// <summary>The faces of the chosen objects; picks and cuts are kept when objects come or go.</summary>
	private PrefabState PxState()
	{
		if (_px != null && _px.M.Items.SequenceEqual(_pxItems))
		{
			return _px;
		}
		PrefabState? old = _px;
		PrefabState s = new PrefabState(new PrefabModel(_pxItems)) { Mode = old?.Mode ?? PrefabElement.Face };
		if (old != null)
		{
			Dictionary<(MapItem, MeshData), PrefabModel.Range> was = new Dictionary<(MapItem, MeshData), PrefabModel.Range>();
			foreach (PrefabModel.Range r in old.M.Ranges)
			{
				was[(r.Item, r.Mesh)] = r;
			}
			foreach (PrefabModel.Range r in s.M.Ranges)
			{
				if (was.TryGetValue((r.Item, r.Mesh), out PrefabModel.Range? o) && o.Count == r.Count)
				{
					Array.Copy(old.Cut, o.First, s.Cut, r.First, r.Count);
					Array.Copy(old.Hide, o.First, s.Hide, r.First, r.Count);
					Array.Copy(old.Sel, o.First, s.Sel, r.First, r.Count);
				}
			}
			s.FromFaces();
		}
		_px = s;
		_pxLastFace = -1;
		return s;
	}

	private PxSnap PxSnapNow() => new PxSnap { Items = _pxItems.ToList(), State = _px?.Clone(), Edit = _pxEdit };

	private void PxPush()
	{
		_pxUndo.Add(PxSnapNow());
		if (_pxUndo.Count > 40)
		{
			_pxUndo.RemoveAt(0);
		}
		_pxRedo.Clear();
	}

	private void PxUndoRedo(bool undo)
	{
		List<PxSnap> from = undo ? _pxUndo : _pxRedo, to = undo ? _pxRedo : _pxUndo;
		if (from.Count == 0)
		{
			NoticeKit(undo ? "Nothing to undo." : "Nothing to redo.");
			return;
		}
		to.Add(PxSnapNow());
		PxSnap s = from[^1];
		from.RemoveAt(from.Count - 1);
		_pxItems = s.Items.ToList();
		_px = s.State;
		_pxEdit = s.Edit && _pxItems.Count > 0;
		_pxLastFace = -1;
		PxRedraw3D();
		PxChanged();
	}

	/// <summary>Something about the prefab changed: overlay and panel follow.</summary>
	private void PxChanged()
	{
		_pxNeedRaster = true;
		PxSelChanged();
	}

	private void PxSelChanged()
	{
		_pxNeedCompose = true;
		PxPanelSync();
		_overlay?.Surface.Invalidate();
	}

	/// <summary>The 3D scene shows the objects without their cut and hidden faces.</summary>
	private void PxRedraw3D()
	{
		if (_viewport == null)
		{
			return;
		}
		Dictionary<MapItem, Dictionary<MeshData, HashSet<int>>> gone = new Dictionary<MapItem, Dictionary<MeshData, HashSet<int>>>();
		if (_px != null)
		{
			HashSet<MapItem> mine = _pxItems.ToHashSet();
			foreach (PrefabModel.Range r in _px.M.Ranges)
			{
				if (!mine.Contains(r.Item) || (PxIsMerged(r.Item) && !_pxIsolate))
				{
					continue;      // taken out of the prefab: whole again; a shared mesh of the whole level stays drawn around the prefab
				}
				for (int t = 0; t < r.Count; t++)
				{
					if (_px.Cut[r.First + t] || _px.Hide[r.First + t])
					{
						if (!gone.TryGetValue(r.Item, out var d))
						{
							gone[r.Item] = d = new Dictionary<MeshData, HashSet<int>>();
						}
						if (!d.TryGetValue(r.Mesh, out HashSet<int>? h))
						{
							d[r.Mesh] = h = new HashSet<int>();
						}
						h.Add(t);
					}
				}
			}
		}
		foreach (MapItem it in gone.Keys.Union(_pxTouched).ToList())
		{
			int sig = 0;
			if (gone.TryGetValue(it, out var d))
			{
				HashCode hc = default;
				foreach (KeyValuePair<MeshData, HashSet<int>> kv in d)
				{
					hc.Add(RuntimeHelpers.GetHashCode(kv.Key));
					int x = 0;
					foreach (int t in kv.Value)
					{
						x ^= (int)((uint)(t + 1) * 2654435761u);
					}
					hc.Add(x);
					hc.Add(kv.Value.Count);
				}
				sig = hc.ToHashCode() | 1;
			}
			if (_pxDrawn.TryGetValue(it, out int was) && was == sig)
			{
				continue;
			}
			_pxDrawn[it] = sig;
			try
			{
				if (sig == 0)
				{
					_pxTouched.Remove(it);
					RefreshGeoItem(it, null);
				}
				else
				{
					_pxTouched.Add(it);
					_viewport.RebuildItemWithout(it, d!);
				}
			}
			catch (Exception ex)
			{
				Log.Warn($"Prefab editor: redrawing {it.Name} failed: {ex.Message}");
			}
		}
	}

	private void PxIsolate(bool on)
	{
		if (_viewport == null)
		{
			return;
		}
		foreach (MapItem it in _pxHiddenByIsolate)
		{
			_viewport.SetMapItemHidden(it, false);
		}
		_pxHiddenByIsolate.Clear();
		_pxIsolate = on && _pxItems.Count > 0;
		if (_pxIsolate)
		{
			HashSet<MapItem> keep = _pxItems.ToHashSet();
			foreach (MapItem it in _viewport.MapItems)
			{
				if (!it.Hidden && !keep.Contains(it))
				{
					_viewport.SetMapItemHidden(it, true);
					_pxHiddenByIsolate.Add(it);
				}
			}
		}
		if (_pxItems.Any(PxIsMerged))
		{
			PxRedraw3D();
		}
		PxChanged();
	}

	// ------------------------------------------------------------------ commands

	private void PxSetEdit(bool edit)
	{
		if (edit == _pxEdit)
		{
			return;
		}
		if (edit && _pxItems.Count == 0)
		{
			NoticeKit("Choose an object first: click it.");
			return;
		}
		if (edit)
		{
			long tris = _pxItems.Sum(i => (long)i.Triangles);
			if (tris > 4_000_000)
			{
				NoticeKit($"That is {tris:N0} triangles, too many to edit at once. Choose fewer objects.");
				return;
			}
			Mouse.OverrideCursor = tris > 300_000 ? Cursors.Wait : null;
			try
			{
				PxState();
			}
			finally
			{
				Mouse.OverrideCursor = null;
			}
		}
		_pxEdit = edit;
		PxChanged();
	}

	private void PxSetElement(PrefabElement e)
	{
		PxSetEdit(true);
		if (_pxEdit)
		{
			PxState().SetMode(e);
			PxSelChanged();
		}
	}

	private void PxSetTool(PxTool t)
	{
		_pxTool = t;
		PxPanelSync();
		_overlay?.Surface.Invalidate();
	}

	/// <summary>One selection step (undoable).</summary>
	private void PxOp(Action<PrefabState> a)
	{
		PxSetEdit(true);
		if (_pxEdit)
		{
			PxPush();
			a(PxState());
			PxSelChanged();
		}
	}

	private void PxSelectAll(int how)      // 0 none, 1 all, 2 invert
	{
		if (_pxEdit)
		{
			PxOp(s =>
			{
				if (how == 2)
				{
					s.Invert();
				}
				else
				{
					s.All(how == 1);
				}
			});
		}
		else if (how == 0)
		{
			PxPush();
			PxIsolate(false);
			PxSetItems(new List<MapItem>(), 0);
		}
		else
		{
			NoticeKit("Choosing objects: drag a box around them, or Shift + click them. Tab picks faces.");
		}
	}

	private void PxCut(bool selected)
	{
		if (!_pxEdit)
		{
			NoticeKit("Press Tab first, then pick faces.");
			return;
		}
		PrefabState s = PxState();
		int picked = s.SelectedFaces, live = Enumerable.Range(0, s.M.Faces).Count(s.Live);
		if (picked == 0)
		{
			NoticeKit("Nothing is picked: click faces, or drag a box or lasso around them.");
			return;
		}
		if (picked == live)
		{
			NoticeKit(selected ? "That would leave nothing in the prefab." : "Everything is picked already.");
			return;
		}
		PxPush();
		int n = s.CutSelected(selected);
		PxRedraw3D();
		PxChanged();
		NoticeKit($"{n:N0} faces cut off. Ctrl+Z brings them back.");
	}

	private void PxPutBack()
	{
		if (_px == null)
		{
			return;
		}
		PxPush();
		foreach (PrefabModel.Range r in _px.M.Ranges)
		{
			if (!PxIsMerged(r.Item))
			{
				Array.Clear(_px.Cut, r.First, r.Count);      // (a shared mesh of the whole level would bring the level)
			}
		}
		_px.Flush();
		PxRedraw3D();
		PxChanged();
	}

	private void PxHide(int what)      // 0 show all, 1 hide picked, 2 hide the rest
	{
		if (!_pxEdit)
		{
			return;
		}
		PrefabState s = PxState();
		if (what == 2 && s.SelectedFaces == 0)
		{
			NoticeKit("Nothing is picked.");
			return;
		}
		PxPush();
		for (int f = 0; f < s.M.Faces; f++)
		{
			if (what == 0)
			{
				s.Sel[f] |= s.Hide[f] && !s.Cut[f];
				s.Hide[f] = false;
			}
			else if (s.Live(f) && s.Sel[f] == (what == 1))
			{
				s.Hide[f] = true;
			}
		}
		if (what == 0)
		{
			s.FromFaces();
		}
		else
		{
			s.Flush();
		}
		PxRedraw3D();
		PxChanged();
	}

	private void PxFrame()
	{
		(NVec Lo, NVec Hi)? b = _pxEdit && _px != null && _px.SelectedFaces > 0 ? _px.Bounds(true) : PxBounds();
		if (b != null)
		{
			_viewport?.FrameBox(b.Value.Lo, b.Value.Hi);
		}
	}

	private (NVec Lo, NVec Hi)? PxBounds()
	{
		if (_px != null && _px.M.Items.SequenceEqual(_pxItems))
		{
			return _px.Bounds();
		}
		if (_pxItems.Count == 0)
		{
			return null;
		}
		NVec lo = new NVec(float.MaxValue), hi = new NVec(float.MinValue);
		foreach (MapItem it in _pxItems)
		{
			lo = NVec.Min(lo, it.Center - it.Size * 0.5f);
			hi = NVec.Max(hi, it.Center + it.Size * 0.5f);
		}
		return (lo, hi);
	}

	// ------------------------------------------------------------------ keys (Blender's)

	private bool PxKeyDown(KeyEventArgs e)
	{
		if (Mouse.RightButton == MouseButtonState.Pressed || Keyboard.FocusedElement is TextBox)
		{
			return false;      // flying with W A S D, typing a name
		}
		return PxKey(e.Key == Key.System ? e.SystemKey : e.Key, Keyboard.Modifiers);
	}

	private bool PxKey(Key key, ModifierKeys mods)
	{
		bool ctrl = mods.HasFlag(ModifierKeys.Control), shift = mods.HasFlag(ModifierKeys.Shift), alt = mods.HasFlag(ModifierKeys.Alt);
		switch (key)
		{
		case Key.Tab when !ctrl && !alt:
			PxSetEdit(!_pxEdit);
			return true;
		case Key.Z when ctrl && !alt:
			PxUndoRedo(!shift);
			return true;
		case Key.Y when ctrl:
			PxUndoRedo(false);
			return true;
		case Key.Z when alt:
			_pxXray = !_pxXray;
			PxChanged();
			return true;
		case Key.A when alt:
			PxSelectAll(0);
			return true;
		case Key.A when !shift:
			PxSelectAll(1);
			return true;
		case Key.I when ctrl:
			PxSelectAll(2);
			return true;
		case Key.B when !ctrl && !shift && !alt:
			PxSetTool(PxTool.Box);
			return true;
		case Key.C when !ctrl && !shift && !alt:
			PxSetTool(PxTool.Circle);
			return true;
		case Key.W when !ctrl && !shift && !alt:
			PxSetTool((PxTool)(((int)_pxTool + 1) % 3));
			return true;
		case Key.OemOpenBrackets:
		case Key.OemCloseBrackets:
			_pxRadius = Math.Clamp(_pxRadius * (key == Key.OemOpenBrackets ? 0.8 : 1.25), 4, 300);
			PxPanelSync();
			_overlay?.Surface.Invalidate();
			return true;
		case Key.Oem2 when !ctrl && !shift:       // "/"
		case Key.Divide when !ctrl:
			PxIsolate(!_pxIsolate);
			return true;
		case Key.F when !ctrl && !shift && !alt:
		case Key.Decimal:
			PxFrame();
			return true;
		case Key.Return:
			PxSave();
			return true;
		case Key.Escape:
			if (_pxPickPivot)
			{
				_pxPickPivot = false;
				PxPanelSync();
				_overlay?.Surface.Invalidate();
			}
			else if (_pxEdit)
			{
				PxSetEdit(false);
			}
			else
			{
				_pxWin?.Close();
			}
			return true;
		}
		if (!_pxEdit)
		{
			if (key == Key.Delete || (key == Key.X && !ctrl))
			{
				NoticeKit("Shift + click an object to take it out of the prefab. Tab = cut off single faces.");
				return true;
			}
			if (key is Key.D1 or Key.D2 or Key.D3 && !ctrl && !alt)
			{
				PxSetElement(key == Key.D1 ? PrefabElement.Vertex : key == Key.D2 ? PrefabElement.Edge : PrefabElement.Face);
				return true;
			}
			return (key is Key.E or Key.R or Key.Q or Key.D or Key.L) && !ctrl || key == Key.D && ctrl;      // no move / copy tools in here
		}
		switch (key)
		{
		case Key.D1 when !ctrl && !alt:
			PxSetElement(PrefabElement.Vertex);
			return true;
		case Key.D2 when !ctrl && !alt:
			PxSetElement(PrefabElement.Edge);
			return true;
		case Key.D3 when !ctrl && !alt:
			PxSetElement(PrefabElement.Face);
			return true;
		case Key.L when ctrl:
			PxOp(s => s.Linked());
			return true;
		case Key.L:
			PxLinkedUnder(_pxMouse, shift ? 2 : 1);
			return true;
		case Key.G when shift && !ctrl:
			PxSimilarMenu();
			return true;
		case Key.OemPlus when ctrl:
		case Key.Add when ctrl:
			PxOp(s => s.Grow());
			return true;
		case Key.OemMinus when ctrl:
		case Key.Subtract when ctrl:
			PxOp(s => s.Shrink());
			return true;
		case Key.X when !ctrl:
		case Key.Delete:
			PxCut(true);
			return true;
		case Key.K when !ctrl && !shift:
			PxCut(false);
			return true;
		case Key.H when alt:
			PxHide(0);
			return true;
		case Key.H when shift && !ctrl:
			PxHide(2);
			return true;
		case Key.H when !ctrl:
			PxHide(1);
			return true;
		}
		return key is Key.E or Key.R or Key.Q or Key.S or Key.D && (!ctrl || key == Key.D);
	}

	private void PxLinkedUnder(Point p, int how)
	{
		int f = PxFaceAt(p);
		if (f < 0)
		{
			NoticeKit("Point at a face, then press L.");
			return;
		}
		PxOp(s => s.LinkedAt(f, how));
		_pxLastFace = f;
	}

	private void PxSimilarMenu()
	{
		ContextMenu m = new ContextMenu { PlacementTarget = SceneView };
		void Add(string t, Action<PrefabState> a)
		{
			MenuItem mi = new MenuItem { Header = t };
			mi.Click += (_, _) => PxOp(a);
			m.Items.Add(mi);
		}
		Add("Same material", s => s.SameMaterial());
		Add("Same object", s => s.SameObject());
		Add("Flat area", s => s.Flat());
		Add("Facing the same way", s => s.SameDirection());
		m.IsOpen = true;
	}

	/// <summary>The right-click menu.</summary>
	private void PxFillMenu(ContextMenu m)
	{
		void Head(string t) => m.Items.Add(new MenuItem { Header = t, IsEnabled = false });
		void Add(string t, string key, Action a)
		{
			MenuItem mi = new MenuItem { Header = t, InputGestureText = key };
			mi.Click += (_, _) => a();
			m.Items.Add(mi);
		}
		void Sep() => m.Items.Add(new Separator());
		if (!_pxEdit)
		{
			Head(_pxItems.Count == 1 ? "1 object chosen" : $"{_pxItems.Count} objects chosen");
			Add("Pick faces", "Tab", () => PxSetEdit(true));
			Add(_pxIsolate ? "Show the whole level" : "Show only the prefab", "/", () => PxIsolate(!_pxIsolate));
			Add("Choose nothing", "Alt+A", () => PxSelectAll(0));
			Sep();
			Add("Save prefab", "Enter", PxSave);
			Add("Close", "Esc", () => _pxWin?.Close());
			return;
		}
		Head($"{PxState().SelectedFaces:N0} faces picked");
		Add("Keep only picked", "K", () => PxCut(false));
		Add("Cut off picked", "X", () => PxCut(true));
		Add("Put everything back", "", PxPutBack);
		Sep();
		Add("Pick all", "A", () => PxSelectAll(1));
		Add("Pick none", "Alt+A", () => PxSelectAll(0));
		Add("Invert", "Ctrl+I", () => PxSelectAll(2));
		Add("Everything attached", "Ctrl+L", () => PxOp(s => s.Linked()));
		Add("Bigger", "Ctrl +", () => PxOp(s => s.Grow()));
		Add("Smaller", "Ctrl -", () => PxOp(s => s.Shrink()));
		Add("Same material", "", () => PxOp(s => s.SameMaterial()));
		Add("Same object", "", () => PxOp(s => s.SameObject()));
		Add("Flat area", "", () => PxOp(s => s.Flat()));
		Add("Facing the same way", "", () => PxOp(s => s.SameDirection()));
		Sep();
		Add("Hide picked", "H", () => PxHide(1));
		Add("Hide the rest", "Shift+H", () => PxHide(2));
		Add("Show hidden", "Alt+H", () => PxHide(0));
		Add(_pxIsolate ? "Show the whole level" : "Show only the prefab", "/", () => PxIsolate(!_pxIsolate));
		Sep();
		Add("Back to objects", "Tab", () => PxSetEdit(false));
		Add("Save prefab", "Enter", PxSave);
	}

	// ------------------------------------------------------------------ mouse

	private bool PxMouseDown(Point p, MouseButtonEventArgs e)
	{
		if (!_pxMode || Keyboard.Modifiers.HasFlag(ModifierKeys.Alt))
		{
			return false;
		}
		e.Handled = true;
		SceneView.Focus();
		_pxMouse = p;
		if (_pxPickPivot)
		{
			PxPivotPicked(p);
			return true;
		}
		if (e.ClickCount >= 2 && _pxEdit)
		{
			PxLinkedUnder(p, Keyboard.Modifiers.HasFlag(ModifierKeys.Control) ? 2 : Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) ? 1 : 0);
			return true;
		}
		_pxTrack = true;
		_pxDown = p;
		_pxLasso.Clear();
		_pxLasso.Add(p);
		_pxCircleLast = null;
		SceneView.CaptureMouse();
		if (_pxTool == PxTool.Circle)
		{
			PxPush();
			if (PxHowNow() == 0 && _pxEdit)
			{
				PxState().Apply(Array.Empty<int>(), 0);
			}
			PxPaint(p);
		}
		return true;
	}

	private void PxPivotPicked(Point p)
	{
		_pxPickPivot = false;
		var hit = _viewport!.PickSurface((int)p.X, (int)p.Y);
		if (hit != null)
		{
			_pxPivotAt = hit.Value.P;
		}
		else
		{
			NoticeKit("There is no surface under the cursor.");
		}
		PxPanelSync();
		_overlay?.Surface.Invalidate();
	}

	private int PxHowNow() => Keyboard.Modifiers.HasFlag(ModifierKeys.Control) ? 2 : Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) ? 1 : _pxHow;

	private bool PxMouseMove(Point p, MouseEventArgs e)
	{
		if (!_pxMode)
		{
			return false;
		}
		_pxMouse = p;
		if (_pxTool == PxTool.Circle)
		{
			_overlay?.Surface.Invalidate();
		}
		if (!_pxTrack)
		{
			return false;
		}
		if (e.LeftButton != MouseButtonState.Pressed)
		{
			PxEndDrag();
			return true;
		}
		if (_pxTool == PxTool.Circle)
		{
			PxPaint(p);
		}
		else if (_pxTool == PxTool.Lasso)
		{
			if ((p - _pxLasso[^1]).Length > 3)
			{
				_pxLasso.Add(p);
				if (_kit != null && _pxLasso.Count > 2)
				{
					_kit.Lasso = new List<Point>(_pxLasso);
				}
			}
		}
		else if ((p - _pxDown).Length > 5 && _overlay != null)
		{
			_overlay.Surface.Marquee = new Rect(_pxDown, p);
		}
		_overlay?.Surface.Invalidate();
		return true;
	}

	private void PxEndDrag()
	{
		_pxTrack = false;
		SceneView.ReleaseMouseCapture();
		if (_overlay != null)
		{
			_overlay.Surface.Marquee = null;
		}
		if (_kit != null)
		{
			_kit.Lasso = new List<Point>();
		}
		_overlay?.Surface.Invalidate();
	}

	private bool PxMouseUp(Point p, MouseButtonEventArgs e)
	{
		if (!_pxMode || !_pxTrack)
		{
			return false;
		}
		e.Handled = true;
		List<Point> poly = new List<Point>(_pxLasso);
		PxEndDrag();
		if (_pxTool == PxTool.Circle)
		{
			return true;
		}
		if ((p - _pxDown).Length < 5 && poly.Count < 4)
		{
			PxClick(p, Keyboard.Modifiers);
		}
		else if (_pxTool == PxTool.Lasso && poly.Count > 2)
		{
			PxLassoArea(poly, PxHowNow());
		}
		else
		{
			PxBoxArea(new Rect(_pxDown, p), PxHowNow());
		}
		return true;
	}

	private void PxBoxArea(Rect r, int how) => PxRegion(r, r.Contains, how, true);

	private void PxLassoArea(List<Point> poly, int how)
	{
		Rect box = new Rect(poly[0], poly[0]);
		foreach (Point q in poly)
		{
			box.Union(q);
		}
		PxRegion(box, q => InPoly(poly, q), how, true);
	}

	private void PxClick(Point p, ModifierKeys mods)
	{
		bool shift = mods.HasFlag(ModifierKeys.Shift), ctrl = mods.HasFlag(ModifierKeys.Control);
		if (!_pxEdit)
		{
			MapItem? it = PxItemAt(p);
			if (it == null)
			{
				return;
			}
			PxPush();
			if (!shift && !ctrl && _pxHow == 0)
			{
				PxSetItems(PxGroup(it), 0);
				PxAutoMerged();
			}
			else
			{
				PxSetItems(new List<MapItem> { it }, _pxItems.Contains(it) ? 2 : 1);
			}
			return;
		}
		PrefabState s = PxState();
		int el = PxElementAt(p);
		if (el < 0)
		{
			if (!shift && !ctrl && _pxHow == 0 && (s.VSel.Any(v => v) || s.Sel.Any(v => v)))
			{
				PxPush();
				s.Apply(Array.Empty<int>(), 0);
				PxSelChanged();
			}
			return;
		}
		PxPush();
		if (ctrl && s.Mode == PrefabElement.Face && _pxLastFace >= 0 && _pxLastFace < s.M.Faces && s.Live(_pxLastFace))
		{
			s.Apply(s.Path(_pxLastFace, el), 1);
		}
		else if (shift || ctrl)
		{
			s.Toggle(el);
		}
		else
		{
			s.Apply(new[] { el }, _pxHow);
		}
		_pxLastFace = s.Mode == PrefabElement.Face ? el : -1;
		PxSelChanged();
	}

	/// <summary>The object and what lies completely inside its box (doors, trim, furniture).</summary>
	private List<MapItem> PxGroup(MapItem it)
	{
		List<MapItem> r = new List<MapItem> { it };
		if (!PxIsMerged(it))
		{
			NVec lo = it.BoundsMin - new NVec(0.3f), hi = it.BoundsMax + new NVec(0.3f);
			r.AddRange(_viewport!.MapItems.Where(i => !ReferenceEquals(i, it) && (!i.Hidden || _pxHiddenByIsolate.Contains(i)) && i.RecordOffset >= 0 && !PxIsMerged(i) && PxLevel(i) == PxLevel(it) && !MapKit.IsProxyGeometry(i.Name, i.BaseName)
				&& !i.VegCard && !PxGreens.IsMatch(i.Name)
				&& i.BoundsMin.X >= lo.X && i.BoundsMin.Y >= lo.Y && i.BoundsMin.Z >= lo.Z && i.BoundsMax.X <= hi.X && i.BoundsMax.Y <= hi.Y && i.BoundsMax.Z <= hi.Z));
		}
		return r;
	}

	private static readonly System.Text.RegularExpressions.Regex PxGreens = new System.Text.RegularExpressions.Regex("grass|weed|foliage|leaves|bush|fern|flower|shrub", System.Text.RegularExpressions.RegexOptions.IgnoreCase);

	private static string PxLevel(MapItem it) => Path.GetFileNameWithoutExtension(it.Source);

	/// <summary>Objects into / out of the prefab (how: 0 new, 1 add, 2 take out); they all have to come from one level file.</summary>
	private void PxSetItems(List<MapItem> items, int how)
	{
		if (how == 2)
		{
			_pxItems = _pxItems.Except(items).ToList();
		}
		else
		{
			List<MapItem> now = how == 0 ? new List<MapItem>() : _pxItems;
			string? level = now.Count > 0 ? PxLevel(now[0]) : items.Count > 0 ? items.GroupBy(PxLevel).OrderByDescending(g => g.Count()).First().Key : null;
			List<MapItem> ok = items.Where(i => PxLevel(i) == level).ToList();
			if (ok.Count < items.Count)
			{
				NoticeKit($"{items.Count - ok.Count} object(s) left out: a prefab holds objects of one level file ({level}).");
			}
			_pxItems = now.Union(ok).ToList();
		}
		if (_pxItems.Count == 0 && _pxIsolate)
		{
			PxIsolate(false);
		}
		PxRedraw3D();
		PxChanged();
	}

	// ------------------------------------------------------------------ what is under a point / inside an area

	private NVec[] PxVerts(MapItem it, MeshData m)
	{
		PxWorld w = _pxWorlds.GetValue(it, _ => new PxWorld());
		if (w.At != it.Transform)
		{
			w.At = it.Transform;
			w.V.Clear();
		}
		if (!w.V.TryGetValue(m, out NVec[]? v))
		{
			v = new NVec[m.Vertices.Count];
			for (int i = 0; i < v.Length; i++)
			{
				v[i] = NVec.Transform(m.Vertices[i], it.Transform);
			}
			w.V[m] = v;
		}
		return v;
	}

	private int[] PxIndices(MeshData m) => _pxIdx.GetValue(m, x => x.Indices.ToArray());

	private static bool PxInView(ViewportHost.FastProjector c, MapItem it)
	{
		float r = it.Size.Length() * 0.5f;
		NVec d = it.Center - c.Cam;
		float z = NVec.Dot(d, c.Fwd), x = Math.Abs(NVec.Dot(d, c.Right)), y = Math.Abs(NVec.Dot(d, c.Up));
		if (c.Ortho)
		{
			return (x - r) * Math.Abs(c.OrthoX) <= 1 && (y - r) * Math.Abs(c.OrthoY) <= 1;
		}
		float zz = Math.Max(z, 0f) + r;      // (a little generous)
		return z >= -r && x - r * 1.5f <= zz / Math.Abs(c.InvX) && y - r * 1.5f <= zz / Math.Abs(c.InvY);
	}

	/// <summary>Draws the face numbers: the prefab's faces (edit) or objects (-10...), other objects (-1000... when `objects`), else -2 for what is in the way.</summary>
	private void PxRaster(double scale, bool objects)
	{
		ViewportHost.FastProjector? c = _viewport?.GetFastProjector();
		if (c == null)
		{
			return;
		}
		int w = Math.Max(8, (int)(c.W * scale)), h = Math.Max(8, (int)(c.H * scale));
		List<PrefabRaster.Batch> list = new List<PrefabRaster.Batch>();
		HashSet<MapItem> mine = _pxItems.ToHashSet();
		Dictionary<(MapItem, MeshData), PrefabModel.Range> ranges = new Dictionary<(MapItem, MeshData), PrefabModel.Range>();
		if (_px != null)
		{
			foreach (PrefabModel.Range r in _px.M.Ranges)
			{
				ranges[(r.Item, r.Mesh)] = r;
			}
		}
		void AddItem(MapItem it, int id)
		{
			foreach (MeshData m in it.Meshes)
			{
				if (!PrefabModel.Usable(m))
				{
					continue;
				}
				int[] idx = PxIndices(m);
				if (mine.Contains(it) && ranges.TryGetValue((it, m), out PrefabModel.Range? pr))
				{
					List<int> keep = new List<int>(idx.Length);
					for (int t = 0; t < pr.Count; t++)
					{
						if (_px!.Live(pr.First + t))
						{
							keep.Add(idx[3 * t]);
							keep.Add(idx[3 * t + 1]);
							keep.Add(idx[3 * t + 2]);
						}
					}
					idx = keep.ToArray();
				}
				list.Add(new PrefabRaster.Batch { V = PxVerts(it, m), I = idx, Base = id });
			}
		}
		if (_pxEdit && !objects)
		{
			PrefabState s = PxState();
			foreach (PrefabModel.Range r in s.M.Ranges)
			{
				if (PxInView(c, r.Item))
				{
					list.Add(new PrefabRaster.Batch { V = PxVerts(r.Item, r.Mesh), I = PxIndices(r.Mesh), Base = r.First, Show = s.Live });
				}
			}
		}
		else
		{
			for (int i = 0; i < _pxItems.Count; i++)
			{
				if (!_pxItems[i].Hidden && PxInView(c, _pxItems[i]))
				{
					AddItem(_pxItems[i], -10 - i);
				}
			}
		}
		if (!_pxIsolate && (!_pxXray || objects))
		{
			float far = 0f;
			foreach (MapItem it in _pxItems)
			{
				far = Math.Max(far, NVec.Distance(it.Center, c.Cam) + it.Size.Length() * 0.5f);
			}
			IReadOnlyList<MapItem> all = _viewport!.MapItems;
			long budget = 4_000_000;
			foreach ((MapItem it, int i) in all.Select((it, i) => (it, i))
				.Where(q => !q.it.Hidden && !q.it.VegCard && !mine.Contains(q.it) && PxInView(c, q.it))
				.OrderBy(q => NVec.Distance(q.it.Center, c.Cam) - q.it.Size.Length() * 0.5f))
			{
				if (!objects && NVec.Distance(it.Center, c.Cam) - it.Size.Length() * 0.5f > far)
				{
					break;
				}
				budget -= it.Triangles;
				if (budget < 0)
				{
					break;
				}
				AddItem(it, objects ? -1000 - i : -2);
			}
		}
		_pxR.Render(c, w, h, list);
	}

	private void PxEnsureFull()
	{
		if (_pxNeedRaster || _pxScale != 1.0)
		{
			PxRaster(1.0, false);
			_pxScale = 1.0;
			_pxNeedRaster = false;
			_pxNeedCompose = true;
		}
	}

	private int PxFaceAt(Point p)
	{
		PxEnsureFull();
		for (int r = 0; r <= 3; r++)
		{
			for (int dy = -r; dy <= r; dy++)
			{
				for (int dx = -r; dx <= r; dx++)
				{
					int x = (int)p.X + dx, y = (int)p.Y + dy;
					if ((uint)x < (uint)_pxR.W && (uint)y < (uint)_pxR.H && _pxR.Id[y * _pxR.W + x] >= 0)
					{
						return _pxR.Id[y * _pxR.W + x];
					}
				}
			}
		}
		return -1;
	}

	private int PxElementAt(Point p)
	{
		PrefabState s = PxState();
		if (s.Mode == PrefabElement.Face)
		{
			return PxFaceAt(p);
		}
		PxEnsureFull();
		int best = -1;
		double bd = s.Mode == PrefabElement.Vertex ? 14 : 12;
		bool[] done = new bool[s.M.Verts];
		for (int f = 0; f < s.M.Faces; f++)
		{
			if (!s.Live(f))
			{
				continue;
			}
			for (int k = 0; k < 3; k++)
			{
				int a = k == 0 ? s.M.A[f] : k == 1 ? s.M.B[f] : s.M.C[f], b = k == 0 ? s.M.B[f] : k == 1 ? s.M.C[f] : s.M.A[f];
				if (s.Mode == PrefabElement.Vertex)
				{
					if (done[a])
					{
						continue;
					}
					done[a] = true;
					if (_pxR.Project(s.M.P[a], out float x, out float y, out float z) && Math.Abs(x - p.X) < bd && Math.Abs(y - p.Y) < bd)
					{
						double d = Math.Sqrt((x - p.X) * (x - p.X) + (y - p.Y) * (y - p.Y));
						if (d < bd && (_pxXray || _pxR.Seen(x, y, z)))
						{
							bd = d;
							best = a;
						}
					}
					continue;
				}
				if (!_pxR.Project(s.M.P[a], out float xa, out float ya, out float za) || !_pxR.Project(s.M.P[b], out float xb, out float yb, out float zb)
					|| Math.Min(xa, xb) - bd > p.X || Math.Max(xa, xb) + bd < p.X || Math.Min(ya, yb) - bd > p.Y || Math.Max(ya, yb) + bd < p.Y)
				{
					continue;
				}
				double l2 = (xb - xa) * (xb - xa) + (yb - ya) * (yb - ya);
				double t = l2 < 1E-6 ? 0 : Math.Clamp(((p.X - xa) * (xb - xa) + (p.Y - ya) * (yb - ya)) / l2, 0, 1);
				double ex = xa + (xb - xa) * t, ey = ya + (yb - ya) * t, ed = Math.Sqrt((ex - p.X) * (ex - p.X) + (ey - p.Y) * (ey - p.Y));
				if (ed < bd && (_pxXray || _pxR.Seen((float)ex, (float)ey, (float)(za + (zb - za) * t))))
				{
					bd = ed;
					best = k == 0 ? s.M.E0[f] : k == 1 ? s.M.E1[f] : s.M.E2[f];
				}
			}
		}
		return best;
	}

	private MapItem? PxItemAt(Point p)
	{
		PxRaster(1.0, true);
		_pxNeedRaster = true;
		int x = Math.Clamp((int)p.X, 0, _pxR.W - 1), y = Math.Clamp((int)p.Y, 0, _pxR.H - 1);
		return PxItemOf(_pxR.Id[y * _pxR.W + x]);
	}

	private MapItem? PxItemOf(int id)
	{
		if (id <= -1000)
		{
			return -1000 - id < _viewport!.MapItems.Count ? _viewport.MapItems[-1000 - id] : null;
		}
		return id <= -10 && -10 - id < _pxItems.Count ? _pxItems[-10 - id] : null;
	}

	private void PxPaint(Point p)
	{
		Point from = _pxCircleLast ?? p;
		_pxCircleLast = p;
		double r = _pxRadius;
		Rect box = new Rect(from, p);
		box.Inflate(r, r);
		Vector ab = p - from;
		double l2 = ab.LengthSquared;
		bool In(Point q)
		{
			double t = l2 < 1E-9 ? 0 : Math.Clamp((q - from) * ab / l2, 0, 1);
			return (q - (from + ab * t)).LengthSquared <= r * r;
		}
		PxRegion(box, In, PxHowNow() == 2 ? 2 : 1, false);
	}

	/// <summary>Everything inside an area of the picture. X-ray off = only what is seen; on = also what is behind it.</summary>
	private void PxRegion(Rect box, Func<Point, bool> inside, int how, bool push)
	{
		if (_viewport == null)
		{
			return;
		}
		if (!_pxEdit)
		{
			List<MapItem> hit = PxItemsIn(box, inside);
			if (hit.Count == 0)
			{
				return;
			}
			if (push)
			{
				PxPush();
			}
			PxSetItems(hit, how);
			return;
		}
		PrefabState s = PxState();
		PxEnsureFull();
		HashSet<int> got = new HashSet<int>();
		int x0 = Math.Max(0, (int)box.Left), x1 = Math.Min(_pxR.W - 1, (int)box.Right), y0 = Math.Max(0, (int)box.Top), y1 = Math.Min(_pxR.H - 1, (int)box.Bottom);
		bool Hit(float x, float y, float z) => x >= x0 && x <= x1 + 1 && y >= y0 && y <= y1 + 1 && inside(new Point(x, y)) && (_pxXray || _pxR.Seen(x, y, z));
		if (s.Mode == PrefabElement.Face)
		{
			if (!_pxXray)
			{
				for (int y = y0; y <= y1; y++)
				{
					for (int x = x0; x <= x1; x++)
					{
						int id = _pxR.Id[y * _pxR.W + x];
						if (id >= 0 && !got.Contains(id) && inside(new Point(x + 0.5, y + 0.5)))
						{
							got.Add(id);
						}
					}
				}
			}
			for (int f = 0; f < s.M.Faces; f++)
			{
				if (s.Live(f) && _pxR.Project(s.M.Mid(f), out float x, out float y, out float z) && Hit(x, y, z))
				{
					got.Add(f);
				}
			}
		}
		else
		{
			bool[] seen = new bool[s.M.Verts], tried = new bool[s.M.Verts];
			bool V(int v)
			{
				if (!tried[v])
				{
					tried[v] = true;
					seen[v] = _pxR.Project(s.M.P[v], out float x, out float y, out float z) && Hit(x, y, z);
				}
				return seen[v];
			}
			for (int f = 0; f < s.M.Faces; f++)
			{
				if (!s.Live(f))
				{
					continue;
				}
				bool a = V(s.M.A[f]), b = V(s.M.B[f]), c = V(s.M.C[f]);
				if (s.Mode == PrefabElement.Vertex)
				{
					if (a) { got.Add(s.M.A[f]); }
					if (b) { got.Add(s.M.B[f]); }
					if (c) { got.Add(s.M.C[f]); }
				}
				else
				{
					if (a && b) { got.Add(s.M.E0[f]); }
					if (b && c) { got.Add(s.M.E1[f]); }
					if (c && a) { got.Add(s.M.E2[f]); }
				}
			}
		}
		if (push)
		{
			PxPush();
		}
		s.Apply(got, how);
		PxSelChanged();
	}

	private List<MapItem> PxItemsIn(Rect box, Func<Point, bool> inside)
	{
		HashSet<MapItem> hit = new HashSet<MapItem>();
		ViewportHost.FastProjector? c = _viewport!.GetFastProjector();
		if (c == null)
		{
			return hit.ToList();
		}
		bool MidIn(MapItem it) => c.Project(it.Center, out double x, out double y) && box.Contains(x, y) && inside(new Point(x, y));
		if (_pxXray)
		{
			return _viewport.MapItems.Where(it => !it.Hidden && !MapKit.IsProxyGeometry(it.Name, it.BaseName) && MidIn(it)).ToList();
		}
		PxRaster(1.0, true);
		_pxNeedRaster = true;
		int x0 = Math.Max(0, (int)box.Left), x1 = Math.Min(_pxR.W - 1, (int)box.Right), y0 = Math.Max(0, (int)box.Top), y1 = Math.Min(_pxR.H - 1, (int)box.Bottom);
		HashSet<int> ids = new HashSet<int>();
		for (int y = y0; y <= y1; y++)
		{
			for (int x = x0; x <= x1; x++)
			{
				int id = _pxR.Id[y * _pxR.W + x];
				if (id <= -10 && !ids.Contains(id) && inside(new Point(x + 0.5, y + 0.5)))
				{
					ids.Add(id);
				}
			}
		}
		foreach (int id in ids)
		{
			// big things behind the box (the ground, a whole street) are only taken when their middle is inside too
			if (PxItemOf(id) is MapItem it && (it.Size.Length() < 40f || MidIn(it)))
			{
				hit.Add(it);
			}
		}
		return hit.ToList();
	}

	// ------------------------------------------------------------------ overlay picture

	private static int PxCol(int a, int r, int g, int b) => (a << 24) | ((r * a / 255) << 16) | ((g * a / 255) << 8) | (b * a / 255);

	private void PxDraw(DrawingContext dc, double w, double h, OverlaySurface o)
	{
		ViewportHost.FastProjector? c = _pxMode ? _viewport?.GetFastProjector() : null;
		if (c == null)
		{
			return;
		}
		(NVec, NVec, double, double, float) sig = (c.Cam, c.Fwd, w, h, c.OrthoX + c.InvX);
		DateTime now = DateTime.UtcNow;
		if (sig != _pxSig)
		{
			_pxSig = sig;
			_pxMovedAt = now;
			_pxNeedRaster = true;
		}
		bool moving = (now - _pxMovedAt).TotalMilliseconds < 160 && Environment.GetEnvironmentVariable("T2R_EDITOR_QUIET") != "1";
		if (_pxItems.Count > 0)
		{
			if (_pxNeedRaster || (!moving && _pxScale != 1.0))
			{
				_pxScale = moving ? 0.5 : 1.0;
				PxRaster(_pxScale, false);
				_pxNeedRaster = false;
				_pxNeedCompose = true;
			}
			if (_pxNeedCompose)
			{
				PxCompose();
				_pxNeedCompose = false;
			}
			if (_pxBmp != null)
			{
				dc.DrawImage(_pxBmp, new Rect(0, 0, w, h));
			}
		}
		if (moving)
		{
			if (_pxSettle == null)
			{
				_pxSettle = new DispatcherTimer(DispatcherPriority.Background, Dispatcher) { Interval = TimeSpan.FromMilliseconds(170) };
				_pxSettle.Tick += (_, _) =>
				{
					_pxSettle.Stop();
					_overlay?.Surface.Invalidate();
				};
			}
			_pxSettle.Stop();
			_pxSettle.Start();
		}
		PxDrawPivot(dc, c);
		if (_pxTool == PxTool.Circle)
		{
			dc.DrawEllipse(null, PxRingPen, _pxMouse, _pxRadius, _pxRadius);
		}
		FormattedText t = o.Txt(PxHint(), 12, PxText);
		t.MaxTextWidth = Math.Max(100, w - 44);
		Rect r = new Rect(12, h - t.Height - 22, t.Width + 20, t.Height + 10);
		dc.DrawRoundedRectangle(PxBack, null, r, 4, 4);
		dc.DrawText(t, new Point(r.X + 10, r.Y + 5));
	}

	private string PxHint()
	{
		string tool = _pxTool == PxTool.Box ? "box" : _pxTool == PxTool.Lasso ? "lasso" : "brush";
		if (_pxPickPivot)
		{
			return "Click the point the prefab hangs on (Esc = cancel)";
		}
		if (!_pxEdit)
		{
			return $"OBJECTS    Click: choose    Shift+click: add / take out    Drag: {tool} (W)    Tab: pick faces    /: only the prefab    Enter: save";
		}
		string el = _px?.Mode == PrefabElement.Vertex ? "VERTICES" : _px?.Mode == PrefabElement.Edge ? "EDGES" : "FACES";
		return $"{el} (1 2 3)    Drag: {tool} (W)    Shift: add    Ctrl: take away    L: attached part    X: cut off    K: keep only    Alt+Z: x-ray {(_pxXray ? "on" : "off")}    Tab: objects";
	}

	private static T PxFz<T>(T b) where T : Freezable
	{
		b.Freeze();
		return b;
	}

	private static readonly Brush PxText = PxFz(new SolidColorBrush(Color.FromRgb(0xF2, 0xF2, 0xF2)));
	private static readonly Brush PxBack = PxFz(new SolidColorBrush(Color.FromArgb(0xC0, 0x18, 0x18, 0x18)));
	private static readonly Pen PxRingPen = PxFz(new Pen(PxText, 1.2));
	private static readonly Pen[] PxAxes = new[] { ToolUi.AxisX, ToolUi.AxisY, ToolUi.AxisZ }.Select(c => PxFz(new Pen(new SolidColorBrush(c), 2.5))).ToArray();

	private void PxDrawPivot(DrawingContext dc, ViewportHost.FastProjector c)
	{
		NVec? p = PxPivot();
		if (p == null || !c.Project(p.Value, out double x, out double y))
		{
			return;
		}
		float len = c.Ortho ? 0.06f / Math.Abs(c.OrthoY) : NVec.Distance(p.Value, c.Cam) * 0.06f;
		NVec[] ax = { NVec.UnitX, NVec.UnitY, NVec.UnitZ };
		for (int i = 0; i < 3; i++)
		{
			if (c.Project(p.Value + ax[i] * len, out double qx, out double qy))
			{
				dc.DrawLine(PxAxes[i], new Point(x, y), new Point(qx, qy));
			}
		}
		dc.DrawEllipse(PxText, null, new Point(x, y), 3.5, 3.5);
	}

	/// <summary>Colours the face picture: picked faces orange, triangle lines, dots for vertices; object outlines in Object mode.</summary>
	private void PxCompose()
	{
		int w = _pxR.W, h = _pxR.H;
		if (w < 2 || h < 2)
		{
			return;
		}
		if (_pxPix.Length != w * h)
		{
			_pxPix = new int[w * h];
		}
		int[] pix = _pxPix, id = _pxR.Id;
		Array.Clear(pix);
		if (!_pxEdit)
		{
			int fill = PxCol(40, 255, 140, 0), line = PxCol(230, 255, 150, 20);
			bool Mine(int v) => v <= -10 && v > -1000;
			Parallel.For(0, h, y =>
			{
				for (int x = 0; x < w; x++)
				{
					int a = id[y * w + x];
					if (!Mine(a))
					{
						continue;
					}
					bool edge = false;
					for (int k = 1; k <= 2 && !edge; k++)
					{
						edge = (x >= k && !Mine(id[y * w + x - k])) || (x + k < w && !Mine(id[y * w + x + k])) || (y >= k && !Mine(id[(y - k) * w + x])) || (y + k < h && !Mine(id[(y + k) * w + x]));
					}
					bool seam = (x + 1 < w && id[y * w + x + 1] != a) || (y + 1 < h && id[(y + 1) * w + x] != a);
					pix[y * w + x] = edge ? line : seam ? PxCol(120, 255, 150, 20) : fill;
				}
			});
		}
		else
		{
			PrefabState s = PxState();
			bool[] sel = s.Sel;
			// many tiny faces: fainter lines, else they cover the picture
			HashSet<int> faces = new HashSet<int>();
			int covered = 0;
			for (int i = 0; i < id.Length; i += 3)
			{
				if (id[i] >= 0)
				{
					covered++;
					faces.Add(id[i]);
				}
			}
			double per = faces.Count > 0 ? 3.0 * covered / faces.Count : 0;
			int la = (int)(140 * Math.Clamp(per / 120.0, 0.12, 1.0));
			int wire = PxCol(la, 10, 10, 10), wireSel = PxCol(Math.Max(la, 110), 255, 235, 200);
			int fillSel = PxCol(120, 255, 130, 0), fill = PxCol(18, 120, 180, 255);
			Parallel.For(0, h, y =>
			{
				for (int x = 0; x < w; x++)
				{
					int a = id[y * w + x];
					if (a < 0)
					{
						continue;
					}
					int right = x + 1 < w ? id[y * w + x + 1] : a, down = y + 1 < h ? id[(y + 1) * w + x] : a;
					if (right != a || down != a)
					{
						bool near = sel[a] || (right >= 0 && sel[right]) || (down >= 0 && sel[down]);
						pix[y * w + x] = near ? wireSel : wire;
					}
					else
					{
						pix[y * w + x] = sel[a] ? fillSel : fill;
					}
				}
			});
			void Dot(float x, float y, int r, int col)
			{
				for (int qy = (int)y - r; qy <= (int)y + r; qy++)
				{
					for (int qx = (int)x - r; qx <= (int)x + r; qx++)
					{
						if ((uint)qx < (uint)w && (uint)qy < (uint)h)
						{
							pix[qy * w + qx] = col;
						}
					}
				}
			}
			if (_pxXray)
			{
				// picked faces behind others show as dots, so an x-ray pick is not invisible
				for (int f = 0; f < s.M.Faces; f++)
				{
					if (sel[f] && s.Live(f) && _pxR.Project(s.M.Mid(f), out float x, out float y, out float z) && !_pxR.Seen(x, y, z))
					{
						Dot(x, y, 0, PxCol(220, 255, 170, 60));
					}
				}
			}
			if (s.Mode == PrefabElement.Edge)
			{
				for (int e = 0; e < s.M.Edges; e++)
				{
					if (s.ESel[e])
					{
						PxLine(s.M.P[s.M.EdgeA[e]], s.M.P[s.M.EdgeB[e]], PxCol(255, 255, 140, 0));
					}
				}
			}
			if (s.Mode == PrefabElement.Vertex)
			{
				bool[] live = new bool[s.M.Verts];
				for (int f = 0; f < s.M.Faces; f++)
				{
					if (s.Live(f))
					{
						live[s.M.A[f]] = live[s.M.B[f]] = live[s.M.C[f]] = true;
					}
				}
				for (int pass = 0; pass < 2; pass++)      // picked ones on top
				{
					for (int v = 0; v < s.M.Verts; v++)
					{
						if (live[v] && s.VSel[v] == (pass == 1) && _pxR.Project(s.M.P[v], out float x, out float y, out float z) && (_pxXray || _pxR.Seen(x, y, z)))
						{
							Dot(x, y, pass == 1 ? 2 : per < 60 ? 0 : 1, pass == 1 ? PxCol(255, 255, 140, 0) : PxCol(230, 10, 10, 10));
						}
					}
				}
			}
		}
		if (_pxBmp == null || _pxBmp.PixelWidth != w || _pxBmp.PixelHeight != h)
		{
			_pxBmp = new WriteableBitmap(w, h, 96, 96, PixelFormats.Pbgra32, null);
		}
		_pxBmp.WritePixels(new Int32Rect(0, 0, w, h), pix, w * 4, 0);
	}

	private void PxLine(NVec a, NVec b, int col)
	{
		if (!_pxR.Project(a, out float xa, out float ya, out float za) || !_pxR.Project(b, out float xb, out float yb, out float zb))
		{
			return;
		}
		int w = _pxR.W, h = _pxR.H, n = (int)Math.Min(20000, Math.Max(Math.Abs(xb - xa), Math.Abs(yb - ya)) + 1);
		for (int i = 0; i <= n; i++)
		{
			float t = i / (float)n, x = xa + (xb - xa) * t, y = ya + (yb - ya) * t;
			if (x < 0 || y < 0 || x >= w - 1 || y >= h - 1 || (!_pxXray && !_pxR.Seen(x, y, za + (zb - za) * t)))
			{
				continue;
			}
			int i0 = (int)y * w + (int)x;
			_pxPix[i0] = _pxPix[i0 + 1] = _pxPix[i0 + w] = col;
		}
	}
}
