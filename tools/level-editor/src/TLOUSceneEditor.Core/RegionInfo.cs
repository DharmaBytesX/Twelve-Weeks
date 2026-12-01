using System.Collections.Generic;
using System.Linq;
using System.Numerics;

namespace TLOUSceneEditor.Core;

public class RegionInfo
{
	public string Name = "";

	public List<RegionTag> Tags = new List<RegionTag>();

	public bool IsPoint;

	public List<List<RegionFace>> Volumes = new List<List<RegionFace>>();

	public List<Vector3> Corners = new List<Vector3>();

	public Vector3 PointPos;

	public Quaternion PointQuat = Quaternion.Identity;

	public float PointRadius = 2f;

	public bool VisibleInViewport = true;

	public ulong ObservedBy => Tags.FirstOrDefault((RegionTag t) => t.Key == 960346203759766679L)?.Sid ?? 5008278420455340480L;

	public RegionInfo Clone()
	{
		RegionInfo regionInfo = new RegionInfo();
		regionInfo.Name = Name;
		regionInfo.IsPoint = IsPoint;
		regionInfo.PointPos = PointPos;
		regionInfo.PointQuat = PointQuat;
		regionInfo.PointRadius = PointRadius;
		regionInfo.VisibleInViewport = VisibleInViewport;
		regionInfo.Tags.AddRange(Tags.Select((RegionTag t) => t.Clone()));
		regionInfo.Volumes.AddRange(Volumes.Select((List<RegionFace> v) => v.Select((RegionFace f) => f.Clone()).ToList()));
		regionInfo.Corners.AddRange(Corners);
		return regionInfo;
	}
}
