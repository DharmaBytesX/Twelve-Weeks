using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using TLOUSceneEditor.Core;

namespace TLOUSceneEditor;

/// <summary>
/// T2R_EDITOR_SELFTEST=ui (with T2R_EDITOR_QUIET=1): renders the light drop-down rows and the Place panel's vehicle list with a hovered car
/// (spinning preview) to PNGs, offscreen (no menu or popup is opened: opening one takes the keyboard), logs the menu bar row styles, then closes.
/// Output folder: T2R_EDITOR_UITEST_OUT, else logs\.
/// </summary>
public partial class MainWindow
{
	private bool MaybeRunUiTest()
	{
		if (Environment.GetEnvironmentVariable("T2R_EDITOR_SELFTEST") != "ui")
		{
			return false;
		}
		string outDir = Environment.GetEnvironmentVariable("T2R_EDITOR_UITEST_OUT") is { Length: > 0 } o ? o : Path.Combine(AppContext.BaseDirectory, "logs");
		Directory.CreateDirectory(outDir);
		FrameworkElement? flyout = null;
		Window? host = null;
		int step = 0;
		DispatcherTimer t = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
		t.Tick += (_, _) =>
		{
			try
			{
				switch (step++)
				{
					case 0:
						// the real menu bar rows: style + template in use
						if (FindAll<Menu>(this).FirstOrDefault() is Menu m)
						{
							foreach (MenuItem top in m.Items.OfType<MenuItem>())
							{
								foreach (MenuItem row in top.Items.OfType<MenuItem>().Take(2))
								{
									Log.Info($"uitest: menu '{top.Header}' row '{row.Header}' style={(row.Style != null ? "set" : "none")} enabled={row.IsEnabled} fg={row.Foreground} rowTemplate={row.Template != null && row.Template == _dropRowTpl}");
								}
							}
						}
						// sample rows with the drop-down template (enabled, shortcut, checked, disabled)
						StackPanel rows = new StackPanel { Resources = { [typeof(MenuItem)] = new Style(typeof(MenuItem)) { Setters = { new Setter(Control.ForegroundProperty, Brushes.Black) } } }, Background = new SolidColorBrush(Color.FromRgb(0xF9, 0xF9, 0xF9)), Width = 260 };
						Grid.SetIsSharedSizeScope(rows, true);
						ControlTemplate? tpl = DropRowTemplate();
						foreach (var (h, g, chk, en) in new[] { ("Open Map...", "Ctrl+O", false, true), ("Save Scene...", "Ctrl+S", false, true), ("Import Package...", "", false, true), ("Show grid", "", true, true), ("Undo (nothing)", "Ctrl+Z", false, false) })
						{
							rows.Children.Add(new MenuItem { Header = h, InputGestureText = g, IsCheckable = chk, IsChecked = chk, IsEnabled = en, Template = tpl, FontSize = 12 });
						}
						Save(rows, Path.Combine(outDir, "uitest-menu.png"));
						foreach (MenuItem r in rows.Children.OfType<MenuItem>())
						{
							Log.Info($"uitest: sample row '{r.Header}' enabled={r.IsEnabled} role={r.Role}");
						}
						// the vehicle list with the first car hovered
						flyout = BuildVehicleFlyout();
						// hosted in an off-screen window that never activates (detached elements did not render: FrugalStructList index error)
						host = new Window { WindowStyle = WindowStyle.None, ShowActivated = false, ShowInTaskbar = false, Left = -20000, Top = -20000, SizeToContent = SizeToContent.WidthAndHeight, Content = flyout, Focusable = false, ResizeMode = ResizeMode.NoResize };
						host.Show();
						Button? first = FindAllVisualOrLogical<Button>(flyout).FirstOrDefault();
						first?.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice, 0) { RoutedEvent = Mouse.MouseEnterEvent });
						Log.Info($"uitest: vehicle list {MapKit.Vehicles.Count} car(s), hovered '{MapKit.Vehicles.FirstOrDefault()?.Label}'");
						t.Interval = TimeSpan.FromSeconds(12);
						break;
					case 1:
						if (flyout != null)
						{
							Save(flyout, Path.Combine(outDir, "uitest-vehicles.png"));
						}
						t.Interval = TimeSpan.FromSeconds(1.3);
						break;
					case 2:
						if (flyout != null)
						{
							Save(flyout, Path.Combine(outDir, "uitest-vehicles2.png"));   // a little later: the car turned
						}
						t.Stop();
						_vehSpin?.Show(null);
						host?.Close();
						Log.Info("uitest: done");
						Close();
						break;
				}
			}
			catch (Exception ex)
			{
				t.Stop();
				Log.Warn("uitest failed: " + ex);
				Close();
			}
		};
		t.Start();
		return true;
	}

	private static System.Collections.Generic.IEnumerable<T> FindAllVisualOrLogical<T>(DependencyObject root) where T : DependencyObject
	{
		foreach (object o in LogicalTreeHelper.GetChildren(root))
		{
			if (o is T x)
			{
				yield return x;
			}
			if (o is DependencyObject d)
			{
				foreach (T y in FindAllVisualOrLogical<T>(d))
				{
					yield return y;
				}
			}
		}
	}

	private static void Save(FrameworkElement el, string path)
	{
		if (PresentationSource.FromVisual(el) == null)
		{
			el.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
			el.Arrange(new Rect(el.DesiredSize));
		}
		el.UpdateLayout();
		int w = Math.Max(1, (int)Math.Ceiling(el.ActualWidth)), h = Math.Max(1, (int)Math.Ceiling(el.ActualHeight));
		RenderTargetBitmap rtb = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
		try
		{
			rtb.Render(el);
		}
		catch (Exception ex)
		{
			// find the part that does not render
			Log.Warn($"uitest: render {System.IO.Path.GetFileName(path)} failed ({ex.Message}), trying the parts");
			foreach (FrameworkElement part in FindAllVisualOrLogical<FrameworkElement>(el))
			{
				try
				{
					new RenderTargetBitmap(Math.Max(1, (int)part.ActualWidth), Math.Max(1, (int)part.ActualHeight), 96, 96, PixelFormats.Pbgra32).Render(part);
				}
				catch (Exception ex2)
				{
					Log.Warn($"uitest:   part {part.GetType().Name} '{(part as TextBlock)?.Text}' fails: {ex2.Message} | {ex2.StackTrace}");
					break;
				}
			}
			throw;
		}
		using FileStream fs = File.Create(path);
		PngBitmapEncoder enc = new PngBitmapEncoder();
		enc.Frames.Add(BitmapFrame.Create(rtb));
		enc.Save(fs);
		Log.Info($"uitest: wrote {path} ({w}x{h})");
	}
}
