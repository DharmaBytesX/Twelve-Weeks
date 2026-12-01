using System;
using System.CodeDom.Compiler;
using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Markup;

namespace TLOUSceneEditor.UI;

public class ThemedMessageBox : Window, IComponentConnector
{
	private bool _result;

	internal TextBlock TitleText;

	internal TextBlock MessageText;

	internal Button SecondaryButton;

	internal Button PrimaryButton;

	private bool _contentLoaded;

	private ThemedMessageBox()
	{
		InitializeComponent();
		base.MouseLeftButtonDown += delegate(object _, MouseButtonEventArgs e)
		{
			if (e.ButtonState == MouseButtonState.Pressed)
			{
				DragMove();
			}
		};
		base.KeyDown += delegate(object _, KeyEventArgs e)
		{
			if (e.Key == Key.Escape)
			{
				Close();
			}
			if (e.Key == Key.Return)
			{
				Primary_Click(this, new RoutedEventArgs());
			}
		};
	}

	public static void Show(Window? owner, string message, string title)
	{
		if (Environment.GetEnvironmentVariable("T2R_EDITOR_QUIET") == "1")
		{
			// quiet test launch: a dialog would pop up over whatever the user is doing - log it instead
			TLOUSceneEditor.Core.Log.Warn($"(quiet) {title}: {message}");
			return;
		}
		ThemedMessageBox themedMessageBox = Create(owner, message, title);
		themedMessageBox.PrimaryButton.Content = "OK";
		themedMessageBox.ShowDialog();
	}

	public static bool Confirm(Window? owner, string message, string title, string yesLabel = "Yes", string noLabel = "No")
	{
		ThemedMessageBox themedMessageBox = Create(owner, message, title);
		themedMessageBox.PrimaryButton.Content = yesLabel;
		themedMessageBox.SecondaryButton.Content = noLabel;
		themedMessageBox.SecondaryButton.Visibility = Visibility.Visible;
		themedMessageBox.ShowDialog();
		return themedMessageBox._result;
	}

	private static ThemedMessageBox Create(Window? owner, string message, string title)
	{
		return new ThemedMessageBox
		{
			Owner = (owner ?? Application.Current.MainWindow),
			TitleText = 
			{
				Text = title
			},
			MessageText = 
			{
				Text = message
			}
		};
	}

	private void Primary_Click(object sender, RoutedEventArgs e)
	{
		_result = true;
		Close();
	}

	private void Secondary_Click(object sender, RoutedEventArgs e)
	{
		_result = false;
		Close();
	}

	[DebuggerNonUserCode]
	[GeneratedCode("PresentationBuildTasks", "10.0.10.0")]
	public void InitializeComponent()
	{
		if (!_contentLoaded)
		{
			_contentLoaded = true;
			Uri resourceLocator = new Uri("/TLOUSceneEditor;component/ui/themedmessagebox.xaml", UriKind.Relative);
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
			MessageText = (TextBlock)target;
			break;
		case 3:
			SecondaryButton = (Button)target;
			SecondaryButton.Click += Secondary_Click;
			break;
		case 4:
			PrimaryButton = (Button)target;
			PrimaryButton.Click += Primary_Click;
			break;
		default:
			_contentLoaded = true;
			break;
		}
	}
}
