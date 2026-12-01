using System;
using System.CodeDom.Compiler;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Markup;
using TLOUSceneEditor.Editing;

namespace TLOUSceneEditor.UI;

public class ArrayToolWindow : Window, IComponentConnector
{
	internal TextBlock SubtitleText;

	internal ComboBox PatternCombo;

	internal TextBox CountBox;

	internal Label SpacingLabel;

	internal TextBox SpacingBox;

	internal StackPanel AxisPanel;

	internal ComboBox AxisCombo;

	internal StackPanel GridPanel;

	internal TextBox ColumnsBox;

	internal CheckBox AlignToCircleCheck;

	private bool _contentLoaded;

	public LayoutTools.ArrayOptions? Options { get; private set; }

	public ArrayToolWindow(Window owner, int selectionCount)
	{
		InitializeComponent();
		base.Owner = owner;
		SubtitleText.Text = ((selectionCount == 1) ? "The selected spawner becomes the first element of the array." : $"The {selectionCount} selected spawners become the first element of the array.");
	}

	private void Pattern_Changed(object sender, SelectionChangedEventArgs e)
	{
		if (base.IsInitialized)
		{
			ArrayPattern arrayPattern = SelectedPattern();
			AxisPanel.Visibility = ((arrayPattern != ArrayPattern.Line) ? Visibility.Collapsed : Visibility.Visible);
			GridPanel.Visibility = ((arrayPattern != ArrayPattern.Grid) ? Visibility.Collapsed : Visibility.Visible);
			AlignToCircleCheck.Visibility = ((arrayPattern != ArrayPattern.Circle) ? Visibility.Collapsed : Visibility.Visible);
			SpacingLabel.Content = ((arrayPattern == ArrayPattern.Circle) ? "Radius (m)" : "Spacing (m)");
		}
	}

	private ArrayPattern SelectedPattern()
	{
		return PatternCombo.SelectedIndex switch
		{
			1 => ArrayPattern.Circle, 
			2 => ArrayPattern.Grid, 
			_ => ArrayPattern.Line, 
		};
	}

	private void Create_Click(object sender, RoutedEventArgs e)
	{
		if (!TryParseInt(CountBox.Text, 2, 512, out var value))
		{
			RejectField("Count", "a whole number from 2 to 512");
			return;
		}
		if (!TryParseFloat(SpacingBox.Text, 0.01f, 10000f, out var value2))
		{
			RejectField(SpacingLabel.Content?.ToString() ?? "Spacing", "a number from 0.01 to 10000");
			return;
		}
		int value3 = 1;
		if (SelectedPattern() == ArrayPattern.Grid && !TryParseInt(ColumnsBox.Text, 1, 512, out value3))
		{
			RejectField("Columns", "a whole number from 1 to 512");
			return;
		}
		int selectedIndex = AxisCombo.SelectedIndex;
		Options = new LayoutTools.ArrayOptions(SelectedPattern(), value, value2, selectedIndex switch
		{
			0 => LayoutAxis.X, 
			1 => LayoutAxis.Y, 
			_ => LayoutAxis.Z, 
		}, value3, AlignToCircleCheck.IsChecked == true);
		base.DialogResult = true;
	}

	private void RejectField(string fieldName, string expectation)
	{
		ThemedMessageBox.Show(this, $"'{fieldName}' must be {expectation}.", "Array Duplicate");
	}

	private static bool TryParseInt(string text, int min, int max, out int value)
	{
		if (!int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out value) && !int.TryParse(text, NumberStyles.Integer, CultureInfo.CurrentCulture, out value))
		{
			return false;
		}
		value = Math.Clamp(value, min, max);
		return true;
	}

	private static bool TryParseFloat(string text, float min, float max, out float value)
	{
		if (!float.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value) && !float.TryParse(text, NumberStyles.Float, CultureInfo.CurrentCulture, out value))
		{
			return false;
		}
		if (!float.IsFinite(value))
		{
			return false;
		}
		value = Math.Clamp(value, min, max);
		return true;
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
			Uri resourceLocator = new Uri("/TLOUSceneEditor;component/ui/arraytoolwindow.xaml", UriKind.Relative);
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
			SubtitleText = (TextBlock)target;
			break;
		case 2:
			PatternCombo = (ComboBox)target;
			PatternCombo.SelectionChanged += Pattern_Changed;
			break;
		case 3:
			CountBox = (TextBox)target;
			break;
		case 4:
			SpacingLabel = (Label)target;
			break;
		case 5:
			SpacingBox = (TextBox)target;
			break;
		case 6:
			AxisPanel = (StackPanel)target;
			break;
		case 7:
			AxisCombo = (ComboBox)target;
			break;
		case 8:
			GridPanel = (StackPanel)target;
			break;
		case 9:
			ColumnsBox = (TextBox)target;
			break;
		case 10:
			AlignToCircleCheck = (CheckBox)target;
			break;
		case 11:
			((Button)target).Click += Cancel_Click;
			break;
		case 12:
			((Button)target).Click += Create_Click;
			break;
		default:
			_contentLoaded = true;
			break;
		}
	}
}
