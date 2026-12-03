using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Numerics;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using TLOUSceneEditor.Core;

namespace TLOUSceneEditor.Unity;

/// <summary>
/// SDK phase 1 (re/sdk-plan/PLAN.md): the Asset Viewer's model view. A CPU rasterizer on a background thread like SpinPreview (z-buffer,
/// two-sided lambert, albedo + alpha cut-out from the game's texture dicts), but interactive (left drag orbit, right / middle drag pan, wheel zoom,
/// double click reset), with per-part visibility and an optional per-frame vertex source (CPU-skinned characters). No GPU work: the scene
/// renderer keeps all VRAM (Filament aborts when VRAM runs out while the game is running).
/// </summary>
public sealed class SdkView
{
	public sealed class Part
	{
		public string Name = "";
		public int[] I = Array.Empty<int>();
		public byte[]? Tex;
		public int TW, TH;
		public byte[]? Op;
		public int OW, OH;
		public Vector3 Base = new Vector3(0.6f);
		public bool Visible = true;
		public MapMaterial? Material;
		private bool? _soft;

		/// <summary>Hair, beard, brow and lash cards: alpha-blended over an alpha-tested core in game. The CPU preview draws them with
		/// a screen-door cut (the opacity against an ordered dither), so the supersampled frame gets soft, see-through strands, not a
		/// ragged hard edge.</summary>
		public bool Soft => _soft ??= Op != null && SoftName.IsMatch(Name + " " + (Material?.Name ?? ""));
	}

	private static readonly System.Text.RegularExpressions.Regex SoftName = new System.Text.RegularExpressions.Regex(
		@"hair|beard|brow|lash|stubble|mustache|moustache|fuzz|fur[-_ ]", System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.Compiled);

	// 4 x 4 ordered dither thresholds (Bayer), the screen-door cut of the soft cards
	private static readonly float[] Bayer = new[] { 0, 8, 2, 10, 12, 4, 14, 6, 3, 11, 1, 9, 15, 7, 13, 5 }.Select(v => (v + 0.5f) / 16f).ToArray();

	public sealed class Model
	{
		public string Name = "";
		public Vector3[] V = Array.Empty<Vector3>();
		public Vector3[] N = Array.Empty<Vector3>();
		public Vector2[]? UV;
		public List<Part> Parts = new List<Part>();
		public Vector3 Center;
		public float Radius = 1;
		public int Tris => Parts.Sum(p => p.I.Length / 3);

		/// <summary>Per-frame vertex source (skinned characters): fills V for the time in seconds; null = static.</summary>
		public Action<double, Vector3[]>? Animate;

		public void Fit()
		{
			Vector3 lo = new Vector3(float.MaxValue), hi = new Vector3(float.MinValue);
			foreach (Vector3 v in V)
			{
				lo = Vector3.Min(lo, v);
				hi = Vector3.Max(hi, v);
			}
			if (V.Length == 0)
			{
				lo = hi = Vector3.Zero;
			}
			Center = (lo + hi) * 0.5f;
			Radius = Math.Max(0.01f, (hi - lo).Length() * 0.5f);
		}

		public void Normals()
		{
			if (N.Length != V.Length)
			{
				N = new Vector3[V.Length];
			}
			else
			{
				Array.Clear(N);
			}
			int n = V.Length;
			foreach (Part p in Parts)
			{
				for (int k = 0; k + 2 < p.I.Length; k += 3)
				{
					int a = p.I[k], b = p.I[k + 1], c = p.I[k + 2];
					if ((uint)a >= n || (uint)b >= n || (uint)c >= n)
					{
						continue;
					}
					Vector3 fn = Vector3.Cross(V[b] - V[a], V[c] - V[a]);
					N[a] += fn;
					N[b] += fn;
					N[c] += fn;
				}
			}
			for (int i = 0; i < n; i++)
			{
				float l = N[i].Length();
				N[i] = l > 1e-12f ? N[i] / l : Vector3.UnitY;
			}
		}
	}

	public int W { get; private set; }
	public int H { get; private set; }
	public WriteableBitmap Bitmap { get; private set; }
	public readonly Image Image;
	public readonly Border Host;

	/// <summary>Camera: yaw / pitch (radians), zoom (1 = fit), pan (pixels of the view).</summary>
	public float Yaw = 2.5f, Pitch = 0.25f, Zoom = 1f;

	/// <summary>Reset / start camera: weapons point down +Z (side view = yaw 90 deg), characters face +Z (front = yaw 0).</summary>
	public float DefaultYaw = 2.5f, DefaultPitch = 0.25f, DefaultZoom = 1f;
	public Vector2 Pan;
	public bool Paused;
	public double Time;
	public float Speed = 1f;

	/// <summary>Seconds of animation time, posted on the UI thread after each rendered frame.</summary>
	public event Action<double>? Frame;

	private readonly Dispatcher _ui;
	private readonly object _gate = new object();
	private Model? _model;
	private bool _dirty = true;
	private int _wantW, _wantH;   // the size of the picture area (AutoSize), taken over at the start of the next frame
	private Thread? _thread;
	private int _posted;
	private bool _dragging;
	private readonly Stopwatch _clock = Stopwatch.StartNew();

	public SdkView(int w = 720, int h = 540)
	{
		W = w;
		H = h;
		_ui = Dispatcher.CurrentDispatcher;
		Bitmap = new WriteableBitmap(W, H, 96, 96, PixelFormats.Pbgra32, null);
		Image = new Image { Source = Bitmap, Stretch = Stretch.Uniform };
		RenderOptions.SetBitmapScalingMode(Image, BitmapScalingMode.HighQuality);
		Host = new Border { Background = new RadialGradientBrush(Color.FromRgb(0x4A, 0x4C, 0x50), Color.FromRgb(0x1E, 0x1F, 0x21)) { Center = new Point(0.5, 0.42), GradientOrigin = new Point(0.5, 0.42), RadiusX = 0.75, RadiusY = 0.85 }, Child = Image, ClipToBounds = true, Focusable = true };
		Point last = default;
		MouseButton btn = MouseButton.Left;
		Host.MouseDown += (_, e) =>
		{
			if (e.ClickCount == 2 && e.ChangedButton == MouseButton.Left)
			{
				ResetCamera();
				return;
			}
			last = e.GetPosition(Host);
			btn = e.ChangedButton;
			_dragging = true;
			Host.CaptureMouse();
			Host.Focus();
		};
		Host.MouseUp += (_, _) =>
		{
			_dragging = false;
			Host.ReleaseMouseCapture();
			Invalidate();
		};
		Host.MouseMove += (_, e) =>
		{
			if (!_dragging)
			{
				return;
			}
			Point p = e.GetPosition(Host);
			double dx = p.X - last.X, dy = p.Y - last.Y;
			last = p;
			double k = Host.ActualWidth > 1 ? W / Math.Max(1.0, Math.Min(Host.ActualWidth, Host.ActualHeight * W / H)) : 1;
			if (btn == MouseButton.Left)
			{
				Yaw += (float)(dx * 0.01);
				Pitch = Math.Clamp(Pitch + (float)(dy * 0.01), -1.5f, 1.5f);
			}
			else
			{
				Pan += new Vector2((float)(dx * k), (float)(dy * k));
			}
			Invalidate();
		};
		Host.MouseWheel += (_, e) =>
		{
			Zoom = Math.Clamp(Zoom * (e.Delta > 0 ? 1.15f : 1f / 1.15f), 0.1f, 40f);
			Invalidate();
		};
	}

	/// <summary>The picture always has the size of the area it is shown in (capped, it is drawn on the CPU).</summary>
	public void AutoSize()
	{
		Host.SizeChanged += (_, _) =>
		{
			double d = VisualTreeHelper.GetDpi(Host).DpiScaleX, w = Host.ActualWidth * d, h = Host.ActualHeight * d;
			if (w < 16 || h < 16)
			{
				return;
			}
			double k = Math.Min(1, Math.Sqrt(1.5e6 / (w * h)));
			lock (_gate)
			{
				_wantW = (int)(w * k);
				_wantH = (int)(h * k);
			}
			Invalidate();
		};
	}

	public void ResetCamera()
	{
		Yaw = DefaultYaw;
		Pitch = DefaultPitch;
		Zoom = DefaultZoom;
		Pan = Vector2.Zero;
		Invalidate();
	}

	public Model? Current
	{
		get
		{
			lock (_gate)
			{
				return _model;
			}
		}
	}

	/// <summary>Shows a model (null = clear). The render thread starts on the first call.</summary>
	public void SetModel(Model? m)
	{
		lock (_gate)
		{
			_model = m;
			Time = 0;
			_dirty = true;
			if (_thread == null)
			{
				_thread = new Thread(Loop) { IsBackground = true, Name = "sdk-view", Priority = ThreadPriority.BelowNormal };
				_thread.Start();
			}
			Monitor.PulseAll(_gate);
		}
	}

	public void Invalidate()
	{
		lock (_gate)
		{
			_dirty = true;
			Monitor.PulseAll(_gate);
		}
	}

	private void Loop()
	{
		byte[] px = new byte[W * H * 4];
		double lastT = _clock.Elapsed.TotalSeconds;
		while (true)
		{
			Model? m;
			lock (_gate)
			{
				while (!_dirty && (_model?.Animate == null || Paused))
				{
					Monitor.Wait(_gate, 500);
					lastT = _clock.Elapsed.TotalSeconds;
				}
				_dirty = false;
				m = _model;
				if (_wantW > 0 && (_wantW != W || _wantH != H))
				{
					W = _wantW;
					H = _wantH;
					px = new byte[W * H * 4];
				}
			}
			long t0 = _clock.ElapsedMilliseconds;
			double now = _clock.Elapsed.TotalSeconds;
			try
			{
				if (m?.Animate != null)
				{
					if (!Paused)
					{
						Time += (now - lastT) * Speed;
					}
					m.Animate(Time, m.V);
					m.Normals();
				}
				lastT = now;
				RenderFrame(m, px, m?.Animate != null || _dragging);
				Post(px, Time, W, H);
			}
			catch (Exception ex)
			{
				Log.Warn("sdk view: " + ex.Message);
				lock (_gate)
				{
					if (_model == m)
					{
						_model = null;
					}
				}
			}
			int wait = 33 - (int)(_clock.ElapsedMilliseconds - t0);
			Thread.Sleep(Math.Max(5, wait));
		}
	}

	private void Post(byte[] px, double time, int w, int h)
	{
		if (Interlocked.CompareExchange(ref _posted, 1, 0) != 0)
		{
			lock (_gate)
			{
				_dirty = true;   // (the window is still busy with the last picture: draw this one again)
			}
			return;
		}
		byte[] copy = (byte[])px.Clone();
		_ui.BeginInvoke(new Action(() =>
		{
			try
			{
				if (Bitmap.PixelWidth != w || Bitmap.PixelHeight != h)
				{
					Bitmap = new WriteableBitmap(w, h, 96, 96, PixelFormats.Pbgra32, null);
					Image.Source = Bitmap;
				}
				Bitmap.WritePixels(new Int32Rect(0, 0, w, h), copy, w * 4, 0);
				Frame?.Invoke(time);
			}
			finally
			{
				Interlocked.Exchange(ref _posted, 0);
			}
		}), DispatcherPriority.Render);
	}

	/// <summary>Renders one frame into BGRA premultiplied pixels (also used by the self-test, no thread).</summary>
	public void RenderFrame(Model? m, byte[] px, bool fast)
	{
		Array.Clear(px);
		if (m == null || m.V.Length == 0)
		{
			return;
		}
		int tris = m.Parts.Where(p => p.Visible).Sum(p => p.I.Length / 3);
		int ss = !fast && tris <= 150000 ? 2 : 1;
		int WW = W * ss, HH = H * ss;
		if (_z.Length != WW * HH)
		{
			_z = new float[WW * HH];
			_r = new float[WW * HH];
			_g = new float[WW * HH];
			_b = new float[WW * HH];
			_hit = new bool[WW * HH];
		}
		Array.Fill(_z, float.MaxValue);
		Array.Clear(_hit);
		Quaternion q = Quaternion.Concatenate(Quaternion.CreateFromAxisAngle(Vector3.UnitY, Yaw), Quaternion.CreateFromAxisAngle(Vector3.UnitX, Pitch));
		float scale = Math.Min(WW, HH) * 0.45f / m.Radius * Zoom;
		Vector3 light = Vector3.Normalize(new Vector3(-0.45f, 0.75f, 0.6f));
		int n = m.V.Length;
		if (_t.Length < n)
		{
			_t = new Vector3[n];
			_sh = new float[n];
		}
		float cx = WW * 0.5f + Pan.X * ss, cy = HH * 0.5f + Pan.Y * ss;
		for (int i = 0; i < n; i++)
		{
			Vector3 v = Vector3.Transform(m.V[i] - m.Center, q);
			_t[i] = new Vector3(cx + v.X * scale, cy - v.Y * scale, -v.Z);
			Vector3 nn = i < m.N.Length ? Vector3.Transform(m.N[i], q) : Vector3.UnitY;
			float d = Vector3.Dot(nn, light);
			_sh[i] = 0.30f + 0.80f * MathF.Abs(d) * (d >= 0 ? 1f : 0.55f);
		}
		foreach (Part p in m.Parts)
		{
			if (!p.Visible)
			{
				continue;
			}
			for (int k = 0; k + 2 < p.I.Length; k += 3)
			{
				int i0 = p.I[k], i1 = p.I[k + 1], i2 = p.I[k + 2];
				if ((uint)i0 >= n || (uint)i1 >= n || (uint)i2 >= n)
				{
					continue;
				}
				Tri(m, p, i0, i1, i2, WW, HH);
			}
		}
		float inv = 1f / (ss * ss);
		for (int y = 0; y < H; y++)
		{
			for (int x = 0; x < W; x++)
			{
				float r = 0, g = 0, b = 0, cov = 0;
				for (int sy = 0; sy < ss; sy++)
				{
					for (int sx = 0; sx < ss; sx++)
					{
						int o = (y * ss + sy) * WW + x * ss + sx;
						if (_hit[o])
						{
							r += _r[o];
							g += _g[o];
							b += _b[o];
							cov += 1;
						}
					}
				}
				if (cov == 0)
				{
					continue;
				}
				int po = (y * W + x) * 4;
				px[po + 0] = (byte)Math.Clamp(b * inv * 255f, 0, 255);
				px[po + 1] = (byte)Math.Clamp(g * inv * 255f, 0, 255);
				px[po + 2] = (byte)Math.Clamp(r * inv * 255f, 0, 255);
				px[po + 3] = (byte)Math.Clamp(cov * inv * 255f, 0, 255);
			}
		}
	}

	private float[] _z = Array.Empty<float>();
	private float[] _r = Array.Empty<float>(), _g = Array.Empty<float>(), _b = Array.Empty<float>();
	private bool[] _hit = Array.Empty<bool>();
	private Vector3[] _t = Array.Empty<Vector3>();
	private float[] _sh = Array.Empty<float>();

	private void Tri(Model m, Part p, int i0, int i1, int i2, int WW, int HH)
	{
		Vector3 a = _t[i0], b = _t[i1], c = _t[i2];
		int minX = Math.Max(0, (int)MathF.Floor(MathF.Min(a.X, MathF.Min(b.X, c.X))));
		int maxX = Math.Min(WW - 1, (int)MathF.Ceiling(MathF.Max(a.X, MathF.Max(b.X, c.X))));
		int minY = Math.Max(0, (int)MathF.Floor(MathF.Min(a.Y, MathF.Min(b.Y, c.Y))));
		int maxY = Math.Min(HH - 1, (int)MathF.Ceiling(MathF.Max(a.Y, MathF.Max(b.Y, c.Y))));
		if (minX > maxX || minY > maxY)
		{
			return;
		}
		float area = (b.X - a.X) * (c.Y - a.Y) - (b.Y - a.Y) * (c.X - a.X);
		if (MathF.Abs(area) < 1e-8f)
		{
			return;
		}
		float inv = 1f / area;
		Vector2 u0 = default, u1 = default, u2 = default;
		bool hasUv = m.UV != null;
		bool tex = p.Tex != null && hasUv;
		bool op = p.Op != null && hasUv;
		bool soft = op && p.Soft;
		if (hasUv)
		{
			u0 = m.UV![i0];
			u1 = m.UV[i1];
			u2 = m.UV[i2];
		}
		float s0 = _sh[i0], s1 = _sh[i1], s2 = _sh[i2];
		for (int y = minY; y <= maxY; y++)
		{
			float py = y + 0.5f;
			for (int x = minX; x <= maxX; x++)
			{
				float pxf = x + 0.5f;
				float w0 = ((b.X - pxf) * (c.Y - py) - (b.Y - py) * (c.X - pxf)) * inv;
				float w1 = ((c.X - pxf) * (a.Y - py) - (c.Y - py) * (a.X - pxf)) * inv;
				float w2 = 1f - w0 - w1;
				if (w0 < 0 || w1 < 0 || w2 < 0)
				{
					continue;
				}
				float depth = w0 * a.Z + w1 * b.Z + w2 * c.Z;
				int o = y * WW + x;
				if (depth >= _z[o])
				{
					continue;
				}
				float cr = p.Base.X, cg = p.Base.Y, cb = p.Base.Z;
				if (tex || op)
				{
					float u = w0 * u0.X + w1 * u1.X + w2 * u2.X;
					float v = w0 * u0.Y + w1 * u1.Y + w2 * u2.Y;
					u -= MathF.Floor(u);
					v -= MathF.Floor(v);
					if (op)
					{
						int ox = Math.Min(p.OW - 1, (int)(u * p.OW)), oy = Math.Min(p.OH - 1, (int)(v * p.OH));
						int ov = p.Op![(oy * p.OW + ox) * 4];
						// (the hard cut keeps an opacity of 128 / 3 and up: the soft cards keep a pixel where the opacity, scaled so
						// that cut sits at one half, is over its dither threshold)
						if (soft ? Math.Min(1f, ov * 3f / 256f) < Bayer[(y & 3) * 4 + (x & 3)] : ov * 3 < 128)
						{
							continue;
						}
					}
					if (tex)
					{
						int tx = Math.Min(p.TW - 1, (int)(u * p.TW)), ty = Math.Min(p.TH - 1, (int)(v * p.TH));
						int to = (ty * p.TW + tx) * 4;
						cr = p.Tex![to] / 255f;
						cg = p.Tex[to + 1] / 255f;
						cb = p.Tex[to + 2] / 255f;
					}
				}
				float s = w0 * s0 + w1 * s1 + w2 * s2;
				_z[o] = depth;
				_r[o] = Math.Min(1f, cr * s);
				_g[o] = Math.Min(1f, cg * s);
				_b[o] = Math.Min(1f, cb * s);
				_hit[o] = true;
			}
		}
	}

	// ------------------------------------------------------------------ model builders

	/// <summary>Texture bytes for a material slot: the full-size copy from the game's dicts (largest side `cap`), else the pak's stub.</summary>
	public static (byte[]? D, int W, int H) LoadTexture(MapTexture? t, int cap, Dictionary<MapTexture, (byte[]?, int, int)> cache)
	{
		if (t == null)
		{
			return (null, 0, 0);
		}
		if (cache.TryGetValue(t, out var r))
		{
			return r;
		}
		bool dict = false;
		try
		{
			if (!string.IsNullOrEmpty(SpinPreview.GameMain))
			{
				TextureDictionary.GameMainDir ??= SpinPreview.GameMain;
				dict = TextureDictionary.EnsureIndex();
			}
		}
		catch
		{
		}
		if (dict && t.LoadFull(cap) && t.Full != null)
		{
			r = (t.Full, t.FullW, t.FullH);
		}
		else
		{
			byte[]? s = t.Rgba();
			r = s != null ? (s, t.Width, t.Height) : (null, 0, 0);
		}
		cache[t] = r;
		return r;
	}

	/// <summary>A static model from submeshes (one part per submesh, merged vertex arrays).</summary>
	public static Model FromMeshes(string name, List<MeshData> meshes, int texCap = 512)
	{
		Model m = new Model { Name = name };
		List<Vector3> v = new List<Vector3>();
		List<Vector2> uv = new List<Vector2>();
		bool anyUv = meshes.Any(x => x.UVs != null && x.UVs.Count == x.Vertices.Count);
		Dictionary<MapTexture, (byte[]?, int, int)> cache = new Dictionary<MapTexture, (byte[]?, int, int)>();
		foreach (MeshData md in meshes)
		{
			int nv = md.Vertices.Count;
			if (nv == 0 || md.Indices.Count < 3)
			{
				continue;
			}
			int baseV = v.Count;
			v.AddRange(md.Vertices);
			bool mine = md.UVs != null && md.UVs.Count == nv;
			if (anyUv)
			{
				if (mine)
				{
					uv.AddRange(md.UVs!);
				}
				else
				{
					uv.AddRange(Enumerable.Repeat(Vector2.Zero, nv));
				}
			}
			Part p = new Part { Name = string.IsNullOrEmpty(md.Name) ? "submesh " + m.Parts.Count : md.Name, I = md.Indices.Select(i => i + baseV).ToArray(), Material = md.Material };
			if (md.Material != null)
			{
				p.Base = md.Material.BaseColor;
				if (mine)
				{
					(p.Tex, p.TW, p.TH) = LoadTexture(md.Material.Albedo, texCap, cache);
					if (md.Material.AlphaTested)
					{
						(p.Op, p.OW, p.OH) = LoadTexture(md.Material.Opacity, texCap, cache);
					}
				}
			}
			m.Parts.Add(p);
		}
		m.V = v.ToArray();
		m.UV = anyUv ? uv.ToArray() : null;
		m.Fit();
		m.Normals();
		return m;
	}

	/// <summary>A CPU-skinned stage look (StagePoses): one part per look part, split per submesh where the part's game meshes line up with
	/// the baked index ranges (then each submesh gets its own albedo), else one part with the first albedo found.</summary>
	/// <param name="leaves">the game submesh name of each baked part (composer bakes): matched by name first, so a part whose index count
	/// the bake changed (degenerate triangles of mod-built paks) still gets its own material.</param>
	public static Model FromSkin(string name, StagePoses.Skin s, Func<string, List<MeshData>>? loader, int texCap = 512, IReadOnlyList<string>? leaves = null)
	{
		int partIndex = -1;
		Model m = new Model { Name = name, V = new Vector3[s.VCount] };
		for (int i = 0; i < s.VCount; i++)
		{
			m.V[i] = new Vector3(s.Pos[i * 3], s.Pos[i * 3 + 1], s.Pos[i * 3 + 2]);
		}
		if (s.Uv.Length >= s.VCount * 2)
		{
			m.UV = new Vector2[s.VCount];
			for (int i = 0; i < s.VCount; i++)
			{
				m.UV[i] = new Vector2(s.Uv[i * 2], s.Uv[i * 2 + 1]);
			}
		}
		Dictionary<MapTexture, (byte[]?, int, int)> cache = new Dictionary<MapTexture, (byte[]?, int, int)>();
		// the bake usually writes one part per game submesh (a look part name repeats once per submesh), so each baked part is first
		// matched to the ONE submesh with the same index count and UVs; else a run of submeshes (MatchSubmeshes); else one part
		Dictionary<string, List<MeshData>> byName = new Dictionary<string, List<MeshData>>(StringComparer.OrdinalIgnoreCase);
		foreach (var (first, count, pname) in s.Parts)
		{
			if (!byName.TryGetValue(pname, out List<MeshData>? meshes))
			{
				meshes = new List<MeshData>();
				try
				{
					meshes = loader?.Invoke(pname) ?? meshes;
				}
				catch (Exception ex)
				{
					Log.Warn($"sdk view: part {pname}: {ex.Message}");
				}
				meshes = meshes.Where(x => x.Indices.Count >= 3).ToList();
				byName[pname] = meshes;
			}
			int[] all = new int[count];
			Array.Copy(s.Idx, first, all, 0, Math.Min(count, s.Idx.Length - first));
			partIndex++;
			MeshData? named = leaves != null && partIndex < leaves.Count ? meshes.FirstOrDefault(x => x.Name == leaves[partIndex]) : null;
			if (named != null)
			{
				Part pn = new Part { Name = pname + " / " + named.Name, I = all, Material = named.Material };
				Dress(pn, named.Material, cache, texCap);
				m.Parts.Add(pn);
				continue;
			}
			MeshData? one = meshes.Where(x => x.Indices.Count == count).FirstOrDefault(x => MatchSubmeshes(new List<MeshData> { x }, all, m.UV) != null);
			if (one != null)
			{
				Part p1 = new Part { Name = pname + " / " + one.Name, I = all, Material = one.Material };
				Dress(p1, one.Material, cache, texCap);
				m.Parts.Add(p1);
				continue;
			}
			List<(MeshData Md, int At)>? order = meshes.Count > 1 && meshes.Sum(x => x.Indices.Count) == count ? MatchSubmeshes(meshes, all, m.UV) : null;
			if (order != null)
			{
				foreach (var (md, at) in order)
				{
					Part p = new Part { Name = pname + " / " + md.Name, I = all.Skip(at).Take(md.Indices.Count).ToArray(), Material = md.Material };
					Dress(p, md.Material, cache, texCap);
					m.Parts.Add(p);
				}
			}
			else
			{
				// no per-submesh match: the biggest submesh's albedo for the whole part, and no alpha cut (another submesh's mask would cut holes)
				MeshData? withTex = meshes.Where(x => x.Material?.Albedo != null).OrderByDescending(x => x.Indices.Count).FirstOrDefault() ?? meshes.FirstOrDefault();
				Part p = new Part { Name = pname, I = all, Material = withTex?.Material };
				Dress(p, withTex?.Material, cache, texCap);
				p.Op = null;
				m.Parts.Add(p);
			}
		}
		m.Fit();
		m.Normals();
		return m;
	}

	/// <summary>Which game submesh each run of the baked part's index list is: the bake merged the submeshes in its own order, so walk the
	/// list and, at each position, take the submesh whose first triangles carry the same UVs (null = no consistent match: one part).</summary>
	private static List<(MeshData, int)>? MatchSubmeshes(List<MeshData> meshes, int[] all, Vector2[]? skinUv)
	{
		if (skinUv == null || meshes.Any(x => x.UVs == null || x.UVs.Count != x.Vertices.Count))
		{
			return null;
		}
		List<MeshData> left = new List<MeshData>(meshes);
		List<(MeshData, int)> res = new List<(MeshData, int)>();
		int at = 0;
		while (left.Count > 0)
		{
			MeshData? hit = null;
			foreach (MeshData md in left)
			{
				if (at + md.Indices.Count > all.Length)
				{
					continue;
				}
				bool same = true;
				int probe = Math.Min(md.Indices.Count, 9);
				for (int k = 0; k < probe && same; k++)
				{
					int si = all[at + k], mi = md.Indices[k];
					same = (uint)si < (uint)skinUv.Length && (uint)mi < (uint)md.UVs!.Count && Vector2.DistanceSquared(skinUv[si], md.UVs[mi]) < 1e-6f;
				}
				if (same)
				{
					hit = md;
					break;
				}
			}
			if (hit == null)
			{
				return null;
			}
			res.Add((hit, at));
			at += hit.Indices.Count;
			left.Remove(hit);
		}
		return res;
	}

	private static void Dress(Part p, MapMaterial? mat, Dictionary<MapTexture, (byte[]?, int, int)> cache, int cap)
	{
		if (mat == null)
		{
			return;
		}
		p.Base = mat.BaseColor;
		(p.Tex, p.TW, p.TH) = LoadTexture(mat.Albedo, cap, cache);
		if (mat.AlphaTested)
		{
			(p.Op, p.OW, p.OH) = LoadTexture(mat.Opacity, cap, cache);
		}
	}
}
