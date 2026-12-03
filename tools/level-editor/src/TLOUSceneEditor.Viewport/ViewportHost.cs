using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Windows.Input;
using Egodystonic.TinyFFR;
using Egodystonic.TinyFFR.Assets.Materials;
using Egodystonic.TinyFFR.Assets.Meshes;
using Egodystonic.TinyFFR.Environment.Input;
using Egodystonic.TinyFFR.Factory.Local;
using Egodystonic.TinyFFR.Rendering;
using Egodystonic.TinyFFR.World;
using Egodystonic.TinyFFR.Wpf;
using TLOUSceneEditor.Core;
using TLOUSceneEditor.Editing;

namespace TLOUSceneEditor.Viewport;

public sealed partial class ViewportHost : IDisposable
{
	private record struct MarkerEntry(ModelInstance Instance, Vector3 BaseScale, bool UsesArtGroupMesh);

	private sealed class NavOverlay
	{
		public ModelInstance? Instance;

		public Mesh? Mesh;

		public bool InScene;

		public ColorVect Color;
	}

	private record struct DragStartState(Vector3 Position, Vector3 Rotation, Vector3 Scale, Quaternion? SourceQuat, Quaternion EffectiveQuat);

	private readonly EditorDocument _document;

	private readonly EditorSettings _settings;

	private LocalTinyFfrFactory _factory;

	private Scene _scene;

	private Scene _overlayScene;

	private Camera _camera;

	private Renderer _sceneRenderer;

	private Renderer _overlayRenderer;

	private RendererCompositor _compositor;

	private Gizmo _gizmo;

	private IDisposable? _uiLoop;

	private Mesh _cubeMarkerMesh;

	private Mesh _sphereMarkerMesh;

	private Mesh _unitCubeMesh;

	private readonly Dictionary<Spawner, MarkerEntry> _markers = new Dictionary<Spawner, MarkerEntry>();

	private readonly Dictionary<ModelInstance, Spawner> _instanceToSpawner = new Dictionary<ModelInstance, Spawner>();

	private readonly Dictionary<string, Mesh?> _artGroupMeshCache = new Dictionary<string, Mesh?>(StringComparer.OrdinalIgnoreCase);

	private readonly List<ModelInstance> _mapInstances = new List<ModelInstance>();

	private readonly List<Mesh> _mapMeshes = new List<Mesh>();

	private readonly List<Vector3> _mapWorldPositions = new List<Vector3>();

	private readonly List<(Vector3 A, Vector3 B, Vector3 C)> _groundTriangles = new List<(Vector3, Vector3, Vector3)>();

	private readonly Dictionary<Spawner, ScenePrimitive> _labels = new Dictionary<Spawner, ScenePrimitive>();

	private static readonly PrimitivePaintbrush LabelPaintbrush = new PrimitivePaintbrush(ColorVect.FromRgb24(15198185), ColorVect.FromRgb24(657931));

	private NavMeshDocument? _navDoc;

	private readonly Dictionary<NavMeshInfo, NavOverlay> _navOverlays = new Dictionary<NavMeshInfo, NavOverlay>();

	private readonly Dictionary<ModelInstance, NavMeshInfo> _instanceToNavMesh = new Dictionary<ModelInstance, NavMeshInfo>();

	private readonly List<ScenePrimitive> _navPolyHighlight = new List<ScenePrimitive>();

	private ModelInstance? _navHelper;

	private readonly List<ModelInstance> _navVertexHandles = new List<ModelInstance>();

	private readonly Dictionary<ModelInstance, int> _navVertexHandleIndex = new Dictionary<ModelInstance, int>();

	private Vector3 _navHelperLastDragPosition;

	private bool _navHelperDragging;

	private int _navDragVertex = -1;

	private NavMeshDocument.MeshSnapshot? _navDragSnapshot;

	private bool _navDragMoved;

	private XYPair<int> _lastMousePosition;

	private const float NavOverlayLift = 0.04f;

	private static readonly PrimitivePaintbrush NavHighlightPaintbrush = new PrimitivePaintbrush(ColorVect.FromRgb24(16757304), null, null);

	private static readonly PrimitivePaintbrush NavEdgePaintbrush = new PrimitivePaintbrush(ColorVect.FromRgb24(2607336), null, null);

	private static readonly PrimitivePaintbrush NavPortalPaintbrush = new PrimitivePaintbrush(ColorVect.FromRgb24(15226312), null, null);

	private static readonly PrimitivePaintbrush NavPostsPaintbrush = new PrimitivePaintbrush(ColorVect.FromRgb24(13127760), null, null);

	private readonly List<ScenePrimitive> _navDetailPrimitives = new List<ScenePrimitive>();

	private readonly List<ScenePrimitive> _navPostsPrimitives = new List<ScenePrimitive>();

	private FeatureDocument? _featureDoc;

	private readonly List<ScenePrimitive> _featurePrimitives = new List<ScenePrimitive>();

	private readonly List<ScenePrimitive> _featureHighlight = new List<ScenePrimitive>();

	private ModelInstance? _featHelper;

	private readonly List<ModelInstance> _featHandles = new List<ModelInstance>();

	private readonly Dictionary<ModelInstance, int> _featHandleIndex = new Dictionary<ModelInstance, int>();

	private bool _featDragging;

	private int _featDragEnd = -1;

	private Vector3 _featLastDragPosition;

	private FeatureDbInfo? _featDragSnapshot;

	private bool _featDragMoved;

	private static readonly PrimitivePaintbrush ClimbEdgePaintbrush = new PrimitivePaintbrush(ColorVect.FromRgb24(15909432), null, null);

	/// <summary>Edges the build scripts generate (rails / windows / pile / ledges): orange; edges drawn in the editor: green; stock stays as before.</summary>
	private static readonly PrimitivePaintbrush ClimbGeneratedPaintbrush = new PrimitivePaintbrush(ColorVect.FromRgb24(16739072), null, null);

	private static readonly PrimitivePaintbrush ClimbUserPaintbrush = new PrimitivePaintbrush(ColorVect.FromRgb24(4062054), null, null);

	private static readonly PrimitivePaintbrush EdgeToolSegPaintbrush = new PrimitivePaintbrush(ColorVect.FromRgb24(4062054), null, null);

	private static readonly PrimitivePaintbrush EdgeToolPreviewPaintbrush = new PrimitivePaintbrush(ColorVect.FromRgb24(16777215), null, null);

	private static readonly PrimitivePaintbrush EdgeToolArrowPaintbrush = new PrimitivePaintbrush(ColorVect.FromRgb24(16769024), null, null);

	private static readonly PrimitivePaintbrush EdgeToolPointPaintbrush = new PrimitivePaintbrush(ColorVect.FromRgb24(16711935), null, null);

	private readonly List<ScenePrimitive> _edgeToolPrims = new List<ScenePrimitive>();

	/// <summary>The Alt+click climb edge tool's points / segments / facing arrows / live preview (kind 0 segment, 1 preview, 2 arrow, 3 point). Null clears.</summary>
	public void SetEdgeToolOverlay(IReadOnlyList<(Vector3 A, Vector3 B, int Kind)>? lines)
	{
		foreach (ScenePrimitive p in _edgeToolPrims)
		{
			p.Dispose();
		}
		_edgeToolPrims.Clear();
		if (lines == null)
		{
			return;
		}
		foreach (var (a, b, kind) in lines)
		{
			PrimitivePaintbrush pb = kind switch { 0 => EdgeToolSegPaintbrush, 1 => EdgeToolPreviewPaintbrush, 2 => EdgeToolArrowPaintbrush, _ => EdgeToolPointPaintbrush };
			float w = kind switch { 0 => 0.007f, 1 => 0.004f, 2 => 0.003f, _ => 0.005f };
			_edgeToolPrims.Add(_scene.MirrorLine(new BoundedRay(new Location(a.X, a.Y, a.Z), new Location(b.X, b.Y, b.Z)), in pb, w, includeEndpoints: false, constantScreenSize: true));
		}
	}

	private static readonly PrimitivePaintbrush ClimbPostPaintbrush = new PrimitivePaintbrush(ColorVect.FromRgb24(13130330), null, null);

	private static readonly PrimitivePaintbrush ClimbOutlinePaintbrush = new PrimitivePaintbrush(ColorVect.FromRgb24(4034447), null, null);

	private static readonly PrimitivePaintbrush ClimbHighlightPaintbrush = new PrimitivePaintbrush(ColorVect.FromRgb24(16757304), null, null);

	private ModelInstance? _regionHelper;

	private readonly List<ModelInstance> _regionHandles = new List<ModelInstance>();

	private readonly Dictionary<ModelInstance, int> _regionHandleIndex = new Dictionary<ModelInstance, int>();

	private bool _regionDragging;

	private int _regionDragCorner = -1;

	private Vector3 _regionLastDragPosition;

	private TLOUSceneEditor.Core.RegionInfo? _regionDragSnapshot;

	private bool _regionDragMoved;

	private RegionDocument? _regionDoc;

	private readonly Dictionary<TLOUSceneEditor.Core.RegionInfo, List<ScenePrimitive>> _regionOutlines = new Dictionary<TLOUSceneEditor.Core.RegionInfo, List<ScenePrimitive>>();

	private readonly List<ScenePrimitive> _regionHighlight = new List<ScenePrimitive>();

	private static readonly PrimitivePaintbrush RegionHighlightPaintbrush = new PrimitivePaintbrush(ColorVect.FromRgb24(16757304), null, null);

	private bool _syncingSelection;

	private bool _syncingFromGizmo;

	private bool _multiSelectHeld;

	private readonly HashSet<Spawner> _highlighted = new HashSet<Spawner>();

	private readonly Dictionary<Spawner, DragStartState> _dragStartStates = new Dictionary<Spawner, DragStartState>();

	private readonly List<Spawner> _dragMembers = new List<Spawner>();

	private Spawner? _dragPrimary;

	private Scene _previewScene;

	private Camera _previewCamera;

	private Renderer _previewRenderer;

	private RendererCompositor _previewCompositor;

	private ModelInstance? _previewInstance;

	private bool _previewCreated;

	private bool _previewActive;

	private float _previewSpinDegrees;

	private int _tickSuspensions;

	private Location _lastCameraPosition = new Location(float.NaN, float.NaN, float.NaN);

	public const int PreviewResolution = 512;

	private NavMeshInfo? _navDetailMesh;

	private readonly Dictionary<T2RProcessTypes, Mesh?> _placeholderMeshCache = new Dictionary<T2RProcessTypes, Mesh?>();

	public OrbitCameraController CameraController { get; private set; }

	/// <summary>Labels are drawn by the WPF overlay window instead of TinyFFR text primitives (default on).</summary>
	public static bool UseOverlayLabels = true;

	public GizmoMode Mode
	{
		get
		{
			return _gizmo.Mode;
		}
		set
		{
			_gizmo.Mode = value;
		}
	}

	public GizmoOrientation Orientation
	{
		get
		{
			return _gizmo.Orientation;
		}
		set
		{
			_gizmo.Orientation = value;
		}
	}

	public bool IsDragging => _gizmo.IsDragging;

	public Location CameraPosition => _camera.Position;

	public event Action? CameraMoved;

	public ViewportHost(EditorDocument document, EditorSettings settings)
	{
		_document = document;
		_settings = settings;
	}

	public event Action? RendererStable;

	public event Action? MapGeometryCompleted;

	private int _frameCount;

	private bool _stableRaised;

	private bool _gridPending;

	private readonly System.Diagnostics.Stopwatch _frameClock = System.Diagnostics.Stopwatch.StartNew();

	private readonly Dictionary<List<MeshData>, List<MapPart>> _mapMeshCache = new Dictionary<List<MeshData>, List<MapPart>>(ReferenceEqualityComparer.Instance);

	private readonly Queue<MeshGroupData> _pendingMapGroups = new Queue<MeshGroupData>();

	private long _mapTrianglesLoaded;

	private int _mapGroupsSkipped;

	/// <summary>Groups skipped by the triangle / group caps (kept, so "Load the rest" can upload them later).</summary>
	private readonly List<MeshGroupData> _skippedMapGroups = new List<MeshGroupData>();

	private long _sessionTriangleCapBonus;

	public long MapTriangleCap => VramInfo.AdaptiveTriangleCap(_settings.MaxMapTriangles) + _sessionTriangleCapBonus;

	public long MapTrianglesLoaded => _mapTrianglesLoaded;

	public int SkippedMapGroupCount => _skippedMapGroups.Count;

	public long SkippedMapTriangles
	{
		get
		{
			long n = 0;
			foreach (MeshGroupData g in _skippedMapGroups)
			{
				foreach (MeshData m in g.Meshes)
				{
					n += m.Indices.Count / 3;
				}
			}
			return n;
		}
	}

	/// <summary>Raised (UI thread) when groups were skipped by a cap or "Load the rest" emptied the list.</summary>
	public event Action? SkippedMapGroupsChanged;

	/// <summary>Uploads every group skipped by the caps (raises the caps for this session by what they need).</summary>
	public void LoadSkippedMapGroups()
	{
		if (_skippedMapGroups.Count == 0)
		{
			return;
		}
		long need = SkippedMapTriangles;
		_sessionTriangleCapBonus += need + 1;
		List<MeshGroupData> list = new List<MeshGroupData>(_skippedMapGroups);
		_skippedMapGroups.Clear();
		_mapGroupsSkipped = 0;
		foreach (MeshGroupData g in list)
		{
			_pendingMapGroups.Enqueue(g);
		}
		Log.Info($"Loading the {list.Count} skipped level group(s) ({need:N0} triangles); cap for this session is now {MapTriangleCap:N0}.");
		SkippedMapGroupsChanged?.Invoke();
		if (_uiLoop == null)
		{
			ProcessPendingMapGroups(float.MaxValue);
		}
	}

	private bool IsSafeMode => _settings.SafeMode;

	private RenderQualityConfig BuildQuality()
	{
		if (!_settings.SafeMode)
		{
			RenderQualityConfig quality = new RenderQualityConfig();
			float scale = Math.Clamp(_settings.RenderScale, 0.1f, 1f);
			if (scale < 0.999f)
			{
				quality = new RenderQualityConfig
				{
					ShadowQuality = quality.ShadowQuality,
					ScreenSpaceEffectsQuality = quality.ScreenSpaceEffectsQuality,
					AntiAliasingMode = quality.AntiAliasingMode,
					AmbientOcclusionQuality = quality.AmbientOcclusionQuality,
					AmbientOcclusionStrength = quality.AmbientOcclusionStrength,
					PostProcessingEnabled = quality.PostProcessingEnabled,
					InternalResolutionScalar = scale,
					HdrColorPrecision = quality.HdrColorPrecision,
					ShadowsEnabled = quality.ShadowsEnabled,
					BloomQuality = quality.BloomQuality,
					BloomStrength = quality.BloomStrength,
					DepthOfFieldQuality = quality.DepthOfFieldQuality,
					DepthOfFieldStrength = quality.DepthOfFieldStrength,
					DitheringEnabled = quality.DitheringEnabled
				};
			}
			return quality;
		}
		// Safe mode: lowest everything, no AA, no post-processing, no shadows/AO/bloom/DoF, reduced internal resolution.
		float num = Math.Clamp(Math.Min(_settings.RenderScale, _settings.SafeRenderScale), 0.1f, 1f);
		return new RenderQualityConfig(BuiltInQualityConfiguration.Lowest)
		{
			AntiAliasingMode = AntiAliasingMode.None,
			PostProcessingEnabled = false,
			ShadowsEnabled = false,
			ShadowQuality = Quality.VeryLow,
			ScreenSpaceEffectsQuality = Quality.VeryLow,
			AmbientOcclusionQuality = Quality.VeryLow,
			AmbientOcclusionStrength = 0f,
			BloomQuality = Quality.VeryLow,
			BloomStrength = 0f,
			DepthOfFieldQuality = Quality.VeryLow,
			DepthOfFieldStrength = 0f,
			HdrColorPrecision = Quality.VeryLow,
			DitheringEnabled = false,
			InternalResolutionScalar = num
		};
	}

	private Renderer CreateRenderer(Scene scene, Camera camera, string name)
	{
		BindableRendererCreationConfig config = new BindableRendererCreationConfig
		{
			Quality = BuildQuality(),
			Name = name.AsSpan()
		};
		return _factory.RendererBuilder.CreateBindableRenderer(scene, camera, _factory.ResourceAllocator, ref config);
	}

	public void Initialize(TinyFfrSceneView sceneView, RenderingBackendApi renderingApi = RenderingBackendApi.SystemRecommended)
	{
		Log.Phase($"viewport: creating TinyFFR factory (backend={renderingApi}, vsync={_settings.VSync}, safe={_settings.SafeMode})");
		LocalTinyFfrFactoryConfig factoryConfig = new LocalTinyFfrFactoryConfig();
		if (_settings.SafeMode)
		{
			factoryConfig = new LocalTinyFfrFactoryConfig
			{
				MaxCpuToGpuAssetTransferSizeBytes = 32 * 1024 * 1024
			};
		}
		_factory = new LocalTinyFfrFactory(factoryConfig, null, null, null, new RendererBuilderConfig
		{
			RenderingApi = renderingApi,
			EnableVSync = _settings.VSync
		});
		PrivatePool.Install(_factory);
		Log.Phase("viewport: factory created; creating scenes + camera");
		_scene = _factory.SceneBuilder.CreateScene(ColorVect.FromRgb24(2303534), "Main Scene".AsSpan());
		_overlayScene = _factory.SceneBuilder.CreateScene(null, "Gizmo Overlay Scene".AsSpan());
		_camera = _factory.CameraBuilder.CreateCamera(new Location(8f, 6f, -8f));
		_camera.FarPlaneDistance = 4000f;
		Log.Phase("viewport: creating renderers + compositor (quality: " + (_settings.SafeMode ? "safe/lowest" : "default") + ")");
		_windowMode = !string.Equals(_settings.ViewportMode, "Readback", StringComparison.OrdinalIgnoreCase);
		if (_windowMode)
		{
			try
			{
				CreateNativeWindowRenderers();
			}
			catch (Exception ex)
			{
				Log.Error("Native viewport window could not be created (" + ex.GetType().Name + ": " + ex.Message + "); falling back to the WPF readback path.");
				_windowMode = false;
			}
		}
		if (!_windowMode)
		{
			_sceneRenderer = CreateRenderer(_scene, _camera, "Scene Renderer");
			_overlayRenderer = CreateRenderer(_overlayScene, _camera, "Overlay Renderer");
			_compositor = _factory.RendererBuilder.CreateBindableCompositor("Editor Compositor".AsSpan());
			_compositor.Add(_sceneRenderer, RenderCompositionType.Standard);
			_compositor.Add(_overlayRenderer, RenderCompositionType.RetainPreviousScenes);
		}
		Log.Phase("viewport: creating gizmo");
		IGizmoBuilder gizmoBuilder = _factory.GizmoBuilder;
		Renderer sceneRenderer = _sceneRenderer;
		Renderer overlayRenderer = _overlayRenderer;
		Scene overlayScene = _overlayScene;
		RendererCompositor compositor = _compositor;
		GizmoCreationConfig config = new GizmoCreationConfig
		{
			EnableModeHotkeys = false,
			HandleScreenHeightFraction = _settings.GizmoSize,
			Name = "Editor Gizmo".AsSpan()
		};
		_gizmo = gizmoBuilder.CreateGizmo(sceneRenderer, overlayRenderer, overlayScene, compositor, in config);
		ApplySnapping();
		IMeshBuilder meshBuilder = _factory.AssetLoader.MeshBuilder;
		Cuboid cuboidDesc = new Cuboid(0.2f);
		ReadOnlySpan<char> name = "Marker Cube".AsSpan();
		_cubeMarkerMesh = meshBuilder.CreateMesh(cuboidDesc, null, centreTextureOrigin: false, name);
		Mirror.KeepCube(_cubeMarkerMesh, 0.2f);
		IMeshBuilder meshBuilder2 = _factory.AssetLoader.MeshBuilder;
		Sphere sphereDesc = new Sphere(0.2f);
		name = "Marker Sphere".AsSpan();
		_sphereMarkerMesh = meshBuilder2.CreateMesh(sphereDesc, null, 2, name);
		Mirror.KeepSphere(_sphereMarkerMesh, 0.2f);
		IMeshBuilder meshBuilder3 = _factory.AssetLoader.MeshBuilder;
		Cuboid cuboidDesc2 = new Cuboid(1f);
		name = "Unit Cube".AsSpan();
		_unitCubeMesh = meshBuilder3.CreateMesh(cuboidDesc2, null, centreTextureOrigin: false, name);
		Mirror.KeepCube(_unitCubeMesh, 1f);
		Log.Phase("viewport: marker meshes created");
		if (_settings.SafeMode)
		{
			_gridPending = true;
			Log.Info("Safe mode: ground grid deferred until the renderer has produced stable frames (scene starts empty).");
		}
		else
		{
			Log.Phase("viewport: creating ground grid");
			CreateGroundGrid();
		}
		CameraController = new OrbitCameraController(_camera, _settings, sceneView);
		_gizmo.SetSelectionChangedHandler(OnGizmoSelectionChanged);
		_gizmo.SetInstancePickedHandler(OnGizmoInstancePicked);
		_gizmo.SetDragStartedHandler(OnGizmoDragStarted);
		_gizmo.SetTransformChangedHandler(OnGizmoTransformChanged);
		_gizmo.SetDragEndedHandler(OnGizmoDragEnded);
		_document.SpawnerAdded += OnSpawnerAdded;
		_document.SpawnerRemoved += OnSpawnerRemoved;
		_document.SpawnerChanged += OnSpawnerChanged;
		_document.SelectionChanged += OnDocumentSelectionChanged;
		_document.SceneReset += OnSceneReset;
		_sceneViewRef = sceneView;
		if (_windowMode)
		{
			// the WPF view stays as the (invisible) input surface; the native window is attached on Loaded
			if (sceneView.IsLoaded)
			{
				AttachNativeWindow(sceneView);
			}
			else
			{
				sceneView.Loaded += (_, _) => AttachNativeWindow(sceneView);
			}
		}
		else
		{
			sceneView.SizeChanged += (_, _) => UpdateRenderResolution();
			UpdateRenderResolution();
			sceneView.Compositor = _compositor;
		}
		int tickRate = Math.Clamp(_settings.FrameCap, 10, 120);
		Log.Phase($"viewport: initialised; starting render loop at {tickRate} Hz (first frame next)");
		_uiLoop = _factory.ApplicationLoopBuilder.StartWpfUiLoop(sceneView, Tick, tickRate);
	}

	private void CreateGroundGrid()
	{
		TexelRgb24 value = new TexelRgb24(ColorVect.FromRgb24(3817032));
		TexelRgb24 texelRgb = new TexelRgb24(ColorVect.FromRgb24(5922928));
		TexelRgb24 texelRgb2 = new TexelRgb24(ColorVect.FromRgb24(8949920));
		TexelRgb24[] array = new TexelRgb24[262144];
		Array.Fill(array, value);
		for (int i = 0; i < 512; i++)
		{
			for (int j = 64; j < 512; j += 64)
			{
				array[j * 512 + i] = texelRgb;
				array[(j + 1) * 512 + i] = texelRgb;
				array[i * 512 + j] = texelRgb;
				array[i * 512 + j + 1] = texelRgb;
			}
			ReadOnlySpan<int> readOnlySpan = new int[4] { 0, 1, 510, 511 };
			for (int k = 0; k < readOnlySpan.Length; k++)
			{
				int num = readOnlySpan[k];
				array[num * 512 + i] = texelRgb2;
				array[i * 512 + num] = texelRgb2;
			}
		}
		Texture colorMap = _factory.AssetLoader.TextureBuilder.CreateTexture<TexelRgb24>(array, new XYPair<int>(512, 512), isLinearColorspace: false, true, "Grid Tile Texture".AsSpan());
		Material value2 = _factory.AssetLoader.MaterialBuilder.CreateLightingIgnoringMaterial(colorMap, enablePerInstanceEffects: false, "Grid Material".AsSpan());
		QuadMesh quadMesh = _factory.AssetLoader.MeshBuilder.CreateQuadMesh(twoSided: true, backSideInvertsTextures: false, Transform2D.FromScalingOnly(16f), "Grid Quad".AsSpan());
		ModelInstance modelInstance = _factory.ObjectBuilder.CreateModelInstance(quadMesh.UnderlyingMesh, value2, new Transform(new Vect(0f, -0.05f, 0f), Direction.Backward >> Direction.Up, new Vect(256f, 256f, 1f)), "Ground Grid".AsSpan());
		_gridInst.Add(modelInstance);
		_scene.Add(modelInstance);
		Texture colorMap2 = _factory.AssetLoader.TextureBuilder.CreateColorMap(ColorVect.FromRgb24(10528952), includeAlpha: false, "Grid Axis Texture".AsSpan());
		Material value3 = _factory.AssetLoader.MaterialBuilder.CreateLightingIgnoringMaterial(colorMap2, enablePerInstanceEffects: false, "Grid Axis Material".AsSpan());
		ModelInstance gx = _factory.ObjectBuilder.CreateModelInstance(_unitCubeMesh, value3, new Transform(new Vect(0f, -0.02f, 0f), Rotation.None, new Vect(256f, 0.02f, 0.08f)), "Grid X Axis".AsSpan());
		ModelInstance gz = _factory.ObjectBuilder.CreateModelInstance(_unitCubeMesh, value3, new Transform(new Vect(0f, -0.02f, 0f), Rotation.None, new Vect(0.08f, 0.02f, 256f)), "Grid Z Axis".AsSpan());
		_scene.Add(gx);
		_scene.Add(gz);
		_gridInst.Add(gx);
		_gridInst.Add(gz);
		_gridInScene = true;
		SetGroundGridVisible(_gridWanted);
	}

	public void SuspendTicking()
	{
		_tickSuspensions++;
	}

	public void ResumeTicking()
	{
		if (_tickSuspensions > 0)
		{
			_tickSuspensions--;
		}
	}

	private void Tick(TimeSpan deltaTime, ILatestInputRetriever input)
	{
		if (_tickSuspensions > 0)
		{
			return;
		}
		ILatestKeyboardAndMouseInputRetriever keyboardAndMouse = input.KeyboardAndMouse;
		_lastMousePosition = keyboardAndMouse.MouseCursorPosition;
		_multiSelectHeld = Keyboard.Modifiers.HasFlag(ModifierKeys.Control);
		if (_gizmo.IsDragging)
		{
			ApplyStageCamera();
			_gizmo.Update(keyboardAndMouse);
		}
		else if (ApplyStageCamera())
		{
			_gizmo.Update(keyboardAndMouse);   // CUSTOMIZE stage preview: the view is the stage camera; models / lights stay draggable
		}
		else
		{
			CameraController.Tick(keyboardAndMouse);
			if (!CameraController.IsControllingCamera(keyboardAndMouse))
			{
				_gizmo.Update(keyboardAndMouse);
			}
			else
			{
				_gizmo.RefreshVisuals();
			}
		}
		if (_frameCount < 10)
		{
			Log.Phase($"render: frame {_frameCount} begin (compositor.RenderAll)");
		}
		GroupTick();
		long frameStart = _frameClock.ElapsedTicks;
		if (!TickGameView() || _frameCount % 30 == 0)
		{
			RenderMainFrame();
		}
		double frameMs = (_frameClock.ElapsedTicks - frameStart) * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
		_frameCount++;
		if (_frameCount <= 10)
		{
			Log.Phase($"render: frame {_frameCount - 1} done in {frameMs:F1} ms");
		}
		else if (frameMs > 250.0)
		{
			Log.Warn($"Slow frame {_frameCount}: RenderAll took {frameMs:F0} ms (the Windows GPU timeout is ~2000 ms).");
		}
		if (_frameCount == 3 && _gridPending)
		{
			_gridPending = false;
			try
			{
				Log.Phase("viewport: creating ground grid (deferred, safe mode)");
				CreateGroundGrid();
				Log.Phase("viewport: ground grid created");
			}
			catch (Exception ex)
			{
				Log.Error("Ground grid creation failed: " + ex.Message);
			}
		}
		FollowFeatureOverlay();
		if (_pendingMapGroups.Count > 0 && _frameCount > 3)
		{
			ProcessPendingMapGroups();
		}
		else if (_drawQueue.Count > 0 && _frameCount > 3)
		{
			ProcessDrawModeQueue();   // draw mode change: rebuild level meshes a slice per frame
		}
		else if (_frameCount > 3)
		{
			TickFullTex();   // Textured: full-size textures from the game dicts (ViewportHost.FullTex.cs)
		}
		if (_frameCount == 120 && !_stableRaised)
		{
			_stableRaised = true;
			Log.Phase("render: 120 frames rendered without a hang - renderer considered stable");
			this.RendererStable?.Invoke();
		}
		if (_previewActive && _previewCreated)
		{
			ModelInstance? previewInstance = _previewInstance;
			if (previewInstance.HasValue)
			{
				ModelInstance valueOrDefault = previewInstance.GetValueOrDefault();
				_previewSpinDegrees = (_previewSpinDegrees + (float)deltaTime.TotalSeconds * 30f) % 360f;
				valueOrDefault.SetRotation(Direction.Up % Angle.FromDegrees(_previewSpinDegrees));
			}
			if (RenderBackpressureOk())
			{
				try
				{
					_previewCompositor.RenderAll();
				}
				catch (Exception ex2)
				{
					Log.Warn("Preview render failed: " + ex2.Message);
				}
			}
		}
		Location position = _camera.Position;
		if (position != _lastCameraPosition)
		{
			_lastCameraPosition = position;
			this.CameraMoved?.Invoke();
		}
	}

	// ---- native window presentation (no CPU readback) ---------------------------------------------------
	// The WPF readback path needs the GPU to finish a readPixels for every frame; on this machine (AMD RX 9070 XT + OpenGL) it
	// never completes, not even for the first frame. Presenting through a real window swapchain does not use readbacks at all.

	private bool _windowMode;

	private bool _windowAttached;

	private Egodystonic.TinyFFR.Environment.Local.Window _nativeWindow;

	private IntPtr _nativeHwnd;

	private NativeViewportHost? _nativeHost;

	private int _windowFramesRendered;

	private void CreateNativeWindowRenderers()
	{
		Egodystonic.TinyFFR.Environment.Local.Display? display = _factory.DisplayDiscoverer.Primary;
		if (!display.HasValue)
		{
			throw new InvalidOperationException("no display found");
		}
		string title = "TLOUSceneEditor-Viewport-" + Guid.NewGuid().ToString("N");
		Log.Phase("viewport: creating native viewport window");
		_nativeWindow = _factory.WindowBuilder.CreateWindow(display.Value, null, new XYPair<int>(1280, 720), new XYPair<int>(0, 0), title.AsSpan());
		_nativeHwnd = NativeViewportHost.FindOwnWindowByTitle(title);
		if (_nativeHwnd == IntPtr.Zero)
		{
			throw new InvalidOperationException("could not find the native window's HWND");
		}
		NativeViewportHost.HideWindow(_nativeHwnd);
		Log.Info($"Native viewport window created (HWND 0x{_nativeHwnd.ToInt64():X}), hidden until it is attached to the viewport area.");
		RendererCreationConfig sceneConfig = new RendererCreationConfig
		{
			Quality = BuildQuality(),
			Name = "Scene Renderer".AsSpan()
		};
		RendererCreationConfig overlayConfig = new RendererCreationConfig
		{
			Quality = BuildQuality(),
			Name = "Overlay Renderer".AsSpan()
		};
		_sceneRenderer = _factory.RendererBuilder.CreateRenderer<Egodystonic.TinyFFR.Environment.Local.Window>(_scene, _camera, _nativeWindow, in sceneConfig);
		_overlayRenderer = _factory.RendererBuilder.CreateRenderer<Egodystonic.TinyFFR.Environment.Local.Window>(_overlayScene, _camera, _nativeWindow, in overlayConfig);
		_compositor = _factory.RendererBuilder.CreateCompositor(_nativeWindow, "Editor Compositor".AsSpan());
		_compositor.Add(_sceneRenderer, RenderCompositionType.Standard);
		_compositor.Add(_overlayRenderer, RenderCompositionType.RetainPreviousScenes);
		Log.Phase("viewport: native window renderers created");
	}

	private int _attachTries;

	private void AttachNativeWindow(TinyFfrSceneView sceneView)
	{
		if (_windowAttached)
		{
			return;
		}
		NativeViewportHost? host = null;
		try
		{
			System.Windows.DependencyObject parent = sceneView.Parent;
			host = new NativeViewportHost
			{
				IsHitTestVisible = false,
				Focusable = false
			};
			if (parent is System.Windows.Controls.Panel panel)
			{
				System.Windows.Controls.Grid.SetRow(host, System.Windows.Controls.Grid.GetRow(sceneView));
				System.Windows.Controls.Grid.SetColumn(host, System.Windows.Controls.Grid.GetColumn(sceneView));
				System.Windows.Controls.Grid.SetRowSpan(host, System.Windows.Controls.Grid.GetRowSpan(sceneView));
				System.Windows.Controls.Grid.SetColumnSpan(host, System.Windows.Controls.Grid.GetColumnSpan(sceneView));
				System.Windows.Controls.Panel.SetZIndex(host, System.Windows.Controls.Panel.GetZIndex(sceneView) + 1);
				panel.Children.Add(host);
			}
			else if (parent is System.Windows.Controls.Decorator decorator)
			{
				System.Windows.Controls.Grid grid = new System.Windows.Controls.Grid();
				decorator.Child = null;
				grid.Children.Add(sceneView);
				grid.Children.Add(host);
				decorator.Child = grid;
			}
			else if (parent is System.Windows.Controls.ContentControl contentControl)
			{
				System.Windows.Controls.Grid grid2 = new System.Windows.Controls.Grid();
				contentControl.Content = null;
				grid2.Children.Add(sceneView);
				grid2.Children.Add(host);
				contentControl.Content = grid2;
			}
			else
			{
				throw new InvalidOperationException("unsupported viewport parent " + (parent?.GetType().Name ?? "null"));
			}
			host.UpdateLayout();
			if (!host.Adopt(_nativeHwnd))
			{
				throw new InvalidOperationException("host window was not created (HostHwnd=0)");
			}
			_nativeHost = host;
			_windowAttached = true;
			System.Windows.DpiScale dpi = System.Windows.Media.VisualTreeHelper.GetDpi(sceneView);
			Log.Phase("viewport: native window attached: " + host.Describe());
			if (Math.Abs(dpi.DpiScaleX - 1.0) > 0.01)
			{
				Log.Warn($"Display scaling is {dpi.DpiScaleX:P0}: gizmo picking uses DIP cursor coordinates against a pixel-sized window and will be offset.");
			}
		}
		catch (Exception ex)
		{
			Log.Error("Could not attach the native viewport window: " + ex.GetType().Name + ": " + ex.Message);
			// (user: Open Map left the whole viewport white): the attach raced the window creation and left a dead host covering the scene. Remove it and try again shortly.
			if (host != null && host.Parent is System.Windows.Controls.Panel failedParent)
			{
				failedParent.Children.Remove(host);
			}
			if (_attachTries++ < 40)
			{
				System.Windows.Threading.DispatcherTimer retry = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
				retry.Tick += (_, _) =>
				{
					retry.Stop();
					AttachNativeWindow(sceneView);
				};
				retry.Start();
			}
		}
	}

	private void RenderMainFrameToWindow(long now)
	{
		if (!_windowAttached || now < _renderPausedUntilTicks)
		{
			return;
		}
		try
		{
			_compositor.RenderAll();
			_windowFramesRendered++;
			_renderedTotal++;
			_renderFailuresInRow = 0;
		}
		catch (Exception ex)
		{
			_renderFailuresInRow++;
			if (_renderFailuresInRow <= 3)
			{
				Log.Error("Render failed (frame skipped, editor stays up): " + ex);
			}
			if (_renderFailuresInRow >= 5)
			{
				_renderPausedUntilTicks = now + 2 * System.Diagnostics.Stopwatch.Frequency;
				_renderFailuresInRow = 0;
				Log.Warn("Rendering paused for 2 s after repeated failures.");
			}
			return;
		}
		if (_windowFramesRendered == 1 || _windowFramesRendered == 60)
		{
			Log.Info($"Presented frame {_windowFramesRendered} to the native viewport window: {_nativeHost?.Describe()}.");
		}
		if (now >= _nextDiagTicks && _diagLines < 40)
		{
			_nextDiagTicks = now + 3 * System.Diagnostics.Stopwatch.Frequency;
			_diagLines++;
			Log.Info($"Render stats (window mode): presented {_windowFramesRendered} frame(s), {_nativeHost?.Describe()}, map instances {_mapInstances.Count}, markers {_markers.Count}.");
		}
	}

	// ---- render back-pressure / diagnostics -------------------------------------------------------------
	// RenderAll only QUEUES a frame; its output is copied into a per-frame CPU readback buffer (view size * 4 bytes) that is
	// returned only when the GPU finishes. If the GPU (or software GL) is slower than the 60 Hz tick, or readbacks never
	// complete, an unbounded queue of those buffers exhausts native memory (the System.OutOfMemoryException seen on import).
	// So: never queue more than MaxInFlightFrames, cap the readback size, and survive render exceptions.

	private static System.Reflection.PropertyInfo? _pendingCountProperty;

	private static object? _pendingReadbackMap;

	private static bool _pendingReflectionTried;

	private static System.Reflection.FieldInfo? _sceneViewBitmapField;

	private int _skippedInRow;

	private int _skippedTotal;

	private int _renderedTotal;

	private int _renderFailuresInRow;

	private long _renderPausedUntilTicks;

	private long _nextDiagTicks;

	private int _diagLines;

	private bool _stuckLogged;

	private TinyFfrSceneView? _sceneViewRef;

	private static int GetPendingReadbackCount()
	{
		if (!_pendingReflectionTried)
		{
			_pendingReflectionTried = true;
			try
			{
				Type? type = typeof(LocalTinyFfrFactory).Assembly.GetType("Egodystonic.TinyFFR.Rendering.Local.LocalRendererBuilder");
				System.Reflection.FieldInfo? field = type?.GetField("_pendingRenderTargetReadbacks", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public);
				_pendingReadbackMap = field?.GetValue(null);
				_pendingCountProperty = _pendingReadbackMap?.GetType().GetProperty("Count");
				if (_pendingCountProperty == null)
				{
					Log.Warn("Render back-pressure: could not read TinyFFR's pending readback count; falling back to a fixed frame-rate limit.");
				}
			}
			catch (Exception ex)
			{
				Log.Warn("Render back-pressure reflection failed: " + ex.Message);
			}
		}
		if (_pendingCountProperty == null || _pendingReadbackMap == null)
		{
			return -1;
		}
		try
		{
			return (int)_pendingCountProperty.GetValue(_pendingReadbackMap)!;
		}
		catch
		{
			return -1;
		}
	}

	private bool SceneViewHasDeliveredFrame()
	{
		try
		{
			if (_sceneViewRef == null)
			{
				return false;
			}
			_sceneViewBitmapField ??= typeof(TinyFfrSceneView).GetField("_bitmap", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
			return _sceneViewBitmapField?.GetValue(_sceneViewRef) != null;
		}
		catch
		{
			return false;
		}
	}

	private bool RenderBackpressureOk()
	{
		int limit = Math.Clamp(_settings.MaxInFlightFrames, 1, 8);
		int pending = GetPendingReadbackCount();
		if (pending < 0)
		{
			// no visibility into the queue: render every 3rd tick at most
			return (_frameCount % 3) == 0;
		}
		if (pending < limit)
		{
			return true;
		}
		// Some native backends only complete readbacks while the next frame is being submitted. If nothing completed for ~0.5 s,
		// let one more frame through (up to 3x the limit in total, so memory stays bounded either way).
		return _skippedInRow >= 30 && pending < limit * 3;
	}

	private void RenderMainFrame()
	{
		long now = _frameClock.ElapsedTicks;
		if (_windowMode)
		{
			RenderMainFrameToWindow(now);
			return;
		}
		if (now < _renderPausedUntilTicks)
		{
			return;
		}
		if (!RenderBackpressureOk())
		{
			_skippedInRow++;
			_skippedTotal++;
			if (_skippedInRow == 180 && !_stuckLogged)
			{
				_stuckLogged = true;
				Log.Error($"Render stalled: {GetPendingReadbackCount()} frame(s) queued on the GPU and none completing for ~3 s (delivered a frame to the view: {SceneViewHasDeliveredFrame()}). Not queueing more frames, so memory stays bounded. The GPU/driver (OpenGL on the selected adapter) is not finishing readbacks; try RendererApi Vulkan or SafeRenderScale 0.25 in editor-settings.json.");
			}
			LogRenderDiagnostics(now);
			return;
		}
		_skippedInRow = 0;
		try
		{
			_compositor.RenderAll();
			_renderedTotal++;
			_renderFailuresInRow = 0;
		}
		catch (Exception ex)
		{
			_renderFailuresInRow++;
			if (_renderFailuresInRow <= 3)
			{
				Log.Error("Render failed (frame skipped, editor stays up): " + ex);
			}
			if (_renderFailuresInRow >= 5)
			{
				// back off for 2 s instead of failing 60 times a second
				_renderPausedUntilTicks = now + 2 * System.Diagnostics.Stopwatch.Frequency;
				_renderFailuresInRow = 0;
				Log.Warn("Rendering paused for 2 s after repeated failures.");
			}
			return;
		}
		LogRenderDiagnostics(now);
	}

	private void LogRenderDiagnostics(long nowTicks)
	{
		if (nowTicks < _nextDiagTicks || _diagLines >= 40)
		{
			return;
		}
		_nextDiagTicks = nowTicks + 3 * System.Diagnostics.Stopwatch.Frequency;
		_diagLines++;
		Log.Info($"Render stats: queued {_renderedTotal}, skipped {_skippedTotal}, pending readbacks {GetPendingReadbackCount()}, frame delivered to view: {SceneViewHasDeliveredFrame()}, map instances {_mapInstances.Count}, markers {_markers.Count}.");
	}

	/// <summary>Keeps the readback buffer (and the WPF bitmap) within MaxRenderWidth x MaxRenderHeight whatever the window size / DPI.</summary>
	private void UpdateRenderResolution()
	{
		TinyFfrSceneView? view = _sceneViewRef;
		if (view == null)
		{
			return;
		}
		try
		{
			double w = view.ActualWidth;
			double h = view.ActualHeight;
			if (w < 1.0 || h < 1.0)
			{
				return;
			}
			System.Windows.DpiScale dpi = System.Windows.Media.VisualTreeHelper.GetDpi(view);
			double pw = w * dpi.DpiScaleX;
			double ph = h * dpi.DpiScaleY;
			double scale = Math.Min(1.0, Math.Min(Math.Max(64, _settings.MaxRenderWidth) / pw, Math.Max(64, _settings.MaxRenderHeight) / ph));
			System.Windows.Size size = new System.Windows.Size(Math.Max(1.0, Math.Round(pw * scale)), Math.Max(1.0, Math.Round(ph * scale)));
			if (view.InternalRenderResolution != size)
			{
				view.InternalRenderResolution = size;
				Log.Info($"Viewport render buffer: {size.Width:F0}x{size.Height:F0} (view {w:F0}x{h:F0} DIP at {dpi.DpiScaleX:F2}x DPI).");
			}
		}
		catch (Exception ex)
		{
			Log.Warn("UpdateRenderResolution failed: " + ex.Message);
		}
	}

	public RendererCompositor OpenPreview()
	{
		if (!_previewCreated)
		{
			_previewScene = _factory.SceneBuilder.CreateScene(ColorVect.FromRgb24(328966), "Preview Scene".AsSpan());
			_previewCamera = _factory.CameraBuilder.CreateCamera(new Location(0f, 1f, -3f));
			_previewRenderer = CreateRenderer(_previewScene, _previewCamera, "Preview Renderer");
			IRendererBuilder rendererBuilder = _factory.RendererBuilder;
			BindableRendererCompositorCreationConfig config = new BindableRendererCompositorCreationConfig
			{
				DefaultBufferSize = (X: 512, Y: 512),
				Name = "Preview Compositor".AsSpan()
			};
			_previewCompositor = rendererBuilder.CreateBindableCompositor(in config);
			_previewCompositor.Add(_previewRenderer, RenderCompositionType.Standard);
			_previewCreated = true;
		}
		_previewActive = true;
		return _previewCompositor;
	}

	public void ClosePreview()
	{
		_previewActive = false;
		ClearPreviewInstance();
	}

	private void ClearPreviewInstance()
	{
		ModelInstance? previewInstance = _previewInstance;
		if (previewInstance.HasValue)
		{
			ModelInstance valueOrDefault = previewInstance.GetValueOrDefault();
			_previewScene.Remove(valueOrDefault);
			valueOrDefault.Dispose();
			_previewInstance = null;
		}
	}

	public bool ShowPreviewArtGroup(string artGroup)
	{
		if (!_previewCreated)
		{
			return false;
		}
		ClearPreviewInstance();
		Mesh? mesh = ResolveArtGroupMeshCore(artGroup);
		if (!mesh.HasValue)
		{
			return false;
		}
		IObjectBuilder objectBuilder = _factory.ObjectBuilder;
		Mesh value = mesh.Value;
		ReadOnlySpan<char> name = ("Preview " + artGroup).AsSpan();
		ModelInstance modelInstance = objectBuilder.CreateModelInstance(value, null, null, null, null, name);
		modelInstance.SetDefaultMaterialShadingStyle(DefaultMaterialShadingStyle.Plain3D);
		modelInstance.SetDefaultMaterialBaseColor(ColorVect.FromRgb24(13158606));
		_previewScene.Add(modelInstance);
		_previewInstance = modelInstance;
		_previewSpinDegrees = 0f;
		PositionedCuboid boundingBox = mesh.Value.BoundingBox;
		Location position = boundingBox.Position;
		float num = MathF.Max(MathF.Max(boundingBox.Width, boundingBox.Height) * 0.5f, MathF.Max(boundingBox.Depth * 0.5f, 0.2f)) / MathF.Max(MathF.Tan(_previewCamera.VerticalFieldOfView.Radians * 0.5f), 0.1f) * 1.5f;
		Direction direction = new Direction(0.4f, -0.35f, 1f);
		_previewCamera.Position = position - direction * num;
		_previewCamera.SetViewAndUpDirection(direction, Direction.Up);
		return true;
	}

	// ---- imported level geometry as selectable hierarchy items ---------------------------------------------

	private readonly List<MapItem> _mapItems = new List<MapItem>();

	private readonly Dictionary<List<MeshData>, (Vector3 Min, Vector3 Max, int Verts)> _mapLocalBounds = new Dictionary<List<MeshData>, (Vector3, Vector3, int)>(ReferenceEqualityComparer.Instance);

	private MapItem? _selectedMapItem;

	/// <summary>Every selected level item (Ctrl+click / Ctrl+hierarchy click adds); _selectedMapItem is the primary (last picked).</summary>
	private readonly List<MapItem> _mapSel = new List<MapItem>();

	public IReadOnlyList<MapItem> SelectedMapItems => _mapSel;

	public bool IsMapItemSelected(MapItem it) => _mapSel.Contains(it);

	/// <summary>Raised after any change of the selected level items (also for a Ctrl add / remove that keeps the primary).</summary>
	public event Action? MapSelectionSetChanged;

	private static readonly ColorVect MapDefaultColor = ColorVect.FromRgb24(4540494);

	private static readonly ColorVect MapSelectedColor = ColorVect.FromRgb24(16754483);

	public IReadOnlyList<MapItem> MapItems => _mapItems;

	public MapItem? SelectedMapItem => _selectedMapItem;

	/// <summary>Raised (UI thread) when the map selection changes, from the viewport or from code.</summary>
	public event Action<MapItem?>? MapSelectionChanged;

	/// <summary>Raised when all imported geometry was removed (New Scene).</summary>
	public event Action? MapItemsCleared;

	private (Vector3 Min, Vector3 Max, int Verts) LocalBoundsOf(List<MeshData> meshes)
	{
		if (_mapLocalBounds.TryGetValue(meshes, out var cachedBounds))
		{
			return cachedBounds;
		}
		Vector3 min = new Vector3(float.MaxValue);
		Vector3 max = new Vector3(float.MinValue);
		int verts = 0;
		foreach (MeshData md in meshes)
		{
			foreach (Vector3 v in md.Vertices)
			{
				if (MeshBuilding.IsValidVertex(v))
				{
					min = Vector3.Min(min, v);
					max = Vector3.Max(max, v);
				}
			}
			verts += md.Vertices.Count;
		}
		if (min.X > max.X)
		{
			min = Vector3.Zero;
			max = Vector3.Zero;
		}
		(Vector3, Vector3, int) result = (min, max, verts);
		_mapLocalBounds[meshes] = result;
		return result;
	}

	private void RegisterMapItem(MeshGroupData group, long triangles, List<ModelInstance> instances)
	{
		var (lmin, lmax, verts) = LocalBoundsOf(group.Meshes);
		Vector3 wmin = new Vector3(float.MaxValue);
		Vector3 wmax = new Vector3(float.MinValue);
		for (int i = 0; i < 8; i++)
		{
			Vector3 corner = new Vector3((i & 1) == 0 ? lmin.X : lmax.X, (i & 2) == 0 ? lmin.Y : lmax.Y, (i & 4) == 0 ? lmin.Z : lmax.Z);
			Vector3 w = Vector3.Transform(corner, group.Transform);
			wmin = Vector3.Min(wmin, w);
			wmax = Vector3.Max(wmax, w);
		}
		string baseName = System.Text.RegularExpressions.Regex.Replace(group.Name, "-\\d+$", "");
		_mapItems.Add(new MapItem
		{
			Index = _mapItems.Count,
			Name = group.Name,
			BaseName = baseName.Length > 0 ? baseName : group.Name,
			Source = group.Source,
			Transform = group.Transform,
			BaseTransform = group.Transform,
			Meshes = group.Meshes,
			Instances = instances,
			BoundsMin = wmin,
			BoundsMax = wmax,
			Triangles = triangles,
			VegCard = IsVegetationCard(group.Name),
			Vertices = verts,
			RecordOffset = group.RecordOffset,
			PlacementOffset = group.PlacementOffset
		});
		if (_filterItems != null)
		{
			MapItem added = _mapItems[_mapItems.Count - 1];
			if (!_filterItems.Contains(added))
			{
				SetMapItemColor(added, FilterGrey);
			}
		}
		RaiseMapItemAdded(_mapItems[_mapItems.Count - 1]);
	}

	private void SetMapItemColor(MapItem item, ColorVect color)
	{
		if (color.Equals(MapDefaultColor) && ProjectFlatColor(item) is ColorVect flat)
		{
			color = flat;   // a Project material in the unlit mode
		}
		foreach (ModelInstance inst in item.Instances)
		{
			try
			{
				if (!ColorTexturedInstance(inst, color))
				{
					inst.SetDefaultMaterialBaseColor(DrawMode == SceneDrawMode.Wireframe && color.Equals(MapDefaultColor) ? MapWireColor : color);
				}
			}
			catch (Exception ex)
			{
				Log.Warn("Map highlight failed: " + ex.Message);
				return;
			}
		}
	}

	/// <summary>Selects a geometry item (null = none). Clears spawner / nav / region / climb-edge selection when selecting.</summary>
	public void SelectMapItem(MapItem? item, bool frame = false)
	{
		if (ReferenceEquals(item, _selectedMapItem) && _mapSel.Count == (item == null ? 0 : 1))
		{
			if (frame && item != null)
			{
				FrameMapItem(item);
			}
			return;
		}
		SetMapSelection(item == null ? new List<MapItem>() : new List<MapItem> { item }, item, frame);
	}

	/// <summary>Ctrl+click: adds the item to the selection or removes it (primary = the added item, or the last one left).</summary>
	public void ToggleMapItem(MapItem item)
	{
		List<MapItem> n = new List<MapItem>(_mapSel);
		if (!n.Remove(item))
		{
			n.Add(item);
			SetMapSelection(n, item, false);
		}
		else
		{
			SetMapSelection(n, n.Count > 0 ? n[n.Count - 1] : null, false);
		}
	}

	/// <summary>Replaces the whole level-item selection (hierarchy range / folder selects).</summary>
	public void SetMapItems(IEnumerable<MapItem> items, MapItem? primary = null)
	{
		List<MapItem> n = items.Distinct().ToList();
		SetMapSelection(n, primary ?? (n.Count > 0 ? n[n.Count - 1] : null), false);
	}

	private void SetMapSelection(List<MapItem> items, MapItem? item, bool frame)
	{
		Log.Phase("select: map item " + (item?.Name ?? "(none)") + (items.Count > 1 ? " +" + (items.Count - 1) : ""));
		foreach (MapItem old in _mapSel.Where(o => !items.Contains(o)).ToList())
		{
			SetMapItemColor(old, MapItemBase(old));
		}
		item ??= items.Count > 0 ? items[items.Count - 1] : null;
		_mapSel.Clear();
		_mapSel.AddRange(items);
		_selectedMapItem = item;
		foreach (MapItem sel in items)
		{
			SetMapItemColor(sel, MapSelectedColor);
		}
		if (item != null)
		{
			bool wasSyncing = _syncingSelection;
			_syncingSelection = true;
			try
			{
				_document.Select(null);
				_navDoc?.Select(null);
				_regionDoc?.Select(null);
				_featureDoc?.Select(-1);
				_gizmo.ClearSelection();
			}
			finally
			{
				_syncingSelection = wasSyncing;
			}
			if (frame)
			{
				FrameMapItem(item);
			}
		}
		this.MapSelectionChanged?.Invoke(item);
		this.MapSelectionSetChanged?.Invoke();
		Log.Phase("select: map item done");
	}

	public void FrameMapItem(MapItem item)
	{
		Vector3 c = item.Center;
		float radius = MathF.Max(item.Size.Length() * 0.5f, 1f);
		CameraController.Frame(new Location(c.X, c.Y, c.Z), radius);
	}

	/// <summary>CPU pick against the imported geometry under the cursor: AABB candidates first, then exact triangle tests in the item's local space.</summary>
	private MapItem? PickMapItem()
	{
		if (_mapItems.Count == 0)
		{
			return null;
		}
		Ray ray = _sceneRenderer.CastRayFromRenderSurface(_lastMousePosition);
		Vector3 origin = new Vector3(ray.StartPoint.X, ray.StartPoint.Y, ray.StartPoint.Z);
		Vector3 dir = new Vector3(ray.Direction.X, ray.Direction.Y, ray.Direction.Z);
		return RaycastMapItems(origin, dir, out _, exactOnly: false, skipLocked: true);
	}

	/// <summary>Ray from a render-surface pixel (camera ray).</summary>
	public (Vector3 Origin, Vector3 Direction) RayFromSurface(int x, int y)
	{
		Ray ray = _sceneRenderer.CastRayFromRenderSurface(new XYPair<int>(x, y));
		return (new Vector3(ray.StartPoint.X, ray.StartPoint.Y, ray.StartPoint.Z), Vector3.Normalize(new Vector3(ray.Direction.X, ray.Direction.Y, ray.Direction.Z)));
	}

	/// <summary>Where a new object goes (Unity: the surface under the cursor / view centre, else the pivot; never the world origin).
	/// surfacePixel = render-surface pixel to cast through, null = view centre.</summary>
	public Vector3 GetPlacementPosition((int X, int Y)? surfacePixel = null)
	{
		try
		{
			Vector3 origin;
			Vector3 dir;
			if (surfacePixel.HasValue)
			{
				(origin, dir) = RayFromSurface(surfacePixel.Value.X, surfacePixel.Value.Y);
			}
			else
			{
				origin = new Vector3(_camera.Position.X, _camera.Position.Y, _camera.Position.Z);
				dir = Vector3.Normalize(new Vector3(_camera.ViewDirection.X, _camera.ViewDirection.Y, _camera.ViewDirection.Z));
			}
			if (RaycastMapItems(origin, dir, out float t, exactOnly: true) != null && t < 2000f)
			{
				return origin + dir * t;
			}
			// no level geometry hit: the y = pivot-height plane, if in front and near
			Vector3 pivot = GetSpawnPosition();
			if (MathF.Abs(dir.Y) > 1E-4f)
			{
				float tp = (pivot.Y - origin.Y) / dir.Y;
				if (tp > 0f && tp < 500f)
				{
					return origin + dir * tp;
				}
			}
			return pivot;
		}
		catch (Exception ex)
		{
			Log.Warn("Placement raycast failed: " + ex.Message);
			return GetSpawnPosition();
		}
	}

	/// <summary>Closest map item along a world ray (AABB candidates, then exact triangles). exactOnly: no AABB-only fallback.</summary>
	public MapItem? RaycastMapItems(Vector3 origin, Vector3 dir, out float hitT, bool exactOnly, bool skipLocked = false)
	{
		hitT = float.MaxValue;
		List<(float T, MapItem Item)> candidates = new List<(float, MapItem)>();
		foreach (MapItem item in _mapItems)
		{
			if (item.Hidden || (skipLocked && item.Locked) || (_filterItems != null && !_filterItems.Contains(item)))
			{
				continue;
			}
			if (item.VegCard && (exactOnly || item.Instances.Count == 0))
			{
				continue;   // grass cards: never a placement surface; not clickable while not drawn (Shaded / Wireframe)
			}
			float tEnter = 0f;
			float tExit = float.MaxValue;
			bool hit = true;
			for (int axis = 0; axis < 3 && hit; axis++)
			{
				float o = axis == 0 ? origin.X : axis == 1 ? origin.Y : origin.Z;
				float d = axis == 0 ? dir.X : axis == 1 ? dir.Y : dir.Z;
				float mn = (axis == 0 ? item.BoundsMin.X : axis == 1 ? item.BoundsMin.Y : item.BoundsMin.Z) - 0.01f;
				float mx = (axis == 0 ? item.BoundsMax.X : axis == 1 ? item.BoundsMax.Y : item.BoundsMax.Z) + 0.01f;
				if (MathF.Abs(d) < 1E-8f)
				{
					if (o < mn || o > mx)
					{
						hit = false;
					}
					continue;
				}
				float t1 = (mn - o) / d;
				float t2 = (mx - o) / d;
				if (t1 > t2)
				{
					(t1, t2) = (t2, t1);
				}
				tEnter = MathF.Max(tEnter, t1);
				tExit = MathF.Min(tExit, t2);
				if (tEnter > tExit)
				{
					hit = false;
				}
			}
			if (hit)
			{
				candidates.Add((tEnter, item));
			}
		}
		if (candidates.Count == 0)
		{
			return null;
		}
		candidates.Sort((a, b) => a.T.CompareTo(b.T));
		MapItem? best = null;
		float bestT = float.MaxValue;
		int tested = 0;
		foreach (var (tEnter, item) in candidates)
		{
			if (tEnter > bestT)
			{
				break;
			}
			if (++tested > 64)
			{
				break;
			}
			if (!Matrix4x4.Invert(item.Transform, out Matrix4x4 inverse))
			{
				continue;
			}
			Vector3 lo = Vector3.Transform(origin, inverse);
			Vector3 ld = Vector3.TransformNormal(dir, inverse);
			float scale = ld.Length();
			if (scale < 1E-12f)
			{
				continue;
			}
			ld /= scale;
			foreach (MeshData md in item.Meshes)
			{
				int vc = md.Vertices.Count;
				for (int i = 0; i + 2 < md.Indices.Count; i += 3)
				{
					int ia = md.Indices[i];
					int ib = md.Indices[i + 1];
					int ic = md.Indices[i + 2];
					if ((uint)ia >= (uint)vc || (uint)ib >= (uint)vc || (uint)ic >= (uint)vc)
					{
						continue;
					}
					float? t = RayTriangleDoubleSided(lo, ld, md.Vertices[ia], md.Vertices[ib], md.Vertices[ic]);
					if (t.HasValue)
					{
						float worldT = t.Value / scale;
						if (worldT < bestT)
						{
							bestT = worldT;
							best = item;
						}
					}
				}
			}
		}
		hitT = bestT;
		if (best == null && !exactOnly)
		{
			hitT = candidates[0].T;
			return candidates[0].Item;
		}
		return best;
	}

	private static float? RayTriangleDoubleSided(Vector3 origin, Vector3 direction, Vector3 a, Vector3 b, Vector3 c)
	{
		Vector3 e1 = b - a;
		Vector3 e2 = c - a;
		Vector3 p = Vector3.Cross(direction, e2);
		float det = Vector3.Dot(e1, p);
		if (MathF.Abs(det) < 1E-9f)
		{
			return null;
		}
		float inv = 1f / det;
		Vector3 s = origin - a;
		float u = inv * Vector3.Dot(s, p);
		if (u < 0f || u > 1f)
		{
			return null;
		}
		Vector3 q = Vector3.Cross(s, e1);
		float v = inv * Vector3.Dot(direction, q);
		if (v < 0f || u + v > 1f)
		{
			return null;
		}
		float t = inv * Vector3.Dot(e2, q);
		return t > 1E-6f ? t : null;
	}

	public void LoadMapGeometry(List<MeshGroupData> meshGroups, string source = "", string sourcePath = "")
	{
		if (source.Length > 0 && sourcePath.Length > 0)
		{
			_sourcePaths[source] = System.IO.Path.GetFullPath(sourcePath);
		}
		if (source.Length > 0)
		{
			foreach (MeshGroupData g in meshGroups)
			{
				if (g.Source.Length == 0)
				{
					g.Source = source;
				}
			}
		}
		// Level geometry is uploaded incrementally (a few groups per frame, time-budgeted) instead of in one
		// frame-long burst, and capped, so one huge upload / first frame can never exceed the GPU timeout.
		int num = 0;
		int proxies = 0;
		long proxyTris = 0;
		foreach (MeshGroupData meshGroup in meshGroups)
		{
			if (MapKit.IsProxyGeometry(meshGroup.Name, meshGroup.AssetPath))
			{
				proxies++;                       // shadow-caster / occluder proxies: never drawn in game, only a huge slanted slab in the editor (Shipyard, )
				proxyTris += meshGroup.Meshes.Sum(m => (long)m.Indices.Count / 3);
				continue;
			}
			if (num >= Math.Max(_settings.MaxMapGroups, 200000))
			{
				_mapGroupsSkipped++;
				_skippedMapGroups.Add(meshGroup);
				continue;
			}
			_pendingMapGroups.Enqueue(meshGroup);
			num++;
		}
		if (proxies > 0)
		{
			Log.Info($"{source}: skipped {proxies} shadow-only / occluder proxy group(s) ({proxyTris:N0} triangles) - not drawn in game.");
		}
		Log.Phase($"map: queued {num} mesh group(s) for incremental upload ({_mapGroupsSkipped} skipped by the MaxMapGroups={_settings.MaxMapGroups} cap)");
		if (_uiLoop == null)
		{
			ProcessPendingMapGroups(float.MaxValue);
		}
	}

	private void ProcessPendingMapGroups()
	{
		ProcessPendingMapGroups(_settings.SafeMode ? _settings.MapChunkBudgetMs : Math.Max(_settings.MapChunkBudgetMs, 30f));
	}

	private void ProcessPendingMapGroups(float budgetMs)
	{
		long timestamp = System.Diagnostics.Stopwatch.GetTimestamp();
		int num = 0;
		while (_pendingMapGroups.Count > 0)
		{
			double num2 = (System.Diagnostics.Stopwatch.GetTimestamp() - timestamp) * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
			if (num > 0 && num2 >= (double)budgetMs)
			{
				break;
			}
			MeshGroupData meshGroup = _pendingMapGroups.Dequeue();
			num++;
			try
			{
				AddMapGroup(meshGroup);
			}
			catch (Exception ex)
			{
				Log.Error($"Map group '{meshGroup.Name}' failed to upload and was skipped: {ex.Message}");
			}
			if (_pendingMapGroups.Count == 0)
			{
				Log.Phase($"map: geometry upload finished: {_mapInstances.Count} instance(s), {_mapTrianglesLoaded} triangles");
				if (_skippedMapGroups.Count > 0)
				{
					Log.Warn($"{_skippedMapGroups.Count} level group(s) ({SkippedMapTriangles:N0} triangles) not loaded: triangle cap {MapTriangleCap:N0}. Click 'Load the rest' in the scene view.");
					SkippedMapGroupsChanged?.Invoke();
				}
				this.MapGeometryCompleted?.Invoke();
			}
		}
	}

	private void AddMapGroup(MeshGroupData meshGroup)
	{
		long num3 = 0;
		foreach (MeshData meshData in meshGroup.Meshes)
		{
			num3 += meshData.Indices.Count / 3;
		}
		if (_mapTrianglesLoaded + num3 > MapTriangleCap)
		{
			_mapGroupsSkipped++;
			_skippedMapGroups.Add(meshGroup);
			if (_mapGroupsSkipped == 1)
			{
				Log.Warn($"Map triangle cap ({MapTriangleCap:N0}, VRAM {VramInfo.DedicatedBytes / (1024 * 1024)} MB) reached at group '{meshGroup.Name}'. Skipped groups are kept: use 'Load the rest' in the scene view warning bar, or raise the cap in Edit > Preferences.");
			}
			if (_mapGroupsSkipped == 1 || _pendingMapGroups.Count == 0)
			{
				SkippedMapGroupsChanged?.Invoke();
			}
			return;
		}
		// Instances of the same prop share one MeshData list: upload it once and instance the GPU mesh (was: one upload per instance).
		// parts follow the scene draw mode (ViewportHost.DrawMode.cs): grey / wireframe chunks, or per-material textured chunks
		bool cached = _mapMeshCache.TryGetValue(meshGroup.Meshes, out List<MapPart>? list);
		bool newlyBuilt = false;
		if (!cached || list == null)
		{
			list = BuildParts(meshGroup.Meshes, meshGroup.Name);
			_mapMeshCache[meshGroup.Meshes] = list;
			newlyBuilt = true;
		}
		// grass / weed / plant cards (loaded again, PackageReader.DrawnSubmeshes) have no parts in Shaded / Wireframe: still registered so the
		// Textured mode draws them, but never part of the ground surface (spawner snapping / placement would land on grass tops)
		bool vegCard = IsVegetationCard(meshGroup.Name);
		if (list.Count == 0 && !vegCard)
		{
			return;
		}
		_mapTrianglesLoaded += num3;
		Matrix4x4 worldMatrix = meshGroup.Transform;
		List<ModelInstance> groupInstances = new List<ModelInstance>();
		foreach (MapPart item in list)
		{
			if (newlyBuilt)
			{
				_mapMeshes.Add(item.Mesh);
			}
			ModelInstance modelInstance = CreateMapInstance(item, meshGroup.Name, worldMatrix);
			_scene.Add(modelInstance);
			_mapInstances.Add(modelInstance);
			groupInstances.Add(modelInstance);
			_mapWorldPositions.Add(worldMatrix.Translation);
		}
		RegisterMapItem(meshGroup, num3, groupInstances);
		foreach (MeshData mesh2 in vegCard ? new List<MeshData>() : meshGroup.Meshes)
		{
			int count = mesh2.Vertices.Count;
			for (int i = 0; i + 2 < mesh2.Indices.Count; i += 3)
			{
				int num = mesh2.Indices[i];
				int num2 = mesh2.Indices[i + 1];
				int num4 = mesh2.Indices[i + 2];
				if ((uint)num < count && (uint)num2 < count && (uint)num4 < count && MeshBuilding.IsValidVertex(mesh2.Vertices[num]) && MeshBuilding.IsValidVertex(mesh2.Vertices[num2]) && MeshBuilding.IsValidVertex(mesh2.Vertices[num4]))
				{
					_groundTriangles.Add((Vector3.Transform(mesh2.Vertices[num], worldMatrix), Vector3.Transform(mesh2.Vertices[num2], worldMatrix), Vector3.Transform(mesh2.Vertices[num4], worldMatrix)));
					_surfaceDirty = true;
				}
			}
		}
	}

	public int DropSelectedToGround()
	{
		List<Spawner> list = _document.Selection.ToList();
		if (list.Count == 0)
		{
			return 0;
		}
		if (HasSurfaceData)
		{
			return SnapToSurface(list).Moved;   // map kit: collision first, per-kind rules (ViewportHost.Unity.cs)
		}
		List<(Spawner, Vector3, Vector3, Vector3, Quaternion?)> list2 = new List<(Spawner, Vector3, Vector3, Vector3, Quaternion?)>();
		foreach (Spawner item in list)
		{
			float? num = FindGroundBelow(item.Position);
			if (num.HasValue)
			{
				float valueOrDefault = num.GetValueOrDefault();
				if (!(MathF.Abs(valueOrDefault - item.Position.Y) < 0.0001f))
				{
					list2.Add((item, item.Position, item.RotationEuler, item.Scale, item.SourceRotationQuaternion));
					item.Position = new Vector3(item.Position.X, valueOrDefault, item.Position.Z);
					_document.NotifyChanged(item);
				}
			}
		}
		if (list2.Count > 0)
		{
			_document.RecordTransformEdits(list2);
		}
		return list2.Count;
	}

	private float? FindGroundBelow(Vector3 position)
	{
		if (_groundTriangles.Count == 0)
		{
			return 0f;
		}
		float num = position.Y + 0.25f;
		float? num2 = null;
		foreach (var groundTriangle in _groundTriangles)
		{
			Vector3 item = groundTriangle.A;
			Vector3 item2 = groundTriangle.B;
			Vector3 item3 = groundTriangle.C;
			float num3 = (item2.Z - item3.Z) * (item.X - item3.X) + (item3.X - item2.X) * (item.Z - item3.Z);
			if (MathF.Abs(num3) < 1E-09f)
			{
				continue;
			}
			float num4 = ((item2.Z - item3.Z) * (position.X - item3.X) + (item3.X - item2.X) * (position.Z - item3.Z)) / num3;
			float num5 = ((item3.Z - item.Z) * (position.X - item3.X) + (item.X - item3.X) * (position.Z - item3.Z)) / num3;
			if (!(num4 < 0f) && !(num5 < 0f) && !(num4 + num5 > 1f))
			{
				float num6 = num4 * item.Y + num5 * item2.Y + (1f - num4 - num5) * item3.Y;
				if (!(num6 > num) && (!num2.HasValue || num6 > num2))
				{
					num2 = num6;
				}
			}
		}
		return num2;
	}

	public void ApplyLabelSettings()
	{
		foreach (ScenePrimitive value in _labels.Values)
		{
			value.Dispose();
		}
		_labels.Clear();
		_labelState.Clear();
		if (!_settings.ShowNameLabels)
		{
			return;
		}
		foreach (Spawner key in _markers.Keys)
		{
			CreateLabel(key);
		}
	}

	private readonly Dictionary<Spawner, (string Text, Location Pos)> _labelState = new Dictionary<Spawner, (string, Location)>();

	private int _labelFailures;

	private bool _labelsBroken;

	/// <summary>
	/// TinyFFR's font loader keeps a text-mesh cache with capacity 1 (int.Min(config, 1)) and hands out pooled buffers that can be
	/// recycled underneath a cached entry; for some strings CreateString then fails ("Index 'B' in triangle #0 is ..."). A label must
	/// never take the editor down: failures are caught, counted and after 3 the labels are switched off for the session.
	/// </summary>
	private void CreateLabel(Spawner spawner)
	{
		// Unity build: name labels are drawn by the WPF scene overlay (SceneOverlayWindow). TinyFFR text builds its font atlas on
		// the UI thread on first use (the "add: label" / position-marker hang) - never call AddPrimitiveString.
		if (_labelsBroken || UseOverlayLabels)
		{
			return;
		}
		try
		{
			Location pos = LabelPosition(spawner);
			_labels[spawner] = _scene.MirrorText(pos, spawner.SpawnerName.AsSpan(), in LabelPaintbrush, _settings.LabelSize, constantScreenSize: true);
			_labelState[spawner] = (spawner.SpawnerName, pos);
		}
		catch (Exception ex)
		{
			LabelFailed("create", spawner, ex);
		}
	}

	private void UpdateLabel(Spawner spawner, ScenePrimitive label)
	{
		if (_labelsBroken)
		{
			return;
		}
		Location pos = LabelPosition(spawner);
		if (_labelState.TryGetValue(spawner, out var state) && state.Text == spawner.SpawnerName && state.Pos == pos)
		{
			return;
		}
		try
		{
			label.SetGeometryString(pos, spawner.SpawnerName.AsSpan(), _settings.LabelSize);
			_labelState[spawner] = (spawner.SpawnerName, pos);
		}
		catch (Exception ex)
		{
			LabelFailed("update", spawner, ex);
		}
	}

	private void LabelFailed(string what, Spawner spawner, Exception ex)
	{
		_labelFailures++;
		Log.Warn($"Name label {what} failed for '{spawner.SpawnerName}': {ex.GetType().Name}: {ex.Message}");
		if (_labelFailures >= 3 && !_labelsBroken)
		{
			_labelsBroken = true;
			Log.Error("Name labels switched off for this session after repeated failures (TinyFFR text mesh bug).");
		}
	}

	private static Location LabelPosition(Spawner spawner)
	{
		return new Location(spawner.Position.X, spawner.Position.Y + 0.55f, spawner.Position.Z);
	}

	public void AttachNavMeshes(NavMeshDocument navDoc)
	{
		_navDoc = navDoc;
		navDoc.MeshesReset += RebuildNavOverlays;
		navDoc.MeshVisibilityChanged += delegate(NavMeshInfo mesh)
		{
			ApplyNavVisibility(mesh);
			UpdateNavDetail();
		};
		navDoc.SelectionChanged += OnNavSelectionChanged;
		navDoc.PolyDataChanged += OnNavPolyDataChanged;
		navDoc.StructureChanged += delegate(NavMeshInfo mesh)
		{
			RefreshNavOverlayGeometry(mesh);
			UpdateNavDetail(force: true);
			UpdateNavHighlight();
		};
	}

	public static ColorVect NavColor(int index)
	{
		return HsvToColor((float)index * 0.618034f % 1f, 0.6f, 0.62f);
	}

	private static ColorVect HsvToColor(float h, float s, float v)
	{
		int num = (int)(h * 6f) % 6;
		float num2 = h * 6f - MathF.Floor(h * 6f);
		float num3 = v * (1f - s);
		float num4 = v * (1f - num2 * s);
		float num5 = v * (1f - (1f - num2) * s);
		var (red, green, blue) = num switch
		{
			0 => (v, num5, num3), 
			1 => (num4, v, num3), 
			2 => (num3, v, num5), 
			3 => (num3, num4, v), 
			4 => (num5, num3, v), 
			_ => (v, num3, num4), 
		};
		return new ColorVect(red, green, blue);
	}

	public void RebuildNavOverlays()
	{
		ClearNavOverlays();
		if (_navDoc != null)
		{
			for (int i = 0; i < _navDoc.Meshes.Count; i++)
			{
				NavMeshInfo navMeshInfo = _navDoc.Meshes[i];
				_navOverlays[navMeshInfo] = new NavOverlay
				{
					Color = NavColor(i)
				};
				RefreshNavOverlayGeometry(navMeshInfo);
			}
		}
	}

	private void ClearNavOverlays()
	{
		SetNavHelperActive(active: false);
		SyncNavVertexHandles(Array.Empty<Vector3>());
		foreach (ScenePrimitive item in _navPolyHighlight)
		{
			item.Dispose();
		}
		_navPolyHighlight.Clear();
		foreach (ScenePrimitive navDetailPrimitive in _navDetailPrimitives)
		{
			navDetailPrimitive.Dispose();
		}
		_navDetailPrimitives.Clear();
		foreach (ScenePrimitive navPostsPrimitive in _navPostsPrimitives)
		{
			navPostsPrimitive.Dispose();
		}
		_navPostsPrimitives.Clear();
		foreach (NavOverlay value in _navOverlays.Values)
		{
			ModelInstance? instance = value.Instance;
			if (instance.HasValue)
			{
				ModelInstance valueOrDefault = instance.GetValueOrDefault();
				if (value.InScene)
				{
					_gizmo.RemoveSelectable(valueOrDefault);
					_scene.Remove(valueOrDefault);
				}
				valueOrDefault.Dispose();
			}
			value.Mesh?.Dispose();
		}
		_navOverlays.Clear();
		_instanceToNavMesh.Clear();
		_navDetailMesh = null;
	}

	private void RefreshNavOverlayGeometry(NavMeshInfo nav)
	{
		if (!_navOverlays.TryGetValue(nav, out NavOverlay value))
		{
			return;
		}
		MeshData meshData = new MeshData
		{
			Name = nav.Name
		};
		foreach (NavPoly poly in nav.Polys)
		{
			int count = meshData.Vertices.Count;
			int num = Math.Clamp((int)poly.VertexCount, 3, 4);
			for (int i = 0; i < num; i++)
			{
				meshData.Vertices.Add(poly.Verts[i]);
			}
			for (int j = 1; j + 1 < num; j++)
			{
				meshData.Indices.Add(count);
				meshData.Indices.Add(count + j);
				meshData.Indices.Add(count + j + 1);
				meshData.Indices.Add(count);
				meshData.Indices.Add(count + j + 1);
				meshData.Indices.Add(count + j);
			}
		}
		Mesh? mesh = ((meshData.Vertices.Count > 0) ? MeshBuilding.BuildMergedMesh(_factory, new MeshData[] { meshData }, "nav " + nav.Name) : ((Mesh?)null));
		Mesh? mesh2 = value.Mesh;
		ModelInstance? instance;
		if (!mesh.HasValue)
		{
			instance = value.Instance;
			if (instance.HasValue)
			{
				ModelInstance valueOrDefault = instance.GetValueOrDefault();
				if (value.InScene)
				{
					_gizmo.RemoveSelectable(valueOrDefault);
					_scene.Remove(valueOrDefault);
				}
				_instanceToNavMesh.Remove(valueOrDefault);
				valueOrDefault.Dispose();
				value.Instance = null;
				value.InScene = false;
			}
			value.Mesh = null;
			mesh2?.Dispose();
			return;
		}
		instance = value.Instance;
		ModelInstance modelInstance;
		if (instance.HasValue)
		{
			modelInstance = instance.GetValueOrDefault();
			modelInstance.SetMesh(mesh.Value);
		}
		else
		{
			IObjectBuilder objectBuilder = _factory.ObjectBuilder;
			Mesh value2 = mesh.Value;
			ReadOnlySpan<char> name = ("nav " + nav.Name).AsSpan();
			modelInstance = objectBuilder.CreateModelInstance(value2, null, null, null, null, name);
			modelInstance.Shade(DefaultMaterialShadingStyle.Plain3D);
			modelInstance.Paint(value.Color);
			value.Instance = modelInstance;
			_instanceToNavMesh[modelInstance] = nav;
		}
		modelInstance.SetTransform(new Transform(new Vect(nav.WorldPosition.X, nav.WorldPosition.Y + 0.04f, nav.WorldPosition.Z), Rotation.None, new Vect(1f, 1f, 1f)));
		value.Mesh = mesh;
		mesh2?.Dispose();
		ApplyNavVisibility(nav);
	}

	private bool NavMeshVisible(NavMeshInfo nav)
	{
		if (_settings.ShowNavMeshes)
		{
			return nav.VisibleInViewport;
		}
		return false;
	}

	public void ApplyNavVisibility(NavMeshInfo nav)
	{
		bool flag = NavMeshVisible(nav);
		if (!flag && _navDoc?.SelectedMesh == nav)
		{
			_navDoc.Select(null);
		}
		if (!_navOverlays.TryGetValue(nav, out NavOverlay value))
		{
			return;
		}
		ModelInstance? instance = value.Instance;
		if (!instance.HasValue)
		{
			return;
		}
		ModelInstance valueOrDefault = instance.GetValueOrDefault();
		if (flag != value.InScene)
		{
			if (flag)
			{
				_scene.Add(valueOrDefault);
				_gizmo.AddSelectable(valueOrDefault);
			}
			else
			{
				_gizmo.RemoveSelectable(valueOrDefault);
				_scene.Remove(valueOrDefault);
			}
			value.InScene = flag;
		}
	}

	public void ApplyNavMasterVisibility()
	{
		foreach (NavMeshInfo item in _navOverlays.Keys.ToList())
		{
			ApplyNavVisibility(item);
		}
	}

	private void OnNavPolyDataChanged(NavMeshInfo mesh)
	{
		if (!_navHelperDragging)
		{
			RefreshNavOverlayGeometry(mesh);
		}
		UpdateNavHighlight();
	}

	private void UpdateNavDetail(bool force = false)
	{
		NavMeshInfo navMeshInfo = _navDoc?.SelectedMesh;
		NavMeshInfo navMeshInfo2 = ((navMeshInfo != null && NavMeshVisible(navMeshInfo)) ? navMeshInfo : null);
		if (!force && navMeshInfo2 == _navDetailMesh)
		{
			return;
		}
		_navDetailMesh = navMeshInfo2;
		foreach (ScenePrimitive navDetailPrimitive in _navDetailPrimitives)
		{
			navDetailPrimitive.Dispose();
		}
		_navDetailPrimitives.Clear();
		if (navMeshInfo2 == null)
		{
			return;
		}
		Vector3 vector = new Vector3(navMeshInfo2.WorldPosition.X, navMeshInfo2.WorldPosition.Y, navMeshInfo2.WorldPosition.Z);
		Vector3 vector2 = new Vector3(0f, 0.099999994f, 0f);
		foreach (NavEdge edge in navMeshInfo2.Edges)
		{
			Vector3 vector3 = vector + edge.A + vector2;
			Vector3 vector4 = vector + edge.B + vector2;
			_navDetailPrimitives.Add(_scene.MirrorLine(new BoundedRay(new Location(vector3.X, vector3.Y, vector3.Z), new Location(vector4.X, vector4.Y, vector4.Z)), in NavEdgePaintbrush, 0.0035f, includeEndpoints: false, constantScreenSize: true));
		}
		foreach (NavLink link in navMeshInfo2.Links)
		{
			int[] array = new int[2] { link.PolyA, link.PolyB };
			foreach (int num in array)
			{
				if (num < navMeshInfo2.Polys.Count)
				{
					NavPoly navPoly = navMeshInfo2.Polys[num];
					int num2 = Math.Clamp((int)navPoly.VertexCount, 3, 4);
					for (int j = 0; j < num2; j++)
					{
						Vector3 vector5 = vector + navPoly.Verts[j] + vector2;
						Vector3 vector6 = vector + navPoly.Verts[(j + 1) % num2] + vector2;
						_navDetailPrimitives.Add(_scene.MirrorLine(new BoundedRay(new Location(vector5.X, vector5.Y, vector5.Z), new Location(vector6.X, vector6.Y, vector6.Z)), in NavPortalPaintbrush, 0.005f, includeEndpoints: true, constantScreenSize: true));
					}
				}
			}
		}
	}

	private void OnNavSelectionChanged()
	{
		UpdateNavDetail();
		UpdateNavHighlight();
		NavMeshDocument? navDoc = _navDoc;
		if (navDoc != null && navDoc.ConsumeFrameRequest())
		{
			NavMeshInfo selectedMesh = _navDoc.SelectedMesh;
			if (selectedMesh != null)
			{
				Vector3 vector = new Vector3(selectedMesh.WorldPosition.X, selectedMesh.WorldPosition.Y, selectedMesh.WorldPosition.Z);
				NavEdge selectedEdge = _navDoc.SelectedEdge;
				if (selectedEdge != null)
				{
					Vector3 vector2 = vector + (selectedEdge.A + selectedEdge.B) * 0.5f;
					CameraController.Frame(new Location(vector2.X, vector2.Y, vector2.Z), MathF.Max(selectedEdge.XzLength * 2f, 4f));
				}
				else
				{
					NavLink selectedLink = _navDoc.SelectedLink;
					if (selectedLink != null && selectedLink.PolyA < selectedMesh.Polys.Count)
					{
						Vector3 vector3 = vector + PolyCentroid(selectedMesh.Polys[selectedLink.PolyA]);
						CameraController.Frame(new Location(vector3.X, vector3.Y, vector3.Z), 5f);
					}
				}
			}
		}
		if (_syncingSelection)
		{
			return;
		}
		_syncingSelection = true;
		try
		{
			SyncGizmoToPrimary();
		}
		finally
		{
			_syncingSelection = false;
		}
	}

	private void UpdateNavHighlight()
	{
		NavMeshInfo navMeshInfo = _navDoc?.SelectedMesh;
		NavPoly navPoly = _navDoc?.SelectedPoly;
		NavEdge navEdge = _navDoc?.SelectedEdge;
		NavLink link = _navDoc?.SelectedLink;
		if (navMeshInfo == null || (navPoly == null && navEdge == null && link == null) || !NavMeshVisible(navMeshInfo))
		{
			foreach (ScenePrimitive item in _navPolyHighlight)
			{
				item.Dispose();
			}
			_navPolyHighlight.Clear();
			foreach (ScenePrimitive navPostsPrimitive in _navPostsPrimitives)
			{
				navPostsPrimitive.Dispose();
			}
			_navPostsPrimitives.Clear();
			SetNavHelperActive(active: false);
			SyncNavVertexHandles(Array.Empty<Vector3>());
			return;
		}
		Vector3 vector = new Vector3(navMeshInfo.WorldPosition.X, navMeshInfo.WorldPosition.Y, navMeshInfo.WorldPosition.Z);
		Vector3 lift = new Vector3(0f, 0.08f, 0f);
		List<(Vector3 A, Vector3 B)> segments = new List<(Vector3, Vector3)>();
		Vector3 zero;
		if (navPoly != null)
		{
			int num = Math.Clamp((int)navPoly.VertexCount, 3, 4);
			zero = Vector3.Zero;
			for (int i = 0; i < num; i++)
			{
				segments.Add((vector + navPoly.Verts[i] + lift, vector + navPoly.Verts[(i + 1) % num] + lift));
				zero += navPoly.Verts[i];
			}
			zero = vector + zero / num + lift;
		}
		else if (navEdge != null)
		{
			Vector3 vector2 = lift + new Vector3(0f, 0.06f, 0f);
			segments.Add((vector + navEdge.A + vector2, vector + navEdge.B + vector2));
			zero = vector + (navEdge.A + navEdge.B) * 0.5f + vector2;
		}
		else
		{
			AddPolyOutline(navMeshInfo, link.PolyA, vector);
			AddPolyOutline(navMeshInfo, link.PolyB, vector);
			NavMeshInfo navMeshInfo2 = _navDoc.FindLinkPartner(navMeshInfo, link.Sid);
			if (navMeshInfo2 != null && NavMeshVisible(navMeshInfo2))
			{
				Vector3 ownerOrigin = new Vector3(navMeshInfo2.WorldPosition.X, navMeshInfo2.WorldPosition.Y, navMeshInfo2.WorldPosition.Z);
				foreach (NavLink item2 in navMeshInfo2.Links.Where((NavLink l) => l.Sid == link.Sid))
				{
					AddPolyOutline(navMeshInfo2, item2.PolyA, ownerOrigin);
					AddPolyOutline(navMeshInfo2, item2.PolyB, ownerOrigin);
				}
			}
			zero = ((link.PolyA < navMeshInfo.Polys.Count) ? (vector + PolyCentroid(navMeshInfo.Polys[link.PolyA]) + lift) : vector);
		}
		if (_navPolyHighlight.Count != segments.Count)
		{
			foreach (ScenePrimitive item3 in _navPolyHighlight)
			{
				item3.Dispose();
			}
			_navPolyHighlight.Clear();
			for (int num2 = 0; num2 < segments.Count; num2++)
			{
				_navPolyHighlight.Add(_scene.MirrorLine(new BoundedRay(Location.Origin, Location.Origin), in NavHighlightPaintbrush, 0.006f, includeEndpoints: true, constantScreenSize: true));
			}
		}
		for (int num3 = 0; num3 < segments.Count; num3++)
		{
			var (vector3, vector4) = segments[num3];
			_navPolyHighlight[num3].SetGeometryShape(new BoundedRay(new Location(vector3.X, vector3.Y, vector3.Z), new Location(vector4.X, vector4.Y, vector4.Z)), 0.006f);
		}
		if (navPoly != null || navEdge != null)
		{
			SetNavHelperActive(active: true);
			if (!_navHelperDragging)
			{
				ModelInstance? navHelper = _navHelper;
				if (navHelper.HasValue)
				{
					ModelInstance valueOrDefault = navHelper.GetValueOrDefault();
					Vect scaling = ((navPoly != null) ? new Vect(0.3f, 0.06f, 0.3f) : new Vect(0.18f, 0.18f, 0.18f));
					valueOrDefault.SetTransform(new Transform(new Vect(zero.X, zero.Y, zero.Z), Rotation.None, scaling));
				}
			}
			List<Vector3> list = new List<Vector3>();
			if (navPoly != null)
			{
				int num4 = Math.Clamp((int)navPoly.VertexCount, 3, 4);
				for (int num5 = 0; num5 < num4; num5++)
				{
					list.Add(vector + navPoly.Verts[num5] + lift);
				}
			}
			else
			{
				Vector3 vector5 = lift + new Vector3(0f, 0.06f, 0f);
				list.Add(vector + navEdge.A + vector5);
				list.Add(vector + navEdge.B + vector5);
			}
			SyncNavVertexHandles(list);
		}
		else
		{
			SetNavHelperActive(active: false);
			SyncNavVertexHandles(Array.Empty<Vector3>());
		}
		UpdateNavPostsLines(navMeshInfo, navPoly, vector, lift, zero);
		void AddPolyOutline(NavMeshInfo owner, int polyIndex, Vector3 vector6)
		{
			if (polyIndex >= 0 && polyIndex < owner.Polys.Count)
			{
				NavPoly navPoly2 = owner.Polys[polyIndex];
				int num6 = Math.Clamp((int)navPoly2.VertexCount, 3, 4);
				for (int j = 0; j < num6; j++)
				{
					segments.Add((vector6 + navPoly2.Verts[j] + lift, vector6 + navPoly2.Verts[(j + 1) % num6] + lift));
				}
			}
		}
	}

	private static Vector3 PolyCentroid(NavPoly poly)
	{
		int num = Math.Clamp((int)poly.VertexCount, 3, 4);
		Vector3 zero = Vector3.Zero;
		for (int i = 0; i < num; i++)
		{
			zero += poly.Verts[i];
		}
		return zero / num;
	}

	private void UpdateNavPostsLines(NavMeshInfo nav, NavPoly? poly, Vector3 origin, Vector3 lift, Vector3 centroid)
	{
		if (_navHelperDragging)
		{
			return;
		}
		foreach (ScenePrimitive navPostsPrimitive in _navPostsPrimitives)
		{
			navPostsPrimitive.Dispose();
		}
		_navPostsPrimitives.Clear();
		if (poly == null || _navDoc == null)
		{
			return;
		}
		int selectedPolyIndex = _navDoc.SelectedPolyIndex;
		if (selectedPolyIndex < 0 || selectedPolyIndex >= nav.PostsRows.Count)
		{
			return;
		}
		foreach (int item in nav.PostsRows[selectedPolyIndex])
		{
			if (item >= 0 && item < nav.Polys.Count)
			{
				NavPoly navPoly = nav.Polys[item];
				Vector3 zero = Vector3.Zero;
				int num = Math.Clamp((int)navPoly.VertexCount, 3, 4);
				for (int i = 0; i < num; i++)
				{
					zero += navPoly.Verts[i];
				}
				zero = origin + zero / num + lift;
				_navPostsPrimitives.Add(_scene.MirrorLine(new BoundedRay(new Location(centroid.X, centroid.Y, centroid.Z), new Location(zero.X, zero.Y, zero.Z)), in NavPostsPaintbrush, 0.002f, includeEndpoints: false, constantScreenSize: true));
			}
		}
	}

	private void SyncNavVertexHandles(IReadOnlyList<Vector3> positions)
	{
		while (_navVertexHandles.Count < positions.Count)
		{
			IObjectBuilder objectBuilder = _factory.ObjectBuilder;
			Mesh unitCubeMesh = _unitCubeMesh;
			ReadOnlySpan<char> name = "Nav Vertex Handle".AsSpan();
			ModelInstance modelInstance = objectBuilder.CreateModelInstance(unitCubeMesh, null, null, null, null, name);
			modelInstance.Shade(DefaultMaterialShadingStyle.Plain3D);
			modelInstance.Paint(ColorVect.FromRgb24(15921910));
			_scene.Add(modelInstance);
			_gizmo.AddSelectable(modelInstance);
			_navVertexHandleIndex[modelInstance] = _navVertexHandles.Count;
			_navVertexHandles.Add(modelInstance);
		}
		while (_navVertexHandles.Count > positions.Count)
		{
			List<ModelInstance> navVertexHandles = _navVertexHandles;
			ModelInstance modelInstance2 = navVertexHandles[navVertexHandles.Count - 1];
			_navVertexHandles.RemoveAt(_navVertexHandles.Count - 1);
			_navVertexHandleIndex.Remove(modelInstance2);
			if (_gizmo.SelectedInstance == modelInstance2)
			{
				_gizmo.ClearSelection();
			}
			_gizmo.RemoveSelectable(modelInstance2);
			_scene.Remove(modelInstance2);
			modelInstance2.Dispose();
		}
		if (!_navHelperDragging)
		{
			for (int i = 0; i < positions.Count; i++)
			{
				Vector3 vector = positions[i];
				_navVertexHandles[i].SetTransform(new Transform(new Vect(vector.X, vector.Y, vector.Z), Rotation.None, new Vect(0.12f, 0.12f, 0.12f)));
			}
		}
	}

	private void SetNavHelperActive(bool active)
	{
		if (active)
		{
			if (!_navHelper.HasValue)
			{
				IObjectBuilder objectBuilder = _factory.ObjectBuilder;
				Mesh unitCubeMesh = _unitCubeMesh;
				ReadOnlySpan<char> name = "Nav Poly Handle".AsSpan();
				ModelInstance modelInstance = objectBuilder.CreateModelInstance(unitCubeMesh, null, null, null, null, name);
				modelInstance.Shade(DefaultMaterialShadingStyle.Plain3D);
				modelInstance.Paint(ColorVect.FromRgb24(16757304));
				_scene.Add(modelInstance);
				_gizmo.AddSelectable(modelInstance);
				_navHelper = modelInstance;
			}
			return;
		}
		ModelInstance? navHelper = _navHelper;
		if (navHelper.HasValue)
		{
			ModelInstance valueOrDefault = navHelper.GetValueOrDefault();
			if (_gizmo.SelectedInstance == valueOrDefault)
			{
				_gizmo.ClearSelection();
			}
			_gizmo.RemoveSelectable(valueOrDefault);
			_scene.Remove(valueOrDefault);
			valueOrDefault.Dispose();
			_navHelper = null;
		}
	}

	private int PickNavPoly(NavMeshInfo nav, out float hitDistance)
	{
		Ray ray = _sceneRenderer.CastRayFromRenderSurface(_lastMousePosition);
		Vector3 origin = new Vector3(ray.StartPoint.X, ray.StartPoint.Y, ray.StartPoint.Z) - new Vector3(nav.WorldPosition.X, nav.WorldPosition.Y + 0.04f, nav.WorldPosition.Z);
		Vector3 direction = new Vector3(ray.Direction.X, ray.Direction.Y, ray.Direction.Z);
		float num = float.MaxValue;
		int result = -1;
		for (int i = 0; i < nav.Polys.Count; i++)
		{
			NavPoly navPoly = nav.Polys[i];
			int num2 = Math.Clamp((int)navPoly.VertexCount, 3, 4);
			for (int j = 1; j + 1 < num2; j++)
			{
				float? num3 = RayTriangle(origin, direction, navPoly.Verts[0], navPoly.Verts[j], navPoly.Verts[j + 1]);
				if (num3.HasValue)
				{
					float valueOrDefault = num3.GetValueOrDefault();
					if (valueOrDefault < num)
					{
						num = valueOrDefault;
						result = i;
					}
				}
			}
		}
		hitDistance = num;
		return result;
	}

	private int PickNavEdge(NavMeshInfo nav)
	{
		Ray ray = _sceneRenderer.CastRayFromRenderSurface(_lastMousePosition);
		Vector3 origin = new Vector3(ray.StartPoint.X, ray.StartPoint.Y, ray.StartPoint.Z);
		Vector3 direction = new Vector3(ray.Direction.X, ray.Direction.Y, ray.Direction.Z);
		Vector3 vector = new Vector3(nav.WorldPosition.X, nav.WorldPosition.Y, nav.WorldPosition.Z);
		Vector3 vector2 = new Vector3(0f, 0.099999994f, 0f);
		int result = -1;
		float num = float.MaxValue;
		for (int i = 0; i < nav.Edges.Count; i++)
		{
			Vector3 a = vector + nav.Edges[i].A + vector2;
			Vector3 b = vector + nav.Edges[i].B + vector2;
			float rayT;
			float num2 = RaySegmentDistance(origin, direction, a, b, out rayT);
			float num3 = MathF.Max(0.15f, rayT * 0.012f);
			if (num2 <= num3 && rayT < num)
			{
				num = rayT;
				result = i;
			}
		}
		return result;
	}

	private static float RaySegmentDistance(Vector3 origin, Vector3 direction, Vector3 a, Vector3 b, out float rayT)
	{
		Vector3 vector = b - a;
		Vector3 vector2 = origin - a;
		float num = Vector3.Dot(direction, direction);
		float num2 = Vector3.Dot(direction, vector);
		float num3 = Vector3.Dot(vector, vector);
		float num4 = Vector3.Dot(direction, vector2);
		float num5 = Vector3.Dot(vector, vector2);
		float num6 = num * num3 - num2 * num2;
		float num7 = ((!(num6 > 1E-09f)) ? 0f : Math.Clamp((num2 * num4 - num * num5) / num6, 0f, 1f));
		rayT = ((num3 > 0f) ? MathF.Max((num7 * num2 - num4) / MathF.Max(num, 1E-09f), 0f) : MathF.Max((0f - num4) / MathF.Max(num, 1E-09f), 0f));
		Vector3 vector3 = origin + direction * rayT;
		Vector3 vector4 = a + vector * num7;
		return (vector3 - vector4).Length();
	}

	private Spawner? PickSpawnerAlongRay(float maxDistance)
	{
		Ray ray = _sceneRenderer.CastRayFromRenderSurface(_lastMousePosition);
		Vector3 vector = new Vector3(ray.StartPoint.X, ray.StartPoint.Y, ray.StartPoint.Z);
		Vector3 vector2 = new Vector3(ray.Direction.X, ray.Direction.Y, ray.Direction.Z);
		Spawner result = null;
		float num = maxDistance;
		foreach (KeyValuePair<Spawner, MarkerEntry> marker in _markers)
		{
			marker.Deconstruct(out var key, out var value);
			Spawner spawner = key;
			MarkerEntry markerEntry = value;
			if (_filterSpawners != null && !_filterSpawners.Contains(spawner))
			{
				continue;
			}
			Vector3 vector3 = spawner.Scale * markerEntry.BaseScale;
			float num2 = Math.Clamp(MathF.Max(MathF.Max(MathF.Abs(vector3.X), MathF.Abs(vector3.Y)), MathF.Abs(vector3.Z)) * 0.35f, 0.25f, 2f);
			Vector3 vector4 = spawner.Position - vector;
			float num3 = Vector3.Dot(vector4, vector2);
			if (!(num3 < 0f) && !(num3 >= num) && !((vector4 - vector2 * num3).LengthSquared() > num2 * num2))
			{
				num = num3;
				result = spawner;
			}
		}
		return result;
	}

	private static float? RayTriangle(Vector3 origin, Vector3 direction, Vector3 a, Vector3 b, Vector3 c)
	{
		Vector3 vector = b - a;
		Vector3 vector2 = c - a;
		Vector3 vector3 = Vector3.Cross(direction, vector2);
		float num = Vector3.Dot(vector, vector3);
		if (MathF.Abs(num) < 1E-07f)
		{
			return null;
		}
		float num2 = 1f / num;
		Vector3 vector4 = origin - a;
		float num3 = num2 * Vector3.Dot(vector4, vector3);
		if (num3 < 0f || num3 > 1f)
		{
			return null;
		}
		Vector3 vector5 = Vector3.Cross(vector4, vector);
		float num4 = num2 * Vector3.Dot(direction, vector5);
		if (num4 < 0f || num3 + num4 > 1f)
		{
			return null;
		}
		float num5 = num2 * Vector3.Dot(vector2, vector5);
		if (!(num5 > 1E-07f))
		{
			return null;
		}
		return num5;
	}

	private void OnSpawnerAdded(Spawner spawner)
	{
		try
		{
			OnSpawnerAddedCore(spawner);
		}
		catch (Exception ex)
		{
			Log.Error($"3D add failed for '{spawner.SpawnerName}' ({spawner.ArtGroup}): {ex}");
		}
	}

	private void OnSpawnerAddedCore(Spawner spawner)
	{
		Log.Phase($"add: spawner '{spawner.SpawnerName}' ({spawner.ProcessType}) - resolve marker mesh");
		(Mesh Mesh, Vector3 BaseScale, bool UsesArtGroup) tuple = ResolveMarkerMesh(spawner);
		Mesh item = tuple.Mesh;
		Vector3 item2 = tuple.BaseScale;
		bool item3 = tuple.UsesArtGroup;
		IObjectBuilder objectBuilder = _factory.ObjectBuilder;
		ReadOnlySpan<char> name = spawner.SpawnerName.AsSpan();
		Log.Phase("add: create model instance");
		ModelInstance modelInstance = objectBuilder.CreateModelInstance(item, null, null, null, null, name);
		Log.Phase("add: material setup");
		modelInstance.Shade(DefaultMaterialShadingStyle.Plain3D);
		PaintMarker(spawner, modelInstance, FilterColor(spawner, ProcessTypeColors.For(spawner.ProcessType)));
		Log.Phase("add: scene.Add");
		_scene.Add(modelInstance);
		MarkerEntry markerEntry = new MarkerEntry(modelInstance, item2, item3);
		_markers[spawner] = markerEntry;
		_instanceToSpawner[modelInstance] = spawner;
		Log.Phase("add: gizmo.AddSelectable");
		_gizmo.AddSelectable(modelInstance);
		Log.Phase("add: transform");
		ApplyMarkerTransform(spawner, markerEntry);
		PaintMarker(spawner, modelInstance, MarkerColor(spawner));   // again: its textured parts need the marker entry
		UpdatePropCollision(spawner);
		if (_settings.ShowNameLabels)
		{
			Log.Phase("add: label");
			CreateLabel(spawner);
		}
		if (_hiddenKinds.Contains(MapKit.Classify(spawner)))
		{
			SetSpawnerHidden(spawner, true);
		}
		Log.Phase("add: spawner done");
	}

	private void OnSpawnerRemoved(Spawner spawner)
	{
		Log.Phase($"remove: spawner '{spawner.SpawnerName}'");
		_highlighted.Remove(spawner);
		_labelState.Remove(spawner);
		ForgetSpawnerFlags(spawner);
		RemovePropCollision(spawner);
		if (_labels.Remove(spawner, out var value))
		{
			value.Dispose();
		}
		DropSkin(spawner);
		if (_markers.Remove(spawner, out var value2))
		{
			_instanceToSpawner.Remove(value2.Instance);
			_gizmo.RemoveSelectable(value2.Instance);
			_scene.Remove(value2.Instance);
			value2.Instance.Dispose();
			_customMarkers.Remove(spawner);
		}
		if (_stagePosed.Remove(spawner, out Mesh posed))
		{
			DisposeStageMesh(posed);
		}
	}

	private void OnSpawnerChanged(Spawner spawner)
	{
		if (_labels.TryGetValue(spawner, out var value))
		{
			UpdateLabel(spawner, value);
		}
		if (_markers.TryGetValue(spawner, out var value2))
		{
			(Mesh Mesh, Vector3 BaseScale, bool UsesArtGroup) tuple = ResolveMarkerMesh(spawner);
			Mesh item = tuple.Mesh;
			Vector3 item2 = tuple.BaseScale;
			bool item3 = tuple.UsesArtGroup;
			ModelInstance instance = value2.Instance;
			if (_stagePosed.ContainsKey(spawner))
			{
				// CUSTOMIZE stage pose browser: the marker draws its posed body (ViewportHost.Stage.cs), only the transform follows
			}
			else if (item != instance.Mesh || item2 != value2.BaseScale || item3 != value2.UsesArtGroupMesh)
			{
				instance.SetMesh(item);
				value2 = new MarkerEntry(instance, item2, item3);
				_markers[spawner] = value2;
			}
			PaintMarker(spawner, value2.Instance, MarkerColor(spawner));
			if (!_syncingFromGizmo)
			{
				ApplyMarkerTransform(spawner, value2);
			}
			MoveSkin(spawner, value2.Instance);
		}
		UpdatePropCollision(spawner);
	}

	private void ApplyMarkerTransform(Spawner spawner, MarkerEntry entry)
	{
		Quaternion effectiveRotationQuaternion = spawner.EffectiveRotationQuaternion;
		Vector3 vector = spawner.Scale * entry.BaseScale;
		var (restQ, restLift) = entry.UsesArtGroupMesh ? RestOf(spawner) : (Quaternion.Identity, 0f);
		Vector3 safeOff = entry.UsesArtGroupMesh && MapKit.IsLockbox(spawner) ? MapKit.SafeOffset(effectiveRotationQuaternion) : Vector3.Zero;   // the safe mesh's origin is its corner, the marker is the candidate p
		entry.Instance.SetTransform(new Transform(new Vect(spawner.Position.X + safeOff.X, spawner.Position.Y + (entry.UsesArtGroupMesh ? (restLift > 0f ? restLift : MapKit.Lift(spawner)) : 0f), spawner.Position.Z + safeOff.Z), effectiveRotationQuaternion * restQ, new Vect(vector.X, vector.Y, vector.Z)));
		MoveSkin(spawner, entry.Instance);
	}

	private (Mesh Mesh, Vector3 BaseScale, bool UsesArtGroup) ResolveMarkerMesh(Spawner spawner)
	{
		string previewArt = MapKit.PreviewArt(spawner);   // map kit: the art the GAME draws there (NR crate for boxes, satchel bag ...)
		if (!string.IsNullOrEmpty(previewArt))
		{
			Mesh? mesh = ResolveArtGroupMesh(previewArt);
			if (mesh.HasValue)
			{
				return (Mesh: mesh.Value, BaseScale: Vector3.One, UsesArtGroup: true);
			}
		}
		Mesh? mesh2 = ResolvePlaceholderMesh(spawner.ProcessType);
		if (mesh2.HasValue)
		{
			return (Mesh: mesh2.Value, BaseScale: Vector3.One, UsesArtGroup: false);
		}
		switch (spawner.ProcessType)
		{
		case T2RProcessTypes.ParticleMultiSpawner:
		case T2RProcessTypes.ParticleSpawner:
			return (Mesh: _sphereMarkerMesh, BaseScale: Vector3.One, UsesArtGroup: false);
		case T2RProcessTypes.ProcessNavBlocker:
		{
			float? num = ParseFloatProperty(spawner, "size-x");
			float? num2 = ParseFloatProperty(spawner, "size-z");
			if (num.HasValue && num2.HasValue)
			{
				return (Mesh: _unitCubeMesh, BaseScale: new Vector3(MathF.Max(num.Value, 0.01f), 0.05f, MathF.Max(num2.Value, 0.01f)), UsesArtGroup: false);
			}
			return (Mesh: _cubeMarkerMesh, BaseScale: Vector3.One, UsesArtGroup: false);
		}
		default:
			return (Mesh: _cubeMarkerMesh, BaseScale: Vector3.One, UsesArtGroup: false);
		}
	}

	private static float? ParseFloatProperty(Spawner spawner, string propertyName)
	{
		SpawnerProperty spawnerProperty = spawner.FindProperty(propertyName);
		if (spawnerProperty == null)
		{
			return null;
		}
		if (!float.TryParse(spawnerProperty.DataValue, NumberStyles.Float, CultureInfo.InvariantCulture, out var result))
		{
			return null;
		}
		return result;
	}

	private Mesh? ResolvePlaceholderMesh(T2RProcessTypes processType)
	{
		if (_placeholderMeshCache.TryGetValue(processType, out var value))
		{
			return value;
		}
		Mesh? mesh = null;
		string text = Path.Combine(AppPaths.ResourcesDirectory, "process-placeholders", processType.ToString() + ".obj");
		if (File.Exists(text))
		{
			try
			{
				mesh = _factory.AssetLoader.LoadMesh(text.AsSpan(), (processType.ToString() + " placeholder").AsSpan());
				Mirror.KeepObj(mesh.Value, text);
			}
			catch (Exception ex)
			{
				Log.Warn($"Failed to load placeholder mesh for {processType}: {ex.Message}");
			}
		}
		_placeholderMeshCache[processType] = mesh;
		return mesh;
	}

	private Mesh? ResolveArtGroupMesh(string artGroup)
	{
		if (_artGroupMeshCache.TryGetValue(artGroup, out var cached))
		{
			return cached;
		}
		// Unity build: never block the UI thread - extract + parse on a worker, upload when done (placeholder until then)
		QueueArtGroupLoad(artGroup);
		return null;
	}

	private Mesh? ResolveArtGroupMeshCore(string artGroup)
	{
		if (_artGroupMeshCache.TryGetValue(artGroup, out var value))
		{
			return value;
		}
		Mesh? mesh = null;
		bool flag = false;
		try
		{
			List<MeshData> list2 = LoadArtGroupMeshData(artGroup, _settings.GameDirectoryMain);
			if (list2.Count > 0)
			{
				mesh = MeshBuilding.BuildMergedMesh(_factory, list2, artGroup);
			}
		}
		catch (Exception ex)
		{
			bool flag2 = ((ex is IOException || ex is UnauthorizedAccessException) ? true : false);
			flag = flag2;
			Log.Warn("Failed to resolve art group '" + artGroup + "': " + ex.Message);
		}
		if (!flag)
		{
			_artGroupMeshCache[artGroup] = mesh;
		}
		return mesh;
	}

	public void ClearArtGroupMeshCache()
	{
		foreach (string item in (from kv in _artGroupMeshCache
			where !kv.Value.HasValue
			select kv.Key).ToList())
		{
			_artGroupMeshCache.Remove(item);
		}
		foreach (Spawner item2 in _markers.Keys.ToList())
		{
			OnSpawnerChanged(item2);
		}
	}

	private void OnGizmoInstancePicked(ModelInstance? instance)
	{
		if (_syncingSelection)
		{
			return;
		}
		_syncingSelection = true;
		try
		{
			if (_colEditActive || (ProxyModal && _proxyInst.HasValue))       // Collision / geometry edit own clicks: nothing else gets picked, the move handle stays selected
			{
				if (_proxyInst.HasValue)
				{
					_gizmo.Select(_proxyInst.Value);
				}
				return;
			}
			if (instance.HasValue && ((_detachInst.HasValue && instance.Value == _detachInst.Value) || (_proxyInst.HasValue && instance.Value == _proxyInst.Value)))
			{
				_gizmo.Select(instance.Value);
				return;
			}
			if (instance.HasValue)
			{
				ModelInstance? navHelper = _navHelper;
				if (navHelper.HasValue)
				{
					ModelInstance valueOrDefault = navHelper.GetValueOrDefault();
					if (instance.Value == valueOrDefault)
					{
						goto IL_00d3;
					}
				}
				if (!_navVertexHandleIndex.ContainsKey(instance.Value))
				{
					navHelper = _featHelper;
					if (navHelper.HasValue)
					{
						ModelInstance valueOrDefault2 = navHelper.GetValueOrDefault();
						if (instance.Value == valueOrDefault2)
						{
							goto IL_00d3;
						}
					}
					if (!_featHandleIndex.ContainsKey(instance.Value))
					{
						navHelper = _regionHelper;
						if (navHelper.HasValue)
						{
							ModelInstance valueOrDefault3 = navHelper.GetValueOrDefault();
							if (instance.Value == valueOrDefault3)
							{
								goto IL_00d3;
							}
						}
						if (!_regionHandleIndex.ContainsKey(instance.Value))
						{
							goto IL_00ea;
						}
					}
				}
				goto IL_00d3;
			}
			goto IL_00ea;
			IL_00ea:
			Spawner spawner = null;
			if (instance.HasValue && _navDoc != null && _instanceToNavMesh.TryGetValue(instance.Value, out NavMeshInfo value))
			{
				float hitDistance;
				int num = PickNavPoly(value, out hitDistance);
				Spawner spawner2 = PickSpawnerAlongRay((num >= 0) ? hitDistance : float.MaxValue);
				if (spawner2 == null)
				{
					if (value == _navDoc.SelectedMesh)
					{
						int num2 = PickNavEdge(value);
						if (num2 >= 0)
						{
							SelectExclusive(null, value, -1, num2);
							return;
						}
					}
					float bestT;
					int num3 = PickFeatureEdge(out bestT);
					if (num3 >= 0 && (num < 0 || bestT <= hitDistance + 0.3f))
					{
						SelectExclusive(null, null, -1, -1, null, num3);
						return;
					}
					if (num >= 0)
					{
						SelectExclusive(null, value, num);
						return;
					}
				}
				spawner = spawner2;
			}
			if (spawner == null)
			{
				spawner = ((instance.HasValue && _instanceToSpawner.TryGetValue(instance.Value, out Spawner value2)) ? value2 : null);
			}
			if (spawner == null && !_multiSelectHeld)
			{
				float bestT2;
				int num4 = PickFeatureEdge(out bestT2);
				float bestT3;
				TLOUSceneEditor.Core.RegionInfo regionInfo = PickRegion(out bestT3);
				if (num4 >= 0 && (regionInfo == null || bestT2 <= bestT3 + 0.5f))
				{
					SelectExclusive(null, null, -1, -1, null, num4);
					return;
				}
				if (regionInfo != null)
				{
					SelectExclusive(null, null, -1, -1, regionInfo);
					return;
				}
			}
			if (spawner == null && _multiSelectHeld && _document.Selection.Count == 0)
			{
				MapItem? addMap = PickMapItem();       // Ctrl + click on level geometry: add / remove it from the level selection
				if (addMap != null)
				{
					ToggleMapItem(addMap);
					if (ProxyKeep && _proxyInst.HasValue && _mapSel.Count > 0)
					{
						_gizmo.Select(_proxyInst.Value);
					}
					return;
				}
			}
			if (spawner == null && !_multiSelectHeld)
			{
				MapItem? pickedMap = PickMapItem();
				if (pickedMap != null)
				{
					Log.Phase("pick: map item " + pickedMap.Name);
					SelectMapItem(pickedMap);
					if (ProxyKeep && _proxyInst.HasValue && _mapSel.Count > 0)
					{
						_gizmo.Select(_proxyInst.Value);
					}
					return;
				}
			}
			if (!_multiSelectHeld || spawner != null)
			{
				_navDoc?.Select(null);
				_regionDoc?.Select(null);
				_featureDoc?.Select(-1);
			}
			if (_multiSelectHeld && spawner != null)
			{
				_document.ToggleSelect(spawner);
			}
			else if (!_multiSelectHeld)
			{
				if (_selectedMapItem != null)
				{
					SelectMapItem(null);
				}
				_document.Select(spawner);
			}
			SyncGizmoToPrimary();
			return;
			IL_00d3:
			_gizmo.Select(instance.Value);
		}
		finally
		{
			_syncingSelection = false;
		}
	}

	private void OnGizmoSelectionChanged(ModelInstance? instance)
	{
		if (_syncingSelection)
		{
			return;
		}
		_syncingSelection = true;
		try
		{
			SyncGizmoToPrimary();
		}
		finally
		{
			_syncingSelection = false;
		}
	}

	private void OnDocumentSelectionChanged(Spawner? spawner)
	{
		Log.Phase("select: document selection changed (" + (spawner?.SpawnerName ?? "none") + ")");
		if (spawner != null && _selectedMapItem != null)
		{
			SelectMapItem(null);
		}
		UpdateSelectionHighlights();
		if (_syncingSelection)
		{
			return;
		}
		_syncingSelection = true;
		try
		{
			SyncGizmoToPrimary();
		}
		finally
		{
			_syncingSelection = false;
		}
	}

	private void SelectExclusive(Spawner? spawner = null, NavMeshInfo? navMesh = null, int navPoly = -1, int navEdge = -1, TLOUSceneEditor.Core.RegionInfo? region = null, int featureEdge = -1)
	{
		_document.Select(spawner);
		if (navMesh != null)
		{
			_navDoc?.Select(navMesh, navPoly, navEdge);
		}
		else
		{
			_navDoc?.Select(null);
		}
		_regionDoc?.Select(region);
		_featureDoc?.Select(featureEdge);
		SyncGizmoToPrimary();
	}

	private void SyncGizmoToPrimary()
	{
		Log.Phase("select: sync gizmo to primary");
		if (_proxyInst.HasValue && (_colEditActive || ProxyModal || (ProxyKeep && _mapSel.Count > 0)))
		{
			// Collision / geometry edit: the move handle IS the gizmo selection. Without this every selection-changed callback (also the one fired by
			// Select(proxy) itself, or by a click that cleared the document selection) ended in ClearSelection below and the handle had no gizmo.
			_gizmo.Select(_proxyInst.Value);
			return;
		}
		if (UpdateGroupHandle())   // Center: one handle for the whole multi-selection
		{
			return;
		}
		Spawner selected = _document.Selected;
		if (selected != null && _markers.TryGetValue(selected, out var value))
		{
			_gizmo.Select(value.Instance);
			return;
		}
		if (_navDoc?.SelectedPoly != null || _navDoc?.SelectedEdge != null)
		{
			ModelInstance? navHelper = _navHelper;
			if (navHelper.HasValue)
			{
				ModelInstance valueOrDefault = navHelper.GetValueOrDefault();
				_gizmo.Select(valueOrDefault);
				return;
			}
		}
		if (_featureDoc?.SelectedEdge != null)
		{
			ModelInstance? navHelper = _featHelper;
			if (navHelper.HasValue)
			{
				ModelInstance valueOrDefault2 = navHelper.GetValueOrDefault();
				_gizmo.Select(valueOrDefault2);
				return;
			}
		}
		if (_regionDoc?.SelectedRegion != null)
		{
			ModelInstance? navHelper = _regionHelper;
			if (navHelper.HasValue)
			{
				ModelInstance valueOrDefault3 = navHelper.GetValueOrDefault();
				_gizmo.Select(valueOrDefault3);
				return;
			}
		}
		_gizmo.ClearSelection();
	}

	private void UpdateSelectionHighlights()
	{
		IReadOnlyList<Spawner> selection = _document.Selection;
		foreach (Spawner item in _highlighted.ToList())
		{
			if (!selection.Contains(item))
			{
				_highlighted.Remove(item);
				if (_markers.TryGetValue(item, out var value))
				{
					PaintMarker(item, value.Instance, FilterColor(item, ProcessTypeColors.For(item.ProcessType)));
				}
			}
		}
		foreach (Spawner item2 in selection)
		{
			if (_highlighted.Add(item2) && _markers.TryGetValue(item2, out var value2))
			{
				PaintMarker(item2, value2.Instance, ProcessTypeColors.Highlighted(item2.ProcessType));
			}
		}
		UpdateSkinBoxes();
	}

	private ColorVect MarkerColor(Spawner spawner)
	{
		if (_filterSpawners != null && !_filterSpawners.Contains(spawner))
		{
			return FilterGrey;
		}
		if (!_highlighted.Contains(spawner))
		{
			int tint = MapKit.TintRgb(spawner);
			if (tint >= 0)
			{
				return ColorVect.FromRgb24(tint);
			}
			return ProcessTypeColors.For(spawner.ProcessType);
		}
		return ProcessTypeColors.Highlighted(spawner.ProcessType);
	}

	public void RefreshAllMarkerColors()
	{
		foreach (var (spawner2, markerEntry2) in _markers)
		{
			PaintMarker(spawner2, markerEntry2.Instance, MarkerColor(spawner2));
		}
	}

	private void OnGizmoDragStarted(ModelInstance instance)
	{
		if (_proxyInst.HasValue && instance == _proxyInst.Value)
		{
			if (_groupProxy)
			{
				GroupDragStarted();
				return;
			}
			ProxyDragStarted?.Invoke();
			return;
		}
		FeatureDocument featureDoc = _featureDoc;
		int value;
		ModelInstance? featHelper;
		if (featureDoc != null && featureDoc.SelectedEdgeIndex >= 0)
		{
			featHelper = _featHelper;
			if (featHelper.HasValue)
			{
				ModelInstance valueOrDefault = featHelper.GetValueOrDefault();
				if (instance == valueOrDefault)
				{
					goto IL_004b;
				}
			}
			if (_featHandleIndex.TryGetValue(instance, out value))
			{
				goto IL_004b;
			}
		}
		RegionDocument regionDoc = _regionDoc;
		TLOUSceneEditor.Core.RegionInfo selectedRegion;
		if (regionDoc != null)
		{
			selectedRegion = regionDoc.SelectedRegion;
			if (selectedRegion != null)
			{
				featHelper = _regionHelper;
				if (featHelper.HasValue)
				{
					ModelInstance valueOrDefault2 = featHelper.GetValueOrDefault();
					if (instance == valueOrDefault2)
					{
						goto IL_0100;
					}
				}
				if (_regionHandleIndex.TryGetValue(instance, out value))
				{
					goto IL_0100;
				}
			}
		}
		featHelper = _navHelper;
		int num;
		if (featHelper.HasValue)
		{
			ModelInstance valueOrDefault3 = featHelper.GetValueOrDefault();
			num = ((instance == valueOrDefault3) ? 1 : 0);
		}
		else
		{
			num = 0;
		}
		int value2;
		bool flag = _navVertexHandleIndex.TryGetValue(instance, out value2);
		if (((uint)num | (flag ? 1u : 0u)) != 0)
		{
			_navHelperDragging = true;
			_navDragVertex = (flag ? value2 : (-1));
			Location position = instance.Position;
			_navHelperLastDragPosition = new Vector3(position.X, position.Y, position.Z);
			NavMeshDocument navDoc = _navDoc;
			if (navDoc != null)
			{
				NavMeshInfo selectedMesh = navDoc.SelectedMesh;
				if (selectedMesh != null)
				{
					_navDoc.IsDraggingPoly = true;
					_navDragSnapshot = _navDoc.Snapshot(selectedMesh);
					_navDragMoved = false;
				}
			}
		}
		else
		{
			if (!_instanceToSpawner.TryGetValue(instance, out Spawner value3))
			{
				return;
			}
			_dragPrimary = value3;
			_dragMembers.Clear();
			_dragMembers.AddRange(_document.Selection);
			if (!_dragMembers.Contains(value3))
			{
				_dragMembers.Add(value3);
			}
			_dragStartStates.Clear();
			{
				foreach (Spawner dragMember in _dragMembers)
				{
					_dragStartStates[dragMember] = new DragStartState(dragMember.Position, dragMember.RotationEuler, dragMember.Scale, dragMember.SourceRotationQuaternion, dragMember.EffectiveRotationQuaternion);
				}
				return;
			}
		}
		return;
		IL_0100:
		_regionDragging = true;
		_regionDragCorner = (_regionHandleIndex.TryGetValue(instance, out var value4) ? value4 : (-1));
		Location position2 = instance.Position;
		_regionLastDragPosition = new Vector3(position2.X, position2.Y, position2.Z);
		_regionDragSnapshot = _regionDoc.Snapshot(selectedRegion);
		_regionDragMoved = false;
		return;
		IL_004b:
		_featDragging = true;
		_featDragEnd = (_featHandleIndex.TryGetValue(instance, out var value5) ? value5 : (-1));
		Location position3 = instance.Position;
		_featLastDragPosition = new Vector3(position3.X, position3.Y, position3.Z);
		_featDragSnapshot = featureDoc.Snapshot();
		_featDragMoved = false;
		featureDoc.IsDraggingEdge = true;
	}

	private void OnGizmoTransformChanged(ModelInstance instance)
	{
		if (_detachInst.HasValue && instance == _detachInst.Value)       // Geometry edit > Detach: the piece follows the gizmo, the panel reads it
		{
			DetachChanged?.Invoke();
			return;
		}
		if (_proxyInst.HasValue && instance == _proxyInst.Value)         // Collision edit: the selected collision vertices follow the gizmo
		{
			if (_groupProxy)
			{
				GroupDragChanged();
				return;
			}
			ProxyChanged?.Invoke();
			return;
		}
		FeatureDocument featureDoc;
		if (_featDragging)
		{
			featureDoc = _featureDoc;
			if (featureDoc != null && featureDoc.SelectedEdgeIndex >= 0)
			{
				ModelInstance? featHelper = _featHelper;
				if (featHelper.HasValue)
				{
					ModelInstance valueOrDefault = featHelper.GetValueOrDefault();
					if (instance == valueOrDefault)
					{
						goto IL_0057;
					}
				}
				if (_featHandleIndex.ContainsKey(instance))
				{
					goto IL_0057;
				}
			}
		}
		TLOUSceneEditor.Core.RegionInfo selectedRegion;
		if (_regionDragging)
		{
			RegionDocument regionDoc = _regionDoc;
			if (regionDoc != null)
			{
				selectedRegion = regionDoc.SelectedRegion;
				if (selectedRegion != null)
				{
					ModelInstance? featHelper = _regionHelper;
					if (featHelper.HasValue)
					{
						ModelInstance valueOrDefault2 = featHelper.GetValueOrDefault();
						if (instance == valueOrDefault2)
						{
							goto IL_0171;
						}
					}
					if (_regionHandleIndex.ContainsKey(instance))
					{
						goto IL_0171;
					}
				}
			}
		}
		if (_navHelperDragging)
		{
			ModelInstance? featHelper = _navHelper;
			if (featHelper.HasValue)
			{
				ModelInstance valueOrDefault3 = featHelper.GetValueOrDefault();
				if (instance == valueOrDefault3)
				{
					goto IL_0265;
				}
			}
			if (_navVertexHandleIndex.ContainsKey(instance))
			{
				goto IL_0265;
			}
		}
		if (!_instanceToSpawner.TryGetValue(instance, out Spawner value) || !_markers.TryGetValue(value, out var value2))
		{
			return;
		}
		_syncingFromGizmo = true;
		try
		{
			Location position = instance.Position;
			var (restQ2, restLift2) = value2.UsesArtGroupMesh ? RestOf(value) : (Quaternion.Identity, 0f);
			Quaternion rotationQuaternion = instance.RotationQuaternion * Quaternion.Inverse(restQ2);
			Vector3 safeOff2 = value2.UsesArtGroupMesh && MapKit.IsLockbox(value) ? MapKit.SafeOffset(rotationQuaternion) : Vector3.Zero;   // marker = candidate p = safe origin - offset (inverse of the game's placement)
			// rotating a safe turns it about its marker (the candidate p, like the game and every other marker): the gizmo pivots about the mesh corner, which made p orbit
			// and the safe look pinned to one spot. Rotation mode keeps p and re-places the mesh from the new yaw below.
			bool safeTurn = value2.UsesArtGroupMesh && MapKit.IsLockbox(value) && _gizmo.Mode == GizmoMode.Rotation;
			if (!safeTurn)
			{
				value.Position = new Vector3(position.X - safeOff2.X, position.Y - (value2.UsesArtGroupMesh ? (restLift2 > 0f ? restLift2 : MapKit.Lift(value)) : 0f), position.Z - safeOff2.Z);   // the instance stands MapKit.Lift above the marker
			}
			if (MathF.Abs(Quaternion.Dot(rotationQuaternion, value.EffectiveRotationQuaternion)) < 0.9999999f)
			{
				value.RotationEuler = EulerMath.QuaternionToEulerDegrees(rotationQuaternion);
			}
			if (_gizmo.Mode == GizmoMode.Scaling)
			{
				Vect scaling = instance.Scaling;
				Vector3 vector = SnapScale(new Vector3((value2.BaseScale.X != 0f) ? (scaling.X / value2.BaseScale.X) : scaling.X, (value2.BaseScale.Y != 0f) ? (scaling.Y / value2.BaseScale.Y) : scaling.Y, (value2.BaseScale.Z != 0f) ? (scaling.Z / value2.BaseScale.Z) : scaling.Z));
				if ((vector - value.Scale).LengthSquared() > 1E-12f)
				{
					value.Scale = vector;
				}
			}
			_document.NotifyChanged(value);
			if (safeTurn)
			{
				ApplyMarkerTransform(value, value2);
			}
			ApplyDragToOtherMembers(value);
			return;
		}
		finally
		{
			_syncingFromGizmo = false;
		}
		IL_0265:
		NavMeshDocument navDoc = _navDoc;
		if (navDoc == null)
		{
			return;
		}
		NavMeshInfo selectedMesh = navDoc.SelectedMesh;
		if (selectedMesh == null)
		{
			return;
		}
		Location position2 = instance.Position;
		Vector3 vector2 = new Vector3(position2.X, position2.Y, position2.Z);
		Vector3 vector3 = vector2 - _navHelperLastDragPosition;
		_navHelperLastDragPosition = vector2;
		if (!(vector3.LengthSquared() > 0f))
		{
			return;
		}
		_navDragMoved = true;
		NavPoly selectedPoly = navDoc.SelectedPoly;
		if (selectedPoly != null)
		{
			if (_navDragVertex >= 0 && _navDragVertex < selectedPoly.VertexCount)
			{
				Vector3 vector4 = selectedPoly.Verts[_navDragVertex];
				navDoc.MoveVertexWelded(selectedMesh, vector4, vector4 + vector3);
			}
			else
			{
				navDoc.TranslatePoly(selectedMesh, navDoc.SelectedPolyIndex, vector3);
			}
			return;
		}
		NavEdge selectedEdge = navDoc.SelectedEdge;
		if (selectedEdge != null)
		{
			if (_navDragVertex == 0)
			{
				selectedEdge.A += vector3;
			}
			else if (_navDragVertex == 1)
			{
				selectedEdge.B += vector3;
			}
			else
			{
				selectedEdge.A += vector3;
				selectedEdge.B += vector3;
			}
			navDoc.NotifyPolyChanged(selectedMesh);
		}
		return;
		IL_0057:
		Location position3 = instance.Position;
		Vector3 vector5 = new Vector3(position3.X, position3.Y, position3.Z);
		Vector3 vector6 = vector5 - _featLastDragPosition;
		_featLastDragPosition = vector5;
		if (!(vector6.LengthSquared() > 0f))
		{
			return;
		}
		_featDragMoved = true;
		int selectedEdgeIndex = featureDoc.SelectedEdgeIndex;
		if (_featDragEnd == 0)
		{
			CoverEdge selectedEdge2 = featureDoc.SelectedEdge;
			if (selectedEdge2 != null)
			{
				featureDoc.MoveEndpointWelded(selectedEdgeIndex, endB: false, selectedEdge2.P0 + vector6);
				return;
			}
		}
		if (_featDragEnd == 1)
		{
			CoverEdge selectedEdge3 = featureDoc.SelectedEdge;
			if (selectedEdge3 != null)
			{
				featureDoc.MoveEndpointWelded(selectedEdgeIndex, endB: true, selectedEdge3.P1 + vector6);
				return;
			}
		}
		featureDoc.TranslateEdge(selectedEdgeIndex, vector6);
		return;
		IL_0171:
		Location position4 = instance.Position;
		Vector3 vector7 = new Vector3(position4.X, position4.Y, position4.Z);
		Vector3 vector8 = vector7 - _regionLastDragPosition;
		_regionLastDragPosition = vector7;
		if (vector8.LengthSquared() > 0f)
		{
			_regionDragMoved = true;
			if (_regionDragCorner >= 0 && _regionDragCorner < selectedRegion.Corners.Count)
			{
				selectedRegion.Corners[_regionDragCorner] += vector8;
			}
			else
			{
				_regionDoc.TranslateRegion(selectedRegion, vector8);
			}
			RefreshRegionOutline(selectedRegion);
			UpdateRegionHighlight();
		}
	}

	private void ApplyDragToOtherMembers(Spawner primary)
	{
		if (_dragMembers.Count <= 1 || primary != _dragPrimary || !_dragStartStates.TryGetValue(primary, out var value))
		{
			return;
		}
		GizmoMode mode = _gizmo.Mode;
		Vector3 vector = primary.Position - value.Position;
		Quaternion quaternion = Quaternion.Identity;
		if (mode == GizmoMode.Rotation)
		{
			quaternion = Quaternion.Normalize(primary.EffectiveRotationQuaternion * Quaternion.Inverse(value.EffectiveQuat));
			if (!float.IsFinite(quaternion.X) || !float.IsFinite(quaternion.Y) || !float.IsFinite(quaternion.Z) || !float.IsFinite(quaternion.W))
			{
				return;
			}
			if (MathF.Abs(quaternion.W) > 0.9999999f)
			{
				foreach (Spawner dragMember in _dragMembers)
				{
					if (dragMember != primary && _dragStartStates.TryGetValue(dragMember, out var value2))
					{
						dragMember.RotationEuler = value2.Rotation;
						dragMember.SourceRotationQuaternion = value2.SourceQuat;
						if (_markers.TryGetValue(dragMember, out var value3))
						{
							ApplyMarkerTransform(dragMember, value3);
						}
						_document.NotifyChanged(dragMember);
					}
				}
				return;
			}
		}
		Vector3 vector2 = new Vector3((MathF.Abs(value.Scale.X) > 1E-06f) ? (primary.Scale.X / value.Scale.X) : 1f, (MathF.Abs(value.Scale.Y) > 1E-06f) ? (primary.Scale.Y / value.Scale.Y) : 1f, (MathF.Abs(value.Scale.Z) > 1E-06f) ? (primary.Scale.Z / value.Scale.Z) : 1f);
		foreach (Spawner dragMember2 in _dragMembers)
		{
			if (dragMember2 != primary && _dragStartStates.TryGetValue(dragMember2, out var value4))
			{
				switch (mode)
				{
				case GizmoMode.Translation:
					dragMember2.Position = value4.Position + vector;
					break;
				case GizmoMode.Rotation:
					dragMember2.RotationEuler = EulerMath.QuaternionToEulerDegrees(Quaternion.Normalize(quaternion * value4.EffectiveQuat));
					break;
				case GizmoMode.Scaling:
					dragMember2.Scale = value4.Scale * vector2;
					break;
				}
				if (_markers.TryGetValue(dragMember2, out var value5))
				{
					ApplyMarkerTransform(dragMember2, value5);
				}
				_document.NotifyChanged(dragMember2);
			}
		}
	}

	private void OnGizmoDragEnded(ModelInstance instance)
	{
		if (_proxyInst.HasValue && instance == _proxyInst.Value)
		{
			if (_groupProxy)
			{
				GroupDragEnded();
				return;
			}
			ProxyDragEnded?.Invoke();
			return;
		}
		if (_featDragging)
		{
			_featDragging = false;
			_featDragEnd = -1;
			FeatureDocument featureDoc = _featureDoc;
			if (featureDoc != null)
			{
				featureDoc.IsDraggingEdge = false;
				if (_featDragMoved)
				{
					FeatureDbInfo featDragSnapshot = _featDragSnapshot;
					if (featDragSnapshot != null)
					{
						featureDoc.CommitEdit(featDragSnapshot, "Move climb edge");
						goto IL_004d;
					}
				}
				UpdateFeatureEditVisuals();
			}
			goto IL_004d;
		}
		if (_regionDragging)
		{
			_regionDragging = false;
			int regionDragCorner = _regionDragCorner;
			_regionDragCorner = -1;
			RegionDocument regionDoc = _regionDoc;
			if (regionDoc != null)
			{
				TLOUSceneEditor.Core.RegionInfo selectedRegion = regionDoc.SelectedRegion;
				if (selectedRegion != null)
				{
					if (_regionDragMoved)
					{
						TLOUSceneEditor.Core.RegionInfo regionDragSnapshot = _regionDragSnapshot;
						if (regionDragSnapshot != null)
						{
							_regionDoc.CommitRegionEdit(selectedRegion, regionDragSnapshot, (regionDragCorner >= 0) ? "Move region corner" : "Move region", geometryChanged: true);
							goto IL_00e2;
						}
					}
					RefreshRegionOutline(selectedRegion);
					UpdateRegionHighlight();
					UpdateRegionEditHandles();
				}
			}
			goto IL_00e2;
		}
		if (_navHelperDragging)
		{
			_navHelperDragging = false;
			NavMeshDocument navDoc = _navDoc;
			if (navDoc != null)
			{
				NavMeshInfo selectedMesh = navDoc.SelectedMesh;
				if (selectedMesh != null)
				{
					navDoc.IsDraggingPoly = false;
					if (_navDragMoved)
					{
						NavMeshDocument.MeshSnapshot navDragSnapshot = _navDragSnapshot;
						if ((object)navDragSnapshot != null)
						{
							bool flag = _navDragVertex >= 0;
							if (navDoc.SelectedPolyIndex >= 0)
							{
								navDoc.CommitPolyEdit(selectedMesh, navDragSnapshot, flag ? "Move nav vertex" : "Move nav poly");
							}
							else if (navDoc.SelectedEdgeIndex >= 0)
							{
								navDoc.CommitEdgeEdit(selectedMesh, navDoc.SelectedEdgeIndex, navDragSnapshot, flag ? "Move nav edge point" : "Move nav edge");
							}
							goto IL_01a8;
						}
					}
					RefreshNavOverlayGeometry(selectedMesh);
					UpdateNavHighlight();
				}
			}
			goto IL_01a8;
		}
		if (!_instanceToSpawner.TryGetValue(instance, out Spawner _))
		{
			return;
		}
		List<(Spawner, Vector3, Vector3, Vector3, Quaternion?)> list = new List<(Spawner, Vector3, Vector3, Vector3, Quaternion?)>();
		foreach (Spawner dragMember in _dragMembers)
		{
			if (_dragStartStates.TryGetValue(dragMember, out var value2) && (!(dragMember.Position == value2.Position) || !(dragMember.RotationEuler == value2.Rotation) || !(dragMember.Scale == value2.Scale) || !(dragMember.SourceRotationQuaternion == value2.SourceQuat)))
			{
				list.Add((dragMember, value2.Position, value2.Rotation, value2.Scale, value2.SourceQuat));
			}
		}
		if (list.Count > 0)
		{
			_document.RecordTransformEdits(list);
		}
		foreach (Spawner dragMember2 in _dragMembers)
		{
			if (_markers.TryGetValue(dragMember2, out var value3))
			{
				ApplyMarkerTransform(dragMember2, value3);
			}
		}
		_dragMembers.Clear();
		_dragStartStates.Clear();
		_dragPrimary = null;
		return;
		IL_004d:
		_featDragSnapshot = null;
		return;
		IL_01a8:
		_navDragSnapshot = null;
		_navDragVertex = -1;
		if (_navDoc != null)
		{
			_navDoc.IsDraggingPoly = false;
		}
		return;
		IL_00e2:
		_regionDragSnapshot = null;
	}

	private void OnSceneReset()
	{
		StopGameView();
		_highlighted.Clear();
		foreach (ScenePrimitive value in _labels.Values)
		{
			value.Dispose();
		}
		_labels.Clear();
		_labelState.Clear();
		_groundTriangles.Clear();
		_surfaceDirty = true;
		_pendingMapGroups.Clear();
		bool hadMapItems = _mapItems.Count > 0;
		_selectedMapItem = null;
		_mapSel.Clear();
		_mapItems.Clear();
		_mapLocalBounds.Clear();
		_mapTrianglesLoaded = 0L;
		_mapGroupsSkipped = 0;
		_skippedMapGroups.Clear();
		_sessionTriangleCapBonus = 0;
		SkippedMapGroupsChanged?.Invoke();
		DropAllSkins();
		foreach (MarkerEntry value2 in _markers.Values)
		{
			_gizmo.RemoveSelectable(value2.Instance);
			_scene.Remove(value2.Instance);
			value2.Instance.Dispose();
		}
		_markers.Clear();
		_instanceToSpawner.Clear();
		foreach (ModelInstance mapInstance in _mapInstances)
		{
			_scene.Remove(mapInstance);
			mapInstance.Dispose();
		}
		_mapInstances.Clear();
		_mapWorldPositions.Clear();
		foreach (Mesh mapMesh in _mapMeshes)
		{
			mapMesh.Dispose();
		}
		_mapMeshes.Clear();
		_mapMeshCache.Clear();
		ResetDrawModeCaches();
		if (hadMapItems)
		{
			this.MapSelectionChanged?.Invoke(null);
			this.MapItemsCleared?.Invoke();
		}
	}

	public void FrameAll()
	{
		if (_markers.Count == 0 && _mapInstances.Count == 0 && _navOverlays.Count == 0)
		{
			CameraController.Frame(Location.Origin, 10f);
			return;
		}
		Vector3 vector = new Vector3(float.MaxValue);
		Vector3 vector2 = new Vector3(float.MinValue);
		foreach (Spawner key in _markers.Keys)
		{
			vector = Vector3.Min(vector, key.Position - Vector3.One);
			vector2 = Vector3.Max(vector2, key.Position + Vector3.One);
		}
		if (_markers.Count == 0)
		{
			foreach (Vector3 mapWorldPosition in _mapWorldPositions)
			{
				vector = Vector3.Min(vector, mapWorldPosition - new Vector3(10f));
				vector2 = Vector3.Max(vector2, mapWorldPosition + new Vector3(10f));
			}
			foreach (NavMeshInfo key2 in _navOverlays.Keys)
			{
				Vector3 vector3 = new Vector3(key2.WorldPosition.X, key2.WorldPosition.Y, key2.WorldPosition.Z);
				Vector3 aabbHalfExtent = key2.AabbHalfExtent;
				vector = Vector3.Min(vector, vector3 - aabbHalfExtent);
				vector2 = Vector3.Max(vector2, vector3 + aabbHalfExtent);
			}
		}
		Vector3 vector4 = (vector + vector2) * 0.5f;
		float radius = MathF.Max((vector2 - vector).Length() * 0.5f, 1f);
		CameraController.Frame(new Location(vector4.X, vector4.Y, vector4.Z), radius);
	}

	public void FrameSelected()
	{
		IReadOnlyList<Spawner> selection = _document.Selection;
		if (selection.Count == 0 && _selectedMapItem != null)
		{
			FrameMapItem(_selectedMapItem);
			return;
		}
		if (selection.Count == 0)
		{
			FrameAll();
			return;
		}
		if (selection.Count == 1)
		{
			Vector3 position = selection[0].Position;
			CameraController.Frame(new Location(position.X, position.Y, position.Z), 2.5f);
			return;
		}
		Vector3 vector = new Vector3(float.MaxValue);
		Vector3 vector2 = new Vector3(float.MinValue);
		foreach (Spawner item in selection)
		{
			vector = Vector3.Min(vector, item.Position - Vector3.One);
			vector2 = Vector3.Max(vector2, item.Position + Vector3.One);
		}
		Vector3 vector3 = (vector + vector2) * 0.5f;
		float radius = MathF.Max((vector2 - vector).Length() * 0.5f, 2.5f);
		CameraController.Frame(new Location(vector3.X, vector3.Y, vector3.Z), radius);
	}

	public Vector3 GetSpawnPosition()
	{
		Location orbitCenter = CameraController.OrbitCenter;
		return new Vector3(orbitCenter.X, orbitCenter.Y, orbitCenter.Z);
	}

	public void FrameNavMesh(NavMeshInfo nav)
	{
		Vector3 vector = new Vector3(nav.WorldPosition.X, nav.WorldPosition.Y, nav.WorldPosition.Z);
		float radius = MathF.Max(nav.AabbHalfExtent.Length(), 2.5f);
		CameraController.Frame(new Location(vector.X, vector.Y, vector.Z), radius);
	}

	public void AttachFeatures(FeatureDocument featureDoc)
	{
		_featureDoc = featureDoc;
		featureDoc.FeaturesReset += delegate
		{
			RebuildFeatureOverlay();
			UpdateFeatureEditVisuals();
		};
		featureDoc.DataChanged += delegate
		{
			FeatureDocument featureDoc2 = _featureDoc;
			if (featureDoc2 != null && !featureDoc2.IsDraggingEdge)
			{
				RebuildFeatureOverlay();
			}
			UpdateFeatureEditVisuals();
		};
		featureDoc.SelectionChanged += delegate
		{
			UpdateFeatureEditVisuals();
			if (_syncingSelection)
			{
				return;
			}
			_syncingSelection = true;
			try
			{
				SyncGizmoToPrimary();
			}
			finally
			{
				_syncingSelection = false;
			}
		};
	}

	private const int FeatureLineMax = 6000;
	private bool _featureNear;
	private Vector3 _featureEye;

	private Vector3 CameraEye()
	{
		Location p = _camera.Position;
		return new Vector3(p.X, p.Y, p.Z);
	}

	/// <summary>Too many climb edges to draw at once: the near ones follow the camera.</summary>
	private void FollowFeatureOverlay()
	{
		if (_featureNear && !_featDragging && _frameCount % 30 == 0 && Vector3.DistanceSquared(CameraEye(), _featureEye) > 144f)
		{
			RebuildFeatureOverlay();
		}
	}

	public void RebuildFeatureOverlay()
	{
		foreach (ScenePrimitive featurePrimitive in _featurePrimitives)
		{
			featurePrimitive.Dispose();
		}
		_featurePrimitives.Clear();
		FeatureDbInfo featureDbInfo = _featureDoc?.Features;
		if (featureDbInfo == null || !_settings.ShowCover)
		{
			return;
		}
		// every line is rebuilt by the library each frame: tens of thousands (a campaign part) run it out of memory, so only the nearest ones are drawn then
		_featureNear = featureDbInfo.Edges.Count * 2 + featureDbInfo.Posts.Count + featureDbInfo.Outlines.Count > FeatureLineMax;
		_featureEye = CameraEye();
		IEnumerable<T> Near<T>(List<T> all, Func<T, Vector3> at) => !_featureNear ? all : all.OrderBy(x => Vector3.DistanceSquared(at(x), _featureEye)).Take(FeatureLineMax / 6);
		foreach (CoverEdge edge in Near(featureDbInfo.Edges, x => x.P0))
		{
			PrimitivePaintbrush brush = edge.IsGenerated ? ClimbGeneratedPaintbrush : (edge.Src == 4 ? ClimbUserPaintbrush : ClimbEdgePaintbrush);
			Line(edge.P0, edge.P1, in brush, edge.Src == 0 ? 0.004f : 0.005f);
			Vector3 vector = (edge.P0 + edge.P1) * 0.5f;
			Line(vector, vector + edge.NFace * 0.15f, in brush, 0.0018f);
		}
		foreach (CoverPost post in Near(featureDbInfo.Posts, x => x.P0))
		{
			Line(post.P0, post.P1, in ClimbPostPaintbrush, 0.0028f);
		}
		foreach (CoverOutline outline in Near(featureDbInfo.Outlines, x => x.P0))
		{
			Line(outline.P0, outline.P1, in ClimbOutlinePaintbrush, 0.0024f);
		}
		void Line(Vector3 a, Vector3 b, in PrimitivePaintbrush paintbrush, float width)
		{
			_featurePrimitives.Add(_scene.MirrorLine(new BoundedRay(new Location(a.X, a.Y, a.Z), new Location(b.X, b.Y, b.Z)), in paintbrush, width, includeEndpoints: false, constantScreenSize: true));
		}
	}

	private void UpdateFeatureEditVisuals()
	{
		foreach (ScenePrimitive item in _featureHighlight)
		{
			item.Dispose();
		}
		_featureHighlight.Clear();
		CoverEdge coverEdge = _featureDoc?.SelectedEdge;
		if (coverEdge == null || !_settings.ShowCover)
		{
			SetHelperActive(ref _featHelper, active: false, "Climb Edge Handle");
			SyncHandleList(_featHandles, _featHandleIndex, Array.Empty<Vector3>(), _featDragging, "Climb Endpoint Handle");
			return;
		}
		_featureHighlight.Add(_scene.MirrorLine(new BoundedRay(new Location(coverEdge.P0.X, coverEdge.P0.Y, coverEdge.P0.Z), new Location(coverEdge.P1.X, coverEdge.P1.Y, coverEdge.P1.Z)), in ClimbHighlightPaintbrush, 0.0065f, includeEndpoints: true, constantScreenSize: true));
		SetHelperActive(ref _featHelper, active: true, "Climb Edge Handle");
		if (!_featDragging)
		{
			ModelInstance? featHelper = _featHelper;
			if (featHelper.HasValue)
			{
				ModelInstance valueOrDefault = featHelper.GetValueOrDefault();
				Vector3 vector = (coverEdge.P0 + coverEdge.P1) * 0.5f;
				valueOrDefault.SetTransform(new Transform(new Vect(vector.X, vector.Y + 0.05f, vector.Z), Rotation.None, new Vect(0.14f, 0.14f, 0.14f)));
			}
		}
		SyncHandleList(_featHandles, _featHandleIndex, new Vector3[2] { coverEdge.P0, coverEdge.P1 }, _featDragging, "Climb Endpoint Handle");
	}

	private int PickFeatureEdge(out float bestT)
	{
		bestT = float.MaxValue;
		FeatureDbInfo featureDbInfo = _featureDoc?.Features;
		if (featureDbInfo == null || !_settings.ShowCover)
		{
			return -1;
		}
		Ray ray = _sceneRenderer.CastRayFromRenderSurface(_lastMousePosition);
		Vector3 origin = new Vector3(ray.StartPoint.X, ray.StartPoint.Y, ray.StartPoint.Z);
		Vector3 direction = new Vector3(ray.Direction.X, ray.Direction.Y, ray.Direction.Z);
		int result = -1;
		for (int i = 0; i < featureDbInfo.Edges.Count; i++)
		{
			CoverEdge coverEdge = featureDbInfo.Edges[i];
			float rayT;
			float num = RaySegmentDistance(origin, direction, coverEdge.P0, coverEdge.P1, out rayT);
			float num2 = MathF.Max(0.15f, rayT * 0.012f);
			if (num <= num2 && rayT < bestT)
			{
				bestT = rayT;
				result = i;
			}
		}
		return result;
	}

	private void SetHelperActive(ref ModelInstance? helper, bool active, string name)
	{
		if (active)
		{
			if (!helper.HasValue)
			{
				IObjectBuilder objectBuilder = _factory.ObjectBuilder;
				Mesh unitCubeMesh = _unitCubeMesh;
				ReadOnlySpan<char> name2 = name.AsSpan();
				ModelInstance modelInstance = objectBuilder.CreateModelInstance(unitCubeMesh, null, null, null, null, name2);
				modelInstance.Shade(DefaultMaterialShadingStyle.Plain3D);
				modelInstance.Paint(ColorVect.FromRgb24(16757304));
				_scene.Add(modelInstance);
				_gizmo.AddSelectable(modelInstance);
				helper = modelInstance;
			}
			return;
		}
		ModelInstance? modelInstance2 = helper;
		if (modelInstance2.HasValue)
		{
			ModelInstance valueOrDefault = modelInstance2.GetValueOrDefault();
			if (_gizmo.SelectedInstance == valueOrDefault)
			{
				_gizmo.ClearSelection();
			}
			_gizmo.RemoveSelectable(valueOrDefault);
			_scene.Remove(valueOrDefault);
			valueOrDefault.Dispose();
			helper = null;
		}
	}

	private void SyncHandleList(List<ModelInstance> handles, Dictionary<ModelInstance, int> index, IReadOnlyList<Vector3> positions, bool dragging, string name)
	{
		while (handles.Count < positions.Count)
		{
			IObjectBuilder objectBuilder = _factory.ObjectBuilder;
			Mesh unitCubeMesh = _unitCubeMesh;
			ReadOnlySpan<char> name2 = name.AsSpan();
			ModelInstance modelInstance = objectBuilder.CreateModelInstance(unitCubeMesh, null, null, null, null, name2);
			modelInstance.Shade(DefaultMaterialShadingStyle.Plain3D);
			modelInstance.Paint(ColorVect.FromRgb24(15921910));
			_scene.Add(modelInstance);
			_gizmo.AddSelectable(modelInstance);
			index[modelInstance] = handles.Count;
			handles.Add(modelInstance);
		}
		while (handles.Count > positions.Count)
		{
			ModelInstance modelInstance2 = handles[handles.Count - 1];
			handles.RemoveAt(handles.Count - 1);
			index.Remove(modelInstance2);
			if (_gizmo.SelectedInstance == modelInstance2)
			{
				_gizmo.ClearSelection();
			}
			_gizmo.RemoveSelectable(modelInstance2);
			_scene.Remove(modelInstance2);
			modelInstance2.Dispose();
		}
		if (!dragging)
		{
			for (int i = 0; i < positions.Count; i++)
			{
				Vector3 vector = positions[i];
				handles[i].SetTransform(new Transform(new Vect(vector.X, vector.Y, vector.Z), Rotation.None, new Vect(0.12f, 0.12f, 0.12f)));
			}
		}
	}

	public void AttachRegions(RegionDocument regionDoc)
	{
		_regionDoc = regionDoc;
		regionDoc.RegionsReset += RebuildRegionOverlays;
		regionDoc.RegionVisibilityChanged += delegate(TLOUSceneEditor.Core.RegionInfo region)
		{
			if (!RegionVisible(region) && regionDoc.SelectedRegion == region)
			{
				regionDoc.Select(null);
			}
			RefreshRegionOutline(region);
			UpdateRegionHighlight();
			UpdateRegionEditHandles();
		};
		regionDoc.SelectionChanged += OnRegionSelectionChanged;
		regionDoc.RegionDataChanged += delegate(TLOUSceneEditor.Core.RegionInfo region)
		{
			RefreshRegionOutline(region);
			UpdateRegionHighlight();
			UpdateRegionEditHandles();
		};
	}

	public static uint RegionFamilyRgb(RegionDocument.RegionFamily family)
	{
		return family switch
		{
			RegionDocument.RegionFamily.Prone => 4964194u, 
			RegionDocument.RegionFamily.ChainedInfected => 14698554u, 
			RegionDocument.RegionFamily.Darkness => 9329640u, 
			RegionDocument.RegionFamily.Pursue => 14715434u, 
			RegionDocument.RegionFamily.SafeSpawn => 3835616u, 
			_ => 10133670u, 
		};
	}

	private bool RegionVisible(TLOUSceneEditor.Core.RegionInfo region)
	{
		if (_settings.ShowRegions)
		{
			return region.VisibleInViewport;
		}
		return false;
	}

	public void RebuildRegionOverlays()
	{
		foreach (List<ScenePrimitive> value in _regionOutlines.Values)
		{
			foreach (ScenePrimitive item in value)
			{
				item.Dispose();
			}
		}
		_regionOutlines.Clear();
		if (_regionDoc != null)
		{
			foreach (TLOUSceneEditor.Core.RegionInfo region in _regionDoc.Regions)
			{
				RefreshRegionOutline(region);
			}
		}
		UpdateRegionHighlight();
		UpdateRegionEditHandles();
	}

	public void ApplyRegionMasterVisibility()
	{
		TLOUSceneEditor.Core.RegionInfo regionInfo = _regionDoc?.SelectedRegion;
		if (regionInfo != null && !RegionVisible(regionInfo))
		{
			_regionDoc.Select(null);
		}
		RebuildRegionOverlays();
	}

	private static List<(Vector3 A, Vector3 B)> RegionSegments(TLOUSceneEditor.Core.RegionInfo region)
	{
		List<(Vector3, Vector3)> list = new List<(Vector3, Vector3)>();
		if (region.IsPoint)
		{
			Vector3 pointPos = region.PointPos;
			float num = MathF.Max(region.PointRadius, 0.25f);
			for (int i = 0; i < 24; i++)
			{
				float x = (float)i * ((float)Math.PI * 2f) / 24f;
				float x2 = (float)(i + 1) * ((float)Math.PI * 2f) / 24f;
				list.Add((pointPos + new Vector3(MathF.Cos(x) * num, 0f, MathF.Sin(x) * num), pointPos + new Vector3(MathF.Cos(x2) * num, 0f, MathF.Sin(x2) * num)));
			}
			list.Add((pointPos - new Vector3(0f, 0.75f, 0f), pointPos + new Vector3(0f, 0.75f, 0f)));
			return list;
		}
		if (region.Corners.Count < 2)
		{
			return list;
		}
		Vector3 vector = new Vector3(0f, RegionTreeDerive.MeasureHeight(region), 0f);
		for (int j = 0; j < region.Corners.Count; j++)
		{
			Vector3 vector2 = region.Corners[j];
			Vector3 vector3 = region.Corners[(j + 1) % region.Corners.Count];
			list.Add((vector2, vector3));
			list.Add((vector2 + vector, vector3 + vector));
			list.Add((vector2, vector2 + vector));
		}
		return list;
	}

	private void RefreshRegionOutline(TLOUSceneEditor.Core.RegionInfo region)
	{
		if (_regionOutlines.Remove(region, out List<ScenePrimitive> value))
		{
			foreach (ScenePrimitive item in value)
			{
				item.Dispose();
			}
		}
		if (_regionDoc == null || !_regionDoc.Regions.Contains(region) || !RegionVisible(region))
		{
			return;
		}
		PrimitivePaintbrush paintbrush = new PrimitivePaintbrush(ColorVect.FromRgb24(RegionFamilyRgb(RegionDocument.FamilyOf(region))), null, null);
		List<ScenePrimitive> list = new List<ScenePrimitive>();
		foreach (var (vector, vector2) in RegionSegments(region))
		{
			list.Add(_scene.MirrorLine(new BoundedRay(new Location(vector.X, vector.Y, vector.Z), new Location(vector2.X, vector2.Y, vector2.Z)), in paintbrush, 0.0032f, includeEndpoints: false, constantScreenSize: true));
		}
		_regionOutlines[region] = list;
	}

	private void OnRegionSelectionChanged()
	{
		UpdateRegionHighlight();
		UpdateRegionEditHandles();
		RegionDocument? regionDoc = _regionDoc;
		if (regionDoc != null && regionDoc.ConsumeFrameRequest())
		{
			TLOUSceneEditor.Core.RegionInfo selectedRegion = _regionDoc.SelectedRegion;
			if (selectedRegion != null)
			{
				FrameRegion(selectedRegion);
			}
		}
		if (_syncingSelection)
		{
			return;
		}
		_syncingSelection = true;
		try
		{
			SyncGizmoToPrimary();
		}
		finally
		{
			_syncingSelection = false;
		}
	}

	private void UpdateRegionEditHandles()
	{
		TLOUSceneEditor.Core.RegionInfo regionInfo = _regionDoc?.SelectedRegion;
		if (regionInfo == null || !RegionVisible(regionInfo))
		{
			SetHelperActive(ref _regionHelper, active: false, "Region Handle");
			SyncHandleList(_regionHandles, _regionHandleIndex, Array.Empty<Vector3>(), _regionDragging, "Region Corner Handle");
			return;
		}
		SetHelperActive(ref _regionHelper, active: true, "Region Handle");
		if (!_regionDragging)
		{
			ModelInstance? regionHelper = _regionHelper;
			if (regionHelper.HasValue)
			{
				ModelInstance valueOrDefault = regionHelper.GetValueOrDefault();
				Vector3 vector = RegionDocument.RegionCenter(regionInfo);
				valueOrDefault.SetTransform(new Transform(new Vect(vector.X, vector.Y + 0.1f, vector.Z), Rotation.None, new Vect(0.16f, 0.16f, 0.16f)));
			}
		}
		List<ModelInstance> regionHandles = _regionHandles;
		Dictionary<ModelInstance, int> regionHandleIndex = _regionHandleIndex;
		IReadOnlyList<Vector3> positions;
		if (!regionInfo.IsPoint)
		{
			IReadOnlyList<Vector3> corners = regionInfo.Corners;
			positions = corners;
		}
		else
		{
			IReadOnlyList<Vector3> corners = Array.Empty<Vector3>();
			positions = corners;
		}
		SyncHandleList(regionHandles, regionHandleIndex, positions, _regionDragging, "Region Corner Handle");
	}

	private TLOUSceneEditor.Core.RegionInfo? PickRegion(out float bestT)
	{
		float nearest = float.MaxValue;
		TLOUSceneEditor.Core.RegionInfo best = null;
		bestT = nearest;
		if (_regionDoc == null || !_settings.ShowRegions)
		{
			return null;
		}
		Ray ray = _sceneRenderer.CastRayFromRenderSurface(_lastMousePosition);
		Vector3 origin = new Vector3(ray.StartPoint.X, ray.StartPoint.Y, ray.StartPoint.Z);
		Vector3 direction = new Vector3(ray.Direction.X, ray.Direction.Y, ray.Direction.Z);
		foreach (TLOUSceneEditor.Core.RegionInfo region2 in _regionDoc.Regions)
		{
			TLOUSceneEditor.Core.RegionInfo region = region2;
			if (!RegionVisible(region))
			{
				continue;
			}
			if (region.IsPoint)
			{
				Vector3 vector = region.PointPos - origin;
				float num = Vector3.Dot(vector, direction);
				if (!(num < 0f) && !(num >= nearest))
				{
					float num2 = MathF.Max(region.PointRadius, 0.4f);
					if (!((vector - direction * num).LengthSquared() > num2 * num2))
					{
						nearest = num;
						best = region;
					}
				}
			}
			else
			{
				if (region.Corners.Count < 3)
				{
					continue;
				}
				Vector3 vector2 = new Vector3(0f, RegionTreeDerive.MeasureHeight(region), 0f);
				for (int i = 0; i < region.Corners.Count; i++)
				{
					Vector3 vector3 = region.Corners[i];
					Vector3 vector4 = region.Corners[(i + 1) % region.Corners.Count];
					Tri(vector3, vector4, vector4 + vector2);
					Tri(vector3, vector4 + vector2, vector3 + vector2);
				}
				for (int j = 1; j + 1 < region.Corners.Count; j++)
				{
					Tri(region.Corners[0] + vector2, region.Corners[j] + vector2, region.Corners[j + 1] + vector2);
					Tri(region.Corners[0], region.Corners[j], region.Corners[j + 1]);
				}
				if (best == region)
				{
					continue;
				}
				foreach (var (a, b) in RegionSegments(region))
				{
					if (RaySegmentDistance(origin, direction, a, b, out var rayT) <= MathF.Max(0.15f, rayT * 0.012f) && rayT < nearest)
					{
						nearest = rayT;
						best = region;
					}
				}
			}
			void Tri(Vector3 a2, Vector3 b2, Vector3 c)
			{
				float? num3 = RayTriangle(origin, direction, a2, b2, c);
				if (num3.HasValue)
				{
					float valueOrDefault = num3.GetValueOrDefault();
					if (valueOrDefault < nearest)
					{
						nearest = valueOrDefault;
						best = region;
					}
				}
			}
		}
		bestT = nearest;
		return best;
	}

	private void UpdateRegionHighlight()
	{
		foreach (ScenePrimitive item in _regionHighlight)
		{
			item.Dispose();
		}
		_regionHighlight.Clear();
		TLOUSceneEditor.Core.RegionInfo regionInfo = _regionDoc?.SelectedRegion;
		if (regionInfo == null || !RegionVisible(regionInfo))
		{
			return;
		}
		foreach (var (vector, vector2) in RegionSegments(regionInfo))
		{
			_regionHighlight.Add(_scene.MirrorLine(new BoundedRay(new Location(vector.X, vector.Y, vector.Z), new Location(vector2.X, vector2.Y, vector2.Z)), in RegionHighlightPaintbrush, 0.0055f, includeEndpoints: true, constantScreenSize: true));
		}
	}

	public void FrameRegion(TLOUSceneEditor.Core.RegionInfo region)
	{
		Vector3 vector;
		float radius;
		if (region.IsPoint)
		{
			vector = region.PointPos;
			radius = MathF.Max(region.PointRadius * 3f, 4f);
		}
		else if (region.Volumes.Count > 0)
		{
			(Vector3 Min, Vector3 Max) tuple = RegionTreeFormat.RegionWorldAabb(region);
			Vector3 item = tuple.Min;
			Vector3 item2 = tuple.Max;
			vector = (item + item2) * 0.5f;
			radius = MathF.Max((item2 - item).Length() * 0.6f, 4f);
		}
		else
		{
			vector = RegionDocument.RegionCenter(region);
			radius = 6f;
		}
		CameraController.Frame(new Location(vector.X, vector.Y, vector.Z), radius);
	}

	public void ApplySnapping()
	{
		_gizmo.TranslationSnap = (_settings.SnappingEnabled ? _settings.TranslationSnap : 0f);
		_gizmo.RotationSnap = (_settings.SnappingEnabled ? Angle.FromDegrees(_settings.RotationSnapDegrees) : Angle.Zero);
		_gizmo.ScalingSnap = 0f;
	}

	private Vector3 SnapScale(Vector3 scale)
	{
		if (!_settings.SnappingEnabled || _settings.ScalingSnap <= 0f)
		{
			return scale;
		}
		float step = _settings.ScalingSnap;
		return new Vector3(Snap(scale.X), Snap(scale.Y), Snap(scale.Z));
		float Snap(float value)
		{
			float num = MathF.Round(value / step) * step;
			if (num != 0f)
			{
				return num;
			}
			return value;
		}
	}

	public void Dispose()
	{
		_disposedForAsync = true;
		StopGameView();
		_uiLoop?.Dispose();
		_previewActive = false;
		ClearPreviewInstance();
		_document.SpawnerAdded -= OnSpawnerAdded;
		_document.SpawnerRemoved -= OnSpawnerRemoved;
		_document.SpawnerChanged -= OnSpawnerChanged;
		_document.SelectionChanged -= OnDocumentSelectionChanged;
		_document.SceneReset -= OnSceneReset;
		_factory?.Dispose();
	}
}
