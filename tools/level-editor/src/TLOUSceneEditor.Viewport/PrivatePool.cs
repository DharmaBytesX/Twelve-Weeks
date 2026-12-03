using System;
using System.Buffers;
using System.Collections.Generic;
using System.Reflection;
using Egodystonic.TinyFFR.Factory.Local;
using TLOUSceneEditor.Core;

namespace TLOUSceneEditor.Viewport;

/// <summary>TinyFFR's mesh polygon groups give a buffer back, keep it, and give it back again on their next use. TinyFFR shares the process-wide array pool with
/// WPF, which keeps its drawing data there, so two texts ended up in one buffer ("render-data corruption", UCEERR_RENDERTHREADFAILURE). TinyFFR gets a pool of its own
/// where a second return does nothing.</summary>
internal sealed class PrivatePool : ArrayPool<byte>
{
	private const int Keep = 65536;

	private readonly ArrayPool<byte> _big = Create(256 * 1024 * 1024, 4);
	private readonly HashSet<byte[]> _out = new HashSet<byte[]>(ReferenceEqualityComparer.Instance);

	public override byte[] Rent(int minimumLength)
	{
		if (minimumLength < Keep)
		{
			return new byte[minimumLength];      // small ones are never reused: an owner that returned its buffer may still write to it
		}
		lock (_out)
		{
			byte[] b = _big.Rent(minimumLength);
			_out.Add(b);
			return b;
		}
	}

	public override void Return(byte[] array, bool clearArray = false)
	{
		if (array.Length < Keep)
		{
			return;
		}
		lock (_out)
		{
			if (_out.Remove(array))
			{
				_big.Return(array, clearArray);
			}
		}
	}

	/// <summary>Right after the factory is made, before the first mesh.</summary>
	public static void Install(LocalTinyFfrFactory factory)
	{
		if (Environment.GetEnvironmentVariable("T2R_EDITOR_SHAREDPOOL") == "1")
		{
			return;
		}
		const BindingFlags F = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;
		object? pool = typeof(LocalTinyFfrFactory).GetField("_heapPool", F)?.GetValue(factory);
		FieldInfo? slot = pool?.GetType().GetField("_pool", F);
		if (pool == null || slot == null || slot.FieldType != typeof(ArrayPool<byte>))
		{
			Log.Warn("TinyFFR heap pool not found: its buffers stay in the shared pool.");
			return;
		}
		slot.SetValue(pool, new PrivatePool());
	}
}
