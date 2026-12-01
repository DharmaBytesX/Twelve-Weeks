using System.Collections.Generic;

namespace TLOUSceneEditor.Core;

public class LevelInfo
{
	public string BlockLevelName = "";

	public List<ulong> Sids = new List<ulong>();

	public bool Dirty;

	public bool IsEmpty
	{
		get
		{
			if (BlockLevelName.Length == 0)
			{
				return Sids.Count == 0;
			}
			return false;
		}
	}

	public LevelInfo Clone()
	{
		LevelInfo levelInfo = new LevelInfo();
		levelInfo.BlockLevelName = BlockLevelName;
		levelInfo.Dirty = Dirty;
		levelInfo.Sids.AddRange(Sids);
		return levelInfo;
	}
}
