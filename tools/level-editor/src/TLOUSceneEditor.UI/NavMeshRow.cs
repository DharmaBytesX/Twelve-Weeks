using System.ComponentModel;
using System.Windows.Media;
using TLOUSceneEditor.Core;
using TLOUSceneEditor.Editing;

namespace TLOUSceneEditor.UI;

public sealed class NavMeshRow : INotifyPropertyChanged
{
	private readonly NavMeshDocument _navDoc;

	public NavMeshInfo Mesh { get; }

	public string DisplayName
	{
		get
		{
			if (Mesh.Name.Length <= 0)
			{
				return Mesh.LoginItemName;
			}
			return Mesh.Name;
		}
	}

	public string Detail => $"{Mesh.Polys.Count}";

	public Brush SwatchBrush { get; }

	public string RowTip => $"{Mesh.LoginItemName}\n{Mesh.Polys.Count} polys  ·  {Mesh.Edges.Count} edges  ·  {Mesh.OptionSets.Count} option sets  ·  {Mesh.Links.Count} links\nWorld ({Mesh.WorldPosition.X:F1}, {Mesh.WorldPosition.Y:F1}, {Mesh.WorldPosition.Z:F1})" + ((Mesh.Dirty || Mesh.GeometryDirty) ? "\nEdited (rebuilt from scratch on export)" : "");

	public bool IsVisible
	{
		get
		{
			return Mesh.VisibleInViewport;
		}
		set
		{
			_navDoc.SetVisibility(Mesh, value);
		}
	}

	public event PropertyChangedEventHandler? PropertyChanged;

	public NavMeshRow(NavMeshDocument navDoc, NavMeshInfo mesh, Color color)
	{
		_navDoc = navDoc;
		Mesh = mesh;
		SwatchBrush = new SolidColorBrush(color);
	}

	public void Refresh()
	{
		this.PropertyChanged?.Invoke(this, new PropertyChangedEventArgs("DisplayName"));
		this.PropertyChanged?.Invoke(this, new PropertyChangedEventArgs("Detail"));
		this.PropertyChanged?.Invoke(this, new PropertyChangedEventArgs("RowTip"));
		this.PropertyChanged?.Invoke(this, new PropertyChangedEventArgs("IsVisible"));
	}
}
