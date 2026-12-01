using System;
using Microsoft.Win32;

namespace TLOUSceneEditor.Core;

/// <summary>Dedicated video memory of the largest display adapter, read from the registry (no GPU device is created).</summary>
public static class VramInfo
{
	private static long? _cached;

	public static long DedicatedBytes
	{
		get
		{
			if (_cached.HasValue)
			{
				return _cached.Value;
			}
			long best = 0;
			try
			{
				using RegistryKey? cls = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}");
				if (cls != null)
				{
					foreach (string sub in cls.GetSubKeyNames())
					{
						if (sub.Length != 4 || !char.IsDigit(sub[0]))
						{
							continue;
						}
						try
						{
							using RegistryKey? k = cls.OpenSubKey(sub);
							object? v = k?.GetValue("HardwareInformation.qwMemorySize") ?? k?.GetValue("HardwareInformation.MemorySize");
							long bytes = v switch
							{
								long l => l,
								int i => (uint)i,
								byte[] b when b.Length >= 8 => BitConverter.ToInt64(b, 0),
								byte[] b when b.Length >= 4 => BitConverter.ToUInt32(b, 0),
								_ => 0
							};
							best = Math.Max(best, bytes);
						}
						catch
						{
						}
					}
				}
			}
			catch
			{
			}
			_cached = best;
			return best;
		}
	}

	private delegate int EnumAdapters1Fn(IntPtr self, uint index, out IntPtr adapter);
	private delegate int GetDesc1Fn(IntPtr self, IntPtr desc);
	private delegate int QueryInterfaceFn(IntPtr self, ref Guid riid, out IntPtr obj);
	private delegate int QueryVideoMemoryInfoFn(IntPtr self, uint node, int group, out VideoMemoryInfo info);
	private delegate uint ReleaseFn(IntPtr self);

	[System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
	private struct VideoMemoryInfo
	{
		public ulong Budget, CurrentUsage, AvailableForReservation, CurrentReservation;
	}

	[System.Runtime.InteropServices.DllImport("dxgi.dll")]
	private static extern int CreateDXGIFactory1(ref Guid riid, out IntPtr factory);

	private static T Vt<T>(IntPtr obj, int slot) where T : Delegate
	{
		IntPtr vtbl = System.Runtime.InteropServices.Marshal.ReadIntPtr(obj);
		return System.Runtime.InteropServices.Marshal.GetDelegateForFunctionPointer<T>(System.Runtime.InteropServices.Marshal.ReadIntPtr(vtbl, slot * IntPtr.Size));
	}

	/// <summary>local video memory of the adapter with the most dedicated VRAM, as the OS grants it to THIS process right now
	/// (IDXGIAdapter3::QueryVideoMemoryInfo): budget shrinks while a game holds the GPU; usage = what this process already has (any API).
	/// False when DXGI 1.4 is not there.</summary>
	public static bool TryQueryLocal(out long budget, out long usage)
	{
		budget = usage = 0;
		IntPtr factory = IntPtr.Zero, best = IntPtr.Zero;
		try
		{
			Guid fid = new Guid("770aae78-f26f-4dba-a829-253c83d1b387");
			if (CreateDXGIFactory1(ref fid, out factory) < 0 || factory == IntPtr.Zero)
			{
				return false;
			}
			EnumAdapters1Fn enumA = Vt<EnumAdapters1Fn>(factory, 12);
			long bestDed = -1;
			IntPtr desc = System.Runtime.InteropServices.Marshal.AllocHGlobal(512);
			try
			{
				for (uint i = 0; i < 16 && enumA(factory, i, out IntPtr ad) >= 0 && ad != IntPtr.Zero; i++)
				{
					long ded = Vt<GetDesc1Fn>(ad, 10)(ad, desc) >= 0 ? System.Runtime.InteropServices.Marshal.ReadInt64(desc, 272) : 0;
					if (ded > bestDed)
					{
						if (best != IntPtr.Zero)
						{
							Vt<ReleaseFn>(best, 2)(best);
						}
						best = ad;
						bestDed = ded;
					}
					else
					{
						Vt<ReleaseFn>(ad, 2)(ad);
					}
				}
			}
			finally
			{
				System.Runtime.InteropServices.Marshal.FreeHGlobal(desc);
			}
			if (best == IntPtr.Zero)
			{
				return false;
			}
			Guid a3 = new Guid("645967a4-1392-4310-a798-8053ce3e93fd");
			if (Vt<QueryInterfaceFn>(best, 0)(best, ref a3, out IntPtr ad3) < 0 || ad3 == IntPtr.Zero)
			{
				return false;
			}
			try
			{
				if (Vt<QueryVideoMemoryInfoFn>(ad3, 14)(ad3, 0, 0, out VideoMemoryInfo info) < 0)
				{
					return false;
				}
				budget = (long)info.Budget;
				usage = (long)info.CurrentUsage;
				return budget > 0;
			}
			finally
			{
				Vt<ReleaseFn>(ad3, 2)(ad3);
			}
		}
		catch
		{
			return false;
		}
		finally
		{
			if (best != IntPtr.Zero)
			{
				Vt<ReleaseFn>(best, 2)(best);
			}
			if (factory != IntPtr.Zero)
			{
				Vt<ReleaseFn>(factory, 2)(factory);
			}
		}
	}

	[System.Runtime.InteropServices.DllImport("pdh.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
	private static extern uint PdhOpenQueryW(string? source, IntPtr user, out IntPtr query);

	[System.Runtime.InteropServices.DllImport("pdh.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
	private static extern uint PdhAddEnglishCounterW(IntPtr query, string path, IntPtr user, out IntPtr counter);

	[System.Runtime.InteropServices.DllImport("pdh.dll")]
	private static extern uint PdhCollectQueryData(IntPtr query);

	[System.Runtime.InteropServices.DllImport("pdh.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
	private static extern uint PdhGetFormattedCounterArrayW(IntPtr counter, uint format, ref uint bufferSize, out uint itemCount, IntPtr buffer);

	[System.Runtime.InteropServices.DllImport("pdh.dll")]
	private static extern uint PdhCloseQuery(IntPtr query);

	/// <summary>dedicated VRAM in use on the busiest GPU by ALL processes (perf counter "\GPU Adapter Memory(*)\Dedicated Usage"): the game,
	/// other editors and this one. The DXGI process budget does not count other processes (it said 15 GB free while the game held 9 GB of 16 and
	/// the editor died in VulkanTexture "Unable to allocate image memory").</summary>
	public static bool TryAdapterDedicatedUsage(out long bytes)
	{
		bytes = 0;
		IntPtr q = IntPtr.Zero;
		try
		{
			if (PdhOpenQueryW(null, IntPtr.Zero, out q) != 0)
			{
				return false;
			}
			if (PdhAddEnglishCounterW(q, @"\GPU Adapter Memory(*)\Dedicated Usage", IntPtr.Zero, out IntPtr c) != 0 || PdhCollectQueryData(q) != 0)
			{
				return false;
			}
			const uint PDH_FMT_LARGE = 0x400, PDH_MORE_DATA = 0x800007D2;
			uint size = 0;
			uint r = PdhGetFormattedCounterArrayW(c, PDH_FMT_LARGE, ref size, out uint n, IntPtr.Zero);
			if (r != PDH_MORE_DATA || size == 0)
			{
				return false;
			}
			IntPtr buf = System.Runtime.InteropServices.Marshal.AllocHGlobal((int)size);
			try
			{
				if (PdhGetFormattedCounterArrayW(c, PDH_FMT_LARGE, ref size, out n, buf) != 0)
				{
					return false;
				}
				// PDH_FMT_COUNTERVALUE_ITEM_W: name pointer, then { u32 status, pad, i64 value }
				int stride = IntPtr.Size + 16;
				for (int i = 0; i < n; i++)
				{
					long v = System.Runtime.InteropServices.Marshal.ReadInt64(buf, i * stride + IntPtr.Size + 8);
					bytes = Math.Max(bytes, v);
				}
				return bytes > 0;
			}
			finally
			{
				System.Runtime.InteropServices.Marshal.FreeHGlobal(buf);
			}
		}
		catch
		{
			return false;
		}
		finally
		{
			if (q != IntPtr.Zero)
			{
				PdhCloseQuery(q);
			}
		}
	}

	/// <summary>Instanced map triangle cap: setting if &gt; 0, else 4M per GB of VRAM (16 GB -> 64M), 16M..96M; 24M when VRAM is unknown.</summary>
	public static long AdaptiveTriangleCap(int setting)
	{
		if (setting > 0)
		{
			return setting;
		}
		long gb = DedicatedBytes / (1024L * 1024 * 1024);
		if (gb <= 0)
		{
			return 24_000_000;
		}
		return Math.Clamp(gb * 4_000_000, 16_000_000, 96_000_000);
	}
}
