using System;
using System.IO;

namespace TLOUSceneEditor.Core;

public static class AppPaths
{
	public static string BaseDirectory { get; } = Path.GetDirectoryName(Environment.ProcessPath) ?? AppContext.BaseDirectory;

	public static string ResourcesDirectory => Path.Combine(BaseDirectory, "resources");

	public static string SidbasePath => Path.Combine(BaseDirectory, "sid1", "sidbase.bin");

	public static string ActorDictPath => Path.Combine(ResourcesDirectory, "actor-dict.json");

	public static string Look2MapPath => Path.Combine(ResourcesDirectory, "look2-map.json");

	public static string SettingsPath => Path.Combine(BaseDirectory, "editor-settings.json");

	public static string LogDirectory => Path.Combine(BaseDirectory, "logs");
}
