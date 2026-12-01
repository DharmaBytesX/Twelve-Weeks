using System;

namespace TLOUSceneEditor.Core;

public class NavOptionEntry
{
	public ulong Key;

	public ushort Type;

	public byte[] Raw = Array.Empty<byte>();

	public string Str = "";

	public ulong Sid;

	public NavOptionEntry Clone()
	{
		NavOptionEntry obj = (NavOptionEntry)MemberwiseClone();
		obj.Raw = (byte[])Raw.Clone();
		return obj;
	}
}
