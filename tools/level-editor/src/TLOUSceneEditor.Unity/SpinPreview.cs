using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Numerics;
using System.Threading;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using TLOUSceneEditor.Core;

namespace TLOUSceneEditor.Unity;

/// <summary>
/// a spinning, textured preview of one art group (the Place panel's vehicle list shows the hovered car). Same idea as AssetPreview: a CPU
/// rasterizer on a background thread (z-buffer, smooth lambert, albedo sampled per pixel, 2x supersampled), no GPU work beside the native scene
/// renderer. Textures: the full-size copy from the game's texture dicts (largest side 256), else the pak's stub, else the material's base colour.
/// Loaded models stay cached for the session.
/// </summary>
public sealed class SpinPreview
{
	public const int W = 300, H = 190;

	/// <summary>Game Main folder for the texture dicts (MainWindow sets it).</summary>
	public static string? GameMain;

	public readonly WriteableBitmap Bitmap = new WriteableBitmap(W, H, 96, 96, PixelFormats.Pbgra32, null);

	/// <summary>(art, status text) on the UI thread: "" when the model is shown.</summary>
	public event Action<string, string>? Status;

	private sealed class Part
	{
		public Vector3[] V = Array.Empty<Vector3>();
		public Vector3[] N = Array.Empty<Vector3>();
		public Vector2[]? UV;
		public int[] I = Array.Empty<int>();
		public byte[]? Tex;
		public int TW, TH;
		public byte[]? Op;
		public int OW, OH;
		public Vector3 Base = new Vector3(0.6f);
	}

	private sealed class Model
	{
		public List<Part> Parts = new List<Part>();
		public Vector3 Center;
		public float Radius = 1;
		public int Tris;
	}

	private static readonly Dictionary<string, Model?> Cache = new Dictionary<string, Model?>(StringComparer.OrdinalIgnoreCase);
	private readonly Dispatcher _ui;
	private readonly object _gate = new object();
	private string? _art;
	private Thread? _thread;
	private int _posted;
	private readonly Stopwatch _clock = Stopwatch.StartNew();

	public SpinPreview()
	{
		_ui = Dispatcher.CurrentDispatcher;
	}

	/// <summary>Spin this art group (null = stop).</summary>
	public void Show(string? art)
	{
		lock (_gate)
		{
			if (string.Equals(_art, art, StringComparison.OrdinalIgnoreCase))
			{
				return;
			}
			_art = art;
			if (art != null && _thread == null)
			{
				_thread = new Thread(Loop) { IsBackground = true, Name = "spin-preview", Priority = ThreadPriority.BelowNormal };
				_thread.Start();
			}
			Monitor.PulseAll(_gate);
		}
	}

	private void Loop()
	{
		byte[] px = new byte[W * H * 4];
		while (true)
		{
			string art;
			lock (_gate)
			{
				while (_art == null)
				{
					Monitor.Wait(_gate);
				}
				art = _art;
			}
			Model? m;
			bool known;
			lock (Cache)
			{
				known = Cache.TryGetValue(art, out m);
			}
			if (!known)
			{
				Post(art, "loading " + art + " ...");
				m = Prepare(art);
				lock (Cache)
				{
					Cache[art] = m;
				}
			}
			if (m == null)
			{
				Post(art, "no mesh for " + art);
				lock (_gate)
				{
					if (_art == art)
					{
						Monitor.Wait(_gate);   // nothing to spin until the art changes
					}
				}
				continue;
			}
			long t0 = _clock.ElapsedMilliseconds;
			float yaw = (float)(_clock.Elapsed.TotalSeconds * 0.9);   // ~7 s per turn
			try
			{
				Render(m, yaw, px);
				if (Interlocked.CompareExchange(ref _posted, 1, 0) == 0)
				{
					byte[] copy = (byte[])px.Clone();
					string a = art;
					_ui.BeginInvoke(new Action(() =>
					{
						try
						{
							Bitmap.WritePixels(new Int32Rect(0, 0, W, H), copy, W * 4, 0);
							Status?.Invoke(a, "");
						}
						finally
						{
							Interlocked.Exchange(ref _posted, 0);
						}
					}), DispatcherPriority.Render);
				}
			}
			catch (Exception ex)
			{
				Log.Warn($"spin preview {art}: {ex.Message}");
				lock (Cache)
				{
					Cache[art] = null;
				}
			}
			int wait = 33 - (int)(_clock.ElapsedMilliseconds - t0);
			Thread.Sleep(Math.Max(5, wait));
		}
	}

	private void Post(string art, string text)
	{
		_ui.BeginInvoke(new Action(() => Status?.Invoke(art, text)));
	}

	private static Model? Prepare(string art)
	{
		List<MeshData> meshes;
		try
		{
			meshes = AssetPreview.MeshLoader?.Invoke(art) ?? new List<MeshData>();
		}
		catch (Exception ex)
		{
			Log.Warn($"spin preview {art}: {ex.Message}");
			return null;
		}
		bool dict = false;
		try
		{
			if (!string.IsNullOrEmpty(GameMain))
			{
				TextureDictionary.GameMainDir ??= GameMain;
				dict = TextureDictionary.EnsureIndex();
			}
		}
		catch
		{
		}
		Model model = new Model();
		Vector3 lo = new Vector3(float.MaxValue), hi = new Vector3(float.MinValue);
		Dictionary<MapTexture, (byte[]? D, int W, int H)> texs = new Dictionary<MapTexture, (byte[]?, int, int)>();
		(byte[]? D, int W, int H) Tex(MapTexture? t)
		{
			if (t == null)
			{
				return (null, 0, 0);
			}
			if (!texs.TryGetValue(t, out var r))
			{
				if (dict && t.LoadFull(256) && t.Full != null)
				{
					r = (t.Full, t.FullW, t.FullH);
				}
				else
				{
					byte[]? s = t.Rgba();
					r = s != null ? (s, t.Width, t.Height) : (null, 0, 0);
				}
				texs[t] = r;
			}
			return r;
		}
		foreach (MeshData md in meshes)
		{
			int n = md.Vertices.Count;
			if (n == 0 || md.Indices.Count < 3)
			{
				continue;
			}
			Part p = new Part { V = md.Vertices.ToArray(), I = md.Indices.ToArray() };
			if (md.UVs != null && md.UVs.Count == n)
			{
				p.UV = md.UVs.ToArray();
			}
			// smooth normals (area weighted)
			p.N = new Vector3[n];
			for (int k = 0; k + 2 < p.I.Length; k += 3)
			{
				int a = p.I[k], b = p.I[k + 1], c = p.I[k + 2];
				if ((uint)a >= n || (uint)b >= n || (uint)c >= n)
				{
					continue;
				}
				Vector3 fn = Vector3.Cross(p.V[b] - p.V[a], p.V[c] - p.V[a]);
				p.N[a] += fn;
				p.N[b] += fn;
				p.N[c] += fn;
			}
			for (int i = 0; i < n; i++)
			{
				float l = p.N[i].Length();
				p.N[i] = l > 1e-12f ? p.N[i] / l : Vector3.UnitY;
				lo = Vector3.Min(lo, p.V[i]);
				hi = Vector3.Max(hi, p.V[i]);
			}
			MapMaterial? mat = md.Material;
			if (mat != null)
			{
				p.Base = mat.BaseColor;
				if (p.UV != null)
				{
					(p.Tex, p.TW, p.TH) = Tex(mat.Albedo);
					if (mat.AlphaTested)
					{
						(p.Op, p.OW, p.OH) = Tex(mat.Opacity);
					}
				}
			}
			model.Parts.Add(p);
			model.Tris += p.I.Length / 3;
		}
		if (model.Tris == 0)
		{
			return null;
		}
		model.Center = (lo + hi) * 0.5f;
		model.Radius = Math.Max(0.01f, (hi - lo).Length() * 0.5f);
		Log.Info($"spin preview {art}: {model.Parts.Count} part(s), {model.Tris} triangle(s), {texs.Count} texture(s)");
		return model;
	}

	private float[] _z = Array.Empty<float>();
	private float[] _r = Array.Empty<float>(), _g = Array.Empty<float>(), _b = Array.Empty<float>();
	private bool[] _hit = Array.Empty<bool>();

	private void Render(Model m, float yaw, byte[] px)
	{
		int ss = m.Tris <= 80000 ? 2 : 1;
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
		// spin about the model's up axis, then tilt it towards the camera (seen a little from above)
		Quaternion q = Quaternion.Concatenate(Quaternion.CreateFromAxisAngle(Vector3.UnitY, yaw), Quaternion.CreateFromAxisAngle(Vector3.UnitX, 0.36f));
		// a car is long and low: its length (~ the bounding radius x 2) fits the width, its tilted side ~0.62 of that fits the height
		float scale = Math.Min(WW * 0.53f / m.Radius, HH * 0.5f / (0.62f * m.Radius));
		Vector3 light = Vector3.Normalize(new Vector3(-0.45f, 0.75f, 0.6f));
		foreach (Part p in m.Parts)
		{
			int n = p.V.Length;
			Vector3[] t = new Vector3[n];
			float[] sh = new float[n];
			for (int i = 0; i < n; i++)
			{
				Vector3 v = Vector3.Transform(p.V[i] - m.Center, q);
				t[i] = new Vector3(WW * 0.5f + v.X * scale, HH * 0.54f - v.Y * scale, -v.Z);
				Vector3 nn = Vector3.Transform(p.N[i], q);
				float d = Vector3.Dot(nn, light);
				sh[i] = 0.30f + 0.80f * MathF.Abs(d) * (d >= 0 ? 1f : 0.55f);   // two-sided, the back side a bit darker
			}
			for (int k = 0; k + 2 < p.I.Length; k += 3)
			{
				int i0 = p.I[k], i1 = p.I[k + 1], i2 = p.I[k + 2];
				if ((uint)i0 >= n || (uint)i1 >= n || (uint)i2 >= n)
				{
					continue;
				}
				Tri(p, t, sh, i0, i1, i2, WW, HH);
			}
		}
		Array.Clear(px);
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
				// premultiplied BGRA (the sums already are colour x coverage)
				px[po + 0] = (byte)Math.Clamp(b * inv * 255f, 0, 255);
				px[po + 1] = (byte)Math.Clamp(g * inv * 255f, 0, 255);
				px[po + 2] = (byte)Math.Clamp(r * inv * 255f, 0, 255);
				px[po + 3] = (byte)Math.Clamp(cov * inv * 255f, 0, 255);
			}
		}
	}

	private void Tri(Part p, Vector3[] t, float[] sh, int i0, int i1, int i2, int WW, int HH)
	{
		Vector3 a = t[i0], b = t[i1], c = t[i2];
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
		bool tex = p.Tex != null && p.UV != null;
		bool op = p.Op != null && p.UV != null;
		if (p.UV != null)
		{
			u0 = p.UV[i0];
			u1 = p.UV[i1];
			u2 = p.UV[i2];
		}
		float s0 = sh[i0], s1 = sh[i1], s2 = sh[i2];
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
						if (p.Op![(oy * p.OW + ox) * 4] * 3 < 128)
						{
							continue;   // cut-out (same x3 as the scene's Textured mode)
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
}
