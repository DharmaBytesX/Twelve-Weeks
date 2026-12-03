using System;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace TLOUSceneEditor.Unity;

/// <summary>
/// Unity 6 dark editor look: palette, button styles, tab templates for the dock panes, icons, and the floating scene overlays.
/// Everything is built in code (the window XAML is compiled BAML), so the classic layout keeps working when any of it fails.
/// </summary>
public static class UnityLook
{
	public const string ProductName = "Twelve Weeks Level Editor";

	// Unity 6 dark palette
	public static readonly Color AppBar = Rgb(0x19, 0x19, 0x19);         // main toolbar, tab strips, status bar, gaps between panels
	public static readonly Color Panel = Rgb(0x38, 0x38, 0x38);          // window content
	public static readonly Color PanelBar = Rgb(0x3C, 0x3C, 0x3C);       // toolbars inside a window
	public static readonly Color Line = Rgb(0x23, 0x23, 0x23);           // separators
	public static readonly Color Field = Rgb(0x2A, 0x2A, 0x2A);          // text fields
	public static readonly Color Text = Rgb(0xD2, 0xD2, 0xD2);
	public static readonly Color TextDim = Rgb(0x9A, 0x9A, 0x9A);
	public static readonly Color Active = Rgb(0x46, 0x60, 0x7C);         // toggled button
	public static readonly Color ActiveHover = Rgb(0x50, 0x6C, 0x8A);
	public static readonly Color Focus = Rgb(0x3A, 0x79, 0xBB);          // focused tab line, selection
	public static readonly Color Selection = Rgb(0x2C, 0x5D, 0x87);

	public static readonly FontFamily IconFont = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets");

	public static Color Rgb(byte r, byte g, byte b) => Color.FromRgb(r, g, b);

	public static SolidColorBrush B(Color c)
	{
		SolidColorBrush b = new SolidColorBrush(c);
		b.Freeze();
		return b;
	}

	public static string Hex(Color c) => $"#{c.R:X2}{c.G:X2}{c.B:X2}";

	private const string Ns = "xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\" xmlns:x=\"http://schemas.microsoft.com/winfx/2006/xaml\"";

	private static Style? _barBtn, _groupBtn, _sceneBtn, _overlayBtn, _flatBtn;

	/// <summary>Main toolbar: transparent, lights up on hover (Unity's account / Asset Store / Layout buttons).</summary>
	public static Style BarButton => _barBtn ??= ButtonStyle("Transparent", "#2E2E2E", "#262626", 3, "8,3,8,3");

	/// <summary>Main toolbar centre group (Unity's play / pause / step).</summary>
	public static Style GroupButton => _groupBtn ??= ButtonStyle("#383838", "#454545", "#2E2E2E", 0, "10,3,10,3");

	/// <summary>Scene view toolbar buttons.</summary>
	public static Style SceneButton => _sceneBtn ??= ButtonStyle("#4B4B4B", "#565656", "#404040", 3, "5,1,5,1");

	/// <summary>Buttons inside a floating scene overlay.</summary>
	public static Style OverlayButton => _overlayBtn ??= ButtonStyle("#444444", "#505050", "#3A3A3A", 3, "4,2,4,2");

	/// <summary>Plain buttons inside panels (rows of the Place overlay).</summary>
	public static Style FlatButton => _flatBtn ??= ButtonStyle("Transparent", "#474747", "#3A3A3A", 3, "6,2,6,2");

	private static Style ButtonStyle(string bg, string hover, string pressed, int radius, string padding)
	{
		string x = $@"<Style TargetType=""Button"" {Ns}>
  <Setter Property=""Foreground"" Value=""{Hex(Text)}""/>
  <Setter Property=""Background"" Value=""{bg}""/>
  <Setter Property=""BorderThickness"" Value=""0""/>
  <Setter Property=""Padding"" Value=""{padding}""/>
  <Setter Property=""Focusable"" Value=""False""/>
  <Setter Property=""FocusVisualStyle"" Value=""{{x:Null}}""/>
  <Setter Property=""SnapsToDevicePixels"" Value=""True""/>
  <Setter Property=""HorizontalContentAlignment"" Value=""Center""/>
  <Setter Property=""Template"">
    <Setter.Value>
      <ControlTemplate TargetType=""Button"">
        <Border x:Name=""B"" Background=""{{TemplateBinding Background}}"" CornerRadius=""{radius}"" Padding=""{{TemplateBinding Padding}}"" SnapsToDevicePixels=""True"">
          <ContentPresenter HorizontalAlignment=""{{TemplateBinding HorizontalContentAlignment}}"" VerticalAlignment=""Center"" RecognizesAccessKey=""False""/>
        </Border>
        <ControlTemplate.Triggers>
          <Trigger Property=""IsMouseOver"" Value=""True""><Setter TargetName=""B"" Property=""Background"" Value=""{hover}""/></Trigger>
          <Trigger Property=""Tag"" Value=""Active""><Setter TargetName=""B"" Property=""Background"" Value=""{Hex(Active)}""/><Setter Property=""Foreground"" Value=""#FFFFFF""/></Trigger>
          <MultiTrigger>
            <MultiTrigger.Conditions><Condition Property=""Tag"" Value=""Active""/><Condition Property=""IsMouseOver"" Value=""True""/></MultiTrigger.Conditions>
            <Setter TargetName=""B"" Property=""Background"" Value=""{Hex(ActiveHover)}""/>
          </MultiTrigger>
          <Trigger Property=""IsPressed"" Value=""True""><Setter TargetName=""B"" Property=""Background"" Value=""{pressed}""/></Trigger>
          <Trigger Property=""IsEnabled"" Value=""False""><Setter Property=""Opacity"" Value=""0.4""/></Trigger>
        </ControlTemplate.Triggers>
      </ControlTemplate>
    </Setter.Value>
  </Setter>
</Style>";
		return (Style)XamlReader.Parse(x);
	}

	/// <summary>A Segoe Fluent glyph.</summary>
	public static TextBlock Glyph(string glyph, double size = 13, Color? color = null)
	{
		TextBlock t = new TextBlock { Text = glyph, FontFamily = IconFont, FontSize = size, VerticalAlignment = VerticalAlignment.Center };
		if (color.HasValue)
		{
			t.Foreground = B(color.Value);   // otherwise inherited from the button (a null local value would hide the glyph)
		}
		return t;
	}

	/// <summary>A small vector icon (path data in a 16 x 16 box).</summary>
	public static FrameworkElement PathIcon(string data, double size = 14, bool stroke = false, Color? color = null)
	{
		Path p = new Path { Data = Geometry.Parse(data), Width = size, Height = size, Stretch = Stretch.Uniform, VerticalAlignment = VerticalAlignment.Center, SnapsToDevicePixels = true };
		if (stroke)
		{
			p.StrokeThickness = 1.3;
			p.SetBinding(Shape.StrokeProperty, new Binding("Foreground") { RelativeSource = new RelativeSource(RelativeSourceMode.FindAncestor, typeof(Control), 1) });
			if (color.HasValue)
			{
				p.Stroke = B(color.Value);
			}
		}
		else
		{
			p.SetBinding(Shape.FillProperty, new Binding("Foreground") { RelativeSource = new RelativeSource(RelativeSourceMode.FindAncestor, typeof(Control), 1) });
			if (color.HasValue)
			{
				p.Fill = B(color.Value);
			}
		}
		return p;
	}

	// 16 x 16 icon paths
	public const string IconGrid = "M1,1 H15 V15 H1 Z M1,5.67 H15 M1,10.33 H15 M5.67,1 V15 M10.33,1 V15";
	public const string IconCenter = "M8,1.5 A6.5,6.5 0 1 1 7.99,1.5 Z M8,5.5 A2.5,2.5 0 1 1 7.99,5.5 Z";
	public const string IconPivot = "M3,13 L3,3 L13,3 M3,13 L13,13 M8,8 m-2,0 a2,2 0 1 0 4,0 a2,2 0 1 0 -4,0";
	public const string IconCube = "M8,1.5 L14,4.5 L14,11.5 L8,14.5 L2,11.5 L2,4.5 Z M2,4.5 L8,7.5 L14,4.5 M8,7.5 L8,14.5";
	public const string IconSnap = "M1,1 H15 V15 H1 Z M1,8 H15 M8,1 V15 M10,10 L15,15";
	public const string IconEyeOff = "M1,8 C3.5,3.5 12.5,3.5 15,8 C12.5,12.5 3.5,12.5 1,8 Z M8,6 A2,2 0 1 1 7.99,6 Z M2,14 L14,2";
	public const string IconLayers = "M8,2 L15,5.5 L8,9 L1,5.5 Z M1,8.5 L8,12 L15,8.5 M1,11.5 L8,15 L15,11.5";
	public const string IconPlay = "M4,2 L13,8 L4,14 Z";

	/// <summary>Button content: optional icon + optional text (+ ▾). The text block carries Tag "txt" (MainWindow.SetText changes it).</summary>
	public static StackPanel Content(FrameworkElement? icon, string text, bool dropDown = false, double fontSize = 12)
	{
		StackPanel sp = new StackPanel { Orientation = Orientation.Horizontal };
		if (icon != null)
		{
			sp.Children.Add(icon);
		}
		if (text.Length > 0)
		{
			sp.Children.Add(new TextBlock { Text = text, Tag = "txt", FontSize = fontSize, Margin = new Thickness(icon != null ? 5 : 0, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center });
		}
		if (dropDown)
		{
			sp.Children.Add(new TextBlock { Text = "▾", FontSize = 11, Margin = new Thickness(4, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, Opacity = 0.85 });
		}
		return sp;
	}

	public static Button Btn(Style style, FrameworkElement? icon, string text, string tip, Action click, bool dropDown = false)
	{
		Button b = new Button { Style = style, Content = Content(icon, text, dropDown), ToolTip = tip, VerticalAlignment = VerticalAlignment.Center };
		b.Click += (_, _) => click();
		return b;
	}

	/// <summary>Opens a context menu under a button (Unity's ▾ dropdowns).</summary>
	public static void DropMenu(Button b, params (string Header, Action? Click, bool Checked)[] items)
	{
		ContextMenu m = new ContextMenu { PlacementTarget = b, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
		foreach (var (h, c, chk) in items)
		{
			if (h == "-")
			{
				m.Items.Add(new Separator());
				continue;
			}
			MenuItem mi = new MenuItem { Header = h, IsCheckable = false, IsChecked = chk };
			if (chk)
			{
				mi.Icon = new TextBlock { Text = "✓", VerticalAlignment = VerticalAlignment.Center };
			}
			Action? cc = c;
			mi.Click += (_, _) => cc?.Invoke();
			mi.IsEnabled = c != null;
			m.Items.Add(mi);
		}
		m.IsOpen = true;
	}

	public static Border VSep(double h = 16) => new Border { Width = 1, Height = h, Background = B(Rgb(0x2C, 0x2C, 0x2C)), Margin = new Thickness(6, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center };

	/// <summary>The 12 mark (white glyph), from the assembly resources.</summary>
	public static ImageSource? Logo()
	{
		try
		{
			var bi = new System.Windows.Media.Imaging.BitmapImage();
			bi.BeginInit();
			bi.UriSource = new Uri("pack://application:,,,/TLOUSceneEditor;component/tw12-logo.png", UriKind.Absolute);
			bi.CacheOption = System.Windows.Media.Imaging.BitmapCacheOption.OnLoad;
			bi.EndInit();
			bi.Freeze();
			return bi;
		}
		catch
		{
			return null;
		}
	}

	// ------------------------------------------------------------------ dock pane tabs (Unity: tabs on top, no caption bar)

	public static string TabGlyph(string? contentId) => contentId switch
	{
		"hierarchy" => "",   // list
		"scene" => "",       // grid
		"inspector" => "",   // info
		"project" => "",     // folder
		"console" => "",     // command prompt
		"navmeshes" => "",   // layers
		"regions" => "",     // map pin
		"spawnerlist" => "", // list
		_ => ""
	};

	public static readonly IValueConverter TabIconConverter = new FuncConverter(v => TabGlyph(v as string));

	private sealed class FuncConverter : IValueConverter
	{
		private readonly Func<object?, object?> _f;

		public FuncConverter(Func<object?, object?> f)
		{
			_f = f;
		}

		public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture) => _f(value);

		public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => Binding.DoNothing;
	}

	private const string AdNs = "xmlns:ad=\"clr-namespace:AvalonDock.Controls;assembly=AvalonDock\" xmlns:u=\"clr-namespace:TLOUSceneEditor.Unity;assembly=TLOUSceneEditor\"";

	private static string TabItemStyle(bool document) => $@"<Style TargetType=""TabItem"">
  <Setter Property=""IsSelected"" Value=""{{Binding IsSelected, Mode=TwoWay}}""/>
  <Setter Property=""IsEnabled"" Value=""{{Binding IsEnabled}}""/>
  <Setter Property=""ToolTip"" Value=""{{Binding ToolTip}}""/>
  <Setter Property=""Foreground"" Value=""#B4B4B4""/>
  <Setter Property=""FontSize"" Value=""12.5""/>
  <Setter Property=""Template"">
    <Setter.Value>
      <ControlTemplate TargetType=""TabItem"">
        <Grid SnapsToDevicePixels=""True"" Margin=""0,0,1,0"">
          <Border x:Name=""Bd"" Background=""Transparent"" CornerRadius=""4,4,0,0"" Padding=""8,0,12,0"" Height=""25"">
            <ContentPresenter ContentSource=""Header"" VerticalAlignment=""Center"" RecognizesAccessKey=""False""/>
          </Border>
          <Border x:Name=""Top"" Height=""2"" VerticalAlignment=""Top"" CornerRadius=""4,4,0,0"" Background=""{Hex(Focus)}"" Visibility=""Collapsed""/>
        </Grid>
        <ControlTemplate.Triggers>
          <Trigger Property=""IsMouseOver"" Value=""True""><Setter TargetName=""Bd"" Property=""Background"" Value=""#262626""/></Trigger>
          <Trigger Property=""IsSelected"" Value=""True"">
            <Setter TargetName=""Bd"" Property=""Background"" Value=""{Hex(Panel)}""/>
            <Setter Property=""Foreground"" Value=""#E6E6E6""/>
            <Setter Property=""Panel.ZIndex"" Value=""1""/>
          </Trigger>
          <MultiDataTrigger>
            <MultiDataTrigger.Conditions><Condition Binding=""{{Binding IsSelected}}"" Value=""True""/><Condition Binding=""{{Binding IsActive}}"" Value=""True""/></MultiDataTrigger.Conditions>
            <Setter TargetName=""Top"" Property=""Visibility"" Value=""Visible""/>
          </MultiDataTrigger>
        </ControlTemplate.Triggers>
      </ControlTemplate>
    </Setter.Value>
  </Setter>
</Style>";

	/// <summary>Style for LayoutAnchorablePaneControl: Unity tab strip on top, the selected window under it.</summary>
	public static Style AnchorablePaneStyle()
	{
		string x = $@"<Style TargetType=""ad:LayoutAnchorablePaneControl"" {Ns} {AdNs}>
  <Setter Property=""TabStripPlacement"" Value=""Top""/>
  <Setter Property=""Background"" Value=""{Hex(Panel)}""/>
  <Setter Property=""Foreground"" Value=""{Hex(Text)}""/>
  <Setter Property=""Template"">
    <Setter.Value>
      <ControlTemplate TargetType=""ad:LayoutAnchorablePaneControl"">
        <Grid ClipToBounds=""True"" SnapsToDevicePixels=""True"" KeyboardNavigation.TabNavigation=""Local"">
          <Grid.RowDefinitions><RowDefinition Height=""Auto""/><RowDefinition Height=""*""/></Grid.RowDefinitions>
          <Border Grid.RowSpan=""2"" Background=""Transparent""/>
          <Border Grid.Row=""0"" Background=""{Hex(AppBar)}"" Padding=""2,2,2,0"">
            <ad:AnchorablePaneTabPanel x:Name=""HeaderPanel"" IsItemsHost=""True"" Panel.ZIndex=""1"" KeyboardNavigation.TabIndex=""1""/>
          </Border>
          <Border Grid.Row=""1"" x:Name=""ContentPanel"" Background=""{{TemplateBinding Background}}"" KeyboardNavigation.TabIndex=""2"" KeyboardNavigation.TabNavigation=""Cycle"" KeyboardNavigation.DirectionalNavigation=""Contained"">
            <ContentPresenter x:Name=""PART_SelectedContentHost"" ContentSource=""SelectedContent"" SnapsToDevicePixels=""True""/>
          </Border>
        </Grid>
      </ControlTemplate>
    </Setter.Value>
  </Setter>
  <Setter Property=""ItemContainerStyle"">
    <Setter.Value>
{TabItemStyle(false)}
    </Setter.Value>
  </Setter>
  <Setter Property=""ItemTemplate""><Setter.Value><DataTemplate><ad:LayoutAnchorableTabItem Model=""{{Binding}}""/></DataTemplate></Setter.Value></Setter>
  <Setter Property=""ContentTemplate""><Setter.Value><DataTemplate><ad:LayoutAnchorableControl Model=""{{Binding}}""/></DataTemplate></Setter.Value></Setter>
</Style>";
		return (Style)XamlReader.Parse(x);
	}

	/// <summary>Style for LayoutDocumentPaneControl (the Scene): same tab strip.</summary>
	public static Style DocumentPaneStyle()
	{
		string x = $@"<Style TargetType=""ad:LayoutDocumentPaneControl"" {Ns} {AdNs}>
  <Setter Property=""Background"" Value=""{Hex(Panel)}""/>
  <Setter Property=""Foreground"" Value=""{Hex(Text)}""/>
  <Setter Property=""Template"">
    <Setter.Value>
      <ControlTemplate TargetType=""ad:LayoutDocumentPaneControl"">
        <Grid ClipToBounds=""True"" SnapsToDevicePixels=""True"" KeyboardNavigation.TabNavigation=""Local"">
          <Grid.RowDefinitions><RowDefinition Height=""Auto""/><RowDefinition Height=""*""/></Grid.RowDefinitions>
          <Border Grid.RowSpan=""2"" Background=""Transparent""/>
          <Border Grid.Row=""0"" Background=""{Hex(AppBar)}"" Padding=""2,2,2,0"">
            <ad:DocumentPaneTabPanel x:Name=""HeaderPanel"" IsItemsHost=""True"" Panel.ZIndex=""1"" KeyboardNavigation.TabIndex=""1""/>
          </Border>
          <Border Grid.Row=""1"" x:Name=""ContentPanel"" Background=""{{TemplateBinding Background}}"" KeyboardNavigation.TabIndex=""2"" KeyboardNavigation.TabNavigation=""Cycle"" KeyboardNavigation.DirectionalNavigation=""Contained"">
            <ContentPresenter x:Name=""PART_SelectedContentHost"" ContentSource=""SelectedContent"" SnapsToDevicePixels=""True""/>
          </Border>
        </Grid>
      </ControlTemplate>
    </Setter.Value>
  </Setter>
  <Setter Property=""ItemContainerStyle"">
    <Setter.Value>
{TabItemStyle(true)}
    </Setter.Value>
  </Setter>
  <Setter Property=""ItemTemplate""><Setter.Value><DataTemplate><ad:LayoutDocumentTabItem Model=""{{Binding}}""/></DataTemplate></Setter.Value></Setter>
  <Setter Property=""ContentTemplate""><Setter.Value><DataTemplate><ad:LayoutDocumentControl Model=""{{Binding}}""/></DataTemplate></Setter.Value></Setter>
</Style>";
		return (Style)XamlReader.Parse(x);
	}

	/// <summary>Tab header: icon + title (DockingManager.AnchorableHeaderTemplate / DocumentHeaderTemplate; the data is the LayoutContent).</summary>
	public static DataTemplate TabHeaderTemplate()
	{
		string x = $@"<DataTemplate {Ns} {AdNs}>
  <StackPanel Orientation=""Horizontal"">
    <TextBlock Text=""{{Binding ContentId, Converter={{x:Static u:UnityLook.TabIconConverter}}}}"" FontFamily=""Segoe Fluent Icons, Segoe MDL2 Assets"" FontSize=""12"" Margin=""0,1,6,0"" VerticalAlignment=""Center""/>
    <TextBlock Text=""{{Binding Title}}"" VerticalAlignment=""Center""/>
  </StackPanel>
</DataTemplate>";
		return (DataTemplate)XamlReader.Parse(x);
	}

	/// <summary>Hides AvalonDock's caption bar of docked windows (Unity has only the tab).</summary>
	public static Style HiddenCaptionStyle()
	{
		string x = $@"<Style TargetType=""ad:AnchorablePaneTitle"" {Ns} {AdNs}><Setter Property=""Visibility"" Value=""Collapsed""/></Style>";
		return (Style)XamlReader.Parse(x);
	}

	/// <summary>Plain splitter between dock panes in the app bar colour.</summary>
	public static Style ResizerStyle()
	{
		string x = $@"<Style TargetType=""ad:LayoutGridResizerControl"" {Ns} {AdNs}>
  <Setter Property=""Background"" Value=""{Hex(AppBar)}""/>
  <Setter Property=""Template""><Setter.Value><ControlTemplate TargetType=""ad:LayoutGridResizerControl""><Border Background=""{{TemplateBinding Background}}""/></ControlTemplate></Setter.Value></Setter>
</Style>";
		return (Style)XamlReader.Parse(x);
	}
}

/// <summary>
/// A floating panel over the scene view (Unity "overlay"): an owned, borderless window that never takes activation (keyboard focus stays in the editor)
/// and follows the scene view's top-left / top-right corner. Real WPF window, so its buttons, hover and tooltips work over the native render window.
/// </summary>
public sealed class SceneOverlayPanel : Window
{
	private readonly FrameworkElement _target;
	private readonly Func<Size, Point> _place;
	private readonly DispatcherTimer _timer;
	private Rect _last;

	public SceneOverlayPanel(Window owner, FrameworkElement target, FrameworkElement content, Func<Size, Point> place)
	{
		Owner = owner;
		_target = target;
		_place = place;
		WindowStyle = WindowStyle.None;
		AllowsTransparency = true;
		Background = Brushes.Transparent;
		ShowInTaskbar = false;
		ShowActivated = false;
		ResizeMode = ResizeMode.NoResize;
		SizeToContent = SizeToContent.WidthAndHeight;
		Title = "Scene Overlay Panel";
		Content = content;
		Focusable = false;
		SourceInitialized += (_, _) =>
		{
			IntPtr h = new WindowInteropHelper(this).Handle;
			long ex = GetWindowLongPtr(h, -20).ToInt64();
			ex |= 0x80 | 0x08000000; // TOOLWINDOW | NOACTIVATE
			SetWindowLongPtr(h, -20, new IntPtr(ex));
			// Windows keeps every top-level window at least SM_CXMINTRACK (~136 px) wide: drop that floor so the tool strip hugs its buttons
			HwndSource.FromHwnd(h)?.AddHook(MinSizeHook);
		};
		_timer = new DispatcherTimer(TimeSpan.FromMilliseconds(50), DispatcherPriority.Render, (_, _) => Tick(), Dispatcher);
		owner.Closed += (_, _) => _timer.Stop();
	}

	/// <summary>False hides the panel (for example while the scene shows the stage camera preview).</summary>
	public bool Wanted { get; set; } = true;

	/// <summary>All panels step aside while the scene shows what the player sees.</summary>
	public static bool PlayerPicture { get; set; }

	public void Start()
	{
		Show();
		_timer.Start();
	}

	private void Tick()
	{
		try
		{
			bool visible = Wanted && !PlayerPicture && _target.IsVisible && Owner != null && Owner.WindowState != WindowState.Minimized && _target.ActualWidth > 80 && _target.ActualHeight > 80 && PresentationSource.FromVisual(_target) != null;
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
			Point off = _place(r.Size);
			Rect want = new Rect(r.Left + off.X, r.Top + off.Y, ActualWidth, ActualHeight);
			if (want != _last)
			{
				_last = want;
				Left = want.Left;
				Top = want.Top;
			}
		}
		catch
		{
		}
	}

	private static IntPtr MinSizeHook(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
	{
		if (msg == 0x0024) // WM_GETMINMAXINFO: ptMinTrackSize at offset 24
		{
			Marshal.WriteInt32(lParam, 24, 1);
			Marshal.WriteInt32(lParam, 28, 1);
			handled = true;
		}
		return IntPtr.Zero;
	}

	[DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
	private static extern IntPtr GetWindowLongPtr(IntPtr hWnd, int nIndex);

	[DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")]
	private static extern IntPtr SetWindowLongPtr(IntPtr hWnd, int nIndex, IntPtr value);
}
