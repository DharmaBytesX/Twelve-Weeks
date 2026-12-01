using System;
using System.Collections.Generic;

namespace TLOUSceneEditor.Core;

public class NavBuildResult
{
	public byte[] Blob = Array.Empty<byte>();

	public List<int> InBlobRelocOffsets = new List<int>();

	public List<(int FieldOffset, int PolyIndex)> ProximityFields = new List<(int, int)>();

	public int TexPointerFieldOffset;
}
