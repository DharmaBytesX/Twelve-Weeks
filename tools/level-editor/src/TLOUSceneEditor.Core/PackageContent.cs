using System.Collections.Generic;

namespace TLOUSceneEditor.Core;

public class PackageContent
{
	public List<Spawner>? Spawners;

	public List<MeshGroupData>? MeshGroups;

	public bool GeometryIsActor;

	public List<string>? MeshGroupNames;

	public List<NavMeshInfo>? NavMeshes;

	public RegionTreeInfo? RegionTree;

	public LevelInfo? LevelInfo;

	public FeatureDbInfo? FeatureDb;
}
