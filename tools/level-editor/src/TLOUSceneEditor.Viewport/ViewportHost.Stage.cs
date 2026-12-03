using System;
using System.Collections.Generic;
using System.Numerics;
using Egodystonic.TinyFFR;
using Egodystonic.TinyFFR.Assets.Meshes;
using Egodystonic.TinyFFR.World;
using TLOUSceneEditor.Core;

namespace TLOUSceneEditor.Viewport;

/// <summary>CUSTOMIZE stage kit (Core/MenuStage.cs, MainWindow.Stage.cs): guide lines (light cones, camera frustum, facing arrows, proxies)
/// and the camera preview (the scene camera locked to the stage camera, the game's 16:9 frame letterboxed by the overlay).</summary>
public sealed partial class ViewportHost
{
	private readonly List<ScenePrimitive> _stagePrims = new List<ScenePrimitive>();

	private readonly Dictionary<int, PrimitivePaintbrush> _stageBrushes = new Dictionary<int, PrimitivePaintbrush>();

	/// <summary>Replaces the stage guide lines (A, B, rgb24). Null clears.</summary>
	public void SetStageOverlay(IReadOnlyList<(Vector3 A, Vector3 B, int Rgb)>? lines)
	{
		foreach (ScenePrimitive p in _stagePrims)
		{
			p.Dispose();
		}
		_stagePrims.Clear();
		if (lines == null)
		{
			return;
		}
		foreach (var (a, b, rgb) in lines)
		{
			if (!_stageBrushes.TryGetValue(rgb, out PrimitivePaintbrush pb))
			{
				pb = new PrimitivePaintbrush(ColorVect.FromRgb24(rgb), null, null);
				_stageBrushes[rgb] = pb;
			}
			if ((b - a).LengthSquared() < 1e-10f)
			{
				continue;
			}
			_stagePrims.Add(_scene.MirrorLine(new BoundedRay(new Location(a.X, a.Y, a.Z), new Location(b.X, b.Y, b.Z)), in pb, 0.0035f, includeEndpoints: false, constantScreenSize: true));
		}
	}

	/// <summary>True when the marker draws its art group mesh (not the placeholder cube) or a posed stage body: the stage character is shown.</summary>
	public bool HasArtMesh(Spawner s) => _stagePosed.ContainsKey(s) || (_markers.TryGetValue(s, out MarkerEntry e) && e.UsesArtGroupMesh);

	// ------------------------------------------------------------------ posed stage bodies (pose browser): the marker's own instance draws the CPU-skinned mesh

	private readonly Dictionary<Spawner, Mesh> _stagePosed = new Dictionary<Spawner, Mesh>();

	private readonly Dictionary<StagePoses.Skin, VertexTriangle[]> _stageTris = new Dictionary<StagePoses.Skin, VertexTriangle[]>(ReferenceEqualityComparer.Instance);

	private Vector3[] _stageNormals = Array.Empty<Vector3>();

	private MeshVertex[] _stageVerts = Array.Empty<MeshVertex>();

	/// <summary>Skin, clip and frame of every posed body: the Game view poses the real model with them.</summary>
	private readonly Dictionary<Spawner, (StagePoses.Skin Skin, StagePoses.Anim? Anim, int Frame)> _stagePose = new Dictionary<Spawner, (StagePoses.Skin, StagePoses.Anim?, int)>();

	public bool IsPosed(Spawner s) => _stagePosed.ContainsKey(s);

	/// <summary>Uploads the posed vertices `pos` (skin.VCount, model space: feet at the origin, facing +Z) as the marker's mesh; the marker transform places it.</summary>
	public bool SetPosedMesh(Spawner s, StagePoses.Skin skin, Vector3[] pos, StagePoses.Anim? anim = null, int frame = -1)
	{
		if (!_markers.TryGetValue(s, out MarkerEntry e) || pos.Length < skin.VCount)
		{
			return false;
		}
		if (!_stageTris.TryGetValue(skin, out VertexTriangle[]? tris))
		{
			tris = new VertexTriangle[skin.ICount / 3];
			for (int t = 0; t < tris.Length; t++)
			{
				tris[t] = new VertexTriangle(skin.Idx[t * 3], skin.Idx[t * 3 + 1], skin.Idx[t * 3 + 2]);
			}
			_stageTris[skin] = tris;
		}
		int n = skin.VCount;
		if (_stageNormals.Length < n)
		{
			_stageNormals = new Vector3[n];
			_stageVerts = new MeshVertex[n];
		}
		Array.Clear(_stageNormals, 0, n);
		int[] idx = skin.Idx;
		for (int t = 0; t + 2 < skin.ICount; t += 3)
		{
			int a = idx[t], b = idx[t + 1], c = idx[t + 2];
			Vector3 fn = Vector3.Cross(pos[b] - pos[a], pos[c] - pos[a]);
			if (float.IsFinite(fn.X) && float.IsFinite(fn.Y) && float.IsFinite(fn.Z))
			{
				_stageNormals[a] += fn;
				_stageNormals[b] += fn;
				_stageNormals[c] += fn;
			}
		}
		float[] uv = skin.Uv;
		for (int v = 0; v < n; v++)
		{
			Vector3 nv = _stageNormals[v];
			float l2 = nv.LengthSquared();
			Direction normal = l2 > 1e-14f && float.IsFinite(l2) ? Direction.FromVector3PreNormalized(nv / MathF.Sqrt(l2)) : Direction.Up;
			Direction tangent = normal.AnyOrthogonal();
			Vector3 p = MeshBuilding.IsValidVertex(pos[v]) ? pos[v] : Vector3.Zero;
			_stageVerts[v] = new MeshVertex(new Location(p.X, p.Y, p.Z), new XYPair<float>(uv.Length >= 2 * n ? uv[v * 2] : 0f, uv.Length >= 2 * n ? uv[v * 2 + 1] : 0f), tangent, normal.Cross(tangent), normal);
		}
		Mesh mesh;
		try
		{
			mesh = _factory.AssetLoader.MeshBuilder.CreateMesh(_stageVerts.AsSpan(0, n), tris.AsSpan(), new MeshCreationConfig { Name = ("stage-pose-" + s.SpawnerName).AsSpan() });
			Mirror.Keep(mesh, _stageVerts.AsSpan(0, n), tris.AsSpan(), "stage-pose");
		}
		catch (Exception ex)
		{
			Log.Warn("stage pose mesh upload failed: " + ex.Message);
			return false;
		}
		e.Instance.SetMesh(mesh);
		if (_stagePosed.TryGetValue(s, out Mesh old))
		{
			DisposeStageMesh(old);
		}
		_stagePosed[s] = mesh;
		_stagePose[s] = (skin, anim, frame);
		ApplyMarkerTransform(s, e);
		PaintMarker(s, e.Instance, MarkerColor(s));   // the posed body replaces the textured parts
		return true;
	}

	/// <summary>Back to the marker's own art / placeholder.</summary>
	public void ClearPosedMesh(Spawner s)
	{
		_stagePose.Remove(s);
		if (!_stagePosed.Remove(s, out Mesh old))
		{
			return;
		}
		if (_markers.ContainsKey(s))
		{
			OnSpawnerChanged(s);
		}
		DisposeStageMesh(old);
	}

	public void ClearAllPosed()
	{
		foreach (Spawner s in new List<Spawner>(_stagePosed.Keys))
		{
			ClearPosedMesh(s);
		}
		_stageTris.Clear();
	}

	private static void DisposeStageMesh(Mesh m)
	{
		try
		{
			m.Dispose();
		}
		catch (Exception ex)
		{
			Log.Warn("stage pose mesh dispose: " + ex.Message);
		}
	}

	// ------------------------------------------------------------------ camera preview

	private bool _stageCam;

	private Vector3 _stageCamPos;

	private Vector3 _stageCamFwd = Vector3.UnitZ;

	private float _stageCamGameVFov = 40f;

	private Angle _stageSavedVFov;

	public bool StageCameraActive => _stageCam;

	/// <summary>Locks the scene camera to the stage camera; `gameVFov` = the game's vertical fov (the view's own fov is widened so the 16:9 frame shows exactly it).</summary>
	public void SetStageCamera(Vector3 position, Vector3 forward, float gameVFov)
	{
		if (!_stageCam)
		{
			_stageSavedVFov = _camera.VerticalFieldOfView;
			_stageCam = true;
		}
		_stageCamPos = position;
		_stageCamFwd = forward.LengthSquared() > 1e-8f ? Vector3.Normalize(forward) : Vector3.UnitZ;
		_stageCamGameVFov = Math.Clamp(gameVFov, 5f, 150f);
		ApplyStageCamera();
	}

	/// <summary>Back to the editor camera (the orbit controller re-applies its own view on the next tick).</summary>
	public void ClearStageCamera()
	{
		if (!_stageCam)
		{
			return;
		}
		_stageCam = false;
		_camera.VerticalFieldOfView = _stageSavedVFov;
	}

	private bool ApplyStageCamera()
	{
		if (!_stageCam)
		{
			return false;
		}
		double w = _sceneViewRef?.ActualWidth ?? 16, h = _sceneViewRef?.ActualHeight ?? 9;
		float viewV = MenuStage.Frame169(Math.Max(w, 2), Math.Max(h, 2), _stageCamGameVFov).ViewVFov;
		_camera.Position = new Location(_stageCamPos.X, _stageCamPos.Y, _stageCamPos.Z);
		Vector3 f = _stageCamFwd;
		if (MathF.Abs(f.Y) > 0.999f)
		{
			f = Vector3.Normalize(new Vector3(0.001f, f.Y, 0.001f));
		}
		_camera.SetViewAndUpDirection(new Direction(f.X, f.Y, f.Z), Direction.Up);
		_camera.VerticalFieldOfView = Angle.FromDegrees(Math.Clamp(viewV, 5f, 170f));
		return true;
	}
}
