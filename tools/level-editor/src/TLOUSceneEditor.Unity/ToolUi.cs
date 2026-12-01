using System;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using U = TLOUSceneEditor.Unity.UnityLook;

namespace TLOUSceneEditor.Unity;

/// <summary>
/// design-tools pass: the docked "Tool Settings" panel of a scene mode (Geometry edit, Collision edit). It replaces the free 500x800
/// windows: it sits at the top right of the scene view and follows it, has a title, a one-line hint and a scrolling body, and keys pressed
/// in it (outside text boxes) go to the editor, so W / E / R / Esc / Del keep working after a click on a button. Closing it ends the mode
/// (the old window's Closed handlers still run).
/// </summary>
public sealed class ToolPanel : Window
{
	public const double PanelWidth = 340;

	private readonly FrameworkElement _target;
	private readonly DispatcherTimer _timer;
	private readonly TextBlock _title;
	private readonly TextBlock _hint;
	private readonly ScrollViewer _scroll;
	private Rect _last;

	/// <summary>Keys pressed in the panel (focus not in a text box) go here: the editor's own key handler.</summary>
	public Action<KeyEventArgs>? ForwardKey;

	public ToolPanel(Window owner, FrameworkElement target, string title)
	{
		Owner = owner;
		_target = target;
		Title = title;
		WindowStyle = WindowStyle.None;
		AllowsTransparency = true;
		Background = Brushes.Transparent;
		ShowInTaskbar = false;
		ShowActivated = false;
		ResizeMode = ResizeMode.NoResize;
		SizeToContent = SizeToContent.Height;
		Width = PanelWidth;
		Foreground = U.B(U.Text);
		DockPanel head = new DockPanel { Margin = new Thickness(8, 6, 4, 2) };
		Button close = new Button { Style = U.FlatButton, Content = "✕", ToolTip = "Leave the mode (Esc)", Width = 22, Height = 20, Padding = new Thickness(0), FontSize = 11 };
		close.Click += (_, _) => Close();
		DockPanel.SetDock(close, Dock.Right);
		head.Children.Add(close);
		_title = new TextBlock { Text = title, FontWeight = FontWeights.SemiBold, FontSize = 13, Foreground = U.B(U.Text), VerticalAlignment = VerticalAlignment.Center };
		head.Children.Add(_title);
		_hint = new TextBlock { Foreground = U.B(U.TextDim), FontSize = 11, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(8, 0, 8, 6) };
		_scroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Padding = new Thickness(8, 0, 8, 8) };
		DockPanel root = new DockPanel();
		DockPanel.SetDock(head, Dock.Top);
		DockPanel.SetDock(_hint, Dock.Top);
		root.Children.Add(head);
		root.Children.Add(_hint);
		root.Children.Add(_scroll);
		Border frame = new Border
		{
			Child = root,
			Background = U.B(Color.FromRgb(0x2E, 0x2E, 0x2E)),
			BorderBrush = U.B(Color.FromRgb(0x1A, 0x1A, 0x1A)),
			BorderThickness = new Thickness(1),
			CornerRadius = new CornerRadius(4),
			SnapsToDevicePixels = true
		};
		TextElement.SetForeground(frame, U.B(U.Text));
		Content = frame;
		PreviewKeyDown += (_, e) =>
		{
			if (Keyboard.FocusedElement is TextBox || Keyboard.FocusedElement is ComboBox || Keyboard.FocusedElement is ComboBoxItem)
			{
				if (e.Key == Key.Escape)
				{
					Keyboard.ClearFocus();
					Owner?.Activate();
					e.Handled = true;
				}
				return;
			}
			ForwardKey?.Invoke(e);
		};
		_timer = new DispatcherTimer(TimeSpan.FromMilliseconds(50), DispatcherPriority.Render, (_, _) => Follow(), Dispatcher);
		owner.Closed += (_, _) => _timer.Stop();
		Closed += (_, _) => _timer.Stop();
		IsVisibleChanged += (_, _) =>
		{
			if (IsVisible)
			{
				_timer.Start();
				Follow();
			}
		};
	}

	/// <summary>The panel content (was the old window's Content).</summary>
	public object? Body
	{
		get => _scroll.Content;
		set => _scroll.Content = value;
	}

	/// <summary>One line under the title: what to do now.</summary>
	public string Hint
	{
		get => _hint.Text;
		set
		{
			_hint.Text = value;
			_hint.Visibility = string.IsNullOrEmpty(value) ? Visibility.Collapsed : Visibility.Visible;
		}
	}

	private void Follow()
	{
		try
		{
			bool visible = _target.IsVisible && Owner != null && Owner.WindowState != WindowState.Minimized && PresentationSource.FromVisual(_target) != null;
			if (!visible)
			{
				return;
			}
			Point tl = _target.PointToScreen(new Point(0, 0));
			Point br = _target.PointToScreen(new Point(_target.ActualWidth, _target.ActualHeight));
			DpiScale dpi = VisualTreeHelper.GetDpi(_target);
			Rect r = new Rect(tl.X / dpi.DpiScaleX, tl.Y / dpi.DpiScaleY, (br.X - tl.X) / dpi.DpiScaleX, (br.Y - tl.Y) / dpi.DpiScaleY);
			MaxHeight = Math.Max(200, r.Height - 52);
			// top right, under the view gizmo's row; wide scenes keep the gizmo free
			Rect want = new Rect(r.Right - PanelWidth - 8, r.Top + 44, PanelWidth, ActualHeight);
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
}

/// <summary>small building blocks for tool panels: sections, labelled X / Y / Z fields with drag-to-scrub, sliders that show their value.</summary>
public static class ToolUi
{
	public static readonly Color AxisX = Color.FromRgb(0xE0, 0x4E, 0x4E);
	public static readonly Color AxisY = Color.FromRgb(0x7C, 0xC4, 0x4E);
	public static readonly Color AxisZ = Color.FromRgb(0x4E, 0x8A, 0xE8);
	private static readonly Color Frame = Color.FromRgb(0x46, 0x46, 0x46);

	/// <summary>Collapsible section: short title (long explanation in the tooltip of the title), body below.</summary>
	public static Border Section(string title, string tip, UIElement body, bool expanded = true)
	{
		StackPanel sp = new StackPanel();
		DockPanel head = new DockPanel { Background = Brushes.Transparent, Cursor = Cursors.Hand, Margin = new Thickness(0, 0, 0, 4), ToolTip = string.IsNullOrEmpty(tip) ? null : tip };
		TextBlock chevron = new TextBlock { Text = expanded ? "▾" : "▸", Foreground = U.B(U.TextDim), FontSize = 11, Width = 14, VerticalAlignment = VerticalAlignment.Center };
		head.Children.Add(chevron);
		head.Children.Add(new TextBlock { Text = title, FontWeight = FontWeights.SemiBold, FontSize = 12, Foreground = U.B(U.Text), VerticalAlignment = VerticalAlignment.Center });
		sp.Children.Add(head);
		sp.Children.Add(body);
		body.Visibility = expanded ? Visibility.Visible : Visibility.Collapsed;
		head.MouseLeftButtonUp += (_, e) =>
		{
			bool open = body.Visibility != Visibility.Visible;
			body.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
			chevron.Text = open ? "▾" : "▸";
			e.Handled = true;
		};
		return new Border { BorderBrush = U.B(Frame), BorderThickness = new Thickness(0, 1, 0, 0), Padding = new Thickness(0, 6, 0, 4), Child = sp };
	}

	/// <summary>A tool button (primary = accent fill for the main action of a section).</summary>
	public static Button Btn(string text, string tip, Action click, bool primary = false)
	{
		Button b = new Button
		{
			Style = U.OverlayButton,
			Content = text,
			ToolTip = string.IsNullOrEmpty(tip) ? null : tip,
			Padding = new Thickness(8, 2, 8, 2),
			Margin = new Thickness(0, 0, 4, 4),
			MinHeight = 22,
			Foreground = U.B(U.Text)
		};
		if (primary)
		{
			b.Background = U.B(U.Active);
		}
		b.Click += (_, _) => click();
		return b;
	}

	/// <summary>A dim label in a row.</summary>
	public static TextBlock Label(string text, double width = double.NaN) => new TextBlock
	{
		Text = text,
		Foreground = U.B(U.TextDim),
		FontSize = 12,
		Width = width,
		VerticalAlignment = VerticalAlignment.Center,
		Margin = new Thickness(0, 0, 6, 4)
	};

	/// <summary>Coloured axis letter + the field + unit. Dragging the letter left / right scrubs the number (Shift = fine, Ctrl = coarse).</summary>
	public static FrameworkElement Axis(TextBox box, string axis, Color color, string unit = "m", double step = 0.01)
	{
		box.Width = double.IsNaN(box.Width) || box.Width < 54 ? 54 : box.Width;
		box.Margin = new Thickness(0);
		box.VerticalContentAlignment = VerticalAlignment.Center;
		Border tag = new Border
		{
			Background = U.B(color),
			Width = 16,
			CornerRadius = new CornerRadius(2, 0, 0, 2),
			Cursor = Cursors.SizeWE,
			ToolTip = $"Drag left / right to change {axis} (Shift = fine, Ctrl = coarse)",
			Child = new TextBlock { Text = axis, Foreground = Brushes.White, FontSize = 11, FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center }
		};
		Scrub(tag, box, step);
		StackPanel row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 6, 4) };
		row.Children.Add(tag);
		row.Children.Add(box);
		if (!string.IsNullOrEmpty(unit))
		{
			row.Children.Add(new TextBlock { Text = unit, Foreground = U.B(U.TextDim), FontSize = 11, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(3, 0, 0, 0) });
		}
		return row;
	}

	/// <summary>A named field (no axis colour), e.g. "w" / "yaw" / "Y", same scrub behaviour.</summary>
	public static FrameworkElement Field(TextBox box, string name, string unit = "m", double step = 0.01)
	{
		return Axis(box, name, Color.FromRgb(0x5A, 0x5A, 0x5A), unit, step);
	}

	private static void Scrub(FrameworkElement handle, TextBox box, double step)
	{
		Point? down = null;
		double start = 0;
		handle.MouseLeftButtonDown += (_, e) =>
		{
			down = e.GetPosition(handle);
			start = double.TryParse(box.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out double v) ? v : 0;
			handle.CaptureMouse();
			e.Handled = true;
		};
		handle.MouseMove += (_, e) =>
		{
			if (down == null || !handle.IsMouseCaptured)
			{
				return;
			}
			double dx = e.GetPosition(handle).X - down.Value.X;
			double k = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) ? 0.1 : Keyboard.Modifiers.HasFlag(ModifierKeys.Control) ? 10 : 1;
			double v = start + Math.Round(dx) * step * k;
			box.Text = v.ToString(step >= 1 ? "0" : step >= 0.1 ? "0.0" : "0.00", CultureInfo.InvariantCulture);
		};
		handle.MouseLeftButtonUp += (_, e) =>
		{
			down = null;
			handle.ReleaseMouseCapture();
			e.Handled = true;
		};
	}

	/// <summary>Label, slider and its live value with the unit.</summary>
	public static FrameworkElement SliderRow(string label, Slider s, string format = "0.00", string unit = "m", double labelWidth = 84)
	{
		s.Width = double.NaN;
		s.Margin = new Thickness(0);
		s.VerticalAlignment = VerticalAlignment.Center;
		TextBlock val = new TextBlock { Foreground = U.B(U.Text), FontSize = 11, Width = 52, TextAlignment = TextAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
		void Upd() => val.Text = s.Value.ToString(format, CultureInfo.InvariantCulture) + (unit.Length > 0 ? " " + unit : "");
		s.ValueChanged += (_, _) => Upd();
		Upd();
		DockPanel dp = new DockPanel { Margin = new Thickness(0, 0, 0, 4) };
		TextBlock lb = Label(label, labelWidth);
		lb.Margin = new Thickness(0, 0, 6, 0);
		DockPanel.SetDock(lb, Dock.Left);
		DockPanel.SetDock(val, Dock.Right);
		dp.Children.Add(lb);
		dp.Children.Add(val);
		dp.Children.Add(s);
		return dp;
	}

	/// <summary>Label + control on one row.</summary>
	public static FrameworkElement Row(string label, UIElement control, double labelWidth = 84)
	{
		DockPanel dp = new DockPanel { Margin = new Thickness(0, 0, 0, 4) };
		TextBlock lb = Label(label, labelWidth);
		lb.Margin = new Thickness(0, 0, 6, 0);
		DockPanel.SetDock(lb, Dock.Left);
		dp.Children.Add(lb);
		dp.Children.Add(control);
		return dp;
	}

	/// <summary>Buttons / fields flowing left to right.</summary>
	public static WrapPanel Flow(params UIElement[] items)
	{
		WrapPanel w = new WrapPanel();
		foreach (UIElement e in items)
		{
			w.Children.Add(e);
		}
		return w;
	}

	/// <summary>Small dim note (status / result line).</summary>
	public static TextBlock Note(string text = "") => new TextBlock { Text = text, Foreground = U.B(U.TextDim), FontSize = 11, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 4) };
}
