using System.Runtime.InteropServices;

namespace TLOUSceneEditor.Core;

public struct PsarcFileInfo
{
	[MarshalAs(UnmanagedType.ByValTStr, SizeConst = 512)]
	public string FileName;

	public long UncompressedSize;
}
