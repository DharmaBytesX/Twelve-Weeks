using System.Collections.Generic;

namespace TLOUSceneEditor.Core;

public class ActorPackageInfo
{
	public string PsarcFile { get; set; } = "";

	public string PackagePath { get; set; } = "";

	public List<string> InternalNames { get; set; } = new List<string>();
}
