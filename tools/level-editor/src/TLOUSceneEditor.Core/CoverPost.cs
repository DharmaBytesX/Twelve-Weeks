using System.Numerics;

namespace TLOUSceneEditor.Core;

public class CoverPost
{
	public Vector3 P0;

	public Vector3 P1;

	public Vector3 N0;

	public Vector3 N1;

	public ushort Flags;

	public CoverPost Clone()
	{
		return (CoverPost)MemberwiseClone();
	}
}
