using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using TLOUSceneEditor.Core;
using TLOUSceneEditor.Editing;
using TLOUSceneEditor.Viewport;

namespace TLOUSceneEditor.Unity;

/// <summary>
/// Scene-view overlay (the native render window cannot have WPF drawn on top of it - airspace): an owned, transparent, click-through
/// layered window kept exactly over the scene view. Draws name labels (replaces TinyFFR text, whose font atlas build hung the UI),
/// the marquee rectangle, the selected level object's box, the axis gizmo and short notices. Clicks pass through to the scene view;
/// the main window hit-tests the axis gizmo itself (HitTestGizmo).
/// </summary>
public sealed class SceneOverlayWindow : Window
{
	private readonly OverlaySurface _surface;
	private readonly FrameworkElement _target;
	private readonly DispatcherTimer _timer;
	private Rect _lastRect;

	public SceneOverlayWindow(Window owner, FrameworkElement target, ViewportHost viewport, EditorDocument document, EditorSettings settings)
	{
		Owner = owner;
		_target = target;
		WindowStyle = WindowStyle.None;
		AllowsTransparency = true;
		Background = Brushes.Transparent;
		ShowInTaskbar = false;
		ShowActivated = false;
		Focusable = false;
		IsHitTestVisible = false;
		ResizeMode = ResizeMode.NoResize;
		Title = "Scene Overlay";
		_surface = new OverlaySurface(viewport, document, settings);
		Content = _surface;
		SourceInitialized += (_, _) =>
		{
			IntPtr h = new WindowInteropHelper(this).Handle;
			long ex = GetWindowLongPtr(h, -20).ToInt64();
			ex |= 0x20 | 0x80 | 0x08000000 | 0x80000; // TRANSPARENT | TOOLWINDOW | NOACTIVATE | LAYERED
			SetWindowLongPtr(h, -20, new IntPtr(ex));
		};
		_timer = new DispatcherTimer(TimeSpan.FromMilliseconds(33), DispatcherPriority.Render, (_, _) => Tick(), Dispatcher);
		owner.Closed += (_, _) => _timer.Stop();
	}

	public OverlaySurface Surface => _surface;

	public void Start()
	{
		Show();
		_timer.Start();
	}

	private void Tick()
	{
		try
		{
			bool visible = _target.IsVisible && Owner != null && Owner.WindowState != WindowState.Minimized && _target.ActualWidth > 4 && _target.ActualHeight > 4 && PresentationSource.FromVisual(_target) != null;
			if (!visible)
			{
				if (IsVisible)
				{
					Hide();
				}
				return;
			}
			if (!IsVisible)
			{
				Show();
			}
			Point tl = _target.PointToScreen(new Point(0, 0));
			Point br = _target.PointToScreen(new Point(_target.ActualWidth, _target.ActualHeight));
			DpiScale dpi = VisualTreeHelper.GetDpi(_target);
			Rect r = new Rect(tl.X / dpi.DpiScaleX, tl.Y / dpi.DpiScaleY, (br.X - tl.X) / dpi.DpiScaleX, (br.Y - tl.Y) / dpi.DpiScaleY);
			if (r != _lastRect)
			{
				_lastRect = r;
				Left = r.Left;
				Top = r.Top;
				Width = r.Width;
				Height = r.Height;
				_surface.InvalidateVisual();
			}
			_surface.TickRedraw();
		}
		catch
		{
		}
	}

	[DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
	private static extern IntPtr GetWindowLongPtr(IntPtr hWnd, int nIndex);

	[DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")]
	private static extern IntPtr SetWindowLongPtr(IntPtr hWnd, int nIndex, IntPtr value);
}

public sealed class OverlaySurface : FrameworkElement
{
	private readonly ViewportHost _viewport;
	private readonly EditorDocument _document;
	private readonly EditorSettings _settings;
	private readonly Dictionary<string, FormattedText> _textCache = new Dictionary<string, FormattedText>();
	private readonly Typeface _face = new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);
	private (Vector3 P, Vector3 D, float O) _lastCam;
	private bool _dirty = true;
	private double _dpi = 1.0;

	public Rect? Marquee { get; set; }

	/// <summary>Scene filter banner ("Filter: ... (N matches) - Esc / clear to exit"); null = none.</summary>
	public string? FilterBanner { get; set; }

	/// <summary>Map kit drawing (rings, crate footprint, check marks, banner).</summary>
	public MapKitOverlay? Kit { get; set; }

	/// <summary>CUSTOMIZE stage camera preview (MainWindow.Stage.cs): letterbox + the page image + caption; labels / gizmo / boxes are not drawn while StagePreview.</summary>
	public Action<DrawingContext, double, double>? StageDraw { get; set; }

	/// <summary>design-tools fork (MainWindow.Overlays.cs): measure, mannequin, sightlines.</summary>
	public Action<DrawingContext, double, double>? DesignDraw { get; set; }

	public bool StagePreview { get; set; }

	internal FormattedText Txt(string s, double size, Brush brush) => Text(s, size, brush);

	public string? Notice { get; private set; }

	private DateTime _noticeUntil;

	/// <summary>Axis gizmo circles in surface coordinates: (centre, radius, view direction when clicked, label).</summary>
	public readonly List<(Point C, double R, Vector3 LookDir, string Label)> GizmoHits = new List<(Point, double, Vector3, string)>();

	public Rect GizmoCenterBox { get; private set; }

	public OverlaySurface(ViewportHost viewport, EditorDocument document, EditorSettings settings)
	{
		_viewport = viewport;
		_document = document;
		_settings = settings;
		IsHitTestVisible = false;
		document.SelectionChanged += _ => Invalidate();
		document.SpawnerChanged += _ => Invalidate();
		document.SpawnerAdded += _ => Invalidate();
		document.SpawnerRemoved += _ => Invalidate();
		viewport.MapSelectionChanged += _ => Invalidate();
	}

	public void Invalidate()
	{
		_dirty = true;
	}

	public void ShowNotice(string text, double seconds = 1.6)
	{
		Notice = text;
		_noticeUntil = DateTime.Now.AddSeconds(seconds);
		_dirty = true;
	}

	public void TickRedraw()
	{
		var c = _viewport.Camera;
		(Vector3, Vector3, float) cam = (new Vector3(c.Position.X, c.Position.Y, c.Position.Z), new Vector3(c.ViewDirection.X, c.ViewDirection.Y, c.ViewDirection.Z), c.ProjectionType == Egodystonic.TinyFFR.World.CameraProjectionType.Orthographic ? c.OrthographicHeight : 0f);
		if (cam != _lastCam)
		{
			_lastCam = cam;
			_dirty = true;
		}
		if (Notice != null && DateTime.Now > _noticeUntil)
		{
			Notice = null;
			_dirty = true;
		}
		if (_dirty)
		{
			_dirty = false;
			InvalidateVisual();
		}
	}

	private FormattedText Text(string s, double size, Brush brush)
	{
		string key = s + "|" + size.ToString(CultureInfo.InvariantCulture) + "|" + brush.GetHashCode();
		if (!_textCache.TryGetValue(key, out FormattedText? ft))
		{
			if (_textCache.Count > 4000)
			{
				_textCache.Clear();
			}
			ft = new FormattedText(s, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, _face, size, brush, _dpi);
			_textCache[key] = ft;
		}
		return ft;
	}

	private static readonly Brush LabelBrush = Freeze(new SolidColorBrush(Color.FromRgb(0xF2, 0xF2, 0xF2)));
	private static readonly Brush LabelSelBrush = Freeze(new SolidColorBrush(Color.FromRgb(0xFF, 0xC8, 0x4A)));
	private static readonly Brush LabelBack = Freeze(new SolidColorBrush(Color.FromArgb(0xA0, 0x10, 0x10, 0x10)));
	private static readonly Pen MarqueePen = FreezePen(new Pen(new SolidColorBrush(Color.FromRgb(0x6A, 0xB0, 0xF0)), 1));
	private static readonly Brush MarqueeFill = Freeze(new SolidColorBrush(Color.FromArgb(0x30, 0x6A, 0xB0, 0xF0)));
	private static readonly Pen BoxPen = FreezePen(new Pen(new SolidColorBrush(Color.FromRgb(0xFF, 0x9A, 0x30)), 1.5));

	private static Brush Freeze(Brush b)
	{
		b.Freeze();
		return b;
	}

	private static Pen FreezePen(Pen p)
	{
		p.Freeze();
		return p;
	}

	protected override void OnRender(DrawingContext dc)
	{
		_dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
		double w = ActualWidth;
		double h = ActualHeight;
		if (w < 4 || h < 4)
		{
			return;
		}
		try
		{
			if (StagePreview)
			{
				StageDraw?.Invoke(dc, w, h);
				if (Notice != null)
				{
					FormattedText nt = Text(Notice, 13, LabelBrush);
					Rect nr = new Rect(w / 2 - nt.Width / 2 - 10, h - 46, nt.Width + 20, nt.Height + 10);
					dc.DrawRoundedRectangle(LabelBack, null, nr, 4, 4);
					dc.DrawText(nt, new Point(nr.X + 10, nr.Y + 5));
				}
				return;
			}
			DrawSelectionBox(dc);
			DrawGameHandle(dc);
			Kit?.Draw(dc, w, h, this);
			StageDraw?.Invoke(dc, w, h);
			DesignDraw?.Invoke(dc, w, h);
			if (_settings.ShowNameLabels)
			{
				DrawLabels(dc, w, h);
			}
			else
			{
				DrawSelectedLabels(dc);
			}
			DrawGizmo(dc, w);
			if (Marquee.HasValue)
			{
				dc.DrawRectangle(MarqueeFill, MarqueePen, Marquee.Value);
			}
			if (FilterBanner != null)
			{
				FormattedText fb = Text(FilterBanner, 12, LabelBrush);
				Rect br = new Rect(10, 10, fb.Width + 20, fb.Height + 10);
				dc.DrawRoundedRectangle(LabelBack, null, br, 4, 4);
				dc.DrawText(fb, new Point(br.X + 10, br.Y + 5));
			}
			if (Notice != null)
			{
				FormattedText ft = Text(Notice, 13, LabelBrush);
				Rect r = new Rect(w / 2 - ft.Width / 2 - 10, h - 46, ft.Width + 20, ft.Height + 10);
				dc.DrawRoundedRectangle(LabelBack, null, r, 4, 4);
				dc.DrawText(ft, new Point(r.X + 10, r.Y + 5));
			}
		}
		catch (Exception ex)
		{
			Log.Warn("Overlay draw failed: " + ex.Message);
		}
	}

	private void DrawLabel(DrawingContext dc, Point p, string name, bool selected)
	{
		FormattedText ft = Text(name, 11, selected ? LabelSelBrush : LabelBrush);
		Rect r = new Rect(p.X - ft.Width / 2 - 4, p.Y - ft.Height - 10, ft.Width + 8, ft.Height + 2);
		dc.DrawRoundedRectangle(LabelBack, null, r, 3, 3);
		dc.DrawText(ft, new Point(r.X + 4, r.Y + 1));
	}

	private void DrawSelectedLabels(DrawingContext dc)
	{
		int n = 0;
		foreach (Spawner s in _document.Selection)
		{
			if (_viewport.IsSpawnerHidden(s))
			{
				continue;
			}
			if (_viewport.WorldToView(s.Position, out Point p))
			{
				DrawLabel(dc, p, MapKit.DisplayName(s), true);
			}
			if (++n > 50)
			{
				break;
			}
		}
	}

	private void DrawLabels(DrawingContext dc, double w, double h)
	{
		var cam = _viewport.Camera.Position;
		Vector3 cp = new Vector3(cam.X, cam.Y, cam.Z);
		HashSet<Spawner> sel = new HashSet<Spawner>(_document.Selection);
		List<(float D, Spawner S)> cands = new List<(float, Spawner)>();
		foreach (Spawner s in _document.Spawners)
		{
			if (_viewport.IsSpawnerHidden(s))
			{
				continue;
			}
			float d = Vector3.DistanceSquared(s.Position, cp);
			if (d < 250f * 250f || sel.Contains(s))
			{
				cands.Add((sel.Contains(s) ? -1f : d, s));
			}
		}
		cands.Sort((a, b) => a.D.CompareTo(b.D));
		int drawn = 0;
		List<Rect> used = new List<Rect>();
		foreach (var (_, s) in cands)
		{
			if (drawn >= 300)
			{
				break;
			}
			if (!_viewport.WorldToView(s.Position, out Point p) || p.X < -50 || p.Y < -20 || p.X > w + 50 || p.Y > h + 20)
			{
				continue;
			}
			bool selected = sel.Contains(s);
			FormattedText ft = Text(MapKit.DisplayName(s), 11, selected ? LabelSelBrush : LabelBrush);
			Rect r = new Rect(p.X - ft.Width / 2 - 4, p.Y - ft.Height - 10, ft.Width + 8, ft.Height + 2);
			if (!selected && used.Any(u => u.IntersectsWith(r)))
			{
				continue;   // declutter: nearest wins
			}
			used.Add(r);
			dc.DrawRoundedRectangle(LabelBack, null, r, 3, 3);
			dc.DrawText(ft, new Point(r.X + 4, r.Y + 1));
			drawn++;
		}
	}

	private void DrawSelectionBox(DrawingContext dc)
	{
		MapItem? it = _viewport.SelectedMapItem;
		if (it == null)
		{
			return;
		}
		Vector3 lo = it.BoundsMin;
		Vector3 hi = it.BoundsMax;
		Vector3[] c = new Vector3[8];
		for (int i = 0; i < 8; i++)
		{
			c[i] = new Vector3((i & 1) == 0 ? lo.X : hi.X, (i & 2) == 0 ? lo.Y : hi.Y, (i & 4) == 0 ? lo.Z : hi.Z);
		}
		int[,] e = { { 0, 1 }, { 2, 3 }, { 4, 5 }, { 6, 7 }, { 0, 2 }, { 1, 3 }, { 4, 6 }, { 5, 7 }, { 0, 4 }, { 1, 5 }, { 2, 6 }, { 3, 7 } };
		for (int k = 0; k < 12; k++)
		{
			if (_viewport.WorldToView(c[e[k, 0]], out Point a) && _viewport.WorldToView(c[e[k, 1]], out Point b))
			{
				dc.DrawLine(BoxPen, a, b);
			}
		}
		if (_viewport.WorldToView(new Vector3((lo.X + hi.X) / 2, hi.Y, (lo.Z + hi.Z) / 2), out Point top))
		{
			DrawLabel(dc, top, it.Name, true);
		}
	}

	private static readonly Brush[] AxisBrushes =
	{
		Freeze(new SolidColorBrush(Color.FromRgb(0xE0, 0x4A, 0x4A))),
		Freeze(new SolidColorBrush(Color.FromRgb(0x7A, 0xC9, 0x43))),
		Freeze(new SolidColorBrush(Color.FromRgb(0x3E, 0x8E, 0xF0)))
	};

	private static readonly Pen[] AxisPens = Array.ConvertAll(AxisBrushes, b => FreezePen(new Pen(b, 2.5) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round }));

	/// <summary>Move / rotate / scale handle in the Game draw mode (the 3D one is under that picture).</summary>
	private void DrawGameHandle(DrawingContext dc)
	{
		if (!_viewport.GameViewHandle(out Vector3 at, out Vector3 ax, out Vector3 ay, out Vector3 az, out int mode) || !_viewport.WorldToView(at, out Point o))
		{
			return;
		}
		float len = _viewport.GameViewHandleLength(at);
		Vector3[] axes = { ax, ay, az };
		for (int i = 0; i < 3; i++)
		{
			if (mode == 1)
			{
				Vector3 u = axes[(i + 1) % 3], v = axes[(i + 2) % 3];
				Point? last = null;
				for (int k = 0; k <= 48; k++)
				{
					float a = k * MathF.PI * 2f / 48f;
					if (!_viewport.WorldToView(at + (u * MathF.Cos(a) + v * MathF.Sin(a)) * len, out Point p))
					{
						last = null;
						continue;
					}
					if (last.HasValue)
					{
						dc.DrawLine(AxisPens[i], last.Value, p);
					}
					last = p;
				}
				continue;
			}
			if (!_viewport.WorldToView(at + axes[i] * len, out Point e))
			{
				continue;
			}
			dc.DrawLine(AxisPens[i], o, e);
			if (mode == 2)
			{
				dc.DrawRectangle(AxisBrushes[i], null, new Rect(e.X - 5, e.Y - 5, 10, 10));
			}
			else
			{
				dc.DrawEllipse(AxisBrushes[i], null, e, 5, 5);
			}
		}
		dc.DrawEllipse(LabelBrush, null, o, 3.5, 3.5);
	}

	private static readonly Brush NegBrush = Freeze(new SolidColorBrush(Color.FromRgb(0x9A, 0x9A, 0x9A)));

	private void DrawGizmo(DrawingContext dc, double w)
	{
		GizmoHits.Clear();
		var cam = _viewport.Camera;
		Vector3 fwd = Vector3.Normalize(new Vector3(cam.ViewDirection.X, cam.ViewDirection.Y, cam.ViewDirection.Z));
		Vector3 upH = new Vector3(cam.UpDirection.X, cam.UpDirection.Y, cam.UpDirection.Z);
		Vector3 right = Vector3.Cross(fwd, upH);
		if (right.LengthSquared() < 1E-8f)
		{
			right = Vector3.UnitX;
		}
		right = Vector3.Normalize(right);
		Vector3 up = Vector3.Normalize(Vector3.Cross(right, fwd));
		int sx = _viewport.ProjectionSignX;
		Point center = new Point(w - 58, 58);
		double len = 30;
		dc.DrawEllipse(Freeze(new SolidColorBrush(Color.FromArgb(0x50, 0x20, 0x20, 0x20))), null, center, 50, 50);
		List<(double Depth, Action Draw)> items = new List<(double, Action)>();
		Vector3[] axes = { Vector3.UnitX, Vector3.UnitY, Vector3.UnitZ };
		string[] names = { "X", "Y", "Z" };
		for (int i = 0; i < 3; i++)
		{
			for (int sign = 1; sign >= -1; sign -= 2)
			{
				Vector3 a = axes[i] * sign;
				Point p = new Point(center.X + Vector3.Dot(a, right) * len * sx, center.Y - Vector3.Dot(a, up) * len);
				double depth = Vector3.Dot(a, fwd);
				int ii = i;
				bool pos = sign > 0;
				Vector3 look = -a;
				items.Add((depth, () =>
				{
					Brush b = pos ? AxisBrushes[ii] : NegBrush;
					if (pos)
					{
						dc.DrawLine(new Pen(b, 2), center, p);
					}
					double r = pos ? 9 : 6;
					dc.DrawEllipse(b, null, p, r, r);
					if (pos)
					{
						FormattedText ft = Text(names[ii], 10, Brushes.Black);
						dc.DrawText(ft, new Point(p.X - ft.Width / 2, p.Y - ft.Height / 2));
					}
					GizmoHits.Add((p, r + 2, look, (pos ? "" : "-") + names[ii]));
				}));
			}
		}
		// far axes first, near ones on top (and hit-tested first: GizmoHits is searched from the end)
		foreach (var (_, draw) in items.OrderByDescending(t => t.Depth))
		{
			draw();
		}
		GizmoCenterBox = new Rect(center.X - 6, center.Y - 6, 12, 12);
		dc.DrawRectangle(Freeze(new SolidColorBrush(Color.FromRgb(0xC8, 0xC8, 0xC8))), null, GizmoCenterBox);
		string mode = _viewport.CameraController.IsOrthographic ? "Iso" : "Persp";
		FormattedText mt = Text(mode, 11, LabelBrush);
		dc.DrawText(mt, new Point(center.X - mt.Width / 2, center.Y + 50));
	}

	/// <summary>Axis gizmo hit test (surface coordinates): a view direction, "toggle-ortho", or null.</summary>
	public object? HitTestGizmo(Point p)
	{
		for (int i = GizmoHits.Count - 1; i >= 0; i--)
		{
			var g = GizmoHits[i];
			if ((p - g.C).Length <= g.R)
			{
				return g.LookDir;
			}
		}
		if (GizmoCenterBox.Contains(p) || new Rect(ActualWidth - 90, 104, 64, 18).Contains(p))
		{
			return "toggle-ortho";
		}
		return null;
	}
}
