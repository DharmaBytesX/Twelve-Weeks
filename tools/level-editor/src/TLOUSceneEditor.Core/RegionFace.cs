using System.Numerics;

namespace TLOUSceneEditor.Core;

public class RegionFace
{
	public float[] Rot = new float[9];

	public Vector3 Trans;

	public float[] Quad = new float[8];

	public RegionFace Clone()
	{
		RegionFace regionFace = new RegionFace
		{
			Trans = Trans
		};
		Rot.CopyTo(regionFace.Rot, 0);
		Quad.CopyTo(regionFace.Quad, 0);
		return regionFace;
	}
}
