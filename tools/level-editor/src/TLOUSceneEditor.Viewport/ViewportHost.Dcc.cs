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

/// <summary>
/// DCC bridge preview layer (DCC-BRIDGE-PLAN.md): what a Blender / Max / C4D file brings into the open map, drawn on its own instances (never level
/// items: nothing in the level lists, picking or the geometry pipeline changes, and a live-link re-import just replaces this layer).
/// Colours: blockout / custom render = its glTF base colour (light grey when white), collision red wireframe, cover green, climb orange, game art yellow;
/// cover / climb edges as lines (cover green, climb orange) at the top outline.
/// </summary>
public sealed partial class ViewportHost
{
	private readonly List<ModelInstance> _dccInst = new List<ModelInstance>();
	private readonly List<Mesh> _dccMeshes = new List<Mesh>();
	private readonly List<ScenePrimitive> _dccPrims = new List<ScenePrimitive>();
	private bool _dccVisible = true;

	public int DccPreviewParts { get; private set; }
	public long DccPreviewTriangles { get; private set; }
	public bool DccPreviewVisible => _dccVisible;

	private static readonly PrimitivePaintbrush DccCoverBrush = new PrimitivePaintbrush(ColorVect.FromRgb24(0x3CDC5A), null, null);
	private static readonly PrimitivePaintbrush DccClimbBrush = new PrimitivePaintbrush(ColorVect.FromRgb24(0xFF9A2E), null, null);

	private static ColorVect DccColor(DccImportResult.Part p, Vector4? own = null)
	{
		switch (p.Role)
		{
		case DccNames.Role.Collision: return ColorVect.FromRgb24(0xFF3030);
		case DccNames.Role.Cover: return ColorVect.FromRgb24(0x3CDC5A);
		case DccNames.Role.Climb: return ColorVect.FromRgb24(0xFF9A2E);
		case DccNames.Role.Art: return ColorVect.FromRgb24(0xF2D649);
		}
		Vector4 c = own ?? p.Color;
		if (c.X > 0.97f && c.Y > 0.97f && c.Z > 0.97f)
		{
			return ColorVect.FromRgb24(0xB8C0CC);
		}
		// glTF base colours are linear: back to sRGB for the default material's colour
		static float S(float x) => x <= 0.0031308f ? x * 12.92f : 1.055f * MathF.Pow(Math.Clamp(x, 0f, 1f), 1f / 2.4f) - 0.055f;
		return new ColorVect(S(c.X), S(c.Y), S(c.Z));
	}

	private readonly Dictionary<ModelInstance, DccImportResult.Sub> _dccSub = new Dictionary<ModelInstance, DccImportResult.Sub>();
	private readonly Dictionary<DccImportResult.Sub, Material> _dccMat = new Dictionary<DccImportResult.Sub, Material>();
	private readonly Dictionary<DccTexture, Texture> _dccGpuTex = new Dictionary<DccTexture, Texture>();

	/// <summary>Triangles of a part (or of one of its materials) in pieces small enough for one mesh, with the texture coordinates of the colour picture.</summary>
	private IEnumerable<(MeshData, DccImportResult.Sub?)> DccChunks(DccImportResult.Part p, DccImportResult.Sub? s)
	{
		int max = Math.Clamp(_settings.MaxMeshChunkVertices, 3000, MeshBuilding.MaxVerticesPerUpload) - 3, at = s?.Start ?? 0, end = at + (s?.Count ?? p.Idx.Count);
		float[]? xf = s?.Mat?.Base?.Matrix();
		List<Vector2> from = s?.Mat?.Base?.Uv == 1 ? p.Uvs1 : p.Uvs;
		while (at + 2 < end)
		{
			MeshData md = new MeshData { Name = p.Name, Vertices = new List<Vector3>(), Indices = new List<int>(), UVs = new List<Vector2>() };
			Dictionary<int, int> map = new Dictionary<int, int>();
			for (; at + 2 < end && md.Vertices.Count < max; at += 3)
			{
				for (int k = 0; k < 3; k++)
				{
					int i = p.Idx[at + k];
					if (!map.TryGetValue(i, out int j))
					{
						map[i] = j = md.Vertices.Count;
						md.Vertices.Add(p.Verts[i]);
						Vector2 u = i < from.Count ? from[i] : Vector2.Zero;
						md.UVs.Add(xf == null ? u : new Vector2(xf[0] * u.X + xf[1] * u.Y + xf[2], xf[3] * u.X + xf[4] * u.Y + xf[5]));
					}
					md.Indices.Add(j);
				}
			}
			yield return (md, s);
		}
	}

	/// <summary>Imported models in the Textured modes: their own pictures. Called when the mode changes and when a picture is unpacked.</summary>
	private void ApplyDccMaterials()
	{
		foreach (KeyValuePair<ModelInstance, DccImportResult.Sub> e in _dccSub)
		{
			DccImportResult.Sub s = e.Value;
			if (s.Tex == null)
			{
				continue;
			}
			try
			{
				if (DrawMode < SceneDrawMode.Textured)
				{
					e.Key.SetMaterial(_factory.AssetLoader.MaterialBuilder.DefaultMaterial);
					e.Key.Shade(DefaultMaterialShadingStyle.Plain3D);
					e.Key.Paint(DccColor(_dccPart[e.Key], s.Color));
					continue;
				}
				if (!s.Tex.Ready)
				{
					System.Windows.Threading.Dispatcher ui = System.Windows.Application.Current.Dispatcher;
					s.Tex.WhenReady(() => ui.BeginInvoke(() =>
					{
						if (!_disposedForAsync)
						{
							ApplyDccMaterials();
						}
					}));
					continue;
				}
				if (s.Tex.Rgba == null)
				{
					continue;
				}
				if (!_dccMat.TryGetValue(s, out Material mat))
				{
					bool tint = s.Color.X < 0.99f || s.Color.Y < 0.99f || s.Color.Z < 0.99f;
					if (!_dccGpuTex.TryGetValue(s.Tex, out Texture tex) || tint)
					{
						byte[] px = s.Tex.Rgba;
						if (tint)
						{
							px = (byte[])px.Clone();
							for (int i = 0; i + 3 < px.Length; i += 4)
							{
								px[i] = (byte)(px[i] * MathF.Pow(Math.Clamp(s.Color.X, 0f, 1f), 1f / 2.2f));
								px[i + 1] = (byte)(px[i + 1] * MathF.Pow(Math.Clamp(s.Color.Y, 0f, 1f), 1f / 2.2f));
								px[i + 2] = (byte)(px[i + 2] * MathF.Pow(Math.Clamp(s.Color.Z, 0f, 1f), 1f / 2.2f));
							}
						}
						tex = _factory.AssetLoader.TextureBuilder.CreateTexture<TexelRgba32>(MemoryMarshal.Cast<byte, TexelRgba32>(px.AsSpan()), new XYPair<int>(s.Tex.Width, s.Tex.Height), isLinearColorspace: false, true, "dcc".AsSpan());
						_dccGpuTex[tint ? new DccTexture("tint", Array.Empty<byte>(), 0) : s.Tex] = tex;
					}
					if (_projectOrm == null)
					{
						TextureCreationConfig cfg = new TextureCreationConfig { IsLinearColorspace = true, GenerateMipMaps = false, Name = "project orm".AsSpan() };
						_projectOrm = _factory.AssetLoader.TextureBuilder.CreateOcclusionRoughnessMetallicMap(1f, 0.92f, 0f, in cfg);
					}
					_dccMat[s] = mat = _factory.AssetLoader.MaterialBuilder.CreateStandardMaterial(tex, null, _projectOrm.Value, null, null, null, s.Cut ? StandardMaterialAlphaMode.MaskOnly : null, false, "dcc".AsSpan());
				}
				e.Key.SetMaterial(mat);
			}
			catch (Exception ex)
			{
				Log.Warn("DCC preview material: " + ex.Message);
			}
		}
	}

	public int DccTexturedMaterials => _dccMat.Count;

	/// <summary>Replaces the preview layer with `r` (null clears it). UI thread.</summary>
	public void SetDccPreview(DccImportResult? r)
	{
		ClearDccPreview();
		if (r == null || _factory == null || _scene == null)
		{
			return;
		}
		_dccArt.AddRange(r.Parts.Where(p => p.Role == DccNames.Role.Art && p.Art.Length > 0));
		foreach (DccImportResult.Part p in r.Parts)
		{
			if (p.Verts.Count < 3 || p.Idx.Count < 3)
			{
				continue;
			}
			bool wire = p.Role == DccNames.Role.Collision, own = p.Role is DccNames.Role.Render or DccNames.Role.NoCol && p.Subs.Count > 0;
			List<(Mesh Mesh, DccImportResult.Sub? Sub)> meshes = new List<(Mesh, DccImportResult.Sub?)>();
			try
			{
				foreach ((MeshData md, DccImportResult.Sub? sub) in own ? p.Subs.SelectMany(x => DccChunks(p, x)) : DccChunks(p, null))
				{
					meshes.AddRange(MeshBuilding.BuildMergedMeshChunks(_factory, new[] { md }, "dcc " + p.Name, _settings.MaxMeshChunkVertices, null, wire, keep: true).Select(m => (m, sub)));
				}
			}
			catch (Exception ex)
			{
				Log.Warn($"DCC preview: '{p.Name}' skipped: {ex.Message}");
				continue;
			}
			foreach ((Mesh m, DccImportResult.Sub? sub) in meshes)
			{
				ColorVect col = DccColor(p, sub?.Color);
				_dccMeshes.Add(m);
				ModelInstance inst = _factory.ObjectBuilder.CreateModelInstance(m, null, null, null, null, ("dcc " + p.Name).AsSpan());
				inst.Shade(wire ? DefaultMaterialShadingStyle.Wireframe : DefaultMaterialShadingStyle.Plain3D);
				inst.Paint(col);
				Matrix4x4 id = Matrix4x4.Identity;
				inst.PlaceAt(in id);
				_dccInst.Add(inst);
				_dccPart[inst] = p;
				if (sub != null)
				{
					_dccSub[inst] = sub;
				}
				if (_dccVisible)
				{
					_scene.Add(inst);
				}
			}
			DccPreviewParts++;
			DccPreviewTriangles += p.Idx.Count / 3;
		}
		ApplyDccMaterials();
		foreach (DccImportResult.Edge e in r.Edges)
		{
			PrimitivePaintbrush pb = e.Kind == "climb" ? DccClimbBrush : DccCoverBrush;
			int n = e.Pts.Count;
			for (int i = 0; i < (e.Closed ? n : n - 1); i++)
			{
				Vector3 a = e.Pts[i] + new Vector3(0, 0.02f, 0), b = e.Pts[(i + 1) % n] + new Vector3(0, 0.02f, 0);
				_dccPrims.Add(_scene.MirrorLine(new BoundedRay(new Location(a.X, a.Y, a.Z), new Location(b.X, b.Y, b.Z)), in pb, 0.006f, includeEndpoints: false, constantScreenSize: true));
			}
		}
		if (!_dccVisible)
		{
			foreach (ScenePrimitive sp in _dccPrims) sp.Dispose();
			_dccPrims.Clear();
		}
	}

	public void ClearDccPreview()
	{
		foreach (ModelInstance i in _dccInst)
		{
			if (_dccVisible)
			{
				_scene.Remove(i);
			}
			i.Dispose();
		}
		_dccInst.Clear();
		_dccPart.Clear();
		_dccSub.Clear();
		foreach (Material m in _dccMat.Values)
		{
			m.Dispose();
		}
		_dccMat.Clear();
		foreach (Texture t in _dccGpuTex.Values)
		{
			t.Dispose();
		}
		_dccGpuTex.Clear();
		_dccArt.Clear();
		_dccLit.Clear();
		foreach (Mesh m in _dccMeshes)
		{
			m.Dispose();
		}
		_dccMeshes.Clear();
		foreach (ScenePrimitive p in _dccPrims)
		{
			p.Dispose();
		}
		_dccPrims.Clear();
		DccPreviewParts = 0;
		DccPreviewTriangles = 0;
	}

	/// <summary>Shows / hides the mesh part of the preview (edge lines are rebuilt by the next SetDccPreview).</summary>
	public void SetDccPreviewVisible(bool on)
	{
		if (on == _dccVisible || _scene == null)
		{
			return;
		}
		_dccVisible = on;
		foreach (ModelInstance i in _dccInst)
		{
			if (on) _scene.Add(i);
			else _scene.Remove(i);
		}
		if (!on)
		{
			foreach (ScenePrimitive p in _dccPrims) p.Dispose();
			_dccPrims.Clear();
		}
	}

	/// <summary>Level stems with collision loaded (DCC export of collision).</summary>
	public IReadOnlyList<string> DccCollisionLevels => _collisionTris.Keys.ToList();

	/// <summary>Non-player collision (foliage / water) of a level, when loaded.</summary>
	public (float[] Tris, int Count)? OtherCollisionOf(string level) => _otherTris.TryGetValue(level, out var o) ? o : null;
}
