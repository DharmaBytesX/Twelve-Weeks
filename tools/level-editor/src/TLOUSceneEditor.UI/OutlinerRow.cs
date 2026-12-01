using System.ComponentModel;
using System.Windows.Media;
using TLOUSceneEditor.Core;
using TLOUSceneEditor.Viewport;

namespace TLOUSceneEditor.UI;

public sealed class OutlinerRow : INotifyPropertyChanged
{
	public Spawner Spawner { get; }

	public string DisplayName => Spawner.SpawnerName;

	public Brush SwatchBrush => new SolidColorBrush(ProcessTypeColors.ToWpfColor(Spawner.ProcessType));

	public string SwatchTip => Spawner.ProcessType.ToString() + ((Spawner.ArtGroup.Length > 0) ? ("  ·  " + Spawner.ArtGroup) : "");

	public event PropertyChangedEventHandler? PropertyChanged;

	public OutlinerRow(Spawner spawner)
	{
		Spawner = spawner;
	}

	public void Refresh()
	{
		this.PropertyChanged?.Invoke(this, new PropertyChangedEventArgs("DisplayName"));
		this.PropertyChanged?.Invoke(this, new PropertyChangedEventArgs("SwatchBrush"));
		this.PropertyChanged?.Invoke(this, new PropertyChangedEventArgs("SwatchTip"));
	}
}
