namespace TLOUSceneEditor.Core;

public class RegionTag
{
	public ulong Key;

	public bool IsSid;

	public ulong Sid;

	public int Int;

	public RegionTag Clone()
	{
		return (RegionTag)MemberwiseClone();
	}
}
