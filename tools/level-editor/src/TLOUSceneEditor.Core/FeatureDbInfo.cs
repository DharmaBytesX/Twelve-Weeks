using System.Collections.Generic;
using System.Linq;

namespace TLOUSceneEditor.Core;

public class FeatureDbInfo
{
	public List<CoverEdge> Edges = new List<CoverEdge>();

	public List<CoverPost> Posts = new List<CoverPost>();

	public List<CoverOutline> Outlines = new List<CoverOutline>();

	public CarriedTree? TreeA;

	public CarriedTree? TreeB;

	public CarriedTree? TreeC;

	public bool Dirty;

	public bool IsEmpty
	{
		get
		{
			if (Edges.Count == 0 && Posts.Count == 0)
			{
				return Outlines.Count == 0;
			}
			return false;
		}
	}

	public FeatureDbInfo DeepClone()
	{
		FeatureDbInfo featureDbInfo = new FeatureDbInfo();
		featureDbInfo.Dirty = Dirty;
		featureDbInfo.TreeA = TreeA?.Clone();
		featureDbInfo.TreeB = TreeB?.Clone();
		featureDbInfo.TreeC = TreeC?.Clone();
		featureDbInfo.Edges.AddRange(Edges.Select((CoverEdge e) => e.Clone()));
		featureDbInfo.Posts.AddRange(Posts.Select((CoverPost p) => p.Clone()));
		featureDbInfo.Outlines.AddRange(Outlines.Select((CoverOutline o) => o.Clone()));
		return featureDbInfo;
	}
}
