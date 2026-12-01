using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using TLOUSceneEditor.Core;
using TLOUSceneEditor.Editing;
using TLOUSceneEditor.Unity;
using TLOUSceneEditor.Viewport;

namespace TLOUSceneEditor;

/// <summary>Hidden objects window (Ctrl+H / the "Hidden" toolbar button): every thing the view hides (spawners, level items, folder / level / group hides) and every geometry removal
/// saved in the map's geoedits json (whole instances, triangle sets), each with a one-click Show / Restore, plus "Show all". Everything goes through the editor's undo stack.</summary>
public partial class MainWindow
{
	private Window? _hiddenWin;
	private StackPanel? _hiddenList;
	private TextBlock? _hiddenHead;
	private Action? _hiddenUndoHook;

	private void ShowHiddenWindow()
	{
		if (_hiddenWin != null)
		{
			_hiddenWin.Activate();
			RefreshHiddenWindow();
			return;
		}
		_hiddenList = new StackPanel { Margin = new Thickness(6) };
		_hiddenHead = new TextBlock { Margin = new Thickness(8, 6, 8, 2), TextWrapping = TextWrapping.Wrap };
		Button all = new Button { Content = "Show all (view hides)", Padding = new Thickness(10, 2, 10, 2), Margin = new Thickness(8, 4, 4, 4), ToolTip = "Show every hidden spawner / level item / folder (Ctrl+Z undoes it). Geometry removals are restored one by one below." };
		all.Click += (_, _) => _unityHierarchy?.ShowAllHidden();
		Button refresh = new Button { Content = "Refresh", Padding = new Thickness(10, 2, 10, 2), Margin = new Thickness(4) };
		refresh.Click += (_, _) => RefreshHiddenWindow();
		StackPanel top = new StackPanel { Orientation = Orientation.Horizontal };
		top.Children.Add(all);
		top.Children.Add(refresh);
		DockPanel dp = new DockPanel();
		DockPanel.SetDock(top, Dock.Top);
		DockPanel.SetDock(_hiddenHead, Dock.Top);
		dp.Children.Add(top);
		dp.Children.Add(_hiddenHead);
		dp.Children.Add(new ScrollViewer { Content = _hiddenList, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
		_hiddenWin = new Window
		{
			Title = "Hidden objects",
			Width = 640,
			Height = 520,
			Owner = this,
			Content = dp,
			Background = (TryFindResource("Brush.Surface") as Brush) ?? new SolidColorBrush(Color.FromRgb(0x25, 0x25, 0x26)),
			Foreground = new SolidColorBrush(Color.FromRgb(0xDD, 0xDD, 0xDD)),
			ShowInTaskbar = false
		};
		_hiddenUndoHook = () => Dispatcher.BeginInvoke(new Action(RefreshHiddenWindow));
		_document.Undo.Changed += _hiddenUndoHook;
		_hiddenWin.Closed += (_, _) =>
		{
			if (_hiddenUndoHook != null)
			{
				_document.Undo.Changed -= _hiddenUndoHook;
			}
			_hiddenWin = null;
		};
		_hiddenWin.Show();
		RefreshHiddenWindow();
	}

	private Button HiddenBtn(string text, Action a)
	{
		Button b = new Button { Content = text, Padding = new Thickness(8, 0, 8, 0), Margin = new Thickness(6, 0, 0, 0) };
		b.Click += (_, _) => { a(); RefreshHiddenWindow(); };
		return b;
	}

	private void HiddenRow(string text, string button, Action a)
	{
		DockPanel row = new DockPanel { Margin = new Thickness(0, 1, 0, 1) };
		Button b = HiddenBtn(button, a);
		DockPanel.SetDock(b, Dock.Right);
		row.Children.Add(b);
		row.Children.Add(new TextBlock { Text = text, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center, ToolTip = text });
		_hiddenList!.Children.Add(row);
	}

	private void HiddenSection(string title)
	{
		_hiddenList!.Children.Add(new TextBlock { Text = title, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 8, 0, 2) });
	}

	private void RefreshHiddenWindow()
	{
		if (_hiddenWin == null || _hiddenList == null || _viewport == null)
		{
			return;
		}
		_hiddenList.Children.Clear();
		const int cap = 300;
		List<Spawner> sp = _document.Spawners.Where(_viewport.IsSpawnerHidden).ToList();
		List<MapItem> its = _viewport.MapItems.Where(i => i.Hidden).ToList();
		List<GeoEditEntry> geo = _geoEdits.Where(e => e.Active && (e.Kind == "instance" || e.Kind == "tris" || e.Kind == "detach")).ToList();
		IReadOnlyCollection<string> keys = _unityHierarchy?.HiddenKeys ?? Array.Empty<string>();
		_hiddenHead!.Text = $"{sp.Count} hidden marker(s), {its.Count} hidden level item(s), {keys.Count} hidden folder / level / group, {geo.Count} removed geometry entr{(geo.Count == 1 ? "y" : "ies")} (geoedits json). Ctrl+Z / Ctrl+Y undo and redo every action here.";
		HiddenSection($"Removed geometry (saved in {System.IO.Path.GetFileName(GeoSpecPath() ?? "(no map open)")})");
		if (geo.Count == 0)
		{
			_hiddenList.Children.Add(new TextBlock { Text = "none", Foreground = HierarchyPanel.FaintBrush });
		}
		foreach (GeoEditEntry g in geo)
		{
			GeoEditEntry gg = g;
			HiddenRow($"{g.Name}   ({g.Kind}, {g.Level}{(g.Kind == "tris" ? ", " + g.Tris.Count + " tris" : "")})", "Restore", () =>
			{
				GeoRemoveCommand cmd = new GeoRemoveCommand(this, gg, fresh: false, active: false, $"Restore {gg.Name}");
				cmd.Apply();
				_document.Undo.Record(cmd);
			});
		}
		HiddenSection("Hidden folders / levels / groups");
		if (keys.Count == 0)
		{
			_hiddenList.Children.Add(new TextBlock { Text = "none (the eye icons in the Hierarchy; 'Show all' clears them)", Foreground = HierarchyPanel.FaintBrush });
		}
		foreach (string k in keys.OrderBy(x => x).Take(cap))
		{
			_hiddenList.Children.Add(new TextBlock { Text = k, Margin = new Thickness(0, 1, 0, 1) });
		}
		HiddenSection("Hidden markers");
		if (sp.Count == 0)
		{
			_hiddenList.Children.Add(new TextBlock { Text = "none", Foreground = HierarchyPanel.FaintBrush });
		}
		foreach (Spawner s in sp.Take(cap))
		{
			Spawner ss = s;
			HiddenRow($"{s.SpawnerName}   ({MapKit.KindName(MapKit.Classify(s))})", "Show", () => _unityHierarchy?.RunFlagChange("Show " + ss.SpawnerName, () => _viewport.SetSpawnerHidden(ss, false)));
		}
		HiddenSection("Hidden level items");
		if (its.Count == 0)
		{
			_hiddenList.Children.Add(new TextBlock { Text = "none", Foreground = HierarchyPanel.FaintBrush });
		}
		foreach (MapItem i in its.Take(cap))
		{
			MapItem ii = i;
			HiddenRow($"{i.Name}   · {System.IO.Path.GetFileNameWithoutExtension(i.Source)}", "Show", () => _unityHierarchy?.RunFlagChange("Show " + ii.Name, () => _viewport.SetMapItemHidden(ii, false)));
		}
		if (its.Count > cap || sp.Count > cap)
		{
			_hiddenList.Children.Add(new TextBlock { Text = $"(first {cap} of each listed; 'Show all' covers the rest)", Foreground = HierarchyPanel.FaintBrush, Margin = new Thickness(0, 6, 0, 0) });
		}
	}
}
