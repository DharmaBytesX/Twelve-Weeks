using System.ComponentModel;
using System.Windows.Media;
using TLOUSceneEditor.Core;
using TLOUSceneEditor.Editing;
using TLOUSceneEditor.Viewport;

namespace TLOUSceneEditor.UI;

public sealed class RegionRow : INotifyPropertyChanged
{
	private readonly RegionDocument _regionDoc;

	public RegionInfo Region { get; }

	public string DisplayName => Region.Name;

	public string Detail
	{
		get
		{
			if (!Region.IsPoint)
			{
				return $"{Region.Corners.Count}";
			}
			return "point";
		}
	}

	public Brush SwatchBrush
	{
		get
		{
			uint num = ViewportHost.RegionFamilyRgb(RegionDocument.FamilyOf(Region));
			return new SolidColorBrush(Color.FromRgb((byte)(num >> 16), (byte)(num >> 8), (byte)num));
		}
	}

	public string RowTip
	{
		get
		{
			string value = RegionDocument.FamilyLabel(RegionDocument.FamilyOf(Region));
			string value2 = ((Region.ObservedBy == 2375878709367000176L) ? "npc" : "player");
			string value3 = (Region.IsPoint ? $"point at ({Region.PointPos.X:F1}, {Region.PointPos.Y:F1}, {Region.PointPos.Z:F1})  ·  radius {Region.PointRadius:F1}" : $"{Region.Corners.Count} corners  ·  {Region.Volumes.Count} volumes");
			return $"{Region.Name}\n{value}  ·  observed by {value2}\n{value3}";
		}
	}

	public bool IsVisible
	{
		get
		{
			return Region.VisibleInViewport;
		}
		set
		{
			_regionDoc.SetVisibility(Region, value);
		}
	}

	public event PropertyChangedEventHandler? PropertyChanged;

	public RegionRow(RegionDocument regionDoc, RegionInfo region)
	{
		_regionDoc = regionDoc;
		Region = region;
	}

	public void Refresh()
	{
		this.PropertyChanged?.Invoke(this, new PropertyChangedEventArgs("DisplayName"));
		this.PropertyChanged?.Invoke(this, new PropertyChangedEventArgs("Detail"));
		this.PropertyChanged?.Invoke(this, new PropertyChangedEventArgs("SwatchBrush"));
		this.PropertyChanged?.Invoke(this, new PropertyChangedEventArgs("RowTip"));
		this.PropertyChanged?.Invoke(this, new PropertyChangedEventArgs("IsVisible"));
	}
}
