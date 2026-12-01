using System;
using System.CodeDom.Compiler;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Markup;
using System.Windows.Media;

namespace TLOUSceneEditor.UI;

public class ColorPickerWindow : Window, IComponentConnector
{
	private bool _updating;

	internal TextBlock TitleText;

	internal Border PreviewSwatch;

	internal Slider RedSlider;

	internal Slider GreenSlider;

	internal Slider BlueSlider;

	internal TextBox HexBox;

	private bool _contentLoaded;

	private Color CurrentColor => Color.FromRgb((byte)RedSlider.Value, (byte)GreenSlider.Value, (byte)BlueSlider.Value);

	private ColorPickerWindow(Window owner, Color initial, string title)
	{
		InitializeComponent();
		base.Owner = owner;
		TitleText.Text = title;
		_updating = true;
		RedSlider.Value = (int)initial.R;
		GreenSlider.Value = (int)initial.G;
		BlueSlider.Value = (int)initial.B;
		_updating = false;
		UpdatePreview(updateHex: true);
	}

	public static Color? PickColor(Window owner, Color initial, string title)
	{
		ColorPickerWindow colorPickerWindow = new ColorPickerWindow(owner, initial, title);
		if (colorPickerWindow.ShowDialog() != true)
		{
			return null;
		}
		return colorPickerWindow.CurrentColor;
	}

	private void Channel_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
	{
		if (!_updating)
		{
			UpdatePreview(updateHex: true);
		}
	}

	private void Hex_Changed(object sender, TextChangedEventArgs e)
	{
		if (!_updating)
		{
			string text = HexBox.Text.Trim().TrimStart('#');
			if (text.Length == 6 && uint.TryParse(text, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var result))
			{
				_updating = true;
				RedSlider.Value = (int)(byte)(result >> 16);
				GreenSlider.Value = (int)(byte)(result >> 8);
				BlueSlider.Value = (int)(byte)result;
				_updating = false;
				UpdatePreview(updateHex: false);
			}
		}
	}

	private void UpdatePreview(bool updateHex)
	{
		Color currentColor = CurrentColor;
		PreviewSwatch.Background = new SolidColorBrush(currentColor);
		if (updateHex)
		{
			_updating = true;
			HexBox.Text = $"#{currentColor.R:X2}{currentColor.G:X2}{currentColor.B:X2}";
			_updating = false;
		}
	}

	private void Ok_Click(object sender, RoutedEventArgs e)
	{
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
			Uri resourceLocator = new Uri("/TLOUSceneEditor;component/ui/colorpickerwindow.xaml", UriKind.Relative);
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
			TitleText = (TextBlock)target;
			break;
		case 2:
			PreviewSwatch = (Border)target;
			break;
		case 3:
			RedSlider = (Slider)target;
			RedSlider.ValueChanged += Channel_Changed;
			break;
		case 4:
			GreenSlider = (Slider)target;
			GreenSlider.ValueChanged += Channel_Changed;
			break;
		case 5:
			BlueSlider = (Slider)target;
			BlueSlider.ValueChanged += Channel_Changed;
			break;
		case 6:
			HexBox = (TextBox)target;
			HexBox.TextChanged += Hex_Changed;
			break;
		case 7:
			((Button)target).Click += Cancel_Click;
			break;
		case 8:
			((Button)target).Click += Ok_Click;
			break;
		default:
			_contentLoaded = true;
			break;
		}
	}
}
