using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using TLOUSceneEditor.Core;

namespace TLOUSceneEditor;

/// <summary>Open Map > SP: the picture of a campaign part, taken from the 3D view shortly after the part was opened the first time.</summary>
public partial class MainWindow
{
	[StructLayout(LayoutKind.Sequential)]
	private struct PicRect
	{
		public int L, T, R, B;
	}

	[DllImport("user32.dll")]
	private static extern bool GetClientRect(IntPtr h, out PicRect r);

	[DllImport("user32.dll")]
	private static extern bool PrintWindow(IntPtr h, IntPtr dc, uint flags);

	[DllImport("user32.dll")]
	private static extern IntPtr GetDC(IntPtr h);

	[DllImport("user32.dll")]
	private static extern int ReleaseDC(IntPtr h, IntPtr dc);

	[DllImport("gdi32.dll")]
	private static extern IntPtr CreateCompatibleDC(IntPtr dc);

	[DllImport("gdi32.dll")]
	private static extern IntPtr CreateCompatibleBitmap(IntPtr dc, int w, int h);

	[DllImport("gdi32.dll")]
	private static extern IntPtr SelectObject(IntPtr dc, IntPtr o);

	[DllImport("gdi32.dll")]
	private static extern bool DeleteObject(IntPtr o);

	[DllImport("gdi32.dll")]
	private static extern bool DeleteDC(IntPtr dc);

	private void QueuePartPicture(string key)
	{
		string file = Path.Combine(MapsEditRoot, key, "preview.jpg");
		if (File.Exists(file))
		{
			return;
		}
		DispatcherTimer t = new DispatcherTimer { Interval = TimeSpan.FromSeconds(6) };
		int tries = 0;
		t.Tick += (_, _) =>
		{
			if (!string.Equals(_sceneKey, key, StringComparison.OrdinalIgnoreCase) || ++tries > 200)
			{
				t.Stop();
				return;
			}
			if (_importQueue.Count == 0 && _viewport is { } v && (v.GameViewOn || v.DrawMode >= TLOUSceneEditor.Viewport.SceneDrawMode.Textured) && SavePicture(file))
			{
				t.Stop();
			}
		};
		t.Start();
	}

	private bool SavePicture(string file)
	{
		IntPtr h = _viewport?.PictureHwnd ?? IntPtr.Zero;
		if (h == IntPtr.Zero || !GetClientRect(h, out PicRect r) || r.R - r.L < 200 || r.B - r.T < 100)
		{
			return false;
		}
		IntPtr screen = GetDC(IntPtr.Zero), dc = CreateCompatibleDC(screen), bmp = CreateCompatibleBitmap(screen, r.R - r.L, r.B - r.T), old = SelectObject(dc, bmp);
		try
		{
			if (!PrintWindow(h, dc, 2))
			{
				return false;
			}
			SelectObject(dc, old);
			BitmapSource src = new FormatConvertedBitmap(Imaging.CreateBitmapSourceFromHBitmap(bmp, IntPtr.Zero, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions()), PixelFormats.Bgr32, null, 0);
			// an empty view (nothing drawn yet) has hardly any different colours
			int stride = src.PixelWidth * 4;
			byte[] px = new byte[stride * src.PixelHeight];
			src.CopyPixels(px, stride, 0);
			System.Collections.Generic.HashSet<int> seen = new System.Collections.Generic.HashSet<int>();
			for (int i = 0; i + 4 <= px.Length; i += 4 * 97)
			{
				seen.Add((px[i] >> 3) | (px[i + 1] >> 3 << 5) | (px[i + 2] >> 3 << 10));
			}
			if (seen.Count < 40)
			{
				return false;
			}
			double k = 640.0 / src.PixelWidth;
			JpegBitmapEncoder enc = new JpegBitmapEncoder { QualityLevel = 86 };
			enc.Frames.Add(BitmapFrame.Create(new TransformedBitmap(src, new ScaleTransform(k, k))));
			string tmp = file + ".tmp";
			using (FileStream fs = File.Create(tmp))
			{
				enc.Save(fs);
			}
			File.Move(tmp, file, overwrite: true);
			Log.Info("picture of the open part: " + file);
			return true;
		}
		catch (Exception ex)
		{
			Log.Warn("part picture: " + ex.Message);
			return false;
		}
		finally
		{
			SelectObject(dc, old);
			DeleteObject(bmp);
			DeleteDC(dc);
			ReleaseDC(IntPtr.Zero, screen);
		}
	}
}
