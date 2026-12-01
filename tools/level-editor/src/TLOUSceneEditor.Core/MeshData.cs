using System.Collections.Generic;
using System.Numerics;

namespace TLOUSceneEditor.Core;

public class MeshData
{
	public string Name = "";

	/// <summary>the whole submesh path string ("...asset.ma|LOD_Group_1|LOD_1|bush_LOD1|..."): LOD level / shadow proxy tokens (PackageReader.DrawnSubmeshes).</summary>
	public string SourcePath = "";

	/// <summary>File offset of this submesh's record in the level pak (-1 = unknown): identifies the submesh when names repeat (geoedits "sm_offset", level_edit cut_off).</summary>
	public long FileOffset = -1;

	/// <summary>Submesh header AABB (min xyz, max xyz) as the file stores it - the editor matches it against a placement record's AABB (Part I levels).</summary>
	public Vector3 HdrMin, HdrMax;

	public List<Vector3> Vertices = new List<Vector3>();

	public List<int> Indices = new List<int>();

	/// <summary>UV0 per vertex (stream type 65), null when the submesh has none / not read. Used by the Textured draw mode.</summary>
	public List<Vector2>? UVs;

	/// <summary>the submesh material (submesh +0x48), null = unknown.</summary>
	public MapMaterial? Material;

	/// <summary>submesh +0xB0 (TLOU2 format 0x39 only): StringId64 of the material the submesh really uses, "path:default". When the pak
	/// stores the "MATERIAL MISSING" placeholder (shared/utilities/rainbow) at +0x48, the game finds the real material by this id in any loaded
	/// pak (ViewportHost.ResolveMaterialRemaps). 0 = not read.</summary>
	public ulong MaterialId;

	/// <summary>the material the pak itself stores at +0x48, kept when ResolveMaterialRemaps replaced Material.</summary>
	public MapMaterial? PakMaterial;

	/// <summary>vertex shader input slots other than position / UV0, per vertex x 4 floats (LayerBlend): slot 7 = colour set 0
	/// (stream semantic 4, 0x04 half / 0x44 quantized), slot 8 = colour set 1 (semantic 6), slot 2 = UV (semantic 0x0c), slot 4 = UV
	/// (semantic 0x0b). Read in Textured mode only; null when the submesh has none.</summary>
	public Dictionary<int, float[]>? Streams;
}
