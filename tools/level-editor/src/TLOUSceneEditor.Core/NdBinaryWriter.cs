using System.Collections.Generic;
using System.IO;
using System.Text;

namespace TLOUSceneEditor.Core;

public class NdBinaryWriter : BinaryWriter
{
	public List<PointerReloc> RelocTable { get; } = new List<PointerReloc>();

	public ushort CurrentPage { get; set; }

	public NdBinaryWriter(Stream output)
		: base(output)
	{
	}

	public long WritePointer(ulong pointer, ushort toPage)
	{
		long position = BaseStream.Position;
		RelocTable.Add(new PointerReloc
		{
			OffsetPage = CurrentPage,
			PointerPage = toPage,
			Offset = (uint)BaseStream.Position
		});
		Write(pointer);
		return position;
	}

	public long UpdatePointer(long offset, ulong pointer, ushort toPage)
	{
		long position = BaseStream.Position;
		BaseStream.Position = offset;
		RelocTable.Add(new PointerReloc
		{
			OffsetPage = CurrentPage,
			PointerPage = toPage,
			Offset = (uint)BaseStream.Position
		});
		Write(pointer);
		BaseStream.Position = position;
		return position;
	}

	public long WriteString(string value)
	{
		long position = BaseStream.Position;
		if (value.Length > 0)
		{
			Write(Encoding.UTF8.GetBytes(value));
			Write((byte)0);
			return position;
		}
		Write((ushort)0);
		return position;
	}

	public long WriteUInt32(uint value)
	{
		long position = BaseStream.Position;
		Write(value);
		return position;
	}

	public void UpdateUInt32(long pointer, uint value)
	{
		long position = BaseStream.Position;
		BaseStream.Position = pointer;
		Write(value);
		BaseStream.Position = position;
	}

	public long WriteUInt64(ulong value)
	{
		long position = BaseStream.Position;
		Write(value);
		return position;
	}

	public void UpdateUInt64(long pointer, ulong value)
	{
		long position = BaseStream.Position;
		BaseStream.Position = pointer;
		Write(value);
		BaseStream.Position = position;
	}
}
