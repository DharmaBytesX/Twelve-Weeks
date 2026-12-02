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

/// <summary>
/// Objects (props, placed prefabs) with their game materials in the Textured modes. A marker is one merged mesh with one material, so its
/// textured look is a set of extra instances, one per material, that follow the marker; the marker's own mesh turns invisible (every pixel is
/// cut out) and stays for picking and the gizmo. Selected objects keep their textures and get an orange box.
/// </summary>
public sealed partial class ViewportHost
{
	private sealed class ArtSkin
	{
		public List<MeshData> Data = new List<MeshData>();
		public List<(Mesh Mesh, MapMaterial? Mat)>? Parts;
		public Task? Tex;
		public bool Ready, Failed;

		public void DisposeMeshes()
		{
			foreach (var (m, _) in Parts ?? new List<(Mesh, MapMaterial?)>())
			{
				try { m.Dispose(); } catch { }
			}
			Parts = null;
		}
	}

	private sealed class Skin
	{
		public string Art = "";
		public List<(ModelInstance Inst, MapMaterial? Mat)> Parts = new List<(ModelInstance, MapMaterial?)>();
	}

	private readonly Dictionary<string, ArtSkin> _artSkins = new Dictionary<string, ArtSkin>(StringComparer.OrdinalIgnoreCase);
	private readonly Dictionary<Spawner, Skin> _skins = new Dictionary<Spawner, Skin>();
	private readonly List<ScenePrimitive> _skinBoxes = new List<ScenePrimitive>();
	private Material? _ghost;
	private long _skinTexBytes;

	private const long SkinTexBudget = 192L << 20;

	/// <summary>Worker side of an art load: placeholder materials take the real one by id (a level prefab also reads the paks that hold them),
	/// and textures that only the game's texture dicts have are filled in.</summary>
	private static void ResolveArtMaterials(string art, List<MeshData> meshes, string gameMain)
	{
		try
		{
			List<MeshData> open = meshes.Where(m => m.Material is { IsPlaceholder: true } && m.MaterialId != 0).ToList();
			if (open.Count > 0)
			{
				if (LevelPrefabs.IsArt(art))
				{
					MaterialIndex.LoadPaksFor(open.Select(m => m.MaterialId).Where(i => !MapMaterial.ById.ContainsKey(i)).ToList(), gameMain);
				}
				foreach (MeshData m in open)
				{
					if (MapMaterial.ById.TryGetValue(m.MaterialId, out MapMaterial? real) && real != m.Material)
					{
						m.PakMaterial ??= m.Material;
						m.Material = real;
					}
				}
			}
			if (string.IsNullOrEmpty(gameMain))
			{
				return;
			}
			TextureDictionary.GameMainDir ??= gameMain;
			if (!TextureDictionary.EnsureIndex())
			{
				return;
			}
			foreach (MapMaterial m in meshes.Select(x => x.Material).Where(x => x != null).Select(x => x!).Distinct())
			{
				if (m.Slots == null)
				{
					continue;
				}
				m.Albedo ??= DictSlot(m.Slots, s => s.Contains("BaseColor") && s.EndsWith("Map"), "g_tNdFetchBaseColor01Map");
				if (m.AlphaTested)
				{
					m.Opacity ??= DictSlot(m.Slots, s => s.Contains("Transparency") || s.Contains("Opacity") || s.Contains("Alpha"), null);
				}
			}
		}
		catch (Exception ex)
		{
			Log.Warn($"materials of '{art}': {ex.Message}");
		}
	}

	private void NoteArtSkin(string art, List<MeshData> data)
	{
		if (data.Any(m => m.Material != null))
		{
			_artSkins[art] = new ArtSkin { Data = data };
		}
	}

	/// <summary>Makes the textured parts of an object if it should have them now. False = the marker draws itself.</summary>
	private bool SyncSkin(Spawner s)
	{
		if (DrawMode < SceneDrawMode.Textured || _stagePosed.ContainsKey(s) || _hiddenSpawners.Contains(s) || !_markers.TryGetValue(s, out MarkerEntry e) || !e.UsesArtGroupMesh)
		{
			return false;
		}
		string art = MapKit.PreviewArt(s);
		if (!_artSkins.TryGetValue(art, out ArtSkin? a) || a.Failed)
		{
			return false;
		}
		if (_skins.TryGetValue(s, out Skin? have))
		{
			if (string.Equals(have.Art, art, StringComparison.OrdinalIgnoreCase))
			{
				return true;
			}
			DropSkin(s);
		}
		if (!a.Ready)
		{
			LoadSkinTextures(art, a);
			return false;   // flat until they are read
		}
		try
		{
			a.Parts ??= BuildSkinParts(a, art);
			Skin k = new Skin { Art = art };
			_skins[s] = k;
			foreach (var (mesh, mm) in a.Parts)
			{
				Material? mat = mm != null ? MaterialFor(mm) : null;
				ModelInstance inst = _factory.ObjectBuilder.CreateModelInstance(mesh, mat, null, null, null, art.AsSpan());
				if (mat == null)
				{
					inst.SetDefaultMaterialShadingStyle(DefaultMaterialShadingStyle.Plain3D);
					inst.SetDefaultMaterialBaseColor(MapDefaultColor);
				}
				k.Parts.Add((inst, mm));
				_scene.Add(inst);
			}
			MoveSkin(s, e.Instance);
			return true;
		}
		catch (Exception ex)
		{
			Log.Warn($"textures of '{art}': {ex.Message}");
			a.Failed = true;
			DropSkin(s);
			return false;
		}
	}

	private List<(Mesh, MapMaterial?)> BuildSkinParts(ArtSkin a, string art)
	{
		List<MeshData> drawn = new List<MeshData>();
		foreach (MeshData m in a.Data)
		{
			if (LayerBlend.Parts(m) is List<MeshData> lp)
			{
				drawn.AddRange(lp);
			}
			else
			{
				drawn.Add(m);
			}
		}
		List<(Mesh, MapMaterial?)> r = new List<(Mesh, MapMaterial?)>();
		foreach (IGrouping<MapMaterial?, MeshData> g in drawn.GroupBy(m => m.Material))
		{
			foreach (Mesh mesh in MeshBuilding.BuildMergedMeshChunks(_factory, g, art, MeshBuilding.MaxVerticesPerUpload, null, false, IsFoliage(g.Key)))
			{
				r.Add((mesh, g.Key));
			}
		}
		return r;
	}

	private void LoadSkinTextures(string art, ArtSkin a)
	{
		if (a.Tex != null)
		{
			return;
		}
		int cap = LevelPrefabs.IsArt(art) ? 512 : 256;
		bool full = System.Threading.Interlocked.Read(ref _skinTexBytes) < SkinTexBudget;   // past the budget the paks' small copies are used
		System.Windows.Threading.Dispatcher ui = System.Windows.Application.Current.Dispatcher;
		a.Tex = Task.Run(() =>
		{
			if (full && TextureDictionary.EnsureIndex())
			{
				foreach (MapMaterial m in a.Data.SelectMany(d => (LayerBlend.Parts(d) ?? new List<MeshData> { d }).Select(x => x.Material)).Where(x => x != null).Select(x => x!).Distinct().ToList())
				{
					foreach (MapTexture? t in new[] { m.Albedo, m.AlphaTested ? m.Opacity : null })
					{
						if (t != null && t.Full == null && t.LoadFull(cap))
						{
							System.Threading.Interlocked.Add(ref _skinTexBytes, (long)t.FullW * t.FullH * 16 / 3);
						}
					}
				}
			}
		}).ContinueWith(_ => ui.BeginInvoke(() =>
		{
			a.Ready = true;
			if (_disposedForAsync)
			{
				return;
			}
			foreach (KeyValuePair<Spawner, MarkerEntry> kv in _markers.Where(kv => string.Equals(MapKit.PreviewArt(kv.Key), art, StringComparison.OrdinalIgnoreCase)).ToList())
			{
				PaintMarker(kv.Key, kv.Value.Instance, MarkerColor(kv.Key));
			}
			UpdateSkinBoxes();
		}));
	}

	public int TexturedParts(Spawner s) => _skins.TryGetValue(s, out Skin? k) ? k.Parts.Count : 0;

	private void MoveSkin(Spawner s, ModelInstance marker)
	{
		if (!_skins.TryGetValue(s, out Skin? k))
		{
			return;
		}
		Transform t = marker.Transform;
		foreach (var (inst, _) in k.Parts)
		{
			inst.SetTransform(t);
		}
		if (_highlighted.Contains(s))
		{
			UpdateSkinBoxes();
		}
	}

	private void DropSkin(Spawner s)
	{
		if (!_skins.Remove(s, out Skin? k))
		{
			return;
		}
		foreach (var (inst, _) in k.Parts)
		{
			try
			{
				_scene.Remove(inst);
				inst.Dispose();
			}
			catch (Exception ex)
			{
				Log.Warn("textured object: " + ex.Message);
			}
		}
	}

	private void DropAllSkins()
	{
		foreach (Spawner s in _skins.Keys.ToList())
		{
			DropSkin(s);
		}
		UpdateSkinBoxes();
	}

	/// <summary>The level's materials were replaced (full-size textures): the textured objects take the new ones before the old ones are freed.</summary>
	private void RemakeSkinMaterials()
	{
		foreach (Skin k in _skins.Values)
		{
			foreach (var (inst, mm) in k.Parts)
			{
				if (mm != null && MaterialFor(mm) is Material m)
				{
					inst.SetMaterial(m);
				}
			}
		}
	}

	/// <summary>A material that draws nothing: every pixel fails the alpha cut.</summary>
	private Material GhostMaterial()
	{
		if (_ghost == null)
		{
			TexelRgba32[] px = new TexelRgba32[16];
			Texture tex = _factory.AssetLoader.TextureBuilder.CreateTexture<TexelRgba32>(px, new XYPair<int>(4, 4), isLinearColorspace: false, false, "ghost".AsSpan());
			TextureCreationConfig cfg = new TextureCreationConfig { IsLinearColorspace = true, GenerateMipMaps = false, Name = "ghost orm".AsSpan() };
			Texture orm = _factory.AssetLoader.TextureBuilder.CreateOcclusionRoughnessMetallicMap(1f, 1f, 0f, in cfg);
			_ghost = _factory.AssetLoader.MaterialBuilder.CreateStandardMaterial(tex, null, orm, null, null, null, StandardMaterialAlphaMode.MaskOnly, false, "ghost".AsSpan());
		}
		return _ghost.Value;
	}

	private static readonly PrimitivePaintbrush SkinBoxBrush = new PrimitivePaintbrush(ColorVect.FromRgb24(0xFF6A00), null, null);

	/// <summary>The orange box of every selected textured object.</summary>
	private void UpdateSkinBoxes()
	{
		foreach (ScenePrimitive p in _skinBoxes)
		{
			p.Dispose();
		}
		_skinBoxes.Clear();
		foreach (Spawner s in _highlighted)
		{
			if (!_skins.ContainsKey(s) || !_markers.TryGetValue(s, out MarkerEntry e) || !_artBox.TryGetValue(MapKit.PreviewArt(s), out var b))
			{
				continue;
			}
			Location o = e.Instance.Position;
			Quaternion q = e.Instance.RotationQuaternion;
			Vect sc = e.Instance.Scaling;
			Vector3 At(int i)
			{
				Vector3 v = new Vector3((i & 1) != 0 ? b.Hi.X : b.Lo.X, (i & 2) != 0 ? b.Hi.Y : b.Lo.Y, (i & 4) != 0 ? b.Hi.Z : b.Lo.Z);
				return Vector3.Transform(v * new Vector3(sc.X, sc.Y, sc.Z), q) + new Vector3(o.X, o.Y, o.Z);
			}
			for (int i = 0; i < 8; i++)
			{
				foreach (int bit in new[] { 1, 2, 4 })
				{
					if ((i & bit) != 0)
					{
						continue;
					}
					Vector3 p0 = At(i), p1 = At(i | bit);
					if ((p1 - p0).LengthSquared() > 1e-8f)
					{
						_skinBoxes.Add(_scene.AddPrimitiveShape(new BoundedRay(new Location(p0.X, p0.Y, p0.Z), new Location(p1.X, p1.Y, p1.Z)), in SkinBoxBrush, 0.0025f, includeEndpoints: false, constantScreenSize: true));
					}
				}
			}
		}
	}
}
