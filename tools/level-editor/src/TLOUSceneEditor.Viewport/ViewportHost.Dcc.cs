using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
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

	private static ColorVect DccColor(DccImportResult.Part p)
	{
		switch (p.Role)
		{
		case DccNames.Role.Collision: return ColorVect.FromRgb24(0xFF3030);
		case DccNames.Role.Cover: return ColorVect.FromRgb24(0x3CDC5A);
		case DccNames.Role.Climb: return ColorVect.FromRgb24(0xFF9A2E);
		case DccNames.Role.Art: return ColorVect.FromRgb24(0xF2D649);
		}
		Vector4 c = p.Color;
		if (c.X > 0.97f && c.Y > 0.97f && c.Z > 0.97f)
		{
			return ColorVect.FromRgb24(0xB8C0CC);
		}
		// glTF base colours are linear: back to sRGB for the default material's colour
		static float S(float x) => x <= 0.0031308f ? x * 12.92f : 1.055f * MathF.Pow(Math.Clamp(x, 0f, 1f), 1f / 2.4f) - 0.055f;
		return new ColorVect(S(c.X), S(c.Y), S(c.Z));
	}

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
			MeshData md = new MeshData { Name = p.Name, Vertices = p.Verts, Indices = p.Idx };
			bool wire = p.Role == DccNames.Role.Collision;
			List<Mesh> meshes;
			try
			{
				meshes = MeshBuilding.BuildMergedMeshChunks(_factory, new[] { md }, "dcc " + p.Name, _settings.MaxMeshChunkVertices, null, wire, keep: true);
			}
			catch (Exception ex)
			{
				Log.Warn($"DCC preview: '{p.Name}' skipped: {ex.Message}");
				continue;
			}
			ColorVect col = DccColor(p);
			foreach (Mesh m in meshes)
			{
				_dccMeshes.Add(m);
				ModelInstance inst = _factory.ObjectBuilder.CreateModelInstance(m, null, null, null, null, ("dcc " + p.Name).AsSpan());
				inst.Shade(wire ? DefaultMaterialShadingStyle.Wireframe : DefaultMaterialShadingStyle.Plain3D);
				inst.Paint(col);
				Matrix4x4 id = Matrix4x4.Identity;
				inst.PlaceAt(in id);
				_dccInst.Add(inst);
				_dccPart[inst] = p;
				if (_dccVisible)
				{
					_scene.Add(inst);
				}
			}
			DccPreviewParts++;
			DccPreviewTriangles += p.Idx.Count / 3;
		}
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
