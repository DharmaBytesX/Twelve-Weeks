using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Microsoft.Win32;
using TLOUSceneEditor.Core;
using TLOUSceneEditor.Editing;

namespace TLOUSceneEditor.Viewport;

/// <summary>Registry-only GPU/adapter inspection. Never creates a GPU device, so it is safe to run before the renderer.</summary>
public static class GpuDiagnostics
{
	public sealed class AdapterInfo
	{
		public string Key = "";
		public string Name = "";
		public string Provider = "";
		public string Version = "";
		public string HardwareId = "";
		public string VulkanDriver = "";
		public bool IsVirtual;
		public bool IsRealGpu => !IsVirtual && IsKnownVendor(Provider + " " + Name);
	}

	private const string DisplayClassKey = "SYSTEM\\CurrentControlSet\\Control\\Class\\{4d36e968-e325-11ce-bfc1-08002be10318}";

	private static readonly string[] VirtualMarkers = new string[]
	{
		"parsec", "virtual", "vda", "idd", "indirect", "basic render", "basic display", "remote", "spacedesk", "usbmmidd", "vmware", "hyper-v", "citrix", "meta ", "oculus"
	};

	private static bool IsKnownVendor(string text)
	{
		string t = text.ToLowerInvariant();
		return t.Contains("amd") || t.Contains("radeon") || t.Contains("advanced micro") || t.Contains("nvidia") || t.Contains("geforce") || t.Contains("intel") || t.Contains("arc ");
	}

	public static List<AdapterInfo> EnumerateAdapters()
	{
		List<AdapterInfo> list = new List<AdapterInfo>();
		try
		{
			using RegistryKey? registryKey = Registry.LocalMachine.OpenSubKey(DisplayClassKey);
			if (registryKey == null)
			{
				return list;
			}
			foreach (string subKeyName in registryKey.GetSubKeyNames())
			{
				if (subKeyName.Length != 4 || !char.IsDigit(subKeyName[0]))
				{
					continue;
				}
				using RegistryKey? registryKey2 = registryKey.OpenSubKey(subKeyName);
				if (registryKey2 == null)
				{
					continue;
				}
				AdapterInfo adapterInfo = new AdapterInfo
				{
					Key = subKeyName,
					Name = (registryKey2.GetValue("DriverDesc") as string) ?? "",
					Provider = (registryKey2.GetValue("ProviderName") as string) ?? "",
					Version = (registryKey2.GetValue("DriverVersion") as string) ?? "",
					HardwareId = ((registryKey2.GetValue("MatchingDeviceId") as string) ?? "")
				};
				object? value = registryKey2.GetValue("VulkanDriverName");
				if (value is string[] array)
				{
					adapterInfo.VulkanDriver = string.Join(";", array);
				}
				else if (value is string text)
				{
					adapterInfo.VulkanDriver = text;
				}
				string haystack = (adapterInfo.Name + " " + adapterInfo.Provider + " " + adapterInfo.HardwareId).ToLowerInvariant();
				adapterInfo.IsVirtual = VirtualMarkers.Any((string m) => haystack.Contains(m));
				if (adapterInfo.Name.Length > 0)
				{
					list.Add(adapterInfo);
				}
			}
		}
		catch (Exception ex)
		{
			Log.Warn("GPU adapter registry enumeration failed: " + ex.Message);
		}
		return list;
	}

	private static IEnumerable<string> ReadValueNames(RegistryKey root, string path)
	{
		try
		{
			using RegistryKey? registryKey = root.OpenSubKey(path);
			return (registryKey?.GetValueNames() ?? Array.Empty<string>()).ToList();
		}
		catch
		{
			return Array.Empty<string>();
		}
	}

	/// <summary>Logs OS, GPU adapters (virtual ones flagged), Vulkan ICD/layer registrations and the chosen settings.</summary>
	public static List<AdapterInfo> LogEnvironment(EditorSettings settings, string backend)
	{
		Log.Info($"Environment: {Environment.OSVersion}, 64-bit={Environment.Is64BitProcess}, process={Environment.ProcessPath}");
		Log.Info($"Settings: backend={backend} (RendererApi={settings.RendererApi}), SafeMode={settings.SafeMode}, FrameCap={settings.FrameCap}, VSync={settings.VSync}, RenderScale={settings.RenderScale}, SafeRenderScale={settings.SafeRenderScale}, PreferRealGpu={settings.PreferRealGpu}, MapChunkBudgetMs={settings.MapChunkBudgetMs}, MaxMapGroups={settings.MaxMapGroups}, MaxMapTriangles={settings.MaxMapTriangles}, MaxMeshChunkVertices={settings.MaxMeshChunkVertices}, RendererCrashCount={settings.RendererCrashCount}");
		List<AdapterInfo> list = EnumerateAdapters();
		foreach (AdapterInfo item in list)
		{
			Log.Info($"Display adapter [{item.Key}] '{item.Name}' provider='{item.Provider}' driver={item.Version} hwid='{item.HardwareId}' virtual={item.IsVirtual} realGpu={item.IsRealGpu} vulkanIcd='{item.VulkanDriver}'");
		}
		if (list.Count == 0)
		{
			Log.Warn("No display adapters found in the registry.");
		}
		foreach (string item2 in ReadValueNames(Registry.LocalMachine, "SOFTWARE\\Khronos\\Vulkan\\Drivers"))
		{
			Log.Info("Vulkan ICD (Khronos registry): " + item2);
		}
		foreach (string item3 in ReadValueNames(Registry.LocalMachine, "SOFTWARE\\Khronos\\Vulkan\\ImplicitLayers").Concat(ReadValueNames(Registry.CurrentUser, "SOFTWARE\\Khronos\\Vulkan\\ImplicitLayers")))
		{
			Log.Info("Vulkan implicit layer registered: " + item3 + " (disabled for this process when the Vulkan backend is used)");
		}
		foreach (string item4 in new string[] { "VK_LOADER_DRIVERS_SELECT", "VK_LOADER_LAYERS_DISABLE", "VK_ICD_FILENAMES", "VK_INSTANCE_LAYERS", "VK_LAYER_PATH", "FILAMENT_BACKEND" })
		{
			string? environmentVariable = Environment.GetEnvironmentVariable(item4);
			if (!string.IsNullOrEmpty(environmentVariable))
			{
				Log.Info("Env " + item4 + "=" + environmentVariable);
			}
		}
		return list;
	}

	/// <summary>Never use a virtual adapter: restrict the Vulkan loader to the real GPU's ICD, and tell Windows to use the
	/// high-performance GPU for this exe (affects OpenGL / default adapter choice). Both are logged.</summary>
	public static void PreferRealGpu(List<AdapterInfo> adapters, string backend)
	{
		List<AdapterInfo> list = adapters.Where((AdapterInfo a) => a.IsRealGpu).ToList();
		if (list.Count == 0)
		{
			Log.Warn("No recognised real GPU adapter in the registry; leaving adapter selection to the driver.");
			return;
		}
		Log.Info("Real GPU(s): " + string.Join(", ", list.Select((AdapterInfo a) => a.Name)));
		if (backend == "Vulkan")
		{
			List<string> list2 = new List<string>();
			foreach (AdapterInfo item in list)
			{
				foreach (string item2 in item.VulkanDriver.Split(';', StringSplitOptions.RemoveEmptyEntries))
				{
					string fileName = Path.GetFileName(item2.Trim());
					if (fileName.Length > 0 && !list2.Contains(fileName, StringComparer.OrdinalIgnoreCase))
					{
						list2.Add(fileName);
					}
				}
			}
			if (list2.Count > 0 && string.IsNullOrEmpty(Environment.GetEnvironmentVariable("VK_LOADER_DRIVERS_SELECT")))
			{
				string value = string.Join(",", list2);
				Environment.SetEnvironmentVariable("VK_LOADER_DRIVERS_SELECT", value);
				Log.Info("Set VK_LOADER_DRIVERS_SELECT=" + value + " (Vulkan loader limited to the real GPU driver).");
			}
		}
		try
		{
			string? processPath = Environment.ProcessPath;
			if (!string.IsNullOrEmpty(processPath))
			{
				using RegistryKey registryKey = Registry.CurrentUser.CreateSubKey("Software\\Microsoft\\DirectX\\UserGpuPreferences");
				string? text = registryKey.GetValue(processPath) as string;
				if (text == null || !text.Contains("GpuPreference=2"))
				{
					registryKey.SetValue(processPath, "GpuPreference=2;");
					Log.Info("Set Windows per-app GPU preference to High performance for " + processPath);
				}
			}
		}
		catch (Exception ex)
		{
			Log.Warn("Could not set the per-app GPU preference: " + ex.Message);
		}
	}
}
