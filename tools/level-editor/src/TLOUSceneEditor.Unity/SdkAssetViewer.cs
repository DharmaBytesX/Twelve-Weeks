using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using Newtonsoft.Json.Linq;
using TLOUSceneEditor.Core;
using Path = System.IO.Path;

namespace TLOUSceneEditor.Unity;

/// <summary>
/// SDK phase 1 (re/sdk-plan/PLAN.md): read-only Asset Viewer. Window &gt; Asset Viewer.
/// Weapons    - every weapon-art def of the game (resources/sdk-weapons.json from tools/local/SceneEditor/sdk/sdk_info.py), textured CPU view,
/// LOD 0/1/2, per-submesh toggles with albedo thumbnails, link to the weapon's sound bank.
/// Characters - the CUSTOMIZE stage looks (StagePoses bake) CPU-skinned with any baked clip: play / pause / scrub / speed, per-part toggles;
/// the composer: faction, sex and any CUSTOMIZE row per category, baked on demand (SdkCompose, sdk_compose.py), same clips.
/// Sounds     - every bank of banks.txt, decoded with vgmstream (SdkSounds), play / stop per wave.
/// Nothing here writes game, build or map data. All drawing is on the CPU (SdkView), so it never competes with the scene for VRAM.
/// </summary>
public sealed class SdkAssetViewer : Window
{
	public sealed class WeaponRow
	{
		public string Id = "", Name = "", Art = "", Icon = "", Audio = "", Bank = "";
		public bool ArtFound, Mp;

		public string Title => Name.Length > 0 ? Name : Nice(Id);
		public string Sub => Name.Length > 0 ? Id : "";
		public string Side => ArtFound ? "" : "no model";
		public string Tip => $"{Id}\nmodel {Art}\nicon {Icon}\nsound set {Audio}";

		public override string ToString() => Title;
	}

	/// <summary>A row of a list: title, small second line, text at the right end, tool tip.</summary>
	public sealed class Row
	{
		public string Title { get; set; } = "";
		public string Sub { get; set; } = "";
		public string Side { get; set; } = "";
		public string Tip { get; set; } = "";
		public object? Data;

		public override string ToString() => Title;
	}

	/// <summary>Words of a name ("rifle-vepr" = "Rifle vepr").</summary>
	public static string Nice(string n)
	{
		n = n.Replace('-', ' ').Replace('_', ' ').Trim();
		return n.Length > 0 ? char.ToUpperInvariant(n[0]) + n.Substring(1) : n;
	}

	private static readonly HashSet<string> ClipDrop = new HashSet<string> { "cap", "npc", "m", "f", "nw", "mm", "pap", "loop", "fw", "lead", "gen", "gn" };
	private static readonly Dictionary<string, string> ClipWord = new Dictionary<string, string>
	{
		["p"] = "pistol", ["lg"] = "rifle", ["1hblade"] = "knife", ["aggr"] = "alert", ["ambi"] = "calm", ["lt"] = "left", ["rt"] = "right"
	};

	/// <summary>A clip's name in words: the file name's technical parts go ("cap-npc-m-ambi-idle-lean-wall-loop" = "Calm idle lean wall").</summary>
	public static string NiceClip(string clip)
	{
		string n = string.Join(" ", clip.Split(new[] { '-', '_' }, StringSplitOptions.RemoveEmptyEntries).Where(w => !ClipDrop.Contains(w)).Select(w => ClipWord.TryGetValue(w, out string? x) ? x : w));
		return Nice(n.Length > 0 ? n : clip);
	}

	private readonly string _gameMain;
	private readonly string _posesDir;
	private readonly Func<string, List<MeshData>>? _loader;
	private readonly Grid _pages = new Grid();
	private readonly List<RadioButton> _tabs = new List<RadioButton>();
	private readonly MediaPlayer _player = new MediaPlayer();

	private static Brush Res(string k) => (Brush)SdkViewerStyle.Resources[k];
	private static Brush Dim => Res("Dim");

	public SdkAssetViewer(Window? owner, string gameMain, string posesDir, Func<string, List<MeshData>>? loader)
	{
		if (owner != null)
		{
			Owner = owner;
		}
		_gameMain = gameMain;
		_posesDir = posesDir;
		_loader = loader;
		Title = "Asset Viewer";
		Width = 1440;
		Height = 880;
		MinWidth = 900;
		MinHeight = 560;
		WindowStyling.Apply(this);
		Resources.MergedDictionaries.Add(SdkViewerStyle.Resources);
		Background = Res("Side");
		Foreground = Res("Text");
		FontSize = 13;
		ShowInTaskbar = true;
		UseLayoutRounding = true;
		_weaponView.AutoSize();
		_charView.AutoSize();
		StackPanel tabs = new StackPanel { Orientation = Orientation.Horizontal, Height = 44, Margin = new Thickness(8, 0, 0, 0) };
		foreach (var (icon, name, page) in new (string, string, UIElement)[] { ("\uE7FC", "Weapons", BuildWeapons()), ("\uE77B", "Characters", BuildCharacters()), ("\uE767", "Sounds", BuildSounds()) })
		{
			int at = _tabs.Count;
			StackPanel head = new StackPanel { Orientation = Orientation.Horizontal };
			RadioButton t = new RadioButton { Style = SdkViewerStyle.Get("Tab"), GroupName = "asset-viewer-tab", Content = head };
			head.Children.Add(new TextBlock { Text = icon, FontFamily = UnityLook.IconFont, FontSize = 14, Margin = new Thickness(0, 1, 8, 0), VerticalAlignment = VerticalAlignment.Center });
			head.Children.Add(new TextBlock { Text = name, VerticalAlignment = VerticalAlignment.Center });
			page.Visibility = Visibility.Collapsed;
			_pages.Children.Add(page);
			t.Checked += (_, _) => ShowPage(at);
			_tabs.Add(t);
			tabs.Children.Add(t);
		}
		DockPanel root = new DockPanel { Resources = SdkViewerStyle.Resources, Background = Res("Side") };
		TextElement.SetForeground(root, Res("Text"));
		TextElement.SetFontSize(root, 13);
		Border bar = new Border { Background = UnityLook.B(UnityLook.AppBar), Child = tabs };
		DockPanel.SetDock(bar, Dock.Top);
		root.Children.Add(bar);
		root.Children.Add(_pages);
		Content = root;
		_tabs[0].IsChecked = true;
		Loaded += (_, _) => ShowPage(_tabs.FindIndex(t => t.IsChecked == true));
		Closed += (_, _) =>
		{
			_player.Close();
			_weaponView.SetModel(null);
			_charView.SetModel(null);
		};
	}

	private void ShowPage(int at)
	{
		for (int i = 0; i < _pages.Children.Count; i++)
		{
			_pages.Children[i].Visibility = i == at ? Visibility.Visible : Visibility.Collapsed;
		}
		if (at == 0 && _weapon == null && _weaponList.Items.Count > 0 && IsLoaded)
		{
			_weaponList.SelectedIndex = 0;
		}
		if (at == 1 && !_charStarted && IsLoaded)
		{
			StartCharacter();
		}
	}

	// ------------------------------------------------------------------ helpers

	private static TextBlock Label(string text, Brush? fg = null, double size = 13) => new TextBlock { Text = text, Foreground = fg ?? Res("Text"), FontSize = size, TextWrapping = TextWrapping.Wrap };

	private static TextBlock Head(string text) => new TextBlock { Text = text, Foreground = Res("Text"), FontSize = 14, FontWeight = FontWeights.SemiBold };

	private static TextBlock Glyph(string icon) => new TextBlock { Text = icon, FontFamily = UnityLook.IconFont };

	private static Button Btn(string text, Action a, string tip = "", string style = "Btn")
	{
		Button b = new Button { Content = style == "Icon" ? Glyph(text) : text, Style = SdkViewerStyle.Get(style) };
		if (tip.Length > 0)
		{
			b.ToolTip = tip;
		}
		b.Click += (_, _) => a();
		return b;
	}

	/// <summary>Side column (a fixed width, can be dragged wider) + the rest.</summary>
	private static Grid Split(UIElement left, UIElement right, double leftWidth = 340)
	{
		Grid g = new Grid();
		g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(leftWidth), MinWidth = 260, MaxWidth = 620 });
		g.ColumnDefinitions.Add(new ColumnDefinition());
		GridSplitter gs = new GridSplitter { Width = 4, HorizontalAlignment = HorizontalAlignment.Right, Background = Brushes.Transparent, Focusable = false };
		Grid.SetColumn(right, 1);
		g.Children.Add(left);
		g.Children.Add(right);
		g.Children.Add(gs);
		return g;
	}

	private static DockPanel SearchList(TextBox search, string hint, ListBox list, params FrameworkElement[] extra)
	{
		DockPanel dp = new DockPanel { Margin = new Thickness(14, 14, 10, 8) };
		DockPanel.SetDock(search, Dock.Top);
		search.Tag = hint;
		search.Style = SdkViewerStyle.Get("Search");
		dp.Children.Add(search);
		foreach (FrameworkElement e in extra)
		{
			e.Margin = new Thickness(2, 10, 0, 0);
			DockPanel.SetDock(e, Dock.Top);
			dp.Children.Add(e);
		}
		list.Margin = new Thickness(-4, 10, 0, 0);
		list.ItemTemplate = (DataTemplate)SdkViewerStyle.Resources["Row"];
		dp.Children.Add(list);
		return dp;
	}

	/// <summary>Buttons in one frame, one of them lit.</summary>
	private static Border Segments(string group, IEnumerable<(string Text, string Tag)> items, Action<string> pick, Dictionary<string, RadioButton> into)
	{
		UniformGrid row = new UniformGrid { Rows = 1 };
		foreach (var (text, tag) in items)
		{
			RadioButton b = new RadioButton { Style = SdkViewerStyle.Get("Seg"), GroupName = group, Content = text };
			string t = tag;
			b.Checked += (_, _) => pick(t);
			into[tag] = b;
			row.Children.Add(b);
		}
		return new Border { Background = Res("Field"), BorderBrush = Res("Edge"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(5), Height = 32, Child = row };
	}

	/// <summary>The spinning ring + text over a picture while something loads.</summary>
	private sealed class Busy
	{
		public readonly Border Box;
		private readonly TextBlock _text = new TextBlock { Foreground = Brushes.White, FontSize = 14, Margin = new Thickness(0, 12, 0, 0), HorizontalAlignment = HorizontalAlignment.Center };
		private readonly TextBlock _sub = new TextBlock { Foreground = Res("Dim"), FontSize = 12, Margin = new Thickness(0, 3, 0, 0), HorizontalAlignment = HorizontalAlignment.Center };

		public Busy()
		{
			RotateTransform turn = new RotateTransform();
			Ellipse ring = new Ellipse { Width = 34, Height = 34, Stroke = Res("Accent"), StrokeThickness = 4, StrokeDashArray = new DoubleCollection { 16, 100 }, StrokeDashCap = PenLineCap.Round, RenderTransformOrigin = new Point(0.5, 0.5), RenderTransform = turn };
			StackPanel p = new StackPanel();
			p.Children.Add(ring);
			p.Children.Add(_text);
			p.Children.Add(_sub);
			Box = new Border { Background = new SolidColorBrush(Color.FromArgb(0xD8, 0x18, 0x19, 0x1A)), CornerRadius = new CornerRadius(10), Padding = new Thickness(28, 22, 28, 20), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Child = p, Visibility = Visibility.Collapsed, IsHitTestVisible = false };
			Box.IsVisibleChanged += (_, _) => turn.BeginAnimation(RotateTransform.AngleProperty, Box.IsVisible ? new DoubleAnimation(0, 360, TimeSpan.FromSeconds(0.9)) { RepeatBehavior = RepeatBehavior.Forever } : null);
		}

		public void Show(string text, string sub = "")
		{
			_text.Text = text;
			_sub.Text = sub;
			_sub.Visibility = sub.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
			Box.Visibility = Visibility.Visible;
		}

		public void Hide() => Box.Visibility = Visibility.Collapsed;
	}

	private static bool Match(string text, string query) => query.Split(' ', StringSplitOptions.RemoveEmptyEntries).All(t => text.Contains(t, StringComparison.OrdinalIgnoreCase));

	private static BitmapSource? Thumb(byte[]? rgba, int w, int h, int size = 40)
	{
		if (rgba == null || w <= 0 || h <= 0)
		{
			return null;
		}
		int s = size;
		byte[] px = new byte[s * s * 4];
		for (int y = 0; y < s; y++)
		{
			for (int x = 0; x < s; x++)
			{
				int sx = Math.Min(w - 1, x * w / s), sy = Math.Min(h - 1, y * h / s);
				int o = (sy * w + sx) * 4, d = (y * s + x) * 4;
				px[d] = rgba[o + 2];
				px[d + 1] = rgba[o + 1];
				px[d + 2] = rgba[o];
				px[d + 3] = 255;
			}
		}
		BitmapSource b = BitmapSource.Create(s, s, 96, 96, PixelFormats.Bgra32, null, px, s * 4);
		b.Freeze();
		return b;
	}

	/// <summary>Per-part check boxes (with a picture of the texture) that show / hide the parts of a model.</summary>
	private static void FillParts(StackPanel host, SdkView view, SdkView.Model m)
	{
		host.Children.Clear();
		Grid bar = new Grid { Margin = new Thickness(0, 0, 0, 8) };
		bar.Children.Add(Head($"{m.Parts.Count} parts"));
		StackPanel two = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
		foreach (bool on in new[] { true, false })
		{
			two.Children.Add(Btn(on ? "Show all" : "Hide all", () =>
			{
				m.Parts.ForEach(p => p.Visible = on);
				FillParts(host, view, m);
				view.Invalidate();
			}));
		}
		((Button)two.Children[1]).Margin = new Thickness(6, 0, 0, 0);
		bar.Children.Add(two);
		host.Children.Add(bar);
		foreach (SdkView.Part p in m.Parts)
		{
			DockPanel row = new DockPanel { Margin = new Thickness(0, 2, 0, 2) };
			SdkView.Part part = p;
			Border img = new Border { Width = 30, Height = 30, CornerRadius = new CornerRadius(3), Background = Res("Field"), Margin = new Thickness(0, 0, 8, 0) };
			if (Thumb(p.Tex, p.TW, p.TH) is { } th)
			{
				img.Background = new ImageBrush(th);
			}
			row.Children.Add(img);
			row.Children.Add(new TextBlock { Text = PartName(p.Name), VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis });
			CheckBox cb = new CheckBox { IsChecked = p.Visible, Content = row, Margin = new Thickness(0, 0, 0, 0) };
			cb.Click += (_, _) =>
			{
				part.Visible = cb.IsChecked == true;
				view.Invalidate();
			};
			string tex = p.Material?.Albedo != null ? $"{p.Material.Albedo.Path} ({p.TW}x{p.TH})" : "none";
			cb.ToolTip = $"{p.Name}\nmaterial {p.Material?.Name ?? "-"}\ntexture {tex}\n{p.I.Length / 3} triangles";
			host.Children.Add(cb);
		}
	}

	private static string PartName(string n)
	{
		n = n.Split('|').Last();
		n = System.Text.RegularExpressions.Regex.Replace(n, "(?i)_?lod(shape)?\\d*|shape\\d*$", "");
		return Nice(n.Trim('_', ' '));
	}

	/// <summary>The picture (all the space there is), what is shown written at its top left, buttons top right, a bar below it, the parts as a panel that slides in.</summary>
	private static Grid ViewPanel(SdkView view, TextBlock title, TextBlock sub, Busy busy, UIElement bottom, StackPanel parts, TextBlock hint)
	{
		Grid g = new Grid { ClipToBounds = true };
		g.ColumnDefinitions.Add(new ColumnDefinition());
		g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
		g.RowDefinitions.Add(new RowDefinition());
		g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
		Grid pic = new Grid { ClipToBounds = true };
		g.Children.Add(pic);
		pic.Children.Add(view.Host);
		pic.Children.Add(hint);
		pic.Children.Add(busy.Box);
		StackPanel name = new StackPanel { Margin = new Thickness(20, 16, 200, 0), VerticalAlignment = VerticalAlignment.Top, HorizontalAlignment = HorizontalAlignment.Left };
		title.FontSize = 20;
		title.FontWeight = FontWeights.SemiBold;
		title.TextTrimming = TextTrimming.CharacterEllipsis;
		title.TextWrapping = TextWrapping.NoWrap;
		name.Children.Add(title);
		sub.Margin = new Thickness(0, 2, 0, 0);
		name.Children.Add(sub);
		pic.Children.Add(name);
		Border drawer = new Border { Width = 300, Background = Res("Side"), BorderBrush = Res("Field"), BorderThickness = new Thickness(1, 0, 0, 0), Visibility = Visibility.Collapsed, Child = new ScrollViewer { Content = parts, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Padding = new Thickness(14) } };
		Grid.SetColumn(drawer, 1);
		Grid.SetRowSpan(drawer, 2);
		g.Children.Add(drawer);
		StackPanel top = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 14, 14, 0) };
		ToggleButton show = new ToggleButton { Content = "Parts", Style = SdkViewerStyle.Get("Toggle"), ToolTip = "Show or hide single parts of the model" };
		show.Click += (_, _) => drawer.Visibility = show.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
		top.Children.Add(show);
		pic.Children.Add(top);
		Border bar = new Border { Background = Res("Side"), Padding = new Thickness(14, 8, 14, 8), Child = bottom };
		Grid.SetRow(bar, 1);
		g.Children.Add(bar);
		return g;
	}

	private static TextBlock PicHint() => new TextBlock { Foreground = Dim, FontSize = 14, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap, MaxWidth = 460, IsHitTestVisible = false };

	private const string MouseHelp = "Drag: turn     Right drag: move     Wheel: zoom     Double click: reset view";

	// ------------------------------------------------------------------ Weapons

	private readonly SdkView _weaponView = new SdkView { DefaultYaw = 1.45f, DefaultPitch = 0.18f, DefaultZoom = 1.5f, Yaw = 1.45f, Pitch = 0.18f, Zoom = 1.5f };
	private List<WeaponRow> _weapons = new List<WeaponRow>();
	private readonly ListBox _weaponList = new ListBox();
	private readonly TextBlock _weaponTitle = Label(""), _weaponInfo = Label("", Dim, 12.5), _weaponHint = PicHint();
	private readonly Busy _weaponBusy = new Busy();
	private readonly StackPanel _weaponParts = new StackPanel();
	private readonly Dictionary<string, RadioButton> _lods = new Dictionary<string, RadioButton>();
	private readonly Button _bankBtn = new Button { Content = "Hear its sounds", IsEnabled = false };
	private int _lod;
	private WeaponRow? _weapon;
	private int _weaponReq;

	public static List<WeaponRow> LoadWeapons(out string status)
	{
		string p = Path.Combine(AppPaths.ResourcesDirectory, "sdk-weapons.json");
		if (!File.Exists(p))
		{
			status = "resources\\sdk-weapons.json is missing (python tools/local/SceneEditor/sdk/sdk_info.py weapons)";
			return new List<WeaponRow>();
		}
		List<WeaponRow> rows = JArray.Parse(File.ReadAllText(p)).Select(t => new WeaponRow
		{
			Id = (string?)t["id"] ?? "",
			Name = (string?)t["name"] ?? "",
			Art = (string?)t["art"] ?? "",
			Icon = (string?)t["icon"] ?? "",
			Audio = (string?)t["audio"] ?? "",
			Bank = (string?)t["bank"] ?? "",
			ArtFound = (bool?)t["art_found"] ?? false,
			Mp = (bool?)t["mp"] ?? false
		}).ToList();
		status = $"{rows.Count} weapons, {rows.Count(r => r.Mp)} in multiplayer";
		return rows;
	}

	private UIElement BuildWeapons()
	{
		_weapons = LoadWeapons(out string st);
		TextBox search = new TextBox();
		CheckBox mpOnly = new CheckBox { Content = "Multiplayer weapons only", IsChecked = true };
		ListBox list = _weaponList;
		void Refill()
		{
			string q = search.Text ?? "";
			list.ItemsSource = _weapons.Where(w => (mpOnly.IsChecked != true || w.Mp) && Match(w.Id + " " + w.Name + " " + w.Art, q)).OrderBy(w => w.Title, StringComparer.OrdinalIgnoreCase).ToList();
		}
		search.TextChanged += (_, _) => Refill();
		mpOnly.Checked += (_, _) => Refill();
		mpOnly.Unchecked += (_, _) => Refill();
		list.SelectionChanged += (_, _) =>
		{
			if (list.SelectedItem is WeaponRow w)
			{
				ShowWeapon(w, _lod);
			}
		};
		Refill();
		Border lod = Segments("asset-viewer-lod", new[] { ("Near", "0"), ("Middle", "1"), ("Far", "2") }, t =>
		{
			_lod = int.Parse(t);
			if (_weapon != null)
			{
				ShowWeapon(_weapon, _lod);
			}
		}, _lods);
		lod.Width = 210;
		lod.Height = 30;
		lod.ToolTip = "The model the game draws near, at middle distance and far away";
		_lods["0"].IsChecked = true;
		_weaponHint.Text = _weapons.Count == 0 ? st : "Pick a weapon on the left";
		_bankBtn.Style = SdkViewerStyle.Get("Btn");
		_bankBtn.Click += (_, _) =>
		{
			if (_weapon != null && _weapon.Bank.Length > 0)
			{
				OpenBank(_weapon.Bank);
			}
		};
		DockPanel bar = new DockPanel();
		Button reset = Btn("\uE72C", () => _weaponView.ResetCamera(), "Reset view.   " + MouseHelp, "Icon");
		DockPanel.SetDock(reset, Dock.Right);
		bar.Children.Add(reset);
		bar.Children.Add(lod);
		_bankBtn.Margin = new Thickness(10, 0, 0, 0);
		_bankBtn.HorizontalAlignment = HorizontalAlignment.Left;
		bar.Children.Add(_bankBtn);
		return Split(SearchList(search, "Search weapons", list, mpOnly), ViewPanel(_weaponView, _weaponTitle, _weaponInfo, _weaponBusy, bar, _weaponParts, _weaponHint));
	}

	private void ShowWeapon(WeaponRow w, int lod)
	{
		_weapon = w;
		_bankBtn.IsEnabled = w.Bank.Length > 0;
		_bankBtn.ToolTip = w.Bank.Length > 0 ? w.Bank : "This weapon has no sound bank";
		string art = lod == 0 ? w.Art : $"{w.Art}.lod{lod}";
		string? pak = LookDictionaries.FindPackageByArtGroup(art);
		_weaponTitle.Text = w.Title;
		_weaponInfo.Text = "";
		_weaponInfo.ToolTip = $"{w.Id}\nmodel {art}\nfile {pak ?? "-"}\nicon {w.Icon}\nsound set {w.Audio}";
		_weaponHint.Text = "";
		_weaponBusy.Show("Loading " + w.Title);
		_weaponParts.Children.Clear();
		int req = ++_weaponReq;
		Func<string, List<MeshData>>? loader = _loader;
		Task.Run(() =>
		{
			List<MeshData> meshes = new List<MeshData>();
			string err = "";
			try
			{
				meshes = pak != null && loader != null ? loader(art) : meshes;
			}
			catch (Exception ex)
			{
				err = ex.Message;
			}
			SdkView.Model? m = meshes.Count > 0 ? SdkView.FromMeshes(art, meshes) : null;
			Dispatcher.BeginInvoke(new Action(() =>
			{
				if (req != _weaponReq)
				{
					return;
				}
				_weaponBusy.Hide();
				if (m == null)
				{
					_weaponView.SetModel(null);
					_weaponHint.Text = pak == null ? (lod > 0 ? "This weapon has no separate model for this distance" : "The game files have no model for this weapon") : "The model could not be read" + (err.Length > 0 ? "\n" + err : "");
					return;
				}
				_weaponView.SetModel(m);
				_weaponInfo.Text = $"{m.Parts.Count} parts     {m.Tris:N0} triangles     {m.Radius * 2:0.00} m long";
				FillParts(_weaponParts, _weaponView, m);
			}));
		});
	}

	// ------------------------------------------------------------------ Characters

	private readonly SdkView _charView = new SdkView { DefaultYaw = -0.45f, DefaultPitch = 0.12f, DefaultZoom = 1.17f, Yaw = -0.45f, Pitch = 0.12f, Zoom = 1.17f };
	private StagePoses? _poses;
	private readonly TextBlock _charTitle = Label(""), _charInfo = Label("", Dim, 12.5), _charHint = PicHint();
	private readonly Busy _charBusy = new Busy();
	private readonly StackPanel _charParts = new StackPanel();
	private readonly Slider _scrub = new Slider { Minimum = 0, Maximum = 1, Margin = new Thickness(10, 0, 10, 0), VerticalAlignment = VerticalAlignment.Center };
	private readonly TextBlock _frameText = new TextBlock { Width = 86, TextAlignment = TextAlignment.Right, Foreground = Dim, FontSize = 12, VerticalAlignment = VerticalAlignment.Center };
	private string _look = "";
	private StagePoses.Skin? _skin;
	private StagePoses.Anim? _anim;
	private int _charReq, _clipReq;
	private bool _scrubbing;
	private readonly ListBox _clipList = new ListBox();
	// composer (SdkCompose): the outfit look shown when _look == _composedLook
	private SdkCompose.Lists? _outfits;
	private readonly Dictionary<string, RadioButton> _czFac = new Dictionary<string, RadioButton>(), _czSex = new Dictionary<string, RadioButton>();
	private readonly Dictionary<string, ComboBox> _czCat = new Dictionary<string, ComboBox>();
	private readonly TextBlock _czStatus = Label("", Dim, 12);
	private bool _charStarted;
	private string _composedLook = "";
	private int _composedSex;
	private bool _czFilling, _czBusy;
	private (string Fac, string Sex, Dictionary<string, int> Pick)? _czNext;
	public int ComposeCount { get; private set; }   // outfits shown so far (the self-test waits on it)
	public string ComposeStatus { get; private set; } = "";

	private int LookSex() => _look.Length > 0 && _look == _composedLook ? _composedSex : _poses != null && _poses.Looks.TryGetValue(_look, out StagePoses.LookInfo? li) ? li.Sex : 0;

	private UIElement BuildCharacters()
	{
		_poses = StagePoses.Load(_posesDir, out string err);
		TextBox search = new TextBox();
		ListBox clips = _clipList;
		void RefillClips()
		{
			if (_poses == null)
			{
				return;
			}
			int sex = LookSex();
			string q = search.Text ?? "";
			string cur = clips.SelectedItem is Row r0 ? (string)r0.Data! : "";
			List<Row> items = new List<Row>();
			Dictionary<string, int> seen = new Dictionary<string, int>();
			foreach (StagePoses.ClipInfo c in _poses.Clips.Where(c => c.Sex == sex).OrderBy(c => NiceClip(c.Clip), StringComparer.OrdinalIgnoreCase).ThenBy(c => c.Clip, StringComparer.Ordinal))
			{
				string t = NiceClip(c.Clip);
				seen[t] = seen.TryGetValue(t, out int n) ? n + 1 : 1;
				if (seen[t] > 1)
				{
					t += " " + seen[t];
				}
				if (Match(t + " " + c.Clip + " " + c.Pack, q))
				{
					items.Add(new Row { Title = t, Side = c.Frames < 2 ? "still" : $"{c.Frames / Math.Max(1f, c.Fps):0} s", Tip = c.Clip + "\nfrom " + c.Pack, Data = c.Clip });
				}
			}
			items.Insert(0, new Row { Title = "No animation", Data = "" });
			clips.ItemsSource = items;
			_clipKeep = true;
			clips.SelectedItem = items.FirstOrDefault(i => (string)i.Data! == cur && cur.Length > 0);
			_clipKeep = false;
		}
		_refillClips = RefillClips;
		search.TextChanged += (_, _) => RefillClips();
		clips.SelectionChanged += (_, _) =>
		{
			if (!_clipKeep && clips.SelectedItem is Row c)
			{
				ShowClip((string)c.Data!);
			}
		};
		DockPanel anims = SearchList(search, "Search animations", clips);
		anims.Margin = new Thickness(16, 0, 10, 8);
		TextBlock ah = Head("Animation");
		ah.Margin = new Thickness(0, 0, 0, 8);
		DockPanel.SetDock(ah, Dock.Top);
		anims.Children.Insert(0, ah);
		UIElement outfit = BuildComposer();
		Grid left = new Grid();
		left.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
		left.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star), MinHeight = 200 });
		left.Children.Add(outfit);
		Grid.SetRow(anims, 1);
		left.Children.Add(anims);

		Button play = Btn("\uE769", () => { }, "Play / pause", "Icon");
		void PlayIcon() => play.Content = Glyph(_charView.Paused ? "\uE768" : "\uE769");
		play.Click += (_, _) =>
		{
			_charView.Paused = !_charView.Paused;
			PlayIcon();
			_charView.Invalidate();
		};
		ComboBox speed = new ComboBox { Width = 76, ToolTip = "Speed" };
		foreach (string s in new[] { "0.25x", "0.5x", "1x", "2x" })
		{
			speed.Items.Add(s);
		}
		speed.SelectedIndex = 2;
		speed.SelectionChanged += (_, _) => _charView.Speed = float.Parse(((string)speed.SelectedItem).TrimEnd('x'), System.Globalization.CultureInfo.InvariantCulture);
		_scrub.PreviewMouseDown += (_, _) =>
		{
			_scrubbing = true;
			_charView.Paused = true;
			PlayIcon();
		};
		_scrub.PreviewMouseUp += (_, _) => _scrubbing = false;
		_scrub.ValueChanged += (_, _) =>
		{
			if (_scrubbing && _anim != null)
			{
				_charView.Time = _scrub.Value * _anim.Frames / Math.Max(1f, _anim.Fps);
				_charView.Invalidate();
			}
		};
		_charView.Frame += t =>
		{
			if (_anim == null)
			{
				_frameText.Text = "";
				return;
			}
			int f = FrameAt(_anim, t);
			float fps = Math.Max(1f, _anim.Fps);
			_frameText.Text = $"{f / fps:0.0} / {_anim.Frames / fps:0.0} s";
			if (!_scrubbing)
			{
				_scrub.Value = _anim.Frames > 1 ? f / (double)(_anim.Frames - 1) : 0;
			}
		};
		DockPanel bar = new DockPanel();
		Button reset = Btn("\uE72C", () => _charView.ResetCamera(), "Reset view.   " + MouseHelp, "Icon");
		reset.Margin = new Thickness(6, 0, 0, 0);
		foreach (FrameworkElement e in new FrameworkElement[] { reset, speed, _frameText })
		{
			DockPanel.SetDock(e, Dock.Right);
			bar.Children.Add(e);
		}
		_frameText.Margin = new Thickness(0, 0, 10, 0);
		bar.Children.Add(play);
		bar.Children.Add(_scrub);
		_charHint.Text = _poses == null ? "The animation data was not found" : "";
		_charHint.ToolTip = err;
		return Split(left, ViewPanel(_charView, _charTitle, _charInfo, _charBusy, bar, _charParts, _charHint), 360);
	}

	private Action? _refillClips;
	private bool _clipKeep;

	/// <summary>First look at the page: the menu's own character of the picked faction at once, then its default outfit.</summary>
	private void StartCharacter()
	{
		_charStarted = true;
		if (_look.Length > 0 || _poses == null)
		{
			return;
		}
		string fac = CzTag(_czFac), sex = CzTag(_czSex);
		string stage = $"t2r-stage-{(fac == "scar" ? "ser" : fac)}-{(sex == "f" ? "female" : "male")}";
		if (_poses.Looks.ContainsKey(stage))
		{
			_look = stage;
			_refillClips?.Invoke();
			PickIdle();
			ShowLook(stage);
		}
		ComposeFromUi();
	}

	/// <summary>Marks a calm standing clip as the one to play when none is picked.</summary>
	private void PickIdle()
	{
		if (_clipList.SelectedItem is Row { Data: string d } && d.Length > 0 || _clipList.ItemsSource is not List<Row> rows)
		{
			return;
		}
		foreach (string want in new[] { "standing-ambi-idle", "mm-ambi", "ambi-idle", "ambi", "idle" })
		{
			Row? r = rows.FirstOrDefault(x => ((string)x.Data!).Contains(want, StringComparison.Ordinal) && x.Side != "still");
			if (r != null)
			{
				_clipKeep = true;
				_clipList.SelectedItem = r;
				_clipKeep = false;
				return;
			}
		}
	}

	/// <summary>Faction, sex and one CUSTOMIZE row per wearable category; any change bakes the outfit (sdk_compose.py, cached) and shows it.</summary>
	private UIElement BuildComposer()
	{
		StackPanel box = new StackPanel { Margin = new Thickness(16, 16, 14, 18) };
		_outfits = SdkCompose.Load(out string st);
		if (_outfits == null)
		{
			box.Children.Add(Head("Outfit"));
			box.Children.Add(Label("The outfit lists were not found", Dim));
			box.ToolTip = st;
			return box;
		}
		Border fac = Segments("asset-viewer-faction", _outfits.Factions.Select(kv => (kv.Value.Length > 4 ? Nice(kv.Value.ToLowerInvariant()) : kv.Value, kv.Key)), _ => FillOutfitRows(true), _czFac);
		Border sexes = Segments("asset-viewer-sex", new[] { ("Male", "m"), ("Female", "f") }, _ => FillOutfitRows(true), _czSex);
		sexes.Margin = new Thickness(0, 8, 0, 0);
		box.Children.Add(fac);
		box.Children.Add(sexes);
		DockPanel oh = new DockPanel { Margin = new Thickness(0, 16, 0, 6) };
		Button def = Btn("Reset", () => FillOutfitRows(true), "Back to the game's default outfit");
		def.Height = 24;
		def.Padding = new Thickness(10, 0, 10, 0);
		DockPanel.SetDock(def, Dock.Right);
		oh.Children.Add(def);
		oh.Children.Add(Head("Outfit"));
		box.Children.Add(oh);
		Grid g = new Grid();
		g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(96) });
		g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
		g.ColumnDefinitions.Add(new ColumnDefinition());
		g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
		foreach (string cat in _outfits.Cats)
		{
			ComboBox c = new ComboBox { Margin = new Thickness(0, 2, 0, 2) };
			_czCat[cat] = c;
			c.SelectionChanged += (_, _) => ComposeFromUi();
			c.PreviewMouseWheel += (_, e) => e.Handled = !c.IsDropDownOpen;   // (scrolling past must not change clothes)
			int row = g.RowDefinitions.Count;
			g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
			TextBlock t = new TextBlock { Text = Nice((_outfits.CatLabel.TryGetValue(cat, out string? lb) ? lb : cat).ToLowerInvariant()), Foreground = Dim, VerticalAlignment = VerticalAlignment.Center };
			void Step(int d)
			{
				int n = c.Items.Count;
				if (n > 1)
				{
					c.SelectedIndex = (c.SelectedIndex + d + n) % n;
				}
			}
			Button prev = Btn("\uE76B", () => Step(-1), "Previous", "Icon"), next = Btn("\uE76C", () => Step(1), "Next", "Icon");
			foreach (Button b in new[] { prev, next })
			{
				b.Width = 24;
				b.Height = 28;
				b.FontSize = 10;
			}
			int col = 0;
			foreach (UIElement e in new UIElement[] { t, prev, c, next })
			{
				Grid.SetRow(e, row);
				Grid.SetColumn(e, col++);
				g.Children.Add(e);
			}
		}
		box.Children.Add(g);
		_czStatus.Margin = new Thickness(0, 8, 0, 0);
		_czStatus.Visibility = Visibility.Collapsed;
		box.Children.Add(_czStatus);
		_czFilling = true;
		_czFac.Values.First().IsChecked = true;
		_czSex["m"].IsChecked = true;
		_czFilling = false;
		FillOutfitRows(false);
		return box;
	}

	private static string CzTag(Dictionary<string, RadioButton> c) => c.FirstOrDefault(kv => kv.Value.IsChecked == true).Key ?? "";

	/// <summary>Refills the category combos for the picked faction + sex at the default rows; compose = bake right away.</summary>
	private void FillOutfitRows(bool compose)
	{
		if (_outfits == null || _czFilling)
		{
			return;
		}
		string key = CzTag(_czFac) + "-" + CzTag(_czSex);
		if (!_outfits.ByKey.TryGetValue(key, out var cats))
		{
			return;
		}
		_outfits.Defaults.TryGetValue(key, out var def);
		_czFilling = true;
		foreach (var (cat, c) in _czCat)
		{
			List<SdkCompose.Row> rows = cats.TryGetValue(cat, out var r) ? r : new List<SdkCompose.Row>();
			c.ItemsSource = rows;
			c.SelectedIndex = rows.Count == 0 ? -1 : Math.Clamp(def != null && def.TryGetValue(cat, out int d) ? d : 0, 0, rows.Count - 1);
		}
		_czFilling = false;
		if (compose)
		{
			ComposeFromUi();
		}
	}

	private void ComposeFromUi()
	{
		if (_outfits == null || _czFilling)
		{
			return;
		}
		Dictionary<string, int> pick = _czCat.Where(kv => kv.Value.SelectedIndex >= 0).ToDictionary(kv => kv.Key, kv => kv.Value.SelectedIndex);
		Compose(CzTag(_czFac), CzTag(_czSex), pick);
	}

	/// <summary>Bakes and shows an outfit (one bake at a time: a pick made meanwhile runs next, the ones between are skipped).</summary>
	private void Compose(string fac, string sex, Dictionary<string, int> pick)
	{
		if (_outfits == null || fac.Length == 0 || sex.Length == 0 || !_outfits.ByKey.TryGetValue(fac + "-" + sex, out var cats))
		{
			return;
		}
		if (_czBusy)
		{
			_czNext = (fac, sex, pick);
			return;
		}
		_czBusy = true;
		string title = $"{(_outfits.Factions.TryGetValue(fac, out string? ft) ? Nice(ft.ToLowerInvariant()).Replace("Wlf", "WLF").TrimEnd('s') : fac)} {(sex == "f" ? "woman" : "man")}";
		string name = $"{(_outfits.Factions.TryGetValue(fac, out string? fl) ? fl : fac)} {(sex == "f" ? "FEMALE" : "MALE")}: " +
			string.Join(", ", pick.Where(p => cats.ContainsKey(p.Key) && p.Value < cats[p.Key].Count && cats[p.Key][p.Value].Label != "NONE").Select(p => cats[p.Key][p.Value].Label.ToLowerInvariant()));
		_charBusy.Show("Putting on the outfit", "A new combination takes a moment the first time");
		int req = ++_charReq;
		string src = _outfits.Source;
		Func<string, List<MeshData>>? fallback = _loader;
		Task.Run(() =>
		{
			SdkCompose.Result? r = null;
			SdkView.Model? m = null;
			string err = "";
			int tinted = 0, hiddenDraw = 0, skinned = 0;
			try
			{
				r = SdkCompose.Bake(fac, sex, pick, src, out err);
				if (r?.Skin != null)
				{
					m = SdkView.FromSkin(name, r.Skin, SdkCompose.Loader(r, fallback), 512, SdkCompose.Leaves(r));
					tinted = SdkCompose.ApplyColours(m, r.Meta?["colours"] as JObject);
						skinned = SdkCompose.ApplySkin(m, r.Meta?["skin"]);
					hiddenDraw = SdkCompose.HideUndrawable(m);
				}
			}
			catch (Exception ex)
			{
				err = ex.Message;
			}
			Dispatcher.BeginInvoke(new Action(() =>
			{
				_czBusy = false;
				List<string> miss = r?.Meta == null ? new List<string>() : (r.Meta["missing_paks"] ?? new JArray()).Concat(r.Meta["missing_parts"] ?? new JArray()).Select(t => (string?)t ?? "").ToList();
				ComposeStatus = r == null ? err : $"{(r.Cached ? "from cache" : "baked")} in {r.Ms / 1000.0:0.0} s, {tinted} tinted, {skinned} skin, {hiddenDraw} undrawable, {miss.Count} missing";
				_czStatus.Text = r == null ? "This outfit could not be made" : miss.Count > 0 ? "Some parts of this outfit are not on this PC" : "";
				_czStatus.ToolTip = r == null ? err : string.Join("\n", miss.Take(12));
				_czStatus.Visibility = _czStatus.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
				if (req == _charReq)
				{
					int oldSex = LookSex();
					_composedLook = name;
					_composedSex = sex == "f" ? 1 : 0;
					_look = name;
					if (oldSex != _composedSex)
					{
						_refillClips?.Invoke();
					}
					PickIdle();
					ApplyLook(req, title, r?.Skin, m, err);
					ComposeCount++;
				}
				if (_czNext == null)
				{
					_charBusy.Hide();
				}
				if (_czNext is { } next)
				{
					_czNext = null;
					Compose(next.Fac, next.Sex, next.Pick);
				}
			}));
		});
	}

	/// <summary>Picks an outfit by row labels (the self-test, other windows): category -> label; the others stay at the default row.</summary>
	public void SelectOutfit(string fac, string sex, Dictionary<string, string> labels)
	{
		_charStarted = true;
		_tabs[1].IsChecked = true;
		_czFilling = true;
		if (_czFac.TryGetValue(fac, out RadioButton? rf))
		{
			rf.IsChecked = true;
		}
		if (_czSex.TryGetValue(sex, out RadioButton? rs))
		{
			rs.IsChecked = true;
		}
		_czFilling = false;
		FillOutfitRows(false);
		_czFilling = true;
		foreach (var (cat, label) in labels)
		{
			if (_czCat.TryGetValue(cat, out ComboBox? c) && c.ItemsSource is List<SdkCompose.Row> rows)
			{
				int i = rows.FindIndex(r => string.Equals(r.Label, label, StringComparison.OrdinalIgnoreCase));
				if (i >= 0)
				{
					c.SelectedIndex = i;
				}
			}
		}
		_czFilling = false;
		ComposeFromUi();
	}

	public void SelectClip(string clip) => _clipList.SelectedItem = (_clipList.ItemsSource as List<Row>)?.FirstOrDefault(r => (string)r.Data! == clip);

	private static int FrameAt(StagePoses.Anim a, double t)
	{
		// the viewer always loops (a one-shot clip restarts), so every clip can be watched more than once
		int f = (int)Math.Floor(Math.Max(0, t) * a.Fps);
		return a.Frames > 0 ? f % a.Frames : 0;
	}

	private void ShowLook(string look)
	{
		if (_poses == null)
		{
			return;
		}
		int req = ++_charReq;
		StagePoses poses = _poses;
		Func<string, List<MeshData>>? loader = _loader;
		Task.Run(() =>
		{
			StagePoses.Skin? skin = null;
			SdkView.Model? m = null;
			string err = "";
			try
			{
				skin = poses.GetSkin(look);
				if (skin != null)
				{
					m = SdkView.FromSkin(look, skin, loader);
				}
			}
			catch (Exception ex)
			{
				err = ex.Message;
			}
			Dispatcher.BeginInvoke(new Action(() => ApplyLook(req, StageName(look), skin, m, err)));
		});
	}

	private static string StageName(string look)
	{
		string[] w = look.Split('-');
		return $"{(w.Contains("ser") ? "Seraphite" : w.Contains("wlf") ? "WLF" : Nice(look))} {(w.Contains("female") ? "woman" : "man")}";
	}

	private void ApplyLook(int req, string title, StagePoses.Skin? skin, SdkView.Model? m, string err)
	{
		if (req != _charReq && _charView.Current != null)
		{
			return;
		}
		_skin = skin;
		_anim = null;
		if (m == null)
		{
			_charView.SetModel(null);
			_charTitle.Text = title;
			_charInfo.Text = "";
			_charHint.Text = "This character could not be shown";
			_charHint.ToolTip = err;
			return;
		}
		_charView.SetModel(m);
		_charTitle.Text = title;
		_charHint.Text = "";
		_charInfo.Text = $"{skin!.Parts.Count} parts     {m.Tris:N0} triangles";
		FillParts(_charParts, _charView, m);
		string c = _pendingClip.Length > 0 ? _pendingClip : _clipList.SelectedItem is Row { Data: string sel } ? sel : "";
		_pendingClip = "";
		if (c.Length > 0)
		{
			ShowClip(c);   // (a new outfit keeps playing the selected clip)
		}
	}

	private void ShowClip(string clip)
	{
		SdkView.Model? m = _charView.Current;
		if (_poses == null || _skin == null || m == null)
		{
			return;
		}
		StagePoses.Skin skin = _skin;
		int sex = LookSex();
		if (clip.Length == 0)
		{
			_anim = null;
			m.Animate = null;
			StagePoses.Pose(skin, null, 0, m.V);
			m.Normals();
			_charView.Invalidate();
			_charInfo.ToolTip = null;
			return;
		}
		int req = ++_clipReq;
		StagePoses poses = _poses;
		Task.Run(() =>
		{
			StagePoses.Anim? a = null;
			string err = "";
			try
			{
				a = poses.GetAnim(sex, clip);
			}
			catch (Exception ex)
			{
				err = ex.Message;
			}
			Dispatcher.BeginInvoke(new Action(() =>
			{
				if (req != _clipReq || _charView.Current != m)
				{
					return;
				}
				_anim = a;
				if (a == null)
				{
					_charHint.ToolTip = clip + " not found " + err;
					return;
				}
				StagePoses.ClipInfo? ci = poses.FindClip(sex, clip);
				m.Animate = (t, v) => StagePoses.Pose(skin, a, FrameAt(a, t), v);
				_charView.Time = 0;
				_charView.Invalidate();
				_charInfo.ToolTip = $"{clip}\n{a.Frames} frames, {a.Fps:0.#} per second\nfrom {ci?.Pack ?? "-"}";
			}));
		});
	}

	// ------------------------------------------------------------------ Sounds

	private ListBox? _bankList;
	private TextBox? _bankSearch;
	private readonly ListBox _waves = new ListBox();
	private readonly TextBlock _soundTitle = Label("", null, 20), _soundInfo = Label("", Dim, 12.5);
	private readonly Busy _soundBusy = new Busy();
	private int _soundReq;

	private static string Bank(string b) => Nice(b.StartsWith("wpn-", StringComparison.Ordinal) ? "weapon " + b.Substring(4) : b);

	private UIElement BuildSounds()
	{
		List<string> banks = SdkSounds.BankNames(_gameMain);
		_bankSearch = new TextBox();
		_bankList = new ListBox();
		void Refill()
		{
			string q = _bankSearch.Text ?? "";
			_bankList.ItemsSource = banks.Where(b => Match(b + " " + Nice(b), q)).Select(b => new Row { Title = Bank(b), Tip = b, Data = b }).ToList();
		}
		_bankSearch.TextChanged += (_, _) => Refill();
		_bankList.SelectionChanged += (_, _) =>
		{
			if (_bankList.SelectedItem is Row { Data: string b })
			{
				ShowBank(b);
			}
		};
		Refill();
		_waves.MouseDoubleClick += (_, _) => PlaySelected();
		_waves.ItemTemplate = (DataTemplate)SdkViewerStyle.Resources["Row"];
		_waves.Margin = new Thickness(-8, 14, 0, 0);
		_soundTitle.FontWeight = FontWeights.SemiBold;
		_soundTitle.Text = banks.Count > 0 ? "Pick a sound bank on the left" : "No sound banks: set the game folder in the settings";
		StackPanel bar = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
		Button folder = Btn("Open folder", () =>
		{
			if (_bankList.SelectedItem is Row { Data: string b })
			{
				string d = Path.Combine(SdkSounds.AudioDir, b);
				if (Directory.Exists(d))
				{
					System.Diagnostics.Process.Start("explorer.exe", d);
				}
			}
		}, "The sounds of this bank as WAV files");
		foreach (Button b in new[] { Btn("\uE768", PlaySelected, "Play (a click on a sound plays it too)", "Icon"), Btn("\uE71A", () => _player.Stop(), "Stop", "Icon"), folder })
		{
			b.Margin = new Thickness(6, 0, 0, 0);
			bar.Children.Add(b);
		}
		_waves.SelectionChanged += (_, _) => PlaySelected();
		DockPanel right = new DockPanel { Margin = new Thickness(24, 18, 18, 14) };
		DockPanel head = new DockPanel();
		DockPanel.SetDock(head, Dock.Top);
		DockPanel.SetDock(bar, Dock.Right);
		head.Children.Add(bar);
		StackPanel name = new StackPanel();
		name.Children.Add(_soundTitle);
		name.Children.Add(_soundInfo);
		head.Children.Add(name);
		right.Children.Add(head);
		right.Children.Add(_waves);
		Grid rg = new Grid { Background = new SolidColorBrush(Color.FromRgb(0x1E, 0x1F, 0x21)) };
		rg.Children.Add(right);
		rg.Children.Add(_soundBusy.Box);
		return Split(SearchList(_bankSearch, "Search sound banks", _bankList), rg);
	}

	/// <summary>Self-test / scripting: select a weapon by id (the list shows every weapon first), a look + clip, a tab.</summary>
	public void SelectWeapon(string id)
	{
		WeaponRow? w = _weapons.FirstOrDefault(x => x.Id == id);
		if (w != null)
		{
			_tabs[0].IsChecked = true;
			ShowWeapon(w, 0);
		}
	}

	public void SelectCharacter(string look, string clip)
	{
		_charStarted = true;
		_tabs[1].IsChecked = true;
		_pendingClip = clip;
		_look = look;
		_refillClips?.Invoke();
		ShowLook(look);
	}

	public void SelectTab(int i) => _tabs[i].IsChecked = true;

	private string _pendingClip = "";

	public void OpenBank(string bank)
	{
		_tabs[2].IsChecked = true;
		if (_bankSearch != null && _bankList != null)
		{
			_bankSearch.Text = bank;
			_bankList.SelectedItem = (_bankList.ItemsSource as List<Row>)?.FirstOrDefault(r => (string)r.Data! == bank);
			if (_bankList.SelectedItem == null)
			{
				ShowBank(bank);
			}
		}
	}

	private void ShowBank(string bank)
	{
		_waves.ItemsSource = null;
		_soundTitle.Text = Bank(bank);
		_soundInfo.Text = "";
		_soundBusy.Show("Reading the sounds");
		int req = ++_soundReq;
		string gm = _gameMain;
		Task.Run(() =>
		{
			List<SdkSounds.Wave> waves;
			string status;
			try
			{
				waves = SdkSounds.Decode(gm, bank, out status);
			}
			catch (Exception ex)
			{
				waves = new List<SdkSounds.Wave>();
				status = "error: " + ex.Message;
			}
			Dispatcher.BeginInvoke(new Action(() =>
			{
				if (req != _soundReq)
				{
					return;
				}
				_soundBusy.Hide();
				_soundInfo.ToolTip = bank + "\n" + status;
				waves.RemoveAll(w => w.Name.EndsWith("dummy", StringComparison.OrdinalIgnoreCase));   // (empty places of the bank)
				_soundInfo.Text = waves.Count == 1 ? "1 sound" : waves.Count > 0 ? $"{waves.Count} sounds" : "This bank has no sounds of its own";
				_waves.ItemsSource = waves.Select(w => new Row { Title = Nice(System.Text.RegularExpressions.Regex.Replace(System.Text.RegularExpressions.Regex.Replace(w.Name, "^[0-9]+[ _-]+", ""), "(?i)^" + System.Text.RegularExpressions.Regex.Escape(bank) + "[ _-]+(?=.)", "")), Side = $"{w.Seconds:0.00} s", Tip = $"{w.Name}\n{w.Channels} channel(s), {w.Rate} Hz", Data = w }).ToList();
			}));
		});
	}

	private void PlaySelected()
	{
		if (_waves.SelectedItem is Row { Data: SdkSounds.Wave w })
		{
			_player.Stop();
			_player.Open(new Uri(w.Path));
			_player.Play();
		}
	}
}
