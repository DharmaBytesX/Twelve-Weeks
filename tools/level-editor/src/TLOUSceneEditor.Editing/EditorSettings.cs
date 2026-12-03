using System;
using System.Collections.Generic;
using System.IO;
using Newtonsoft.Json;
using TLOUSceneEditor.Core;

namespace TLOUSceneEditor.Editing;

public class EditorSettings
{
	private string _gameDirectory = "";

	private List<string> _recentPackages = new List<string>();

	private string _rendererApi = "Auto";

	private Dictionary<string, string> _processTypeColors = new Dictionary<string, string>();

	public string GameDirectory
	{
		get
		{
			return _gameDirectory;
		}
		set
		{
			_gameDirectory = value ?? "";
		}
	}

	public List<string> RecentPackages
	{
		get
		{
			return _recentPackages;
		}
		set
		{
			_recentPackages = value ?? new List<string>();
		}
	}

	/// <summary>Open Map builds the editor pak from this checkout's map data (the one the live build is made from).</summary>
	public string SourceRepo { get; set; } = "";

	/// <summary>Checkout that holds tools/maps/editor_open.py + editor_positions.py (the editor scripts).</summary>
	public string ToolsRepo { get; set; } = "";

	public float TranslationSnap { get; set; } = 0.25f;

	public float RotationSnapDegrees { get; set; } = 15f;

	public float ScalingSnap { get; set; } = 0.25f;

	public bool SnappingEnabled { get; set; }

	public float GizmoSize { get; set; } = 0.17f;

	public float CameraOrbitSensitivity { get; set; } = 0.5f;

	public float CameraPanSensitivity { get; set; } = 1f;

	public float CameraZoomSensitivity { get; set; } = 1f;

	public bool ShowNameLabels { get; set; }

	/// <summary>scene draw mode: Shaded / Wireframe / Textured (ViewportHost.SceneDrawMode name).</summary>
	public string SceneDrawMode { get; set; } = "Shaded";

	public float LabelSize { get; set; } = 0.02f;

	public bool ShowNavMeshes { get; set; } = true;

	public bool ShowRegions { get; set; } = true;

	public bool ShowCover { get; set; } = true;

	public string RendererApi
	{
		get
		{
			return _rendererApi;
		}
		set
		{
			_rendererApi = (string.IsNullOrEmpty(value) ? "Auto" : value);
		}
	}
	/// <summary>Safe mode (default ON): low internal resolution, no MSAA/TAA/post effects/shadows, empty scene at start,
	/// the grid is created only after the renderer survived its first frames, level geometry is uploaded in small chunks.</summary>
	public bool SafeMode { get; set; } = true;

	/// <summary>Auto = OpenGl in safe mode, otherwise TinyFFR's recommended backend. Or set "OpenGl" / "Vulkan" / "Disabled".</summary>
	/// <summary>Render/tick rate cap (Hz), 10..120.</summary>
	public int FrameCap { get; set; } = 60;

	public bool VSync { get; set; } = true;

	/// <summary>Internal render resolution scalar (0.1..1). Safe mode uses min(this, 0.5) when SafeRenderScale is left at default.</summary>
	public float RenderScale { get; set; } = 1f;

	public float SafeRenderScale { get; set; } = 0.5f;

	/// <summary>Largest viewport readback buffer (pixels) copied to the WPF view each frame; a bigger view is rendered at this size and stretched (bounds native memory use).</summary>
	/// <summary>"Window" (default): TinyFFR presents straight into a native child window hosted in the viewport (no GPU readback). "Readback": legacy path that copies every frame to a WPF bitmap (never completes on some AMD/OpenGL setups).</summary>
	public string ViewportMode { get; set; } = "Window";

	public int MaxRenderWidth { get; set; } = 1600;

	public int MaxRenderHeight { get; set; } = 1000;

	/// <summary>Max frames queued on the GPU whose readback has not completed; further ticks skip rendering until some complete (no unbounded queue).</summary>
	public int MaxInFlightFrames { get; set; } = 3;

	/// <summary>Max time per frame spent uploading level geometry (ms).</summary>
	public float MapChunkBudgetMs { get; set; } = 6f;

	/// <summary>Hard caps on level geometry, to keep one frame/upload from getting huge.</summary>
	public int MaxMapGroups { get; set; } = 20000;

	/// <summary>Instanced triangle cap; 0 = adaptive (from VRAM: 16 GB -> 64M). Old default 8000000 is migrated to adaptive.</summary>
	public int MaxMapTriangles { get; set; } = 0;

	/// <summary>Settings schema of the Unity-style build (1 = MaxMapTriangles adaptive migration done).</summary>
	public int UnitySettingsVersion { get; set; }

	public bool ShowCollisionOverlay { get; set; }

	/// <summary>Collision overlay also draws the non-player layers (foliage / micro clutter, water) in orange (off by default; placement and snapping never use them).</summary>
	public bool ShowOtherCollision { get; set; }

	/// <summary>Game view: plants and trees move in the wind (the view then redraws all the time).</summary>
	public bool GameViewWind { get; set; } = true;

	/// <summary>Bake Light: the editor goes to the taskbar and stops drawing until the bake is done.</summary>
	public bool BakeHideEditor { get; set; }

	/// <summary>CUSTOMIZE stage (maps-edit/menu-*): the page image drawn over the camera preview ("" = the default re/customize-1117/stage-ui-overlay.png).</summary>
	public string StageOverlayImage { get; set; } = "";

	public float StageOverlayOpacity { get; set; } = 0.85f;

	/// <summary>The stage camera's fov is a vertical fov (customize_stage.c head comment); false = the engine's 16:9 horizontal fov (re/factions2013/execution-camera-final.md "FOV").</summary>
	public bool StageFovVertical { get; set; }

	/// <summary>Light cones / frustum also drawn while looking through the stage camera.</summary>
	public bool StageGuidesInPreview { get; set; }

	/// <summary>The pose browser's baked data (index.json, looks/*.skin, clips/m|f/*.anim; Core/StagePoses.cs).</summary>
	public string StagePosesDir { get; set; } = StagePoses.DefaultRoot;

	/// <summary>The 256 m ground grid + axis bars at y = 0 (off while a map is loaded: it clips into the geometry).</summary>
	public bool ShowGroundGrid { get; set; } = true;

	public string ScenePivotMode { get; set; } = "Pivot";

	/// <summary>handle position for multi-selections: "Center" = one handle at the selection centre, the group moves / turns / scales as one (Unity default); "Pivot" = each object in place.</summary>
	public string HandlePivot { get; set; } = "Center";

	public bool AutosaveEnabled { get; set; } = true;

	public int AutosaveMinutes { get; set; } = 3;

	public float FlySpeedMultiplier { get; set; } = 1f;

	// ---- Unity manual pass: Scene camera settings (Unity View Options > Camera Settings)

	/// <summary>Vertical field of view in degrees; 0 = the renderer default.</summary>
	public float SceneCameraFov { get; set; }

	/// <summary>Unity Dynamic Clipping: near / far follow the view distance. Off = SceneCameraNear / SceneCameraFar.</summary>
	public bool SceneCameraDynamicClipping { get; set; } = true;

	public float SceneCameraNear { get; set; } = 0.1f;

	public float SceneCameraFar { get; set; } = 4000f;

	/// <summary>Unity Camera Easing: fly motion eases in / out.</summary>
	public bool SceneCameraEasing { get; set; }

	/// <summary>Unity Camera Acceleration: fly speed grows while a move key is held.</summary>
	public bool SceneCameraAcceleration { get; set; }

	/// <summary>Fly speed multiplier range for the mouse wheel while flying (Unity Camera Speed Min / Max).</summary>
	public float SceneCameraSpeedMin { get; set; } = 0.05f;

	public float SceneCameraSpeedMax { get; set; } = 50f;

	/// <summary>Ctrl+K opens the Search window (Unity). Off = Ctrl+K stays Map check. While on, Map check is Ctrl+Shift+K.</summary>
	public bool CtrlKOpensSearch { get; set; } = true;

	/// <summary>Unity Hierarchy "Rename New Objects": a new empty (Create Empty / Child / Parent / Here) starts in rename mode.</summary>
	public bool RenameNewObjects { get; set; } = true;

	/// <summary>Camera Settings were changed by the user (the scene camera then manages near / far itself).</summary>
	public bool SceneCameraCustom { get; set; }

	/// <summary>Max vertices per uploaded mesh chunk (a larger merged mesh is split).</summary>
	public int MaxMeshChunkVertices { get; set; } = 200000;

	/// <summary>Restrict the Vulkan loader to the real GPU's driver and set the Windows per-app GPU preference to high performance.</summary>
	public bool PreferRealGpu { get; set; } = true;

	/// <summary>Consecutive startups that died in renderer init (auto backend rotation: OpenGl -> Vulkan -> Disabled).</summary>
	public int RendererCrashCount { get; set; }


	public Dictionary<string, string> ProcessTypeColors
	{
		get
		{
			return _processTypeColors;
		}
		set
		{
			_processTypeColors = value ?? new Dictionary<string, string>();
		}
	}

	[JsonIgnore]
	public string GameDirectoryMain
	{
		get
		{
			if (GameDirectory.Length <= 0)
			{
				return "";
			}
			return Path.Combine(GameDirectory, "build", "pc", "main");
		}
	}

	[JsonIgnore]
	public bool GameDirectoryIsValid
	{
		get
		{
			if (GameDirectory.Length > 0)
			{
				return Directory.Exists(GameDirectoryMain);
			}
			return false;
		}
	}

	public static EditorSettings Load()
	{
		try
		{
			if (File.Exists(AppPaths.SettingsPath))
			{
				EditorSettings s = JsonConvert.DeserializeObject<EditorSettings>(File.ReadAllText(AppPaths.SettingsPath)) ?? new EditorSettings();
				if (s.UnitySettingsVersion < 1)
				{
					if (s.MaxMapTriangles == 8000000)
					{
						s.MaxMapTriangles = 0;
					}
					s.UnitySettingsVersion = 1;
				}
				return s;
			}
		}
		catch (Exception ex)
		{
			Log.Warn("Failed to load settings: " + ex.Message);
		}
		return new EditorSettings();
	}

	public void Save()
	{
		try
		{
			// Merge into the existing file: keys this build does not know (written by other builds / by hand) survive.
			Newtonsoft.Json.Linq.JObject merged;
			try
			{
				merged = File.Exists(AppPaths.SettingsPath) ? Newtonsoft.Json.Linq.JObject.Parse(File.ReadAllText(AppPaths.SettingsPath)) : new Newtonsoft.Json.Linq.JObject();
			}
			catch
			{
				merged = new Newtonsoft.Json.Linq.JObject();
			}
			Newtonsoft.Json.Linq.JObject mine = Newtonsoft.Json.Linq.JObject.FromObject(this);
			foreach (var prop in mine.Properties())
			{
				merged[prop.Name] = prop.Value;
			}
			string tmp = AppPaths.SettingsPath + ".tmp";
			File.WriteAllText(tmp, merged.ToString(Formatting.Indented));
			File.Move(tmp, AppPaths.SettingsPath, overwrite: true);
		}
		catch (Exception ex)
		{
			Log.Warn("Failed to save settings: " + ex.Message);
		}
	}

	public void AddRecentPackage(string path)
	{
		RecentPackages.RemoveAll((string p) => string.Equals(p, path, StringComparison.OrdinalIgnoreCase));
		RecentPackages.Insert(0, path);
		if (RecentPackages.Count > 10)
		{
			RecentPackages.RemoveRange(10, RecentPackages.Count - 10);
		}
	}
}
