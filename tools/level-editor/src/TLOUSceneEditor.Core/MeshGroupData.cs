using System.Collections.Generic;
using System.Numerics;

namespace TLOUSceneEditor.Core;

public class MeshGroupData
{
	public string Name = "";

	/// <summary>Package file name this group was imported from.</summary>
	public string Source = "";

	public List<MeshData> Meshes = new List<MeshData>();

	public Matrix4x4 Transform = Matrix4x4.Identity;

	/// <summary>File offset of this instance's placement record (its 4x4 matrix) in the level pak, -1 = unknown.</summary>
	public long RecordOffset = -1;

	/// <summary>file offset of the placement record (the GEOMETRY_1 instance list entry): lightmap draw items at +0x98.</summary>
	public long PlacementOffset = -1;

	/// <summary>Asset name of the placed prop (without the instance suffix).</summary>
	public string AssetPath = "";
}
