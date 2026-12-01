using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Text;

namespace TLOUSceneEditor.Core;

public class NavMeshInfo
{
	public string LoginItemName = "";

	public string Name = "";

	public Vector3 WorldPosition;

	public List<NavPoly> Polys = new List<NavPoly>();

	public List<NavLink> Links = new List<NavLink>();

	public List<NavEdge> Edges = new List<NavEdge>();

	public List<ulong> Symbols = new List<ulong>();

	public List<HashSet<int>> PostsRows = new List<HashSet<int>>();

	public List<List<NavOptionEntry>> OptionSets = new List<List<NavOptionEntry>>();

	public Vector3 GridScale;

	public NavHeightmap Heightmap = new NavHeightmap();

	public bool Dirty;

	public bool GeometryDirty;

	public bool VisibleInViewport = true;

	public int OriginalPolyCount;

	public Vector3 AabbHalfExtent
	{
		get
		{
			if (Polys.Count == 0)
			{
				return Vector3.One;
			}
			Vector3 vector = new Vector3(float.MaxValue);
			Vector3 vector2 = new Vector3(float.MinValue);
			foreach (NavPoly poly in Polys)
			{
				for (int i = 0; i < poly.VertexCount; i++)
				{
					vector = Vector3.Min(vector, poly.Verts[i]);
					vector2 = Vector3.Max(vector2, poly.Verts[i]);
				}
			}
			return (vector2 - vector) * 0.5f;
		}
	}

	public NavMeshInfo DeepClone()
	{
		NavMeshInfo navMeshInfo = new NavMeshInfo();
		navMeshInfo.LoginItemName = LoginItemName;
		navMeshInfo.Name = Name;
		navMeshInfo.WorldPosition = WorldPosition;
		navMeshInfo.GridScale = GridScale;
		navMeshInfo.Dirty = Dirty;
		navMeshInfo.GeometryDirty = GeometryDirty;
		navMeshInfo.VisibleInViewport = VisibleInViewport;
		navMeshInfo.OriginalPolyCount = OriginalPolyCount;
		navMeshInfo.Heightmap = new NavHeightmap
		{
			OriginX = Heightmap.OriginX,
			OriginY = Heightmap.OriginY,
			OriginZ = Heightmap.OriginZ,
			Width = Heightmap.Width,
			Height = Heightmap.Height,
			MaxValue = Heightmap.MaxValue,
			Texels = (byte[])Heightmap.Texels.Clone(),
			CoverageMask = (byte[])Heightmap.CoverageMask.Clone(),
			StanceMask = (byte[])Heightmap.StanceMask.Clone()
		};
		navMeshInfo.Polys.AddRange(Polys.Select((NavPoly p) => p.Clone()));
		navMeshInfo.Links.AddRange(Links.Select((NavLink l) => new NavLink
		{
			Sid = l.Sid,
			PolyA = l.PolyA,
			PolyB = l.PolyB
		}));
		navMeshInfo.Edges.AddRange(Edges.Select((NavEdge e) => e.Clone()));
		navMeshInfo.Symbols.AddRange(Symbols);
		navMeshInfo.PostsRows.AddRange(PostsRows.Select((HashSet<int> r) => new HashSet<int>(r)));
		navMeshInfo.OptionSets.AddRange(OptionSets.Select((List<NavOptionEntry> s) => s.Select((NavOptionEntry o) => o.Clone()).ToList()));
		return navMeshInfo;
	}

	public static ulong Sid(string value)
	{
		ulong num = 14695981039346656037uL;
		byte[] bytes = Encoding.UTF8.GetBytes(value);
		foreach (byte b in bytes)
		{
			num = (num ^ b) * 1099511628211L;
		}
		return num;
	}
}
