using System.Numerics;

namespace TLOUSceneEditor.Core;

public class CoverEdge
{
	public Vector3 P0;

	public Vector3 P1;

	public Vector3 NUp = Vector3.UnitY;

	public Vector3 NFace;

	public byte Flags0;

	public byte Flags1;

	public byte Flags2;

	public byte Flags3;

	public ushort PrevIndex = ushort.MaxValue;

	public ushort NextIndex = ushort.MaxValue;

	/// <summary>Where the edge came from (editor only, never written to a pak): 0 stock / level, 1 rail + window generator (p1_rail_vault.py), 2 pile (p1_pile_edges.py), 3 ledge (p1_ledge_edges.py), 4 drawn in the editor.</summary>
	public byte Src;

	public bool IsGenerated => Src >= 1 && Src <= 3;

	public static string SourceName(byte src) => src switch { 1 => "generated: rails + windows (p1_rail_vault.py)", 2 => "generated: box pile (p1_pile_edges.py)", 3 => "generated: ledges (p1_ledge_edges.py)", 4 => "drawn in the editor (user edges file)", _ => "stock (level pak)" };

	public CoverEdge Clone()
	{
		return (CoverEdge)MemberwiseClone();
	}
}
