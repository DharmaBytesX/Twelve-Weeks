using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Egodystonic.TinyFFR;
using Egodystonic.TinyFFR.Assets.Materials;
using Egodystonic.TinyFFR.Assets.Meshes;
using Egodystonic.TinyFFR.World;
using TLOUSceneEditor.Core;

namespace TLOUSceneEditor.Viewport;

/// <summary>Textured + Lighting draw mode: the level's baked lightmap (game texture dict) combined with the albedo on the CPU
/// (LightmapBaker) into one texture per level pak, drawn unlit on the per-placement atlas UV. Draw items without an atlas chart
/// (props lit per vertex in game) keep the Textured look with the editor sun turned to the bake's sun direction.</summary>
public sealed partial class ViewportHost
{
	private sealed class LitPak
	{
		public string Source = "";
		public LevelLightmap? Lightmap;
		public LightmapBaker.Result? Bake;
		public Texture? Tex;
		public Material? Mat;
		public Texture? ShadeTex;
		public Material? ShadeMat;
		public string Status = "";
	}

	private readonly Dictionary<string, LitPak> _litPaks = new Dictionary<string, LitPak>(StringComparer.OrdinalIgnoreCase);
	private readonly Dictionary<MapItem, (LitPak Pak, Dictionary<MeshData, Vector2[]> Uv)> _litItems = new Dictionary<MapItem, (LitPak, Dictionary<MeshData, Vector2[]>)>();
	private readonly List<Mesh> _litItemMeshes = new List<Mesh>();
	private readonly List<Mesh> _oldLitMeshes = new List<Mesh>();
	private Task? _litPrep;
	private bool _litGpuReady;
	private Vector3? _sunTowardOverride;

	/// <summary>Level geometry source name (MapItem.Source = file name) to the full pak path it was read from.</summary>
	/// <summary>Runtime lights of the open map's level paks (LIGHT_TABLE_1), baked into the atlas and drawn as engine lights for the rest.</summary>
	private List<RuntimeLight> _litLights = new List<RuntimeLight>();
	private readonly List<SpotLight> _rtSpots = new List<SpotLight>();
	private readonly List<PointLight> _rtPoints = new List<PointLight>();
	private bool _rtLightsOn;

	private readonly Dictionary<string, string> _sourcePaths = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

	/// <summary>True while the lightmaps are being read / baked (before the mesh rebuild starts).</summary>
	public bool LitPreparing => _litPrep != null && !_litPrep.IsCompleted;

	/// <summary>One-line state of the last Textured + Lighting preparation (status bar / log).</summary>
	public string LitStatus { get; private set; } = "";

	private void StartLitPrep()
	{
		_litItems.Clear();
		_litGpuReady = false;
		List<MapItem> items = _mapItems.ToList();
		string main = _settings.GameDirectoryMain;
		LitStatus = "reading lightmaps…";
		_litPrep = Task.Run(() => PrepareLit(items, main));
	}

	private void PrepareLit(List<MapItem> items, string gameMain)
	{
		try
		{
			TextureDictionary.GameMainDir = gameMain;
			if (!TextureDictionary.EnsureIndex())
			{
				LitStatus = "game texture dicts not found (Tools > Set Game Directory)";
				return;
			}
			int baked = 0, charted = 0;
			List<IGrouping<string, MapItem>> groups = items.Where(i => i.Source.Length > 0).GroupBy(i => i.Source, StringComparer.OrdinalIgnoreCase).ToList();
			// pass 1: every level pak's lightmap + runtime lights (a light of one layer lights the geometry of the others)
			foreach (IGrouping<string, MapItem> g in groups)
			{
				if (!_litPaks.TryGetValue(g.Key, out LitPak? lp))
				{
					lp = new LitPak { Source = g.Key };
					try
					{
						string path = _sourcePaths.TryGetValue(g.Key, out string? full) ? full : g.Key;
						lp.Lightmap = System.IO.File.Exists(path) ? LevelLightmap.Load(path) : null;
						lp.Status = System.IO.File.Exists(path) ? "" : "geometry pak not found: " + path;
						lp.Status = lp.Lightmap?.Status ?? (lp.Status.Length > 0 ? lp.Status : "no lightmap");
					}
					catch (Exception ex)
					{
						lp.Status = "lightmap error: " + ex.Message;
					}
					lock (_litPaks)
					{
						_litPaks[g.Key] = lp;
					}
				}
			}
			List<RuntimeLight> lights = _litPaks.Values.Where(p => p.Lightmap != null).SelectMany(p => p.Lightmap!.Lights).ToList();
			_litLights = lights;
			Log.Info($"Textured + Lighting: {lights.Count} runtime light(s) in {_litPaks.Values.Count(p => p.Lightmap?.Lights.Count > 0)} pak(s)");
			// pass 2: bake the paks that have a lightmap, biggest atlas first: it fixes the exposure / sun the others reuse
			LightmapBaker.Shared? shared = null;
			foreach (IGrouping<string, MapItem> g in groups.OrderByDescending(g => (long)(_litPaks[g.Key].Lightmap?.Width ?? 0) * (_litPaks[g.Key].Lightmap?.Height ?? 0)))
			{
				LitPak lp = _litPaks[g.Key];
				if (lp.Lightmap == null || !lp.Lightmap.Ready)
				{
					Log.Info($"Textured + Lighting: {System.IO.Path.GetFileName(g.Key)}: {lp.Status}");
					continue;
				}
				List<LightmapBaker.Item> bakeItems = new List<LightmapBaker.Item>();
				Dictionary<MapItem, Dictionary<MeshData, Vector2[]>> uvs = new Dictionary<MapItem, Dictionary<MeshData, Vector2[]>>();
				foreach (MapItem it in g)
				{
					if (it.PlacementOffset <= 0) continue;
					Dictionary<long, Vector2[]> uv = lp.Lightmap.PlacementUv2(it.PlacementOffset);
					if (uv.Count == 0) continue;
					Dictionary<MeshData, Vector2[]> map = new Dictionary<MeshData, Vector2[]>();
					foreach (MeshData m in it.Meshes)
					{
						if (m.FileOffset > 0 && uv.TryGetValue(m.FileOffset, out Vector2[]? u) && u.Length == m.Vertices.Count && !UvBad(u, it, m))
						{
							map[m] = u;
							bakeItems.Add(new LightmapBaker.Item(it.BaseTransform, m, u));
						}
					}
					if (map.Count > 0)
					{
						uvs[it] = map;
						charted++;
					}
				}
				if (lp.Bake == null)
				{
					lp.Bake = LightmapBaker.Bake(lp.Lightmap, bakeItems, lights, shared);
					if (shared == null && lp.Bake != null && lp.Bake.Texels > 0)
					{
						shared = lp.Bake.Shared;
					}
					Log.Info($"Textured + Lighting: {System.IO.Path.GetFileName(g.Key)}: {lp.Lightmap.Status}, {lp.Bake?.Summary}");
				}
				if (lp.Bake == null || lp.Bake.Texels == 0)
				{
					continue;
				}
				baked++;
				lock (_litItems)
				{
					foreach (var kv in uvs)
					{
						_litItems[kv.Key] = (lp, kv.Value);
					}
				}
			}
			LitPak? main = _litPaks.Values.Where(p => p.Bake != null).OrderByDescending(p => p.Bake!.Texels).FirstOrDefault();
			if (main?.Bake != null)
			{
				_sunTowardOverride = main.Bake.SunDirection;
			}
			// full-res albedo for the two-pass draw (the level paks only carry 64x64 stubs)
			if (!LitBakedLook && baked > 0)
			{
				System.Diagnostics.Stopwatch fw = System.Diagnostics.Stopwatch.StartNew();
				List<MapTexture> texs;
				lock (_litItems)
				{
					texs = _litItems.SelectMany(kv => kv.Value.Uv.Keys).Select(m => m.Material?.Albedo).Where(t => t != null).Select(t => t!).Distinct().ToList();
				}
				int got = 0;
				Parallel.ForEach(texs, new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, Environment.ProcessorCount / 2) }, t =>
				{
					if (t.LoadFull(LitAlbedoCap)) System.Threading.Interlocked.Increment(ref got);
				});
				Log.Info($"Textured + Lighting: full-res albedo {got}/{texs.Count} texture(s) from the game dicts (cap {LitAlbedoCap}), {fw.Elapsed.TotalSeconds:0.0} s");
			}
			LitStatus = (baked > 0 ? $"{baked} lightmap(s), {charted} placement(s) with baked light" : "no baked lightmaps for this map (Textured look)") + $", {lights.Count} runtime light(s)";
		}
		catch (Exception ex)
		{
			LitStatus = "lightmap preparation failed: " + ex.Message;
			Log.Warn("Textured + Lighting: " + ex);
		}
	}

	/// <summary>GPU half (render thread): one texture + unlit material per baked level pak; the sun turned to the bake's direction.</summary>
	private void FinishLitGpu()
	{
		_litGpuReady = true;
		foreach (LitPak lp in _litPaks.Values)
		{
			if (lp.Bake == null || lp.Bake.Texels == 0 || lp.Mat != null)
			{
				continue;
			}
			try
			{
				ReadOnlySpan<TexelRgba32> texels = MemoryMarshal.Cast<byte, TexelRgba32>(lp.Bake.Rgba.AsSpan());
				// opaque standard material, black colour, the baked result as the emissive map (TinyFFR's lighting-ignoring material is drawn
				// see-through: no depth write, walls vanished). Alpha of an emissive texel = intensity (probed from CreateEmissiveTexel).
				TexelRgba32 probe = ITextureBuilder.CreateEmissiveTexel(new ColorVect(1f, 1f, 1f), LitEmissiveIntensity);
				byte ia = probe.A;
				if (!_litProbeLogged)
				{
					_litProbeLogged = true;
					TexelRgba32 half = ITextureBuilder.CreateEmissiveTexel(new ColorVect(0.5f, 0.5f, 0.5f), 1f);
					Log.Info($"Textured + Lighting: emissive texel probe (1,1,1)x{LitEmissiveIntensity} = {probe.R},{probe.G},{probe.B},{probe.A}; (0.5)x1 = {half.R},{half.G},{half.B},{half.A}");
				}
				byte[] em = (byte[])lp.Bake.Rgba.Clone();
				for (int k = 3; k < em.Length; k += 4) em[k] = ia;
				ReadOnlySpan<TexelRgba32> emt = MemoryMarshal.Cast<byte, TexelRgba32>(em.AsSpan());
				lp.Tex = _factory.AssetLoader.TextureBuilder.CreateTexture<TexelRgba32>(emt, new XYPair<int>(lp.Bake.Width, lp.Bake.Height), isLinearColorspace: false, true, ("lightmap " + System.IO.Path.GetFileName(lp.Source)).AsSpan());
				_litBlack ??= _factory.AssetLoader.TextureBuilder.CreateColorMap(new ColorVect(0f, 0f, 0f), false, "lit black".AsSpan());
				_litOrm ??= _factory.AssetLoader.TextureBuilder.CreateOcclusionRoughnessMetallicMap(0f, 1f, 0f, "lit orm".AsSpan());
				lp.Mat = _factory.AssetLoader.MaterialBuilder.CreateStandardMaterial(_litBlack.Value, null, _litOrm, null, lp.Tex, null, null, false, ("lit " + System.IO.Path.GetFileName(lp.Source)).AsSpan());
				if (lp.Bake.Shade.Length == lp.Bake.Rgba.Length)
				{
					ReadOnlySpan<TexelRgba32> sh = MemoryMarshal.Cast<byte, TexelRgba32>(lp.Bake.Shade.AsSpan());
					lp.ShadeTex = _factory.AssetLoader.TextureBuilder.CreateTexture<TexelRgba32>(sh, new XYPair<int>(lp.Bake.Width, lp.Bake.Height), isLinearColorspace: true, true, ("shade " + System.IO.Path.GetFileName(lp.Source)).AsSpan());
					lp.ShadeMat = _factory.AssetLoader.MaterialBuilder.CreateStandardMaterial(lp.ShadeTex.Value, null, _litOrm, null, null, null, StandardMaterialAlphaMode.FullBlending, false, ("shade " + System.IO.Path.GetFileName(lp.Source)).AsSpan());
				}
			}
			catch (Exception ex)
			{
				Log.Warn("Textured + Lighting: texture upload failed: " + ex.Message);
			}
		}
		if (_sunTowardOverride != null && _sunOn)
		{
			try
			{
				_scene.Remove(_sun!.Value);
				_scene.Remove(_fill!.Value);
				_sun.Value.Dispose();
				_sun = null;
				_sunOn = false;
				UpdateTexturedLighting();
			}
			catch (Exception ex)
			{
				Log.Warn("Textured + Lighting: sun update failed: " + ex.Message);
			}
		}
		CreateRuntimeLights();
		SyncRuntimeLights();
		Log.Info("Textured + Lighting: " + LitStatus);
	}

	/// <summary>Engine lights for the runtime lights (they light the props drawn with the standard material; the charted surfaces have
	/// them baked). Brightness = intensity x the runtime light scale x 4.</summary>
	private void CreateRuntimeLights()
	{
		if (_rtSpots.Count > 0 || _rtPoints.Count > 0 || _litLights.Count == 0)
		{
			return;
		}
		float scale = LightmapBaker.Params()[3] * 4f;
		int i = 0;
		foreach (RuntimeLight l in _litLights.Take(64))
		{
			try
			{
				Vector3 c = l.Color;
				float mx = Math.Max(c.X, Math.Max(c.Y, c.Z));
				ColorVect col = mx > 1e-4f ? new ColorVect(c.X / mx, c.Y / mx, c.Z / mx) : new ColorVect(1f, 1f, 1f);
				float bright = l.Intensity * mx * scale;
				string name = "runtime light " + i++;
				if (l.ConeHalfAngle < MathF.PI - 1e-3f)
				{
					float outer = Math.Min(l.ConeHalfAngle * 2f, MathF.PI * 0.99f);
					float inner = Math.Max(outer - 2f * Math.Max(l.ConePenumbra, 0.02f), 0.01f);
					_rtSpots.Add(_factory.LightBuilder.CreateSpotLight(new Location(l.Position.X, l.Position.Y, l.Position.Z), Direction.FromVector3PreNormalized(l.Direction), Angle.FromRadians(outer), Angle.FromRadians(inner), col, bright, l.Range, false, false, name.AsSpan()));
				}
				else
				{
					_rtPoints.Add(_factory.LightBuilder.CreatePointLight(new Location(l.Position.X, l.Position.Y, l.Position.Z), col, bright, l.Range, false, name.AsSpan()));
				}
			}
			catch (Exception ex)
			{
				Log.Warn("Textured + Lighting: runtime light failed: " + ex.Message);
				break;
			}
		}
	}

	/// <summary>Runtime lights are in the scene only in Textured + Lighting.</summary>
	private void SyncRuntimeLights()
	{
		bool want = DrawMode == SceneDrawMode.TexturedLit && _litGpuReady && (_rtSpots.Count > 0 || _rtPoints.Count > 0);
		if (want == _rtLightsOn)
		{
			return;
		}
		try
		{
			foreach (SpotLight s in _rtSpots) { if (want) _scene.Add(s); else _scene.Remove(s); }
			foreach (PointLight p in _rtPoints) { if (want) _scene.Add(p); else _scene.Remove(p); }
			_rtLightsOn = want;
		}
		catch (Exception ex)
		{
			Log.Warn("Textured + Lighting: runtime lights: " + ex.Message);
		}
	}

	private Vector3 SunTravelDirection => _sunTowardOverride != null && DrawMode == SceneDrawMode.TexturedLit ? -_sunTowardOverride.Value : Vector3.Normalize(new Vector3(-0.35f, -1f, -0.55f));

	private int _uvBadLogged;

	/// <summary>Atlas UVs must be finite and inside [0,1] (a bad decode would draw the submesh nowhere); bad ones keep the Textured look.</summary>
	private bool UvBad(Vector2[] u, MapItem it, MeshData m)
	{
		int bad = 0;
		foreach (Vector2 v in u)
		{
			if (!float.IsFinite(v.X) || !float.IsFinite(v.Y) || v.X < -0.01f || v.X > 1.01f || v.Y < -0.01f || v.Y > 1.01f) bad++;
		}
		if (bad > 0 && _uvBadLogged++ < 20)
		{
			Log.Info($"Textured + Lighting: {it.Name} / {m.Name}: {bad}/{u.Length} atlas UV(s) outside [0,1] (e.g. {u.FirstOrDefault(v => !float.IsFinite(v.X) || v.X < -0.01f || v.X > 1.01f || v.Y < -0.01f || v.Y > 1.01f)}) - drawn Textured");
		}
		return bad > 0;
	}

	private Texture? _litBlack, _litOrm;
	private readonly Dictionary<MapMaterial, Material> _litAlbedoMats = new Dictionary<MapMaterial, Material>();
	private readonly List<Texture> _litAlbedoTex = new List<Texture>();

	/// <summary>T2R_EDITOR_LMMODE=bake: old one-texture look (albedo baked at lightmap resolution). Default: two passes, full-res albedo.</summary>
	/// <summary>Largest full-res albedo side kept (T2R_EDITOR_LMALBEDO, default 512).</summary>
	private static readonly int LitAlbedoCap = int.TryParse(Environment.GetEnvironmentVariable("T2R_EDITOR_LMALBEDO"), out int lac) && lac >= 64 ? lac : 512;

	private static readonly bool LitBakedLook = Environment.GetEnvironmentVariable("T2R_EDITOR_LMMODE") == "bake";

	/// <summary>Albedo pass material: opaque, black colour, the full-res albedo as emissive (unlit) at ShadeMax x the emissive level;
	/// the shade layer darkens it to albedo x baked light.</summary>
	private Material? LitAlbedoMaterial(MapMaterial? m)
	{
		if (m != null && _litAlbedoMats.TryGetValue(m, out Material known))
		{
			return known;
		}
		byte ia = ITextureBuilder.CreateEmissiveTexel(new ColorVect(1f, 1f, 1f), LitEmissiveIntensity * LightmapBaker.ShadeMax).A;
		bool missing = m?.Albedo?.Path != null && m.Albedo.Path.Contains("default-missing", StringComparison.OrdinalIgnoreCase);
		byte[]? rgba = m == null || missing ? null : m.Albedo?.Rgba();
		int w = 1, h = 1;
		byte[] em;
		if (!missing && m?.Albedo?.Full != null)
		{
			w = m.Albedo.FullW; h = m.Albedo.FullH;
			em = (byte[])m.Albedo.Full.Clone();
		}
		else if (rgba != null && m!.Albedo != null)
		{
			w = m.Albedo.Width; h = m.Albedo.Height;
			em = (byte[])rgba.Clone();
		}
		else
		{
			Vector3 c = m?.BaseColor ?? new Vector3(0.5f);
			em = new byte[] { (byte)Math.Clamp(c.X * 255f, 0, 255), (byte)Math.Clamp(c.Y * 255f, 0, 255), (byte)Math.Clamp(c.Z * 255f, 0, 255), 255 };
			if (missing || m == null) em = new byte[] { 128, 128, 128, 255 };
		}
		for (int k = 3; k < em.Length; k += 4) em[k] = ia;
		ReadOnlySpan<TexelRgba32> t = MemoryMarshal.Cast<byte, TexelRgba32>(em.AsSpan());
		Texture tex = _factory.AssetLoader.TextureBuilder.CreateTexture<TexelRgba32>(t, new XYPair<int>(w, h), isLinearColorspace: false, true, ("lit albedo " + (m?.Albedo?.Path ?? "flat")).AsSpan());
		_litAlbedoTex.Add(tex);
		_litBlack ??= _factory.AssetLoader.TextureBuilder.CreateColorMap(new ColorVect(0f, 0f, 0f), false, "lit black".AsSpan());
		_litOrm ??= _factory.AssetLoader.TextureBuilder.CreateOcclusionRoughnessMetallicMap(0f, 1f, 0f, "lit orm".AsSpan());
		Material mat = _factory.AssetLoader.MaterialBuilder.CreateStandardMaterial(_litBlack.Value, null, _litOrm, null, tex, null, null, false, ("lit albedo " + (m?.Albedo?.Path ?? "flat")).AsSpan());
		if (m != null)
		{
			_litAlbedoMats[m] = mat;
		}
		return mat;
	}
	private bool _litProbeLogged;

	/// <summary>Emissive intensity of the baked surfaces (T2R_EDITOR_LMEMIT, default 0.02: alpha byte 5; 1 = white-out).</summary>
	private static readonly float LitEmissiveIntensity = float.TryParse(Environment.GetEnvironmentVariable("T2R_EDITOR_LMEMIT"), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float le) ? le : 0.02f;

	private static readonly string? LitTrace = Environment.GetEnvironmentVariable("T2R_EDITOR_LMTRACE");

	private static readonly bool LitFlipV = Environment.GetEnvironmentVariable("T2R_EDITOR_LMFLIPV") == "1";

	/// <summary>Item-own parts: lightmapped submeshes on their atlas UV with the pak's baked material, the rest textured.</summary>
	private List<MapPart>? BuildLitParts(MapItem it)
	{
		if (!_litItems.TryGetValue(it, out var lit) || lit.Pak.Mat == null)
		{
			return null;
		}
		List<MapPart> parts = new List<MapPart>();
		List<MeshData> litMeshes = new List<MeshData>();
		List<MeshData> rest = new List<MeshData>();
		Dictionary<MeshData, MeshData> origOf = new Dictionary<MeshData, MeshData>();
		foreach (MeshData m in it.Meshes)
		{
			if (lit.Uv.TryGetValue(m, out Vector2[]? uv))
			{
				List<Vector2> uvl = LitFlipV ? uv.Select(v => new Vector2(v.X, 1f - v.Y)).ToList() : uv.ToList();
				MeshData clone = new MeshData { Name = m.Name, FileOffset = m.FileOffset, Vertices = m.Vertices, Indices = m.Indices, UVs = uvl, HdrMin = m.HdrMin, HdrMax = m.HdrMax };
				origOf[clone] = m;
				litMeshes.Add(clone);
			}
			else
			{
				rest.Add(m);
			}
		}
		bool twoPass = !LitBakedLook && lit.Pak.ShadeMat != null;
		if (twoPass)
		{
			// alpha-tested (leaves, fences) keep the Textured look: a blended black layer would darken their cut-out parts
			List<MeshData> cut = litMeshes.Where(c => origOf[c].Material?.AlphaTested == true).ToList();
			if (cut.Count > 0)
			{
				HashSet<MeshData> cs = new HashSet<MeshData>(cut);
				litMeshes = litMeshes.Where(c => !cs.Contains(c)).ToList();
				rest.AddRange(cut.Select(c => origOf[c]));
			}
			// pass 1: full-res albedo on UV0, unlit
			foreach (IGrouping<MapMaterial?, MeshData> g in litMeshes.Select(c => origOf[c]).GroupBy(o => o.Material))
			{
				Material? am = LitAlbedoMaterial(g.Key);
				foreach (Mesh mesh in MeshBuilding.BuildMergedMeshChunks(_factory, g, it.Name + " albedo", _settings.MaxMeshChunkVertices))
				{
					parts.Add(new MapPart(mesh, am));
				}
			}
		}
		List<Mesh> litChunks = MeshBuilding.BuildMergedMeshChunks(_factory, litMeshes, it.Name + " lit", _settings.MaxMeshChunkVertices);
		foreach (Mesh mesh in litChunks)
		{
			// pass 2 (two-pass): the shade layer on UV2, blended over the albedo; baked look: the one combined texture
			parts.Add(new MapPart(mesh, twoPass ? lit.Pak.ShadeMat : lit.Pak.Mat));
		}
		if (LitTrace != null && (litChunks.Count == 0 || it.Name.Contains(LitTrace, StringComparison.OrdinalIgnoreCase)))
		{
			Log.Info($"lit trace: {it.Name} src {it.Source} lit {litMeshes.Count} ({string.Join(",", litMeshes.Select(m => m.Name.Split('|').Last()))}) chunks {litChunks.Count}, rest {rest.Count} ({string.Join(",", rest.Select(m => m.Name.Split('|').Last()))}) pos {it.Transform.Translation}");
		}
		if (rest.Count > 0)
		{
			foreach (IGrouping<MapMaterial?, MeshData> g in rest.GroupBy(m => m.Material))
			{
				Material? mat = g.Key == null ? null : MaterialFor(g.Key);
				foreach (Mesh mesh in MeshBuilding.BuildMergedMeshChunks(_factory, g, it.Name, _settings.MaxMeshChunkVertices, null, false, IsFoliage(g.Key)))
				{
					parts.Add(new MapPart(mesh, mat));
				}
			}
		}
		foreach (MapPart p in parts)
		{
			_litItemMeshes.Add(p.Mesh);
			_mapMeshes.Add(p.Mesh);
		}
		return parts;
	}

	/// <summary>Mode change: the item-own lit meshes of the previous Textured + Lighting pass go once every item is rebuilt.</summary>
	private void RetireLitMeshesLater()
	{
		_oldLitMeshes.AddRange(_litItemMeshes);
		_litItemMeshes.Clear();
	}

	private void DisposeOldLitMeshes()
	{
		if (_oldLitMeshes.Count == 0)
		{
			return;
		}
		HashSet<Mesh> gone = new HashSet<Mesh>(_oldLitMeshes);
		_mapMeshes.RemoveAll(gone.Contains);
		foreach (Mesh m in gone)
		{
			try { m.Dispose(); } catch (Exception ex) { Log.Warn("draw mode: lit mesh dispose failed: " + ex.Message); }
		}
		_oldLitMeshes.Clear();
	}

	/// <summary>Map closed: baked lightmaps of the old level go.</summary>
	private void ResetLitCaches()
	{
		_litPrep = null;
		_litItems.Clear();
		_litItemMeshes.Clear();
		_oldLitMeshes.Clear();
		foreach (LitPak lp in _litPaks.Values)
		{
			try { lp.Mat?.Dispose(); } catch { }
			try { lp.Tex?.Dispose(); } catch { }
			try { lp.ShadeMat?.Dispose(); } catch { }
			try { lp.ShadeTex?.Dispose(); } catch { }
		}
		foreach (Material m in _litAlbedoMats.Values) { try { m.Dispose(); } catch { } }
		foreach (Texture t in _litAlbedoTex) { try { t.Dispose(); } catch { } }
		_litAlbedoMats.Clear();
		_litAlbedoTex.Clear();
		_litPaks.Clear();
		_sunTowardOverride = null;
		_litGpuReady = false;
		bool on = _rtLightsOn;
		foreach (SpotLight s in _rtSpots) { try { if (on) _scene.Remove(s); s.Dispose(); } catch { } }
		foreach (PointLight p in _rtPoints) { try { if (on) _scene.Remove(p); p.Dispose(); } catch { } }
		_rtSpots.Clear();
		_rtPoints.Clear();
		_rtLightsOn = false;
		_litLights = new List<RuntimeLight>();
	}
}
