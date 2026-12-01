using System;
using System.CodeDom.Compiler;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
using Egodystonic.TinyFFR;
using Microsoft.Win32;
using TLOUSceneEditor.Core;
using TLOUSceneEditor.Editing;
using TLOUSceneEditor.Viewport;

namespace TLOUSceneEditor.UI;

public class SettingsWindow : Window, IComponentConnector
{
	private readonly EditorSettings _settings;

	private readonly Dictionary<T2RProcessTypes, Color> _colors = new Dictionary<T2RProcessTypes, Color>();

	private readonly List<T2RProcessTypes> _allProcessTypes;

	internal TextBox OrbitSensBox;

	internal TextBox PanSensBox;

	internal TextBox ZoomSensBox;

	internal TextBox MoveSnapBox;

	internal TextBox RotateSnapBox;

	internal TextBox ScaleSnapBox;

	internal CheckBox ShowLabelsCheck;

	internal TextBox LabelSizeBox;

	internal TextBox GizmoSizeBox;

	internal ComboBox RendererCombo;

	internal TextBox GameDirBox;

	internal TextBox ColorSearchBox;

	internal ItemsControl ColorList;

	private bool _contentLoaded;

	public SettingsWindow(Window owner, EditorSettings settings)
	{
		InitializeComponent();
		base.Owner = owner;
		_settings = settings;
		base.KeyDown += delegate(object _, KeyEventArgs e)
		{
			if (e.Key == Key.Escape)
			{
				base.DialogResult = false;
			}
		};
		base.MaxHeight = SystemParameters.WorkArea.Height - 40.0;
		base.MouseLeftButtonDown += delegate(object _, MouseButtonEventArgs e)
		{
			if (e.ButtonState == MouseButtonState.Pressed && !(e.OriginalSource is Thumb))
			{
				try
				{
					DragMove();
				}
				catch (InvalidOperationException)
				{
				}
			}
		};
		OrbitSensBox.Text = Format(settings.CameraOrbitSensitivity);
		PanSensBox.Text = Format(settings.CameraPanSensitivity);
		ZoomSensBox.Text = Format(settings.CameraZoomSensitivity);
		MoveSnapBox.Text = Format(settings.TranslationSnap);
		RotateSnapBox.Text = Format(settings.RotationSnapDegrees);
		ScaleSnapBox.Text = Format(settings.ScalingSnap);
		LabelSizeBox.Text = Format(settings.LabelSize);
		GizmoSizeBox.Text = Format(settings.GizmoSize);
		ShowLabelsCheck.IsChecked = settings.ShowNameLabels;
		RendererCombo.SelectedIndex = (string.Equals(settings.RendererApi, "Disabled", StringComparison.OrdinalIgnoreCase) ? 1 : 0);
		GameDirBox.Text = settings.GameDirectory;
		_allProcessTypes = Enum.GetValues<T2RProcessTypes>().Distinct().OrderBy<T2RProcessTypes, string>((T2RProcessTypes t) => t.ToString(), StringComparer.OrdinalIgnoreCase)
			.ToList();
		foreach (T2RProcessTypes allProcessType in _allProcessTypes)
		{
			_colors[allProcessType] = ProcessTypeColors.ToWpfColor(allProcessType);
		}
		BuildColorList();
	}

	private static string Format(float value)
	{
		return value.ToString(CultureInfo.InvariantCulture);
	}

	private static float Parse(string text, float fallback, float min, float max)
	{
		if (!float.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var result))
		{
			return fallback;
		}
		if (!float.IsFinite(result))
		{
			return fallback;
		}
		return Math.Clamp(result, min, max);
	}

	private void BuildColorList()
	{
		string text = ColorSearchBox.Text.Trim();
		ColorList.Items.Clear();
		foreach (T2RProcessTypes allProcessType in _allProcessTypes)
		{
			string text2 = allProcessType.ToString();
			if (text.Length <= 0 || text2.Contains(text, StringComparison.OrdinalIgnoreCase))
			{
				DockPanel dockPanel = new DockPanel
				{
					Margin = new Thickness(0.0, 0.0, 0.0, 4.0)
				};
				Button button = new Button
				{
					Width = 34.0,
					Height = 20.0,
					Style = (Style)FindResource("SwatchButton"),
					Background = new SolidColorBrush(_colors[allProcessType]),
					Tag = allProcessType,
					ToolTip = "Change colour",
					Margin = new Thickness(0.0, 0.0, 10.0, 0.0)
				};
				button.Click += Swatch_Click;
				DockPanel.SetDock(button, Dock.Left);
				dockPanel.Children.Add(button);
				dockPanel.Children.Add(new TextBlock
				{
					Text = text2,
					VerticalAlignment = VerticalAlignment.Center,
					FontSize = 12.0
				});
				ColorList.Items.Add(dockPanel);
			}
		}
	}

	private void ColorSearch_TextChanged(object sender, TextChangedEventArgs e)
	{
		BuildColorList();
	}

	private void Swatch_Click(object sender, RoutedEventArgs e)
	{
		if (sender is Button { Tag: var tag } button && tag is T2RProcessTypes key)
		{
			Color initial = _colors[key];
			Color? color = ColorPickerWindow.PickColor(this, initial, key.ToString());
			if (color.HasValue)
			{
				_colors[key] = color.Value;
				button.Background = new SolidColorBrush(color.Value);
			}
		}
	}

	private void ResetColors_Click(object sender, RoutedEventArgs e)
	{
		foreach (T2RProcessTypes allProcessType in _allProcessTypes)
		{
			ColorVect colorVect = ProcessTypeColors.Default(allProcessType);
			_colors[allProcessType] = Color.FromRgb((byte)Math.Clamp(colorVect.Red * 255f, 0f, 255f), (byte)Math.Clamp(colorVect.Green * 255f, 0f, 255f), (byte)Math.Clamp(colorVect.Blue * 255f, 0f, 255f));
		}
		BuildColorList();
	}

	private void Browse_Click(object sender, RoutedEventArgs e)
	{
		OpenFolderDialog openFolderDialog = new OpenFolderDialog
		{
			Title = "Select The Last of Us Part II install directory",
			InitialDirectory = GameDirBox.Text
		};
		if (openFolderDialog.ShowDialog() == true)
		{
			GameDirBox.Text = openFolderDialog.FolderName;
		}
	}

	private void Save_Click(object sender, RoutedEventArgs e)
	{
		_settings.CameraOrbitSensitivity = Parse(OrbitSensBox.Text, _settings.CameraOrbitSensitivity, 0.05f, 10f);
		_settings.CameraPanSensitivity = Parse(PanSensBox.Text, _settings.CameraPanSensitivity, 0.05f, 10f);
		_settings.CameraZoomSensitivity = Parse(ZoomSensBox.Text, _settings.CameraZoomSensitivity, 0.05f, 10f);
		_settings.TranslationSnap = Parse(MoveSnapBox.Text, _settings.TranslationSnap, 0.001f, 100f);
		_settings.RotationSnapDegrees = Parse(RotateSnapBox.Text, _settings.RotationSnapDegrees, 0.1f, 180f);
		_settings.ScalingSnap = Parse(ScaleSnapBox.Text, _settings.ScalingSnap, 0.001f, 100f);
		_settings.LabelSize = Parse(LabelSizeBox.Text, _settings.LabelSize, 0.005f, 0.1f);
		_settings.GizmoSize = Parse(GizmoSizeBox.Text, _settings.GizmoSize, 0.02f, 1f);
		_settings.ShowNameLabels = ShowLabelsCheck.IsChecked == true;
		_settings.RendererApi = ((RendererCombo.SelectedIndex == 1) ? "Disabled" : (string.Equals(_settings.RendererApi, "Disabled", StringComparison.OrdinalIgnoreCase) ? "Auto" : _settings.RendererApi));
		_settings.GameDirectory = GameDirBox.Text;
		_settings.ProcessTypeColors.Clear();
		foreach (KeyValuePair<T2RProcessTypes, Color> color3 in _colors)
		{
			color3.Deconstruct(out var key, out var value);
			T2RProcessTypes processType = key;
			Color color = value;
			Color color2 = ProcessTypeColors.ToWpfDefaultColor(processType);
			if (!(color == color2))
			{
				_settings.ProcessTypeColors[processType.ToString()] = $"#{color.R:X2}{color.G:X2}{color.B:X2}";
			}
		}
		base.DialogResult = true;
	}

	private void Cancel_Click(object sender, RoutedEventArgs e)
	{
		base.DialogResult = false;
	}

	[DebuggerNonUserCode]
	[GeneratedCode("PresentationBuildTasks", "10.0.10.0")]
	public void InitializeComponent()
	{
		if (!_contentLoaded)
		{
			_contentLoaded = true;
			Uri resourceLocator = new Uri("/TLOUSceneEditor;component/ui/settingswindow.xaml", UriKind.Relative);
			Application.LoadComponent(this, resourceLocator);
		}
	}

	[DebuggerNonUserCode]
	[GeneratedCode("PresentationBuildTasks", "10.0.10.0")]
	[EditorBrowsable(EditorBrowsableState.Never)]
	void IComponentConnector.Connect(int connectionId, object target)
	{
		switch (connectionId)
		{
		case 1:
			OrbitSensBox = (TextBox)target;
			break;
		case 2:
			PanSensBox = (TextBox)target;
			break;
		case 3:
			ZoomSensBox = (TextBox)target;
			break;
		case 4:
			MoveSnapBox = (TextBox)target;
			break;
		case 5:
			RotateSnapBox = (TextBox)target;
			break;
		case 6:
			ScaleSnapBox = (TextBox)target;
			break;
		case 7:
			ShowLabelsCheck = (CheckBox)target;
			break;
		case 8:
			LabelSizeBox = (TextBox)target;
			break;
		case 9:
			GizmoSizeBox = (TextBox)target;
			break;
		case 10:
			RendererCombo = (ComboBox)target;
			break;
		case 11:
			((Button)target).Click += Browse_Click;
			break;
		case 12:
			GameDirBox = (TextBox)target;
			break;
		case 13:
			((Button)target).Click += ResetColors_Click;
			break;
		case 14:
			ColorSearchBox = (TextBox)target;
			ColorSearchBox.TextChanged += ColorSearch_TextChanged;
			break;
		case 15:
			ColorList = (ItemsControl)target;
			break;
		case 16:
			((Button)target).Click += Cancel_Click;
			break;
		case 17:
			((Button)target).Click += Save_Click;
			break;
		default:
			_contentLoaded = true;
			break;
		}
	}
}
