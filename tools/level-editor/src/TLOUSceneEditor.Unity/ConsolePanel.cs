using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Threading;
using TLOUSceneEditor.Core;

namespace TLOUSceneEditor.Unity;

public sealed class ConsoleEntry
{
	public DateTime Time;
	public string Level = "";
	public string Message = "";
	public int Count = 1;

	public string TimeText => Time.ToString("HH:mm:ss");
	public string Glyph => Level == "ERROR" ? "" : Level == "WARN" ? "" : "";
	public Brush GlyphBrush => Level == "ERROR" ? ConsolePanel.ErrorBrush : Level == "WARN" ? ConsolePanel.WarnBrush : ConsolePanel.InfoBrush;
	public string CountText => Count > 1 ? Count.ToString() : "";
}

/// <summary>Unity-style Console: every log line, Clear / Collapse / Info / Warnings / Errors filters, search, copy.</summary>
public sealed class ConsolePanel : DockPanel
{
	public static Brush ErrorBrush = new SolidColorBrush(Color.FromRgb(0xF0, 0x60, 0x60));
	public static Brush WarnBrush = new SolidColorBrush(Color.FromRgb(0xF0, 0xC0, 0x40));
	public static Brush InfoBrush = new SolidColorBrush(Color.FromRgb(0xB0, 0xB0, 0xB0));

	private readonly ConcurrentQueue<ConsoleEntry> _incoming = new ConcurrentQueue<ConsoleEntry>();
	private readonly List<ConsoleEntry> _all = new List<ConsoleEntry>();
	private readonly BulkCollection<ConsoleEntry> _shown = new BulkCollection<ConsoleEntry>();
	private readonly ListBox _list = new ListBox();
	private readonly TextBox _search = new TextBox();
	private readonly ToggleButton _info = new ToggleButton { IsChecked = true };
	private readonly ToggleButton _warn = new ToggleButton { IsChecked = true };
	private readonly ToggleButton _err = new ToggleButton { IsChecked = true };
	private readonly ToggleButton _collapse = new ToggleButton { Content = "Collapse", IsChecked = false };
	private readonly ToggleButton _phases = new ToggleButton { Content = "Phases", IsChecked = false, ToolTip = "Show internal PHASE trace lines" };
	private readonly DispatcherTimer _timer;
	private bool _dirty;
	private int _infoCount;
	private int _warnCount;
	private int _errCount;

	/// <summary>Raised on the UI thread for each new warning / error (status bar badge).</summary>
	public event Action<ConsoleEntry>? Problem;

	public ConsolePanel()
	{
		Background = (Application.Current.TryFindResource("Brush.Surface") as Brush) ?? Brushes.Black;
		StackPanel bar = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(4, 3, 4, 3) };
		Button clear = new Button { Content = "Clear", Padding = new Thickness(8, 1, 8, 1), Margin = new Thickness(0, 0, 4, 0) };
		clear.Click += (_, _) => Clear();
		bar.Children.Add(clear);
		foreach (ToggleButton t in new[] { _collapse, _phases, _info, _warn, _err })
		{
			t.Padding = new Thickness(8, 1, 8, 1);
			t.Margin = new Thickness(0, 0, 4, 0);
			t.Checked += (_, _) => Refilter();
			t.Unchecked += (_, _) => Refilter();
			bar.Children.Add(t);
		}
		_search.Width = 200;
		_search.Margin = new Thickness(8, 0, 0, 0);
		_search.ToolTip = "Filter messages";
		_search.TextChanged += (_, _) => Refilter();
		bar.Children.Add(_search);
		DockPanel.SetDock(bar, Dock.Top);
		Children.Add(bar);
		_list.ItemsSource = _shown;
		_list.Background = Brushes.Transparent;
		_list.BorderThickness = new Thickness(0);
		_list.SelectionMode = SelectionMode.Extended;
		_list.HorizontalContentAlignment = HorizontalAlignment.Stretch;
		VirtualizingPanel.SetIsVirtualizing(_list, true);
		VirtualizingPanel.SetVirtualizationMode(_list, VirtualizationMode.Recycling);
		ScrollViewer.SetHorizontalScrollBarVisibility(_list, ScrollBarVisibility.Disabled);
		_list.ItemTemplate = (DataTemplate)XamlReader.Parse(@"<DataTemplate xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation'>
  <Grid Margin='0,1,0,1'>
    <Grid.ColumnDefinitions><ColumnDefinition Width='18'/><ColumnDefinition Width='58'/><ColumnDefinition Width='*'/><ColumnDefinition Width='Auto'/></Grid.ColumnDefinitions>
    <TextBlock Text='{Binding Glyph}' FontFamily='Segoe MDL2 Assets' Foreground='{Binding GlyphBrush}' VerticalAlignment='Top' Margin='0,2,0,0'/>
    <TextBlock Grid.Column='1' Text='{Binding TimeText}' Foreground='#808080' FontFamily='Consolas'/>
    <TextBlock Grid.Column='2' Text='{Binding Message}' Foreground='#D8D8D8' TextWrapping='Wrap' FontFamily='Consolas'/>
    <Border Grid.Column='3' Background='#444' CornerRadius='6' Padding='5,0,5,0' Margin='4,0,0,0' VerticalAlignment='Top'><TextBlock Text='{Binding CountText}' Foreground='#DDD' FontSize='10'/></Border>
  </Grid>
</DataTemplate>");
		_list.KeyDown += (_, e) =>
		{
			if (e.Key == Key.C && Keyboard.Modifiers.HasFlag(ModifierKeys.Control))
			{
				CopySelection();
				e.Handled = true;
			}
		};
		ContextMenu cm = new ContextMenu();
		MenuItem copy = new MenuItem { Header = "Copy", InputGestureText = "Ctrl+C" };
		copy.Click += (_, _) => CopySelection();
		cm.Items.Add(copy);
		_list.ContextMenu = cm;
		Children.Add(_list);
		UpdateCounts();
		Log.Logged += OnLogged;
		_timer = new DispatcherTimer(TimeSpan.FromMilliseconds(150), DispatcherPriority.Background, (_, _) => Drain(), Dispatcher);
		_timer.Start();
	}

	private void OnLogged(DateTime t, string level, string message)
	{
		_incoming.Enqueue(new ConsoleEntry { Time = t, Level = level, Message = message });
	}

	private void Drain()
	{
		bool any = false;
		while (_incoming.TryDequeue(out ConsoleEntry? e))
		{
			any = true;
			_all.Add(e);
			if (e.Level == "ERROR")
			{
				_errCount++;
			}
			else if (e.Level == "WARN")
			{
				_warnCount++;
			}
			else
			{
				_infoCount++;
			}
			if (e.Level != "INFO")
			{
				Problem?.Invoke(e);
			}
		}
		if (_all.Count > 20000)
		{
			_all.RemoveRange(0, _all.Count - 15000);
		}
		if (any || _dirty)
		{
			_dirty = false;
			UpdateCounts();
			Refilter(scrollToEnd: true);
		}
	}

	private void UpdateCounts()
	{
		_info.Content = $"Info {_infoCount}";
		_warn.Content = $"Warnings {_warnCount}";
		_err.Content = $"Errors {_errCount}";
	}

	private void Refilter()
	{
		Refilter(scrollToEnd: false);
	}

	private void Refilter(bool scrollToEnd)
	{
		bool info = _info.IsChecked == true;
		bool warn = _warn.IsChecked == true;
		bool err = _err.IsChecked == true;
		bool phases = _phases.IsChecked == true;
		string q = _search.Text.Trim();
		IEnumerable<ConsoleEntry> src = _all.Where(e => (e.Level == "ERROR" ? err : e.Level == "WARN" ? warn : info) && (phases || !e.Message.StartsWith("PHASE ", StringComparison.Ordinal)) && (q.Length == 0 || e.Message.Contains(q, StringComparison.OrdinalIgnoreCase)));
		List<ConsoleEntry> list;
		if (_collapse.IsChecked == true)
		{
			list = src.GroupBy(e => e.Level + "|" + e.Message).Select(g => new ConsoleEntry { Time = g.Last().Time, Level = g.First().Level, Message = g.Key.Substring(g.Key.IndexOf('|') + 1), Count = g.Count() }).ToList();
		}
		else
		{
			list = src.ToList();
		}
		bool atEnd = true;
		ScrollViewer? sv = FindScroll(_list);
		if (sv != null)
		{
			atEnd = sv.VerticalOffset >= sv.ScrollableHeight - 2;
		}
		_shown.ReplaceAll(list);
		if (scrollToEnd && atEnd && list.Count > 0)
		{
			_list.ScrollIntoView(list[list.Count - 1]);
		}
	}

	private static ScrollViewer? FindScroll(DependencyObject d)
	{
		if (d is ScrollViewer sv)
		{
			return sv;
		}
		for (int i = 0; i < VisualTreeHelper.GetChildrenCount(d); i++)
		{
			ScrollViewer? r = FindScroll(VisualTreeHelper.GetChild(d, i));
			if (r != null)
			{
				return r;
			}
		}
		return null;
	}

	public void Clear()
	{
		_all.Clear();
		_infoCount = _warnCount = _errCount = 0;
		UpdateCounts();
		Refilter();
	}

	private void CopySelection()
	{
		IEnumerable<ConsoleEntry> sel = _list.SelectedItems.Count > 0 ? _list.SelectedItems.Cast<ConsoleEntry>() : _shown;
		string text = string.Join(Environment.NewLine, sel.Select(e => $"[{e.TimeText}] [{e.Level}] {e.Message}"));
		try
		{
			Clipboard.SetText(text);
		}
		catch
		{
		}
	}
}
