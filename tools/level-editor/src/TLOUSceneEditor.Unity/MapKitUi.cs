using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using TLOUSceneEditor.Core;
using TLOUSceneEditor.Editing;
using TLOUSceneEditor.Viewport;

namespace TLOUSceneEditor.Unity;

/// <summary>Map-kit drawing on the scene overlay: rule distance rings of the selected markers (live while dragging, the overlay redraws on every
/// move), violators in red, the supply crate footprint with its 12 item slots and the 0.9 m kneel zone, check issues, the armed-placement banner.</summary>
public sealed class MapKitOverlay
{
	private readonly ViewportHost _vp;
	private readonly EditorDocument _doc;

	public bool ShowRings = true;
	public bool ShowCrate = true;
	public bool ShowIntroPath = true;
	public bool ShowSafes = true;
	public List<MapKit.Issue> Issues = new List<MapKit.Issue>();
	public string? Banner;

	/// <summary>Armed placement preview : where the next marker would land, its yaw (forward = sin, cos), kind and label. Null = nothing armed.</summary>
	public (Vector3 Pos, float Yaw, SpotKind Kind, string Label)? Ghost;

	/// <summary>Yaw ring around the single selected marker (drag it to turn the marker, 15 degree steps, Shift = free). Off while a marker is armed.</summary>
	public bool YawRingEnabled = true;
	public const float YawRingRadius = 1.1f;
	public Func<Spawner, bool>? YawRingFilter;
	private static readonly Pen GhostPen = FzP(new Pen(new SolidColorBrush(Color.FromRgb(0xF0, 0xF0, 0xF0)), 1.6));
	private static readonly Pen RingPen = FzP(new Pen(new SolidColorBrush(Color.FromArgb(0xE0, 0xE8, 0xC8, 0x4A)), 3));
	private static readonly Brush RingKnob = Fz(new SolidColorBrush(Color.FromRgb(0xFF, 0xE0, 0x60)));

	/// <summary>MP-added collision boxes (label, centre, removed): labelled in red.</summary>
	public List<(string Label, Vector3 Center, bool Removed)> Seals = new List<(string, Vector3, bool)>();

	public bool ShowSeals = true;

	/// <summary>Collision triangles (9 floats each) that the geometry removal in preparation takes with it.</summary>
	public List<float[]> GeoTris = new List<float[]>();

	/// <summary>Lasso polyline in scene-view coordinates while dragging.</summary>
	public List<Point> Lasso = new List<Point>();

	private static readonly Brush[] RingBrushes =
	{
		Fz(new SolidColorBrush(Color.FromRgb(0x4A, 0xC8, 0xE8))), Fz(new SolidColorBrush(Color.FromRgb(0xE8, 0xC8, 0x4A))), Fz(new SolidColorBrush(Color.FromRgb(0xB0, 0x70, 0xE0))),
		Fz(new SolidColorBrush(Color.FromRgb(0x5F, 0xC4, 0x6A))), Fz(new SolidColorBrush(Color.FromRgb(0xE8, 0x82, 0x2E)))
	};
	private static readonly Pen IntroPen = FzP(new Pen(new SolidColorBrush(Color.FromRgb(0x60, 0xE0, 0x70)), 3));
	private static readonly Pen IntroBadPen = FzP(new Pen(new SolidColorBrush(Color.FromRgb(0xFF, 0x50, 0x50)), 3));
	private static readonly Brush IntroBrush = Fz(new SolidColorBrush(Color.FromRgb(0x60, 0xE0, 0x70)));
	private static readonly Brush IntroBadBrush = Fz(new SolidColorBrush(Color.FromRgb(0xFF, 0x70, 0x70)));
	private static readonly Brush IntroBackBrush = Fz(new SolidColorBrush(Color.FromArgb(0xC8, 0x10, 0x18, 0x10)));
	private static readonly Pen BadPen = FzP(new Pen(new SolidColorBrush(Color.FromRgb(0xFF, 0x3B, 0x3B)), 2.5));
	private static readonly Pen WarnPen = FzP(new Pen(new SolidColorBrush(Color.FromRgb(0xFF, 0xB0, 0x20)), 2));
	private static readonly Pen CratePen = FzP(new Pen(new SolidColorBrush(Color.FromRgb(0xD9, 0xB2, 0x4C)), 1.5));
	private static readonly Pen KneelPen = FzP(new Pen(new SolidColorBrush(Color.FromArgb(0xB0, 0xD9, 0xB2, 0x4C)), 1.2) { DashStyle = DashStyles.Dash });
	private static readonly Pen VaultPen = FzP(new Pen(new SolidColorBrush(Color.FromRgb(0x30, 0xD8, 0xE8)), 2));
	private static readonly Pen PostPen = FzP(new Pen(new SolidColorBrush(Color.FromRgb(0x50, 0xE0, 0x60)), 2));
	private static readonly Pen OutlinePen = FzP(new Pen(new SolidColorBrush(Color.FromRgb(0xE0, 0x40, 0xE0)), 2));
	private static readonly Pen GeoCollPen = FzP(new Pen(new SolidColorBrush(Color.FromRgb(0xFF, 0x50, 0x30)), 1.2));
	private static readonly Pen LassoPen = FzP(new Pen(new SolidColorBrush(Color.FromRgb(0x6A, 0xB0, 0xF0)), 1.5));
	private static readonly Brush SealText = Fz(new SolidColorBrush(Color.FromRgb(0xFF, 0x70, 0x70)));
	private static readonly Brush SlotBrush = Fz(new SolidColorBrush(Color.FromRgb(0xFF, 0xE0, 0x80)));
	private static readonly Brush BannerBack = Fz(new SolidColorBrush(Color.FromArgb(0xD0, 0x20, 0x60, 0x30)));
	private static readonly Brush TextBrush = Fz(new SolidColorBrush(Color.FromRgb(0xF2, 0xF2, 0xF2)));

	private static Brush Fz(Brush b)
	{
		b.Freeze();
		return b;
	}

	private static Pen FzP(Pen p)
	{
		p.Freeze();
		return p;
	}

	public MapKitOverlay(ViewportHost vp, EditorDocument doc)
	{
		_vp = vp;
		_doc = doc;
	}

	/// <summary>Extra drawing on top of the kit (Collision edit mode: vertices / triangles of the collision near the camera).</summary>
	public Action<DrawingContext, double, double, OverlaySurface>? Extra;

	public void Draw(DrawingContext dc, double w, double h, OverlaySurface o)
	{
		Extra?.Invoke(dc, w, h, o);
		if (Banner != null)
		{
			FormattedText bt = o.Txt(Banner, 13, TextBrush);
			Rect br = new Rect(w / 2 - bt.Width / 2 - 12, 8, bt.Width + 24, bt.Height + 10);
			dc.DrawRoundedRectangle(BannerBack, null, br, 5, 5);
			dc.DrawText(bt, new Point(br.X + 12, br.Y + 5));
		}
		List<Spawner> sel = _doc.Selection.Where(s => !_vp.IsSpawnerHidden(s)).Take(6).ToList();
		foreach (Spawner v in sel)
		{
			MapKit.VehiclePreset? vp = MapKit.VehicleOf(v);
			if (vp == null)
			{
				continue;
			}
			Quaternion q = v.EffectiveRotationQuaternion;
			foreach (var (a, b, kind) in vp.Lines)
			{
				if (_vp.WorldToView(v.Position + Vector3.Transform(a, q), out Point pa) && _vp.WorldToView(v.Position + Vector3.Transform(b, q), out Point pb))
				{
					dc.DrawLine(kind == 0 ? VaultPen : kind == 1 ? PostPen : OutlinePen, pa, pb);
				}
			}
			if (_vp.WorldToView(v.Position + new Vector3(0, 2.3f, 0), out Point lp))
			{
				FormattedText ft = o.Txt("vault edges (cyan), cover posts (green), outlines (magenta)", 10, TextBrush);
				dc.DrawText(ft, new Point(lp.X - ft.Width / 2, lp.Y));
			}
		}
		if (ShowSafes)
		{
			foreach (Spawner s in _doc.Spawners)
			{
				if (MapKit.IsLockbox(s) && !_vp.IsSpawnerHidden(s))
				{
					DrawSafe(dc, s, sel.Contains(s), o);
				}
			}
		}
		if (ShowIntroPath)
		{
			foreach (Spawner v in sel)
			{
				SpotKind ik = MapKit.Classify(v);
				if (ik == SpotKind.Intro0 || ik == SpotKind.Intro1)
				{
					DrawIntroPath(dc, v, o);
				}
			}
		}
		if (ShowSeals)
		{
			foreach (var (label, ctr, removed) in Seals)
			{
				if (!removed && _vp.WorldToView(ctr, out Point sp0) && sp0.X > -50 && sp0.Y > -20 && sp0.X < w + 50 && sp0.Y < h + 20)
				{
					FormattedText sf = o.Txt("MP seal: " + label, 10, SealText);
					dc.DrawText(sf, new Point(sp0.X - sf.Width / 2, sp0.Y - 6));
				}
			}
		}
		foreach (float[] t in GeoTris)
		{
			for (int e = 0; e < 3; e++)
			{
				Vector3 a = new Vector3(t[3 * e], t[3 * e + 1], t[3 * e + 2]), b = new Vector3(t[3 * ((e + 1) % 3)], t[3 * ((e + 1) % 3) + 1], t[3 * ((e + 1) % 3) + 2]);
				if (_vp.WorldToView(a, out Point pa) && _vp.WorldToView(b, out Point pb))
				{
					dc.DrawLine(GeoCollPen, pa, pb);
				}
			}
		}
		for (int i = 1; i < Lasso.Count; i++)
		{
			dc.DrawLine(LassoPen, Lasso[i - 1], Lasso[i]);
		}
		if (ShowRings)
		{
			int colour = 0;
			foreach (Spawner s in sel)
			{
				SpotKind k = MapKit.Classify(s);
				foreach (var (rule, other) in MapKit.RulesFor(k))
				{
					Brush b = RingBrushes[colour++ % RingBrushes.Length];
					Pen pen = new Pen(b, 1.6) { DashStyle = DashStyles.Dash };
					DrawCircle(dc, s.Position + new Vector3(0, 0.05f, 0), rule.Min, pen, rule.Label, o, b);
					foreach (Spawner t in _doc.Spawners)
					{
						if (ReferenceEquals(t, s) || _vp.IsSpawnerHidden(t) || !MapKit.Matches(other, MapKit.Classify(t)))
						{
							continue;
						}
						if (MapKit.FlatDistance(s, t) < rule.Min && _vp.WorldToView(t.Position, out Point p))
						{
							dc.DrawEllipse(null, BadPen, p, 16, 16);
						}
					}
				}
			}
		}
		if (ShowCrate)
		{
			int n = 0;
			foreach (Spawner s in _doc.Spawners)
			{
				if (MapKit.Classify(s) != SpotKind.Box || _vp.IsSpawnerHidden(s) || n++ > 40)
				{
					continue;
				}
				DrawCrate(dc, s, sel.Contains(s), o);
			}
		}
		DrawGhost(dc, o);
		DrawYawRing(dc, sel);
		foreach (MapKit.Issue it in Issues)
		{
			if (it.Spawner == null || it.Level == MapKit.Severity.Info || !_vp.WorldToView(it.Spawner.Position + new Vector3(0, 0.3f, 0), out Point p))
			{
				continue;
			}
			dc.DrawEllipse(null, it.Level == MapKit.Severity.Error ? BadPen : WarnPen, p, 11, 11);
			FormattedText ft = o.Txt("!", 11, TextBrush);
			dc.DrawText(ft, new Point(p.X - ft.Width / 2, p.Y - ft.Height / 2));
		}
	}

	/// <summary>Match-intro walk-in of an intro spawn (t2r-ext INTRO_BACK, re/match-intro-2013.md): the player is put 2.2 m BEHIND the spot (opposite its facing,
	/// same height) and crouch-walks to it. Drawn start -> spot with the distance (horizontal and 3D); live while the marker is dragged (the overlay redraws per move).
	/// With surface data loaded it also runs the ext's two checks: floor within 1.0 m above / 0.6 m below the start, no wall between spot and start (else the game skips the step-back).</summary>
	public const float IntroBack = 2.2f;

	private void DrawIntroPath(DrawingContext dc, Spawner s, OverlaySurface o)
	{
		Vector3 f = Vector3.Transform(Vector3.UnitZ, s.EffectiveRotationQuaternion);
		f.Y = 0;
		if (f.LengthSquared() < 1e-6f)
		{
			return;
		}
		f = Vector3.Normalize(f);
		Vector3 end = s.Position;
		Vector3 start = end - f * IntroBack;
		List<string> notes = new List<string>();
		bool bad = false;
		if (_vp.HasSurfaceData)
		{
			float? floor = _vp.SurfaceProbe(start.X, start.Y + 1.0f, start.Z, 0f, 1.6f);
			if (floor.HasValue)
			{
				start.Y = floor.Value;
			}
			else
			{
				notes.Add("NO FLOOR behind the spot: the game skips the walk-in");
				bad = true;
			}
			var wall = _vp.SurfaceRay(end + new Vector3(0, 1.0f, 0), -f, IntroBack);
			if (wall.HasValue && wall.Value.T < IntroBack * 0.98f)
			{
				notes.Add($"WALL {wall.Value.T:0.0} m behind the spot: the game skips the walk-in");
				bad = true;
			}
		}
		List<Vector3> pts = new List<Vector3> { start, end };   // the data has no intermediate points; the walk is a straight line
		float total = 0, horiz = 0;
		for (int i = 1; i < pts.Count; i++)
		{
			total += Vector3.Distance(pts[i - 1], pts[i]);
			horiz += MathF.Sqrt((pts[i].X - pts[i - 1].X) * (pts[i].X - pts[i - 1].X) + (pts[i].Z - pts[i - 1].Z) * (pts[i].Z - pts[i - 1].Z));
		}
		Pen pen = bad ? IntroBadPen : IntroPen;
		Brush br = bad ? IntroBadBrush : IntroBrush;
		for (int i = 1; i < pts.Count; i++)
		{
			if (_vp.WorldToView(pts[i - 1] + new Vector3(0, 0.08f, 0), out Point a) && _vp.WorldToView(pts[i] + new Vector3(0, 0.08f, 0), out Point b))
			{
				dc.DrawLine(pen, a, b);
				Vector2 d = new Vector2((float)(b.X - a.X), (float)(b.Y - a.Y));
				if (d.Length() > 14)
				{
					d = Vector2.Normalize(d);
					Vector2 n = new Vector2(-d.Y, d.X);
					Point h0 = new Point(b.X - d.X * 14 + n.X * 6, b.Y - d.Y * 14 + n.Y * 6), h1 = new Point(b.X - d.X * 14 - n.X * 6, b.Y - d.Y * 14 - n.Y * 6);
					dc.DrawLine(pen, b, h0);
					dc.DrawLine(pen, b, h1);
				}
				if (i == 1)
				{
					dc.DrawEllipse(null, pen, a, 6, 6);
					FormattedText st = o.Txt("start", 10, br);
					dc.DrawText(st, new Point(a.X + 8, a.Y - 6));
				}
			}
		}
		if (_vp.WorldToView((start + end) * 0.5f + new Vector3(0, 0.5f, 0), out Point m))
		{
			string text = $"Intro walk-in {total:0.00} m  (horizontal {horiz:0.00} m, height {end.Y - start.Y:+0.00;-0.00;0.00} m)";
			foreach (string nt in notes)
			{
				text += "\n" + nt;
			}
			FormattedText ft = o.Txt(text, 12, br);
			Rect r = new Rect(m.X - ft.Width / 2 - 6, m.Y - ft.Height - 4, ft.Width + 12, ft.Height + 4);
			dc.DrawRoundedRectangle(IntroBackBrush, null, r, 4, 4);
			dc.DrawText(ft, new Point(r.X + 6, r.Y + 2));
		}
	}

	private static readonly Pen SafePen = FzP(new Pen(new SolidColorBrush(Color.FromRgb(0xF0, 0xC8, 0x40)), 1.6));
	private static readonly Pen BlockPen = FzP(new Pen(new SolidColorBrush(Color.FromArgb(0xC0, 0xFF, 0x60, 0x60)), 1.2) { DashStyle = DashStyles.Dash });
	private static readonly Pen SpotPen = FzP(new Pen(new SolidColorBrush(Color.FromRgb(0x60, 0xE0, 0xF0)), 2));

	private void DrawBox(DrawingContext dc, Pen pen, Vector3 origin, Quaternion rot, Vector3 min, Vector3 max)
	{
		Vector3[] c = new Vector3[8];
		for (int i = 0; i < 8; i++)
		{
			Vector3 l = new Vector3((i & 1) == 0 ? min.X : max.X, (i & 2) == 0 ? min.Y : max.Y, (i & 4) == 0 ? min.Z : max.Z);
			c[i] = origin + Vector3.Transform(l, rot);
		}
		int[,] e = { { 0, 1 }, { 2, 3 }, { 4, 5 }, { 6, 7 }, { 0, 2 }, { 1, 3 }, { 4, 6 }, { 5, 7 }, { 0, 4 }, { 1, 5 }, { 2, 6 }, { 3, 7 } };
		for (int i = 0; i < 12; i++)
		{
			if (_vp.WorldToView(c[e[i, 0]], out Point a) && _vp.WorldToView(c[e[i, 1]], out Point b))
			{
				dc.DrawLine(pen, a, b);
			}
		}
	}

	/// <summary>The Interrogation safe as the game places it (tools/ext/interrogation.c int_lockbox_props): wire box 0.85 x 1.0 x 0.94 from the corner origin (the exact fallback when
	/// the mesh did not load), the two invisible collision blocks, and where the player kneels (facing the safe).</summary>
	private void DrawSafe(DrawingContext dc, Spawner s, bool selected, OverlaySurface o)
	{
		Quaternion q = MapKit.YawOnly(s.EffectiveRotationQuaternion);
		Vector3 org = MapKit.SafeOrigin(s);
		DrawBox(dc, SafePen, org, q, new Vector3(0, 0, MapKit.SafeZBack), new Vector3(MapKit.SafeW, MapKit.SafeH, MapKit.SafeZFront));
		if (!_vp.MarkerHasArt(s) && _vp.WorldToView(org + new Vector3(0, MapKit.SafeH + 0.1f, 0), out Point fp))
		{
			FormattedText ff = o.Txt("safe mesh not loaded - exact 0.85 x 1.0 x 0.94 box", 10, TextBrush);
			dc.DrawText(ff, new Point(fp.X - ff.Width / 2, fp.Y - 12));
		}
		if (!selected)
		{
			return;
		}
		foreach (var (bo, br) in MapKit.SafeBlocks(s))
		{
			DrawBox(dc, BlockPen, bo, br, Vector3.Zero, MapKit.BlockSize);
		}
		Vector3 ps = MapKit.PlayerSpot(s);
		ps.Y = s.Position.Y;
		Vector3 face = Vector3.Transform(Vector3.UnitZ, q) * -1f;      // facing yaw + pi = toward the safe
		Point? prev = null;
		for (int i = 0; i <= 24; i++)
		{
			double a = i * Math.PI * 2 / 24;
			bool ok = _vp.WorldToView(ps + new Vector3((float)Math.Cos(a) * 0.3f, 0.03f, (float)Math.Sin(a) * 0.3f), out Point p);
			if (ok && prev.HasValue)
			{
				dc.DrawLine(SpotPen, prev.Value, p);
			}
			prev = ok ? p : (Point?)null;
		}
		if (_vp.WorldToView(ps + new Vector3(0, 0.03f, 0), out Point c0) && _vp.WorldToView(ps + face * 0.5f + new Vector3(0, 0.03f, 0), out Point c1))
		{
			dc.DrawLine(SpotPen, c0, c1);
			FormattedText ft = o.Txt("player kneels here (faces the safe)", 10, TextBrush);
			dc.DrawText(ft, new Point(c0.X - ft.Width / 2, c0.Y + 6));
		}
	}

	private static Color TeamColor(SpotKind k) => k is SpotKind.Intro0 or SpotKind.Lockbox0 ? Color.FromRgb(0x4A, 0xA8, 0xFF) : k is SpotKind.Intro1 or SpotKind.Lockbox1 ? Color.FromRgb(0xFF, 0x8A, 0x3A) : k == SpotKind.Respawn ? Color.FromRgb(0x5F, 0xC4, 0x6A) : Color.FromRgb(0xE8, 0xC8, 0x4A);

	private void Line3(DrawingContext dc, Pen pen, Vector3 a, Vector3 b)
	{
		if (_vp.WorldToView(a, out Point pa) && _vp.WorldToView(b, out Point pb) && (pa - pb).Length < 1500)
		{
			dc.DrawLine(pen, pa, pb);
		}
	}

	/// <summary>Wire box (width x height x depth, metres) standing on pos, turned by yaw (forward = sin, cos).</summary>
	private void WireBox(DrawingContext dc, Pen pen, Vector3 pos, float yaw, float w, float h, float d)
	{
		Vector3 fwd = new Vector3(MathF.Sin(yaw), 0, MathF.Cos(yaw)), right = new Vector3(fwd.Z, 0, -fwd.X);
		Vector3[] bot = new Vector3[4];
		for (int i = 0; i < 4; i++)
		{
			bot[i] = pos + right * (i is 0 or 3 ? -w / 2 : w / 2) + fwd * (i < 2 ? -d / 2 : d / 2);
		}
		int[] ring = { 0, 1, 3, 2 };
		for (int i = 0; i < 4; i++)
		{
			Vector3 a = bot[ring[i]], b = bot[ring[(i + 1) % 4]], up = new Vector3(0, h, 0);
			Line3(dc, pen, a, b);
			Line3(dc, pen, a + up, b + up);
			Line3(dc, pen, a, a + up);
		}
	}

	private void Arrow(DrawingContext dc, Pen pen, Vector3 from, float yaw, float len)
	{
		Vector3 fwd = new Vector3(MathF.Sin(yaw), 0, MathF.Cos(yaw)), right = new Vector3(fwd.Z, 0, -fwd.X), tip = from + fwd * len;
		Line3(dc, pen, from, tip);
		Line3(dc, pen, tip, tip - fwd * 0.3f + right * 0.16f);
		Line3(dc, pen, tip, tip - fwd * 0.3f - right * 0.16f);
	}

	/// <summary>The armed marker as a wire silhouette on the surface under the mouse: character (intro / respawn), crate (supply box), safe (lockbox), disc (items), team colour, forward arrow.</summary>
	private void DrawGhost(DrawingContext dc, OverlaySurface o)
	{
		if (!Ghost.HasValue)
		{
			return;
		}
		var (pos, yaw, kind, label) = Ghost.Value;
		Pen pen = FzP(new Pen(new SolidColorBrush(TeamColor(kind)), 2.2));
		Pen thin = GhostPen;
		Vector3 p = pos + new Vector3(0, 0.03f, 0);
		DrawCircle(dc, p, 0.45f, pen, "", o, TextBrush);
		switch (kind)
		{
		case SpotKind.Box:
			WireBox(dc, pen, p, yaw, 0.9f, 0.6f, 0.6f);
			break;
		case SpotKind.Lockbox0:
		case SpotKind.Lockbox1:
			WireBox(dc, pen, p, yaw, 0.8f, 1.1f, 0.55f);
			break;
		case SpotKind.Intro0:
		case SpotKind.Intro1:
		case SpotKind.Respawn:
			WireBox(dc, thin, p, yaw, 0.5f, 1.7f, 0.3f);
			DrawCircle(dc, p + new Vector3(0, 1.55f, 0), 0.13f, pen, "", o, TextBrush);
			break;
		default:
			WireBox(dc, thin, p, yaw, 0.35f, 0.35f, 0.35f);
			break;
		}
		Arrow(dc, pen, p + new Vector3(0, 0.04f, 0), yaw, 1.3f);
		if (_vp.WorldToView(pos + new Vector3(0, 2.0f, 0), out Point lp))
		{
			FormattedText ft = o.Txt($"{label}  yaw {((yaw * 180f / MathF.PI) % 360f + 360f) % 360f:0}", 11, TextBrush);
			dc.DrawText(ft, new Point(lp.X - ft.Width / 2, lp.Y - ft.Height));
		}
	}

	private void DrawYawRing(DrawingContext dc, List<Spawner> sel)
	{
		if (!YawRingEnabled || Ghost.HasValue || sel.Count != 1 || YawRingFilter == null || !YawRingFilter(sel[0]))
		{
			return;
		}
		Spawner s = sel[0];
		float yaw = MapKit.YawOf(s.EffectiveRotationQuaternion);
		Vector3 c = s.Position + new Vector3(0, 0.05f, 0);
		Point? prev = null;
		for (int i = 0; i <= 72; i++)
		{
			double a = i * Math.PI * 2 / 72;
			bool ok = _vp.WorldToView(c + new Vector3((float)Math.Sin(a), 0, (float)Math.Cos(a)) * YawRingRadius, out Point p);
			if (ok && prev.HasValue && (p - prev.Value).Length < 600)
			{
				dc.DrawLine(RingPen, prev.Value, p);
			}
			prev = ok ? p : (Point?)null;
		}
		Vector3 knob = c + new Vector3(MathF.Sin(yaw), 0, MathF.Cos(yaw)) * YawRingRadius;
		Line3(dc, RingPen, c, knob);
		if (_vp.WorldToView(knob, out Point kp))
		{
			dc.DrawEllipse(RingKnob, GhostPen, kp, 7, 7);
		}
	}

	private void DrawCircle(DrawingContext dc, Vector3 c, float r, Pen pen, string label, OverlaySurface o, Brush b)
	{
		Point? prev = null;
		Point? labelAt = null;
		for (int i = 0; i <= 72; i++)
		{
			double a = i * Math.PI * 2 / 72;
			bool ok = _vp.WorldToView(c + new Vector3((float)Math.Cos(a) * r, 0, (float)Math.Sin(a) * r), out Point p);
			if (ok && prev.HasValue && (p - prev.Value).Length < 600)
			{
				dc.DrawLine(pen, prev.Value, p);
			}
			if (ok && i == 0)
			{
				labelAt = p;
			}
			prev = ok ? p : (Point?)null;
		}
		if (labelAt.HasValue && label.Length > 0)
		{
			FormattedText ft = o.Txt(label, 11, b);
			dc.DrawText(ft, new Point(labelAt.Value.X + 4, labelAt.Value.Y - 14));
		}
	}

	private void DrawCrate(DrawingContext dc, Spawner s, bool selected, OverlaySurface o)
	{
		Quaternion q = s.EffectiveRotationQuaternion;
		Vector3 P(float x, float z, float y = 0.02f) => s.Position + Vector3.Transform(new Vector3(x, y, z), q);
		void Quad(float x0, float z0, float x1, float z1, Pen pen)
		{
			Vector3[] c = { P(x0, z0), P(x1, z0), P(x1, z1), P(x0, z1) };
			for (int i = 0; i < 4; i++)
			{
				if (_vp.WorldToView(c[i], out Point a) && _vp.WorldToView(c[(i + 1) % 4], out Point b))
				{
					dc.DrawLine(pen, a, b);
				}
			}
		}
		Quad(-MapKit.CrateHalfX, -MapKit.CrateHalfZ, MapKit.CrateHalfX, MapKit.CrateHalfZ, CratePen);
		if (!selected)
		{
			return;
		}
		Quad(-MapKit.CrateHalfX, MapKit.CrateHalfZ, MapKit.CrateHalfX, MapKit.CrateHalfZ + 0.9f, KneelPen);   // >= 0.9 m free in front (kneel to open)
		for (int i = 0; i < MapKit.CrateSlots.Length; i++)
		{
			float[] v = MapKit.CrateSlots[i];
			if (_vp.WorldToView(P(v[0], v[2], v[1]), out Point p))
			{
				dc.DrawEllipse(SlotBrush, null, p, 3.5, 3.5);
				if (i < 4)
				{
					FormattedText ft = o.Txt((i + 1).ToString(), 9, TextBrush);
					dc.DrawText(ft, new Point(p.X + 4, p.Y - 12));
				}
			}
		}
		if (_vp.WorldToView(P(0, MapKit.CrateHalfZ + 0.45f), out Point f))
		{
			FormattedText ft = o.Txt("front / kneel zone 0.9 m", 10, TextBrush);
			dc.DrawText(ft, new Point(f.X - ft.Width / 2, f.Y));
		}
	}
}

/// <summary>Map check panel: floating / sunk markers and rule violations, double-click selects + frames, one-click snap of the flagged ones,
/// save + editor_apply dry run (and the real apply) with the output shown below.</summary>
public sealed class MapCheckWindow : Window
{
	private readonly ListBox _list = new ListBox();
	private readonly TextBox _out = new TextBox { IsReadOnly = true, FontFamily = new FontFamily("Consolas"), FontSize = 12, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, TextWrapping = TextWrapping.NoWrap };
	private readonly TextBlock _summary = new TextBlock { Margin = new Thickness(0, 0, 0, 6) };
	private List<MapKit.Issue> _issues = new List<MapKit.Issue>();

	public Func<List<MapKit.Issue>>? Run;
	public Action<Spawner>? Focus;
	public Action<List<Spawner>>? SnapFlagged;
	public Action<bool>? Apply;   // true = write (--apply)

	public MapCheckWindow(Window owner)
	{
		Owner = owner;
		Title = "Map Check";
		Width = 760;
		Height = 640;
		WindowStyling.Apply(this);
		Background = new SolidColorBrush(Color.FromRgb(0x25, 0x25, 0x26));
		Foreground = new SolidColorBrush(Color.FromRgb(0xDD, 0xDD, 0xDD));
		_list.Background = new SolidColorBrush(Color.FromRgb(0x1E, 0x1E, 0x1E));
		_list.Foreground = Foreground;
		_list.BorderThickness = new Thickness(1);
		_out.Background = new SolidColorBrush(Color.FromRgb(0x1E, 0x1E, 0x1E));
		_out.Foreground = new SolidColorBrush(Color.FromRgb(0xC8, 0xE0, 0xC8));
		_summary.Foreground = Foreground;
		_list.MouseDoubleClick += (_, _) =>
		{
			if (_list.SelectedIndex >= 0 && _list.SelectedIndex < _issues.Count && _issues[_list.SelectedIndex].Spawner != null)
			{
				Focus?.Invoke(_issues[_list.SelectedIndex].Spawner!);
			}
		};
		Button B(string text, string tip, Action a)
		{
			Button b = new Button { Content = text, ToolTip = tip, Padding = new Thickness(10, 3, 10, 3), Margin = new Thickness(0, 0, 6, 0) };
			b.Click += (_, _) => a();
			return b;
		}
		StackPanel bar = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 6) };
		bar.Children.Add(B("Re-check", "Run all checks again", Refresh));
		bar.Children.Add(B("Snap flagged to surface", "Drop every flagged marker onto the surface under it", () =>
		{
			SnapFlagged?.Invoke(_issues.Where(i => i.Spawner != null && i.Level != MapKit.Severity.Info && (i.Text.Contains("surface") || i.Text.Contains("floats") || i.Text.Contains("sunk"))).Select(i => i.Spawner!).Distinct().ToList());
			Refresh();
		}));
		bar.Children.Add(B("Save + apply (dry run)", "Saves the scene, then runs tools/maps/editor_apply.py without --apply: lists what would change in data/*.json, sp_maps.json, medkits.h, itemspots.h", () => Apply?.Invoke(false)));
		bar.Children.Add(B("Save + APPLY", "Saves, then editor_apply.py --apply: writes the repo data files and rebuilds the level pak", () => Apply?.Invoke(true)));
		Grid g = new Grid { Margin = new Thickness(10) };
		g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
		g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
		g.RowDefinitions.Add(new RowDefinition { Height = new GridLength(3, GridUnitType.Star) });
		g.RowDefinitions.Add(new RowDefinition { Height = new GridLength(2, GridUnitType.Star) });
		Grid.SetRow(bar, 0);
		Grid.SetRow(_summary, 1);
		Grid.SetRow(_list, 2);
		Grid.SetRow(_out, 3);
		_out.Margin = new Thickness(0, 6, 0, 0);
		g.Children.Add(bar);
		g.Children.Add(_summary);
		g.Children.Add(_list);
		g.Children.Add(_out);
		Content = g;
	}

	public void Refresh()
	{
		if (Run == null)
		{
			return;
		}
		_issues = Run().OrderByDescending(i => i.Level).ThenBy(i => i.Spawner?.SpawnerName ?? "").ToList();
		_list.Items.Clear();
		foreach (MapKit.Issue i in _issues)
		{
			_list.Items.Add(new ListBoxItem
			{
				Content = (i.Spawner != null ? i.Spawner.SpawnerName + ": " : "") + i.Text,
				ToolTip = i.Text,
				Foreground = i.Level == MapKit.Severity.Error ? new SolidColorBrush(Color.FromRgb(0xFF, 0x6B, 0x6B)) : i.Level == MapKit.Severity.Warn ? new SolidColorBrush(Color.FromRgb(0xFF, 0xC0, 0x50)) : i.Text.StartsWith("OK:", StringComparison.Ordinal) ? new SolidColorBrush(Color.FromRgb(0x6C, 0xD0, 0x78)) : new SolidColorBrush(Color.FromRgb(0xA8, 0xA8, 0xA8))   // design pass: passing checks green
			});
		}
		int e = _issues.Count(i => i.Level == MapKit.Severity.Error), w = _issues.Count(i => i.Level == MapKit.Severity.Warn);
		int ok = _issues.Count(i => i.Level == MapKit.Severity.Info && i.Text.StartsWith("OK:", StringComparison.Ordinal));
		_summary.Text = _issues.Count == 0 ? "No problems found." : $"{e} error(s), {w} warning(s), {_issues.Count - e - w - ok} note(s), {ok} passed. Double-click a row to select and frame the marker.";
	}

	public void SetOutput(string text)
	{
		_out.Text = text;
		_out.ScrollToEnd();
	}

	public void AppendOutput(string line)
	{
		_out.AppendText(line + Environment.NewLine);
		_out.ScrollToEnd();
	}
}
