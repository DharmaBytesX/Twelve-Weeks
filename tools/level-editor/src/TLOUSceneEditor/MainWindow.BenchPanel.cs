using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using TLOUSceneEditor.Core;
using TLOUSceneEditor.Unity;
using TLOUSceneEditor.Viewport;

namespace TLOUSceneEditor;

/// <summary>Workbench placer: its window, the list of bench models and the drawing over the scene (the page as the player sees it).</summary>
public partial class MainWindow
{
	private Window? _benchWin, _benchPickWin;
	private bool _benchBusyUi;
	private readonly List<Action> _benchRefresh = new List<Action>();
	private StackPanel? _benchWarn;
	private TextBlock? _benchState;
	private readonly Dictionary<string, ImageSource?> _benchPics = new Dictionary<string, ImageSource?>();

	private static bool BenchQuiet => Environment.GetEnvironmentVariable("T2R_EDITOR_QUIET") == "1";

	// ------------------------------------------------------------------ the window

	private static Brush BRes(string k) => (Brush)SdkViewerStyle.Resources[k];

	private static TextBlock BText(string t, bool dim = false, double size = 12.5) => new TextBlock { Text = t, Foreground = BRes(dim ? "Dim" : "Text"), FontSize = size, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };

	private static Button BBtn(string t, Action a, string tip = "", string style = "Btn")
	{
		Button b = new Button { Content = style == "Icon" ? new TextBlock { Text = t, FontFamily = UnityLook.IconFont } : t, Style = SdkViewerStyle.Get(style), ToolTip = tip.Length > 0 ? tip : null, Focusable = false };
		b.Click += (_, _) => a();
		return b;
	}

	/// <summary>Things side by side, all the same width.</summary>
	private static UniformGrid BEven(params UIElement[] e)
	{
		UniformGrid g = new UniformGrid { Rows = 1, Margin = new Thickness(-3, 6, -3, 0) };
		foreach (UIElement x in e)
		{
			((FrameworkElement)x).Margin = new Thickness(3, 0, 3, 0);
			g.Children.Add(x);
		}
		return g;
	}

	/// <summary>A label with its boxes.</summary>
	private static Grid BLine(string label, string tip, params UIElement[] e)
	{
		Grid g = new Grid { Margin = new Thickness(0, 6, 0, 0), ToolTip = tip.Length > 0 ? tip : null, Background = Brushes.Transparent };
		g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(112) });
		g.ColumnDefinitions.Add(new ColumnDefinition());
		g.Children.Add(BText(label, true));
		UniformGrid u = new UniformGrid { Rows = 1, Margin = new Thickness(0, 0, -3, 0) };
		foreach (UIElement x in e)
		{
			if (x is TextBox t)
			{
				t.Width = double.NaN;
			}
			((FrameworkElement)x).Margin = new Thickness(3, 0, 3, 0);
			u.Children.Add(x);
		}
		Grid.SetColumn(u, 1);
		g.Children.Add(u);
		return g;
	}

	private static Border BCard(string title, params UIElement[] e)
	{
		StackPanel p = new StackPanel();
		if (title.Length > 0)
		{
			p.Children.Add(new TextBlock { Text = title, Foreground = BRes("Text"), FontSize = 14, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 2) });
		}
		foreach (UIElement x in e)
		{
			p.Children.Add(x);
		}
		return new Border { Background = new SolidColorBrush(Color.FromRgb(0x2E, 0x2F, 0x31)), CornerRadius = new CornerRadius(7), Padding = new Thickness(14, 11, 14, 13), Margin = new Thickness(0, 0, 0, 8), Child = p };
	}

	private void BuildBenchWindow()
	{
		_benchRefresh.Clear();
		_benchWarn = new StackPanel { Margin = new Thickness(0, 4, 0, 0) };
		_benchState = BText("", true);
		StackPanel body = new StackPanel { Margin = new Thickness(12, 12, 8, 4) };
		body.Children.Add(BenchSceneCard());
		body.Children.Add(BenchModelCard());
		body.Children.Add(BenchGunCard());
		body.Children.Add(BenchCameraCard());
		body.Children.Add(BenchLampCard());
		body.Children.Add(BCard("Checks", _benchWarn, BEven(BBtn("Check every gun, both sides", BenchCheckAll))));
		DockPanel root = new DockPanel { Resources = SdkViewerStyle.Resources, Background = BRes("Side") };
		System.Windows.Documents.TextElement.SetForeground(root, BRes("Text"));
		StackPanel foot = new StackPanel();
		foot.Children.Add(_benchState);
		Button lines = BBtn("Live test", BenchLines, "The lines for a test build of the game: put next to its exe they show every change within 2 seconds.");
		foot.Children.Add(BEven(BBtn("Save", BenchSave, "Writes bench_places.json.", "Main"), BBtn("Undo", BenchUndoOne), BBtn("As saved", BenchBack, "Back to what the file says."), lines));
		Border bar = new Border { Background = BRes("Field"), Padding = new Thickness(14, 9, 14, 12), Child = foot };
		DockPanel.SetDock(bar, Dock.Bottom);
		root.Children.Add(bar);
		root.Children.Add(new ScrollViewer { Content = body, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled });
		_benchWin = new Window
		{
			Title = "Workbench placer", Width = 430, Height = 900, MinWidth = 400, MinHeight = 400, Owner = this, ShowInTaskbar = false, Content = root, UseLayoutRounding = true,
			WindowStartupLocation = WindowStartupLocation.Manual, Left = Math.Max(0, Left + ActualWidth - 450), Top = Math.Max(0, Top + 60)
		};
		WindowStyling.Apply(_benchWin);
		_benchWin.WindowStartupLocation = WindowStartupLocation.Manual;
		BenchQuietWindow(_benchWin);
		_benchWin.Closing += (_, e) =>
		{
			if (_bench != null && _benchSaved != null && !_bench.Same(_benchSaved) && !BenchQuiet)
			{
				MessageBoxResult r = MessageBox.Show(_benchWin, "Save the workbench first?", "Workbench placer", MessageBoxButton.YesNoCancel, MessageBoxImage.Question);
				if (r == MessageBoxResult.Cancel)
				{
					e.Cancel = true;
				}
				else if (r == MessageBoxResult.Yes)
				{
					BenchSave();
				}
			}
		};
		_benchWin.Closed += (_, _) =>
		{
			_benchWin = null;
			_benchWarn = null;
			_benchState = null;
			_benchAllStop?.Cancel();
			BenchLeaveScene();
			_benchDoc = null;
			BenchIdle();   // the bench itself stays in the scene
		};
		_benchWin.Show();
	}

	private static void BenchQuietWindow(Window w)
	{
		if (BenchQuiet)
		{
			w.ShowActivated = false;
			w.WindowStartupLocation = WindowStartupLocation.Manual;
			w.Left = -4000;
		}
	}

	private Border BenchSceneCard()
	{
		UniformGrid two = new UniformGrid { Rows = 1 };
		foreach (var (text, key) in new[] { ("WLF menu", "menu-wlf"), ("Seraphite menu", "menu-ser") })
		{
			RadioButton b = new RadioButton { Style = SdkViewerStyle.Get("Seg"), GroupName = "bench-scene", Content = text, Focusable = false };
			b.Click += (_, _) =>
			{
				BenchOpen(key);
				RefreshBenchPanel();
			};
			_benchRefresh.Add(() => b.IsChecked = _bench != null && _bench.Scene == key.Substring(5));
			two.Children.Add(b);
		}
		return BCard("", new Border { Background = BRes("Field"), BorderBrush = BRes("Edge"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(5), Height = 34, Child = two },
			new TextBlock { Text = "Click the bench, the gun or a lamp. W moves it, E turns it. The camera too.", Foreground = BRes("Dim"), FontSize = 12, Margin = new Thickness(2, 8, 0, 0), TextWrapping = TextWrapping.Wrap });
	}

	private Border BenchModelCard()
	{
		Grid row = new Grid { Margin = new Thickness(0, 6, 0, 2) };
		row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
		row.ColumnDefinitions.Add(new ColumnDefinition());
		Image pic = new Image { Width = 104, Height = 84, Stretch = Stretch.Uniform };
		row.Children.Add(new Border { Child = pic, Margin = new Thickness(0, 0, 12, 0) });
		StackPanel col = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
		TextBlock name = BText("", false, 13.5), where = BText("", true, 12);
		col.Children.Add(name);
		col.Children.Add(where);
		col.Children.Add(BEven(BBtn("Choose", BenchPick, "Every workbench of the game, and every other table."), BBtn("None", BenchNone, "Only the guns: they lie on a table the scene already has.")));
		Grid.SetColumn(col, 1);
		row.Children.Add(col);
		_benchRefresh.Add(() =>
		{
			bool none = _bench != null && _bench.Actor.Length == 0;
			name.Text = _bench == null ? "" : none ? "No model" : _benchModel?.Label ?? _bench.Actor;
			name.ToolTip = _bench?.Actor;
			where.Text = none ? "the scene's own table" : _benchModel?.Where ?? "";
			BenchModelPic(pic, _bench == null || none ? null : _benchModel);
		});
		return BCard("Workbench", row,
			BEven(BBtn("Find a free place", BenchFindSpot, "Puts the bench on a free floor near the characters, its back to a wall. Press again for the next one.", "Main")),
			BEven(BBtn("Put it where I look", BenchHere, "The bench stands on what the middle of the view points at, its front to you."), BBtn("Down to the floor", BenchDrop)),
			BEven(BBtn("-90\u00B0", () => BenchTurnBy(-90f), "Turn"), BBtn("-5\u00B0", () => BenchTurnBy(-5f), "Turn"), BBtn("+5\u00B0", () => BenchTurnBy(5f), "Turn"), BBtn("+90\u00B0", () => BenchTurnBy(90f), "Turn"), BBtn("Go to it", BenchGoTo)),
			BenchNums("Place", () => _bench?.Pos ?? default, v => BenchEdit(p => p.Pos = v), "x, height, z"),
			BLine("Turn", "degrees", BenchBox(() => _bench?.Yaw ?? 0f, v => BenchEdit(p => p.Yaw = BenchWrap(v)), "0.0")));
	}

	private Border BenchGunCard()
	{
		ComboBox gun = new ComboBox { MaxDropDownHeight = 520 };
		foreach (BenchPlaces.Gun g in _benchGuns)
		{
			gun.Items.Add(g);
		}
		gun.SelectionChanged += (_, _) =>
		{
			if (!_benchBusyUi && gun.SelectedItem is BenchPlaces.Gun g)
			{
				BenchShow(g, _benchFlip);
			}
		};
		Image card = new Image { Height = 96, Stretch = Stretch.Uniform, Margin = new Thickness(0, 8, 0, 2) };
		TextBlock flipText = BText("Flip");
		Button flip = new Button { Content = flipText, Style = SdkViewerStyle.Get("Btn"), Focusable = false };
		flip.Click += (_, _) => BenchShow(_benchGun, _benchFlip ^ 1);
		_benchRefresh.Add(() =>
		{
			gun.SelectedItem = _benchGun;
			card.Source = BenchPic(_benchGun?.Card ?? "");
			flipText.Text = _benchFlip == 0 ? "Flip to its other side" : "Flip back";
		});
		void Step(int d)
		{
			if (_benchGuns.Count > 0)
			{
				int i = _benchGun == null ? 0 : _benchGuns.IndexOf(_benchGun);
				BenchShow(_benchGuns[(i + d + _benchGuns.Count) % _benchGuns.Count], _benchFlip);
			}
		}
		DockPanel pick = new DockPanel { Margin = new Thickness(0, 6, 0, 0) };
		Button prev = BBtn("\uE76B", () => Step(-1), "Previous gun", "Icon"), next = BBtn("\uE76C", () => Step(1), "Next gun", "Icon");
		DockPanel.SetDock(next, Dock.Right);
		pick.Children.Add(prev);
		pick.Children.Add(next);
		pick.Children.Add(gun);
		BenchPlaces.Own? Own() => _benchGun != null ? _bench?.OwnOf(_benchGun) : null;
		StackPanel one = new StackPanel(), all = new StackPanel();
		one.Children.Add(BenchNums("Move", () => Own()?.Move[_benchFlip] ?? default, v => BenchGun((_, o) => o.Move[_benchFlip] = v), "Metres: along the bench, up, towards the player. Only this gun, only this side."));
		one.Children.Add(BenchNums("Turn", () => Own()?.Turn[_benchFlip] ?? default, v => BenchGun((_, o) => o.Turn[_benchFlip] = v), "Degrees: tips it towards the player, spins it on the table, tips it sideways."));
		one.Children.Add(BEven(BBtn("Copy to its other side", () => BenchGun((_, o) => (o.Move[_benchFlip ^ 1], o.Turn[_benchFlip ^ 1]) = (o.Move[_benchFlip], o.Turn[_benchFlip])), "Move and turn."),
			BBtn("Copy to other menu", BenchGunToOther, "This gun's place, turn and camera.")));
		one.Children.Add(BEven(BBtn("Reset this gun", () => BenchGun((p, _) => p.Guns.Remove(_benchGun!.Id)), "Back to what every gun has: place, turn and camera.")));
		_benchRefresh.Add(() => (one.Visibility, all.Visibility) = (_benchAllGuns ? Visibility.Collapsed : Visibility.Visible, _benchAllGuns ? Visibility.Visible : Visibility.Collapsed));
		all.Children.Add(BenchNums("Spot of a pistol", () => _bench?.Spot ?? default, v => BenchEdit(p => p.Spot = v), "On the table: along it, height, towards the player."));
		all.Children.Add(BenchNums("Longest gun, shift", () => _bench?.Long ?? default, v => BenchEdit(p => p.Long = v), "A long gun lies this much further."));
		return BCard("Gun", pick, card, BEven(flip), BenchWho("bench-who-gun"), one, all);
	}

	/// <summary>This gun | All guns.</summary>
	private Border BenchWho(string group)
	{
		UniformGrid two = new UniformGrid { Rows = 1 };
		foreach (var (text, all) in new[] { ("This gun only", false), ("All guns", true) })
		{
			RadioButton b = new RadioButton { Style = SdkViewerStyle.Get("Seg"), GroupName = group, Content = text, Focusable = false };
			b.Click += (_, _) =>
			{
				_benchAllGuns = all;
				RefreshBenchPanel();
			};
			_benchRefresh.Add(() => b.IsChecked = _benchAllGuns == all);
			two.Children.Add(b);
		}
		return new Border { Background = BRes("Field"), BorderBrush = BRes("Edge"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(5), Height = 32, Margin = new Thickness(0, 10, 0, 2), Child = two };
	}

	private Border BenchCameraCard()
	{
		BenchPlaces.View View() => _bench != null && _benchGun != null ? _bench.ViewOf(_benchGun) : new BenchPlaces.View();
		StackPanel one = new StackPanel(), all = new StackPanel();
		one.Children.Add(BEven(BBtn("Use my view", BenchMyView, "Fly to a view you like, then press this: the player sees this gun like that."), BBtn("Reset its camera", () => BenchGun((_, o) => o.Cam = null), "Back to the camera every gun has.")));
		one.Children.Add(BLine("Looks down", "degrees", BenchBox(() => View().Pitch, v => BenchGunView(c => c.Pitch = Math.Clamp(v, -89f, 89f)), "0.0")));
		one.Children.Add(BLine("From the side", "degrees: 0 = from the front", BenchBox(() => View().Yaw, v => BenchGunView(c => c.Yaw = BenchWrap(v)), "0.0")));
		one.Children.Add(BLine("Distance", "metres", BenchBox(() => View().Dist, v => BenchGunView(c => c.Dist = Math.Clamp(v, 0.15f, 10f)))));
		one.Children.Add(BLine("View across", "degrees", BenchBox(() => View().Fov, v => BenchGunView(c => c.Fov = Math.Clamp(v, 6f, 119f)), "0.0")));
		one.Children.Add(BLine("Gun to the right", "So the list on the left does not cover it.", BenchBox(() => View().Side, v => BenchGunView(c => c.Side = v))));
		one.Children.Add(BenchNums("Looks at, move", () => View().At, v => BenchGunView(c => c.At = v), "Metres: along the bench, up, towards the player."));
		_benchRefresh.Add(() => (one.Visibility, all.Visibility) = (_benchAllGuns ? Visibility.Collapsed : Visibility.Visible, _benchAllGuns ? Visibility.Visible : Visibility.Collapsed));
		CheckBox pic = new CheckBox { Content = "Show the player's picture (P)", Focusable = false, Margin = new Thickness(0, 6, 0, 0) };
		pic.Click += (_, _) => SetBenchPicture(pic.IsChecked == true);
		_benchRefresh.Add(() => pic.IsChecked = _benchPicture);
		CheckBox ui = new CheckBox { Content = "With the page over it", IsChecked = true, Focusable = false, Margin = new Thickness(0, 6, 0, 0) };
		ui.Click += (_, _) =>
		{
			_benchUi = ui.IsChecked == true;
			_overlay?.Surface.Invalidate();
		};
		Slider zoom = new Slider { Minimum = 0, Maximum = 1, Value = _benchZoom };
		zoom.ValueChanged += (_, _) => _benchZoom = (float)zoom.Value;
		all.Children.Add(BLine("Looks down", "degrees", BenchBox(() => _bench?.Pitch ?? 0f, v => BenchEdit(p => p.Pitch = Math.Clamp(v, 1f, 89f)), "0.0")));
		all.Children.Add(BLine("View across", "degrees", BenchBox(() => _bench?.Fov ?? 0f, v => BenchEdit(p => p.Fov = Math.Clamp(v, 6f, 119f)), "0.0")));
		all.Children.Add(BLine("Nearest, farthest", "metres from the gun: zoomed in, the longest gun", BenchBox(() => _bench?.Near ?? 0f, v => BenchEdit(p => p.Near = Math.Clamp(v, 0.21f, p.Far - 0.01f))), BenchBox(() => _bench?.Far ?? 0f, v => BenchEdit(p => p.Far = MathF.Max(v, p.Near + 0.01f)))));
		all.Children.Add(BLine("Distance times", "", BenchBox(() => _bench?.Scale ?? 0f, v => BenchEdit(p => p.Scale = MathF.Max(v, 0.11f)))));
		all.Children.Add(BLine("Gun to the right", "So the list on the left does not cover it.", BenchBox(() => _bench?.Side ?? 0f, v => BenchEdit(p => p.Side = v))));
		return BCard("Player's camera", BEven(BBtn("Play the move in", () => BenchPlay(false), "The glide from the character camera to this gun.", "Main"), BBtn("And back", () => BenchPlay(true), "The glide back to the character camera.")), pic, ui, BLine("Zoom", "", zoom), BenchWho("bench-who-cam"), one, all);
	}

	private Border BenchLampCard()
	{
		CheckBox on = new CheckBox { Content = "Lamps on (off: only the scene's own light)", IsChecked = _benchLampsOn, Focusable = false, Margin = new Thickness(0, 6, 0, 0) };
		on.Click += (_, _) => _benchLampsOn = on.IsChecked == true;
		List<UIElement> all = new List<UIElement> { on };
		for (int k = 0; k < 3; k++)
		{
			int i = k;
			Button swatch = new Button { Style = SdkViewerStyle.Get("Btn"), Width = 30, Height = 26, Padding = new Thickness(0), ToolTip = "Colour", Focusable = false };
			swatch.Click += (_, _) => BenchColor(i, swatch);
			CheckBox sh = new CheckBox { Content = "Shadow", Focusable = false, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 0, 0) };
			sh.Click += (_, _) => BenchEdit(p => p.Lamps[i].Shadow = sh.IsChecked == true);
			Slider str = new Slider { Minimum = 0, Maximum = 4 };
			str.ValueChanged += (_, _) =>
			{
				if (!_benchBusyUi && _bench != null)
				{
					_bench.Lamps[i].Intensity = (float)Math.Round(str.Value, 3);
					RefreshBenchPanel();
				}
			};
			str.PreviewMouseLeftButtonDown += (_, _) => BenchRemember();
			_benchRefresh.Add(() =>
			{
				if (_bench == null)
				{
					return;
				}
				Vector3 c = _bench.Lamps[i].Color / MathF.Max(1f, MathF.Max(_bench.Lamps[i].Color.X, MathF.Max(_bench.Lamps[i].Color.Y, _bench.Lamps[i].Color.Z)));
				swatch.Background = new SolidColorBrush(Color.FromRgb((byte)(Math.Clamp(c.X, 0f, 1f) * 255f), (byte)(Math.Clamp(c.Y, 0f, 1f) * 255f), (byte)(Math.Clamp(c.Z, 0f, 1f) * 255f)));
				sh.IsChecked = _bench.Lamps[i].Shadow;
				str.Maximum = Math.Max(4f, _bench.Lamps[i].Intensity);
				str.Value = _bench.Lamps[i].Intensity;
			});
			DockPanel head = new DockPanel { Margin = new Thickness(0, 14, 0, 0) };
			DockPanel.SetDock(sh, Dock.Right);
			head.Children.Add(sh);
			foreach (Button b in new[] { BBtn("Where it stands", () => _document.Select(_benchMark.GetValueOrDefault($"{BenchPrefix}-lamp-{i + 1}")), "Selects the lamp: W moves it."), BBtn("What it lights", () => _document.Select(_benchMark.GetValueOrDefault($"{BenchPrefix}-lamp-{i + 1}-aim")), "Selects the point it shines at: W moves it.") }.Reverse())
			{
				b.Height = 26;
				b.Padding = new Thickness(9, 0, 9, 0);
				b.Margin = new Thickness(6, 0, 0, 0);
				DockPanel.SetDock(b, Dock.Right);
				head.Children.Insert(1, b);
			}
			StackPanel nm = new StackPanel { Orientation = Orientation.Horizontal };
			nm.Children.Add(swatch);
			TextBlock t = BText($"{i + 1}", false, 13);
			t.Margin = new Thickness(8, 0, 0, 0);
			nm.Children.Add(t);
			head.Children.Add(nm);
			all.Add(head);
			TextBox num = BenchBox(() => _bench?.Lamps[i].Intensity ?? 0f, v => BenchEdit(p => p.Lamps[i].Intensity = MathF.Max(0f, v)), "0.000");
			Grid sl = new Grid { Margin = new Thickness(0, 6, 0, 0) };
			sl.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(112) });
			sl.ColumnDefinitions.Add(new ColumnDefinition());
			sl.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(72) });
			num.Width = double.NaN;
			num.Margin = new Thickness(8, 0, 0, 0);
			Grid.SetColumn(str, 1);
			Grid.SetColumn(num, 2);
			sl.Children.Add(BText("Strength", true));
			sl.Children.Add(str);
			sl.Children.Add(num);
			all.Add(sl);
			all.Add(BLine("Width", "degrees", BenchBox(() => _bench?.Lamps[i].Cone ?? 0f, v => BenchEdit(p => p.Lamps[i].Cone = Math.Clamp(v, 5f, 160f)), "0.0")));
		}
		Button Times(string t, float k) => BBtn(t, () => BenchEdit(p =>
		{
			for (int i = 0; i < 3; i++)
			{
				p.Lamps[i].Intensity = MathF.Round(p.Lamps[i].Intensity * k, 3);
			}
		}), "Changes the strength of all three lamps together. A pale table or a place in the sun needs weaker lamps.");
		all.Add(BEven(Times("All lamps darker", 0.8f), Times("All lamps brighter", 1.25f)));
		UIElement far = BenchNums("Long guns, move", () => _bench?.Move ?? default, v => BenchEdit(p => p.Move = v), "The lamps move this far for the longest gun.");
		((FrameworkElement)far).Margin = new Thickness(0, 16, 0, 0);
		all.Add(far);
		all.Add(BLine("Long guns, times", "The lamps are this much stronger for the longest gun.", BenchBox(() => _bench?.Gain ?? 0f, v => BenchEdit(p => p.Gain = MathF.Max(0f, v)))));
		return BCard("Lamps", all.ToArray());
	}

	private void BenchShow(BenchPlaces.Gun? g, int flip)
	{
		_benchGun = g;
		_benchFlip = flip;
		_benchAtChars = false;
		BenchPlaceMarkers(null);
		RefreshBenchPanel();
	}

	private void BenchBack()
	{
		if (_benchSaved != null && _benchDoc != null && _bench != null)
		{
			BenchRemember();
			BenchSet(_benchSaved.Copy());
		}
	}

	private void BenchLines()
	{
		if (_benchDoc != null)
		{
			ShowStageText("t2r-bench-places.txt (next to the exe of a test build; read again every 2 seconds)", string.Join(Environment.NewLine, _benchDoc.Scenes.Values.SelectMany(BenchPlaces.Lines)));
		}
	}

	private void RefreshBenchPanel()
	{
		if (_benchWin == null || _benchBusyUi)
		{
			return;
		}
		_benchBusyUi = true;
		try
		{
			if (_benchState != null)
			{
				bool ch = _bench != null && _benchSaved != null && !_bench.Same(_benchSaved);
				_benchState.Text = _bench == null ? "Open a menu scene: the workbench then stands in it." : ch ? "Changed, not saved" : "Saved";
				_benchState.Foreground = ch ? StageWarn : BRes("Dim");
			}
			foreach (Action a in _benchRefresh)
			{
				a();
			}
		}
		finally
		{
			_benchBusyUi = false;
		}
	}

	private void BenchOpen(string key)
	{
		if (_sceneKey != key)
		{
			string pak = Path.Combine(MapsEditRoot, key, key + ".pak");
			if (!File.Exists(pak))
			{
				NoticeKit("Not on this computer: " + pak);
				return;
			}
			OpenSceneFile(pak);
		}
		if (_sceneKey == key && _bench == null)
		{
			BenchEnterScene();
		}
	}

	private TextBox BenchBox(Func<float> get, Action<float> set, string fmt = "0.00") => NumBox(get, v =>
	{
		if (_bench != null && !_benchBusyUi)
		{
			set(v);
		}
	}, _benchRefresh, fmt);

	private UIElement BenchNums(string t, Func<Vector3> get, Action<Vector3> set, string tip = "")
	{
		return BLine(t, tip, BenchBox(() => get().X, v => set(get() with { X = v }), "0.000"), BenchBox(() => get().Y, v => set(get() with { Y = v }), "0.000"), BenchBox(() => get().Z, v => set(get() with { Z = v }), "0.000"));
	}

	private void BenchColor(int i, Button at)
	{
		if (_bench == null)
		{
			return;
		}
		BenchRemember();
		StackPanel p = new StackPanel { Margin = new Thickness(12, 6, 12, 12), Width = 280, Resources = SdkViewerStyle.Resources };
		for (int k = 0; k < 3; k++)
		{
			int c = k;
			Vector3 v0 = _bench.Lamps[i].Color;
			Slider s = new Slider { Minimum = 0, Maximum = Math.Max(1f, Math.Max(v0.X, Math.Max(v0.Y, v0.Z))), Value = c == 0 ? v0.X : c == 1 ? v0.Y : v0.Z };
			s.ValueChanged += (_, _) =>
			{
				if (_bench == null)
				{
					return;
				}
				Vector3 v = _bench.Lamps[i].Color;
				float q = (float)Math.Round(s.Value, 3);
				_bench.Lamps[i].Color = c == 0 ? v with { X = q } : c == 1 ? v with { Y = q } : v with { Z = q };
				RefreshBenchPanel();
			};
			p.Children.Add(BLine(c == 0 ? "Red" : c == 1 ? "Green" : "Blue", "", s));
		}
		Popup pop = new Popup { PlacementTarget = at, StaysOpen = false, Child = new Border { Background = BRes("Side"), BorderBrush = BRes("Edge"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(6), Child = p }, AllowsTransparency = true };
		pop.IsOpen = true;
	}

	private void BenchShowFindings(List<BenchCheck.Finding> f, string head)
	{
		_benchFound = f;
		if (_benchWarn == null)
		{
			return;
		}
		_benchWarn.Children.Clear();
		if (head.Length > 0)
		{
			_benchWarn.Children.Add(new TextBlock { Text = head, Foreground = HierarchyPanel.SecondaryBrush, TextWrapping = TextWrapping.Wrap });
		}
		if (f.Count == 0 && !head.EndsWith("...", StringComparison.Ordinal))
		{
			_benchWarn.Children.Add(new TextBlock { Text = "Nothing wrong.", Foreground = Brushes.LightGreen });
		}
		foreach (BenchCheck.Finding x in f)
		{
			_benchWarn.Children.Add(new TextBlock { Text = x.Text, Foreground = x.Bad ? StageWarn : BRes("Dim"), FontSize = 12.5, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 3, 0, 3) });
		}
	}

	// ------------------------------------------------------------------ choose a model

	private static readonly Regex BenchOther = new Regex("table|desk|counter|bench|cart|crate|cabinet|dresser|nightstand|workshop|stall", RegexOptions.IgnoreCase);
	private static readonly Regex BenchNot = new Regex("turntable|vegetable|portable|door|drawer|cartridge|carton|cartel|lamp|clock|skel|-fx|glass-|card$|chart|destructable", RegexOptions.IgnoreCase);

	/// <summary>The models to choose from: every workbench of the game first, then any other thing that can be spawned (search).</summary>
	private readonly Dictionary<string, List<Image>> _benchPhotoWait = new Dictionary<string, List<Image>>(StringComparer.OrdinalIgnoreCase);
	private bool _benchPhotoBusy;

	private static string BenchPhotoFile(string art) => Path.Combine(BenchFolder, "pics", art + ".png");

	/// <summary>The picture of a bench model: one with the game's own surfaces for the benches of the list, the plain preview for everything else and until it is there.</summary>
	private void BenchModelPic(Image im, BenchPlaces.Model? m)
	{
		im.Tag = m?.Art;
		im.Source = null;
		if (m == null)
		{
			return;
		}
		if (_benchModels.Contains(m))
		{
			string f = BenchPhotoFile(m.Art);
			if (ModelPhotos.Fresh(m.Art, f) && BenchPic(f) is ImageSource photo)
			{
				im.Source = photo;
				return;
			}
			if (!_benchPhotoWait.TryGetValue(m.Art, out List<Image>? l))
			{
				_benchPhotoWait[m.Art] = l = new List<Image>();
			}
			l.Add(im);
			Dispatcher.BeginInvoke(BenchPhotos, DispatcherPriority.Background);
		}
		ImageSource? s0 = AssetPreview.Request(m.Art, s =>
		{
			if ((string?)im.Tag == m.Art && im.Source == null)
			{
				im.Source = s;
			}
		});
		im.Source ??= s0;
	}

	/// <summary>Takes the missing pictures of the benches, once, in the background.</summary>
	private async void BenchPhotos()
	{
		if (_benchPhotoBusy || _benchPhotoWait.Count == 0)
		{
			return;
		}
		_benchPhotoBusy = true;
		string game = _settings.GameDirectoryMain;
		List<string> arts = _benchModels.Where(m => !ModelPhotos.Fresh(m.Art, BenchPhotoFile(m.Art))).Select(m => m.Art).ToList();
		Log.Info($"placer: taking {arts.Count} picture(s) of benches");
		List<ModelPhotos.Shot> shots = await Task.Run(() =>
		{
			List<ModelPhotos.Shot> r = new List<ModelPhotos.Shot>();
			foreach (string a in arts)
			{
				try
				{
					List<MeshData> l = LevelPrefabs.IsArt(a) ? LevelPrefabs.LoadMeshes(LevelPrefabs.NameOf(a)) : ViewportHost.LoadArtMeshes(a, game);
					BenchCheck.Mesh mesh = BenchCheck.Mesh.From(l);
					if (mesh.I.Length > 0)
					{
						r.Add(new ModelPhotos.Shot { Art = a, File = BenchPhotoFile(a), Turn = BenchPlaces.Measure(mesh).Turn, Min = mesh.I.Aggregate(new Vector3(float.MaxValue), (v, i) => Vector3.Min(v, mesh.V[i])), Max = mesh.I.Aggregate(new Vector3(float.MinValue), (v, i) => Vector3.Max(v, mesh.V[i])) });
					}
				}
				catch (Exception ex)
				{
					Log.Warn($"placer: picture of {a}: {ex.Message}");
				}
			}
			return r;
		});
		await ModelPhotos.Take(shots, game, f => Dispatcher.BeginInvoke(() =>
		{
			string art = Path.GetFileNameWithoutExtension(f);
			_benchPics.Remove(f);
			if (_benchPhotoWait.Remove(art, out List<Image>? l))
			{
				foreach (Image im in l.Where(im => string.Equals((string?)im.Tag, art, StringComparison.OrdinalIgnoreCase)))
				{
					im.Source = BenchPic(f);
				}
			}
		}));
		Log.Info("placer: pictures of benches done");
		_benchPhotoWait.Clear();
		_benchPhotoBusy = false;
	}

	private void BenchPick()
	{
		if (_bench == null)
		{
			return;
		}
		if (_benchPickWin != null)
		{
			_benchPickWin.Activate();
			return;
		}
		Window w = new Window { Owner = _benchWin ?? this, Title = "Choose a workbench", Width = 980, Height = 800, UseLayoutRounding = true, WindowStartupLocation = WindowStartupLocation.CenterOwner, ShowInTaskbar = false };
		WindowStyling.Apply(w);
		TextBox find = new TextBox { Style = SdkViewerStyle.Get("Search"), Tag = "Search all models of the game", Width = 300 };
		CheckBox more = new CheckBox { Content = "Also tables, desks, counters, carts and crates", VerticalAlignment = VerticalAlignment.Center, Focusable = false, Margin = new Thickness(16, 0, 16, 0) };
		WrapPanel grid = new WrapPanel { Margin = new Thickness(10, 0, 4, 10) };
		TextBlock count = BText("", true);
		HashSet<string> listed = new HashSet<string>(_benchModels.Select(m => m.Art).Concat(_benchModels.Select(m => m.Actor)), StringComparer.OrdinalIgnoreCase);
		List<string> arts = LookDictionaries.GetAllKnownArtGroups().Where(a => !listed.Contains(a)).OrderBy(a => a, StringComparer.Ordinal).ToList();
		List<string> tables = arts.Where(a => BenchOther.IsMatch(a) && !BenchNot.IsMatch(a)).ToList();
		void Fill()
		{
			AssetPreview.CancelPending();
			grid.Children.Clear();
			string q = find.Text.Trim();
			IEnumerable<string> extra = q.Length > 1 ? arts.Where(a => a.Contains(q, StringComparison.OrdinalIgnoreCase)) : more.IsChecked == true ? tables : Enumerable.Empty<string>();
			List<BenchPlaces.Model> l = _benchModels.Where(m => q.Length == 0 || (m.Label + " " + m.Actor + " " + m.Where).Contains(q, StringComparison.OrdinalIgnoreCase)).Concat(extra.Select(a => new BenchPlaces.Model { Actor = a, Art = a, Label = a })).ToList();
			count.Text = l.Count > 400 ? $"{l.Count} models (the first 400 shown: search)" : $"{l.Count} models";
			foreach (BenchPlaces.Model m in l.Take(400).Reverse())
			{
				Image im = new Image { Width = 196, Height = 150, Stretch = Stretch.Uniform };
				BenchModelPic(im, m);   // (newest first: asked in reverse, so the top ones come first)
				StackPanel sp = new StackPanel { Width = 200, MinHeight = 204 };
				sp.Children.Add(im);
				sp.Children.Add(new TextBlock { Text = m.Label, TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center, Foreground = BRes("Text"), FontSize = 13, Margin = new Thickness(0, 6, 0, 0) });
				if (m.Where.Length > 0)
				{
					sp.Children.Add(new TextBlock { Text = m.Where, TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center, FontSize = 11.5, Foreground = BRes("Dim") });
				}
				Button b = new Button { Content = sp, Style = SdkViewerStyle.Get("Card"), Margin = new Thickness(4), ToolTip = m.Level.Length > 0 ? m.Level : m.Actor, Focusable = false };
				b.Click += (_, _) => BenchUse(m);
				grid.Children.Insert(0, b);
			}
		}
		find.TextChanged += (_, _) => Fill();
		more.Click += (_, _) => Fill();
		StackPanel top = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(14, 14, 14, 10) };
		top.Children.Add(find);
		top.Children.Add(more);
		top.Children.Add(count);
		DockPanel dp = new DockPanel { Resources = SdkViewerStyle.Resources, Background = BRes("Side") };
		System.Windows.Documents.TextElement.SetForeground(dp, BRes("Text"));
		DockPanel.SetDock(top, Dock.Top);
		dp.Children.Add(top);
		dp.Children.Add(new ScrollViewer { Content = grid, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
		w.Content = dp;
		Fill();
		BenchQuietWindow(w);
		w.Closed += (_, _) => _benchPickWin = null;
		_benchPickWin = w;
		w.Show();
	}

	// ------------------------------------------------------------------ drawing over the scene

	private ImageSource? BenchPic(string file)
	{
		if (file.Length == 0)
		{
			return null;
		}
		if (!_benchPics.TryGetValue(file, out ImageSource? s))
		{
			s = null;
			try
			{
				string full = Path.IsPathRooted(file) ? file : Path.Combine(BenchFolder, file);
				if (File.Exists(full))
				{
					BitmapImage b = new BitmapImage();
					b.BeginInit();
					b.CacheOption = BitmapCacheOption.OnLoad;
					b.UriSource = new Uri(full);
					b.EndInit();
					b.Freeze();
					s = b;
				}
			}
			catch
			{
			}
			_benchPics[file] = s;
		}
		return s;
	}

	private static readonly Brush BenchSlot = Freeze(new SolidColorBrush(Color.FromArgb(0xC8, 0, 0, 0)));
	private static readonly Pen BenchSafe = new Pen(Freeze(new SolidColorBrush(Color.FromArgb(0x90, 0x40, 0xD0, 0xFF))), 1) { DashStyle = DashStyles.Dash };
	private static readonly Pen BenchGood = new Pen(Brushes.LightGreen, 1.5), BenchBad = new Pen(Brushes.Orange, 1.5);

	private static Brush BenchFade(byte a, byte b, bool down, double from = 0)
	{
		LinearGradientBrush g = new LinearGradientBrush(Color.FromArgb(a, 0, 0, 0), Color.FromArgb(b, 0, 0, 0), down ? new Point(0, from) : new Point(from, 0), down ? new Point(0, 1) : new Point(1, 0));
		g.Freeze();
		return g;
	}

	private static readonly Brush BenchLeft = BenchFade(235, 0, false, 0.45), BenchRight = BenchFade(0, 150, false), BenchTop = BenchFade(170, 0, true), BenchLow = BenchFade(0, 200, true);

	private void DrawBench(DrawingContext dc, double w, double h)
	{
		if (_bench == null || _overlay == null || _viewport == null)
		{
			return;
		}
		if (!_benchPicture || _benchGun == null)
		{
			DrawBenchLabels(dc);
			return;
		}
		var surf = _overlay.Surface;
		(Vector3 _, Vector3 _, float fov) = _bench.Camera(_benchGun, 0f);
		var fr = MenuStage.Frame169(w, h, MenuStage.GameVerticalFov(fov, false));
		if (fr.Y > 0.5)
		{
			dc.DrawRectangle(StageBar, null, new Rect(0, 0, w, fr.Y));
			dc.DrawRectangle(StageBar, null, new Rect(0, fr.Y + fr.H, w, Math.Max(0, h - fr.Y - fr.H)));
		}
		if (fr.X > 0.5)
		{
			dc.DrawRectangle(StageBar, null, new Rect(0, 0, fr.X, h));
			dc.DrawRectangle(StageBar, null, new Rect(fr.X + fr.W, 0, Math.Max(0, w - fr.X - fr.W), h));
		}
		double k = fr.W / BenchCheck.PageW;
		Rect R(double x, double y, double rw, double rh) => new Rect(fr.X + x * k, fr.Y + y * k, rw * k, rh * k);
		void T(string t, double x, double cy, double size, Brush b)
		{
			FormattedText ft = surf.Txt(t, Math.Max(5, size * k), b);
			dc.DrawText(ft, new Point(fr.X + x * k, fr.Y + cy * k - ft.Height / 2));
		}
		dc.PushClip(new RectangleGeometry(new Rect(fr.X, fr.Y, fr.W, fr.H)));
		float at01 = BenchAt();   // 0 = the characters' page, 1 = the weapon page; they fade into each other on the way
		if (_benchUi && at01 < 0.5f && StageImage() is ImageSource page)
		{
			dc.PushOpacity(Math.Clamp(_settings.StageOverlayOpacity, 0f, 1f) * (1f - 2f * at01));
			dc.DrawImage(page, new Rect(fr.X, fr.Y, fr.W, fr.H));
			dc.Pop();
		}
		if (_benchUi && at01 > 0.5f)
		{
			dc.PushOpacity(2f * at01 - 1f);
			dc.DrawRectangle(BenchLeft, null, R(0, 0, 1800, 2160));   // the page's soft black
			dc.DrawRectangle(BenchRight, null, R(2950, 0, 890, 2160));
			dc.DrawRectangle(BenchTop, null, R(0, 0, 3840, 410));
			dc.DrawRectangle(BenchLow, null, R(0, 1700, 3840, 460));
			T("CUSTOMIZE", 146, 166, 66, StageDim);
			dc.DrawRectangle(StageDim, null, R(678, 130, 3, 72));
			T(_benchGun.WeaponName, 744, 166, 66, StageText);
			T("TAB", 2820, 166, 46, StageDim);
			T("CHARACTER", 2976, 166, 46, StageDim);
			T("WEAPONS", 3400, 166, 46, StageText);
			dc.DrawRectangle(StageText, null, R(3400, 214, 300, 4));
			List<string> guns = _benchGuns.Select(g => g.Weapon).Distinct().ToList();
			int at = guns.IndexOf(_benchGun.Weapon), off = Math.Clamp(at - 2, 0, Math.Max(0, guns.Count - 5));
			T("<", 378, 361, 56, StageText);
			for (int i = 0; i < 5 && off + i < guns.Count; i++)
			{
				if (BenchPic(_benchGuns.First(g => g.Weapon == guns[off + i]).Card) is ImageSource im)
				{
					Rect c = R(420 + i * 174, 311, 150, 100);
					double s = Math.Min(c.Width / im.Width, c.Height / im.Height);
					dc.PushOpacity(off + i == at ? 1 : 0.33);
					dc.DrawImage(im, new Rect(c.X + (c.Width - im.Width * s) / 2, c.Y + (c.Height - im.Height * s) / 2, im.Width * s, im.Height * s));
					dc.Pop();
				}
			}
			T(">", 1290, 361, 56, StageText);
			T(_benchGun.Label, 191, 497, 56, StageText);
			dc.DrawRectangle(StageDim, null, R(700, 496, 610, 2));
			List<BenchPlaces.Gun> models = _benchGuns.Where(g => g.Weapon == _benchGun.Weapon).ToList();
			for (int i = 0; i < models.Count; i++)
			{
				Rect c = R(205 + i % 3 * 332, 615 + i / 3 * 307, 300, 275);
				dc.DrawRectangle(BenchSlot, null, c);
				if (BenchPic(models[i].Card) is ImageSource im)
				{
					double s = Math.Min(c.Width / im.Width, c.Height / im.Height);
					dc.DrawImage(im, new Rect(c.X + (c.Width - im.Width * s) / 2, c.Y + (c.Height - im.Height * s) / 2, im.Width * s, im.Height * s));
				}
				T(models[i].Label, 205 + i % 3 * 332 + 22, 615 + i / 3 * 307 + 245, 24, models[i] == _benchGun ? StageText : StageDim);
				if (models[i] == _benchGun)
				{
					dc.DrawRectangle(StageText, null, new Rect(c.X, c.Y - 1, c.Width, 2));
					dc.DrawRectangle(StageText, null, new Rect(c.X, c.Bottom - 1, c.Width, 2));
				}
			}
			T("FLIP WEAPON      ZOOM IN      EQUIP      BACK", 2560, 2002, 46, StageText);
			dc.Pop();
		}
		dc.DrawLine(BenchSafe, R(BenchCheck.ListRight, 0, 0, 0).TopLeft, R(BenchCheck.ListRight, 2160, 0, 0).TopLeft);
		if (_benchBox.X1 > _benchBox.X0 && _benchZoom < 0.01f)
		{
			bool ok = _benchBox.X0 >= BenchCheck.ListRight - 8f && _benchBox.X1 <= BenchCheck.PageW && _benchBox.Y0 >= 0f && _benchBox.Y1 <= BenchCheck.PageH;
			dc.DrawRectangle(null, ok ? BenchGood : BenchBad, R(_benchBox.X0, _benchBox.Y0, _benchBox.X1 - _benchBox.X0, _benchBox.Y1 - _benchBox.Y0));
		}
		double y = fr.Y + fr.H - 8;
		foreach (BenchCheck.Finding f in _benchFound.Where(f => f.Bad).Take(6).Reverse())
		{
			FormattedText ft = surf.Txt("!  " + f.Text, 11, StageWarn);
			y -= ft.Height + 4;
			Rect r = new Rect(fr.X + fr.W * 0.36, y, ft.Width + 10, ft.Height + 3);
			dc.DrawRoundedRectangle(StageBack, null, r, 3, 3);
			dc.DrawText(ft, new Point(r.X + 5, r.Y + 1));
		}
		dc.Pop();
	}

	private void DrawBenchLabels(DrawingContext dc)
	{
		var surf = _overlay!.Surface;
		foreach ((string name, Spawner s) in _benchMark)
		{
			string t = name == BenchPrefix ? "WORKBENCH" : name.EndsWith("-gun", StringComparison.Ordinal) ? _benchGun?.Label ?? "GUN" : name.EndsWith("-camera", StringComparison.Ordinal) ? "CAMERA" : name.EndsWith("-aim", StringComparison.Ordinal) ? "lamp " + name[BenchPrefix.Length + 6] + " lights this" : "LAMP " + name[BenchPrefix.Length + 6];
			if (!_viewport!.IsSpawnerHidden(s) && _viewport.WorldToView(s.Position + new Vector3(0f, 0.06f, 0f), out Point p))
			{
				FormattedText ft = surf.Txt(t, 10, t.StartsWith("lamp", StringComparison.Ordinal) ? StageDim : StageText);
				Rect r = new Rect(p.X - ft.Width / 2 - 4, p.Y - ft.Height - 4, ft.Width + 8, ft.Height + 2);
				dc.DrawRoundedRectangle(StageBack, null, r, 3, 3);
				dc.DrawText(ft, new Point(r.X + 4, r.Y + 1));
			}
		}
	}
}
