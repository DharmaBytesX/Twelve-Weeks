using System.Collections.Generic;
using System.Numerics;
using Egodystonic.TinyFFR.World;
using TLOUSceneEditor.Core;

namespace TLOUSceneEditor.Viewport;

/// <summary>One placed piece of imported level geometry (a prop / mesh instance): what the hierarchy lists and the viewport can pick.</summary>
public sealed class MapItem
{
	public int Index;

	public string Name = "";

	/// <summary>Mesh name without the trailing "-N" instance suffix (hierarchy grouping key).</summary>
	public string BaseName = "";

	/// <summary>Package file this instance came from.</summary>
	public string Source = "";

	public Matrix4x4 Transform = Matrix4x4.Identity;

	/// <summary>World matrix as read from the level pak (the pipeline's starting point); Transform = BaseTransform * the saved "transform" geoedit.</summary>
	public Matrix4x4 BaseTransform = Matrix4x4.Identity;

	/// <summary>True while Transform differs from BaseTransform (moved / rotated / scaled with Enable editing).</summary>
	public bool Moved => Transform != BaseTransform;

	public List<MeshData> Meshes = new List<MeshData>();

	public List<ModelInstance> Instances = new List<ModelInstance>();

	public Vector3 BoundsMin;

	public Vector3 BoundsMax;

	public long Triangles;

	/// <summary>grass / weed / plant / leaf card (ViewportHost.IsVegetationCard): drawn in Textured only, never a click / placement surface.</summary>
	public bool VegCard;

	/// <summary>File offset of the placement record in the level pak (level_edit.py "offsets" / "obb_of"), -1 = unknown.</summary>
	public long RecordOffset = -1;

	/// <summary>file offset of the placement record (lightmap draw items, LevelLightmap.PlacementUv2), -1 = unknown.</summary>
	public long PlacementOffset = -1;

	/// <summary>Editor-only preview offset (move / yaw) for a level_edit spec; the level itself is not changed.</summary>
	public Vector3 PendingMove;

	public float PendingYawDegrees;

	/// <summary>Move / yaw last written to the pending edits file (climb edges follow from this state).</summary>
	public Vector3 AppliedMove;

	public float AppliedYaw;

	/// <summary>Hierarchy eye toggle: not drawn, not pickable.</summary>
	public bool Hidden;

	/// <summary>Hierarchy lock toggle: not pickable in the scene view.</summary>
	public bool Locked;

	public int Vertices;

	public Vector3 Position => Transform.Translation;

	public Vector3 Center => (BoundsMin + BoundsMax) * 0.5f;

	public Vector3 Size => BoundsMax - BoundsMin;

	public override string ToString()
	{
		return Name;
	}
}
