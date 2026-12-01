using System.Numerics;

namespace TLOUSceneEditor.Core;

public class CoverOutline
{
	public Vector3 P0;

	public Vector3 P1;

	public Vector3 N = Vector3.UnitY;

	public ushort Type = 9;

	public CoverOutline Clone()
	{
		return (CoverOutline)MemberwiseClone();
	}
}
