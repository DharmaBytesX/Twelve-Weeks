using System;
using System.Collections.Generic;

namespace TLOUSceneEditor.Core;

public class CarriedTree
{
	public byte[] Block = Array.Empty<byte>();

	public List<int> RelocOffsets = new List<int>();

	public CarriedTree Clone()
	{
		return new CarriedTree
		{
			Block = (byte[])Block.Clone(),
			RelocOffsets = new List<int>(RelocOffsets)
		};
	}
}
