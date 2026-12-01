using System;

namespace TLOUSceneEditor.Core;

public class NavHeightmap
{
	public float OriginX;

	public float OriginY;

	public float OriginZ;

	public int Width;

	public int Height;

	public uint MaxValue;

	public byte[] Texels = Array.Empty<byte>();

	public byte[] CoverageMask = Array.Empty<byte>();

	public byte[] StanceMask = Array.Empty<byte>();
}
