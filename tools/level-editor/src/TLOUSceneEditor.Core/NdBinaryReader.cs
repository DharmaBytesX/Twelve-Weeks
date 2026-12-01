using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace TLOUSceneEditor.Core;

public class NdBinaryReader : IDisposable
{
	private readonly List<byte[]> _pages;

	private readonly List<PointerReloc> _pointerTable;

	private BinaryReader _reader;

	private MemoryStream _memoryStream;

	private int _currentPage = -1;

	public int CurrentPage => _currentPage;

	public long Position
	{
		get
		{
			return _reader.BaseStream.Position;
		}
		set
		{
			_reader.BaseStream.Position = value;
		}
	}

	public NdBinaryReader(List<byte[]> pages, List<PointerReloc>? pointerTable)
	{
		_pages = pages ?? throw new ArgumentNullException("pages");
		_pointerTable = pointerTable ?? new List<PointerReloc>();
		SetPage(0);
	}

	private void SetPage(int pageIndex)
	{
		if (pageIndex < 0 || pageIndex >= _pages.Count)
		{
			throw new IndexOutOfRangeException("Page index out of range");
		}
		_currentPage = pageIndex;
		_reader?.Dispose();
		_memoryStream?.Dispose();
		_memoryStream = new MemoryStream(_pages[pageIndex]);
		_reader = new BinaryReader(_memoryStream);
	}

	public void Seek(int pageIndex, long offset)
	{
		if (pageIndex != _currentPage)
		{
			SetPage(pageIndex);
		}
		if (offset < 0 || offset >= _memoryStream.Length)
		{
			throw new ArgumentOutOfRangeException("offset", "Offset is out of bounds");
		}
		_memoryStream.Position = offset;
	}

	private Dictionary<(ushort Page, uint Offset), PointerReloc>? _pointerIndex;

	/// <summary>Pointers with no relocation and value 0 (legitimate null pointers) seen by SeekPointer.</summary>
	public int BadGeometryCount { get; private set; }

	public void CountBadGeometry() { BadGeometryCount++; }

	public int NullPointerSeeks { get; private set; }

	/// <summary>Pointers with a non-zero value that could not be followed (no relocation, or target out of bounds).</summary>
	public int BadPointerSeeks { get; private set; }

	public bool SeekPointer(PakPointer ptr)
	{
		if (_pointerIndex == null)
		{
			_pointerIndex = new Dictionary<(ushort, uint), PointerReloc>(_pointerTable.Count);
			foreach (PointerReloc item in _pointerTable)
			{
				_pointerIndex.TryAdd((item.OffsetPage, item.Offset), item);
			}
		}
		if (ptr.PointerOffset <= uint.MaxValue && _pointerIndex.TryGetValue((ptr.PointerPage, (uint)ptr.PointerOffset), out var reloc))
		{
			try
			{
				Seek(reloc.PointerPage, (long)ptr.Pointer);
				return true;
			}
			catch (Exception ex) when (ex is ArgumentOutOfRangeException || ex is IndexOutOfRangeException || ex is OverflowException)
			{
				BadPointerSeeks++;
				if (BadPointerSeeks <= 3)
				{
					Log.Warn($"Pointer target out of bounds (page {ptr.PointerPage}, offset {ptr.PointerOffset}, value {ptr.Pointer}) - skipped.");
				}
				return false;
			}
		}
		if (ptr.Pointer == 0)
		{
			NullPointerSeeks++;
		}
		else
		{
			BadPointerSeeks++;
			if (BadPointerSeeks <= 3)
			{
				Log.Warn($"Failed to seek to pointer (page {ptr.PointerPage}, offset {ptr.PointerOffset}, value {ptr.Pointer}) - skipped.");
			}
		}
		return false;
	}

	/// <summary>One summary line for all pointers skipped while reading (instead of one log line each).</summary>
	public void LogPointerSummary()
	{
		if (NullPointerSeeks > 0 || BadPointerSeeks > 0)
		{
			Log.Info($"Package pointers skipped: {NullPointerSeeks} null, {BadPointerSeeks} unresolvable.");
		}
	}

	public PakPointer ReadPointer()
	{
		return new PakPointer
		{
			PointerOffset = (ulong)_reader.BaseStream.Position,
			PointerPage = (ushort)_currentPage,
			Pointer = _reader.ReadUInt64()
		};
	}

	public string ReadString()
	{
		List<byte> list = new List<byte>();
		for (int num = _reader.ReadByte(); num != 0; num = _reader.ReadByte())
		{
			list.Add((byte)num);
		}
		return Encoding.UTF8.GetString(list.ToArray());
	}

	public string ReadStringPointer()
	{
		PakPointer ptr = ReadPointer();
		long position = _reader.BaseStream.Position;
		int currentPage = _currentPage;
		if (SeekPointer(ptr))
		{
			string result = ReadString();
			Seek(currentPage, position);
			return result;
		}
		Seek(currentPage, position);
		return "";
	}

	public string ReadStringPointerNoIndex()
	{
		ulong offset = _reader.ReadUInt64();
		long position = _reader.BaseStream.Position;
		int currentPage = _currentPage;
		Seek(_currentPage, (long)offset);
		string result = ReadString();
		Seek(currentPage, position);
		return result;
	}

	public byte[] ReadBytes(int byteCount)
	{
		return _reader.ReadBytes(byteCount);
	}

	public byte ReadByte()
	{
		return _reader.ReadByte();
	}

	public ushort ReadUInt16()
	{
		return _reader.ReadUInt16();
	}

	public int ReadInt32()
	{
		return _reader.ReadInt32();
	}

	public uint ReadUInt32()
	{
		return _reader.ReadUInt32();
	}

	public float ReadSingle()
	{
		return _reader.ReadSingle();
	}

	public ulong ReadUInt64()
	{
		return _reader.ReadUInt64();
	}

	public int GetPageIndex()
	{
		return _currentPage;
	}

	public void Dispose()
	{
		LogPointerSummary();
		_reader?.Dispose();
		_memoryStream?.Dispose();
	}
}
