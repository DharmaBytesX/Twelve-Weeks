using System;
using System.IO;
using System.Threading.Tasks;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace TLOUSceneEditor.Core;

/// <summary>A picture of an imported file (PNG, JPG, TIFF, BMP ...). It is unpacked in the background the first time somebody asks for it.</summary>
public sealed class DccTexture
{
	private readonly string _name;
	private readonly int _cap;
	private byte[] _file;
	private Task? _task;

	public byte[]? Rgba { get; private set; }
	public int Width { get; private set; }
	public int Height { get; private set; }

	public bool HasData => _file.Length > 0;

	/// <summary>count = pictures in the file: many pictures are kept smaller.</summary>
	public DccTexture(string name, byte[] file, int count)
	{
		_name = name;
		_file = file;
		_cap = count > 256 ? 256 : count > 64 ? 512 : 2048;
	}

	/// <summary>True = unpacked (Rgba stays null when the picture cannot be read).</summary>
	public bool Ready
	{
		get
		{
			_task ??= Task.Run(Unpack);
			return _task.IsCompleted;
		}
	}

	/// <summary>Runs an action (on any thread) once the picture is unpacked.</summary>
	public void WhenReady(Action a)
	{
		_ = Ready;
		_task!.ContinueWith(_ => a());
	}

	private void Unpack()
	{
		try
		{
			using MemoryStream ms = new MemoryStream(_file);
			BitmapFrame f = BitmapDecoder.Create(ms, BitmapCreateOptions.PreservePixelFormat | BitmapCreateOptions.IgnoreColorProfile, BitmapCacheOption.OnLoad).Frames[0];
			BitmapSource src = new FormatConvertedBitmap(f, PixelFormats.Bgra32, null, 0);
			double k = _cap / (double)Math.Max(f.PixelWidth, f.PixelHeight);
			if (k < 1)
			{
				src = new TransformedBitmap(src, new ScaleTransform(k, k));
			}
			int w = src.PixelWidth, h = src.PixelHeight;
			byte[] px = new byte[w * h * 4];
			src.CopyPixels(px, w * 4, 0);
			for (int i = 0; i < px.Length; i += 4)
			{
				(px[i], px[i + 2]) = (px[i + 2], px[i]);
			}
			Width = w;
			Height = h;
			Rgba = px;
		}
		catch (Exception ex)
		{
			Log.Warn($"picture '{_name}': {ex.Message}");
		}
		_file = Array.Empty<byte>();
	}
}
