using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Runtime.InteropServices;
using Egodystonic.TinyFFR;
using Egodystonic.TinyFFR.Assets.Materials;
using Egodystonic.TinyFFR.Assets.Meshes;
using Egodystonic.TinyFFR.World;
using TLOUSceneEditor.Core;

namespace TLOUSceneEditor.Viewport;

/// <summary>scene draw modes (Unity's Draw Mode menu): Shaded (grey), Wireframe, Textured (the level pak's 64x64 texture stubs on UV0, lit by a sun).
/// Wireframe data is a de-indexed copy of every mesh, so the level meshes are rebuilt when the mode changes (time-sliced, one shared mesh list at a time)
/// instead of always carrying it.</summary>
public enum SceneDrawMode
{
	Shaded,
	Wireframe,
	Textured,
	TexturedLit
}

public sealed partial class ViewportHost
{
	/// <summary>One drawable piece of a level item: a GPU mesh chunk and its material (null = the default material, grey / wireframe).</summary>
	private readonly record struct MapPart(Mesh Mesh, Material? Mat);

	public SceneDrawMode DrawMode { get; private set; } = SceneDrawMode.Shaded;

	/// <summary>Raised (UI thread) when a mode change starts, progresses and ends: (done, total) shared mesh lists; done == total = finished.</summary>
	public event Action<int, int>? DrawModeProgress;

	/// <summary>Raised when every level item is rebuilt for the new mode (geometry edits are redrawn by the window on this).</summary>
	public event Action? DrawModeApplied;

	private readonly Queue<List<MapItem>> _drawQueue = new Queue<List<MapItem>>();
	private int _drawTotal;
	private int _drawDone;
	private readonly Dictionary<List<MeshData>, List<MapPart>> _oldParts = new Dictionary<List<MeshData>, List<MapPart>>(ReferenceEqualityComparer.Instance);
	private readonly HashSet<ModelInstance> _deadInstances = new HashSet<ModelInstance>();
	private readonly Dictionary<ModelInstance, Material> _instMat = new Dictionary<ModelInstance, Material>();
	private readonly Dictionary<MapMaterial, Material> _matCache = new Dictionary<MapMaterial, Material>();
	private readonly Dictionary<MapTexture, Texture> _texCache = new Dictionary<MapTexture, Texture>();
	private readonly Dictionary<int, Texture> _colorTexCache = new Dictionary<int, Texture>();
	private readonly List<Texture> _alphaTex = new List<Texture>();
	private Texture? _ormMatte;
	private DirectionalLight? _fill;

	/// <summary>Wireframe lines: lighter than the grey fill so the edges read on the dark background.</summary>
	private static readonly ColorVect MapWireColor = ColorVect.FromRgb24(0x6B7480);
	private DirectionalLight? _sun;
	private bool _sunOn;
	private int _texturedParts;
	private int _texturedMissing;

	public bool DrawModeBusy => _drawQueue.Count > 0;

	public void SetDrawMode(SceneDrawMode mode)
	{
		if (mode == DrawMode)
		{
			return;
		}
		Log.Phase($"draw mode: {DrawMode} -> {mode} ({_mapItems.Count} level item(s))");
		DrawMode = mode;
		UpdateTexturedLighting();
		RequeueDrawMode();
		RefreshAllMarkerColors();   // objects: textured parts on / off
		UpdateSkinBoxes();
	}

	/// <summary>Rebuilds every level item for the current mode (mode change, or the full-size textures arriving).</summary>
	private void RequeueDrawMode()
	{
		SceneDrawMode mode = DrawMode;
		CancelMaterialSwap();
		foreach (KeyValuePair<List<MeshData>, List<MapPart>> kv in _mapMeshCache)
		{
			if (_oldParts.TryGetValue(kv.Key, out List<MapPart>? prev))
			{
				prev.AddRange(kv.Value);
			}
			else
			{
				_oldParts[kv.Key] = kv.Value;
			}
		}
		_mapMeshCache.Clear();
		_drawQueue.Clear();
		RetireLitMeshesLater();
		if (mode == SceneDrawMode.TexturedLit)
		{
			StartLitPrep();
		}
		foreach (IGrouping<List<MeshData>, MapItem> g in _mapItems.GroupBy<MapItem, List<MeshData>>(i => i.Meshes, ReferenceEqualityComparer.Instance))
		{
			_drawQueue.Enqueue(g.ToList());
		}
		_drawTotal = _drawQueue.Count;
		_drawDone = 0;
		_texturedParts = 0;
		_texturedMissing = 0;
		DrawModeProgress?.Invoke(0, _drawTotal);
		if (_uiLoop == null || _drawTotal == 0)
		{
			ProcessDrawModeQueue(float.MaxValue);
		}
	}

	/// <summary>Called from the tick beside the map upload queue.</summary>
	private void ProcessDrawModeQueue()
	{
		if (_drawQueue.Count > 0 && _pendingMapGroups.Count == 0)
		{
			ProcessDrawModeQueue(Math.Max(_settings.MapChunkBudgetMs, 30f));
		}
		TickFullTex();
	}

	private void ProcessDrawModeQueue(float budgetMs)
	{
		if (DrawMode == SceneDrawMode.TexturedLit && _drawQueue.Count > 0)
		{
			if (_litPrep != null && !_litPrep.IsCompleted)
			{
				if (budgetMs < float.MaxValue)
				{
					return;   // lightmaps still being read / baked on a worker
				}
				_litPrep.Wait();
			}
			if (!_litGpuReady)
			{
				FinishLitGpu();
			}
		}
		long t0 = System.Diagnostics.Stopwatch.GetTimestamp();
		int n = 0;
		bool had = _drawQueue.Count > 0 || _drawTotal == 0;
		while (_drawQueue.Count > 0)
		{
			double ms = (System.Diagnostics.Stopwatch.GetTimestamp() - t0) * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
			if (n > 0 && ms >= budgetMs)
			{
				break;
			}
			List<MapItem> items = _drawQueue.Dequeue();
			n++;
			try
			{
				List<MeshData> key = items[0].Meshes;
				List<MapPart>? parts = null;
				foreach (MapItem it in items)
				{
					List<MapPart>? own = DrawMode == SceneDrawMode.TexturedLit ? BuildLitParts(it) : null;
					if (own != null)
					{
						ReplaceItemInstances(it, own);
						continue;
					}
					if (parts == null && !_mapMeshCache.TryGetValue(key, out parts))
					{
						parts = BuildParts(key, items[0].BaseName);
						_mapMeshCache[key] = parts;
						foreach (MapPart p in parts)
						{
							_mapMeshes.Add(p.Mesh);
						}
					}
					ReplaceItemInstances(it, parts);
				}
				RetireOldParts(key);
			}
			catch (Exception ex)
			{
				Log.Warn($"draw mode: '{items[0].Name}' could not be rebuilt: {ex.Message}");
			}
			_drawDone++;
		}
		CompactMapInstances();
		if (!had)
		{
			return;
		}
		DrawModeProgress?.Invoke(_drawDone, _drawTotal);
		if (_drawQueue.Count == 0)
		{
			foreach (List<MeshData> k in _oldParts.Keys.ToList())
			{
				RetireOldParts(k);
			}
			DisposeOldLitMeshes();
			DisposeRetiredTex();
			Log.Phase($"draw mode {DrawMode}: {_drawTotal} mesh list(s) rebuilt, {_mapInstances.Count} instance(s)" + (DrawMode >= SceneDrawMode.Textured ?$", textured parts {_texturedParts}, without texture {_texturedMissing}, {_texCache.Count} texture(s), {_matCache.Count} material(s), layered: {LayerBlend.SplitMeshes} submesh(es) in {LayerBlend.SplitParts} layer part(s), {LayerBlend.TintedParts} tinted, {_tintedTextures} tint texture(s)" : "") + (DrawMode == SceneDrawMode.TexturedLit ? ", lit: " + LitStatus : ""));
			DrawModeApplied?.Invoke();
		}
	}

	private void RetireOldParts(List<MeshData> key)
	{
		if (!_oldParts.Remove(key, out List<MapPart>? old))
		{
			return;
		}
		HashSet<Mesh> gone = new HashSet<Mesh>(old.Select(p => p.Mesh));
		_mapMeshes.RemoveAll(gone.Contains);
		foreach (Mesh m in gone)
		{
			try
			{
				m.Dispose();
			}
			catch (Exception ex)
			{
				Log.Warn("draw mode: mesh dispose failed: " + ex.Message);
			}
		}
	}

	/// <summary>The GPU pieces of one shared mesh list for the current mode.</summary>
	private List<MapPart> BuildParts(List<MeshData> meshes, string name)
	{
		List<MapPart> parts = new List<MapPart>();
		if (DrawMode >= SceneDrawMode.Textured)
		{
			if (NoVegCards && IsVegetationCard(name))
			{
				return parts;
			}
			// layered (physical-blend) materials: per-layer parts, the way the game blends them (Core/LayerBlend)
			List<MeshData> drawn = new List<MeshData>(meshes.Count);
			foreach (MeshData m in meshes)
			{
				List<MeshData>? lp = LayerBlend.Parts(m);
				if (lp != null)
				{
					drawn.AddRange(lp);
				}
				else
				{
					drawn.Add(m);
				}
			}
			foreach (IGrouping<MapMaterial?, MeshData> g in drawn.GroupBy(m => m.Material))
			{
				Material? mat = g.Key == null ? null : MaterialFor(g.Key);
				if (mat == null)
				{
					_texturedMissing++;
				}
				foreach (Mesh mesh in MeshBuilding.BuildMergedMeshChunks(_factory, g, name, _settings.MaxMeshChunkVertices, null, false, IsFoliage(g.Key)))
				{
					parts.Add(new MapPart(mesh, mat));
					_texturedParts++;
				}
			}
			return parts;
		}
		if (IsVegetationCard(name))
		{
			return parts;   // grass / leaf cards are only drawn textured (alpha-masked); grey they buried the level
		}
		foreach (Mesh mesh in MeshBuilding.BuildMergedMeshChunks(_factory, meshes, name, _settings.MaxMeshChunkVertices, null, DrawMode == SceneDrawMode.Wireframe))
		{
			parts.Add(new MapPart(mesh, null));
		}
		return parts;
	}

	/// <summary>Leaves / grass / ivy cards: alpha-tested vegetation materials get canopy normals (MeshBuilding).</summary>
	private static bool IsFoliage(MapMaterial? m)
	{
		if (m == null || !m.AlphaTested)
		{
			return false;
		}
		string s = (m.Name + " " + m.Albedo?.Path).ToLowerInvariant();
		foreach (string k in FoliageWords)
		{
			if (s.Contains(k))
			{
				return true;
			}
		}
		return false;
	}

	/// <summary>grass / weed / plant / leaf-card props by asset name (the editor skipped these placements before; planters are props).</summary>
	internal static bool IsVegetationCard(string name)
	{
		string s = name.ToLowerInvariant().Replace("planter", "");
		foreach (string k in VegCardWords)
		{
			if (s.Contains(k))
			{
				return true;
			}
		}
		return false;
	}

	/// <summary>T2R_EDITOR_NOVEG=1: grass / leaf cards not drawn at all (frame time comparison).</summary>
	private static readonly bool NoVegCards = Environment.GetEnvironmentVariable("T2R_EDITOR_NOVEG") == "1";

	/// <summary>alpha-tested textures: opacity x AlphaX before the 50 % cut (T2R_EDITOR_ALPHAX, default 3). Mip maps average the thin blade
	/// tips away (grass drew short and sparse at any distance), so cut-out textures are uploaded without mips unless T2R_EDITOR_ALPHAMIPS=1.</summary>
	private static readonly int AlphaX = int.TryParse(Environment.GetEnvironmentVariable("T2R_EDITOR_ALPHAX"), out int ax) && ax > 0 ? ax : 3;

	private static readonly bool AlphaMips = Environment.GetEnvironmentVariable("T2R_EDITOR_ALPHAMIPS") == "1";

	private static readonly string[] VegCardWords = { "leave", "tree-card", "treecard", "conifer", "weed", "grass", "plant" };

	private static readonly string[] FoliageWords = { "vegetation", "foliage", "leaf", "leaves", "tree", "ivy", "grass", "plant", "bush", "shrub", "hedge", "fern", "weed", "vine", "branch", "moss" };

	private ModelInstance CreateMapInstance(MapPart p, string name, Matrix4x4 world)
	{
		ModelInstance inst = _factory.ObjectBuilder.CreateModelInstance(p.Mesh, p.Mat, null, null, null, name.AsSpan());
		if (p.Mat.HasValue)
		{
			_instMat[inst] = p.Mat.Value;
		}
		else
		{
			inst.SetDefaultMaterialShadingStyle(DrawMode == SceneDrawMode.Wireframe ? DefaultMaterialShadingStyle.Wireframe : DefaultMaterialShadingStyle.Plain3D);
			inst.SetDefaultMaterialBaseColor(DrawMode == SceneDrawMode.Wireframe ? MapWireColor : MapDefaultColor);
		}
		inst.SetWorldMatrixWithoutUpdatingTransform(in world);
		return inst;
	}

	/// <summary>New instances of an item from `parts` (old ones leave the scene and are disposed); hidden / selected / filtered state is kept.</summary>
	private void ReplaceItemInstances(MapItem item, List<MapPart> parts)
	{
		foreach (ModelInstance old in item.Instances)
		{
			bool wasOut = _geoOut.Remove(old);
			if (!item.Hidden && !wasOut)
			{
				_scene.Remove(old);
			}
			_instMat.Remove(old);
			_deadInstances.Add(old);   // dropped from the flat lists by CompactMapInstances
			try
			{
				old.Dispose();   // now: the old meshes are freed right after this list is rebuilt
			}
			catch (Exception ex)
			{
				Log.Warn("draw mode: instance dispose failed: " + ex.Message);
			}
		}
		List<ModelInstance> fresh = new List<ModelInstance>(parts.Count);
		foreach (MapPart p in parts)
		{
			ModelInstance inst = CreateMapInstance(p, item.Name, item.Transform);
			if (!item.Hidden)
			{
				_scene.Add(inst);
			}
			_mapInstances.Add(inst);
			_mapWorldPositions.Add(item.Transform.Translation);
			fresh.Add(inst);
		}
		item.Instances = fresh;
		ColorVect c = _mapSel.Contains(item) ? MapSelectedColor : MapItemBase(item);
		if (!c.Equals(MapDefaultColor))
		{
			SetMapItemColor(item, c);
		}
	}

	/// <summary>Drops disposed instances from the flat instance lists (kept parallel with the world positions).</summary>
	private void CompactMapInstances()
	{
		if (_deadInstances.Count == 0)
		{
			return;
		}
		List<ModelInstance> keep = new List<ModelInstance>(_mapInstances.Count);
		List<Vector3> keepPos = new List<Vector3>(_mapInstances.Count);
		for (int i = 0; i < _mapInstances.Count; i++)
		{
			if (!_deadInstances.Contains(_mapInstances[i]))
			{
				keep.Add(_mapInstances[i]);
				keepPos.Add(i < _mapWorldPositions.Count ? _mapWorldPositions[i] : Vector3.Zero);
			}
		}
		_mapInstances.Clear();
		_mapInstances.AddRange(keep);
		_mapWorldPositions.Clear();
		_mapWorldPositions.AddRange(keepPos);
		_deadInstances.Clear();
	}

	private int _tintedTextures;
	private const int MaxTintedTextures = 160;

	private static byte[] Half(byte[] src, int w, int h)
	{
		int nw = Math.Max(1, w / 2), nh = Math.Max(1, h / 2);
		byte[] o = new byte[nw * nh * 4];
		for (int y = 0; y < nh; y++)
		{
			for (int x = 0; x < nw; x++)
			{
				for (int c = 0; c < 4; c++)
				{
					int a = src[((2 * y) * w + 2 * x) * 4 + c], b = src[((2 * y) * w + Math.Min(w - 1, 2 * x + 1)) * 4 + c];
					int d = src[(Math.Min(h - 1, 2 * y + 1) * w + 2 * x) * 4 + c], e = src[(Math.Min(h - 1, 2 * y + 1) * w + Math.Min(w - 1, 2 * x + 1)) * 4 + c];
					o[(y * nw + x) * 4 + c] = (byte)((a + b + d + e + 2) / 4);
				}
			}
		}
		return o;
	}

	private Material? MaterialFor(MapMaterial m)
	{
		if (_matCache.TryGetValue(m, out Material known))
		{
			return known;
		}
		Texture tex;
		// the engine's "MISSING MATERIAL" rainbow (shared/utilities/textures/default-missing) is never seen in game: draw it plain grey
		bool missing = m.Albedo?.Path != null && m.Albedo.Path.Contains("default-missing", StringComparison.OrdinalIgnoreCase);
		// full-size copy from the game dicts when ViewportHost.FullTex has loaded it, else the pak's 64x64 stub
		bool fullA = !missing && m.Albedo?.Full != null;
		byte[]? rgba = missing ? null : fullA ? m.Albedo!.Full : m.Albedo?.Rgba();
		bool alpha = false;
		if (rgba != null && m.Albedo != null)
		{
			// alpha-tested materials: the red channel of the transparency map (nearest sample when the sizes differ) is the alpha
			bool fullO = m.Opacity?.Full != null;
			byte[]? op = m.AlphaTested ? (fullO ? m.Opacity!.Full : m.Opacity?.Rgba()) : null;
			int w = fullA ? m.Albedo.FullW : m.Albedo.Width, h = fullA ? m.Albedo.FullH : m.Albedo.Height;
			if (op != null && m.Opacity != null)
			{
				byte[] comb = (byte[])rgba.Clone();
				int ow = fullO ? m.Opacity.FullW : m.Opacity.Width, oh = fullO ? m.Opacity.FullH : m.Opacity.Height;
				for (int y = 0; y < h; y++)
				{
					int oy = y * oh / h;
					for (int x = 0; x < w; x++)
					{
						// x3: the mask cuts at 50 %; grass opacity maps are thin soft blades (grass-field-b-opacity: 11 % of the
						// 64x64 stub >= 128) and the mips soften them further, so grass vanished. The game's foliage keeps far more.
						byte a = (byte)Math.Min(255, op[(oy * ow + x * ow / w) * 4] * AlphaX);
						comb[(y * w + x) * 4 + 3] = a;
						if (a < 128)
						{
							alpha = true;
						}
					}
				}
				rgba = comb;
			}
			if (m.Tint is Vector3 tintV && _tintedTextures < MaxTintedTextures)
			{
				// a layer under a "-tint" colour swatch (LayerBlend): the swatch colour multiplied into a copy of the texture
				// (sRGB x sRGB is exact for a power-law curve); copies are at most 1024 px to keep VRAM for the rest
				byte[] src = rgba;
				int tw = w, th = h;
				while (tw > 1024 || th > 1024)
				{
					src = Half(src, tw, th);
					tw = Math.Max(1, tw / 2);
					th = Math.Max(1, th / 2);
				}
				byte[] tinted = new byte[tw * th * 4];
				float tr = Math.Clamp(tintV.X, 0f, 1f), tg = Math.Clamp(tintV.Y, 0f, 1f), tb = Math.Clamp(tintV.Z, 0f, 1f);
				for (int i = 0; i + 3 < tinted.Length && i + 3 < src.Length; i += 4)
				{
					tinted[i] = (byte)(src[i] * tr);
					tinted[i + 1] = (byte)(src[i + 1] * tg);
					tinted[i + 2] = (byte)(src[i + 2] * tb);
					tinted[i + 3] = src[i + 3];
				}
				tex = _factory.AssetLoader.TextureBuilder.CreateTexture<TexelRgba32>(MemoryMarshal.Cast<byte, TexelRgba32>(tinted.AsSpan()), new XYPair<int>(tw, th), isLinearColorspace: false, !alpha || AlphaMips, ("tint " + m.Albedo.Path).AsSpan());
				_alphaTex.Add(tex);   // per material, freed with the map / on the full-size swap like the alpha copies
				_tintedTextures++;
			}
			else if (alpha || !_texCache.TryGetValue(m.Albedo, out tex))
			{
				ReadOnlySpan<TexelRgba32> texels = MemoryMarshal.Cast<byte, TexelRgba32>(rgba.AsSpan());
				tex = _factory.AssetLoader.TextureBuilder.CreateTexture<TexelRgba32>(texels, new XYPair<int>(w, h), isLinearColorspace: false, !alpha || AlphaMips, ("tex " + m.Albedo.Path).AsSpan());
				if (alpha)
				{
					_alphaTex.Add(tex);
				}
				else
				{
					_texCache[m.Albedo] = tex;
				}
			}
		}
		else
		{
			int rgb = ((int)(Math.Clamp(m.BaseColor.X, 0f, 1f) * 255f) << 16) | ((int)(Math.Clamp(m.BaseColor.Y, 0f, 1f) * 255f) << 8) | (int)(Math.Clamp(m.BaseColor.Z, 0f, 1f) * 255f);
			if (!_colorTexCache.TryGetValue(rgb, out tex))
			{
				tex = _factory.AssetLoader.TextureBuilder.CreateColorMap(ColorVect.FromRgb24(rgb), includeAlpha: false, ("col " + rgb.ToString("X6")).AsSpan());
				_colorTexCache[rgb] = tex;
			}
		}
		// matte: no metal, high roughness - the default roughness made concrete / paths flare white under the sun
		if (_ormMatte == null)
		{
			TextureCreationConfig ormCfg = new TextureCreationConfig
			{
				IsLinearColorspace = true,
				GenerateMipMaps = false,
				Name = "orm matte".AsSpan()
			};
			_ormMatte = _factory.AssetLoader.TextureBuilder.CreateOcclusionRoughnessMetallicMap(1f, 0.92f, 0f, in ormCfg);
		}
		Material mat = _factory.AssetLoader.MaterialBuilder.CreateStandardMaterial(tex, null, _ormMatte.Value, null, null, null, alpha ? StandardMaterialAlphaMode.MaskOnly : null, false, ("mat " + m.Name).AsSpan());
		_matCache[m] = mat;
		return mat;
	}

	// Textured lighting: overcast sky ambient + a soft sun + a weak fill. T2R_EDITOR_TEXLIGHT="sun,fill,ambient" overrides for tuning.
	// the ambient (indirect light) is the backdrop colour x intensity: it used to be the dark editor grey 0x23262E, so every face
	// turned away from the sun drew near-black (house walls, trunks, cars). The game's MP maps are overcast: light from the whole sky.
	private static readonly int SkyRgb = int.TryParse(Environment.GetEnvironmentVariable("T2R_EDITOR_SKY") ?? "", System.Globalization.NumberStyles.HexNumber, null, out int sky) ? sky : 0xB7BEC6;
	private static readonly float[] TexLight = ParseTexLight();
	private static float SunBrightness => TexLight[0];
	private static float FillBrightness => TexLight[1];
	private static float AmbientIntensity => TexLight[2];

	private static float[] ParseTexLight()
	{
		float[] v = { 0.4f, 0f, 3.5f };   // TinyFFR: sun brightness 1 = 125,000 lux, sky brightness b = 10,000 b^2 lux: overcast = sky ~ sun
		string? env = Environment.GetEnvironmentVariable("T2R_EDITOR_TEXLIGHT");
		if (!string.IsNullOrEmpty(env))
		{
			string[] parts = env.Split(',');
			for (int i = 0; i < parts.Length && i < 3; i++)
			{
				if (float.TryParse(parts[i], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float f))
				{
					v[i] = f;
				}
			}
		}
		return v;
	}

	/// <summary>Textured modes: a sun (no shadows) + ambient so the standard materials read as shapes; the grey Shaded / Wireframe modes draw without them.</summary>
	private void UpdateTexturedLighting()
	{
		bool want = DrawMode >= SceneDrawMode.Textured;
		try
		{
			if (want && !_sunOn)
			{
				_sun ??= _factory.LightBuilder.CreateDirectionalLight(Direction.FromVector3PreNormalized(Vector3.Normalize(SunTravelDirection)),ColorVect.FromRgb24(0xFFF4E6), SunBrightness, false, false, "editor sun".AsSpan());
				_fill ??= _factory.LightBuilder.CreateDirectionalLight(Direction.FromVector3PreNormalized(Vector3.Normalize(new Vector3(0.45f, -0.35f, 0.6f))),ColorVect.FromRgb24(0xC8D4E6), FillBrightness, false, false, "editor fill".AsSpan());
				_scene.Add(_sun.Value);
				_scene.Add(_fill.Value);
				_scene.SetBackdrop(ColorVect.FromRgb24(SkyRgb), AmbientIntensity);
				_sunOn = true;
			}
			else if (!want && _sunOn)
			{
				_scene.Remove(_sun!.Value);
				_scene.Remove(_fill!.Value);
				_scene.SetBackdropWithoutIndirectLighting(ColorVect.FromRgb24(2303534));
				_sunOn = false;
			}
		}
		catch (Exception ex)
		{
			Log.Warn("draw mode lighting: " + ex.Message);
		}
		SyncRuntimeLights();
	}

	/// <summary>Map closed: textures / materials of the old level go.</summary>
	private void ResetDrawModeCaches()
	{
		ResetLitCaches();
		ResetFullTex();
		_drawQueue.Clear();
		_drawTotal = 0;
		_drawDone = 0;
		_instMat.Clear();
		_deadInstances.Clear();
		_oldParts.Clear();   // their meshes are still in _mapMeshes: disposed by the caller
		foreach (Material m in _matCache.Values)
		{
			try { m.Dispose(); } catch { }
		}
		_matCache.Clear();
		foreach (Texture t in _texCache.Values)
		{
			try { t.Dispose(); } catch { }
		}
		_texCache.Clear();
		foreach (Texture t in _colorTexCache.Values)
		{
			try { t.Dispose(); } catch { }
		}
		_colorTexCache.Clear();
		foreach (Texture t in _alphaTex)
		{
			try { t.Dispose(); } catch { }
		}
		_alphaTex.Clear();
		_tintedTextures = 0;
		LayerBlend.Reset();
		if (_ormMatte != null)
		{
			try { _ormMatte.Value.Dispose(); } catch { }
			_ormMatte = null;
		}
	}

	/// <summary>Selection / filter colour on a textured instance: the default material shows the colour, the base colour puts the texture back.</summary>
	private bool ColorTexturedInstance(ModelInstance inst, ColorVect color)
	{
		if (!_instMat.TryGetValue(inst, out Material pm))
		{
			return false;
		}
		if (color.Equals(MapDefaultColor))
		{
			inst.SetMaterial(pm);
		}
		else
		{
			inst.SetMaterial(_factory.AssetLoader.MaterialBuilder.DefaultMaterial);
			inst.SetDefaultMaterialShadingStyle(DefaultMaterialShadingStyle.Plain3D);
			inst.SetDefaultMaterialBaseColor(color);
		}
		return true;
	}
}
