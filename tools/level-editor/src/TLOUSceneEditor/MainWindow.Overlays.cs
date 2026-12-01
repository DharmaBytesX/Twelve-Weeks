using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Numerics;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using TLOUSceneEditor.Core;

namespace TLOUSceneEditor;

/// <summary>
/// design-tools pass (DESIGN-TOOLS-PLAN.md step 4): gameplay overlays drawn on the scene overlay (OverlaySurface.DesignDraw, 2D only,
/// no render changes). Measure tool (click two points: distance, height difference, flat distance, slope), player mannequin with a height
/// ruler at the cursor, intro spawn sightlines (team 0 to team 1 at eye height: red = open, green = blocked). Navmesh, cover and climb
/// edges already have their own view toggles (View menu / tool strip); the command palette lists all of them.
/// </summary>
public partial class MainWindow
{
	private bool _measureMode, _mannequinOn, _sightOn;
	private Vector3? _measureA, _measureB;
	private DispatcherTimer? _ovTimer;
	private List<(Vector3 A, Vector3 B, bool Open)>? _sightLines;

	private const float PlayerHeight = 1.75f, EyeHeight = 1.6f, PlayerRadius = 0.35f;

	private static readonly Pen MeasurePen = Frozen(new Pen(new SolidColorBrush(Color.FromRgb(0xFF, 0xD0, 0x40)), 2));
	private static readonly Pen MeasureDim = Frozen(new Pen(new SolidColorBrush(Color.FromArgb(0xB0, 0xFF, 0xD0, 0x40)), 1) { DashStyle = DashStyles.Dash });
	private static readonly Pen ManPen = Frozen(new Pen(new SolidColorBrush(Color.FromRgb(0x50, 0xC8, 0xFF)), 2));
	private static readonly Pen TickPen = Frozen(new Pen(new SolidColorBrush(Color.FromArgb(0xD0, 0xE0, 0xE0, 0xE0)), 1));
	private static readonly Pen OpenPen = Frozen(new Pen(new SolidColorBrush(Color.FromRgb(0xFF, 0x50, 0x50)), 2));
	private static readonly Pen BlockedPen = Frozen(new Pen(new SolidColorBrush(Color.FromArgb(0x90, 0x60, 0xD0, 0x70)), 1) { DashStyle = DashStyles.Dot });
	private static readonly Brush OvText = Frozen(new SolidColorBrush(Color.FromRgb(0xF0, 0xF0, 0xF0)));
	private static readonly Brush OvBack = Frozen(new SolidColorBrush(Color.FromArgb(0xC0, 0x10, 0x10, 0x10)));

	private static T Frozen<T>(T f) where T : Freezable
	{
		f.Freeze();
		return f;
	}

	/// <summary>Hooked from SetUpUnityMan's overlay (OverlaySurface.DesignDraw), once.</summary>
	private void HookDesignOverlay()
	{
		if (_overlay != null && _overlay.Surface.DesignDraw == null)
		{
			_overlay.Surface.DesignDraw = DrawDesignOverlay;
		}
	}

	private void OverlayTimer()
	{
		bool need = _mannequinOn || _measureMode;
		if (need && _ovTimer == null)
		{
			_ovTimer = new DispatcherTimer(TimeSpan.FromMilliseconds(60), DispatcherPriority.Background, (_, _) => _overlay?.Surface.Invalidate(), Dispatcher);
			_ovTimer.Start();
		}
		else if (!need && _ovTimer != null)
		{
			_ovTimer.Stop();
			_ovTimer = null;
		}
		HookDesignOverlay();
		_overlay?.Surface.Invalidate();
	}

	private void SetMeasureMode(bool on)
	{
		_measureMode = on;
		_measureA = _measureB = null;
		NoticeKit(on ? "Measure: click two points on the surface (a third click starts over). Esc or M leaves." : "Measure off.");
		OverlayTimer();
	}

	private void ToggleMannequin()
	{
		_mannequinOn = !_mannequinOn;
		NoticeKit(_mannequinOn ? $"Player mannequin at the cursor: {PlayerHeight} m tall, ruler every 0.5 m." : "Mannequin off.");
		OverlayTimer();
	}

	private void ToggleSightlines()
	{
		_sightOn = !_sightOn;
		_sightLines = _sightOn ? ComputeSightlines() : null;
		if (_sightOn)
		{
			int open = _sightLines!.Count(l => l.Open);
			NoticeKit(_sightLines.Count == 0 ? "Sightlines: the map needs intro spawns for both teams." : $"Sightlines: {open} of {_sightLines.Count} intro spawn pairs see each other (red).");
		}
		OverlayTimer();
	}

	private List<(Vector3, Vector3, bool)> ComputeSightlines()
	{
		List<(Vector3, Vector3, bool)> l = new List<(Vector3, Vector3, bool)>();
		if (_viewport == null)
		{
			return l;
		}
		LoadCollisionSurfaces(false);
		List<Spawner> t0 = _document.Spawners.Where(s => MapKit.Classify(s) == SpotKind.Intro0).ToList();
		List<Spawner> t1 = _document.Spawners.Where(s => MapKit.Classify(s) == SpotKind.Intro1).ToList();
		foreach (Spawner a in t0)
		{
			foreach (Spawner b in t1)
			{
				Vector3 o = a.Position + new Vector3(0, EyeHeight, 0), t = b.Position + new Vector3(0, EyeHeight, 0);
				float d = Vector3.Distance(o, t);
				bool open = d > 1f && _viewport.SurfaceRay(o, (t - o) / d, d - 0.3f) == null;
				l.Add((o, t, open));
			}
		}
		return l;
	}

	/// <summary>Scene press in measure mode (Scene_PreviewMouseLeftButtonDown): put a point on the surface. True = handled.</summary>
	private bool DesignMouseDown(Point p, MouseButtonEventArgs e)
	{
		if (!_measureMode || _viewport == null || Keyboard.Modifiers.HasFlag(ModifierKeys.Alt))
		{
			return false;
		}
		var hit = _viewport.PickSurface((int)p.X, (int)p.Y);
		if (hit == null)
		{
			NoticeKit("Measure: no surface under the cursor.");
			e.Handled = true;
			return true;
		}
		if (_measureA == null || _measureB != null)
		{
			_measureA = hit.Value.P;
			_measureB = null;
		}
		else
		{
			_measureB = hit.Value.P;
			Vector3 d = _measureB.Value - _measureA.Value;
			Log.Info($"Measure: {d.Length():0.00} m, height {d.Y:+0.00;-0.00} m, flat {MathF.Sqrt(d.X * d.X + d.Z * d.Z):0.00} m");
		}
		_overlay?.Surface.Invalidate();
		e.Handled = true;
		return true;
	}

	private Vector3? CursorSurface()
	{
		if (_viewport == null || !SceneView.IsMouseOver)
		{
			return null;
		}
		Point p = Mouse.GetPosition(SceneView);
		return _viewport.PickSurface((int)p.X, (int)p.Y)?.P;
	}

	private void Label(DrawingContext dc, string text, Point at, double size = 12)
	{
		FormattedText ft = new FormattedText(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, new Typeface("Segoe UI"), size, OvText, VisualTreeHelper.GetDpi(this).PixelsPerDip);
		Rect r = new Rect(at.X + 6, at.Y - ft.Height / 2 - 2, ft.Width + 10, ft.Height + 4);
		dc.DrawRoundedRectangle(OvBack, null, r, 3, 3);
		dc.DrawText(ft, new Point(r.X + 5, r.Y + 2));
	}

	private bool V(Vector3 w, out Point p) => _viewport!.WorldToView(w, out p);

	/// <summary>Draw a world segment; an end that does not project (behind the camera) is pulled in along the segment until it does.</summary>
	private void Seg(DrawingContext dc, Pen pen, Vector3 a, Vector3 b)
	{
		bool va = V(a, out Point pa), vb = V(b, out Point pb);
		if (!va && !vb)
		{
			return;
		}
		if (va && vb)
		{
			dc.DrawLine(pen, pa, pb);
			return;
		}
		Vector3 good = va ? a : b, bad = va ? b : a;
		Point pg = va ? pa : pb;
		float lo = 0f, hi = 1f;   // fraction from good to bad; lo projects, hi does not
		for (int i = 0; i < 18; i++)
		{
			float m = (lo + hi) / 2;
			if (V(Vector3.Lerp(good, bad, m), out _))
			{
				lo = m;
			}
			else
			{
				hi = m;
			}
		}
		if (lo > 0 && V(Vector3.Lerp(good, bad, lo), out Point pe))
		{
			dc.DrawLine(pen, pg, pe);
		}
	}

	private void DrawDesignOverlay(DrawingContext dc, double w, double h)
	{
		if (_viewport == null)
		{
			return;
		}
		try
		{
			if (_sightOn && _sightLines != null)
			{
				foreach (var (a, b, open) in _sightLines)
				{
					Seg(dc, open ? OpenPen : BlockedPen, a, b);
				}
			}
			if (_measureMode)
			{
				Vector3? end = _measureB ?? (_measureA != null ? CursorSurface() : null);
				if (_measureA is Vector3 a)
				{
					bool vaOk = V(a, out Point pa);
					if (vaOk)
					{
						dc.DrawEllipse(null, MeasurePen, pa, 4, 4);
					}
					if (end is Vector3 b0)
					{
						Seg(dc, MeasurePen, a, b0);
					}
					if (end is Vector3 b && V(b, out Point pb) && vaOk)
					{
						dc.DrawEllipse(null, MeasurePen, pb, 4, 4);
						// the height leg: from the lower point straight up to the higher one's height
						Vector3 lo = a.Y <= b.Y ? a : b, hi = a.Y <= b.Y ? b : a;
						Vector3 corner = new Vector3(hi.X, lo.Y, hi.Z);
						if (V(corner, out Point pc) && V(hi, out Point ph) && V(lo, out Point pl))
						{
							dc.DrawLine(MeasureDim, pl, pc);
							dc.DrawLine(MeasureDim, pc, ph);
						}
						Vector3 d = b - a;
						float flat = MathF.Sqrt(d.X * d.X + d.Z * d.Z);
						double slope = flat < 1e-3f ? 90 : Math.Atan(Math.Abs(d.Y) / flat) * 180 / Math.PI;
						Label(dc, $"{d.Length():0.00} m   height {d.Y:+0.00;-0.00} m   flat {flat:0.00} m   {slope:0}°", new Point((pa.X + pb.X) / 2, (pa.Y + pb.Y) / 2));
					}
				}
				else
				{
					Label(dc, "Measure: click the first point", new Point(12, h - 60));
				}
			}
			if (_mannequinOn && CursorSurface() is Vector3 f && V(f, out Point pf))
			{
				Vector3 head = f + new Vector3(0, PlayerHeight, 0);
				if (V(head, out Point phd))
				{
					// feet ring, body line, eye mark, head
					Point? prev = null;
					for (int i = 0; i <= 16; i++)
					{
						double t = i / 16.0 * Math.PI * 2;
						if (V(f + new Vector3((float)Math.Cos(t) * PlayerRadius, 0.02f, (float)Math.Sin(t) * PlayerRadius), out Point q))
						{
							if (prev is Point pq)
							{
								dc.DrawLine(ManPen, pq, q);
							}
							prev = q;
						}
					}
					dc.DrawLine(ManPen, pf, phd);
					double headR = Math.Max(3, Math.Abs(phd.Y - pf.Y) / PlayerHeight * 0.12);
					dc.DrawEllipse(null, ManPen, phd, headR, headR);
					for (int k = 1; k <= 5; k++)
					{
						float y = k * 0.5f;
						if (V(f + new Vector3(0, y, 0), out Point pt))
						{
							dc.DrawLine(TickPen, new Point(pt.X - 8, pt.Y), new Point(pt.X + 8, pt.Y));
							if (k % 2 == 0 || k == 5)
							{
								Label(dc, $"{y:0.0} m", new Point(pt.X + 6, pt.Y), 10);
							}
						}
					}
					if (V(f + new Vector3(0, EyeHeight, 0), out Point pe))
					{
						dc.DrawLine(ManPen, new Point(pe.X - 5, pe.Y), new Point(pe.X + 5, pe.Y));
					}
				}
			}
		}
		catch (Exception ex)
		{
			Log.Warn("Design overlay draw: " + ex.Message);
		}
	}
}
