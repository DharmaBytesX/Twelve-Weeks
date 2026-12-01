using System.Collections.Generic;
using System.Linq;
using System.Numerics;

namespace TLOUSceneEditor.Core;

public class NavPoly
{
	public byte VertexCount = 4;

	public Vector3[] Verts = new Vector3[4];

	public short OptionsIdx = 1;

	public List<long> RegisteredEdges = new List<long>();

	public (ushort Id, ushort Quant)[]? Proximity;

	public NavPoly Clone()
	{
		NavPoly obj = (NavPoly)MemberwiseClone();
		obj.Verts = (Vector3[])Verts.Clone();
		obj.RegisteredEdges = new List<long>(RegisteredEdges);
		obj.Proximity = Proximity?.ToArray();
		return obj;
	}
}
