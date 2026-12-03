using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using AvalonDock;
using Egodystonic.TinyFFR.World;
using TLOUSceneEditor.Core;
using TLOUSceneEditor.Unity;
using TLOUSceneEditor.Viewport;
using U =TLOUSceneEditor.Unity.UnityLook;

namespace TLOUSceneEditor;

/// <summary>
/// Unity 6 look: main toolbar (12 mark + name, map / art groups / package on the left, Save / Map check / Frame in the centre, view toggles
/// and Layout on the right), Unity tab strips on the dock panes, a Windows style menu bar, the dark status bar, and the Scene view's tool strip
/// and Place panel as floating overlays.
/// </summary>
public partial class MainWindow
{
	private Button? _navBtn, _regionsBtn, _climbBtn, _pivotBtn, _hiddenBtn;
	private TextBox? _snapField;
	private SceneOverlayPanel? _toolsOverlay, _placeOverlay;
	private FrameworkElement? _placePanel;
	private StackPanel? _placeRows;
	private TextBlock? _placeHint;
	private bool _placeCollapsed;
	private readonly Dictionary<Button, string> _placeLabels = new Dictionary<Button, string>();

	// ------------------------------------------------------------------ dock

	private void ApplyDockLook()
	{
		if (_dock == null)
		{
			return;
		}
		try
		{
			_dock.Background = U.B(U.AppBar);
			_dock.Foreground = U.B(U.Text);
			_dock.AnchorablePaneControlStyle = U.AnchorablePaneStyle();
			_dock.DocumentPaneControlStyle = U.DocumentPaneStyle();
			DataTemplate header = U.TabHeaderTemplate();
			_dock.AnchorableHeaderTemplate = header;
			_dock.DocumentHeaderTemplate = header;
			_dock.GridSplitterWidth = 3;
			_dock.GridSplitterHeight = 3;
			_dock.Resources[typeof(AvalonDock.Controls.AnchorablePaneTitle)] = U.HiddenCaptionStyle();
			_dock.Resources[typeof(AvalonDock.Controls.LayoutGridResizerControl)] = U.ResizerStyle();
			void K(string id, Color c) => _dock.Resources[new ComponentResourceKey(typeof(AvalonDock.Themes.VS2013.Themes.ResourceKeys), id)] = U.B(c);
			K("PanelBorderBrush", U.AppBar);
			K("Background", U.AppBar);
			K("TabBackground", U.Panel);
			K("ToolWindowTabSelectedActiveBackground", U.Panel);
			K("ToolWindowTabSelectedInactiveBackground", U.Panel);
			K("FloatingToolWindowBackground", U.Panel);
			K("FloatingToolWindowBorder", U.AppBar);
			K("FloatingDocumentWindowBackground", U.Panel);
			K("FloatingDocumentWindowBorder", U.AppBar);
			K("ToolWindowCaptionActiveBackground", U.AppBar);
			K("ToolWindowCaptionInactiveBackground", U.AppBar);
			K("DocumentWellTabSelectedActiveBackground", U.Panel);
			K("DocumentWellTabSelectedInactiveBackground", U.Panel);
			K("DocumentWellTabUnselectedBackground", U.AppBar);
			K("AutoHideTabDefaultBackground", U.AppBar);
			K("AutoHideTabDefaultBorder", U.AppBar);
			K("NavigatorWindowBackground", U.Panel);
			K("NavigatorWindowSelectedBackground", U.Selection);
			K("ControlAccentColorKey", U.Focus);
		}
		catch (Exception ex)
		{
			Log.Warn("Unity dock look not applied: " + ex.Message);
		}
	}

	// ------------------------------------------------------------------ window chrome: title, icon, menu bar, main toolbar, status bar

	private void ApplyUnityChrome(Grid root)
	{
		try
		{
			_baseTitle = U.ProductName;
			UpdateTitle();
			Background = U.B(U.AppBar);
			ApplyUnityFieldSizes();
			foreach (UIElement el in root.Children.OfType<UIElement>().ToList())
			{
				int row = Grid.GetRow(el);
				if (row == 0 && el is Menu menu)
				{
					StyleMenuBar(menu);
				}
				else if (row == 1)
				{
					el.Visibility = Visibility.Collapsed;   // the classic IMPORT / EXPORT / MOVE ... button row (kept alive: its handlers stay wired)
				}
			}
			Border bar = BuildMainToolbar();
			Grid.SetRow(bar, 1);
			Grid.SetColumnSpan(bar, Math.Max(1, root.ColumnDefinitions.Count));
			root.Children.Add(bar);
			// status bar: Unity's thin dark strip; the old centred credit line goes
			UIElement? status = TopChildOf(root, StatusText);
			if (status is Panel sp)
			{
				sp.Background = U.B(U.AppBar);
			}
			else if (status is Border sb)
			{
				sb.Background = U.B(U.AppBar);
				sb.BorderBrush = U.B(U.Line);
			}
			foreach (TextBlock t in FindAll<TextBlock>(root).Where(t => (t.Text ?? "").StartsWith("Twelve Weeks Editor", StringComparison.Ordinal)))
			{
				UIElement? top = TopChildOf(root, t);
				if (top != null && top != status)
				{
					top.Visibility = Visibility.Collapsed;
				}
				else
				{
					t.Visibility = Visibility.Collapsed;
				}
			}
			foreach (TextBlock t in new[] { StatusText, CountText, CameraText })
			{
				t.Foreground = U.B(U.TextDim);
				t.FontSize = 11.5;
			}
		}
		catch (Exception ex)
		{
			Log.Warn("Unity window chrome not applied: " + ex.Message);
		}
	}

	private static UIElement? TopChildOf(Grid root, DependencyObject d)
	{
		DependencyObject? cur = d;
		while (cur != null)
		{
			DependencyObject? p = VisualTreeHelper.GetParent(cur) ?? LogicalTreeHelper.GetParent(cur);
			if (p == root)
			{
				return cur as UIElement;
			}
			cur = p;
		}
		return null;
	}

	private static IEnumerable<T> FindAll<T>(DependencyObject root) where T : DependencyObject
	{
		foreach (object o in LogicalTreeHelper.GetChildren(root))
		{
			if (o is T t)
			{
				yield return t;
			}
			if (o is DependencyObject d)
			{
				foreach (T x in FindAll<T>(d))
				{
					yield return x;
				}
			}
		}
	}

	/// <summary>Unity on Windows uses the native (light) menu bar: white strip, black text, light drop-downs.</summary>
	private void StyleMenuBar(Menu menu)
	{
		menu.Background = Brushes.White;
		menu.Foreground = Brushes.Black;
		menu.Padding = new Thickness(2, 1, 2, 1);
		menu.FontSize = 12;
		menu.BorderThickness = new Thickness(0);
		// the theme's menu templates take these brushes: a light set inside the menu bar and its drop-downs
		void R(string key, Color c)
		{
			menu.Resources["Brush." + key] = U.B(c);
			menu.Resources["Color." + key] = c;
		}
		R("Background", Color.FromRgb(0xFF, 0xFF, 0xFF));
		R("Surface", Color.FromRgb(0xF9, 0xF9, 0xF9));
		R("SurfaceRaised", Color.FromRgb(0xF9, 0xF9, 0xF9));
		R("SurfaceHover", Color.FromRgb(0xE5, 0xE5, 0xE5));
		R("SurfacePressed", Color.FromRgb(0xDA, 0xDA, 0xDA));
		R("Border", Color.FromRgb(0xCC, 0xCC, 0xCC));
		R("BorderSubtle", Color.FromRgb(0xE0, 0xE0, 0xE0));
		R("TextPrimary", Color.FromRgb(0x1A, 0x1A, 0x1A));
		R("TextLight", Color.FromRgb(0x00, 0x00, 0x00));
		R("TextSecondary", Color.FromRgb(0x5A, 0x5A, 0x5A));
		R("TextFaint", Color.FromRgb(0x6E, 0x6E, 0x6E));
		R("TextDisabled", Color.FromRgb(0xA0, 0xA0, 0xA0));
		R("SelectionFill", Color.FromRgb(0xE5, 0xE5, 0xE5));
		// drop-down rows: black text like the Windows menu. a Foreground setter on the theme's row style was not enough (its template
		// paints the header with its own grey), so the rows get their own template: black text, readable grey when disabled. The header text
		// binds to the row's Foreground: the theme's implicit TextBlock style (app level) otherwise wins inside templates and paints it grey
		ControlTemplate? topTpl = TopMenuTemplate();
		try
		{
			Style rows = new Style(typeof(MenuItem));
			rows.Setters.Add(new Setter(Control.ForegroundProperty, Brushes.Black));
			rows.Setters.Add(new Setter(Control.FontSizeProperty, 12.0));
			ControlTemplate? rowTpl = DropRowTemplate();
			_dropRowTpl = rowTpl;
			if (rowTpl != null)
			{
				rows.Setters.Add(new Setter(Control.TemplateProperty, rowTpl));
			}
			if (topTpl != null)
			{
				// top-level items added to the bar later (Map, Stage) take the bar template
				foreach (MenuItemRole role in new[] { MenuItemRole.TopLevelHeader, MenuItemRole.TopLevelItem })
				{
					Trigger top = new Trigger { Property = MenuItem.RoleProperty, Value = role };
					top.Setters.Add(new Setter(Control.TemplateProperty, topTpl));
					top.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(7, 3, 7, 3)));
					rows.Triggers.Add(top);
				}
			}
			menu.Resources[typeof(MenuItem)] = rows;
			// and as an explicit style (a theme ItemContainerStyle would beat the implicit one), also on rows built when a submenu opens
			void Apply(ItemsControl parent)
			{
				foreach (MenuItem mi in parent.Items.OfType<MenuItem>())
				{
					if (mi.Style != rows)
					{
						mi.Style = rows;
					}
					Apply(mi);
				}
			}
			Apply(menu);
			menu.AddHandler(MenuItem.SubmenuOpenedEvent, new RoutedEventHandler((s, e) =>
			{
				if (e.OriginalSource is MenuItem opened)
				{
					Apply(opened);
				}
			}));
			Style sep = new Style(typeof(Separator));
			sep.Setters.Add(new Setter(Control.TemplateProperty, (ControlTemplate)System.Windows.Markup.XamlReader.Parse(
				"<ControlTemplate xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' TargetType='Separator'><Border Height='1' Margin='28,3,6,3' Background='#FFDADADA' SnapsToDevicePixels='True'/></ControlTemplate>")));
			menu.Resources[MenuItem.SeparatorStyleKey] = sep;
			menu.Resources[typeof(Separator)] = sep;
		}
		catch (Exception ex)
		{
			Log.Warn("menu row style: " + ex.Message);
		}
		foreach (MenuItem top in menu.Items.OfType<MenuItem>())
		{
			top.Foreground = Brushes.Black;
			top.Padding = new Thickness(7, 3, 7, 3);
			if (topTpl != null)
			{
				top.Template = topTpl;   // the theme's item template keeps icon / shortcut columns even on the bar: Windows menu bars are text only
			}
		}
	}

	/// <summary>A drop-down row (Windows light menu): icon / check column, black header, grey shortcut, ▸ and a side popup for submenus.</summary>
	private ControlTemplate? _dropRowTpl;

	private static ControlTemplate? DropRowTemplate()
	{
		try
		{
			const string x = @"<ControlTemplate xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml' TargetType='MenuItem'>
  <Border x:Name='Bd' Background='Transparent' CornerRadius='3' MinHeight='22' SnapsToDevicePixels='True'>
    <Grid>
      <Grid.ColumnDefinitions>
        <ColumnDefinition Width='26'/>
        <ColumnDefinition Width='*'/>
        <ColumnDefinition Width='Auto' SharedSizeGroup='RowGesture'/>
        <ColumnDefinition Width='18'/>
      </Grid.ColumnDefinitions>
      <ContentPresenter x:Name='Ico' ContentSource='Icon' HorizontalAlignment='Center' VerticalAlignment='Center' TextElement.Foreground='#FF000000'/>
      <TextBlock x:Name='Chk' Text='&#x2713;' Visibility='Collapsed' HorizontalAlignment='Center' VerticalAlignment='Center' Foreground='#FF000000'/>
      <ContentPresenter x:Name='Hdr' Grid.Column='1' ContentSource='Header' RecognizesAccessKey='True' VerticalAlignment='Center' Margin='2,3,14,3'>
        <ContentPresenter.Resources>
          <Style TargetType='TextBlock'><Setter Property='Foreground' Value='{Binding Foreground, RelativeSource={RelativeSource AncestorType=MenuItem}}'/></Style>
          <Style TargetType='AccessText'><Setter Property='Foreground' Value='{Binding Foreground, RelativeSource={RelativeSource AncestorType=MenuItem}}'/></Style>
        </ContentPresenter.Resources>
      </ContentPresenter>
      <TextBlock x:Name='Gst' Grid.Column='2' Text='{TemplateBinding InputGestureText}' VerticalAlignment='Center' Margin='14,0,2,0' Foreground='#FF4A4A4A'/>
      <Path x:Name='Arrow' Grid.Column='3' Data='M0,0 L4,4 L0,8 Z' Fill='#FF000000' VerticalAlignment='Center' HorizontalAlignment='Center' Visibility='Collapsed'/>
      <Popup x:Name='PART_Popup' Placement='Right' HorizontalOffset='-1' VerticalOffset='-3' IsOpen='{Binding IsSubmenuOpen, RelativeSource={RelativeSource TemplatedParent}}' AllowsTransparency='True' Focusable='False' PopupAnimation='None'>
        <Border Background='#FFF9F9F9' BorderBrush='#FFCCCCCC' BorderThickness='1' Padding='2' Margin='0,0,6,6'>
          <Border.Effect><DropShadowEffect BlurRadius='6' ShadowDepth='2' Opacity='0.25'/></Border.Effect>
          <ScrollViewer VerticalScrollBarVisibility='Auto' HorizontalScrollBarVisibility='Disabled' Focusable='False'>
            <ItemsPresenter KeyboardNavigation.DirectionalNavigation='Cycle' KeyboardNavigation.TabNavigation='Cycle' Grid.IsSharedSizeScope='True'/>
          </ScrollViewer>
        </Border>
      </Popup>
    </Grid>
  </Border>
  <ControlTemplate.Triggers>
    <Trigger Property='Role' Value='SubmenuHeader'><Setter TargetName='Arrow' Property='Visibility' Value='Visible'/></Trigger>
    <MultiTrigger>
      <MultiTrigger.Conditions><Condition Property='IsChecked' Value='True'/><Condition Property='Icon' Value='{x:Null}'/></MultiTrigger.Conditions>
      <Setter TargetName='Chk' Property='Visibility' Value='Visible'/>
    </MultiTrigger>
    <Trigger Property='IsHighlighted' Value='True'><Setter TargetName='Bd' Property='Background' Value='#FFE3E3E3'/></Trigger>
    <Trigger Property='IsSubmenuOpen' Value='True'><Setter TargetName='Bd' Property='Background' Value='#FFE3E3E3'/></Trigger>
    <Trigger Property='IsEnabled' Value='False'>
      <Setter Property='Foreground' Value='#FF8A8A8A'/>
      <Setter TargetName='Ico' Property='TextElement.Foreground' Value='#FF8A8A8A'/>
      <Setter TargetName='Gst' Property='Foreground' Value='#FF9A9A9A'/>
      <Setter TargetName='Chk' Property='Foreground' Value='#FF8A8A8A'/>
      <Setter TargetName='Arrow' Property='Fill' Value='#FF8A8A8A'/>
    </Trigger>
  </ControlTemplate.Triggers>
</ControlTemplate>";
			return (ControlTemplate)System.Windows.Markup.XamlReader.Parse(x);
		}
		catch (Exception ex)
		{
			Log.Warn("menu row template not applied: " + ex.Message);
			return null;
		}
	}

	/// <summary>Top-level menu bar item: text with a light hover box and a light drop-down (the drop-down rows keep the theme item style).</summary>
	private static ControlTemplate? TopMenuTemplate()
	{
		try
		{
			const string x = @"<ControlTemplate xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml' TargetType='MenuItem'>
  <Border x:Name='Bd' Background='Transparent' Padding='{TemplateBinding Padding}' SnapsToDevicePixels='True'>
    <Grid>
      <ContentPresenter ContentSource='Header' RecognizesAccessKey='True' VerticalAlignment='Center' TextElement.Foreground='#FF000000'/>
      <Popup x:Name='PART_Popup' IsOpen='{Binding IsSubmenuOpen, RelativeSource={RelativeSource TemplatedParent}}' Placement='Bottom' AllowsTransparency='True' Focusable='False' PopupAnimation='None'>
        <Border Background='#FFF9F9F9' BorderBrush='#FFCCCCCC' BorderThickness='1' Padding='2' Margin='0,0,6,6'>
          <Border.Effect><DropShadowEffect BlurRadius='6' ShadowDepth='2' Opacity='0.25'/></Border.Effect>
          <ScrollViewer VerticalScrollBarVisibility='Auto' HorizontalScrollBarVisibility='Disabled' Focusable='False'>
            <ItemsPresenter KeyboardNavigation.DirectionalNavigation='Cycle' KeyboardNavigation.TabNavigation='Cycle' Grid.IsSharedSizeScope='True'/>
          </ScrollViewer>
        </Border>
      </Popup>
    </Grid>
  </Border>
  <ControlTemplate.Triggers>
    <Trigger Property='IsHighlighted' Value='True'><Setter TargetName='Bd' Property='Background' Value='#FFE5E5E5'/></Trigger>
    <Trigger Property='IsSubmenuOpen' Value='True'><Setter TargetName='Bd' Property='Background' Value='#FFDADADA'/></Trigger>
    <Trigger Property='IsEnabled' Value='False'><Setter Property='Opacity' Value='0.45'/></Trigger>
  </ControlTemplate.Triggers>
</ControlTemplate>";
			return (ControlTemplate)System.Windows.Markup.XamlReader.Parse(x);
		}
		catch (Exception ex)
		{
			Log.Warn("Unity menu bar template not applied: " + ex.Message);
			return null;
		}
	}

	/// <summary>Unity field sizes: inputs are ~20 px tall with small padding (the theme's fields are 34 px).</summary>
	private void ApplyUnityFieldSizes()
	{
		try
		{
			void Tight(Type t, Thickness pad)
			{
				Style s = new Style(t, TryFindResource(t) as Style);
				s.Setters.Add(new Setter(Control.PaddingProperty, pad));
				s.Setters.Add(new Setter(FrameworkElement.MinHeightProperty, 20.0));
				s.Setters.Add(new Setter(Control.FontSizeProperty, 12.0));
				s.Setters.Add(new Setter(Control.VerticalContentAlignmentProperty, VerticalAlignment.Center));
				Resources[t] = s;
			}
			Tight(typeof(TextBox), new Thickness(4, 1, 4, 1));
			Tight(typeof(ComboBox), new Thickness(5, 1, 5, 1));
		}
		catch (Exception ex)
		{
			Log.Warn("Unity field sizes not applied: " + ex.Message);
		}
	}

	private Border BuildMainToolbar()
	{
		Grid g = new Grid { Height = 34 };
		g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
		g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
		g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

		// left: 12 mark + product, map / art groups / package
		StackPanel left = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0) };
		ImageSource? logo = U.Logo();
		if (logo != null)
		{
			left.Children.Add(new Image { Source = logo, Height = 18, Margin = new Thickness(2, 0, 7, 0), VerticalAlignment = VerticalAlignment.Center, SnapsToDevicePixels = true });
		}
		left.Children.Add(new TextBlock { Text = "Twelve Weeks", Foreground = U.B(Color.FromRgb(0xEE, 0xEE, 0xEE)), FontWeight = FontWeights.SemiBold, FontSize = 13, VerticalAlignment = VerticalAlignment.Center });
		left.Children.Add(U.VSep());
		left.Children.Add(U.Btn(U.BarButton, U.Glyph("", 13), "Open Map", "Open a map as the scene (Ctrl+O)", OpenMap_Click));
		left.Children.Add(U.Btn(U.BarButton, U.Glyph("", 13), "Art Groups", "Browse the art groups (props) and place one", () => ArtGroupBrowser_Click(this, new RoutedEventArgs())));
		Button pkg = null!;
		pkg = U.Btn(U.BarButton, U.Glyph("", 13), "Package", "Import / export packages and spawners", () => U.DropMenu(pkg,
			("Import Package...", () => ImportPackage_Click(this, new RoutedEventArgs()), false),
			("Export Package...", () => ExportPackage_Click(this, new RoutedEventArgs()), false),
			("-", null, false),
			("Import Spawner...", () => ImportSpawner_Click(this, new RoutedEventArgs()), false),
			("Export Spawner...", () => ExportSpawner_Click(this, new RoutedEventArgs()), false)), dropDown: true);
		left.Children.Add(pkg);
		Grid.SetColumn(left, 0);
		g.Children.Add(left);

		// centre: the play-group look
		StackPanel mid = new StackPanel { Orientation = Orientation.Horizontal };
		Button GB(string glyph, string tip, Action a)
		{
			Button b = U.Btn(U.GroupButton, U.Glyph(glyph, 13), "", tip, a);
			b.Width = 34;
			b.Height = 24;
			return b;
		}
		mid.Children.Add(GB("", "Save the map (Ctrl+S)", () => SaveScene(saveAs: false)));
		mid.Children.Add(new Border { Width = 1, Background = U.B(U.AppBar) });
		mid.Children.Add(GB("", "Map check: every rule a marker breaks (Ctrl+K)", OpenMapCheck));
		mid.Children.Add(new Border { Width = 1, Background = U.B(U.AppBar) });
		mid.Children.Add(GB("", "Frame the selection, or the whole map (F)", () => Frame_Click(this, new RoutedEventArgs())));
		Border midBox = new Border { Child = mid, CornerRadius = new CornerRadius(4), ClipToBounds = true, VerticalAlignment = VerticalAlignment.Center, Background = U.B(Color.FromRgb(0x38, 0x38, 0x38)) };
		midBox.Clip = null;
		Grid.SetColumn(midBox, 1);
		g.Children.Add(midBox);

		// right: view toggles (Unity's cloud / history / search spot), Layout
		StackPanel right = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };
		_navBtn = U.Btn(U.BarButton, U.PathIcon(U.IconLayers, 14, stroke: true), "", "Nav meshes on / off", () => ToggleNavMeshes_Click(this, new RoutedEventArgs()));
		_regionsBtn = U.Btn(U.BarButton, U.Glyph("", 13), "", "Regions on / off", () => ToggleRegions_Click(this, new RoutedEventArgs()));
		_climbBtn = U.Btn(U.BarButton, U.PathIcon("M1,14 H6 V7 H15 M10,3 L13,6 L10,9", 14, stroke: true), "", "Climb / vault edges on / off", () => ToggleCover_Click(this, new RoutedEventArgs()));
		right.Children.Add(_navBtn);
		right.Children.Add(_regionsBtn);
		right.Children.Add(_climbBtn);
		right.Children.Add(U.Btn(U.BarButton, U.Glyph("", 13), "", "Search the Hierarchy (Ctrl+F)", () =>
		{
			ShowPanel("hierarchy");
			_unityHierarchy?.FocusSearch();
		}));
		Button layout = null!;
		layout = U.Btn(U.BarButton, U.PathIcon("M1.5,2.5 H14.5 V13.5 H1.5 Z M1.5,5.5 H14.5 M6,5.5 V13.5", 14, stroke: true), "Layout", "Window layouts", () => U.DropMenu(layout,
			("Default", () =>
			{
				ApplyDefaultLayout();
				Log.Info("Layout reset to Default.");
			}, false),
			("Save Current Layout", () =>
			{
				SaveLayout();
				Log.Info("Layout saved.");
			}, false),
			("Revert to Saved Layout", () =>
			{
				DetachDockContents();
				if (!TryLoadLayout())
				{
					ApplyDefaultLayout();
				}
			}, false)), dropDown: true);
		right.Children.Add(U.VSep());
		right.Children.Add(layout);
		Grid.SetColumn(right, 2);
		g.Children.Add(right);
		Border bar = new Border { Child = g, Background = U.B(U.AppBar) };
		TextElement.SetForeground(bar, U.B(U.Text));
		return bar;
	}

	// ------------------------------------------------------------------ scene view: tool strip + Place overlays

	private FrameworkElement OverlayFrame(UIElement child)
	{
		return new Border
		{
			Child = child,
			// the overlay window can stay wider than its content (Windows minimum width): hug the left edge, the rest is transparent and click-through
			HorizontalAlignment = HorizontalAlignment.Left,
			VerticalAlignment = VerticalAlignment.Top,
			Background = U.B(Color.FromRgb(0x2A, 0x2A, 0x2A)),
			BorderBrush = U.B(Color.FromRgb(0x1A, 0x1A, 0x1A)),
			BorderThickness = new Thickness(1),
			CornerRadius = new CornerRadius(4),
			Padding = new Thickness(3),
			SnapsToDevicePixels = true
		};
	}

	private FrameworkElement BuildToolsOverlay()
	{
		StackPanel v = new StackPanel();
		v.Children.Add(new Border { Height = 3, Width = 16, CornerRadius = new CornerRadius(1.5), Background = U.B(Color.FromRgb(0x5C, 0x5C, 0x5C)), Margin = new Thickness(0, 1, 0, 4), HorizontalAlignment = HorizontalAlignment.Center });
		Button T(string glyph, string tip, int tool)
		{
			Button b = U.Btn(U.OverlayButton, U.Glyph(glyph, 14), "", tip, () => SetUnityTool(tool));
			b.Width = 28;
			b.Height = 25;
			b.Margin = new Thickness(0, 0, 0, 2);
			v.Children.Add(b);
			return b;
		}
		_handBtn = T("", "Hand tool (Q): left drag pans", 0);
		_moveBtn = T("", "Move tool (W)", 1);
		_rotBtn = T("", "Rotate tool (E)", 2);
		_scaleBtn = T("", "Scale tool (R)", 3);
		AddModeButtons(v);   // design tools: Geometry / Collision edit modes (MainWindow.DesignTools.cs)
		return OverlayFrame(v);
	}

	private static readonly (MapKit.PaletteItem Item, string Text, string Label, string Tip, Color Dot)[] PlaceItems =
	{
		(MapKit.PaletteItem.IntroTeam0, "Intro A", "intro spawn team 0", "Intro spawn, team 0", Color.FromRgb(0x4A, 0x8C, 0xFF)),
		(MapKit.PaletteItem.IntroTeam1, "Intro B", "intro spawn team 1", "Intro spawn, team 1", Color.FromRgb(0xFF, 0x8C, 0x2E)),
		(MapKit.PaletteItem.Respawn, "Respawn", "respawn", "Respawn", Color.FromRgb(0x4C, 0xC4, 0x5C)),
		(MapKit.PaletteItem.SupplyBox, "Supply box", "supply box", "Supply box (No Return crate)", Color.FromRgb(0xE6, 0xB5, 0x3C)),
		(MapKit.PaletteItem.LockboxTeam0, "Safe A", "interrogation safe team 0", "Interrogation safe, team 0 (max 3)", Color.FromRgb(0x7F, 0xB0, 0xFF)),
		(MapKit.PaletteItem.LockboxTeam1, "Safe B", "interrogation safe team 1", "Interrogation safe, team 1 (max 3)", Color.FromRgb(0xFF, 0xAE, 0x6E)),
		(MapKit.PaletteItem.Satchel, "Satchel", "supply satchel", "Supply satchel", Color.FromRgb(0xC8, 0xA8, 0x78)),
		(MapKit.PaletteItem.Medkit, "Health kit", "health kit", "Health kit", Color.FromRgb(0xE0, 0x48, 0x4A)),
		(MapKit.PaletteItem.LootSpot, "Loot spot", "loot spot (unique)", "Loot spot, unique", Color.FromRgb(0x2E, 0xC4, 0xB6)),
		(MapKit.PaletteItem.ItemSpawner, "Item spot", "item spawner", "Item spawner", Color.FromRgb(0xA0, 0x70, 0xE0)),
	};

	/// <summary>The Place panel (was the second toolbar row): one row per marker kind, click arms it, click again / Esc ends.</summary>
	private FrameworkElement BuildPlaceOverlay()
	{
		StackPanel v = new StackPanel { Width = 136 };
		DockPanel head = new DockPanel { Margin = new Thickness(4, 1, 2, 3) };
		TextBlock chevron = new TextBlock { Text = "▾", Foreground = U.B(U.TextDim), FontSize = 11, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 5, 0) };
		head.Children.Add(chevron);
		head.Children.Add(new TextBlock { Text = "Place", Foreground = U.B(U.Text), FontWeight = FontWeights.SemiBold, FontSize = 12, VerticalAlignment = VerticalAlignment.Center });
		head.Background = Brushes.Transparent;
		head.Cursor = Cursors.Hand;
		head.MouseLeftButtonUp += (_, e) =>
		{
			_placeCollapsed = !_placeCollapsed;
			chevron.Text = _placeCollapsed ? "▸" : "▾";
			if (_placeRows != null)
			{
				_placeRows.Visibility = _placeCollapsed ? Visibility.Collapsed : Visibility.Visible;
			}
			UpdatePlaceToolbar();
			e.Handled = true;
		};
		v.Children.Add(head);
		_placeRows = new StackPanel();
		_placeBtns.Clear();
		_placeLabels.Clear();
		foreach (var (item, text, label, tip, dot) in PlaceItems)
		{
			StackPanel c = new StackPanel { Orientation = Orientation.Horizontal };
			c.Children.Add(new Ellipse { Width = 8, Height = 8, Fill = U.B(dot), Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center });
			c.Children.Add(new TextBlock { Text = text, FontSize = 12, VerticalAlignment = VerticalAlignment.Center });
			MapKit.PaletteItem it = item;
			string lb = label;
			Button b = new Button { Style = U.FlatButton, Content = c, ToolTip = tip + " (click: arm, click again or Esc: off)", HorizontalContentAlignment = HorizontalAlignment.Left, Height = 22, Margin = new Thickness(0, 0, 0, 1) };
			b.Click += (_, _) =>
			{
				if (_armed == it && _armedLabel == lb)
				{
					Disarm();
				}
				else
				{
					ArmPlacement(it, lb);
				}
			};
			if (!_placeBtns.TryGetValue(item, out List<Button>? l))
			{
				_placeBtns[item] = l = new List<Button>();
			}
			l.Add(b);
			_placeLabels[b] = label;
			_placeRows.Children.Add(b);
		}
		_placeRows.Children.Add(BuildVehicleRow());
		_placeHint = new TextBlock { Text = "Wheel / Q / E / R turn it (Shift = fine). Click places, Esc ends.", Foreground = U.B(U.TextDim), FontSize = 11, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(4, 4, 4, 2), Visibility = Visibility.Collapsed };
		_placeRows.Children.Add(_placeHint);
		v.Children.Add(_placeRows);
		return OverlayFrame(v);
	}

	private Button? _vehRowBtn;
	private Popup? _vehFlyout;
	private DateTime _vehFlyoutClosed;
	private SpinPreview? _vehSpin;
	private Action<string, string>? _vehSpinStatus;

	/// <summary>Place panel row "Vehicle (cover)": opens a side list of the cars (resources/prefabs.json, same as Map > Place > Vehicle);
	/// hovering a car spins a textured preview of it, clicking arms its placement.</summary>
	private Button BuildVehicleRow()
	{
		DockPanel c = new DockPanel { LastChildFill = true };
		TextBlock arrow = new TextBlock { Text = "▸", FontSize = 11, Foreground = U.B(U.TextDim), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 0, 0) };
		DockPanel.SetDock(arrow, Dock.Right);
		c.Children.Add(arrow);
		Ellipse dot = new Ellipse { Width = 8, Height = 8, Fill = U.B(Color.FromRgb(0x9C, 0xA6, 0xB0)), Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center };
		DockPanel.SetDock(dot, Dock.Left);
		c.Children.Add(dot);
		c.Children.Add(new TextBlock { Text = "Vehicle (cover)", FontSize = 12, VerticalAlignment = VerticalAlignment.Center });
		Button b = new Button { Style = U.FlatButton, Content = c, ToolTip = "Cars with their vault / cover edges: pick one from the list (hover = preview)", HorizontalContentAlignment = HorizontalAlignment.Stretch, Height = 22, Margin = new Thickness(0, 0, 0, 1) };
		b.Click += (_, _) =>
		{
			if (_vehFlyout?.IsOpen == true)
			{
				_vehFlyout.IsOpen = false;
				return;
			}
			if ((DateTime.UtcNow - _vehFlyoutClosed).TotalMilliseconds < 250)
			{
				return;   // this click is the one that closed it (StaysOpen = false closes on the press)
			}
			OpenVehicleFlyout(b);
		};
		_vehRowBtn = b;
		return b;
	}

	private void OpenVehicleFlyout(Button row)
	{
		if (_vehFlyout == null)
		{
			_vehFlyout = new Popup
			{
				Placement = PlacementMode.Right,
				HorizontalOffset = 7,
				VerticalOffset = -4,
				StaysOpen = false,
				AllowsTransparency = true,
				PopupAnimation = PopupAnimation.None,
				Focusable = false
			};
			_vehFlyout.Closed += (_, _) =>
			{
				_vehFlyoutClosed = DateTime.UtcNow;
				_vehSpin?.Show(null);
			};
		}
		_vehFlyout.PlacementTarget = row;
		_vehFlyout.Child = BuildVehicleFlyout();
		_vehFlyout.IsOpen = true;
	}

	private FrameworkElement BuildVehicleFlyout()
	{
		StackPanel list = new StackPanel { MinWidth = 150, MaxWidth = 340 };
		list.Children.Add(new TextBlock { Text = "Vehicle (cover)", Foreground = U.B(U.Text), FontWeight = FontWeights.SemiBold, FontSize = 12, Margin = new Thickness(6, 2, 6, 4) });
		// the preview: dark box beside the list, hidden until a car is hovered
		Border previewBox = new Border
		{
			Width = SpinPreview.W + 2,
			Margin = new Thickness(6, 0, 0, 0),
			Background = U.B(Color.FromRgb(0x22, 0x22, 0x22)),
			BorderBrush = U.B(Color.FromRgb(0x1A, 0x1A, 0x1A)),
			BorderThickness = new Thickness(1),
			CornerRadius = new CornerRadius(3),
			VerticalAlignment = VerticalAlignment.Top,
			Visibility = Visibility.Collapsed
		};
		StackPanel pv = new StackPanel();
		previewBox.Child = pv;
		TextBlock caption = new TextBlock { Foreground = U.B(U.Text), FontSize = 12, Margin = new Thickness(6, 4, 6, 0), TextTrimming = TextTrimming.CharacterEllipsis };
		TextBlock status = new TextBlock { Foreground = U.B(U.TextDim), FontSize = 11, Margin = new Thickness(6, 0, 6, 4), TextTrimming = TextTrimming.CharacterEllipsis };
		pv.Children.Add(caption);
		if (_vehSpin == null)
		{
			SpinPreview.GameMain = _settings.GameDirectoryMain;
			_vehSpin = new SpinPreview();
		}
		SpinPreview spin = _vehSpin;
		pv.Children.Add(new Image { Source = spin.Bitmap, Width = SpinPreview.W, Height = SpinPreview.H, Stretch = Stretch.None, SnapsToDevicePixels = true });
		pv.Children.Add(status);
		string? shown = null;
		if (_vehSpinStatus != null)
		{
			spin.Status -= _vehSpinStatus;   // the list is rebuilt on every open
		}
		_vehSpinStatus = (art, text) =>
		{
			if (art == shown)
			{
				status.Text = text.Length > 0 ? text : "click to place, then click in the scene";
			}
		};
		spin.Status += _vehSpinStatus;
		if (MapKit.Vehicles.Count == 0)
		{
			list.Children.Add(new TextBlock { Text = "(resources/prefabs.json not found)", Foreground = U.B(U.TextDim), FontSize = 12, Margin = new Thickness(6, 2, 6, 4) });
		}
		foreach (MapKit.VehiclePreset v in MapKit.Vehicles)
		{
			MapKit.VehiclePreset vv = v;
			Button b = new Button
			{
				Style = U.FlatButton,
				Content = new TextBlock { Text = v.Label, FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis },
				HorizontalContentAlignment = HorizontalAlignment.Left,
				Height = 22,
				Margin = new Thickness(0, 0, 0, 1)
			};
			if (_armed == MapKit.PaletteItem.Vehicle && _armedLabel == "vehicle " + v.Id)
			{
				b.Tag = "Active";
			}
			b.MouseEnter += (_, _) =>
			{
				shown = vv.Art;
				caption.Text = vv.Label;
				status.Text = "loading ...";
				previewBox.Visibility = Visibility.Visible;
				spin.Show(vv.Art);
			};
			b.Click += (_, _) =>
			{
				if (_vehFlyout != null)
				{
					_vehFlyout.IsOpen = false;
				}
				ArmPlacement(MapKit.PaletteItem.Vehicle, "vehicle " + vv.Id, new[] { vv.Id });
			};
			list.Children.Add(b);
		}
		StackPanel row = new StackPanel { Orientation = Orientation.Horizontal };
		row.Children.Add(list);
		row.Children.Add(previewBox);
		Border frame = new Border
		{
			Child = row,
			Background = U.B(Color.FromRgb(0x2A, 0x2A, 0x2A)),
			BorderBrush = U.B(Color.FromRgb(0x1A, 0x1A, 0x1A)),
			BorderThickness = new Thickness(1),
			CornerRadius = new CornerRadius(4),
			Padding = new Thickness(3),
			SnapsToDevicePixels = true
		};
		TextElement.SetForeground(frame, U.B(U.Text));
		return frame;
	}

	private void StartSceneOverlays()
	{
		if (_toolsOverlay != null)
		{
			return;
		}
		try
		{
			FrameworkElement tools = BuildToolsOverlay();
			_toolsOverlay = new SceneOverlayPanel(this, SceneView, tools, _ => new Point(8, 8));
			_toolsOverlay.Start();
			_placePanel ??= BuildPlaceOverlay();
			_placeOverlay = new SceneOverlayPanel(this, SceneView, _placePanel, _ => new Point(8, 16 + Math.Max(60, _toolsOverlay.ActualHeight)));
			_placeOverlay.Start();
			UpdateUnityToolbar();
			UpdatePlaceToolbar();
		}
		catch (Exception ex)
		{
			Log.Warn("Scene overlays (tools / place) could not be created: " + ex.Message);
		}
	}

	/// <summary>Unity scene toolbar: Center / Global dropdowns, snap value + grid snap on the left; view toggles, camera and fly speed on the right.</summary>
	private Border BuildUnitySceneToolbar()
	{
		DockPanel dp = new DockPanel { LastChildFill = true, Height = 24 };
		StackPanel left = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
		Button S(FrameworkElement? icon, string text, string tip, Action a, bool drop = false)
		{
			Button b = U.Btn(U.SceneButton, icon, text, tip, a, drop);
			b.Height = 20;
			b.Margin = new Thickness(1, 0, 1, 0);
			return b;
		}
		_pivotBtn = S(U.PathIcon(U.IconCenter, 13, stroke: true), "Center", "Handle position (Z): Center = a multi-selection moves / turns / scales as one group around its centre; Pivot = each object in place", () => U.DropMenu(_pivotBtn!,
			("Center", () => SetPivotMode(true), _viewport?.HandleAtCenter ?? true),
			("Pivot", () => SetPivotMode(false), !(_viewport?.HandleAtCenter ?? true))), drop: true);
		_orientBtn = S(U.Glyph("", 12), "Global", "Handle orientation (X): Global = world axes, Local = the active object's axes", () => U.DropMenu(_orientBtn!,
			("Global", () => SetOrientation(false), _viewport?.Orientation != GizmoOrientation.Local),
			("Local", () => SetOrientation(true), _viewport?.Orientation == GizmoOrientation.Local)), drop: true);
		left.Children.Add(new Border { Width = 6 });
		left.Children.Add(_pivotBtn);
		left.Children.Add(_orientBtn);
		left.Children.Add(U.VSep(14));
		_snapField = new TextBox
		{
			Width = 42,
			Height = 20,
			Text = _settings.TranslationSnap.ToString("0.###", CultureInfo.InvariantCulture),
			Background = U.B(U.Field),
			Foreground = U.B(U.Text),
			BorderBrush = U.B(Color.FromRgb(0x21, 0x21, 0x21)),
			BorderThickness = new Thickness(1),
			Padding = new Thickness(3, 0, 3, 0),
			VerticalContentAlignment = VerticalAlignment.Center,
			ToolTip = "Move snap step in metres (Enter applies). Rotation / scale steps: Edit > Preferences",
			Margin = new Thickness(1, 0, 2, 0)
		};
		_snapField.KeyDown += (_, e) =>
		{
			if (e.Key == Key.Enter)
			{
				ApplySnapField();
				SceneView.Focus();
				e.Handled = true;
			}
		};
		_snapField.LostKeyboardFocus += (_, _) => ApplySnapField();
		left.Children.Add(_snapField);
		_snapBtn = S(U.PathIcon(U.IconSnap, 13, stroke: true), "", "Grid snapping (G); hold Ctrl while dragging to snap one drag. Right-click: increments", ToggleSnapping);
		_snapBtn.MouseRightButtonUp += (_, e) =>
		{
			OpenPreferences();
			e.Handled = true;
		};
		left.Children.Add(_snapBtn);
		DockPanel.SetDock(left, Dock.Left);
		dp.Children.Add(left);

		StackPanel right = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 4, 0) };
		_hiddenBtn = S(U.PathIcon(U.IconEyeOff, 14, stroke: true), "", "Hidden objects: list everything hidden or removed with Show / Restore (Ctrl+H)", ShowHiddenWindow);
		_labelsBtn = S(U.Glyph("", 12), "", "Name labels", () =>
		{
			_settings.ShowNameLabels = !_settings.ShowNameLabels;
			_settings.Save();
			_overlay?.Surface.Invalidate();
			UpdateUnityToolbar();
		});
		_collisionBtn = S(U.PathIcon(U.IconCube, 14, stroke: true), "", "Level collision wireframe (-phys.pak; pipeline output first, so placed collision boxes / seals show)", () => SetCollisionOverlay(!_settings.ShowCollisionOverlay));
		_otherCollBtn = S(null, "Other", "Collision overlay: also draw the NON-player collision (foliage / micro clutter, water) in orange. Placement, snapping and Collision edit only ever use the player-blocking collision", () =>
		{
			_settings.ShowOtherCollision = !_settings.ShowOtherCollision;
			_settings.Save();
			_viewport?.SetOtherCollisionVisible(_settings.ShowOtherCollision);
			UpdateUnityToolbar();
		});
		_gridBtn = S(U.PathIcon(U.IconGrid, 13, stroke: true), "", "Ground grid (256 m quad + axis bars at y = 0; off while a map is loaded)", () => SetGroundGrid(!_settings.ShowGroundGrid));
		_orthoBtn = S(U.Glyph("", 12), "Persp", "Perspective / Isometric (or click the axis gizmo centre)", ToggleOrtho);
		_speedBtn = S(U.Glyph("", 12), "x1.0", "Fly speed (mouse wheel while flying with the right mouse button). Click to reset", () =>
		{
			_settings.FlySpeedMultiplier = 1f;
			UpdateUnityToolbar();
		});
		_drawBtn = S(U.PathIcon(U.IconCube, 13, stroke: true), "Shaded", "Draw mode: Shaded (grey) / Wireframe / Textured (the level's low-res texture previews, lit by a sun) / Game (the game's own shaders and light). Switching rebuilds the level meshes", () => U.DropMenu(_drawBtn!,
			("Shaded", () => SetDrawMode(SceneDrawMode.Shaded), _viewport?.DrawMode == SceneDrawMode.Shaded && _viewport?.GameViewOn != true),
			("Wireframe", () => SetDrawMode(SceneDrawMode.Wireframe), _viewport?.DrawMode == SceneDrawMode.Wireframe && _viewport?.GameViewOn != true),
			("Textured", () => SetDrawMode(SceneDrawMode.Textured), _viewport?.DrawMode == SceneDrawMode.Textured && _viewport?.GameViewOn != true),
			("Game (real shaders)", ToggleGameView, _viewport?.GameViewOn == true),
			("Wind in Game view", ToggleGameViewWind, _settings.GameViewWind)), drop: true);
		// "Textured + Lighting" taken out of the menu on user request (light values are guesses until an in-game capture);
		// the mode code stays (ViewportHost.Lit.cs) and the drawtest can still reach it through T2R_EDITOR_DRAWSEQ.
		right.Children.Add(_hiddenBtn);
		right.Children.Add(_labelsBtn);
		right.Children.Add(_collisionBtn);
		right.Children.Add(_otherCollBtn);
		right.Children.Add(_gridBtn);
		right.Children.Add(U.VSep(14));
		right.Children.Add(_drawBtn);
		foreach (Button bake in BuildBakeButton())
		{
			right.Children.Add(bake);
		}
		right.Children.Add(_orthoBtn);
		right.Children.Add(_speedBtn);
		DockPanel.SetDock(right, Dock.Right);
		dp.Children.Add(right);
		UIElement bakeBar = BuildBakeBar();
		DockPanel.SetDock(bakeBar, Dock.Left);
		dp.Children.Add(bakeBar);
		_sceneStatus = new TextBlock { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 10, 0), Foreground = U.B(U.TextDim), FontSize = 11.5, TextTrimming = TextTrimming.CharacterEllipsis };
		dp.Children.Add(_sceneStatus);
		return new Border
		{
			Child = dp,
			Background = U.B(U.PanelBar),
			BorderBrush = U.B(U.Line),
			BorderThickness = new Thickness(0, 0, 0, 1),
			Padding = new Thickness(0, 1, 0, 1)
		};
	}

	private void ApplySnapField()
	{
		if (_snapField == null)
		{
			return;
		}
		if (float.TryParse(_snapField.Text.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out float v) && v > 0f && v <= 100f)
		{
			if (MathF.Abs(v - _settings.TranslationSnap) > 1e-6f)
			{
				_settings.TranslationSnap = v;
				_settings.Save();
				_viewport?.ApplySnapping();
			}
		}
		_snapField.Text = _settings.TranslationSnap.ToString("0.###", CultureInfo.InvariantCulture);
	}

	private void SetPivotMode(bool center)
	{
		if (_viewport == null || _viewport.HandleAtCenter == center)
		{
			return;
		}
		TogglePivotMode();
	}

	private static string DrawModeLabel(SceneDrawMode m) => m switch
	{
		SceneDrawMode.Wireframe => "Wireframe",
		SceneDrawMode.Textured => "Textured",
		SceneDrawMode.TexturedLit => "Textured + Lighting",
		_ => "Shaded"
	};

	/// <summary>Draw mode dropdown (Unity scene view): saved in the settings, applied to the loaded level (time-sliced mesh rebuild).</summary>
	private void SetDrawMode(SceneDrawMode m)
	{
		if (_viewport == null)
		{
			return;
		}
		_viewport.StopGameView();
		_settings.SceneDrawMode = m.ToString();
		_settings.Save();
		_viewport.SetDrawMode(m);
		UpdateUnityToolbar();
	}

	/// <summary>Draw mode "Game": the open map with the game's own shaders and baked light (GameView.cs). Not remembered between sessions.</summary>
	private void ToggleGameViewWind()
	{
		_settings.GameViewWind = !_settings.GameViewWind;
		_settings.Save();
		GameView.Wind = _settings.GameViewWind;
	}

	internal void ToggleGameView()
	{
		GameView.Wind = _settings.GameViewWind;
		if (_viewport == null)
		{
			return;
		}
		if (_viewport.GameViewOn)
		{
			_viewport.StopGameView();
		}
		else
		{
			string? dir = _viewport.GameViewGeometryDir(_sceneKey != null ? System.IO.Path.Combine(MapsEditRoot, _sceneKey, "geometry") : null);
			if (dir == null)
			{
				NoticeKit("Game view: open a map first (its geometry must be loaded).");
				return;
			}
			_viewport.StartGameView(dir, System.IO.Path.GetFileName(System.IO.Path.GetDirectoryName(dir)) ?? "map", _settings.GameDirectoryMain);
		}
		UpdateUnityToolbar();
	}

	private void SetOrientation(bool local)
	{
		if (_viewport == null || (_viewport.Orientation == GizmoOrientation.Local) == local)
		{
			return;
		}
		ToggleOrientation();
	}

	/// <summary>Extra state of the Unity look, called from UpdateUnityToolbar.</summary>
	private void UpdateUnityLookState()
	{
		SetActive(_navBtn, _settings.ShowNavMeshes);
		SetActive(_regionsBtn, _settings.ShowRegions);
		SetActive(_climbBtn, _settings.ShowCover);
		SetText(_pivotBtn, (_viewport?.HandleAtCenter ?? true) ? "Center" : "Pivot");
		SetText(_drawBtn, (_viewport?.GameViewOn == true ? "Game" : DrawModeLabel(_viewport?.DrawMode ?? SceneDrawMode.Shaded)) + ((_viewport?.DrawModeBusy ?? false) ? " …" : ""));
		if (_pivotBtn?.Content is StackPanel sp && sp.Children.Count > 0 && sp.Children[0] is Path p)
		{
			p.Data = Geometry.Parse((_viewport?.HandleAtCenter ?? true) ? U.IconCenter : U.IconPivot);
		}
		if (_snapField != null && !_snapField.IsKeyboardFocusWithin)
		{
			_snapField.Text = _settings.TranslationSnap.ToString("0.###", CultureInfo.InvariantCulture);
		}
		if (_placeHint != null)
		{
			_placeHint.Visibility = _armed != null ? Visibility.Visible : Visibility.Collapsed;
		}
	}
}
