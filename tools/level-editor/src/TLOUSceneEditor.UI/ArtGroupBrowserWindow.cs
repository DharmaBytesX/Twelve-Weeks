using System;
using System.CodeDom.Compiler;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Markup;
using Egodystonic.TinyFFR.Wpf;
using TLOUSceneEditor.Core;
using TLOUSceneEditor.Editing;
using TLOUSceneEditor.Viewport;

namespace TLOUSceneEditor.UI;

public class ArtGroupBrowserWindow : Window, IComponentConnector
{
	private readonly ViewportHost _viewport;

	private readonly EditorDocument _document;

	private readonly List<string> _allGroups;

	internal TextBox SearchBox;

	internal TextBlock CountText;

	internal ListBox GroupList;

	internal TinyFfrSceneView PreviewView;

	internal TextBlock PreviewHint;

	internal TextBlock SelectedNameText;

	internal Button UseButton;

	private bool _contentLoaded;

	public ArtGroupBrowserWindow(Window owner, ViewportHost viewport, EditorDocument document)
	{
		InitializeComponent();
		base.Owner = owner;
		_viewport = viewport;
		_document = document;
		_allGroups = LookDictionaries.GetAllKnownArtGroups();
		PreviewView.InternalRenderResolution = new Size(512.0, 512.0);
		base.Loaded += delegate
		{
			PreviewView.Compositor = _viewport.OpenPreview();
		};
		ApplyFilter();
	}

	private void ApplyFilter()
	{
		string text = SearchBox.Text.Trim();
		GroupList.Items.Clear();
		int num = 0;
		foreach (string allGroup in _allGroups)
		{
			if (text.Length <= 0 || allGroup.Contains(text, StringComparison.OrdinalIgnoreCase))
			{
				GroupList.Items.Add(allGroup);
				num++;
			}
		}
		CountText.Text = $"{num} of {_allGroups.Count} art groups";
	}

	private void SearchBox_TextChanged(object sender, TextChangedEventArgs e)
	{
		ApplyFilter();
	}

	private void GroupList_SelectionChanged(object sender, SelectionChangedEventArgs e)
	{
		if (GroupList.SelectedItem is string text)
		{
			SelectedNameText.Text = text;
			bool flag = _viewport.ShowPreviewArtGroup(text);
			PreviewHint.Text = (flag ? "" : "No meshes could be resolved for this art group.");
			PreviewHint.Visibility = (flag ? Visibility.Collapsed : Visibility.Visible);
		}
	}

	private void CopyName_Click(object sender, RoutedEventArgs e)
	{
		if (!(GroupList.SelectedItem is string text))
		{
			return;
		}
		try
		{
			Clipboard.SetText(text);
		}
		catch (Exception ex)
		{
			Log.Warn("Could not write to the clipboard: " + ex.Message);
		}
	}

	private void Use_Click(object sender, RoutedEventArgs e)
	{
		if (GroupList.SelectedItem is string text)
		{
			Spawner selected = _document.Selected;
			if (selected == null)
			{
				ThemedMessageBox.Show(this, "Select a spawner in the scene first.", "Art Group Browser");
				return;
			}
			Spawner beforeSnapshot = selected.Clone();
			selected.ArtGroup = text;
			_document.RecordSnapshotEdit(selected, beforeSnapshot, "Set art group");
			_document.NotifyChanged(selected);
			Log.Info($"Art group '{text}' applied to '{selected.SpawnerName}'.");
		}
	}

	private void Window_Closing(object sender, CancelEventArgs e)
	{
		PreviewView.Compositor = null;
		_viewport.ClosePreview();
	}

	[DebuggerNonUserCode]
	[GeneratedCode("PresentationBuildTasks", "10.0.10.0")]
	public void InitializeComponent()
	{
		if (!_contentLoaded)
		{
			_contentLoaded = true;
			Uri resourceLocator = new Uri("/TLOUSceneEditor;component/ui/artgroupbrowserwindow.xaml", UriKind.Relative);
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
			((ArtGroupBrowserWindow)target).Closing += Window_Closing;
			break;
		case 2:
			SearchBox = (TextBox)target;
			SearchBox.TextChanged += SearchBox_TextChanged;
			break;
		case 3:
			CountText = (TextBlock)target;
			break;
		case 4:
			GroupList = (ListBox)target;
			GroupList.SelectionChanged += GroupList_SelectionChanged;
			break;
		case 5:
			PreviewView = (TinyFfrSceneView)target;
			break;
		case 6:
			PreviewHint = (TextBlock)target;
			break;
		case 7:
			SelectedNameText = (TextBlock)target;
			break;
		case 8:
			((Button)target).Click += CopyName_Click;
			break;
		case 9:
			UseButton = (Button)target;
			UseButton.Click += Use_Click;
			break;
		default:
			_contentLoaded = true;
			break;
		}
	}
}
