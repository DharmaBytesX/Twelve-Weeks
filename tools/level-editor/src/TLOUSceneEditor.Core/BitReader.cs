namespace TLOUSceneEditor.Core;

public class BitReader
{
	private readonly byte[] _buffer;

	private int _bytePosition;

	private int _bitPosition;

	public BitReader(byte[] data)
	{
		_buffer = data;
	}

	public uint ReadBits(int numBits)
	{
		uint num = 0u;
		for (int i = 0; i < numBits; i++)
		{
			if (_bytePosition >= _buffer.Length)
			{
				break;
			}
			uint num2 = (uint)((_buffer[_bytePosition] >> _bitPosition) & 1);
			num |= num2 << i;
			_bitPosition++;
			if (_bitPosition >= 8)
			{
				_bytePosition++;
				_bitPosition = 0;
			}
		}
		return num;
	}
}
