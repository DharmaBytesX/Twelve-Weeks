using System;
using System.Globalization;

namespace TLOUSceneEditor.Core;

public static class SidHash
{
	private const ulong FnvOffsetBasis = 14695981039346656037uL;

	private const ulong FnvPrime = 1099511628211uL;

	public static ulong Sid(string str)
	{
		if (string.IsNullOrEmpty(str))
		{
			return 0uL;
		}
		if (str.StartsWith('#') && ulong.TryParse(str.AsSpan(1), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var result))
		{
			return result;
		}
		ulong num = 14695981039346656037uL;
		foreach (char c in str)
		{
			num ^= (byte)c;
			num *= 1099511628211L;
		}
		return num;
	}
}
