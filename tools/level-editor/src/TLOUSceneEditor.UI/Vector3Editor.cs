using System;
using System.CodeDom.Compiler;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Numerics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Markup;

namespace TLOUSceneEditor.UI;

public class Vector3Editor : UserControl, IComponentConnector
{
	private Vector3 _value;

	private string _setX = "";

	private string _setY = "";

	private string _setZ = "";

	private bool _updating;

	internal TextBox XBox;

	internal TextBox YBox;

	internal TextBox ZBox;

	private bool _contentLoaded;

	public Vector3 Value
	{
		get
		{
			return _value;
		}
		set
		{
			_value = value;
			_updating = true;
			_setX = value.X.ToString("F3", CultureInfo.InvariantCulture);
			_setY = value.Y.ToString("F3", CultureInfo.InvariantCulture);
			_setZ = value.Z.ToString("F3", CultureInfo.InvariantCulture);
			XBox.Text = _setX;
			YBox.Text = _setY;
			ZBox.Text = _setZ;
			_updating = false;
		}
	}

	public event Action<Vector3>? ValueCommitted;

	public Vector3Editor()
	{
		InitializeComponent();
	}

	private void Box_KeyDown(object sender, KeyEventArgs e)
	{
		if (e.Key == Key.Return)
		{
			Commit();
			Keyboard.ClearFocus();
		}
	}

	private void Box_LostFocus(object sender, RoutedEventArgs e)
	{
		Commit();
	}

	private void Commit()
	{
		if (_updating || (XBox.Text == _setX && YBox.Text == _setY && ZBox.Text == _setZ))
		{
			return;
		}
		if (!TryParse(XBox.Text, out var value) || !TryParse(YBox.Text, out var value2) || !TryParse(ZBox.Text, out var value3))
		{
			Value = _value;
			return;
		}
		Vector3 vector = new Vector3((XBox.Text == _setX) ? _value.X : value, (YBox.Text == _setY) ? _value.Y : value2, (ZBox.Text == _setZ) ? _value.Z : value3);
		if (!(vector == _value))
		{
			_value = vector;
			this.ValueCommitted?.Invoke(vector);
		}
	}

	private static bool TryParse(string text, out float value)
	{
		if (!float.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value))
		{
			return float.TryParse(text, NumberStyles.Float, CultureInfo.CurrentCulture, out value);
		}
		return true;
	}

	[DebuggerNonUserCode]
	[GeneratedCode("PresentationBuildTasks", "10.0.10.0")]
	public void InitializeComponent()
	{
		if (!_contentLoaded)
		{
			_contentLoaded = true;
			Uri resourceLocator = new Uri("/TLOUSceneEditor;component/ui/vector3editor.xaml", UriKind.Relative);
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
			XBox = (TextBox)target;
			XBox.KeyDown += Box_KeyDown;
			XBox.LostFocus += Box_LostFocus;
			break;
		case 2:
			YBox = (TextBox)target;
			YBox.KeyDown += Box_KeyDown;
			YBox.LostFocus += Box_LostFocus;
			break;
		case 3:
			ZBox = (TextBox)target;
			ZBox.KeyDown += Box_KeyDown;
			ZBox.LostFocus += Box_LostFocus;
			break;
		default:
			_contentLoaded = true;
			break;
		}
	}
}
