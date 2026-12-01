using System;
using System.IO;
using System.Text;

namespace TLOUSceneEditor.Core;

public class DcBinaryReader : BinaryReader
{
	public class DcPointer
	{
		public long Offset;

		public long Pointer;
	}

	private byte[] _bitmask = Array.Empty<byte>();

	public DcBinaryReader(Stream input)
		: base(input)
	{
	}

	public void SetBitmask(byte[] newBitmask)
	{
		_bitmask = newBitmask;
	}

	private bool IsPointerAtOffset(long offset)
	{
		long num = offset / 8;
		int num2 = (int)(num / 8);
		int num3 = (int)(num % 8);
		if (num2 >= 0 && num2 < _bitmask.Length)
		{
			return (_bitmask[num2] & (1 << num3)) != 0;
		}
		return false;
	}

	public string ReadRawStringPointer()
	{
		long position = ReadInt64();
		long position2 = BaseStream.Position;
		if (IsPointerAtOffset(BaseStream.Position - 8))
		{
			BaseStream.Position = position;
			StringBuilder stringBuilder = new StringBuilder();
			byte value;
			while ((value = ReadByte()) != 0)
			{
				stringBuilder.Append((char)value);
			}
			BaseStream.Position = position2;
			return stringBuilder.ToString();
		}
		return "";
	}

	public DcPointer ReadDcPointer()
	{
		return new DcPointer
		{
			Offset = BaseStream.Position,
			Pointer = ReadInt64()
		};
	}

	public int FailedSeeks { get; private set; }

	public bool SeekPointer(DcPointer ptr, bool readStructName = false)
	{
		if (IsPointerAtOffset(ptr.Offset))
		{
			BaseStream.Position = (readStructName ? (ptr.Pointer - 8) : ptr.Pointer);
			return true;
		}
		FailedSeeks++;
		if (FailedSeeks <= 3)
		{
			Log.Warn("Failed to seek DC pointer for offset: " + ptr.Offset.ToString("X") + (FailedSeeks == 3 ? " (further failures are counted, not logged)" : ""));
		}
		return false;
	}
}
