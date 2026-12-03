using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using TLOUSceneEditor.Core;
using TLOUSceneEditor.UI;
using TLOUSceneEditor.Unity;

namespace TLOUSceneEditor;

/// <summary>Open Map window: MP tab (every map used in multiplayer, now or earlier, as the build has it) and SP tab (the campaign by chapter and part,
/// opened as the game has it). An SP part is its own scene sp-&lt;part&gt;: raw levels from the game files, raw collision, the campaign's own characters, items, doors,
/// walk areas and climb edges. Saving writes maps-edit/sp-&lt;part&gt;/; MP maps and the build data are never touched.</summary>
public partial class MainWindow
{
	private sealed class SpContent
	{
		public string Key = "";
		public List<(string Src, List<NavMeshInfo> Nav)> Nav = new List<(string, List<NavMeshInfo>)>();
		public List<RegionTreeInfo> Regions = new List<RegionTreeInfo>();
		public FeatureDbInfo Features = new FeatureDbInfo();
		public (System.Numerics.Vector3 Pos, System.Numerics.Vector3 Forward)? Start;
	}

	private SpContent? _spContent;
	private (System.Numerics.Vector3 Pos, System.Numerics.Vector3 Forward)? _spStart;
	private string _spStartDone = "";
	private static bool _openMapSpTab;

	private static readonly Brush OmBg = OmBrush(0x1E, 0x1E, 0x1E), OmFg = OmBrush(0xF2, 0xF2, 0xF2), OmSub = OmBrush(0xD6, 0xD6, 0xD6), OmHead = OmBrush(0x8F, 0xC7, 0xFF);

	private static Brush OmBrush(byte r, byte g, byte b)
	{
		SolidColorBrush s = new SolidColorBrush(Color.FromRgb(r, g, b));
		s.Freeze();
		return s;
	}

	private sealed class OpenMapPick
	{
		public string? Pak;
		public SpCampaign.Part? Part;
		public bool Spawners, Far, Mine;
	}

	private void OpenMap_Click()
	{
		Window w = new Window { Owner = this, Title = "Open Map", Width = 1040, Height = 780, MinWidth = 760, MinHeight = 560, WindowStartupLocation = WindowStartupLocation.CenterOwner };
		WindowStyling.Apply(w);
		OmDarkTitle(w);
		OpenMapPick? pick = null;
		w.Content = BuildOpenMap(w, p =>
		{
			pick = p;
			w.DialogResult = true;
		}, out _);
		if (w.ShowDialog() != true || pick == null)
		{
			return;
		}
		if (pick.Part != null)
		{
			OpenSpPart(pick.Part, pick.Spawners, pick.Far, pick.Mine);
			return;
		}
		if (!PrepareFromSource(pick.Pak!))
		{
			return;
		}
		if (!File.Exists(pick.Pak))
		{
			ThemedMessageBox.Show(this, $"The map data of '{Path.GetFileNameWithoutExtension(pick.Pak)}' is not in this editor folder, and it could not be built here (the tools checkout is missing).", "Open Map");
			return;
		}
		OpenSceneFile(pick.Pak!);
	}

	private static ResourceDictionary? _omStyles;

	/// <summary>The window's own look: one set of sizes, corners and colours for every control in it.</summary>
	private static ResourceDictionary OmStyles => _omStyles ??= (ResourceDictionary)XamlReader.Parse("""
		<ResourceDictionary xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
			<SolidColorBrush x:Key="Accent" Color="#FF2F6FAF"/>
			<SolidColorBrush x:Key="AccentHot" Color="#FF3C82C8"/>
			<Style x:Key="Segment" TargetType="RadioButton">
				<Setter Property="Foreground" Value="#FFD0D0D0"/>
				<Setter Property="FontSize" Value="14"/>
				<Setter Property="FontWeight" Value="SemiBold"/>
				<Setter Property="Cursor" Value="Hand"/>
				<Setter Property="FocusVisualStyle" Value="{x:Null}"/>
				<Setter Property="Template">
					<Setter.Value>
						<ControlTemplate TargetType="RadioButton">
							<Border x:Name="b" Background="Transparent" CornerRadius="4" MinWidth="72">
								<ContentPresenter HorizontalAlignment="Center" VerticalAlignment="Center"><ContentPresenter.Resources><Style TargetType="TextBlock"/></ContentPresenter.Resources></ContentPresenter>
							</Border>
							<ControlTemplate.Triggers>
								<Trigger Property="IsMouseOver" Value="True"><Setter Property="Foreground" Value="White"/></Trigger>
								<Trigger Property="IsChecked" Value="True">
									<Setter TargetName="b" Property="Background" Value="{StaticResource Accent}"/>
									<Setter Property="Foreground" Value="White"/>
								</Trigger>
							</ControlTemplate.Triggers>
						</ControlTemplate>
					</Setter.Value>
				</Setter>
			</Style>
			<Style x:Key="Primary" TargetType="Button">
				<Setter Property="Foreground" Value="White"/>
				<Setter Property="Background" Value="{StaticResource Accent}"/>
				<Setter Property="FontSize" Value="13"/>
				<Setter Property="FontWeight" Value="SemiBold"/>
				<Setter Property="Height" Value="34"/>
				<Setter Property="MinWidth" Value="104"/>
				<Setter Property="Template">
					<Setter.Value>
						<ControlTemplate TargetType="Button">
							<Border x:Name="b" Background="{TemplateBinding Background}" CornerRadius="6" Padding="16,0">
								<ContentPresenter HorizontalAlignment="Center" VerticalAlignment="Center"><ContentPresenter.Resources><Style TargetType="TextBlock"/></ContentPresenter.Resources></ContentPresenter>
							</Border>
							<ControlTemplate.Triggers>
								<Trigger Property="IsMouseOver" Value="True"><Setter TargetName="b" Property="Background" Value="{StaticResource AccentHot}"/></Trigger>
								<Trigger Property="IsEnabled" Value="False"><Setter TargetName="b" Property="Opacity" Value="0.4"/></Trigger>
							</ControlTemplate.Triggers>
						</ControlTemplate>
					</Setter.Value>
				</Setter>
			</Style>
			<Style x:Key="Secondary" TargetType="Button">
				<Setter Property="Foreground" Value="#FFF2F2F2"/>
				<Setter Property="FontSize" Value="13"/>
				<Setter Property="Height" Value="34"/>
				<Setter Property="MinWidth" Value="104"/>
				<Setter Property="Template">
					<Setter.Value>
						<ControlTemplate TargetType="Button">
							<Border x:Name="b" Background="#FF333639" CornerRadius="6" Padding="16,0">
								<ContentPresenter HorizontalAlignment="Center" VerticalAlignment="Center"><ContentPresenter.Resources><Style TargetType="TextBlock"/></ContentPresenter.Resources></ContentPresenter>
							</Border>
							<ControlTemplate.Triggers>
								<Trigger Property="IsMouseOver" Value="True"><Setter TargetName="b" Property="Background" Value="#FF43474B"/></Trigger>
							</ControlTemplate.Triggers>
						</ControlTemplate>
					</Setter.Value>
				</Setter>
			</Style>
			<Style x:Key="Link" TargetType="Button">
				<Setter Property="Foreground" Value="#FF9CCBFF"/>
				<Setter Property="FontSize" Value="13"/>
				<Setter Property="Cursor" Value="Hand"/>
				<Setter Property="VerticalAlignment" Value="Center"/>
				<Setter Property="HorizontalAlignment" Value="Left"/>
				<Setter Property="Template">
					<Setter.Value>
						<ControlTemplate TargetType="Button">
							<Border Background="Transparent" Padding="0,6"><ContentPresenter><ContentPresenter.Resources><Style TargetType="TextBlock"/></ContentPresenter.Resources></ContentPresenter></Border>
							<ControlTemplate.Triggers>
								<Trigger Property="IsMouseOver" Value="True"><Setter Property="Foreground" Value="White"/></Trigger>
							</ControlTemplate.Triggers>
						</ControlTemplate>
					</Setter.Value>
				</Setter>
			</Style>
			<Style x:Key="CardItem" TargetType="ListBoxItem">
				<Setter Property="HorizontalContentAlignment" Value="Stretch"/>
				<Setter Property="FocusVisualStyle" Value="{x:Null}"/>
				<Setter Property="Cursor" Value="Hand"/>
				<Setter Property="Template">
					<Setter.Value>
						<ControlTemplate TargetType="ListBoxItem">
							<Border Padding="4" Background="Transparent">
								<Border x:Name="ring" BorderThickness="2" BorderBrush="Transparent" CornerRadius="8">
									<ContentPresenter/>
								</Border>
							</Border>
							<ControlTemplate.Triggers>
								<Trigger Property="IsMouseOver" Value="True"><Setter TargetName="ring" Property="BorderBrush" Value="#FF7C848C"/></Trigger>
								<Trigger Property="IsSelected" Value="True"><Setter TargetName="ring" Property="BorderBrush" Value="#FF5AA7F0"/></Trigger>
							</ControlTemplate.Triggers>
						</ControlTemplate>
					</Setter.Value>
				</Setter>
			</Style>
			<Style x:Key="RowItem" TargetType="ListBoxItem">
				<Setter Property="HorizontalContentAlignment" Value="Stretch"/>
				<Setter Property="FocusVisualStyle" Value="{x:Null}"/>
				<Setter Property="Template">
					<Setter.Value>
						<ControlTemplate TargetType="ListBoxItem">
							<Border x:Name="b" Background="Transparent" CornerRadius="6" Padding="12,7" Margin="0,0,4,2">
								<ContentPresenter/>
							</Border>
							<ControlTemplate.Triggers>
								<Trigger Property="IsMouseOver" Value="True"><Setter TargetName="b" Property="Background" Value="#FF2C2F33"/></Trigger>
								<Trigger Property="IsSelected" Value="True"><Setter TargetName="b" Property="Background" Value="{StaticResource Accent}"/></Trigger>
							</ControlTemplate.Triggers>
						</ControlTemplate>
					</Setter.Value>
				</Setter>
			</Style>
			<Style x:Key="HeadItem" TargetType="ListBoxItem">
				<Setter Property="IsEnabled" Value="False"/>
				<Setter Property="Focusable" Value="False"/>
				<Setter Property="Template">
					<Setter.Value>
						<ControlTemplate TargetType="ListBoxItem"><ContentPresenter/></ControlTemplate>
					</Setter.Value>
				</Setter>
			</Style>
			<Style x:Key="PlainList" TargetType="ListBox">
				<Setter Property="Template">
					<Setter.Value>
						<ControlTemplate TargetType="ListBox">
							<ScrollViewer Focusable="False" HorizontalScrollBarVisibility="Disabled" VerticalScrollBarVisibility="Auto" CanContentScroll="False"><ItemsPresenter/></ScrollViewer>
						</ControlTemplate>
					</Setter.Value>
				</Setter>
			</Style>
		</ResourceDictionary>
		""");

	private static Style OmStyle(string key) => (Style)OmStyles[key];

	[System.Runtime.InteropServices.DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(IntPtr h, int attr, ref int v, int size);

	/// <summary>Dark title bar, so the window is one colour.</summary>
	private static void OmDarkTitle(Window w) => w.SourceInitialized += (_, _) =>
	{
		int on = 1;
		DwmSetWindowAttribute(new WindowInteropHelper(w).Handle, 20, ref on, 4);
	};

	private static ListBoxItem OmHeader(string text) => new ListBoxItem
	{
		Style = OmStyle("HeadItem"),
		Content = new TextBlock { Text = text, FontWeight = FontWeights.SemiBold, FontSize = 14, Foreground = OmFg, Margin = new Thickness(6, 14, 0, 6) }
	};

	private static ListBoxItem OmRow(string title, string sub, object tag)
	{
		StackPanel p = new StackPanel();
		p.Children.Add(new TextBlock { Text = title, Foreground = OmFg, FontSize = 14, TextTrimming = TextTrimming.CharacterEllipsis });
		if (sub.Length > 0)
		{
			p.Children.Add(new TextBlock { Text = sub, Foreground = OmSub, FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 2, 0, 0) });
		}
		return new ListBoxItem { Style = OmStyle("RowItem"), Content = p, Tag = tag };
	}

	private static readonly FontFamily OmFont = new FontFamily("Bahnschrift, Segoe UI");
	private static readonly Dictionary<string, BitmapSource> _omPics = new Dictionary<string, BitmapSource>(StringComparer.OrdinalIgnoreCase);

	private static LinearGradientBrush OmShade()
	{
		LinearGradientBrush g = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(0, 1) };
		g.GradientStops.Add(new GradientStop(Color.FromArgb(0xB0, 0, 0, 0), 0.0));
		g.GradientStops.Add(new GradientStop(Color.FromArgb(0x10, 0, 0, 0), 0.5));
		g.GradientStops.Add(new GradientStop(Color.FromArgb(0xC8, 0, 0, 0), 1.0));
		g.Freeze();
		return g;
	}

	/// <summary>A picture card: name top left, two small texts at the bottom. The picture arrives later (OmPicture), until then the card is dark.</summary>
	private static (Border Card, Border Pic, TextBlock Title, TextBlock Left, TextBlock Right) OmCard(string title, string left, string right, double height)
	{
		TextBlock T(string t, double size, HorizontalAlignment h, VerticalAlignment v) => new TextBlock { Text = t, FontFamily = OmFont, FontSize = size, Foreground = Brushes.White, HorizontalAlignment = h, VerticalAlignment = v, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(12, 9, 12, 9) };
		CornerRadius round = new CornerRadius(6);
		Border pic = new Border { Background = OmBrush(0x2A, 0x2E, 0x32), CornerRadius = round };
		TextBlock name = T(title.ToUpperInvariant(), 17, HorizontalAlignment.Left, VerticalAlignment.Top), l = T(left, 13, HorizontalAlignment.Left, VerticalAlignment.Bottom), r = T(right, 13, HorizontalAlignment.Right, VerticalAlignment.Bottom);
		Grid g = new Grid { Height = height };
		g.Children.Add(pic);
		g.Children.Add(new Border { Background = OmShade(), CornerRadius = round });
		g.Children.Add(name);
		g.Children.Add(l);
		g.Children.Add(r);
		return (new Border { Child = g }, pic, name, l, r);
	}

	private static ListBoxItem OmCardItem(Border card, object tag) => new ListBoxItem { Style = OmStyle("CardItem"), Content = card, Tag = tag };

	private static void OmSetPicture(Border pic, BitmapSource? b)
	{
		if (b != null)
		{
			ImageBrush br = new ImageBrush(b) { Stretch = Stretch.UniformToFill, AlignmentY = AlignmentY.Center };
			br.Freeze();
			pic.Background = br;
		}
	}

	/// <summary>Loads a picture file on a worker and puts it on the card.</summary>
	private void OmPicture(Border pic, string id, Func<string?> file)
	{
		if (_omPics.TryGetValue(id, out BitmapSource? have))
		{
			OmSetPicture(pic, have);
			return;
		}
		Task.Run(() =>
		{
			string? f = file();
			if (f == null || !File.Exists(f))
			{
				return null;
			}
			BitmapImage b = new BitmapImage();
			b.BeginInit();
			b.CacheOption = BitmapCacheOption.OnLoad;
			b.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
			b.UriSource = new Uri(f);
			b.DecodePixelWidth = 640;
			b.EndInit();
			b.Freeze();
			return (BitmapSource)b;
		}).ContinueWith(t => Dispatcher.BeginInvoke((Action)(() =>
		{
			if (t.IsFaulted)
			{
				Log.Warn($"picture {id}: {t.Exception!.GetBaseException().Message}");
			}
			else if (t.Result != null)
			{
				_omPics[id] = t.Result;
				OmSetPicture(pic, t.Result);
			}
		})));
	}

	private void OmChapterPicture(Border pic, int chapter)
	{
		if (chapter > 0)
		{
			string main = _settings.GameDirectoryMain;
			OmPicture(pic, "chapter-" + chapter, () => SpCampaign.ChapterPicture(main, chapter));
		}
	}

	/// <summary>Picture of one opened part (taken by the editor when the part was open), null = none yet.</summary>
	private static string PartPicture(string root, SpCampaign.Part p) => Path.Combine(root, p.Key, "preview.jpg");

	private static ListBox OmList() => new ListBox { Style = OmStyle("PlainList"), Foreground = OmFg };

	private static CheckBox OmCheck(string text, bool on) => new CheckBox { Content = text, Foreground = OmFg, IsChecked = on, FontSize = 13, Margin = new Thickness(0, 4, 0, 4) };

	/// <summary>The window's content. setTab(true) shows SP (also used by the self-test).</summary>
	private FrameworkElement BuildOpenMap(Window w, Action<OpenMapPick> choose, out Action<bool> setTab)
	{
		string root = MapsEditRoot;
		bool sp = _openMapSpTab;
		TextBox search = new TextBox { Padding = new Thickness(8, 0, 8, 0), FontSize = 14, Height = 36, VerticalContentAlignment = VerticalAlignment.Center };
		TextBlock hint = new TextBlock { IsHitTestVisible = false, Foreground = OmSub, Margin = new Thickness(12, 0, 0, 0), FontSize = 14, VerticalAlignment = VerticalAlignment.Center };
		Grid searchBox = new Grid { Margin = new Thickness(16, 0, 0, 0) };
		searchBox.Children.Add(search);
		searchBox.Children.Add(hint);

		RadioButton tabMp = new RadioButton { Content = "MP", Style = OmStyle("Segment"), GroupName = "omtab", ToolTip = "Every map used in multiplayer, now or earlier, as the current build has it" };
		RadioButton tabSp = new RadioButton { Content = "SP", Style = OmStyle("Segment"), GroupName = "omtab", ToolTip = "The campaign, as the game has it. Saving writes your own copy, MP maps never change." };
		UniformGrid segments = new UniformGrid { Rows = 1 };
		segments.Children.Add(tabMp);
		segments.Children.Add(tabSp);
		Border segment = new Border { Background = OmBrush(0x2C, 0x2F, 0x33), CornerRadius = new CornerRadius(6), Padding = new Thickness(3), Height = 36, Child = segments };
		DockPanel top = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
		DockPanel.SetDock(segment, Dock.Left);
		top.Children.Add(segment);
		top.Children.Add(searchBox);

		// ---- MP
		ListBox mp = OmList();
		mp.Margin = new Thickness(-6, 0, -6, 0);
		mp.ItemsPanel = new ItemsPanelTemplate(new FrameworkElementFactory(typeof(WrapPanel)));
		List<ListBoxItem> mpHeads = new List<ListBoxItem>(), mpCards = new List<ListBoxItem>();
		void SizeMp()
		{
			double inner = Math.Max(300, mp.ActualWidth - 20);
			int cols = Math.Max(1, (int)(inner / 280));
			foreach (ListBoxItem h in mpHeads)
			{
				h.Width = inner;
			}
			foreach (ListBoxItem c in mpCards)
			{
				c.Width = Math.Floor(inner / cols);
			}
		}
		mp.SizeChanged += (_, _) => SizeMp();
		List<SpCampaign.MpMap> known = SpCampaign.MpMaps();
		void FillMp()
		{
			mp.Items.Clear();
			mpHeads.Clear();
			mpCards.Clear();
			List<(string Key, string Name, string Group, string Pak)> rows = known.Select(m => (m.Key, m.Name, m.Group, Path.Combine(root, m.Key, m.Key + ".pak"))).ToList();
			if (Directory.Exists(root))
			{
				foreach (string d in Directory.GetDirectories(root).OrderBy(x => MenuStage.IsStageKey(Path.GetFileName(x)) ? 0 : 1).ThenBy(x => x, StringComparer.OrdinalIgnoreCase))
				{
					string key = Path.GetFileName(d);
					string pak = Path.Combine(d, key + ".pak");
					if (File.Exists(pak) && !SpCampaign.IsKey(key) && !rows.Any(r => string.Equals(r.Key, key, StringComparison.OrdinalIgnoreCase)))
					{
						rows.Add((key, MenuStage.IsStageKey(key) ? "Menu stage " + key.Substring(5).ToUpperInvariant() : key, MenuStage.IsStageKey(key) ? "Menu stages" : "Other scenes", pak));
					}
				}
			}
			string q = search.Text.Trim();
			string group = "";
			foreach (var r in rows.Where(r => q.Length == 0 || r.Name.Contains(q, StringComparison.OrdinalIgnoreCase) || r.Key.Contains(q, StringComparison.OrdinalIgnoreCase)))
			{
				if (r.Group != group)
				{
					mpHeads.Add(OmHeader(group = r.Group));
					mp.Items.Add(mpHeads[^1]);
				}
				string g = Path.Combine(root, r.Key, "geometry");
				int n = Directory.Exists(g) ? Directory.GetFiles(g, "*.pak").Length : 0;
				string state = !File.Exists(r.Pak) ? "built when opened" : n > 0 ? n + " levels" : "read when opened";
				var card = OmCard(r.Name, state, "", 112);
				card.Card.ToolTip = r.Key;
				OmPicture(card.Pic, "mp-" + r.Key, () => SpCampaign.MpPicture(r.Key));
				mpCards.Add(OmCardItem(card.Card, r.Pak));
				mp.Items.Add(mpCards[^1]);
			}
			if (mp.Items.Count == 0)
			{
				mpHeads.Add(OmHeader($"No map matches \"{q}\"."));
				mp.Items.Add(mpHeads[^1]);
			}
			SizeMp();
		}

		// ---- SP
		ListBox chapters = OmList(), parts = OmList();
		List<SpCampaign.Chapter> all = SpCampaign.Chapters;
		var banner = OmCard("", "", "", 150);
		banner.Title.FontSize = 22;
		banner.Left.FontSize = 14;
		chapters.Margin = new Thickness(-6, 0, 0, 0);
		string shown = "";
		TextBlock info = new TextBlock { Foreground = OmFg, TextWrapping = TextWrapping.Wrap, FontSize = 13, Margin = new Thickness(0, 10, 0, 8) };
		CheckBox cbSpawn = OmCheck("Characters, items, doors and props", true);
		cbSpawn.ToolTip = "Show what the campaign places in this part";
		CheckBox cbFar = OmCheck("Far-away copies of the levels", false);
		cbFar.ToolTip = "The -low / -mid / -wide levels. They overlap the real ones.";
		CheckBox cbMine = OmCheck("Objects of my saved copy", true);
		cbMine.Visibility = Visibility.Collapsed;
		Button free = new Button { Style = OmStyle("Link"), ToolTip = "Deletes the campaign levels read so far. They are read from your game again when needed." };
		SpCampaign.Part? Sel() => (parts.SelectedItem as ListBoxItem)?.Tag as SpCampaign.Part;
		void FreeLabel()
		{
			long b = SpCampaign.CacheBytes(root);
			free.Content = $"Free {b >> 20} MB of disk space";
			free.Visibility = sp && b > 0 ? Visibility.Visible : Visibility.Collapsed;
		}
		void ShowInfo()
		{
			SpCampaign.Part? p = Sel();
			cbMine.Visibility = p != null && File.Exists(Path.Combine(root, p.Key, p.Key + ".pak")) ? Visibility.Visible : Visibility.Collapsed;
			if (p == null)
			{
				info.Text = all.Count == 0 ? "resources\\sp-campaign.json is missing next to the editor." : "Choose a chapter, then a part.";
				return;
			}
			string own = PartPicture(root, p);
			string id = File.Exists(own) ? "part-" + p.Key + File.GetLastWriteTimeUtc(own).Ticks : "chapter-" + p.N;
			if (shown != id)
			{
				shown = id;
				banner.Pic.Background = OmBrush(0x14, 0x18, 0x1C);
				if (File.Exists(own))
				{
					OmPicture(banner.Pic, id, () => own);
				}
				else
				{
					OmChapterPicture(banner.Pic, p.N);
				}
			}
			banner.Title.Text = p.Chapter.ToUpperInvariant();
			banner.Left.Text = p.Title;
			var k = SpCampaign.Paks(p);
			long miss = k.Geo.Concat(k.Phys).Concat(k.Ingame).Where(x => SpCampaign.Cached(root, x) == null).Sum(x => x.Size);
			banner.Right.Text = p.Area;
			info.Text = $"{k.Geo.Count} levels, {k.Geo.Sum(x => x.Size) >> 20} MB. " + (miss > 0 ? $"First time: {Math.Max(1, miss >> 20)} MB is read from your game." : "Ready to open.");
			info.ToolTip = "Level set " + p.Set + "\n" + string.Join("\n", k.Geo.Select(x => x.Name));
		}
		free.Click += (_, _) =>
		{
			try
			{
				SpCampaign.FreeCache(root, _sceneKey);
				Log.Info("SP cache removed (the levels are read from the game again when a part is opened).");
			}
			catch (Exception ex)
			{
				Log.Warn("SP cache: " + ex.Message);
			}
			FreeLabel();
			ShowInfo();
		};
		static string Sub(SpCampaign.Part p) => p.Steps[0] + (p.Steps.Count > 1 ? $"  +{p.Steps.Count - 1} more" : "");
		void FillParts()
		{
			parts.Items.Clear();
			string q = search.Text.Trim(), dash = q.Replace(' ', '-');
			if (q.Length > 0)
			{
				bool Match(SpCampaign.Part p) => p.Title.Contains(q, StringComparison.OrdinalIgnoreCase) || p.Chapter.Contains(q, StringComparison.OrdinalIgnoreCase) || p.Area.Contains(q, StringComparison.OrdinalIgnoreCase)
					|| p.Steps.Any(s => s.Contains(dash, StringComparison.OrdinalIgnoreCase)) || SpCampaign.Levels(p).Any(l => l.Contains(dash, StringComparison.OrdinalIgnoreCase));
				string head = "";
				foreach (SpCampaign.Part p in all.SelectMany(c => c.Parts).Where(Match).Take(200))
				{
					if (head != p.Chapter)
					{
						parts.Items.Add(OmHeader(head = p.Chapter));
					}
					parts.Items.Add(OmRow(p.Title, Sub(p), p));
				}
			}
			else if ((chapters.SelectedItem as ListBoxItem)?.Tag is SpCampaign.Chapter c)
			{
				int n = 1;
				foreach (SpCampaign.Part p in c.Parts)
				{
					parts.Items.Add(OmRow($"{n++}.  {p.Title}", Sub(p), p));
				}
			}
			if (parts.Items.Count == 0)
			{
				parts.Items.Add(OmHeader(q.Length > 0 ? $"No part matches \"{q}\"." : "Choose a chapter."));
			}
			parts.SelectedItem = parts.Items.OfType<ListBoxItem>().FirstOrDefault(x => x.Tag is SpCampaign.Part);
			ShowInfo();
		}
		string area = "";
		foreach (SpCampaign.Chapter c in all)
		{
			if (c.Area != area)
			{
				chapters.Items.Add(OmHeader(area = c.Area));
			}
			var card = OmCard(c.Title, c.Parts.Count == 1 ? "1 part" : $"{c.Parts.Count} parts", "", 92);
			OmChapterPicture(card.Pic, c.N);
			chapters.Items.Add(OmCardItem(card.Card, c));
		}
		chapters.SelectionChanged += (_, _) =>
		{
			if (chapters.SelectedItem == null)
			{
				return;
			}
			if (search.Text.Length > 0)
			{
				search.Text = "";      // refreshes through TextChanged
			}
			else
			{
				FillParts();
			}
		};
		parts.SelectionChanged += (_, _) => ShowInfo();
		Grid spPage = new Grid();
		spPage.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(2, GridUnitType.Star) });
		spPage.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(16) });
		spPage.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(3, GridUnitType.Star) });
		StackPanel spOptions = new StackPanel { Margin = new Thickness(0, 10, 0, 0) };
		foreach (UIElement e in new UIElement[] { cbSpawn, cbFar, cbMine })
		{
			spOptions.Children.Add(e);
		}
		DockPanel right = new DockPanel { Margin = new Thickness(0, 6, 0, 0) };
		DockPanel.SetDock(banner.Card, Dock.Top);
		DockPanel.SetDock(info, Dock.Top);
		DockPanel.SetDock(spOptions, Dock.Bottom);
		right.Children.Add(banner.Card);
		right.Children.Add(info);
		right.Children.Add(spOptions);
		right.Children.Add(parts);
		Grid.SetColumn(right, 2);
		spPage.Children.Add(chapters);
		spPage.Children.Add(right);

		// ---- frame
		Button open = new Button { Content = "Open", Style = OmStyle("Primary"), Margin = new Thickness(8, 0, 0, 0), IsDefault = true };
		Button browse = new Button { Content = "Open a .pak file...", Style = OmStyle("Link") };
		Button cancel = new Button { Content = "Cancel", Style = OmStyle("Secondary"), IsCancel = true };
		void Go()
		{
			if (sp)
			{
				if (Sel() is SpCampaign.Part p)
				{
					choose(new OpenMapPick { Part = p, Spawners = cbSpawn.IsChecked == true, Far = cbFar.IsChecked == true, Mine = cbMine.Visibility == Visibility.Visible && cbMine.IsChecked == true });
				}
			}
			else if ((mp.SelectedItem as ListBoxItem)?.Tag is string pak)
			{
				choose(new OpenMapPick { Pak = pak });
			}
		}
		open.Click += (_, _) => Go();
		mp.MouseDoubleClick += (_, _) => Go();
		parts.MouseDoubleClick += (_, _) => Go();
		browse.Click += (_, _) =>
		{
			OpenFileDialog d = new OpenFileDialog { Title = "Open scene file", Filter = "Naughty Dog Package (*.pak)|*.pak", InitialDirectory = Directory.Exists(root) ? root : "" };
			if (d.ShowDialog(w) == true)
			{
				choose(new OpenMapPick { Pak = d.FileName });
			}
		};
		DockPanel bar = new DockPanel { LastChildFill = false };
		foreach (Button b in new[] { open, cancel })
		{
			DockPanel.SetDock(b, Dock.Right);
			bar.Children.Add(b);
		}
		bar.Children.Add(browse);
		bar.Children.Add(free);
		Border footer = new Border { BorderBrush = OmBrush(0x3A, 0x3E, 0x42), BorderThickness = new Thickness(0, 1, 0, 0), Padding = new Thickness(0, 12, 0, 0), Margin = new Thickness(0, 12, 0, 0), Child = bar };
		void CanOpen() => open.IsEnabled = sp ? Sel() != null : (mp.SelectedItem as ListBoxItem)?.Tag is string;
		mp.SelectionChanged += (_, _) => CanOpen();
		parts.SelectionChanged += (_, _) => CanOpen();
		ContentControl page = new ContentControl { Focusable = false };
		void Refresh()
		{
			hint.Visibility = search.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
			FreeLabel();
			if (!sp)
			{
				FillMp();
				CanOpen();
				return;
			}
			if (search.Text.Length > 0 || chapters.SelectedItem != null)
			{
				if (search.Text.Length > 0)
				{
					chapters.SelectedItem = null;
				}
				FillParts();
			}
			else
			{
				chapters.SelectedItem = chapters.Items.OfType<ListBoxItem>().FirstOrDefault(x => x.Tag is SpCampaign.Chapter);
			}
			CanOpen();
		}
		void Tab(bool toSp)
		{
			sp = _openMapSpTab = toSp;
			(toSp ? tabSp : tabMp).IsChecked = true;
			hint.Text = toSp ? "Search chapters, parts and levels" : "Search maps";
			browse.Visibility = toSp ? Visibility.Collapsed : Visibility.Visible;
			page.Content = toSp ? spPage : mp;
			Refresh();
		}
		search.TextChanged += (_, _) => Refresh();
		tabMp.Checked += (_, _) => { if (sp) Tab(false); };
		tabSp.Checked += (_, _) => { if (!sp) Tab(true); };
		DockPanel dp = new DockPanel { Margin = new Thickness(20, 16, 20, 16) };
		DockPanel.SetDock(top, Dock.Top);
		DockPanel.SetDock(footer, Dock.Bottom);
		dp.Children.Add(top);
		dp.Children.Add(footer);
		dp.Children.Add(page);
		Tab(sp);
		setTab = Tab;
		return dp;
	}

	// ------------------------------------------------------------------ opening an SP part

	private bool IsSpScene => SpCampaign.IsKey(_sceneKey);

	private void OpenSpPart(SpCampaign.Part part, bool spawners, bool far, bool mine)
	{
		if (!_settings.GameDirectoryIsValid && SpCampaign.Paks(part).Geo.Any(x => SpCampaign.Cached(MapsEditRoot, x) == null))
		{
			ThemedMessageBox.Show(this, "The campaign levels are read from your game. Set the game folder in the preferences first.", "Open Map");
			return;
		}
		CancellationTokenSource stop = new CancellationTokenSource();
		TextBlock text = new TextBlock { Foreground = OmFg, Margin = new Thickness(14, 14, 14, 8), Text = "Reading the campaign levels from your game files..." };
		ProgressBar bar = new ProgressBar { Height = 16, Margin = new Thickness(14, 0, 14, 12), Maximum = 1 };
		Button cancel = new Button { Content = "Cancel", Padding = new Thickness(14, 4, 14, 4), HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 0, 14, 12), IsCancel = true };
		StackPanel body = new StackPanel();
		body.Children.Add(text);
		body.Children.Add(bar);
		body.Children.Add(cancel);
		Window w = new Window { Owner = this, Title = "Open " + part.Chapter, Width = 460, SizeToContent = SizeToContent.Height, ResizeMode = ResizeMode.NoResize, WindowStartupLocation = WindowStartupLocation.CenterOwner, Content = body };
		WindowStyling.Apply(w);
		bool closed = false;
		w.Closed += (_, _) =>
		{
			closed = true;
			stop.Cancel();
		};
		SpContent? content = null;
		Exception? err = null;
		w.Loaded += async (_, _) =>
		{
			try
			{
				content = await PrepareSpPart(part, spawners, far, (n, f) => Dispatcher.BeginInvoke((Action)(() =>
				{
					bar.Value = f;
					if (n.Length > 0)
					{
						text.Text = "Reading " + n;
					}
				})), stop.Token);
			}
			catch (Exception ex)
			{
				err = ex;
			}
			if (!closed)
			{
				w.Close();
			}
		};
		w.ShowDialog();
		if (err is not null and not OperationCanceledException)
		{
			Log.Error("SP part " + part.Set + ": " + err);
			ThemedMessageBox.Show(this, err.Message, "Open Map");
		}
		else if (content != null)
		{
			ShowSpPart(part, content, mine);
		}
	}

	/// <summary>Worker: extract, fill the part's folder, read the spawner paks into sp-reference.json + walk areas / regions / climb edges.</summary>
	private Task<SpContent> PrepareSpPart(SpCampaign.Part part, bool spawners, bool far, Action<string, double> progress, CancellationToken stop)
	{
		string root = MapsEditRoot, main = _settings.GameDirectoryMain;
		return Task.Run(() =>
		{
			var k = SpCampaign.Paks(part);
			List<SpCampaign.Pak> geo = far ? k.Geo.Concat(k.Far).ToList() : k.Geo;
			List<SpCampaign.Pak> ingame = spawners ? k.Ingame : new List<SpCampaign.Pak>();
			List<string> bad = SpCampaign.Extract(root, main, geo.Concat(k.Phys).Concat(ingame).GroupBy(x => x.Name).Select(g => g.First()), progress, stop);
			if (bad.Count > 0)
			{
				Log.Warn($"SP part {part.Set}: {bad.Count} pak(s) not in this game's archives: " + string.Join(", ", bad.Take(10)));
			}
			string dir = Path.Combine(root, part.Key);
			SpCampaign.Fill(root, Path.Combine(dir, "geometry"), geo);
			SpCampaign.Fill(root, Path.Combine(dir, "phys"), k.Phys);
			if (Directory.GetFiles(Path.Combine(dir, "geometry"), "*.pak").Length == 0)
			{
				throw new IOException("None of the levels of this part were found in the game folder.");
			}
			File.WriteAllText(Path.Combine(dir, "part.json"), new JObject { ["area"] = part.Area, ["chapter"] = part.Chapter, ["title"] = part.Title, ["set"] = part.Set, ["steps"] = new JArray(part.Steps) }.ToString());
			SpContent c = new SpContent { Key = part.Key };
			JArray rows = new JArray();
			int best = 0;
			int n = 0;
			foreach (SpCampaign.Pak p in ingame)
			{
				stop.ThrowIfCancellationRequested();
				progress(p.Name, n++ / (double)ingame.Count);
				string? f = SpCampaign.Cached(root, p);
				if (f == null)
				{
					continue;
				}
				PackageContent? pc;
				try
				{
					pc = PackageReader.ParsePackage(File.ReadAllBytes(f));
				}
				catch (Exception ex)
				{
					Log.Warn($"SP spawners of {p.Name}: {ex.Message}");
					continue;
				}
				if (pc == null)
				{
					continue;
				}
				string level = p.Name.Substring(0, p.Name.Length - "-ingame".Length);
				foreach (Spawner s in pc.Spawners ?? new List<Spawner>())
				{
					string cat = SpCampaign.Category(s);
					if (cat == "emitter")
					{
						continue;
					}
					System.Numerics.Quaternion q = s.EffectiveRotationQuaternion;
					int fit = StartFit(part, s.SpawnerName ?? "");
					if (fit > best)
					{
						best = fit;
						c.Start = (s.Position, MenuStage.Forward(q));
					}
					rows.Add(new JObject
					{
						["level"] = level, ["name"] = s.SpawnerName, ["type"] = s.ProcessType.ToString(), ["art"] = s.ArtGroup ?? "",
						["pos"] = new JArray(s.Position.X, s.Position.Y, s.Position.Z), ["quat"] = new JArray(q.X, q.Y, q.Z, q.W), ["cat"] = cat, ["removed"] = null
					});
				}
				if (pc.NavMeshes is { Count: > 0 })
				{
					c.Nav.Add((p.Name, pc.NavMeshes));
				}
				if (pc.RegionTree != null)
				{
					c.Regions.Add(pc.RegionTree);
				}
				if (pc.FeatureDb != null)
				{
					c.Features.Edges.AddRange(pc.FeatureDb.Edges);
					c.Features.Posts.AddRange(pc.FeatureDb.Posts);
					c.Features.Outlines.AddRange(pc.FeatureDb.Outlines);
				}
			}
			File.WriteAllText(Path.Combine(dir, "sp-reference.json"), new JObject { ["key"] = part.Key, ["spawners"] = rows }.ToString(Formatting.None));
			return c;
		}, stop);
	}

	private void ShowSpPart(SpCampaign.Part part, SpContent c, bool mine)
	{
		foreach (string cat in new[] { "pickup", "chest", "door", "object", "character" })
		{
			_spShown.Add(cat);
		}
		_spContent = c;
		_spStart = c.Start;
		_spStartDone = "";
		OpenSceneFile(Path.Combine(MapsEditRoot, part.Key, part.Key + ".pak"), mine);
		if (string.Equals(_sceneKey, part.Key, StringComparison.OrdinalIgnoreCase))
		{
			_srcInfo = $"campaign, {part.Chapter}: {part.Title}";
			UpdateTitle();
			FrameSpStart();        // now, not when the last level is in: the part is looked at while it loads
			QueuePartPicture(part.Key);
		}
	}

	/// <summary>How well a spawner marks the place the part starts at: the checkpoints and companion starts (cp- / continue- / c- / ch-) whose name shares the most words with the part. 0 = not one.</summary>
	private static int StartFit(SpCampaign.Part part, string name)
	{
		string[] kinds = { "ch-", "c-", "continue-", "cp-" };
		int kind = Array.FindIndex(kinds, k => name.StartsWith(k, StringComparison.Ordinal)) + 1;
		if (kind == 0)
		{
			return 0;
		}
		HashSet<string> words = new HashSet<string>(name.Split('-').Skip(1), StringComparer.Ordinal);
		string[] Words(string t) => t.Split('-').Where(x => x.Length > 1 && x != "tsk").ToArray();
		int own = Words(part.Set).Count(words.Contains), step = part.Steps.Count > 0 ? Words(part.Steps[0]).Count(words.Contains) : 0;
		if (own + step == 0)
		{
			return 0;
		}
		// same words: the fewest other words, then the first of its row (cp-x-1 before cp-x-2)
		int first = name.EndsWith("-1", StringComparison.Ordinal) ? 1 : 0;
		return (own + step) * 10000 - words.Count * 100 + first * 10 + kind + 5000;
	}

	/// <summary>An SP part opens at the place it starts, once; false = frame the whole scene.</summary>
	private bool FrameSpStart()
	{
		if (!IsSpScene || _viewport == null || _spStart is not { } at)
		{
			return false;
		}
		if (_spStartDone != _sceneKey)
		{
			_spStartDone = _sceneKey!;
			System.Numerics.Vector3 f = new System.Numerics.Vector3(at.Forward.X, 0f, at.Forward.Z);
			f = f.LengthSquared() > 0.01f ? System.Numerics.Vector3.Normalize(f) : System.Numerics.Vector3.UnitZ;
			System.Numerics.Vector3 eye = at.Pos - f * 5f + new System.Numerics.Vector3(0f, 2.6f, 0f);
			_viewport.CameraController.PlaceAt(new Egodystonic.TinyFFR.Location(eye.X, eye.Y, eye.Z), f + new System.Numerics.Vector3(0f, -0.15f, 0f));
		}
		return true;
	}

	/// <summary>After the import queue of an SP part: the campaign's own walk areas, regions and climb edges.</summary>
	private void ApplySpContent()
	{
		SpContent? c = _spContent;
		_spContent = null;
		if (c == null || !string.Equals(c.Key, _sceneKey, StringComparison.OrdinalIgnoreCase))
		{
			return;
		}
		try
		{
			RunWithTicksSuspended(delegate
			{
				foreach (var (src, nav) in c.Nav)
				{
					_navDoc.Append(nav, src);
				}
				foreach (RegionTreeInfo r in c.Regions)
				{
					_regionDoc.Merge(r);
				}
				if (!c.Features.IsEmpty)
				{
					_featureDoc.Load(c.Features);
				}
			});
			Log.Info($"SP part {c.Key}: {_navDoc.Meshes.Count} walk areas, {c.Regions.Sum(r => r.Regions.Count)} regions, {c.Features.Edges.Count} climb edges, as the game has them.");
		}
		catch (Exception ex)
		{
			Log.Warn("SP part content: " + ex);
		}
	}

	/// <summary>Where an SP scene keeps its edit lists (never the build's tools/maps/data).</summary>
	private string SpEditRoot()
	{
		string r = Path.Combine(MapsEditRoot, _sceneKey!, "edits");
		Directory.CreateDirectory(Path.Combine(r, "tools", "maps", "data"));
		return r;
	}
}
