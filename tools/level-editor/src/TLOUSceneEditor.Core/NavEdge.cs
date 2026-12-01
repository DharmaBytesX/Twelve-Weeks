using System.Numerics;

namespace TLOUSceneEditor.Core;

public class NavEdge
{
	public Vector3 A;

	public Vector3 B;

	public ulong SidA;

	public ulong SidB;

	public float XzLength;

	public byte Flag;

	public NavEdge Clone()
	{
		return (NavEdge)MemberwiseClone();
	}
}
