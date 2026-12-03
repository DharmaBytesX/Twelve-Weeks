using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Runtime.InteropServices;
using Egodystonic.TinyFFR;
using Egodystonic.TinyFFR.Assets.Materials;
using Egodystonic.TinyFFR.World;
using TLOUSceneEditor.Core;

namespace TLOUSceneEditor.Viewport;

/// <summary>
/// Project materials in the scene view (editor preview only: the game keeps its own materials) and the pick under a drop. Textured modes draw
/// the real material; the unlit Shaded / Wireframe modes have no lights, so there the material's flat colour is used.
/// </summary>
public sealed partial class ViewportHost
{
	/// <summary>A material asset as the viewport needs it. Pixels = RGBA rows, already multiplied by the colour; null = plain colour.</summary>
	public sealed class ProjectMaterial
	{
		public string Id = "";
		public int Rgb = 0xC8C8C8;
		/// <summary>Flat colour for the unlit modes (the texture's average x colour).</summary>
		public int FlatRgb = 0xC8C8C8;
		public byte[]? Pixels;
		public int Width, Height;
		internal Material? Gpu;
	}

	private readonly Dictionary<Spawner, ProjectMaterial> _spawnerMat = new Dictionary<Spawner, ProjectMaterial>();
	private readonly Dictionary<MapItem, ProjectMaterial> _itemMat = new Dictionary<MapItem, ProjectMaterial>();
	private readonly Dictionary<string, (Vector3 Lo, Vector3 Hi)> _artBox = new Dictionary<string, (Vector3, Vector3)>(StringComparer.OrdinalIgnoreCase);
	private readonly HashSet<Spawner> _customMarkers = new HashSet<Spawner>();
	private Texture? _projectOrm;

	public ProjectMaterial? MaterialOf(Spawner s) => _spawnerMat.TryGetValue(s, out ProjectMaterial? m) ? m : null;

	public ProjectMaterial? MaterialOf(MapItem it) => _itemMat.TryGetValue(it, out ProjectMaterial? m) ? m : null;

	public IEnumerable<KeyValuePair<Spawner, ProjectMaterial>> SpawnerMaterials => _spawnerMat;

	public IEnumerable<KeyValuePair<MapItem, ProjectMaterial>> ItemMaterials => _itemMat;

	public void SetProjectMaterial(Spawner s, ProjectMaterial? m)
	{
		if (m == null)
		{
			_spawnerMat.Remove(s);
		}
		else
		{
			_spawnerMat[s] = m;
		}
		if (_markers.TryGetValue(s, out MarkerEntry e))
		{
			PaintMarker(s, e.Instance, MarkerColor(s));
		}
	}

	public void SetProjectMaterial(MapItem it, ProjectMaterial? m)
	{
		if (m == null)
		{
			if (_itemMat.Remove(it))
			{
				RequeueDrawMode();   // the level's own materials come back with a rebuild
			}
			return;
		}
		_itemMat[it] = m;
		PaintItem(it);
	}

	/// <summary>A new map: assignments of the old one are gone.</summary>
	public void ClearProjectMaterials()
	{
		_spawnerMat.Clear();
		_itemMat.Clear();
		_itemLit.Clear();
	}

	/// <summary>Draw mode changed / level meshes were rebuilt.</summary>
	public void ReapplyProjectMaterials()
	{
		ApplyDccMaterials();
		foreach (Spawner s in _spawnerMat.Keys.ToList())
		{
			if (_markers.TryGetValue(s, out MarkerEntry e))
			{
				PaintMarker(s, e.Instance, MarkerColor(s));
			}
		}
		foreach (MapItem it in _itemMat.Keys.ToList())
		{
			if (!_mapItems.Contains(it))
			{
				_itemMat.Remove(it);
				continue;
			}
			PaintItem(it);
		}
	}

	private void PaintItem(MapItem it)
	{
		if (!_itemMat.TryGetValue(it, out ProjectMaterial? m) || DrawMode == SceneDrawMode.Wireframe)
		{
			return;
		}
		bool sel = _mapSel.Contains(it);
		foreach (ModelInstance inst in it.Instances)
		{
			try
			{
				if (DrawMode >= SceneDrawMode.Textured)
				{
					Material g = GpuMaterial(m);
					_instMat[inst] = g;
					if (!sel)
					{
						inst.SetMaterial(g);
					}
				}
				else if (!sel)
				{
					inst.SetDefaultMaterialBaseColor(ColorVect.FromRgb24(m.FlatRgb));
				}
			}
			catch (Exception ex)
			{
				Log.Warn($"material on '{it.Name}': {ex.Message}");
			}
		}
	}

	/// <summary>The flat colour of a level item without selection / filter (SetMapItemColor's default).</summary>
	private ColorVect? ProjectFlatColor(MapItem it) => DrawMode == SceneDrawMode.Shaded && _itemMat.TryGetValue(it, out ProjectMaterial? m) ? ColorVect.FromRgb24(m.FlatRgb) : null;

	/// <summary>Every marker colour change goes through here: an object with a Project material keeps it unless it is filtered out.</summary>
	private void PaintMarker(Spawner s, ModelInstance inst, ColorVect color)
	{
		inst.NoteColor(color);
		bool filtered = _filterSpawners != null && !_filterSpawners.Contains(s);
		if (!filtered && _spawnerMat.TryGetValue(s, out ProjectMaterial? m))
		{
			if (DrawMode >= SceneDrawMode.Textured)
			{
				DropSkin(s);
				inst.SetMaterial(GpuMaterial(m));
				_customMarkers.Add(s);
				return;
			}
			if (!_highlighted.Contains(s))
			{
				color = ColorVect.FromRgb24(m.FlatRgb);
			}
		}
		else if (!filtered && SyncSkin(s))
		{
			inst.SetMaterial(GhostMaterial());   // the textured parts are drawn instead; the marker's own mesh stays for picking and the gizmo
			_customMarkers.Add(s);
			return;
		}
		DropSkin(s);
		if (_customMarkers.Remove(s))
		{
			inst.SetMaterial(_factory.AssetLoader.MaterialBuilder.DefaultMaterial);
			inst.Shade(DefaultMaterialShadingStyle.Plain3D);
		}
		inst.Paint(color);
	}

	private Material GpuMaterial(ProjectMaterial m)
	{
		if (m.Gpu.HasValue)
		{
			return m.Gpu.Value;
		}
		Texture tex;
		if (m.Pixels != null)
		{
			tex = _factory.AssetLoader.TextureBuilder.CreateTexture<TexelRgba32>(MemoryMarshal.Cast<byte, TexelRgba32>(m.Pixels.AsSpan()), new XYPair<int>(m.Width, m.Height), isLinearColorspace: false, true, ("project " + m.Id).AsSpan());
		}
		else
		{
			tex = _factory.AssetLoader.TextureBuilder.CreateColorMap(ColorVect.FromRgb24(m.Rgb), includeAlpha: false, ("project " + m.Id).AsSpan());
		}
		if (_projectOrm == null)
		{
			TextureCreationConfig ormCfg = new TextureCreationConfig { IsLinearColorspace = true, GenerateMipMaps = false, Name = "project orm".AsSpan() };
			_projectOrm = _factory.AssetLoader.TextureBuilder.CreateOcclusionRoughnessMetallicMap(1f, 0.92f, 0f, in ormCfg);   // its own: the map's one is freed with the map
		}
		m.Gpu = _factory.AssetLoader.MaterialBuilder.CreateStandardMaterial(tex, null, _projectOrm.Value, null, null, null, null, false, ("project " + m.Id).AsSpan());
		return m.Gpu.Value;
	}

	private void NoteArtBox(string art, Vector3 lo, Vector3 hi) => _artBox[art] = (lo, hi);

	/// <summary>What is under a drop: the nearest object (by its real box) or level item, whichever is in front.</summary>
	public (Spawner? Spawner, MapItem? Item) PickForDrop(int x, int y)
	{
		var (o, d) = RayFromSurface(x, y);
		float best = float.MaxValue;
		MapItem? item = RaycastMapItems(o, d, out float t, exactOnly: true);
		if (item != null)
		{
			best = t;
		}
		Spawner? hit = null;
		foreach (KeyValuePair<Spawner, MarkerEntry> kv in _markers)
		{
			Spawner s = kv.Key;
			if (IsSpawnerHidden(s))
			{
				continue;
			}
			(Vector3 Lo, Vector3 Hi) box = kv.Value.UsesArtGroupMesh && _artBox.TryGetValue(MapKit.PreviewArt(s), out var b) ? b : (new Vector3(-0.3f), new Vector3(0.3f));
			Quaternion inv = Quaternion.Conjugate(s.EffectiveRotationQuaternion);
			Vector3 sc = s.Scale * kv.Value.BaseScale;
			Vector3 lo = Vector3.Min(box.Lo * sc, box.Hi * sc) - new Vector3(0.02f), hi = Vector3.Max(box.Lo * sc, box.Hi * sc) + new Vector3(0.02f);
			Vector3 lo2 = Vector3.Transform(o - s.Position, inv), ld = Vector3.Transform(d, inv);
			if (RayBox(lo2, ld, lo, hi) is float tb && tb < best)
			{
				best = tb;
				hit = s;
			}
		}
		return hit != null ? (hit, null) : (null, item);
	}

	private static float? RayBox(Vector3 o, Vector3 d, Vector3 lo, Vector3 hi)
	{
		float t0 = 0f, t1 = float.MaxValue;
		for (int i = 0; i < 3; i++)
		{
			float di = i == 0 ? d.X : i == 1 ? d.Y : d.Z, oi = i == 0 ? o.X : i == 1 ? o.Y : o.Z;
			float li = i == 0 ? lo.X : i == 1 ? lo.Y : lo.Z, hii = i == 0 ? hi.X : i == 1 ? hi.Y : hi.Z;
			if (MathF.Abs(di) < 1e-8f)
			{
				if (oi < li || oi > hii)
				{
					return null;
				}
				continue;
			}
			float a = (li - oi) / di, b = (hii - oi) / di;
			t0 = MathF.Max(t0, MathF.Min(a, b));
			t1 = MathF.Min(t1, MathF.Max(a, b));
			if (t0 > t1)
			{
				return null;
			}
		}
		return t0;
	}

	/// <summary>An art group's files changed (a level prefab was cut again): drop the cached mesh and load it once more.</summary>
	public void ReloadArt(string art)
	{
		_artGroupMeshCache.Remove(art);
		_artSkins.Remove(art, out ArtSkin? oldSkin);
		foreach (Spawner s in _markers.Keys.Where(k => string.Equals(MapKit.PreviewArt(k), art, StringComparison.OrdinalIgnoreCase)).ToList())
		{
			OnSpawnerChanged(s);
		}
		oldSkin?.DisposeMeshes();
	}
}
