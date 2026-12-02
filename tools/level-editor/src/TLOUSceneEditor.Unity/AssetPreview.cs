using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Threading;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using TLOUSceneEditor.Core;

namespace TLOUSceneEditor.Unity;

/// <summary>
/// Project window previews (Unity asset thumbnails): an art group's meshes are loaded on a background thread (the same reader the scene markers use)
/// and drawn by a small CPU rasterizer (z-buffer, two-sided lambert, 2x supersampled) from Unity's preview angle. No GPU readback: safe beside the native
/// scene renderer. Thumbnails are cached in memory and as PNGs in &lt;exe&gt;/thumbs. Requests are served newest first, so scrolling shows what is on screen.
/// </summary>
public static class AssetPreview
{
	/// <summary>art group -> its meshes (set by MainWindow: ViewportHost.LoadArtMeshes with the game folder).</summary>
	public static Func<string, List<MeshData>>? MeshLoader;

	public const int ThumbSize = 128;
	private const int Version = 3;

	private static readonly Dictionary<string, ImageSource?> Mem = new Dictionary<string, ImageSource?>(StringComparer.OrdinalIgnoreCase);
	private static readonly List<(string Art, Action<ImageSource?> Done, Dispatcher D)> Queue = new List<(string, Action<ImageSource?>, Dispatcher)>();
	private static readonly object Gate = new object();
	private static Thread? _worker;

	private static string CacheDir => Path.Combine(AppContext.BaseDirectory, "thumbs");

	private static string CachePath(string art)
	{
		string safe = string.Concat(art.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c));
		return Path.Combine(CacheDir, $"{safe}.v{Version}.png");
	}

	/// <summary>A thumbnail when it is already known (memory or disk), else null and the render is queued; done runs on the caller's dispatcher.</summary>
	public static ImageSource? Request(string art, Action<ImageSource?> done)
	{
		lock (Gate)
		{
			if (Mem.TryGetValue(art, out ImageSource? hit))
			{
				return hit;
			}
		}
		try
		{
			string p = CachePath(art);
			if (File.Exists(p))
			{
				BitmapImage bi = new BitmapImage();
				bi.BeginInit();
				bi.CacheOption = BitmapCacheOption.OnLoad;
				bi.UriSource = new Uri(p);
				bi.EndInit();
				bi.Freeze();
				lock (Gate)
				{
					Mem[art] = bi;
				}
				return bi;
			}
		}
		catch
		{
		}
		lock (Gate)
		{
			Queue.RemoveAll(q => string.Equals(q.Art, art, StringComparison.OrdinalIgnoreCase));
			Queue.Add((art, done, Dispatcher.CurrentDispatcher));
			if (_worker == null)
			{
				_worker = new Thread(Work) { IsBackground = true, Name = "asset-thumbs", Priority = ThreadPriority.BelowNormal };
				_worker.Start();
			}
			Monitor.Pulse(Gate);
		}
		return null;
	}

	/// <summary>The art changed: its thumbnail is drawn again.</summary>
	public static void Forget(string art)
	{
		lock (Gate)
		{
			Mem.Remove(art);
		}
		try
		{
			File.Delete(CachePath(art));
		}
		catch
		{
		}
	}

	/// <summary>Forget queued requests (the folder changed: the old tiles are gone).</summary>
	public static void CancelPending()
	{
		lock (Gate)
		{
			Queue.Clear();
		}
	}

	private static void Work()
	{
		while (true)
		{
			(string Art, Action<ImageSource?> Done, Dispatcher D) job;
			lock (Gate)
			{
				while (Queue.Count == 0)
				{
					Monitor.Wait(Gate);
				}
				job = Queue[^1];   // newest first
				Queue.RemoveAt(Queue.Count - 1);
				if (Mem.ContainsKey(job.Art))
				{
					ImageSource? known = Mem[job.Art];
					job.D.BeginInvoke(() => job.Done(known));
					continue;
				}
			}
			ImageSource? img = null;
			try
			{
				List<MeshData> meshes = MeshLoader?.Invoke(job.Art) ?? new List<MeshData>();
				BitmapSource? bmp = Render(meshes, ThumbSize, ThumbSize, null);
				if (bmp != null)
				{
					try
					{
						Directory.CreateDirectory(CacheDir);
						using FileStream fs = File.Create(CachePath(job.Art));
						PngBitmapEncoder enc = new PngBitmapEncoder();
						enc.Frames.Add(BitmapFrame.Create(bmp));
						enc.Save(fs);
					}
					catch
					{
					}
				}
				img = bmp;
			}
			catch (Exception ex)
			{
				Log.Warn($"thumbnail {job.Art}: {ex.Message}");
			}
			lock (Gate)
			{
				Mem[job.Art] = img;
			}
			job.D.BeginInvoke(() => job.Done(img));
		}
	}

	/// <summary>Unity's preview angle: from the front-right, a little above.</summary>
	public static Quaternion DefaultView => Quaternion.CreateFromYawPitchRoll(MathF.PI * 0.80f, -0.38f, 0f);

	/// <summary>Draws the meshes into a w x h BGRA bitmap (transparent background), frozen. view = rotation of the model in front of the camera.</summary>
	public static BitmapSource? Render(List<MeshData> meshes, int w, int h, Quaternion? view, Color? baseColor = null)
	{
		int tris = meshes.Sum(m => m.Indices.Count / 3);
		if (tris == 0)
		{
			return null;
		}
		Vector3 lo = new Vector3(float.MaxValue), hi = new Vector3(float.MinValue);
		foreach (MeshData m in meshes)
		{
			foreach (Vector3 v in m.Vertices)
			{
				lo = Vector3.Min(lo, v);
				hi = Vector3.Max(hi, v);
			}
		}
		Vector3 c = (lo + hi) * 0.5f;
		float r = Math.Max(0.01f, (hi - lo).Length() * 0.5f);
		Quaternion q = view ?? DefaultView;
		const int ss = 2;
		int W = w * ss, H = h * ss;
		float scale = Math.Min(W, H) * 0.47f / r;
		float[] z = new float[W * H];
		Array.Fill(z, float.MaxValue);
		float[] shade = new float[W * H];
		bool[] hit = new bool[W * H];
		Vector3 light = Vector3.Normalize(new Vector3(-0.45f, 0.7f, 0.65f));   // view space, towards the light: upper left, in front of the model
		foreach (MeshData m in meshes)
		{
			int n = m.Vertices.Count;
			Vector3[] t = new Vector3[n];
			for (int i = 0; i < n; i++)
			{
				Vector3 p = Vector3.Transform(m.Vertices[i] - c, q);
				t[i] = new Vector3(W * 0.5f + p.X * scale, H * 0.5f - p.Y * scale, -p.Z);   // screen x, y; depth = towards the camera is smaller
			}
			List<int> ix = m.Indices;
			for (int k = 0; k + 2 < ix.Count; k += 3)
			{
				int i0 = ix[k], i1 = ix[k + 1], i2 = ix[k + 2];
				if ((uint)i0 >= n || (uint)i1 >= n || (uint)i2 >= n)
				{
					continue;
				}
				Vector3 a = t[i0], b = t[i1], d = t[i2];
				// normal in view space (screen y is down: flip it back)
				Vector3 va = new Vector3(a.X, -a.Y, -a.Z), vb = new Vector3(b.X, -b.Y, -b.Z), vd = new Vector3(d.X, -d.Y, -d.Z);
				Vector3 nrm = Vector3.Cross(vb - va, vd - va);
				float len = nrm.Length();
				if (len < 1e-9f)
				{
					continue;
				}
				nrm /= len;
				if (nrm.Z < 0)
				{
					nrm = -nrm;   // two-sided
				}
				float s = 0.22f + 0.78f * Math.Max(0f, Vector3.Dot(nrm, light)) + 0.10f * nrm.Z;
				Raster(a, b, d, s, W, H, z, shade, hit);
			}
		}
		Color bc = baseColor ?? Color.FromRgb(0xD6, 0xD6, 0xD6);
		byte[] px = new byte[w * h * 4];
		for (int y = 0; y < h; y++)
		{
			for (int x = 0; x < w; x++)
			{
				float sr = 0, cov = 0;
				for (int sy = 0; sy < ss; sy++)
				{
					for (int sx = 0; sx < ss; sx++)
					{
						int o = (y * ss + sy) * W + x * ss + sx;
						if (hit[o])
						{
							sr += shade[o];
							cov += 1;
						}
					}
				}
				int po = (y * w + x) * 4;
				if (cov == 0)
				{
					continue;
				}
				float s = Math.Clamp(sr / cov, 0f, 1.25f);
				float al = cov / (ss * ss);
				// premultiplied BGRA
				px[po + 0] = (byte)Math.Clamp(bc.B * s * al, 0, 255);
				px[po + 1] = (byte)Math.Clamp(bc.G * s * al, 0, 255);
				px[po + 2] = (byte)Math.Clamp(bc.R * s * al, 0, 255);
				px[po + 3] = (byte)(255 * al);
			}
		}
		BitmapSource bmp = BitmapSource.Create(w, h, 96, 96, PixelFormats.Pbgra32, null, px, w * 4);
		bmp.Freeze();
		return bmp;
	}

	private static void Raster(Vector3 a, Vector3 b, Vector3 c, float s, int W, int H, float[] z, float[] shade, bool[] hit)
	{
		int minX = Math.Max(0, (int)MathF.Floor(MathF.Min(a.X, MathF.Min(b.X, c.X))));
		int maxX = Math.Min(W - 1, (int)MathF.Ceiling(MathF.Max(a.X, MathF.Max(b.X, c.X))));
		int minY = Math.Max(0, (int)MathF.Floor(MathF.Min(a.Y, MathF.Min(b.Y, c.Y))));
		int maxY = Math.Min(H - 1, (int)MathF.Ceiling(MathF.Max(a.Y, MathF.Max(b.Y, c.Y))));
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
				int o = y * W + x;
				if (depth < z[o])
				{
					z[o] = depth;
					shade[o] = s;
					hit[o] = true;
				}
			}
		}
	}
}
