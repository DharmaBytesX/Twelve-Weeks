using System.Collections.Generic;
using System.Linq;
using System.Numerics;

namespace TLOUSceneEditor.Core;

public class RegionTreeInfo
{
	public static class TagKeys
	{
		public const ulong ObservedBy = 960346203759766679uL;

		public const ulong UniversalZero = 8415387489477942148uL;

		public const ulong ProneHidingSpace = 15903039832000899700uL;

		public const ulong ChainedInfRgn = 7881469136535104639uL;

		public const ulong NpcPerceptionDarkness = 1469283538981883372uL;

		public const ulong PursueRegion = 11789600199441636386uL;

		public const ulong PursueRegionAlt = 17084036100902730506uL;

		public const ulong SafeSpawnA = 1719559511321284203uL;

		public const ulong SafeSpawnB = 15954648318244057488uL;

		public const ulong StateScript = 14848776067067198830uL;
	}

	public List<RegionInfo> Regions = new List<RegionInfo>();

	public Vector3 GridOrigin;

	public Vector3 GridSize;

	public int GridDimX = 1;

	public int GridDimY = 1;

	public int GridDimZ = 1;

	public bool Dirty;

	public bool GeometryDirty;

	public const ulong SidPlayer = 5008278420455340480uL;

	public const ulong SidNpc = 2375878709367000176uL;

	public const ulong SidProneStateScript = 2803618851611121115uL;

	public const ulong ProneAuxSid = 12397685846976306776uL;

	public RegionTreeInfo DeepClone()
	{
		RegionTreeInfo regionTreeInfo = new RegionTreeInfo();
		regionTreeInfo.GridOrigin = GridOrigin;
		regionTreeInfo.GridSize = GridSize;
		regionTreeInfo.GridDimX = GridDimX;
		regionTreeInfo.GridDimY = GridDimY;
		regionTreeInfo.GridDimZ = GridDimZ;
		regionTreeInfo.Dirty = Dirty;
		regionTreeInfo.GeometryDirty = GeometryDirty;
		regionTreeInfo.Regions.AddRange(Regions.Select((RegionInfo r) => r.Clone()));
		return regionTreeInfo;
	}
}
