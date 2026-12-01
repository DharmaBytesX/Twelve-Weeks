using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace TLOUSceneEditor.Core;

public static class SidbaseManager
{
	private readonly record struct Entry(ulong Id, long Offset);

	private static byte[] _fileData = Array.Empty<byte>();

	private static Entry[] _entries = Array.Empty<Entry>();

	private static bool _available;

	private static readonly Dictionary<ulong, string?> _cache = new Dictionary<ulong, string>();

	public static bool IsAvailable => _available;

	public static bool Init(string sidPath)
	{
		if (!File.Exists(sidPath))
		{
			Log.Warn("Could not open '" + sidPath + "' - sid lookups will show raw hashes.");
			return false;
		}
		try
		{
			_fileData = File.ReadAllBytes(sidPath);
			ulong num = BitConverter.ToUInt64(_fileData, 0);
			_entries = new Entry[num];
			for (ulong num2 = 0uL; num2 < num; num2++)
			{
				int num3 = 8 + (int)num2 * 16;
				_entries[num2] = new Entry(BitConverter.ToUInt64(_fileData, num3), BitConverter.ToInt64(_fileData, num3 + 8));
			}
			for (int i = 1; i < _entries.Length; i++)
			{
				if (_entries[i - 1].Id > _entries[i].Id)
				{
					Array.Sort(_entries, (Entry a, Entry b) => a.Id.CompareTo(b.Id));
					break;
				}
			}
			_available = true;
			_cache.Clear();
			Log.Info($"sidbase.bin initialised ({num} entries).");
			return true;
		}
		catch (Exception ex)
		{
			Log.Error("Failed to initialise sidbase: " + ex.Message);
			return false;
		}
	}

	public static string LookupSid(ulong sid)
	{
		if (sid == 0L)
		{
			return "";
		}
		if (!_available)
		{
			return $"#{sid:X16}";
		}
		if (_cache.TryGetValue(sid, out string value))
		{
			return value ?? $"#{sid:X16}";
		}
		int num = BinarySearch(sid);
		if (num < 0)
		{
			_cache[sid] = null;
			return $"#{sid:X16}";
		}
		int num2 = (int)_entries[num].Offset;
		int i;
		for (i = num2; i < _fileData.Length && _fileData[i] != 0; i++)
		{
		}
		string text = Encoding.UTF8.GetString(_fileData, num2, i - num2);
		_cache[sid] = text;
		return text;
	}

	private static int BinarySearch(ulong sid)
	{
		int num = 0;
		int num2 = _entries.Length - 1;
		while (num <= num2)
		{
			int num3 = num + (num2 - num) / 2;
			ulong id = _entries[num3].Id;
			if (id == sid)
			{
				return num3;
			}
			if (id < sid)
			{
				num = num3 + 1;
			}
			else
			{
				num2 = num3 - 1;
			}
		}
		return -1;
	}
}
