using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Newtonsoft.Json.Linq;
using TLOUSceneEditor.Core;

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

		public override string ToString() => (Name.Length > 0 ? Name + "   " : "") + Id + (ArtFound ? "" : "   (no mesh)");
	}

	private readonly string _gameMain;
	private readonly string _posesDir;
	private readonly Func<string, List<MeshData>>? _loader;
	private readonly TabControl _tabs = new TabControl();
	private readonly MediaPlayer _player = new MediaPlayer();

	public static Brush Dim => HierarchyPanel.SecondaryBrush;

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
		Width = 1180;
		Height = 760;
		WindowStyling.Apply(this);
		Background = UnityLook.B(UnityLook.Panel);
		Foreground = UnityLook.B(UnityLook.Text);
		ShowInTaskbar = true;
		_tabs.Items.Add(new TabItem { Header = "Weapons", Content = BuildWeapons() });
		_tabs.Items.Add(new TabItem { Header = "Characters", Content = BuildCharacters() });
		_tabs.Items.Add(new TabItem { Header = "Sounds", Content = BuildSounds() });
		Content = _tabs;
		Closed += (_, _) =>
		{
			_player.Close();
			_weaponView.SetModel(null);
			_charView.SetModel(null);
		};
	}

	// ------------------------------------------------------------------ helpers

	private static TextBlock Label(string text, Brush? fg = null, double size = 12) => new TextBlock { Text = text, Foreground = fg ?? HierarchyPanel.PrimaryBrush, FontSize = size, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 2) };

	private static Button Btn(string text, Action a, string tip = "")
	{
		Button b = new Button { Content = text, Margin = new Thickness(0, 0, 6, 0), Padding = new Thickness(8, 2, 8, 2) };
		if (tip.Length > 0)
		{
			b.ToolTip = tip;
		}
		b.Click += (_, _) => a();
		return b;
	}

	private static Grid Split(UIElement left, UIElement right, double leftWidth = 300)
	{
		Grid g = new Grid();
		g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(leftWidth) });
		g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(5) });
		g.ColumnDefinitions.Add(new ColumnDefinition());
		Grid.SetColumn(left, 0);
		GridSplitter gs = new GridSplitter { Width = 5, HorizontalAlignment = HorizontalAlignment.Stretch, Background = new SolidColorBrush(UnityLook.Line) };
		Grid.SetColumn(gs, 1);
		Grid.SetColumn(right, 2);
		g.Children.Add(left);
		g.Children.Add(gs);
		g.Children.Add(right);
		return g;
	}

	private static DockPanel SearchList(TextBox search, ListBox list, params UIElement[] extra)
	{
		DockPanel dp = new DockPanel { Margin = new Thickness(6) };
		Field(search);
		Field(list);
		DockPanel.SetDock(search, Dock.Top);
		search.Margin = new Thickness(0, 0, 0, 4);
		search.ToolTip = "Search (every word must match)";
		dp.Children.Add(search);
		foreach (UIElement e in extra)
		{
			DockPanel.SetDock(e, Dock.Top);
			dp.Children.Add(e);
		}
		dp.Children.Add(list);
		return dp;
	}

	/// <summary>Unity field colours (dark field, light text), as the Unity manual windows use.</summary>
	private static void Field(Control c)
	{
		c.Background = UnityLook.B(UnityLook.Field);
		c.Foreground = UnityLook.B(UnityLook.Text);
		c.BorderBrush = UnityLook.B(UnityLook.Line);
		if (c is TextBox t)
		{
			t.CaretBrush = UnityLook.B(UnityLook.Text);
			t.Padding = new Thickness(4, 2, 4, 2);
		}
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

	/// <summary>Per-part check boxes (with the albedo thumbnail) that toggle part visibility in a view.</summary>
	private static void FillParts(StackPanel host, SdkView view, SdkView.Model m)
	{
		host.Children.Clear();
		StackPanel bar = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 4) };
		bar.Children.Add(Btn("All", () =>
		{
			m.Parts.ForEach(p => p.Visible = true);
			FillParts(host, view, m);
			view.Invalidate();
		}));
		bar.Children.Add(Btn("None", () =>
		{
			m.Parts.ForEach(p => p.Visible = false);
			FillParts(host, view, m);
			view.Invalidate();
		}));
		host.Children.Add(bar);
		foreach (SdkView.Part p in m.Parts)
		{
			StackPanel row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 1, 0, 1) };
			Image img = new Image { Width = 28, Height = 28, Margin = new Thickness(0, 0, 6, 0), Source = Thumb(p.Tex, p.TW, p.TH) };
			CheckBox cb = new CheckBox { IsChecked = p.Visible, VerticalAlignment = VerticalAlignment.Center };
			SdkView.Part part = p;
			cb.Checked += (_, _) =>
			{
				part.Visible = true;
				view.Invalidate();
			};
			cb.Unchecked += (_, _) =>
			{
				part.Visible = false;
				view.Invalidate();
			};
			string tex = p.Material?.Albedo != null ? $"{p.Material.Albedo.Path} ({p.TW}x{p.TH})" : "no albedo";
			row.ToolTip = $"{p.Name}\nmaterial {p.Material?.Name ?? "-"}\nalbedo {tex}\n{p.I.Length / 3} triangles" +
				(p.Material?.Slots != null ? "\nslots: " + string.Join(", ", p.Material.Slots.Keys.Take(12)) : "");
			row.Children.Add(cb);
			row.Children.Add(img);
			row.Children.Add(new TextBlock { Text = $"{p.Name}  ({p.I.Length / 3} tris)", Foreground = HierarchyPanel.PrimaryBrush, VerticalAlignment = VerticalAlignment.Center, MaxWidth = 260, TextTrimming = TextTrimming.CharacterEllipsis });
			host.Children.Add(row);
		}
	}

	private static UIElement ViewPanel(SdkView view, UIElement bottom, StackPanel parts)
	{
		Grid g = new Grid();
		g.ColumnDefinitions.Add(new ColumnDefinition());
		g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(300) });
		g.RowDefinitions.Add(new RowDefinition());
		g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
		Grid.SetColumn(view.Host, 0);
		g.Children.Add(view.Host);
		Grid.SetRow(bottom, 1);
		Grid.SetColumnSpan(bottom, 2);
		g.Children.Add(bottom);
		ScrollViewer sv = new ScrollViewer { Content = parts, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Margin = new Thickness(6, 0, 0, 0) };
		Grid.SetColumn(sv, 1);
		g.Children.Add(sv);
		view.Host.ToolTip = "Left drag: orbit   Right / middle drag: pan   Wheel: zoom   Double click: reset";
		return g;
	}

	// ------------------------------------------------------------------ Weapons

	private readonly SdkView _weaponView = new SdkView { DefaultYaw = 1.45f, DefaultPitch = 0.18f, DefaultZoom = 1.5f, Yaw = 1.45f, Pitch = 0.18f, Zoom = 1.5f };
	private List<WeaponRow> _weapons = new List<WeaponRow>();
	private readonly TextBlock _weaponInfo = Label("", Dim);
	private readonly StackPanel _weaponParts = new StackPanel();
	private readonly ComboBox _lod = new ComboBox { Width = 80, Margin = new Thickness(0, 0, 6, 0) };
	private readonly Button _bankBtn = new Button { Content = "Sounds", Padding = new Thickness(8, 2, 8, 2), IsEnabled = false };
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
		CheckBox mpOnly = new CheckBox { Content = "Multiplayer weapons only", IsChecked = true, Foreground = HierarchyPanel.PrimaryBrush, Margin = new Thickness(0, 0, 0, 4) };
		ListBox list = new ListBox();
		TextBlock count = Label(st, Dim, 11);
		void Refill()
		{
			string q = search.Text ?? "";
			list.ItemsSource = _weapons.Where(w => (mpOnly.IsChecked != true || w.Mp) && Match(w.Id + " " + w.Name + " " + w.Art, q)).ToList();
		}
		search.TextChanged += (_, _) => Refill();
		mpOnly.Checked += (_, _) => Refill();
		mpOnly.Unchecked += (_, _) => Refill();
		list.SelectionChanged += (_, _) =>
		{
			if (list.SelectedItem is WeaponRow w)
			{
				ShowWeapon(w, 0);
			}
		};
		Refill();
		for (int i = 0; i < 3; i++)
		{
			_lod.Items.Add("LOD " + i);
		}
		_lod.SelectedIndex = 0;
		_lod.SelectionChanged += (_, _) =>
		{
			if (_weapon != null && _lod.SelectedIndex >= 0)
			{
				ShowWeapon(_weapon, _lod.SelectedIndex);
			}
		};
		_bankBtn.Click += (_, _) =>
		{
			if (_weapon != null && _weapon.Bank.Length > 0)
			{
				OpenBank(_weapon.Bank);
			}
		};
		StackPanel bottom = new StackPanel { Margin = new Thickness(6) };
		StackPanel bar = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 4) };
		bar.Children.Add(_lod);
		bar.Children.Add(_bankBtn);
		bar.Children.Add(Btn("Reset view", () => _weaponView.ResetCamera()));
		bottom.Children.Add(bar);
		bottom.Children.Add(_weaponInfo);
		return Split(SearchList(search, list, mpOnly, count), ViewPanel(_weaponView, bottom, _weaponParts));
	}

	private void ShowWeapon(WeaponRow w, int lod)
	{
		bool changed = _weapon != w;
		_weapon = w;
		if (changed && _lod.SelectedIndex != 0)
		{
			_lod.SelectedIndex = 0;   // fires ShowWeapon(w, 0)
			return;
		}
		_bankBtn.IsEnabled = w.Bank.Length > 0;
		_bankBtn.Content = w.Bank.Length > 0 ? "Sounds: " + w.Bank : "No weapon bank";
		string art = lod == 0 ? w.Art : $"{w.Art}.lod{lod}";
		string? pak = LookDictionaries.FindPackageByArtGroup(art);
		_weaponInfo.Text = $"{(w.Name.Length > 0 ? w.Name + "  " : "")}{w.Id}   art {art}   pak {pak ?? "-"}\nicon {w.Icon}   audio set {w.Audio}   loading ...";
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
				string head = $"{(w.Name.Length > 0 ? w.Name + "  " : "")}{w.Id}   art {art}   pak {pak ?? "-"}\nicon {w.Icon}   audio set {w.Audio}";
				if (m == null)
				{
					_weaponView.SetModel(null);
					_weaponInfo.Text = head + "\n" + (pak == null ? (lod > 0 ? "no such LOD" : "this actor is not in the game archives (mod pak or no model)") : "no mesh" + (err.Length > 0 ? ": " + err : ""));
					return;
				}
				_weaponView.SetModel(m);
				int tex = m.Parts.Count(p => p.Tex != null);
				_weaponInfo.Text = head + $"\n{m.Parts.Count} submesh(es), {m.Tris} triangles, {m.V.Length} vertices, {tex} textured, size {m.Radius * 2:0.00} m";
				FillParts(_weaponParts, _weaponView, m);
			}));
		});
	}

	// ------------------------------------------------------------------ Characters

	private readonly ListBox _looksList = new ListBox { Height = 110, Margin = new Thickness(0, 0, 0, 6) };
	private readonly SdkView _charView = new SdkView { DefaultYaw = -0.45f, DefaultPitch = 0.12f, DefaultZoom = 1.25f, Yaw = -0.45f, Pitch = 0.12f, Zoom = 1.25f };
	private StagePoses? _poses;
	private readonly TextBlock _charInfo = Label("", Dim);
	private readonly StackPanel _charParts = new StackPanel();
	private readonly Slider _scrub = new Slider { Minimum = 0, Maximum = 1, Width = 320, Margin = new Thickness(6, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center };
	private readonly TextBlock _frameText = new TextBlock { Width = 110, Foreground = HierarchyPanel.PrimaryBrush, VerticalAlignment = VerticalAlignment.Center };
	private string _look = "";
	private StagePoses.Skin? _skin;
	private StagePoses.Anim? _anim;
	private int _charReq;
	private bool _scrubbing;
	private readonly ListBox _clipList = new ListBox();
	// composer (SdkCompose): the outfit look shown when _look == _composedLook
	private SdkCompose.Lists? _outfits;
	private readonly ComboBox _czFac = new ComboBox(), _czSex = new ComboBox();
	private readonly Dictionary<string, ComboBox> _czCat = new Dictionary<string, ComboBox>();
	private readonly TextBlock _czStatus = Label("", Dim, 11);
	private string _composedLook = "";
	private int _composedSex;
	private bool _czFilling, _czBusy;
	private (string Fac, string Sex, Dictionary<string, int> Pick)? _czNext;
	public int ComposeCount { get; private set; }   // outfits shown so far (the self-test waits on it)
	public string ComposeStatus => _czStatus.Text;

	private int LookSex() => _look.Length > 0 && _look == _composedLook ? _composedSex : _poses != null && _poses.Looks.TryGetValue(_look, out StagePoses.LookInfo? li) ? li.Sex : 0;

	private UIElement BuildCharacters()
	{
		_poses = StagePoses.Load(_posesDir, out string err);
		ListBox looks = _looksList;
		Field(looks);
		TextBox search = new TextBox();
		ListBox clips = _clipList;
		TextBlock note = Label(_poses == null ? "Pose data not found: " + err + " (Settings StagePosesDir)" : $"{_poses.Looks.Count} looks, {_poses.Clips.Count} baked clips ({_posesDir})", Dim, 11);
		if (_poses != null)
		{
			looks.ItemsSource = _poses.Looks.Keys.OrderBy(k => k).ToList();
		}
		void RefillClips()
		{
			if (_poses == null)
			{
				return;
			}
			int sex = LookSex();
			string q = search.Text ?? "";
			List<string> items = new List<string> { "(bind pose)" };
			items.AddRange(_poses.Clips.Where(c => c.Sex == sex && Match(c.Clip + " " + c.Pack, q)).Select(c => c.Clip).OrderBy(c => c));
			clips.ItemsSource = items;
		}
		looks.SelectionChanged += (_, _) =>
		{
			if (looks.SelectedItem is string l)
			{
				_look = l;
				RefillClips();
				ShowLook(l);
			}
		};
		_refillClips = RefillClips;
		search.TextChanged += (_, _) => RefillClips();
		clips.SelectionChanged += (_, _) =>
		{
			if (clips.SelectedItem is string c)
			{
				ShowClip(c == "(bind pose)" ? "" : c);
			}
		};
		StackPanel top = new StackPanel();
		top.Children.Add(Label("Stage look", HierarchyPanel.AccentBrush));
		top.Children.Add(looks);
		top.Children.Add(BuildComposer());
		top.Children.Add(Label("Clip", HierarchyPanel.AccentBrush));
		DockPanel left = SearchList(search, clips, note);
		DockPanel.SetDock(top, Dock.Top);
		left.Children.Insert(0, top);
		Button play = Btn("Pause", () => { }, "Play / pause the clip");
		play.Click += (_, _) =>
		{
			_charView.Paused = !_charView.Paused;
			play.Content = _charView.Paused ? "Play" : "Pause";
			_charView.Invalidate();
		};
		ComboBox speed = new ComboBox { Width = 70, Margin = new Thickness(0, 0, 6, 0) };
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
			play.Content = "Play";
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
			_frameText.Text = $"frame {f + 1} / {_anim.Frames}";
			if (!_scrubbing)
			{
				_scrub.Value = _anim.Frames > 1 ? f / (double)(_anim.Frames - 1) : 0;
			}
		};
		StackPanel bottom = new StackPanel { Margin = new Thickness(6) };
		StackPanel bar = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 4) };
		bar.Children.Add(play);
		bar.Children.Add(speed);
		bar.Children.Add(_scrub);
		bar.Children.Add(_frameText);
		bar.Children.Add(Btn("Reset view", () => _charView.ResetCamera()));
		bottom.Children.Add(bar);
		bottom.Children.Add(_charInfo);
		bottom.Children.Add(Label("Stage looks and composed CUSTOMIZE outfits (baked by sdk_compose.py). Twist / roll helper joints are approximated (virtual joints); cloth, hair physics and IK do not run here; the skin colour follows the face only on the tinting hand materials, as in game.", Dim, 11));
		return Split(left, ViewPanel(_charView, bottom, _charParts));
	}

	private Action? _refillClips;

	/// <summary>The composer: faction, sex and one CUSTOMIZE row per wearable category; any change bakes the outfit (sdk_compose.py, cached).</summary>
	private UIElement BuildComposer()
	{
		StackPanel box = new StackPanel { Margin = new Thickness(0, 6, 0, 6) };
		box.Children.Add(Label("Compose outfit (CUSTOMIZE rows)", HierarchyPanel.AccentBrush));
		_outfits = SdkCompose.Load(out string st);
		if (_outfits == null)
		{
			box.Children.Add(Label(st, Dim, 11));
			return box;
		}
		Grid g = new Grid();
		g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(82) });
		g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
		void AddRow(string label, ComboBox c)
		{
			Field(c);
			c.Margin = new Thickness(0, 1, 0, 1);
			g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
			TextBlock t = new TextBlock { Text = label, Foreground = HierarchyPanel.SecondaryBrush, FontSize = 11, VerticalAlignment = VerticalAlignment.Center };
			Grid.SetRow(t, g.RowDefinitions.Count - 1);
			Grid.SetRow(c, g.RowDefinitions.Count - 1);
			Grid.SetColumn(c, 1);
			g.Children.Add(t);
			g.Children.Add(c);
		}
		foreach (var kv in _outfits.Factions)
		{
			_czFac.Items.Add(new ComboBoxItem { Content = kv.Value, Tag = kv.Key });
		}
		_czSex.Items.Add(new ComboBoxItem { Content = "MALE", Tag = "m" });
		_czSex.Items.Add(new ComboBoxItem { Content = "FEMALE", Tag = "f" });
		AddRow("FACTION", _czFac);
		AddRow("SEX", _czSex);
		foreach (string cat in _outfits.Cats)
		{
			ComboBox c = new ComboBox();
			_czCat[cat] = c;
			AddRow(_outfits.CatLabel.TryGetValue(cat, out string? lb) ? lb : cat.ToUpperInvariant(), c);
			c.SelectionChanged += (_, _) => ComposeFromUi();
		}
		_czFac.SelectionChanged += (_, _) => FillOutfitRows(true);
		_czSex.SelectionChanged += (_, _) => FillOutfitRows(true);
		box.Children.Add(g);
		StackPanel bar = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 4, 0, 0) };
		bar.Children.Add(Btn("Defaults", () => FillOutfitRows(true), "The game's default row of every category"));
		bar.Children.Add(Btn("Show outfit", () => ComposeFromUi(), "Bake (or take from the cache) and show the picked outfit"));
		box.Children.Add(bar);
		box.Children.Add(_czStatus);
		_czStatus.Text = st;
		_czFilling = true;
		_czFac.SelectedIndex = 0;
		_czSex.SelectedIndex = 0;
		_czFilling = false;
		FillOutfitRows(false);
		return box;
	}

	private static string CzTag(ComboBox c) => (c.SelectedItem as ComboBoxItem)?.Tag as string ?? "";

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
			_czStatus.Text = "baking ... (next outfit queued)";
			return;
		}
		_czBusy = true;
		string name = $"{(_outfits.Factions.TryGetValue(fac, out string? fl) ? fl : fac)} {(sex == "f" ? "FEMALE" : "MALE")}: " +
			string.Join(", ", pick.Where(p => cats.ContainsKey(p.Key) && p.Value < cats[p.Key].Count && cats[p.Key][p.Value].Label != "NONE").Select(p => cats[p.Key][p.Value].Label.ToLowerInvariant()));
		_czStatus.Text = "baking outfit ...";
		_charInfo.Text = "baking " + name + " ...";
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
				string miss = "";
				if (r?.Meta != null)
				{
					int mp = r.Meta["missing_parts"]?.Count() ?? 0, mk = r.Meta["missing_paks"]?.Count() ?? 0, hid = r.Meta["hidden"]?.Count() ?? 0;
					miss = (hid > 0 ? $", {hid} part(s) hidden by the picks" : "") + (mp + mk > 0 ? $", MISSING {mk} pak(s) {mp} part(s): " +
						string.Join(" ", (r.Meta["missing_paks"] ?? new JArray()).Concat(r.Meta["missing_parts"] ?? new JArray()).Select(t => (string?)t).Take(4)) : "");
				}
				_czStatus.Text = r == null ? err : $"{(r.Cached ? "from cache" : "baked")} in {r.Ms / 1000.0:0.0} s, {tinted} part(s) coloured by material tint{(skinned > 0 ? $", {skinned} skin part(s) in the face's palette colour" : "")}{(hiddenDraw > 0 ? $", {hiddenDraw} glass / blended part(s) off" : "")}{miss}";
				if (req == _charReq)
				{
					int oldSex = LookSex();
					_composedLook = name;
					_composedSex = sex == "f" ? 1 : 0;
					_look = name;
					if (_looksList.SelectedItem != null)
					{
						_czFilling = true;
						_looksList.SelectedItem = null;
						_czFilling = false;
						_look = name;
					}
					if (oldSex != _composedSex)
					{
						_refillClips?.Invoke();
					}
					ApplyLook(req, name, r?.Skin, m, err, "");
					ComposeCount++;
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
		_tabs.SelectedIndex = 1;
		_czFilling = true;
		foreach (ComboBoxItem i in _czFac.Items)
		{
			if ((string)i.Tag == fac)
			{
				_czFac.SelectedItem = i;
			}
		}
		foreach (ComboBoxItem i in _czSex.Items)
		{
			if ((string)i.Tag == sex)
			{
				_czSex.SelectedItem = i;
			}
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

	public void SelectClip(string clip) => _clipList.SelectedItem = clip;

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
		_charInfo.Text = "loading " + look + " ...";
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
			Dispatcher.BeginInvoke(new Action(() => ApplyLook(req, look, skin, m, err, "")));
		});
	}

	private void ApplyLook(int req, string look, StagePoses.Skin? skin, SdkView.Model? m, string err, string extra)
	{
		if (req != _charReq)
		{
			return;
		}
		_skin = skin;
		_anim = null;
		if (m == null)
		{
			_charView.SetModel(null);
			_charInfo.Text = $"{look}: no skin" + (err.Length > 0 ? ": " + err : "");
			return;
		}
		_charView.SetModel(m);
		_charInfo.Text = $"{look}: {skin!.Parts.Count} parts, {m.Tris} triangles, {skin.VCount} vertices, {skin.JointCount} joints, {m.Parts.Count(p => p.Tex != null)} textured" + extra;
		FillParts(_charParts, _charView, m);
		string c = _pendingClip.Length > 0 ? _pendingClip : _clipList.SelectedItem is string sel && sel != "(bind pose)" ? sel : "";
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
			_charInfo.Text = $"{_look}: bind pose";
			return;
		}
		_charInfo.Text = $"{_look}: loading {clip} ...";
		int req = ++_charReq;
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
				if (req != _charReq || _charView.Current != m)
				{
					return;
				}
				_anim = a;
				if (a == null)
				{
					_charInfo.Text = $"{_look}: clip {clip} not found" + (err.Length > 0 ? ": " + err : "");
					return;
				}
				StagePoses.ClipInfo? ci = poses.FindClip(sex, clip);
				m.Animate = (t, v) => StagePoses.Pose(skin, a, FrameAt(a, t), v);
				_charView.Time = 0;
				_charView.Invalidate();
				_charInfo.Text = $"{_look}: {clip}   {a.Frames} frames at {a.Fps:0.#} fps ({a.Frames / Math.Max(1f, a.Fps):0.0} s){(a.Loop ? ", loop" : "")}   pack {ci?.Pack ?? "-"}";
			}));
		});
	}

	// ------------------------------------------------------------------ Sounds

	private ListBox? _bankList;
	private TextBox? _bankSearch;
	private readonly ListBox _waves = new ListBox();
	private readonly TextBlock _soundInfo = Label("", Dim);
	private int _soundReq;

	private UIElement BuildSounds()
	{
		List<string> banks = SdkSounds.BankNames(_gameMain);
		_bankSearch = new TextBox();
		_bankList = new ListBox();
		TextBlock note = Label(banks.Count > 0 ? $"{banks.Count} banks (banks.txt)" : "No banks.txt: set the game folder in the settings", Dim, 11);
		void Refill()
		{
			string q = _bankSearch.Text ?? "";
			_bankList.ItemsSource = banks.Where(b => Match(b, q)).ToList();
		}
		_bankSearch.TextChanged += (_, _) => Refill();
		_bankList.SelectionChanged += (_, _) =>
		{
			if (_bankList.SelectedItem is string b)
			{
				ShowBank(b);
			}
		};
		Refill();
		_waves.MouseDoubleClick += (_, _) => PlaySelected();
		Field(_waves);
		StackPanel bar = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 6) };
		bar.Children.Add(Btn("Play", PlaySelected, "Play the selected wave (double click works too)"));
		bar.Children.Add(Btn("Stop", () => _player.Stop()));
		bar.Children.Add(Btn("Open folder", () =>
		{
			if (_bankList.SelectedItem is string b)
			{
				string d = Path.Combine(SdkSounds.AudioDir, b);
				if (Directory.Exists(d))
				{
					System.Diagnostics.Process.Start("explorer.exe", d);
				}
			}
		}, "The decoded WAV files of this bank"));
		DockPanel right = new DockPanel { Margin = new Thickness(6) };
		DockPanel.SetDock(bar, Dock.Top);
		DockPanel.SetDock(_soundInfo, Dock.Top);
		right.Children.Add(bar);
		right.Children.Add(_soundInfo);
		TextBlock foot = Label("Waves as stored in the bank (decoded with vgmstream). The game mixes them per event with 3D, reverb and variation; this player does not.", Dim, 11);
		DockPanel.SetDock(foot, Dock.Bottom);
		right.Children.Add(foot);
		right.Children.Add(_waves);
		return Split(SearchList(_bankSearch, _bankList, note), right);
	}

	/// <summary>Self-test / scripting: select a weapon by id (the list shows every weapon first), a look + clip, a tab.</summary>
	public void SelectWeapon(string id)
	{
		WeaponRow? w = _weapons.FirstOrDefault(x => x.Id == id);
		if (w != null)
		{
			_tabs.SelectedIndex = 0;
			ShowWeapon(w, 0);
		}
	}

	public void SelectCharacter(string look, string clip)
	{
		_tabs.SelectedIndex = 1;
		_pendingClip = clip;
		_looksList.SelectedItem = look;   // refills the clip list and loads the look (SelectionChanged)
	}

	public void SelectTab(int i) => _tabs.SelectedIndex = i;

	private string _pendingClip = "";

	public void OpenBank(string bank)
	{
		_tabs.SelectedIndex = 2;
		if (_bankSearch != null && _bankList != null)
		{
			_bankSearch.Text = bank;
			_bankList.SelectedItem = bank;
			if (_bankList.SelectedItem == null)
			{
				ShowBank(bank);
			}
		}
	}

	private void ShowBank(string bank)
	{
		_waves.ItemsSource = null;
		_soundInfo.Text = $"{bank}: decoding ...";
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
				_soundInfo.Text = $"{bank}: {status}";
				_waves.ItemsSource = waves.Select(w => new ListBoxItem
				{
					Content = $"{w.Name}    {w.Seconds:0.00} s   {w.Channels} ch   {w.Rate} Hz",
					Tag = w,
					Foreground = HierarchyPanel.PrimaryBrush
				}).ToList();
			}));
		});
	}

	private void PlaySelected()
	{
		if (_waves.SelectedItem is ListBoxItem it && it.Tag is SdkSounds.Wave w)
		{
			_player.Stop();
			_player.Open(new Uri(w.Path));
			_player.Play();
		}
	}
}
