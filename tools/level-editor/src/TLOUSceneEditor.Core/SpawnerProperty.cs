namespace TLOUSceneEditor.Core;

public class SpawnerProperty
{
	public string PropertyName { get; set; } = "";

	public string DataType { get; set; } = "";

	public string DataValue { get; set; } = "";

	public SpawnerProperty Clone()
	{
		return new SpawnerProperty
		{
			PropertyName = PropertyName,
			DataType = DataType,
			DataValue = DataValue
		};
	}

	public override string ToString()
	{
		return PropertyName;
	}
}
